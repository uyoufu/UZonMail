using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;
using UzonMail.CorePlugin.Services.Files;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.DB.SQL.Core.Files;
using UzonMail.Utils.Json;

namespace UzonMail.CorePlugin.Database.SQL.EmailSending
{
    /// <summary>
    /// 用于生成发送项
    /// 请确保数据经过验证
    /// </summary>
    /// <param name="db">当前事务的数据库上下文。</param>
    /// <param name="group">正在创建的发件组。</param>
    /// <param name="maxSendingBatchSize">合并发件的最大收件人数。</param>
    /// <param name="allowDuplicateSending">是否保留 Excel 中的重复收件行。</param>
    /// <param name="excelAttachments">已由创建服务校验过的 Excel 附件映射。</param>
    /// <param name="organizationId">当前发件用户所属组织，用于过滤组织内无效收件箱。</param>
    public class SendingItemsBuilder(
        SqlContext db,
        SendingGroup group,
        int maxSendingBatchSize,
        bool allowDuplicateSending,
        IReadOnlyDictionary<string, FileUsage> excelAttachments,
        long organizationId
    )
    {
        /// <summary>
        /// 批量发件时的大小
        /// </summary>
        private readonly int _batchSize = maxSendingBatchSize;

        /// <summary>
        /// 生成并保存
        /// </summary>
        /// <returns></returns>
        public async Task<List<SendingItem>> GenerateAndSave()
        {
            // 获取收件箱
            List<SendingRecipient> recipients = await GetAllRecipients();
            // 更新发件箱总数
            group.RecipientCount = recipients.Count;

            // allRecipients 有的是从数据中解析得到的，需要获取其 id
            var recipientContactsWithoutId = recipients
                .Select(x => x.RecipientContact)
                .Where(x => x.Id == 0)
                .ToList();
            // 获取当前用户下的发件箱
            var recipientContactsEmails = recipientContactsWithoutId
                .Select(x => x.Email)
                .Distinct()
                .ToList();
            var recipientContacts = await db
                .RecipientContacts.AsNoTracking()
                .Where(x => x.UserId == group.UserId && recipientContactsEmails.Contains(x.Email))
                .ToListAsync();
            recipientContactsWithoutId.ForEach(x =>
            {
                var existRecipientContact = recipientContacts.FirstOrDefault(i =>
                    string.Equals(i.Email, x.Email, StringComparison.OrdinalIgnoreCase)
                );
                if (existRecipientContact == null)
                {
                    recipients.RemoveAll(recipient =>
                        ReferenceEquals(recipient.RecipientContact, x)
                    );
                    return;
                }
                x.Id = existRecipientContact.Id;
            });

            // 生成发件项与收件箱对应关系
            var sendingItems = GenerateSendingItems(recipients);

            // 保存到数据库中
            db.SendingItems.AddRange(sendingItems);
            await db.SaveChangesAsync();

            var userInfo = await db
                .Users.AsNoTracking()
                .Where(x => x.Id == group.UserId)
                .FirstAsync();

            // 保存关系
            var sendingItemRecipientContactRelations = new List<SendingItemRecipient>();
            foreach (var sendingItem in sendingItems)
            {
                // 添加组织 id
                sendingItem.OrganizationId = userInfo.OrganizationId;

                var temps = new List<SendingItemRecipient>();
                sendingItem.Recipients?.ForEach(recipientContact =>
                {
                    var sendingItemRecipientContact = new SendingItemRecipient()
                    {
                        SendingItemId = sendingItem.Id,
                        DeliveryStatus = RecipientDeliveryStatus.Pending,
                        RecipientContactId = recipientContact.Id,
                        RecipientEmail = recipientContact.Email,
                        Role = RecipientRole.Recipient
                    };
                    temps.Add(sendingItemRecipientContact);
                });

                sendingItem.CC?.ForEach(recipientContact =>
                {
                    var sendingItemRecipientContact = new SendingItemRecipient()
                    {
                        SendingItemId = sendingItem.Id,
                        DeliveryStatus = RecipientDeliveryStatus.Pending,
                        RecipientContactId = recipientContact.Id,
                        RecipientEmail = recipientContact.Email,
                        Role = RecipientRole.CC
                    };
                    temps.Add(sendingItemRecipientContact);
                });

                sendingItem.BCC?.ForEach(recipientContact =>
                {
                    var sendingItemRecipientContact = new SendingItemRecipient()
                    {
                        SendingItemId = sendingItem.Id,
                        DeliveryStatus = RecipientDeliveryStatus.Pending,
                        RecipientContactId = recipientContact.Id,
                        RecipientEmail = recipientContact.Email,
                        Role = RecipientRole.BCC
                    };
                    temps.Add(sendingItemRecipientContact);
                });

                // 更新搜索关键字
                sendingItem.RecipientEmails = string.Join(",", temps.Select(x => x.RecipientEmail));
                sendingItemRecipientContactRelations.AddRange(temps);
            }
            await MarkInvalidRecipientsAsync(sendingItems, sendingItemRecipientContactRelations);
            db.SendingItemRecipients.AddRange(sendingItemRecipientContactRelations);
            await db.SaveChangesAsync();

            return sendingItems;
        }

        /// <summary>
        /// 获取收件人及其对应的 Excel 行数据。
        /// </summary>
        /// <returns></returns>
        private async Task MarkInvalidRecipientsAsync(
            List<SendingItem> items,
            List<SendingItemRecipient> rows
        )
        {
            var invalid = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var addresses = rows.Select(x => x.RecipientEmail)
                .Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var page in addresses.Chunk(500))
            {
                var blocked = await db
                    .RecipientContacts.IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(x =>
                        x.OrganizationId == organizationId
                        && x.ValidationStatus == RecipientValidationStatus.Invalid
                        && page.Contains(x.Email)
                    )
                    .Select(x => x.Email)
                    .ToListAsync();
                invalid.UnionWith(blocked);
            }
            if (invalid.Count == 0)
                return;
            var excluded = new HashSet<long>();
            foreach (var groupRows in rows.GroupBy(x => x.SendingItemId))
            {
                foreach (
                    var row in groupRows.Where(x =>
                        x.RecipientEmail != null && invalid.Contains(x.RecipientEmail)
                    )
                )
                {
                    row.DeliveryStatus = RecipientDeliveryStatus.Suppressed;
                    row.Reason = "组织内已标记为无效地址";
                }
                if (groupRows.All(x => x.DeliveryStatus == RecipientDeliveryStatus.Suppressed))
                    excluded.Add(groupRows.Key);
            }
            foreach (var item in items.Where(x => excluded.Contains(x.Id)))
            {
                item.Status = SendingItemStatus.Invalid;
                item.SendResult = "全部收件地址已标记为无效";
            }
        }

