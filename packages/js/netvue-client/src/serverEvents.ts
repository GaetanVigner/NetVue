import { getCurrentScope, onScopeDispose } from 'vue'

/**
 * One event as the host publishes it on `GET /events` — the shape of each
 * SSE frame's `data:` line (see NetVue.Host's ServerEvents). `payload` is
 * whatever the publisher attached; the publisher documents it, like a REST
 * response body.
 */
export interface ServerEvent<TPayload = unknown> {
  name: string
  payload: TPayload
  occurredAt: string
}

export type ServerEventHandler<TPayload = unknown> = (event: ServerEvent<TPayload>) => void

/**
 * The part of `EventSource` this module uses, so a test (or an unusual host)
 * can hand in its own. Named listeners only: the host emits every frame with
 * an `event:` line, which `EventSource` dispatches to `addEventListener(name)`
 * and never to `onmessage`.
 */
export interface ServerEventSource {
  addEventListener(type: string, listener: (event: MessageEvent<string>) => void): void
  close(): void
}

export interface ConnectOptions {
  /** Defaults to `/events`, same origin as the shell. */
  url?: string
  /** Defaults to `new EventSource(url)`. */
  createSource?: (url: string) => ServerEventSource
}

// Process-wide, like the host's own bus: there is exactly one shell page and
// exactly one channel to the host, and a plugin bundle (compiled separately,
// see host.ts) must reach the SAME subscription table as the shell.
const handlers = new Map<string, Set<ServerEventHandler>>()
let source: ServerEventSource | null = null
let listening = new Set<string>()

/**
 * Opens the server-to-client channel. Idempotent: the second call is a
 * no-op. `createNetVueClient` calls this once startup is done; an app that
 * boots differently calls it itself.
 *
 * Reconnection is `EventSource`'s own: a dropped connection — including the
 * one the page itself drops when it reloads — is retried by the browser with
 * its built-in backoff, and the host accepts a new connection at any time.
 * Events published while disconnected are NOT replayed; a subscriber that
 * cares about state re-reads it on reconnect rather than reconstructing it
 * from history.
 */
export function connectServerEvents(options?: ConnectOptions): void {
  if (source) return

  const url = options?.url ?? '/events'
  const create = options?.createSource ?? ((u: string) => new EventSource(u))
  source = create(url)
  listening = new Set()
  for (const name of handlers.keys()) {
    listen(name)
  }
}

/** Closes the channel and forgets every subscription. For tests and for an app tearing itself down. */
export function disconnectServerEvents(): void {
  source?.close()
  source = null
  listening = new Set()
  handlers.clear()
}

/**
 * Reacts to every future occurrence of `name`. Returns the unsubscribe
 * function. Safe to call before `connectServerEvents`: the subscription is
 * attached when the channel opens.
 *
 * A handler that throws is reported to the console and does not stop the
 * others — the same containment the host applies on its side.
 */
export function onServerEvent<TPayload = unknown>(
  name: string,
  handler: ServerEventHandler<TPayload>,
): () => void {
  let set = handlers.get(name)
  if (!set) {
    set = new Set()
    handlers.set(name, set)
  }
  set.add(handler as ServerEventHandler)
  listen(name)

  return () => {
    const current = handlers.get(name)
    current?.delete(handler as ServerEventHandler)
    if (current && current.size === 0) handlers.delete(name)
  }
}

/**
 * `onServerEvent` for a component or a store: unsubscribes when the calling
 * effect scope is disposed, so a screen that leaves does not keep reacting.
 * Outside a scope (a plugin's `register()`, say) it behaves exactly like
 * `onServerEvent` and the caller keeps the returned function.
 */
export function useServerEvents<TPayload = unknown>(
  name: string,
  handler: ServerEventHandler<TPayload>,
): () => void {
  const off = onServerEvent(name, handler)
  if (getCurrentScope()) {
    onScopeDispose(off)
  }
  return off
}

function listen(name: string): void {
  if (!source || listening.has(name)) return
  listening.add(name)
  source.addEventListener(name, (message) => dispatch(name, message.data))
}

function dispatch(name: string, data: string): void {
  const set = handlers.get(name)
  if (!set || set.size === 0) return

  let event: ServerEvent
  try {
    event = JSON.parse(data) as ServerEvent
  } catch (error) {
    console.error(`[netvue] Unreadable server event "${name}"`, error)
    return
  }

  for (const handler of [...set]) {
    try {
      handler(event)
    } catch (error) {
      console.error(`[netvue] A handler for "${name}" threw`, error)
    }
  }
}

// ---- Lifecycle ----------------------------------------------------------

/** What `GET /lifecycle` answers — see NetVue.Core's LifecycleReport. */
export interface LifecycleReport {
  state: 'Booting' | 'Running' | 'Reloading' | 'SafeMode' | string
  generation: number
  lastReloadAt: string | null
  lastReloadReason: string | null
}

export interface ReloadResult {
  accepted: boolean
  deniedReason: string | null
}

export const LifecycleEvents = {
  reloading: 'lifecycle.reloading',
  reloaded: 'lifecycle.reloaded',
  stateChanged: 'lifecycle.state',
} as const

export async function fetchLifecycle(): Promise<LifecycleReport> {
  const response = await fetch('/lifecycle')
  if (!response.ok) throw new Error(`GET /lifecycle answered ${response.status}`)
  return (await response.json()) as LifecycleReport
}

/**
 * Asks the host to tear its composition down and build it again — the
 * "Apply" behind a settings screen. Resolves with the host's answer: a
 * refusal carries the application's own reason (a transaction in progress),
 * for the operator to read. Does NOT reload the page itself: the host
 * publishes `lifecycle.reloading`, and `watchLifecycle` reacts to that, so a
 * reload requested by a remote tool reloads this page too.
 */
export async function requestReload(reason: string): Promise<ReloadResult> {
  const response = await fetch('/lifecycle/reload', {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ reason }),
  })
  return (await response.json()) as ReloadResult
}

/**
 * Reloads the page when the host announces a reload. Called by
 * `createNetVueClient`; exposed for an app that boots differently.
 *
 * A full page reload, on purpose: Vue cannot un-register a component and an
 * imported ES module cannot be unloaded, so the only honest way to drop the
 * previous composition's plugin bundles is to start the page over. The
 * reloaded page polls `/startup-status`, which the host reset BEFORE
 * publishing the event, so it waits on the overlay until the new composition
 * is complete.
 */
export function watchLifecycle(reload: () => void = () => window.location.reload()): () => void {
  return onServerEvent(LifecycleEvents.reloading, () => reload())
}
