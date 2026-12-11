using UzonMail.DB.SQL.Core.EmailSending;

namespace UzonMail.CorePlugin.Services.SendCore.Domain;

/// <summary>数据库读取的发件项及本次选定发件箱的回复地址配置。</summary>
public sealed record SendItemPayload(SendingItem Item, string? ReplyToEmails);
