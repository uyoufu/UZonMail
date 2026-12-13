namespace UzonMail.CorePlugin.Services.EmailDecorator;

/// <summary>Optional evaluator supplied by the JS variables plugin.</summary>
public interface IInboxTemplateJsEvaluator
{
    Task<IReadOnlyDictionary<string, InboxTemplateValue>> EvaluateAsync(
        long userId,
        IReadOnlyList<string> expressions,
        InboxTemplateContext context,
        CancellationToken cancellationToken
    );
}

public sealed record InboxTemplateValue(string? Value, bool IsJavaScript, bool Failed = false);

public sealed record InboxTemplateContext(
    string? SenderEmail,
    string? RecipientEmail,
    string? Subject,
    string? Body,
    string? SenderName = null,
    string? RecipientName = null
);

public sealed record InboxTemplateRequest(InboxTemplateContext Context, string? Variable);

public static class InboxTemplateVariables
{
    public static List<string> Extract(string content) =>
        EmailVariableHelper
            .GetAllVariableContents(content)
            .Select(x => x.Trim())
            .Where(x => x.Length > 0)
            .Distinct()
            .ToList();
}
