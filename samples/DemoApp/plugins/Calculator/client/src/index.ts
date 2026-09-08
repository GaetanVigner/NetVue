import './main.css'
import CalculatorCard from './CalculatorCard.vue'
import type { PluginHost } from '@gaetanvigner/plugin-sdk'

// Loaded by the host app via `import(entryScript)` — see @gaetanvigner/client's
// loader.ts. `host` gives this plugin controlled access to the host's
// router and UI registries.
export default function register(host: PluginHost): void {
  // Renders CalculatorCard wherever the shell places <CardList name="landing-cards" />
  // (demo-local card list — see HomeView.vue). See Weather's index.ts for
  // why registerCard over registerExtension here.
  host.registerCard({ id: 'calculator', listName: 'landing-cards', component: CalculatorCard })
}
