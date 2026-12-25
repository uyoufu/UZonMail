using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Services.SendCore.Domain;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.EmailSending;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.SendCore;

/// <summary>
/// 将数据库附件引用解析为发送时可读取的本地文件。
/// </summary>
public sealed class SendAttachmentResolver(SqlContext db) : IScopedService
{
    /// <summary>
    /// 解析发送项引用的有效本地附件。
    /// </summary>
    public async Task<IReadOnlyList<PreparedSendAttachment>> ResolveAsync(SendingItem sendingItem)
    {
        var fileUsageIds = (
            sendingItem.AttachmentUsageIds
            ?? sendingItem.Attachments?.Select(x => x.Id).ToList()
            ?? []
        )
            .Distinct()
            .ToList();
        if (fileUsageIds.Count == 0)
            return [];

        var attachments = await db
            .FileUsages.AsNoTracking()
            .Where(x =>
                fileUsageIds.Contains(x.Id) && (x.OwnerUserId == sendingItem.UserId || x.IsPublic)
            )
            .Include(x => x.FileObject)
            .ThenInclude(x => x.FileBucket)
            .Select(x => new
            {
                Root = x.FileObject.FileBucket.RootDir,
                Path = x.FileObject.Path,
                FileName = x.DisplayName ?? x.FileName,
            })
            .ToListAsync();

        if (attachments.Count != fileUsageIds.Count)
            throw new InvalidDataException("附件记录缺失或无访问权限");
        var result = new List<PreparedSendAttachment>();
        foreach (var attachment in attachments)
        {
            var root = Path.GetFullPath(attachment.Root);
            var file = new FileInfo(Path.GetFullPath(attachment.Path, root));
            var relative = Path.GetRelativePath(root, file.FullName);
            if (
                Path.IsPathRooted(relative)
                || relative == ".."
                || relative.StartsWith(".." + Path.DirectorySeparatorChar)
            )
                throw new InvalidDataException("附件路径超出存储目录");
            using var stream = file.OpenRead();
            result.Add(new PreparedSendAttachment(attachment.FileName, file));
        }
        return result;
    }
}
