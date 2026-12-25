using UzonMail.CorePlugin.Services.SendCore.Contexts;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.SignalRHubs.Extensions;
using UzonMail.CorePlugin.SignalRHubs.SendEmail;
using UzonMail.DB.SQL.Core.EmailSending;

namespace UzonMail.CorePlugin.Services.SendCore.ResponsibilityChains;

public sealed class EmailItemUpdateHandler(DeliveryStore store) : AbstractSendingHandler
{
    protected override async Task<IHandlerResult> HandleCore(SendingContext context)
    {
        var attempt = context.CurrentAttempt;
        if (attempt == null || context.TransportResult is not { } result || context.Batch == null)
            return HandlerResult.Skiped();
        var source = attempt.PreparedItem.SourceItem;
        var decision = SendAttemptDecisionPolicy.Decide(
            result,
            source.TriedCount,
            attempt.PreparedItem.MaxRetryCount,
            context.SenderAccountRetirement
        );
        if (!context.ResultPersisted)
            await store.SaveAsync(context, result, decision);
        if (source.Status == SendingItemStatus.Pending && source.RetryAtUtc is { } retryAt)
        {
            context.GroupTask!.ScheduleRetryEmailItem(
                attempt,
                new DateTimeOffset(retryAt, TimeSpan.Zero)
            );
            context.SendAttemptDecision = new(SendAttemptDisposition.Deferred, result.Message);
        }
        else
        {
            context.GroupTask!.CompleteEmailItem(attempt);
            context.SendAttemptDecision = new(
                source.Status == SendingItemStatus.Success
                    ? SendAttemptDisposition.Succeeded
                    : SendAttemptDisposition.Failed,
                result.Message
            );
        }
        await context
            .HubClient.GetUserClient(source.UserId)
            .SendingItemStatusChanged(new SendingItemStatusChangedArg(source));
        return HandlerResult.Success(result.Message);
    }
}
