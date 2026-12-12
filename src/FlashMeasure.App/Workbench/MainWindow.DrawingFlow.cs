using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using FlashMeasure.Core;
using FlashMeasure.App.Controls;

namespace FlashMeasure.App;

public partial class MainWindow
{
    /// <summary>
    /// Allocates clean sequential 1, 2, 3... names for visible user measurement items (never counting hidden auto-helpers).
    /// Respects the active UI language so newly created items in EN/JA mode receive native labels instead of hardcoded Chinese.
    /// </summary>
    internal string NextUserItemName(string prefix)
    {
        var locPrefix = UiStrings.IsDefaultLanguage
            ? prefix
            : FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(prefix);
        var sep = UiStrings.IsEnglish && !string.IsNullOrEmpty(locPrefix) && !locPrefix.EndsWith(' ') ? " " : "";
        var seq = _program.Items.Count(i => i.IsAutoHelper != true && !(i.IsAutoHelper is null && i.HideLabel && !i.EvaluateTolerance)) + 1;
        while (_program.Items.Any(i => string.Equals(i.Name, locPrefix + sep + seq, StringComparison.Ordinal)))
            seq++;
        return locPrefix + sep + seq;
    }

    /// <summary>
    /// Allocates internal names for auto-created helper geometries so they never steal user measurement sequence numbers.
    /// </summary>
    internal string NextHelperItemName(string kindLabel)
    {
        string FormatHelper(int n)
        {
            if (UiStrings.IsDefaultLanguage) return $"辅助{kindLabel}_{n}";
            var locKind = FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(kindLabel);
            return UiStrings.IsEnglish ? $"Ref {locKind} {n}" : $"補助{locKind}_{n}";
        }
        var seq = _program.Items.Count(i => i.IsAutoHelper == true) + 1;
        while (_program.Items.Any(i => string.Equals(i.Name, FormatHelper(seq), StringComparison.Ordinal)))
            seq++;
        return FormatHelper(seq);
    }

    async void OnCanvasRegionEdited(string id, string kind, double x1, double y1, double x2, double y2)
    {
        if (_busy || _production || _imagePath.Length == 0) return;
        if (_program.ReferenceImagePath.Length > 0 && !Path.GetFullPath(_imagePath).Equals(Path.GetFullPath(_program.ReferenceImagePath), StringComparison.OrdinalIgnoreCase))
        {
            Status("只能在参考图像上拖拽调整 ROI 句柄。");
            return;
        }
        if (id == "template")
        {
            var newRoi = new MeasurementRoi { X1 = Math.Min(x1, x2), Y1 = Math.Min(y1, y2), X2 = Math.Max(x1, x2), Y2 = Math.Max(y1, y2), SearchWidth = _program.Template.Roi.SearchWidth };
            await Guard(async () =>
            {
                CaptureUndo();
                await _engine.TrainTemplateAsync(_program, _imagePath, newRoi);
                Changed("已通过句柄拖拽调整定位模板并重新训练。");
            });
            return;
        }
        var item = _program.Items.FirstOrDefault(i => i.Id == id);
        if (item is null || !MeasurementCatalog.IsDirect(item.Kind)) return;
        CaptureUndo();
        if (item.Kind is MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.CircularPitch or MeasurementKind.PeakCircle)
        {
            item.Roi.CenterX = x1;
            item.Roi.CenterY = y1;
            item.Roi.Radius = Math.Max(4, Math.Sqrt(Math.Pow(x2 - x1, 2) + Math.Pow(y2 - y1, 2)));
        }
        else if (item.Kind == MeasurementKind.Point)
        {
            if (item.ManualMeasurement)
            {
                item.Roi.X1 = x1; item.Roi.Y1 = y1; item.Roi.X2 = x1; item.Roi.Y2 = y1;
            }
            else
            {
                item.Roi.X1 = x1; item.Roi.Y1 = y1; item.Roi.X2 = x2; item.Roi.Y2 = y2;
            }
        }
        else if (MeasurementCatalog.IsRectDirect(item.Kind))
        {
            item.Roi.X1 = Math.Min(x1, x2); item.Roi.Y1 = Math.Min(y1, y2);
            item.Roi.X2 = Math.Max(x1, x2); item.Roi.Y2 = Math.Max(y1, y2);
        }
        else
        {
            item.Roi.X1 = x1; item.Roi.Y1 = y1; item.Roi.X2 = x2; item.Roi.Y2 = y2;
        }
        Changed($"已通过画布句柄微调「{item.Name}」测量区域，请重新试测。");
        SelectItem(item.Id);
        await AutoMeasureIfSingleAsync();
    }

    async void OnCanvasSearchWidthEdited(string id, double newWidth)
    {
        if (_busy || _production || _imagePath.Length == 0) return;
        if (_program.ReferenceImagePath.Length > 0 && !Path.GetFullPath(_imagePath).Equals(Path.GetFullPath(_program.ReferenceImagePath), StringComparison.OrdinalIgnoreCase))
        {
            Status("只能在参考图像上拖拽调整搜索半宽。");
            return;
        }
        var item = _program.Items.FirstOrDefault(i => i.Id == id);
        if (item is null || !MeasurementCatalog.IsDirect(item.Kind)) return;
        CaptureUndo();
        item.Roi.SearchWidth = Math.Clamp(newWidth, 2, 200);
        if (Selected?.Id == item.Id) WidthBox.Text = Fmt(item.Roi.SearchWidth);
        Changed($"已将「{item.Name}」搜索半宽调整为 {item.Roi.SearchWidth:0.0} px。");
        SelectItem(item.Id);
        await AutoMeasureIfSingleAsync();
    }

    async void OnCanvasCircleRingEdited(string id, double newRadius, double newSearchWidth)
    {
        if (_busy || _production || _imagePath.Length == 0) return;
        if (_program.ReferenceImagePath.Length > 0 && !Path.GetFullPath(_imagePath).Equals(Path.GetFullPath(_program.ReferenceImagePath), StringComparison.OrdinalIgnoreCase))
        {
            Status("只能在参考图像上拖拽调整圆环检测边界。");
            return;
        }
        var item = _program.Items.FirstOrDefault(i => i.Id == id);
        if (item is null || item.Kind is not (MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.CircularPitch or MeasurementKind.PeakCircle)) return;
        CaptureUndo();
        item.Roi.Radius = Math.Max(4, newRadius);
        item.Roi.SearchWidth = Math.Clamp(newSearchWidth, 2, 200);
        if (Selected?.Id == item.Id)
        {
            WidthBox.Text = Fmt(item.Roi.SearchWidth);
            if (QuickWidthBox is not null) QuickWidthBox.Text = Fmt(item.Roi.SearchWidth);
        }
        var rIn = Math.Max(0, item.Roi.Radius - item.Roi.SearchWidth);
        var rOut = item.Roi.Radius + item.Roi.SearchWidth;
        Changed($"已调整「{item.Name}」搜索环（内 R {rIn:0.0} ～ 外 R {rOut:0.0} px）。");
        SelectItem(item.Id);
        await AutoMeasureIfSingleAsync();
    }

    async void OnCanvasLineBoxEdited(string id, double x1, double y1, double x2, double y2, double newSearchWidth)
    {
        if (_busy || _production || _imagePath.Length == 0) return;
        if (_program.ReferenceImagePath.Length > 0 && !Path.GetFullPath(_imagePath).Equals(Path.GetFullPath(_program.ReferenceImagePath), StringComparison.OrdinalIgnoreCase))
        {
            Status("只能在参考图像上拖拽调整搜索框边界。");
            return;
        }
        var item = _program.Items.FirstOrDefault(i => i.Id == id);
        if (item is null || !MeasurementCatalog.IsDirect(item.Kind)) return;
        CaptureUndo();
        item.Roi.X1 = x1;
        item.Roi.Y1 = y1;
        item.Roi.X2 = x2;
        item.Roi.Y2 = y2;
        item.Roi.SearchWidth = Math.Clamp(newSearchWidth, 2, 200);
        if (Selected?.Id == item.Id)
        {
            WidthBox.Text = Fmt(item.Roi.SearchWidth);
            if (QuickWidthBox is not null) QuickWidthBox.Text = Fmt(item.Roi.SearchWidth);
        }
        Changed($"已调整「{item.Name}」搜索框（总宽 {item.Roi.SearchWidth * 2:0.0} px · 半宽 ±{item.Roi.SearchWidth:0.0} px）。");
        SelectItem(item.Id);
        await AutoMeasureIfSingleAsync();
    }

    async void OnCanvasArcEdited3Pt(string id, double cx, double cy, double radius, double startDeg, double endDeg)
    {
        if (_busy || _production || _imagePath.Length == 0) return;
        if (_program.ReferenceImagePath.Length > 0 && !Path.GetFullPath(_imagePath).Equals(Path.GetFullPath(_program.ReferenceImagePath), StringComparison.OrdinalIgnoreCase))
        {
            Status("只能在参考图像上拖拽调整圆弧检测区域。");
            return;
        }
        var item = _program.Items.FirstOrDefault(i => i.Id == id);
        if (item is null || item.Kind is not (MeasurementKind.Arc or MeasurementKind.CircularPitch)) return;
        if (radius < 4 || endDeg <= startDeg || endDeg - startDeg > 360) return;
        CaptureUndo();
        item.Roi.CenterX = cx;
        item.Roi.CenterY = cy;
        item.Roi.Radius = radius;
        item.Roi.StartAngleDegrees = startDeg;
        item.Roi.EndAngleDegrees = endDeg;
        Changed($"已通过 3 点控制柄调整「{item.Name}」圆弧检测区域（R {radius:0.0} px · {startDeg:0.0}°～{endDeg:0.0}°）。");
        SelectItem(item.Id);
        await AutoMeasureIfSingleAsync();
    }

