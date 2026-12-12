using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using FlashMeasure.Core.Hardware;

namespace FlashMeasure.App.Controls;

// =========================================================================
// 1. instrument layout spec: Z 控件 (Left-Docked Slim Vertical Panel + 0..75mm Focus Plot)
// =========================================================================
public sealed class StageZControlPanel : Border
{
    private const double MaxZMm = 75.0;
    private readonly TextBox _zLcdBox;
    private readonly Canvas _focusChart;
    private readonly List<FocusSample> _samples = [];
    private double _currentZ = 25.0;
    private double? _bestZ;
    private bool _moveInFlight;

    public event Action? CloseRequested;
    public event Func<double, Task>? MoveAbsoluteZRequested;
    public event Func<double, Task>? JogRelativeZRequested;
    public event Func<Task<AutoFocusResult>>? AutoFocusRequested;
    public event Func<Task>? EmergencyStopRequested;
    public Func<OpticalLensMode>? GetLensMode { get; set; }

    private async Task GuardMoveAsync(Func<Task> op)
    {
        if (_moveInFlight) return;
        _moveInFlight = true;
        try { await op(); }
        catch { }
        finally { _moveInFlight = false; }
    }

    public StageZControlPanel()
    {
        Width = 166;
        Background = Freeze("#ECEFF3");
        BorderBrush = Freeze("#8B95A3");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(2);
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.35 };

        var root = new DockPanel();

        // Title bar (instrument gray chrome + close X)
        var hdr = new DockPanel { Background = Freeze("#DCE1E8"), Height = 22, LastChildFill = false };
        hdr.Children.Add(new TextBlock { Text = "Z控件", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Freeze("#26303D"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
        var closeBtn = MakeTinyBtn("×", 20, 18, "#D63636", Brushes.White);
        closeBtn.Margin = new Thickness(0, 2, 2, 2);
        closeBtn.Click += (_, _) => CloseRequested?.Invoke();
        DockPanel.SetDock(closeBtn, Dock.Right);
        hdr.Children.Add(closeBtn);
        DockPanel.SetDock(hdr, Dock.Top);
        root.Children.Add(hdr);

        // Bottom row: [移到焦点位置] + [C] + [急停]
        var botStack = new StackPanel { Margin = new Thickness(4, 3, 4, 4) };
        var bot = new Grid();
        bot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        bot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        var peakBtn = new Button { Content = "移到焦点位置", Height = 24, FontSize = 10.5, Padding = new Thickness(2, 0, 2, 0) };
        peakBtn.Click += async (_, _) => await GuardMoveAsync(async () => { if (_bestZ is double bz && MoveAbsoluteZRequested is not null) await MoveAbsoluteZRequested(bz); });
        var clearBtn = new Button { Content = "C", Height = 24, FontSize = 11, FontWeight = FontWeights.Bold, Padding = new Thickness(0), ToolTip = "清除对焦图" };
        clearBtn.Click += (_, _) => { _samples.Clear(); _bestZ = null; RedrawFocusChart(); };
        Grid.SetColumn(peakBtn, 0); Grid.SetColumn(clearBtn, 2);
        bot.Children.Add(peakBtn); bot.Children.Add(clearBtn);
        var zStopBtn = new Button
        {
            Content = "急停 STOP", Height = 23, Margin = new Thickness(0, 3, 0, 0), Padding = new Thickness(0),
            FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
            Background = Freeze("#C62828"), BorderBrush = Freeze("#8E1B1B"),
            ToolTip = "立即停止电动载物台所有轴运动"
        };
        zStopBtn.Click += async (_, _) => { try { if (EmergencyStopRequested is not null) await EmergencyStopRequested(); } catch { } };
        botStack.Children.Add(bot);
        botStack.Children.Add(zStopBtn);
        DockPanel.SetDock(botStack, Dock.Bottom);
        root.Children.Add(botStack);

        // Top numeric LCD + focus-zone badge (instrument layout spec items (1) and (2))
        var topRow = new Grid { Margin = new Thickness(4, 4, 4, 3) };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        _zLcdBox = new TextBox
        {
            Text = "25.000",
            Height = 25,
            Background = Freeze("#0D1014"),
            Foreground = Freeze("#00E65B"),
            BorderBrush = Freeze("#3A4452"),
            BorderThickness = new Thickness(1),
            FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Right,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(3, 0, 5, 0),
            ToolTip = "当前 Z 平台高度 (mm)，输入数值按 Enter 直达"
        };
        _zLcdBox.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            try
            {
                if (double.TryParse(_zLcdBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var target) && double.IsFinite(target) && MoveAbsoluteZRequested is not null)
                    await MoveAbsoluteZRequested(Math.Clamp(target, 0, MaxZMm));
            }
            catch { }
            Keyboard.ClearFocus();
        };
        var zoneIcon = new Border
        {
            Height = 25, Background = Brushes.White, BorderBrush = Freeze("#A7B2C0"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2),
            ToolTip = "自动对焦区域：以当前视野中心为对焦评价区",
            Child = MakeRedDashedTargetIcon()
        };
        Grid.SetColumn(_zLcdBox, 0); Grid.SetColumn(zoneIcon, 2);
        topRow.Children.Add(_zLcdBox); topRow.Children.Add(zoneIcon);
        DockPanel.SetDock(topRow, Dock.Top);
        root.Children.Add(topRow);

        // Center body: Left 0..75mm focus chart (3) | Right AF + double-up/up/down/double-down/0 buttons (4)
        var mid = new Grid { Margin = new Thickness(4, 0, 4, 2) };
        mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });

        var chartBorder = new Border
        {
            Height = 204,
            Background = Freeze("#F4FBFE"),
            BorderBrush = Freeze("#7D9BB8"),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Cursor = Cursors.Cross,
            ToolTip = "0～75 mm 实时对焦清晰度波形图（单击任意高度直接移动 Z 轴）"
        };
        _focusChart = new Canvas { Background = Brushes.Transparent };
        _focusChart.SizeChanged += (_, _) => RedrawFocusChart();
        _focusChart.MouseLeftButtonDown += async (_, e) =>
        {
            try
            {
                var pt = e.GetPosition(_focusChart);
                var h = Math.Max(1, _focusChart.ActualHeight);
                var z = Math.Clamp((1.0 - (pt.Y - 18.0) / Math.Max(1, h - 26.0)) * MaxZMm, 0, MaxZMm);
                if (MoveAbsoluteZRequested is not null) await MoveAbsoluteZRequested(Math.Round(z, 2));
            }
            catch { }
        };
        chartBorder.Child = _focusChart;
        Grid.SetColumn(chartBorder, 0);
        mid.Children.Add(chartBorder);

        var btnCol = new StackPanel { VerticalAlignment = VerticalAlignment.Stretch };
        var afBtn = new Button
        {
            Content = "AF",
            Height = 31,
            Margin = new Thickness(0, 0, 0, 3),
            Padding = new Thickness(0),
            FontWeight = FontWeights.ExtraBold,
            FontSize = 12.5,
            Foreground = Freeze("#C21882"),
            Background = Brushes.White,
            BorderBrush = Freeze("#B7C1CD"),
            ToolTip = "执行 Z 轴自动对焦并绘制对焦波形图"
        };
        afBtn.Click += async (_, _) =>
        {
            if (AutoFocusRequested is null) return;
            try
            {
                var res = await AutoFocusRequested();
                if (res.SweepCurve.Count > 0) SetFocusCurve(res.SweepCurve, res.BestZMm);
            }
            catch { }
        };
        btnCol.Children.Add(afBtn);

        double CoarseStep() => (GetLensMode?.Invoke() ?? OpticalLensMode.WideField) == OpticalLensMode.HighPrecision ? 0.5 : 2.0;
        double FineStep() => (GetLensMode?.Invoke() ?? OpticalLensMode.WideField) == OpticalLensMode.HighPrecision ? 0.1 : 0.5;

        btnCol.Children.Add(MakeStepIconBtn(MakeTriangleStack(up: true, dbl: true), "向上粗调（广视野 2mm / 高精度 0.5mm）", () => GuardMoveAsync(async () => { if (JogRelativeZRequested is not null) await JogRelativeZRequested(CoarseStep()); })));
        btnCol.Children.Add(MakeStepIconBtn(MakeTriangleStack(up: true, dbl: false), "向上微调（广视野 0.5mm / 高精度 0.1mm）", () => GuardMoveAsync(async () => { if (JogRelativeZRequested is not null) await JogRelativeZRequested(FineStep()); })));
        btnCol.Children.Add(MakeStepIconBtn(MakeTriangleStack(up: false, dbl: false), "向下微调（广视野 0.5mm / 高精度 0.1mm）", () => GuardMoveAsync(async () => { if (JogRelativeZRequested is not null) await JogRelativeZRequested(-FineStep()); })));
        btnCol.Children.Add(MakeStepIconBtn(MakeTriangleStack(up: false, dbl: true), "向下粗调（广视野 2mm / 高精度 0.5mm）", () => GuardMoveAsync(async () => { if (JogRelativeZRequested is not null) await JogRelativeZRequested(-CoarseStep()); })));
        btnCol.Children.Add(MakeStepBtn("0", "回 Z 轴 0 mm 位置", () => GuardMoveAsync(async () => { if (MoveAbsoluteZRequested is not null) await MoveAbsoluteZRequested(0); }), bold: true));

