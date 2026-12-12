using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using FlashMeasure.Core;
using FlashMeasure.App.Controls;

namespace FlashMeasure.App;

public partial class MainWindow : Window
{
    readonly Lazy<MeasurementEngine> _nativeEngine = new(() => new MeasurementEngine());
    MeasurementEngine _engine => _nativeEngine.Value;
    MeasurementProgram _program = new();
    IntegrationPlan? _integrationPlan;
    ModelRecognitionPlan? _recognitionPlan;
    string _imagePath = "";
    string _setupImagePath = "", _inspectionImagePath = "";
    bool _lastImageFromLiveCamera;
    string _lastCameraCapturedPath = "";
    bool _productionProgramReady, _setupProgramReady, _awaitingNext, _sampleLoaded;
    readonly bool _diagnostic;
    readonly bool _singleMode;
    readonly bool _usesIsolatedOptions;
    LocalSettings _options;
    string _sampleName = "stamped-part";
    bool _busy, _dirty, _production;
    string? _redrawId;
    string? _maskTargetId;
    MeasurementKind? _pendingDrawKind;
    bool _pendingManualSegment;
    GuidedFlow? _guidedFlow;
    Button? _activeToolButton;
    RunResult? _lastRun;
    string _cachedCadDocPath = "";
    long _cachedCadDocTicks;
    string _loadingCadDocKey = "";
    DxfDocument? _cachedCadDoc;
    int _smartEdgeVersion;
    SmartSnapLine? _pendingSmartLineHint;
    bool IsManualMeasureOn => ManualMeasureQuickSwitch?.IsChecked == true;

    internal sealed class GuidedFlow
    {
        public string Title { get; init; } = "";
        public string ItemNamePrefix { get; init; } = "";
        public MeasurementKind ResultKind { get; init; }
        public string Step1Accept { get; init; } = ""; // "line" | "circle" | "point" | "any" | "circle-or-point"
        public string? Step2Accept { get; init; }      // null for 1-step tools
        public string Step1Prompt { get; init; } = "";
        public string Step2Prompt { get; init; } = "";
        public bool AllowEitherOrder { get; init; }
        public bool PreferPointForCircleOrPoint { get; init; }
        public bool? UserPrefersCircleForCircleOrPoint { get; set; }
        public bool ActiveCircleOrPointUsesCircle => UserPrefersCircleForCircleOrPoint ?? !PreferPointForCircleOrPoint;
        public string? FirstId { get; set; }
        public string? FirstName { get; set; }
        public bool Step1WasAutoCreated { get; set; }
        public bool CapturedUndoForStep1 { get; set; }
        public string? ResolvedStep2Accept { get; set; }
        public string? ResolvedStep2Prompt { get; set; }
    }
    IntegrationRunResult? _lastIntegrationRun;
    int _okCount, _ngCount;
    readonly string _dataDir;

    // Undo / Redo history for setup mode
    readonly Stack<string> _undoStack = new();
    readonly Stack<string> _redoStack = new();
    const int MaxHistoryDepth = 40;
    string? _copiedItemJson;
    int _pasteCascade;

    // Last saved continuous cycle paths for instrument layout spec "取消保存"
    List<string> _lastSavedRecordPaths = [];
    string? _lastAppendedCustomCsvPath;
    long _lastAppendedCustomCsvPrevLength = -1;
    bool _lastCycleWasOk;
    string _lastSerialBeforeIncrement = "";
    bool _syncingZoom;
    bool _syncingViewMode;
    bool _syncingToolSwitches;
    bool _selectedPaneDismissed;
    bool _templateSelected;
    int _selectedViewIndex;
    string _labelDisplayMode = "name-value";
    readonly List<IntegrationStepResult> _multiFaceSteps = [];
    int _multiFaceIndex;

