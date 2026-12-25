using Microsoft.EntityFrameworkCore;
using UzonMail.CorePlugin.Services.SendCore.Proxies;
using UzonMail.CorePlugin.Utils.Database;
using UzonMail.DB.Extensions;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.Settings;
using UzonMail.Utils.Results;
using UzonMail.Utils.Web.Exceptions;
using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.Settings
{
    /// <summary>
    /// 代理服务
    /// </summary>
    public class ProxyService(
        SqlContext db,
        TokenService tokenService,
        IProxiesManager proxies,
        IEnumerable<IProxyFactory> factories
    ) : IScopedService
    {
        /// <summary>
        /// 验证代理名称是否存在
        /// </summary>
        /// <param name="name"></param>
        /// <returns></returns>
        /// <exception cref="KnownException"></exception>
        public async Task<StringResult> ValidateProxyName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return StringResult.Fail("代理名称不能为空");

            var organizationId = tokenService.GetOrganizationId();
            bool isExist = await db.Proxies.AnyAsync(x =>
                x.OrganizationId == organizationId && x.Name == name
            );
            return new StringResult(isExist, "代理名称已存在");
        }

        /// <summary>
        /// 创建组织代理
        /// </summary>
        /// <param name="proxy"></param>
        /// <returns></returns>
        public async Task<Proxy> CreateProxy(Proxy proxy)
        {
            var tokenInfo = tokenService.GetTokenPayloads();
            proxy.IsActive = true;
            proxy.OrganizationId = proxy.IsShared ? tokenInfo.OrganizationId : 0;
            proxy.UserId = tokenInfo.UserId;

            Validate(proxy);
            db.Proxies.Add(proxy);
            await db.SaveChangesAsync();
            proxies.Invalidate();
            return proxy;
        }

        /// <summary>
        /// 更新代理
        /// </summary>
        /// <param name="userProxy"></param>
        /// <returns></returns>
        public async Task<bool> UpdateProxy(Proxy userProxy)
        {
            // 只能更新自己的代理
            var userId = tokenService.GetUserSqlId();
            if (string.IsNullOrWhiteSpace(userProxy.Url))
                userProxy.Url =
                    await db
                        .Proxies.AsNoTracking()
                        .Where(x => x.UserId == userId && x.Id == userProxy.Id)
                        .Select(x => x.Url)
                        .SingleOrDefaultAsync() ?? "";
            Validate(userProxy);
            var changed = await db.Proxies.UpdateAsync(
                x => x.UserId == userId && x.Id == userProxy.Id,
                x =>
                    x.SetProperty(y => y.Name, userProxy.Name)
                        .SetProperty(y => y.Description, userProxy.Description)
                        .SetProperty(y => y.Url, userProxy.Url)
                        .SetProperty(y => y.IsActive, userProxy.IsActive)
                        .SetProperty(y => y.MatchRegex, userProxy.MatchRegex)
                        .SetProperty(y => y.Priority, userProxy.Priority)
            );
            if (changed != 1)
                return false;
            proxies.Invalidate();
            return true;
        }

        private void Validate(Proxy proxy)
        {
            if (
                !Uri.TryCreate(proxy.Url, UriKind.Absolute, out var uri)
                || factories.Count(x => x.CanHandle(uri)) != 1
            )
                throw new KnownException("代理地址无效或类型不受支持");
            if (string.IsNullOrEmpty(proxy.MatchRegex))
                return;
            try
            {
                _ = new System.Text.RegularExpressions.Regex(
                    proxy.MatchRegex,
                    System.Text.RegularExpressions.RegexOptions.None,
                    TimeSpan.FromMilliseconds(100)
                );
            }
            catch (ArgumentException)
            {
                throw new KnownException("代理匹配规则无效");
            }
        }
    }
}
