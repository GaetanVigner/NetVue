import { defineComponent, h, markRaw, reactive, type Component, type CSSProperties } from 'vue'

interface ModalState {
  component: Component | null
  props: Record<string, unknown>
}

const state = reactive<ModalState>({ component: null, props: {} })

/**
 * Opens component in the shell's single modal slot (see ModalHost below),
 * replacing whatever's currently open if anything is. This is the "open its
 * own window" primitive for a plugin screen that doesn't need a real native
 * OS window (its own taskbar entry, a specific monitor, surviving the host
 * crashing) — reach for NetVue.Host's window APIs instead when it does.
 */
export function openModal(component: Component, props: Record<string, unknown> = {}): void {
  // markRaw: a component definition isn't app state, and letting Vue make it
  // reactive is pure overhead — it also triggers a "should be markRaw"
  // console warning on every openModal call otherwise.
  state.component = markRaw(component)
  state.props = props
}

export function closeModal(): void {
  state.component = null
  state.props = {}
}

const backdropStyle: CSSProperties = {
  position: 'fixed',
  inset: '0',
  display: 'flex',
  alignItems: 'center',
  justifyContent: 'center',
  background: 'rgba(0, 0, 0, 0.5)',
  zIndex: 1000,
}

/**
 * Mount once at the app root (a sibling of <RouterView>, not inside it) —
 * renders whatever host.openModal(...) most recently requested, above
 * everything else. The opened component receives an `onClose` prop wired to
 * closeModal(), alongside whatever props openModal(...) was called with.
 * Clicking the backdrop closes it; clicking the modal content itself does
 * not (stopPropagation).
 */
export const ModalHost = defineComponent({
  name: 'ModalHost',
  setup() {
    return () => {
      const component = state.component
      if (!component) {
        return null
      }

      return h('div', { style: backdropStyle, onClick: closeModal }, [
        h(
          'div',
          { onClick: (event: Event) => event.stopPropagation() },
          [h(component, { ...state.props, onClose: closeModal })],
        ),
      ])
    }
  },
})
