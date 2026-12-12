using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FlashMeasure.Core;
using Microsoft.Win32;

namespace FlashMeasure.App;

/// <summary>instrument layout spec &amp; 10-37 style multi-tab Options dialog for output, display decimals, and system info.</summary>
public sealed class OptionsWindow : Window
{
    private readonly string? _settingsPath;
    private readonly TextBox _directory = new() { Margin = new Thickness(0, 0, 6, 0) };
    private readonly CheckBox _csv = new() { Content = "每次明确执行后自动保存 CSV 表格文件", Margin = new Thickness(0, 4, 0, 5) };
    private readonly CheckBox _json = new() { Content = "每次明确执行后自动保存 JSON 测量记录（供统计与记录浏览使用）", Margin = new Thickness(0, 2, 0, 5) };
    private readonly CheckBox _snapshot = new() { Content = "连续测量后自动保存带标注的结果图像 PNG（位于 records 同目录）", Margin = new Thickness(0, 2, 0, 4) };
    private readonly CheckBox _confirmSave = new() { Content = "连续测量记录写入前弹出人工确认窗口", Margin = new Thickness(0, 2, 0, 4) };
    private readonly ComboBox _delimiter = new() { Width = 215, DisplayMemberPath = "Label", SelectedValuePath = "Value" };
    private readonly TextBox _csvPatternBox = new() { Height = 24, Padding = new Thickness(5, 2, 5, 2) };
    private readonly List<(string Key, string LabelZh, CheckBox Box)> _csvColumnChecks = [];
    private readonly TextBox _company = new() { Height = 26 };
    private readonly TextBox _operator = new() { Height = 26 };
    private readonly TextBox _machineIdBox = new() { Height = 25, Width = 175, HorizontalAlignment = HorizontalAlignment.Left };

