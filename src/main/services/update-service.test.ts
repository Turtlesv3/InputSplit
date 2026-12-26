import { createHash } from 'node:crypto'
import { mkdtemp, readFile, rm } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { afterAll, describe, expect, it, vi } from 'vitest'
import { Logger } from './logger'
import { compareVersions, RELEASES_API, UpdateService } from './update-service'

const tempDirs: string[] = []

afterAll(async () => {
  await Promise.all(tempDirs.map((dir) => rm(dir, { recursive: true, force: true })))
})

describe('compareVersions', () => {
  it('compares numerically and ranks pre-releases lower', () => {
    expect(compareVersions('0.10.0', '0.9.3')).toBe(1)
    expect(compareVersions('v1.2.0', '1.2')).toBe(0)
    expect(compareVersions('1.2.0-beta', '1.2.0')).toBe(-1)
    expect(compareVersions('0.1.0', '0.1.1')).toBe(-1)
  })

  it('compares numeric pre-release identifiers as numbers', () => {
    expect(compareVersions('1.0.0-rc.10', '1.0.0-rc.2')).toBe(1)
    expect(compareVersions('1.0.0-beta.2', '1.0.0-beta.10')).toBe(-1)
    expect(compareVersions('1.0.0-alpha', '1.0.0-alpha.1')).toBe(-1)
    expect(compareVersions('1.0.0-1', '1.0.0-alpha')).toBe(-1)
    // Pre-release identifiers may contain hyphens; only the first one separates the core.
    // A hyphen does not split identifiers, so these compare as single alphanumeric strings.
    expect(compareVersions('1.0.0-beta-2', '1.0.0-beta-1')).toBe(1)
    expect(compareVersions('1.0.0-rc-10', '1.0.0-rc-2')).toBe(-1)
  })
})

const installer = Buffer.from('fake installer bytes')
const sha = createHash('sha256').update(installer).digest('hex')

function release(
  tag: string,
  installerName = 'InputSplit.exe',
  options: { includeChecksum?: boolean; size?: number } = {},
) {
  const assets = [
    {
      name: installerName,
      browser_download_url: 'https://example.test/setup.exe',
      size: options.size ?? installer.length,
    },
  ]
  if (options.includeChecksum !== false) {
    assets.push({
      name: `${installerName}.sha256`,
      browser_download_url: 'https://example.test/setup.exe.sha256',
      size: 64,
    })
  }
  return {
    tag_name: tag,
    html_url: `https://github.com/narkotrxll/InputSplit/releases/tag/${tag}`,
    draft: false,
    prerelease: false,
    assets,
  }
}

interface Fake {
  tag: string
  /** The releases API answers with this status instead of a release. */
  apiStatus?: number
  checksum?: string
  includeChecksum?: boolean
  installerName?: string
  size?: number
  canInstall?: boolean
}

function fakeFetch({ tag, checksum = sha, includeChecksum, installerName, size, apiStatus }: Fake) {
  const releaseOptions: { includeChecksum?: boolean; size?: number } = {}
  if (includeChecksum === false) releaseOptions.includeChecksum = false
  if (size !== undefined) releaseOptions.size = size
  return vi.fn(async (url: string | URL | Request) => {
    const href = String(url)
    if (href === RELEASES_API) {
      if (apiStatus !== undefined) return new Response('{}', { status: apiStatus })
      return Response.json(release(tag, installerName, releaseOptions))
    }
    if (href.endsWith('.sha256')) return new Response(`${checksum}  setup.exe\n`)
    return new Response(installer)
  }) as unknown as typeof fetch
}

async function service(fake: Fake, overrides: { fetch?: typeof fetch; timeoutMs?: number } = {}) {
  const runInstaller = vi.fn(async (_path: string) => {})
  const fetch = overrides.fetch ?? fakeFetch(fake)
  const dir = await mkdtemp(join(tmpdir(), 'inputsplit-update-test-'))
  tempDirs.push(dir)
  const updates = new UpdateService({
    currentVersion: '0.1.0',
    canInstall: fake.canInstall ?? true,
    logger: new Logger(null),
    fetch,
    downloadDir: dir,
    runInstaller,
    ...(overrides.timeoutMs === undefined ? {} : { timeoutMs: overrides.timeoutMs }),
  })
  return { updates, runInstaller, fetch, dir }
}

