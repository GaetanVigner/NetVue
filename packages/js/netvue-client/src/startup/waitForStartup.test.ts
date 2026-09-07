import { describe, it, expect, vi, afterEach } from 'vitest'
import { waitForStartup, requestLaunch, type StartupStatus } from './waitForStartup.js'

function jsonResponse(body: unknown, ok = true): Response {
  return { ok, json: () => Promise.resolve(body) } as Response
}

describe('waitForStartup', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    vi.useRealTimers()
  })

  it('resolves as soon as the endpoint reports done', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(jsonResponse({ message: 'Ready', completed: 1, total: 1, done: true })),
    )

    const updates: StartupStatus[] = []
    await waitForStartup((status) => updates.push(status))

    expect(updates).toEqual([{ message: 'Ready', completed: 1, total: 1, done: true }])
  })

  it('keeps polling and reporting updates until done', async () => {
    vi.useFakeTimers()
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse({ message: 'Loading A', completed: 0, total: 2, done: false }))
      .mockResolvedValueOnce(jsonResponse({ message: 'Loading B', completed: 1, total: 2, done: false }))
      .mockResolvedValueOnce(jsonResponse({ message: 'Ready', completed: 2, total: 2, done: true }))
    vi.stubGlobal('fetch', fetchMock)

    const updates: StartupStatus[] = []
    const donePromise = waitForStartup((status) => updates.push(status))

    // Each iteration awaits fetch (a resolved promise, needs a microtask
    // flush) then a real setTimeout — advance in lockstep so all three
    // iterations actually run before asserting.
    for (let i = 0; i < 3; i++) {
      await vi.advanceTimersByTimeAsync(150)
    }
    await donePromise

    expect(updates.map((u) => u.message)).toEqual(['Loading A', 'Loading B', 'Ready'])
    expect(fetchMock).toHaveBeenCalledTimes(3)
  })

  it('keeps retrying without calling onUpdate when fetch throws', async () => {
    vi.useFakeTimers()
    const fetchMock = vi
      .fn()
      .mockRejectedValueOnce(new Error('not listening yet'))
      .mockResolvedValueOnce(jsonResponse({ message: 'Ready', completed: 1, total: 1, done: true }))
    vi.stubGlobal('fetch', fetchMock)

    const updates: StartupStatus[] = []
    const donePromise = waitForStartup((status) => updates.push(status))

    for (let i = 0; i < 2; i++) {
      await vi.advanceTimersByTimeAsync(150)
    }
    await donePromise

    expect(updates).toEqual([{ message: 'Ready', completed: 1, total: 1, done: true }])
  })

  it('retries without calling onUpdate when the response is not ok', async () => {
    vi.useFakeTimers()
    const fetchMock = vi
      .fn()
      .mockResolvedValueOnce(jsonResponse({}, false))
      .mockResolvedValueOnce(jsonResponse({ message: 'Ready', completed: 1, total: 1, done: true }))
    vi.stubGlobal('fetch', fetchMock)

    const updates: StartupStatus[] = []
    const donePromise = waitForStartup((status) => updates.push(status))

    for (let i = 0; i < 2; i++) {
      await vi.advanceTimersByTimeAsync(150)
    }
    await donePromise

    expect(updates).toEqual([{ message: 'Ready', completed: 1, total: 1, done: true }])
  })
})

describe('requestLaunch', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it('POSTs to /launch', async () => {
    const fetchMock = vi.fn().mockResolvedValue(jsonResponse({}))
    vi.stubGlobal('fetch', fetchMock)

    await requestLaunch()

    expect(fetchMock).toHaveBeenCalledWith('/launch', { method: 'POST' })
  })
})
