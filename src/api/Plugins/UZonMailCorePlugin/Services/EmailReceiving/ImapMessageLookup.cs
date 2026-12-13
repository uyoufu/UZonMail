using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using UzonMail.DB.SQL.Core.EmailReceiving;

namespace UzonMail.CorePlugin.Services.EmailReceiving;

/// <summary>Resolves a message for reading within one authenticated IMAP account.</summary>
internal static class ImapMessageLookup
{
    private const int MaxSearchCandidates = 32;

    internal static async Task<T?> ReadKnownAsync<T>(
        IMailStore store,
        IEnumerable<IncomingMailLocation> locations,
        FolderAccess access,
        Func<IMailFolder, UniqueId, IncomingMailLocation?, CancellationToken, Task<T?>> read,
        CancellationToken ct
    )
        where T : class
    {
        foreach (
            var location in locations
                .Where(x => x.IsPresentOnServer)
                .OrderByDescending(x => x.LastSynchronizedAtUtc)
                .ThenByDescending(x => x.Id)
        )
        {
            if (location.Uid is <= 0 or > uint.MaxValue)
                continue;
            var folder = await TryOpenAsync(store, location.ImapMailbox.RemoteFullName, access, ct);
            if (
                folder is null
                || folder.UidValidity == 0
                || folder.UidValidity != location.UidValidity
            )
                continue;
            var uid = new UniqueId(folder.UidValidity, (uint)location.Uid);
            var result = await TryReadAsync(folder, uid, location, read, ct);
            if (result is not null)
                return result;
        }
        return null;
    }

    internal static async Task<T?> RecoverAsync<T>(
        IMailStore store,
        IEnumerable<string> mailboxNames,
        string messageId,
        FolderAccess access,
        Func<IMailFolder, UniqueId, IncomingMailLocation?, CancellationToken, Task<T?>> read,
        CancellationToken ct
    )
        where T : class
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in mailboxNames)
        {
            if (!visited.Add(name))
                continue;
            var folder = await TryOpenAsync(store, name, access, ct);
            if (folder is null)
                continue;
            var result = await SearchAndReadAsync(folder, messageId, read, ct);
            if (result is not null)
                return result;
        }

        var archive =
            GetSpecialFolder(store, SpecialFolder.Archive)
            ?? GetSpecialFolder(store, SpecialFolder.All);
        if (archive is null || !visited.Add(archive.FullName))
            return null;
        try
        {
            if (!archive.IsOpen)
                await archive.OpenAsync(access, ct);
        }
        catch (FolderNotFoundException)
        {
            return null;
        }
        return await SearchAndReadAsync(archive, messageId, read, ct);
    }

    private static IMailFolder? GetSpecialFolder(IMailStore store, SpecialFolder folder)
    {
        try
        {
            return store.GetFolder(folder);
        }
        catch (Exception exception)
            when (exception is NotSupportedException or FolderNotFoundException)
        {
            return null;
        }
    }

    private static async Task<IMailFolder?> TryOpenAsync(
        IMailStore store,
        string name,
        FolderAccess access,
        CancellationToken ct
    )
    {
        try
        {
            var folder = await store.GetFolderAsync(name, ct);
            if (!folder.IsOpen)
                await folder.OpenAsync(access, ct);
            return folder;
        }
        catch (FolderNotFoundException)
        {
            return null;
        }
    }

    private static async Task<T?> SearchAndReadAsync<T>(
        IMailFolder folder,
        string messageId,
        Func<IMailFolder, UniqueId, IncomingMailLocation?, CancellationToken, Task<T?>> read,
        CancellationToken ct
    )
        where T : class
    {
        var validity = folder.UidValidity;
        if (validity == 0)
            return null;
        var candidates = await folder.SearchAsync(
            SearchQuery.HeaderContains("Message-ID", messageId),
            ct
        );
        if (candidates.Count is 0 or > MaxSearchCandidates || folder.UidValidity != validity)
            return null;
        var summaries = await folder.FetchAsync(
            candidates,
            MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope,
            ct
        );
        var matches = summaries
            .Where(x =>
                candidates.Contains(x.UniqueId)
                && string.Equals(
                    x.Envelope?.MessageId?.Trim(),
                    messageId,
                    StringComparison.OrdinalIgnoreCase
                )
            )
            .Select(x => x.UniqueId.Id)
            .Distinct()
            .Take(2)
            .ToArray();
        if (matches.Length != 1 || folder.UidValidity != validity)
            return null;
        return await TryReadAsync(folder, new UniqueId(validity, matches[0]), null, read, ct);
    }

    private static async Task<T?> TryReadAsync<T>(
        IMailFolder folder,
        UniqueId uid,
        IncomingMailLocation? location,
        Func<IMailFolder, UniqueId, IncomingMailLocation?, CancellationToken, Task<T?>> read,
        CancellationToken ct
    )
        where T : class
    {
        try
        {
            return await read(folder, uid, location, ct);
        }
        catch (MessageNotFoundException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }
}
