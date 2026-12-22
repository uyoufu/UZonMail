using System.Threading;
using System.Threading.Tasks;
using UzonMail.Utils.Web.Service;

namespace UzonMail.Utils.Plugin;

/// <summary>由框架发现的作用域服务，在宿主开始服务前按插件顺序执行。</summary>
public interface IStartupDatabaseMigration : IScopedService<IStartupDatabaseMigration>
{
    /// <summary>应用插件数据库迁移。迁移失败时由宿主中止启动。</summary>
    Task MigrateAsync(CancellationToken cancellationToken);
}
