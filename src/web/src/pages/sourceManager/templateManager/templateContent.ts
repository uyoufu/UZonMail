// SVG 使用 XML 1.0，不能包含这些字符。Unicode 模式会保留完整的代理对。
// eslint-disable-next-line no-control-regex
const invalidXmlCharacters = /[\u0000-\u0008\u000b\u000c\u000e-\u001f\ud800-\udfff\ufffe\uffff]/gu

/** 清理会使模板缩略图 SVG 无法解析的字符，保留合法 Unicode、换行及 HTML 内容。 */
export function sanitizeTemplateContent(content: string): string {
  return content.replace(invalidXmlCharacters, '')
}
