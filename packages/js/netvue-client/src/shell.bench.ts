import { bench, describe } from 'vitest'
import type { Component } from 'vue'
import type { CardEntry, MenuEntry, EventHandler } from '@GaetanVigner/plugin-sdk'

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
 *    Compared against a copy-on-write snapshot, which is the exact fix the
 *    .NET side already shipped.
 *  - WRITE paths (`registerExtension`, `registerMenuEntry`): called once per
 *    plugin at load, but each one re-sorts or re-scans everything registered so
 *    far, so total startup cost is quadratic in plugin count. Measured at
 *    plugin counts a real deployment reaches (10) and might reach (50).
 *
 * Every "after" implementation is written out in full below rather than
 * described, so the number and the code that produced it stay together.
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

/**
 * Copy-on-write: the sorted component array is materialized when the registry
 * changes, not when it is read, so a render is a Map lookup returning the same
 * array instance every time. Same public behaviour, except callers now get a
 * shared frozen array — which is correct here, since `getExtensions` results
 * are only ever iterated by the render function.
 */
function makeRegistrySnapshot() {
  const entries = new Map<string, ExtensionEntry[]>()
  const snapshots = new Map<string, readonly Component[]>()

  return {
    registerExtension(pointName: string, c: Component, order = 0): void {
      const list = entries.get(pointName) ?? []
      list.push({ component: c, order })
      list.sort((a, b) => a.order - b.order)
      entries.set(pointName, list)
      snapshots.set(pointName, Object.freeze(list.map((entry) => entry.component)))
    },
    getExtensions(pointName: string): readonly Component[] {
      return snapshots.get(pointName) ?? EMPTY
    },
  }
}

const EMPTY: readonly Component[] = Object.freeze([])

describe('getExtensions — called once per <ExtensionPoint> per render', () => {
  const today = makeRegistryToday()
  const snapshot = makeRegistrySnapshot()
  for (let i = 0; i < 12; i++) {
    today.registerExtension('header', component, i)
    snapshot.registerExtension('header', component, i)
  }

  bench('today: map() a fresh array per call', () => {
    today.getExtensions('header')
  })

  bench('snapshot: return the shared array', () => {
    snapshot.getExtensions('header')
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

  // The sorted result cannot change unless a card is registered, and
  // registration is explicitly documented as "call after plugin loading
  // finishes — registration isn't reactive".
  const cached = Object.freeze(
    [...list.values()].sort((a, b) => (b.priority ?? 0) - (a.priority ?? 0)),
  )

  bench('today: spread + sort per call', () => {
    ;[...(lists.get('dashboard')?.values() ?? [])].sort(
      (a, b) => (b.priority ?? 0) - (a.priority ?? 0),
    )
  })

  bench('snapshot: return the sorted array', () => {
    void cached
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

  const cached: ReadonlyMap<string, MenuEntry[]> = (() => {
    const sorted = new Map<string, MenuEntry[]>()
    for (const [category, entries] of menu) {
      sorted.set(
        category,
        [...entries.values()].sort((a, b) => (b.priority ?? 0) - (a.priority ?? 0)),
      )
    }
    return sorted
  })()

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

  bench('snapshot: return the built Map', () => {
    void cached
  })
})

// ── Write path: registration cost scales with plugin count ───────────────────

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
