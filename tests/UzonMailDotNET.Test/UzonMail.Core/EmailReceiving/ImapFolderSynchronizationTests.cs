using System.Reflection;
using MailKit;
using MailKit.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using UzonMail.CorePlugin.Services.EmailReceiving;
using UzonMail.CorePlugin.Services.MailConversations;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailReceiving;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.DB.SQL.Core.MailConversations;
using UzonMail.DB.SQL.Core.Organization;
using UzonMailDotNET.Test.UzonMail.Core.SendCore.Support;

namespace UzonMailDotNET.Test.UzonMail.Core.EmailReceiving;

[TestClass]
public sealed class ImapFolderSynchronizationTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReplyInNewContextReusesParticipantsAndAdvancesCheckpoint(bool addParticipant)
    {
        await using var fixture = await SqliteTestDatabase.CreateAsync();
        var db = fixture.Db;
        var account = await CreateAccountAsync(db);
        await RunAsync(CreateSynchronizer(db), db, account, new FolderStub(1), false);
        var originalMessage = await db.MailConversationMessages.AsNoTracking().SingleAsync();
        var originalParticipant = await db.MailConversationParticipants.SingleAsync();
        originalParticipant.IsActive = false;
        originalParticipant.LeftAtUtc = originalMessage.OccurredAtUtc;
        await db.SaveChangesAsync();

        await using var nextDb = OpenSyncContext(db);
        var nextAccount = await LoadAccountAsync(nextDb, account.Id);
        var sync = CreateSynchronizer(nextDb);
        var folder = new FolderStub(2)
        {
            InReplyTo = "message-1@example.test",
            Cc = addParticipant ? "additional@example.test" : null,
        };
        await RunAsync(sync, nextDb, nextAccount, folder, false);
        folder.Uids = [1, 2];
        await RunAsync(sync, nextDb, nextAccount, folder, true);

        var conversation = await nextDb.MailConversations.AsNoTracking().SingleAsync();
        var timeline = await nextDb.MailConversationMessages.AsNoTracking().ToListAsync();
        Assert.HasCount(2, timeline);
        var reply = timeline.Single(x => x.Id != originalMessage.Id);
        Assert.AreEqual(conversation.Id, reply.MailConversationId);
        Assert.AreEqual(originalMessage.Id, reply.ReplyToConversationMessageId);
        await AssertReplyParticipantsAsync(nextDb, originalParticipant, addParticipant);
        Assert.AreEqual(
            2L,
            (await nextDb.ImapMailboxSyncCheckpoints.AsNoTracking().SingleAsync()).LastCommittedUid
        );
    }

    private static async Task AssertReplyParticipantsAsync(
        SqlContext db,
        MailConversationParticipant originalParticipant,
        bool addParticipant
    )
    {
        var participants = await db
            .MailConversationParticipants.AsNoTracking()
            .Select(x => new
            {
                x.Id,
                x.IsActive,
                x.LeftAtUtc,
                x.JoinedAtUtc,
                x.MailContact.NormalizedEmail
            })
            .ToListAsync();
        Assert.HasCount(addParticipant ? 2 : 1, participants);
        var reactivated = participants.Single(x => x.Id == originalParticipant.Id);
        Assert.IsTrue(reactivated.IsActive);
        Assert.IsNull(reactivated.LeftAtUtc);
        Assert.AreEqual(originalParticipant.JoinedAtUtc, reactivated.JoinedAtUtc);
        if (addParticipant)
            Assert.AreEqual(
                "additional@example.test",
                participants.Single(x => x.Id != reactivated.Id).NormalizedEmail
            );
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReplyOnlyMatchesReferencesInItsOwnEmailAccount(bool hasOwnOriginal)
    {
        await using var fixture = await SqliteTestDatabase.CreateAsync();
        var db = fixture.Db;
        var otherAccount = await CreateAccountAsync(db);
        var account = await AddMailboxAccountAsync(db, otherAccount.EmailAccount);
        var sync = CreateSynchronizer(db);
        await RunAsync(sync, db, otherAccount, new FolderStub(1) { DayOffset = 1 }, false);
        if (hasOwnOriginal)
            await RunAsync(sync, db, account, new FolderStub(1), false);

        await using var nextDb = OpenSyncContext(db);
        var nextAccount = await LoadAccountAsync(nextDb, account.Id);
        await RunAsync(
            CreateSynchronizer(nextDb),
            nextDb,
            nextAccount,
            new FolderStub(2) { Reference = "message-1@example.test" },
            false
        );

        var conversation = await nextDb
            .MailConversations.AsNoTracking()
            .SingleAsync(x => x.EmailAccountId == account.EmailAccountId);
        var timeline = await nextDb
            .MailConversationMessages.AsNoTracking()
            .Where(x => x.MailConversationId == conversation.Id)
            .OrderBy(x => x.OccurredAtUtc)
            .ToListAsync();
        Assert.HasCount(hasOwnOriginal ? 2 : 1, timeline);
        Assert.AreEqual(
            hasOwnOriginal ? timeline[0].Id : (long?)null,
            timeline[^1].ReplyToConversationMessageId
        );
        Assert.AreEqual(
            1,
            await nextDb.MailConversationMessages.CountAsync(x =>
                x.MailConversation.EmailAccountId == otherAccount.EmailAccountId
            )
        );
    }

    [TestMethod]
    public async Task HistoryRepairsOldUidWithoutRecreatingHiddenMailOrMovingCheckpointBackward()
    {
        await using var fixture = await SqliteTestDatabase.CreateAsync();
        var db = fixture.Db;
        var account = await CreateAccountAsync(db);
        var folder = new FolderStub(2, 3);
        var sync = CreateSynchronizer(db);
        await RunAsync(sync, db, account, folder, false);

        var messages = await db
            .MailConversationMessages.OrderBy(x => x.OccurredAtUtc)
            .ToListAsync();
        var hidden = messages[0];
        hidden.IsHidden = true;
        await db.SaveChangesAsync();
        folder.Uids = [1, 2, 3];
        await RunAsync(sync, db, account, folder, true);
        await RunAsync(sync, db, account, folder, true);

        Assert.AreEqual(SearchTerm.All, folder.LastSearchTerm);
        CollectionAssert.AreEqual(new uint[] { 2, 3, 1 }, folder.FetchedUids.ToArray());
        Assert.AreEqual(3L, (await db.ImapMailboxSyncCheckpoints.SingleAsync()).LastCommittedUid);
        Assert.AreEqual(3, await db.MailConversationMessages.CountAsync());
        Assert.IsTrue(
            (await db.MailConversationMessages.SingleAsync(x => x.Id == hidden.Id)).IsHidden
        );
        Assert.AreEqual(
            messages[^1].OccurredAtUtc,
            (await db.MailConversations.SingleAsync()).LastMessageAtUtc
        );
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task IncompleteOrInvalidatedBatchCannotAdvanceCheckpoint(bool changeValidity)
    {
        await using var fixture = await SqliteTestDatabase.CreateAsync();
        var db = fixture.Db;
        var account = await CreateAccountAsync(db);
        var folder = new FolderStub(1);
        var sync = CreateSynchronizer(db);
        await RunAsync(sync, db, account, folder, false);

        folder.Uids = [2, 3];
        if (changeValidity)
            folder.ChangeValidityOnFetch = true;
        else
            folder.OmitUid = 2;
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => RunAsync(sync, db, account, folder, false)
        );
        db.ChangeTracker.Clear();
        Assert.AreEqual(1L, (await db.ImapMailboxSyncCheckpoints.SingleAsync()).LastCommittedUid);
        Assert.AreEqual(1, await db.MailConversationMessages.CountAsync());
    }

    private static ImapFolderSynchronization CreateSynchronizer(SqlContext db) =>
        new(
            db,
            new ImapMailboxMessageWriter(db, new MailConversationIngestionService(db)),
            null!,
            NullLogger<ImapFolderSynchronization>.Instance
        );

    private static SqlContext OpenSyncContext(SqlContext db) =>
        new(
            new DbContextOptionsBuilder<SqlContext>()
                .UseSqlite(db.Database.GetDbConnection())
                .Options
        );

    private static Task<ReceivingAccount> LoadAccountAsync(SqlContext db, long accountId) =>
        db.ReceivingAccounts.Include(x => x.EmailAccount).SingleAsync(x => x.Id == accountId);

    private static async Task<ReceivingAccount> CreateAccountAsync(SqlContext db)
    {
        var owner = new User
        {
            UserId = "imap-history-test",
            Password = "test-only",
            OrganizationId = 1,
            DepartmentId = 1,
        };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var account = new ReceivingAccount
        {
            EmailAccount = new EmailAccount
            {
                Email = "own@example.test",
                UserId = owner.Id,
                OrganizationId = 1,
                EmailGroup = new EmailGroup { Name = "History test", UserId = owner.Id },
            },
        };
        db.ReceivingAccounts.Add(account);
        await db.SaveChangesAsync();
        return account;
    }

    private static async Task<ReceivingAccount> AddMailboxAccountAsync(
        SqlContext db,
        EmailAccount existing
    )
    {
        var account = new ReceivingAccount
        {
            EmailAccount = new EmailAccount
            {
                Email = "second@example.test",
                UserId = existing.UserId,
                OrganizationId = existing.OrganizationId,
                EmailGroupId = existing.EmailGroupId,
            },
        };
        db.ReceivingAccounts.Add(account);
        await db.SaveChangesAsync();
        return account;
    }

    private static async Task RunAsync(
        ImapFolderSynchronization sync,
        SqlContext db,
        ReceivingAccount account,
        FolderStub folder,
        bool includeHistory
    )
    {
        var run = new ImapSyncRun
        {
            ReceivingAccountId = account.Id,
            StartedAtUtc = DateTime.UtcNow
        };
        db.ImapSyncRuns.Add(run);
        await db.SaveChangesAsync();
        await sync.SynchronizeAsync(
            account,
            run,
            folder.Create(),
            ImapMailboxSpecialUse.Inbox,
            includeHistory,
            default
        );
    }

    private sealed class FolderStub(params uint[] uids)
    {
        private uint _validity = 9;
        public uint[] Uids { get; set; } = uids;
        public uint OmitUid { get; set; }
        public bool ChangeValidityOnFetch { get; set; }
        public int DayOffset { get; init; }
        public string? InReplyTo { get; init; }
        public string? Reference { get; init; }
        public string? Cc { get; init; }
        public List<uint> FetchedUids { get; } = [];
        public SearchTerm LastSearchTerm { get; private set; }

        public IMailFolder Create()
        {
            var folder = DispatchProxy.Create<IMailFolder, ImapMessageLookupTests.ImapStub>();
            ((ImapMessageLookupTests.ImapStub)folder).Handle = (method, args) =>
                method switch
                {
                    "get_FullName" or "get_Name" => "INBOX",
                    "get_UidValidity" => _validity,
                    "get_DirectorySeparator" => '/',
                    "get_IsSubscribed" => true,
                    "get_Count" => Uids.Length,
                    "get_Unread" => 0,
                    nameof(IMailFolder.OpenAsync) => Task.FromResult(FolderAccess.ReadOnly),
                    nameof(IMailFolder.CloseAsync) => Task.CompletedTask,
                    nameof(IMailFolder.SearchAsync) when args is [SearchQuery query, _]
                        => Search(query),
                    nameof(IMailFolder.FetchAsync) when args?[0] is IList<UniqueId> requested
                        => Fetch(requested, args),
                    _ => throw new NotSupportedException(method),
                };
            return folder;
        }

        private Task<IList<UniqueId>> Search(SearchQuery query)
        {
            LastSearchTerm = query.Term;
            return Task.FromResult<IList<UniqueId>>(
                Uids.Select(uid => new UniqueId(uid)).ToArray()
            );
        }

        private Task<IList<IMessageSummary>> Fetch(IList<UniqueId> requested, object?[] args)
        {
            if (
                args[1] is IFetchRequest request
                && request.Items.HasFlag(MessageSummaryItems.PreviewText)
            )
                return Task.FromResult<IList<IMessageSummary>>([]);

            if (ChangeValidityOnFetch)
                _validity++;
            FetchedUids.AddRange(requested.Select(x => x.Id));
            var references = new MessageIdList();
            if (Reference is not null)
                references.Add(Reference);
            return Task.FromResult<IList<IMessageSummary>>(
                requested
                    .Where(x => x.Id != OmitUid)
                    .Select(uid =>
                    {
                        var envelope = new Envelope
                        {
                            MessageId = $"message-{uid.Id}@example.test",
                            Date = new DateTimeOffset(
                                2025,
                                1,
                                (int)uid.Id + DayOffset,
                                0,
                                0,
                                0,
                                TimeSpan.Zero
                            ),
                            InReplyTo = InReplyTo,
                        };
                        envelope.From.Add(MailboxAddress.Parse("contact@example.test"));
                        if (Cc is not null)
                            envelope.Cc.Add(MailboxAddress.Parse(Cc));
                        return (IMessageSummary)
                            new MessageSummary(0)
                            {
                                UniqueId = uid,
                                Envelope = envelope,
                                References = references,
                                Flags = MessageFlags.Seen
                            };
                    })
                    .ToArray()
            );
        }
    }
}
