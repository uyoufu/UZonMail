using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MimeKit;
using Newtonsoft.Json.Linq;
using UzonMail.CorePlugin.Controllers.Emails.DTOs;
using UzonMail.CorePlugin.Services.EmailDecorator;
using UzonMail.CorePlugin.Services.Emails;
using UzonMail.CorePlugin.Services.SendCore;
using UzonMail.CorePlugin.Services.SendCore.Contexts;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Limits;
using UzonMail.CorePlugin.Services.SendCore.Networking;
using UzonMail.CorePlugin.Services.SendCore.Reading;
using UzonMail.CorePlugin.Services.SendCore.ResponsibilityChains;
using UzonMail.CorePlugin.Services.SendCore.Sender;
using UzonMail.CorePlugin.Services.SendCore.Sender.Smtp;
using UzonMail.CorePlugin.Services.SendCore.SenderAccounts;
using UzonMail.CorePlugin.Services.SendCore.Transport;
using UzonMail.CorePlugin.Services.SendCore.WaitList;
using UzonMail.CorePlugin.Services.Settings;
using UzonMail.CorePlugin.Services.Settings.Model;
using UzonMail.DB.Managers.Cache;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.DB.SQL.Core.Files;
using UzonMail.DB.SQL.Core.Organization;
using UzonMail.DB.SQL.Core.Settings;
using UzonMail.Utils.Results;
using UzonMailDotNET.Test.UzonMail.Core.SendCore.Support;

namespace UzonMailDotNET.Test.UzonMail.Core.SendCore;

[TestClass]
public sealed class ReplyToSendingTests
{
    private const long OwnerId = 30;
    private const long SenderId = 20;
    private const long ItemId = 1;
    private const string SenderEmail = "sender-20@test.com";
    private const string RecipientEmail = "recipient@test.com";
    private const string PreviousReply = "old@test.com";

    [TestMethod]
    [DataRow(SenderEmailAddressType.Shared)]
    [DataRow(SenderEmailAddressType.Specific)]
    public async Task SavedAddressReachesSmtpForLoadedAndNewSender(SenderEmailAddressType type)
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var group = await SeedAsync(database.Db, type);
        var loadedSender = CreateRuntimeSender(type, PreviousReply);
        var reader = new EfSendPayloadReader();
        var beforeSave = await reader.ReadAsync(database.Db, ItemId, SenderId);
        Assert.IsNotNull(beforeSave);
        await SaveReplyToAsync(database.Db, "first@test.com; first@test.com，second@test.com;");

        var afterSave = await reader.ReadAsync(database.Db, ItemId, SenderId);
        Assert.IsNotNull(afterSave);
        var oldMessage = await SendToCaptureAsync(database.Db, group, loadedSender, beforeSave);
        AssertAddresses(oldMessage, PreviousReply);

        var updatedMessage = await SendToCaptureAsync(database.Db, group, loadedSender, afterSave);
        AssertAddresses(updatedMessage, "first@test.com", "second@test.com");

