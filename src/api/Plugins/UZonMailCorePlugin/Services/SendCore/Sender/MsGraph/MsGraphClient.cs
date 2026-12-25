using System.Security.Authentication;
using log4net;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using Newtonsoft.Json.Linq;
using UzonMail.CorePlugin.Services.Config;
using UzonMail.CorePlugin.Services.Credentials;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.SenderAccounts;
using UzonMail.CorePlugin.Services.SendCore.Transport.Failures;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.Utils.Json;

namespace UzonMail.CorePlugin.Services.SendCore.Sender.MsGraph;

/// <summary>
/// 使用授权码流产生的委托令牌调用 Microsoft Graph。
/// </summary>
public sealed class MsGraphClient(
    ICredentialProtector credentialProtector,
    DebugConfig debugConfig,
    IHttpClientFactory httpClientFactory
) : IMsGraphClient
{
    private readonly HttpClient httpClient = httpClientFactory.CreateClient(nameof(MsGraphClient));
    private int _consecutiveThrottles;
    private static readonly ILog Logger = LogManager.GetLogger(typeof(MsGraphClient));
    private AuthenticationResult2? _authenticationResult;
    private string _authenticationFingerprint = string.Empty;
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private OAuthCredentialSnapshot? _latest;
    private bool _forceRefresh;

    public async Task AuthenticateAsync(
        SenderEmailAddress senderAccount,
        SqlContext db,
        CancellationToken cancellationToken = default
    )
    {
        await _refresh.WaitAsync(cancellationToken);
        try
        {
            await AuthenticateCoreAsync(senderAccount, db, cancellationToken);
        }
        finally
        {
            _refresh.Release();
        }
    }

    private async Task AuthenticateCoreAsync(
        SenderEmailAddress senderAccount,
        SqlContext db,
        CancellationToken cancellationToken
    )
    {
        var oauth = _latest ?? senderAccount.Credentials.OAuth;
        if (oauth is not { Provider: OAuthProvider.Microsoft })
            throw new AuthenticationException("Microsoft Graph 发件账户缺少 Microsoft OAuth 凭据。");
        if (string.IsNullOrWhiteSpace(oauth.ClientId))
            throw new AuthenticationException("Microsoft Graph OAuth ClientId 未配置。");
        if (string.IsNullOrWhiteSpace(oauth.RefreshToken))
            throw new AuthenticationException("Microsoft Graph 授权已失效，请重新授权。");

        var fingerprint = $"{oauth.ClientId}\n{oauth.RefreshToken}";
        if (
            _authenticationResult is { } cached
            && cached.ExpireAt > DateTime.UtcNow
            && _authenticationFingerprint == fingerprint
        )
            return;

        _authenticationFingerprint = fingerprint;
        if (
            !_forceRefresh
            && !string.IsNullOrWhiteSpace(oauth.AccessToken)
            && oauth.AccessTokenExpiresAtUtc > DateTime.UtcNow.AddMinutes(1)
        )
        {
            _authenticationResult = new AuthenticationResult2
            {
                AccessToken = oauth.AccessToken,
                Scope = oauth.AuthorizedScopes,
                ExpiresIn = (oauth.AccessTokenExpiresAtUtc.Value - DateTime.UtcNow).TotalSeconds,
            };
            return;
        }

        var result = await RefreshAccessTokenAsync(oauth, cancellationToken);
        await PersistTokensAsync(db, oauth, result, cancellationToken);
        _forceRefresh = false;
        _authenticationResult = result;
        _latest = oauth with
        {
            RefreshToken = string.IsNullOrWhiteSpace(result.RefreshToken)
                ? oauth.RefreshToken
                : result.RefreshToken,
            AccessToken = result.AccessToken,
            AccessTokenExpiresAtUtc = result.ExpireAt
        };
        _authenticationFingerprint = $"{_latest.ClientId}\n{_latest.RefreshToken}";
    }

    private async Task<AuthenticationResult2> RefreshAccessTokenAsync(
        OAuthCredentialSnapshot oauth,
        CancellationToken cancellationToken
    )
    {
        Dictionary<string, string> form =
            new()
            {
                ["client_id"] = oauth.ClientId,
                ["refresh_token"] = oauth.RefreshToken,
                ["grant_type"] = "refresh_token",
                ["scope"] = oauth.AuthorizedScopes,
            };
        if (!string.IsNullOrWhiteSpace(oauth.ClientSecret))
            form["client_secret"] = oauth.ClientSecret;

        using var response = await httpClient.PostAsync(
            oauth.TokenEndpoint,
            new FormUrlEncodedContent(form),
            cancellationToken
        );
        if (!response.IsSuccessStatusCode)
        {
            var failure = await GraphFailureClassifier.ReadAsync(
                response,
                true,
                cancellationToken,
                _consecutiveThrottles
            );
            _consecutiveThrottles =
                failure.ProtocolStatusCode == 429 ? Math.Min(6, _consecutiveThrottles + 1) : 0;
            throw new GraphFailureException(failure);
        }
        var responseContent = await response.Content.ReadAsStringAsync(cancellationToken);
        var result = responseContent.JsonTo<AuthenticationResult2>();
        if (result == null || string.IsNullOrWhiteSpace(result.AccessToken))
            throw new AuthenticationException("Microsoft Graph OAuth 响应缺少访问令牌。");
        if (
            !result
                .Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Contains("Mail.Send", StringComparer.OrdinalIgnoreCase)
        )
            throw new AuthenticationException("Microsoft Graph 授权缺少 Mail.Send 权限。");
        return result;
    }

    private async Task PersistTokensAsync(
        SqlContext db,
        OAuthCredentialSnapshot oauth,
        AuthenticationResult2 result,
        CancellationToken cancellationToken
    )
    {
        var credential = await db
            .EmailAccountOAuthCredentials.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == oauth.CredentialId, cancellationToken);
        if (credential == null)
            throw new AuthenticationException("Microsoft Graph OAuth 凭据不存在。");

        var refreshToken = string.IsNullOrWhiteSpace(result.RefreshToken)
            ? oauth.RefreshToken
            : result.RefreshToken;
        var protectedAccessToken = credentialProtector.Protect(result.AccessToken);
        var protectedRefreshToken = credentialProtector.Protect(refreshToken);
        credential.EncryptedAccessToken = protectedAccessToken.Ciphertext;
        credential.EncryptedRefreshToken = protectedRefreshToken.Ciphertext;
        credential.EncryptionKeyVersion = protectedAccessToken.KeyVersion;
        credential.AccessTokenExpiresAtUtc = DateTime.UtcNow.AddSeconds(result.ExpiresIn);
        credential.AuthorizedScopes = result.Scope;
        credential.CredentialUpdatedAtUtc = DateTime.UtcNow;

        if (
            credential.ApplicationSource == OAuthApplicationSource.Custom
            && !string.IsNullOrWhiteSpace(oauth.ClientSecret)
        )
            credential.EncryptedClientSecret = credentialProtector
                .Protect(oauth.ClientSecret)
                .Ciphertext;
        else
            credential.EncryptedClientSecret = null;

        var current = await db
            .EmailAccountOAuthCredentials.AsNoTracking()
            .Where(x => x.Id == oauth.CredentialId)
            .Select(x => new
            {
                x.EncryptedRefreshToken,
                x.CredentialUpdatedAtUtc,
                x.EncryptionKeyVersion
            })
            .SingleAsync(cancellationToken);
        if (
            string.IsNullOrEmpty(current.EncryptedRefreshToken)
            || credentialProtector.Unprotect(
                current.EncryptedRefreshToken,
                current.EncryptionKeyVersion
            ) != oauth.RefreshToken
        )
            throw new GraphFailureException(
                TransportResult.Failure(SendFailureKind.Transient, "授权已更新，请重新读取凭据")
            );
        var saved = await db
            .EmailAccountOAuthCredentials.Where(x =>
                x.Id == oauth.CredentialId
                && x.CredentialUpdatedAtUtc == current.CredentialUpdatedAtUtc
                && x.EncryptedRefreshToken == current.EncryptedRefreshToken
            )
            .ExecuteUpdateAsync(
                set =>
                    set.SetProperty(x => x.EncryptedAccessToken, credential.EncryptedAccessToken)
                        .SetProperty(x => x.EncryptedRefreshToken, credential.EncryptedRefreshToken)
                        .SetProperty(x => x.EncryptedClientSecret, credential.EncryptedClientSecret)
                        .SetProperty(x => x.EncryptionKeyVersion, credential.EncryptionKeyVersion)
                        .SetProperty(
                            x => x.AccessTokenExpiresAtUtc,
                            credential.AccessTokenExpiresAtUtc
                        )
                        .SetProperty(
                            x => x.CredentialUpdatedAtUtc,
                            credential.CredentialUpdatedAtUtc
                        )
                        .SetProperty(x => x.AuthorizedScopes, credential.AuthorizedScopes),
                cancellationToken
            );
        if (saved != 1)
            throw new GraphFailureException(
                TransportResult.Failure(SendFailureKind.Transient, "授权更新冲突")
            );
    }

    public void InvalidateAccessToken()
    {
        _authenticationResult = null;
        if (_latest != null)
            _latest = _latest with { AccessToken = null };
        _forceRefresh = true;
    }

    public async Task<string> SendAsync(
        MimeMessage mimeMessage,
        CancellationToken cancellationToken
    )
    {
        if (debugConfig.PreventSending)
            return "调试模式中已阻止真实发件";

        var accessToken =
            _authenticationResult?.AccessToken
            ?? throw new AuthenticationException("发送邮件前必须先完成 OAuth2 验证。");
        using var request = new MsGraphSendMailRequest()
            .WithAccessToken(accessToken)
            .WithMimeMessage(mimeMessage)
            .WithUrl("https://graph.microsoft.com/v1.0/me/sendMail")
            .WithHttpClient(httpClient);
        request.BuildUri();
        using var response = await httpClient.SendAsync(request, cancellationToken);
        var outcome = await GraphFailureClassifier.ReadAsync(
            response,
            false,
            cancellationToken,
            _consecutiveThrottles
        );
        _consecutiveThrottles =
            outcome.ProtocolStatusCode == 429 ? Math.Min(6, _consecutiveThrottles + 1) : 0;
        if (outcome.IsSuccess)
            return string.Empty;

        throw new GraphFailureException(outcome);
    }
}
