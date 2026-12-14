using System.Collections.Concurrent;
using MailKit;
using MailKit.Net.Imap;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using UzonMail.CorePlugin.Services.Credentials;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailReceiving;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.Utils.Web.Exceptions;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.EmailReceiving;

/// <summary>
/// 执行可重入的 IMAP 增量同步；长连接协调器和手动同步共同复用该边界。
/// </summary>
public sealed class ImapReceivingSynchronizationService(
    SqlContext db,
    ICredentialProtector credentialProtector,
    ImapFolderSynchronization folders,
    ILogger<ImapReceivingSynchronizationService> logger
) : IReceivingSynchronizationService, IScopedService<IReceivingSynchronizationService>
{
    private static readonly TimeSpan HistoryTimeout = TimeSpan.FromMinutes(5);
    private static readonly ConcurrentDictionary<long, SemaphoreSlim> AccountLocks = [];

    public async Task<ReceivingSynchronizationResult> SynchronizeAsync(
        long userId,
        long receivingAccountId,
        ImapSyncTrigger trigger,
        CancellationToken cancellationToken = default,
        bool includeHistory = false
    )
    {
        using var timeout = includeHistory
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;
        timeout?.CancelAfter(HistoryTimeout);
        try
        {
            return await SynchronizeLockedAsync(
                userId,
                receivingAccountId,
                trigger,
                includeHistory,
                timeout?.Token ?? cancellationToken
            );
        }
        catch (OperationCanceledException)
            when (timeout?.IsCancellationRequested == true
                && !cancellationToken.IsCancellationRequested
            )
        {
            throw new KnownException("IMAP 历史邮件补拉超时");
        }
    }

    private async Task<ReceivingSynchronizationResult> SynchronizeLockedAsync(
        long userId,
        long receivingAccountId,
        ImapSyncTrigger trigger,
        bool includeHistory,
        CancellationToken cancellationToken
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
                includeHistory,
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
        bool includeHistory,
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
            await client.AuthenticateAsync(
                ProtocolAuthentication.ResolveLoginName(
                    credential.LoginName,
                    receivingAccount.EmailAccount.Email
                ),
                password,
                cancellationToken
            );
            await ImapClientIdentification.IdentifyAsync(client, cancellationToken);

            var remoteFolders = GetSynchronizationFolders(client);
            syncRun.MailboxesAttempted = remoteFolders.Count;
            foreach (var folderDefinition in remoteFolders)
            {
                await folders.SynchronizeAsync(
                    receivingAccount,
                    syncRun,
                    folderDefinition.Folder,
                    folderDefinition.SpecialUse,
                    includeHistory,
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
        catch (Exception exception)
            when (exception is FolderNotFoundException or NotSupportedException)
        {
            // 部分服务商没有声明 Sent 特殊用途，Inbox 仍可正常工作。
        }
        return folders;
    }

    private sealed record FolderDefinition(IMailFolder Folder, ImapMailboxSpecialUse SpecialUse);
}
