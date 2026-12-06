using System.Drawing;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using UzonMailDesktop.Localization;
using Application = System.Windows.Application;
using MouseEventArgs = System.Windows.Forms.MouseEventArgs;

namespace UzonMailDesktop.Services;

internal sealed class TrayIconService(
    IDialogService dialogs,
    ILogger<TrayIconService> logger,
    IDesktopLocalizationService localization
) : ITrayIconService
{
    private NotifyIcon? _notifyIcon;
    private Window? _window;
    private ToolStripMenuItem? _openMenuItem;
    private ToolStripMenuItem? _exitMenuItem;
    private bool _exiting;
    private DesktopNotificationWindow? _notification;
    private readonly Queue<(string Id, string Title, string Body, Action Activate)> _pending =
        new();
    private readonly DispatcherTimer _attentionTimer =
        new() { Interval = TimeSpan.FromMilliseconds(350) };
    private Icon? _normalIcon;
    private int _flashTicks;
    private string? _notificationId;

    public void Start(Window window)
    {
        if (_notifyIcon is not null)
            return;

        _window = window;
        _window.Closing += OnWindowClosing;

        var menu = new ContextMenuStrip();
        _openMenuItem =
            menu.Items.Add(
                localization.GetText(DesktopTextKey.TrayOpen),
                null,
                (_, _) => ShowWindow()
            ) as ToolStripMenuItem;
        _exitMenuItem =
            menu.Items.Add(localization.GetText(DesktopTextKey.TrayExit), null, (_, _) => Exit())
            as ToolStripMenuItem;

        using var iconStream =
            Application
                .GetResourceStream(new Uri("pack://application:,,,/Resource/uzon-mail.ico"))
                ?.Stream
            ?? throw new InvalidOperationException(
                localization.GetText(DesktopTextKey.TrayIconResourceMissing)
            );
        using var sourceIcon = new Icon(iconStream);

        _normalIcon = (Icon)sourceIcon.Clone();
        _attentionTimer.Tick += OnAttentionTick;
        _notifyIcon = new NotifyIcon
        {
            Icon = _normalIcon,
            Text = Truncate(window.Title, 63),
            Visible = true,
            ContextMenuStrip = menu
        };
        _notifyIcon.MouseClick += OnMouseClick;
        localization.LocaleChanged += OnLocaleChanged;
        logger.LogInformation("System tray icon started");
    }

    public void Notify(string id, string title, string body, Action activate)
    {
        if (
            _window is null
            || _exiting
            || _notificationId == id
            || _pending.Any(item => item.Id == id)
        )
            return;
        if (_pending.Count >= 10)
            _pending.Dequeue();
        _pending.Enqueue((id, title, body, activate));
        if (!_window.IsVisible)
        {
            _flashTicks = 10;
            _attentionTimer.Start();
        }
        else if (!_window.IsActive)
            TaskbarFlash.Flash(_window);
        ShowNextNotification();
    }

    private void ShowNextNotification()
    {
        if (_notification is not null || !_pending.TryDequeue(out var item))
            return;
        _notificationId = item.Id;
        _notification = new DesktopNotificationWindow(
            item.Title,
            item.Body,
            () =>
            {
                ShowWindow();
                item.Activate();
            }
        );
        _notification.Closed += (_, _) =>
        {
            _notification = null;
            _notificationId = null;
            ShowNextNotification();
        };
        _notification.Show();
    }

    private void OnAttentionTick(object? sender, EventArgs e)
    {
        if (_notifyIcon is null)
            return;
        if (_window?.IsVisible == true || --_flashTicks <= 0)
        {
            _attentionTimer.Stop();
            _notifyIcon.Icon = _normalIcon;
        }
        else
            _notifyIcon.Icon = _flashTicks % 2 == 0 ? _normalIcon : SystemIcons.Information;
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_exiting || _notifyIcon is null || _window is null)
            return;

        e.Cancel = true;
        _window.Hide();
        _window.ShowInTaskbar = false;
    }

    private void OnMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || _window is null)
            return;

        if (_window.IsVisible && _window.WindowState != WindowState.Minimized)
        {
            _window.Hide();
            _window.ShowInTaskbar = false;
        }
        else
        {
            ShowWindow();
        }
    }

    private void ShowWindow()
    {
        if (_window is null)
            return;

        _window.Show();
        _window.WindowState = WindowState.Normal;
        _window.ShowInTaskbar = true;
        _window.Activate();
    }

    private void Exit()
    {
        if (
            !dialogs.Confirm(
                localization.GetText(DesktopTextKey.TrayExitConfirmationMessage),
                localization.GetText(DesktopTextKey.TrayExitConfirmationTitle)
            )
        )
            return;

        _exiting = true;
        Dispose();
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        _pending.Clear();
        _notification?.Close();
        _attentionTimer.Stop();
        _attentionTimer.Tick -= OnAttentionTick;
        localization.LocaleChanged -= OnLocaleChanged;
        if (_window is not null)
            _window.Closing -= OnWindowClosing;

        if (_notifyIcon is not null)
        {
            _notifyIcon.MouseClick -= OnMouseClick;
            _notifyIcon.Visible = false;
            _notifyIcon.ContextMenuStrip?.Dispose();
            _normalIcon?.Dispose();
            _normalIcon = null;
            _notifyIcon.Dispose();
        }

        _notifyIcon = null;
        _window = null;
        _openMenuItem = null;
        _exitMenuItem = null;
    }

    private void OnLocaleChanged(object? sender, EventArgs e)
    {
        Application.Current.Dispatcher.BeginInvoke(
            new Action(() =>
            {
                if (_openMenuItem is not null)
                    _openMenuItem.Text = localization.GetText(DesktopTextKey.TrayOpen);
                if (_exitMenuItem is not null)
                    _exitMenuItem.Text = localization.GetText(DesktopTextKey.TrayExit);
                if (_notifyIcon is not null && _window is not null)
                    _notifyIcon.Text = Truncate(_window.Title, 63);
            })
        );
    }

    private static string Truncate(string value, int maximumLength) =>
        value.Length <= maximumLength ? value : value[..maximumLength];
}
