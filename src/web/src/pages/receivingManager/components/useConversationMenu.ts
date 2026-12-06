import {
  getConversationCategoryChoices, moveConversation, updateConversationPreferences,
  type IMailConversation, type IMailConversationPreferences
} from 'src/api/mailConversation'
import type { IContextMenuItem } from 'src/components/contextMenu/types'
import { LowCodeFieldType } from 'src/components/lowCode/types'
import { showDialog } from 'src/utils/dialog'
import { useContactMenu } from './tags/useContactMenu'
import { editConversationText, receivingLabel as label, useConversationPreferenceMenu } from './useConversationPreferenceMenu'

const NewCategory = -1

/** Supplies the whole-row menu and the note editor used by its inline button. */
export function useConversationMenu(onSaved: () => void) {
  const contactMenu = useContactMenu(onSaved)

  async function save(row: IMailConversation, preferences: IMailConversationPreferences) {
    await updateConversationPreferences(row.id, preferences)
    onSaved()
  }

  const { menu: preferences, editRemark } = useConversationPreferenceMenu<IMailConversation>(save)

  async function onRename(row: IMailConversation) {
    const customTitle = await editConversationText(label('renameConversation'), row.customTitle ?? '', 200)
    if (customTitle !== undefined) await save(row, { customTitle })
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
    { name: 'rename', icon: 'edit', label: label('renameConversation'), closeOnClick: true, onClick: onRename },
    ...preferences.value,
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
  return { menu, editRemark }
}
