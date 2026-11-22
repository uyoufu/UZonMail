import type { InboxTemplateContext, InboxTemplateDetails } from './inboxTemplateApi'

/** Fills saved placeholders as text and removes active content before inserting it in the editor. */
export function renderInboxTemplate(html: string, values: ReadonlyMap<string, string>): string {
  const escape = (text: string) => text.replace(/[&<>"'{}]/g, char => '&#' + char.charCodeAt(0) + ';')
  const filled = html.replace(/\{\{\s*(.*?)\s*\}\}/g, (match, name: string) =>
    values.has(name.trim()) ? escape(values.get(name.trim()) ?? '') : match)
  const document = new DOMParser().parseFromString(filled, 'text/html')
  const permitted = new Set('a b blockquote br center code dd del div dl dt em font h1 h2 h3 h4 h5 h6 hr i img li ol p pre s small span strong sub sup table tbody td th thead tr u ul'.split(' '))
  const attributes = new Set('alt align bgcolor border cellpadding cellspacing class color colspan height href rowspan size src style title valign width'.split(' '))
  document.body.querySelectorAll('script,iframe,object,embed,form,style,svg,math').forEach(node => node.remove())
  for (const node of document.body.querySelectorAll('*')) {
    if (!permitted.has(node.localName)) {
      node.replaceWith(...node.childNodes)
      continue
    }
    for (const { name, value } of Array.from(node.attributes)) {
      const allowedUrl = /^(https?:|mailto:|cid:|#)/i.test(value.trim())
        || (node.localName === 'img' && /^data:image\/(png|jpeg|gif|webp);base64,/i.test(value))
      const isUrl = name === 'href' || name === 'src'
      if (!attributes.has(name) || (isUrl && !allowedUrl)
        || (name === 'style' && /url\s*\(|expression\s*\(|position\s*:|[@\\]/i.test(value))) node.removeAttribute(name)
    }
  }
  return document.body.innerHTML
}

/** Resolves template variable defaults from the API and current mail context. */
export function resolveInboxTemplateValues(details: InboxTemplateDetails, context: InboxTemplateContext) {
  const defaults = new Map([
    ['senderAccount', context.senderEmail], ['senderAccountName', context.senderName],
    ['recipientContact', context.recipientEmail], ['recipientContactName', context.recipientName]
  ])
  return new Map(details.variables.map(name => [name, details.values[name]?.value ?? defaults.get(name) ?? '']))
}
