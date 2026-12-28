# InputSplit desktop (WPF, .NET 9)

InputSplit's main desktop app: a native WPF shell (`InputSplit.exe`) driving the C++
helper (`inputsplit-helper.exe`) and hook DLLs (`InputSplitHook64.dll` /
`InputSplitHook32.dll`) over the NDJSON stdio protocol. Product identity, version, URLs,
install folder, emergency hotkey and native file names all come from `product.json` at the
repository root; MSBuild injects them as assembly metadata and `ProductInfo` exposes them to
the app and scripts.

## Requirements

- Windows 10 1809 or later, x64
- Visual Studio 2022 17.12+ with the **.NET desktop development** workload, or the .NET 9 SDK
- Native binaries staged in `resources\native\` (`npm run build:native` from the repository
  root); in development `native\build\bin\` is also found
- Node.js 22+ only for the repository scripts (`build:native`, tests, release manifests); the
  scripts have no npm dependencies

There are no NuGet package references: WPF, WinForms (tray icon only) and `System.Text.Json`
ship with the .NET 9 SDK. `NuGet.Config` clears machine-wide fallback folders so restore does
not depend on unrelated Visual Studio extensions.

## Build and run

Open `InputSplit.sln` in Visual Studio 2022 and press F5, or from a terminal:

```powershell
dotnet build desktop\InputSplit.sln -c Release
dotnet run --project desktop\src\InputSplit.App\InputSplit.App.csproj -c Release
```

`build.ps1` builds the solution, runs the smoke harness, publishes the app as one
self-contained single-file `InputSplit.exe` (helper, pad CLI and hook DLLs embedded as
resources) and stages it with the installer scripts:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File desktop\build.ps1
# Self-contained release zip + .sha256 in artifacts\:
powershell -NoProfile -ExecutionPolicy Bypass -File desktop\build.ps1 -SelfContained -Package
```

| Switch | Effect |
| --- | --- |
| `-Configuration Debug\|Release` | Build configuration (default `Release`). |
| `-SelfContained` | Publish with the .NET runtime bundled for `-Runtime`. |
| `-Runtime <rid>` | Runtime identifier for the publish and package name (defaults to `runtime` in `product.json`, currently `win-x64`). |
| `-SkipTests` | Skip the smoke harness. |
| `-Package` | Also write `artifacts\<name>-Desktop-<version>-<rid>.zip` and its `.sha256`. |

