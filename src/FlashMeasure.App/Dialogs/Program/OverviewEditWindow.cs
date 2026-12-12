using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using FlashMeasure.Core;

namespace FlashMeasure.App;

/// <summary>instrument layout spec: Overview editor for item reordering, value offset compensation, and visibility control.</summary>
public sealed class OverviewEditWindow : Window
{
    private readonly MeasurementProgram _program;
    private readonly RunResult? _lastRun;
    private readonly List<OverviewRow> _allRows = [];
    private readonly ObservableCollection<OverviewRow> _visibleRows = [];
    private readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false,
        CanUserAddRows = false,
        CanUserDeleteRows = false,
        IsReadOnly = false,
        SelectionMode = DataGridSelectionMode.Single,
        RowHeight = 27,
        ColumnHeaderHeight = 28,
        RowHeaderWidth = 0
    };
    private readonly RadioButton _filterAll = new() { Content = "所有的要素", IsChecked = true, Margin = new Thickness(0, 0, 16, 0) };
    private readonly RadioButton _filterMeasured = new() { Content = "测量要素", Margin = new Thickness(0, 0, 16, 0) };
    private readonly RadioButton _filterReference = new() { Content = "要素工具及辅助要素" };
    private readonly Button _upBtn = new() { Content = "向上", Padding = new Thickness(12, 4, 12, 4) };
    private readonly Button _downBtn = new() { Content = "向下", Padding = new Thickness(12, 4, 12, 4) };
    private readonly TextBlock _status = new() { Foreground = Hex("#4B5563"), FontSize = 11 };

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public OverviewEditWindow(MeasurementProgram program, RunResult? lastRun)
    {
        _program = program;
        _lastRun = lastRun;
        Title = "一览编辑 · 顺序更换";
        Width = 1040; Height = 560; MinWidth = 760; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") };
        Content = outer;

        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(45, 50, 58), Color.FromRgb(30, 34, 40), 90),
            BorderBrush = Hex("#1B1E24"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8, 14, 8),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new Border { Width = 4, Height = 15, Background = Hex("#EA8322"), Margin = new Thickness(0, 0, 9, 0) },
                    new TextBlock { Text = "概括编辑 — 要素一览、补偿值与显示顺序", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White }
                }
            }
        };
        DockPanel.SetDock(topBar, Dock.Top);
        outer.Children.Add(topBar);

        // Filter strip (instrument layout spec: 显示对象)
        var filterBox = new GroupBox { Header = "显示对象", Margin = new Thickness(10, 8, 10, 4) };
        var filterStack = new StackPanel { Orientation = Orientation.Horizontal };
        filterStack.Children.Add(_filterAll);
        filterStack.Children.Add(_filterMeasured);
        filterStack.Children.Add(_filterReference);
        filterBox.Content = filterStack;
        DockPanel.SetDock(filterBox, Dock.Top);
        outer.Children.Add(filterBox);

        // Footer bar: [向上] [向下] | [取消] [确定]
        var footer = new Border { Background = Hex("#DFE3E8"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(10, 7, 10, 7) };
        var footDock = new DockPanel { LastChildFill = false };
        var orderBtns = new StackPanel { Orientation = Orientation.Horizontal };
        _upBtn.Click += (_, _) => MoveSelected(-1);
        _downBtn.Click += (_, _) => MoveSelected(1);
        orderBtns.Children.Add(_upBtn);
        orderBtns.Children.Add(_downBtn);
        orderBtns.Children.Add(new TextBlock { Text = "不显示的测量要素不参与整体 OK / NG 判定。", FontSize = 11, Foreground = Hex("#525C68"), Margin = new Thickness(12, 0, 0, 0) });
        DockPanel.SetDock(orderBtns, Dock.Left);
        footDock.Children.Add(orderBtns);

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var cancelBtn = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(14, 5, 14, 5) };
        var okBtn = new Button { Content = "确定", IsDefault = true, Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(18, 5, 18, 5) };
        okBtn.Click += (_, _) => { try { ApplyAndValidate(); DialogResult = true; } catch (Exception ex) { UiDialog.Show(this, ex.Message, "概括编辑检查", MessageBoxButton.OK, MessageBoxImage.Warning); } };
        rightBtns.Children.Add(cancelBtn);
        rightBtns.Children.Add(okBtn);
        DockPanel.SetDock(rightBtns, Dock.Right);
        footDock.Children.Add(rightBtns);
        footer.Child = footDock;
        DockPanel.SetDock(footer, Dock.Bottom);
        outer.Children.Add(footer);

        var statusBar = new Border { Background = Hex("#ECEEF2"), BorderBrush = Hex("#C2C9D2"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 4, 12, 4), Child = _status };
        DockPanel.SetDock(statusBar, Dock.Bottom);
        outer.Children.Add(statusBar);

        var body = new Border { Margin = new Thickness(10, 4, 10, 6), Child = _grid };
        outer.Children.Add(body);

        _grid.Columns.Add(ReadOnlyCol("No.", "Index", 38));
        var nameCol = EditCol("要素名称", "Name", 132);
        nameCol.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
        nameCol.MinWidth = 110;
        _grid.Columns.Add(nameCol);
        _grid.Columns.Add(EditCol("所属图层", "Layer", 82));
        _grid.Columns.Add(ReadOnlyCol("类型", "KindText", 98));
        _grid.Columns.Add(ReadOnlyCol("判定", "Verdict", 54));
        _grid.Columns.Add(ReadOnlyCol("测量结果", "MeasuredText", 80));
        _grid.Columns.Add(ReadOnlyCol("单位", "Unit", 40));
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = "公差判定", Binding = new Binding("Evaluate") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 62 });
        _grid.Columns.Add(EditCol("设计值", "NominalText", 74));
        _grid.Columns.Add(EditCol("公差上限", "UpperText", 72));
        _grid.Columns.Add(EditCol("公差下限", "LowerText", 72));
        _grid.Columns.Add(EditCol("警报上限", "WarnUpperText", 72));
        _grid.Columns.Add(EditCol("警报下限", "WarnLowerText", 72));
        _grid.Columns.Add(EditCol("测量值补偿", "OffsetText", 76));
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = "显示设定", Binding = new Binding("ShowInResults") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 64 });

        var unit = _program.Calibration.Method == "none" ? "px" : _program.Calibration.Unit;
        foreach (var item in _program.Items)
        {
            var res = _lastRun?.Items.FirstOrDefault(r => r.ItemId == item.Id);
            var isAngle = item.Kind == MeasurementKind.Angle
                || (item.Kind == MeasurementKind.Chamfer && item.ValueMode == "angle")
                || (item.Kind == MeasurementKind.Thread && item.ValueMode == "flank-angle")
                || (MeasurementCatalog.IsPitchKind(item.Kind) && item.PitchMeasureType == "angle");
            var itemUnit = isAngle ? "°" : (res?.Unit ?? unit);
            _allRows.Add(new OverviewRow(item, itemUnit, res));
        }

        _filterAll.Checked += (_, _) => RebuildFilter();
        _filterMeasured.Checked += (_, _) => RebuildFilter();
        _filterReference.Checked += (_, _) => RebuildFilter();
        _grid.ItemsSource = _visibleRows;
        RebuildFilter();
    }

    private static DataGridTextColumn ReadOnlyCol(string header, string prop, double width) => new() { Header = header, Binding = new Binding(prop), IsReadOnly = true, Width = width };
    private static DataGridTextColumn EditCol(string header, string prop, double width) => new() { Header = header, Binding = new Binding(prop) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus }, IsReadOnly = false, Width = width };

    private void RebuildFilter(OverviewRow? keepSelected = null)
    {
        for (var i = 0; i < _allRows.Count; i++) _allRows[i].Index = i + 1;
        _visibleRows.Clear();
        foreach (var row in _allRows)
        {
            var isRef = MeasurementCatalog.IsReferenceItem(row.Source);
            if (_filterMeasured.IsChecked == true && isRef) continue;
            if (_filterReference.IsChecked == true && !isRef) continue;
            _visibleRows.Add(row);
        }
        if (keepSelected is not null && _visibleRows.Contains(keepSelected)) _grid.SelectedItem = keepSelected;
        _upBtn.IsEnabled = _downBtn.IsEnabled = _filterAll.IsChecked == true;
        _status.Text = $"显示 {_visibleRows.Count} / {_allRows.Count} 个要素；切换为「所有的要素」时可调整上下顺序。";
    }

    internal void MoveSelected(int delta)
    {
        if (_filterAll.IsChecked != true || _grid.SelectedItem is not OverviewRow row) return;
        var idx = _allRows.IndexOf(row);
        var next = idx + delta;
        if (idx < 0 || next < 0 || next >= _allRows.Count) return;
        _allRows.RemoveAt(idx);
        _allRows.Insert(next, row);
        RebuildFilter(row);
        _grid.ScrollIntoView(row);
    }

    internal void SelectRowForVerification(int index)
    {
        if (index >= 0 && index < _visibleRows.Count) _grid.SelectedItem = _visibleRows[index];
    }

    internal void SetVisibilityForVerification(string itemId, bool visible)
    {
        var row = _allRows.First(r => r.Source.Id == itemId);
        row.ShowInResults = visible;
    }

    internal void ApplyAndValidate()
    {
        _grid.CommitEdit(DataGridEditingUnit.Cell, true);
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        var updates = new List<(OverviewRow Row, bool Eval, double Nom, double Lo, double Hi, double? Wlo, double? Whi, double Offset)>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in _allRows)
        {
            if (string.IsNullOrWhiteSpace(row.Name)) throw new InvalidOperationException("要素名称不能为空。");
            var trimmedName = row.Name.Trim();
            if (!seenNames.Add(trimmedName))
                throw new InvalidOperationException($"存在重复要素名称「{trimmedName}」，请确保每个要素名称唯一。");
            var isRef = MeasurementCatalog.IsReferenceItem(row.Source);
            if (isRef)
            {
                updates.Add((row, false, row.Source.Nominal, row.Source.LowerTolerance, row.Source.UpperTolerance, row.Source.WarningLowerTolerance, row.Source.WarningUpperTolerance, 0));
                continue;
            }
            static double Req(string text, string label)
            {
                if (!double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || !double.IsFinite(n))
                    throw new FormatException(label + " 必须为有效数字。");
                return n;
            }
            static double? Opt(string text, string label) => string.IsNullOrWhiteSpace(text) ? null : Req(text, label);

            var nom = Req(row.NominalText, $"{row.Name} 设计值");
            var hi = Req(row.UpperText, $"{row.Name} 公差上限");
            var lo = Req(row.LowerText, $"{row.Name} 公差下限");
            var whi = Opt(row.WarnUpperText, $"{row.Name} 警报上限");
            var wlo = Opt(row.WarnLowerText, $"{row.Name} 警报下限");
            var offset = Req(row.OffsetText, $"{row.Name} 测量值补偿");
            var evalTol = row.Evaluate;
            var isCumPitch = MeasurementCatalog.IsPitchKind(row.Source.Kind) && row.Source.PitchMeasureType == "cumulative";
            var useLower = !isCumPitch && row.Source.EvaluateLowerTolerance;
            var useUpper = row.Source.EvaluateUpperTolerance;
            if (useLower && useUpper && lo > hi) throw new InvalidOperationException($"{row.Name}：公差下限不得大于上限。");
            if (evalTol && useLower && useUpper && Math.Abs(hi - lo) < 1e-9 && lo > 0)
                throw new InvalidOperationException($"{row.Name}：公差下限与上限均为正数 +{hi:0.####}（区间宽度为 0，必定判 NG）；如需对称公差，请将下限设为 -{hi:0.####}。");
            if (useLower && wlo is double wl && (wl < lo || (useUpper && wl > hi))) throw new InvalidOperationException($"{row.Name}：警报下限须位于公差上下限之间。");
            if (useUpper && whi is double wu && ((useLower && wu < lo) || wu > hi)) throw new InvalidOperationException($"{row.Name}：警报上限须位于公差上下限之间。");
            if (useLower && useUpper && wlo is double wl2 && whi is double wu2 && wl2 > wu2) throw new InvalidOperationException($"{row.Name}：警报下限不得大于警报上限。");
            updates.Add((row, evalTol, nom, lo, hi, wlo, whi, offset));
        }

        var renames = new List<(string OldName, string NewName)>();
        _program.Items.Clear();
        foreach (var u in updates)
        {
            var item = u.Row.Source;
            var oldName = item.Name;
            var newName = u.Row.Name.Trim();
            if (!string.Equals(oldName, newName, StringComparison.Ordinal))
                renames.Add((oldName, newName));
            item.Name = newName;
            item.Layer = string.IsNullOrWhiteSpace(u.Row.Layer) ? "默认图层" : u.Row.Layer.Trim();
            item.ShowInResults = u.Row.ShowInResults;
            if (!MeasurementCatalog.IsReferenceItem(item))
            {
                item.EvaluateTolerance = u.Eval;
                item.Nominal = u.Nom;
                item.LowerTolerance = u.Lo;
                item.UpperTolerance = u.Hi;
                item.WarningLowerTolerance = u.Wlo;
                item.WarningUpperTolerance = u.Whi;
                item.ValueOffset = u.Offset;
            }
            _program.Items.Add(item);
        }
        // Rewrite formula references atomically via unique placeholders so swapped names (A<->B) never collide
        if (renames.Count > 0)
        {
            var placeholders = renames.Select((r, idx) => (r.OldName, r.NewName, Token: $"__FM_RENAME_{idx}_{Guid.NewGuid():N}__")).ToList();
            foreach (var calc in _program.Items.Where(i => i.Kind == MeasurementKind.Calculation && !string.IsNullOrWhiteSpace(i.Formula)))
            {
                var expr = calc.Formula;
                foreach (var p in placeholders)
                {
                    expr = expr.Replace("\"" + p.OldName + "\"", "\"" + p.Token + "\"", StringComparison.Ordinal);
                    expr = expr.Replace("[" + p.OldName + "]", "[" + p.Token + "]", StringComparison.Ordinal);
                }
                foreach (var p in placeholders)
                {
                    expr = expr.Replace("\"" + p.Token + "\"", "\"" + p.NewName + "\"", StringComparison.Ordinal);
                    expr = expr.Replace("[" + p.Token + "]", "[" + p.NewName + "]", StringComparison.Ordinal);
                }
                calc.Formula = expr;
            }
        }
    }

    internal sealed class OverviewRow : INotifyPropertyChanged
    {
        public MeasurementItem Source { get; }
        public string KindText { get; }
        public string Verdict { get; }
        public string MeasuredText { get; }
        public string Unit { get; }
        public string InitialNominal { get; }
        public string InitialUpper { get; }
        public string InitialLower { get; }
        private readonly bool _isRef;

        private int _index;
        private string _name, _layer, _nominal, _upper, _lower, _warnUpper, _warnLower, _offset;
        private bool _evaluate, _showInResults;

        public OverviewRow(MeasurementItem item, string unit, ItemResult? result)
        {
            Source = item;
            _isRef = MeasurementCatalog.IsReferenceItem(item);
            KindText = item.ManualMeasurement && item.Kind == MeasurementKind.Line
                ? "手动线段"
                : MeasurementCatalog.KindLabel(item.Kind).Split('·')[0].Trim();
            var hasNumericValue = result?.Value is double v && double.IsFinite(v);
            Unit = (_isRef && !hasNumericValue) ? "—" : unit;
            Verdict = result is null
                ? "—"
                : (_isRef && result.Verdict == "OK"
                    ? "参考"
                    : (result.IsWarning ? "警告OK" : result.Verdict));
            MeasuredText = result?.Value is double mv && double.IsFinite(mv)
                ? mv.ToString("0.###", CultureInfo.InvariantCulture)
                : (result != null && _isRef && result.Verdict == "OK" ? "已生成" : "—");
            _name = item.Name;
            _layer = string.IsNullOrWhiteSpace(item.Layer) ? "默认图层" : item.Layer;
            _evaluate = !_isRef && item.EvaluateTolerance;
            _showInResults = item.ShowInResults;
            _nominal = InitialNominal = _isRef ? "—" : F(item.Nominal);
            _upper = InitialUpper = _isRef ? "—" : F(item.UpperTolerance);
            _lower = InitialLower = _isRef ? "—" : F(item.LowerTolerance);
            _warnUpper = _isRef ? "—" : (item.WarningUpperTolerance is double wu ? F(wu) : "");
            _warnLower = _isRef ? "—" : (item.WarningLowerTolerance is double wl ? F(wl) : "");
            _offset = _isRef ? "—" : F(item.ValueOffset);
        }

        private static string F(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);

        public int Index { get => _index; set { _index = value; Changed(nameof(Index)); } }
        public string Name { get => _name; set { _name = value; Changed(nameof(Name)); } }
        public string Layer { get => _layer; set { _layer = value; Changed(nameof(Layer)); } }
        public bool Evaluate { get => _evaluate; set { var v = !_isRef && value; if (_evaluate != v) { _evaluate = v; Changed(nameof(Evaluate)); } } }
        public string NominalText { get => _nominal; set { _nominal = value; Changed(nameof(NominalText)); } }
        public string UpperText { get => _upper; set { _upper = value; Changed(nameof(UpperText)); } }
        public string LowerText { get => _lower; set { _lower = value; Changed(nameof(LowerText)); } }
        public string WarnUpperText { get => _warnUpper; set { _warnUpper = value; Changed(nameof(WarnUpperText)); } }
        public string WarnLowerText { get => _warnLower; set { _warnLower = value; Changed(nameof(WarnLowerText)); } }
        public string OffsetText { get => _offset; set { _offset = value; Changed(nameof(OffsetText)); } }
        public bool ShowInResults { get => _showInResults; set { _showInResults = value; Changed(nameof(ShowInResults)); } }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Changed(string prop) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }
}
