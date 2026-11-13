import { describe, expect, it } from 'vitest'
import { VUE_ROUTER_SHIM, VUE_SHIM } from './shims'

// A plugin bundle's `import { x } from "vue"` resolves to VUE_SHIM through the
// import map; a name the shim does not export fails the whole bundle at link
// time ("does not provide an export named 'x'"). These tests compare the shims
// against the installed packages so an upgrade that adds an export fails here
// instead of in a plugin at runtime.

function shimExports(shim: string): string[] {
  return [...shim.matchAll(/^export const (\w+) = ns\.(\w+)$/gm)].map((m) => {
    expect(m[2], `shim export ${m[1]} must read ns.${m[1]}`).toBe(m[1])
    return m[1]
  })
}

function moduleExports(mod: Record<string, unknown>): string[] {
  // `default` is not a named export a compiled template imports; CJS interop
  // keys (`__esModule`, `module.exports`) are not exports a bundle imports.
  return Object.keys(mod).filter(
    (k) => k !== 'default' && k !== '__esModule' && /^[A-Za-z_$][\w$]*$/.test(k),
  )
}

describe.each([
  ['vue', VUE_SHIM, 'window.Vue', () => import('vue')],
  ['vue-router', VUE_ROUTER_SHIM, 'window.VueRouter', () => import('vue-router')],
] as const)('%s shim', (_name, shim, global, load) => {
  it(`reads from ${global}`, () => {
    expect(shim.startsWith(`const ns = ${global}\n`)).toBe(true)
  })

  it('exports every named export of the installed package', async () => {
    const expected = moduleExports(await load())
    const missing = expected.filter((k) => !shimExports(shim).includes(k))
    expect(missing, 'add these to shims.ts').toEqual([])
  })

  it('exports nothing the installed package lacks', async () => {
    const expected = moduleExports(await load())
    const extra = shimExports(shim).filter((k) => !expected.includes(k))
    expect(extra, 'remove these from shims.ts').toEqual([])
  })

  it('exports each name once', () => {
    const names = shimExports(shim)
    expect(names.length).toBe(new Set(names).size)
  })
})

it('vue shim exports withModifiers (event modifiers like @click.stop)', () => {
  expect(shimExports(VUE_SHIM)).toContain('withModifiers')
})
