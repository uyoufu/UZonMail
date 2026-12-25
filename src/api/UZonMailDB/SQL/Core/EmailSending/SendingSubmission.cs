using Microsoft.EntityFrameworkCore;
using UzonMail.DB.SQL.Base;

namespace UzonMail.DB.SQL.Core.EmailSending;

/// <summary>一次实际提交的地址范围和消息标识，供退订、退信及恢复使用。</summary>
[Index(nameof(SendingItemId))]
[Index(nameof(AttemptId), IsUnique = true)]
[Index(nameof(InternetMessageIdKey))]
public sealed class SendingSubmission : SqlId
{
    public long SendingItemId { get; set; }
    public Guid AttemptId { get; set; }
    public string InternetMessageIdKey { get; set; } = string.Empty;
    public string Recipients { get; set; } = string.Empty;
    public bool Accepted { get; set; }
    public bool Uncertain { get; set; }
}
