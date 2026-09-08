import type { EventHandler } from '@gaetanvigner/plugin-sdk'

interface HookEntry {
  handler: EventHandler
  priority: number
}

const hooks = new Map<string, HookEntry[]>()

/** Registers a handler in eventName's chain — highest priority runs first. Ties keep registration order (stable sort). */
export function registerEventHook<TArgs = unknown, TResult = unknown>(
  eventName: string,
  handler: EventHandler<TArgs, TResult>,
  priority = 0,
): void {
  const list = hooks.get(eventName) ?? []
  list.push({ handler: handler as EventHandler, priority })
  list.sort((a, b) => b.priority - a.priority)
  hooks.set(eventName, list)
}

/**
 * Runs eventName's handler chain starting from the highest-priority
 * handler. Each handler decides, per call, whether to call `next()` and
 * fall through (optionally transforming the result) or not call it at all
 * (a full override — nothing lower in the chain, including
 * defaultBehavior, runs). Falls straight to defaultBehavior if nothing is
 * registered for eventName.
 */
export function runEvent<TArgs = unknown, TResult = unknown>(
  eventName: string,
  args: TArgs,
  defaultBehavior: (args: TArgs) => TResult,
): TResult {
  const chain = hooks.get(eventName) ?? []

  const dispatch = (index: number): TResult => {
    if (index >= chain.length) {
      return defaultBehavior(args)
    }
    const handler = chain[index].handler as EventHandler<TArgs, TResult>
    return handler(args, () => dispatch(index + 1))
  }

  return dispatch(0)
}
