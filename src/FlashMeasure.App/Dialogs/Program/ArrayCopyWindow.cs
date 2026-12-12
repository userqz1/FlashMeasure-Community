using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using FlashMeasure.Core;

namespace FlashMeasure.App;

/// <summary>
/// Dialog for linear (X/Y) array copy, polar rotational array copy, and horizontal/vertical mirror copy
/// with live dark-canvas geometric preview.
/// </summary>
public sealed class ArrayCopyWindow : Window
{
    private readonly MeasurementProgram _program;
    private readonly IReadOnlyList<string> _selectedIds;
    private readonly List<MeasurementItem> _sourceBundle;
    private readonly int _imageWidth;
    private readonly int _imageHeight;
    private bool _syncing;

    private readonly TabControl _tabs = new();

    // Tab 0: Linear X/Y array
    private readonly TextBox _stepXBox = new() { Text = "80", Height = 26 };
    private readonly TextBox _stepYBox = new() { Text = "80", Height = 26 };
    private readonly TextBox _countXBox = new() { Text = "3", Height = 26 };
    private readonly TextBox _countYBox = new() { Text = "2", Height = 26 };

    // Tab 1: Polar rotate copy
    private readonly TextBox _rotCxBox = new() { Height = 26 };
    private readonly TextBox _rotCyBox = new() { Height = 26 };
    private readonly ComboBox _centerPickBox = new() { Height = 26 };
    private readonly TextBox _stepAngleBox = new() { Text = "60", Height = 26 };
    private readonly TextBox _rotCopiesBox = new() { Text = "5", Height = 26 };
    private readonly CheckBox _evenCircleChk = new() { Content = "均分圆周 360°（自动计算步进角）", FontSize = 11.5, Margin = new Thickness(0, 4, 0, 6) };

