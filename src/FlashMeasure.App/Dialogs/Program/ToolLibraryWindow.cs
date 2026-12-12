using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FlashMeasure.App.Controls;
using FlashMeasure.Core;
using FlashMeasure.Core.Instrument;

namespace FlashMeasure.App;

/// <summary>Structured 3-tab measurement item editor with scene presets, live edge-profile waveform, and auto WYSIWYG preview.</summary>
public sealed partial class ToolLibraryWindow : Window
{
    readonly MeasurementProgram _program;
    readonly bool _editing;
    readonly TabControl _tabs = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    readonly TabItem _tabBasic = new() { Header = "① 基本与公差" };
    readonly TabItem _tabEdge = new() { Header = "② 边缘检测 (IM)" };
    readonly TabItem _tabExpert = new() { Header = "③ 专家覆写 (QiVision)" };

    readonly TextBlock _headerTitle = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
    readonly TextBlock _headerSub = new() { FontSize = 11, Foreground = Hex("#DCFCE7"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 1, 0, 0) };
    readonly TextBlock _edgeDigestText = new() { FontSize = 11, Foreground = Hex("#334155"), TextWrapping = TextWrapping.Wrap };
    readonly Border _edgeDigestCard = new();

    readonly ComboBox _kind = new() { DisplayMemberPath = "Label", SelectedValuePath = "Kind", Height = 27 };
    readonly TextBox _name = new() { Height = 26 };
    readonly TextBox _layer = new() { Height = 26 };
    readonly ComboBox _a = new() { DisplayMemberPath = "Name", Height = 27 };
    readonly ComboBox _b = new() { DisplayMemberPath = "Name", Height = 27 };
    readonly ComboBox _c = new() { DisplayMemberPath = "Name", Height = 27 };
    readonly ComboBox _materialCondition = ChoiceBox();
    readonly ComboBox _materialFeatureType = ChoiceBox();
    readonly ComboBox _sizeReference = new() { DisplayMemberPath = "Name", Height = 27 };
    readonly ComboBox _mode = ChoiceBox();
    readonly ComboBox _transition = ChoiceBox();
    readonly ComboBox _selection = ChoiceBox();
    readonly ComboBox _pitchPattern = ChoiceBox();
    readonly ComboBox _pitchMeasureType = ChoiceBox();
    readonly ComboBox _measureSelect = ChoiceBox();
    readonly ComboBox _fitMethod = ChoiceBox();

    readonly TextBox _x1 = NumBox(), _y1 = NumBox(), _x2 = NumBox(), _y2 = NumBox();
    readonly TextBox _cx = NumBox(), _cy = NumBox(), _radius = NumBox(), _start = NumBox(), _end = NumBox();
    readonly TextBox _width = NumBox(), _threshold = NumBox(), _nominal = NumBox(), _lower = NumBox(), _upper = NumBox(), _valueOffset = NumBox();
    readonly Slider _widthSlider = new() { Minimum = 2, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    readonly Slider _thresholdSlider = new() { Minimum = 2, Maximum = 120, TickFrequency = 1, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox _caliperCount = NumBox(), _caliperWidth = NumBox(), _edgeSigma = NumBox();
    readonly TextBox _outlierDistance = NumBox(), _ignorePointCount = NumBox(), _minScore = NumBox(), _minCoverage = NumBox();
    readonly TextBox _micAccuracy = NumBox();
    readonly TextBox _sampleCount = NumBox(), _minimumSamples = NumBox(), _sigma = NumBox(), _spacing = NumBox();
    readonly TextBox _expectedPitchCount = NumBox(), _missingToothRatio = NumBox();
    readonly TextBox _solution = NumBox(), _constructionRadius = NumBox(), _lineLength = NumBox(), _constructionAngle = NumBox();
    readonly TextBox _targetX = NumBox(), _targetY = NumBox(), _formulaBox = new() { Height = 28 };
    readonly ComboBox _formulaUnit = ChoiceBox();
    readonly ComboBox _threadStandard = ChoiceBox();
    readonly ComboBox _iso286QuickCombo = new()
    {
        Width = 74,
        Height = 23,
        IsEditable = true,
        FontSize = 11,
        Margin = new Thickness(2, 0, 4, 0),
        ItemsSource = new[] { "H7", "H8", "H6", "G7", "F7", "JS7", "K7", "M7", "P7", "h6", "g6", "f7", "e8", "js6", "k6", "m6", "n6", "p6" },
        Text = "H7"
    };
    readonly WrapPanel _iso286QuickRow = new() { Margin = new Thickness(0, 0, 0, 6) };
    readonly TextBlock _iso286Hint = new() { FontSize = 10.5, Foreground = Hex("#166534"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
    readonly ListBox _multiRefsList = new() { Height = 124, BorderThickness = new Thickness(1), BorderBrush = Hex("#B4BCC6") };

    readonly CheckBox _enableBurrCheck = new() { Content = "启用毛边 / 缺口检查（局部边缘偏离超阈判 NG）", Margin = new(0, 2, 0, 5), FontWeight = FontWeights.SemiBold };
    readonly TextBox _burrThresholdPx = NumBox(), _burrMinCount = NumBox();
    readonly CheckBox _manualMode = new() { Content = "手动测量模式（直接按坐标计算，不自动抓边）", Margin = new(0, 6, 0, 2) };
    readonly CheckBox _evaluate = new() { Content = "启用公差判定", Margin = new(0, 0, 14, 0), FontWeight = FontWeights.SemiBold };
    readonly CheckBox _evalLower = new() { Content = "启用下限", IsChecked = true, Margin = new(0, 0, 14, 0) };
    readonly CheckBox _evalUpper = new() { Content = "启用上限", IsChecked = true };
    readonly CheckBox _evaluateEach = new() { Content = "按各间隔检查上下限", Margin = new(0, 4, 0, 6) };
    readonly CheckBox _circularFullCircle = new() { Content = "整圆 360° 闭合扫描（含首尾相邻节距）", Margin = new(0, 2, 0, 6) };
    readonly CheckBox _evaluateCount = new() { Content = "启用齿数 / 根数判定", Margin = new(0, 3, 0, 4) };
    readonly CheckBox _limitToExpectedCount = new() { Content = "只测量前 N 个间隔（限制根数）", Margin = new(0, 2, 0, 6) };
    readonly CheckBox _detectMissingTooth = new() { Content = "启用缺齿检测（单节距 > 倍率 × 设计值判 NG）", Margin = new(0, 2, 0, 4) };

    readonly Button _useMeasuredNominalBtn = new()
    {
        Content = "← 填入实测",
        Padding = new Thickness(8, 3, 8, 3),
        FontSize = 11,
        Height = 26,
        Margin = new Thickness(6, 0, 0, 0),
        ToolTip = "将当前预览实测值一键填入「设计值」并启用公差判定"
    };
    readonly TextBlock _tolReferenceNote = new()
    {
        Text = "此项目属于参考几何要素，仅用于辅助定位或构造，不参与尺寸公差判定。",
        FontSize = 11,
        Foreground = Hex("#1D5696"),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 2, 0, 2),
        Visibility = Visibility.Collapsed
    };
    readonly StackPanel _tolEditablePanel = new();
    readonly TextBlock _presetHint = new() { FontSize = 10.5, Foreground = Hex("#475569"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0) };
    readonly EdgeProfileChart _edgeChart = new() { Height = 102 };
    readonly Border _edgeChartCard = new();

    readonly StackPanel _direct = new(), _references = new(), _referenceB = new(), _referenceC = new(), _modePanel = new();
    readonly StackPanel _scan = new(), _circle = new(), _arcAngles = new();
    readonly StackPanel _edgeCoreControls = new(), _measureSelectRow = new();
    readonly StackPanel _caliperPanel = new(), _fitPanel = new(), _micPanel = new();
    readonly Expander _coordsExpander = new() { Header = "精确区域坐标微调（通常在右侧图上拖动即可）", IsExpanded = false, FontSize = 11.5, FontWeight = FontWeights.SemiBold };
    readonly StackPanel _profile = new(), _pairSettings = new(), _pitchSettings = new();
    readonly StackPanel _transitionSettings = new();
    readonly StackPanel _tangency = new(), _fixedRadius = new(), _tangentLength = new(), _anglePanel = new(), _multiRefPanel = new(), _threadPanel = new(), _burrPanel = new();
    readonly StackPanel _positionPanel = new(), _formulaPanel = new(), _materialPanel = new();
    readonly TextBlock _help = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = Hex("#1E4E79") };
    readonly TextBlock _scanLabel = new() { FontWeight = FontWeights.SemiBold, FontSize = 11, Foreground = Hex("#334155"), Margin = new(0, 2, 0, 4) };
    readonly TextBlock _referenceALabel = new(), _referenceBLabel = new(), _referenceCLabel = new();
    readonly TextBlock _solutionLabel = new();
    readonly TextBlock _fixedRadiusLabel = new() { Text = "相切圆半径 R（当前世界单位）" };
    readonly TextBlock _tangentLengthLabel = new() { Text = "切线显示长度（当前世界单位）" };

    bool _updating;
    bool _syncingSlider;
    MeasurementKind? _displayedKind;

    public MeasurementItem Item { get; private set; }
    sealed record ModeChoice(string Value, string Label);
    sealed record ToolChoice(MeasurementKind Kind, string Label);
    static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }
    static ComboBox ChoiceBox() => new() { DisplayMemberPath = "Label", SelectedValuePath = "Value", Height = 27 };
    static TextBox NumBox() => new() { Height = 26, VerticalContentAlignment = VerticalAlignment.Center };

    public ToolLibraryWindow(MeasurementProgram program, MeasurementItem? edit = null, int imageWidth = 640, int imageHeight = 480, ToolPreviewContext? preview = null)
    {
        _program = program;
        _editing = edit is not null;
        Item = edit is null ? new MeasurementItem
        {
            Kind = MeasurementKind.Arc, Name = "圆弧半径", EvaluateTolerance = false,
            Roi = new()
            {
                CenterX = imageWidth / 2d, CenterY = imageHeight / 2d,
                Radius = Math.Min(imageWidth, imageHeight) / 5d,
                X1 = imageWidth * .4, Y1 = imageHeight * .5,
                X2 = imageWidth * .6, Y2 = imageHeight * .5, SearchWidth = 10
            }
        } : Clone(edit);

        Title = edit is null ? "添加测量 / 辅助要素" : "测量项目参数设定";
        Width = preview is null ? Math.Min(760, SystemParameters.WorkArea.Width - 36) : Math.Min(1300, SystemParameters.WorkArea.Width - 36);
        Height = Math.Min(900, SystemParameters.WorkArea.Height - 36);
        MinWidth = Math.Min(preview is null ? 640 : 980, SystemParameters.WorkArea.Width - 36);
        MinHeight = Math.Min(540, SystemParameters.WorkArea.Height - 36);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") };
        Content = outer;

        // Top green instrument header with live subtitle
        _headerTitle.Text = edit is null ? "测量工具设定 — 新建项目" : "测量工具设定 — 编辑项目";
        var headerRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        headerRow.Children.Add(_headerTitle);
        headerRow.Children.Add(_headerSub);
        var titleBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(46, 155, 75), Color.FromRgb(35, 128, 59), 90),
            BorderBrush = Hex("#1D6830"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8, 14, 8),
            Child = headerRow
        };
        DockPanel.SetDock(titleBar, Dock.Top);
        outer.Children.Add(titleBar);

        var root = new DockPanel { Margin = new(10, 8, 10, 8) };
        outer.Children.Add(root);

        // Footer bar: left reset button | right preview/next/cancel/save buttons
        var footerBorder = new Border
        {
            Background = Hex("#DCE1E8"),
            BorderBrush = Hex("#B0B8C2"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 8, 0, 0)
        };
        var footerDock = new DockPanel { LastChildFill = false };
        var resetDefaultsBtn = new Button
        {
            Content = "恢复标准默认参数",
            Padding = new Thickness(10, 5, 10, 5),
            FontSize = 11,
            ToolTip = "将边缘检测与算法参数重置为通用推荐默认值（不改动区域位置与公差）"
        };
        resetDefaultsBtn.Click += (_, _) => ApplyEdgePreset("standard");
        DockPanel.SetDock(resetDefaultsBtn, Dock.Left);
        footerDock.Children.Add(resetDefaultsBtn);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(buttons, Dock.Right);
        footerDock.Children.Add(buttons);
        footerBorder.Child = footerDock;
        DockPanel.SetDock(footerBorder, Dock.Bottom);
        root.Children.Add(footerBorder);

