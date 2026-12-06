using System.Collections.Concurrent;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using UzonMail.CorePlugin.Services.Credentials;
using UzonMail.CorePlugin.Services.MailConversations;
using UzonMail.CorePlugin.SignalRHubs;
using UzonMail.CorePlugin.SignalRHubs.Extensions;
using UzonMail.CorePlugin.SignalRHubs.Notify;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailReceiving;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.DB.SQL.Core.MailConversations;
using UzonMail.Utils.Web.Exceptions;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.EmailReceiving;

/// <summary>
/// 执行可重入的 IMAP 增量同步；长连接协调器和手动同步共同复用该边界。
/// </summary>
public sealed class ImapReceivingSynchronizationService(
    SqlContext db,
    ICredentialProtector credentialProtector,
    ImapMailboxMessageWriter mailboxMessages,
    IHubContext<UzonMailHub, IUzonMailClient> hub,
    ILogger<ImapReceivingSynchronizationService> logger
) : IReceivingSynchronizationService, IScopedService<IReceivingSynchronizationService>
{
    private const int InitialLookbackDays = 90;
    private const int PreviewBackfillBatchSize = 100;
    private static readonly ConcurrentDictionary<long, SemaphoreSlim> AccountLocks = [];

    public async Task<ReceivingSynchronizationResult> SynchronizeAsync(
        long userId,
        long receivingAccountId,
        ImapSyncTrigger trigger,
        CancellationToken cancellationToken = default
    )
    {
        var accountLock = AccountLocks.GetOrAdd(
            receivingAccountId,
            static _ => new SemaphoreSlim(1, 1)
        );
        await accountLock.WaitAsync(cancellationToken);
        try
        {
            return await SynchronizeAccountAsync(
                userId,
                receivingAccountId,
                trigger,
                cancellationToken
            );
        }
        finally
        {
            accountLock.Release();
        }
    }

    private async Task<ReceivingSynchronizationResult> SynchronizeAccountAsync(
        long userId,
        long receivingAccountId,
        ImapSyncTrigger trigger,
        CancellationToken cancellationToken
    )
    {
        var receivingAccount =
            await db
                .ReceivingAccounts.Include(x => x.EmailAccount)
                .FirstOrDefaultAsync(
                    x => x.Id == receivingAccountId && x.EmailAccount.UserId == userId,
                    cancellationToken
                ) ?? throw new KnownException("收件账户不存在");
        if (receivingAccount.Protocol != ReceivingProtocol.Imap)
            throw new KnownException("首版收件同步仅支持 IMAP");
        if (receivingAccount.Status == ReceivingAccountStatus.Paused)
            throw new KnownException("收件账户已暂停");

        var credential =
            await db.ReceivingAccountImapCredentials.FirstOrDefaultAsync(
                x => x.ReceivingAccountId == receivingAccountId,
                cancellationToken
            ) ?? throw new KnownException("IMAP 凭据未配置");
        if (
            string.IsNullOrWhiteSpace(credential.EncryptedPassword)
            || string.IsNullOrWhiteSpace(credential.EncryptionKeyVersion)
        )
            throw new KnownException("IMAP 凭据不完整");

        var syncRun = new ImapSyncRun
        {
            ReceivingAccountId = receivingAccountId,
            Trigger = trigger,
            Status = ImapSyncStatus.Running,
            StartedAtUtc = DateTime.UtcNow,
        };
        db.ImapSyncRuns.Add(syncRun);
        receivingAccount.LastSyncAttemptAtUtc = syncRun.StartedAtUtc;
        await db.SaveChangesAsync(cancellationToken);

        try
        {
            using var client = new ImapClient();
            await client.ConnectAsync(
                credential.Host,
                credential.Port,
                credential.ConnectionSecurity.ToMailKitSecureSocketOptions(),
                cancellationToken
            );
            var password = credentialProtector.Unprotect(
                credential.EncryptedPassword,
                credential.EncryptionKeyVersion
            );
            await client.AuthenticateAsync(credential.LoginName, password, cancellationToken);
            await ImapClientIdentification.IdentifyAsync(client, cancellationToken);

            var folders = GetSynchronizationFolders(client);
            syncRun.MailboxesAttempted = folders.Count;
            foreach (var folderDefinition in folders)
            {
                await SynchronizeFolderAsync(
                    receivingAccount,
                    syncRun,
                    folderDefinition.Folder,
                    folderDefinition.SpecialUse,
                    cancellationToken
                );
            }

            await client.DisconnectAsync(true, cancellationToken);
            syncRun.Status = ImapSyncStatus.Succeeded;
            syncRun.CompletedAtUtc = DateTime.UtcNow;
            receivingAccount.Status = ReceivingAccountStatus.Active;
            receivingAccount.LastSuccessfulSyncAtUtc = syncRun.CompletedAtUtc;
            receivingAccount.LastConnectedAtUtc = syncRun.CompletedAtUtc;
            receivingAccount.LastError = null;
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            db.ChangeTracker.Clear();
            syncRun = await db.ImapSyncRuns.SingleAsync(
                x => x.Id == syncRun.Id,
                CancellationToken.None
            );
            syncRun.Status = ImapSyncStatus.Cancelled;
            syncRun.CompletedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        catch (Exception exception)
        {
            db.ChangeTracker.Clear();
            syncRun = await db.ImapSyncRuns.SingleAsync(x => x.Id == syncRun.Id, cancellationToken);
            receivingAccount = await db.ReceivingAccounts.SingleAsync(
                x => x.Id == receivingAccountId,
                cancellationToken
            );
            logger.LogWarning(
                exception,
                "IMAP synchronization failed for account {AccountId}",
                receivingAccountId
            );
            syncRun.Status = ImapSyncStatus.Failed;
            syncRun.CompletedAtUtc = DateTime.UtcNow;
            syncRun.ErrorSummary = exception.Message;
            receivingAccount.Status = ReceivingAccountStatus.ConnectionFailed;
            receivingAccount.LastError = exception.Message;
            await db.SaveChangesAsync(cancellationToken);
            throw new KnownException(exception.Message);
        }

        return new ReceivingSynchronizationResult(
            syncRun.Id,
            syncRun.MessagesDiscovered,
            syncRun.MessagesCreated,
            syncRun.MessagesUpdated
        );
    }

    private static List<FolderDefinition> GetSynchronizationFolders(ImapClient client)
    {
        List<FolderDefinition> folders = [new(client.Inbox, ImapMailboxSpecialUse.Inbox)];
        try
        {
            var sentFolder = client.GetFolder(SpecialFolder.Sent);
            if (sentFolder is not null && sentFolder.FullName != client.Inbox.FullName)
                folders.Add(new FolderDefinition(sentFolder, ImapMailboxSpecialUse.Sent));
        }
        catch (FolderNotFoundException)
        {
            // 部分服务商没有声明 Sent 特殊用途，Inbox 仍可正常工作。
        }
        return folders;
    }

    private async Task SynchronizeFolderAsync(
        ReceivingAccount receivingAccount,
        ImapSyncRun syncRun,
        IMailFolder remoteFolder,
        ImapMailboxSpecialUse specialUse,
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

        var checkpoint = await db.ImapMailboxSyncCheckpoints.FirstOrDefaultAsync(
            x => x.ImapMailboxId == localMailbox.Id,
            cancellationToken
        );
        var uidValidity = Convert.ToInt64(remoteFolder.UidValidity);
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

        mailboxRun.StartUid = checkpoint.LastCommittedUid is null
            ? null
            : checkpoint.LastCommittedUid + 1;
        var searchQuery = CreateSearchQuery(checkpoint.LastCommittedUid);
        var uniqueIds = await remoteFolder.SearchAsync(searchQuery, cancellationToken);
        mailboxRun.MessagesDiscovered = uniqueIds.Count;
        syncRun.MessagesDiscovered += uniqueIds.Count;

        var notify =
            localMailbox.LastSuccessfulSyncAtUtc is not null
            && specialUse == ImapMailboxSpecialUse.Inbox;
        foreach (
            var batch in ImapSummaryBatches.Split(
                uniqueIds.Where(x => x.Id > (checkpoint.LastCommittedUid ?? 0))
            )
        )
            await SynchronizeBatchAsync(
                receivingAccount,
                localMailbox,
                remoteFolder,
                specialUse,
                checkpoint,
                mailboxRun,
                syncRun,
                batch,
                notify,
                cancellationToken
            );

        await BackfillPreviewTextAsync(localMailbox, remoteFolder, cancellationToken);

        localMailbox.UidValidity = uidValidity;
        localMailbox.RemoteMessageCount = remoteFolder.Count;
        localMailbox.RemoteUnreadCount = remoteFolder.Unread;
        localMailbox.LastSuccessfulSyncAtUtc = DateTime.UtcNow;
        localMailbox.LastSyncStatus = ImapSyncStatus.Succeeded;
        localMailbox.LastSyncError = null;
        mailboxRun.Status = ImapSyncStatus.Succeeded;
        await db.SaveChangesAsync(cancellationToken);
        await remoteFolder.CloseAsync(false, cancellationToken);
    }

    private async Task SynchronizeBatchAsync(
        ReceivingAccount account,
        ImapMailbox mailbox,
        IMailFolder folder,
        ImapMailboxSpecialUse specialUse,
        ImapMailboxSyncCheckpoint checkpoint,
        ImapMailboxSyncRun mailboxRun,
        ImapSyncRun syncRun,
        UniqueId[] batch,
        bool notify,
        CancellationToken ct
    )
    {
        var summaries = await ImapSummaryBatches.FetchAsync(
            folder,
            batch,
            MessageSummaryItems.UniqueId
                | MessageSummaryItems.Envelope
                | MessageSummaryItems.Flags
                | MessageSummaryItems.InternalDate
                | MessageSummaryItems.Size
                | MessageSummaryItems.References,
            ct
        );
        var requestedUids = batch.Select(x => x.Id).ToHashSet();
        var arrivals = new List<InboxArrival>();
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            foreach (
                var summary in summaries
                    .Where(x => requestedUids.Contains(x.UniqueId.Id))
                    .DistinctBy(x => x.UniqueId.Id)
                    .OrderBy(x => x.UniqueId.Id)
            )
            {
                var (created, arrival) = await mailboxMessages.UpsertMessageAsync(
                    account,
                    mailbox,
                    specialUse,
                    checkpoint.UidValidity,
                    summary,
                    ct
                );
                if (created)
                {
                    mailboxRun.LocationsCreated++;
                    syncRun.MessagesCreated++;
                }
                else
                {
                    mailboxRun.LocationsUpdated++;
                    syncRun.MessagesUpdated++;
                }
                if (notify && arrival is not null)
                    arrivals.Add(arrival);
            }
            checkpoint.LastCommittedUid = batch[^1].Id;
            checkpoint.LastCommittedAtUtc = DateTime.UtcNow;
            mailboxRun.EndUid = checkpoint.LastCommittedUid;
            mailboxRun.CheckpointAdvanced = true;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        await NotifyArrivalsAsync(account.EmailAccount.UserId, arrivals);
    }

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

    private sealed record FolderDefinition(IMailFolder Folder, ImapMailboxSpecialUse SpecialUse);
}
