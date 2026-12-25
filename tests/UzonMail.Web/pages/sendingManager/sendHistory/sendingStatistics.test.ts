import { describe, expect, it } from 'vitest'
import { formatSuccessRate, getSendingProgress } from 'src/pages/sendingManager/sendHistory/sendingStatistics'

describe('sending statistics', () => {
  it('uses processed count for success rate and total count for progress', () => {
    expect(formatSuccessRate(162, { sentCount: 203 })).toBe('79.80%')
    expect(getSendingProgress(203, 1067)).toBeCloseTo(0.190253)
  })

  it('formats empty, failed and completed groups', () => {
    expect(formatSuccessRate(0, { sentCount: 0 })).toBe('0%')
    expect(formatSuccessRate(0, { sentCount: 12 })).toBe('0.00%')
    expect(formatSuccessRate(12, { sentCount: 12 })).toBe('100.00%')
    expect(getSendingProgress(0, 0)).toBe(0)
    expect(getSendingProgress(12, 12)).toBe(1)
  })
})
