using UzonMail.DB.SQL.Core.EmailReceiving;

namespace UzonMail.CorePlugin.Services.EmailReceiving;

public interface IReceivingSynchronizationService
{
    /// <summary>Synchronizes new mail, or checks all available UIDs for missing history.</summary>
    Task<ReceivingSynchronizationResult> SynchronizeAsync(
        long userId,
        long receivingAccountId,
        ImapSyncTrigger trigger,
        CancellationToken cancellationToken = default,
        bool includeHistory = false
    );
}

public sealed record ReceivingSynchronizationResult(
    long SyncRunId,
    int MessagesDiscovered,
    int MessagesCreated,
    int MessagesUpdated
);
