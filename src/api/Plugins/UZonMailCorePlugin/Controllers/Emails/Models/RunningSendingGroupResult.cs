using UzonMail.DB.SQL.Core.EmailSending;

namespace UzonMail.CorePlugin.Controllers.Emails.Models
{
    public class RunningSendingGroupResult
    {
        public long Id { get; set; }
        public string Subjects { get; set; }

        public double Progress { get; set; }

        /// <summary>
        /// 总数
        /// </summary>
        public double TotalCount { get; set; }
        public int SentCount { get; set; }
        public int PartialSuccessCount { get; init; }
        public int AwaitingConfirmationCount { get; init; }
        public int SuccessCount { get; set; }
        public SendingGroupStatus Status { get; set; }
        public string? StatusReason { get; set; }
        public DateTime? ResumeAtUtc { get; set; }

        public RunningSendingGroupResult(SendingHistoryResult group)
        {
            Id = group.Id;
            TotalCount = group.TotalCount;
            SentCount = group.SentCount;
            PartialSuccessCount = group.PartialSuccessCount;
            AwaitingConfirmationCount = group.AwaitingConfirmationCount;
            SuccessCount = group.SuccessCount;
            Status = group.Status;
            StatusReason = group.StatusReason;
            ResumeAtUtc = group.ResumeAtUtc;
            Subjects = group.Subjects;
            Progress = TotalCount > 0 ? SentCount / TotalCount : 0;
        }

        public RunningSendingGroupResult(SendingGroup group)
        {
            Id = group.Id;
            Subjects = group.Subjects;
            TotalCount = group.TotalCount;
            SentCount = group.SentCount;
            SuccessCount = group.SuccessCount;
            Status = group.Status;
            StatusReason = group.StatusReason;
            ResumeAtUtc = group.ResumeAtUtc;
            Progress = TotalCount > 0 ? SentCount / TotalCount : 0;
        }
    }
}
