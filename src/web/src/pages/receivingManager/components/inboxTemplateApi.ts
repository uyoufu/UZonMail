import { httpClient } from 'src/api/base/httpClient'

export interface InboxTemplateContext {
  senderEmail?: string
  senderName?: string
  recipientEmail?: string
  recipientName?: string
  subject?: string
  body?: string
}

export interface InboxTemplateOption { id: number, name: string }
export interface InboxTemplateValue { value?: string, isJavaScript: boolean, failed?: boolean }
export interface InboxTemplateDetails { content: string, variables: string[], values: Record<string, InboxTemplateValue> }

export function searchInboxTemplates(filter: string, skip: number) {
  return httpClient.get<InboxTemplateOption[]>('/email-template/inbox', { params: { filter, skip } })
}

export function loadInboxTemplate(id: number, context: InboxTemplateContext, variable?: string) {
  return httpClient.post<InboxTemplateDetails>('/email-template/' + id + '/inbox-variables', { data: { context, variable } })
}
