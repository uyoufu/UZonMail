using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Controllers.MailConversations.DTOs;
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
        var listing = new MailConversationListService(db);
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
            await listing.GetConversationsAsync(owner.Id, null, null, false, null, null, null, 10)
        ).Single();
        Assert.AreEqual(oldMessage.OccurredAtUtc, summary.LastMessageAtUtc);
        Assert.AreEqual(0, summary.UnreadCount);
        Assert.IsTrue(
            await db.MailConversationMessages.AnyAsync(x => x.Id == recentMessage.Id && x.IsHidden)
        );

        await operations.DeleteAsync(owner.Id, oldMessage.Id, false, default);
        Assert.IsEmpty(
            await listing.GetConversationsAsync(owner.Id, null, null, false, null, null, null, 10)
        );
    }

    [TestMethod]
    public async Task ConversationPreferencesOrderPagesAndFoldCategories()
    {
        await using var fixture = await SqliteTestDatabase.CreateAsync();
        var db = fixture.Db;
        var owner = new User
        {
            UserId = "inbox-preferences",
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
            EmailGroup = new EmailGroup { UserId = owner.Id, Name = "Inbox preferences" }
        };
        var pinned = CreateConversation(account, "pinned", DateTime.UtcNow.AddDays(-2));
        var normal = CreateConversation(account, "normal", DateTime.UtcNow.AddDays(-1));
        var high = CreateConversation(account, "high", DateTime.UtcNow.AddDays(-3));
        db.AddRange(pinned, normal, high);
        await db.SaveChangesAsync();

        var imap = new ImapMessageContentService(db, new UnusedCredentialProtector());
        var listing = new MailConversationListService(db);
        var prefs = new MailConversationPreferencesService(db);
        await prefs.UpdateAsync(
            owner.Id,
            pinned.Id,
            new(null, null, MailConversationPriority.Low, true, null, null),
            default
        );
        await prefs.UpdateAsync(
            owner.Id,
            high.Id,
            new("Custom", "Note", MailConversationPriority.High, null, true, true),
            default
        );

        var first = (
            await listing.GetConversationsAsync(owner.Id, null, null, false, null, null, null, 1)
        ).Single();
        Assert.AreEqual(pinned.Id, first.Id);
        var rest = await listing.GetConversationsAsync(
            owner.Id,
            null,
            null,
            false,
            null,
            first.LastMessageAtUtc,
            first.Id,
            5,
            beforePinned: first.IsPinned,
            beforePriority: first.Priority
        );
        CollectionAssert.AreEqual(new[] { high.Id, normal.Id }, rest.Select(x => x.Id).ToArray());
        Assert.AreEqual("Custom", rest[0].DisplayTitle);
        Assert.AreEqual("Note", rest[0].Remark);
        Assert.IsTrue(rest[0].IsMuted);

        await prefs.MoveAsync(owner.Id, high.Id, new(null, "Work"), default);
        await prefs.MoveAsync(owner.Id, pinned.Id, new(null, "work"), default);
        var category = (
            await prefs.GetCategoriesAsync(owner.Id, null, false, null, default)
        ).Single();
        Assert.IsTrue(category.HasUnread);
        Assert.IsEmpty(await prefs.GetCategoriesAsync(owner.Id + 1, null, false, null, default));
        Assert.AreEqual(
            normal.Id,
            (await listing.GetConversationsAsync(owner.Id, null, null, false, null, null, null, 5))
                .Single()
                .Id
        );
        var unread = (
            await listing.GetConversationsAsync(
                owner.Id,
                null,
                null,
                true,
                null,
                null,
                null,
                5,
                categoryId: category.Id
            )
        ).Single();
        Assert.AreEqual(high.Id, unread.Id);
        Assert.AreEqual(0, unread.UnreadCount);
        await listing.MarkConversationReadAsync(owner.Id, unread.Id);
        Assert.IsFalse(
            (await prefs.GetCategoriesAsync(owner.Id, null, false, null, default))
                .Single()
                .HasUnread
        );
    }

    private static MailConversation CreateConversation(
        EmailAccount account,
        string key,
        DateTime when
    ) =>
        new()
        {
            UserId = account.UserId,
            OrganizationId = account.OrganizationId,
            EmailAccount = account,
            ParticipantSetKey = key,
            LastMessageAtUtc = when,
            Messages =
            [
                new MailConversationMessage
                {
                    SourceKey = key,
                    IsRead = true,
                    OccurredAtUtc = when
                }
            ]
        };

    private sealed class UnusedCredentialProtector : ICredentialProtector
    {
        public string ActiveKeyVersion => throw new NotSupportedException();

        public ProtectedCredential Protect(string plaintext) => throw new NotSupportedException();

        public string Unprotect(string ciphertext, string keyVersion) =>
            throw new NotSupportedException();
    }
}
