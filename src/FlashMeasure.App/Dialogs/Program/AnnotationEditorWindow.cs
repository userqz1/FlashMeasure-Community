using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using FlashMeasure.Core;

namespace FlashMeasure.App;

/// <summary>
/// Editor dialog for managing canvas text notes and graphic marker overlays on measurement programs.
/// </summary>
public sealed class AnnotationEditorWindow : Window
{
    private readonly MeasurementProgram _program;
    private readonly int _imageWidth;
    private readonly int _imageHeight;
    private readonly ObservableCollection<AnnotationListItem> _items = [];
    private bool _syncing;

    private readonly ListBox _listBox = new() { BorderThickness = new Thickness(0), Background = Brushes.White };
    private readonly StackPanel _editorForm = new();
    private readonly TextBlock _emptyHint = new()
    {
        Text = "请选择左侧批注或点击「+ 新建文字批注 / + 新建图形标记」开始添加。",
        Foreground = Hex("#64748B"),
        FontSize = 12,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private readonly TextBox _nameBox = new() { Height = 26 };
    private readonly ComboBox _kindBox = new() { Height = 26 };
    private readonly ComboBox _shapeBox = new() { Height = 26 };
    private readonly TextBox _textBox = new()
    {
        Height = 52,
        MaxLength = 400,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        VerticalContentAlignment = VerticalAlignment.Top,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly TextBlock _charCountText = new() { FontSize = 10.5, Foreground = Hex("#64748B"), HorizontalAlignment = HorizontalAlignment.Right };

    private readonly TextBox _xBox = new() { Height = 25 };
    private readonly TextBox _yBox = new() { Height = 25 };
    private readonly TextBox _wBox = new() { Height = 25 };
    private readonly TextBox _hBox = new() { Height = 25 };
    private readonly TextBox _angleBox = new() { Height = 25 };
    private readonly ComboBox _fontSizeBox = new() { Height = 25 };

    private readonly TextBlock _textColorHexLabel = new() { FontFamily = new FontFamily("Consolas"), FontSize = 11, Foreground = Hex("#475569"), Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock _bgColorHexLabel = new() { FontFamily = new FontFamily("Consolas"), FontSize = 11, Foreground = Hex("#475569"), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Slider _opacitySlider = new() { Minimum = 0, Maximum = 100, TickFrequency = 5, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _opacityVal = new() { Width = 44, TextAlignment = TextAlignment.Right, FontFamily = new FontFamily("Consolas"), FontSize = 11.5 };

    private readonly Grid _previewStage = new() { Height = 96, ClipToBounds = true };
    private readonly TextBlock _statusText = new() { FontSize = 11, Foreground = Hex("#4B5563") };

    private readonly List<(string Hex, Border Swatch)> _textSwatches = [];
    private readonly List<(string Hex, Border Swatch)> _bgSwatches = [];

    private static readonly string[] TextColorPresets = ["#111827", "#FFFFFF", "#DC2626", "#1D4ED8", "#15803D", "#D97706", "#7C3AED"];
    private static readonly string[] BgColorPresets = ["#FFF59D", "#FEF2F2", "#EFF6FF", "#ECFDF5", "#FFF7ED", "#1E242C", "#FFFFFF"];

    private sealed class AnnotationListItem
    {
        public CanvasAnnotation Model { get; }
        public AnnotationListItem(CanvasAnnotation model) => Model = model;
        public string DisplayTitle => $"{(Model.Kind == "marker" ? "[标记]" : "[文字]")} {Model.Name}";
        public string DisplaySub => Model.Kind == "marker"
            ? $"{ShapeLabel(Model.MarkerShape)} · ({Model.X:0}, {Model.Y:0}) · {Model.Width:0}×{Model.Height:0}"
            : $"{(string.IsNullOrWhiteSpace(Model.Text) ? "(空文本)" : Model.Text.Replace('\r', ' ').Replace('\n', ' '))}";
        public override string ToString() => DisplayTitle;
    }

    private static SolidColorBrush Hex(string h)
    {
        try
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!;
            b.Freeze();
            return b;
        }
        catch
        {
            return Brushes.Gray;
        }
    }

    public AnnotationEditorWindow(MeasurementProgram program, int imageWidth, int imageHeight)
    {
        ArgumentNullException.ThrowIfNull(program);
        _program = program;
        _imageWidth = Math.Max(64, imageWidth);
        _imageHeight = Math.Max(64, imageHeight);

        Title = "文字批注与图形标记管理";
        AppTheme.ApplyWorkAreaBounds(this, 900, 710, 780, 600);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") };
        Content = outer;

        // Top Setup Green Header Bar
        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(46, 155, 75), Color.FromRgb(35, 128, 59), 90),
            BorderBrush = Hex("#1D6830"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 9, 14, 9),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "画布批注与图形标记编辑", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
                    new TextBlock { Text = $"图像坐标系范围：{_imageWidth} × {_imageHeight} px · 支持文字说明、箭头/圆圈/矩形框标记", FontSize = 11, Foreground = Hex("#DCFCE7"), Margin = new Thickness(0, 2, 0, 0) }
                }
            }
        };
        DockPanel.SetDock(topBar, Dock.Top);
        outer.Children.Add(topBar);

        // Footer Bar
        var footer = new Border
        {
            Background = Hex("#DFE3E8"),
            BorderBrush = Hex("#A7AFB9"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 7, 12, 7)
        };
        var fDock = new DockPanel();
        var btns = new StackPanel { Orientation = Orientation.Horizontal };
        var cancelBtn = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0) };
        var okBtn = new Button { Content = "确定", IsDefault = true, Padding = new Thickness(18, 5, 18, 5), Margin = new Thickness(0) };
        if (Application.Current?.TryFindResource("PrimaryButton") is Style primaryStyle)
            okBtn.Style = primaryStyle;
        okBtn.Click += Confirm_Click;
        btns.Children.Add(cancelBtn);
        btns.Children.Add(okBtn);
        DockPanel.SetDock(btns, Dock.Right);
        fDock.Children.Add(btns);
        fDock.Children.Add(_statusText);
        footer.Child = fDock;
        DockPanel.SetDock(footer, Dock.Bottom);
        outer.Children.Add(footer);

        // Main 2-column Body
        var body = new Grid { Margin = new Thickness(10, 8, 10, 8) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(252) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        outer.Children.Add(body);

        // Left: Annotation List + Add/Delete Toolbar
        var leftCard = new Border { Background = Brushes.White, BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(1) };
        var leftDock = new DockPanel();

        var addToolbar = new StackPanel { Background = Hex("#EDF0F4"), Margin = new Thickness(0) };
        var addTopRow = new UniformGrid { Columns = 2, Margin = new Thickness(6, 6, 6, 3) };
        var addNoteBtn = new Button { Content = "+ 新建文字批注", Padding = new Thickness(6, 4, 6, 4), FontSize = 11.5 };
        var addMarkerBtn = new Button { Content = "+ 新建图形标记", Padding = new Thickness(6, 4, 6, 4), FontSize = 11.5 };
        addNoteBtn.Click += (_, _) => AddNewAnnotation("note");
        addMarkerBtn.Click += (_, _) => AddNewAnnotation("marker");
        addTopRow.Children.Add(addNoteBtn);
        addTopRow.Children.Add(addMarkerBtn);
        addToolbar.Children.Add(addTopRow);

        var delRow = new DockPanel { Margin = new Thickness(6, 0, 6, 6) };
        var delBtn = new Button { Content = "删除选中", Padding = new Thickness(10, 3, 10, 3), FontSize = 11 };
        delBtn.Click += (_, _) => DeleteSelected();
        DockPanel.SetDock(delBtn, Dock.Right);
        delRow.Children.Add(delBtn);
        delRow.Children.Add(new TextBlock { Text = "已添加批注列表", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Hex("#475569") });
        addToolbar.Children.Add(delRow);

        var tbWrap = new Border { BorderBrush = Hex("#CBD1D9"), BorderThickness = new Thickness(0, 0, 0, 1), Child = addToolbar };
        DockPanel.SetDock(tbWrap, Dock.Top);
        leftDock.Children.Add(tbWrap);

        _listBox.ItemsSource = _items;
        _listBox.ItemTemplate = CreateListTemplate();
        _listBox.SelectionChanged += (_, _) => LoadSelectedIntoEditor();
        leftDock.Children.Add(_listBox);
        leftCard.Child = leftDock;
        Grid.SetColumn(leftCard, 0);
        body.Children.Add(leftCard);

        // Right: Property Editor & Live Preview
        var rightCard = new Border { Background = Hex("#F5F6F8"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(1), Padding = new Thickness(12, 10, 12, 10) };
        var rightContainer = new Grid();
        rightContainer.Children.Add(new ScrollViewer { Content = _editorForm, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        rightContainer.Children.Add(_emptyHint);
        rightCard.Child = rightContainer;
        Grid.SetColumn(rightCard, 2);
        body.Children.Add(rightCard);

        BuildEditorForm();
        LoadInitialAnnotations();
    }

    private void BuildEditorForm()
    {
        _kindBox.Items.Add("文字批注");
        _kindBox.Items.Add("图形标记");

        _shapeBox.Items.Add("箭头");
        _shapeBox.Items.Add("圆圈");
        _shapeBox.Items.Add("矩形框");

        foreach (var sz in new[] { 8, 9, 10, 11, 12, 14, 16, 18, 20, 22, 24, 28, 32, 36 })
            _fontSizeBox.Items.Add(sz);

        // Row 1: Name, Kind, Shape
        var row1 = new Grid();
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        AddColField(row1, 0, "要素名称", _nameBox, true);
        AddColField(row1, 1, "类型", _kindBox, true);
        AddColField(row1, 2, "标记形状", _shapeBox, false);
        _editorForm.Children.Add(row1);

        // Row 2: Text
        var textHeader = new DockPanel { Margin = new Thickness(0, 4, 0, 2) };
        DockPanel.SetDock(_charCountText, Dock.Right);
        textHeader.Children.Add(_charCountText);
        textHeader.Children.Add(new TextBlock { Text = "显示字符串（最多 400 字符）", FontSize = 11, Foreground = Hex("#4B5563") });
        _editorForm.Children.Add(textHeader);
        _textBox.Margin = new Thickness(0, 0, 0, 5);
        _editorForm.Children.Add(_textBox);

        // Row 3: Position & Size
        var geomGrp = new GroupBox { Margin = new Thickness(0, 0, 0, 5), Padding = new Thickness(7, 4, 7, 4) };
        var geomHeader = new StackPanel { Orientation = Orientation.Horizontal };
        geomHeader.Children.Add(new TextBlock { Text = "坐标位置与尺寸", VerticalAlignment = VerticalAlignment.Center });
        var centerBtn = new Button
        {
            Content = "置于图像中心",
            Padding = new Thickness(8, 1, 8, 1),
            FontSize = 10.5,
            Margin = new Thickness(10, 0, 0, 0)
        };
        centerBtn.Click += (_, _) =>
        {
            if (CurrentAnnotation() is not { } ann) return;
            _xBox.Text = Math.Round(Math.Max(0, (_imageWidth - ann.Width) * 0.5)).ToString(CultureInfo.InvariantCulture);
            _yBox.Text = Math.Round(Math.Max(0, (_imageHeight - ann.Height) * 0.5)).ToString(CultureInfo.InvariantCulture);
        };
        geomHeader.Children.Add(centerBtn);
        geomGrp.Header = geomHeader;
        var geomStack = new StackPanel();
        var g1 = new Grid();
        g1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AddColField(g1, 0, $"X 坐标 (0～{_imageWidth} px)", _xBox, true);
        AddColField(g1, 1, $"Y 坐标 (0～{_imageHeight} px)", _yBox, true);
        AddColField(g1, 2, "旋转角度 (°)", _angleBox, false);
        geomStack.Children.Add(g1);

        var g2 = new Grid();
        g2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AddColField(g2, 0, "宽度 (px)", _wBox, true);
        AddColField(g2, 1, "高度 (px)", _hBox, true);
        AddColField(g2, 2, "字号 (8～36 pt)", _fontSizeBox, false);
        geomStack.Children.Add(g2);
        geomGrp.Content = geomStack;
        _editorForm.Children.Add(geomGrp);

        // Row 4: Colors & Opacity
        var styleGrp = new GroupBox { Header = "颜色与背景透明度", Margin = new Thickness(0, 0, 0, 5), Padding = new Thickness(7, 4, 7, 4) };
        var styleStack = new StackPanel();
        styleStack.Children.Add(BuildSwatchRow("文字 / 线条颜色：", TextColorPresets, _textSwatches, _textColorHexLabel, hex =>
        {
            if (CurrentAnnotation() is not { } ann) return;
            ann.TextColorHex = hex;
            UpdateSwatchSelection();
            RefreshPreview();
        }));
        styleStack.Children.Add(BuildSwatchRow("背景填充颜色：", BgColorPresets, _bgSwatches, _bgColorHexLabel, hex =>
        {
            if (CurrentAnnotation() is not { } ann) return;
            ann.BackgroundColorHex = hex;
            UpdateSwatchSelection();
            RefreshPreview();
        }));

        var opRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        opRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(116) });
        opRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        opRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var opLbl = new TextBlock { Text = "背景透明度：", FontSize = 11.5, Foreground = Hex("#4B5563") };
        Grid.SetColumn(opLbl, 0);
        Grid.SetColumn(_opacitySlider, 1);
        Grid.SetColumn(_opacityVal, 2);
        opRow.Children.Add(opLbl);
        opRow.Children.Add(_opacitySlider);
        opRow.Children.Add(_opacityVal);
        styleStack.Children.Add(opRow);
        styleGrp.Content = styleStack;
        _editorForm.Children.Add(styleGrp);

        // Row 5: Live Mini Preview
        var prevGrp = new GroupBox { Header = "实时外观预览", Margin = new Thickness(0), Padding = new Thickness(6) };
        var prevBorder = new Border
        {
            Background = Hex("#141921"),
            BorderBrush = Hex("#3A4454"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Child = _previewStage
        };
        prevGrp.Content = prevBorder;
        _editorForm.Children.Add(prevGrp);

        // Wire live change events
        _nameBox.TextChanged += (_, _) => ApplyEditorToSelected();
        _kindBox.SelectionChanged += (_, _) => ApplyEditorToSelected();
        _shapeBox.SelectionChanged += (_, _) => ApplyEditorToSelected();
        _textBox.TextChanged += (_, _) => ApplyEditorToSelected();
        _xBox.TextChanged += (_, _) => ApplyEditorToSelected();
        _yBox.TextChanged += (_, _) => ApplyEditorToSelected();
        _wBox.TextChanged += (_, _) => ApplyEditorToSelected();
        _hBox.TextChanged += (_, _) => ApplyEditorToSelected();
        _angleBox.TextChanged += (_, _) => ApplyEditorToSelected();
        _fontSizeBox.SelectionChanged += (_, _) => ApplyEditorToSelected();
        _opacitySlider.ValueChanged += (_, _) => ApplyEditorToSelected();
    }

    private void LoadInitialAnnotations()
    {
        var source = _program.Annotations ?? [];
        foreach (var ann in source)
        {
            var clone = JsonSerializer.Deserialize<CanvasAnnotation>(
                JsonSerializer.Serialize(ann, ProgramStorage.JsonOptions), ProgramStorage.JsonOptions)!;
            _items.Add(new AnnotationListItem(clone));
        }
        if (_items.Count > 0)
            _listBox.SelectedIndex = 0;
        else
            LoadSelectedIntoEditor();
        UpdateStatus();
    }

    private void AddNewAnnotation(string kind)
    {
        var num = _items.Count + 1;
        var isMarker = kind == "marker";
        var w = isMarker ? 110.0 : 180.0;
        var h = isMarker ? 48.0 : 60.0;

        // Place each new annotation in the first non-overlapping slot so notes and markers never stack on top of each other.
        var maxX = Math.Max(16.0, _imageWidth - w - 16.0);
        var maxY = Math.Max(28.0, _imageHeight - h - 16.0);
        var baseX = Math.Clamp(Math.Round(_imageWidth * 0.14), 16.0, maxX);
        var baseY = Math.Clamp(Math.Round(_imageHeight * 0.14), 28.0, maxY);
        var chosenX = baseX;
        var chosenY = baseY;

        bool OverlapsExisting(double cx, double cy)
        {
            // Reserve 24 px above markers for their caption pill.
            var cand = new Rect(cx - 10, cy - 26, w + 20, h + 36);
            foreach (var existing in _items)
            {
                var m = existing.Model;
                var exRect = new Rect(m.X - 10, m.Y - 26, Math.Max(24, m.Width) + 20, Math.Max(20, m.Height) + 36);
                if (cand.IntersectsWith(exRect)) return true;
            }
            return false;
        }

        var found = false;
        for (var col = 0; col < 5 && !found; col++)
        {
            var cx = Math.Clamp(baseX + col * 220.0, 16.0, maxX);
            for (var row = 0; row < 8 && !found; row++)
            {
                var cy = Math.Clamp(baseY + row * 104.0, 28.0, maxY);
                if (!OverlapsExisting(cx, cy))
                {
                    chosenX = Math.Round(cx);
                    chosenY = Math.Round(cy);
                    found = true;
                }
            }
        }
        if (!found)
        {
            chosenX = Math.Round(Math.Clamp(baseX + (_items.Count % 4) * 190.0, 16.0, maxX));
            chosenY = Math.Round(Math.Clamp(baseY + (_items.Count / 4) * 100.0, 28.0, maxY));
        }

        var ann = new CanvasAnnotation
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = isMarker ? $"标记{num:000}" : $"批注{num:000}",
            Kind = isMarker ? "marker" : "note",
            MarkerShape = "arrow",
            Text = isMarker ? $"关注点 {num}" : "在此输入检测说明或工艺备注",
            X = chosenX,
            Y = chosenY,
            Width = w,
            Height = h,
            AngleDegrees = 0,
            FontSize = 12,
            TextColorHex = isMarker ? "#DC2626" : "#111827",
            BackgroundColorHex = isMarker ? "#FEF2F2" : "#FFF59D",
            OpacityPercent = 85
        };

        var entry = new AnnotationListItem(ann);
        _items.Add(entry);
        _listBox.SelectedItem = entry;
        UpdateStatus();
    }

    private void DeleteSelected()
    {
        if (_listBox.SelectedItem is not AnnotationListItem item) return;
        var idx = _items.IndexOf(item);
        _items.Remove(item);
        if (_items.Count > 0)
            _listBox.SelectedIndex = Math.Clamp(idx, 0, _items.Count - 1);
        else
            LoadSelectedIntoEditor();
        UpdateStatus();
    }

    private CanvasAnnotation? CurrentAnnotation() => (_listBox.SelectedItem as AnnotationListItem)?.Model;

    private void LoadSelectedIntoEditor()
    {
        var ann = CurrentAnnotation();
        if (ann is null)
        {
            _editorForm.Visibility = Visibility.Collapsed;
            _emptyHint.Visibility = Visibility.Visible;
            return;
        }

        _editorForm.Visibility = Visibility.Visible;
        _emptyHint.Visibility = Visibility.Collapsed;

        _syncing = true;
        _nameBox.Text = ann.Name ?? "";
        _kindBox.SelectedIndex = string.Equals(ann.Kind, "marker", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        _shapeBox.SelectedIndex = ann.MarkerShape switch
        {
            "circle" => 1,
            "rect" => 2,
            _ => 0
        };
        _shapeBox.IsEnabled = _kindBox.SelectedIndex == 1;
        _textBox.Text = ann.Text ?? "";
        _charCountText.Text = $"{_textBox.Text.Length} / 400";
        _xBox.Text = ann.X.ToString("0.#", CultureInfo.InvariantCulture);
        _yBox.Text = ann.Y.ToString("0.#", CultureInfo.InvariantCulture);
        _wBox.Text = ann.Width.ToString("0.#", CultureInfo.InvariantCulture);
        _hBox.Text = ann.Height.ToString("0.#", CultureInfo.InvariantCulture);
        _angleBox.Text = ann.AngleDegrees.ToString("0.#", CultureInfo.InvariantCulture);

        var fs = (int)Math.Clamp(Math.Round(ann.FontSize), 8, 36);
        var nearestFs = _fontSizeBox.Items.Cast<int>().OrderBy(v => Math.Abs(v - fs)).First();
        _fontSizeBox.SelectedItem = nearestFs;

        _opacitySlider.Value = Math.Clamp(ann.OpacityPercent, 0, 100);
        _opacityVal.Text = $"{(int)_opacitySlider.Value}%";
        _syncing = false;

        UpdateSwatchSelection();
        RefreshPreview();
    }

    private void ApplyEditorToSelected()
    {
        if (_syncing) return;
        var ann = CurrentAnnotation();
        if (ann is null) return;

        ann.Name = string.IsNullOrWhiteSpace(_nameBox.Text) ? "批注" : _nameBox.Text.Trim();
        ann.Kind = _kindBox.SelectedIndex == 1 ? "marker" : "note";
        ann.MarkerShape = _shapeBox.SelectedIndex switch
        {
            1 => "circle",
            2 => "rect",
            _ => "arrow"
        };
        _shapeBox.IsEnabled = ann.Kind == "marker";
        ann.Text = _textBox.Text ?? "";
        _charCountText.Text = $"{ann.Text.Length} / 400";

        if (TryParseNum(_xBox.Text, out var x)) ann.X = Math.Clamp(x, 0, _imageWidth);
        if (TryParseNum(_yBox.Text, out var y)) ann.Y = Math.Clamp(y, 0, _imageHeight);
        if (TryParseNum(_wBox.Text, out var w)) ann.Width = Math.Clamp(w, 16, _imageWidth);
        if (TryParseNum(_hBox.Text, out var h)) ann.Height = Math.Clamp(h, 16, _imageHeight);
        if (TryParseNum(_angleBox.Text, out var ang)) ann.AngleDegrees = Math.Clamp(ang, -360, 360);
        if (_fontSizeBox.SelectedItem is int fs) ann.FontSize = Math.Clamp(fs, 8, 36);

        ann.OpacityPercent = (int)Math.Clamp(Math.Round(_opacitySlider.Value), 0, 100);
        _opacityVal.Text = $"{ann.OpacityPercent}%";

        _listBox.Items.Refresh();
        UpdateStatus();
        RefreshPreview();
    }

    private void UpdateSwatchSelection()
    {
        var ann = CurrentAnnotation();
        if (ann is null) return;

        _textColorHexLabel.Text = ann.TextColorHex;
        _bgColorHexLabel.Text = ann.BackgroundColorHex;

        foreach (var (hex, sw) in _textSwatches)
        {
            var active = string.Equals(hex, ann.TextColorHex, StringComparison.OrdinalIgnoreCase);
            sw.BorderBrush = active ? Hex("#EA8322") : Hex("#94A3B8");
            sw.BorderThickness = active ? new Thickness(2.2) : new Thickness(1);
        }
        foreach (var (hex, sw) in _bgSwatches)
        {
            var active = string.Equals(hex, ann.BackgroundColorHex, StringComparison.OrdinalIgnoreCase);
            sw.BorderBrush = active ? Hex("#EA8322") : Hex("#94A3B8");
            sw.BorderThickness = active ? new Thickness(2.2) : new Thickness(1);
        }
    }

    private void RefreshPreview()
    {
        _previewStage.Children.Clear();
        var ann = CurrentAnnotation();
        if (ann is null) return;

        var fg = Hex(ann.TextColorHex);
        var bgRaw = TryParseColor(ann.BackgroundColorHex, Color.FromRgb(255, 245, 157));
        var alpha = (byte)Math.Clamp(Math.Round(ann.OpacityPercent * 2.55), 0, 255);
        var bgBrush = new SolidColorBrush(Color.FromArgb(alpha, bgRaw.R, bgRaw.G, bgRaw.B));
        bgBrush.Freeze();

        var rot = new RotateTransform(ann.AngleDegrees);
        var previewFont = Math.Clamp(ann.FontSize, 8, 22);

        if (ann.Kind == "marker")
        {
            var markerPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = rot
            };

            FrameworkElement shapeEl = ann.MarkerShape switch
            {
                "circle" => new Ellipse
                {
                    Width = 42,
                    Height = 42,
                    Stroke = fg,
                    StrokeThickness = 2.5,
                    Fill = bgBrush
                },
                "rect" => new Rectangle
                {
                    Width = 64,
                    Height = 36,
                    RadiusX = 2,
                    RadiusY = 2,
                    Stroke = fg,
                    StrokeThickness = 2.5,
                    Fill = bgBrush
                },
                _ => new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M 0,14 L 44,14 L 44,5 L 62,18 L 44,31 L 44,22 L 0,22 Z"),
                    Fill = bgBrush,
                    Stroke = fg,
                    StrokeThickness = 1.8,
                    Width = 64,
                    Height = 36,
                    Stretch = Stretch.Uniform
                }
            };
            markerPanel.Children.Add(shapeEl);

            if (!string.IsNullOrWhiteSpace(ann.Text))
            {
                markerPanel.Children.Add(new TextBlock
                {
                    Text = ann.Text.Trim(),
                    Foreground = fg,
                    FontSize = previewFont,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(8, 0, 0, 0),
                    MaxWidth = 240,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            _previewStage.Children.Add(markerPanel);
        }
        else
        {
            var badge = new Border
            {
                Background = bgBrush,
                BorderBrush = fg,
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(10, 6, 10, 6),
                MaxWidth = 340,
                MaxHeight = 84,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = rot,
                Child = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(ann.Text) ? ann.Name : ann.Text,
                    Foreground = fg,
                    FontSize = previewFont,
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            _previewStage.Children.Add(badge);
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        _program.Annotations = _items.Select(x => x.Model).ToList();
        DialogResult = true;
    }

#if INCLUDE_VERIFICATION
    internal int AddNoteAndMarkerForVerification(string noteText, string markerText)
    {
        AddNewAnnotation("note");
        _textBox.Text = noteText;
        AddNewAnnotation("marker");
        _textBox.Text = markerText;
        _program.Annotations = _items.Select(x => x.Model).ToList();
        return _program.Annotations.Count;
    }
#endif

    private void UpdateStatus()
    {
        var notes = _items.Count(i => i.Model.Kind != "marker");
        var markers = _items.Count(i => i.Model.Kind == "marker");
        _statusText.Text = $"共 {_items.Count} 项（文字批注 {notes} 项，图形标记 {markers} 项）";
    }

    private static StackPanel BuildSwatchRow(
        string label,
        string[] colors,
        List<(string Hex, Border Swatch)> bucket,
        TextBlock hexLabel,
        Action<string> onPick)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 4) };
        row.Children.Add(new TextBlock { Text = label, Width = 116, FontSize = 11.5, Foreground = Hex("#4B5563") });
        foreach (var hex in colors)
        {
            var sw = new Border
            {
                Width = 22,
                Height = 20,
                Background = Hex(hex),
                BorderBrush = Hex("#94A3B8"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(0, 0, 5, 0),
                Cursor = Cursors.Hand,
                ToolTip = hex
            };
            var captured = hex;
            sw.MouseLeftButtonUp += (_, _) => onPick(captured);
            bucket.Add((captured, sw));
            row.Children.Add(sw);
        }
        row.Children.Add(hexLabel);
        return row;
    }

    private static void AddColField(Grid grid, int col, string label, Control field, bool rightGap)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 0, rightGap ? 8 : 0, 4) };
        sp.Children.Add(new TextBlock { Text = label, FontSize = 10.5, Foreground = Hex("#4B5563") });
        field.Margin = new Thickness(0, 2, 0, 2);
        sp.Children.Add(field);
        Grid.SetColumn(sp, col);
        grid.Children.Add(sp);
    }

    private static DataTemplate CreateListTemplate()
    {
        var rootFactory = new FrameworkElementFactory(typeof(StackPanel));
        rootFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 3, 4, 3));

        var titleFactory = new FrameworkElementFactory(typeof(TextBlock));
        titleFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(AnnotationListItem.DisplayTitle)));
        titleFactory.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        titleFactory.SetValue(TextBlock.FontSizeProperty, 12.0);
        titleFactory.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);

        var subFactory = new FrameworkElementFactory(typeof(TextBlock));
        subFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(AnnotationListItem.DisplaySub)));
        subFactory.SetValue(TextBlock.FontSizeProperty, 10.5);
        subFactory.SetValue(TextBlock.ForegroundProperty, Hex("#64748B"));
        subFactory.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);

        rootFactory.AppendChild(titleFactory);
        rootFactory.AppendChild(subFactory);
        return new DataTemplate { VisualTree = rootFactory };
    }

    private static string ShapeLabel(string? shape) => shape switch
    {
        "circle" => "圆圈",
        "rect" => "矩形框",
        _ => "箭头"
    };

    private static bool TryParseNum(string? text, out double val) =>
        double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out val)
        && double.IsFinite(val);

    private static Color TryParseColor(string? hex, Color fallback)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(hex ?? "")!;
        }
        catch
        {
            return fallback;
        }
    }
}
