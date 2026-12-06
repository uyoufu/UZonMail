using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Controllers.MailConversations.DTOs;
using UzonMail.CorePlugin.Services.MailConversations;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailReceiving;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.DB.SQL.Core.MailConversations;
using UzonMail.DB.SQL.Core.Organization;
using UzonMail.Utils.Web.Exceptions;
using UzonMailDotNET.Test.UzonMail.Core.SendCore.Support;

namespace UzonMailDotNET.Test.UzonMail.Core.EmailReceiving;

[TestClass]
public sealed class InboxCategoryTests
{
    [TestMethod]
    public async Task CategoryPreferencesSortAndMarkCategoriesIndependently()
    {
        await using var fixture = await SqliteTestDatabase.CreateAsync();
        var db = fixture.Db;
        var account = await CreateAccountAsync(db);
        var userId = account.UserId;
        var older = AddCategory(db, account, "Older", DateTime.UtcNow.AddDays(-1));
        var newer = AddCategory(db, account, "Newer", DateTime.UtcNow);
        await db.SaveChangesAsync();
        var preferences = new MailConversationPreferencesService(db);
        var updated = new ConversationCategoryPreferencesRequest(
            " Renamed ",
            " Note ",
            MailConversationPriority.Low,
            true,
            true,
            true
        );

        await preferences.UpdateCategoryAsync(userId, older.Id, updated, default);
        await Assert.ThrowsExactlyAsync<KnownException>(
            () =>
                preferences.UpdateCategoryAsync(
                    userId,
                    older.Id,
                    updated with
                    {
                        Name = " newer "
                    },
                    default
                )
        );
        await Assert.ThrowsExactlyAsync<KnownException>(
            () => preferences.UpdateCategoryAsync(userId + 1, older.Id, updated, default)
        );
        var listed = await preferences.GetCategoriesAsync(userId, account.Id, false, null, default);
        CollectionAssert.AreEqual(new[] { older.Id, newer.Id }, listed.Select(x => x.Id).ToArray());
        Assert.AreEqual("Renamed", listed[0].Name);
        Assert.AreEqual("Note", listed[0].Remark);
        Assert.AreEqual(MailConversationPriority.Low, listed[0].Priority);
        Assert.IsTrue(listed[0].IsMuted);
        var unread = await preferences.GetCategoriesAsync(userId, account.Id, true, null, default);
        Assert.IsTrue(unread.Single().IsManuallyUnread);
        Assert.IsTrue(unread.Single().HasUnread);
        Assert.IsFalse(
            await db.MailConversations.AnyAsync(x =>
                x.IsManuallyUnread
                || x.IsPinned
                || x.IsMuted
                || x.Priority != MailConversationPriority.Normal
            )
        );

        await preferences.UpdateCategoryAsync(
            userId,
            older.Id,
            new(null, "", null, false, null, false),
            default
        );
        Assert.IsEmpty(
            await preferences.GetCategoriesAsync(userId, account.Id, true, null, default)
        );
        listed = await preferences.GetCategoriesAsync(userId, account.Id, false, null, default);
        Assert.AreEqual(newer.Id, listed[0].Id);
        Assert.IsNull(listed[1].Remark);
    }

    [TestMethod]
    public async Task CategoryTagsShareDefinitionsAndKeepIndependentAssignments()
    {
        await using var fixture = await SqliteTestDatabase.CreateAsync();
        var db = fixture.Db;
        var account = await CreateAccountAsync(db);
        var category = AddCategory(db, account, "Work", DateTime.UtcNow);
        await db.SaveChangesAsync();
        var service = new MailTagService(db);
        var created = await service.SaveCategorySelectionAsync(
            account.UserId,
            account.OrganizationId,
            category.Id,
            new([new(null, new UpsertMailTagRequest { Name = "Project" })]),
            default
        );
        var tag = created.Single();
        var preferences = new MailConversationPreferencesService(db);
        var listed = await preferences.GetCategoriesAsync(
            account.UserId,
            null,
            false,
            null,
            default
        );
        Assert.AreEqual(tag.Id, listed.Single().Tags.Single().Id);
        Assert.IsFalse(await db.MailContactTags.AnyAsync());
        await Assert.ThrowsExactlyAsync<KnownException>(
            () =>
                service.SaveCategorySelectionAsync(
                    account.UserId + 1,
                    account.OrganizationId,
                    category.Id,
                    new([]),
                    default
                )
        );

        await service.DeleteAsync(account.UserId, tag.Id);
        listed = await preferences.GetCategoriesAsync(account.UserId, null, false, null, default);
        Assert.IsEmpty(listed.Single().Tags);
    }

    [TestMethod]
    [DataRow("  PROJ ", 2)]
    [DataRow("FOLLow", 2)]
    [DataRow("invoice", 1)]
    public async Task CategorySearchMatchesItsNameTagsAndConversations(string filter, int count)
    {
        await using var fixture = await SqliteTestDatabase.CreateAsync();
        var db = fixture.Db;
        var account = await CreateAccountAsync(db);
        var when = DateTime.UtcNow;
        var category = AddCategory(db, account, "Project", when);
        var invoice = AddConversation(db, account, category, "Invoice", when);
        invoice.IsManuallyUnread = true;
        var hidden = AddConversation(db, account, category, "Hidden", when);
        hidden.Messages.Single().IsHidden = true;
        AddCategory(db, account, "Other", when);
        await db.SaveChangesAsync();
        await AddSearchTagAsync(db, account, category.Id);

        var preferences = new MailConversationPreferencesService(db);
        var folders = await preferences.GetCategoriesAsync(
            account.UserId,
            account.Id,
            true,
            filter,
            default
        );
        Assert.AreEqual(category.Id, folders.Single().Id);
        Assert.IsEmpty(
            await preferences.GetCategoriesAsync(
                account.UserId,
                account.Id + 1,
                false,
                filter,
                default
            )
        );
        Assert.IsEmpty(
            await preferences.GetCategoriesAsync(account.UserId + 1, null, false, filter, default)
        );
        Assert.IsEmpty(
            await preferences.GetCategoriesAsync(
                account.UserId,
                account.Id,
                false,
                "Hidden",
                default
            )
        );

        await AssertCategorySearchRowsAsync(db, account, category.Id, filter, count, invoice.Id);
    }

