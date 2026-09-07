import type { Router } from 'vue-router'
import type { PluginHost } from '@GaetanVigner/plugin-sdk'
import { createPluginHost } from './host.js'

interface ModuleRoute {
  path: string
  componentName: string
  name?: string
}

interface PluginManifestEntry {
  name: string
  entryScript: string
  routes: ModuleRoute[]
  styleSheet?: string | null
}

interface PluginManifest {
  plugins: PluginManifestEntry[]
}

interface PluginModule {
  default?: (host: PluginHost, routes: ModuleRoute[]) => void
}

/**
 * Fetches manifest.json (written by NetVue.Host at startup) and dynamically
 * imports every plugin's entry script, calling its default export with a
 * PluginHost so it can register routes and UI extensions. Must run before the
 * app mounts so plugin routes exist before the router resolves the initial URL.
 */
export async function loadPlugins(router: Router, extraGlobals?: Record<string, unknown>): Promise<void> {
  let manifest: PluginManifest
  try {
    const response = await fetch('/manifest.json')
    if (!response.ok) return
    manifest = await response.json()
  } catch {
    // No manifest yet — e.g. the host app hasn't run once to generate it.
    return
  }

  const host = createPluginHost(router, extraGlobals)

  // Fetch every bundle at once, then register them in manifest order.
  //
  // The two halves are separated on purpose. Fetching used to be sequential —
  // `for (...) { await import(...) }` — so N plugins meant N HTTP round trips
  // one after another, each waiting on the last, when nothing about them is
  // ordered. Registration, on the other hand, MUST stay ordered and sequential:
  // menu and card priorities resolve last-writer-wins at equal priority, and
  // routes are added in the order plugins ask for them, so racing the default
  // exports would make the shell's layout depend on network timing.
  //
  // Stylesheets are still requested before the modules they belong to, for the
  // same reason as before: Vite's library-mode build extracts a plugin's Vue SFC
  // <style> blocks into a separate style.css that importing the JS does not pull
  // in.
  for (const plugin of manifest.plugins) {
    if (plugin.styleSheet) {
      loadStyleSheet(plugin.styleSheet)
    }
  }

  // allSettled, not all: one plugin failing to load must not take the others
  // with it — the same containment the sequential loop had with its try/catch.
  const loaded = await Promise.allSettled(
    manifest.plugins.map(
      (plugin) => import(/* @vite-ignore */ plugin.entryScript) as Promise<PluginModule>,
    ),
  )

  loaded.forEach((result, index) => {
    const plugin = manifest.plugins[index]
    if (result.status === 'rejected') {
      console.error(
        `Failed to load plugin "${plugin.name}" from ${plugin.entryScript}`,
        result.reason,
      )
      return
    }

    try {
      result.value.default?.(host, plugin.routes)
    } catch (error) {
      // A plugin whose entry script throws while registering is contained the
      // same way as one that failed to download.
      console.error(`Plugin "${plugin.name}" failed while registering`, error)
    }
  })
}

function loadStyleSheet(href: string): void {
  if (document.querySelector(`link[href="${href}"]`)) return

  const link = document.createElement('link')
  link.rel = 'stylesheet'
  link.href = href
  document.head.appendChild(link)
}
