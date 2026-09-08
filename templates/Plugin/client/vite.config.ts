import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import { netVuePlugin } from '@gaetanvigner/plugin-sdk/vite-plugin'

// netVuePlugin() sets up the library-mode build (outDir, entry, format,
// vue/vue-router external) — see @gaetanvigner/plugin-sdk's vite-plugin.ts for
// why those externals are needed and how they resolve at runtime.
export default defineConfig({
  plugins: [vue(), netVuePlugin()],
})
