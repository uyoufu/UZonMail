using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Controllers.MailConversations.DTOs;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.MailConversations;
using UzonMail.Utils.Web.Exceptions;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.MailConversations;

public sealed class MailConversationPreferencesService(SqlContext db) : IScopedService
{
    public async Task UpdateAsync(
        long userId,
        long id,
        ConversationPreferencesRequest request,
        CancellationToken ct
    )
    {
        if (request.Priority is { } priority && !Enum.IsDefined(priority))
            throw new KnownException("会话优先级无效");
        var conversation = await GetOwnedAsync(userId, id, ct);
        if (request.CustomTitle is not null)
            conversation.CustomTitle = NullIfBlank(request.CustomTitle);
        if (request.Remark is not null)
            conversation.Remark = NullIfBlank(request.Remark);
        conversation.Priority = request.Priority ?? conversation.Priority;
        conversation.IsPinned = request.IsPinned ?? conversation.IsPinned;
        conversation.IsMuted = request.IsMuted ?? conversation.IsMuted;
        conversation.IsManuallyUnread = request.IsManuallyUnread ?? conversation.IsManuallyUnread;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Updates the owner's category preferences independently of its members.</summary>
    public async Task UpdateCategoryAsync(
        long userId,
        long id,
        ConversationCategoryPreferencesRequest request,
        CancellationToken ct
    )
    {
        if (request.Priority is { } priority && !Enum.IsDefined(priority))
            throw new KnownException("会话优先级无效");
        var category =
            await Categories(userId).SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KnownException("会话分类不存在");
        if (request.Name is not null)
        {
            var name = request.Name.Trim();
            if (name.Length is 0 or > 100)
                throw new KnownException("分类名称长度应为 1-100 个字符");
            var normalized = name.ToUpperInvariant();
            if (
                await Categories(userId)
                    .AsNoTracking()
                    .AnyAsync(x => x.Id != id && x.NormalizedName == normalized, ct)
            )
                throw new KnownException("分类名称已存在");
            category.Name = name;
            category.NormalizedName = normalized;
        }
        if (request.Remark is not null)
            category.Remark = NullIfBlank(request.Remark);
        category.Priority = request.Priority ?? category.Priority;
        category.IsPinned = request.IsPinned ?? category.IsPinned;
        category.IsMuted = request.IsMuted ?? category.IsMuted;
        category.IsManuallyUnread = request.IsManuallyUnread ?? category.IsManuallyUnread;
        await db.SaveChangesAsync(ct);
    }

    public Task<List<ConversationCategoryDto>> GetCategoriesAsync(
        long userId,
        long? accountId,
        bool unreadOnly,
        string? filter,
        CancellationToken ct
    )
    {
        var owned = db.MailConversations.Where(x => x.UserId == userId && x.CategoryId != null);
        if (accountId is not null)
            owned = owned.Where(x => x.EmailAccountId == accountId);
        owned = MailConversationListService
            .FilterConversations(owned, filter)
            .Where(x => x.Messages.Any(message => !message.IsHidden));
        var matching = owned
            .GroupBy(x => x.CategoryId)
            .Select(group => new
            {
                Id = group.Key,
                HasUnread = group.Any(x => x.IsManuallyUnread || x.UnreadCount > 0),
                Latest = group.Max(x => x.LastMessageAtUtc)
            });
        return (
            from category in Categories(userId)
            join match in matching on (long?)category.Id equals match.Id
            where !unreadOnly || category.IsManuallyUnread || match.HasUnread
            orderby category.IsPinned descending, category.Priority descending, match.Latest descending, category.Id descending
            select new ConversationCategoryDto(
                category.Id,
                category.Name,
                category.IsManuallyUnread || match.HasUnread,
                category.Remark,
                category.Priority,
                category.IsPinned,
                category.IsMuted,
                category.IsManuallyUnread,
                category
                    .Tags.OrderBy(x => x.MailTag.Name)
                    .Select(x => new MailTagDto(
                        x.MailTagId,
                        x.MailTag.Name,
                        x.MailTag.Color,
                        x.MailTag.Icon,
                        x.MailTag.DisplayMode
                    ))
                    .ToList()
            )
        )
            .AsNoTracking()
            .ToListAsync(ct);
    }

    public async Task MoveAsync(
        long userId,
        long id,
        ConversationCategoryRequest request,
        CancellationToken ct
    )
    {
        var conversation = await GetOwnedAsync(userId, id, ct);
        var name = request.Name?.Trim();
        if (request.CategoryId is { } categoryId)
        {
            if (
                request.Name is not null
                || !await Categories(userId).AsNoTracking().AnyAsync(x => x.Id == categoryId, ct)
            )
                throw new KnownException("会话分类无效");
            conversation.CategoryId = categoryId;
        }
        else if (name is not null)
        {
            if (name.Length == 0)
                throw new KnownException("请输入分类名称");
            var normalized = name.ToUpperInvariant();
            var category = await Categories(userId)
                .SingleOrDefaultAsync(x => x.NormalizedName == normalized, ct);
            if (category is null)
            {
                category = new MailConversationCategory
                {
                    UserId = userId,
                    OrganizationId = conversation.OrganizationId,
                    Name = name,
                    NormalizedName = normalized
                };
                db.MailConversationCategories.Add(category);
            }
            conversation.Category = category;
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException) when (db.Entry(category).State == EntityState.Added)
            {
                db.Entry(category).State = EntityState.Detached;
                var concurrent = await Categories(userId)
                    .SingleOrDefaultAsync(x => x.NormalizedName == normalized, ct);
                if (concurrent is null)
                    throw;
                conversation.Category = concurrent;
                await db.SaveChangesAsync(ct);
            }
            return;
        }
        else
            conversation.CategoryId = null;
        await db.SaveChangesAsync(ct);
    }

    public Task<List<ConversationCategoryChoiceDto>> GetChoicesAsync(
        long userId,
        CancellationToken ct
    ) =>
        Categories(userId)
            .OrderBy(x => x.Name)
            .Select(x => new ConversationCategoryChoiceDto(x.Id, x.Name, false))
            .AsNoTracking()
            .ToListAsync(ct);

    private IQueryable<MailConversationCategory> Categories(long userId) =>
        db.MailConversationCategories.Where(x => x.UserId == userId);

    private async Task<MailConversation> GetOwnedAsync(
        long userId,
        long id,
        CancellationToken ct
    ) =>
        await db.MailConversations.SingleOrDefaultAsync(x => x.UserId == userId && x.Id == id, ct)
        ?? throw new KnownException("邮件会话不存在");

    private static string? NullIfBlank(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
