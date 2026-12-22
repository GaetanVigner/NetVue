import * as Vue from 'vue'
import * as VueRouterNS from 'vue-router'
import type { Router } from 'vue-router'
import type { PluginHost } from '@gaetanvigner/plugin-sdk'
import { registerExtension, overrideComponent, getExtensions } from './registry.js'
import { registerMenuEntry } from './menu.js'
import { registerCard, getCards } from './cards.js'
import { registerEventHook, runEvent } from './events.js'
import { openModal, closeModal } from './modal.js'
import { onServerEvent } from './serverEvents.js'

// Plugin bundles are built as standalone ES modules that mark "vue" and
// "vue-router" as external and resolve them from these globals (see
// @gaetanvigner/plugin-sdk's vite-plugin). That way every plugin shares the exact
// same Vue runtime instance as the shell, which is required for
// reactivity/provide-inject to work across the shell/plugin component
// boundary.
declare global {
  interface Window {
    Vue: typeof Vue
    VueRouter: typeof VueRouterNS
  }
}

/**
 * Exposes the host app's own vue/vue-router instance on window (for plugin
 * bundles to resolve via the import map @gaetanvigner/client's vite-plugin
 * injects), plus anything else the host app wants dynamically-loaded
 * plugins to share — a UI library, for instance — via extraGlobals.
 */
export function createPluginHost(router: Router, extraGlobals?: Record<string, unknown>): PluginHost {
  window.Vue = Vue
  window.VueRouter = VueRouterNS
  if (extraGlobals) {
    Object.assign(window, extraGlobals)
  }

  return {
    addRoute: (route) => router.addRoute(route),
    registerExtension,
    overrideComponent,
    getExtensions,
    registerMenuEntry,
    registerCard,
    getCards,
    registerEventHook,
    runEvent,
    openModal,
    closeModal,
    onServerEvent,
  }
}