    static SolidColorBrush Hex(string value)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(value)!;
        b.Freeze();
        return b;
    }

    static readonly Brush OkTextBrush = Hex("#00E65B");
    static readonly Brush WarnTextBrush = Hex("#FFD600");
    static readonly Brush NgTextBrush = Hex("#FF4747");
    static readonly Brush FailTextBrush = Hex("#FF6A4D");
    static readonly Brush RefTextBrush = Hex("#E6ECF4");
    static readonly Brush OkBadgeBg = Hex("#093A21");
    static readonly Brush OkBadgeBorder = Hex("#147A46");
    static readonly Brush WarnBadgeBg = Hex("#4A3D00");
    static readonly Brush WarnBadgeBorder = Hex("#B89800");
    static readonly Brush NgBadgeBg = Hex("#5B1111");
    static readonly Brush NgBadgeBorder = Hex("#9E2525");
    static readonly Brush FailBadgeBg = Hex("#4E1A12");
    static readonly Brush FailBadgeBorder = Hex("#8F3B22");
    static readonly Brush RefBadgeBg = Hex("#262C34");
    static readonly Brush RefBadgeBorder = Hex("#454E5B");

    public MainWindow(bool production = false, bool diagnostic = false, string? dataDirectory = null, string? initialProgramPath = null, bool single = false, bool startNewSetup = false, MeasurementProgram? initialProgram = null)
    {
        _usesIsolatedOptions = dataDirectory != null;
        if (_usesIsolatedOptions)
        {
            _options = new LocalSettings { DataDirectory = dataDirectory! };
        }
        else
        {
            try { _options = LocalSettingsStore.Load(); }
            catch { _options = new LocalSettings(); }
        }
        _dataDir = dataDirectory ?? _options.DataDirectory;
        _diagnostic = diagnostic; _singleMode = single; _setupProgramReady = single || startNewSetup || initialProgram is not null;
        InitializeComponent();
        if (!diagnostic)
        {
            var wa = SystemParameters.WorkArea;
            if (wa.Width > 0 && Width > wa.Width * 0.96) Width = Math.Max(MinWidth, wa.Width * 0.96);
            if (wa.Height > 0 && Height > wa.Height * 0.95) Height = Math.Max(MinHeight, wa.Height * 0.95);
        }
        Icon = AppTheme.WindowIconImage;
        InitializeToolIcons();
        InitializeHardwareControlBar();
        InitializeIndustrialComm();
#if INCLUDE_VERIFICATION
        if (diagnostic) App.PrepareHiddenVerification(this);
#endif
        CanvasView.RegionDrawn += RegionDrawn;
        CanvasView.SmartLineSnapped += OnCanvasSmartLineSnapped;
        CanvasView.SmartCircleSnapped += OnCanvasSmartCircleSnapped;
        CanvasView.SmartArcSnapped += OnCanvasSmartArcSnapped;
        CanvasView.ArcDrawn3Pt += OnCanvasArcDrawn3Pt;
        CanvasView.RegionEdited += OnCanvasRegionEdited;
        CanvasView.SearchWidthEdited += OnCanvasSearchWidthEdited;
        CanvasView.CircleRingEdited += OnCanvasCircleRingEdited;
        CanvasView.LineBoxEdited += OnCanvasLineBoxEdited;
        CanvasView.ArcAnglesEdited += OnCanvasArcAnglesEdited;
        CanvasView.ArcEdited3Pt += OnCanvasArcEdited3Pt;
        CanvasView.LabelMoved += OnCanvasLabelMoved;
        CanvasView.DimensionOffsetEdited += OnCanvasDimensionOffsetEdited;
        CanvasView.OverlaySelected += OnOverlaySelected;
        CanvasView.OverlayDoubleClicked += OnCanvasOverlayDoubleClicked;
        CanvasView.RightClickCancelRequested += OnCanvasRightClickCancel;
        CanvasView.ContextMenuPreparing += OnCanvasContextMenuPreparing;
        CanvasView.ZoomChanged += OnCanvasZoomChanged;
        CanvasView.PointerProbed += OnCanvasPointerProbed;
        EdgeProfileView.ThresholdChanged += OnEdgeProfileThresholdChanged;
        AppTheme.ThemeChanged += OnAppThemeChanged;
        UiStrings.LanguageChanged += ApplyThemeAndLanguage;
        Action<string, Exception> onAuditFail = (msg, _) => Dispatcher.BeginInvoke(() => Status("⚠ " + msg));
        AuditLogStore.WriteFailed += onAuditFail;
        Closed += (_, _) =>
        {
            AppTheme.ThemeChanged -= OnAppThemeChanged;
            UiStrings.LanguageChanged -= ApplyThemeAndLanguage;
            AuditLogStore.WriteFailed -= onAuditFail;
            if (!_diagnostic) SessionRecoveryStore.ClearCheckpoint(_dataDir);
        };
        EnlargedResultBox.IsChecked = _options.DefaultEnlargedOled;
        if (!string.IsNullOrEmpty(_options.DefaultOperatorName) && !diagnostic) OperatorBox.Text = _options.DefaultOperatorName;
        _production = production;
        if (production) PrepareProduction();
        else
        {
            var startupInherited = initialProgram is null && initialProgramPath is null && ApplyMachineDefaultCalibrationIfAvailable(_program);
            var calNote = startupInherited ? $"（已继承本机{MachineCalibrationStore.ModeLabel(_program.Illumination.LensMode)}标定 · {_program.Calibration.Unit}）" : "";
            RefreshProgram();
            SetMode(false);
            ClearInput(single
                ? $"单品测量{calNote} · 请导入工件图像，然后添加本次测量项目。"
                : startNewSetup
                    ? $"新建程序{calNote} · 请先导入参考图像，再添加测量要素。"
                    : "请选择新建或打开测量设定程序。");
        }
        ApplyThemeAndLanguage();
        Loaded += async (_, _) =>
        {
            if (initialProgram is not null) await Guard(() => LoadConvertedProgramAsync(initialProgram));
            else if (initialProgramPath != null) await Guard(() => OpenProgramForMode(initialProgramPath));
            else if (production && !diagnostic) await ChooseProgram();
        };
    }

    internal LocalSettings GetEffectiveLocalSettings()
    {
        if (!_usesIsolatedOptions)
        {
            try { _options = LocalSettingsStore.Load(); } catch { }
        }
        return _options;
    }

    internal bool ApplyMachineDefaultCalibrationIfAvailable(MeasurementProgram target, FlashMeasure.Core.Hardware.OpticalLensMode? modeOverride = null)
    {
        var settings = GetEffectiveLocalSettings();
        var mode = modeOverride ?? _hardware?.Camera.LensMode ?? target.Illumination.LensMode;
        if (MachineCalibrationStore.TryLoadDefault(settings, mode, out var cal, out _) && cal is not null)
        {
            target.Calibration = cal;
            target.Illumination.LensMode = mode;
            return true;
        }
        return false;
    }

    internal async Task LoadConvertedProgramAsync(MeasurementProgram converted)
    {
        ClearHistory();
        _integrationPlan = null;
        _recognitionPlan = null;
        _program = ProgramStorage.Snapshot(converted);
        _program.FilePath = "";
        _dirty = true;
        _setupProgramReady = true;
        _sampleLoaded = false;
        SetMode(false);
        RefreshProgram();
        if (!string.IsNullOrWhiteSpace(_program.ReferenceImagePath) && File.Exists(_program.ReferenceImagePath))
        {
            await LoadImage(_program.ReferenceImagePath);
            if (!_diagnostic) await LivePreviewMeasureAsync();
        }
        Status($"已从自动测量导入「{_program.Name}」（{_program.Items.Count} 个要素）；可继续微调公差、注册图样并保存。");
    }

    static void SetToolbarContent(ContentControl btn, string iconName, string? label = null)
    {
        var stroke = AppTheme.IsDark ? AppTheme.Solid("#DCE5F2") : InstrumentIcons.DarkStroke;
        var accent = AppTheme.Solid(AppTheme.Current.BrandHighlight);
        if (string.IsNullOrEmpty(label))
        {
            btn.Content = InstrumentIcons.Create(iconName, 16, accent, stroke);
            return;
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var ic = InstrumentIcons.Create(iconName, 15, accent, stroke);
        ic.Margin = new Thickness(0, 0, 4, 0);
        row.Children.Add(ic);
        var tb = new TextBlock { Text = label, FontSize = 11.5 };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        row.Children.Add(tb);
        btn.Content = row;
    }

    void OnAppThemeChanged()
    {
        InitializeToolIcons();
        ApplyThemeAndLanguage();
    }

    void SetUiLanguage(string lang)
    {
        UiStrings.CurrentLanguage = lang;
        if (!_diagnostic)
        {
            try
            {
                var st = LocalSettingsStore.Load();
                st.UiLanguage = UiStrings.CurrentLanguage;
                LocalSettingsStore.Save(st);
            }
            catch { }
        }
    }

    void ToggleLanguage_Click(object sender, RoutedEventArgs e) => SetUiLanguage(UiStrings.NextToggleLanguage());

    void RebuildLanguageMenu()
    {
        if (LanguageMenu is null) return;
        LanguageMenu.Items.Clear();
        foreach (var pack in UiStrings.AvailableLanguages)
        {
            var code = pack.Code;
            var mi = new MenuItem
            {
                Header = pack.DisplayName,
                IsCheckable = true,
                IsChecked = string.Equals(UiStrings.CurrentLanguage, code, StringComparison.OrdinalIgnoreCase)
            };
            WpfLocalizer.SetSkip(mi, true);
            mi.Click += (_, _) => SetUiLanguage(code);
            LanguageMenu.Items.Add(mi);
        }
    }

    void ApplyToolsTabHeaders()
    {
        if (TabBasic is null) return;
        static object MakeHeader(string key)
        {
            var label = UiStrings.T(key);
            if (WpfLocalizer.ContainsCjk(label))
            {
                var stacked = string.Join("\n", label.EnumerateRunes().Select(r => r.ToString()));
                var tbCjk = new TextBlock
                {
                    Text = stacked,
                    FontSize = 10.2,
                    FontWeight = FontWeights.SemiBold,
                    TextAlignment = TextAlignment.Center,
                    LineHeight = 12.2,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight
                };
                WpfLocalizer.SetSkip(tbCjk, true);
                return tbCjk;
            }
            var tbLatin = new TextBlock
            {
                Text = label,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                LayoutTransform = new RotateTransform(90)
            };
            WpfLocalizer.SetSkip(tbLatin, true);
            return tbLatin;
        }
        TabBasic.Header = MakeHeader("tab.basic");
        TabAux.Header = MakeHeader("tab.aux");
        TabApp.Header = MakeHeader("tab.app");
        TabGdt.Header = MakeHeader("tab.gdt");
        TabFeature.Header = MakeHeader("tab.feature");
        TabItems.Header = MakeHeader("tab.items");
    }

    void About_Click(object sender, RoutedEventArgs e)
    {
        new AboutWindow { Owner = this }.ShowDialog();
    }

    void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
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
            Status(UiStrings.L($"已导出系统诊断包（含 {count} 项文件）：{Path.GetFileName(dlg.FileName)}", $"Exported diagnostic bundle ({count} items): {Path.GetFileName(dlg.FileName)}"));
        }
        catch (Exception ex)
        {
            UiDialog.Show(ex.Message, UiStrings.L("导出诊断包失败", "Diagnostic Export Failed"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal void ApplyThemeAndLanguage()
    {
        var brandPrefix = UiStrings.IsEnglish && AppTheme.BrandChineseTitle == "闪测工作台" ? AppTheme.BrandName : AppTheme.BrandChineseTitle;
        var progTitle = string.IsNullOrWhiteSpace(_program?.Name) ? "" : (UiStrings.IsDefaultLanguage ? _program.Name : FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(_program.Name));
        Title = string.IsNullOrWhiteSpace(progTitle) ? brandPrefix : $"{brandPrefix} — {progTitle}{(_dirty ? " *" : "")}";
        MainDropMenu.Header = UiStrings.T("tb.menu");
        HomeSquareLabel.Text = UiStrings.T("btn.home");
        ProgramDataLabel.Text = UiStrings.T("lbl.program_data");
        SelectProgramButton.Content = UiStrings.T("btn.select_prog");
        RebuildLanguageMenu();
        DatumStripButton.Content = UiStrings.T("btn.datum");
        BatchToleranceButton.Content = UiStrings.T("btn.tolerance");
        OverviewEditButton.Content = UiStrings.T("btn.overview");
        LotLabel.Text = UiStrings.T("lbl.lot");
        SerialLabel.Text = UiStrings.T("lbl.serial");
        OperatorLabel.Text = UiStrings.T("lbl.operator");

        // Compact instrument layout spec pure-icon top bar & Page 4-5 bottom icon bar
        NewProgramButton.ToolTip = _singleMode ? UiStrings.L("新建单品测量 (Ctrl+N)", "New Single Measurement (Ctrl+N)") : UiStrings.T("tb.new") + " (Ctrl+N)";
        OpenProgramButton.ToolTip = _production ? UiStrings.T("tb.select_prog") : UiStrings.T("tb.open") + " (Ctrl+O)";
        SaveProgramButton.ToolTip = UiStrings.T("tb.save") + " (Ctrl+S)";
        ImportImageButton.ToolTip = UiStrings.T("tb.import");
        LoadDemoButton.ToolTip = _singleMode ? UiStrings.L("载入样例图", "Load Sample Image") : UiStrings.T("tb.sample");
        FitButton.ToolTip = UiStrings.T("tb.fit") + " (Home)";
        InitializeToolIcons();
        ApplyToolsTabHeaders();

        var (bg, bd) = AppTheme.ModeBannerBrushes(_production, _singleMode);
        PanelHeaderBorder.Background = bg;
        PanelHeaderBorder.BorderBrush = bd;
        PanelTitle.Text = _singleMode ? UiStrings.T("mode.single") : _production ? UiStrings.T("mode.continuous") : UiStrings.T("mode.setup");

        UpdateControls();
        UpdateQuickBars();
        UpdateProductionStandby();
        RefreshTelemetryReadout();
        UpdateCommIndicator();
        WpfLocalizer.Apply(this);
        RefreshTemplateInfoPanel();
        RefreshStageViewUi();
        if (CanvasView is not null) RefreshOverlays();
        if (_lastRun is not null) PopulateOledResults(_lastRun);
        UpdateSelectedFeaturePaneHeader();
    }

    double _lastZoomPct = 100;
    double _lastProbeX = -1, _lastProbeY = -1;
    int? _lastProbeGray;

    void RefreshTelemetryReadout()
    {
        if (PixelProbeText is null) return;
        var zoomPart = CanvasView?.ImageSource is not null ? $"{_lastZoomPct:0}%  |  " : "";
        var xyPart = _lastProbeX < 0 || _lastProbeY < 0
            ? "X —  Y —"
            : _lastProbeGray is int g ? $"X {_lastProbeX:0.0}  Y {_lastProbeY:0.0}  灰度 {g}" : $"X {_lastProbeX:0.0}  Y {_lastProbeY:0.0}";
        PixelProbeText.Text = zoomPart + xyPart;
    }

    void OnCanvasPointerProbed(double x, double y, int? gray)
    {
        _lastProbeX = x; _lastProbeY = y; _lastProbeGray = gray;
        RefreshTelemetryReadout();
    }

    void ZoomIn_Click(object sender, RoutedEventArgs e) => CanvasView.ZoomStep(1.25);
    void ZoomOut_Click(object sender, RoutedEventArgs e) => CanvasView.ZoomStep(0.8);
    void Zoom100_Click(object sender, RoutedEventArgs e) => CanvasView.SetZoomPercent(100);
    void PanMode_Changed(object sender, RoutedEventArgs e)
    {
        if (CanvasView is null) return;
        CanvasView.PanMode = PanModeToggle.IsChecked == true;
    }

    async Task<bool> PromptImageIfMissingAsync()
    {
        if (_imagePath.Length > 0) return true;
        Status("请先导入工件图像。");
        if (_diagnostic) return false;
        if (UiDialog.Show(this, "当前尚未导入工件图像，是否立即选择一张图像？", "请先导入图像", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
            await ChooseImage();
        return _imagePath.Length > 0;
    }

    void InitializeToolIcons()
    {
        var stroke = AppTheme.IsDark ? AppTheme.Solid("#DCE5F2") : InstrumentIcons.DarkStroke;
        var accent = AppTheme.Solid(AppTheme.Current.BrandHighlight);
        var dangerRed = Hex("#D63636");
        HomeIconSlot.Content = InstrumentIcons.Create("home", 19, accent, stroke);

        // Top Toolbar (instrument layout spec compact pure icons)
        SetToolbarContent(NewProgramButton, "new-doc");
        SetToolbarContent(OpenProgramButton, "folder");
        if (ProdFolderBtn is not null) SetToolbarContent(ProdFolderBtn, "folder");
        SetToolbarContent(SaveProgramButton, "save");
        SetToolbarContent(ImportImageButton, "image");
        SetToolbarContent(TopReportButton, "report-doc");
        SetToolbarContent(LoadDemoButton, "menu-sample");
        SetToolbarContent(ZoomOutButton, "zoom-out");
        SetToolbarContent(ZoomInButton, "zoom-in");
        SetToolbarContent(FitButton, "fit");
        SetToolbarContent(PanModeToggle, "pan-hand");
        ToolbarDeleteButton.Content = InstrumentIcons.Create("delete", 16, dangerRed, dangerRed);
        SetToolbarContent(UndoButton, "undo");
        SetToolbarContent(RedoButton, "redo");
        SetToolbarContent(MagnifierButton, "magnifier");

        // Bottom Viewport Icon Strip (1-to-1 instrument layout spec Pure Icons: Left Utilities + Right Hardware Controls)
        SetToolbarContent(LayerButton, "layers");
        SetToolbarContent(CadButton, "cad-dxf");
        SetToolbarContent(CalibrationButton, "tool-calib");
        SetToolbarContent(BottomPolarButton, "polar-plot");
        SetToolbarContent(ShowResultsTableToggle, "table-grid");
        SetToolbarContent(BottomDetailsButton, "details-list");
        SetToolbarContent(BottomHistoryButton, "menu-records");
        SetToolbarContent(SingleReportButton, "report-doc");
        SetToolbarContent(BottomExportCsvButton, "export-csv");

        SetToolbarContent(HwPlayButton, "hw-play");
        SetToolbarContent(HwStopButton, "hw-stop");
        SetToolbarContent(HwLensHighButton, "hw-lens-high");
        SetToolbarContent(HwLensWideButton, "hw-lens-wide");
        SetToolbarContent(HwStageXyButton, "hw-stage-xy");
        SetToolbarContent(HwStageZButton, "hw-stage-z");
        SetToolbarContent(HwStageThetaButton, "hw-stage-theta");
        SetToolbarContent(HwAfButton, "hw-af");
        SetToolbarContent(HwLightButton, "hw-light");
        SetToolbarContent(HwCaptureButton, "hw-capture");
        SetToolbarContent(HwConfigButton, "hw-device");

        void Tile(Button btn, string iconName, string zhLabel, string enLabel)
        {
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(InstrumentIcons.Create(iconName, 25, accent, stroke));
            var tb = new TextBlock
            {
                Text = UiStrings.L(zhLabel, enLabel),
                FontSize = UiStrings.IsDefaultLanguage ? 10.5 : 9.6,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 3, 0, 0)
            };
            WpfLocalizer.SetSkip(tb, true);
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            stack.Children.Add(tb);
            btn.Content = stack;
        }

        // Tab 0: 基本测量 (instrument layout spec)
        Tile(BtnLineLine, "tool-line-line", "线－线", "Line-Line");
        Tile(BtnLinePoint, "tool-line-point", "线－点", "Line-Pt");
        Tile(BtnPointPoint, "tool-point-point", "点－点", "Pt-Pt");
        Tile(BtnCircle, "tool-circle", "圆", "Circle");
        Tile(BtnCircleCircle, "tool-circle-circle", "圆－圆", "Cir-Cir");
        Tile(BtnCircleLine, "tool-circle-line", "圆－线", "Cir-Line");
        Tile(BtnCirclePoint, "tool-circle-point", "圆－点", "Cir-Pt");
        Tile(BtnArc, "tool-arc", "圆弧", "Arc");
        Tile(BtnAngle, "tool-angle", "角度", "Angle");
        Tile(BtnCoordX, "tool-coord", "基准 X", "Coord X");
        Tile(BtnCoordY, "tool-coord", "基准 Y", "Coord Y");
        Tile(BtnFormula, "tool-formula", "运算", "Calc");

        // Tab 1: 辅助工具 (instrument layout spec)
        Tile(BtnMidpoint, "tool-midpoint", "中点", "Midpt");
        Tile(BtnIntersection, "tool-intersection", "交点", "Intersect");
        Tile(BtnCombineLine, "tool-combine-line", "线的结合", "Comb Line");
        Tile(BtnCombineCircle, "tool-combine-circle", "圆的结合", "Comb Cir");
        Tile(BtnCenterLine, "tool-centerline", "中心线", "Center Ln");
        Tile(BtnPerp, "tool-perp", "垂线", "Perp Ln");
        Tile(BtnParallel, "tool-parallel", "平行线", "Para Ln");
        Tile(BtnTangentLine, "tool-tangent-line", "切线", "Tangent");
        Tile(BtnCircleCenter, "tool-center", "圆心点", "Center Pt");
        Tile(BtnTangentCircle, "tool-tangent-circle", "相切圆", "Tan Cir");
        Tile(BtnMidCircle, "tool-circle", "中间圆", "Mid Cir");
        Tile(BtnPointAngleLine, "tool-line", "点通过线", "Pt-Ang Ln");
        Tile(BtnApproxLine, "tool-combine-line", "近似直线", "Approx Ln");
        Tile(BtnApproxCircle, "tool-combine-circle", "近似圆", "Approx Cir");
        Tile(BtnDatum, "tool-datum", "建立基准", "Datum");
        Tile(BtnDistance, "tool-distance", "要素距离", "Distance");

        // Tab 2: 应用工具 (instrument layout spec)
        Tile(BtnPitch, "tool-pitch", "直线节距", "Lin Pitch");
        Tile(BtnCircularPitch, "tool-circular-pitch", "圆周节距", "Cir Pitch");
        Tile(BtnWidth, "tool-width", "边缘宽度", "Width");
        Tile(BtnThickness, "tool-circle-circle", "内外径差", "Thickness");
        Tile(BtnCornerR, "tool-corner-r", "角 R", "Corner R");
        Tile(BtnChamfer, "tool-chamfer", "C 面", "Chamfer");
        Tile(BtnSlot, "tool-slot", "槽孔", "Slot");
        Tile(BtnAreaPerim, "tool-area", "面积/周长", "Area/Perim");
        Tile(BtnCircleCross, "tool-center", "圆径十字", "Cir Cross");
        Tile(BtnThread, "tool-pitch", "螺丝/螺纹", "Thread");
        Tile(BtnTemplate, "tool-template", "定位模板", "Template");
        Tile(BtnMultiWorkpiece, "tool-multi", "多工件设定", "Multi-Part");

        // Tab 3: 几何公差 (instrument layout spec)
        Tile(BtnStraightness, "tool-straightness", "真直度", "Straight");
        Tile(BtnCircularity, "tool-circularity", "真圆度", "Circular");
        Tile(BtnProfile, "tool-profile", "轮廓度", "Profile");
        Tile(BtnPerpendicularity, "tool-perpendicularity", "直角度", "Perp.");
        Tile(BtnParallelism, "tool-parallelism", "平行度", "Parallel");
        Tile(BtnPosition, "tool-position", "点的位置度", "Position");
        Tile(BtnConcentricity, "tool-concentricity", "同心度", "Concentric");
        Tile(BtnSymmetry, "tool-symmetry", "对称度", "Symmetry");

        // Tab 4: 要素工具 (instrument layout spec)
        Tile(BtnEdgePoint, "tool-point", "边缘点", "Edge Pt");
        Tile(BtnExtremePoint, "tool-extreme", "最大/最小点", "Max/Min Pt");
        Tile(BtnLine, "tool-line", "直线", "Line");
        Tile(BtnCenterLine2, "tool-centerline", "中心线", "Center Ln");
        Tile(BtnPeakLine, "tool-straightness", "峰值线", "Peak Ln");
        Tile(BtnGaugeLine, "tool-parallel", "测量仪线", "Gauge Ln");
        Tile(BtnCircleDirect, "tool-circle", "圆", "Circle");
        Tile(BtnArc2, "tool-arc", "圆弧", "Arc");
        Tile(BtnPeakCircle, "tool-circularity", "峰值圆", "Peak Cir");
    }

    sealed record ItemRow(string Id, string Name, string Description);
    sealed record ResultRow(string Id, string Name, string ValueText, string Unit, string LowerText, string UpperText, string Status, string Message, string DatumXText, string DatumYText);
    sealed record OledResultRow(
        string Id, int Index, string Name, string ValueText, string Unit, string Status,
        string BadgeText, Brush TextBrush, Brush BadgeBg, Brush BadgeBorder, Brush BadgeFg,
        bool HasLimits, double RawValue, double Nominal, double LowerLimit, double UpperLimit,
        double? WarningLowerLimit, double? WarningUpperLimit, bool IsWarning, double SortErrorScore, string Message,
        Visibility ToleranceBarVisibility);

    MeasurementItem? Selected => ItemList?.SelectedItem is ItemRow row ? _program.Items.FirstOrDefault(i => i.Id == row.Id) : null;
    void Status(string text)
    {
        StatusText.Text = text;
        if (!UiStrings.IsDefaultLanguage) WpfLocalizer.Apply(StatusText);
    }


    // ===== Toolbar Display Controls =====
    void OnCanvasZoomChanged(double percent)
    {
        _lastZoomPct = percent;
        RefreshTelemetryReadout();
        if (ZoomCombo is null || _syncingZoom) return;
        _syncingZoom = true;
        var rounded = Math.Max(1, (int)Math.Round(percent));
        var match = ZoomCombo.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(i => i.Tag is string t && t != "fit" && t != "custom"
                && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var preset)
                && Math.Abs(preset - rounded) < 1.5);
        if (match is not null)
        {
            ZoomCombo.SelectedItem = match;
        }
        else if (ZoomCustomItem is not null)
        {
            ZoomCustomItem.Content = $"{rounded}%";
            ZoomCombo.SelectedItem = ZoomCustomItem;
        }
        _syncingZoom = false;
    }

    void ZoomCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ApplyZoomComboSelection();
    }

    void ZoomCombo_DropDownClosed(object sender, EventArgs e)
    {
        ApplyZoomComboSelection();
    }

    void ApplyZoomComboSelection()
    {
        if (_syncingZoom || CanvasView is null || ZoomCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag || tag == "custom") return;
        _syncingZoom = true;
        if (tag == "fit")
        {
            CanvasView.FitToView();
            _syncingZoom = false;
            if (_lastZoomPct > 0) OnCanvasZoomChanged(_lastZoomPct);
            return;
        }
        if (double.TryParse(tag, CultureInfo.InvariantCulture, out var pct)) CanvasView.SetZoomPercent(pct);
        _syncingZoom = false;
    }

    bool _syncingEdgeDisplay;

    void EdgeModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingEdgeDisplay || CanvasView is null || EdgeModeCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        if (tag == "all-calipers")
        {
            CanvasView.EdgeDisplayMode = "all";
            CanvasView.ShowCaliperBoxes = true;
            if (MenuShowCalipers is not null) MenuShowCalipers.IsChecked = true;
        }
        else if (tag == "all")
        {
            CanvasView.EdgeDisplayMode = "all";
            CanvasView.ShowCaliperBoxes = false;
            if (MenuShowCalipers is not null) MenuShowCalipers.IsChecked = false;
        }
        else
        {
            CanvasView.EdgeDisplayMode = tag;
        }
    }

    void SelectEdgeModeTag(string tag)
    {
        if (EdgeModeCombo is null) return;
        foreach (var obj in EdgeModeCombo.Items)
        {
            if (obj is ComboBoxItem cbi && string.Equals(cbi.Tag as string, tag, StringComparison.Ordinal))
            {
                EdgeModeCombo.SelectedItem = cbi;
                break;
            }
        }
    }

    void LabelModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LabelModeCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        _labelDisplayMode = tag;
        if (CanvasView is not null) RefreshOverlays();
    }

    void Magnifier_Changed(object sender, RoutedEventArgs e)
    {
        if (CanvasView is null) return;
        var on = MagnifierButton.IsChecked == true;
        CanvasView.MagnifierEnabled = on;
        if (MenuShowMagnifier is not null) MenuShowMagnifier.IsChecked = on;
    }

    void SortByError_Changed(object sender, RoutedEventArgs e)
    {
        if (_lastRun is not null) PopulateOledResults(_lastRun);
    }

    bool _commCycleFinishedInGuard;

    async Task Guard(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        _commCycleFinishedInGuard = false;
        UpdateControls();
        CanvasView.IsEnabled = false;
        Mouse.OverrideCursor = Cursors.Wait;
        PublishCommSnapshot(0, markDone: false);
        try { await action(); }
        catch (Exception ex) { Status("操作未完成：" + ex.Message); if (!_diagnostic) UiDialog.Show(this, ex.Message, UiStrings.T("dialog.op_incomplete"), MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally
        {
            _busy = false;
            UpdateControls();
            CanvasView.IsEnabled = true;
            Mouse.OverrideCursor = null;
            PublishCommSnapshot(0, markDone: _commCycleFinishedInGuard);
            _commCycleFinishedInGuard = false;
        }
    }

    internal async Task RunHeadlessGuardedAsync(Func<Task> action)
    {
        if (_busy) throw new InvalidOperationException("Instrument is busy.");
        _busy = true;
        _commCycleFinishedInGuard = false;
        UpdateControls();
        CanvasView.IsEnabled = false;
        PublishCommSnapshot(0, markDone: false);
        var failed = false;
        try { await action(); }
        catch (Exception ex)
        {
            failed = true;
            Status("自动化操作未完成：" + ex.Message);
            throw;
        }
        finally
        {
            _busy = false;
            UpdateControls();
            CanvasView.IsEnabled = true;
            PublishCommSnapshot(failed ? 9 : 0, markDone: _commCycleFinishedInGuard);
            _commCycleFinishedInGuard = false;
        }
    }

    void Changed(string message)
    {
        _dirty = !_singleMode; _lastRun = null;
        ResultsGrid.ItemsSource = null; OledResultList.ItemsSource = null;
        VerdictText.Text = "待复测"; VerdictText.Foreground = Hex("#38BDF8");
        RunInfoText.Text = "设置已更改，请试测";
        Status(message); RefreshProgram(); UpdateProductionStandby();
    }

    void RefreshProgram(string? selectId = null)
    {
        var selected = selectId ?? (ItemList.SelectedItem as ItemRow)?.Id;
        ProgramNameBox.Text = _program.Name;
        ItemList.ItemsSource = _program.Items.Select(i =>
        {
            var layerHidden = IsLayerHidden(i);
            var tag = (!i.ShowInResults ? " " + UiStrings.L("[隐藏]", "[Hidden]") : "") + (layerHidden ? " " + UiStrings.L("[层隐]", "[Layer Off]") : "");
            var dispName = UiStrings.IsDefaultLanguage ? i.Name : FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(i.Name);
            var kindText = UiStrings.IsDefaultLanguage ? MeasurementCatalog.KindLabel(i.Kind) : FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(MeasurementCatalog.KindLabel(i.Kind));
            return new ItemRow(i.Id, dispName + tag, kindText + (string.IsNullOrWhiteSpace(i.Layer) || i.Layer == "默认图层" ? "" : $" · {i.Layer}"));
        }).ToList();
        if (selected != null) ItemList.SelectedItem = ItemList.Items.Cast<ItemRow>().FirstOrDefault(i => i.Id == selected);
        var isDxfTpl = string.Equals(_program.Template.SourceKind, "dxf", StringComparison.OrdinalIgnoreCase);
        TemplateState.Text = !_program.Template.Enabled ? "定位 · 未建立"
            : _program.Template.MultiWorkpiece
                ? (isDxfTpl ? $"定位 · 多工件DXF(≤{_program.Template.MaxWorkpieces})" : $"定位 · 多工件(≤{_program.Template.MaxWorkpieces})")
                : (isDxfTpl ? "定位 · DXF模板" : "定位 · 已注册");
        DatumState.Text = _program.Datum.Enabled ? "基准 · 工件坐标" : "基准 · 图像坐标";
        if (_integrationPlan != null) { TemplateState.Text = "定位 · 各程序独立"; DatumState.Text = "基准 · 各程序独立"; }
        if (_recognitionPlan != null) { TemplateState.Text = $"多模板识别 · {_recognitionPlan.Entries.Count(e => e.Enabled)} 型号"; DatumState.Text = "基准 · 随匹配型号"; }
        UnitState.Text = _integrationPlan != null || _recognitionPlan != null
            ? "单位 · 按匹配程序"
            : _program.Calibration.Method == "none"
                ? "单位 · px"
                : _program.Calibration.CalibrationSource switch
                {
                    MachineCalibrationStore.WideFieldSourceTag => $"单位 · {_program.Calibration.Unit} (本机广视野)",
                    MachineCalibrationStore.HighPrecisionSourceTag => $"单位 · {_program.Calibration.Unit} (本机高精度)",
                    _ => "单位 · " + _program.Calibration.Unit
                };
        ProgramPathText.Text = _singleMode ? "单品测量 · 当次项目" : (_dirty ? "● " : "") + (_program.FilePath.Length > 0 ? _program.FilePath : "程序尚未保存");
        Title = "闪测工作台 — " + _program.Name + (_dirty ? " *" : "");
        RefreshCadOverlay();
        RefreshTemplateModelContours();
        RefreshTemplateInfoPanel();
        RefreshOverlays(); UpdateControls();
        if (!UiStrings.IsDefaultLanguage) WpfLocalizer.Apply(this);
    }

    string? _cachedTplContourKey;
    int _tplContourVersion;

    void RefreshTemplateModelContours()
    {
        if (CanvasView is null) return;
        var t = _program.Template;
        if (!t.Enabled || string.IsNullOrWhiteSpace(t.ModelPath) || !File.Exists(t.ModelPath))
        {
            _cachedTplContourKey = null;
            CanvasView.TemplateModelContours = null;
            return;
        }
        var key = $"{Path.GetFullPath(t.ModelPath)}|{t.Revision}|{t.ReferenceX:0.###}|{t.ReferenceY:0.###}|{t.ReferenceAngle:0.#####}";
        if (string.Equals(_cachedTplContourKey, key, StringComparison.OrdinalIgnoreCase))
            return;
        _cachedTplContourKey = key;
        var snapshot = ProgramStorage.Snapshot(_program).Template;
        var ver = System.Threading.Interlocked.Increment(ref _tplContourVersion);
        _ = LoadTemplateModelContoursAsync(snapshot, key, ver);
    }

    async Task LoadTemplateModelContoursAsync(TemplateSettings template, string key, int version)
    {
        try
        {
            var contours = await _engine.GetTrainedTemplateContoursAsync(template);
            if (version != _tplContourVersion || !string.Equals(_cachedTplContourKey, key, StringComparison.OrdinalIgnoreCase))
                return;
            CanvasView.TemplateModelContours = contours;
            RefreshTemplateInfoPanel();
        }
        catch
        {
            if (version == _tplContourVersion)
            {
                CanvasView.TemplateModelContours = null;
                RefreshTemplateInfoPanel();
            }
        }
    }

    async Task RefreshSmartEdgesAsync(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath)) return;
        var version = System.Threading.Interlocked.Increment(ref _smartEdgeVersion);
        try
        {
            var map = await _engine.ExtractSmartEdgesAsync(imagePath);
            if (version != _smartEdgeVersion || _production) return;
            if (!string.IsNullOrWhiteSpace(_imagePath) &&
                Path.GetFullPath(_imagePath).Equals(Path.GetFullPath(imagePath), StringComparison.OrdinalIgnoreCase))
            {
                CanvasView.SmartEdges = map;
            }
        }
        catch { }
    }

    bool IsLayerHidden(MeasurementItem? item)
    {
        if (item is null || _program.HiddenLayers is null || _program.HiddenLayers.Count == 0) return false;
        var layer = string.IsNullOrWhiteSpace(item.Layer) ? "默认图层" : item.Layer;
        return _program.HiddenLayers.Contains(layer, StringComparer.Ordinal);
    }

    void RefreshCadOverlay()
    {
        if (CanvasView is null) return;
        var cad = _program.CadOverlay;
        if (MenuShowCad is not null)
        {
            MenuShowCad.IsEnabled = cad is { Enabled: true };
            MenuShowCad.IsChecked = cad is { Enabled: true, Visible: true };
        }
        if (cad is not null && cad.Enabled && cad.Visible && !string.IsNullOrWhiteSpace(cad.DxfPath) && File.Exists(cad.DxfPath))
        {
            try
            {
                var full = Path.GetFullPath(cad.DxfPath);
                var ticks = File.GetLastWriteTimeUtc(full).Ticks;
                if (_cachedCadDoc is null || _cachedCadDocTicks != ticks || !string.Equals(_cachedCadDocPath, full, StringComparison.OrdinalIgnoreCase))
                {
                    if (DxfImporter.ContainsAdvancedDxfEntities(full))
                    {
                        var key = full + "|" + ticks;
                        if (!string.Equals(_loadingCadDocKey, key, StringComparison.OrdinalIgnoreCase))
                        {
                            _loadingCadDocKey = key;
                            _ = LoadAdvancedCadOverlayAsync(full, ticks, key);
                        }
                        CanvasView.CadShapes = [];
                        return;
                    }
                    _cachedCadDoc = DxfImporter.Parse(full);
                    _cachedCadDocPath = full;
                    _cachedCadDocTicks = ticks;
                }
                var doc = _cachedCadDoc;

                // Always keep standalone DXF viewer updated (independent of whether a photo is loaded or matched!)
                RefreshStandaloneDxfView();

                // Photo canvas rule: NEVER display unaligned or stale DXF ghosts on top of a workpiece photo.
                // On the photo viewport, DXF only displays (a) at the matched pose after localization succeeds, or
                // (b) on the Setup reference photo after explicit alignment (cad.IsAligned == true).
                if (_lastRun is { Located: false } && _program.Template.Enabled)
                {
                    CanvasView.CadShapes = [];
                    return;
                }

                CanvasView.ShowCad = true;

                // Pose-following CAD wireframe overlay whenever template localization succeeded on a live / rotated workpiece
                if (_lastRun is { Located: true } run && _program.Template.Enabled)
                {
                    var refX = _program.Template.ReferenceX;
                    var refY = _program.Template.ReferenceY;
                    if (run.Workpieces.Count > 1)
                    {
                        if (_selectedViewIndex > 0 && _selectedViewIndex <= run.Workpieces.Count)
                        {
                            var wp = run.Workpieces[_selectedViewIndex - 1];
                            var posed = DxfImporter.TransformOverlayByPose(cad, refX, refY, wp.LocationX, wp.LocationY, wp.AngleDegrees);
                            CanvasView.CadShapes = CadImportWindow.ToCanvasShapes(doc, posed);
                            return;
                        }
                        var multiShapes = new List<CanvasCadShape>();
                        foreach (var wp in run.Workpieces)
                        {
                            var posed = DxfImporter.TransformOverlayByPose(cad, refX, refY, wp.LocationX, wp.LocationY, wp.AngleDegrees);
                            multiShapes.AddRange(CadImportWindow.ToCanvasShapes(doc, posed));
                        }
                        CanvasView.CadShapes = multiShapes;
                        return;
                    }
                    var singlePosed = DxfImporter.TransformOverlayByPose(cad, refX, refY, run.LocationX, run.LocationY, run.AngleDegrees);
                    CanvasView.CadShapes = CadImportWindow.ToCanvasShapes(doc, singlePosed);
                    return;
                }

                var onAlignedSetupRef = !_production && _imagePath.Length > 0 && IsOnSetupReferenceImage() && cad.IsAligned;
                CanvasView.CadShapes = onAlignedSetupRef ? CadImportWindow.ToCanvasShapes(doc, cad) : [];
                return;
            }
            catch { }
        }
        CanvasView.CadShapes = [];
        RefreshStandaloneDxfView();
    }

    async Task LoadAdvancedCadOverlayAsync(string fullPath, long ticks, string key)
    {
        try
        {
            var doc = await _engine.LoadDxfDocumentAsync(fullPath);
            if (!string.Equals(_loadingCadDocKey, key, StringComparison.OrdinalIgnoreCase)) return;
            _cachedCadDoc = doc;
            _cachedCadDocPath = fullPath;
            _cachedCadDocTicks = ticks;
            RefreshCadOverlay();
            RefreshTemplateInfoPanel();
        }
        catch { }
        finally
        {
            if (string.Equals(_loadingCadDocKey, key, StringComparison.OrdinalIgnoreCase))
                _loadingCadDocKey = "";
        }
    }


    async void Window_KeyDown(object sender, KeyEventArgs e)
    {
        var inText = Keyboard.FocusedElement is TextBox;
        if (e.Key == Key.Space && !inText && CanvasView.IsMouseOver) { e.Handled = true; return; }
        if (e.Key == Key.F5) { e.Handled = true; await Guard(RunCycle); }
        else if (e.Key == Key.Escape)
        {
            if (CanvasView.IsInteracting)
            {
                CanvasView.CancelInteraction();
                Status("已取消当前画布拖拽 / 绘制操作。");
                e.Handled = true;
                return;
            }
            if (ImDetailLightPane?.Visibility == Visibility.Visible || ImQuickLightPopup?.Visibility == Visibility.Visible ||
                ImZPanel?.Visibility == Visibility.Visible || ImXyPanel?.Visibility == Visibility.Visible || ImThetaPanel?.Visibility == Visibility.Visible)
            {
                CloseAllHardwareOverlays();
                e.Handled = true;
                return;
            }
            if (_activeToolButton is not null || _guidedFlow is not null || _pendingDrawKind is not null || _redrawId is not null || _maskTargetId is not null || PanModeToggle?.IsChecked == true)
            {
                ClearActiveTool("已取消绘制与平移模式。");
                if (PanModeToggle is not null) PanModeToggle.IsChecked = false;
                CanvasView.PanMode = false;
                e.Handled = true;
                return;
            }
            if (SelectedFeaturePane?.Visibility == Visibility.Visible || SelectedTemplatePane?.Visibility == Visibility.Visible)
            {
                CloseSelectedPane_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }
        }
        else if (!inText && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z && !_production) { e.Handled = true; Undo_Click(this, new RoutedEventArgs()); }
        else if (!inText && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y && !_production) { e.Handled = true; Redo_Click(this, new RoutedEventArgs()); }
        else if (!inText && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C && !_production) { e.Handled = true; CopySelectedItem(); }
        else if (!inText && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.V && !_production) { e.Handled = true; PasteCopiedItem(); }
        else if (!inText && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.D && !_production) { e.Handled = true; DuplicateSelectedItem(); }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S && !_production && !_singleMode) { e.Handled = true; Save_Click(MenuOverwriteSave ?? (object)this, new RoutedEventArgs()); }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O && !_singleMode) { e.Handled = true; await ChooseProgram(); }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.N && !_production) { e.Handled = true; New_Click(this, new RoutedEventArgs()); }
        else if (!inText && e.Key == Key.Delete && !_production && Selected != null) { e.Handled = true; Delete_Click(this, new RoutedEventArgs()); }
        else if (!inText && e.Key == Key.Home) { e.Handled = true; Fit_Click(this, new RoutedEventArgs()); }
        else if (!inText && Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.M) { e.Handled = true; MagnifierButton.IsChecked = !(MagnifierButton.IsChecked == true); }
        else if (!inText && Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.G && MenuShowGrid is not null) { e.Handled = true; MenuShowGrid.IsChecked = !MenuShowGrid.IsChecked; ToggleGrid_Click(this, new RoutedEventArgs()); }
    }

    void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_busy) { e.Cancel = true; Status("正在测量或保存，请等待当前操作结束。"); return; }
        if (!_production && !_singleMode && ProgramNameBox is not null && !string.IsNullOrWhiteSpace(ProgramNameBox.Text) && _program.Name != ProgramNameBox.Text.Trim())
        {
            _program.Name = ProgramNameBox.Text.Trim();
            _dirty = true;
        }
        if (!_diagnostic && !CanDiscard()) { e.Cancel = true; return; }
        StopHotFolderWatch();
        DisposeIndustrialComm();
        DisposeHardware();
        if (_nativeEngine.IsValueCreated) _nativeEngine.Value.Dispose();
    }
}
