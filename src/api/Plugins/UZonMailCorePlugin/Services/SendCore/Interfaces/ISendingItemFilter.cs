using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore.Interfaces;

/// <summary>按组织批量检查候选地址，返回排除原因，写回由发件流程负责。</summary>
public interface ISendingItemFilter : IScopedService<ISendingItemFilter>
{
    Task<IReadOnlyDictionary<string, RecipientDeliveryStatus>> CheckAsync(
        long organizationId,
        IReadOnlyCollection<string> emails,
        CancellationToken cancellationToken
    );
}