    private readonly ComboBox _lenDec = new() { Width = 130, DisplayMemberPath = "Label", SelectedValuePath = "Value" };
    private readonly ComboBox _angDec = new() { Width = 130, DisplayMemberPath = "Label", SelectedValuePath = "Value" };
    private readonly ComboBox _language = new() { Width = 160, DisplayMemberPath = "Label", SelectedValuePath = "Value" };
    private readonly TextBox _brandNameBox = new() { Height = 26 };
    private readonly TextBox _brandZhBox = new() { Height = 26 };
    private readonly TextBox _brandSeriesBox = new() { Height = 26, Width = 100, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _brandSubBox = new() { Height = 26 };
    private readonly TabControl _tabs = new() { Margin = new Thickness(10, 10, 10, 8) };
    private readonly CheckBox _showTolBar = new() { Content = "连续测量结果列表显示公差带进度条", Margin = new Thickness(0, 6, 0, 5) };
    private readonly CheckBox _enlargedOled = new() { Content = "进入连续测量时默认勾选「结果放大显示」", Margin = new Thickness(0, 2, 0, 5) };
    private readonly CheckBox _beepOnNg = new() { Content = "测量判定为 NG 或未测出时发出系统提示音", Margin = new Thickness(0, 2, 0, 4) };

    private readonly CheckBox _autoApplyCal = new() { Content = "新建程序 / 单品测量 / 自动测量时自动继承本机出厂默认标定", FontSize = 11, Margin = new Thickness(0, 2, 0, 4) };
    private readonly CheckBox _autoSwitchLensCal = new() { Content = "切换广视野 / 高精度镜头模式时自动切换对应出厂标定", FontSize = 11, Margin = new Thickness(0, 0, 0, 6) };
    private readonly TextBox _wideCalBox = new() { IsReadOnly = true, Height = 24, FontSize = 11, Margin = new Thickness(0, 0, 6, 0) };
    private readonly TextBox _highCalBox = new() { IsReadOnly = true, Height = 24, FontSize = 11, Margin = new Thickness(0, 0, 6, 0) };
    private string _pendingWideCalPath = "";
    private string _pendingHighCalPath = "";
    private bool _wideCalModified, _highCalModified;

    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Hex("#B42318"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _commSummary = new() { FontSize = 11, Foreground = Hex("#303842"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    public LocalSettings Settings { get; private set; }

    private sealed record Choice<T>(T Value, string Label);
    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public OptionsWindow(string? settingsPath = null)
    {
        _settingsPath = settingsPath; Settings = LocalSettingsStore.Load(settingsPath);
        Title = "选项设定"; Width = 710; Height = 620; MinWidth = 650; MinHeight = 560; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Icon = AppTheme.WindowIconImage;

        var outer = new DockPanel { Background = Hex("#E3E6EA") }; Content = outer;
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
                    new TextBlock { Text = "选项设定", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
                    new TextBlock { Text = "本机输出 / 显示小数位数 / 报告默认抬头 / 系统信息", FontSize = 11, Foreground = Hex("#A4AEBC"), Margin = new Thickness(12, 1, 0, 0) }
                }
            }
        };
        DockPanel.SetDock(topBar, Dock.Top); outer.Children.Add(topBar);

        var footer = new Border { Background = Hex("#DFE3E8"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 7, 12, 7) };
        var footerDock = new DockPanel();
        var resetDefaultsBtn = new Button
        {
            Content = UiStrings.L("恢复系统默认值", "Restore Defaults"),
            Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(0, 0, 10, 0)
        };
        resetDefaultsBtn.Click += RestoreDefaultsClick;
        DockPanel.SetDock(resetDefaultsBtn, Dock.Left); footerDock.Children.Add(resetDefaultsBtn);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(new Button { Content = "取消", IsCancel = true, Padding = new Thickness(16, 5, 16, 5) });
        var save = new Button { Content = "确定", IsDefault = true, Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(18, 5, 18, 5) };
        save.Click += Save; buttons.Children.Add(save);
        DockPanel.SetDock(buttons, Dock.Right); footerDock.Children.Add(buttons);
        footerDock.Children.Add(_status);
        footer.Child = footerDock; DockPanel.SetDock(footer, Dock.Bottom); outer.Children.Add(footer);

        var tabs = _tabs; outer.Children.Add(tabs);

        // ===== Tab 1: 相关输出 · 本机存储 =====
        var outTab = new StackPanel { Margin = new Thickness(8) };
        var dirGroup = new GroupBox { Header = "数据输出目录（本机绝对路径）", Margin = new Thickness(0, 0, 0, 8) };
        var dirStack = new StackPanel();
        var dirRow = new Grid(); dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dirRow.Children.Add(_directory);
        var browse = new Button { Content = "参照…", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0) }; browse.Click += Browse;
        Grid.SetColumn(browse, 1); dirRow.Children.Add(browse);
        dirStack.Children.Add(dirRow);
        dirStack.Children.Add(new TextBlock { Text = "仅在保存选项时验证目录可写，不会采图或执行测量。", FontSize = 10.5, Foreground = Hex("#5B6573"), Margin = new Thickness(0, 4, 0, 0) });
        dirGroup.Content = dirStack; outTab.Children.Add(dirGroup);

        var fmtGroup = new GroupBox { Header = "自动记录与 CSV 格式", Margin = new Thickness(0, 0, 0, 8) };
        var fmtStack = new StackPanel();
        fmtStack.Children.Add(_csv); fmtStack.Children.Add(_json); fmtStack.Children.Add(_snapshot); fmtStack.Children.Add(_confirmSave);
        var delimRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 2) };
        delimRow.Children.Add(new TextBlock { Text = "CSV 分隔符：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5, Foreground = Hex("#303842"), Margin = new Thickness(0, 0, 6, 0) });
        _delimiter.ItemsSource = new Choice<string>[]
        {
            new(",", UiStrings.L("逗号 (,) — 标准 CSV", "Comma (,) — Standard CSV")),
            new("\t", UiStrings.L("制表符 (Tab) — TSV", "Tab (\\t) — TSV")),
            new(";", UiStrings.L("分号 (;) — 欧式 Excel", "Semicolon (;) — EU Excel"))
        };
        delimRow.Children.Add(_delimiter);
        fmtStack.Children.Add(delimRow);

        // Collapsible advanced CSV output item settings
        var advStack = new StackPanel { Margin = new Thickness(4, 6, 4, 2) };
        var patGrid = new Grid { Margin = new Thickness(0, 0, 0, 3) };
        patGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        patGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var patLbl = new TextBlock
        {
            Text = UiStrings.L("CSV 文件命名模板：", "CSV File Name Pattern:"),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 11,
            Foreground = Hex("#303842"),
            Margin = new Thickness(0, 0, 6, 0)
        };
        Grid.SetColumn(patLbl, 0); patGrid.Children.Add(patLbl);
        Grid.SetColumn(_csvPatternBox, 1); patGrid.Children.Add(_csvPatternBox);
        advStack.Children.Add(patGrid);
        advStack.Children.Add(new TextBlock
        {
            Text = UiStrings.L("可用占位符：{Program} {Date} {Time} {Lot} {Serial}", "Placeholders: {Program} {Date} {Time} {Lot} {Serial}"),
            FontSize = 10,
            Foreground = Hex("#5B6573"),
            Margin = new Thickness(0, 0, 0, 7)
        });

        var colHdrDock = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var selectAllColsBtn = new Button
        {
            Content = UiStrings.L("全选", "All"),
            Padding = new Thickness(7, 1, 7, 1),
            FontSize = 10.5
        };
        selectAllColsBtn.Click += (_, _) => { foreach (var (_, _, cb) in _csvColumnChecks) cb.IsChecked = true; };
        DockPanel.SetDock(selectAllColsBtn, Dock.Right);
        colHdrDock.Children.Add(selectAllColsBtn);
        colHdrDock.Children.Add(new TextBlock
        {
            Text = UiStrings.L("CSV 导出字段（全部勾选时默认输出全部列）：", "CSV Export Fields (all checked = default all columns):"),
            FontSize = 11,
            Foreground = Hex("#303842"),
            VerticalAlignment = VerticalAlignment.Center
        });
        advStack.Children.Add(colHdrDock);

        var colWrap = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
        var colDefs = new (string Key, string Zh, string En)[]
        {
            ("Name", "项目名称", "Item Name"),
            ("Value", "测量值", "Measured Value"),
            ("Unit", "单位", "Unit"),
            ("Nominal", "设计值", "Nominal"),
            ("Lower", "下限", "Lower Limit"),
            ("Upper", "上限", "Upper Limit"),
            ("Verdict", "判定", "Verdict"),
            ("DatumXY", "基准坐标 X/Y", "Datum X/Y"),
            ("Method", "评定方法", "Evaluation Method")
        };
        foreach (var (key, zh, en) in colDefs)
        {
            var cb = new CheckBox
            {
                Content = UiStrings.L(zh, en),
                FontSize = 11,
                Margin = new Thickness(0, 2, 8, 2),
                IsChecked = true
            };
            _csvColumnChecks.Add((key, zh, cb));
            colWrap.Children.Add(cb);
        }
        advStack.Children.Add(colWrap);

        var advExpander = new Expander
        {
            Header = UiStrings.L("输出项高级设定", "Advanced Output Options"),
            IsExpanded = false,
            Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(6, 4, 6, 4),
            BorderBrush = Hex("#CBD5E1"),
            BorderThickness = new Thickness(1),
            Background = Hex("#F8FAFC"),
            FontSize = 11.5,
            Content = advStack
        };
        fmtStack.Children.Add(advExpander);
        fmtGroup.Content = fmtStack; outTab.Children.Add(fmtGroup);

        var metaGroup = new GroupBox { Header = "报告与连续测量默认信息", Margin = new Thickness(0, 0, 0, 8) };
        var metaGrid = new Grid();
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition());
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition());
        var c1 = new StackPanel(); c1.Children.Add(new TextBlock { Text = "默认公司 / 部门抬头（显示于报告页眉）", FontSize = 10.5, Foreground = Hex("#4B5563"), Margin = new Thickness(0, 0, 0, 3) }); c1.Children.Add(_company);
        var c2 = new StackPanel(); c2.Children.Add(new TextBlock { Text = "默认担当者姓名（进入连续测量时自动填入）", FontSize = 10.5, Foreground = Hex("#4B5563"), Margin = new Thickness(0, 0, 0, 3) }); c2.Children.Add(_operator);
        metaGrid.Children.Add(c1); Grid.SetColumn(c2, 2); metaGrid.Children.Add(c2);
        metaGroup.Content = metaGrid; outTab.Children.Add(metaGroup);

