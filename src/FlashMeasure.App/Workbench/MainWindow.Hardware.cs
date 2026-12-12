using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.Core;
using FlashMeasure.Core.Hardware;

namespace FlashMeasure.App;

public partial class MainWindow
{
    private HardwareDeviceManager? _hardware;
    private BitmapSource? _liveSavedStaticImage;
    private BitmapSource? _fullFovThumbSource;
    private bool _livePreviewActive;
    private int _liveSessionGen;
    private WriteableBitmap? _liveFrameBuffer;
    private int _liveFramePending;

    internal HardwareDeviceManager Hardware => _hardware ??= CreateHardwareManager();

    private HardwareDeviceManager CreateHardwareManager()
    {
        var mgr = new HardwareDeviceManager(_options.Hardware);
        WireHardwareEvents(mgr);
        mgr.HardwareFaultOccurred += (dev, msg) =>
        {
            if (!_diagnostic) AccessGuard.Log(_dataDir, $"硬件异常({dev})", msg);
            Dispatcher.BeginInvoke(() => Status($"⚠ 硬件异常({dev})：{msg}"));
        };
        mgr.HardwareFaultRecovered += (dev, msg) =>
        {
            if (!_diagnostic) AccessGuard.Log(_dataDir, $"硬件恢复({dev})", msg);
            Dispatcher.BeginInvoke(() => Status($"✓ 硬件恢复({dev})：{msg}"));
        };
        _ = ConnectInitialHardwareSafelyAsync(mgr);
        _ = Task.Run(PruneOldTempModels);
        return mgr;
    }

    private async Task ConnectInitialHardwareSafelyAsync(HardwareDeviceManager mgr)
    {
        try { await mgr.ConnectAllAsync(); }
        catch (Exception ex)
        {
            _ = Dispatcher.BeginInvoke(() => Status("硬件初始化提示：" + ex.Message));
        }
    }

