/** 按已处理项计算成功率，空任务显示 0%。 */
export function formatSuccessRate(successCount: number, row: { sentCount: number }): string {
  if (row.sentCount <= 0) return '0%'
  return `${((successCount / row.sentCount) * 100).toFixed(2)}%`
}

/** 历史及实时事件共用的任务处理进度。 */
export function getSendingProgress(sentCount: number, totalCount: number): number {
  return totalCount > 0 ? sentCount / totalCount : 0
}
