<script setup lang="ts">
import Card from 'primevue/card'
</script>

<template>
  <Card>
    <template #title>Animated GIF</template>
    <template #subtitle>Registered by the GifViewer plugin</template>
    <template #content>
      <!-- Static, no backend at all — see PluginModule.cs. A real plugin
           bundling its own media would ship it as a static asset instead of
           an external URL; this one points at a stable, freely-licensed
           file so the demo doesn't need to bundle a binary. -->
      <img
        src="https://upload.wikimedia.org/wikipedia/commons/d/d3/Newtons_cradle_animation_book_2.gif"
        alt="Newton's cradle animation"
        class="w-full rounded"
      />
      <p class="mt-2 text-xs text-surface-500">
        Newton's cradle animation by DemonDeLuxe, CC BY-SA 3.0 / GFDL, via Wikimedia Commons.
      </p>
    </template>
  </Card>
</template>
