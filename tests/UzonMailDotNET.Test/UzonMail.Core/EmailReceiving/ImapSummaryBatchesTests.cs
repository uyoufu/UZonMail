using MailKit;
using MailKit.Net.Imap;
using UzonMail.CorePlugin.Services.EmailReceiving;

namespace UzonMailDotNET.Test.UzonMail.Core.EmailReceiving;

[TestClass]
public sealed class ImapSummaryBatchesTests
{
    [TestMethod]
    public void SparseUidsAreSortedDeduplicatedAndBounded()
    {
        var uids = Enumerable
            .Range(0, 140)
            .Select(i => new UniqueId(uint.MaxValue - (uint)i * 2))
            .ToArray();
        var batches = ImapSummaryBatches.Split([.. uids, uids[1], UniqueId.Invalid]).ToArray();

        CollectionAssert.AreEqual(
            new[] { 64, 64, 12 },
            batches.Select(batch => batch.Length).ToArray()
        );
        CollectionAssert.AreEqual(
            uids.Reverse().ToArray(),
            batches.SelectMany(batch => batch).ToArray()
        );
    }

    [TestMethod]
    public async Task UidLengthErrorSplitsFetchButPreservesASingleUidError()
    {
        var ids = Enumerable.Range(1, 4).Select(id => new UniqueId((uint)id)).ToArray();
        var calls = new List<int>();
        var error = new ImapCommandException(
            ImapCommandResponse.Bad,
            "FETCH",
            "UID parameters. Keep the command short."
        );
        Task<IList<IMessageSummary>> Fetch(UniqueId[] batch, CancellationToken ct)
        {
            calls.Add(batch.Length);
            if (batch.Length > 2)
                throw error;
            return Task.FromResult<IList<IMessageSummary>>([]);
        }
        await ImapSummaryBatches.FetchAsync(ids, Fetch, default);
        CollectionAssert.AreEqual(new[] { 4, 2, 2 }, calls.ToArray());
        var failure = await Assert.ThrowsExactlyAsync<ImapCommandException>(
            () => ImapSummaryBatches.FetchAsync([ids[0]], (_, _) => throw error, default)
        );
        Assert.AreSame(error, failure);
    }

    [TestMethod]
    public async Task IncompleteFetchRecoversMissingSummaryAndConfirmsExpungedUid()
    {
        var uids = new[] { new UniqueId(1), new UniqueId(2), new UniqueId(3) };
        var retried = new List<uint>();
        Task<IList<IMessageSummary>> Fetch(UniqueId[] batch, CancellationToken ct)
        {
            if (batch.Length > 1)
                return Task.FromResult<IList<IMessageSummary>>(
                    [Summary(1), Summary(1), Summary(9)]
                );
            retried.Add(batch[0].Id);
            return Task.FromResult<IList<IMessageSummary>>(batch[0].Id == 2 ? [Summary(2)] : []);
        }
        var summaries = await ImapSummaryBatches.FetchForSynchronizationAsync(
            uids,
            Fetch,
            (missing, _) =>
            {
                CollectionAssert.AreEqual(new[] { uids[2] }, missing);
                return Task.FromResult<IList<UniqueId>>([]);
            },
            default
        );
        CollectionAssert.AreEqual(new uint[] { 2, 3 }, retried.ToArray());
        CollectionAssert.AreEqual(
            new uint[] { 1, 2 },
            summaries.Select(x => x.UniqueId.Id).ToArray()
        );
    }

    private static IMessageSummary Summary(uint uid) =>
        new MessageSummary(0) { UniqueId = new UniqueId(uid), Envelope = new Envelope() };
}
