import { httpClient } from 'src/api/base/httpClient'

export enum MailConversationType { Direct, Group }
export enum MailMessageDirection { Incoming, Outgoing }
export enum MailReplyMode { Reply, ReplyAll }

export const MailTagDisplayMode = { Name: 0, Icon: 1, IconAndName: 2 } as const
export type MailTagDisplayMode = typeof MailTagDisplayMode[keyof typeof MailTagDisplayMode]
export interface IMailTagDefinition { name: string, color: string, icon?: string, displayMode: MailTagDisplayMode }
export interface IMailTag extends IMailTagDefinition { id: number }
export interface IMailTagSelectionItem { id?: number, definition?: IMailTagDefinition }
export interface IInboxAddress { email: string, name?: string, contactId?: number, tags: IMailTag[] }
export interface IInboxSender { id: number, email: string, name?: string }

export function searchInboxAddresses (filter: string, skip: number) {
  return httpClient.get<IInboxAddress[]>('/mail-conversations/addresses', { params: { filter, skip } })
}
export function getInboxSenders () {
  return httpClient.get<IInboxSender[]>('/mail-conversations/senders')
}
export function sendNewInboxMessage (data: { requestId: string, emailAccountId: number, recipient: string, subject: string, htmlBody: string }) {
  return httpClient.post<{ conversationId: number }>('/mail-conversations/messages/new', { data })
}
export function markInboxMessageOpened (messageId: number) {
  return httpClient.post('/mail-conversations/messages/' + messageId + '/opened')
}
export function deleteInboxMessage (messageId: number, deleteOnServer: boolean) {
  return httpClient.delete('/mail-conversations/messages/' + messageId, { params: { deleteOnServer } })
}
export function saveContactTagSelection (contactId: number, tags: IMailTagSelectionItem[]) {
  return httpClient.put<IMailTag[]>('/mail-tags/contacts/' + contactId + '/selection', { data: { tags } })
}
/** Saves the category's tag assignments using the shared mail tag library. */
export function saveCategoryTagSelection(categoryId: number, tags: IMailTagSelectionItem[]) {
  return httpClient.put<IMailTag[]>(`/mail-tags/categories/${categoryId}/selection`, { data: { tags } })
}
export interface IMailContact { id: number, email: string, displayName?: string, tags: IMailTag[] }
export interface IReceivingAccount { emailAccountId: number, receivingAccountId: number, email: string, name?: string, protocol: number, status: number, lastSuccessfulSyncAtUtc?: string, lastError?: string, isSupported: boolean }
export interface IMailConversation { id: number, emailAccountId: number, emailAccount: string, conversationType: MailConversationType, displayTitle: string, lastMessageAtUtc: string, lastMessagePreview?: string, unreadCount: number, participants: IMailContact[], customTitle?: string, remark?: string, priority?: number, isPinned?: boolean, isMuted?: boolean, isManuallyUnread?: boolean, categoryId?: number }
export interface IMailAddress { email: string, displayName?: string }
export interface IMailReplyRecipients { reply: IMailAddress[], replyAll: IMailAddress[] }
export interface IMailAttachment { id: number, fileName: string, contentType: string, size?: number, isOutgoingFileUsage: boolean }
export interface IMailMessage { id: number, direction: MailMessageDirection, subject?: string, previewText?: string, occurredAtUtc: string, isRead: boolean, openedAtUtc?: string, hasServerCopy?: boolean, replyToMessageId?: number, hasThreadReplies: boolean, sendingStatus?: number, from: IMailAddress[], to: IMailAddress[], cc: IMailAddress[], attachments: IMailAttachment[] }
export interface IMailContent { conversationMessageId: number, htmlBody?: string, textBody?: string, attachments: IMailAttachment[] }
export interface IMailMessagePageQuery { beforeAtUtc?: string, beforeId?: number, afterAtUtc?: string, afterId?: number, limit?: number }
export interface IMailThreadNeighbors { previousMessage?: IMailMessage, nextMessages: IMailMessage[] }
export interface IMailDeliveryHop { receivedHeader: string, ipAddresses: string[] }
export interface IMailMessageMetadata {
  conversationMessageId: number
  direction: MailMessageDirection
  subject?: string
  from: IMailAddress[]
  sender: IMailAddress[]
  replyTo: IMailAddress[]
  to: IMailAddress[]
  cc: IMailAddress[]
  sentAtUtc?: string
  receivedAtUtc?: string
  size?: number
  senderTimeZoneOffset?: string
  internetMessageId?: string
  inReplyToMessageIds: string[]
  referenceMessageIds: string[]
  deliveryHops: IMailDeliveryHop[]
}
export interface ISendMailRequest { replyToMessageId?: number, replyMode: MailReplyMode, subject: string, htmlBody: string, attachmentFileUsageIds: number[] }

