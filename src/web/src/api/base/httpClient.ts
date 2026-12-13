/* eslint-disable @typescript-eslint/no-explicit-any */
import type { AxiosInstance, AxiosResponse } from 'axios'
import axios from 'axios'
import logger from 'loglevel'

import type { IAxiosRequestConfig, IHttpClientOptions, IResponseData } from './types'
import { HttpClientError, HttpClientErrorCode } from './httpClientError'
import { useUserInfoStore } from 'src/stores/user'
import { StatusCode } from 'status-code-enum'
import { notifyError } from 'src/utils/dialog'

import { getDataFromCache, setDataToCache } from './httpCache'

import { useConfig } from 'src/config'
import { getCurrentLocale, t } from 'src/i18n/helpers'

export { HttpClientError } from './httpClientError'

const defaultRequestErrorMessage = () => t('http.requestFailed')
const invalidResponseMessage = () => t('http.invalidResponse')

/**
 * HttpClient 封装
 */
export default class HttpClient {
  private _options: IHttpClientOptions
  private _axios: AxiosInstance

  public get axios () {
    return this._axios
  }

  constructor(options: IHttpClientOptions) {
    this._options = options
    this._axios = this.createAxios()

    if (!options.removeRequestInterceptors)
      this.setRequestInterceptors(this._axios)
    if (!options.removeResponseInterceptors)
      this.setResponseInterceptors(this._axios)
  }

  // 获取基础 url
  private getBaseUrl (): string {
    const config = useConfig()
    const baseUrl = this._options.baseUrl || config.baseUrl
    const api = (this._options.api === null || this._options.api === undefined)
      ? config.api : this._options.api
    const finalBaseUrl = `${baseUrl}${api}`
    logger.debug('[HttpClient] BaseUrl:', finalBaseUrl)
    return finalBaseUrl
  }

  // 创建 axios 实例
  private createAxios () {
    return axios.create({
      baseURL: this.getBaseUrl(),
      responseType: 'json'
    })
  }

  // 添加请求拦截器
  private setRequestInterceptors (axiosInstance: AxiosInstance) {
    axiosInstance.interceptors.request.use((config) => {
      const store = useUserInfoStore()
      // 自动添加 token
      config.headers.Authorization = 'Bearer ' + store.token
      config.headers['Accept-Language'] = getCurrentLocale().value
      return config
    },
      (error) => {
        return Promise.reject(error as Error)
      })
  }

  // 添加响应拦截器
  private setResponseInterceptors (axiosInstance: AxiosInstance) {
    axiosInstance.interceptors.response.use(async (response) => {
      // 有可能后端返回的是流
      if (this.isBinaryResponse(response)) return response
      if (response.config.responseType === 'blob' && response.data instanceof Blob
        && response.data.type.includes('application/json')) {
        response.data = JSON.parse(await response.data.text())
      }

      if (!this.isResponseData(response.data)) {
        const invalidResponseError = new HttpClientError(
          invalidResponseMessage(),
          HttpClientErrorCode.invalidResponse,
          { axiosResponse: response }
        )
        this.notifyRequestError(invalidResponseError, response.config as IAxiosRequestConfig)
        return Promise.reject(invalidResponseError)
      }

      const responseData = response.data
      logger.debug('[HttpClient] Response data:', responseData)
      // eslint-disable-next-line @typescript-eslint/no-unsafe-enum-comparison
      if (responseData.code === StatusCode.SuccessOK)
        return response

      const config = response.config as IAxiosRequestConfig<any>
      const requestError = new HttpClientError(responseData.message, responseData.code, {
        responseData,
        axiosResponse: response
      })
      this.notifyRequestError(requestError, config)

      // 允许通过错误，返回结果
      if (config.passError)
        return response

      return Promise.reject(requestError)
    },
      // 当 response.status 不是 200 时触发
      async (error) => {
        const requestError = this.normalizeRequestError(error)
        logger.error('[HttpClient] Response error:', requestError.code)
        const config = axios.isAxiosError(error)
          ? error.config as IAxiosRequestConfig | undefined
          : undefined
        if (requestError.axiosResponse?.status === StatusCode.ClientErrorUnauthorized) {
          // 退出登录
          await this.logout()
        } else {
          this.notifyRequestError(requestError, config)
        }

        return Promise.reject(requestError)
      })
  }

  private isResponseData(value: unknown): value is IResponseData<unknown> {
    if (!value || typeof value !== 'object') return false
    const responseData = value as Partial<IResponseData<unknown>>
    return typeof responseData.code === 'number'
      && typeof responseData.message === 'string'
      && typeof responseData.ok === 'boolean'
      && 'data' in responseData
  }

  private isBinaryResponse(response: AxiosResponse): boolean {
    const contentType = response.headers['content-type']
    return typeof contentType === 'string' && contentType.toLowerCase().includes('application/octet-stream')
  }

  private normalizeRequestError(error: unknown): HttpClientError {
    if (error instanceof HttpClientError) return error

    if (axios.isAxiosError(error)) {
      const axiosResponse = error.response
      const responseData = this.isResponseData(axiosResponse?.data) ? axiosResponse.data : undefined
      const message = responseData?.message || error.message || axiosResponse?.statusText || defaultRequestErrorMessage()
      const code = responseData?.code
        ?? axiosResponse?.status
        ?? error.code
        ?? HttpClientErrorCode.unknown
      return new HttpClientError(message, code, {
        responseData,
        axiosResponse,
        cause: error
      })
    }

    const message = error instanceof Error && error.message
      ? error.message
      : defaultRequestErrorMessage()
    return new HttpClientError(message, HttpClientErrorCode.unknown, { cause: error })
  }

