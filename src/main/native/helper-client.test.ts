import { spawn } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { Logger } from '../services/logger'
import { HelperClient, type HelperClientOptions } from './helper-client'

const fixture = fileURLToPath(new URL('./__fixtures__/fake-helper.mjs', import.meta.url))
const clients: HelperClient[] = []

function makeClient(mode: string, logger = new Logger(null), options: Partial<HelperClientOptions> = {}) {
  const client = new HelperClient({
    executablePath: fixture,
    logger,
    platform: 'win32',
    spawnProcess: () =>
      spawn(process.execPath, [fixture], {
        stdio: ['pipe', 'pipe', 'pipe'],
        env: { ...process.env, FAKE_MODE: mode },
      }),
    pingIntervalMs: 60_000,
    ...options,
  })
  clients.push(client)
  return client
}

afterEach(async () => {
  await Promise.all(clients.splice(0).map((c) => c.stop()))
})

describe('HelperClient', () => {
  it('is unavailable on non-Windows platforms without spawning anything', async () => {
    const client = new HelperClient({ executablePath: fixture, logger: new Logger(null), platform: 'linux' })
    await client.start()
    expect(client.getState()).toMatchObject({ status: 'unavailable', reason: 'unsupportedPlatform' })
  })

  it('reports a missing helper executable', async () => {
    const client = new HelperClient({
      executablePath: 'C:\\does\\not\\exist.exe',
      logger: new Logger(null),
      platform: 'win32',
    })
    await client.start()
    expect(client.getState()).toMatchObject({ status: 'unavailable', reason: 'helperMissing' })
  })

  it('performs the handshake and exposes helper facts', async () => {
    const client = makeClient('normal')
    await client.start()
    expect(client.getState()).toMatchObject({
      status: 'ready',
      helperVersion: 'fake',
      windowsBuild: 26100,
      emergencyHotkey: 'Ctrl+Alt+Shift+Q',
    })
    expect(await client.request('ping', {})).toEqual({ uptimeMs: 1 })
  })

  it('keeps error codes from the helper', async () => {
    const client = makeClient('normal')
    await client.start()
    await expect(client.request('checkTarget', { pid: 1 })).rejects.toMatchObject({ code: 'antiCheat' })
  })

  it('rejects answers with an unexpected shape and forwards log events', async () => {
    const logger = new Logger(null)
    const client = makeClient('normal', logger)
    await client.start()
    await expect(client.request('listControllers', {})).rejects.toMatchObject({ code: 'protocolMismatch' })
    expect(logger.all().some((e) => e.source === 'helper' && e.message === 'listing')).toBe(true)
  })

  it('marks the backend crashed when the handshake is invalid', async () => {
    const client = makeClient('badHello')
    await client.start()
    expect(client.getState().status).toBe('crashed')
  })

  it('restarts the helper after an unexpected exit', async () => {
    const client = makeClient('crash')
    const states: string[] = []
    client.onState((s) => states.push(s.status))
    await client.start()
    await vi.waitFor(() => expect(states).toContain('restarting'), { timeout: 3000 })
    await vi.waitFor(() => expect(states.filter((s) => s === 'ready').length).toBeGreaterThanOrEqual(2), {
      timeout: 5000,
    })
  })

  it('rejects a request the helper never answers with helperTimeout', async () => {
    const client = makeClient('hang')
    await client.start()
    await expect(client.request('checkTarget', { pid: 1 }, 30)).rejects.toMatchObject({
      code: 'helperTimeout',
    })
  })

  it('kills and restarts a helper that stops answering pings', async () => {
    const client = makeClient('hang', new Logger(null), {
      pingIntervalMs: 40,
      pingTimeoutMs: 30,
    })
    const states: string[] = []
    client.onState((s) => states.push(s.status))
    await client.start()
    expect(client.getState().status).toBe('ready')
    await vi.waitFor(() => expect(states).toContain('restarting'), { timeout: 3000 })
  })

  it('kills a helper that ignores shutdown when stop() times out', async () => {
    const client = makeClient('hang', new Logger(null), { stopTimeoutMs: 60 })
    await client.start()
    await client.stop()
    await vi.waitFor(() =>
      expect(client.getState()).toMatchObject({ status: 'unavailable', reason: 'stopped' }),
    )
  })

  it('reports a helper that cannot be spawned instead of throwing', async () => {
    const client = new HelperClient({
      executablePath: fixture,
      logger: new Logger(null),
      platform: 'win32',
      spawnProcess: () => {
        throw new Error('EACCES')
      },
    })
    clients.push(client)
    await expect(client.start()).resolves.toBeUndefined()
    expect(client.getState()).toMatchObject({ status: 'crashed', reason: 'helperStartFailed' })
  })

  it('stays stopped when the helper answers its handshake after stop()', async () => {
    const client = makeClient('slowHello', new Logger(null), { stopTimeoutMs: 500 })
    const states: string[] = []
    client.onState((s) => states.push(s.status))
    const starting = client.start()
    await vi.waitFor(() => expect(client.getState().status).toBe('starting'))
    const stopping = client.stop()
    await Promise.all([starting, stopping])
    expect(states).not.toContain('ready')
    expect(client.getState()).toMatchObject({ status: 'unavailable', reason: 'stopped' })
  })

  it('does not schedule a restart after stop() cancels one', async () => {
    let spawns = 0
    const client = makeClient('crash', new Logger(null), {
      spawnProcess: () => {
        spawns++
        return spawn(process.execPath, [fixture], {
          stdio: ['pipe', 'pipe', 'pipe'],
          env: { ...process.env, FAKE_MODE: 'crash' },
        })
      },
    })
    await client.start()
    await vi.waitFor(() => expect(client.getState().status).toBe('restarting'), { timeout: 3000 })
    await client.stop()
    expect(client.getState()).toMatchObject({ status: 'unavailable', reason: 'stopped' })
    await new Promise((resolve) => setTimeout(resolve, 250))
    expect(spawns).toBe(1)
  })
})
