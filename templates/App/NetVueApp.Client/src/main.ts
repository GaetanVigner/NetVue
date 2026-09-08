import { createPinia } from 'pinia'
import { createNetVueClient } from '@gaetanvigner/client'

import App from './App.vue'
import router from './router'

// createNetVueClient shows a loading screen immediately (plugin discovery
// runs on the .NET side and the manifest it writes isn't ready yet), waits
// for it, lets every plugin register its routes/UI extensions, then swaps
// in the real app via `mount` below — app.use(...) calls belong here, not
// hand-rolled around createApp, so the plugin registration ordering stays
// correct. See @gaetanvigner/client's README for a custom `loadingComponent`.
createNetVueClient({
  router,
  rootComponent: App,
  mount: (app) => {
    app.use(createPinia())
    app.use(router)
    app.mount('#app')
  },
})
