import { bench, describe } from 'vitest'
import type { Component } from 'vue'
import type { CardEntry, MenuEntry, EventHandler } from '@GaetanVigner/plugin-sdk'
import { registerExtension as realRegisterExtension, getExtensions as realGetExtensions } from './registry.js'
import { registerCard as realRegisterCard, getCards as realGetCards } from './cards.js'
import { registerMenuEntry as realRegisterMenuEntry, getMenu as realGetMenu } from './menu.js'

/**
 * The shell-side counterpart to NetVue.Benchmarks.
 *
 * NetVue's .NET side already learned this lesson once: `ProviderRegistry.All`
 * used to call `.Values.FirstOrDefault()` and allocate an O(n) snapshot on
 * every read, and it was replaced by a copy-on-write frozen snapshot because a
 * plugin's endpoint handler calls it on every request. `getExtensions`,
 * `getCards` and `getMenu` in this package are the same shape — they rebuild
 * and re-sort a fresh array on every call — except they are called from Vue
 * render functions, so "every request" becomes "every render".
 *
 * Two families of measurement here:
 *
 *  - READ paths (`getExtensions`, `getCards`, `getMenu`): called per render.
 *    The "shipped" rows call the REAL exported functions, so these are
 *    regression guards -- remove the cache and the numbers collapse onto the
 *    "today" rows.
 *  - WRITE paths (`registerExtension`, `registerMenuEntry`): called once per
 *    plugin at load, but the old shapes re-sorted or re-scanned everything
 *    registered so far, so startup cost was quadratic in plugin count. These
 *    rows keep local models, because the registries are module-level singletons
 *    with no reset and a write benchmark against them would grow one registry to
 *    millions of entries across iterations.
 *
 *   npx vitest bench --run
 */

// A component is only ever stored and handed to Vue here, never invoked, so an
// empty object is a faithful stand-in and keeps the numbers about the registry.
const component = {} as Component

// ── Read path: extension points ──────────────────────────────────────────────

interface ExtensionEntry {
  component: Component
  order: number
}

/** Today's implementation, copied verbatim from registry.ts. */
function makeRegistryToday() {
  const extensionPoints = new Map<string, ExtensionEntry[]>()

  return {
    registerExtension(pointName: string, c: Component, order = 0): void {
      const entries = extensionPoints.get(pointName) ?? []
      entries.push({ component: c, order })
      // Re-sorts the whole array on every registration.
      entries.sort((a, b) => a.order - b.order)
      extensionPoints.set(pointName, entries)
    },
    getExtensions(pointName: string): Component[] {
      // Allocates a new array on every call, including every render.
      return (extensionPoints.get(pointName) ?? []).map((entry) => entry.component)
    },
  }
}



// The "after" rows below call the REAL exported functions, not a local copy of
// them. That turns this file from a demonstration into a regression guard: if
// the copy-on-write cache is ever removed from registry.ts, cards.ts or menu.ts,
// these numbers collapse back onto the "today" rows and say so.
//
// Only the READ paths can be measured against the real implementations. The
// registries are module-level singletons with no reset, so a write benchmark
// against them would accumulate state across iterations and measure a registry
// growing to millions of entries. Those rows keep their local models, and say so.
describe('getExtensions — called once per <ExtensionPoint> per render', () => {
  const today = makeRegistryToday()
  for (let i = 0; i < 12; i++) {
    today.registerExtension('header', component, i)
    realRegisterExtension('bench-header', component, i)
  }
  realGetExtensions('bench-header') // warm the snapshot, as a real first render would

  bench('today: map() a fresh array per call', () => {
    today.getExtensions('header')
  })

  bench('shipped: registry.ts copy-on-write', () => {
    realGetExtensions('bench-header')
  })
})

// ── Read path: cards ─────────────────────────────────────────────────────────

function card(id: string, priority: number): CardEntry {
  return { id, listName: 'dashboard', component, priority } as CardEntry
}

describe('getCards — spread + sort on every call', () => {
  const lists = new Map<string, Map<string, CardEntry>>()
  const list = new Map<string, CardEntry>()
  for (let i = 0; i < 12; i++) {
    list.set(`card-${i}`, card(`card-${i}`, i))
  }
  lists.set('dashboard', list)

  for (let i = 0; i < 12; i++) {
    realRegisterCard({ id: `bench-${i}`, listName: 'bench-dashboard', component, priority: i } as CardEntry)
  }
  realGetCards('bench-dashboard') // warm the snapshot

  bench('today: spread + sort per call', () => {
    ;[...(lists.get('dashboard')?.values() ?? [])].sort(
      (a, b) => (b.priority ?? 0) - (a.priority ?? 0),
    )
  })

  bench('shipped: cards.ts copy-on-write', () => {
    realGetCards('bench-dashboard')
  })
})

// ── Read path: menu ──────────────────────────────────────────────────────────

