<script setup lang="ts">
import { RouterLink, RouterView, useRouter } from 'vue-router'
import { getMenu, openModal, ModalHost, type MenuAction } from '@GaetanVigner/client'

// getMenu() is a snapshot, not reactive — fine here since every plugin
// finishes registering (see createNetVueClient's bootstrap sequence) before
// this component ever renders, so there's nothing further to react to. Only
// the Showcase plugin populates this in this demo, on purpose — see its
// client/src/index.ts — to keep the menu mechanism demonstrated in
// isolation from the landing-page cards.
const menu = getMenu()

const router = useRouter()

function activate(action: MenuAction): void {
  switch (action.type) {
    case 'route':
      router.push(action.path)
      break
    case 'modal':
      openModal(action.component, action.props)
      break
    case 'command':
      action.run()
      break
  }
}
</script>

<template>
  <div class="min-h-screen bg-surface-50">
    <nav class="border-b border-surface-200 bg-white px-6 py-3">
      <RouterLink to="/" class="font-medium text-surface-700 no-underline hover:text-surface-900">
        NetVueTemplate.Demo
      </RouterLink>
    </nav>

    <div class="flex">
      <!-- Demo-local sidebar rendering @GaetanVigner/client's getMenu() — the menu
           mechanism itself (registerMenuEntry/getMenu, the category
           dictionary, priority-based replace) is part of the base
           framework; this layout/styling is not. -->
      <aside class="w-56 shrink-0 border-r border-surface-200 bg-white px-4 py-6">
        <template v-for="[category, entries] in menu" :key="category">
          <h2
            class="mb-2 mt-4 text-xs font-semibold uppercase tracking-wide text-surface-400 first:mt-0"
          >
            {{ category }}
          </h2>
          <ul class="space-y-1">
            <li v-for="entry in entries" :key="entry.id">
              <button
                class="w-full rounded px-2 py-1.5 text-left text-sm text-surface-700 hover:bg-surface-100"
                @click="activate(entry.action)"
              >
                {{ entry.label }}
              </button>
            </li>
          </ul>
        </template>
        <p v-if="menu.size === 0" class="text-sm text-surface-400">No menu entries registered.</p>
      </aside>

      <RouterView class="min-w-0 flex-1" />
    </div>

    <!-- Single shared modal slot — any plugin can call host.openModal(...)
         to render into this, see the Showcase plugin's "Modal Demo" page. -->
    <ModalHost />
  </div>
</template>
