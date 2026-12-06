using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using UzonMailDesktop.Services;
using Application = System.Windows.Application;

namespace UzonMailDesktop.WebMessage.HostObjects;

/// <summary>Shows an app notification and returns the selected app route to the initiating WebView.</summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.AutoDual)]
public sealed class DesktopNotificationHostObject(
    CoreWebView2 webView,
    Uri appUrl,
    ITrayIconService tray
)
{
    public bool Show(string id, string title, string body, string target, string userId)
    {
        if (
            string.IsNullOrWhiteSpace(id)
            || id.Length > 128
            || string.IsNullOrWhiteSpace(title)
            || title.Length > 250
            || body is null
            || body.Length > 1000
            || string.IsNullOrEmpty(userId)
            || userId.Length > 200
            || !IsAppRoute(target)
        )
            return false;

        _ = Application.Current.Dispatcher.InvokeAsync(() =>
        {
            if (!IsTrustedPage())
                return;
            tray.Notify(
                id,
                title,
                body,
                () =>
                {
                    if (IsTrustedPage())
                        webView.PostWebMessageAsJson(
                            JsonSerializer.Serialize(
                                new
                                {
                                    type = "notificationActivated",
                                    target,
                                    userId
                                }
                            )
                        );
                }
            );
        });
        return true;
    }

    private bool IsTrustedPage() =>
        Uri.TryCreate(webView.Source, UriKind.Absolute, out var current)
        && string.Equals(
            current.GetLeftPart(UriPartial.Authority),
            appUrl.GetLeftPart(UriPartial.Authority),
            StringComparison.OrdinalIgnoreCase
        );

    internal static bool IsAppRoute(string? target) =>
        target is { Length: > 1 and <= 2048 }
        && target[0] == '/'
        && target[1] != '/'
        && !target.Contains('\\')
        && !target.Any(char.IsControl);
}
