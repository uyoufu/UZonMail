import type { Page } from '@playwright/test'
import { expect, test } from './support/fixtures'

const conversation = {
  id: 417, emailAccountId: 431, emailAccount: 'sender@example.test', conversationType: 0,
  displayTitle: 'Project conversation', lastMessageAtUtc: '2026-11-20T00:00:00Z', unreadCount: 0,
  lastMessagePreview: 'Preview of a conversation in the project folder', participants: []
}

const assignedTag = { id: 1, name: 'Follow up', color: '#1976d2', displayMode: 0 }
const extraTag = { ...assignedTag, id: 2, name: 'Review' }
const address = { contactId: 721, email: 'contact@example.test', name: 'Test contact', tags: [assignedTag] }

interface CategoryFixture {
  id: number
  name: string
  hasUnread: boolean
  isManuallyUnread: boolean
  priority: number
  tags?: typeof assignedTag[]
}

async function mockCategoryList(page: Page, category: CategoryFixture) {
  await page.route(/\/api\/v1\/(?:mail-conversations|receiving-management)(?:\/|\?|$)/, async route => {
    const url = new URL(route.request().url())
    const { pathname } = url
    const inCategory = url.searchParams.has('categoryId')
    const keyword = url.searchParams.get('filter')?.toLowerCase() ?? ''
    const matchesCategory = category.name.toLowerCase().includes(keyword)
      || category.tags?.some(tag => tag.name.toLowerCase().includes(keyword))
    if (pathname.endsWith('/preferences')) {
      expect(pathname).toContain('/categories/')
      Object.assign(category, route.request().postDataJSON())
      category.hasUnread = category.isManuallyUnread
    }
    const data = pathname.endsWith('/accounts') ? []
      : pathname.endsWith('/categories') ? (matchesCategory ? [category] : [])
      : pathname.endsWith('/preferences') ? true
      : pathname.endsWith('/addresses') ? (address.name.toLowerCase().includes(keyword) ? [address] : [])
      : (inCategory ? matchesCategory : !keyword) ? [{ ...conversation, priority: inCategory ? 2 : 1 }] : []
    await route.fulfill({ json: { code: 200, ok: true, data, message: '' } })
  })
}

for (const width of [1440, 390]) {
  test(`Inbox category row shares conversation controls at ${width}px`, async ({ authPage: page }) => {
    await page.setViewportSize({ width, height: 820 })
    const category = { id: conversation.id, name: 'Project folder', hasUnread: true, isManuallyUnread: true, priority: 0 }
    await mockCategoryList(page, category)
    await page.goto('/receiving-management/inbox')
    const inbox = page.locator('.inbox-panel aside')
    const normal = inbox.locator('.conversation-item').filter({ hasText: conversation.displayTitle })
    const folder = inbox.locator('.conversation-item').filter({ hasText: /Project folder|Renamed folder/ })
    const folderAvatar = folder.locator('.q-avatar')
    await expect(folderAvatar).toContainText('folder')
    await expect(folderAvatar).toHaveCSS('border-radius', '50%')
    await expect(folderAvatar).toHaveCSS('background-color', await normal.locator('.q-avatar').evaluate(el => getComputedStyle(el).backgroundColor))
    await expect(normal.getByRole('img')).toHaveCount(0)
    await expect(folder.getByRole('img')).toContainText('keyboard_arrow_down')

    await folder.click({ button: 'right' })
    const menu = page.locator('.q-menu')
    for (const icon of ['edit', 'sticky_note_2', 'flag', 'push_pin', 'notifications_off', 'mark_email_unread', 'label'])
      await expect(menu.getByText(icon, { exact: true })).toBeVisible()
    await expect(menu.getByText(/^(folder|folder_off)$/)).toHaveCount(0)
    await menu.getByText(/^(重命名分类|Rename category)$/).click()
    const dialog = page.getByRole('dialog')
    await dialog.getByRole('textbox').fill('Renamed folder')
    await dialog.getByRole('button', { name: /确定|确认|Confirm|OK/ }).click()
    await expect(folder).toContainText('Renamed folder')

    await folder.click({ button: 'right' })
    await menu.getByText('flag', { exact: true }).click()
    await dialog.locator('.q-select').click()
    const priorityChoices = menu.locator('.q-item')
    await expect(priorityChoices).toHaveCount(3)
    await priorityChoices.last().click()
    await dialog.getByRole('button', { name: /确定|确认|Confirm|OK/ }).click()
    await expect(folder.getByRole('img')).toContainText('keyboard_arrow_up')

    await folder.click()
    const back = inbox.locator('.conversation-item').filter({ hasText: /返回会话列表|Back to conversations/i })
    await expect(back).toHaveCSS('border-radius', await normal.evaluate(el => getComputedStyle(el).borderRadius))
    await expect(normal.getByRole('img')).toContainText('keyboard_arrow_up')
    await expect.poll(() => category.isManuallyUnread).toBe(false)
    await back.click()
    await expect(folder).toBeVisible()
    await expect(folder.locator('.q-badge')).toHaveCount(0)
  })
}

