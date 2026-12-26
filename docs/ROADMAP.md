# InputSplit — Roadmap

Legend: ✅ done · 🔧 implemented, needs verification on real Windows · ⏳ planned

## Phase 0 — Research & feasibility ✅

- ✅ Read NoFocusLoss and ProtoInput source, licenses and issues → `docs/RESEARCH.md`
- ✅ Windows API capabilities and limits per input mechanism
- ✅ License check: NoFocusLoss = Unlicense; ProtoInput = MIT, **but its hook DLL statically
  links GPL-3.0 OpenXinput** → we port mechanisms, never ship its binaries
- ✅ Native bridge comparison → helper process with NDJSON over stdio
- ✅ Architecture → `docs/ARCHITECTURE.md`
- ✅ MVP success criteria (below)

## Phase 1 — Technical proof of concept 🔧

Native code compiles with MinGW (verified) and MSVC (CI). The full plumbing — injection,
handshake, all seven features reporting *active*, status stream, stop, re-attach and the
fail-safe when the helper is killed — was verified under Wine with the Probe
(`docs/TESTING.md`). **Behaviour with real focus changes, real controllers and real games
must still be measured on Windows.**

- 🔧 `inputsplit-helper.exe`: windows, processes, XInput slots, displays, anti-cheat checks
- 🔧 `InputSplitHook64.dll`: activation shield, focus spoof, XInput bridge, keyboard/mouse
  block, cursor guard, fail-safe on pipe loss
- 🔧 `InputSplitProbe.exe`: test game that displays what a game sees
- 🔧 `scripts/poc/isolate.ps1`: drive the helper without the UI
- ⏳ Experiments E1–E9 executed on a real PC, results recorded in `docs/COMPATIBILITY.md`

## Phase 2 — Desktop foundation ✅

- ✅ WPF (.NET 9) desktop app in `desktop/` — the main InputSplit product
- ✅ `product.json` single metadata source: identity, version, URLs, hotkey, install folder,
  uninstall GUID and native file names consumed by MSBuild, CMake, Node scripts and PowerShell
- ✅ Native helper and hook DLLs staged under `resources/native` / packaged in the zip
- ✅ Typed helper protocol models and `HelperClient` supervision (handshake, ping watchdog,
  restart with back-off) in `InputSplit.Core`
