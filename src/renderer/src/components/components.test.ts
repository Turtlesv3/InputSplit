// @vitest-environment happy-dom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h, nextTick } from 'vue'
import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import type { InputSplitApi } from '@shared/ipc-contract'
import type { ControllerState, WindowInfo } from '@shared/domain'
import { DEFAULT_SETTINGS } from '@shared/defaults'
import { i18n } from '../i18n'
import { useIsolationStore } from '../stores/isolation'
import { useSettingsStore } from '../stores/settings'
import { useUiStore } from '../stores/ui'
import DiagnosticsDrawer from './DiagnosticsDrawer.vue'
import GamepadKeysCard from './GamepadKeysCard.vue'
import GamepadVisualizer from './GamepadVisualizer.vue'
import OnboardingDialog from './OnboardingDialog.vue'
import SeatTabs from './SeatTabs.vue'
import WindowList from './WindowList.vue'

type Handler = (input: unknown) => unknown

function installBridge(handlers: Record<string, Handler> = {}) {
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
  const on = vi.fn(() => () => {})
  window.inputsplit = { invoke, on } as unknown as InputSplitApi
  return { invoke, on }
}

function keyEvent(key: string, keyCode: number): KeyboardEvent {
  const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true })
  Object.defineProperty(event, 'keyCode', { value: keyCode })
  return event
}

