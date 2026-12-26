import { createPinia } from 'pinia'
import { createApp } from 'vue'
import App from './App.vue'
import './assets/main.css'
import { i18n } from './i18n'
import { router } from './router'
import { useBackendStore } from './stores/backend'
import { useDevicesStore } from './stores/devices'
import { useIsolationStore } from './stores/isolation'
import { useLogsStore } from './stores/logs'
import { useProfilesStore } from './stores/profiles'
import { useSettingsStore } from './stores/settings'
import { useUiStore } from './stores/ui'
import { useAutomationStore } from './stores/automation'
import { useCompatStore } from './stores/compat'
import { useUpdatesStore } from './stores/updates'
import { usePlaytimeStore } from './stores/playtime'
import { subscribe } from './api'

async function bootstrap(): Promise<void> {
  const app = createApp(App)
  const pinia = createPinia()
  app.use(pinia).use(router).use(i18n)

  const settings = useSettingsStore()
  const backend = useBackendStore()
  const isolation = useIsolationStore()
  const devices = useDevicesStore()
  const logs = useLogsStore()
  const profiles = useProfilesStore()
  const ui = useUiStore()
  const automation = useAutomationStore()
  const compat = useCompatStore()
  const updates = useUpdatesStore()
  const playtime = usePlaytimeStore()

  // Device events are pushed by the main process; no polling in the renderer.
  subscribe('controllers:changed', devices.setControllers)
  subscribe('displays:changed', devices.setDisplays)
  subscribe('controllers:state', devices.setTestState)
  subscribe('controllers:pollingRate', devices.setPollingRate)

  await settings.load()
  document.documentElement.lang = 'en'
  isolation.applyDefaults(settings.settings)
  profiles.listen()
  await Promise.all([
    backend.init(),
    isolation.init(),
    logs.init(),
    profiles.load(),
    automation.init(),
    compat.init(),
    updates.init(),
    playtime.init(),
  ])
  if (backend.state?.status === 'ready') await devices.refresh().catch(() => {})

  if (!settings.settings.onboardingCompleted) ui.onboardingOpen = true
  app.mount('#app')
}

void bootstrap()
