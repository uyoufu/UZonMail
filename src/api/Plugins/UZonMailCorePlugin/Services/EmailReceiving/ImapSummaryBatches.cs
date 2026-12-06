using MailKit;
using MailKit.Net.Imap;

namespace UzonMail.CorePlugin.Services.EmailReceiving;

/// <summary>Bounds UID sets for IMAP servers that reject long commands.</summary>
internal static class ImapSummaryBatches
{
    internal const int MaxUidsPerFetch = 64;

    internal static IEnumerable<UniqueId[]> Split(IEnumerable<UniqueId> ids) =>
        ids.Where(x => x.IsValid).DistinctBy(x => x.Id).OrderBy(x => x.Id).Chunk(MaxUidsPerFetch);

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