        Grid.SetColumn(btnCol, 2);
        mid.Children.Add(btnCol);
        root.Children.Add(mid);

        Child = root;
    }

    public void UpdateState(double zMm, double? sharpness = null)
    {
        _currentZ = Math.Clamp(zMm, 0, MaxZMm);
        if (!_zLcdBox.IsKeyboardFocusWithin)
            _zLcdBox.Text = _currentZ.ToString("0.000", CultureInfo.InvariantCulture);
        if (sharpness is double sc && sc > 0)
        {
            _samples.RemoveAll(s => Math.Abs(s.ZMm - _currentZ) < 0.25);
            _samples.Add(new FocusSample(_currentZ, sc));
            var peak = _samples.MaxBy(s => s.Sharpness);
            if (peak is not null) _bestZ = peak.ZMm;
        }
        RedrawFocusChart();
    }

    public void SetFocusCurve(IEnumerable<FocusSample> curve, double bestZ)
    {
        _samples.Clear();
        _samples.AddRange(curve.OrderBy(s => s.ZMm));
        _bestZ = bestZ;
        RedrawFocusChart();
    }

    private void RedrawFocusChart()
    {
        _focusChart.Children.Clear();
        var w = _focusChart.ActualWidth > 10 ? _focusChart.ActualWidth : 114;
        var h = _focusChart.ActualHeight > 10 ? _focusChart.ActualHeight : 200;
        const double topPad = 19, botPad = 8;
        var plotH = Math.Max(20, h - topPad - botPad);
        double YOf(double z) => topPad + (1.0 - Math.Clamp(z / MaxZMm, 0, 1)) * plotH;

        // "mm" unit label top-right clearly above 75 tick
        var unit = new TextBlock { Text = "mm", FontSize = 8.5, Foreground = Freeze("#54708C") };
        Canvas.SetRight(unit, 3); Canvas.SetTop(unit, 1);
        _focusChart.Children.Add(unit);

        // Scale ticks: 75, 60, 45, 30, 15, 0 (exact instrument layout spec!)
        foreach (var tick in new[] { 75, 60, 45, 30, 15, 0 })
        {
            var y = YOf(tick);
            _focusChart.Children.Add(new Line { X1 = w - 24, Y1 = y, X2 = w - 20, Y2 = y, Stroke = Freeze("#93ACC4"), StrokeThickness = 1 });
            var lbl = new TextBlock { Text = tick.ToString(CultureInfo.InvariantCulture), FontSize = 9, Foreground = Freeze("#4E6982") };
            Canvas.SetRight(lbl, 3); Canvas.SetTop(lbl, y - 6);
            _focusChart.Children.Add(lbl);
        }

        // Recorded sharpness waveform (horizontal amplitude from left edge)
        if (_samples.Count > 0)
        {
            var ordered = _samples.OrderBy(s => s.ZMm).ToList();
            var maxSharp = Math.Max(1.0, ordered.Max(s => s.Sharpness));
            var maxBarW = Math.Max(24, w - 30);
            var poly = new Polyline { Stroke = Freeze("#1E88E5"), StrokeThickness = 1.6 };
            foreach (var s in ordered)
            {
                var px = 3 + (s.Sharpness / maxSharp) * maxBarW;
                var py = YOf(s.ZMm);
                poly.Points.Add(new Point(px, py));
                _focusChart.Children.Add(new Line { X1 = 2, Y1 = py, X2 = px, Y2 = py, Stroke = Freeze("#551E88E5"), StrokeThickness = 2 });
            }
            if (ordered.Count >= 2) _focusChart.Children.Add(poly);

            if (_bestZ is double bz)
            {
                var pyBest = YOf(bz);
                _focusChart.Children.Add(new Line { X1 = 0, Y1 = pyBest, X2 = w - 24, Y2 = pyBest, Stroke = Freeze("#16A34A"), StrokeThickness = 1.2, StrokeDashArray = new DoubleCollection { 3, 2 } });
            }
        }

        // Current Z bright blue/red indicator line
        var curY = YOf(_currentZ);
        _focusChart.Children.Add(new Line { X1 = 0, Y1 = curY, X2 = w - 22, Y2 = curY, Stroke = Freeze("#2563EB"), StrokeThickness = 2 });
        _focusChart.Children.Add(new Polygon
        {
            Points = [new(0, curY - 4), new(6, curY), new(0, curY + 4)],
            Fill = Freeze("#2563EB")
        });
    }

    private static Button MakeStepIconBtn(UIElement icon, string tip, Func<Task> onClick)
    {
        var b = new Button { Content = icon, Height = 31, Margin = new Thickness(0, 0, 0, 3), Padding = new Thickness(0), ToolTip = tip };
        b.Click += async (_, _) => { try { await onClick(); } catch { } };
        return b;
    }

    private static Viewbox MakeTriangleStack(bool up, bool dbl)
    {
        var c = new Canvas { Width = 18, Height = 18 };
        var fill = Freeze("#3A424D");
        Polygon Tri(double cy) => new()
        {
            Fill = fill,
            Points = up ? [new(9, cy - 3.2), new(14, cy + 2.6), new(4, cy + 2.6)] : [new(4, cy - 2.6), new(14, cy - 2.6), new(9, cy + 3.2)]
        };
        if (dbl) { c.Children.Add(Tri(5.5)); c.Children.Add(Tri(12.5)); }
        else c.Children.Add(Tri(9));
        return new Viewbox { Child = c, Width = 14, Height = 14 };
    }

    private static Button MakeStepBtn(string text, string tip, Func<Task> onClick, bool bold = false)
    {
        var b = new Button
        {
            Content = text,
            Height = 31,
            Margin = new Thickness(0, 0, 0, 3),
            FontSize = bold ? 12 : 11,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            Padding = new Thickness(0),
            ToolTip = tip
        };
        b.Click += async (_, _) => { try { await onClick(); } catch { } };
        return b;
    }

    private static Viewbox MakeRedDashedTargetIcon()
    {
        var c = new Canvas { Width = 20, Height = 20 };
        var r = new Rectangle { Width = 14, Height = 14, Stroke = Freeze("#D63636"), StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 2, 1.5 } };
        Canvas.SetLeft(r, 3); Canvas.SetTop(r, 3);
        c.Children.Add(r);
        c.Children.Add(new Line { X1 = 10, Y1 = 6, X2 = 10, Y2 = 14, Stroke = Freeze("#D63636"), StrokeThickness = 1.2 });
        c.Children.Add(new Line { X1 = 6, Y1 = 10, X2 = 14, Y2 = 10, Stroke = Freeze("#D63636"), StrokeThickness = 1.2 });
        return new Viewbox { Child = c, Width = 18, Height = 18 };
    }

    private static Button MakeTinyBtn(string text, double w, double h, string bg, Brush fg) => new()
    {
        Content = text, Width = w, Height = h, Padding = new Thickness(0), FontSize = 11, FontWeight = FontWeights.Bold,
        Style = (Style)Application.Current.FindResource("DangerTinyButton"),
        Background = Freeze(bg), Foreground = fg, BorderThickness = new Thickness(0), Cursor = Cursors.Hand
    };

    private static SolidColorBrush Freeze(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; b.Freeze(); return b; }
}

// =========================================================================
// 2. instrument layout spec Left: XY 控件 (Full-FOV Thumbnail + Current FOV Box + ◀▲▼▶)
// =========================================================================
public sealed class StageXyControlPanel : Border
{
    private readonly Image _thumbImg;
    private readonly Canvas _fovOverlay;
    private readonly TextBlock _coordLabel;
    private double _curX, _curY;
    private OpticalLensMode _lens = OpticalLensMode.WideField;
    private bool _dragging;

    public event Action? CloseRequested;
    public event Func<double, double, Task>? MoveAbsoluteXyRequested;
    public event Func<double, double, Task>? JogRelativeXyRequested;
    public event Func<Task>? EmergencyStopRequested;

    public StageXyControlPanel()
    {
        Width = 216;
        Background = Freeze("#ECEFF3");
        BorderBrush = Freeze("#8B95A3");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(2);
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.35 };

        var root = new DockPanel();

