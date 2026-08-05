export interface StartupStatus {
  message: string
  completed: number
  total: number
  done: boolean
}

const POLL_INTERVAL_MS = 150

/**
 * Polls NetVue.Host's "/startup-status" endpoint until it reports done,
 * calling onUpdate with each snapshot so the caller can render progress. See
 * NetVue.Core's StartupProgress and the progress.Report(...) calls in
 * NetVue.Host for where these messages come from.
 */
export async function waitForStartup(onUpdate: (status: StartupStatus) => void): Promise<void> {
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
      if (status.done) return
    }

    await new Promise((resolve) => setTimeout(resolve, POLL_INTERVAL_MS))
  }
}
