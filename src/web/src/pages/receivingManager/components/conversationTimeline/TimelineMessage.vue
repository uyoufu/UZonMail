<template>
  <article class="timeline-message row no-wrap items-start q-pa-sm" :class="{ 'justify-end': isOutgoing }">
    <q-avatar v-if="!isOutgoing" color="grey-3" text-color="primary" size="32px">{{ avatar }}</q-avatar>
    <div class="message-card q-pa-sm border-radius-4 border" :class="isOutgoing ? 'bg-blue-1' : 'bg-white'">
      <div class="row items-center message-heading cursor-pointer" @click="emit('toggle')">
        <div class="message-subject row no-wrap items-center" role="button" tabindex="0" :aria-expanded="expanded"
          @keydown.enter.prevent="emit('toggle')" @keydown.space.prevent="emit('toggle')">
          <q-icon v-if="!message.openedAtUtc && !opened" name="mail_outline" color="primary" size="18px">
            <q-tooltip>{{ t('pages.receivingManagement.notOpened') }}</q-tooltip>
          </q-icon>
          <span class="ellipsis text-weight-medium">{{ message.subject || t('pages.receivingManagement.noSubject')
          }}</span>
        </div>
        <div class="row items-center no-wrap message-actions">
          <span class="text-caption text-grey-7">{{ formatDate(message.occurredAtUtc) }}</span>
          <span class="q-ml-sm"></span>
          <span v-if="isReplying" class="row" role="status" :aria-label="replyingLabel">
            <q-spinner-comment color="primary" size="sm" aria-hidden="true" />
            <q-tooltip>{{ replyingLabel }}</q-tooltip>
          </span>
          <CommonBtn :icon="expanded ? 'unfold_less' : 'unfold_more'" flat :tooltip="bodyToggleLabel" :cache-tip="false"
            :aria-label="bodyToggleLabel" :aria-expanded="expanded" @click.stop="emit('toggle')" />
          <CommonBtn icon="reply" flat :tooltip="replyLabel" :aria-label="replyLabel" @click.stop="emit('reply')" />
          <CommonBtn icon="more_vert" flat :tooltip="moreActionsLabel" :aria-label="moreActionsLabel"
            aria-haspopup="true" :aria-expanded="isActionsMenuOpen" @click.stop>
            <ContextMenu v-model="isActionsMenuOpen" open-on-click :items="menu" :value="message" />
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
      <div v-if="attachments.length" class="row q-mt-sm">
        <q-chip v-for="attachment in attachments" :key="attachment.id" dense square icon="attach_file"
          class="attachment" clickable :disable="downloading.has(attachment.id)" @click="onDownload(attachment)">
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
import { getMailAttachment, MailMessageDirection, markInboxMessageOpened, type IMailAttachment, type IMailContent, type IMailMessage } from 'src/api/mailConversation'
import { saveByUrl } from 'src/utils/file'
import { formatDate } from 'src/utils/format'
import { t } from 'src/i18n/helpers'
import { getMessageAvatarLabel, getMessagePreview } from '../mailMessagePresentation'
import { useMessageMenu } from './useMessageMenu'

const props = defineProps<{
  message: IMailMessage, expanded: boolean, isReplying: boolean
}>()
const emit = defineEmits<{
  toggle: [], reply: [], navigate: [message: IMailMessage], deleted: [], opened: [],
  'body-pointerdown': [], 'quote-selection': [context: IMailBodySelectionContext]
}>()
const avatar = computed(() => getMessageAvatarLabel(props.message))
const isOutgoing = computed(() => props.message.direction === MailMessageDirection.Outgoing)
const opened = ref(false)
const bodyToggleLabel = computed(() => props.expanded
  ? t('pages.receivingManagement.collapseMessage') : t('pages.receivingManagement.expand'))
const replyLabel = computed(() => t('pages.receivingManagement.reply'))
const replyingLabel = computed(() => t('pages.receivingManagement.replyingToMessage'))
const moreActionsLabel = computed(() => t('pages.receivingManagement.messageActions'))

const { menu, isActionsMenuOpen } = useMessageMenu({
  navigate: message => emit('navigate', message),
  deleted: () => emit('deleted')
})

const loadedAttachments = ref<IMailAttachment[]>()
const attachments = computed(() => loadedAttachments.value ?? props.message.attachments)
const downloading = ref(new Set<number>())

async function onDownload(attachment: IMailAttachment) {
  if (downloading.value.has(attachment.id)) return
  downloading.value.add(attachment.id)
  try {
    const { data } = await getMailAttachment(props.message.id, attachment)
    const url = URL.createObjectURL(data)
    saveByUrl(attachment.fileName, url)
    window.setTimeout(() => URL.revokeObjectURL(url), 1000)
  } catch {
    // The authenticated HTTP client displays the server error.
  } finally {
    downloading.value.delete(attachment.id)
  }
}

async function onOpened(content: IMailContent) {
  loadedAttachments.value = content.attachments
  if (opened.value || props.message.openedAtUtc) return
  await markInboxMessageOpened(props.message.id)
  opened.value = true
  emit('opened')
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
