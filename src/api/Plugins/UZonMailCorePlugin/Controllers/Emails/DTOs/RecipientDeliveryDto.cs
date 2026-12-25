namespace UzonMail.CorePlugin.Controllers.Emails.DTOs;

public sealed record RecipientDeliveryDto(
    string? Email,
    string Role,
    string Status,
    string? Reason,
    Guid? AttemptId
);

public sealed record ResolveDeliveryDto(Guid AttemptId, string Action, string[] Addresses);
