import type { Locator, Page } from '@playwright/test'
import { e2eConfig } from './dev.config'
import { expect, test } from './support/fixtures'

const conversation = {
  id: 417, emailAccountId: 431, emailAccount: 'sender@example.test', conversationType: 0,
  displayTitle: 'Inbox layout fixture', lastMessageAtUtc: '2026-11-20T00:00:00Z', unreadCount: 0,
  lastMessagePreview: 'A long email preview for checking how the inbox lays out a conversation as the left pane narrows.',
  participants: [{ id: 523, email: 'contact@example.test', displayName: 'Inbox layout fixture', tags: [] }]
}
const searchAddress = { email: 'a-very-long-contact-address-for-inbox-layout-testing@example.test', tags: [] }
const message = {
  id: 719, direction: 0, subject: 'Inbox layout message with a long subject to check quote truncation', previewText: 'A brief message',
  occurredAtUtc: '2026-11-20T00:00:00Z', attachments: [], isRead: true, hasThreadReplies: false,
  from: [{ email: 'contact@example.test' }], to: [{ email: 'sender@example.test' }], cc: [], hasServerCopy: true
}
const secondMessage = { ...message, id: 720, subject: 'Another inbox message', occurredAtUtc: '2026-11-20T00:01:00Z' }

async function openFixtureConversation(page: Page, withCopy = false, withThreadReplies = false): Promise<Locator> {
  const reply = [{ email: 'contact@example.test' }]
  const replyAll = withCopy ? [...reply, { email: 'copy@example.test' }] : reply
  const firstMessage = { ...message, hasThreadReplies: withThreadReplies }
  const otherReply = { ...secondMessage, id: 721, subject: 'A later thread reply' }
  await page.route(/\/mail-conversations(?:\/|\?|$)/, async route => {
    const path = new URL(route.request().url()).pathname
    const data = path.endsWith('/reply-recipients') ? { reply, replyAll }
      : path.endsWith('/thread-neighbors') ? { nextMessages: [secondMessage, otherReply] }
      : path.endsWith('/content') ? { conversationMessageId: message.id, textBody: message.previewText, attachments: [] }
        : path.endsWith('/messages') ? [firstMessage, secondMessage] : [conversation]
    await route.fulfill({ json: { code: 200, ok: true, data, message: '' } })
  })
  await page.route('**/mail-conversations/addresses?*', route => route.fulfill({ json: { code: 200, ok: true, data: [searchAddress], message: '' } }))
  await page.route('**/receiving-management/accounts', route => route.fulfill({ json: { code: 200, ok: true, data: [], message: '' } }))
  await page.goto('/receiving-management/inbox')
  await page.locator('aside').getByText(conversation.displayTitle).click()
  const card = page.locator('.timeline-message').filter({ hasText: message.subject })
  await expect(card).toBeVisible()
  return card
}

async function expectConversationListFits(pane: Locator): Promise<void> {
  const layout = await pane.evaluate((element) => {
    const bounds = element.getBoundingClientRect()
    const controls = [
      '.search-bar .q-field',
      '.search-bar .q-field__focusable-action',
      '.search-bar > button',
      '.q-btn-toggle > button:first-child',
      '.q-btn-toggle > button:last-child',
      '.conversation-item .q-item__section--side:last-child'
    ]
    const clippedControls = controls.filter(selector => {
      const rect = element.querySelector(selector)?.getBoundingClientRect()
      return !rect || rect.width === 0 || rect.left < bounds.left - 1 || rect.right > bounds.right + 1
    })
    const scroll = element.querySelector('.hover-scroll')
    return { clippedControls, horizontalOverflow: scroll ? scroll.scrollWidth - scroll.clientWidth : null }
  })
  expect(layout).toEqual({ clippedControls: [], horizontalOverflow: 0 })
}

