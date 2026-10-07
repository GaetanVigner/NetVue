import { describe, it, expect, vi, afterEach } from 'vitest'
import { effectScope } from 'vue'
import {
  connectServerEvents,
  disconnectServerEvents,
  onServerEvent,
  useServerEvents,
  watchLifecycle,
  requestReload,
  fetchLifecycle,
  type ServerEventSource,
} from './serverEvents.js'

/** A hand-driven EventSource: the test decides what arrives and when. */
class FakeSource implements ServerEventSource {
  readonly listeners = new Map<string, Array<(event: MessageEvent<string>) => void>>()
  closed = false

  addEventListener(type: string, listener: (event: MessageEvent<string>) => void): void {
    const list = this.listeners.get(type) ?? []
    list.push(listener)
    this.listeners.set(type, list)
  }

  close(): void {
    this.closed = true
  }

  emit(name: string, payload: unknown): void {
    const data = JSON.stringify({ name, payload, occurredAt: '2026-10-07T10:00:00Z' })
    for (const listener of this.listeners.get(name) ?? []) {
      listener({ data } as MessageEvent<string>)
    }
  }

  emitRaw(name: string, data: string): void {
    for (const listener of this.listeners.get(name) ?? []) {
      listener({ data } as MessageEvent<string>)
    }
  }
}

function connect(): FakeSource {
  const source = new FakeSource()
  connectServerEvents({ createSource: () => source })
  return source
}

describe('server events', () => {
  afterEach(() => {
    disconnectServerEvents()
    vi.unstubAllGlobals()
    vi.restoreAllMocks()
  })

  it('delivers a named event to its subscribers with the parsed envelope', () => {
    const source = connect()
    const seen: unknown[] = []
    onServerEvent<{ code: string }>('Devices.BarcodeRead', (event) => seen.push(event))

    source.emit('Devices.BarcodeRead', { code: '3017620422003' })

    expect(seen).toEqual([
      { name: 'Devices.BarcodeRead', payload: { code: '3017620422003' }, occurredAt: '2026-10-07T10:00:00Z' },
    ])
  })

  it('attaches subscriptions made before the channel opened', () => {
    const seen: string[] = []
    onServerEvent('x', (event) => seen.push(event.name))

    const source = connect()
    source.emit('x', null)

    expect(seen).toEqual(['x'])
  })

  it('registers one listener per name on the source, however many subscribers', () => {
    const source = connect()
    onServerEvent('x', () => {})
    onServerEvent('x', () => {})

    expect(source.listeners.get('x')).toHaveLength(1)
  })

  it('stops delivering after unsubscribe', () => {
    const source = connect()
    const handler = vi.fn()
    const off = onServerEvent('x', handler)

    off()
    source.emit('x', null)

    expect(handler).not.toHaveBeenCalled()
  })

  it('contains a throwing handler and still calls the others', () => {
    const source = connect()
    const error = vi.spyOn(console, 'error').mockImplementation(() => {})
    const second = vi.fn()
    onServerEvent('x', () => {
      throw new Error('boom')
    })
    onServerEvent('x', second)

    source.emit('x', null)

    expect(second).toHaveBeenCalledTimes(1)
    expect(error).toHaveBeenCalled()
  })

  it('reports an unreadable frame instead of throwing', () => {
    const source = connect()
    const error = vi.spyOn(console, 'error').mockImplementation(() => {})
    const handler = vi.fn()
    onServerEvent('x', handler)

    source.emitRaw('x', '{not json')

    expect(handler).not.toHaveBeenCalled()
    expect(error).toHaveBeenCalled()
  })

  it('connects once: a second connect is a no-op', () => {
    const first = new FakeSource()
    const second = new FakeSource()
    connectServerEvents({ createSource: () => first })
    connectServerEvents({ createSource: () => second })
    onServerEvent('x', () => {})

    expect(first.listeners.has('x')).toBe(true)
    expect(second.listeners.has('x')).toBe(false)
  })

  it('useServerEvents unsubscribes when the effect scope is disposed', () => {
    const source = connect()
    const handler = vi.fn()
    const scope = effectScope()
    scope.run(() => useServerEvents('x', handler))

    scope.stop()
    source.emit('x', null)

    expect(handler).not.toHaveBeenCalled()
  })

  it('watchLifecycle reloads the page on lifecycle.reloading', () => {
    const source = connect()
    const reload = vi.fn()
    watchLifecycle(reload)

    source.emit('lifecycle.reloading', { state: 'Reloading', generation: 1 })

    expect(reload).toHaveBeenCalledTimes(1)
  })

  it('requestReload POSTs the reason and returns the host answer', async () => {
    const fetchMock = vi.fn().mockResolvedValue({
      ok: false,
      status: 409,
      json: () => Promise.resolve({ accepted: false, deniedReason: 'Une transaction est en cours.' }),
    })
    vi.stubGlobal('fetch', fetchMock)

    const result = await requestReload('operator pressed Apply')

    expect(fetchMock).toHaveBeenCalledWith('/lifecycle/reload', {
      method: 'POST',
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ reason: 'operator pressed Apply' }),
    })
    expect(result).toEqual({ accepted: false, deniedReason: 'Une transaction est en cours.' })
  })

  it('fetchLifecycle returns the report', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue({
        ok: true,
        json: () => Promise.resolve({ state: 'Running', generation: 2, lastReloadAt: null, lastReloadReason: null }),
      }),
    )

    const report = await fetchLifecycle()

    expect(report.state).toBe('Running')
    expect(report.generation).toBe(2)
  })
})
