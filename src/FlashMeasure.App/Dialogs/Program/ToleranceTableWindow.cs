using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using FlashMeasure.Core;
using Microsoft.Win32;

namespace FlashMeasure.App;

/// <summary>Standard &amp; user-defined general tolerance table manager (.fmtol) + ISO metric thread tolerance reference table (M1–M30).</summary>
public sealed class ToleranceTableWindow : Window
{
    private readonly string _dataDir;
    private readonly List<ToleranceTablePreset> _presets;
    private readonly ListBox _list = new() { DisplayMemberPath = "Name", Width = 220 };
    private readonly TextBox _nameBox = new() { Padding = new Thickness(5, 3, 5, 3) };
    private readonly TextBox _descBox = new() { Padding = new Thickness(5, 3, 5, 3) };
    private readonly ComboBox _geoClassBox = new()
    {
        Height = 25,
        ItemsSource = new[] { "不套用形位一般公差", "H 级（精密）", "K 级（中等，默认）", "L 级（粗糙）" },
        SelectedIndex = 2
    };
    private readonly TextBlock _geoSummaryText = new() { FontSize = 10.5, Foreground = Hex("#1E4E79"), TextWrapping = TextWrapping.Wrap };
    private readonly DataGrid _linearGrid = MakeBandGrid("尺寸上限 (≤ mm)", "±线性公差 (mm)");
    private readonly DataGrid _angleGrid = MakeBandGrid("短边长度上限 (≤ mm)", "±角度公差 (°)");
    private readonly ObservableCollection<BandRow> _linearRows = [];
    private readonly ObservableCollection<BandRow> _angleRows = [];
    private readonly TextBlock _status = new() { FontSize = 11, Foreground = Hex("#4B5563") };