  private notifyRequestError(error: HttpClientError, config?: IAxiosRequestConfig): void {
    if (!this._options.notifyError || config?.stopNotifyError) return
    notifyError(error.message)
  }

  // 退出登录
  private async logout () {
    const store = useUserInfoStore()
    await store.logout()
  }

  // 格式化配置
  private formatConfig (config?: IAxiosRequestConfig): IAxiosRequestConfig {
    const baseURL = this.getBaseUrl()

    const newConfig = {
      baseURL
    }
    return Object.assign(newConfig, config)
  }

  // #region 对请求返回值的data进行解构，方便前端使用
  private destructureAxiosResponse<R> (response: AxiosResponse<IResponseData<R>>): IResponseData<R> {
    let data = response.data
    // 如果是流，要单独处理
    if (this.isBinaryResponse(response)) {
      data = {
        data: response.data as unknown as R,
        code: StatusCode.SuccessOK,
        message: 'ok',
        ok: true
      }
    }
    return { ...data, axiosResponse: response }
  }

  /**
   * 通用请求
   * @param config
   * @returns
   */
  async request<R, D = any> (config: IAxiosRequestConfig<D>): Promise<IResponseData<R>> {
    config = this.formatConfig(config)
    const responseData = await this._axios.request<R, AxiosResponse<IResponseData<R>, D>, D>(config)
    return this.destructureAxiosResponse(responseData)
  }

  /**
   * get 请求
   * @param url 地址，不包含 baseUrl
   * @param config 请求参数和配置
   * @returns
   */
  async get<R, D = any> (url: string, config?: IAxiosRequestConfig<D>): Promise<IResponseData<R>> {
    // 从 cache 中获取值
    // 如果包含 key,则从缓存中获取
    const { ok, data } = getDataFromCache<R, D>(url, config)
    if (ok) {
      return {
        data,
        code: StatusCode.SuccessOK,
        message: 'fromCache',
        ok: true
      }
    }

    config = this.formatConfig(config)
    const response = await this._axios.get<R, AxiosResponse<IResponseData<R>, D>, D>(url, config)
    const dataResult = this.destructureAxiosResponse(response)

    // 添加到缓存
    setDataToCache(url, config, dataResult.data)

    return dataResult
  }

  /**
   * delete 请求
   * @param url
   * @param config
   * @returns
   */
  async delete<R, D = any> (url: string, config?: IAxiosRequestConfig<D>): Promise<IResponseData<R>> {
    config = this.formatConfig(config)
    const responseData = await this._axios.delete<R, AxiosResponse<IResponseData<R>, D>, D>(url, config)
    return this.destructureAxiosResponse(responseData)
  }

  /**
   * head 请求
   * @param url
   * @param config
   * @returns
   */
  async head<R, D = any> (url: string, config?: IAxiosRequestConfig<D>): Promise<IResponseData<R>> {
    config = this.formatConfig(config)
    const responseData = await this._axios.head<R, AxiosResponse<IResponseData<R>, D>, D>(url, config)
    return this.destructureAxiosResponse(responseData)
  }

  /**
   * options 请求
   * @param url
   * @param config
   * @returns
   */
  async options<R, D = any> (url: string, config?: IAxiosRequestConfig<D>): Promise<IResponseData<R>> {
    config = this.formatConfig(config)
    const responseData = await this._axios.options<R, AxiosResponse<IResponseData<R>, D>, D>(url, config)
    return this.destructureAxiosResponse(responseData)
  }

  /**
   * post 请求
   * @param url
   * @param config
   * @returns
   */
  async post<R, D = any> (url: string, config?: IAxiosRequestConfig<D>): Promise<IResponseData<R>> {
    config = this.formatConfig(config)
    const responseData = await this._axios.post<R, AxiosResponse<IResponseData<R>, D>, D>(url, config?.data, config)
    return this.destructureAxiosResponse(responseData)
  }

  /**
   * put 请求
   * @param url
   * @param config
   * @returns
   */
  async put<R, D = any> (url: string, config?: IAxiosRequestConfig<D>): Promise<IResponseData<R>> {
    config = this.formatConfig(config)
    const responseData = await this._axios.put<R, AxiosResponse<IResponseData<R>, D>, D>(url, config?.data, config)
    return this.destructureAxiosResponse(responseData)
  }

  /**
   * patch 请求
   * @param url
   * @param config
   * @returns
   */
  async patch<R, D = any> (url: string, config?: IAxiosRequestConfig<D>): Promise<IResponseData<R>> {
    config = this.formatConfig(config)
    const responseData = await this._axios.patch<R, AxiosResponse<IResponseData<R>, D>, D>(url, config?.data, config)
    return this.destructureAxiosResponse(responseData)
  }

  async postForm<R, D = any> (url: string, config?: IAxiosRequestConfig<D>): Promise<IResponseData<R>> {
    config = this.formatConfig(config)
    const responseData = await this._axios.postForm<R, AxiosResponse<IResponseData<R>, D>, D>(url, config?.data, config)
    return this.destructureAxiosResponse(responseData)
  }

  async patchForm<R, D = any> (url: string, config?: IAxiosRequestConfig<D>): Promise<IResponseData<R>> {
    config = this.formatConfig(config)
    const responseData = await this._axios.patchForm<R, AxiosResponse<IResponseData<R>, D>, D>(url, config?.data, config)
    return this.destructureAxiosResponse(responseData)
  }
  // #endregion
}

/**
 * 默认的 httpClient, 前缀为 /api/v1
 */
export const httpClient = new HttpClient({
  notifyError: true
})

/**
 * pro 版本的 httpClient, 前缀为 /api/pro
 * 调用时，请先使用 userStore.hasProPlugin 判断一下
 */
export const httpClientPro = new HttpClient({
  notifyError: true,
  api: '/api/pro'
})
