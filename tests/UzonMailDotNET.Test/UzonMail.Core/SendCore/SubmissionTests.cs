using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using UzonMail.CorePlugin.Services.Config;
using UzonMail.CorePlugin.Services.EmailDecorator;
using UzonMail.CorePlugin.Services.EmailVerification;
using UzonMail.CorePlugin.Services.HostedServices;
using UzonMail.CorePlugin.Services.SendCore;
using UzonMail.CorePlugin.Services.SendCore.Contexts;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Interfaces;
using UzonMail.CorePlugin.Services.SendCore.Limits;
using UzonMail.CorePlugin.Services.SendCore.Networking;
using UzonMail.CorePlugin.Services.SendCore.Proxies;
using UzonMail.CorePlugin.Services.SendCore.Reading;
using UzonMail.CorePlugin.Services.SendCore.ResponsibilityChains;
using UzonMail.CorePlugin.Services.SendCore.Runtime;
using UzonMail.CorePlugin.Services.SendCore.Sender;
using UzonMail.CorePlugin.Services.SendCore.SenderAccounts;
using UzonMail.CorePlugin.Services.SendCore.Transport;
using UzonMail.CorePlugin.Services.SendCore.Utils;
using UzonMail.CorePlugin.Services.SendCore.WaitList;
using UzonMail.CorePlugin.Services.Settings;
using UzonMail.CorePlugin.Services.Settings.Model;
using UzonMail.DB.Managers.Cache;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.DB.SQL.Core.Settings;
using UzonMail.Utils.Web.ResponseModel;
using UzonMailDotNET.Test.UzonMail.Core.SendCore.Support;

namespace UzonMailDotNET.Test.UzonMail.Core.SendCore;

