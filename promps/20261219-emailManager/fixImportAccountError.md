# 修复批量导入邮箱账号时报错和增加批量导入收件联系人功能

## 修复批量导入邮箱账号时报错

D:\Develop\Personal\UzonMail\src\web\src\pages\emailManager\emailAccounts\EmailAccountsIndex.vue 采用模板批量导入邮箱账号时，后端会报错, 进行修复:

``` bash
 2026-12-22 15:31:08,596 ERROR UzonMail.CorePlugin.Services.EmailReceiving.ImapIdleCoordinator.MoveNext [31] - message: 刷新 IMAP IDLE 账号列表失败 
 Microsoft.Data.Sqlite.SqliteException (0x80004005): SQLite Error 1: 'no such table: ReceivingAccounts'.
   at Microsoft.Data.Sqlite.SqliteException.ThrowExceptionForRC(Int32 rc, sqlite3 db)
   at Microsoft.Data.Sqlite.SqliteCommand.PrepareAndEnumerateStatements()+MoveNext()
   at Microsoft.Data.Sqlite.SqliteCommand.GetStatements()+MoveNext()
   at Microsoft.Data.Sqlite.SqliteDataReader.NextResult()
   at Microsoft.Data.Sqlite.SqliteCommand.ExecuteReader(CommandBehavior behavior)
   at Microsoft.Data.Sqlite.SqliteCommand.ExecuteReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
   at Microsoft.Data.Sqlite.SqliteCommand.ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
   at Microsoft.EntityFrameworkCore.Storage.RelationalCommand.ExecuteReaderAsync(RelationalCommandParameterObject parameterObject, CancellationToken cancellationToken)
   at Microsoft.EntityFrameworkCore.Storage.RelationalCommand.ExecuteReaderAsync(RelationalCommandParameterObject parameterObject, CancellationToken cancellationToken)
   at Microsoft.EntityFrameworkCore.Query.Internal.SingleQueryingEnumerable`1.AsyncEnumerator.InitializeReaderAsync(AsyncEnumerator enumerator, CancellationToken cancellationToken)
   at Microsoft.EntityFrameworkCore.Query.Internal.SingleQueryingEnumerable`1.AsyncEnumerator.MoveNextAsync()
   at Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync[TSource](IQueryable`1 source, CancellationToken cancellationToken)
   at Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync[TSource](IQueryable`1 source, CancellationToken cancellationToken)
   at UzonMail.CorePlugin.Services.EmailReceiving.ImapIdleCoordinator.ReconcileSessionsAsync(CancellationToken stoppingToken) in D:\Develop\Personal\UzonMail\src\api\Plugins\UzonMailCorePlugin\Services\EmailReceiving\ImapIdleCoordinator.cs:line 54
   at UzonMail.CorePlugin.Services.EmailReceiving.ImapIdleCoordinator.ReconcileSessionsAsync(CancellationToken stoppingToken) in D:\Develop\Personal\UzonMail\src\api\Plugins\UzonMailCorePlugin\Services\EmailReceiving\ImapIdleCoordinator.cs:line 72
   at UzonMail.CorePlugin.Services.EmailReceiving.ImapIdleCoordinator.ExecuteAsync(CancellationToken stoppingToken) in D:\Develop\Personal\UzonMail\src\api\Plugins\UzonMailCorePlugin\Services\EmailReceiving\ImapIdleCoordinator.cs:line 31
```

## 收件邮箱增加通过 Excel 导入功能

优化 D:\Develop\Personal\UzonMail\src\web\src\pages\emailManager\recipientContacts\RecipientContactsIndex.vue

1. 收件邮箱通过文本批量导入时，placeholder 中要提示格式样式，要能够自动识别出邮箱、名称、和最短冷却时间
2. 增加从 excel 表批量导入收件联系人功能，像邮箱账号一样，能够让用户导出模板，然后再导入模板数据