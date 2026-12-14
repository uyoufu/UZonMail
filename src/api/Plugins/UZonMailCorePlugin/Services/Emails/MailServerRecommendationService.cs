using Microsoft.EntityFrameworkCore;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.Utils.Web.Exceptions;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.Emails;

/// <summary>按域名原子更新全局连接推荐。账户保存时参加调用方的事务。</summary>
public sealed class MailServerRecommendationService(SqlContext db) : IScopedService
{
    /// <summary>确认 SMTP 连接参数，邮箱和域名均可作为域名输入。</summary>
    public Task ConfirmSmtpAsync(
        string emailOrDomain,
        ProtocolCredentialInput input,
        CancellationToken cancellationToken = default,
        bool? enableSsl = null
    ) => ConfirmAsync(true, emailOrDomain, input, cancellationToken, enableSsl);

    /// <summary>确认 IMAP 连接参数，邮箱和域名均可作为域名输入。</summary>
    public Task ConfirmImapAsync(
        string emailOrDomain,
        ProtocolCredentialInput input,
        CancellationToken cancellationToken = default
    ) => ConfirmAsync(false, emailOrDomain, input, cancellationToken, null);

    private async Task ConfirmAsync(
        bool isSmtp,
        string emailOrDomain,
        ProtocolCredentialInput input,
        CancellationToken cancellationToken,
        bool? enableSsl
    )
    {
        var domain = MailServerInfoGuess.Domain(emailOrDomain);
        if (
            string.IsNullOrWhiteSpace(domain)
            || string.IsNullOrWhiteSpace(input.Host)
            || input.Port is <= 0 or > 65535
            || !Enum.IsDefined(input.ConnectionSecurity)
        )
            throw new KnownException("服务器推荐配置无效");
        // 表名和附加列只来自固定常量，所有外部输入使用数据库参数。
        var table = isSmtp ? "SmtpInfos" : "ImapInfos";
        var extraColumn = isSmtp ? ", \"EnableSSL\"" : "";
        var extraValue = isSmtp ? ", {6}" : "";
        var extraUpdate = isSmtp ? ", \"EnableSSL\" = excluded.\"EnableSSL\"" : "";
        var sql = $$"""
            INSERT INTO "{{table}}" ("Domain", "Host", "Port", "ConnectionSecurity", "_id", "CreateDate", "IsDeleted", "IsHidden"{{extraColumn}})
            VALUES ({0}, {1}, {2}, {3}, {4}, {5}, false, false{{extraValue}})
            ON CONFLICT ("Domain") DO UPDATE SET "Host" = excluded."Host", "Port" = excluded."Port",
                "ConnectionSecurity" = excluded."ConnectionSecurity", "IsDeleted" = false{{extraUpdate}}
            """;
        object[] parameters =
        [
            domain,
            input.Host.Trim(),
            input.Port,
            (int)input.ConnectionSecurity,
            new SmtpInfo().ObjectId,
            DateTime.UtcNow,
            enableSsl ?? input.ConnectionSecurity != ConnectionSecurity.None
        ];
        await db.Database.ExecuteSqlRawAsync(sql, parameters, cancellationToken);
    }
}
