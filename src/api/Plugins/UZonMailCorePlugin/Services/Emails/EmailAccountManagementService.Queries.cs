using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Controllers.Emails.DTOs;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.Utils.Web.Exceptions;

namespace UzonMail.CorePlugin.Services.Emails;

public sealed partial class EmailAccountManagementService
{
    public async Task<List<EmailAccountDto>> GetAsync(
        long userId,
        long? emailGroupId,
        string? filter,
        CancellationToken cancellationToken = default
    )
    {
        var emailAccounts = QueryEmailAccounts(userId);
        if (emailGroupId.HasValue)
            emailAccounts = emailAccounts.Where(x => x.EmailGroupId == emailGroupId.Value);
        if (!string.IsNullOrWhiteSpace(filter))
        {
            var normalizedFilter = filter.Trim().ToLowerInvariant();
            emailAccounts = emailAccounts.Where(x =>
                x.Email.ToLower().Contains(normalizedFilter)
                || (x.Name != null && x.Name.ToLower().Contains(normalizedFilter))
            );
        }

        return await SelectDtos(emailAccounts.OrderBy(x => x.Email)).ToListAsync(cancellationToken);
    }

    public async Task<EmailAccountDto> GetAsync(
        long userId,
        long emailAccountId,
        CancellationToken cancellationToken = default
    ) =>
        await SelectDtos(QueryEmailAccounts(userId).Where(x => x.Id == emailAccountId))
            .FirstOrDefaultAsync(cancellationToken) ?? throw new KnownException("邮箱账户不存在");

    public async Task<List<SenderEmailAccountOptionDto>> GetSenderOptionsAsync(
        long userId,
        CancellationToken cancellationToken = default
    ) =>
        await db
            .SenderAccounts.AsNoTracking()
            .Where(x => x.EmailAccount.UserId == userId)
            .OrderBy(x => x.EmailAccount.Email)
            .Select(x => new SenderEmailAccountOptionDto(
                x.Id,
                x.EmailAccount.Email,
                x.EmailAccount.Name,
                x.EmailAccount.Description
            ))
            .ToListAsync(cancellationToken);

    private IQueryable<EmailAccount> QueryEmailAccounts(long userId) =>
        db.EmailAccounts.AsNoTracking().Where(x => x.UserId == userId);

    /// <summary>
    /// 在实体筛选完成后再构造读取模型，避免 EF Core 对 record 构造结果继续筛选时失去成员绑定。
    /// </summary>
    private IQueryable<EmailAccountDto> SelectDtos(IQueryable<EmailAccount> emailAccounts) =>
        emailAccounts.Select(x => new EmailAccountDto(
            x.Id,
            x.EmailGroupId,
            x.Email,
            x.Name,
            x.Description,
            x.Remark,
            x.SenderAccount == null
                ? null
                : new EmailAccountSenderCapabilityDto(
                    x.SenderAccount.Id,
                    x.SenderAccount.Protocol,
                    x.SenderAccount.Status,
                    x.SenderAccount.ValidationFailureReason,
                    x.SenderAccount.ProxyId,
                    x.SenderAccount.MaxSendCountPerDay,
                    x.SenderAccount.SentTotalToday,
                    x.SenderAccount.ReplyToEmails,
                    db.SenderAccountSmtpCredentials.Any(c =>
                        c.SenderAccountId == x.SenderAccount.Id
                    ),
                    db.SenderAccountSmtpCredentials.Where(c =>
                        c.SenderAccountId == x.SenderAccount.Id
                    )
                        .Select(c => new EmailAccountProtocolCredentialDto(
                            c.Host,
                            c.Port,
                            c.ConnectionSecurity,
                            c.LoginName
                        ))
                        .FirstOrDefault()
                ),
            x.ReceivingAccount == null
                ? null
                : new EmailAccountReceivingCapabilityDto(
                    x.ReceivingAccount.Id,
                    x.ReceivingAccount.Protocol,
                    x.ReceivingAccount.Status,
                    x.ReceivingAccount.ContentRetentionDays,
                    x.ReceivingAccount.LastConnectedAtUtc,
                    x.ReceivingAccount.LastError,
                    db.ReceivingAccountImapCredentials.Any(c =>
                        c.ReceivingAccountId == x.ReceivingAccount.Id
                    ),
                    db.ReceivingAccountImapCredentials.Where(c =>
                        c.ReceivingAccountId == x.ReceivingAccount.Id
                    )
                        .Select(c => new EmailAccountProtocolCredentialDto(
                            c.Host,
                            c.Port,
                            c.ConnectionSecurity,
                            c.LoginName
                        ))
                        .FirstOrDefault()
                ),
            x.OAuthCredential == null ? null : x.OAuthCredential.ApplicationSource,
            x.OAuthCredential != null
                && x.OAuthCredential.EncryptedRefreshToken != null
                && x.OAuthCredential.EncryptedRefreshToken != ""
        ));

    private async Task<EmailAccount> FindOwnedAccountAsync(
        long userId,
        long emailAccountId,
        CancellationToken cancellationToken
    ) =>
        await db
            .EmailAccounts.Include(x => x.SenderAccount)
            .Include(x => x.ReceivingAccount)
            .Include(x => x.OAuthCredential)
            .FirstOrDefaultAsync(
                x => x.Id == emailAccountId && x.UserId == userId,
                cancellationToken
            ) ?? throw new KnownException("邮箱账户不存在");

    private async Task EnsureEmailAccountGroupAsync(
        long userId,
        long emailGroupId,
        CancellationToken cancellationToken
    )
    {
        if (
            !await db.EmailGroups.AnyAsync(
                x =>
                    x.Id == emailGroupId
                    && x.UserId == userId
                    && x.Category == EmailGroupCategory.EmailAccount,
                cancellationToken
            )
        )
            throw new KnownException("邮箱账户分组不存在");
    }
}