[TestClass]
public sealed class SubmissionTests
{
    [TestMethod]
    [DataRow(SendingProtocol.Smtp, SendFailureKind.RecipientPermanent)]
    [DataRow(SendingProtocol.Smtp, SendFailureKind.RecipientTemporary)]
    [DataRow(SendingProtocol.MicrosoftGraph, SendFailureKind.RecipientBatch)]
    public async Task Submit_OnlyRetriesOrRejectsTheAffectedRecipient(
        SendingProtocol protocol,
        SendFailureKind kind
    )
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var db = database.Db;
        var sender = SendCoreTestEntityFactory.CreateSenderAccountAddress(configure: x =>
            x.Protocol = protocol
        );
        var source = new SendingItem
        {
            UserId = 30,
            Id = 1,
            SendingGroupId = 10,
            Status = SendingItemStatus.Pending,
            Recipients = [new() { Email = "bad@test.com" }],
            CC = [new() { Email = "ok@test.com" }],
            BCC = [new() { Email = "hidden@test.com" }]
        };
        db.Add(SendCoreTestEntityFactory.CreateUser(30, 1));
        db.Add(
            new SendingGroup
            {
                Id = 10,
                UserId = 30,
                Subjects = "Test",
                Body = "body"
            }
        );
        db.Add(source);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var transport = new Capture(protocol, kind);
        await using var services = CreateServices(db, transport);
        var tasks = services.GetRequiredService<GroupTasksManager>();
        var group = await db.SendingGroups.AsNoTracking().SingleAsync();
        Assert.IsTrue(
            await tasks.AddSendingGroup(services.GetRequiredService<SendingContext>(), group)
        );
        await SubmitAsync(services, sender);
        await VerifyAsync(db, transport, kind);
    }

    [TestMethod]
    public async Task Recovery_LegacyPendingIsSubmittedOnceAcrossRepeatedRecovery()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var db = database.Db;
        var transport = new Capture(SendingProtocol.Smtp, SendFailureKind.None);
        await using var services = await CreateRecoveryServicesAsync(db, transport);
        var recovery = new SendCoreRecoveryService(
            db,
            services.GetRequiredService<ISendingGroupCommandService>()
        );
        await recovery.ExecuteAsync(default);
        await recovery.ExecuteAsync(default);
        var tasks = services.GetRequiredService<GroupTasksManager>();
        Assert.IsTrue(tasks.TryGetUserTasksPool(30, out var pool));
        Assert.AreEqual(1, pool!.Count);
        Assert.AreEqual(1, pool.GetTasks().Single().ReadyCount);
        Assert.HasCount(
            1,
            services.GetRequiredService<RecordingHubContext>().Client.GroupProgressMessages
        );
        var sender = services.GetRequiredService<SenderAccountsManager>().Values.Single();
        await SubmitAsync(services, sender);
        CollectionAssert.AreEqual(new[] { "legacy@test.com" }, transport.Messages);
        Assert.AreEqual(1, await db.SendingSubmissions.CountAsync(x => x.Accepted));
        Assert.AreEqual(
            SendingItemStatus.Success,
            (await db.SendingItems.AsNoTracking().SingleAsync()).Status
        );
        Assert.AreEqual(
            RecipientDeliveryStatus.Accepted,
            (await db.SendingItemRecipients.AsNoTracking().SingleAsync()).DeliveryStatus
        );
    }

    [TestMethod]
    [DataRow(SendingGroupStatus.Pause)]
    [DataRow(SendingGroupStatus.Cancel)]
    public async Task Recovery_StopsWhenGroupChangesAfterSnapshot(SendingGroupStatus status)
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var db = database.Db;
        var transport = new Capture(SendingProtocol.Smtp, SendFailureKind.None);
        await using var services = await CreateRecoveryServicesAsync(db, transport);
        var commands = new StopBeforeRegistration(
            db,
            services.GetRequiredService<ISendingGroupCommandService>(),
            status
        );
        await new SendCoreRecoveryService(db, commands).ExecuteAsync(default);
        Assert.IsTrue(commands.Triggered);
        var group = await db.SendingGroups.AsNoTracking().SingleAsync();
        Assert.AreEqual(status, group.Status);
        Assert.AreEqual("手动停止", group.StatusReason);
        Assert.AreEqual(DateTime.MinValue, group.SendStartDate);
        Assert.AreEqual(
            status == SendingGroupStatus.Pause
                ? SendingItemStatus.Pending
                : SendingItemStatus.Cancel,
            (await db.SendingItems.AsNoTracking().SingleAsync()).Status
        );
        Assert.IsEmpty(transport.Messages);
        Assert.AreEqual(0, await db.SendingSubmissions.CountAsync());
        Assert.AreEqual(0, services.GetRequiredService<SendItemReaderPool>().ActiveReaderCount);
        Assert.AreEqual(0, services.GetRequiredService<SenderAccountsManager>().Count);
        Assert.IsEmpty(
            services.GetRequiredService<RecordingHubContext>().Client.GroupProgressMessages
        );
        Assert.AreEqual(0, services.GetRequiredService<Coordinator>().Starts);
    }

    private static async Task<ServiceProvider> CreateRecoveryServicesAsync(
        SqlContext db,
        Capture transport,
        bool pauseDuringInitialization = false
    )
    {
        var sender = SendCoreTestEntityFactory.CreateSenderAccountAddress();
        sender.SenderAccount.EmailAccount.EmailGroup = new EmailGroup
        {
            UserId = 30,
            Category = EmailGroupCategory.EmailAccount
        };
        db.Add(SendCoreTestEntityFactory.CreateUser(30, 1));
        db.Add(
            new SendingGroup
            {
                Id = 10,
                UserId = 30,
                Status = SendingGroupStatus.Sending,
                Subjects = "Test",
                Body = "body",
                SenderAccounts = [sender.SenderAccount]
            }
        );
        db.Add(
            new SendingItem
            {
                Id = 1,
                UserId = 30,
                SendingGroupId = 10,
                Status = SendingItemStatus.Pending,
                Recipients = [new() { Email = "legacy@test.com" }]
            }
        );
        db.Add(
            new SendingItemRecipient
            {
                SendingItemId = 1,
                RecipientEmail = "legacy@test.com",
                DeliveryStatus = RecipientDeliveryStatus.Legacy
            }
        );
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return CreateServices(db, transport, pauseDuringInitialization);
    }

    private static ServiceProvider CreateServices(
        SqlContext db,
        Capture transport,
        bool pauseDuringInitialization = false
    )
    {
        var services = new ServiceCollection();
        if (pauseDuringInitialization)
            services.AddSingleton<ISendItemPageSource>(new PauseDuringInitialization(db));
        else
            services.AddSingleton<ISendItemPageSource, EfSendItemPageSource>();
        var options = Options.Create(new DBCacheOptions());
        var cache = new DBCacheManager(options);
        var settings = new AppSettingsManager(cache);
        var store = new DeliveryStore(
            db,
            TimeProvider.System,
            new RecipientContactFailureGroupService(db)
        );
        services
            .AddSingleton(db)
            .AddSingleton<IDBCacheManager>(_ => cache)
            .AddSingleton(store)
            .AddSingleton<SenderAccountsManager>()
            .AddSingleton<IProxiesManager, ProxiesManager>()
            .AddSingleton<RecipientBatch>()
            .AddSingleton<MimeMessageDecorateService>()
            .AddSingleton<INetworkRouteResolver>(p => new NetworkRouteResolver(p, null!))
            .AddSingleton<ISendItemPreparer>(p => new SendItemPreparer(
                settings,
                new SendAttachmentResolver(db),
                new EmailContentDecorateService(p)
            ))
            .AddSingleton(new EmailSendersManager([transport]))
            .AddSingleton(
                new SendRateAdmission(
                    new SendingLimitPolicies(cache, new SendingSettingsChanges()),
                    new SendRateLimiter(new AdvancingClock()),
                    TimeProvider.System
                )
            );
        AddSchedulingServices(services, db, cache, options);
        return services.BuildServiceProvider();
    }

    private static void AddSchedulingServices(
        ServiceCollection services,
        SqlContext db,
        DBCacheManager cache,
        IOptions<DBCacheOptions> options
    )
    {
        services
            .AddSingleton(new RecordingHubContext())
            .AddTransient(p => new SendingContext(
                p,
                p.GetRequiredService<RecordingHubContext>(),
                db
            ))
            .AddSingleton<Coordinator>()
            .AddSingleton<ISendingWorkerCoordinator>(p => p.GetRequiredService<Coordinator>())
            .AddSingleton<UserGroupTasksPools>()
            .AddSingleton(Options.Create(new SendingQuotaOptions()))
            .AddSingleton(Options.Create(new SendItemReaderOptions()))
            .AddSingleton(Options.Create(new SenderAccountSupplyOptions()))
            .AddSingleton<GroupTasksManager>()
            .AddSingleton<SendItemReaderPool>()
            .AddSingleton<ISendItemReaderPool>(p => p.GetRequiredService<SendItemReaderPool>())
            .AddSingleton<ISendLeaseStore, InMemorySendLeaseStore>()
            .AddSingleton<ISendPayloadReader, EfSendPayloadReader>()
            .AddSingleton(TimeProvider.System)
            .AddSingleton(new SenderAccountRuntimeFactory(null!, null!))
            .AddSingleton(_ => new EmailTemplateCacheLeaseManager(
                cache,
                options,
                TimeProvider.System
            ))
            .AddSingleton<ISendingGroupCommandService>(p => new SendingGroupCommandService(
                db,
                new DebugConfig(new ConfigurationBuilder().Build()),
                null!,
                null!,
                p.GetRequiredService<Coordinator>(),
                p.GetRequiredService<GroupTasksManager>(),
                p.GetRequiredService<SenderAccountsManager>(),
                null!,
                p
            ))
            .AddTransient<GroupTask>();
    }

    private static async Task SubmitAsync(ServiceProvider services, SenderEmailAddress sender)
    {
        var context = services.GetRequiredService<SendingContext>().SetSenderAccount(sender);
        var tasks = services.GetRequiredService<GroupTasksManager>();
        try
        {
            Assert.IsNotNull(await tasks.GetEmailItem(context));
            var task = context.GroupTask;
            Assert.IsNotNull(task);
            await new LocalEmailSendingHandler(
                services.GetRequiredService<EmailSendersManager>(),
                new PreparedSendItemValidator(),
                services.GetRequiredService<SendRateAdmission>()
            ).Execute(context);
            await new EmailItemUpdateHandler(services.GetRequiredService<DeliveryStore>()).Execute(
                context
            );
            Assert.AreEqual(0, task.ActiveCount);
            if (task.ShouldDispose)
            {
                var next = services.GetRequiredService<SendingContext>().SetSenderAccount(sender);
                Assert.IsNull(await tasks.GetEmailItem(next));
            }
        }
        finally
        {
            if (context.AcquiredLease is { } lease)
                context.GroupTask?.ReleaseUnfinished(lease);
            await tasks.RemoveSendingGroupTaskAsync(sender.UserId, 10);
        }
    }

    [TestMethod]
    public async Task Recovery_PauseDuringInitializationReleasesReaderAndSender()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var db = database.Db;
        var transport = new Capture(SendingProtocol.Smtp, SendFailureKind.None);
        await using var services = await CreateRecoveryServicesAsync(
            db,
            transport,
            pauseDuringInitialization: true
        );
        var recovery = new SendCoreRecoveryService(
            db,
            services.GetRequiredService<ISendingGroupCommandService>()
        );
        await recovery.ExecuteAsync(default);
        Assert.AreEqual(
            SendingGroupStatus.Pause,
            (await db.SendingGroups.AsNoTracking().SingleAsync()).Status
        );
        Assert.AreEqual(0, services.GetRequiredService<SendItemReaderPool>().ActiveReaderCount);
        Assert.AreEqual(0, services.GetRequiredService<SenderAccountsManager>().Count);
        Assert.IsTrue(
            services.GetRequiredService<GroupTasksManager>().TryGetUserTasksPool(30, out var pool)
        );
        Assert.IsTrue(pool!.IsEmpty);
        Assert.AreEqual(0, services.GetRequiredService<Coordinator>().Starts);
        Assert.IsEmpty(transport.Messages);
    }

    private sealed class PauseDuringInitialization(SqlContext db) : ISendItemPageSource
    {
        public async Task<IReadOnlyList<SendItemDescriptor>> ReadPageAsync(
            SendItemPageRequest request,
            CancellationToken cancellationToken
        )
        {
            await SendingGroupUpdater.UpdateStatusesAsync(
                db,
                [request.SendingGroupId],
                SendingGroupStatus.Pause,
                "手动暂停"
            );
            return await new EfSendItemPageSource(db).ReadPageAsync(request, cancellationToken);
        }
    }

    private sealed class Coordinator : ISendingWorkerCoordinator
    {
        public int RunningTasksCount => 0;
        public int Starts { get; private set; }

        public void RegisterTenant(long userId, long organizationId) { }

        public Task StartSendingAsync(CancellationToken cancellationToken = default)
        {
            Starts++;
            return Task.CompletedTask;
        }
    }

    private sealed class StopBeforeRegistration(
        SqlContext db,
        ISendingGroupCommandService inner,
        SendingGroupStatus status
    ) : ISendingGroupCommandService
    {
        public bool Triggered { get; private set; }

        public async Task SendNow(SendingGroup group, List<long>? sendItemIds = null)
        {
            Triggered = true;
            await SendingGroupUpdater.UpdateStatusesAsync(db, [group.Id], status, "手动停止");
            await inner.SendNow(group, sendItemIds);
        }

        public Task<ResponseResult<SendingGroup>> StartSending(SendingGroup group) =>
            inner.StartSending(group);

        public Task RemoveSendingGroupTask(SendingGroup group, string reason) =>
            inner.RemoveSendingGroupTask(group, reason);
    }

    private static async Task VerifyAsync(SqlContext db, Capture transport, SendFailureKind kind)
    {
        db.ChangeTracker.Clear();
        var source = await db.SendingItems.SingleAsync();
        var rows = await db.SendingItemRecipients.ToListAsync();
        var submissions = await db.SendingSubmissions.ToListAsync();
        Assert.AreEqual("bad@test.com", source.Recipients.Single().Email);
        Assert.AreEqual("hidden@test.com", source.BCC!.Single().Email);
        Assert.AreEqual(
            2,
            rows.Count(x => x.DeliveryStatus == RecipientDeliveryStatus.Accepted),
            $"{source.Status} {source.SendResult}, {submissions.Count} submissions, {string.Join(",", rows.Select(x => x.DeliveryStatus))}"
        );
        Assert.HasCount(transport.Messages.Count, submissions);
        Assert.AreEqual(
            submissions.Count,
            submissions.Select(x => x.InternetMessageIdKey).Distinct().Count()
        );
        Assert.AreEqual(submissions.Count, submissions.Select(x => x.ObjectId).Distinct().Count());
        Assert.AreEqual(1, submissions.Count(x => x.Accepted));
        Assert.AreEqual(
            "ok@test.com,hidden@test.com",
            submissions.Single(x => x.Accepted).Recipients
        );
        Assert.AreEqual("ok@test.com,hidden@test.com", transport.Messages.Last());
        var temporary = kind == SendFailureKind.RecipientTemporary;
        Assert.AreEqual(
            temporary ? SendingItemStatus.Pending : SendingItemStatus.PartialSuccess,
            source.Status
        );
        Assert.AreEqual(temporary, source.RetryAtUtc.HasValue);
        Assert.AreEqual(
            temporary ? RecipientDeliveryStatus.TemporaryFailure : RecipientDeliveryStatus.Rejected,
            rows.Single(x => x.RecipientEmail == "bad@test.com").DeliveryStatus
        );
        Assert.HasCount(kind == SendFailureKind.RecipientBatch ? 3 : 2, submissions);
    }

    // 模拟发件间隔到期，避免依赖真实时间或禁用限速。
    private sealed class AdvancingClock : TimeProvider
    {
        private int _ticks;

        public override DateTimeOffset GetUtcNow() =>
            DateTimeOffset.UtcNow.AddMinutes(Interlocked.Increment(ref _ticks));
    }

    private sealed class Capture(SendingProtocol protocol, SendFailureKind kind) : IEmailTransport
    {
        public SendingProtocol Type => protocol;
        public List<string> Messages { get; } = [];

        public Task<TransportResult> SendAsync(
            TransportRequest request,
            CancellationToken cancellationToken = default
        )
        {
            var message = request.Message;
            var addresses = message
                .To.Mailboxes.Concat(message.Cc.Mailboxes)
                .Concat(message.Bcc.Mailboxes)
                .Select(x => x.Address);
            Messages.Add(string.Join(",", addresses));
            return Task.FromResult(
                kind != SendFailureKind.None && message.To.Count > 0
                    ? TransportResult.Failure(
                        kind,
                        "拒收",
                        rejectedRecipientEmail: kind == SendFailureKind.RecipientBatch
                            ? null
                            : "bad@test.com"
                    )
                    : TransportResult.Success()
            );
        }

        public Task<TransportResult> ValidateAsync(
            IServiceProvider provider,
            SenderEmailAddress sender,
            CancellationToken token = default
        ) => Task.FromResult(TransportResult.Success());
    }
}
