<script setup lang="ts">
import { ref } from 'vue'
import Card from 'primevue/card'
import InputNumber from 'primevue/inputnumber'
import SelectButton from 'primevue/selectbutton'
import Button from 'primevue/button'

// Front-end logic: form state (two operands + an operator), loading/error handling.
const a = ref(6)
const b = ref(7)
const op = ref<'add' | 'subtract' | 'multiply' | 'divide'>('multiply')
const operators = [
  { label: '+', value: 'add' },
  { label: '−', value: 'subtract' },
  { label: '×', value: 'multiply' },
  { label: '÷', value: 'divide' },
]

const result = ref<number | null>(null)
const error = ref<string | null>(null)
const loading = ref(false)

// Server-side logic: the actual arithmetic happens in Calculator's
// PluginModule.MapApi handlers, reachable only because it's a loaded plugin
// — this card just sends operands and shows whatever comes back. One
// endpoint per operator (op is part of the path, not a query parameter).
async function calculate() {
  loading.value = true
  error.value = null
  try {
    const url = `/api/Calculator/${op.value}?a=${a.value}&b=${b.value}`
    const response = await fetch(url)
    const data = await response.json()
    if (!response.ok || data.error) {
      error.value = data.error ?? 'Something went wrong'
      result.value = null
    } else {
      result.value = data.result
    }
  } catch {
    error.value = 'Could not reach the Calculator plugin'
    result.value = null
  } finally {
    loading.value = false
  }
}
</script>

<template>
  <Card>
    <template #title>Calculator</template>
    <template #subtitle>Registered by the Calculator plugin</template>
    <template #content>
      <div class="flex flex-wrap items-center gap-2">
        <!-- pt.pcInputText targets InputNumber's inner PrimeVue InputText
             (its "pc" = pass-component sections, per PrimeVue's Pass Through
             API) — its native <input> doesn't inherit the outer w-20
             wrapper's constrained width on its own, so it needs telling to
             fill it, via a plain Tailwind class through PrimeVue's own
             supported extension point rather than reaching into internal
             class names. -->
        <InputNumber
          v-model="a"
          class="w-20 shrink-0"
          :pt="{ pcInputText: { root: { class: 'w-full' } } }"
        />
        <SelectButton
          v-model="op"
          class="shrink-0"
          :options="operators"
          option-label="label"
          option-value="value"
        />
        <InputNumber
          v-model="b"
          class="w-20 shrink-0"
          :pt="{ pcInputText: { root: { class: 'w-full' } } }"
        />
        <Button label="=" class="shrink-0" :loading="loading" @click="calculate" />
      </div>

      <p v-if="error" class="mt-3 text-sm text-red-600">{{ error }}</p>
      <!-- No colour class: the card is dark, so inherit its text colour like the
           title does (text-surface-900 here was the card's own background). -->
      <p v-if="result !== null" class="mt-4 text-3xl font-semibold">{{ result }}</p>
    </template>
  </Card>
</template>
