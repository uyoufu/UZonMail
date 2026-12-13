using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.DB.SQL;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore.Reading;

public interface ISendPayloadReader
{
    /// <summary>一次读取发件项及所选发件箱的回复地址。发件项不存在时返回 null。</summary>
    Task<SendItemPayload?> ReadAsync(
        SqlContext db,
        long sendingItemId,
        long senderAccountId,
        CancellationToken cancellationToken = default
    );
}

public sealed class EfSendPayloadReader : ISendPayloadReader, ISingletonService<ISendPayloadReader>
{
    public Task<SendItemPayload?> ReadAsync(
        SqlContext db,
        long sendingItemId,
        long senderAccountId,
        CancellationToken cancellationToken = default
    ) => BuildQuery(db, sendingItemId, senderAccountId).FirstOrDefaultAsync(cancellationToken);

    internal static IQueryable<SendItemPayload> BuildQuery(
        SqlContext db,
        long sendingItemId,
        long senderAccountId
    ) =>
        db
            .SendingItems.AsNoTracking()
            .Where(x => x.Id == sendingItemId)
            .Include(x => x.Attachments)
            .Select(item => new SendItemPayload(
                item,
                db.SenderAccounts.AsNoTracking()
                    .Where(sender =>
                        sender.Id == senderAccountId && sender.EmailAccount.UserId == item.UserId
                    )
                    .Select(sender => sender.ReplyToEmails)
                    .FirstOrDefault()
            ));
}
