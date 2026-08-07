import type { Plugin } from 'vite'

/**
 * Vite config for a NetVue plugin's client bundle: a single ES module entry
 * built in library mode from src/index.ts, with vue/vue-router marked
 * external so the plugin runs on the host shell's exact same instance
 * instead of a second copy — required for reactivity/provide-inject to work
 * across the shell/plugin boundary. The bare `import ... from "vue"` this
 * leaves in the output resolves at runtime via the host app's import map
 * (see @GaetanVigner/client's vite-plugin), not via Rollup's `output.globals`,
 * which only rewrites externals for UMD/IIFE output, not the ES format used
 * here.
 *
 * `extraExternal` covers the same need for anything else the host shell
 * shares beyond vue/vue-router — a UI library whose components use
 * inject() to read context the shell's own app.use(...) call provides, for
 * instance. Pair with a matching `extraImports` entry in the host app's own
 * `netVue()` call (see @GaetanVigner/client's vite-plugin) so the bare import
 * this leaves in the output actually resolves at runtime.
 */
export function netVuePlugin(options?: { extraExternal?: string[] }): Plugin {
  return {
    name: 'netvue-plugin-sdk',
    config: () => ({
      build: {
        // NetVue.Host's PluginLoader publishes this dist/ under the host's
        // wwwroot/plugins/<name>/ at startup and points the manifest at it.
        outDir: 'dist',
        emptyOutDir: true,
        lib: {
          entry: 'src/index.ts',
          formats: ['es'],
          fileName: () => 'index.js',
        },
        rollupOptions: {
          external: ['vue', 'vue-router', ...(options?.extraExternal ?? [])],
        },
      },
    }),
  }
}
