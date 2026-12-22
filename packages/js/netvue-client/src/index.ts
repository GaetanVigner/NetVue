import { createApp, reactive, type App, type Component } from 'vue'
import type { Router } from 'vue-router'
import { loadPlugins } from './loader.js'
import { waitForStartup, type StartupStatus } from './startup/waitForStartup.js'
import { StartupOverlay } from './startup/StartupOverlay.js'
import { connectServerEvents, watchLifecycle } from './serverEvents.js'

export { registerExtension, overrideComponent, getExtensions, resolveComponent } from './registry.js'
export { createPluginHost } from './host.js'
export { loadPlugins } from './loader.js'
export { waitForStartup, type StartupStatus } from './startup/waitForStartup.js'
export { StartupOverlay } from './startup/StartupOverlay.js'
export { ExtensionPoint } from './components/ExtensionPoint.js'
export { CardList } from './components/CardList.js'
export { registerMenuEntry, getMenu } from './menu.js'
export { registerCard, getCards } from './cards.js'
export { registerEventHook, runEvent } from './events.js'
export { openModal, closeModal, ModalHost } from './modal.js'
export {
  connectServerEvents,
  disconnectServerEvents,
  onServerEvent,
  useServerEvents,
  watchLifecycle,
  fetchLifecycle,
  requestReload,
  LifecycleEvents,
  type ServerEvent,
  type ServerEventHandler,
  type ServerEventSource,
  type LifecycleReport,
  type ReloadResult,
} from './serverEvents.js'
// Re-exported so an app building its own menu/card-grid UI doesn't need a
// direct dependency on @gaetanvigner/plugin-sdk just for these shapes.
export type { MenuEntry, MenuAction, CardEntry, EventHandler } from '@gaetanvigner/plugin-sdk'

// Deliberately not named create*NetVueApp*: a netvue-app scaffold's own
// sourceName is "NetVueApp", and dotnet new's scaffolding does a literal
// substring replacement of that name across every file it generates —
// including this call site — so an identifier containing "NetVueApp" here
// would get silently mangled into the scaffolded app's own name the moment
// someone ran `dotnet new netvue-app -n SomethingElse`.
export interface NetVueClientOptions {
  router: Router
  rootComponent: Component
  /** Wire up app-specific plugins here — pinia, the router, a UI library, etc. */
  mount: (app: App) => void
  /** Replaces the default StartupOverlay shown while the host composes. Receives the reactive `status` prop. */
  loadingComponent?: Component
  /**
   * Wire up whatever `loadingComponent` itself needs — a UI library, most
   * likely — onto the SEPARATE app instance that hosts the boot sequence.
   * Mirrors `mount`, but for that instance rather than the real one. Skipped
   * entirely when nothing is needed: the default StartupOverlay has no
   * dependency to wire up.
   */
  mountBoot?: (app: App) => void
  /** Extra globals (beyond vue/vue-router) dynamically-loaded plugins should be able to read off window — a UI library's runtime, for instance. */
  extraGlobals?: Record<string, unknown>
  /**
   * Whether to open the server-to-client channel and reload the page when
   * the host announces a reload (`lifecycle.reloading`). Defaults to true;
   * an app that handles the channel itself sets false and calls
   * `connectServerEvents`/`watchLifecycle` on its own terms.
   */
  serverEvents?: boolean
}

/**
 * Runs a NetVue host app's client-side bootstrap sequence: shows a loading
 * screen immediately (the manifest the host writes isn't ready yet), polls
 * NetVue.Host's "/startup-status" until it's done, lets every plugin register
 * its routes/UI extensions before the router resolves the initial URL, then
 * swaps in the real app and opens the server-to-client channel.
 *
 * On a hot reload the host resets its startup status and publishes
 * `lifecycle.reloading`; `watchLifecycle` reloads the page, which runs this
 * sequence again against the new composition. That is the whole client side
 * of a reload.
 */
export async function createNetVueClient(options: NetVueClientOptions): Promise<void> {
  const status = reactive<StartupStatus>({ message: 'Starting…', completed: 0, total: 1, done: false })

  const bootApp = createApp(options.loadingComponent ?? StartupOverlay, { status })
  options.mountBoot?.(bootApp)
  bootApp.mount('#app')

  await waitForStartup((next) => {
    Object.assign(status, next)
  })
  await loadPlugins(options.router, options.extraGlobals)

  bootApp.unmount()

  const app = createApp(options.rootComponent)
  options.mount(app)

  if (options.serverEvents ?? true) {
    connectServerEvents()
    watchLifecycle()
  }
}