    private static Task<List<MailTagDto>> AddSearchTagAsync(
        SqlContext db,
        EmailAccount account,
        long categoryId
    ) =>
        new MailTagService(db).SaveCategorySelectionAsync(
            account.UserId,
            account.OrganizationId,
            categoryId,
            new([new(null, new UpsertMailTagRequest { Name = "Follow up" })]),
            default
        );

    private static async Task AssertCategorySearchRowsAsync(
        SqlContext db,
        EmailAccount account,
        long categoryId,
        string filter,
        int count,
        long unreadId
    )
    {
        var list = new MailConversationListService(db);
        var rows = await list.GetConversationsAsync(
            account.UserId,
            account.Id,
            null,
            false,
            filter,
            null,
            null,
            50,
            categoryId: categoryId
        );
        Assert.HasCount(count, rows);
        Assert.IsTrue(rows.Any(x => x.Id == unreadId));
        Assert.IsFalse(rows.Any(x => x.DisplayTitle == "Hidden"));
        var unreadRows = await list.GetConversationsAsync(
            account.UserId,
            account.Id,
            null,
            true,
            filter,
            null,
            null,
            50,
            categoryId: categoryId
        );
        Assert.AreEqual(unreadId, unreadRows.Single().Id);
    }

    [TestMethod]
    public async Task CategoryMuteSuppressesArrivalsAndPreservesMemberMute()
    {
        await using var fixture = await SqliteTestDatabase.CreateAsync();
        var db = fixture.Db;
        var account = await CreateAccountAsync(db);
        var receiving = new ReceivingAccount { EmailAccount = account };
        var ingestion = new MailConversationIngestionService(db);
        var first = await AddIncomingMailAsync(db, receiving);
        Assert.IsNotNull(await ingestion.IngestAsync(first));
        var conversation = await db.MailConversations.SingleAsync();
        var preferences = new MailConversationPreferencesService(db);
        await preferences.MoveAsync(account.UserId, conversation.Id, new(null, "Work"), default);
        var category = await db.MailConversationCategories.SingleAsync();
        await preferences.UpdateCategoryAsync(
            account.UserId,
            category.Id,
            new(null, null, null, null, true, null),
            default
        );

        Assert.IsNull(await ingestion.IngestAsync(await AddIncomingMailAsync(db, receiving)));
        Assert.IsFalse(conversation.IsMuted);
        Assert.AreEqual(2, conversation.UnreadCount);

        await preferences.UpdateCategoryAsync(
            account.UserId,
            category.Id,
            new(null, null, null, null, false, null),
            default
        );
        Assert.IsNotNull(await ingestion.IngestAsync(await AddIncomingMailAsync(db, receiving)));
        await preferences.UpdateAsync(
            account.UserId,
            conversation.Id,
            new(null, null, null, null, true, null),
            default
        );
        Assert.IsNull(await ingestion.IngestAsync(await AddIncomingMailAsync(db, receiving)));
    }

    private static async Task<long> AddIncomingMailAsync(SqlContext db, ReceivingAccount receiving)
    {
        var message = new IncomingMailMessage
        {
            ReceivingAccount = receiving,
            Direction = MailMessageDirection.Incoming,
            ReceivedAtUtc = DateTime.UtcNow,
            Addresses =
            [
                new() { AddressType = IncomingMailAddressType.From, Email = "contact@example.test" }
            ]
        };
        db.IncomingMailMessages.Add(message);
        await db.SaveChangesAsync();
        return message.Id;
    }

    private static MailConversationCategory AddCategory(
        SqlContext db,
        EmailAccount account,
        string name,
        DateTime when
    )
    {
        var category = new MailConversationCategory
        {
            UserId = account.UserId,
            OrganizationId = account.OrganizationId,
            Name = name,
            NormalizedName = name.ToUpperInvariant()
        };
        AddConversation(db, account, category, name, when);
        return category;
    }

    private static MailConversation AddConversation(
        SqlContext db,
        EmailAccount account,
        MailConversationCategory category,
        string title,
        DateTime when
    )
    {
        var conversation = new MailConversation
        {
            UserId = account.UserId,
            OrganizationId = account.OrganizationId,
            EmailAccount = account,
            Category = category,
            ParticipantSetKey = title,
            DisplayTitle = title,
            LastMessageAtUtc = when,
            Messages =
            [
                new()
                {
                    SourceKey = title,
                    IsRead = true,
                    OccurredAtUtc = when
                }
            ]
        };
        db.MailConversations.Add(conversation);
        return conversation;
    }

    private static async Task<EmailAccount> CreateAccountAsync(SqlContext db)
    {
        var owner = new User
        {
            UserId = "inbox-category",
            Password = "test-only",
            OrganizationId = 1,
            DepartmentId = 1
        };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        return new EmailAccount
        {
            Email = "owner@example.test",
            UserId = owner.Id,
            OrganizationId = owner.OrganizationId,
            EmailGroup = new EmailGroup { UserId = owner.Id, Name = "Category tests" }
        };
    }
}
