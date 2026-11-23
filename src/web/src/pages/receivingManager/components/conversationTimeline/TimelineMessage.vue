<template>
  <article class="timeline-message row no-wrap items-start q-pa-sm" :class="{ 'justify-end': isOutgoing }">
    <q-avatar v-if="!isOutgoing" color="grey-3" text-color="primary" size="32px">{{ avatar }}</q-avatar>
    <div class="message-card q-pa-sm border-radius-4 border" :class="isOutgoing ? 'bg-blue-1' : 'bg-white'">
      <div class="row items-center message-heading">
        <div class="message-subject row no-wrap items-center">
          <q-icon v-if="!message.openedAtUtc && !opened" name="mail_outline" color="primary" size="18px">
            <q-tooltip>{{ t('pages.receivingManagement.notOpened') }}</q-tooltip>
          </q-icon>
          <span class="ellipsis text-weight-medium">{{ message.subject || t('pages.receivingManagement.noSubject')
          }}</span>
        </div>
        <div class="row items-center no-wrap message-actions">
          <span class="text-caption text-grey-7">{{ formatDate(message.occurredAtUtc) }}</span>
          <span v-if="isReplying" class="row" role="status" :aria-label="replyingLabel">
            <q-spinner-comment color="primary" size="2em" aria-hidden="true" />
            <q-tooltip>{{ replyingLabel }}</q-tooltip>
          </span>
          <span class="q-ml-sm"></span>
          <CommonBtn size="sm" :icon="expanded ? 'unfold_less' : 'unfold_more'" flat :tooltip="bodyToggleLabel"
            :cache-tip="false" :aria-label="bodyToggleLabel" :aria-expanded="expanded" @click="emit('toggle')" />
          <CommonBtn size="sm" icon="reply" flat :tooltip="replyLabel" :aria-label="replyLabel"
            @click="emit('reply')" />
          <CommonBtn size="sm" icon="more_vert" flat :tooltip="moreActionsLabel" :aria-label="moreActionsLabel"
            aria-haspopup="true" :aria-expanded="isActionsMenuOpen">
            <q-menu v-model="isActionsMenuOpen" @hide="nextOptions = []">
              <q-list v-if="nextOptions.length" dense class="q-pa-xs">
                <q-item clickable @click="nextOptions = []">
                  <q-item-section avatar><q-icon name="arrow_back" /></q-item-section>
                  <q-item-section>{{ moreActionsLabel }}</q-item-section>
                </q-item>
                <q-item v-for="option in nextOptions" :key="option.id" v-close-popup clickable
                  @click="emit('navigate', option)">
                  <q-item-section>
                    <q-item-label lines="1">{{ option.subject || t('pages.receivingManagement.noSubject')
                    }}</q-item-label>
                    <q-item-label caption>{{ formatDate(option.occurredAtUtc) }}</q-item-label>
                  </q-item-section>
                </q-item>
              </q-list>
              <q-list v-else dense class="q-pa-xs">
                <q-item v-for="action in menu" :key="action.name" v-close-popup="action.name !== 'next'" clickable
                  :disable="action.name === 'next' && isLoadingNext" @click="action.onClick()">
                  <q-item-section avatar><q-icon :name="action.icon" :color="action.color" /></q-item-section>
                  <q-item-section :class="action.color && 'text-' + action.color">{{ action.label }}</q-item-section>
                </q-item>
              </q-list>
            </q-menu>
          </CommonBtn>
        </div>
      </div>
      <div v-if="!expanded" class="q-mt-sm">
        <div class="ellipsis-2-lines summary" tabindex="0" @keydown.enter="emit('toggle')">
          {{ getMessagePreview(message, t('pages.receivingManagement.noPreview')) }}
        </div>
      </div>
      <MailBody v-else :message-id="message.id" class="q-mt-sm" @loaded="onOpened"
        @body-pointerdown="emit('body-pointerdown')"
        @quote-selection-contextmenu="context => emit('quote-selection', context)" />
      <div v-if="message.attachments.length" class="row q-mt-sm">
        <q-chip v-for="attachment in message.attachments" :key="attachment.id" dense square icon="attach_file"
          class="attachment">
          <span class="ellipsis">{{ attachment.fileName }}</span>
        </q-chip>
      </div>
    </div>
    <q-avatar v-if="isOutgoing" color="primary" text-color="white" size="32px">{{ avatar }}</q-avatar>
  </article>
</template>

<script setup lang="ts">
import MailBody from 'src/components/mailMessage/MailBody.vue'
import type { IMailBodySelectionContext } from 'src/components/mailMessage/mailBodyInteraction'
import { getMailThreadNeighbors, MailMessageDirection, markInboxMessageOpened, type IMailConversation, type IMailMessage } from 'src/api/mailConversation'
import { formatDate } from 'src/utils/format'
import { t } from 'src/i18n/helpers'
import { getMessageAvatarLabel, getMessagePreview } from '../mailMessagePresentation'
import { useMessageMenu } from './useMessageMenu'

const props = defineProps<{
  conversation: IMailConversation, message: IMailMessage, expanded: boolean, isReplying: boolean
}>()
const emit = defineEmits<{
  toggle: [], reply: [], navigate: [message: IMailMessage], deleted: [], opened: [],
  'body-pointerdown': [], 'quote-selection': [context: IMailBodySelectionContext]
}>()
const avatar = computed(() => getMessageAvatarLabel(props.message))
const isOutgoing = computed(() => props.message.direction === MailMessageDirection.Outgoing)
const opened = ref(false)
const nextOptions = ref<IMailMessage[]>([])
const isActionsMenuOpen = ref(false)
const isLoadingNext = ref(false)
const bodyToggleLabel = computed(() => props.expanded
  ? t('pages.receivingManagement.collapseMessage') : t('pages.receivingManagement.expand'))
const replyLabel = computed(() => t('pages.receivingManagement.reply'))
const replyingLabel = computed(() => t('pages.receivingManagement.replyingToMessage'))
const moreActionsLabel = computed(() => t('pages.receivingManagement.messageActions'))

const menu = useMessageMenu(props, {
  previous: () => onNavigate(false),
  next: () => onNavigate(true),
  deleted: () => emit('deleted')
})

async function onOpened() {
  if (opened.value || props.message.openedAtUtc) return
  await markInboxMessageOpened(props.message.id)
  opened.value = true
  emit('opened')
}

async function onNavigate(forward: boolean) {
  if (forward) isLoadingNext.value = true
  try {
    const { data } = await getMailThreadNeighbors(props.message.id)
    if (forward && !isActionsMenuOpen.value) return
    if (forward && data.nextMessages.length > 1) {
      nextOptions.value = data.nextMessages
      return
    }
    if (forward) isActionsMenuOpen.value = false
    const target = forward ? data.nextMessages[0] : data.previousMessage
    if (target) emit('navigate', target)
  } finally {
    if (forward) isLoadingNext.value = false
  }
}
</script>

<style scoped lang="scss">
.timeline-message,
.message-heading,
.message-subject {
  gap: 6px;
}

.message-card {
  flex: 0 1 85%;
  min-width: 0;
  overflow: hidden;
}

.message-subject {
  flex: 1 1 160px;
  min-width: 0;
}

.message-actions {
  margin-left: auto;
}

.summary {
  overflow-wrap: anywhere;
}

.attachment {
  max-width: 100%;
}
</style>
