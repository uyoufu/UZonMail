using Microsoft.Web.WebView2.Core;
using UzonMailDesktop.Localization;
using UzonMailDesktop.Services;
using UzonMailUpdater.Launcher;

namespace UzonMailDesktop.WebMessage.HostObjects;

/// <summary>
/// 统一注册 WebView 可调用的桌面端宿主对象
/// </summary>
public interface IHostObjectRegistry
{
    void Register(CoreWebView2 webView, Uri appUrl);
}

/// <summary>
/// 管理全部宿主对象的注册名称和实例生命周期
/// </summary>
internal sealed class HostObjectRegistry(
    IUpdateLauncher updateLauncher,
    IDesktopLocalizationService localization,
    ITrayIconService tray
) : IHostObjectRegistry
{
    public const string DesktopUpdaterObjectName = "uzonMailUpdater";
    public const string DesktopLocaleObjectName = "uzonMailLocale";

    public void Register(CoreWebView2 webView, Uri appUrl)
    {
        webView.AddHostObjectToScript(
            "uzonMailNotification",
            new DesktopNotificationHostObject(webView, appUrl, tray)
        );
        webView.AddHostObjectToScript(
            DesktopUpdaterObjectName,
            new DesktopUpdateHostObject(updateLauncher)
        );
        webView.AddHostObjectToScript(
            DesktopLocaleObjectName,
            new DesktopLocaleHostObject(localization)
        );
    }
}
