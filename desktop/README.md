# InputSplit desktop shell (WPF, .NET 9)

Native Windows shell for InputSplit. The Electron renderer is replaced by a Visual Studio 2022
solution that builds a single WPF executable, while the C++ helper (`inputsplit-helper.exe`) and
hook DLLs (`InputSplitHook64.dll` / `InputSplitHook32.dll`) are reused unchanged over the same
NDJSON stdio protocol.

The Electron app stays in the repository until every desktop feature has reached parity.

## Requirements

- Windows 10 1809 or later, x64
- Visual Studio 2022 17.12+ with the **.NET desktop development** workload, or the .NET 9 SDK
- `InputSplit\resources\native\` populated (`npm run build:native` from the repository root)

There are no NuGet package references: WPF, WinForms (tray icon only) and `System.Text.Json`
ship with the .NET 9 SDK. `NuGet.Config` clears machine-wide fallback folders so restore does
not depend on unrelated Visual Studio extensions.

## Build and run

Open `InputSplit.sln` in Visual Studio 2022 and press F5, or from a terminal:

```powershell
cd InputSplit\desktop
dotnet build InputSplit.sln -c Release
dotnet run --project src\InputSplit.App\InputSplit.App.csproj -c Release
```

To stage a runnable folder with the helper and hook DLLs next to the app:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1
```

Output lands in `..\artifacts\desktop\` (the repository-root `artifacts\desktop\`):

```
InputSplit.exe
uninstall.ps1
native\inputsplit-helper.exe
native\inputsplit-pad.exe
native\InputSplitHook64.dll
native\InputSplitHook32.dll
```

`build.ps1` builds the solution, runs the smoke harness and publishes the app. Pass
`-SelfContained` to bundle the .NET runtime (needs nuget.org access for the runtime pack), or
`-SkipTests` to skip the harness. In development the app also finds `resources\native` and
`native\build\bin` by walking up from its output folder, so F5 works without staging.

Command line switches:

| Switch | Effect |
| --- | --- |
| `--hidden`, `--minimized` | Start in the tray without showing the window. |
| `--exit` | Ask the already running instance to stop isolation, stop the helper and exit. |
| *(no switch)* | Open the window; if InputSplit is already running, bring that window to the front. |

## Solution layout

```
InputSplit.sln
NuGet.Config                  no package sources needed beyond the SDK
build.ps1                     build + smoke + stage into artifacts\desktop
uninstall.ps1                 removes an installed copy, its shortcuts and uninstall entry
src/
  InputSplit.Core/            UI-free library shared by the app, smoke harness and tests
    HelperProtocol.cs         NDJSON wire models, feature names, backend and session states
    HelperClient.cs           helper supervision: ping, back-off restarts, request routing
    IsolationSession.cs       start/stop state machine, session snapshot, ended reasons
    Seats.cs                  two-player seat rules and SeatCoordinator (one session per seat)
    SettingsStore.cs          compatible read/write of %APPDATA%\inputsplit\settings.json
    GamepadModels.cs          controller model ids, names and translated-slot resolution
    WindowPlacement.cs        saved window bounds clamped to the current desktop
    UserData.cs               profiles, playtime and compatibility history stores
    LibraryScanner.cs         read-only Steam, Epic and GOG installed-game scan
    CompatCatalog.cs          anti-cheat/protected title catalog and outcomes
    Tuning.cs                 gamepad deadzone/remap/keyboard-mapping model
    AppLog.cs                 ring buffer + %APPDATA%\inputsplit\logs\inputsplit.log
    StartupRegistration.cs    HKCU\...\Run entry for "Launch at login"
    NativePaths.cs            helper/icon discovery, app data and log locations
  InputSplit.App/             WPF shell (net9.0-windows, WinExe)
    App.xaml(.cs)             startup, single instance, tray wiring, helper and seat events
    MainWindow.xaml(.cs)      sidebar, header, page host, diagnostics drawer, keyboard shortcuts
    Services/                 AppHost, OverlayService, AutomaticStartWatcher, ThemeService/WindowChrome, TrayService
    ViewModels/               one view model per page + FeatureCatalog
    Views/                    Dashboard, Applications, Controllers, Profiles, Settings, About, dialogs,
                              ControllerArtwork (vector pad designs for diagnostics)
    Themes/                   Dark.xaml, Light.xaml palettes and Controls.xaml styles
    Infrastructure/           ObservableObject, RelayCommand, converters
    Assets/                   icon.ico, icon.png, tray icons
  InputSplit.Smoke/           headless end-to-end harness (exit code 0 = pass)
  InputSplit.Tests/           console test runner (36 tests) + fake helper child process
