# InputSplit — Architecture

> Status: Phase 1 (proof of concept) + Phase 2–4 foundation. Every claim about game
> compatibility is unverified until it appears in `docs/COMPATIBILITY.md`.
> Background research and the reasoning behind the choices below: `docs/RESEARCH.md`.

## 1. The problem in one paragraph

Windows has one keyboard focus per session. When user A clicks into VS Code, the game that
user B is playing on the TV receives "you lost focus" messages, sees that it is no longer
the foreground window and usually pauses, mutes, stops reading the controller or minimises.
At the same time, a game that *believes* it is focused would happily react to user A's
typing. InputSplit fixes both sides **inside the game process only**: the game is told it
never lost focus, it keeps reading *its* controller, and it is blinded to keyboard and
mouse. Nothing global is intercepted; user A's desktop keeps real focus and real input.

## 2. Processes

```
┌──────────────────── InputSplit.exe (single-file WPF, .NET 9) ──────────────────────┐
│ Views + ViewModels (XAML data binding, themes, tray, overlay and notice windows)     │
│   UI only; no native calls or file formats.                                          │
│ AppHost services: settings, profiles, seats, sessions, automation, overlay, updates  │
│   HelperClient: spawns + supervises the helper, NDJSON request/response/events      │
│   InputSplit.Core (UI-free library): protocol models, stores, seat rules, updater   │
└────────────────────┬─────────────────────────────────────────────────────────────────┘
                     │ stdin/stdout, one JSON object per line
┌────────────────────▼─────────────────────────────────────────────────────────────────┐
│ inputsplit-helper.exe (C++17, Win32, no admin)                                       │
│   window/process enumeration · XInput slots · displays · anti-cheat & safety checks │
│   injector · per-game session (named-pipe server) · emergency hotkey · window moves │
└────────────────────┬─────────────────────────────────────────────────────────────────┘
                     │ \\.\pipe\InputSplit.Hook.<gamePid>  (fixed-size binary messages)
┌────────────────────▼─────────────────────────────────────────────────────────────────┐
│ Game process  +  InputSplitHook64.dll / InputSplitHook32.dll (C++17, MinHook)        │
│   activation shield · focus spoof · XInput / DirectInput / Raw Input bridges        │
│   keyboard/mouse block · cursor guard · API detection · counters                    │
└──────────────────────────────────────────────────────────────────────────────────────┘
```

The helper is always 64-bit. 64-bit games get `InputSplitHook64.dll`; 32-bit games (WOW64)
get `InputSplitHook32.dll`, built from the same sources by a second, 32-bit CMake
configuration. The helper can inject into both: for a 32-bit game it finds the game's 32-bit
`kernel32.dll` and reads the address of `LoadLibraryW` from `SysWOW64\kernel32.dll`, so no
separate 32-bit injector process is needed. The pipe protocol has the same layout in both DLLs
(`static_assert`s in `hook_protocol.h`).

Helper-side pure modules kept free of Windows headers so the host tests can exercise them:
`native/helper/hid_reports.h` (DualShock 3/4, DualSense and Switch Pro HID report and
battery decoding) and `native/helper/virtual_pad_rules.h` (touchpad bounds and virtual-pad
ownership checks).

