import {
  updateConversationCategoryPreferences,
  type IMailConversationCategory,
  type IMailConversationCategoryPreferences
} from 'src/api/mailConversation'
import type { IContextMenuItem } from 'src/components/contextMenu/types'
import { showComponentDialog } from 'src/utils/dialog'
import TagManagerDialog from './TagManagerDialog.vue'
import { editConversationText, receivingLabel as label, useConversationPreferenceMenu } from './useConversationPreferenceMenu'

/** Supplies the category row menu and the actions shared with its inline controls. */
export function useConversationCategoryMenu(onSaved: () => void) {
  async function save(row: IMailConversationCategory, preferences: IMailConversationCategoryPreferences) {
    await updateConversationCategoryPreferences(row.id, preferences)
    onSaved()
  }

  const { menu: preferences, editRemark } = useConversationPreferenceMenu<IMailConversationCategory>(save)

  async function onRename(row: IMailConversationCategory) {
    const name = await editConversationText(label('renameCategory'), row.name, 100, false, true)
    if (name !== undefined) await save(row, { name })
  }

  async function onManageTags({ id, name, tags }: IMailConversationCategory) {
    const result = await showComponentDialog(TagManagerDialog, { target: { id, name, tags, isCategory: true } })
    if (result.ok) onSaved()
  }

  const menu = computed<IContextMenuItem<IMailConversationCategory>[]>(() => [
    { name: 'rename', icon: 'edit', label: label('renameCategory'), closeOnClick: true, onClick: onRename },
    ...preferences.value,
    { name: 'manageTags', icon: 'label', label: label('addTag'), closeOnClick: true, onClick: onManageTags }
  ])

  async function clearManualUnread(row: IMailConversationCategory) {
    if (row.isManuallyUnread) await save(row, { isManuallyUnread: false })
  }

  return { menu, editRemark, clearManualUnread }
}