```

## What is in this build

- **Dashboard** — pick a game, controller slot and screen; toggle the protections; start/stop
  with the risk confirmation for protected titles; live status, elapsed time, per-feature
  states, counters, detected APIs, warnings, limitations and a live diagnostics card. With
  **Two players** on, a Player 1 / Player 2 tab bar sits above the card: each tab has its
  own game, controller, screen, protections and start/stop command driven by
  `SeatCoordinator`, and the second tab also shows while its seat is not idle (for
  example, a finished game that has not been dismissed).
- **Diagnostics** — the drawer has Log, Session, System and **Controllers** tabs. Controllers
  lists every connected pad with original vector artwork that follows the active theme:
  Xbox Series, Xbox One, Xbox 360, DualSense, DualShock 4, DualShock 3, Switch Pro and a
  generic pad. Each card carries slot and transport pills, bridged/translated/touchpad badges,
  battery or USB power, and the tab shows an empty state when nothing is connected.
- **Applications** — searchable game/window list with a likely-games filter, refresh, save the
  selected game as a profile, and open diagnostics.
- **Controllers** — XInput slots 1 to 4, HID controller list, pad bridge toggle, live test
  (theme-aware controller artwork highlighting live buttons, D-pad, sticks, triggers, guide
  and touchpad contacts, with slot/transport/role badges, touchpad view and polling rate),
  deadzone sliders, button swap and remap, per-player slot order, keyboard capture/presets,
  and behaviour toggles.
- **Profiles** — per-app profiles, a Steam/Epic/GOG library picker, a profile editor, playtime
  totals and compatibility history; profiles apply to the Dashboard, switching to the free
  seat while the shown player is playing.
- **Settings** — close to tray, start minimized, launch at login, notifications, verbose
  logging, show all windows, emergency/controller shortcuts, rumble feedback, pad bridge,
  anti-cheat protection (with a ban-risk confirmation
  before turning it off), restore on exit, two-player preference, default protections, theme
  (dark/light/system), updates note, diagnostics actions and folder shortcuts. Every change is
  saved to the shared `settings.json`.
- **Logs** — live tail of the app, helper and hook log with level filter and copy.
- **About** — versions, helper status, Windows build, elevation state, hook DLL status,
  emergency hotkey, diagnostics actions, project links, credits and data/log paths.
- **Shell** - single instance, close-to-tray with an InputSplit hint toast on the first close
  each launch, compact animated toasts for status events (rounded accent pill, countdown
  track that slows under the pointer, dismiss button, opens the window), rounded dark tray
  menu (InputSplit header and status row, Open
  InputSplit, Play profile submenu with recent profiles, Stop isolation while live, Settings,
  Exit InputSplit), dark title bars, compact notifications (tray toast, on-screen notice banner
  and in-app toast), controller shortcut handling with rumble feedback, onboarding guide,
  diagnostics drawer, and ordered shutdown that stops isolation and the helper. The window
  remembers its last size, position and maximized state on a fresh launch, clamped to the
  current desktop if a monitor was removed or the resolution changed. Page timers and polling run
  only while the window is visible, and hiding or minimizing returns resident pages to Windows
  until it is shown again.
- **Motion** — short opacity/transform transitions across the shell: staggered page entry and
  directional page swaps, a sidebar selection pill that glides from the previous tab to the new
  one (up, down, or across a jump, and never jumps when cycling quickly), dialog open pop,
  onboarding step slides and animated progress dots,
  button press springs, sliding toggle switches and check marks, crossfading segments, tabs,
  combo popups and focused fields, animated diagnostics drawer and log tabs, toast/notice
  fades, and a skeleton pulse only while applications load. Everything respects Windows'
  "Show animations in Windows" setting and stops when idle (no looping background motion).
- **On-screen notices and Game Bar block** — while a seat is live, a click-through notice on
  that game's screen reports controller disconnect, reconnect and low battery, and the
  Xbox-button Game Bar shortcut is disabled until isolation stops (restored on Stop/Exit and
  recovered on the next start after a crash).
- **Shared state** — the same `%APPDATA%\inputsplit\` data as the Electron build: settings,
  profiles, playtime, compatibility history and logs. Unknown keys and `gamepadTuning`
  survive a round trip (covered by the smoke harness).

Deferred to later desktop updates: built-in updater (the Settings page links to the releases
page instead). Two-player seats are wired through the shell: `InputSplit.Core`'s seat rules
and `SeatCoordinator` drive the dashboard Player 1 / Player 2 tabs, automatic start, the FPS
overlay, profile apply, tray stop-all and the controller shortcuts (a shortcut stops the seat
locked to its controller). Controller warnings on the game's screen and the Xbox-button Game Bar
block are implemented too: `Services/ControllerAlertService.cs` listens to the helper's
`controllersChanged` events and shows the notice on the game's monitor, and `GameBarGuard`
clears the user-level Game Bar shortcut while a seat is live.

To install, copy the staged folder to `%LOCALAPPDATA%\Programs\InputSplit` and point a shortcut
at `InputSplit.exe`. `uninstall.ps1` next to the executable removes the installed copy, its
shortcuts and the per-user uninstall entry while keeping `%APPDATA%\inputsplit\`.

## Testing

```powershell
cd InputSplit\desktop
dotnet run --project src\InputSplit.Tests\InputSplit.Tests.csproj -c Release --disable-build-servers
dotnet run --project src\InputSplit.Smoke\InputSplit.Smoke.csproj -c Release --disable-build-servers
```

`build.ps1` and the commands above pass `--disable-build-servers` (and `build.ps1` sets
`MSBUILDDISABLENODEREUSE` and `DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER`) so MSBuild worker nodes,
the MSBuild server and the Roslyn compiler server do not linger as stray `dotnet` processes.
To clean up servers left by earlier builds, run `dotnet build-server shutdown`.

`InputSplit.Tests` is a console runner (36 tests) covering the model and status rules,
settings/profile/playtime/compatibility stores (including remembered `windowBounds`), sessions
and helper client against a fake helper (the test executable re-launched with `--fake-helper`),
controller model resolution for direct, translated and bridged pads, window placement clamping,
and seat rules and coordinator.

`InputSplit.Smoke` launches the real helper, completes `hello`, pings it, lists windows,
controllers and displays, toggles the pad bridge, stops the helper and round-trips
`settings.json` (including keys the desktop shell does not edit). It prints `smoke: PASS` on
success. The expected focus is described in `..\docs\TESTING.md`.

## Notes

- Data and logs are shared with the Electron build: `%APPDATA%\inputsplit\`.
- The helper is located through `INPUTSPLIT_HELPER_PATH` first, then `native\` next to the
  executable, then `resources\native\` and `native\build\bin\` above the output folder.
- `Retry helper` in the header restarts the helper after it crashes or is stopped.
- The controller shortcut (hold LB + RB, then tap View) works in the background; it starts or
  stops isolation through the same view model as the Dashboard button. Hold LB + RB, then tap
  Menu toggles the FPS and input-latency overlay.
