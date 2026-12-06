import {
  getConversationCategoryChoices, moveConversation, updateConversationPreferences,
  type IMailConversation, type IMailConversationPreferences
} from 'src/api/mailConversation'
import type { IContextMenuItem } from 'src/components/contextMenu/types'
import { LowCodeFieldType } from 'src/components/lowCode/types'
import { t } from 'src/i18n/helpers'
import { showDialog } from 'src/utils/dialog'
import { useContactMenu } from './tags/useContactMenu'

type ReceivingLabel<Key> = Key extends `pages.receivingManagement.${infer Name}` ? Name : never
const label = (name: ReceivingLabel<Parameters<typeof t>[0]>) => t(`pages.receivingManagement.${name}`)
const NewCategory = -1

/** Supplies the whole-row menu and the note editor used by its inline button. */
export function useConversationMenu(onSaved: () => void) {
  const contactMenu = useContactMenu(onSaved)

  async function save(row: IMailConversation, preferences: IMailConversationPreferences) {
    await updateConversationPreferences(row.id, preferences)
    onSaved()
  }

  async function editText(row: IMailConversation, field: 'customTitle' | 'remark') {
    const heading = label(field === 'remark' ? 'conversationRemark' : 'renameConversation')
    const result = await showDialog({
      title: heading, oneColumn: true,
      fields: [{ name: 'value', label: heading, value: row[field] ?? '',
        type: field === 'remark' ? LowCodeFieldType.textarea : LowCodeFieldType.text,
        validate: (_, value) => ({
          ok: String(value ?? '').trim().length <= (field === 'remark' ? 2000 : 200),
          message: label('conversationInputTooLong')
        })
      }]
    })
    if (result.ok) await save(row, { [field]: String(result.data.value ?? '') })
  }

  async function onPriority(row: IMailConversation) {
    const title = label('conversationPriority')
    const result = await showDialog({
      title, oneColumn: true, fields: [{ name: 'priority', label: title, type: LowCodeFieldType.selectOne,
        mapOptions: true, emitValue: true, value: row.priority ?? 1,
        options: (['priorityLow', 'priorityNormal', 'priorityHigh'] as const).map((key, value) => ({ label: label(key), value }))
      }]
    })
    if (result.ok) await save(row, { priority: Number(result.data.priority) })
  }

  async function onCategory(row: IMailConversation) {
    const { data } = await getConversationCategoryChoices()
    const title = label('moveConversationCategory')
    const result = await showDialog({
      title, oneColumn: true,
      fields: [{ name: 'category', label: title, type: LowCodeFieldType.selectOne, mapOptions: true, emitValue: true,
        value: row.categoryId ?? (data.length ? undefined : NewCategory), required: true, options: [
          ...data.map(item => ({ label: item.name, value: item.id })),
          { label: label('newConversationCategory'), value: NewCategory }
        ]
      }, { name: 'name', label: label('newConversationCategory'), type: LowCodeFieldType.text, required: true,
        visible: values => values.category === NewCategory,
        validate: (_, value) => ({
          ok: String(value ?? '').trim().length > 0 && String(value ?? '').trim().length <= 100,
          message: label('invalidConversationCategory')
        })
      }]
    })
    if (!result.ok) return
    const categoryId = Number(result.data.category)
    await moveConversation(row.id, categoryId === NewCategory ? { name: String(result.data.name).trim() } : { categoryId })
    onSaved()
  }

  const menu = computed<IContextMenuItem<IMailConversation>[]>(() => [
    { name: 'rename', icon: 'edit', label: label('renameConversation'), closeOnClick: true, onClick: row => editText(row, 'customTitle') },
    { name: 'remark', icon: 'sticky_note_2', label: label('conversationRemark'), closeOnClick: true, onClick: row => editText(row, 'remark') },
    { name: 'priority', icon: 'flag', label: label('conversationPriority'), closeOnClick: true, onClick: onPriority },
    { name: 'pin', icon: 'push_pin', label: label('pinConversation'), vif: row => !row.isPinned, onClick: row => save(row, { isPinned: true }) },
    { name: 'unpin', icon: 'push_pin', label: label('unpinConversation'), vif: row => !!row.isPinned, onClick: row => save(row, { isPinned: false }) },
    { name: 'mute', icon: 'notifications_off', label: label('muteConversation'), vif: row => !row.isMuted, onClick: row => save(row, { isMuted: true }) },
    { name: 'unmute', icon: 'notifications', label: label('unmuteConversation'), vif: row => !!row.isMuted, onClick: row => save(row, { isMuted: false }) },
    { name: 'unread', icon: 'mark_email_unread', label: label('markConversationUnread'), onClick: row => save(row, { isManuallyUnread: true }) },
    { name: 'category', icon: 'folder', label: label('moveConversationCategory'), closeOnClick: true, onClick: onCategory },
    { name: 'removeCategory', icon: 'folder_off', label: label('removeConversationCategory'), vif: row => !!row.categoryId,
      onClick: async row => { await moveConversation(row.id, {}); onSaved() } },
    ...contactMenu.value.flatMap(item => [{
      name: item.name, label: item.label, icon: item.icon, closeOnClick: true, vif: (row: IMailConversation) => row.participants.length > 0,
      onClick: async (row: IMailConversation) => {
        let contact = row.participants[0]
        if (row.participants.length > 1) {
          const result = await showDialog({
            title: item.label, oneColumn: true,
            fields: [{ name: 'contact', label: item.label, type: LowCodeFieldType.selectOne, mapOptions: true, emitValue: true,
              required: true, options: row.participants.map(person => ({ label: person.displayName || person.email, value: person.id }))
            }]
          })
          if (!result.ok) return
          contact = row.participants.find(person => person.id === Number(result.data.contact))
        }
        if (contact) await item.onClick(contact, { targetValues: [contact], clearSelection: () => undefined })
      }
    }])
  ])
  return { menu, editRemark: (row: IMailConversation) => editText(row, 'remark') }
}
