using MailKit;
using MailKit.Search;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Services.MailConversations;
using UzonMail.CorePlugin.SignalRHubs;
using UzonMail.CorePlugin.SignalRHubs.Extensions;
using UzonMail.CorePlugin.SignalRHubs.Notify;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailReceiving;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.EmailReceiving;

/// <summary>Reconciles and persists messages from one selected IMAP folder.</summary>
public sealed class ImapFolderSynchronization(
    SqlContext db,
    ImapMailboxMessageWriter mailboxMessages,
    IHubContext<UzonMailHub, IUzonMailClient> hub,
    ILogger<ImapFolderSynchronization> logger
) : IScopedService
{
    private const int InitialLookbackDays = 90;
    private const int PreviewBackfillBatchSize = 100;

    /// <summary>Imports one folder without changing server flags.</summary>
    public async Task SynchronizeAsync(
        ReceivingAccount receivingAccount,
        ImapSyncRun syncRun,
        IMailFolder remoteFolder,
        ImapMailboxSpecialUse specialUse,
        bool includeHistory,
        CancellationToken cancellationToken
    )
    {
        await remoteFolder.OpenAsync(FolderAccess.ReadOnly, cancellationToken);
        var localMailbox = await GetOrCreateMailboxAsync(
            receivingAccount.Id,
            remoteFolder,
            specialUse,
            cancellationToken
        );
        var mailboxRun = new ImapMailboxSyncRun
        {
            ReceivingAccountId = receivingAccount.Id,
            ImapSyncRunId = syncRun.Id,
            ImapMailboxId = localMailbox.Id,
            Status = ImapSyncStatus.Running,
        };
        db.ImapMailboxSyncRuns.Add(mailboxRun);

        var checkpoint = await GetCheckpointAsync(
            localMailbox,
            remoteFolder.UidValidity,
            cancellationToken
        );
        await SynchronizeMessagesAsync(
            new FolderSync(
                remoteFolder,
                receivingAccount,
                localMailbox,
                syncRun,
                mailboxRun,
                checkpoint
            ),
            includeHistory,
            cancellationToken
        );
        await CompleteFolderAsync(
            localMailbox,
            remoteFolder,
            mailboxRun,
            checkpoint,
            cancellationToken
        );
    }

    private async Task<ImapMailboxSyncCheckpoint> GetCheckpointAsync(
        ImapMailbox localMailbox,
        uint uidValidity,
        CancellationToken cancellationToken
    )
    {
        if (uidValidity == 0)
            throw new InvalidOperationException("IMAP did not report a valid UIDVALIDITY.");

        var checkpoint = await db.ImapMailboxSyncCheckpoints.FirstOrDefaultAsync(
            x => x.ImapMailboxId == localMailbox.Id,
            cancellationToken
        );
        if (checkpoint is null)
        {
            checkpoint = new ImapMailboxSyncCheckpoint
            {
                ImapMailboxId = localMailbox.Id,
                UidValidity = uidValidity,
            };
            db.ImapMailboxSyncCheckpoints.Add(checkpoint);
        }
        else if (checkpoint.UidValidity != uidValidity)
        {
            await db
                .IncomingMailLocations.Where(x => x.ImapMailboxId == localMailbox.Id)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(x => x.IsPresentOnServer, false),
                    cancellationToken
                );
            checkpoint.UidValidity = uidValidity;
            checkpoint.LastCommittedUid = null;
            checkpoint.LastCommittedModSequence = null;
            checkpoint.SynchronizationGeneration++;
            localMailbox.LastSuccessfulSyncAtUtc = null;
            await db.SaveChangesAsync(cancellationToken);
        }

        return checkpoint;
    }

    private async Task SynchronizeMessagesAsync(
        FolderSync sync,
        bool includeHistory,
        CancellationToken ct
    )
    {
        var lastCommittedUid = sync.Checkpoint.LastCommittedUid;
        sync.Run.StartUid =
            includeHistory || lastCommittedUid is null ? null : lastCommittedUid + 1;
        var query = includeHistory ? SearchQuery.All : CreateSearchQuery(lastCommittedUid);
        var uniqueIds = await sync.Folder.SearchAsync(query, ct);
        EnsureUidValidity(sync);
        var candidates = includeHistory
            ? uniqueIds
            : uniqueIds.Where(x => x.Id > (lastCommittedUid ?? 0));
        foreach (var batch in ImapSummaryBatches.Split(candidates))
        {
            sync.Run.MessagesDiscovered += batch.Length;
            sync.AccountRun.MessagesDiscovered += batch.Length;
            var requested = includeHistory ? await GetMissingUidsAsync(sync, batch, ct) : batch;
            await SynchronizeBatchAsync(sync, requested, batch[^1].Id, includeHistory, ct);
        }
    }

    private async Task<UniqueId[]> GetMissingUidsAsync(
        FolderSync sync,
        UniqueId[] batch,
        CancellationToken ct
    )
    {
        var requested = batch.Select(x => (long)x.Id).ToArray();
        var existing = await db
            .IncomingMailLocations.AsNoTracking()
            .Where(x =>
                x.ImapMailboxId == sync.Mailbox.Id
                && x.UidValidity == sync.Checkpoint.UidValidity
                && x.IsPresentOnServer
                && requested.Contains(x.Uid)
            )
            .Select(x => x.Uid)
            .ToListAsync(ct);
        if (existing.Count == 0)
            return batch;

        var existingUids = existing.ToHashSet();
        return batch.Where(x => !existingUids.Contains(x.Id)).ToArray();
    }

    private async Task SynchronizeBatchAsync(
        FolderSync sync,
        UniqueId[] requested,
        uint batchEndUid,
        bool includeHistory,
        CancellationToken ct
    )
    {
        EnsureUidValidity(sync);
        if (requested.Length == 0 && sync.Checkpoint.LastCommittedUid >= batchEndUid)
            return;

        IReadOnlyList<IMessageSummary> summaries =
            requested.Length == 0
                ? []
                : await ImapSummaryBatches.FetchForSynchronizationAsync(sync.Folder, requested, ct);
        EnsureUidValidity(sync);
        var arrivals = new List<InboxArrival>();
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            foreach (var summary in summaries)
            {
                var (created, arrival) = await mailboxMessages.UpsertMessageAsync(
                    sync.Account,
                    sync.Mailbox,
                    sync.Mailbox.SpecialUse,
                    sync.Checkpoint.UidValidity,
                    summary,
                    ct
                );
                if (created)
                {
                    sync.Run.LocationsCreated++;
                    sync.AccountRun.MessagesCreated++;
                }
                else
                {
                    sync.Run.LocationsUpdated++;
                    sync.AccountRun.MessagesUpdated++;
                }
                if (arrival is not null)
                    arrivals.Add(arrival);
            }
            EnsureUidValidity(sync);
            if ((sync.Checkpoint.LastCommittedUid ?? 0) < batchEndUid)
            {
                sync.Checkpoint.LastCommittedUid = batchEndUid;
                sync.Checkpoint.LastCommittedAtUtc = DateTime.UtcNow;
                sync.Run.CheckpointAdvanced = true;
            }
            sync.Run.EndUid = batchEndUid;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        if (
            !includeHistory
            && sync.Mailbox.LastSuccessfulSyncAtUtc is not null
            && sync.Mailbox.SpecialUse == ImapMailboxSpecialUse.Inbox
        )
            await NotifyArrivalsAsync(sync.Account.EmailAccount.UserId, arrivals);
    }

    private static void EnsureUidValidity(FolderSync sync)
    {
        if (sync.Folder.UidValidity != sync.Checkpoint.UidValidity)
            throw new InvalidOperationException("IMAP UIDVALIDITY changed during synchronization.");
    }

    private async Task CompleteFolderAsync(
        ImapMailbox mailbox,
        IMailFolder folder,
        ImapMailboxSyncRun run,
        ImapMailboxSyncCheckpoint checkpoint,
        CancellationToken ct
    )
    {
        await BackfillPreviewTextAsync(mailbox, folder, ct);
        if (folder.UidValidity != checkpoint.UidValidity)
            throw new InvalidOperationException("IMAP UIDVALIDITY changed during synchronization.");

        mailbox.UidValidity = checkpoint.UidValidity;
        mailbox.RemoteMessageCount = folder.Count;
        mailbox.RemoteUnreadCount = folder.Unread;
        mailbox.LastSuccessfulSyncAtUtc = DateTime.UtcNow;
        mailbox.LastSyncStatus = ImapSyncStatus.Succeeded;
        mailbox.LastSyncError = null;
        run.Status = ImapSyncStatus.Succeeded;
        await db.SaveChangesAsync(ct);
        await folder.CloseAsync(false, ct);
    }

    private sealed record FolderSync(
        IMailFolder Folder,
        ReceivingAccount Account,
        ImapMailbox Mailbox,
        ImapSyncRun AccountRun,
        ImapMailboxSyncRun Run,
        ImapMailboxSyncCheckpoint Checkpoint
    );

    private async Task NotifyArrivalsAsync(long userId, List<InboxArrival> arrivals)
    {
        foreach (var group in arrivals.GroupBy(x => x.ConversationId))
        {
            var latest = group
                .OrderByDescending(x => x.OccurredAtUtc)
                .ThenByDescending(x => x.MessageId)
                .First();
            try
            {
                await hub.GetUserClient(userId)
                    .InboxMailReceived(
                        new(
                            latest.ConversationId,
                            latest.MessageId,
                            latest.Title,
                            latest.Subject,
                            group.Count()
                        )
                    );
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "Could not deliver inbox arrival for conversation {ConversationId}",
                    latest.ConversationId
                );
            }
        }
    }

    private async Task<ImapMailbox> GetOrCreateMailboxAsync(
        long receivingAccountId,
        IMailFolder remoteFolder,
        ImapMailboxSpecialUse specialUse,
        CancellationToken cancellationToken
    )
    {
        var mailbox = await db.ImapMailboxes.FirstOrDefaultAsync(
            x =>
                x.ReceivingAccountId == receivingAccountId
                && x.RemoteFullName == remoteFolder.FullName,
            cancellationToken
        );
        if (mailbox is null)
        {
            mailbox = new ImapMailbox
            {
                ReceivingAccountId = receivingAccountId,
                RemoteFullName = remoteFolder.FullName,
                DisplayName = remoteFolder.Name,
                HierarchyDelimiter =
                    remoteFolder.DirectorySeparator == '\0'
                        ? null
                        : remoteFolder.DirectorySeparator.ToString(),
                SpecialUse = specialUse,
                IsSubscribed = remoteFolder.IsSubscribed,
                IsSynchronizationEnabled = true,
            };
            db.ImapMailboxes.Add(mailbox);
        }
        else
        {
            mailbox.DisplayName = remoteFolder.Name;
            mailbox.SpecialUse = specialUse;
            mailbox.IsSubscribed = remoteFolder.IsSubscribed;
            mailbox.IsSynchronizationEnabled = true;
        }
        mailbox.LastSyncStatus = ImapSyncStatus.Running;
        await db.SaveChangesAsync(cancellationToken);
        return mailbox;
    }

    private async Task BackfillPreviewTextAsync(
        ImapMailbox localMailbox,
        IMailFolder remoteFolder,
        CancellationToken cancellationToken
    )
    {
        var locations = await db
            .IncomingMailLocations.Include(x => x.IncomingMailMessage)
            .Where(x =>
                x.ImapMailboxId == localMailbox.Id
                && x.IsPresentOnServer
                && x.UidValidity == remoteFolder.UidValidity
                && x.IncomingMailMessage.PreviewText == null
                && x.Uid > 0
                && x.Uid <= uint.MaxValue
            )
            .OrderByDescending(x => x.IncomingMailMessage.ReceivedAtUtc)
            .ThenByDescending(x => x.Id)
            .Take(PreviewBackfillBatchSize)
            .ToListAsync(cancellationToken);
        if (locations.Count == 0)
            return;

        var uniqueIds = locations.Select(x => new UniqueId((uint)x.Uid)).Distinct().ToList();
        var summaries = new List<IMessageSummary>();
        foreach (var batch in ImapSummaryBatches.Split(uniqueIds))
            summaries.AddRange(
                await ImapSummaryBatches.FetchAsync(
                    remoteFolder,
                    batch,
                    MessageSummaryItems.UniqueId | MessageSummaryItems.PreviewText,
                    cancellationToken
                )
            );
        var previewsByUid = summaries.ToDictionary(
            x => Convert.ToInt64(x.UniqueId.Id),
            x => MailMessagePreviewFormatter.Normalize(x.PreviewText)
        );

        foreach (var location in locations)
        {
            previewsByUid.TryGetValue(location.Uid, out var previewText);
            location.IncomingMailMessage.PreviewText =
                previewText
                ?? MailMessagePreviewFormatter.Normalize(location.IncomingMailMessage.Subject)
                ?? string.Empty;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private static SearchQuery CreateSearchQuery(long? lastCommittedUid)
    {
        if (lastCommittedUid is null)
            return SearchQuery.DeliveredAfter(DateTime.UtcNow.AddDays(-InitialLookbackDays));
        if (lastCommittedUid >= uint.MaxValue)
            return SearchQuery.All.And(SearchQuery.Not(SearchQuery.All));
        var range = new UniqueIdRange(
            new UniqueId((uint)lastCommittedUid.Value + 1),
            UniqueId.MaxValue
        );
        return SearchQuery.Uids(range);
    }
}
