import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import tailwindcss from '@tailwindcss/vite'
import { netVuePlugin } from '@gaetanvigner/plugin-sdk/vite-plugin'

// netVuePlugin() sets up the library-mode build (outDir, entry, format,
// vue/vue-router external) — see @gaetanvigner/plugin-sdk's vite-plugin.ts for why
// those externals are needed and how they resolve at runtime. primevue/card
// is demo-local (PrimeVue isn't part of the base netvue-app template),
// passed as extraExternal — must match extraImports in
// NetVueTemplate.Demo.Client's vite.config.ts so this bare import resolves.
// "three" is deliberately NOT external — it isn't provided by the host, so
// it bundles straight into this plugin's own dist/index.js like any other
// regular dependency would.
export default defineConfig({
  plugins: [
    vue(),
    tailwindcss(),
    netVuePlugin({
      extraExternal: ['primevue/card'],
    }),
  ],
})
