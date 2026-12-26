// @vitest-environment happy-dom
import { afterEach, describe, expect, it } from 'vitest'
import { shouldIgnoreShortcutEvent } from './shortcut-guard'

function pressOn(target: EventTarget, init: KeyboardEventInit = {}): KeyboardEvent {
  const event = new KeyboardEvent('keydown', { key: '1', ctrlKey: true, bubbles: true, ...init })
  target.dispatchEvent(event)
  return event
}

afterEach(() => {
  document.body.innerHTML = ''
})

describe('shouldIgnoreShortcutEvent', () => {
  it('accepts an ordinary window-level shortcut', () => {
    expect(shouldIgnoreShortcutEvent(pressOn(document.body))).toBe(false)
  })

  it('ignores auto-repeating keys', () => {
    expect(shouldIgnoreShortcutEvent(pressOn(document.body, { repeat: true }))).toBe(true)
  })

  it('ignores keys typed into form fields and contenteditable elements', () => {
    const input = document.createElement('input')
    document.body.appendChild(input)
    expect(shouldIgnoreShortcutEvent(pressOn(input))).toBe(true)

    const select = document.createElement('select')
    document.body.appendChild(select)
    expect(shouldIgnoreShortcutEvent(pressOn(select))).toBe(true)

    const editable = document.createElement('div')
    editable.setAttribute('contenteditable', 'true')
    document.body.appendChild(editable)
    expect(shouldIgnoreShortcutEvent(pressOn(editable))).toBe(true)
  })

  it('ignores shortcuts while a dialog is open', () => {
    const dialog = document.createElement('div')
    dialog.setAttribute('role', 'dialog')
    document.body.appendChild(dialog)
    expect(shouldIgnoreShortcutEvent(pressOn(document.body))).toBe(true)
  })

  it('ignores shortcuts while an alert dialog is open', () => {
    const dialog = document.createElement('div')
    dialog.setAttribute('role', 'alertdialog')
    document.body.appendChild(dialog)
    expect(shouldIgnoreShortcutEvent(pressOn(document.body))).toBe(true)
  })
})