        // Title bar
        var hdr = new DockPanel { Background = Freeze("#DCE1E8"), Height = 22, LastChildFill = false };
        hdr.Children.Add(new TextBlock { Text = "XY控件", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Freeze("#26303D"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
        _coordLabel = new TextBlock { Text = "0.0, 0.0 mm", FontSize = 9.5, Foreground = Freeze("#4E5B6B"), FontFamily = new FontFamily("Consolas"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        hdr.Children.Add(_coordLabel);
        var closeBtn = new Button { Content = "×", Width = 20, Height = 18, Margin = new Thickness(0, 2, 2, 2), FontSize = 11, Style = (Style)Application.Current.FindResource("DangerTinyButton") };
        closeBtn.Click += (_, _) => CloseRequested?.Invoke();
        DockPanel.SetDock(closeBtn, Dock.Right);
        hdr.Children.Add(closeBtn);
        DockPanel.SetDock(hdr, Dock.Top);
        root.Children.Add(hdr);

        // Bottom 5-button strip: ◀ ▲ ▼ ▶ + STOP
        var navGrid = new Grid { Margin = new Thickness(4, 3, 4, 4) };
        for (var i = 0; i < 4; i++) navGrid.ColumnDefinitions.Add(new ColumnDefinition());
        navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        AddNavBtn(navGrid, 0, "◀", "向左视野移动", 3.0, 0);
        AddNavBtn(navGrid, 1, "▲", "向上视野移动", 0, -3.0);
        AddNavBtn(navGrid, 2, "▼", "向下视野移动", 0, 3.0);
        AddNavBtn(navGrid, 3, "▶", "向右视野移动", -3.0, 0);
        var xyStopBtn = new Button
        {
            Content = "急停", Height = 24, Margin = new Thickness(2, 0, 0, 0), Padding = new Thickness(0),
            FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
            Background = Freeze("#C62828"), BorderBrush = Freeze("#8E1B1B"), ToolTip = "立即停止载物台运动"
        };
        xyStopBtn.Click += async (_, _) => { try { if (EmergencyStopRequested is not null) await EmergencyStopRequested(); } catch { } };
        Grid.SetColumn(xyStopBtn, 4);
        navGrid.Children.Add(xyStopBtn);
        DockPanel.SetDock(navGrid, Dock.Bottom);
        root.Children.Add(navGrid);

        // Full-FOV thumbnail preview with clickable/draggable blue FOV frame (instrument layout spec (1) & (2)!)
        var mapBorder = new Border
        {
            Height = 136,
            Margin = new Thickness(4, 4, 4, 2),
            Background = Freeze("#0D1014"),
            BorderBrush = Freeze("#556270"),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Cursor = Cursors.Hand,
            ToolTip = "广视野总览图：单击或拖动任意位置直接移动电动 XY 平台"
        };
        var mapGrid = new Grid();
        _thumbImg = new Image { Stretch = Stretch.Uniform, Opacity = 0.82 };
        _fovOverlay = new Canvas { Background = Brushes.Transparent };
        _fovOverlay.SizeChanged += (_, _) => RedrawFovBox();
        _fovOverlay.MouseLeftButtonDown += async (_, e) =>
        {
            _dragging = true;
            _fovOverlay.CaptureMouse();
            try { await NavigateAtAsync(e.GetPosition(_fovOverlay)); }
            catch
            {
                _dragging = false;
                if (_fovOverlay.IsMouseCaptured) _fovOverlay.ReleaseMouseCapture();
            }
        };
        _fovOverlay.MouseMove += async (_, e) =>
        {
            if (!_dragging || e.LeftButton != MouseButtonState.Pressed) return;
            var now = Environment.TickCount64;
            if (_xyNavigating || now - _lastXyNavTick < 45) return;
            try { await NavigateAtAsync(e.GetPosition(_fovOverlay)); }
            catch
            {
                _dragging = false;
                if (_fovOverlay.IsMouseCaptured) _fovOverlay.ReleaseMouseCapture();
            }
        };
        _fovOverlay.MouseLeftButtonUp += (_, _) => { _dragging = false; if (_fovOverlay.IsMouseCaptured) _fovOverlay.ReleaseMouseCapture(); };
        _fovOverlay.LostMouseCapture += (_, _) => { _dragging = false; };
        mapGrid.Children.Add(_thumbImg);
        mapGrid.Children.Add(_fovOverlay);
        mapBorder.Child = mapGrid;
        root.Children.Add(mapBorder);

        Child = root;
    }

    public void UpdateThumbnail(ImageSource? source) => _thumbImg.Source = source;

    public void UpdateState(double xMm, double yMm, OpticalLensMode lens)
    {
        _curX = xMm; _curY = yMm; _lens = lens;
        _coordLabel.Text = $"{xMm:0.0}, {yMm:0.0} mm";
        RedrawFovBox();
    }

    private bool _xyNavigating;
    private long _lastXyNavTick;

    private async Task NavigateAtAsync(Point pt)
    {
        var w = Math.Max(1, _fovOverlay.ActualWidth);
        var h = Math.Max(1, _fovOverlay.ActualHeight);
        // Map FOV click [0..w, 0..h] to stage range [-25..+25 mm] (moving FOV +right/+up moves physical stage -X/-Y)
        var targetX = Math.Round(Math.Clamp((0.5 - (pt.X / w)) * 50.0, -45, 45), 2);
        var targetY = Math.Round(Math.Clamp(((pt.Y / h) - 0.5) * 50.0, -45, 45), 2);
        if (MoveAbsoluteXyRequested is null) return;
        _xyNavigating = true;
        _lastXyNavTick = Environment.TickCount64;
        try { await MoveAbsoluteXyRequested(targetX, targetY); }
        finally { _xyNavigating = false; }
    }

    private void RedrawFovBox()
    {
        _fovOverlay.Children.Clear();
        var w = _fovOverlay.ActualWidth > 10 ? _fovOverlay.ActualWidth : 204;
        var h = _fovOverlay.ActualHeight > 10 ? _fovOverlay.ActualHeight : 132;
        var boxW = _lens == OpticalLensMode.HighPrecision ? w * 0.42 : w * 0.72;
        var boxH = _lens == OpticalLensMode.HighPrecision ? h * 0.42 : h * 0.72;
        var cx = w * 0.5 - (_curX / 50.0) * w;
        var cy = h * 0.5 + (_curY / 50.0) * h;
        var left = Math.Clamp(cx - boxW * 0.5, 2, w - boxW - 2);
        var top = Math.Clamp(cy - boxH * 0.5, 2, h - boxH - 2);

        var rect = new Rectangle
        {
            Width = boxW,
            Height = boxH,
            Stroke = Freeze("#38BDF8"),
            StrokeThickness = 2,
            Fill = Freeze("#2238BDF8")
        };
        Canvas.SetLeft(rect, left); Canvas.SetTop(rect, top);
        _fovOverlay.Children.Add(rect);

        // Center crosshair inside FOV box
        var midX = left + boxW * 0.5;
        var midY = top + boxH * 0.5;
        _fovOverlay.Children.Add(new Line { X1 = midX - 6, Y1 = midY, X2 = midX + 6, Y2 = midY, Stroke = Freeze("#FACC15"), StrokeThickness = 1.2 });
        _fovOverlay.Children.Add(new Line { X1 = midX, Y1 = midY - 6, X2 = midX, Y2 = midY + 6, Stroke = Freeze("#FACC15"), StrokeThickness = 1.2 });
    }

    private void AddNavBtn(Grid g, int col, string label, string tip, double dx, double dy)
    {
        var b = new Button { Content = label, Height = 24, Margin = new Thickness(1.5, 0, 1.5, 0), Padding = new Thickness(0), FontSize = 11, ToolTip = tip };
        b.Click += async (_, _) =>
        {
            if (_xyNavigating) return;
            _xyNavigating = true;
            try { if (JogRelativeXyRequested is not null) await JogRelativeXyRequested(dx, dy); }
            catch { }
            finally { _xyNavigating = false; }
        };
        Grid.SetColumn(b, col);
        g.Children.Add(b);
    }

    private static SolidColorBrush Freeze(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; b.Freeze(); return b; }
}

// =========================================================================
// 3. instrument layout spec Right: θ 控件 (Slim Left-Edge Rotary Scale Bar)
// =========================================================================
public sealed class StageThetaControlPanel : Border
{
    private readonly Button _btnM;
    private readonly Button _btnT;
    private readonly TextBox _angleLcd;
    private readonly Canvas _rulerCanvas;
    private double _angleDeg;
    private double _refOffsetDeg;
    private bool _useRelativeT;

    public event Action? CloseRequested;
    public event Func<double, Task>? MoveAbsoluteThetaRequested;
    public event Func<double, Task>? JogRelativeThetaRequested;
    public event Func<Task>? EmergencyStopRequested;

    public StageThetaControlPanel()
    {
        Width = 76;
        Background = Freeze("#ECEFF3");
        BorderBrush = Freeze("#8B95A3");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(2);
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.35 };

        var root = new DockPanel();

        // Top close strip
        var topClose = new DockPanel { Background = Freeze("#DCE1E8"), Height = 18, LastChildFill = false };
        topClose.Children.Add(new TextBlock { Text = "θ控件", FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = Freeze("#26303D"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) });
        var closeBtn = new Button { Content = "×", Width = 16, Height = 15, Margin = new Thickness(0, 1, 2, 1), FontSize = 10, Style = (Style)Application.Current.FindResource("DangerTinyButton") };
        closeBtn.Click += (_, _) => CloseRequested?.Invoke();
        DockPanel.SetDock(closeBtn, Dock.Right);
        topClose.Children.Add(closeBtn);
        DockPanel.SetDock(topClose, Dock.Top);
        root.Children.Add(topClose);

        // Controls stack (Items 1..8 on Manual Page 3-6!)
        var ctrl = new StackPanel { Margin = new Thickness(3, 3, 3, 3) };

        // (1) M | (2) T
        var mtGrid = new Grid { Margin = new Thickness(0, 0, 0, 2) };
        mtGrid.ColumnDefinitions.Add(new ColumnDefinition());
        mtGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2) });
        mtGrid.ColumnDefinitions.Add(new ColumnDefinition());
        _btnM = new Button { Content = "M", Height = 20, FontSize = 10.5, FontWeight = FontWeights.Bold, Padding = new Thickness(0), ToolTip = "按机械基准显示角度" };
        _btnT = new Button { Content = "T", Height = 20, FontSize = 10.5, FontWeight = FontWeights.Bold, Padding = new Thickness(0), ToolTip = "按当前角度基准显示相对角度" };
        _btnM.Click += (_, _) => { _useRelativeT = false; RefreshUi(); };
        _btnT.Click += (_, _) => { _useRelativeT = true; RefreshUi(); };
        Grid.SetColumn(_btnM, 0); Grid.SetColumn(_btnT, 2);
        mtGrid.Children.Add(_btnM); mtGrid.Children.Add(_btnT);
        ctrl.Children.Add(mtGrid);

        // (3) Green digital angle LCD
        _angleLcd = new TextBox
        {
            Text = "0.00",
            Height = 23,
            Background = Freeze("#0D1014"),
            Foreground = Freeze("#00E65B"),
            BorderBrush = Freeze("#3A4452"),
            FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
            FontSize = 12.5,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Right,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(2, 0, 4, 0),
            Margin = new Thickness(0, 0, 0, 3),
            ToolTip = "当前 θ 角度 (°)，输入目标角度按 Enter 旋转"
        };
        _angleLcd.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            try
            {
                if (double.TryParse(_angleLcd.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) && double.IsFinite(val) && MoveAbsoluteThetaRequested is not null)
                    await MoveAbsoluteThetaRequested(_useRelativeT ? val + _refOffsetDeg : val);
            }
            catch { }
            Keyboard.ClearFocus();
        };
        ctrl.Children.Add(_angleLcd);

