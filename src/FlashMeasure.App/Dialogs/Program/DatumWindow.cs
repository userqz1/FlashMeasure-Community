using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FlashMeasure.Core;

namespace FlashMeasure.App;

public sealed class DatumWindow : Window
{
    readonly MeasurementProgram _program;
    readonly RunResult? _lastRun;
    readonly ComboBox _method = new()
    {
        ItemsSource = new[]
        {
            "关闭基准",
            "单直线：端点原点 + 线方向",
            "二直线：正交线交点为原点",
            "直线和点：点为原点、线定方向",
            "最佳匹配基准坐标（多点/圆心最小二乘对齐）"
        }
    };
    readonly ComboBox _line = new() { DisplayMemberPath = "Name" }, _other = new() { DisplayMemberPath = "Name" }, _point = new() { DisplayMemberPath = "Name" };
    readonly CheckBox _reverse = new() { Content = "反转 X 轴方向（Y 轴同时反转）", Margin = new(0, 6, 0, 8) };
    readonly Border _bestFitPanel;
    readonly ListBox _bestFitList = new()
    {
        Height = 122,
        Background = Brushes.White,
        BorderThickness = new Thickness(1),
        Padding = new Thickness(4, 2, 4, 2)
    };
    readonly TextBlock _bestFitCountText = new() { FontSize = 10.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly List<(MeasurementItem Item, CheckBox Box)> _bestFitChecks = [];

    public DatumSettings Settings { get; private set; }

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public DatumWindow(MeasurementProgram program, RunResult? lastRun = null)
    {
        _program = program;
        _lastRun = lastRun;
        Settings = JsonSerializer.Deserialize<DatumSettings>(JsonSerializer.Serialize(program.Datum))!;
        Title = "坐标系设定（基准）";
        Width = 560;
        Height = 540;
        MinWidth = 480;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.CanResize;

        var outer = new DockPanel { Background = Hex("#E3E6EA") };
        Content = outer;
        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(46, 155, 75), Color.FromRgb(35, 128, 59), 90),
            BorderBrush = Hex("#1D6830"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8, 14, 8),
            Child = new TextBlock { Text = "坐标系设定 — 工件基准构造", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White }
        };
        DockPanel.SetDock(topBar, Dock.Top);
        outer.Children.Add(topBar);

