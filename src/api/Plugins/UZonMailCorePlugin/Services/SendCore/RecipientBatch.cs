using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Interfaces;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore;

/// <summary>从原始名单生成本轮实际收件范围。原始 JSON 由载荷读取器无追踪加载。</summary>
public sealed class RecipientBatch(SqlContext db, IEnumerable<ISendingItemFilter> filters)
    : IScopedService
{
    private static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;
    private List<SendingItemRecipient> _rows = [];
    private SendingItem _item = null!;
    private List<EmailAddress> _to = [];
    private List<EmailAddress> _cc = [];
    private List<EmailAddress> _bcc = [];

    public IReadOnlyList<SendingItemRecipient> Rows => _rows;
    public string[] Addresses { get; private set; } = [];

    public async Task PrepareAsync(SendingItem item, CancellationToken cancellationToken)
    {
        _item = item;
        _to = item.Recipients;
        _cc = item.CC ?? [];
        _bcc = item.BCC ?? [];
        _rows = await db
            .SendingItemRecipients.Where(x => x.SendingItemId == item.Id)
            .ToListAsync(cancellationToken);
        if (_rows.Count == 0)
        {
            AddRows(_to, RecipientRole.Recipient);
            AddRows(_cc, RecipientRole.CC);
            AddRows(_bcc, RecipientRole.BCC);
        }
        foreach (var row in _rows.Where(x => x.DeliveryStatus == RecipientDeliveryStatus.Legacy))
            row.DeliveryStatus = RecipientDeliveryStatus.Pending;
        var candidates = _rows
            .Where(x =>
                x.DeliveryStatus
                    is RecipientDeliveryStatus.Pending
                        or RecipientDeliveryStatus.TemporaryFailure
            )
            .Where(x => x.RetryAtUtc == null || x.RetryAtUtc <= DateTime.UtcNow)
            .Select(x => Normalize(x.RecipientEmail))
            .Distinct(Comparer)
            .ToArray();
        Select(candidates);
        await FilterAsync(cancellationToken);
    }

    private void AddRows(List<EmailAddress> addresses, RecipientRole role)
    {
        foreach (var address in addresses)
        {
            var row = new SendingItemRecipient
            {
                SendingItemId = _item.Id,
                RecipientEmail = address.Email,
                RecipientContactId = address.Id,
                Role = role
            };
            _rows.Add(row);
            db.SendingItemRecipients.Add(row);
        }
    }

    public async Task FilterAsync(CancellationToken token)
    {
        if (Addresses.Length == 0)
            return;
        var blocked = new Dictionary<string, RecipientDeliveryStatus>(Comparer);
        foreach (var filter in filters)
        {
            var matches = await filter.CheckAsync(_item.OrganizationId, Addresses, token);
            foreach (var (email, status) in matches)
                if (!blocked.ContainsKey(email) || status == RecipientDeliveryStatus.Unsubscribed)
                    blocked[email] = status;
        }
        foreach (var row in _rows)
        {
            var address = Normalize(row.RecipientEmail);
            if (
                !Addresses.Contains(address, Comparer)
                || !blocked.TryGetValue(address, out var status)
            )
                continue;
            row.DeliveryStatus = status;
            row.Reason = status == RecipientDeliveryStatus.Unsubscribed ? "已退订" : "组织停发名单";
            row.RetryAtUtc = null;
        }
        if (blocked.Count > 0)
            Select(Addresses.Where(email => !blocked.ContainsKey(email)));
    }

    public void Select(IEnumerable<string> addresses)
    {
        var remaining = addresses.ToHashSet(Comparer);
        _item.Recipients = _to.Where(x => remaining.Remove(Normalize(x.Email))).ToList();
        _item.CC = _cc.Where(x => remaining.Remove(Normalize(x.Email))).ToList();
        _item.BCC = _bcc.Where(x => remaining.Remove(Normalize(x.Email))).ToList();
        Addresses =
        [
            .. _item.Recipients.Concat(_item.CC).Concat(_item.BCC).Select(x => Normalize(x.Email))
        ];
    }

    public static string Normalize(string? email) =>
        email?.Trim().ToLowerInvariant() ?? string.Empty;

    public static SendingItemStatus Status(IEnumerable<SendingItemRecipient> rows)
    {
        var states = rows.Select(row => row.DeliveryStatus).ToHashSet();
        if (states.Contains(RecipientDeliveryStatus.AwaitingConfirmation))
            return SendingItemStatus.AwaitingConfirmation;
        if (states.Contains(RecipientDeliveryStatus.Submitting))
            return SendingItemStatus.Sending;
        if (
            states.Contains(RecipientDeliveryStatus.Pending)
            || states.Contains(RecipientDeliveryStatus.TemporaryFailure)
        )
            return SendingItemStatus.Pending;
        if (states.Contains(RecipientDeliveryStatus.Accepted))
            return states.Count == 1 ? SendingItemStatus.Success : SendingItemStatus.PartialSuccess;
        if (states.Contains(RecipientDeliveryStatus.Simulated))
            return SendingItemStatus.Simulated;
        if (
            states.Contains(RecipientDeliveryStatus.Failed)
            || states.Contains(RecipientDeliveryStatus.Rejected)
        )
            return SendingItemStatus.Failed;
        if (states.Contains(RecipientDeliveryStatus.Cancelled))
            return SendingItemStatus.Cancel;
        return states.Contains(RecipientDeliveryStatus.Unsubscribed)
            ? SendingItemStatus.Unsubscribed
            : SendingItemStatus.Invalid;
    }
}
