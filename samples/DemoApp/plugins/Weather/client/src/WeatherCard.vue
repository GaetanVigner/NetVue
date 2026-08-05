<script setup lang="ts">
import { ref } from 'vue'
import Card from 'primevue/card'
import InputText from 'primevue/inputtext'
import Button from 'primevue/button'

// Front-end logic: form state, validation, loading/error handling.
const city = ref('Paris')
const result = ref<{ city: string; temperatureC: number; condition: string } | null>(null)
const error = ref<string | null>(null)
const loading = ref(false)

// Server-side logic: NetVueTemplate.Demo's Weather plugin resolves this
// itself (a deterministic, offline fake — see PluginModule.cs), reachable
// only because it's a loaded plugin — nothing else in the shell knows this
// route exists.
async function checkWeather() {
  if (!city.value.trim()) return
  loading.value = true
  error.value = null
  try {
    const response = await fetch(`/api/Weather/current?city=${encodeURIComponent(city.value)}`)
    const data = await response.json()
    if (!response.ok || data.error) {
      error.value = data.error ?? 'Something went wrong'
      result.value = null
    } else {
      result.value = data
    }
  } catch {
    error.value = 'Could not reach the Weather plugin'
    result.value = null
  } finally {
    loading.value = false
  }
}
</script>

<template>
  <Card>
    <template #title>Weather</template>
    <template #subtitle>Registered by the Weather plugin</template>
    <template #content>
      <div class="flex gap-2">
        <InputText v-model="city" placeholder="City" class="flex-1" @keyup.enter="checkWeather" />
        <Button label="Check" :loading="loading" @click="checkWeather" />
      </div>

      <p v-if="error" class="mt-3 text-sm text-red-600">{{ error }}</p>

      <div v-if="result" class="mt-4 flex items-center gap-3">
        <span class="text-3xl font-semibold text-surface-900">{{ result.temperatureC }}°C</span>
        <span class="text-surface-500">{{ result.condition }} in {{ result.city }}</span>
      </div>
    </template>
  </Card>
</template>