    // ISO 286 Limits & Fits controls
    private readonly TextBox _iso286NominalBox = new() { Width = 92, Height = 25, Text = "10", VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 2, 6, 2) };
    private readonly RadioButton _iso286HoleRadio = new() { Content = "孔（大写 H7/G7…）", IsChecked = true, GroupName = "Iso286Kind", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
    private readonly RadioButton _iso286ShaftRadio = new() { Content = "轴（小写 h6/g6…）", GroupName = "Iso286Kind", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    private readonly ComboBox _iso286CodeCombo = new() { Width = 88, Height = 25, IsEditable = true, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _iso286Readout = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Hex("#123F73"), TextWrapping = TextWrapping.Wrap };
    private readonly DataGrid _iso286Grid = new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        CanUserAddRows = false,
        CanUserDeleteRows = false,
        RowHeight = 26,
        ColumnHeaderHeight = 28,
        RowHeaderWidth = 0,
        SelectionMode = DataGridSelectionMode.Single
    };
    private readonly ObservableCollection<Iso286FitRow> _iso286Rows = [];
    private bool _syncingIso286;

    // ISO Metric Thread Tolerance Table controls
    private readonly TabControl _tabs = new() { Margin = new Thickness(10, 8, 10, 6) };
    private readonly RadioButton _ext6gRadio = new() { Content = "外螺纹 6g", IsChecked = true, GroupName = "ThreadClass", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    private readonly RadioButton _int6hRadio = new() { Content = "内螺纹 6H", GroupName = "ThreadClass", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
    private readonly TextBox _threadSearchBox = new() { Width = 180, Height = 25, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 2, 6, 2) };
    private readonly DataGrid _threadGrid = new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        CanUserAddRows = false,
        CanUserDeleteRows = false,
        RowHeight = 26,
        ColumnHeaderHeight = 28,
        RowHeaderWidth = 0,
        SelectionMode = DataGridSelectionMode.Single
    };
    private readonly ObservableCollection<MetricThreadRow> _threadRows = [];

    public ToleranceTablePreset? SelectedPreset { get; private set; }

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    private static DataGrid MakeBandGrid(string col1, string col2)
    {
        var g = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = false,
            CanUserAddRows = true,
            CanUserDeleteRows = true,
            RowHeight = 25,
            ColumnHeaderHeight = 26,
            RowHeaderWidth = 22
        };
        g.Columns.Add(new DataGridTextColumn { Header = col1, Binding = new Binding("MaxSizeText") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        g.Columns.Add(new DataGridTextColumn { Header = col2, Binding = new Binding("ToleranceText") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        return g;
    }

    public ToleranceTableWindow(string dataDir)
    {
        _dataDir = dataDir;
        _presets = ToleranceTableStore.LoadAll(dataDir);

        Title = "公差表管理（ISO 2768 / ISO 286 孔轴配合 / ISO 965 螺纹）";
        AppTheme.ApplyWorkAreaBounds(this, 960, 630, 800, 500);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") };
        Content = outer;

        var header = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(224, 152, 42), Color.FromRgb(196, 126, 26), 90),
            BorderBrush = Hex("#9E6414"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 7, 14, 7)
        };
        var hStack = new StackPanel();
        hStack.Children.Add(new TextBlock { Text = "公差表管理（ISO 2768-1/2 一般公差 · ISO 286 孔轴配合 · ISO 965 公制螺纹）", FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        hStack.Children.Add(new TextBlock { Text = "内置国际一般公差（含 H/K/L 形位公差）、ISO 286 孔轴极限与配合查表及 M1～M30 螺纹公差表，支持自定义 .fmtol。", FontSize = 11, Foreground = Hex("#FFF5E0"), Margin = new Thickness(0, 2, 0, 0) });
        header.Child = hStack;
        DockPanel.SetDock(header, Dock.Top);
        outer.Children.Add(header);

        var footer = new Border { Background = Hex("#DFE3E8"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(10, 7, 10, 7) };
        var footDock = new DockPanel { LastChildFill = false };
        var leftBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var newBtn = new Button { Content = "新建自定义表", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 5, 0) };
        newBtn.Click += (_, _) => CreateCustomPreset();
        var saveBtn = new Button { Content = "保存为 .fmtol…", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 5, 0) };
        saveBtn.Click += (_, _) => SaveCurrentPreset();
        var importBtn = new Button { Content = "导入 .fmtol…", Padding = new Thickness(10, 4, 10, 4) };
        importBtn.Click += (_, _) => ImportPreset();
        leftBtns.Children.Add(newBtn);
        leftBtns.Children.Add(saveBtn);
        leftBtns.Children.Add(importBtn);
        DockPanel.SetDock(leftBtns, Dock.Left);
        footDock.Children.Add(leftBtns);

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var cancelBtn = new Button { Content = "关闭", IsCancel = true, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 6, 0) };
        var applyBtn = new Button { Content = "选定此公差表应用", IsDefault = true, Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(16, 5, 16, 5) };
        applyBtn.Click += (_, _) =>
        {
            try { SelectedPreset = BuildCurrentPreset(); DialogResult = true; }
            catch (Exception ex) { UiDialog.Show(this, ex.Message, "公差表检查", MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        rightBtns.Children.Add(cancelBtn);
        rightBtns.Children.Add(applyBtn);
        DockPanel.SetDock(rightBtns, Dock.Right);
        footDock.Children.Add(rightBtns);
        footer.Child = footDock;
        DockPanel.SetDock(footer, Dock.Bottom);
        outer.Children.Add(footer);

        var statusBar = new Border { Background = Hex("#ECEEF2"), BorderBrush = Hex("#C2C9D2"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 4, 12, 4), Child = _status };
        DockPanel.SetDock(statusBar, Dock.Bottom);
        outer.Children.Add(statusBar);

        // =========================================================================
        // Tab 1: General Tolerance Tables (ISO 2768 / Custom)
        // =========================================================================
        var generalBody = new Grid { Margin = new Thickness(8, 8, 8, 6) };
        generalBody.ColumnDefinitions.Add(new() { Width = new GridLength(230) });
        generalBody.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });

        var leftPanel = new DockPanel { Margin = new Thickness(0, 0, 10, 0) };
        var listLabel = new TextBlock { Text = "公差表列表", FontWeight = FontWeights.SemiBold, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(listLabel, Dock.Top);
        leftPanel.Children.Add(listLabel);
        leftPanel.Children.Add(_list);
        generalBody.Children.Add(leftPanel);

        var rightPanel = new Grid();
        Grid.SetColumn(rightPanel, 1);
        rightPanel.RowDefinitions.Add(new() { Height = GridLength.Auto });
        rightPanel.RowDefinitions.Add(new() { Height = GridLength.Auto });
        rightPanel.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        generalBody.Children.Add(rightPanel);

        var meta = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        meta.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        meta.ColumnDefinitions.Add(new() { Width = new GridLength(1.4, GridUnitType.Star) });
        meta.ColumnDefinitions.Add(new() { Width = new GridLength(156) });
        var nStack = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
        nStack.Children.Add(new TextBlock { Text = "公差表名称", FontSize = 11 });
        nStack.Children.Add(_nameBox);
        meta.Children.Add(nStack);
        var dStack = new StackPanel { Margin = new Thickness(6, 0, 6, 0) };
        Grid.SetColumn(dStack, 1);
        dStack.Children.Add(new TextBlock { Text = "说明", FontSize = 11 });
        dStack.Children.Add(_descBox);
        meta.Children.Add(dStack);
        var gStack = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
        Grid.SetColumn(gStack, 2);
        gStack.Children.Add(new TextBlock { Text = "ISO 2768-2 形位等级", FontSize = 11 });
        _geoClassBox.SelectionChanged += (_, _) => UpdateGeoClassSummary();
        gStack.Children.Add(_geoClassBox);
        meta.Children.Add(gStack);
        rightPanel.Children.Add(meta);

        var geoBanner = new Border
        {
            Background = Hex("#EDF5FC"),
            BorderBrush = Hex("#B9D5F0"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(0, 0, 0, 7),
            Child = _geoSummaryText
        };
        Grid.SetRow(geoBanner, 1);
        rightPanel.Children.Add(geoBanner);

        var grids = new Grid();
        Grid.SetRow(grids, 2);
        grids.ColumnDefinitions.Add(new() { Width = new GridLength(1.2, GridUnitType.Star) });
        grids.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var linDock = new DockPanel { Margin = new Thickness(0, 0, 6, 0) };
        var linHdr = new TextBlock { Text = "线性尺寸公差表（按公称尺寸分段）", FontWeight = FontWeights.SemiBold, FontSize = 11, Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(linHdr, Dock.Top);
        linDock.Children.Add(linHdr);
        linDock.Children.Add(_linearGrid);
        grids.Children.Add(linDock);

        var angDock = new DockPanel { Margin = new Thickness(6, 0, 0, 0) };
        Grid.SetColumn(angDock, 1);
        var angHdr = new TextBlock { Text = "角度公差表（°）", FontWeight = FontWeights.SemiBold, FontSize = 11, Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(angHdr, Dock.Top);
        angDock.Children.Add(angHdr);
        angDock.Children.Add(_angleGrid);
        grids.Children.Add(angDock);
        rightPanel.Children.Add(grids);

        _tabs.Items.Add(new TabItem { Header = "一般公差表（ISO 2768-1/2）", Content = generalBody });

        // =========================================================================
        // Tab 2: ISO 286-1 / 286-2 Limits & Fits (GB/T 1800)
        // =========================================================================
        _tabs.Items.Add(new TabItem { Header = "孔轴配合（ISO 286 / GB/T 1800）", Content = BuildIso286Tab() });

        // =========================================================================
        // Tab 3: ISO Metric Thread Tolerance Reference Table (M1–M30)
        // =========================================================================
        _tabs.Items.Add(new TabItem { Header = "螺丝公差一览表（ISO 965 M1～M30）", Content = BuildThreadTableTab() });
        outer.Children.Add(_tabs);

        _tabs.SelectionChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, _tabs)) return;
            var onGeneral = _tabs.SelectedIndex == 0;
            newBtn.IsEnabled = onGeneral;
            saveBtn.IsEnabled = onGeneral;
            importBtn.IsEnabled = onGeneral;
            applyBtn.IsEnabled = onGeneral;
            if (_tabs.SelectedIndex == 0) LoadSelected();
            else if (_tabs.SelectedIndex == 1) RefreshIso286View();
            else UpdateThreadStatus();
        };

        _linearGrid.ItemsSource = _linearRows;
        _angleGrid.ItemsSource = _angleRows;
        _list.ItemsSource = _presets;
        _list.SelectionChanged += (_, _) => LoadSelected();
        if (_presets.Count > 1) _list.SelectedIndex = 1;
        else if (_presets.Count > 0) _list.SelectedIndex = 0;

        RefreshIso286CodeList();
        RefreshIso286View();
        RefreshThreadRows();
    }

    private string SelectedGeoClass() => _geoClassBox.SelectedIndex switch
    {
        1 => "H",
        2 => "K",
        3 => "L",
        _ => ""
    };

    private void UpdateGeoClassSummary()
    {
        var cls = SelectedGeoClass();
        _geoSummaryText.Text = cls switch
        {
            "H" => "ISO 2768-2 精级 (H)：真直度 0.02～0.40 mm · 直角度 0.20～0.50 mm · 对称度 0.50 mm · 圆跳动/圆度上限 0.10 mm",
            "K" => "ISO 2768-2 中级 (K)：真直度 0.05～0.80 mm · 直角度 0.40～1.00 mm · 对称度 0.60～1.00 mm · 圆跳动/圆度上限 0.20 mm",
            "L" => "ISO 2768-2 粗级 (L)：真直度 0.10～1.60 mm · 直角度 0.60～2.00 mm · 对称度 0.60～2.00 mm · 圆跳动/圆度上限 0.50 mm",
            _ => "未启用 ISO 2768-2 形位一般公差（形位项目将沿用左侧线性公差表兜底）。"
        };
    }

    private DockPanel BuildIso286Tab()
    {
        var dock = new DockPanel { Margin = new Thickness(8, 8, 8, 6) };

        var toolBar = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var copyFitBtn = new Button
        {
            Content = "复制偏差到剪贴板",
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 11,
            ToolTip = "将当前孔/轴公称尺寸与 ISO 286 上下偏差复制到剪贴板"
        };
        copyFitBtn.Click += (_, _) => CopyIso286Result();
        DockPanel.SetDock(copyFitBtn, Dock.Right);
        toolBar.Children.Add(copyFitBtn);

        var leftControls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftControls.Children.Add(new TextBlock { Text = "公称尺寸 (mm)：", FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
        leftControls.Children.Add(_iso286NominalBox);
        leftControls.Children.Add(new Border { Width = 1, Height = 18, Background = Hex("#B8C0CA"), Margin = new Thickness(10, 0, 10, 0) });
        leftControls.Children.Add(_iso286HoleRadio);
        leftControls.Children.Add(_iso286ShaftRadio);
        leftControls.Children.Add(new TextBlock { Text = "公差带：", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
        leftControls.Children.Add(_iso286CodeCombo);
        toolBar.Children.Add(leftControls);
        DockPanel.SetDock(toolBar, Dock.Top);
        dock.Children.Add(toolBar);

        var readoutCard = new Border
        {
            Background = Hex("#EDF5FC"),
            BorderBrush = Hex("#93C5FD"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 0, 0, 6),
            Child = _iso286Readout
        };
        DockPanel.SetDock(readoutCard, Dock.Top);
        dock.Children.Add(readoutCard);

        var pairHint = new TextBlock
        {
            Text = "常用基孔制配合速查：H7/g6 精密滑动 · H7/h6 常规滑动 · H7/f7 转动配合 · H7/js6 对称定位 · H7/k6 过渡定位 · H7/m6 紧过渡 · H7/p6 压配过盈（支持 0 < D ≤ 500 mm，IT5～IT13）",
            FontSize = 10.5,
            Foreground = Hex("#4B5563"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 5, 0, 0)
        };
        DockPanel.SetDock(pairHint, Dock.Bottom);
        dock.Children.Add(pairHint);

        _iso286Grid.Columns.Add(new DataGridTextColumn { Header = "公差带", Binding = new Binding(nameof(Iso286FitRow.Code)), Width = 68 });
        _iso286Grid.Columns.Add(new DataGridTextColumn { Header = "配合类别", Binding = new Binding(nameof(Iso286FitRow.Category)), Width = 126 });
        _iso286Grid.Columns.Add(new DataGridTextColumn { Header = "公差带宽 (mm)", Binding = new Binding(nameof(Iso286FitRow.WidthText)), Width = 92 });
        _iso286Grid.Columns.Add(new DataGridTextColumn { Header = "上偏差 (ES/es)", Binding = new Binding(nameof(Iso286FitRow.UpperDevText)), Width = 96 });
        _iso286Grid.Columns.Add(new DataGridTextColumn { Header = "下偏差 (EI/ei)", Binding = new Binding(nameof(Iso286FitRow.LowerDevText)), Width = 96 });
        _iso286Grid.Columns.Add(new DataGridTextColumn { Header = "最大极限 (mm)", Binding = new Binding(nameof(Iso286FitRow.UpperLimitText)), Width = 94 });
        _iso286Grid.Columns.Add(new DataGridTextColumn { Header = "最小极限 (mm)", Binding = new Binding(nameof(Iso286FitRow.LowerLimitText)), Width = 94 });
        _iso286Grid.Columns.Add(new DataGridTextColumn { Header = "典型应用场景", Binding = new Binding(nameof(Iso286FitRow.Description)), Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 140 });
        _iso286Grid.ItemsSource = _iso286Rows;
        _iso286Grid.SelectionChanged += (_, _) =>
        {
            if (_syncingIso286 || _iso286Grid.SelectedItem is not Iso286FitRow row) return;
            _syncingIso286 = true;
            _iso286CodeCombo.Text = row.Code;
            _syncingIso286 = false;
            RefreshIso286ReadoutOnly();
        };

        _iso286NominalBox.TextChanged += (_, _) => RefreshIso286View();
        _iso286HoleRadio.Checked += (_, _) => { RefreshIso286CodeList(); RefreshIso286View(); };
        _iso286ShaftRadio.Checked += (_, _) => { RefreshIso286CodeList(); RefreshIso286View(); };
        _iso286CodeCombo.SelectionChanged += (_, _) => { if (!_syncingIso286) RefreshIso286ReadoutOnly(); };
        _iso286CodeCombo.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => { if (!_syncingIso286) RefreshIso286ReadoutOnly(); }));

        dock.Children.Add(_iso286Grid);
        return dock;
    }

    private void RefreshIso286CodeList()
    {
        var isHole = _iso286HoleRadio.IsChecked == true;
        var specs = isHole ? Iso286Fits.CommonHoleCodes : Iso286Fits.CommonShaftCodes;
        _syncingIso286 = true;
        _iso286CodeCombo.ItemsSource = specs.Select(s => s.Code).ToList();
        _iso286CodeCombo.Text = isHole ? "H7" : "h6";
        _syncingIso286 = false;
    }

    private void RefreshIso286View()
    {
        _iso286Rows.Clear();
        if (!double.TryParse(_iso286NominalBox.Text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var nom) || nom <= 0 || nom > 500)
        {
            _iso286Readout.Text = "请输入有效的公称尺寸（0 < D ≤ 500 mm）。";
            if (_tabs.SelectedIndex == 1) _status.Text = _iso286Readout.Text;
            return;
        }
        var isHole = _iso286HoleRadio.IsChecked == true;
        var specs = isHole ? Iso286Fits.CommonHoleCodes : Iso286Fits.CommonShaftCodes;
        foreach (var sp in specs)
        {
            if (Iso286Fits.TryLookup(nom, sp.Code, out var r, out _) && r is not null)
                _iso286Rows.Add(new Iso286FitRow(r, sp.Description));
        }
        RefreshIso286ReadoutOnly();
    }

    private void RefreshIso286ReadoutOnly()
    {
        if (!double.TryParse(_iso286NominalBox.Text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var nom) || nom <= 0 || nom > 500)
        {
            _iso286Readout.Text = "请输入有效的公称尺寸（0 < D ≤ 500 mm）。";
            return;
        }
        var code = _iso286CodeCombo.Text?.Trim();
        if (!Iso286Fits.TryLookup(nom, code, out var res, out var err) || res is null)
        {
            _iso286Readout.Text = err;
            if (_tabs.SelectedIndex == 1) _status.Text = err;
            return;
        }
        var kindTxt = res.IsHole ? "孔" : "轴";
        var esLbl = res.IsHole ? "ES" : "es";
        var eiLbl = res.IsHole ? "EI" : "ei";
        _iso286Readout.Text = $"Ø{nom:0.###} {res.Code}（{kindTxt} · {res.FitCategory} · 分段 {res.SizeBandLabel}）  |  {esLbl} {res.UpperDeviationMm:+0.####;-0.####;0} / {eiLbl} {res.LowerDeviationMm:+0.####;-0.####;0} mm  |  极限 {res.LowerLimitMm:0.####} ~ {res.UpperLimitMm:0.####} mm（公差带 {res.ToleranceWidthMm:0.####} mm）";
        if (_tabs.SelectedIndex == 1)
            _status.Text = $"ISO 286-1/2（GB/T 1800）：当前公称 Ø{nom:0.###} mm 共列出 {_iso286Rows.Count} 项常用{kindTxt}公差带，单击任意行可切换计算。";
    }

    private void CopyIso286Result()
    {
        var err = "请先输入有效公称尺寸与公差带代号。";
        if (!double.TryParse(_iso286NominalBox.Text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var nom) ||
            !Iso286Fits.TryLookup(nom, _iso286CodeCombo.Text?.Trim(), out var res, out err) || res is null)
        {
            UiDialog.Show(this, string.IsNullOrWhiteSpace(err) ? "请先输入有效公称尺寸与公差带代号。" : err, "ISO 286 孔轴配合", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            var txt = $"Ø{nom:0.###} {res.Code} (ISO 286): 上偏差 {res.UpperDeviationMm:+0.####;-0.####;0} mm / 下偏差 {res.LowerDeviationMm:+0.####;-0.####;0} mm (极限 {res.LowerLimitMm:0.####} ~ {res.UpperLimitMm:0.####} mm)";
            Clipboard.SetText(txt);
            _status.Text = $"已复制「Ø{nom:0.###} {res.Code}」ISO 286 上下偏差到剪贴板。";
        }
        catch (Exception ex) { UiDialog.Show(this, "写入剪贴板失败：" + ex.Message, "ISO 286 孔轴配合", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    public sealed class Iso286FitRow
    {
        public string Code { get; }
        public string Category { get; }
        public string WidthText { get; }
        public string UpperDevText { get; }
        public string LowerDevText { get; }
        public string UpperLimitText { get; }
        public string LowerLimitText { get; }
        public string Description { get; }

        public Iso286FitRow(Iso286FitResult r, string description)
        {
            Code = r.Code;
            Category = r.FitCategory;
            WidthText = r.ToleranceWidthMm.ToString("0.####", CultureInfo.InvariantCulture);
            UpperDevText = r.UpperDeviationMm.ToString("+0.####;-0.####;0", CultureInfo.InvariantCulture);
            LowerDevText = r.LowerDeviationMm.ToString("+0.####;-0.####;0", CultureInfo.InvariantCulture);
            UpperLimitText = r.UpperLimitMm.ToString("0.####", CultureInfo.InvariantCulture);
            LowerLimitText = r.LowerLimitMm.ToString("0.####", CultureInfo.InvariantCulture);
            Description = description;
        }
    }

    private DockPanel BuildThreadTableTab()
    {
        var dock = new DockPanel { Margin = new Thickness(8, 8, 8, 6) };

        var toolBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var copyBtn = new Button
        {
            Content = "复制所选规格公差",
            Padding = new Thickness(12, 4, 12, 4),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold
        };
        copyBtn.Click += (_, _) => CopySelectedThreadTolerance();
        DockPanel.SetDock(copyBtn, Dock.Right);
        toolBar.Children.Add(copyBtn);

        var filterLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        filterLeft.Children.Add(new TextBlock { Text = "公差带：", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#2F3A46"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        filterLeft.Children.Add(_ext6gRadio);
        filterLeft.Children.Add(_int6hRadio);
        filterLeft.Children.Add(new TextBlock { Text = "规格筛选：", FontSize = 11.5, Foreground = Hex("#3A4552"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 5, 0) });
        filterLeft.Children.Add(_threadSearchBox);
        filterLeft.Children.Add(new TextBlock { Text = "（如 M6、M12 或 1.25）", FontSize = 10.5, Foreground = Hex("#6B7280"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
        toolBar.Children.Add(filterLeft);
        DockPanel.SetDock(toolBar, Dock.Top);
        dock.Children.Add(toolBar);

        var note = new TextBlock
        {
            Text = "参考标准：ISO 965-1 / ISO 965-2 公制粗牙螺纹公差（单位 mm）；内螺纹 6H 大径无上限约束以「—」表示。选中任意行点击「复制所选规格公差」即可快速粘贴到测量项目设定。",
            FontSize = 10.5,
            Foreground = Hex("#576270"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        };
        DockPanel.SetDock(note, Dock.Bottom);
        dock.Children.Add(note);

        _threadGrid.Columns.Add(new DataGridTextColumn { Header = "规格", Binding = new Binding("Spec"), Width = 62 });
        _threadGrid.Columns.Add(new DataGridTextColumn { Header = "螺距 P (mm)", Binding = new Binding("PitchText"), Width = 86 });
        _threadGrid.Columns.Add(new DataGridTextColumn { Header = "公差带", Binding = new Binding("ToleranceClass"), Width = 88 });
        _threadGrid.Columns.Add(new DataGridTextColumn { Header = "大径上限 (mm)", Binding = new Binding("MajorMaxText"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _threadGrid.Columns.Add(new DataGridTextColumn { Header = "大径下限 (mm)", Binding = new Binding("MajorMinText"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _threadGrid.Columns.Add(new DataGridTextColumn { Header = "中径上限 (mm)", Binding = new Binding("PitchDiaMaxText"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _threadGrid.Columns.Add(new DataGridTextColumn { Header = "中径下限 (mm)", Binding = new Binding("PitchDiaMinText"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _threadGrid.Columns.Add(new DataGridTextColumn { Header = "小径上限 (mm)", Binding = new Binding("MinorMaxText"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _threadGrid.Columns.Add(new DataGridTextColumn { Header = "小径下限 (mm)", Binding = new Binding("MinorMinText"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _threadGrid.ItemsSource = _threadRows;
        dock.Children.Add(_threadGrid);

        _ext6gRadio.Checked += (_, _) => RefreshThreadRows();
        _int6hRadio.Checked += (_, _) => RefreshThreadRows();
        _threadSearchBox.TextChanged += (_, _) => RefreshThreadRows();

        return dock;
    }

    private void RefreshThreadRows()
    {
        var isExternal = _ext6gRadio.IsChecked == true;
        var keyword = (_threadSearchBox.Text ?? "").Trim();
        var prevSpec = (_threadGrid.SelectedItem as MetricThreadRow)?.Spec;

        _threadRows.Clear();
        foreach (var s in ThreadToleranceCatalog.All.Where(x => x.IsExternal == isExternal))
        {
            var pitchText = s.PitchMm.ToString("0.00", CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(keyword) &&
                !s.Size.Contains(keyword, StringComparison.OrdinalIgnoreCase) &&
                !s.Code.Contains(keyword, StringComparison.OrdinalIgnoreCase) &&
                !pitchText.Contains(keyword, StringComparison.OrdinalIgnoreCase) &&
                !s.NominalMajorMm.ToString("0.#", CultureInfo.InvariantCulture).Contains(keyword, StringComparison.OrdinalIgnoreCase))
                continue;

            _threadRows.Add(CreateThreadRow(s));
        }

        var toSelect = _threadRows.FirstOrDefault(r => r.Spec == prevSpec) ?? _threadRows.FirstOrDefault();
        if (toSelect is not null) _threadGrid.SelectedItem = toSelect;
        if (_tabs.SelectedIndex == 1) UpdateThreadStatus();
    }

    private void UpdateThreadStatus()
    {
        var isExternal = _ext6gRadio.IsChecked == true;
        var cls = isExternal ? "外螺纹 6g" : "内螺纹 6H";
        var total = ThreadToleranceCatalog.All.Count(x => x.IsExternal == isExternal);
        _status.Text = $"螺丝公差一览表（{cls}）：共显示 {_threadRows.Count} / {total} 项 ISO 965 公制粗牙规格。";
    }

    private void CopySelectedThreadTolerance()
    {
        if (_threadGrid.SelectedItem is not MetricThreadRow row)
        {
            UiDialog.Show(this, "请先在列表中选中一个螺纹规格。", "复制螺纹公差", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var sb = new StringBuilder();
        sb.AppendLine($"规格: {row.Spec}×{row.PitchText} ({row.ToleranceClass})");
        if (row.MajorMax is double majMax)
            sb.AppendLine($"大径: 公称 {row.NominalMajor:0.000} mm | 上限 {majMax:0.000} mm / 下限 {row.MajorMin:0.000} mm (偏差 {majMax - row.NominalMajor:+0.000;-0.000;0.000} / {row.MajorMin - row.NominalMajor:+0.000;-0.000;0.000})");
        else
            sb.AppendLine($"大径: 公称 {row.NominalMajor:0.000} mm | 上限 — / 下限 {row.MajorMin:0.000} mm");
        sb.AppendLine($"中径: 公称 {row.NominalPitchDia:0.000} mm | 上限 {row.PitchDiaMax:0.000} mm / 下限 {row.PitchDiaMin:0.000} mm (偏差 {row.PitchDiaMax - row.NominalPitchDia:+0.000;-0.000;0.000} / {row.PitchDiaMin - row.NominalPitchDia:+0.000;-0.000;0.000})");
        sb.Append($"小径: 公称 {row.NominalMinor:0.000} mm | 上限 {row.MinorMax:0.000} mm / 下限 {row.MinorMin:0.000} mm (偏差 {row.MinorMax - row.NominalMinor:+0.000;-0.000;0.000} / {row.MinorMin - row.NominalMinor:+0.000;-0.000;0.000})");

        try
        {
            Clipboard.SetText(sb.ToString());
            _status.Text = $"已复制「{row.Spec}×{row.PitchText} ({row.ToleranceClass})」公称与上下限公差到剪贴板。";
        }
        catch (Exception ex)
        {
            UiDialog.Show(this, "写入剪贴板失败：" + ex.Message, "复制螺纹公差", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static MetricThreadRow CreateThreadRow(ThreadToleranceSpec s)
    {
        var basicD2 = Math.Round(s.NominalMajorMm - 0.64951905 * s.PitchMm, 3);
        var basicMinor = Math.Round(s.NominalMajorMm - (s.IsExternal ? 1.2268693 : 1.08253175) * s.PitchMm, 3);
        var cls = s.IsExternal ? $"外螺纹 {s.Class}" : $"内螺纹 {s.Class}";
        return new MetricThreadRow(
            s.Size, s.PitchMm, cls,
            s.NominalMajorMm, basicD2, basicMinor,
            s.MajorMaxMm, s.MajorMinMm,
            s.PitchMaxMm, s.PitchMinMm,
            s.MinorMaxMm, s.MinorMinMm);
    }

    public sealed class MetricThreadRow
    {
        public string Spec { get; }
        public double Pitch { get; }
        public string ToleranceClass { get; }
        public double NominalMajor { get; }
        public double NominalPitchDia { get; }
        public double NominalMinor { get; }
        public double? MajorMax { get; }
        public double MajorMin { get; }
        public double PitchDiaMax { get; }
        public double PitchDiaMin { get; }
        public double MinorMax { get; }
        public double MinorMin { get; }

        public string PitchText => Pitch.ToString("0.00", CultureInfo.InvariantCulture);
        public string MajorMaxText => MajorMax is double v ? v.ToString("0.000", CultureInfo.InvariantCulture) : "—";
        public string MajorMinText => MajorMin.ToString("0.000", CultureInfo.InvariantCulture);
        public string PitchDiaMaxText => PitchDiaMax.ToString("0.000", CultureInfo.InvariantCulture);
        public string PitchDiaMinText => PitchDiaMin.ToString("0.000", CultureInfo.InvariantCulture);
        public string MinorMaxText => MinorMax.ToString("0.000", CultureInfo.InvariantCulture);
        public string MinorMinText => MinorMin.ToString("0.000", CultureInfo.InvariantCulture);

        public MetricThreadRow(string spec, double pitch, string toleranceClass, double nominalMajor, double nominalPitchDia, double nominalMinor,
            double? majorMax, double majorMin, double pitchDiaMax, double pitchDiaMin, double minorMax, double minorMin)
        {
            Spec = spec;
            Pitch = pitch;
            ToleranceClass = toleranceClass;
            NominalMajor = nominalMajor;
            NominalPitchDia = nominalPitchDia;
            NominalMinor = nominalMinor;
            MajorMax = majorMax;
            MajorMin = majorMin;
            PitchDiaMax = pitchDiaMax;
            PitchDiaMin = pitchDiaMin;
            MinorMax = minorMax;
            MinorMin = minorMin;
        }
    }

    private void LoadSelected()
    {
        if (_list.SelectedItem is not ToleranceTablePreset p) return;
        _nameBox.Text = p.Name;
        _descBox.Text = p.Description;
        _geoClassBox.SelectedIndex = Iso2768Part2.NormalizeClass(p.GeometricClass) switch
        {
            "H" => 1,
            "K" => 2,
            "L" => 3,
            _ => 0
        };
        UpdateGeoClassSummary();
        _linearRows.Clear();
        foreach (var b in p.LinearBands) _linearRows.Add(new BandRow(b.MaxSize, b.Tolerance));
        _angleRows.Clear();
        foreach (var b in p.AngleBands) _angleRows.Add(new BandRow(b.MaxSize, b.Tolerance));
        _status.Text = p.IsBuiltIn
            ? $"当前查看内置标准表「{p.Name}」（可直接修改后点击「保存为 .fmtol…」另存为企业自定义表）。"
            : $"当前查看自定义公差表「{p.Name}」。";
    }

    private void CreateCustomPreset()
    {
        var custom = new ToleranceTablePreset
        {
            Name = $"企业自定义表 {_presets.Count + 1}",
            Description = "自定义线性与角度分段公差表",
            LinearBands = [new(10, 0.05), new(50, 0.10), new(200, 0.20), new(1000, 0.50)],
            AngleBands = [new(10000, 0.5)]
        };
        _presets.Add(custom);
        _list.Items.Refresh();
        _list.SelectedItem = custom;
    }

    private ToleranceTablePreset BuildCurrentPreset()
    {
        _linearGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        _linearGrid.CommitEdit(DataGridEditingUnit.Row, true);
        _angleGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        _angleGrid.CommitEdit(DataGridEditingUnit.Row, true);

        static List<ToleranceBand> ParseRows(IEnumerable<BandRow> rows)
        {
            var list = new List<ToleranceBand>();
            foreach (var r in rows)
            {
                if (string.IsNullOrWhiteSpace(r.MaxSizeText) && string.IsNullOrWhiteSpace(r.ToleranceText)) continue;
                if (!double.TryParse(r.MaxSizeText, NumberStyles.Float, CultureInfo.InvariantCulture, out var sz) || !double.IsFinite(sz) || sz <= 0 ||
                    !double.TryParse(r.ToleranceText, NumberStyles.Float, CultureInfo.InvariantCulture, out var tol) || !double.IsFinite(tol) || tol <= 0)
                    throw new FormatException("公差表分段上限与公差值均须为有限正数。");
                list.Add(new ToleranceBand(sz, tol));
            }
            return list.OrderBy(b => b.MaxSize).ToList();
        }

        var lin = ParseRows(_linearRows);
        var ang = ParseRows(_angleRows);
        if (lin.Count == 0) throw new InvalidOperationException("线性尺寸公差表至少需要 1 行有效分段。");
        if (ang.Count == 0) ang.Add(new ToleranceBand(10000, 1.0));
        return new ToleranceTablePreset
        {
            Name = string.IsNullOrWhiteSpace(_nameBox.Text) ? "自定义公差表" : _nameBox.Text.Trim(),
            Description = _descBox.Text?.Trim() ?? "",
            GeometricClass = SelectedGeoClass(),
            LinearBands = lin,
            AngleBands = ang
        };
    }

    private void SaveCurrentPreset()
    {
        try
        {
            var preset = BuildCurrentPreset();
            var dlg = new SaveFileDialog
            {
                InitialDirectory = ToleranceTableStore.DefaultFolder(_dataDir),
                Filter = "公差表文件 (*.fmtol)|*.fmtol",
                FileName = preset.Name + ".fmtol"
            };
            if (dlg.ShowDialog(this) != true) return;
            ToleranceTableStore.Save(preset, dlg.FileName);
            _status.Text = "已保存公差表：" + Path.GetFileName(dlg.FileName);
            if (!_presets.Any(p => !p.IsBuiltIn && p.Name == preset.Name))
            {
                _presets.Add(preset);
                _list.Items.Refresh();
                _list.SelectedItem = preset;
            }
        }
        catch (Exception ex) { UiDialog.Show(this, ex.Message, "保存公差表", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void ImportPreset()
    {
        var dlg = new OpenFileDialog
        {
            InitialDirectory = ToleranceTableStore.DefaultFolder(_dataDir),
            Filter = "公差表文件 (*.fmtol)|*.fmtol"
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var loaded = ToleranceTableStore.Load(dlg.FileName);
            loaded.IsBuiltIn = false;
            _presets.Add(loaded);
            _list.Items.Refresh();
            _list.SelectedItem = loaded;
            _status.Text = "已导入公差表：" + loaded.Name;
        }
        catch (Exception ex) { UiDialog.Show(this, ex.Message, "导入公差表", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    public sealed class BandRow
    {
        public string MaxSizeText { get; set; } = "";
        public string ToleranceText { get; set; } = "";
        public BandRow() { }
        public BandRow(double maxSize, double tol)
        {
            MaxSizeText = maxSize.ToString("0.####", CultureInfo.InvariantCulture);
            ToleranceText = tol.ToString("0.####", CultureInfo.InvariantCulture);
        }
    }
}
