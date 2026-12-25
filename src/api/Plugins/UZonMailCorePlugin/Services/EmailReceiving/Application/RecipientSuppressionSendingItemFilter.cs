using UzonMail.CorePlugin.Services.SendCore.Interfaces;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.EmailReceiving.Application;

/// <summary>
/// 在发送项进入执行队列前阻止命中组织停发名单的收件人。
/// </summary>
public sealed class RecipientSuppressionSendingItemFilter(
    IRecipientSuppressionService suppressionService
) : ISendingItemFilter, IScopedService<ISendingItemFilter>
{
    public async Task<IReadOnlyDictionary<string, RecipientDeliveryStatus>> CheckAsync(
        long organizationId,
        IReadOnlyCollection<string> emails,
        CancellationToken cancellationToken
    )
    {
        var blocked = await suppressionService.GetSuppressedEmailsAsync(
            organizationId,
            emails,
            cancellationToken
        );
        return blocked.ToDictionary(
            email => email,
            _ => RecipientDeliveryStatus.Suppressed,
            StringComparer.OrdinalIgnoreCase
        );
    }
}
