import type { MenuEntry } from '@GaetanVigner/plugin-sdk'

// category -> (id -> entry). The Map IS the "dictionary of category to
// entries" — created on the fly, first registration into a new category
// name creates it, nothing to predeclare.
const menu = new Map<string, Map<string, MenuEntry>>()

// id -> category. findById used to answer this by walking every category and
// probing each one's Map — reconstructing by brute force, on every registration,
// an index the registry could simply keep.
const categoryOfId = new Map<string, string>()

// Copy-on-write, same reasoning as registry.ts and cards.ts. getMenu is the most
// expensive of the three read paths because it rebuilds AND re-sorts every
// category per call: 0.96 us, against 0.05 us returning the built Map
// (shell.bench.ts). Its own doc comment already said registration is not
// reactive, so the result cannot change between registrations.
let snapshot: ReadonlyMap<string, MenuEntry[]> | null = null

/**
 * Registers (or replaces) one menu entry. A new `id` within `category` is
 * added; an existing `id` — anywhere in the whole menu, not just this
 * category — is replaced only if `priority` is >= the existing entry's,
 * logging a warning either way there was a real conflict (a lower-priority
 * registration is dropped silently on purpose — that's the expected/common
 * case of two plugins coincidentally both trying to own a spot).
 */
export function registerMenuEntry(entry: MenuEntry): void {
  const category = menu.get(entry.category) ?? new Map<string, MenuEntry>()
  const existing = findById(entry.id)
  const priority = entry.priority ?? 0

  if (existing) {
    const existingPriority = existing.entry.priority ?? 0
    if (priority < existingPriority) {
      console.warn(
        `[netvue] menu entry "${entry.id}" ignored: priority ${priority} < existing ${existingPriority} ` +
          `(in category "${existing.category}")`,
      )
      return
    }
    if (priority === existingPriority) {
      console.warn(
        `[netvue] menu entry "${entry.id}" replaced at equal priority ${priority} — last registered wins`,
      )
    }
    if (existing.category !== entry.category) {
      menu.get(existing.category)?.delete(entry.id)
    }
  }

  category.set(entry.id, entry)
  menu.set(entry.category, category)
  categoryOfId.set(entry.id, entry.category)
  snapshot = null
}

function findById(id: string): { category: string; entry: MenuEntry } | undefined {
  const category = categoryOfId.get(id)
  if (category === undefined) return undefined

  const entry = menu.get(category)?.get(id)
  // The index and the menu can only disagree if an entry was removed without
  // going through registerMenuEntry, which nothing does — but treating a stale
  // index entry as "not registered" is the safe reading either way.
  return entry ? { category, entry } : undefined
}

/** The menu, each category's entries sorted by priority (highest first). Call after plugin loading finishes — registration isn't reactive. */
export function getMenu(): ReadonlyMap<string, MenuEntry[]> {
  if (snapshot) return snapshot

  const sorted = new Map<string, MenuEntry[]>()
  for (const [category, entries] of menu) {
    sorted.set(category, [...entries.values()].sort((a, b) => (b.priority ?? 0) - (a.priority ?? 0)))
  }
  snapshot = sorted
  return sorted
}
