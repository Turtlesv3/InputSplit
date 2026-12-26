import { defineStore } from 'pinia'
import { ref } from 'vue'
import type { Profile, ProfileInput } from '@shared/domain'
import { call, subscribe } from '../api'

export const useProfilesStore = defineStore('profiles', () => {
  const profiles = ref<Profile[]>([])
  const loaded = ref(false)

  async function load(): Promise<void> {
    profiles.value = await call('profiles:list')
    loaded.value = true
  }

  /** The main process changes profiles too (last used, starts from the tray). */
  function listen(): void {
    subscribe('profiles:changed', (list) => {
      profiles.value = list
      loaded.value = true
    })
  }

  async function save(input: ProfileInput): Promise<Profile> {
    const saved = await call('profiles:save', input)
    // The profile is persisted once save succeeds; a failed refresh must not make
    // the dialog report a save error and retry into profileNameTaken.
    try {
      await load()
    } catch {
      // The profiles:changed broadcast or the next refresh fills the list.
    }
    return saved
  }

  async function remove(id: string): Promise<void> {
    await call('profiles:delete', id)
    profiles.value = profiles.value.filter((p) => p.id !== id)
  }

  return { profiles, loaded, load, listen, save, remove }
})
