import type { Route } from '@playwright/test'
import { expect, test } from './support/fixtures'

const conversation = {
  id: 41, emailAccountId: 43, emailAccount: 'own@example.test', conversationType: 0,
  displayTitle: 'History fixture', lastMessageAtUtc: '2026-11-20T00:00:00Z', unreadCount: 0,
  participants: [{ id: 52, email: 'contact@example.test', displayName: 'History fixture', tags: [] }]
}
const account = { ...conversation, receivingAccountId: 30, email: conversation.emailAccount, isSupported: true }
const messages = Array.from({ length: 12 }, (_, index) => ({
  id: index + 1, direction: 0, subject: `History message #${index + 1}`,
  previewText: 'Message preview',
  occurredAtUtc: '2026-11-20T00:00:00Z', attachments: [], isRead: true, hasThreadReplies: false,
  from: [{ email: 'contact@example.test' }], to: [{ email: 'own@example.test' }], cc: [], hasServerCopy: true
}))

function fulfill(route: Route, data: unknown) {
  return route.fulfill({ json: { code: 200, ok: true, data, message: '' } })
}

for (const isTouch of [false, true]) {
  test(`Inbox checks server history at the top with ${isTouch ? 'touch' : 'a wheel'}`, async ({ authPage: page }) => {
    await page.setViewportSize({ width: isTouch ? 390 : 1440, height: 900 })
    const localPages: string[] = []
    let attempts = 0
    await page.route('**/receiving-management/accounts', route => fulfill(route, [account]))
    await page.route('**/receiving-management/accounts/*/sync?*', route => {
      expect(new URL(route.request().url()).searchParams.get('includeHistory')).toBe('true')
      attempts++
      if (attempts === 1) return route.fulfill({ status: 502, json: {} })
      return fulfill(route, {})
    })
    await page.route(/\/mail-conversations(?:\/|\?|$)/, route => {
      const url = new URL(route.request().url())
      if (url.pathname.endsWith('/addresses') || url.pathname.endsWith('/categories')) return fulfill(route, [])
      if (url.pathname.endsWith('/context')) {
        return fulfill(route, { messages: messages.slice(0, 5), hasOlder: false, hasNewer: !isTouch })
      }
      if (url.pathname.endsWith('/messages')) {
        const cursor = url.searchParams.get('beforeId')
        if (cursor) localPages.push(cursor)
        return fulfill(route, isTouch || cursor ? messages.slice(1, 2) : messages.slice(2))
      }
      return fulfill(route, [conversation])
    })
    await page.goto('/receiving-management/inbox')
    await page.locator('aside').getByText(conversation.displayTitle).click()
    const timeline = page.locator('.q-virtual-scroll').filter({ has: page.locator('.timeline-message') })
    await expect(timeline).toBeVisible()
    expect(attempts).toBe(0)

    async function scrollUp() {
      await timeline.evaluate(element => { element.scrollTop = 0 })
      if (isTouch) {
        await timeline.evaluate(element => {
          const start = new Touch({ identifier: 1, target: element, clientY: 80 })
          const moved = new Touch({ identifier: 1, target: element, clientY: 145 })
          element.dispatchEvent(new TouchEvent('touchstart', { bubbles: true, touches: [start] }))
          element.dispatchEvent(new TouchEvent('touchmove', { bubbles: true, touches: [moved] }))
        })
      } else {
        await timeline.hover()
        await page.mouse.wheel(0, -150)
      }
    }

    if (!isTouch) {
      await scrollUp()
      await expect.poll(() => localPages).toEqual(['3'])
      await expect(timeline.getByText('History message #2', { exact: true })).toBeVisible()
      expect(attempts).toBe(0)
    }
    await scrollUp()
    await expect(page.getByText('历史邮件补拉失败，请向上滚动重试')).toBeVisible()
    await scrollUp()
    await expect(timeline.getByText('History message #1', { exact: true })).toBeVisible()
    await scrollUp()
    expect(attempts).toBe(2)
  })
}

test('Inbox refreshes the open timeline after normal sync', async ({ authPage: page }) => {
  let synchronized = false
  await page.route('**/receiving-management/accounts', route => fulfill(route, [account]))
  await page.route('**/receiving-management/accounts/*/sync', route => {
    synchronized = true
    return fulfill(route, {})
  })
  await page.route(/\/mail-conversations(?:\/|\?|$)/, route => {
    const path = new URL(route.request().url()).pathname
    if (path.endsWith('/addresses') || path.endsWith('/categories')) return fulfill(route, [])
    if (path.endsWith('/messages')) return fulfill(route, messages.slice(0, synchronized ? 2 : 1))
    return fulfill(route, [conversation])
  })
  await page.goto('/receiving-management/inbox')
  await page.locator('aside').getByText(conversation.displayTitle).click()
  await expect(page.locator('.timeline-message').getByText('History message #1', { exact: true })).toBeVisible()
  await page.locator('aside button').filter({ has: page.getByText('sync', { exact: true }) }).click()
  await expect(page.locator('.timeline-message').getByText('History message #2', { exact: true })).toBeVisible()
})
