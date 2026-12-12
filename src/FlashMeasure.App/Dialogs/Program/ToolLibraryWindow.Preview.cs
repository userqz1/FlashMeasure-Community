using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FlashMeasure.App.Controls;
using FlashMeasure.Core;
namespace FlashMeasure.App;

public sealed record ToolPreviewContext(
    BitmapSource Image,
    Func<MeasurementItem, Task<RunResult>> Evaluate,
    Action<MeasurementItem> CommitNext,
    Func<MeasurementItem, Task<EdgeProfileData?>>? SampleEdgeProfile = null,
    SmartEdgeMap? SmartEdges = null);

public sealed partial class ToolLibraryWindow
{
    ToolPreviewContext? _previewContext;
    bool _previewBusy;
    bool _suppressAutoPreview;
    Button? _saveButton, _cancelButton, _applyButton, _nextButton, _drawButton;
    ToggleButton? _panToggle;
    CheckBox? _autoPreviewCheck;
    UIElement? _editorHost;
    DispatcherTimer? _autoPreviewTimer;
    RowDefinition? _samplesRow;

    readonly MeasurementCanvas _previewCanvas = new();
    readonly Border _verdictPill = new()
    {
        Background = Hex("#E2E8F0"),
        CornerRadius = new CornerRadius(3),
        Padding = new Thickness(8, 2, 8, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 8, 0)
    };
    readonly TextBlock _verdictPillText = new()
    {
        Text = "待预览",
        FontSize = 11.5,
        FontWeight = FontWeights.Bold,
        Foreground = Hex("#334155")
    };
    readonly TextBlock _liveValueHeadline = new()
    {
        Text = "",
        FontSize = 14,
        FontWeight = FontWeights.Bold,
        Foreground = Hex("#0F172A"),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 10, 0)
    };
    readonly TextBlock _previewStatus = new()
    {
        Text = "修改参数或拖动右侧区域句柄可实时查看测量结果（按 F5 手动刷新）。",
        TextWrapping = TextWrapping.Wrap,
        FontSize = 11,
        Foreground = Hex("#475569"),
        Margin = new(0, 4, 0, 0)
    };
    readonly TextBlock _previewSummary = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1E293B"), Margin = new(2, 6, 2, 4) };
    readonly DataGrid _previewSamples = new()
    {
        IsReadOnly = true,
        AutoGenerateColumns = true,
        CanUserAddRows = false,
        HeadersVisibility = DataGridHeadersVisibility.Column,
        Visibility = Visibility.Collapsed
    };
    Grid? _previewLayout;
    internal RunResult? LastPreviewRun { get; private set; }
    internal int PendingNextCount { get; private set; }
    internal MeasurementCanvas PreviewCanvasForVerification => _previewCanvas;
    internal void SelectTabForVerification(int index) { if (index >= 0 && index < _tabs.Items.Count) _tabs.SelectedIndex = index; }

    void InitializePreview(ToolPreviewContext? context, DockPanel root, StackPanel buttons, Button cancel)
    {
        _previewContext = context; _cancelButton = cancel;
        if (context is null) return;
        _applyButton = new Button { Content = "立即刷新 (F5)", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 0) };
        _applyButton.Click += async (_, _) => await PreviewForVerificationAsync();
        buttons.Children.Add(_applyButton);
        if (!_editing)
        {
            _nextButton = new Button { Content = "保存并新建下一项", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 0) };
            _nextButton.Click += (_, _) => { try { CommitNextForVerification(); } catch (Exception error) { _previewStatus.Text = error.Message; } };
            buttons.Children.Add(_nextButton);
        }

        _autoPreviewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        _autoPreviewTimer.Tick += async (_, _) =>
        {
            _autoPreviewTimer.Stop();
            if (!_previewBusy && !_suppressAutoPreview && _autoPreviewCheck?.IsChecked == true && ShowInTaskbar && IsVisible)
                await PreviewForVerificationAsync(isAutoTriggered: true);
        };

        _previewCanvas.ImageSource = context.Image;
        _previewCanvas.SmartEdges = context.SmartEdges;
        _previewCanvas.SmartSnapEnabled = true;
        _previewCanvas.AllowHandleEditing = true;
        _previewCanvas.RegionDrawn += SetRegion;
        _previewCanvas.ArcDrawn3Pt += SetArcRegion3Pt;
        _previewCanvas.SmartLineSnapped += (_, snap) =>
        {
            _updating = true;
            _x1.Text = F3(snap.X1); _y1.Text = F3(snap.Y1); _x2.Text = F3(snap.X2); _y2.Text = F3(snap.Y2);
            _width.Text = F3(Math.Clamp(snap.SuggestedSearchWidth, 4.0, 24.0));
            if (snap.Polarity is "positive" or "negative") _transition.SelectedValue = snap.Polarity;
            _updating = false;
            _previewCanvas.DrawingTool = "select";
            SyncSlidersFromText();
            DraftChanged();
        };
        _previewCanvas.SmartCircleSnapped += snap => SetRegion("circle", snap.CenterX, snap.CenterY, snap.CenterX + snap.Radius, snap.CenterY);
        _previewCanvas.SmartArcSnapped += snap => SetArcRegion3Pt(snap.CenterX, snap.CenterY, snap.Radius, snap.StartAngleDegrees, snap.EndAngleDegrees);
        _previewCanvas.RegionEdited += OnPreviewRegionEdited;
        _previewCanvas.SearchWidthEdited += OnPreviewSearchWidthEdited;
        _previewCanvas.CircleRingEdited += OnPreviewCircleRingEdited;
        _previewCanvas.LineBoxEdited += OnPreviewLineBoxEdited;
        _previewCanvas.ArcAnglesEdited += OnPreviewArcAnglesEdited;
        _previewCanvas.ArcEdited3Pt += OnPreviewArcEdited3Pt;
        _previewCanvas.RightClickCancelRequested += () => { _previewCanvas.DrawingTool = "select"; _previewStatus.Text = "已右键取消画区。"; };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && (_previewCanvas.DrawingTool != "select" || _previewCanvas.PanMode))
            {
                _previewCanvas.DrawingTool = "select";
                _previewCanvas.PanMode = false;
                if (_panToggle is not null) _panToggle.IsChecked = false;
                _previewStatus.Text = "已取消画区与平移模式。";
                e.Handled = true;
            }
            else if (e.Key == Key.F5 && !_previewBusy)
            {
                e.Handled = true;
                _ = PreviewForVerificationAsync();
            }
        };
        Closing += (_, e) =>
        {
            _autoPreviewTimer?.Stop();
            if (_previewBusy) { e.Cancel = true; _previewStatus.Text = "正在完成本次预览，请稍候再关闭。"; }
        };
    }

    void AttachEditorBody(DockPanel root, UIElement editorHost, Border editorFrame)
    {
        _editorHost = editorHost;
        if (_previewContext is null) { root.Children.Add(editorFrame); return; }
        _previewLayout = new Grid();
        _previewLayout.ColumnDefinitions.Add(new() { Width = new GridLength(462) });
        _previewLayout.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(_previewLayout);
        editorFrame.Margin = new(0, 0, 8, 0);
        _previewLayout.Children.Add(editorFrame);

        var right = new Grid(); Grid.SetColumn(right, 1); _previewLayout.Children.Add(right);
        right.RowDefinitions.Add(new() { Height = GridLength.Auto });
        right.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        right.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _samplesRow = new RowDefinition { Height = new GridLength(0) };
        right.RowDefinitions.Add(_samplesRow);

        var headingBorder = new Border
        {
            Background = Hex("#F5F7FA"),
            BorderBrush = Hex("#B0B8C2"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 6)
        };
        var heading = new StackPanel();
        var topTools = new DockPanel { LastChildFill = false };

        _verdictPill.Child = _verdictPillText;
        var liveReadout = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        liveReadout.Children.Add(_verdictPill);
        liveReadout.Children.Add(_liveValueHeadline);
        topTools.Children.Add(liveReadout);

        var fit = new Button { Content = "适应画面", Padding = new Thickness(9, 3, 9, 3), FontSize = 11 };
        fit.Click += (_, _) => _previewCanvas.FitToView();
        DockPanel.SetDock(fit, Dock.Right); topTools.Children.Add(fit);

        _panToggle = new ToggleButton { Content = "平移", Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(0, 0, 4, 0), FontSize = 11, ToolTip = "平移画面（也可直接左键拖拽画布空白处或滚轮缩放）" };
        _panToggle.Checked += (_, _) => { _previewCanvas.DrawingTool = "select"; _previewCanvas.PanMode = true; };
        _panToggle.Unchecked += (_, _) => _previewCanvas.PanMode = false;
        DockPanel.SetDock(_panToggle, Dock.Right); topTools.Children.Add(_panToggle);

        _drawButton = new Button { Content = "在图上重画", Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(0, 0, 4, 0), FontSize = 11 };
        _drawButton.Click += (_, _) => BeginRegion();
        DockPanel.SetDock(_drawButton, Dock.Right); topTools.Children.Add(_drawButton);

        _autoPreviewCheck = new CheckBox
        {
            Content = "实时预览",
            IsChecked = true,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "勾选后修改参数或拖动检测框会自动刷新右侧测量结果"
        };
        DockPanel.SetDock(_autoPreviewCheck, Dock.Right); topTools.Children.Add(_autoPreviewCheck);

        var caliperCheck = new CheckBox
        {
            Content = "卡尺框",
            IsChecked = false,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "可选显示稀疏卡尺框分布（默认关闭以保持画面简洁）"
        };
        caliperCheck.Checked += (_, _) => _previewCanvas.ShowCaliperBoxes = true;
        caliperCheck.Unchecked += (_, _) => _previewCanvas.ShowCaliperBoxes = false;
        DockPanel.SetDock(caliperCheck, Dock.Right); topTools.Children.Add(caliperCheck);

        heading.Children.Add(topTools);
        heading.Children.Add(_previewStatus);
        headingBorder.Child = heading;
        right.Children.Add(headingBorder);

        var canvasBorder = new Border
        {
            Background = Hex("#0B0D10"),
            BorderBrush = Hex("#8F98A4"),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = _previewCanvas
        };
        Grid.SetRow(canvasBorder, 1); right.Children.Add(canvasBorder);
        Grid.SetRow(_previewSummary, 2); right.Children.Add(_previewSummary);
        Grid.SetRow(_previewSamples, 3); right.Children.Add(_previewSamples);
        _previewSamples.RowStyle = MeasurementDetailsWindow.SampleRowStyle();
    }

    void InitializeDraftTracking(UIElement host)
    {
        if (_previewContext is null) return;
        host.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => DraftChanged()));
        host.AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler((_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, _tabs)) return;
            DraftChanged();
        }));
        host.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, e) => { if (e.OriginalSource is CheckBox) DraftChanged(); }));
        host.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((_, e) => { if (e.OriginalSource is CheckBox) DraftChanged(); }));
        _saveButton!.Content = "确定";
        UpdatePreviewControls();
        ShowCurrentDraftOverlay();
    }

    void OnPreviewLoaded()
    {
        if (_previewContext is null || !ShowInTaskbar || _previewBusy) return;
        _ = PreviewForVerificationAsync(isAutoTriggered: true);
    }

    async Task FillNominalFromMeasuredAsync()
    {
        var cur = LastPreviewRun?.Items.FirstOrDefault(r => r.ItemId == Item.Id);
        if (cur?.Value is not double && _previewContext is not null && !_previewBusy)
        {
            await PreviewForVerificationAsync();
            cur = LastPreviewRun?.Items.FirstOrDefault(r => r.ItemId == Item.Id);
        }
        if (cur?.Value is not double val || !double.IsFinite(val))
        {
            _previewStatus.Text = "当前尚未测出有效数值，无法自动填入设计值。";
            return;
        }
        _updating = true;
        _nominal.Text = F6(val);
        if (_evaluate.IsEnabled) _evaluate.IsChecked = true;
        UpdateToleranceSidesEnabled();
        _updating = false;
        DraftChanged();
    }

    void ShowCurrentDraftOverlay()
    {
        if (_previewContext is null || _kind.SelectedValue is not MeasurementKind kind || !MeasurementCatalog.IsDirect(kind)) { _previewCanvas.Overlays = []; _previewCanvas.SelectedId = ""; return; }
        var sw = double.TryParse(_width.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedSw) ? Math.Clamp(parsedSw, 2, 200) : 10.0;
        var pol = _transition.SelectedValue as string ?? "all";
        var circular = kind is MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.CircularPitch or MeasurementKind.PeakCircle;
        if (circular)
        {
            if (double.TryParse(_cx.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var cx) &&
                double.TryParse(_cy.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var cy) &&
                double.TryParse(_radius.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var rad) && rad >= 3)
            {
                var isSectorArc = kind == MeasurementKind.Arc || (kind == MeasurementKind.CircularPitch && _circularFullCircle.IsChecked != true);
                double? sa = isSectorArc && double.TryParse(_start.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : null;
                double? ea = isSectorArc && double.TryParse(_end.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var e) ? e : null;
                var ovKind = kind == MeasurementKind.Arc ? "arc" : kind == MeasurementKind.CircularPitch ? "circular-pitch" : "circle";
                _previewCanvas.Overlays = [new("draft", ovKind, cx, cy, cx + rad, cy, "当前区域（可拖句柄/粉框微调）", "", null, sa, ea, SearchWidth: sw, EdgeTransition: pol, RoiArcStart: sa, RoiArcEnd: ea, CanEditRoi: true)];
                _previewCanvas.SelectedId = "draft";
                return;
            }
        }
        else if (double.TryParse(_x1.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var x1) &&
                 double.TryParse(_y1.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var y1) &&
                 double.TryParse(_x2.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var x2) &&
                 double.TryParse(_y2.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var y2) &&
                 ((kind == MeasurementKind.Point && _manualMode.IsChecked == true) ||
                  Math.Sqrt(Math.Pow(x2 - x1, 2) + Math.Pow(y2 - y1, 2)) >= 4))
        {
            var isRect = MeasurementCatalog.IsRectDirect(kind);
            var ovKind = isRect ? "rectangle" : kind == MeasurementKind.Point ? "point" : kind == MeasurementKind.LinearPitch ? "sample-path" : "line";
            var isRefGauge = kind == MeasurementKind.GaugeLine && !string.IsNullOrWhiteSpace((_a.SelectedItem as MeasurementItem)?.Id);
            var effSw = (_manualMode.IsChecked == true || (kind == MeasurementKind.GaugeLine && (_mode.SelectedValue as string) != "width")) ? 0 : sw;
            _previewCanvas.Overlays = [new("draft", ovKind, x1, y1, x2, y2, "当前区域（可拖句柄/粉框微调）", "", SearchWidth: effSw, EdgeTransition: pol, IsRectRoi: isRect, CanEditRoi: !isRefGauge)];
            _previewCanvas.SelectedId = "draft";
            return;
        }
        _previewCanvas.Overlays = [];
        _previewCanvas.SelectedId = "";
    }

    void DraftChanged()
    {
        if (_updating || _previewBusy || _previewContext is null) return;
        UpdateEdgeDigest();
        if (!ShowInTaskbar || _autoPreviewCheck?.IsChecked != true)
        {
            LastPreviewRun = null;
            SetSamplesVisible(false);
            _previewSamples.ItemsSource = null;
            _previewSummary.Text = "";
            SetVerdictBadge("已修改", "#E0F2FE", "#0369A1");
            _liveValueHeadline.Text = "";
            _previewStatus.Foreground = Hex("#475569");
            _previewStatus.Text = "参数已更改，点击「立即刷新 (F5)」更新测量结果。";
            UpdatePreviewControls();
            ShowCurrentDraftOverlay();
            return;
        }
        UpdatePreviewControls();
        ShowCurrentDraftOverlay();
        if (!_suppressAutoPreview && _autoPreviewTimer is not null)
        {
            _autoPreviewTimer.Stop();
            _autoPreviewTimer.Start();
        }
    }

    void SetVerdictBadge(string text, string bgHex, string fgHex)
    {
        _verdictPillText.Text = text;
        _verdictPill.Background = Hex(bgHex);
        _verdictPillText.Foreground = Hex(fgHex);
    }

    void SetSamplesVisible(bool hasSamples)
    {
        _previewSamples.Visibility = hasSamples ? Visibility.Visible : Visibility.Collapsed;
        if (_samplesRow is not null)
            _samplesRow.Height = hasSamples ? new GridLength(155) : new GridLength(0);
    }

    void UpdatePreviewControls()
    {
        if (_drawButton is not null) _drawButton.IsEnabled = !_previewBusy && _kind.SelectedValue is MeasurementKind kind && MeasurementCatalog.IsDirect(kind);
        UpdatePitchVisibility();
    }

    void SetPreviewBusy(bool value)
    {
        _previewBusy = value;
        if (_editorHost is not null) _editorHost.IsEnabled = !value;
        foreach (var button in new[] { _applyButton, _nextButton, _saveButton, _cancelButton }) if (button is not null) button.IsEnabled = !value;
        UpdatePreviewControls();
    }

    internal Task PreviewForVerificationAsync() => PreviewForVerificationAsync(isAutoTriggered: false);

    private async Task PreviewForVerificationAsync(bool isAutoTriggered)
    {
        if (_previewContext is null) throw new InvalidOperationException("此窗口没有图像预览来源。");
        if (_previewBusy) return;
        _autoPreviewTimer?.Stop();
        if (!isAutoTriggered)
        {
            LastPreviewRun = null;
            _previewCanvas.Overlays = [];
            _previewSamples.ItemsSource = null;
            _previewSummary.Text = "";
        }
        try
        {
            var draft = Clone(ApplyDraftForVerification());
            SetPreviewBusy(true);
            _previewCanvas.DrawingTool = "select";
            _previewStatus.Text = "正在计算当前参数预览…";
            _previewStatus.Foreground = Hex("#475569");

            var run = await _previewContext.Evaluate(draft);
            LastPreviewRun = run;
            var item = run.Items.FirstOrDefault(result => result.ItemId == draft.Id) ?? throw new InvalidOperationException("算法没有返回当前工具的结果。");

            if (item.Verdict == "OK")
                SetVerdictBadge(item.IsWarning ? "警告 OK" : "OK", item.IsWarning ? "#FEF3C7" : "#DCFCE7", item.IsWarning ? "#92400E" : "#15803D");
            else if (item.Verdict == "NG")
                SetVerdictBadge("NG", "#FEE2E2", "#B91C1C");
            else
                SetVerdictBadge(item.Verdict, "#FEF3C7", "#B45309");

            _liveValueHeadline.Text = item.Value is double v && double.IsFinite(v) ? $"{v:0.####} {item.Unit}" : "";
            var rawMsg = item.Message?.Trim() ?? "";
            if (string.IsNullOrEmpty(rawMsg) || string.Equals(rawMsg, item.Verdict, StringComparison.OrdinalIgnoreCase))
            {
                _previewStatus.Text = item.Verdict == "OK"
                    ? (item.LowerLimit is double lo && item.UpperLimit is double hi
                        ? $"实测在公差范围内（允许 {lo:0.####} ～ {hi:0.####} {item.Unit}）"
                        : item.LowerLimit is double loOnly
                            ? $"实测在公差范围内（下限 ≥ {loOnly:0.####} {item.Unit}）"
                            : item.UpperLimit is double hiOnly
                                ? $"实测在公差范围内（上限 ≤ {hiOnly:0.####} {item.Unit}）"
                                : "边缘识别稳定，测量正常（未启用公差判定）")
                    : item.Verdict;
            }
            else
            {
                _previewStatus.Text = rawMsg;
            }
            _previewStatus.Foreground = item.Verdict == "OK" ? Hex("#166534") : item.Verdict == "NG" ? Hex("#B91C1C") : Hex("#9A5B00");

            if (item.Geometry.Count > 0)
            {
                var isDirect = MeasurementCatalog.IsDirect(draft.Kind);
                var pCirc = draft.Kind is MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.CircularPitch or MeasurementKind.PeakCircle;
                var isRect = MeasurementCatalog.IsRectDirect(draft.Kind);
                var pr = draft.Roi;
                var maskRects = draft.Masks.Count > 0
                    ? draft.Masks.Select(m => new Rect(new Point(Math.Min(m.X1, m.X2), Math.Min(m.Y1, m.Y2)), new Point(Math.Max(m.X1, m.X2), Math.Max(m.Y1, m.Y2)))).ToList()
                    : null;
                var isRefGauge = draft.Kind == MeasurementKind.GaugeLine && !string.IsNullOrWhiteSpace(draft.ReferenceA);
                var canEditPreviewRoi = isDirect && !isRefGauge;
                var hasSectorArc = draft.Kind == MeasurementKind.Arc || (draft.Kind == MeasurementKind.CircularPitch && !draft.CircularFullCircle);
                var ov = MeasurementDetailsWindow.OverlayForResult(item) with
                {
                    Id = "draft",
                    SearchWidth = isDirect && !draft.ManualMeasurement && !(draft.Kind == MeasurementKind.GaugeLine && draft.ValueMode != "width") ? pr.SearchWidth : 0,
                    EdgeTransition = draft.EdgeTransition,
                    RoiX1 = canEditPreviewRoi ? (pCirc ? pr.CenterX : pr.X1) : null,
                    RoiY1 = canEditPreviewRoi ? (pCirc ? pr.CenterY : pr.Y1) : null,
                    RoiX2 = canEditPreviewRoi ? (pCirc ? pr.CenterX + pr.Radius : pr.X2) : null,
                    RoiY2 = canEditPreviewRoi ? (pCirc ? pr.CenterY : pr.Y2) : null,
                    RoiArcStart = hasSectorArc ? pr.StartAngleDegrees : null,
                    RoiArcEnd = hasSectorArc ? pr.EndAngleDegrees : null,
                    IsRectRoi = isRect,
                    RejectedPoints = item.RejectedEdgePoints.Count > 0 ? item.RejectedEdgePoints.Select(p => new Point(p.X, p.Y)).ToList() : null,
                    MaskRects = maskRects,
                    BurrPoints = item.BurrPoints.Count > 0 ? item.BurrPoints.Select(p => new Point(p.X, p.Y)).ToList() : null,
                    CanEditRoi = canEditPreviewRoi,
                    CaliperBoxes = item.CaliperBoxes.Count > 0 ? item.CaliperBoxes.Select(box => (IReadOnlyList<Point>)box.Select(p => new Point(p.X, p.Y)).ToList()).ToList() : null
                };
                _previewCanvas.Overlays = [ov];
                _previewCanvas.SelectedId = "draft";
            }
            else if (MeasurementCatalog.IsDirect(draft.Kind))
            {
                ShowCurrentDraftOverlay();
            }
            else
            {
                _previewCanvas.Overlays = [];
                _previewCanvas.SelectedId = "";
            }

            var evalLine = string.IsNullOrWhiteSpace(item.EvaluationMethod) ? "" : "评定方法：" + item.EvaluationMethod + "\n";
            var pitchExtra = (item.CumulativeError is double ce ? $"  ·  总累积 Fp {ce:0.####}" : "") + (item.MissingToothCount > 0 ? $"  ·  缺齿 {item.MissingToothCount} 处" : "");
            _previewSummary.Text = evalLine + (item.Samples.Count > 0
                ? $"测量段数 {item.Samples.Count}  ·  均值 {item.Samples.Average():0.######} {item.Unit}  ·  最小 {item.Samples.Min():0.######} {item.Unit}  ·  最大 {item.Samples.Max():0.######} {item.Unit}  ·  NG {item.SampleResults.Count(sample => sample.Verdict == "NG")} 段{pitchExtra}"
                : item.Value is double mv ? $"实测值：{mv:0.######} {item.Unit}  ·  有效边缘点 {item.EdgePoints.Count} 个" : "当前工具无标量数值输出。");

            var sampleRows = item.SampleResults.Select(sample => new { 段 = sample.Index, 测量值 = sample.Value.ToString("0.######"), 单位 = item.Unit, 判定 = sample.Verdict }).ToList();
            _previewSamples.ItemsSource = sampleRows;
            SetSamplesVisible(sampleRows.Count > 0);

            // Refresh embedded live edge-strength waveform chart if applicable
            if (_previewContext.SampleEdgeProfile is not null && !draft.ManualMeasurement &&
                draft.Kind is MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc)
            {
                try { _edgeChart.Profile = await _previewContext.SampleEdgeProfile(draft); }
                catch { _edgeChart.Profile = null; }
            }
            else
            {
                _edgeChart.Profile = null;
            }
        }
        catch (Exception error)
        {
            if (!isAutoTriggered)
            {
                LastPreviewRun = null;
                _previewCanvas.Overlays = [];
                _previewSamples.ItemsSource = null;
                SetSamplesVisible(false);
            }
            SetVerdictBadge("参数待修正", "#FEE2E2", "#B91C1C");
            _liveValueHeadline.Text = "";
            _previewStatus.Foreground = Hex("#B91C1C");
            _previewStatus.Text = "预览未完成：" + error.Message;
        }
        finally { SetPreviewBusy(false); }
    }

    internal void CommitNextForVerification()
    {
        if (_previewBusy) throw new InvalidOperationException("请等待本次预览完成。");
        if (_editing || _previewContext is null) throw new InvalidOperationException("下一步仅用于连续新建同一种工具。");
        var submitted = Clone(ApplyDraftForVerification()); _previewContext.CommitNext(submitted); PendingNextCount++;
        var next = Clone(submitted); next.Id = Guid.NewGuid().ToString("N"); next.Name = submitted.Name + " · 下一项"; SetDraftForVerification(next); _previewStatus.Text = "上一项已提交；当前为同工具的新草稿，可重新画区域后应用。";
    }

    internal void SetDraftForVerification(MeasurementItem draft)
    {
        if (_previewBusy) throw new InvalidOperationException("请等待本次预览完成。");
        _suppressAutoPreview = true;
        _updating = true;
        Item = Clone(draft);
        _displayedKind = null;
        FillDraftFields(Item);
        _kind.SelectedValue = Item.Kind;
        _updating = false;
        KindChanged();
        _suppressAutoPreview = false;
        DraftChanged();
    }

    void BeginRegion()
    {
        if (_previewBusy || _kind.SelectedValue is not MeasurementKind kind || !MeasurementCatalog.IsDirect(kind)) return;
        if (_panToggle is not null) _panToggle.IsChecked = false;
        _previewCanvas.PanMode = false;
        _previewCanvas.SmartSnapEnabled = _manualMode.IsChecked != true;
        var isSectorCircularPitch = kind == MeasurementKind.CircularPitch && _circularFullCircle.IsChecked != true;
        _previewCanvas.DrawingTool = MeasurementCatalog.IsRectDirect(kind) ? "rectangle"
            : kind == MeasurementKind.Point && _manualMode.IsChecked == true ? "point"
            : kind == MeasurementKind.Arc || isSectorCircularPitch ? "arc"
            : kind is MeasurementKind.Circle or MeasurementKind.CircularPitch or MeasurementKind.PeakCircle ? "circle"
            : "line";
        _previewStatus.Text = MeasurementCatalog.IsRectDirect(kind)
            ? "在参考图上按住左键拖出矩形检测框（右键/Esc 取消）；画完后可拖四角微调。"
            : kind == MeasurementKind.Point && _manualMode.IsChecked == true
                ? "在参考图上单击目标位置放置手动测量点（右键/Esc 取消）。"
                : kind == MeasurementKind.Arc || isSectorCircularPitch
                ? "在参考图上依次点 3 点定弧（起点→中点→终点）或从圆心拖到边界（右键/Esc 取消）。"
                : kind is MeasurementKind.Circle or MeasurementKind.CircularPitch or MeasurementKind.PeakCircle
                    ? "在参考图上点 3 点定圆，或从圆心拖到圆周（右键/Esc 取消）；画完后可直接拖句柄/粉框微调。"
                    : "在参考图上 2 点画线或拖出扫描起点与终点（右键/Esc 取消）；画完后可直接拖句柄/粉框微调。";
    }

    void SetRegion(string kind, double x1, double y1, double x2, double y2)
    {
        _previewCanvas.DrawingTool = "select";
        _updating = true;
        if (kind is "circle" or "arc")
        {
            _cx.Text = F3(x1); _cy.Text = F3(y1); _radius.Text = F3(Math.Sqrt(Math.Pow(x2 - x1, 2) + Math.Pow(y2 - y1, 2)));
            if (kind == "arc")
            {
                var mid = Math.Atan2(y1 - y2, x2 - x1) * 180.0 / Math.PI;
                _start.Text = F3(Math.Round(mid - 45, 1)); _end.Text = F3(Math.Round(mid + 45, 1));
            }
        }
        else if (kind == "rectangle")
        {
            _x1.Text = F3(Math.Min(x1, x2)); _y1.Text = F3(Math.Min(y1, y2));
            _x2.Text = F3(Math.Max(x1, x2)); _y2.Text = F3(Math.Max(y1, y2));
        }
        else { _x1.Text = F3(x1); _y1.Text = F3(y1); _x2.Text = F3(x2); _y2.Text = F3(y2); }
        _updating = false;
        DraftChanged();
    }

    void SetArcRegion3Pt(double cx, double cy, double r, double startDeg, double endDeg)
    {
        _previewCanvas.DrawingTool = "select";
        _updating = true;
        _cx.Text = F3(cx); _cy.Text = F3(cy); _radius.Text = F3(r);
        _start.Text = F3(Math.Round(startDeg, 1)); _end.Text = F3(Math.Round(endDeg, 1));
        _updating = false;
        DraftChanged();
    }

    void OnPreviewRegionEdited(string id, string kind, double x1, double y1, double x2, double y2)
    {
        if (_previewBusy) return;
        _updating = true;
        if (kind is "circle" or "arc" or "circular-pitch")
        {
            _cx.Text = F3(x1); _cy.Text = F3(y1);
            _radius.Text = F3(Math.Max(4, Math.Sqrt(Math.Pow(x2 - x1, 2) + Math.Pow(y2 - y1, 2))));
        }
        else if (kind == "rectangle" || (_kind.SelectedValue is MeasurementKind mk && MeasurementCatalog.IsRectDirect(mk)))
        {
            _x1.Text = F3(Math.Min(x1, x2)); _y1.Text = F3(Math.Min(y1, y2));
            _x2.Text = F3(Math.Max(x1, x2)); _y2.Text = F3(Math.Max(y1, y2));
        }
        else
        {
            _x1.Text = F3(x1); _y1.Text = F3(y1); _x2.Text = F3(x2); _y2.Text = F3(y2);
        }
        _updating = false;
        DraftChanged();
    }

    void OnPreviewSearchWidthEdited(string id, double newWidth)
    {
        if (_previewBusy) return;
        _updating = true;
        _width.Text = F3(Math.Clamp(newWidth, 2, 200));
        SyncSlidersFromText();
        _updating = false;
        DraftChanged();
    }

    void OnPreviewCircleRingEdited(string id, double newRadius, double newSearchWidth)
    {
        if (_previewBusy) return;
        _updating = true;
        _radius.Text = F3(Math.Max(4, newRadius));
        _width.Text = F3(Math.Clamp(newSearchWidth, 2, 200));
        SyncSlidersFromText();
        _updating = false;
        DraftChanged();
    }

    void OnPreviewLineBoxEdited(string id, double x1, double y1, double x2, double y2, double newSearchWidth)
    {
        if (_previewBusy) return;
        _updating = true;
        _x1.Text = F3(x1); _y1.Text = F3(y1);
        _x2.Text = F3(x2); _y2.Text = F3(y2);
        _width.Text = F3(Math.Clamp(newSearchWidth, 2, 200));
        SyncSlidersFromText();
        _updating = false;
        DraftChanged();
    }

    void OnPreviewArcAnglesEdited(string id, double startDeg, double endDeg)
    {
        if (_previewBusy) return;
        _updating = true;
        _start.Text = F3(startDeg); _end.Text = F3(endDeg);
        _updating = false;
        DraftChanged();
    }

    void OnPreviewArcEdited3Pt(string id, double cx, double cy, double r, double startDeg, double endDeg)
    {
        if (_previewBusy || r < 4 || endDeg <= startDeg || endDeg - startDeg > 360) return;
        SetArcRegion3Pt(cx, cy, r, startDeg, endDeg);
    }

    internal void SetRegionForVerification(string kind, double x1, double y1, double x2, double y2) => SetRegion(kind, x1, y1, x2, y2);
}
