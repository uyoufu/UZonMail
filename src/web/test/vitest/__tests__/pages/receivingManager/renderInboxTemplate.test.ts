import { describe, expect, it } from 'vitest'
import { renderInboxTemplate } from 'src/pages/receivingManager/components/renderInboxTemplate'

describe('Inbox template rendering', () => {
  it('replaces repeated variables with literal text, including markup and dollar signs', () => {
    const value = '<img src=x> $&'
    const html = renderInboxTemplate('<p>{{name}} / {{ name }}</p>', new Map([['name', value]]))
    const document = new DOMParser().parseFromString(html, 'text/html')
    expect(document.body.textContent).toBe(value + ' / ' + value)
    expect(document.querySelector('img')).toBeNull()
  })

  it('keeps safe links and removes executable elements and URLs', () => {
    const html = renderInboxTemplate(
      '<script>void 0</script><a href="{{ link }}" onclick="bad()">link</a><a href="https://example.com">safe</a>',
      new Map([['link', 'javascript:bad()']])
    )
    const document = new DOMParser().parseFromString(html, 'text/html')
    expect(document.querySelector('script, [onclick]')).toBeNull()
    expect([...document.querySelectorAll('a')].map(link => link.getAttribute('href'))).toEqual([null, 'https://example.com'])
  })
})