The desktop shell lives in `desktop/` (WPF, .NET 9) and is the main InputSplit product. It
drives the same helper and hook DLLs over the same NDJSON protocol through
`InputSplit.Core` (`HelperClient`, `IsolationSession`, `Seats.cs`, settings/profile/playtime/
compatibility-history stores, `UpdateService`/`UpdateInstaller`, `BackupService`,
`IssueReport`, `ProductInfo`) and reads and writes the `%APPDATA%\inputsplit\` files. App
services and the dashboard run on `SeatCoordinator` (Player 1 / Player 2 tabs when **Two
players** is on, seat-aware profiles, automatic start, FPS overlay and controller shortcuts;
`desktop/README.md`). Product identity, version, URLs, hotkey, install folder and native file
names come from the root `product.json`, consumed by MSBuild (`ProductInfo`), CMake
(`product_config.h`) and the Node/PowerShell scripts.

Also built: `InputSplitProbe.exe` (and `InputSplitProbe32.exe`) — a tiny test "game" that shows
exactly what a game sees (focus messages, `GetForegroundWindow`, XInput packets, a DirectInput
controller, Raw Input HID records, keyboard/mouse events). It is the measurement instrument for
Phase 1 and for regression testing; it is not shipped to users.

### Why a separate helper process

- A crash or hang in native code cannot take down the UI, and vice-versa.
- No in-process native module → the UI runtime and the hook DLLs have separate ABI and
  lifetime rules.
- The helper is usable from a terminal, which makes Phase 1 experiments and bug reports easy
  (`inputsplit-helper.exe` then type `{"id":1,"method":"listControllers"}`).
- Control traffic is tiny; the real-time controller path never leaves the game process.

## 3. Fail-safe chain (the most important design property)

Low-level hooks must never outlive the thing that controls them.

| Failure | What happens | Time to safe state |
|---------|--------------|--------------------|
| User presses **Ctrl+Alt+Shift+Q** | Helper (not the UI) disables all sessions immediately, then notifies UI. Works even if the UI is frozen. | < 100 ms |
| InputSplit.exe is hung | Helper keeps the live session; Ctrl+Alt+Shift+Q in the helper still stops every session immediately. | < 100 ms |
| InputSplit.exe exits / is killed | Helper's stdin closes → helper disables every session and exits. | < 1 s |
| Helper crashes / is killed | The OS closes its pipe handles → hook DLL sees the broken pipe → switches every hook to pass-through and restores window procedures. | < 1 s |
| Helper session hangs (pipe stays open) | Helper sends no `HEARTBEAT` for 5 s → hook DLL treats it as hung → switches every hook to pass-through and restores window procedures. | ≤ 6 s |
| Helper hangs (app process) | The app pings every 5 s; no answer in 5 s → it kills the helper → previous rows. | ≤ 10 s |
| Game exits | Helper's wait on the process handle fires → session ends → UI shows "Game closed". | < 1 s |
| Hook DLL cannot apply a feature | That feature is reported `failed`; UI never shows it as active. | immediate |

"Disabled" means: every detour forwards straight to the original function, window
procedures are restored (when we are still at the top of the subclass chain), the cursor is
untouched. The DLL itself is **never unloaded** — unloading while a game thread is inside a
detour can crash the game (see RESEARCH N5). A stopped session costs the game a few
inactive trampolines and nothing else. Re-starting isolation on the same game re-uses the
loaded DLL.

## 4. Starting isolation — sequence

```
UI / app      AppHost / HelperClient     Helper                         Game (+DLL)
│ start ───▶ │ validate selection        │                              │
│            │ SessionManager: checking  │                              │
│            │ ── checkTarget(pid) ────▶ │ bitness, integrity, AppContainer,
│            │                           │ anti-cheat (modules + folder + driver services)
│            │ ◀── blockers/warnings ─── │                              │
│            │ (blocker → status Error,  │                              │
│            │  human-readable reason)   │                              │
│            │ ── startIsolation ──────▶ │ re-check (authoritative)     │
│            │                           │ create pipe server           │
│            │                           │ CreateRemoteThread(LoadLibraryW) ─▶ DllMain: store handle only
│            │                           │ CreateRemoteThread(InputSplitAttach) ─▶ start worker thread
│            │                           │ ◀───────── HELLO (pid, arch, detected APIs) ─┤
│            │                           │ ── CONFIGURE(features, slot, hwnd) ─────────▶ │ install hooks,
│            │                           │                              │ subclass windows
│            │                           │ ◀───────── STATUS (active/failed bits) ──────┤
│ ◀ status ─ │ ◀── sessionStatus ─────── │ (then STATUS every 1 s with counters)       │
```

- `DllMain` does nothing except remember its module handle (no work under the loader lock;
  fixes RESEARCH N2).
- `InputSplitAttach` is an exported function. The helper finds its address by parsing the
  DLL's export table from disk and adding the RVA to the module base in the game. The same
  path is used to **re-attach** after a helper restart (a second `LoadLibraryW` would not run
  `DllMain` again).

## 5. Hook DLL modules

All hooks are created once (MinHook), stay installed, and check an atomic feature mask on
every call. Pass-through costs one atomic load.

| Feature flag | Module | What it does | Origin |
|--------------|--------|--------------|--------|
| `ACTIVATION_SHIELD` | `activation_shield.cpp` | Subclasses **all** top-level windows of the process, including hidden and message-only windows (re-scanned every second). Swallows `WM_ACTIVATE(WA_INACTIVE)`, `WM_ACTIVATEAPP(FALSE)`, `WM_KILLFOCUS`, `WM_IME_SETCONTEXT(FALSE)`; lets `WM_NCACTIVATE(FALSE)` reach `DefWindowProc` but not the game. When it turns on while the game is already in the background (the user just clicked *Start* in InputSplit), it posts one `WM_ACTIVATEAPP(TRUE)` / `WM_ACTIVATE` / `WM_SETFOCUS` so an already-paused game resumes — once, not in a loop. `WakeGame` reads the real foreground state through the focus-spoof trampoline. While `BLOCK_MOUSE` is active it also adds `WS_EX_NOACTIVATE` to every protected top-level window (outside `g_lock`: the call may send `WM_STYLECHANGED`) and removes the bit on stop and in the fail-safe. | NoFocusLoss, fixed N1/N2 |
| `FOCUS_SPOOF` | `focus_spoof.cpp` | `GetForegroundWindow`, `GetActiveWindow`, `GetFocus`, `GetCapture`, `WindowFromPoint` and `GetGUIThreadInfo` return the game window; `SetForegroundWindow`, `SetActiveWindow` and `SetFocus` become no-ops. Diagnostic export `InputSplitRealGetGUIThreadInfo` gives the Probe the real state through the trampoline. | NoFocusLoss + ProtoInput |
| `XINPUT_BACKGROUND` | `xinput_bridge.cpp` | Pre-loads all XInput DLL variants and hooks them (incl. ordinal 100 `XInputGetStateEx`). `XInputEnable(FALSE)` is ignored while active. Counts calls (proof that the game reads the pad). | ProtoInput + ours |
| `XINPUT_BACKGROUND` (best effort) | `directinput_bridge.cpp` | DirectInput 8 controllers: patches the device vtables (found through a throw-away DirectInput object) so `SetCooperativeLevel(DISCL_FOREGROUND)` becomes `DISCL_BACKGROUND` for joysticks/gamepads only (keyboard and mouse stay foreground). Devices set up earlier are switched on their next `Acquire`; a read that fails with `DIERR_INPUTLOST` re-acquires once. Restored to the game's level when isolation stops. Counts controller reads. | Ours |
| `XINPUT_BACKGROUND` (best effort) | `rawinput_bridge.cpp` | Raw Input HID controllers (usage page 1, usages 4/5/8): adds `RIDEV_INPUTSINK` to the game's registrations (hooked `RegisterRawInputDevices`, existing ones re-registered), restores them on stop; the shield presents background `WM_INPUT` as `RIM_INPUT`. HID records the game reads are counted in `input_block.cpp`. | Ours |
| `XINPUT_SLOT_LOCK` | `xinput_bridge.cpp` | Game user index 0 → the chosen physical slot merged with every other connected controller (real XInput, bridged PlayStation/Switch pad, helper virtual pad): buttons OR'd, each trigger takes the stronger value, each stick follows the larger deflection (the chosen slot wins ties), vibration goes to every connected controller, and a remaining controller takes over if the chosen slot disconnects (`native/common/xinput_merge.h`). Indexes 1–3 → "not connected". Without this feature ("Any controller") controllers stay separate XInput slots. | ProtoInput + ours |
| `BLOCK_KEYBOARD` | `input_block.cpp` | `GetAsyncKeyState`/`GetKeyState`/`GetKeyboardState` report all keys up; `WM_KEY*`/`WM_CHAR`/`WM_SYSKEY*` and keyboard `WM_INPUT` are dropped; keyboard records in `GetRawInputData`/`GetRawInputBuffer` are neutralised. | ProtoInput + ours |
| `BLOCK_MOUSE` | `input_block.cpp` | Mouse messages dropped; `WM_MOUSEACTIVATE` → `MA_NOACTIVATEANDEAT` and `WS_EX_NOACTIVATE` on the game's top-level windows while active (a click on the TV neither activates the game nor drops the other app's foreground window; see RESEARCH §4.2); mouse raw input neutralised; `GetCursorPos`, `GetCursorInfo` and `GetPhysicalCursorPos` return a point frozen at the centre of the game window. | ProtoInput + ours |
| `CURSOR_GUARD` | `cursor_guard.cpp` | `SetCursorPos` and `ClipCursor` become no-ops. | NoFocusLoss + ProtoInput |

For the `t6zm.exe` process (Call of Duty: Black Ops II Zombies; override the process list
with the `INPUTSPLIT_HOLD_REPEAT_PROCESS` environment variable), `xinput_bridge.cpp` also
passes the gamepad state through `native/common/hold_repeat.h`: a held D-pad direction
repeats after 350 ms (130 ms pressed, 60 ms released), and holding LB past 650 ms releases
it for 90 ms, pulses it down for 90 ms, releases again for 90 ms, then reports LB held
until the physical release. Both are pure time-stepped filters (`StepDpadRepeat`,
`StepShoulderHoldMarker`) covered by `native/tests/test_main.cpp`.

API detection (reported in HELLO/STATUS, refreshed every second): XInput, DirectInput 8,
Windows.Gaming.Input, GameInput, SDL2, SDL3, Unity, Steam API.

### Status reported by the DLL

`requested` mask, `active` mask, `failed` mask, number of subclassed windows, the game
window handle, detected APIs and cumulative counters (XInput reads, DirectInput controller
reads, Raw Input HID records, blocked keyboard events, blocked mouse events, swallowed focus
events, blocked cursor calls). Any of the three controller counters proves that the game
reads its controller. `XINPUT_BACKGROUND` is reported *active* when the XInput hooks are in;
DirectInput and Raw Input are extras that never make it *failed* (a game that uses neither
must not look limited), and their outcome is logged.

## 6. Status model

The app turns facts from the helper into what the UI shows (`IsolationSession.cs` and the
status rules in `InputSplit.Core`, unit-tested):

| UI status | Meaning |
|-----------|---------|
| **Ready** | Game and controller chosen, backend available, nothing running. |
| **Isolating** | Checks, injection or hook installation in progress. |
| **Active** | Every requested feature confirmed active by the DLL, and the game has been seen reading XInput. |
| **Limited Support** | Running, but something requested is `failed`/`unsupported`, or the game never called XInput (e.g. it uses Windows.Gaming.Input/GameInput), or a known limitation applies. Each item is listed with a reason. |
| **Error** | Refused or failed (anti-cheat, elevated game, ARM64 game, injection error…) with a human explanation. |
| **Disconnected** | Isolation is running but the selected controller slot is not connected. |

A feature is displayed as *on* only when the DLL's `active` mask says so. The UI never
infers success.

### Two players

`Seats.cs` (`desktop/src/InputSplit.Core/Seats.cs`) holds `SeatRules` and `SeatCoordinator`:
one `IsolationSession` per seat (player 1, player 2) over a shared `HelperClient`; each seat
ignores helper events for the other seat's session id, so the helper and the hook DLL need
nothing new. Seat 0 is always usable; seat 1 only while **Two players** in Settings
is on (default off), and `SeatCoordinator` refuses seat 1 with `forbidden`
otherwise. `SeatRules` refuses against any other taken seat: `sameGame` (same pid),
`controllerShared` (either game reads every controller — no slot lock or
`xinputBackground` off) and `controllerInUse` (same locked slot). The same rules disable
Start in the UI and refuse the start in the coordinator. Play, automatic start and the tray
take the first free seat; pressing **Play** on a profile whose game is already isolated
starts a second copy on the other seat with a free controller slot and display. The
controller shortcut stops the seat locked to the pressing controller.

The app services and Dashboard use `SeatCoordinator`: Player 1 / Player 2 seat tabs (shown
while **Two players** is on or the second seat still holds a game), seat conflicts in
`CannotStartReason`, profiles applying to the free seat, automatic start picking the first
free seat, per-seat FPS overlay, tray stop-all and controller shortcuts that stop the seat
locked to the pressing controller.

Reliability guards around sessions and storage: the JSON stores write atomically
(`StoreFiles.WriteAtomicAsync`, unique temp file + replace, corrupt-file quarantine); a stop
issued while a seat is still checking or starting cancels the pending run; finish/end handling
is single-shot; the overlay windows are generation-guarded so a late close from a replaced
window cannot clear the new readout; `HelperClient` serializes starts and stops and surfaces
spawn errors; update downloads verify their SHA-256 digest before staging.

## 7. Contracts

### 7.1 Shell ↔ Core (`desktop/src/InputSplit.Core`)

- `InputSplit.Core` has no WPF dependency; the app, smoke harness and tests use it directly.
  There is no renderer/main IPC bridge or serialization boundary inside the desktop process.
- `AppHost` owns the long-lived stores and services (settings, profiles, play time,
  compatibility history, seats, updates, log), wires them to view models and raises events on
  the WPF dispatcher.
- Settings, profiles, play time and compatibility history serialize their writes through
  atomic temp-file replacement (`StoreFiles`), so overlapping saves run in call order and a
  failed save does not block the ones behind it. Unknown keys in `settings.json` and
  `gamepadTuning` survive a round trip.
- Commands that touch paths use explicit, validated file names: profiles validate the
  executable name and path, backup import enforces size and schema limits, and update files
  are checked against the release asset names derived from `ProductInfo`.
- Product identity, URLs, hotkey, runtime id and native file names are embedded assembly
  metadata from `product.json` (`desktop/Directory.Build.props` → `ProductInfo`), not
  literals in the UI.

### 7.2 App ↔ Helper (`desktop/src/InputSplit.Core/HelperProtocol.cs`, `HelperClient.cs`, `native/helper/`)

NDJSON over stdio. Requests `{"id":1,"method":"listWindows","params":{}}`, responses
`{"id":1,"result":…}` or `{"id":1,"error":{"code":"…","message":"…"}}`, events
`{"event":"sessionStatus","data":…}`. `HelperProtocol.cs` defines the typed wire models
(camelCase JSON, case-insensitive read) and `HelperClient` routes responses by id, surfaces
unknown-method and helper error codes, and tracks helper readiness (version skew shows up as a
clear error, not as `undefined` in the UI).

Methods (28 in `helperMethods`, plus stdio-only `shutdown`): `hello`, `ping`, `listWindows`,
`listControllers`, `setPadBridge`, `listVirtualPads`, `createVirtualPad`, `updateVirtualPad`,
`destroyVirtualPad`, `listDisplays`, `findProcesses`, `startControllerTest`, `stopControllerTest`,
`measurePollingRate`, `checkTarget`, `startIsolation`, `updateIsolation`, `stopIsolation`,
`setTuning`, `setFrameStats`, `windowMonitor`, `moveWindow`, `routeAudio`, `restoreWindowRect`,
`setEmergencyHotkey`, `setGamepadHotkey`, `setOverlayHotkey`, `rumble`, `shutdown`.
Events: `ready`, `log`, `controllersChanged`, `controllerState`, `pollingRate`, `displaysChanged`,
`sessionStatus`, `sessionEnded`, `emergencyStop`, `gamepadHotkey`, `overlayHotkey`.
The virtual-pad methods are also exposed over the control pipe (`docs/PAD_BRIDGE.md`).

The controller shortcut is polled by the helper's controller thread (only connected slots,
every 16 ms while enabled): hold LB + RB, then tap View (`gamepadHotkey`) or Menu
(`overlayHotkey`). A tap only fires when the chord was already held on the previous poll, so
pressing all three at once or holding the tap before the bumpers does not trigger. The helper
only reports the combination; deciding what to start or stop happens in the app
(`AutomaticStartWatcher` / `AppHost`).

### FPS and input-latency overlay

LB + RB, then Menu (`overlayHotkey`), toggles a readout for the pressing player's game
(`OverlayService`). The app sends `setFrameStats`; the helper forwards `FRAME_STATS` to the DLL,
which on first use hooks the game's Present calls (`frame_stats.cpp`: DXGI and Direct3D 9
found through throw-away devices on a hidden window, `wglSwapBuffers`, and the exported
`vkQueuePresentKHR`) and from then on counts frames while measuring is on. Input latency is
"an XInput read returned a changed state -> the next Present", so it covers the game's own
processing only; the controller, Windows composition, the cable and the display add more,
which software cannot see. `STATUS` carries cumulative counters and the DLL's clock; the app
turns two consecutive statuses into FPS and averages (`desktop/src/InputSplit.Core/FrameStats.cs`). The
readout is a click-through, non-focusable, always-on-top window in the corner of the
monitor that shows the game window (`windowMonitor`), so it does not appear over a game in
exclusive fullscreen. `OverlayService`/`OverlayWindows` generation-guard window close events so a late close
from a replaced window cannot clear a new readout.

### 7.3 Helper ↔ Hook DLL (`native/common/hook_protocol.h`)

Fixed-size, versioned binary structs over a message-mode named pipe (no JSON parser inside
the game). Messages: `HELLO`, `CONFIGURE`, `DISABLE`, `STATUS`, `LOG`, `FRAME_STATS`, `TUNING`,
`HEARTBEAT`. Before sending `HELLO`, the DLL checks that the pipe server is
`inputsplit-helper.exe`. The DLL uses overlapped I/O on one worker thread: it handles commands
and sends `STATUS` every second. The helper sends a `HEARTBEAT` after one second without other
traffic; five seconds without any valid helper message makes the DLL disable everything (see
the fail-safe chain).

## 8. Safety rules enforced in native code (not only in the UI)

- Refuse: anti-cheat detected (modules in the process, anti-cheat files in the game folder,
  or a running anti-cheat kernel driver service tied to the target by product-specific hints
  in its path, executable name or loaded modules), ARM64 target (no matching DLL), elevated
  target while we are not elevated,
  AppContainer / protected process, system processes (`%WINDIR%`), InputSplit itself.
- A running anti-cheat driver service that is not tied to the target (for example an
  always-on driver such as Riot Vanguard) does not block unrelated games. The helper reports
  it as an `antiCheatService` warning instead of a blocker.
- Anti-cheat refusal is a user setting (**Anti-cheat protection** in Settings, on by default). When it is off,
  the app passes `allowAntiCheat` to `checkTarget` / `startIsolation`, the helper reports the
  anti-cheat as a warning instead of a blocker, and the app asks the user to accept the ban
  risk before every online or anti-cheat game. Injection itself is unchanged; nothing is
  hidden from the anti-cheat.
- No global hooks (`SetWindowsHookEx`), no input locking, no Explorer manipulation.
- Emergency hotkey uses `RegisterHotKey` (does not see or block any other keys).
- No administrator rights requested. No display configuration changes; moving a game
  window is an explicit user action and the previous position is restored on stop.
- Elevation is not blocked, only never requested. An elevated InputSplit loads the unsigned
  helper and hook DLLs next to it with those elevated rights; for a per-user install that
  folder is writable by the user. Elevated runs are only as trustworthy as that folder, so
  run them from an administrator-managed location.
- Diagnostics contain process names, window titles and API flags only — no keystrokes, no
  file contents. Logs stay local; "Report a problem" redacts user paths before saving a
  report and opening a prefilled GitHub issue.

## 9. Performance budget

| Component | Budget | How |
|-----------|--------|-----|
| Helper idle | < 0.5 % CPU, < 10 MB | Controller presence polled at 1 Hz; test stream (60 Hz) only while the Controllers page is open; event-driven otherwise. |
| Hook DLL | < 1 µs per hooked call | One atomic load in pass-through; no allocation on hot paths; status every 1 s. |
| UI | idle near 0 % | No background polling loops; data arrives as helper events; page timers pause and resident pages are released while the window is hidden or minimized. |
| Shell | — | No expensive work: controller artwork is vector XAML and shell icons are cached. |

Measurements are a Phase 5 task (`docs/TESTING.md`).

## 10. Repository layout

```
product.json             identity, version, URLs, license, hotkey, install metadata, native names
native/                  C++ (CMake)
  common/                hook_protocol.h, product_config.h.in, version.h, sddl.h,
                         xinput_merge.h, hold_repeat.h
  hook/                  InputSplitHook64.dll / InputSplitHook32.dll
  helper/                inputsplit-helper.exe, pad bridge, hid_reports.h, virtual_pad_rules.h
  probe/                 InputSplitProbe.exe (test game)
  tests/                 inputsplit-native-tests.exe (host-side pure-logic tests)
  cmake/                 MinGW toolchains (64-bit and 32-bit) for Linux cross-compilation
