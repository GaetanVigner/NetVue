import { describe, it, expect, vi, afterEach } from 'vitest'
import type { Router } from 'vue-router'
import { loadPlugins } from './loader.js'

function fakeRouter(): Router {
  return { addRoute: vi.fn() } as unknown as Router
}

function jsonResponse(body: unknown, ok = true): Response {
  return { ok, json: () => Promise.resolve(body) } as Response
}

describe('loadPlugins', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    document.querySelectorAll('link').forEach((link) => link.remove())
  })

  it('returns silently when the manifest fetch throws', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new Error('network down')))
    await expect(loadPlugins(fakeRouter())).resolves.toBeUndefined()
  })

  it('returns silently when the manifest response is not ok', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(jsonResponse({}, false)))
    await expect(loadPlugins(fakeRouter())).resolves.toBeUndefined()
  })

  it('does nothing further for an empty plugin list', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(jsonResponse({ plugins: [] })))
    await expect(loadPlugins(fakeRouter())).resolves.toBeUndefined()
  })

  it('a plugin that calls host.addRoute reaches the real router', async () => {
    const pluginCode = `export default function(host) { host.addRoute({ path: '/added', name: 'added' }); }`
    const entryScript = `data:text/javascript;base64,${Buffer.from(pluginCode).toString('base64')}`

    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        jsonResponse({ plugins: [{ name: 'Fake', entryScript, routes: [], styleSheet: null }] }),
      ),
    )

    const router = fakeRouter()
    await loadPlugins(router)

    expect(router.addRoute).toHaveBeenCalledWith({ path: '/added', name: 'added' })
  })

  it('injects a <link> for a plugin stylesheet before importing it', async () => {
    const pluginCode = `export default function() {}`
    const entryScript = `data:text/javascript;base64,${Buffer.from(pluginCode).toString('base64')}`

    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        jsonResponse({
          plugins: [{ name: 'Fake', entryScript, routes: [], styleSheet: '/plugins/Fake/style.css' }],
        }),
      ),
    )

    await loadPlugins(fakeRouter())

    const link = document.querySelector('link[href="/plugins/Fake/style.css"]')
    expect(link).not.toBeNull();
    expect(link?.getAttribute('rel')).toBe('stylesheet')
  })

  it('does not inject a duplicate <link> for the same stylesheet twice', async () => {
    const pluginCode = `export default function() {}`
    const entryScript = `data:text/javascript;base64,${Buffer.from(pluginCode).toString('base64')}`

    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        jsonResponse({
          plugins: [
            { name: 'A', entryScript, routes: [], styleSheet: '/shared.css' },
            { name: 'B', entryScript, routes: [], styleSheet: '/shared.css' },
          ],
        }),
      ),
    )

    await loadPlugins(fakeRouter())

    expect(document.querySelectorAll('link[href="/shared.css"]').length).toBe(1)
  })

  it('a plugin whose entry script fails to import does not stop the others from loading', async () => {
    const goodCode = `export default function(host) { host.addRoute({ path: '/good', name: 'good' }); }`
    const goodEntry = `data:text/javascript;base64,${Buffer.from(goodCode).toString('base64')}`

    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        jsonResponse({
          plugins: [
            { name: 'Broken', entryScript: 'data:text/javascript,not(valid(js', routes: [], styleSheet: null },
            { name: 'Good', entryScript: goodEntry, routes: [], styleSheet: null },
          ],
        }),
      ),
    )

    const router = fakeRouter()
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => {})

    await loadPlugins(router)

    expect(router.addRoute).toHaveBeenCalledWith({ path: '/good', name: 'good' })
    expect(consoleError).toHaveBeenCalled()
    consoleError.mockRestore()
  })
})

describe('loadPlugins — parallel fetch, ordered registration', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    document.querySelectorAll('link').forEach((link) => link.remove())
  })

  function dataModule(code: string): string {
    return `data:text/javascript;base64,${Buffer.from(code).toString('base64')}`
  }

  // The bundles are now fetched concurrently, so nothing about network timing
  // orders them any more. Registration must still run in manifest order:
  // menu and card priorities resolve last-writer-wins at equal priority, and
  // routes are added in the order plugins ask for them, so a shell whose layout
  // depended on which bundle happened to arrive first would be a real
  // regression — and an intermittent one.
  it('registers in manifest order regardless of which bundle resolves first', async () => {
    const order: string[] = []
    vi.stubGlobal('__netvueOrder', order)

    const plugin = (name: string) =>
      dataModule(`export default function() { globalThis.__netvueOrder.push('${name}'); }`)

    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        jsonResponse({
          plugins: [
            { name: 'first', entryScript: plugin('first'), routes: [] },
            { name: 'second', entryScript: plugin('second'), routes: [] },
            { name: 'third', entryScript: plugin('third'), routes: [] },
          ],
        }),
      ),
    )

    await loadPlugins(fakeRouter())

    expect(order).toEqual(['first', 'second', 'third'])
  })

  // The sequential loop contained a failure in its try/catch. Promise.allSettled
  // is what preserves that now — Promise.all would abandon every other plugin
  // the moment one bundle 404s.
  it('one plugin failing to load does not stop the others', async () => {
    const loaded: string[] = []
    vi.stubGlobal('__netvueLoaded', loaded)

    const good = (name: string) =>
      dataModule(`export default function() { globalThis.__netvueLoaded.push('${name}'); }`)

    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        jsonResponse({
          plugins: [
            { name: 'ok-before', entryScript: good('ok-before'), routes: [] },
            { name: 'broken', entryScript: 'https://invalid.invalid/missing.js', routes: [] },
            { name: 'ok-after', entryScript: good('ok-after'), routes: [] },
          ],
        }),
      ),
    )

    await loadPlugins(fakeRouter())

    expect(loaded).toEqual(['ok-before', 'ok-after'])
  })

  // A bundle that downloads fine but throws while registering is a different
  // failure from one that never arrived, and both must be contained.
  it('a plugin that throws while registering does not stop the others', async () => {
    const loaded: string[] = []
    vi.stubGlobal('__netvueLoaded', loaded)

    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        jsonResponse({
          plugins: [
            {
              name: 'throws',
              entryScript: dataModule(`export default function() { throw new Error('boom'); }`),
              routes: [],
            },
            {
              name: 'survivor',
              entryScript: dataModule(
                `export default function() { globalThis.__netvueLoaded.push('survivor'); }`,
              ),
              routes: [],
            },
          ],
        }),
      ),
    )

    await loadPlugins(fakeRouter())

    expect(loaded).toEqual(['survivor'])
  })
})
