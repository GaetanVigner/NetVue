import { describe, it, expect, beforeEach, afterEach } from 'vitest'
import { createApp, defineComponent, h, nextTick, type App } from 'vue'
import { ModalHost, openModal, closeModal } from './modal.js'

// Not using vi.resetModules() here (unlike the other registry-style test
// files): this file also imports Vue APIs directly, and re-importing
// modal.ts through a reset module registry risks pulling in a second,
// distinct 'vue' module instance from the one createApp below is bound to —
// state is trivial enough to just reset via the module's own closeModal().
describe('modal', () => {
  let container: HTMLElement
  let app: App | undefined

  beforeEach(() => {
    closeModal()
    container = document.createElement('div')
    document.body.appendChild(container)
  })

  afterEach(() => {
    closeModal()
    app?.unmount()
    container.remove()
  })

  it('renders nothing before openModal is called', async () => {
    app = createApp(ModalHost)
    app.mount(container)
    await nextTick()

    expect(container.innerHTML).toBe('<!---->')
  })

  it('renders the opened component after openModal', async () => {
    const Content = defineComponent({ name: 'Content', render: () => h('span', 'hello') })

    app = createApp(ModalHost)
    app.mount(container)
    openModal(Content)
    await nextTick()

    expect(container.querySelector('span')?.textContent).toBe('hello')
  })

  it('passes props through to the opened component', async () => {
    const Content = defineComponent({
      props: { label: String },
      render(this: { label?: string }) {
        return h('span', this.label)
      },
    })

    app = createApp(ModalHost)
    app.mount(container)
    openModal(Content, { label: 'from-props' })
    await nextTick()

    expect(container.querySelector('span')?.textContent).toBe('from-props')
  })

  it('closeModal removes the rendered component', async () => {
    const Content = defineComponent({ render: () => h('span', 'hello') })

    app = createApp(ModalHost)
    app.mount(container)
    openModal(Content)
    await nextTick()
    closeModal()
    await nextTick()

    expect(container.querySelector('span')).toBeNull()
  })

  it('clicking the backdrop closes the modal', async () => {
    const Content = defineComponent({ render: () => h('span', 'hello') })

    app = createApp(ModalHost)
    app.mount(container)
    openModal(Content)
    await nextTick()

    const backdrop = container.firstElementChild as HTMLElement
    backdrop.click()
    await nextTick()

    expect(container.querySelector('span')).toBeNull()
  })

  it('clicking the modal content itself does not close it', async () => {
    const Content = defineComponent({ render: () => h('span', 'hello') })

    app = createApp(ModalHost)
    app.mount(container)
    openModal(Content)
    await nextTick()

    container.querySelector('span')?.dispatchEvent(new MouseEvent('click', { bubbles: true }))
    await nextTick()

    expect(container.querySelector('span')).not.toBeNull()
  })

  it('opening a second component replaces the first', async () => {
    const First = defineComponent({ render: () => h('span', 'first') })
    const Second = defineComponent({ render: () => h('span', 'second') })

    app = createApp(ModalHost)
    app.mount(container)
    openModal(First)
    await nextTick()
    openModal(Second)
    await nextTick()

    expect(container.querySelector('span')?.textContent).toBe('second')
  })
})
