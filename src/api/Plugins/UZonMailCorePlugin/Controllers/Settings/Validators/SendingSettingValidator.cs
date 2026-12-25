using FluentValidation;
using UzonMail.CorePlugin.Services.Settings.Model;
using UzonMail.DB.SQL.Core.Settings;

namespace UzonMail.CorePlugin.Controllers.Settings.Validators
{
    /// <summary>
    /// 组织设置验证器
    /// </summary>
    public class SendingSettingValidator : AbstractValidator<SendingSetting>
    {
        /// <summary>
        /// 初始化组织设置验证器
        /// </summary>
        public SendingSettingValidator()
        {
            RuleFor(x => x.MinSenderAccountCooldownSecond)
                .GreaterThanOrEqualTo(0)
                .WithMessage("最小发件时间间隔不能小于0");
            RuleFor(x => x.MaxSenderAccountCooldownSecond)
                .GreaterThanOrEqualTo(0)
                .WithMessage("最大发件时间间隔不能小于0");

            RuleFor(x => x.MaxSenderAccountCooldownSecond)
                .GreaterThanOrEqualTo(x => x.MinSenderAccountCooldownSecond)
                .WithMessage("最大发件箱冷却时间不能小于最小发件箱冷却时间");
        }
    }
}