        // (4)/(5) Set relative zero + Auto snap
        var autoGrid = new Grid { Margin = new Thickness(0, 0, 0, 2) };
        autoGrid.ColumnDefinitions.Add(new ColumnDefinition());
        autoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2) });
        autoGrid.ColumnDefinitions.Add(new ColumnDefinition());
        var setRefBtn = new Button { Content = "设0°", Height = 20, FontSize = 9.5, Padding = new Thickness(0), ToolTip = "将当前角度设为 T 相对基准 0°" };
        setRefBtn.Click += (_, _) => { _refOffsetDeg = _angleDeg; _useRelativeT = true; RefreshUi(); };
        var autoBtn = new Button { Content = "AUTO", Height = 20, FontSize = 8.5, FontWeight = FontWeights.Bold, Padding = new Thickness(0), Foreground = Freeze("#1D5FA7"), ToolTip = "自动视角对齐至最近 90° 整数角度" };
        autoBtn.Click += async (_, _) =>
        {
            try
            {
                var snapped = Math.Round(_angleDeg / 90.0) * 90.0;
                if (MoveAbsoluteThetaRequested is not null) await MoveAbsoluteThetaRequested(snapped);
            }
            catch { }
        };
        Grid.SetColumn(setRefBtn, 0); Grid.SetColumn(autoBtn, 2);
        autoGrid.Children.Add(setRefBtn); autoGrid.Children.Add(autoBtn);
        ctrl.Children.Add(autoGrid);

        // (6) Return to 0°
        var zeroBtn = new Button { Content = "0", Height = 21, FontSize = 11, FontWeight = FontWeights.Bold, Padding = new Thickness(0), Margin = new Thickness(0, 0, 0, 2), ToolTip = "返回角度基准 0°" };
        zeroBtn.Click += async (_, _) => { try { if (MoveAbsoluteThetaRequested is not null) await MoveAbsoluteThetaRequested(_useRelativeT ? _refOffsetDeg : 0); } catch { } };
        ctrl.Children.Add(zeroBtn);

        // (7) ▲ ▼ 0.1° fine jog
        var fineGrid = new Grid { Margin = new Thickness(0, 0, 0, 2) };
        fineGrid.ColumnDefinitions.Add(new ColumnDefinition());
        fineGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2) });
        fineGrid.ColumnDefinitions.Add(new ColumnDefinition());
        var fUp = new Button { Content = "▲", Height = 21, FontSize = 9.5, Padding = new Thickness(0), ToolTip = "每次微调 +0.1°" };
        fUp.Click += async (_, _) => { try { if (JogRelativeThetaRequested is not null) await JogRelativeThetaRequested(0.1); } catch { } };
        var fDn = new Button { Content = "▼", Height = 21, FontSize = 9.5, Padding = new Thickness(0), ToolTip = "每次微调 -0.1°" };
        fDn.Click += async (_, _) => { try { if (JogRelativeThetaRequested is not null) await JogRelativeThetaRequested(-0.1); } catch { } };
        Grid.SetColumn(fUp, 0); Grid.SetColumn(fDn, 2);
        fineGrid.Children.Add(fUp); fineGrid.Children.Add(fDn);
        ctrl.Children.Add(fineGrid);

        // (8) ↑ 90° and ↓ 90°
        var p90 = new Button { Content = "↑ 90°", Height = 22, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Freeze("#16803C"), Padding = new Thickness(0), Margin = new Thickness(0, 0, 0, 2), ToolTip = "旋转 +90°" };
        p90.Click += async (_, _) => { try { if (JogRelativeThetaRequested is not null) await JogRelativeThetaRequested(90); } catch { } };
        var m90 = new Button { Content = "↓ 90°", Height = 22, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Freeze("#C42B2B"), Padding = new Thickness(0), Margin = new Thickness(0, 0, 0, 2), ToolTip = "旋转 -90°" };
        m90.Click += async (_, _) => { try { if (JogRelativeThetaRequested is not null) await JogRelativeThetaRequested(-90); } catch { } };
        var thStop = new Button { Content = "急停", Height = 20, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Brushes.White, Background = Freeze("#C62828"), BorderBrush = Freeze("#8E1B1B"), Padding = new Thickness(0), ToolTip = "立即停止 θ 轴旋转" };
        thStop.Click += async (_, _) => { try { if (EmergencyStopRequested is not null) await EmergencyStopRequested(); } catch { } };
        ctrl.Children.Add(p90);
        ctrl.Children.Add(m90);
        ctrl.Children.Add(thStop);

        DockPanel.SetDock(ctrl, Dock.Top);
        root.Children.Add(ctrl);

        // Vertical Rotary Angle Ruler (180° — 90° — 0° — 270° — 180°)
        var rulerBorder = new Border
        {
            Margin = new Thickness(3, 0, 3, 4),
            MinHeight = 230,
            Background = Freeze("#E2E7EE"),
            BorderBrush = Freeze("#A7B2C0"),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Cursor = Cursors.Hand,
            ToolTip = "竖向角度刻度尺：单击直接旋转至目标角度"
        };
        _rulerCanvas = new Canvas { Background = Brushes.Transparent };
        _rulerCanvas.SizeChanged += (_, _) => RedrawRuler();
        _rulerCanvas.MouseLeftButtonDown += async (_, e) =>
        {
            try
            {
                var pt = e.GetPosition(_rulerCanvas);
                var h = Math.Max(1, _rulerCanvas.ActualHeight);
                // Top = 180°, center = 0°, bottom = 180° (going 180 -> 90 -> 0 -> 270 -> 180)
                var t = Math.Clamp((pt.Y - 10.0) / Math.Max(1, h - 20.0), 0, 1);
                var clickedDisp = (180.0 - t * 360.0 + 360.0) % 360.0;
                var target = _useRelativeT ? ((clickedDisp + _refOffsetDeg) % 360.0 + 360.0) % 360.0 : clickedDisp;
                if (MoveAbsoluteThetaRequested is not null) await MoveAbsoluteThetaRequested(Math.Round(target, 1));
            }
            catch { }
        };
        rulerBorder.Child = _rulerCanvas;
        root.Children.Add(rulerBorder);

        Child = root;
        RefreshUi();
    }

    public void UpdateState(double thetaDeg)
    {
        _angleDeg = ((thetaDeg % 360.0) + 360.0) % 360.0;
        RefreshUi();
    }

#if INCLUDE_VERIFICATION
    internal void SetRelativeZeroForVerification() { _refOffsetDeg = _angleDeg; _useRelativeT = true; RefreshUi(); }
    internal void SwitchModeForVerification(bool relativeT) { _useRelativeT = relativeT; RefreshUi(); }
    internal string ReadAngleLcdForVerification() => _angleLcd.Text;
