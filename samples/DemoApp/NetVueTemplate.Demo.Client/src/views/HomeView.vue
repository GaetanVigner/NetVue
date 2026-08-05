<script setup lang="ts">
import { ExtensionPoint } from '@netvue/client'
</script>

<template>
  <main class="mx-auto max-w-5xl px-6 py-10">
    <h1 class="text-3xl font-semibold text-surface-900">NetVueTemplate.Demo</h1>
    <p class="mt-2 text-surface-500">
      Each card below is a plugin dropped into <code class="text-sm">plugins/</code> — it
      registered itself here at runtime via
      <code class="text-sm">host.registerExtension('landing-cards', ...)</code>.
    </p>

    <!-- Plugins call host.registerExtension('landing-cards', MyCard) to add
         a card here. This grid is demo-local styling (Tailwind) — the
         extension point mechanism itself is part of the base template. -->
    <!-- min-w-0 on the grid children: flex/grid items default to
         min-width: auto, refusing to shrink below their content's natural
         width — without this, a card's own internal flex-wrap row
         (see CalculatorCard.vue) overflows the grid track instead of
         actually wrapping. -->
    <div class="mt-8 grid grid-cols-1 gap-6 sm:grid-cols-2 [&>*]:min-w-0">
      <ExtensionPoint name="landing-cards" />
    </div>
  </main>
</template>
