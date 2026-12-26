# InputSplit 0.1.x — release notes

Release notes for the 0.1.x line. GitHub Releases add download links, the installer checksum
and the change list for each release; see the [README](../README.md) for the full feature
tour and limitations.

## What is included

- **Electron + Vue 3 desktop app** (Windows 10/11 x64): dashboard, game picker, controller
  test, screen picker, per-game profiles, Steam/Epic/GOG library import, two-player seats,
  controller-as-keyboard, DualShock/DualSense/Switch Pro pad bridge, FPS and input-latency
  overlay, diagnostics, tray, updates, dark and light themes.
- **WPF desktop shell** (.NET 9, `desktop/`): uses the same helper, hook DLLs and
  `%APPDATA%\inputsplit\` data; dashboard with Player 1 / Player 2 tabs, applications,
  controllers, profiles, settings, logs, about, controller alerts, Game Bar block and a smoke
  harness.
- **Native helper** (`inputsplit-helper.exe`): window, controller, HID and display discovery,
  anti-cheat refusal, injection, per-game session management, emergency hotkey
  (Ctrl+Alt+Shift+Q) and the control pipe for virtual pads (`inputsplit-pad.exe`).
- **Hook DLLs** (`InputSplitHook64.dll`, `InputSplitHook32.dll`): focus-loss shield, focus
  spoofing, XInput slot lock, DirectInput and Raw Input gamepads in the background,
  keyboard/mouse blocking, cursor guard and automatic pass-through when the helper disappears.

## Known limitations

- Controllers read only through Windows.Gaming.Input or GameInput get limited support.
- Controller-as-keyboard works in games that read keys from window messages or key-state
  queries, not in games that read the keyboard through Raw Input or DirectInput.
- Exclusive fullscreen cannot stay active without focus; use borderless windowed.
- The installer is not code-signed, so Windows SmartScreen and antivirus software may warn.
- The WPF shell has no built-in updater yet (Settings links to the releases page).
