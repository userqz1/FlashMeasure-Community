using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using FlashMeasure.App.Controls;
using FlashMeasure.Core;

namespace FlashMeasure.App;

public sealed class MeasurementDetailsWindow : Window
{
    readonly ItemResult _item;
    readonly MeasurementCanvas _canvas = new();
    readonly DataGrid _table = new() { IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false, SelectionMode = DataGridSelectionMode.Single };
    readonly List<SampleResult> _samples;
    internal int SegmentCount => _samples.Count;

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public MeasurementDetailsWindow(ItemResult item, BitmapSource? image = null)
    {
        _item = item;
        _samples = item.SampleResults.Count == item.Samples.Count && item.SampleResults.Count > 0
            ? item.SampleResults
            : item.Samples.Select((value, index) => new SampleResult { Index = index + 1, Value = value, LowerLimit = item.LowerLimit, UpperLimit = item.UpperLimit, HasLowerLimit = item.HasLowerLimit, HasUpperLimit = item.HasUpperLimit }).ToList();
        Title = "项目逐段明细 — " + item.Name;
        AppTheme.ApplyWorkAreaBounds(this, 1160, 760, 900, 600);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") }; Content = outer;

        // Compact instrument Dark Header Strip with verdict badge
        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(45, 50, 58), Color.FromRgb(30, 34, 40), 90),
            BorderBrush = Hex("#1B1E24"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8, 14, 8)
        };
        var topDock = new DockPanel();
        var verdictColor = item.Verdict == "OK" ? Hex("#00E65B") : item.Verdict == "NG" ? Hex("#FF4747") : Hex("#F5A623");
        var badge = new Border { Background = Hex("#0E1115"), BorderBrush = verdictColor, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(12, 3, 12, 3), VerticalAlignment = VerticalAlignment.Center };
        badge.Child = new TextBlock { Text = item.Verdict, Foreground = verdictColor, FontSize = 15, FontWeight = FontWeights.Bold };
        DockPanel.SetDock(badge, Dock.Right); topDock.Children.Add(badge);

        var headStack = new StackPanel();
        headStack.Children.Add(new TextBlock { Text = item.Name, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        if (!string.IsNullOrWhiteSpace(item.EvaluationMethod))
            headStack.Children.Add(new TextBlock { Text = "评定方法：" + item.EvaluationMethod, TextWrapping = TextWrapping.Wrap, Foreground = Hex("#7DD3FC"), FontSize = 11, Margin = new Thickness(0, 2, 12, 0) });
        headStack.Children.Add(new TextBlock { Text = item.Message, TextWrapping = TextWrapping.Wrap, Foreground = Hex("#AEB8C6"), FontSize = 11, Margin = new Thickness(0, 2, 12, 0) });
        topDock.Children.Add(headStack);
        topBar.Child = topDock;
        DockPanel.SetDock(topBar, Dock.Top); outer.Children.Add(topBar);

        // Summary KPI ribbon
        var summaryBar = new Border { Background = Hex("#ECEEF2"), BorderBrush = Hex("#B4BCC6"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(14, 5, 14, 5) };
        var pitchExtra = (item.CumulativeError is double ce ? $"   |   总累积误差 Fp {ce:0.####} {item.Unit}" : "")
                       + (item.MissingToothCount > 0 ? $"   |   检出缺齿 {item.MissingToothCount} 处" : "");
        summaryBar.Child = new TextBlock
        {
            Text = _samples.Count > 0 ? $"测量段数 {_samples.Count}   |   均值 {_samples.Average(sample => sample.Value):0.######} {item.Unit}   |   最小 {_samples.Min(sample => sample.Value):0.######}   |   最大 {_samples.Max(sample => sample.Value):0.######}   |   NG {_samples.Count(sample => sample.Verdict == "NG")} 段{pitchExtra}" : "此项目没有保存逐段数据。",
            FontWeight = FontWeights.SemiBold,
            FontSize = 11.5,
            Foreground = Hex("#1F262E")
        };
        DockPanel.SetDock(summaryBar, Dock.Top); outer.Children.Add(summaryBar);

        // Footer bar
        var footerBar = new Border { Background = Hex("#DFE3E8"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 5, 10, 5) };
        var footer = new DockPanel();
        var closeBtn = new Button { Content = "关闭", IsCancel = true, Padding = new Thickness(14, 4, 14, 4) };
        DockPanel.SetDock(closeBtn, Dock.Right); footer.Children.Add(closeBtn);
        var export = new Button { Content = "导出逐段 CSV", IsEnabled = _samples.Count > 0, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 5, 0) };
        DockPanel.SetDock(export, Dock.Right); footer.Children.Add(export);
        if (item.Verdict != "未测出" && item.Geometry.Count > 0 && item.EdgePoints.Count >= 6 && item.Kind is MeasurementKind.Circularity or MeasurementKind.Circle or MeasurementKind.CombineCircle or MeasurementKind.Arc)
        {
            var polarBtn = new Button { Content = "真圆度极坐标图…", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 5, 0) };
            polarBtn.Click += (_, _) =>
            {
                try
                {
                    var fakeRun = new RunResult { Items = [item], Unit = item.Unit };
                    new RoundnessPolarWindow(fakeRun, item.ItemId) { Owner = this }.ShowDialog();
                }
                catch (Exception ex) { UiDialog.Show(this, ex.Message, "真圆度极坐标图", MessageBoxButton.OK, MessageBoxImage.Warning); }
            };
            DockPanel.SetDock(polarBtn, Dock.Right); footer.Children.Add(polarBtn);
        }
        export.Click += (_, _) => { var dialog = new SaveFileDialog { Filter = "CSV 文件|*.csv", FileName = "逐段明细.csv" }; if (dialog.ShowDialog(this) == true) try { ExportCsv(dialog.FileName); } catch (Exception error) { MessageBox.Show(this, error.Message, "导出未完成"); } };
        footer.Children.Add(new TextBlock { Text = image is null ? "原始图像不可用，仍可查看已保存数值。" : "单击右侧任意分段可在图中高亮位置（绿=OK，红=NG，白=未评估）。", Foreground = Hex("#525C68"), FontSize = 11 });
        footerBar.Child = footer;
        DockPanel.SetDock(footerBar, Dock.Bottom); outer.Children.Add(footerBar);

        // Body
        var body = new Grid { Margin = new Thickness(8) };
        body.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new() { Width = new GridLength(410) });
        outer.Children.Add(body);

        var canvasBorder = new Border { Background = Hex("#0B0D10"), BorderBrush = Hex("#8F98A4"), BorderThickness = new Thickness(1), ClipToBounds = true, Child = _canvas };
        _canvas.ImageSource = image; body.Children.Add(canvasBorder);
        Grid.SetColumn(_table, 1); _table.Margin = new Thickness(8, 0, 0, 0); body.Children.Add(_table);

        _table.Columns.Add(new DataGridTextColumn { Header = "段", Binding = new Binding(nameof(SegmentRow.段)), Width = 44 });
        _table.Columns.Add(new DataGridTextColumn { Header = "测量值", Binding = new Binding(nameof(SegmentRow.测量值)), Width = new DataGridLength(1.2, DataGridLengthUnitType.Star), MinWidth = 84 });
        _table.Columns.Add(new DataGridTextColumn { Header = "单位", Binding = new Binding(nameof(SegmentRow.单位)), Width = 44 });
        _table.Columns.Add(new DataGridTextColumn { Header = "下限", Binding = new Binding(nameof(SegmentRow.下限)), Width = new DataGridLength(0.9, DataGridLengthUnitType.Star), MinWidth = 64 });
        _table.Columns.Add(new DataGridTextColumn { Header = "上限", Binding = new Binding(nameof(SegmentRow.上限)), Width = new DataGridLength(0.9, DataGridLengthUnitType.Star), MinWidth = 64 });
        _table.Columns.Add(new DataGridTextColumn { Header = "判定", Binding = new Binding(nameof(SegmentRow.判定)), Width = new DataGridLength(0.7, DataGridLengthUnitType.Star), MinWidth = 54 });
        _table.RowStyle = SampleRowStyle();

        _table.ItemsSource = _samples.Select(sample => new SegmentRow(
            sample.Index,
            sample.Value.ToString("0.######", CultureInfo.InvariantCulture),
            item.Unit,
            sample.Verdict == "未评估" || !sample.HasLowerLimit ? "—" : sample.LowerLimit.ToString("0.######", CultureInfo.InvariantCulture),
            sample.Verdict == "未评估" || !sample.HasUpperLimit ? "—" : sample.UpperLimit.ToString("0.######", CultureInfo.InvariantCulture),
            sample.Verdict)).ToList();
        _table.SelectionChanged += (_, _) => Refresh(); Refresh();
    }

    internal static Style SampleRowStyle()
    {
        var rowStyle = new Style(typeof(DataGridRow));
        var ngTrigger = new DataTrigger { Binding = new System.Windows.Data.Binding("判定"), Value = "NG" };
        ngTrigger.Setters.Add(new Setter(ForegroundProperty, Hex("#C42B2B")));
        ngTrigger.Setters.Add(new Setter(BackgroundProperty, Hex("#FFF1F1")));
        var okTrigger = new DataTrigger { Binding = new System.Windows.Data.Binding("判定"), Value = "OK" };
        okTrigger.Setters.Add(new Setter(ForegroundProperty, Hex("#14704E")));
        rowStyle.Triggers.Add(ngTrigger); rowStyle.Triggers.Add(okTrigger);
        return rowStyle;
    }

    internal void SelectSegmentForVerification(int index)
    {
        var target = _table.Items.Cast<SegmentRow>().FirstOrDefault(r => r.段 == index);
        if (target is not null)
        {
            _table.SelectedItem = target;
            _table.ScrollIntoView(target);
            Refresh();
        }
    }

    public void ExportCsv(string path)
    {
        static string E(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";
        var rows = new List<string> { "项目,段,测量值,单位,下限,上限,判定" };
        rows.AddRange(_samples.Select(sample => string.Join(",", E(_item.Name), sample.Index, sample.Value.ToString("G17", CultureInfo.InvariantCulture), E(_item.Unit), sample.Verdict == "未评估" ? "" : sample.LowerLimit.ToString("G17", CultureInfo.InvariantCulture), sample.Verdict == "未评估" ? "" : sample.UpperLimit.ToString("G17", CultureInfo.InvariantCulture), E(sample.Verdict))));
        File.WriteAllLines(path, rows, new UTF8Encoding(true));
    }

    void Refresh()
    {
        var overlays = new List<CanvasOverlay>(); if (_item.Geometry.Count > 0) overlays.Add(OverlayForResult(_item));
        if (_table.SelectedItem is SegmentRow row && row.段 > 0 && row.段 <= _item.SampleGeometry.Count && _item.SampleGeometry[row.段 - 1] is { Count: >= 2 } segment)
        {
            var a = segment[0]; var b = segment[^1];
            var segPrefix = UiStrings.IsDefaultLanguage ? $"第 {row.段} 段" : UiStrings.IsEnglish ? $"Seg #{row.段}" : $"区間 {row.段}";
            var segVerdict = FlashMeasure.Core.Localization.LocalizationManager.VerdictDisplay(row.判定);
            overlays.Add(new("selected-segment", "line", a.X, a.Y, b.X, b.Y, segPrefix + " · " + segVerdict, row.判定, DisplayContour: segment.Select(p => new Point(p.X, p.Y)).ToList()));
            _canvas.SelectedId = "selected-segment";
        }
        _canvas.Overlays = overlays;
    }

    internal static CanvasOverlay OverlayForResult(ItemResult item)
    {
        var a = item.Geometry[0]; var b = item.Geometry.Count > 1 ? item.Geometry[^1] : a;
        var circle = MeasurementCatalog.IsCircleKind(item.Kind) || MeasurementCatalog.IsArcKind(item.Kind) || item.Kind is MeasurementKind.Circularity or MeasurementKind.CircularPitch;
        var kind = item.Kind == MeasurementKind.LinearPitch ? "sample-path"
            : item.Kind == MeasurementKind.CircularPitch ? "circular-pitch"
            : item.Kind == MeasurementKind.Profile ? "profile"
            : MeasurementCatalog.IsArcKind(item.Kind) ? "arc"
            : circle ? "circle"
            : MeasurementCatalog.IsPointKind(item.Kind) ? "point" : "line";
        var dispName = UiStrings.IsDefaultLanguage ? item.Name : FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(item.Name);
        var verdictDisp = FlashMeasure.Core.Localization.LocalizationManager.VerdictDisplay(item.Verdict);
        return new(item.ItemId, kind, a.X, a.Y, circle ? a.X + item.Radius : b.X, circle ? a.Y : b.Y, dispName + " · " + (item.Value is { } value ? value.ToString("0.######", CultureInfo.InvariantCulture) + " " + item.Unit : verdictDisp), item.Verdict, item.EdgePoints.Select(point => new Point(point.X, point.Y)).ToList(), item.StartAngleDegrees, item.EndAngleDegrees, item.DisplayContour.Select(point => new Point(point.X, point.Y)).ToList(), item.SampleGeometry.Select(segment => (IReadOnlyList<Point>)segment.Select(point => new Point(point.X, point.Y)).ToList()).ToList(), item.SampleResults.Count == item.SampleGeometry.Count ? item.SampleResults.Select(sample => sample.Verdict).ToList() : null, DisplayContours: item.DisplayContours.Count > 0 ? item.DisplayContours.Select(poly => (IReadOnlyList<Point>)poly.Select(point => new Point(point.X, point.Y)).ToList()).ToList() : null);
    }

    sealed record SegmentRow(int 段, string 测量值, string 单位, string 下限, string 上限, string 判定);
}
