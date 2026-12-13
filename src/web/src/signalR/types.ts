import type { SendingGroupStatus } from "src/api/sendingGroup"

/**
 * 表明服务器可调用的方法
 * 当注册后，服务器即可调用该方法
 */
export enum UzonMailClientMethods {
  // 通用的通知
  notify,

  // 发送组进度变化
  sendingGroupProgressChanged,
  // 发件项状态变化
  sendingItemStatusChanged,

  // 发送错误
  sendError,

  // 发件账户状态变化
  senderAccountStatusChanged,
  // 收件联系人状态变化
  recipientContactStatusChanged,
  inboxMailReceived
}

export enum SendingGroupProgressType {
  start,
  sending,
  end
}

export interface ISendingGroupProgressArg {
  status: SendingGroupStatus,
  sendingGroupId: number,
  startDate: string,
  total: number,
  current: number,
  successCount: number, // 成功的数量
  sentCount: number,
  subject: string,
  progressType: SendingGroupProgressType,
  message?: string
}

/**
 * 结束发件
 */
export interface IGroupEndSendingArg {
  startDate: string,
  sendingGroupId: number,
  total: number,
  success: number,
  message?: string
}

/**
 * 发送项进度变化
 */
export interface ISendingItemStatusChangedArg {
  sendingItemId: number,
  status: number,
  sendResult: string,
  triedCount: number,
  senderEmail: string,
  senderAccounts: object[],
  sendDate: string,
  subject: string
}