#endif

    private void RefreshUi()
    {
        _btnM.Background = !_useRelativeT ? Freeze("#D2E6FA") : Brushes.White;
        _btnM.BorderBrush = !_useRelativeT ? Freeze("#2C7FD0") : Freeze("#B7C1CD");
        _btnT.Background = _useRelativeT ? Freeze("#D2E6FA") : Brushes.White;
        _btnT.BorderBrush = _useRelativeT ? Freeze("#2C7FD0") : Freeze("#B7C1CD");
        var disp = _useRelativeT ? ((_angleDeg - _refOffsetDeg) % 360.0 + 360.0) % 360.0 : _angleDeg;
        if (!_angleLcd.IsKeyboardFocusWithin)
            _angleLcd.Text = disp.ToString("0.00", CultureInfo.InvariantCulture);
        RedrawRuler();
    }

    private void RedrawRuler()
    {
        _rulerCanvas.Children.Clear();
        var w = _rulerCanvas.ActualWidth > 10 ? _rulerCanvas.ActualWidth : 60;
        var h = _rulerCanvas.ActualHeight > 10 ? _rulerCanvas.ActualHeight : 230;
        const double pad = 10;
        var span = Math.Max(40, h - 2 * pad);
        double YOf(double deg)
        {
            // 180 at top -> 90 at 1/4 -> 0 at 1/2 -> 270 at 3/4 -> 180 at bottom
            var signed = deg <= 180 ? deg : deg - 360.0; // [-180..+180]
            var frac = (180.0 - signed) / 360.0;
            return pad + frac * span;
        }

        // Subtle ticks every 30°
        for (var a = -180; a <= 180; a += 30)
        {
            var y = pad + (180.0 - a) / 360.0 * span;
            var major = a % 90 == 0;
            _rulerCanvas.Children.Add(new Line
            {
                X1 = major ? w - 16 : w - 10, Y1 = y, X2 = w - 2, Y2 = y,
                Stroke = major ? Freeze("#5A6878") : Freeze("#9AA5B4"), StrokeThickness = major ? 1.2 : 1
            });
            if (major)
            {
                var labelDeg = a < 0 ? a + 360 : a;
                var tb = new TextBlock { Text = $"{labelDeg}°", FontSize = 9, Foreground = Freeze("#4E5B6B") };
                Canvas.SetLeft(tb, 3); Canvas.SetTop(tb, y - 6);
                _rulerCanvas.Children.Add(tb);
            }
        }

        // Red 0° reference hairline (item 9)
        var y0 = YOf(0);
        _rulerCanvas.Children.Add(new Line { X1 = 0, Y1 = y0, X2 = w, Y2 = y0, Stroke = Freeze("#D63636"), StrokeThickness = 1.6 });

        // Current angle yellow/orange marker + value tag (item 10/11 — honors T relative mode)
        var dispAngle = _useRelativeT ? ((_angleDeg - _refOffsetDeg) % 360.0 + 360.0) % 360.0 : _angleDeg;
        var yc = YOf(dispAngle);
        _rulerCanvas.Children.Add(new Line { X1 = 0, Y1 = yc, X2 = w, Y2 = yc, Stroke = Freeze("#E68600"), StrokeThickness = 2 });
        var badge = new TextBlock
        {
            Text = $"{dispAngle:0.#}°",
            FontSize = 9,
            FontWeight = FontWeights.Bold,
            Foreground = Freeze("#B85D00"),
            Background = Freeze("#DDFFF8DB"),
            Padding = new Thickness(2, 0, 2, 0)
        };
        Canvas.SetRight(badge, 3); Canvas.SetTop(badge, Math.Clamp(yc - 13, 1, h - 14));
        _rulerCanvas.Children.Add(badge);
    }

    private static SolidColorBrush Freeze(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; b.Freeze(); return b; }
}

// =========================================================================
// 4. instrument layout spec: 照明设定 Compact Quick Popover
// =========================================================================
public sealed class QuickIlluminationPopup : Border
{
    private readonly ComboBox _channelCombo;
    private readonly CheckBox _channelEnableChk;
    private readonly Button _autoExpBtn;
    private readonly TextBox _valBox;
    private readonly Slider _slider;
    private readonly Button[] _presetBtns;
    private IlluminationRecipe _recipe = new();
    private bool _syncing;
    private CancellationTokenSource? _debounceCts;
    private IlluminationRecipe? _pendingRecipe;
    private bool _pushInFlight;

    public event Action? CloseRequested;
    public event Action? OpenDetailRequested;
    public event Func<IlluminationRecipe, Task>? RecipeChanged;

    public QuickIlluminationPopup()
    {
        Width = 312;
        Background = Freeze("#ECEFF3");
        BorderBrush = Freeze("#8B95A3");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(2);
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.35 };

        var root = new StackPanel();

        // Title bar
        var hdr = new DockPanel { Background = Freeze("#DCE1E8"), Height = 22, LastChildFill = false };
        hdr.Children.Add(new TextBlock { Text = "照明设定", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Freeze("#26303D"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
        var closeBtn = new Button { Content = "×", Width = 20, Height = 18, Margin = new Thickness(0, 2, 2, 2), FontSize = 11, Style = (Style)Application.Current.FindResource("DangerTinyButton") };
        closeBtn.Click += (_, _) => CloseRequested?.Invoke();
        DockPanel.SetDock(closeBtn, Dock.Right);
        hdr.Children.Add(closeBtn);
        root.Children.Add(hdr);

        // Top Row (instrument layout spec): 4 Preset Buttons + Gear button to open Detailed Pane (4-201)
        var topRow = new Grid { Margin = new Thickness(6, 6, 6, 5) };
        for (var i = 0; i < 4; i++) topRow.ColumnDefinitions.Add(new ColumnDefinition());
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });

        var pTrans = MakePresetBtn("透过", "backlight", () => ApplyPreset("trans"));
        var pTop = MakePresetBtn("上方环", "ring-top", () => ApplyPreset("ring-top"));
        var pBot = MakePresetBtn("下方环", "ring-bot", () => ApplyPreset("ring-bot"));
        var pSlit = MakePresetBtn("缝隙照明", "slit", () => ApplyPreset("slit"));
        _presetBtns = [pTrans, pTop, pBot, pSlit];
        for (var i = 0; i < 4; i++) { Grid.SetColumn(_presetBtns[i], i); topRow.Children.Add(_presetBtns[i]); }

        var gearBtn = new Button
        {
            Content = InstrumentIcons.Create("menu-setup", 20, Freeze("#2C7FD0"), Freeze("#3A424D")),
            Height = 48,
            Padding = new Thickness(2),
            Margin = new Thickness(4, 0, 0, 0),
            Background = Brushes.White,
            BorderBrush = Freeze("#B7C1CD"),
            ToolTip = "详细设定（打开右侧「调整照明·曝光」面板）"
        };
        gearBtn.Click += (_, _) => OpenDetailRequested?.Invoke();
        Grid.SetColumn(gearBtn, 4);
        topRow.Children.Add(gearBtn);
        root.Children.Add(topRow);

        // Bottom Row (instrument layout spec items 2, 3, 4, 5): Channel Combo | Auto/Chk | Value | Slider
        var botRow = new Grid { Margin = new Thickness(6, 0, 6, 7) };
        botRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
        botRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        botRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        botRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _channelCombo = new ComboBox { Height = 23, FontSize = 11, Padding = new Thickness(4, 1, 4, 1) };
        foreach (var (lbl, tag) in new[] { ("透过", "trans"), ("环形照明", "ring"), ("外侧", "ring-top"), ("内侧", "ring-bot"), ("右", "ring-right"), ("左", "ring-left"), ("外部", "coax"), ("曝光", "exp") })
            _channelCombo.Items.Add(new ComboBoxItem { Content = lbl, Tag = tag });
        _channelCombo.SelectedIndex = 0;
        _channelCombo.SelectionChanged += (_, _) => SyncChannelUi();

        var midSlot = new Grid { Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        _channelEnableChk = new CheckBox { VerticalAlignment = VerticalAlignment.Center };
        _channelEnableChk.Checked += (_, _) => ApplyChannelFromUi();
        _channelEnableChk.Unchecked += (_, _) => ApplyChannelFromUi();
        _autoExpBtn = new Button { Content = "自动", Height = 22, Padding = new Thickness(6, 0, 6, 0), FontSize = 10.5, Visibility = Visibility.Collapsed };
        _autoExpBtn.Click += (_, _) =>
        {
            _recipe.AutoBrightness = !_recipe.AutoBrightness;
            SyncChannelUi();
            SchedulePushRecipe(immediate: true);
        };
        midSlot.Children.Add(_channelEnableChk);
        midSlot.Children.Add(_autoExpBtn);

        _valBox = new TextBox { Height = 23, FontSize = 11, TextAlignment = TextAlignment.Right, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(2, 0, 4, 0), Background = Brushes.White, ToolTip = "输入数值按 Enter 应用" };
        _valBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; CommitValBoxInput(); Keyboard.ClearFocus(); } };
        _valBox.LostFocus += (_, _) => { if (!_syncing) CommitValBoxInput(); };
        _slider = new Slider { Minimum = 0, Maximum = 100, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        _slider.ValueChanged += (_, _) => { if (!_syncing) ApplyChannelFromUi(immediate: false); };

        Grid.SetColumn(_channelCombo, 0); Grid.SetColumn(midSlot, 1); Grid.SetColumn(_valBox, 2); Grid.SetColumn(_slider, 3);
        botRow.Children.Add(_channelCombo); botRow.Children.Add(midSlot); botRow.Children.Add(_valBox); botRow.Children.Add(_slider);
        root.Children.Add(botRow);

        Child = root;
        SyncChannelUi();
    }

