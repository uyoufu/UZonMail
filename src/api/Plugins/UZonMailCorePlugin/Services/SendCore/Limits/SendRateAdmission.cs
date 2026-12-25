using UzonMail.CorePlugin.Services.SendCore.Contexts;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.SenderAccounts;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore.Limits;

/// <summary>传输前读取最新策略，检查日额度并申请速率资格。</summary>
public sealed class SendRateAdmission(
    SendingLimitPolicies policies,
    ISendRateLimiter limiter,
    TimeProvider clock
) : ISingletonService
{
    /// <returns>允许时返回 null，受限时返回携带下次允许时间的延迟结果。</returns>
    public async Task<TransportResult?> AdmitAsync(
        SendingContext context,
        string egressKey,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sender = context.SenderAccountAddress!;
        var policy = await policies.ReadAsync(context.SqlContext, sender.UserId, cancellationToken);
        var quota = CheckDailyQuota(policy, sender, clock.GetUtcNow());
        var decision =
            quota
            ?? limiter.TryAcquire(policy, new(sender.UserId, sender.Id), sender.Email, egressKey);
        if (decision.IsAllowed)
        {
            var next = limiter.PeekSender(policy, new(sender.UserId, sender.Id));
            sender.SetRateBlockedUntil(next.RetryAtUtc, next.Reason);
            return null;
        }
        sender.SetRateBlockedUntil(decision.RetryAtUtc, decision.Reason);
        return TransportResult.Deferred(decision.RetryAtUtc, decision.Reason);
    }

    public static SendRateDecision? CheckDailyQuota(
        SendingLimitPolicy policy,
        SenderEmailAddress sender,
        DateTimeOffset now
    )
    {
        var limit = policy
            .Scopes.Select(scope => scope.DailyLimit)
            .Append(sender.MaxSendCountPerDay)
            .Where(value => value > 0)
            .DefaultIfEmpty()
            .Min();
        if (limit == 0 || sender.GetSentTotalToday(now) < limit)
            return null;
        return new(
            false,
            new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero),
            "单发件邮箱每日额度"
        );
    }
}
