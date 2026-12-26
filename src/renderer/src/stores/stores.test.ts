// @vitest-environment happy-dom
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import type { InputSplitApi } from '@shared/ipc-contract'
import type { Controller, TargetCheck, WindowInfo } from '@shared/domain'
import { DEFAULT_FEATURES, DEFAULT_SETTINGS, IDLE_VIEW } from '@shared/defaults'
import { useBackendStore } from './backend'
import { useDevicesStore } from './devices'
import { useIsolationStore } from './isolation'
import { useProfilesStore } from './profiles'
import { useSettingsStore } from './settings'
import { useUpdatesStore } from './updates'

type Handler = (input: unknown) => unknown
type Listener = (payload: unknown) => void

function installBridge(handlers: Record<string, Handler>) {
  const listeners: Record<string, Listener> = {}
  const invoke = vi.fn(async (channel: string, input: unknown) => {
    const handler = handlers[channel]
    if (!handler) return { ok: true as const, data: undefined }
    try {
      return { ok: true as const, data: await handler(input) }
    } catch (e) {
      const err = e as { code?: string; message?: string }
      return {
        ok: false as const,
        error: { code: err.code ?? 'internalError', message: err.message ?? 'failed' },
      }
    }
  })
  const on = vi.fn((channel: string, listener: Listener) => {
    listeners[channel] = listener
    return () => {
      if (listeners[channel] === listener) delete listeners[channel]
    }
  })
  window.inputsplit = { invoke, on } as unknown as InputSplitApi
  const emit = (channel: string, payload: unknown) => listeners[channel]?.(payload)
  return { invoke, on, emit }
}

function fail(code: string): never {
  throw Object.assign(new Error(code), { code })
}

function deferred<T>() {
  let resolve!: (value: T) => void
  let reject!: (reason: unknown) => void
  const promise = new Promise<T>((res, rej) => {
    resolve = res
    reject = rej
  })
  return { promise, resolve, reject }
}

function makeWindow(pid: number): WindowInfo {
  return {
    hwnd: pid * 10,
    title: `Game ${pid}`,
    className: 'GameWindow',
    pid,
    exePath: `C:\\Games\\game${pid}.exe`,
    exeName: `game${pid}.exe`,
    architecture: 'x64',
    accessible: true,
    elevated: false,
    isMinimized: false,
    isForeground: true,
    rect: { x: 0, y: 0, width: 1280, height: 720 },
    monitor: 'DISPLAY1',
    gameScore: 80,
    isLikelyGame: true,
    hints: [],
  }
}

function checkFor(pid: number, blocked = false): TargetCheck {
  return {
    pid,
    exePath: `C:\\Games\\game${pid}.exe`,
    architecture: 'x64',
    blockers: blocked ? [{ code: 'elevated', message: 'Elevated' }] : [],
    warnings: [],
    antiCheat: null,
  }
}

const READY_BACKEND = {
  status: 'ready' as const,
  reason: null,
  simulated: false,
  helperVersion: '1.0.0',
  windowsBuild: 26100,
  isElevated: false,
  hookDllFound: true,
  emergencyHotkey: null,
  emergencyHotkeyRegistered: true,
}

beforeEach(() => {
  setActivePinia(createPinia())
})