export function getReceivingAccounts () { return httpClient.get<IReceivingAccount[]>('/receiving-management/accounts') }
/** Synchronizes new messages, or checks the account's available IMAP history for missing mail. */
export function synchronizeReceivingAccount(receivingAccountId: number, historySignal?: AbortSignal) {
  return httpClient.post(`/receiving-management/accounts/${receivingAccountId}/sync`, historySignal
    ? { params: { includeHistory: true }, signal: historySignal, stopNotifyError: true }
    : undefined)
}
export function getMailConversations (params: { conversationId?: number, emailAccountId?: number, tagId?: number, unreadOnly?: boolean, filter?: string, categoryId?: number, beforeAtUtc?: string, beforeId?: number, beforePinned?: boolean, beforePriority?: number, limit?: number }) { return httpClient.get<IMailConversation[]>('/mail-conversations', { params }) }
/** Gets a chronological page of conversation messages, optionally before an exclusive cursor. */
export function getMailMessages (conversationId: number, params: IMailMessagePageQuery = {}) { return httpClient.get<IMailMessage[]>(`/mail-conversations/${conversationId}/messages`, { params }) }
export interface IMailConversationCategoryChoice { id: number, name: string, hasUnread: boolean }
export interface IMailConversationCategory extends IMailConversationCategoryChoice {
  remark?: string
  priority: number
  isPinned: boolean
  isMuted: boolean
  isManuallyUnread: boolean
  tags: IMailTag[]
}
export type IMailConversationPreferences = Partial<Pick<IMailConversation, 'customTitle' | 'remark' | 'priority' | 'isPinned' | 'isMuted' | 'isManuallyUnread'>>
export type IMailConversationCategoryPreferences = Partial<Pick<IMailConversationCategory,
  'name' | 'remark' | 'priority' | 'isPinned' | 'isMuted' | 'isManuallyUnread'>>
export function updateConversationPreferences(id: number, data: IMailConversationPreferences) {
  return httpClient.patch<boolean>('/mail-conversations/' + id + '/preferences', { data })
}
export function getConversationCategories(params: { emailAccountId?: number, filter?: string, unreadOnly?: boolean }) {
  return httpClient.get<IMailConversationCategory[]>('/mail-conversations/categories', { params })
}
export function getConversationCategoryChoices() {
  return httpClient.get<IMailConversationCategoryChoice[]>('/mail-conversations/category-choices')
}
/** Applies the supplied category preferences; omitted fields keep their saved values. */
export function updateConversationCategoryPreferences(id: number, data: IMailConversationCategoryPreferences) {
  return httpClient.patch<boolean>(`/mail-conversations/categories/${id}/preferences`, { data })
}
export function moveConversation(id: number, data: { categoryId?: number, name?: string }) {
  return httpClient.put<boolean>('/mail-conversations/' + id + '/category', { data })
}
export function getMailAttachment(messageId: number, attachment: IMailAttachment) {
  return httpClient.get<Blob>('/mail-conversations/messages/' + messageId + '/attachments/' + attachment.id, {
    params: { outgoing: attachment.isOutgoingFileUsage }, responseType: 'blob'
  })
}
export function getMailMessageContext(conversationId: number, messageId: number) {
  return httpClient.get<{ messages: IMailMessage[], hasOlder: boolean, hasNewer: boolean } | null>(
    '/mail-conversations/' + conversationId + '/messages/' + messageId + '/context'
  )
}
/** Loads the full message. Reading panes can display failures inline. */
export function getMailContent(messageId: number, stopNotifyError = false) {
  return httpClient.get<IMailContent>(`/mail-conversations/messages/${messageId}/content`, { stopNotifyError })
}
export function getMailThreadNeighbors (messageId: number) { return httpClient.get<IMailThreadNeighbors>(`/mail-conversations/messages/${messageId}/thread-neighbors`) }
export function getMailMessageMetadata (messageId: number) { return httpClient.get<IMailMessageMetadata>(`/mail-conversations/messages/${messageId}/metadata`) }
/** Loads the server-calculated addresses for both modes of a specific inbox reply. */
export function getMailReplyRecipients(conversationId: number, messageId: number, signal: AbortSignal) {
  return httpClient.get<IMailReplyRecipients>(`/mail-conversations/${conversationId}/messages/${messageId}/reply-recipients`, {
    signal, stopNotifyError: true, timeout: 10000
  })
}
export function markMailConversationRead (conversationId: number) { return httpClient.post(`/mail-conversations/${conversationId}/read`) }
export function sendMailConversationMessage (conversationId: number, request: ISendMailRequest) { return httpClient.post(`/mail-conversations/${conversationId}/messages`, { data: request }) }
export function getMailTags () { return httpClient.get<IMailTag[]>('/mail-tags') }
export function createMailTag (name: string, color: string) { return httpClient.post<IMailTag>('/mail-tags', { data: { name, color } }) }
export function setMailContactTags (contactId: number, tagIds: number[]) { return httpClient.put(`/mail-tags/contacts/${contactId}`, { data: { tagIds } }) }
