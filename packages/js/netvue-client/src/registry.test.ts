import { describe, it, expect, beforeEach, vi } from 'vitest'
import type { Component } from 'vue'

// registerExtension/overrideComponent write to module-level singleton state
// with no reset export — vi.resetModules() + a fresh dynamic import per test
// is what gives each test a clean slate without relying on unique keys.
async function freshRegistry() {
  vi.resetModules()
  return await import('./registry.js')
}

const ComponentA = { name: 'A' } as unknown as Component
const ComponentB = { name: 'B' } as unknown as Component
const ComponentC = { name: 'C' } as unknown as Component

describe('registry', () => {
  beforeEach(() => {
    vi.resetModules()
  })

  it('getExtensions returns nothing for an unregistered point', async () => {
    const { getExtensions } = await freshRegistry()
    expect(getExtensions('nope')).toEqual([])
  })

  it('registerExtension makes a component retrievable via getExtensions', async () => {
    const { registerExtension, getExtensions } = await freshRegistry()
    registerExtension('point', ComponentA)
    expect(getExtensions('point')).toEqual([ComponentA])
  })

  it('sorts registered extensions by order, ascending', async () => {
    const { registerExtension, getExtensions } = await freshRegistry()
    registerExtension('point', ComponentA, 10)
    registerExtension('point', ComponentB, -5)
    registerExtension('point', ComponentC, 0)
    expect(getExtensions('point')).toEqual([ComponentB, ComponentC, ComponentA])
  })

  it('defaults order to 0 when not specified', async () => {
    const { registerExtension, getExtensions } = await freshRegistry()
    registerExtension('point', ComponentA, -1)
    registerExtension('point', ComponentB)
    registerExtension('point', ComponentC, 1)
    expect(getExtensions('point')).toEqual([ComponentA, ComponentB, ComponentC])
  })

  it('keeps different extension points independent', async () => {
    const { registerExtension, getExtensions } = await freshRegistry()
    registerExtension('one', ComponentA)
    registerExtension('two', ComponentB)
    expect(getExtensions('one')).toEqual([ComponentA])
    expect(getExtensions('two')).toEqual([ComponentB])
  })

  it('resolveComponent falls back when nothing was overridden', async () => {
    const { resolveComponent } = await freshRegistry()
    expect(resolveComponent('HeaderBar', ComponentA)).toBe(ComponentA)
  })

  it('overrideComponent replaces what resolveComponent returns', async () => {
    const { overrideComponent, resolveComponent } = await freshRegistry()
    overrideComponent('HeaderBar', ComponentB)
    expect(resolveComponent('HeaderBar', ComponentA)).toBe(ComponentB)
  })

  it('overrideComponent only affects the named component', async () => {
    const { overrideComponent, resolveComponent } = await freshRegistry()
    overrideComponent('HeaderBar', ComponentB)
    expect(resolveComponent('Footer', ComponentA)).toBe(ComponentA)
  })
})
