import { fileURLToPath, URL } from 'node:url'

import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import { netVue } from '@GaetanVigner/client/vite-plugin'

export default defineConfig({
  plugins: [vue(), netVue()],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
  server: {
    // Lets the Tauri shell relay this dev server (NETVUE_DEV_SERVER) while
    // the hot-reload socket still connects here directly. Harmless otherwise.
    hmr: { protocol: 'ws', host: 'localhost', port: 5173, clientPort: 5173 },
  },
  build: {
    // Build straight into the .NET host's static file root
    outDir: fileURLToPath(new URL('../NetVueApp.App/wwwroot', import.meta.url)),
    emptyOutDir: true,
  },
})
