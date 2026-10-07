import type { Component } from 'vue'
import type { RouteRecordRaw } from 'vue-router'

/**
 * What a menu entry does when activated. `modal` opens via the same
 * ModalHost every host.openModal(...) call uses — see @gaetanvigner/client's
 * modal.ts. Reach for a real second native window instead of `modal` only
 * when the "screen" genuinely needs its own OS window (a second monitor, its
 * own taskbar entry) — that's a NetVue.Host-level concern, not this one.
 */
export type MenuAction =
  | { type: 'route'; path: string }
  | { type: 'modal'; component: Component; props?: Record<string, unknown> }
  | { type: 'command'; run: () => void }

/**
 * `category` groups entries into the menu's live category → entries
 * dictionary — the first registration into a category name creates it, no
 * predeclaration needed. `id` is unique across the whole menu (not just its
 * category): a plugin can target another plugin's `id` with a higher
 * `priority` to replace it outright, same convention as `CardEntry`.
 */
export interface MenuEntry {
  id: string
  category: string
  label: string
  icon?: string
  /** Sort key within its category (higher first) AND the tiebreaker when two
   *  registrations target the same id (higher wins; equal priority logs a
   *  warning and the later registration wins). Defaults to 0. */
  priority?: number
  action: MenuAction
}

/**
 * `id` is unique within `listName` only (unlike MenuEntry.id, which is
 * global) — registering a NEW id adds to the list, registering an EXISTING
 * id replaces it subject to the same priority rule as MenuEntry.
 */
export interface CardEntry {
  id: string
  listName: string
  component: Component
  priority?: number
  data?: unknown
}

/**
 * A handler in an event hook's priority-ordered chain. Call `next()` to fall
 * through to the next-lower-priority handler (or the caller's
 * defaultBehavior if none remain) and optionally use/transform its result —
 * that's "wrap". Don't call it at all to fully replace whatever would have
 * happened — that's "override". Which one a given plugin should do is a
 * choice made per-call, not baked into the registration.
 */
export type EventHandler<TArgs = unknown, TResult = unknown> = (args: TArgs, next: () => TResult) => TResult

/**
 * Given to a plugin's default export by the host shell's loader — the
 * plugin's side of the contract for wiring itself into the host app's
 * router and UI. The shell's own implementation lives in @gaetanvigner/client's
 * createPluginHost, built against this same type.
 */
export interface PluginHost {
  addRoute(route: RouteRecordRaw): void

  registerExtension(pointName: string, component: Component, order?: number): void
  overrideComponent(name: string, component: Component): void
  // Read access to the same registry registerExtension writes to — useful if
  // this plugin overrides a whole page and wants to still render other
  // plugins' contributions to an extension point that lived inside it.
  /**
   * Readonly because the shell hands back a shared, cached array rather than
   * building a fresh one per call — see the client's registry.ts for why (this
   * runs inside a Vue render function). Sorting or splicing the result would
   * corrupt what every other caller sees; the type says so instead of leaving
   * it to be discovered.
   */
  getExtensions(pointName: string): readonly Component[]

  registerMenuEntry(entry: MenuEntry): void

  registerCard(entry: CardEntry): void
  /** Readonly for the same reason as {@link PluginHost.getExtensions}: a shared, cached array. */
  getCards(listName: string): readonly CardEntry[]

  registerEventHook<TArgs = unknown, TResult = unknown>(
    eventName: string,
    handler: EventHandler<TArgs, TResult>,
    priority?: number,
  ): void
  /** Runs eventName's handler chain, highest priority first, falling back to defaultBehavior if none handle it (or all call next()). */
  runEvent<TArgs = unknown, TResult = unknown>(
    eventName: string,
    args: TArgs,
    defaultBehavior: (args: TArgs) => TResult,
  ): TResult

  openModal(component: Component, props?: Record<string, unknown>): void
  closeModal(): void

  /**
   * Reacts to an event the host publishes on its server-to-client channel
   * (NetVue.Host's `GET /events`, fed by the .NET `AppEventBus`): a scanner
   * reading, a terminal answering, the host about to reload. The envelope is
   * `{ name, payload, occurredAt }`; the publisher documents `payload`.
   * Returns the unsubscribe function — a plugin that subscribes from a
   * component should unsubscribe when it unmounts.
   */
  onServerEvent<TPayload = unknown>(
    name: string,
    handler: (event: { name: string; payload: TPayload; occurredAt: string }) => void,
  ): () => void
}
