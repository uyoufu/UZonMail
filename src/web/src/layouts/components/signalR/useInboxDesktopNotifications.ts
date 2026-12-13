import logger from 'loglevel'
import { t } from 'src/i18n/helpers'
import { subscribeOne } from 'src/signalR/signalR'
import { UzonMailClientMethods } from 'src/signalR/types'
import { useUserInfoStore } from 'src/stores/user'

interface InboxArrival {
  conversationId: number
  messageId: number
  title: string
  subject?: string
  count: number
}

/** Forwards owned inbox events to the desktop host and routes desktop activations. */
export function useInboxDesktopNotifications() {
  const bridge = window.chrome?.webview
  if (!bridge) return

  const router = useRouter()
  const user = useUserInfoStore()
  const activation = (event: MessageEvent<unknown>) => {
    const value = event.data
    if (typeof value !== 'object' || value === null || !('type' in value) || value.type !== 'notificationActivated'
      || !('userId' in value) || value.userId !== user.userId || !user.token
      || !('target' in value) || typeof value.target !== 'string' || !/^\/(?![/\\])/.test(value.target)) return
    const destination = router.resolve(value.target)
    if (destination.matched.length) void router.push(destination.fullPath)
  }
  onMounted(() => bridge.addEventListener('message', activation))
  onBeforeUnmount(() => bridge.removeEventListener('message', activation))

  subscribeOne(UzonMailClientMethods.inboxMailReceived, async (mail: InboxArrival) => {
    const host = bridge.hostObjects?.uzonMailNotification
    if (!host || !user.token || !user.userId) return
    const { fullPath } = router.resolve({ name: 'ReceivingInbox', query: {
      conversationId: mail.conversationId, messageId: mail.messageId
    } })
    const body = mail.count > 1
      ? t('pages.receivingManagement.inboxArrivalCount', { count: mail.count })
      : mail.subject || t('pages.receivingManagement.inboxArrival')
    try {
      await host.Show('inbox-' + mail.messageId, mail.title.slice(0, 250), body.slice(0, 1000), fullPath, user.userId)
    } catch (error) {
      logger.warn('[desktop] Could not show inbox notification', error)
    }
  })
}
