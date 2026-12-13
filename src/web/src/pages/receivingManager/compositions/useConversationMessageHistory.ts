import { getMailMessageContext, getMailMessages, type IMailMessage } from 'src/api/mailConversation'

/** The fixed number of messages loaded for the newest page and every history page. */
export const ConversationMessagePageSize = 10

const emptyMessageHistory: readonly IMailMessage[] = Object.freeze([])

/** Manages cursor-based, immutable message history for the receiving conversation timeline. */
export function useConversationMessageHistory() {
  const messages = shallowRef<readonly IMailMessage[]>(emptyMessageHistory)
  const isLoadingInitialMessages = ref(false)
  const isLoadingOlderMessages = ref(false)
  const hasOlderMessages = ref(false)
  const hasNewerMessages = ref(false)
  const isLoadingNewerMessages = ref(false)
  let activeConversationId: number | undefined
  let historyGeneration = 0
  let olderCursor: IMailMessage | undefined
  let newerCursor: IMailMessage | undefined

  /** Replaces the active history with the latest page for a newly selected conversation. */
  async function loadLatestMessages(conversationId: number, targetId?: number): Promise<boolean> {
    return loadMessageWindow(conversationId, targetId, false)
  }

  /** Reloads a contiguous window while keeping the current messages visible during the request. */
  async function reloadMessageWindow(conversationId: number, targetId?: number): Promise<boolean> {
    if (!isActiveRequest(conversationId, historyGeneration)) return false
    return loadMessageWindow(conversationId, targetId, true)
  }

  async function loadMessageWindow(conversationId: number, targetId: number | undefined, keepVisible: boolean) {
    const requestGeneration = ++historyGeneration
    activeConversationId = conversationId
    if (!keepVisible) {
      messages.value = emptyMessageHistory
      olderCursor = undefined
      newerCursor = undefined
      hasOlderMessages.value = false
      hasNewerMessages.value = false
    }
    isLoadingOlderMessages.value = false
    isLoadingInitialMessages.value = true
    isLoadingNewerMessages.value = false

    try {
      if (targetId) {
        const { data: context } = await getMailMessageContext(conversationId, targetId)
        if (!isActiveRequest(conversationId, requestGeneration)) return false
        if (context) {
          messages.value = freezeMessageHistory(context.messages)
          olderCursor = context.messages[0]
          newerCursor = context.messages.at(-1)
          hasOlderMessages.value = context.hasOlder
          hasNewerMessages.value = context.hasNewer
          return true
        }
      }
      const page = (await getMailMessages(conversationId, { limit: ConversationMessagePageSize })).data
      if (!isActiveRequest(conversationId, requestGeneration)) return false

      messages.value = freezeMessageHistory(page)
      olderCursor = page[0]
      newerCursor = page.at(-1)
      hasOlderMessages.value = page.length === ConversationMessagePageSize
      hasNewerMessages.value = false
      return !targetId
    } finally {
      if (isActiveRequest(conversationId, requestGeneration)) isLoadingInitialMessages.value = false
    }
  }

  /** Prepends the page immediately before the oldest message currently held in memory. */
  async function loadOlderMessages(conversationId: number): Promise<void> {
    if (!canLoadOlderMessages(conversationId)) return

    const oldestMessage = olderCursor
    if (!oldestMessage) {
      hasOlderMessages.value = false
      return
    }

    const requestGeneration = historyGeneration
    isLoadingOlderMessages.value = true
    try {
      const page = (await getMailMessages(conversationId, {
        beforeAtUtc: oldestMessage.occurredAtUtc,
        beforeId: oldestMessage.id,
        limit: ConversationMessagePageSize
      })).data
      if (!isActiveRequest(conversationId, requestGeneration)) return

      messages.value = freezeMessageHistory([...page, ...messages.value])
      olderCursor = page[0] ?? olderCursor
      hasOlderMessages.value = page.length === ConversationMessagePageSize
    } finally {
      if (isActiveRequest(conversationId, requestGeneration)) isLoadingOlderMessages.value = false
    }
  }

  async function loadNewerMessages(conversationId: number): Promise<void> {
    const newest = newerCursor
    if (!hasNewerMessages.value || !newest || isLoadingInitialMessages.value
      || isLoadingNewerMessages.value || activeConversationId !== conversationId) return
    const generation = historyGeneration
    isLoadingNewerMessages.value = true
    try {
      const { data } = await getMailMessages(conversationId, {
        afterAtUtc: newest.occurredAtUtc, afterId: newest.id, limit: ConversationMessagePageSize
      })
      if (!isActiveRequest(conversationId, generation)) return
      messages.value = freezeMessageHistory([...messages.value, ...data])
      newerCursor = data.at(-1) ?? newerCursor
      hasNewerMessages.value = data.length === ConversationMessagePageSize
    } finally {
      if (isActiveRequest(conversationId, generation)) isLoadingNewerMessages.value = false
    }
  }

  /** Merges a message discovered through thread navigation into the current history. */
  function mergeMessage(message: IMailMessage): void {
    if (activeConversationId === undefined) return
    messages.value = freezeMessageHistory([...messages.value, message])
  }

  /** Refreshes the newest page after sending while retaining older pages already loaded by the user. */
  async function refreshLatestMessages(conversationId: number): Promise<void> {
    const requestGeneration = historyGeneration
    const latestMessages = (await getMailMessages(conversationId, { limit: ConversationMessagePageSize })).data
    if (!isActiveRequest(conversationId, requestGeneration)) return

    if (hasNewerMessages.value || (newerCursor && latestMessages.length === ConversationMessagePageSize
      && !latestMessages.some(message => message.id === newerCursor?.id))) {
      hasNewerMessages.value = true
      await loadNewerMessages(conversationId)
      return
    }
    messages.value = freezeMessageHistory([...messages.value, ...latestMessages])
    newerCursor = latestMessages.at(-1) ?? newerCursor
    if (messages.value.length === latestMessages.length) {
      olderCursor = latestMessages[0]
      hasOlderMessages.value = latestMessages.length === ConversationMessagePageSize
    }
  }

  /** Clears state and invalidates responses that belong to the previously selected conversation. */
  function clearMessageHistory(): void {
    historyGeneration++
    activeConversationId = undefined
    olderCursor = undefined
    newerCursor = undefined
    messages.value = emptyMessageHistory
    isLoadingInitialMessages.value = false
    isLoadingOlderMessages.value = false
    hasOlderMessages.value = false
    hasNewerMessages.value = false
    isLoadingNewerMessages.value = false
  }

  /** Checks that a request still belongs to the active conversation history. */
  function isActiveRequest(conversationId: number, requestGeneration: number): boolean {
    return activeConversationId === conversationId && historyGeneration === requestGeneration
  }

  /** Checks whether loading another older page is currently meaningful. */
  function canLoadOlderMessages(conversationId: number): boolean {
    return activeConversationId === conversationId
      && hasOlderMessages.value
      && !isLoadingInitialMessages.value
      && !isLoadingOlderMessages.value
  }

  return {
    messages,
    isLoadingInitialMessages,
    isLoadingOlderMessages,
    hasOlderMessages,
    loadLatestMessages,
    reloadMessageWindow,
    loadNewerMessages,
    hasNewerMessages,
    isLoadingNewerMessages,
    loadOlderMessages,
    mergeMessage,
    refreshLatestMessages,
    clearMessageHistory
  }
}

/** Creates a sorted, de-duplicated and non-reactive message snapshot for virtual rendering. */
function freezeMessageHistory(messages: readonly IMailMessage[]): readonly IMailMessage[] {
  const messagesById = new Map(messages.map(message => [message.id, message]))
  return Object.freeze([...messagesById.values()].sort(compareMessages))
}

/** Sorts messages chronologically and resolves timestamp ties with their database IDs. */
function compareMessages(left: IMailMessage, right: IMailMessage): number {
  const occurredAtDifference = new Date(left.occurredAtUtc).getTime() - new Date(right.occurredAtUtc).getTime()
  return occurredAtDifference || left.id - right.id
}
