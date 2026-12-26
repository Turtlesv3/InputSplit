import { mkdtempSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { afterAll, describe, expect, it } from 'vitest'
import { CompatHistoryService } from './compat-history-service'

const tempDirs: string[] = []

afterAll(() => {
  for (const dir of tempDirs) rmSync(dir, { recursive: true, force: true })
})

function makeService() {
  const dir = mkdtempSync(join(tmpdir(), 'inputsplit-compat-'))
  tempDirs.push(dir)
  const path = join(dir, 'compat-history.json')
  return { path, service: new CompatHistoryService(path, () => {}) }
}

describe('CompatHistoryService', () => {
  it('keeps memory of both seats when two sessions end at once', async () => {
    const { path, service } = makeService()
    await service.load()
    await Promise.all([service.record('a.exe', 'works'), service.record('b.exe', 'limited')])
    expect(service.get()['a.exe']?.outcome).toBe('works')
    expect(service.get()['b.exe']?.outcome).toBe('limited')

    const reloaded = new CompatHistoryService(path, () => {})
    await reloaded.load()
    expect(reloaded.get()['a.exe']?.outcome).toBe('works')
    expect(reloaded.get()['b.exe']?.outcome).toBe('limited')
  })
})
