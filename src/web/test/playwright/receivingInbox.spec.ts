import { e2eConfig } from './dev.config'
import { expect, test } from './support/fixtures'

const conversation = {
  id: 417, emailAccountId: 431, emailAccount: 'sender@example.test', conversationType: 0,
  displayTitle: 'Inbox layout fixture', lastMessageAtUtc: '2026-11-20T00:00:00Z', unreadCount: 0,
  participants: [{ id: 523, email: 'contact@example.test', displayName: 'Inbox layout fixture', tags: [] }]
}
const message = {
  id: 719, direction: 0, subject: 'Inbox layout message', previewText: 'A brief message',
  occurredAtUtc: '2026-11-20T00:00:00Z', attachments: [], isRead: true, hasThreadReplies: false,
  from: [{ email: 'contact@example.test' }], to: [{ email: 'sender@example.test' }], cc: [], hasServerCopy: true
}

test('Inbox narrow layout preserves message actions and defaults to local deletion', async ({ authPage: page }) => {
  await page.setViewportSize({ width: 390, height: 820 })
  await page.route(/\/mail-conversations(?:\/|\?|$)/, async route => {
    const path = new URL(route.request().url()).pathname
    const data = path.endsWith('/messages') ? [message] : [conversation]
    await route.fulfill({ json: { code: 200, ok: true, data, message: '' } })
  })
  await page.route('**/receiving-management/accounts', route => route.fulfill({ json: { code: 200, ok: true, data: [], message: '' } }))
  await page.goto('/receiving-management/inbox')
  await page.locator('aside').getByText(conversation.displayTitle).click()
  const card = page.locator('.timeline-message').filter({ hasText: message.subject })
  await expect(card).toBeVisible()
  const dimensions = await card.evaluate(el => ({ width: el.clientWidth, scroll: el.scrollWidth }))
  expect(dimensions.scroll).toBeLessThanOrEqual(dimensions.width + 1)
  await card.getByText(message.previewText).click({ button: 'right' })
  await page.getByText(/删除邮件|Delete message/).click()
  const dialog = page.getByRole('dialog')
  await expect(dialog.getByRole('checkbox')).not.toBeChecked()
})

test('New Inbox mail applies template variables only after confirmation', async ({ authPage: page }) => {
  await page.route(/\/mail-conversations(?:\/|\?|$)/, async route => {
    const path = new URL(route.request().url()).pathname
    const data = path.endsWith('/addresses') ? [{ email: 'new@example.test', tags: [] }]
      : path.endsWith('/senders') ? [{ id: 431, email: 'sender@example.test' }] : []
    await route.fulfill({ json: { code: 200, ok: true, data, message: '' } })
  })
  await page.route(/\/email-template\//, async route => {
    const data = route.request().method() === 'GET' ? [{ id: 1, name: 'Welcome template' }]
      : { content: '<p>Hello {{who}}!</p>', variables: ['who'], values: {} }
    await route.fulfill({ json: { code: 200, ok: true, data, message: '' } })
  })
  await page.route('**/receiving-management/accounts', route => route.fulfill({ json: { code: 200, ok: true, data: [], message: '' } }))
  await page.goto('/receiving-management/inbox')
  await page.locator('aside').getByRole('textbox').fill('new@example.test')
  await page.locator('aside').getByText('new@example.test', { exact: true }).click()
  const composer = page.getByRole('dialog').filter({ has: page.locator('.q-editor') })
  const editor = composer.locator('.q-editor__content')
  await composer.getByText('article', { exact: true }).click()
  const template = page.getByRole('dialog').filter({ hasText: 'Welcome template' })
  await template.getByText('Welcome template').click()
  await template.getByRole('textbox', { name: 'who' }).fill('Inbox')
  await expect(editor).toBeEmpty()
  await template.getByRole('button', { name: /应用模板|Apply template/ }).click()
  await expect(editor).toContainText('Hello Inbox!')
})

test('Inbox search APIs return paginated data for the signed-in user', async ({ request, authSession }) => {
  const params = new URLSearchParams({ filter: 'example.test', skip: '0' }).toString()
  const api = e2eConfig.apiUrl
  for (const path of ['mail-conversations/addresses?' + params, 'mail-conversations?limit=5', 'mail-conversations/senders', 'email-template/inbox?' + params]) {
    const response = await request.get(api + '/' + path, { headers: { Authorization: 'Bearer ' + authSession.token } })
    expect(response.ok()).toBe(true)
    expect(await response.json()).toMatchObject({ code: 200, data: expect.any(Array) })
  }
})
