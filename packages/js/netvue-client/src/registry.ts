import type { Component } from 'vue'

interface ExtensionEntry {
  component: Component
  order: number
}

const extensionPoints = new Map<string, ExtensionEntry[]>()
const componentOverrides = new Map<string, Component>()

// Copy-on-write: the array getExtensions hands back is built when the registry
// changes, not when it is read.
//
// It matters because of WHO calls each side. registerExtension runs once per
// plugin at load; getExtensions runs inside a Vue render function, so it is
// called again on every reactive update of every <ExtensionPoint> on screen.
// Rebuilding and re-sorting there meant a fresh array per render forever, to
// return a list that had not changed since startup.
//
// The .NET side of this framework already went through the same fix:
// ProviderRegistry.All allocated an O(n) snapshot per read and was replaced by a
// frozen copy-on-write one, for exactly this reason.
//
// Invalidated rather than rebuilt on write, so N registrations at startup cost
// one sort at the first read instead of N sorts. Measured in shell.bench.ts:
// 2.52 us -> 0.38 us for ten registrations, 23.6 us -> 1.07 us for fifty (the
// old shape re-sorted the whole array on every call, so five times the
// registrations cost 9.4x the time).
const snapshots = new Map<string, readonly Component[]>()

const EMPTY: readonly Component[] = Object.freeze([])

/**
 * Registers a component to render inside every <ExtensionPoint name="pointName" />
 * in the shell. Called by plugins from their entry script's default export.
 */
export function registerExtension(pointName: string, component: Component, order = 0): void {
  const entries = extensionPoints.get(pointName) ?? []
  entries.push({ component, order })
  extensionPoints.set(pointName, entries)
  snapshots.delete(pointName)
}

/**
 * The components registered at `pointName`, in ascending `order`.
 *
 * Returns a shared frozen array, not a fresh one. Callers only ever iterate it
 * to render — freezing makes that contract explicit rather than relying on
 * nobody having mutated the copy they used to get.
 */
export function getExtensions(pointName: string): readonly Component[] {
  const cached = snapshots.get(pointName)
  if (cached) return cached

  const entries = extensionPoints.get(pointName)
  if (!entries || entries.length === 0) return EMPTY

  // Sorted here rather than on every registration: same result, once instead of
  // once per plugin. Copied before sorting so the insertion order the registry
  // holds is not disturbed.
  const built = Object.freeze(
    [...entries].sort((a, b) => a.order - b.order).map((entry) => entry.component),
  )
  snapshots.set(pointName, built)
  return built
}

/** Lets a plugin replace a standard shell component (e.g. "HeaderBar") with its own. */
export function overrideComponent(name: string, component: Component): void {
  componentOverrides.set(name, component)
}

export function resolveComponent<T extends Component>(name: string, fallback: T): Component | T {
  return componentOverrides.get(name) ?? fallback
}
