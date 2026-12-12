using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.Core;
using Microsoft.Win32;

namespace FlashMeasure.App;

/// <summary>Dual-mode Integration Settings editor: Combined Measurement (.fmint) &amp; Auto-Switch Recognition (.fmrec).</summary>
public sealed class IntegrationWindow : Window
{
    private IntegrationPlan _plan = new();
    private readonly TextBox _name = new() { Text = "新建整合设定", Margin = new Thickness(0, 0, 8, 0) };
    private readonly ComboBox _modeBox = new() { Width = 178, Margin = new Thickness(4, 0, 4, 0), DisplayMemberPath = "Label", SelectedValuePath = "Value" };
    private readonly ComboBox _logicMode = new() { Width = 236, Margin = new Thickness(4, 0, 8, 0), DisplayMemberPath = "Label", SelectedValuePath = "Value" };
    private readonly DataGrid _entries = new() { AutoGenerateColumns = false, IsReadOnly = false, CanUserAddRows = false, CanUserDeleteRows = false, SelectionMode = DataGridSelectionMode.Single, SelectionUnit = DataGridSelectionUnit.FullRow, RowHeight = 27, ColumnHeaderHeight = 26, RowHeaderWidth = 0 };
    private readonly DataGrid _formulas = new() { AutoGenerateColumns = false, IsReadOnly = false, CanUserAddRows = false, CanUserDeleteRows = false, SelectionMode = DataGridSelectionMode.Single, RowHeight = 26, ColumnHeaderHeight = 25, RowHeaderWidth = 0, Height = 104 };
    private readonly TextBox _fName = new() { Width = 115, Height = 24, Text = "跨程序均值" };
    private readonly TextBox _fExpr = new() { Height = 24, Text = "" };
    private readonly TextBox _fNom = new() { Width = 68, Height = 24, Text = "0" };
    private readonly TextBox _fLo = new() { Width = 54, Height = 24, Text = "-5" };
    private readonly TextBox _fHi = new() { Width = 54, Height = 24, Text = "5" };
    private readonly TextBlock _status = new() { Foreground = Hex("#4B5563"), TextWrapping = TextWrapping.Wrap, FontSize = 11.5 };
    private readonly TextBlock _detail = new() { Foreground = Hex("#1F262E"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly Image _preview = new() { Height = 122, Stretch = Stretch.Uniform };

    // Dual-mode tabs (Combined .fmint vs Auto-Switch .fmrec)
    private readonly Border _combinedTabBtn;
    private readonly Border _autoSwitchTabBtn;
    private readonly Border _combinedTabBar;
    private readonly Border _autoSwitchTabBar;
    private readonly TextBlock _combinedTabTitle;
    private readonly TextBlock _autoSwitchTabTitle;
    private readonly Grid _combinedPane;
    private readonly Grid _autoSwitchPane;

    // Mode 2: Auto-Switch (.fmrec) quick manager controls
    private readonly DataGrid _recGrid = new()
    {
        AutoGenerateColumns = false,
        CanUserAddRows = false,
        CanUserDeleteRows = false,
        IsReadOnly = true,
        SelectionMode = DataGridSelectionMode.Single,
        SelectionUnit = DataGridSelectionUnit.FullRow,
        RowHeight = 27,
        ColumnHeaderHeight = 26,
        RowHeaderWidth = 0
    };
    private readonly TextBlock _recCountBadge = new() { FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1E4976"), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _recDetailTitle = new() { Text = "请选择列表中的自动切换方案 (.fmrec)，或点击上方按钮新建方案", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1F262E"), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _recDetailBody = new() { Text = "系统将自动扫描本机数据与程序目录中的 .fmrec 多模板识别方案。", FontSize = 11, Foreground = Hex("#525E6D"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), LineHeight = 18 };
    private readonly Button _useRecBtn = new() { Content = "用于连续测量", Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(16, 5, 16, 5), IsEnabled = false };

    private bool _dirty, _binding;
    private int _activeMode;
    public string? SelectedPlanPath { get; private set; }

    private sealed record Choice(string Value, string Label);
    private sealed class RecPlanRow
    {
        public string Name { get; init; } = "";
        public string ModelSummary { get; init; } = "";
        public string ModeLabel { get; init; } = "";
        public string UpdatedAt { get; init; } = "";
        public string FilePath { get; init; } = "";
        public string DetailText { get; init; } = "";
        public bool IsValid { get; init; }
    }

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public IntegrationWindow(string? initialPath = null)
    {
        Title = "整合设定";
        var wa = SystemParameters.WorkArea;
        Width = Math.Min(1080, wa.Width - 24);
        Height = Math.Min(820, wa.Height - 24);
        MinWidth = Math.Min(820, wa.Width - 24);
        MinHeight = Math.Min(560, wa.Height - 24);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") }; Content = outer;

        // Top dark header bar
        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(45, 50, 58), Color.FromRgb(30, 34, 40), 90),
            BorderBrush = Hex("#1B1E24"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8, 14, 8)
        };
        var topDock = new DockPanel();
        var topRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        topRow.Children.Add(new Border { Width = 4, Height = 16, Background = Hex("#EA8322"), Margin = new Thickness(0, 0, 9, 0) });
        topRow.Children.Add(new TextBlock { Text = "整合设定", FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        topRow.Children.Add(new TextBlock { Text = "结合测量设定 (.fmint) 与 自动切换设定 (.fmrec) 双模式统一管理", FontSize = 11, Foreground = Hex("#A4AEBC"), Margin = new Thickness(12, 2, 0, 0) });
        topDock.Children.Add(topRow);
        topBar.Child = topDock;
        DockPanel.SetDock(topBar, Dock.Top); outer.Children.Add(topBar);

        // Dual-mode selector banner bar
        var modeBanner = new Border
        {
            Background = Hex("#D6DCE4"),
            BorderBrush = Hex("#A9B2BD"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 8, 12, 0)
        };
        var modeGrid = new Grid();
        modeGrid.ColumnDefinitions.Add(new ColumnDefinition());
        modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        modeGrid.ColumnDefinitions.Add(new ColumnDefinition());

        (_combinedTabBtn, _combinedTabBar, _combinedTabTitle) = BuildModeTab(
            "结合测量设定 (.fmint)",
            "串行组合最多 9 份程序 · 跨程序运算公式 · AND / OR 综合判定",
            "#2C7FD0");
        _combinedTabBtn.MouseLeftButtonUp += (_, _) => SelectMode(0);
        Grid.SetColumn(_combinedTabBtn, 0);
        modeGrid.Children.Add(_combinedTabBtn);

        (_autoSwitchTabBtn, _autoSwitchTabBar, _autoSwitchTabTitle) = BuildModeTab(
            "自动切换设定 (.fmrec)",
            "多模板自动型号识别 · 混料自动切换对应程序 · 跳过残件",
            "#1E4D7B");
        _autoSwitchTabBtn.MouseLeftButtonUp += (_, _) => SelectMode(1);
        Grid.SetColumn(_autoSwitchTabBtn, 2);
        modeGrid.Children.Add(_autoSwitchTabBtn);

        modeBanner.Child = modeGrid;
        DockPanel.SetDock(modeBanner, Dock.Top); outer.Children.Add(modeBanner);

        // Content host switching between Mode 1 (.fmint) and Mode 2 (.fmrec)
        var contentHost = new Grid();
        outer.Children.Add(contentHost);

        _combinedPane = BuildCombinedPane();
        _autoSwitchPane = BuildAutoSwitchPane();
        contentHost.Children.Add(_combinedPane);
        contentHost.Children.Add(_autoSwitchPane);

        _entries.SelectionChanged += (_, _) => ShowSelected();
        _entries.BeginningEdit += (_, _) => { if (!_binding) _dirty = true; };
        _entries.CellEditEnding += (_, _) => { _dirty = true; };
        _formulas.BeginningEdit += (_, _) => { if (!_binding) _dirty = true; };
        _formulas.CellEditEnding += (_, _) => { _dirty = true; };
        _name.TextChanged += (_, _) => { if (!_binding) _dirty = true; };
        Closing += (_, e) => { if (_dirty && !ConfirmDiscard()) e.Cancel = true; };

        string? openingError = null;
        var openInAutoSwitch = false;
        if (initialPath is not null)
        {
            if (initialPath.EndsWith(".fmrec", StringComparison.OrdinalIgnoreCase))
            {
                openInAutoSwitch = true;
                SelectedPlanPath = Path.GetFullPath(initialPath);
            }
            else
            {
                try { _plan = IntegrationStorage.Load(initialPath); SelectedPlanPath = _plan.FilePath; }
                catch (Exception error) { openingError = "方案未载入：" + error.Message; }
            }
        }

        Refresh();
        RefreshRecPlans(openInAutoSwitch ? initialPath : null);
        SelectMode(openInAutoSwitch ? 1 : 0);
        if (openingError is not null) _status.Text = openingError;
    }

    private static (Border Card, Border Indicator, TextBlock TitleText) BuildModeTab(string title, string subtitle, string accentHex)
    {
        var indicator = new Border { Height = 3, Background = Hex(accentHex) };
        var titleBlock = new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1F262E") };
        var subBlock = new TextBlock { Text = subtitle, FontSize = 10.5, Foreground = Hex("#525E6D"), Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        var inner = new StackPanel { Margin = new Thickness(12, 7, 12, 8) };
        inner.Children.Add(titleBlock);
        inner.Children.Add(subBlock);

        var dock = new DockPanel();
        DockPanel.SetDock(indicator, Dock.Top);
        dock.Children.Add(indicator);
        dock.Children.Add(inner);

        var card = new Border
        {
            Background = Brushes.White,
            BorderBrush = Hex("#A9B2BD"),
            BorderThickness = new Thickness(1, 1, 1, 0),
            CornerRadius = new CornerRadius(3, 3, 0, 0),
            Cursor = Cursors.Hand,
            Child = dock
        };
        return (card, indicator, titleBlock);
    }

    private Grid BuildCombinedPane()
    {
        var root = new Grid { Margin = new Thickness(12, 10, 12, 10) };
        foreach (var size in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
            root.RowDefinitions.Add(new RowDefinition { Height = size });

        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) }; root.Children.Add(bar);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal }; DockPanel.SetDock(buttons, Dock.Right); bar.Children.Add(buttons);
        Add(buttons, "新建", New); Add(buttons, "打开方案…", Open); Add(buttons, "保存方案…", Save);
        _logicMode.ItemsSource = new[]
        {
            new Choice("AND", "综合判定：AND（全部合格才 OK）"),
            new Choice("OR", "综合判定：OR（任一步合格即 OK）")
        };
        _logicMode.SelectedIndex = 0;
        _logicMode.SelectionChanged += (_, _) => { if (!_binding && _logicMode.SelectedValue is string lm) { _plan.LogicMode = lm; _dirty = true; } };
        DockPanel.SetDock(_logicMode, Dock.Right); bar.Children.Add(_logicMode);
        _modeBox.ItemsSource = new[]
        {
            new Choice("same-image-sequence", "模式：同图自动串行"),
            new Choice("step-by-step-images", "模式：逐面换图整合")
        };
        _modeBox.SelectedIndex = 0;
        _modeBox.SelectionChanged += (_, _) => { if (!_binding && _modeBox.SelectedValue is string m) { _plan.Mode = m; _dirty = true; } };
        DockPanel.SetDock(_modeBox, Dock.Right); bar.Children.Add(_modeBox);
        var nameLabel = new TextBlock { Text = "方案名称：", FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        DockPanel.SetDock(nameLabel, Dock.Left); bar.Children.Add(nameLabel);
        bar.Children.Add(_name);

        _entries.Columns.Add(new DataGridCheckBoxColumn { Header = "启用", Binding = new Binding("Enabled") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 58 });
        _entries.Columns.Add(new DataGridTextColumn { Header = "程序名称 / 标签", Binding = new Binding("Name") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 220 });
        _entries.Columns.Add(new DataGridTextColumn { Header = "已保存的测量程序", Binding = new Binding("ProgramPath"), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        Grid.SetRow(_entries, 1); root.Children.Add(_entries);

        var editing = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) }; Grid.SetRow(editing, 2); root.Children.Add(editing);
        Add(editing, "添加程序…", AddPrograms); Add(editing, "上移", (_, _) => Move(-1)); Add(editing, "下移", (_, _) => Move(1)); Add(editing, "移除", Remove);

        // Cross-program formula section
        var formulaBox = new GroupBox { Header = "跨程序整合运算公式（可引用 \"程序标签 / 项目名\" 或 \"程序标签.项目名\"）", Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(6, 4, 6, 6) };
        Grid.SetRow(formulaBox, 3); root.Children.Add(formulaBox);
        var fStack = new StackPanel();
        var fAddRow = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        var fLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        fLeft.Children.Add(new TextBlock { Text = "名称：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11 }); fLeft.Children.Add(_fName);
        fLeft.Children.Add(new TextBlock { Text = " 公式：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Margin = new Thickness(6, 0, 0, 0) });
        DockPanel.SetDock(fLeft, Dock.Left); fAddRow.Children.Add(fLeft);
        var fRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        fRight.Children.Add(new TextBlock { Text = "设计：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11 }); fRight.Children.Add(_fNom);
        fRight.Children.Add(new TextBlock { Text = " 下：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Margin = new Thickness(4, 0, 0, 0) }); fRight.Children.Add(_fLo);
        fRight.Children.Add(new TextBlock { Text = " 上：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Margin = new Thickness(4, 0, 0, 0) }); fRight.Children.Add(_fHi);
        Add(fRight, "+ 添加公式", AddCrossFormula_Click);
        Add(fRight, "删公式", (_, _) => { if (_formulas.SelectedItem is IntegrationFormula cf) { _plan.CrossFormulas.Remove(cf); _dirty = true; Refresh(); } });
        DockPanel.SetDock(fRight, Dock.Right); fAddRow.Children.Add(fRight);
        fAddRow.Children.Add(_fExpr);
        fStack.Children.Add(fAddRow);

        _formulas.Columns.Add(new DataGridTextColumn { Header = "公式名称", Binding = new Binding("Name"), Width = 140 });
        _formulas.Columns.Add(new DataGridTextColumn { Header = "跨程序表达式", Binding = new Binding("Formula"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _formulas.Columns.Add(new DataGridTextColumn { Header = "设计值", Binding = new Binding("Nominal"), Width = 72 });
        _formulas.Columns.Add(new DataGridTextColumn { Header = "下偏差", Binding = new Binding("LowerTolerance"), Width = 68 });
        _formulas.Columns.Add(new DataGridTextColumn { Header = "上偏差", Binding = new Binding("UpperTolerance"), Width = 68 });
        fStack.Children.Add(_formulas);
        formulaBox.Content = fStack;

        var footerBox = new GroupBox { Header = "程序预览与执行说明", Margin = new Thickness(0) };
        Grid.SetRow(footerBox, 4); root.Children.Add(footerBox);
        var footer = new Grid(); footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) }); footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var imgFrame = new Border { Background = Hex("#0D1014"), BorderBrush = Hex("#8F98A4"), BorderThickness = new Thickness(1), Height = 124, Child = _preview };
        footer.Children.Add(imgFrame);
        var info = new DockPanel { Margin = new Thickness(12, 0, 0, 0) }; Grid.SetColumn(info, 1); footer.Children.Add(info);
        var actRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var cancelBtn = new Button { Content = "关闭", IsCancel = true, Padding = new Thickness(14, 5, 14, 5) };
        var use = new Button { Content = "保存并用于连续测量", Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(16, 5, 16, 5) };
        use.Click += (_, _) => { if (SavePlan()) { SelectedPlanPath = _plan.FilePath; DialogResult = true; } };
        actRow.Children.Add(cancelBtn); actRow.Children.Add(use);
        DockPanel.SetDock(actRow, Dock.Bottom); info.Children.Add(actRow);
        var txt = new StackPanel(); txt.Children.Add(_detail); _status.Margin = new Thickness(0, 4, 0, 0); txt.Children.Add(_status);
        txt.Children.Add(new TextBlock { Text = "按列表顺序对同一张待测图像串行执行启用程序；支持跨程序公式计算与 AND / OR 综合逻辑判定。", Foreground = Hex("#5B6573"), TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 6, 0, 0) });
        info.Children.Add(txt);
        footerBox.Content = footer;

        return root;
    }

    private Grid BuildAutoSwitchPane()
    {
        var root = new Grid { Margin = new Thickness(12, 10, 12, 10) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Workflow overview card
        var summaryCard = new Border
        {
            Background = Hex("#F3F6FA"),
            BorderBrush = Hex("#B6C4D6"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var sDock = new DockPanel();
        var editRecBtn = new Button
        {
            Content = "新建 / 编辑自动切换方案 (.fmrec)…",
            Style = (Style)Application.Current.FindResource("PrimaryButton"),
            Padding = new Thickness(16, 8, 16, 8),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0)
        };
        editRecBtn.Click += (_, _) => OpenModelRecognitionEditor();
        DockPanel.SetDock(editRecBtn, Dock.Right);
        sDock.Children.Add(editRecBtn);

        var sStack = new StackPanel();
        sStack.Children.Add(new TextBlock
        {
            Text = "多模板自动识别与程序自动切换工作流",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Hex("#16395E")
        });
        sStack.Children.Add(new TextBlock
        {
            Text = "将多个已注册定位图样的测量程序 (.fmprog) 组合为自动切换方案 (.fmrec)。连续测量时系统自动识别视野中各工件型号并匹配对应程序逐件测量，支持混料同测与自动跳过超画面残件。",
            FontSize = 11.2,
            Foreground = Hex("#3A4858"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 18,
            Margin = new Thickness(0, 4, 0, 7)
        });
        var stepsRow = new WrapPanel();
        stepsRow.Children.Add(StepPill("1", "准备已注册定位图样的 .fmprog"));
        stepsRow.Children.Add(StepArrow());
        stepsRow.Children.Add(StepPill("2", "配置自动切换方案 (.fmrec)"));
        stepsRow.Children.Add(StepArrow());
        stepsRow.Children.Add(StepPill("3", "连续测量自动识别并切换程序"));
        sStack.Children.Add(stepsRow);
        sDock.Children.Add(sStack);
        summaryCard.Child = sDock;
        Grid.SetRow(summaryCard, 0);
        root.Children.Add(summaryCard);

        // Quick manager toolbar
        var mgrBar = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var mgrRight = new StackPanel { Orientation = Orientation.Horizontal };
        Add(mgrRight, "浏览其他目录 (.fmrec)…", BrowseExternalRecClick);
        Add(mgrRight, "刷新列表", (_, _) => RefreshRecPlans());
        DockPanel.SetDock(mgrRight, Dock.Right);
        mgrBar.Children.Add(mgrRight);
        var mgrLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        mgrLeft.Children.Add(new TextBlock { Text = "本机自动切换方案列表", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1F262E"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        mgrLeft.Children.Add(_recCountBadge);
        mgrBar.Children.Add(mgrLeft);
        Grid.SetRow(mgrBar, 1);
        root.Children.Add(mgrBar);

        // Local .fmrec plans grid
        _recGrid.Columns.Add(new DataGridTextColumn { Header = "方案名称", Binding = new Binding("Name"), Width = 200 });
        _recGrid.Columns.Add(new DataGridTextColumn { Header = "包含型号", Binding = new Binding("ModelSummary"), Width = 190 });
        _recGrid.Columns.Add(new DataGridTextColumn { Header = "识别模式", Binding = new Binding("ModeLabel"), Width = 145 });
        _recGrid.Columns.Add(new DataGridTextColumn { Header = "更新时间", Binding = new Binding("UpdatedAt"), Width = 135 });
        _recGrid.Columns.Add(new DataGridTextColumn { Header = "文件路径", Binding = new Binding("FilePath"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _recGrid.SelectionChanged += (_, _) => UpdateSelectedRecDetails();
        _recGrid.MouseDoubleClick += (_, _) => UseSelectedRecPlan();
        Grid.SetRow(_recGrid, 2);
        root.Children.Add(_recGrid);

        // Bottom detail + action panel
        var recFooter = new GroupBox { Header = "选中自动切换方案摘要", Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(10, 6, 10, 6) };
        var fDock = new DockPanel();
        var fBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12, 0, 0, 0) };
        var closeBtn = new Button { Content = "关闭", IsCancel = true, Padding = new Thickness(14, 5, 14, 5) };
        _useRecBtn.Click += (_, _) => UseSelectedRecPlan();
        fBtns.Children.Add(closeBtn);
        fBtns.Children.Add(_useRecBtn);
        DockPanel.SetDock(fBtns, Dock.Right);
        fDock.Children.Add(fBtns);

        var detailStack = new StackPanel();
        detailStack.Children.Add(_recDetailTitle);
        detailStack.Children.Add(_recDetailBody);
        fDock.Children.Add(detailStack);
        recFooter.Content = fDock;
        Grid.SetRow(recFooter, 3);
        root.Children.Add(recFooter);

        return root;
    }

    private static Border StepPill(string num, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new Border
        {
            Width = 17, Height = 17, CornerRadius = new CornerRadius(9),
            Background = Hex("#1E4D7B"), Margin = new Thickness(0, 0, 5, 0),
            Child = new TextBlock { Text = num, Foreground = Brushes.White, FontSize = 10, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        });
        sp.Children.Add(new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1F2D3D"), VerticalAlignment = VerticalAlignment.Center });
        return new Border
        {
            Background = Brushes.White,
            BorderBrush = Hex("#C6D3E2"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(6, 2, 9, 2),
            Margin = new Thickness(0, 2, 0, 2),
            Child = sp
        };
    }

    private static TextBlock StepArrow() => new()
    {
        Text = "→",
        FontSize = 12,
        FontWeight = FontWeights.Bold,
        Foreground = Hex("#6B7C93"),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(6, 0, 6, 0)
    };

    private void SelectMode(int modeIndex)
    {
        _activeMode = modeIndex == 1 ? 1 : 0;
        var isCombined = _activeMode == 0;
        _combinedPane.Visibility = isCombined ? Visibility.Visible : Visibility.Collapsed;
        _autoSwitchPane.Visibility = isCombined ? Visibility.Collapsed : Visibility.Visible;

        _combinedTabBtn.Background = isCombined ? Hex("#E3E6EA") : Hex("#C8D0DA");
        _combinedTabBar.Background = isCombined ? Hex("#2C7FD0") : Hex("#9AA4B2");
        _combinedTabTitle.Foreground = isCombined ? Hex("#163D6B") : Hex("#4B5563");

        _autoSwitchTabBtn.Background = !isCombined ? Hex("#E3E6EA") : Hex("#C8D0DA");
        _autoSwitchTabBar.Background = !isCombined ? Hex("#EA8322") : Hex("#9AA4B2");
        _autoSwitchTabTitle.Foreground = !isCombined ? Hex("#16395E") : Hex("#4B5563");

        UpdateTitle();
    }

    public void SelectModeForVerification(int modeIndex) => SelectMode(modeIndex);

    private void UpdateTitle()
    {
        Title = _activeMode == 0
            ? "整合设定 — 结合测量：" + _plan.Name + (_dirty ? " *" : "")
            : "整合设定 — 自动切换设定 (.fmrec)";
    }

    private void OpenModelRecognitionEditor()
    {
        var recWin = new ModelRecognitionWindow { Owner = this };
        if (recWin.ShowDialog() == true && File.Exists(recWin.SelectedPlanPath))
        {
            SelectedPlanPath = recWin.SelectedPlanPath;
            _dirty = false;
            DialogResult = true;
            return;
        }
        RefreshRecPlans(File.Exists(recWin.SelectedPlanPath) ? recWin.SelectedPlanPath : null);
    }

    private void BrowseExternalRecClick(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Title = "选择自动切换方案 (.fmrec)", Filter = "自动切换方案|*.fmrec" };
        if (d.ShowDialog(this) != true) return;
        try
        {
            var plan = RecognitionStorage.Load(d.FileName);
            SelectedPlanPath = plan.FilePath;
            _dirty = false;
            DialogResult = true;
        }
        catch (Exception ex)
        {
            UiDialog.Show(this, "无法载入自动切换方案：" + ex.Message, "自动切换设定", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RefreshRecPlans(string? selectPath = null)
    {
        var searchDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var dataDir = LocalSettingsStore.Load().DataDirectory;
            if (!string.IsNullOrWhiteSpace(dataDir)) searchDirs.Add(Path.GetFullPath(dataDir));
        }
        catch { }
        searchDirs.Add(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "programs")));
        searchDirs.Add(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "data")));

        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in searchDirs)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*.fmrec", SearchOption.AllDirectories))
                {
                    if (f.Contains(".assets", StringComparison.OrdinalIgnoreCase)) continue;
                    files.Add(Path.GetFullPath(f));
                }
            }
            catch { }
        }
        if (!string.IsNullOrWhiteSpace(selectPath) && File.Exists(selectPath))
            files.Add(Path.GetFullPath(selectPath));

        var rows = new List<RecPlanRow>();
        foreach (var f in files.OrderByDescending(p => File.GetLastWriteTime(p)))
        {
            var updated = File.GetLastWriteTime(f).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            try
            {
                var plan = RecognitionStorage.Load(f);
                var enabledEntries = plan.Entries.Where(e => e.Enabled).ToList();
                var modelNames = enabledEntries.Select(e => string.IsNullOrWhiteSpace(e.Name) ? Path.GetFileNameWithoutExtension(e.ProgramPath) : e.Name).ToList();
                var previewNames = string.Join("、", modelNames.Take(4)) + (modelNames.Count > 4 ? $" 等 {modelNames.Count} 个" : "");
                var modeLabel = plan.MultiWorkpiece ? $"多工件（最多 {plan.MaxWorkpieces} 件）" : "单工件识别";
                rows.Add(new RecPlanRow
                {
                    Name = plan.Name,
                    ModelSummary = $"{enabledEntries.Count} 个启用型号（共 {plan.Entries.Count}）",
                    ModeLabel = modeLabel,
                    UpdatedAt = updated,
                    FilePath = f,
                    DetailText = $"已验证可用 · {modeLabel} · 最大重叠率 {plan.MaxOverlap:0.##} · {(plan.SkipOutOfBoundsWorkpieces ? "跳过超画面残件" : "含边界工件")}\n包含型号：{previewNames}",
                    IsValid = true
                });
            }
            catch (Exception ex)
            {
                var fallbackName = Path.GetFileNameWithoutExtension(f);
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(f));
                    if (doc.RootElement.TryGetProperty("Name", out var nEl) && nEl.GetString() is { Length: > 0 } n)
                        fallbackName = n;
                }
                catch { }
                rows.Add(new RecPlanRow
                {
                    Name = fallbackName,
                    ModelSummary = "需检查配置",
                    ModeLabel = "不可用",
                    UpdatedAt = updated,
                    FilePath = f,
                    DetailText = "方案校验未通过：" + ex.Message,
                    IsValid = false
                });
            }
        }

        _recGrid.ItemsSource = rows;
        _recCountBadge.Text = rows.Count > 0 ? $"共找到 {rows.Count} 份方案" : "当前目录尚无 .fmrec 方案";

        if (!string.IsNullOrWhiteSpace(selectPath))
        {
            var full = Path.GetFullPath(selectPath);
            _recGrid.SelectedItem = rows.FirstOrDefault(r => string.Equals(r.FilePath, full, StringComparison.OrdinalIgnoreCase));
        }
        else if (rows.Count > 0)
        {
            _recGrid.SelectedIndex = 0;
        }
        UpdateSelectedRecDetails();
    }

    private void UpdateSelectedRecDetails()
    {
        if (_recGrid.SelectedItem is not RecPlanRow row)
        {
            _recDetailTitle.Text = "未选中自动切换方案";
            _recDetailBody.Text = "点击上方「新建 / 编辑自动切换方案 (.fmrec)…」创建新的多模板自动识别方案，或在列表中点选已有方案。";
            _useRecBtn.IsEnabled = false;
            return;
        }
        _recDetailTitle.Text = $"{row.Name}  —  {row.ModelSummary}";
        _recDetailBody.Text = row.DetailText + "\n文件：" + row.FilePath;
        _useRecBtn.IsEnabled = row.IsValid;
    }

    private void UseSelectedRecPlan()
    {
        if (_recGrid.SelectedItem is not RecPlanRow row || !row.IsValid || !File.Exists(row.FilePath)) return;
        SelectedPlanPath = row.FilePath;
        _dirty = false;
        DialogResult = true;
    }

    private void AddCrossFormula_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var expr = _fExpr.Text.Trim();
            if (string.IsNullOrWhiteSpace(expr)) throw new FormatException("请输入跨程序公式表达式。");
            FormulaEvaluator.ValidateSyntax(expr);
            var nom = double.Parse(_fNom.Text.Trim(), CultureInfo.InvariantCulture);
            var lo = double.Parse(_fLo.Text.Trim(), CultureInfo.InvariantCulture);
            var hi = double.Parse(_fHi.Text.Trim(), CultureInfo.InvariantCulture);
            if (lo > hi) throw new FormatException("下偏差不得大于上偏差。");
            _plan.CrossFormulas.Add(new IntegrationFormula { Name = string.IsNullOrWhiteSpace(_fName.Text) ? "跨程序公式" : _fName.Text.Trim(), Formula = expr, Nominal = nom, LowerTolerance = lo, UpperTolerance = hi, EvaluateTolerance = true });
            _dirty = true;
            Refresh();
        }
        catch (Exception ex) { UiDialog.Show(this, ex.Message, "跨程序公式检查", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private static void Add(Panel panel, string text, RoutedEventHandler handler) { var b = new Button { Content = text, Padding = new Thickness(9, 4, 9, 4), FontSize = 11.5 }; b.Click += handler; panel.Children.Add(b); }
    private void Refresh(IntegrationEntry? selected = null)
    {
        _binding = true;
        _name.Text = _plan.Name;
        _modeBox.SelectedValue = _plan.Mode == "step-by-step-images" ? "step-by-step-images" : "same-image-sequence";
        _logicMode.SelectedValue = string.Equals(_plan.LogicMode, "OR", StringComparison.OrdinalIgnoreCase) ? "OR" : "AND";
        var targetSelection = selected ?? _plan.Entries.FirstOrDefault();
        _entries.ItemsSource = null; _entries.ItemsSource = _plan.Entries; _entries.SelectedItem = targetSelection;
        _formulas.ItemsSource = null; _formulas.ItemsSource = _plan.CrossFormulas;
        _binding = false;
        ShowSelected();
        UpdateTitle();
        _status.Text = $"已添加 {_plan.Entries.Count}/9 个程序（启用 {_plan.Entries.Count(e => e.Enabled)} 个），跨程序公式 {_plan.CrossFormulas.Count} 项，逻辑 {_plan.LogicMode}。";
    }
    private bool ConfirmDiscard() => !_dirty || UiDialog.Show(this, "方案有未保存修改。是否放弃修改？", "未保存的整合方案", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    private void New(object sender, RoutedEventArgs e) { if (!ConfirmDiscard()) return; _plan = new(); SelectedPlanPath = null; _dirty = false; _preview.Source = null; _detail.Text = ""; Refresh(); }
    private void Open(object sender, RoutedEventArgs e) { if (!ConfirmDiscard()) return; var d = new OpenFileDialog { Title = "打开测量设定整合方案", Filter = "整合方案|*.fmint" }; if (d.ShowDialog(this) != true) return; try { var candidate = IntegrationStorage.Load(d.FileName); _plan = candidate; SelectedPlanPath = candidate.FilePath; _dirty = false; Refresh(); } catch (Exception error) { UiDialog.Show(this, error.Message, "方案未载入"); } }
    private void AddPrograms(object sender, RoutedEventArgs e) { var d = new OpenFileDialog { Title = "添加已保存的测量程序", Filter = "测量程序|*.fmprog", Multiselect = true }; if (d.ShowDialog(this) != true) return; try { if (_plan.Entries.Count + d.FileNames.Length > 9) throw new InvalidOperationException("最多可以整合9个程序。请减少选择或先移除条目。"); var prepared = d.FileNames.Select(path => { var p = ProgramStorage.Load(path); if (p.Items.Count == 0) throw new InvalidDataException("测量程序没有项目：" + p.Name); return new IntegrationEntry { Name = p.Name, ProgramPath = Path.GetFullPath(path) }; }).ToList(); _plan.Entries.AddRange(prepared); _dirty = true; Refresh(prepared.LastOrDefault()); } catch (Exception error) { UiDialog.Show(this, error.Message, "程序未添加"); } }
    private void Move(int direction) { if (_entries.SelectedItem is not IntegrationEntry item) return; var index = _plan.Entries.IndexOf(item); var target = index + direction; if (target < 0 || target >= _plan.Entries.Count) return; _plan.Entries.RemoveAt(index); _plan.Entries.Insert(target, item); _dirty = true; Refresh(item); }
    private void Remove(object sender, RoutedEventArgs e) { if (_entries.SelectedItem is not IntegrationEntry item) return; _plan.Entries.Remove(item); _dirty = true; Refresh(); }
    private void Save(object sender, RoutedEventArgs e) => SavePlan();
    private bool SavePlan() { try { _entries.CommitEdit(DataGridEditingUnit.Cell, true); _entries.CommitEdit(DataGridEditingUnit.Row, true); _formulas.CommitEdit(DataGridEditingUnit.Cell, true); _formulas.CommitEdit(DataGridEditingUnit.Row, true); _plan.Name = string.IsNullOrWhiteSpace(_name.Text) ? "整合设定" : _name.Text.Trim(); IntegrationStorage.Validate(_plan); var d = new SaveFileDialog { Title = "保存测量设定整合方案", Filter = "整合方案|*.fmint", FileName = string.Concat(_plan.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".fmint" }; if (_plan.FilePath.Length > 0) { d.FileName = Path.GetFileName(_plan.FilePath); d.InitialDirectory = Path.GetDirectoryName(_plan.FilePath); } if (d.ShowDialog(this) != true) return false; IntegrationStorage.Save(_plan, d.FileName); SelectedPlanPath = _plan.FilePath; _dirty = false; Refresh(); _status.Text = "整合方案、程序与资源已保存。可在连续测量中选择此 .fmint 文件。"; return true; } catch (Exception error) { UiDialog.Show(this, error.Message, "方案未保存"); return false; } }
    private void ShowSelected() { _preview.Source = null; if (_entries.SelectedItem is not IntegrationEntry entry) { _detail.Text = "选择列表条目，查看参考图和项目数量。"; return; } try { var p = ProgramStorage.Load(entry.ProgramPath); _detail.Text = $"{entry.Name}  ·  {p.Items.Count} 个项目  ·  {(p.Template.Enabled ? "图样定位" : "固定位置")}"; if (File.Exists(p.ReferenceImagePath)) { var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.UriSource = new Uri(p.ReferenceImagePath); bitmap.EndInit(); bitmap.Freeze(); _preview.Source = bitmap; } } catch (Exception error) { _detail.Text = "无法预览该程序：" + error.Message; } }
}
