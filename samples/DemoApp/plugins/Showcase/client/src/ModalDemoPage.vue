<script setup lang="ts">
import Button from 'primevue/button'
import type { PluginHost } from '@gaetanvigner/plugin-sdk'
import ExampleModal from './ExampleModal.vue'

// Passed in by index.ts's wrapper — see its comment for why a plain prop
// instead of importing @gaetanvigner/client directly (this project only depends
// on @gaetanvigner/plugin-sdk, matching every other plugin's package boundary).
const props = defineProps<{ host: PluginHost }>()
</script>

<template>
  <main class="mx-auto max-w-3xl px-6 py-10">
    <h1 class="text-2xl font-semibold text-surface-900">Modal demo</h1>
    <p class="mt-2 text-surface-500">
      <code class="text-sm">host.openModal(ExampleModal)</code> — no route, no native window, just
      a component rendered into the shell's single <code class="text-sm">&lt;ModalHost /&gt;</code>.
    </p>
    <Button class="mt-6" label="Open modal" @click="props.host.openModal(ExampleModal)" />
  </main>
</template>
