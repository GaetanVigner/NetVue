import { fileURLToPath, URL } from 'node:url'

import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import tailwindcss from '@tailwindcss/vite'
import { netVue } from '@GaetanVigner/client/vite-plugin'

export default defineConfig({
  plugins: [
    vue(),
    tailwindcss(),
    // primevue/* entries are demo-local (PrimeVue isn't part of the base
    // netvue-app template) — their shim files still live under public/shims/,
    // served by Vite's own static handling, unrelated to this plugin.
    netVue({
      extraImports: {
        'primevue/button': '/shims/primevue-button.js',
        'primevue/card': '/shims/primevue-card.js',
        'primevue/inputtext': '/shims/primevue-inputtext.js',
        'primevue/inputnumber': '/shims/primevue-inputnumber.js',
        'primevue/selectbutton': '/shims/primevue-selectbutton.js',
      },
    }),
  ],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
  server: {
    // Under the Tauri shell (NETVUE_DEV_SERVER=http://localhost:5173) the page
    // is served from netvue://, relayed from here — so tell Vite's client to
    // open its hot-reload socket on this server directly, not on the page's
    // origin. Harmless for a plain browser or the Photino host.
    hmr: { protocol: 'ws', host: 'localhost', port: 5173, clientPort: 5173 },
  },
  build: {
    // Build straight into the .NET host's static file root
    outDir: fileURLToPath(new URL('../NetVueTemplate.Demo.App/wwwroot', import.meta.url)),
    emptyOutDir: true,
  },
})
