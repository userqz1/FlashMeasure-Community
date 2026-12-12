using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.App.Controls;
using FlashMeasure.Core;
using FlashMeasure.Core.Hardware;
using Microsoft.Win32;

namespace FlashMeasure.App;

public sealed class AutomaticMeasurementWindow : Window
{
    private readonly MeasurementEngine _engine = new();
    private HardwareDeviceManager? _hardware;
    private readonly bool _ownsHardware;
    private readonly MeasurementCanvas _canvas = new() { AllowHandleEditing = true };
    private readonly TextBlock _status = new() { Text = "请选择待测图像，拖动红色框选定范围后点击「测量」。", Foreground = Hex("#4B5563"), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11 };
    private readonly TextBlock _summary = new() { Text = "尚未测量", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1F252E") };
    private readonly TextBlock _lcdStatus = new() { Text = "待测量", FontSize = 19, FontWeight = FontWeights.Bold, Foreground = Hex("#38BDF8"), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _lcdSub = new() { Text = "自动测量 · px", FontSize = 9.5, Foreground = Hex("#98A4B3"), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly DataGrid _results = new() { AutoGenerateColumns = false, CanUserAddRows = false, IsReadOnly = true, RowHeaderWidth = 0, RowHeight = 25, BorderThickness = new Thickness(0) };
    private readonly StackPanel _parameters = new();
    private readonly StackPanel _toolbar = new() { Orientation = Orientation.Horizontal };

    // Part A: Control Area inputs (测量设定数据切换 / 附加信息 / 要素生成参数设置 / 结果显示、输出)
    private string? _overlayProgramPath;
    private MeasurementProgram? _overlayProgram;
    private readonly TextBlock _switchProgTitle = new() { Text = "未选择测量设定程序", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1F252E"), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _switchProgDetail = new() { Text = "可加载既有 .fmprog 查看目标项目摘要，或一键切换至该测量程序。", FontSize = 10.5, Foreground = Hex("#5B6572"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    private readonly Button _clearOverlayBtn = new() { Content = "清除叠加", Padding = new Thickness(8, 2, 8, 2), FontSize = 11, Margin = new Thickness(4, 0, 0, 0), IsEnabled = false };
    private readonly Button _switchToProgramBtn = new() { Content = "切换到此测量程序", Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(10, 3, 10, 3), FontSize = 11, Margin = new Thickness(0, 5, 0, 0), IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Stretch };

    private readonly TextBox _lotBox = SmallBox("");
    private readonly TextBox _serialBox = SmallBox("0001");
    private readonly TextBox _operatorBox = SmallBox("");

    private readonly TextBox _maxLinesBox = CountBox("16");
    private readonly TextBox _maxCirclesBox = CountBox("20");
    private readonly TextBox _maxArcsBox = CountBox("10");
    private readonly Slider _lineThreshSlider = CreateSlider(20, 160, 60);
    private readonly Slider _circleThreshSlider = CreateSlider(8, 60, 8);
    private readonly Slider _arcThreshSlider = CreateSlider(0, 100, 15);

    private readonly ComboBox _focusCombo = new() { Margin = new Thickness(0, 0, 0, 5), FontSize = 11.5 };
    private readonly CheckBox _saveCsv = new() { Content = "保存测量结果 (CSV)", Margin = new Thickness(0, 2, 0, 4), FontSize = 11.5 };
    private readonly TextBlock _csvPathLabel = new() { Text = "未指定保存位置", FontSize = 10.5, Foreground = Hex("#5B6572"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private string _csvFilePath = "";
    private readonly TextBlock _calibBadgeText = new() { Text = "单位：px（未标定）", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#334155") };
    private Border _calibBadge = null!;

    // Part B: 7 Lavender-Purple Measurement Category Cards
    private readonly CheckBox _chkWidth = HeaderCheck(true);
    private readonly CheckBox _chkWidthH = SubCheck("横向", true);
    private readonly CheckBox _chkWidthV = SubCheck("纵向", true);
    private readonly CheckBox _chkWidthMaxOnly = SubCheck("只测量最大宽度", false);

    private readonly CheckBox _chkStep = HeaderCheck(false);
    private readonly CheckBox _chkStepH = SubCheck("横向", true);
    private readonly CheckBox _chkStepV = SubCheck("纵向", true);

    private readonly CheckBox _chkHole = HeaderCheck(true);
    private readonly CheckBox _chkHoleDia = SubCheck("孔的外径", true);
    private readonly CheckBox _chkHoleCirc = SubCheck("真圆度", false);
    private readonly CheckBox _chkHoleConc = SubCheck("同心度", false);

    private readonly CheckBox _chkPitch = HeaderCheck(true);
    private readonly CheckBox _chkPitchDirect = SubCheck("直线距", true);
    private readonly CheckBox _chkPitchH = SubCheck("横向", false);
    private readonly CheckBox _chkPitchV = SubCheck("纵向", false);

    private readonly CheckBox _chkHolePos = HeaderCheck(false);
    private readonly CheckBox _chkHolePosH = SubCheck("横向", true);
    private readonly CheckBox _chkHolePosV = SubCheck("纵向", true);

    private readonly CheckBox _chkArcR = HeaderCheck(true);

    private readonly CheckBox _chkAngle = HeaderCheck(false);
    private readonly CheckBox _chkAngleAdj = SubCheck("相邻 2 条直线的角度", true);
    private readonly CheckBox _chkAngleOpp = SubCheck("相对 2 条直线的角度", false);

    private readonly Dictionary<string, TextBlock> _cardCountBadges = new(StringComparer.Ordinal);

    // Interactive ROI state (draggable red frame on canvas, no coordinate textboxes)
    private bool _useRoi;
    private double _roiX1, _roiY1, _roiX2, _roiY2;
    private CalibrationSettings? _calibration;

    // Internal options state (preserves full compatibility for programmatic verification calls)
    private string _detectionMode = "smart-contours";
    private bool _detectCirclesOpt = true;
    private bool _detectLinesOpt = true;
    private bool _detectArcsOpt = true;
    private bool _includeCenterDistancesOpt = true;
    private string _polarityOpt = "bright";
    private double _thresholdOpt = 120;
    private double _maxDiameterOpt = 300;
    private double _minCircularityOpt = 0.4;
    private double _minInnerOuterRatioOpt = 0.6;
    private double _edgeThresholdOpt = 15;
    private double? _overrideMinLineLen;
    private double? _overrideMinDia;
    private double? _overrideMinArcLen;

    private readonly Button _run = new() { Content = "测量", FontSize = 17, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0), ToolTip = "执行自动测量 (F5)" };
    private readonly StackPanel _empty = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly System.Windows.Controls.Primitives.ToggleButton _panToggle = new()
    {
        Content = "平移", Padding = new Thickness(7, 2, 7, 2), FontSize = 11, FontWeight = FontWeights.SemiBold,
        Background = Brushes.Transparent, Foreground = Hex("#E2E8F0"), BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
        ToolTip = "开启抓手平移（也可直接按住空格或中键平移）"
    };

    private string _imagePath = "";
    private AutomaticMeasurementResult? _last;
    private bool _busy, _loading, _updatingFocus;
    private readonly HashSet<string> _excludedIds = new(StringComparer.Ordinal);
    private string _selectedResultId = "";
    private readonly Button _removeItemBtn = new() { Content = "移除选中项 (Del)", Padding = new Thickness(8, 2, 8, 2), FontSize = 10.5, IsEnabled = false };
    private readonly Button _reportBtn = new() { Content = "单品报告…", Padding = new Thickness(8, 2, 8, 2), FontSize = 11, Margin = new Thickness(4, 0, 0, 0), IsEnabled = false, ToolTip = "将当前自动测量可见结果转为单品检验报告（支持预览、打印、HTML/XPS/Excel/Q-DAS）" };
    private readonly Button _convertBtn = new() { Content = "转为测量程序", Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(10, 2, 10, 2), FontSize = 11, Margin = new Thickness(4, 0, 0, 0), IsEnabled = false };

    public MeasurementProgram? ConvertedProgram { get; private set; }
    public string? RequestedSwitchProgramPath { get; private set; }
    public bool HasMeasuredResult => _last is not null;
    internal CalibrationSettings? ActiveCalibrationForVerification => _calibration;
    private readonly string? _settingsPath;

    private sealed record AutoResultRow(string Id, string Name, string Category, string Value, string Unit, string Message);
    private sealed record FocusOption(string Id, string Label) { public override string ToString() => Label; }

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public AutomaticMeasurementWindow(string? initialImage = null, string? settingsPath = null, HardwareDeviceManager? sharedHardware = null)
    {
        _settingsPath = settingsPath;
        _hardware = sharedHardware;
        _ownsHardware = sharedHardware is null;
        Title = "自动测量";
        var wa = SystemParameters.WorkArea;
        Width = Math.Min(1440, wa.Width - 24);
        Height = Math.Min(900, wa.Height - 24);
        MinWidth = Math.Min(960, wa.Width - 24);
        MinHeight = Math.Min(600, wa.Height - 24);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        AllowDrop = true;
        PreviewDragOver += OnWindowDragOver;
        Drop += OnWindowDrop;

        var root = new Grid { Background = Hex("#D5DAE1") }; Content = root;
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(25) });

        // Top silver toolbar
        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(244, 245, 247), Color.FromRgb(225, 229, 235), 90),
            BorderBrush = Hex("#9FA7B2"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(6, 0, 8, 0),
            Child = _toolbar
        };
        root.Children.Add(topBar);
        Add(_toolbar, "选择图像", ChooseImage);
        Add(_toolbar, "相机拍摄", CaptureCameraClick);
        Add(_toolbar, "载入示例", async (_, _) => await Guard(() => LoadImage(ResolveAutoSampleImagePath())));
        AddSep(_toolbar);
        Add(_toolbar, "重置测量框", (_, _) => ResetRoi(selectBox: true));
        Add(_toolbar, "整体匹配", (_, _) => _canvas.FitToView());
        AddSep(_toolbar);
        Add(_toolbar, "载入标定 (.fmcal)…", LoadCalibrationClick);
        Add(_toolbar, "本机默认标定", LoadMachineDefaultCalibrationClick);
        Add(_toolbar, "清除标定", (_, _) => { _calibration = null; UpdateCalibrationUi(); InvalidateResults(); });

        // Main split: Left viewport + bottom result table | Right Console (355px)
        var work = new Grid { Margin = new Thickness(4, 4, 4, 2) };
        work.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        work.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(355) });
        Grid.SetRow(work, 1); root.Children.Add(work);

        var leftCol = new Grid { Margin = new Thickness(0, 0, 4, 0) };
        leftCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        leftCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(195) });
        work.Children.Add(leftCol);

