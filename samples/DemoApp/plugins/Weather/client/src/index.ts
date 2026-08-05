import './main.css'
import WeatherCard from './WeatherCard.vue'
import type { PluginHost } from '@netvue/plugin-sdk'

// Loaded by the host app via `import(entryScript)` — see @netvue/client's
// loader.ts. `host` gives this plugin controlled access to the host's
// router and UI registries.
export default function register(host: PluginHost): void {
  // Renders WeatherCard wherever the shell places <ExtensionPoint name="landing-cards" />
  // (demo-local extension point — see HomeView.vue).
  host.registerExtension('landing-cards', WeatherCard)
}
