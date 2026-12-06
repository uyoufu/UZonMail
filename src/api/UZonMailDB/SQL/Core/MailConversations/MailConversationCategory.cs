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

    public void Configure(EntityTypeBuilder<MailConversationCategory> builder)
    {
        builder.Property(x => x.Name).HasMaxLength(100).IsRequired();
        builder.Property(x => x.NormalizedName).HasMaxLength(300).IsRequired();
        builder.HasIndex(x => new { x.UserId, x.NormalizedName }).IsUnique();
    }
}

public enum MailConversationPriority
{
    Low,
    Normal,
    High
}
