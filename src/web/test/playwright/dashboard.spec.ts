import { e2eConfig } from './dev.config'
import { expect, test } from './support/fixtures'

test('匿名访问仪表盘时跳转到登录页', async ({ page }) => {
  await page.goto('/index')
  await expect(page).toHaveURL(new URL('/login', e2eConfig.webUrl).href)
})

test('使用快速登录打开仪表盘并读取发件账户统计', async ({ authPage }) => {
  const statisticsUrl = `${e2eConfig.apiUrl.replace(/\/$/, '')}/statistics/sender-accounts`
  const [response] = await Promise.all([
    authPage.waitForResponse((response) => response.url() === statisticsUrl
      && response.request().method() === 'GET'),
    authPage.goto('/index')
  ])

  expect(response.status()).toBe(200)
  expect(await response.json()).toMatchObject({ code: 200 })
  await expect(authPage).toHaveURL(new URL('/index', e2eConfig.webUrl).href)
  await expect(authPage.locator('#chart-sender-accounts canvas').first()).toBeVisible()
})
