import { toBlob } from 'html-to-image'
import logger from 'loglevel'
import { useConfig } from 'src/config'
import { translateTemplate } from 'src/i18n/helpers'
import { useUserInfoStore } from 'src/stores/user'
import { notifyError } from 'src/utils/dialog'

/** 生成白底 600×600 模板缩略图，生成失败时提示错误并返回 null。 */
export async function createTemplateThumbnail(node: HTMLElement): Promise<Blob | null> {
  const config = useConfig()
  const userInfoStore = useUserInfoStore()

  try {
    return await toBlob(node, {
      backgroundColor: 'white',
      skipFonts: true,
      width: 600,
      height: 600,
      filter: (node) => {
        if (node.nodeName !== 'IMG') return true

        const imgNode = node as HTMLImageElement
        if (!imgNode.src.startsWith('http') || imgNode.src.startsWith(config.baseUrl)) return true

        // 外部图片通过后端代理加载，避免跨域限制。
        imgNode.src = `${config.baseUrl}${config.api}/resource-proxy/stream?uri=${encodeURIComponent(imgNode.src)}&access_token=${userInfoStore.token}`
        return true
      }
    })
  } catch (err) {
    logger.error('[templateEditor] 生成缩略图失败: %O', err)
    notifyError(translateTemplate('saveFailedCurrentContentStructureInvalid'))
    return null
  }
}
