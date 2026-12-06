const KeyPrefix = 'receiving-manager.view.'

export interface ReceivingViewState {
  accountId?: number
  categoryId?: number
  conversationId?: number
  filter: string
  unreadOnly: boolean
  mobileView: 'list' | 'conversation'
  expandedIds: number[]
  anchorId?: number
}

export function positiveId(value: unknown): number | undefined {
  if (typeof value !== 'string' && typeof value !== 'number') return
  if (!/^[1-9]\d*$/.test(String(value))) return
  const id = Number(value)
  return Number.isSafeInteger(id) ? id : undefined
}

export function readReceivingView(userId: string): ReceivingViewState | undefined {
  const stored = sessionStorage.getItem(KeyPrefix + userId)
  if (!stored) return
  try {
    const value: Partial<ReceivingViewState> = JSON.parse(stored)
    return {
      accountId: positiveId(value.accountId), categoryId: positiveId(value.categoryId),
      conversationId: positiveId(value.conversationId), anchorId: positiveId(value.anchorId),
      filter: typeof value.filter === 'string' ? value.filter : '', unreadOnly: value.unreadOnly === true,
      mobileView: value.mobileView === 'conversation' ? 'conversation' : 'list',
      expandedIds: Array.isArray(value.expandedIds) ? value.expandedIds.filter(id => positiveId(id) !== undefined) : []
    }
  } catch {
    sessionStorage.removeItem(KeyPrefix + userId)
  }
}

export function saveReceivingView(userId: string, state: ReceivingViewState) {
  sessionStorage.setItem(KeyPrefix + userId, JSON.stringify(state))
}