        // instrument layout spec: External Communication Settings entry inside Output & Communication tab
        var commGroup = new GroupBox { Header = "外部工业通信接口（TCP / Modbus-TCP / HTTP）", Margin = new Thickness(0) };
        var commDock = new DockPanel { Margin = new Thickness(2, 2, 2, 2) };
        var commBtn = new Button { Content = "工业通信设定…", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0) };
        commBtn.Click += OpenCommunicationSettingsClick;
        DockPanel.SetDock(commBtn, Dock.Right);
        commDock.Children.Add(commBtn);
        commDock.Children.Add(_commSummary);
        commGroup.Content = commDock;
        outTab.Children.Add(commGroup);

        tabs.Items.Add(new TabItem { Header = "相关输出 · 通信", Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = outTab } });

        // ===== Tab 2: 显示详细设定 (instrument layout spec) =====
        var dispTab = new StackPanel { Margin = new Thickness(8) };
        var decGroup = new GroupBox { Header = "显示小数位数与语言设定", Margin = new Thickness(0, 0, 0, 10) };
        var decGrid = new Grid { Margin = new Thickness(4) };
        decGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
        decGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        decGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
        decGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
        decGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
        _lenDec.ItemsSource = new Choice<int>[]
        {
            new(1, UiStrings.L("1 位（0.0）", "1 decimal (0.0)")),
            new(2, UiStrings.L("2 位（0.00）", "2 decimals (0.00)")),
            new(3, UiStrings.L("3 位（0.000）", "3 decimals (0.000)")),
            new(4, UiStrings.L("4 位（0.0000）", "4 decimals (0.0000)"))
        };
        _angDec.ItemsSource = new Choice<int>[]
        {
            new(1, UiStrings.L("1 位（0.0°）", "1 decimal (0.0°)")),
            new(2, UiStrings.L("2 位（0.00°）", "2 decimals (0.00°)")),
            new(3, UiStrings.L("3 位（0.000°）", "3 decimals (0.000°)"))
        };
        _language.ItemsSource = UiStrings.AvailableLanguages
            .Select(pack => new Choice<string>(pack.Code, pack.DisplayName))
            .ToArray();
        var l1 = new TextBlock { Text = "长度 / 坐标小数位数：", VerticalAlignment = VerticalAlignment.Center };
        var l2 = new TextBlock { Text = "角度小数位数：", VerticalAlignment = VerticalAlignment.Center };
        var l3 = new TextBlock { Text = "界面语言 (Language)：", VerticalAlignment = VerticalAlignment.Center };
        Grid.SetRow(l1, 0); Grid.SetColumn(l1, 0); decGrid.Children.Add(l1);
        _lenDec.HorizontalAlignment = HorizontalAlignment.Left; _lenDec.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetRow(_lenDec, 0); Grid.SetColumn(_lenDec, 1); decGrid.Children.Add(_lenDec);
        Grid.SetRow(l2, 1); Grid.SetColumn(l2, 0); decGrid.Children.Add(l2);
        _angDec.HorizontalAlignment = HorizontalAlignment.Left; _angDec.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetRow(_angDec, 1); Grid.SetColumn(_angDec, 1); decGrid.Children.Add(_angDec);
        Grid.SetRow(l3, 2); Grid.SetColumn(l3, 0); decGrid.Children.Add(l3);
        _language.HorizontalAlignment = HorizontalAlignment.Left; _language.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetRow(_language, 2); Grid.SetColumn(_language, 1); decGrid.Children.Add(_language);
        decGroup.Content = decGrid; dispTab.Children.Add(decGroup);

        var uiGroup = new GroupBox { Header = "连续测量画面与提示设定", Margin = new Thickness(0) };
        var uiStack = new StackPanel { Margin = new Thickness(4) };
        uiStack.Children.Add(_showTolBar);
        uiStack.Children.Add(_enlargedOled);
        uiStack.Children.Add(_beepOnNg);
        uiStack.Children.Add(new TextBlock { Text = "说明：显示位数仅影响画面展示与表格文本格式；CSV/JSON 与统计计算始终保留完整双精度浮点值，不损失精度。", TextWrapping = TextWrapping.Wrap, FontSize = 10.5, Foreground = Hex("#5B6573"), Margin = new Thickness(0, 8, 0, 0) });
        uiGroup.Content = uiStack; dispTab.Children.Add(uiGroup);
        tabs.Items.Add(new TabItem { Header = "显示详细设定", Content = dispTab });

        // ===== Tab 3: 品牌标识定制 =====
        var themeTab = new StackPanel { Margin = new Thickness(8) };
        var brandGroup = new GroupBox { Header = "自有品牌标识定制（修改后实时更新主菜单与标题栏）", Margin = new Thickness(0) };
        var bGrid = new Grid { Margin = new Thickness(4) };
        bGrid.ColumnDefinitions.Add(new ColumnDefinition());
        bGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        bGrid.ColumnDefinitions.Add(new ColumnDefinition());
        bGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void AddBrandCell(int r, int c, string lbl, Control ctrl)
        {
            var p = new StackPanel { Margin = new Thickness(0, r == 0 ? 0 : 6, 0, 0) };
            p.Children.Add(new TextBlock { Text = lbl, FontSize = 10.5, Foreground = Hex("#4B5563"), Margin = new Thickness(0, 0, 0, 2) });
            p.Children.Add(ctrl);
            Grid.SetRow(p, r); Grid.SetColumn(p, c); bGrid.Children.Add(p);
        }
        AddBrandCell(0, 0, "顶部主品牌英文标识（默认 FLASH MEASURE）", _brandNameBox);
        AddBrandCell(0, 2, "软件中文主标题（默认 闪测工作台）", _brandZhBox);
        AddBrandCell(1, 0, "主菜单系列代号（默认 FM）", _brandSeriesBox);
        AddBrandCell(1, 2, "系统定位副标题（默认 二维图像尺寸测量系统）", _brandSubBox);
        brandGroup.Content = bGrid; themeTab.Children.Add(brandGroup);
        tabs.Items.Add(new TabItem { Header = "品牌标识", Content = themeTab });

        // ===== Tab 4: 备份还原与快捷键 =====
        var sysTab = new StackPanel { Margin = new Thickness(8) };
        var verGroup = new GroupBox { Header = "系统版本与配置备份还原", Margin = new Thickness(0, 0, 0, 8) };
        var verStack = new StackPanel { Margin = new Thickness(4) };
        verStack.Children.Add(new TextBlock
        {
            Text = UiStrings.CurrentLanguage != "zh-CN"
                ? $"Series: {AppTheme.BrandSeriesCode} Series ({AppTheme.BrandName})   |   Version: {CommercialRuntime.ProductVersion}"
                : $"产品系列：{AppTheme.BrandSeriesCode} Series（{AppTheme.BrandChineseTitle}）   |   版本：{CommercialRuntime.ProductVersion}",
            FontSize = 11.5, FontWeight = FontWeights.SemiBold
        });
        verStack.Children.Add(new TextBlock
        {
            Text = UiStrings.L("本机配置文件：", "Config File: ") + (settingsPath ?? LocalSettingsStore.DefaultPath),
            FontSize = 10.5, Foreground = Hex("#5B6573"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 6)
        });
        var machRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 8) };
        machRow.Children.Add(new TextBlock
        {
            Text = UiStrings.L("机体识别名称：", "Machine ID:"),
            FontSize = 11.5,
            Foreground = Hex("#303842"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        });
        machRow.Children.Add(_machineIdBox);
        machRow.Children.Add(new TextBlock
        {
            Text = UiStrings.L("用于统计筛选与检验报告标识（默认 FM-01）", "Used for statistics filter & reports (default FM-01)"),
            FontSize = 10.5,
            Foreground = Hex("#5B6573"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        });
        verStack.Children.Add(machRow);
        var bakRow = new StackPanel { Orientation = Orientation.Horizontal };
        var exportBak = new Button { Content = "导出配置与程序备份 (.zip)…", Padding = new Thickness(10, 4, 10, 4), FontSize = 11 };
        exportBak.Click += ExportBackupClick;
        var importBak = new Button { Content = "从备份包导入还原 (.zip)…", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(6, 0, 0, 0), FontSize = 11 };
        importBak.Click += ImportBackupClick;
        bakRow.Children.Add(exportBak); bakRow.Children.Add(importBak);
        verStack.Children.Add(bakRow);
        verGroup.Content = verStack; sysTab.Children.Add(verGroup);

        var calGroup = new GroupBox { Header = "本机出厂默认标定（设备级 · 按镜头倍率区分）", Margin = new Thickness(0, 0, 0, 8) };
        var calStack = new StackPanel { Margin = new Thickness(4) };
        calStack.Children.Add(_autoApplyCal);
        calStack.Children.Add(_autoSwitchLensCal);
        calStack.Children.Add(BuildMachineCalRow("广视野模式 (.fmcal)：", _wideCalBox, FlashMeasure.Core.Hardware.OpticalLensMode.WideField));
        calStack.Children.Add(BuildMachineCalRow("高精度模式 (.fmcal)：", _highCalBox, FlashMeasure.Core.Hardware.OpticalLensMode.HighPrecision));
        calStack.Children.Add(new TextBlock
        {
            Text = UiStrings.L(
                "说明：设定后所有新建测量程序、单品测量及自动测量将默认自动载入对应出厂标定并直接输出 mm；导出配置备份 (.zip) 时会自动一并打包。",
                "Note: Once configured, all new programs, Single Run, and Auto Measurement automatically inherit the machine calibration in mm, and backup (.zip) exports include it."),
            FontSize = 10.5, Foreground = Hex("#5B6573"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0)
        });
        calGroup.Content = calStack; sysTab.Children.Add(calGroup);

        var keyGroup = new GroupBox { Header = "常用快捷键速查", Margin = new Thickness(0) };
        var keyText = new TextBlock
        {
            FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"), FontSize = 11, LineHeight = 19, Margin = new Thickness(6, 4, 6, 4),
            Text = UiStrings.IsEnglish
                ? "F5             Measure / Advance to next part in continuous mode\n" +
                  "Ctrl + N/O/S   New / Open / Save measurement program\n" +
                  "Ctrl + Z / Y   Undo / Redo setup edits (up to 40 steps)\n" +
                  "Ctrl + C/V/D   Copy / Paste / Duplicate selected item\n" +
                  "Delete         Delete selected item (with cascade cleanup)\n" +
                  "Shift          45° ortho line lock while drawing\n" +
                  "Home / M       Fit image to window (or middle dbl-click) / 4× Loupe\n" +
                  "Esc / R-Click  Cancel active tool or undo last 3-pt / 2-pt vertex\n" +
                  "Drag & Drop    Drop images or .fmprog files onto window to open"
                : "F5             执行测量 / 连续测量进入下一步\n" +
                  "Ctrl + N / O/S 新建 / 打开 / 保存测量设定程序\n" +
                  "Ctrl + Z / Y   撤销 / 重做设定修改（最多 40 步）\n" +
                  "Ctrl + C / V/D 复制 / 粘贴 / 创建副本\n" +
                  "Delete         删除选中项目（支持级联与辅助线清理）\n" +
                  "Shift          画线时锁定 45° 正交方向\n" +
                  "Home / M       图像适应窗口（或中键双击）/ 4× 放大镜\n" +
                  "Esc / 右键     取消当前工具或撤回 3 点/2 点上一点\n" +
                  "拖放文件       直接将图像或 .fmprog 拖入窗口打开"
        };
        keyGroup.Content = keyText; sysTab.Children.Add(keyGroup);
        tabs.Items.Add(new TabItem { Header = "备份与快捷键", Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sysTab } });

        LoadFieldsFromSettings(Settings);
    }

    private void LoadFieldsFromSettings(LocalSettings s)
    {
        _directory.Text = s.DataDirectory;
        _csv.IsChecked = s.AutoSaveCsv;
        _json.IsChecked = s.AutoSaveJson;
        _snapshot.IsChecked = s.AutoSaveSnapshotImage;
        _confirmSave.IsChecked = s.ConfirmBeforeSave;
        _delimiter.SelectedValue = s.CsvDelimiter;
        _csvPatternBox.Text = string.IsNullOrWhiteSpace(s.CsvFileNamePattern) ? "{Program}_{Date}_{Time}" : s.CsvFileNamePattern;
        var savedCols = s.CsvExportColumns ?? [];
        var allSelected = savedCols.Count == 0;
        static bool MatchesColKey(string saved, string key, string zh)
        {
            if (string.Equals(saved, key, StringComparison.OrdinalIgnoreCase) || string.Equals(saved, zh, StringComparison.OrdinalIgnoreCase)) return true;
            return key switch
            {
                "Lower" => string.Equals(saved, "LowerLimit", StringComparison.OrdinalIgnoreCase),
                "Upper" => string.Equals(saved, "UpperLimit", StringComparison.OrdinalIgnoreCase),
                "Method" => string.Equals(saved, "EvaluationMethod", StringComparison.OrdinalIgnoreCase),
                _ => false
            };
        }
        foreach (var (key, zh, cb) in _csvColumnChecks)
            cb.IsChecked = allSelected || savedCols.Any(c => MatchesColKey(c, key, zh));
        _company.Text = s.DefaultCompanyName;
        _operator.Text = s.DefaultOperatorName;
        _machineIdBox.Text = string.IsNullOrWhiteSpace(s.MachineId) ? "FM-01" : s.MachineId;
        _lenDec.SelectedValue = s.LengthDecimals;
        _angDec.SelectedValue = s.AngleDecimals;
        _language.SelectedValue = s.UiLanguage;
        _brandNameBox.Text = s.BrandName;
        _brandZhBox.Text = s.BrandChineseTitle;
        _brandSeriesBox.Text = s.BrandSeriesCode;
        _brandSubBox.Text = s.BrandSubtitle;
        _showTolBar.IsChecked = s.ShowToleranceBar;
        _enlargedOled.IsChecked = s.DefaultEnlargedOled;
        _beepOnNg.IsChecked = s.BeepOnNg;
        var defCal = s.DefaultCalibration ?? new();
        _autoApplyCal.IsChecked = defCal.AutoApplyOnNew;
        _autoSwitchLensCal.IsChecked = defCal.AutoSwitchWithLensMode;
        _pendingWideCalPath = defCal.WideFieldCalibrationPath ?? "";
        _pendingHighCalPath = defCal.HighPrecisionCalibrationPath ?? "";
        _wideCalModified = false;
        _highCalModified = false;
        _wideCalBox.Text = MachineCalibrationStore.DescribeSlot(s, FlashMeasure.Core.Hardware.OpticalLensMode.WideField);
        _highCalBox.Text = MachineCalibrationStore.DescribeSlot(s, FlashMeasure.Core.Hardware.OpticalLensMode.HighPrecision);
        RefreshCommSummary();
    }

    private Grid BuildMachineCalRow(string label, TextBox box, FlashMeasure.Core.Hardware.OpticalLensMode mode)
    {
        var g = new Grid { Margin = new Thickness(0, 2, 0, 3) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var lbl = new TextBlock { Text = label, FontSize = 11, Foreground = Hex("#303842"), VerticalAlignment = VerticalAlignment.Center };
        var pickBtn = new Button { Content = UiStrings.L("选择…", "Browse…"), Padding = new Thickness(9, 2, 9, 2), FontSize = 11, Margin = new Thickness(0, 0, 4, 0) };
        pickBtn.Click += (_, _) => BrowseMachineCal(mode, box);
        var clearBtn = new Button { Content = UiStrings.L("清除", "Clear"), Padding = new Thickness(8, 2, 8, 2), FontSize = 11 };
        clearBtn.Click += (_, _) =>
        {
            if (mode == FlashMeasure.Core.Hardware.OpticalLensMode.HighPrecision)
            {
                _pendingHighCalPath = "";
                _highCalModified = true;
            }
            else
            {
                _pendingWideCalPath = "";
                _wideCalModified = true;
            }
            box.Text = "未配置（保存后清除）";
        };

        Grid.SetColumn(lbl, 0); g.Children.Add(lbl);
        Grid.SetColumn(box, 1); g.Children.Add(box);
        Grid.SetColumn(pickBtn, 2); g.Children.Add(pickBtn);
        Grid.SetColumn(clearBtn, 3); g.Children.Add(clearBtn);
        return g;
    }

    private void BrowseMachineCal(FlashMeasure.Core.Hardware.OpticalLensMode mode, TextBox box)
    {
        var d = new OpenFileDialog
        {
            Title = $"选择{MachineCalibrationStore.ModeLabel(mode)}出厂默认标定文件 (.fmcal)",
            Filter = "标定文件|*.fmcal;*.json|所有文件|*.*",
            InitialDirectory = Directory.Exists(_directory.Text) ? _directory.Text : LocalSettingsStore.Load(_settingsPath).DataDirectory
        };
        if (d.ShowDialog(this) != true) return;
        try
        {
            var cal = ProgramStorage.LoadCalibration(d.FileName);
            if (string.IsNullOrWhiteSpace(cal.Method) || cal.Method == "none")
                throw new InvalidDataException("所选文件为未标定状态，不能作为出厂默认标定。");
            if (mode == FlashMeasure.Core.Hardware.OpticalLensMode.HighPrecision)
            {
                _pendingHighCalPath = d.FileName;
                _highCalModified = true;
            }
            else
            {
                _pendingWideCalPath = d.FileName;
                _wideCalModified = true;
            }
            box.Text = $"待保存：{Path.GetFileName(d.FileName)} · {cal.Unit}（{cal.Method}）";
            _status.Foreground = Hex("#14704E");
            _status.Text = $"已选择{MachineCalibrationStore.ModeLabel(mode)}出厂标定文件，点击「确定」后生效。";
        }
        catch (Exception ex)
        {
            _status.Foreground = Hex("#B42318");
            _status.Text = "标定文件无效：" + ex.Message;
        }
    }

    private void RefreshCommSummary()
    {
        var c = Settings.Communication ?? new FlashMeasure.Core.Communication.CommunicationSettings();
        var parts = new List<string>();
        if (c.TcpEnabled) parts.Add($"TCP:{c.TcpPort}");
        if (c.ModbusEnabled) parts.Add($"Modbus:{c.ModbusPort}");
        if (c.HttpEnabled) parts.Add($"HTTP:{c.HttpPort}");
        var endpoints = parts.Count > 0 ? string.Join(" · ", parts) : UiStrings.L("全部关闭", "All Off");
        var autoTag = c.AutoStart ? UiStrings.L("随工作台自启", "Auto-Start") : UiStrings.L("手动启动", "Manual");
        _commSummary.Text = $"{c.BindAddress}  |  {endpoints}  ({autoTag})";
    }

    private sealed class StandaloneCommHost : FlashMeasure.Core.Communication.ICommunicationHost
    {
        public Task<FlashMeasure.Core.Communication.RemoteStatusSnapshot> GetStatusAsync() =>
            Task.FromResult(new FlashMeasure.Core.Communication.RemoteStatusSnapshot { Ready = true, Mode = "options", ProgramName = "MainMenu" });
        public Task<FlashMeasure.Core.Communication.RemoteCommandOutcome> LoadProgramAsync(string q, int? slot = null) =>
            Task.FromResult(FlashMeasure.Core.Communication.RemoteCommandOutcome.Fail(10, "Open workspace to switch programs."));
        public Task<FlashMeasure.Core.Communication.RemoteCommandOutcome> TriggerMeasureAsync(string? img = null, bool cam = false) =>
            Task.FromResult(FlashMeasure.Core.Communication.RemoteCommandOutcome.Fail(10, "Open workspace to measure."));
        public Task<FlashMeasure.Core.Communication.RemoteCommandOutcome> SetMetadataAsync(string? lot = null, string? serial = null, string? op = null) =>
            Task.FromResult(FlashMeasure.Core.Communication.RemoteCommandOutcome.Ok("OK"));
        public Task<FlashMeasure.Core.Communication.RemoteCommandOutcome> SaveAnnotatedImageAsync(string outputPath) =>
            Task.FromResult(FlashMeasure.Core.Communication.RemoteCommandOutcome.Fail(10, "No active run."));
        public Task<byte[]?> GetLatestAnnotatedPngAsync() => Task.FromResult<byte[]?>(null);
        public Task<FlashMeasure.Core.Communication.RemoteCommandOutcome> ResetCountersAsync() =>
            Task.FromResult(FlashMeasure.Core.Communication.RemoteCommandOutcome.Ok("OK"));
        public Task<IReadOnlyList<string>> ListLocalProgramsAsync() => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private void OpenCommunicationSettingsClick(object sender, RoutedEventArgs e)
    {
        using var tempSvc = new FlashMeasure.Core.Communication.IndustrialCommService(new StandaloneCommHost());
        tempSvc.UpdateSettings((Settings.Communication ?? new()).Clone(), restartIfRunning: false);
        var dlg = new CommunicationSettingsWindow(tempSvc, _directory.Text.Trim(), isConfigOnly: true) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            Settings.Communication = dlg.ResultSettings.Clone();
            RefreshCommSummary();
            _status.Foreground = Hex("#14704E");
            _status.Text = UiStrings.T("comm.status.saved");
        }
    }

    public void SelectTabForVerification(int index) { if (index >= 0 && index < _tabs.Items.Count) _tabs.SelectedIndex = index; }

    public void SetThemeAndBrandForVerification(string themeKey, string? brandName = null, string? brandZh = null, string? seriesCode = null)
    {
        if (brandName is not null) _brandNameBox.Text = brandName;
        if (brandZh is not null) _brandZhBox.Text = brandZh;
        if (seriesCode is not null) _brandSeriesBox.Text = seriesCode;
    }

    public void SetPreferencesForVerification(int lengthDecimals, string delimiter, string company, string op, bool showTolBar = true)
    {
        _lenDec.SelectedValue = lengthDecimals;
        _delimiter.SelectedValue = delimiter;
        _company.Text = company;
        _operator.Text = op;
        _showTolBar.IsChecked = showTolBar;
    }

    public void SetSoftwareOptionsForVerification(bool confirmBeforeSave, string uiLanguage, string? dataDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(dataDirectory)) _directory.Text = dataDirectory;
        _confirmSave.IsChecked = confirmBeforeSave;
        _language.SelectedValue = uiLanguage;
    }

    public void SaveForVerification()
    {
        var candidate = LocalSettingsStore.Load(_settingsPath);
        ApplyTo(candidate);
        LocalSettingsStore.ProbeOutputDirectory(candidate.DataDirectory);
        LocalSettingsStore.Save(candidate, _settingsPath);
        if (_wideCalModified)
        {
            if (string.IsNullOrWhiteSpace(_pendingWideCalPath))
                MachineCalibrationStore.ClearMachineDefault(candidate, FlashMeasure.Core.Hardware.OpticalLensMode.WideField, _settingsPath);
            else if (File.Exists(_pendingWideCalPath))
                MachineCalibrationStore.ImportFileAsMachineDefault(candidate, FlashMeasure.Core.Hardware.OpticalLensMode.WideField, _pendingWideCalPath, _settingsPath);
            _wideCalModified = false;
        }
        if (_highCalModified)
        {
            if (string.IsNullOrWhiteSpace(_pendingHighCalPath))
                MachineCalibrationStore.ClearMachineDefault(candidate, FlashMeasure.Core.Hardware.OpticalLensMode.HighPrecision, _settingsPath);
            else if (File.Exists(_pendingHighCalPath))
                MachineCalibrationStore.ImportFileAsMachineDefault(candidate, FlashMeasure.Core.Hardware.OpticalLensMode.HighPrecision, _pendingHighCalPath, _settingsPath);
            _highCalModified = false;
        }
        Settings = LocalSettingsStore.Load(_settingsPath);
        UiStrings.CurrentLanguage = Settings.UiLanguage;
        AppTheme.ApplyFromSettings(Settings);
    }

    public void ResetDefaultsForVerification()
    {
        var def = new LocalSettings();
        _csv.IsChecked = def.AutoSaveCsv;
        _json.IsChecked = def.AutoSaveJson;
        _snapshot.IsChecked = def.AutoSaveSnapshotImage;
        _confirmSave.IsChecked = def.ConfirmBeforeSave;
        _delimiter.SelectedValue = def.CsvDelimiter;
        _csvPatternBox.Text = def.CsvFileNamePattern;
        foreach (var (_, _, cb) in _csvColumnChecks) cb.IsChecked = true;
        _company.Text = def.DefaultCompanyName;
        _operator.Text = def.DefaultOperatorName;
        _machineIdBox.Text = def.MachineId;
        _lenDec.SelectedValue = def.LengthDecimals;
        _angDec.SelectedValue = def.AngleDecimals;
        _language.SelectedValue = def.UiLanguage;
        _brandNameBox.Text = def.BrandName;
        _brandZhBox.Text = def.BrandChineseTitle;
        _brandSeriesBox.Text = def.BrandSeriesCode;
        _brandSubBox.Text = def.BrandSubtitle;
        _showTolBar.IsChecked = def.ShowToleranceBar;
        _enlargedOled.IsChecked = def.DefaultEnlargedOled;
        _beepOnNg.IsChecked = def.BeepOnNg;
        _status.Foreground = Hex("#14704E");
        _status.Text = UiStrings.L("已恢复系统默认值（点击「确定」后保存；操作保护与数据目录保持不变）。", "Defaults restored (click OK to save; protection & data directory preserved).");
    }

    private void RestoreDefaultsClick(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            this,
            UiStrings.L(
                "确定要将输出格式、CSV 字段、小数位数、界面显示及机体标识恢复为系统默认值吗？\n\n（不会清除操作保护密码、用户账号、本机出厂标定或数据输出目录。）",
                "Restore output format, CSV fields, decimals, display options, and machine ID to system defaults?\n\n(Access protection, user accounts, factory calibration, and data directory will NOT be cleared.)"),
            UiStrings.L("恢复系统默认值", "Restore Defaults"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        ResetDefaultsForVerification();
    }

    private List<string> CollectCsvExportColumns()
    {
        var checkedKeys = _csvColumnChecks.Where(c => c.Box.IsChecked == true).Select(c => c.Key).ToList();
        if (checkedKeys.Count == 0)
            throw new FormatException(UiStrings.L("至少须勾选 1 个 CSV 输出列。", "Please select at least 1 CSV export column."));
        return checkedKeys.Count == _csvColumnChecks.Count ? [] : checkedKeys;
    }

    private void ApplyTo(LocalSettings candidate)
    {
        candidate.DataDirectory = LocalSettingsStore.NormalizeLocalPath(_directory.Text.Trim(), "数据目录");
        candidate.AutoSaveCsv = _csv.IsChecked == true;
        candidate.AutoSaveJson = _json.IsChecked == true;
        candidate.AutoSaveSnapshotImage = _snapshot.IsChecked == true;
        candidate.ConfirmBeforeSave = _confirmSave.IsChecked == true;
        candidate.CsvDelimiter = _delimiter.SelectedValue as string ?? ",";
        candidate.CsvFileNamePattern = string.IsNullOrWhiteSpace(_csvPatternBox.Text) ? "{Program}_{Date}_{Time}" : _csvPatternBox.Text.Trim();
        candidate.CsvExportColumns = CollectCsvExportColumns();
        candidate.MachineId = string.IsNullOrWhiteSpace(_machineIdBox.Text) ? "FM-01" : _machineIdBox.Text.Trim();
        candidate.DefaultCompanyName = _company.Text.Trim();
        candidate.DefaultOperatorName = _operator.Text.Trim();
        candidate.LengthDecimals = _lenDec.SelectedValue is int ld ? ld : 3;
        candidate.AngleDecimals = _angDec.SelectedValue is int ad ? ad : 2;
        candidate.UiLanguage = _language.SelectedValue as string ?? "zh-CN";
        candidate.UiTheme = string.IsNullOrWhiteSpace(Settings.UiTheme) ? "industrial-classic" : Settings.UiTheme;
        candidate.BrandName = string.IsNullOrWhiteSpace(_brandNameBox.Text) ? "FLASH MEASURE" : _brandNameBox.Text.Trim();
        candidate.BrandChineseTitle = string.IsNullOrWhiteSpace(_brandZhBox.Text) ? "闪测工作台" : _brandZhBox.Text.Trim();
        candidate.BrandSeriesCode = string.IsNullOrWhiteSpace(_brandSeriesBox.Text) ? "FM" : _brandSeriesBox.Text.Trim();
        candidate.BrandSubtitle = string.IsNullOrWhiteSpace(_brandSubBox.Text) ? "二维图像尺寸测量系统" : _brandSubBox.Text.Trim();
        candidate.ShowToleranceBar = _showTolBar.IsChecked == true;
        candidate.DefaultEnlargedOled = _enlargedOled.IsChecked == true;
        candidate.BeepOnNg = _beepOnNg.IsChecked == true;
        candidate.Communication = (Settings.Communication ?? new()).Clone();
        candidate.DefaultCalibration ??= new();
        candidate.DefaultCalibration.AutoApplyOnNew = _autoApplyCal.IsChecked == true;
        candidate.DefaultCalibration.AutoSwitchWithLensMode = _autoSwitchLensCal.IsChecked == true;
    }

    private void ExportBackupClick(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { Title = "导出系统配置与程序备份包", Filter = "备份压缩包|*.zip", FileName = $"FlashMeasure-Backup-{DateTime.Now:yyyyMMdd-HHmm}.zip" };
        if (d.ShowDialog(this) != true) return;
        try
        {
            var n = SettingsBackupService.ExportBackupZip(_settingsPath ?? LocalSettingsStore.DefaultPath, _directory.Text.Trim(), d.FileName);
            _status.Foreground = Hex("#14704E");
            _status.Text = $"备份完成：已打包 {n} 个配置与程序文件 → {Path.GetFileName(d.FileName)}";
        }
        catch (Exception ex) { _status.Foreground = Hex("#B42318"); _status.Text = "备份失败：" + ex.Message; }
    }

    private void ImportBackupClick(object sender, RoutedEventArgs e)
    {
        if (!AccessGuard.EnsureAdminAccess(this, _settingsPath))
        {
            _status.Foreground = Hex("#B42318");
            _status.Text = UiStrings.L("还原系统备份需要管理员 (Admin) 权限。", "Administrator (Admin) permission is required to restore system backups.");
            return;
        }
        var d = new OpenFileDialog { Title = "选择系统配置与程序备份包", Filter = "备份压缩包|*.zip" };
        if (d.ShowDialog(this) != true) return;
        var confirm = MessageBox.Show(
            this,
            UiStrings.L(
                "即将从备份包覆盖当前本机数据目录中的测量程序、出厂标定及一般配置选项。\n\n为确保合规安全，本机操作保护密码、多角色账号与操作审计日志不会被备份包覆盖。\n\n确认继续还原？",
                "This will overwrite programs, calibration files, and general options in your local data folder.\n\nSecurity policy, user accounts, and audit logs remain protected and will NOT be overwritten.\n\nContinue restore?"),
            UiStrings.L("确认还原系统备份", "Confirm Backup Restore"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;
        try
        {
            var targetDir = _directory.Text.Trim();
            var n = SettingsBackupService.ImportBackupZip(d.FileName, targetDir, _settingsPath ?? LocalSettingsStore.DefaultPath, allowOverwriteSecurity: false);
            Settings = LocalSettingsStore.Load(_settingsPath);
            LoadFieldsFromSettings(Settings);
            UiStrings.CurrentLanguage = Settings.UiLanguage;
            AppTheme.ApplyFromSettings(Settings);
            AccessGuard.Log(Settings.DataDirectory, "还原系统备份", $"从 {Path.GetFileName(d.FileName)} 恢复 {n} 个文件（安全策略与审计日志已保留）");
            _status.Foreground = Hex("#14704E");
            _status.Text = $"还原完成：已恢复 {n} 个配置与程序文件（安全策略与审计日志已保留）。";
        }
        catch (Exception ex) { _status.Foreground = Hex("#B42318"); _status.Text = "还原失败：" + ex.Message; }
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择本机测量数据目录", Multiselect = false }; if (Directory.Exists(_directory.Text)) dialog.InitialDirectory = _directory.Text;
        if (dialog.ShowDialog(this) == true) _directory.Text = dialog.FolderName;
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        try
        {
            var existing = LocalSettingsStore.Load(_settingsPath);
            var existingCal = existing.DefaultCalibration ?? new();
            var machineCalChanged = _wideCalModified || _highCalModified ||
                                    existingCal.AutoApplyOnNew != (_autoApplyCal.IsChecked == true) ||
                                    existingCal.AutoSwitchWithLensMode != (_autoSwitchLensCal.IsChecked == true);
            if (machineCalChanged && !AccessGuard.EnsureAdminAccess(this, _settingsPath))
            {
                _status.Foreground = Hex("#B42318");
                _status.Text = UiStrings.L("修改本机出厂默认标定需要管理员 (Admin) 权限。", "Administrator (Admin) permission is required to modify machine default calibration.");
                return;
            }
            SaveForVerification();
            if (machineCalChanged)
                AccessGuard.Log(Settings.DataDirectory, "更新本机默认标定", $"广视野={Settings.DefaultCalibration.WideFieldCalibrationPath}, 高精度={Settings.DefaultCalibration.HighPrecisionCalibrationPath}");
            DialogResult = true;
        }
        catch (Exception ex) { _status.Foreground = Hex("#B42318"); _status.Text = "选项未保存：" + ex.Message; }
    }
}
