import { afterEach, describe, expect, it, vi } from 'vitest'
import * as XLSX from 'xlsx'
import { computed, ref } from 'vue'
import { createRecipientContacts } from 'src/api/recipientContacts'
import { notifyError, notifySuccess, showDialog } from 'src/utils/dialog'
import { readExcelCore, writeExcel } from 'src/utils/file'
import {
  parseRecipientContactExcel,
  parseRecipientContactText,
  recipientContactExcelColumns
} from './recipientContactImport'
import { useRecipientContactImport } from './useRecipientContactImport'

vi.mock('src/components/lowCode/PopupDialog', () => ({ showDialog: vi.fn() }))
vi.mock('src/api/recipientContacts', () => ({ createRecipientContacts: vi.fn() }))
vi.mock('src/utils/dialog', () => ({
  notifyError: vi.fn(),
  notifySuccess: vi.fn(),
  notifyUntil: (run: () => Promise<unknown>) => run(),
  showDialog: vi.fn()
}))
vi.mock('src/i18n/helpers', () => ({
  t: (key: string) => ({
    'accountManagement.email': '邮箱',
    'accountManagement.name': '名称',
    'accountManagement.recipient.importCooldownHours': '最短冷却时间（小时）'
  })[key] ?? key,
  translateGlobal: (key: string) => key,
  translateUtils: (key: string) => key
}))

const columns = recipientContactExcelColumns({
  email: '邮箱',
  name: '名称',
  minimumCooldownHours: '最短冷却时间（小时）'
})
const readerOptions = { sheetIndex: 0, mappers: columns, strict: true, numberDecimalCount: null }

afterEach(() => {
  vi.restoreAllMocks()
  vi.clearAllMocks()
  vi.unstubAllGlobals()
})

describe('recipient text import', () => {
  it('recognizes fields in any order and supports the existing delimiters', () => {
    const result = parseRecipientContactText(
      '24，张三，zhang@example.com\nAda Lovelace; ada@example.com\t48\n60；only@example.com\n'
      + 'bare@example.com, next@example.com; BARE@example.com'
    )
    expect(result.issues).toEqual([])
    expect(result.contacts).toEqual([
      { email: 'zhang@example.com', name: '张三', minimumCooldownHours: 24 },
      { email: 'ada@example.com', name: 'Ada Lovelace', minimumCooldownHours: 48 },
      { email: 'only@example.com', name: undefined, minimumCooldownHours: 60 },
      { email: 'bare@example.com', name: undefined, minimumCooldownHours: -1 },
      { email: 'next@example.com', name: undefined, minimumCooldownHours: -1 }
    ])
  })

  it('preserves line numbers when it cannot assign the fields to a contact', () => {
    const result = parseRecipientContactText(
      'a@example.com b@example.com 24\n\n张三 4\nalice@example.com 2 3\nb@example.com 99999999999999999'
    )
    expect(result.contacts).toEqual([])
    expect(result.issues).toEqual([
      { rowNumber: 1, reason: 'ambiguousFields' },
      { rowNumber: 3, reason: 'invalidEmail' },
      { rowNumber: 4, reason: 'ambiguousFields' },
      { rowNumber: 5, reason: 'invalidCooldown' }
    ])
  })
})

