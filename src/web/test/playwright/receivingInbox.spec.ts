import type { Locator, Page } from '@playwright/test'
import { e2eConfig } from './dev.config'
import { expect, test } from './support/fixtures'

const conversation = {
  id: 417, emailAccountId: 431, emailAccount: 'sender@example.test', conversationType: 0,
  displayTitle: 'Inbox layout fixture', lastMessageAtUtc: '2026-11-20T00:00:00Z', unreadCount: 0,
  participants: [{ id: 523, email: 'contact@example.test', displayName: 'Inbox layout fixture', tags: [] }]
}
const message = {
  id: 719, direction: 0, subject: 'Inbox layout message with a long subject to check quote truncation', previewText: 'A brief message',
  occurredAtUtc: '2026-11-20T00:00:00Z', attachments: [], isRead: true, hasThreadReplies: false,
  from: [{ email: 'contact@example.test' }], to: [{ email: 'sender@example.test' }], cc: [], hasServerCopy: true
}

async function openFixtureConversation(page: Page, withCopy = false): Promise<Locator> {
  const reply = [{ email: 'contact@example.test' }]
  const replyAll = withCopy ? [...reply, { email: 'copy@example.test' }] : reply
  await page.route(/\/mail-conversations(?:\/|\?|$)/, async route => {
    const path = new URL(route.request().url()).pathname
    const data = path.endsWith('/reply-recipients') ? { reply, replyAll }
      : path.endsWith('/content') ? { conversationMessageId: message.id, textBody: message.previewText, attachments: [] }
        : path.endsWith('/messages') ? [message] : [conversation]
    await route.fulfill({ json: { code: 200, ok: true, data, message: '' } })
  })
  await page.route('**/receiving-management/accounts', route => route.fulfill({ json: { code: 200, ok: true, data: [], message: '' } }))
  await page.goto('/receiving-management/inbox')
  await page.locator('aside').getByText(conversation.displayTitle).click()
  const card = page.locator('.timeline-message').filter({ hasText: message.subject })
  await expect(card).toBeVisible()
  return card
}

test('Inbox narrow layout preserves message actions and defaults to local deletion', async ({ authPage: page }) => {
  await page.setViewportSize({ width: 390, height: 820 })
  const card = await openFixtureConversation(page)
  const dimensions = await card.evaluate(el => ({ width: el.clientWidth, scroll: el.scrollWidth }))
  expect(dimensions.scroll).toBeLessThanOrEqual(dimensions.width + 1)
  await card.getByText(message.previewText).click({ button: 'right' })
  await page.getByText(/删除邮件|Delete message/).click()
  const dialog = page.getByRole('dialog')
  await expect(dialog.getByRole('checkbox')).not.toBeChecked()
})

async function expectEditorFillsReplyPanel(composer: Locator): Promise<number> {
  const geometry = await composer.locator('.q-editor').evaluate(editor => {
    const replyPanel = editor.closest('.reply-composer')
    const body = editor.querySelector('.q-editor__content')
    if (!replyPanel || !body) throw new Error('Reply panel and editor body must be mounted')

    const editorBox = editor.getBoundingClientRect()
    const composerBox = replyPanel.getBoundingClientRect()
    const bodyBox = body.getBoundingClientRect()
    return {
      composerHeight: composerBox.height,
      gapBelowEditor: composerBox.bottom - editorBox.bottom,
      gapBelowBody: editorBox.bottom - bodyBox.bottom
    }
  })
  expect(geometry.gapBelowEditor).toBeGreaterThanOrEqual(0)
  expect(geometry.gapBelowEditor).toBeLessThanOrEqual(20)
  expect(geometry.gapBelowBody).toBeGreaterThanOrEqual(0)
  expect(geometry.gapBelowBody).toBeLessThanOrEqual(2)
  return geometry.composerHeight
}

