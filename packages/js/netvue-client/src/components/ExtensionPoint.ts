import { defineComponent, h, computed, type PropType } from 'vue'
import { getExtensions } from '../registry.js'

/**
 * Standard screens render <ExtensionPoint name="..." /> to expose a named
 * slot plugins can render into via host.registerExtension(...) without the
 * screen knowing about them in advance. Plain render function, not a .vue
 * SFC — see StartupOverlay.ts for why.
 */
export const ExtensionPoint = defineComponent({
  name: 'ExtensionPoint',
  props: {
    name: { type: String, required: true },
    data: { type: undefined as unknown as PropType<unknown>, required: false },
  },
  setup(props) {
    const components = computed(() => getExtensions(props.name))
    return () => components.value.map((component, i) => h(component, { key: i, data: props.data }))
  },
})