    public void LoadRecipe(IlluminationRecipe recipe)
    {
        _recipe = recipe.Clone();
        SyncChannelUi();
    }

    private string SelectedTag => (_channelCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "trans";

    private void ApplyPreset(string preset)
    {
        if (preset == "trans")
        {
            _recipe.TransmittedEnabled = true; _recipe.TransmittedBrightness = 100;
            _recipe.RingEnabled = false; _recipe.CoaxialEnabled = false;
        }
        else if (preset == "ring-top")
        {
            _recipe.TransmittedEnabled = false; _recipe.CoaxialEnabled = false;
            _recipe.RingEnabled = true; _recipe.RingTopEnabled = _recipe.RingBottomEnabled = _recipe.RingLeftEnabled = _recipe.RingRightEnabled = true;
            _recipe.RingTop = _recipe.RingBottom = _recipe.RingLeft = _recipe.RingRight = 80;
        }
        else if (preset == "ring-bot")
        {
            _recipe.TransmittedEnabled = false; _recipe.CoaxialEnabled = false;
            _recipe.RingEnabled = true; _recipe.RingTopEnabled = false; _recipe.RingBottomEnabled = true; _recipe.RingLeftEnabled = true; _recipe.RingRightEnabled = true;
            _recipe.RingBottom = 90; _recipe.RingLeft = _recipe.RingRight = 50;
        }
        else
        {
            _recipe.TransmittedEnabled = false; _recipe.CoaxialEnabled = true; _recipe.CoaxialBrightness = 85;
            _recipe.RingEnabled = true; _recipe.RingTop = _recipe.RingBottom = _recipe.RingLeft = _recipe.RingRight = 40;
        }
        SyncChannelUi();
        SchedulePushRecipe(immediate: true);
    }

    private void SyncChannelUi()
    {
        _syncing = true;
        var tag = SelectedTag;
        var isExp = tag == "exp";
        _channelEnableChk.Visibility = isExp ? Visibility.Collapsed : Visibility.Visible;
        _autoExpBtn.Visibility = isExp ? Visibility.Visible : Visibility.Collapsed;
        _autoExpBtn.Background = _recipe.AutoBrightness ? Freeze("#D2E6FA") : Brushes.White;

        if (isExp)
        {
            _slider.Minimum = 1; _slider.Maximum = 40;
            var ms = Math.Clamp(_recipe.ExposureMicroseconds / 1000.0, 1, 40);
            _slider.Value = ms;
            _valBox.Text = ms.ToString("0.0", CultureInfo.InvariantCulture);
            _slider.IsEnabled = !_recipe.AutoBrightness;
        }
        else
        {
            _slider.Minimum = 0; _slider.Maximum = 100;
            var (en, val) = tag switch
            {
                "trans" => (_recipe.TransmittedEnabled, _recipe.TransmittedBrightness),
                "ring" => (_recipe.RingEnabled, (_recipe.RingTop + _recipe.RingBottom + _recipe.RingLeft + _recipe.RingRight) / 4),
                "ring-top" => (_recipe.RingEnabled && _recipe.RingTopEnabled, _recipe.RingTop),
                "ring-bot" => (_recipe.RingEnabled && _recipe.RingBottomEnabled, _recipe.RingBottom),
                "ring-right" => (_recipe.RingEnabled && _recipe.RingRightEnabled, _recipe.RingRight),
                "ring-left" => (_recipe.RingEnabled && _recipe.RingLeftEnabled, _recipe.RingLeft),
                _ => (_recipe.CoaxialEnabled, _recipe.CoaxialBrightness)
            };
            _channelEnableChk.IsChecked = en;
            _slider.Value = val;
            _slider.IsEnabled = en;
            _valBox.Text = $"{val}%";
        }
        _syncing = false;
    }

    private void CommitValBoxInput()
    {
        var raw = (_valBox.Text ?? "").Replace("%", "").Replace("ms", "", StringComparison.OrdinalIgnoreCase).Trim();
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) || !double.IsFinite(parsed))
        {
            SyncChannelUi();
            return;
        }
        var clamped = Math.Clamp(parsed, _slider.Minimum, _slider.Maximum);
        _syncing = true;
        _slider.Value = clamped;
        _syncing = false;
        ApplyChannelFromUi(immediate: true);
    }

    private void ApplyChannelFromUi(bool immediate = true)
    {
        if (_syncing) return;
        var tag = SelectedTag;
        if (tag == "exp")
        {
            _recipe.ExposureMicroseconds = Math.Round(_slider.Value * 1000.0, 0);
            if (!_valBox.IsKeyboardFocusWithin)
                _valBox.Text = _slider.Value.ToString("0.0", CultureInfo.InvariantCulture);
        }
        else
        {
            var en = _channelEnableChk.IsChecked == true;
            var v = (int)Math.Round(_slider.Value);
            _slider.IsEnabled = en;
            if (!_valBox.IsKeyboardFocusWithin)
                _valBox.Text = $"{v}%";
            switch (tag)
            {
                case "trans": _recipe.TransmittedEnabled = en; _recipe.TransmittedBrightness = v; break;
                case "ring": _recipe.RingEnabled = en; _recipe.RingTop = _recipe.RingBottom = _recipe.RingLeft = _recipe.RingRight = v; break;
                case "ring-top": _recipe.RingEnabled = en || _recipe.RingEnabled; _recipe.RingTopEnabled = en; _recipe.RingTop = v; break;
                case "ring-bot": _recipe.RingEnabled = en || _recipe.RingEnabled; _recipe.RingBottomEnabled = en; _recipe.RingBottom = v; break;
                case "ring-right": _recipe.RingEnabled = en || _recipe.RingEnabled; _recipe.RingRightEnabled = en; _recipe.RingRight = v; break;
                case "ring-left": _recipe.RingEnabled = en || _recipe.RingEnabled; _recipe.RingLeftEnabled = en; _recipe.RingLeft = v; break;
                default: _recipe.CoaxialEnabled = en; _recipe.CoaxialBrightness = v; break;
            }
        }
        SchedulePushRecipe(immediate);
    }

    private void SchedulePushRecipe(bool immediate)
    {
        _pendingRecipe = _recipe.Clone();
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        if (immediate)
        {
            _debounceCts = null;
            _ = DrainPendingPushAsync();
            return;
        }
        var cts = new CancellationTokenSource();
        _debounceCts = cts;
        _ = DebouncedPushAsync(cts.Token);
    }

    private async Task DebouncedPushAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(100, ct);
            if (!ct.IsCancellationRequested)
                await DrainPendingPushAsync();
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private async Task DrainPendingPushAsync()
    {
        if (_pushInFlight) return;
        _pushInFlight = true;
        try
        {
            while (_pendingRecipe is { } next)
            {
                _pendingRecipe = null;
                if (RecipeChanged is not null)
                {
                    try { await RecipeChanged(next); }
                    catch { }
                }
            }
        }
        finally
        {
            _pushInFlight = false;
        }
    }

    private static Button MakePresetBtn(string label, string kind, Action onClick)
    {
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var c = new Canvas { Width = 34, Height = 22 };
        // Simple instrument icon silhouette
        var part = new Rectangle { Width = 18, Height = 10, Fill = Freeze("#3A424D") };
        Canvas.SetLeft(part, 8); Canvas.SetTop(part, 10);
        if (kind == "backlight")
            c.Children.Add(new Rectangle { Width = 32, Height = 4, Fill = Freeze("#38C172") });
        else if (kind == "ring-top")
            c.Children.Add(new Polygon { Points = [new(4, 2), new(30, 2), new(24, 10), new(10, 10)], Fill = Freeze("#FACC15") });
        else if (kind == "ring-bot")
            c.Children.Add(new Polygon { Points = [new(2, 10), new(32, 10), new(26, 20), new(8, 20)], Fill = Freeze("#F59E0B") });
        else
            c.Children.Add(new Rectangle { Width = 32, Height = 3, Fill = Freeze("#22C55E") });
        Canvas.SetTop(c.Children[0], kind == "backlight" ? 18 : kind == "slit" ? 9 : 0);
        c.Children.Add(part);
        stack.Children.Add(c);
        stack.Children.Add(new TextBlock { Text = label, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) });

        var b = new Button { Content = stack, Height = 48, Margin = new Thickness(1.5, 0, 1.5, 0), Padding = new Thickness(2), Background = Brushes.White, BorderBrush = Freeze("#B7C1CD") };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static SolidColorBrush Freeze(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; b.Freeze(); return b; }
}

