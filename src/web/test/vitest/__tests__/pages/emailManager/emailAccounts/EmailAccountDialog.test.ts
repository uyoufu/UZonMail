import { enableAutoUnmount, flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { QCard, QCardActions, QCardSection, QForm, QInput, QSelect, QTab, QTabPanel, QTabPanels, QTabs, QToggle } from 'quasar'
import { ConnectionSecurity, ReceivingAccountStatus, ReceivingProtocol, SenderAccountStatus, SendingProtocol } from 'src/api/accountEnums'
import { EmailAccountConfigurationKind, type IEmailAccount } from 'src/api/emailAccounts'
import EmailAccountDialog from 'src/pages/emailManager/emailAccounts/EmailAccountDialog.vue'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { computed, defineComponent, h, ref, toRefs } from 'vue'

const { httpGet, httpPost, httpPut } = vi.hoisted(() => ({
  httpGet: vi.fn(),
  httpPost: vi.fn(),
  httpPut: vi.fn()
}))

vi.mock('src/api/base/httpClient', () => ({
  httpClient: { get: httpGet, post: httpPost, put: httpPut }
}))

vi.mock('src/i18n/helpers', () => ({
  t: (key: string) => key,
  translateGlobal: (key: string) => key
}))

vi.mock('src/utils/dialog', () => ({
  notifyError: vi.fn(),
  notifySuccess: vi.fn()
}))

const DialogStub = defineComponent({
  setup(_, { expose, slots }) {
    expose({ hide() {} })
    return () => h('div', slots.default?.())
  }
})

const smtp = { host: 'smtp.example.com', port: 587, connectionSecurity: ConnectionSecurity.StartTLS }
const imap = { host: 'imap.example.com', port: 993, connectionSecurity: ConnectionSecurity.SSL }
const email = 'mailbox@example.com'
const account: IEmailAccount = {
  id: 12,
  emailGroupId: 1,
  email,
  hasOAuthAuthorization: false,
  sender: {
    id: 21,
    protocol: SendingProtocol.Smtp,
    status: SenderAccountStatus.Valid,
    maxSendCountPerDay: 0,
    sentTotalToday: 0,
    hasCredential: true,
    smtpCredential: { ...smtp, loginName: 'sender-login' }
  },
  receiving: {
    id: 31,
    protocol: ReceivingProtocol.Imap,
    status: ReceivingAccountStatus.Active,
    contentRetentionDays: 30,
    hasCredential: true,
    imapCredential: { ...imap, loginName: 'receiving-login' }
  }
}

function mountDialog(
  configurationKind: EmailAccountConfigurationKind = EmailAccountConfigurationKind.Basic,
  existingAccount?: IEmailAccount
) {
  return mount(EmailAccountDialog, {
    props: { emailGroupId: 1, configurationKind, account: existingAccount },
    global: {
      components: { QCard, QCardActions, QCardSection, QForm, QInput, QSelect, QTab, QTabPanel, QTabPanels, QTabs, QToggle },
      stubs: { QDialog: DialogStub, TitleBar: true, CancelBtn: true, OkBtn: true, AsyncTooltip: true }
    }
  })
}

function getInput(wrapper: VueWrapper, label: string) {
  const input = wrapper.findAllComponents(QInput).find((field) => field.props('label') === label)
  if (!input) throw new Error(`Missing field ${label}`)
  return input.get('input')
}

async function enterEmailAndWaitForServerGuess(wrapper: VueWrapper) {
  await getInput(wrapper, 'accountManagement.email').setValue(email)
  await vi.advanceTimersByTimeAsync(500)
  await flushPromises()
}

async function openReceivingTab(wrapper: VueWrapper) {
  const tab = wrapper.findAllComponents(QTab).find((item) => item.props('name') === 'receiving')
  if (!tab) throw new Error('Missing receiving tab')
  await tab.trigger('click')
}

async function submit(wrapper: VueWrapper) {
  await wrapper.get('form').trigger('submit')
  await flushPromises()
}

enableAutoUnmount(afterEach)

beforeEach(() => {
  vi.stubGlobal('ref', ref)
  vi.stubGlobal('computed', computed)
  vi.stubGlobal('toRefs', toRefs)
  httpGet.mockImplementation((url: string) => Promise.resolve({ data: url === '/smtp-info/guess' ? smtp : imap }))
  httpPost.mockResolvedValue({ data: account })
  httpPut.mockResolvedValue({ data: account })
})

afterEach(() => {
  vi.clearAllMocks()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

describe('EmailAccountDialog', () => {
  it('shows one login and password pair after the sender name and saves it for both protocols', async () => {
    vi.useFakeTimers()
    const wrapper = mountDialog()
    const loginName = 'accountManagement.loginName'
    const password = 'accountManagement.password'
    expect(wrapper.findAllComponents(QInput).slice(0, 6).map((input) => input.props('label'))).toEqual([
      'accountManagement.email',
      'accountManagement.emailAccount.senderName',
      loginName,
      password,
      'accountManagement.description',
      'accountManagement.remark'
    ])

    await enterEmailAndWaitForServerGuess(wrapper)
    const loginInput = getInput(wrapper, loginName)
    await loginInput.setValue(' shared-login ')
    await loginInput.trigger('blur')
    await vi.advanceTimersByTimeAsync(0)
    expect(getInput(wrapper, password).attributes('type')).toBe('password')
    await getInput(wrapper, password).setValue(' shared-password ')
    expect(wrapper.findAll('input[type="password"]')).toHaveLength(1)
    await openReceivingTab(wrapper)
    expect(getInput(wrapper, loginName).element.value).toBe('shared-login')
    expect(getInput(wrapper, password).element.value).toBe(' shared-password ')
    expect(wrapper.findAll('input[type="password"]')).toHaveLength(1)

    await submit(wrapper)
    const sharedCredentials = { loginName: 'shared-login', password: ' shared-password ' }
    expect(httpPost).toHaveBeenCalledWith('/email-accounts/basic', {
      data: expect.objectContaining({
        sender: expect.objectContaining({ isEnabled: true, smtpCredential: { ...smtp, ...sharedCredentials } }),
        receiving: expect.objectContaining({ isEnabled: true, imapCredential: { ...imap, ...sharedCredentials } })
      })
    })
  })

  it('omits the IMAP credential with receiving disabled and leaves a blank login name to the server', async () => {
    vi.useFakeTimers()
    const wrapper = mountDialog()
    await enterEmailAndWaitForServerGuess(wrapper)
    await getInput(wrapper, 'accountManagement.password').setValue('shared-password')
    await openReceivingTab(wrapper)
    await wrapper.getComponent(QToggle).trigger('click')
    await submit(wrapper)

    expect(httpPost).toHaveBeenCalledWith('/email-accounts/basic', {
      data: expect.objectContaining({
        sender: expect.objectContaining({
          isEnabled: true,
          smtpCredential: { ...smtp, loginName: undefined, password: 'shared-password' }
        }),
        receiving: expect.objectContaining({ isEnabled: false, imapCredential: undefined })
      })
    })
  })

  it('allows IMAP only when the guessed SMTP host is cleared', async () => {
    vi.useFakeTimers()
    const wrapper = mountDialog()
    await enterEmailAndWaitForServerGuess(wrapper)
    const smtpHost = getInput(wrapper, 'accountManagement.host')
    expect(smtpHost.element.value).toBe(smtp.host)
    await smtpHost.setValue('')
    expect(smtpHost.element.value).toBe('')
    await getInput(wrapper, 'accountManagement.password').setValue('shared-password')
    await submit(wrapper)

    expect(httpPost).toHaveBeenCalledWith('/email-accounts/basic', {
      data: expect.objectContaining({
        sender: expect.objectContaining({ isEnabled: false, smtpCredential: undefined }),
        receiving: expect.objectContaining({
          isEnabled: true,
          imapCredential: { ...imap, loginName: undefined, password: 'shared-password' }
        })
      })
    })
  })

  it('requires the shared password when a login name is supplied for a configured server', async () => {
    vi.useFakeTimers()
    const wrapper = mountDialog()
    await enterEmailAndWaitForServerGuess(wrapper)
    await getInput(wrapper, 'accountManagement.loginName').setValue('shared-login')
    await submit(wrapper)

    expect(wrapper.get('.q-field__messages').text()).toBe('required')
    expect(httpPost).not.toHaveBeenCalled()
  })

  it('edits each protocol credential independently for an existing Basic account', async () => {
    const wrapper = mountDialog(EmailAccountConfigurationKind.Basic, account)
    expect(getInput(wrapper, 'accountManagement.loginName').element.value).toBe('sender-login')
    await getInput(wrapper, 'accountManagement.newPassword').setValue('smtp-password')
    await openReceivingTab(wrapper)
    expect(getInput(wrapper, 'accountManagement.loginName').element.value).toBe('receiving-login')
    expect(getInput(wrapper, 'accountManagement.newPassword').element.value).toBe('')
    await getInput(wrapper, 'accountManagement.newPassword').setValue('imap-password')
    await submit(wrapper)

    expect(httpPut).toHaveBeenCalledWith('/email-accounts/12', {
      data: expect.objectContaining({
        sender: expect.objectContaining({
          smtpCredential: { ...smtp, loginName: 'sender-login', password: 'smtp-password' }
        }),
        receiving: expect.objectContaining({
          imapCredential: { ...imap, loginName: 'receiving-login', password: 'imap-password' }
        })
      })
    })
  })

  it('omits the shared credentials for Microsoft Graph accounts', () => {
    const wrapper = mountDialog(EmailAccountConfigurationKind.MicrosoftGraph)
    const labels = wrapper.findAllComponents(QInput).map((input) => input.props('label'))
    expect(labels).not.toContain('accountManagement.loginName')
    expect(labels).not.toContain('accountManagement.password')
  })
})
