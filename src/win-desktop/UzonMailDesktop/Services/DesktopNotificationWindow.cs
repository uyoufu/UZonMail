using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using StackPanel = System.Windows.Controls.StackPanel;

namespace UzonMailDesktop.Services;

internal sealed class DesktopNotificationWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(8) };

    internal DesktopNotificationWindow(string title, string body, Action activate)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        Width = 340;
        SizeToContent = SizeToContent.Height;
        var text = new StackPanel { Margin = new Thickness(12), MaxHeight = 120 };
        text.Children.Add(
            new System.Windows.Controls.TextBlock
            {
                Text = title,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            }
        );
        text.Children.Add(
            new System.Windows.Controls.TextBlock
            {
                Text = body,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0)
            }
        );
        var button = new Button
        {
            Content = text,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        button.Click += (_, _) =>
        {
            activate();
            Close();
        };
        Content = button;
        _timer.Tick += (_, _) => Close();
        Closed += (_, _) => _timer.Stop();
        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - 16;
            Top = area.Bottom - ActualHeight - 16;
            _timer.Start();
        };
    }
}
