using log4net;
using UzonMail.CorePlugin.Services.SendCore.Contexts;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Limits;
using UzonMail.CorePlugin.Services.SendCore.Networking;
using UzonMail.CorePlugin.Services.SendCore.Proxies.Clients;
using UzonMail.CorePlugin.Services.SendCore.SenderAccounts;
using UzonMail.CorePlugin.Services.SendCore.Transport;
using UzonMail.DB.SQL.Core.Emails;

namespace UzonMail.CorePlugin.Services.SendCore.Sender.Smtp;

public sealed class SmtpSender(
    ITransportFailureClassifier failureClassifier,
    SmtpConnector connector,
    ISmtpClientsManager clientManager
) : IEmailTransport
{
    private static readonly ILog Logger = LogManager.GetLogger(typeof(SmtpSender));

    public SendingProtocol Type => SendingProtocol.Smtp;

    public async Task<TransportResult> SendAsync(
        TransportRequest request,
        CancellationToken cancellationToken = default
    )
    {
        var route = request.Route;
        var acquired = await clientManager.AcquireSmtpSessionAsync(
            request.Sender,
            route,
            cancellationToken
        );
        if (!acquired || acquired.Data is null)
        {
            if (acquired is SmtpAcquisitionFailure failed)
                return failed.Failure;
            return TransportResult.Failure(
                route.Kind == NetworkRouteKind.Direct
                    ? SendFailureKind.Network
                    : SendFailureKind.Proxy,
                acquired.Message
            );
        }
        await using var lease = acquired.Data;
        if (lease.ProxyClient is ProxyClientAdapter proxy && !proxy.IsEnable)
        {
            lease.Invalidate();
            return TransportResult.Failure(SendFailureKind.Proxy, "代理在发送前已失效");
        }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            var response = await lease.SendMessageAsync(request.Message, timeout.Token);
            if (response == "调试模式中已阻止真实发件")
                return new(true, SendFailureKind.Simulated, response);
            return new(true, SendFailureKind.None, "SMTP 已受理", 250);
        }
        catch (Exception exception)
        {
            var result = failureClassifier.Classify(exception);
            if (
                result.FailureKind
                is SendFailureKind.Network
                    or SendFailureKind.Cancelled
                    or SendFailureKind.Unknown
            )
                result = TransportResult.Failure(
                    SendFailureKind.Uncertain,
                    "SMTP 提交结果待确认",
                    errorCode: exception.GetType().Name
                );
            lease.Invalidate();
            return result;
        }
    }

    public async Task<TransportResult> ValidateAsync(
        IServiceProvider scopeServiceProvider,
        SenderEmailAddress senderAccount,
        CancellationToken cancellationToken = default
    )
    {
        var smtpUserName = senderAccount.SmtpAuthUserName;
        var smtpPassword = senderAccount.PlainPassword ?? string.Empty;
        var localError = ValidateParameters(senderAccount, smtpUserName, smtpPassword);
        if (localError is not null)
            return localError;

        var routeResolver = scopeServiceProvider.GetRequiredService<INetworkRouteResolver>();
        var routeResult = await routeResolver.ResolveAsync(
            new NetworkRouteRequest(
                new SenderAccountKey(senderAccount.UserId, senderAccount.Id),
                senderAccount.SendingProtocol,
                senderAccount.Email,
                senderAccount.ProxyId,
                []
            ),
            cancellationToken
        );
        if (!routeResult.IsSuccess)
            return TransportResult.Failure(routeResult.FailureKind, routeResult.Message);

        using var client = scopeServiceProvider.GetRequiredService<ThrottlingSmtpClient>();
        client.SetParams(senderAccount.Email);
        client.ProxyClient = routeResult.Route!.ProxyClient;
        try
        {
            await connector.ConnectAndAuthenticateAsync(
                client,
                new SmtpConnectionProfile(
                    senderAccount.SmtpHost,
                    senderAccount.SmtpPort,
                    senderAccount.ConnectionSecurity.ToMailKitSecureSocketOptions(),
                    smtpUserName!,
                    smtpPassword
                ),
                cancellationToken
            );
            return TransportResult.Success(message: $"{smtpUserName} test success");
        }
        catch (Exception exception)
        {
            Logger.Warn(exception.GetType().Name);
            return failureClassifier.Classify(exception);
        }
        finally
        {
            if (client.IsConnected)
                await client.DisconnectAsync(true, CancellationToken.None);
        }
    }

    private static TransportResult? ValidateParameters(
        SenderEmailAddress senderAccount,
        string? smtpUserName,
        string smtpPassword
    )
    {
        if (string.IsNullOrWhiteSpace(senderAccount.SmtpHost))
            return TransportResult.Failure(SendFailureKind.LocalData, "SMTP 服务器地址不能为空");
        if (senderAccount.SmtpPort is <= 0 or > 65535)
            return TransportResult.Failure(SendFailureKind.LocalData, "SMTP 端口号不正确");
        if (string.IsNullOrWhiteSpace(smtpUserName))
            return TransportResult.Failure(SendFailureKind.LocalData, "SMTP 用户名不能为空");
        if (string.IsNullOrEmpty(smtpPassword))
            return TransportResult.Failure(SendFailureKind.LocalData, "SMTP 密码不能为空");
        return null;
    }
}
