using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using FlashMeasure.Core;

namespace FlashMeasure.App;

/// <summary>instrument layout spec: Batch tolerance & warning threshold editor with AUTO nominal fill and ISO 2768 table.</summary>
public sealed class BatchToleranceWindow : Window
{
    private readonly MeasurementProgram _program;
    private readonly RunResult? _lastRun;
    private readonly ObservableCollection<ToleranceRow> _rows = [];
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
    private readonly ComboBox _gradeBox = new()
    {
        Width = 156,
        Margin = new Thickness(4, 0, 6, 0),
        ItemsSource = new[] { "ISO 2768-fH 精级", "ISO 2768-mK 中级", "ISO 2768-cL 粗级", "ISO 2768-vL 极粗级" },
        SelectedIndex = 1
    };
    private readonly ComboBox _iso286CodeBox = new()
    {
        Width = 86,
        Height = 25,
        IsEditable = true,
        Margin = new Thickness(4, 0, 6, 0),
        ItemsSource = new[] { "H7", "H8", "H6", "G7", "F7", "JS7", "K7", "M7", "N7", "P7", "h6", "h7", "g6", "f7", "e8", "d9", "js6", "k6", "m6", "n6", "p6" },
        Text = "H7"
    };
    private readonly CheckBox _autoWarn = new() { Content = "80% 警报", IsChecked = true, Margin = new Thickness(0, 0, 8, 0), FontSize = 11 };
    private readonly TextBlock _status = new() { Foreground = Hex("#4B5563"), FontSize = 11 };

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    private readonly string _dataDir;

