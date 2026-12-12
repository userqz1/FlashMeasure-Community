using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.App.Controls;
using FlashMeasure.Core;
using Microsoft.Win32;

namespace FlashMeasure.App;

public sealed class CalibrationWindow : Window
{
    private readonly MeasurementEngine? _engine;
    private readonly TabControl _tabs = new();
    private bool _loadingControls;

    // Tab 1: Telecentric Lens — Single-Pose 2D Planar Homography (default)
    private readonly TextBox _boardImageBox = new() { IsReadOnly = true, Height = 26 };
    private readonly ComboBox _boardPattern = new() { DisplayMemberPath = "Label", SelectedValuePath = "Value", Height = 26 };
    private readonly TextBox _boardCols = new() { Text = "7", Height = 26 };
    private readonly TextBox _boardRows = new() { Text = "5", Height = 26 };
    private readonly TextBox _boardSpacing = new() { Text = "5", Height = 26 };
    private readonly TextBox _boardUnit = new() { Text = "mm", Height = 26 };
    private readonly Button _solveBoardBtn = new() { Content = "提取特征并求解单应标定", Padding = new Thickness(14, 5, 14, 5) };
    private readonly Button _saveCalBtn = new() { Content = "保存标定 (.fmcal)…", Padding = new Thickness(10, 5, 10, 5), IsEnabled = false };
    private readonly Button _loadCalBtn = new() { Content = "载入标定 (.fmcal)…", Padding = new Thickness(10, 5, 10, 5) };
    private readonly TextBlock _boardRmsText = new() { Text = "远心镜头模式（默认）：采集单张平面标定板图像并求解 2D 平面单应映射。", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1F3A5F"), TextWrapping = TextWrapping.Wrap };
    private readonly Border _boardQualityBadge = new() { CornerRadius = new CornerRadius(2), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly TextBlock _boardQualityText = new() { FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
    private readonly MeasurementCanvas _boardCanvas = new();
    private CalibrationSettings? _solvedBoardSettings;

    // Tab 2: Standard / Wide-FOV Lens — Multi-Pose Intrinsic + Radial Distortion Calibration
    private readonly ListBox _poseList = new() { Height = 124, FontSize = 11.5 };
    private readonly List<string> _posePaths = [];
    private int _refPoseIndex;
    private readonly ComboBox _mpPattern = new() { DisplayMemberPath = "Label", SelectedValuePath = "Value", Height = 26 };
    private readonly TextBox _mpCols = new() { Text = "7", Height = 26 };
    private readonly TextBox _mpRows = new() { Text = "5", Height = 26 };
    private readonly TextBox _mpSpacing = new() { Text = "5", Height = 26 };
    private readonly TextBox _mpUnit = new() { Text = "mm", Height = 26 };
    private readonly Button _solveMpBtn = new() { Content = "求解内参、径向畸变与测量平面", Padding = new Thickness(14, 5, 14, 5) };
    private readonly TextBlock _mpRmsText = new() { Text = "普通 / 大视野镜头模式：添加 ≥ 3 张不同倾角标定板图像（其中 1 张平放于工件测量面作为参考面），求解内参与径向畸变。", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1F3A5F"), TextWrapping = TextWrapping.Wrap };
    private readonly Border _mpQualityBadge = new() { CornerRadius = new CornerRadius(2), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly TextBlock _mpQualityText = new() { FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
    private readonly TextBlock _mpIntrinsicText = new() { FontSize = 11, FontFamily = new FontFamily("Consolas"), Foreground = Hex("#24303F"), TextWrapping = TextWrapping.Wrap };
    private readonly MeasurementCanvas _mpCanvas = new();
    private CalibrationSettings? _solvedMultiPoseSettings;

    // Tab 3: Standard Gauge Block Verification + Advanced Manual / Pixel Settings
    private readonly RunResult? _latestRun;
    private readonly List<GaugeBlockCheckRecord> _gaugeRecords = [];
    private readonly ComboBox _gaugeSourceCombo = new() { Height = 25, MinWidth = 260, DisplayMemberPath = "Label" };
    private readonly Button _bindMeasuredBtn = new() { Content = "带入实测结果", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0) };
    private readonly Button _addGaugeBtn = new() { Content = "+ 添加量块校验记录", Padding = new Thickness(11, 4, 11, 4), Margin = new Thickness(0, 0, 6, 0) };
    private readonly TextBlock _gaugeSourceHint = new() { FontSize = 11, Foreground = Hex("#4B5563"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
    private ItemResult? _boundMeasuredItem;
    private readonly TextBox _gaugeLabelBox = new() { Text = "10mm 标准量块", Height = 25 };
    private readonly TextBox _gaugeNominalBox = new() { Text = "10.000", Height = 25 };
    private readonly TextBox _gaugeMeasuredBox = new() { Text = "", Height = 25, IsReadOnly = true, Background = Hex("#F1F5F9"), ToolTip = "由主工作台最近一次物理标定实测项自动带入（只读，防手工篡改）" };
    private readonly TextBox _gaugeTolBox = new() { Text = "0.010", Height = 25 };
    private readonly TextBox _gaugeOpBox = new() { Text = "", Height = 25 };
    private readonly ListBox _gaugeListBox = new() { Height = 128, FontSize = 11.5, FontFamily = new FontFamily("Consolas") };
    private readonly TextBlock _gaugeSummaryText = new() { FontSize = 11, Foreground = Hex("#1F3A5F"), Margin = new Thickness(0, 4, 0, 0) };
    private sealed record GaugeMeasureCandidate(string Label, ItemResult Item);

    internal bool CanAddGaugeFromUiForVerification => _addGaugeBtn.IsEnabled;
    internal string GaugeMeasuredTextForVerification => _gaugeMeasuredBox.Text;

    private readonly ComboBox _method = new() { ItemsSource = new[] { "未标定 · 像素 px", "平面点对标定 · 实际单位 (Affine)", "相机内参与径向畸变 (Camera)", "远心平面单应标定 (Projective)" }, Margin = new(0, 3, 0, 8) };
    private readonly TextBox _unit = new() { Text = "mm" };
    private readonly TextBox _pairs = new() { AcceptsReturn = true, Height = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new("Consolas"), TextWrapping = TextWrapping.NoWrap };
    private readonly TextBox _camera = new() { AcceptsReturn = true, Height = 54, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _pose = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _model = new() { Text = "area_scan_brown" };
    private readonly TextBox _width = new();
    private readonly TextBox _height = new();
    private readonly TextBox _planeZ = new() { Text = "0" };

    // Machine-level factory default calibration strip (Wide-Field / High-Precision)
    private readonly string? _settingsPath;
    private readonly bool _bypassAccessCheck;
    private readonly ComboBox _machineModeCombo = new() { Width = 104, Height = 24, FontSize = 11, DisplayMemberPath = "Label", SelectedValuePath = "Value" };
    private readonly Button _setMachineDefaultBtn = new() { Content = "设为本机默认标定", Padding = new Thickness(10, 3, 10, 3), FontSize = 11, Margin = new Thickness(6, 0, 0, 0) };
    private readonly Button _loadMachineDefaultBtn = new() { Content = "载入本机默认", Padding = new Thickness(9, 3, 9, 3), FontSize = 11, Margin = new Thickness(6, 0, 0, 0) };
    private readonly TextBlock _machineCalSummary = new() { FontSize = 11, Foreground = Hex("#1F3A5F"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 0, 0) };

    public CalibrationSettings Settings { get; private set; }
    public bool MachineDefaultChanged { get; private set; }
    private sealed record Choice(string Value, string Label);

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public CalibrationWindow(
        CalibrationSettings settings,
        int imageWidth = 0,
        int imageHeight = 0,
        MeasurementEngine? engine = null,
        FlashMeasure.Core.Hardware.OpticalLensMode activeLensMode = FlashMeasure.Core.Hardware.OpticalLensMode.WideField,
        string? settingsPath = null,
        bool bypassAccessCheckForVerification = false,
        RunResult? latestRun = null)
    {
        _engine = engine;
        _settingsPath = settingsPath;
        _bypassAccessCheck = bypassAccessCheckForVerification;
        _latestRun = latestRun;
        Title = "标定与世界坐标设定";
        AppTheme.ApplyWorkAreaBounds(this, 980, 760, 760, 520);
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Settings = JsonSerializer.Deserialize<CalibrationSettings>(JsonSerializer.Serialize(settings))!;
        _gaugeRecords.AddRange(Settings.GaugeChecks ?? []);
        if (Settings.Method == "projective" && Settings.ProjectiveMatrix.Length == 9)
            _solvedBoardSettings = JsonSerializer.Deserialize<CalibrationSettings>(JsonSerializer.Serialize(Settings))!;
        if (Settings.Method == "camera" && Settings.CameraParameters.Length >= 8 && Settings.WorldInCameraPose.Length == 12)
            _solvedMultiPoseSettings = JsonSerializer.Deserialize<CalibrationSettings>(JsonSerializer.Serialize(Settings))!;

        var outer = new DockPanel { Background = Hex("#E3E6EA") }; Content = outer;
        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(46, 155, 75), Color.FromRgb(35, 128, 59), 90),
            BorderBrush = Hex("#1D6830"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8, 14, 8),
            Child = new TextBlock { Text = "光学标定与量块校验（远心平面单应 / 大视野多姿态畸变 / 标准量块记录）", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White }
        };
        DockPanel.SetDock(topBar, Dock.Top); outer.Children.Add(topBar);

        var footer = new Border { Background = Hex("#DFE3E8"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 7, 12, 7) };
        var footerDock = new DockPanel();
        var leftBtns = new StackPanel { Orientation = Orientation.Horizontal };
        _loadCalBtn.Click += LoadCal_Click;
        _saveCalBtn.Click += SaveCal_Click;
        leftBtns.Children.Add(_loadCalBtn); leftBtns.Children.Add(_saveCalBtn);
        DockPanel.SetDock(leftBtns, Dock.Left); footerDock.Children.Add(leftBtns);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(14, 5, 14, 5) };
        var apply = new Button { Content = "验证并应用到当前程序", IsDefault = true, Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(16, 5, 16, 5) };
        buttons.Children.Add(cancel); buttons.Children.Add(apply); apply.Click += Apply;
        DockPanel.SetDock(buttons, Dock.Right); footerDock.Children.Add(buttons);
        footer.Child = footerDock; DockPanel.SetDock(footer, Dock.Bottom); outer.Children.Add(footer);

        // Device-level factory default calibration bar (instrument / IM-X1000 machine-scoped Wide-Field & High-Precision calibration)
        var machineBar = new Border
        {
            Background = Hex("#EDF4FB"),
            BorderBrush = Hex("#B7CCE2"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 6, 12, 6)
        };
        var machineDock = new DockPanel();
        var mLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        mLeft.Children.Add(new TextBlock { Text = "设备级默认标定：", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1E3A5F"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        _machineModeCombo.ItemsSource = new[]
        {
            new Choice("wide", "广视野模式"),
            new Choice("high", "高精度模式")
        };
        _machineModeCombo.SelectedValue = activeLensMode == FlashMeasure.Core.Hardware.OpticalLensMode.HighPrecision ? "high" : "wide";
        _setMachineDefaultBtn.Click += SetMachineDefault_Click;
        _loadMachineDefaultBtn.Click += LoadMachineDefault_Click;
        mLeft.Children.Add(_machineModeCombo);
        mLeft.Children.Add(_setMachineDefaultBtn);
        mLeft.Children.Add(_loadMachineDefaultBtn);
        DockPanel.SetDock(mLeft, Dock.Left);
        machineDock.Children.Add(mLeft);
        machineDock.Children.Add(_machineCalSummary);
        machineBar.Child = machineDock;
        DockPanel.SetDock(machineBar, Dock.Bottom);
        outer.Children.Add(machineBar);

        _tabs.Margin = new Thickness(10, 8, 10, 8);
        outer.Children.Add(_tabs);

        _tabs.Items.Add(BuildTelecentricTab());
        _tabs.Items.Add(BuildMultiPoseWideFovTab());
        _tabs.Items.Add(BuildGaugeAndManualTab());

        LoadSettingsIntoControls(settings, imageWidth, imageHeight);
        if (settings.Method == "camera" && string.Equals(settings.LensType, "standard", StringComparison.OrdinalIgnoreCase)) _tabs.SelectedIndex = 1;
        else if (settings.Method is "affine" or "camera") _tabs.SelectedIndex = 2;
        else _tabs.SelectedIndex = 0;

        _method.SelectionChanged += (_, _) => UpdateSaveCalButtonState();
        _tabs.SelectionChanged += (_, _) => UpdateSaveCalButtonState();
        void InvalidateBoardSolution()
        {
            if (_loadingControls || _solvedBoardSettings is null) return;
            _solvedBoardSettings = null;
            _boardQualityBadge.Visibility = Visibility.Collapsed;
            _boardRmsText.Foreground = Hex("#B45309");
            _boardRmsText.Text = "标定板参数已修改，请重新点击「提取特征并求解单应标定」。";
            UpdateSaveCalButtonState();
        }
        void InvalidateMpSolution()
        {
            if (_loadingControls || _solvedMultiPoseSettings is null) return;
            _solvedMultiPoseSettings = null;
            _mpQualityBadge.Visibility = Visibility.Collapsed;
            _mpRmsText.Foreground = Hex("#B45309");
            _mpRmsText.Text = "多姿态标定参数已修改，请重新点击「求解内参、径向畸变与测量平面」。";
            UpdateSaveCalButtonState();
        }
        _boardPattern.SelectionChanged += (_, _) => InvalidateBoardSolution();
        _boardCols.TextChanged += (_, _) => InvalidateBoardSolution();
        _boardRows.TextChanged += (_, _) => InvalidateBoardSolution();
        _boardSpacing.TextChanged += (_, _) => InvalidateBoardSolution();
        _boardUnit.TextChanged += (_, _) => InvalidateBoardSolution();
        _mpPattern.SelectionChanged += (_, _) => InvalidateMpSolution();
        _mpCols.TextChanged += (_, _) => InvalidateMpSolution();
        _mpRows.TextChanged += (_, _) => InvalidateMpSolution();
        _mpSpacing.TextChanged += (_, _) => InvalidateMpSolution();
        _mpUnit.TextChanged += (_, _) => InvalidateMpSolution();
        UpdateSaveCalButtonState();
        RefreshMachineDefaultSummary();
        RefreshGaugeListUi();
        Loaded += (_, _) => { if (!UiStrings.IsDefaultLanguage) WpfLocalizer.Apply(this); };
    }

    private FlashMeasure.Core.Hardware.OpticalLensMode SelectedMachineLensMode =>
        string.Equals(_machineModeCombo.SelectedValue as string, "high", StringComparison.OrdinalIgnoreCase)
            ? FlashMeasure.Core.Hardware.OpticalLensMode.HighPrecision
            : FlashMeasure.Core.Hardware.OpticalLensMode.WideField;

    private void RefreshMachineDefaultSummary()
    {
        try
        {
            var st = LocalSettingsStore.Load(_settingsPath);
            var w = MachineCalibrationStore.DescribeSlot(st, FlashMeasure.Core.Hardware.OpticalLensMode.WideField);
            var h = MachineCalibrationStore.DescribeSlot(st, FlashMeasure.Core.Hardware.OpticalLensMode.HighPrecision);
            _machineCalSummary.Text = $"广视野：{w}   |   高精度：{h}";
            _machineCalSummary.ToolTip = _machineCalSummary.Text;
        }
        catch (Exception ex)
        {
            _machineCalSummary.Text = "读取本机默认标定状态失败：" + ex.Message;
        }
    }

    private void UpdateSaveCalButtonState()
    {
        var canSave = _tabs.SelectedIndex == 0
            ? _solvedBoardSettings is not null && _solvedBoardSettings.ProjectiveMatrix.Length == 9
            : _tabs.SelectedIndex == 1
                ? _solvedMultiPoseSettings is not null && _solvedMultiPoseSettings.CameraParameters.Length >= 8
                : _method.SelectedIndex is 1 or 2 || (_method.SelectedIndex == 3 && _solvedBoardSettings is not null && _solvedBoardSettings.ProjectiveMatrix.Length == 9);
        _saveCalBtn.IsEnabled = canSave;
        _setMachineDefaultBtn.IsEnabled = canSave;
    }

    private TabItem BuildTelecentricTab()
    {
        var tab = new TabItem { Header = "远心镜头（平面单应，默认）" };
        var root = new DockPanel { Margin = new Thickness(8) };

        var topCard = new Border { Background = Hex("#F5F7FA"), BorderBrush = Hex("#BCC4CF"), BorderThickness = new Thickness(1), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8) };
        var stack = new StackPanel();

        var imgRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        imgRow.Children.Add(new TextBlock { Text = "标定板图像：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0) });
        var browseImg = new Button { Content = "选择图像…", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0), FontSize = 11 };
        browseImg.Click += BrowseBoardImage_Click;
        DockPanel.SetDock(browseImg, Dock.Right); imgRow.Children.Add(browseImg);
        imgRow.Children.Add(_boardImageBox);
        stack.Children.Add(imgRow);

        var paramGrid = BuildBoardParamGrid(_boardPattern, _boardCols, _boardRows, _boardSpacing, _boardUnit);
        stack.Children.Add(paramGrid);

        var actionRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        _solveBoardBtn.Style = (Style)Application.Current.FindResource("PrimaryButton");
        _solveBoardBtn.IsEnabled = _engine is not null;
        _solveBoardBtn.Click += SolveBoard_Click;
        DockPanel.SetDock(_solveBoardBtn, Dock.Left); actionRow.Children.Add(_solveBoardBtn);

        _boardQualityBadge.Child = _boardQualityText;
        DockPanel.SetDock(_boardQualityBadge, Dock.Right); actionRow.Children.Add(_boardQualityBadge);

        var rmsCard = new Border { Background = Hex("#EAF2FB"), BorderBrush = Hex("#9EC0E6"), BorderThickness = new Thickness(1), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(10, 0, 0, 0) };
        rmsCard.Child = _boardRmsText;
        actionRow.Children.Add(rmsCard);
        stack.Children.Add(actionRow);

        topCard.Child = stack;
        DockPanel.SetDock(topCard, Dock.Top); root.Children.Add(topCard);

        var previewBorder = new Border { Background = Hex("#0B0D10"), BorderBrush = Hex("#8F98A4"), BorderThickness = new Thickness(1), ClipToBounds = true, Child = _boardCanvas };
        root.Children.Add(previewBorder);

        tab.Content = root;
        return tab;
    }

    private TabItem BuildMultiPoseWideFovTab()
    {
        var tab = new TabItem { Header = "普通 / 大视野镜头（多姿态畸变标定）" };
        var root = new DockPanel { Margin = new Thickness(8) };

        var topCard = new Border { Background = Hex("#F5F7FA"), BorderBrush = Hex("#BCC4CF"), BorderThickness = new Thickness(1), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8) };
        var stack = new StackPanel();

        var poseHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        poseHeader.Children.Add(new TextBlock { Text = "多姿态标定板图像列表（≥ 3 张不同倾角，其中标记 [参考面] 的姿态作为 Z=0 测量平面）：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Foreground = Hex("#2F3A46") });
        var poseBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var addPosesBtn = new Button { Content = "+ 添加多姿态图像…", Padding = new Thickness(9, 3, 9, 3), FontSize = 11, Margin = new Thickness(0, 0, 5, 0) };
        addPosesBtn.Click += AddPoseImages_Click;
        var setRefBtn = new Button { Content = "设为参考测量面", Padding = new Thickness(8, 3, 8, 3), FontSize = 11, Margin = new Thickness(0, 0, 5, 0) };
        setRefBtn.Click += SetRefPose_Click;
        var delPoseBtn = new Button { Content = "移除选中", Padding = new Thickness(8, 3, 8, 3), FontSize = 11, Margin = new Thickness(0, 0, 5, 0) };
        delPoseBtn.Click += RemovePose_Click;
        var clrPoseBtn = new Button { Content = "清空", Padding = new Thickness(8, 3, 8, 3), FontSize = 11 };
        clrPoseBtn.Click += (_, _) => { _posePaths.Clear(); _refPoseIndex = 0; RefreshPoseListUi(); };
        poseBtns.Children.Add(addPosesBtn); poseBtns.Children.Add(setRefBtn); poseBtns.Children.Add(delPoseBtn); poseBtns.Children.Add(clrPoseBtn);
        DockPanel.SetDock(poseBtns, Dock.Right); poseHeader.Children.Add(poseBtns);
        stack.Children.Add(poseHeader);

        _poseList.Margin = new Thickness(0, 0, 0, 6);
        _poseList.SelectionChanged += (_, _) =>
        {
            if (_poseList.SelectedIndex >= 0 && _poseList.SelectedIndex < _posePaths.Count)
                LoadPreviewIntoCanvas(_mpCanvas, _posePaths[_poseList.SelectedIndex]);
        };
        stack.Children.Add(_poseList);

        stack.Children.Add(BuildBoardParamGrid(_mpPattern, _mpCols, _mpRows, _mpSpacing, _mpUnit));

        var actionRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        _solveMpBtn.Style = (Style)Application.Current.FindResource("PrimaryButton");
        _solveMpBtn.IsEnabled = _engine is not null;
        _solveMpBtn.Click += SolveMultiPose_Click;
        DockPanel.SetDock(_solveMpBtn, Dock.Left); actionRow.Children.Add(_solveMpBtn);

        _mpQualityBadge.Child = _mpQualityText;
        DockPanel.SetDock(_mpQualityBadge, Dock.Right); actionRow.Children.Add(_mpQualityBadge);

        var rmsCard = new Border { Background = Hex("#EAF2FB"), BorderBrush = Hex("#9EC0E6"), BorderThickness = new Thickness(1), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(10, 0, 0, 0) };
        rmsCard.Child = _mpRmsText;
        actionRow.Children.Add(rmsCard);
        stack.Children.Add(actionRow);

        _mpIntrinsicText.Margin = new Thickness(0, 6, 0, 0);
        stack.Children.Add(_mpIntrinsicText);

        topCard.Child = stack;
        DockPanel.SetDock(topCard, Dock.Top); root.Children.Add(topCard);

        var previewBorder = new Border { Background = Hex("#0B0D10"), BorderBrush = Hex("#8F98A4"), BorderThickness = new Thickness(1), ClipToBounds = true, Child = _mpCanvas };
        root.Children.Add(previewBorder);

        tab.Content = root;
        return tab;
    }

    private TabItem BuildGaugeAndManualTab()
    {
        var tab = new TabItem { Header = "标准量块实测校验与手动设定" };
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(10, 8, 10, 8) };
        var body = new StackPanel(); scroll.Content = body;

        // Section 1: Standard Gauge Block Verification Log (bound to real calibrated workbench measurements)
        var gaugeGrp = new GroupBox { Header = "标准量块实测校验记录（绑定工作台实测结果，随 .fmcal 持久化保存）", Margin = new Thickness(0, 0, 0, 10) };
        var gStack = new StackPanel();
        var srcRow = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        var srcLbl = new TextBlock { Text = "选择当前工作台实测尺寸项：", FontSize = 11, Foreground = Hex("#374151"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        DockPanel.SetDock(srcLbl, Dock.Left);
        DockPanel.SetDock(_bindMeasuredBtn, Dock.Right);
        srcRow.Children.Add(srcLbl);
        srcRow.Children.Add(_bindMeasuredBtn);
        srcRow.Children.Add(_gaugeSourceCombo);
        gStack.Children.Add(srcRow);
        gStack.Children.Add(_gaugeSourceHint);
        var gRow = new Grid();
        gRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star) });
        gRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        gRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        gRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.95, GridUnitType.Star) });
        gRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        AddGridCell(gRow, 0, "量块名称 / 编号", _gaugeLabelBox);
        AddGridCell(gRow, 1, "标称尺寸", _gaugeNominalBox);
        AddGridCell(gRow, 2, "工作台实测值 (只读)", _gaugeMeasuredBox);
        AddGridCell(gRow, 3, "允许偏差 (±)", _gaugeTolBox);
        AddGridCell(gRow, 4, "校验人员", _gaugeOpBox);
        gStack.Children.Add(gRow);

        var gBtns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 6) };
        _addGaugeBtn.Style = (Style)Application.Current.FindResource("PrimaryButton");
        _addGaugeBtn.Click += AddGaugeRecord_Click;
        _bindMeasuredBtn.Click += (_, _) => ApplyBoundGaugeCandidate();
        _gaugeSourceCombo.SelectionChanged += (_, _) => ApplyBoundGaugeCandidate();
        PopulateGaugeSourceCandidates();
        var delGaugeBtn = new Button { Content = "删除选中记录", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0) };
        delGaugeBtn.Click += (_, _) =>
        {
            if (_gaugeListBox.SelectedIndex < 0 || _gaugeListBox.SelectedIndex >= _gaugeRecords.Count) return;
            _gaugeRecords.RemoveAt(_gaugeListBox.SelectedIndex);
            RefreshGaugeListUi();
        };
        var exportGaugeBtn = new Button { Content = "导出校验记录 CSV…", Padding = new Thickness(10, 4, 10, 4) };
        exportGaugeBtn.Click += ExportGaugeCsv_Click;
        gBtns.Children.Add(_addGaugeBtn); gBtns.Children.Add(delGaugeBtn); gBtns.Children.Add(exportGaugeBtn);
        gStack.Children.Add(gBtns);
        gStack.Children.Add(_gaugeListBox);
        gStack.Children.Add(_gaugeSummaryText);
        gaugeGrp.Content = gStack;
        body.Children.Add(gaugeGrp);

        // Section 2: Manual / Affine / Camera / Pixel Mode
        var modeGrp = new GroupBox { Header = "手动点对 / 相机内参 / 像素模式", Margin = new Thickness(0, 0, 0, 8) };
        var modeStack = new StackPanel();
        modeStack.Children.Add(new TextBlock { Text = "可切换回未标定 px，或手动编辑仿射点对 / 相机内参。若已在前两页完成标定求解，直接点击右下角「验证并应用」即可生效。", TextWrapping = TextWrapping.Wrap, Foreground = Hex("#576270"), FontSize = 11, Margin = new Thickness(0, 0, 0, 8) });
        Add(modeStack, "标定方式", _method);
        var dimRow = new Grid(); dimRow.ColumnDefinitions.Add(new()); dimRow.ColumnDefinitions.Add(new()); dimRow.ColumnDefinitions.Add(new());
        var uCol = new StackPanel { Margin = new Thickness(0, 0, 6, 0) }; Add(uCol, "世界坐标单位", _unit); dimRow.Children.Add(uCol);
        var wCol = new StackPanel { Margin = new Thickness(3, 0, 3, 0) }; Add(wCol, "图像宽度 / px", _width); Grid.SetColumn(wCol, 1); dimRow.Children.Add(wCol);
        var hCol = new StackPanel { Margin = new Thickness(6, 0, 0, 0) }; Add(hCol, "图像高度 / px", _height); Grid.SetColumn(hCol, 2); dimRow.Children.Add(hCol);
        modeStack.Children.Add(dimRow);
        modeGrp.Content = modeStack; body.Children.Add(modeGrp);

        var affineGrp = new GroupBox { Header = "平面点对标定（Affine）", Margin = new Thickness(0, 0, 0, 8) };
        var affineStack = new StackPanel();
        Add(affineStack, "每行：图像X,图像Y,世界X,世界Y（至少 3 组非共线点，推荐 9 点）", _pairs);
        affineGrp.Content = affineStack; body.Children.Add(affineGrp);

        var camGrp = new GroupBox { Header = "相机内参及测量平面（Camera）", Margin = new Thickness(0) };
        var camStack = new StackPanel();
        var camTop = new Grid(); camTop.ColumnDefinitions.Add(new()); camTop.ColumnDefinitions.Add(new());
        var mCol = new StackPanel { Margin = new Thickness(0, 0, 6, 0) }; Add(mCol, "相机镜头模型", _model); camTop.Children.Add(mCol);
        var zCol = new StackPanel { Margin = new Thickness(6, 0, 0, 0) }; Add(zCol, "测量平面 Z", _planeZ); Grid.SetColumn(zCol, 1); camTop.Children.Add(zCol);
        camStack.Children.Add(camTop);
        Add(camStack, "相机内参参数（[fx, fy, cx, cy, k1, k2, k3, p1, p2]，不含模型名与宽高）", _camera);
        Add(camStack, "世界到相机 3×4 变换矩阵（按行 12 个数字）", _pose);
        camGrp.Content = camStack; body.Children.Add(camGrp);

        tab.Content = scroll;
        return tab;
    }

