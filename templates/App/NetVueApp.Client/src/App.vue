<script setup lang="ts">
import { RouterLink, RouterView } from 'vue-router'
</script>

<template>
  <nav>
    <RouterLink to="/">Home</RouterLink>
  </nav>
  <RouterView />
</template>

<style scoped>
nav {
  padding: 0.75rem 2rem;
  border-bottom: 1px solid #ddd;
}
</style>