describe('isolation store', () => {
  it('discards a compatibility check whose target was cleared while it ran', async () => {
    const pending = deferred<TargetCheck>()
    installBridge({ 'windows:checkTarget': () => pending.promise })
    const isolation = useIsolationStore()

    const run = isolation.selectTarget(makeWindow(1))
    expect(isolation.checking).toBe(true)
    isolation.clearTarget()
    expect(isolation.checking).toBe(false)
    pending.resolve(checkFor(1, true))
    await run

    expect(isolation.check).toBeNull()
    expect(isolation.checking).toBe(false)
    expect(isolation.selection.target).toBeNull()
  })

  it('keeps the newest check result when an older check responds last', async () => {
    const first = deferred<TargetCheck>()
    const second = deferred<TargetCheck>()
    installBridge({
      'windows:checkTarget': (pid) => (pid === 1 ? first.promise : second.promise),
    })
    const isolation = useIsolationStore()

    const runFirst = isolation.selectTarget(makeWindow(1))
    const runSecond = isolation.selectTarget(makeWindow(2))
    second.resolve(checkFor(2))
    await runSecond
    expect(isolation.check?.pid).toBe(2)

    first.resolve(checkFor(1, true))
    await runFirst
    expect(isolation.check?.pid).toBe(2)
    expect(isolation.check?.blockers).toHaveLength(0)
    expect(isolation.checking).toBe(false)
  })

  it('ignores a second start while one is already in flight', async () => {
    const start = deferred<typeof IDLE_VIEW>()
    const bridge = installBridge({
      'windows:checkTarget': (pid) => checkFor(pid as number),
      'isolation:start': () => start.promise,
    })
    useBackendStore().state = READY_BACKEND
    const isolation = useIsolationStore()
    await isolation.selectTarget(makeWindow(1))
    expect(isolation.cannotStartReason).toBeNull()

    const first = isolation.start()
    const second = isolation.start()
    expect(isolation.busy).toBe(true)
    expect(
      bridge.invoke.mock.calls.filter(([channel]) => channel === 'isolation:start'),
    ).toHaveLength(1)

    start.resolve({ ...IDLE_VIEW, phase: 'starting' })
    await Promise.all([first, second])
    expect(isolation.busy).toBe(false)
  })

  it('reports a failed stop instead of leaving an unhandled rejection', async () => {
    installBridge({ 'isolation:stop': () => fail('helperExited') })
    const isolation = useIsolationStore()
    isolation.seats[0]!.view = { ...IDLE_VIEW, phase: 'running' }

    await expect(isolation.stop()).resolves.toBeUndefined()
    expect(isolation.busy).toBe(false)
    expect(isolation.actionError).toBe('helperExited')
  })

  it('clears a failed dismiss error instead of rejecting', async () => {
    installBridge({ 'isolation:dismiss': () => fail('sessionNotFound') })
    const isolation = useIsolationStore()
    isolation.seats[0]!.view = { ...IDLE_VIEW, phase: 'failed' }

    await expect(isolation.dismiss()).resolves.toBeUndefined()
    expect(isolation.actionError).toBe('sessionNotFound')
  })

  it('drops a compatibility check when the seat adopts a session started elsewhere', async () => {
    const pending = deferred<TargetCheck>()
    const bridge = installBridge({
      'windows:checkTarget': () => pending.promise,
      'isolation:get': () => [IDLE_VIEW, IDLE_VIEW],
    })
    const isolation = useIsolationStore()
    await isolation.init()

    const run = isolation.selectTarget(makeWindow(1))
    expect(isolation.checking).toBe(true)
    const other = makeWindow(2)
    bridge.emit('isolation:changed', {
      seat: 0,
      view: {
        ...IDLE_VIEW,
        phase: 'checking',
        target: {
          pid: other.pid,
          hwnd: other.hwnd,
          title: other.title,
          exeName: other.exeName,
          exePath: other.exePath,
        },
        features: [],
      },
    })
    expect(isolation.selection.target?.pid).toBe(2)
    expect(isolation.check).toBeNull()
    expect(isolation.checking).toBe(false)

    pending.resolve(checkFor(1, true))
    await run
    expect(isolation.check).toBeNull()
    expect(isolation.checking).toBe(false)
  })

  it('reports a starting backend and a disabled second seat as cannot-start reasons', () => {
    installBridge({})
    const isolation = useIsolationStore()
    const backend = useBackendStore()
    backend.state = { ...READY_BACKEND, status: 'starting' }
    expect(isolation.cannotStartReason).toBe('backendStarting')

    backend.state = READY_BACKEND
    isolation.setActiveSeat(1)
    expect(isolation.cannotStartReason).toBe('twoPlayersOff')
  })
})