    async void OnCanvasArcAnglesEdited(string id, double startDeg, double endDeg)
    {
        if (_busy || _production || _imagePath.Length == 0) return;
        if (_program.ReferenceImagePath.Length > 0 && !Path.GetFullPath(_imagePath).Equals(Path.GetFullPath(_program.ReferenceImagePath), StringComparison.OrdinalIgnoreCase))
        {
            Status("只能在参考图像上拖拽调整圆弧角范围。");
            return;
        }
        var item = _program.Items.FirstOrDefault(i => i.Id == id);
        if (item is null || item.Kind is not (MeasurementKind.Arc or MeasurementKind.CircularPitch)) return;
        if (endDeg <= startDeg || endDeg - startDeg > 360) return;
        CaptureUndo();
        item.Roi.StartAngleDegrees = startDeg;
        item.Roi.EndAngleDegrees = endDeg;
        Changed($"已将「{item.Name}」圆弧角范围调整为 {startDeg:0.0}° ～ {endDeg:0.0}°。");
        SelectItem(item.Id);
        await AutoMeasureIfSingleAsync();
    }

    void OnCanvasLabelMoved(string id, double? ox, double? oy)
    {
        var cleanId = id;
        var colon = cleanId.IndexOf(':');
        if (colon > 0 && cleanId.StartsWith("wp", StringComparison.Ordinal)) cleanId = cleanId[(colon + 1)..];
        var item = _program.Items.FirstOrDefault(i => i.Id == cleanId);
        if (item is null) return;
        if (!_production) CaptureUndo();
        item.LabelOffsetX = ox;
        item.LabelOffsetY = oy;
        if (!_production && !_singleMode) _dirty = true;
        RefreshOverlays();
        Status(ox.HasValue ? $"已移动「{item.Name}」标注框（双击标注框可恢复自动排布）。" : $"已重置「{item.Name}」标注框位置。");
    }

    void OnCanvasDimensionOffsetEdited(string id, double? offset)
    {
        var cleanId = id;
        var colon = cleanId.IndexOf(':');
        if (colon > 0 && cleanId.StartsWith("wp", StringComparison.Ordinal)) cleanId = cleanId[(colon + 1)..];
        var item = _program.Items.FirstOrDefault(i => i.Id == cleanId);
        if (item is null) return;
        if (!_production) CaptureUndo();
        item.DimensionOffset = offset;
        if (!_production && !_singleMode) _dirty = true;
        RefreshOverlays();
        Status(offset.HasValue ? $"已外移「{item.Name}」尺寸线 {offset.Value:+0.#;-0.#;0} px（双击尺寸线可复位）。" : $"已复位「{item.Name}」尺寸线位置。");
    }

    void ResetLabels_Click(object sender, RoutedEventArgs e)
    {
        var any = false;
        foreach (var item in _program.Items)
        {
            if (item.LabelOffsetX is not null || item.LabelOffsetY is not null || item.DimensionOffset is not null)
            {
                item.LabelOffsetX = null;
                item.LabelOffsetY = null;
                item.DimensionOffset = null;
                any = true;
            }
        }
        if (any)
        {
            if (!_production && !_singleMode) _dirty = true;
            RefreshOverlays();
            Status("已重置所有标注框为自动排布位置。");
        }
        else Status("当前所有标注框均为默认排布位置。");
    }

    async void OnCanvasArcDrawn3Pt(double cx, double cy, double r, double startDeg, double endDeg)
    {
        if (_busy || _production || _imagePath.Length == 0) return;
        if (_program.ReferenceImagePath.Length == 0) _program.ReferenceImagePath = _imagePath;
        if (!Path.GetFullPath(_imagePath).Equals(Path.GetFullPath(_program.ReferenceImagePath), StringComparison.OrdinalIgnoreCase))
        {
            ClearActiveTool();
            UiDialog.Show(this, "请在参考图像上添加测量区域。", "建立区域");
            return;
        }
        var sw = Math.Round(Math.Clamp(r * 0.16, 6, 18), 1);
        var roi = new MeasurementRoi
        {
            CenterX = cx, CenterY = cy, Radius = r, SearchWidth = sw,
            StartAngleDegrees = Math.Round(startDeg, 1),
            EndAngleDegrees = Math.Round(endDeg, 1)
        };
        if (_redrawId is { } redraw && _program.Items.FirstOrDefault(i => i.Id == redraw) is { } existing)
        {
            if (r < (existing.Kind == MeasurementKind.CircularPitch ? 6 : 4))
            {
                Status("圆弧半径过小，请重新点 3 点定弧。");
                return;
            }
            roi.SearchWidth = existing.Roi.SearchWidth;
            CaptureUndo();
            existing.Roi = roi;
            ClearActiveTool();
            Changed($"已通过 3 点重画「{existing.Name}」圆弧区域。");
            SelectItem(existing.Id);
            await AutoMeasureAfterInteractiveEditAsync();
            return;
        }
        CaptureUndo();
        var manualArc = IsManualMeasureOn;
        var added = new MeasurementItem
        {
            Name = NextUserItemName(manualArc ? "手动圆弧" : "圆弧半径"),
            Kind = MeasurementKind.Arc,
            ManualMeasurement = manualArc,
            Roi = roi,
            EvaluateTolerance = false,
            Nominal = 0,
            LowerTolerance = -3,
            UpperTolerance = 3
        };
        _program.Items.Add(added);
        if (_guidedFlow is not null)
        {
            RefreshProgram(added.Id);
            await AdvanceGuidedFlowAsync(added, wasAutoCreated: true);
            return;
        }
        if (KeepToolToggle?.IsChecked != true) ClearActiveTool();
        Changed($"已通过 3 点创建圆弧「{added.Name}」（R≈{r:0.0} px，{startDeg:0.0}°～{endDeg:0.0}°）。");
        SelectItem(added.Id);
        await AutoMeasureAfterInteractiveEditAsync();
    }

    void OnCanvasOverlayDoubleClicked(string id)
    {
        if (_busy || string.IsNullOrEmpty(id)) return;
        var cleanId = id;
        int? wpIdx = null;
        var colon = cleanId.IndexOf(':');
        if (colon > 2 && cleanId.StartsWith("wp", StringComparison.Ordinal))
        {
            if (int.TryParse(cleanId[2..colon], out var parsedWp) && parsedWp > 0) wpIdx = parsedWp;
            cleanId = cleanId[(colon + 1)..];
        }
        if (!_production && !_singleMode && cleanId == "template")
        {
            TemplateSettings_Click(this, new RoutedEventArgs());
            return;
        }
        SelectItem(cleanId);
        if (_production) ShowMeasurementDetails(cleanId, wpIdx);
        else if (Selected is not null) EditTool_Click(this, new RoutedEventArgs());
    }

    void OnCanvasContextMenuPreparing(Point imgPt, IReadOnlyList<CanvasOverlay> hits)
    {
        if (OverlapSelectMenu is null) return;
        OverlapSelectMenu.Items.Clear();
        if (hits.Count >= 2)
        {
            OverlapSelectMenu.Header = $"选择重叠要素（共 {hits.Count} 项）";
            foreach (var h in hits)
            {
                var cleanId = h.Id;
                var colon = cleanId.IndexOf(':');
                if (colon > 0 && cleanId.StartsWith("wp", StringComparison.Ordinal)) cleanId = cleanId[(colon + 1)..];
                var prog = _program.Items.FirstOrDefault(i => i.Id == cleanId);
                var label = prog is not null
                    ? $"{prog.Name}（{MeasurementCatalog.KindLabel(prog.Kind)}）"
                    : string.IsNullOrWhiteSpace(h.Label) ? h.Id : h.Label;
                var mi = new MenuItem { Header = label, IsChecked = cleanId == Selected?.Id };
                var targetId = cleanId;
                mi.Click += (_, _) => SelectItem(targetId);
                OverlapSelectMenu.Items.Add(mi);
            }
            OverlapSelectMenu.Visibility = OverlapSelectSep.Visibility = Visibility.Visible;
        }
        else
        {
            OverlapSelectMenu.Visibility = OverlapSelectSep.Visibility = Visibility.Collapsed;
        }

        var hitTemplate = !_busy && !_production && !_singleMode && _setupProgramReady &&
                          (CanvasView.SelectedId == "template" || hits.Any(h => h.Id == "template"));
        if (CtxTemplateSettingsItem is not null)
        {
            CtxTemplateSettingsItem.Visibility = hitTemplate ? Visibility.Visible : Visibility.Collapsed;
            CtxRedrawTemplateItem.Visibility = hitTemplate ? Visibility.Visible : Visibility.Collapsed;
            CtxRedrawTemplateItem.IsEnabled = hitTemplate && _setupImagePath.Length > 0;
            CtxTemplateSep.Visibility = hitTemplate ? Visibility.Visible : Visibility.Collapsed;
        }

        var item = Selected;
        var canEdit = !_busy && !_production && item is not null;
        var isEdge = canEdit && item is { ManualMeasurement: false, Kind: MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc };
        var isDirect = canEdit && item is not null && MeasurementCatalog.IsDirect(item.Kind);
        CtxEditItem.IsEnabled = canEdit;
        CtxFlipScanItem.Visibility = isEdge ? Visibility.Visible : Visibility.Collapsed;
        CtxEdgeProfileItem.Visibility = isEdge ? Visibility.Visible : Visibility.Collapsed;
        CtxEdgeProfileItem.Header = EdgeProfileToggle?.IsChecked == true ? "关闭边缘强度图" : "打开边缘强度图…";
        CtxToggleLabelItem.IsEnabled = canEdit;
        CtxToggleLabelItem.Header = item?.HideLabel == true ? "显示此要素标注框" : "隐藏此要素标注框";
        CtxRedrawItem.IsEnabled = isDirect;
        CtxCopyItem.IsEnabled = canEdit;
        CtxPasteItem.IsEnabled = !_busy && !_production && !string.IsNullOrEmpty(_copiedItemJson) && _setupProgramReady;
        CtxDuplicateItem.IsEnabled = canEdit;
        CtxDeleteItem.IsEnabled = canEdit;
    }

    void CtxToggleEdgeProfile_Click(object sender, RoutedEventArgs e)
    {
        if (EdgeProfileToggle is null) return;
        EdgeProfileToggle.IsChecked = !(EdgeProfileToggle.IsChecked == true);
    }