        var freshSender = CreateRuntimeSender(type, afterSave.ReplyToEmails);
        var freshMessage = await SendToCaptureAsync(database.Db, group, freshSender, afterSave);
        AssertAddresses(freshMessage, "first@test.com", "second@test.com");
    }

    [TestMethod]
    [DataRow(" , fallback@test.com; ", "fallback@test.com")]
    [DataRow(" ; ", null)]
    public async Task ClearedAddressUsesGlobalSettingOrOmitsHeader(string global, string? expected)
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var db = database.Db;
        var group = await SeedAsync(db, SenderEmailAddressType.Shared);
        var sender = CreateRuntimeSender(SenderEmailAddressType.Shared, PreviousReply);
        await SaveReplyToAsync(db, null);
        db.AppSettings.Add(
            new AppSetting
            {
                Type = AppSettingType.System,
                Key = nameof(SendingSetting),
                Json = new JObject { ["replyToEmails"] = global },
            }
        );
        await db.SaveChangesAsync();

        var payload = await new EfSendPayloadReader().ReadAsync(db, ItemId, SenderId);
        Assert.IsNotNull(payload);
        var message = await SendToCaptureAsync(db, group, sender, payload);
        AssertAddresses(message, expected is null ? [] : [expected]);
    }

    [TestMethod]
    public async Task PayloadReadsReplyToAndAttachmentsInOneCommand()
    {
        var counter = new ReadCommandCounter();
        await using var database = await SqliteTestDatabase.CreateAsync(counter);
        var db = database.Db;
        await SeedAsync(db, SenderEmailAddressType.Shared);
        var item = await db.SendingItems.SingleAsync();
        var owner = await db.Users.SingleAsync();
        item.Attachments =
        [
            CreateAttachment(owner, "first.txt"),
            CreateAttachment(owner, "second.txt")
        ];
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var reader = new EfSendPayloadReader();
        var commandsBeforeRead = counter.Count;
        var payload = await reader.ReadAsync(db, ItemId, SenderId);
        Assert.AreEqual(1, counter.Count - commandsBeforeRead);
        Assert.IsNotNull(payload);
        Assert.AreEqual(PreviousReply, payload.ReplyToEmails);
        CollectionAssert.AreEquivalent(
            new[] { "first.txt", "second.txt" },
            payload.Item.Attachments?.Select(x => x.FileName).ToArray()
        );
        Assert.IsEmpty(db.ChangeTracker.Entries());
    }

    [TestMethod]
    public async Task PayloadScopesReplyToByItemOwner()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var db = database.Db;
        await SeedAsync(db, SenderEmailAddressType.Shared);
        var otherOwner = SendCoreTestEntityFactory.CreateUser(31, 1);
        db.Add(otherOwner);
        db.Add(
            new SenderAccount
            {
                Id = 21,
                EmailAccount = new EmailAccount
                {
                    UserId = otherOwner.Id,
                    Email = "other@test.com",
                    EmailGroup = new EmailGroup
                    {
                        UserId = otherOwner.Id,
                        Category = EmailGroupCategory.EmailAccount,
                    },
                },
                ReplyToEmails = "foreign@test.com",
            }
        );
        await db.SaveChangesAsync();
        var reader = new EfSendPayloadReader();
        var foreignPayload = await reader.ReadAsync(db, ItemId, 21);
        Assert.IsNotNull(foreignPayload);
        Assert.IsNull(foreignPayload.ReplyToEmails);
        Assert.IsNull(await reader.ReadAsync(db, 99, SenderId));
    }

    [TestMethod]
    public void PayloadQueryTranslatesOnPostgreSql()
    {
        var options = new DbContextOptionsBuilder<SqlContext>()
            .UseNpgsql("Host=localhost;Database=uzonmail_translation_test")
            .Options;
        using var db = new SqlContext(options);
        var sql = EfSendPayloadReader.BuildQuery(db, ItemId, SenderId).Take(1).ToQueryString();
        StringAssert.Contains(sql, "\"ReplyToEmails\"");
        StringAssert.Contains(sql, "\"SenderAccounts\"");
        StringAssert.Contains(sql, "\"EmailAccounts\"");
        StringAssert.Contains(sql, "\"FileUsages\"");
    }

    private static SenderEmailAddress CreateRuntimeSender(
        SenderEmailAddressType type,
        string? replyTo
    ) =>
        SendCoreTestEntityFactory.CreateSenderAccountAddress(
            type: type,
            sendingItemIds: type == SenderEmailAddressType.Specific ? [ItemId] : null,
            configure: sender => sender.ReplyToEmails = replyTo
        );

    private static async Task<SendingGroup> SeedAsync(SqlContext db, SenderEmailAddressType type)
    {
        db.Add(SendCoreTestEntityFactory.CreateUser(OwnerId, 1));
        var account = new EmailAccount
        {
            UserId = OwnerId,
            Email = SenderEmail,
            EmailGroup = new EmailGroup
            {
                Id = OwnerId,
                UserId = OwnerId,
                Category = EmailGroupCategory.EmailAccount
            },
        };
        db.Add(
            new SenderAccount
            {
                Id = SenderId,
                EmailAccount = account,
                Protocol = SendingProtocol.Smtp,
                ReplyToEmails = PreviousReply,
                Status = SenderAccountStatus.Valid,
                SmtpCredential = new SenderAccountSmtpCredential
                {
                    Host = "smtp.test.com",
                    Port = 465
                },
            }
        );
        var group = new SendingGroup { UserId = OwnerId, Body = "<p>body</p>" };
        db.Add(
            new SendingItem
            {
                Id = ItemId,
                UserId = OwnerId,
                SendingGroup = group,
                SenderAccountId = type == SenderEmailAddressType.Specific ? SenderId : 0,
                Recipients = [new EmailAddress { Email = RecipientEmail }],
            }
        );
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return group;
    }

    private static async Task SaveReplyToAsync(SqlContext db, string? replyTo)
    {
        // 使用独立上下文模拟账户 API 请求，发件端仍持有原运行时账户。
        var options = new DbContextOptionsBuilder<SqlContext>()
            .UseSqlite(db.Database.GetDbConnection())
            .Options;
        await using var writeDb = new SqlContext(options);
        var accountId = await writeDb.EmailAccounts.Select(x => x.Id).SingleAsync();
        var updated = await new EmailAccountManagementService(
            writeDb,
            null!,
            null!,
            null!
        ).UpdateAsync(
            OwnerId,
            accountId,
            new EmailAccountWriteDto
            {
                ConfigurationKind = EmailAccountConfigurationKind.Basic,
                EmailGroupId = OwnerId,
                Sender = new EmailAccountSenderCapabilityWriteDto
                {
                    IsEnabled = true,
                    ReplyToEmails = replyTo
                },
                Receiving = new EmailAccountReceivingCapabilityWriteDto { IsEnabled = false },
            }
        );
        Assert.AreEqual(replyTo, updated.Sender?.ReplyToEmails);
    }

    private static FileUsage CreateAttachment(User owner, string name) =>
        new()
        {
            OwnerUser = owner,
            FileName = name,
            Category = new FileCategory { OwnerUser = owner, Name = name },
            FileObject = new FileObject
            {
                Path = name,
                Sha256 = name.PadLeft(64, '0'),
                FileBucket = new FileBucket { RootDir = "." },
            },
        };

    private static async Task<MimeMessage> SendToCaptureAsync(
        SqlContext db,
        SendingGroup group,
        SenderEmailAddress sender,
        SendItemPayload payload
    )
    {
        var options = Options.Create(new DBCacheOptions());
        using var cache = new DBCacheManager(options);
        var settings = new AppSettingsManager(cache);
        using var services = new ServiceCollection()
            .AddSingleton(settings)
            .AddSingleton<MimeMessageDecorateService>()
            .AddSingleton<INetworkRouteResolver>(provider => new NetworkRouteResolver(
                provider,
                null!
            ))
            .BuildServiceProvider();
        var context = new SendingContext(services, null!, db).SetSenderAccount(sender);
        await using var leaseManager = new EmailTemplateCacheLeaseManager(
            cache,
            options,
            TimeProvider.System
        );
        await using var templates = new SendingGroupTemplateResolver(OwnerId, leaseManager);
        var preparer = new SendItemPreparer(
            settings,
            new SendAttachmentResolver(db),
            new EmailContentDecorateService(services)
        );
        var prepared = await preparer.PrepareAsync(context, payload, sender, group, templates, []);
        var descriptor = new SendItemDescriptor(
            payload.Item.Id,
            group.Id,
            payload.Item.SenderAccountId,
            0
        );
        var now = DateTimeOffset.UtcNow;
        var lease = new SendLease(
            Guid.NewGuid(),
            descriptor,
            new SenderAccountKey(OwnerId, sender.Id),
            now,
            now.AddMinutes(1)
        );
        context.CurrentAttempt = new SendItemExecution(lease, prepared);
        return await CaptureSmtpMessageAsync(context);
    }

    private static async Task<MimeMessage> CaptureSmtpMessageAsync(SendingContext context)
    {
        using var rateCache = new DBCacheManager(Options.Create(new DBCacheOptions()));
        var admission = new SendRateAdmission(
            new SendingLimitPolicies(rateCache, new SendingSettingsChanges()),
            new SendRateLimiter(TimeProvider.System),
            TimeProvider.System
        );
        var capture = new SmtpCapture();
        var smtp = new SmtpSender(
            new SmtpTransportFailureClassifier(),
            new SmtpConnector(),
            capture
        );
        var handler = new LocalEmailSendingHandler(
            new EmailSendersManager([smtp]),
            new PreparedSendItemValidator(),
            admission
        );
        await handler.Execute(context);

        Assert.IsTrue(context.TransportResult?.IsSuccess, context.TransportResult?.Message);
        Assert.IsNotNull(capture.Message);
        return capture.Message;
    }

    private static void AssertAddresses(MimeMessage message, params string[] replyTo)
    {
        Assert.AreEqual(SenderEmail, message.From.Mailboxes.Single().Address);
        Assert.AreEqual(RecipientEmail, message.To.Mailboxes.Single().Address);
        CollectionAssert.AreEqual(
            replyTo,
            message.ReplyTo.Mailboxes.Select(x => x.Address).ToArray()
        );
        Assert.AreEqual(replyTo.Length > 0, message.Headers.Contains(HeaderId.ReplyTo));
    }

    private sealed class ReadCommandCounter : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default
        )
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }

    private sealed class SmtpCapture : ISmtpClientsManager, ISmtpSessionLease
    {
        public MimeMessage? Message { get; private set; }
        public MailKit.Net.Proxy.IProxyClient? ProxyClient => null;
        public SmtpClientKey ClientKey => throw new NotSupportedException();
        public IReadOnlyCollection<SmtpClientKey> SmtpClientKeys => [];

        public Task<Result<ISmtpSessionLease>> AcquireSmtpSessionAsync(
            SenderEmailAddress senderAccount,
            NetworkRoute route,
            CancellationToken cancellationToken = default
        ) => Task.FromResult(Result<ISmtpSessionLease>.Success(this));

        public async Task<string> SendMessageAsync(
            MimeMessage message,
            CancellationToken cancellationToken = default
        )
        {
            using var stream = new MemoryStream();
            await message.WriteToAsync(stream, cancellationToken);
            stream.Position = 0;
            Message = await MimeMessage.LoadAsync(stream, cancellationToken);
            return "captured";
        }

        public Task<int> GetSentCountAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public void Invalidate() { }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task DisposeSmtpClientAsync(SmtpClientKey key) => Task.CompletedTask;

        public Task DisposeSmtpClientsAsync(SenderAccountKey senderAccount) => Task.CompletedTask;
    }
}
