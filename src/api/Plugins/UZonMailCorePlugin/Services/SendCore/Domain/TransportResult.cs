namespace UzonMail.CorePlugin.Services.SendCore.Domain;

public enum SendFailureKind
{
    None,
    HardBounce,
    RecipientPermanent,
    MessagePermanent,
    SenderAccountPermanent,
    Transient,
    Network,
    Proxy,
    LocalData,
    Cancelled,
    Unknown,
    RateLimited,
    Uncertain,
    Simulated,
    RecipientTemporary,
    RecipientBatch,
}

public sealed record TransportResult(
    bool IsSuccess,
    SendFailureKind FailureKind,
    string Message,
    int? ProtocolStatusCode = null,
    string? ErrorCode = null,
    string? RejectedRecipientEmail = null,
    string? ReceiptId = null,
    DateTimeOffset? RetryAtUtc = null
)
{
    public bool IsUncertain => FailureKind == SendFailureKind.Uncertain;

    public static TransportResult Deferred(DateTimeOffset retryAtUtc, string reason) =>
        new(false, SendFailureKind.RateLimited, reason, RetryAtUtc: retryAtUtc);

    public static TransportResult Success(string? receiptId = null, string message = "success") =>
        new(true, SendFailureKind.None, message, ReceiptId: receiptId);

    public static TransportResult Failure(
        SendFailureKind kind,
        string message,
        int? protocolStatusCode = null,
        string? errorCode = null,
        string? rejectedRecipientEmail = null
    ) => new(false, kind, message, protocolStatusCode, errorCode, rejectedRecipientEmail);
}