    public BatchToleranceWindow(MeasurementProgram program, RunResult? lastRun, string? dataDir = null)
    {
        _program = program;
        _lastRun = lastRun;
        _dataDir = dataDir ?? LocalSettingsStore.Load().DataDirectory;
        Title = "公差批量设定";
        AppTheme.ApplyWorkAreaBounds(this, 1020, 600, 860, 460);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") };
        Content = outer;

        // instrument layout spec signature amber-gold top header banner
        var header = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(224, 152, 42), Color.FromRgb(196, 126, 26), 90),
            BorderBrush = Hex("#9E6414"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 7, 14, 7)
        };
        var hStack = new StackPanel();
        hStack.Children.Add(new TextBlock { Text = "公差批量设定", FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        hStack.Children.Add(new TextBlock { Text = "单击设计值、公差上下限与警报上下限直接编辑；当公差下限为 0 时输入上限会自动填充对称下限。", FontSize = 11, Foreground = Hex("#FFF5E0"), Margin = new Thickness(0, 2, 0, 0) });
        header.Child = hStack;
        DockPanel.SetDock(header, Dock.Top);
        outer.Children.Add(header);

        // Bottom instrument action bar: [AUTO] [清除] | [ISO 2768 公差表] [公差表应用] | [取消] [确定]
        var footer = new Border { Background = Hex("#DFE3E8"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(10, 7, 10, 7) };
        var footDock = new DockPanel { LastChildFill = false };

        var leftTools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var autoBtn = new Button { Content = "AUTO", ToolTip = "在设计值为 0 的项目中，自动填入上次试测结果的四舍五入值", Padding = new Thickness(12, 4, 12, 4), FontWeight = FontWeights.SemiBold };
        autoBtn.Click += (_, _) => AutoFillNominals();
        var clearBtn = new Button { Content = "清除公差", ToolTip = "清除所有行的上下限并取消判定", Padding = new Thickness(10, 4, 10, 4) };
        clearBtn.Click += (_, _) => ClearLimits();
        leftTools.Children.Add(autoBtn);
        leftTools.Children.Add(clearBtn);
        leftTools.Children.Add(new Border { Width = 1, Height = 18, Background = Hex("#AEB6C0"), Margin = new Thickness(8, 0, 8, 0) });
        leftTools.Children.Add(new TextBlock { Text = "一般公差表：", FontSize = 11, Foreground = Hex("#3A424D") });
        leftTools.Children.Add(_gradeBox);
        leftTools.Children.Add(_autoWarn);
        var applyTableBtn = new Button { Content = "公差表应用", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 4, 0) };
        applyTableBtn.Click += (_, _) =>
        {
            if (!EnsureCalibratedForLinearTable(_gradeBox.SelectedItem?.ToString() ?? "ISO 2768", out var onlyAngles)) return;
            if (!PromptOverwriteMode(out var overwriteExisting)) return;
            ApplyToleranceTable(overwriteExisting: overwriteExisting, anglesOnly: onlyAngles);
        };
        leftTools.Children.Add(applyTableBtn);
        var customTableBtn = new Button { Content = "公差表管理…", Padding = new Thickness(10, 4, 10, 4), ToolTip = "管理 ISO 2768 标准表与企业自定义 .fmtol 分段公差表" };
        customTableBtn.Click += (_, _) => OpenCustomToleranceTable();
        leftTools.Children.Add(customTableBtn);
        DockPanel.SetDock(leftTools, Dock.Left);
        footDock.Children.Add(leftTools);

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var cancelBtn = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(14, 5, 14, 5) };
        var okBtn = new Button { Content = "确定", IsDefault = true, Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(18, 5, 18, 5) };
        okBtn.Click += (_, _) => { try { ApplyAndValidate(); DialogResult = true; } catch (Exception ex) { UiDialog.Show(this, ex.Message, "公差检查", MessageBoxButton.OK, MessageBoxImage.Warning); } };
        rightBtns.Children.Add(cancelBtn);
        rightBtns.Children.Add(okBtn);
        DockPanel.SetDock(rightBtns, Dock.Right);
        footDock.Children.Add(rightBtns);
        footer.Child = footDock;
        DockPanel.SetDock(footer, Dock.Bottom);
        outer.Children.Add(footer);

        // Status strip directly above footer
        var statusBar = new Border { Background = Hex("#ECEEF2"), BorderBrush = Hex("#C2C9D2"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 4, 12, 4), Child = _status };
        DockPanel.SetDock(statusBar, Dock.Bottom);
        outer.Children.Add(statusBar);

        // ISO 286 Hole/Shaft quick-fit bar directly above editable grid
        var iso286Bar = new Border
        {
            Background = Hex("#EDF5FC"),
            BorderBrush = Hex("#B9D5F0"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 5, 12, 5)
        };
        var iso286Stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        iso286Stack.Children.Add(new TextBlock { Text = "ISO 286 孔轴配合（选中行）：", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#123F73"), VerticalAlignment = VerticalAlignment.Center });
        iso286Stack.Children.Add(_iso286CodeBox);
        var applyFitBtn = new Button { Content = "套用到选中行", Padding = new Thickness(10, 3, 10, 3), FontSize = 11 };
        applyFitBtn.Click += (_, _) => ApplyIso286ToSelectedRow();
        iso286Stack.Children.Add(applyFitBtn);
        iso286Stack.Children.Add(new TextBlock { Text = "支持孔（大写 H7/G7/F7/JS7/K7/M7/P7）与轴（小写 h6/g6/f7/e8/js6/k6/m6/p6），自动按标定单位换算。", FontSize = 10.5, Foreground = Hex("#4B5563"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) });
        iso286Bar.Child = iso286Stack;
        DockPanel.SetDock(iso286Bar, Dock.Top);
        outer.Children.Add(iso286Bar);

        // Editable Grid
        var body = new Border { Margin = new Thickness(10, 8, 10, 6), Child = _grid };
        outer.Children.Add(body);

        _grid.Columns.Add(ReadOnlyCol("No.", "Index", 42));
        _grid.Columns.Add(new DataGridTextColumn { Header = "测量项目", Binding = new Binding("Name"), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 140 });
        _grid.Columns.Add(ReadOnlyCol("当前实测", "MeasuredText", 84));
        _grid.Columns.Add(ReadOnlyCol("单位", "Unit", 46));
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = "判定", Binding = new Binding("Evaluate") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 46 });
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = "限上", Binding = new Binding("EvalUpper") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 44 });
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = "限下", Binding = new Binding("EvalLower") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 44 });
        _grid.Columns.Add(EditCol("设计值", "NominalText", 82));
        _grid.Columns.Add(EditCol("公差上限", "UpperText", 80));
        _grid.Columns.Add(EditCol("公差下限", "LowerText", 80));
        _grid.Columns.Add(EditCol("警报上限", "WarnUpperText", 80));
        _grid.Columns.Add(EditCol("警报下限", "WarnLowerText", 80));

        LoadRows();
        _grid.ItemsSource = _rows;
        _status.Text = _rows.Count == 0
            ? "当前程序没有可设公差的尺寸项目（辅助参考要素不参与尺寸公差判定）。"
            : $"共 {_rows.Count} 项尺寸测量可设定公差与警报阈值；留空警报上下限表示不启用带警告 OK。";
    }

    private static DataGridTextColumn ReadOnlyCol(string header, string prop, double width) => new()
    {
        Header = header,
        Binding = new Binding(prop),
        IsReadOnly = true,
        Width = width
    };

    private static DataGridTextColumn EditCol(string header, string prop, double width) => new()
    {
        Header = header,
        Binding = new Binding(prop) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus },
        IsReadOnly = false,
        Width = width
    };

    private void LoadRows()
    {
        _rows.Clear();
        var unit = _program.Calibration.Method == "none" ? "px" : _program.Calibration.Unit;
        var index = 1;
        foreach (var item in _program.Items)
        {
            if (MeasurementCatalog.IsReferenceItem(item)) continue;
            if (item.HideLabel && !item.EvaluateTolerance) continue;
            var res = _lastRun?.Items.FirstOrDefault(r => r.ItemId == item.Id);
            var isAngle = item.Kind == MeasurementKind.Angle
                || (item.Kind == MeasurementKind.Chamfer && item.ValueMode == "angle")
                || (item.Kind == MeasurementKind.Thread && item.ValueMode == "flank-angle")
                || (MeasurementCatalog.IsPitchKind(item.Kind) && item.PitchMeasureType == "angle");
            var itemUnit = isAngle ? "°" : (res?.Unit ?? unit);
            _rows.Add(new ToleranceRow(item, index++, itemUnit, res?.Value));
        }
    }

    private bool EnsureCalibratedForLinearTable(string tableName, out bool anglesOnly)
    {
        anglesOnly = false;
        if (_program.Calibration.Method != "none") return true;
        var hasAngles = _rows.Any(r => r.Unit == "°" && !IsIncompatibleWithLinearTable(r.Source));
        if (!hasAngles)
        {
            UiDialog.Show(this,
                $"当前程序尚未标定（测量单位为 px），不能将基于毫米 (mm) 分段的「{tableName}」公差表直接应用到像素项目。\n请先在「标定 / 世界坐标」完成光学标定，或手动输入像素公差。",
                "未标定单位禁止套用", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        var choice = MessageBox.Show(this,
            $"当前程序尚未标定（测量单位为 px），基于 mm 的线性公差不可套用到像素尺寸。\n是否仅对程序中的角度项目（°）套用「{tableName}」角度公差？",
            "未标定单位提醒", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (choice != MessageBoxResult.Yes) return false;
        anglesOnly = true;
        return true;
    }

    private bool PromptOverwriteMode(out bool overwriteExisting)
    {
        overwriteExisting = true;
        if (!_rows.Any(r => r.Evaluate)) return true;
        var res = MessageBox.Show(this,
            "部分项目已启用公差判定。\n\n• 点击「是」：仅填充尚未启用公差的项目（保留已有公差，推荐）\n• 点击「否」：覆盖全部项目公差\n• 点击「取消」：中止应用",
            "公差表应用范围",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);
        if (res == MessageBoxResult.Cancel) return false;
        overwriteExisting = res == MessageBoxResult.No;
        return true;
    }

    private static bool IsIncompatibleWithLinearTable(MeasurementItem item) =>
        item.Kind == MeasurementKind.Calculation
        || (item.Kind == MeasurementKind.AreaPerimeter && (string.IsNullOrEmpty(item.ValueMode) || item.ValueMode == "area"));

    internal void AutoFillNominals()
    {
        var filled = 0;
        foreach (var row in _rows)
        {
            if (MeasurementCatalog.IsGeometricTolerance(row.Source.Kind)) continue;
            if (MeasurementCatalog.IsPitchKind(row.Source.Kind) && row.Source.PitchMeasureType is "cumulative" or "partial-cumulative") continue;
            if (row.MeasuredValue is not double v || !double.IsFinite(v)) continue;
            if (double.TryParse(row.NominalText, NumberStyles.Float, CultureInfo.InvariantCulture, out var cur) && Math.Abs(cur) > 1e-12) continue;
            var digits = row.Unit == "°" ? 1 : 2;
            row.NominalText = Math.Round(v, digits).ToString("0.###", CultureInfo.InvariantCulture);
            filled++;
        }
        _status.Text = filled > 0
            ? $"AUTO 已为 {filled} 个设计值为 0 的项目填入四舍五入后的试测值。"
            : "没有可自动填入的项目（需先执行试测，且仅对设计值为 0 的非形位/累积误差项目生效）。";
    }

    private void ClearLimits()
    {
        foreach (var row in _rows)
        {
            row.Evaluate = false;
            row.UpperText = "0";
            row.LowerText = "0";
            row.WarnUpperText = "";
            row.WarnLowerText = "";
        }
        _status.Text = "已清除所有公差与警报设定，点击「确定」应用。";
    }

    private void OpenCustomToleranceTable()
    {
        var dlg = new ToleranceTableWindow(_dataDir) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.SelectedPreset is not { } preset) return;
        if (!EnsureCalibratedForLinearTable(preset.Name, out var onlyAngles)) return;
        if (!PromptOverwriteMode(out var overwriteExisting)) return;
        ApplyPreset(preset, _autoWarn.IsChecked == true, overwriteExisting, onlyAngles);
    }

    private static void ApplyToleranceToRow(ToleranceRow row, double tol, bool withWarn)
    {
        row.Evaluate = true;
        if (MeasurementCatalog.IsGeometricTolerance(row.Source.Kind))
        {
            row.NominalText = "0";
            row.EvalLower = false;
            row.EvalUpper = true;
            row.LowerText = "0";
            row.UpperText = tol.ToString("0.####", CultureInfo.InvariantCulture);
            row.WarnLowerText = "";
            row.WarnUpperText = withWarn ? Math.Round(tol * 0.8, 4).ToString("0.####", CultureInfo.InvariantCulture) : "";
            return;
        }
        row.EvalLower = true;
        row.EvalUpper = true;
        row.UpperText = tol.ToString("0.####", CultureInfo.InvariantCulture);
        row.LowerText = (-tol).ToString("0.####", CultureInfo.InvariantCulture);
        if (withWarn)
        {
            var wt = Math.Round(tol * 0.8, 4);
            row.WarnUpperText = wt.ToString("0.####", CultureInfo.InvariantCulture);
            row.WarnLowerText = (-wt).ToString("0.####", CultureInfo.InvariantCulture);
        }
        else
        {
            row.WarnUpperText = "";
            row.WarnLowerText = "";
        }
    }

    private void ApplyIso286ToSelectedRow()
    {
        if (_grid.SelectedItem is not ToleranceRow row)
        {
            UiDialog.Show(this, "请先在表格中单击选中需要套用 ISO 286 孔轴公差的尺寸行。", "ISO 286 孔轴套用", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (row.Unit == "°" || MeasurementCatalog.IsGeometricTolerance(row.Source.Kind) || IsIncompatibleWithLinearTable(row.Source))
        {
            UiDialog.Show(this, $"「{row.Name}」不是线性/孔径尺寸项目，无法套用 ISO 286 孔轴配合公差。", "ISO 286 孔轴套用", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _grid.CommitEdit(DataGridEditingUnit.Cell, true);
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        if (!double.TryParse(row.NominalText?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var nom) || !double.IsFinite(nom) || nom <= 0)
        {
            if (row.MeasuredValue is double mv && double.IsFinite(mv) && mv > 0)
            {
                nom = Math.Round(mv, 2);
                row.NominalText = nom.ToString("0.###", CultureInfo.InvariantCulture);
            }
            else
            {
                UiDialog.Show(this, $"请先为「{row.Name}」填写大于 0 的设计值（或点击下方 AUTO 自动填入）。", "ISO 286 孔轴套用", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
        var calUnit = _program.Calibration.Method == "none" ? "px" : _program.Calibration.Unit;
        var code = _iso286CodeBox.Text?.Trim();
        if (!Iso286Fits.TryLookupInUnit(nom, calUnit, code, out var upDev, out var loDev, out var mmRes, out var err) || mmRes is null)
        {
            UiDialog.Show(this, err, "ISO 286 孔轴套用", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        row.Evaluate = true;
        row.EvalUpper = true;
        row.EvalLower = true;
        row.UpperText = upDev.ToString("0.#####", CultureInfo.InvariantCulture);
        row.LowerText = loDev.ToString("0.#####", CultureInfo.InvariantCulture);
        if (_autoWarn.IsChecked == true)
        {
            var mid = 0.5 * (upDev + loDev);
            var halfWarn = 0.4 * (upDev - loDev);
            row.WarnUpperText = Math.Round(mid + halfWarn, 5).ToString("0.#####", CultureInfo.InvariantCulture);
            row.WarnLowerText = Math.Round(mid - halfWarn, 5).ToString("0.#####", CultureInfo.InvariantCulture);
        }
        else
        {
            row.WarnUpperText = "";
            row.WarnLowerText = "";
        }
        _status.Text = $"已为「{row.Name}」（Ø{mmRes.NominalMm:0.###} {mmRes.Code}）套用 ISO 286 偏差：上 {upDev:+0.####;-0.####;0} / 下 {loDev:+0.####;-0.####;0} {calUnit}。";
    }

    internal void ApplyPreset(ToleranceTablePreset preset, bool withWarn, bool overwriteExisting = true, bool anglesOnly = false)
    {
        var applied = 0;
        var calUnit = _program.Calibration.Method == "none" ? "px" : _program.Calibration.Unit;
        var unitScale = ToleranceTableStore.UnitScaleFromMm(calUnit);
        foreach (var row in _rows)
        {
            if (IsIncompatibleWithLinearTable(row.Source)) continue;
            if (!overwriteExisting && row.Evaluate) continue;
            if (anglesOnly && row.Unit != "°") continue;
            if (!double.TryParse(row.NominalText, NumberStyles.Float, CultureInfo.InvariantCulture, out var nom) || !double.IsFinite(nom)) continue;
            var tol = ToleranceTableStore.ResolvePresetToleranceInUnit(_program, _lastRun, row.Source, preset, unitScale, nom);
            if (tol <= 0) continue;
            ApplyToleranceToRow(row, tol, withWarn);
            applied++;
        }
        _status.Text = $"已对 {applied} 个项目应用公差表「{preset.Name}」" + (withWarn ? "（含 ±80% 警报阈值）。" : "。");
    }

    internal void ApplyToleranceTable(int? gradeOverride = null, bool? withWarningOverride = null, bool overwriteExisting = true, bool anglesOnly = false)
    {
        var grade = gradeOverride ?? _gradeBox.SelectedIndex;
        var withWarn = withWarningOverride ?? (_autoWarn.IsChecked == true);
        var builtIns = ToleranceTableStore.BuiltInPresets();
        var preset = builtIns[Math.Clamp(grade, 0, Math.Min(3, builtIns.Count - 1))];
        ApplyPreset(preset, withWarn, overwriteExisting, anglesOnly);
    }

    internal void ApplyAndValidate()
    {
        _grid.CommitEdit(DataGridEditingUnit.Cell, true);
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        var parsed = new List<(MeasurementItem Item, bool Eval, bool EvalLo, bool EvalHi, double Nom, double Lo, double Hi, double? Wlo, double? Whi)>();
        foreach (var row in _rows)
        {
            static double ParseReq(string text, string label)
            {
                if (!double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || !double.IsFinite(n))
                    throw new FormatException(label + " 必须为有效数字。");
                return n;
            }
            static double? ParseOpt(string text, string label)
            {
                if (string.IsNullOrWhiteSpace(text)) return null;
                return ParseReq(text, label);
            }
            var nom = ParseReq(row.NominalText, $"{row.Name} 设计值");
            var hi = ParseReq(row.UpperText, $"{row.Name} 公差上限");
            var lo = ParseReq(row.LowerText, $"{row.Name} 公差下限");
            var whi = ParseOpt(row.WarnUpperText, $"{row.Name} 警报上限");
            var wlo = ParseOpt(row.WarnLowerText, $"{row.Name} 警报下限");
            if (row.Evaluate && !row.EvalLower && !row.EvalUpper)
                throw new InvalidOperationException($"{row.Name}：启用公差判定时至少须勾选下限或上限之一。");
            if (row.EvalLower && row.EvalUpper && lo > hi) throw new InvalidOperationException($"{row.Name}：公差下限不得大于上限。");
            if (row.Evaluate && row.EvalLower && row.EvalUpper && Math.Abs(hi - lo) < 1e-9 && lo > 0)
                throw new InvalidOperationException($"{row.Name}：公差下限与上限均为正数 +{hi:0.####}（区间宽度为 0，必定判 NG）；如需对称公差，请将下限设为 -{hi:0.####}。");
            if (row.EvalLower && wlo is double wl && (wl < lo || (row.EvalUpper && wl > hi))) throw new InvalidOperationException($"{row.Name}：警报下限须位于公差上下限之间。");
            if (row.EvalUpper && whi is double wu && ((row.EvalLower && wu < lo) || wu > hi)) throw new InvalidOperationException($"{row.Name}：警报上限须位于公差上下限之间。");
            if (row.EvalLower && row.EvalUpper && wlo is double wl2 && whi is double wu2 && wl2 > wu2) throw new InvalidOperationException($"{row.Name}：警报下限不得大于警报上限。");
            parsed.Add((row.Source, row.Evaluate, row.EvalLower, row.EvalUpper, nom, lo, hi, wlo, whi));
        }
        foreach (var p in parsed)
        {
            p.Item.EvaluateTolerance = p.Eval;
            p.Item.EvaluateLowerTolerance = p.EvalLo;
            p.Item.EvaluateUpperTolerance = p.EvalHi;
            p.Item.Nominal = p.Nom;
            p.Item.LowerTolerance = p.Lo;
            p.Item.UpperTolerance = p.Hi;
            p.Item.WarningLowerTolerance = p.Wlo;
            p.Item.WarningUpperTolerance = p.Whi;
        }
    }

    internal sealed class ToleranceRow : INotifyPropertyChanged
    {
        public MeasurementItem Source { get; }
        public int Index { get; }
        public string Name => Source.Name;
        public string Unit { get; }
        public double? MeasuredValue { get; }
        public string MeasuredText => MeasuredValue is double v && double.IsFinite(v) ? v.ToString("0.###", CultureInfo.InvariantCulture) : "—";

        private bool _evaluate, _evalLower, _evalUpper;
        private string _nominal, _upper, _lower, _warnUpper, _warnLower;

        public ToleranceRow(MeasurementItem item, int index, string unit, double? measured)
        {
            Source = item; Index = index; Unit = unit; MeasuredValue = measured;
            _evaluate = item.EvaluateTolerance;
            _evalLower = item.EvaluateLowerTolerance;
            _evalUpper = item.EvaluateUpperTolerance;
            _nominal = F(item.Nominal);
            _upper = F(item.UpperTolerance);
            _lower = F(item.LowerTolerance);
            _warnUpper = item.WarningUpperTolerance is double wu ? F(wu) : "";
            _warnLower = item.WarningLowerTolerance is double wl ? F(wl) : "";
        }

        private static string F(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);

        public bool Evaluate { get => _evaluate; set { _evaluate = value; Changed(nameof(Evaluate)); } }
        public bool EvalLower { get => _evalLower; set { _evalLower = value; Changed(nameof(EvalLower)); } }
        public bool EvalUpper { get => _evalUpper; set { _evalUpper = value; Changed(nameof(EvalUpper)); } }
        public string NominalText { get => _nominal; set { _nominal = value; Changed(nameof(NominalText)); } }
        public string UpperText
        {
            get => _upper;
            set
            {
                _upper = value;
                Changed(nameof(UpperText));
                // instrument layout spec: when lower is 0 and positive upper is entered (two-sided), mirror negative lower automatically
                if (_evalLower && double.TryParse(_lower, NumberStyles.Float, CultureInfo.InvariantCulture, out var lo) && Math.Abs(lo) < 1e-12 &&
                    double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var hi) && hi > 0)
                {
                    LowerText = F(-hi);
                }
            }
        }
        public string LowerText { get => _lower; set { _lower = value; Changed(nameof(LowerText)); } }
        public string WarnUpperText { get => _warnUpper; set { _warnUpper = value; Changed(nameof(WarnUpperText)); } }
        public string WarnLowerText { get => _warnLower; set { _warnLower = value; Changed(nameof(WarnLowerText)); } }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Changed(string prop) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }
}
