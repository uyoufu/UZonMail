using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Services.Credentials;
using UzonMail.CorePlugin.Services.EmailReceiving;
using UzonMail.CorePlugin.Services.MailConversations;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.DB.SQL.Core.MailConversations;
using UzonMail.DB.SQL.Core.Organization;
using UzonMailDotNET.Test.UzonMail.Core.SendCore.Support;

namespace UzonMailDotNET.Test.UzonMail.Core.EmailReceiving;

[TestClass]
public sealed class InboxMessageTests
{
    [TestMethod]
    public async Task LocalRemovalKeepsMailRecordsAndUpdatesInboxSummary()
    {
        await using var fixture = await SqliteTestDatabase.CreateAsync();
        var db = fixture.Db;
        var owner = new User
        {
            UserId = "inbox-removal-owner",
            Password = "test-only",
            OrganizationId = 1,
            DepartmentId = 1
        };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var account = new EmailAccount
        {
            Email = "sender@example.test",
            UserId = owner.Id,
            OrganizationId = 1,
            EmailGroup = new EmailGroup { UserId = owner.Id, Name = "Inbox deletion tests" }
        };
        var oldMessage = new MailConversationMessage
        {
            SourceKey = "older",
            Direction = MailMessageDirection.Outgoing,
            OccurredAtUtc = new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc),
            IsRead = true
        };
        var recentMessage = new MailConversationMessage
        {
            SourceKey = "newer",
            Direction = MailMessageDirection.Incoming,
            OccurredAtUtc = oldMessage.OccurredAtUtc.AddHours(1),
            ReplyToConversationMessage = oldMessage
        };
        var conversation = new MailConversation
        {
            EmailAccount = account,
            UserId = owner.Id,
            OrganizationId = 1,
            ParticipantSetKey = "direct",
            LastMessageAtUtc = recentMessage.OccurredAtUtc,
            LastMessagePreview = "latest",
            UnreadCount = 1,
            Messages = [oldMessage, recentMessage]
        };
        db.MailConversations.Add(conversation);
        await db.SaveChangesAsync();
        var imap = new ImapMessageContentService(db, new UnusedCredentialProtector());
        var operations = new InboxMessageService(db, imap);
        var query = new MailConversationQueryService(db, imap);
        await operations.MarkOpenedAsync(owner.Id, oldMessage.Id, default);
        await operations.DeleteAsync(owner.Id, recentMessage.Id, false, default);
        await operations.DeleteAsync(owner.Id, recentMessage.Id, false, default);

        var item = (
            await query.GetMessagesAsync(owner.Id, conversation.Id, null, null, 10)
        ).Single();
        Assert.AreEqual(oldMessage.Id, item.Id);
        Assert.IsNotNull(item.OpenedAtUtc);
        Assert.IsFalse(item.HasThreadReplies);
        var summary = (
            await query.GetConversationsAsync(owner.Id, null, null, false, null, null, null, 10)
        ).Single();
        Assert.AreEqual(oldMessage.OccurredAtUtc, summary.LastMessageAtUtc);
        Assert.AreEqual(0, summary.UnreadCount);
        Assert.IsTrue(
            await db.MailConversationMessages.AnyAsync(x => x.Id == recentMessage.Id && x.IsHidden)
        );

        await operations.DeleteAsync(owner.Id, oldMessage.Id, false, default);
        Assert.IsEmpty(
            await query.GetConversationsAsync(owner.Id, null, null, false, null, null, null, 10)
        );
    }

    private sealed class UnusedCredentialProtector : ICredentialProtector
    {
        public string ActiveKeyVersion => throw new NotSupportedException();

        public ProtectedCredential Protect(string plaintext) => throw new NotSupportedException();

        public string Unprotect(string ciphertext, string keyVersion) =>
            throw new NotSupportedException();
    }
}
