import type { Plugin } from 'vite'
import { VUE_SHIM, VUE_ROUTER_SHIM } from './shims.js'

/**
 * Lets a NetVue host app's dynamically-`import()`ed plugin bundles resolve
 * their external `vue`/`vue-router` imports against the host's own
 * already-loaded instance, without hand-maintaining an import map or shim
 * files in the app itself:
 *
 *  - injects the import map into index.html's <head> — has to land in the
 *    initial HTML, since browsers only honor one registered before any
 *    module script starts, so it can't be added dynamically once the
 *    plugin loader needs it.
 *  - serves the two shim files it points at in dev (configureServer) and
 *    emits them as build output (generateBundle).
 *
 * `extraImports` merges additional entries into the same import map — for
 * anything else the host app shares with plugins beyond vue/vue-router (see
 * `extraGlobals` on createNetVueClient/createPluginHost). A browser only
 * honors one import map per document, so extra entries have to go through
 * this same tag rather than a second one; the shim files those extra
 * entries point at are the app's own responsibility (e.g. under `public/`,
 * which Vite serves as static files without any help from this plugin).
 */
export function netVue(options?: { extraImports?: Record<string, string> }): Plugin {
  const importMapTag = `<script type="importmap">${JSON.stringify({
    imports: {
      vue: '/shims/vue.js',
      'vue-router': '/shims/vue-router.js',
      ...options?.extraImports,
    },
  })}</script>`

  return {
    name: 'netvue-client',
    transformIndexHtml(html) {
      return html.replace('<head>', `<head>\n    ${importMapTag}`)
    },
    configureServer(server) {
      server.middlewares.use((req, res, next) => {
        if (req.url === '/shims/vue.js') {
          res.setHeader('Content-Type', 'application/javascript')
          res.end(VUE_SHIM)
          return
        }
        if (req.url === '/shims/vue-router.js') {
          res.setHeader('Content-Type', 'application/javascript')
          res.end(VUE_ROUTER_SHIM)
          return
        }
        next()
      })
    },
    generateBundle() {
      this.emitFile({ type: 'asset', fileName: 'shims/vue.js', source: VUE_SHIM })
      this.emitFile({ type: 'asset', fileName: 'shims/vue-router.js', source: VUE_ROUTER_SHIM })
    },
  }
}
