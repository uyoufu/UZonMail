using MimeKit;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Networking;
using UzonMail.CorePlugin.Services.SendCore.SenderAccounts;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore.Transport;

/// <summary>单次协议提交只接收发件箱、路由和本次最终邮件。</summary>
public sealed record TransportRequest(
    SenderEmailAddress Sender,
    NetworkRoute Route,
    MimeMessage Message,
    SqlContext? CredentialContext = null
);

public interface IEmailTransport : ISingletonService<IEmailTransport>
{
    SendingProtocol Type { get; }

    Task<TransportResult> SendAsync(
        TransportRequest request,
        CancellationToken cancellationToken = default
    );

    Task<TransportResult> ValidateAsync(
        IServiceProvider scopeServiceProvider,
        SenderEmailAddress senderAccount,
        CancellationToken cancellationToken = default
    );
}

public interface ITransportFailureClassifier
{
    TransportResult Classify(Exception exception);
}
