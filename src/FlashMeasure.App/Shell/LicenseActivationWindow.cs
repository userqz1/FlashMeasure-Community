using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FlashMeasure.Core.Licensing;
using Microsoft.Win32;

namespace FlashMeasure.App;

/// <summary>Commercial offline ECDSA P-256 license activation &amp; machine fingerprint dialog.</summary>
public sealed class LicenseActivationWindow : Window
{
    private readonly TextBox _fingerprintBox;
    private readonly TextBox _codeBox;
    private readonly TextBlock _statusText;
    private readonly Border _statusBanner;

    public LicenseInfo? ActivatedInfo { get; private set; }

    public LicenseActivationWindow(bool requiredForStartup = false)
    {
        Title = UiStrings.L("软件商业授权与激活", "Software License Activation");
        var wa = SystemParameters.WorkArea;
        Width = Math.Min(560, wa.Width - 24);
        Height = Math.Min(430, wa.Height - 24);
        MinWidth = Math.Min(480, wa.Width - 24);
        MinHeight = Math.Min(360, wa.Height - 24);
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = requiredForStartup ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Icon = AppTheme.WindowIconImage;

        var outer = new DockPanel { Background = AppTheme.Solid("#E3E6EA") };
        Content = outer;

        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(45, 50, 58), Color.FromRgb(30, 34, 40), 90),
            BorderBrush = AppTheme.Solid("#1B1E24"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(16, 10, 16, 10)
        };
        var hStack = new StackPanel();
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(new Border { Width = 4, Height = 15, Background = AppTheme.Solid("#EA8322"), Margin = new Thickness(0, 0, 8, 0) });
        titleRow.Children.Add(new TextBlock
        {
            Text = requiredForStartup
                ? UiStrings.L("需要激活试用 / 商业授权", "License Activation Required")
                : UiStrings.L("管理与导入离线授权码", "Manage & Activate License"),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White
        });
        hStack.Children.Add(titleRow);
        hStack.Children.Add(new TextBlock
        {
            Text = UiStrings.L("将下方设备指纹发送给技术支持获取离线授权码（FM1.xxx），粘贴或导入 .lic/.key 文件即可离线激活。", "Send the Machine ID below to support to obtain an offline code (FM1.xxx), then paste or import a .lic/.key file."),
            FontSize = 11,
            Foreground = AppTheme.Solid("#A4AEBC"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, 4, 0, 0)
        });
        topBar.Child = hStack;
        DockPanel.SetDock(topBar, Dock.Top);
        outer.Children.Add(topBar);

        var footer = new Border
        {
            Background = AppTheme.Solid("#DFE3E8"),
            BorderBrush = AppTheme.Solid("#A7AFB9"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 8, 14, 8)
        };
        var footerRow = new DockPanel();
        var activateBtn = new Button
        {
            Content = UiStrings.L("立即激活", "Activate"),
            IsDefault = true,
            Padding = new Thickness(18, 5, 18, 5),
            Margin = new Thickness(8, 0, 0, 0)
        };
        if (Application.Current?.TryFindResource("PrimaryButton") is Style ps) activateBtn.Style = ps;
        activateBtn.Click += Activate_Click;

        var cancelBtn = new Button
        {
            Content = requiredForStartup ? UiStrings.L("退出软件", "Exit") : UiStrings.L("关闭", "Close"),
            IsCancel = true,
            Padding = new Thickness(14, 5, 14, 5)
        };

        var importBtn = new Button
        {
            Content = UiStrings.L("导入授权文件 (.lic/.key)…", "Import File (.lic/.key)…"),
            Padding = new Thickness(12, 5, 12, 5)
        };
        importBtn.Click += ImportFile_Click;

        DockPanel.SetDock(activateBtn, Dock.Right);
        DockPanel.SetDock(cancelBtn, Dock.Right);
        DockPanel.SetDock(importBtn, Dock.Left);
        footerRow.Children.Add(activateBtn);
        footerRow.Children.Add(cancelBtn);
        footerRow.Children.Add(importBtn);
        footer.Child = footerRow;
        DockPanel.SetDock(footer, Dock.Bottom);
        outer.Children.Add(footer);

        var body = new StackPanel { Margin = new Thickness(14, 12, 14, 10) };

