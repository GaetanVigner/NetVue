import type { Component } from 'vue'
import type { RouteRecordRaw } from 'vue-router'

/**
 * Given to a plugin's default export by the host shell's loader — the
 * plugin's side of the contract for wiring itself into the host app's
 * router and UI extension points. The shell's own implementation lives in
 * @netvue/client's createPluginHost, built against this same type.
 */
export interface PluginHost {
  addRoute(route: RouteRecordRaw): void
  registerExtension(pointName: string, component: Component, order?: number): void
  overrideComponent(name: string, component: Component): void
  // Read access to the same registry registerExtension writes to — useful if
  // this plugin overrides a whole page and wants to still render other
  // plugins' contributions to an extension point that lived inside it.
  getExtensions(pointName: string): Component[]
}