- ✅ Settings, profiles, play time and compatibility history stored atomically in
  `%APPDATA%\inputsplit\`
- ✅ Built-in updater: GitHub Releases check, asset download, SHA-256 verification, extract
  and replace on restart
- ✅ Backup export/import and "Report a problem" diagnostics
- ✅ Desktop test runner (console, 44 tests) and headless smoke harness

## Phase 3 — Polished UI 🔧

- ✅ Dashboard, Applications, Controllers (live test), Profiles, Settings, About
- ✅ Onboarding with risk acknowledgement
- ✅ Diagnostics drawer, tray, close-to-tray, dark and light themes, Ctrl+1…6 navigation
- ✅ Status model: Ready / Isolating / Active / Limited Support / Error / Disconnected
- ✅ Backup export/import and Report a problem dialog
- 🔧 Accessibility audit (keyboard-only pass, screen reader labels review)
- ⏳ README screenshots from a real Windows run

## Phase 4 — Native integration 🔧

Everything in this phase is written. What is left: the GameInput hook (needs a GameInput game
to test), and checking the 🔧 items on real Windows (Phase 5).

- ✅ Session state machine driven only by helper/DLL confirmations
- ✅ Emergency hotkey handled in the helper
- ✅ Window move to target display, restore on stop
- 🔧 Auto-attach a profile when its executable starts (`autoStart` profiles)
- 🔧 32-bit games: `InputSplitHook32.dll`; the 64-bit helper injects into 32-bit games itself
  (verified under Wine with `InputSplitProbe32.exe`)
- 🔧 DirectInput gamepads in background (`SetCooperativeLevel` → `DISCL_BACKGROUND` for
  controllers only, re-acquire after a lost device)
- 🔧 HID gamepads via Raw Input (`RIDEV_INPUTSINK` added to the game's controller registrations)
- ✅ GameInput research → `docs/RESEARCH.md` §4.1: no safe generic hook; GameInput games keep
  *Limited support* for now
- ⏳ GameInput background hook per GameInput version (needs a GameInput game to test on Windows)
- 🔧 Launch mode: start a game from a profile with `SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS=1`
- 🔧 Controller shortcut (hold LB + RB, tap View) and rumble feedback
- 🔧 FPS and input-latency overlay on the game's screen (hold LB + RB, tap Menu)
- 🔧 Start with Windows, Windows notifications, profiles in the tray
- 🔧 Update check, background download and install on restart from GitHub Releases (SHA-256 verified)
  (implemented in `desktop/`; live update flow still needs a real release run)
- 🔧 Onboarding checks the controller and picks the TV
- 🔧 Built-in compatibility list and local per-game history
- 🔧 Two players: two games at once, each locked to its own controller (needs Windows testing)
- ✅ Native WPF desktop shell (`desktop/`): Core model, stores, sessions, seats and helper
  client with 44 console tests, a smoke harness, app services on `SeatCoordinator`, dashboard
  Player 1 / Player 2 seat tabs, built-in updates, backup and report a problem
- ✅ Profiles from the Steam, Epic Games and GOG Galaxy libraries; play time per profile

## Phase 5 — Testing ⏳

- ⏳ Run the Probe test plan (E1–E12) on Windows 10 and Windows 11
- ⏳ At least 5 real games with different input stacks (XInput native, Unity, Unreal, SDL,
  DirectInput) → `docs/COMPATIBILITY.md`
- ⏳ Scenarios: focus loss, Alt+Tab, clicks on another monitor, typing, controller
  reconnect, game exit during isolation, InputSplit exit, helper kill
- ⏳ CPU/RAM/latency measurements
- ⏳ End-to-end desktop UI automation on Windows in CI

## Phase 6 — Release preparation 🔧

- ✅ README, architecture docs, third-party notices, generated license bundle
- 🔧 GitHub Actions: Node script tests, MinGW compile check, Windows MSVC build + native/smoke
  tests + self-contained WPF zip package, GitHub release with a new version tag on every push
  to main and generated Scoop/winget manifests
- ✅ Release notes for the 0.1.x line (`docs/RELEASE_NOTES.md`)
- ✅ Per-user installer scripts (`install.ps1` / `install.cmd` / `uninstall.ps1`) in the zip
- ✅ Automatic Scoop and winget manifest generation after each release
- ⏳ Code signing (strongly recommended: injection tools trigger antivirus heuristics)
- ⏳ Installation guide with real screenshots

## Later

- Per-game compatibility profiles shipped with the app (data-driven feature presets).

---

## MVP success criteria

All measured with `InputSplitProbe.exe` unless stated otherwise. A criterion counts only when
it has been observed on real hardware and recorded in `docs/COMPATIBILITY.md`.

| # | Criterion | Pass condition |
|---|-----------|----------------|
| C1 | Background controller | With isolation active and VS Code focused on monitor 1, the Probe keeps showing changing XInput packets for 60 s of stick movement. |
| C2 | Focus messages | 20× Alt+Tab and 20 clicks on other monitors: Probe records 0 deactivation messages and `GetForegroundWindow == self` throughout. |
| C3 | Keyboard isolation | Typing 500 characters in Notepad: Probe counts 0 keyboard events (messages, raw input, `GetAsyncKeyState` hits). |
| C4 | Mouse isolation | Moving and clicking across the TV: Probe counts 0 mouse events, focus stays on the other app, cursor never confined or moved. |
| C5 | Clean stop | After Stop, Probe sees normal focus messages again and keyboard input when focused; 50 start/stop cycles without a crash. |
| C6 | Fail-safe | Killing the helper (Task Manager) returns the Probe to normal behaviour within 1 s. Killing InputSplit.exe does the same. |
| C7 | Refusal | A process with an anti-cheat module or folder is refused with an explanation; nothing is injected. |
| C8 | Real games | At least 3 real XInput games pass C1–C4 in Borderless Windowed. |
| C9 | Overhead | Helper idle < 0.5 % CPU; no measurable frame-time change in the Probe (hook overhead < 1 µs/call). |
