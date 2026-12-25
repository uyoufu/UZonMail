using Newtonsoft.Json.Linq;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Limits;
using UzonMail.DB.SQL.Core.Settings;

namespace UzonMailDotNET.Test.UzonMail.Core.SendCore.Limits;

[TestClass]
public sealed class SendRateLimiterTests
{
    [TestMethod]
    public async Task SixSenders_EachWaitsForItsOwnCooldown()
    {
        await using var context = await LimitTestContext.CreateAsync();
        await context.SetAsync(
            AppSettingType.Organization,
            10,
            new JObject
            {
                ["minSenderAccountCooldownSecond"] = 1700,
                ["maxSenderAccountCooldownSecond"] = 1900
            }
        );
        var policy = await context.PolicyAsync();
        var limiter = new SendRateLimiter(context.Clock);
        foreach (var id in Enumerable.Range(1, 6))
            Assert.IsTrue(
                limiter.TryAcquire(policy, new(30, id), $"sender{id}@test.com", "direct").IsAllowed
            );
        context.Clock.Advance(TimeSpan.FromSeconds(1699));
        foreach (var id in Enumerable.Range(1, 6))
            Assert.IsFalse(
                limiter.TryAcquire(policy, new(30, id), $"sender{id}@test.com", "direct").IsAllowed
            );
        context.Clock.Advance(TimeSpan.FromSeconds(201));
        foreach (var id in Enumerable.Range(1, 6))
            Assert.IsTrue(
                limiter.TryAcquire(policy, new(30, id), $"sender{id}@test.com", "direct").IsAllowed
            );
    }

    [TestMethod]
    public async Task OrganizationRate_IsSharedByUsersAndUserZeroDoesNotBypassIt()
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
            new JObject { ["maxCountPerIPDomainHour"] = 0 }
        );
        var first = await context.PolicyAsync();
        var second = await context.PolicyAsync(31);
        var limiter = new SendRateLimiter(context.Clock);
        Assert.IsTrue(limiter.TryAcquire(first, new(30, 1), "a@test.com", "direct").IsAllowed);
        var denied = limiter.TryAcquire(second, new(31, 2), "b@TEST.COM", "direct");
        Assert.IsFalse(denied.IsAllowed);
        Assert.AreEqual(context.Clock.GetUtcNow().AddSeconds(36), denied.RetryAtUtc);
        context.Clock.Advance(TimeSpan.FromSeconds(36));
        Assert.IsTrue(limiter.TryAcquire(second, new(31, 2), "b@test.com", "direct").IsAllowed);
    }

    [TestMethod]
    public async Task SystemRate_SharedAcrossOrganizations_AndRejectedAcquireDoesNotConsumeOtherLayers()
    {
        await using var context = await LimitTestContext.CreateAsync();
        await context.SetAsync(
            AppSettingType.System,
            0,
            new JObject
            {
                ["minSenderAccountCooldownSecond"] = 0,
                ["maxSenderAccountCooldownSecond"] = 0,
                ["maxCountPerIPDomainHour"] = 100
            }
        );
        await context.SetAsync(
            AppSettingType.User,
            31,
            new JObject { ["maxCountPerIPDomainHour"] = 60 }
        );
        var first = await context.PolicyAsync();
        var second = await context.PolicyAsync(31, 11);
        var limiter = new SendRateLimiter(context.Clock);
        Assert.IsTrue(limiter.TryAcquire(first, new(30, 1), "a@test.com", "direct").IsAllowed);
        Assert.IsFalse(limiter.TryAcquire(second, new(31, 2), "b@test.com", "direct").IsAllowed);
        context.Clock.Advance(TimeSpan.FromSeconds(36));
        Assert.IsTrue(limiter.TryAcquire(second, new(31, 2), "b@test.com", "direct").IsAllowed);
        context.Clock.Advance(TimeSpan.FromSeconds(36));
        Assert.IsFalse(limiter.TryAcquire(second, new(31, 2), "b@test.com", "direct").IsAllowed);
        Assert.IsTrue(limiter.TryAcquire(first, new(30, 1), "a@test.com", "direct").IsAllowed);
    }

    [TestMethod]
    public async Task RouteAndDomainAreIndependent_AndConcurrentAdmissionsCannotBurst()
    {
        await using var context = await LimitTestContext.CreateAsync();
        await context.SetAsync(
            AppSettingType.Organization,
            10,
            new JObject { ["maxCountPerIPDomainHour"] = 100 }
        );
        var policy = await context.PolicyAsync();
        var limiter = new SendRateLimiter(context.Clock);
        var results = await Task.WhenAll(
            Enumerable
                .Range(1, 100)
                .Select(id =>
                    Task.Run(
                        () => limiter.TryAcquire(policy, new(30, id), $"a{id}@test.com", "direct")
                    )
                )
        );
        Assert.AreEqual(1, results.Count(result => result.IsAllowed));
        Assert.IsTrue(limiter.TryAcquire(policy, new(30, 101), "a@test.com", "proxy").IsAllowed);
        Assert.IsTrue(limiter.TryAcquire(policy, new(30, 102), "a@other.com", "direct").IsAllowed);
    }

    [TestMethod]
    public async Task PolicyChange_ReevaluatesExistingCooldownAndNotifiesScheduler()
    {
        await using var context = await LimitTestContext.CreateAsync();
        await context.SetAsync(
            AppSettingType.Organization,
            10,
            new JObject
            {
                ["minSenderAccountCooldownSecond"] = 1700,
                ["maxSenderAccountCooldownSecond"] = 1700
            }
        );
        var limiter = new SendRateLimiter(context.Clock);
        var first = await context.PolicyAsync();
        Assert.IsTrue(limiter.TryAcquire(first, new(30, 1), "a@test.com", "direct").IsAllowed);
        Assert.IsFalse(limiter.PeekSender(first, new(30, 1)).IsAllowed);
        var changes = 0;
        context.Policies.Changed += () => changes++;
        await context.SetAsync(
            AppSettingType.Organization,
            10,
            new JObject
            {
                ["minSenderAccountCooldownSecond"] = 0,
                ["maxSenderAccountCooldownSecond"] = 0
            }
        );
        var updated = await context.PolicyAsync();
        Assert.AreNotSame(first, updated);
        Assert.AreEqual(1, changes);
        Assert.IsTrue(limiter.PeekSender(updated, new(30, 1)).IsAllowed);
    }

    [TestMethod]
    public void Deferral_DoesNotBecomeFailureOrExhaustRetries()
    {
        var retryAt = DateTimeOffset.UtcNow.AddHours(1);
        var decision = SendAttemptDecisionPolicy.Decide(
            TransportResult.Deferred(retryAt, "rate"),
            99,
            0,
            null
        );
        Assert.AreEqual(SendAttemptDisposition.Deferred, decision.Disposition);
        Assert.AreEqual(retryAt, decision.RetryAtUtc);
        Assert.IsFalse(decision.IsTerminal);
    }
}
