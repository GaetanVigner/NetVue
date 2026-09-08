import { fileURLToPath, URL } from 'node:url'

import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import { netVue } from '@gaetanvigner/client/vite-plugin'

export default defineConfig({
  plugins: [vue(), netVue()],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
  build: {
    // Build straight into the .NET host's static file root
    outDir: fileURLToPath(new URL('../NetVueApp.App/wwwroot', import.meta.url)),
    emptyOutDir: true,
  },
})
