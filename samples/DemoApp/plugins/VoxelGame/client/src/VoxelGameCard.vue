<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import Card from 'primevue/card'
import { createVoxelWorld, type VoxelWorldHandle } from './voxel/world'

// Static, no backend at all — see PluginModule.cs. The preview below is the
// exact same procedural world VoxelGamePage.vue renders full screen, just
// with a slow auto-orbiting camera instead of player control (see
// voxel/world.ts's `interactive` option) — clicking anywhere on the card
// jumps to the real, walkable version.
const router = useRouter()
const previewEl = ref<HTMLDivElement | null>(null)
let world: VoxelWorldHandle | null = null

onMounted(() => {
  if (previewEl.value) world = createVoxelWorld(previewEl.value, { interactive: false })
})

onBeforeUnmount(() => world?.dispose())

function play(): void {
  router.push('/voxelgame/play')
}
</script>

<template>
  <Card class="cursor-pointer select-none" @click="play">
    <template #title>Voxel World</template>
    <template #subtitle>Registered by the VoxelGame plugin</template>
    <template #content>
      <div ref="previewEl" class="aspect-video w-full overflow-hidden rounded bg-sky-200"></div>
      <p class="mt-2 text-xs text-surface-500">
        Click to explore a Minecraft-style voxel world in first person, full screen.
      </p>
    </template>
  </Card>
</template>
