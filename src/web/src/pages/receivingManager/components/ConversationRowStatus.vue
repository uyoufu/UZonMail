<template>
  <span v-if="priority.icon" class="q-ml-xs row no-wrap items-center" role="img" :aria-label="label(priority.label)">
    <q-icon :name="priority.icon" :color="priority.color" size="16px" />
    <q-tooltip>{{ label(priority.label) }}</q-tooltip>
  </span>
  <CommonBtn v-if="remark" icon="sticky_note_2" flat size="sm" class="q-ml-xs"
    :aria-label="label('conversationRemark')" :tooltip="remark" :cache-tip="false"
    @click.stop="emit('edit-remark')" />
  <q-icon v-if="isPinned" name="push_pin" class="q-ml-xs" />
  <q-icon v-if="isMuted" name="notifications_off" class="q-ml-xs" />
</template>

<script setup lang="ts">
import { getConversationPriority, receivingLabel as label } from './useConversationPreferenceMenu'

const props = defineProps<{ priority?: number, remark?: string, isPinned?: boolean, isMuted?: boolean }>()
const emit = defineEmits<{ 'edit-remark': [] }>()
const priority = computed(() => getConversationPriority(props.priority))
</script>
