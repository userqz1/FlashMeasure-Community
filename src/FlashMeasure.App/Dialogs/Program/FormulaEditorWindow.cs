using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FlashMeasure.Core;

namespace FlashMeasure.App;

/// <summary>instrument layout spec Calculation tool dialog with interactive scientific keypad and live formula evaluation.</summary>
public sealed class FormulaEditorWindow : Window
{
    private readonly MeasurementProgram _program;
    private readonly RunResult? _lastRun;
    private readonly TextBox _name = new() { Height = 26, Padding = new Thickness(6, 3, 6, 3) };
    private readonly TextBox _formula = new()
    {
        Height = 64, TextWrapping = TextWrapping.Wrap, AcceptsReturn = false,
        FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"), FontSize = 13.5,
        Padding = new Thickness(7, 5, 7, 5), Background = Brushes.White
    };
    private readonly TextBlock _previewValue = new()
    {
        FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"), FontSize = 15, FontWeight = FontWeights.Bold,
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _previewNote = new() { FontSize = 10.5, Foreground = Hex("#525D6B") };
    private readonly ComboBox _refPicker = new() { DisplayMemberPath = "Name", Height = 26 };
    private readonly ComboBox _unitBox = new() { DisplayMemberPath = "Label", SelectedValuePath = "Value", Height = 26 };
    private readonly TextBox _nominal = new() { Height = 25, Text = "0" };
    private readonly TextBox _upper = new() { Height = 25, Text = "1" };
    private readonly TextBox _lower = new() { Height = 25, Text = "-1" };
    private readonly TextBox _warnUpper = new() { Height = 25, Text = "" };
    private readonly TextBox _warnLower = new() { Height = 25, Text = "" };
    private readonly CheckBox _evaluate = new() { Content = "启用上下偏差公差判定", IsChecked = true, FontSize = 11.5 };

    public MeasurementItem Item { get; private set; }
    private sealed record UnitChoice(string Value, string Label);

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public FormulaEditorWindow(MeasurementProgram program, RunResult? lastRun, MeasurementItem? edit = null)
    {
        _program = program;
        _lastRun = lastRun;
        Item = edit is null
            ? new MeasurementItem
            {
                Kind = MeasurementKind.Calculation,
                Name = "运算" + (program.Items.Count(i => i.Kind == MeasurementKind.Calculation) + 1),
                Formula = "",
                FormulaUnit = "auto",
                Nominal = 0, LowerTolerance = -1, UpperTolerance = 1,
                EvaluateTolerance = false
            }
            : JsonSerializer.Deserialize<MeasurementItem>(JsonSerializer.Serialize(edit, ProgramStorage.JsonOptions), ProgramStorage.JsonOptions)!;

        Title = "运算工具（公式设定）";
        var wa = SystemParameters.WorkArea;
        Width = Math.Min(540, wa.Width - 24);
        Height = Math.Min(700, wa.Height - 24);
        MinWidth = Math.Min(480, wa.Width - 24);
        MinHeight = Math.Min(520, wa.Height - 24);
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") };
        Content = outer;

        // instrument layout spec Green Header
        var header = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(52, 168, 83), Color.FromRgb(39, 136, 65), 90),
            BorderBrush = Hex("#1F6F34"), BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8, 14, 8)
        };
        var hStack = new StackPanel();
        hStack.Children.Add(new TextBlock { Text = "运算工具", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        hStack.Children.Add(new TextBlock { Text = "创建任意运算公式（引号内为测量项目名，三角函数采用角度制）", FontSize = 10.5, Foreground = Hex("#E3F7E8"), Margin = new Thickness(0, 2, 0, 0) });
        header.Child = hStack;
        DockPanel.SetDock(header, Dock.Top); outer.Children.Add(header);

        // Footer
        var footer = new Border { Background = Hex("#DCE0E6"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 7, 12, 7) };
        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(16, 5, 16, 5) };
        var ok = new Button { Content = "确定", IsDefault = true, Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(20, 5, 20, 5) };
        ok.Click += (_, _) => { try { ApplyAndValidate(); DialogResult = true; } catch (Exception ex) { UiDialog.Show(this, ex.Message, "运算公式检查", MessageBoxButton.OK, MessageBoxImage.Warning); } };
        btnRow.Children.Add(cancel); btnRow.Children.Add(ok);
        footer.Child = btnRow;
        DockPanel.SetDock(footer, Dock.Bottom); outer.Children.Add(footer);

        var body = new StackPanel { Margin = new Thickness(12, 8, 12, 8) };
        outer.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        // Name row
        var nameGrid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        nameGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        nameGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nameGrid.Children.Add(new TextBlock { Text = "要素名称", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Foreground = Hex("#303842") });
        Grid.SetColumn(_name, 1); nameGrid.Children.Add(_name);
        body.Children.Add(nameGrid);

        // Expression Box + Live Preview Readout (instrument layout spec)
        var exprFrame = new Border { Background = Hex("#F5F7FA"), BorderBrush = Hex("#9BA5B2"), BorderThickness = new Thickness(1), Padding = new Thickness(0) };
        var exprStack = new StackPanel();
        exprStack.Children.Add(_formula);
        var readoutBar = new Border { Background = Hex("#E5EAF0"), BorderBrush = Hex("#C2CBD6"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(8, 4, 8, 4) };
        var readoutDock = new DockPanel();
        DockPanel.SetDock(_previewValue, Dock.Right); readoutDock.Children.Add(_previewValue);
        var readoutLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        readoutLeft.Children.Add(new TextBlock { Text = "运算结果  ", FontWeight = FontWeights.SemiBold, Foreground = Hex("#2F3944"), FontSize = 11.5 });
        readoutLeft.Children.Add(_previewNote);
        readoutDock.Children.Add(readoutLeft);
        readoutBar.Child = readoutDock;
        exprStack.Children.Add(readoutBar);
        exprFrame.Child = exprStack;
        body.Children.Add(exprFrame);

        // Element insert bar
        var refRow = new Grid { Margin = new Thickness(0, 8, 0, 6) };
        refRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        refRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        refRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        refRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        refRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var scalarItems = _program.Items.Where(i => i.Id != Item.Id && !MeasurementCatalog.IsReferenceItem(i)).ToList();
        _refPicker.ItemsSource = scalarItems;
        if (scalarItems.Count > 0) _refPicker.SelectedIndex = 0;
        refRow.Children.Add(_refPicker);
        var insertBtn = new Button { Content = "插入", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(5, 0, 0, 0), Style = (Style)Application.Current.FindResource("PrimaryButton") };
        insertBtn.Click += (_, _) => { if (_refPicker.SelectedItem is MeasurementItem m) InsertText($"\"{m.Name}\""); };
        Grid.SetColumn(insertBtn, 1); refRow.Children.Add(insertBtn);
        var bsBtn = new Button { Content = "BS", ToolTip = "删除光标前一个字符", Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(5, 0, 0, 0) };
        bsBtn.Click += (_, _) => Backspace();
        Grid.SetColumn(bsBtn, 2); refRow.Children.Add(bsBtn);
        var delBtn = new Button { Content = "DEL", ToolTip = "删除光标后一个字符（或选中文本）", Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(4, 0, 0, 0) };
        delBtn.Click += (_, _) => DeleteForward();
        Grid.SetColumn(delBtn, 3); refRow.Children.Add(delBtn);
        var clrBtn = new Button { Content = "清空", ToolTip = "清空整个运算公式", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(4, 0, 0, 0) };
        clrBtn.Click += (_, _) => { _formula.Clear(); _formula.Focus(); };
        Grid.SetColumn(clrBtn, 4); refRow.Children.Add(clrBtn);
        body.Children.Add(refRow);

        // Exact instrument layout spec Scientific Keypad
        var keypad = new System.Windows.Controls.Primitives.UniformGrid { Columns = 7, Rows = 5, Margin = new Thickness(0, 0, 0, 8) };
        (string Label, string Insert, bool IsFunc, string Tip)[] keys =
        [
            ("MAX", "Max(", true, "最大值 Max(a, b, ...)"),
            ("MIN", "Min(", true, "最小值 Min(a, b, ...)"),
            ("AVE", "Ave(", true, "平均值 Ave(a, b, ...)"),
            ("(", "(", false, "左括号"),
            (")", ")", false, "右括号"),
            (",", ",", false, "参数分隔符"),
            ("^", "^", false, "乘方"),

            ("ABS", "Abs(", true, "绝对值 Abs(x)"),
            ("σ", "StDev(", true, "样本标准差 StDev(a, b, ...)"),
            ("√", "Sqrt(", true, "平方根 Sqrt(x)"),
            ("7", "7", false, "7"),
            ("8", "8", false, "8"),
            ("9", "9", false, "9"),
            ("/", "/", false, "除"),

            ("ARC", "Arc(", true, "圆弧长 Arc(半径, 角度°)"),
            ("CRD", "Chord(", true, "弦长 Chord(半径, 角度°)"),
            ("π", "Pi", true, "圆周率 3.141593"),
            ("4", "4", false, "4"),
            ("5", "5", false, "5"),
            ("6", "6", false, "6"),
            ("*", "*", false, "乘"),

            ("SIN", "Sin(", true, "正弦 Sin(角度°)"),
            ("ASIN", "Asin(", true, "反正弦 Asin(x) → 度"),
            ("COS", "Cos(", true, "余弦 Cos(角度°)"),
            ("1", "1", false, "1"),
            ("2", "2", false, "2"),
            ("3", "3", false, "3"),
            ("-", "-", false, "减"),

            ("ACOS", "Acos(", true, "反余弦 Acos(x) → 度"),
            ("TAN", "Tan(", true, "正切 Tan(角度°)"),
            ("ATAN", "Atan(", true, "反正切 Atan(x) → 度"),
            ("0", "0", false, "0"),
            (".", ".", false, "小数点"),
            ("Auto", "", true, "填入当前运算结果作为设计值"),
            ("+", "+", false, "加")
        ];
        foreach (var k in keys)
        {
            var btn = new Button
            {
                Content = k.Label, ToolTip = k.Tip, Height = 30, Margin = new Thickness(1.5),
                FontSize = k.IsFunc ? 11 : 12.5, FontWeight = k.IsFunc ? FontWeights.SemiBold : FontWeights.Normal,
                Background = k.IsFunc ? Hex("#E8EEF5") : Brushes.White
            };
            if (k.Label == "Auto")
            {
                btn.Background = Hex("#DDF2E3");
                btn.Click += (_, _) =>
                {
                    if (TryEvaluatePreview(out var v, out _)) _nominal.Text = v.ToString("0.####", CultureInfo.InvariantCulture);
                };
            }
            else
            {
                var insertStr = k.Insert;
                btn.Click += (_, _) => InsertText(insertStr);
            }
            keypad.Children.Add(btn);
        }
        body.Children.Add(keypad);

        // Tolerance & Unit Group (instrument layout spec)
        var tolGroup = new GroupBox { Header = "公差与单位设定", Padding = new Thickness(8, 6, 8, 6) };
        var tolStack = new StackPanel();
        var row1 = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        for (var i = 0; i < 3; i++) row1.ColumnDefinitions.Add(new ColumnDefinition());
        AddCell(row1, 0, "设计值", _nominal);
        AddCell(row1, 1, "公差上限 (+)", _upper);
        AddCell(row1, 2, "公差下限 (-)", _lower);
        tolStack.Children.Add(row1);

        var row2 = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        for (var i = 0; i < 3; i++) row2.ColumnDefinitions.Add(new ColumnDefinition());
        AddCell(row2, 0, "警报上限（可选）", _warnUpper);
        AddCell(row2, 1, "警报下限（可选）", _warnLower);
        _unitBox.ItemsSource = new UnitChoice[]
        {
            new("auto", "跟随标定单位"),
            new("mm", "mm"),
            new("um", "μm"),
            new("inch", "inch"),
            new("px", "px"),
            new("°", "度 (°)"),
            new("mm²", "mm²"),
            new("none", "无单位")
        };
        AddCell(row2, 2, "单位", _unitBox);
        tolStack.Children.Add(row2);
        tolStack.Children.Add(_evaluate);
        tolGroup.Content = tolStack;
        body.Children.Add(tolGroup);

        // Populate fields
        _name.Text = Item.Name;
        _formula.Text = Item.Formula;
        _nominal.Text = Fmt(Item.Nominal);
        _upper.Text = Fmt(Item.UpperTolerance);
        _lower.Text = Fmt(Item.LowerTolerance);
        _warnUpper.Text = Item.WarningUpperTolerance is double wu ? Fmt(wu) : "";
        _warnLower.Text = Item.WarningLowerTolerance is double wl ? Fmt(wl) : "";
        _unitBox.SelectedValue = string.IsNullOrEmpty(Item.FormulaUnit) ? "auto" : Item.FormulaUnit;
        _evaluate.IsChecked = Item.EvaluateTolerance;

        // instrument layout spec convenience: typing upper tol when lower == 0 auto-mirrors -upper
        _upper.LostFocus += (_, _) =>
        {
            if (double.TryParse(_upper.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var u) && u > 0 &&
                double.TryParse(_lower.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var l) && Math.Abs(l) < 1e-12)
                _lower.Text = Fmt(-u);
        };
        _formula.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();
    }

    private static string Fmt(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    private static void AddCell(Grid grid, int col, string label, Control ctrl)
    {
        var p = new StackPanel { Margin = new Thickness(col == 0 ? 0 : 4, 0, col == 2 ? 0 : 4, 0) };
        p.Children.Add(new TextBlock { Text = label, FontSize = 10.5, Foreground = Hex("#4B5563"), Margin = new Thickness(0, 0, 0, 2) });
        p.Children.Add(ctrl);
        Grid.SetColumn(p, col);
        grid.Children.Add(p);
    }

    private void InsertText(string text)
    {
        var caret = _formula.CaretIndex;
        var current = _formula.Text;
        if (_formula.SelectionLength > 0)
        {
            current = current.Remove(_formula.SelectionStart, _formula.SelectionLength);
            caret = _formula.SelectionStart;
        }
        _formula.Text = current.Insert(caret, text);
        _formula.CaretIndex = caret + text.Length;
        _formula.Focus();
    }

    private void Backspace()
    {
        var caret = _formula.CaretIndex;
        if (_formula.SelectionLength > 0)
        {
            _formula.Text = _formula.Text.Remove(_formula.SelectionStart, _formula.SelectionLength);
            _formula.CaretIndex = _formula.SelectionStart;
        }
        else if (caret > 0)
        {
            _formula.Text = _formula.Text.Remove(caret - 1, 1);
            _formula.CaretIndex = caret - 1;
        }
        _formula.Focus();
    }

    private void DeleteForward()
    {
        var caret = _formula.CaretIndex;
        if (_formula.SelectionLength > 0)
        {
            _formula.Text = _formula.Text.Remove(_formula.SelectionStart, _formula.SelectionLength);
            _formula.CaretIndex = _formula.SelectionStart;
        }
        else if (caret < _formula.Text.Length)
        {
            _formula.Text = _formula.Text.Remove(caret, 1);
            _formula.CaretIndex = caret;
        }
        _formula.Focus();
    }

    private bool TryEvaluatePreview(out double value, out string message)
    {
        value = double.NaN;
        if (string.IsNullOrWhiteSpace(_formula.Text))
        {
            message = "请输入公式";
            return false;
        }
        try
        {
            var missingRun = false;
            value = FormulaEvaluator.Evaluate(_formula.Text, name =>
            {
                if (_lastRun?.Items.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.Ordinal)) is { Value: double v, Verdict: not "未测出" })
                    return v;
                var exists = _program.Items.Any(p => string.Equals(p.Name, name, StringComparison.Ordinal));
                if (!exists) throw new InvalidOperationException($"未找到项目「{name}」");
                missingRun = true;
                return 1.0;
            });
            message = missingRun ? "语法有效（执行试测后显示实测预览）" : "基于当前试测结果实时预览";
            return !missingRun;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return false;
        }
    }

    private void UpdatePreview()
    {
        if (TryEvaluatePreview(out var val, out var msg))
        {
            _previewValue.Text = val.ToString("0.######", CultureInfo.InvariantCulture);
            _previewValue.Foreground = Hex("#14704E");
            _previewNote.Text = msg;
        }
        else if (msg.StartsWith("语法有效", StringComparison.Ordinal))
        {
            _previewValue.Text = "-----";
            _previewValue.Foreground = Hex("#2C7FD0");
            _previewNote.Text = msg;
        }
        else
        {
            _previewValue.Text = string.IsNullOrWhiteSpace(_formula.Text) ? "-----" : "ERROR";
            _previewValue.Foreground = string.IsNullOrWhiteSpace(_formula.Text) ? Hex("#6B7785") : Hex("#C42B2B");
            _previewNote.Text = msg;
        }
    }

    public void SetFormulaForVerification(string name, string formula, double nominal, double lower, double upper, bool evaluate = true, string unit = "auto")
    {
        _name.Text = name;
        _formula.Text = formula;
        _nominal.Text = Fmt(nominal);
        _lower.Text = Fmt(lower);
        _upper.Text = Fmt(upper);
        _evaluate.IsChecked = evaluate;
        _unitBox.SelectedValue = unit;
        UpdatePreview();
    }

    public MeasurementItem ApplyAndValidate()
    {
        if (string.IsNullOrWhiteSpace(_name.Text)) throw new FormatException("请填写运算要素名称。");
        var trimmedName = _name.Text.Trim();
        if (_program.Items.Any(existing => existing.Id != Item.Id && string.Equals(existing.Name.Trim(), trimmedName, StringComparison.Ordinal)))
            throw new FormatException($"要素名称「{trimmedName}」与现有测量项目重名，请使用唯一名称。");
        if (string.IsNullOrWhiteSpace(_formula.Text)) throw new FormatException("请输入运算公式。");
        var refs = FormulaEvaluator.ExtractReferencedNames(_formula.Text);
        foreach (var r in refs)
        {
            var match = _program.Items.FirstOrDefault(p => string.Equals(p.Name, r, StringComparison.Ordinal));
            if (match is null) throw new FormatException($"公式引用的项目「{r}」不存在。");
            if (match.Id == Item.Id) throw new FormatException("运算公式不能引用自身。");
        }
        // Deterministic pure syntax validation (no random GetHashCode probe collisions or domain rejections on Asin/Acos/Sqrt)
        FormulaEvaluator.ValidateSyntax(_formula.Text);

        // Indirect cycle detection across formulas & derived dependencies
        var byId = _program.Items.Where(i => i.Id != Item.Id).ToDictionary(i => i.Id, StringComparer.Ordinal);
        var byName = _program.Items.Where(i => i.Id != Item.Id).GroupBy(i => i.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal) { Item.Id };
        var visited = new HashSet<string>(StringComparer.Ordinal);
        void CheckCycle(string id)
        {
            if (id == Item.Id) throw new FormatException("运算公式形成循环引用，请重新选择上游项目。");
            if (visited.Contains(id) || !byId.TryGetValue(id, out var node)) return;
            if (!visiting.Add(id)) throw new FormatException("运算公式形成循环引用，请重新选择上游项目。");
            if (node.Kind == MeasurementKind.Calculation)
            {
                foreach (var rName in FormulaEvaluator.ExtractReferencedNames(node.Formula))
                {
                    if (string.Equals(rName, _name.Text.Trim(), StringComparison.Ordinal) || string.Equals(rName, Item.Name, StringComparison.Ordinal))
                        throw new FormatException("运算公式形成循环引用，请重新选择上游项目。");
                    if (byName.TryGetValue(rName, out var dep)) CheckCycle(dep.Id);
                }
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(node.ReferenceA)) CheckCycle(node.ReferenceA);
                if (!string.IsNullOrWhiteSpace(node.ReferenceB)) CheckCycle(node.ReferenceB);
                if (!string.IsNullOrWhiteSpace(node.ReferenceC)) CheckCycle(node.ReferenceC);
                foreach (var rid in node.ReferenceIds) if (!string.IsNullOrWhiteSpace(rid)) CheckCycle(rid);
                if (node.MaterialCondition is "MMC" or "LMC" && !string.IsNullOrWhiteSpace(node.SizeReferenceId)) CheckCycle(node.SizeReferenceId);
            }
            visiting.Remove(id);
            visited.Add(id);
        }
        foreach (var r in refs)
        {
            var match = _program.Items.FirstOrDefault(p => string.Equals(p.Name, r, StringComparison.Ordinal));
            if (match is not null) CheckCycle(match.Id);
        }

        static double Num(TextBox box, string label) =>
            double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v)
                ? v : throw new FormatException(label + "须为有限数字。");
        static double? Opt(TextBox box, string label) =>
            string.IsNullOrWhiteSpace(box.Text) ? null : Num(box, label);

        var nominal = Num(_nominal, "设计值");
        var lower = Num(_lower, "公差下限");
        var upper = Num(_upper, "公差上限");
        if (lower > upper) throw new FormatException("公差下限不得大于上限。");
        if (_evaluate.IsChecked == true && Math.Abs(upper - lower) < 1e-9 && lower > 0)
            throw new FormatException($"公差下限与上限均为正数 +{upper:0.####}（区间宽度为 0，必定判 NG）；如需对称公差，请将下限设为 -{upper:0.####}。");
        var wl = Opt(_warnLower, "警报下限");
        var wu = Opt(_warnUpper, "警报上限");
        if (wl is double wlv && (wlv < lower || wlv > upper)) throw new FormatException("警报下限须位于公差上下限内。");
        if (wu is double wuv && (wuv < lower || wuv > upper)) throw new FormatException("警报上限须位于公差上下限内。");
        if (wl is double a && wu is double b && a > b) throw new FormatException("警报下限不得大于警报上限。");

        Item.Kind = MeasurementKind.Calculation;
        Item.Name = _name.Text.Trim();
        Item.Formula = _formula.Text.Trim();
        Item.FormulaUnit = _unitBox.SelectedValue as string ?? "auto";
        Item.Nominal = nominal;
        Item.LowerTolerance = lower;
        Item.UpperTolerance = upper;
        Item.WarningLowerTolerance = wl;
        Item.WarningUpperTolerance = wu;
        Item.EvaluateTolerance = _evaluate.IsChecked == true;
        return Item;
    }
}
