<script setup lang="ts">
import Card from 'primevue/card'
</script>

<template>
  <Card>
    <template #title>YouTube Video</template>
    <template #subtitle>Registered by the VideoPlayer plugin</template>
    <template #content>
      <!-- Static, no backend at all — see PluginModule.cs. aspect-video is a
           Tailwind utility (16:9) keeping the iframe sized responsively.
           autoplay=1 requires mute=1 to actually take effect — browsers
           block unmuted autoplay regardless of the "allow" attribute below;
           "autoplay" still has to be in "allow" too, or the iframe's own
           permissions policy blocks it independently of the URL param. -->
      <div class="aspect-video w-full overflow-hidden rounded">
        <iframe
          class="h-full w-full"
          src="https://www.youtube.com/embed/aqz-KE-bpKQ?autoplay=1&mute=1"
          title="Big Buck Bunny — Blender Foundation"
          allow="accelerometer; autoplay; clipboard-write; encrypted-media; gyroscope; picture-in-picture"
          allowfullscreen
        />
      </div>
      <p class="mt-2 text-xs text-surface-500">Big Buck Bunny, © Blender Foundation, CC BY 3.0.</p>
    </template>
  </Card>
</template>