describe('devices store', () => {
  it('resets the test slot when starting the controller test fails', async () => {
    installBridge({ 'controllers:startTest': () => fail('forbidden') })
    const devices = useDevicesStore()

    await expect(devices.startTest(1)).rejects.toThrow()
    expect(devices.testSlot).toBeNull()
    expect(devices.testState).toBeNull()
  })

  it('stops showing "measuring" when the polling rate request fails', async () => {
    installBridge({ 'controllers:measureRate': () => fail('forbidden') })
    const devices = useDevicesStore()

    await expect(devices.measurePollingRate(2)).rejects.toThrow()
    expect(devices.pollingRate).toBeNull()
  })

  it('keeps the controller list when only the display lookup fails', async () => {
    const controller: Controller = {
      slot: 0,
      connected: true,
      kind: 'gamepad',
      wireless: true,
      battery: null,
    }
    installBridge({
      'controllers:list': () => [controller],
      'displays:list': () => fail('helperTimeout'),
    })
    const devices = useDevicesStore()

    await expect(devices.refresh()).rejects.toThrow()
    expect(devices.controllers).toEqual([controller])
    expect(devices.loaded).toBe(true)
  })
})

describe('updates and settings stores', () => {
  it('stores an update check failure instead of rejecting', async () => {
    installBridge({ 'updates:check': () => fail('helperTimeout') })
    const updates = useUpdatesStore()

    await expect(updates.check()).resolves.toBeUndefined()
    expect(updates.error).toBe('helperTimeout')
  })

  it('rolls back an optimistic setting when saving it fails', async () => {
    installBridge({ 'settings:update': () => fail('invalidInput') })
    const settings = useSettingsStore()
    const before = settings.settings.theme

    const pending = settings.update({ theme: 'light' })
    expect(settings.settings.theme).toBe('light')
    await expect(pending).rejects.toThrow()
    expect(settings.settings.theme).toBe(before)
  })

  it('rolls back only the failed keys, keeping another optimistic setting', async () => {
    installBridge({
      'settings:update': (patch) => {
        const keys = patch as Record<string, unknown>
        if ('theme' in keys) return fail('invalidInput')
        return { ...DEFAULT_SETTINGS, ...keys }
      },
    })
    const settings = useSettingsStore()
    const before = settings.settings.theme

    const first = settings.update({ theme: 'light' })
    const second = settings.update({ closeToTray: false })
    await expect(first).rejects.toThrow()
    expect(settings.settings.theme).toBe(before)
    expect(settings.settings.closeToTray).toBe(false)

    await second
    expect(settings.settings.closeToTray).toBe(false)
  })
})

describe('profiles store', () => {
  it('returns the saved profile even when the follow-up refresh fails', async () => {
    const saved = {
      id: 'p1',
      name: 'Game',
      exeName: 'game.exe',
      exePath: 'C:\\Games\\game.exe',
      controllerSlot: null,
      displayId: null,
      displayName: null,
      moveWindow: true,
      restoreOnExit: true,
      features: { ...DEFAULT_FEATURES },
      autoStart: false,
      createdAt: '2026-01-01T00:00:00.000Z',
      updatedAt: '2026-01-01T00:00:00.000Z',
      lastUsedAt: null,
    }
    installBridge({
      'profiles:save': () => saved,
      'profiles:list': () => fail('helperTimeout'),
    })
    const profiles = useProfilesStore()

    const input = {
      id: null,
      name: saved.name,
      exeName: saved.exeName,
      exePath: saved.exePath,
      controllerSlot: null,
      displayId: null,
      displayName: null,
      moveWindow: true,
      restoreOnExit: true,
      features: { ...DEFAULT_FEATURES },
      autoStart: false,
    }
    await expect(profiles.save(input)).resolves.toEqual(saved)
    expect(profiles.profiles).toEqual([])
  })
})
