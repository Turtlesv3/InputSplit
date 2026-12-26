# Pad bridge and virtual controllers

InputSplit's helper can expose PlayStation, Nintendo and agent-created controllers to
isolated games as XInput controllers without installing a driver or creating a system
device. Only games running inside an InputSplit isolation session with the hook DLL loaded
see them.

## Physical controllers (pad bridge)

When the `padBridge` setting is on (`Controllers → Pad bridge` in the app, or
`setPadBridge` over the helper's stdio protocol), the helper opens DualShock 3/4,
DualSense and Switch Pro controllers over HID. Each one gets a free XInput slot that no
real XInput pad uses; the hook answers `XInputGetState` from the shared bridge section and
forwards `XInputSetState` vibration requests back to the pad. Battery, wireless flag and
controller name are reported in `listControllers` (`bridged: true`).

The bridge section is a named shared-memory mapping (`hook_protocol.h`, protocol v9).
Its header carries `magic`, `version`, `ownerPid`, `generation`, `ownerStartTime`,
`heartbeat` and `heartbeatIntervalMs`. The helper refreshes the heartbeat every scanner
tick (~100 ms); the hook treats the bridge as stale when the header is invalid, `ownerPid`
is 0, or the heartbeat is older than about 5 s, and revalidates on a timer. Restarting
either the app/helper or the hook therefore reconnects without a game restart.

Only one helper owns the bridge section at a time. A second helper that sees a live
owner (matching process and fresh heartbeat) leaves the section untouched and stays
disabled instead of resetting the owner's slots; a crashed or stale owner is taken over
on the next enable. Tests can redirect the helper to their own section by setting
`INPUTSPLIT_PAD_BRIDGE_NAME` (for example `Local\InputSplit.PadBridge.Smoke.1234`).

## Virtual controllers for agents

The helper also hosts virtual pads. A virtual pad occupies a free XInput slot, survives
across hook sessions, and is visible only to isolated games. Its owner process is
tracked: when the owner exits, the helper releases the pad automatically. Disabling the
pad bridge releases every virtual pad.

Two entry points exist:

- **Control pipe** `\\.\pipe\InputSplit.Control` — local NDJSON, same request/response
  lines as the helper's stdio protocol. The ACL allows only the current user and SYSTEM.
  Exposed methods: `hello`, `ping`, `listControllers`, `listVirtualPads`,
  `createVirtualPad`, `updateVirtualPad`, `destroyVirtualPad`, `rumble`. Every request is
  attributed to the client process (from `GetNamedPipeClientProcessId`); mutating
  methods require the caller (or an explicit `ownerPid`) to match the pad's owner. Request
  lines are capped at 1 MiB (`invalidRequest` above that) and at most 16 connections are
  served at once.
- **`inputsplit-pad.exe`** — a small CLI wrapper around the control pipe, embedded in
  the app and extracted next to `inputsplit-helper.exe` under
  `%LOCALAPPDATA%\InputSplit\native\<version>\inputsplit-pad.exe`. Run
  `inputsplit-pad --help` for the full option list.

### Quick start

```powershell
$cli = (Get-ChildItem "$env:LOCALAPPDATA\InputSplit\native" | Sort-Object Name | Select-Object -Last 1 | ForEach-Object { Join-Path $_.FullName 'inputsplit-pad.exe' })

# A virtual pad owned by this shell. In an agent, point --owner-pid (or the
# INPUTSPLIT_PAD_OWNER_PID environment variable) at a long-lived process you control.
& $cli create --slot 0 --name "Agent pad" --owner-pid $PID

# XInput button mask, triggers 0..255, sticks -32768..32767. Fields are partial.
& $cli update --slot 0 --owner-pid $PID --buttons 0x1000 --left-trigger 200 --lx 12000

# Read the latest vibration request the game sent to the pad (sequence changes on update).
& $cli rumble --slot 0 --owner-pid $PID

# Stream pad state lines into the pad; print rumble events as they arrive.
'{"buttons":4096,"leftTrigger":200}
{"thumbLX":12000,"thumbLY":-8000}' | & $cli feed --slot 0 --create --rumble

& $cli list                       # controllers (merged slots) + virtualPads
& $cli destroy --slot 0 --owner-pid $PID
```

Ownership resolution for `create`, `update` and `destroy`: `--owner-pid`, then
`INPUTSPLIT_PAD_OWNER_PID`, then the CLI's parent process (so commands run from the same
agent shell usually share an owner). `feed` defaults to its own process when neither is
set; pass `--owner-pid` to a long-lived process if other commands should control the pad
while `feed` runs. `rumble --follow` polls a pad without owning it.

Over stdio (`HelperClient.RequestAsync` or raw NDJSON to the helper), `createVirtualPad`
without `ownerPid` defaults to the helper PID and is trusted like every other stdio call.

### JSON shapes

Virtual pad (returned by `createVirtualPad`, `updateVirtualPad`, and in
`listVirtualPads.virtualPads`):

