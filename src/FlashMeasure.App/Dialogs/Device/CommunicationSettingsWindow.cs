using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using FlashMeasure.Core.Communication;
using Microsoft.Win32;

namespace FlashMeasure.App;

/// <summary>
/// Commercial Industrial Communication Configuration, Program Slot Map &amp; Live Traffic Console
/// (TCP/IP ASCII, Modbus-TCP Slave, HTTP/JSON REST API). Fully driven by external locales/*.json.
/// </summary>
public sealed class CommunicationSettingsWindow : Window
{
    private readonly IndustrialCommService _service;
    private readonly string _dataDir;
    private readonly bool _isConfigOnly;
    private readonly TabControl _tabs = new() { Margin = new Thickness(10, 10, 10, 8) };

    private readonly ComboBox _bindCombo = new() { Width = 260, Height = 26 };
    private readonly TextBox _apiTokenBox = new() { Width = 260, Height = 24, Padding = new Thickness(5, 2, 5, 2), FontFamily = new FontFamily("Consolas, Microsoft YaHei UI") };
    private readonly CheckBox _autoStartChk = new() { Margin = new Thickness(0, 6, 0, 4), FontSize = 11.5 };

    private readonly CheckBox _tcpChk = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5 };
    private readonly TextBox _tcpPortBox = new() { Width = 84, Height = 24, Padding = new Thickness(5, 2, 5, 2) };
    private readonly TextBlock _tcpStateBadge = new() { FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };

    private readonly CheckBox _modbusChk = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5 };
    private readonly TextBox _modbusPortBox = new() { Width = 84, Height = 24, Padding = new Thickness(5, 2, 5, 2) };
    private readonly TextBox _modbusUnitBox = new() { Width = 58, Height = 24, Padding = new Thickness(5, 2, 5, 2) };
    private readonly TextBlock _modbusStateBadge = new() { FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };

    private readonly CheckBox _httpChk = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5 };
    private readonly TextBox _httpPortBox = new() { Width = 84, Height = 24, Padding = new Thickness(5, 2, 5, 2) };
    private readonly TextBlock _httpStateBadge = new() { FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };

    private readonly Button _toggleStartBtn = new() { Padding = new Thickness(14, 5, 14, 5), FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _statusText = new() { FontSize = 11, Foreground = Hex("#4B5563"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };

    private readonly ObservableCollection<ProgramSlotMapping> _slots = [];
    private readonly DataGrid _slotsGrid = new() { AutoGenerateColumns = false, CanUserAddRows = false, RowHeaderWidth = 0, RowHeight = 26, ColumnHeaderHeight = 26 };

    private readonly ObservableCollection<CommLogEntry> _logs = [];
    private readonly DataGrid _logsGrid = new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, RowHeaderWidth = 0, RowHeight = 23, ColumnHeaderHeight = 25, FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"), FontSize = 11 };
    private readonly TextBox _testCmdBox = new() { Height = 25, Padding = new Thickness(6, 2, 6, 2), FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"), Text = "ST" };
    private readonly TextBox _testReplyBox = new() { Height = 25, IsReadOnly = true, Background = Hex("#F4F6F9"), Padding = new Thickness(6, 2, 6, 2), FontFamily = new FontFamily("Consolas, Microsoft YaHei UI") };

    public CommunicationSettings ResultSettings { get; private set; }

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public CommunicationSettingsWindow(IndustrialCommService service, string dataDir, bool isConfigOnly = false)
    {
        _service = service;
        _dataDir = dataDir;
        _isConfigOnly = isConfigOnly;
        ResultSettings = service.Settings.Clone();

        Title = UiStrings.T("comm.win.title");
        Width = 860;
        Height = 640;
        MinWidth = 780;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") };
        Content = outer;

        // Top instrument header bar
        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(45, 50, 58), Color.FromRgb(30, 34, 40), 90),
            BorderBrush = Hex("#1B1E24"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8, 14, 8),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new Border { Width = 4, Height = 15, Background = Hex("#EA8322"), Margin = new Thickness(0, 0, 9, 0) },
                    new TextBlock { Text = UiStrings.T("comm.win.title"), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
                    new TextBlock { Text = UiStrings.T("comm.win.subtitle"), FontSize = 11, Foreground = Hex("#A4AEBC"), Margin = new Thickness(12, 1, 0, 0) }
                }
            }
        };
        DockPanel.SetDock(topBar, Dock.Top);
        outer.Children.Add(topBar);

        // Footer bar
        var footer = new Border { Background = Hex("#DFE3E8"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 7, 12, 7) };
        var fDock = new DockPanel();
        var btnRow = new StackPanel { Orientation = Orientation.Horizontal };
        _toggleStartBtn.Click += ToggleStart_Click;
        if (_isConfigOnly) _toggleStartBtn.Visibility = Visibility.Collapsed;
        btnRow.Children.Add(_toggleStartBtn);
        var cancelBtn = new Button { Content = UiStrings.T("comm.btn.close"), IsCancel = true, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(8, 0, 6, 0) };
        btnRow.Children.Add(cancelBtn);
        var saveBtn = new Button { Content = UiStrings.T("comm.btn.save_apply"), Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(16, 5, 16, 5) };
        saveBtn.Click += SaveApply_Click;
        btnRow.Children.Add(saveBtn);
        DockPanel.SetDock(btnRow, Dock.Right);
        fDock.Children.Add(btnRow);
        fDock.Children.Add(_statusText);
        footer.Child = fDock;
        DockPanel.SetDock(footer, Dock.Bottom);
        outer.Children.Add(footer);

        // Build 3 Tabs
        _tabs.Items.Add(new TabItem { Header = UiStrings.T("comm.tab.services"), Content = BuildServicesTab() });
        _tabs.Items.Add(new TabItem { Header = UiStrings.T("comm.tab.slots"), Content = BuildSlotsAndGuideTab() });
        _tabs.Items.Add(new TabItem { Header = UiStrings.T("comm.tab.monitor"), Content = BuildMonitorTab() });
        outer.Children.Add(_tabs);

        LoadFromSettings(ResultSettings);
        foreach (var entry in _service.GetLogsSnapshot()) _logs.Add(entry);
        _service.LogAdded += OnServiceLogAdded;
        _service.StateChanged += OnServiceStateChanged;
        Closed += (_, _) =>
        {
            _service.LogAdded -= OnServiceLogAdded;
            _service.StateChanged -= OnServiceStateChanged;
        };
        RefreshRunningVisuals();
    }

    private UIElement BuildServicesTab()
    {
        var sp = new StackPanel { Margin = new Thickness(10) };

        var netGroup = new GroupBox { Header = UiStrings.T("comm.grp.network"), Margin = new Thickness(0, 0, 0, 10) };
        var netStack = new StackPanel { Margin = new Thickness(4) };
        var bindRow = new StackPanel { Orientation = Orientation.Horizontal };
        bindRow.Children.Add(new TextBlock { Text = UiStrings.T("comm.lbl.bind_addr"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), FontSize = 11.5 });
        _bindCombo.Items.Add(new ComboBoxItem { Tag = "127.0.0.1", Content = UiStrings.T("comm.bind.local") });
        _bindCombo.Items.Add(new ComboBoxItem { Tag = "0.0.0.0", Content = UiStrings.T("comm.bind.lan") });
        _bindCombo.SelectionChanged += (_, _) =>
        {
            var isLan = string.Equals((_bindCombo.SelectedItem as ComboBoxItem)?.Tag as string, "0.0.0.0", StringComparison.Ordinal);
            if (isLan && string.IsNullOrWhiteSpace(_apiTokenBox.Text))
                _apiTokenBox.Text = CommunicationSettings.GenerateApiToken();
        };
        bindRow.Children.Add(_bindCombo);
        netStack.Children.Add(bindRow);

        var tokenRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        tokenRow.Children.Add(new TextBlock { Text = UiStrings.L("HTTP API 令牌：", "HTTP API Token:"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), FontSize = 11.5 });
        _apiTokenBox.ToolTip = UiStrings.L("局域网绑定 0.0.0.0 时强制要求客户端携带请求头 X-API-Key 或 Authorization: Bearer <令牌>", "Required via X-API-Key or Authorization: Bearer header when bound to 0.0.0.0 (LAN).");
        tokenRow.Children.Add(_apiTokenBox);
        var genTokenBtn = new Button { Content = UiStrings.L("生成新令牌", "Regenerate"), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(6, 0, 0, 0), FontSize = 11 };
        genTokenBtn.Click += (_, _) => _apiTokenBox.Text = CommunicationSettings.GenerateApiToken();
        var copyTokenBtn = new Button { Content = UiStrings.L("复制", "Copy"), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(4, 0, 0, 0), FontSize = 11 };
        copyTokenBtn.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(_apiTokenBox.Text)) try { Clipboard.SetText(_apiTokenBox.Text); } catch { } };
        tokenRow.Children.Add(genTokenBtn);
        tokenRow.Children.Add(copyTokenBtn);
        netStack.Children.Add(tokenRow);
        netStack.Children.Add(new TextBlock
        {
            Text = UiStrings.L("说明：监听局域网 (0.0.0.0) 时 HTTP 接口强制校验 X-API-Key / Bearer 令牌，且所有文件读写仅限本机数据目录与示例目录。", "Note: LAN (0.0.0.0) HTTP calls require X-API-Key / Bearer token; file paths are sandboxed to data & samples directories."),
            FontSize = 10.5, Foreground = Hex("#525C68"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0)
        });

        _autoStartChk.Content = UiStrings.T("comm.chk.autostart");
        netStack.Children.Add(_autoStartChk);
        netGroup.Content = netStack;
        sp.Children.Add(netGroup);

        var protoGroup = new GroupBox { Header = UiStrings.T("comm.grp.protocols"), Margin = new Thickness(0, 0, 0, 10) };
        var pg = new Grid { Margin = new Thickness(4) };
        pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(95) });
        pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });
        pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var r = 0; r < 3; r++) pg.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });

        // Row 0: TCP/IP ASCII
        _tcpChk.Content = UiStrings.T("comm.proto.tcp");
        AddCell(pg, 0, 0, _tcpChk);
        AddCell(pg, 0, 1, MakeLabel(UiStrings.T("comm.lbl.port")));
        AddCell(pg, 0, 2, _tcpPortBox);
        AddCell(pg, 0, 3, MakeLabel("CRLF · CSV"));
        AddCell(pg, 0, 4, _tcpStateBadge);

        // Row 1: Modbus-TCP
        _modbusChk.Content = UiStrings.T("comm.proto.modbus");
        AddCell(pg, 1, 0, _modbusChk);
        AddCell(pg, 1, 1, MakeLabel(UiStrings.T("comm.lbl.port")));
        AddCell(pg, 1, 2, _modbusPortBox);
        var unitWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        unitWrap.Children.Add(new TextBlock { Text = "Unit ID:", VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Foreground = Hex("#4B5563"), Margin = new Thickness(0, 0, 5, 0) });
        unitWrap.Children.Add(_modbusUnitBox);
        AddCell(pg, 1, 3, unitWrap);
        AddCell(pg, 1, 4, _modbusStateBadge);

        // Row 2: HTTP / JSON REST API
        _httpChk.Content = UiStrings.T("comm.proto.http");
        AddCell(pg, 2, 0, _httpChk);
        AddCell(pg, 2, 1, MakeLabel(UiStrings.T("comm.lbl.port")));
        AddCell(pg, 2, 2, _httpPortBox);
        AddCell(pg, 2, 3, MakeLabel("/api/status · /api/measure"));
        AddCell(pg, 2, 4, _httpStateBadge);

        protoGroup.Content = pg;
        sp.Children.Add(protoGroup);

        var noteGroup = new GroupBox { Header = UiStrings.T("comm.grp.quickstart"), Margin = new Thickness(0) };
        noteGroup.Content = new TextBlock
        {
            Text = UiStrings.T("comm.quickstart.text"),
            FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
            FontSize = 11,
            LineHeight = 18,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Hex("#2B394A"),
            Margin = new Thickness(6, 4, 6, 4)
        };
        sp.Children.Add(noteGroup);
        return new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private UIElement BuildSlotsAndGuideTab()
    {
        var grid = new Grid { Margin = new Thickness(10) };
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(195) });

        var slotGroup = new GroupBox { Header = UiStrings.T("comm.grp.slots") };
        var slotDock = new DockPanel { Margin = new Thickness(4) };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        var addBtn = new Button { Content = UiStrings.T("comm.btn.add_slot"), Padding = new Thickness(10, 3, 10, 3), FontSize = 11 };
        addBtn.Click += AddSlot_Click;
        var delBtn = new Button { Content = UiStrings.T("comm.btn.remove_slot"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0), FontSize = 11 };
        delBtn.Click += RemoveSlot_Click;
        bar.Children.Add(addBtn); bar.Children.Add(delBtn);
        DockPanel.SetDock(bar, Dock.Top);
        slotDock.Children.Add(bar);

        _slotsGrid.Columns.Add(new DataGridTextColumn { Header = UiStrings.T("comm.col.slot"), Binding = new Binding("SlotNumber"), Width = 68 });
        _slotsGrid.Columns.Add(new DataGridTextColumn { Header = UiStrings.T("comm.col.label"), Binding = new Binding("Label"), Width = 150 });
        _slotsGrid.Columns.Add(new DataGridTextColumn { Header = UiStrings.T("comm.col.path"), Binding = new Binding("ProgramPath"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _slotsGrid.ItemsSource = _slots;
        slotDock.Children.Add(_slotsGrid);
        slotGroup.Content = slotDock;
        Grid.SetRow(slotGroup, 0);
        grid.Children.Add(slotGroup);

        var regGroup = new GroupBox { Header = UiStrings.T("comm.grp.modbus_map") };
        regGroup.Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock
            {
                Text = UiStrings.T("comm.modbus_map.text"),
                FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
                FontSize = 10.8,
                LineHeight = 17,
                Margin = new Thickness(6, 4, 6, 4),
                Foreground = Hex("#1F2937")
            }
        };
        Grid.SetRow(regGroup, 2);
        grid.Children.Add(regGroup);
        return grid;
    }

    private UIElement BuildMonitorTab()
    {
        var dock = new DockPanel { Margin = new Thickness(10) };

        var testGroup = new GroupBox { Header = UiStrings.T("comm.grp.tester"), Margin = new Thickness(0, 0, 0, 8) };
        var tg = new Grid { Margin = new Thickness(4) };
        tg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        tg.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
        tg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        tg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var quickRow = new DockPanel();
        var sendBtn = new Button { Content = UiStrings.T("comm.btn.send"), Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(6, 0, 0, 0) };
        sendBtn.Click += async (_, _) => await RunTestCommandAsync(_testCmdBox.Text);
        DockPanel.SetDock(sendBtn, Dock.Right);
        quickRow.Children.Add(sendBtn);

        var presets = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 6, 0) };
        foreach (var preset in new[] { "PING", "ST", "M0", "SR" })
        {
            var cmd = preset;
            var pb = new Button { Content = cmd, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 4, 0), FontSize = 11, FontFamily = new FontFamily("Consolas") };
            pb.Click += async (_, _) => { _testCmdBox.Text = cmd; await RunTestCommandAsync(cmd); };
            presets.Children.Add(pb);
        }
        DockPanel.SetDock(presets, Dock.Left);
        quickRow.Children.Add(presets);
        quickRow.Children.Add(_testCmdBox);
        Grid.SetRow(quickRow, 0); Grid.SetColumnSpan(quickRow, 2);
        tg.Children.Add(quickRow);

        Grid.SetRow(_testReplyBox, 2); Grid.SetColumnSpan(_testReplyBox, 2);
        tg.Children.Add(_testReplyBox);
        testGroup.Content = tg;
        DockPanel.SetDock(testGroup, Dock.Top);
        dock.Children.Add(testGroup);

        var logHdr = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var clearBtn = new Button { Content = UiStrings.T("comm.btn.clear_log"), Padding = new Thickness(10, 2, 10, 2), FontSize = 11 };
        clearBtn.Click += (_, _) => { _service.ClearLogs(); _logs.Clear(); };
        DockPanel.SetDock(clearBtn, Dock.Right);
        logHdr.Children.Add(clearBtn);
        logHdr.Children.Add(new TextBlock { Text = UiStrings.T("comm.lbl.live_log"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5 });
        DockPanel.SetDock(logHdr, Dock.Top);
        dock.Children.Add(logHdr);

        _logsGrid.Columns.Add(new DataGridTextColumn { Header = UiStrings.T("comm.col.time"), Binding = new Binding("TimeText"), Width = 88 });
        _logsGrid.Columns.Add(new DataGridTextColumn { Header = UiStrings.T("comm.col.proto"), Binding = new Binding("Protocol"), Width = 66 });
        _logsGrid.Columns.Add(new DataGridTextColumn { Header = UiStrings.T("comm.col.dir"), Binding = new Binding("Direction"), Width = 46 });
        _logsGrid.Columns.Add(new DataGridTextColumn { Header = UiStrings.T("comm.col.remote"), Binding = new Binding("Remote"), Width = 128 });
        _logsGrid.Columns.Add(new DataGridTextColumn { Header = UiStrings.T("comm.col.message"), Binding = new Binding("Message"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _logsGrid.ItemsSource = _logs;
        dock.Children.Add(_logsGrid);
        return dock;
    }

    private async Task RunTestCommandAsync(string cmd)
    {
        try { _testReplyBox.Text = await _service.ExecuteLocalAsciiCommandAsync(cmd); }
        catch (Exception ex) { _testReplyBox.Text = "ERR: " + ex.Message; }
    }

    private void LoadFromSettings(CommunicationSettings s)
    {
        _bindCombo.SelectedIndex = string.Equals(s.BindAddress, "0.0.0.0", StringComparison.Ordinal) ? 1 : 0;
        _apiTokenBox.Text = s.ApiToken ?? "";
        _autoStartChk.IsChecked = s.AutoStart;
        _tcpChk.IsChecked = s.TcpEnabled;
        _tcpPortBox.Text = s.TcpPort.ToString();
        _modbusChk.IsChecked = s.ModbusEnabled;
        _modbusPortBox.Text = s.ModbusPort.ToString();
        _modbusUnitBox.Text = s.ModbusUnitId.ToString();
        _httpChk.IsChecked = s.HttpEnabled;
        _httpPortBox.Text = s.HttpPort.ToString();
        _slots.Clear();
        foreach (var sl in s.ProgramSlots) _slots.Add(sl.Clone());
    }

    private CommunicationSettings ReadSettingsFromUi()
    {
        _slotsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        _slotsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        var s = new CommunicationSettings
        {
            BindAddress = (_bindCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "127.0.0.1",
            AutoStart = _autoStartChk.IsChecked == true,
            TcpEnabled = _tcpChk.IsChecked == true,
            TcpPort = int.TryParse(_tcpPortBox.Text, out var tp) ? tp : 8500,
            ModbusEnabled = _modbusChk.IsChecked == true,
            ModbusPort = int.TryParse(_modbusPortBox.Text, out var mp) ? mp : 5020,
            ModbusUnitId = byte.TryParse(_modbusUnitBox.Text, out var uid) ? uid : (byte)1,
            HttpEnabled = _httpChk.IsChecked == true,
            HttpPort = int.TryParse(_httpPortBox.Text, out var hp) ? hp : 8580,
            ApiToken = _apiTokenBox.Text.Trim(),
            ProgramSlots = _slots.Where(x => x.SlotNumber > 0 && !string.IsNullOrWhiteSpace(x.ProgramPath)).Select(x => x.Clone()).ToList()
        };
        s.Normalize();
        return s;
    }

    private static string? ValidateDistinctPorts(CommunicationSettings s)
    {
        var used = new Dictionary<int, string>();
        if (s.TcpEnabled) used[s.TcpPort] = "TCP";
        if (s.ModbusEnabled)
        {
            if (used.TryGetValue(s.ModbusPort, out var prev)) return $"端口冲突：Modbus-TCP ({s.ModbusPort}) 与 {prev} 相同，请修改为不同端口。";
            used[s.ModbusPort] = "Modbus-TCP";
        }
        if (s.HttpEnabled)
        {
            if (used.TryGetValue(s.HttpPort, out var prev)) return $"端口冲突：HTTP ({s.HttpPort}) 与 {prev} 相同，请修改为不同端口。";
        }
        return null;
    }

    private void RefreshRunningVisuals(bool preserveStatus = false)
    {
        var running = _service.IsRunning;
        _toggleStartBtn.Content = running ? UiStrings.T("comm.btn.stop") : UiStrings.T("comm.btn.start");
        _toggleStartBtn.Foreground = running ? Hex("#B42318") : Hex("#14704E");
        SetBadge(_tcpStateBadge, _service.TcpRunning, _service.Settings.TcpPort);
        SetBadge(_modbusStateBadge, _service.ModbusRunning, _service.Settings.ModbusPort);
        SetBadge(_httpStateBadge, _service.HttpRunning, _service.Settings.HttpPort);
        if (!preserveStatus)
        {
            _statusText.Text = _isConfigOnly
                ? UiStrings.L("仅编辑参数模式：保存后将在进入测量工作台时按配置生效。", "Config-only mode: saved settings take effect when opening a measurement workspace.")
                : running
                    ? UiStrings.F("comm.status.listening", _service.Settings.BindAddress)
                    : UiStrings.T("comm.status.stopped");
        }
    }

    private static void SetBadge(TextBlock tb, bool on, int port)
    {
        tb.Text = on ? UiStrings.F("comm.state.on", port) : UiStrings.T("comm.state.off");
        tb.Foreground = on ? Hex("#14704E") : Hex("#738090");
    }

    private void ToggleStart_Click(object sender, RoutedEventArgs e)
    {
        var hadError = false;
        if (_service.IsRunning)
        {
            _service.Stop();
        }
        else
        {
            ResultSettings = ReadSettingsFromUi();
            if (ValidateDistinctPorts(ResultSettings) is { } portErr)
            {
                _statusText.Text = portErr;
                RefreshRunningVisuals(preserveStatus: true);
                return;
            }
            _service.UpdateSettings(ResultSettings, restartIfRunning: false);
            var (ok, errs) = _service.Start();
            if (!ok) { hadError = true; _statusText.Text = string.Join(" | ", errs); }
        }
        RefreshRunningVisuals(preserveStatus: hadError);
    }

    private void SaveApply_Click(object sender, RoutedEventArgs e)
    {
        ResultSettings = ReadSettingsFromUi();
        _apiTokenBox.Text = ResultSettings.ApiToken;
        if (ValidateDistinctPorts(ResultSettings) is { } portErr)
        {
            _statusText.Text = portErr;
            return;
        }
        if (!_isConfigOnly)
        {
            var (ok, errs) = _service.UpdateSettings(ResultSettings, restartIfRunning: true);
            if (!ok)
            {
                _statusText.Text = UiStrings.L("服务重启失败（端口可能被占用）：", "Service restart failed (port may be in use): ") + string.Join(" | ", errs);
                RefreshRunningVisuals(preserveStatus: true);
                return;
            }
        }
        DialogResult = true;
    }

    private void AddSlot_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = UiStrings.T("comm.dlg.pick_prog"),
            Filter = "FlashMeasure Program|*.fmprog;*.fmint;*.fmrec",
            InitialDirectory = Directory.Exists(_dataDir) ? _dataDir : AppContext.BaseDirectory
        };
        if (dlg.ShowDialog(this) != true) return;
        var nextSlot = _slots.Count == 0 ? 1 : _slots.Max(s => s.SlotNumber) + 1;
        _slots.Add(new ProgramSlotMapping
        {
            SlotNumber = nextSlot,
            Label = Path.GetFileNameWithoutExtension(dlg.FileName),
            ProgramPath = dlg.FileName
        });
    }

    private void RemoveSlot_Click(object sender, RoutedEventArgs e)
    {
        if (_slotsGrid.SelectedItem is ProgramSlotMapping m) _slots.Remove(m);
    }

    private void OnServiceLogAdded(CommLogEntry entry)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _logs.Add(entry);
            while (_logs.Count > 300) _logs.RemoveAt(0);
            if (_logsGrid.Items.Count > 0) _logsGrid.ScrollIntoView(_logsGrid.Items[^1]);
        });
    }

    private void OnServiceStateChanged() => Dispatcher.BeginInvoke(RefreshRunningVisuals);

    public void SelectTabForVerification(int index) { if (index >= 0 && index < _tabs.Items.Count) _tabs.SelectedIndex = index; }

    private static TextBlock MakeLabel(string txt) => new() { Text = txt, VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Foreground = Hex("#4B5563") };
    private static void AddCell(Grid g, int row, int col, UIElement el) { Grid.SetRow(el, row); Grid.SetColumn(el, col); g.Children.Add(el); }
}
