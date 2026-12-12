using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FlashMeasure.App;

/// <summary>Classic industrial instrument splash window shown during interactive startup.</summary>
public sealed class SplashWindow : Window
{
    private readonly TextBlock _statusText;
    private readonly ProgressBar _progress;

    public SplashWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        Topmost = true;
        Width = 468;
        Height = 236;
        Icon = AppTheme.WindowIconImage;
        Background = AppTheme.Solid("#1E2126");

        var frame = new Border
        {
            Background = AppTheme.Grad("#2B2F36", "#1A1D22"),
            BorderBrush = AppTheme.Solid("#4A515C"),
            BorderThickness = new Thickness(1)
        };

        var root = new DockPanel { LastChildFill = true };

        // Top industrial accent bar
        var topStripe = new Border
        {
            Height = 3,
            Background = AppTheme.Solid("#EA8322")
        };
        DockPanel.SetDock(topStripe, Dock.Top);
        root.Children.Add(topStripe);

        // Bottom status + flat industrial progress bar
        var footer = new Border
        {
            Background = AppTheme.Solid("#15181C"),
            BorderBrush = AppTheme.Solid("#333840"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(18, 9, 18, 11)
        };
        var footerStack = new StackPanel();
        var statusRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        _statusText = new TextBlock
        {
            Text = UiStrings.L("正在初始化光学测量环境…", "Initializing optical metrology workbench…"),
            FontSize = 11,
            Foreground = AppTheme.Solid("#C2C8D0")
        };
        var verBadge = new TextBlock
        {
            Text = $"V{CommercialRuntime.ProductVersion} · x64",
            FontFamily = new FontFamily("Consolas, Segoe UI"),
            FontSize = 10.5,
            Foreground = AppTheme.Solid("#8D96A3")
        };
        DockPanel.SetDock(verBadge, Dock.Right);
        statusRow.Children.Add(verBadge);
        statusRow.Children.Add(_statusText);
        footerStack.Children.Add(statusRow);

        _progress = new ProgressBar
        {
            Height = 4,
            Minimum = 0,
            Maximum = 100,
            Value = 30,
            Foreground = AppTheme.Solid("#EA8322"),
            Background = AppTheme.Solid("#2C313A"),
            BorderThickness = new Thickness(0)
        };
        footerStack.Children.Add(_progress);
        footer.Child = footerStack;
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        // Center industrial nameplate
        var body = new Grid { Margin = new Thickness(24, 18, 24, 14) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (AppTheme.LogoImage is { } logo)
        {
            var img = new Image
            {
                Source = logo,
                Width = 68,
                Height = 68,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 18, 0)
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            body.Children.Add(img);
        }

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(textStack, 1);

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(new TextBlock
        {
            Text = AppTheme.BrandName,
            FontSize = 21,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI")
        });
        titleRow.Children.Add(new TextBlock
        {
            Text = AppTheme.BrandSeriesCode + " Series",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            FontStyle = FontStyles.Italic,
            Foreground = AppTheme.Solid("#EA8322"),
            Margin = new Thickness(10, 5, 0, 0),
            FontFamily = new FontFamily("Segoe UI")
        });
        textStack.Children.Add(titleRow);

        textStack.Children.Add(new TextBlock
        {
            Text = UiStrings.CurrentLanguage != "zh-CN"
                ? UiStrings.T("subtitle.system")
                : $"{AppTheme.BrandChineseTitle}  ·  {AppTheme.BrandSubtitle}",
            FontSize = 12,
            Foreground = AppTheme.Solid("#D4DAE2"),
            Margin = new Thickness(0, 6, 0, 0)
        });

        textStack.Children.Add(new Border
        {
            Height = 1,
            Background = AppTheme.Solid("#3B414B"),
            Margin = new Thickness(0, 10, 0, 8)
        });

        textStack.Children.Add(new TextBlock
        {
            Text = UiStrings.L("亚像素边缘检测 · 形位公差 · 批量连续测量", "Subpixel Edge Metrology · GD&T · Batch Inspection"),
            FontSize = 10.5,
            Foreground = AppTheme.Solid("#95A0AE")
        });

        body.Children.Add(textStack);
        root.Children.Add(body);

        frame.Child = root;
        Content = frame;
    }

    public void UpdateStage(string message, double percent)
    {
        _statusText.Text = message;
        _progress.Value = Math.Clamp(percent, 0, 100);
    }
}
