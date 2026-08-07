import type { CardEntry } from '@GaetanVigner/plugin-sdk'

// listName -> (id -> entry). Unlike menu entries, a card's id only has to be
// unique within its own list — two different lists can reuse the same id
// without conflicting.
const cardLists = new Map<string, Map<string, CardEntry>>()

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
}

/** Snapshot of one card list, sorted by priority (highest first). Call after plugin loading finishes — registration isn't reactive. */
export function getCards(listName: string): CardEntry[] {
  return [...(cardLists.get(listName)?.values() ?? [])].sort((a, b) => (b.priority ?? 0) - (a.priority ?? 0))
}