    internal static void PruneRollingFiles(string dir, int maxKeep = 200)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            var files = new DirectoryInfo(dir).GetFiles("*.png");
            if (files.Length <= maxKeep) return;
            foreach (var old in files.OrderByDescending(f => f.LastWriteTimeUtc).Skip(maxKeep))
            {
                try { old.Delete(); } catch { }
            }
        }
        catch { }
    }

    private static void PruneOldTempModels()
    {
        try
        {
            var modelsDir = Path.Combine(Path.GetTempPath(), "FlashMeasure", "models");
            if (!Directory.Exists(modelsDir)) return;
            var cutoff = DateTime.UtcNow.AddHours(-24);
            foreach (var f in new DirectoryInfo(modelsDir).GetFiles())
            {
                if (f.LastWriteTimeUtc < cutoff)
                {
                    try { f.Delete(); } catch { }
                }
            }
        }
        catch { }
    }

    private void InitializeHardwareControlBar()
    {
        _ = Hardware; // Ensure initialized & connected

        async Task RunDockedStageOpAsync(Func<Task> stageOp)
        {
            if (_busy) return;
            try
            {
                await stageOp();
                await RefreshSingleLivePreviewFrameIfActiveAsync();
                SyncDockedHardwarePanels();
            }
            catch (Exception ex) { Status("载物台控制失败：" + ex.Message); }
        }

        async Task RunEmergencyStopAsync()
        {
            try
            {
                await Hardware.Stage.StopAsync();
                SyncDockedHardwarePanels();
                Status("已触发电动载物台急停（STOP）。");
            }
            catch (Exception ex) { Status("急停发送失败：" + ex.Message); }
        }

        // Wire instrument layout spec Z Control Panel
        ImZPanel.GetLensMode = () => Hardware.Camera.LensMode;
        ImZPanel.CloseRequested += () => { ImZPanel.Visibility = Visibility.Collapsed; UpdateHardwareBarVisuals(); };
        ImZPanel.MoveAbsoluteZRequested += z => RunDockedStageOpAsync(() => Hardware.Stage.MoveAbsoluteAsync(zMm: z));
        ImZPanel.JogRelativeZRequested += dz => RunDockedStageOpAsync(() => Hardware.Stage.MoveRelativeAsync(0, 0, dz, 0));
        ImZPanel.EmergencyStopRequested += RunEmergencyStopAsync;
        ImZPanel.AutoFocusRequested += async () =>
        {
            if (_busy) return new AutoFocusResult(false, Hardware.Stage.Position.ZMm, 0, [], "仪器忙，请稍候。");
            AutoFocusResult? res = null;
            await Guard(async () =>
            {
                res = await ExecuteAutoFocusCoreAsync();
                Status(res.Message);
            });
            return res ?? new AutoFocusResult(false, Hardware.Stage.Position.ZMm, 0, [], "自动对焦未完成。");
        };

        // Wire instrument layout spec Left XY Control Panel
        ImXyPanel.CloseRequested += () => { ImXyPanel.Visibility = Visibility.Collapsed; UpdateHardwareBarVisuals(); };
        ImXyPanel.MoveAbsoluteXyRequested += (x, y) => RunDockedStageOpAsync(() => Hardware.Stage.MoveAbsoluteAsync(xMm: x, yMm: y));
        ImXyPanel.JogRelativeXyRequested += (dx, dy) => RunDockedStageOpAsync(() => Hardware.Stage.MoveRelativeAsync(dx, dy, 0, 0));
        ImXyPanel.EmergencyStopRequested += RunEmergencyStopAsync;

        // Wire instrument layout spec Right θ Control Panel
        ImThetaPanel.CloseRequested += () => { ImThetaPanel.Visibility = Visibility.Collapsed; UpdateHardwareBarVisuals(); };
        ImThetaPanel.MoveAbsoluteThetaRequested += deg => RunDockedStageOpAsync(() => Hardware.Stage.MoveAbsoluteAsync(thetaDeg: deg));
        ImThetaPanel.JogRelativeThetaRequested += dDeg => RunDockedStageOpAsync(() => Hardware.Stage.MoveRelativeAsync(0, 0, 0, dDeg));
        ImThetaPanel.EmergencyStopRequested += RunEmergencyStopAsync;

        // Wire instrument layout spec Quick Lighting Popover
        ImQuickLightPopup.CloseRequested += () => { ImQuickLightPopup.Visibility = Visibility.Collapsed; UpdateHardwareBarVisuals(); };
        ImQuickLightPopup.OpenDetailRequested += () =>
        {
            ImQuickLightPopup.Visibility = Visibility.Collapsed;
            OpenDetailIlluminationPane();
        };
        ImQuickLightPopup.RecipeChanged += async recipe =>
        {
            _program.Illumination = recipe.Clone();
            if (!_production && !_singleMode) _dirty = true;
            await ApplyIlluminationLiveAsync(recipe);
        };

        // Wire instrument layout spec Orange-Header Right-Console "调整照明·曝光" Pane
        ImDetailLightPane.LiveRecipeChanged += ApplyIlluminationLiveAsync;
        ImDetailLightPane.Confirmed += async recipe =>
        {
            CaptureUndo();
            _program.Illumination = recipe.Clone();
            await ApplyIlluminationLiveAsync(_program.Illumination);
            ImDetailLightPane.Visibility = Visibility.Collapsed;
            if (!_production && !_singleMode) _dirty = true;
            RefreshProgram();
            UpdateHardwareBarVisuals();
            Status($"照明与曝光配方已保存（背光 {(_program.Illumination.TransmittedEnabled ? _program.Illumination.TransmittedBrightness + "%" : "关")} · 环形 {(_program.Illumination.RingEnabled ? "开" : "关")} · 曝光 {_program.Illumination.ExposureMicroseconds / 1000.0:0.0} ms）。");
        };
        ImDetailLightPane.Cancelled += async backup =>
        {
            _program.Illumination = backup.Clone();
            await ApplyIlluminationLiveAsync(_program.Illumination);
            ImDetailLightPane.Visibility = Visibility.Collapsed;
            UpdateHardwareBarVisuals();
            Status("已取消照明与曝光修改。");
        };

        SyncDockedHardwarePanels();
        UpdateHardwareBarVisuals();
    }

    private async Task ApplyIlluminationLiveAsync(IlluminationRecipe recipe)
    {
        try
        {
            await Hardware.Lighting.ApplyRecipeAsync(recipe);
            await Hardware.Camera.SetExposureAsync(recipe.ExposureMicroseconds, recipe.GainDb);
            await RefreshSingleLivePreviewFrameIfActiveAsync();
        }
        catch (Exception ex) { Status(ex.Message); }
    }

    private void WireHardwareEvents(HardwareDeviceManager mgr)
    {
        mgr.Camera.FrameReceived += OnHardwareCameraFrame;
        mgr.Camera.LiveStateChanged += OnHardwareLiveStateChanged;
        mgr.Stage.PositionChanged += OnHardwareStageChanged;
    }

    private void UnwireHardwareEvents(HardwareDeviceManager mgr)
    {
        mgr.Camera.FrameReceived -= OnHardwareCameraFrame;
        mgr.Camera.LiveStateChanged -= OnHardwareLiveStateChanged;
        mgr.Stage.PositionChanged -= OnHardwareStageChanged;
    }

    private void DisposeHardware()
    {
        if (_hardware is null) return;
        UnwireHardwareEvents(_hardware);
        _hardware.Dispose();
        _hardware = null;
    }

    private void FeedSimulatorFromBitmap(BitmapSource bitmap, string sourceName)
    {
        _fullFovThumbSource = bitmap;
        ImXyPanel?.UpdateThumbnail(bitmap);
        if (_hardware is null) return;
        try
        {
            var fmt = bitmap.Format == PixelFormats.Bgra32 ? bitmap : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            var w = fmt.PixelWidth;
            var h = fmt.PixelHeight;
            var stride = w * 4;
            var buf = new byte[stride * h];
            fmt.CopyPixels(buf, stride, 0);
            _hardware.FeedSimulatedSceneImage(buf, w, h, stride, sourceName);
        }
        catch { }
    }

    private void OnHardwareCameraFrame(CameraFrame frame)
    {
        if (!_livePreviewActive) return;
        var gen = System.Threading.Volatile.Read(ref _liveSessionGen);
        if (System.Threading.Interlocked.Exchange(ref _liveFramePending, 1) == 1) return;
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                if (!_livePreviewActive || gen != System.Threading.Volatile.Read(ref _liveSessionGen) || _busy || (_production && _awaitingNext)) return;
                RenderLiveFrameToCanvas(frame);
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _liveFramePending, 0);
            }
        });
    }

    private void StopLivePreviewImmediate()
    {
        System.Threading.Interlocked.Increment(ref _liveSessionGen);
        if (!_livePreviewActive && (_hardware is null || !_hardware.Camera.IsLive)) return;
        _livePreviewActive = false;
        try { _ = _hardware?.Camera.StopLiveAsync(); } catch { }
        if (_lastRun is null && VerdictText is not null && (VerdictText.Text == "正在播放" || VerdictText.Text == "LIVE"))
        {
            VerdictText.Text = UiStrings.L("待测量", "READY");
            VerdictText.Foreground = Hex("#38BDF8");
        }
        UpdateHardwareBarVisuals();
    }

    private void RenderLiveFrameToCanvas(CameraFrame frame)
    {
        if (_liveFrameBuffer is null || _liveFrameBuffer.PixelWidth != frame.Width || _liveFrameBuffer.PixelHeight != frame.Height)
            _liveFrameBuffer = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);

        _liveFrameBuffer.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.BgraPixels, frame.Stride, 0);
        if (!ReferenceEquals(CanvasView.ImageSource, _liveFrameBuffer))
            CanvasView.ImageSource = _liveFrameBuffer;
        else if (CanvasView.ShowSaturatedPixels)
            CanvasView.InvalidateLiveFrame();
        if (CanvasView.CadShapes.Count > 0)
            CanvasView.CadShapes = [];
        if (CanvasView.MatchedTemplates.Count > 0)
            CanvasView.MatchedTemplates = [];
        if (CanvasView.Overlays.Count > 0)
            CanvasView.Overlays = [];
        EmptyHint.Visibility = Visibility.Collapsed;
        ImageTitle.Text = UiStrings.L("实时相机 · ", "Live Cam · ") + frame.SourceDescription;
        ImageSizeText.Text = $"{frame.Width} × {frame.Height} px";
        VerdictText.Text = UiStrings.L("正在播放", "LIVE");
        VerdictText.Foreground = Hex("#38BDF8");
        var pos = Hardware.Stage.Position;
        RunInfoText.Text = UiStrings.L($"清晰度 {frame.FocusSharpness:0.0}", $"Focus {frame.FocusSharpness:0.0}") + $" · Z {pos.ZMm:0.0}mm · θ {pos.ThetaDeg:0.0}°";
        if (ImZPanel is { Visibility: Visibility.Visible })
            ImZPanel.UpdateState(pos.ZMm, frame.FocusSharpness);
    }

    private void OnHardwareLiveStateChanged(bool isLive)
    {
        var gen = System.Threading.Volatile.Read(ref _liveSessionGen);
        Dispatcher.BeginInvoke(() =>
        {
            if (gen != System.Threading.Volatile.Read(ref _liveSessionGen)) return;
            _livePreviewActive = isLive;
            UpdateHardwareBarVisuals();
        });
    }

    private void OnHardwareStageChanged(StagePosition pos)
    {
        Dispatcher.BeginInvoke(() =>
        {
            SyncDockedHardwarePanels();
            if (_livePreviewActive)
                RunInfoText.Text = $"X {pos.XMm:0.0} Y {pos.YMm:0.0} · Z {pos.ZMm:0.0}mm · θ {pos.ThetaDeg:0.0}°";
        });
    }

    private void SyncDockedHardwarePanels()
    {
        if (_hardware is null) return;
        var pos = _hardware.Stage.Position;
        ImZPanel?.UpdateState(pos.ZMm);
        ImXyPanel?.UpdateState(pos.XMm, pos.YMm, _hardware.Camera.LensMode);
        ImThetaPanel?.UpdateState(pos.ThetaDeg);
    }

    private void UpdateHardwareBarVisuals()
    {
        if (HwPlayButton is null || HwStopButton is null) return;
        var isLive = _livePreviewActive;
        var lens = Hardware.Camera.LensMode;

        HwPlayButton.Background = isLive ? Hex("#D4F3DF") : Brushes.Transparent;
        HwPlayButton.BorderBrush = isLive ? Hex("#2E9B4B") : Brushes.Transparent;
        HwStopButton.Background = !isLive ? Hex("#F9DADA") : Brushes.Transparent;
        HwStopButton.BorderBrush = !isLive ? Hex("#D63636") : Brushes.Transparent;

        void Mark(System.Windows.Controls.Button? btn, bool active)
        {
            if (btn is null) return;
            btn.Background = active ? Hex("#D2E6FA") : Brushes.Transparent;
            btn.BorderBrush = active ? Hex("#2C7FD0") : Brushes.Transparent;
        }
        Mark(HwLensHighButton, lens == OpticalLensMode.HighPrecision);
        Mark(HwLensWideButton, lens == OpticalLensMode.WideField);
        Mark(HwStageXyButton, ImXyPanel?.Visibility == Visibility.Visible);
        Mark(HwStageZButton, ImZPanel?.Visibility == Visibility.Visible);
        Mark(HwStageThetaButton, ImThetaPanel?.Visibility == Visibility.Visible);
        Mark(HwLightButton, ImQuickLightPopup?.Visibility == Visibility.Visible || ImDetailLightPane?.Visibility == Visibility.Visible);

        if (HwStageThetaButton is not null)
            HwStageThetaButton.Visibility = Hardware.Config.EnableRotaryUnit ? Visibility.Visible : Visibility.Collapsed;
    }

    internal async Task StartLivePreviewAsync()
    {
        if (!Hardware.Camera.IsConnected) await Hardware.ConnectAllAsync();
        await Hardware.Lighting.ApplyRecipeAsync(_program.Illumination);
        await Hardware.Camera.SetExposureAsync(_program.Illumination.ExposureMicroseconds, _program.Illumination.GainDb);
        await Hardware.Camera.SetLensModeAsync(_program.Illumination.LensMode);

        var gen = System.Threading.Interlocked.Increment(ref _liveSessionGen);
        if (!_livePreviewActive)
        {
            _liveSavedStaticImage = CanvasView.ImageSource;
            _livePreviewActive = true;
        }
        CanvasView.Overlays = [];
        CanvasView.MatchedTemplates = [];
        CanvasView.ShowCad = false;
        await Hardware.Camera.StartLiveAsync();
        if (gen != System.Threading.Volatile.Read(ref _liveSessionGen)) return;
        var first = await Hardware.Camera.GrabSingleFrameAsync();
        if (gen != System.Threading.Volatile.Read(ref _liveSessionGen)) return;
        RenderLiveFrameToCanvas(first);
        UpdateHardwareBarVisuals();
        DrawHint.Text = $"实时取流中（{Hardware.Camera.DisplayName}）· 调整照明/载物台/AF 后点击「拍摄」采图测量";
        Status(DrawHint.Text);
    }

    internal async Task StopLivePreviewAsync(bool restorePreviousStatic = true)
    {
        System.Threading.Interlocked.Increment(ref _liveSessionGen);
        if (!_livePreviewActive && !Hardware.Camera.IsLive) return;
        _livePreviewActive = false;
        await Hardware.Camera.StopLiveAsync();
        if (restorePreviousStatic && _liveSavedStaticImage is not null && !string.IsNullOrEmpty(_imagePath))
        {
            CanvasView.ImageSource = _liveSavedStaticImage;
            ImageTitle.Text = Path.GetFileName(_imagePath);
            RefreshCadOverlay();
            RefreshOverlays();
        }
        else if (restorePreviousStatic && _liveSavedStaticImage is null && string.IsNullOrEmpty(_imagePath))
        {
            CanvasView.ImageSource = null;
            EmptyHint.Visibility = Visibility.Visible;
        }
        if (_lastRun is null)
        {
            VerdictText.Text = UiStrings.L("正在停止", "STOPPED");
            VerdictText.Foreground = Hex("#94A3B8");
            RunInfoText.Text = UiStrings.L("预览已暂停", "Live Paused");
        }
        else
        {
            VerdictText.Text = _lastRun.Verdict;
            VerdictText.Foreground = _lastRun.Verdict == "OK" ? (_lastRun.HasWarning ? WarnTextBrush : OkTextBrush) : _lastRun.Verdict == "NG" ? NgTextBrush : Hex("#F5A623");
            RunInfoText.Text = $"{_lastRun.ElapsedMilliseconds:0} ms · {_lastRun.Unit}";
        }
        UpdateHardwareBarVisuals();
        Status("已停止相机实时预览。");
    }

    private async Task RefreshSingleLivePreviewFrameIfActiveAsync()
    {
        if (!_livePreviewActive) return;
        try
        {
            var frame = await Hardware.Camera.GrabSingleFrameAsync();
            RenderLiveFrameToCanvas(frame);
        }
        catch { }
    }

    async void HwPlay_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try { await StartLivePreviewAsync(); }
        catch (Exception ex) { Status(ex.Message); if (!_diagnostic) UiDialog.Show(this, ex.Message, "相机实时预览", MessageBoxButton.OK, MessageBoxImage.Information); }
    }

    async void HwStop_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        await StopLivePreviewAsync(restorePreviousStatic: true);
    }

    async void HwLensHigh_Click(object sender, RoutedEventArgs e) => await SwitchLensModeAsync(OpticalLensMode.HighPrecision);
    async void HwLensWide_Click(object sender, RoutedEventArgs e) => await SwitchLensModeAsync(OpticalLensMode.WideField);

    internal async Task SwitchLensModeAsync(OpticalLensMode mode)
    {
        if (_busy) return;
        try
        {
            await Hardware.Camera.SetLensModeAsync(mode);
            _program.Illumination.LensMode = mode;
            if (!_production && !_singleMode) _dirty = true;

            var calNote = "";
            if (!_production)
            {
                var settings = GetEffectiveLocalSettings();
                var canAutoSwap = (settings.DefaultCalibration?.AutoSwitchWithLensMode ?? true) &&
                                  (_program.Calibration.Method == "none" || MachineCalibrationStore.IsMachineDefault(_program.Calibration));
                if (canAutoSwap && MachineCalibrationStore.TryLoadDefault(settings, mode, out var modeCal, out _, ignoreAutoApplyFlag: true) && modeCal is not null)
                {
                    _program.Calibration = modeCal;
                    RefreshProgram();
                    calNote = $"（已自动切换本机{MachineCalibrationStore.ModeLabel(mode)}出厂标定 · {modeCal.Unit}）";
                }
            }

            SyncDockedHardwarePanels();
            UpdateHardwareBarVisuals();
            await RefreshSingleLivePreviewFrameIfActiveAsync();
            Status((mode == OpticalLensMode.HighPrecision ? "已切换至高精度测量倍率镜头模式" : "已切换至广角大视野测量模式") + (string.IsNullOrEmpty(calNote) ? "。" : calNote + "。"));
        }
        catch (Exception ex) { Status(ex.Message); }
    }

    internal void ToggleDockedStagePanel(string panel)
    {
        var showZ = panel == "z" && ImZPanel.Visibility != Visibility.Visible;
        var showXy = panel == "xy" && ImXyPanel.Visibility != Visibility.Visible;
        var showTheta = panel == "theta" && ImThetaPanel.Visibility != Visibility.Visible;

        ImZPanel.Visibility = showZ ? Visibility.Visible : Visibility.Collapsed;
        ImXyPanel.Visibility = showXy ? Visibility.Visible : Visibility.Collapsed;
        ImThetaPanel.Visibility = showTheta ? Visibility.Visible : Visibility.Collapsed;
        if (showXy && _fullFovThumbSource is not null) ImXyPanel.UpdateThumbnail(_fullFovThumbSource);
        SyncDockedHardwarePanels();
        UpdateHardwareBarVisuals();
    }

    internal void ToggleQuickIlluminationPopover(bool? forceVisible = null)
    {
        var next = forceVisible ?? (ImQuickLightPopup.Visibility != Visibility.Visible);
        if (next)
        {
            ImDetailLightPane.Visibility = Visibility.Collapsed;
            ImQuickLightPopup.LoadRecipe(_program.Illumination);
            ImQuickLightPopup.Visibility = Visibility.Visible;
        }
        else
        {
            ImQuickLightPopup.Visibility = Visibility.Collapsed;
        }
        UpdateHardwareBarVisuals();
    }

    internal void OpenDetailIlluminationPane()
    {
        ImQuickLightPopup.Visibility = Visibility.Collapsed;
        ImDetailLightPane.OpenWithRecipe(_program.Illumination);
        ImDetailLightPane.Visibility = Visibility.Visible;
        UpdateHardwareBarVisuals();
    }

    internal void CloseAllHardwareOverlays()
    {
        ImZPanel.Visibility = Visibility.Collapsed;
        ImXyPanel.Visibility = Visibility.Collapsed;
        ImThetaPanel.Visibility = Visibility.Collapsed;
        ImQuickLightPopup.Visibility = Visibility.Collapsed;
        ImDetailLightPane.Visibility = Visibility.Collapsed;
        UpdateHardwareBarVisuals();
    }

    void HwStageXy_Click(object sender, RoutedEventArgs e) { if (!_busy) ToggleDockedStagePanel("xy"); }
    void HwStageZ_Click(object sender, RoutedEventArgs e) { if (!_busy) ToggleDockedStagePanel("z"); }
    void HwStageTheta_Click(object sender, RoutedEventArgs e) { if (!_busy) ToggleDockedStagePanel("theta"); }

    void HwLight_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        // Menu item opens detailed orange pane directly (Manual Page 4-201); bottom icon toggles quick/detail illumination cleanly
        if (sender is System.Windows.Controls.MenuItem)
        {
            OpenDetailIlluminationPane();
            return;
        }
        if (ImDetailLightPane.Visibility == Visibility.Visible)
        {
            ImDetailLightPane.Visibility = Visibility.Collapsed;
            UpdateHardwareBarVisuals();
            return;
        }
        ToggleQuickIlluminationPopover();
    }

    async void HwAf_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        await Guard(async () =>
        {
            var res = await ExecuteAutoFocusCoreAsync();
            Status(res.Message);
        });
    }

    internal async Task<AutoFocusResult> ExecuteAutoFocusCoreAsync()
    {
        if (!Hardware.Camera.IsConnected || !Hardware.Stage.IsConnected)
            await Hardware.ConnectAllAsync();
        Status("正在执行 AF 自动对焦（Z 轴清晰度寻峰）…");
        var res = await Hardware.AutoFocus.RunAutoFocusAsync(Hardware.Camera, Hardware.Stage);
        if (res.Success)
        {
            _program.Illumination.FocusZMm = res.BestZMm;
            if (!_production && !_singleMode) _dirty = true;
            ImZPanel?.SetFocusCurve(res.SweepCurve, res.BestZMm);
            SyncDockedHardwarePanels();
            await RefreshSingleLivePreviewFrameIfActiveAsync();
        }
        return res;
    }

    async void HwCapture_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        await Guard(CaptureCameraFrameToWorkspaceAsync);
    }

    private void FeedSimulatorFromFile(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath)) return;
        if (!string.Equals(Hardware.Camera.DriverId, "simulator", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(Path.GetFullPath(imagePath));
            bmp.EndInit();
            bmp.Freeze();
            FeedSimulatorFromBitmap(bmp, Path.GetFileName(imagePath));
        }
        catch { }
    }

    internal async Task<string> CaptureCameraFrameForContinuousMeasureAsync(IlluminationRecipe? recipeOverride = null)
    {
        if (!Hardware.Camera.IsConnected) await Hardware.ConnectAllAsync();
        if (_livePreviewActive) await StopLivePreviewAsync(restorePreviousStatic: false);
        CloseAllHardwareOverlays();

        var recipe = recipeOverride ?? _program.Illumination;
        await Hardware.Lighting.ApplyRecipeAsync(recipe);
        await Hardware.Camera.SetExposureAsync(recipe.ExposureMicroseconds, recipe.GainDb);
        await Hardware.Camera.SetLensModeAsync(recipe.LensMode);
        var frame = await Hardware.GrabFrameResilientAsync();

        var capDir = Path.Combine(_dataDir, "captures");
        Directory.CreateDirectory(capDir);
        var capPath = Path.Combine(capDir, "cap-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".png");

        var wb = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
        wb.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.BgraPixels, frame.Stride, 0);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(wb));
        using (var fs = File.Create(capPath)) enc.Save(fs);
        PruneRollingFiles(capDir, 200);

        var decoded = await DecodeImage(capPath);
        _imagePath = capPath;
        _inspectionImagePath = capPath;
        _lastCameraCapturedPath = capPath;
        _lastImageFromLiveCamera = true;
        CanvasView.ImageSource = decoded.Bitmap;
        EmptyHint.Visibility = Visibility.Collapsed;
        ImageTitle.Text = Path.GetFileName(capPath);
        ImageSizeText.Text = $"{decoded.Info.Width} × {decoded.Info.Height} px";
        return capPath;
    }

    internal async Task<string> CaptureCameraFrameToWorkspaceAsync()
    {
        if (!Hardware.Camera.IsConnected) await Hardware.ConnectAllAsync();
        if (_production && !_productionProgramReady)
            throw new InvalidOperationException("连续测量模式下请先选择测量程序，再执行相机拍摄。");
        if (!_production && !_setupProgramReady) _setupProgramReady = true;
        if (_production && _awaitingNext) NextCycle();

        var wasLive = _livePreviewActive;
        if (wasLive) await StopLivePreviewAsync(restorePreviousStatic: false);
        CloseAllHardwareOverlays();

        await Hardware.Lighting.ApplyRecipeAsync(_program.Illumination);
        await Hardware.Camera.SetExposureAsync(_program.Illumination.ExposureMicroseconds, _program.Illumination.GainDb);
        await Hardware.Camera.SetLensModeAsync(_program.Illumination.LensMode);
        var frame = await Hardware.GrabFrameResilientAsync();

        var capDir = Path.Combine(_dataDir, "captures");
        Directory.CreateDirectory(capDir);
        var capPath = Path.Combine(capDir, "cap-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".png");

        var wb = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
        wb.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.BgraPixels, frame.Stride, 0);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(wb));
        using (var fs = File.Create(capPath)) enc.Save(fs);
        PruneRollingFiles(capDir, 200);

        await LoadImage(capPath, feedSimulator: false);
        _lastCameraCapturedPath = capPath;
        _lastImageFromLiveCamera = true;
        RefreshCadOverlay();
        Status($"相机拍摄完成：{Path.GetFileName(capPath)}（{frame.Width}×{frame.Height} · 清晰度 {frame.FocusSharpness:0.0}）");
        return capPath;
    }

    async void HwConfig_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (!_diagnostic && !AccessGuard.EnsureSettingsAccess(this)) return;
        var dlg = new HardwareSettingsWindow(Hardware) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        await Guard(async () =>
        {
            if (_livePreviewActive) await StopLivePreviewAsync(restorePreviousStatic: false);
            UnwireHardwareEvents(Hardware);
            await Hardware.ReconfigureAsync(dlg.ResultConfig);
            WireHardwareEvents(Hardware);
            _options.Hardware = dlg.ResultConfig.Clone();
            if (!_diagnostic)
            {
                try
                {
                    var saved = LocalSettingsStore.Load();
                    saved.Hardware = _options.Hardware.Clone();
                    LocalSettingsStore.Save(saved);
                }
                catch { }
            }
            UpdateHardwareBarVisuals();
            Status($"硬件驱动已切换：相机={Hardware.Camera.DisplayName} · 光源={Hardware.Lighting.DisplayName} · 载物台={Hardware.Stage.DisplayName}");
        });
    }
}
