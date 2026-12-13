<template>
  <header class="row no-wrap items-center q-pa-sm q-gutter-x-sm">
    <CommonBtn v-if="isCompact" icon="arrow_back" flat :tooltip="t('common.back')" @click="emit('back')" />
    <q-avatar color="grey-3" text-color="primary" icon="person" size="32px" />
    <div class="col min-width-0">
      <div class="row q-gutter-x-sm">
        <div v-for="contact in conversation.participants" :key="contact.id" class="ellipsis contact-name text-weight-medium">
          {{ contact.displayName || contact.email }}
          <ContextMenu :items="menu" :value="contact" />
        </div>
      </div>
      <div class="text-caption text-grey-7 ellipsis">{{ addressRoute }}</div>
    </div>
  </header>
</template>

<script setup lang="ts">
import ContextMenu from 'src/components/contextMenu/ContextMenu.vue'
import type { IMailConversation } from 'src/api/mailConversation'
import { t } from 'src/i18n/helpers'
import { useContactMenu } from '../tags/useContactMenu'

defineProps<{ conversation: IMailConversation, isCompact: boolean, addressRoute: string }>()
const emit = defineEmits<{ back: [], 'tags-saved': [] }>()
const menu = useContactMenu(() => emit('tags-saved'))
</script>

<style scoped lang="scss">
.contact-name { max-width: 100%; }
</style>
