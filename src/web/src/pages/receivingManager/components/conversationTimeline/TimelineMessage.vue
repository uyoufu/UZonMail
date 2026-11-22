<template>
  <article class="timeline-message row no-wrap items-start q-pa-sm" :class="{ 'justify-end': isOutgoing }">
    <q-avatar v-if="!isOutgoing" color="grey-3" text-color="primary" size="32px">{{ avatar }}</q-avatar>
    <div class="message-card q-pa-sm border-radius-4 border" :class="isOutgoing ? 'bg-blue-1' : 'bg-white'">
      <div class="row items-center message-heading">
        <div class="message-subject row no-wrap items-center">
          <q-icon v-if="!message.openedAtUtc && !opened" name="mail_outline" color="primary" size="18px">
            <q-tooltip>{{ t('pages.receivingManagement.notOpened') }}</q-tooltip>
          </q-icon>
          <span class="ellipsis text-weight-medium">{{ message.subject || t('pages.receivingManagement.noSubject') }}</span>
        </div>
        <div class="row items-center no-wrap message-actions">
          <span class="text-caption text-grey-7">{{ formatDate(message.occurredAtUtc) }}</span>
          <CommonBtn :icon="expanded ? 'expand_less' : 'expand_more'" flat :tooltip="t('pages.receivingManagement.expand')" @click="emit('toggle')" />
          <CommonBtn icon="reply" flat :tooltip="t('pages.receivingManagement.reply')" @click="emit('reply')" />
          <q-menu ref="nextMenu" no-parent-event>
            <q-list dense class="q-pa-xs">
              <q-item v-for="option in nextOptions" :key="option.id" v-close-popup clickable @click="emit('navigate', option)">
                <q-item-section><q-item-label lines="1">{{ option.subject }}</q-item-label>
                  <q-item-label caption>{{ formatDate(option.occurredAtUtc) }}</q-item-label></q-item-section>
              </q-item>
            </q-list>
          </q-menu>
        </div>
      </div>
      <div v-if="!expanded" class="q-mt-sm">
        <div class="ellipsis-2-lines summary" tabindex="0" @keydown.enter="emit('toggle')">
          {{ getMessagePreview(message, t('pages.receivingManagement.noPreview')) }}
        </div>
        <ContextMenu :items="menu" :value="message" />
      </div>
      <MailBody v-else :message-id="message.id" class="q-mt-sm" @loaded="onOpened"
        @body-pointerdown="emit('body-pointerdown')"
        @quote-selection-contextmenu="context => emit('quote-selection', context)" />
      <div v-if="message.attachments.length" class="row q-mt-sm">
        <q-chip v-for="attachment in message.attachments" :key="attachment.id" dense square icon="attach_file" class="attachment">
          <span class="ellipsis">{{ attachment.fileName }}</span>
        </q-chip>
      </div>
    </div>
    <q-avatar v-if="isOutgoing" color="primary" text-color="white" size="32px">{{ avatar }}</q-avatar>
  </article>
</template>

<script setup lang="ts">
import ContextMenu from 'src/components/contextMenu/ContextMenu.vue'
import MailBody from 'src/components/mailMessage/MailBody.vue'
import type { IMailBodySelectionContext } from 'src/components/mailMessage/mailBodyInteraction'
import { getMailThreadNeighbors, MailMessageDirection, markInboxMessageOpened, type IMailConversation, type IMailMessage } from 'src/api/mailConversation'
import { formatDate } from 'src/utils/format'
import { t } from 'src/i18n/helpers'
import { getMessageAvatarLabel, getMessagePreview } from '../mailMessagePresentation'
import { useMessageMenu } from './useMessageMenu'

const props = defineProps<{ conversation: IMailConversation, message: IMailMessage, expanded: boolean }>()
const emit = defineEmits<{
  toggle: [], reply: [], navigate: [message: IMailMessage], deleted: [], opened: [],
  'body-pointerdown': [], 'quote-selection': [context: IMailBodySelectionContext]
}>()
const avatar = computed(() => getMessageAvatarLabel(props.message))
const isOutgoing = computed(() => props.message.direction === MailMessageDirection.Outgoing)
const opened = ref(false)
const nextOptions = ref<IMailMessage[]>([])
const nextMenu = ref<{ show: () => void }>()

const menu = useMessageMenu(props.conversation, {
  toggle: () => emit('toggle'),
  reply: () => emit('reply'),
  previous: () => void onNavigate(false),
  next: () => void onNavigate(true),
  deleted: () => emit('deleted')
})

async function onOpened() {
  if (opened.value || props.message.openedAtUtc) return
  await markInboxMessageOpened(props.message.id)
  opened.value = true
  emit('opened')
}

async function onNavigate(forward: boolean) {
  const { data } = await getMailThreadNeighbors(props.message.id)
  if (forward && data.nextMessages.length > 1) {
    nextOptions.value = data.nextMessages
    await nextTick()
    nextMenu.value?.show()
    return
  }
  const target = forward ? data.nextMessages[0] : data.previousMessage
  if (target) emit('navigate', target)
}
</script>

<style scoped lang="scss">
.timeline-message, .message-heading, .message-subject, .message-actions { gap: 6px; }
.message-card { flex: 0 1 85%; min-width: 0; overflow: hidden; }
.message-subject { flex: 1 1 160px; min-width: 0; }
.message-actions { margin-left: auto; }
.summary { overflow-wrap: anywhere; }
.attachment { max-width: 100%; }
</style>
