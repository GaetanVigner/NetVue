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
