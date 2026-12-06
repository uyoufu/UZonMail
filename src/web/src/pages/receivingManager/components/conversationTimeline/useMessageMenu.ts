import { getMailThreadNeighbors, type IMailConversation, type IMailMessage } from 'src/api/mailConversation'
import { ContextMenuIcon, type IContextMenuItem } from 'src/components/contextMenu/types'
import MailMessageMetadataDialog from 'src/components/mailMessage/MailMessageMetadataDialog.vue'
import { t } from 'src/i18n/helpers'
import { formatDate } from 'src/utils/format'
import { showComponentDialog, notifySuccess } from 'src/utils/dialog'
import CreateTodoDialog from '../CreateTodoDialog.vue'
import DeleteMessageDialog from './DeleteMessageDialog.vue'

/** 提供当前邮件的工具栏菜单、打开状态及会话导航。 */
export function useMessageMenu(source: { conversation: IMailConversation, message: IMailMessage }, handle: {
  navigate: (message: IMailMessage) => void
  deleted: () => void
}) {
  const isActionsMenuOpen = ref(false)
  const { threadOptions, pendingNext, onPrevious, onNext } = useThreadMenu(isActionsMenuOpen, handle.navigate)
  const menu = computed<IContextMenuItem<IMailMessage>[]>(() => {
    if (threadOptions.value.length) {
      return [
        { name: 'back', icon: 'arrow_back', label: t('pages.receivingManagement.messageActions'), onClick: () => {
          threadOptions.value = []
          return false
        } },
        ...threadOptions.value.map(option => ({
          name: `reply-${option.id}`,
          label: option.subject || t('pages.receivingManagement.noSubject'),
          caption: formatDate(option.occurredAtUtc),
          closeOnClick: true,
          onClick: () => handle.navigate(option)
        }))
      ]
    }

    return [
      { name: 'previous', icon: 'arrow_upward', label: t('pages.receivingManagement.previousMessage'),
        vif: message => !!message.replyToMessageId, closeOnClick: true, onClick: onPrevious },
      { name: 'next', icon: 'arrow_downward', label: t('pages.receivingManagement.nextMessage'),
        vif: message => message.hasThreadReplies, disabled: !!pendingNext.value, onClick: onNext },
      { name: 'details', icon: 'info', label: t('pages.receivingManagement.mailInformation'), closeOnClick: true, onClick: async message => {
        await showComponentDialog(MailMessageMetadataDialog, { messageId: message.id })
      } },
      { name: 'todo', icon: 'playlist_add', label: t('pages.receivingManagement.createTodo'), closeOnClick: true, onClick: async message => {
        const result = await showComponentDialog(CreateTodoDialog, { conversation: source.conversation, message })
        if (result.ok) notifySuccess(t('pages.receivingManagement.todoCreated'))
      } },
      { name: 'delete', icon: ContextMenuIcon.delete, color: 'negative', label: t('pages.receivingManagement.deleteMessage'),
        closeOnClick: true, onClick: async message => {
          const result = await showComponentDialog(DeleteMessageDialog, { message })
          if (result.ok) handle.deleted()
        } }
    ]
  })
  return { menu, isActionsMenuOpen }
}

function useThreadMenu(isOpen: Ref<boolean>, navigate: (message: IMailMessage) => void) {
  const threadOptions = ref<IMailMessage[]>([])
  const pendingNext = shallowRef<ReturnType<typeof getMailThreadNeighbors>>()

  watch(isOpen, (open) => {
    if (open) return
    threadOptions.value = []
    pendingNext.value = undefined
  }, { flush: 'sync' })

  async function onPrevious(message: IMailMessage) {
    const { data } = await getMailThreadNeighbors(message.id)
    if (data.previousMessage) navigate(data.previousMessage)
  }

  async function onNext(message: IMailMessage) {
    if (pendingNext.value) return false
    const request = getMailThreadNeighbors(message.id)
    pendingNext.value = request
    try {
      const { data } = await request
      // 菜单关闭后丢弃旧请求的结果，即使按钮已经再次打开。
      if (pendingNext.value !== request) return false
      if (data.nextMessages.length > 1) {
        threadOptions.value = data.nextMessages
        return false
      }

      isOpen.value = false
      const target = data.nextMessages[0]
      if (target) navigate(target)
      return false
    } finally {
      if (pendingNext.value === request) pendingNext.value = undefined
    }
  }

  return { threadOptions, pendingNext, onPrevious, onNext }
}
