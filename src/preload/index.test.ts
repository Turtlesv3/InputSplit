import { beforeEach, describe, expect, it, vi } from 'vitest'
import { EVENT_CHANNEL_NAMES, INVOKE_CHANNEL_NAMES } from '../shared/channels'

type Result = { ok: true; data: unknown } | { ok: false; error: { code: string; message: string } }
type Bridge = {
  invoke(channel: string, input?: unknown): Promise<Result>
  on(channel: string, listener: (payload: unknown) => void): () => void
}

const mocks = vi.hoisted(() => ({
  exposed: null as unknown,
  invoke: vi.fn(),
  on: vi.fn(),
  removeListener: vi.fn(),
}))

vi.mock('electron', () => ({
  contextBridge: {
    exposeInMainWorld: (_key: string, api: unknown) => {
      mocks.exposed = api
    },
  },
  ipcRenderer: {
    invoke: mocks.invoke,
    on: mocks.on,
    removeListener: mocks.removeListener,
  },
}))

import './index'

const bridge = () => mocks.exposed as Bridge
const invokeChannel = INVOKE_CHANNEL_NAMES[0]!
const eventChannel = EVENT_CHANNEL_NAMES[0]!

beforeEach(() => {
  vi.clearAllMocks()
})

describe('preload bridge', () => {
  it('forwards whitelisted invoke calls and their typed result', async () => {
    mocks.invoke.mockResolvedValue({ ok: true, data: { value: 1 } })
    await expect(bridge().invoke(invokeChannel, { a: 1 })).resolves.toEqual({
      ok: true,
      data: { value: 1 },
    })
    expect(mocks.invoke).toHaveBeenCalledWith(invokeChannel, { a: 1 })
  })

  it('rejects unknown invoke channels without asking the main process', async () => {
    await expect(bridge().invoke('not:a-channel')).resolves.toMatchObject({
      ok: false,
      error: { code: 'forbidden' },
    })
    expect(mocks.invoke).not.toHaveBeenCalled()
  })

  it('returns an error result when the IPC call itself rejects', async () => {
    mocks.invoke.mockRejectedValue(new Error('No handler registered'))
    await expect(bridge().invoke(invokeChannel)).resolves.toEqual({
      ok: false,
      error: { code: 'internalError', message: 'No handler registered' },
    })
  })

  it('subscribes to whitelisted events and unsubscribes once', () => {
    const listener = vi.fn()
    const off = bridge().on(eventChannel, listener)
    expect(mocks.on).toHaveBeenCalledWith(eventChannel, expect.any(Function))
    const wrapped = mocks.on.mock.calls[0]![1] as (event: unknown, payload: unknown) => void
    wrapped({}, { hello: 'world' })
    expect(listener).toHaveBeenCalledWith({ hello: 'world' })
    expect(() => bridge().on('not:an-event', listener)).toThrow('Unknown event not:an-event')
    off()
    expect(mocks.removeListener).toHaveBeenCalledWith(eventChannel, wrapped)
  })
})