    // Tab 2: Mirror copy
    private readonly RadioButton _mirrorH = new() { Content = "水平翻转（沿垂直镜像轴 X = 轴坐标）", IsChecked = true, Margin = new Thickness(0, 2, 0, 6) };
    private readonly RadioButton _mirrorV = new() { Content = "垂直翻转（沿水平镜像轴 Y = 轴坐标）", Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBox _mirrorAxisBox = new() { Height = 26 };

    // Preview & feedback
    private readonly ArrayPreviewCanvas _previewCanvas;
    private readonly TextBlock _countBadgeText = new() { Foreground = Brushes.White, FontSize = 11.5, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _statusText = new() { FontSize = 11, Foreground = Hex("#4B5563"), TextWrapping = TextWrapping.Wrap };
    private readonly Button _okBtn = new() { Content = "确定", IsDefault = true, Padding = new Thickness(20, 5, 20, 5), Margin = new Thickness(0) };

    private List<MeasurementItem> _plannedCopies = [];

    public List<MeasurementItem> CreatedItems { get; private set; } = [];

    private sealed record CenterPreset(string Label, double X, double Y)
    {
        public override string ToString() => Label;
    }

    private static SolidColorBrush Hex(string h)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!;
        b.Freeze();
        return b;
    }

    public ArrayCopyWindow(
        MeasurementProgram program,
        IReadOnlyList<string> selectedIds,
        int imageWidth,
        int imageHeight,
        int initialTabIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(selectedIds);

        _program = program;
        _selectedIds = selectedIds;
        _imageWidth = Math.Max(64, imageWidth);
        _imageHeight = Math.Max(64, imageHeight);
        _sourceBundle = ArrayCopyService.CollectDependencyClosure(program, selectedIds);
        _previewCanvas = new ArrayPreviewCanvas(_imageWidth, _imageHeight);

        Title = "阵列复制 · 旋转与翻转复制";
        Width = 880;
        Height = 580;
        MinWidth = 720;
        MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") };
        Content = outer;

        // Top Dark Instrument Header Bar
        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(45, 50, 58), Color.FromRgb(30, 34, 40), 90),
            BorderBrush = Hex("#1B1E24"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8, 14, 8)
        };
        var topLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        topLeft.Children.Add(new Border { Width = 4, Height = 16, Background = Hex("#EA8322"), Margin = new Thickness(0, 0, 9, 0) });
        var titleStack = new StackPanel();
        titleStack.Children.Add(new TextBlock { Text = "批量几何复制 — 阵列 / 旋转 / 镜像翻转", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        var visibleSelCount = _sourceBundle.Count(i => i.ShowInResults);
        var hiddenHelperCount = _sourceBundle.Count - visibleSelCount;
        var subMsg = hiddenHelperCount > 0
            ? $"已选 {visibleSelCount} 项主测量要素，自动关联 {hiddenHelperCount} 项隐藏辅助要素（复制后自动重映射独立引用关系）"
            : $"已选 {_sourceBundle.Count} 项测量要素（原要素保持不变，按设定参数生成新项目）";
        titleStack.Children.Add(new TextBlock { Text = subMsg, FontSize = 11, Foreground = Hex("#A4AEBC"), Margin = new Thickness(0, 2, 0, 0) });
        topLeft.Children.Add(titleStack);
        topBar.Child = topLeft;
        DockPanel.SetDock(topBar, Dock.Top);
        outer.Children.Add(topBar);

        // Footer Bar
        var footer = new Border
        {
            Background = Hex("#DFE3E8"),
            BorderBrush = Hex("#A7AFB9"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 8, 12, 8)
        };
        var footDock = new DockPanel();
        var footBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var cancelBtn = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(16, 5, 16, 5), Margin = new Thickness(0, 0, 8, 0) };
        if (Application.Current?.TryFindResource("PrimaryButton") is Style primaryStyle)
            _okBtn.Style = primaryStyle;
        _okBtn.Click += Confirm_Click;
        footBtns.Children.Add(cancelBtn);
        footBtns.Children.Add(_okBtn);
        DockPanel.SetDock(footBtns, Dock.Right);
        footDock.Children.Add(footBtns);
        footDock.Children.Add(_statusText);
        footer.Child = footDock;
        DockPanel.SetDock(footer, Dock.Bottom);
        outer.Children.Add(footer);

        // Body Split: Left Controls (380px so 3 tabs stay strictly single-row) | Right Live Preview
        var body = new Grid { Margin = new Thickness(10, 8, 10, 8) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(380) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        outer.Children.Add(body);

        // Left Column
        var leftDock = new DockPanel();
        var srcCard = new Border
        {
            Background = Hex("#F5F7FA"),
            BorderBrush = Hex("#B8C2CE"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(9, 6, 9, 6),
            Margin = new Thickness(0, 0, 0, 8)
        };
        var srcNames = string.Join("、", _sourceBundle.Where(i => i.ShowInResults).Select(i => i.Name));
        if (string.IsNullOrEmpty(srcNames))
            srcNames = string.Join("、", _sourceBundle.Select(i => i.Name));
        if (string.IsNullOrEmpty(srcNames))
            srcNames = "（未选择有效测量项目）";
        var srcStack = new StackPanel();
        srcStack.Children.Add(new TextBlock { Text = "复制源要素", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Hex("#334155") });
        srcStack.Children.Add(new TextBlock { Text = srcNames, FontSize = 11.5, Foreground = Hex("#0F172A"), TextWrapping = TextWrapping.Wrap, MaxHeight = 42, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
        srcCard.Child = srcStack;
        DockPanel.SetDock(srcCard, Dock.Top);
        leftDock.Children.Add(srcCard);

        BuildTabs();
        _tabs.SelectedIndex = Math.Clamp(initialTabIndex, 0, 2);
        leftDock.Children.Add(_tabs);
        Grid.SetColumn(leftDock, 0);
        body.Children.Add(leftDock);

        // Right Column: Live Dark Preview Canvas
        var previewCard = new Border
        {
            Background = Hex("#11151C"),
            BorderBrush = Hex("#374151"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2)
        };
        var previewDock = new DockPanel();

        var previewHdr = new Border
        {
            Background = Hex("#1B212C"),
            BorderBrush = Hex("#2F3847"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 6, 10, 6)
        };
        var hdrDock = new DockPanel();
        var badge = new Border
        {
            Background = Hex("#2C7FD0"),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 2, 10, 2),
            Child = _countBadgeText
        };
        DockPanel.SetDock(badge, Dock.Right);
        hdrDock.Children.Add(badge);
        hdrDock.Children.Add(new TextBlock { Text = "几何排布预览示意图", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        previewHdr.Child = hdrDock;
        DockPanel.SetDock(previewHdr, Dock.Top);
        previewDock.Children.Add(previewHdr);

        var legendBar = new Border
        {
            Background = Hex("#171C25"),
            BorderBrush = Hex("#2B3442"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(10, 5, 10, 5)
        };
        var legendStack = new StackPanel { Orientation = Orientation.Horizontal };
        legendStack.Children.Add(MakeLegendChip("#00E65B", "原要素"));
        legendStack.Children.Add(MakeLegendChip("#38BDF8", "计划复制项"));
        legendStack.Children.Add(MakeLegendChip("#F59E0B", "辅助几何 / 轴线"));
        legendBar.Child = legendStack;
        DockPanel.SetDock(legendBar, Dock.Bottom);
        previewDock.Children.Add(legendBar);

        previewDock.Children.Add(_previewCanvas);
        previewCard.Child = previewDock;
        Grid.SetColumn(previewCard, 2);
        body.Children.Add(previewCard);

        InitDefaults();
        WireEvents();
        RecalculatePreview();
    }

    private void BuildTabs()
    {
        // Tab 0: Linear X/Y
        var linStack = new StackPanel { Margin = new Thickness(4) };
        var linGrid1 = MakeTwoColGrid();
        AddLabeled(linGrid1, 0, "X 方向步距 (px)", _stepXBox);
        AddLabeled(linGrid1, 1, "Y 方向步距 (px)", _stepYBox);
        linStack.Children.Add(linGrid1);

        var linGrid2 = MakeTwoColGrid();
        AddLabeled(linGrid2, 0, "X 方向数量（含原项）", _countXBox);
        AddLabeled(linGrid2, 1, "Y 方向数量（含原项）", _countYBox);
        linStack.Children.Add(linGrid2);

        linStack.Children.Add(new TextBlock { Text = "常用行列排布快捷预设：", FontSize = 10.5, Foreground = Hex("#4B5563"), Margin = new Thickness(0, 6, 0, 4) });
        var presetGrid = new UniformGrid { Columns = 5 };
        foreach (var (cx, cy) in new[] { (2, 1), (3, 1), (2, 2), (3, 3), (4, 2) })
        {
            var btn = new Button { Content = $"{cx}×{cy}", Padding = new Thickness(4, 3, 4, 3), FontSize = 11 };
            var capX = cx;
            var capY = cy;
            btn.Click += (_, _) =>
            {
                _syncing = true;
                _countXBox.Text = capX.ToString(CultureInfo.InvariantCulture);
                _countYBox.Text = capY.ToString(CultureInfo.InvariantCulture);
                _syncing = false;
                RecalculatePreview();
            };
            presetGrid.Children.Add(btn);
        }
        linStack.Children.Add(presetGrid);
        linStack.Children.Add(new TextBlock
        {
            Text = "说明：步距可输入负值以向左或向上阵列；(0, 0) 原要素位置会自动跳过，不重复生成。",
            FontSize = 10.5,
            Foreground = Hex("#64748B"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0)
        });
        _tabs.Items.Add(new TabItem { Header = "线性阵列 (X/Y)", Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = linStack } });

        // Tab 1: Polar Rotate
        var polStack = new StackPanel { Margin = new Thickness(4) };
        polStack.Children.Add(new TextBlock { Text = "快速拾取旋转中心", FontSize = 10.5, Foreground = Hex("#4B5563") });
        _centerPickBox.Margin = new Thickness(0, 2, 0, 8);
        polStack.Children.Add(_centerPickBox);

        var polCenterGrid = MakeTwoColGrid();
        AddLabeled(polCenterGrid, 0, "旋转中心 X (px)", _rotCxBox);
        AddLabeled(polCenterGrid, 1, "旋转中心 Y (px)", _rotCyBox);
        polStack.Children.Add(polCenterGrid);

        polStack.Children.Add(_evenCircleChk);

        var polParamGrid = MakeTwoColGrid();
        AddLabeled(polParamGrid, 0, "步进角度 (°)", _stepAngleBox);
        AddLabeled(polParamGrid, 1, "复制份数（不含原项）", _rotCopiesBox);
        polStack.Children.Add(polParamGrid);

        polStack.Children.Add(new TextBlock
        {
            Text = "说明：按 k × 步进角（k = 1..份数）绕中心旋转所有端点、圆心、圆弧起止角、屏蔽区及构造角。",
            FontSize = 10.5,
            Foreground = Hex("#64748B"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0)
        });
        _tabs.Items.Add(new TabItem { Header = "旋转阵列", Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = polStack } });

        // Tab 2: Mirror
        var mirStack = new StackPanel { Margin = new Thickness(4) };
        mirStack.Children.Add(new TextBlock { Text = "翻转方向", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Hex("#334155"), Margin = new Thickness(0, 2, 0, 6) });
        mirStack.Children.Add(_mirrorH);
        mirStack.Children.Add(_mirrorV);

        mirStack.Children.Add(new TextBlock { Text = "镜像轴坐标 (px)", FontSize = 10.5, Foreground = Hex("#4B5563"), Margin = new Thickness(0, 4, 0, 2) });
        var axisRow = new DockPanel();
        var imgCenterBtn = new Button { Content = "图像中心轴", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0), Height = 26 };
        imgCenterBtn.Click += (_, _) =>
        {
            var coord = _mirrorH.IsChecked == true ? _imageWidth * 0.5 : _imageHeight * 0.5;
            _mirrorAxisBox.Text = coord.ToString("0.#", CultureInfo.InvariantCulture);
        };
        DockPanel.SetDock(imgCenterBtn, Dock.Right);
        axisRow.Children.Add(imgCenterBtn);
        _mirrorAxisBox.Margin = new Thickness(0);
        axisRow.Children.Add(_mirrorAxisBox);
        mirStack.Children.Add(axisRow);

        mirStack.Children.Add(new TextBlock
        {
            Text = "说明：水平翻转以垂直直线 X = 轴坐标 对称映射；垂直翻转以水平直线 Y = 轴坐标 对称映射，并自动翻转圆弧角度方向。",
            FontSize = 10.5,
            Foreground = Hex("#64748B"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 0)
        });
        _tabs.Items.Add(new TabItem { Header = "镜像翻转", Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = mirStack } });
    }

    private void InitDefaults()
    {
        _syncing = true;
        var cx = _imageWidth * 0.5;
        var cy = _imageHeight * 0.5;
        _rotCxBox.Text = cx.ToString("0.#", CultureInfo.InvariantCulture);
        _rotCyBox.Text = cy.ToString("0.#", CultureInfo.InvariantCulture);
        _mirrorAxisBox.Text = cx.ToString("0.#", CultureInfo.InvariantCulture);

        _centerPickBox.Items.Add(new CenterPreset($"图像中心 ({cx:0.#}, {cy:0.#})", cx, cy));
        foreach (var item in _program.Items)
        {
            if (ArrayCopyService.IsCircleRoiKind(item.Kind) && item.Roi.Radius > 0)
                _centerPickBox.Items.Add(new CenterPreset($"圆心：{item.Name} ({item.Roi.CenterX:0.#}, {item.Roi.CenterY:0.#})", item.Roi.CenterX, item.Roi.CenterY));
            else if (item.Kind == MeasurementKind.Point)
            {
                var px = (item.Roi.X1 + item.Roi.X2) * 0.5;
                var py = (item.Roi.Y1 + item.Roi.Y2) * 0.5;
                _centerPickBox.Items.Add(new CenterPreset($"点：{item.Name} ({px:0.#}, {py:0.#})", px, py));
            }
        }
        _centerPickBox.SelectedIndex = 0;
        _syncing = false;
    }

    private void WireEvents()
    {
        _tabs.SelectionChanged += (_, _) => RecalculatePreview();
        _stepXBox.TextChanged += (_, _) => RecalculatePreview();
        _stepYBox.TextChanged += (_, _) => RecalculatePreview();
        _countXBox.TextChanged += (_, _) => RecalculatePreview();
        _countYBox.TextChanged += (_, _) => RecalculatePreview();

        _rotCxBox.TextChanged += (_, _) => RecalculatePreview();
        _rotCyBox.TextChanged += (_, _) => RecalculatePreview();
        _stepAngleBox.TextChanged += (_, _) => RecalculatePreview();
        _rotCopiesBox.TextChanged += (_, _) =>
        {
            if (!_syncing && _evenCircleChk.IsChecked == true && int.TryParse(_rotCopiesBox.Text, out var c) && c >= 1)
            {
                _syncing = true;
                _stepAngleBox.Text = (360.0 / (c + 1)).ToString("0.###", CultureInfo.InvariantCulture);
                _syncing = false;
            }
            RecalculatePreview();
        };
        _evenCircleChk.Checked += (_, _) =>
        {
            _stepAngleBox.IsEnabled = false;
            if (int.TryParse(_rotCopiesBox.Text, out var c) && c >= 1)
            {
                _syncing = true;
                _stepAngleBox.Text = (360.0 / (c + 1)).ToString("0.###", CultureInfo.InvariantCulture);
                _syncing = false;
            }
            RecalculatePreview();
        };
        _evenCircleChk.Unchecked += (_, _) =>
        {
            _stepAngleBox.IsEnabled = true;
            RecalculatePreview();
        };
        _centerPickBox.SelectionChanged += (_, _) =>
        {
            if (_syncing || _centerPickBox.SelectedItem is not CenterPreset preset) return;
            _syncing = true;
            _rotCxBox.Text = preset.X.ToString("0.#", CultureInfo.InvariantCulture);
            _rotCyBox.Text = preset.Y.ToString("0.#", CultureInfo.InvariantCulture);
            _syncing = false;
            RecalculatePreview();
        };

        _mirrorH.Checked += (_, _) =>
        {
            if (_syncing) return;
            _syncing = true;
            _mirrorAxisBox.Text = (_imageWidth * 0.5).ToString("0.#", CultureInfo.InvariantCulture);
            _syncing = false;
            RecalculatePreview();
        };
        _mirrorV.Checked += (_, _) =>
        {
            if (_syncing) return;
            _syncing = true;
            _mirrorAxisBox.Text = (_imageHeight * 0.5).ToString("0.#", CultureInfo.InvariantCulture);
            _syncing = false;
            RecalculatePreview();
        };
        _mirrorAxisBox.TextChanged += (_, _) => RecalculatePreview();
    }

    private void RecalculatePreview()
    {
        if (_syncing) return;

        if (_sourceBundle.Count == 0)
        {
            _plannedCopies = [];
            _countBadgeText.Text = "将新增 0 个测量项目";
            _statusText.Text = "未选择可复制的测量要素。";
            _statusText.Foreground = Hex("#B91C1C");
            _okBtn.IsEnabled = false;
            _previewCanvas.UpdateData(_sourceBundle, _plannedCopies, null, null, null);
            return;
        }

        try
        {
            Point? polarCenter = null;
            bool? mirrorHoriz = null;
            double? mirrorAxis = null;

            if (_tabs.SelectedIndex == 0)
            {
                if (!TryParseDouble(_stepXBox.Text, out var sx) || !TryParseDouble(_stepYBox.Text, out var sy))
                    throw new ArgumentException("请输入有效的 X / Y 步距数值。");
                if (!int.TryParse(_countXBox.Text.Trim(), out var cx) || !int.TryParse(_countYBox.Text.Trim(), out var cy) || cx < 1 || cy < 1)
                    throw new ArgumentException("X / Y 方向数量须为正整数。");
                _plannedCopies = ArrayCopyService.LinearArrayCopy(_program, _selectedIds, sx, sy, cx, cy);
            }
            else if (_tabs.SelectedIndex == 1)
            {
                if (!TryParseDouble(_rotCxBox.Text, out var rcx) || !TryParseDouble(_rotCyBox.Text, out var rcy))
                    throw new ArgumentException("请输入有效的旋转中心坐标。");
                if (!TryParseDouble(_stepAngleBox.Text, out var stepDeg))
                    throw new ArgumentException("请输入有效的步进角度。");
                if (!int.TryParse(_rotCopiesBox.Text.Trim(), out var copies) || copies < 1)
                    throw new ArgumentException("旋转复制份数须为至少 1 的整数。");
                polarCenter = new Point(rcx, rcy);
                _plannedCopies = ArrayCopyService.PolarRotateCopy(_program, _selectedIds, rcx, rcy, stepDeg, copies);
            }
            else
            {
                if (!TryParseDouble(_mirrorAxisBox.Text, out var axis))
                    throw new ArgumentException("请输入有效的镜像轴坐标。");
                mirrorHoriz = _mirrorH.IsChecked == true;
                mirrorAxis = axis;
                _plannedCopies = ArrayCopyService.MirrorCopy(_program, _selectedIds, mirrorHoriz.Value, axis);
            }

            var newVisible = _plannedCopies.Count(i => i.ShowInResults);
            var newHidden = _plannedCopies.Count - newVisible;
            var displayCount = newVisible > 0 ? newVisible : _plannedCopies.Count;
            _countBadgeText.Text = newHidden > 0
                ? $"将新增 {displayCount} 个测量项目（含 {newHidden} 辅助）"
                : $"将新增 {displayCount} 个测量项目";

            var outOfBounds = CountOutOfBounds(_plannedCopies);
            if (_plannedCopies.Count == 0)
            {
                _statusText.Text = "当前参数下不会生成新项目（例如 1×1 阵列）。请调整数量。";
                _statusText.Foreground = Hex("#B45309");
                _okBtn.IsEnabled = false;
            }
            else if (outOfBounds > 0)
            {
                _statusText.Text = $"提示：有 {outOfBounds} 个复制要素超出图像范围 ({_imageWidth}×{_imageHeight})，请核对步距或轴坐标。";
                _statusText.Foreground = Hex("#B45309");
                _okBtn.IsEnabled = true;
            }
            else
            {
                _statusText.Text = $"准备就绪：将创建 {_plannedCopies.Count} 个完整要素，全部位于视场边界内。";
                _statusText.Foreground = Hex("#15803D");
                _okBtn.IsEnabled = true;
            }

            _previewCanvas.UpdateData(_sourceBundle, _plannedCopies, polarCenter, mirrorHoriz, mirrorAxis);
        }
        catch (Exception ex)
        {
            _plannedCopies = [];
            _countBadgeText.Text = "将新增 0 个测量项目";
            _statusText.Text = ex.Message;
            _statusText.Foreground = Hex("#B91C1C");
            _okBtn.IsEnabled = false;
            _previewCanvas.UpdateData(_sourceBundle, _plannedCopies, null, null, null);
        }
    }

    private int CountOutOfBounds(List<MeasurementItem> items)
    {
        var count = 0;
        foreach (var item in items)
        {
            if (!MeasurementCatalog.IsDirect(item.Kind)) continue;
            var r = item.Roi;
            if (ArrayCopyService.IsCircleRoiKind(item.Kind))
            {
                if (r.CenterX < 0 || r.CenterX > _imageWidth || r.CenterY < 0 || r.CenterY > _imageHeight)
                    count++;
            }
            else
            {
                var mx = (r.X1 + r.X2) * 0.5;
                var my = (r.Y1 + r.Y2) * 0.5;
                if (mx < 0 || mx > _imageWidth || my < 0 || my > _imageHeight)
                    count++;
            }
        }
        return count;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        RecalculatePreview();
        if (_plannedCopies.Count == 0)
        {
            UiDialog.Show(this, "当前没有可生成的新测量项目，请检查复制参数。", "阵列复制", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        CreatedItems = _plannedCopies;
        DialogResult = true;
    }

#if INCLUDE_VERIFICATION
    internal List<MeasurementItem> PreviewTabForVerification(int tabIndex)
    {
        _tabs.SelectedIndex = Math.Clamp(tabIndex, 0, 2);
        RecalculatePreview();
        return _plannedCopies.ToList();
    }
#endif

    private static Grid MakeTwoColGrid()
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        return g;
    }

    private static void AddLabeled(Grid grid, int side, string label, Control field)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = label, FontSize = 10.5, Foreground = Hex("#4B5563") });
        field.Margin = new Thickness(0, 2, 0, 4);
        sp.Children.Add(field);
        Grid.SetColumn(sp, side == 0 ? 0 : 2);
        grid.Children.Add(sp);
    }