Staged output under `artifacts\desktop\`:

```
InputSplit.exe
product.json
install.ps1, install.cmd
uninstall.ps1
LICENSE, THIRD_PARTY_NOTICES.md
```

The zip has the same layout with `InputSplit.exe` at its root. `InputSplit.exe` embeds the
native helper, pad CLI and both hook DLLs; on first launch (and after an update) it extracts
them to `%LOCALAPPDATA%\InputSplit\native\<version>`. The native file names are read
from `product.json` (`helperExe`, `padExe`, `hookDll64`, `hookDll32`); `npm test` verifies
they match `nativeFiles`.

## Install, update and uninstall

Extract the release zip and run `install.cmd` (or
`powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1`). It:

1. stops a running installed copy of InputSplit, if any;
2. copies `InputSplit.exe`, `product.json`, `uninstall.ps1`, `LICENSE` and
   `THIRD_PARTY_NOTICES.md` to `%LOCALAPPDATA%\Programs\InputSplit-Desktop`
   (`installDirName` in `product.json`), leaving the installer scripts in the extracted folder;
3. creates Desktop and Start Menu shortcuts and the per-user `Settings › Apps` entry
   (uninstall GUID from `product.json`);
4. starts `InputSplit.exe` unless `-NoLaunch` is passed. `-InstallDir` overrides the target and
   `-NoShortcuts` skips shortcuts.

`uninstall.ps1` in the install folder removes the installed files, shortcuts and uninstall
entry while keeping `%APPDATA%\inputsplit\` (settings, profiles, play time, logs).
`InputSplit.exe` can also be run straight from the extracted folder without installing.

Installed copies check GitHub Releases in the background, download
`<name>-Desktop-<version>-win-x64.zip` and its `.sha256`, verify the SHA-256 digest, extract
to `%TEMP%\InputSplit-update`, and on restart wait for the app to exit, replace the install
folder with robocopy and start the new version. **Update automatically**, **Check now** and
the install-on-restart button in Settings cover automatic checks and updates; the release notes
URL and releases API come from `product.json`.

## Command line switches

| Switch | Effect |
| --- | --- |
| `--hidden`, `--minimized` | Start in the tray without showing the window. |
| `--exit` | Ask the already running instance to stop isolation, stop the helper and exit. |
| *(no switch)* | Open the window; if InputSplit is already running, bring that window to the front. |

## Solution layout

```
InputSplit.sln
NuGet.Config                  no package sources needed beyond the SDK
Directory.Build.props         product metadata from ..\product.json (assembly attributes, runtime id)
build.ps1                     build + smoke + stage + optional self-contained zip package
install.ps1, install.cmd      per-user installer from the extracted release zip
uninstall.ps1                 removes an installed copy, its shortcuts and uninstall entry
src/
  InputSplit.Core/            UI-free library shared by the app, smoke harness and tests
    HelperProtocol.cs         NDJSON wire models, feature names, backend and session states
    HelperClient.cs           helper supervision: ping, back-off restarts, request routing
    IsolationSession.cs       start/stop state machine, session snapshot, ended reasons
    Seats.cs                  two-player seat rules and SeatCoordinator (one session per seat)
    SettingsStore.cs          compatible read/write of %APPDATA%\inputsplit\settings.json
    UserData.cs               profiles, playtime and compatibility history stores
    StoreFiles.cs             atomic JSON writes and corrupt-file quarantine
    GamepadModels.cs          controller model ids, names and translated-slot resolution
    WindowPlacement.cs        saved window bounds clamped to the current desktop
    LibraryScanner.cs         read-only Steam, Epic and GOG installed-game scan
    CompatCatalog.cs          anti-cheat/protected title catalog and outcomes
    ControllerAlerts.cs       low-battery and disconnect notices
    GameBarGuard.cs           Xbox Game Bar shortcut guard while a seat is live
    FrameStats.cs             FPS and input-latency averaging and overlay rows
    Tuning.cs                 gamepad deadzone/remap/keyboard-mapping model
    InputTools.cs             detection of controller remapping tools
    ProductInfo.cs            product.json metadata embedded as assembly attributes
    NativePaths.cs            helper/icon discovery, app data, update cache and log locations
    AppLog.cs                 ring buffer + %APPDATA%\inputsplit\logs\inputsplit.log
    StartupRegistration.cs    HKCU\...\Run entry for "Launch at login"
    BackupService.cs          export/import of profiles, settings and play time
    IssueReport.cs            redacted diagnostics report and prefilled GitHub issue URL
    UpdateService.cs          GitHub Releases check, download and checksum verification
    UpdateInstaller.cs        SHA-256 verify, extract, apply script and restart
  InputSplit.App/             WPF shell (net9.0-windows, WinExe)
    App.xaml(.cs)             startup, single instance, tray wiring, updates, helper/seat events
    MainWindow.xaml(.cs)      sidebar, header, page host, diagnostics drawer, keyboard shortcuts
    Services/                 AppHost, OverlayService, AutomaticStartWatcher, ThemeService/WindowChrome,
                              TrayService, ControllerAlertService, GameBarGuard/RegExeGameBarSetting,
                              NoticeWindows
    ViewModels/               one view model per page + FeatureCatalog
    Views/                    Dashboard, Applications, Controllers, Profiles, Settings, About, Logs,
                              dialogs, ControllerArtwork (vector pad designs), overlap and notice windows
    Themes/                   Dark.xaml, Light.xaml palettes and Controls.xaml styles
    Infrastructure/           ObservableObject, RelayCommand, converters
    Assets/                   icon.ico, icon.png, tray icons
  InputSplit.Smoke/           headless end-to-end harness (exit code 0 = pass)
  InputSplit.Tests/           console test runner (44 tests) + fake helper child process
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
  anti-cheat protection (with a ban-risk confirmation before turning it off), restore on exit,
  two-player preference, default protections, theme (dark/light/system), built-in updates,
  backup export/import, diagnostics actions and folder shortcuts. Every change is saved to
  the shared `settings.json`.
- **Logs** — live tail of the app, helper and hook log with level filter and copy.
- **About** — versions, helper status, Windows build, elevation state, hook DLL status,
  emergency hotkey, diagnostics actions, project links, credits and data/log paths.
- **Updates** — checks GitHub Releases, shows the latest release notes, downloads the
  self-contained zip and `.sha256`, verifies the digest, stages it and applies it on restart.
