import { describe, it, expect, afterEach } from 'vitest'
import { createApp, defineComponent, h, reactive, nextTick, type App } from 'vue'
import { BootShell } from './BootShell.js'
import type { StartupStatus } from './waitForStartup.js'

const Loading = defineComponent({
  name: 'Loading',
  render: () => h('span', 'loading'),
})

const PreLaunch = defineComponent({
  name: 'PreLaunch',
  render: () => h('span', 'pre-launch'),
})

describe('BootShell', () => {
  let container: HTMLElement
  let app: App | undefined

  afterEach(() => {
    app?.unmount()
    container.remove()
  })

  function mount(status: StartupStatus, preLaunchComponent?: typeof PreLaunch) {
    container = document.createElement('div')
    document.body.appendChild(container)
    const reactiveStatus = reactive(status)
    app = createApp(BootShell, { status: reactiveStatus, loadingComponent: Loading, preLaunchComponent })
    app.mount(container)
    return reactiveStatus
  }

  it('renders the loading component when not awaiting launch', async () => {
    mount({ message: 'Starting…', completed: 0, total: 1, done: false })
    await nextTick()

    expect(container.querySelector('span')?.textContent).toBe('loading')
  })

  it('renders the loading component while awaiting launch if no preLaunchComponent was given', async () => {
    mount({ message: 'En attente du lancement', completed: 1, total: 1, done: false, awaitingLaunch: true })
    await nextTick()

    expect(container.querySelector('span')?.textContent).toBe('loading')
  })

  it('renders the preLaunchComponent once awaitingLaunch is true', async () => {
    mount({ message: 'En attente du lancement', completed: 1, total: 1, done: false, awaitingLaunch: true }, PreLaunch)
    await nextTick()

    expect(container.querySelector('span')?.textContent).toBe('pre-launch')
  })

  it('switches back to the loading component once launch is under way', async () => {
    const status = mount(
      { message: 'En attente du lancement', completed: 1, total: 1, done: false, awaitingLaunch: true },
      PreLaunch,
    )
    await nextTick()
    expect(container.querySelector('span')?.textContent).toBe('pre-launch')

    // Mutating the SAME reactive status object is exactly what
    // waitForStartup's polling loop does via Object.assign — see
    // createNetVueClient — so this is the realistic transition, not a
    // remount.
    Object.assign(status, { message: 'Démarrage…', completed: 0, total: 1, done: false, awaitingLaunch: false })
    await nextTick()

    expect(container.querySelector('span')?.textContent).toBe('loading')
  })
})
