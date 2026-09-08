import type { PluginHost } from '@gaetanvigner/plugin-sdk'

// Loaded by the host app via `import(entryScript)` — see @gaetanvigner/client's
// loader.ts. `host` gives this plugin controlled access to the host's
// router and UI registries.
export default function register(host: PluginHost): void {
  // host.addRoute({ path: '/NetVuePlugin', name: 'netvueplugin', component: MyView })
  // host.registerExtension('home-bottom', MyWidget)
}
