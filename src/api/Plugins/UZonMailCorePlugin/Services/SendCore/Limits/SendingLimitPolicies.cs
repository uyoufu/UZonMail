using UzonMail.CorePlugin.Services.Settings;
using UzonMail.DB.Managers.Cache;
using UzonMail.DB.SQL;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore.Limits;

/// <summary>通过共享依赖缓存读取策略，并通知调度器重新检查等待资格。</summary>
public sealed class SendingLimitPolicies(IDBCacheManager cache, SendingSettingsChanges changes)
    : ISingletonService
{
    public event Action Changed
    {
        add => changes.Changed += value;
        remove => changes.Changed -= value;
    }

    public Task<SendingLimitPolicy> ReadAsync(
        SqlContext db,
        long userId,
        CancellationToken cancellationToken = default
    ) => cache.GetCache<SendingLimitPolicy, SqlContext, long>(db, userId, cancellationToken);
}
