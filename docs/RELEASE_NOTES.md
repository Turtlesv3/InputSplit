# InputSplit 0.1.x release notes

Release notes for the 0.1.x line. GitHub Releases add download links, the zip checksum and
the change list for each release; see the [README](../README.md) for the full feature tour
and limitations.

## What is included

- **WPF desktop app** (.NET 9, `desktop/`, Windows 10/11 x64): the main InputSplit product.
  Dashboard with Player 1 / Player 2 tabs, game and screen pickers, Steam/Epic/GOG library
  import, per-game profiles, controller test with live artwork, polling-rate view, dead
  zones, remapping and controller-as-keyboard, DualShock/DualSense/Switch Pro pad bridge,
  FPS and input-latency overlay, controller alerts and Game Bar block, diagnostics, tray,
  dark/light themes, settings, logs and about.
- **Built-in updates:** checks GitHub Releases, downloads the
  `InputSplit-Desktop-<version>-win-x64.zip` and its `.sha256`, verifies the digest and
  installs it on restart (**Update automatically** in Settings; automatic checks can be turned off).
- **Backup and support:** export/import profiles, person-level settings and play time, and
  **Report a problem** which saves a redacted diagnostics report and opens a prefilled GitHub
  issue.
- **Packaging:** one self-contained single-file `InputSplit.exe` (WPF shell, .NET runtime,
  helper, pad CLI and hook DLLs embedded; native files extracted to
  `%LOCALAPPDATA%\InputSplit\native\<version>`), shipped in
  `InputSplit-Desktop-<version>-win-x64.zip` with `install.ps1`/`install.cmd`/`uninstall.ps1`,
  a per-user install in `%LOCALAPPDATA%\Programs\InputSplit-Desktop`, and generated Scoop
  and winget manifests.
- **Native helper** (`inputsplit-helper.exe`): window, controller, HID and display discovery,
  anti-cheat refusal, injection, per-game session management, emergency hotkey
  (`Ctrl+Alt+Shift+Q`, read from `product.json`) and the control pipe for virtual pads
  (`inputsplit-pad.exe`).
- **Hook DLLs** (`InputSplitHook64.dll`, `InputSplitHook32.dll`): focus-loss shield, focus
  spoofing, XInput slot lock, DirectInput and Raw Input gamepads in the background,
  keyboard/mouse blocking, cursor guard and automatic pass-through when the helper disappears.

## Known limitations

- Controllers read only through Windows.Gaming.Input or GameInput get limited support.
- Controller-as-keyboard works in games that read keys from window messages or key-state
  queries, not in games that read the keyboard through Raw Input or DirectInput.
- Exclusive fullscreen cannot stay active without focus; use borderless windowed.
- The build is not code-signed, so Windows SmartScreen and antivirus software may warn.
