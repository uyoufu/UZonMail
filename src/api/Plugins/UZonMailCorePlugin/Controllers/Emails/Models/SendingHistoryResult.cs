using UzonMail.DB.SQL.Core.EmailSending;

namespace UzonMail.CorePlugin.Controllers.Emails.Models
{
    /// <summary>
    /// 发件历史结果
    /// </summary>
    public sealed class SendingHistoryResult
    {
        public long Id { get; init; }
        public string ObjectId { get; init; } = string.Empty;
        public string Subjects { get; init; } = string.Empty;
        public int TemplatesCount { get; init; }
        public int SenderAccountCount { get; init; }
        public int RecipientCount { get; init; }
        public int CcBoxesCount { get; init; }
        public int BccBoxesCount { get; init; }
        public SendingGroupStatus Status { get; init; }
        public string? StatusReason { get; init; }
        public DateTime? ResumeAtUtc { get; init; }
        public SendingGroupType SendingType { get; init; }
        public DateTime CreateDate { get; init; }
        public DateTime SendStartDate { get; init; }
        public DateTime SendEndDate { get; init; }
        public DateTime ScheduleDate { get; init; }
        public int TotalCount { get; init; }
        public int PartialSuccessCount { get; init; }
        public int AwaitingConfirmationCount { get; init; }
        public int SuccessCount { get; init; }
        public int SentCount { get; init; }

        public SendingHistoryResult() { }

        public SendingHistoryResult(SendingGroup sendingGroup)
        {
            Id = sendingGroup.Id;
            ObjectId = sendingGroup.ObjectId;
            Subjects = sendingGroup.Subjects;
            TemplatesCount = sendingGroup.Templates != null ? sendingGroup.Templates.Count : 0;
            SenderAccountCount = sendingGroup.SenderAccountCount;
            if (SenderAccountCount == 0)
                SenderAccountCount =
                    sendingGroup.SenderAccounts != null ? sendingGroup.SenderAccounts.Count : 0;
            RecipientCount = sendingGroup.RecipientCount;
            if (RecipientCount == 0)
                RecipientCount =
                    sendingGroup.Recipients != null ? sendingGroup.Recipients.Count : 0;
            CcBoxesCount = sendingGroup.CcBoxes != null ? sendingGroup.CcBoxes.Count : 0;
            BccBoxesCount = sendingGroup.BccBoxes != null ? sendingGroup.BccBoxes.Count : 0;
            Status = sendingGroup.Status;
            StatusReason = sendingGroup.StatusReason;
            ResumeAtUtc = sendingGroup.ResumeAtUtc;
            SendingType = sendingGroup.SendingType;
            CreateDate = sendingGroup.CreateDate;
            SendStartDate = sendingGroup.SendStartDate;
            SendEndDate = sendingGroup.SendEndDate;
            ScheduleDate = sendingGroup.ScheduleDate;
            TotalCount = sendingGroup.TotalCount;
            SuccessCount = sendingGroup.SuccessCount;
            SentCount = sendingGroup.SentCount;
        }
    }
}
