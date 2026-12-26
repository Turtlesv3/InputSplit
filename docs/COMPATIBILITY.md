# Compatibility matrix

Only results observed on real Windows hardware are listed here. Procedure: `docs/TESTING.md`.

Legend: ✅ works · ⚠️ partially · ❌ does not work · — not tested

## Owner report (2026-10-14)

The project owner ran the procedure from `docs/TESTING.md` on real Windows with an Xbox
controller. Summary as reported: **everything works, but only in single-player games**, which
matches the documented scope (anti-cheat protected and online multiplayer games are refused or
not supported, see the last section). Per-experiment results, the Windows build and the exact
games tested were not recorded yet; the tables below stay at "—" until they are.

## Owner report (2026-10-15)

Second real-world test on the latest release: two people used one PC at the same time, one
playing on the TV with a controller and the other working on the monitors. Reported result:
everything works well.

## Windows behaviour (Probe)

| Experiment | Windows 10 | Windows 11 | Notes |
|------------|------------|------------|-------|
| E1 XInput delivered in background without InputSplit | — | — | |
| E3 focus loss hidden | — | — | |
| E4 controller in background | — | — | |
| E5 keyboard isolation | — | — | |
| E6 mouse isolation / no click activation | — | — | |
| E7 clean stop (50 cycles) | — | — | |
| E8 fail-safe (helper killed / hotkey) | — | — | |
| E9 anti-cheat refusal | — | — | |

## Games

| Game | Engine / input | Version / store | Mode | Background controller | No pause | Audio | Keyboard isolated | Mouse isolated | Result | Tester / date |
|------|----------------|-----------------|------|----------------------|----------|-------|-------------------|----------------|--------|---------------|
| — | | | | | | | | | | |

| Call of Duty: Black Ops II – Zombies (`t6zm.exe`, app 212910) | IW 5 / XInput 1.3 (`XInputGetState` polled every frame) | Steam, current build, Windows 11 26300 | Zombies menu | ❌ with Steam Input on: Steam owns the pad over HIDAPI (`Steam Controller reserving XInput slot 0`), sees the real foreground leave the game and flips the controller to its Desktop Layout (app 413080), so the virtual XInput pad keeps reporting connected but idle. Game polls the hooked `XInputGetState` at ~511 reads/s and gets neutral state. Workaround: Steam → game → Properties → Controller → Disable Steam Input for the game. | — | — | — | — | Diagnosed 2026-12-21 from `Steam\logs\controller.txt` activation flips (212910 ↔ 413080) and live process inspection; Turtle Beach Stealth Ultra (Xbox mode, `045E:02FF`, native XInput slot 0). Physical XInput without Steam Input not yet retested live. | owner test + agent diagnosis / 2026-12-20/21 |

## Built-in list

`desktop/src/InputSplit.Core/CompatCatalog.cs` labels launchers and online games in the game picker and
refuses games whose anti-cheat is invisible on disk (Valve Anti-Cheat, Roblox Hyperion).
Per-game protection presets belong there too, but only for games verified in the table
above. InputSplit also remembers locally how each game behaved the last time
(`compat-history.json` in `%APPDATA%\inputsplit\`; executable names only).

## Known incompatible by design

| Category | Why |
|----------|-----|
| Anti-cheat protected games (EAC, BattlEye, Vanguard, …) | InputSplit refuses to inject while anti-cheat protection is on (the default). With it off, the user is warned about bans before every start. |
| Games reading controllers only via Windows.Gaming.Input | The API delivers input to the focused window only. |
| Games using GameInput without background focus policy | No background input by default. |
| Exclusive fullscreen | Windows leaves exclusive fullscreen on focus loss; use Borderless Windowed. |
| Games running as administrator | Run InputSplit as administrator too, or start the game normally. |
