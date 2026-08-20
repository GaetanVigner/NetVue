<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { createVoxelWorld, type VoxelWorldHandle } from './voxel/world'

// The route the VoxelGame card's click navigates to (see PluginModule.cs /
// index.ts) — the SAME procedural world as the card preview, this time
// interactive and rendered full screen via <Teleport to="body">. Teleporting
// out of the shell's normal <RouterView> slot is what lets this cover the
// host's own nav bar/sidebar chrome instead of rendering inside it.
const router = useRouter()
const viewportEl = ref<HTMLDivElement | null>(null)
const playing = ref(false)
let world: VoxelWorldHandle | null = null

function onPointerLockChange(): void {
  playing.value = world?.isPlaying() ?? false
}

onMounted(() => {
  if (viewportEl.value) world = createVoxelWorld(viewportEl.value, { interactive: true })
  document.addEventListener('pointerlockchange', onPointerLockChange)
})

onBeforeUnmount(() => {
  document.removeEventListener('pointerlockchange', onPointerLockChange)
  world?.dispose()
})

function startPlaying(): void {
  world?.requestPlay()
}

function exit(): void {
  router.push('/')
}
</script>

<template>
  <Teleport to="body">
    <div class="fixed inset-0 z-[9999] bg-sky-200">
      <div ref="viewportEl" class="h-full w-full cursor-pointer" @click="startPlaying"></div>

      <!-- Crosshair, only meaningful once pointer lock is active. -->
      <div
        v-if="playing"
        class="pointer-events-none absolute left-1/2 top-1/2 h-4 w-4 -translate-x-1/2 -translate-y-1/2"
      >
        <div class="absolute left-1/2 top-0 h-4 w-0.5 -translate-x-1/2 bg-white/80"></div>
        <div class="absolute left-0 top-1/2 h-0.5 w-4 -translate-y-1/2 bg-white/80"></div>
      </div>

      <!-- Click-to-play hint, shown whenever pointer lock isn't active
           (including right after the browser releases it on its own Esc
           handling — pointerlockchange catches that too). -->
      <div
        v-if="!playing"
        class="pointer-events-none absolute inset-0 flex flex-col items-center justify-center gap-2 bg-black/30 text-center text-white"
      >
        <p class="text-xl font-semibold">Click to play</p>
        <p class="text-sm text-white/80">
          WASD to move · mouse to look · left-click to break a block · right-click to place one
        </p>
        <p class="text-xs text-white/60">Esc releases the cursor</p>
      </div>

      <button
        class="absolute left-4 top-4 rounded bg-black/50 px-3 py-1.5 text-sm text-white hover:bg-black/70"
        @click="exit"
      >
        ← Exit
      </button>
    </div>
  </Teleport>
</template>
