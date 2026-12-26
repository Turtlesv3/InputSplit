import { defineStore } from 'pinia'
import { ref } from 'vue'
import { DEFAULT_SETTINGS } from '@shared/defaults'
import type { Settings, SettingsPatch } from '@shared/domain'
import { call } from '../api'

export const useSettingsStore = defineStore('settings', () => {
  const settings = ref<Settings>(structuredClone(DEFAULT_SETTINGS))
  const loaded = ref(false)

  let confirmed: Settings | null = null

  async function load(): Promise<void> {
    const fresh = await call('settings:get')
    settings.value = fresh
    confirmed = fresh
    loaded.value = true
  }

  let tail: Promise<unknown> = Promise.resolve()
  let pending = 0

  function update(patch: SettingsPatch): Promise<void> {
    const before = settings.value
    const keys = Object.keys(patch) as (keyof Settings)[]
    settings.value = { ...settings.value, ...patch } // optimistic: switches feel instant
    pending++
    const run = tail.then(async () => {
      try {
        const fresh = await call('settings:update', patch)
        pending--
        confirmed = fresh
        // Only the newest queued update may replace the state with the main
        // process snapshot; older snapshots would drop newer optimistic patches.
        if (pending === 0) settings.value = fresh
      } catch (error) {
        pending--
        // Roll back to the last server-confirmed value, not an earlier optimistic one.
        const base = confirmed ?? before
        const rolledBack = { ...settings.value }
        for (const key of keys) {
          const current = (rolledBack as Record<string, unknown>)[key]
          const failed = (patch as Record<string, unknown>)[key]
          if (current === failed) (rolledBack as Record<string, unknown>)[key] = base[key]
        }
        settings.value = rolledBack
        throw error
      }
    })
    tail = run.catch(() => {})
    return run
  }

  return { settings, loaded, load, update }
})
