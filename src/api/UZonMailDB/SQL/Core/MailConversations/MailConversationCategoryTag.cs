using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace UzonMail.DB.SQL.Core.MailConversations;

/// <summary>Associates a conversation category with a tag from the owner's mail tag library.</summary>
public sealed class MailConversationCategoryTag
    : IEntityTypeConfiguration<MailConversationCategoryTag>
{
    public long CategoryId { get; set; }
    public long MailTagId { get; set; }
    public MailTag MailTag { get; set; } = null!;

    public void Configure(EntityTypeBuilder<MailConversationCategoryTag> builder)
    {
        builder.HasKey(x => new { x.CategoryId, x.MailTagId });
        builder
            .HasOne<MailConversationCategory>()
            .WithMany(x => x.Tags)
            .HasForeignKey(x => x.CategoryId)
            .OnDelete(DeleteBehavior.NoAction);
        builder
            .HasOne(x => x.MailTag)
            .WithMany()
            .HasForeignKey(x => x.MailTagId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}
