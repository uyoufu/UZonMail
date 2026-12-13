import type { IMailConversationPreferences } from 'src/api/mailConversation'
import type { IContextMenuItem } from 'src/components/contextMenu/types'
import { LowCodeFieldType } from 'src/components/lowCode/types'
import { t } from 'src/i18n/helpers'
import { showDialog } from 'src/utils/dialog'

type ReceivingLabel<Key> = Key extends `pages.receivingManagement.${infer Name}` ? Name : never
export const receivingLabel = (name: ReceivingLabel<Parameters<typeof t>[0]>) => t(`pages.receivingManagement.${name}`)

export const conversationPriorities = [
  { value: 0, label: 'priorityLow', icon: 'keyboard_arrow_down', color: 'blue-8' },
  { value: 1, label: 'priorityNormal', icon: undefined, color: undefined },
  { value: 2, label: 'priorityHigh', icon: 'keyboard_arrow_up', color: 'negative' }
] as const

const normalPriority = conversationPriorities[1]

/** Returns the display settings for a saved priority, defaulting to normal. */
export function getConversationPriority(value?: number) {
  return conversationPriorities.find(priority => priority.value === value) ?? normalPriority
}

/** Opens the shared single-field editor for a list row's name or remark. */
export async function editConversationText(title: string, value: string, maxLength: number, isRemark = false, required = false) {
  const result = await showDialog<{ value: string }>({
    title,
    oneColumn: true,
    fields: [{
      name: 'value',
      label: title,
      value,
      required,
      type: isRemark ? LowCodeFieldType.textarea : LowCodeFieldType.text,
      validate: (_, input) => {
        const length = String(input ?? '').trim().length
        return {
          ok: length <= maxLength && (!required || length > 0),
          message: receivingLabel(required ? 'invalidConversationCategory' : 'conversationInputTooLong')
        }
      }
    }]
  })
  return result.ok ? String(result.data.value ?? '').trim() : undefined
}

/** Builds the actions shared by categories and conversations using the row's persistence strategy. */
export function useConversationPreferenceMenu<T extends Omit<IMailConversationPreferences, 'customTitle'>>(
  save: (row: T, changes: Omit<IMailConversationPreferences, 'customTitle'>) => Promise<void>
) {
  async function editRemark(row: T) {
    const remark = await editConversationText(receivingLabel('conversationRemark'), row.remark ?? '', 2000, true)
    if (remark !== undefined) await save(row, { remark })
  }

  async function onPriority(row: T) {
    const title = receivingLabel('conversationPriority')
    const result = await showDialog<{ priority: number }>({
      title,
      oneColumn: true,
      fields: [{
        name: 'priority', label: title, type: LowCodeFieldType.selectOne,
        mapOptions: true, emitValue: true, value: getConversationPriority(row.priority).value,
        options: conversationPriorities.map(({ label, value }) => ({ label: receivingLabel(label), value }))
      }]
    })
    if (result.ok) await save(row, { priority: Number(result.data.priority) })
  }

  const menu = computed<IContextMenuItem<T>[]>(() => [
    { name: 'remark', icon: 'sticky_note_2', label: receivingLabel('conversationRemark'), closeOnClick: true, onClick: editRemark },
    { name: 'priority', icon: 'flag', label: receivingLabel('conversationPriority'), closeOnClick: true, onClick: onPriority },
    { name: 'pin', icon: 'push_pin', label: receivingLabel('pinConversation'), vif: row => !row.isPinned, onClick: row => save(row, { isPinned: true }) },
    { name: 'unpin', icon: 'push_pin', label: receivingLabel('unpinConversation'), vif: row => !!row.isPinned, onClick: row => save(row, { isPinned: false }) },
    { name: 'mute', icon: 'notifications_off', label: receivingLabel('muteConversation'), vif: row => !row.isMuted, onClick: row => save(row, { isMuted: true }) },
    { name: 'unmute', icon: 'notifications', label: receivingLabel('unmuteConversation'), vif: row => !!row.isMuted, onClick: row => save(row, { isMuted: false }) },
    { name: 'unread', icon: 'mark_email_unread', label: receivingLabel('markConversationUnread'), onClick: row => save(row, { isManuallyUnread: true }) }
  ])
  return { menu, editRemark }
}
