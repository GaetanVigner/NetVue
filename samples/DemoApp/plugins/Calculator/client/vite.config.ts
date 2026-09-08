import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import tailwindcss from '@tailwindcss/vite'
import { netVuePlugin } from '@gaetanvigner/plugin-sdk/vite-plugin'

// netVuePlugin() sets up the library-mode build (outDir, entry, format,
// vue/vue-router external) — see @gaetanvigner/plugin-sdk's vite-plugin.ts for why
// those externals are needed and how they resolve at runtime. primevue/* is
// demo-local (PrimeVue isn't part of the base netvue-app template), passed
// as extraExternal — must match extraImports in NetVueTemplate.Demo.Client's
// vite.config.ts so these bare imports actually resolve.
export default defineConfig({
  plugins: [
    vue(),
    tailwindcss(),
    netVuePlugin({
      extraExternal: ['primevue/button', 'primevue/card', 'primevue/inputtext', 'primevue/inputnumber', 'primevue/selectbutton'],
    }),
  ],
})
