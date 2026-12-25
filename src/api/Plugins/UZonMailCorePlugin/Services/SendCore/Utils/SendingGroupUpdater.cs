using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.SignalRHubs;
using UzonMail.CorePlugin.SignalRHubs.Extensions;
using UzonMail.CorePlugin.SignalRHubs.SendEmail;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailSending;

namespace UzonMail.CorePlugin.Services.SendCore.Utils;

/// <summary>统一重算并发布组统计。固定数量的异步锁在单进程内序列化同组更新。</summary>
public static class SendingGroupUpdater
{
    private static readonly SemaphoreSlim[] Gates = Enumerable
        .Range(0, 128)
        .Select(_ => new SemaphoreSlim(1, 1))
        .ToArray();

    public static Task<SendingGroup> UpdateSendingGroupSentInfo(SqlContext db, long groupId) =>
        UpdateAndNotifyAsync(db, groupId);

    /// <summary>聚合、保存、推送共用锁，防止旧统计在最新进度之后发布。</summary>
    public static async Task<SendingGroup> UpdateAndNotifyAsync(
        SqlContext db,
        long groupId,
        IHubContext<UzonMailHub, IUzonMailClient>? hub = null,
        DateTime startDate = default,
        SendingGroupStatus? finalStatus = null,
        string? lastMessage = null
    )
    {
        var gate = Gates[(int)((ulong)groupId % (uint)Gates.Length)];
        await gate.WaitAsync();
        try
        {
            var group = await RefreshAsync(db, groupId, finalStatus, lastMessage);
            if (hub is not null)
                await hub.GetUserClient(group.UserId)
                    .SendingGroupProgressChanged(
                        new SendingGroupProgressArg(group, startDate)
                        {
                            ProgressType =
                                finalStatus.HasValue
                                || group.Status
                                    is SendingGroupStatus.Finish
                                        or SendingGroupStatus.Pause
                                        or SendingGroupStatus.Cancel
                                    ? ProgressType.End
                                    : ProgressType.Sending
                        }
                    );
            return group;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>批量状态变更与统计提交共享相同的组锁和数据库事务。</summary>
    public static async Task UpdateStatusesAsync(
        SqlContext db,
        IReadOnlyCollection<long> groupIds,
        SendingGroupStatus status,
        string reason
    )
    {
        var gates = groupIds
            .Select(id => (int)((ulong)id % (uint)Gates.Length))
            .Distinct()
            .Order()
            .Select(index => Gates[index])
            .ToArray();
        foreach (var gate in gates)
            await gate.WaitAsync();
        try
        {
            await using var transaction = db.Database.CurrentTransaction is null
                ? await db.Database.BeginTransactionAsync()
                : null;
            await ApplyStatusAsync(db, groupIds, status, reason);
            await UpdateCountsAsync(db, groupIds);
            if (transaction is not null)
                await transaction.CommitAsync();
        }
        finally
        {
            foreach (var gate in gates)
                gate.Release();
        }
    }

    private static async Task ApplyStatusAsync(
        SqlContext db,
        IReadOnlyCollection<long> groupIds,
        SendingGroupStatus status,
        string reason
    )
    {
        await db
            .SendingGroups.Where(group => groupIds.Contains(group.Id))
            .ExecuteUpdateAsync(setters =>
                setters
                    .SetProperty(group => group.Status, status)
                    .SetProperty(group => group.StatusReason, reason)
                    .SetProperty(group => group.ResumeAtUtc, (DateTime?)null)
            );
        if (status != SendingGroupStatus.Cancel)
            return;
        await db
            .SendingItems.Where(item =>
                groupIds.Contains(item.SendingGroupId)
                && (
                    item.Status == SendingItemStatus.Pending
                    || item.Status == SendingItemStatus.Created
                )
            )
            .ExecuteUpdateAsync(setters =>
                setters
                    .SetProperty(item => item.Status, SendingItemStatus.Cancel)
                    .SetProperty(item => item.SendResult, reason)
            );
        var cancelled = db
            .SendingItems.Where(x =>
                groupIds.Contains(x.SendingGroupId) && x.Status == SendingItemStatus.Cancel
            )
            .Select(x => x.Id);
        await db
            .SendingItemRecipients.Where(x =>
                cancelled.Contains(x.SendingItemId)
                && (
                    x.DeliveryStatus == RecipientDeliveryStatus.Pending
                    || x.DeliveryStatus == RecipientDeliveryStatus.TemporaryFailure
                )
            )
            .ExecuteUpdateAsync(set =>
                set.SetProperty(x => x.DeliveryStatus, RecipientDeliveryStatus.Cancelled)
            );
    }

    private static async Task UpdateCountsAsync(SqlContext db, IReadOnlyCollection<long> groupIds)
    {
        await db
            .SendingGroups.Where(group => groupIds.Contains(group.Id))
            .ExecuteUpdateAsync(setters =>
                setters
                    .SetProperty(
                        group => group.TotalCount,
                        group => db.SendingItems.Count(item => item.SendingGroupId == group.Id)
                    )
                    .SetProperty(
                        group => group.SentCount,
                        group =>
                            db.SendingItems.Count(item =>
                                item.SendingGroupId == group.Id
                                && (
                                    item.Status == SendingItemStatus.Cancel
                                    || item.Status == SendingItemStatus.Invalid
                                    || item.Status == SendingItemStatus.Failed
                                    || item.Status == SendingItemStatus.Success
                                    || item.Status == SendingItemStatus.Read
                                    || item.Status == SendingItemStatus.Unsubscribed
                                    || item.Status == SendingItemStatus.PartialSuccess
                                    || item.Status == SendingItemStatus.Simulated
                                )
                            )
                    )
                    .SetProperty(
                        group => group.SuccessCount,
                        group =>
                            db.SendingItems.Count(item =>
                                item.SendingGroupId == group.Id
                                && (
                                    item.Status == SendingItemStatus.Success
                                    || item.Status == SendingItemStatus.Read
                                )
                            )
                    )
            );
    }

    private static async Task<SendingGroup> RefreshAsync(
        SqlContext db,
        long groupId,
        SendingGroupStatus? finalStatus,
        string? lastMessage
    )
    {
        var counts = await SendingGroupCounts
            .Query(db)
            .Where(x => x.Id == groupId)
            .SingleOrDefaultAsync();
        var group = await db.SendingGroups.FirstAsync(x => x.Id == groupId);
        await db.Entry(group).ReloadAsync();
        group.TotalCount = counts?.TotalCount ?? 0;
        group.SuccessCount = counts?.SuccessCount ?? 0;
        group.SentCount = counts?.SentCount ?? 0;
        group.PartialSuccessCount = counts?.PartialSuccessCount ?? 0;
        group.AwaitingConfirmationCount = counts?.AwaitingConfirmationCount ?? 0;
        if (lastMessage is not null)
            group.LastMessage = lastMessage;
        if (finalStatus.HasValue)
        {
            group.Status = finalStatus.Value;
            group.SendEndDate = DateTime.UtcNow;
        }
        await db.SaveChangesAsync();
        return group;
    }
}
