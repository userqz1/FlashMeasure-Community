using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.App.Controls;
using FlashMeasure.Core;
using Microsoft.Win32;

namespace FlashMeasure.App;

/// <summary>CAD (DXF) drawing overlay importer, 2-point alignment guide, fine nudge controls, and entity-to-measurement converter.</summary>
public sealed class CadImportWindow : Window
{
    private readonly int _imgW, _imgH;
    private readonly BitmapSource? _referenceImage;
    private readonly IReadOnlyList<MeasurementItem> _measuredItems;
    private readonly CalibrationSettings? _calibration;
    private readonly MeasurementEngine? _engine;
    private readonly string? _referenceImagePath;
    private readonly double? _calibratedPxPerUnit;
    private bool _standaloneDxfView;
    private bool _isAlignedToPhoto;
    private readonly RadioButton _viewDxfOnlyBtn = new() { Content = "DXF 图纸（独立）", GroupName = "CadPreviewMode", FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    private readonly RadioButton _viewOverlayBtn = new() { Content = "原图叠合（对齐结果）", GroupName = "CadPreviewMode", FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _previewModeHint = new() { FontSize = 10.5, Foreground = Hex("#475569"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBox _pathBox = new() { IsReadOnly = true, Height = 26 };
    private readonly TextBox _scaleBox = new() { Text = "1", Height = 25 };
    private readonly TextBox _offsetXBox = new() { Text = "0", Height = 25 };
    private readonly TextBox _offsetYBox = new() { Text = "0", Height = 25 };
    private readonly TextBox _rotBox = new() { Text = "0", Height = 25 };
    private readonly Button _autoAlignBtn = new() { Content = "按当前图像自动匹配对齐", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0), FontWeight = FontWeights.SemiBold };
    private readonly Button _calScaleBtn = new() { Content = "按标定比例", Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(6, 0, 0, 0) };
    private readonly CheckBox _flipYBox = new() { Content = "翻转 CAD Y 轴（标准 DXF Y 向上 → 图像 Y 向下）", IsChecked = true, FontSize = 11 };
    private readonly CheckBox _visibleBox = new() { Content = "在主画面叠加显示青色 CAD 图纸线框", IsChecked = true, FontSize = 11 };
    private readonly CheckBox _allowScaleSearchBox = new() { Content = "自动对齐允许微调比例（±30%）", IsChecked = true, FontSize = 11 };
    private readonly CheckBox _convertBox = new() { Content = "应用时将画面内的 DXF 直线/圆/圆弧自动生成测量要素（写入「CAD导入图层」）", IsChecked = false, FontSize = 11, FontWeight = FontWeights.SemiBold };
    private readonly CheckBox _trainTemplateBox = new() { Content = "将此 DXF 轮廓注册为定位模板（支持 360° 匹配 / 无实物离线建模）", IsChecked = false, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Hex("#0F5132"), Margin = new Thickness(0, 3, 0, 0) };
    private readonly TextBlock _infoText = new() { Text = "请选择 ASCII 格式的 .dxf 图纸文件。", FontSize = 11.5, Foreground = Hex("#1F3A5F"), TextWrapping = TextWrapping.Wrap };
    private readonly MeasurementCanvas _canvas = new();

    // 2-Point Alignment Guide & fine nudge controls
    private readonly ToggleButton _guideToggleBtn = new() { Content = "▸ 叠合指南（2 点自动对齐）", Padding = new Thickness(9, 3, 9, 3), FontSize = 11, FontWeight = FontWeights.SemiBold };
    private readonly Button _startGuideBtn = new() { Content = "启动 2 点叠合指南", Padding = new Thickness(10, 3, 10, 3), FontSize = 11, Margin = new Thickness(6, 0, 8, 0) };
    private readonly Canvas _stepIconCanvas = new() { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
    private readonly TextBlock _guideStatusText = new() { Text = "未启动：点击「启动 2 点叠合指南」或展开手动输入两点坐标", FontSize = 11, Foreground = Hex("#3A4552"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Border _guideDetailPanel = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(8, 6, 8, 6), Background = Hex("#F8FAFC"), BorderBrush = Hex("#C6D1DE"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2) };
    private readonly TextBox _cad1XBox = MakeCoordBox(), _cad1YBox = MakeCoordBox();
    private readonly TextBox _img1XBox = MakeCoordBox(), _img1YBox = MakeCoordBox();
    private readonly TextBox _cad2XBox = MakeCoordBox(), _cad2YBox = MakeCoordBox();
    private readonly TextBox _img2XBox = MakeCoordBox(), _img2YBox = MakeCoordBox();
    private readonly RadioButton _nudgeStep1 = new() { Content = "1px", IsChecked = true, GroupName = "CadNudgeStep", FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
    private readonly RadioButton _nudgeStep5 = new() { Content = "5px", GroupName = "CadNudgeStep", FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };

    private DxfDocument? _doc;
    private bool _suppressPreview;
    private bool _alignBusy;
    private int _guideStep; // 0 = idle, 1..4 = active guided click
    private ImagePoint? _guideCad1, _guideImg1, _guideCad2, _guideImg2;
    private ImagePoint? _guideCad1Disp, _guideCad2Disp;

    // IM-H3C Layer Filter & DXF Dimension/Tolerance Inspector
    private readonly HashSet<string> _excludedLayers = new(StringComparer.OrdinalIgnoreCase);
    private readonly StackPanel _layerListPanel = new();
    private readonly TextBlock _layerSummaryText = new() { FontSize = 10.2, Foreground = Hex("#64748B"), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _annoSummaryText = new() { FontSize = 10.2, Foreground = Hex("#64748B"), VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _applyTolBox = new() { Content = "生成要素时自动带入图纸尺寸与公差", IsChecked = true, FontSize = 10.8, Margin = new Thickness(8, 5, 8, 5) };
    private readonly ObservableCollection<AnnotationRow> _annoRows = [];
    private readonly DataGrid _annoGrid;

    private sealed record AnnotationRow(string Text, string KindLabel, string Tolerance, string Layer);

    public CadOverlaySettings Settings { get; private set; }
    public List<MeasurementItem> GeneratedItems { get; private set; } = [];
    public bool TrainTemplateRequested { get; private set; }
    public CadAutoAlignResult? LastAutoAlignResult { get; private set; }
    internal IReadOnlyList<DxfAnnotation> ParsedAnnotations => _doc?.Annotations ?? [];
    internal IReadOnlyList<DxfLayerInfo> ParsedLayers => _doc?.Layers ?? [];

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }
    private static TextBox MakeCoordBox() => new() { Width = 62, Height = 22, FontSize = 11, Padding = new Thickness(3, 1, 3, 1), VerticalContentAlignment = VerticalAlignment.Center };

    public CadImportWindow(
        CadOverlaySettings current,
        BitmapSource? referenceImage,
        int imageWidth,
        int imageHeight,
        IReadOnlyList<MeasurementItem>? measuredItems = null,
        CalibrationSettings? calibration = null,
        MeasurementEngine? engine = null,
        string? referenceImagePath = null,
        bool defaultTrainTemplate = false,
        string? initialDxfPath = null)
    {
        _imgW = Math.Max(1, imageWidth);
        _imgH = Math.Max(1, imageHeight);
        _referenceImage = referenceImage;
        _measuredItems = measuredItems ?? [];
        _calibration = calibration;
        _engine = engine;
        _referenceImagePath = referenceImagePath;
        _calibratedPxPerUnit = MeasurementEngine.TryComputeCalibratedPixelsPerUnit(calibration);
        Settings = JsonSerializer.Deserialize<CadOverlaySettings>(JsonSerializer.Serialize(current ?? new()))!;
        _isAlignedToPhoto = referenceImage is not null && Settings.Enabled && Settings.IsAligned;
        _standaloneDxfView = referenceImage is null || !_isAlignedToPhoto;
        foreach (var ex in Settings.ExcludedLayers ?? [])
            if (!string.IsNullOrWhiteSpace(ex)) _excludedLayers.Add(ex.Trim());

        var work = SystemParameters.WorkArea;
        Title = "CAD（DXF）图纸导入与叠加对齐";
        Width = Math.Min(1160, Math.Max(860, Math.Floor(work.Width * 0.94)));
        Height = Math.Min(768, Math.Max(580, Math.Floor(work.Height * 0.92)));
        MinWidth = Math.Min(860, Math.Floor(work.Width * 0.85));
        MinHeight = Math.Min(560, Math.Floor(work.Height * 0.82));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") };
        Content = outer;

        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(46, 155, 75), Color.FromRgb(35, 128, 59), 90),
            BorderBrush = Hex("#1D6830"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8, 14, 8),
            Child = new TextBlock { Text = "CAD（DXF）图纸导入、自动匹配对齐与模板建模", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White }
        };
        DockPanel.SetDock(topBar, Dock.Top);
        outer.Children.Add(topBar);

        var footer = new Border { Background = Hex("#DCE0E6"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 7, 12, 7) };
        var fDock = new DockPanel { LastChildFill = false };
        var clearBtn = new Button { Content = "清除 CAD 叠加", Padding = new Thickness(12, 5, 12, 5) };
        clearBtn.Click += (_, _) => { Settings = new CadOverlaySettings(); GeneratedItems = []; TrainTemplateRequested = false; DialogResult = true; };
        DockPanel.SetDock(clearBtn, Dock.Left);
        fDock.Children.Add(clearBtn);

        var btns = new StackPanel { Orientation = Orientation.Horizontal };
        var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0) };
        var ok = new Button { Content = "应用到当前程序", IsDefault = true, Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(16, 5, 16, 5) };
        ok.Click += (_, _) => { try { ApplyAndValidate(); DialogResult = true; } catch (Exception ex) { UiDialog.Show(this, ex.Message, "DXF 参数检查", MessageBoxButton.OK, MessageBoxImage.Warning); } };
        btns.Children.Add(cancel);
        btns.Children.Add(ok);
        DockPanel.SetDock(btns, Dock.Right);
        fDock.Children.Add(btns);
        footer.Child = fDock;
        DockPanel.SetDock(footer, Dock.Bottom);
        outer.Children.Add(footer);

        var body = new DockPanel { Margin = new Thickness(10, 8, 10, 8) };
        outer.Children.Add(body);

        var topCard = new Border { Background = Hex("#F5F7FA"), BorderBrush = Hex("#BCC4CF"), BorderThickness = new Thickness(1), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 6) };
        var stack = new StackPanel();
        var pathRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        pathRow.Children.Add(new TextBlock { Text = "DXF 文件：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0) });
        var browse = new Button { Content = "选择 .dxf 文件…", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0) };
        browse.Click += async (_, _) => await BrowseDxfAsync();
        var centerBtn = new Button { Content = "居中适配画面", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0) };
        centerBtn.Click += (_, _) => AutoFitCenter();
        _autoAlignBtn.Style = (Style)Application.Current.FindResource("PrimaryButton");
        _autoAlignBtn.Click += async (_, _) => await AutoAlignButton_ClickAsync();
        _calScaleBtn.Click += (_, _) => ApplyCalibratedScale();
        _calScaleBtn.Visibility = _calibratedPxPerUnit is not null ? Visibility.Visible : Visibility.Collapsed;
        if (_calibratedPxPerUnit is double calPx)
            _calScaleBtn.ToolTip = $"按当前相机标定比例（{calPx:0.###} px/{_calibration?.Unit ?? "mm"}）居中套图";

        DockPanel.SetDock(_autoAlignBtn, Dock.Right);
        pathRow.Children.Add(_autoAlignBtn);
        DockPanel.SetDock(_calScaleBtn, Dock.Right);
        pathRow.Children.Add(_calScaleBtn);
        DockPanel.SetDock(centerBtn, Dock.Right);
        pathRow.Children.Add(centerBtn);
        DockPanel.SetDock(browse, Dock.Right);
        pathRow.Children.Add(browse);
        pathRow.Children.Add(_pathBox);
        stack.Children.Add(pathRow);

        var grid = new Grid();
        for (var i = 0; i < 4; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        AddCell(grid, 0, "比例因子 (px / CAD单位)", _scaleBox);
        AddCell(grid, 1, "偏移 X (px)", _offsetXBox);
        AddCell(grid, 2, "偏移 Y (px)", _offsetYBox);
        AddCell(grid, 3, "旋转角 (°)", _rotBox);
        stack.Children.Add(grid);

        var optRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 4) };
        _flipYBox.Margin = new Thickness(0, 0, 14, 2);
        _visibleBox.Margin = new Thickness(0, 0, 14, 2);
        _allowScaleSearchBox.Margin = new Thickness(0, 0, 10, 2);
        _allowScaleSearchBox.IsChecked = _calibratedPxPerUnit is null;
        optRow.Children.Add(_flipYBox);
        optRow.Children.Add(_visibleBox);
        optRow.Children.Add(_allowScaleSearchBox);
        stack.Children.Add(optRow);
        stack.Children.Add(_convertBox);
        _trainTemplateBox.IsChecked = defaultTrainTemplate;
        stack.Children.Add(_trainTemplateBox);

        var infoBorder = new Border { Background = Hex("#EAF2FB"), BorderBrush = Hex("#9EC0E6"), BorderThickness = new Thickness(1), Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 5, 0, 0), Child = _infoText };
        stack.Children.Add(infoBorder);
        topCard.Child = stack;
        DockPanel.SetDock(topCard, Dock.Top);
        body.Children.Add(topCard);

        // Collapsible 2-Point Overlay Alignment Guide & Fine Nudge Strip right above preview canvas
        var guideStrip = BuildAlignmentGuideStrip();
        DockPanel.SetDock(guideStrip, Dock.Top);
        body.Children.Add(guideStrip);

        _canvas.ImageSource = _standaloneDxfView ? null : referenceImage;
        _canvas.SetVirtualCanvasSize(_imgW, _imgH);
        _canvas.RegionDrawn += Canvas_RegionDrawn;
        _canvas.RightClickCancelRequested += CancelGuide;

        var workspaceGrid = new Grid();
        workspaceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 360 });
        workspaceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        workspaceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(336) });

        var canvasDock = new DockPanel { LastChildFill = true };
        var previewBar = new Border
        {
            Background = Hex("#EFF3F8"),
            BorderBrush = Hex("#B8C4D0"),
            BorderThickness = new Thickness(1, 1, 1, 0),
            Padding = new Thickness(8, 4, 8, 4)
        };
        var pbDock = new DockPanel { LastChildFill = true };
        var modeCluster = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _viewDxfOnlyBtn.IsChecked = _standaloneDxfView;
        _viewOverlayBtn.IsChecked = !_standaloneDxfView;
        _viewOverlayBtn.IsEnabled = referenceImage is not null;
        if (referenceImage is null) _viewOverlayBtn.ToolTip = "当前未加载参考照片，仅支持独立查看 DXF 图纸";
        _viewDxfOnlyBtn.Checked += (_, _) => SetPreviewViewMode(standaloneDxf: true);
        _viewOverlayBtn.Checked += (_, _) => SetPreviewViewMode(standaloneDxf: false);
        modeCluster.Children.Add(_viewDxfOnlyBtn);
        modeCluster.Children.Add(_viewOverlayBtn);
        DockPanel.SetDock(modeCluster, Dock.Left);
        pbDock.Children.Add(modeCluster);
        var fitPreviewBtn = new Button { Content = "适应视图", Padding = new Thickness(7, 1, 7, 1), FontSize = 10.5, Margin = new Thickness(8, 0, 0, 0) };
        fitPreviewBtn.Click += (_, _) => _canvas.FitToView();
        DockPanel.SetDock(fitPreviewBtn, Dock.Right);
        pbDock.Children.Add(fitPreviewBtn);
        _previewModeHint.Margin = new Thickness(10, 0, 0, 0);
        pbDock.Children.Add(_previewModeHint);
        previewBar.Child = pbDock;
        DockPanel.SetDock(previewBar, Dock.Top);
        canvasDock.Children.Add(previewBar);

        var canvasBorder = new Border { Background = Hex("#0B0D10"), BorderBrush = Hex("#8F98A4"), BorderThickness = new Thickness(1), ClipToBounds = true, Child = _canvas };
        canvasDock.Children.Add(canvasBorder);
        Grid.SetColumn(canvasDock, 0);
        workspaceGrid.Children.Add(canvasDock);

        // Right industrial inspector: Layer Filter (top) + Parsed DXF Dimensions & Tolerances (bottom)
        var rightCard = new Border { Background = Brushes.White, BorderBrush = Hex("#B8C4D0"), BorderThickness = new Thickness(1) };
        var rightSplit = new Grid();
        rightSplit.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.44, GridUnitType.Star), MinHeight = 140 });
        rightSplit.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.56, GridUnitType.Star), MinHeight = 160 });

        // Top: Layer Filter
        var layerDock = new DockPanel { LastChildFill = true };
        var layerHdr = new Border { Background = Hex("#EEF2F6"), BorderBrush = Hex("#D5DDE6"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(8, 4, 6, 4) };
        DockPanel.SetDock(layerHdr, Dock.Top);
        var layerHdrDock = new DockPanel { LastChildFill = false };
        var layerHdrLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        layerHdrLeft.Children.Add(new TextBlock { Text = "图层过滤", FontSize = 11.2, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1E293B"), Margin = new Thickness(0, 0, 6, 0) });
        layerHdrLeft.Children.Add(_layerSummaryText);
        DockPanel.SetDock(layerHdrLeft, Dock.Left);
        layerHdrDock.Children.Add(layerHdrLeft);

        var layerHdrBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var autoLayerBtn = new Button { Content = "仅留轮廓", Padding = new Thickness(6, 1, 6, 1), FontSize = 10.2, Margin = new Thickness(0, 0, 4, 0), ToolTip = "自动屏蔽图框、标题栏、中心线、文字与标注层" };
        autoLayerBtn.Click += (_, _) => AutoFilterContourLayers(refitCenter: true);
        var allLayerBtn = new Button { Content = "全选", Padding = new Thickness(6, 1, 6, 1), FontSize = 10.2 };
        allLayerBtn.Click += (_, _) => SelectAllLayers();
        layerHdrBtns.Children.Add(autoLayerBtn);
        layerHdrBtns.Children.Add(allLayerBtn);
        DockPanel.SetDock(layerHdrBtns, Dock.Right);
        layerHdrDock.Children.Add(layerHdrBtns);
        layerHdr.Child = layerHdrDock;
        layerDock.Children.Add(layerHdr);

        var layerScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _layerListPanel };
        layerDock.Children.Add(layerScroll);
        Grid.SetRow(layerDock, 0);
        rightSplit.Children.Add(layerDock);

        // Bottom: Parsed DXF Dimensions & Tolerances
        var annoBorder = new Border { BorderBrush = Hex("#C5CED8"), BorderThickness = new Thickness(0, 1, 0, 0) };
        var annoDock = new DockPanel { LastChildFill = true };
        var annoHdr = new Border { Background = Hex("#EEF2F6"), BorderBrush = Hex("#D5DDE6"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(8, 4, 8, 4) };
        DockPanel.SetDock(annoHdr, Dock.Top);
        var annoHdrDock = new DockPanel { LastChildFill = false };
        var annoTitle = new TextBlock { Text = "图纸尺寸与公差标注", FontSize = 11.2, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1E293B"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(annoTitle, Dock.Left);
        annoHdrDock.Children.Add(annoTitle);
        DockPanel.SetDock(_annoSummaryText, Dock.Right);
        annoHdrDock.Children.Add(_annoSummaryText);
        annoHdr.Child = annoHdrDock;
        annoDock.Children.Add(annoHdr);

        var applyTolBar = new Border { Background = Hex("#FAFBFD"), BorderBrush = Hex("#E8EDF2"), BorderThickness = new Thickness(0, 0, 0, 1), Child = _applyTolBox };
        DockPanel.SetDock(applyTolBar, Dock.Top);
        annoDock.Children.Add(applyTolBar);

        _annoGrid = new DataGrid
        {
            ItemsSource = _annoRows,
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            CanUserReorderColumns = false,
            CanUserResizeRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            HorizontalGridLinesBrush = Hex("#E8EDF2"),
            Background = Brushes.White,
            RowBackground = Brushes.White,
            AlternatingRowBackground = Hex("#FAFBFD"),
            BorderThickness = new Thickness(0),
            RowHeight = 23,
            ColumnHeaderHeight = 24,
            FontSize = 10.8,
            FontFamily = new FontFamily("Consolas"),
            SelectionMode = DataGridSelectionMode.Single
        };
        _annoGrid.Columns.Add(new DataGridTextColumn { Header = "标注内容", Binding = new Binding(nameof(AnnotationRow.Text)), Width = new DataGridLength(148) });
        _annoGrid.Columns.Add(new DataGridTextColumn { Header = "类型", Binding = new Binding(nameof(AnnotationRow.KindLabel)), Width = new DataGridLength(44) });
        _annoGrid.Columns.Add(new DataGridTextColumn { Header = "公差", Binding = new Binding(nameof(AnnotationRow.Tolerance)), Width = new DataGridLength(80) });
        _annoGrid.Columns.Add(new DataGridTextColumn { Header = "图层", Binding = new Binding(nameof(AnnotationRow.Layer)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        annoDock.Children.Add(_annoGrid);
        annoBorder.Child = annoDock;
        Grid.SetRow(annoBorder, 1);
        rightSplit.Children.Add(annoBorder);

        rightCard.Child = rightSplit;
        Grid.SetColumn(rightCard, 2);
        workspaceGrid.Children.Add(rightCard);
        body.Children.Add(workspaceGrid);

        foreach (var tb in new[] { _scaleBox, _offsetXBox, _offsetYBox, _rotBox }) tb.TextChanged += (_, _) => UpdatePreview();
        _flipYBox.Checked += (_, _) => UpdatePreview();
        _flipYBox.Unchecked += (_, _) => UpdatePreview();
        _visibleBox.Checked += (_, _) => UpdatePreview();
        _visibleBox.Unchecked += (_, _) => UpdatePreview();

        _suppressPreview = true;
        _scaleBox.Text = (Settings.Scale > 0 ? Settings.Scale : (_calibratedPxPerUnit ?? 1.0)).ToString("0.####", CultureInfo.InvariantCulture);
        _offsetXBox.Text = Settings.OffsetX.ToString("0.##", CultureInfo.InvariantCulture);
        _offsetYBox.Text = Settings.OffsetY.ToString("0.##", CultureInfo.InvariantCulture);
        _rotBox.Text = Settings.RotationDegrees.ToString("0.##", CultureInfo.InvariantCulture);
        _flipYBox.IsChecked = Settings.FlipY;
        _visibleBox.IsChecked = Settings.Visible;
        _applyTolBox.IsChecked = Settings.ApplyParsedTolerances;
        _suppressPreview = false;

        DrawStepCrosshair(null, false);
        UpdateAutoAlignState();
        if (!string.IsNullOrWhiteSpace(initialDxfPath) && File.Exists(initialDxfPath))
            LoadDxf(initialDxfPath, true);
        else if (Settings.Enabled && File.Exists(Settings.DxfPath))
            LoadDxf(Settings.DxfPath, false);
        Loaded += (_, _) =>
        {
            if (_canvas.ImageSource is null && _canvas.CadShapes.Count > 0) _canvas.FitToView();
            if (!UiStrings.IsDefaultLanguage) WpfLocalizer.Apply(this);
        };
    }

    private Border BuildAlignmentGuideStrip()
    {
        var strip = new Border
        {
            Background = Hex("#EDF2F8"),
            BorderBrush = Hex("#B5C2D1"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 0, 0, 6)
        };
        var rootStack = new StackPanel();

        var bar = new DockPanel();

        // Left: toggle & start 2-point guide
        var leftCluster = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _guideToggleBtn.Checked += (_, _) => { _guideToggleBtn.Content = "▾ 叠合指南（2 点自动对齐）"; _guideDetailPanel.Visibility = Visibility.Visible; };
        _guideToggleBtn.Unchecked += (_, _) => { _guideToggleBtn.Content = "▸ 叠合指南（2 点自动对齐）"; _guideDetailPanel.Visibility = Visibility.Collapsed; };
        _startGuideBtn.Click += (_, _) => ToggleTwoPointGuide();
        leftCluster.Children.Add(_guideToggleBtn);
        leftCluster.Children.Add(_startGuideBtn);
        DockPanel.SetDock(leftCluster, Dock.Left);
        bar.Children.Add(leftCluster);

        // Right: quick fine-nudge toolbar (±1px / ±5px, ← ↑ ↓ →, ↺ -0.5° / ↻ +0.5°)
        var nudgeCluster = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        nudgeCluster.Children.Add(new TextBlock { Text = "微调：", FontSize = 10.5, Foreground = Hex("#4B5563"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 3, 0) });
        nudgeCluster.Children.Add(_nudgeStep1);
        nudgeCluster.Children.Add(_nudgeStep5);
        nudgeCluster.Children.Add(MakeNudgeButton("←", "向左平移 CAD 叠加", () => NudgeOffset(-CurrentNudgeStep(), 0)));
        nudgeCluster.Children.Add(MakeNudgeButton("↑", "向上平移 CAD 叠加", () => NudgeOffset(0, -CurrentNudgeStep())));
        nudgeCluster.Children.Add(MakeNudgeButton("↓", "向下平移 CAD 叠加", () => NudgeOffset(0, CurrentNudgeStep())));
        nudgeCluster.Children.Add(MakeNudgeButton("→", "向右平移 CAD 叠加", () => NudgeOffset(CurrentNudgeStep(), 0)));
        nudgeCluster.Children.Add(new Border { Width = 1, Height = 16, Background = Hex("#B9C3D0"), Margin = new Thickness(5, 0, 5, 0) });
        nudgeCluster.Children.Add(MakeNudgeButton("↺ -0.5°", "绕图纸中心逆时针旋转 0.5°", () => NudgeRotation(-0.5)));
        nudgeCluster.Children.Add(MakeNudgeButton("↻ +0.5°", "绕图纸中心顺时针旋转 0.5°", () => NudgeRotation(0.5)));
        DockPanel.SetDock(nudgeCluster, Dock.Right);
        bar.Children.Add(nudgeCluster);

        // Center: numbered yellow/green alignment crosshair + step status text
        var statusPanel = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(_stepIconCanvas, Dock.Left);
        statusPanel.Children.Add(_stepIconCanvas);
        statusPanel.Children.Add(_guideStatusText);
        bar.Children.Add(statusPanel);

        rootStack.Children.Add(bar);

        // Collapsible manual 2-point entry & step summary detail panel
        var detailGrid = new Grid();
        detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        detailGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detailGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var p1Cad = BuildPointPairEditor(1, isCad: true, "CAD 特征点 1", _cad1XBox, _cad1YBox);
        var p1Img = BuildPointPairEditor(2, isCad: false, "图像对应点 1", _img1XBox, _img1YBox);
        var p2Cad = BuildPointPairEditor(3, isCad: true, "CAD 特征点 2", _cad2XBox, _cad2YBox);
        var p2Img = BuildPointPairEditor(4, isCad: false, "图像对应点 2", _img2XBox, _img2YBox);

        Grid.SetRow(p1Cad, 0); Grid.SetColumn(p1Cad, 0); detailGrid.Children.Add(p1Cad);
        Grid.SetRow(p1Img, 0); Grid.SetColumn(p1Img, 1); detailGrid.Children.Add(p1Img);
        Grid.SetRow(p2Cad, 1); Grid.SetColumn(p2Cad, 0); detailGrid.Children.Add(p2Cad);
        Grid.SetRow(p2Img, 1); Grid.SetColumn(p2Img, 1); detailGrid.Children.Add(p2Img);

        var actionStack = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        var computeBtn = new Button { Content = "按 2 点计算对齐", Padding = new Thickness(10, 3, 10, 3), FontSize = 11, Margin = new Thickness(0, 0, 0, 4) };
        computeBtn.Click += (_, _) => ApplyManualTwoPointAlignment();
        var resetPtsBtn = new Button { Content = "清空点位", Padding = new Thickness(10, 2, 10, 2), FontSize = 10.5 };
        resetPtsBtn.Click += (_, _) => ResetGuidePoints();
        actionStack.Children.Add(computeBtn);
        actionStack.Children.Add(resetPtsBtn);
        Grid.SetRow(actionStack, 0);
        Grid.SetRowSpan(actionStack, 2);
        Grid.SetColumn(actionStack, 2);
        detailGrid.Children.Add(actionStack);

        _guideDetailPanel.Child = detailGrid;
        rootStack.Children.Add(_guideDetailPanel);

        strip.Child = rootStack;
        return strip;
    }

    private static StackPanel BuildPointPairEditor(int stepNumber, bool isCad, string label, TextBox xBox, TextBox yBox)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 10, 2) };
        var icon = new Canvas { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
        PaintCrosshairIcon(icon, stepNumber, isCad);
        row.Children.Add(icon);
        row.Children.Add(new TextBlock { Text = label, Width = 86, FontSize = 10.5, Foreground = Hex("#2F3A46"), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = "X:", FontSize = 10.5, Foreground = Hex("#5A6674"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 3, 0) });
        row.Children.Add(xBox);
        row.Children.Add(new TextBlock { Text = "Y:", FontSize = 10.5, Foreground = Hex("#5A6674"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 3, 0) });
        row.Children.Add(yBox);
        return row;
    }

    private static Button MakeNudgeButton(string text, string tooltip, Action onClick)
    {
        var b = new Button { Content = text, ToolTip = tooltip, Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(1, 0, 1, 0), FontSize = 11, MinWidth = 24 };
        b.Click += (_, _) => onClick();
        return b;
    }

    private double CurrentNudgeStep() => _nudgeStep5.IsChecked == true ? 5.0 : 1.0;

    private void DrawStepCrosshair(int? stepNumber, bool isCad)
    {
        _stepIconCanvas.Children.Clear();
        if (stepNumber is int n)
        {
            PaintCrosshairIcon(_stepIconCanvas, n, isCad);
            return;
        }
        // Neutral / completed icon
        PaintCrosshairIcon(_stepIconCanvas, null, isCad: false);
    }

    private static void PaintCrosshairIcon(Canvas canvas, int? number, bool isCad)
    {
        canvas.Children.Clear();
        var stroke = number is null
            ? Hex("#16A34A")
            : isCad ? Hex("#D97706") : Hex("#16A34A");
        var fill = number is null
            ? Hex("#DCFCE7")
            : isCad ? Hex("#FEF3C7") : Hex("#DCFCE7");

        var w = canvas.Width > 0 ? canvas.Width : 16;
        var h = canvas.Height > 0 ? canvas.Height : 16;
        var cx = w / 2.0;
        var cy = h / 2.0;

        var ring = new System.Windows.Shapes.Ellipse { Width = w - 2, Height = h - 2, Fill = fill, Stroke = stroke, StrokeThickness = 1.3 };
        Canvas.SetLeft(ring, 1);
        Canvas.SetTop(ring, 1);
        canvas.Children.Add(ring);

        canvas.Children.Add(new System.Windows.Shapes.Line { X1 = 0, Y1 = cy, X2 = 3.5, Y2 = cy, Stroke = stroke, StrokeThickness = 1.2 });
        canvas.Children.Add(new System.Windows.Shapes.Line { X1 = w - 3.5, Y1 = cy, X2 = w, Y2 = cy, Stroke = stroke, StrokeThickness = 1.2 });
        canvas.Children.Add(new System.Windows.Shapes.Line { X1 = cx, Y1 = 0, X2 = cx, Y2 = 3.5, Stroke = stroke, StrokeThickness = 1.2 });
        canvas.Children.Add(new System.Windows.Shapes.Line { X1 = cx, Y1 = h - 3.5, X2 = cx, Y2 = h, Stroke = stroke, StrokeThickness = 1.2 });

        var glyph = new TextBlock
        {
            Text = number?.ToString(CultureInfo.InvariantCulture) ?? "✓",
            FontSize = 9.5,
            FontWeight = FontWeights.Bold,
            Foreground = stroke,
            Width = w,
            TextAlignment = TextAlignment.Center
        };
        Canvas.SetLeft(glyph, 0);
        Canvas.SetTop(glyph, (h - 12.5) / 2.0);
        canvas.Children.Add(glyph);
    }

    private void ToggleTwoPointGuide()
    {
        if (_guideStep > 0)
        {
            CancelGuide();
            return;
        }
        if (_doc is null)
        {
            UiDialog.Show(this, "请先选择并加载一个有效的 .dxf 图纸文件。", "叠合指南", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_canvas.ImageSource is null)
        {
            _guideToggleBtn.IsChecked = true;
            _guideStatusText.Foreground = Hex("#9A5B00");
            _guideStatusText.Text = "当前无参考图像：可直接在下方手动输入 2 组 CAD/图像坐标并点击「按 2 点计算对齐」。";
            return;
        }

        ResetGuidePoints();
        _guideToggleBtn.IsChecked = true;
        _guideStep = 1;
        _startGuideBtn.Content = "取消指南";
        _canvas.DrawingTool = "point";
        UpdateGuideVisuals();
    }

    private void CancelGuide()
    {
        if (_guideStep == 0) return;
        _guideStep = 0;
        _startGuideBtn.Content = "启动 2 点叠合指南";
        _canvas.DrawingTool = "select";
        DrawStepCrosshair(null, false);
        _guideStatusText.Foreground = Hex("#4B5563");
        _guideStatusText.Text = "已退出 2 点叠合指南，可重新启动或手动微调偏移与角度。";
    }

    private void ResetGuidePoints()
    {
        _guideCad1 = _guideImg1 = _guideCad2 = _guideImg2 = null;
        _guideCad1Disp = _guideCad2Disp = null;
        _cad1XBox.Clear(); _cad1YBox.Clear();
        _img1XBox.Clear(); _img1YBox.Clear();
        _cad2XBox.Clear(); _cad2YBox.Clear();
        _img2XBox.Clear(); _img2YBox.Clear();
        _canvas.Overlays = [];
        if (_guideStep > 0)
        {
            _guideStep = 1;
            UpdateGuideVisuals();
        }
        else
        {
            DrawStepCrosshair(null, false);
            _guideStatusText.Foreground = Hex("#3A4552");
            _guideStatusText.Text = "点位已清空：点击「启动 2 点叠合指南」或输入坐标进行对齐";
        }
    }

    private void UpdateGuideVisuals()
    {
        var overlays = new List<CanvasOverlay>();
        if (_guideCad1Disp is { } c1)
            overlays.Add(new CanvasOverlay("cad-guide-1", "point", c1.X, c1.Y, c1.X, c1.Y, "① CAD-1", "WARN"));
        if (_guideImg1 is { } i1)
            overlays.Add(new CanvasOverlay("img-guide-1", "point", i1.X, i1.Y, i1.X, i1.Y, "② 图-1", "OK"));
        if (_guideCad2Disp is { } c2)
            overlays.Add(new CanvasOverlay("cad-guide-2", "point", c2.X, c2.Y, c2.X, c2.Y, "③ CAD-2", "WARN"));
        if (_guideImg2 is { } i2)
            overlays.Add(new CanvasOverlay("img-guide-2", "point", i2.X, i2.Y, i2.X, i2.Y, "④ 图-2", "OK"));
        _canvas.Overlays = overlays;

        switch (_guideStep)
        {
            case 1:
                DrawStepCrosshair(1, isCad: true);
                _guideStatusText.Foreground = Hex("#B45309");
                _guideStatusText.Text = "步骤 1/4：在画面上点选 CAD 特征点 1（自动吸附线端/圆心）";
                break;
            case 2:
                DrawStepCrosshair(2, isCad: false);
                _guideStatusText.Foreground = Hex("#15803D");
                _guideStatusText.Text = "步骤 2/4：在图像上点选与 CAD 点 1 对应的工件特征点 1";
                break;
            case 3:
                DrawStepCrosshair(3, isCad: true);
                _guideStatusText.Foreground = Hex("#B45309");
                _guideStatusText.Text = "步骤 3/4：在画面上点选 CAD 特征点 2（建议远离点 1）";
                break;
            case 4:
                DrawStepCrosshair(4, isCad: false);
                _guideStatusText.Foreground = Hex("#15803D");
                _guideStatusText.Text = "步骤 4/4：在图像上点选与 CAD 点 2 对应的工件特征点 2";
                break;
        }
    }

    private void Canvas_RegionDrawn(string kind, double x1, double y1, double x2, double y2)
    {
        if (kind != "point" || _guideStep is < 1 or > 4) return;
        var current = TryReadSettings();
        if (current is null || _doc is null) return;

        if (_guideStep == 1)
        {
            var (cadPt, dispPt) = PickCadPointFromClick(x1, y1, current);
            _guideCad1 = cadPt;
            _guideCad1Disp = dispPt;
            SetCoordBoxes(_cad1XBox, _cad1YBox, cadPt);
            _guideStep = 2;
            UpdateGuideVisuals();
        }
        else if (_guideStep == 2)
        {
            var imgPt = SnapMeasuredFeaturePoint(x1, y1);
            _guideImg1 = imgPt;
            SetCoordBoxes(_img1XBox, _img1YBox, imgPt);
            _guideStep = 3;
            UpdateGuideVisuals();
        }
        else if (_guideStep == 3)
        {
            var (cadPt, dispPt) = PickCadPointFromClick(x1, y1, current);
            _guideCad2 = cadPt;
            _guideCad2Disp = dispPt;
            SetCoordBoxes(_cad2XBox, _cad2YBox, cadPt);
            _guideStep = 4;
            UpdateGuideVisuals();
        }
        else if (_guideStep == 4)
        {
            var imgPt = SnapMeasuredFeaturePoint(x1, y1);
            _guideImg2 = imgPt;
            SetCoordBoxes(_img2XBox, _img2YBox, imgPt);
            _guideStep = 0;
            _startGuideBtn.Content = "启动 2 点叠合指南";
            _canvas.DrawingTool = "select";

            try
            {
                ApplyTwoPointAlignment(_guideCad1!, _guideImg1!, _guideCad2!, _guideImg2!);
            }
            catch (Exception ex)
            {
                DrawStepCrosshair(1, isCad: true);
                _guideStatusText.Foreground = Hex("#B91C1C");
                _guideStatusText.Text = "对齐失败：" + ex.Message;
            }
        }
    }

    private (ImagePoint CadPt, ImagePoint DisplayImgPt) PickCadPointFromClick(double clickImgX, double clickImgY, CadOverlaySettings current)
    {
        if (_doc is not null)
        {
            const double snapRadiusPx = 14.0;
            var bestDist = snapRadiusPx;
            ImagePoint? bestCad = null;
            ImagePoint? bestDisp = null;

            void TryCandidate(double cx, double cy)
            {
                var mapped = DxfImporter.TransformPoint(cx, cy, current);
                var d = Dist(mapped.X - clickImgX, mapped.Y - clickImgY);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestCad = new ImagePoint(cx, cy);
                    bestDisp = mapped;
                }
            }

            foreach (var e in _doc.Entities)
            {
                if (e.Kind == "line")
                {
                    TryCandidate(e.X1, e.Y1);
                    TryCandidate(e.X2, e.Y2);
                    TryCandidate((e.X1 + e.X2) / 2.0, (e.Y1 + e.Y2) / 2.0);
                }
                else if (e.Kind == "circle")
                {
                    TryCandidate(e.X1, e.Y1);
                }
                else if (e.Kind == "arc")
                {
                    TryCandidate(e.X1, e.Y1);
                    var sRad = e.StartAngleDeg * Math.PI / 180.0;
                    var eRad = e.EndAngleDeg * Math.PI / 180.0;
                    TryCandidate(e.X1 + e.Radius * Math.Cos(sRad), e.Y1 + e.Radius * Math.Sin(sRad));
                    TryCandidate(e.X1 + e.Radius * Math.Cos(eRad), e.Y1 + e.Radius * Math.Sin(eRad));
                }
                else
                {
                    foreach (var v in e.Vertices) TryCandidate(v.X, v.Y);
                }
            }

            if (bestCad is not null && bestDisp is not null)
                return (bestCad, bestDisp);
        }

        var raw = InverseTransformPoint(clickImgX, clickImgY, current);
        return (raw, new ImagePoint(clickImgX, clickImgY));
    }

    private ImagePoint SnapMeasuredFeaturePoint(double clickImgX, double clickImgY)
    {
        const double snapRadiusPx = 10.0;
        var bestDist = snapRadiusPx;
        ImagePoint? best = null;
        foreach (var item in _measuredItems)
        {
            if (MeasurementCatalog.IsCircleKind(item.Kind) || MeasurementCatalog.IsArcKind(item.Kind))
            {
                var d = Dist(item.Roi.CenterX - clickImgX, item.Roi.CenterY - clickImgY);
                if (d < bestDist) { bestDist = d; best = new ImagePoint(item.Roi.CenterX, item.Roi.CenterY); }
            }
            else if (item.Kind == MeasurementKind.Point)
            {
                var px = (item.Roi.X1 + item.Roi.X2) / 2.0;
                var py = (item.Roi.Y1 + item.Roi.Y2) / 2.0;
                var d = Dist(px - clickImgX, py - clickImgY);
                if (d < bestDist) { bestDist = d; best = new ImagePoint(px, py); }
            }
        }
        return best ?? new ImagePoint(clickImgX, clickImgY);
    }

    private static double Dist(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);

    private static ImagePoint InverseTransformPoint(double imgX, double imgY, CadOverlaySettings s)
    {
        var scale = double.IsFinite(s.Scale) && s.Scale > 0 ? s.Scale : 1.0;
        var dx = (imgX - s.OffsetX) / scale;
        var dy = (imgY - s.OffsetY) / scale;
        var rad = s.RotationDegrees * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        var cx = dx * cos + dy * sin;
        var sy = -dx * sin + dy * cos;
        var cy = s.FlipY ? -sy : sy;
        return new ImagePoint(cx, cy);
    }

    private void ApplyManualTwoPointAlignment()
    {
        try
        {
            if (_doc is null) throw new InvalidOperationException("请先选择并加载 .dxf 图纸文件。");
            var cad1 = ParseCoordBoxes(_cad1XBox, _cad1YBox, "CAD 特征点 1");
            var img1 = ParseCoordBoxes(_img1XBox, _img1YBox, "图像对应点 1");
            var cad2 = ParseCoordBoxes(_cad2XBox, _cad2YBox, "CAD 特征点 2");
            var img2 = ParseCoordBoxes(_img2XBox, _img2YBox, "图像对应点 2");
            ApplyTwoPointAlignment(cad1, img1, cad2, img2);
        }
        catch (Exception ex)
        {
            UiDialog.Show(this, ex.Message, "2 点叠合对齐", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ApplyTwoPointAlignment(ImagePoint cad1, ImagePoint img1, ImagePoint cad2, ImagePoint img2)
    {
        var flipY = _flipYBox.IsChecked == true;
        var u1x = cad1.X; var u1y = flipY ? -cad1.Y : cad1.Y;
        var u2x = cad2.X; var u2y = flipY ? -cad2.Y : cad2.Y;

        var dux = u2x - u1x;
        var duy = u2y - u1y;
        var dix = img2.X - img1.X;
        var diy = img2.Y - img1.Y;
        var lenU = Dist(dux, duy);
        var lenI = Dist(dix, diy);
        if (lenU < 1e-9 || lenI < 1e-6)
            throw new InvalidOperationException("所选两个特征点距离过近，无法求解比例与旋转，请重新选择间距更大的两点。");

        var scale = lenI / lenU;
        var rad = Math.Atan2(diy, dix) - Math.Atan2(duy, dux);
        var rotDeg = rad * 180.0 / Math.PI;
        while (rotDeg > 180.0) rotDeg -= 360.0;
        while (rotDeg <= -180.0) rotDeg += 360.0;

        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        var ox = img1.X - (u1x * cos - u1y * sin) * scale;
        var oy = img1.Y - (u1x * sin + u1y * cos) * scale;

        SetTransformBoxes(scale, ox, oy, rotDeg);
        _isAlignedToPhoto = _referenceImage is not null;
        if (_isAlignedToPhoto && _standaloneDxfView) SwitchPreviewModeUi(standaloneDxf: false);
        UpdatePreview();

        _canvas.Overlays =
        [
            new CanvasOverlay("aligned-p1", "point", img1.X, img1.Y, img1.X, img1.Y, "✓ 对齐点 1", "OK"),
            new CanvasOverlay("aligned-p2", "point", img2.X, img2.Y, img2.X, img2.Y, "✓ 对齐点 2", "OK")
        ];
        DrawStepCrosshair(null, false);
        _guideStatusText.Foreground = Hex("#14704E");
        _guideStatusText.Text = $"完成：比例 {scale:0.####} · 旋转 {rotDeg:0.##}° · 偏移 ({ox:0.#}, {oy:0.#}) px";
    }

    internal void ApplyTwoPointAlignmentForVerification(double cad1X, double cad1Y, double img1X, double img1Y, double cad2X, double cad2Y, double img2X, double img2Y)
    {
        var c1 = new ImagePoint(cad1X, cad1Y);
        var i1 = new ImagePoint(img1X, img1Y);
        var c2 = new ImagePoint(cad2X, cad2Y);
        var i2 = new ImagePoint(img2X, img2Y);
        SetCoordBoxes(_cad1XBox, _cad1YBox, c1);
        SetCoordBoxes(_img1XBox, _img1YBox, i1);
        SetCoordBoxes(_cad2XBox, _cad2YBox, c2);
        SetCoordBoxes(_img2XBox, _img2YBox, i2);
        ApplyTwoPointAlignment(c1, i1, c2, i2);
    }

    private void NudgeOffset(double dx, double dy)
    {
        if (!double.TryParse(_offsetXBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var ox) || !double.IsFinite(ox)) ox = 0;
        if (!double.TryParse(_offsetYBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var oy) || !double.IsFinite(oy)) oy = 0;
        _suppressPreview = true;
        _offsetXBox.Text = (ox + dx).ToString("0.##", CultureInfo.InvariantCulture);
        _offsetYBox.Text = (oy + dy).ToString("0.##", CultureInfo.InvariantCulture);
        _suppressPreview = false;
        if (_referenceImage is not null)
        {
            _isAlignedToPhoto = true;
            if (_standaloneDxfView) SwitchPreviewModeUi(standaloneDxf: false);
        }
        UpdatePreview();
    }

    private void NudgeRotation(double deltaDeg)
    {
        if (!double.TryParse(_scaleBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var sc) || !double.IsFinite(sc) || sc <= 0) sc = 1.0;
        if (!double.TryParse(_offsetXBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var ox) || !double.IsFinite(ox)) ox = 0;
        if (!double.TryParse(_offsetYBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var oy) || !double.IsFinite(oy)) oy = 0;
        if (!double.TryParse(_rotBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var rot) || !double.IsFinite(rot)) rot = 0;

        var pivot = new ImagePoint(_imgW / 2.0, _imgH / 2.0);
        if (_doc is not null)
        {
            var cur = new CadOverlaySettings { Scale = sc, OffsetX = ox, OffsetY = oy, RotationDegrees = rot, FlipY = _flipYBox.IsChecked == true, ExcludedLayers = [.. _excludedLayers] };
            var (minX, minY, maxX, maxY) = DxfImporter.ComputeFilteredBounds(_doc, _excludedLayers);
            pivot = DxfImporter.TransformPoint((minX + maxX) / 2.0, (minY + maxY) / 2.0, cur);
        }

        var dRad = deltaDeg * Math.PI / 180.0;
        var cos = Math.Cos(dRad);
        var sin = Math.Sin(dRad);
        var newOx = (ox - pivot.X) * cos - (oy - pivot.Y) * sin + pivot.X;
        var newOy = (ox - pivot.X) * sin + (oy - pivot.Y) * cos + pivot.Y;
        var newRot = rot + deltaDeg;
        while (newRot > 180.0) newRot -= 360.0;
        while (newRot <= -180.0) newRot += 360.0;

        SetTransformBoxes(sc, newOx, newOy, newRot);
        if (_referenceImage is not null)
        {
            _isAlignedToPhoto = true;
            if (_standaloneDxfView) SwitchPreviewModeUi(standaloneDxf: false);
        }
        UpdatePreview();
    }

    private void SetTransformBoxes(double scale, double offsetX, double offsetY, double rotDeg)
    {
        _suppressPreview = true;
        _scaleBox.Text = scale.ToString("0.####", CultureInfo.InvariantCulture);
        _offsetXBox.Text = offsetX.ToString("0.##", CultureInfo.InvariantCulture);
        _offsetYBox.Text = offsetY.ToString("0.##", CultureInfo.InvariantCulture);
        _rotBox.Text = rotDeg.ToString("0.##", CultureInfo.InvariantCulture);
        _suppressPreview = false;
    }

    private static void SetCoordBoxes(TextBox xBox, TextBox yBox, ImagePoint p)
    {
        xBox.Text = p.X.ToString("0.##", CultureInfo.InvariantCulture);
        yBox.Text = p.Y.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private static ImagePoint ParseCoordBoxes(TextBox xBox, TextBox yBox, string label)
    {
        if (!double.TryParse(xBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
            !double.TryParse(yBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
            !double.IsFinite(x) || !double.IsFinite(y))
            throw new FormatException($"请填写有效的「{label}」X、Y 坐标。");
        return new ImagePoint(x, y);
    }

    private static void AddCell(Grid g, int col, string label, TextBox box)
    {
        var p = new StackPanel { Margin = new Thickness(col == 0 ? 0 : 4, 0, col == 3 ? 0 : 4, 0) };
        p.Children.Add(new TextBlock { Text = label, FontSize = 10.5, Foreground = Hex("#3A4552"), Margin = new Thickness(0, 0, 0, 2) });
        p.Children.Add(box);
        Grid.SetColumn(p, col);
        g.Children.Add(p);
    }

    private async Task BrowseDxfAsync()
    {
        var d = new OpenFileDialog { Title = "选择 CAD DXF 图纸", Filter = "DXF 图纸|*.dxf|所有文件|*.*" };
        if (d.ShowDialog(this) == true) await LoadDxfAsync(d.FileName, true);
    }

    public async Task LoadDxfAsync(string path, bool autoFit)
    {
        try
        {
            if (_engine is not null)
                _doc = await _engine.LoadDxfDocumentAsync(path);
            else
                _doc = DxfImporter.Parse(path);
            ApplyLoadedDocument(autoFit);
        }
        catch (Exception ex)
        {
            _doc = null;
            _infoText.Foreground = Hex("#B91C1C");
            _infoText.Text = "DXF 解析失败：" + ex.Message;
            _canvas.CadShapes = [];
            UpdateAutoAlignState();
        }
    }

    public void LoadDxf(string path, bool autoFit)
    {
        if (_engine is not null && DxfImporter.ContainsAdvancedDxfEntities(path))
        {
            _ = LoadDxfAsync(path, autoFit);
            return;
        }
        try
        {
            _doc = DxfImporter.Parse(path);
            ApplyLoadedDocument(autoFit);
        }
        catch (Exception ex)
        {
            if (_engine is not null)
            {
                _ = LoadDxfAsync(path, autoFit);
                return;
            }
            _doc = null;
            _infoText.Foreground = Hex("#B91C1C");
            _infoText.Text = "DXF 解析失败：" + ex.Message;
            _canvas.CadShapes = [];
            UpdateAutoAlignState();
        }
    }

    private void ApplyLoadedDocument(bool autoFit)
    {
        if (_doc is null) return;
        _pathBox.Text = _doc.FilePath;
        if (autoFit)
        {
            _excludedLayers.Clear();
            foreach (var sug in DxfImporter.GetSuggestedExcludedLayers(_doc))
                _excludedLayers.Add(sug);
        }
        RebuildLayerAndAnnotationInspector();
        UpdateDocumentInfoText();
        if (autoFit)
        {
            _isAlignedToPhoto = false;
            SwitchPreviewModeUi(standaloneDxf: true);
            if (_calibratedPxPerUnit is double calScale && TryFitsCalibratedScale(calScale))
                ApplyCalibratedScale(markAligned: false);
            else
                AutoFitCenter();
        }
        else
        {
            UpdatePreview();
        }
        UpdateAutoAlignState();
        if (_canvas.ImageSource is null) _canvas.FitToView();
    }

    private void UpdateDocumentInfoText()
    {
        if (_doc is null) return;
        _infoText.Foreground = Hex("#14704E");
        var activeCount = _doc.Entities.Count(e => !DxfImporter.IsLayerExcluded(e.Layer, _excludedLayers));
        var (minX, minY, maxX, maxY) = DxfImporter.ComputeFilteredBounds(_doc, _excludedLayers);
        var calNote = _calibratedPxPerUnit is double cpx ? $" · 标定 {cpx:0.###} px/{_calibration?.Unit ?? "mm"}" : "";
        var filterNote = _excludedLayers.Count > 0 ? $"（启用 {activeCount}/{_doc.Entities.Count} 实体，已屏蔽 {_excludedLayers.Count} 个非轮廓层）" : $"（共 {_doc.Entities.Count} 实体）";
        var annoNote = _doc.Annotations.Count > 0 ? $" · {_doc.Annotations.Count} 条标注/{_doc.ToleranceAnnotationCount} 条公差" : "";
        _infoText.Text = $"已解析 DXF{filterNote}{annoNote}，有效范围 [{minX:0.##}, {minY:0.##}]～[{maxX:0.##}, {maxY:0.##}]{calNote}";
    }

    private void RebuildLayerAndAnnotationInspector()
    {
        _layerListPanel.Children.Clear();
        _annoRows.Clear();
        if (_doc is null)
        {
            _layerSummaryText.Text = "";
            _annoSummaryText.Text = "";
            return;
        }

        var activeLayers = 0;
        foreach (var layer in _doc.Layers)
        {
            var isChecked = !_excludedLayers.Contains(layer.Name);
            if (isChecked) activeLayers++;

            var row = new Border
            {
                BorderBrush = Hex("#EEF2F6"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 3, 8, 3),
                Background = isChecked ? Brushes.White : Hex("#FAFBFD")
            };
            var dp = new DockPanel { LastChildFill = true };
            var metaText = layer.AnnotationCount > 0
                ? $"{layer.EntityCount} 线 · {layer.AnnotationCount} 标"
                : $"{layer.EntityCount} 实体";
            if (layer.SuggestedExcluded) metaText = "非轮廓 · " + metaText;
            var countLbl = new TextBlock
            {
                Text = metaText,
                FontSize = 10,
                Foreground = layer.SuggestedExcluded ? Hex("#9A3412") : Hex("#64748B"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            };
            DockPanel.SetDock(countLbl, Dock.Right);
            dp.Children.Add(countLbl);

            var cb = new CheckBox
            {
                Content = new TextBlock { Text = layer.Name, FontFamily = new FontFamily("Consolas"), FontSize = 10.8, Foreground = isChecked ? Hex("#1E293B") : Hex("#94A3B8") },
                IsChecked = isChecked,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            var layerName = layer.Name;
            cb.Checked += (_, _) => { _excludedLayers.Remove(layerName); OnLayerFilterChanged(); };
            cb.Unchecked += (_, _) => { _excludedLayers.Add(layerName); OnLayerFilterChanged(); };
            dp.Children.Add(cb);
            row.Child = dp;
            _layerListPanel.Children.Add(row);
        }
        _layerSummaryText.Text = $"{activeLayers}/{_doc.Layers.Count}";

        foreach (var a in _doc.Annotations)
        {
            var kindLbl = a.FeatureHint switch
            {
                "diameter" => "直径",
                "radius" => "半径",
                "linear" => "线性",
                "angle" => "角度",
                "general_tol" => "通公差",
                _ => "文字"
            };
            _annoRows.Add(new AnnotationRow(a.CleanText, kindLbl, a.ToleranceDisplay, a.Layer));
        }
        _annoSummaryText.Text = _doc.Annotations.Count == 0
            ? "无标注"
            : $"{_doc.Annotations.Count} 条 · {_doc.ToleranceAnnotationCount} 含公差";
    }

    private void OnLayerFilterChanged()
    {
        if (_doc is null) return;
        RebuildLayerAndAnnotationInspector();
        UpdateDocumentInfoText();
        UpdatePreview();
    }

    public void AutoFilterContourLayers(bool refitCenter = false)
    {
        if (_doc is null) return;
        _excludedLayers.Clear();
        foreach (var sug in DxfImporter.GetSuggestedExcludedLayers(_doc))
            _excludedLayers.Add(sug);
        RebuildLayerAndAnnotationInspector();
        UpdateDocumentInfoText();
        if (refitCenter) AutoFitCenter();
        else UpdatePreview();
    }

    private void SelectAllLayers()
    {
        if (_doc is null) return;
        _excludedLayers.Clear();
        OnLayerFilterChanged();
    }

    internal void AutoFilterContourLayersForVerification(bool refitCenter = true) => AutoFilterContourLayers(refitCenter);

    internal void SetExcludedLayersForVerification(IEnumerable<string> excluded)
    {
        _excludedLayers.Clear();
        foreach (var l in excluded)
            if (!string.IsNullOrWhiteSpace(l)) _excludedLayers.Add(l.Trim());
        if (_doc is not null) OnLayerFilterChanged();
    }

    private bool TryFitsCalibratedScale(double calScale)
    {
        if (_doc is null || !double.IsFinite(calScale) || calScale <= 0) return false;
        var (minX, minY, maxX, maxY) = DxfImporter.ComputeFilteredBounds(_doc, _excludedLayers);
        var spanW = (maxX - minX) * calScale;
        var spanH = (maxY - minY) * calScale;
        var maxSpan = Math.Max(spanW, spanH);
        return maxSpan >= Math.Min(_imgW, _imgH) * 0.08 && maxSpan <= Math.Max(_imgW, _imgH) * 1.85;
    }

    public void ApplyCalibratedScale() => ApplyCalibratedScale(markAligned: true);

    private void ApplyCalibratedScale(bool markAligned)
    {
        if (_doc is null || _calibratedPxPerUnit is not double scale) return;
        var (minX, minY, maxX, maxY) = DxfImporter.ComputeFilteredBounds(_doc, _excludedLayers);
        var cx = (minX + maxX) / 2.0;
        var cy = (minY + maxY) / 2.0;
        var ox = _imgW / 2.0 - cx * scale;
        var oy = _imgH / 2.0 + (_flipYBox.IsChecked == true ? cy * scale : -cy * scale);
        SetTransformBoxes(scale, ox, oy, 0);
        if (markAligned && _referenceImage is not null)
        {
            _isAlignedToPhoto = true;
            if (_standaloneDxfView) SwitchPreviewModeUi(standaloneDxf: false);
        }
        UpdatePreview();
    }

    private void UpdateAutoAlignState()
    {
        var canAlign = !_alignBusy && _doc is not null && _engine is not null &&
                       !string.IsNullOrWhiteSpace(_referenceImagePath) && File.Exists(_referenceImagePath);
        _autoAlignBtn.IsEnabled = canAlign;
        _calScaleBtn.IsEnabled = !_alignBusy && _doc is not null && _calibratedPxPerUnit is not null;
    }

    private async Task AutoAlignButton_ClickAsync()
    {
        try
        {
            await AutoAlignAsync();
        }
        catch (Exception ex)
        {
            _infoText.Foreground = Hex("#B91C1C");
            _infoText.Text = "自动匹配对齐未成功：" + ex.Message;
            UiDialog.Show(this, ex.Message, "DXF 自动匹配对齐", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public async Task<CadAutoAlignResult> AutoAlignAsync(bool? allowScaleSearchOverride = null)
    {
        if (_doc is null) throw new InvalidOperationException("请先选择一个有效的 .dxf 图纸文件。");
        if (_engine is null) throw new InvalidOperationException("当前窗口未绑定测量引擎，无法执行自动匹配。");
        if (string.IsNullOrWhiteSpace(_referenceImagePath) || !File.Exists(_referenceImagePath))
            throw new InvalidOperationException("当前未加载参考图像，无法按图像自动对齐；您仍可直接勾选「注册为定位模板」进行无实物离线建模。");

        var initial = TryReadSettings() ?? new CadOverlaySettings
        {
            Enabled = true,
            Visible = _visibleBox.IsChecked == true,
            DxfPath = _doc.FilePath,
            Scale = _calibratedPxPerUnit ?? 1.0,
            FlipY = _flipYBox.IsChecked == true,
            ExcludedLayers = [.. _excludedLayers],
            ApplyParsedTolerances = _applyTolBox.IsChecked == true
        };
        var allowScale = allowScaleSearchOverride ?? (_allowScaleSearchBox.IsChecked == true);

        _alignBusy = true;
        UpdateAutoAlignState();
        _infoText.Foreground = Hex("#1D5696");
        _infoText.Text = "正在根据 DXF 理论轮廓在当前图像中执行 360° 形状匹配对齐…";
        try
        {
            var result = await _engine.AlignDxfToImageAsync(_doc.FilePath, _referenceImagePath, initial, allowScale);
            LastAutoAlignResult = result;
            SetTransformBoxes(result.AlignedSettings.Scale, result.AlignedSettings.OffsetX, result.AlignedSettings.OffsetY, result.AlignedSettings.RotationDegrees);
            _isAlignedToPhoto = _referenceImage is not null;
            if (_isAlignedToPhoto && _standaloneDxfView) SwitchPreviewModeUi(standaloneDxf: false);
            UpdatePreview();
            _infoText.Foreground = Hex("#0F5132");
            _infoText.Text = result.Message;
            _guideStatusText.Text = $"自动匹配完成（分数 {result.Score:0.000}），可继续微调或直接应用并注册为定位模板。";
            DrawStepCrosshair(null, true);
            return result;
        }
        finally
        {
            _alignBusy = false;
            UpdateAutoAlignState();
        }
    }

    public void AutoFitCenter()
    {
        if (_doc is null) return;
        var (minX, minY, maxX, maxY) = DxfImporter.ComputeFilteredBounds(_doc, _excludedLayers);
        var w = Math.Max(1e-6, maxX - minX);
        var h = Math.Max(1e-6, maxY - minY);
        var scale = Math.Min((_imgW * 0.72) / w, (_imgH * 0.72) / h);
        var cx = (minX + maxX) / 2;
        var cy = (minY + maxY) / 2;
        var ox = _imgW / 2.0 - cx * scale;
        var oy = _imgH / 2.0 + (_flipYBox.IsChecked == true ? cy * scale : -cy * scale);
        SetTransformBoxes(scale, ox, oy, 0);
        UpdatePreview();
    }

    private CadOverlaySettings? TryReadSettings()
    {
        if (_doc is null) return null;
        if (!double.TryParse(_scaleBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var sc) || !double.IsFinite(sc) || sc <= 0) return null;
        if (!double.TryParse(_offsetXBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var ox) || !double.IsFinite(ox)) return null;
        if (!double.TryParse(_offsetYBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var oy) || !double.IsFinite(oy)) return null;
        if (!double.TryParse(_rotBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var rot) || !double.IsFinite(rot)) return null;
        return new CadOverlaySettings
        {
            Enabled = true,
            Visible = _visibleBox.IsChecked == true,
            DxfPath = _doc.FilePath,
            Scale = sc,
            OffsetX = ox,
            OffsetY = oy,
            RotationDegrees = rot,
            FlipY = _flipYBox.IsChecked == true,
            ExcludedLayers = [.. _excludedLayers],
            ApplyParsedTolerances = _applyTolBox.IsChecked == true,
            IsAligned = _referenceImage is not null && _isAlignedToPhoto
        };
    }

    internal int PreviewCadShapeCount => _canvas.CadShapes.Count;
    internal bool IsStandaloneDxfView => _standaloneDxfView;

    private void SwitchPreviewModeUi(bool standaloneDxf)
    {
        var eff = _referenceImage is null || standaloneDxf;
        _standaloneDxfView = eff;
        if (_viewDxfOnlyBtn.IsChecked != eff) _viewDxfOnlyBtn.IsChecked = eff;
        if (_viewOverlayBtn.IsChecked != !eff) _viewOverlayBtn.IsChecked = !eff;
        ApplyPreviewCanvasMode();
    }

    private void SetPreviewViewMode(bool standaloneDxf)
    {
        var eff = _referenceImage is null || standaloneDxf;
        if (_standaloneDxfView == eff) return;
        _standaloneDxfView = eff;
        ApplyPreviewCanvasMode();
        UpdatePreview();
    }

    private void ApplyPreviewCanvasMode()
    {
        if (_standaloneDxfView || _referenceImage is null)
        {
            if (_canvas.ImageSource is not null) _canvas.ImageSource = null;
            _canvas.SetVirtualCanvasSize(_imgW, _imgH);
            _previewModeHint.Text = _referenceImage is null
                ? "无照片离线模式 · 独立查看 DXF 图纸"
                : _isAlignedToPhoto
                    ? "独立查看 DXF 图纸 · 可随时切回原图叠合"
                    : "先独立检查图纸与图层过滤，再点「自动匹配对齐」叠加到原图";
        }
        else
        {
            if (!ReferenceEquals(_canvas.ImageSource, _referenceImage)) _canvas.ImageSource = _referenceImage;
            _previewModeHint.Text = _isAlignedToPhoto
                ? "已对齐到参考原图（匹配叠合效果）"
                : "预览原图叠合 · 建议点击「自动匹配对齐」或使用 2 点叠合";
        }
    }

    private void UpdatePreview()
    {
        if (_suppressPreview) return;
        ApplyPreviewCanvasMode();
        var s = TryReadSettings();
        if (s is null || _doc is null) { _canvas.CadShapes = []; return; }
        if (_standaloneDxfView || _referenceImage is null)
        {
            // Render DXF cleanly centered to its own active-layer bounds, independent of photo alignment coordinates
            var (minX, minY, maxX, maxY) = DxfImporter.ComputeFilteredBounds(_doc, _excludedLayers);
            var w = Math.Max(1e-6, maxX - minX);
            var h = Math.Max(1e-6, maxY - minY);
            var fitScale = Math.Min((_imgW * 0.78) / w, (_imgH * 0.78) / h);
            var cx = (minX + maxX) * 0.5;
            var cy = (minY + maxY) * 0.5;
            var flip = _flipYBox.IsChecked == true;
            var displaySettings = new CadOverlaySettings
            {
                Enabled = true,
                Visible = true,
                DxfPath = _doc.FilePath,
                Scale = fitScale,
                OffsetX = _imgW * 0.5 - cx * fitScale,
                OffsetY = _imgH * 0.5 + (flip ? cy * fitScale : -cy * fitScale),
                RotationDegrees = 0,
                FlipY = flip,
                ExcludedLayers = [.. _excludedLayers],
                ApplyParsedTolerances = s.ApplyParsedTolerances,
                IsAligned = false
            };
            _canvas.ShowCad = true;
            _canvas.CadShapes = ToCanvasShapes(_doc, displaySettings, includeAnnotations: true);
            return;
        }
        _canvas.ShowCad = s.Visible;
        _canvas.CadShapes = ToCanvasShapes(_doc, s, includeAnnotations: true);
    }

    internal static List<CanvasCadShape> ToCanvasShapes(DxfDocument doc, CadOverlaySettings s, bool includeAnnotations = false)
    {
        var list = new List<CanvasCadShape>(doc.Entities.Count + (includeAnnotations ? doc.Annotations.Count : 0));
        foreach (var e in DxfImporter.TransformToImage(doc, s))
        {
            if (e.Kind == "polyline")
                list.Add(new CanvasCadShape("polyline", 0, 0, 0, 0, e.Vertices.Select(v => new Point(v.X, v.Y)).ToList()));
            else
                list.Add(new CanvasCadShape(e.Kind, e.X1, e.Y1, e.X2, e.Y2, null, e.StartAngleDeg, e.EndAngleDeg));
        }
        if (includeAnnotations)
        {
            var excluded = s.ExcludedLayers;
            foreach (var a in doc.Annotations)
            {
                if (string.IsNullOrWhiteSpace(a.CleanText)) continue;
                if (excluded is { Count: > 0 } && DxfImporter.IsLayerExcluded(a.Layer, excluded)) continue;
                var pt = DxfImporter.TransformPoint(a.X, a.Y, s);
                if (double.IsFinite(pt.X) && double.IsFinite(pt.Y))
                    list.Add(new CanvasCadShape("text", pt.X, pt.Y, pt.X, pt.Y, Label: a.CleanText));
            }
        }
        return list;
    }

    internal void ConfigureForVerification(string dxfPath, double scale, double offsetX, double offsetY, bool flipY, bool convertToItems, bool trainTemplate = false, double rotationDeg = 0)
    {
        LoadDxf(dxfPath, false);
        _suppressPreview = true;
        _flipYBox.IsChecked = flipY;
        _scaleBox.Text = scale.ToString("R", CultureInfo.InvariantCulture);
        _offsetXBox.Text = offsetX.ToString("R", CultureInfo.InvariantCulture);
        _offsetYBox.Text = offsetY.ToString("R", CultureInfo.InvariantCulture);
        _rotBox.Text = rotationDeg.ToString("R", CultureInfo.InvariantCulture);
        _visibleBox.IsChecked = true;
        _convertBox.IsChecked = convertToItems;
        _trainTemplateBox.IsChecked = trainTemplate;
        _isAlignedToPhoto = _referenceImage is not null;
        if (_isAlignedToPhoto) SwitchPreviewModeUi(standaloneDxf: false);
        _suppressPreview = false;
        UpdatePreview();
        UpdateAutoAlignState();
        if (_canvas.ImageSource is null) _canvas.FitToView();
    }

    public void ApplyAndValidate()
    {
        if (_doc is null) throw new InvalidOperationException("请先选择一个有效的 .dxf 图纸文件。");
        var s = TryReadSettings() ?? throw new FormatException("比例因子须为正数，偏移与旋转角须为有效数字。");
        s.IsAligned = _referenceImage is not null && _isAlignedToPhoto;
        Settings = s;
        TrainTemplateRequested = _trainTemplateBox.IsChecked == true;
        GeneratedItems = _convertBox.IsChecked == true
            ? DxfImporter.GenerateMeasurementItems(_doc, s, _imgW, _imgH, "CAD导入图层", calibration: _calibration)
            : [];
    }
}
