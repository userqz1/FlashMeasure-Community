using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using FlashMeasure.Core;

namespace FlashMeasure.App;

public enum TemplateDialogAction
{
    ApplyParameters,
    RedrawOnCanvas,
    ImportFromDxf,
    ClearTemplate
}

internal enum TemplateCanvasTool
{
    Roi,
    Mask,
    Pan
}

/// <summary>
/// industrial optical metrology aligned positioning pattern registration &amp; search-parameter dialog:
/// - Left (~62%): Reference workpiece optical stage dedicated exclusively to framing the template ROI, optional ignore masks,
///   and live green feature-contour preview (with direct Load Reference Image / Import DXF CTAs whenever empty).
/// - Right (404px): Clean 2-column industrial property grid for Template Features (re-trains) + Pattern Search Settings (live).
/// - Pattern verification on repositioned/rotated/multi-part images is performed directly on the main workbench (instrument 10-48).
/// </summary>
public sealed class TemplateSettingsWindow : Window
{
    private readonly TemplateSettings _source;
    private readonly MeasurementEngine? _engine;
    private string? _refImagePath;
    private BitmapSource? _refBitmap;
    private readonly CadOverlaySettings? _cadOverlay;
    private readonly MeasurementRoi _initialRoi;
    private MeasurementRoi _workingRoi;
    private readonly List<MaskRect> _initialMasks;
    private readonly List<MaskRect> _workingMasks;

    private bool _syncing;
    private bool _pendingCreationRefresh;
    private readonly DispatcherTimer _autoRefreshTimer;
    private readonly SemaphoreSlim _previewGate = new(1, 1);

    private TemplateCanvasTool _activeTool = TemplateCanvasTool.Roi;

