import { defineComponent, h, type PropType, type Component } from 'vue'
import type { StartupStatus } from './waitForStartup.js'

/**
 * Root component `createNetVueClient` mounts while the app boots — it
 * switches between the ordinary loading overlay and an app-supplied
 * pre-launch screen based on `status.awaitingLaunch`, so the SAME reactive
 * `status` object (mutated in place by `waitForStartup`'s polling loop, see
 * `createNetVueClient`) drives which one is on screen without either
 * component needing to know the other exists.
 *
 * Written as a plain render function, matching StartupOverlay — this
 * package builds with plain tsc, no SFC compiler step.
 */
export const BootShell = defineComponent({
  name: 'BootShell',
  props: {
    status: { type: Object as PropType<StartupStatus>, required: true },
    loadingComponent: { type: Object as PropType<Component>, required: true },
    preLaunchComponent: { type: Object as PropType<Component>, default: undefined },
  },
  setup(props) {
    return () =>
      h(
        props.status.awaitingLaunch && props.preLaunchComponent
          ? props.preLaunchComponent
          : props.loadingComponent,
        { status: props.status },
      )
  },
})
