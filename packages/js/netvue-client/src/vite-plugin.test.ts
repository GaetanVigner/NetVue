import { describe, it, expect, vi } from 'vitest'
import { netVue } from './vite-plugin.js'
import { VUE_SHIM, VUE_ROUTER_SHIM } from './shims.js'

describe('netVue vite plugin', () => {
  it('injects the default vue/vue-router import map into <head>', () => {
    const plugin = netVue()
    const html = '<html><head><title>x</title></head><body></body></html>'

    const result = (plugin.transformIndexHtml as (html: string) => string)(html)
    const scriptMatch = result.match(/<script type="importmap">(.*?)<\/script>/s)

    expect(scriptMatch).not.toBeNull()
    const importMap = JSON.parse(scriptMatch![1])
    expect(importMap).toEqual({
      imports: {
        vue: '/shims/vue.js',
        'vue-router': '/shims/vue-router.js',
      },
    })
  })

  it('merges extraImports into the same import map', () => {
    const plugin = netVue({ extraImports: { 'primevue/button': '/shims/primevue-button.js' } })
    const html = '<html><head></head><body></body></html>'

    const result = (plugin.transformIndexHtml as (html: string) => string)(html)
    const scriptMatch = result.match(/<script type="importmap">(.*?)<\/script>/s)
    const importMap = JSON.parse(scriptMatch![1])

    expect(importMap.imports).toEqual({
      vue: '/shims/vue.js',
      'vue-router': '/shims/vue-router.js',
      'primevue/button': '/shims/primevue-button.js',
    })
  })

  it('only emits a single import map script tag', () => {
    const plugin = netVue({ extraImports: { a: '/a.js' } })
    const html = '<html><head></head><body></body></html>'

    const result = (plugin.transformIndexHtml as (html: string) => string)(html)
    const matches = result.match(/<script type="importmap">/g)

    expect(matches).toHaveLength(1)
  })

  it('serves the vue shim in dev via configureServer middleware', () => {
    const plugin = netVue()
    const use = vi.fn()
    ;(plugin.configureServer as (server: { middlewares: { use: typeof use } }) => void)({
      middlewares: { use },
    })
    const middleware = use.mock.calls[0][0] as (req: unknown, res: unknown, next: () => void) => void

    const res = { setHeader: vi.fn(), end: vi.fn() }
    const next = vi.fn()
    middleware({ url: '/shims/vue.js' }, res, next)

    expect(res.setHeader).toHaveBeenCalledWith('Content-Type', 'application/javascript')
    expect(res.end).toHaveBeenCalledWith(VUE_SHIM)
    expect(next).not.toHaveBeenCalled()
  })

  it('serves the vue-router shim in dev via configureServer middleware', () => {
    const plugin = netVue()
    const use = vi.fn()
    ;(plugin.configureServer as (server: { middlewares: { use: typeof use } }) => void)({
      middlewares: { use },
    })
    const middleware = use.mock.calls[0][0] as (req: unknown, res: unknown, next: () => void) => void

    const res = { setHeader: vi.fn(), end: vi.fn() }
    middleware({ url: '/shims/vue-router.js' }, res, vi.fn())

    expect(res.end).toHaveBeenCalledWith(VUE_ROUTER_SHIM)
  })

  it('calls next() for unrelated dev-server requests', () => {
    const plugin = netVue()
    const use = vi.fn()
    ;(plugin.configureServer as (server: { middlewares: { use: typeof use } }) => void)({
      middlewares: { use },
    })
    const middleware = use.mock.calls[0][0] as (req: unknown, res: unknown, next: () => void) => void

    const res = { setHeader: vi.fn(), end: vi.fn() }
    const next = vi.fn()
    middleware({ url: '/index.html' }, res, next)

    expect(next).toHaveBeenCalled()
    expect(res.end).not.toHaveBeenCalled()
  })

  it('emits both shim files as build output', () => {
    const plugin = netVue()
    const emitFile = vi.fn()

    ;(plugin.generateBundle as (this: { emitFile: typeof emitFile }) => void).call({ emitFile })

    expect(emitFile).toHaveBeenCalledWith({ type: 'asset', fileName: 'shims/vue.js', source: VUE_SHIM })
    expect(emitFile).toHaveBeenCalledWith({
      type: 'asset',
      fileName: 'shims/vue-router.js',
      source: VUE_ROUTER_SHIM,
    })
  })
})