for (const width of [1440, 800]) {
  test(`Inbox splitter keeps the conversation list visible during resizing at ${width}px`, async ({ authPage: page }) => {
    await page.setViewportSize({ width, height: 820 })
    await openFixtureConversation(page)
    const splitter = page.locator('.inbox-panel .q-splitter')
    const pane = splitter.locator('.q-splitter__before')
    const separator = splitter.locator('.q-splitter__separator')
    const search = pane.getByRole('textbox')
    await search.fill('contact')
    await expect(pane.getByText(searchAddress.email)).toBeVisible()

    const splitterBox = (await splitter.boundingBox())!
    for (const limit of [0.22, 0.5, 0.22]) {
      const separatorBox = (await separator.boundingBox())!
      const y = separatorBox.y + separatorBox.height / 2
      await page.mouse.move(separatorBox.x + separatorBox.width / 2, y)
      await page.mouse.down()
      try {
        const target = limit === 0.22 ? splitterBox.x + 8 : splitterBox.x + splitterBox.width - 8
        await page.mouse.move(target, y, { steps: 12 })
        await expect(splitter).toHaveClass(/q-splitter--active/)
        const expectedWidth = splitterBox.width * limit
        await expect.poll(async () => Math.abs((await pane.evaluate(el => el.clientWidth)) - expectedWidth)).toBeLessThanOrEqual(1)
        await expectConversationListFits(pane)
      } finally {
        await page.mouse.up()
      }
      await expect(splitter).not.toHaveClass(/q-splitter--active/)
      await expectConversationListFits(pane)
    }

    expect((await search.boundingBox())!.width).toBeGreaterThan(20)
    await search.fill('another contact')
    await pane.locator('.q-field__focusable-action').click()
    await expect(search).toBeEmpty()
  })
}

test('Inbox narrow layout preserves message actions and defaults to local deletion', async ({ authPage: page }) => {
  await page.setViewportSize({ width: 390, height: 820 })
  const card = await openFixtureConversation(page)
  const dimensions = await card.evaluate(el => ({ width: el.clientWidth, scroll: el.scrollWidth }))
  expect(dimensions.scroll).toBeLessThanOrEqual(dimensions.width + 1)
  await card.getByText(message.previewText).click({ button: 'right' })
  await expect(page.getByText(/删除邮件|Delete message/)).toHaveCount(0)
  await card.getByRole('button', { name: /更多操作|More actions/ }).click()
  await page.getByText(/删除邮件|Delete message/).click()
  const dialog = page.getByRole('dialog')
  await expect(dialog.getByRole('checkbox')).not.toBeChecked()
})

