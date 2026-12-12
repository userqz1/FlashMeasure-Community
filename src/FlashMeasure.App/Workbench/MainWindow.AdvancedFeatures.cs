using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.Core;
using FlashMeasure.Core.Hardware;
using Microsoft.Win32;

namespace FlashMeasure.App;

public partial class MainWindow
{
    private LayerCondition BuildCurrentLayerCondition()
    {
        var illum = _program.Illumination ?? new IlluminationRecipe();
        var pos = Hardware?.Stage?.Position ?? new StagePosition(0, 0, illum.FocusZMm, 0);
        var ringAvg = (illum.RingTop + illum.RingBottom + illum.RingLeft + illum.RingRight) / 4;
        return new LayerCondition
        {
            LayerName = "默认图层",
            TransmittedLevel = illum.TransmittedEnabled ? illum.TransmittedBrightness : 0,
            CoaxialLevel = illum.CoaxialEnabled ? illum.CoaxialBrightness : 0,
            RingLevel = illum.RingEnabled ? ringAvg : 0,
            ExposureUs = illum.ExposureMicroseconds,
            ZHeightMm = Math.Round(pos.ZMm, 3),
            ThetaAngleDeg = Math.Round(pos.ThetaDeg, 2),
            AutoFocus = false,
            LightingSummary = $"背光{(illum.TransmittedEnabled ? illum.TransmittedBrightness : 0)}% · {illum.ExposureMicroseconds / 1000.0:0.0}ms · Z{pos.ZMm:0.0}"
        };
    }

    private string _cachedGuideImagePath = "";
    private long _cachedGuideImageTicks;
    private BitmapSource? _cachedGuideBitmap;

