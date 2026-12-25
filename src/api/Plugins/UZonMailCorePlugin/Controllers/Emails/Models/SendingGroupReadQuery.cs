using UzonMail.CorePlugin.Services.SendCore.Utils;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailSending;

namespace UzonMail.CorePlugin.Controllers.Emails.Models;

/// <summary>历史与运行状态共用的无追踪统计投影，支持按实时计数排序后分页。</summary>
public static class SendingGroupReadQuery
{
    public static IQueryable<SendingHistoryResult> Query(
        SqlContext db,
        IQueryable<SendingGroup> groups
    )
    {
        var ids = groups.Select(taskGroup => taskGroup.Id);
        var counts = SendingGroupCounts.Query(db).Where(count => ids.Contains(count.Id));
        return from taskGroup in groups
            join count in counts on taskGroup.Id equals count.Id into joined
            from count in joined.DefaultIfEmpty()
            select new SendingHistoryResult
            {
                Id = taskGroup.Id,
                ObjectId = taskGroup.ObjectId,
                Subjects = taskGroup.Subjects,
                TemplatesCount = taskGroup.Templates!.Count,
                SenderAccountCount =
                    taskGroup.SenderAccountCount > 0
                        ? taskGroup.SenderAccountCount
                        : taskGroup.SenderAccounts!.Count,
                RecipientCount = taskGroup.RecipientCount,
                CcBoxesCount = 0,
                BccBoxesCount = 0,
                Status = taskGroup.Status,
                StatusReason = taskGroup.StatusReason,
                ResumeAtUtc = taskGroup.ResumeAtUtc,
                SendingType = taskGroup.SendingType,
                CreateDate = taskGroup.CreateDate,
                SendStartDate = taskGroup.SendStartDate,
                SendEndDate = taskGroup.SendEndDate,
                ScheduleDate = taskGroup.ScheduleDate,
                TotalCount = (int?)count.TotalCount ?? 0,
                SentCount = (int?)count.SentCount ?? 0,
                PartialSuccessCount = (int?)count.PartialSuccessCount ?? 0,
                AwaitingConfirmationCount = (int?)count.AwaitingConfirmationCount ?? 0,
                SuccessCount = (int?)count.SuccessCount ?? 0
            };
    }
}
