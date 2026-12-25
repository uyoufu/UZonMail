namespace UzonMail.CorePlugin.Services.SendCore.SenderAccounts;

public partial class SenderEmailAddress
{
    private long _rateBlockedUntilUtcTicks;
    private string? _lastEgress;
    private int _routeAttempts;

    public string? GetRotationTarget(int limit)
    {
        lock (_stateLock)
            return limit > 0 && _routeAttempts >= limit ? _lastEgress : null;
    }

    public void RecordRouteAttempt(string egress, bool rotated)
    {
        lock (_stateLock)
        {
            if (_lastEgress != egress || rotated)
                _routeAttempts = 0;
            _lastEgress = egress;
            _routeAttempts++;
        }
    }

    public DateTimeOffset RateBlockedUntilUtc =>
        new(Interlocked.Read(ref _rateBlockedUntilUtcTicks), TimeSpan.Zero);
    public string RateBlockedReason { get; private set; } = string.Empty;

    /// <summary>设置本次放行拒绝的期限。策略更新可以清除此临时期限并重新检查。</summary>
    public void SetRateBlockedUntil(DateTimeOffset until, string reason)
    {
        RateBlockedReason = reason;
        Interlocked.Exchange(ref _rateBlockedUntilUtcTicks, until.UtcTicks);
    }

    public void ClearQuotaBlock() => Interlocked.Exchange(ref _quotaBlockedUntilUtcTicks, 0);

    /// <summary>按 UTC 自然日读取额度计数，过期计数视为零。</summary>
    public int GetSentTotalToday(DateTimeOffset now)
    {
        lock (_stateLock)
            return _sentCountDateUtc == DateOnly.FromDateTime(now.UtcDateTime) ? SentTotalToday : 0;
    }
}