    private void SyncPositioningGuideOverlay()
    {
        var enabled = _program.ShowPositioningGuide || MenuShowGuide?.IsChecked == true;
        CanvasView.ShowPositioningGuide = enabled;
        if (enabled && _production && !string.IsNullOrWhiteSpace(_program.ReferenceImagePath) && File.Exists(_program.ReferenceImagePath))
        {
            try
            {
                var full = Path.GetFullPath(_program.ReferenceImagePath);
                var ticks = File.GetLastWriteTimeUtc(full).Ticks;
                if (!string.Equals(_cachedGuideImagePath, full, StringComparison.OrdinalIgnoreCase) || _cachedGuideImageTicks != ticks || _cachedGuideBitmap is null)
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(full);
                    bmp.EndInit();
                    bmp.Freeze();
                    _cachedGuideImagePath = full;
                    _cachedGuideImageTicks = ticks;
                    _cachedGuideBitmap = bmp;
                }
                CanvasView.PositioningGuideImage = _cachedGuideBitmap;
            }
            catch { CanvasView.PositioningGuideImage = null; }
        }
        else if (!enabled)
        {
            CanvasView.PositioningGuideImage = null;
        }
    }

    private static RunResult AverageRunResults(IReadOnlyList<RunResult> runs, MeasurementProgram? program = null, string? primaryImagePath = null)
    {
        var baseRun = runs[0];
        if (!string.IsNullOrWhiteSpace(primaryImagePath))
            baseRun.ImagePath = primaryImagePath;
        if (runs.Count <= 1) return baseRun;
        var totalMs = runs.Sum(r => r.ElapsedMilliseconds);
        var itemsById = program?.Items.ToDictionary(i => i.Id, StringComparer.Ordinal);
        foreach (var item in baseRun.Items)
        {
            var vals = runs
                .Select(r => r.Items.FirstOrDefault(x => x.ItemId == item.ItemId))
                .Where(x => x is not null && x.Value is double dv && double.IsFinite(dv))
                .Select(x => x!.Value!.Value)
                .ToList();
            if (vals.Count > 1)
            {
                var avg = vals.Average();
                item.Value = avg;
                var span = vals.Max() - vals.Min();
                item.Message = string.IsNullOrWhiteSpace(item.Message)
                    ? $"{vals.Count} 次平均（极差 {span:0.####}）"
                    : $"{item.Message} · {vals.Count} 次平均（极差 {span:0.####}）";
                if (!item.IsReference && itemsById is not null && itemsById.TryGetValue(item.ItemId, out var cfg) && cfg.EvaluateTolerance)
                {
                    var belowLower = item.HasLowerLimit && avg < item.LowerLimit - 1e-9;
                    var aboveUpper = item.HasUpperLimit && avg > item.UpperLimit + 1e-9;
                    item.Verdict = (belowLower || aboveUpper) ? "NG" : "OK";
                    item.IsWarning = item.Verdict == "OK" &&
                        ((item.HasLowerLimit && item.WarningLowerLimit is double wlo && avg < wlo)
                         || (item.HasUpperLimit && item.WarningUpperLimit is double whi && avg > whi));
                }
            }
        }
        if (baseRun.Items.Any(i => !i.IsReference && i.Verdict == "未测出"))
            baseRun.Verdict = "未测出";
        else if (baseRun.Items.Any(i => !i.IsReference && i.Verdict == "NG"))
            baseRun.Verdict = "NG";
        else if (baseRun.Items.Count > 0)
            baseRun.Verdict = "OK";
        baseRun.HasWarning = baseRun.Verdict == "OK" && baseRun.Items.Any(i => !i.IsReference && i.IsWarning);
        baseRun.ElapsedMilliseconds = totalMs;
        return baseRun;
    }

    // ===== 1. Open Program from Report QR Code =====
    async void OpenQrProgram_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _singleMode || !CanDiscard()) return;
        var dlg = new OpenFileDialog
        {
            Title = "选择含程序二维码的报告或图像文件",
            Filter = "报告与二维码图像|*.html;*.htm;*.png;*.bmp;*.jpg;*.jpeg;*.fmprog|所有文件|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        var browser = new ProgramBrowserWindow(_dataDir, _production, allowWrite: !_production);
        if (browser.TryLocateProgramFromQrFile(dlg.FileName, out var matchedPath, out var msg) && !string.IsNullOrWhiteSpace(matchedPath))
        {
            await Guard(() => OpenProgramForMode(matchedPath));
            Status("已通过报告二维码载入程序：" + Path.GetFileName(matchedPath));
        }
        else
        {
            UiDialog.Show(this, msg, "读取报告二维码", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    // ===== 2. Search Saved Program by Current Workpiece Image (Async Only — No UI-Thread Sync Block) =====
    internal async Task<string?> SearchProgramByCurrentImageAsync()
    {
        var probeImage = _production ? _inspectionImagePath : _setupImagePath;
        string? tempProbeFile = null;
        try
        {
            if ((string.IsNullOrWhiteSpace(probeImage) || !File.Exists(probeImage)) && !_diagnostic && Hardware.Camera.IsConnected)
            {
                try
                {
                    var frame = await Hardware.Camera.GrabSingleFrameAsync();
                    tempProbeFile = SaveCameraFrameToTempProbePng(frame);
                    probeImage = tempProbeFile;
                }
                catch { }
            }
            if (string.IsNullOrWhiteSpace(probeImage) || !File.Exists(probeImage))
            {
                if (!_diagnostic)
                    UiDialog.Show(this, "当前画面尚无可用工件图像，请启动相机预览或载入图像后再使用按图像搜索程序。", "按图像搜索程序", MessageBoxButton.OK, MessageBoxImage.Information);
                return null;
            }
            Status("正在按当前工件图像检索本地程序库…");
            var (bestPath, bestScore, scannedCount) = await FindBestMatchingProgramAsync(_engine, _dataDir, probeImage);
            if (bestPath is null)
            {
                if (!_diagnostic)
                    UiDialog.Show(this, $"在本地程序库中检索了 {scannedCount} 份程序，未找到与当前工件图像匹配的已注册图样。", "按图像搜索程序", MessageBoxButton.OK, MessageBoxImage.Information);
                return null;
            }
            Status($"按当前图像匹配到程序「{Path.GetFileNameWithoutExtension(bestPath)}」（相似度 {bestScore:0.##}）。");
            return bestPath;
        }
        catch (Exception ex)
        {
            if (!_diagnostic)
                UiDialog.Show(this, "按图像搜索失败：" + ex.Message, "按图像搜索程序", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        finally
        {
            DeleteTempFileQuietly(tempProbeFile);
        }
    }

    private static string SaveCameraFrameToTempProbePng(CameraFrame frame)
    {
        var capDir = Path.Combine(Path.GetTempPath(), "FlashMeasure", "probes");
        Directory.CreateDirectory(capDir);
        var path = Path.Combine(capDir, "probe-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".png");
        var wb = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
        wb.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.BgraPixels, frame.Stride, 0);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(wb));
        using (var fs = File.Create(path)) enc.Save(fs);
        return path;
    }

    private static void DeleteTempFileQuietly(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static async Task<(string? BestPath, double BestScore, int ScannedCount)> FindBestMatchingProgramAsync(
        MeasurementEngine engine, string dataDir, string probeImage)
    {
        var candidates = Directory.Exists(dataDir)
            ? Directory.EnumerateFiles(dataDir, "*.fmprog", SearchOption.AllDirectories)
                .Where(f => !IsInsideAssetsDirectory(f))
                .Take(25)
                .ToList()
            : [];
        string? bestPath = null;
        double bestScore = 0;
        foreach (var path in candidates)
        {
            try
            {
                var prog = ProgramStorage.Load(path);
                if (!prog.Template.Enabled || !File.Exists(prog.Template.ModelPath)) continue;
                var res = await engine.RunAsync(prog, probeImage).ConfigureAwait(false);
                if (res.Located && res.LocationScore > bestScore)
                {
                    bestScore = res.LocationScore;
                    bestPath = path;
                }
            }
            catch { }
        }
        return (bestPath, bestScore, candidates.Count);
    }

    // ===== 3. Array Copy (Linear / Polar / Mirror) & Scale ROI =====
    void ArrayCopyLinear_Click(object sender, RoutedEventArgs e) => OpenArrayCopyDialog(0);
    void ArrayCopyPolar_Click(object sender, RoutedEventArgs e) => OpenArrayCopyDialog(1);
    void ArrayCopyMirror_Click(object sender, RoutedEventArgs e) => OpenArrayCopyDialog(2);

    private void OpenArrayCopyDialog(int initialTabIndex)
    {
        if (_busy || _production || !_setupProgramReady) return;
        if (_program.Items.Count == 0) { Status("当前程序尚无测量要素，请先添加要素再执行阵列复制。"); return; }
        var selectedIds = Selected is { } sel ? new List<string> { sel.Id } : _program.Items.Where(i => i.ShowInResults).Select(i => i.Id).Take(1).ToList();
        if (selectedIds.Count == 0) { Status("请先选中一个要复制的测量要素。"); return; }
        var w = CanvasView.ImageSource?.PixelWidth ?? 640;
        var h = CanvasView.ImageSource?.PixelHeight ?? 480;
        var dlg = new ArrayCopyWindow(_program, selectedIds, w, h, initialTabIndex) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.CreatedItems.Count == 0) return;
        CaptureUndo();
        _program.Items.AddRange(dlg.CreatedItems);
        Changed($"阵列复制完成：共新增 {dlg.CreatedItems.Count} 个测量项目。");
        SelectItem(dlg.CreatedItems[^1].Id);
        _ = AutoMeasureAfterInteractiveEditAsync();
    }

    void ScaleRoi_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || Selected is not { } item || !MeasurementCatalog.IsDirect(item.Kind))
        {
            Status("请先选中一个直接检测要素（直线、圆、圆弧或矩形区域）再缩放检测区域。");
            return;
        }
        var choice = UiDialog.Show(this, $"是否将「{item.Name}」的检测搜索范围放大 1.25 倍？\n（点击「否」则缩小为 0.8 倍，点击「取消」不更改）", "放大 / 缩小检测区域", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (choice == MessageBoxResult.Cancel) return;
        CaptureUndo();
        ArrayCopyService.ScaleRoi(item, choice == MessageBoxResult.Yes ? 1.25 : 0.8);
        Changed($"已将「{item.Name}」检测搜索区域{(choice == MessageBoxResult.Yes ? "放大 1.25×" : "缩小 0.8×")}。");
        _ = AutoMeasureAfterInteractiveEditAsync();
    }

    // ===== 4. Measurement Diagnostics (Repeatability & Stability) =====
    void MeasurementDiagnostic_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || !_setupProgramReady) return;
        if (_program.Items.Count == 0) { Status("请先添加至少一个测量项目，再执行测量诊断。"); return; }
        var currentImg = !string.IsNullOrWhiteSpace(_setupImagePath) ? _setupImagePath : _program.ReferenceImagePath;
        Func<CancellationToken, Task<(string Path, string Label)>>? liveGrab = Hardware.Camera.IsConnected
            ? async ct =>
            {
                var frame = await Hardware.GrabFrameResilientAsync(ct: ct);
                var tmp = SaveCameraFrameToTempProbePng(frame);
                return (tmp, "相机实拍");
            }
            : null;
        var dlg = new MeasurementDiagnosticWindow(
            _program,
            (imgPath, _) => _engine.RunAsync(_program, imgPath),
            currentImg,
            _lastRun,
            liveGrab)
        { Owner = this };
        dlg.ShowDialog();
    }

    // ===== 5. Canvas Annotations & Markers =====
    void AnnotationEditor_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || !_setupProgramReady) return;
        var before = JsonSerializer.Serialize(_program, ProgramStorage.JsonOptions);
        var w = CanvasView.ImageSource?.PixelWidth ?? 640;
        var h = CanvasView.ImageSource?.PixelHeight ?? 480;
        var dlg = new AnnotationEditorWindow(_program, w, h) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        _undoStack.Push(before);
        _redoStack.Clear();
        if (!_singleMode) _dirty = true;
        RefreshOverlays();
        UpdateControls();
        Status($"已更新画布批注与标记（共 {_program.Annotations.Count} 项）。");
    }

    // ===== 6. Best Lighting Automatic Search =====
    async void BestLightingSearch_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var chosen = RunBestLightingSearchDialog(_program.Illumination);
        if (chosen is null) return;
        CaptureUndo();
        _program.Illumination = chosen.Clone();
        if (Hardware.Lighting.IsConnected) await Hardware.Lighting.ApplyRecipeAsync(_program.Illumination);
        if (Hardware.Camera.IsConnected) await Hardware.Camera.SetExposureAsync(_program.Illumination.ExposureMicroseconds, _program.Illumination.GainDb);
        SyncDockedHardwarePanels();
        await RefreshSingleLivePreviewFrameIfActiveAsync();
        Status($"已应用最佳照明搜索配方：透过 {(chosen.TransmittedEnabled ? chosen.TransmittedBrightness : 0)}% / 环光 {(chosen.RingEnabled ? chosen.RingTop : 0)}% / 曝光 {chosen.ExposureMicroseconds / 1000.0:0.0} ms。");
    }

    internal IlluminationRecipe? RunBestLightingSearchDialog(IlluminationRecipe current)
    {
        var dlg = new BestLightingSearchWindow(current, async (recipe, ct) =>
        {
            if (!Hardware.Camera.IsConnected) await Hardware.ConnectAllAsync(ct);
            await Hardware.Lighting.ApplyRecipeAsync(recipe, ct);
            await Hardware.Camera.SetExposureAsync(recipe.ExposureMicroseconds, recipe.GainDb, ct);
            var frame = await Hardware.Camera.GrabSingleFrameAsync(ct);
            if (frame is { BgraPixels.Length: > 0, Width: > 0, Height: > 0 })
            {
                var bmp = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null, frame.BgraPixels, frame.Stride);
                bmp.Freeze();
                return bmp;
            }
            return null;
        })
        { Owner = this };
        return dlg.ShowDialog() == true ? dlg.SelectedRecipe : null;
    }

    // ===== 7. Display Menu Toggles (Magnifier / Grid / Saturated Pixels / Positioning Guide) =====
    void ToggleMagnifierMenu_Click(object sender, RoutedEventArgs e)
    {
        var on = MenuShowMagnifier.IsChecked;
        CanvasView.MagnifierEnabled = on;
        if (MagnifierButton is not null) MagnifierButton.IsChecked = on;
        Status(on ? "已开启 4× 实时光学放大镜。" : "已关闭实时光学放大镜。");
    }

    void ToggleGrid_Click(object sender, RoutedEventArgs e)
    {
        var on = MenuShowGrid.IsChecked;
        CanvasView.ShowGrid = on;
        Status(on ? "已开启画布坐标网格显示。" : "已关闭画布坐标网格显示。");
    }

    void ToggleCalipers_Click(object sender, RoutedEventArgs e)
    {
        var on = MenuShowCalipers.IsChecked;
        CanvasView.ShowCaliperBoxes = on;
        _syncingEdgeDisplay = true;
        try
        {
            if (EdgeModeCombo?.SelectedItem is System.Windows.Controls.ComboBoxItem cur && cur.Tag is string curTag && curTag is "all" or "all-calipers")
                SelectEdgeModeTag(on ? "all-calipers" : "all");
        }
        finally { _syncingEdgeDisplay = false; }
        Status(on ? "已开启卡尺框显示（自动抽稀避让重叠）。" : "已关闭卡尺框显示。");
    }

    void ToggleTemplateContours_Click(object sender, RoutedEventArgs e)
    {
        var on = MenuShowTemplateContours.IsChecked;
        CanvasView.ShowMatchedTemplateContours = on;
        Status(on ? "已开启主画布匹配模板绿色轮廓叠加。" : "已隐藏主画布匹配模板轮廓（仅保留简洁定位十字，避免与实测边重影）。");
    }

    void ToggleSaturated_Click(object sender, RoutedEventArgs e)
    {
        var on = MenuShowSaturated.IsChecked;
        CanvasView.ShowSaturatedPixels = on;
        Status(on ? "已开启饱和像素高亮（亮度 ≥ 250 像素以黄色标示）。" : "已关闭饱和像素高亮显示。");
    }

    void TogglePositioningGuide_Click(object sender, RoutedEventArgs e)
    {
        var on = ReferenceEquals(sender, ProdMenuGuideItem) ? ProdMenuGuideItem.IsChecked : MenuShowGuide.IsChecked;
        if (MenuShowGuide is not null) MenuShowGuide.IsChecked = on;
        if (ProdMenuGuideItem is not null) ProdMenuGuideItem.IsChecked = on;
        _program.ShowPositioningGuide = on;
        if (!_production && !_singleMode) _dirty = true;
        SyncPositioningGuideOverlay();
        Status(on ? "已开启定位指南叠影参考。" : "已关闭定位指南叠影参考。");
    }
}
