<script setup lang="ts">
import Card from 'primevue/card'
</script>

<template>
  <main class="mx-auto max-w-3xl px-6 py-10">
    <h1 class="text-2xl font-semibold text-surface-900">Modularity showcase</h1>
    <p class="mt-2 text-surface-500">
      This page and its two siblings (see the sidebar) exist only to demonstrate mechanisms
      beyond <code class="text-sm">registerCard</code>/<code class="text-sm">registerExtension</code> —
      none of the other plugins in this demo use them, on purpose.
    </p>

    <div class="mt-8 grid gap-4">
      <Card>
        <template #title>The sidebar itself</template>
        <template #content>
          <p class="text-surface-600">
            Built by <code class="text-sm">NetVueTemplate.Demo.Client</code>'s own
            <code class="text-sm">App.vue</code>, rendering <code class="text-sm">getMenu()</code>
            from <code class="text-sm">@gaetanvigner/client</code> — a live category → entries
            dictionary. This plugin is the only one that calls
            <code class="text-sm">host.registerMenuEntry(...)</code>, once per page below, all in
            one <code class="text-sm">"Showcase"</code> category.
          </p>
        </template>
      </Card>

      <Card>
        <template #title>Modal</template>
        <template #content>
          <p class="text-surface-600">
            <code class="text-sm">host.openModal(...)</code> shows a component in a single shared
            modal slot without needing its own route or native window. See "Modal Demo".
          </p>
        </template>
      </Card>

      <Card>
        <template #title>Event hooks</template>
        <template #content>
          <p class="text-surface-600">
            <code class="text-sm">host.registerEventHook(...)</code> /
            <code class="text-sm">host.runEvent(...)</code> — a priority-ordered chain where each
            handler decides whether to fall through to the next one or fully take over. See
            "Event Hook Demo".
          </p>
        </template>
      </Card>
    </div>
  </main>
</template>
