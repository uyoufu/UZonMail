
import appConfigs from './app.config'
import type { IAppConfig } from './types'

import _ from 'lodash'

/**
 * 具体的配置接口
 */
const config: IAppConfig = {} as IAppConfig
let isConfigInitialized = false

/**
 * 获取配置
 * @param isDev 由 Quasar 配置显式传入，浏览器中默认读取 Vite 开发标志
 * @returns
 */
export function useConfig (isDev = import.meta.env.DEV): IAppConfig {
  // 当为空时，根据环境使用配置
  if (!isConfigInitialized) {
    isConfigInitialized = true

    // 解析 config
    Object.assign(config, appConfigs.default, isDev ? appConfigs.dev : appConfigs.prod)
  }

  return config
}

/**
 * 修改配置
 * @param newConfig
 */
export function changeConfig (newConfig: IAppConfig) {
  console.log('[config] 修改配置:', newConfig)
  _.merge(config, newConfig)
}
