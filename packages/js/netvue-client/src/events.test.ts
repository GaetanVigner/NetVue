import { describe, it, expect, beforeEach, vi } from 'vitest'

async function freshEvents() {
  vi.resetModules()
  return await import('./events.js')
}

describe('events', () => {
  beforeEach(() => {
    vi.resetModules()
  })

  it('falls back to defaultBehavior when nothing is registered', async () => {
    const { runEvent } = await freshEvents()
    const result = runEvent('save', { value: 1 }, (args) => args.value * 2)
    expect(result).toBe(2)
  })

  it('a handler that calls next() falls through to defaultBehavior', async () => {
    const { registerEventHook, runEvent } = await freshEvents()
    registerEventHook<{ value: number }, number>('save', (args, next) => next())

    const result = runEvent('save', { value: 3 }, (args) => args.value * 10)
    expect(result).toBe(30)
  })

  it('a handler can wrap the result of next()', async () => {
    const { registerEventHook, runEvent } = await freshEvents()
    registerEventHook<{ value: number }, number>('save', (args, next) => next() + 1)

    const result = runEvent('save', { value: 3 }, () => 10)
    expect(result).toBe(11)
  })

  it('a handler that does not call next() fully overrides — defaultBehavior never runs', async () => {
    const { registerEventHook, runEvent } = await freshEvents()
    const defaultBehavior = vi.fn(() => 999)
    registerEventHook<{ value: number }, number>('save', () => 42)

    const result = runEvent('save', { value: 3 }, defaultBehavior)

    expect(result).toBe(42)
    expect(defaultBehavior).not.toHaveBeenCalled()
  })

  it('runs handlers highest priority first', async () => {
    const { registerEventHook, runEvent } = await freshEvents()
    const calls: string[] = []

    registerEventHook('order', (_args, next) => {
      calls.push('low')
      return next()
    }, 1)
    registerEventHook('order', (_args, next) => {
      calls.push('high')
      return next()
    }, 10)
    registerEventHook('order', (_args, next) => {
      calls.push('mid')
      return next()
    }, 5)

    runEvent('order', undefined, () => {
      calls.push('default')
    })

    expect(calls).toEqual(['high', 'mid', 'low', 'default'])
  })

  it('equal-priority handlers keep registration order (stable sort)', async () => {
    const { registerEventHook, runEvent } = await freshEvents()
    const calls: string[] = []

    registerEventHook('order', (_args, next) => {
      calls.push('first')
      return next()
    }, 5)
    registerEventHook('order', (_args, next) => {
      calls.push('second')
      return next()
    }, 5)

    runEvent('order', undefined, () => calls.push('default'))

    expect(calls).toEqual(['first', 'second', 'default'])
  })

  it('a higher-priority handler overriding stops lower-priority handlers from running at all', async () => {
    const { registerEventHook, runEvent } = await freshEvents()
    const lowerHandler = vi.fn((_args: undefined, next: () => string) => next())

    registerEventHook('order', lowerHandler, 1)
    registerEventHook('order', () => 'overridden', 10)

    const result = runEvent('order', undefined, () => 'default')

    expect(result).toBe('overridden')
    expect(lowerHandler).not.toHaveBeenCalled()
  })

  it('different event names have independent chains', async () => {
    const { registerEventHook, runEvent } = await freshEvents()
    registerEventHook('a', () => 'from-a')

    expect(runEvent('a', undefined, () => 'default-a')).toBe('from-a')
    expect(runEvent('b', undefined, () => 'default-b')).toBe('default-b')
  })
})
