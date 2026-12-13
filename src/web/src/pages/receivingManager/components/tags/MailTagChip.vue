<template>
  <q-chip dense :removable="removable" :clickable="clickable" :aria-label="tag.name"
    :icon="tag.displayMode === MailTagDisplayMode.Name ? undefined : getMaterialIcon(tag.icon)"
    :style="{ color: tag.color }" outline @remove="emit('remove')" @click="emit('select')">
    <span v-if="tag.displayMode !== MailTagDisplayMode.Icon || !tag.icon" class="ellipsis">{{ tag.name }}</span>
    <q-tooltip>{{ tag.name }}</q-tooltip>
  </q-chip>
</template>

<script setup lang="ts">
import { getMaterialIcon } from './materialIcons'
import { MailTagDisplayMode, type IMailTagDefinition } from 'src/api/mailConversation'

defineProps<{ tag: IMailTagDefinition, removable?: boolean, clickable?: boolean }>()
const emit = defineEmits<{ remove: [], select: [] }>()
</script>

<style lang="scss" scoped>
.q-chip { max-width: 100%; }
</style>
