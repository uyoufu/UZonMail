using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UzonMail.CorePlugin.Services.Settings.Model;
using UzonMail.CorePlugin.Utils.Cache;
using UzonMail.DB.Managers.Cache;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.Settings;

namespace UzonMail.CorePlugin.Services.SendCore.Limits;

/// <summary>一层独立的发送约束。零值仅关闭当前层，不能绕过其它层。</summary>
public sealed record SendingLimitScope(
    AppSettingType Type,
    long OwnerId,
    int MinCooldownSeconds,
    int MaxCooldownSeconds,
    int DailyLimit,
    int HourlyLimit
)
{
    public TimeSpan SampleCooldown()
    {
        var seconds =
            MaxCooldownSeconds <= MinCooldownSeconds
                ? MinCooldownSeconds
                : RandomNumberGenerator.GetInt32(MinCooldownSeconds, MaxCooldownSeconds);
        return TimeSpan.FromSeconds(seconds);
    }
}

/// <summary>依赖原始设置快照的三层策略，保留每层阈值及其计数所有者。</summary>
public sealed class SendingLimitPolicy : BaseDBCache<SqlContext, long>
{
    public long OrganizationId { get; private set; }
    public IReadOnlyList<SendingLimitScope> Scopes { get; private set; } = [];

    protected override async Task UpdateCore(
        CacheBuildContext buildContext,
        SqlContext db,
        CancellationToken cancellationToken
    )
    {
        var user = await UserInfoCache.GetSnapshotAsync(buildContext, db, Args, cancellationToken);
        OrganizationId = user.OrganizationId;
        var keys = new[]
        {
            new AppSettingCacheKey(AppSettingType.System, 0, nameof(SendingSetting)),
            new AppSettingCacheKey(
                AppSettingType.Organization,
                OrganizationId,
                nameof(SendingSetting)
            ),
            new AppSettingCacheKey(AppSettingType.User, Args, nameof(SendingSetting))
        };
        var scopes = new List<SendingLimitScope>();
        foreach (var key in keys)
        {
            if (key.SettingType == AppSettingType.Organization && key.OwnerId <= 0)
                continue;
            var source = await AppSettingSnapshot.GetAsync(
                buildContext,
                db,
                key,
                cancellationToken
            );
            var status =
                source.JsonData["status"]?.ToObject<AppSettingStatus>() ?? AppSettingStatus.Enabled;
            if (status != AppSettingStatus.Enabled)
                continue;
            scopes.Add(ReadScope(key, source.JsonData));
        }
        Scopes = scopes;
    }

    private static SendingLimitScope ReadScope(AppSettingCacheKey key, JToken json)
    {
        var system = key.SettingType == AppSettingType.System;
        var min = ReadInt(json, "minSenderAccountCooldownSecond", system ? 5 : 0);
        var max = ReadInt(json, "maxSenderAccountCooldownSecond", system ? 10 : 0);
        return new(
            key.SettingType,
            key.OwnerId,
            min,
            Math.Max(min, max),
            ReadInt(json, "maxSendCountPerEmailDay", 0),
            ReadInt(json, "maxCountPerIPDomainHour", 0)
        );
    }

    private static int ReadInt(JToken json, string name, int fallback)
    {
        var token = json[name];
        return token is null || token.Type is JTokenType.Null or JTokenType.Undefined
            ? fallback
            : Math.Max(0, token.Value<int>());
    }
}
