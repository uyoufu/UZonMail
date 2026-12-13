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
using UzonMail.DB.SQL.Core.Organization;
using UzonMailDotNET.Test.UzonMail.Core.SendCore.Support;

namespace UzonMailDotNET.Test.UzonMail.Core.EmailReceiving;

[TestClass]
public sealed class ImapFolderSynchronizationTests
{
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
            return Task.FromResult<IList<IMessageSummary>>(
                requested
                    .Where(x => x.Id != OmitUid)
                    .Select(uid =>
                    {
                        var envelope = new Envelope
                        {
                            MessageId = $"message-{uid.Id}@example.test",
                            Date = new DateTimeOffset(2025, 1, (int)uid.Id, 0, 0, 0, TimeSpan.Zero),
                        };
                        envelope.From.Add(MailboxAddress.Parse("contact@example.test"));
                        return (IMessageSummary)
                            new MessageSummary(0)
                            {
                                UniqueId = uid,
                                Envelope = envelope,
                                Flags = MessageFlags.Seen
                            };
                    })
                    .ToArray()
            );
        }
    }
}
