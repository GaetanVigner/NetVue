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

  for (const plugin of manifest.plugins) {
    try {
      // Vite's library-mode build extracts a plugin's Vue SFC <style>
      // blocks (and any imported CSS) into a separate style.css — importing
      // the JS module below does NOT load it automatically, so it's loaded
      // explicitly first to avoid a flash of unstyled content.
      if (plugin.styleSheet) {
        loadStyleSheet(plugin.styleSheet)
      }

      const mod: PluginModule = await import(/* @vite-ignore */ plugin.entryScript)
      mod.default?.(host, plugin.routes)
    } catch (error) {
      console.error(`Failed to load plugin "${plugin.name}" from ${plugin.entryScript}`, error)
    }
  }
}

function loadStyleSheet(href: string): void {
  if (document.querySelector(`link[href="${href}"]`)) return

  const link = document.createElement('link')
  link.rel = 'stylesheet'
  link.href = href
  document.head.appendChild(link)
}
