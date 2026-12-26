import { join } from 'node:path'
import { pathToFileURL } from 'node:url'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

const mocks = vi.hoisted(() => ({
  app: {
    isPackaged: false,
    getAppPath: vi.fn(),
    on: vi.fn(),
  },
  session: {
    defaultSession: {
      setPermissionRequestHandler: vi.fn(),
      setPermissionCheckHandler: vi.fn(),
    },
  },
}))

vi.mock('electron', () => ({ app: mocks.app, session: mocks.session }))

import { hardenApp, isAppUrl, isTrustedSender, rendererDevUrl } from './security'

const appPath = process.platform === 'win32' ? 'C:\\App' : '/app'
const rendererUrl = pathToFileURL(join(appPath, 'out', 'renderer', 'index.html')).href
let originalDevUrl: string | undefined

beforeEach(() => {
  originalDevUrl = process.env['ELECTRON_RENDERER_URL']
  delete process.env['ELECTRON_RENDERER_URL']
  mocks.app.isPackaged = false
  mocks.app.getAppPath.mockReset().mockReturnValue(appPath)
  mocks.app.on.mockClear()
})

afterEach(() => {
  if (originalDevUrl === undefined) delete process.env['ELECTRON_RENDERER_URL']
  else process.env['ELECTRON_RENDERER_URL'] = originalDevUrl
  mocks.app.isPackaged = false
})

describe('isAppUrl', () => {
  it('accepts only the dev server origin in development', () => {
    process.env['ELECTRON_RENDERER_URL'] = 'http://localhost:5173/'
    expect(rendererDevUrl()).toBe('http://localhost:5173/')
    expect(isAppUrl('http://localhost:5173/')).toBe(true)
    expect(isAppUrl('http://localhost:5173/index.html?x=1#/settings')).toBe(true)
    // Lookalike hostnames and credentials must not pass a string prefix check.
    expect(isAppUrl('http://localhost:5173.evil.example/')).toBe(false)
    expect(isAppUrl('http://localhost:5173@evil.example/')).toBe(false)
    expect(isAppUrl('https://localhost:5173/')).toBe(false)
    expect(isAppUrl('javascript:alert(1)')).toBe(false)
    expect(isAppUrl(rendererUrl)).toBe(false)
  })

  it('accepts only the bundled renderer page from disk', () => {
    mocks.app.isPackaged = true
    expect(rendererDevUrl()).toBeNull()
    expect(isAppUrl(rendererUrl)).toBe(true)
    expect(isAppUrl(rendererUrl + '?v=1#/dashboard')).toBe(true)
    expect(isAppUrl(pathToFileURL(join(appPath, 'out', 'renderer', 'other.html')).href)).toBe(false)
    expect(isAppUrl(pathToFileURL(join(appPath, 'out', 'main', 'index.js')).href)).toBe(false)
    expect(isAppUrl('file:///C:/Windows/System32/calc.exe')).toBe(false)
    expect(isAppUrl('http://localhost:5173/')).toBe(false)
    expect(isAppUrl('not a url')).toBe(false)
  })

  it('rejects malformed dev URLs', () => {
    process.env['ELECTRON_RENDERER_URL'] = 'not a url'
    expect(isAppUrl('http://localhost:5173/')).toBe(false)
  })
})

describe('isTrustedSender', () => {
  it('accepts only the top-level page of the app', () => {
    mocks.app.isPackaged = true
    expect(isTrustedSender({ parent: null, url: rendererUrl } as never)).toBe(true)
    expect(isTrustedSender({ parent: {}, url: rendererUrl } as never)).toBe(false)
    expect(isTrustedSender({ parent: null, url: 'file:///C:/evil.html' } as never)).toBe(false)
    expect(isTrustedSender(null)).toBe(false)
    expect(isTrustedSender(undefined)).toBe(false)
  })
})

describe('hardenApp', () => {
  it('blocks navigation and redirects outside the app page', () => {
    mocks.app.isPackaged = true
    hardenApp()
    const created = mocks.app.on.mock.calls.find(([event]) => event === 'web-contents-created')
    expect(created).toBeDefined()
    const contents = {
      on: vi.fn(),
      setWindowOpenHandler: vi.fn(() => ({ action: 'deny' })),
    }
    ;(created![1] as (event: unknown, contents: unknown) => void)({}, contents)
    type EventHandler = (event: { preventDefault: () => void }, url?: string) => void
    const handlers = new Map<string, EventHandler>(
      contents.on.mock.calls.map(([event, handler]) => [event as string, handler as EventHandler]),
    )
    const navigate = handlers.get('will-navigate')!
    const redirect = handlers.get('will-redirect')!
    const webview = handlers.get('will-attach-webview')!
    const appEvent = { preventDefault: vi.fn() }
    navigate(appEvent, rendererUrl)
    expect(appEvent.preventDefault).not.toHaveBeenCalled()
    navigate(appEvent, 'https://evil.example/')
    expect(appEvent.preventDefault).toHaveBeenCalledTimes(1)
    redirect(appEvent, 'https://evil.example/')
    expect(appEvent.preventDefault).toHaveBeenCalledTimes(2)
    webview(appEvent)
    expect(appEvent.preventDefault).toHaveBeenCalledTimes(3)
    expect(contents.setWindowOpenHandler).toHaveBeenCalled()
    expect(contents.setWindowOpenHandler.mock.results[0]?.value).toEqual({ action: 'deny' })
  })
})
