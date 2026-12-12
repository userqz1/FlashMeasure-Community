using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FlashMeasure.Core.Hardware;

namespace FlashMeasure.App;

/// <summary>Hardware Driver &amp; Connection Configuration Window (Pluggable SDK Ready).</summary>
public sealed class HardwareSettingsWindow : Window
{
    private readonly HardwareDeviceManager _manager;
    private readonly ComboBox _camCombo = new() { Height = 26, FontSize = 11.5 };
    private readonly TextBox _camEndpoint = new() { Height = 26, Padding = new Thickness(6, 3, 6, 3), FontSize = 11.5 };
    private readonly ComboBox _lightCombo = new() { Height = 26, FontSize = 11.5 };
    private readonly TextBox _lightPort = new() { Height = 26, Padding = new Thickness(6, 3, 6, 3), FontSize = 11.5 };
    private readonly ComboBox _stageCombo = new() { Height = 26, FontSize = 11.5 };
    private readonly TextBox _stageEndpoint = new() { Height = 26, Padding = new Thickness(6, 3, 6, 3), FontSize = 11.5 };
    private readonly CheckBox _rotaryChk = new() { Content = "启用旋转装置 θ 轴控件", FontSize = 11.5 };
    private readonly TextBox _pxPerMmBox = new() { Width = 80, Height = 24, Padding = new Thickness(5, 2, 5, 2), FontSize = 11.5 };
    private readonly TextBlock _statusSummary = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap };

    public HardwareConnectionConfig ResultConfig { get; private set; }

    public HardwareSettingsWindow(HardwareDeviceManager manager)
    {
        _manager = manager;
        ResultConfig = manager.Config.Clone();

        Title = "硬件设备与驱动接口配置";
        Width = 660;
        Height = 565;
        ResizeMode = ResizeMode.CanResize;
        MinWidth = 620;
        MinHeight = 530;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("WindowBg");

        var root = new DockPanel();
        var outer = new Border { Padding = new Thickness(14), Child = root };

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(new TextBlock { Text = "相机 · 光源控制器 · 电动载物台驱动配置", FontSize = 15, FontWeight = FontWeights.Bold });
        header.Children.Add(new TextBlock { Text = "当前内置全功能光学仿真驱动可离线联调；后续接入真机硬件驱动时，挂载对应设备插件即可无缝切换，主界面无需任何修改。", FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(82, 96, 112)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 10, 0, 0) };
        var testBtn = new Button { Content = "测试连接", Padding = new Thickness(12, 6, 12, 6) };
        testBtn.Click += async (_, _) =>
        {
            testBtn.IsEnabled = false;
            try
            {
                var candidate = BuildConfigFromUi();
                var sameAsActive =
                    string.Equals(candidate.CameraDriverId, _manager.Config.CameraDriverId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(candidate.LightingDriverId, _manager.Config.LightingDriverId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(candidate.StageDriverId, _manager.Config.StageDriverId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(candidate.CameraEndpoint, _manager.Config.CameraEndpoint, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(candidate.LightingPort, _manager.Config.LightingPort, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(candidate.StageEndpoint, _manager.Config.StageEndpoint, StringComparison.OrdinalIgnoreCase);
                if (sameAsActive && _manager.Camera.IsConnected && _manager.Lighting.IsConnected && _manager.Stage.IsConnected)
                {
                    _statusSummary.Foreground = new SolidColorBrush(Color.FromRgb(20, 112, 78));
                    _statusSummary.Text = "✓ 连接测试通过：当前三套硬件驱动均在线就绪。";
                }
                else
                {
                    using var probe = new HardwareDeviceManager(candidate);
                    var errs = new List<string>();
                    try { await probe.Camera.ConnectAsync(candidate); } catch (Exception ex) { errs.Add("相机：" + ex.Message); }
                    try { await probe.Lighting.ConnectAsync(candidate); } catch (Exception ex) { errs.Add("光源：" + ex.Message); }
                    try { await probe.Stage.ConnectAsync(candidate); } catch (Exception ex) { errs.Add("载物台：" + ex.Message); }
                    if (errs.Count == 0)
                    {
                        _statusSummary.Foreground = new SolidColorBrush(Color.FromRgb(20, 112, 78));
                        _statusSummary.Text = "✓ 连接测试通过：所选相机、光源与载物台驱动均可正常连接。";
                    }
                    else
                    {
                        _statusSummary.Foreground = new SolidColorBrush(Color.FromRgb(180, 35, 24));
                        _statusSummary.Text = "⚠ 连接测试未通过：\n• " + string.Join("\n• ", errs);
                    }
                }
            }
            finally { testBtn.IsEnabled = true; }
        };
        DockPanel.SetDock(testBtn, Dock.Left);
        footer.Children.Add(testBtn);

        var okBtn = new Button { Content = "保存并应用连接", Padding = new Thickness(16, 6, 16, 6), Style = (Style)Application.Current.FindResource("PrimaryButton") };
        okBtn.Click += (_, _) =>
        {
            ResultConfig = BuildConfigFromUi();
            DialogResult = true;
        };
        var cancelBtn = new Button { Content = "取消", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 6, 0) };
        cancelBtn.Click += (_, _) => DialogResult = false;
        DockPanel.SetDock(okBtn, Dock.Right);
        DockPanel.SetDock(cancelBtn, Dock.Right);
        footer.Children.Add(okBtn);
        footer.Children.Add(cancelBtn);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        PopulateCombo(_camCombo, manager.AvailableCameraDrivers, ResultConfig.CameraDriverId);
        PopulateCombo(_lightCombo, manager.AvailableLightingDrivers, ResultConfig.LightingDriverId);
        PopulateCombo(_stageCombo, manager.AvailableStageDrivers, ResultConfig.StageDriverId);
        _camEndpoint.Text = ResultConfig.CameraEndpoint;
        _lightPort.Text = ResultConfig.LightingPort;
        _stageEndpoint.Text = ResultConfig.StageEndpoint;
        _rotaryChk.IsChecked = ResultConfig.EnableRotaryUnit;
        _pxPerMmBox.Text = ResultConfig.StagePixelsPerMm.ToString("0.##", CultureInfo.InvariantCulture);

        var body = new StackPanel();
        body.Children.Add(MakeDeviceCard("1. 工业相机", _camCombo, "设备地址 / 序列号 / IP：", _camEndpoint));
        body.Children.Add(MakeDeviceCard("2. 多通道光源控制器", _lightCombo, "串口号 / 网口地址：", _lightPort));

        var stageExtra = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        stageExtra.Children.Add(_rotaryChk);
        stageExtra.Children.Add(new TextBlock { Text = "视场比例 (px/mm)：", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) });
        stageExtra.Children.Add(_pxPerMmBox);
        body.Children.Add(MakeDeviceCard("3. 电动载物台", _stageCombo, "控制器地址 / PLC IP：", _stageEndpoint, stageExtra));

        var statusBox = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(238, 245, 253)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(158, 196, 232)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(10, 8, 10, 8)
        };
        string DevName(string n) => UiStrings.IsDefaultLanguage ? n : WpfLocalizer.Translate(n);
        var ready = UiStrings.T("hw.status.ready");
        var pending = UiStrings.T("hw.status.pending");
        _statusSummary.Text =
            $"{UiStrings.T("hw.status.header")}\n" +
            $"• {UiStrings.F("hw.status.camera", DevName(manager.Camera.DisplayName), manager.Camera.IsConnected ? ready : pending)}\n" +
            $"• {UiStrings.F("hw.status.lighting", DevName(manager.Lighting.DisplayName), manager.Lighting.IsConnected ? ready : pending)}\n" +
            $"• {UiStrings.F("hw.status.stage", DevName(manager.Stage.DisplayName), manager.Stage.IsConnected ? ready : pending)}";
        statusBox.Child = _statusSummary;
        body.Children.Add(statusBox);

        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = outer;
    }

    private HardwareConnectionConfig BuildConfigFromUi()
    {
        var pxPerMm = double.TryParse(_pxPerMmBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var ppm) ? Math.Clamp(ppm, 1, 200) : 12.0;
        return new HardwareConnectionConfig
        {
            CameraDriverId = (_camCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "simulator",
            CameraEndpoint = _camEndpoint.Text.Trim(),
            LightingDriverId = (_lightCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "simulator",
            LightingPort = _lightPort.Text.Trim(),
            StageDriverId = (_stageCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "simulator",
            StageEndpoint = _stageEndpoint.Text.Trim(),
            EnableRotaryUnit = _rotaryChk.IsChecked == true,
            StagePixelsPerMm = pxPerMm
        };
    }

    private static void PopulateCombo(ComboBox box, IReadOnlyList<HardwareDriverDescriptor> items, string selectedId)
    {
        box.Items.Clear();
        ComboBoxItem? match = null;
        foreach (var d in items)
        {
            var ci = new ComboBoxItem { Content = d.DisplayName, Tag = d.DriverId, ToolTip = d.Notes };
            box.Items.Add(ci);
            if (string.Equals(d.DriverId, selectedId, StringComparison.OrdinalIgnoreCase)) match = ci;
        }
        box.SelectedItem = match ?? (box.Items.Count > 0 ? box.Items[0] : null);
    }

    private static Border MakeDeviceCard(string title, ComboBox driverCombo, string addrLabel, TextBox addrBox, UIElement? extra = null)
    {
        var card = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 8)
        };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(24, 72, 124)), Margin = new Thickness(0, 0, 0, 5) });
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new StackPanel();
        left.Children.Add(new TextBlock { Text = "驱动程序：", FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)), Margin = new Thickness(0, 0, 0, 2) });
        left.Children.Add(driverCombo);
        var right = new StackPanel();
        right.Children.Add(new TextBlock { Text = addrLabel, FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)), Margin = new Thickness(0, 0, 0, 2) });
        right.Children.Add(addrBox);
        Grid.SetColumn(left, 0); Grid.SetColumn(right, 2);
        g.Children.Add(left); g.Children.Add(right);
        sp.Children.Add(g);
        if (extra is not null) sp.Children.Add(extra);
        card.Child = sp;
        return card;
    }
}
