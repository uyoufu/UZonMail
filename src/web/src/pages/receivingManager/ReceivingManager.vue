<template>
  <PageContainer>
    <div ref="inboxPanel" class="full-height inbox-panel" :class="{ compact: isCompact, 'compact-conversation': isCompact && mobileView === 'conversation' }">
    <q-splitter :disable="isCompact" v-model="splitterSize" unit="%" :limits="[22, 50]" class="full-height">
      <template #before>
        <ReceivingConversationList v-model:selected-account-id="selectedAccountId" v-model:filter="filter" v-model:unread-only="unreadOnly"
          :accounts="accounts" :conversations="conversations" :selected-conversation-id="selectedConversation?.id"
          :is-loading="isLoadingConversations" :is-syncing="isSyncing" @select="onConversationSelect" @sync="onSync" :addresses="addresses"
          :has-more-addresses="hasMoreAddresses" :has-more-conversations="hasMoreConversations"
          @compose="onCompose" @more-addresses="loadAddresses(true)" @more-conversations="loadConversations(true)" @tags-saved="onTagsSaved" />
      </template>
      <template #after>
        <ConversationTimeline :conversation="selectedConversation" :messages="messages" :is-loading-messages="isLoadingMessages"
          :is-loading-older-messages="isLoadingOlderMessages" :has-older-messages="hasOlderMessages" :is-compact="isCompact" @back="mobileView = 'list'"
          @message-sent="onMessageSent" @request-older-messages="onLoadOlderMessages" @message-loaded="onTimelineMessageLoaded" @tags-saved="onTagsSaved" @message-deleted="onMessageDeleted" />
      </template>
    </q-splitter>
    </div>
  </PageContainer>
</template>

<script setup lang="ts">
import { searchInboxAddresses, type IInboxAddress } from 'src/api/mailConversation'
import { showComponentDialog } from 'src/utils/dialog'
import NewInboxMessageDialog from './components/NewInboxMessageDialog.vue'
import PageContainer from 'src/components/pageContainer/PageContainer.vue'
import ConversationTimeline from './components/conversationTimeline/ConversationTimeline.vue'
import ReceivingConversationList from './components/ReceivingConversationList.vue'
import { getMailConversations, getReceivingAccounts, markMailConversationRead, synchronizeReceivingAccount, type IMailConversation, type IMailMessage, type IReceivingAccount } from 'src/api/mailConversation'
import { notifyError, notifySuccess } from 'src/utils/dialog'
import { useI18n } from 'vue-i18n'
import { restoreReceivingAccountSelection, saveReceivingAccountSelection } from './receivingAccountPreference'
import { useConversationMessageHistory } from './compositions/useConversationMessageHistory'

const { t } = useI18n()
const inboxPanel = ref<HTMLElement>()
const isCompact = ref(false)
const resizeObserver = new ResizeObserver(entries => { isCompact.value = (entries[0]?.contentRect.width ?? 0) < 720 })
onMounted(() => { if (inboxPanel.value) resizeObserver.observe(inboxPanel.value) })
onBeforeUnmount(() => resizeObserver.disconnect())
const splitterSize = ref(32)
const mobileView = ref<'list' | 'conversation'>('list')
const accounts = ref<IReceivingAccount[]>([])
const selectedAccountId = ref<number>()
const conversations = ref<IMailConversation[]>([])
const selectedConversation = ref<IMailConversation>()
const filter = ref('')
const unreadOnly = ref(false)
const isLoadingConversations = ref(false)
const isSyncing = ref(false)
let conversationLoadSequence = 0
let listSequence = 0
let addressSequence = 0
const addresses = ref<IInboxAddress[]>([])
const hasMoreAddresses = ref(false)
const hasMoreConversations = ref(false)

async function loadAddresses(append = false) {
  const sequence = ++addressSequence
  const query = filter.value?.trim()
  if (!append) {
    addresses.value = []
    hasMoreAddresses.value = false
  }
  if (!query) return
  const { data } = await searchInboxAddresses(query, append ? addresses.value.length : 0)
  if (sequence !== addressSequence) return
  addresses.value = append ? [...addresses.value, ...data] : data
  hasMoreAddresses.value = data.length === 25
}

