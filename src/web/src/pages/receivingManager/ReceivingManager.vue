<template>
  <PageContainer>
    <div ref="inboxPanel" class="full-height inbox-panel" :class="{ compact: isCompact, 'compact-conversation': isCompact && mobileView === 'conversation' }">
    <q-splitter :disable="isCompact" v-model="splitterSize" unit="%" :limits="[22, 50]" class="full-height">
      <template #before>
        <ReceivingConversationList v-model:selected-account-id="selectedAccountId" v-model:filter="filter" v-model:unread-only="unreadOnly" v-model:category-id="categoryId" :categories="categories"
          :accounts="accounts" :conversations="conversations" :selected-conversation-id="selectedConversation?.id"
          :is-loading="isLoadingConversations" :is-syncing="isSyncing" @select="onConversationSelect" @sync="onSync" :addresses="addresses"
          :has-more-addresses="hasMoreAddresses" :has-more-conversations="hasMoreConversations"
          @compose="onCompose" @more-addresses="loadAddresses(true)" @more-conversations="loadConversations(true)" @tags-saved="onTagsSaved" />
      </template>
      <template #after>
        <ConversationTimeline ref="timeline" :key="timelineKey" v-model:expanded-ids="expandedIds" :focus-message-id="focusMessageId"
          :scroll-request="scrollRequest" :can-check-server-history="canCheckServerHistory" :is-checking-server-history="isCheckingServerHistory"
          :has-newer-messages="hasNewerMessages" :is-loading-newer-messages="isLoadingNewerMessages"
          @anchor-changed="anchorId = $event" @request-newer-messages="onLoadNewerMessages" :conversation="selectedConversation" :messages="messages" :is-loading-messages="isLoadingMessages"
          :is-loading-older-messages="isLoadingOlderMessages" :has-older-messages="hasOlderMessages" :is-compact="isCompact" @back="mobileView = 'list'"
          @message-sent="onMessageSent" @request-older-messages="onLoadOlderMessages" @message-loaded="onTimelineMessageLoaded" @tags-saved="onTagsSaved" @message-deleted="onMessageDeleted" />
      </template>
    </q-splitter>
    </div>
  </PageContainer>
</template>

<script setup lang="ts">
import { getConversationCategories, searchInboxAddresses, type IInboxAddress, type IMailConversationCategory } from 'src/api/mailConversation'
import { showComponentDialog } from 'src/utils/dialog'
import NewInboxMessageDialog from './components/NewInboxMessageDialog.vue'
import PageContainer from 'src/components/pageContainer/PageContainer.vue'
import ConversationTimeline from './components/conversationTimeline/ConversationTimeline.vue'
import ReceivingConversationList from './components/ReceivingConversationList.vue'
import { getMailConversations, getReceivingAccounts, markMailConversationRead, synchronizeReceivingAccount, type IMailConversation, type IMailMessage, type IReceivingAccount } from 'src/api/mailConversation'
import { notifyError, notifySuccess, notifyWarning } from 'src/utils/dialog'
import { useI18n } from 'vue-i18n'
import { restoreReceivingAccountSelection } from './receivingAccountPreference'
import { useConversationMessageHistory } from './compositions/useConversationMessageHistory'
import { useReceivingHistoryRepair } from './compositions/useReceivingHistoryRepair'

import { positiveId, readReceivingView, saveReceivingView } from './receivingViewState'
import type { LocationQuery } from 'vue-router'
import { useUserInfoStore } from 'src/stores/user'

const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const user = useUserInfoStore()
const categoryId = ref<number>()
const categories = ref<IMailConversationCategory[]>([])
const timelineKey = ref(0)
const expandedIds = ref<number[]>([])
const anchorId = ref<number>()
const focusMessageId = ref<number>()
const timeline = ref<InstanceType<typeof ConversationTimeline>>()
const scrollRequest = shallowRef<{ messageId?: number }>()
const isReady = ref(false)
let routeSequence = 0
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
  if (!query || categoryId.value !== undefined) return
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
  reloadMessageWindow,
  loadNewerMessages, hasNewerMessages, isLoadingNewerMessages,
  loadOlderMessages,
  mergeMessage,
  refreshLatestMessages,
  clearMessageHistory
} = useConversationMessageHistory()
const { isChecking, canCheck, checkHistory } = useReceivingHistoryRepair()
const timelineAccount = computed(() => accounts.value.find(account =>
  account.emailAccountId === selectedConversation.value?.emailAccountId && account.isSupported))
