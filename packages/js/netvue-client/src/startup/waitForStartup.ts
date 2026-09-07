export interface StartupStatus {
  message: string
  completed: number
  total: number
  done: boolean
  /**
   * True once pre-launch discovery has finished and the host is waiting for
   * `POST /launch` before doing anything else — see NetVue.Host's
   * `NetVueHostOptions.TwoPhaseStartup` and NetVue.Core's
   * `StartupProgress.MarkAwaitingLaunch`. Undefined/falsy for an ordinary
   * single-phase host, which never sets it — existing code that only reads
   * `done` keeps working exactly as before. See `createNetVueClient`'s
   * `preLaunchComponent` option for what actually reacts to this.
   */
  awaitingLaunch?: boolean
}

/**
 * Tells a `TwoPhaseStartup` host to leave its pre-launch phase and finish
 * booting for real — the framework-side counterpart of
 * `StartupStatus.awaitingLaunch`. Safe to call against an ordinary
 * single-phase host too: there is no `/launch` route mapped there, so this
 * just gets a 404 back, which callers of this helper have no reason to
 * treat specially (see `createNetVueClient`'s auto-launch fallback).
 */
export async function requestLaunch(): Promise<void> {
  await fetch('/launch', { method: 'POST' })
}

// Adaptive rather than a flat 150 ms.
//
// The old loop slept 150 ms between every poll, including the last one — so the
// shell waited on average 75 ms, and up to 150 ms, AFTER the host had already
// reported Done. That is pure latency in front of first paint, on a screen whose
// whole job is to get out of the way.
//
// Starting fast and backing off covers both shapes of startup. A host with no
// plugins is ready almost immediately and is caught within ~10 ms; a host with
// a dozen plugins takes seconds, and the interval has grown to the same 150 ms
// by then, so the number of requests over a long startup is barely different
// from before.
const FIRST_INTERVAL_MS = 10
const MAX_INTERVAL_MS = 150
const BACKOFF = 1.6

/**
 * Polls NetVue.Host's "/startup-status" endpoint until it reports done,
 * calling onUpdate with each snapshot so the caller can render progress. See
 * NetVue.Core's StartupProgress and the progress.Report(...) calls in
 * NetVue.Host for where these messages come from.
 */
export async function waitForStartup(onUpdate: (status: StartupStatus) => void): Promise<void> {
  let interval = FIRST_INTERVAL_MS

  // eslint-disable-next-line no-constant-condition
  while (true) {
    let status: StartupStatus | null = null
    try {
      const response = await fetch('/startup-status')
      if (response.ok) {
        status = await response.json()
      }
    } catch {
      // Server may not be listening yet on the very first poll or two — keep trying.
    }

    if (status) {
      onUpdate(status)
      // Returning here rather than after the sleep is the other half of the
      // fix: the old loop slept once more before noticing it was finished.
      if (status.done) return
    }

    await new Promise((resolve) => setTimeout(resolve, interval))
    interval = Math.min(Math.round(interval * BACKOFF), MAX_INTERVAL_MS)
  }
}