for (const width of [1440, 390]) {
  test(`Inbox reply fills its panel and keeps a stable height at ${width}px`, async ({ authPage: page }) => {
    await page.setViewportSize({ width, height: 820 })
    const card = await openFixtureConversation(page)
    await card.getByText('reply', { exact: true }).click()

    const composer = page.locator('.reply-composer')
    const body = composer.locator('.q-editor__content')
    const expand = composer.getByRole('button').filter({ hasText: 'keyboard_arrow_up' })
    const collapse = composer.getByRole('button').filter({ hasText: 'keyboard_arrow_down' })
    await expect(body).toBeFocused()
    await expect(composer.locator('.mail-reply-editor__send')).toBeEnabled()
    await expect(composer.locator('.q-btn-toggle')).toHaveCount(0)
    const quote = composer.locator('.reply-composer__quote')
    await expect(quote).toContainText(message.subject)
    expect(await quote.locator('.ellipsis').evaluate(el => el.scrollWidth > el.clientWidth)).toBe(true)
    const quoteBox = await quote.boundingBox()
    const subjectBox = await composer.locator('.mail-subject input').boundingBox()
    expect(quoteBox!.x + quoteBox!.width).toBeLessThan(subjectBox!.x)
    expect(subjectBox!.y).toBeLessThan(quoteBox!.y + quoteBox!.height)
    await expect(expand.locator('xpath=following-sibling::*[1]')).toHaveText('keyboard_arrow_down')
    const initialHeight = await expectEditorFillsReplyPanel(composer)
    for (const character of 'Reply') {
      await body.press(character)
      expect(await expectEditorFillsReplyPanel(composer)).toBeCloseTo(initialHeight)
    }

    await expand.click()
    await expect(expand).toBeDisabled()
    const expandedHeight = await expectEditorFillsReplyPanel(composer)
    expect(expandedHeight).toBeGreaterThan(initialHeight)
    await expect(body).toHaveText('Reply')

    await page.context().grantPermissions(['clipboard-read', 'clipboard-write'])
    const longReply = Array.from({ length: 80 }, (_, index) => `Draft line ${index + 1}`).join('\n')
    await page.evaluate(text => navigator.clipboard.writeText(text), longReply)
    await body.press('End')
    await body.press('ControlOrMeta+v')
    await expect(body).toContainText('Draft line 80')
    await expect.poll(() => body.evaluate(el => el.scrollHeight - el.clientHeight)).toBeGreaterThan(0)
    expect(await expectEditorFillsReplyPanel(composer)).toBeCloseTo(expandedHeight)

    await collapse.click()
    await expect(body).toBeHidden()
    await composer.getByText('reply', { exact: true }).click()
    await expect(expand).toBeEnabled()
    await expect(body).toContainText('Draft line 80')
    await expect(async () => {
      expect(await expectEditorFillsReplyPanel(composer)).toBeCloseTo(initialHeight)
    }).toPass({ timeout: 3000 })
  })
}

test('Inbox group reply previews each mode and can locate and remove the quote', async ({ authPage: page }) => {
  const card = await openFixtureConversation(page, true)
  await card.getByText('reply', { exact: true }).click()
  const composer = page.locator('.reply-composer')
  const toggle = composer.locator('.q-btn-toggle')
  await toggle.getByRole('button', { name: /^(回复|Reply)$/i }).hover()
  const tooltip = page.getByRole('tooltip').filter({ hasText: 'contact@example.test' })
  await expect(tooltip).toBeVisible()
  await expect(tooltip).not.toContainText('copy@example.test')
  const replyAll = toggle.getByRole('button', { name: /^(回复全部|Reply all)$/i })
  await replyAll.hover()
  await expect(page.getByRole('tooltip').filter({ hasText: 'copy@example.test' })).toContainText('contact@example.test')
  await replyAll.click()
  await expect(replyAll).toHaveAttribute('aria-pressed', 'true')

  const quote = composer.locator('.reply-composer__quote')
  await quote.locator('.ellipsis').click()
  await expect(card.getByText('expand_less', { exact: true })).toBeVisible()
  await quote.getByRole('button', { name: /取消引用|Remove quote/i }).click()
  await expect(quote).toHaveCount(0)
  await expect(replyAll).toHaveAttribute('aria-pressed', 'true')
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
