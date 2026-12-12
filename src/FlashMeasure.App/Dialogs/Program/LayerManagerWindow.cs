using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using FlashMeasure.Core;
using FlashMeasure.Core.Hardware;

namespace FlashMeasure.App;

/// <summary>Multi-layer grouping, canvas visibility toggles, and per-layer optical/stage capture conditions.</summary>
public sealed class LayerManagerWindow : Window
{
    private readonly MeasurementProgram _program;
    private readonly LayerCondition? _currentCaptureCondition;
    private readonly ObservableCollection<LayerRow> _layers = [];
    private readonly ObservableCollection<string> _layerNames = [];
    private readonly ObservableCollection<ItemAssignRow> _items = [];
    private readonly DataGrid _layerGrid = new() { AutoGenerateColumns = false, IsReadOnly = false, CanUserAddRows = false, CanUserDeleteRows = false, RowHeaderWidth = 0, RowHeight = 26, SelectionMode = DataGridSelectionMode.Single };
    private readonly DataGrid _itemGrid = new() { AutoGenerateColumns = false, IsReadOnly = false, CanUserAddRows = false, CanUserDeleteRows = false, RowHeaderWidth = 0, RowHeight = 26, SelectionMode = DataGridSelectionMode.Extended };
    private readonly TextBox _newLayerBox = new() { Height = 25, Width = 148 };
    private readonly ComboBox _assignLayerCombo = new() { Height = 25, Width = 140 };
    private readonly TextBlock _status = new() { FontSize = 11, Foreground = Hex("#4B5563"), VerticalAlignment = VerticalAlignment.Center };

    // Per-layer optical & stage capture condition controls
    private readonly Border _conditionCard;
    private readonly TextBlock _condLayerBadge = new() { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1D6830"), VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _transSlider = new() { Minimum = 0, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _transBox = new() { Width = 44, Height = 22, FontSize = 11, HorizontalContentAlignment = HorizontalAlignment.Right };
    private readonly Slider _coaxSlider = new() { Minimum = 0, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _coaxBox = new() { Width = 44, Height = 22, FontSize = 11, HorizontalContentAlignment = HorizontalAlignment.Right };
    private readonly Slider _ringSlider = new() { Minimum = 0, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _ringBox = new() { Width = 44, Height = 22, FontSize = 11, HorizontalContentAlignment = HorizontalAlignment.Right };
    private readonly TextBox _expMsBox = new() { Height = 24, FontSize = 11.5 };
    private readonly TextBox _zHeightBox = new() { Height = 24, FontSize = 11.5 };
    private readonly TextBox _thetaBox = new() { Height = 24, FontSize = 11.5 };
    private readonly CheckBox _autoFocusBox = new() { Content = "自动对焦 (AF)", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _captureCurrentBtn = new() { Content = "采集当前机台照明与焦高到此图层", Padding = new Thickness(9, 4, 9, 4), FontSize = 11 };
    private bool _syncingCondition;

    public sealed class LayerRow : INotifyPropertyChanged
    {
        private string _name = "";
        private bool _visible = true;
        private int _itemCount;

        public string Name
        {
            get => _name;
            set { if (!string.Equals(_name, value, StringComparison.Ordinal)) { _name = value; OnPropertyChanged(); } }
        }
        public bool Visible
        {
            get => _visible;
            set { if (_visible != value) { _visible = value; OnPropertyChanged(); } }
        }
        public int ItemCount
        {
            get => _itemCount;
            set { if (_itemCount != value) { _itemCount = value; OnPropertyChanged(); } }
        }
        public LayerCondition Condition { get; set; } = new();
        public string ConditionSummary => FormatConditionSummary(Condition);

        public event PropertyChangedEventHandler? PropertyChanged;

        public void NotifyConditionChanged()
        {
            Condition.LightingSummary = FormatConditionSummary(Condition);
            OnPropertyChanged(nameof(ConditionSummary));
        }

        private void OnPropertyChanged([CallerMemberName] string? prop = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }

    public sealed class ItemAssignRow : INotifyPropertyChanged
    {
        private string _layer = "默认图层";
        public MeasurementItem Source { get; init; } = null!;
        public string Name => Source.Name;
        public string KindText => MeasurementCatalog.KindLabel(Source.Kind).Split('·')[0].Trim();
        public string Layer
        {
            get => _layer;
            set
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                var next = value.Trim();
                if (!string.Equals(_layer, next, StringComparison.Ordinal))
                {
                    _layer = next;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Layer)));
                }
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private static SolidColorBrush Hex(string h) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }

    public LayerManagerWindow(MeasurementProgram program, LayerCondition? currentCaptureCondition = null)
    {
        _program = program;
        _currentCaptureCondition = currentCaptureCondition;
        Title = "图层管理（分组显隐控制）";
        Width = 840;
        Height = 520;
        MinWidth = 680;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var outer = new DockPanel { Background = Hex("#E3E6EA") };
        Content = outer;

        var topBar = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(46, 155, 75), Color.FromRgb(35, 128, 59), 90),
            BorderBrush = Hex("#1D6830"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8, 14, 8),
            Child = new TextBlock { Text = "多图层管理 — 分组显隐控制", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White }
        };
        DockPanel.SetDock(topBar, Dock.Top);
        outer.Children.Add(topBar);

        var footer = new Border { Background = Hex("#DCE0E6"), BorderBrush = Hex("#A7AFB9"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 7, 12, 7) };
        var fDock = new DockPanel();
        var btns = new StackPanel { Orientation = Orientation.Horizontal };
        var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0) };
        var ok = new Button { Content = "应用图层设置", IsDefault = true, Style = (Style)Application.Current.FindResource("PrimaryButton"), Padding = new Thickness(16, 5, 16, 5) };
        ok.Click += (_, _) =>
        {
            _layerGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            _layerGrid.CommitEdit(DataGridEditingUnit.Row, true);
            _itemGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            _itemGrid.CommitEdit(DataGridEditingUnit.Row, true);
            ApplyChanges();
            DialogResult = true;
        };
        btns.Children.Add(cancel);
        btns.Children.Add(ok);
        DockPanel.SetDock(btns, Dock.Right);
        fDock.Children.Add(btns);
        fDock.Children.Add(_status);
        footer.Child = fDock;
        DockPanel.SetDock(footer, Dock.Bottom);
        outer.Children.Add(footer);

