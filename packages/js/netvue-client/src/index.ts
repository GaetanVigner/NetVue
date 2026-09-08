import { createApp, reactive, type App, type Component } from 'vue'
import type { Router } from 'vue-router'
import { loadPlugins } from './loader.js'
import { waitForStartup, requestLaunch, type StartupStatus } from './startup/waitForStartup.js'
import { StartupOverlay } from './startup/StartupOverlay.js'
import { BootShell } from './startup/BootShell.js'

export { registerExtension, overrideComponent, getExtensions, resolveComponent } from './registry.js'
export { createPluginHost } from './host.js'
export { loadPlugins } from './loader.js'
export { waitForStartup, requestLaunch, type StartupStatus } from './startup/waitForStartup.js'
export { StartupOverlay } from './startup/StartupOverlay.js'
export { BootShell } from './startup/BootShell.js'
export { ExtensionPoint } from './components/ExtensionPoint.js'
export { CardList } from './components/CardList.js'
export { registerMenuEntry, getMenu } from './menu.js'
export { registerCard, getCards } from './cards.js'
export { registerEventHook, runEvent } from './events.js'
export { openModal, closeModal, ModalHost } from './modal.js'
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
  /** Replaces the default StartupOverlay shown while plugins load. */
  loadingComponent?: Component
  /**
   * Shown instead of the loading overlay while `StartupStatus.awaitingLaunch`
   * is true — i.e. only for a host with `NetVueHostOptions.TwoPhaseStartup`
   * set, and only once its pre-launch discovery has actually finished.
   * Receives the same reactive `status` prop the loading component does, so
   * it can read plugin-related detail off it if useful; it decides for
   * itself when to call `requestLaunch()` (a settings/activation screen with
   * a "Launch" button is the expected shape, but nothing here requires that).
   *
   * Left unset on purpose is a real, working choice, not an oversight: a
   * two-phase host with no `preLaunchComponent` calls `requestLaunch()`
   * itself the moment `awaitingLaunch` is observed, so the app still skips
   * loading its own data before the window opens (the whole point of
   * `TwoPhaseStartup`) without forcing every such app to show an operator
   * screen it may not want.
   */
  preLaunchComponent?: Component
  /**
   * Wire up whatever `preLaunchComponent` itself needs — a UI library, most
   * likely, if it is built from the same components as the app's own
   * settings screen — onto the SEPARATE app instance that hosts the boot
   * sequence. Mirrors `mount`, but for that instance rather than the real
   * one: `preLaunchComponent` (and the default StartupOverlay, which needs
   * nothing) render inside `bootApp`, not inside whatever `mount` builds,
   * and the two are never merged. Skipped entirely when nothing is needed —
   * the default StartupOverlay has no dependency to wire up.
   */
  mountBoot?: (app: App) => void
  /** Extra globals (beyond vue/vue-router) dynamically-loaded plugins should be able to read off window — a UI library's runtime, for instance. */
  extraGlobals?: Record<string, unknown>
}

/**
 * Runs a NetVue host app's client-side bootstrap sequence: shows a loading
 * screen immediately (the manifest plugin discovery writes isn't ready
 * yet), polls NetVue.Host's "/startup-status" until it's done — pausing on
 * `preLaunchComponent` instead, if one was supplied, for as long as the host
 * reports `awaitingLaunch` — lets every plugin register its routes/UI
 * extensions before the router resolves the initial URL, then swaps in the
 * real app.
 */
export async function createNetVueClient(options: NetVueClientOptions): Promise<void> {
  const status = reactive<StartupStatus>({ message: 'Starting…', completed: 0, total: 1, done: false })

  const bootApp = createApp(BootShell, {
    status,
    loadingComponent: options.loadingComponent ?? StartupOverlay,
    preLaunchComponent: options.preLaunchComponent,
  })
  options.mountBoot?.(bootApp)
  bootApp.mount('#app')

  // Set once launch has been asked for — by the pre-launch screen calling
  // requestLaunch() itself, or by the fallback below — so a status snapshot
  // that still reads awaitingLaunch (the host hasn't processed POST /launch
  // yet; see NetVueHost's own doc comment on why that's fire-and-forget from
  // the client's point of view) doesn't trigger a second call on every poll.
  let launchRequested = false

  await waitForStartup((next) => {
    Object.assign(status, next)
    if (status.awaitingLaunch && !options.preLaunchComponent && !launchRequested) {
      launchRequested = true
      void requestLaunch()
    }
  })
  await loadPlugins(options.router, options.extraGlobals)

  bootApp.unmount()

  const app = createApp(options.rootComponent)
  options.mount(app)
}
