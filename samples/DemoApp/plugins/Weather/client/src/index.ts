import './main.css'
import WeatherCard from './WeatherCard.vue'
import type { PluginHost } from '@gaetanvigner/plugin-sdk'

// Loaded by the host app via `import(entryScript)` — see @gaetanvigner/client's
// loader.ts. `host` gives this plugin controlled access to the host's
// router and UI registries.
export default function register(host: PluginHost): void {
  // Renders WeatherCard wherever the shell places <CardList name="landing-cards" />
  // (demo-local card list — see HomeView.vue). registerCard over the
  // simpler registerExtension because "landing-cards" is exactly the case
  // where another plugin might reasonably want to replace a specific card —
  // see @gaetanvigner/client's README for the distinction.
  host.registerCard({ id: 'weather', listName: 'landing-cards', component: WeatherCard })
}