        var body = new Grid { Margin = new Thickness(10, 8, 10, 8) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        outer.Children.Add(body);

        // Left: Layer toolbar (Add / Rename / Delete) + Layer list
        var left = new DockPanel();
        var addBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        _newLayerBox.Margin = new Thickness(0, 0, 4, 2);
        addBar.Children.Add(_newLayerBox);
        var addBtn = new Button { Content = "+ 新建", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 4, 2) };
        addBtn.Click += (_, _) => AddLayer(_newLayerBox.Text);
        var renameBtn = new Button { Content = "重命名", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 4, 2) };
        renameBtn.Click += (_, _) => RenameSelectedLayer();
        var delBtn = new Button { Content = "删除", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 0, 2) };
        delBtn.Click += (_, _) => DeleteSelectedLayer();
        addBar.Children.Add(addBtn);
        addBar.Children.Add(renameBtn);
        addBar.Children.Add(delBtn);
        DockPanel.SetDock(addBar, Dock.Top);
        left.Children.Add(addBar);

        // Unexecuted per-layer capture condition panel is hidden in Trial Edition (data model retained for Batch 3 multi-shot capture)
        _conditionCard = BuildConditionCard();
        _conditionCard.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_conditionCard, Dock.Bottom);
        left.Children.Add(_conditionCard);

        _layerGrid.Columns.Add(new DataGridCheckBoxColumn
        {
            Header = "显示",
            Binding = new Binding("Visible") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = 52
        });
        _layerGrid.Columns.Add(new DataGridTextColumn { Header = "图层名称", Binding = new Binding("Name"), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _layerGrid.Columns.Add(new DataGridTextColumn { Header = "项数", Binding = new Binding("ItemCount"), IsReadOnly = true, Width = 54 });
        _layerGrid.ItemsSource = _layers;
        _layerGrid.SelectionChanged += (_, _) => LoadSelectedLayerCondition();
        left.Children.Add(_layerGrid);
        body.Children.Add(left);

        // Right: Item layer assignment (supports multi-select + dropdown validation)
        var right = new DockPanel();
        Grid.SetColumn(right, 2);
        var assignBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        assignBar.Children.Add(new TextBlock { Text = "将选中要素（支持多选）分配到：", VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0) });
        assignBar.Children.Add(_assignLayerCombo);
        var assignBtn = new Button { Content = "批量分配", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0) };
        assignBtn.Click += (_, _) => AssignSelectedItem();
        assignBar.Children.Add(assignBtn);
        DockPanel.SetDock(assignBar, Dock.Top);
        right.Children.Add(assignBar);

        _itemGrid.Columns.Add(new DataGridTextColumn { Header = "要素名称", Binding = new Binding("Name"), IsReadOnly = true, Width = new DataGridLength(1.2, DataGridLengthUnitType.Star) });
        _itemGrid.Columns.Add(new DataGridTextColumn { Header = "类型", Binding = new Binding("KindText"), IsReadOnly = true, Width = 92 });
        _itemGrid.Columns.Add(new DataGridComboBoxColumn
        {
            Header = "所属图层",
            ItemsSource = _layerNames,
            SelectedItemBinding = new Binding("Layer") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = 128
        });
        _itemGrid.ItemsSource = _items;
        right.Children.Add(_itemGrid);
        body.Children.Add(right);

        WireConditionEvents();
        LoadFromProgram();
    }

    private Border BuildConditionCard()
    {
        var card = new Border
        {
            Background = Hex("#F5F7FA"),
            BorderBrush = Hex("#B6C2CF"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 8, 0, 0)
        };
        var stack = new StackPanel();

        var hdrDock = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
        DockPanel.SetDock(_condLayerBadge, Dock.Right);
        hdrDock.Children.Add(_condLayerBadge);
        var hdrLeft = new StackPanel { Orientation = Orientation.Horizontal };
        hdrLeft.Children.Add(new Border { Width = 3, Height = 14, Background = Hex("#2E9B4B"), CornerRadius = new CornerRadius(1), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        hdrLeft.Children.Add(new TextBlock { Text = "选中图层的拍摄条件（照明 · 曝光 · 焦高）", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1F2937"), VerticalAlignment = VerticalAlignment.Center });
        hdrDock.Children.Add(hdrLeft);
        stack.Children.Add(hdrDock);

        stack.Children.Add(BuildLightSliderRow("透过照明", _transSlider, _transBox));
        stack.Children.Add(BuildLightSliderRow("同轴照明", _coaxSlider, _coaxBox));
        stack.Children.Add(BuildLightSliderRow("环形照明", _ringSlider, _ringBox));

        var optGrid = new Grid { Margin = new Thickness(0, 5, 0, 7) };
        optGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        optGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        optGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AddConditionField(optGrid, 0, "曝光 (ms)", _expMsBox);
        AddConditionField(optGrid, 1, "Z 轴高度 (mm)", _zHeightBox);
        AddConditionField(optGrid, 2, "θ 角度 (°)", _thetaBox);
        stack.Children.Add(optGrid);

        var bottomRow = new DockPanel();
        DockPanel.SetDock(_captureCurrentBtn, Dock.Right);
        bottomRow.Children.Add(_captureCurrentBtn);
        bottomRow.Children.Add(_autoFocusBox);
        stack.Children.Add(bottomRow);

        card.Child = stack;
        return card;
    }

    private static Grid BuildLightSliderRow(string label, Slider slider, TextBox box)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });

        var lbl = new TextBlock { Text = label, FontSize = 11, Foreground = Hex("#3A4552"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(lbl, 0);
        row.Children.Add(lbl);

        slider.Margin = new Thickness(2, 0, 6, 0);
        Grid.SetColumn(slider, 1);
        row.Children.Add(slider);

        Grid.SetColumn(box, 2);
        row.Children.Add(box);

        var unit = new TextBlock { Text = "%", FontSize = 10.5, Foreground = Hex("#5A6674"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 0, 0) };
        Grid.SetColumn(unit, 3);
        row.Children.Add(unit);
        return row;
    }

    private static void AddConditionField(Grid g, int col, string label, TextBox box)
    {
        var p = new StackPanel { Margin = new Thickness(col == 0 ? 0 : 5, 0, col == 2 ? 0 : 5, 0) };
        p.Children.Add(new TextBlock { Text = label, FontSize = 10.5, Foreground = Hex("#3A4552"), Margin = new Thickness(0, 0, 0, 2) });
        p.Children.Add(box);
        Grid.SetColumn(p, col);
        g.Children.Add(p);
    }

    private void WireConditionEvents()
    {
        void HookLight(Slider slider, TextBox box, Action<LayerCondition, int> setter)
        {
            slider.ValueChanged += (_, _) =>
            {
                if (_syncingCondition || _layerGrid.SelectedItem is not LayerRow row) return;
                var val = Math.Clamp((int)Math.Round(slider.Value), 0, 100);
                _syncingCondition = true;
                box.Text = val.ToString(CultureInfo.InvariantCulture);
                _syncingCondition = false;
                setter(row.Condition, val);
                row.NotifyConditionChanged();
            };
            box.TextChanged += (_, _) =>
            {
                if (_syncingCondition || _layerGrid.SelectedItem is not LayerRow row) return;
                if (!int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)) return;
                var val = Math.Clamp(parsed, 0, 100);
                _syncingCondition = true;
                slider.Value = val;
                _syncingCondition = false;
                setter(row.Condition, val);
                row.NotifyConditionChanged();
            };
        }

        HookLight(_transSlider, _transBox, (c, v) => c.TransmittedLevel = v);
        HookLight(_coaxSlider, _coaxBox, (c, v) => c.CoaxialLevel = v);
        HookLight(_ringSlider, _ringBox, (c, v) => c.RingLevel = v);

        _expMsBox.TextChanged += (_, _) =>
        {
            if (_syncingCondition || _layerGrid.SelectedItem is not LayerRow row) return;
            if (!double.TryParse(_expMsBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) || !double.IsFinite(ms) || ms <= 0) return;
            row.Condition.ExposureUs = Math.Clamp(ms * 1000.0, 50.0, 500000.0);
            row.NotifyConditionChanged();
        };
        _zHeightBox.TextChanged += (_, _) =>
        {
            if (_syncingCondition || _layerGrid.SelectedItem is not LayerRow row) return;
            if (!double.TryParse(_zHeightBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var z) || !double.IsFinite(z)) return;
            row.Condition.ZHeightMm = Math.Clamp(z, -200.0, 500.0);
            row.NotifyConditionChanged();
        };
        _thetaBox.TextChanged += (_, _) =>
        {
            if (_syncingCondition || _layerGrid.SelectedItem is not LayerRow row) return;
            if (!double.TryParse(_thetaBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var th) || !double.IsFinite(th)) return;
            row.Condition.ThetaAngleDeg = Math.Clamp(th, -360.0, 360.0);
            row.NotifyConditionChanged();
        };
        void SyncAf()
        {
            if (_syncingCondition || _layerGrid.SelectedItem is not LayerRow row) return;
            row.Condition.AutoFocus = _autoFocusBox.IsChecked == true;
            row.NotifyConditionChanged();
        }
        _autoFocusBox.Checked += (_, _) => SyncAf();
        _autoFocusBox.Unchecked += (_, _) => SyncAf();
        _captureCurrentBtn.Click += (_, _) => CaptureCurrentConditionToSelectedLayer();
    }

    private void LoadSelectedLayerCondition()
    {
        if (_layerGrid.SelectedItem is not LayerRow row)
        {
            _conditionCard.IsEnabled = false;
            _condLayerBadge.Text = "未选择图层";
            return;
        }
        _conditionCard.IsEnabled = true;
        _condLayerBadge.Text = $"当前：{row.Name}";
        _syncingCondition = true;
        try
        {
            var c = row.Condition;
            _transSlider.Value = Math.Clamp(c.TransmittedLevel, 0, 100);
            _transBox.Text = Math.Clamp(c.TransmittedLevel, 0, 100).ToString(CultureInfo.InvariantCulture);
            _coaxSlider.Value = Math.Clamp(c.CoaxialLevel, 0, 100);
            _coaxBox.Text = Math.Clamp(c.CoaxialLevel, 0, 100).ToString(CultureInfo.InvariantCulture);
            _ringSlider.Value = Math.Clamp(c.RingLevel, 0, 100);
            _ringBox.Text = Math.Clamp(c.RingLevel, 0, 100).ToString(CultureInfo.InvariantCulture);
            _expMsBox.Text = (c.ExposureUs / 1000.0).ToString("0.##", CultureInfo.InvariantCulture);
            _zHeightBox.Text = c.ZHeightMm.ToString("0.##", CultureInfo.InvariantCulture);
            _thetaBox.Text = c.ThetaAngleDeg.ToString("0.##", CultureInfo.InvariantCulture);
            _autoFocusBox.IsChecked = c.AutoFocus;
        }
        finally
        {
            _syncingCondition = false;
        }
    }

    private void CaptureCurrentConditionToSelectedLayer()
    {
        if (_layerGrid.SelectedItem is not LayerRow row) return;
        row.Condition = _currentCaptureCondition is not null
            ? CloneCondition(_currentCaptureCondition, row.Name)
            : FromIllumination(_program.Illumination, row.Name);
        LoadSelectedLayerCondition();
        row.NotifyConditionChanged();
        _status.Text = _currentCaptureCondition is not null
            ? $"已从当前机台状态采集照明、曝光与焦高到图层「{row.Name}」。"
            : $"已从当前程序默认照明与焦高配方载入到图层「{row.Name}」。";
    }

    private static LayerCondition FromIllumination(IlluminationRecipe? recipe, string layerName)
    {
        if (recipe is null) return new LayerCondition { LayerName = layerName };
        var ringLevel = 0;
        if (recipe.RingEnabled)
        {
            var active = new List<int>(4);
            if (recipe.RingTopEnabled) active.Add(recipe.RingTop);
            if (recipe.RingBottomEnabled) active.Add(recipe.RingBottom);
            if (recipe.RingLeftEnabled) active.Add(recipe.RingLeft);
            if (recipe.RingRightEnabled) active.Add(recipe.RingRight);
            ringLevel = active.Count > 0
                ? (int)Math.Round(active.Average())
                : (int)Math.Round((recipe.RingTop + recipe.RingBottom + recipe.RingLeft + recipe.RingRight) / 4.0);
        }
        var c = new LayerCondition
        {
            LayerName = layerName,
            TransmittedLevel = recipe.TransmittedEnabled ? Math.Clamp(recipe.TransmittedBrightness, 0, 100) : 0,
            CoaxialLevel = recipe.CoaxialEnabled ? Math.Clamp(recipe.CoaxialBrightness, 0, 100) : 0,
            RingLevel = Math.Clamp(ringLevel, 0, 100),
            ExposureUs = Math.Clamp(recipe.ExposureMicroseconds, 50.0, 500000.0),
            ZHeightMm = recipe.FocusZMm,
            ThetaAngleDeg = 0,
            AutoFocus = false
        };
        c.LightingSummary = FormatConditionSummary(c);
        return c;
    }

    private static LayerCondition CloneCondition(LayerCondition src, string layerName)
    {
        var c = new LayerCondition
        {
            LayerName = layerName,
            TransmittedLevel = Math.Clamp(src.TransmittedLevel, 0, 100),
            CoaxialLevel = Math.Clamp(src.CoaxialLevel, 0, 100),
            RingLevel = Math.Clamp(src.RingLevel, 0, 100),
            ExposureUs = Math.Clamp(src.ExposureUs > 0 ? src.ExposureUs : 8000, 50.0, 500000.0),
            ZHeightMm = src.ZHeightMm,
            ThetaAngleDeg = src.ThetaAngleDeg,
            AutoFocus = src.AutoFocus
        };
        c.LightingSummary = FormatConditionSummary(c);
        return c;
    }

    private static string FormatConditionSummary(LayerCondition c)
    {
        var lights = new List<string>(3);
        if (c.TransmittedLevel > 0) lights.Add($"背光{c.TransmittedLevel}%");
        if (c.CoaxialLevel > 0) lights.Add($"同轴{c.CoaxialLevel}%");
        if (c.RingLevel > 0) lights.Add($"环光{c.RingLevel}%");
        var lightPart = lights.Count > 0 ? string.Join("/", lights) : "无照明";
        var expMs = c.ExposureUs / 1000.0;
        var thetaPart = Math.Abs(c.ThetaAngleDeg) >= 0.05 ? $" · θ{c.ThetaAngleDeg:0.#}°" : "";
        var afPart = c.AutoFocus ? " · AF" : "";
        return $"{lightPart} · {expMs:0.0}ms · Z{c.ZHeightMm:0.0}{thetaPart}{afPart}";
    }

    private void LoadFromProgram()
    {
        var names = new List<string> { "默认图层", "外形尺寸", "孔位尺寸", "几何公差" };
        foreach (var it in _program.Items)
        {
            var l = string.IsNullOrWhiteSpace(it.Layer) ? "默认图层" : it.Layer.Trim();
            if (!names.Contains(l, StringComparer.Ordinal)) names.Add(l);
            var itemRow = new ItemAssignRow { Source = it, Layer = l };
            itemRow.PropertyChanged += (_, _) => UpdateLayerCounts();
            _items.Add(itemRow);
        }
        foreach (var h in _program.HiddenLayers ?? [])
            if (!string.IsNullOrWhiteSpace(h) && !names.Contains(h, StringComparer.Ordinal)) names.Add(h);
        foreach (var lc in _program.LayerConditions ?? [])
            if (!string.IsNullOrWhiteSpace(lc.LayerName) && !names.Contains(lc.LayerName.Trim(), StringComparer.Ordinal))
                names.Add(lc.LayerName.Trim());

        var existingConditions = (_program.LayerConditions ?? [])
            .Where(c => !string.IsNullOrWhiteSpace(c.LayerName))
            .GroupBy(c => c.LayerName.Trim(), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);

        foreach (var name in names)
        {
            var cond = existingConditions.TryGetValue(name, out var saved)
                ? CloneCondition(saved, name)
                : FromIllumination(_program.Illumination, name);
            _layers.Add(new LayerRow
            {
                Name = name,
                Visible = !(_program.HiddenLayers ?? []).Contains(name, StringComparer.Ordinal),
                ItemCount = _items.Count(i => i.Layer == name),
                Condition = cond
            });
        }
        SyncCombos();
        if (_layers.Count > 0) _layerGrid.SelectedIndex = 0;
        else LoadSelectedLayerCondition();
        _status.Text = $"共 {_layers.Count} 个图层，{_items.Count} 个测量要素；勾选控制画布显隐，右侧支持多选批量分配。";
    }

    private void UpdateLayerCounts()
    {
        foreach (var l in _layers) l.ItemCount = _items.Count(i => string.Equals(i.Layer, l.Name, StringComparison.Ordinal));
    }

    private void SyncCombos()
    {
        var prevSelected = _assignLayerCombo.SelectedItem as string;
        var targetNames = _layers.Select(l => l.Name).ToList();
        var targetSet = new HashSet<string>(targetNames, StringComparer.Ordinal);
        // Add new names BEFORE removing obsolete ones so WPF DataGridComboBoxColumn never detaches active bindings
        foreach (var n in targetNames)
            if (!_layerNames.Contains(n)) _layerNames.Add(n);
        for (var idx = _layerNames.Count - 1; idx >= 0; idx--)
            if (!targetSet.Contains(_layerNames[idx])) _layerNames.RemoveAt(idx);
        UpdateLayerCounts();
        if (_assignLayerCombo.ItemsSource is null) _assignLayerCombo.ItemsSource = _layerNames;
        if (!string.IsNullOrEmpty(prevSelected) && _layerNames.Contains(prevSelected))
            _assignLayerCombo.SelectedItem = prevSelected;
        else if (_assignLayerCombo.SelectedIndex < 0 && _layerNames.Count > 0)
            _assignLayerCombo.SelectedIndex = 0;
    }

    public void AddLayer(string name)
    {
        name = (name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name)) return;
        if (_layers.Any(l => string.Equals(l.Name, name, StringComparison.Ordinal))) return;
        var cond = _currentCaptureCondition is not null
            ? CloneCondition(_currentCaptureCondition, name)
            : FromIllumination(_program.Illumination, name);
        var row = new LayerRow { Name = name, Visible = true, ItemCount = 0, Condition = cond };
        _layers.Add(row);
        _newLayerBox.Clear();
        SyncCombos();
        _assignLayerCombo.SelectedItem = name;
        _layerGrid.SelectedItem = row;
        _status.Text = $"已新建图层「{name}」。";
    }

    private void RenameSelectedLayer()
    {
        if (_layerGrid.SelectedItem is not LayerRow row)
        {
            _status.Text = "请先在左侧选中要重命名的图层。";
            return;
        }
        if (string.Equals(row.Name, "默认图层", StringComparison.Ordinal))
        {
            _status.Text = "「默认图层」为系统保留图层，不支持重命名。";
            return;
        }
        var newName = (_newLayerBox.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(newName))
        {
            _status.Text = "请先在左上角输入框填写新图层名称，再点击「重命名」。";
            _newLayerBox.Text = row.Name;
            _newLayerBox.SelectAll();
            _newLayerBox.Focus();
            return;
        }
        if (string.Equals(newName, row.Name, StringComparison.Ordinal)) return;
        if (_layers.Any(l => !ReferenceEquals(l, row) && string.Equals(l.Name, newName, StringComparison.Ordinal)))
        {
            _status.Text = $"图层名称「{newName}」已存在，请更换名称。";
            return;
        }
        var oldName = row.Name;
        if (!_layerNames.Contains(newName)) _layerNames.Add(newName);
        row.Name = newName;
        row.Condition.LayerName = newName;
        foreach (var it in _items.Where(i => string.Equals(i.Layer, oldName, StringComparison.Ordinal)))
            it.Layer = newName;
        _newLayerBox.Clear();
        SyncCombos();
        _assignLayerCombo.SelectedItem = newName;
        _status.Text = $"已将图层「{oldName}」重命名为「{newName}」。";
    }

    private void DeleteSelectedLayer()
    {
        if (_layerGrid.SelectedItem is not LayerRow row)
        {
            _status.Text = "请先在左侧选中要删除的图层。";
            return;
        }
        if (string.Equals(row.Name, "默认图层", StringComparison.Ordinal))
        {
            _status.Text = "「默认图层」为系统保留图层，不可删除。";
            return;
        }
        var oldName = row.Name;
        var moved = 0;
        foreach (var it in _items.Where(i => string.Equals(i.Layer, oldName, StringComparison.Ordinal)))
        {
            it.Layer = "默认图层";
            moved++;
        }
        _layers.Remove(row);
        SyncCombos();
        if (_layers.Count > 0) _layerGrid.SelectedIndex = 0;
        _status.Text = moved > 0
            ? $"已删除图层「{oldName}」，原属该图层的 {moved} 个要素已自动归入「默认图层」。"
            : $"已删除空图层「{oldName}」。";
    }

    private void AssignSelectedItem()
    {
        if (_assignLayerCombo.SelectedItem is not string target) return;
        var selectedRows = _itemGrid.SelectedItems.OfType<ItemAssignRow>().ToList();
        if (selectedRows.Count == 0 && _itemGrid.SelectedItem is ItemAssignRow single)
            selectedRows.Add(single);
        if (selectedRows.Count == 0)
        {
            _status.Text = "请先在右侧表格中选中至少一个要素（支持 Ctrl/Shift 多选）。";
            return;
        }
        foreach (var row in selectedRows) row.Layer = target;
        SyncCombos();
        _status.Text = $"已将 {selectedRows.Count} 个要素分配至图层「{target}」。";
    }

    internal void SetItemLayerForVerification(string itemId, string layerName)
    {
        AddLayer(layerName);
        var row = _items.First(i => i.Source.Id == itemId);
        row.Layer = layerName;
        SyncCombos();
    }

    internal void SetLayerVisibleForVerification(string layerName, bool visible)
    {
        AddLayer(layerName);
        _layers.First(l => l.Name == layerName).Visible = visible;
    }

    public void ApplyChanges()
    {
        _layerGrid.CommitEdit(DataGridEditingUnit.Row, true);
        _itemGrid.CommitEdit(DataGridEditingUnit.Row, true);
        foreach (var row in _items)
            row.Source.Layer = string.IsNullOrWhiteSpace(row.Layer) ? "默认图层" : row.Layer.Trim();
        _program.HiddenLayers = _layers.Where(l => !l.Visible).Select(l => l.Name).Distinct(StringComparer.Ordinal).ToList();
        _program.LayerConditions = _layers.Select(l => CloneCondition(l.Condition, l.Name)).ToList();
    }
}
