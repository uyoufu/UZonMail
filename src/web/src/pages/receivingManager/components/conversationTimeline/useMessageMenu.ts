import type { IMailConversation, IMailMessage } from 'src/api/mailConversation'
import MailMessageMetadataDialog from 'src/components/mailMessage/MailMessageMetadataDialog.vue'
import { t } from 'src/i18n/helpers'
import { showComponentDialog, notifySuccess } from 'src/utils/dialog'
import CreateTodoDialog from '../CreateTodoDialog.vue'
import DeleteMessageDialog from './DeleteMessageDialog.vue'

interface MessageMenuAction {
  name: string
  icon: string
  label: string
  color?: string
  visible?: boolean
  onClick: () => void | Promise<void>
}

/** Provides the available toolbar menu actions for the current message. */
export function useMessageMenu(source: { conversation: IMailConversation, message: IMailMessage }, handle: {
  previous: () => Promise<void>, next: () => Promise<void>, deleted: () => void
}) {
  return computed(() => {
    const { conversation, message } = source
    const actions: MessageMenuAction[] = [
      { name: 'previous', icon: 'arrow_upward', label: t('pages.receivingManagement.previousMessage'),
        visible: !!message.replyToMessageId, onClick: handle.previous },
      { name: 'next', icon: 'arrow_downward', label: t('pages.receivingManagement.nextMessage'),
        visible: message.hasThreadReplies, onClick: handle.next },
      { name: 'details', icon: 'info', label: t('pages.receivingManagement.mailInformation'), onClick: async () => {
        await showComponentDialog(MailMessageMetadataDialog, { messageId: message.id })
      } },
      { name: 'todo', icon: 'playlist_add', label: t('pages.receivingManagement.createTodo'), onClick: async () => {
        const result = await showComponentDialog(CreateTodoDialog, { conversation, message })
        if (result.ok) notifySuccess(t('pages.receivingManagement.todoCreated'))
      } },
      { name: 'delete', icon: 'delete', color: 'negative', label: t('pages.receivingManagement.deleteMessage'),
        onClick: async () => {
          const result = await showComponentDialog(DeleteMessageDialog, { message })
          if (result.ok) handle.deleted()
        } }
    ]
    return actions.filter(action => action.visible !== false)
  })
}
