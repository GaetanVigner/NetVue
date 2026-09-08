import './main.css'
import VideoCard from './VideoCard.vue'
import type { PluginHost } from '@gaetanvigner/plugin-sdk'

// Loaded by the host app via `import(entryScript)` — see @gaetanvigner/client's
// loader.ts. `host` gives this plugin controlled access to the host's
// router and UI registries.
//
// No addRoute, no registerMenuEntry: this plugin only contributes a card,
// on purpose — see NetVueTemplate.Demo's Showcase plugin for the menu
// mechanism instead.
export default function register(host: PluginHost): void {
  host.registerCard({ id: 'video', listName: 'landing-cards', component: VideoCard })
}