        var footer = new Border { Background = Hex("#DFE3E8"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 7, 12, 7) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0) };
        var apply = new Button { Content = "确定", IsDefault = true, Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(16, 5, 16, 5) };
        actions.Children.Add(cancel);
        actions.Children.Add(apply);
        apply.Click += Apply;
        footer.Child = actions;
        DockPanel.SetDock(footer, Dock.Bottom);
        outer.Children.Add(footer);

        var grp = new GroupBox { Header = "基准要素选择", Margin = new Thickness(12, 10, 12, 8) };
        outer.Children.Add(grp);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var body = new StackPanel { Margin = new Thickness(4, 2, 4, 2) };
        scroll.Content = body;
        grp.Content = scroll;

        Add(body, "构造方式", _method);
        Add(body, "X 轴方向直线", _line);
        Add(body, "第二条直线（二直线方式）", _other);
        Add(body, "原点要素（线点方式：点/圆/圆弧中心）", _point);

        // Best-Fit multi-point / circle-center checklist panel
        _bestFitList.BorderBrush = Hex("#B6BFC9");
        ScrollViewer.SetVerticalScrollBarVisibility(_bestFitList, ScrollBarVisibility.Auto);
        var bestFitStack = new StackPanel();
        var bestFitHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(_bestFitCountText, Dock.Right);
        bestFitHeader.Children.Add(_bestFitCountText);
        bestFitHeader.Children.Add(new TextBlock
        {
            Text = "参与最佳匹配的基准点 / 圆心（至少勾选 2 项）",
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Hex("#1F3A5F"),
            VerticalAlignment = VerticalAlignment.Center
        });
        bestFitStack.Children.Add(bestFitHeader);
        bestFitStack.Children.Add(_bestFitList);

        _bestFitPanel = new Border
        {
            Background = Hex("#F5F8FC"),
            BorderBrush = Hex("#AFC2D8"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(8, 6, 8, 7),
            Margin = new Thickness(0, 2, 0, 8),
            Child = bestFitStack
        };
        body.Children.Add(_bestFitPanel);

        body.Children.Add(_reverse);
        body.Children.Add(new TextBlock
        {
            Text = "二直线须近似正交（偏离 90° 不超过 5°），交点为原点；线点方式取点或圆心为原点；最佳匹配方式基于多个点/圆心进行最小二乘刚体对齐，平摊定位误差。基准失效时无法得到有效整体判定。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Hex("#576270"),
            FontSize = 10.5
        });

        var refRun = IsReferenceRun(program, _lastRun) ? _lastRun : null;
        var lines = program.Items.Where(i => MeasurementCatalog.IsLineKind(i.Kind) && i.Kind != MeasurementKind.PointAngleLine).ToList();
        var points = program.Items.Where(i => MeasurementCatalog.IsPointKind(i.Kind) || MeasurementCatalog.IsCircleKind(i.Kind) || MeasurementCatalog.IsArcKind(i.Kind)).ToList();
        _line.ItemsSource = lines;
        _other.ItemsSource = lines;
        _point.ItemsSource = points;
        _line.SelectedItem = lines.FirstOrDefault(i => i.Id == Settings.LineItemId) ?? lines.FirstOrDefault();
        _other.SelectedItem = lines.FirstOrDefault(i => i.Id == Settings.SecondLineItemId) ?? lines.Skip(1).FirstOrDefault();
        _point.SelectedItem = points.FirstOrDefault(i => i.Id == Settings.PointItemId) ?? points.FirstOrDefault();
        _reverse.IsChecked = Settings.ReverseXAxis;

        if (_lastRun is not null && refRun is null)
        {
            bestFitStack.Children.Add(new TextBlock
            {
                Text = "提示：当前画面非参考图像，最佳匹配基准将改用参考程序 ROI 初始坐标（避免引入测试图偏移）。",
                Foreground = Hex("#B45309"),
                FontSize = 10.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            });
        }

        var savedBestFitIds = new HashSet<string>(Settings.BestFitItemIds ?? [], StringComparer.Ordinal);
        if (points.Count == 0)
        {
            _bestFitList.Items.Add(new TextBlock
            {
                Text = "当前程序中尚无可用的点、圆或圆弧要素，请先添加至少 2 个点/圆类测量项目。",
                Foreground = Hex("#7A8696"),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 6, 4, 6)
            });
        }
        else
        {
            foreach (var p in points)
            {
                var pt = ResolveInitialPoint(p, program.Items, refRun);
                var kindShort = MeasurementCatalog.KindLabel(p.Kind).Split('·')[0].Split('（')[0].Trim();
                var cb = new CheckBox
                {
                    Content = $"{p.Name}   [{kindShort} · ({pt.X:0.#}, {pt.Y:0.#})]",
                    IsChecked = savedBestFitIds.Contains(p.Id),
                    FontSize = 11.5,
                    Margin = new Thickness(2, 2, 2, 2),
                    VerticalContentAlignment = VerticalAlignment.Center
                };
                cb.Checked += (_, _) => UpdateBestFitCount();
                cb.Unchecked += (_, _) => UpdateBestFitCount();
                _bestFitChecks.Add((p, cb));
                _bestFitList.Items.Add(cb);
            }
        }
        UpdateBestFitCount();

        _method.SelectionChanged += (_, _) => SyncModeControls();
        _method.SelectedIndex = !Settings.Enabled ? 0
            : Settings.Mode == "two-lines" ? 2
            : Settings.Mode == "line-point" ? 3
            : Settings.Mode == "best-fit" ? 4
            : 1;
        SyncModeControls();
    }

    void SyncModeControls()
    {
        var idx = _method.SelectedIndex;
        _line.IsEnabled = idx is 1 or 2 or 3;
        _other.IsEnabled = idx == 2;
        _point.IsEnabled = idx == 3;
        _reverse.IsEnabled = idx > 0;
        var isBestFit = idx == 4;
        _bestFitPanel.Visibility = isBestFit ? Visibility.Visible : Visibility.Collapsed;
        _bestFitList.IsEnabled = isBestFit;
    }

    void UpdateBestFitCount()
    {
        var checkedCount = _bestFitChecks.Count(x => x.Box.IsChecked == true);
        _bestFitCountText.Text = $"已选 {checkedCount} / {_bestFitChecks.Count}";
        _bestFitCountText.Foreground = checkedCount >= 2 ? Hex("#16794B") : Hex("#C25E00");
    }

    static bool IsReferenceRun(MeasurementProgram program, RunResult? lastRun)
    {
        if (lastRun is null) return false;
        if (string.IsNullOrWhiteSpace(program.ReferenceImagePath) || string.IsNullOrWhiteSpace(lastRun.ImagePath))
            return true;
        try
        {
            return string.Equals(
                System.IO.Path.GetFullPath(program.ReferenceImagePath),
                System.IO.Path.GetFullPath(lastRun.ImagePath),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    static ImagePoint ResolveInitialPoint(MeasurementItem item, IReadOnlyList<MeasurementItem> allItems, RunResult? lastRun, int depth = 0)
    {
        if (lastRun?.Items.FirstOrDefault(r => r.ItemId == item.Id) is { Geometry.Count: > 0 } measured &&
            double.IsFinite(measured.Geometry[0].X) && double.IsFinite(measured.Geometry[0].Y))
            return measured.Geometry[0];

        if (MeasurementCatalog.IsRectDirect(item.Kind))
            return new ImagePoint((item.Roi.X1 + item.Roi.X2) / 2.0, (item.Roi.Y1 + item.Roi.Y2) / 2.0);

        if (item.Kind is MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.CircularPitch or MeasurementKind.PeakCircle)
            return new ImagePoint(item.Roi.CenterX, item.Roi.CenterY);

        if (depth < 3)
        {
            if (item.Kind is MeasurementKind.CircleCenter or MeasurementKind.CombineCircle && !string.IsNullOrEmpty(item.ReferenceA))
            {
                var src = allItems.FirstOrDefault(i => i.Id == item.ReferenceA);
                if (src is not null) return ResolveInitialPoint(src, allItems, lastRun, depth + 1);
            }
            if (item.Kind is MeasurementKind.Midpoint or MeasurementKind.MidCircle && !string.IsNullOrEmpty(item.ReferenceA) && !string.IsNullOrEmpty(item.ReferenceB))
            {
                var a = allItems.FirstOrDefault(i => i.Id == item.ReferenceA);
                var b = allItems.FirstOrDefault(i => i.Id == item.ReferenceB);
                if (a is not null && b is not null)
                {
                    var pa = ResolveInitialPoint(a, allItems, lastRun, depth + 1);
                    var pb = ResolveInitialPoint(b, allItems, lastRun, depth + 1);
                    return new ImagePoint((pa.X + pb.X) / 2.0, (pa.Y + pb.Y) / 2.0);
                }
            }
            if (item.Kind == MeasurementKind.ApproxCircle && item.ReferenceIds.Count > 0)
            {
                var pts = item.ReferenceIds
                    .Select(id => allItems.FirstOrDefault(i => i.Id == id))
                    .Where(x => x is not null)
                    .Select(x => ResolveInitialPoint(x!, allItems, lastRun, depth + 1))
                    .ToList();
                if (pts.Count > 0) return new ImagePoint(pts.Average(p => p.X), pts.Average(p => p.Y));
            }
            if (item.Kind == MeasurementKind.Intersection && !string.IsNullOrEmpty(item.ReferenceA) && !string.IsNullOrEmpty(item.ReferenceB))
            {
                var a = allItems.FirstOrDefault(i => i.Id == item.ReferenceA);
                var b = allItems.FirstOrDefault(i => i.Id == item.ReferenceB);
                if (a is not null && b is not null)
                {
                    var x1 = a.Roi.X1; var y1 = a.Roi.Y1; var x2 = a.Roi.X2; var y2 = a.Roi.Y2;
                    var x3 = b.Roi.X1; var y3 = b.Roi.Y1; var x4 = b.Roi.X2; var y4 = b.Roi.Y2;
                    var denom = (x1 - x2) * (y3 - y4) - (y1 - y2) * (x3 - x4);
                    if (Math.Abs(denom) > 1e-6)
                    {
                        var px = ((x1 * y2 - y1 * x2) * (x3 - x4) - (x1 - x2) * (x3 * y4 - y3 * x4)) / denom;
                        var py = ((x1 * y2 - y1 * x2) * (y3 - y4) - (y1 - y2) * (x3 * y4 - y3 * x4)) / denom;
                        if (double.IsFinite(px) && double.IsFinite(py)) return new ImagePoint(px, py);
                    }
                    return new ImagePoint((x1 + x2 + x3 + x4) / 4.0, (y1 + y2 + y3 + y4) / 4.0);
                }
            }
        }

        if (item.Roi.X1 != 0 || item.Roi.Y1 != 0 || item.Roi.X2 != 0 || item.Roi.Y2 != 0)
            return new ImagePoint((item.Roi.X1 + item.Roi.X2) / 2.0, (item.Roi.Y1 + item.Roi.Y2) / 2.0);
        return new ImagePoint(item.Roi.CenterX, item.Roi.CenterY);
    }

    static void Add(StackPanel body, string label, Control field)
    {
        body.Children.Add(new TextBlock { Text = label, FontSize = 10.5, Foreground = Hex("#4B5563") });
        field.Margin = new(0, 2, 0, 8);
        body.Children.Add(field);
    }

    internal void ConfigureBestFitForVerification(IEnumerable<string> itemIds, bool reverseX = false)
    {
        var set = new HashSet<string>(itemIds, StringComparer.Ordinal);
        _method.SelectedIndex = 4;
        foreach (var (item, box) in _bestFitChecks) box.IsChecked = set.Contains(item.Id);
        _reverse.IsChecked = reverseX;
        SyncModeControls();
        UpdateBestFitCount();
    }

    void Apply(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_method.SelectedIndex == 0)
            {
                Settings = new DatumSettings();
                DialogResult = true;
                return;
            }
            if (_method.SelectedIndex == 4)
            {
                var selected = _bestFitChecks.Where(x => x.Box.IsChecked == true).Select(x => x.Item).ToList();
                if (selected.Count < 2)
                    throw new InvalidOperationException("最佳匹配基准至少需要勾选 2 个点、圆或圆弧要素。");
                var refRun = IsReferenceRun(_program, _lastRun) ? _lastRun : null;
                var refPoints = selected.Select(item => ResolveInitialPoint(item, _program.Items, refRun)).ToList();
                var cx = refPoints.Average(p => p.X);
                var cy = refPoints.Average(p => p.Y);
                Settings = new DatumSettings
                {
                    Enabled = true,
                    Mode = "best-fit",
                    OriginX = cx,
                    OriginY = cy,
                    ReverseXAxis = _reverse.IsChecked == true,
                    BestFitItemIds = selected.Select(item => item.Id).ToList(),
                    BestFitReferencePoints = refPoints
                };
                DialogResult = true;
                return;
            }
            if (_line.SelectedItem is not MeasurementItem line) throw new InvalidOperationException("请先检测一条基准直线。");
            Settings = new DatumSettings
            {
                Enabled = true,
                Mode = _method.SelectedIndex == 2 ? "two-lines" : _method.SelectedIndex == 3 ? "line-point" : "line",
                LineItemId = line.Id,
                ReverseXAxis = _reverse.IsChecked == true
            };
            if (_method.SelectedIndex == 2)
            {
                if (_other.SelectedItem is not MeasurementItem other || other.Id == line.Id)
                    throw new InvalidOperationException("请选择另一条正交直线。");
                Settings.SecondLineItemId = other.Id;
            }
            if (_method.SelectedIndex == 3)
            {
                if (_point.SelectedItem is not MeasurementItem point)
                    throw new InvalidOperationException("请先检测一个点、圆或圆弧。");
                Settings.PointItemId = point.Id;
            }
            DialogResult = true;
        }
        catch (Exception error)
        {
            UiDialog.Show(this, error.Message, "基准设定");
        }
    }
}
