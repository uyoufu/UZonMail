using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Uamazing.Utils.Web.ResponseModel;
using UzonMail.CorePlugin.Services.SendCore.Proxies;
using UzonMail.CorePlugin.Services.Settings;
using UzonMail.DB.Extensions;
using UzonMail.DB.SQL;
using UzonMail.DB.SQL.Core.Emails;
using UzonMail.DB.SQL.Core.Settings;
using UzonMail.Utils.Resources.Langs;
using UzonMail.Utils.Web.PagingQuery;
using UzonMail.Utils.Web.ResponseModel;

namespace UzonMail.CorePlugin.Controllers.Settings
{
    /// <summary>
    /// 代理控制器
    /// </summary>
    public class ProxyController(
        SqlContext db,
        ProxyService proxyService,
        IProxiesManager proxies,
        TokenService tokenService
    ) : ControllerBaseV1
    {
        /// <summary>
        /// 验证代理名称是否存在
        /// </summary>
        /// <param name="name"></param>
        /// <returns></returns>
        /// <exception cref="KnownException"></exception>
        [HttpGet("valid-name")]
        public async Task<ResponseResult<bool>> ValidateProxyName(string name)
        {
            var isExist = await proxyService.ValidateProxyName(name);
            if (isExist)
            {
                return ResponseResult<bool>.Fail(
                    new LocalizedApiError(ApiErrorKey.OperationNotAllowed)
                );
            }
            return true.ToSuccessResponse();
        }

        /// <summary>
        /// 创建代理
        /// </summary>
        /// <param name="userProxy"></param>
        /// <returns></returns>
        [HttpPost()]
        public async Task<ResponseResult<Proxy>> CreateProxy(Proxy userProxy)
        {
            var isExist = await proxyService.ValidateProxyName(userProxy.Name);
            if (isExist)
            {
                return ResponseResult<Proxy>.Fail(
                    new LocalizedApiError(ApiErrorKey.OperationNotAllowed)
                );
            }

            // 验证代理设置是否合法
            if (!ProxyInfo.CanParse(userProxy.Url))
            {
                return ResponseResult<Proxy>.Fail(
                    new LocalizedApiError(ApiErrorKey.InvalidRequest)
                );
            }

            var proxy = await proxyService.CreateProxy(userProxy);
            return Redact(proxy).ToSuccessResponse();
        }

        /// <summary>
        /// 更新代理
        /// </summary>
        /// <param name="userProxy"></param>
        /// <returns></returns>
        [HttpPut()]
        public async Task<ResponseResult<bool>> UpdateProxy(Proxy userProxy)
        {
            var result = await proxyService.UpdateProxy(userProxy);
            return result ? true.ToSuccessResponse() : false.ToFailResponse("代理不存在或无权操作");
        }

        /// <summary>
        /// 修改代理的共享状态
        /// </summary>
        /// <param name="id"></param>
        /// <param name="isShared"></param>
        /// <returns></returns>
        [HttpPut("{id:long}/shared")]
        public async Task<ResponseResult<bool>> UpdateProxyShareStatus(long id, bool isShared)
        {
            var tokenPayloads = tokenService.GetTokenPayloads();
            var organizationId = isShared ? tokenPayloads.OrganizationId : 0;

            var changed = await db.Proxies.UpdateAsync(
                x => x.Id == id && x.UserId == tokenPayloads.UserId,
                x =>
                    x.SetProperty(y => y.OrganizationId, organizationId)
                        .SetProperty(y => y.IsShared, isShared)
            );
            if (changed != 1)
                return false.ToFailResponse("代理不存在或无权操作");
            proxies.Invalidate();
            return true.ToSuccessResponse();
        }

        /// <summary>
        /// 删除代理
        /// </summary>
        /// <param name="id"></param>
        /// <returns></returns>
        [HttpDelete("{id:long}")]
        public async Task<ResponseResult<bool>> DeleteById(long id)
        {
            // 只能删除自己的代理
            var userId = tokenService.GetUserSqlId();
            var changed = await db
                .Proxies.Where(x => x.Id == id && x.UserId == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true));
            if (changed != 1)
                return false.ToFailResponse("代理不存在或无权操作");
            proxies.Invalidate();
            return true.ToSuccessResponse();
        }

