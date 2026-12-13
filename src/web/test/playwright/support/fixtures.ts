import { expect, test as base, type Page } from '@playwright/test'
import { e2eConfig } from '../dev.config'
import { signIn } from './auth'

export { expect }

type AuthSession = Awaited<ReturnType<typeof signIn>>

/** authPage starts signed in. The built-in page fixture remains anonymous. */
export const test = base.extend<{ authPage: Page }, { authSession: AuthSession }>({
  // Playwright requires a destructured fixture argument even when it is unused.
  // eslint-disable-next-line no-empty-pattern
  authSession: [async ({}, use, workerInfo) => {
    await use(await signIn(workerInfo.project.use.locale ?? 'zh-CN'))
  }, { scope: 'worker' }],
  authPage: async ({ page, authSession }, use) => {
    await page.addInitScript(({ origin, session }) => {
      if (window.top !== window || window.location.origin !== origin) return

      // Preserve explicit sign-out and any subsequent session updates on reload.
      const initialized = 'uzonmail-e2e-session-initialized'
      if (sessionStorage.getItem(initialized)) return
      for (const [key, value] of Object.entries(session)) {
        sessionStorage.setItem(key, value)
      }
      sessionStorage.setItem(initialized, '1')
    }, { origin: new URL(e2eConfig.webUrl).origin, session: authSession })
    await use(page)
  }
})