        var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 6, 0) };
        buttons.Children.Add(cancel);
        InitializePreview(preview, root, buttons, cancel);
        var save = new Button
        {
            Content = edit is null ? "添加项目" : "确定保存",
            IsDefault = true,
            Style = (Style)Application.Current.FindResource("PrimaryButton"),
            Padding = new Thickness(18, 5, 18, 5)
        };
        _saveButton = save;
        buttons.Children.Add(save);
        save.Click += Save;

        // =========================================================================
        // TAB 1: ① 基本与公差 (Most frequent daily edits on first page, no scrolling!)
        // =========================================================================
        var tab1Body = new StackPanel { Margin = new Thickness(8, 8, 8, 10) };

        var basicBody = new StackPanel();
        Add(basicBody, "工具类型", _kind);
        Row(basicBody, ("项目名称", _name), ("所属图层", _layer));
        Add(_modePanel, "输出 / 测量方式", _mode);
        basicBody.Children.Add(_modePanel);
        var helpBanner = new Border
        {
            Background = Hex("#EFF6FF"),
            BorderBrush = Hex("#BFDBFE"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 2, 0, 0),
            Child = _help
        };
        basicBody.Children.Add(helpBanner);
        tab1Body.Children.Add(Card("基本信息", basicBody));

        // Tolerance & Offset card RIGHT ON PAGE 1!
        var tolBody = new StackPanel();
        tolBody.Children.Add(_tolReferenceNote);

        var nomRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        _useMeasuredNominalBtn.Click += async (_, _) => await FillNominalFromMeasuredAsync();
        DockPanel.SetDock(_useMeasuredNominalBtn, Dock.Right);
        nomRow.Children.Add(_useMeasuredNominalBtn);
        nomRow.Children.Add(_nominal);
        _tolEditablePanel.Children.Add(FieldLabel("设计值（理论目标尺寸）"));
        _tolEditablePanel.Children.Add(nomRow);

        Row(_tolEditablePanel, ("下偏差 (-)", _lower), ("上偏差 (+)", _upper), ("实测补偿值", _valueOffset));

        var quickTolRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 7) };
        quickTolRow.Children.Add(new TextBlock { Text = "常用公差：", FontSize = 10.5, Foreground = Hex("#64748B"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
        quickTolRow.Children.Add(MakeChipBtn("±0.05", () => SetQuickTolerance(-0.05, 0.05, true, true)));
        quickTolRow.Children.Add(MakeChipBtn("±0.1", () => SetQuickTolerance(-0.1, 0.1, true, true)));
        quickTolRow.Children.Add(MakeChipBtn("±0.2", () => SetQuickTolerance(-0.2, 0.2, true, true)));
        quickTolRow.Children.Add(MakeChipBtn("±0.5", () => SetQuickTolerance(-0.5, 0.5, true, true)));
        quickTolRow.Children.Add(MakeChipBtn("单边 +0.1", () => SetQuickTolerance(0, 0.1, false, true)));
        _tolEditablePanel.Children.Add(quickTolRow);

        _iso286QuickRow.Children.Add(new TextBlock { Text = "ISO 286 孔轴配合：", FontSize = 10.5, Foreground = Hex("#64748B"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 2, 0) });
        _iso286QuickRow.Children.Add(_iso286QuickCombo);
        _iso286QuickRow.Children.Add(MakeChipBtn("套用配合", ApplyIso286QuickTolerance));
        _iso286QuickRow.Children.Add(_iso286Hint);
        _tolEditablePanel.Children.Add(_iso286QuickRow);

        var tolFlags = new WrapPanel { Margin = new(0, 2, 0, 0) };
        tolFlags.Children.Add(_evaluate);
        tolFlags.Children.Add(_evalLower);
        tolFlags.Children.Add(_evalUpper);
        _tolEditablePanel.Children.Add(tolFlags);
        tolBody.Children.Add(_tolEditablePanel);
        tab1Body.Children.Add(Card("公差与补偿设定", tolBody, accentBorder: "#93B4D8"));

        // Compact edge & algorithm summary card on Tab 1 with 1-click jump links to Tab 2 / Tab 3
        var digestDock = new DockPanel();
        var digestBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var jumpEdgeBtn = MakeChipBtn("调边缘 →", () => _tabs.SelectedItem = _tabEdge);
        var jumpExpertBtn = MakeChipBtn("专家参数 →", () => _tabs.SelectedItem = _tabExpert);
        digestBtns.Children.Add(jumpEdgeBtn);
        digestBtns.Children.Add(jumpExpertBtn);
        DockPanel.SetDock(digestBtns, Dock.Right);
        digestDock.Children.Add(digestBtns);
        digestDock.Children.Add(_edgeDigestText);
        _edgeDigestCard.Background = Hex("#F8FAFC");
        _edgeDigestCard.BorderBrush = Hex("#CBD5E1");
        _edgeDigestCard.BorderThickness = new Thickness(1);
        _edgeDigestCard.CornerRadius = new CornerRadius(3);
        _edgeDigestCard.Padding = new Thickness(9, 6, 9, 6);
        _edgeDigestCard.Margin = new Thickness(0, 0, 0, 8);
        _edgeDigestCard.Child = digestDock;
        tab1Body.Children.Add(_edgeDigestCard);

        // Tool-specific cards (only shown for matching tool kinds)
        var refBody = new StackPanel();
        AddLabel(refBody, _referenceALabel, _a);
        AddLabel(_referenceB, _referenceBLabel, _b); refBody.Children.Add(_referenceB);
        AddLabel(_referenceC, _referenceCLabel, _c); refBody.Children.Add(_referenceC);
        _references.Children.Add(Card("关联参考要素", refBody));
        tab1Body.Children.Add(_references);

        var multiRefBody = new StackPanel();
        multiRefBody.Children.Add(HintText("勾选参与拟合的点或圆心要素（近似直线至少 2 个，近似圆至少 3 个）"));
        multiRefBody.Children.Add(_multiRefsList);
        _multiRefPanel.Children.Add(Card("多要素拟合集合", multiRefBody));
        tab1Body.Children.Add(_multiRefPanel);

        var angleBody = new StackPanel();
        Row(angleBody, ("设定角度 (°)", _constructionAngle));
        _anglePanel.Children.Add(Card("角度方向设定", angleBody));
        tab1Body.Children.Add(_anglePanel);

        var threadBody = new StackPanel();
        Add(threadBody, "ISO 公制螺纹参考规格（可选，一键套用标准公差）", _threadStandard);
        var applyThreadBtn = new Button { Content = "套用所选规格公差到上方设计值与偏差", Padding = new Thickness(10, 4, 10, 4), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 2) };
        applyThreadBtn.Click += (_, _) => ApplyThreadStandardTolerance();
        threadBody.Children.Add(applyThreadBtn);
        _threadPanel.Children.Add(Card("螺丝 / 螺纹规格公差", threadBody));
        tab1Body.Children.Add(_threadPanel);

        var materialBody = new StackPanel();
        Add(materialBody, "实体要求补偿（ASME Y14.5 / ISO 2692）", _materialCondition);
        Add(materialBody, "被测要素特征类型（决定 MMC / LMC 补偿方向）", _materialFeatureType);
        Add(materialBody, "关联尺寸要素（留空则尝试取引用要素 A）", _sizeReference);
        _materialPanel.Children.Add(Card("实体要求补偿 (MMC / LMC)", materialBody));
        tab1Body.Children.Add(_materialPanel);

        var positionBody = new StackPanel();
        Row(positionBody, ("理论基准坐标 X", _targetX), ("理论基准坐标 Y", _targetY));
        _positionPanel.Children.Add(Card("理论基准坐标", positionBody));
        tab1Body.Children.Add(_positionPanel);

        var formulaBody = new StackPanel();
        Add(formulaBody, "运算公式（引号内为项目名称，如 (\"圆1直径\"+\"圆2直径\")/2 ）", _formulaBox);
        Add(formulaBody, "运算结果单位", _formulaUnit);
        _formulaPanel.Children.Add(Card("自定义运算设定", formulaBody));
        tab1Body.Children.Add(_formulaPanel);

        var tangencyBody = new StackPanel();
        AddLabel(tangencyBody, _solutionLabel, _solution);
        AddLabel(_fixedRadius, _fixedRadiusLabel, _constructionRadius); tangencyBody.Children.Add(_fixedRadius);
        AddLabel(_tangentLength, _tangentLengthLabel, _lineLength); tangencyBody.Children.Add(_tangentLength);
        _tangency.Children.Add(Card("构造解与显示设定", tangencyBody));
        tab1Body.Children.Add(_tangency);

        _tabBasic.Content = WrapInScroll(tab1Body);

        // =========================================================================
        // TAB 2: ② 边缘检测 (Scene presets + plain-language sliders + live waveform!)
        // =========================================================================
        var tab2Body = new StackPanel { Margin = new Thickness(8, 8, 8, 10) };

        var presetBody = new StackPanel();
        var presetRow = new WrapPanel();
        presetRow.Children.Add(MakePresetBtn("标准清晰边", "标准背光/清晰轮廓检测条件（推荐）", () => ApplyEdgePreset("standard")));
        presetRow.Children.Add(MakePresetBtn("反光/毛刺抗噪", "低灵敏度 + 强抗毛刺拟合，适合反光/毛刺边缘", () => ApplyEdgePreset("anti-noise")));
        presetRow.Children.Add(MakePresetBtn("弱对比度低边", "高灵敏度 + 基准附近优先，适合弱灰边", () => ApplyEdgePreset("weak-edge")));
        presetRow.Children.Add(MakePresetBtn("按区域自动卡尺", "按当前直线长度/圆周长自动推算最优 QiVision 卡尺密度", () => ApplyAutoRecommendedCalipers()));
        presetBody.Children.Add(presetRow);
        _presetHint.Text = "点上方工况一键配置灵敏度与抗噪；底层 QiVision 参数已自动映射，无需手动微调。";
        presetBody.Children.Add(_presetHint);
        _direct.Children.Add(Card("边缘工况快速适配", presetBody, accentBorder: "#93C5FD", bgHex: "#F8FBFF"));

        var edgeBody = new StackPanel();
        edgeBody.Children.Add(BuildSliderField("搜索范围（单侧半宽 px）", "粉色检测框的宽度；工件偏移稍大时适当拉宽，避免漏边。", _widthSlider, _width));
        edgeBody.Children.Add(BuildSliderField("边缘灵敏度（梯度阈值 1～255）", "越小越容易抓到淡边缘，越大越能过滤表面划痕与反光。", _thresholdSlider, _threshold));

        Add(_transitionSettings, "明暗方向（沿粉色箭头方向）", _transition);
        _transitionSettings.Children.Add(HintText("只抓「暗→明」或「明→暗」单向边缘可有效防止抓错相邻边。"));
        _edgeCoreControls.Children.Add(_transitionSettings);

        Add(_measureSelectRow, "遇到多条边时怎么选", _measureSelect);
        _measureSelectRow.Children.Add(HintText("窄边或双边容易跳边时，建议选「中心附近优先」或「首边缘优先」。"));
        _edgeCoreControls.Children.Add(_measureSelectRow);

        edgeBody.Children.Add(_edgeCoreControls);
        edgeBody.Children.Add(_manualMode);
        _direct.Children.Add(Card("常用边缘检测设置", edgeBody));

        // Embedded interactive Edge Strength Profile chart right inside Tab 2!
        var chartStack = new StackPanel();
        chartStack.Children.Add(_edgeChart);
        chartStack.Children.Add(HintText("提示：直接在波形图上上下拖动黄色虚线，即可可视化调节灵敏度阈值。"));
        _edgeChartCard.Background = Brushes.White;
        _edgeChartCard.BorderBrush = Hex("#C2CBD6");
        _edgeChartCard.BorderThickness = new Thickness(1);
        _edgeChartCard.CornerRadius = new CornerRadius(3);
        _edgeChartCard.Padding = new Thickness(8, 6, 8, 6);
        _edgeChartCard.Margin = new Thickness(0, 0, 0, 8);
        _edgeChartCard.Child = chartStack;
        _edgeChart.ThresholdChanged += newThr =>
        {
            if (_updating) return;
            _updating = true;
            _threshold.Text = F3(Math.Clamp(newThr, 1, 255));
            SyncSlidersFromText();
            _updating = false;
            DraftChanged();
        };
        _direct.Children.Add(_edgeChartCard);

        // Pitch & EdgeWidth settings card (only visible for Pitch / EdgeWidth / CenterLine)
        var profBody = new StackPanel();
        Row(_pairSettings, ("卡尺数量", _sampleCount), ("最少有效卡尺", _minimumSamples));
        Add(_pairSettings, "出现多组成对边缘时", _selection);
        profBody.Children.Add(_pairSettings);

        Add(_pitchSettings, "节距检测图样", _pitchPattern);
        Add(_pitchSettings, "节距评定方式", _pitchMeasureType);
        Row(_pitchSettings, ("最小特征间距 / px", _spacing));
        _pitchSettings.Children.Add(_evaluateCount);
        Row(_pitchSettings, ("预期齿数 / 根数", _expectedPitchCount), ("缺齿倍率 (>×设计值)", _missingToothRatio));
        _pitchSettings.Children.Add(_limitToExpectedCount);
        _pitchSettings.Children.Add(_detectMissingTooth);
        profBody.Children.Add(_pitchSettings);
        profBody.Children.Add(_evaluateEach);
        _profile.Children.Add(Card("节距 / 宽度专属设置", profBody));
        _direct.Children.Add(_profile);

        // Burr / Notch card (collapsed expander when disabled so Tab 2 fits cleanly above fold)
        var burrContent = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        burrContent.Children.Add(_enableBurrCheck);
        Row(burrContent, ("超差偏离阈值 / px", _burrThresholdPx), ("最少异常点数", _burrMinCount));
        burrContent.Children.Add(HintText("检测轮廓局部凸起毛刺或凹陷缺口：连续点数偏离拟合边超过阈值即判 NG。"));
        var burrExpander = new Expander
        {
            Header = "毛边 / 缺口轮廓异常检查",
            IsExpanded = edit?.EnableBurrCheck == true,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Content = burrContent
        };
        _burrPanel.Children.Add(new Border
        {
            Background = Brushes.White,
            BorderBrush = Hex("#C2CBD6"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 0, 0, 6),
            Child = burrExpander
        });
        _direct.Children.Add(_burrPanel);

        // Exact ROI pixel coordinates collapsed cleanly at bottom of Tab 2!
        var coordBody = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        _scan.Children.Add(_scanLabel);
        Row(_scan, ("起点 X", _x1), ("Y", _y1), ("终点 X", _x2), ("Y", _y2));
        coordBody.Children.Add(_scan);
        Row(_circle, ("圆心 X", _cx), ("Y", _cy), ("半径 / px", _radius));
        _circle.Children.Add(_circularFullCircle);
        Row(_arcAngles, ("开始角 / °", _start), ("终止角 / °", _end));
        _circle.Children.Add(_arcAngles);
        coordBody.Children.Add(_circle);
        _coordsExpander.Content = coordBody;
        _direct.Children.Add(new Border
        {
            Background = Hex("#F8FAFC"),
            BorderBrush = Hex("#CBD5E1"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 0, 0, 8),
            Child = _coordsExpander
        });

        tab2Body.Children.Add(_direct);
        _tabEdge.Content = WrapInScroll(tab2Body);

        // =========================================================================
        // TAB 3: ③ 专家算法 (Plain-language descriptions for every advanced parameter)
        // =========================================================================
        var tab3Body = new StackPanel { Margin = new Thickness(8, 8, 8, 10) };
        tab3Body.Children.Add(new Border
        {
            Background = Hex("#FFFBEB"),
            BorderBrush = Hex("#FDE68A"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(9, 6, 9, 6),
            Margin = new Thickness(0, 0, 0, 8),
            Child = new TextBlock
            {
                Text = "以下为底层亚像素计量算法参数。日常测量保持默认或使用「② 边缘检测」中的场景预设即可；仅在遇到特殊反光、严重毛刺或微弱边缘时微调。",
                FontSize = 11,
                Foreground = Hex("#92400E"),
                TextWrapping = TextWrapping.Wrap
            }
        });

        var sampleCardBody = new StackPanel();
        Row(sampleCardBody, ("边缘平滑度 (Sigma)", _edgeSigma), ("轮廓平滑 (节距/宽)", _sigma));
        sampleCardBody.Children.Add(HintText("平滑度越大越能抑制图像颗粒噪点（推荐 1.0～1.6），但过大会钝化细小尖角。"));
        Row(sampleCardBody, ("卡尺采样数量 (4～512)", _caliperCount), ("单卡尺投影半宽 / px", _caliperWidth));
        sampleCardBody.Children.Add(HintText("沿轮廓布置的扫描线数量与横向平均宽度；推荐 32～64 道卡尺、半宽 2～3 px。"));
        _caliperPanel.Children.Add(Card("采样密度与平滑滤波", sampleCardBody));

        var fitCardBody = new StackPanel();
        Add(_fitPanel, "抗噪拟合方式", _fitMethod);
        _fitPanel.Children.Add(HintText("有毛刺/缺口选「自动离群剔除」或「强抗噪加权 (Tukey)」，边很干净选「平滑加权 (Huber)」。"));
        Row(_fitPanel, ("离群点判定距离 / px", _outlierDistance), ("强制剔除最差点个数", _ignorePointCount));
        _fitPanel.Children.Add(HintText("偏离拟合轮廓超过该距离的边缘点将自动剔除（图中红 × 标记）。"));
        Row(_fitPanel, ("最低拟合质量分 (0.05～1)", _minScore), ("有效卡尺最小占比 (0～1)", _minCoverage));
        _fitPanel.Children.Add(HintText("当轮廓残缺严重或有效边点占比低于此门槛时，输出「未测出」以防误报假尺寸。"));
        fitCardBody.Children.Add(_fitPanel);

        var lengthUnit = _program.Calibration.Method == "none" ? "px" : _program.Calibration.Unit;
        Add(_micPanel, $"最大内切圆半径求解精度 / {lengthUnit}", _micAccuracy);
        _micPanel.Children.Add(HintText("仅在「最大内切圆直径 (MIC)」模式下生效，越小精度越高（默认 0.001）。"));
        fitCardBody.Children.Add(_micPanel);
        _caliperPanel.Children.Add(Card("稳健拟合与质量门槛", fitCardBody));

        tab3Body.Children.Add(_caliperPanel);
        _tabExpert.Content = WrapInScroll(tab3Body);

        _tabs.Items.Add(_tabBasic);
        _tabs.Items.Add(_tabEdge);
        _tabs.Items.Add(_tabExpert);

        var editorFrame = new Border
        {
            Background = Hex("#F1F4F8"),
            BorderBrush = Hex("#B0B8C2"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(2, 4, 2, 2),
            Child = _tabs
        };
        AttachEditorBody(root, _tabs, editorFrame);

        // Bind sliders <-> numeric textboxes cleanly
        _widthSlider.ValueChanged += (_, _) =>
        {
            if (_updating || _syncingSlider) return;
            _syncingSlider = true;
            _width.Text = F3(_widthSlider.Value);
            _syncingSlider = false;
        };
        _thresholdSlider.ValueChanged += (_, _) =>
        {
            if (_updating || _syncingSlider) return;
            _syncingSlider = true;
            _threshold.Text = F3(_thresholdSlider.Value);
            _syncingSlider = false;
        };
        _width.TextChanged += (_, _) => { if (!_syncingSlider) SyncSlidersFromText(); };
        _threshold.TextChanged += (_, _) => { if (!_syncingSlider) SyncSlidersFromText(); };

        _updating = true;
        FillDraftFields(Item);
        _kind.ItemsSource = Enum.GetValues<MeasurementKind>().Select(k => new ToolChoice(k, MeasurementCatalog.KindLabel(k))).ToList();
        _kind.SelectionChanged += (_, _) => KindChanged();
        _mode.SelectionChanged += (_, _) => { if (!_updating) { UpdateTangencyVisibility(); UpdatePrecisionVisibility(); UpdateManualModeUi(); UpdateEdgeDigest(); } };
        _a.SelectionChanged += (_, _) => { if (!_updating) UpdateTangencyVisibility(); };
        _b.SelectionChanged += (_, _) => { if (!_updating) UpdateTangencyVisibility(); };
        _manualMode.Checked += (_, _) => { if (!_updating) { UpdateManualModeUi(); UpdateEdgeDigest(); } };
        _manualMode.Unchecked += (_, _) => { if (!_updating) { UpdateManualModeUi(); UpdateEdgeDigest(); } };
        _materialCondition.SelectionChanged += (_, _) =>
        {
            if (_updating) return;
            var active = (_materialCondition.SelectedValue as string) is "MMC" or "LMC";
            _sizeReference.IsEnabled = active;
            _materialFeatureType.IsEnabled = active;
        };
        _evaluate.Checked += (_, _) => UpdateToleranceSidesEnabled();
        _evaluate.Unchecked += (_, _) => UpdateToleranceSidesEnabled();
        _evalLower.Checked += (_, _) => UpdateToleranceSidesEnabled();
        _evalLower.Unchecked += (_, _) => UpdateToleranceSidesEnabled();
        _evalUpper.Checked += (_, _) => UpdateToleranceSidesEnabled();
        _evalUpper.Unchecked += (_, _) => UpdateToleranceSidesEnabled();
        _pitchPattern.SelectionChanged += (_, _) => { if (!_updating) UpdatePitchVisibility(); };
        _pitchMeasureType.SelectionChanged += (_, _) => { if (!_updating) UpdatePitchVisibility(); };
        _circularFullCircle.Checked += (_, _) => { if (!_updating) UpdatePitchVisibility(); };
        _circularFullCircle.Unchecked += (_, _) => { if (!_updating) UpdatePitchVisibility(); };
        _kind.SelectedValue = Item.Kind;
        _updating = false;
        KindChanged();
        InitializeDraftTracking(_tabs);
        Loaded += (_, _) =>
        {
            if (!UiStrings.IsDefaultLanguage) WpfLocalizer.Apply(this);
            OnPreviewLoaded();
        };
    }

    static ScrollViewer WrapInScroll(UIElement content) => new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Content = content
    };

    static Border Card(string title, UIElement body, string accentBorder = "#C2CBD6", string bgHex = "#FFFFFF")
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Hex("#1E293B"),
            Margin = new Thickness(0, 0, 0, 6)
        });
        stack.Children.Add(body);
        return new Border
        {
            Background = Hex(bgHex),
            BorderBrush = Hex(accentBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(10, 8, 10, 9),
            Margin = new Thickness(0, 0, 0, 8),
            Child = stack
        };
    }

    static TextBlock FieldLabel(string text) => new()
    {
        Text = text,
        FontSize = 11,
        Foreground = Hex("#334155"),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 2, 0, 3)
    };

    static TextBlock HintText(string text) => new()
    {
        Text = text,
        FontSize = 10.2,
        Foreground = Hex("#64748B"),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 0, 0, 5)
    };

    static StackPanel BuildSliderField(string label, string hint, Slider slider, TextBox box)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        panel.Children.Add(FieldLabel(label));
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
        Grid.SetColumn(slider, 0);
        Grid.SetColumn(box, 2);
        row.Children.Add(slider);
        row.Children.Add(box);
        panel.Children.Add(row);
        panel.Children.Add(HintText(hint));
        return panel;
    }

    static Button MakeChipBtn(string label, Action onClick)
    {
        var b = new Button
        {
            Content = label,
            Padding = new Thickness(7, 2, 7, 2),
            Margin = new Thickness(0, 0, 4, 2),
            FontSize = 10.5,
            Background = Hex("#EFF3F8"),
            BorderBrush = Hex("#CBD5E1"),
            Foreground = Hex("#1E293B"),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    static Button MakePresetBtn(string label, string tooltip, Action onClick)
    {
        var b = new Button
        {
            Content = label,
            ToolTip = tooltip,
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 6, 4),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Background = Hex("#EBF3FD"),
            BorderBrush = Hex("#93C5FD"),
            Foreground = Hex("#1E40AF"),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    void SetQuickTolerance(double low, double high, bool evalLow, bool evalHigh)
    {
        _updating = true;
        _lower.Text = F6(low);
        _upper.Text = F6(high);
        if (_evaluate.IsEnabled) _evaluate.IsChecked = true;
        _evalLower.IsChecked = evalLow;
        _evalUpper.IsChecked = evalHigh;
        UpdateToleranceSidesEnabled();
        _updating = false;
        DraftChanged();
    }

    void ApplyIso286QuickTolerance()
    {
        if (_program.Calibration.Method == "none")
        {
            UiDialog.Show(this,
                "当前程序尚未标定（测量单位为 px），不能将基于毫米 (mm) 的 ISO 286 孔轴配合公差直接套用到像素尺寸。\n请先完成光学标定后再套用。",
                "未标定单位禁止套用", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!double.TryParse(_nominal.Text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var nom) || !double.IsFinite(nom) || nom <= 0)
        {
            UiDialog.Show(this,
                "请先在上方「设计值」填入大于 0 的公称尺寸（或点击「← 填入实测」自动读取）。",
                "ISO 286 孔轴套用", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var calUnit = _program.Calibration.Unit;
        var code = _iso286QuickCombo.Text?.Trim();
        if (!Iso286Fits.TryLookupInUnit(nom, calUnit, code, out var upDev, out var loDev, out var mmRes, out var err) || mmRes is null)
        {
            UiDialog.Show(this, err, "ISO 286 孔轴套用", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        SetQuickTolerance(loDev, upDev, true, true);
        _iso286Hint.Text = $"已套用 Ø{mmRes.NominalMm:0.###} {mmRes.Code} ({upDev:+0.####;-0.####;0} / {loDev:+0.####;-0.####;0} {calUnit})";
    }

    void UpdateIso286Visibility(MeasurementKind kind, bool canEvalTol)
    {
        var mode = _mode.SelectedValue as string;
        var pitchType = _pitchMeasureType.SelectedValue as string ?? "single";
        var eligible = canEvalTol
            && !MeasurementCatalog.IsGeometricTolerance(kind)
            && kind is not (MeasurementKind.Angle or MeasurementKind.Calculation or MeasurementKind.Profile or MeasurementKind.Thread)
            && !(kind == MeasurementKind.AreaPerimeter && mode != "perimeter")
            && !(kind == MeasurementKind.Chamfer && mode == "angle")
            && !(MeasurementCatalog.IsPitchKind(kind) && pitchType == "angle");
        Visible(_iso286QuickRow, eligible);
        if (!eligible) _iso286Hint.Text = "";
    }

    void ApplyAutoRecommendedCalipers()
    {
        if (_kind.SelectedValue is not MeasurementKind kind || !MeasurementCatalog.IsDirect(kind)) return;
        var probe = new MeasurementItem
        {
            Kind = kind,
            Roi = new MeasurementRoi
            {
                X1 = double.TryParse(_x1.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var x1) ? x1 : 0,
                Y1 = double.TryParse(_y1.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var y1) ? y1 : 0,
                X2 = double.TryParse(_x2.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var x2) ? x2 : 100,
                Y2 = double.TryParse(_y2.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var y2) ? y2 : 0,
                CenterX = double.TryParse(_cx.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var cx) ? cx : 0,
                CenterY = double.TryParse(_cy.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var cy) ? cy : 0,
                Radius = double.TryParse(_radius.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var rad) ? rad : 25,
                StartAngleDegrees = double.TryParse(_start.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var st) ? st : 0,
                EndAngleDegrees = double.TryParse(_end.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var en) ? en : 180
            }
        };
        var (cnt, cw, cov) = ImEdgeCondition.RecommendCaliperLayout(probe);
        _updating = true;
        _caliperCount.Text = cnt.ToString(CultureInfo.InvariantCulture);
        _caliperWidth.Text = F3(cw);
        _minCoverage.Text = F3(cov);
        _presetHint.Text = $"已按当前区域尺度自动推算：卡尺 {cnt} 道 · 投影半宽 {cw:0.#} px · 最小覆盖率 {cov:0.##}。";
        _updating = false;
        UpdateEdgeDigest();
        DraftChanged();
    }

    void ApplyEdgePreset(string preset)
    {
        if (_kind.SelectedValue is not MeasurementKind kind || !MeasurementCatalog.IsDirect(kind)) return;
        var probe = new MeasurementItem { Kind = kind };
        _updating = true;
        switch (preset)
        {
            case "anti-noise":
                ImEdgeCondition.ApplySensitivity(probe, ImEdgeSensitivity.Low);
                ImEdgeCondition.ApplyNoiseRejection(probe, ImNoiseRejection.Strong);
                _threshold.Text = F3(probe.EdgeThreshold);
                _edgeSigma.Text = F3(probe.EdgeSigma);
                _caliperCount.Text = "48";
                _caliperWidth.Text = "3";
                _fitMethod.SelectedValue = probe.FitMethod;
                _outlierDistance.Text = F3(probe.OutlierDistanceThreshold);
                _ignorePointCount.Text = probe.IgnorePointCount.ToString(CultureInfo.InvariantCulture);
                _minScore.Text = F3(probe.MinScore);
                _minCoverage.Text = F3(probe.MinCoverage);
                _presetHint.Text = $"已应用「反光/毛刺抗噪」：低灵敏度 (阈值 {probe.EdgeThreshold:0.#}, σ={probe.EdgeSigma:0.#}) + 强抗毛刺拟合 (Tukey)。";
                break;
            case "weak-edge":
                ImEdgeCondition.ApplySensitivity(probe, ImEdgeSensitivity.High);
                ImEdgeCondition.ApplyNoiseRejection(probe, ImNoiseRejection.Smooth);
                _threshold.Text = F3(probe.EdgeThreshold);
                _edgeSigma.Text = F3(probe.EdgeSigma);
                _caliperCount.Text = "64";
                _caliperWidth.Text = "3";
                _measureSelect.SelectedValue = "nearest";
                _fitMethod.SelectedValue = probe.FitMethod;
                _outlierDistance.Text = F3(probe.OutlierDistanceThreshold);
                _ignorePointCount.Text = probe.IgnorePointCount.ToString(CultureInfo.InvariantCulture);
                _minScore.Text = F3(probe.MinScore);
                _minCoverage.Text = F3(probe.MinCoverage);
                _presetHint.Text = $"已应用「弱对比度低边」：高灵敏度 (阈值 {probe.EdgeThreshold:0.#}, σ={probe.EdgeSigma:0.#}) + 基准附近优先。";
                break;
            default:
                ImEdgeCondition.ApplySensitivity(probe, ImEdgeSensitivity.Standard);
                ImEdgeCondition.ApplyNoiseRejection(probe, ImNoiseRejection.Standard);
                _threshold.Text = F3(probe.EdgeThreshold);
                _edgeSigma.Text = F3(probe.EdgeSigma);
                _caliperCount.Text = "64";
                _caliperWidth.Text = "2";
                _measureSelect.SelectedValue = kind is MeasurementKind.Line or MeasurementKind.Point ? "nearest" : "all";
                _fitMethod.SelectedValue = probe.FitMethod;
                _outlierDistance.Text = F3(probe.OutlierDistanceThreshold);
                _ignorePointCount.Text = probe.IgnorePointCount.ToString(CultureInfo.InvariantCulture);
                _minScore.Text = F3(probe.MinScore);
                _minCoverage.Text = F3(probe.MinCoverage);
                _presetHint.Text = $"已恢复「标准清晰边」推荐参数：标准灵敏度 (阈值 {probe.EdgeThreshold:0.#}, σ={probe.EdgeSigma:0.#}) + 自动去毛刺 (RANSAC)。";
                break;
        }
        SyncSlidersFromText();
        _updating = false;
        UpdateEdgeDigest();
        DraftChanged();
    }

    void SyncSlidersFromText()
    {
        _syncingSlider = true;
        if (double.TryParse(_width.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var w) && double.IsFinite(w))
            _widthSlider.Value = Math.Clamp(w, _widthSlider.Minimum, _widthSlider.Maximum);
        if (double.TryParse(_threshold.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var t) && double.IsFinite(t))
            _thresholdSlider.Value = Math.Clamp(t, _thresholdSlider.Minimum, _thresholdSlider.Maximum);
        _syncingSlider = false;
    }

    void UpdateEdgeDigest()
    {
        if (_kind.SelectedValue is not MeasurementKind kind || !MeasurementCatalog.IsDirect(kind))
        {
            _edgeDigestCard.Visibility = Visibility.Collapsed;
            return;
        }
        _edgeDigestCard.Visibility = Visibility.Visible;
        if (_manualMode.IsChecked == true)
        {
            _edgeDigestText.Text = "当前为手动测量模式（不提取边缘）";
            return;
        }
        var pol = (_transition.SelectedValue as string) switch { "positive" => "暗→明", "negative" => "明→暗", _ => "任意极性" };
        var sel = (_measureSelect.SelectedValue as string) switch { "nearest" => "中心附近", "first" => "首边缘", "last" => "末边缘", "strongest" => "最强", _ => "全部" };
        var fit = (_fitMethod.SelectedValue as string) switch { "tukey" => "Tukey强抗噪", "huber" => "Huber加权", _ => "RANSAC抗噪" };
        var extra = MetrologyCaliperLike(kind) ? $" · {sel} · {fit}" : "";
        _edgeDigestText.Text = $"边缘：{pol} · 范围 ±{_width.Text}px · 阈值 {_threshold.Text}{extra}";
    }

    static MeasurementItem Clone(MeasurementItem source) => JsonSerializer.Deserialize<MeasurementItem>(JsonSerializer.Serialize(source, ProgramStorage.JsonOptions), ProgramStorage.JsonOptions)!;
    static string F3(double value)
    {
        if (!double.IsFinite(value)) return "0";
        var rounded = Math.Round(value, 3);
        if (rounded == 0) rounded = 0;
        return rounded.ToString("0.###", CultureInfo.InvariantCulture);
    }
    static string F6(double value)
    {
        if (!double.IsFinite(value)) return "0";
        if (value != 0 && Math.Abs(value) < 1e-6) return value.ToString("G6", CultureInfo.InvariantCulture);
        var rounded = Math.Round(value, 6);
        if (rounded == 0) rounded = 0;
        return rounded.ToString("0.######", CultureInfo.InvariantCulture);
    }
    static double Number(TextBox box, string label)
    {
        if (!double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
            throw new FormatException(label + "须填写有限数字，小数点使用 .。");
        return value;
    }
    static int Integer(TextBox box, string label)
    {
        if (!int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)) throw new FormatException(label + "须填写整数。");
        return value;
    }
    static void Add(StackPanel parent, string label, Control control)
    {
        var text = new TextBlock { Text = label }; AddLabel(parent, text, control);
    }
    static void AddLabel(StackPanel parent, TextBlock label, Control control)
    {
        label.FontSize = 11; label.Foreground = Hex("#334155"); label.TextWrapping = TextWrapping.Wrap; label.Margin = new(0, 2, 0, 0);
        parent.Children.Add(label); control.Margin = new(0, 2, 0, 6); parent.Children.Add(control);
    }
    static void Row(StackPanel parent, params (string Label, TextBox Box)[] cells)
    {
        var grid = new Grid(); foreach (var _ in cells) grid.ColumnDefinitions.Add(new());
        for (var i = 0; i < cells.Length; i++)
        {
            var cell = new StackPanel { Margin = new(i == 0 ? 0 : 4, 0, i == cells.Length - 1 ? 0 : 4, 0) };
            Grid.SetColumn(cell, i); Add(cell, cells[i].Label, cells[i].Box); grid.Children.Add(cell);
        }
        parent.Children.Add(grid);
    }

    void FillDraftFields(MeasurementItem item)
    {
        var r = item.Roi; _name.Text = item.Name; _layer.Text = string.IsNullOrWhiteSpace(item.Layer) ? "默认图层" : item.Layer;
        _x1.Text = F3(r.X1); _y1.Text = F3(r.Y1); _x2.Text = F3(r.X2); _y2.Text = F3(r.Y2);
        _cx.Text = F3(r.CenterX); _cy.Text = F3(r.CenterY); _radius.Text = F3(r.Radius);
        _start.Text = F3(r.StartAngleDegrees); _end.Text = F3(r.EndAngleDegrees);
        _width.Text = F3(r.SearchWidth); _threshold.Text = F3(item.EdgeThreshold);
        SyncSlidersFromText();
        _caliperCount.Text = (item.CaliperCount <= 0 ? 64 : item.CaliperCount).ToString(CultureInfo.InvariantCulture);
        _caliperWidth.Text = F3(item.CaliperWidth <= 0 ? 2.0 : item.CaliperWidth);
        _edgeSigma.Text = F3(item.EdgeSigma <= 0 ? 1.0 : item.EdgeSigma);
        _outlierDistance.Text = F3(item.OutlierDistanceThreshold <= 0 ? 2.0 : item.OutlierDistanceThreshold);
        _ignorePointCount.Text = Math.Max(0, item.IgnorePointCount).ToString(CultureInfo.InvariantCulture);
        _minScore.Text = F3(item.MinScore <= 0 ? 0.35 : item.MinScore);
        _minCoverage.Text = F3(item.MinCoverage < 0 ? 0.35 : item.MinCoverage);
        _micAccuracy.Text = F6(item.MicAccuracy);
        _nominal.Text = F6(item.Nominal); _lower.Text = F6(item.LowerTolerance); _upper.Text = F6(item.UpperTolerance); _valueOffset.Text = F6(item.ValueOffset);
        _manualMode.IsChecked = item.ManualMeasurement;
        _sampleCount.Text = item.SampleCount.ToString(CultureInfo.InvariantCulture);
        _minimumSamples.Text = item.MinimumSamples.ToString(CultureInfo.InvariantCulture);
        _sigma.Text = F3(item.ProfileSigma); _spacing.Text = F3(item.MinimumFeatureSpacing);
        _expectedPitchCount.Text = Math.Max(0, item.ExpectedPitchCount).ToString(CultureInfo.InvariantCulture);
        _missingToothRatio.Text = F3(item.MissingToothRatio <= 1.0 ? 1.5 : item.MissingToothRatio);
        _circularFullCircle.IsChecked = item.CircularFullCircle;
        _evaluateCount.IsChecked = item.EvaluateCount;
        _limitToExpectedCount.IsChecked = item.LimitToExpectedCount;
        _detectMissingTooth.IsChecked = item.DetectMissingTooth;
        _solution.Text = item.SolutionIndex.ToString(CultureInfo.InvariantCulture);
        _constructionRadius.Text = F3(item.ConstructionRadius); _lineLength.Text = F3(item.LineLength);
        _constructionAngle.Text = F3(item.ConstructionAngleDegrees);
        _enableBurrCheck.IsChecked = item.EnableBurrCheck;
        _burrThresholdPx.Text = F3(item.BurrThresholdPx <= 0 ? 2.5 : item.BurrThresholdPx);
        _burrMinCount.Text = Math.Max(1, item.BurrMinCount).ToString(CultureInfo.InvariantCulture);
        _targetX.Text = F3(item.TargetX); _targetY.Text = F3(item.TargetY);
        _formulaBox.Text = item.Formula ?? "";
        _evaluate.IsChecked = item.EvaluateTolerance;
        _evalLower.IsChecked = item.EvaluateLowerTolerance;
        _evalUpper.IsChecked = item.EvaluateUpperTolerance;
        _evaluateEach.IsChecked = item.EvaluateEachSample;
    }

    static bool CircleLike(MeasurementKind kind) => MeasurementCatalog.IsCircleKind(kind) || MeasurementCatalog.IsArcKind(kind);
    static bool MetrologyCaliperLike(MeasurementKind kind) => kind is MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.PeakLine or MeasurementKind.PeakCircle;
    static bool ProfileLike(MeasurementKind kind) => kind is MeasurementKind.EdgeWidth or MeasurementKind.CenterLine or MeasurementKind.LinearPitch or MeasurementKind.CircularPitch;
    static bool NeedsB(MeasurementKind kind) => kind is MeasurementKind.Distance or MeasurementKind.Angle or MeasurementKind.Midpoint or MeasurementKind.Intersection or MeasurementKind.ParallelLine or MeasurementKind.PerpendicularLine or MeasurementKind.TangentLine or MeasurementKind.TangentCircle or MeasurementKind.CombineLine or MeasurementKind.CombineCircle or MeasurementKind.Parallelism or MeasurementKind.Perpendicularity or MeasurementKind.Concentricity or MeasurementKind.Symmetry or MeasurementKind.MidCircle or MeasurementKind.Thickness or MeasurementKind.CornerRadius or MeasurementKind.Chamfer or MeasurementKind.Slot;
    static bool IsMultiRefKind(MeasurementKind kind) => kind is MeasurementKind.ApproxLine or MeasurementKind.ApproxCircle;
    static bool SupportsBurrCheck(MeasurementKind kind) => kind is MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.PeakLine or MeasurementKind.PeakCircle or MeasurementKind.CombineLine or MeasurementKind.CombineCircle;
    static void Visible(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    void KindChanged()
    {
        if (_updating || _kind.SelectedValue is not MeasurementKind kind) return;
        var sameKind = _displayedKind == kind;
        var initial = _displayedKind is null;
        var oldA = (_a.SelectedItem as MeasurementItem)?.Id;
        var oldB = (_b.SelectedItem as MeasurementItem)?.Id;
        var oldC = (_c.SelectedItem as MeasurementItem)?.Id;
        var oldMode = _mode.SelectedValue as string;
        var oldTransition = _transition.SelectedValue as string;
        var oldSelection = _selection.SelectedValue as string;
        var oldPattern = _pitchPattern.SelectedValue as string;
        var oldPitchType = _pitchMeasureType.SelectedValue as string;
        var oldMeasureSelect = _measureSelect.SelectedValue as string;
        var oldFitMethod = _fitMethod.SelectedValue as string;
        var oldFormulaUnit = _formulaUnit.SelectedValue as string;
        var oldMatCond = _materialCondition.SelectedValue as string;
        var oldMatFeature = _materialFeatureType.SelectedValue as string;
        var oldSizeRef = (_sizeReference.SelectedItem as MeasurementItem)?.Id;
        _updating = true;

        var unitLabel = _program.Calibration.Method == "none" ? "px（未标定）" : _program.Calibration.Unit;
        _headerSub.Text = $"{MeasurementCatalog.KindLabel(kind)}  |  单位：{unitLabel}";

        if (!_editing && !initial && !sameKind) _name.Text = MeasurementCatalog.KindLabel(kind);
        if (!_editing && initial) _name.Text = Item.Name;

        var isDirect = MeasurementCatalog.IsDirect(kind);
        var isCircularRoi = kind is MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.CircularPitch or MeasurementKind.PeakCircle;
        var isCaliper = MetrologyCaliperLike(kind);
        var isProfile = ProfileLike(kind);

        // Dynamically show/hide tabs so derived tools never show irrelevant edge/algorithm tabs!
        _tabEdge.Visibility = isDirect ? Visibility.Visible : Visibility.Collapsed;
        _tabEdge.Header = MeasurementCatalog.IsPitchKind(kind) ? "② 边缘与节距" : isProfile ? "② 边缘与宽度" : "② 边缘检测";
        _tabExpert.Visibility = isCaliper || isProfile ? Visibility.Visible : Visibility.Collapsed;
        if (_tabs.SelectedItem is TabItem selTab && selTab.Visibility != Visibility.Visible)
            _tabs.SelectedItem = _tabBasic;

        Visible(_direct, isDirect);
        Visible(_scan, isDirect && !isCircularRoi);
        Visible(_circle, isCircularRoi);
        Visible(_circularFullCircle, kind == MeasurementKind.CircularPitch);
        Visible(_arcAngles, kind == MeasurementKind.Arc || (kind == MeasurementKind.CircularPitch && _circularFullCircle.IsChecked != true));
        Visible(_measureSelectRow, isCaliper);
        Visible(_caliperPanel, isCaliper || isProfile);
        Visible(_burrPanel, SupportsBurrCheck(kind));
        Visible(_references, (MeasurementCatalog.IsDerived(kind) && kind != MeasurementKind.Calculation && !IsMultiRefKind(kind)) || kind == MeasurementKind.GaugeLine);
        Visible(_multiRefPanel, IsMultiRefKind(kind));
        Visible(_anglePanel, kind is MeasurementKind.PointAngleLine or MeasurementKind.CircleCross);
        Visible(_threadPanel, kind == MeasurementKind.Thread);
        Visible(_referenceB, NeedsB(kind));
        Visible(_positionPanel, kind == MeasurementKind.Position);
        Visible(_materialPanel, MeasurementCatalog.IsGeometricTolerance(kind) && kind is not (MeasurementKind.Circularity or MeasurementKind.Profile));
        Visible(_formulaPanel, kind == MeasurementKind.Calculation);
        Visible(_profile, isProfile);
        Visible(_pairSettings, kind is MeasurementKind.EdgeWidth or MeasurementKind.CenterLine);
        Visible(_pitchSettings, MeasurementCatalog.IsPitchKind(kind));
        Visible(_evaluateEach, kind is MeasurementKind.EdgeWidth or MeasurementKind.LinearPitch or MeasurementKind.CircularPitch);
        Visible(_tangency, kind is MeasurementKind.TangentLine or MeasurementKind.TangentCircle or MeasurementKind.PointAngleLine or MeasurementKind.GaugeLine);

        _scanLabel.Text = kind switch
        {
            MeasurementKind.EdgeWidth or MeasurementKind.CenterLine => "卡尺布置路径（沿此线布置法向扫描）",
            MeasurementKind.LinearPitch => "节距扫描路径（沿此线检测同极性边缘）",
            _ when MeasurementCatalog.IsRectDirect(kind) => "参考图矩形检测区域（左上角 X1,Y1 → 右下角 X2,Y2）",
            _ => "参考图扫描区域"
        };
        _referenceALabel.Text = kind switch
        {
            MeasurementKind.TangentLine => "引用 A：圆或圆弧",
            MeasurementKind.TangentCircle => "引用 A：第一条直线",
            MeasurementKind.CombineLine => "结合直线 A（第 1 段直线）",
            MeasurementKind.CombineCircle => "结合圆/弧 A（第 1 段圆/圆弧）",
            MeasurementKind.Straightness => "被测直线 A（含实测边缘点）",
            MeasurementKind.Circularity => "被测圆/圆弧 A（含实测边缘点）",
            MeasurementKind.Parallelism or MeasurementKind.Perpendicularity => "被测直线 A",
            MeasurementKind.Position => "被测要素 A（点/圆心）",
            MeasurementKind.Concentricity => "被测圆/圆弧 A",
            MeasurementKind.Symmetry => "被测要素 A",
            MeasurementKind.CornerRadius => "构成角 R 的第 1 条直线 A",
            MeasurementKind.Chamfer => "构成 C 面的第 1 条直线 A",
            MeasurementKind.Slot => "槽孔第 1 条平行直边 A",
            _ => "引用要素 A"
        };
        _referenceBLabel.Text = kind switch
        {
            MeasurementKind.TangentLine => "引用 B：点、圆或圆弧",
            MeasurementKind.TangentCircle => "引用 B：第二条直线",
            MeasurementKind.CombineLine => "结合直线 B（第 2 段直线）",
            MeasurementKind.CombineCircle => "结合圆/弧 B（第 2 段圆/圆弧）",
            MeasurementKind.Parallelism or MeasurementKind.Perpendicularity => "基准直线 B",
            MeasurementKind.Concentricity => "基准圆/圆弧/点 B",
            MeasurementKind.Symmetry => "基准直线 B（或双要素对称时的第二要素 B）",
            MeasurementKind.CornerRadius => "构成角 R 的第 2 条直线 B",
            MeasurementKind.Chamfer => "构成 C 面的第 2 条直线 B",
            MeasurementKind.Slot => "槽孔第 2 条平行直边 B",
            _ => "引用要素 B"
        };
        _referenceCLabel.Text = kind switch
        {
            MeasurementKind.Symmetry => "基准直线 C（双要素对称模式）",
            MeasurementKind.CombineLine => "结合直线 C（可选第 3 段直线）",
            MeasurementKind.CombineCircle => "结合圆/弧 C（可选第 3 段圆/圆弧）",
            _ => "半径引用测量 C（直接使用测量值作为 R）"
        };

        var geometry = _program.Items.Where(i => i.Id != Item.Id && MeasurementCatalog.CanReferenceGeometry(i.Kind)).ToList();
        IEnumerable<MeasurementItem> aChoices = kind switch
        {
            MeasurementKind.Angle or MeasurementKind.Intersection or MeasurementKind.ParallelLine or MeasurementKind.PerpendicularLine or MeasurementKind.TangentCircle or MeasurementKind.CombineLine or MeasurementKind.Straightness or MeasurementKind.Parallelism or MeasurementKind.Perpendicularity or MeasurementKind.GaugeLine or MeasurementKind.CornerRadius or MeasurementKind.Chamfer or MeasurementKind.Slot => geometry.Where(i => MeasurementCatalog.IsLineKind(i.Kind)),
            MeasurementKind.CircleCenter or MeasurementKind.TangentLine or MeasurementKind.CombineCircle or MeasurementKind.Circularity or MeasurementKind.Concentricity or MeasurementKind.MidCircle or MeasurementKind.CircleCross => geometry.Where(i => CircleLike(i.Kind)),
            MeasurementKind.Thickness => geometry.Where(i => CircleLike(i.Kind) || MeasurementCatalog.IsLineKind(i.Kind)),
            _ => geometry
        };
        var symMode = initial ? Item.ValueMode : oldMode;
        IEnumerable<MeasurementItem> bChoices = kind switch
        {
            MeasurementKind.Angle or MeasurementKind.Intersection or MeasurementKind.TangentCircle or MeasurementKind.CombineLine or MeasurementKind.Parallelism or MeasurementKind.Perpendicularity or MeasurementKind.CornerRadius or MeasurementKind.Chamfer or MeasurementKind.Slot => geometry.Where(i => MeasurementCatalog.IsLineKind(i.Kind)),
            MeasurementKind.CombineCircle or MeasurementKind.MidCircle => geometry.Where(i => CircleLike(i.Kind)),
            MeasurementKind.TangentLine or MeasurementKind.Concentricity => geometry.Where(i => CircleLike(i.Kind) || MeasurementCatalog.IsPointKind(i.Kind)),
            MeasurementKind.Thickness => geometry.Where(i => CircleLike(i.Kind) || MeasurementCatalog.IsLineKind(i.Kind)),
            MeasurementKind.Symmetry when symMode != "pair-to-datum" => geometry.Where(i => MeasurementCatalog.IsLineKind(i.Kind)),
            _ => geometry
        };
        IEnumerable<MeasurementItem> cChoices = kind switch
        {
            MeasurementKind.Symmetry or MeasurementKind.CombineLine => geometry.Where(i => MeasurementCatalog.IsLineKind(i.Kind)),
            MeasurementKind.CombineCircle => geometry.Where(i => CircleLike(i.Kind)),
            _ => _program.Items.Where(i => i.Id != Item.Id && !MeasurementCatalog.IsReferenceItem(i) && i.Kind != MeasurementKind.Angle)
        };
        SetReferences(_a, aChoices, initial ? Item.ReferenceA : oldA, kind == MeasurementKind.GaugeLine || (initial && _editing), allowNone: kind == MeasurementKind.GaugeLine);
        SetReferences(_b, bChoices, initial ? Item.ReferenceB : oldB, initial && _editing);
        SetReferences(_c, cChoices, initial ? Item.ReferenceC : oldC, kind is MeasurementKind.CombineLine or MeasurementKind.CombineCircle || (initial && _editing), allowNone: kind is MeasurementKind.CombineLine or MeasurementKind.CombineCircle);
        if (IsMultiRefKind(kind)) PopulateMultiRefChecklist(geometry);
        if (kind == MeasurementKind.Thread) PopulateThreadStandards();

        var sizeChoices = _program.Items.Where(i => i.Id != Item.Id && i.Kind is MeasurementKind.Circle or MeasurementKind.CombineCircle or MeasurementKind.PeakCircle or MeasurementKind.EdgeWidth or MeasurementKind.Slot).ToList();
        SetReferences(_sizeReference, sizeChoices, initial ? Item.SizeReferenceId : oldSizeRef, true, allowNone: true);
        SetChoices(_materialCondition, [new("RFS", "RFS · 独立原则（无实体补偿）"), new("MMC", "MMC Ⓜ · 最大实体要求（自动计算补偿公差）"), new("LMC", "LMC Ⓛ · 最小实体要求（自动计算补偿公差）")], initial ? (string.IsNullOrEmpty(Item.MaterialCondition) ? "RFS" : Item.MaterialCondition) : oldMatCond, initial && _editing, "RFS");
        SetChoices(_materialFeatureType, [new("internal", "内孔 / 内槽（尺寸增大 → MMC 放宽公差）"), new("external", "外轴 / 外宽（尺寸减小 → MMC 放宽公差）")], initial ? (string.IsNullOrEmpty(Item.MaterialFeatureType) ? "internal" : Item.MaterialFeatureType) : oldMatFeature, initial && _editing, "internal");
        var matActive = (_materialCondition.SelectedValue as string) is "MMC" or "LMC";
        _sizeReference.IsEnabled = matActive;
        _materialFeatureType.IsEnabled = matActive;

        var modes = kind switch
        {
            MeasurementKind.Circle => new[] { new ModeChoice("diameter", "拟合直径 (∅)"), new ModeChoice("radius", "拟合半径 (R)"), new ModeChoice("maximum-inscribed", "最大内切圆直径（MIC · 内孔）"), new ModeChoice("minimum-circumscribed", "最小外接圆直径（MCC · 外轴）") },
            MeasurementKind.CombineCircle => new[] { new ModeChoice("diameter", "结合拟合直径 (∅)"), new ModeChoice("radius", "结合拟合半径 (R)") },
            MeasurementKind.Straightness or MeasurementKind.Circularity => new[] { new ModeChoice("minimum-zone", "最小区域（MZ 推荐）"), new ModeChoice("fitted-reference", kind == MeasurementKind.Straightness ? "拟合直线（法向峰谷差）" : "拟合圆心（径向峰谷差）") },
            MeasurementKind.Arc or MeasurementKind.CornerRadius => new[] { new ModeChoice("radius", "半径 R") },
            MeasurementKind.Distance => new[] { new ModeChoice("euclidean", "中心距 / 要素间距离"), new ModeChoice("minimum", "最小距离（壁厚 / 最小间隙）"), new ModeChoice("maximum", "最大跨距（外径跨距）"), new ModeChoice("x", "沿基准 X 轴投影"), new ModeChoice("y", "沿基准 Y 轴投影") },
            MeasurementKind.Angle => new[] { new ModeChoice("acute", "锐角（0～90°）"), new ModeChoice("obtuse", "钝角（90～180°）") },
            MeasurementKind.TangentLine => new[] { new ModeChoice("external", "外切线 / 点到圆切线"), new ModeChoice("internal", "两圆内公切线") },
            MeasurementKind.TangentCircle => new[] { new ModeChoice("fixed-radius", "输入半径 R"), new ModeChoice("reference-radius", "引用测量值作为 R") },
            MeasurementKind.EdgeWidth => new[] { new ModeChoice("average", "平均宽度"), new ModeChoice("maximum", "最大宽度（粗细）"), new ModeChoice("minimum", "最小宽度（粗细）") },
            MeasurementKind.Position => new[] { new ModeChoice("diameter", "∅ 位置度（2×径向偏移）"), new ModeChoice("radial", "径向偏移距离") },
            MeasurementKind.Symmetry => new[] { new ModeChoice("center-to-datum", "单要素相对基准直线 B"), new ModeChoice("pair-to-datum", "双要素 (A,B) 中点相对基准直线 C") },
            MeasurementKind.ExtremePoint => new[] { new ModeChoice("top", "最上点 (最小 Y)"), new ModeChoice("bottom", "最下点 (最大 Y)"), new ModeChoice("left", "最左点 (最小 X)"), new ModeChoice("right", "最右点 (最大 X)") },
            MeasurementKind.Chamfer => new[] { new ModeChoice("c-size", "C 值（倒角直角边长）"), new ModeChoice("length", "倒角斜边长"), new ModeChoice("angle", "倒角角度 (°)") },
            MeasurementKind.Slot => new[] { new ModeChoice("length", "槽总长 L"), new ModeChoice("width", "槽宽 W"), new ModeChoice("center-distance", "两端圆心距 C"), new ModeChoice("radius", "端圆弧半径 R") },
            MeasurementKind.AreaPerimeter => new[] { new ModeChoice("area", "闭合面积"), new ModeChoice("perimeter", "闭合周长") },
            MeasurementKind.Profile => new[] { new ModeChoice("best-fit", "最佳匹配 DXF 轮廓比对"), new ModeChoice("fixed", "固定叠加 DXF 比对") },
            MeasurementKind.ApproxCircle or MeasurementKind.MidCircle => new[] { new ModeChoice("diameter", "直径 (∅)"), new ModeChoice("radius", "半径 (R)") },
            MeasurementKind.PeakLine => new[] { new ModeChoice("max", "最外侧峰值线 (Max)"), new ModeChoice("min", "最内侧谷值线 (Min)") },
            MeasurementKind.PeakCircle => new[] { new ModeChoice("minimum-circumscribed", "最小外接圆 (MCC)"), new ModeChoice("maximum-inscribed", "最大内切圆 (MIC)") },
            MeasurementKind.Thickness => new[] { new ModeChoice("radial", "径向壁厚 / 平均厚度"), new ModeChoice("diameter-diff", "内外径差 (D1 - D2)"), new ModeChoice("minimum", "最小壁厚"), new ModeChoice("maximum", "最大壁厚") },
            MeasurementKind.CircleCross => new[] { new ModeChoice("diameter", "圆径十字直径"), new ModeChoice("x-span", "沿基准 X 轴跨距"), new ModeChoice("y-span", "沿基准 Y 轴跨距"), new ModeChoice("angle-span", "指定角度方向跨距") },
            MeasurementKind.Thread => new[] { new ModeChoice("major", "螺纹大径 (顶径)"), new ModeChoice("pitch-diameter", "螺纹中径"), new ModeChoice("minor", "螺纹小径 (底径)"), new ModeChoice("pitch", "螺距 P"), new ModeChoice("flank-angle", "牙型角 (°)") },
            MeasurementKind.GaugeLine => new[] { new ModeChoice("offset", "偏移参考规线"), new ModeChoice("width", "规线跨边宽度测量") },
            _ => new[] { new ModeChoice("default", "默认") }
        };
        var modeValue = initial ? Item.ValueMode : oldMode;
        if (string.IsNullOrEmpty(modeValue) || modeValue == "default")
        {
            modeValue = kind is MeasurementKind.Straightness or MeasurementKind.Circularity
                ? (Item.Kind == kind && _editing ? "fitted-reference" : "minimum-zone")
                : modes[0].Value;
        }
        SetChoices(_mode, modes, modeValue, initial && _editing, "自定义方式");
        Visible(_modePanel, _mode.Items.Count > 1);

        SetChoices(_formulaUnit, [new("auto", "跟随标定单位"), new("mm", "mm"), new("px", "px"), new("°", "度 (°)"), new("mm²", "mm²"), new("none", "无单位")], initial ? (string.IsNullOrEmpty(Item.FormulaUnit) ? "auto" : Item.FormulaUnit) : oldFormulaUnit, initial && _editing, "跟随标定单位");
        var transitions = MeasurementCatalog.IsPitchKind(kind)
            ? new[] { new ModeChoice("positive", "暗 → 明"), new ModeChoice("negative", "明 → 暗") }
            : new[] { new ModeChoice("all", "任意边缘"), new ModeChoice("positive", "暗 → 明"), new ModeChoice("negative", "明 → 暗") };
        SetChoices(_transition, transitions, initial ? Item.EdgeTransition : oldTransition, initial && _editing, "未支持的边缘极性");
        SetChoices(_measureSelect, [
            new("nearest", "中心附近优先（防窄边跳边）"),
            new("first", "首边缘优先（沿扫描方向）"),
            new("last", "末边缘优先（沿扫描方向）"),
            new("strongest", "最强边缘优先"),
            new("all", "全部边缘点")
        ], initial ? (string.IsNullOrEmpty(Item.MeasureSelect) ? "all" : Item.MeasureSelect) : oldMeasureSelect, initial && _editing, "未支持的边缘选择");
        SetChoices(_fitMethod, [
            new("ransac", "自动离群剔除（RANSAC · 推荐）"),
            new("huber", "平滑加权拟合（Huber · 边缘清晰）"),
            new("tukey", "强抗噪加权（Tukey · 毛刺/反光）")
        ], initial ? (string.IsNullOrEmpty(Item.FitMethod) ? "ransac" : Item.FitMethod) : oldFitMethod, initial && _editing, "未支持的拟合方式");
        SetChoices(_selection, [new("first", "第一组成对边缘"), new("last", "最后一组成对边缘"), new("strongest", "边缘强度最大的一组")], initial ? Item.SelectionMode : oldSelection, initial && _editing, "未支持的边缘选择");
        var patternValue = initial ? Item.PitchPattern : oldPattern;
        if (!_editing && string.IsNullOrEmpty(patternValue)) patternValue = "positive";
        SetChoices(_pitchPattern, [new("", "沿用旧单极性设定"), new("all", "全边缘间"), new("positive", "暗 → 明边缘间"), new("negative", "明 → 暗边缘间"), new("black-width", "黑宽度"), new("white-width", "白宽度"), new("black-center", "黑中心间"), new("white-center", "白中心间")], patternValue, initial && _editing, "未支持的节距图样");
        SetChoices(_pitchMeasureType, [new("single", "单节距（平均与逐段最大/最小）"), new("cumulative", "累积节距误差 Fp（总范围，≥0）"), new("partial-cumulative", "部分累积节距误差（有符号累积偏差）"), new("angle", "节距角度（直线倾斜角 / 圆周中心角 °）")], initial ? (string.IsNullOrEmpty(Item.PitchMeasureType) ? "single" : Item.PitchMeasureType) : oldPitchType, initial && _editing, "单节距");

        var supportsManual = kind is MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.Point;
        Visible(_manualMode, supportsManual);
        if (!supportsManual) _manualMode.IsChecked = false;
        _displayedKind = kind;
        _updating = false;
        UpdateTangencyVisibility();
        UpdatePitchVisibility();
        UpdatePrecisionVisibility();
        UpdateManualModeUi();
        UpdateEdgeDigest();
    }

    void UpdateManualModeUi()
    {
        if (_kind.SelectedValue is not MeasurementKind kind) return;
        var canManual = kind is MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.Point;
        var manualOn = canManual && _manualMode.IsChecked == true;
        var gaugeWidthOn = kind == MeasurementKind.GaugeLine && (_mode.SelectedValue as string) == "width";
        var canEvalTol = !MeasurementCatalog.IsReferenceKind(kind) || (kind == MeasurementKind.Line && manualOn) || gaugeWidthOn;
        _evaluate.IsEnabled = canEvalTol;
        if (!canEvalTol) _evaluate.IsChecked = false;
        Visible(_tolReferenceNote, !canEvalTol);
        Visible(_tolEditablePanel, canEvalTol);
        UpdateIso286Visibility(kind, canEvalTol);
        _edgeCoreControls.IsEnabled = !manualOn;
        _widthSlider.IsEnabled = _width.IsEnabled = !manualOn;
        _thresholdSlider.IsEnabled = _threshold.IsEnabled = !manualOn;
        var showChart = _previewContext?.SampleEdgeProfile is not null && !manualOn && kind is MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc;
        Visible(_edgeChartCard, showChart);
        UpdateToleranceSidesEnabled();
    }

    private static readonly MeasurementItem OptionalBlankItem = new() { Id = "", Name = "（不使用 / 留空）" };

    static void SetReferences(ComboBox combo, IEnumerable<MeasurementItem> source, string? id, bool keepMissing, bool allowNone = false)
    {
        var items = source.ToList();
        if (allowNone) items.Insert(0, OptionalBlankItem);
        combo.ItemsSource = items;
        if (allowNone && string.IsNullOrEmpty(id))
            combo.SelectedItem = OptionalBlankItem;
        else
            combo.SelectedItem = items.FirstOrDefault(i => i.Id == id);
        if (combo.SelectedItem is null && !keepMissing && items.Count > 0) combo.SelectedIndex = 0;
    }
    static void SetChoices(ComboBox combo, IReadOnlyList<ModeChoice> choices, string? value, bool preserve, string unknownLabel)
    {
        var list = choices.ToList();
        if (preserve && value is not null && !list.Any(c => c.Value == value))
            list.Insert(0, new ModeChoice(value, value.Length == 0 ? unknownLabel : unknownLabel + "：" + value));
        combo.ItemsSource = list;
        combo.SelectedValue = list.Any(c => c.Value == value) ? value : list.FirstOrDefault()?.Value;
    }
    void PopulateMultiRefChecklist(IReadOnlyList<MeasurementItem> geometry)
    {
        var currentSelected = _multiRefsList.Items.OfType<CheckBox>().Where(cb => cb.IsChecked == true).Select(cb => cb.Tag as string).Where(s => !string.IsNullOrEmpty(s)).Cast<string>().ToHashSet(StringComparer.Ordinal);
        if (currentSelected.Count == 0 && Item.ReferenceIds is { Count: > 0 })
            currentSelected = Item.ReferenceIds.ToHashSet(StringComparer.Ordinal);
        _multiRefsList.Items.Clear();
        var candidates = geometry.Where(i => MeasurementCatalog.IsPointKind(i.Kind) || CircleLike(i.Kind)).ToList();
        foreach (var c in candidates)
        {
            _multiRefsList.Items.Add(new CheckBox
            {
                Content = $"{c.Name}（{MeasurementCatalog.KindLabel(c.Kind).Split('·')[0].Split('（')[0].Trim()}）",
                Tag = c.Id,
                IsChecked = currentSelected.Contains(c.Id),
                Margin = new Thickness(2, 2, 2, 2),
                FontSize = 11.5
            });
        }
    }

    void PopulateThreadStandards()
    {
        var choices = new List<ModeChoice> { new("", "不套用标准（手动设定公差）") };
        foreach (var spec in ThreadToleranceCatalog.All)
            choices.Add(new ModeChoice(spec.Code, $"{spec.Code}（{(spec.IsExternal ? "外螺纹" : "内螺纹")} P={spec.PitchMm:0.##}mm）"));
        SetChoices(_threadStandard, choices, Item.ThreadStandard ?? "", false, "不套用标准");
    }

    void ApplyThreadStandardTolerance()
    {
        var code = _threadStandard.SelectedValue as string;
        var mode = _mode.SelectedValue as string ?? "major";
        var band = ThreadToleranceCatalog.GetToleranceBandEx(code, mode);
        if (band is null) { UiDialog.Show(this, "请先在上方下拉框选择一个 ISO 公制螺纹规格。", "螺纹公差套用"); return; }
        var scale = 1.0;
        if (mode != "flank-angle")
        {
            if (_program.Calibration.Method == "none")
            {
                UiDialog.Show(this,
                    "当前程序尚未标定（测量单位为 px），不能将基于毫米 (mm) 的 ISO 965 螺纹公差直接应用到像素尺寸。\n请先完成光学标定后再套用螺纹标准公差。",
                    "未标定单位禁止套用", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            scale = ToleranceTableStore.UnitScaleFromMm(_program.Calibration.Unit);
        }
        _nominal.Text = F6(Math.Round(band.Value.Nominal * scale, 5));
        _lower.Text = F6(Math.Round(band.Value.LowerTolerance * scale, 5));
        _upper.Text = F6(Math.Round(band.Value.UpperTolerance * scale, 5));
        _evaluate.IsChecked = true;
        _evalLower.IsChecked = true;
        _evalUpper.IsChecked = band.Value.EvaluateUpper;
        UpdateToleranceSidesEnabled();
    }

    void UpdateTangencyVisibility()
    {
        if (_kind.SelectedValue is not MeasurementKind kind) return;
        var referenceRadius = kind == MeasurementKind.TangentCircle && _mode.SelectedValue as string == "reference-radius";
        var pairSymmetry = kind == MeasurementKind.Symmetry && _mode.SelectedValue as string == "pair-to-datum";
        var combineOptionalC = kind is MeasurementKind.CombineLine or MeasurementKind.CombineCircle;
        Visible(_referenceC, referenceRadius || pairSymmetry || combineOptionalC);
        Visible(_fixedRadius, (kind == MeasurementKind.TangentCircle && !referenceRadius) || kind == MeasurementKind.GaugeLine);
        Visible(_tangentLength, kind is MeasurementKind.TangentLine or MeasurementKind.PointAngleLine);
        var showSolution = kind is MeasurementKind.TangentLine or MeasurementKind.TangentCircle or MeasurementKind.GaugeLine;
        Visible(_solutionLabel, showSolution);
        Visible(_solution, showSolution);
        _fixedRadiusLabel.Text = kind == MeasurementKind.GaugeLine ? "规线偏移距离（当前世界单位）" : "相切圆半径 R（当前世界单位）";
        _tangentLengthLabel.Text = kind == MeasurementKind.PointAngleLine ? "射线显示长度（当前世界单位）" : "切线显示长度（当前世界单位）";
        _solutionLabel.Text = kind == MeasurementKind.TangentCircle ? "构造解编号（0～3；对应两线四个方位）"
            : kind == MeasurementKind.GaugeLine ? "偏移方向编号（0 = 正法向，1 = 负法向）"
            : "构造解编号（0 或 1）";
        if (kind == MeasurementKind.Symmetry)
        {
            var geomAll = _program.Items.Where(i => i.Id != Item.Id && MeasurementCatalog.CanReferenceGeometry(i.Kind)).ToList();
            var bList = pairSymmetry ? geomAll : geomAll.Where(i => MeasurementCatalog.IsLineKind(i.Kind)).ToList();
            var curB = (_b.SelectedItem as MeasurementItem)?.Id;
            SetReferences(_b, bList, curB, _editing);
        }
    }

    void UpdatePitchVisibility()
    {
        if (_kind.SelectedValue is not MeasurementKind kind) return;
        var pitch = MeasurementCatalog.IsPitchKind(kind);
        var isWidth = kind == MeasurementKind.EdgeWidth;
        var pitchType = _pitchMeasureType.SelectedValue as string ?? "single";
        Visible(_transitionSettings, !pitch || string.IsNullOrEmpty(_pitchPattern.SelectedValue as string));
        Visible(_arcAngles, kind == MeasurementKind.Arc || (kind == MeasurementKind.CircularPitch && _circularFullCircle.IsChecked != true));
        _evaluateEach.IsEnabled = isWidth || (pitch && pitchType != "cumulative");
        if (pitch && pitchType == "cumulative") _evaluateEach.IsChecked = false;
        _evaluateEach.Content = isWidth
            ? "启用逐卡尺公差判定（任一卡尺超差即 NG）"
            : pitchType == "partial-cumulative"
                ? "逐段检查部分累积偏差上下限"
                : "最大 / 最小值参与判定（逐段检查）";
        if (pitch)
        {
            _evaluate.Content = pitchType switch
            {
                "cumulative" => "总累积节距误差 Fp 参与判定（上限取上偏差）",
                "partial-cumulative" => "最终部分累积误差参与判定（使用上下偏差）",
                _ => "平均值参与判定"
            };
        }
        else _evaluate.Content = "启用公差判定";
        UpdateIso286Visibility(kind, _evaluate.IsEnabled);
    }

    void UpdateToleranceSidesEnabled()
    {
        var on = _evaluate.IsEnabled && _evaluate.IsChecked == true;
        _evalLower.IsEnabled = on;
        _evalUpper.IsEnabled = on;
        _lower.IsEnabled = !on || _evalLower.IsChecked == true;
        _upper.IsEnabled = !on || _evalUpper.IsChecked == true;
    }

    void UpdatePrecisionVisibility()
    {
        if (_kind.SelectedValue is not MeasurementKind kind) return;
        var mode = _mode.SelectedValue as string;
        var mic = kind is MeasurementKind.Circle or MeasurementKind.PeakCircle && mode == "maximum-inscribed";
        var mcc = kind is MeasurementKind.Circle or MeasurementKind.PeakCircle && mode == "minimum-circumscribed";
        Visible(_fitPanel, !mic && !mcc && MetrologyCaliperLike(kind));
        Visible(_micPanel, mic);
        _help.Text = mic ? "沿孔壁布置一周卡尺，输出内孔最大内切圆（MIC）直径。"
            : mcc ? "沿外轴轮廓布置一周卡尺，输出外轴最小外接圆（MCC）直径。"
            : Help(kind);
        if (kind is not (MeasurementKind.Straightness or MeasurementKind.Circularity)) return;

        var references = _program.Items.Where(i => i.Id != Item.Id && (kind == MeasurementKind.Straightness
            ? MeasurementCatalog.IsLineKind(i.Kind)
            : CircleLike(i.Kind)));
        SetReferences(_a, references, (_a.SelectedItem as MeasurementItem)?.Id, _editing);
    }

    static string Help(MeasurementKind kind) => kind switch
    {
        MeasurementKind.Point => "扫描线穿过目标边缘，提取离扫描中心最近的亚像素边缘点（参考点，无公差）。",
        MeasurementKind.Line => "沿待测直边提取亚像素边缘并拟合直线，常用于基准、距离、夹角等后续测量。",
        MeasurementKind.Circle => "沿待测圆轮廓布置搜索环，拟合圆直径、半径、最大内切圆或最小外接圆。",
        MeasurementKind.Arc => "提取指定角度扇区内的圆弧边缘并拟合半径 R（0° 向右，逆时针为正）。",
        MeasurementKind.EdgeWidth => "沿路径布置多道法向卡尺测量两侧宽度，支持平均/最大/最小及逐段公差判定。",
        MeasurementKind.CenterLine => "提取两侧成对边缘的中点并拟合中心线（辅助参考线，不作尺寸公差判定）。",
        MeasurementKind.LinearPitch => "沿扫描路径检测连续重复边缘，计算单节距、累积节距误差 Fp、齿数及缺齿。",
        MeasurementKind.CircularPitch => "沿圆周或圆弧测量弧长节距，支持整圆闭合、齿数判定与缺齿检测。",
        MeasurementKind.Angle => "计算两条已测直线的夹角（锐角 0～90° 或钝角 90～180°）。",
        MeasurementKind.Distance => "测量两要素的中心距、最小间隙/壁厚、最大跨距，或沿基准 X/Y 轴投影距离。",
        MeasurementKind.ParallelLine or MeasurementKind.PerpendicularLine => "以 A 为方向参考直线，过要素 B 构造平行或垂直参考辅助线。",
        MeasurementKind.TangentLine => "由圆 A 与点/圆 B 构造外公切线或内公切线。",
        MeasurementKind.TangentCircle => "与两条直线 A、B 相切的辅助圆，可输入固定半径 R 或引用已有测量值。",
        MeasurementKind.CircleCenter => "提取圆或圆弧的拟合圆心作为参考点。",
        MeasurementKind.Midpoint => "取两个几何要素中心的中点作为参考点。",
        MeasurementKind.Intersection => "计算两条直线的交点作为参考点。",
        MeasurementKind.CoordinateX or MeasurementKind.CoordinateY => "输出要素中心在当前基准坐标系下的有符号 X 或 Y 坐标。",
        MeasurementKind.Straightness => "评定已测直线边缘点的真直度（推荐使用 ISO 最小区域 MZ）。",
        MeasurementKind.Circularity => "评定已测圆/圆弧边缘点的真圆度（推荐使用 ISO 最小区域 MZ）。",
        MeasurementKind.Parallelism => "计算直线 A 相对基准直线 B 的平行度公差带宽度。",
        MeasurementKind.Perpendicularity => "计算直线 A 相对基准直线 B 的垂直度公差带宽度。",
        MeasurementKind.Position => "计算要素中心相对理论基准坐标 (X, Y) 的 2D 位置度。",
        MeasurementKind.Concentricity => "计算圆 A 相对基准圆/点 B 的同心度（2×圆心偏心距）。",
        MeasurementKind.Symmetry => "计算单要素或双要素中点相对基准直线的对称度。",
        MeasurementKind.Calculation => "使用 \"项目名称\" 与四则运算/数学函数自定义组合运算结果。",
        MeasurementKind.ExtremePoint => "在矩形框内提取亚像素边缘的最上/最下/最左/最右极值点。",
        MeasurementKind.CombineLine => "将 2～3 段断开的同一直边合并拟合为统一参考直线（跳过中间缺口）。",
        MeasurementKind.CombineCircle => "将 2～3 段同心圆弧合并拟合为一个完整圆并输出直径或半径。",
        MeasurementKind.CornerRadius => "依次选取构成拐角的两条相交直线，自动拟合拐角圆弧半径 R（双线引导）。",
        MeasurementKind.Chamfer => "依次选取构成倒角的两条相交直线，自动拟合倒角斜面并输出 C 值、斜边长或倒角角度（自动识别并排除倒圆角）。",
        MeasurementKind.Slot => "依次选取槽孔两侧的两条平行直边，自动检测两端半圆并输出槽总长 L、槽宽 W、圆心距 C 或端圆弧半径 R。",
        MeasurementKind.AreaPerimeter => "框选闭合轮廓，按标定世界坐标计算面积或周长。",
        MeasurementKind.Profile => "将实测亚像素轮廓与导入的 DXF 理论图纸比对，输出 ISO 轮廓度。",
        MeasurementKind.ApproxLine => "从 2 个及以上圆心或点做最小二乘直线拟合。",
        MeasurementKind.ApproxCircle => "从 3 个及以上圆心或点做最小二乘圆拟合（分度圆 PCD）。",
        MeasurementKind.MidCircle => "由两同心圆构造平均半径与圆心中点的中间圆。",
        MeasurementKind.PointAngleLine => "过指定点/圆心按固定角度构造参考直线。",
        MeasurementKind.PeakLine => "沿锯齿或波浪边缘拟合最外侧/最内侧峰值包络线。",
        MeasurementKind.PeakCircle => "沿不规则轮廓求解最小外接圆 (MCC) 或最大内切圆 (MIC)。",
        MeasurementKind.Thickness => "测量两同心圆壁厚/内外径差，或两平行直边间厚度。",
        MeasurementKind.CircleCross => "测量圆在基准 X/Y 轴或指定角度方向上的圆径十字跨距。",
        MeasurementKind.Thread => "框选螺纹轮廓提取大径/中径/小径/螺距/牙型角，支持一键套用 ISO 公制标准公差。",
        MeasurementKind.GaugeLine => "从基准直线按偏移距离生成虚拟规线，或沿规线测量跨边宽度。",
        _ => "调整参数后在右侧实时预览实际测量效果。"
    };

    /// <summary>The same parse and validation path used by the Apply button; it never displays a modal.</summary>
    internal MeasurementItem ApplyDraftForVerification()
    {
        if (_kind.SelectedValue is not MeasurementKind kind || !Enum.IsDefined(kind)) throw new FormatException("请选择有效工具。");
        if (string.IsNullOrWhiteSpace(_name.Text)) throw new FormatException("请填写项目名称。");
        var trimmedName = _name.Text.Trim();
        if (_program.Items.Any(existing => existing.Id != Item.Id && string.Equals(existing.Name.Trim(), trimmedName, StringComparison.Ordinal)))
            throw new FormatException($"项目名称「{trimmedName}」与现有测量项目重名，请使用唯一名称（以免运算公式引用歧义）。");
        var candidate = Clone(Item);
        candidate.Kind = kind; candidate.Name = trimmedName;
        candidate.Layer = string.IsNullOrWhiteSpace(_layer.Text) ? "默认图层" : _layer.Text.Trim();
        candidate.ValueMode = _mode.SelectedValue as string ?? throw new FormatException("请选择测量方式。");
        candidate.ManualMeasurement = kind is MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.Point && _manualMode.IsChecked == true;
        candidate.EvaluateTolerance = !MeasurementCatalog.IsReferenceItem(candidate) && _evaluate.IsChecked == true;
        candidate.EvaluateLowerTolerance = _evalLower.IsChecked == true;
        candidate.EvaluateUpperTolerance = _evalUpper.IsChecked == true;
        candidate.Nominal = Number(_nominal, "设计值"); candidate.LowerTolerance = Number(_lower, "下偏差"); candidate.UpperTolerance = Number(_upper, "上偏差");
        candidate.ValueOffset = Number(_valueOffset, "补偿值");
        var pitchType = MeasurementCatalog.IsPitchKind(kind) ? (_pitchMeasureType.SelectedValue as string ?? "single") : "single";
        if (candidate.EvaluateTolerance && pitchType != "cumulative" && !candidate.EvaluateLowerTolerance && !candidate.EvaluateUpperTolerance)
            throw new FormatException("启用公差判定时至少须勾选下限或上限之一。");
        if (pitchType != "cumulative" && candidate.EvaluateLowerTolerance && candidate.EvaluateUpperTolerance && candidate.LowerTolerance > candidate.UpperTolerance)
            throw new FormatException("下偏差不得大于上偏差。");
        if (candidate.EvaluateTolerance && pitchType != "cumulative" && candidate.EvaluateLowerTolerance && candidate.EvaluateUpperTolerance && Math.Abs(candidate.UpperTolerance - candidate.LowerTolerance) < 1e-9 && candidate.LowerTolerance > 0)
            throw new FormatException($"下偏差与上偏差均为正数 +{candidate.UpperTolerance:0.####}（区间宽度为 0，必定判 NG）；如需对称公差，请将下偏差设为 -{candidate.UpperTolerance:0.####}。");
        MeasurementCatalog.ValidateMode(candidate);
        if (SupportsBurrCheck(kind))
        {
            candidate.EnableBurrCheck = _enableBurrCheck.IsChecked == true;
            candidate.BurrThresholdPx = Number(_burrThresholdPx, "毛边/缺口阈值");
            candidate.BurrMinCount = Integer(_burrMinCount, "毛边最少触发点数");
            if (candidate.EnableBurrCheck && (candidate.BurrThresholdPx < 0.5 || candidate.BurrThresholdPx > 100 || candidate.BurrMinCount < 1))
                throw new FormatException("毛边/缺口阈值须为 0.5～100 px，最少触发点数须 ≥ 1。");
        }
        else candidate.EnableBurrCheck = false;
        if (kind == MeasurementKind.Thread)
            candidate.ThreadStandard = _threadStandard.SelectedValue as string ?? "";
        if (kind is MeasurementKind.PointAngleLine or MeasurementKind.CircleCross)
            candidate.ConstructionAngleDegrees = Number(_constructionAngle, "设定角度");
        if (MeasurementCatalog.IsDirect(kind))
        {
            var roi = candidate.Roi;
            if (!candidate.ManualMeasurement)
            {
                roi.SearchWidth = Number(_width, "搜索半宽"); candidate.EdgeThreshold = Number(_threshold, "边缘阈值");
                if (roi.SearchWidth < 2 || roi.SearchWidth > 200 || candidate.EdgeThreshold <= 0) throw new FormatException("搜索半宽须为2～200 px，边缘阈值须大于0。");
                if (!MeasurementCatalog.IsPitchKind(kind) || string.IsNullOrEmpty(_pitchPattern.SelectedValue as string))
                {
                    candidate.EdgeTransition = _transition.SelectedValue as string ?? throw new FormatException("请选择边缘极性。");
                    if (candidate.EdgeTransition is not ("all" or "positive" or "negative")) throw new FormatException("请选择有效边缘极性。");
                }
            }
            if (kind is MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.CircularPitch or MeasurementKind.PeakCircle)
            {
                roi.CenterX = Number(_cx, "圆心 X"); roi.CenterY = Number(_cy, "圆心 Y"); roi.Radius = Number(_radius, "半径");
                if (roi.Radius < (kind == MeasurementKind.CircularPitch ? 6 : 3))
                    throw new FormatException(kind == MeasurementKind.CircularPitch ? "圆周节距半径至少 6 px。" : "半径至少 3 px。");
                if (kind == MeasurementKind.CircularPitch) candidate.CircularFullCircle = _circularFullCircle.IsChecked == true;
                if (kind == MeasurementKind.Arc || (kind == MeasurementKind.CircularPitch && !candidate.CircularFullCircle))
                {
                    roi.StartAngleDegrees = Number(_start, "开始角"); roi.EndAngleDegrees = Number(_end, "终止角");
                    if (roi.EndAngleDegrees <= roi.StartAngleDegrees || roi.EndAngleDegrees - roi.StartAngleDegrees > 360) throw new FormatException("圆弧角度范围必须大于0且不超过360°。");
                }
            }
            else if (MeasurementCatalog.IsRectDirect(kind))
            {
                roi.X1 = Number(_x1, "左上 X"); roi.Y1 = Number(_y1, "左上 Y"); roi.X2 = Number(_x2, "右下 X"); roi.Y2 = Number(_y2, "右下 Y");
                if (Math.Abs(roi.X2 - roi.X1) < 6 || Math.Abs(roi.Y2 - roi.Y1) < 6) throw new FormatException("矩形检测区域至少须为 6 × 6 px。");
            }
            else
            {
                roi.X1 = Number(_x1, "起点 X"); roi.Y1 = Number(_y1, "起点 Y"); roi.X2 = Number(_x2, "终点 X"); roi.Y2 = Number(_y2, "终点 Y");
                var gaugeHasRef = kind == MeasurementKind.GaugeLine && !string.IsNullOrWhiteSpace((_a.SelectedItem as MeasurementItem)?.Id);
                if (!(kind == MeasurementKind.Point && candidate.ManualMeasurement) && !gaugeHasRef &&
                    Math.Sqrt(Math.Pow(roi.X2 - roi.X1, 2) + Math.Pow(roi.Y2 - roi.Y1, 2)) < 8)
                    throw new FormatException("扫描路径至少长8 px。");
            }
            if (kind == MeasurementKind.GaugeLine)
            {
                candidate.ReferenceA = (_a.SelectedItem as MeasurementItem)?.Id ?? "";
                candidate.ConstructionRadius = Number(_constructionRadius, "规线偏移距离");
                candidate.SolutionIndex = Integer(_solution, "偏移方向编号");
                if (candidate.SolutionIndex < 0 || candidate.SolutionIndex > 1) throw new FormatException("偏移方向编号须为 0 或 1。");
                if (!string.IsNullOrWhiteSpace(candidate.ReferenceA)) ValidateDependencies(candidate);
            }
            if (MetrologyCaliperLike(kind) && !candidate.ManualMeasurement)
            {
                candidate.CaliperCount = Integer(_caliperCount, "卡尺数量");
                candidate.CaliperWidth = Number(_caliperWidth, "卡尺投影半宽");
                candidate.EdgeSigma = Number(_edgeSigma, "边缘平滑 Sigma");
                candidate.MeasureSelect = _measureSelect.SelectedValue as string ?? "all";
                candidate.MinCoverage = Number(_minCoverage, "最小覆盖率");

                if (candidate.CaliperCount is < 4 or > 512) throw new FormatException("卡尺数量须为 4～512。");
                if (candidate.CaliperWidth < 0.5 || candidate.CaliperWidth > 50) throw new FormatException("卡尺投影半宽须为 0.5～50 px。");
                if (candidate.EdgeSigma < 0.4 || candidate.EdgeSigma > 10) throw new FormatException("边缘平滑 Sigma 须为 0.4～10。");
                if (candidate.MeasureSelect is not ("all" or "first" or "last" or "nearest" or "strongest")) throw new FormatException("请选择有效的单卡尺边缘选择方式。");
                if (candidate.MinCoverage < 0 || candidate.MinCoverage > 1.0) throw new FormatException("最小覆盖率须为 0～1.0。");
                if (candidate.ValueMode is "maximum-inscribed" or "minimum-circumscribed")
                {
                    if (candidate.ValueMode == "maximum-inscribed")
                    {
                        candidate.MicAccuracy = Number(_micAccuracy, "半径求解精度");
                        if (candidate.MicAccuracy <= 0) throw new FormatException("半径求解精度须大于 0。");
                    }
                    if (candidate.CaliperCount < 8) throw new FormatException("最大内切圆 / 最小外接圆至少需要 8 道卡尺。");
                    if (roi.SearchWidth >= roi.Radius) throw new FormatException("轮廓搜索半宽须小于圆形区域半径。");
                }
                else
                {
                    candidate.FitMethod = _fitMethod.SelectedValue as string ?? "ransac";
                    candidate.OutlierDistanceThreshold = Number(_outlierDistance, "离群点阈值");
                    candidate.IgnorePointCount = Integer(_ignorePointCount, "剔除点数");
                    candidate.MinScore = Number(_minScore, "最小拟合分数");
                    if (candidate.FitMethod is not ("ransac" or "huber" or "tukey")) throw new FormatException("请选择有效的稳健拟合方式。");
                    if (candidate.OutlierDistanceThreshold < 0.1 || candidate.OutlierDistanceThreshold > 50) throw new FormatException("离群点阈值须为 0.1～50 px。");
                    if (candidate.IgnorePointCount < 0 || candidate.IgnorePointCount >= candidate.CaliperCount - 2) throw new FormatException("剔除点数须为 0 至（卡尺数量 - 3）。");
                    if (candidate.MinScore < 0.05 || candidate.MinScore > 1.0) throw new FormatException("最小拟合分数须为 0.05～1.0。");
                }
            }
            else if (!candidate.ManualMeasurement)
            {
                candidate.EdgeSigma = Number(_edgeSigma, "高斯平滑 Sigma");
                if (candidate.EdgeSigma < 0.4 || candidate.EdgeSigma > 10) throw new FormatException("高斯平滑 Sigma 须为 0.4～10。");
            }
            if (ProfileLike(kind))
            {
                candidate.ProfileSigma = Number(_sigma, "轮廓平滑 Sigma");
                if (candidate.ProfileSigma < .5 || candidate.ProfileSigma > 10) throw new FormatException("轮廓平滑 Sigma 须为0.5～10。");
                if (MeasurementCatalog.IsPitchKind(kind))
                {
                    candidate.PitchPattern = _pitchPattern.SelectedValue as string ?? throw new FormatException("请选择节距图样。");
                    if (candidate.PitchPattern is not ("" or "all" or "positive" or "negative" or "black-width" or "white-width" or "black-center" or "white-center")) throw new FormatException("请选择有效节距图样。");
                    if (kind == MeasurementKind.LinearPitch && candidate.PitchPattern.Length == 0 && candidate.EdgeTransition is not ("positive" or "negative")) throw new FormatException("沿用旧设定时须选择单一边缘极性；全边缘请明确选择对应图样。");
                    candidate.PitchMeasureType = pitchType;
                    if (pitchType is "cumulative" or "partial-cumulative" && candidate.Nominal <= 0)
                        throw new FormatException("累积 / 部分累积节距误差模式要求设计值（理论单节距）大于 0。");
                    candidate.EvaluateEachSample = pitchType != "cumulative" && _evaluateEach.IsChecked == true;
                    candidate.MinimumFeatureSpacing = Number(_spacing, "最小特征间距");
                    if (candidate.MinimumFeatureSpacing < .25 || candidate.MinimumFeatureSpacing > 200) throw new FormatException("最小特征间距须为0.25～200 px。");
                    candidate.EvaluateCount = _evaluateCount.IsChecked == true;
                    candidate.LimitToExpectedCount = _limitToExpectedCount.IsChecked == true;
                    candidate.ExpectedPitchCount = Integer(_expectedPitchCount, "预期齿数 / 根数");
                    if ((candidate.EvaluateCount || candidate.LimitToExpectedCount) && candidate.ExpectedPitchCount <= 0)
                        throw new FormatException("启用根数判定或限制根数时，预期齿数/根数须大于 0。");
                    candidate.DetectMissingTooth = _detectMissingTooth.IsChecked == true;
                    candidate.MissingToothRatio = Number(_missingToothRatio, "缺齿倍率");
                    if (candidate.DetectMissingTooth && (candidate.MissingToothRatio < 1.1 || candidate.MissingToothRatio > 5.0 || candidate.Nominal <= 0))
                        throw new FormatException("启用缺齿检测时，设计值须大于 0，缺齿倍率须为 1.1～5.0。");
                }
                else
                {
                    candidate.SampleCount = Integer(_sampleCount, "卡尺数量"); candidate.MinimumSamples = Integer(_minimumSamples, "有效卡尺下限");
                    if (candidate.SampleCount < 2 || candidate.SampleCount > 256 || candidate.MinimumSamples < 2 || candidate.MinimumSamples > candidate.SampleCount) throw new FormatException("卡尺数量须为2～256，有效下限须为2至卡尺数量。");
                    candidate.SelectionMode = _selection.SelectedValue as string ?? "";
                    if (candidate.SelectionMode is not ("first" or "last" or "strongest")) throw new FormatException("请选择有效的成对边缘选择规则。");
                    candidate.EvaluateEachSample = kind == MeasurementKind.EdgeWidth && _evaluateEach.IsChecked == true;
                }
            }
        }
        else if (kind == MeasurementKind.Calculation)
        {
            candidate.Formula = _formulaBox.Text.Trim();
            candidate.FormulaUnit = _formulaUnit.SelectedValue as string ?? "auto";
            if (string.IsNullOrWhiteSpace(candidate.Formula)) throw new FormatException("请输入运算公式。");
            var refs = FormulaEvaluator.ExtractReferencedNames(candidate.Formula);
            foreach (var r in refs)
            {
                var match = _program.Items.FirstOrDefault(p => string.Equals(p.Name, r, StringComparison.Ordinal));
                if (match is null) throw new FormatException($"公式引用的项目「{r}」不存在。");
                if (match.Id == candidate.Id) throw new FormatException("运算公式不能引用自身。");
            }
            FormulaEvaluator.ValidateSyntax(candidate.Formula);
            ValidateDependencies(candidate);
        }
        else if (IsMultiRefKind(kind))
        {
            var picked = _multiRefsList.Items.OfType<CheckBox>().Where(cb => cb.IsChecked == true).Select(cb => cb.Tag as string).Where(s => !string.IsNullOrEmpty(s)).Cast<string>().ToList();
            var minNeed = kind == MeasurementKind.ApproxCircle ? 3 : 2;
            if (picked.Count < minNeed) throw new FormatException($"「{MeasurementCatalog.KindLabel(kind)}」至少需要勾选 {minNeed} 个点或圆心要素。");
            candidate.ReferenceIds = picked;
            candidate.ReferenceA = picked[0];
            candidate.ReferenceB = picked[1];
            candidate.ReferenceC = picked.Count > 2 ? picked[2] : "";
            ValidateDependencies(candidate);
        }
        else
        {
            var referenceA = ReadReference(_a, candidate.Id, "A");
            candidate.ReferenceA = referenceA.Id;
            if (kind == MeasurementKind.PointAngleLine)
            {
                candidate.LineLength = Number(_lineLength, "显示长度");
                if (candidate.LineLength <= 0) throw new FormatException("显示长度必须为正数。");
            }
            if (candidate.ValueMode == "minimum-zone" &&
                (kind == MeasurementKind.Straightness && !MeasurementCatalog.IsLineKind(referenceA.Kind) ||
                 kind == MeasurementKind.Circularity && !CircleLike(referenceA.Kind)))
                throw new FormatException("最小区域评定需要引用有实测点的对应几何要素。");
            if (NeedsB(kind))
            {
                candidate.ReferenceB = ReadReference(_b, candidate.Id, "B").Id;
                if (candidate.ReferenceA == candidate.ReferenceB) throw new FormatException("请选择两个不同的引用要素。");
            }
            if (kind is MeasurementKind.CombineLine or MeasurementKind.CombineCircle)
            {
                var optC = (_c.SelectedItem as MeasurementItem)?.Id ?? "";
                candidate.ReferenceC = (optC == candidate.ReferenceA || optC == candidate.ReferenceB) ? "" : optC;
            }
            if (MeasurementCatalog.IsGeometricTolerance(kind) && kind != MeasurementKind.Circularity)
            {
                candidate.MaterialCondition = _materialCondition.SelectedValue as string ?? "RFS";
                candidate.MaterialFeatureType = _materialFeatureType.SelectedValue as string ?? "internal";
                candidate.SizeReferenceId = candidate.MaterialCondition is "MMC" or "LMC"
                    ? ((_sizeReference.SelectedItem as MeasurementItem)?.Id ?? "")
                    : "";
            }
            else { candidate.MaterialCondition = "RFS"; candidate.MaterialFeatureType = "internal"; candidate.SizeReferenceId = ""; }
            if (kind == MeasurementKind.Position)
            {
                candidate.TargetX = Number(_targetX, "理论基准坐标 X");
                candidate.TargetY = Number(_targetY, "理论基准坐标 Y");
            }
            else if (kind == MeasurementKind.Symmetry && candidate.ValueMode == "pair-to-datum")
            {
                candidate.ReferenceC = ReadReference(_c, candidate.Id, "C").Id;
                if (candidate.ReferenceC == candidate.ReferenceA || candidate.ReferenceC == candidate.ReferenceB)
                    throw new FormatException("基准直线 C 不能与被测要素 A 或 B 相同。");
            }
            else if (kind is MeasurementKind.TangentLine or MeasurementKind.TangentCircle)
            {
                candidate.SolutionIndex = Integer(_solution, "构造解编号");
                var maximum = kind == MeasurementKind.TangentCircle ? 3 : 1;
                if (candidate.SolutionIndex < 0 || candidate.SolutionIndex > maximum) throw new FormatException("此工具的解编号须为0～" + maximum + "。");
                if (kind == MeasurementKind.TangentLine)
                {
                    candidate.LineLength = Number(_lineLength, "切线显示长度"); if (candidate.LineLength <= 0) throw new FormatException("切线显示长度必须为正数。");
                    var selectedB = (MeasurementItem)_b.SelectedItem;
                    if (!CircleLike(selectedB.Kind) && candidate.ValueMode == "internal") throw new FormatException("圆与点只支持外切线方式。");
                }
                else if (candidate.ValueMode == "reference-radius") candidate.ReferenceC = ReadReference(_c, candidate.Id, "C").Id;
                else
                {
                    candidate.ConstructionRadius = Number(_constructionRadius, "相切圆半径 R"); if (candidate.ConstructionRadius <= 0) throw new FormatException("相切圆半径 R 必须为正数。");
                }
            }
            ValidateDependencies(candidate);
        }
        Item = candidate;
        return Item;
    }

    static MeasurementItem ReadReference(ComboBox combo, string currentId, string label)
    {
        if (combo.SelectedItem is not MeasurementItem item || string.IsNullOrWhiteSpace(item.Id)) throw new FormatException("请选择有效引用要素 " + label + "。");
        if (item.Id == currentId) throw new FormatException("测量项目不能引用自身。");
        return item;
    }

    void ValidateDependencies(MeasurementItem candidate)
    {
        var items = _program.Items.Where(i => i.Id != candidate.Id).Append(candidate).ToList();
        if (items.Any(i => string.IsNullOrWhiteSpace(i.Id)) || items.Select(i => i.Id).Distinct(StringComparer.Ordinal).Count() != items.Count) throw new FormatException("程序项目标识必须非空且唯一。");
        var byId = items.ToDictionary(i => i.Id, StringComparer.Ordinal); var visiting = new HashSet<string>(StringComparer.Ordinal); var visited = new HashSet<string>(StringComparer.Ordinal);
        void Visit(string id)
        {
            if (!byId.TryGetValue(id, out var node)) throw new FormatException("引用的测量项目已不存在。");
            if (visited.Contains(id)) return;
            if (!visiting.Add(id)) throw new FormatException("引用形成循环，请重新选择上游要素。");
            if (node.Kind == MeasurementKind.GaugeLine)
            {
                if (!string.IsNullOrWhiteSpace(node.ReferenceA)) Visit(node.ReferenceA);
            }
            else if (MeasurementCatalog.IsDerived(node.Kind))
            {
                if (node.Kind == MeasurementKind.Calculation)
                {
                    foreach (var refName in FormulaEvaluator.ExtractReferencedNames(node.Formula))
                    {
                        var found = items.FirstOrDefault(x => string.Equals(x.Name, refName, StringComparison.Ordinal));
                        if (found is null) throw new FormatException($"公式引用的项目「{refName}」不存在。");
                        Visit(found.Id);
                    }
                }
                else
                {
                    if (node.ReferenceA.Length > 0) Visit(node.ReferenceA);
                    if (NeedsB(node.Kind) && node.ReferenceB.Length > 0) Visit(node.ReferenceB);
                    if (IsMultiRefKind(node.Kind) && node.ReferenceIds is { Count: > 0 })
                        foreach (var rid in node.ReferenceIds) if (!string.IsNullOrWhiteSpace(rid)) Visit(rid);
                    if (((node.Kind == MeasurementKind.TangentCircle && node.ValueMode == "reference-radius") ||
                         (node.Kind == MeasurementKind.Symmetry && node.ValueMode == "pair-to-datum") ||
                         node.Kind is MeasurementKind.CombineLine or MeasurementKind.CombineCircle) && node.ReferenceC.Length > 0) Visit(node.ReferenceC);
                    if (node.MaterialCondition is "MMC" or "LMC" && !string.IsNullOrWhiteSpace(node.SizeReferenceId))
                        Visit(node.SizeReferenceId);
                }
            }
            visiting.Remove(id); visited.Add(id);
        }
        Visit(candidate.Id);
    }

    void Save(object sender, RoutedEventArgs e)
    {
        if (_previewBusy) return;
        try { ApplyDraftForVerification(); DialogResult = true; }
        catch (Exception error) { UiDialog.Show(this, error.Message, "工具参数检查"); }
    }
}
