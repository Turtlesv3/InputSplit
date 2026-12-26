import { describe, expect, it } from 'vitest'
import { Mutex } from './mutex'

const tick = () => new Promise<void>((resolve) => setTimeout(resolve, 0))

describe('Mutex', () => {
  it('runs tasks one at a time in call order', async () => {
    const mutex = new Mutex()
    const order: string[] = []
    const first = mutex.run(async () => {
      order.push('first:start')
      await tick()
      order.push('first:end')
    })
    const second = mutex.run(async () => {
      order.push('second')
    })
    await Promise.all([first, second])
    expect(order).toEqual(['first:start', 'first:end', 'second'])
  })

  it('keeps running later tasks after one fails', async () => {
    const mutex = new Mutex()
    const failing = mutex.run(async () => {
      throw new Error('failed')
    })
    const next = mutex.run(async () => 42)
    await expect(failing).rejects.toThrow('failed')
    await expect(next).resolves.toBe(42)
  })
})
