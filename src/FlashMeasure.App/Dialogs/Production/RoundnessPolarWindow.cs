using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FlashMeasure.App.Controls;
using FlashMeasure.Core;
using Microsoft.Win32;

namespace FlashMeasure.App;

/// <summary>Dedicated Roundness Polar Plot viewer with Gaussian UPR filter, LSC/MZC/MIC/MCC reference circle selection, magnification, and PNG export.</summary>
public sealed class RoundnessPolarWindow : Window
{
    private sealed record PolarCandidate(string DisplayName, ItemResult Item);

    private readonly List<PolarCandidate> _candidates;
    private readonly ComboBox _itemBox = new() { Width = 210, DisplayMemberPath = "DisplayName", Margin = new Thickness(4, 0, 10, 0) };
    private readonly ComboBox _magBox = new() { Width = 90, Margin = new Thickness(4, 0, 10, 0) };
    private readonly ComboBox _filterBox = new() { Width = 92, Margin = new Thickness(4, 0, 10, 0) };
    private readonly ComboBox _methodBox = new() { Width = 148, Margin = new Thickness(4, 0, 10, 0) };
    private readonly RoundnessPolarChart _chart = new();
    private readonly TextBlock _kpiText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Foreground = Hex("#222B35") };

    public RoundnessPolarChart Chart => _chart;

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public RoundnessPolarWindow(RunResult run, string? preferredItemId = null)
    {
        _candidates = MeasurementCatalog.EnumerateAllItems(run)
            .Where(x => x.Item.Verdict != "未测出" && x.Item.EdgePoints.Count >= 6 &&
                        (x.Item.Kind is MeasurementKind.Circularity or MeasurementKind.Circle or MeasurementKind.CombineCircle or MeasurementKind.Arc or MeasurementKind.PeakCircle))
            .Select(x => new PolarCandidate(x.WorkpiecePrefix + x.Item.Name, x.Item))
            .ToList();
        if (_candidates.Count == 0)
            throw new InvalidOperationException("当前测量结果中没有含边缘点的圆或真圆度项目，请先执行测量。");

        Title = "真圆度极坐标放大图";
        Width = 980; Height = 660; MinWidth = 840; MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") };
        Content = outer;

        var header = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(45, 50, 58), Color.FromRgb(30, 34, 40), 90),
            BorderBrush = Hex("#1B1E24"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8, 14, 8)
        };
        var hDock = new DockPanel();
        var titleStack = new StackPanel();
        titleStack.Children.Add(new TextBlock { Text = "真圆度极坐标放大图", FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        titleStack.Children.Add(new TextBlock { Text = "支持高斯 UPR 低通滤波与最小二乘 / 最小区域 / 最大内切 / 最小外接圆评定，定位极值高点与公差越界方位", FontSize = 11, Foreground = Hex("#A4AEBC"), Margin = new Thickness(0, 2, 0, 0) });
        hDock.Children.Add(titleStack);
        header.Child = hDock;
        DockPanel.SetDock(header, Dock.Top);
        outer.Children.Add(header);

        // Toolbar
        var bar = new Border { Background = Hex("#ECEEF2"), BorderBrush = Hex("#B4BCC6"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(12, 6, 12, 6) };
        var barRow = new DockPanel { LastChildFill = false };
        var left = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock { Text = "项目：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5 });
        left.Children.Add(_itemBox);
        left.Children.Add(new TextBlock { Text = "倍率：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5 });
        _magBox.ItemsSource = new[] { "自动倍率", "10×", "50×", "100×", "200×", "500×" };
        _magBox.SelectedIndex = 0;
        left.Children.Add(_magBox);

        left.Children.Add(new TextBlock { Text = "滤波：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5 });
        _filterBox.ItemsSource = new[] { "无滤波", "15 UPR", "50 UPR", "150 UPR" };
        _filterBox.SelectedIndex = 0;
        left.Children.Add(_filterBox);

        left.Children.Add(new TextBlock { Text = "评定圆：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5 });
        _methodBox.ItemsSource = new[] { "最小二乘圆 (LSC)", "最小区域圆 (MZC)", "最大内切圆 (MIC)", "最小外接圆 (MCC)" };
        _methodBox.SelectedIndex = 0;
        left.Children.Add(_methodBox);

        DockPanel.SetDock(left, Dock.Left);
        barRow.Children.Add(left);

        var exportBtn = new Button { Content = "导出极坐标图 PNG…", Padding = new Thickness(12, 4, 12, 4) };
        exportBtn.Click += ExportPng_Click;
        DockPanel.SetDock(exportBtn, Dock.Right);
        barRow.Children.Add(exportBtn);
        bar.Child = barRow;
        DockPanel.SetDock(bar, Dock.Top);
        outer.Children.Add(bar);

        // Footer
        var footer = new Border { Background = Hex("#DFE3E8"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 6, 12, 6) };
        var footDock = new DockPanel();
        var closeBtn = new Button { Content = "关闭", IsCancel = true, Padding = new Thickness(16, 4, 16, 4) };
        DockPanel.SetDock(closeBtn, Dock.Right);
        footDock.Children.Add(closeBtn);
        footDock.Children.Add(_kpiText);
        footer.Child = footDock;
        DockPanel.SetDock(footer, Dock.Bottom);
        outer.Children.Add(footer);

        // Main polar chart viewport
        var frame = new Border { Margin = new Thickness(10), Background = Hex("#0D1117"), BorderBrush = Hex("#8F98A4"), BorderThickness = new Thickness(1), ClipToBounds = true, Child = _chart };
        outer.Children.Add(frame);

        _itemBox.ItemsSource = _candidates;
        var initial = _candidates.FirstOrDefault(c => c.Item.ItemId == preferredItemId)
                   ?? _candidates.FirstOrDefault(c => c.Item.Kind == MeasurementKind.Circularity)
                   ?? _candidates[0];
        _itemBox.SelectedItem = initial;
        _itemBox.SelectionChanged += (_, _) => RefreshChart();
        _magBox.SelectionChanged += (_, _) => RefreshChart();
        _filterBox.SelectionChanged += (_, _) => RefreshChart();
        _methodBox.SelectionChanged += (_, _) => RefreshChart();
        RefreshChart();
    }

    private double SelectedMagnification() => _magBox.SelectedIndex switch
    {
        1 => 10,
        2 => 50,
        3 => 100,
        4 => 200,
        5 => 500,
        _ => 0
    };

    private int SelectedCutoffUpr() => _filterBox.SelectedIndex switch
    {
        1 => 15,
        2 => 50,
        3 => 150,
        _ => 0
    };

    private string SelectedReferenceMethod() => _methodBox.SelectedIndex switch
    {
        1 => "MZC",
        2 => "MIC",
        3 => "MCC",
        _ => "LSC"
    };

    public void SetAnalysisOptions(int cutoffUpr, string referenceMethod)
    {
        _filterBox.SelectedIndex = cutoffUpr switch { 15 => 1, 50 => 2, 150 => 3, _ => 0 };
        _methodBox.SelectedIndex = (referenceMethod ?? "LSC").Trim().ToUpperInvariant() switch
        {
            "MZC" => 1,
            "MIC" => 2,
            "MCC" => 3,
            _ => 0
        };
        RefreshChart();
    }

    private void RefreshChart()
    {
        if (_itemBox.SelectedItem is not PolarCandidate cand) return;
        var item = cand.Item;
        var upr = SelectedCutoffUpr();
        var method = SelectedReferenceMethod();
        _chart.CutoffUpr = upr;
        _chart.ReferenceMethod = method;
        _chart.Magnification = SelectedMagnification();
        _chart.Item = item;
        _chart.UpdateLayout();

        var filterLabel = upr > 0 ? $"高斯 {upr} UPR" : "无滤波";
        _kpiText.Text = $"{cand.DisplayName}（{item.Verdict}）  |  评定圆度 {_chart.EvaluatedRoundness:0.####} {item.Unit}（{method} · {filterLabel}）  |  " +
                        $"有效内点 {item.EdgePoints.Count} 个  |  " +
                        $"MAX {_chart.MaxPositiveDeviation:+0.####;-0.####;0} @ {_chart.MaxPositiveAngleDeg:0.#}°  |  " +
                        $"MIN {_chart.MaxNegativeDeviation:+0.####;-0.####;0} @ {_chart.MaxNegativeAngleDeg:0.#}°";
    }

    private void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        if (_itemBox.SelectedItem is not PolarCandidate cand) return;
        var item = cand.Item;
        var upr = SelectedCutoffUpr();
        var method = SelectedReferenceMethod();
        var suffix = upr > 0 ? $"{method}-{upr}UPR" : method;
        var safeName = string.Concat(cand.DisplayName.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        var dlg = new SaveFileDialog { Filter = "PNG 图像|*.png", FileName = $"{safeName}-真圆度极坐标图-{suffix}.png" };
        if (dlg.ShowDialog(this) != true) return;
        var bytes = RoundnessPolarChart.RenderToPng(item, SelectedMagnification(), 760, 580, upr, method);
        if (bytes is not null) File.WriteAllBytes(dlg.FileName, bytes);
    }
}