// =========================================================================
// 5. instrument layout spec: Right-Console Orange-Header "调整照明·曝光" Pane
// =========================================================================
public sealed class DetailIlluminationPane : Border
{
    private IlluminationRecipe _working = new();
    private IlluminationRecipe _backup = new();
    private bool _syncing;
    private CancellationTokenSource? _debounceCts;
    private IlluminationRecipe? _pendingRecipe;
    private bool _pushInFlight;

    private readonly Ellipse _ringOuterVisual = new() { Width = 86, Height = 86, StrokeThickness = 11 };
    private readonly Ellipse _ringInnerVisual = new() { Width = 54, Height = 54, StrokeThickness = 7 };
    private readonly Ellipse _centerTransVisual = new() { Width = 30, Height = 30, StrokeThickness = 1.5 };

    private readonly CheckBox _chkTrans = new() { Content = "透过", FontSize = 11 };
    private readonly TextBox _boxTrans = MakePctBox();
    private readonly Slider _slTrans = MakeSl(0, 100);

    private readonly CheckBox _chkRingAll = new() { Content = "整体", FontSize = 11 };
    private readonly TextBox _boxRingAll = MakePctBox();
    private readonly Slider _slRingAll = MakeSl(0, 100);

    private readonly CheckBox _chkOuter = new() { Content = "外侧", FontSize = 11 };
    private readonly TextBox _boxOuter = MakePctBox();
    private readonly Slider _slOuter = MakeSl(0, 100);

    private readonly CheckBox _chkInner = new() { Content = "内侧", FontSize = 11 };
    private readonly TextBox _boxInner = MakePctBox();
    private readonly Slider _slInner = MakeSl(0, 100);

    private readonly CheckBox _chkRight = new() { Content = "右", FontSize = 11 };
    private readonly TextBox _boxRight = MakePctBox();
    private readonly Slider _slRight = MakeSl(0, 100);

    private readonly CheckBox _chkLeft = new() { Content = "左", FontSize = 11 };
    private readonly TextBox _boxLeft = MakePctBox();
    private readonly Slider _slLeft = MakeSl(0, 100);

    private readonly CheckBox _chkExt = new() { Content = "外部", FontSize = 11 };
    private readonly TextBox _boxExt = MakePctBox();
    private readonly Slider _slExt = MakeSl(0, 100);

    private readonly Button _btnAutoExp = new() { Content = "自动", Width = 46, Height = 22, FontSize = 10.5, Padding = new Thickness(0) };
    private readonly TextBox _boxExp = MakePctBox(48);
    private readonly Slider _slExp = MakeSl(1, 40);

    public event Func<IlluminationRecipe, Task>? LiveRecipeChanged;
    public event Action<IlluminationRecipe>? Confirmed;
    public event Action<IlluminationRecipe>? Cancelled;

    public DetailIlluminationPane()
    {
        Background = Freeze("#F4F6F9");
        var root = new DockPanel();

        // instrument layout spec Orange Header Banner: "调整照明 · 曝光"
        var hdr = new Border
        {
            Height = 32,
            Background = new LinearGradientBrush(Color.FromRgb(238, 146, 18), Color.FromRgb(210, 114, 0), 90),
            BorderBrush = Freeze("#B35E00"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 0, 10, 0),
            Child = new TextBlock { Text = "调整照明 · 曝光", Foreground = Brushes.White, FontSize = 13.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center }
        };
        DockPanel.SetDock(hdr, Dock.Top);
        root.Children.Add(hdr);

        // instrument layout spec Orange Bottom Footer Strip: [确定] [取消]
        var footer = new Border
        {
            Background = Freeze("#E88E12"),
            BorderBrush = Freeze("#B35E00"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(8, 5, 8, 5)
        };
        var fDock = new DockPanel { LastChildFill = false };
        var cancelBtn = new Button { Content = "取消", Width = 68, Height = 24, FontSize = 11.5, Margin = new Thickness(6, 0, 0, 0) };
        cancelBtn.Click += (_, _) => Cancelled?.Invoke(_backup.Clone());
        var okBtn = new Button { Content = "确定", Width = 72, Height = 24, FontSize = 11.5, FontWeight = FontWeights.SemiBold };
        okBtn.Click += (_, _) => Confirmed?.Invoke(_working.Clone());
        DockPanel.SetDock(cancelBtn, Dock.Right);
        DockPanel.SetDock(okBtn, Dock.Right);
        fDock.Children.Add(cancelBtn);
        fDock.Children.Add(okBtn);
        footer.Child = fDock;
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        // Scrollable instrument layout spec body
        var body = new StackPanel { Margin = new Thickness(8, 6, 8, 6) };

        // Circular Ring Lighting Visual Guide (instrument layout spec top)
        var guideGrid = new Grid { Height = 96, Margin = new Thickness(0, 0, 0, 6) };
        guideGrid.Children.Add(_ringOuterVisual);
        guideGrid.Children.Add(_ringInnerVisual);
        guideGrid.Children.Add(_centerTransVisual);
        guideGrid.Children.Add(new TextBlock { Text = "光学环灯", FontSize = 9, Foreground = Freeze("#26303D"), FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        body.Children.Add(guideGrid);

        // Pale yellow tip strip (exact instrument layout spec!)
        var tip = new Border
        {
            Background = Freeze("#FFF9D6"),
            BorderBrush = Freeze("#E2CF7B"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(7, 5, 7, 5),
            Margin = new Thickness(0, 0, 0, 7),
            Child = new TextBlock { Text = "请调整照明，使测量对象的边缘对比度增强。\n请调整曝光，使图像亮度与边缘过渡清晰不饱和。", FontSize = 10.5, Foreground = Freeze("#4E4214"), TextWrapping = TextWrapping.Wrap, LineHeight = 15 }
        };
        body.Children.Add(tip);

        body.Children.Add(MakeSectionLabel("透过光照明（背光）"));
        body.Children.Add(MakeSliderRow(_chkTrans, _boxTrans, "%", _slTrans));

        body.Children.Add(MakeSectionLabel("环形照明"));
        body.Children.Add(MakeSliderRow(_chkRingAll, _boxRingAll, "%", _slRingAll));
        body.Children.Add(MakeSliderRow(_chkOuter, _boxOuter, "%", _slOuter));
        body.Children.Add(MakeSliderRow(_chkInner, _boxInner, "%", _slInner));
        body.Children.Add(MakeSliderRow(_chkRight, _boxRight, "%", _slRight));
        body.Children.Add(MakeSliderRow(_chkLeft, _boxLeft, "%", _slLeft));

        body.Children.Add(MakeSectionLabel("外部照明（同轴落射）"));
        body.Children.Add(MakeSliderRow(_chkExt, _boxExt, "%", _slExt));

        body.Children.Add(MakeSectionLabel("曝光"));
        var expGrid = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        expGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
        expGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
        expGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        expGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_btnAutoExp, 0);
        Grid.SetColumn(_boxExp, 1);
        var msLbl = new TextBlock { Text = "ms", FontSize = 10.5, Foreground = Freeze("#556270"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 0, 0) };
        Grid.SetColumn(msLbl, 2);
        Grid.SetColumn(_slExp, 3);
        expGrid.Children.Add(_btnAutoExp); expGrid.Children.Add(_boxExp); expGrid.Children.Add(msLbl); expGrid.Children.Add(_slExp);
        body.Children.Add(expGrid);

        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Child = root;

        WireEvents();
    }

    public void OpenWithRecipe(IlluminationRecipe current)
    {
        _backup = current.Clone();
        _working = current.Clone();
        SyncToUi();
    }

#if INCLUDE_VERIFICATION
    internal void EditTransmittedForVerification(int brightness)
    {
        _working.TransmittedEnabled = brightness > 0;
        _working.TransmittedBrightness = Math.Clamp(brightness, 0, 100);
        Push();
    }
    internal void CancelForVerification() => Cancelled?.Invoke(_backup.Clone());
    internal void ConfirmForVerification() => Confirmed?.Invoke(_working.Clone());
#endif

    private void WireEvents()
    {
        void Hook(CheckBox chk, TextBox box, Slider sl, Action apply)
        {
            chk.Checked += (_, _) => { if (!_syncing) { apply(); Push(immediate: true); } };
            chk.Unchecked += (_, _) => { if (!_syncing) { apply(); Push(immediate: true); } };
            sl.ValueChanged += (_, _) => { if (!_syncing) { apply(); Push(immediate: false); } };
            void CommitBox()
            {
                if (_syncing) return;
                if (double.TryParse(box.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var val) && double.IsFinite(val))
                {
                    _syncing = true;
                    sl.Value = Math.Clamp(val, sl.Minimum, sl.Maximum);
                    _syncing = false;
                    apply();
                    Push(immediate: true);
                }
                else
                {
                    SyncToUi();
                }
            }
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; CommitBox(); Keyboard.ClearFocus(); } };
            box.LostFocus += (_, _) => CommitBox();
        }
        Hook(_chkTrans, _boxTrans, _slTrans, () => { _working.TransmittedEnabled = _chkTrans.IsChecked == true; _working.TransmittedBrightness = (int)Math.Round(_slTrans.Value); });
        Hook(_chkRingAll, _boxRingAll, _slRingAll, () =>
        {
            var en = _chkRingAll.IsChecked == true;
            var v = (int)Math.Round(_slRingAll.Value);
            _working.RingEnabled = en;
            _working.RingTopEnabled = _working.RingBottomEnabled = _working.RingLeftEnabled = _working.RingRightEnabled = en;
            _working.RingTop = _working.RingBottom = _working.RingLeft = _working.RingRight = v;
        });
        Hook(_chkOuter, _boxOuter, _slOuter, () => { _working.RingTopEnabled = _chkOuter.IsChecked == true; _working.RingTop = (int)Math.Round(_slOuter.Value); _working.RingEnabled = AnyRingOn(); });
        Hook(_chkInner, _boxInner, _slInner, () => { _working.RingBottomEnabled = _chkInner.IsChecked == true; _working.RingBottom = (int)Math.Round(_slInner.Value); _working.RingEnabled = AnyRingOn(); });
        Hook(_chkRight, _boxRight, _slRight, () => { _working.RingRightEnabled = _chkRight.IsChecked == true; _working.RingRight = (int)Math.Round(_slRight.Value); _working.RingEnabled = AnyRingOn(); });
        Hook(_chkLeft, _boxLeft, _slLeft, () => { _working.RingLeftEnabled = _chkLeft.IsChecked == true; _working.RingLeft = (int)Math.Round(_slLeft.Value); _working.RingEnabled = AnyRingOn(); });
        Hook(_chkExt, _boxExt, _slExt, () => { _working.CoaxialEnabled = _chkExt.IsChecked == true; _working.CoaxialBrightness = (int)Math.Round(_slExt.Value); });
        _btnAutoExp.Click += (_, _) => { _working.AutoBrightness = !_working.AutoBrightness; SyncToUi(); Push(immediate: true); };
        _slExp.ValueChanged += (_, _) => { if (!_syncing) { _working.ExposureMicroseconds = Math.Round(_slExp.Value * 1000.0, 0); SyncToUi(); Push(immediate: false); } };
        void CommitExpBox()
        {
            if (_syncing) return;
            if (double.TryParse(_boxExp.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && double.IsFinite(ms))
            {
                var clamped = Math.Clamp(ms, _slExp.Minimum, _slExp.Maximum);
                _working.ExposureMicroseconds = Math.Round(clamped * 1000.0, 0);
                SyncToUi();
                Push(immediate: true);
            }
            else
            {
                SyncToUi();
            }
        }
        _boxExp.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; CommitExpBox(); Keyboard.ClearFocus(); } };
        _boxExp.LostFocus += (_, _) => CommitExpBox();
    }

