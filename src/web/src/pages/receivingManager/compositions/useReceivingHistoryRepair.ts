import { synchronizeReceivingAccount } from 'src/api/mailConversation'
import { t } from 'src/i18n/helpers'
import { notifyError } from 'src/utils/dialog'

/** Checks any one account once per inbox visit and lets failed checks be retried. */
export function useReceivingHistoryRepair() {
  const running = shallowRef(new Map<number, AbortController>())
  const completed = shallowRef(new Set<number>())

  onUnmounted(() => {
    for (const controller of running.value.values()) controller.abort()
  })

  function isChecking(accountId: number): boolean {
    return running.value.has(accountId)
  }

  function canCheck(accountId: number): boolean {
    return !isChecking(accountId) && !completed.value.has(accountId)
  }

  async function checkHistory(accountId: number): Promise<boolean> {
    if (!canCheck(accountId)) return false
    const controller = new AbortController()
    running.value = new Map(running.value).set(accountId, controller)
    try {
      await synchronizeReceivingAccount(accountId, controller.signal)
      if (controller.signal.aborted) return false
      completed.value = new Set(completed.value).add(accountId)
      return true
    } catch {
      if (!controller.signal.aborted) notifyError(t('pages.receivingManagement.serverHistoryFailed'))
      return false
    } finally {
      const remaining = new Map(running.value)
      remaining.delete(accountId)
      running.value = remaining
    }
  }

  return { isChecking, canCheck, checkHistory }
}