```json
{
  "slot": 0,
  "vendorId": 1118,
  "productId": 746,
  "name": "Agent pad",
  "ownerPid": 3500,
  "connected": true,
  "virtual": true,
  "touchpad": true,
  "wireless": false,
  "battery": { "type": "wired", "level": "full" },
  "state": {
    "buttons": 4096,
    "leftTrigger": 200,
    "rightTrigger": 0,
    "thumbLX": 12000,
    "thumbLY": 0,
    "thumbRX": 0,
    "thumbRY": 0,
    "packet": 2,
    "touchpad": {
      "click": false,
      "width": 1920,
      "height": 1080,
      "contacts": [
        { "id": 0, "active": true, "x": 960, "y": 540 },
        { "id": 1, "active": false, "x": 0, "y": 0 }
      ]
    }
  },
  "rumble": { "left": 0, "right": 0, "sequence": 0 }
}
```

Defaults: slot chosen from the first free one (real XInput slots and bridge-used slots
are skipped), vendor `0x045E`, product `0x02EA`, name `"Virtual pad"`, connected `true`,
wired/full battery. `packet` advances only when a state field actually changes.

`listControllers` merges bridged/virtual metadata into the slot entry (`connected`,
`bridged: true`, `virtual`, `name`, `ownerPid`, `touchpad`) and also returns `bridged`
with every bridge/virtual entry. `controllersChanged` events fire when a virtual pad is
created, destroyed, connected/disconnected or the bridge toggles (not on every state
update).

## Shared player 1 (slot lock)

When a game is isolated with a controller slot and the `xinputSlotLock` feature is
active, the hook maps the game's XInput user 0 to that slot and reports users 1-3 as not
connected. Every connected controller still drives that one player: the chosen slot plus
any other real XInput pad and any bridged PlayStation pad or virtual pad (an agent's pad)
are merged on each `XInputGetState`/`XInputGetStateEx` read:

- buttons are OR'd together and triggers take the stronger value,
- each stick follows whichever controller deflects it further (the chosen slot wins ties),
- `XInputSetState` vibration goes to every connected controller, and
- if the chosen slot disconnects, any remaining controller still plays.

Without the slot lock ("Any controller") controllers stay separate XInput slots, as before,
for games that support local multiplayer.

## Touchpad

XInput has no touchpad field, so the touch surface stays in the helper. PlayStation
controllers and virtual pads report `touchpad: true` (bool) in `listControllers` slot
entries and `bridged` entries. `bridged` entries carry the live state at
`state.touchpad` for both physical PlayStation controllers and virtual pads; physical
controllers also stream it on the live-test `controllerState` event.

```json
{
  "click": false,
  "width": 1920,
  "height": 1080,
  "contacts": [
    { "id": 0, "active": true, "x": 960, "y": 540 },
    { "id": 1, "active": false, "x": 0, "y": 0 }
  ]
}
```

- `width`/`height` are the touch surface coordinate space (1..4096).
- At most two contacts; `id` is 0..127, `x`/`y` are 0..4095, `active` says whether the
  contact is down.
- DualShock 4 uses 1920×943 and DualSense 1920×1070, decoded from the HID input
  reports (USB `0x01` / Bluetooth `0x11` for DS4; USB `0x01` / alternate and Bluetooth
  `0x31` for DualSense). `click` is the touchpad click button; short reports may carry
  the click without contacts.
- Virtual pads default to a 1920×1080 surface with two inactive contacts.

`createVirtualPad` and `updateVirtualPad` accept a partial `touchpad` object: `click`,
`width`, `height` and `contacts` (an element may omit `id`, `active`, `x`, `y`). An
update only advances the virtual pad's `packet` when something changes; a touchpad-only
update keeps buttons, triggers and sticks intact.

The helper's `controllerState` event (live controller test) includes `touchpad` when
the slot supports it, in the same shape. Physical controllers advance `packet` on every
input report; virtual pads advance it when any state, including the touchpad, changes.

CLI (`inputsplit-pad.exe`): `--touch-click BOOL`, `--touch-width N`, `--touch-height N`,
`--touch-x N`, `--touch-y N`, `--touch-active BOOL`, `--touch-id N`, plus
`--touch2-x`, `--touch2-y`, `--touch2-active`, `--touch2-id` for contact 2. `--touch-x`
or `--touch-y` makes that contact active unless `--touch-active` overrides it. `feed`
lines accept the same `touchpad` object.

Error codes: `padBridgeDisabled`, `slotInUse`, `noFreeSlot`, `ownerRequired`,
`ownerNotFound`, `notOwner`, `virtualPadNotFound`, `invalidParams`,
`helperUnavailable` (CLI when the helper is not running).

### Notes and limits

- Virtual pads only reach games that have the InputSplit hook loaded (isolated sessions).
  They do not create a system controller and are invisible to the Windows desktop.
- State changes are data-only: a game polls the shared section through XInput, so set
  state before/while the game reads it. There is no synthetic OS input event.
- The control pipe is per-session and local-only (`PIPE_REJECT_REMOTE_CLIENTS`); there is
  no TCP listener.
