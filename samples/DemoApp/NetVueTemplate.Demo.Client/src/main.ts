import { createPinia } from 'pinia'
import { createNetVueClient } from '@gaetanvigner/client'
import PrimeVue from 'primevue/config'
import Aura from '@primevue/themes/aura'
import Button from 'primevue/button'
import Card from 'primevue/card'
import InputText from 'primevue/inputtext'
import InputNumber from 'primevue/inputnumber'
import SelectButton from 'primevue/selectbutton'
import './main.css'

import App from './App.vue'
import router from './router'

// Demo-local: PrimeVue components a plugin's own build imports (e.g.
// `import Button from 'primevue/button'`) are marked external there and
// resolve from here at runtime (see the "primevue/*" entries in each
// plugin's vite.config.ts and this file's `extraGlobals` below) — same
// reason vue/vue-router are shared via createNetVueClient itself: PrimeVue
// components use inject() to read the theme/config context app.use(PrimeVue)
// provides, so a plugin bundling its own separate copy of 'primevue/button'
// would inject against the wrong module instance and lose theming. This
// isn't part of the base netvue-app template — it's specific to this demo
// having chosen PrimeVue.
declare global {
  interface Window {
    PrimeVueComponents: { Button: unknown; Card: unknown; InputText: unknown; InputNumber: unknown; SelectButton: unknown }
  }
}

createNetVueClient({
  router,
  rootComponent: App,
  extraGlobals: {
    PrimeVueComponents: { Button, Card, InputText, InputNumber, SelectButton },
  },
  mount: (app) => {
    app.use(createPinia())
    app.use(router)
    app.use(PrimeVue, {
      theme: {
        preset: Aura,
        options: {
          cssLayer: {
            name: 'primevue',
            order: 'theme, base, components, utilities',
          },
          prefix: 'p',
        },
      },
    })
    app.mount('#app')
  },
})