        // Optical viewport
        var viewBorder = new Border { Background = Hex("#0B0D10"), BorderBrush = Hex("#8F98A4"), BorderThickness = new Thickness(1), ClipToBounds = true };
        var view = new Grid(); view.Children.Add(_canvas);
        _empty.Children.Add(new TextBlock { Text = "尚无待测图像", Foreground = Hex("#AEB8C4"), FontSize = 18, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
        _empty.Children.Add(new TextBlock { Text = "请选择工件图像或载入示例图，拖动红色测量框并按 F5 执行自动测量", Foreground = Hex("#7D8A99"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 7, 0, 14) });
        var emptyBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var emptyPick = new Button { Content = "选择图像…", Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(4, 0, 4, 0) };
        emptyPick.Click += ChooseImage;
        var emptyDemo = new Button { Content = "载入示例", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(4, 0, 4, 0) };
        emptyDemo.Click += async (_, _) => await Guard(() => LoadImage(ResolveAutoSampleImagePath()));
        emptyBtns.Children.Add(emptyPick); emptyBtns.Children.Add(emptyDemo);
        _empty.Children.Add(emptyBtns);
        view.Children.Add(_empty);

        // Floating pan/zoom HUD pill
        var hud = new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 10, 12), Background = Hex("#C4141820"), BorderBrush = Hex("#44FFFFFF"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(5, 2, 5, 2)
        };
        var hudRow = new StackPanel { Orientation = Orientation.Horizontal };
        _panToggle.Checked += (_, _) => { _canvas.DrawingTool = "select"; _canvas.PanMode = true; _panToggle.Background = Hex("#CC2C7FD0"); };
        _panToggle.Unchecked += (_, _) => { _canvas.PanMode = false; _panToggle.Background = Brushes.Transparent; };
        Button HudBtn(string text, RoutedEventHandler click)
        {
            var b = new Button { Content = text, Style = (Style)Application.Current.FindResource("HudOverlayButton"), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(0), FontSize = 11, FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand };
            b.Click += click;
            return b;
        }
        hudRow.Children.Add(_panToggle);
        hudRow.Children.Add(new Border { Width = 1, Background = Hex("#33FFFFFF"), Margin = new Thickness(2, 4, 2, 4) });
        hudRow.Children.Add(HudBtn("−", (_, _) => _canvas.ZoomStep(0.8)));
        hudRow.Children.Add(HudBtn("1:1", (_, _) => _canvas.SetZoomPercent(100)));
        hudRow.Children.Add(HudBtn("+", (_, _) => _canvas.ZoomStep(1.25)));
        hudRow.Children.Add(new Border { Width = 1, Background = Hex("#33FFFFFF"), Margin = new Thickness(2, 4, 2, 4) });
        hudRow.Children.Add(HudBtn("适应", (_, _) => _canvas.FitToView()));
        hud.Child = hudRow;
        view.Children.Add(hud);

        viewBorder.Child = view;
        leftCol.Children.Add(viewBorder);

        // Bottom result list table
        var resultBorder = new Border { Background = Brushes.White, BorderBrush = Hex("#9BA3AE"), BorderThickness = new Thickness(1), Margin = new Thickness(0, 4, 0, 0) };
        var resultPanel = new Grid();
        resultPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
        resultPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var sumDock = new DockPanel { LastChildFill = true };
        _convertBtn.Click += ConvertToProgramClick;
        _reportBtn.Click += OpenSingleReportClick;
        _removeItemBtn.Click += (_, _) => RemoveSelectedDetection();
        DockPanel.SetDock(_convertBtn, Dock.Right);
        DockPanel.SetDock(_reportBtn, Dock.Right);
        DockPanel.SetDock(_removeItemBtn, Dock.Right);
        sumDock.Children.Add(_convertBtn);
        sumDock.Children.Add(_reportBtn);
        sumDock.Children.Add(_removeItemBtn);
        _summary.VerticalAlignment = VerticalAlignment.Center;
        sumDock.Children.Add(_summary);
        var sumHeader = new Border { Background = Hex("#EAECEF"), BorderBrush = Hex("#C2C9D2"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(10, 2, 8, 2), Child = sumDock };
        resultPanel.Children.Add(sumHeader);
        Grid.SetRow(_results, 1); resultPanel.Children.Add(_results);
        Column("测量项目", "Name", 1, true);
        Column("类别", "Category", 82);
        Column("测量值", "Value", 92);
        Column("单位", "Unit", 50);
        Column("说明", "Message", 290);
        resultBorder.Child = resultPanel; Grid.SetRow(resultBorder, 1); leftCol.Children.Add(resultBorder);

        // Right Console (Width = 355)
        var rightFrame = new Border { Background = Hex("#E6E9EE"), BorderBrush = Hex("#969FA9"), BorderThickness = new Thickness(1) };
        Grid.SetColumn(rightFrame, 1); work.Children.Add(rightFrame);
        var dock = new DockPanel(); rightFrame.Child = dock;

        // Top Blue Mode Banner + Square Home Button
        var headerGrid = new Grid { Height = 44 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
        var banner = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(51, 136, 220), Color.FromRgb(34, 107, 184), 90),
            BorderBrush = Hex("#1A5594"),
            BorderThickness = new Thickness(0, 0, 1, 1),
            Child = new TextBlock { Text = "自动测量", FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        };
        headerGrid.Children.Add(banner);
        var homeBtn = new Button { Margin = new Thickness(0), Padding = new Thickness(2), BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = Hex("#9FA7B2") };
        var homeStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        homeStack.Children.Add(InstrumentIcons.Create("home", 20));
        homeStack.Children.Add(new TextBlock { Text = "返回主菜单", FontSize = 10, Foreground = Hex("#262D36"), HorizontalAlignment = HorizontalAlignment.Center });
        homeBtn.Content = homeStack; homeBtn.Click += (_, _) => Close();
        Grid.SetColumn(homeBtn, 1); headerGrid.Children.Add(homeBtn);
        DockPanel.SetDock(headerGrid, Dock.Top); dock.Children.Add(headerGrid);

        // Yellow/cream guidance strip directly under banner
        var guideStrip = new Border
        {
            Background = Hex("#FFF8DC"),
            BorderBrush = Hex("#D6C690"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 5, 8, 5),
            Child = new TextBlock
            {
                Text = "选中要测量的项目，拖动红色框选定范围后点击「测量」。",
                FontSize = 11,
                Foreground = Hex("#4B3F14"),
                TextWrapping = TextWrapping.Wrap
            }
        };
        DockPanel.SetDock(guideStrip, Dock.Top); dock.Children.Add(guideStrip);

        // Bottom Dark Control Area
        var controlArea = new Border { Background = Hex("#464B53"), BorderBrush = Hex("#2A2D33"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(5) };
        var controlStack = new StackPanel();
        var primaryRow = new Grid { Height = 50 };
        primaryRow.ColumnDefinitions.Add(new ColumnDefinition());
        primaryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
        primaryRow.ColumnDefinitions.Add(new ColumnDefinition());
        _run.Style = (Style)Application.Current.FindResource("DarkMeasureButton");
        primaryRow.Children.Add(_run);
        var lcd = new Border { Background = Hex("#0D1014"), BorderBrush = Hex("#23272E"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(4, 2, 4, 2) };
        var lcdStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; lcdStack.Children.Add(_lcdStatus); lcdStack.Children.Add(_lcdSub); lcd.Child = lcdStack;
        Grid.SetColumn(lcd, 2); primaryRow.Children.Add(lcd);
        controlStack.Children.Add(primaryRow);

        var subRow = new Grid { Height = 28, Margin = new Thickness(0, 4, 0, 0) };
        subRow.ColumnDefinitions.Add(new ColumnDefinition()); subRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
        subRow.ColumnDefinitions.Add(new ColumnDefinition());
        var defaultsBtn = new Button { Content = "返回规定值", Style = (Style)Application.Current.FindResource("DarkSubButton"), Margin = new Thickness(0) }; defaultsBtn.Click += Defaults;
        var exportSubBtn = new Button { Content = "导出 CSV", Style = (Style)Application.Current.FindResource("DarkSubButton"), Margin = new Thickness(0) }; exportSubBtn.Click += Export;
        subRow.Children.Add(defaultsBtn);
        Grid.SetColumn(exportSubBtn, 2); subRow.Children.Add(exportSubBtn);
        controlStack.Children.Add(subRow);
        controlArea.Child = controlStack;
        DockPanel.SetDock(controlArea, Dock.Bottom); dock.Children.Add(controlArea);

        // Middle Scrollable Panel: Part A (3 Dark Control Cards) + Part B (7 Purple Measurement Cards)
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(5, 5, 5, 6) };
        scroll.Content = _parameters; dock.Children.Add(scroll);

        BuildPartAControlCards();
        BuildPartBPurpleCards();

        // Bottom Status Bar
        var statusBar = new Border { Padding = new Thickness(10, 0, 10, 0), Child = _status, Background = Hex("#DFE3E8"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(0, 1, 0, 0) };
        Grid.SetRow(statusBar, 2); root.Children.Add(statusBar);

        WireEvents();
        TryApplyMachineDefaultCalibration(silent: true);
        UpdateCalibrationUi();
        _focusCombo.ItemsSource = new[] { new FocusOption("", "显示全部") };
        _focusCombo.SelectedIndex = 0;
        Closing += CloseWindow;
        _run.IsEnabled = false;
        if (initialImage is not null) Loaded += async (_, _) => await Guard(() => LoadImage(initialImage));
    }

    private void BuildPartAControlCards()
    {
        // Note: 测量设定数据切换 card hidden in Trial Edition until real program overlay comparison lands (Batch 3).

        // 1. 附加信息 (collapsed by default)
        var infoGrid = new Grid();
        infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AddInfoRow(infoGrid, 0, "批号", _lotBox);
        AddInfoRow(infoGrid, 1, "串行计数器", _serialBox);
        AddInfoRow(infoGrid, 2, "担当者", _operatorBox);
        _parameters.Children.Add(DarkControlCard("附加信息", infoGrid, defaultExpanded: false));

        // 2. 要素生成参数设置 (collapsed by default)
        var genStack = new StackPanel();
        genStack.Children.Add(BuildElementGenRow("线", _maxLinesBox, _lineThreshSlider, "直线长度阈值（左细右粗）"));
        genStack.Children.Add(new Border { Height = 1, Background = Hex("#DDE2E8"), Margin = new Thickness(0, 4, 0, 5) });
        genStack.Children.Add(BuildElementGenRow("圆", _maxCirclesBox, _circleThreshSlider, "最小圆径阈值（左细右粗）"));
        genStack.Children.Add(new Border { Height = 1, Background = Hex("#DDE2E8"), Margin = new Thickness(0, 4, 0, 5) });
        genStack.Children.Add(BuildElementGenRow("圆弧", _maxArcsBox, _arcThreshSlider, "圆弧长度阈值（左细右粗）"));
        genStack.Children.Add(new TextBlock { Text = "最大数量范围：0～99", FontSize = 10, Foreground = Hex("#6B7280"), Margin = new Thickness(0, 4, 0, 0) });
        _parameters.Children.Add(DarkControlCard("要素生成参数设置", genStack, defaultExpanded: false));

        // 3. 结果显示、输出 (expanded by default)
        var outStack = new StackPanel();
        outStack.Children.Add(_focusCombo);
        outStack.Children.Add(_saveCsv);
        var csvRow = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        var browseBtn = new Button { Content = "参照…", Padding = new Thickness(8, 2, 8, 2), FontSize = 11, Margin = new Thickness(0, 0, 6, 0) };
        browseBtn.Click += BrowseCsv;
        DockPanel.SetDock(browseBtn, Dock.Left);
        csvRow.Children.Add(browseBtn);
        csvRow.Children.Add(_csvPathLabel);
        outStack.Children.Add(csvRow);

        _calibBadge = new Border
        {
            Background = Hex("#E8EEF5"),
            BorderBrush = Hex("#C4D0DE"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(7, 3, 7, 3),
            Child = _calibBadgeText
        };
        outStack.Children.Add(_calibBadge);
        _parameters.Children.Add(DarkControlCard("结果显示、输出", outStack, defaultExpanded: true));
    }

    private void BuildPartBPurpleCards()
    {
        // 1. 宽度测量
        var wBody = new StackPanel();
        wBody.Children.Add(SubLabel("指定测量方向"));
        var wDirRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        _chkWidthH.Margin = new Thickness(0, 0, 14, 0);
        wDirRow.Children.Add(_chkWidthH);
        wDirRow.Children.Add(_chkWidthV);
        wBody.Children.Add(wDirRow);
        wBody.Children.Add(SubLabel("测量组合"));
        wBody.Children.Add(_chkWidthMaxOnly);
        _parameters.Children.Add(PurpleMeasureCard("width", _chkWidth, "宽度测量", "tool-width", wBody, defaultExpanded: false));

        // 2. 高度差测量
        var sBody = new StackPanel();
        sBody.Children.Add(SubLabel("指定测量方向"));
        var sDirRow = new StackPanel { Orientation = Orientation.Horizontal };
        _chkStepH.Margin = new Thickness(0, 0, 14, 0);
        sDirRow.Children.Add(_chkStepH);
        sDirRow.Children.Add(_chkStepV);
        sBody.Children.Add(sDirRow);
        _parameters.Children.Add(PurpleMeasureCard("step", _chkStep, "高度差测量", "tool-line-line", sBody, defaultExpanded: false));

        // 3. 孔、环测量
        var hBody = new StackPanel();
        hBody.Children.Add(SubLabel("指定测量项目"));
        hBody.Children.Add(_chkHoleDia);
        hBody.Children.Add(_chkHoleCirc);
        hBody.Children.Add(_chkHoleConc);
        _parameters.Children.Add(PurpleMeasureCard("hole", _chkHole, "孔、环测量", "tool-circle", hBody, defaultExpanded: false));

        // 4. 孔间距测量
        var pBody = new StackPanel();
        pBody.Children.Add(SubLabel("指定测量方向"));
        var pRow = new WrapPanel();
        _chkPitchDirect.Margin = new Thickness(0, 0, 12, 2);
        _chkPitchH.Margin = new Thickness(0, 0, 12, 2);
        pRow.Children.Add(_chkPitchDirect);
        pRow.Children.Add(_chkPitchH);
        pRow.Children.Add(_chkPitchV);
        pBody.Children.Add(pRow);
        _parameters.Children.Add(PurpleMeasureCard("pitch", _chkPitch, "孔间距测量", "tool-circle-circle", pBody, defaultExpanded: false));

        // 5. 孔位置测量
        var hpBody = new StackPanel();
        hpBody.Children.Add(SubLabel("指定测量方向（自动基准边）"));
        var hpRow = new StackPanel { Orientation = Orientation.Horizontal };
        _chkHolePosH.Margin = new Thickness(0, 0, 14, 0);
        hpRow.Children.Add(_chkHolePosH);
        hpRow.Children.Add(_chkHolePosV);
        hpBody.Children.Add(hpRow);
        _parameters.Children.Add(PurpleMeasureCard("hole-pos", _chkHolePos, "孔位置测量", "tool-circle-line", hpBody, defaultExpanded: false));

        // 6. R 测量 (no sub-options)
        _parameters.Children.Add(PurpleMeasureCard("arc-r", _chkArcR, "R 测量", "tool-arc", subOptions: null, defaultExpanded: false));

        // 7. 角度测量
        var aBody = new StackPanel();
        aBody.Children.Add(SubLabel("指定测量位置"));
        aBody.Children.Add(_chkAngleAdj);
        aBody.Children.Add(_chkAngleOpp);
        _parameters.Children.Add(PurpleMeasureCard("angle", _chkAngle, "角度测量", "tool-angle", aBody, defaultExpanded: false));
    }

    private Border DarkControlCard(string title, UIElement body, bool defaultExpanded)
    {
        var outer = new Border
        {
            Background = Hex("#F3F5F8"),
            BorderBrush = Hex("#A9B2BD"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 5)
        };
        var stack = new StackPanel();
        var chevron = new TextBlock
        {
            Text = defaultExpanded ? "▾" : "▸",
            Foreground = Brushes.White,
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var chevronCircle = new Border
        {
            Width = 17, Height = 17, CornerRadius = new CornerRadius(9),
            Background = Hex("#2E333B"), BorderBrush = Hex("#8D97A5"), BorderThickness = new Thickness(1),
            Child = chevron
        };
        var hdrDock = new DockPanel();
        DockPanel.SetDock(chevronCircle, Dock.Right);
        hdrDock.Children.Add(chevronCircle);
        hdrDock.Children.Add(new TextBlock
        {
            Text = title, Foreground = Brushes.White, FontSize = 11.5, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        var header = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(92, 98, 108), Color.FromRgb(64, 70, 79), 90),
            Padding = new Thickness(8, 4, 6, 4),
            Cursor = Cursors.Hand,
            Child = hdrDock
        };
        var bodyHost = new Border
        {
            Padding = new Thickness(8, 6, 8, 6),
            Child = body,
            Visibility = defaultExpanded ? Visibility.Visible : Visibility.Collapsed
        };
        header.MouseLeftButtonUp += (_, _) =>
        {
            var expand = bodyHost.Visibility != Visibility.Visible;
            bodyHost.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            chevron.Text = expand ? "▾" : "▸";
        };
        stack.Children.Add(header);
        stack.Children.Add(bodyHost);
        outer.Child = stack;
        return outer;
    }

    private Border PurpleMeasureCard(string cardKey, CheckBox mainCheck, string title, string iconName, UIElement? subOptions, bool defaultExpanded = false)
    {
        var outer = new Border
        {
            Background = Hex("#F5F1FB"),
            BorderBrush = Hex("#B9A5DC"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 4)
        };
        var stack = new StackPanel();
        var hdrGrid = new Grid();
        hdrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // checkbox
        hdrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // icon tile
        hdrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // title
        hdrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // count badge
        hdrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // chevron

        mainCheck.Margin = new Thickness(0, 0, 5, 0);
        mainCheck.VerticalAlignment = VerticalAlignment.Center;
        hdrGrid.Children.Add(mainCheck);

        var iconTile = new Border
        {
            Width = 22, Height = 18, CornerRadius = new CornerRadius(2),
            Background = Brushes.White, BorderBrush = Hex("#6C4AA8"), BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = InstrumentIcons.Create(iconName, 14)
        };
        Grid.SetColumn(iconTile, 1); hdrGrid.Children.Add(iconTile);

        var titleText = new TextBlock
        {
            Text = title, Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(titleText, 2); hdrGrid.Children.Add(titleText);

        var countText = new TextBlock
        {
            Text = "", Foreground = Hex("#F3ECFF"), FontSize = 10.5, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 6, 0)
        };
        _cardCountBadges[cardKey] = countText;
        Grid.SetColumn(countText, 3); hdrGrid.Children.Add(countText);

        Border? bodyHost = null;
        if (subOptions is not null)
        {
            var chevron = new TextBlock
            {
                Text = defaultExpanded ? "▾" : "▸",
                Foreground = Hex("#6B47A6"),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var chevronBtn = new Border
            {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(9),
                Background = Hex("#EFE8FA"), BorderBrush = Hex("#6B47A6"), BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = chevron
            };
            Grid.SetColumn(chevronBtn, 4); hdrGrid.Children.Add(chevronBtn);

            bodyHost = new Border
            {
                Background = Hex("#F5F1FB"),
                BorderBrush = Hex("#DDD2F0"),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(10, 6, 8, 6),
                Child = subOptions,
                Visibility = defaultExpanded ? Visibility.Visible : Visibility.Collapsed
            };

            void Toggle()
            {
                var expand = bodyHost.Visibility != Visibility.Visible;
                bodyHost.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
                chevron.Text = expand ? "▾" : "▸";
            }

            chevronBtn.MouseLeftButtonUp += (_, e) => { Toggle(); e.Handled = true; };
            titleText.Cursor = Cursors.Hand;
            titleText.MouseLeftButtonUp += (_, e) => { Toggle(); e.Handled = true; };
            iconTile.Cursor = Cursors.Hand;
            iconTile.MouseLeftButtonUp += (_, e) => { Toggle(); e.Handled = true; };
        }

        var header = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(148, 114, 206), Color.FromRgb(124, 88, 184), 90),
            Padding = new Thickness(7, 4, 6, 4),
            Child = hdrGrid
        };
        stack.Children.Add(header);
        if (bodyHost is not null) stack.Children.Add(bodyHost);
        outer.Child = stack;
        return outer;
    }

    private static UIElement BuildElementGenRow(string label, TextBox countBox, Slider slider, string tip)
    {
        var wrap = new StackPanel();
        wrap.Children.Add(new TextBlock { Text = label, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1F252E"), Margin = new Thickness(0, 0, 0, 2) });
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(98) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftStack = new StackPanel();
        leftStack.Children.Add(new TextBlock { Text = "最大", FontSize = 10, Foreground = Hex("#5B6572") });
        var cntRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        cntRow.Children.Add(countBox);
        cntRow.Children.Add(new TextBlock { Text = "个", FontSize = 11, Foreground = Hex("#374151"), Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        leftStack.Children.Add(cntRow);
        g.Children.Add(leftStack);

        var rightStack = new StackPanel { ToolTip = tip };
        rightStack.Children.Add(new TextBlock { Text = "检测阈值", FontSize = 10, Foreground = Hex("#5B6572") });
        rightStack.Children.Add(slider);
        var ends = new DockPanel();
        var coarse = new TextBlock { Text = "粗", FontSize = 9.5, Foreground = Hex("#64748B") };
        DockPanel.SetDock(coarse, Dock.Right);
        ends.Children.Add(coarse);
        ends.Children.Add(new TextBlock { Text = "细", FontSize = 9.5, Foreground = Hex("#64748B") });
        rightStack.Children.Add(ends);
        Grid.SetColumn(rightStack, 2); g.Children.Add(rightStack);

        wrap.Children.Add(g);
        return wrap;
    }

    private void WireEvents()
    {
        // Canvas ROI handle dragging & drawing
        _canvas.RegionEdited += (id, _, x1, y1, x2, y2) =>
        {
            if (id != "roi") return;
            _roiX1 = Math.Min(x1, x2); _roiY1 = Math.Min(y1, y2);
            _roiX2 = Math.Max(x1, x2); _roiY2 = Math.Max(y1, y2);
            _useRoi = true;
            InvalidateResults();
            _canvas.SelectedId = "roi";
            _status.Text = $"已调整测量范围（{_roiX2 - _roiX1:0} × {_roiY2 - _roiY1:0} px），点击「测量」执行。";
        };
        _canvas.RegionDrawn += (_, x1, y1, x2, y2) =>
        {
            _roiX1 = Math.Min(x1, x2); _roiY1 = Math.Min(y1, y2);
            _roiX2 = Math.Max(x1, x2); _roiY2 = Math.Max(y1, y2);
            _useRoi = true;
            _canvas.DrawingTool = "select";
            InvalidateResults();
            _canvas.SelectedId = "roi";
        };

        // Table & canvas selection sync
        _results.SelectionChanged += (_, _) =>
        {
            if (_results.SelectedItem is AutoResultRow row)
            {
                _selectedResultId = row.Id;
                _canvas.SelectedId = row.Id;
                _removeItemBtn.IsEnabled = !_busy;
            }
            else
            {
                _selectedResultId = "";
                if (_canvas.SelectedId != "roi") _canvas.SelectedId = "";
                _removeItemBtn.IsEnabled = false;
            }
        };
        _canvas.OverlaySelected += id =>
        {
            _selectedResultId = id ?? "";
            if (_selectedResultId != "roi" && _results.ItemsSource is IEnumerable<AutoResultRow> rows)
                _results.SelectedItem = rows.FirstOrDefault(r => r.Id == _selectedResultId);
            _removeItemBtn.IsEnabled = !_busy && !string.IsNullOrEmpty(_selectedResultId) && _selectedResultId != "roi";
        };

        // Focus ComboBox (inspect single measurement cleanly)
        _focusCombo.SelectionChanged += (_, _) =>
        {
            if (!_updatingFocus) RefreshCanvasOnly();
        };

        // Element generation parameters invalidate previous run
        foreach (var box in new[] { _maxLinesBox, _maxCirclesBox, _maxArcsBox })
            box.TextChanged += (_, _) => { if (!_loading) InvalidateResults(); };
        _lineThreshSlider.ValueChanged += (_, _) => { if (!_loading) { _overrideMinLineLen = null; InvalidateResults(); } };
        _circleThreshSlider.ValueChanged += (_, _) => { if (!_loading) { _overrideMinDia = null; InvalidateResults(); } };
        _arcThreshSlider.ValueChanged += (_, _) => { if (!_loading) { _overrideMinArcLen = null; InvalidateResults(); } };

        // Instant live filtering on ALL 7 purple measurement cards & sub-options (no re-measurement!)
        foreach (var cb in new[]
        {
            _chkWidth, _chkWidthH, _chkWidthV, _chkWidthMaxOnly,
            _chkStep, _chkStepH, _chkStepV,
            _chkHole, _chkHoleDia, _chkHoleCirc, _chkHoleConc,
            _chkPitch, _chkPitchDirect, _chkPitchH, _chkPitchV,
            _chkHolePos, _chkHolePosH, _chkHolePosV,
            _chkArcR,
            _chkAngle, _chkAngleAdj, _chkAngleOpp
        })
        {
            cb.Checked += (_, _) => { if (!_loading) RefreshResults(); };
            cb.Unchecked += (_, _) => { if (!_loading) RefreshResults(); };
        }

        _run.Click += async (_, _) => await Guard(Measure);
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.F5) { e.Handled = true; await Guard(Measure); }
            else if (e.Key == Key.Escape)
            {
                _canvas.DrawingTool = "select";
                _canvas.PanMode = false;
                _panToggle.IsChecked = false;
                _status.Text = "已退出平移模式。";
                e.Handled = true;
            }
            else if (e.Key == Key.Home && Keyboard.FocusedElement is not TextBox)
            {
                e.Handled = true;
                _canvas.FitToView();
            }
            else if (e.Key == Key.Delete && Keyboard.FocusedElement is not TextBox && !string.IsNullOrEmpty(_selectedResultId) && _selectedResultId != "roi")
            {
                e.Handled = true;
                RemoveSelectedDetection();
            }
        };
    }

    private static TextBox SmallBox(string value) => new() { Text = value, Padding = new Thickness(5, 2, 5, 2), Margin = new Thickness(0, 2, 0, 2), FontSize = 11.5 };
    private static TextBox CountBox(string value) => new() { Text = value, Width = 54, Padding = new Thickness(5, 2, 5, 2), Margin = new Thickness(0, 2, 0, 0), FontSize = 11.5, HorizontalContentAlignment = HorizontalAlignment.Right };
    private static Slider CreateSlider(double min, double max, double val) => new() { Minimum = min, Maximum = max, Value = val, IsSnapToTickEnabled = true, TickFrequency = 1, Margin = new Thickness(0, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private static CheckBox HeaderCheck(bool isChecked) => new() { IsChecked = isChecked, VerticalAlignment = VerticalAlignment.Center };
    private static CheckBox SubCheck(string text, bool isChecked) => new() { Content = text, IsChecked = isChecked, FontSize = 11.5, Foreground = Hex("#2B2638"), Margin = new Thickness(0, 1, 0, 2) };
    private static TextBlock SubLabel(string text) => new() { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#5D4C7A"), Margin = new Thickness(0, 0, 0, 3) };
    private static void Add(Panel panel, string text, RoutedEventHandler handler) { var b = new Button { Content = text, Style = (Style)Application.Current.FindResource("FlatToolbarButton") }; b.Click += handler; panel.Children.Add(b); }
    private static void AddSep(Panel panel) => panel.Children.Add(new Border { Width = 1, Background = Hex("#B4BCC6"), Margin = new Thickness(5, 6, 5, 6) });
    private static void AddInfoRow(Grid grid, int row, string label, Control input)
    {
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var tb = new TextBlock { Text = label, FontSize = 11, Foreground = Hex("#374151"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 6, 2) };
        Grid.SetRow(tb, row); Grid.SetColumn(tb, 0); grid.Children.Add(tb);
        Grid.SetRow(input, row); Grid.SetColumn(input, 1); grid.Children.Add(input);
    }
    private void Column(string title, string path, double width, bool star = false) =>
        _results.Columns.Add(new DataGridTextColumn { Header = title, Binding = new System.Windows.Data.Binding(path), Width = star ? new DataGridLength(width, DataGridLengthUnitType.Star) : new DataGridLength(width) });
    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static int ParseCount(TextBox box, string label)
    {
        if (!int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var val) || val < 0 || val > 99)
            throw new ArgumentException($"{label}须为 0～99 的整数。");
        return val;
    }

    private void TryApplyMachineDefaultCalibration(bool silent)
    {
        try
        {
            var st = LocalSettingsStore.Load(_settingsPath);
            if (MachineCalibrationStore.TryLoadDefault(st, FlashMeasure.Core.Hardware.OpticalLensMode.WideField, out var defCal, out _, ignoreAutoApplyFlag: !silent) && defCal is not null)
            {
                _calibration = defCal;
                if (!silent)
                {
                    UpdateCalibrationUi();
                    InvalidateResults();
                    _status.Text = $"已载入本机广视野出厂默认标定（单位 {defCal.Unit}）。";
                }
            }
            else if (!silent)
            {
                UiDialog.Show(this, "当前尚未配置本机广视野出厂默认标定；请先在「标定」或「选项设定」中设置。", "本机默认标定", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            if (!silent) UiDialog.Show(this, "读取本机默认标定失败：" + ex.Message, "本机默认标定", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void LoadMachineDefaultCalibrationClick(object sender, RoutedEventArgs e) => TryApplyMachineDefaultCalibration(silent: false);

    private void UpdateCalibrationUi()
    {
        var cal = _calibration is { Method: not "none" } c ? c : null;
        var unit = cal?.Unit ?? "px";
        var sourceLabel = cal?.CalibrationSource switch
        {
            MachineCalibrationStore.WideFieldSourceTag => "本机出厂标定 · 广视野",
            MachineCalibrationStore.HighPrecisionSourceTag => "本机出厂标定 · 高精度",
            _ => cal is not null ? $"已标定 · {cal.Method}" : ""
        };
        _calibBadgeText.Text = cal is not null
            ? $"单位：{cal.Unit}（{sourceLabel}）"
            : "单位：px（未标定）";
        _calibBadge.Background = cal is not null ? Hex("#E3F5EA") : Hex("#E8EEF5");
        _calibBadge.BorderBrush = cal is not null ? Hex("#8AC9A1") : Hex("#C4D0DE");
        _calibBadgeText.Foreground = cal is not null ? Hex("#166534") : Hex("#334155");
        if (_last is null) _lcdSub.Text = $"自动测量 · {unit}";
    }

    private void LoadCalibrationClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "载入标定配置文件 (.fmcal)", Filter = "标定文件|*.fmcal|所有文件|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var cal = ProgramStorage.LoadCalibration(dlg.FileName);
            _calibration = cal;
            UpdateCalibrationUi();
            InvalidateResults();
            _status.Text = $"已载入标定配置（单位 {cal.Unit}），点击「测量」即可输出物理尺寸。";
        }
        catch (Exception ex)
        {
            UiDialog.Show(this, "载入标定失败：" + ex.Message, "载入标定", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private AutomaticMeasurementOptions Options()
    {
        var maxLines = ParseCount(_maxLinesBox, "线最大数量");
        var maxCircles = ParseCount(_maxCirclesBox, "圆最大数量");
        var maxArcs = ParseCount(_maxArcsBox, "圆弧最大数量");
        var minLineLen = _overrideMinLineLen ?? _lineThreshSlider.Value;
        var minDia = _overrideMinDia ?? _circleThreshSlider.Value;
        var minArcLen = _overrideMinArcLen ?? _arcThreshSlider.Value;
        return new AutomaticMeasurementOptions
        {
            DetectionMode = _detectionMode,
            DetectCircles = _detectCirclesOpt && maxCircles > 0,
            DetectLines = _detectLinesOpt && maxLines > 0,
            DetectArcs = _detectArcsOpt && maxArcs > 0,
            MinimumLineLength = minLineLen,
            MinimumArcLength = minArcLen,
            MaximumLines = maxLines,
            MaximumArcs = maxArcs,
            MaximumCircles = maxCircles,
            Polarity = _polarityOpt,
            Threshold = _thresholdOpt,
            MinimumDiameter = minDia,
            MaximumDiameter = Math.Max(_maxDiameterOpt, minDia + 20),
            MinimumCircularity = _minCircularityOpt,
            MinimumInnerOuterRatio = _minInnerOuterRatioOpt,
            EdgeThreshold = _edgeThresholdOpt,
            IncludeCenterDistances = _includeCenterDistancesOpt,
            UseRoi = _useRoi,
            X1 = _roiX1, Y1 = _roiY1, X2 = _roiX2, Y2 = _roiY2,
            Calibration = _calibration
        };
    }

    private async Task Guard(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        _run.IsEnabled = false; _parameters.IsEnabled = false; _toolbar.IsEnabled = false; _canvas.IsEnabled = false;
        _convertBtn.IsEnabled = false; _reportBtn.IsEnabled = false; _removeItemBtn.IsEnabled = false;
        try { await action(); }
        catch (Exception error)
        {
            if (_summary.Text == "测量中") _summary.Text = "未完成";
            _status.Text = "操作未完成：" + error.Message;
            UiDialog.Show(this, error.Message, "自动测量");
        }
        finally
        {
            _busy = false;
            _run.IsEnabled = _imagePath.Length > 0;
            _parameters.IsEnabled = true;
            _toolbar.IsEnabled = true;
            _canvas.IsEnabled = true;
            UpdateResultActionButtons();
        }
    }

    private void UpdateResultActionButtons()
    {
        if (_last is null)
        {
            _convertBtn.IsEnabled = false;
            _reportBtn.IsEnabled = false;
            _removeItemBtn.IsEnabled = false;
            return;
        }
        var items = ActiveVisibleResults();
        var hasValidResults = items.Any(i => i.Verdict == "OK");
        _convertBtn.IsEnabled = !_busy && hasValidResults;
        _reportBtn.IsEnabled = !_busy && items.Count > 0;
        _removeItemBtn.IsEnabled = !_busy && !string.IsNullOrEmpty(_selectedResultId) && items.Any(i => i.ItemId == _selectedResultId);
    }

    private async void ChooseImage(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Title = "选择自动测量图像", Filter = "图像|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff" };
        if (d.ShowDialog(this) == true) await Guard(() => LoadImage(d.FileName));
    }

    private static string ResolveAutoSampleImagePath()
    {
        var stamped = Path.Combine(AppContext.BaseDirectory, "samples", "stamped-part", "reference.png");
        if (File.Exists(stamped)) return stamped;
        var plate = Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "plate-ref", "reference.png");
        if (File.Exists(plate)) return plate;
        return stamped;
    }

    private async Task LoadImage(string path)
    {
        await _engine.ReadImageAsync(path);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.UriSource = new Uri(Path.GetFullPath(path));
        bitmap.EndInit();
        bitmap.Freeze();
        _imagePath = Path.GetFullPath(path);
        _run.IsEnabled = !_busy;
        _canvas.ImageSource = bitmap;
        _empty.Visibility = Visibility.Collapsed;
        ResetRoi(selectBox: true);
        Title = "自动测量 — " + Path.GetFileName(path);
        _status.Text = "图像已载入。可拖动红色测量框调整范围，勾选右侧测量类别后点击「测量」(F5)。";
    }

    private void ResetRoi(bool selectBox = false)
    {
        var w = _canvas.ImageSource?.PixelWidth ?? 1;
        var h = _canvas.ImageSource?.PixelHeight ?? 1;
        _roiX1 = Math.Min(2, Math.Max(0, w - 1));
        _roiY1 = Math.Min(2, Math.Max(0, h - 1));
        _roiX2 = Math.Max(_roiX1 + 1, w - 2);
        _roiY2 = Math.Max(_roiY1 + 1, h - 2);
        _useRoi = false;
        InvalidateResults();
        if (selectBox && _canvas.ImageSource is not null) _canvas.SelectedId = "roi";
    }

    private void InvalidateResults()
    {
        _last = null;
        _excludedIds.Clear();
        _selectedResultId = "";
        _convertBtn.IsEnabled = false;
        _reportBtn.IsEnabled = false;
        _removeItemBtn.IsEnabled = false;
        _results.ItemsSource = null;
        _summary.Text = "尚未按当前参数测量";
        _lcdStatus.Text = "待测量";
        _lcdStatus.Foreground = Hex("#38BDF8");
        UpdateCalibrationUi();
        UpdateCategoryCountBadges();
        RefreshResults();
    }

    private string CategoryOf(ItemResult item)
    {
        if (_last is not null && _last.ItemCategories.TryGetValue(item.ItemId, out var cat)) return cat;
        return item.Kind switch
        {
            MeasurementKind.Circle => "hole-diameter",
            MeasurementKind.Arc => "arc-r",
            MeasurementKind.Line => "base-line",
            MeasurementKind.Circularity => "hole-circularity",
            MeasurementKind.Concentricity => "hole-concentricity",
            MeasurementKind.Angle => "angle-adj",
            MeasurementKind.Distance => "pitch-direct",
            _ => "other"
        };
    }

    private static string CategoryDisplayLabel(string cat) => cat switch
    {
        "width-h" => "横向宽度",
        "width-v" => "纵向宽度",
        "step-h" => "横向高度差",
        "step-v" => "纵向高度差",
        "hole-diameter" => "孔外径",
        "hole-circularity" => "真圆度",
        "hole-concentricity" => "同心度",
        "pitch-direct" => "孔直线距",
        "pitch-h" => "横向孔距",
        "pitch-v" => "纵向孔距",
        "hole-pos-h" => "横向孔位置",
        "hole-pos-v" => "纵向孔位置",
        "arc-r" => "R 半径",
        "angle-adj" => "相邻角度",
        "angle-opp" => "相对角度",
        _ => "尺寸"
    };

    private bool IsItemCategoryActive(ItemResult item)
    {
        if (_last is null) return false;
        var cat = CategoryOf(item);
        return cat switch
        {
            "base-line" => false, // Base reference edges are never shown as noisy dimension rows
            "width-h" => _chkWidth.IsChecked == true && _chkWidthH.IsChecked == true && (_chkWidthMaxOnly.IsChecked != true || _last.MaxWidthIds.Contains(item.ItemId)),
            "width-v" => _chkWidth.IsChecked == true && _chkWidthV.IsChecked == true && (_chkWidthMaxOnly.IsChecked != true || _last.MaxWidthIds.Contains(item.ItemId)),
            "step-h" => _chkStep.IsChecked == true && _chkStepH.IsChecked == true,
            "step-v" => _chkStep.IsChecked == true && _chkStepV.IsChecked == true,
            "hole-diameter" => _chkHole.IsChecked == true && _chkHoleDia.IsChecked == true,
            "hole-circularity" => _chkHole.IsChecked == true && _chkHoleCirc.IsChecked == true,
            "hole-concentricity" => _chkHole.IsChecked == true && _chkHoleConc.IsChecked == true,
            "pitch-direct" => _chkPitch.IsChecked == true && _chkPitchDirect.IsChecked == true,
            "pitch-h" => _chkPitch.IsChecked == true && _chkPitchH.IsChecked == true,
            "pitch-v" => _chkPitch.IsChecked == true && _chkPitchV.IsChecked == true,
            "hole-pos-h" => _chkHolePos.IsChecked == true && _chkHolePosH.IsChecked == true,
            "hole-pos-v" => _chkHolePos.IsChecked == true && _chkHolePosV.IsChecked == true,
            "arc-r" => _chkArcR.IsChecked == true,
            "angle-adj" => _chkAngle.IsChecked == true && _chkAngleAdj.IsChecked == true,
            "angle-opp" => _chkAngle.IsChecked == true && _chkAngleOpp.IsChecked == true,
            _ => true
        };
    }

    private List<ItemResult> ActiveVisibleResults()
    {
        if (_last is null) return [];
        return _last.Measurement.Items
            .Where(i => !_excludedIds.Contains(i.ItemId) && IsItemCategoryActive(i))
            .ToList();
    }

    private void UpdateCategoryCountBadges()
    {
        foreach (var kv in _cardCountBadges) kv.Value.Text = "";
        if (_last is null) return;
        // Badge counts strictly match the active visible items in the bottom results table;
        // checked categories with 0 matches explicitly show "0 项" so they are never confused with unchecked cards.
        var items = ActiveVisibleResults();
        void SetBadge(string key, bool isChecked, Func<string, bool> match)
        {
            if (!_cardCountBadges.TryGetValue(key, out var tb)) return;
            var n = items.Count(i => match(CategoryOf(i)));
            if (n > 0)
            {
                tb.Text = $"{n} 项";
                tb.Foreground = Hex("#F3ECFF");
            }
            else if (isChecked)
            {
                tb.Text = "0 项";
                tb.Foreground = Hex("#D5C4EE");
            }
            else
            {
                tb.Text = "";
            }
        }
        SetBadge("width", _chkWidth.IsChecked == true, c => c is "width-h" or "width-v");
        SetBadge("step", _chkStep.IsChecked == true, c => c is "step-h" or "step-v");
        SetBadge("hole", _chkHole.IsChecked == true, c => c is "hole-diameter" or "hole-circularity" or "hole-concentricity");
        SetBadge("pitch", _chkPitch.IsChecked == true, c => c is "pitch-direct" or "pitch-h" or "pitch-v");
        SetBadge("hole-pos", _chkHolePos.IsChecked == true, c => c is "hole-pos-h" or "hole-pos-v");
        SetBadge("arc-r", _chkArcR.IsChecked == true, c => c == "arc-r");
        SetBadge("angle", _chkAngle.IsChecked == true, c => c is "angle-adj" or "angle-opp");
    }

    private void RemoveSelectedDetection()
    {
        if (_busy || _last is null || string.IsNullOrEmpty(_selectedResultId) || _selectedResultId == "roi") return;
        var newlyExcluded = new HashSet<string>(StringComparer.Ordinal) { _selectedResultId };
        _excludedIds.Add(_selectedResultId);
        // Cascade-exclude derived measurements referencing any excluded feature
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var src in _last.GeneratedProgram.Items)
            {
                if (_excludedIds.Contains(src.Id)) continue;
                if ((!string.IsNullOrEmpty(src.ReferenceA) && newlyExcluded.Contains(src.ReferenceA)) ||
                    (!string.IsNullOrEmpty(src.ReferenceB) && newlyExcluded.Contains(src.ReferenceB)) ||
                    (!string.IsNullOrEmpty(src.ReferenceC) && newlyExcluded.Contains(src.ReferenceC)))
                {
                    _excludedIds.Add(src.Id);
                    newlyExcluded.Add(src.Id);
                    changed = true;
                }
            }
        }
        var extra = newlyExcluded.Count - 1;
        _selectedResultId = "";
        _canvas.SelectedId = "";
        _removeItemBtn.IsEnabled = false;
        RefreshResults();
        _status.Text = extra > 0
            ? $"已移除选中项及 {extra} 项关联派生尺寸（重新测量可恢复全部）。"
            : "已从本次结果中移除选中项（重新测量可恢复全部）。";
    }

    private void RefreshResults()
    {
        UpdateCategoryCountBadges();
        if (_last is null)
        {
            _updatingFocus = true;
            _focusCombo.ItemsSource = new[] { new FocusOption("", "显示全部") };
            _focusCombo.SelectedIndex = 0;
            _updatingFocus = false;
            _convertBtn.IsEnabled = false;
            _reportBtn.IsEnabled = false;
            RefreshCanvasOnly();
            return;
        }

        var items = ActiveVisibleResults();
        var prevFocusId = (_focusCombo.SelectedItem as FocusOption)?.Id ?? "";
        var focusOptions = new List<FocusOption>(items.Count + 1) { new("", $"显示全部（{items.Count} 项）") };
        for (var idx = 0; idx < items.Count; idx++)
        {
            var it = items[idx];
            var dispName = UiStrings.IsDefaultLanguage ? it.Name : FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(it.Name);
            var valTxt = it.Value is double v ? (it.Unit == "°" ? $"{F(v)}°" : $"{F(v)} {it.Unit}") : FlashMeasure.Core.Localization.LocalizationManager.VerdictDisplay("未测出");
            focusOptions.Add(new FocusOption(it.ItemId, $"[{idx + 1}] {dispName}  ({valTxt})"));
        }
        _updatingFocus = true;
        _focusCombo.ItemsSource = focusOptions;
        var keptIdx = string.IsNullOrEmpty(prevFocusId) ? 0 : focusOptions.FindIndex(o => o.Id == prevFocusId);
        _focusCombo.SelectedIndex = keptIdx >= 0 ? keptIdx : 0;
        _updatingFocus = false;

        var hasValidResults = items.Any(i => i.Verdict == "OK");
        _convertBtn.IsEnabled = !_busy && hasValidResults;
        _reportBtn.IsEnabled = !_busy && items.Count > 0;
        _results.ItemsSource = items.Select(i => new AutoResultRow(
            i.ItemId,
            UiStrings.IsDefaultLanguage ? i.Name : FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(i.Name),
            UiStrings.IsDefaultLanguage ? CategoryDisplayLabel(CategoryOf(i)) : FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(CategoryDisplayLabel(CategoryOf(i))),
            i.Value is double v ? F(v) : "—",
            i.Unit,
            UiStrings.IsDefaultLanguage ? i.Message : FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(i.Message))).ToList();

        var unit = _last.Measurement.Unit;
        if (_last.Measurement.Verdict == "OK")
        {
            _summary.Text = items.Count > 0
                ? $"已测得 {items.Count} 项尺寸（单位 {unit}）"
                : $"已识别轮廓，当前勾选类别下暂无项目（单位 {unit}）";
            _lcdStatus.Text = $"已测 {items.Count} 项";
            _lcdStatus.Foreground = Hex("#00E65B");
            _lcdSub.Text = $"{_last.Measurement.ElapsedMilliseconds:0} ms · {unit}";
            var totalCandidates = _last.Measurement.Items.Count(i => !_excludedIds.Contains(i.ItemId) && CategoryOf(i) != "base-line");
            var extraNote = totalCandidates > items.Count ? $"（全类别候选 {totalCandidates} 项）" : "";
            _status.Text = $"自动识别完成：{_last.Candidates.Count} 圆孔、{_last.DetectedLineCount} 直边、{_last.DetectedArcCount} 圆弧，当前显示 {items.Count} 项尺寸{extraNote}（单位 {unit}，未作公差判定）。用时 {_last.Measurement.ElapsedMilliseconds:0} ms。";
        }
        else
        {
            _summary.Text = "未测出：" + _last.Measurement.Message;
            _lcdStatus.Text = "未测出";
            _lcdStatus.Foreground = Hex("#F5A623");
            _lcdSub.Text = $"{_last.Measurement.ElapsedMilliseconds:0} ms · {unit}";
            _status.Text = _last.Measurement.Message + $"  用时 {_last.Measurement.ElapsedMilliseconds:0} ms。";
        }

        RefreshCanvasOnly();
    }

    private void RefreshCanvasOnly()
    {
        var overlays = new List<CanvasOverlay>();
        // Always show crisp draggable coral-red measurement range rectangle when an image is loaded
        if (_canvas.ImageSource is not null && _roiX2 > _roiX1 && _roiY2 > _roiY1)
        {
            var roiLabel = _last is null ? (_useRoi ? UiStrings.L("限定测量范围 (ROI)", "ROI Range") : UiStrings.L("全图测量（拖动限定 ROI）", "Full FOV (Drag to Set ROI)")) : "";
            overlays.Add(new CanvasOverlay(
                "roi", "template", _roiX1, _roiY1, _roiX2, _roiY2,
                roiLabel, "NG", CanEditRoi: true));
        }

        if (_last is null)
        {
            _canvas.Overlays = overlays;
            return;
        }

        var items = ActiveVisibleResults();
        var focusedId = (_focusCombo.SelectedItem as FocusOption)?.Id ?? "";
        var drawList = string.IsNullOrEmpty(focusedId)
            ? items
            : items.Where(i => i.ItemId == focusedId).ToList();

        // Subtle thin cyan reference lines (NO labels so viewport stays clean)
        var anyLineCategory = _chkWidth.IsChecked == true || _chkStep.IsChecked == true || _chkHolePos.IsChecked == true || _chkAngle.IsChecked == true;
        if (string.IsNullOrEmpty(focusedId))
        {
            if (anyLineCategory)
            {
                foreach (var baseLine in _last.Measurement.Items.Where(i => !_excludedIds.Contains(i.ItemId) && CategoryOf(i) == "base-line" && i.Geometry.Count >= 2))
                {
                    overlays.Add(new CanvasOverlay(
                        baseLine.ItemId, "line",
                        baseLine.Geometry[0].X, baseLine.Geometry[0].Y,
                        baseLine.Geometry[1].X, baseLine.Geometry[1].Y,
                        "", "REF"));
                }
            }
        }
        else
        {
            // When focusing a single measurement, also show its referenced base features subtly without labels
            var srcItem = _last.GeneratedProgram.Items.FirstOrDefault(p => p.Id == focusedId);
            if (srcItem is not null)
            {
                foreach (var refId in new[] { srcItem.ReferenceA, srcItem.ReferenceB }.Where(id => !string.IsNullOrWhiteSpace(id)))
                {
                    var refRes = _last.Measurement.Items.FirstOrDefault(r => r.ItemId == refId && r.Geometry.Count > 0);
                    if (refRes is null) continue;
                    var ra = refRes.Geometry[0];
                    var rb = refRes.Geometry.Count > 1 ? refRes.Geometry[1] : ra;
                    var isCirc = refRes.Kind is MeasurementKind.Circle or MeasurementKind.Arc;
                    overlays.Add(new CanvasOverlay(
                        refRes.ItemId + "#ref",
                        refRes.Kind == MeasurementKind.Arc ? "arc" : isCirc ? "circle" : "line",
                        ra.X, ra.Y, isCirc ? ra.X + refRes.Radius : rb.X, isCirc ? ra.Y : rb.Y,
                        "", "REF", null,
                        refRes.Kind == MeasurementKind.Arc ? refRes.StartAngleDegrees : null,
                        refRes.Kind == MeasurementKind.Arc ? refRes.EndAngleDegrees : null));
                }
            }
        }

        // Draw all active engineering measurements with crisp green labels
        foreach (var i in drawList)
        {
            if (i.Geometry.Count == 0) continue;
            var a = i.Geometry[0];
            var b = i.Geometry.Count > 1 ? i.Geometry[1] : a;
            var isCircular = i.Kind is MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.Circularity;
            var ovKind = i.Kind == MeasurementKind.Arc ? "arc"
                : isCircular ? "circle"
                : i.Kind is MeasurementKind.Distance or MeasurementKind.Angle or MeasurementKind.Concentricity ? "dimension"
                : "line";
            var ovStatus = i.Verdict == "OK" ? "OK" : i.Verdict;
            var valLabel = i.Value is double v
                ? (i.Unit == "°" ? $"{F(v)}°" : $"{F(v)} {i.Unit}")
                : FlashMeasure.Core.Localization.LocalizationManager.VerdictDisplay("未测出");
            var dispName = UiStrings.IsDefaultLanguage ? i.Name : FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(i.Name);
            var pts = i.Kind is MeasurementKind.Circle or MeasurementKind.Arc
                ? i.EdgePoints.Select(p => new Point(p.X, p.Y)).ToList()
                : null;
            overlays.Add(new CanvasOverlay(
                i.ItemId, ovKind,
                a.X, a.Y,
                isCircular ? a.X + i.Radius : b.X,
                isCircular ? a.Y : b.Y,
                dispName + " " + valLabel, ovStatus,
                pts,
                i.Kind == MeasurementKind.Arc ? i.StartAngleDegrees : null,
                i.Kind == MeasurementKind.Arc ? i.EndAngleDegrees : null));
        }

        _canvas.Overlays = overlays;
    }

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        if (!_busy && e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Any(f => Path.GetExtension(f).ToLowerInvariant() is ".png" or ".bmp" or ".jpg" or ".jpeg" or ".tif" or ".tiff" or ".fmcal"))
        {
            e.Effects = DragDropEffects.Copy;
        }
        else e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (_busy || !e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        foreach (var f in files)
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext == ".fmcal" && File.Exists(f))
            {
                try
                {
                    _calibration = ProgramStorage.LoadCalibration(f);
                    UpdateCalibrationUi(); InvalidateResults();
                    _status.Text = $"已拖入标定配置（单位 {_calibration.Unit}）。";
                }
                catch (Exception ex) { _status.Text = "标定载入失败：" + ex.Message; }
                e.Handled = true;
                return;
            }
            if (ext is ".png" or ".bmp" or ".jpg" or ".jpeg" or ".tif" or ".tiff" && File.Exists(f))
            {
                e.Handled = true;
                await Guard(() => LoadImage(f));
                return;
            }
        }
    }

    internal MeasurementProgram BuildConvertedProgram()
    {
        if (_last is null || string.IsNullOrWhiteSpace(_imagePath))
            throw new InvalidOperationException("请先执行自动测量后再转换为测量程序。");

        var visible = ActiveVisibleResults().Where(i => i.Verdict == "OK" && i.Geometry.Count > 0).ToList();
        var prog = new MeasurementProgram
        {
            Name = Path.GetFileNameWithoutExtension(_imagePath) + " · 自动生成",
            ReferenceImagePath = _imagePath,
            Calibration = _calibration is not null
                ? System.Text.Json.JsonSerializer.Deserialize<CalibrationSettings>(System.Text.Json.JsonSerializer.Serialize(_calibration, ProgramStorage.JsonOptions), ProgramStorage.JsonOptions)!
                : new CalibrationSettings()
        };

        var edgeThr = Math.Clamp(_edgeThresholdOpt, 4, 150);
        var srcById = _last.GeneratedProgram.Items.ToDictionary(i => i.Id, StringComparer.Ordinal);
        var resById = _last.Measurement.Items.ToDictionary(i => i.ItemId, StringComparer.Ordinal);
        var autoIdToNewId = new Dictionary<string, string>(StringComparer.Ordinal);

        string? EnsureBaseFeature(string autoId, bool asHelper)
        {
            if (autoIdToNewId.TryGetValue(autoId, out var existingId)) return existingId;
            if (!resById.TryGetValue(autoId, out var r) || r.Verdict != "OK" || r.Geometry.Count == 0) return null;

            if (r.Kind == MeasurementKind.Circle && r.Radius >= 3)
            {
                var c = r.Geometry[0];
                var item = new MeasurementItem
                {
                    Name = r.Name,
                    Kind = MeasurementKind.Circle,
                    HideLabel = asHelper,
                    IsAutoHelper = asHelper,
                    ShowInResults = !asHelper,
                    EvaluateTolerance = false,
                    Nominal = r.Value ?? r.Radius * 2,
                    LowerTolerance = -1,
                    UpperTolerance = 1,
                    EdgeThreshold = edgeThr,
                    EdgeTransition = "all",
                    MeasureSelect = "all",
                    Roi = new MeasurementRoi
                    {
                        CenterX = c.X, CenterY = c.Y, Radius = r.Radius,
                        SearchWidth = Math.Round(Math.Clamp(r.Radius * 0.16, 6, 18), 1)
                    }
                };
                prog.Items.Add(item);
                autoIdToNewId[autoId] = item.Id;
                return item.Id;
            }
            if (r.Kind == MeasurementKind.Arc && r.Radius >= 3)
            {
                var c = r.Geometry[0];
                srcById.TryGetValue(autoId, out var srcArc);
                var arcRoi = srcArc is not null && srcArc.Roi.Radius >= 3
                    ? new MeasurementRoi
                    {
                        CenterX = c.X, CenterY = c.Y, Radius = r.Radius,
                        SearchWidth = srcArc.Roi.SearchWidth,
                        StartAngleDegrees = srcArc.Roi.StartAngleDegrees,
                        EndAngleDegrees = srcArc.Roi.EndAngleDegrees
                    }
                    : new MeasurementRoi
                    {
                        CenterX = c.X, CenterY = c.Y, Radius = r.Radius,
                        SearchWidth = Math.Round(Math.Clamp(r.Radius * 0.16, 6, 18), 1),
                        StartAngleDegrees = r.StartAngleDegrees,
                        EndAngleDegrees = r.EndAngleDegrees
                    };
                var item = new MeasurementItem
                {
                    Name = r.Name,
                    Kind = MeasurementKind.Arc,
                    HideLabel = asHelper,
                    IsAutoHelper = asHelper,
                    ShowInResults = !asHelper,
                    EvaluateTolerance = false,
                    Nominal = r.Value ?? r.Radius,
                    LowerTolerance = -1,
                    UpperTolerance = 1,
                    EdgeThreshold = edgeThr,
                    EdgeTransition = "all",
                    MeasureSelect = "nearest",
                    Roi = arcRoi
                };
                prog.Items.Add(item);
                autoIdToNewId[autoId] = item.Id;
                return item.Id;
            }
            if (r.Kind == MeasurementKind.Line && r.Geometry.Count >= 2)
            {
                var a = r.Geometry[0]; var b = r.Geometry[1];
                srcById.TryGetValue(autoId, out var srcLine);
                var lineRoi = srcLine is not null && Math.Sqrt(Math.Pow(srcLine.Roi.X2 - srcLine.Roi.X1, 2) + Math.Pow(srcLine.Roi.Y2 - srcLine.Roi.Y1, 2)) >= 8.0
                    ? new MeasurementRoi { X1 = srcLine.Roi.X1, Y1 = srcLine.Roi.Y1, X2 = srcLine.Roi.X2, Y2 = srcLine.Roi.Y2, SearchWidth = srcLine.Roi.SearchWidth }
                    : new MeasurementRoi { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, SearchWidth = 8.5 };
                var lineMasks = srcLine?.Masks.Select(m => new MaskRect { X1 = m.X1, Y1 = m.Y1, X2 = m.X2, Y2 = m.Y2 }).ToList() ?? [];
                var item = new MeasurementItem
                {
                    Name = r.Name,
                    Kind = MeasurementKind.Line,
                    HideLabel = true,
                    IsAutoHelper = asHelper,
                    EvaluateTolerance = false,
                    Nominal = r.Value ?? Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2)),
                    LowerTolerance = -1,
                    UpperTolerance = 1,
                    EdgeThreshold = edgeThr,
                    EdgeTransition = "all",
                    MeasureSelect = "nearest",
                    Roi = lineRoi,
                    Masks = lineMasks
                };
                prog.Items.Add(item);
                autoIdToNewId[autoId] = item.Id;
                return item.Id;
            }
            return null;
        }

        // Pass 1: Direct visible features (Circles, Arcs)
        foreach (var r in visible.Where(i => i.Kind is MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.Line))
            EnsureBaseFeature(r.ItemId, asHelper: false);

        // Pass 2: Derived visible measurements (Widths, Steps, Pitches, Hole Positions, Circularities, Concentricities, Angles)
        foreach (var r in visible.Where(i => i.Kind is MeasurementKind.Distance or MeasurementKind.Circularity or MeasurementKind.Concentricity or MeasurementKind.Angle))
        {
            if (!srcById.TryGetValue(r.ItemId, out var src) || string.IsNullOrEmpty(src.ReferenceA)) continue;
            var newRefA = EnsureBaseFeature(src.ReferenceA, asHelper: true);
            if (string.IsNullOrEmpty(newRefA)) continue;

            var needsB = r.Kind is MeasurementKind.Distance or MeasurementKind.Concentricity or MeasurementKind.Angle;
            var newRefB = "";
            if (needsB)
            {
                if (string.IsNullOrEmpty(src.ReferenceB)) continue;
                newRefB = EnsureBaseFeature(src.ReferenceB, asHelper: true) ?? "";
                if (string.IsNullOrEmpty(newRefB)) continue;
            }

            var isGdt = MeasurementCatalog.IsGeometricTolerance(r.Kind);
            prog.Items.Add(new MeasurementItem
            {
                Name = r.Name,
                Kind = r.Kind,
                ReferenceA = newRefA,
                ReferenceB = newRefB,
                ValueMode = string.IsNullOrEmpty(src.ValueMode)
                    ? (r.Kind == MeasurementKind.Distance ? "euclidean" : r.Kind == MeasurementKind.Circularity ? "minimum-zone" : "")
                    : src.ValueMode,
                EvaluateTolerance = false,
                EvaluateLowerTolerance = !isGdt,
                EvaluateUpperTolerance = true,
                Nominal = isGdt ? 0 : (r.Value ?? 0),
                LowerTolerance = isGdt ? 0 : -1,
                UpperTolerance = 1
            });
        }

        // Ensure detected reference lines are available in converted program if line-based measurement was active
        var anyLineCategory = _chkWidth.IsChecked == true || _chkStep.IsChecked == true || _chkHolePos.IsChecked == true || _chkAngle.IsChecked == true;
        if (anyLineCategory && !prog.Items.Any(i => i.Kind == MeasurementKind.Line))
        {
            foreach (var l in _last.Measurement.Items.Where(i => i.Kind == MeasurementKind.Line && i.Verdict == "OK" && !_excludedIds.Contains(i.ItemId)))
                EnsureBaseFeature(l.ItemId, asHelper: true);
        }

        // Preserve auto-detected datum rotation/reference line when directional pitches (X/Y) are converted
        var hasDirectionalPitch = prog.Items.Any(i => i.Kind == MeasurementKind.Distance && i.ValueMode is "x" or "y");
        if (hasDirectionalPitch && _last.GeneratedProgram.Datum is { Enabled: true } genDatum)
        {
            var dCopy = System.Text.Json.JsonSerializer.Deserialize<DatumSettings>(
                System.Text.Json.JsonSerializer.Serialize(genDatum, ProgramStorage.JsonOptions), ProgramStorage.JsonOptions)!;
            if (!string.IsNullOrEmpty(dCopy.LineItemId))
                dCopy.LineItemId = EnsureBaseFeature(dCopy.LineItemId, asHelper: true) ?? "";
            if (!string.IsNullOrEmpty(dCopy.SecondLineItemId))
                dCopy.SecondLineItemId = EnsureBaseFeature(dCopy.SecondLineItemId, asHelper: true) ?? "";
            if (!string.IsNullOrEmpty(dCopy.PointItemId))
                dCopy.PointItemId = EnsureBaseFeature(dCopy.PointItemId, asHelper: true) ?? "";
            if (dCopy.Mode == "manual" || !string.IsNullOrEmpty(dCopy.LineItemId))
                prog.Datum = dCopy;
        }

        if (prog.Items.Count == 0)
            throw new InvalidOperationException("当前没有可转换的有效测量项目。");
        return prog;
    }

    private void PickSwitchProgramClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        string? initialDir = null;
        try
        {
            var dataDir = LocalSettingsStore.Load().DataDirectory;
            if (Directory.Exists(dataDir)) initialDir = dataDir;
        }
        catch { }

        var dlg = new OpenFileDialog
        {
            Title = "选择测量设定程序 (.fmprog)",
            Filter = "测量设定程序|*.fmprog|所有文件|*.*",
            InitialDirectory = initialDir ?? ""
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            var prog = ProgramStorage.Load(dlg.FileName);
            _overlayProgramPath = Path.GetFullPath(dlg.FileName);
            _overlayProgram = prog;
            var visibleNames = prog.Items.Where(i => i.ShowInResults).Select(i => i.Name).ToList();
            var previewList = visibleNames.Count > 0
                ? string.Join("、", visibleNames.Take(5)) + (visibleNames.Count > 5 ? $" 等 {visibleNames.Count} 项" : "")
                : "无结果输出项";
            var calTag = prog.Calibration is { Method: not "none" } cal ? $"已标定 ({cal.Unit})" : "未标定 (px)";
            var tplTag = prog.Template.Enabled ? "已注册定位图样" : "固定位置";
            _switchProgTitle.Text = $"{prog.Name}（{prog.Items.Count} 个项目）";
            _switchProgDetail.Text = $"{tplTag} · {calTag}\n目标项：{previewList}";
            _clearOverlayBtn.IsEnabled = true;
            _switchToProgramBtn.IsEnabled = true;
            _status.Text = $"已选定切换程序「{prog.Name}」（{prog.Items.Count} 项），可点击「切换到此测量程序」。";
        }
        catch (Exception ex)
        {
            UiDialog.Show(this, "读取测量程序失败：" + ex.Message, "测量设定数据切换", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ClearSwitchProgram()
    {
        _overlayProgramPath = null;
        _overlayProgram = null;
        _switchProgTitle.Text = "未选择测量设定程序";
        _switchProgDetail.Text = "可加载既有 .fmprog 查看目标项目摘要，或一键切换至该测量程序。";
        _clearOverlayBtn.IsEnabled = false;
        _switchToProgramBtn.IsEnabled = false;
        _status.Text = "已清除叠加的测量设定程序。";
    }

    private void SwitchToSelectedProgramClick(object sender, RoutedEventArgs e)
    {
        if (_busy || string.IsNullOrWhiteSpace(_overlayProgramPath) || !File.Exists(_overlayProgramPath))
        {
            _status.Text = "请先选择有效的 .fmprog 测量设定程序。";
            return;
        }
        RequestedSwitchProgramPath = _overlayProgramPath;
        DialogResult = true;
        Close();
    }

    internal RunResult BuildReportRunResult()
    {
        if (_last is null)
            throw new InvalidOperationException("请先执行自动测量后再生成单品报告。");

        var exportItems = ActiveVisibleResults();
        if (exportItems.Count == 0)
            throw new InvalidOperationException("当前保留列表下没有可生成报告的测量项目（请重新测量或勾选测量类别）。");

        var clonedItems = System.Text.Json.JsonSerializer.Deserialize<List<ItemResult>>(
            System.Text.Json.JsonSerializer.Serialize(exportItems, ProgramStorage.JsonOptions),
            ProgramStorage.JsonOptions) ?? [];
        foreach (var it in clonedItems) it.Visible = true;

        var machineId = "";
        try { machineId = LocalSettingsStore.Load().MachineId; } catch { }

        var programLabel = _overlayProgram is not null
            ? $"{_overlayProgram.Name}（自动测量）"
            : (string.IsNullOrWhiteSpace(_imagePath) ? "自动测量" : Path.GetFileNameWithoutExtension(_imagePath) + " · 自动测量");

        return new RunResult
        {
            Timestamp = _last.Measurement.Timestamp,
            ImagePath = string.IsNullOrWhiteSpace(_imagePath) ? _last.Measurement.ImagePath : _imagePath,
            ProgramName = programLabel,
            MachineId = machineId,
            Verdict = clonedItems.All(i => i.Verdict is "OK" or "参考")
                ? "OK"
                : clonedItems.Any(i => i.Verdict == "NG")
                    ? "NG"
                    : "未测出",
            LotNumber = _lotBox.Text.Trim(),
            SerialNumber = _serialBox.Text.Trim(),
            OperatorName = _operatorBox.Text.Trim(),
            Message = _last.Measurement.Message,
            Unit = _last.Measurement.Unit,
            ElapsedMilliseconds = _last.Measurement.ElapsedMilliseconds,
            Located = true,
            ImageWidth = _canvas.ImageSource?.PixelWidth ?? _last.Measurement.ImageWidth,
            ImageHeight = _canvas.ImageSource?.PixelHeight ?? _last.Measurement.ImageHeight,
            Items = clonedItems
        };
    }

    private void OpenSingleReportClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _last is null)
        {
            _status.Text = "请先执行自动测量后再打开单品报告。";
            return;
        }
        try
        {
            var run = BuildReportRunResult();
            new ReportWindow(run) { Owner = this }.ShowDialog();
            _status.Text = "已打开自动测量单品报告窗口。";
        }
        catch (Exception ex)
        {
            UiDialog.Show(this, ex.Message, "单品报告", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ConvertToProgramClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _last is null) { _status.Text = "请先执行自动测量。"; return; }
        try
        {
            ConvertedProgram = BuildConvertedProgram();
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            UiDialog.Show(this, ex.Message, "转为测量程序", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task Measure()
    {
        if (_imagePath.Length == 0) throw new InvalidOperationException("请先选择图像。");
        var options = Options();
        if (_saveCsv.IsChecked == true && string.IsNullOrWhiteSpace(_csvFilePath))
            throw new InvalidOperationException("勾选保存测量结果后，请先点击「参照…」指定 CSV 文件位置。");

        _status.Text = "正在提取轮廓特征并计算尺寸…";
        _last = null;
        _excludedIds.Clear();
        _selectedResultId = "";
        _results.ItemsSource = null;
        _summary.Text = "测量中";
        _lcdStatus.Text = "测量中";
        RefreshCanvasOnly();

        var result = await _engine.AutomaticMeasureAsync(_imagePath, options);
        _last = result;
        if (_canvas.SelectedId == "roi") _canvas.SelectedId = "";
        RefreshResults();

        if (_saveCsv.IsChecked == true && !string.IsNullOrWhiteSpace(_csvFilePath))
        {
            WriteCsv(result, _csvFilePath, append: true);
            IncrementSerialCounter();
        }
    }

    private void IncrementSerialCounter()
    {
        var txt = _serialBox.Text.Trim();
        if (txt.Length > 0 && int.TryParse(txt, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num))
        {
            _serialBox.Text = (num + 1).ToString(new string('0', txt.Length), CultureInfo.InvariantCulture);
        }
    }

    private void BrowseCsv(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { Title = "指定自动测量 CSV 保存位置", Filter = "CSV|*.csv", FileName = "自动测量结果.csv" };
        if (d.ShowDialog(this) == true)
        {
            _csvFilePath = d.FileName;
            _csvPathLabel.Text = Path.GetFileName(d.FileName);
            _csvPathLabel.ToolTip = d.FileName;
        }
    }

    private void Export(object sender, RoutedEventArgs e)
    {
        if (_last is null) { _status.Text = "请先执行自动测量。"; return; }
        var d = new SaveFileDialog { Filter = "CSV|*.csv", FileName = "自动测量-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".csv" };
        if (d.ShowDialog(this) == true)
        {
            try
            {
                WriteCsv(_last, d.FileName);
                _status.Text = "已导出本次自动测量结果。";
            }
            catch (Exception ex)
            {
                UiDialog.Show(this, ex.Message, "导出 CSV 失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private void WriteCsv(AutomaticMeasurementResult result, string path, bool append = false)
    {
        static string E(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        var lot = _lotBox.Text.Trim();
        var serial = _serialBox.Text.Trim();
        var op = _operatorBox.Text.Trim();
        var exportItems = ActiveVisibleResults();
        if (exportItems.Count == 0)
            throw new InvalidOperationException("当前保留列表下没有可导出的测量项目。");

        var hasExistingContent = append && File.Exists(path) && new FileInfo(path).Length > 0;
        var b = new StringBuilder();
        if (!hasExistingContent)
            b.Append("时间,图像,批号,串行计数器,担当者,测量项目,类别,测量值,单位,测量状态,说明\r\n");

        foreach (var i in exportItems)
        {
            b.AppendLine(string.Join(",", new[]
            {
                result.Measurement.Timestamp.ToString("O"),
                result.Measurement.ImagePath,
                lot,
                serial,
                op,
                i.Name,
                CategoryDisplayLabel(CategoryOf(i)),
                i.Value?.ToString("G17", CultureInfo.InvariantCulture) ?? "",
                i.Unit,
                i.Verdict == "OK" ? "已测得" : "未测出",
                i.Message
            }.Select(E)));
        }

        if (append) File.AppendAllText(path, b.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: !hasExistingContent));
        else File.WriteAllText(path, b.ToString(), new UTF8Encoding(true));
    }

    private void Defaults(object sender, RoutedEventArgs e)
    {
        _loading = true;
        _detectionMode = "smart-contours";
        _detectCirclesOpt = true; _detectLinesOpt = true; _detectArcsOpt = true; _includeCenterDistancesOpt = true;
        _polarityOpt = "bright"; _thresholdOpt = 120; _maxDiameterOpt = 300; _minCircularityOpt = 0.4; _minInnerOuterRatioOpt = 0.6; _edgeThresholdOpt = 15;
        _overrideMinLineLen = null; _overrideMinDia = null; _overrideMinArcLen = null;

        _maxLinesBox.Text = "16"; _maxCirclesBox.Text = "20"; _maxArcsBox.Text = "10";
        _lineThreshSlider.Value = 60; _circleThreshSlider.Value = 8; _arcThreshSlider.Value = 15;

        _chkWidth.IsChecked = true; _chkWidthH.IsChecked = true; _chkWidthV.IsChecked = true; _chkWidthMaxOnly.IsChecked = false;
        _chkStep.IsChecked = false; _chkStepH.IsChecked = true; _chkStepV.IsChecked = true;
        _chkHole.IsChecked = true; _chkHoleDia.IsChecked = true; _chkHoleCirc.IsChecked = false; _chkHoleConc.IsChecked = false;
        _chkPitch.IsChecked = true; _chkPitchDirect.IsChecked = true; _chkPitchH.IsChecked = false; _chkPitchV.IsChecked = false;
        _chkHolePos.IsChecked = false; _chkHolePosH.IsChecked = true; _chkHolePosV.IsChecked = true;
        _chkArcR.IsChecked = true;
        _chkAngle.IsChecked = false; _chkAngleAdj.IsChecked = true; _chkAngleOpp.IsChecked = false;
        _loading = false;

        ResetRoi(selectBox: true);
        _status.Text = "已恢复默认规定值，点击「测量」重新计算。";
    }

    internal IReadOnlyList<Rect> PlacedLabelBounds => _canvas.LastPlacedLabelBounds;

    public async Task<AutomaticMeasurementResult> RunForVerificationAsync(string imagePath, AutomaticMeasurementOptions? options = null)
    {
        await LoadImage(imagePath);
        if (_last is not null) throw new InvalidOperationException("选图不得自动测量。");
        var o = options ?? new AutomaticMeasurementOptions();
        _loading = true;
        _detectionMode = o.DetectionMode;
        _detectCirclesOpt = o.DetectCircles;
        _detectLinesOpt = o.DetectLines;
        _detectArcsOpt = o.DetectArcs;
        _includeCenterDistancesOpt = o.IncludeCenterDistances;
        _polarityOpt = o.Polarity;
        _thresholdOpt = o.Threshold;
        _maxDiameterOpt = o.MaximumDiameter;
        _minCircularityOpt = o.MinimumCircularity;
        _minInnerOuterRatioOpt = o.MinimumInnerOuterRatio;
        _edgeThresholdOpt = o.EdgeThreshold;

        _maxLinesBox.Text = o.MaximumLines.ToString(CultureInfo.InvariantCulture);
        _maxCirclesBox.Text = o.MaximumCircles.ToString(CultureInfo.InvariantCulture);
        _maxArcsBox.Text = o.MaximumArcs.ToString(CultureInfo.InvariantCulture);
        _lineThreshSlider.Value = Math.Clamp(o.MinimumLineLength, _lineThreshSlider.Minimum, _lineThreshSlider.Maximum);
        _circleThreshSlider.Value = Math.Clamp(o.MinimumDiameter, _circleThreshSlider.Minimum, _circleThreshSlider.Maximum);
        _arcThreshSlider.Value = Math.Clamp(o.MinimumArcLength, _arcThreshSlider.Minimum, _arcThreshSlider.Maximum);
        _overrideMinLineLen = o.MinimumLineLength;
        _overrideMinDia = o.MinimumDiameter;
        _overrideMinArcLen = o.MinimumArcLength;

        _chkWidth.IsChecked = o.DetectLines;
        _chkHole.IsChecked = o.DetectCircles;
        _chkPitch.IsChecked = o.IncludeCenterDistances && o.DetectCircles;
        _chkArcR.IsChecked = o.DetectArcs;

        _useRoi = o.UseRoi;
        if (o.UseRoi)
        {
            _roiX1 = o.X1; _roiY1 = o.Y1; _roiX2 = o.X2; _roiY2 = o.Y2;
        }
        _calibration = o.Calibration;
        _loading = false;
        UpdateCalibrationUi();

        await Measure();
        return _last ?? throw new InvalidOperationException("自动测量没有返回结果。");
    }

    private async void CaptureCameraClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        await Guard(async () =>
        {
            if (_hardware is null)
            {
                var cfg = LocalSettingsStore.Load(_settingsPath).Hardware;
                _hardware = new HardwareDeviceManager(cfg);
            }
            if (!_hardware.Camera.IsConnected) await _hardware.ConnectAllAsync();
            var frame = await _hardware.GrabFrameResilientAsync();
            var capDir = Path.Combine(Path.GetTempPath(), "FlashMeasure", "auto-captures");
            Directory.CreateDirectory(capDir);
            var file = Path.Combine(capDir, $"auto-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
            var wb = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
            wb.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.BgraPixels, frame.Stride, 0);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(wb));
            using (var fs = File.Create(file)) enc.Save(fs);
            MainWindow.PruneRollingFiles(capDir, 50);
            await LoadImage(file);
            _status.Text = $"已从相机拍摄 {frame.Width} × {frame.Height} px 图像，按 F5 或点击「测量」执行自动识别。";
        });
    }

    private void CloseWindow(object? sender, CancelEventArgs e)
    {
        if (_busy) { e.Cancel = true; _status.Text = "正在测量，请等待当前操作完成。"; return; }
        if (_ownsHardware) _hardware?.Dispose();
        _engine.Dispose();
    }
}
