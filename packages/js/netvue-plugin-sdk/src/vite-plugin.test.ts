import { describe, it, expect } from 'vitest'
import { netVuePlugin } from './vite-plugin.js'

// config is defined as `config: () => ({...})` — a plain function value, not
// a Vite hook object ({ handler, order, ... }) — so it's callable directly.
function resolvedConfig(plugin: ReturnType<typeof netVuePlugin>) {
  const configHook = plugin.config as () => { build: Record<string, unknown> }
  return configHook()
}

describe('netVuePlugin', () => {
  it('builds a single ES module entry from src/index.ts', () => {
    const { build } = resolvedConfig(netVuePlugin())
    expect(build.lib).toEqual({
      entry: 'src/index.ts',
      formats: ['es'],
      fileName: expect.any(Function),
    })
  })

  it('fileName() always resolves to index.js', () => {
    const { build } = resolvedConfig(netVuePlugin())
    const fileName = (build.lib as { fileName: (format: string) => string }).fileName
    expect(fileName('es')).toBe('index.js')
  })

  it('outputs to dist/, emptying it first', () => {
    const { build } = resolvedConfig(netVuePlugin())
    expect(build.outDir).toBe('dist')
    expect(build.emptyOutDir).toBe(true)
  })

  it('marks vue/vue-router external by default', () => {
    const { build } = resolvedConfig(netVuePlugin())
    const rollupOptions = build.rollupOptions as { external: string[] }
    expect(rollupOptions.external).toEqual(['vue', 'vue-router'])
  })

  it('appends extraExternal after vue/vue-router', () => {
    const { build } = resolvedConfig(netVuePlugin({ extraExternal: ['primevue/button', 'primevue/card'] }))
    const rollupOptions = build.rollupOptions as { external: string[] }
    expect(rollupOptions.external).toEqual(['vue', 'vue-router', 'primevue/button', 'primevue/card'])
  })

  it('has a stable plugin name', () => {
    expect(netVuePlugin().name).toBe('netvue-plugin-sdk')
  })
})