        /// <summary>
        /// 获取过滤后的数量
        /// </summary>
        /// <returns></returns>
        [HttpGet("filtered-count")]
        public async Task<ResponseResult<int>> GetFilteredCount(string filter)
        {
            var tokenPayloads = tokenService.GetTokenPayloads();
            var dbSet = db.Proxies.Where(x =>
                (x.OrganizationId == tokenPayloads.OrganizationId && x.IsShared)
                || x.UserId == tokenPayloads.UserId
            );
            if (!string.IsNullOrEmpty(filter))
            {
                dbSet = dbSet.Where(x => x.Name.Contains(filter));
            }

            var count = await dbSet.CountAsync();
            return count.ToSuccessResponse();
        }

        /// <summary>
        /// 获取过滤后的数据
        /// </summary>
        /// <param name="filter"></param>
        /// <param name="pagination"></param>
        /// <returns></returns>
        [HttpPost("filtered-data")]
        public async Task<ResponseResult<List<Proxy>>> GetFilteredData(
            string filter,
            [FromBody] Pagination pagination
        )
        {
            var tokenPayloads = tokenService.GetTokenPayloads();
            var dbSet = db
                .Proxies.Where(x => x.IsActive)
                .Where(x =>
                    (x.OrganizationId == tokenPayloads.OrganizationId && x.IsShared)
                    || x.UserId == tokenPayloads.UserId
                );
            if (!string.IsNullOrEmpty(filter))
            {
                dbSet = dbSet.Where(x => x.Name.Contains(filter));
            }
            var results = await dbSet.Page(pagination).ToListAsync();
            return results.Select(Redact).ToList().ToSuccessResponse();
        }

        /// <summary>
        /// 获取过滤后的数量
        /// </summary>
        /// <returns></returns>
        [HttpGet("enabled/filtered-count")]
        public async Task<ResponseResult<int>> GetEnabledFilteredCount(string filter)
        {
            var tokenPayloads = tokenService.GetTokenPayloads();
            var dbSet = db
                .Proxies.Where(x =>
                    (x.OrganizationId == tokenPayloads.OrganizationId && x.IsShared)
                    || x.UserId == tokenPayloads.UserId
                )
                .Where(x => x.IsActive);
            if (!string.IsNullOrEmpty(filter))
            {
                dbSet = dbSet.Where(x => x.Name.Contains(filter));
            }

            var count = await dbSet.CountAsync();
            return count.ToSuccessResponse();
        }

        /// <summary>
        /// 获取过滤后的数据
        /// </summary>
        /// <param name="filter"></param>
        /// <param name="pagination"></param>
        /// <returns></returns>
        [HttpPost("enabled/filtered-data")]
        public async Task<ResponseResult<List<Proxy>>> GetEnabledFilteredData(
            string filter,
            [FromBody] Pagination pagination
        )
        {
            var tokenPayloads = tokenService.GetTokenPayloads();
            var dbSet = db
                .Proxies.Where(x => x.IsActive)
                .Where(x =>
                    (x.OrganizationId == tokenPayloads.OrganizationId && x.IsShared)
                    || x.UserId == tokenPayloads.UserId
                )
                .Where(x => x.IsActive);
            if (!string.IsNullOrEmpty(filter))
            {
                dbSet = dbSet.Where(x => x.Name.Contains(filter));
            }
            var results = await dbSet.Page(pagination).ToListAsync();
            return results.Select(Redact).ToList().ToSuccessResponse();
        }

        /// <summary>
        /// 获取所有可用的代理
        /// </summary>
        /// <returns></returns>
        [HttpGet("usable")]
        public async Task<ResponseResult<List<Proxy>>> GetAllUsableProxies()
        {
            var organizationId = tokenService.GetOrganizationId();
            var tokenPayloads = tokenService.GetTokenPayloads();
            var dbSet = db
                .Proxies.Where(x => x.IsActive)
                .Where(x =>
                    (x.IsShared && x.OrganizationId == tokenPayloads.OrganizationId)
                    || x.UserId == tokenPayloads.UserId
                );

            var results = await dbSet.ToListAsync();
            return results.Select(Redact).ToList().ToSuccessResponse();
        }

        private static Proxy Redact(Proxy proxy) =>
            new()
            {
                Id = proxy.Id,
                ObjectId = proxy.ObjectId,
                UserId = proxy.UserId,
                OrganizationId = proxy.OrganizationId,
                Name = proxy.Name,
                IsActive = proxy.IsActive,
                IsShared = proxy.IsShared,
                Priority = proxy.Priority,
                Description = proxy.Description,
                MatchRegex = proxy.MatchRegex,
                Url = Uri.TryCreate(proxy.Url, UriKind.Absolute, out var uri)
                    ? $"{uri.Scheme}://{uri.Authority}"
                    : ""
            };
    }
}
