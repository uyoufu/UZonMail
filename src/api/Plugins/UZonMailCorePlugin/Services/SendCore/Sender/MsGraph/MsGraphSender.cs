using System.Security.Authentication;
using log4net;
using MimeKit;
using UzonMail.CorePlugin.Services.SendCore.Contexts;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Limits;
using UzonMail.CorePlugin.Services.SendCore.SenderAccounts;
using UzonMail.CorePlugin.Services.SendCore.Transport;
using UzonMail.CorePlugin.Services.SendCore.Transport.Failures;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.Emails;

namespace UzonMail.CorePlugin.Services.SendCore.Sender.MsGraph;

public sealed class MsGraphSender(IMsGraphClientFactory clientFactory) : IEmailTransport
{
    private static readonly ILog Logger = LogManager.GetLogger(typeof(MsGraphSender));

    public SendingProtocol Type => SendingProtocol.MicrosoftGraph;

    public async Task<TransportResult> SendAsync(
        TransportRequest request,
        CancellationToken cancellationToken = default
    )
    {
        var senderAccount = request.Sender;
        if (request.Route.Kind != Networking.NetworkRouteKind.Direct || senderAccount.ProxyId > 0)
            return TransportResult.Failure(SendFailureKind.LocalData, "Microsoft Graph 发件不支持代理配置");
        var message = request.Message;
        var db = request.CredentialContext ?? throw new InvalidOperationException("缺少 Graph 凭据上下文");
        try
        {
            var client = clientFactory.GetClient(senderAccount);
            await client.AuthenticateAsync(senderAccount, db, cancellationToken);
            try
            {
                return await SubmitAsync(client, message, cancellationToken);
            }
            catch (GraphFailureException ex) when (ex.Result.ProtocolStatusCode == 401)
            {
                client.InvalidateAccessToken();
                await client.AuthenticateAsync(senderAccount, db, cancellationToken);
                return await SubmitAsync(client, message, cancellationToken);
            }
        }
        catch (Exception exception)
        {
            Logger.Warn($"Graph {exception.GetType().Name}");
            return Classify(exception);
        }
    }

    private static async Task<TransportResult> SubmitAsync(
        IMsGraphClient client,
        MimeMessage message,
        CancellationToken token
    )
    {
        try
        {
            var response = await client.SendAsync(message, token);
            return response.Length == 0
                ? new(true, SendFailureKind.None, "Graph 已受理", 202)
                : new(true, SendFailureKind.Simulated, response);
        }
        catch (Exception ex) when (ex is not GraphFailureException)
        {
            return TransportResult.Failure(
                SendFailureKind.Uncertain,
                "Graph 提交结果待确认",
                errorCode: ex.GetType().Name
            );
        }
    }

    public async Task<TransportResult> ValidateAsync(
        IServiceProvider scopeServiceProvider,
        SenderEmailAddress senderAccount,
        CancellationToken cancellationToken = default
    )
    {
        if (senderAccount.ProxyId > 0)
            return TransportResult.Failure(SendFailureKind.LocalData, "Microsoft Graph 发件不支持代理配置");

        try
        {
            var client = clientFactory.GetClient(senderAccount);
            var db = scopeServiceProvider.GetRequiredService<SqlContext>();
            await client.AuthenticateAsync(senderAccount, db, cancellationToken);
            return TransportResult.Success();
        }
        catch (Exception exception)
        {
            Logger.Warn($"Graph {exception.GetType().Name}");
            return Classify(exception);
        }
    }

    private static TransportResult Classify(Exception exception) =>
        exception switch
        {
            GraphFailureException failure => failure.Result,
            OperationCanceledException
                => TransportResult.Failure(SendFailureKind.Cancelled, exception.Message),
            AuthenticationException
                => TransportResult.Failure(
                    SendFailureKind.SenderAccountPermanent,
                    "Graph " + exception.GetType().Name,
                    errorCode: exception.GetType().Name
                ),
            HttpRequestException
            or IOException
            or TimeoutException
                => TransportResult.Failure(
                    SendFailureKind.Network,
                    "Graph " + exception.GetType().Name,
                    errorCode: exception.GetType().Name
                ),
            _
                => TransportResult.Failure(
                    SendFailureKind.Unknown,
                    "Graph " + exception.GetType().Name,
                    errorCode: exception.GetType().Name
                ),
        };
}
