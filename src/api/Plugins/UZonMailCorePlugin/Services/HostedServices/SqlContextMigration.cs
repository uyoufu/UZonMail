using Microsoft.EntityFrameworkCore;
using UzonMail.DB.SQL;
using UzonMail.Utils.Plugin;

namespace UzonMail.CorePlugin.Services.HostedServices
{
    /// <summary>应用 Core 插件的数据库迁移。</summary>
    public sealed class SqlContextMigration(SqlContext db) : IStartupDatabaseMigration
    {
        /// <inheritdoc />
        public Task MigrateAsync(CancellationToken cancellationToken) =>
            db.Database.MigrateAsync(cancellationToken);
    }
}
