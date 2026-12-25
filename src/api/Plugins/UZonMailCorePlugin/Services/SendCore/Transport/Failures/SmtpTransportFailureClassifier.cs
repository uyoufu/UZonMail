using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore.Transport;

public sealed class SmtpTransportFailureClassifier
    : ITransportFailureClassifier,
        ISingletonService<ITransportFailureClassifier>
{
    private static readonly HashSet<int> PermanentAuthenticationCodes = [534, 535, 538];

    public TransportResult Classify(Exception exception)
    {
        return exception switch
        {
            OperationCanceledException
                => TransportResult.Failure(SendFailureKind.Cancelled, exception.Message),
            SmtpCommandException smtp => ClassifySmtp(smtp),
            AuthenticationException
            or System.Security.Authentication.AuthenticationException
                => TransportResult.Failure(
                    SendFailureKind.SenderAccountPermanent,
                    "SMTP " + exception.GetType().Name,
                    errorCode: exception.GetType().Name
                ),
            SslHandshakeException
                => TransportResult.Failure(SendFailureKind.Network, "SMTP TLS 握手失败"),
            SocketException
            or IOException
            or TimeoutException
            or ServiceNotConnectedException
            or ServiceNotAuthenticatedException
                => TransportResult.Failure(
                    SendFailureKind.Network,
                    "SMTP " + exception.GetType().Name,
                    errorCode: exception.GetType().Name
                ),
            _
                => TransportResult.Failure(
                    SendFailureKind.Unknown,
                    "SMTP " + exception.GetType().Name,
                    errorCode: exception.GetType().Name
                ),
        };
    }

    private static TransportResult ClassifySmtp(SmtpCommandException exception)
    {
        var statusCode = (int)exception.StatusCode;
        var kind = statusCode switch
        {
            _
                when exception.ErrorCode == SmtpErrorCode.RecipientNotAccepted
                    && statusCode is >= 400 and < 500
                => SendFailureKind.RecipientTemporary,
            _ when PermanentAuthenticationCodes.Contains(statusCode)
                => SendFailureKind.SenderAccountPermanent,
            >= 400 and < 500 => SendFailureKind.Transient,
            _ when IsHardBounce(exception) => SendFailureKind.HardBounce,
            >= 500 when exception.ErrorCode == SmtpErrorCode.RecipientNotAccepted
                => SendFailureKind.RecipientPermanent,
            >= 500 when exception.ErrorCode == SmtpErrorCode.MessageNotAccepted
                => SendFailureKind.MessagePermanent,
            >= 500 => SendFailureKind.MessagePermanent,
            _ => SendFailureKind.Unknown,
        };

        return TransportResult.Failure(
            kind,
            $"SMTP {statusCode} {exception.ErrorCode}",
            statusCode,
            exception.ErrorCode.ToString(),
            exception.Mailbox?.Address
        );
    }

    private static bool IsHardBounce(SmtpCommandException exception)
    {
        if (exception.ErrorCode != SmtpErrorCode.RecipientNotAccepted || exception.Mailbox == null)
            return false;

        return (int)exception.StatusCode >= 500
            && System.Text.RegularExpressions.Regex.IsMatch(
                exception.Message,
                @"\b5\.1\.(1|3|6)\b",
                System.Text.RegularExpressions.RegexOptions.NonBacktracking
            );
    }
}
