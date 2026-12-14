using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Controllers.Emails.DTOs;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailReceiving;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.Utils.Web.Exceptions;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.Emails;

/// <summary>
/// 邮箱身份及其独立发送、收件能力的唯一写入边界。
/// 凭据写入委托给 <see cref="AccountCredentialService"/>，防止敏感字段流入读取模型。
/// </summary>
public sealed partial class EmailAccountManagementService(
    SqlContext db,
    EmailAccountService emailAccountService,
    AccountCredentialService credentialService,
    MailServerRecommendationService recommendations
) : IScopedService
{
    public async Task<EmailAccountDto> CreateAsync(
        long userId,
        long organizationId,
        EmailAccountWriteDto request,
        CancellationToken cancellationToken = default
    )
    {
        ValidateConfiguration(request);
        if (string.IsNullOrWhiteSpace(request.Email))
            throw new KnownException("邮箱地址不能为空");

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await EnsureEmailAccountGroupAsync(userId, request.EmailGroupId, cancellationToken);
        var emailAccount = await emailAccountService.GetOrCreateAsync(
            userId,
            organizationId,
            request.Email,
            request.Name,
            request.Description,
            request.Remark,
            cancellationToken
        );
        emailAccount.EmailGroupId = request.EmailGroupId;
        await db.SaveChangesAsync(cancellationToken);
        await db.Entry(emailAccount).Reference(x => x.OAuthCredential).LoadAsync(cancellationToken);

        await ApplyCapabilitiesAsync(emailAccount, request, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await GetAsync(userId, emailAccount.Id, cancellationToken);
    }

    public async Task<EmailAccountDto> UpdateAsync(
        long userId,
        long emailAccountId,
        EmailAccountWriteDto request,
        CancellationToken cancellationToken = default
    )
    {
        ValidateConfiguration(request);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await EnsureEmailAccountGroupAsync(userId, request.EmailGroupId, cancellationToken);
        var emailAccount = await FindOwnedAccountAsync(userId, emailAccountId, cancellationToken);
        emailAccount.EmailGroupId = request.EmailGroupId;
        emailAccount.Name = request.Name;
        emailAccount.Description = request.Description;
        emailAccount.Remark = request.Remark;
        await db.SaveChangesAsync(cancellationToken);

        await ApplyCapabilitiesAsync(emailAccount, request, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await GetAsync(userId, emailAccount.Id, cancellationToken);
    }

    public async Task MoveAsync(
        long userId,
        MoveEmailAccountsDto request,
        CancellationToken cancellationToken = default
    )
    {
        var accountIds = request.EmailAccountIds.Distinct().ToList();
        if (accountIds.Count == 0)
            return;

        await EnsureEmailAccountGroupAsync(userId, request.TargetEmailGroupId, cancellationToken);
        var matchedCount = await db
            .EmailAccounts.Where(x => x.UserId == userId && accountIds.Contains(x.Id))
            .ExecuteUpdateAsync(
                setter => setter.SetProperty(x => x.EmailGroupId, request.TargetEmailGroupId),
                cancellationToken
            );
        if (matchedCount != accountIds.Count)
            throw new KnownException("部分邮箱账户不存在或不属于当前用户");
    }

    public async Task DeleteAsync(
        long userId,
        long emailAccountId,
        CancellationToken cancellationToken = default
    )
    {
        var emailAccount = await FindOwnedAccountAsync(userId, emailAccountId, cancellationToken);
        if (emailAccount.SenderAccount != null)
            await DisableSenderAsync(emailAccount.SenderAccount, cancellationToken);
        if (emailAccount.ReceivingAccount != null)
            await DisableReceivingAsync(emailAccount.ReceivingAccount, cancellationToken);

        await db
            .EmailAccountOAuthCredentials.Where(x => x.EmailAccountId == emailAccount.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.IsDeleted, true), cancellationToken);
        emailAccount.IsDeleted = true;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteInvalidSenderCapabilitiesAsync(
        long userId,
        long emailGroupId,
        CancellationToken cancellationToken = default
    )
    {
        var accounts = await db
            .EmailAccounts.Include(x => x.SenderAccount)
            .Include(x => x.ReceivingAccount)
            .Where(x =>
                x.UserId == userId
                && x.EmailGroupId == emailGroupId
                && x.SenderAccount != null
                && x.SenderAccount.Status == SenderAccountStatus.Invalid
            )
            .ToListAsync(cancellationToken);
        foreach (var account in accounts)
        {
            await DisableSenderAsync(account.SenderAccount!, cancellationToken);
            if (account.ReceivingAccount == null)
            {
                account.IsDeleted = true;
                await db
                    .EmailAccountOAuthCredentials.Where(x => x.EmailAccountId == account.Id)
                    .ExecuteUpdateAsync(
                        x => x.SetProperty(y => y.IsDeleted, true),
                        cancellationToken
                    );
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task ApplyCapabilitiesAsync(
        EmailAccount emailAccount,
        EmailAccountWriteDto request,
        CancellationToken cancellationToken
    )
    {
        var senderAccount = await ApplySenderCapabilityAsync(
            emailAccount,
            request,
            cancellationToken
        );
        var receivingAccount = await ApplyReceivingCapabilityAsync(
            emailAccount,
            request,
            cancellationToken
        );
        await db.SaveChangesAsync(cancellationToken);

        if (request.ConfigurationKind == EmailAccountConfigurationKind.Basic)
        {
            await ApplyBasicCredentialsAsync(
                emailAccount,
                senderAccount,
                receivingAccount,
                request,
                cancellationToken
            );
            if (emailAccount.OAuthCredential != null)
                emailAccount.OAuthCredential.IsDeleted = true;
            else
            {
                await db
                    .EmailAccountOAuthCredentials.Where(x => x.EmailAccountId == emailAccount.Id)
                    .ExecuteUpdateAsync(
                        x => x.SetProperty(y => y.IsDeleted, true),
                        cancellationToken
                    );
            }
            return;
        }

        var mustConfigureOAuth =
            emailAccount.OAuthCredential == null || request.MicrosoftGraphApplication != null;
        if (!mustConfigureOAuth)
            return;

        var application =
            request.MicrosoftGraphApplication ?? new MicrosoftGraphApplicationWriteDto();
        await credentialService.ConfigureMicrosoftOAuthAsync(
            emailAccount,
            new MicrosoftOAuthApplicationInput(
                application.ApplicationSource,
                application.TenantId,
                application.ClientId,
                application.ClientSecret
            ),
            cancellationToken
        );
    }

    private async Task<SenderAccount?> ApplySenderCapabilityAsync(
        EmailAccount emailAccount,
        EmailAccountWriteDto request,
        CancellationToken cancellationToken
    )
    {
        if (!request.Sender.IsEnabled)
        {
            if (emailAccount.SenderAccount != null)
                await DisableSenderAsync(emailAccount.SenderAccount, cancellationToken);
            return null;
        }

        var protocol =
            request.ConfigurationKind == EmailAccountConfigurationKind.Basic
                ? SendingProtocol.Smtp
                : SendingProtocol.MicrosoftGraph;
        var authenticationMethod =
            protocol == SendingProtocol.Smtp
                ? AuthenticationMethod.Password
                : AuthenticationMethod.OAuth2;
        var senderAccount = await GetOrCreateSenderAsync(
            emailAccount,
            protocol,
            authenticationMethod,
            cancellationToken
        );
        senderAccount.ProxyId = protocol == SendingProtocol.Smtp ? request.Sender.ProxyId : null;
        senderAccount.MaxSendCountPerDay = Math.Max(0, request.Sender.MaxSendCountPerDay);
        senderAccount.ReplyToEmails = request.Sender.ReplyToEmails;
        return senderAccount;
    }

    private async Task<ReceivingAccount?> ApplyReceivingCapabilityAsync(
        EmailAccount emailAccount,
        EmailAccountWriteDto request,
        CancellationToken cancellationToken
    )
    {
        if (!request.Receiving.IsEnabled)
        {
            if (emailAccount.ReceivingAccount != null)
                await DisableReceivingAsync(emailAccount.ReceivingAccount, cancellationToken);
            return null;
        }

        var protocol =
            request.ConfigurationKind == EmailAccountConfigurationKind.Basic
                ? ReceivingProtocol.Imap
                : ReceivingProtocol.MicrosoftGraph;
        var authenticationMethod =
            protocol == ReceivingProtocol.Imap
                ? AuthenticationMethod.Password
                : AuthenticationMethod.OAuth2;
        var receivingAccount = await GetOrCreateReceivingAsync(
            emailAccount,
            protocol,
            authenticationMethod,
            cancellationToken
        );
        receivingAccount.ContentRetentionDays = ValidateRetentionDays(
            request.Receiving.ContentRetentionDays
        );
        return receivingAccount;
    }

    private async Task ApplyBasicCredentialsAsync(
        EmailAccount emailAccount,
        SenderAccount? senderAccount,
        ReceivingAccount? receivingAccount,
        EmailAccountWriteDto request,
        CancellationToken cancellationToken
    )
    {
        if (senderAccount != null)
            await ApplySmtpCredentialAsync(
                emailAccount.Email,
                senderAccount,
                request.Sender.SmtpCredential,
                cancellationToken
            );
        if (receivingAccount == null)
            return;
        var credential = request.Receiving.ImapCredential;
        if (credential != null)
        {
            var input = new ProtocolCredentialInput(
                credential.Host,
                credential.Port,
                credential.ConnectionSecurity,
                credential.LoginName,
                credential.Password
            );
            var connectionChanged = await credentialService.SetImapCredentialAsync(
                receivingAccount,
                input,
                emailAccount.Email,
                cancellationToken
            );
            if (connectionChanged)
                await recommendations.ConfirmImapAsync(
                    emailAccount.Email,
                    input,
                    cancellationToken
                );
            return;
        }
        if (await HasImapCredentialAsync(receivingAccount.Id, cancellationToken))
            return;
        // 收件能力默认存在，允许稍后补齐 IMAP 凭据。
        receivingAccount.Status = ReceivingAccountStatus.ConfigurationRequired;
        receivingAccount.LastError = "IMAP 凭据未配置";
    }

    private async Task ApplySmtpCredentialAsync(
        string email,
        SenderAccount senderAccount,
        SmtpCredentialWriteDto? credential,
        CancellationToken cancellationToken
    )
    {
        if (credential == null)
        {
            if (!await HasSmtpCredentialAsync(senderAccount.Id, cancellationToken))
                throw new KnownException("启用 SMTP 发件设置时必须填写凭据");
            return;
        }
        var input = new ProtocolCredentialInput(
            credential.Host,
            credential.Port,
            credential.ConnectionSecurity,
            credential.LoginName,
            credential.Password
        );
        var connectionChanged = await credentialService.SetSmtpCredentialAsync(
            senderAccount,
            input,
            email,
            cancellationToken
        );
        if (connectionChanged)
            await recommendations.ConfirmSmtpAsync(email, input, cancellationToken);
    }

    private async Task<SenderAccount> GetOrCreateSenderAsync(
        EmailAccount emailAccount,
        SendingProtocol protocol,
        AuthenticationMethod authenticationMethod,
        CancellationToken cancellationToken
    )
    {
        var senderAccount =
            emailAccount.SenderAccount
            ?? await db
                .SenderAccounts.IgnoreQueryFilters()
                .FirstOrDefaultAsync(x => x.EmailAccountId == emailAccount.Id, cancellationToken);
        if (senderAccount == null)
        {
            senderAccount = new SenderAccount { EmailAccountId = emailAccount.Id };
            db.SenderAccounts.Add(senderAccount);
        }

        if (senderAccount.Protocol != protocol)
            await DisableSmtpCredentialAsync(senderAccount.Id, cancellationToken);
        senderAccount.IsDeleted = false;
        senderAccount.Protocol = protocol;
        senderAccount.AuthenticationMethod = authenticationMethod;
        senderAccount.Status = SenderAccountStatus.Unverified;
        senderAccount.ValidationFailureReason = null;
        emailAccount.SenderAccount = senderAccount;
        return senderAccount;
    }

    private async Task<ReceivingAccount> GetOrCreateReceivingAsync(
        EmailAccount emailAccount,
        ReceivingProtocol protocol,
        AuthenticationMethod authenticationMethod,
        CancellationToken cancellationToken
    )
    {
        var receivingAccount =
            emailAccount.ReceivingAccount
            ?? await db
                .ReceivingAccounts.IgnoreQueryFilters()
                .FirstOrDefaultAsync(x => x.EmailAccountId == emailAccount.Id, cancellationToken);
        if (receivingAccount == null)
        {
            receivingAccount = new ReceivingAccount { EmailAccountId = emailAccount.Id };
            db.ReceivingAccounts.Add(receivingAccount);
        }

        if (receivingAccount.Protocol != protocol)
            await DisableImapCredentialAsync(receivingAccount.Id, cancellationToken);
        receivingAccount.IsDeleted = false;
        receivingAccount.Protocol = protocol;
        receivingAccount.AuthenticationMethod = authenticationMethod;
        receivingAccount.Status = ReceivingAccountStatus.Unverified;
        receivingAccount.LastError = null;
        emailAccount.ReceivingAccount = receivingAccount;
        return receivingAccount;
    }

    private async Task DisableSenderAsync(
        SenderAccount senderAccount,
        CancellationToken cancellationToken
    )
    {
        await DisableSmtpCredentialAsync(senderAccount.Id, cancellationToken);
        senderAccount.IsDeleted = true;
    }

    private async Task DisableReceivingAsync(
        ReceivingAccount receivingAccount,
        CancellationToken cancellationToken
    )
    {
        await DisableImapCredentialAsync(receivingAccount.Id, cancellationToken);
        receivingAccount.IsDeleted = true;
    }

    private Task<int> DisableSmtpCredentialAsync(
        long senderAccountId,
        CancellationToken cancellationToken
    ) =>
        db
            .SenderAccountSmtpCredentials.Where(x => x.SenderAccountId == senderAccountId)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.IsDeleted, true), cancellationToken);

    private Task<int> DisableImapCredentialAsync(
        long receivingAccountId,
        CancellationToken cancellationToken
    ) =>
        db
            .ReceivingAccountImapCredentials.Where(x => x.ReceivingAccountId == receivingAccountId)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.IsDeleted, true), cancellationToken);

    private Task<bool> HasSmtpCredentialAsync(
        long senderAccountId,
        CancellationToken cancellationToken
    ) =>
        db.SenderAccountSmtpCredentials.AnyAsync(
            x => x.SenderAccountId == senderAccountId,
            cancellationToken
        );

    private Task<bool> HasImapCredentialAsync(
        long receivingAccountId,
        CancellationToken cancellationToken
    ) =>
        db.ReceivingAccountImapCredentials.AnyAsync(
            x => x.ReceivingAccountId == receivingAccountId,
            cancellationToken
        );

    private static void ValidateConfiguration(EmailAccountWriteDto request)
    {
        if (
            request.ConfigurationKind
            is not (
                EmailAccountConfigurationKind.Basic
                or EmailAccountConfigurationKind.MicrosoftGraph
            )
        )
            throw new KnownException("不支持的邮箱账户类型");
        if (!request.Sender.IsEnabled && !request.Receiving.IsEnabled)
            throw new KnownException("至少需要启用发件设置或收件设置");
    }

    private static int ValidateRetentionDays(int retentionDays)
    {
        if (retentionDays is < 1 or > 3650)
            throw new KnownException("邮件保留天数必须在 1 到 3650 之间");
        return retentionDays;
    }
}
