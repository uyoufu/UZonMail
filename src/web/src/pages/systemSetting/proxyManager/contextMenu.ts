/* eslint-disable @typescript-eslint/no-explicit-any */
import logger from 'loglevel'

import type { IProxy } from 'src/api/proxy';
import { deleteProxy, updateProxy, validateProxyName } from 'src/api/proxy'
import { ContextMenuIcon, type IContextMenuItem } from 'src/components/contextMenu/types'
import { confirmOperation, notifySuccess } from 'src/utils/dialog'
import { getCommonProxyFields } from './headerFuncs'
import type { IPopupDialogParams } from 'src/components/lowCode/types';
import { LowCodeFieldType } from 'src/components/lowCode/types'
import { showDialog } from 'src/components/lowCode/PopupDialog'

import { useUserInfoStore } from 'src/stores/user'
import type { deleteRowByIdType } from 'src/compositions/qTableUtils'
import { t } from 'src/i18n/helpers'

export function useContextMenu (deleteRowById: deleteRowByIdType<IProxy>) {
  const proxyContextMenuItems = computed<IContextMenuItem<IProxy>[]>(() => [
    {
      name: 'edit',
      label: t('pages.variableManager.edit'),
      tooltip: t('pages.proxy.editProxy'),
      icon: ContextMenuIcon.edit,
      vif: isOwner,
      onClick: onModifyProxy
    },
    {
      name: 'delete',
      label: t('pages.variableManager.delete'),
      tooltip: t('pages.proxy.deleteProxy'),
      color: 'negative',
      icon: ContextMenuIcon.delete,
      vif: isOwner,
      onClick: onDeleteProxy
    }
  ])

  const userInfo = useUserInfoStore()
  /**
   * 判断是否是拥有者
   * @param proxyInfo
   * @returns
   */
  function isOwner (proxyInfo: Record<string, any>) {
    logger.debug('[proxyManager] isOwner:', userInfo.userSqlId, proxyInfo.userId)
    return userInfo.userSqlId === proxyInfo.userId
  }

  async function onModifyProxy (proxyInfo: Record<string, any>) {
    const proxyData = proxyInfo as IProxy


    async function validateProxyInfo (data: Record<string, any>) {
      if (proxyData.name === data.name) {
        return {
          ok: true
        }
      }

      return await validateProxyName(data.name)
    }

    // 打开修改弹窗
    const fields = getCommonProxyFields()
    // 添加启用功能
    fields.push({
      name: 'isActive',
      type: LowCodeFieldType.boolean,
      label: t('pages.proxy.isEnabled'),
      tooltip: t('pages.proxy.enableHint'),
      value: false
    })

    // 更新默认值
    fields.forEach(field => {
      field.value = field.name === 'url' ? '' : proxyInfo[field.name]
      if (field.name === 'url') {
        field.required = false
        field.validate = value => Promise.resolve(value && !URL.canParse(value) ? { ok: false, message: t('pages.proxy.urlInvalid') } : { ok: true })
      }
    })

    // 打开弹窗
    // 新增发件箱
    const popupParams: IPopupDialogParams = {
      title: t('pages.proxy.editTitle', { name: proxyData.name }),
      fields,
      validate: validateProxyInfo
    }

    // 弹出对话框

    const { ok, data } = await showDialog<IProxy>(popupParams)
    if (!ok) return

    // 向服务器请求修改
    await updateProxy(Object.assign(data, { id: proxyData.id }))

    // 修改本机数据
    const address = data.url ? new URL(data.url) : undefined
    Object.assign(proxyData, data, { url: address ? address.protocol + '//' + address.host : proxyData.url })
    notifySuccess(t('pages.proxy.updateSuccess'))
  }

  // 删除代理操作
  async function onDeleteProxy (proxyInfo: Record<string, any>) {
    const proxyData = proxyInfo as IProxy
    if (!proxyData.id) return

    // 进行提示
    const confirm = await confirmOperation(
      t('pages.proxy.deleteProxy'),
      t('pages.proxy.deleteConfirm', { name: proxyData.name })
    )
    if (!confirm) return

    // 向服务器请求删除
    await deleteProxy(proxyData.id)
    deleteRowById(proxyData.id)
  }
  return { proxyContextMenuItems, onModifyProxy }
}