function menuEntry(id: string, category: string, priority: number): MenuEntry {
  return { id, category, label: id, to: `/${id}`, priority } as MenuEntry
}

describe('getMenu — rebuilds and re-sorts every category per call', () => {
  const menu = new Map<string, Map<string, MenuEntry>>()
  for (const category of ['main', 'tools', 'admin']) {
    const entries = new Map<string, MenuEntry>()
    for (let i = 0; i < 8; i++) {
      entries.set(`${category}-${i}`, menuEntry(`${category}-${i}`, category, i))
    }
    menu.set(category, entries)
  }

  for (const category of ['bench-main', 'bench-tools', 'bench-admin']) {
    for (let i = 0; i < 8; i++) {
      realRegisterMenuEntry(menuEntry(`${category}-${i}`, category, i))
    }
  }
  realGetMenu() // warm the snapshot

  bench('today: rebuild the whole Map per call', () => {
    const sorted = new Map<string, MenuEntry[]>()
    for (const [category, entries] of menu) {
      sorted.set(
        category,
        [...entries.values()].sort((a, b) => (b.priority ?? 0) - (a.priority ?? 0)),
      )
    }
    void sorted
  })

  bench('shipped: menu.ts copy-on-write', () => {
    realGetMenu()
  })
})

// ── Write path: registration cost scales with plugin count ───────────────────

// Local models, not the shipped functions: the registries are module-level
// singletons with no reset, so benchmarking writes against them would grow one
// registry to millions of entries across iterations and measure that instead.
// registry.ts now does what the "deferred" row does — sorts once on first read.
describe('registerExtension x N — re-sorts everything on each call', () => {
  for (const count of [10, 50]) {
    bench(`today: ${count} registrations (sort per call)`, () => {
      const registry = makeRegistryToday()
      for (let i = 0; i < count; i++) {
        registry.registerExtension('header', component, count - i)
      }
    })

    // Insert unsorted, sort once when first read. Same result, and the sort
    // happens once instead of `count` times.
    bench(`deferred: ${count} registrations (sort once on read)`, () => {
      const entries: ExtensionEntry[] = []
      for (let i = 0; i < count; i++) {
        entries.push({ component, order: count - i })
      }
      entries.sort((a, b) => a.order - b.order)
      void entries
    })
  }
})

// Local models, same reason as above. menu.ts now keeps the id -> category
// index the "indexed" row models.
describe('registerMenuEntry x N — findById scans every category', () => {
  for (const count of [10, 50]) {
    // Today: every registration calls findById, which walks all categories and
    // probes each one's Map. Costs O(categories) per registration, and the
    // whole point of the walk is to find an id that, in the overwhelmingly
    // common case, is not registered anywhere yet.
    bench(`today: ${count} registrations across 4 categories`, () => {
      const menu = new Map<string, Map<string, MenuEntry>>()

      const findById = (id: string) => {
        for (const [category, entries] of menu) {
          const entry = entries.get(id)
          if (entry) return { category, entry }
        }
        return undefined
      }

      for (let i = 0; i < count; i++) {
        const categoryName = `cat-${i % 4}`
        const category = menu.get(categoryName) ?? new Map<string, MenuEntry>()
        findById(`entry-${i}`)
        category.set(`entry-${i}`, menuEntry(`entry-${i}`, categoryName, i))
        menu.set(categoryName, category)
      }
    })

    // A side index of id -> category turns findById into one Map lookup. The
    // index is the thing findById reconstructs by brute force on every call.
    bench(`indexed: ${count} registrations, id -> category index`, () => {
      const menu = new Map<string, Map<string, MenuEntry>>()
      const categoryOf = new Map<string, string>()

      for (let i = 0; i < count; i++) {
        const categoryName = `cat-${i % 4}`
        const category = menu.get(categoryName) ?? new Map<string, MenuEntry>()
        const existingCategory = categoryOf.get(`entry-${i}`)
        void existingCategory
        category.set(`entry-${i}`, menuEntry(`entry-${i}`, categoryName, i))
        categoryOf.set(`entry-${i}`, categoryName)
        menu.set(categoryName, category)
      }
    })
  }
})

// ── Event chain: per interaction, not per render ──────────────────────────────

describe('runEvent — the hook chain a plugin overrides behaviour through', () => {
  for (const depth of [0, 3, 10]) {
    const hooks: { handler: EventHandler; priority: number }[] = []
    for (let i = 0; i < depth; i++) {
      hooks.push({
        handler: ((args: unknown, next: () => unknown) => next()) as EventHandler,
        priority: i,
      })
    }

    bench(`chain depth ${depth}`, () => {
      const dispatch = (index: number): unknown => {
        if (index >= hooks.length) {
          return 42
        }
        return hooks[index].handler(null, () => dispatch(index + 1))
      }
      dispatch(0)
    })
  }
})