desktop/                 WPF .NET 9 app (the main product)
  Directory.Build.props  embeds product.json metadata into InputSplit.Core
  build.ps1              build, smoke, single-file publish to artifacts\desktop, optional zip
  install.ps1/.cmd       per-user installer from the extracted zip
  uninstall.ps1          removes installed files, shortcuts and uninstall entry
  src/InputSplit.Core/   helper client, protocol models, stores, seats, updater, backup, report
  src/InputSplit.App/    WPF shell: views, view models, services, themes, assets
  src/InputSplit.Smoke/  headless smoke harness against the real helper
  src/InputSplit.Tests/  console test runner + fake helper child process
packaging/               generated winget manifests; bucket/ = generated Scoop manifest
scripts/                 native build, product metadata, release version/manifests, site sync,
                         license generation, PoC helpers and Node tests
site/                    static website (English and Russian)
docs/                    research, architecture, roadmap, testing, compatibility
```

## 11. Key decisions (ADR summary)

| # | Decision | Why |
|---|----------|-----|
| 1 | Port ProtoInput/NoFocusLoss mechanisms into our own small DLL instead of shipping ProtoInput | GPL OpenXinput is linked into ProtoInputHooks; heavy in-game GUI; no fail-safe. Mechanisms kept, with attribution. |
| 2 | MinHook | Small, maintained, BSD-2, works with MSVC and MinGW. |
| 3 | Helper process + NDJSON stdio | Crash isolation, no ABI rebuilds, lifetime tied to parent. |
| 4 | Never unload the DLL; pass-through instead | Unloading races with game threads inside detours. |
| 5 | Two-step injection (`LoadLibraryW`, then exported `InputSplitAttach`) | Nothing under the loader lock; supports re-attach. |
| 6 | WPF + MVVM in `InputSplit.Core`/`InputSplit.App` | Native tray, single-instance, overlay, notice and window-management surfaces with only the .NET 9 SDK (no NuGet packages). |
| 7 | `product.json` as the single metadata source | CMake, MSBuild, Node scripts and PowerShell read one file for identity, version, URLs, hotkey, install metadata and native file names. |
| 8 | Single-file self-contained exe + per-user `install.ps1` + built-in updater | One `InputSplit.exe` embeds the .NET runtime and native files (extracted to `%LOCALAPPDATA%\InputSplit\native\<version>`); no admin rights or installer runtime, and the app verifies the release zip's SHA-256 and replaces itself on restart. |
| 9 | JSON files with atomic temp-file writes in `%APPDATA%\inputsplit\` | Human-readable, versioned, shared by the native config writers and the WPF stores, no native dependency. |