    private static Grid BuildBoardParamGrid(ComboBox pattern, TextBox cols, TextBox rows, TextBox spacing, TextBox unit)
    {
        var paramGrid = new Grid();
        paramGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.1, GridUnitType.Star) });
        paramGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.85, GridUnitType.Star) });
        paramGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.85, GridUnitType.Star) });
        paramGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        paramGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.75, GridUnitType.Star) });

        pattern.ItemsSource = new[]
        {
            new Choice("chessboard", "棋盘格（内角点 + 亚像素精化）"),
            new Choice("circle-symmetric", "对称圆点阵（FindCircleGrid）"),
            new Choice("circle-asymmetric", "非对称圆点阵（FindCircleGrid）")
        };
        pattern.SelectedIndex = 0;

        AddGridCell(paramGrid, 0, "标定板类型", pattern);
        AddGridCell(paramGrid, 1, "列数 (Cols)", cols);
        AddGridCell(paramGrid, 2, "行数 (Rows)", rows);
        AddGridCell(paramGrid, 3, "物理间距", spacing);
        AddGridCell(paramGrid, 4, "单位", unit);
        return paramGrid;
    }

    private void LoadSettingsIntoControls(CalibrationSettings settings, int fallbackW, int fallbackH)
    {
        _loadingControls = true;
        try
        {
        _method.SelectedIndex = settings.Method switch { "affine" => 1, "camera" => 2, "projective" => 3, _ => 0 };
        _unit.Text = string.IsNullOrWhiteSpace(settings.Unit) ? "mm" : settings.Unit;
        _planeZ.Text = settings.PlaneZ.ToString(CultureInfo.InvariantCulture);
        _pairs.Text = string.Join(Environment.NewLine, settings.ImagePoints.Zip(settings.WorldPoints).Select(p => $"{p.First.X:R},{p.First.Y:R},{p.Second.X:R},{p.Second.Y:R}"));
        _width.Text = (settings.ImageWidth > 0 ? settings.ImageWidth : fallbackW).ToString(CultureInfo.InvariantCulture);
        _height.Text = (settings.ImageHeight > 0 ? settings.ImageHeight : fallbackH).ToString(CultureInfo.InvariantCulture);
        _model.Text = settings.CameraModel;
        _camera.Text = JsonSerializer.Serialize(settings.CameraParameters);
        _pose.Text = JsonSerializer.Serialize(settings.WorldInCameraPose);

        if (!string.IsNullOrWhiteSpace(settings.BoardPattern)) { _boardPattern.SelectedValue = settings.BoardPattern; _mpPattern.SelectedValue = settings.BoardPattern; }
        if (settings.BoardColumns >= 3) { _boardCols.Text = _mpCols.Text = settings.BoardColumns.ToString(CultureInfo.InvariantCulture); }
        if (settings.BoardRows >= 3) { _boardRows.Text = _mpRows.Text = settings.BoardRows.ToString(CultureInfo.InvariantCulture); }
        if (settings.BoardSpacingMm > 0) { _boardSpacing.Text = _mpSpacing.Text = settings.BoardSpacingMm.ToString("0.####", CultureInfo.InvariantCulture); }
        if (!string.IsNullOrWhiteSpace(settings.Unit) && settings.Unit != "px") { _boardUnit.Text = _mpUnit.Text = settings.Unit; }

        if (settings.Method == "projective" && settings.ProjectiveMatrix.Length == 9)
        {
            _solvedBoardSettings = JsonSerializer.Deserialize<CalibrationSettings>(JsonSerializer.Serialize(settings))!;
            _boardRmsText.Text = settings.Description;
            ApplyQualityBadge(_boardQualityBadge, _boardQualityText, settings.ReprojectionRmsPx);
        }
        else
        {
            _solvedBoardSettings = null;
            _boardQualityBadge.Visibility = Visibility.Collapsed;
        }

        if (settings.Method == "camera" && settings.CameraParameters.Length >= 8 && settings.WorldInCameraPose.Length == 12)
        {
            _solvedMultiPoseSettings = JsonSerializer.Deserialize<CalibrationSettings>(JsonSerializer.Serialize(settings))!;
            _mpRmsText.Text = settings.Description;
            ApplyQualityBadge(_mpQualityBadge, _mpQualityText, settings.ReprojectionRmsPx);
            if (settings.CameraParameters.Length >= 9)
                _mpIntrinsicText.Text = FormatIntrinsics(settings.CameraParameters);
        }
        else
        {
            _solvedMultiPoseSettings = null;
            _mpQualityBadge.Visibility = Visibility.Collapsed;
            _mpIntrinsicText.Text = "";
            _mpRmsText.Text = "";
        }
        }
        finally
        {
            _loadingControls = false;
        }
        UpdateSaveCalButtonState();
    }

    private static void ApplyQualityBadge(Border badge, TextBlock text, double? rmsPx)
    {
        if (rmsPx is not double v || !double.IsFinite(v)) { badge.Visibility = Visibility.Collapsed; return; }
        var (grade, hex, _) = CalibrationGaugeVerifier.EvaluateReprojectionQuality(v);
        badge.Background = Hex(hex);
        text.Text = $"{grade} · {v:0.###} px";
        badge.Visibility = Visibility.Visible;
    }

    private static string FormatIntrinsics(double[] p) =>
        p.Length >= 9
            ? $"内参 fx={p[0]:0.##}  fy={p[1]:0.##}  cx={p[2]:0.##}  cy={p[3]:0.##}  |  畸变 k1={p[4]:0.#####}  k2={p[5]:0.#####}  k3={p[6]:0.#####}  p1={p[7]:0.#####}  p2={p[8]:0.#####}"
            : "";

    private static void AddGridCell(Grid grid, int col, string label, Control ctrl)
    {
        var p = new StackPanel { Margin = new Thickness(col == 0 ? 0 : 4, 0, col == grid.ColumnDefinitions.Count - 1 ? 0 : 4, 0) };
        p.Children.Add(new TextBlock { Text = label, FontSize = 10.5, Foreground = Hex("#3A4552"), Margin = new Thickness(0, 0, 0, 2) });
        p.Children.Add(ctrl);
        Grid.SetColumn(p, col);
        grid.Children.Add(p);
    }

    static void Add(StackPanel p, string label, Control input) { p.Children.Add(new TextBlock { Text = label, FontSize = 10.5, Foreground = Hex("#4B5563"), TextWrapping = TextWrapping.Wrap }); p.Children.Add(input); }
    static double N(string s)
    {
        if (!double.TryParse((s ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v))
            throw new FormatException($"「{s}」不是有效的有限数字。");
        return v;
    }

    private void BrowseBoardImage_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Title = "选择棋盘格 / 圆点阵标定板图像", Filter = "图像文件|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff|所有文件|*.*" };
        if (d.ShowDialog(this) != true) return;
        LoadBoardPreviewImage(d.FileName);
    }

    private void LoadBoardPreviewImage(string path)
    {
        _boardImageBox.Text = path;
        LoadPreviewIntoCanvas(_boardCanvas, path);
    }

    private void LoadPreviewIntoCanvas(MeasurementCanvas canvas, string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.UriSource = new Uri(Path.GetFullPath(path)); bmp.EndInit(); bmp.Freeze();
            canvas.ImageSource = bmp;
            canvas.Overlays = [];
        }
        catch (Exception ex)
        {
            canvas.ImageSource = null;
            canvas.Overlays = [];
            var msg = $"无法加载标定板图像（{Path.GetFileName(path)}）：{ex.Message}";
            if (ReferenceEquals(canvas, _boardCanvas)) { _boardRmsText.Foreground = Hex("#B91C1C"); _boardRmsText.Text = msg; }
            else { _mpRmsText.Foreground = Hex("#B91C1C"); _mpRmsText.Text = msg; }
        }
    }

    private void AddPoseImages_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Title = "选择多姿态标定板图像（可多选）", Multiselect = true, Filter = "图像文件|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff|所有文件|*.*" };
        if (d.ShowDialog(this) != true) return;
        foreach (var f in d.FileNames)
            if (!_posePaths.Contains(f, StringComparer.OrdinalIgnoreCase)) _posePaths.Add(f);
        RefreshPoseListUi();
        if (_posePaths.Count > 0) LoadPreviewIntoCanvas(_mpCanvas, _posePaths[_refPoseIndex]);
    }

    private void SetRefPose_Click(object sender, RoutedEventArgs e)
    {
        if (_poseList.SelectedIndex < 0 || _poseList.SelectedIndex >= _posePaths.Count) return;
        _refPoseIndex = _poseList.SelectedIndex;
        RefreshPoseListUi();
    }

    private void RemovePose_Click(object sender, RoutedEventArgs e)
    {
        var idx = _poseList.SelectedIndex;
        if (idx < 0 || idx >= _posePaths.Count) return;
        _posePaths.RemoveAt(idx);
        if (_refPoseIndex >= _posePaths.Count) _refPoseIndex = Math.Max(0, _posePaths.Count - 1);
        RefreshPoseListUi();
    }

    private void RefreshPoseListUi(IReadOnlyList<PoseObservationSummary>? solvedPoses = null)
    {
        var items = new List<string>(_posePaths.Count);
        for (var i = 0; i < _posePaths.Count; i++)
        {
            var refTag = i == _refPoseIndex ? "[参考测量面] " : "";
            var rmsTag = solvedPoses is not null && i < solvedPoses.Count
                ? $"  —  {solvedPoses[i].PointCount} 点 · RMS {solvedPoses[i].ReprojectionRmsPx:0.####} px"
                : "";
            items.Add($"#{i + 1} {refTag}{Path.GetFileName(_posePaths[i])}{rmsTag}");
        }
        _poseList.ItemsSource = items;
    }

    private async void SolveBoard_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var pattern = _boardPattern.SelectedValue as string ?? "chessboard";
            var cols = int.Parse(_boardCols.Text.Trim(), CultureInfo.InvariantCulture);
            var rows = int.Parse(_boardRows.Text.Trim(), CultureInfo.InvariantCulture);
            var spacing = double.Parse(_boardSpacing.Text.Trim(), CultureInfo.InvariantCulture);
            var unit = _boardUnit.Text.Trim();
            await SolveBoardForVerificationAsync(_boardImageBox.Text, pattern, cols, rows, spacing, unit);
        }
        catch (Exception ex)
        {
            _boardRmsText.Text = "自动标定求解失败：" + ex.Message;
            _boardRmsText.Foreground = Hex("#B91C1C");
            UiDialog.Show(this, ex.Message, "自动标定板求解", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal async Task<BoardCalibrationResult> SolveBoardForVerificationAsync(string imagePath, string pattern, int cols, int rows, double spacing, string unit = "mm")
    {
        if (_engine is null) throw new InvalidOperationException("当前窗口未连接到测量引擎，无法执行自动标定板求解。");
        _boardPattern.SelectedValue = pattern;
        _boardCols.Text = cols.ToString(CultureInfo.InvariantCulture);
        _boardRows.Text = rows.ToString(CultureInfo.InvariantCulture);
        _boardSpacing.Text = spacing.ToString("0.####", CultureInfo.InvariantCulture);
        _boardUnit.Text = unit;
        LoadBoardPreviewImage(imagePath);

        _solveBoardBtn.IsEnabled = false;
        _boardRmsText.Foreground = Hex("#1F3A5F");
        _boardRmsText.Text = "正在提取标定板特征并求解远心平面单应矩阵…";
        try
        {
            var res = await _engine.SolveBoardCalibrationAsync(imagePath, pattern, cols, rows, spacing, unit);
            res.Settings.GaugeChecks = CloneGaugeRecords();
            _solvedBoardSettings = res.Settings;
            Settings = res.Settings;
            LoadSettingsIntoControls(res.Settings, res.Settings.ImageWidth, res.Settings.ImageHeight);
            _boardRmsText.Foreground = Hex("#14704E");
            _boardRmsText.Text = $"远心单应求解成功！{res.PointCount} 点  |  重投影 RMS = {res.RmsPx:0.####} px  |  平面 RMS = {res.RmsWorld:0.#####} {res.Settings.Unit}  |  {res.Settings.ImageWidth}×{res.Settings.ImageHeight}";
            ApplyQualityBadge(_boardQualityBadge, _boardQualityText, res.RmsPx);
            _saveCalBtn.IsEnabled = true;

            RenderGridOverlay(_boardCanvas, res.DetectedPoints, cols, rows, $"已检出 {res.PointCount} 点 · RMS {res.RmsPx:0.####} px");
            return res;
        }
        finally
        {
            _solveBoardBtn.IsEnabled = true;
        }
    }

    private async void SolveMultiPose_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var pattern = _mpPattern.SelectedValue as string ?? "chessboard";
            var cols = int.Parse(_mpCols.Text.Trim(), CultureInfo.InvariantCulture);
            var rows = int.Parse(_mpRows.Text.Trim(), CultureInfo.InvariantCulture);
            var spacing = double.Parse(_mpSpacing.Text.Trim(), CultureInfo.InvariantCulture);
            var unit = _mpUnit.Text.Trim();
            await SolveMultiPoseForVerificationAsync(_posePaths.ToList(), _refPoseIndex, pattern, cols, rows, spacing, unit);
        }
        catch (Exception ex)
        {
            _mpRmsText.Text = "多姿态畸变标定失败：" + ex.Message;
            _mpRmsText.Foreground = Hex("#B91C1C");
            UiDialog.Show(this, ex.Message, "多姿态畸变标定", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal async Task<MultiPoseCalibrationResult> SolveMultiPoseForVerificationAsync(
        IReadOnlyList<string> imagePaths, int referencePoseIndex, string pattern, int cols, int rows, double spacing, string unit = "mm")
    {
        if (_engine is null) throw new InvalidOperationException("当前窗口未连接到测量引擎，无法执行多姿态标定。");
        _posePaths.Clear();
        _posePaths.AddRange(imagePaths);
        _refPoseIndex = Math.Clamp(referencePoseIndex, 0, Math.Max(0, _posePaths.Count - 1));
        _mpPattern.SelectedValue = pattern;
        _mpCols.Text = cols.ToString(CultureInfo.InvariantCulture);
        _mpRows.Text = rows.ToString(CultureInfo.InvariantCulture);
        _mpSpacing.Text = spacing.ToString("0.####", CultureInfo.InvariantCulture);
        _mpUnit.Text = unit;
        RefreshPoseListUi();
        if (_posePaths.Count > 0) LoadPreviewIntoCanvas(_mpCanvas, _posePaths[_refPoseIndex]);

        _solveMpBtn.IsEnabled = false;
        _mpRmsText.Foreground = Hex("#1F3A5F");
        _mpRmsText.Text = $"正在对 {_posePaths.Count} 张多姿态标定板联合求解相机内参与径向畸变…";
        try
        {
            var res = await _engine.SolveMultiPoseCameraCalibrationAsync(_posePaths, _refPoseIndex, pattern, cols, rows, spacing, unit);
            res.Settings.GaugeChecks = CloneGaugeRecords();
            _solvedMultiPoseSettings = res.Settings;
            Settings = res.Settings;
            LoadSettingsIntoControls(res.Settings, res.Settings.ImageWidth, res.Settings.ImageHeight);
            _tabs.SelectedIndex = 1;
            _mpRmsText.Foreground = Hex("#14704E");
            _mpRmsText.Text = $"多姿态畸变求解成功！（{res.Poses.Count} 姿态）全局重投影 RMS = {res.GlobalRmsPx:0.####} px  |  参考面去畸变 RMS = {res.ReferencePlaneRmsWorld:0.#####} {res.Settings.Unit}";
            ApplyQualityBadge(_mpQualityBadge, _mpQualityText, res.GlobalRmsPx);
            _mpIntrinsicText.Text = FormatIntrinsics(res.Settings.CameraParameters);
            RefreshPoseListUi(res.Poses);
            RenderGridOverlay(_mpCanvas, res.ReferenceDetectedPoints, cols, rows, $"参考面 {res.ReferencePointCount} 点 · 全局 RMS {res.GlobalRmsPx:0.####} px");
            UpdateSaveCalButtonState();
            return res;
        }
        finally
        {
            _solveMpBtn.IsEnabled = true;
        }
    }

    private static void RenderGridOverlay(MeasurementCanvas canvas, List<ImagePoint> detected, int cols, int rows, string label)
    {
        var pts = detected.Select(p => new Point(p.X, p.Y)).ToList();
        var rowSegs = new List<IReadOnlyList<Point>>();
        if (cols >= 2 && rows >= 2 && pts.Count == cols * rows)
        {
            for (var rIdx = 0; rIdx < rows; rIdx++)
                rowSegs.Add(pts.Skip(rIdx * cols).Take(cols).ToList());
            for (var cIdx = 0; cIdx < cols; cIdx++)
                rowSegs.Add(Enumerable.Range(0, rows).Select(rIdx => pts[rIdx * cols + cIdx]).ToList());
        }
        var overlays = new List<CanvasOverlay>();
        if (pts.Count >= 2)
            overlays.Add(new CanvasOverlay("calib-grid", "sample-path", pts[0].X, pts[0].Y, pts[^1].X, pts[^1].Y, label, "OK", Points: pts, SampleSegments: rowSegs));
        canvas.Overlays = overlays;
    }

    private void PopulateGaugeSourceCandidates()
    {
        var candidates = (_latestRun?.Items ?? [])
            .Where(i => !i.IsReference
                && i.Verdict is "OK" or "NG"
                && i.Value is double v && double.IsFinite(v) && v > 0
                && !string.IsNullOrWhiteSpace(i.Unit)
                && !string.Equals(i.Unit, "px", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(i.Unit, "°", StringComparison.Ordinal))
            .Select(i => new GaugeMeasureCandidate($"{i.Name}  =  {i.Value!.Value:0.#####} {i.Unit}  ({i.Verdict})", i))
            .ToList();

        if (candidates.Count == 0)
        {
            _boundMeasuredItem = null;
            _gaugeSourceCombo.ItemsSource = new[] { new GaugeMeasureCandidate("（无可用的已标定工作台实测尺寸）", new ItemResult()) };
            _gaugeSourceCombo.SelectedIndex = 0;
            _gaugeSourceCombo.IsEnabled = false;
            _bindMeasuredBtn.IsEnabled = false;
            _addGaugeBtn.IsEnabled = false;
            _gaugeMeasuredBox.Text = "";
            _gaugeSourceHint.Foreground = Hex("#B45309");
            _gaugeSourceHint.Text = "请先应用物理标定并在工作台实测标准量块后，再打开本页带入实测值并录入校验档案（禁止手工输入实测值）。";
            return;
        }

        _gaugeSourceCombo.ItemsSource = candidates;
        _gaugeSourceCombo.IsEnabled = true;
        _bindMeasuredBtn.IsEnabled = true;
        _addGaugeBtn.IsEnabled = true;
        _gaugeSourceCombo.SelectedIndex = 0;
        ApplyBoundGaugeCandidate();
    }

    private void ApplyBoundGaugeCandidate()
    {
        if (!_gaugeSourceCombo.IsEnabled || _gaugeSourceCombo.SelectedItem is not GaugeMeasureCandidate cand || cand.Item.Value is not double val)
        {
            _boundMeasuredItem = null;
            _gaugeMeasuredBox.Text = "";
            return;
        }
        _boundMeasuredItem = cand.Item;
        _gaugeMeasuredBox.Text = val.ToString("0.#####", CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(_gaugeOpBox.Text) && !string.IsNullOrWhiteSpace(_latestRun?.OperatorName))
            _gaugeOpBox.Text = _latestRun.OperatorName;
        var ts = _latestRun is not null ? _latestRun.Timestamp.ToLocalTime().ToString("HH:mm:ss") : "";
        _gaugeSourceHint.Foreground = Hex("#14704E");
        _gaugeSourceHint.Text = $"已绑定工作台实测项「{cand.Item.Name}」（{val:0.#####} {cand.Item.Unit}，采集时间 {ts}），点击「+ 添加量块校验记录」自动判定并归档。";
    }

    private string ResolveActiveCalibrationUnitForGauge()
    {
        if (_solvedBoardSettings is { Method: not "none" } b && !string.IsNullOrWhiteSpace(b.Unit))
            return b.Unit.Trim();
        if (_solvedMultiPoseSettings is { Method: not "none" } m && !string.IsNullOrWhiteSpace(m.Unit))
            return m.Unit.Trim();
        if (_method.SelectedIndex == 0) return "px";
        var u = _unit.Text.Trim();
        return string.IsNullOrWhiteSpace(u) ? "px" : u;
    }

    private void AddGaugeRecord_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_boundMeasuredItem is not { Value: double meas } || !double.IsFinite(meas))
                throw new InvalidOperationException("请先在工作台执行物理标定后的量块实测，并选择实测尺寸项带入实测值。");

            var activeUnit = ResolveActiveCalibrationUnitForGauge();
            if (string.Equals(activeUnit, "px", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("当前标定处于未标定 px 状态，请先完成并应用物理标定后再录入量块校验记录。");

            var measUnit = (_boundMeasuredItem.Unit ?? "").Trim();
            if (!string.Equals(measUnit, activeUnit, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"工作台实测单位（{measUnit}）与当前标定单位（{activeUnit}）不一致，请应用标定后重新实测标准量块。");

            var nom = N(_gaugeNominalBox.Text);
            var tol = N(_gaugeTolBox.Text);
            AddGaugeRecordForVerification(_gaugeLabelBox.Text, nom, meas, tol, activeUnit, _gaugeOpBox.Text);
        }
        catch (Exception ex)
        {
            UiDialog.Show(this, ex.Message, "量块校验输入检查", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal GaugeBlockCheckRecord AddGaugeRecordForVerification(string label, double nominal, double measured, double tolerance, string unit = "mm", string op = "")
    {
        var rec = CalibrationGaugeVerifier.CreateRecord(label, nominal, measured, tolerance, unit, op);
        _gaugeRecords.Add(rec);
        if (_solvedBoardSettings is not null) _solvedBoardSettings.GaugeChecks = CloneGaugeRecords();
        if (_solvedMultiPoseSettings is not null) _solvedMultiPoseSettings.GaugeChecks = CloneGaugeRecords();
        RefreshGaugeListUi();
        return rec;
    }

    private void RefreshGaugeListUi()
    {
        _gaugeListBox.ItemsSource = _gaugeRecords
            .Select(r => $"{r.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm}  {CalibrationGaugeVerifier.FormatSummary(r)}" + (string.IsNullOrWhiteSpace(r.OperatorName) ? "" : $"  [{r.OperatorName}]"))
            .ToList();
        if (_gaugeRecords.Count == 0)
        {
            _gaugeSummaryText.Foreground = Hex("#5A6674");
            _gaugeSummaryText.Text = "尚无标准量块校验记录。";
        }
        else
        {
            var okN = _gaugeRecords.Count(r => r.Passed);
            var units = _gaugeRecords.Select(r => (r.Unit ?? "mm").Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string maxDevSummary;
            if (units.Count == 1)
            {
                var maxDev = _gaugeRecords.Max(r => Math.Abs(r.Deviation));
                maxDevSummary = $"最大绝对偏差 {maxDev:0.#####} {units[0]}";
            }
            else
            {
                var maxUm = _gaugeRecords.Max(r =>
                {
                    var scaleFromMm = ToleranceTableStore.UnitScaleFromMm(r.Unit);
                    var mm = Math.Abs(r.Deviation) / (scaleFromMm > 0 ? scaleFromMm : 1.0);
                    return mm * 1000.0;
                });
                maxDevSummary = $"最大绝对偏差 {maxUm:0.##} μm（跨单位统一换算）";
            }
            _gaugeSummaryText.Foreground = okN == _gaugeRecords.Count ? Hex("#14704E") : Hex("#B91C1C");
            _gaugeSummaryText.Text = $"共 {_gaugeRecords.Count} 条量块校验记录（合格 {okN} / 超差 {_gaugeRecords.Count - okN}，{maxDevSummary}）。";
        }
    }

    private void ExportGaugeCsv_Click(object sender, RoutedEventArgs e)
    {
        if (_gaugeRecords.Count == 0) { UiDialog.Show(this, "尚无标准量块校验记录可供导出。", "导出校验记录"); return; }
        try
        {
            var d = new SaveFileDialog { Title = "导出标准量块校验记录", Filter = "CSV 文件|*.csv", FileName = $"gauge-check-{DateTime.Now:yyyyMMdd}.csv", InitialDirectory = LocalSettingsStore.Load(_settingsPath).DataDirectory };
            if (d.ShowDialog(this) != true) return;
            var sb = new StringBuilder();
            sb.AppendLine("时间,量块名称,标称值,实测值,偏差,允许误差,单位,判定,校验员");
            foreach (var r in _gaugeRecords)
                sb.AppendLine(string.Join(",", r.Timestamp.ToString("O"), $"\"{r.Label.Replace("\"", "\"\"")}\"", r.NominalValue.ToString("G12", CultureInfo.InvariantCulture), r.MeasuredValue.ToString("G12", CultureInfo.InvariantCulture), r.Deviation.ToString("G12", CultureInfo.InvariantCulture), r.Tolerance.ToString("G12", CultureInfo.InvariantCulture), r.Unit, r.Passed ? "OK" : "NG", $"\"{r.OperatorName.Replace("\"", "\"\"")}\""));
            File.WriteAllText(d.FileName, sb.ToString(), new UTF8Encoding(true));
            _gaugeSummaryText.Foreground = Hex("#14704E");
            _gaugeSummaryText.Text = $"已导出标准量块校验 CSV：{d.FileName}";
        }
        catch (Exception ex)
        {
            UiDialog.Show(this, "导出校验记录失败：" + ex.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private List<GaugeBlockCheckRecord> CloneGaugeRecords() =>
        JsonSerializer.Deserialize<List<GaugeBlockCheckRecord>>(JsonSerializer.Serialize(_gaugeRecords)) ?? [];

    private async void SaveCal_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var current = BuildSettingsFromUi();
            if (current.Method == "none") throw new InvalidOperationException("当前为未标定状态，无需保存标定文件。");
            if (_engine is not null) await _engine.ValidateCalibrationAsync(current);
            var d = new SaveFileDialog { Title = "保存标定文件", Filter = "标定文件|*.fmcal|JSON|*.json", FileName = "calibration.fmcal", InitialDirectory = LocalSettingsStore.Load().DataDirectory };
            if (d.ShowDialog(this) != true) return;
            ProgramStorage.SaveCalibration(current, d.FileName);
            _boardRmsText.Text = _mpRmsText.Text = $"标定文件已保存：{d.FileName}";
        }
        catch (Exception ex) { UiDialog.Show(this, ex.Message, "保存标定失败", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void LoadCal_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Title = "载入标定文件", Filter = "标定文件|*.fmcal;*.json|所有文件|*.*", InitialDirectory = LocalSettingsStore.Load().DataDirectory };
        if (d.ShowDialog(this) != true) return;
        try
        {
            var loaded = ProgramStorage.LoadCalibration(d.FileName);
            Settings = loaded;
            _gaugeRecords.Clear();
            _gaugeRecords.AddRange(loaded.GaugeChecks ?? []);
            LoadSettingsIntoControls(loaded, loaded.ImageWidth, loaded.ImageHeight);
            RefreshGaugeListUi();
            _tabs.SelectedIndex = loaded.Method == "projective" ? 0
                : (loaded.Method == "camera" && (string.Equals(loaded.LensType, "standard", StringComparison.OrdinalIgnoreCase) || loaded.MultiPoseCount > 0)) ? 1 : 2;
            UpdateSaveCalButtonState();
            _boardRmsText.Foreground = _mpRmsText.Foreground = Hex("#14704E");
            _boardRmsText.Text = _mpRmsText.Text = $"已载入标定文件：{Path.GetFileName(d.FileName)} · {loaded.Description}";
        }
        catch (Exception ex) { UiDialog.Show(this, ex.Message, "载入标定失败", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private async void SetMachineDefault_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await SaveAsMachineDefaultCoreAsync(SelectedMachineLensMode, interactive: true);
        }
        catch (Exception ex)
        {
            UiDialog.Show(this, ex.Message, "保存本机默认标定失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal Task<string> SaveAsMachineDefaultForVerificationAsync(FlashMeasure.Core.Hardware.OpticalLensMode mode) =>
        SaveAsMachineDefaultCoreAsync(mode, interactive: false);

    private async Task<string> SaveAsMachineDefaultCoreAsync(FlashMeasure.Core.Hardware.OpticalLensMode mode, bool interactive)
    {
        var current = BuildSettingsFromUi();
        if (current.Method == "none") throw new InvalidOperationException("当前为未标定状态，无法设为本机出厂默认标定。");
        if (_engine is not null) await _engine.ValidateCalibrationAsync(current);
        if (interactive && !_bypassAccessCheck && !AccessGuard.EnsureAdminAccess(this, _settingsPath))
            return "";

        var st = LocalSettingsStore.Load(_settingsPath);
        if (interactive && MachineCalibrationStore.TryLoadDefault(st, mode, out _, out _, ignoreAutoApplyFlag: true))
        {
            var overwrite = MessageBox.Show(
                this,
                $"本机「{MachineCalibrationStore.ModeLabel(mode)}模式」已存在出厂默认标定。\n确定用当前标定覆盖本机默认标定吗？覆盖后将影响后续所有新建程序。",
                "覆盖本机默认标定确认",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (overwrite != MessageBoxResult.Yes) return "";
        }
        var savedPath = MachineCalibrationStore.SaveMachineDefault(st, mode, current, _settingsPath);
        AccessGuard.Log(st.DataDirectory, "更新本机默认标定", $"{MachineCalibrationStore.ModeLabel(mode)} · {current.Method} · {current.Unit} → {savedPath}");
        MachineDefaultChanged = true;
        RefreshMachineDefaultSummary();
        var msg = $"已将当前标定设为本机「{MachineCalibrationStore.ModeLabel(mode)}模式」出厂默认标定（单位：{current.Unit}）；后续新建程序、单品与自动测量将自动继承。";
        _boardRmsText.Foreground = _mpRmsText.Foreground = Hex("#0F5132");
        _boardRmsText.Text = _mpRmsText.Text = msg;
        return savedPath;
    }

    private void LoadMachineDefault_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var mode = SelectedMachineLensMode;
            var st = LocalSettingsStore.Load(_settingsPath);
            if (!MachineCalibrationStore.TryLoadDefault(st, mode, out var loaded, out var path, ignoreAutoApplyFlag: true) || loaded is null)
            {
                UiDialog.Show(this, $"当前尚未配置本机「{MachineCalibrationStore.ModeLabel(mode)}模式」默认标定。", "本机默认标定", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            Settings = loaded;
            _gaugeRecords.Clear();
            _gaugeRecords.AddRange(loaded.GaugeChecks ?? []);
            LoadSettingsIntoControls(loaded, loaded.ImageWidth, loaded.ImageHeight);
            RefreshGaugeListUi();
            _tabs.SelectedIndex = loaded.Method == "projective" ? 0
                : (loaded.Method == "camera" && (string.Equals(loaded.LensType, "standard", StringComparison.OrdinalIgnoreCase) || loaded.MultiPoseCount > 0)) ? 1 : 2;
            UpdateSaveCalButtonState();
            _boardRmsText.Foreground = _mpRmsText.Foreground = Hex("#14704E");
            _boardRmsText.Text = _mpRmsText.Text = $"已载入本机「{MachineCalibrationStore.ModeLabel(mode)}」出厂默认标定（{Path.GetFileName(path)} · {loaded.Unit}）";
        }
        catch (Exception ex) { UiDialog.Show(this, ex.Message, "载入本机默认标定失败", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private CalibrationSettings BuildSettingsFromUi()
    {
        if (_tabs.SelectedIndex == 0)
        {
            if (_solvedBoardSettings is not null)
            {
                var copy = JsonSerializer.Deserialize<CalibrationSettings>(JsonSerializer.Serialize(_solvedBoardSettings))!;
                copy.GaugeChecks = CloneGaugeRecords();
                return copy;
            }
            throw new FormatException("当前页尚未求解远心平面单应标定。请先点击「提取特征并求解单应标定」，或切换到其他选项卡。");
        }
        if (_tabs.SelectedIndex == 1)
        {
            if (_solvedMultiPoseSettings is not null)
            {
                var copy = JsonSerializer.Deserialize<CalibrationSettings>(JsonSerializer.Serialize(_solvedMultiPoseSettings))!;
                copy.GaugeChecks = CloneGaugeRecords();
                return copy;
            }
            throw new FormatException("当前页尚未求解多姿态畸变标定。请先添加 ≥ 3 张多姿态标定板图像并点击求解。");
        }

        var method = _method.SelectedIndex switch { 1 => "affine", 2 => "camera", 3 => "projective", _ => "none" };
        if (method == "projective")
        {
            if (_solvedBoardSettings is null || _solvedBoardSettings.ProjectiveMatrix.Length != 9)
                throw new FormatException("请先在「远心镜头」页完成求解或载入有效 .fmcal 标定文件。");
            var copy = JsonSerializer.Deserialize<CalibrationSettings>(JsonSerializer.Serialize(_solvedBoardSettings))!;
            copy.GaugeChecks = CloneGaugeRecords();
            return copy;
        }

        var s = new CalibrationSettings { Method = method, Unit = _unit.Text.Trim(), Description = "用户输入的标定数据", GaugeChecks = CloneGaugeRecords() };
        if (s.Method != "none" && string.IsNullOrWhiteSpace(s.Unit)) throw new FormatException("请填写实际单位。");
        if (s.Method != "none")
        {
            s.ImageWidth = int.Parse(_width.Text, CultureInfo.InvariantCulture);
            s.ImageHeight = int.Parse(_height.Text, CultureInfo.InvariantCulture);
            if (s.ImageWidth <= 0 || s.ImageHeight <= 0) throw new FormatException("请输入有效标定图像尺寸。");
        }
        if (s.Method == "affine")
        {
            foreach (var line in _pairs.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var p = line.Split([',', '，', ';', '\t', ' '], StringSplitOptions.RemoveEmptyEntries);
                if (p.Length != 4) throw new FormatException("每行应有4个数字。");
                s.ImagePoints.Add(new(N(p[0]), N(p[1]))); s.WorldPoints.Add(new(N(p[2]), N(p[3])));
            }
            if (s.ImagePoints.Count < 3) throw new FormatException("平面点对标定至少需要 3 组非共线点对。");
        }
        if (s.Method == "camera")
        {
            s.LensType = "standard";
            s.CameraModel = _model.Text.Trim();
            s.CameraParameters = JsonSerializer.Deserialize<double[]>(_camera.Text) ?? [];
            s.WorldInCameraPose = JsonSerializer.Deserialize<double[]>(_pose.Text) ?? [];
            if (s.CameraParameters.Any(v => !double.IsFinite(v)) || s.WorldInCameraPose.Any(v => !double.IsFinite(v)))
                throw new FormatException("相机内参及变换矩阵中的所有数值均须为有限数字。");
            s.PlaneZ = N(_planeZ.Text);
            if (_solvedMultiPoseSettings is { } mp &&
                string.Equals(mp.CameraModel, s.CameraModel, StringComparison.Ordinal) &&
                mp.ImageWidth == s.ImageWidth && mp.ImageHeight == s.ImageHeight &&
                string.Equals(mp.Unit, s.Unit, StringComparison.Ordinal) &&
                Math.Abs(mp.PlaneZ - s.PlaneZ) < 1e-9 &&
                mp.CameraParameters.SequenceEqual(s.CameraParameters) &&
                mp.WorldInCameraPose.SequenceEqual(s.WorldInCameraPose))
            {
                var preserved = JsonSerializer.Deserialize<CalibrationSettings>(JsonSerializer.Serialize(mp))!;
                preserved.GaugeChecks = CloneGaugeRecords();
                return preserved;
            }
        }
        return s;
    }

    async void Apply(object sender, RoutedEventArgs e)
    {
        try
        {
            var candidate = BuildSettingsFromUi();
            if (_engine is not null && candidate.Method != "none")
                await _engine.ValidateCalibrationAsync(candidate);
            Settings = candidate;
            DialogResult = true;
        }
        catch (Exception ex) { UiDialog.Show(this, ex.Message, "标定数据验证失败", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
