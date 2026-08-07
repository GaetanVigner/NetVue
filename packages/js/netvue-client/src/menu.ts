import type { MenuEntry } from '@GaetanVigner/plugin-sdk'

// category -> (id -> entry). The Map IS the "dictionary of category to
// entries" — created on the fly, first registration into a new category
// name creates it, nothing to predeclare.
const menu = new Map<string, Map<string, MenuEntry>>()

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
}

function findById(id: string): { category: string; entry: MenuEntry } | undefined {
  for (const [category, entries] of menu) {
    const entry = entries.get(id)
    if (entry) return { category, entry }
  }
  return undefined
}

/** Snapshot of the menu, each category's entries sorted by priority (highest first). Call after plugin loading finishes — registration isn't reactive. */
export function getMenu(): ReadonlyMap<string, MenuEntry[]> {
  const sorted = new Map<string, MenuEntry[]>()
  for (const [category, entries] of menu) {
    sorted.set(category, [...entries.values()].sort((a, b) => (b.priority ?? 0) - (a.priority ?? 0)))
  }
  return sorted
}
