import type { Plugin } from 'vuepress/core'
import { inferRoutePath } from 'vuepress/shared'
import { path } from 'vuepress/utils'

/**
 * 为 Markdown 页面提供无 .html 后缀的默认地址。
 * 目录首页使用尾斜杠，404 使用框架约定地址；显式 permalink 和 path 优先。
 */
export function cleanUrlsPlugin(): Plugin {
  return {
    name: 'vuepress-plugin-clean-urls-local',
    extendsPageOptions(options, app) {
      if (!options.filePath?.endsWith('.md')) return

      const relativePath = path.relative(app.dir.source(), options.filePath)
      const inferredPath = inferRoutePath(`/${relativePath}`)
      if (inferredPath === '/404.html') return

      // 源文件 frontmatter 会在随后解析时覆盖这里注入的默认值。
      options.frontmatter = {
        permalink: inferredPath.replace(/\.html$/, ''),
        ...options.frontmatter
      }
    }
  }
}
