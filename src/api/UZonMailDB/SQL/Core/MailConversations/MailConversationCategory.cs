using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UzonMail.DB.SQL.Base;

namespace UzonMail.DB.SQL.Core.MailConversations;

/// <summary>用户用于折叠收件会话的分类。</summary>
public sealed class MailConversationCategory
    : UserAndOrgId,
        IEntityTypeConfiguration<MailConversationCategory>
{
    public string Name { get; set; } = string.Empty;
    public string NormalizedName { get; set; } = string.Empty;
    public string? Remark { get; set; }
    public MailConversationPriority Priority { get; set; } = MailConversationPriority.Normal;
    public bool IsPinned { get; set; }
    public bool IsMuted { get; set; }
    public bool IsManuallyUnread { get; set; }
    public List<MailConversationCategoryTag> Tags { get; set; } = [];

    public void Configure(EntityTypeBuilder<MailConversationCategory> builder)
    {
        builder.Property(x => x.Name).HasMaxLength(100).IsRequired();
        builder.Property(x => x.NormalizedName).HasMaxLength(300).IsRequired();
        builder.Property(x => x.Remark).HasMaxLength(2000);
        builder
            .Property(x => x.Priority)
            .HasDefaultValue(MailConversationPriority.Normal)
            .HasSentinel((MailConversationPriority)(-1));
        builder.HasIndex(x => new { x.UserId, x.NormalizedName }).IsUnique();
    }
}

public enum MailConversationPriority
{
    Low,
    Normal,
    High
}
