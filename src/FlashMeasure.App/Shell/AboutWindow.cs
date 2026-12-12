using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace FlashMeasure.App;

/// <summary>Classic industrial instrument About, System Info, Licenses, and Diagnostic Support Bundle window.</summary>
public sealed class AboutWindow : Window
{
    private readonly TextBlock _feedback = new() { FontSize = 11, Foreground = AppTheme.Solid("#14704E"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _licenseStatusVal = new() { FontSize = 11.5, Foreground = AppTheme.Solid("#1F242B"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
    private readonly TextBlock _fingerprintVal = new() { FontSize = 11.5, FontFamily = new FontFamily("Consolas, Segoe UI"), Foreground = AppTheme.Solid("#1F242B"), Margin = new Thickness(0, 4, 0, 4) };

    public AboutWindow()
    {
        Title = UiStrings.L($"关于 {AppTheme.BrandChineseTitle}", $"About {AppTheme.BrandName}");
        var wa = SystemParameters.WorkArea;
        Width = Math.Min(600, wa.Width - 24);
        Height = Math.Min(520, wa.Height - 24);
        MinWidth = Math.Min(480, wa.Width - 24);
        MinHeight = Math.Min(400, wa.Height - 24);
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Icon = AppTheme.WindowIconImage;

        var outer = new DockPanel { Background = AppTheme.Solid("#E3E6EA") };
        Content = outer;

        // Classic dark instrument header bar (matches OptionsWindow / WorkflowHelpWindow 1:1)
        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(45, 50, 58), Color.FromRgb(30, 34, 40), 90),
            BorderBrush = AppTheme.Solid("#1B1E24"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(16, 10, 16, 10)
        };
        var hGrid = new Grid();
        hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (AppTheme.LogoImage is { } logo)
        {
            var img = new Image { Source = logo, Width = 44, Height = 44, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            hGrid.Children.Add(img);
        }

        var hText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(hText, 1);
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(new Border { Width = 4, Height = 15, Background = AppTheme.Solid("#EA8322"), Margin = new Thickness(0, 0, 8, 0) });
        var isZh = UiStrings.CurrentLanguage == "zh-CN";
        var brandDisplay = !isZh && AppTheme.BrandChineseTitle == "闪测工作台"
            ? AppTheme.BrandName
            : $"{AppTheme.BrandName}  ·  {AppTheme.BrandChineseTitle}";
        titleRow.Children.Add(new TextBlock
        {
            Text = brandDisplay,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White
        });
        titleRow.Children.Add(new TextBlock
        {
            Text = $"V{CommercialRuntime.ProductVersion}",
            FontFamily = new FontFamily("Consolas, Segoe UI"),
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            Foreground = AppTheme.Solid("#EA8322"),
            Margin = new Thickness(10, 1, 0, 0)
        });
        hText.Children.Add(titleRow);
        var subText = isZh ? AppTheme.BrandSubtitle : UiStrings.T("subtitle.system");
        hText.Children.Add(new TextBlock
        {
            Text = $"{AppTheme.BrandSeriesCode} Series  |  {subText} (win-x64)",
            FontSize = 11,
            Foreground = AppTheme.Solid("#A4AEBC"),
            Margin = new Thickness(12, 3, 0, 0)
        });
        hGrid.Children.Add(hText);
        topBar.Child = hGrid;
        DockPanel.SetDock(topBar, Dock.Top);
        outer.Children.Add(topBar);

        // Classic recessed gray footer
        var footer = new Border
        {
            Background = AppTheme.Solid("#DFE3E8"),
            BorderBrush = AppTheme.Solid("#A7AFB9"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 8, 14, 8)
        };
        var footerDock = new DockPanel();
        var closeBtn = new Button
        {
            Content = UiStrings.L("关闭", "Close"),
            IsDefault = true,
            IsCancel = true,
            Style = (Style)Application.Current.FindResource("PrimaryButton"),
            Padding = new Thickness(20, 5, 20, 5)
        };
        DockPanel.SetDock(closeBtn, Dock.Right);
        footerDock.Children.Add(closeBtn);
        footerDock.Children.Add(_feedback);
        footer.Child = footerDock;
        DockPanel.SetDock(footer, Dock.Bottom);
        outer.Children.Add(footer);

        // Classic GroupBox body inside ScrollViewer
        var body = new StackPanel { Margin = new Thickness(14, 12, 14, 10) };

        var infoGroup = new GroupBox { Header = UiStrings.L("系统与运行环境信息", "System & Runtime Info"), Margin = new Thickness(0, 0, 0, 10) };
        var infoGrid = new Grid { Margin = new Thickness(4, 2, 4, 2) };
        infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
        infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var colon = isZh ? "：" : ": ";
        void AddRow(int rowIdx, string label, UIElement valueControl)
        {
            infoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var k = new TextBlock { Text = label + colon, FontSize = 11.5, Foreground = AppTheme.Solid("#4B5563"), Margin = new Thickness(0, 4, 6, 4), VerticalAlignment = VerticalAlignment.Top };
            Grid.SetRow(k, rowIdx); Grid.SetColumn(k, 0);
            Grid.SetRow(valueControl, rowIdx); Grid.SetColumn(valueControl, 1);
            infoGrid.Children.Add(k);
            infoGrid.Children.Add(valueControl);
        }

        TextBlock MakeVal(string val) => new() { Text = val, FontSize = 11.5, Foreground = AppTheme.Solid("#1F242B"), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = val, Margin = new Thickness(0, 4, 0, 4) };

        var fpRow = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        var copyFpBtn = new Button { Content = UiStrings.L("复制指纹", "Copy"), Padding = new Thickness(8, 2, 8, 2), FontSize = 11, Margin = new Thickness(8, 0, 0, 0) };
        copyFpBtn.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(_fingerprintVal.Text);
                _feedback.Foreground = AppTheme.Solid("#14704E");
                _feedback.Text = UiStrings.L("已复制设备指纹。", "Machine ID copied.");
            }
            catch { }
        };
        DockPanel.SetDock(copyFpBtn, Dock.Right);
        fpRow.Children.Add(copyFpBtn);
        fpRow.Children.Add(_fingerprintVal);

        AddRow(0, UiStrings.L("软件版本", "Version"), MakeVal($"{CommercialRuntime.ProductVersion} (win-x64)"));
        AddRow(1, UiStrings.L("授权状态", "License"), _licenseStatusVal);
        AddRow(2, UiStrings.L("设备指纹", "Machine ID"), fpRow);
        AddRow(3, UiStrings.L("运行平台", "Runtime"), MakeVal(RuntimeInformation.FrameworkDescription));
        AddRow(4, UiStrings.L("操作系统", "OS"), MakeVal(RuntimeInformation.OSDescription));
        AddRow(5, UiStrings.L("数据目录", "Data Folder"), MakeVal(FlashMeasure.Core.LocalSettingsStore.ResolveDefaultDataDirectory()));
        AddRow(6, UiStrings.L("日志目录", "Log Folder"), MakeVal(CommercialRuntime.LogsDirectory));
        AddRow(7, UiStrings.L("安装目录", "Install Path"), MakeVal(AppContext.BaseDirectory));
        RefreshLicenseDisplay();

        infoGroup.Content = infoGrid;
        body.Children.Add(infoGroup);

        var toolsGroup = new GroupBox { Header = UiStrings.L("商业授权与技术支持工具", "Licensing & Support Tools"), Margin = new Thickness(0) };
        var actionRow = new WrapPanel { Margin = new Thickness(2, 4, 2, 2) };
        var activateBtn = new Button { Content = UiStrings.L("激活 / 更换授权…", "Activate License…"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 4) };
        activateBtn.Click += (_, _) =>
        {
            var dlg = new LicenseActivationWindow(requiredForStartup: false) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                RefreshLicenseDisplay();
                _feedback.Foreground = AppTheme.Solid("#14704E");
                _feedback.Text = UiStrings.L("授权状态已更新。", "License status updated.");
            }
        };
        var diagBtn = new Button { Content = UiStrings.L("导出诊断包 (.zip)…", "Export Diagnostics (.zip)…"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 4) };
        diagBtn.Click += ExportDiagnostics_Click;
        var logsBtn = new Button { Content = UiStrings.L("打开日志目录", "Open Logs Folder"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 4) };
        logsBtn.Click += (_, _) => CommercialRuntime.OpenLogsFolder();
        var licBtn = new Button { Content = UiStrings.L("第三方组件许可", "Third-Party Licenses"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 0, 4) };
        licBtn.Click += OpenLicenses_Click;
        actionRow.Children.Add(activateBtn);
        actionRow.Children.Add(diagBtn);
        actionRow.Children.Add(logsBtn);
        actionRow.Children.Add(licBtn);
        toolsGroup.Content = actionRow;
        body.Children.Add(toolsGroup);

        outer.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
    }

    private void RefreshLicenseDisplay()
    {
        var licInfo = FlashMeasure.Core.Licensing.LicenseService.Current.Validate();
        _licenseStatusVal.Text = licInfo.Message;
        _licenseStatusVal.ToolTip = licInfo.Message;
        _licenseStatusVal.Foreground = AppTheme.Solid(licInfo.IsOperational ? "#14532D" : "#B42318");
        _fingerprintVal.Text = licInfo.MachineFingerprint;
        _fingerprintVal.ToolTip = licInfo.MachineFingerprint;
    }

    private void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = UiStrings.L("导出系统诊断包", "Export Diagnostic Support Bundle"),
            Filter = UiStrings.L("诊断压缩包 (*.zip)|*.zip", "Diagnostic Zip (*.zip)|*.zip"),
            FileName = $"FlashMeasure-Diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.zip"
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var count = CommercialRuntime.ExportDiagnosticBundle(dlg.FileName);
            _feedback.Foreground = AppTheme.Solid("#14704E");
            _feedback.Text = UiStrings.L($"已导出诊断包（含 {count} 项文件）：{Path.GetFileName(dlg.FileName)}", $"Exported {count} items -> {Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex)
        {
            _feedback.Foreground = AppTheme.Solid("#B42318");
            _feedback.Text = ex.Message;
        }
    }

    private void OpenLicenses_Click(object sender, RoutedEventArgs e)
    {
        var licDir = Path.Combine(AppContext.BaseDirectory, "licenses");
        if (Directory.Exists(licDir))
        {
            try { Process.Start(new ProcessStartInfo { FileName = licDir, UseShellExecute = true }); }
            catch (Exception ex) { _feedback.Text = ex.Message; }
        }
        else
        {
            _feedback.Text = UiStrings.L("当前目录未找到 licenses 许可文件夹。", "No licenses folder found in application directory.");
        }
    }
}
