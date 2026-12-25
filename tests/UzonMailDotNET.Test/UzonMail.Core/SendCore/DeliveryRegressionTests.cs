using System.Net;
using System.Net.Http.Headers;
using MailKit.Net.Smtp;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using UzonMail.CorePlugin.Services.EmailReceiving.Application;
using UzonMail.CorePlugin.Services.HostedServices;
using UzonMail.CorePlugin.Services.SendCore;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Interfaces;
using UzonMail.CorePlugin.Services.SendCore.Transport;
using UzonMail.CorePlugin.Services.SendCore.Transport.Failures;
using UzonMail.CorePlugin.Services.SendCore.Utils;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.ProPlugin.Services.Unsubscribe;
using UzonMail.ProPlugin.SQL;
using UzonMailDotNET.Test.UzonMail.Core.SendCore.Support;

namespace UzonMailDotNET.Test.UzonMail.Core.SendCore;

[TestClass]
public sealed class DeliveryRegressionTests
{
    [TestMethod]
    public async Task Batch_ExcludesOnlyBlockedAddressesAndPreservesBcc()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var item = new SendingItem
        {
            Id = 1,
            OrganizationId = 10,
            Recipients = [new() { Email = "blocked@test.com" }],
            CC = [new() { Email = "copy@test.com" }],
            BCC = [new() { Email = "COPY@test.com" }, new() { Email = "hidden@test.com" }]
        };
        var batch = new RecipientBatch(database.Db, [new TestFilter()]);
        await batch.PrepareAsync(item, default);
        Assert.IsEmpty(item.Recipients);
        Assert.AreEqual("copy@test.com", item.CC.Single().Email);
        Assert.AreEqual("hidden@test.com", item.BCC.Single().Email);
        Assert.AreEqual(RecipientDeliveryStatus.Unsubscribed, batch.Rows.First().DeliveryStatus);
        Assert.HasCount(4, batch.Rows);
        foreach (var row in batch.Rows.Skip(1))
            row.DeliveryStatus = RecipientDeliveryStatus.Accepted;
        Assert.AreEqual(SendingItemStatus.PartialSuccess, RecipientBatch.Status(batch.Rows));
    }

    [TestMethod]
    public async Task Batch_ReentryExcludesAcceptedAndUncertainAddresses()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var db = database.Db;
        db.SendingItemRecipients.AddRange(
            new SendingItemRecipient
            {
                SendingItemId = 1,
                RecipientEmail = "ok@test.com",
                DeliveryStatus = RecipientDeliveryStatus.Accepted
            },
            new SendingItemRecipient
            {
                SendingItemId = 1,
                RecipientEmail = "maybe@test.com",
                DeliveryStatus = RecipientDeliveryStatus.AwaitingConfirmation
            },
            new SendingItemRecipient
            {
                SendingItemId = 1,
                RecipientEmail = "retry@test.com",
                DeliveryStatus = RecipientDeliveryStatus.TemporaryFailure
            }
        );
        await db.SaveChangesAsync();
        var batch = new RecipientBatch(db, []);
        await batch.PrepareAsync(
            new SendingItem
            {
                Id = 1,
                Recipients =
                [
                    new() { Email = "ok@test.com" },
                    new() { Email = "maybe@test.com" },
                    new() { Email = "retry@test.com" }
                ]
            },
            default
        );
        CollectionAssert.AreEqual(new[] { "retry@test.com" }, batch.Addresses);
        Assert.AreEqual(SendingItemStatus.AwaitingConfirmation, RecipientBatch.Status(batch.Rows));
    }

    [TestMethod]
    [DataRow(202, SendFailureKind.None)]
    [DataRow(200, SendFailureKind.Uncertain)]
    [DataRow(302, SendFailureKind.Uncertain)]
    [DataRow(400, SendFailureKind.MessagePermanent)]
    [DataRow(401, SendFailureKind.SenderAccountPermanent)]
    [DataRow(403, SendFailureKind.MessagePermanent)]
    [DataRow(404, SendFailureKind.MessagePermanent)]
    [DataRow(408, SendFailureKind.Uncertain)]
    [DataRow(409, SendFailureKind.Transient)]
    [DataRow(413, SendFailureKind.MessagePermanent)]
    [DataRow(415, SendFailureKind.MessagePermanent)]
    [DataRow(422, SendFailureKind.MessagePermanent)]
    [DataRow(423, SendFailureKind.Transient)]
    [DataRow(429, SendFailureKind.RateLimited)]
    [DataRow(500, SendFailureKind.Uncertain)]
    [DataRow(503, SendFailureKind.Uncertain)]
    public async Task Graph_StatusDoesNotExposeServerText(int code, SendFailureKind kind)
    {
        using var response = new HttpResponseMessage((HttpStatusCode)code)
        {
            Content = new StringContent("{\"error\":{\"message\":\"sensitive\"}}")
        };
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(2));
        var result = await GraphFailureClassifier.ReadAsync(response, false, default);
        Assert.AreEqual(kind, result.FailureKind);
        Assert.AreEqual(code, result.ProtocolStatusCode);
        Assert.DoesNotContain("sensitive", result.Message);
        if (code == 429)
            Assert.IsTrue(result.RetryAtUtc > DateTimeOffset.UtcNow.AddSeconds(110));
    }

    [TestMethod]
    public async Task Graph_RecipientRejectionAndOAuthTemporaryFailureAreDistinct()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(
                "{\"error\":{\"code\":\"ErrorInvalidRecipients\",\"target\":\"bad@test.com\"}}"
            )
        };
        var result = await GraphFailureClassifier.ReadAsync(response, false, default);
        Assert.AreEqual(SendFailureKind.RecipientBatch, result.FailureKind);
        Assert.AreEqual("bad@test.com", result.RejectedRecipientEmail);
        using var unavailable = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        Assert.AreEqual(
            SendFailureKind.Transient,
            (await GraphFailureClassifier.ReadAsync(unavailable, true, default)).FailureKind
        );
    }

    [TestMethod]
    public async Task Recovery_InterruptedAttemptsRequireConfirmationAndPendingRemainsEligible()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var db = database.Db;
        var attempt = Guid.NewGuid();
        db.SendingGroups.Add(
            new SendingGroup
            {
                Id = 10,
                UserId = 30,
                Status = SendingGroupStatus.Pause
            }
        );
        db.SendingItems.AddRange(
            new SendingItem
            {
                Id = 1,
                UserId = 30,
                SendingGroupId = 10,
                Status = SendingItemStatus.Sending,
                AttemptId = attempt
            },
            new SendingItem
            {
                Id = 2,
                UserId = 30,
                SendingGroupId = 10,
                Status = SendingItemStatus.Pending
            }
        );
        db.SendingItemRecipients.Add(
            new SendingItemRecipient
            {
                SendingItemId = 1,
                AttemptId = attempt,
                RecipientEmail = "maybe@test.com",
                DeliveryStatus = RecipientDeliveryStatus.Submitting
            }
        );
        db.SendingSubmissions.Add(
            new SendingSubmission
            {
                SendingItemId = 1,
                AttemptId = attempt,
                Recipients = "maybe@test.com"
            }
        );
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var recovery = new SendCoreRecoveryService(db, null!);
        await recovery.ExecuteAsync(default);
        await recovery.ExecuteAsync(default);
        Assert.AreEqual(
            SendingItemStatus.AwaitingConfirmation,
            (await db.SendingItems.FindAsync(1L))!.Status
        );
        Assert.AreEqual(SendingItemStatus.Pending, (await db.SendingItems.FindAsync(2L))!.Status);
        Assert.IsTrue((await db.SendingSubmissions.SingleAsync()).Uncertain);
        Assert.AreEqual(
            RecipientDeliveryStatus.AwaitingConfirmation,
            (await db.SendingItemRecipients.SingleAsync()).DeliveryStatus
        );
        var counts = await SendingGroupCounts.Query(db).SingleAsync();
        Assert.AreEqual(1, counts.AwaitingConfirmationCount);
        Assert.AreEqual(0, counts.SentCount);
    }

    [TestMethod]
    public async Task Unsubscribe_SubmissionScopesAndLegacyLinksAreIndependent()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var db = database.Db;
        var options = new DbContextOptionsBuilder<SqlContextPro>()
            .UseSqlite("Data Source=:memory:")
            .Options;
        await using var pro = new SqlContextPro(options);
        await pro.Database.OpenConnectionAsync();
        await pro.Database.EnsureCreatedAsync();
        db.Users.Add(SendCoreTestEntityFactory.CreateUser(30, 10));
        db.SendingGroups.Add(new SendingGroup { Id = 10, UserId = 30 });
        db.SendingItems.Add(
            new SendingItem
            {
                Id = 1,
                UserId = 30,
                SendingGroupId = 10,
                ObjectId = "legacy"
            }
        );
        db.SendingItemRecipients.AddRange(
            new SendingItemRecipient { SendingItemId = 1, RecipientEmail = "a@test.com" },
            new SendingItemRecipient { SendingItemId = 1, RecipientEmail = "b@test.com" }
        );
        db.SendingSubmissions.AddRange(
            new SendingSubmission
            {
                ObjectId = "single",
                SendingItemId = 1,
                AttemptId = Guid.NewGuid(),
                Accepted = true,
                Recipients = "a@test.com"
            },
            new SendingSubmission
            {
                ObjectId = "multiple",
                SendingItemId = 1,
                AttemptId = Guid.NewGuid(),
                Accepted = true,
                Recipients = "b@test.com,c@test.com"
            }
        );
        await db.SaveChangesAsync();
        var service = new UnsubscribeService(db, pro, new RecipientSuppressionService(db));
        Assert.IsFalse(await service.RequiresEmailAsync("single"));
        Assert.IsTrue(await service.RequiresEmailAsync("legacy"));
        Assert.IsTrue(await service.RequiresEmailAsync("multiple"));
        await Assert.ThrowsExactlyAsync<global::UzonMail.Utils.Web.Exceptions.KnownException>(
            () => service.Unsubscribe("multiple", null, "a@test.com")
        );
        await Assert.ThrowsExactlyAsync<global::UzonMail.Utils.Web.Exceptions.KnownException>(
            () => service.Unsubscribe("multiple", null, null)
        );
        Assert.IsTrue(await service.Unsubscribe("single", null, null));
        Assert.IsTrue(await service.Unsubscribe("multiple", null, "B@test.com"));
        Assert.IsTrue(await service.Unsubscribe("multiple", null, "b@test.com"));
        Assert.AreEqual(2, await pro.UnsubscribeEmails.CountAsync());
        Assert.AreEqual(2, await db.RecipientSuppressions.CountAsync());
    }

    [TestMethod]
    [DataRow(450, "4.2.0", SendFailureKind.RecipientTemporary)]
    [DataRow(550, "5.1.1", SendFailureKind.HardBounce)]
    [DataRow(550, "5.7.1", SendFailureKind.RecipientPermanent)]
    [DataRow(552, "5.2.2", SendFailureKind.RecipientPermanent)]
    public void Smtp_OnlyExplicitAddressErrorsInvalidateTheContact(
        int code,
        string enhanced,
        SendFailureKind expected
    )
    {
        var error = new SmtpCommandException(
            SmtpErrorCode.RecipientNotAccepted,
            (SmtpStatusCode)code,
            new MailboxAddress("", "bad@test.com"),
            enhanced + " rejected"
        );
        var result = new SmtpTransportFailureClassifier().Classify(error);
        Assert.AreEqual(expected, result.FailureKind);
        Assert.AreEqual("bad@test.com", result.RejectedRecipientEmail);
    }

    [TestMethod]
    public async Task DeliveryReport_OnlyMatchesTheOriginalAttemptAndFailedAddress()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var db = database.Db;
        var attempt = Guid.NewGuid();
        db.Add(new SendingGroup { Id = 10, UserId = 30 });
        db.Add(
            new SendingItem
            {
                Id = 1,
                UserId = 30,
                SendingGroupId = 10,
                Status = SendingItemStatus.Success
            }
        );
        db.Add(
            new SendingSubmission
            {
                AttemptId = attempt,
                SendingItemId = 1,
                Accepted = true,
                Recipients = "a@test.com,b@test.com",
                InternetMessageIdKey = "original@test.com"
            }
        );
        foreach (var email in new[] { "a@test.com", "b@test.com" })
            db.Add(
                new SendingItemRecipient
                {
                    SendingItemId = 1,
                    AttemptId = attempt,
                    RecipientEmail = email,
                    DeliveryStatus = RecipientDeliveryStatus.Accepted
                }
            );
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var status = new MessageDeliveryStatus();
        status.StatusGroups.Add(
            new HeaderList { { "Original-Message-ID", "<original@test.com>" } }
        );
        status.StatusGroups.Add(
            new HeaderList
            {
                { "Final-Recipient", "rfc822; a@test.com" },
                { "Action", "failed" },
                { "Status", "5.1.1" }
            }
        );
        status.StatusGroups.Add(
            new HeaderList
            {
                { "Final-Recipient", "rfc822; b@test.com" },
                { "Action", "delayed" },
                { "Status", "4.2.0" }
            }
        );
        using var message = new MimeMessage
        {
            Body = new MultipartReport("delivery-status") { status }
        };
        var processor =
            new global::UzonMail.CorePlugin.Services.EmailReceiving.DeliveryReportProcessor(db);
        await processor.ApplyAsync(31, message, default);
        Assert.AreEqual(
            2,
            await db.SendingItemRecipients.CountAsync(x =>
                x.DeliveryStatus == RecipientDeliveryStatus.Accepted
            )
        );
        await processor.ApplyAsync(30, message, default);
        await processor.ApplyAsync(30, message, default);
        Assert.AreEqual(1, await db.SendingItemRecipients.CountAsync(x => x.IsHardBounce));
        Assert.AreEqual(
            "b@test.com",
            (
                await db.SendingItemRecipients.SingleAsync(x =>
                    x.DeliveryStatus == RecipientDeliveryStatus.Accepted
                )
            ).RecipientEmail
        );
        Assert.AreEqual(
            SendingItemStatus.PartialSuccess,
            (await db.SendingItems.SingleAsync()).Status
        );
    }

    private sealed class TestFilter : ISendingItemFilter
    {
        public Task<IReadOnlyDictionary<string, RecipientDeliveryStatus>> CheckAsync(
            long organizationId,
            IReadOnlyCollection<string> emails,
            CancellationToken cancellationToken
        ) =>
            Task.FromResult<IReadOnlyDictionary<string, RecipientDeliveryStatus>>(
                new Dictionary<string, RecipientDeliveryStatus>
                {
                    ["blocked@test.com"] = RecipientDeliveryStatus.Unsubscribed
                }
            );
    }
}
