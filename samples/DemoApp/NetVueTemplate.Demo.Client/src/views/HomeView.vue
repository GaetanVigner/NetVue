<script setup lang="ts">
import { CardList } from '@GaetanVigner/client'
</script>

<template>
  <main class="mx-auto max-w-5xl px-6 py-10">
    <h1 class="text-3xl font-semibold text-surface-900">NetVueTemplate.Demo</h1>
    <p class="mt-2 text-surface-500">
      Each card below is a plugin dropped into <code class="text-sm">plugins/</code> — it
      registered itself here at runtime via
      <code class="text-sm">host.registerCard({{ '{' }} id, listName: 'landing-cards', component {{ '}' }})</code>.
      See the sidebar for a different mechanism (a menu of named pages, one dedicated plugin).
    </p>

    <!-- Plugins call host.registerCard({ id, listName: 'landing-cards', component })
         to add a card here — see any plugin's client/src/index.ts. This grid
         is demo-local styling (Tailwind); the card-list mechanism itself is
         part of the base template. -->
    <!-- min-w-0 on the grid children: flex/grid items default to
         min-width: auto, refusing to shrink below their content's natural
         width — without this, a card's own internal flex-wrap row
         (see CalculatorCard.vue) overflows the grid track instead of
         actually wrapping. -->
    <div class="mt-8 grid grid-cols-1 gap-6 sm:grid-cols-2 [&>*]:min-w-0">
      <CardList name="landing-cards" />
    </div>
  </main>
</template>