        private async Task<List<SendingRecipient>> GetAllRecipients()
        {
            List<EmailAddress> recipientContacts = [];
            recipientContacts.AddRange(group.Recipients);

            // 按组添加
            if (group.RecipientContactGroups?.Count > 0)
            {
                var groupIds = group.RecipientContactGroups.Select(x => x.Id).ToList();
                var temps = await db
                    .RecipientContacts.AsNoTracking()
                    .Where(x => x.UserId == group.UserId && groupIds.Contains(x.EmailGroupId))
                    .ToListAsync();
                recipientContacts.AddRange(
                    temps.ConvertAll(x =>
                    {
                        return new EmailAddress()
                        {
                            Id = x.Id,
                            Name = x.Name,
                            Email = x.Email
                        };
                    })
                );
            }

            var recipients = recipientContacts
                .GroupBy(x => x.Email, StringComparer.OrdinalIgnoreCase)
                .Select(x => new SendingRecipient(x.First()))
                .ToList();
            if (group.Data == null)
                return recipients;

            var recipientByEmail = recipients.ToDictionary(
                x => x.RecipientContact.Email,
                StringComparer.OrdinalIgnoreCase
            );
            foreach (var data in group.Data.OfType<JObject>())
            {
                var row = new SendingItemExcelData(data);
                if (string.IsNullOrEmpty(row.RecipientEmail))
                    continue;

                if (recipientByEmail.TryGetValue(row.RecipientEmail, out var existingRecipient))
                {
                    if (existingRecipient.ExcelData == null)
                    {
                        existingRecipient.ExcelData = row;
                        continue;
                    }

                    if (!allowDuplicateSending)
                        continue;
                }

                var recipient = new SendingRecipient(
                    new EmailAddress { Email = row.RecipientEmail, Name = row.RecipientName },
                    row
                );
                recipients.Add(recipient);
                recipientByEmail.TryAdd(row.RecipientEmail, recipient);
            }

            return recipients;
        }

