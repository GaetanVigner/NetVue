import './main.css'
import { h } from 'vue'
import type { PluginHost } from '@gaetanvigner/plugin-sdk'
import OverviewPage from './OverviewPage.vue'
import ModalDemoPage from './ModalDemoPage.vue'
import EventHookDemoPage from './EventHookDemoPage.vue'

// Loaded by the host app via `import(entryScript)` — see @gaetanvigner/client's
// loader.ts. `host` gives this plugin controlled access to the host's
// router and UI registries.
//
// This plugin exists purely to demonstrate the menu/modal/event-hook
// mechanisms in isolation — no other plugin in this demo registers a menu
// entry or event hook, on purpose (see OverviewPage.vue).
export default function register(host: PluginHost): void {
  // ModalDemoPage/EventHookDemoPage need `host` (to call openModal/runEvent)
  // but vue-router doesn't pass it as a prop — this thin wrapper closes over
  // it instead, same pattern for any plugin page that needs host access.
  const withHost = (component: typeof ModalDemoPage) => ({
    render: () => h(component, { host }),
  })

  host.addRoute({ path: '/showcase/overview', name: 'showcase-overview', component: OverviewPage })
  host.addRoute({ path: '/showcase/modal', name: 'showcase-modal', component: withHost(ModalDemoPage) })
  host.addRoute({ path: '/showcase/events', name: 'showcase-events', component: withHost(EventHookDemoPage) })

  host.registerMenuEntry({
    id: 'showcase-overview',
    category: 'Showcase',
    label: 'Overview',
    priority: 30,
    action: { type: 'route', path: '/showcase/overview' },
  })
  host.registerMenuEntry({
    id: 'showcase-modal',
    category: 'Showcase',
    label: 'Modal Demo',
    priority: 20,
    action: { type: 'route', path: '/showcase/modal' },
  })
  host.registerMenuEntry({
    id: 'showcase-events',
    category: 'Showcase',
    label: 'Event Hook Demo',
    priority: 10,
    action: { type: 'route', path: '/showcase/events' },
  })

  // The host's hot reload, driven from a plugin: POST /lifecycle/reload asks
  // the host to tear every plugin down and compose again. The host then
  // publishes `lifecycle.reloading` on its server-to-client channel and the
  // shell reloads the page (see @gaetanvigner/client's watchLifecycle) — so
  // nothing here needs to reload anything itself. A 409 carries the app's
  // own reason when its ReloadGuard refuses (none is set in this demo).
  host.registerMenuEntry({
    id: 'showcase-reload',
    category: 'Host',
    label: 'Reload the host',
    priority: 0,
    action: {
      type: 'command',
      run: () => {
        void fetch('/lifecycle/reload', {
          method: 'POST',
          headers: { 'content-type': 'application/json' },
          body: JSON.stringify({ reason: 'Showcase menu' }),
        })
      },
    },
  })

  // The same channel, read from a plugin: every event the .NET side
  // publishes on AppEventBus reaches here, named. Logged rather than drawn,
  // since this plugin's job is to show the mechanisms.
  host.onServerEvent('lifecycle.state', (event) => {
    console.info('[Showcase] host lifecycle →', event.payload)
  })

  // Two handlers on the same event, different priorities — see
  // EventHookDemoPage.vue for what triggers this and how the order shows up.
  host.registerEventHook<{ name: string }, string[]>(
    'showcase.greet',
    (args, next) => [`priority 10: hello ${args.name}`, ...next()],
    10,
  )
  host.registerEventHook<{ name: string }, string[]>(
    'showcase.greet',
    (args, next) => [`priority 0: also hello ${args.name}`, ...next()],
    0,
  )
}
