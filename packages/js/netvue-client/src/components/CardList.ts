import { defineComponent, h, computed } from 'vue'
import { getCards } from '../cards.js'

/**
 * Convenience counterpart to <ExtensionPoint> for the registerCard/getCards
 * mechanism: renders <CardList name="..." /> as each registered card's own
 * component, in priority order, passing through each entry's `data` as a
 * prop. Purely a rendering convenience — an app that wants different layout
 * per card, or to read `id`/`priority` itself, can call getCards(name)
 * directly instead of using this.
 */
export const CardList = defineComponent({
  name: 'CardList',
  props: {
    name: { type: String, required: true },
  },
  setup(props) {
    const cards = computed(() => getCards(props.name))
    return () =>
      cards.value.map((card) =>
        h(card.component, { key: card.id, ...(card.data as Record<string, unknown> | undefined) }),
      )
  },
})