    // Header badge
    private readonly Border _headerBadge = new() { CornerRadius = new CornerRadius(3), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _headerBadgeText = new() { FontSize = 10.8, FontWeight = FontWeights.SemiBold };

    // Left viewport flat toolbar
    private readonly Button _toolRoiBtn;
    private readonly Button _toolMaskBtn;
    private readonly Button _toolPanBtn;
    private readonly TextBlock _zoomLabel = new() { FontSize = 10.8, Foreground = Hex("#475569"), FontFamily = new FontFamily("Consolas"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0), MinWidth = 34 };
    private readonly CheckBox _showContoursBox;
    private readonly Button _loadRefBtn;
    private readonly Button _autoSelectBtn;
    private readonly Button _clearTemplateBtn;

    // Left contextual mask bar
    private readonly Border _subBar = new() { Background = Hex("#F8FAFC"), BorderBrush = Hex("#CBD5E1"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(8, 3, 8, 3), Visibility = Visibility.Collapsed };
    private readonly StackPanel _maskSubGroup = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _maskCountText = new() { FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#B91C1C"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };

    // Left optical stage, empty CTA overlay, and bottom telemetry strip
    private readonly TemplateVisualCanvas _visualCanvas;
    private readonly Border _emptyOverlay;
    private readonly TextBlock _contourSummaryText = new() { FontSize = 10.8, FontWeight = FontWeights.SemiBold, Foreground = Hex("#0F5132"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _roiDimText = new() { FontSize = 10.5, Foreground = Hex("#475569"), FontFamily = new FontFamily("Consolas"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };

    // ---- Section 1: 模板特征（建模板，修改后重训） ----
    private readonly ComboBox _metricBox = MakeCombo();
    private readonly ComboBox _contrastModeBox = MakeCombo();
    private readonly Button _autoEstimateBtn;
    private readonly TextBox _contrastLowBox = MakeCompactNumBox(42);
    private readonly TextBox _contrastHighBox = MakeCompactNumBox(42);
    private readonly TextBox _minContrastBox = MakeCompactNumBox(42);
    private readonly UIElement _contrastThreshRowHost;
    private readonly CheckBox _autoPyramidBox;
    private readonly NumericSpinner _pyramidSpin;
    private readonly CheckBox _scaleEnableBox;
    private readonly NumericSpinner _scaleMinSpin;
    private readonly NumericSpinner _scaleMaxSpin;

    // ---- Section 2: 图样搜索设定（运行匹配，即时生效） ----
    private readonly Slider _minScoreSlider = new() { Minimum = 0.05, Maximum = 0.99, SmallChange = 0.01, LargeChange = 0.05, VerticalAlignment = VerticalAlignment.Center };
    private readonly NumericSpinner _minScoreSpin;
    private readonly NumericSpinner _matchCountSpin;
    private readonly CheckBox _allMatchesBox;
    private readonly NumericSpinner _angleStartSpin;
    private readonly NumericSpinner _angleEndSpin;
    private readonly Slider _maxOverlapSlider = new() { Minimum = 0.0, Maximum = 1.0, SmallChange = 0.05, LargeChange = 0.1, VerticalAlignment = VerticalAlignment.Center };
    private readonly NumericSpinner _maxOverlapSpin;
    private readonly Slider _greedinessSlider = new() { Minimum = 0.0, Maximum = 1.0, SmallChange = 0.05, LargeChange = 0.1, VerticalAlignment = VerticalAlignment.Center };
    private readonly NumericSpinner _greedinessSpin;
    private readonly ComboBox _subPixelBox = MakeCombo();
    private readonly NumericSpinner _maxDeformSpin;
    private readonly CheckBox _noTimeoutBox;
    private readonly NumericSpinner _timeoutSpin;
    private readonly CheckBox _skipOobBox;

    // Footer apply button
    private readonly Button _okBtn;

    // Public / Verification properties
    public TemplateSettings ResultTemplate { get; private set; }
    public string? SelectedReferenceImagePath { get; private set; }
    public string ContrastMode { get; private set; } = "auto";
    public int ContrastLow { get; private set; }
    public int ContrastHigh { get; private set; } = 24;
    public int MinContrast { get; private set; } = 6;
    public string Metric { get; private set; } = "use_polarity";
    public int NumLevels { get; private set; }
    public double AngleStartDegrees { get; private set; } = -180.0;
    public double AngleExtentDegrees { get; private set; } = 360.0;
    public double Greediness { get; private set; } = 0.75;
    public string SubPixel { get; private set; } = "least_squares";
    public bool EnableScaleSearch { get; private set; }
    public double ScaleMin { get; private set; } = 0.95;
    public double ScaleMax { get; private set; } = 1.05;
    public bool MultiWorkpiece { get; private set; }
    public int MaxWorkpieces { get; private set; } = 10;
    public double MinScore { get; private set; } = 0.45;
    public double MaxOverlap { get; private set; } = 0.35;
    public bool SkipOutOfBoundsWorkpieces { get; private set; } = true;
    public bool RetrainRequested { get; private set; }
    public bool RoiChanged { get; private set; }
    public MeasurementRoi TemplateRoi { get; private set; }
    public TemplateDialogAction RequestedAction { get; private set; } = TemplateDialogAction.ApplyParameters;
    public List<MaskRect> IgnoreMasks { get; private set; } = [];
    public ShapeModelPreviewResult? LastPreviewResult { get; private set; }

    private sealed record Choice(string Value, string Label);

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }
    private static string L(string zh, string en) => UiStrings.L(zh, en);
    private static ComboBox MakeCombo() => new() { DisplayMemberPath = "Label", SelectedValuePath = "Value", Height = 24, FontSize = 11.2, Padding = new Thickness(5, 1, 4, 1) };
    private static TextBox MakeCompactNumBox(double width) => new()
    {
        Height = 24,
        Width = width,
        FontSize = 11.2,
        FontFamily = new FontFamily("Consolas"),
        VerticalContentAlignment = VerticalAlignment.Center,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        BorderBrush = Hex("#B8C4D0"),
        Padding = new Thickness(2, 0, 2, 0)
    };

    public TemplateSettingsWindow(
        TemplateSettings current,
        MeasurementEngine? engine = null,
        string? refImagePath = null,
        BitmapSource? referenceImage = null,
        CadOverlaySettings? cadOverlay = null)
    {
        _source = current;
        _engine = engine;
        _refImagePath = refImagePath;
        _cadOverlay = cadOverlay;
        _refBitmap = ResolveFullBitmap(referenceImage, refImagePath);

        _initialRoi = CloneRoi(current.Roi);
        _workingRoi = CloneRoi(current.Roi);
        TemplateRoi = CloneRoi(_workingRoi);
        ResultTemplate = CloneTemplate(current);

        _initialMasks = (current.IgnoreMasks ?? []).Select(CloneMask).ToList();
        _workingMasks = _initialMasks.Select(CloneMask).ToList();
        IgnoreMasks = _workingMasks.Select(CloneMask).ToList();

        _autoRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _autoRefreshTimer.Tick += async (_, _) =>
        {
            _autoRefreshTimer.Stop();
            var needCreate = _pendingCreationRefresh;
            _pendingCreationRefresh = false;
            if (needCreate) await RefreshContourPreviewAsync();
        };

        var isDxf = IsDxfTemplate();
        var work = SystemParameters.WorkArea;
        Title = L("定位模板设置", "Positioning Template Settings");
        Width = Math.Min(1100, Math.Max(820, Math.Floor(work.Width * 0.92)));
        Height = Math.Min(680, Math.Max(540, Math.Floor(work.Height * 0.88)));
        MinWidth = Math.Min(820, Math.Floor(work.Width * 0.84));
        MinHeight = Math.Min(520, Math.Floor(work.Height * 0.78));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.CanResize;
        Background = Hex("#ECEFF3");

        var root = new DockPanel { LastChildFill = true };

        // =========================================================================
        // 1. HEADER BAR (consistent instrument top bar, sleek 38px)
        // =========================================================================
        var header = new Border { Background = Hex("#1F7A3E"), Padding = new Thickness(12, 7, 12, 7) };
        DockPanel.SetDock(header, Dock.Top);
        var hdrDock = new DockPanel { LastChildFill = true };
        var hdrLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        hdrLeft.Children.Add(new TextBlock { Text = L("定位模板设置", "Positioning Template"), Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        _headerBadge.Child = _headerBadgeText;
        hdrLeft.Children.Add(_headerBadge);
        DockPanel.SetDock(hdrLeft, Dock.Left);
        hdrDock.Children.Add(hdrLeft);

        var hdrRight = new TextBlock
        {
            Text = L("参考图注册图样与搜索设定 · 注册后在主工作台验证", "Register pattern on reference image · Verify on main stage"),
            Foreground = Hex("#D6F3E0"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(12, 0, 0, 0)
        };
        hdrDock.Children.Add(hdrRight);
        header.Child = hdrDock;
        root.Children.Add(header);

        // =========================================================================
        // 2. FOOTER BAR
        // =========================================================================
        var footer = new Border
        {
            Background = Hex("#E5E9EF"),
            BorderBrush = Hex("#C5CED8"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 7, 12, 7)
        };
        DockPanel.SetDock(footer, Dock.Bottom);
        var fDock = new DockPanel();

        var resetBtn = new Button
        {
            Content = L("恢复默认参数", "Reset Defaults"),
            Padding = new Thickness(11, 5, 11, 5),
            FontSize = 11.2,
            Cursor = Cursors.Hand
        };
        resetBtn.Click += async (_, _) => await ResetToDefaultsAsync();
        DockPanel.SetDock(resetBtn, Dock.Left);
        fDock.Children.Add(resetBtn);

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancelBtn = new Button { Content = L("取消", "Cancel"), Width = 80, Height = 29, Margin = new Thickness(0, 0, 8, 0), IsCancel = true, Cursor = Cursors.Hand };
        _okBtn = new Button
        {
            Content = current.Enabled ? L("确定并应用", "Apply") : L("注册并应用", "Register & Apply"),
            Width = 112,
            Height = 29,
            IsDefault = true,
            FontWeight = FontWeights.SemiBold,
            Background = Hex("#1976D2"),
            Foreground = Brushes.White,
            BorderBrush = Hex("#1565C0"),
            Cursor = Cursors.Hand
        };
        _okBtn.Click += async (_, _) => await ConfirmAndRegisterAsync();
        rightBtns.Children.Add(cancelBtn);
        rightBtns.Children.Add(_okBtn);
        fDock.Children.Add(rightBtns);
        footer.Child = fDock;
        root.Children.Add(footer);

        // =========================================================================
        // 3. MAIN WORKSPACE: LEFT REFERENCE STAGE | RIGHT PROPERTY INSPECTOR (404px)
        // =========================================================================
        var mainGrid = new Grid { Margin = new Thickness(8) };
        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 340 });
        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(404) });

        // -------- LEFT: REFERENCE OPTICAL VIEWPORT (instrument layout spec) --------
        var leftCard = new Border { Background = Brushes.White, BorderBrush = Hex("#B8C4D0"), BorderThickness = new Thickness(1) };
        var leftDock = new DockPanel { LastChildFill = true };

        var toolBar = new Border
        {
            Background = Hex("#F3F5F8"),
            BorderBrush = Hex("#D0D8E2"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(6, 4, 6, 4)
        };
        DockPanel.SetDock(toolBar, Dock.Top);
        var tbDock = new DockPanel { LastChildFill = false };

        var tbLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _toolRoiBtn = MakeToolToggleButton(L("▢ 模板框", "▢ ROI"), L("在参考图上拖动或调整图样注册区域", "Draw/resize pattern registration ROI"));
        _toolRoiBtn.Click += (_, _) => SetCanvasTool(TemplateCanvasTool.Roi);

        _toolMaskBtn = MakeToolToggleButton(L("⊘ 屏蔽区", "⊘ Mask"), L("框选反光/喷码区域排除不参与匹配，右键移除", "Draw ignore mask; right-click to remove"));
        _toolMaskBtn.Click += (_, _) => SetCanvasTool(TemplateCanvasTool.Mask);

        _toolPanBtn = MakeToolToggleButton(L("✋ 平移", "✋ Pan"), L("拖动画布平移，滚轮缩放", "Pan view; scroll to zoom"));
        _toolPanBtn.Click += (_, _) => SetCanvasTool(TemplateCanvasTool.Pan);

        var fitBtn = new Button { Content = L("适应", "Fit"), Padding = new Thickness(7, 2, 7, 2), FontSize = 11, Margin = new Thickness(2, 0, 0, 0), Cursor = Cursors.Hand };
        fitBtn.Click += (_, _) => _visualCanvas?.FitToView();

        _showContoursBox = MakeCheck(L("绿边轮廓", "Contours"), 11, null, new Thickness(4, 0, 0, 0));
        _showContoursBox.IsChecked = true;
        _showContoursBox.VerticalAlignment = VerticalAlignment.Center;
        _showContoursBox.Checked += (_, _) => _visualCanvas?.SetShowContours(true);
        _showContoursBox.Unchecked += (_, _) => _visualCanvas?.SetShowContours(false);

        tbLeft.Children.Add(_toolRoiBtn);
        tbLeft.Children.Add(_toolMaskBtn);
        tbLeft.Children.Add(_toolPanBtn);
        tbLeft.Children.Add(MakeToolSeparator());
        tbLeft.Children.Add(fitBtn);
        tbLeft.Children.Add(_zoomLabel);
        tbLeft.Children.Add(MakeToolSeparator());
        tbLeft.Children.Add(_showContoursBox);
        DockPanel.SetDock(tbLeft, Dock.Left);
        tbDock.Children.Add(tbLeft);

        var tbRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _loadRefBtn = new Button
        {
            Content = L("载入参考图…", "Load Ref…"),
            Padding = new Thickness(8, 2, 8, 2),
            FontSize = 11,
            Margin = new Thickness(0, 0, 4, 0),
            ToolTip = L("选择一张工件参考图像用于框选注册图样", "Select a reference workpiece image for pattern registration"),
            Cursor = Cursors.Hand
        };
        _loadRefBtn.Click += async (_, _) => await BrowseReferenceImageAsync();

        _autoSelectBtn = new Button
        {
            Content = L("自动框选", "Auto Frame"),
            Padding = new Thickness(8, 2, 8, 2),
            FontSize = 11,
            Margin = new Thickness(0, 0, 4, 0),
            Cursor = Cursors.Hand
        };
        _autoSelectBtn.Click += async (_, _) => await AutoSelectWorkpieceAsync();

        var dxfBtn = new Button
        {
            Content = L("导入 DXF…", "DXF…"),
            Padding = new Thickness(8, 2, 8, 2),
            FontSize = 11,
            Margin = new Thickness(0, 0, 4, 0),
            Cursor = Cursors.Hand
        };
        dxfBtn.Click += (_, _) => { RequestedAction = TemplateDialogAction.ImportFromDxf; DialogResult = true; };

        _clearTemplateBtn = new Button
        {
            Content = L("清除", "Clear"),
            Padding = new Thickness(7, 2, 7, 2),
            FontSize = 11,
            Foreground = Hex("#B91C1C"),
            Cursor = Cursors.Hand
        };
        _clearTemplateBtn.Click += (_, _) =>
        {
            if (MessageBox.Show(this, L("确定要清除当前定位模板吗？", "Clear the current positioning template?"),
                L("清除定位模板", "Clear Template"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                RequestedAction = TemplateDialogAction.ClearTemplate;
                DialogResult = true;
            }
        };

        tbRight.Children.Add(_loadRefBtn);
        tbRight.Children.Add(_autoSelectBtn);
        tbRight.Children.Add(dxfBtn);
        tbRight.Children.Add(_clearTemplateBtn);
        DockPanel.SetDock(tbRight, Dock.Right);
        tbDock.Children.Add(tbRight);
        toolBar.Child = tbDock;
        leftDock.Children.Add(toolBar);

        // Contextual mask bar
        DockPanel.SetDock(_subBar, Dock.Top);
        _maskSubGroup.Children.Add(_maskCountText);
        _maskSubGroup.Children.Add(MakeMiniBtn(L("撤销屏蔽", "Undo Mask"), async () =>
        {
            if (_workingMasks.Count > 0)
            {
                _workingMasks.RemoveAt(_workingMasks.Count - 1);
                SyncRegionUi();
                _visualCanvas?.InvalidateVisual();
                await RefreshContourPreviewAsync();
            }
        }));
        _maskSubGroup.Children.Add(MakeMiniBtn(L("清空屏蔽", "Clear Masks"), async () =>
        {
            if (_workingMasks.Count > 0)
            {
                _workingMasks.Clear();
                SyncRegionUi();
                _visualCanvas?.InvalidateVisual();
                await RefreshContourPreviewAsync();
            }
        }));
        _subBar.Child = _maskSubGroup;
        leftDock.Children.Add(_subBar);

        // Clean single telemetry bar at the bottom of the reference canvas
        var summaryBar = new Border
        {
            Background = Hex("#F8FAFC"),
            BorderBrush = Hex("#D0D8E2"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(10, 6, 10, 6)
        };
        DockPanel.SetDock(summaryBar, Dock.Bottom);
        var summaryDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_roiDimText, Dock.Right);
        summaryDock.Children.Add(_roiDimText);
        summaryDock.Children.Add(_contourSummaryText);
        summaryBar.Child = summaryDock;
        leftDock.Children.Add(summaryBar);

        // Optical canvas + Interactive Empty-State Action Card (never a dead black screen!)
        var stageHost = new Grid();
        _visualCanvas = new TemplateVisualCanvas(
            _refBitmap,
            () => _workingRoi,
            _workingMasks,
            isDxf,
            onRoiChanging: r => { _workingRoi = r; SyncHeaderAndRoiReadout(); },
            onRoiCommitted: async (oldRoi, newRoi) =>
            {
                RemapRegionListForRoiChange(_workingMasks, oldRoi, newRoi);
                _workingRoi = newRoi;
                SyncHeaderAndRoiReadout();
                SyncRegionUi();
                await RefreshContourPreviewAsync();
            },
            onMasksChanged: async () =>
            {
                SyncRegionUi();
                await RefreshContourPreviewAsync();
            },
            onZoomChanged: z => _zoomLabel.Text = $"{z * 100:0}%");
        stageHost.Children.Add(_visualCanvas);

        _emptyOverlay = new Border
        {
            Background = Hex("#1B2432"),
            BorderBrush = Hex("#3B526E"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(24, 18, 24, 18),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var emptyStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        emptyStack.Children.Add(new TextBlock
        {
            Text = L("尚未载入工件参考图像", "No Reference Workpiece Image Loaded"),
            Foreground = Brushes.White,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        emptyStack.Children.Add(new TextBlock
        {
            Text = L("请先载入一张工件参考图框选注册图样，或导入 DXF 离线建模", "Load a reference image to frame the pattern, or import DXF offline"),
            Foreground = Hex("#B6C6D8"),
            FontSize = 11.2,
            Margin = new Thickness(0, 6, 0, 14),
            HorizontalAlignment = HorizontalAlignment.Center
        });
        var emptyBtnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var emptyLoadBtn = new Button
        {
            Content = L("载入参考图像…", "Load Reference Image…"),
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 8, 0),
            Background = Hex("#1976D2"),
            Foreground = Brushes.White,
            BorderBrush = Hex("#1565C0"),
            FontWeight = FontWeights.SemiBold,
            Cursor = Cursors.Hand
        };
        emptyLoadBtn.Click += async (_, _) => await BrowseReferenceImageAsync();
        var emptyDxfBtn = new Button
        {
            Content = L("导入 DXF 离线建模…", "Import DXF Offline…"),
            Padding = new Thickness(14, 6, 14, 6),
            Cursor = Cursors.Hand
        };
        emptyDxfBtn.Click += (_, _) => { RequestedAction = TemplateDialogAction.ImportFromDxf; DialogResult = true; };
        emptyBtnRow.Children.Add(emptyLoadBtn);
        emptyBtnRow.Children.Add(emptyDxfBtn);
        emptyStack.Children.Add(emptyBtnRow);
        _emptyOverlay.Child = emptyStack;
        stageHost.Children.Add(_emptyOverlay);

        leftDock.Children.Add(stageHost);
        leftCard.Child = leftDock;
        Grid.SetColumn(leftCard, 0);
        mainGrid.Children.Add(leftCard);

        // =========================================================================
        // RIGHT PANEL: FULL-HEIGHT INDUSTRIAL 2-COLUMN PROPERTY INSPECTOR
        // =========================================================================
        var rightCard = new Border { Background = Brushes.White, BorderBrush = Hex("#B8C4D0"), BorderThickness = new Thickness(1) };
        var rightDock = new DockPanel { LastChildFill = true };

        // Bottom workflow note aligning to instrument layout spec
        var tipBanner = new Border
        {
            Background = Hex("#F0F7FF"),
            BorderBrush = Hex("#BFD9F5"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(10, 7, 10, 7)
        };
        DockPanel.SetDock(tipBanner, Dock.Bottom);
        tipBanner.Child = new TextBlock
        {
            Text = L("提示：点「注册并应用」后，可在主工作台通过「换图验证…」或「执行图样搜索」直接检验移位、旋转与多工件贴合效果。",
                     "Tip: After registering, use Verify Image… or Pattern Search on the main workbench to validate shifted/rotated parts."),
            FontSize = 10.6,
            Foreground = Hex("#1E4B7A"),
            TextWrapping = TextWrapping.Wrap
        };
        rightDock.Children.Add(tipBanner);

        var propScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        var propList = new StackPanel();

        // === SECTION 1: 模板特征（建模板） ===
        propList.Children.Add(MakeSectionBar(L("模板特征", "Template Features"), L("修改后重训", "Re-trains")));

        propList.Children.Add(MakePropRow(L("明暗极性", "Polarity"), _metricBox));

        var cModeGrid = new Grid();
        cModeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cModeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        cModeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_contrastModeBox, 0);
        cModeGrid.Children.Add(_contrastModeBox);
        _autoEstimateBtn = new Button
        {
            Content = L("自动评估", "Estimate"),
            Height = 24,
            Padding = new Thickness(8, 0, 8, 0),
            FontSize = 10.8,
            Cursor = Cursors.Hand
        };
        _autoEstimateBtn.Click += AutoEstimate_Click;
        Grid.SetColumn(_autoEstimateBtn, 2);
        cModeGrid.Children.Add(_autoEstimateBtn);
        propList.Children.Add(MakePropRow(L("特征对比度", "Contrast"), cModeGrid));

        var cThreshPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        cThreshPanel.Children.Add(MakeInlineTag(L("低", "L")));
        cThreshPanel.Children.Add(_contrastLowBox);
        cThreshPanel.Children.Add(MakeInlineTag(L("高", "H"), 8));
        cThreshPanel.Children.Add(_contrastHighBox);
        cThreshPanel.Children.Add(MakeInlineTag(L("最小", "Min"), 8));
        cThreshPanel.Children.Add(_minContrastBox);
        var cThreshRow = MakePropRow(L("对比度阈值", "Thresholds"), cThreshPanel);
        _contrastThreshRowHost = cThreshRow;
        propList.Children.Add(cThreshRow);

        _autoPyramidBox = MakeCheck(L("自动", "Auto"), 11, null, new Thickness(0, 0, 10, 0));
        _pyramidSpin = new NumericSpinner(1, 31, 1, 0, 74);
        var pyrPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        pyrPanel.Children.Add(_autoPyramidBox);
        pyrPanel.Children.Add(_pyramidSpin.Root);
        pyrPanel.Children.Add(MakeUnitTag(L("层", "lvl")));
        propList.Children.Add(MakePropRow(L("金字塔层数", "Pyramid"), pyrPanel));

        _scaleEnableBox = MakeCheck(L("启用", "On"), 11, null, new Thickness(0, 0, 8, 0));
        _scaleMinSpin = new NumericSpinner(0.2, 4.0, 0.05, 2, 74);
        _scaleMaxSpin = new NumericSpinner(0.2, 4.0, 0.05, 2, 74);
        var scalePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        scalePanel.Children.Add(_scaleEnableBox);
        scalePanel.Children.Add(_scaleMinSpin.Root);
        scalePanel.Children.Add(MakeInlineTag("~", 5, 5));
        scalePanel.Children.Add(_scaleMaxSpin.Root);
        propList.Children.Add(MakePropRow(L("尺度缩放", "Scale"), scalePanel));

        // === SECTION 2: 图样搜索设定（instrument layout spec） ===
        propList.Children.Add(MakeSectionBar(L("图样搜索设定", "Pattern Search Settings"), L("即时生效", "Live")));

        _minScoreSpin = new NumericSpinner(0.05, 0.99, 0.05, 2, 72);
        propList.Children.Add(MakePropRow(L("最小分数", "Min Score"), MakeSliderSpinRow(_minScoreSlider, _minScoreSpin)));

        _matchCountSpin = new NumericSpinner(1, 256, 1, 0, 78);
        _allMatchesBox = MakeCheck(L("查找全部", "All"), 11, null, new Thickness(12, 0, 0, 0));
        var cntPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        cntPanel.Children.Add(_matchCountSpin.Root);
        cntPanel.Children.Add(MakeUnitTag(L("个", "pcs")));
        cntPanel.Children.Add(_allMatchesBox);
        propList.Children.Add(MakePropRow(L("查找数量", "Count"), cntPanel));

        _angleStartSpin = new NumericSpinner(-360, 360, 5, 1, 74);
        _angleEndSpin = new NumericSpinner(-360, 720, 5, 1, 74);
        var angPresetMenu = new ContextMenu();
        void AddPreset(string title, double s, double e)
        {
            var mi = new MenuItem { Header = title };
            mi.Click += (_, _) =>
            {
                _syncing = true;
                _angleStartSpin.Text = s.ToString("0.##", CultureInfo.InvariantCulture);
                _angleEndSpin.Text = e.ToString("0.##", CultureInfo.InvariantCulture);
                _syncing = false;
            };
            angPresetMenu.Items.Add(mi);
        }
        AddPreset(L("全周  -180° ~ 180°", "Full  -180° ~ 180°"), -180, 180);
        AddPreset("±90°  (-90° ~ 90°)", -90, 90);
        AddPreset("±45°  (-45° ~ 45°)", -45, 45);
        AddPreset("±15°  (-15° ~ 15°)", -15, 15);
        AddPreset("±5°   (-5° ~ 5°)", -5, 5);
        var angPresetBtn = new Button
        {
            Content = "▾",
            Width = 22,
            Height = 24,
            Margin = new Thickness(6, 0, 0, 0),
            Padding = new Thickness(0),
            FontSize = 10,
            Background = Hex("#F3F5F8"),
            BorderBrush = Hex("#B8C4D0"),
            ToolTip = L("常用角度范围", "Angle presets"),
            Cursor = Cursors.Hand
        };
        angPresetBtn.Click += (_, _) => { angPresetMenu.PlacementTarget = angPresetBtn; angPresetMenu.Placement = PlacementMode.Bottom; angPresetMenu.IsOpen = true; };

        var angPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        angPanel.Children.Add(_angleStartSpin.Root);
        angPanel.Children.Add(MakeInlineTag("~", 5, 5));
        angPanel.Children.Add(_angleEndSpin.Root);
        angPanel.Children.Add(MakeUnitTag("°"));
        angPanel.Children.Add(angPresetBtn);
        propList.Children.Add(MakePropRow(L("角度范围", "Angle Range"), angPanel));

        _maxOverlapSpin = new NumericSpinner(0.0, 1.0, 0.05, 2, 72);
        propList.Children.Add(MakePropRow(L("最大重叠", "Max Overlap"), MakeSliderSpinRow(_maxOverlapSlider, _maxOverlapSpin)));

        _greedinessSpin = new NumericSpinner(0.0, 1.0, 0.05, 2, 72);
        propList.Children.Add(MakePropRow(L("贪婪度", "Greediness"), MakeSliderSpinRow(_greedinessSlider, _greedinessSpin)));

        propList.Children.Add(MakePropRow(L("亚像素精度", "Subpixel"), _subPixelBox));

        _maxDeformSpin = new NumericSpinner(0, 32, 1, 0, 74);
        var defPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        defPanel.Children.Add(_maxDeformSpin.Root);
        defPanel.Children.Add(MakeUnitTag("px"));
        propList.Children.Add(MakePropRow(L("允许形变", "Deformation"), defPanel));

        _noTimeoutBox = MakeCheck(L("不限", "None"), 11, null, new Thickness(0, 0, 10, 0));
        _timeoutSpin = new NumericSpinner(10, 30000, 50, 0, 78);
        var toPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        toPanel.Children.Add(_noTimeoutBox);
        toPanel.Children.Add(_timeoutSpin.Root);
        toPanel.Children.Add(MakeUnitTag("ms"));
        propList.Children.Add(MakePropRow(L("超时控制", "Timeout"), toPanel));

        _skipOobBox = MakeCheck(L("跳过超出画面的不完整工件", "Skip out-of-frame workpieces"), 11);
        propList.Children.Add(MakePropRow(L("边界残件", "Boundary"), _skipOobBox, lastRow: true));

        propScroll.Content = propList;
        rightDock.Children.Add(propScroll);
        rightCard.Child = rightDock;
        Grid.SetColumn(rightCard, 2);
        mainGrid.Children.Add(rightCard);

        root.Children.Add(mainGrid);
        Content = root;

        // =========================================================================
        // POPULATE CHOICES & BIND INITIAL VALUES
        // =========================================================================
        _metricBox.ItemsSource = new[]
        {
            new Choice("use_polarity", L("考虑极性（默认）", "Use Polarity (Default)")),
            new Choice("ignore_local_polarity", L("忽略局部极性（抗反光）", "Ignore Local Polarity")),
            new Choice("ignore_global_polarity", L("忽略全局极性（黑白翻转）", "Ignore Global Polarity")),
            new Choice("auto", L("自动", "Auto"))
        };

        _contrastModeBox.ItemsSource = new[]
        {
            new Choice("auto", L("自动（推荐）", "Auto (Recommended)")),
            new Choice("fixed", L("手动设置", "Manual"))
        };

        _subPixelBox.ItemsSource = new[]
        {
            new Choice("least_squares", L("最小二乘（推荐）", "Least Squares")),
            new Choice("least_squares_high", L("高精度最小二乘", "Least Squares High")),
            new Choice("least_squares_very_high", L("极高精度最小二乘", "Least Squares Very High")),
            new Choice("interpolation", L("快速二次插值", "Interpolation")),
            new Choice("none", L("关闭亚像素", "None"))
        };

        LoadValuesFromTemplate(current);
        WireEvents();

        SetCanvasTool(isDxf || _refBitmap is null ? TemplateCanvasTool.Pan : TemplateCanvasTool.Roi);
        SyncHeaderAndRoiReadout();
        SyncRegionUi();

        Loaded += async (_, _) =>
        {
            if (!UiStrings.IsDefaultLanguage)
                WpfLocalizer.Apply(this);
            _visualCanvas.FitToView();
            await RefreshContourPreviewAsync();
        };
    }

    private void LoadValuesFromTemplate(TemplateSettings t)
    {
        _syncing = true;
        try
        {
            _metricBox.SelectedValue = t.Metric is "auto" or "use_polarity" or "ignore_global_polarity" or "ignore_local_polarity"
                ? t.Metric : "use_polarity";

            var cMode = string.Equals(t.ContrastMode, "fixed", StringComparison.OrdinalIgnoreCase) ? "fixed" : "auto";
            _contrastModeBox.SelectedValue = cMode;
            var cHigh = t.ContrastHigh <= 0 ? 24 : t.ContrastHigh;
            var cLow = Math.Clamp(t.ContrastLow, 0, Math.Max(0, cHigh - 1));
            var minC = Math.Clamp(t.MinContrast < 0 ? 0 : t.MinContrast, 0, 255);
            _contrastLowBox.Text = cLow.ToString(CultureInfo.InvariantCulture);
            _contrastHighBox.Text = cHigh.ToString(CultureInfo.InvariantCulture);
            _minContrastBox.Text = minC.ToString(CultureInfo.InvariantCulture);

            var autoPyr = t.NumLevels <= 0;
            _autoPyramidBox.IsChecked = autoPyr;
            _pyramidSpin.Text = (autoPyr ? 4 : Math.Clamp(t.NumLevels, 1, 31)).ToString(CultureInfo.InvariantCulture);

            var scaleOn = t.EnableScaleSearch || string.Equals(t.ScaleMode, "isotropic", StringComparison.OrdinalIgnoreCase) || string.Equals(t.ScaleMode, "anisotropic", StringComparison.OrdinalIgnoreCase);
            _scaleEnableBox.IsChecked = scaleOn;
            var sMin = t.ScaleMin > 0 ? t.ScaleMin : 0.95;
            var sMax = t.ScaleMax > 0 ? t.ScaleMax : 1.05;
            _scaleMinSpin.Text = sMin.ToString("0.##", CultureInfo.InvariantCulture);
            _scaleMaxSpin.Text = sMax.ToString("0.##", CultureInfo.InvariantCulture);

            var score = t.MinScore is >= 0.05 and <= 0.99 ? t.MinScore : 0.45;
            _minScoreSpin.Text = score.ToString("0.00", CultureInfo.InvariantCulture);
            _minScoreSlider.Value = score;

            var allOn = t.MultiWorkpiece && t.MaxWorkpieces == 0;
            _allMatchesBox.IsChecked = allOn;
            var dispCount = allOn ? 10 : (t.MultiWorkpiece ? Math.Clamp(t.MaxWorkpieces, 2, 256) : 1);
            _matchCountSpin.Text = dispCount.ToString(CultureInfo.InvariantCulture);

            var startDeg = double.IsFinite(t.AngleStartDegrees) ? Math.Clamp(t.AngleStartDegrees, -360.0, 360.0) : -180.0;
            var extentDeg = double.IsFinite(t.AngleExtentDegrees) && t.AngleExtentDegrees > 0 ? Math.Clamp(t.AngleExtentDegrees, 0.5, 360.0) : 360.0;
            _angleStartSpin.Text = startDeg.ToString("0.##", CultureInfo.InvariantCulture);
            _angleEndSpin.Text = (startDeg + extentDeg).ToString("0.##", CultureInfo.InvariantCulture);

            var ov = t.MaxOverlap is >= 0.0 and <= 1.0 ? t.MaxOverlap : 0.35;
            _maxOverlapSpin.Text = ov.ToString("0.00", CultureInfo.InvariantCulture);
            _maxOverlapSlider.Value = ov;

            var greed = double.IsFinite(t.Greediness) ? Math.Clamp(t.Greediness, 0.0, 1.0) : 0.75;
            _greedinessSpin.Text = greed.ToString("0.00", CultureInfo.InvariantCulture);
            _greedinessSlider.Value = greed;

            _subPixelBox.SelectedValue = t.SubPixel is "none" or "interpolation" or "least_squares" or "least_squares_high" or "least_squares_very_high"
                ? t.SubPixel : "least_squares";
            _maxDeformSpin.Text = Math.Clamp(t.MaxDeformation, 0, 32).ToString(CultureInfo.InvariantCulture);

            var noTo = !double.IsFinite(t.TimeoutMs) || t.TimeoutMs <= 0;
            _noTimeoutBox.IsChecked = noTo;
            _timeoutSpin.Text = (noTo ? 500 : Math.Round(t.TimeoutMs)).ToString(CultureInfo.InvariantCulture);

            _skipOobBox.IsChecked = t.SkipOutOfBoundsWorkpieces;
        }
        finally { _syncing = false; }

        SyncEnableStates();
    }

    private void WireEvents()
    {
        // Section 1: Creation params live-refresh the extracted green feature contours on the reference image
        _metricBox.SelectionChanged += (_, _) => { if (!_syncing) ScheduleContourRefresh(); };
        _contrastModeBox.SelectionChanged += (_, _) => { if (!_syncing) { SyncEnableStates(); ScheduleContourRefresh(); } };
        _contrastLowBox.TextChanged += (_, _) => { if (!_syncing) ScheduleContourRefresh(); };
        _contrastHighBox.TextChanged += (_, _) => { if (!_syncing) ScheduleContourRefresh(); };
        _minContrastBox.TextChanged += (_, _) => { if (!_syncing) ScheduleContourRefresh(); };
        _autoPyramidBox.Checked += (_, _) => { if (!_syncing) { SyncEnableStates(); ScheduleContourRefresh(); } };
        _autoPyramidBox.Unchecked += (_, _) => { if (!_syncing) { SyncEnableStates(); ScheduleContourRefresh(); } };
        _pyramidSpin.ValueChanged += (_, _) => { if (!_syncing) ScheduleContourRefresh(); };
        _scaleEnableBox.Checked += (_, _) => { if (!_syncing) { SyncEnableStates(); ScheduleContourRefresh(); } };
        _scaleEnableBox.Unchecked += (_, _) => { if (!_syncing) { SyncEnableStates(); ScheduleContourRefresh(); } };
        _scaleMinSpin.ValueChanged += (_, _) => { if (!_syncing) ScheduleContourRefresh(); };
        _scaleMaxSpin.ValueChanged += (_, _) => { if (!_syncing) ScheduleContourRefresh(); };

        // Section 2: Slider <-> Spinner bindings (search params take effect immediately on Apply)
        void BindSliderSpin(Slider sl, NumericSpinner sp)
        {
            sl.ValueChanged += (_, _) =>
            {
                if (_syncing) return;
                _syncing = true;
                sp.Text = sl.Value.ToString("0.00", CultureInfo.InvariantCulture);
                _syncing = false;
            };
            sp.ValueChanged += (_, _) =>
            {
                if (_syncing) return;
                if (double.TryParse(sp.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v))
                {
                    _syncing = true;
                    sl.Value = Math.Clamp(v, sl.Minimum, sl.Maximum);
                    _syncing = false;
                }
            };
        }
        BindSliderSpin(_minScoreSlider, _minScoreSpin);
        BindSliderSpin(_maxOverlapSlider, _maxOverlapSpin);
        BindSliderSpin(_greedinessSlider, _greedinessSpin);

        _matchCountSpin.ValueChanged += (_, _) => { if (!_syncing) SyncEnableStates(); };
        _allMatchesBox.Checked += (_, _) => { if (!_syncing) SyncEnableStates(); };
        _allMatchesBox.Unchecked += (_, _) => { if (!_syncing) SyncEnableStates(); };
        _noTimeoutBox.Checked += (_, _) => { if (!_syncing) SyncEnableStates(); };
        _noTimeoutBox.Unchecked += (_, _) => { if (!_syncing) SyncEnableStates(); };
    }

    private void ScheduleContourRefresh()
    {
        if (!IsLoaded) return;
        _pendingCreationRefresh = true;
        _autoRefreshTimer.Stop();
        _autoRefreshTimer.Start();
    }

    private void SyncEnableStates()
    {
        var manualContrast = string.Equals(_contrastModeBox.SelectedValue as string, "fixed", StringComparison.OrdinalIgnoreCase);
        _contrastLowBox.IsEnabled = manualContrast;
        _contrastHighBox.IsEnabled = manualContrast;
        _minContrastBox.IsEnabled = manualContrast;
        _contrastThreshRowHost.Visibility = manualContrast ? Visibility.Visible : Visibility.Collapsed;

        _pyramidSpin.IsEnabled = _autoPyramidBox.IsChecked != true;

        var scaleOn = _scaleEnableBox.IsChecked == true;
        _scaleMinSpin.IsEnabled = scaleOn;
        _scaleMaxSpin.IsEnabled = scaleOn;

        var allOn = _allMatchesBox.IsChecked == true;
        _matchCountSpin.IsEnabled = !allOn;
        var count = int.TryParse(_matchCountSpin.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 1;
        var multi = allOn || count > 1;
        _maxOverlapSlider.IsEnabled = multi;
        _maxOverlapSpin.IsEnabled = multi;

        _timeoutSpin.IsEnabled = _noTimeoutBox.IsChecked != true;
    }

    private void SetCanvasTool(TemplateCanvasTool tool)
    {
        _activeTool = tool;
        _visualCanvas.SetTool(tool);
        void StyleBtn(Button b, bool active, string bg, string bd, string fg)
        {
            b.Background = active ? Hex(bg) : Brushes.Transparent;
            b.BorderBrush = active ? Hex(bd) : Brushes.Transparent;
            b.Foreground = active ? Hex(fg) : Hex("#334155");
            b.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
        StyleBtn(_toolRoiBtn, tool == TemplateCanvasTool.Roi, "#D6E8FA", "#2C7FD0", "#0F4C81");
        StyleBtn(_toolMaskBtn, tool == TemplateCanvasTool.Mask, "#FEE2E2", "#DC2626", "#991B1B");
        StyleBtn(_toolPanBtn, tool == TemplateCanvasTool.Pan, "#E2E8F0", "#64748B", "#0F172A");
    }

    private void SyncHeaderAndRoiReadout()
    {
        var isDxf = IsDxfTemplate();
        var hasImg = _refBitmap is not null && !string.IsNullOrWhiteSpace(_refImagePath) && File.Exists(_refImagePath);
        var hasRoi = IsRoiValid(_workingRoi);
        var w = Math.Abs(_workingRoi.X2 - _workingRoi.X1);
        var h = Math.Abs(_workingRoi.Y2 - _workingRoi.Y1);

        if (isDxf)
        {
            _headerBadge.Background = Hex("#14532D"); _headerBadgeText.Foreground = Hex("#86EFAC");
            _headerBadgeText.Text = L("DXF 轮廓模板", "DXF Template");
        }
        else if (!hasImg)
        {
            _headerBadge.Background = Hex("#475569"); _headerBadgeText.Foreground = Hex("#E2E8F0");
            _headerBadgeText.Text = L("未载入参考图", "No Ref Image");
        }
        else if (hasRoi)
        {
            _headerBadge.Background = Hex("#14532D"); _headerBadgeText.Foreground = Hex("#86EFAC");
            _headerBadgeText.Text = L($"图像模板 {w:0}×{h:0} px", $"Image {w:0}×{h:0} px");
        }
        else
        {
            _headerBadge.Background = Hex("#7C2D12"); _headerBadgeText.Foreground = Hex("#FED7AA");
            _headerBadgeText.Text = L("未框选", "No ROI");
        }

        _roiDimText.Text = _refBitmap is not null
            ? (hasRoi ? $"{_refBitmap.PixelWidth}×{_refBitmap.PixelHeight}  |  ROI {w:0}×{h:0} px"
                      : $"{_refBitmap.PixelWidth}×{_refBitmap.PixelHeight} px")
            : "";

        _toolRoiBtn.IsEnabled = !isDxf && hasImg;
        _toolMaskBtn.IsEnabled = !isDxf && hasImg && hasRoi;
        _loadRefBtn.IsEnabled = !isDxf;
        _autoSelectBtn.IsEnabled = !isDxf && hasImg && _engine is not null;
        _clearTemplateBtn.IsEnabled = _source.Enabled || hasRoi;
        _autoEstimateBtn.IsEnabled = _engine is not null && !isDxf && hasImg && hasRoi;
        _emptyOverlay.Visibility = !isDxf && !hasImg ? Visibility.Visible : Visibility.Collapsed;
        _okBtn.Content = _source.Enabled ? L("确定并应用", "Apply") : L("注册并应用", "Register & Apply");
        _okBtn.IsEnabled = isDxf || _source.Enabled || (hasImg && hasRoi);
    }

    private void SyncRegionUi()
    {
        _maskCountText.Text = L($"屏蔽区 {_workingMasks.Count} 处", $"Masks: {_workingMasks.Count}");
        _subBar.Visibility = _workingMasks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // =========================================================================
    // LIVE ACTIONS: LOAD REF IMAGE, AUTO FRAME, CONTOUR PREVIEW, AUTO ESTIMATE, REGISTER
    // =========================================================================
    private async Task BrowseReferenceImageAsync()
    {
        var dlg = new OpenFileDialog
        {
            Title = L("选择工件参考图像", "Select Reference Workpiece Image"),
            Filter = L("图像文件|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|所有文件|*.*", "Images|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|All|*.*")
        };
        if (!string.IsNullOrWhiteSpace(_refImagePath))
        {
            var dir = Path.GetDirectoryName(_refImagePath);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
        }
        if (dlg.ShowDialog(this) != true) return;

        var bmp = ResolveFullBitmap(null, dlg.FileName);
        if (bmp is null)
        {
            MessageBox.Show(this, L("无法读取所选图像文件。", "Failed to load selected image file."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _refImagePath = dlg.FileName;
        _refBitmap = bmp;
        SelectedReferenceImagePath = dlg.FileName;
        _workingRoi = new MeasurementRoi();
        _workingMasks.Clear();
        _visualCanvas.SetReferenceImage(bmp);
        SetCanvasTool(TemplateCanvasTool.Roi);
        SyncHeaderAndRoiReadout();
        SyncRegionUi();
        _visualCanvas.FitToView();
        await RefreshContourPreviewAsync();
    }

    private async Task AutoSelectWorkpieceAsync()
    {
        if (_engine is null || string.IsNullOrWhiteSpace(_refImagePath) || !File.Exists(_refImagePath)) return;
        _autoSelectBtn.IsEnabled = false;
        _contourSummaryText.Foreground = Hex("#1D5696");
        _contourSummaryText.Text = L("正在自动识别工件外框…", "Detecting workpiece ROI…");
        try
        {
            var edgeMap = await _engine.ExtractSmartEdgesAsync(_refImagePath);
            var best = edgeMap.TemplateRegions?.FirstOrDefault();
            if (best is null || best.X2 - best.X1 < 16 || best.Y2 - best.Y1 < 16)
            {
                _contourSummaryText.Foreground = Hex("#B85B00");
                _contourSummaryText.Text = L("未自动检测到明显主体，请直接在左图拖动鼠标框选。", "No dominant object found — drag ROI manually.");
                return;
            }
            var oldRoi = CloneRoi(_workingRoi);
            _workingRoi = new MeasurementRoi { X1 = Math.Round(best.X1, 1), Y1 = Math.Round(best.Y1, 1), X2 = Math.Round(best.X2, 1), Y2 = Math.Round(best.Y2, 1), SearchWidth = 15 };
            RemapRegionListForRoiChange(_workingMasks, oldRoi, _workingRoi);
            SetCanvasTool(TemplateCanvasTool.Roi);
            SyncHeaderAndRoiReadout();
            SyncRegionUi();
            _visualCanvas.InvalidateVisual();
            await RefreshContourPreviewAsync();
        }
        catch (Exception ex)
        {
            _contourSummaryText.Foreground = Hex("#B91C1C");
            _contourSummaryText.Text = L("自动框选失败：", "Auto frame failed: ") + ex.Message;
        }
        finally { SyncHeaderAndRoiReadout(); }
    }

    private async Task ConfirmAndRegisterAsync()
    {
        try
        {
            ApplyAndValidate();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, L("参数校验失败", "Validation Error"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // instrument layout spec Step 2: auto self-check extracted contours before committing registration
        if (RetrainRequested && !IsDxfTemplate() && _engine is not null)
        {
            if (string.IsNullOrWhiteSpace(_refImagePath) || !File.Exists(_refImagePath) || !IsRoiValid(_workingRoi))
            {
                MessageBox.Show(this, L("请先载入参考图像并在左图框选工件区域，或点击「导入 DXF…」离线建模。", "Please load a reference image and frame the workpiece ROI, or import DXF."),
                    L("无法注册图样", "Cannot Register Pattern"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _okBtn.IsEnabled = false;
            try
            {
                var check = await RefreshContourPreviewAsync();
                if (check is null || check.FeaturePointCount < 10)
                {
                    MessageBox.Show(this,
                        L("当前框选区域未检测到足够的工件特征轮廓，无法稳定定位。\n请重新框选包含清晰边缘的工件区域，或调整「特征对比度」。",
                          "Insufficient workpiece edge contours found in the selected ROI.\nPlease re-frame a region with clear edges or adjust Contrast."),
                        L("图样自检未通过", "Pattern Self-Check Failed"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (check.FeaturePointCount < 25)
                {
                    var ans = MessageBox.Show(this,
                        L($"当前区域仅提取到 {check.FeaturePointCount} 个特征点（建议 ≥ 25 点），仍要注册此定位图样吗？",
                          $"Only {check.FeaturePointCount} feature points extracted (recommended >= 25). Register anyway?"),
                        L("确认注册图样", "Confirm Pattern Registration"), MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (ans != MessageBoxResult.Yes) return;
                }
            }
            finally { SyncHeaderAndRoiReadout(); }
        }

        RequestedAction = TemplateDialogAction.ApplyParameters;
        DialogResult = true;
    }

    public async Task<ShapeModelPreviewResult?> RefreshContourPreviewAsync()
    {
        if (_engine is null) return null;
        var isDxf = IsDxfTemplate();
        if (!isDxf && (string.IsNullOrWhiteSpace(_refImagePath) || !File.Exists(_refImagePath)))
        {
            _contourSummaryText.Foreground = Hex("#64748B");
            _contourSummaryText.Text = L("请先载入参考图像，或点击「导入 DXF…」离线建模。", "Load a reference image or click DXF… to train offline.");
            return null;
        }
        if (!isDxf && !IsRoiValid(_workingRoi))
        {
            _visualCanvas.SetPreviewContours([]);
            _contourSummaryText.Foreground = Hex("#B85B00");
            _contourSummaryText.Text = L("请在左图拖动框选工件，或点击「自动框选」。", "Drag ROI box on image or click Auto Frame.");
            return null;
        }

        await _previewGate.WaitAsync();
        _contourSummaryText.Foreground = Hex("#1D5696");
        _contourSummaryText.Text = L("正在提取特征轮廓并自检…", "Extracting contours…");
        try
        {
            var draft = BuildDraftFromUi();
            var res = await _engine.PreviewTemplateContoursAsync(_refImagePath, draft, _cadOverlay);
            LastPreviewResult = res;
            _visualCanvas.SetPreviewContours(res.NormalizedContours);
            _contourSummaryText.Foreground = res.FeaturePointCount >= 20 ? Hex("#0F5132") : Hex("#B85B00");
            _contourSummaryText.Text = UiStrings.IsDefaultLanguage
                ? (res.FeaturePointCount >= 20 ? $"✓ 可注册 · {res.Summary}" : $"⚠ 特征偏少 · {res.Summary}")
                : (res.FeaturePointCount >= 20 ? $"Ready · Pts {res.FeaturePointCount} · Contours {res.ContourCount}" : $"Low features · Pts {res.FeaturePointCount}");
            return res;
        }
        catch (Exception ex)
        {
            _visualCanvas.SetPreviewContours([]);
            _contourSummaryText.Foreground = Hex("#B91C1C");
            _contourSummaryText.Text = L("轮廓提取失败：", "Preview failed: ") + ex.Message;
            return null;
        }
        finally { _previewGate.Release(); }
    }

    private async Task ResetToDefaultsAsync()
    {
        LoadValuesFromTemplate(new TemplateSettings
        {
            Enabled = _source.Enabled,
            SourceKind = _source.SourceKind,
            Roi = CloneRoi(_workingRoi),
            IgnoreMasks = _workingMasks.Select(CloneMask).ToList()
        });
        await RefreshContourPreviewAsync();
    }

    private async void AutoEstimate_Click(object sender, RoutedEventArgs e)
    {
        if (_engine is null || string.IsNullOrWhiteSpace(_refImagePath) || !IsRoiValid(_workingRoi)) return;
        _autoEstimateBtn.IsEnabled = false;
        try
        {
            var est = await _engine.DetermineTemplateParamsAsync(_refImagePath, _workingRoi);
            _syncing = true;
            try
            {
                _contrastModeBox.SelectedValue = "fixed";
                var high = Math.Clamp((int)Math.Round(est.ContrastHigh), 5, 255);
                var low = Math.Clamp((int)Math.Round(high * 0.5), 0, high - 1);
                var minC = Math.Clamp((int)Math.Round(Math.Max(1, est.MinContrast)), 1, high);
                _contrastLowBox.Text = low.ToString(CultureInfo.InvariantCulture);
                _contrastHighBox.Text = high.ToString(CultureInfo.InvariantCulture);
                _minContrastBox.Text = minC.ToString(CultureInfo.InvariantCulture);
            }
            finally { _syncing = false; }
            SyncEnableStates();
            await RefreshContourPreviewAsync();
        }
        catch (Exception ex)
        {
            _contourSummaryText.Foreground = Hex("#B91C1C");
            _contourSummaryText.Text = L("对比度评估失败：", "Estimate failed: ") + ex.Message;
        }
        finally { SyncHeaderAndRoiReadout(); }
    }

    private TemplateSettings BuildDraftFromUi()
    {
        static int IntOr(string txt, int fb) => int.TryParse(txt, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fb;
        static double DblOr(string txt, double fb) => double.TryParse(txt, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : fb;

        var draft = CloneTemplate(_source);
        draft.Enabled = true;
        draft.Roi = CloneRoi(_workingRoi);
        draft.IgnoreMasks = _workingMasks.Select(CloneMask).ToList();

        draft.Metric = _metricBox.SelectedValue as string ?? "use_polarity";
        var cMode = _contrastModeBox.SelectedValue as string ?? "auto";
        draft.ContrastMode = cMode;
        var cHigh = Math.Clamp(IntOr(_contrastHighBox.Text, 24), 1, 255);
        draft.ContrastHigh = cHigh;
        draft.ContrastLow = Math.Clamp(IntOr(_contrastLowBox.Text, 0), 0, Math.Max(0, cHigh - 1));
        draft.MinContrast = Math.Clamp(IntOr(_minContrastBox.Text, 0), 0, 255);
        draft.NumLevels = _autoPyramidBox.IsChecked == true ? 0 : Math.Clamp(IntOr(_pyramidSpin.Text, 4), 1, 31);

        var scaleOn = _scaleEnableBox.IsChecked == true;
        draft.EnableScaleSearch = scaleOn;
        draft.ScaleMode = scaleOn ? "isotropic" : "none";
        draft.ScaleMin = Math.Clamp(DblOr(_scaleMinSpin.Text, 0.95), 0.2, 4.0);
        draft.ScaleMax = Math.Clamp(DblOr(_scaleMaxSpin.Text, 1.05), 0.2, 4.0);
        if (draft.ScaleMax < draft.ScaleMin) (draft.ScaleMin, draft.ScaleMax) = (draft.ScaleMax, draft.ScaleMin);

        draft.MinScore = Math.Clamp(DblOr(_minScoreSpin.Text, 0.45), 0.05, 0.99);
        var allOn = _allMatchesBox.IsChecked == true;
        var cnt = Math.Clamp(IntOr(_matchCountSpin.Text, 1), 1, 256);
        draft.MultiWorkpiece = allOn || cnt > 1;
        draft.MaxWorkpieces = allOn ? 0 : (cnt > 1 ? cnt : (draft.MaxWorkpieces is >= 2 and <= 256 ? draft.MaxWorkpieces : 10));

        var sDeg = Math.Clamp(DblOr(_angleStartSpin.Text, -180.0), -360.0, 360.0);
        var eDeg = Math.Clamp(DblOr(_angleEndSpin.Text, sDeg + 360.0), -360.0, 720.0);
        draft.AngleStartDegrees = sDeg;
        draft.AngleExtentDegrees = Math.Clamp(eDeg - sDeg, 0.5, 360.0);

        draft.MaxOverlap = Math.Clamp(DblOr(_maxOverlapSpin.Text, 0.35), 0.0, 1.0);
        draft.Greediness = Math.Clamp(DblOr(_greedinessSpin.Text, 0.75), 0.0, 1.0);
        draft.SubPixel = _subPixelBox.SelectedValue as string ?? "least_squares";
        draft.MaxDeformation = Math.Clamp(IntOr(_maxDeformSpin.Text, 0), 0, 32);
        draft.TimeoutMs = _noTimeoutBox.IsChecked == true ? 0.0 : Math.Max(0.0, DblOr(_timeoutSpin.Text, 500.0));
        draft.SkipOutOfBoundsWorkpieces = _skipOobBox.IsChecked == true;

        return draft;
    }

    // =========================================================================
    // VERIFICATION HOOKS & STRICT VALIDATION
    // =========================================================================
    internal void ExpandAdvancedForVerification(bool expanded) { /* All industrial parameters are directly visible without hidden tabs/expanders. */ }

    internal void SetModelingForVerification(string contrastMode, int contrastHigh, int minContrast, string metric, int numLevels, int contrastLow = 0)
    {
        _syncing = true;
        try
        {
            _contrastModeBox.SelectedValue = contrastMode;
            _contrastLowBox.Text = contrastLow.ToString(CultureInfo.InvariantCulture);
            _contrastHighBox.Text = contrastHigh.ToString(CultureInfo.InvariantCulture);
            _minContrastBox.Text = minContrast.ToString(CultureInfo.InvariantCulture);
            _metricBox.SelectedValue = metric;
            _autoPyramidBox.IsChecked = numLevels <= 0;
            if (numLevels > 0) _pyramidSpin.Text = numLevels.ToString(CultureInfo.InvariantCulture);
        }
        finally { _syncing = false; }
        SyncEnableStates();
    }

    internal void SetSearchStrategyForVerification(double angleStartDeg, double angleExtentDeg, double greediness, string subPixel, bool enableScale, double scaleMin = 0.95, double scaleMax = 1.05, int maxDeformation = 0)
    {
        _syncing = true;
        try
        {
            _angleStartSpin.Text = angleStartDeg.ToString("R", CultureInfo.InvariantCulture);
            _angleEndSpin.Text = (angleStartDeg + angleExtentDeg).ToString("R", CultureInfo.InvariantCulture);
            _greedinessSpin.Text = greediness.ToString("R", CultureInfo.InvariantCulture);
            _greedinessSlider.Value = Math.Clamp(greediness, 0.0, 1.0);
            _subPixelBox.SelectedValue = subPixel;
            _scaleEnableBox.IsChecked = enableScale;
            _scaleMinSpin.Text = scaleMin.ToString("R", CultureInfo.InvariantCulture);
            _scaleMaxSpin.Text = scaleMax.ToString("R", CultureInfo.InvariantCulture);
            _maxDeformSpin.Text = maxDeformation.ToString(CultureInfo.InvariantCulture);
        }
        finally { _syncing = false; }
        SyncEnableStates();
    }

    internal void SetIgnoreMasksForVerification(IEnumerable<MaskRect> masks)
    {
        _workingMasks.Clear();
        _workingMasks.AddRange(masks.Select(CloneMask));
        _visualCanvas.InvalidateVisual();
        SyncRegionUi();
    }

    internal async Task<bool> AutoSelectWorkpieceForVerificationAsync()
    {
        await AutoSelectWorkpieceAsync();
        return IsRoiValid(_workingRoi);
    }

    public void ApplyAndValidate()
    {
        var metricVal = _metricBox.SelectedValue as string ?? "use_polarity";
        var cMode = _contrastModeBox.SelectedValue as string ?? "auto";
        var cHigh = _source.ContrastHigh <= 0 ? 24 : _source.ContrastHigh;
        var cLow = Math.Clamp(_source.ContrastLow, 0, Math.Max(0, cHigh - 1));
        var minC = _source.MinContrast < 0 ? 0 : _source.MinContrast;
        if (cMode == "fixed")
        {
            if (!int.TryParse(_contrastHighBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out cHigh) || cHigh < 1 || cHigh > 255)
                throw new FormatException(L("对比度高阈值须为 1～255。", "Contrast high must be 1 to 255."));
            if (!int.TryParse(_contrastLowBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out cLow) || cLow < 0 || cLow >= cHigh)
                throw new FormatException(L("对比度低阈值须为 0（自动）或小于高阈值。", "Contrast low must be 0 or < high."));
            if (!int.TryParse(_minContrastBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out minC) || minC < 0 || minC > cHigh)
                throw new FormatException(L("最小对比度须在 0～高阈值之间。", "Min contrast must be 0 to high."));
        }

        var lv = 0;
        if (_autoPyramidBox.IsChecked != true)
        {
            if (!int.TryParse(_pyramidSpin.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out lv) || lv < 1 || lv > 31)
                throw new FormatException(L("金字塔层数须为 1～31。", "Pyramid levels must be 1 to 31."));
        }

        var scaleOn = _scaleEnableBox.IsChecked == true;
        var sMin = _source.ScaleMin > 0 ? _source.ScaleMin : 0.95;
        var sMax = _source.ScaleMax > 0 ? _source.ScaleMax : 1.05;
        if (scaleOn)
        {
            if (!double.TryParse(_scaleMinSpin.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out sMin) || !double.IsFinite(sMin) || sMin <= 0.1 || sMin > 4.0)
                throw new FormatException(L("最小缩放须为 0.1～4.0。", "Min scale must be 0.1 to 4.0."));
            if (!double.TryParse(_scaleMaxSpin.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out sMax) || !double.IsFinite(sMax) || sMax < sMin || sMax > 4.0)
                throw new FormatException(L("最大缩放须大于等于最小缩放且 ≤ 4.0。", "Max scale must be >= min scale and <= 4.0."));
        }

        if (!double.TryParse(_minScoreSpin.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var score) || !double.IsFinite(score) || score < 0.05 || score > 0.99)
            throw new FormatException(L("最小分数须为 0.05～0.99。", "Min score must be 0.05 to 0.99."));

        var allOn = _allMatchesBox.IsChecked == true;
        var count = 1;
        if (!allOn)
        {
            if (!int.TryParse(_matchCountSpin.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out count) || count < 1 || count > 256)
                throw new FormatException(L("查找数量须为 1～256。", "Match count must be 1 to 256."));
        }
        var multiOn = allOn || count > 1;
        var overlap = _source.MaxOverlap is >= 0.0 and <= 1.0 ? _source.MaxOverlap : 0.35;
        if (multiOn)
        {
            if (!double.TryParse(_maxOverlapSpin.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out overlap) || !double.IsFinite(overlap) || overlap < 0.0 || overlap > 1.0)
                throw new FormatException(L("最大重叠须为 0.0～1.0。", "Max overlap must be 0.0 to 1.0."));
        }

        if (!double.TryParse(_angleStartSpin.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var angStart) || !double.IsFinite(angStart) || angStart < -360 || angStart > 360)
            throw new FormatException(L("起始角须为 -360°～360°。", "Start angle must be -360° to 360°."));
        if (!double.TryParse(_angleEndSpin.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var angEnd) || !double.IsFinite(angEnd) || angEnd < -360 || angEnd > 720)
            throw new FormatException(L("终止角须为有效角度。", "End angle must be a valid angle."));
        var angExtent = angEnd - angStart;
        if (angExtent < 0.5 || angExtent > 360.0)
            throw new FormatException(L("终止角须大于起始角，且角度跨度在 0.5°～360° 之间。", "Angle span (To - From) must be 0.5° to 360°."));

        if (!double.TryParse(_greedinessSpin.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var greed) || !double.IsFinite(greed) || greed < 0.0 || greed > 1.0)
            throw new FormatException(L("贪婪度须为 0.0～1.0。", "Greediness must be 0.0 to 1.0."));
        var subPxVal = _subPixelBox.SelectedValue as string ?? "least_squares";
        if (!int.TryParse(_maxDeformSpin.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var maxDef) || maxDef < 0 || maxDef > 32)
            throw new FormatException(L("允许形变须为 0～32 px。", "Max deformation must be 0 to 32 px."));
        var timeoutMs = 0.0;
        if (_noTimeoutBox.IsChecked != true)
        {
            if (!double.TryParse(_timeoutSpin.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out timeoutMs) || !double.IsFinite(timeoutMs) || timeoutMs < 1 || timeoutMs > 60000)
                throw new FormatException(L("超时时间须为 1～60000 ms。", "Timeout must be 1 to 60000 ms."));
        }

        var maxN = allOn ? 0 : (count > 1 ? count : (_source.MaxWorkpieces is >= 2 and <= 256 ? _source.MaxWorkpieces : 10));
        var sMode = scaleOn ? "isotropic" : "none";

        var draft = BuildDraftFromUi();
        draft.Metric = metricVal;
        draft.ContrastMode = cMode;
        draft.ContrastLow = cLow;
        draft.ContrastHigh = cHigh;
        draft.MinContrast = minC;
        draft.NumLevels = lv;
        draft.EnableScaleSearch = scaleOn;
        draft.ScaleMode = sMode;
        draft.ScaleMin = sMin;
        draft.ScaleMax = sMax;
        draft.MinScore = score;
        draft.MultiWorkpiece = multiOn;
        draft.MaxWorkpieces = maxN;
        draft.MaxOverlap = overlap;
        draft.AngleStartDegrees = angStart;
        draft.AngleExtentDegrees = angExtent;
        draft.Greediness = greed;
        draft.SubPixel = subPxVal;
        draft.MaxDeformation = maxDef;
        draft.TimeoutMs = timeoutMs;

        ResultTemplate = draft;
        ContrastMode = cMode;
        ContrastLow = cLow;
        ContrastHigh = cHigh;
        MinContrast = minC;
        Metric = metricVal;
        NumLevels = lv;
        AngleStartDegrees = angStart;
        AngleExtentDegrees = angExtent;
        Greediness = greed;
        SubPixel = subPxVal;
        EnableScaleSearch = scaleOn;
        ScaleMin = sMin;
        ScaleMax = sMax;
        MultiWorkpiece = multiOn;
        MaxWorkpieces = maxN;
        MinScore = score;
        MaxOverlap = overlap;
        SkipOutOfBoundsWorkpieces = draft.SkipOutOfBoundsWorkpieces;
        IgnoreMasks = _workingMasks.Select(CloneMask).ToList();

        RoiChanged = !AreRoisEqual(_initialRoi, _workingRoi);
        TemplateRoi = CloneRoi(_workingRoi);

        var masksChanged = !AreMaskListsEqual(_initialMasks, _workingMasks);
        var oldScaleOn = _source.EnableScaleSearch || string.Equals(_source.ScaleMode, "isotropic", StringComparison.OrdinalIgnoreCase) || string.Equals(_source.ScaleMode, "anisotropic", StringComparison.OrdinalIgnoreCase);
        var scaleChanged = oldScaleOn != scaleOn || (scaleOn && (Math.Abs(_source.ScaleMin - sMin) > 1e-4 || Math.Abs(_source.ScaleMax - sMax) > 1e-4));
        var oldMode = string.IsNullOrEmpty(_source.ContrastMode) ? "auto" : _source.ContrastMode;
        var oldMetric = string.IsNullOrEmpty(_source.Metric) ? "use_polarity" : _source.Metric;
        var oldHigh = _source.ContrastHigh <= 0 ? 24 : _source.ContrastHigh;
        var oldLow = Math.Clamp(_source.ContrastLow, 0, Math.Max(0, oldHigh - 1));
        var oldMin = _source.MinContrast < 0 ? 0 : _source.MinContrast;

        var creationChanged =
            RoiChanged || masksChanged || scaleChanged ||
            oldMode != cMode || oldMetric != metricVal ||
            (cMode == "fixed" && (oldHigh != cHigh || oldLow != cLow || oldMin != minC)) ||
            _source.NumLevels != lv ||
            !string.IsNullOrWhiteSpace(SelectedReferenceImagePath);

        var newlyFramed = !_source.Enabled && IsRoiValid(_workingRoi) && !IsDxfTemplate();
        RetrainRequested = newlyFramed || (_source.Enabled && creationChanged);
    }

    // =========================================================================
    // INDUSTRIAL UI PRIMITIVES
    // =========================================================================
    private static Border MakeSectionBar(string title, string badge)
    {
        var b = new Border
        {
            Background = Hex("#EEF2F6"),
            BorderBrush = Hex("#D5DDE6"),
            BorderThickness = new Thickness(0, 1, 0, 1),
            Padding = new Thickness(10, 4, 10, 4)
        };
        var dp = new DockPanel { LastChildFill = false };
        var t = new TextBlock { Text = title, FontSize = 11.2, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1E293B"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(t, Dock.Left);
        dp.Children.Add(t);
        var r = new TextBlock { Text = badge, FontSize = 10, Foreground = Hex("#64748B"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(r, Dock.Right);
        dp.Children.Add(r);
        b.Child = dp;
        return b;
    }

    private static Border MakePropRow(string label, UIElement editor, bool lastRow = false)
    {
        var border = new Border
        {
            BorderBrush = Hex("#EEF2F6"),
            BorderThickness = new Thickness(0, 0, 0, lastRow ? 0 : 1),
            Padding = new Thickness(10, 4, 10, 4),
            Background = Brushes.White
        };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var lbl = new TextBlock
        {
            Text = label,
            FontSize = 11.2,
            Foreground = Hex("#334155"),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(lbl, 0);
        g.Children.Add(lbl);

        Grid.SetColumn(editor, 2);
        g.Children.Add(editor);

        border.Child = g;
        return border;
    }

    private static UIElement MakeSliderSpinRow(Slider slider, NumericSpinner spin)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(slider, 0);
        Grid.SetColumn(spin.Root, 2);
        g.Children.Add(slider);
        g.Children.Add(spin.Root);
        return g;
    }

    private static TextBlock MakeInlineTag(string text, double left = 0, double right = 4) => new()
    {
        Text = text, FontSize = 10.8, Foreground = Hex("#64748B"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(left, 0, right, 0)
    };

    private static TextBlock MakeUnitTag(string text) => new()
    {
        Text = text, FontSize = 10.8, Foreground = Hex("#64748B"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0)
    };

    private static CheckBox MakeCheck(string text, double fontSize = 11, FontWeight? weight = null, Thickness? margin = null) => new()
    {
        Content = new TextBlock { Text = text },
        FontSize = fontSize,
        FontWeight = weight ?? FontWeights.Normal,
        Margin = margin ?? default,
        VerticalContentAlignment = VerticalAlignment.Center
    };

    private static Button MakeToolToggleButton(string text, string tooltip) => new()
    {
        Content = text, Padding = new Thickness(7, 2, 7, 2), FontSize = 11,
        Margin = new Thickness(0, 0, 3, 0), BorderThickness = new Thickness(1), Cursor = Cursors.Hand, ToolTip = tooltip
    };

    private static Button MakeMiniBtn(string text, Action onClick)
    {
        var b = new Button { Content = text, Padding = new Thickness(6, 1, 6, 1), FontSize = 10.5, Margin = new Thickness(0, 0, 4, 0), Cursor = Cursors.Hand };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static Border MakeToolSeparator() => new() { Width = 1, Height = 16, Background = Hex("#CBD5E1"), Margin = new Thickness(4, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Compact industrial NumericUpDown spinner with ▲/▼ step buttons and wheel support.</summary>
    private sealed class NumericSpinner
    {
        private readonly double _min, _max, _step;
        private readonly int _decimals;
        private readonly TextBox _box;
        private readonly Button _upBtn;
        private readonly Button _downBtn;
        public Border Root { get; }
        public event EventHandler? ValueChanged;

        public string Text { get => _box.Text; set => _box.Text = value; }
        public bool IsEnabled
        {
            get => Root.IsEnabled;
            set
            {
                Root.IsEnabled = value;
                Root.Background = value ? Brushes.White : Hex("#F1F5F9");
                Root.Opacity = value ? 1.0 : 0.62;
            }
        }

        public NumericSpinner(double min, double max, double step, int decimals, double width)
        {
            _min = min; _max = max; _step = step; _decimals = decimals;
            _box = new TextBox
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                FontSize = 11.2,
                FontFamily = new FontFamily("Consolas"),
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(2, 0, 2, 0)
            };
            _box.TextChanged += (_, _) => ValueChanged?.Invoke(this, EventArgs.Empty);
            _box.PreviewMouseWheel += (_, e) => { if (IsEnabled) { StepBy(e.Delta > 0 ? _step : -_step); e.Handled = true; } };

            static Button MakeStepBtn(string glyph, bool top) => new()
            {
                Content = glyph,
                FontSize = 6.2,
                Padding = new Thickness(0),
                BorderThickness = top ? new Thickness(1, 0, 0, 0.5) : new Thickness(1, 0.5, 0, 0),
                BorderBrush = Hex("#CBD5E1"),
                Background = Hex("#F3F5F8"),
                Foreground = Hex("#475569"),
                Focusable = false,
                Cursor = Cursors.Hand
            };
            _upBtn = MakeStepBtn("▲", true);
            _downBtn = MakeStepBtn("▼", false);
            _upBtn.Click += (_, _) => StepBy(_step);
            _downBtn.Click += (_, _) => StepBy(-_step);

            var spinGrid = new Grid { Width = 16 };
            spinGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            spinGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(_upBtn, 0); Grid.SetRow(_downBtn, 1);
            spinGrid.Children.Add(_upBtn); spinGrid.Children.Add(_downBtn);

            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_box, 0); Grid.SetColumn(spinGrid, 1);
            body.Children.Add(_box); body.Children.Add(spinGrid);

            Root = new Border
            {
                Width = width,
                Height = 24,
                Background = Brushes.White,
                BorderBrush = Hex("#B8C4D0"),
                BorderThickness = new Thickness(1),
                Child = body
            };
        }

        private void StepBy(double delta)
        {
            var cur = double.TryParse(_box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : _min;
            var next = Math.Clamp(Math.Round(cur + delta, Math.Max(0, _decimals + 2)), _min, _max);
            _box.Text = _decimals == 0
                ? ((int)Math.Round(next)).ToString(CultureInfo.InvariantCulture)
                : next.ToString("0." + new string('#', _decimals), CultureInfo.InvariantCulture);
        }
    }

    // =========================================================================
    // DATA HELPERS
    // =========================================================================
    private void RemapRegionListForRoiChange(List<MaskRect> list, MeasurementRoi oldRoi, MeasurementRoi newRoi)
    {
        if (list.Count == 0 || !IsRoiValid(oldRoi) || !IsRoiValid(newRoi)) return;
        var oL = Math.Min(oldRoi.X1, oldRoi.X2); var oT = Math.Min(oldRoi.Y1, oldRoi.Y2);
        var oW = Math.Abs(oldRoi.X2 - oldRoi.X1); var oH = Math.Abs(oldRoi.Y2 - oldRoi.Y1);
        var nL = Math.Min(newRoi.X1, newRoi.X2); var nT = Math.Min(newRoi.Y1, newRoi.Y2);
        var nW = Math.Abs(newRoi.X2 - newRoi.X1); var nH = Math.Abs(newRoi.Y2 - newRoi.Y1);
        var updated = new List<MaskRect>(list.Count);
        foreach (var m in list)
        {
            var nx1 = Math.Clamp((oL + m.X1 * oW - nL) / nW, 0.0, 1.0);
            var ny1 = Math.Clamp((oT + m.Y1 * oH - nT) / nH, 0.0, 1.0);
            var nx2 = Math.Clamp((oL + m.X2 * oW - nL) / nW, 0.0, 1.0);
            var ny2 = Math.Clamp((oT + m.Y2 * oH - nT) / nH, 0.0, 1.0);
            if (nx2 - nx1 >= 0.01 && ny2 - ny1 >= 0.01)
                updated.Add(new MaskRect { X1 = nx1, Y1 = ny1, X2 = nx2, Y2 = ny2 });
        }
        list.Clear();
        list.AddRange(updated);
    }

    private bool IsDxfTemplate() => string.Equals(_source.SourceKind, "dxf", StringComparison.OrdinalIgnoreCase);
    private static bool IsRoiValid(MeasurementRoi roi) =>
        double.IsFinite(roi.X1) && double.IsFinite(roi.Y1) && double.IsFinite(roi.X2) && double.IsFinite(roi.Y2) &&
        Math.Abs(roi.X2 - roi.X1) >= 16.0 && Math.Abs(roi.Y2 - roi.Y1) >= 16.0;

    private static MeasurementRoi CloneRoi(MeasurementRoi r) => new()
    {
        X1 = r.X1, Y1 = r.Y1, X2 = r.X2, Y2 = r.Y2, CenterX = r.CenterX, CenterY = r.CenterY,
        Radius = r.Radius, SearchWidth = r.SearchWidth, StartAngleDegrees = r.StartAngleDegrees, EndAngleDegrees = r.EndAngleDegrees
    };

    private static TemplateSettings CloneTemplate(TemplateSettings t) =>
        System.Text.Json.JsonSerializer.Deserialize<TemplateSettings>(
            System.Text.Json.JsonSerializer.Serialize(t, ProgramStorage.JsonOptions), ProgramStorage.JsonOptions)!;

    private static bool AreRoisEqual(MeasurementRoi a, MeasurementRoi b) =>
        Math.Abs(Math.Min(a.X1, a.X2) - Math.Min(b.X1, b.X2)) < 0.25 &&
        Math.Abs(Math.Max(a.X1, a.X2) - Math.Max(b.X1, b.X2)) < 0.25 &&
        Math.Abs(Math.Min(a.Y1, a.Y2) - Math.Min(b.Y1, b.Y2)) < 0.25 &&
        Math.Abs(Math.Max(a.Y1, a.Y2) - Math.Max(b.Y1, b.Y2)) < 0.25;

    private static BitmapSource? ResolveFullBitmap(BitmapSource? provided, string? path)
    {
        if (provided is { PixelWidth: > 0, PixelHeight: > 0 }) return provided;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(Path.GetFullPath(path), UriKind.Absolute);
            bmp.EndInit(); bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    private static MaskRect CloneMask(MaskRect m) => new()
    {
        X1 = Math.Clamp(Math.Min(m.X1, m.X2), 0.0, 1.0), Y1 = Math.Clamp(Math.Min(m.Y1, m.Y2), 0.0, 1.0),
        X2 = Math.Clamp(Math.Max(m.X1, m.X2), 0.0, 1.0), Y2 = Math.Clamp(Math.Max(m.Y1, m.Y2), 0.0, 1.0)
    };

    private static bool AreMaskListsEqual(IReadOnlyList<MaskRect> a, IReadOnlyList<MaskRect> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (Math.Abs(a[i].X1 - b[i].X1) > 1e-4 || Math.Abs(a[i].Y1 - b[i].Y1) > 1e-4 ||
                Math.Abs(a[i].X2 - b[i].X2) > 1e-4 || Math.Abs(a[i].Y2 - b[i].Y2) > 1e-4)
                return false;
        return true;
    }

    // =========================================================================
    // REFERENCE OPTICAL VIEWPORT (ROI + Ignore Masks + Live Feature Contours)
    // =========================================================================
    private sealed class TemplateVisualCanvas : FrameworkElement
    {
        private enum DragKind { None, Pan, NewRoi, MoveRoi, HandleTL, HandleT, HandleTR, HandleR, HandleBR, HandleB, HandleBL, HandleL, NewMask }

        private BitmapSource? _refImage;
        private readonly Func<MeasurementRoi> _getRoi;
        private readonly List<MaskRect> _masks;
        private readonly bool _isDxf;
        private readonly Action<MeasurementRoi> _onRoiChanging;
        private readonly Action<MeasurementRoi, MeasurementRoi> _onRoiCommitted;
        private readonly Action _onMasksChanged;
        private readonly Action<double> _onZoomChanged;

        private IReadOnlyList<List<ImagePoint>> _contours = [];
        private bool _showContours = true;
        private TemplateCanvasTool _tool = TemplateCanvasTool.Roi;

        private double _zoom = 1.0, _panX, _panY;
        private bool _hasFitted;
        private DragKind _dragKind = DragKind.None;
        private Point _dragStartScreen, _dragStartImg, _dragCurImg;
        private double _panStartX, _panStartY;
        private MeasurementRoi _roiBeforeDrag = new();

        public TemplateVisualCanvas(
            BitmapSource? refImage, Func<MeasurementRoi> getRoi, List<MaskRect> masks, bool isDxf,
            Action<MeasurementRoi> onRoiChanging, Action<MeasurementRoi, MeasurementRoi> onRoiCommitted,
            Action onMasksChanged, Action<double> onZoomChanged)
        {
            _refImage = refImage; _getRoi = getRoi; _masks = masks; _isDxf = isDxf;
            _onRoiChanging = onRoiChanging; _onRoiCommitted = onRoiCommitted;
            _onMasksChanged = onMasksChanged; _onZoomChanged = onZoomChanged;
            ClipToBounds = true; Focusable = true;
        }

        public void SetReferenceImage(BitmapSource? img) { _refImage = img; _contours = []; _hasFitted = false; InvalidateVisual(); }
        public void SetTool(TemplateCanvasTool tool) { _tool = tool; UpdateCursorForPoint(Mouse.GetPosition(this)); InvalidateVisual(); }
        public void SetShowContours(bool show) { _showContours = show; InvalidateVisual(); }
        public void SetPreviewContours(IReadOnlyList<List<ImagePoint>> contours) { _contours = contours; InvalidateVisual(); }

        public void FitToView()
        {
            var img = _refImage;
            if (img is null || ActualWidth < 20 || ActualHeight < 20) { _hasFitted = false; InvalidateVisual(); return; }
            const double pad = 16.0;
            _zoom = Math.Clamp(Math.Min(Math.Max(20.0, ActualWidth - pad * 2) / img.PixelWidth, Math.Max(20.0, ActualHeight - pad * 2) / img.PixelHeight), 0.1, 24.0);
            _panX = (ActualWidth - img.PixelWidth * _zoom) * 0.5;
            _panY = (ActualHeight - img.PixelHeight * _zoom) * 0.5;
            _hasFitted = true;
            _onZoomChanged(_zoom);
            InvalidateVisual();
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo) { base.OnRenderSizeChanged(sizeInfo); if (!_hasFitted || sizeInfo.PreviousSize.Width < 10) FitToView(); }
        private Point ImgToScreen(double ix, double iy) => new(_panX + ix * _zoom, _panY + iy * _zoom);
        private Point ScreenToImg(Point sp) => new((sp.X - _panX) / _zoom, (sp.Y - _panY) / _zoom);

        private Rect GetRoiScreenRect(MeasurementRoi roi) =>
            new(ImgToScreen(Math.Min(roi.X1, roi.X2), Math.Min(roi.Y1, roi.Y2)),
                ImgToScreen(Math.Max(roi.X1, roi.X2), Math.Max(roi.Y1, roi.Y2)));

        private DragKind HitTestRoi(Point screenPt)
        {
            var roi = _getRoi();
            if (!IsRoiValid(roi)) return DragKind.NewRoi;
            var r = GetRoiScreenRect(roi);
            const double tol = 8.5;
            bool Near(double x, double y) => Math.Abs(screenPt.X - x) <= tol && Math.Abs(screenPt.Y - y) <= tol;
            if (Near(r.Left, r.Top)) return DragKind.HandleTL;
            if (Near(r.Right, r.Top)) return DragKind.HandleTR;
            if (Near(r.Right, r.Bottom)) return DragKind.HandleBR;
            if (Near(r.Left, r.Bottom)) return DragKind.HandleBL;
            if (Near((r.Left + r.Right) * 0.5, r.Top)) return DragKind.HandleT;
            if (Near((r.Left + r.Right) * 0.5, r.Bottom)) return DragKind.HandleB;
            if (Near(r.Left, (r.Top + r.Bottom) * 0.5)) return DragKind.HandleL;
            if (Near(r.Right, (r.Top + r.Bottom) * 0.5)) return DragKind.HandleR;
            return r.Contains(screenPt) ? DragKind.MoveRoi : DragKind.NewRoi;
        }

        private void UpdateCursorForPoint(Point pt)
        {
            if (_tool == TemplateCanvasTool.Pan || _refImage is null || _isDxf) { Cursor = Cursors.Hand; return; }
            if (_tool == TemplateCanvasTool.Mask) { Cursor = Cursors.Cross; return; }
            Cursor = HitTestRoi(pt) switch
            {
                DragKind.HandleTL or DragKind.HandleBR => Cursors.SizeNWSE,
                DragKind.HandleTR or DragKind.HandleBL => Cursors.SizeNESW,
                DragKind.HandleT or DragKind.HandleB => Cursors.SizeNS,
                DragKind.HandleL or DragKind.HandleR => Cursors.SizeWE,
                DragKind.MoveRoi => Cursors.SizeAll,
                _ => Cursors.Cross
            };
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_refImage is null) return;
            var sp = e.GetPosition(this);
            var imgPt = ScreenToImg(sp);
            _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.18 : 1.0 / 1.18), 0.1, 24.0);
            _panX = sp.X - imgPt.X * _zoom;
            _panY = sp.Y - imgPt.Y * _zoom;
            _onZoomChanged(_zoom);
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            base.OnMouseDown(e);
            var sp = e.GetPosition(this);
            if (_refImage is null) return;

            if (e.ChangedButton == MouseButton.Middle)
            {
                if (e.ClickCount >= 2) { FitToView(); return; }
                _dragKind = DragKind.Pan; _dragStartScreen = sp; _panStartX = _panX; _panStartY = _panY;
                CaptureMouse(); Cursor = Cursors.SizeAll; e.Handled = true; return;
            }

            if (e.ChangedButton == MouseButton.Right && !_isDxf)
            {
                var roi = _getRoi();
                if (IsRoiValid(roi))
                {
                    var imgPt = ScreenToImg(sp);
                    var rL = Math.Min(roi.X1, roi.X2); var rT = Math.Min(roi.Y1, roi.Y2);
                    var rW = Math.Abs(roi.X2 - roi.X1); var rH = Math.Abs(roi.Y2 - roi.Y1);
                    var nx = (imgPt.X - rL) / rW; var ny = (imgPt.Y - rT) / rH;
                    for (var i = _masks.Count - 1; i >= 0; i--)
                    {
                        var m = _masks[i];
                        if (nx >= m.X1 && nx <= m.X2 && ny >= m.Y1 && ny <= m.Y2) { _masks.RemoveAt(i); _onMasksChanged(); e.Handled = true; return; }
                    }
                }
            }

            if (e.ChangedButton != MouseButton.Left) return;
            if (_tool == TemplateCanvasTool.Pan || _isDxf)
            {
                _dragKind = DragKind.Pan; _dragStartScreen = sp; _panStartX = _panX; _panStartY = _panY;
                CaptureMouse(); Cursor = Cursors.SizeAll; return;
            }

            _dragStartScreen = sp;
            _dragStartImg = ClampImgPoint(ScreenToImg(sp), _refImage);
            _dragCurImg = _dragStartImg;

            if (_tool == TemplateCanvasTool.Mask)
            {
                if (!IsRoiValid(_getRoi())) return;
                _dragKind = DragKind.NewMask; CaptureMouse(); InvalidateVisual(); return;
            }

            _roiBeforeDrag = CloneRoi(_getRoi());
            _dragKind = HitTestRoi(sp);
            CaptureMouse();
            InvalidateVisual();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var sp = e.GetPosition(this);
            if (_dragKind == DragKind.None) { UpdateCursorForPoint(sp); return; }
            var img = _refImage;
            if (img is null) return;

            if (_dragKind == DragKind.Pan) { _panX = _panStartX + (sp.X - _dragStartScreen.X); _panY = _panStartY + (sp.Y - _dragStartScreen.Y); InvalidateVisual(); return; }
            _dragCurImg = ClampImgPoint(ScreenToImg(sp), img);
            if (_dragKind == DragKind.NewMask) { InvalidateVisual(); return; }

            var maxW = img.PixelWidth - 1.0; var maxH = img.PixelHeight - 1.0;
            var rL = Math.Min(_roiBeforeDrag.X1, _roiBeforeDrag.X2); var rR = Math.Max(_roiBeforeDrag.X1, _roiBeforeDrag.X2);
            var rT = Math.Min(_roiBeforeDrag.Y1, _roiBeforeDrag.Y2); var rB = Math.Max(_roiBeforeDrag.Y1, _roiBeforeDrag.Y2);
            var dx = _dragCurImg.X - _dragStartImg.X; var dy = _dragCurImg.Y - _dragStartImg.Y;
            double nx1 = rL, ny1 = rT, nx2 = rR, ny2 = rB;
            switch (_dragKind)
            {
                case DragKind.NewRoi: nx1 = Math.Min(_dragStartImg.X, _dragCurImg.X); ny1 = Math.Min(_dragStartImg.Y, _dragCurImg.Y); nx2 = Math.Max(_dragStartImg.X, _dragCurImg.X); ny2 = Math.Max(_dragStartImg.Y, _dragCurImg.Y); break;
                case DragKind.MoveRoi: var w = rR - rL; var h = rB - rT; nx1 = Math.Clamp(rL + dx, 0, Math.Max(0, maxW - w)); ny1 = Math.Clamp(rT + dy, 0, Math.Max(0, maxH - h)); nx2 = nx1 + w; ny2 = ny1 + h; break;
                case DragKind.HandleTL: nx1 = Math.Clamp(rL + dx, 0, rR - 16); ny1 = Math.Clamp(rT + dy, 0, rB - 16); break;
                case DragKind.HandleT: ny1 = Math.Clamp(rT + dy, 0, rB - 16); break;
                case DragKind.HandleTR: nx2 = Math.Clamp(rR + dx, rL + 16, maxW); ny1 = Math.Clamp(rT + dy, 0, rB - 16); break;
                case DragKind.HandleR: nx2 = Math.Clamp(rR + dx, rL + 16, maxW); break;
                case DragKind.HandleBR: nx2 = Math.Clamp(rR + dx, rL + 16, maxW); ny2 = Math.Clamp(rB + dy, rT + 16, maxH); break;
                case DragKind.HandleB: ny2 = Math.Clamp(rB + dy, rT + 16, maxH); break;
                case DragKind.HandleBL: nx1 = Math.Clamp(rL + dx, 0, rR - 16); ny2 = Math.Clamp(rB + dy, rT + 16, maxH); break;
                case DragKind.HandleL: nx1 = Math.Clamp(rL + dx, 0, rR - 16); break;
            }
            var updated = CloneRoi(_roiBeforeDrag);
            updated.X1 = Math.Round(nx1, 1); updated.Y1 = Math.Round(ny1, 1); updated.X2 = Math.Round(nx2, 1); updated.Y2 = Math.Round(ny2, 1);
            _onRoiChanging(updated);
            InvalidateVisual();
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragKind == DragKind.None) return;
            var kind = _dragKind; _dragKind = DragKind.None; ReleaseMouseCapture();
            if (kind == DragKind.Pan) { UpdateCursorForPoint(e.GetPosition(this)); return; }

            if (kind == DragKind.NewMask)
            {
                var roi = _getRoi();
                if (IsRoiValid(roi))
                {
                    var rL = Math.Min(roi.X1, roi.X2); var rT = Math.Min(roi.Y1, roi.Y2);
                    var rW = Math.Abs(roi.X2 - roi.X1); var rH = Math.Abs(roi.Y2 - roi.Y1);
                    var x1 = Math.Clamp((Math.Min(_dragStartImg.X, _dragCurImg.X) - rL) / rW, 0.0, 1.0);
                    var y1 = Math.Clamp((Math.Min(_dragStartImg.Y, _dragCurImg.Y) - rT) / rH, 0.0, 1.0);
                    var x2 = Math.Clamp((Math.Max(_dragStartImg.X, _dragCurImg.X) - rL) / rW, 0.0, 1.0);
                    var y2 = Math.Clamp((Math.Max(_dragStartImg.Y, _dragCurImg.Y) - rT) / rH, 0.0, 1.0);
                    if (x2 - x1 >= 0.015 && y2 - y1 >= 0.015)
                    {
                        _masks.Add(new MaskRect { X1 = Math.Round(x1, 4), Y1 = Math.Round(y1, 4), X2 = Math.Round(x2, 4), Y2 = Math.Round(y2, 4) });
                        _onMasksChanged();
                    }
                }
                InvalidateVisual();
                return;
            }

            var curRoi = _getRoi();
            if (IsRoiValid(curRoi)) { if (!AreRoisEqual(_roiBeforeDrag, curRoi)) _onRoiCommitted(_roiBeforeDrag, curRoi); }
            else if (IsRoiValid(_roiBeforeDrag)) _onRoiChanging(_roiBeforeDrag);
            UpdateCursorForPoint(e.GetPosition(this));
            InvalidateVisual();
        }

        private static Point ClampImgPoint(Point p, BitmapSource img) => new(Math.Clamp(p.X, 0.0, img.PixelWidth - 1.0), Math.Clamp(p.Y, 0.0, img.PixelHeight - 1.0));

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            var w = ActualWidth; var h = ActualHeight;
            if (w < 4 || h < 4) return;
            dc.DrawRectangle(Hex("#14181F"), null, new Rect(0, 0, w, h));

            var img = _refImage;
            if (img is null)
            {
                if (_isDxf && _contours.Count > 0)
                {
                    var roiOff = _getRoi();
                    var rw = IsRoiValid(roiOff) ? Math.Abs(roiOff.X2 - roiOff.X1) : 400.0;
                    var rh = IsRoiValid(roiOff) ? Math.Abs(roiOff.Y2 - roiOff.Y1) : 300.0;
                    const double padOff = 28.0;
                    var scOff = Math.Min(Math.Max(20.0, w - padOff * 2) / Math.Max(1.0, rw), Math.Max(20.0, h - padOff * 2) / Math.Max(1.0, rh));
                    var dw = rw * scOff;
                    var dh = rh * scOff;
                    var ox = (w - dw) * 0.5;
                    var oy = (h - dh) * 0.5;
                    var stageRect = new Rect(ox - 12, oy - 12, dw + 24, dh + 24);
                    dc.DrawRectangle(Hex("#0F1722"), new Pen(Hex("#334E68"), 1.0), stageRect);
                    var haloPen = new Pen(new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)), 3.0) { LineJoin = PenLineJoin.Round };
                    var edgePen = new Pen(Hex("#24E66B"), 1.7) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                    haloPen.Freeze(); edgePen.Freeze();
                    var geo = new StreamGeometry();
                    using (var ctx = geo.Open())
                        foreach (var poly in _contours)
                        {
                            if (poly.Count < 2) continue;
                            ctx.BeginFigure(new Point(ox + poly[0].X * dw, oy + poly[0].Y * dh), false, false);
                            for (var k = 1; k < poly.Count; k++)
                                ctx.LineTo(new Point(ox + poly[k].X * dw, oy + poly[k].Y * dh), true, false);
                        }
                    geo.Freeze();
                    dc.DrawGeometry(null, haloPen, geo);
                    dc.DrawGeometry(null, edgePen, geo);
                    DrawCornerTag(dc, stageRect.Left, Math.Max(4, stageRect.Top - 20), L("DXF 离线模板轮廓", "DXF Offline Template"), Hex("#0369A1"));
                }
                return;
            }
            if (!_hasFitted)
            {
                const double pad = 16.0;
                _zoom = Math.Clamp(Math.Min(Math.Max(20.0, w - pad * 2) / img.PixelWidth, Math.Max(20.0, h - pad * 2) / img.PixelHeight), 0.1, 24.0);
                _panX = (w - img.PixelWidth * _zoom) * 0.5; _panY = (h - img.PixelHeight * _zoom) * 0.5;
                _hasFitted = true; _onZoomChanged(_zoom);
            }

            RenderOptions.SetBitmapScalingMode(this, _zoom >= 2.2 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
            var imgRect = new Rect(_panX, _panY, img.PixelWidth * _zoom, img.PixelHeight * _zoom);
            dc.DrawImage(img, imgRect);
            dc.DrawRectangle(null, new Pen(Hex("#334155"), 1.0), imgRect);

            var roi = _getRoi();
            if (IsRoiValid(roi))
            {
                var roiRect = GetRoiScreenRect(roi);
                var veil = new SolidColorBrush(Color.FromArgb(110, 8, 12, 18)); veil.Freeze();
                if (roiRect.Top > imgRect.Top) dc.DrawRectangle(veil, null, new Rect(imgRect.Left, imgRect.Top, imgRect.Width, Math.Max(0, roiRect.Top - imgRect.Top)));
                if (roiRect.Bottom < imgRect.Bottom) dc.DrawRectangle(veil, null, new Rect(imgRect.Left, roiRect.Bottom, imgRect.Width, Math.Max(0, imgRect.Bottom - roiRect.Bottom)));
                if (roiRect.Left > imgRect.Left) dc.DrawRectangle(veil, null, new Rect(imgRect.Left, roiRect.Top, Math.Max(0, roiRect.Left - imgRect.Left), roiRect.Height));
                if (roiRect.Right < imgRect.Right) dc.DrawRectangle(veil, null, new Rect(roiRect.Right, roiRect.Top, Math.Max(0, imgRect.Right - roiRect.Right), roiRect.Height));

                if (_showContours && _contours.Count > 0)
                    DrawNormalizedContours(dc, _contours, Math.Min(roi.X1, roi.X2), Math.Min(roi.Y1, roi.Y2), Math.Abs(roi.X2 - roi.X1), Math.Abs(roi.Y2 - roi.Y1));

                var maskFill = new SolidColorBrush(Color.FromArgb(72, 232, 48, 48)); maskFill.Freeze();
                var maskPen = new Pen(Hex("#FF5252"), 1.4) { DashStyle = new DashStyle([4, 3], 0) }; maskPen.Freeze();
                for (var i = 0; i < _masks.Count; i++)
                {
                    var m = _masks[i];
                    var mr = new Rect(roiRect.Left + m.X1 * roiRect.Width, roiRect.Top + m.Y1 * roiRect.Height, Math.Max(2, (m.X2 - m.X1) * roiRect.Width), Math.Max(2, (m.Y2 - m.Y1) * roiRect.Height));
                    dc.DrawRectangle(maskFill, maskPen, mr);
                    DrawCornerTag(dc, mr.Left + 2, mr.Top + 1, $"M{i + 1}", Hex("#B91C1C"));
                }

                if (_dragKind == DragKind.NewMask)
                {
                    var dragRect = Rect.Intersect(new Rect(ImgToScreen(Math.Min(_dragStartImg.X, _dragCurImg.X), Math.Min(_dragStartImg.Y, _dragCurImg.Y)), ImgToScreen(Math.Max(_dragStartImg.X, _dragCurImg.X), Math.Max(_dragStartImg.Y, _dragCurImg.Y))), roiRect);
                    if (!dragRect.IsEmpty && dragRect.Width > 1 && dragRect.Height > 1)
                        dc.DrawRectangle(maskFill, maskPen, dragRect);
                }

                var roiPen = new Pen(Hex("#38BDF8"), 1.8) { DashStyle = new DashStyle([6, 3], 0) }; roiPen.Freeze();
                dc.DrawRectangle(null, roiPen, roiRect);
                DrawCornerTag(dc, roiRect.Left, Math.Max(4, roiRect.Top - 20), L($"定位图样  {Math.Abs(roi.X2 - roi.X1):0}×{Math.Abs(roi.Y2 - roi.Y1):0}", $"ROI  {Math.Abs(roi.X2 - roi.X1):0}×{Math.Abs(roi.Y2 - roi.Y1):0}"), Hex("#0369A1"));

                if (_tool == TemplateCanvasTool.Roi && !_isDxf)
                {
                    var hp = new Pen(Hex("#0284C7"), 1.4); hp.Freeze();
                    foreach (var p in new[] { new Point(roiRect.Left, roiRect.Top), new Point((roiRect.Left + roiRect.Right) * 0.5, roiRect.Top), new Point(roiRect.Right, roiRect.Top), new Point(roiRect.Right, (roiRect.Top + roiRect.Bottom) * 0.5), new Point(roiRect.Right, roiRect.Bottom), new Point((roiRect.Left + roiRect.Right) * 0.5, roiRect.Bottom), new Point(roiRect.Left, roiRect.Bottom), new Point(roiRect.Left, (roiRect.Top + roiRect.Bottom) * 0.5) })
                        dc.DrawRectangle(Brushes.White, hp, new Rect(p.X - 4, p.Y - 4, 8, 8));
                }
            }
            else if (_dragKind == DragKind.NewRoi)
            {
                var pen = new Pen(Hex("#38BDF8"), 1.8) { DashStyle = DashStyles.Dash }; pen.Freeze();
                dc.DrawRectangle(null, pen, new Rect(ImgToScreen(Math.Min(_dragStartImg.X, _dragCurImg.X), Math.Min(_dragStartImg.Y, _dragCurImg.Y)), ImgToScreen(Math.Max(_dragStartImg.X, _dragCurImg.X), Math.Max(_dragStartImg.Y, _dragCurImg.Y))));
            }
            else
            {
                DrawCenteredPill(dc, w * 0.5, h - 26, L("拖动鼠标框选工件，或点击上方「自动框选」", "Drag to frame workpiece, or click Auto Frame"), new SolidColorBrush(Color.FromArgb(215, 15, 23, 42)), Hex("#38BDF8"), Brushes.White);
            }
        }

        private void DrawNormalizedContours(DrawingContext dc, IReadOnlyList<List<ImagePoint>> normContours, double rL, double rT, double rW, double rH)
        {
            var haloPen = new Pen(new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)), 2.8) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            var edgePen = new Pen(Hex("#24E66B"), 1.5) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            haloPen.Freeze(); edgePen.Freeze();
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
                foreach (var poly in normContours)
                {
                    if (poly.Count < 2) continue;
                    ctx.BeginFigure(ImgToScreen(rL + poly[0].X * rW, rT + poly[0].Y * rH), false, false);
                    for (var k = 1; k < poly.Count; k++) ctx.LineTo(ImgToScreen(rL + poly[k].X * rW, rT + poly[k].Y * rH), true, false);
                }
            geo.Freeze();
            dc.DrawGeometry(null, haloPen, geo); dc.DrawGeometry(null, edgePen, geo);
        }

        private static void DrawCornerTag(DrawingContext dc, double x, double y, string text, Brush bg)
        {
            var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 10.5, Brushes.White, 1.0);
            ft.SetFontWeight(FontWeights.SemiBold);
            dc.DrawRoundedRectangle(bg, null, new Rect(x, y, ft.Width + 10, ft.Height + 3), 2, 2);
            dc.DrawText(ft, new Point(x + 5, y + 1.5));
        }

        private static void DrawCenteredPill(DrawingContext dc, double cx, double cy, string text, Brush bg, Brush border, Brush fg)
        {
            var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 11, fg, 1.0);
            ft.SetFontWeight(FontWeights.SemiBold);
            var w = ft.Width + 16; var h = ft.Height + 6;
            var pen = new Pen(border, 1.2); pen.Freeze();
            dc.DrawRoundedRectangle(bg, pen, new Rect(cx - w * 0.5, cy - h * 0.5, w, h), 4, 4);
            dc.DrawText(ft, new Point(cx - ft.Width * 0.5, cy - ft.Height * 0.5));
        }
    }
}
