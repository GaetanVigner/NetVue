import type { Component } from 'vue'

interface ExtensionEntry {
  component: Component
  order: number
}

const extensionPoints = new Map<string, ExtensionEntry[]>()
const componentOverrides = new Map<string, Component>()

/**
 * Registers a component to render inside every <ExtensionPoint name="pointName" />
 * in the shell. Called by plugins from their entry script's default export.
 */
export function registerExtension(pointName: string, component: Component, order = 0): void {
  const entries = extensionPoints.get(pointName) ?? []
  entries.push({ component, order })
  entries.sort((a, b) => a.order - b.order)
  extensionPoints.set(pointName, entries)
}

export function getExtensions(pointName: string): Component[] {
  return (extensionPoints.get(pointName) ?? []).map((entry) => entry.component)
}

/** Lets a plugin replace a standard shell component (e.g. "HeaderBar") with its own. */
export function overrideComponent(name: string, component: Component): void {
  componentOverrides.set(name, component)
}

export function resolveComponent<T extends Component>(name: string, fallback: T): Component | T {
  return componentOverrides.get(name) ?? fallback
}
