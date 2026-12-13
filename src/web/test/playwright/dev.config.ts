/** 本地 Web E2E 默认值。账号来自后端公开的初始管理员配置。 */
export const e2eConfig = {
  webUrl: process.env.UZONMAIL_E2E_BASE_URL ?? 'http://localhost:9000',
  apiUrl: process.env.UZONMAIL_E2E_API_URL ?? 'http://localhost:22345/api/v1',
  userId: process.env.UZONMAIL_E2E_USER_ID ?? 'admin',
  password: process.env.UZONMAIL_E2E_PASSWORD ?? 'admin1234'
} as const
