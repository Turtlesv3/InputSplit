import { mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { afterAll, describe, expect, it } from 'vitest'
import { DEFAULT_SETTINGS } from '@shared/defaults'
import { SettingsService } from './settings-service'

const tempDirs: string[] = []

afterAll(() => {
  for (const dir of tempDirs) rmSync(dir, { recursive: true, force: true })
})

function makeService(saved?: object) {
  const dir = mkdtempSync(join(tmpdir(), 'inputsplit-settings-'))
  tempDirs.push(dir)
  const path = join(dir, 'settings.json')
  if (saved) writeFileSync(path, JSON.stringify(saved))
  return { path, service: new SettingsService(path, () => {}) }
}

describe('SettingsService', () => {
  it('loads defaults then persists an update', async () => {
    const { path, service } = makeService()
    expect((await service.load()).theme).toBe('dark')
    await service.update({ theme: 'light' })
    const again = new SettingsService(path, () => {})
    expect((await again.load()).theme).toBe('light')
  })

  it('keeps both of two settings updates made at once', async () => {
    const { path, service } = makeService()
    await service.load()
    await Promise.all([
      service.update({ theme: 'light' }),
      service.update({ notifications: false }),
    ])
    expect(service.get()).toMatchObject({ theme: 'light', notifications: false })
    const reloaded = new SettingsService(path, () => {})
    expect(await reloaded.load()).toMatchObject({ theme: 'light', notifications: false })
  })

  it('drops removed language fields from older files', async () => {
    const { service } = makeService({ ...DEFAULT_SETTINGS, language: 'ru', languageChosen: true })
    const loaded = await service.load()
    expect(loaded.theme).toBe(DEFAULT_SETTINGS.theme)
    expect('language' in loaded).toBe(false)
  })
})
