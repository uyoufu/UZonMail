using Innofactor.EfCoreJsonValueConverter;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Newtonsoft.Json.Linq;
using UzonMail.DB.SQL.Base;
using UzonMail.DB.SQL.Core.Files;

namespace UzonMail.DB.SQL.Core.EmailSending
{
    /// <summary>
    /// 邮件项
    /// 实体配置参考：https://learn.microsoft.com/zh-cn/ef/core/modeling/#grouping-configuration
    /// </summary>
    //[EntityTypeConfiguration(typeof(SendingItem))] 不再需要，因为在 EntityTypeConfig 中已经配置了自动加载
    public class SendingItem : OrgId, IEntityTypeConfiguration<SendingItem>
    {
        #region EF 定义
        /// <summary>
        /// 所属发送任务
        /// </summary>
        public long SendingGroupId { get; set; }
        public SendingGroup SendingGroup { get; set; } = null!;

        /// <summary>
        /// 所属用户
        /// </summary>
        public long UserId { get; set; }

        /// <summary>
        /// 发件人
        /// 由于是多线程发件，这个值只有发送后才能确定
        /// 若一开始由数据指定，则其值 > 0
        /// </summary>
        public long SenderAccountId { get; set; }

        /// <summary>
        /// 实际发件人
        /// 由于是多线程发件，这个值只有发送后才能确定
        /// </summary>
        public string? SenderEmail { get; set; }

        /// <summary>
        /// 收件人
        /// 可能有多个收件人
        /// </summary>
        [JsonField]
        public List<EmailAddress> Recipients { get; set; } = [];

        /// <summary>
        /// 抄送人
        /// </summary>
        [JsonField]
        public List<EmailAddress>? CC { get; set; }

        /// <summary>
        /// 密送人
        /// </summary>
        [JsonField]
        public List<EmailAddress>? BCC { get; set; }

        /// <summary>
        /// 收件人、抄送人、密送人的邮箱地址，使用逗号分隔
        /// 方便查询
        /// </summary>
        public string? RecipientEmails { get; set; }

        /// <summary>
        /// 邮件模板 Id
        /// 可以为 0，表示不使用模板
        /// 模板是发送时，动态指定的
        /// 若一开始由数据指定，则其值 > 0
        /// </summary>
        public long EmailTemplateId { get; set; }

        /// <summary>
        /// 发送主题
        /// 由于可能是随机主题，因此要记录
        /// </summary>
        public string? Subject { get; set; }

        /// <summary>
        /// 实际发送内容
        /// 将模板与数据进行合并后的内容
        /// 若初始时不为空，则说明是被重写了
        /// </summary>
        public string? Content { get; set; }

        /// <summary>
        /// 附件的 FileUsageId
        /// </summary>
        public List<FileUsage>? Attachments { get; set; } = [];

        /// <summary>
        /// 批量发送
        /// </summary>
        public bool IsSendingBatch { get; set; }

        /// <summary>
        /// 发送代理
        /// </summary>
        public long ProxyId { get; set; }

        [JsonField]
        public JObject? Data { get; set; }

        /// <summary>
        /// 是否启用邮件跟踪器
        /// </summary>
        public bool EnableEmailTracker { get; set; }
        #endregion

        #region 发送结果
        /// <summary>
        /// 发送日期
        /// </summary>
        public DateTime SendDate { get; set; }

        /// <summary>
        /// 状态
        /// </summary>
        public SendingItemStatus Status { get; set; }

        /// <summary>
        /// 发送结果
        /// </summary>
        public string? SendResult { get; set; }

        /// <summary>
        /// 重试次数
        /// </summary>
        public int TriedCount { get; set; }

        /// <summary>仅供当前 MIME 与正文装饰使用，每次提交单独生成。</summary>
        [System.ComponentModel.DataAnnotations.Schema.NotMapped]
        public string? UnsubscribeToken { get; set; }

        public Guid? AttemptId { get; set; }
        public DateTime? SubmittedAtUtc { get; set; }
        public DateTime? RetryAtUtc { get; set; }
        public int? ProtocolStatusCode { get; set; }
        public string? FailureCategory { get; set; }
        public long? ActualSenderAccountId { get; set; }

        [JsonField]
        public List<long>? AttachmentUsageIds { get; set; }

        /// <summary>
        /// 是否因目标邮箱硬退信而失败。
        /// </summary>
        public bool IsHardBounce { get; set; }

        /// <summary>
        /// 实际投递邮件的 RFC Message-ID。
        /// 后续收件服务通过入站邮件的 In-Reply-To 和 References 进行精确归因。
        /// </summary>
        public string? InternetMessageId { get; set; }

        /// <summary>
        /// 规范化后的 RFC Message-ID，用于和入站线程头、DSN 进行稳定匹配。
        /// </summary>
        public string? InternetMessageIdKey { get; set; }

        /// <summary>
        /// 回复邮件直接引用的父 Message-ID；新根线程时为空。
        /// </summary>
        public string? InReplyToInternetMessageId { get; set; }

        /// <summary>
        /// 回复邮件携带的 RFC References 消息链。
        /// </summary>
        [JsonField]
        public List<string> ReferenceInternetMessageIds { get; set; } = [];

        /// <summary>
        /// Smpt 服务器返回的 Id
        /// 通过这个 id 去获取阅读状态
        /// </summary>
        public string? ReceiptId { get; set; }

        /// <summary>
        /// 已读时间
        /// </summary>
        public DateTime ReadDate { get; set; }
        #endregion

        /// <summary>
        /// 配置
        /// </summary>
        /// <param name="builder"></param>
        public void Configure(EntityTypeBuilder<SendingItem> builder)
        {
            builder.HasMany(x => x.Attachments).WithMany();
            builder
                .HasIndex(x => new
                {
                    x.SendingGroupId,
                    x.Status,
                    x.SenderAccountId,
                    x.Id
                })
                .HasDatabaseName("IX_SendingItems_Group_Status_SenderAccount_Id");
            builder.Property(x => x.InternetMessageId).HasMaxLength(1000);
            builder.Property(x => x.InternetMessageIdKey).HasMaxLength(1000);
            builder.Property(x => x.InReplyToInternetMessageId).HasMaxLength(1000);
            builder.HasIndex(x => x.InternetMessageIdKey).IsUnique();
        }
    }
}
