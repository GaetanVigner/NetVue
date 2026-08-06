import { describe, it, expect, vi } from 'vitest'
import type { Component } from 'vue'
import type { Router } from 'vue-router'
import { createPluginHost } from './host.js'
import { getExtensions, resolveComponent } from './registry.js'
import { getMenu } from './menu.js'
import { getCards } from './cards.js'
import { runEvent } from './events.js'

function fakeRouter(): Router {
  return { addRoute: vi.fn() } as unknown as Router
}

const StubComponent = {} as Component

describe('createPluginHost', () => {
  it('exposes vue/vue-router on window for plugin shims to read', () => {
    createPluginHost(fakeRouter())
    expect(window.Vue).toBeDefined()
    expect(window.Vue.createApp).toBeTypeOf('function')
    expect(window.VueRouter).toBeDefined()
    expect(window.VueRouter.createRouter).toBeTypeOf('function')
  })

  it('applies extraGlobals onto window', () => {
    createPluginHost(fakeRouter(), { MyLib: { version: 1 } })
    expect((window as unknown as { MyLib: { version: number } }).MyLib).toEqual({ version: 1 })
  })

  it('addRoute delegates to the given router', () => {
    const router = fakeRouter()
    const host = createPluginHost(router)

    const route = { path: '/x', name: 'x', component: StubComponent }
    host.addRoute(route)

    expect(router.addRoute).toHaveBeenCalledWith(route)
  })

  it('registerExtension is wired to the shared registry', () => {
    const host = createPluginHost(fakeRouter())
    host.registerExtension('host-test-point', StubComponent)
    expect(getExtensions('host-test-point')).toContain(StubComponent)
  })

  it('overrideComponent is wired to the shared registry', () => {
    const host = createPluginHost(fakeRouter())
    const fallback = {} as Component
    host.overrideComponent('HostTestSlot', StubComponent)
    expect(resolveComponent('HostTestSlot', fallback)).toBe(StubComponent)
  })

  it('getExtensions reads from the shared registry', () => {
    const host = createPluginHost(fakeRouter())
    host.registerExtension('host-test-point-2', StubComponent)
    expect(host.getExtensions('host-test-point-2')).toContain(StubComponent)
  })

  it('registerMenuEntry is wired to the shared menu', () => {
    const host = createPluginHost(fakeRouter())
    host.registerMenuEntry({
      id: 'host-test-menu-item',
      category: 'host-test-category',
      label: 'Test',
      action: { type: 'command', run: () => {} },
    })
    expect(getMenu().get('host-test-category')?.map((e) => e.id)).toContain('host-test-menu-item')
  })

  it('registerCard/getCards are wired to the shared card lists', () => {
    const host = createPluginHost(fakeRouter())
    host.registerCard({ id: 'host-test-card', listName: 'host-test-list', component: StubComponent })
    expect(host.getCards('host-test-list').map((c) => c.id)).toContain('host-test-card')
    expect(getCards('host-test-list').map((c) => c.id)).toContain('host-test-card')
  })

  it('registerEventHook/runEvent are wired to the shared event hooks', () => {
    const host = createPluginHost(fakeRouter())
    host.registerEventHook<undefined, string>('host-test-event', () => 'from-plugin')

    expect(host.runEvent('host-test-event', undefined, () => 'default')).toBe('from-plugin')
    expect(runEvent('host-test-event', undefined, () => 'default')).toBe('from-plugin')
  })

  it('openModal/closeModal are exposed on the host', () => {
    const host = createPluginHost(fakeRouter())
    expect(host.openModal).toBeTypeOf('function')
    expect(host.closeModal).toBeTypeOf('function')
  })
})
