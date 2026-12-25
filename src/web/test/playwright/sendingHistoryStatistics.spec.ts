import type { WebSocketRoute } from '@playwright/test'
import { expect, test } from './support/fixtures'

for (const width of [1440, 390]) {
  test(`Sending history statistics load and update at ${width}px`, async ({ authPage: page }, testInfo) => {
    await page.setViewportSize({ width, height: 900 })
    const group = {
      id: 890001, objectId: '000000000000000000890001', subjects: 'Statistics regression',
      totalCount: 1067, sentCount: 203, successCount: 162, status: 2, sendingType: 0,
      templatesCount: 0, senderAccountCount: 6, recipientCount: 1067, ccBoxesCount: 0, bccBoxesCount: 0,
      createDate: '2026-12-24T02:50:24Z', sendStartDate: '2026-12-24T02:50:24Z'
    }
    await page.route('**/sending-group/filtered-count*', route =>
      route.fulfill({ json: { code: 200, ok: true, data: 1, message: '' } }))
    await page.route('**/sending-group/filtered-data*', route =>
      route.fulfill({ json: { code: 200, ok: true, data: [group], message: '' } }))
    let socket: WebSocketRoute | undefined
    let connected = false
    await page.routeWebSocket('**/hubs/**', route => {
      socket = route
      route.onMessage(message => {
        const payload = typeof message === 'string' ? message : message.toString()
        if (payload.includes('"protocol"')) {
          route.send('{}\u001e')
          connected = true
        }
      })
    })
    await page.goto('/send-management/history')
    const row = page.getByRole('row').filter({ has: page.getByRole('cell', { name: String(group.id), exact: true }) })
    await expect(row).toContainText('79.80%')
    await expect(row).toContainText('19.03%')
    await expect.poll(() => connected).toBe(true)
    if (!socket) throw new Error('SignalR test connection did not open')
    socket.send(JSON.stringify({ type: 1, target: 'sendingGroupProgressChanged', arguments: [{
      sendingGroupId: group.id, status: 2, total: 1067, current: 220, sentCount: 220,
      successCount: 200, subject: group.subjects, startDate: group.sendStartDate, progressType: 1
    }] }) + '\u001e')
    await expect(row).toContainText('90.91%')
    await expect(row).toContainText('20.62%')
    await row.getByText('90.91%', { exact: true }).scrollIntoViewIfNeeded()
    await expect(row.getByText('90.91%', { exact: true })).toBeVisible()
    await page.screenshot({ path: testInfo.outputPath('sending-statistics.png'), fullPage: true })
  })
}