const canCheckServerHistory = computed(() => !!timelineAccount.value && canCheck(timelineAccount.value.receivingAccountId))
const isCheckingServerHistory = computed(() => !!timelineAccount.value && isChecking(timelineAccount.value.receivingAccountId))

async function loadConversations(append = false) {
  const sequence = ++listSequence
  const cursor = append ? conversations.value.at(-1) : undefined
  isLoadingConversations.value = true
  try {
    const scope = { emailAccountId: selectedAccountId.value, filter: filter.value?.trim() || undefined, unreadOnly: unreadOnly.value }
    const [list, groups] = await Promise.all([
      getMailConversations({
      ...scope,
      categoryId: categoryId.value,
      beforePinned: cursor?.isPinned,
      beforePriority: cursor?.priority,
      beforeAtUtc: cursor?.lastMessageAtUtc,
      beforeId: cursor?.id,
      limit: 50
      }),
      !append && categoryId.value === undefined ? getConversationCategories(scope) : Promise.resolve(undefined)
    ])
    const { data } = list
    if (sequence === listSequence && !append) categories.value = groups?.data ?? []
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
  routeSequence++
  expandedIds.value = []
  anchorId.value = undefined
  focusMessageId.value = undefined
  timelineKey.value++
  await openConversation(conversation, true)
  if ('conversationId' in route.query || 'messageId' in route.query)
    await router.replace({ name: 'ReceivingInbox', query: withoutInboxTarget(route.query) })
}

async function openConversation(conversation: IMailConversation, markRead: boolean, targetId?: number) {
  const currentLoadSequence = ++conversationLoadSequence
  mobileView.value = 'conversation'
  selectedConversation.value = conversation
  const found = await loadLatestMessages(conversation.id, targetId)
  if (currentLoadSequence !== conversationLoadSequence) return
  if (markRead && (conversation.unreadCount || conversation.isManuallyUnread)) {
    await markMailConversationRead(conversation.id)
    if (currentLoadSequence !== conversationLoadSequence) return
    conversation.unreadCount = 0
    conversation.isManuallyUnread = false
    const row = conversations.value.find(item => item.id === conversation.id)
    if (row) { row.unreadCount = 0; row.isManuallyUnread = false }
    if (unreadOnly.value) void loadConversations()
  }
  return found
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
    await refreshAfterSync(receivingAccounts.map(account => account.emailAccountId))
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

/** Reads local history first, then checks the account for missing server mail. */
async function onLoadOlderMessages(): Promise<void> {
  const conversation = selectedConversation.value
  if (!conversation || isLoadingMessages.value || isLoadingOlderMessages.value) return
  try {
    if (hasOlderMessages.value) {
      await loadOlderMessages(conversation.id)
      return
    }
    const account = timelineAccount.value
    if (account && await checkHistory(account.receivingAccountId)) {
      await refreshAfterSync([account.emailAccountId], true)
    }
  } catch {
    // The HTTP client already reports failed timeline queries. The next gesture can retry them.
  }
}

async function refreshAfterSync(accountIds: number[], preserveAnchor = false): Promise<void> {
  const conversation = selectedConversation.value
  await Promise.all([
    loadConversations(),
    conversation && accountIds.includes(conversation.emailAccountId)
      ? refreshTimeline(conversation.id, preserveAnchor)
      : undefined
  ])
}

async function refreshTimeline(conversationId: number, preserveAnchor: boolean): Promise<void> {
  const timelineVersion = timelineKey.value
  const messageId = preserveAnchor || !timeline.value?.isAtNewest() ? anchorId.value ?? messages.value[0]?.id : undefined
  const found = await reloadMessageWindow(conversationId, messageId)
  if (timelineVersion === timelineKey.value && selectedConversation.value?.id === conversationId) {
    scrollRequest.value = { messageId: found ? messageId : undefined }
  }
}

async function onLoadNewerMessages() {
  if (selectedConversation.value) await loadNewerMessages(selectedConversation.value.id)
}

function onTimelineMessageLoaded(message: IMailMessage) {
  mergeMessage(message)
}

async function onTagsSaved() {
  const id = selectedConversation.value?.id
  await Promise.all([loadConversations(), loadAddresses(), id ? refreshSelectedConversation(id) : undefined])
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

async function refreshSelectedConversation(id: number) {
  const [row] = (await getMailConversations({ conversationId: id, limit: 1 })).data
  if (row && selectedConversation.value?.id === id) selectedConversation.value = row
}

function persistView() {
  if (!isReady.value || !user.userId) return
  saveReceivingView(user.userId, {
    accountId: selectedAccountId.value, categoryId: categoryId.value,
    filter: filter.value ?? '', unreadOnly: unreadOnly.value, mobileView: mobileView.value,
    conversationId: selectedConversation.value?.id, expandedIds: expandedIds.value, anchorId: anchorId.value
  })
}

function withoutInboxTarget(query: LocationQuery) {
  const result = { ...query }
  delete result.conversationId
  delete result.messageId
  return result
}

async function onRouteTarget() {
  if (route.name !== 'ReceivingInbox' || (!('conversationId' in route.query) && !('messageId' in route.query))) return
  const sequence = ++routeSequence
  const { conversationId, messageId } = route.query
  const query = withoutInboxTarget(route.query)
  const id = positiveId(conversationId)
  const target = positiveId(messageId)
  const [row] = id ? (await getMailConversations({ conversationId: id, limit: 1 })).data : []
  if (sequence !== routeSequence || route.name !== 'ReceivingInbox') return
  if (row) {
    selectedAccountId.value = row.emailAccountId
    categoryId.value = row.categoryId ?? undefined
    filter.value = ''
    unreadOnly.value = false
    expandedIds.value = target ? [target] : []
    focusMessageId.value = target
    anchorId.value = target
    timelineKey.value++
    const found = await openConversation(row, true, target)
    if (sequence !== routeSequence) return
    if (messageId !== undefined && (!target || !found)) {
      focusMessageId.value = undefined
      anchorId.value = undefined
      expandedIds.value = []
      notifyWarning(t('pages.receivingManagement.inboxTargetUnavailable'))
    }
  } else {
    notifyWarning(t('pages.receivingManagement.inboxTargetUnavailable'))
  }
  persistView()
  await router.replace({ name: 'ReceivingInbox', query })
}

watch([filter, categoryId], () => { if (isReady.value) void loadAddresses() })
watch([selectedAccountId, filter, unreadOnly, categoryId], () => { if (isReady.value) void loadConversations() })
watch([selectedAccountId, filter, unreadOnly, categoryId, mobileView, selectedConversation, expandedIds, anchorId], persistView)
watch(() => [route.query.conversationId, route.query.messageId], () => {
  if (isReady.value) void onRouteTarget()
})

onMounted(async () => {
  accounts.value = (await getReceivingAccounts()).data
  const saved = user.userId ? readReceivingView(user.userId) : undefined
  selectedAccountId.value = saved ? saved.accountId : restoreReceivingAccountSelection(accounts.value)
  if (selectedAccountId.value && !accounts.value.some(account => account.emailAccountId === selectedAccountId.value))
    selectedAccountId.value = undefined
  if (saved) {
    categoryId.value = saved.categoryId
    filter.value = saved.filter
    unreadOnly.value = saved.unreadOnly
    if (saved.conversationId) {
      const [row] = (await getMailConversations({ conversationId: saved.conversationId, limit: 1 })).data
      if (row) {
        expandedIds.value = saved.expandedIds
        focusMessageId.value = saved.anchorId
        anchorId.value = saved.anchorId
        await openConversation(row, false, saved.anchorId)
        mobileView.value = saved.mobileView
      }
    }
  }
  isReady.value = true
  await onRouteTarget()
  persistView()
  await Promise.all([loadConversations(), loadAddresses()])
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
