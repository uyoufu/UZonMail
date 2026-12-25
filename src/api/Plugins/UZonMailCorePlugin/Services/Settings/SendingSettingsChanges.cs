using UzonMail.Utils.Web.Service;

namespace UzonMail.CorePlugin.Services.Settings;

/// <summary>设置提交后的进程内通知，唤醒需要重新评估发送资格的使用方。</summary>
public sealed class SendingSettingsChanges : ISingletonService
{
    public event Action? Changed;

    public void Notify() => Changed?.Invoke();
}
