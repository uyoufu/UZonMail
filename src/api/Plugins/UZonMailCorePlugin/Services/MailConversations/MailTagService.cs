using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Controllers.MailConversations.DTOs;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.MailConversations;
using UzonMail.Utils.Web.Exceptions;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.MailConversations;

/// <summary>
/// 管理用户级邮件标签及其与联系人、会话分类的关联。
/// </summary>
public sealed class MailTagService(SqlContext db) : IScopedService
{
    public async Task<List<MailTagDto>> GetAsync(
        long userId,
        CancellationToken cancellationToken = default
    ) =>
        await db
            .MailTags.AsNoTracking()
            .Where(x => x.UserId == userId)
            .OrderBy(x => x.Name)
            .Select(x => new MailTagDto(x.Id, x.Name, x.Color, x.Icon, x.DisplayMode))
            .ToListAsync(cancellationToken);

    public async Task<MailTagDto> CreateAsync(
        long userId,
        long organizationId,
        UpsertMailTagRequest request,
        CancellationToken cancellationToken = default
    )
    {
        var name = ValidateName(request.Name);
        var normalizedName = name.ToLowerInvariant();
        if (
            await db.MailTags.AnyAsync(
                x => x.UserId == userId && x.NormalizedName == normalizedName,
                cancellationToken
            )
        )
            throw new KnownException("标签名称已存在");
        var tag = new MailTag
        {
            UserId = userId,
            OrganizationId = organizationId,
            Name = name,
            Color = ValidateColor(request.Color),
        };
        ApplyDefinition(tag, request);
        db.MailTags.Add(tag);
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(tag);
    }

    public async Task<MailTagDto> UpdateAsync(
        long userId,
        long tagId,
        UpsertMailTagRequest request,
        CancellationToken cancellationToken = default
    )
    {
        var tag = await GetOwnedTagAsync(userId, tagId, cancellationToken);
        var name = ValidateName(request.Name);
        var normalizedName = name.ToLowerInvariant();
        if (
            await db.MailTags.AnyAsync(
                x => x.UserId == userId && x.Id != tagId && x.NormalizedName == normalizedName,
                cancellationToken
            )
        )
            throw new KnownException("标签名称已存在");
        ApplyDefinition(tag, request);
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(tag);
    }

