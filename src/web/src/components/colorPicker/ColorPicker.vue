<template>
  <CommonBtn icon="palette" :style="{ backgroundColor: color, color: foreground }" :aria-label="label" :tooltip="label">
    <q-menu>
      <q-color v-model="color" format-model="hex" />
    </q-menu>
  </CommonBtn>
</template>

<script setup lang="ts">
import { colors } from 'quasar'

defineProps<{ label: string }>()
const color = defineModel<string>({ required: true })
const foreground = computed(() => colors.luminosity(color.value) > 0.4 ? '#000' : '#fff')
</script>