describe('recipient Excel import', () => {
  it('round-trips the header-only template and retains cell values and row numbers', async () => {
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {})
    const createUrl = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:http://localhost/template')
    await writeExcel([], { fileName: 'contacts.xlsx', mappers: columns, strict: true })
    const blob = createUrl.mock.calls[0]?.[0]
    expect(blob).toBeInstanceOf(Blob)
    if (!(blob instanceof Blob)) throw new Error('Expected an Excel download')
    const workbook = XLSX.read(await blob.arrayBuffer())
    const worksheet = workbook.Sheets[workbook.SheetNames[0] ?? '']
    expect(worksheet).toBeDefined()
    if (!worksheet) throw new Error('Expected a template worksheet')
    expect(XLSX.utils.sheet_to_json(worksheet, { header: 1 })).toEqual([
      ['邮箱', '名称', '最短冷却时间（小时）']
    ])
    XLSX.utils.sheet_add_aoa(worksheet, [
      ['one@example.com', '联系人', 0],
      [],
      ['two@example.com', '', 1.0000001]
    ], { origin: 'A2' })
    chooseWorkbook(workbook)

    const result = await readExcelCore(readerOptions)
    expect(result.headers).toEqual(['邮箱', '名称', '最短冷却时间（小时）'])
    expect(parseRecipientContactExcel(result.data, result.rowNumbers)).toEqual({
      contacts: [{ email: 'one@example.com', name: '联系人', minimumCooldownHours: 0 }],
      issues: [{ rowNumber: 4, reason: 'invalidCooldown' }]
    })
  })

  it('returns a canceled result when the chooser closes', async () => {
    vi.spyOn(HTMLInputElement.prototype, 'click').mockImplementation(function (this: HTMLInputElement) {
      this.dispatchEvent(new Event('cancel'))
    })
    expect(await readExcelCore(readerOptions)).toMatchObject({ sheetName: '', data: [], headers: [] })
  })

  it('requires the localized email header before submitting the worksheet', async () => {
    const workbook = XLSX.utils.book_new()
    XLSX.utils.book_append_sheet(workbook, XLSX.utils.aoa_to_sheet([['名称'], ['联系人']]), 'Contacts')
    chooseWorkbook(workbook)
    const { actions } = setupImport()

    await actions.onImportExcel()

    expect(notifyError).toHaveBeenCalledWith('accountManagement.recipient.invalidWorkbookHeaders')
    expect(createRecipientContacts).not.toHaveBeenCalled()
  })
})

describe('recipient import submission', () => {
  it('uses the original group if the selection changes during the dialog', async () => {
    const { groupId, actions, reload } = setupImport()
    vi.mocked(showDialog).mockImplementationOnce(() => {
      groupId.value = 8
      return Promise.resolve({ ok: true, data: { addresses: '48 Alice alice@example.com' } })
    })
    vi.mocked(createRecipientContacts).mockResolvedValueOnce({
      data: [],
      code: 0,
      ok: true,
      message: ''
    })
    await actions.onImportText()

    expect(createRecipientContacts).toHaveBeenCalledWith([
      { email: 'alice@example.com', name: 'Alice', minimumCooldownHours: 48, emailGroupId: 7 }
    ])
    expect(reload).toHaveBeenCalledOnce()
    expect(notifySuccess).toHaveBeenCalledOnce()
  })

  it('reports the batch size limit before sending any request', async () => {
    const { actions } = setupImport()
    const addresses = Array.from({ length: 1001 }, (_, index) => 'contact' + index + '@example.com').join('\n')
    vi.mocked(showDialog).mockResolvedValueOnce({ ok: true, data: { addresses } })

    await actions.onImportText()

    expect(notifyError).toHaveBeenCalledWith('accountManagement.recipient.importLimit')
    expect(createRecipientContacts).not.toHaveBeenCalled()
  })
})

function setupImport() {
  vi.stubGlobal('ref', ref)
  vi.stubGlobal('computed', computed)
  const groupId = ref(7)
  const reload = vi.fn(async () => {})
  return { groupId, reload, actions: useRecipientContactImport(groupId, reload) }
}

function chooseWorkbook(workbook: XLSX.WorkBook) {
  const data: ArrayBuffer = XLSX.write(workbook, { bookType: 'xlsx', type: 'array' })
  const file = new File([data], 'contacts.xlsx')
  vi.spyOn(HTMLInputElement.prototype, 'click').mockImplementation(function (this: HTMLInputElement) {
    Object.defineProperty(this, 'files', { value: [file] })
    this.dispatchEvent(new Event('change'))
  })
}
