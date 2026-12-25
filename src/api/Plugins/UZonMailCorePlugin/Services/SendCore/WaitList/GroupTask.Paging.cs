using System.Collections.Concurrent;
using log4net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using UzonMail.CorePlugin.Services.SendCore.Contexts;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.CorePlugin.Services.SendCore.Interfaces;
using UzonMail.CorePlugin.Services.SendCore.Proxies;
using UzonMail.CorePlugin.Services.SendCore.Reading;
using UzonMail.CorePlugin.Services.SendCore.Runtime;
using UzonMail.CorePlugin.Services.SendCore.SenderAccounts;
using UzonMail.CorePlugin.Services.SendCore.Utils;
using UzonMail.CorePlugin.Services.Settings;
using UzonMail.CorePlugin.Services.Settings.Model;
using UzonMail.CorePlugin.SignalRHubs.Extensions;
using UzonMail.CorePlugin.SignalRHubs.SendEmail;
using UzonMail.DB.Extensions;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Base;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore.WaitList
{
    public partial class GroupTask
    {
        private readonly SemaphoreSlim _pageLock = new(1, 1);

        private async Task LoadNextPage(SendingContext sendingContext)
        {
            await _pageLock.WaitAsync(_lifetime.Token);
            try
            {
                await ReadPageAsync(sendingContext);
            }
            finally
            {
                _pageLock.Release();
            }
        }

        private async Task ReadPageAsync(SendingContext sendingContext)
        {
            if (_sendItemQueue.ReadyCount >= 50 || _delayedItems.Count >= 200)
                return;
            if (_reader == null || _reader.IsCompleted)
                return;

            await _reader.EnsureBufferedAsync();
            var descriptors = new List<SendItemDescriptor>();
            while (_reader.TryRead(out var descriptor))
                descriptors.Add(descriptor!);

            await RegisterDescriptors(sendingContext, descriptors);
        }

        private async Task RegisterDescriptors(
            SendingContext sendingContext,
            IReadOnlyList<SendItemDescriptor> descriptors
        )
        {
            if (descriptors.Count == 0)
                return;

            var existingIds = _sendItemQueue.SendingItemIds.Concat(_delayedItems.Keys).ToHashSet();
            var pending = descriptors.Where(x => !existingIds.Contains(x.Id)).ToList();
            if (pending.Count == 0)
                return;

            var sqlContext = sendingContext.SqlContext;
            var specificSenderAccountIds = pending
                .Where(x => x.SenderAccountId > 0)
                .Select(x => x.SenderAccountId)
                .Distinct()
                .ToList();
            var senderAccounts = await sqlContext
                .SenderAccounts.AsNoTracking()
                .Where(x =>
                    specificSenderAccountIds.Contains(x.Id)
                    && x.EmailAccount.UserId == UserId
                    && x.Status == SenderAccountStatus.Valid
                    && (ProxyIds.Count == 0 || x.Protocol == SendingProtocol.Smtp)
                )
                .Include(x => x.EmailAccount)
                .ThenInclude(x => x.OAuthCredential)
                .Include(x => x.SmtpCredential)
                .ToListAsync();
            var validSenderAccountIds = senderAccounts.Select(x => x.Id).ToHashSet();
            var invalidIds = pending
                .Where(x =>
                    x.SenderAccountId > 0 && !validSenderAccountIds.Contains(x.SenderAccountId)
                )
                .Select(x => x.Id)
                .ToList();
            if (invalidIds.Count > 0)
            {
                await sqlContext.SendingItems.UpdateAsync(
                    x => invalidIds.Contains(x.Id),
                    x =>
                        x.SetProperty(y => y.Status, SendingItemStatus.Invalid)
                            .SetProperty(y => y.SendDate, DateTime.UtcNow)
                            .SetProperty(y => y.SendResult, "指定的发件箱已被删除")
                );
                pending.RemoveAll(x => invalidIds.Contains(x.Id));
            }

            var senderAccountsPool =
                sendingContext.Provider.GetRequiredService<SenderAccountsManager>();
            foreach (var senderAccount in senderAccounts)
            {
                var itemIds = pending
                    .Where(x => x.SenderAccountId == senderAccount.Id)
                    .Select(x => x.Id)
                    .ToList();
                if (itemIds.Count == 0)
                    continue;
                senderAccountsPool.AddSenderAccount(
                    senderAccountRuntimeFactory.Create(
                        senderAccount,
                        SendingGroupId,
                        SenderEmailAddressType.Specific,
                        itemIds
                    )
                );
            }

            var pendingIds = pending.Select(x => x.Id).ToList();
            if (pendingIds.Count > 0)
            {
                await sqlContext.SendingItems.UpdateAsync(
                    x => pendingIds.Contains(x.Id) && x.Status == SendingItemStatus.Created,
                    x => x.SetProperty(y => y.Status, SendingItemStatus.Pending)
                );
                var now = timeProvider.GetUtcNow();
                foreach (var descriptor in pending)
                {
                    if (descriptor.RetryAtUtc is { } due && due > now.UtcDateTime)
                        ScheduleDelayed(descriptor, new DateTimeOffset(due, TimeSpan.Zero));
                    else
                        _sendItemQueue.Add(descriptor);
                }
            }
        }
    }
}
