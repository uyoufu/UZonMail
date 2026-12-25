using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Newtonsoft.Json.Linq;
using UzonMail.CorePlugin.Services.SendCore;
using UzonMail.CorePlugin.Services.SendCore.Limits;
using UzonMail.CorePlugin.Services.SendCore.Runtime;
using UzonMail.CorePlugin.Services.SendCore.SenderAccounts;
using UzonMail.CorePlugin.Services.SendCore.WaitList;
using UzonMail.CorePlugin.Services.Settings;
using UzonMail.CorePlugin.Services.Settings.Model;
using UzonMail.DB.Managers.Cache;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.DB.SQL.Core.Settings;
using UzonMail.Utils.Web.Service;
using UzonMailDotNET.Test.UzonMail.Core.SendCore.Support;

namespace UzonMailDotNET.Test.UzonMail.Core.SendCore.Limits;

[TestClass]
public sealed class SendingLimitPolicyTests
{
    [TestMethod]
    public async Task AutomaticRegistration_SharesPolicyChangeSignalAndSingletonAdmission()
    {
        await using var context = await LimitTestContext.CreateAsync();
        var services = new ServiceCollection()
            .AddSingleton<IDBCacheManager>(context.Cache)
            .AddSingleton<TimeProvider>(context.Clock);
        ServiceUtils.AddServices(services, typeof(SendRateAdmission).Assembly);
        await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true }
        );
        var policies = provider.GetRequiredService<SendingLimitPolicies>();
        var admission = provider.GetRequiredService<SendRateAdmission>();
        using var scope = provider.CreateScope();
        Assert.AreSame(admission, scope.ServiceProvider.GetRequiredService<SendRateAdmission>());
        var changes = 0;
        policies.Changed += () => changes++;
        await provider
            .GetRequiredService<AppSettingsManager>()
            .SetAppSettingSourceAsync(
                new AppSetting
                {
                    Key = nameof(SendingSetting),
                    Type = AppSettingType.System,
                    Json = new JObject()
                }
            );
        Assert.AreEqual(1, changes);
    }

    [TestMethod]
    public async Task SharedScheduler_CanBeDisposedThroughMultipleContracts()
    {
        await using var context = await LimitTestContext.CreateAsync();
        using var services = new ServiceCollection().BuildServiceProvider();
        var scheduler = new SendingTasksManager(
            services,
            new SenderAccountsManager(),
            new UserGroupTasksPools(),
            Options.Create(new SendingQuotaOptions()),
            Options.Create(new SenderAccountSupplyOptions()),
            context.Clock,
            context.Policies,
            new SendRateLimiter(context.Clock)
        );
        await scheduler.DisposeAsync();
        await scheduler.DisposeAsync();
        Assert.AreEqual(0, scheduler.RunningTasksCount);
    }

    [TestMethod]
    public async Task QuotaStatus_BlocksWholeGroupAndResumesAfterPolicyRelaxation()
    {
        await using var context = await LimitTestContext.CreateAsync();
        var db = context.Database.Db;
        db.SendingGroups.Add(new SendingGroup { Id = 10, Status = SendingGroupStatus.Sending });
        db.SendingItems.Add(
            new SendingItem
            {
                Id = 1,
                SendingGroupId = 10,
                Status = SendingItemStatus.Pending
            }
        );
        await db.SaveChangesAsync();
        var sender = SendCoreTestEntityFactory.CreateSenderAccountAddress();
        var senders = new SenderAccountsManager();
        senders.AddSenderAccount(sender);
        sender.ScheduleDailyQuotaReset(context.Clock.GetUtcNow());
        await SendingQuotaStatus.SynchronizeAsync(db, senders, [10], context.Clock.GetUtcNow());
        db.ChangeTracker.Clear();
        var waiting = await db.SendingGroups.AsNoTracking().SingleAsync();
        Assert.AreEqual(SendingGroupStatus.WaitingForQuotaReset, waiting.Status);
        Assert.AreEqual(context.Clock.GetUtcNow().AddDays(1).UtcDateTime, waiting.ResumeAtUtc);
        sender.ClearQuotaBlock();
        await SendingQuotaStatus.SynchronizeAsync(db, senders, [10], context.Clock.GetUtcNow());
        var resumed = await db.SendingGroups.AsNoTracking().SingleAsync();
        Assert.AreEqual(SendingGroupStatus.Sending, resumed.Status);
        Assert.IsNull(resumed.ResumeAtUtc);
    }

    [TestMethod]
    public async Task MissingNumericAndBooleanFields_InheritWhileExplicitZeroAndFalseRemainValues()
    {
        await using var context = await LimitTestContext.CreateAsync();
        await context.PolicyAsync();
        await context.SetAsync(
            AppSettingType.Organization,
            10,
            new JObject
            {
                ["minSenderAccountCooldownSecond"] = 1700,
                ["maxSenderAccountCooldownSecond"] = 1900,
                ["maxSendCountPerEmailDay"] = 50,
                ["allowDuplicateSending"] = true
            }
        );
        await context.SetAsync(
            AppSettingType.User,
            30,
            new JObject { ["maxSendCountPerEmailDay"] = JValue.CreateNull() }
        );
        var manager = new AppSettingsManager(context.Cache);
        var inherited = await manager.GetSetting<SendingSetting>(context.Database.Db, 30);
        Assert.AreEqual(1700, inherited.MinSenderAccountCooldownSecond);
        Assert.AreEqual(1900, inherited.MaxSenderAccountCooldownSecond);
        Assert.AreEqual(50, inherited.MaxSendCountPerEmailDay);
        Assert.IsTrue(inherited.AllowDuplicateSending);
        await context.SetAsync(
            AppSettingType.User,
            30,
            new JObject { ["maxSendCountPerEmailDay"] = 0, ["allowDuplicateSending"] = false }
        );
        var explicitValues = await manager.GetSetting<SendingSetting>(context.Database.Db, 30);
        Assert.AreEqual(0, explicitValues.MaxSendCountPerEmailDay);
        Assert.IsFalse(explicitValues.AllowDuplicateSending);
        var policy = await context.PolicyAsync();
        Assert.AreEqual(
            50,
            policy.Scopes.Single(scope => scope.Type == AppSettingType.Organization).DailyLimit
        );
    }

    [TestMethod]
    public async Task DailyQuota_UsesStrictestPositiveCapAndResetsAtUtcDayBoundary()
    {
        await using var context = await LimitTestContext.CreateAsync();
        await context.SetAsync(
            AppSettingType.Organization,
            10,
            new JObject { ["maxSendCountPerEmailDay"] = 50 }
        );
        await context.SetAsync(
            AppSettingType.User,
            30,
            new JObject { ["maxSendCountPerEmailDay"] = 100 }
        );
        var policy = await context.PolicyAsync();
        var sender = SendCoreTestEntityFactory.CreateSenderAccountAddress(configure: account =>
        {
            account.MaxSendCountPerDay = 200;
            account.SentTotalToday = 50;
            account.SentCountDateUtc = DateOnly.FromDateTime(context.Clock.GetUtcNow().UtcDateTime);
        });
        var blocked = SendRateAdmission.CheckDailyQuota(policy, sender, context.Clock.GetUtcNow());
        Assert.IsNotNull(blocked);
        Assert.AreEqual(context.Clock.GetUtcNow().AddDays(1), blocked.RetryAtUtc);
        context.Clock.Advance(TimeSpan.FromDays(1));
        Assert.IsNull(SendRateAdmission.CheckDailyQuota(policy, sender, context.Clock.GetUtcNow()));
    }

    [TestMethod]
    public async Task DisabledChildScope_CannotDisableParentConstraint()
    {
        await using var context = await LimitTestContext.CreateAsync();
        await context.SetAsync(
            AppSettingType.Organization,
            10,
            new JObject { ["maxCountPerIPDomainHour"] = 100 }
        );
        await context.SetAsync(
            AppSettingType.User,
            30,
            new JObject { ["status"] = (int)AppSettingStatus.Disabled }
        );
        var policy = await context.PolicyAsync();
        Assert.IsFalse(policy.Scopes.Any(scope => scope.Type == AppSettingType.User));
        Assert.AreEqual(
            100,
            policy.Scopes.Single(scope => scope.Type == AppSettingType.Organization).HourlyLimit
        );
    }
}
