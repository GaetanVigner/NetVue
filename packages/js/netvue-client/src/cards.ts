import type { CardEntry } from '@gaetanvigner/plugin-sdk'

// listName -> (id -> entry). Unlike menu entries, a card's id only has to be
// unique within its own list — two different lists can reuse the same id
// without conflicting.
const cardLists = new Map<string, Map<string, CardEntry>>()

// Copy-on-write, same reasoning as registry.ts: registration happens once per
// plugin at load, getCards runs inside a render function. Invalidated on write,
// rebuilt on the next read. Measured in shell.bench.ts: 2.9 M ops/s -> 18.5 M.
const snapshots = new Map<string, readonly CardEntry[]>()

const EMPTY: readonly CardEntry[] = Object.freeze([])

/**
 * Registers (or replaces) one card. A new `id` within `listName` is added;
 * an existing `id` is replaced only if `priority` is >= the existing card's
 * — same convention as registerMenuEntry, see its doc comment for the
 * priority-tie/warning behavior.
 */
export function registerCard(entry: CardEntry): void {
  const list = cardLists.get(entry.listName) ?? new Map<string, CardEntry>()
  const existing = list.get(entry.id)
  const priority = entry.priority ?? 0

  if (existing) {
    const existingPriority = existing.priority ?? 0
    if (priority < existingPriority) {
      console.warn(
        `[netvue] card "${entry.id}" in "${entry.listName}" ignored: priority ${priority} < existing ${existingPriority}`,
      )
      return
    }
    if (priority === existingPriority) {
      console.warn(
        `[netvue] card "${entry.id}" in "${entry.listName}" replaced at equal priority ${priority} — last registered wins`,
      )
    }
  }

  list.set(entry.id, entry)
  cardLists.set(entry.listName, list)
  snapshots.delete(entry.listName)
}

/**
 * One card list, sorted by priority (highest first). Call after plugin loading
 * finishes — registration isn't reactive.
 *
 * Returns a shared frozen array rather than a fresh one; callers only iterate it
 * to render.
 */
export function getCards(listName: string): readonly CardEntry[] {
  const cached = snapshots.get(listName)
  if (cached) return cached

  const list = cardLists.get(listName)
  if (!list || list.size === 0) return EMPTY

  const built = Object.freeze(
    [...list.values()].sort((a, b) => (b.priority ?? 0) - (a.priority ?? 0)),
  )
  snapshots.set(listName, built)
  return built
}