        /// <summary>
        /// 开始生成发送项
        /// 当满足以下条件时，对收件人进行合并处理
        /// 1-发件人只有一个
        /// 2-没有数据
        /// 3-只有一个模板或者没有模板
        /// </summary>
        /// <param name="recipients"></param>
        /// <returns></returns>
        private List<SendingItem> GenerateSendingItems(List<SendingRecipient> recipients)
        {
            // 合并发件的情况
            if (
                group.SendBatch
                && group.SenderAccounts.Count == 1
                && (group.Data == null || group.Data.Count == 0)
                && (group.Templates == null || group.Templates.Count <= 1)
            )
            {
                // 批量发送时，设置按最大批量进行分割
                // 批量数包含抄送和密送
                int actualBatchSize = _batchSize;
                if (group.CcBoxes != null)
                {
                    actualBatchSize -= group.CcBoxes.Count;
                }
                if (group.BccBoxes != null)
                {
                    actualBatchSize -= group.BccBoxes.Count;
                }
                actualBatchSize = Math.Max(1, actualBatchSize);

                // 分批发送
                List<SendingItem> sendingItemsResult = [];
                int total = 0;
                while (total < recipients.Count)
                {
                    var recipientContactsTemp = recipients
                        .Skip(total)
                        .Take(actualBatchSize)
                        .Select(x => x.RecipientContact)
                        .ToList();
                    total += recipientContactsTemp.Count;

                    var sendingItem = CreateSendingItemSnapshot(recipientContactsTemp, null);
                    // TODO: 因为只有发件有一个时，才会被合并，后期考虑优化
                    sendingItem.SenderAccountId = group.SenderAccounts[0].Id;
                    sendingItem.SenderEmail = group.SenderAccounts[0].Email;
                    sendingItem.IsSendingBatch = true;
                    sendingItemsResult.Add(sendingItem);
                }
                return sendingItemsResult;
            }

            List<SendingItem> sendingItems = [];
            foreach (var recipient in recipients)
            {
                var excelRow = recipient.ExcelData;
                var sendingItem = CreateSendingItemSnapshot([recipient.RecipientContact], excelRow);
                // 在发送时，才会设置具体的模板
                sendingItems.Add(sendingItem);

                if (excelRow == null)
                    continue;

                // 设置发件箱
                sendingItem.SenderAccountId = excelRow.SenderAccountId;
                sendingItem.SenderEmail = excelRow.SenderEmail;
                if (excelRow.SenderAccountId > 0 && excelRow.ProxyId > 0)
                {
                    // 代理 Id
                    sendingItem.ProxyId = excelRow.ProxyId;
                }

                // 指定模板
                if (excelRow.TemplateId > 0)
                {
                    sendingItem.EmailTemplateId = excelRow.TemplateId;
                }

                // 覆盖正文
                // 正文和模板在 SendGroupTask.Init() 中设置

                // 保存数据
                sendingItem.Data = excelRow;
            }

            return sendingItems;
        }

        /// <summary>
        /// 创建与发件组隔离的邮件项快照，行级非空集合覆盖全局集合。
        /// </summary>
        private SendingItem CreateSendingItemSnapshot(
            IReadOnlyCollection<EmailAddress> recipientAddresses,
            SendingItemExcelData? excelRow
        )
        {
            var attachments = ResolveAttachments(excelRow);
            return new SendingItem
            {
                SendingGroupId = group.Id,
                UserId = group.UserId,
                Recipients = recipientAddresses.Select(CloneEmailAddress).ToList(),
                CC = ResolveEmailAddresses(group.CcBoxes, excelRow?.CC),
                BCC = ResolveEmailAddresses(group.BccBoxes, excelRow?.BCC),
                Attachments = attachments,
                AttachmentUsageIds = attachments?.Select(file => file.Id).ToList(),
                Status = SendingItemStatus.Created
            };
        }

        /// <summary>
        /// 解析抄送或密送地址；Excel 行非空时完全覆盖全局地址。
        /// </summary>
        private static List<EmailAddress>? ResolveEmailAddresses(
            IReadOnlyCollection<EmailAddress>? groupAddresses,
            IReadOnlyCollection<string>? excelAddresses
        )
        {
            if (excelAddresses is not { Count: > 0 })
                return groupAddresses?.Select(CloneEmailAddress).ToList();

            List<EmailAddress> resolvedAddresses = [];
            foreach (var email in excelAddresses)
            {
                if (resolvedAddresses.Any(x => x.Email == email))
                    continue;

                resolvedAddresses.Add(new EmailAddress { Email = email, Name = email });
            }
            return resolvedAddresses;
        }

        /// <summary>
        /// 解析附件；Excel 行非空时完全覆盖全局附件。
        /// </summary>
        private List<FileUsage>? ResolveAttachments(SendingItemExcelData? excelRow)
        {
            if (excelRow?.AttachmentNames is not { Count: > 0 })
                return group.Attachments is null ? null : [.. group.Attachments];

            return excelRow
                .AttachmentNames.Select(FileStoreService.NormalizeDisplayName)
                .Distinct(StringComparer.Ordinal)
                .Select(x => excelAttachments[x])
                .ToList();
        }

        private static EmailAddress CloneEmailAddress(EmailAddress sourceAddress) =>
            new()
            {
                Id = sourceAddress.Id,
                Email = sourceAddress.Email,
                Name = sourceAddress.Name
            };

        /// <summary>
        /// 收件人及其可能覆盖默认发送内容的 Excel 行。
        /// </summary>
        private sealed class SendingRecipient(
            EmailAddress recipientContact,
            SendingItemExcelData? excelData = null
        )
        {
            public EmailAddress RecipientContact { get; } = recipientContact;

            public SendingItemExcelData? ExcelData { get; set; } = excelData;
        }
    }
}
