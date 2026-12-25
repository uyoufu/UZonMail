using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json.Linq;
using Uamazing.Utils.Web.ResponseModel;
using UzonMail.CorePlugin.Controllers.Settings.Validators;
using UzonMail.CorePlugin.Services.Settings;
using UzonMail.CorePlugin.Services.Settings.Model;
using UzonMail.CorePlugin.Utils.Extensions;
using UzonMail.DB.SQL.Core.Settings;
using UzonMail.Utils.Web.ResponseModel;

namespace UzonMail.CorePlugin.Controllers.Settings
{
    /// <summary>
    /// 程序设置控制器
    /// </summary>
    /// <param name="settingService"></param>
    /// <param name="tokenService"></param>
    public class AppSettingController(AppSettingService settingService, TokenService tokenService)
        : ControllerBaseV1
    {
        /// <summary>
        /// 更新系统设置
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <returns></returns>
        [HttpPut("string")]
        public async Task<ResponseResult<bool>> UpdateAppSetting(
            string key,
            string value,
            AppSettingType type = AppSettingType.System
        )
        {
            if (string.IsNullOrEmpty(key))
            {
                return false.ToFailResponse("key不能为空");
            }

            // 开始更新
            await settingService.UpdateAppSetting(key, value, type);
            return true.ToSuccessResponse();
        }

        /// <summary>
        /// 更新系统设置
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <returns></returns>
        [HttpPut("json")]
        public async Task<ResponseResult<bool>> UpdateAppSettingJson(
            string key,
            [FromBody] JToken value,
            AppSettingType type = AppSettingType.System
        )
        {
            if (string.IsNullOrEmpty(key))
            {
                return false.ToFailResponse("key不能为空");
            }

            // 开始更新
            await settingService.UpdateAppSetting(key, value, type);
            return true.ToSuccessResponse();
        }

        /// <summary>
        /// 更新bool类型的系统设置
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <param name="type"></param>
        /// <returns></returns>
        [HttpPut("boolean")]
        public async Task<ResponseResult<bool>> UpdateAppSetting(
            string key,
            bool value,
            AppSettingType type = AppSettingType.System
        )
        {
            if (string.IsNullOrEmpty(key))
            {
                return false.ToFailResponse("key不能为空");
            }

            // 开始更新
            await settingService.UpdateAppSetting(key, value);
            return true.ToSuccessResponse();
        }

        /// <summary>
        /// 更新long类型的系统设置
        /// </summary>
        /// <param name="key"></param>
        /// <param name="value"></param>
        /// <returns></returns>
        [HttpPut("long")]
        public async Task<ResponseResult<bool>> UpdateAppSetting(
            string key,
            long value,
            AppSettingType type = AppSettingType.System
        )
        {
            if (string.IsNullOrEmpty(key))
            {
                return false.ToFailResponse("key不能为空");
            }

            // 开始更新
            await settingService.UpdateAppSetting(key, value, type);
            return true.ToSuccessResponse();
        }

        /// <summary>
        /// 获取系统设置
        /// </summary>
        /// <param name="keys"></param>
        /// <returns>设置的对象</returns>
        [HttpGet("kv")]
        public async Task<ResponseResult<AppSetting?>> GetAppSetting(
            string key,
            AppSettingType type = AppSettingType.System
        )
        {
            if (string.IsNullOrEmpty(key))
            {
                return ResponseResult<AppSetting?>.Fail("key不能为空");
            }

            var settings = await settingService.GetAppSetting(key, type);
            return settings.ToSuccessResponse();
        }

        #region 发送设置
        /// <summary>
        /// 获取发件设置
        /// </summary>
        /// <returns></returns>
        [HttpGet("sending-setting")]
        public async Task<ResponseResult<SendingSetting>> GetSendingSetting(
            AppSettingType type = AppSettingType.System
        )
        {
            // 获取发送设置
            var key = nameof(SendingSetting);
            var settings = await settingService.GetAppSetting(key, type);
            if (settings == null)
            {
                var defaults = new SendingSetting();
                if (type != AppSettingType.System)
                {
                    defaults.MinSenderAccountCooldownSecond = 0;
                    defaults.MaxSenderAccountCooldownSecond = 0;
                }
                return defaults.ToSuccessResponse();
            }

            var result = settings.Json!.ToObject<SendingSetting>()!;
            if (type != AppSettingType.System)
            {
                result.MinSenderAccountCooldownSecond =
                    settings.Json["minSenderAccountCooldownSecond"]?.ToObject<int>() ?? 0;
                result.MaxSenderAccountCooldownSecond =
                    settings.Json["maxSenderAccountCooldownSecond"]?.ToObject<int>() ?? 0;
            }
            return result.ToSuccessResponse();
        }

        /// <summary>
        /// 更新组织设置
        /// 只有组织管理员可以更新这个设置
        /// </summary>
        /// <returns></returns>
        [HttpPut("sending-setting")]
        public async Task<ResponseResult<bool>> UpserSendingSetting(
            [FromBody] SendingSetting sendingSetting,
            AppSettingType type = AppSettingType.System
        )
        {
            // 进行数据验证
            var validator = new SendingSettingValidator();
            var vdResult = validator.Validate(sendingSetting);
            if (!vdResult.IsValid)
            {
                return vdResult.ToErrorResponse<bool>();
            }

            var userId = tokenService.GetUserSqlId();
            // 判断权限
            await settingService.CheckUpdatePermission(userId, type);

            var key = nameof(SendingSetting);
            await settingService.UpdateAppSetting(sendingSetting, key, type);

            return true.ToSuccessResponse();
        }
        #endregion
    }
}
