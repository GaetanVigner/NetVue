import { describe, it, expect, beforeEach, vi } from 'vitest'
import type { Component } from 'vue'
import type { CardEntry } from '@gaetanvigner/plugin-sdk'

async function freshCards() {
  vi.resetModules()
  return await import('./cards.js')
}

const StubComponent = {} as Component

function card(overrides: Partial<CardEntry> & Pick<CardEntry, 'id' | 'listName'>): CardEntry {
  return { component: StubComponent, ...overrides }
}

describe('cards', () => {
  beforeEach(() => {
    vi.resetModules()
  })

  it('getCards is empty for an unregistered list', async () => {
    const { getCards } = await freshCards()
    expect(getCards('landing')).toEqual([])
  })

  it('registers a card into its list', async () => {
    const { registerCard, getCards } = await freshCards()
    registerCard(card({ id: 'weather', listName: 'landing' }))
    expect(getCards('landing').map((c) => c.id)).toEqual(['weather'])
  })

  it('sorts cards within a list by priority, highest first', async () => {
    const { registerCard, getCards } = await freshCards()
    registerCard(card({ id: 'low', listName: 'landing', priority: 1 }))
    registerCard(card({ id: 'high', listName: 'landing', priority: 10 }))
    expect(getCards('landing').map((c) => c.id)).toEqual(['high', 'low'])
  })

  it('the same id in two different lists does not conflict', async () => {
    const { registerCard, getCards } = await freshCards()
    vi.spyOn(console, 'warn').mockImplementation(() => {})

    registerCard(card({ id: 'shared', listName: 'landing', priority: 1 }))
    registerCard(card({ id: 'shared', listName: 'settings', priority: 1 }))

    expect(getCards('landing').map((c) => c.id)).toEqual(['shared'])
    expect(getCards('settings').map((c) => c.id)).toEqual(['shared'])
  })

  it('a lower-priority registration for an existing id in the same list is dropped', async () => {
    const { registerCard, getCards } = await freshCards()
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {})

    registerCard(card({ id: 'a', listName: 'landing', priority: 5, data: 'first' }))
    registerCard(card({ id: 'a', listName: 'landing', priority: 1, data: 'second' }))

    expect(getCards('landing')[0].data).toBe('first')
    expect(warn).toHaveBeenCalledTimes(1)
    warn.mockRestore()
  })

  it('a higher-priority registration for an existing id replaces it silently', async () => {
    const { registerCard, getCards } = await freshCards()
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {})

    registerCard(card({ id: 'a', listName: 'landing', priority: 1, data: 'first' }))
    registerCard(card({ id: 'a', listName: 'landing', priority: 5, data: 'second' }))

    expect(getCards('landing')[0].data).toBe('second')
    expect(warn).not.toHaveBeenCalled()
    warn.mockRestore()
  })
})
