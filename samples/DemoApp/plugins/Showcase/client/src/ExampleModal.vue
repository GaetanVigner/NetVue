<script setup lang="ts">
import Button from 'primevue/button'

// ModalHost (see @GaetanVigner/client's modal.ts) passes an "onClose" prop to
// whatever it renders, wired to closeModal() — Vue treats an onXxx prop
// passed via h() as a listener for the matching "xxx" emit, so declaring
// the emit here (rather than trying to call a literal "onClose" prop) is
// the idiomatic way to consume it.
defineEmits<{ close: [] }>()
</script>

<template>
  <div class="w-80 rounded-lg bg-white p-6 shadow-xl">
    <h2 class="text-lg font-semibold text-surface-900">Hello from a modal</h2>
    <p class="mt-2 text-sm text-surface-600">
      Rendered by <code class="text-sm">ModalHost</code>, mounted once in
      <code class="text-sm">App.vue</code>. Any plugin can open one via
      <code class="text-sm">host.openModal(...)</code> — no route needed.
    </p>
    <Button class="mt-4" label="Close" @click="$emit('close')" />
  </div>
</template>
