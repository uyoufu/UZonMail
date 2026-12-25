using UzonMail.CorePlugin.Services.SendCore.Domain;

namespace UzonMail.CorePlugin.Services.SendCore.Limits;

/// <summary>单进程多层原子放行。查询不消耗额度，拒绝时所有层均不登记发送。</summary>
public interface ISendRateLimiter
{
    SendRateDecision PeekSender(SendingLimitPolicy policy, SenderAccountKey sender);
    SendRateDecision PeekRoute(SendingLimitPolicy policy, string email, string egressKey);
    SendRateDecision TryAcquire(
        SendingLimitPolicy policy,
        SenderAccountKey sender,
        string email,
        string egressKey
    );
}
