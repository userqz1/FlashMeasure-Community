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
using FlashMeasure.Core.Instrument;
using FlashMeasure.App.Controls;

namespace FlashMeasure.App;

public partial class MainWindow
{
    void ItemList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var i = Selected;
        if (!_production && !_busy && e.RemovedItems.Count > 0
            && ReferenceEquals(_quickTolPopulatedProgram, _program)
            && !string.IsNullOrEmpty(_quickTolPopulatedItemId)
            && !string.Equals(_quickTolPopulatedItemId, i?.Id, StringComparison.Ordinal))
        {
            TryFlushPendingQuickTolForItem(_quickTolPopulatedItemId);
        }
        EditorPanel.Visibility = i != null && !_production ? Visibility.Visible : Visibility.Collapsed;
        if (DuplicateButton != null) DuplicateButton.IsEnabled = !_busy && !_production && i != null;
        if (ToolbarDeleteButton != null) ToolbarDeleteButton.IsEnabled = !_busy && !_production && i != null;
        if (i == null)
        {
            CanvasView.SecondaryHighlightIds = Array.Empty<string>();
            UpdateQuickBars();
            return;
        }
        var isRef = MeasurementCatalog.IsReferenceItem(i);
        var isDirect = MeasurementCatalog.IsDirect(i.Kind);
        if (ToleranceFieldsPanel != null) ToleranceFieldsPanel.Visibility = isRef ? Visibility.Collapsed : Visibility.Visible;
        if (ReferenceOnlyNote != null) ReferenceOnlyNote.Visibility = isRef ? Visibility.Visible : Visibility.Collapsed;
        if (FullParamButton != null) FullParamButton.Content = i.Kind == MeasurementKind.Calculation ? "编辑公式…" : "完整参数…";
        if (RedrawButton != null) RedrawButton.IsEnabled = isDirect;
        EvaluateBox.IsChecked = !isRef && i.EvaluateTolerance;
        if (EvalLowerBox != null) EvalLowerBox.IsChecked = i.EvaluateLowerTolerance;
        if (EvalUpperBox != null) EvalUpperBox.IsChecked = i.EvaluateUpperTolerance;
        NameBox.Text = i.Name; NominalBox.Text = Fmt(i.Nominal); LowerToleranceBox.Text = Fmt(i.LowerTolerance); UpperToleranceBox.Text = Fmt(i.UpperTolerance);
        WidthBox.Text = Fmt(i.Roi.SearchWidth); ThresholdBox.Text = Fmt(i.EdgeThreshold);
        TransitionBox.SelectedItem = TransitionBox.Items.Cast<ComboBoxItem>().FirstOrDefault(x => (string)x.Tag == i.EdgeTransition) ?? TransitionBox.Items[0];
        DistancePanel.Visibility = i.Kind == MeasurementKind.Distance ? Visibility.Visible : Visibility.Collapsed;
        if (DistanceModeBox != null && i.Kind == MeasurementKind.Distance)
        {
            var curMode = string.IsNullOrEmpty(i.ValueMode) ? "euclidean" : i.ValueMode;
            DistanceModeBox.SelectedItem = DistanceModeBox.Items.Cast<ComboBoxItem>().FirstOrDefault(x => (string)x.Tag == curMode) ?? DistanceModeBox.Items[0];
        }
        EdgePanel.Visibility = isDirect && !i.ManualMeasurement ? Visibility.Visible : Visibility.Collapsed;
        var refs = _program.Items.Where(x => MeasurementCatalog.CanReferenceGeometry(x.Kind) && x.Id != i.Id).ToList();
        ReferenceABox.ItemsSource = refs; ReferenceBBox.ItemsSource = refs;
        ReferenceABox.SelectedItem = refs.FirstOrDefault(x => x.Id == i.ReferenceA); ReferenceBBox.SelectedItem = refs.FirstOrDefault(x => x.Id == i.ReferenceB);
        var prevCanvasSel = CanvasView.SelectedId;
        CanvasView.SelectedId = i.Id;
        CanvasView.SecondaryHighlightIds = new[] { i.ReferenceA, i.ReferenceB, i.ReferenceC }.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
        if (!string.Equals(prevCanvasSel, i.Id, StringComparison.Ordinal) && _program.Items.Any(x => x.HideLabel || x.IsAutoHelper == true))
            RefreshOverlays();
        UpdateQuickBars();
    }

    void UpdateQuickBars()
    {
        var item = Selected;
        var showPane = !_production && !IsToolBannerActive && item is not null && ToolsTabs?.SelectedIndex != 5 && !_selectedPaneDismissed;
        var showTemplatePane = !_production && !_singleMode && !IsToolBannerActive && _templateSelected && item is null
            && _integrationPlan is null && _recognitionPlan is null && !_selectedPaneDismissed;
        var showTemplateCard = !_production && !_singleMode && _integrationPlan is null && _recognitionPlan is null
            && !showPane && !showTemplatePane;

        if (SelectedFeaturePane is not null)
        {
            SelectedFeaturePane.Visibility = showPane ? Visibility.Visible : Visibility.Collapsed;
            if (showPane && item is not null)
            {
                if (PaneRedrawBtn is not null)
                {
                    var isDirect = MeasurementCatalog.IsDirect(item.Kind);
                    PaneRedrawBtn.IsEnabled = isDirect;
                    PaneRedrawBtn.Visibility = isDirect ? Visibility.Visible : Visibility.Collapsed;
                }
                UpdateSelectedFeaturePaneHeader();
            }
        }
        if (SelectedTemplatePane is not null)
            SelectedTemplatePane.Visibility = showTemplatePane ? Visibility.Visible : Visibility.Collapsed;
        if (TemplateInfoCard is not null)
            TemplateInfoCard.Visibility = showTemplateCard ? Visibility.Visible : Visibility.Collapsed;
        if (TemplateState is not null)
            TemplateState.Visibility = showTemplateCard ? Visibility.Collapsed : Visibility.Visible;
        RefreshTemplateInfoPanel();
        UpdateDistanceQuickBar();
        UpdateEdgeQuickBar();
        UpdateGeneralQuickBar();
        if (QuickTolPanel is not null)
        {
            if (showPane && item is not null)
            {
                QuickTolPanel.Visibility = Visibility.Visible;
                var sameItem = ReferenceEquals(_quickTolPopulatedProgram, _program)
                    && string.Equals(_quickTolPopulatedItemId, item.Id, StringComparison.Ordinal);
                if (!sameItem || !HasUnsavedQuickTolText(item))
                    PopulateQuickTolPanel();
            }
            else if (_production || IsToolBannerActive || Selected is null)
            {
                QuickTolPanel.Visibility = Visibility.Collapsed;
                _quickTolPopulatedItemId = "";
                _quickTolPopulatedProgram = null;
            }
        }
        if (!UiStrings.IsDefaultLanguage && SelectedFeaturePane is not null) WpfLocalizer.Apply(SelectedFeaturePane);
        if (!UiStrings.IsDefaultLanguage && SelectedTemplatePane is not null) WpfLocalizer.Apply(SelectedTemplatePane);
        if (!UiStrings.IsDefaultLanguage && TemplateInfoCard is not null) WpfLocalizer.Apply(TemplateInfoCard);
    }

    string _cachedTplThumbImgPath = "";
    long _cachedTplThumbImgTicks;
    BitmapSource? _cachedTplThumbBitmap;
    bool _syncingCadVisibilityChecks;

    BitmapSource? ResolveTemplatePreviewBitmap()
    {
        if (IsOnSetupReferenceImage() && CanvasView.ImageSource is not null)
            return CanvasView.ImageSource;
        var path = !string.IsNullOrWhiteSpace(_program.ReferenceImagePath) && File.Exists(_program.ReferenceImagePath)
            ? _program.ReferenceImagePath
            : _setupImagePath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        try
        {
            var full = Path.GetFullPath(path);
            var ticks = File.GetLastWriteTimeUtc(full).Ticks;
            if (_cachedTplThumbBitmap is not null && _cachedTplThumbImgTicks == ticks &&
                string.Equals(_cachedTplThumbImgPath, full, StringComparison.OrdinalIgnoreCase))
                return _cachedTplThumbBitmap;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(full, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            _cachedTplThumbImgPath = full;
            _cachedTplThumbImgTicks = ticks;
            _cachedTplThumbBitmap = bmp;
            return bmp;
        }
        catch { return null; }
    }

    void RefreshTemplateInfoPanel()
    {
        if (TemplateInfoCard is null || TemplateThumbPreview is null) return;
        foreach (var dynTb in new[]
        {
            TemplateSourceBadgeText, TemplateInfoLine1, TemplateInfoLine2, TemplateCadFileText,
            SelectedTemplatePaneTitle, SelectedTemplatePaneSubtitle,
            TplValSource, TplValContours, TplValAngleScale, TplValSearch, TplValMasks, TplValLastMatch,
            TplCadValFile, TplCadValLayers
        })
        {
            if (dynTb is not null) WpfLocalizer.SetSkip(dynTb, true);
        }
        var t = _program.Template;
        var cad = _program.CadOverlay;
        var hasCad = cad is { Enabled: true } && !string.IsNullOrWhiteSpace(cad.DxfPath);
        var isDxf = string.Equals(t.SourceKind, "dxf", StringComparison.OrdinalIgnoreCase);
        var contours = CanvasView?.TemplateModelContours;
        var contourCount = contours?.Count ?? 0;
        var pointCount = contours?.Sum(c => c.Count) ?? 0;
        var refBmp = ResolveTemplatePreviewBitmap();

        List<CanvasCadShape>? previewCadShapes = null;
        if (hasCad && _cachedCadDoc is not null)
        {
            try { previewCadShapes = CadImportWindow.ToCanvasShapes(_cachedCadDoc, cad!); }
            catch { }
        }
        else if (CanvasView?.CadShapes is { Count: > 0 } existingShapes)
        {
            previewCadShapes = existingShapes;
        }

        var isTplSelected = _templateSelected || string.Equals(CanvasView?.SelectedId, "template", StringComparison.Ordinal);
        TemplateThumbPreview.SetState(t, refBmp, contours, previewCadShapes, isTplSelected);
        TemplateDetailPreview?.SetState(t, refBmp, contours, previewCadShapes, isTplSelected);
        StandaloneTemplateCanvas?.SetState(t, refBmp, contours, previewCadShapes, false);
        if (TemplateStageEmptyActions is not null)
            TemplateStageEmptyActions.Visibility = !t.Enabled && !_production && !_singleMode ? Visibility.Visible : Visibility.Collapsed;
        if (TemplateStageDrawBtn is not null)
            TemplateStageDrawBtn.IsEnabled = !_busy && !_production && !_singleMode && !string.IsNullOrWhiteSpace(_setupImagePath) && File.Exists(_setupImagePath);
        if (TemplateStageDxfBtn is not null)
            TemplateStageDxfBtn.IsEnabled = !_busy && !_production && !_singleMode && _setupProgramReady;
        if (TemplateStageSettingsBtn is not null)
            TemplateStageSettingsBtn.IsEnabled = !_busy && !_production && !_singleMode && _setupProgramReady;
        if (TemplateStageVerifyBtn is not null)
            TemplateStageVerifyBtn.IsEnabled = !_busy && !_production && !_singleMode && _setupProgramReady && t.Enabled;
        if (TplCardVerifyBtn is not null)
        {
            TplCardVerifyBtn.Visibility = t.Enabled ? Visibility.Visible : Visibility.Collapsed;
            TplCardVerifyBtn.IsEnabled = !_busy && !_production && !_singleMode && _setupProgramReady && t.Enabled;
        }
        if (MenuRunPatternSearch is not null)
            MenuRunPatternSearch.IsEnabled = !_busy && !_production && !_singleMode && _setupProgramReady && t.Enabled && !string.IsNullOrWhiteSpace(_setupImagePath) && File.Exists(_setupImagePath);
        if (MenuVerifyTemplateImage is not null)
            MenuVerifyTemplateImage.IsEnabled = !_busy && !_production && !_singleMode && _setupProgramReady && t.Enabled;
        if (TemplateStageClearBtn is not null)
            TemplateStageClearBtn.IsEnabled = !_busy && !_production && !_singleMode && t.Enabled;

        TemplateInfoCard.BorderBrush = isTplSelected ? Hex("#2563EB") : (TryFindResource("BorderBrushStd") as Brush ?? Hex("#BCC4CF"));
        TemplateInfoCard.BorderThickness = isTplSelected ? new Thickness(1.2, 1.2, 1.2, 1.5) : new Thickness(0, 0, 0, 1);

        var roiW = Math.Abs(t.Roi.X2 - t.Roi.X1);
        var roiH = Math.Abs(t.Roi.Y2 - t.Roi.Y1);
        var dxfFileName = hasCad ? Path.GetFileName(cad!.DxfPath) : "";
        var maxMatches = t.MultiWorkpiece ? Math.Clamp(t.MaxWorkpieces, 1, 32) : 1;
        var angEnd = t.AngleStartDegrees + t.AngleExtentDegrees;
        var maskCount = t.IgnoreMasks?.Count ?? 0;

        if (!t.Enabled)
        {
            TemplateSourceBadge.Background = Hex("#E9EEF4");
            TemplateSourceBadge.BorderBrush = Hex("#CBD5E1");
            TemplateSourceBadgeText.Foreground = Hex("#475569");
            TemplateSourceBadgeText.Text = UiStrings.L("未建立", "None");
            TemplateInfoLine1.Text = UiStrings.L("尚未建立定位模板（按固定位置检测）", "No template (fixed-position detection)");
            TemplateInfoLine2.Text = UiStrings.L("点「设置…」框选或「DXF…」离线建模", "Click Settings… or DXF… to register");
        }
        else if (isDxf)
        {
            TemplateSourceBadge.Background = Hex("#E0F2FE");
            TemplateSourceBadge.BorderBrush = Hex("#7DD3FC");
            TemplateSourceBadgeText.Foreground = Hex("#0369A1");
            TemplateSourceBadgeText.Text = t.MultiWorkpiece
                ? UiStrings.L($"DXF · ≤{maxMatches}件", $"DXF · ≤{maxMatches}")
                : UiStrings.L("DXF 模板", "DXF");
            var contourPart = contourCount > 0
                ? UiStrings.L($"{contourCount} 轮廓 · {pointCount} 点", $"{contourCount} contours · {pointCount} pts")
                : UiStrings.L("已训练 .qgsm", "Trained .qgsm");
            TemplateInfoLine1.Text = string.IsNullOrEmpty(dxfFileName) ? contourPart : $"{dxfFileName} · {contourPart}";
            TemplateInfoLine2.Text = UiStrings.L(
                $"分数 ≥ {t.MinScore:0.00} · {t.AngleStartDegrees:0}°~{angEnd:0}° · 数量 {maxMatches}",
                $"Score ≥ {t.MinScore:0.00} · {t.AngleStartDegrees:0}°~{angEnd:0}° · Max {maxMatches}");
        }
        else
        {
            TemplateSourceBadge.Background = Hex("#E6F6EC");
            TemplateSourceBadge.BorderBrush = Hex("#86EFAC");
            TemplateSourceBadgeText.Foreground = Hex("#137333");
            TemplateSourceBadgeText.Text = t.MultiWorkpiece
                ? UiStrings.L($"图像 · ≤{maxMatches}件", $"Image · ≤{maxMatches}")
                : UiStrings.L("图像模板", "Image");
            var contourPart = contourCount > 0
                ? UiStrings.L($" · {contourCount} 轮廓 ({pointCount} 点)", $" · {contourCount} contours ({pointCount} pts)")
                : "";
            TemplateInfoLine1.Text = $"{roiW:0}×{roiH:0} px{contourPart}";
            var maskNote = maskCount > 0 ? UiStrings.L($" · 屏蔽 {maskCount}", $" · {maskCount} mask") : "";
            TemplateInfoLine2.Text = UiStrings.L(
                $"分数 ≥ {t.MinScore:0.00} · {t.AngleStartDegrees:0}°~{angEnd:0}° · 数量 {maxMatches}{maskNote}",
                $"Score ≥ {t.MinScore:0.00} · {t.AngleStartDegrees:0}°~{angEnd:0}° · Max {maxMatches}{maskNote}");
        }

        // Sync CAD strip inside compact card and CAD card inside expanded Template Inspector
        if (TemplateCadStrip is not null)
        {
            TemplateCadStrip.Visibility = hasCad ? Visibility.Visible : Visibility.Collapsed;
            if (hasCad)
            {
                var layerSuffix = "";
                if (_cachedCadDoc is { Layers.Count: > 0 } doc)
                {
                    var activeLayers = doc.Layers.Count(l => !DxfImporter.IsLayerExcluded(l.Name, cad!.ExcludedLayers));
                    layerSuffix = UiStrings.L($" · {activeLayers}/{doc.Layers.Count} 层", $" · {activeLayers}/{doc.Layers.Count} layers");
                }
                TemplateCadFileText.Text = dxfFileName + layerSuffix;
            }
        }

        _syncingCadVisibilityChecks = true;
        if (TemplateShowCadCheck is not null) TemplateShowCadCheck.IsChecked = cad?.Visible == true;
        if (SelectedTemplateShowCadCheck is not null) SelectedTemplateShowCadCheck.IsChecked = cad?.Visible == true;
        _syncingCadVisibilityChecks = false;

        // Populate expanded SelectedTemplatePane
        if (SelectedTemplatePaneTitle is not null)
        {
            SelectedTemplatePaneTitle.Text = !t.Enabled
                ? UiStrings.L("定位模板 · 未建立", "Location Template · None")
                : isDxf
                    ? UiStrings.L("定位模板 · DXF 轮廓模板", "Location Template · DXF Contour")
                    : UiStrings.L("定位模板 · 图像形状模板", "Location Template · Image Shape");

            if (TplPaneRedrawBtn is not null) TplPaneRedrawBtn.IsEnabled = !_busy && !string.IsNullOrWhiteSpace(_setupImagePath) && File.Exists(_setupImagePath);
            if (TplPaneSearchBtn is not null) TplPaneSearchBtn.IsEnabled = !_busy && t.Enabled && !string.IsNullOrWhiteSpace(_setupImagePath) && File.Exists(_setupImagePath);
            if (TplPaneVerifyBtn is not null) TplPaneVerifyBtn.IsEnabled = !_busy && t.Enabled;
            if (TplPaneClearBtn is not null) TplPaneClearBtn.IsEnabled = !_busy && t.Enabled;

            if (!t.Enabled)
            {
                SelectedTemplatePaneSubtitle.Text = UiStrings.L("当前按固定像素位置检测，无旋转/位移补偿", "Fixed-position mode (no rotation/shift tracking)");
                SelectedTemplatePaneSubtitle.Foreground = Hex("#64748B");
                TplValSource.Text = UiStrings.L("未注册", "Not registered");
                TplValContours.Text = "—";
                TplValAngleScale.Text = "—";
                TplValSearch.Text = "—";
                TplValMasks.Text = UiStrings.L("0 个", "0");
            }
            else
            {
                var metricLabel = (t.Metric ?? "use_polarity") switch
                {
                    "ignore_global_polarity" => UiStrings.L("忽略整体极性", "Ignore Global"),
                    "ignore_local_polarity" => UiStrings.L("忽略局部极性", "Ignore Local"),
                    _ => UiStrings.L("考虑极性", "Use Polarity")
                };
                var contrastLabel = string.Equals(t.ContrastMode, "fixed", StringComparison.OrdinalIgnoreCase)
                    ? UiStrings.L($"手动 [{t.ContrastLow:0},{t.ContrastHigh:0}]", $"Manual [{t.ContrastLow:0},{t.ContrastHigh:0}]")
                    : UiStrings.L("自动对比度", "Auto Contrast");
                var scaleLabel = t.ScaleMode switch
                {
                    "isotropic" => UiStrings.L($"等比 {t.ScaleMin:0.##}×~{t.ScaleMax:0.##}×", $"Iso {t.ScaleMin:0.##}×~{t.ScaleMax:0.##}×"),
                    "anisotropic" => UiStrings.L($"异向 R[{t.ScaleRowMin:0.##}~{t.ScaleRowMax:0.##}]", $"Aniso R[{t.ScaleRowMin:0.##}~{t.ScaleRowMax:0.##}]"),
                    _ => UiStrings.L("不缩放 (1.00×)", "Fixed (1.00×)")
                };

                TplValSource.Text = isDxf
                    ? (string.IsNullOrEmpty(dxfFileName) ? UiStrings.L("DXF 矢量轮廓", "DXF Vector Contours") : $"DXF · {dxfFileName}")
                    : UiStrings.L($"图像 ROI {roiW:0}×{roiH:0} px", $"Image ROI {roiW:0}×{roiH:0} px");
                TplValContours.Text = contourCount > 0
                    ? UiStrings.L($"{contourCount} 条轮廓 · {pointCount} 特征点 · {metricLabel} · {contrastLabel}", $"{contourCount} contours · {pointCount} pts · {metricLabel} · {contrastLabel}")
                    : $"{metricLabel} · {contrastLabel}";
                TplValAngleScale.Text = $"{t.AngleStartDegrees:0.#}° ~ {angEnd:0.#}° · {scaleLabel}";
                TplValSearch.Text = UiStrings.L(
                    $"最小分数 {t.MinScore:0.000} · 查找 {maxMatches} 件 · 重叠 ≤ {t.MaxOverlap:0.00}",
                    $"Min Score {t.MinScore:0.000} · Max {maxMatches} · Overlap ≤ {t.MaxOverlap:0.00}");
                TplValMasks.Text = UiStrings.L($"{maskCount} 个", $"{maskCount}");

                if (_lastRun is { Located: true } run)
                {
                    var matchMsg = run.Workpieces.Count > 1
                        ? UiStrings.L($"检出 {run.Workpieces.Count} 件 · 最高分数 {run.LocationScore:0.000} · {run.AngleDegrees:+0.0;-0.0;0.0}°", $"Found {run.Workpieces.Count} · Top {run.LocationScore:0.000} · {run.AngleDegrees:+0.0;-0.0;0.0}°")
                        : UiStrings.L($"已定位 · 分数 {run.LocationScore:0.000} · {run.AngleDegrees:+0.0;-0.0;0.0}°", $"Located · Score {run.LocationScore:0.000} · {run.AngleDegrees:+0.0;-0.0;0.0}°");
                    SelectedTemplatePaneSubtitle.Text = matchMsg;
                    SelectedTemplatePaneSubtitle.Foreground = Hex("#14704E");
                    TplValLastMatch.Text = matchMsg;
                    TplValLastMatch.Foreground = Hex("#14704E");
                }
                else if (_lastRun is { Located: false })
                {
                    SelectedTemplatePaneSubtitle.Text = UiStrings.L("最近图样搜索未检出匹配", "Last pattern search: no match");
                    SelectedTemplatePaneSubtitle.Foreground = Hex("#C42B2B");
                    TplValLastMatch.Text = UiStrings.L("未检出（可调低最小分数或检查角度范围）", "Not found (lower score or widen angle)");
                    TplValLastMatch.Foreground = Hex("#C42B2B");
                }
                else
                {
                    SelectedTemplatePaneSubtitle.Text = contourCount > 0
                        ? UiStrings.L($"{contourCount} 条轮廓 ({pointCount} 点) · 可换图验证或按 F5", $"{contourCount} contours ({pointCount} pts) · Verify or press F5")
                        : UiStrings.L("已注册 · 可换图验证或按 F5", "Registered · Verify or press F5");
                    SelectedTemplatePaneSubtitle.Foreground = Hex("#2E5F91");
                    TplValLastMatch.Text = UiStrings.L("尚未执行定位", "Not run yet");
                    TplValLastMatch.Foreground = Hex("#475569");
                }
            }
        }

        if (SelectedTemplateCadCard is not null)
        {
            SelectedTemplateCadCard.Visibility = hasCad ? Visibility.Visible : Visibility.Collapsed;
            if (hasCad)
            {
                TplCadValFile.Text = dxfFileName;
                if (_cachedCadDoc is { } doc)
                {
                    var activeLayers = doc.Layers.Count(l => !DxfImporter.IsLayerExcluded(l.Name, cad!.ExcludedLayers));
                    var activeEnts = doc.Entities.Count(e => !DxfImporter.IsLayerExcluded(e.Layer, cad!.ExcludedLayers));
                    TplCadValLayers.Text = UiStrings.L(
                        $"图层 {activeLayers}/{doc.Layers.Count} · {activeEnts} 几何实体 · {doc.ToleranceAnnotationCount} 条公差标注 · 比例 {cad!.Scale:0.###}",
                        $"Layers {activeLayers}/{doc.Layers.Count} · {activeEnts} entities · {doc.ToleranceAnnotationCount} tol · Scale {cad!.Scale:0.###}");
                }
                else
                {
                    TplCadValLayers.Text = UiStrings.L($"比例 {cad!.Scale:0.###} · 旋转 {cad.RotationDegrees:0.##}°", $"Scale {cad!.Scale:0.###} · Rot {cad.RotationDegrees:0.##}°");
                }
            }
        }

        if (TemplateStageSummaryText is not null)
        {
            WpfLocalizer.SetSkip(TemplateStageSummaryText, true);
            TemplateStageSummaryText.Text = !t.Enabled
                ? UiStrings.L("尚未建立定位模板（可框选图像或由 DXF 离线建立）", "No template registered (frame image ROI or import DXF)")
                : isDxf
                    ? UiStrings.L(
                        $"DXF 轮廓模板 · {(string.IsNullOrEmpty(dxfFileName) ? "CAD" : dxfFileName)} · {contourCount} 轮廓 ({pointCount} 点) · 分数 ≥ {t.MinScore:0.00}",
                        $"DXF Template · {(string.IsNullOrEmpty(dxfFileName) ? "CAD" : dxfFileName)} · {contourCount} contours ({pointCount} pts) · Score ≥ {t.MinScore:0.00}")
                    : UiStrings.L(
                        $"图像形状模板 · {roiW:0}×{roiH:0} px · {contourCount} 轮廓 ({pointCount} 点) · 分数 ≥ {t.MinScore:0.00}",
                        $"Image Template · {roiW:0}×{roiH:0} px · {contourCount} contours ({pointCount} pts) · Score ≥ {t.MinScore:0.00}");
        }
        RefreshStageViewUi();
    }

    internal enum StageViewMode { Photo, Dxf, Template }
    StageViewMode _stageViewMode = StageViewMode.Photo;
    internal StageViewMode CurrentStageViewMode => _stageViewMode;

    internal void SetStageViewMode(StageViewMode mode, bool syncInspector = true)
    {
        if (_singleMode) mode = StageViewMode.Photo;
        _stageViewMode = mode;
        if (PhotoStageHost is not null) PhotoStageHost.Visibility = mode == StageViewMode.Photo ? Visibility.Visible : Visibility.Collapsed;
        if (DxfStageHost is not null) DxfStageHost.Visibility = mode == StageViewMode.Dxf ? Visibility.Visible : Visibility.Collapsed;
        if (TemplateStageHost is not null) TemplateStageHost.Visibility = mode == StageViewMode.Template ? Visibility.Visible : Visibility.Collapsed;

        RefreshStageViewUi();

        if (mode == StageViewMode.Dxf)
        {
            RefreshStandaloneDxfView(fitToView: true);
        }
        else if (mode == StageViewMode.Template)
        {
            StandaloneTemplateCanvas?.FitToView();
            if (syncInspector && !_production && !_singleMode && _integrationPlan is null && _recognitionPlan is null)
            {
                _templateSelected = true;
                _selectedPaneDismissed = false;
                ItemList.SelectedItem = null;
                UpdateQuickBars();
            }
            else
            {
                RefreshTemplateInfoPanel();
            }
        }
        else if (mode == StageViewMode.Photo && syncInspector && _templateSelected && CanvasView?.SelectedId != "template")
        {
            _templateSelected = false;
            UpdateQuickBars();
        }
    }

    void RefreshStageViewUi()
    {
        if (StageViewBar is null) return;
        StageViewBar.Visibility = _singleMode ? Visibility.Collapsed : Visibility.Visible;
        if (ViewTabPhoto is not null)
        {
            WpfLocalizer.SetSkip(ViewTabPhoto, true);
            ViewTabPhoto.IsChecked = _stageViewMode == StageViewMode.Photo;
            ViewTabPhoto.Content = _lastRun is { Located: true }
                ? UiStrings.L("原图 · 已匹配结果", "Photo · Matched")
                : UiStrings.L("原图 / 匹配结果", "Photo / Match");
        }
        if (ViewTabDxf is not null)
        {
            WpfLocalizer.SetSkip(ViewTabDxf, true);
            ViewTabDxf.IsChecked = _stageViewMode == StageViewMode.Dxf;
            var hasCad = _program.CadOverlay is { Enabled: true } && !string.IsNullOrWhiteSpace(_program.CadOverlay.DxfPath);
            ViewTabDxf.Content = hasCad
                ? UiStrings.L($"DXF 图纸 ({Path.GetFileName(_program.CadOverlay.DxfPath)})", $"DXF ({Path.GetFileName(_program.CadOverlay.DxfPath)})")
                : UiStrings.L("DXF 图纸", "DXF Drawing");
        }
        if (ViewTabTemplate is not null)
        {
            WpfLocalizer.SetSkip(ViewTabTemplate, true);
            ViewTabTemplate.IsChecked = _stageViewMode == StageViewMode.Template;
            ViewTabTemplate.Content = !_program.Template.Enabled
                ? UiStrings.L("定位模板", "Template")
                : string.Equals(_program.Template.SourceKind, "dxf", StringComparison.OrdinalIgnoreCase)
                    ? UiStrings.L("定位模板 (DXF)", "Template (DXF)")
                    : UiStrings.L("定位模板 (图像)", "Template (Image)");
        }
        if (StageViewStatusText is not null)
        {
            WpfLocalizer.SetSkip(StageViewStatusText, true);
            StageViewStatusText.Text = _stageViewMode switch
            {
                StageViewMode.Dxf => UiStrings.L("独立 DXF 视图 · 不依赖照片", "Standalone DXF view · independent of photo"),
                StageViewMode.Template => UiStrings.L("独立模板视图 · 不依赖照片", "Standalone template view · independent of photo"),
                _ => _lastRun is { Located: true }
                    ? UiStrings.L("当前显示：实测匹配定位结果", "Showing matched localization results")
                    : UiStrings.L("原图仅在匹配/对齐后叠加模板与 DXF", "Photo overlays template & DXF only after match/align")
            };
        }
        if (DxfStageImportBtn is not null) DxfStageImportBtn.IsEnabled = !_busy && !_production && _setupProgramReady;
        if (DxfStageTrainBtn is not null) DxfStageTrainBtn.IsEnabled = !_busy && !_production && _setupProgramReady && _program.CadOverlay is { Enabled: true } && File.Exists(_program.CadOverlay.DxfPath);
    }

    void RefreshStandaloneDxfView(bool fitToView = false)
    {
        if (StandaloneDxfCanvas is null) return;
        var cad = _program.CadOverlay;
        var hasCad = cad is { Enabled: true } && !string.IsNullOrWhiteSpace(cad.DxfPath) && File.Exists(cad.DxfPath);
        if (DxfStageEmptyHint is not null)
            DxfStageEmptyHint.Visibility = hasCad ? Visibility.Collapsed : Visibility.Visible;
        if (DxfStageSummaryText is not null) WpfLocalizer.SetSkip(DxfStageSummaryText, true);

        if (!hasCad)
        {
            StandaloneDxfCanvas.CadShapes = [];
            if (DxfStageSummaryText is not null)
                DxfStageSummaryText.Text = UiStrings.L("尚未导入 DXF 图纸", "No DXF drawing imported");
            RefreshStageViewUi();
            return;
        }

        var doc = _cachedCadDoc;
        if (doc is null || !string.Equals(_cachedCadDocPath, Path.GetFullPath(cad!.DxfPath), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var full = Path.GetFullPath(cad!.DxfPath);
                if (!DxfImporter.ContainsAdvancedDxfEntities(full))
                {
                    doc = DxfImporter.Parse(full);
                    _cachedCadDoc = doc;
                    _cachedCadDocPath = full;
                    _cachedCadDocTicks = File.GetLastWriteTimeUtc(full).Ticks;
                }
            }
            catch { doc = null; }
        }

        if (doc is null)
        {
            StandaloneDxfCanvas.CadShapes = [];
            if (DxfStageSummaryText is not null)
                DxfStageSummaryText.Text = UiStrings.L($"正在解析 {Path.GetFileName(cad!.DxfPath)}…", $"Parsing {Path.GetFileName(cad!.DxfPath)}…");
            return;
        }

        const int vW = 1280, vH = 960;
        var (minX, minY, maxX, maxY) = DxfImporter.ComputeFilteredBounds(doc, cad!.ExcludedLayers);
        var bw = Math.Max(1e-6, maxX - minX);
        var bh = Math.Max(1e-6, maxY - minY);
        var fitScale = Math.Min((vW * 0.78) / bw, (vH * 0.78) / bh);
        var cx = (minX + maxX) * 0.5;
        var cy = (minY + maxY) * 0.5;
        var standaloneSettings = new CadOverlaySettings
        {
            Enabled = true,
            Visible = true,
            DxfPath = cad.DxfPath,
            Scale = fitScale,
            OffsetX = vW * 0.5 - cx * fitScale,
            OffsetY = vH * 0.5 + (cad.FlipY ? cy * fitScale : -cy * fitScale),
            RotationDegrees = 0,
            FlipY = cad.FlipY,
            ExcludedLayers = [.. (cad.ExcludedLayers ?? [])],
            ApplyParsedTolerances = cad.ApplyParsedTolerances,
            IsAligned = false
        };

        StandaloneDxfCanvas.SetVirtualCanvasSize(vW, vH);
        StandaloneDxfCanvas.ShowCad = true;
        StandaloneDxfCanvas.CadShapes = CadImportWindow.ToCanvasShapes(doc, standaloneSettings, includeAnnotations: true);
        if (fitToView) StandaloneDxfCanvas.FitToView();

        if (DxfStageSummaryText is not null)
        {
            var activeLayers = doc.Layers.Count(l => !DxfImporter.IsLayerExcluded(l.Name, cad.ExcludedLayers));
            var activeEnts = doc.Entities.Count(e => !DxfImporter.IsLayerExcluded(e.Layer, cad.ExcludedLayers));
            var alignBadge = cad.IsAligned ? UiStrings.L("已对齐原图", "Aligned to Photo") : UiStrings.L("仅独立图纸（未对齐原图）", "Standalone (Not aligned)");
            DxfStageSummaryText.Text = UiStrings.L(
                $"{Path.GetFileName(cad.DxfPath)} · {activeEnts} 实体 · {activeLayers}/{doc.Layers.Count} 层 · {doc.ToleranceAnnotationCount} 条公差 · {alignBadge}",
                $"{Path.GetFileName(cad.DxfPath)} · {activeEnts} entities · {activeLayers}/{doc.Layers.Count} layers · {doc.ToleranceAnnotationCount} tol · {alignBadge}");
        }
        RefreshStageViewUi();
    }

    void ViewTabPhoto_Click(object sender, RoutedEventArgs e) => SetStageViewMode(StageViewMode.Photo, syncInspector: true);
    void ViewTabDxf_Click(object sender, RoutedEventArgs e) => SetStageViewMode(StageViewMode.Dxf, syncInspector: false);
    void ViewTabTemplate_Click(object sender, RoutedEventArgs e) => SetStageViewMode(StageViewMode.Template, syncInspector: true);
    void DxfStageFit_Click(object sender, RoutedEventArgs e) => StandaloneDxfCanvas?.FitToView();
    void TemplateStageFit_Click(object sender, RoutedEventArgs e) => StandaloneTemplateCanvas?.FitToView();

    void TemplateStageDrawImage_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || _singleMode || !_setupProgramReady) return;
        SetStageViewMode(StageViewMode.Photo, syncInspector: false);
        Tool_Click(BtnTemplate, e);
    }

    async void TrainDxfTemplateDirect_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || _singleMode || !_setupProgramReady) return;
        var cad = _program.CadOverlay;
        if (cad is not { Enabled: true } || string.IsNullOrWhiteSpace(cad.DxfPath) || !File.Exists(cad.DxfPath))
        {
            await OpenCadImportAsync(forceDefaultTrainTemplate: true);
            return;
        }
        var hasPhoto = !string.IsNullOrWhiteSpace(_setupImagePath) && File.Exists(_setupImagePath);
        CadTemplateTrainResult? trainRes = null;
        await Guard(async () =>
        {
            CaptureUndo();
            trainRes = await _engine.TrainTemplateFromDxfAsync(_program, cad.DxfPath, cad, hasPhoto && cad.IsAligned ? _setupImagePath : null);
            _lastRun = null;
            _dirty = true;
            RefreshProgram();
            UpdateControls();
        });
        if (trainRes is not null)
        {
            SetStageViewMode(StageViewMode.Template, syncInspector: true);
            Status(trainRes.Message + "。");
        }
    }

    static bool IsInsideInteractiveChild(DependencyObject? source, DependencyObject stopAt)
    {
        var cur = source;
        while (cur is not null && !ReferenceEquals(cur, stopAt))
        {
            if (cur is System.Windows.Controls.Primitives.ButtonBase) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    void TemplateInfoCard_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_busy || _production || _singleMode || !_setupProgramReady) return;
        if (IsInsideInteractiveChild(e.OriginalSource as DependencyObject, TemplateInfoCard)) return;
        if (e.ClickCount >= 2)
        {
            TemplateSettings_Click(sender, new RoutedEventArgs());
            return;
        }
        SetStageViewMode(StageViewMode.Template, syncInspector: true);
    }

    void TemplateDetailPreview_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_busy || _production || _singleMode || !_setupProgramReady) return;
        if (e.ClickCount >= 2) TemplateSettings_Click(sender, new RoutedEventArgs());
    }

    void TemplateShowCadCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingCadVisibilityChecks || _program.CadOverlay is not { Enabled: true } cad) return;
        var on = (sender as CheckBox)?.IsChecked == true;
        cad.Visible = on;
        if (!_production && !_singleMode) _dirty = true;
        RefreshCadOverlay();
        RefreshTemplateInfoPanel();
        Status(on ? "已在主画面显示 CAD (DXF) 线框。" : "已隐藏主画面 CAD (DXF) 线框。");
    }

    void ToggleCadOverlay_Click(object sender, RoutedEventArgs e)
    {
        if (_program.CadOverlay is not { Enabled: true } cad)
        {
            if (MenuShowCad is not null) MenuShowCad.IsChecked = false;
            return;
        }
        var on = MenuShowCad.IsChecked;
        cad.Visible = on;
        if (!_production && !_singleMode) _dirty = true;
        RefreshCadOverlay();
        RefreshTemplateInfoPanel();
        Status(on ? "已在主画面显示 CAD (DXF) 线框。" : "已隐藏主画面 CAD (DXF) 线框。");
    }

    async void TemplateImportDxf_Click(object sender, RoutedEventArgs e) => await OpenCadImportAsync(forceDefaultTrainTemplate: true);

    void ClearTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || _singleMode || !_program.Template.Enabled) return;
        CaptureUndo();
        _program.Template = new TemplateSettings();
        Changed("已清除定位模板（当前回退为固定位置检测，按 Ctrl+Z 可撤销）。");
        RefreshTemplateInfoPanel();
    }

    void UpdateSelectedFeaturePaneHeader()
    {
        if (SelectedPaneTitle is null || SelectedPaneValue is null || Selected is not { } item) return;
        var kindShort = item.ManualMeasurement && item.Kind == MeasurementKind.Line
            ? "手动线段"
            : MeasurementCatalog.KindLabel(item.Kind).Split('（')[0].Split('·')[0].Trim();
        SelectedPaneTitle.Text = $"{item.Name} · {kindShort}";
        var res = _lastRun?.Items.FirstOrDefault(r => r.ItemId == item.Id);
        if (res is null)
        {
            SelectedPaneValue.Text = "等待试测或按 F5 执行测量";
            SelectedPaneValue.Foreground = Hex("#4B637D");
            return;
        }
        var isRef = MeasurementCatalog.IsReferenceItem(item);
        if (res.Value is double val)
        {
            if (!isRef && item.EvaluateTolerance)
            {
                var verdictTag = res.IsWarning ? "警告OK" : res.Verdict;
                var tolSpan = (res.HasLowerLimit, res.HasUpperLimit) switch
                {
                    (true, true) => $"[{Fmt(res.LowerLimit, res.Unit)} ~ {Fmt(res.UpperLimit, res.Unit)}]",
                    (false, true) => $"[≤ {Fmt(res.UpperLimit, res.Unit)}]",
                    (true, false) => $"[≥ {Fmt(res.LowerLimit, res.Unit)}]",
                    _ => ""
                };
                SelectedPaneValue.Text = string.IsNullOrEmpty(tolSpan)
                    ? $"实测 {Fmt(val, res.Unit)} {res.Unit}  ·  {verdictTag}"
                    : $"实测 {Fmt(val, res.Unit)} {res.Unit}  {tolSpan}  ·  {verdictTag}";
                SelectedPaneValue.Foreground = res.Verdict == "NG" ? Hex("#C42B2B") : res.IsWarning ? Hex("#9A6700") : Hex("#14704E");
            }
            else if (isRef)
            {
                SelectedPaneValue.Text = $"跨度 {Fmt(val, res.Unit)} {res.Unit}  ·  参考要素";
                SelectedPaneValue.Foreground = Hex("#17599E");
            }
            else
            {
                SelectedPaneValue.Text = $"实测 {Fmt(val, res.Unit)} {res.Unit}  ·  未启用公差判定";
                SelectedPaneValue.Foreground = Hex("#2E5F91");
            }
        }
        else if (res.IsReference && res.Verdict == "OK")
        {
            SelectedPaneValue.Text = item.Kind == MeasurementKind.TangentCircle && !string.IsNullOrWhiteSpace(res.EvaluationMethod)
                ? res.EvaluationMethod
                : "参考要素 · 已定位";
            SelectedPaneValue.Foreground = Hex("#17599E");
        }
        else
        {
            SelectedPaneValue.Text = string.IsNullOrWhiteSpace(res.Message) ? "未测出" : "未测出 · " + res.Message;
            SelectedPaneValue.Foreground = Hex("#B85B00");
        }
        if (!UiStrings.IsDefaultLanguage)
        {
            WpfLocalizer.Apply(SelectedPaneTitle);
            WpfLocalizer.Apply(SelectedPaneValue);
        }
    }

    void QuickTolToggle_Click(object sender, RoutedEventArgs e)
    {
        if (QuickTolPanel is null || _production || Selected is null) return;
        PopulateQuickTolPanel();
        QuickTolPanel.Visibility = Visibility.Visible;
        if (EdgeQuickTolBtn is not null) EdgeQuickTolBtn.Visibility = Visibility.Collapsed;
        QuickTolPanel.BringIntoView();
        QuickTolNomBox.Focus();
        QuickTolNomBox.SelectAll();
    }

    void QuickTolClose_Click(object sender, RoutedEventArgs e)
    {
        if (QuickTolPanel is not null) QuickTolPanel.Visibility = Visibility.Collapsed;
        if (EdgeQuickTolBtn is not null && Selected is not null) EdgeQuickTolBtn.Visibility = Visibility.Visible;
    }

    string _quickTolPopulatedItemId = "";
    MeasurementProgram? _quickTolPopulatedProgram;

    bool HasUnsavedQuickTolText(MeasurementItem i)
    {
        if (QuickTolPanel?.Visibility != Visibility.Visible) return false;
        if (!ReferenceEquals(_quickTolPopulatedProgram, _program)) return false;
        if (!string.Equals((QuickTolNameBox.Text ?? "").Trim(), i.Name, StringComparison.Ordinal)) return true;
        if (MeasurementCatalog.IsReferenceItem(i)) return false;
        return !string.Equals(QuickTolNomBox.Text, Fmt(i.Nominal), StringComparison.Ordinal)
            || !string.Equals(QuickTolLowBox.Text, Fmt(i.LowerTolerance), StringComparison.Ordinal)
            || !string.Equals(QuickTolHighBox.Text, Fmt(i.UpperTolerance), StringComparison.Ordinal)
            || (QuickOffsetBox is not null && !string.Equals(QuickOffsetBox.Text, Fmt(i.ValueOffset), StringComparison.Ordinal));
    }

    void TryFlushPendingQuickTolForItem(string itemId)
    {
        if (QuickTolPanel?.Visibility != Visibility.Visible || !ReferenceEquals(_quickTolPopulatedProgram, _program)) return;
        var prev = _program.Items.FirstOrDefault(x => x.Id == itemId);
        if (prev is null || !HasUnsavedQuickTolText(prev)) return;
        try
        {
            var isRef = MeasurementCatalog.IsReferenceItem(prev);
            var newName = !string.IsNullOrWhiteSpace(QuickTolNameBox.Text) ? QuickTolNameBox.Text.Trim() : prev.Name;
            if (!string.Equals(newName, prev.Name, StringComparison.Ordinal)
                && _program.Items.Any(x => x.Id != prev.Id && string.Equals(x.Name, newName, StringComparison.Ordinal)))
                return;

            double nominal = prev.Nominal, lower = prev.LowerTolerance, upper = prev.UpperTolerance, offset = prev.ValueOffset;
            bool evalTol = prev.EvaluateTolerance, evalLow = prev.EvaluateLowerTolerance, evalHigh = prev.EvaluateUpperTolerance;
            if (!isRef)
            {
                if (!double.TryParse(QuickTolNomBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out nominal) || !double.IsFinite(nominal)) return;
                if (!double.TryParse(QuickTolLowBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out lower) || !double.IsFinite(lower)) return;
                if (!double.TryParse(QuickTolHighBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out upper) || !double.IsFinite(upper)) return;
                if (QuickOffsetBox is not null && !string.IsNullOrWhiteSpace(QuickOffsetBox.Text))
                {
                    if (!double.TryParse(QuickOffsetBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out offset) || !double.IsFinite(offset)) return;
                }
                evalTol = QuickTolEvalBox.IsChecked == true;
                evalLow = QuickTolEvalLowBox.IsChecked != false;
                evalHigh = QuickTolEvalHighBox.IsChecked != false;
                if (!prev.EvaluateTolerance && !evalTol &&
                    (ChangedFromDisplayed(nominal, prev.Nominal) || ChangedFromDisplayed(lower, prev.LowerTolerance) || ChangedFromDisplayed(upper, prev.UpperTolerance)))
                    evalTol = true;
                ValidateToleranceLimits(evalTol, evalLow, evalHigh, lower, upper);
            }

            CaptureUndo();
            RenameItemAndUpdateFormulas(prev, newName);
            if (!isRef)
            {
                prev.Nominal = nominal;
                prev.LowerTolerance = lower;
                prev.UpperTolerance = upper;
                prev.ValueOffset = offset;
                prev.EvaluateTolerance = evalTol;
                prev.EvaluateLowerTolerance = evalLow;
                prev.EvaluateUpperTolerance = evalHigh;
            }
            if (!_singleMode) _dirty = true;
            Status($"已自动保存「{prev.Name}」的快速公差修改。");
        }
        catch
        {
            // Keep UI switch non-blocking if user typed incomplete/invalid text
        }
    }

    void PopulateQuickTolPanel()
    {
        if (QuickTolPanel is null || Selected is not { } i) return;
        _quickTolPopulatedProgram = _program;
        _quickTolPopulatedItemId = i.Id;
        var isRef = MeasurementCatalog.IsReferenceItem(i);
        if (QuickTolHeaderText is not null) QuickTolHeaderText.Text = isRef ? "名称设定" : "名称与公差设定";
        QuickTolNameBox.Text = i.Name;
        QuickTolLimitsGroup.Visibility = isRef ? Visibility.Collapsed : Visibility.Visible;
        QuickTolRefNote.Visibility = isRef ? Visibility.Visible : Visibility.Collapsed;
        QuickTolNomBox.Text = Fmt(i.Nominal);
        QuickTolLowBox.Text = Fmt(i.LowerTolerance);
        QuickTolHighBox.Text = Fmt(i.UpperTolerance);
        if (QuickOffsetBox is not null) QuickOffsetBox.Text = Fmt(i.ValueOffset);
        QuickTolEvalBox.IsChecked = !isRef && i.EvaluateTolerance;
        QuickTolEvalLowBox.IsChecked = i.EvaluateLowerTolerance;
        QuickTolEvalHighBox.IsChecked = i.EvaluateUpperTolerance;
        if (QuickIso286Row is not null)
        {
            var supportsIso286 = !isRef
                && !MeasurementCatalog.IsGeometricTolerance(i.Kind)
                && i.Kind is not (MeasurementKind.Angle or MeasurementKind.Calculation or MeasurementKind.Profile or MeasurementKind.Thread)
                && !(i.Kind == MeasurementKind.AreaPerimeter && i.ValueMode != "perimeter")
                && !(i.Kind == MeasurementKind.Chamfer && i.ValueMode == "angle")
                && !(MeasurementCatalog.IsPitchKind(i.Kind) && i.PitchMeasureType == "angle");
            QuickIso286Row.Visibility = supportsIso286 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (QuickTolFeedbackText is not null) QuickTolFeedbackText.Text = "";
    }

    async void QuickIso286Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { } item) return;
        if (_program.Calibration.Method == "none")
        {
            UiDialog.Show(this,
                "当前程序尚未标定（测量单位为 px），不能将基于毫米 (mm) 的 ISO 286 孔轴配合公差直接套用到像素尺寸。\n请先完成光学标定后再套用。",
                "未标定单位禁止套用", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!double.TryParse(QuickTolNomBox.Text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var nom) || !double.IsFinite(nom) || nom <= 0)
        {
            var cur = _lastRun?.Items.FirstOrDefault(r => r.ItemId == item.Id);
            if (cur?.Value is double mv && double.IsFinite(mv) && mv > 0)
            {
                nom = Math.Round(mv, 2);
                QuickTolNomBox.Text = nom.ToString("0.###", CultureInfo.InvariantCulture);
            }
            else
            {
                UiDialog.Show(this,
                    "请先在上方「设计值」填入大于 0 的公称尺寸（或点击「← 实测」自动读取）。",
                    "ISO 286 孔轴套用", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
        var calUnit = _program.Calibration.Unit;
        var code = QuickIso286Combo?.Text?.Trim();
        if (!Iso286Fits.TryLookupInUnit(nom, calUnit, code, out var upDev, out var loDev, out var mmRes, out var err) || mmRes is null)
        {
            UiDialog.Show(this, err, "ISO 286 孔轴套用", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        QuickTolLowBox.Text = loDev.ToString("0.######", CultureInfo.InvariantCulture);
        QuickTolHighBox.Text = upDev.ToString("0.######", CultureInfo.InvariantCulture);
        QuickTolEvalBox.IsChecked = true;
        QuickTolEvalLowBox.IsChecked = true;
        QuickTolEvalHighBox.IsChecked = true;
        await TryApplySelectedPaneEditsAsync(onlyIfDirty: false);
        if (QuickTolFeedbackText is not null)
            QuickTolFeedbackText.Text = $"✓ Ø{mmRes.NominalMm:0.###} {mmRes.Code} ({upDev:+0.####;-0.####;0}/{loDev:+0.####;-0.####;0})";
    }

    async void QuickTolUseMeasured_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { } item) return;
        var cur = _lastRun?.Items.FirstOrDefault(r => r.ItemId == item.Id);
        if (cur?.Value is not double val) { Status("当前项目尚无实测值。"); return; }
        QuickTolNomBox.Text = Fmt(val, cur.Unit);
        QuickTolEvalBox.IsChecked = true;
        await TryApplySelectedPaneEditsAsync(onlyIfDirty: false);
    }

    void QuickTolHigh_LostFocus(object sender, RoutedEventArgs e)
    {
        // Preserve user's explicit one-sided tolerances such as [0, +T] (H7) and geometric tolerances;
        // do not silently overwrite LowerTolerance = 0 on focus loss.
    }

    void QuickTolInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; QuickTolApply_Click(sender, new RoutedEventArgs()); }
        else if (e.Key == Key.Escape) { e.Handled = true; QuickTolClose_Click(sender, new RoutedEventArgs()); }
    }

    async void QuickTolApply_Click(object sender, RoutedEventArgs e) => await TryApplySelectedPaneEditsAsync(onlyIfDirty: false);

    internal async Task<bool> TryApplySelectedPaneEditsAsync(bool onlyIfDirty)
    {
        if (_busy || _production || Selected is not { } i) return true;
        try
        {
            var isRef = MeasurementCatalog.IsReferenceItem(i);
            var tolPanelOpen = QuickTolPanel?.Visibility == Visibility.Visible;
            var edgePanelOpen = EdgeQuickBar?.Visibility == Visibility.Visible && QuickWidthBox is not null && QuickThresholdBox is not null;

            if (onlyIfDirty)
            {
                var dirty = false;
                if (tolPanelOpen)
                {
                    var trimmedName = string.IsNullOrWhiteSpace(QuickTolNameBox.Text) ? i.Name : QuickTolNameBox.Text.Trim();
                    if (!string.Equals(trimmedName, i.Name, StringComparison.Ordinal)) dirty = true;
                    if (!isRef && !dirty)
                    {
                        var okNom = double.TryParse(QuickTolNomBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var pNom);
                        var okLow = double.TryParse(QuickTolLowBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var pLow);
                        var okHigh = double.TryParse(QuickTolHighBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var pHigh);
                        var okOff = QuickOffsetBox is null || string.IsNullOrWhiteSpace(QuickOffsetBox.Text) || double.TryParse(QuickOffsetBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
                        double pOff = i.ValueOffset;
                        if (QuickOffsetBox is not null && !string.IsNullOrWhiteSpace(QuickOffsetBox.Text))
                            okOff = double.TryParse(QuickOffsetBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out pOff);
                        if (!okNom || !okLow || !okHigh || !okOff ||
                            ChangedFromDisplayed(pNom, i.Nominal) ||
                            ChangedFromDisplayed(pLow, i.LowerTolerance) ||
                            ChangedFromDisplayed(pHigh, i.UpperTolerance) ||
                            ChangedFromDisplayed(pOff, i.ValueOffset) ||
                            (QuickTolEvalBox.IsChecked == true) != i.EvaluateTolerance ||
                            (QuickTolEvalLowBox.IsChecked != false) != i.EvaluateLowerTolerance ||
                            (QuickTolEvalHighBox.IsChecked != false) != i.EvaluateUpperTolerance)
                            dirty = true;
                    }
                }
                if (edgePanelOpen && !dirty)
                {
                    var okW = double.TryParse(QuickWidthBox!.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var pW);
                    var okT = double.TryParse(QuickThresholdBox!.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var pT);
                    if (!okW || !okT || ChangedFromDisplayed(pW, i.Roi.SearchWidth) || ChangedFromDisplayed(pT, i.EdgeThreshold))
                        dirty = true;
                }
                if (!dirty) return true;
            }

            var newName = tolPanelOpen && !string.IsNullOrWhiteSpace(QuickTolNameBox.Text) ? QuickTolNameBox.Text.Trim() : i.Name;
            double nominal = i.Nominal, lower = i.LowerTolerance, upper = i.UpperTolerance, offset = i.ValueOffset;
            bool evalTol = i.EvaluateTolerance, evalLow = i.EvaluateLowerTolerance, evalHigh = i.EvaluateUpperTolerance;
            if (!isRef && tolPanelOpen)
            {
                nominal = Number(QuickTolNomBox, "设计值");
                lower = Number(QuickTolLowBox, "下偏差");
                upper = Number(QuickTolHighBox, "上偏差");
                offset = QuickOffsetBox is not null && !string.IsNullOrWhiteSpace(QuickOffsetBox.Text) ? Number(QuickOffsetBox, "补偿值") : i.ValueOffset;
                evalTol = QuickTolEvalBox.IsChecked == true;
                evalLow = QuickTolEvalLowBox.IsChecked != false;
                evalHigh = QuickTolEvalHighBox.IsChecked != false;
                var tolEdited = ChangedFromDisplayed(nominal, i.Nominal) || ChangedFromDisplayed(lower, i.LowerTolerance) || ChangedFromDisplayed(upper, i.UpperTolerance);
                // Auto-enable tolerance judgement when user explicitly edits Nominal/Lower/Upper while it was previously off
                if (!i.EvaluateTolerance && !evalTol && tolEdited)
                {
                    evalTol = true;
                    QuickTolEvalBox.IsChecked = true;
                }
                ValidateToleranceLimits(evalTol, evalLow, evalHigh, lower, upper);
            }
            double? newWidth = null, newThreshold = null;
            if (edgePanelOpen)
            {
                var w = Number(QuickWidthBox!, "搜索半宽");
                var t = Number(QuickThresholdBox!, "边缘阈值");
                if (w < 2 || w > 200 || t <= 0) throw new InvalidOperationException("搜索半宽须为 2～200 px，边缘阈值须大于 0。");
                newWidth = w;
                newThreshold = t;
            }
            CaptureUndo();
            RenameItemAndUpdateFormulas(i, newName);
            if (!isRef && tolPanelOpen)
            {
                i.Nominal = nominal;
                i.LowerTolerance = lower;
                i.UpperTolerance = upper;
                i.ValueOffset = offset;
                i.EvaluateTolerance = evalTol;
                i.EvaluateLowerTolerance = evalLow;
                i.EvaluateUpperTolerance = evalHigh;
            }
            if (newWidth is double nw) i.Roi.SearchWidth = nw;
            if (newThreshold is double nt) i.EdgeThreshold = nt;
            Changed($"已应用「{i.Name}」参数与公差设定并重新计算。");
            _quickTolPopulatedItemId = "";
            SelectItem(i.Id);
            await AutoMeasureAfterInteractiveEditAsync();
            if (QuickTolFeedbackText is not null)
            {
                QuickTolFeedbackText.Text = UiStrings.L("✓ 已应用并重测", "✓ Applied");
                if (!UiStrings.IsDefaultLanguage) WpfLocalizer.Apply(QuickTolFeedbackText);
            }
            return true;
        }
        catch (Exception ex) { if (!_diagnostic) UiDialog.Show(this, ex.Message, "快捷公差检查"); else throw; return false; }
    }


    string _lastEdgeExpandedItemId = "";
    bool IsToolBannerActive => ActiveToolBanner?.Visibility == Visibility.Visible;

    void UpdateEdgeQuickBar()
    {
        if (EdgeQuickBar is null) return;
        var item = Selected;
        var show = !_production && !IsToolBannerActive && item is { ManualMeasurement: false, Kind: MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.Point };
        EdgeQuickBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || item is null)
        {
            if (EdgeSummaryText is not null) EdgeSummaryText.Text = "";
            if (EdgeClearMaskBtn is not null) EdgeClearMaskBtn.Visibility = Visibility.Collapsed;
            if (EdgePolarBtn is not null) EdgePolarBtn.Visibility = Visibility.Collapsed;
            if (EdgeProfilePanel is not null) EdgeProfilePanel.Visibility = Visibility.Collapsed;
            if (EdgeCircleModePanel is not null) EdgeCircleModePanel.Visibility = Visibility.Collapsed;
            return;
        }
        var cond = ImEdgeCondition.FromItem(item);
        var pol = ImEdgeCondition.ToPolarityTag(cond.Polarity);
        var sel = ImEdgeCondition.ToPositionTag(cond.Position);
        if (EdgeSummaryText is not null)
        {
            WpfLocalizer.SetSkip(EdgeSummaryText, true);
            EdgeSummaryText.Text = ImEdgeCondition.FormatSummary(item, english: !UiStrings.IsDefaultLanguage);
        }
        if (EdgeParamsExpander is not null && !string.Equals(_lastEdgeExpandedItemId, item.Id, StringComparison.Ordinal))
        {
            _lastEdgeExpandedItemId = item.Id;
            EdgeParamsExpander.IsExpanded = EdgeProfileToggle?.IsChecked == true;
        }
        var activeBg = Hex("#2C7FD0");
        var inactiveBg = Hex("#EDF0F4");
        var inactiveFg = Hex("#1E293B");
        if (EdgeCircleModePanel is not null)
        {
            var isCirc = item.Kind == MeasurementKind.Circle;
            EdgeCircleModePanel.Visibility = isCirc ? Visibility.Visible : Visibility.Collapsed;
            if (isCirc)
            {
                var cMode = string.IsNullOrEmpty(item.ValueMode) ? "diameter" : item.ValueMode;
                foreach (var btn in new[] { CircModeDiaBtn, CircModeRadBtn, CircModeMicBtn, CircModeMccBtn })
                {
                    if (btn is null) continue;
                    var on = string.Equals(btn.Tag as string, cMode, StringComparison.Ordinal);
                    btn.Background = on ? activeBg : inactiveBg;
                    btn.Foreground = on ? Brushes.White : inactiveFg;
                }
            }
        }
        foreach (var btn in new[] { EdgePolPosBtn, EdgePolNegBtn, EdgePolAllBtn })
        {
            var on = string.Equals(btn.Tag as string, pol, StringComparison.Ordinal);
            btn.Background = on ? activeBg : inactiveBg;
            btn.Foreground = on ? Brushes.White : inactiveFg;
        }
        foreach (var btn in new[] { EdgeSelNearestBtn, EdgeSelFirstBtn, EdgeSelLastBtn, EdgeSelStrongBtn, EdgeSelAllBtn })
        {
            if (btn is null) continue;
            var on = string.Equals(btn.Tag as string, sel, StringComparison.Ordinal);
            btn.Background = on ? activeBg : inactiveBg;
            btn.Foreground = on ? Brushes.White : inactiveFg;
        }
        var sensTag = cond.Sensitivity switch
        {
            ImEdgeSensitivity.High => "high",
            ImEdgeSensitivity.Standard => "standard",
            ImEdgeSensitivity.Low => "low",
            _ => ""
        };
        foreach (var btn in new[] { EdgeSensHighBtn, EdgeSensStdBtn, EdgeSensLowBtn })
        {
            if (btn is null) continue;
            var on = string.Equals(btn.Tag as string, sensTag, StringComparison.Ordinal);
            btn.Background = on ? activeBg : inactiveBg;
            btn.Foreground = on ? Brushes.White : inactiveFg;
        }
        var noiseTag = cond.NoiseRejection switch
        {
            ImNoiseRejection.Standard => "standard",
            ImNoiseRejection.Strong => "strong",
            ImNoiseRejection.Smooth => "smooth",
            _ => ""
        };
        foreach (var btn in new[] { EdgeNoiseStdBtn, EdgeNoiseStrongBtn, EdgeNoiseSmoothBtn })
        {
            if (btn is null) continue;
            var on = string.Equals(btn.Tag as string, noiseTag, StringComparison.Ordinal);
            btn.Background = on ? activeBg : inactiveBg;
            btn.Foreground = on ? Brushes.White : inactiveFg;
        }
        var isPoint = item.Kind == MeasurementKind.Point;
        if (EdgeSelAllBtn is not null) EdgeSelAllBtn.Visibility = isPoint ? Visibility.Collapsed : Visibility.Visible;
        if (EdgeNoiseRow is not null) EdgeNoiseRow.Visibility = isPoint ? Visibility.Collapsed : Visibility.Visible;
        if (EdgeMaskBtn is not null) EdgeMaskBtn.Visibility = isPoint ? Visibility.Collapsed : Visibility.Visible;
        if (EdgeProfileToggle is not null) EdgeProfileToggle.Visibility = isPoint ? Visibility.Collapsed : Visibility.Visible;
        if (QuickWidthBox is not null) QuickWidthBox.Text = Fmt(item.Roi.SearchWidth);
        if (QuickThresholdBox is not null) QuickThresholdBox.Text = Fmt(item.EdgeThreshold);
        if (EdgeClearMaskBtn is not null) EdgeClearMaskBtn.Visibility = !isPoint && item.Masks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (EdgePolarBtn is not null) EdgePolarBtn.Visibility = item.Kind is MeasurementKind.Circle or MeasurementKind.Arc ? Visibility.Visible : Visibility.Collapsed;
        if (EdgeQuickTolBtn is not null) EdgeQuickTolBtn.Visibility = QuickTolPanel?.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (EdgeProfilePanel is not null)
        {
            var showChart = !isPoint && EdgeProfileToggle?.IsChecked == true;
            EdgeProfilePanel.Visibility = showChart ? Visibility.Visible : Visibility.Collapsed;
            if (showChart) _ = RefreshEdgeProfileChartAsync();
        }
    }

    async void CircleQuickMode_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { Kind: MeasurementKind.Circle } item) return;
        if (sender is not Button btn || btn.Tag is not string newMode) return;
        var cur = string.IsNullOrEmpty(item.ValueMode) ? "diameter" : item.ValueMode;
        if (string.Equals(cur, newMode, StringComparison.OrdinalIgnoreCase)) return;
        CaptureUndo();
        item.ValueMode = newMode;
        if (newMode is "maximum-inscribed" or "minimum-circumscribed" && item.Roi.SearchWidth >= item.Roi.Radius)
            item.Roi.SearchWidth = Math.Max(2.0, Math.Round(item.Roi.Radius * 0.45, 1));
        Changed($"已将「{item.Name}」切换为 {btn.Content} 模式。");
        SelectItem(item.Id);
        UpdateQuickBars();
        if (!_diagnostic && _imagePath.Length > 0 && !_busy) await Guard(LivePreviewMeasureAsync);
    }

    void EdgeQuickParam_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        EdgeQuickParamsApply_Click(sender, new RoutedEventArgs());
    }

    async void EdgeQuickParamsApply_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { Kind: MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.Point } item) return;
        try
        {
            var w = Number(QuickWidthBox, "搜索半宽");
            var t = Number(QuickThresholdBox, "边缘阈值");
            if (w < 2 || w > 200 || t <= 0) throw new InvalidOperationException("搜索半宽须为 2～200 px，边缘阈值须大于 0。");
            CaptureUndo();
            item.Roi.SearchWidth = w;
            item.EdgeThreshold = t;
            WidthBox.Text = Fmt(w);
            ThresholdBox.Text = Fmt(t);
            Changed($"已应用「{item.Name}」搜索半宽 {w:0.#} px 与边缘阈值 {t:0.#}。");
            SelectItem(item.Id);
            await AutoMeasureAfterInteractiveEditAsync();
            if (QuickTolFeedbackText is not null)
            {
                QuickTolFeedbackText.Text = UiStrings.L("✓ 扫描参数已应用", "✓ Scan Applied");
                if (!UiStrings.IsDefaultLanguage) WpfLocalizer.Apply(QuickTolFeedbackText);
            }
        }
        catch (Exception ex) { if (!_diagnostic) UiDialog.Show(this, ex.Message, "参数检查"); else throw; }
    }

    async void EdgeQuickPolarity_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { Kind: MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.Point } item) return;
        if (sender is not Button btn || btn.Tag is not string pol) return;
        await UpdateSelectedEdgeSettingAsync(item, polarity: pol);
    }

    async void EdgeQuickSelect_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { Kind: MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.Point } item) return;
        if (sender is not Button btn || btn.Tag is not string sel) return;
        await UpdateSelectedEdgeSettingAsync(item, measureSelect: sel);
    }

    async void EdgeQuickSensitivity_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { Kind: MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.Point } item) return;
        if (sender is not Button btn || btn.Tag is not string tag) return;
        var sens = tag switch
        {
            "high" => ImEdgeSensitivity.High,
            "low" => ImEdgeSensitivity.Low,
            _ => ImEdgeSensitivity.Standard
        };
        await ApplySelectedEdgeSensitivityAsync(item, sens, btn.Content?.ToString() ?? tag);
    }

    internal async Task ApplySelectedEdgeSensitivityAsync(MeasurementItem item, ImEdgeSensitivity sens, string? label = null)
    {
        CaptureUndo();
        ImEdgeCondition.ApplySensitivity(item, sens);
        if (Selected?.Id == item.Id)
        {
            ThresholdBox.Text = Fmt(item.EdgeThreshold);
            if (QuickThresholdBox is not null) QuickThresholdBox.Text = Fmt(item.EdgeThreshold);
        }
        var hadRun = _lastRun is not null;
        Changed($"已将「{item.Name}」边缘灵敏度设为「{label ?? sens.ToString()}」（阈值 {item.EdgeThreshold:0.#} · σ={item.EdgeSigma:0.##}）。");
        SelectItem(item.Id);
        UpdateQuickBars();
        if (!_diagnostic && _imagePath.Length > 0 && !_busy) await Guard(LivePreviewMeasureAsync);
        else if ((hadRun || _singleMode) && _imagePath.Length > 0 && !_busy) await Guard(Measure);
        if (EdgeProfileToggle?.IsChecked == true) await RefreshEdgeProfileChartAsync();
    }

    async void EdgeQuickNoise_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { Kind: MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc } item) return;
        if (sender is not Button btn || btn.Tag is not string tag) return;
        var noise = tag switch
        {
            "strong" => ImNoiseRejection.Strong,
            "smooth" => ImNoiseRejection.Smooth,
            _ => ImNoiseRejection.Standard
        };
        await ApplySelectedEdgeNoiseAsync(item, noise, btn.Content?.ToString() ?? tag);
    }

    internal async Task ApplySelectedEdgeNoiseAsync(MeasurementItem item, ImNoiseRejection noise, string? label = null)
    {
        CaptureUndo();
        ImEdgeCondition.ApplyNoiseRejection(item, noise);
        var hadRun = _lastRun is not null;
        Changed($"已将「{item.Name}」抗噪拟合设为「{label ?? noise.ToString()}」（{item.FitMethod} · 阈值 {item.OutlierDistanceThreshold:0.##} px）。");
        SelectItem(item.Id);
        UpdateQuickBars();
        if (!_diagnostic && _imagePath.Length > 0 && !_busy) await Guard(LivePreviewMeasureAsync);
        else if ((hadRun || _singleMode) && _imagePath.Length > 0 && !_busy) await Guard(Measure);
    }

    async void EdgeQuickFlip_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { Kind: MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.Point } item) return;
        await FlipSelectedEdgeDirectionAsync(item);
    }

    internal async Task FlipSelectedEdgeDirectionAsync(MeasurementItem item)
    {
        CaptureUndo();
        if (item.Kind is MeasurementKind.Line or MeasurementKind.Point)
        {
            // Swap start & end to physically flip the pink scan-direction arrow
            (item.Roi.X1, item.Roi.X2) = (item.Roi.X2, item.Roi.X1);
            (item.Roi.Y1, item.Roi.Y2) = (item.Roi.Y2, item.Roi.Y1);
            if (item.EdgeTransition == "positive") item.EdgeTransition = "negative";
            else if (item.EdgeTransition == "negative") item.EdgeTransition = "positive";
        }
        else
        {
            item.EdgeTransition = item.EdgeTransition == "positive" ? "negative" : "positive";
        }
        var hadRun = _lastRun is not null;
        Changed($"已反转「{item.Name}」粉色扫描方向 / 边缘极性。");
        SelectItem(item.Id);
        UpdateQuickBars();
        if (!_diagnostic && _imagePath.Length > 0 && !_busy) await Guard(LivePreviewMeasureAsync);
        else if ((hadRun || _singleMode) && _imagePath.Length > 0 && !_busy) await Guard(Measure);
        if (EdgeProfileToggle?.IsChecked == true) await RefreshEdgeProfileChartAsync();
    }

    internal async Task UpdateSelectedEdgeSettingAsync(MeasurementItem item, string? polarity = null, string? measureSelect = null, double? threshold = null)
    {
        CaptureUndo();
        if (polarity is not null) item.EdgeTransition = polarity;
        if (measureSelect is not null) item.MeasureSelect = measureSelect;
        if (threshold is double thr) item.EdgeThreshold = Math.Clamp(thr, 1, 200);
        if (Selected?.Id == item.Id)
        {
            ThresholdBox.Text = Fmt(item.EdgeThreshold);
            TransitionBox.SelectedItem = TransitionBox.Items.Cast<ComboBoxItem>().FirstOrDefault(x => (string)x.Tag == item.EdgeTransition) ?? TransitionBox.Items[0];
        }
        var hadRun = _lastRun is not null;
        Changed($"已更新「{item.Name}」边缘扫描参数（极性 {item.EdgeTransition} · 优先 {item.MeasureSelect} · 阈值 {item.EdgeThreshold:0.#}）。");
        SelectItem(item.Id);
        UpdateQuickBars();
        if (!_diagnostic && _imagePath.Length > 0 && !_busy) await Guard(LivePreviewMeasureAsync);
        else if ((hadRun || _singleMode) && _imagePath.Length > 0 && !_busy) await Guard(Measure);
        if (EdgeProfileToggle?.IsChecked == true) await RefreshEdgeProfileChartAsync();
    }

    async void EdgeProfileToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (EdgeProfilePanel is null) return;
        var show = EdgeProfileToggle.IsChecked == true && !_production && Selected is { Kind: MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc };
        EdgeProfilePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) await RefreshEdgeProfileChartAsync();
    }

    void CloseEdgeProfile_Click(object sender, RoutedEventArgs e)
    {
        if (EdgeProfileToggle is not null) EdgeProfileToggle.IsChecked = false;
        if (EdgeProfilePanel is not null) EdgeProfilePanel.Visibility = Visibility.Collapsed;
    }

    async void OnEdgeProfileThresholdChanged(double newThreshold)
    {
        if (_busy || _production || Selected is not { Kind: MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc } item) return;
        await UpdateSelectedEdgeSettingAsync(item, threshold: newThreshold);
    }

    internal async Task<EdgeProfileData?> RefreshEdgeProfileChartAsync()
    {
        if (_production || string.IsNullOrWhiteSpace(_imagePath) || Selected is not { Kind: MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc } item)
        {
            if (EdgeProfileView is not null) EdgeProfileView.Profile = null;
            return null;
        }
        try
        {
            var data = await _engine.SampleEdgeProfileAsync(_imagePath, item);
            if (EdgeProfileView is not null) EdgeProfileView.Profile = data;
            return data;
        }
        catch { return null; }
    }

    void UpdateDistanceQuickBar()
    {
        if (DistanceQuickBar is null) return;
        var item = Selected;
        var show = !_production && !IsToolBannerActive && item is { Kind: MeasurementKind.Distance };
        DistanceQuickBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || item is null) return;
        var mode = string.IsNullOrEmpty(item.ValueMode) ? "euclidean" : item.ValueMode;
        var refA = _program.Items.FirstOrDefault(x => x.Id == item.ReferenceA);
        var refB = _program.Items.FirstOrDefault(x => x.Id == item.ReferenceB);
        var hasCircle = (refA is not null && (MeasurementCatalog.IsCircleKind(refA.Kind) || MeasurementCatalog.IsArcKind(refA.Kind)))
                     || (refB is not null && (MeasurementCatalog.IsCircleKind(refB.Kind) || MeasurementCatalog.IsArcKind(refB.Kind)));
        var bothLines = refA is not null && refB is not null && MeasurementCatalog.IsLineKind(refA.Kind) && MeasurementCatalog.IsLineKind(refB.Kind);
        DistModeMinBtn.Visibility = DistModeMaxBtn.Visibility = (hasCircle || bothLines) ? Visibility.Visible : Visibility.Collapsed;
        var distActiveBg = Hex("#2C7FD0");
        var distInactiveBg = Hex("#EDF0F4");
        var distInactiveFg = Hex("#1E293B");
        foreach (var btn in new[] { DistModeCenterBtn, DistModeMinBtn, DistModeMaxBtn, DistModeXBtn, DistModeYBtn })
        {
            var active = string.Equals(btn.Tag as string, mode, StringComparison.Ordinal);
            btn.Background = active ? distActiveBg : distInactiveBg;
            btn.Foreground = active ? Brushes.White : distInactiveFg;
        }
        var canJumpA = refA is not null;
        var canJumpB = refB is not null;
        DistRefABtn.Visibility = canJumpA ? Visibility.Visible : Visibility.Collapsed;
        DistRefBBtn.Visibility = canJumpB ? Visibility.Visible : Visibility.Collapsed;
        DistRefSep.Visibility = (canJumpA || canJumpB) ? Visibility.Visible : Visibility.Collapsed;
        if (canJumpA) { DistRefABtn.Tag = refA!.Id; DistRefABtn.Content = $"{UiStrings.L("调A", "Edit A")}:{ShortName(UiStrings.IsDefaultLanguage ? refA.Name : FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(refA.Name))}"; }
        if (canJumpB) { DistRefBBtn.Tag = refB!.Id; DistRefBBtn.Content = $"{UiStrings.L("调B", "Edit B")}:{ShortName(UiStrings.IsDefaultLanguage ? refB.Name : FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(refB.Name))}"; }
    }

    void UpdateGeneralQuickBar()
    {
        if (GeneralQuickBar is null) return;
        var item = Selected;
        var isEdge = item is { ManualMeasurement: false, Kind: MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.Point };
        var isDist = item is { Kind: MeasurementKind.Distance };
        var show = !_production && !IsToolBannerActive && item is not null && !isEdge && !isDist;
        GeneralQuickBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || item is null) return;
        GeneralQuickTitle.Text = UiStrings.IsDefaultLanguage ? item.Name : FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(item.Name);
        GenToggleLabelBtn.Content = item.HideLabel ? "显示标注" : "隐藏标注";
        var refA = _program.Items.FirstOrDefault(x => x.Id == item.ReferenceA);
        var refB = _program.Items.FirstOrDefault(x => x.Id == item.ReferenceB);
        var canA = refA is not null && MeasurementCatalog.IsDirect(refA.Kind);
        var canB = refB is not null && MeasurementCatalog.IsDirect(refB.Kind);
        GenRefABtn.Visibility = canA ? Visibility.Visible : Visibility.Collapsed;
        GenRefBBtn.Visibility = canB ? Visibility.Visible : Visibility.Collapsed;
        if (canA) { GenRefABtn.Tag = refA!.Id; GenRefABtn.Content = $"{UiStrings.L("调A", "Edit A")}:{ShortName(UiStrings.IsDefaultLanguage ? refA.Name : FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(refA.Name))}"; }
        if (canB) { GenRefBBtn.Tag = refB!.Id; GenRefBBtn.Content = $"{UiStrings.L("调B", "Edit B")}:{ShortName(UiStrings.IsDefaultLanguage ? refB.Name : FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(refB.Name))}"; }
        var supportsMask = MeasurementCatalog.IsDirect(item.Kind) && item.Kind is not (MeasurementKind.Point or MeasurementKind.LinearPitch or MeasurementKind.CircularPitch);
        if (GenMaskBtn is not null) GenMaskBtn.Visibility = supportsMask ? Visibility.Visible : Visibility.Collapsed;
        if (GenClearMaskBtn is not null) GenClearMaskBtn.Visibility = item.Masks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (GenPolarBtn is not null) GenPolarBtn.Visibility = item.Kind is MeasurementKind.Circularity or MeasurementKind.CombineCircle ? Visibility.Visible : Visibility.Collapsed;
        if (GenQuickTolBtn is not null) GenQuickTolBtn.Content = MeasurementCatalog.IsReferenceItem(item) ? "重命名" : "公差与命名";
        PopulateGeneralSubModes(item);
        PopulateGeneralAuxControls(item);
        PopulateGeneralRadiusControls(item);
    }

    bool _syncingGenRefC;

    void PopulateGeneralRadiusControls(MeasurementItem item)
    {
        if (GenRadiusSection is null || GenFixedRadiusRow is null || GenRefRadiusRow is null) return;
        if (item.Kind != MeasurementKind.TangentCircle)
        {
            GenRadiusSection.Visibility = Visibility.Collapsed;
            return;
        }
        GenRadiusSection.Visibility = Visibility.Visible;
        var isRefMode = string.Equals(item.ValueMode, "reference-radius", StringComparison.OrdinalIgnoreCase);
        GenFixedRadiusRow.Visibility = isRefMode ? Visibility.Collapsed : Visibility.Visible;
        GenRefRadiusRow.Visibility = isRefMode ? Visibility.Visible : Visibility.Collapsed;
        if (!isRefMode)
        {
            if (GenRadiusBox is not null) GenRadiusBox.Text = Fmt(item.ConstructionRadius);
            if (GenRadiusUnitText is not null) GenRadiusUnitText.Text = _program.Calibration.Method == "none" ? "px" : _program.Calibration.Unit;
        }
        else if (GenRefCCombo is not null)
        {
            _syncingGenRefC = true;
            try
            {
                var candidates = _program.Items
                    .Where(x => x.Id != item.Id && !MeasurementCatalog.IsReferenceItem(x) && x.Kind != MeasurementKind.Angle)
                    .ToList();
                GenRefCCombo.ItemsSource = candidates;
                GenRefCCombo.SelectedItem = candidates.FirstOrDefault(x => x.Id == item.ReferenceC);
            }
            finally { _syncingGenRefC = false; }
        }
    }

    void GenRadiusBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; GenRadiusApply_Click(sender, new RoutedEventArgs()); }
    }

    async void GenRadiusApply_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { Kind: MeasurementKind.TangentCircle } item || GenRadiusBox is null) return;
        if (!double.TryParse(GenRadiusBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) || !double.IsFinite(r) || r <= 0)
        {
            Status("固定半径必须为大于 0 的有限数值。");
            return;
        }
        if (Math.Abs(item.ConstructionRadius - r) < 1e-9 && !string.Equals(item.ValueMode, "reference-radius", StringComparison.OrdinalIgnoreCase)) return;
        CaptureUndo();
        item.ValueMode = "fixed-radius";
        item.ConstructionRadius = r;
        Changed($"已将「{item.Name}」固定半径设为 {Fmt(r)}。");
        SelectItem(item.Id);
        UpdateQuickBars();
        if (!_diagnostic && _imagePath.Length > 0 && !_busy) await Guard(LivePreviewMeasureAsync);
    }

    async void GenRefCCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingGenRefC || _busy || _production || Selected is not { Kind: MeasurementKind.TangentCircle } item) return;
        if (GenRefCCombo?.SelectedItem is not MeasurementItem src || src.Id == item.ReferenceC) return;
        CaptureUndo();
        item.ValueMode = "reference-radius";
        item.ReferenceC = src.Id;
        Changed($"已将「{item.Name}」参考半径源设为「{src.Name}」。");
        SelectItem(item.Id);
        UpdateQuickBars();
        if (!_diagnostic && _imagePath.Length > 0 && !_busy) await Guard(LivePreviewMeasureAsync);
    }

    static (string Label, IReadOnlyList<(string Text, string Mode)> Modes)? GetSubModeOptions(MeasurementItem item) =>
        ImToolCatalog.GetQuickOutputModes(item);

    void PopulateGeneralSubModes(MeasurementItem item)
    {
        if (GenSubModeSection is null || GenSubModePanel is null || GenSubModeLabel is null) return;
        GenSubModePanel.Children.Clear();
        var spec = GetSubModeOptions(item);
        if (spec is null)
        {
            GenSubModeSection.Visibility = Visibility.Collapsed;
            return;
        }
        GenSubModeLabel.Text = spec.Value.Label;
        GenSubModeSection.Visibility = Visibility.Visible;
        var cur = string.IsNullOrEmpty(item.ValueMode) ? spec.Value.Modes[0].Mode : item.ValueMode;
        var activeBg = Hex("#2C7FD0");
        var inactiveBg = Hex("#EDF0F4");
        var inactiveFg = Hex("#1E293B");
        var chipStyle = (Style)FindResource("PanelChipBtn");
        foreach (var (text, mode) in spec.Value.Modes)
        {
            var isOn = string.Equals(cur, mode, StringComparison.OrdinalIgnoreCase);
            var btn = new Button
            {
                Content = text,
                Tag = mode,
                Style = chipStyle,
                Background = isOn ? activeBg : inactiveBg,
                Foreground = isOn ? Brushes.White : inactiveFg
            };
            btn.Click += GeneralSubMode_Click;
            GenSubModePanel.Children.Add(btn);
        }
    }

    void PopulateGeneralAuxControls(MeasurementItem item)
    {
        if (GenAuxRowSection is null || GenAuxRowPanel is null || GenAuxRowLabel is null) return;
        GenAuxRowPanel.Children.Clear();

        var activeBg = Hex("#2C7FD0");
        var inactiveBg = Hex("#EDF0F4");
        var inactiveFg = Hex("#1E293B");
        var chipStyle = (Style)FindResource("PanelChipBtn");

        void AddSolChips(string label, (string Text, int Index)[] options)
        {
            GenAuxRowLabel.Text = label;
            GenAuxRowSection.Visibility = Visibility.Visible;
            foreach (var (text, idx) in options)
            {
                var isOn = item.SolutionIndex == idx;
                var btn = new Button
                {
                    Content = text,
                    Tag = idx,
                    Style = chipStyle,
                    Background = isOn ? activeBg : inactiveBg,
                    Foreground = isOn ? Brushes.White : inactiveFg
                };
                btn.Click += GeneralSolutionIndex_Click;
                GenAuxRowPanel.Children.Add(btn);
            }
        }

        void AddAngleChips(string label, double[] angles)
        {
            GenAuxRowLabel.Text = label;
            GenAuxRowSection.Visibility = Visibility.Visible;
            foreach (var deg in angles)
            {
                var isOn = Math.Abs(item.ConstructionAngleDegrees - deg) < 0.05;
                var btn = new Button
                {
                    Content = $"{deg:0}°",
                    Tag = deg,
                    Style = chipStyle,
                    Background = isOn ? activeBg : inactiveBg,
                    Foreground = isOn ? Brushes.White : inactiveFg
                };
                btn.Click += GeneralQuickAngle_Click;
                GenAuxRowPanel.Children.Add(btn);
            }
        }

        switch (item.Kind)
        {
            case MeasurementKind.TangentLine:
                AddSolChips("切线位置", [("位置 1", 0), ("位置 2", 1)]);
                break;
            case MeasurementKind.TangentCircle:
                AddSolChips("相切象限", [("象限 1", 0), ("象限 2", 1), ("象限 3", 2), ("象限 4", 3)]);
                break;
            case MeasurementKind.GaugeLine:
                AddSolChips("偏移方向", [("正侧 (+)", 0), ("反侧 (-)", 1)]);
                break;
            case MeasurementKind.PointAngleLine:
            case MeasurementKind.CircleCross:
                AddAngleChips("快捷角度", [0, 45, 90, -45]);
                break;
            default:
                GenAuxRowSection.Visibility = Visibility.Collapsed;
                break;
        }
    }

    async void GeneralSolutionIndex_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { } item || sender is not Button btn || btn.Tag is not int idx) return;
        if (item.SolutionIndex == idx) return;
        CaptureUndo();
        item.SolutionIndex = idx;
        Changed($"已将「{item.Name}」切换为 {btn.Content}。");
        SelectItem(item.Id);
        UpdateQuickBars();
        if (!_diagnostic && _imagePath.Length > 0 && !_busy) await Guard(LivePreviewMeasureAsync);
    }

    async void GeneralQuickAngle_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { } item || sender is not Button btn || btn.Tag is not double deg) return;
        if (Math.Abs(item.ConstructionAngleDegrees - deg) < 0.05) return;
        CaptureUndo();
        item.ConstructionAngleDegrees = deg;
        if (item.Kind == MeasurementKind.CircleCross) item.ValueMode = "angle-span";
        Changed($"已将「{item.Name}」角度设为 {deg:0}°。");
        SelectItem(item.Id);
        UpdateQuickBars();
        if (!_diagnostic && _imagePath.Length > 0 && !_busy) await Guard(LivePreviewMeasureAsync);
    }

    async void GeneralSubMode_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { } item || sender is not Button btn || btn.Tag is not string newMode) return;
        if (string.Equals(item.ValueMode, newMode, StringComparison.OrdinalIgnoreCase)) return;
        CaptureUndo();
        item.ValueMode = newMode;
        if (item.Kind == MeasurementKind.TangentCircle && string.Equals(newMode, "reference-radius", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(item.ReferenceC))
        {
            var fallbackRef = _program.Items.FirstOrDefault(x => x.Id != item.Id && !MeasurementCatalog.IsReferenceItem(x) && x.Kind != MeasurementKind.Angle);
            if (fallbackRef is not null) item.ReferenceC = fallbackRef.Id;
        }
        Changed($"已将「{item.Name}」输出模式切换为 {btn.Content}。");
        SelectItem(item.Id);
        UpdateQuickBars();
        if (!_diagnostic && _imagePath.Length > 0 && !_busy) await Guard(LivePreviewMeasureAsync);
    }

    internal async void AddMask_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { } item || !MeasurementCatalog.IsDirect(item.Kind)) return;
        if (_imagePath.Length == 0) { Status("请先导入参考图像。"); return; }
        if (!_singleMode && !IsOnSetupReferenceImage() && File.Exists(_program.ReferenceImagePath))
        {
            await Guard(() => LoadImage(_program.ReferenceImagePath));
            if (!IsOnSetupReferenceImage()) return;
            Status("已自动切换回参考图像，请框选局部屏蔽区。");
        }
        CleanupPendingGuidedStep1Helper();
        _guidedFlow = null; _pendingDrawKind = null; _redrawId = null;
        _maskTargetId = item.Id;
        CanvasView.DrawingTool = "mask";
        ShowActiveToolGuide("绘制屏蔽区", $"在「{item.Name}」上按住左键拖出局部屏蔽矩形（排除毛刺 / 反光 / 缺口，右键取消）");
    }

    internal async void ClearMasks_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { } item || item.Masks.Count == 0) return;
        CaptureUndo();
        var count = item.Masks.Count;
        item.Masks.Clear();
        Changed($"已清除「{item.Name}」的 {count} 个局部屏蔽区。");
        SelectItem(item.Id);
        UpdateQuickBars();
        await AutoMeasureAfterInteractiveEditAsync();
    }

    internal void RoundnessPolar_Click(object sender, RoutedEventArgs e)
    {
        if (_lastRun is null || _lastRun.Items.Count == 0) { Status("请先执行测量，再查看真圆度极坐标放大图。"); return; }
        var prefId = Selected?.Id ?? (OledResultList.SelectedItem as OledResultRow)?.Id ?? (ResultsGrid.SelectedItem as ResultRow)?.Id;
        try
        {
            new RoundnessPolarWindow(_lastRun, prefId) { Owner = this }.ShowDialog();
        }
        catch (Exception ex) { Status(ex.Message); if (!_diagnostic) UiDialog.Show(this, ex.Message, "真圆度极坐标图"); }
    }

    internal async void ExportDxf_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_lastRun is null || _lastRun.Items.Count == 0) { Status("请先执行测量，再导出实测 DXF 轮廓。"); return; }
        var dlg = new SaveFileDialog { Filter = "AutoCAD DXF (*.dxf)|*.dxf", FileName = $"{SafeFileName(_program.Name)}-实测轮廓.dxf" };
        if (dlg.ShowDialog(this) != true) return;
        var runSnapshot = _lastRun;
        await Guard(async () =>
        {
            var n = await _engine.ExportRunToDxfAsync(runSnapshot, _program, dlg.FileName);
            Status($"已导出 {n} 个实测几何实体到 DXF：{Path.GetFileName(dlg.FileName)}");
        });
    }

    internal void ToleranceTable_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || !_setupProgramReady) return;
        var dlg = new ToleranceTableWindow(_dataDir) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.SelectedPreset is not { } preset) return;
        if (_program.Calibration.Method == "none" && !_diagnostic)
        {
            UiDialog.Show(this,
                $"当前程序尚未标定（测量单位为 px），禁止将基于毫米 (mm) 分段的公差表「{preset.Name}」直接应用到像素项目。\n请先在「标定 / 世界坐标」完成光学标定后再应用一般公差表。",
                "未标定单位禁止套用", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var overwrite = true;
        if (!_diagnostic && _program.Items.Any(i => !MeasurementCatalog.IsReferenceItem(i) && i.EvaluateTolerance))
        {
            var choice = MessageBox.Show(this,
                "部分项目已启用公差判定。\n\n• 点击「是」：仅填充尚未启用公差的项目（保留已有公差，推荐）\n• 点击「否」：覆盖全部项目公差\n• 点击「取消」：中止应用",
                "公差表应用范围", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (choice == MessageBoxResult.Cancel) return;
            overwrite = choice == MessageBoxResult.No;
        }
        CaptureUndo();
        var count = ToleranceTableStore.ApplyToProgram(_program, _lastRun, preset, fillMissingNominal: true, with80PercentWarning: true, overwriteExisting: overwrite);
        Changed($"已将公差表「{preset.Name}」应用到 {count} 个测量项目。");
        _ = AutoMeasureAfterInteractiveEditAsync();
    }

    static string ShortName(string name) => name.Length <= 6 ? name : name[..5] + "…";

    void UseMeasuredNominal_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { } item) return;
        var cur = _lastRun?.Items.FirstOrDefault(r => r.ItemId == item.Id);
        if (cur?.Value is not double val) { Status("当前项目尚无实测值，请先测量。"); return; }
        NominalBox.Text = Fmt(val, cur.Unit);
        Apply_Click(sender, e);
    }

    void EditorInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Apply_Click(sender, new RoutedEventArgs());
    }

    void UpperTolerance_LostFocus(object sender, RoutedEventArgs e)
    {
        // Preserve explicit [0, +T] one-sided and geometric tolerances without silent overwrite.
    }

    async void DistanceQuickMode_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { Kind: MeasurementKind.Distance } item) return;
        if (sender is not Button btn || btn.Tag is not string newMode) return;
        await SwitchDistanceModeAsync(item, newMode);
    }

    internal async Task SwitchDistanceModeAsync(MeasurementItem item, string newMode)
    {
        if (item.Kind != MeasurementKind.Distance) return;
        var cur = string.IsNullOrEmpty(item.ValueMode) ? "euclidean" : item.ValueMode;
        if (cur == newMode) return;
        CaptureUndo();
        item.ValueMode = newMode;
        if (DistanceModeBox != null && Selected?.Id == item.Id)
            DistanceModeBox.SelectedItem = DistanceModeBox.Items.Cast<ComboBoxItem>().FirstOrDefault(x => (string)x.Tag == newMode) ?? DistanceModeBox.Items[0];
        var hadRun = _lastRun is not null;
        var modeLabel = newMode switch
        {
            "minimum" => "最小距离（壁厚 / 最小间隙）",
            "maximum" => "最大跨距",
            "x" => "沿基准 X 轴投影",
            "y" => "沿基准 Y 轴投影",
            _ => "中心距 / 要素间距离"
        };
        Changed($"已将「{item.Name}」切换为{modeLabel}。");
        SelectItem(item.Id);
        UpdateQuickBars();
        if (!_diagnostic && _imagePath.Length > 0 && !_busy) await Guard(LivePreviewMeasureAsync);
        else if ((hadRun || _singleMode) && _imagePath.Length > 0 && !_busy)
            await Guard(Measure);
    }

    string Fmt(double n, string? unit = null)
    {
        var dec = unit == "°"
            ? Math.Clamp(_program.AngleDecimals ?? _options.AngleDecimals, 1, 4)
            : Math.Clamp(_program.LengthDecimals ?? _options.LengthDecimals, 1, 6);
        return n.ToString("0." + new string('#', dec), CultureInfo.InvariantCulture);
    }
    string FmtFixed(double n, string? unit = null)
    {
        var dec = unit == "°"
            ? Math.Clamp(_program.AngleDecimals ?? _options.AngleDecimals, 1, 4)
            : Math.Clamp(_program.LengthDecimals ?? _options.LengthDecimals, 1, 6);
        return n.ToString("0." + new string('0', dec), CultureInfo.InvariantCulture);
    }

    void RenameItemAndUpdateFormulas(MeasurementItem item, string newName)
    {
        var trimmed = string.IsNullOrWhiteSpace(newName) ? item.Name : newName.Trim();
        var oldName = item.Name;
        item.Name = trimmed;
        RewriteFormulasForRename(oldName, trimmed);
    }

    void RewriteFormulasForRename(string oldName, string newName)
    {
        if (string.IsNullOrWhiteSpace(oldName) || string.IsNullOrWhiteSpace(newName) || string.Equals(oldName, newName, StringComparison.Ordinal))
            return;
        foreach (var other in _program.Items)
        {
            if (other.Kind != MeasurementKind.Calculation || string.IsNullOrWhiteSpace(other.Formula)) continue;
            var quotedOld = "\"" + oldName + "\"";
            var quotedNew = "\"" + newName + "\"";
            var updated = other.Formula.Replace(quotedOld, quotedNew, StringComparison.Ordinal);
            var bracketOld = "[" + oldName + "]";
            var bracketNew = "[" + newName + "]";
            updated = updated.Replace(bracketOld, bracketNew, StringComparison.Ordinal);
            if (!string.Equals(updated, other.Formula, StringComparison.Ordinal))
                other.Formula = updated;
        }
    }
    static double Number(TextBox box, string label)
    {
        if (!double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || !double.IsFinite(n))
            throw new InvalidOperationException(label + "请输入有效数字（小数点使用 .）。");
        return n;
    }

    bool ChangedFromDisplayed(double parsed, double current) =>
        !double.TryParse(Fmt(current), NumberStyles.Float, CultureInfo.InvariantCulture, out var shown)
        || Math.Abs(parsed - shown) > 1e-6;

    static void ValidateToleranceLimits(bool evalTol, bool evalLow, bool evalHigh, double lower, double upper)
    {
        if (evalTol && !evalLow && !evalHigh) throw new InvalidOperationException("启用公差判定时至少须勾选限下限或限上限之一。");
        if (evalLow && evalHigh && lower > upper) throw new InvalidOperationException("下偏差不得大于上偏差。");
        if (evalTol && evalLow && evalHigh && Math.Abs(upper - lower) < 1e-9 && lower > 0)
            throw new InvalidOperationException($"下偏差与上偏差均为正数 +{upper:0.####}（区间宽度为 0，必定判 NG）；如需对称公差 ±{upper:0.####}，请将下偏差设为 -{upper:0.####}。");
    }

    async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { } i) return;
        try
        {
            var isRef = MeasurementCatalog.IsReferenceItem(i);
            var hasEdgePanel = EdgePanel.Visibility == Visibility.Visible;
            var nominal = Number(NominalBox, "设计值"); var lower = Number(LowerToleranceBox, "下偏差"); var upper = Number(UpperToleranceBox, "上偏差");
            var width = hasEdgePanel ? Number(WidthBox, "搜索半宽") : i.Roi.SearchWidth;
            var threshold = hasEdgePanel ? Number(ThresholdBox, "边缘阈值") : i.EdgeThreshold;
            var evalTol = !isRef && EvaluateBox.IsChecked == true;
            var evalLower = EvalLowerBox?.IsChecked != false;
            var evalUpper = EvalUpperBox?.IsChecked != false;
            var tolEdited = !isRef && (ChangedFromDisplayed(nominal, i.Nominal) || ChangedFromDisplayed(lower, i.LowerTolerance) || ChangedFromDisplayed(upper, i.UpperTolerance));
            if (!isRef && !i.EvaluateTolerance && !evalTol && tolEdited)
            {
                evalTol = true;
                EvaluateBox.IsChecked = true;
            }
            if (!isRef) ValidateToleranceLimits(evalTol, evalLower, evalUpper, lower, upper);
            if (hasEdgePanel && (width < 2 || width > 200 || threshold <= 0)) throw new InvalidOperationException("搜索半宽须为 2～200 px，边缘阈值须大于 0。");
            if (i.Kind == MeasurementKind.Distance && (ReferenceABox.SelectedItem is not MeasurementItem a || ReferenceBBox.SelectedItem is not MeasurementItem b || a.Id == b.Id)) throw new InvalidOperationException("请选择两个不同的起始、结束要素。");
            CaptureUndo();
            RenameItemAndUpdateFormulas(i, string.IsNullOrWhiteSpace(NameBox.Text) ? i.Name : NameBox.Text.Trim()); i.Nominal = nominal; i.LowerTolerance = lower; i.UpperTolerance = upper;
            i.EvaluateTolerance = evalTol; i.EvaluateLowerTolerance = evalLower; i.EvaluateUpperTolerance = evalUpper;
            if (hasEdgePanel)
            {
                i.Roi.SearchWidth = width;
                i.EdgeThreshold = threshold;
                if (TransitionBox.SelectedItem is ComboBoxItem ti && ti.Tag is string tr) i.EdgeTransition = tr;
            }
            if (i.Kind == MeasurementKind.Distance)
            {
                i.ReferenceA = ((MeasurementItem)ReferenceABox.SelectedItem).Id;
                i.ReferenceB = ((MeasurementItem)ReferenceBBox.SelectedItem).Id;
                if (DistanceModeBox?.SelectedItem is ComboBoxItem dm && dm.Tag is string dmTag) i.ValueMode = dmTag;
            }
            Changed($"已应用「{i.Name}」参数并重新计算。");
            SelectItem(i.Id);
            UpdateDistanceQuickBar();
            await AutoMeasureAfterInteractiveEditAsync();
        }
        catch (Exception ex) { UiDialog.Show(this, ex.Message, "参数检查"); }
    }

    void ProgramName_Changed(object sender, RoutedEventArgs e)
    {
        if (_busy || _production) return;
        if (!string.IsNullOrWhiteSpace(ProgramNameBox.Text) && _program.Name != ProgramNameBox.Text.Trim()) { CaptureUndo(); _program.Name = ProgramNameBox.Text.Trim(); Changed("程序名称已更改。"); }
    }

    void ProgramNameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        ProgramName_Changed(sender, e);
        Keyboard.ClearFocus();
    }

}
