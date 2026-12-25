using UzonMail.DB.SQL.Core.EmailSending;

namespace UzonMail.CorePlugin.Controllers.Emails.Models
{
    public class SendingGroupStatusInfo
    {
        public long Id { get; set; }
        public double TotalCount { get; set; }
        public int SentCount { get; set; }
        public int PartialSuccessCount { get; init; }
        public int AwaitingConfirmationCount { get; init; }
        public int SuccessCount { get; set; }
        public SendingGroupStatus Status { get; set; }
        public string? StatusReason { get; set; }
        public DateTime? ResumeAtUtc { get; set; }

        public SendingGroupStatusInfo(SendingHistoryResult group)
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
        }

        public SendingGroupStatusInfo(SendingGroup group)
        {
            Id = group.Id;
            TotalCount = group.TotalCount;
            SentCount = group.SentCount;
            SuccessCount = group.SuccessCount;
            Status = group.Status;
            StatusReason = group.StatusReason;
            ResumeAtUtc = group.ResumeAtUtc;
        }
    }
}
