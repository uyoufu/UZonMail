import { createRecipientContacts } from 'src/api/recipientContacts'
import { LowCodeFieldType } from 'src/components/lowCode/types'
import { t } from 'src/i18n/helpers'
import { notifyError, notifySuccess, notifyUntil, showDialog } from 'src/utils/dialog'
import { readExcelCore, writeExcel } from 'src/utils/file'
import {
  parseRecipientContactExcel,
  parseRecipientContactText,
  recipientContactExcelColumns,
  recipientImportLimit
} from './recipientContactImport'

/** Imports into the group selected when the operation starts. */
export function useRecipientContactImport(
  selectedGroupId: Readonly<Ref<number | undefined>>,
  reloadContacts: () => Promise<void>
) {
  const isImporting = ref(false)
  const columns = computed(() => recipientContactExcelColumns({
    email: t('accountManagement.email'),
    name: t('accountManagement.name'),
    minimumCooldownHours: t('accountManagement.recipient.importCooldownHours')
  }))

  async function onExportTemplate() {
    await writeExcel([], {
      fileName: t('accountManagement.recipient.templateFileName'),
      sheetName: t('accountManagement.recipient.templateSheetName'),
      mappers: columns.value,
      strict: true
    })
  }

  async function onImportExcel() {
    await importIntoSelectedGroup(async () => {
      const mappers = columns.value
      let workbook: Awaited<ReturnType<typeof readExcelCore>>
      try {
        workbook = await readExcelCore({
          sheetIndex: 0,
          selectSheet: true,
          accept: '.xlsx',
          numberDecimalCount: null,
          mappers,
          strict: true
        })
      } catch {
        notifyError(t('accountManagement.recipient.unreadableWorkbook'))
        return
      }
      if (!workbook.sheetName) return

      const emailHeader = mappers.find((column) => column.fieldName === 'email')?.headerName
      const hasDuplicateHeader = mappers.some(
        ({ headerName }) => workbook.headers.filter((header) => header === headerName).length > 1
      )
      if (!workbook.headers.includes(emailHeader) || hasDuplicateHeader) {
        notifyError(t('accountManagement.recipient.invalidWorkbookHeaders'))
        return
      }
      return parseRecipientContactExcel(workbook.data, workbook.rowNumbers)
    })
  }

  async function onImportText() {
    await importIntoSelectedGroup(async () => {
      const formatHint = t('accountManagement.recipient.textFormatHint')
      const examples = [
        t('accountManagement.recipient.textExampleFirst', { email: 'zhang@example.com' }),
        t('accountManagement.recipient.textExampleSecond', { email: 'li@example.com' }),
        'contact@example.com'
      ].join('\n')
      const result = await showDialog<{ addresses: string }>({
        title: t('accountManagement.recipient.import'),
        oneColumn: true,
        fields: [{
          name: 'addresses',
          label: t('accountManagement.recipient.addressList'),
          type: LowCodeFieldType.textarea,
          required: true,
          autofocus: true,
          disableAutoGrow: true,
          placeholder: formatHint + '\n' + examples,
          tooltip: formatHint
        }]
      })
      if (result.ok) return parseRecipientContactText(result.data.addresses)
    })
  }

  async function importIntoSelectedGroup(
    readContacts: () => Promise<ReturnType<typeof parseRecipientContactText> | undefined>
  ) {
    const emailGroupId = selectedGroupId.value
    if (!emailGroupId || isImporting.value) return
    isImporting.value = true
    try {
      const result = await readContacts()
      if (!result) return
      const issue = result.issues[0]
      if (issue) {
        notifyError(t('accountManagement.recipient.invalidImportRow', {
          rowNumber: issue.rowNumber,
          reason: t(issueKeys[issue.reason])
        }))
        return
      }
      if (!result.contacts.length) {
        notifyError(t('accountManagement.recipient.noImportableContacts'))
        return
      }
      if (result.contacts.length > recipientImportLimit) {
        notifyError(t('accountManagement.recipient.importLimit', { count: recipientImportLimit }))
        return
      }

      await notifyUntil(async () => {
        const { data } = await createRecipientContacts(
          result.contacts.map((contact) => ({ ...contact, emailGroupId }))
        )
        await reloadContacts()
        notifySuccess(t('accountManagement.recipient.imported', { count: data.length }))
      }, t('accountManagement.recipient.importing'))
    } finally {
      isImporting.value = false
    }
  }

  return { isImporting, onExportTemplate, onImportExcel, onImportText }
}

const issueKeys = {
  ambiguousFields: 'accountManagement.recipient.importIssues.ambiguousFields',
  invalidEmail: 'accountManagement.recipient.importIssues.invalidEmail',
  invalidName: 'accountManagement.recipient.importIssues.invalidName',
  invalidCooldown: 'accountManagement.recipient.importIssues.invalidCooldown'
} as const