test('Inbox message actions can navigate to a selected thread reply', async ({ authPage: page }) => {
  const card = await openFixtureConversation(page, false, true)
  const moreActions = card.getByRole('button', { name: /更多操作|More actions/ })
  const menu = page.locator('.q-menu')
  const nextMessage = menu.getByRole('button', { name: /下一封|Next message/i })
  const back = menu.getByRole('button', { name: /更多操作|More actions/ })
  await moreActions.click()
  await expect(moreActions).toHaveAttribute('aria-expanded', 'true')
  await nextMessage.click()
  await back.click()
  await nextMessage.click()
  await menu.getByRole('button', { name: /^Another inbox message/ }).click()
  await expect(moreActions).toHaveAttribute('aria-expanded', 'false')
  const targetCard = page.locator('.timeline-message').filter({ hasText: secondMessage.subject })
  await expect(targetCard.getByRole('button', { name: /折叠邮件|Collapse message/ })).toHaveAttribute('aria-expanded', 'true')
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

async function pasteLongReply(page: Page, body: Locator): Promise<void> {
  await page.context().grantPermissions(['clipboard-read', 'clipboard-write'])
  const longReply = Array.from({ length: 80 }, (_, index) => `Draft line ${index + 1}`).join('\n')
  await page.evaluate(text => navigator.clipboard.writeText(text), longReply)
  await body.press('End')
  await body.press('ControlOrMeta+v')
  await expect(body).toContainText('Draft line 80')
  await expect.poll(() => body.evaluate(el => el.scrollHeight - el.clientHeight)).toBeGreaterThan(0)
}

for (const width of [1440, 390]) {
  test(`Inbox reply fills its panel and keeps a stable height at ${width}px`, async ({ authPage: page }) => {
    await page.setViewportSize({ width, height: 820 })
    const card = await openFixtureConversation(page)
    await card.getByRole('button', { name: /^(回复|Reply)$/ }).click()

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

    await pasteLongReply(page, body)
    expect(await expectEditorFillsReplyPanel(composer)).toBeCloseTo(expandedHeight)

    await collapse.click()
    await expect(expand).toBeEnabled()
    await expect(body).toContainText('Draft line 80')
    expect(await expectEditorFillsReplyPanel(composer)).toBeCloseTo(initialHeight)
    await collapse.click()
    await expect(body).toBeHidden()
    await expect(composer.getByText('Re: ' + message.subject, { exact: true })).toBeVisible()
    await expect(card.getByRole('status', { name: /正在回复此邮件|Replying to this message/ })).toBeVisible()
    await composer.getByRole('button', { name: /^(回复|Reply)$/ }).click()
    await expect(expand).toBeEnabled()
    await expect(body).toContainText('Draft line 80')
    await expect(async () => {
      expect(await expectEditorFillsReplyPanel(composer)).toBeCloseTo(initialHeight)
    }).toPass({ timeout: 3000 })
  })
}

test('Inbox group reply previews each mode and can locate and remove the quote', async ({ authPage: page }) => {
  const card = await openFixtureConversation(page, true)
  await card.getByRole('button', { name: /^(回复|Reply)$/ }).click()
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
  await expect(card.getByRole('button', { name: /折叠邮件|Collapse message/ })).toHaveAttribute('aria-expanded', 'true')
  await quote.getByRole('button', { name: /取消引用|Remove quote/i }).click()
  await expect(quote).toHaveCount(0)
  await expect(replyAll).toHaveAttribute('aria-pressed', 'true')
  const otherCard = page.locator('.timeline-message').filter({ hasText: secondMessage.subject })
  const replying = { name: /正在回复此邮件|Replying to this message/ }
  await expect(card.getByRole('status', replying)).toBeVisible()
  await otherCard.getByRole('button', { name: /^(回复|Reply)$/ }).click()
  await expect(card.getByRole('status', replying)).toHaveCount(0)
  await expect(otherCard.getByRole('status', replying)).toBeVisible()
})

async function openTemplatePicker(page: Page): Promise<{ editor: Locator, picker: Locator }> {
  await page.route(/\/mail-conversations(?:\/|\?|$)/, async route => {
    const path = new URL(route.request().url()).pathname
    const data = path.endsWith('/addresses') ? [{ email: 'new@example.test', tags: [] }]
      : path.endsWith('/senders') ? [{ id: 431, email: 'sender@example.test' }] : []
    await route.fulfill({ json: { code: 200, ok: true, data, message: '' } })
  })
  await page.route(/\/email-template\//, async route => {
    const data = route.request().method() === 'GET'
      ? [{ id: 1, name: 'Welcome template' }, { id: 2, name: 'Plain template' }]
      : route.request().url().includes('/2/')
        ? { content: '<p>Plain content</p>', variables: [], values: {} }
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
  const picker = page.getByRole('dialog').filter({ has: page.getByText('Welcome template', { exact: true }) })
  return { editor, picker }
}

async function expectTemplatePreview(page: Page, picker: Locator, name: string, text: string): Promise<void> {
  await picker.getByRole('button', { name: new RegExp(`(预览模板|Preview template) ${name}`) }).click()
  const preview = page.getByRole('dialog').filter({ has: page.locator('iframe') })
  await expect(preview.frameLocator('iframe').getByText(text)).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(preview).toHaveCount(0)
}

for (const width of [1440, 390]) {
  test(`New Inbox mail previews and applies template variables at ${width}px`, async ({ authPage: page }) => {
    await page.setViewportSize({ width, height: 820 })
    const { editor, picker } = await openTemplatePicker(page)
    const variables = picker.getByText(/模板变量|Template variables/, { exact: true })
    const apply = picker.getByRole('button', { name: /应用模板|Apply template/ })
    await expect(variables).toHaveCount(0)
    await picker.getByText('Plain template', { exact: true }).click()
    await expect(apply).toBeEnabled()
    await expect(variables).toHaveCount(0)
    await picker.getByText('Welcome template', { exact: true }).click()
    await expect(variables).toBeVisible()
    const field = picker.getByRole('textbox', { name: 'who' })
    await field.fill('Inbox')
    await expectTemplatePreview(page, picker, 'Plain template', 'Plain content')
    await expect(field).toHaveValue('Inbox')
    await expectTemplatePreview(page, picker, 'Welcome template', 'Hello Inbox!')
    await expect(editor).toBeEmpty()
    await apply.click()
    await expect(editor).toContainText('Hello Inbox!')
  })
}

test('Inbox search APIs return paginated data for the signed-in user', async ({ request, authSession }) => {
  const params = new URLSearchParams({ filter: 'example.test', skip: '0' }).toString()
  const api = e2eConfig.apiUrl
  for (const path of ['mail-conversations/addresses?' + params, 'mail-conversations?limit=5', 'mail-conversations/senders', 'email-template/inbox?' + params]) {
    const response = await request.get(api + '/' + path, { headers: { Authorization: 'Bearer ' + authSession.token } })
    expect(response.ok()).toBe(true)
    expect(await response.json()).toMatchObject({ code: 200, data: expect.any(Array) })
  }
})