    void CtxToggleLabel_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { } item) return;
        CaptureUndo();
        item.HideLabel = !item.HideLabel;
        if (item.IsAutoHelper is null) item.IsAutoHelper = false;
        if (!_singleMode) _dirty = true;
        RefreshOverlays();
        UpdateQuickBars();
        Status(item.HideLabel ? $"已隐藏「{item.Name}」的非选中标注框。" : $"已恢复显示「{item.Name}」的标注框。");
    }

    void JumpRefFeature_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string refId && !string.IsNullOrEmpty(refId))
            SelectItem(refId);
    }

    void ShowActiveToolGuide(string title, string instruction, Button? sourceButton = null)
    {
        if (_activeToolButton is not null && !ReferenceEquals(_activeToolButton, sourceButton))
        {
            _activeToolButton.ClearValue(Button.BorderBrushProperty);
            _activeToolButton.ClearValue(Button.BorderThicknessProperty);
            _activeToolButton.ClearValue(Button.BackgroundProperty);
        }
        _activeToolButton = sourceButton;
        if (_activeToolButton is not null)
        {
            _activeToolButton.BorderBrush = Hex("#2C7FD0");
            _activeToolButton.BorderThickness = new Thickness(2);
            _activeToolButton.Background = AppTheme.IsDark ? Hex("#1C3B5E") : Hex("#DCEEFF");
        }
        if (ActiveToolBanner is not null)
        {
            ActiveToolTitleText.Text = title;
            ActiveToolGuideText.Text = instruction;
            ActiveToolBanner.Visibility = Visibility.Visible;
        }
        UpdateQuickBars();
        DrawHint.Text = $"{title}：{instruction}";
        Status(DrawHint.Text);
    }

    bool CleanupPendingGuidedStep1Helper()
    {
        if (_guidedFlow is not { FirstId: { Length: > 0 } fid, Step1WasAutoCreated: true }) return false;
        var removed = _program.Items.RemoveAll(i => i.Id == fid) > 0;
        _guidedFlow.FirstId = null;
        _guidedFlow.FirstName = null;
        _guidedFlow.Step1WasAutoCreated = false;
        if (_guidedFlow.CapturedUndoForStep1)
        {
            if (_undoStack.Count > 0) _undoStack.Pop();
            _guidedFlow.CapturedUndoForStep1 = false;
        }
        if (removed)
        {
            if (_lastRun is not null)
            {
                _lastRun.Items.RemoveAll(r => r.ItemId == fid);
                RefreshResultViews(_lastRun);
            }
            RefreshProgram();
        }
        return removed;
    }

    void ManualMeasureToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingToolSwitches || ManualMeasureQuickSwitch is null || ManualMeasureToggle is null) return;
        _syncingToolSwitches = true;
        ManualMeasureQuickSwitch.IsChecked = ManualMeasureToggle.IsChecked == true;
        _syncingToolSwitches = false;
        ApplyManualMeasureCanvasState();
    }

    void ManualMeasureQuickSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingToolSwitches || ManualMeasureQuickSwitch is null) return;
        _syncingToolSwitches = true;
        if (ManualMeasureToggle is not null) ManualMeasureToggle.IsChecked = ManualMeasureQuickSwitch.IsChecked == true;
        _syncingToolSwitches = false;
        ApplyManualMeasureCanvasState();
    }

    void ApplyManualMeasureCanvasState()
    {
        if (CanvasView is null) return;
        if (!IsManualMeasureOn && _pendingManualSegment)
        {
            var srcBtn = _activeToolButton;
            _pendingManualSegment = false;
            StartGuidedFlow(new GuidedFlow
            {
                Title = "点－点距离", ItemNamePrefix = "两点距离", ResultKind = MeasurementKind.Distance,
                Step1Accept = "point", Step2Accept = "point",
                Step1Prompt = "单击第 1 个已有边缘点/交点，或穿过边缘拖出短扫描线",
                Step2Prompt = "单击第 2 个已有边缘点/交点，或穿过边缘拖出短扫描线"
            }, srcBtn);
        }
        else if (_guidedFlow is { } gf)
        {
            var curAccept = gf.FirstId is null ? gf.Step1Accept : (gf.ResolvedStep2Accept ?? gf.Step2Accept ?? "any");
            CanvasView.DrawingTool = CanvasToolForAccept(curAccept);
            UpdateGuidedPickModeUi(curAccept);
        }
        else if (_pendingDrawKind == MeasurementKind.Point)
        {
            CanvasView.DrawingTool = IsManualMeasureOn ? "point" : "edge-point";
        }
        CanvasView.SmartSnapEnabled = !_production && !IsManualMeasureOn;
        Status(IsManualMeasureOn
            ? "手动测量已开启：点/线/圆及距离引导工具均支持直接手动落点（不提取边缘）。"
            : "手动测量已关闭：已恢复自动边缘提取模式。");
    }

    void KeepToolToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingToolSwitches || KeepToolQuickSwitch is null || KeepToolToggle is null) return;
        _syncingToolSwitches = true;
        KeepToolQuickSwitch.IsChecked = KeepToolToggle.IsChecked == true;
        _syncingToolSwitches = false;
    }

    void KeepToolQuickSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingToolSwitches || KeepToolToggle is null || KeepToolQuickSwitch is null) return;
        _syncingToolSwitches = true;
        KeepToolToggle.IsChecked = KeepToolQuickSwitch.IsChecked == true;
        _syncingToolSwitches = false;
    }

    void ToolsTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, ToolsTabs) || ToolsTabs is null || ItemList is null) return;
        if (ToolsTabs.SelectedIndex >= 0 && ToolsTabs.SelectedIndex <= 4)
        {
            _templateSelected = false;
            _selectedPaneDismissed = true;
            UpdateQuickBars();
        }
        else if (ToolsTabs.SelectedIndex == 5)
        {
            _templateSelected = false;
            UpdateQuickBars();
        }
    }

    async void ConfirmSelectedPane_Click(object sender, RoutedEventArgs e)
    {
        if (!await TryApplySelectedPaneEditsAsync(onlyIfDirty: true)) return;
        CloseSelectedPane_Click(sender, e);
    }

    void CloseSelectedPane_Click(object sender, RoutedEventArgs e)
    {
        _selectedPaneDismissed = true;
        _templateSelected = false;
        if (QuickTolPanel is not null) QuickTolPanel.Visibility = Visibility.Collapsed;
        if (EdgeProfileToggle is not null) EdgeProfileToggle.IsChecked = false;
        ItemList.SelectedItem = null;
        CanvasView.SelectedId = "";
        CanvasView.SecondaryHighlightIds = Array.Empty<string>();
        if (_stageViewMode == StageViewMode.Template)
        {
            var fallback = _imagePath.Length == 0 && _program.CadOverlay.Enabled ? StageViewMode.Dxf : StageViewMode.Photo;
            SetStageViewMode(fallback, syncInspector: false);
        }
        UpdateQuickBars();
    }

    internal void OnCanvasRightClickCancel()
    {
        if (_guidedFlow is { FirstId: { Length: > 0 } } gf)
        {
            var prevName = gf.FirstName ?? "第 1 要素";
            CleanupPendingGuidedStep1Helper();
            gf.FirstId = null;
            gf.FirstName = null;
            gf.Step1WasAutoCreated = false;
            gf.ResolvedStep2Accept = null;
            gf.ResolvedStep2Prompt = null;
            CanvasView.GuidedFirstId = "";
            CanvasView.GuidedAcceptKind = GuidedAcceptForStep(gf, isStep1: true);
            CanvasView.DrawingTool = CanvasToolForAccept(gf.Step1Accept);
            var stepTag = gf.Step2Accept is null ? gf.Title : $"{gf.Title} · 第 1/2 步";
            ShowActiveToolGuide(stepTag, $"已撤回第 1 步 · {gf.Step1Prompt}", _activeToolButton);
            UpdateGuidedPickModeUi(gf.Step1Accept);
            RefreshOverlays();
            return;
        }
        ClearActiveTool("已右键取消当前绘制 / 选取操作。");
    }

    void ClearActiveTool(string? statusText = null)
    {
        CleanupPendingGuidedStep1Helper();
        var hadGuidedFirst = !string.IsNullOrEmpty(CanvasView.GuidedFirstId);
        _guidedFlow = null;
        _pendingDrawKind = null;
        _pendingManualSegment = false;
        _redrawId = null;
        _maskTargetId = null;
        CanvasView.GuidedFirstId = "";
        CanvasView.GuidedFlowActive = false;
        CanvasView.GuidedAcceptKind = "";
        CanvasView.DrawingTool = "select";
        if (_activeToolButton is not null)
        {
            _activeToolButton.ClearValue(Button.BorderBrushProperty);
            _activeToolButton.ClearValue(Button.BorderThicknessProperty);
            _activeToolButton.ClearValue(Button.BackgroundProperty);
            _activeToolButton = null;
        }
        if (ActiveToolBanner is not null)
        {
            ActiveToolBanner.Visibility = Visibility.Collapsed;
            ActiveToolTitleText.Text = "";
            ActiveToolGuideText.Text = "";
        }
        if (GuidedPickModePanel is not null)
            GuidedPickModePanel.Visibility = Visibility.Collapsed;
        UpdateQuickBars();
        if (hadGuidedFirst) RefreshOverlays();
        if (statusText is not null) { DrawHint.Text = statusText; Status(statusText); }
    }

    void CancelActiveTool_Click(object sender, RoutedEventArgs e)
    {
        ClearActiveTool("已取消当前绘制 / 选取操作。");
        if (PanModeToggle is not null) PanModeToggle.IsChecked = false;
        CanvasView.PanMode = false;
    }

    Task AutoMeasureIfSingleAsync() => AutoMeasureAfterInteractiveEditAsync();

    async Task AutoMeasureAfterInteractiveEditAsync()
    {
        if (_diagnostic || _production || _busy || _imagePath.Length == 0 || _program.Items.Count == 0) return;
        await Guard(LivePreviewMeasureAsync);
    }

    /// <summary>Fast silent WYSIWYG measurement update for Setup &amp; Single interactive edits (does not write trial files to disk).</summary>
    internal async Task LivePreviewMeasureAsync()
    {
        if (_production || _setupImagePath.Length == 0 || _program.Items.Count == 0) return;
        var run = await _engine.RunAsync(_program, _setupImagePath);
        _lastRun = run;
        _selectedViewIndex = 0;
        PopulateViewModeBar(run);
        RefreshResultViews(run);
        VerdictText.Text = run.Verdict;
        VerdictText.Foreground = run.Verdict == "OK" ? (run.HasWarning ? WarnTextBrush : OkTextBrush) : run.Verdict == "NG" ? NgTextBrush : Hex("#F5A623");
        var warnNote = run.HasWarning ? "带警告 · " : "";
        RunInfoText.Text = warnNote + $"实时预览 · {run.ElapsedMilliseconds:0} ms · {run.Unit}";
        RefreshCadOverlay();
        RefreshOverlays();
        UpdateControls();
        UpdateSelectedFeaturePaneHeader();
        if (!UiStrings.IsDefaultLanguage) WpfLocalizer.Apply(this);
        if (EdgeProfileToggle?.IsChecked == true) await RefreshEdgeProfileChartAsync();
    }

    static bool MatchesAccept(MeasurementItem item, string accept) => accept switch
    {
        "line" => MeasurementCatalog.IsLineKind(item.Kind),
        "point" => MeasurementCatalog.IsPointKind(item.Kind),
        "circle" => MeasurementCatalog.IsCircleKind(item.Kind) || MeasurementCatalog.IsArcKind(item.Kind),
        "circle-or-point" => MeasurementCatalog.IsCircleKind(item.Kind) || MeasurementCatalog.IsArcKind(item.Kind) || MeasurementCatalog.IsPointKind(item.Kind),
        "circle|line" => MeasurementCatalog.IsCircleKind(item.Kind) || MeasurementCatalog.IsArcKind(item.Kind) || MeasurementCatalog.IsLineKind(item.Kind),
        "any" => MeasurementCatalog.CanReferenceGeometry(item.Kind),
        _ => false
    };

    string CanvasToolForAccept(string accept) => accept switch
    {
        "line" => "line",
        "point" => IsManualMeasureOn ? "point" : "edge-point",
        "circle" => "circle",
        "circle-or-point" => (_guidedFlow?.ActiveCircleOrPointUsesCircle ?? false)
            ? "circle"
            : (IsManualMeasureOn ? "point" : "edge-point"),
        "circle|line" => "circle",
        _ => "select"
    };

    void UpdateGuidedPickModeUi(string? currentAccept)
    {
        if (GuidedPickModePanel is null || GuidedPickPointBtn is null || GuidedPickCircleBtn is null) return;
        var show = _guidedFlow is not null && currentAccept == "circle-or-point";
        GuidedPickModePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || _guidedFlow is null) return;
        var useCircle = _guidedFlow.ActiveCircleOrPointUsesCircle;
        SetGuidedChipActive(GuidedPickPointBtn, !useCircle);
        SetGuidedChipActive(GuidedPickCircleBtn, useCircle);
    }

    static void SetGuidedChipActive(Button btn, bool active)
    {
        btn.Background = active ? Hex("#2C7FD0") : Hex("#F4F7FA");
        btn.Foreground = active ? Brushes.White : Hex("#2D3744");
        btn.BorderBrush = active ? Hex("#1E5EA6") : Hex("#C3CBD6");
    }

    void GuidedPickMode_Click(object sender, RoutedEventArgs e)
    {
        if (_guidedFlow is not { } flow || sender is not Button btn) return;
        var curAccept = flow.FirstId is null ? flow.Step1Accept : (flow.ResolvedStep2Accept ?? flow.Step2Accept ?? "any");
        if (curAccept != "circle-or-point") return;
        var wantCircle = string.Equals(btn.Tag as string, "circle", StringComparison.Ordinal);
        flow.UserPrefersCircleForCircleOrPoint = wantCircle;
        CanvasView.CancelInteraction();
        CanvasView.DrawingTool = CanvasToolForAccept(curAccept);
        UpdateGuidedPickModeUi(curAccept);
        Status(wantCircle
            ? "已切换为「找圆心」：悬停圆孔吸附或拖出新圆取圆心（仍可直接单击已有圆/点）。"
            : "已切换为「找点」：悬停边缘吸附或拖出短扫描线新建边缘点（仍可直接单击已有交点/点/圆）。");
    }

    static string GuidedAcceptForStep(GuidedFlow flow, bool isStep1)
    {
        if (isStep1)
            return flow.AllowEitherOrder && flow.Step2Accept is not null
                ? $"{flow.Step1Accept}|{flow.Step2Accept}"
                : flow.Step1Accept;
        return flow.ResolvedStep2Accept ?? flow.Step2Accept ?? "any";
    }

    internal void StartGuidedFlow(GuidedFlow flow, Button? sourceButton = null)
    {
        CleanupPendingGuidedStep1Helper();
        if (PanModeToggle is not null) PanModeToggle.IsChecked = false;
        CanvasView.PanMode = false;
        _pendingDrawKind = null;
        _redrawId = null;
        flow.ResolvedStep2Accept = null;
        flow.ResolvedStep2Prompt = null;
        _guidedFlow = flow;
        CanvasView.GuidedFirstId = "";
        CanvasView.GuidedFlowActive = true;
        CanvasView.GuidedAcceptKind = GuidedAcceptForStep(flow, isStep1: true);
        CanvasView.DrawingTool = CanvasToolForAccept(flow.Step1Accept);
        var stepTag = flow.Step2Accept is null ? flow.Title : $"{flow.Title} · 第 1/2 步";
        ShowActiveToolGuide(stepTag, flow.Step1Prompt, sourceButton);
        UpdateGuidedPickModeUi(flow.Step1Accept);
        RefreshOverlays();
    }

    async void GuidedDistance_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || !_setupProgramReady) return;
        if (sender is Button clickedBtn && ReferenceEquals(_activeToolButton, clickedBtn))
        {
            ClearActiveTool("已取消当前测量工具。");
            return;
        }
        if (!await PromptImageIfMissingAsync()) return;
        var btn = sender as Button;
        var tag = (string)(btn?.Tag ?? "line-line");
        if (tag == "point-point" && IsManualMeasureOn)
        {
            CleanupPendingGuidedStep1Helper();
            if (PanModeToggle is not null) PanModeToggle.IsChecked = false;
            CanvasView.PanMode = false;
            _redrawId = null; _guidedFlow = null; _pendingDrawKind = null; _pendingManualSegment = true;
            CanvasView.GuidedFirstId = "";
            CanvasView.GuidedFlowActive = false;
            CanvasView.GuidedAcceptKind = "";
            CanvasView.DrawingTool = "line";
            ShowActiveToolGuide("手动测量 · 单线段", "在图上依次单击 2 个任意点或按住左键拖拽，直接测量两点线段长度（不提取边缘）", btn);
            return;
        }
        var flow = tag switch
        {
            "line-line" => new GuidedFlow
            {
                Title = "线－线距离", ItemNamePrefix = "线间距离", ResultKind = MeasurementKind.Distance,
                Step1Accept = "line", Step2Accept = "line",
                Step1Prompt = "点 2 点或拖拽画第 1 条直线（也可单击已有直线）",
                Step2Prompt = "点 2 点或拖拽画第 2 条直线（也可单击已有直线）"
            },
            "circle-circle" => new GuidedFlow
            {
                Title = "圆－圆距离", ItemNamePrefix = "圆心距", ResultKind = MeasurementKind.Distance,
                Step1Accept = "circle", Step2Accept = "circle",
                Step1Prompt = "圆周点 3 点或拖半径画第 1 个圆（也可单击已有圆）",
                Step2Prompt = "圆周点 3 点或拖半径画第 2 个圆（也可单击已有圆）"
            },
            "line-point" => new GuidedFlow
            {
                Title = "线－点距离", ItemNamePrefix = "点到线距离", ResultKind = MeasurementKind.Distance,
                Step1Accept = "line", Step2Accept = "point", AllowEitherOrder = true,
                Step1Prompt = "画或单击直线（也可先单击已有边缘点/交点）",
                Step2Prompt = "单击已有边缘点/交点，或穿过边缘拖出短扫描线（开「手动测量」可直接单击落点）"
            },
            "point-point" => new GuidedFlow
            {
                Title = "点－点距离", ItemNamePrefix = "两点距离", ResultKind = MeasurementKind.Distance,
                Step1Accept = "point", Step2Accept = "point",
                Step1Prompt = "单击第 1 个已有边缘点/交点，或穿过边缘拖出短扫描线",
                Step2Prompt = "单击第 2 个已有边缘点/交点，或穿过边缘拖出短扫描线"
            },
            "circle-point" => new GuidedFlow
            {
                Title = "圆－点距离", ItemNamePrefix = "圆到点距离", ResultKind = MeasurementKind.Distance,
                Step1Accept = "circle", Step2Accept = "point", AllowEitherOrder = true,
                Step1Prompt = "画或单击圆/圆弧（也可先单击已有边缘点/交点）",
                Step2Prompt = "单击已有边缘点/交点，或穿过边缘拖出短扫描线（开「手动测量」可直接单击落点）"
            },
            _ => new GuidedFlow
            {
                Title = "圆－线距离", ItemNamePrefix = "圆心到线", ResultKind = MeasurementKind.Distance,
                Step1Accept = "circle", Step2Accept = "line", AllowEitherOrder = true,
                Step1Prompt = "画或单击圆/圆弧（也可先单击已有直线）",
                Step2Prompt = "点 2 点或拖拽画直线（也可单击已有直线）"
            }
        };
        StartGuidedFlow(flow, btn);
    }

    static (string CleanId, string WpPrefix) SplitWorkpieceOverlayId(string? id)
    {
        var raw = id ?? "";
        var colon = raw.IndexOf(':');
        if (colon > 0 && raw.StartsWith("wp", StringComparison.Ordinal))
            return (raw[(colon + 1)..], raw[..(colon + 1)]);
        return (raw, "");
    }

    async void OnOverlaySelected(string id)
    {
        SelectItem(id);
        if (_guidedFlow is null || _busy || _production) return;
        var (cleanId, _) = SplitWorkpieceOverlayId(id);
        var item = _program.Items.FirstOrDefault(i => i.Id == cleanId);
        if (item is null) return;
        await AdvanceGuidedFlowAsync(item);
    }

    async Task AdvanceGuidedFlowAsync(MeasurementItem picked, bool wasAutoCreated = false)
    {
        if (_guidedFlow is not { } flow) return;
        var isStep1 = flow.FirstId is null;
        string? nextStep2Accept = null;
        string? nextStep2Prompt = null;
        if (isStep1 && flow.AllowEitherOrder && flow.Step2Accept is not null)
        {
            if (MatchesAccept(picked, flow.Step1Accept))
            {
                nextStep2Accept = flow.Step2Accept;
                nextStep2Prompt = flow.Step2Prompt;
            }
            else if (MatchesAccept(picked, flow.Step2Accept))
            {
                nextStep2Accept = flow.Step1Accept;
                nextStep2Prompt = flow.Step1Accept switch
                {
                    "circle" => "圆周点 3 点或拖半径画圆（也可单击已有圆/圆弧）",
                    "line" => "点 2 点或拖拽画直线（也可单击已有直线）",
                    _ => flow.Step1Prompt
                };
            }
            else
            {
                Status($"「{picked.Name}」不符合「{flow.Title}」所需的要素类型，请重新选择或绘制。");
                return;
            }
        }
        else
        {
            var expected = isStep1 ? flow.Step1Accept : (flow.ResolvedStep2Accept ?? flow.Step2Accept!);
            if (!MatchesAccept(picked, expected))
            {
                Status(expected switch
                {
                    "line" => $"「{picked.Name}」不是直线要素，请拖出或单击一条直线。",
                    "circle" => $"「{picked.Name}」不是圆/圆弧要素，请拖出或单击一个圆/圆弧。",
                    "point" => $"「{picked.Name}」不是点要素，请单击已有边缘点/交点/圆心点，或拖出边缘点扫描线。",
                    "circle-or-point" => $"「{picked.Name}」不是圆/圆弧或点要素，请拖出圆或单击圆/点。",
                    "circle|line" => $"「{picked.Name}」不是圆/圆弧或直线要素，请选择同心圆或平行直边。",
                    _ => $"「{picked.Name}」不能作为几何引用要素，请选择直线、圆或点。"
                });
                return;
            }
            if (isStep1 && flow.ResultKind == MeasurementKind.Thickness)
            {
                var pickedCircle = MeasurementCatalog.IsCircleKind(picked.Kind) || MeasurementCatalog.IsArcKind(picked.Kind);
                nextStep2Accept = pickedCircle ? "circle" : "line";
                nextStep2Prompt = pickedCircle
                    ? "继续拖出或单击第 2 个同心圆/圆弧（不可混选直线）"
                    : "继续拖出或单击第 2 条对边直线（不可混选圆）";
            }
            else
            {
                nextStep2Accept = flow.Step2Accept;
                nextStep2Prompt = flow.Step2Prompt;
            }
        }
        if (!isStep1 && flow.FirstId == picked.Id)
        {
            Status("请选择另一个不同的要素（不能重复选择同一要素）。");
            return;
        }
        if (isStep1 && nextStep2Accept is not null)
        {
            flow.FirstId = picked.Id;
            flow.FirstName = picked.Name;
            flow.Step1WasAutoCreated = wasAutoCreated;
            flow.ResolvedStep2Accept = nextStep2Accept;
            flow.ResolvedStep2Prompt = nextStep2Prompt;
            CanvasView.GuidedFirstId = picked.Id;
            CanvasView.GuidedAcceptKind = nextStep2Accept;
            CanvasView.DrawingTool = CanvasToolForAccept(nextStep2Accept);
            ShowActiveToolGuide($"{flow.Title} · 第 2/2 步", $"已指定第 1 要素，{nextStep2Prompt}（右键撤回）", _activeToolButton);
            UpdateGuidedPickModeUi(nextStep2Accept);
            RefreshOverlays();
            if (wasAutoCreated && !_diagnostic && !_production && !_busy && _imagePath.Length > 0)
                await Guard(LivePreviewMeasureAsync);
            return;
        }

        // Complete the guided flow and create the target item
        var refA = isStep1 ? picked.Id : flow.FirstId!;
        var refB = isStep1 ? null : picked.Id;
        var resultKind = flow.ResultKind;
        var namePrefix = flow.ItemNamePrefix;
        if (!flow.CapturedUndoForStep1 && !wasAutoCreated) CaptureUndo();
        flow.CapturedUndoForStep1 = false;
        var added = new MeasurementItem
        {
            Name = NextUserItemName(namePrefix),
            Kind = resultKind,
            ReferenceA = refA,
            ReferenceB = refB ?? "",
            EvaluateTolerance = false,
            Nominal = 0,
            LowerTolerance = MeasurementCatalog.IsGeometricTolerance(resultKind) ? 0 : -1,
            UpperTolerance = 1
        };
        if (resultKind == MeasurementKind.Position)
        {
            var measuredRef = _lastRun?.Items.FirstOrDefault(r => r.ItemId == refA);
            if (measuredRef is { DatumX: double dx, DatumY: double dy } && double.IsFinite(dx) && double.IsFinite(dy))
            {
                added.TargetX = Math.Round(dx, 3);
                added.TargetY = Math.Round(dy, 3);
            }
            else
            {
                ImagePoint? rawImgPt = null;
                if (measuredRef is { Geometry.Count: > 0 })
                {
                    rawImgPt = measuredRef.Geometry.Count == 1
                        ? measuredRef.Geometry[0]
                        : new ImagePoint(measuredRef.Geometry.Average(g => g.X), measuredRef.Geometry.Average(g => g.Y));
                }
                else if (_program.Items.FirstOrDefault(x => x.Id == refA) is { } src)
                {
                    var isCirc = src.Kind is MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.CircularPitch or MeasurementKind.PeakCircle;
                    rawImgPt = new ImagePoint(
                        isCirc ? src.Roi.CenterX : (src.Roi.X1 + src.Roi.X2) / 2,
                        isCirc ? src.Roi.CenterY : (src.Roi.Y1 + src.Roi.Y2) / 2);
                }

                if (rawImgPt is ImagePoint imgPt && !_program.Datum.Enabled)
                {
                    if (_program.Calibration.Method != "none")
                    {
                        try
                        {
                            var worldPts = await _engine.ConvertImagePointsToWorldAsync(_program.Calibration, [imgPt]);
                            if (worldPts.Count > 0 && double.IsFinite(worldPts[0].X) && double.IsFinite(worldPts[0].Y))
                            {
                                added.TargetX = Math.Round(worldPts[0].X, 3);
                                added.TargetY = Math.Round(worldPts[0].Y, 3);
                            }
                        }
                        catch
                        {
                            // Keep 0,0 rather than polluting calibrated mm target with raw pixel coordinates
                        }
                    }
                    else
                    {
                        added.TargetX = Math.Round(imgPt.X, 2);
                        added.TargetY = Math.Round(imgPt.Y, 2);
                    }
                }
            }
        }
        else if (resultKind == MeasurementKind.TangentCircle)
        {
            added.ValueMode = "fixed-radius";
            var pxPerUnit = MeasurementEngine.TryComputeCalibratedPixelsPerUnit(_program.Calibration);
            added.ConstructionRadius = pxPerUnit is double ppu && ppu > 0 ? Math.Round(25.0 / ppu, 3) : 25;
        }
        else if (resultKind == MeasurementKind.TangentLine)
        {
            added.ValueMode = "external";
            var pxPerUnit = MeasurementEngine.TryComputeCalibratedPixelsPerUnit(_program.Calibration);
            added.LineLength = pxPerUnit is double ppu && ppu > 0 ? Math.Round(120.0 / ppu, 3) : 120;
        }
        else if (resultKind == MeasurementKind.Angle)
        {
            added.ValueMode = "acute";
        }
        else if (resultKind == MeasurementKind.Distance)
        {
            added.ValueMode = "euclidean";
        }
        else if (resultKind == MeasurementKind.CornerRadius)
        {
            added.ValueMode = "radius";
        }
        else if (resultKind == MeasurementKind.Chamfer)
        {
            added.ValueMode = "c-size";
        }
        else if (resultKind == MeasurementKind.Slot)
        {
            added.ValueMode = "length";
        }
        else if (resultKind is MeasurementKind.Straightness or MeasurementKind.Circularity)
        {
            added.ValueMode = "minimum-zone";
            added.EvaluateLowerTolerance = false;
            added.EvaluateUpperTolerance = true;
        }
        else if (MeasurementCatalog.IsGeometricTolerance(resultKind))
        {
            added.EvaluateLowerTolerance = false;
            added.EvaluateUpperTolerance = true;
        }
        _program.Items.Add(added);
        flow.Step1WasAutoCreated = false;
        var keepTool = KeepToolToggle?.IsChecked == true;
        if (keepTool)
        {
            flow.FirstId = null;
            flow.FirstName = null;
            flow.ResolvedStep2Accept = null;
            flow.ResolvedStep2Prompt = null;
            CanvasView.GuidedFirstId = "";
            CanvasView.GuidedFlowActive = true;
            CanvasView.GuidedAcceptKind = GuidedAcceptForStep(flow, isStep1: true);
            CanvasView.DrawingTool = CanvasToolForAccept(flow.Step1Accept);
            var stepTag = flow.Step2Accept is null ? flow.Title : $"{flow.Title} · 第 1/2 步";
            ShowActiveToolGuide(stepTag, $"已建立「{added.Name}」，继续添加下一个（右键 / Esc 退出）", _activeToolButton);
        }
        else ClearActiveTool();
        Changed($"已建立「{added.Name}」；双击画布要素或结果行可调公差与参数。");
        SelectItem(added.Id);
        await AutoMeasureAfterInteractiveEditAsync();
        if (_lastRun?.Items.FirstOrDefault(x => x.ItemId == added.Id) is { Verdict: "未测出" } createdFail
            && !string.IsNullOrWhiteSpace(createdFail.Message))
        {
            var hint = $"「{added.Name}」未测出：{createdFail.Message}";
            DrawHint.Text = hint;
            Status(hint);
        }
    }

    void SelectItem(string id)
    {
        _selectedPaneDismissed = false;
        var (cleanId, wpPrefix) = SplitWorkpieceOverlayId(id);
        if (string.Equals(cleanId, "template", StringComparison.Ordinal))
        {
            _templateSelected = true;
            ItemList.SelectedItem = null;
            CanvasView.SelectedId = "template";
            CanvasView.SecondaryHighlightIds = Array.Empty<string>();
            UpdateQuickBars();
            return;
        }
        _templateSelected = false;
        if (!string.IsNullOrEmpty(cleanId) && _stageViewMode != StageViewMode.Photo && _imagePath.Length > 0)
            SetStageViewMode(StageViewMode.Photo, syncInspector: false);
        var prevSelected = (ItemList.SelectedItem as ItemRow)?.Id;
        var matchRow = ItemList.Items.Cast<ItemRow>().FirstOrDefault(i => i.Id == cleanId);
        if (matchRow is null && !string.IsNullOrEmpty(cleanId) && _program.Items.Any(i => i.Id == cleanId))
        {
            RefreshProgram(cleanId);
            matchRow = ItemList.Items.Cast<ItemRow>().FirstOrDefault(i => i.Id == cleanId);
        }
        ItemList.SelectedItem = matchRow;
        if (OledResultList.ItemsSource is IEnumerable<OledResultRow> oledRows)
        {
            var match = oledRows.FirstOrDefault(r => r.Id == cleanId);
            if (!ReferenceEquals(OledResultList.SelectedItem, match)) OledResultList.SelectedItem = match;
        }
        var normalized = id ?? "";
        var changed = CanvasView.SelectedId != normalized;
        CanvasView.SelectedId = normalized;
        var prog = _program.Items.FirstOrDefault(i => i.Id == cleanId);
        CanvasView.SecondaryHighlightIds = prog is null
            ? Array.Empty<string>()
            : new[] { prog.ReferenceA, prog.ReferenceB, prog.ReferenceC }
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => wpPrefix + s)
                .ToArray();
        if (changed && _program.Items.Any(i => i.HideLabel || i.IsAutoHelper == true)) RefreshOverlays();
        if (string.Equals(prevSelected, cleanId, StringComparison.Ordinal)) UpdateQuickBars();
    }

    void ItemList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_busy || _production || Selected is null) return;
        EditTool_Click(sender, e);
    }


    (string Polarity, double SearchWidth) InferLineEdgeHints(double x1, double y1, double x2, double y2)
    {
        // For manual line drags, sample grayscale along QiVision's exact caliper normal N = (-dy/L, +dx/L)
        // so edges of thin slits/bars automatically lock to the dragged edge's polarity instead of jumping to the opposite side!
        var dx = x2 - x1; var dy = y2 - y1;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 4) return ("all", 10.0);
        var nx = -dy / len; var ny = dx / len;
        double sumDiff = 0; int valid = 0;
        for (var s = 0; s < 5; s++)
        {
            var t = 0.2 + 0.15 * s;
            var px = x1 + dx * t; var py = y1 + dy * t;
            var gMinus = CanvasView.SampleGrayLevel(px - nx * 2.5, py - ny * 2.5);
            var gPlus = CanvasView.SampleGrayLevel(px + nx * 2.5, py + ny * 2.5);
            if (gMinus is int gm && gPlus is int gp) { sumDiff += gp - gm; valid++; }
        }
        var polarity = valid >= 3 && Math.Abs(sumDiff / valid) >= 15.0
            ? (sumDiff > 0 ? "positive" : "negative")
            : "all";
        return (polarity, 10.0);
    }

    bool IsOnSetupReferenceImage()
    {
        if (string.IsNullOrWhiteSpace(_program.ReferenceImagePath)) return true;
        if (string.IsNullOrWhiteSpace(_setupImagePath)) return false;
        return Path.GetFullPath(_setupImagePath).Equals(Path.GetFullPath(_program.ReferenceImagePath), StringComparison.OrdinalIgnoreCase);
    }

    async void ReturnRefImage_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || _singleMode) return;
        if (string.IsNullOrWhiteSpace(_program.ReferenceImagePath) || !File.Exists(_program.ReferenceImagePath))
        {
            Status("参考图像文件不存在。");
            return;
        }
        await Guard(() => LoadImage(_program.ReferenceImagePath));
        Status("已返回当前测量程序的参考图像，可继续编辑测量区域。");
    }

    void OnCanvasSmartLineSnapped(string tool, SmartSnapLine snap)
    {
        _pendingSmartLineHint = snap;
        RegionDrawn(tool, snap.X1, snap.Y1, snap.X2, snap.Y2);
    }

    void OnCanvasSmartCircleSnapped(SmartSnapCircle snap)
    {
        RegionDrawn("circle", snap.CenterX, snap.CenterY, snap.CenterX + snap.Radius, snap.CenterY);
    }

    void OnCanvasSmartArcSnapped(SmartSnapCircle snap)
    {
        OnCanvasArcDrawn3Pt(snap.CenterX, snap.CenterY, snap.Radius, snap.StartAngleDegrees, snap.EndAngleDegrees);
    }

    async void RegionDrawn(string kind, double x1, double y1, double x2, double y2)
    {
        var smartHint = _pendingSmartLineHint;
        _pendingSmartLineHint = null;
        if (_busy || _production || _imagePath.Length == 0) return;
        var radius = Math.Sqrt(Math.Pow(x2 - x1, 2) + Math.Pow(y2 - y1, 2));
        var lineHints = kind is "line" or "datum"
            ? (smartHint is not null ? (Polarity: smartHint.Polarity, SearchWidth: Math.Clamp(smartHint.SuggestedSearchWidth, 4.0, 24.0)) : InferLineEdgeHints(x1, y1, x2, y2))
            : (Polarity: "all", SearchWidth: 12.0);
        var roi = new MeasurementRoi { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, CenterX = x1, CenterY = y1, Radius = radius, SearchWidth = lineHints.SearchWidth };
        var keepDirectTool = KeepToolToggle?.IsChecked == true && _guidedFlow is null && _redrawId is null && kind is not ("template" or "datum");
        if (kind == "mask")
        {
            var target = _program.Items.FirstOrDefault(i => i.Id == _maskTargetId) ?? Selected;
            ClearActiveTool();
            if (target is null || !MeasurementCatalog.IsDirect(target.Kind)) return;
            var ml = Math.Min(x1, x2); var mr = Math.Max(x1, x2);
            var mt = Math.Min(y1, y2); var mb = Math.Max(y1, y2);
            if (mr - ml < 3 || mb - mt < 3) { Status("屏蔽区域过小（至少 3 × 3 px）。"); return; }
            CaptureUndo();
            target.Masks.Add(new MaskRect { X1 = Math.Round(ml, 1), Y1 = Math.Round(mt, 1), X2 = Math.Round(mr, 1), Y2 = Math.Round(mb, 1) });
            Changed($"已为「{target.Name}」添加局部屏蔽区 #{target.Masks.Count}（共 {target.Masks.Count} 处）。");
            SelectItem(target.Id);
            UpdateQuickBars();
            await AutoMeasureAfterInteractiveEditAsync();
            return;
        }
        if (kind == "template")
        {
            ClearActiveTool();
            await Guard(async () =>
            {
                if (_program.ReferenceImagePath.Length > 0 && !Path.GetFullPath(_imagePath).Equals(Path.GetFullPath(_program.ReferenceImagePath), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("请在建立测量区域的参考图像上重新建立模板。更换参考工件请新建程序。");
                CaptureUndo();
                await _engine.TrainTemplateAsync(_program, _imagePath, roi); Changed("定位模板已建立；可保存程序后载入另一张图像复测。");
            }); return;
        }
        if (_program.ReferenceImagePath.Length == 0) _program.ReferenceImagePath = _imagePath;
        if (!Path.GetFullPath(_imagePath).Equals(Path.GetFullPath(_program.ReferenceImagePath), StringComparison.OrdinalIgnoreCase))
        {
            ClearActiveTool();
            UiDialog.Show(this, "请在参考图像上添加测量区域。可点击工具栏「返回参考图」恢复参考图像。", "建立区域");
            return;
        }
        if (_redrawId is { } redraw && _program.Items.FirstOrDefault(i => i.Id == redraw) is { } existing)
        {
            if (MeasurementCatalog.IsRectDirect(existing.Kind))
            {
                double rl = Math.Min(x1, x2), rr = Math.Max(x1, x2), rt = Math.Min(y1, y2), rb = Math.Max(y1, y2);
                if (rr - rl < 6 || rb - rt < 6) { Status("矩形检测区域过小，请拖出至少 6 × 6 px。"); return; }
                roi.X1 = rl; roi.Y1 = rt; roi.X2 = rr; roi.Y2 = rb;
            }
            else if (existing.Kind is MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.CircularPitch or MeasurementKind.PeakCircle)
            {
                var minR = existing.Kind == MeasurementKind.CircularPitch ? 6 : 4;
                if (radius < minR) { Status($"圆形区域半径过小，请从圆心向外拖动至少 {minR} px。"); return; }
            }
            else if (!(existing.Kind == MeasurementKind.Point && existing.ManualMeasurement) && radius < (existing.ManualMeasurement ? 2 : 8))
            {
                Status("扫描路径过短，请拖动至少 8 px。");
                return;
            }
            roi.SearchWidth = existing.Roi.SearchWidth;
            CaptureUndo();
            if (existing.Kind == MeasurementKind.Arc || (existing.Kind == MeasurementKind.CircularPitch && !existing.CircularFullCircle))
            {
                var mid = Math.Atan2(y1 - y2, x2 - x1) * 180.0 / Math.PI;
                roi.StartAngleDegrees = Math.Round(mid - 45, 1);
                roi.EndAngleDegrees = Math.Round(mid + 45, 1);
            }
            existing.Roi = roi; ClearActiveTool(); Changed("测量区域已更新，请重新测量。"); SelectItem(existing.Id);
            await AutoMeasureIfSingleAsync();
            return;
        }
        // If a 1-step or 2-step guided tool is active, dragging or clicking directly creates the underlying Line/Circle/Point and advances the workflow!
        if (_guidedFlow is not null && kind is "line" or "circle" or "edge-point" or "point")
        {
            var isManualPt = kind == "point";
            var isCirc = kind == "circle";
            var isPt = kind is "edge-point" or "point";
            var isManualHelper = isManualPt || (IsManualMeasureOn && kind is "line" or "circle" or "edge-point");
            if (isCirc && radius < (isManualHelper ? 2 : 4)) { Status("圆半径过小，请从圆心向外拖动至少 4 px。"); return; }
            if (kind is "line" or "edge-point" && radius < (isManualHelper ? 2 : 8)) { Status(isPt ? "边缘点扫描线过短，请穿过待测边缘拖动至少 8 px。" : "直线区域过短，请沿边缘拖动至少 8 px。"); return; }
            if (!_guidedFlow.CapturedUndoForStep1)
            {
                CaptureUndo();
                if (_guidedFlow.FirstId is null && _guidedFlow.Step2Accept is not null)
                    _guidedFlow.CapturedUndoForStep1 = true;
            }
            var helper = new MeasurementItem
            {
                Name = NextHelperItemName(isCirc ? "圆" : isManualPt ? "手动点" : isPt ? "点" : "直线"),
                Kind = isCirc ? MeasurementKind.Circle : isPt ? MeasurementKind.Point : MeasurementKind.Line,
                ManualMeasurement = isManualHelper,
                HideLabel = true,
                IsAutoHelper = true,
                EvaluateTolerance = false,
                EdgeTransition = isCirc || isPt ? "all" : lineHints.Polarity,
                MeasureSelect = isCirc ? "all" : "nearest",
                Roi = roi,
                Nominal = 0,
                LowerTolerance = -3,
                UpperTolerance = 3
            };
            _program.Items.Add(helper);
            RefreshProgram(helper.Id);
            await AdvanceGuidedFlowAsync(helper, wasAutoCreated: true);
            return;
        }
        if (_pendingDrawKind is { } profileKind)
        {
            if (MeasurementCatalog.IsRectDirect(profileKind))
            {
                var rl = Math.Min(x1, x2); var rr = Math.Max(x1, x2);
                var rt = Math.Min(y1, y2); var rb = Math.Max(y1, y2);
                if (rr - rl < 6 || rb - rt < 6) { Status("矩形检测区域过小，请拖出至少 6 × 6 px。"); return; }
                roi.X1 = rl; roi.Y1 = rt; roi.X2 = rr; roi.Y2 = rb;
                CaptureUndo();
                var addedRect = new MeasurementItem
                {
                    Name = NextUserItemName(MeasurementCatalog.KindLabel(profileKind).Split('·')[0].Split('（')[0].Trim()),
                    Kind = profileKind,
                    Roi = roi,
                    EvaluateTolerance = false,
                    EvaluateLowerTolerance = profileKind != MeasurementKind.Profile,
                    EvaluateUpperTolerance = true,
                    Nominal = 0,
                    LowerTolerance = profileKind == MeasurementKind.Profile ? 0 : -1,
                    UpperTolerance = profileKind == MeasurementKind.Profile ? 2.0 : 1,
                    ValueMode = profileKind switch
                    {
                        MeasurementKind.ExtremePoint => "top",
                        MeasurementKind.AreaPerimeter => "area",
                        MeasurementKind.Profile => "best-fit",
                        MeasurementKind.Thread => "major",
                        _ => ""
                    }
                };
                if (!keepDirectTool) ClearActiveTool();
                _program.Items.Add(addedRect); Changed($"已添加「{addedRect.Name}」；可拖四角微调矩形框或双击改模式/公差。"); SelectItem(addedRect.Id);
                await AutoMeasureAfterInteractiveEditAsync();
                return;
            }
            var isManualDirectPt = profileKind == MeasurementKind.Point && (kind == "point" || IsManualMeasureOn);
            if (profileKind == MeasurementKind.Point && !isManualDirectPt && radius < 8) { Status("边缘点扫描线过短，请穿过待测边缘拖动至少 8 px。"); return; }
            if (profileKind == MeasurementKind.Arc && radius < 4) { Status("圆弧半径过小，请从圆心拖到圆弧边界。"); return; }
            if (profileKind == MeasurementKind.PeakCircle && radius < 4) { Status("峰值圆半径过小，请从圆心向外拖动至少 4 px。"); return; }
            if (profileKind == MeasurementKind.CircularPitch && radius < 6) { Status("圆周节距半径过小，请从圆心向外拖动至少 6 px。"); return; }
            if (profileKind is MeasurementKind.EdgeWidth or MeasurementKind.CenterLine or MeasurementKind.LinearPitch or MeasurementKind.PeakLine or MeasurementKind.GaugeLine && radius < 8)
            { Status("扫描路径过短，请拖动至少 8 px。"); return; }
            if (profileKind == MeasurementKind.Arc)
            {
                var mid = Math.Atan2(y1 - y2, x2 - x1) * 180.0 / Math.PI;
                roi.StartAngleDegrees = Math.Round(mid - 45, 1);
                roi.EndAngleDegrees = Math.Round(mid + 45, 1);
            }
            CaptureUndo();
            var added = new MeasurementItem
            {
                Name = NextUserItemName(isManualDirectPt ? "手动点" : MeasurementCatalog.KindLabel(profileKind).Split('·')[0].Split('（')[0].Trim()),
                Kind = profileKind,
                ManualMeasurement = isManualDirectPt || (IsManualMeasureOn && profileKind == MeasurementKind.Arc),
                MeasureSelect = profileKind == MeasurementKind.Point ? "nearest" : "all",
                Roi = roi,
                EvaluateTolerance = false,
                Nominal = 0,
                LowerTolerance = -3,
                UpperTolerance = 3,
                EdgeTransition = MeasurementCatalog.IsPitchKind(profileKind) ? "positive" : "all",
                PitchPattern = profileKind == MeasurementKind.CircularPitch ? "positive" : "",
                CircularFullCircle = true,
                ConstructionRadius = profileKind == MeasurementKind.GaugeLine ? 0 : 10,
                ValueMode = profileKind switch
                {
                    MeasurementKind.PeakLine => "max",
                    MeasurementKind.PeakCircle => "minimum-circumscribed",
                    MeasurementKind.GaugeLine => "offset",
                    _ => ""
                }
            };
            if (!keepDirectTool) ClearActiveTool();
            _program.Items.Add(added); Changed($"已添加「{added.Name}」；双击画布要素或结果行可微调参数。"); SelectItem(added.Id);
            await AutoMeasureAfterInteractiveEditAsync();
            return;
        }
        var circle = kind == "circle";
        var isManualSeg = (_pendingManualSegment || (IsManualMeasureOn && kind == "line")) && kind != "datum";
        var isManualCirc = IsManualMeasureOn && circle;
        if (radius < (isManualSeg ? 2 : circle ? 4 : 8))
        {
            Status(circle ? "圆半径过小，请从圆心向外拖动至少 4 px。" : "直线区域过短，请沿边缘拖动至少 8 px。");
            return;
        }
        CaptureUndo();
        var item = new MeasurementItem
        {
            Name = NextUserItemName(kind == "datum" ? "基准线" : isManualSeg ? "手动线段" : isManualCirc ? "手动圆" : circle ? "圆直径" : "直线要素"),
            Kind = circle ? MeasurementKind.Circle : MeasurementKind.Line,
            ManualMeasurement = isManualSeg || isManualCirc,
            EvaluateTolerance = false,
            EdgeTransition = circle ? "all" : lineHints.Polarity,
            MeasureSelect = circle ? "all" : "nearest",
            Roi = roi,
            Nominal = 0,
            LowerTolerance = -3,
            UpperTolerance = 3
        };
        if (kind == "datum") { item.EvaluateTolerance = false; _program.Datum = new DatumSettings { Enabled = true, OriginX = x1, OriginY = y1, AngleDegrees = Math.Atan2(y2 - y1, x2 - x1) * 180 / Math.PI, LineItemId = item.Id }; }
        if (!keepDirectTool) ClearActiveTool();
        _program.Items.Add(item); Changed("已添加" + item.Name + "；可在右侧微调设计值、公差或补偿值。"); SelectItem(item.Id);
        await AutoMeasureAfterInteractiveEditAsync();
    }

    void Redraw_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { } item || !MeasurementCatalog.IsDirect(item.Kind)) return;
        if (_imagePath.Length == 0) { Status("请先导入参考图像，再重画检测区域。"); return; }
        SetStageViewMode(StageViewMode.Photo, syncInspector: false);
        if (PanModeToggle is not null) PanModeToggle.IsChecked = false;
        CanvasView.PanMode = false;
        CleanupPendingGuidedStep1Helper();
        CanvasView.GuidedFirstId = "";
        CanvasView.GuidedFlowActive = false;
        _pendingDrawKind = null; _guidedFlow = null; _redrawId = item.Id;
        CanvasView.DrawingTool = MeasurementCatalog.IsRectDirect(item.Kind) ? "rectangle"
            : item.Kind == MeasurementKind.Arc || (item.Kind == MeasurementKind.CircularPitch && !item.CircularFullCircle) ? "arc"
            : item.Kind is MeasurementKind.Circle or MeasurementKind.CircularPitch or MeasurementKind.PeakCircle ? "circle"
            : item.Kind == MeasurementKind.Point ? (item.ManualMeasurement ? "point" : "edge-point") : "line";
        ShowActiveToolGuide("重画区域", $"在图上点 2/3 点或按住左键拖拽重画「{item.Name}」的检测区域");
    }

    async void Tool_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || !_setupProgramReady) return;
        if (sender is Button clickedBtn && ReferenceEquals(_activeToolButton, clickedBtn))
        {
            ClearActiveTool("已取消当前测量工具。");
            return;
        }
        if (!await PromptImageIfMissingAsync()) return;
        SetStageViewMode(StageViewMode.Photo, syncInspector: false);
        if (PanModeToggle is not null) PanModeToggle.IsChecked = false;
        CanvasView.PanMode = false;
        CleanupPendingGuidedStep1Helper();
        CanvasView.GuidedFirstId = "";
        CanvasView.GuidedFlowActive = false;
        _redrawId = null; _guidedFlow = null; _pendingDrawKind = null; _pendingManualSegment = false;
        var btn = sender as Button;
        var tag = (string)(btn?.Tag ?? "line");
        _pendingDrawKind = tag switch
        {
            "width" => MeasurementKind.EdgeWidth,
            "center-line" => MeasurementKind.CenterLine,
            "pitch" => MeasurementKind.LinearPitch,
            "circular-pitch" => MeasurementKind.CircularPitch,
            "arc" => MeasurementKind.Arc,
            "edge-point" => MeasurementKind.Point,
            "extreme-point" => MeasurementKind.ExtremePoint,
            "area-perim" => MeasurementKind.AreaPerimeter,
            "profile" => MeasurementKind.Profile,
            "peak-line" => MeasurementKind.PeakLine,
            "peak-circle" => MeasurementKind.PeakCircle,
            "thread" => MeasurementKind.Thread,
            "gauge-line" => MeasurementKind.GaugeLine,
            _ => (MeasurementKind?)null
        };
        if (_pendingDrawKind != null)
        {
            var isRect = MeasurementCatalog.IsRectDirect(_pendingDrawKind.Value);
            CanvasView.DrawingTool = isRect ? "rectangle" : tag == "arc" ? "arc" : tag == "edge-point" ? (IsManualMeasureOn ? "point" : "edge-point") : tag is "circular-pitch" or "peak-circle" ? "circle" : "line";
            var (title, hint) = tag switch
            {
                "arc" => ("圆弧半径", "依次点 3 点定弧（起点→中点→终点），或从圆心拖到圆弧中点"),
                "edge-point" => ("边缘点", "悬停边缘单击吸附边缘点，或按住左键穿过边缘拖出短扫描线"),
                "extreme-point" => ("最大 / 最小点", "按住左键框选特征区域，自动提取最上/最下/最左/最右极值点（双击可改方向）"),
                "area-perim" => ("面积 / 周长", "按住左键框住闭合轮廓，计算物理面积与周长（双击可切换面积/周长）"),
                "profile" => ("DXF 轮廓度比对", "请先在「DXF」导入理论图纸，再框选待比对轮廓区域"),
                "thread" => ("螺丝 / 螺纹测量", "按住左键框住螺纹段，自动提取大径/中径/小径/螺距/牙型角（双击可套用 ISO 螺纹公差）"),
                "peak-line" => ("峰值线", "沿波浪/齿形边缘拖出检测区，自动提取最外侧或最内侧峰值包络线"),
                "peak-circle" => ("峰值圆", "从圆心拖到待测外轮廓，提取最小外接圆 (MCC) 或最大内切圆 (MIC)"),
                "gauge-line" => ("测量仪线", "沿参考方向拖出虚拟测量仪线（双击可设参考线偏移距离或跨边宽度模式）"),
                "circular-pitch" => ("圆周节距", "从圆周中心拖到分度圆半径处（双击列表项可设齿数与缺齿）"),
                "pitch" => ("直线节距", "沿重复边缘方向拖出扫描线（默认暗→明极性）"),
                "center-line" => ("中心线", "沿工件中心拖出扫描路径，由两侧边缘中点拟合中心线"),
                _ => ("宽度测量", "沿工件中心拖出扫描路径，卡尺沿法向测量两侧宽度")
            };
            ShowActiveToolGuide(title, hint, btn);
            return;
        }
        CanvasView.DrawingTool = tag;
        var (tTitle, tHint) = tag switch
        {
            "line" => ("直线要素", "悬停直边可自动吸附（单击确认），或按住 Alt / 左键拖拽手动画线（右键取消）"),
            "circle" => ("圆直径", "悬停圆孔可自动吸附（单击确认），或点 3 点定圆 / 拖拽画圆（右键取消）"),
            "datum" => ("建立基准", "悬停基准边可自动吸附（单击确认），或点 2 点 / 拖拽画基准线（Shift 正交）"),
            _ => ("注册定位图样", "悬停工件可自动吸附并实时预览绿色模板边缘（单击确认），或按住左键自由拖框自选特征（按住 Alt 关闭吸附）")
        };
        ShowActiveToolGuide(tTitle, tHint, btn);
    }

    async void Distance_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || !_setupProgramReady) return;
        if (sender is Button clickedBtn && ReferenceEquals(_activeToolButton, clickedBtn))
        {
            ClearActiveTool("已取消当前测量工具。");
            return;
        }
        if (!await PromptImageIfMissingAsync()) return;
        var refs = _program.Items.Where(i => MeasurementCatalog.CanReferenceGeometry(i.Kind)).ToList();
        if (refs.Count < 2)
        {
            if (!_diagnostic)
                UiDialog.Show(this, "「要素距离」用于在图上任意选择 2 个已有要素（点/圆/线）测间距。\n\n• 若要直接画并测两线/两圆/圆到线距离，请直接点上方「线－线」「圆－圆」「圆－线」；\n• 若要测交点/中点等间距，请先画出至少 2 个要素后再点此按钮。", "要素距离使用提示", MessageBoxButton.OK, MessageBoxImage.Information);
            Status("请先在图上添加至少 2 个要素，或直接使用「线－线 / 圆－圆 / 圆－线」。");
            return;
        }
        StartGuidedFlow(new GuidedFlow
        {
            Title = "要素距离", ItemNamePrefix = "要素距离", ResultKind = MeasurementKind.Distance,
            Step1Accept = "any", Step2Accept = "any",
            Step1Prompt = "在图上直接单击第 1 个已有要素（点、圆或直线）",
            Step2Prompt = "继续单击第 2 个已有要素"
        }, sender as Button);
    }

    void Delete_Click(object sender, RoutedEventArgs e) => DeleteSelectedItem();

    internal int DeleteSelectedItem(bool forceCascade = false)
    {
        if (_busy || _production || Selected is not { } item) return 0;
        var toRemove = new List<MeasurementItem> { item };
        // 1. Collect all downstream dependents recursively
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var x in _program.Items)
            {
                if (toRemove.Contains(x)) continue;
                var refsRemoved = toRemove.Any(rem =>
                    x.ReferenceA == rem.Id || x.ReferenceB == rem.Id || x.ReferenceC == rem.Id ||
                    x.ReferenceIds.Contains(rem.Id) ||
                    (x.Kind == MeasurementKind.Calculation && FormulaEvaluator.ExtractReferencedNames(x.Formula).Contains(rem.Name, StringComparer.Ordinal)));
                if (refsRemoved) { toRemove.Add(x); changed = true; }
            }
        }
        var downstreamCount = toRemove.Count - 1;

        // 2. Also auto-clean orphaned HideLabel helper features created solely for any removed composite measurement
        //    (e.g. deleting one circle/line of 圆-圆 / 圆-线 / 线-线 cascades to the distance AND removes its orphaned partner)
        var removeIds = toRemove.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var helperChanged = true;
        while (helperChanged)
        {
            helperChanged = false;
            var candidateHelpers = toRemove
                .SelectMany(r => r.ReferenceIds.Append(r.ReferenceA).Append(r.ReferenceB).Append(r.ReferenceC))
                .Where(id => !string.IsNullOrEmpty(id))
                .Distinct(StringComparer.Ordinal)
                .Select(id => _program.Items.FirstOrDefault(x => x.Id == id))
                .Where(h => h is not null && (h.IsAutoHelper == true || (h.IsAutoHelper is null && h.HideLabel)) && !removeIds.Contains(h.Id))
                .ToList();
            foreach (var helper in candidateHelpers)
            {
                if (helper is null) continue;
                var usedElsewhere = _program.Items.Any(x => !removeIds.Contains(x.Id) &&
                    (x.ReferenceA == helper.Id || x.ReferenceB == helper.Id || x.ReferenceC == helper.Id ||
                     x.ReferenceIds.Contains(helper.Id) ||
                     x.SizeReferenceId == helper.Id ||
                     (x.Kind == MeasurementKind.Calculation && FormulaEvaluator.ExtractReferencedNames(x.Formula).Contains(helper.Name, StringComparer.Ordinal))));
                if (!usedElsewhere)
                {
                    toRemove.Add(helper);
                    removeIds.Add(helper.Id);
                    helperChanged = true;
                }
            }
        }

        var breaksDatum = _program.Datum.Enabled && toRemove.Any(rem =>
            _program.Datum.LineItemId == rem.Id || _program.Datum.SecondLineItemId == rem.Id || _program.Datum.PointItemId == rem.Id);

        if ((downstreamCount > 0 || breaksDatum) && !forceCascade)
        {
            if (_diagnostic && downstreamCount > 0) return 0;
            if (!_diagnostic)
            {
                var parts = new List<string>();
                if (downstreamCount > 0)
                {
                    var extraNames = string.Join("、", toRemove.Skip(1).Take(5).Select(x => x.Name)) + (toRemove.Count > 6 ? "…" : "");
                    parts.Add($"「{item.Name}」关联了 {toRemove.Count - 1} 个组合/配套项目（{extraNames}），将一并删除。");
                }
                if (breaksDatum)
                    parts.Add("所删项目正被当前工件基准坐标系引用，删除后将自动关闭工件基准设定。");
                parts.Add("确定继续删除吗？（可随时按 Ctrl+Z 一键撤销）");
                var ans = UiDialog.Show(this, string.Join("\n\n", parts), "删除项目确认", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (ans != MessageBoxResult.Yes) return 0;
            }
        }

        CaptureUndo();
        foreach (var rem in toRemove)
        {
            _program.Items.Remove(rem);
            if (_program.Datum.LineItemId == rem.Id || _program.Datum.SecondLineItemId == rem.Id || _program.Datum.PointItemId == rem.Id)
                _program.Datum = new();
            else if (_program.Datum.BestFitItemIds.Count > 0)
            {
                var bfIdx = _program.Datum.BestFitItemIds.IndexOf(rem.Id);
                if (bfIdx >= 0)
                {
                    _program.Datum.BestFitItemIds.RemoveAt(bfIdx);
                    if (bfIdx < _program.Datum.BestFitReferencePoints.Count)
                        _program.Datum.BestFitReferencePoints.RemoveAt(bfIdx);
                    if (_program.Datum.BestFitItemIds.Count < 2)
                        _program.Datum = new();
                }
            }
        }
        foreach (var remaining in _program.Items)
        {
            if (!string.IsNullOrEmpty(remaining.SizeReferenceId) && removeIds.Contains(remaining.SizeReferenceId))
            {
                remaining.SizeReferenceId = "";
                remaining.MaterialCondition = "RFS";
            }
        }
        Changed(toRemove.Count > 1 ? $"已移除「{item.Name}」及 {toRemove.Count - 1} 个关联/配套项（可 Ctrl+Z 撤销）。" : $"已移除「{item.Name}」。");
        _ = AutoMeasureAfterInteractiveEditAsync();
        return toRemove.Count;
    }

}
