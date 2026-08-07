import { describe, it, expect, beforeEach, vi } from 'vitest'
import type { MenuEntry } from '@GaetanVigner/plugin-sdk'

async function freshMenu() {
  vi.resetModules()
  return await import('./menu.js')
}

function entry(overrides: Partial<MenuEntry> & Pick<MenuEntry, 'id' | 'category'>): MenuEntry {
  return { label: overrides.id, action: { type: 'command', run: () => {} }, ...overrides }
}

describe('menu', () => {
  beforeEach(() => {
    vi.resetModules()
  })

  it('getMenu is empty when nothing is registered', async () => {
    const { getMenu } = await freshMenu()
    expect(getMenu().size).toBe(0)
  })

  it('registers a new id into its category', async () => {
    const { registerMenuEntry, getMenu } = await freshMenu()
    registerMenuEntry(entry({ id: 'a', category: 'file' }))
    expect(getMenu().get('file')?.map((e) => e.id)).toEqual(['a'])
  })

  it('creates a category on first registration, no predeclaration needed', async () => {
    const { registerMenuEntry, getMenu } = await freshMenu()
    registerMenuEntry(entry({ id: 'a', category: 'brand-new' }))
    expect(getMenu().has('brand-new')).toBe(true)
  })

  it('sorts entries within a category by priority, highest first', async () => {
    const { registerMenuEntry, getMenu } = await freshMenu()
    registerMenuEntry(entry({ id: 'low', category: 'file', priority: 1 }))
    registerMenuEntry(entry({ id: 'high', category: 'file', priority: 10 }))
    registerMenuEntry(entry({ id: 'mid', category: 'file', priority: 5 }))
    expect(getMenu().get('file')?.map((e) => e.id)).toEqual(['high', 'mid', 'low'])
  })

  it('treats a missing priority as 0', async () => {
    const { registerMenuEntry, getMenu } = await freshMenu()
    registerMenuEntry(entry({ id: 'default', category: 'file' }))
    registerMenuEntry(entry({ id: 'negative', category: 'file', priority: -1 }))
    expect(getMenu().get('file')?.map((e) => e.id)).toEqual(['default', 'negative'])
  })

  it('a lower-priority registration for an existing id is dropped', async () => {
    const { registerMenuEntry, getMenu } = await freshMenu()
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {})

    registerMenuEntry(entry({ id: 'a', category: 'file', priority: 5, label: 'first' }))
    registerMenuEntry(entry({ id: 'a', category: 'file', priority: 1, label: 'second' }))

    expect(getMenu().get('file')?.[0].label).toBe('first')
    expect(warn).toHaveBeenCalledTimes(1)
    warn.mockRestore()
  })

  it('an equal-priority registration for an existing id replaces it and warns', async () => {
    const { registerMenuEntry, getMenu } = await freshMenu()
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {})

    registerMenuEntry(entry({ id: 'a', category: 'file', priority: 5, label: 'first' }))
    registerMenuEntry(entry({ id: 'a', category: 'file', priority: 5, label: 'second' }))

    expect(getMenu().get('file')?.[0].label).toBe('second')
    expect(warn).toHaveBeenCalledTimes(1)
    warn.mockRestore()
  })

  it('a higher-priority registration for an existing id replaces it silently', async () => {
    const { registerMenuEntry, getMenu } = await freshMenu()
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {})

    registerMenuEntry(entry({ id: 'a', category: 'file', priority: 1, label: 'first' }))
    registerMenuEntry(entry({ id: 'a', category: 'file', priority: 5, label: 'second' }))

    expect(getMenu().get('file')?.[0].label).toBe('second')
    expect(warn).not.toHaveBeenCalled()
    warn.mockRestore()
  })

  it('an id is unique across the whole menu, not just its own category', async () => {
    const { registerMenuEntry, getMenu } = await freshMenu()
    vi.spyOn(console, 'warn').mockImplementation(() => {})

    registerMenuEntry(entry({ id: 'shared', category: 'file', priority: 1 }))
    registerMenuEntry(entry({ id: 'shared', category: 'edit', priority: 5 }))

    // Moved out of "file" entirely — replacing across categories, not stacking.
    expect(getMenu().get('file')).toEqual([])
    expect(getMenu().get('edit')?.map((e) => e.id)).toEqual(['shared'])
  })
})
