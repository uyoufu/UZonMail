import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { QBtn, QTable } from 'quasar'
import ImportBtn from 'src/components/buttons/ImportBtn.vue'
import type { IContextMenuItem } from 'src/components/contextMenu/types'
import { t } from 'src/i18n/helpers'
import type { IEmailGroupListItem } from 'src/pages/emailManager/components/types'
import EmailAccountsIndex from 'src/pages/emailManager/emailAccounts/EmailAccountsIndex.vue'
import type * as dialogUtils from 'src/utils/dialog'
import type { NotifyUntilUpdate } from 'src/utils/notification'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { computed, defineComponent, h, nextTick, onMounted, ref, shallowRef, watch, type PropType } from 'vue'

const { httpGet, httpPost, readExcelCore, showDialog } = vi.hoisted(() => ({
  httpGet: vi.fn(),
  httpPost: vi.fn(),
  readExcelCore: vi.fn(),
  showDialog: vi.fn()
}))

vi.mock('src/api/base/httpClient', () => ({
  httpClient: { get: httpGet, post: httpPost }
}))

vi.mock('src/utils/file', () => ({ readExcelCore, writeExcel: vi.fn() }))

vi.mock('src/utils/dialog', async (importOriginal) => ({
  ...(await importOriginal<typeof dialogUtils>()),
  showDialog,
  notifySuccess: vi.fn(),
  notifyUntil: (task: (update: NotifyUntilUpdate) => Promise<unknown>) => task(vi.fn())
}))

const selectedGroup: IEmailGroupListItem = { id: 17, name: 'Selected', label: 'Selected', order: 0 }
const targetGroup: IEmailGroupListItem = { id: 29, name: 'Target', label: 'Target', order: 1 }

const GroupListStub = defineComponent({
  props: {
    contextMenuItems: {
      type: Array as PropType<IContextMenuItem<IEmailGroupListItem>[]>,
      required: true
    }
  },
  emits: ['update:modelValue'],
  setup(_, { emit, expose }) {
    expose({ reloadGroups: vi.fn() })
    onMounted(() => emit('update:modelValue', selectedGroup))
    return () => h('div')
  }
})

function mountPage() {
  return mount(EmailAccountsIndex, {
    global: {
      components: { QBtn, QTable },
      stubs: {
        EmailGroupList: GroupListStub,
        QTable: { template: '<div><slot name="top-left" /></div>' },
        QFab: true,
        QFabAction: true,
        ExportBtn: true,
        AsyncTooltip: true,
        CollapseLeft: true
      }
    }
  })
}

function expectCreatedInGroup(groupId: number) {
  expect(httpPost).toHaveBeenCalledWith(
    '/email-accounts/basic',
    expect.objectContaining({ data: expect.objectContaining({ emailGroupId: groupId }) })
  )
}

enableAutoUnmount(afterEach)

beforeEach(() => {
  vi.stubGlobal('computed', computed)
  vi.stubGlobal('nextTick', nextTick)
  vi.stubGlobal('onMounted', onMounted)
  vi.stubGlobal('ref', ref)
  vi.stubGlobal('shallowRef', shallowRef)
  vi.stubGlobal('watch', watch)
  httpGet.mockResolvedValue({ data: [] })
  httpPost.mockResolvedValue({ data: [] })
  readExcelCore.mockResolvedValue({
    sheetName: 'Accounts',
    data: [
      {
        [t('accountManagement.email')]: 'excel@example.test',
        [t('accountManagement.emailAccount.importExport.columns.smtpPassword')]: 'test-only'
      }
    ]
  })
  showDialog.mockResolvedValue({ ok: true, data: { text: 'text@example.test test-only' } })
})

afterEach(() => {
  vi.clearAllMocks()
  vi.unstubAllGlobals()
})

describe('EmailAccountsIndex imports', () => {
  it.each([
    ['Excel', 0],
    ['text', 1]
  ])('submits the selected group when the %s toolbar button is clicked', async (format, buttonIndex) => {
    const page = mountPage()
    await flushPromises()
    const button = page.findAllComponents(ImportBtn)[buttonIndex]
    if (!button) throw new Error(`Missing ${format} import button`)

    await button.get('button').trigger('click')
    await flushPromises()

    expectCreatedInGroup(17)
  })

  it.each(['importExcel', 'importText'])('submits the group targeted by the %s menu action', async (command) => {
    const page = mountPage()
    await flushPromises()
    const menu = page.getComponent(GroupListStub).props().contextMenuItems
    const action = menu.find((item) => item.name === command)
    if (!action) throw new Error(`Missing context menu action ${command}`)

    await action.onClick(targetGroup, { targetValues: [targetGroup], clearSelection: vi.fn() })

    expectCreatedInGroup(29)
  })
})
