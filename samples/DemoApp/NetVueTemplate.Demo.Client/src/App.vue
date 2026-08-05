<script setup lang="ts">
import { RouterLink, RouterView } from 'vue-router'
</script>

<template>
  <div class="min-h-screen bg-surface-50">
    <nav class="border-b border-surface-200 bg-white px-6 py-3">
      <RouterLink to="/" class="font-medium text-surface-700 no-underline hover:text-surface-900">
        NetVueTemplate.Demo
      </RouterLink>
    </nav>
    <RouterView />
  </div>
</template>