for (const width of [1440, 390]) {
  test(`Inbox searches category names and tags at ${width}px`, async ({ authPage: page }) => {
    await page.setViewportSize({ width, height: 820 })
    const category = { id: 510, name: 'Project folder', hasUnread: false, isManuallyUnread: false, priority: 1, tags: [assignedTag] }
    await mockCategoryList(page, category)
    await page.goto('/receiving-management/inbox')
    const inbox = page.locator('.inbox-panel aside')
    const search = inbox.getByRole('textbox')
    const folder = inbox.locator('.conversation-item').filter({ has: page.getByText(category.name, { exact: true }) })
    const member = inbox.locator('.conversation-item').filter({ hasText: conversation.displayTitle })
    await expect(folder.getByRole('img')).toHaveCount(0)
    await expect(folder).toBeVisible()

    await search.fill('No results')
    await expect(folder).toHaveCount(0)
    await search.fill('PROJ')
    await expect(folder).toBeVisible()
    await search.fill('No results')
    await expect(folder).toHaveCount(0)
    await search.fill('FOLLOW')
    await expect(folder).toBeVisible()
    await folder.click()
    await expect(member).toBeVisible()
    await expect(search).toHaveValue('FOLLOW')
    await inbox.getByText(/返回会话列表|Back to conversations/i).click()
    await expect(folder).toBeVisible()
    await expect(member).toHaveCount(0)
    await expect(search).toHaveValue('FOLLOW')
    await search.clear()
    await expect(member).toBeVisible()
  })
}

for (const { width, isCategory } of [{ width: 1440, isCategory: false }, { width: 390, isCategory: true }]) {
  test(`Inbox tag dialog expands only while editing at ${width}px`, async ({ authPage: page }) => {
    await page.setViewportSize({ width, height: 820 })
    const category = { id: 510, name: 'Project folder', hasUnread: false, isManuallyUnread: false, priority: 1, tags: [assignedTag] }
    await mockCategoryList(page, category)
    const selectionPath = isCategory ? `categories/${category.id}` : `contacts/${address.contactId}`
    await page.route(/\/mail-tags(?:\/|$)/, async route => {
      const data = route.request().method() === 'GET' ? [assignedTag, extraTag] : [extraTag]
      await route.fulfill({ json: { code: 200, ok: true, data, message: '' } })
    })
    await page.goto('/receiving-management/inbox')
    const inbox = page.locator('.inbox-panel aside')
    if (!isCategory) await inbox.getByRole('textbox').fill(address.name)
    await inbox.getByText(isCategory ? category.name : address.name, { exact: true }).click({ button: 'right' })
    await page.locator('.q-menu').getByText('label', { exact: true }).click()
    const dialog = page.getByRole('dialog')
    const card = dialog.locator('.q-card')
    const panels = dialog.locator('section')
    await expect(panels).toHaveCount(1)
    await expect(card).toBeVisible()
    const compactWidth = await card.evaluate(element => element.clientWidth)
    expect(compactWidth).toBeGreaterThan(0)
    expect(compactWidth).toBeLessThanOrEqual(400)
    expect(await panels.first().evaluate(element => element.clientWidth)).toBeGreaterThan(compactWidth - 24)

    await panels.first().locator('.q-select').click()
    await page.getByRole('option', { name: extraTag.name }).click()
    await dialog.getByRole('combobox').press('Escape')
    await expect(dialog.getByRole('listbox')).toHaveCount(0)
    await expect(dialog.locator('.q-chip').filter({ hasText: extraTag.name })).toBeVisible()
    await expect(panels).toHaveCount(1)
    const chip = dialog.locator('.q-chip').filter({ hasText: assignedTag.name })
    await chip.click()
    await expect(panels).toHaveCount(2)
    const selection = await panels.first().evaluate(element => element.getBoundingClientRect().toJSON())
    const editor = await panels.last().evaluate(element => element.getBoundingClientRect().toJSON())
    if (width > 600) expect(editor.left).toBeGreaterThan(selection.right)
    else expect(editor.top).toBeGreaterThan(selection.bottom)

    await chip.locator('.q-chip__icon--remove').click()
    await expect(panels).toHaveCount(1)
    expect(await card.evaluate(element => element.clientWidth)).toBe(compactWidth)
    const saved = page.waitForRequest(request => request.url().endsWith(`/mail-tags/${selectionPath}/selection`))
    await dialog.getByRole('button', { name: /保存|Save/ }).click()
    expect((await saved).postDataJSON()).toEqual({ tags: [{ id: extraTag.id }] })
    await expect(dialog).toHaveCount(0)
  })
}
