import type { IRecipientContactWrite } from 'src/api/recipientContacts'
import type { IExcelColumnMapper } from 'src/utils/file'
import { splitString } from 'src/utils/stringHelper'

export const recipientImportLimit = 1000
type ContactFields = Pick<IRecipientContactWrite, 'email' | 'name' | 'minimumCooldownHours'>

export const RecipientImportIssue = {
  AmbiguousFields: 'ambiguousFields',
  InvalidEmail: 'invalidEmail',
  InvalidName: 'invalidName',
  InvalidCooldown: 'invalidCooldown'
} as const

type RecipientImportIssue = (typeof RecipientImportIssue)[keyof typeof RecipientImportIssue]

interface ImportRow {
  rowNumber: number
  email: unknown
  name?: unknown
  cooldown?: unknown
}

interface ImportResult {
  contacts: ContactFields[]
  issues: { rowNumber: number; reason: RecipientImportIssue }[]
}

/** Reads each line as a contact, allowing legacy lines containing only email addresses. */
export function parseRecipientContactText(text: string): ImportResult {
  const rows: ImportRow[] = []
  const issues: ImportResult['issues'] = []
  text.split(/\r\n|\n|\r/).forEach((line, index) => {
    const fields = splitString(line)
    if (fields.length === 0) return
    const rowNumber = index + 1
    const emails = fields.filter((field) => field.includes('@'))
    if (emails.length === fields.length) {
      for (const email of emails) rows.push({ rowNumber, email })
      return
    }
    const cooldowns = fields.filter((field) => /^\d+$/.test(field))
    if (emails.length > 1 || cooldowns.length > 1) {
      issues.push({ rowNumber, reason: RecipientImportIssue.AmbiguousFields })
      return
    }
    const names = fields.filter((field) => !field.includes('@') && !/^\d+$/.test(field))
    rows.push({ rowNumber, email: emails[0], name: names.join(' '), cooldown: cooldowns[0] })
  })

  const result = validateRows(rows)
  return { contacts: result.contacts, issues: [...issues, ...result.issues].sort((a, b) => a.rowNumber - b.rowNumber) }
}

export interface RecipientExcelHeaders {
  email: string
  name: string
  minimumCooldownHours: string
}

/** Provides the same column names to the localized template and worksheet import. */
export function recipientContactExcelColumns(headers: RecipientExcelHeaders): IExcelColumnMapper[] {
  return Object.entries(headers).map(([fieldName, headerName]) => ({ fieldName, headerName }))
}

/** Validates mapped worksheet records using their physical Excel row numbers. */
export function parseRecipientContactExcel(
  rows: readonly Record<string, unknown>[],
  rowNumbers: readonly number[]
): ImportResult {
  return validateRows(rows.flatMap((row, index) => {
    if (Object.values(row).every(isBlank)) return []
    return [{
      rowNumber: rowNumbers[index] ?? index + 2,
      email: row.email,
      name: row.name,
      cooldown: row.minimumCooldownHours
    }]
  }))
}

function validateRows(rows: readonly ImportRow[]): ImportResult {
  const contacts: ContactFields[] = []
  const issues: ImportResult['issues'] = []
  const seen = new Set<string>()
  for (const row of rows) {
    const result = validateRow(row)
    if (typeof result === 'string') {
      issues.push({ rowNumber: row.rowNumber, reason: result })
      continue
    }
    const key = result.email.toLowerCase()
    if (seen.has(key)) continue
    seen.add(key)
    contacts.push(result)
  }
  return { contacts, issues }
}

function validateRow(row: ImportRow): ContactFields | RecipientImportIssue {
  const email = typeof row.email === 'string' ? row.email.trim() : ''
  if (email.length > 320 || !/^[^\s@,;<>]+@[^\s@,;<>]+\.[^\s@,;<>]+$/.test(email)) {
    return RecipientImportIssue.InvalidEmail
  }

  const name = typeof row.name === 'string' || typeof row.name === 'number' ? String(row.name).trim() : ''
  if (name.length > 200 || (!isBlank(row.name) && !name)) return RecipientImportIssue.InvalidName

  const cooldown = parseCooldown(row.cooldown)
  if (cooldown === null) return RecipientImportIssue.InvalidCooldown
  return { email, name: name || undefined, minimumCooldownHours: cooldown }
}

function parseCooldown(value: unknown): number | null {
  if (isBlank(value)) return -1
  const hours = typeof value === 'string' && /^(?:-1|\d+)$/.test(value.trim()) ? Number(value) : value
  if (typeof hours !== 'number' || !Number.isSafeInteger(hours) || hours < -1) return null
  return hours
}

function isBlank(value: unknown): boolean {
  return value == null || (typeof value === 'string' && !value.trim())
}
