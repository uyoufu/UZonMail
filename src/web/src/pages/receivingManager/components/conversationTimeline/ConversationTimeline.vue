<template>
  <main v-if="conversation" class="column full-height min-width-0 relative-position">
    <ConversationHeader :conversation="conversation" :is-compact="isCompact" :address-route="headerAddressRoute"
      @back="emit('back')" @tags-saved="emit('tags-saved')" />

    <section ref="messagePanel" class="col height-0 bg-grey-2 relative-position"
      @wheel.passive="onHistoryWheel" @touchstart.passive="onHistoryTouchStart" @touchmove.passive="onHistoryTouchMove">
      <q-virtual-scroll v-if="messages.length" ref="virtualScroll" :items="messages" class="full-height hover-scroll"
        :virtual-scroll-item-size="128" @virtual-scroll="onVirtualScroll">
        <template #before>
          <div v-if="isLoadingOlderMessages" class="q-virtual-scroll--skip row justify-center q-pa-sm">
            <q-spinner color="primary" size="24px" />
          </div>
        </template>
        <template #after>
          <CommonBtn v-if="hasNewerMessages" flat icon="expand_more" :loading="isLoadingNewerMessages"
            :label="t('pages.receivingManagement.moreRecentMessages')" @click="emit('request-newer-messages')" />
        </template>
        <template #default="{ item: message }">
          <TimelineMessage :key="message.id" :message="message"
            :expanded="expandedMessageIds.has(message.id)" :is-replying="replyComposer?.replyingMessageId === message.id"
            @toggle="onToggleMessage(message.id)"
            @reply="onStartReply(message)" @navigate="onNavigateToMessage" @body-pointerdown="quoteMenu?.hide()"
            @quote-selection="context => onMailBodyQuoteSelection(message, context)"
            @opened="emit('message-loaded', { ...message, openedAtUtc: new Date().toISOString() })"
            @deleted="onDeleteMessage(message.id)" />
        </template>
      </q-virtual-scroll>
      <div v-else-if="!isLoadingMessages" class="full-height column items-center justify-center q-pa-xl text-grey-7">
        <q-icon name="mail_outline" size="40px" class="q-mb-sm" />
        <span>{{ t('pages.receivingManagement.empty') }}</span>
      </div>
      <div v-if="isCheckingServerHistory"
        class="absolute-top row items-center justify-center q-gutter-x-sm q-pa-sm bg-grey-2" role="status">
        <q-spinner color="primary" size="20px" />
        <span>{{ t('pages.receivingManagement.checkingServerHistory') }}</span>
      </div>
      <q-inner-loading :showing="isLoadingMessages" color="primary" />
    </section>

    <ReplyComposer ref="replyComposer" :conversation="conversation" :messages="messages" @activated="quoteMenu?.hide()"
      @sent="emit('message-sent')" @view-quoted-message="onViewQuotedMessage" />
    <MailBodyQuoteMenu ref="quoteMenu" @insert-selection-quote="onInsertSelectionQuote" />
  </main>
  <div v-else class="full-height column items-center justify-center q-gutter-sm text-grey-7">
    <q-icon name="forum" size="48px" />
    <span>{{ t('pages.receivingManagement.selectConversation') }}</span>
  </div>
</template>

<script setup lang="ts">
import type { QVirtualScroll } from 'quasar'
import MailBodyQuoteMenu from 'src/components/mailMessage/MailBodyQuoteMenu.vue'
import ReplyComposer from '../ReplyComposer.vue'
import { formatMailEmailRoute } from '../mailMessagePresentation'
import type { IMailConversation, IMailMessage } from 'src/api/mailConversation'
import { useI18n } from 'vue-i18n'
import TimelineMessage from './TimelineMessage.vue'
import ConversationHeader from './ConversationHeader.vue'
import type { IMailBodySelectionContext } from 'src/components/mailMessage/mailBodyInteraction'

const props = defineProps<{
  conversation?: IMailConversation
  messages: readonly IMailMessage[]
  isLoadingMessages: boolean
  isLoadingOlderMessages: boolean
  hasOlderMessages: boolean
  canCheckServerHistory: boolean
  isCheckingServerHistory: boolean
  hasNewerMessages?: boolean
  isLoadingNewerMessages?: boolean
  focusMessageId?: number
  scrollRequest?: { messageId?: number }
  isCompact: boolean
}>()
const emit = defineEmits<{
  back: []
  'message-sent': []
  'request-older-messages': []
  'request-newer-messages': []
  'anchor-changed': [messageId: number]
  'message-loaded': [message: IMailMessage]
  'tags-saved': []
  'message-deleted': [conversationId: number]
}>()
const { t } = useI18n()
const expandedIds = defineModel<number[]>('expandedIds', { required: true })
const expandedMessageIds = computed(() => new Set(expandedIds.value))
const replyComposer = ref<InstanceType<typeof ReplyComposer>>()
const quoteMenu = ref<InstanceType<typeof MailBodyQuoteMenu>>()
const virtualScroll = ref<QVirtualScroll>()
const messagePanel = ref<HTMLElement>()
const olderHistoryAnchorMessageId = ref<number>()
const pendingVisibleMessageId = ref<number>()
const shouldScrollToNewestMessage = ref(false)
let touchStartY: number | undefined

const headerAddressRoute = computed(() => {
  const latestMessage = props.messages.at(-1)
  return latestMessage ? formatMailEmailRoute(latestMessage) : props.conversation?.emailAccount || ''
})

