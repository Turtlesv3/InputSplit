import { describe, expect, it } from 'vitest'
import { ShutdownGuard } from './shutdown-guard'

describe('ShutdownGuard', () => {
  it('lets only one shutdown run and releases quit afterwards', () => {
    const guard = new ShutdownGuard()
    expect(guard.isDone()).toBe(false)
    expect(guard.begin()).toBe(true)
    // A second quit event while shutdown is still running must not start another one.
    expect(guard.begin()).toBe(false)
    expect(guard.isDone()).toBe(false)
    guard.finish()
    expect(guard.isDone()).toBe(true)
    // After finishing, quit is allowed through without starting shutdown again.
    expect(guard.begin()).toBe(false)
  })
})
