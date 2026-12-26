import { describe, expect, it } from 'vitest'
import { LineSplitter, helperMethods, parseHelperEvent, parseHelperLine } from './protocol'

describe('LineSplitter', () => {
  it('joins partial chunks and drops empty lines', () => {
    const splitter = new LineSplitter()
    expect(splitter.push('{"a":')).toEqual([])
    expect(splitter.push('1}\n\n{"b":2}\r\n{"c"')).toEqual(['{"a":1}', '{"b":2}'])
    expect(splitter.push(':3}\n')).toEqual(['{"c":3}'])
  })
})

describe('parseHelperLine', () => {
  it('recognises results, errors and events', () => {
    expect(parseHelperLine('{"id":1,"result":{"uptimeMs":5}}')).toEqual({
      id: 1,
      result: { uptimeMs: 5 },
    })
    expect(parseHelperLine('{"id":2,"error":{"code":"antiCheat","message":"x"}}')).toEqual({
      id: 2,
      error: { code: 'antiCheat', message: 'x' },
    })
    expect(parseHelperLine('{"event":"ready","data":{"helperVersion":"1","pid":3}}')).toEqual({
      event: 'ready',
      data: { helperVersion: '1', pid: 3 },
    })
  })

  it('rejects garbage', () => {
    expect(parseHelperLine('not json')).toBeNull()
    expect(parseHelperLine('[1,2]')).toBeNull()
  })
})

describe('helper schemas', () => {
  it('accept a real startIsolation result captured from the helper', () => {
    // Captured from the Wine smoke test (docs/TESTING.md).
    const result = {
      active: ['activationShield', 'focusSpoof', 'xinputBackground', 'xinputSlotLock'],
      architectureBits: 64,
      counters: {
        blockedCursorCalls: 0,
        blockedKeyboard: 0,
        blockedMouse: 0,
        swallowedFocusEvents: 0,
        xinputEnableBlocked: 0,
        xinputReads: 0,
      },
      detectedApis: ['xinput'],
      failed: [],
      gameWindow: 65622,
      pid: 32,
      requested: ['activationShield', 'focusSpoof', 'xinputBackground', 'xinputSlotLock'],
      sessionId: 1,
      subclassedWindows: 1,
      updatedAt: 1791987128542,
      xinputSlot: 0,
    }
    expect(helperMethods.startIsolation.result.safeParse(result).success).toBe(true)
  })

  it('validates event payloads and ignores unknown events', () => {
    expect(parseHelperEvent('emergencyStop', { stoppedSessions: 1 })).toEqual({
      name: 'emergencyStop',
      data: { stoppedSessions: 1 },
    })
    expect(parseHelperEvent('emergencyStop', { stoppedSessions: 'x' })).toBeNull()
    expect(parseHelperEvent('somethingNew', {})).toBeNull()
    // Names inherited from Object.prototype are not events and must not throw.
    expect(parseHelperEvent('toString', {})).toBeNull()
    expect(parseHelperEvent('constructor', {})).toBeNull()
    expect(parseHelperEvent('__proto__', {})).toBeNull()
  })

  it('accepts bridged and virtual pad metadata from controllersChanged', () => {
    const state = {
      buttons: 0x1000,
      leftTrigger: 200,
      rightTrigger: 17,
      thumbLX: 12345,
      thumbLY: -2345,
      thumbRX: -32768,
      thumbRY: 32767,
      packet: 3,
    }
    const rumble = { left: 40000, right: 40000, sequence: 2 }
    const virtualPad = {
      slot: 1,
      vendorId: 0x045e,
      productId: 0x02ea,
      name: 'Agent pad',
      ownerPid: 4321,
      connected: true,
      virtual: true,
      wireless: false,
      battery: { type: 'wired', level: 'full' },
      state,
      rumble,
    }
    const event = parseHelperEvent('controllersChanged', {
      controllers: [
        {
          slot: 0,
          connected: false,
          kind: 'unknown',
          wireless: null,
          battery: null,
          vendorId: null,
          productId: null,
          bridged: false,
          virtual: false,
        },
        {
          slot: 1,
          connected: true,
          kind: 'gamepad',
          wireless: false,
          battery: { type: 'wired', level: 'full' },
          vendorId: 0x045e,
          productId: 0x02ea,
          bridged: true,
          virtual: true,
          name: 'Agent pad',
          ownerPid: 4321,
        },
      ],
      hidGamepads: [],
      bridged: [virtualPad],
    })
    expect(event?.name).toBe('controllersChanged')
    if (event?.name === 'controllersChanged') {
      expect(event.data.controllers[1]).toMatchObject({ virtual: true, name: 'Agent pad', ownerPid: 4321 })
      expect(event.data.bridged?.[0]).toMatchObject({ slot: 1, virtual: true, state: { buttons: 0x1000 } })
    }
    expect(helperMethods.listVirtualPads.result.safeParse({ virtualPads: [virtualPad] }).success).toBe(true)
    expect(
      helperMethods.updateVirtualPad.params.safeParse({ slot: 1, buttons: 0x1000, leftTrigger: 255 }).success,
    ).toBe(true)
    expect(helperMethods.updateVirtualPad.params.safeParse({ slot: 1, leftTrigger: 256 }).success).toBe(false)
    const touchpad = {
      click: true,
      width: 1920,
      height: 1080,
      contacts: [
        { id: 0, active: true, x: 960, y: 540 },
        { id: 1, active: false, x: 0, y: 0 },
      ],
    }
    expect(helperMethods.createVirtualPad.result.safeParse(virtualPad).success).toBe(true)
    expect(
      helperMethods.createVirtualPad.result.safeParse({ ...virtualPad, touchpad: true, state: { ...state, touchpad } })
        .success,
    ).toBe(true)
    expect(helperMethods.createVirtualPad.result.safeParse({ ...virtualPad, virtual: false }).success).toBe(false)
    expect(
      helperMethods.updateVirtualPad.params.safeParse({
        slot: 1,
        touchpad: { click: true, contacts: [{ active: true, x: 100, y: 200 }] },
      }).success,
    ).toBe(true)
    expect(
      helperMethods.updateVirtualPad.params.safeParse({
        slot: 1,
        touchpad: { contacts: [{ x: 4096 }] },
      }).success,
    ).toBe(false)
    expect(
      helperMethods.updateVirtualPad.params.safeParse({
        slot: 1,
        touchpad: { contacts: [{}, {}, {}] },
      }).success,
    ).toBe(false)
    const live = parseHelperEvent('controllerState', { slot: 0, connected: true, touchpad })
    expect(live?.name).toBe('controllerState')
    if (live?.name === 'controllerState') expect(live.data).toMatchObject({ touchpad })
    expect(
      parseHelperEvent('controllerState', {
        slot: 0,
        connected: true,
        touchpad: { ...touchpad, contacts: [{ id: 0, active: true, x: 5000, y: 0 }] },
      }),
    ).toBeNull()
    expect(
      helperMethods.destroyVirtualPad.result.safeParse({ slot: 1, destroyed: true }).success,
    ).toBe(true)
  })
})