async function onToggleMessage(messageId: number): Promise<void> {
  quoteMenu.value?.hide()
  const expandedMessageIdsValue = new Set(expandedMessageIds.value)
  if (expandedMessageIdsValue.has(messageId)) expandedMessageIdsValue.delete(messageId)
  else expandedMessageIdsValue.add(messageId)
  expandedIds.value = [...expandedMessageIdsValue]
  await nextTick()
  virtualScroll.value?.refresh(-1)
}

function onMailBodyQuoteSelection(message: IMailMessage, context: IMailBodySelectionContext): void {
  quoteMenu.value?.showForSelection(message, context)
}

function onInsertSelectionQuote(message: IMailMessage, selectedText: string): void {
  quoteMenu.value?.hide()
  void replyComposer.value?.insertManualQuote(message, selectedText)
}

function onStartReply(message: IMailMessage): void {
  quoteMenu.value?.hide()
  void replyComposer.value?.startReply(message)
}

function onVirtualScroll(details: { index: number }): void {
  quoteMenu.value?.hide()
  const visible = props.messages[details.index]
  if (visible) emit('anchor-changed', visible.id)
}

function requestHistoryAtTop(): void {
  if (props.isLoadingMessages || props.isLoadingOlderMessages || props.isCheckingServerHistory) return
  if (!props.hasOlderMessages && !props.canCheckServerHistory) return
  const scrollElement = getScrollElement()
  if ((scrollElement?.scrollTop ?? 0) > 24) return
  if (props.hasOlderMessages) olderHistoryAnchorMessageId.value = props.messages[0]?.id
  emit('request-older-messages')
}

function getScrollElement(): HTMLElement | null | undefined {
  return messagePanel.value?.querySelector<HTMLElement>('.q-virtual-scroll')
}

/** Checks if the reader is following the newest end of a contiguous timeline. */
function isAtNewest(): boolean {
  const element = getScrollElement()
  return !props.hasNewerMessages && (!element || element.scrollHeight - element.scrollTop - element.clientHeight <= 24)
}

defineExpose({ isAtNewest })

function onHistoryWheel(event: WheelEvent): void {
  if (event.deltaY < 0 && !event.ctrlKey) requestHistoryAtTop()
}

function onHistoryTouchStart(event: TouchEvent): void {
  touchStartY = event.touches.length === 1 ? event.touches[0]?.clientY : undefined
}

function onHistoryTouchMove(event: TouchEvent): void {
  const touchY = event.touches[0]?.clientY
  if (event.touches.length !== 1 || touchStartY === undefined || touchY === undefined || touchY - touchStartY < 24) return
  requestHistoryAtTop()
  touchStartY = touchY
}

async function onViewQuotedMessage(message: IMailMessage): Promise<void> {
  await onNavigateToMessage(message)
}

function onDeleteMessage(messageId: number) {
  expandedIds.value = expandedIds.value.filter(id => id !== messageId)
  replyComposer.value?.onMessageRemoved(messageId)
  if (props.conversation) emit('message-deleted', props.conversation.id)
}

async function onNavigateToMessage(message: IMailMessage): Promise<void> {
  pendingVisibleMessageId.value = message.id
  if (!props.messages.some(value => value.id === message.id)) emit('message-loaded', message)
  await revealMessage(message.id)
}

watch(() => props.conversation?.id, () => {
  quoteMenu.value?.hide()
  olderHistoryAnchorMessageId.value = undefined
  pendingVisibleMessageId.value = undefined
  shouldScrollToNewestMessage.value = true
}, { immediate: true })

watch(() => [props.focusMessageId, props.messages, props.scrollRequest] as const,
  async ([initialFocus, , request], previous) => {
  const didRequestScroll = request !== previous[2]
  if (didRequestScroll) shouldScrollToNewestMessage.value = true
  const focusMessageId = didRequestScroll ? request?.messageId : initialFocus
  if (focusMessageId && shouldScrollToNewestMessage.value) {
    const index = props.messages.findIndex(message => message.id === focusMessageId)
    if (index >= 0) {
      shouldScrollToNewestMessage.value = false
      await nextTick()
      virtualScroll.value?.scrollTo(index, 'center-force')
      return
    }
  }
  const messageId = pendingVisibleMessageId.value
  if (messageId) void revealMessage(messageId)
  if (shouldScrollToNewestMessage.value && props.messages.length > 0) {
    void scrollToNewestMessage()
  }
}, { flush: 'post' })

watch(() => props.isLoadingOlderMessages, isLoading => {
  if (!isLoading && olderHistoryAnchorMessageId.value) {
    void restoreOlderHistoryAnchor()
  }
})

/** Restores the first visible mail after prepending an older cursor page. */
async function restoreOlderHistoryAnchor(): Promise<void> {
  const messageId = olderHistoryAnchorMessageId.value
  if (!messageId) return

  const messageIndex = props.messages.findIndex(message => message.id === messageId)
  if (messageIndex < 0) return

  await nextTick()
  virtualScroll.value?.refresh(messageIndex)
  olderHistoryAnchorMessageId.value = undefined
}

/** Expands and centers a message even when it was previously outside the virtual slice. */
async function revealMessage(messageId: number): Promise<void> {
  const messageIndex = props.messages.findIndex(message => message.id === messageId)
  if (messageIndex < 0) return

  if (!expandedMessageIds.value.has(messageId)) await onToggleMessage(messageId)
  await nextTick()
  virtualScroll.value?.scrollTo(messageIndex, 'center-force')
  pendingVisibleMessageId.value = undefined
}

/** Positions an initially loaded conversation at its most recent message. */
async function scrollToNewestMessage(): Promise<void> {
  await nextTick()
  virtualScroll.value?.scrollTo(props.messages.length - 1, 'end-force')
  shouldScrollToNewestMessage.value = false
}
</script>
