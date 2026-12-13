import { defineConfig } from '@playwright/test'
import { e2eConfig } from './test/playwright/dev.config'

export default defineConfig({
  testDir: './test/playwright',
  testMatch: '**/*.spec.ts',
  outputDir: './.quasar/playwright',
  reporter: 'list',
  workers: 1,
  forbidOnly: !!process.env.CI,
  use: {
    baseURL: e2eConfig.webUrl,
    channel: 'msedge',
    viewport: { width: 1440, height: 900 },
    locale: 'zh-CN'
  }
})
