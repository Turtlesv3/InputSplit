/**
 * Window-level shortcuts (Ctrl+1..6, Ctrl+Enter) must not fire while a dialog is open,
 * while the user is typing, or while a key is auto-repeating.
 */
export function shouldIgnoreShortcutEvent(event: KeyboardEvent): boolean {
  if (event.repeat) return true
  const target = event.target
  if (target instanceof HTMLElement) {
    if (target.isContentEditable) return true
    if (target.closest('input, textarea, select, [contenteditable="true"]')) return true
  }
  return document.querySelector('[role="dialog"], [role="alertdialog"]') !== null
}
