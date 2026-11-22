import type { IMailConversation, IMailMessage } from 'src/api/mailConversation'
import type { IContextMenuItem } from 'src/components/contextMenu/types'
import MailMessageMetadataDialog from 'src/components/mailMessage/MailMessageMetadataDialog.vue'
import { t } from 'src/i18n/helpers'
import { showComponentDialog, notifySuccess } from 'src/utils/dialog'
import CreateTodoDialog from '../CreateTodoDialog.vue'
import DeleteMessageDialog from './DeleteMessageDialog.vue'

export function useMessageMenu(conversation: IMailConversation, handle: {
  toggle: () => void, reply: () => void, previous: () => void, next: () => void, deleted: () => void
}) {
  return computed<IContextMenuItem<IMailMessage>[]>(() => [
    { name: 'expand', icon: 'unfold_more', label: t('pages.receivingManagement.expand'), onClick: handle.toggle },
    { name: 'reply', icon: 'reply', label: t('pages.receivingManagement.reply'), onClick: handle.reply },
    { name: 'previous', icon: 'arrow_upward', label: t('pages.receivingManagement.previousMessage'), vif: message => !!message.replyToMessageId, onClick: handle.previous },
    { name: 'next', icon: 'arrow_downward', label: t('pages.receivingManagement.nextMessage'), vif: message => message.hasThreadReplies, onClick: handle.next },
    { name: 'details', icon: 'info', label: t('pages.receivingManagement.mailInformation'), onClick: async message => {
      await showComponentDialog(MailMessageMetadataDialog, { messageId: message.id })
    } },
    { name: 'todo', icon: 'playlist_add', label: t('pages.receivingManagement.createTodo'), onClick: async message => {
      const result = await showComponentDialog(CreateTodoDialog, { conversation, message })
      if (result.ok) notifySuccess(t('pages.receivingManagement.todoCreated'))
    } },
    { name: 'delete', icon: 'delete', color: 'negative', label: t('pages.receivingManagement.deleteMessage'), onClick: async message => {
      const result = await showComponentDialog(DeleteMessageDialog, { message })
      if (result.ok) handle.deleted()
    } }
  ])
}
