using System.Net;
using Newtonsoft.Json.Linq;
using UzonMail.CorePlugin.Services.SendCore.Domain;

namespace UzonMail.CorePlugin.Services.SendCore.Transport.Failures;

/// <summary>将 Graph 和 OAuth HTTP 响应转为可安全公开的结果，保留提交阶段的区别。</summary>
public static class GraphFailureClassifier
{
    public static async Task<TransportResult> ReadAsync(
        HttpResponseMessage response,
        bool oauth,
        CancellationToken token,
        int previousThrottles = 0
    )
    {
        var status = (int)response.StatusCode;
        if (status == 202 && !oauth)
            return new(true, SendFailureKind.None, "Graph 已受理", status);
        if (status == 429)
        {
            var retry = response.Headers.RetryAfter;
            var now = DateTimeOffset.UtcNow;
            var deadline =
                retry?.Date
                ?? now
                    + (
                        retry?.Delta
                        ?? TimeSpan.FromSeconds(5 * (1 << Math.Clamp(previousThrottles, 0, 6)))
                    );
            return TransportResult.Deferred(
                deadline > now ? deadline : now.AddSeconds(1),
                "Graph 请求受限"
            ) with
            {
                ProtocolStatusCode = status
            };
        }

        JObject? body;
        try
        {
            body = JObject.Parse(await response.Content.ReadAsStringAsync(token));
        }
        catch (Newtonsoft.Json.JsonException)
        {
            body = null;
        }
        var error = body?["error"];
        var code = error is JObject obj ? obj.Value<string>("code") : error?.Value<string>();
        var kind = Classify(status, code, oauth);
        var target = (error as JObject)?.Value<string>("target");
        return TransportResult.Failure(
            kind,
            $"Microsoft {(oauth ? "OAuth" : "Graph")} HTTP {status}",
            status,
            kind.ToString(),
            kind == SendFailureKind.RecipientBatch ? target : null
        );
    }

    private static SendFailureKind Classify(int status, string? code, bool oauth)
    {
        if (oauth)
        {
            if (
                code
                is "invalid_grant"
                    or "invalid_client"
                    or "unauthorized_client"
                    or "invalid_scope"
            )
                return SendFailureKind.SenderAccountPermanent;
            return
                status >= 500
                || status is 408 or 409 or 423
                || code is "temporarily_unavailable" or "server_error"
                ? SendFailureKind.Transient
                : SendFailureKind.LocalData;
        }
        return status switch
        {
            400
            or 422
                when code
                    is "ErrorInvalidRecipients"
                        or "ErrorInvalidRecipient"
                        or "ErrorInvalidEmailAddress"
                => SendFailureKind.RecipientBatch,
            401 => SendFailureKind.SenderAccountPermanent,
            403 when code is "ErrorAccessDenied" or "Authorization_RequestDenied"
                => SendFailureKind.SenderAccountPermanent,
            409 or 423 => SendFailureKind.Transient,
            408 => SendFailureKind.Uncertain,
            >= 400 and < 500 => SendFailureKind.MessagePermanent,
            >= 500 when code is "ErrorServerBusy" or "ErrorMailboxStoreUnavailable"
                => SendFailureKind.Transient,
            _ => SendFailureKind.Uncertain
        };
    }
}

public sealed class GraphFailureException(TransportResult result) : Exception(result.Message)
{
    public TransportResult Result { get; } = result;
}
