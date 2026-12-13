using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;

namespace UzonMail.CorePlugin.Services.EmailReceiving;

/// <summary>Bounds UID sets for IMAP servers that reject long commands.</summary>
internal static class ImapSummaryBatches
{
    internal const int MaxUidsPerFetch = 64;

    internal static IEnumerable<UniqueId[]> Split(IEnumerable<UniqueId> ids) =>
        ids.Where(x => x.IsValid).DistinctBy(x => x.Id).OrderBy(x => x.Id).Chunk(MaxUidsPerFetch);

    internal static Task<IReadOnlyList<IMessageSummary>> FetchForSynchronizationAsync(
        IMailFolder folder, UniqueId[] ids, CancellationToken ct
    )
    {
        const MessageSummaryItems items =
            MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Flags
            | MessageSummaryItems.InternalDate | MessageSummaryItems.Size | MessageSummaryItems.References;
        return FetchForSynchronizationAsync(
            ids,
            (uids, token) => FetchAsync(folder, uids, items, token),
            (uids, token) => folder.SearchAsync(SearchQuery.Uids(uids), token),
            ct
        );
    }

    internal static async Task<IReadOnlyList<IMessageSummary>> FetchForSynchronizationAsync(
        UniqueId[] ids,
        Func<UniqueId[], CancellationToken, Task<IList<IMessageSummary>>> fetch,
        Func<UniqueId[], CancellationToken, Task<IList<UniqueId>>> search,
        CancellationToken ct
    )
    {
        var requested = ids.Select(x => x.Id).ToHashSet();
        var summaries = new Dictionary<uint, IMessageSummary>();
        foreach (var summary in await fetch(ids, ct))
        {
            if (requested.Contains(summary.UniqueId.Id) && summary.Envelope is not null)
                summaries.TryAdd(summary.UniqueId.Id, summary);
        }

        foreach (var uid in ids.Where(uid => !summaries.ContainsKey(uid.Id)))
        {
            var retry = await fetch([uid], ct);
            var summary = retry.FirstOrDefault(x => x.UniqueId.Id == uid.Id && x.Envelope is not null);
            if (summary is not null)
                summaries.Add(uid.Id, summary);
        }

        var missing = ids.Where(uid => !summaries.ContainsKey(uid.Id)).ToArray();
        if (missing.Length > 0)
        {
            var missingIds = missing.Select(x => x.Id).ToHashSet();
            var remaining = await search(missing, ct);
            if (remaining.Any(uid => missingIds.Contains(uid.Id)))
                throw new InvalidOperationException("IMAP did not return all requested message summaries.");
        }
        return summaries.Values.OrderBy(x => x.UniqueId.Id).ToArray();
    }

    internal static Task<IList<IMessageSummary>> FetchAsync(
        IMailFolder folder,
        UniqueId[] ids,
        MessageSummaryItems items,
        CancellationToken ct
    ) => FetchAsync(ids, (batch, token) => folder.FetchAsync(batch, items, token), ct);

    internal static async Task<IList<IMessageSummary>> FetchAsync(
        UniqueId[] ids,
        Func<UniqueId[], CancellationToken, Task<IList<IMessageSummary>>> fetch,
        CancellationToken ct
    )
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            return await fetch(ids, ct);
        }
        catch (ImapCommandException ex) when (ids.Length > 1 && IsUidLengthRejection(ex))
        {
            var middle = ids.Length / 2;
            var first = await FetchAsync(ids[..middle], fetch, ct);
            var second = await FetchAsync(ids[middle..], fetch, ct);
            return [.. first, .. second];
        }
    }

    private static bool IsUidLengthRejection(ImapCommandException ex) =>
        ex.Response == ImapCommandResponse.Bad
        && (
            ex.Message.Contains("UID parameters", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("too long", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("truncat", StringComparison.OrdinalIgnoreCase)
        );
}
