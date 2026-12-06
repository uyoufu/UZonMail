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
        if (unreadOnly)
            owned = owned.Where(x => x.IsManuallyUnread || x.UnreadCount > 0);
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
            orderby match.Latest descending, category.Id descending
            select new ConversationCategoryDto(category.Id, category.Name, match.HasUnread)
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

    public Task<List<ConversationCategoryDto>> GetChoicesAsync(long userId, CancellationToken ct) =>
        Categories(userId)
            .OrderBy(x => x.Name)
            .Select(x => new ConversationCategoryDto(x.Id, x.Name, false))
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
