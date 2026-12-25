using Microsoft.Extensions.Options;
using Newtonsoft.Json.Linq;
using UzonMail.CorePlugin.Services.SendCore.Limits;
using UzonMail.CorePlugin.Services.Settings;
using UzonMail.CorePlugin.Services.Settings.Model;
using UzonMail.DB.Managers.Cache;
using UzonMail.DB.SQL.Core.Settings;
using UzonMailDotNET.Test.UzonMail.Core.SendCore.Support;

namespace UzonMailDotNET.Test.UzonMail.Core.SendCore.Limits;

internal sealed class LimitTestClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 24, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan duration) => _now += duration;
}

internal sealed class LimitTestContext : IAsyncDisposable
{
    private readonly HashSet<long> _users = [];
    public required SqliteTestDatabase Database { get; init; }
    public required DBCacheManager Cache { get; init; }
    public required SendingLimitPolicies Policies { get; init; }
    public SendingSettingsChanges Changes { get; init; } = new();
    public LimitTestClock Clock { get; } = new();

    public static async Task<LimitTestContext> CreateAsync()
    {
        var cache = new DBCacheManager(Options.Create(new DBCacheOptions()));
        var changes = new SendingSettingsChanges();
        var context = new LimitTestContext
        {
            Database = await SqliteTestDatabase.CreateAsync(),
            Cache = cache,
            Policies = new SendingLimitPolicies(cache, changes),
            Changes = changes
        };
        await context.SetAsync(
            AppSettingType.System,
            0,
            new JObject
            {
                ["minSenderAccountCooldownSecond"] = 0,
                ["maxSenderAccountCooldownSecond"] = 0
            }
        );
        return context;
    }

    public async Task<SendingLimitPolicy> PolicyAsync(long userId = 30, long organizationId = 10)
    {
        if (_users.Add(userId))
            await Cache.SetSourceAsync(
                UserInfoCache.GetSourceKey(userId),
                new UserInfoSnapshot(userId, 1, organizationId)
            );
        return await Policies.ReadAsync(Database.Db, userId);
    }

    public Task SetAsync(AppSettingType type, long ownerId, JObject json) =>
        new AppSettingsManager(Cache, Changes).SetAppSettingSourceAsync(
            new AppSetting
            {
                Key = nameof(SendingSetting),
                Type = type,
                UserId = type == AppSettingType.User ? ownerId : 0,
                OrganizationId = type == AppSettingType.Organization ? ownerId : 0,
                Json = json
            }
        );

    public async ValueTask DisposeAsync()
    {
        Cache.Dispose();
        await Database.DisposeAsync();
    }
}
