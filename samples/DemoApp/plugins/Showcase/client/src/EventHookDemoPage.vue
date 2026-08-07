<script setup lang="ts">
import { ref } from 'vue'
import Button from 'primevue/button'
import InputText from 'primevue/inputtext'
import type { PluginHost } from '@GaetanVigner/plugin-sdk'

// Passed in by index.ts's wrapper — see ModalDemoPage.vue's comment.
const props = defineProps<{ host: PluginHost }>()

const name = ref('World')
const log = ref<string[]>([])

// index.ts registers two handlers on "showcase.greet" at different
// priorities, both within this same plugin (self-contained, no cross-plugin
// coupling needed just to demonstrate the chain). Clicking below runs the
// whole chain, highest priority first, and shows the order live.
function trigger(): void {
  log.value = props.host.runEvent<{ name: string }, string[]>(
    'showcase.greet',
    { name: name.value },
    (args) => [`default: no handlers left, greeting ${args.name} anonymously`],
  )
}
</script>

<template>
  <main class="mx-auto max-w-3xl px-6 py-10">
    <h1 class="text-2xl font-semibold text-surface-900">Event hook demo</h1>
    <p class="mt-2 text-surface-500">
      This plugin registers two handlers on the same <code class="text-sm">"showcase.greet"</code>
      event, at different priorities — click below to see both run, highest priority first, each
      calling <code class="text-sm">next()</code> to fall through to the next one.
    </p>

    <div class="mt-6 flex gap-2">
      <InputText v-model="name" placeholder="Name" />
      <Button label="Run event" @click="trigger" />
    </div>

    <ol v-if="log.length" class="mt-4 list-decimal space-y-1 pl-5 text-surface-700">
      <li v-for="(line, i) in log" :key="i">{{ line }}</li>
    </ol>
  </main>
</template>
