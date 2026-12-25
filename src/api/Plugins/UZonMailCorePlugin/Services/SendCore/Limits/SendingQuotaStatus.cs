using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Services.SendCore.SenderAccounts;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailSending;

namespace UzonMail.CorePlugin.Services.SendCore.Limits;

/// <summary>按运行时邮箱资格批量同步任务的日额度等待状态。</summary>
public static class SendingQuotaStatus
{
    public static async Task SynchronizeAsync(
        SqlContext db,
        SenderAccountsManager senders,
        IReadOnlyCollection<long> groupIds,
        DateTimeOffset now
    )
    {
        if (groupIds.Count == 0)
            return;
        var blocked = groupIds
            .Where(id => senders.AreAllSenderAccountsQuotaBlocked(id, now))
            .ToArray();
        var resumeAt = now.UtcDateTime.Date.AddDays(1);
        await db
            .SendingGroups.Where(group =>
                blocked.Contains(group.Id)
                && group.Status == SendingGroupStatus.Sending
                && db.SendingItems.Any(item =>
                    item.SendingGroupId == group.Id
                    && (
                        item.Status == SendingItemStatus.Pending
                        || item.Status == SendingItemStatus.Sending
                    )
                )
            )
            .ExecuteUpdateAsync(setters =>
                setters
                    .SetProperty(group => group.Status, SendingGroupStatus.WaitingForQuotaReset)
                    .SetProperty(group => group.StatusReason, "所有可用发件箱均达到当日发送额度")
                    .SetProperty(group => group.ResumeAtUtc, resumeAt)
            );
        await db
            .SendingGroups.Where(group =>
                groupIds.Contains(group.Id)
                && !blocked.Contains(group.Id)
                && group.Status == SendingGroupStatus.WaitingForQuotaReset
            )
            .ExecuteUpdateAsync(setters =>
                setters
                    .SetProperty(group => group.Status, SendingGroupStatus.Sending)
                    .SetProperty(group => group.StatusReason, (string?)null)
                    .SetProperty(group => group.ResumeAtUtc, (DateTime?)null)
            );
    }
}
