using UzonMail.Utils.Web.Exceptions;

namespace UzonMail.CorePlugin.Services.Credentials;

/// <summary>统一解析 SMTP 和 IMAP 密码认证用户名，不修改持久化输入。</summary>
public static class ProtocolAuthentication
{
    /// <summary>登录名为空时使用邮箱地址，两者均为空时拒绝认证。</summary>
    public static string ResolveLoginName(string? loginName, string accountEmail)
    {
        var resolved = string.IsNullOrWhiteSpace(loginName)
            ? accountEmail.Trim()
            : loginName.Trim();
        if (string.IsNullOrWhiteSpace(resolved))
            throw new KnownException("邮箱地址不能为空");
        return resolved;
    }
}