        _statusText = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
        _statusBanner = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 10),
            Child = _statusText
        };
        body.Children.Add(_statusBanner);

        var fpGrp = new GroupBox { Header = UiStrings.L("本机设备指纹（Machine ID）", "Machine Fingerprint"), Margin = new Thickness(0, 0, 0, 10) };
        var fpDock = new DockPanel { Margin = new Thickness(4) };
        var copyBtn = new Button
        {
            Content = UiStrings.L("复制指纹", "Copy ID"),
            Padding = new Thickness(12, 4, 12, 4),
            Margin = new Thickness(8, 0, 0, 0)
        };
        _fingerprintBox = new TextBox
        {
            Text = LicenseService.Current.GetMachineFingerprint(),
            IsReadOnly = true,
            FontFamily = new FontFamily("Consolas, Segoe UI"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalContentAlignment = VerticalAlignment.Center,
            Height = 28
        };
        copyBtn.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(_fingerprintBox.Text);
                SetStatus(UiStrings.L("已复制本机设备指纹到剪贴板。", "Machine ID copied to clipboard."), ok: true);
            }
            catch { }
        };
        DockPanel.SetDock(copyBtn, Dock.Right);
        fpDock.Children.Add(copyBtn);
        fpDock.Children.Add(_fingerprintBox);
        fpGrp.Content = fpDock;
        body.Children.Add(fpGrp);

        var codeGrp = new GroupBox { Header = UiStrings.L("离线授权码（FM1.<载荷>.<签名>）", "Offline License Code (FM1.<payload>.<signature>)"), Margin = new Thickness(0) };
        _codeBox = new TextBox
        {
            AcceptsReturn = false,
            TextWrapping = TextWrapping.Wrap,
            Height = 96,
            FontFamily = new FontFamily("Consolas, Segoe UI"),
            FontSize = 11.5,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(4)
        };
        codeGrp.Content = _codeBox;
        body.Children.Add(codeGrp);

        outer.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        var current = LicenseService.Current.Validate();
        SetStatus(current.Message, ok: current.IsOperational);
    }

    private void ImportFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = UiStrings.L("选择离线授权文件", "Select License File"),
            Filter = UiStrings.L("授权文件 (*.lic;*.key;*.txt)|*.lic;*.key;*.txt|所有文件 (*.*)|*.*", "License Files (*.lic;*.key;*.txt)|*.lic;*.key;*.txt|All Files (*.*)|*.*")
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            _codeBox.Text = File.ReadAllText(dlg.FileName).Trim();
            SetStatus(UiStrings.L($"已载入授权文件：{Path.GetFileName(dlg.FileName)}，请点击「立即激活」。", $"Loaded {Path.GetFileName(dlg.FileName)}. Click Activate."), ok: true);
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, ok: false);
        }
    }

    private void Activate_Click(object sender, RoutedEventArgs e)
    {
        var code = (_codeBox.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(code))
        {
            SetStatus(UiStrings.L("请先粘贴离线授权码或导入授权文件。", "Please paste a license code or import a file."), ok: false);
            return;
        }
        if (LicenseService.Current is UnrestrictedLicenseProvider)
        {
            SetStatus(UiStrings.L("当前运行在本地评估模式（未加载商业公钥 license-pubkey.pem），无需离线激活。", "Running in local evaluation mode (no license-pubkey.pem loaded)."), ok: true);
            ActivatedInfo = LicenseService.Current.Validate();
            DialogResult = true;
            return;
        }
        var res = LicenseService.Current.Activate(code);
        if (res.IsOperational)
        {
            ActivatedInfo = res;
            SetStatus(res.Message, ok: true);
            DialogResult = true;
        }
        else
        {
            SetStatus(res.Message, ok: false);
        }
    }

    private void SetStatus(string text, bool ok)
    {
        _statusText.Text = text;
        _statusText.Foreground = AppTheme.Solid(ok ? "#14532D" : "#991B1B");
        _statusBanner.Background = AppTheme.Solid(ok ? "#ECFDF5" : "#FEF2F2");
        _statusBanner.BorderBrush = AppTheme.Solid(ok ? "#86EFAC" : "#FCA5A5");
    }
}