function makeWindow(pid: number, title: string): WindowInfo {
  return {
    hwnd: pid * 10,
    title,
    className: 'GameWindow',
    pid,
    exePath: `C:\\Games\\${title}.exe`,
    exeName: `${title}.exe`,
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

const TeleportStub = defineComponent({
  setup(_, { slots }) {
    return () => h('div', slots.default?.())
  },
})

let pinia: ReturnType<typeof createPinia>

beforeEach(() => {
  pinia = createPinia()
  setActivePinia(pinia)
})

afterEach(() => {
  document.body.innerHTML = ''
})

describe('SeatTabs', () => {
  it('exposes tab semantics and moves between seats with the keyboard', async () => {
    installBridge()
    const isolation = useIsolationStore()
    const wrapper = mount(SeatTabs, {
      attachTo: document.body,
      global: { plugins: [pinia, i18n] },
    })
    const tabs = wrapper.findAll('[role="tab"]')
    expect(tabs).toHaveLength(2)
    expect(tabs[0]!.attributes('id')).toBe('seat-tab-0')
    expect(tabs[0]!.attributes('aria-controls')).toBe('seat-panel-0')
    expect(tabs[0]!.attributes('tabindex')).toBe('0')
    expect(tabs[0]!.attributes('aria-selected')).toBe('true')
    expect(tabs[1]!.attributes('tabindex')).toBe('-1')

    await tabs[0]!.trigger('keydown', { key: 'ArrowRight' })
    await nextTick()
    expect(isolation.activeSeat).toBe(1)
    expect(tabs[1]!.attributes('aria-selected')).toBe('true')
    expect(tabs[1]!.attributes('tabindex')).toBe('0')
    expect(tabs[0]!.attributes('tabindex')).toBe('-1')
    expect(document.activeElement).toBe(tabs[1]!.element)
    wrapper.unmount()
  })
})

describe('GamepadVisualizer', () => {
  it('exposes trigger levels as labelled progress bars', async () => {
    const wrapper = mount(GamepadVisualizer, {
      props: { state: null },
      global: { plugins: [i18n] },
    })
    const bars = wrapper.findAll('[role="progressbar"]')
    expect(bars).toHaveLength(2)
    expect(bars[0]!.attributes('aria-valuemin')).toBe('0')
    expect(bars[0]!.attributes('aria-valuemax')).toBe('100')
    expect(bars[0]!.attributes('aria-valuenow')).toBe('0')
    expect(bars[0]!.attributes('aria-label')).toContain('LT')

    const state: ControllerState = {
      slot: 0,
      connected: true,
      leftTrigger: 255,
      rightTrigger: 51,
    }
    await wrapper.setProps({ state })
    const updated = wrapper.findAll('[role="progressbar"]')
    expect(updated[0]!.attributes('aria-valuenow')).toBe('100')
    expect(updated[0]!.attributes('aria-valuetext')).toBe('100%')
    expect(updated[1]!.attributes('aria-valuenow')).toBe('20')
  })
})

describe('GamepadKeysCard', () => {
  it('cancels key capture on Escape without saving a binding', async () => {
    const bridge = installBridge({ 'settings:update': () => DEFAULT_SETTINGS })
    const wrapper = mount(GamepadKeysCard, {
      attachTo: document.body,
      global: { plugins: [pinia, i18n] },
    })
    const first = wrapper.findAll('button').find((b) => b.text() === '—')
    expect(first).toBeTruthy()
    await first!.trigger('click')
    expect(first!.text()).not.toBe('—')

    window.dispatchEvent(keyEvent('Escape', 27))
    await nextTick()
    expect(first!.text()).toBe('—')
    expect(bridge.invoke.mock.calls.some(([channel]) => channel === 'settings:update')).toBe(false)
    wrapper.unmount()
  })

  it('saves a captured key and labels its clear button with the binding', async () => {
    const bridge = installBridge({
      'settings:update': (input) => ({
        ...DEFAULT_SETTINGS,
        ...(input as { gamepadTuning?: object }).gamepadTuning,
      }),
    })
    const wrapper = mount(GamepadKeysCard, {
      attachTo: document.body,
      global: { plugins: [pinia, i18n] },
    })
    const first = wrapper.findAll('button').find((b) => b.text() === '—')
    await first!.trigger('click')
    window.dispatchEvent(keyEvent('k', 75))
    await nextTick()
    expect(bridge.invoke.mock.calls.some(([channel]) => channel === 'settings:update')).toBe(true)
    const clear = wrapper.find('button[aria-label="Clear A"]')
    expect(clear.exists()).toBe(true)
    wrapper.unmount()
  })
})

describe('OnboardingDialog', () => {
  it('starts with the risk acknowledged when the guide opens after earlier acknowledgement', async () => {
    installBridge()
    const settings = useSettingsStore()
    settings.settings = {
      ...DEFAULT_SETTINGS,
      riskAcknowledgedAt: '2025-01-01T00:00:00.000Z',
    }
    const ui = useUiStore()
    ui.onboardingOpen = true

    const wrapper = mount(OnboardingDialog, {
      attachTo: document.body,
      global: { plugins: [pinia, i18n], stubs: { teleport: TeleportStub } },
    })
    await nextTick()
    const next = wrapper.findAll('button').find((b) => b.text() === 'Next')
    expect(next).toBeTruthy()
    await next!.trigger('click')
    await nextTick()
    const checkbox = wrapper.find('input[type="checkbox"]')
    expect(checkbox.exists()).toBe(true)
    expect((checkbox.element as HTMLInputElement).checked).toBe(true)
    const nextAgain = wrapper.findAll('button').find((b) => b.text() === 'Next')
    expect(nextAgain?.attributes('disabled')).toBeUndefined()
    wrapper.unmount()
  })
})

describe('DiagnosticsDrawer', () => {
  it('shows an error toast when copying to the clipboard fails', async () => {
    installBridge()
    const ui = useUiStore()
    ui.diagnosticsOpen = true
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { writeText: vi.fn().mockRejectedValue(new Error('denied')) },
    })
    const wrapper = mount(DiagnosticsDrawer, {
      attachTo: document.body,
      global: { plugins: [pinia, i18n], stubs: { teleport: TeleportStub } },
    })
    await nextTick()
    const sessionTab = wrapper.findAll('button').find((b) => b.text() === 'Session')
    expect(sessionTab).toBeTruthy()
    await sessionTab!.trigger('mousedown')
    await sessionTab!.trigger('click')
    await nextTick()
    const copy = wrapper.findAll('button').find((b) => b.text() === 'Copy JSON')
    expect(copy).toBeTruthy()
    await copy!.trigger('click')
    await Promise.resolve()
    await Promise.resolve()
    expect(ui.toasts.at(-1)?.tone).toBe('danger')
    wrapper.unmount()
  })
})

describe('WindowList', () => {
  it('uses roving tabindex, arrow keys, and no nested button inside an option', async () => {
    installBridge()
    const wrapper = mount(WindowList, {
      props: {
        windows: [makeWindow(1, 'Alpha'), makeWindow(2, 'Beta')],
        query: '',
        showAll: false,
        selectedPid: null,
        selectedHwnd: null,
      },
      attachTo: document.body,
      global: { plugins: [pinia, i18n] },
    })
    const options = wrapper.findAll('[role="option"]')
    expect(options).toHaveLength(2)
    expect(options[0]!.find('button').exists()).toBe(false)
    expect(options[0]!.attributes('tabindex')).toBe('0')
    expect(options[1]!.attributes('tabindex')).toBe('-1')

    await options[0]!.trigger('focus')
    await options[0]!.trigger('keydown', { key: 'ArrowDown' })
    expect(document.activeElement).toBe(options[1]!.element)
    expect(wrapper.findAll('[role="option"]')[1]!.attributes('tabindex')).toBe('0')

    await options[1]!.trigger('keydown', { key: 'Enter' })
    const emitted = wrapper.emitted('select')
    expect(emitted).toHaveLength(1)
    expect((emitted![0]![0] as WindowInfo).pid).toBe(2)
    wrapper.unmount()
  })
})
