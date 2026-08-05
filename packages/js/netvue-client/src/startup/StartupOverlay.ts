import { defineComponent, h, computed, type PropType, type CSSProperties } from 'vue'
import type { StartupStatus } from './waitForStartup.js'

// Written as a plain render function (not a .vue SFC) so this package builds
// with plain tsc — no vue-tsc/@vitejs/plugin-vue library-build step needed
// for a component this simple. Inline styles stand in for the scoped CSS an
// SFC would otherwise carry.

const overlayStyle: CSSProperties = {
  position: 'fixed',
  inset: '0',
  display: 'flex',
  alignItems: 'center',
  justifyContent: 'center',
  background: '#1e1e1e',
  color: '#eee',
  fontFamily: 'system-ui, -apple-system, sans-serif',
}

const boxStyle: CSSProperties = { width: '260px' }

const messageStyle: CSSProperties = {
  marginBottom: '0.75rem',
  fontSize: '0.9rem',
  textAlign: 'center',
  whiteSpace: 'nowrap',
  overflow: 'hidden',
  textOverflow: 'ellipsis',
}

const barStyle: CSSProperties = {
  height: '4px',
  borderRadius: '2px',
  background: '#3a3a3a',
  overflow: 'hidden',
}

const barFillStyle: CSSProperties = {
  height: '100%',
  background: '#4f9dff',
  transition: 'width 150ms ease',
}

/**
 * Default startup screen: a message + progress bar, nothing else in the app
 * depends on its markup. Pass a `loadingComponent` to createNetVueClient to
 * replace it with something else entirely.
 */
export const StartupOverlay = defineComponent({
  name: 'StartupOverlay',
  props: {
    status: { type: Object as PropType<StartupStatus>, required: true },
  },
  setup(props) {
    const percent = computed(() =>
      Math.round((props.status.completed / Math.max(props.status.total, 1)) * 100),
    )

    return () =>
      h('div', { style: overlayStyle }, [
        h('div', { style: boxStyle }, [
          h('div', { style: messageStyle }, props.status.message),
          h('div', { style: barStyle }, [
            h('div', { style: { ...barFillStyle, width: `${percent.value}%` } }),
          ]),
        ]),
      ])
  },
})
