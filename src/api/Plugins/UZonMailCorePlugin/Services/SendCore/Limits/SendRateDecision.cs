namespace UzonMail.CorePlugin.Services.SendCore.Limits;

/// <summary>限速资格。受限时返回绝对 UTC 期限，由调度器承担等待。</summary>
public sealed record SendRateDecision(bool IsAllowed, DateTimeOffset RetryAtUtc, string Reason)
{
    public static SendRateDecision Allowed { get; } =
        new(true, DateTimeOffset.MinValue, string.Empty);
}
