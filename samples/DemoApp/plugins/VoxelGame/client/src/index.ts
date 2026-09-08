import './main.css'
import VoxelGameCard from './VoxelGameCard.vue'
import VoxelGamePage from './VoxelGamePage.vue'
import type { PluginHost } from '@gaetanvigner/plugin-sdk'

// Loaded by the host app via `import(entryScript)` — see @gaetanvigner/client's
// loader.ts. `host` gives this plugin controlled access to the host's
// router and UI registries.
//
// Two contributions, both pointing at the same voxel/world.ts engine: a
// landing card (a static preview) and a route (the real, interactive game)
// the card's click navigates to — see VoxelGameCard.vue / VoxelGamePage.vue.
export default function register(host: PluginHost): void {
  host.registerCard({ id: 'voxel-game', listName: 'landing-cards', component: VoxelGameCard })
  host.addRoute({ path: '/voxelgame/play', name: 'voxelgame-play', component: VoxelGamePage })
}
