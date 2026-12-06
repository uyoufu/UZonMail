import type { IContextMenuItem } from 'src/components/contextMenu/types'
import type { IMailContact } from 'src/api/mailConversation'
import { t } from 'src/i18n/helpers'
import { showComponentDialog } from 'src/utils/dialog'
import TagManagerDialog from '../TagManagerDialog.vue'

export function useContactMenu(onSaved: () => void) {
  return computed<IContextMenuItem<IMailContact>[]>(() => [
    {
      name: 'manageTags',
      icon: 'label',
      label: t('pages.receivingManagement.addTag'),
      onClick: async (contact) => {
        const { id, displayName, email, tags } = contact
        const result = await showComponentDialog(TagManagerDialog, { target: { id, name: displayName || email, tags } })
        if (result.ok) onSaved()
      }
    }
  ])
}