- **Backup and support** — export/import profiles, person-level settings and play time;
  **Report a problem** builds a redacted diagnostics report, saves it and opens a prefilled
  GitHub issue.
- **Shell** — single instance, close-to-tray with an InputSplit hint toast on the first close
  each launch, compact animated toasts for status events (rounded accent pill, countdown
  track that slows under the pointer, dismiss button, opens the window), rounded dark tray
  menu (InputSplit header and status row, Open InputSplit, Play profile submenu with recent
  profiles, Stop isolation while live, Settings, Exit InputSplit), dark title bars, compact
  notifications (tray toast, on-screen notice banner and in-app toast), controller shortcut
  handling with rumble feedback, onboarding guide, diagnostics drawer, and ordered shutdown
  that stops isolation and the helper. The window remembers its last size, position and
  maximized state on a fresh launch, clamped to the current desktop if a monitor was removed
  or the resolution changed. Page timers and polling run only while the window is visible,
  and hiding or minimizing returns resident pages to Windows until it is shown again.
- **Motion** — short opacity/transform transitions across the shell: staggered page entry and
  directional page swaps, a sidebar selection pill that glides from the previous tab to the new
  one (up, down, or across a jump, and never jumps when cycling quickly), dialog open pop,
  onboarding step slides and animated progress dots, button press springs, sliding toggle
  switches and check marks, crossfading segments, tabs, combo popups and focused fields,
  animated diagnostics drawer and log tabs, toast/notice fades, and a skeleton pulse only
  while applications load. Everything respects Windows' "Show animations in Windows" setting
  and stops when idle (no looping background motion).
- **On-screen notices and Game Bar block** — while a seat is live, a click-through notice on
  that game's screen reports controller disconnect, reconnect and low battery, and the
  Xbox-button Game Bar shortcut is disabled until isolation stops (restored on Stop/Exit and
  recovered on the next start after a crash).
- **Shared state** — `%APPDATA%\inputsplit\`: `settings.json`, profiles, playtime,
  compatibility history, backup exports and logs. Unknown keys and `gamepadTuning` survive a
  round trip (covered by the smoke harness and tests).

## Testing

```powershell
dotnet build desktop\InputSplit.sln -c Release --nologo --disable-build-servers
dotnet run --project desktop\src\InputSplit.Tests\InputSplit.Tests.csproj -c Release --no-build --nologo --disable-build-servers
dotnet run --project desktop\src\InputSplit.Smoke\InputSplit.Smoke.csproj -c Release --no-build --nologo --disable-build-servers
```

`build.ps1` and the commands above pass `--disable-build-servers` (and `build.ps1` sets
`MSBUILDDISABLENODEREUSE` and `DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER`) so MSBuild worker nodes,
the MSBuild server and the Roslyn compiler server do not linger as stray `dotnet` processes.
To clean up servers left by earlier builds, run `dotnet build-server shutdown`.

`InputSplit.Tests` is a console runner (44 tests) covering the model and status rules,
settings/profile/playtime/compatibility stores (including remembered `windowBounds`),
sessions and helper client against a fake helper (the test executable re-launched with
`--fake-helper`), controller model resolution for direct, translated and bridged pads, window
placement clamping, seat rules and coordinator, update check/download/verify/apply staging,
backup export/import, issue report redaction and prefilled URL, input-tool detection,
controller alerts, Game Bar guard and frame statistics.

`InputSplit.Smoke` launches the real helper, completes `hello`, pings it, lists windows,
controllers and displays, toggles the pad bridge, stops the helper and round-trips
`settings.json` (including keys the desktop shell does not edit). It prints `smoke: PASS` on
success. The expected focus is described in `..\docs\TESTING.md`.

## Notes

- Data and logs: `%APPDATA%\inputsplit\`. Update downloads/checksum files:
  `%LOCALAPPDATA%\InputSplit\updates`.
- The helper is located through `INPUTSPLIT_HELPER_PATH` first, then embedded native files
  extracted to `%LOCALAPPDATA%\InputSplit\native\<version>` (preferred over any leftover
  `native\` folder from an older install), then `native\` next to the executable, then
  `resources\native\` and `native\build\bin\` above the output folder.
- `Retry helper` in the header restarts the helper after it crashes or is stopped.
- The controller shortcut (hold LB + RB, then tap View) works in the background; it starts or
  stops isolation through the same view model as the Dashboard button. Hold LB + RB, then tap
  Menu toggles the FPS and input-latency overlay.