    private static StackPanel MakeLegendChip(string colorHex, string label)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 0) };
        sp.Children.Add(new Border { Width = 10, Height = 10, Background = Hex(colorHex), CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 5, 0) });
        sp.Children.Add(new TextBlock { Text = label, Foreground = Hex("#CBD5E1"), FontSize = 10.5 });
        return sp;
    }

    private static bool TryParseDouble(string? text, out double val) =>
        double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out val) && double.IsFinite(val);
}

internal sealed class ArrayPreviewCanvas : FrameworkElement
{
    private readonly int _imgW;
    private readonly int _imgH;
    private IReadOnlyList<MeasurementItem> _sources = [];
    private IReadOnlyList<MeasurementItem> _copies = [];
    private Point? _polarCenter;
    private bool? _mirrorHorizontal;
    private double? _mirrorAxis;

    private static SolidColorBrush B(string h)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!;
        b.Freeze();
        return b;
    }

    public ArrayPreviewCanvas(int imgW, int imgH)
    {
        _imgW = Math.Max(64, imgW);
        _imgH = Math.Max(64, imgH);
        ClipToBounds = true;
    }

    public void UpdateData(
        IReadOnlyList<MeasurementItem> sources,
        IReadOnlyList<MeasurementItem> copies,
        Point? polarCenter,
        bool? mirrorHorizontal,
        double? mirrorAxis)
    {
        _sources = sources;
        _copies = copies;
        _polarCenter = polarCenter;
        _mirrorHorizontal = mirrorHorizontal;
        _mirrorAxis = mirrorAxis;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var aw = ActualWidth;
        var ah = ActualHeight;
        if (aw < 20 || ah < 20) return;

        dc.DrawRectangle(B("#0F131A"), null, new Rect(0, 0, aw, ah));

        // Compute world bounding box combining image frame + planned copies so nothing clips invisibly
        double minX = 0, minY = 0, maxX = _imgW, maxY = _imgH;
        void Expand(double x, double y)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y)) return;
            minX = Math.Min(minX, x);
            minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
        }

        foreach (var it in _sources.Concat(_copies))
        {
            if (!MeasurementCatalog.IsDirect(it.Kind)) continue;
            var r = it.Roi;
            if (ArrayCopyService.IsCircleRoiKind(it.Kind))
            {
                var rad = Math.Max(4, r.Radius);
                Expand(r.CenterX - rad, r.CenterY - rad);
                Expand(r.CenterX + rad, r.CenterY + rad);
            }
            else
            {
                Expand(r.X1, r.Y1);
                Expand(r.X2, r.Y2);
            }
        }
        if (_polarCenter is Point pc) Expand(pc.X, pc.Y);

        var padWorldX = Math.Max(20, (maxX - minX) * 0.08);
        var padWorldY = Math.Max(20, (maxY - minY) * 0.08);
        minX -= padWorldX; maxX += padWorldX;
        minY -= padWorldY; maxY += padWorldY;

        var padPx = 22.0;
        var spanX = Math.Max(1, maxX - minX);
        var spanY = Math.Max(1, maxY - minY);
        var scale = Math.Min((aw - padPx * 2) / spanX, (ah - padPx * 2) / spanY);
        var offX = (aw - spanX * scale) * 0.5 - minX * scale;
        var offY = (ah - spanY * scale) * 0.5 - minY * scale;

        Point Map(double x, double y) => new(x * scale + offX, y * scale + offY);

        // Draw image frame & subtle interior grid
        var imgTl = Map(0, 0);
        var imgBr = Map(_imgW, _imgH);
        var imgRect = new Rect(imgTl, imgBr);
        dc.DrawRectangle(B("#161C26"), new Pen(B("#475569"), 1.2), imgRect);

        var gridPen = new Pen(B("#232C3B"), 0.8);
        for (var g = 1; g < 4; g++)
        {
            var gx = imgRect.Left + imgRect.Width * g / 4.0;
            var gy = imgRect.Top + imgRect.Height * g / 4.0;
            dc.DrawLine(gridPen, new Point(gx, imgRect.Top), new Point(gx, imgRect.Bottom));
            dc.DrawLine(gridPen, new Point(imgRect.Left, gy), new Point(imgRect.Right, gy));
        }

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var dimText = new FormattedText($"视场 {_imgW} × {_imgH} px", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 10, B("#64748B"), dpi);
        dc.DrawText(dimText, new Point(imgRect.Left + 5, imgRect.Top + 3));

        // Draw Polar orbit & center or Mirror axis
        var guidePen = new Pen(B("#F59E0B"), 1.3) { DashStyle = DashStyles.Dash };
        if (_polarCenter is Point center)
        {
            var cp = Map(center.X, center.Y);
            var firstAnchor = TryGetBundleCenter(_sources);
            if (firstAnchor is Point fa)
            {
                var orbitR = Math.Sqrt(Math.Pow(fa.X - center.X, 2) + Math.Pow(fa.Y - center.Y, 2)) * scale;
                if (orbitR > 3)
                    dc.DrawEllipse(null, guidePen, cp, orbitR, orbitR);
            }
            var crossPen = new Pen(B("#F59E0B"), 1.6);
            dc.DrawLine(crossPen, new Point(cp.X - 7, cp.Y), new Point(cp.X + 7, cp.Y));
            dc.DrawLine(crossPen, new Point(cp.X, cp.Y - 7), new Point(cp.X, cp.Y + 7));
            dc.DrawEllipse(null, crossPen, cp, 4, 4);
        }
        else if (_mirrorHorizontal is bool mh && _mirrorAxis is double ax)
        {
            if (mh)
            {
                var xPx = Map(ax, 0).X;
                dc.DrawLine(guidePen, new Point(xPx, 6), new Point(xPx, ah - 6));
            }
            else
            {
                var yPx = Map(0, ax).Y;
                dc.DrawLine(guidePen, new Point(6, yPx), new Point(aw - 6, yPx));
            }
        }

        // Draw planned copies first (cyan / amber)
        var copyPen = new Pen(B("#38BDF8"), 1.5);
        var copyHelperPen = new Pen(B("#F59E0B"), 1.2) { DashStyle = DashStyles.Dot };
        var copyFill = B("#2638BDF8");
        DrawItemGroup(dc, _copies, Map, scale, copyPen, copyHelperPen, copyFill);

        // Draw original sources on top (bright green)
        var srcPen = new Pen(B("#00E65B"), 2.2);
        var srcHelperPen = new Pen(B("#86EFAC"), 1.5) { DashStyle = DashStyles.Dash };
        var srcFill = B("#3000E65B");
        DrawItemGroup(dc, _sources, Map, scale, srcPen, srcHelperPen, srcFill);
    }

    private static void DrawItemGroup(
        DrawingContext dc,
        IReadOnlyList<MeasurementItem> items,
        Func<double, double, Point> map,
        double scale,
        Pen primaryPen,
        Pen helperPen,
        Brush fillBrush)
    {
        var byId = new Dictionary<string, MeasurementItem>(StringComparer.Ordinal);
        foreach (var it in items)
        {
            if (!string.IsNullOrWhiteSpace(it.Id))
                byId[it.Id] = it;
        }

        foreach (var item in items)
        {
            var pen = item.ShowInResults ? primaryPen : helperPen;
            var r = item.Roi;

            if (!MeasurementCatalog.IsDirect(item.Kind))
            {
                // Draw connecting dashed line between ReferenceA and ReferenceB if both are present
                if (byId.TryGetValue(item.ReferenceA, out var a) && byId.TryGetValue(item.ReferenceB, out var b))
                {
                    var pa = TryGetItemAnchor(a);
                    var pb = TryGetItemAnchor(b);
                    if (pa is Point p1 && pb is Point p2)
                        dc.DrawLine(new Pen(primaryPen.Brush, 1.1) { DashStyle = DashStyles.Dash }, map(p1.X, p1.Y), map(p2.X, p2.Y));
                }
                continue;
            }

            if (ArrayCopyService.IsCircleRoiKind(item.Kind))
            {
                var c = map(r.CenterX, r.CenterY);
                var rad = Math.Max(3.0, r.Radius * scale);
                if (item.Kind == MeasurementKind.Arc)
                {
                    var sRad = r.StartAngleDegrees * Math.PI / 180.0;
                    var eRad = r.EndAngleDegrees * Math.PI / 180.0;
                    var p0 = new Point(c.X + rad * Math.Cos(sRad), c.Y - rad * Math.Sin(sRad));
                    var p1 = new Point(c.X + rad * Math.Cos(eRad), c.Y - rad * Math.Sin(eRad));
                    var largeArc = Math.Abs(r.EndAngleDegrees - r.StartAngleDegrees) > 180.0;
                    var geo = new StreamGeometry();
                    using (var ctx = geo.Open())
                    {
                        ctx.BeginFigure(p0, false, false);
                        ctx.ArcTo(p1, new Size(rad, rad), 0, largeArc, SweepDirection.Counterclockwise, true, false);
                    }
                    geo.Freeze();
                    dc.DrawGeometry(null, pen, geo);
                }
                else
                {
                    dc.DrawEllipse(fillBrush, pen, c, rad, rad);
                }
                dc.DrawLine(pen, new Point(c.X - 3, c.Y), new Point(c.X + 3, c.Y));
                dc.DrawLine(pen, new Point(c.X, c.Y - 3), new Point(c.X, c.Y + 3));
            }
            else if (MeasurementCatalog.IsRectDirect(item.Kind))
            {
                var p1 = map(Math.Min(r.X1, r.X2), Math.Min(r.Y1, r.Y2));
                var p2 = map(Math.Max(r.X1, r.X2), Math.Max(r.Y1, r.Y2));
                dc.DrawRectangle(fillBrush, pen, new Rect(p1, p2));
            }
            else if (item.Kind == MeasurementKind.Point)
            {
                var pm = map((r.X1 + r.X2) * 0.5, (r.Y1 + r.Y2) * 0.5);
                dc.DrawLine(pen, new Point(pm.X - 5, pm.Y), new Point(pm.X + 5, pm.Y));
                dc.DrawLine(pen, new Point(pm.X, pm.Y - 5), new Point(pm.X, pm.Y + 5));
            }
            else
            {
                var p1 = map(r.X1, r.Y1);
                var p2 = map(r.X2, r.Y2);
                dc.DrawLine(pen, p1, p2);
                dc.DrawEllipse(pen.Brush, null, p1, 2.3, 2.3);
                dc.DrawEllipse(pen.Brush, null, p2, 2.3, 2.3);
            }
        }
    }

    private static Point? TryGetItemAnchor(MeasurementItem item)
    {
        if (!MeasurementCatalog.IsDirect(item.Kind)) return null;
        return ArrayCopyService.IsCircleRoiKind(item.Kind)
            ? new Point(item.Roi.CenterX, item.Roi.CenterY)
            : new Point((item.Roi.X1 + item.Roi.X2) * 0.5, (item.Roi.Y1 + item.Roi.Y2) * 0.5);
    }

    private static Point? TryGetBundleCenter(IReadOnlyList<MeasurementItem> items)
    {
        double sx = 0, sy = 0;
        var n = 0;
        foreach (var it in items)
        {
            if (TryGetItemAnchor(it) is Point p)
            {
                sx += p.X;
                sy += p.Y;
                n++;
            }
        }
        return n > 0 ? new Point(sx / n, sy / n) : null;
    }
}
