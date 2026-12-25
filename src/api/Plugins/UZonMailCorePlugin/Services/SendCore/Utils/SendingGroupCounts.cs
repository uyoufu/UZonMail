using Microsoft.EntityFrameworkCore;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailSending;

namespace UzonMail.CorePlugin.Services.SendCore.Utils;

/// <summary>数据库聚合投影。SentCount 表示进入成功、失败、取消或无效终态的项数。</summary>
public sealed class SendingGroupCounts
{
    public long Id { get; init; }
    public int TotalCount { get; init; }
    public int SentCount { get; init; }
    public int PartialSuccessCount { get; init; }
    public int AwaitingConfirmationCount { get; init; }
    public int SuccessCount { get; init; }

    public static IQueryable<SendingGroupCounts> Query(SqlContext db) =>
        db
            .SendingItems.AsNoTracking()
            .GroupBy(item => item.SendingGroupId)
            .Select(group => new SendingGroupCounts
            {
                Id = group.Key,
                TotalCount = group.Count(),
                SentCount = group.Count(item =>
                    item.Status == SendingItemStatus.Cancel
                    || item.Status == SendingItemStatus.Invalid
                    || item.Status == SendingItemStatus.Failed
                    || item.Status == SendingItemStatus.Success
                    || item.Status == SendingItemStatus.Read
                    || item.Status == SendingItemStatus.Unsubscribed
                    || item.Status == SendingItemStatus.PartialSuccess
                    || item.Status == SendingItemStatus.Simulated
                ),
                PartialSuccessCount = group.Count(item =>
                    item.Status == SendingItemStatus.PartialSuccess
                ),
                AwaitingConfirmationCount = group.Count(item =>
                    item.Status == SendingItemStatus.AwaitingConfirmation
                ),
                SuccessCount = group.Count(item =>
                    item.Status == SendingItemStatus.Success
                    || item.Status == SendingItemStatus.Read
                )
            });
}