    public async Task DeleteAsync(
        long userId,
        long tagId,
        CancellationToken cancellationToken = default
    )
    {
        var tag = await GetOwnedTagAsync(userId, tagId, cancellationToken);
        var relations = await db
            .MailContactTags.Where(x => x.MailTagId == tagId)
            .ToListAsync(cancellationToken);
        db.MailContactTags.RemoveRange(relations);
        var categoryRelations = await db
            .MailConversationCategoryTags.Where(x => x.MailTagId == tagId)
            .ToListAsync(cancellationToken);
        db.MailConversationCategoryTags.RemoveRange(categoryRelations);
        db.MailTags.Remove(tag);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetContactTagsAsync(
        long userId,
        long contactId,
        IReadOnlyCollection<long> tagIds,
        CancellationToken cancellationToken = default
    )
    {
        if (
            !await db.MailContacts.AnyAsync(
                x => x.Id == contactId && x.UserId == userId,
                cancellationToken
            )
        )
            throw new KnownException("邮件联系人不存在");
        var distinctTagIds = tagIds.Where(x => x > 0).Distinct().ToList();
        var ownedTagCount = await db.MailTags.CountAsync(
            x => x.UserId == userId && distinctTagIds.Contains(x.Id),
            cancellationToken
        );
        if (ownedTagCount != distinctTagIds.Count)
            throw new KnownException("包含无效的联系人标签");
        var existing = await db
            .MailContactTags.Where(x => x.MailContactId == contactId)
            .ToListAsync(cancellationToken);
        db.MailContactTags.RemoveRange(existing.Where(x => !distinctTagIds.Contains(x.MailTagId)));
        var existingIds = existing.Select(x => x.MailTagId).ToHashSet();
        db.MailContactTags.AddRange(
            distinctTagIds
                .Where(x => !existingIds.Contains(x))
                .Select(x => new MailContactTag { MailContactId = contactId, MailTagId = x })
        );
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task<List<MailTagDto>> SaveSelectionAsync(
        long userId,
        long organizationId,
        long contactId,
        SaveContactTagSelection request,
        CancellationToken ct
    ) =>
        db.RunTransaction(async _ =>
        {
            var contact =
                await db
                    .MailContacts.Include(x => x.Tags)
                    .SingleOrDefaultAsync(x => x.UserId == userId && x.Id == contactId, ct)
                ?? throw new KnownException("邮件联系人不存在");
            var tags = await ResolveSelectionAsync(userId, organizationId, request, ct);
            var ids = tags.Where(x => x.Id != 0).Select(x => x.Id).ToHashSet();
            db.MailContactTags.RemoveRange(contact.Tags.Where(x => !ids.Contains(x.MailTagId)));
            var relatedIds = contact.Tags.Select(x => x.MailTagId).ToHashSet();
            db.MailContactTags.AddRange(
                tags.Where(x => x.Id == 0 || !relatedIds.Contains(x.Id))
                    .Select(x => new MailContactTag { MailContactId = contactId, MailTag = x })
            );
            await db.SaveChangesAsync(ct);
            return tags.Select(ToDto).ToList();
        });

    /// <summary>Replaces the owner's category tag selection and saves any shared tag definitions.</summary>
    public Task<List<MailTagDto>> SaveCategorySelectionAsync(
        long userId,
        long organizationId,
        long categoryId,
        SaveContactTagSelection request,
        CancellationToken ct
    ) =>
        db.RunTransaction(async _ =>
        {
            var category =
                await db
                    .MailConversationCategories.Include(x => x.Tags)
                    .SingleOrDefaultAsync(x => x.Id == categoryId && x.UserId == userId, ct)
                ?? throw new KnownException("会话分类不存在");
            var tags = await ResolveSelectionAsync(userId, organizationId, request, ct);
            var ids = tags.Where(x => x.Id != 0).Select(x => x.Id).ToHashSet();
            db.MailConversationCategoryTags.RemoveRange(
                category.Tags.Where(x => !ids.Contains(x.MailTagId))
            );
            var relatedIds = category.Tags.Select(x => x.MailTagId).ToHashSet();
            db.MailConversationCategoryTags.AddRange(
                tags.Where(x => x.Id == 0 || !relatedIds.Contains(x.Id))
                    .Select(x => new MailConversationCategoryTag
                    {
                        CategoryId = categoryId,
                        MailTag = x
                    })
            );
            await db.SaveChangesAsync(ct);
            return tags.Select(ToDto).ToList();
        });

    private async Task<List<MailTag>> ResolveSelectionAsync(
        long userId,
        long organizationId,
        SaveContactTagSelection request,
        CancellationToken ct
    )
    {
        var ids = request.Tags.Select(x => x.Id).OfType<long>().ToHashSet();
        var owned = await db
            .MailTags.Where(x => x.UserId == userId && ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        if (owned.Count != ids.Count)
            throw new KnownException("包含无效的邮件标签");
        var tags = new List<MailTag>();
        foreach (var item in request.Tags)
        {
            var tag = item.Id is long id
                ? owned[id]
                : new MailTag { UserId = userId, OrganizationId = organizationId };
            if (item.Definition is not null)
                ApplyDefinition(tag, item.Definition);
            else if (tag.Id == 0)
                throw new KnownException("新标签缺少定义");
            tags.Add(tag);
        }
        return tags.Distinct().ToList();
    }

    private static MailTagDto ToDto(MailTag tag) =>
        new(tag.Id, tag.Name, tag.Color, tag.Icon, tag.DisplayMode);

    private static void ApplyDefinition(MailTag tag, UpsertMailTagRequest request)
    {
        tag.Name = ValidateName(request.Name);
        tag.Color = ValidateColor(request.Color);
        var icon = request.Icon?.Trim();
        if (
            !Enum.IsDefined(request.DisplayMode)
            || icon is { Length: > 100 }
            || (
                !string.IsNullOrEmpty(icon)
                && icon.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')
            )
        )
            throw new KnownException("标签图标或显示模式无效");
        tag.Icon = string.IsNullOrEmpty(icon) ? null : icon;
        tag.DisplayMode = tag.Icon is null ? MailTagDisplayMode.Name : request.DisplayMode;
    }

    private async Task<MailTag> GetOwnedTagAsync(
        long userId,
        long tagId,
        CancellationToken cancellationToken
    ) =>
        await db.MailTags.FirstOrDefaultAsync(
            x => x.Id == tagId && x.UserId == userId,
            cancellationToken
        ) ?? throw new KnownException("邮件标签不存在");

    private static string ValidateName(string name)
    {
        var trimmedName = name.Trim();
        if (string.IsNullOrEmpty(trimmedName) || trimmedName.Length > 100)
            throw new KnownException("标签名称长度应为 1-100 个字符");
        return trimmedName;
    }

    private static string ValidateColor(string color)
    {
        var trimmedColor = color.Trim();
        if (trimmedColor.Length is < 4 or > 20 || !trimmedColor.StartsWith('#'))
            throw new KnownException("标签颜色格式无效");
        return trimmedColor;
    }
}