describe('UpdateService', () => {
  it('downloads a newer release in the background and announces it once', async () => {
    const { updates, runInstaller } = await service({ tag: 'v0.2.0' })
    const found: unknown[] = []
    updates.found.on((v) => found.push(v))
    expect((await updates.check()).status).toBe('ready')
    expect(await readFile(updates.readyInstaller()!)).toEqual(installer)
    expect(updates.readyInstaller()).toMatch(/InputSplit\.exe$/)
    await updates.check()
    expect(updates.get().status).toBe('ready')
    expect(updates.get().latestVersion).toBe('0.2.0')
    expect(found).toEqual([{ version: '0.2.0', ready: true }])
    expect(runInstaller).not.toHaveBeenCalled()
  })

  it('downloads only once per version', async () => {
    const { updates, fetch } = await service({ tag: 'v0.2.0' })
    await updates.check()
    await updates.check()
    const downloads = vi.mocked(fetch).mock.calls.filter(([url]) => String(url).endsWith('.exe'))
    expect(downloads).toHaveLength(1)
  })

  it('still finds installers with the old InputSplit-Setup-<version>.exe name', async () => {
    const { updates } = await service({
      tag: 'v0.2.0',
      installerName: 'InputSplit-Setup-0.2.0.exe',
    })
    expect((await updates.check()).status).toBe('ready')
    expect(updates.readyInstaller()).toMatch(/InputSplit-Setup-0\.2\.0\.exe$/)
  })

  it('reports up to date for the same version', async () => {
    const { updates } = await service({ tag: 'v0.1.0' })
    expect((await updates.check()).status).toBe('upToDate')
    expect(updates.readyInstaller()).toBeNull()
  })

  it('reports a failure, not "up to date", when GitHub has no public release', async () => {
    const { updates } = await service({ tag: 'v0.2.0', apiStatus: 404 })
    const state = await updates.check()
    expect(state.status).toBe('error')
    expect(state.errorReason).toBe('unreachable')
    expect(state.latestVersion).toBeNull()
  })

  it('tells a rate limit apart from a network failure', async () => {
    expect(
      (await (await service({ tag: 'v0.2.0', apiStatus: 403 })).updates.check()).errorReason,
    ).toBe('rateLimited')
    expect(
      (await (await service({ tag: 'v0.2.0', apiStatus: 502 })).updates.check()).errorReason,
    ).toBe('network')
  })

  it('runs the downloaded installer on "Restart and update"', async () => {
    const { updates, runInstaller } = await service({ tag: 'v0.2.0' })
    await updates.check()
    const path = updates.readyInstaller()
    await updates.install()
    expect(runInstaller).toHaveBeenCalledWith(path)
    expect(updates.get().status).toBe('installing')
  })

  it('keeps an installer whose checksum does not match from being ready', async () => {
    const { updates, runInstaller } = await service({ tag: 'v0.2.0', checksum: '0'.repeat(64) })
    const found: unknown[] = []
    updates.found.on((v) => found.push(v))
    expect((await updates.check()).status).toBe('available')
    expect(updates.readyInstaller()).toBeNull()
    await expect(updates.install()).rejects.toMatchObject({ code: 'updateFailed' })
    expect(runInstaller).not.toHaveBeenCalled()
    expect(updates.get().status).toBe('available')
    expect(found).toEqual([])
  })

  it('refuses a release whose installer has no checksum asset', async () => {
    const { updates, runInstaller, fetch } = await service({
      tag: 'v0.2.0',
      includeChecksum: false,
    })
    expect((await updates.check()).status).toBe('available')
    expect(updates.readyInstaller()).toBeNull()
    const downloads = vi.mocked(fetch).mock.calls.filter(([url]) => String(url).endsWith('.exe'))
    expect(downloads).toHaveLength(0)
    await expect(updates.install()).rejects.toMatchObject({ code: 'updateFailed' })
    expect(runInstaller).not.toHaveBeenCalled()
    expect(updates.get().status).toBe('available')
  })

  it('rejects a malformed checksum', async () => {
    const { updates } = await service({ tag: 'v0.2.0', checksum: 'a'.repeat(63) })
    expect((await updates.check()).status).toBe('available')
    expect(updates.readyInstaller()).toBeNull()
  })

  it('rejects a download whose size does not match the release asset', async () => {
    const { updates } = await service({ tag: 'v0.2.0', size: installer.length + 1 })
    expect((await updates.check()).status).toBe('available')
    expect(updates.readyInstaller()).toBeNull()
  })

  it('gives up on a release check that never answers and recovers afterwards', async () => {
    const stalledFetch = vi.fn(
      (_url: string | URL | Request, init?: RequestInit) =>
        new Promise<Response>((_resolve, reject) => {
          init?.signal?.addEventListener('abort', () =>
            reject(new DOMException('Aborted', 'AbortError')),
          )
        }),
    ) as unknown as typeof fetch
    const { updates } = await service({ tag: 'v0.2.0' }, { fetch: stalledFetch, timeoutMs: 20 })
    const state = await updates.check()
    expect(state.status).toBe('error')
    expect(state.errorReason).toBe('network')
    // Not stuck in "checking": a later check actually asks again.
    await updates.check()
    expect(vi.mocked(stalledFetch).mock.calls).toHaveLength(2)
  })

  it('gives up on an installer download that stalls and removes the partial file', async () => {
    const base = fakeFetch({ tag: 'v0.2.0' })
    const stalledFetch = vi.fn(async (url: string | URL | Request, init?: RequestInit) => {
      if (String(url).endsWith('.exe')) {
        const stream = new ReadableStream<Uint8Array>({
          start(controller) {
            init?.signal?.addEventListener('abort', () =>
              controller.error(new DOMException('Aborted', 'AbortError')),
            )
          },
        })
        return new Response(stream, {
          status: 200,
          headers: { 'content-length': String(installer.length) },
        })
      }
      return base(url)
    }) as unknown as typeof fetch
    const { updates, dir } = await service(
      { tag: 'v0.2.0' },
      { fetch: stalledFetch, timeoutMs: 20 },
    )
    const state = await updates.check()
    expect(state.status).toBe('available')
    expect(updates.readyInstaller()).toBeNull()
    await expect(readFile(join(dir, 'InputSplit.exe'))).rejects.toThrow()
  })

  it('stays available when the checksum asset cannot be downloaded', async () => {
    const base = fakeFetch({ tag: 'v0.2.0' })
    const customFetch = vi.fn(async (url: string | URL | Request) => {
      if (String(url).endsWith('.sha256')) return new Response('not found', { status: 404 })
      return base(url)
    }) as unknown as typeof fetch
    const { updates } = await service({ tag: 'v0.2.0' }, { fetch: customFetch })
    expect((await updates.check()).status).toBe('available')
    expect(updates.readyInstaller()).toBeNull()
  })

  it('keeps the verified installer ready when starting it fails', async () => {
    const { updates, runInstaller } = await service({ tag: 'v0.2.0' })
    await updates.check()
    runInstaller.mockRejectedValueOnce(new Error('spawn failed'))
    await expect(updates.install()).rejects.toMatchObject({ code: 'updateFailed' })
    expect(updates.get().status).toBe('ready')
    expect(updates.readyInstaller()).not.toBeNull()
  })

  it('keeps a downloaded update ready when a later check fails', async () => {
    const base = fakeFetch({ tag: 'v0.2.0' })
    let offline = false
    const customFetch = vi.fn(async (url: string | URL | Request) => {
      if (offline) throw new TypeError('network down')
      return base(url)
    }) as unknown as typeof fetch
    const { updates } = await service({ tag: 'v0.2.0' }, { fetch: customFetch })
    expect((await updates.check()).status).toBe('ready')
    offline = true
    const state = await updates.check()
    expect(state.status).toBe('ready')
    expect(state.errorReason).toBe('network')
  })

  it('does not start a second check while a download is in progress', async () => {
    const base = fakeFetch({ tag: 'v0.2.0' })
    let release!: () => void
    const gate = new Promise<void>((resolve) => {
      release = resolve
    })
    const customFetch = vi.fn(async (url: string | URL | Request) => {
      if (String(url).endsWith('.exe')) await gate
      return base(url)
    }) as unknown as typeof fetch
    const { updates } = await service({ tag: 'v0.2.0' }, { fetch: customFetch })
    const first = updates.check()
    await vi.waitFor(() => expect(updates.get().status).toBe('downloading'))
    const second = await updates.check()
    expect(second.status).toBe('downloading')
    release()
    expect((await first).status).toBe('ready')
    const apiCalls = vi
      .mocked(customFetch)
      .mock.calls.filter(([url]) => String(url) === RELEASES_API)
    expect(apiCalls).toHaveLength(1)
  })

  it('stops automatic checks after dispose even when a check was in flight', async () => {
    vi.useFakeTimers()
    try {
      let release!: () => void
      const gate = new Promise<void>((resolve) => {
        release = resolve
      })
      const base = fakeFetch({ tag: 'v0.2.0' })
      let calls = 0
      const slowFetch = vi.fn(async (url: string | URL | Request) => {
        calls++
        await gate
        return base(url)
      }) as unknown as typeof fetch
      const { updates } = await service({ tag: 'v0.2.0' }, { fetch: slowFetch })
      updates.setAutomatic(true)
      await vi.advanceTimersByTimeAsync(15_000)
      expect(calls).toBe(1)
      updates.dispose()
      release()
      await vi.advanceTimersByTimeAsync(0)
      await vi.advanceTimersByTimeAsync(6 * 60 * 60 * 1000)
      expect(calls).toBe(1)
    } finally {
      vi.useRealTimers()
    }
  })

  it('only reports a new version in a development build', async () => {
    const { updates } = await service({ tag: 'v0.2.0', canInstall: false })
    const found: unknown[] = []
    updates.found.on((v) => found.push(v))
    expect((await updates.check()).status).toBe('available')
    expect(found).toEqual([{ version: '0.2.0', ready: false }])
    await expect(updates.install()).rejects.toMatchObject({ code: 'updateDevBuild' })
  })
})
