import { md5, sha256 } from '../../../src/utils/encrypt'
import { e2eConfig } from '../dev.config'

function isRecord(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value)
}

function isStringArray(value: unknown): value is string[] {
  return Array.isArray(value) && value.every((item: unknown) => typeof item === 'string')
}

async function request(url: URL, stage: string, init?: RequestInit): Promise<Response> {
  let response: Response
  try {
    response = await fetch(url, { ...init, redirect: 'error', signal: AbortSignal.timeout(10_000) })
  } catch (error) {
    throw new Error(`${stage}失败，请检查开发服务地址和运行状态。`, { cause: error })
  }
  if (!response.ok) throw new Error(`${stage}失败（HTTP ${response.status}）。`)
  return response
}

async function readJson(response: Response, stage: string): Promise<unknown> {
  try {
    return await response.json()
  } catch {
    throw new Error(`${stage}返回了无效的 JSON。`)
  }
}

async function checkBackend(apiUrl: URL): Promise<void> {
  const configUrl = new URL('/app.config.json', e2eConfig.webUrl)
  const response = await request(configUrl, '读取前端运行时配置')
  const config = await readJson(response, '前端运行时配置')
  if (!isRecord(config) || typeof config.baseUrl !== 'string' || typeof config.api !== 'string') {
    throw new Error('前端运行时配置缺少 baseUrl 或 api。')
  }

  const appApiUrl = new URL(`${config.baseUrl}${config.api}`, configUrl)
  if (appApiUrl.href.replace(/\/$/, '') !== apiUrl.href.replace(/\/$/, '')) {
    throw new Error('前端运行时 API 地址与 UZONMAIL_E2E_API_URL 不匹配，请核对 app.config.json。')
  }
  await request(new URL('health', apiUrl), '检查后端健康状态')
}

/** 通过真实登录接口获取会话，并按用户 store 的格式序列化浏览器所需字段。 */
export async function signIn(locale: string) {
  const apiUrl = new URL(`${e2eConfig.apiUrl.replace(/\/$/, '')}/`)
  await checkBackend(apiUrl)

  const { userId, password } = e2eConfig
  const credentialsHint = '请检查本地测试账号或覆盖 UZONMAIL_E2E_USER_ID 和 UZONMAIL_E2E_PASSWORD。'
  if (!userId || !password) throw new Error(credentialsHint)

  const response = await request(new URL('user/sign-in', apiUrl), `登录接口（${credentialsHint}）`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'Accept-Language': locale },
    body: JSON.stringify({ userId, password: sha256(password), lang: locale })
  })
  const result = await readJson(response, '登录接口')
  // Match the app HTTP client: the backend reports success through code.
  if (!isRecord(result) || result.code !== 200) {
    const code = isRecord(result) && typeof result.code === 'number' ? `（业务状态码 ${result.code}）` : ''
    throw new Error(`登录失败${code}。${credentialsHint}`)
  }

  const session = result.data
  if (!isRecord(session) || typeof session.token !== 'string' || !session.token.trim()
    || !isRecord(session.userInfo) || typeof session.userInfo.userId !== 'string'
    || !isStringArray(session.access) || !isStringArray(session.installedPlugins)) {
    throw new Error('登录接口缺少有效的会话字段。')
  }

  return {
    token: session.token,
    userInfo: JSON.stringify(session.userInfo),
    access: JSON.stringify(session.access),
    installedPlugins: JSON.stringify(session.installedPlugins),
    secretKey: md5(password),
    locale
  }
}