async function onCompose(address: IInboxAddress) {
  const result = await showComponentDialog<number>(NewInboxMessageDialog, { address, preferredSender: selectedAccountId.value })
  if (!result.ok) return
  const [conversation] = (await getMailConversations({ conversationId: result.data, limit: 1 })).data
  if (conversation) await onConversationSelect(conversation)
  await loadConversations()
}
const {
  messages,
  isLoadingInitialMessages: isLoadingMessages,
  isLoadingOlderMessages,
  hasOlderMessages,
  loadLatestMessages,
  loadOlderMessages,
  mergeMessage,
  refreshLatestMessages,
  clearMessageHistory
} = useConversationMessageHistory()

async function loadConversations(append = false) {
  const sequence = ++listSequence
  const cursor = append ? conversations.value.at(-1) : undefined
  isLoadingConversations.value = true
  try {
    const { data } = await getMailConversations({
      emailAccountId: selectedAccountId.value,
      filter: filter.value?.trim() || undefined,
      unreadOnly: unreadOnly.value,
      beforeAtUtc: cursor?.lastMessageAtUtc,
      beforeId: cursor?.id,
      limit: 50
    })
    if (sequence !== listSequence) return
    conversations.value = append ? [...conversations.value, ...data] : data
    hasMoreConversations.value = data.length === 50
    const refreshed = data.find(value => value.id === selectedConversation.value?.id)
    if (refreshed) selectedConversation.value = refreshed
  } finally {
    if (sequence === listSequence) isLoadingConversations.value = false
  }
}

async function onConversationSelect(conversation: IMailConversation) {
  const currentLoadSequence = ++conversationLoadSequence
  mobileView.value = 'conversation'
  selectedConversation.value = conversation
  await loadLatestMessages(conversation.id)
  if (currentLoadSequence !== conversationLoadSequence) return
  if (conversation.unreadCount) {
    conversation.unreadCount = 0
    void markMailConversationRead(conversation.id)
  }
}

async function onSync() {
  const receivingAccounts = selectedAccountId.value
    ? accounts.value.filter(account => account.emailAccountId === selectedAccountId.value && account.isSupported)
    : accounts.value.filter(account => account.isSupported)
  if (receivingAccounts.length === 0) {
    notifyError(t('pages.receivingManagement.configurationRequired'))
    return
  }

  isSyncing.value = true
  try {
    const syncResults = await Promise.allSettled(receivingAccounts.map(account => synchronizeReceivingAccount(account.receivingAccountId)))
    const hasFailure = syncResults.some(result => result.status === 'rejected')
    await loadConversations()
    if (hasFailure) notifyError(t('pages.receivingManagement.syncFailed'))
    else notifySuccess(t('pages.receivingManagement.syncComplete'))
  } finally {
    isSyncing.value = false
  }
}

async function onMessageSent() {
  if (!selectedConversation.value) return
  await refreshLatestMessages(selectedConversation.value.id)
  await loadConversations()
}

/** Loads another history page when the virtual timeline reaches its top threshold. */
async function onLoadOlderMessages(): Promise<void> {
  if (!selectedConversation.value) return
  await loadOlderMessages(selectedConversation.value.id)
}

function onTimelineMessageLoaded(message: IMailMessage) {
  mergeMessage(message)
}

async function onTagsSaved() {
  await Promise.all([loadConversations(), loadAddresses()])
}

async function onMessageDeleted(conversationId: number) {
  if (selectedConversation.value?.id === conversationId) {
    await loadLatestMessages(conversationId)
    if (selectedConversation.value?.id === conversationId && !messages.value.length) {
      selectedConversation.value = undefined
      clearMessageHistory()
      mobileView.value = 'list'
    }
  }
  await loadConversations()
}

watch(selectedAccountId, saveReceivingAccountSelection)
watch(filter, () => void loadAddresses())
watch([selectedAccountId, filter, unreadOnly], () => void loadConversations())

onMounted(async () => {
  accounts.value = (await getReceivingAccounts()).data
  selectedAccountId.value = restoreReceivingAccountSelection(accounts.value)
  if (!selectedAccountId.value) await loadConversations()
})
</script>

<style scoped lang="scss">
.inbox-panel { min-width: 0; overflow: hidden; }
.inbox-panel :deep(.q-splitter__panel) { min-width: 0; overflow: hidden; }
.compact :deep(.q-splitter__separator),
.compact:not(.compact-conversation) :deep(.q-splitter__after),
.compact-conversation :deep(.q-splitter__before) { display: none; }
.compact :deep(.q-splitter__panel) { flex: 1 1 100%; }
</style>