    private bool AnyRingOn() => _working.RingTopEnabled || _working.RingBottomEnabled || _working.RingLeftEnabled || _working.RingRightEnabled;

    private void Push(bool immediate = true)
    {
        SyncToUi();
        _pendingRecipe = _working.Clone();
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        if (immediate)
        {
            _debounceCts = null;
            _ = DrainPendingPushAsync();
            return;
        }
        var cts = new CancellationTokenSource();
        _debounceCts = cts;
        _ = DebouncedPushAsync(cts.Token);
    }

    private async Task DebouncedPushAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(100, ct);
            if (!ct.IsCancellationRequested)
                await DrainPendingPushAsync();
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private async Task DrainPendingPushAsync()
    {
        if (_pushInFlight) return;
        _pushInFlight = true;
        try
        {
            while (_pendingRecipe is { } next)
            {
                _pendingRecipe = null;
                if (LiveRecipeChanged is not null)
                {
                    try { await LiveRecipeChanged(next); }
                    catch { }
                }
            }
        }
        finally
        {
            _pushInFlight = false;
        }
    }

    private void SyncToUi()
    {
        _syncing = true;
        _chkTrans.IsChecked = _working.TransmittedEnabled; _slTrans.Value = _working.TransmittedBrightness; _boxTrans.Text = _working.TransmittedBrightness.ToString(CultureInfo.InvariantCulture); _slTrans.IsEnabled = _working.TransmittedEnabled;
        var avg = (_working.RingTop + _working.RingBottom + _working.RingLeft + _working.RingRight) / 4;
        _chkRingAll.IsChecked = _working.RingEnabled; _slRingAll.Value = avg; _boxRingAll.Text = avg.ToString(CultureInfo.InvariantCulture); _slRingAll.IsEnabled = _working.RingEnabled;
        _chkOuter.IsChecked = _working.RingEnabled && _working.RingTopEnabled; _slOuter.Value = _working.RingTop; _boxOuter.Text = _working.RingTop.ToString(CultureInfo.InvariantCulture); _slOuter.IsEnabled = _working.RingEnabled && _working.RingTopEnabled;
        _chkInner.IsChecked = _working.RingEnabled && _working.RingBottomEnabled; _slInner.Value = _working.RingBottom; _boxInner.Text = _working.RingBottom.ToString(CultureInfo.InvariantCulture); _slInner.IsEnabled = _working.RingEnabled && _working.RingBottomEnabled;
        _chkRight.IsChecked = _working.RingEnabled && _working.RingRightEnabled; _slRight.Value = _working.RingRight; _boxRight.Text = _working.RingRight.ToString(CultureInfo.InvariantCulture); _slRight.IsEnabled = _working.RingEnabled && _working.RingRightEnabled;
        _chkLeft.IsChecked = _working.RingEnabled && _working.RingLeftEnabled; _slLeft.Value = _working.RingLeft; _boxLeft.Text = _working.RingLeft.ToString(CultureInfo.InvariantCulture); _slLeft.IsEnabled = _working.RingEnabled && _working.RingLeftEnabled;
        _chkExt.IsChecked = _working.CoaxialEnabled; _slExt.Value = _working.CoaxialBrightness; _boxExt.Text = _working.CoaxialBrightness.ToString(CultureInfo.InvariantCulture); _slExt.IsEnabled = _working.CoaxialEnabled;
        var ms = Math.Clamp(_working.ExposureMicroseconds / 1000.0, 1, 40);
        _slExp.Value = ms; _boxExp.Text = ms.ToString("0.00", CultureInfo.InvariantCulture); _slExp.IsEnabled = !_working.AutoBrightness;
        _btnAutoExp.Background = _working.AutoBrightness ? Freeze("#D2E6FA") : Brushes.White;

        // Paint visual circular guide
        var ringAlpha = _working.RingEnabled ? (byte)Math.Clamp(70 + avg * 1.85, 70, 255) : (byte)255;
        _ringOuterVisual.Stroke = _working.RingEnabled && _working.RingTopEnabled ? new SolidColorBrush(Color.FromArgb(ringAlpha, 245, 165, 24)) : Freeze("#B8C1CC");
        _ringInnerVisual.Stroke = _working.RingEnabled && _working.RingBottomEnabled ? new SolidColorBrush(Color.FromArgb(ringAlpha, 251, 191, 36)) : Freeze("#CDD4DE");
        _centerTransVisual.Fill = _working.TransmittedEnabled ? new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(60 + _working.TransmittedBrightness * 1.9, 60, 255), 110, 200, 250)) : Freeze("#E5E9EF");
        _centerTransVisual.Stroke = _working.CoaxialEnabled ? Freeze("#EA8322") : Freeze("#8B95A3");
        _syncing = false;
    }

    private static TextBlock MakeSectionLabel(string text) => new() { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Freeze("#3A4D63"), Margin = new Thickness(0, 4, 0, 2) };
    private static TextBox MakePctBox(double w = 38) => new() { Width = w, Height = 21, FontSize = 10.5, TextAlignment = TextAlignment.Right, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(2, 0, 3, 0), Background = Brushes.White, ToolTip = "输入数值按 Enter 应用" };
    private static Slider MakeSl(double min, double max) => new() { Minimum = min, Maximum = max, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };

    private static Grid MakeSliderRow(CheckBox chk, TextBox box, string unit, Slider sl)
    {
        var g = new Grid { Margin = new Thickness(0, 1.5, 0, 1.5) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        chk.VerticalAlignment = VerticalAlignment.Center;
        var u = new TextBlock { Text = unit, FontSize = 10.5, Foreground = Freeze("#556270"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
        Grid.SetColumn(chk, 0); Grid.SetColumn(box, 1); Grid.SetColumn(u, 2); Grid.SetColumn(sl, 3);
        g.Children.Add(chk); g.Children.Add(box); g.Children.Add(u); g.Children.Add(sl);
        return g;
    }

    private static SolidColorBrush Freeze(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; b.Freeze(); return b; }
}
