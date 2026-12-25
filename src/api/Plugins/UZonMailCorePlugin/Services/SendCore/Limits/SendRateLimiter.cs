using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.DB.SQL.Core.Settings;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore.Limits;

/// <summary>邮箱间隔和系统、组织、用户的出口×发件域名平滑速率协调器。</summary>
public sealed class SendRateLimiter(TimeProvider timeProvider)
    : ISendRateLimiter,
        ISingletonService<ISendRateLimiter>
{
    private readonly record struct BucketKey(
        AppSettingType Type,
        long OwnerId,
        string Domain,
        string Egress
    );

    private sealed class SenderState(DateTimeOffset lastAttempt)
    {
        public DateTimeOffset LastAttempt { get; } = lastAttempt;
        public SendingLimitPolicy? Policy { get; set; }
        public TimeSpan Cooldown { get; set; }
    }

    private readonly Lock _sync = new();
    private readonly Dictionary<BucketKey, DateTimeOffset> _buckets = [];
    private readonly Dictionary<SenderAccountKey, SenderState> _senders = [];
    private DateTimeOffset _nextCleanup;

    public SendRateDecision PeekSender(SendingLimitPolicy policy, SenderAccountKey sender)
    {
        lock (_sync)
            return CheckSender(policy, sender, timeProvider.GetUtcNow());
    }

    public SendRateDecision PeekRoute(SendingLimitPolicy policy, string email, string egressKey)
    {
        lock (_sync)
            return CheckRoute(policy, GetDomain(email), egressKey, timeProvider.GetUtcNow());
    }

    public SendRateDecision TryAcquire(
        SendingLimitPolicy policy,
        SenderAccountKey sender,
        string email,
        string egressKey
    )
    {
        lock (_sync)
        {
            var now = timeProvider.GetUtcNow();
            Cleanup(now);
            var domain = GetDomain(email);
            var decision = Later(
                CheckSender(policy, sender, now),
                CheckRoute(policy, domain, egressKey, now)
            );
            if (!decision.IsAllowed)
                return decision;
            foreach (var scope in policy.Scopes)
                _buckets[new(scope.Type, scope.OwnerId, domain, egressKey)] = now;
            var state = new SenderState(now);
            RefreshCooldown(state, policy);
            _senders[sender] = state;
            return SendRateDecision.Allowed;
        }
    }

    private SendRateDecision CheckSender(
        SendingLimitPolicy policy,
        SenderAccountKey sender,
        DateTimeOffset now
    )
    {
        if (!_senders.TryGetValue(sender, out var state))
            return SendRateDecision.Allowed;
        RefreshCooldown(state, policy);
        var until = state.LastAttempt + state.Cooldown;
        return until <= now ? SendRateDecision.Allowed : new(false, until, "单发件邮箱发送间隔");
    }

    private SendRateDecision CheckRoute(
        SendingLimitPolicy policy,
        string domain,
        string egress,
        DateTimeOffset now
    )
    {
        var decision = SendRateDecision.Allowed;
        foreach (var scope in policy.Scopes)
        {
            if (
                scope.HourlyLimit <= 0
                || !_buckets.TryGetValue(
                    new(scope.Type, scope.OwnerId, domain, egress),
                    out var last
                )
            )
                continue;
            // 向上取整到 tick，避免高阈值下整数毫秒除法将间隔截为零。
            var ticks = (TimeSpan.TicksPerHour + scope.HourlyLimit - 1) / scope.HourlyLimit;
            var until = last.AddTicks(ticks);
            if (until > now)
                decision = Later(decision, new(false, until, $"{scope.Type} 出口×发件域名发送速率"));
        }
        return decision;
    }

    private static void RefreshCooldown(SenderState state, SendingLimitPolicy policy)
    {
        if (ReferenceEquals(state.Policy, policy))
            return;
        state.Cooldown = policy
            .Scopes.Select(scope => scope.SampleCooldown())
            .DefaultIfEmpty()
            .Max();
        state.Policy = policy;
    }

    private void Cleanup(DateTimeOffset now)
    {
        if (now < _nextCleanup)
            return;
        foreach (var pair in _buckets.Where(pair => pair.Value.AddHours(1) <= now).ToArray())
            _buckets.Remove(pair.Key);
        foreach (
            var pair in _senders
                .Where(pair =>
                    pair.Value.LastAttempt.AddDays(1) <= now
                    && pair.Value.LastAttempt + pair.Value.Cooldown <= now
                )
                .ToArray()
        )
            _senders.Remove(pair.Key);
        _nextCleanup = now.AddMinutes(1);
    }

    private static SendRateDecision Later(SendRateDecision left, SendRateDecision right) =>
        right.RetryAtUtc > left.RetryAtUtc ? right : left;

    private static string GetDomain(string email) =>
        email[(email.LastIndexOf('@') + 1)..].Trim().TrimEnd('.').ToLowerInvariant();
}
