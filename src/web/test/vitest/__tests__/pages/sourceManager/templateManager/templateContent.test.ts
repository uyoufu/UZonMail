import { describe, expect, it } from 'vitest'
import { sanitizeTemplateContent } from 'src/pages/sourceManager/templateManager/templateContent'

describe('template content cleanup', () => {
  it('removes the hidden record separator from Word-style template content', () => {
    const content = '<p class="MsoNormal"><span style="font-family: 微软雅黑;">马来西亚\u001e香港中心</span></p>'
    expect(sanitizeTemplateContent(content)).toBe(
      '<p class="MsoNormal"><span style="font-family: 微软雅黑;">马来西亚香港中心</span></p>'
    )
  })

  it('removes every forbidden XML control character from text and attributes', () => {
    const controls = Array.from({ length: 32 }, (_, code) => code)
      .filter((code) => ![9, 10, 13].includes(code))
      .map((code) => String.fromCharCode(code))
      .join('')
    expect(sanitizeTemplateContent(`<p title="a${controls}b">c${controls}d</p>`)).toBe('<p title="ab">cd</p>')
  })

  it('removes isolated surrogates and forbidden noncharacters while preserving valid surrogate pairs', () => {
    expect(sanitizeTemplateContent('<p>\ud800a\udc00b\ufffec\uffff😀𠮷</p>')).toBe('<p>abc😀𠮷</p>')
  })

  it('preserves valid HTML, Unicode, whitespace, entities and template variables', () => {
    const content = '<p title="{{teachername}}">中文\t\n\r😀𠮷 &amp; &nbsp; {{ name }}\u0085</p>'
    expect(sanitizeTemplateContent(content)).toBe(content)
    expect(sanitizeTemplateContent('')).toBe('')
  })
})
