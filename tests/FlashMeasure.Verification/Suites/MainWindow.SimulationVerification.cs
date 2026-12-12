using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FlashMeasure.Core;
using FlashMeasure.Core.Communication;
using FlashMeasure.Core.Hardware;

namespace FlashMeasure.App;

public partial class MainWindow
{
    /// <summary>
    /// End-to-end closed-loop full simulation verification (--verify-sim-all):
    /// Exercises every simulatable hardware physics loop, interactive hardware dialog &amp; docked panel,
    /// camera-triggered continuous production, real localhost TCP/Modbus-TCP/HTTP camera-trigger PLC/MES loop,
    /// repeatability diagnostics, array copy, canvas annotations, image program search, display overlays, and ja-JP UI/reports.
    /// </summary>
    internal async Task<object> VerifyFullSimulationAsync(string root, MainMenuWindow menu)
    {
        static void Require(bool cond, string msg) { if (!cond) throw new InvalidOperationException(msg); }

        static double MeanRegionLum(CameraFrame frame, double x0Frac, double x1Frac, double y0Frac, double y1Frac)
        {
            var x0 = Math.Clamp((int)(frame.Width * x0Frac), 0, frame.Width - 1);
            var x1 = Math.Clamp((int)(frame.Width * x1Frac), x0 + 1, frame.Width);
            var y0 = Math.Clamp((int)(frame.Height * y0Frac), 0, frame.Height - 1);
            var y1 = Math.Clamp((int)(frame.Height * y1Frac), y0 + 1, frame.Height);
            double sum = 0;
            long count = 0;
            for (var y = y0; y < y1; y += 2)
            {
                var row = y * frame.Stride;
                for (var x = x0; x < x1; x += 2)
                {
                    var off = row + x * 4;
                    sum += 0.114 * frame.BgraPixels[off] + 0.587 * frame.BgraPixels[off + 1] + 0.299 * frame.BgraPixels[off + 2];
                    count++;
                }
            }
            return count > 0 ? sum / count : 0;
        }

        static string SaveFramePng(CameraFrame frame, string path)
        {
            var wb = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
            wb.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.BgraPixels, frame.Stride, 0);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(wb));
            using var fs = File.Create(path);
            enc.Save(fs);
            return path;
        }

        var sampleDir = Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "plate-ref");
        var refImg = Path.Combine(sampleDir, "reference.png");
        var demoProgPath = Path.Combine(sampleDir, "demo.fmprog");
        Require(File.Exists(refImg) && File.Exists(demoProgPath), "缺少内置圆孔板示例程序或参考图。");

        // =========================================================================
        // 1. Default Synthetic Calibration Scene, Driver Catalog & Unbound Vendor Graceful Handling
        // =========================================================================
        int defaultSynthW, defaultSynthH;
        double defaultSynthSharpness;
        int camDriverCount, lightDriverCount, stageDriverCount;
        using (var freshSim = new HardwareDeviceManager(new HardwareConnectionConfig()))
        {
            await freshSim.ConnectAllAsync();
            camDriverCount = freshSim.AvailableCameraDrivers.Count;
            lightDriverCount = freshSim.AvailableLightingDrivers.Count;
            stageDriverCount = freshSim.AvailableStageDrivers.Count;
            Require(camDriverCount >= 4 && lightDriverCount >= 3 && stageDriverCount >= 3,
                $"硬件驱动注册表数量不足：cam={camDriverCount}, light={lightDriverCount}, stage={stageDriverCount}");

            var synthFrame = await freshSim.GrabSafeAsync();
            defaultSynthW = synthFrame.Width;
            defaultSynthH = synthFrame.Height;
            defaultSynthSharpness = synthFrame.FocusSharpness;
            Require(defaultSynthW >= 640 && defaultSynthH >= 480 && defaultSynthSharpness > 10.0,
                $"内置默认合成标定靶图异常：{defaultSynthW}x{defaultSynthH}, sharp={defaultSynthSharpness}");
            SaveFramePng(synthFrame, Path.Combine(root, "sim-default-synthetic-target.png"));
        }

        // Verify unbound real-device vendor adapters reject ConnectAsync & operations with NotSupportedException (B1-12)
        var vendorErrorsCaught = 0;
        var unboundCfg = new HardwareConnectionConfig
        {
            CameraDriverId = "hikvision-mvs",
            LightingDriverId = "opt-serial",
            StageDriverId = "zmotion-tcp"
        };
        using (var unboundMgr = new HardwareDeviceManager(unboundCfg))
        {
            try { await unboundMgr.Camera.ConnectAsync(unboundCfg); } catch (NotSupportedException ex) when (ex.Message.Contains("尚未安装", StringComparison.Ordinal)) { vendorErrorsCaught++; }
            try { await unboundMgr.Camera.GrabSingleFrameAsync(); } catch (NotSupportedException ex) when (ex.Message.Contains("尚未安装", StringComparison.Ordinal)) { vendorErrorsCaught++; }
            try { await unboundMgr.Lighting.ConnectAsync(unboundCfg); } catch (NotSupportedException ex) when (ex.Message.Contains("尚未安装", StringComparison.Ordinal)) { vendorErrorsCaught++; }
            try { await unboundMgr.Lighting.ApplyRecipeAsync(new IlluminationRecipe()); } catch (NotSupportedException ex) when (ex.Message.Contains("尚未安装", StringComparison.Ordinal)) { vendorErrorsCaught++; }
            try { await unboundMgr.Stage.ConnectAsync(unboundCfg); } catch (NotSupportedException ex) when (ex.Message.Contains("尚未安装", StringComparison.Ordinal)) { vendorErrorsCaught++; }
            try { await unboundMgr.Stage.MoveAbsoluteAsync(xMm: 1.0); } catch (NotSupportedException ex) when (ex.Message.Contains("尚未安装", StringComparison.Ordinal)) { vendorErrorsCaught++; }
        }
        Require(vendorErrorsCaught == 6, $"未安装真机驱动插件的拒绝与引导拦截不足：{vendorErrorsCaught}/6");

        // =========================================================================
        // 2. Full 4-Channel Optical Physics (4-Sector Directional Ring, Coaxial,
        //    Backlight, Exposure, Gain, AutoBrightness, TurnAllOff)
        // =========================================================================
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        await Hardware.ConnectAllAsync();
        await Hardware.Stage.HomeAllAsync();
        await Hardware.Camera.SetLensModeAsync(OpticalLensMode.WideField);
        FeedSimulatorFromFile(refImg);

        // 4-Sector Directional Ring luminance gradient proof (differential Top vs Bot, Left vs Right to cancel workpiece geometry asymmetry)
        await Hardware.Camera.SetExposureAsync(8000, 0);
        await Hardware.Lighting.ApplyRecipeAsync(new IlluminationRecipe { TransmittedEnabled = false, CoaxialEnabled = false, RingEnabled = true, RingTopEnabled = true, RingBottomEnabled = false, RingLeftEnabled = false, RingRightEnabled = false, RingTop = 100 });
        var ringTopFrame = await Hardware.Camera.GrabSingleFrameAsync();

        await Hardware.Lighting.ApplyRecipeAsync(new IlluminationRecipe { TransmittedEnabled = false, CoaxialEnabled = false, RingEnabled = true, RingTopEnabled = false, RingBottomEnabled = true, RingLeftEnabled = false, RingRightEnabled = false, RingBottom = 100 });
        var ringBotFrame = await Hardware.Camera.GrabSingleFrameAsync();

        await Hardware.Lighting.ApplyRecipeAsync(new IlluminationRecipe { TransmittedEnabled = false, CoaxialEnabled = false, RingEnabled = true, RingTopEnabled = false, RingBottomEnabled = false, RingLeftEnabled = true, RingRightEnabled = false, RingLeft = 100 });
        var ringLeftFrame = await Hardware.Camera.GrabSingleFrameAsync();

        await Hardware.Lighting.ApplyRecipeAsync(new IlluminationRecipe { TransmittedEnabled = false, CoaxialEnabled = false, RingEnabled = true, RingTopEnabled = false, RingBottomEnabled = false, RingLeftEnabled = false, RingRightEnabled = true, RingRight = 100 });
        var ringRightFrame = await Hardware.Camera.GrabSingleFrameAsync();

        var topGradDelta = MeanRegionLum(ringTopFrame, 0, 1, 0, 0.45) - MeanRegionLum(ringBotFrame, 0, 1, 0, 0.45);
        var botGradDelta = MeanRegionLum(ringBotFrame, 0, 1, 0.55, 1) - MeanRegionLum(ringTopFrame, 0, 1, 0.55, 1);
        var leftGradDelta = MeanRegionLum(ringLeftFrame, 0, 0.45, 0, 1) - MeanRegionLum(ringRightFrame, 0, 0.45, 0, 1);
        var rightGradDelta = MeanRegionLum(ringRightFrame, 0.55, 1, 0, 1) - MeanRegionLum(ringLeftFrame, 0.55, 1, 0, 1);

        Require(topGradDelta > 3.0 && botGradDelta > 3.0 && leftGradDelta > 3.0 && rightGradDelta > 3.0,
            $"4 分区环形光源方向性梯度响应异常：Top={topGradDelta:0.##}, Bot={botGradDelta:0.##}, Left={leftGradDelta:0.##}, Right={rightGradDelta:0.##}");

        // Coaxial surface illumination proof
        await Hardware.Lighting.ApplyRecipeAsync(new IlluminationRecipe { TransmittedEnabled = true, TransmittedBrightness = 30, CoaxialEnabled = false, RingEnabled = false });
        var coaxOffLum = MeanRegionLum(await Hardware.Camera.GrabSingleFrameAsync(), 0.25, 0.75, 0.25, 0.75);
        await Hardware.Lighting.ApplyRecipeAsync(new IlluminationRecipe { TransmittedEnabled = true, TransmittedBrightness = 30, CoaxialEnabled = true, CoaxialBrightness = 100, RingEnabled = false });
        var coaxOnLum = MeanRegionLum(await Hardware.Camera.GrabSingleFrameAsync(), 0.25, 0.75, 0.25, 0.75);
        Require(coaxOnLum > coaxOffLum + 20.0, $"同轴落射照明未明显提亮工件表面：off={coaxOffLum:0.#}, on={coaxOnLum:0.#}");

        // Exposure, Gain & AutoBrightness physics proof
        await Hardware.Lighting.ApplyRecipeAsync(new IlluminationRecipe { TransmittedEnabled = true, TransmittedBrightness = 60, AutoBrightness = false });
        await Hardware.Camera.SetExposureAsync(4000, 0);
        var expLowLum = MeanRegionLum(await Hardware.Camera.GrabSingleFrameAsync(), 0, 1, 0, 1);
        await Hardware.Camera.SetExposureAsync(16000, 0);
        var expHighLum = MeanRegionLum(await Hardware.Camera.GrabSingleFrameAsync(), 0, 1, 0, 1);
        await Hardware.Camera.SetExposureAsync(8000, 0);
        var gain0Lum = MeanRegionLum(await Hardware.Camera.GrabSingleFrameAsync(), 0, 1, 0, 1);
        await Hardware.Camera.SetExposureAsync(8000, 12);
        var gain12Lum = MeanRegionLum(await Hardware.Camera.GrabSingleFrameAsync(), 0, 1, 0, 1);
        Require(expHighLum > expLowLum + 40.0 && gain12Lum > gain0Lum + 30.0,
            $"曝光/增益物理亮度响应异常：exp4ms={expLowLum:0.#}, exp16ms={expHighLum:0.#}, g0={gain0Lum:0.#}, g12={gain12Lum:0.#}");

        await Hardware.Lighting.ApplyRecipeAsync(new IlluminationRecipe { TransmittedEnabled = true, TransmittedBrightness = 60, AutoBrightness = true });
        await Hardware.Camera.SetExposureAsync(2000, 0);
        var autoLowExpLum = MeanRegionLum(await Hardware.Camera.GrabSingleFrameAsync(), 0, 1, 0, 1);
        await Hardware.Camera.SetExposureAsync(8000, 0);
        var autoNormExpLum = MeanRegionLum(await Hardware.Camera.GrabSingleFrameAsync(), 0, 1, 0, 1);
        Require(Math.Abs(autoLowExpLum - autoNormExpLum) < 2.0,
            $"自动亮度补偿未稳住曝光变化：2ms={autoLowExpLum:0.##}, 8ms={autoNormExpLum:0.##}");

        // TurnAllOff proof
        await Hardware.Lighting.TurnAllOffAsync();
        await Hardware.Camera.SetExposureAsync(8000, 0);
        var allOffLum = MeanRegionLum(await Hardware.Camera.GrabSingleFrameAsync(), 0, 1, 0, 1);
        Require(allOffLum < 35.0, $"全关照明后视场亮度应大幅下降：{allOffLum:0.#}");

        // Restore nominal lighting
        await Hardware.Lighting.ApplyRecipeAsync(new IlluminationRecipe());
        await Hardware.Camera.SetExposureAsync(8000, 0);

        // =========================================================================
        // 3. Closed-Loop Stage (XY Shift, θ Rotation, Z Defocus->AF, 2x Lens) +
        //    Template-Aligned Metrology + Anti-Corruption Repeat Capture Proof
        // =========================================================================
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        await Hardware.Stage.HomeAllAsync();
        await Hardware.Camera.SetLensModeAsync(OpticalLensMode.WideField);
        FeedSimulatorFromFile(refImg);

        // Ensure reference baseline capture & measurement at home (0, 0, 25, 0°)
        await CaptureCameraFrameToWorkspaceAsync();
        await RunCycle();
        var homeRun = _lastRun ?? throw new InvalidOperationException("原点仿真基准测量失败。");
        Require(homeRun.Verdict == "OK", $"原点仿真采图基准测量非 OK：{homeRun.Verdict} ({homeRun.Message})");
        var circleItem = _program.Items.First(i => i.Kind == MeasurementKind.Circle);
        var homeCircle = homeRun.Items.Single(r => r.ItemId == circleItem.Id);
        var baseDia = homeCircle.Value!.Value;
        var baseCx = homeCircle.Geometry[0].X;
        var baseCy = homeCircle.Geometry[0].Y;

        // 3a. XY Stage Translation (+3.0 mm, -2.0 mm -> +36 px X, +24 px Y) + Anti-Corruption Repeat Capture
        await Hardware.Stage.MoveAbsoluteAsync(xMm: 3.0, yMm: -2.0, zMm: 25.0, thetaDeg: 0.0);
        await CaptureCameraFrameToWorkspaceAsync();
        await RunCycle();
        var xyRun1 = _lastRun!;
        var xyCircle1 = xyRun1.Items.Single(r => r.ItemId == circleItem.Id);
        var dxObs = xyCircle1.Geometry[0].X - baseCx;
        var dyObs = xyCircle1.Geometry[0].Y - baseCy;
        Require(xyRun1.Located && xyRun1.Verdict == "OK" &&
                Math.Abs(xyCircle1.Value!.Value - baseDia) < 1.8 &&
                Math.Abs(dxObs - 36.0) < 6.0 && Math.Abs(dyObs - 24.0) < 6.0,
            $"XY 平移闭环测量异常：Verdict={xyRun1.Verdict}, D={xyCircle1.Value:0.###} (base {baseDia:0.###}), dXY=({dxObs:0.#},{dyObs:0.#})");
        await App.ExportVisual(this, Path.Combine(root, "sim-stage-xy-shifted-measured.png"));

        // Second capture immediately at same stage pose MUST NOT compound-shift the base scene!
        await CaptureCameraFrameToWorkspaceAsync();
        await RunCycle();
        var xyRun2 = _lastRun!;
        var xyCircle2 = xyRun2.Items.Single(r => r.ItemId == circleItem.Id);
        Require(xyRun2.Verdict == "OK" &&
                Math.Abs(xyCircle2.Geometry[0].X - xyCircle1.Geometry[0].X) < 1.0 &&
                Math.Abs(xyCircle2.Geometry[0].Y - xyCircle1.Geometry[0].Y) < 1.0,
            $"连续两次相机拍摄发生仿真底图叠乘漂移：pt1=({xyCircle1.Geometry[0].X:0.#},{xyCircle1.Geometry[0].Y:0.#}), pt2=({xyCircle2.Geometry[0].X:0.#},{xyCircle2.Geometry[0].Y:0.#})");

        // 3b. θ Rotary Stage Rotation (+15.0°) -> Template Angle Tracking & Invariant Diameter
        await Hardware.Stage.MoveAbsoluteAsync(xMm: 0.0, yMm: 0.0, zMm: 25.0, thetaDeg: 15.0);
        await CaptureCameraFrameToWorkspaceAsync();
        await RunCycle();
        var rotRun = _lastRun!;
        var rotCircle = rotRun.Items.Single(r => r.ItemId == circleItem.Id);
        Require(rotRun.Located && rotRun.Verdict == "OK" &&
                Math.Abs(Math.Abs(rotRun.AngleDegrees) - 15.0) < 3.5 &&
                Math.Abs(rotCircle.Value!.Value - baseDia) < 1.8,
            $"θ 旋转 15° 闭环测量异常：Verdict={rotRun.Verdict}, Angle={rotRun.AngleDegrees:0.##}°, D={rotCircle.Value:0.###} (base {baseDia:0.###})");
        await App.ExportVisual(this, Path.Combine(root, "sim-stage-theta-rotated-measured.png"));

        // 3c. Z-Axis Defocus (8 mm) -> Contrast AF Sweep -> Recovery -> Sharp Capture & Measure
        await Hardware.Stage.MoveAbsoluteAsync(xMm: 0.0, yMm: 0.0, zMm: 8.0, thetaDeg: 0.0);
        var severeDefocus = await Hardware.Camera.GrabSingleFrameAsync();
        var afSweepRes = await ExecuteAutoFocusCoreAsync();
        var postAfFrame = await Hardware.Camera.GrabSingleFrameAsync();
        Require(afSweepRes.Success && Math.Abs(afSweepRes.BestZMm - 25.0) <= 1.2 &&
                afSweepRes.SweepCurve.Count >= 12 &&
                postAfFrame.FocusSharpness > severeDefocus.FocusSharpness * 1.6,
            $"Z 轴重度离焦 AF 寻峰恢复异常：bestZ={afSweepRes.BestZMm:0.##}mm, samples={afSweepRes.SweepCurve.Count}, sharp {severeDefocus.FocusSharpness:0.#}->{postAfFrame.FocusSharpness:0.#}");
        await CaptureCameraFrameToWorkspaceAsync();
        await RunCycle();
        var afMeasureRun = _lastRun!;
        var afDia = afMeasureRun.Items.Single(r => r.ItemId == circleItem.Id).Value!.Value;
        Require(afMeasureRun.Verdict == "OK" && Math.Abs(afDia - baseDia) < 1.5,
            $"AF 对焦后采图实测异常：Verdict={afMeasureRun.Verdict}, D={afDia:0.###} (base {baseDia:0.###})");

        // 3d. High-Precision 2x Optical Lens Magnification Proof via Real Subpixel Circle Measurement
        var imgW = homeRun.ImageWidth > 0 ? homeRun.ImageWidth : 1280;
        var imgH = homeRun.ImageHeight > 0 ? homeRun.ImageHeight : 960;
        var centerStageX = (imgW * 0.5 - baseCx) / Hardware.Config.StagePixelsPerMm;
        var centerStageY = -(imgH * 0.5 - baseCy) / Hardware.Config.StagePixelsPerMm;
        await Hardware.Stage.MoveAbsoluteAsync(xMm: centerStageX, yMm: centerStageY, zMm: 25.0, thetaDeg: 0.0);
        await SwitchLensModeAsync(OpticalLensMode.HighPrecision);
        var lens2xFrame = await Hardware.Camera.GrabSingleFrameAsync();
        var lens2xPng = SaveFramePng(lens2xFrame, Path.Combine(root, "sim-lens-2x.png"));
        var lens2xProg = new MeasurementProgram
        {
            Name = "2x高精度倍率物理验证",
            Items =
            [
                new MeasurementItem
                {
                    Id = "c2x", Name = "2x中心圆", Kind = MeasurementKind.Circle, ValueMode = "diameter",
                    Roi = new() { CenterX = lens2xFrame.Width * 0.5, CenterY = lens2xFrame.Height * 0.5, Radius = baseDia, SearchWidth = 26 },
                    EdgeTransition = "all", MeasureSelect = "all", EdgeThreshold = 18, CaliperCount = 64, EvaluateTolerance = false
                }
            ]
        };
        var lens2xRun = await _engine.RunAsync(lens2xProg, lens2xPng);
        var dia2x = lens2xRun.Items[0].Value ?? 0;
        var magRatio = dia2x / baseDia;
        Require(lens2xRun.Items[0].Verdict == "OK" && Math.Abs(magRatio - 2.0) < 0.06,
            $"高精度 2× 光学切镜物理放大倍率异常：D_1x={baseDia:0.##}, D_2x={dia2x:0.##}, ratio={magRatio:0.###}");
        await SwitchLensModeAsync(OpticalLensMode.WideField);
        await Hardware.Stage.HomeAllAsync();

        // 3e. Rotary Unit Toggle (Disable θ -> Hide UI Button -> Restore)
        var noRotaryCfg = Hardware.Config.Clone();
        noRotaryCfg.EnableRotaryUnit = false;
        UnwireHardwareEvents(Hardware);
        await Hardware.ReconfigureAsync(noRotaryCfg);
        WireHardwareEvents(Hardware);
        UpdateHardwareBarVisuals();
        Require(!Hardware.Stage.HasRotaryAxis && HwStageThetaButton.Visibility == Visibility.Collapsed,
            "关闭旋转装置配置后未能隐藏底部 θ 控件按钮。");
        noRotaryCfg.EnableRotaryUnit = true;
        UnwireHardwareEvents(Hardware);
        await Hardware.ReconfigureAsync(noRotaryCfg);
        WireHardwareEvents(Hardware);
        FeedSimulatorFromFile(refImg);
        UpdateHardwareBarVisuals();
        Require(Hardware.Stage.HasRotaryAxis && HwStageThetaButton.Visibility == Visibility.Visible,
            "重新启用旋转装置配置后未能恢复底部 θ 控件按钮。");

        // =========================================================================
        // 4. Interactive Hardware Dialogs & Docked Panels (Live Push + Cancel Restore)
        // =========================================================================
        // 4a. BestLightingSearchWindow (5 modes live capture + Sobel scoring + Cancel restore + Best confirm)
        var subOptRecipe = new IlluminationRecipe { TransmittedEnabled = true, TransmittedBrightness = 35, CoaxialEnabled = false, RingEnabled = false };
        await Hardware.Lighting.ApplyRecipeAsync(subOptRecipe);
        async Task<BitmapSource?> LiveSearchCaptureAsync(IlluminationRecipe r, CancellationToken ct)
        {
            await Hardware.Lighting.ApplyRecipeAsync(r, ct);
            await Hardware.Camera.SetExposureAsync(r.ExposureMicroseconds, r.GainDb, ct);
            var f = await Hardware.Camera.GrabSingleFrameAsync(ct);
            var bmp = BitmapSource.Create(f.Width, f.Height, 96, 96, PixelFormats.Bgra32, null, f.BgraPixels, f.Stride);
            bmp.Freeze();
            return bmp;
        }
        var bestWin = new BestLightingSearchWindow(subOptRecipe, LiveSearchCaptureAsync) { Owner = this };
        App.PrepareHiddenVerification(bestWin);
        bestWin.Show();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await bestWin.WaitSearchCompleteForVerificationAsync();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var searchCandidates = bestWin.CandidateSummariesForVerification;
        Require(bestWin.CandidateCountForVerification == 5 && searchCandidates.All(c => c.HasPreview && c.Score > 0),
            "最佳照明搜索未完成全部 5 种模式的实时采图与清晰度评分。");
        await App.ExportVisual(bestWin, Path.Combine(root, "sim-best-lighting-search.png"));
        var recommendedMode = searchCandidates[bestWin.BestIndexForVerification].Mode;
        var recommendedScore = searchCandidates[bestWin.BestIndexForVerification].Score;
        bestWin.Close(); // Cancel -> must restore subOptRecipe!
        await bestWin.RestoreTaskForVerification;
        Require(Hardware.Lighting.CurrentRecipe.TransmittedBrightness == 35 && !Hardware.Lighting.CurrentRecipe.RingEnabled,
            $"最佳照明搜索取消后未恢复原始照明配方：Trans={Hardware.Lighting.CurrentRecipe.TransmittedBrightness}");

        var bestWinConfirm = new BestLightingSearchWindow(subOptRecipe, LiveSearchCaptureAsync) { Owner = this };
        App.PrepareHiddenVerification(bestWinConfirm);
        bestWinConfirm.Show();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await bestWinConfirm.WaitSearchCompleteForVerificationAsync();
        var bestChosenRecipe = bestWinConfirm.SelectBestForVerification();
        bestWinConfirm.Close();
        await bestWinConfirm.RestoreTaskForVerification;
        await Hardware.Lighting.ApplyRecipeAsync(bestChosenRecipe);

        // 4b. Docked Stage Panels: ImXyPanel / ImZPanel / ImThetaPanel (Live coordinate sync + M vs T relative zero)
        ToggleDockedStagePanel("xy");
        await Hardware.Stage.MoveAbsoluteAsync(xMm: 3.5, yMm: -2.0, zMm: 22.0, thetaDeg: 45.0);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Require(ImXyPanel.Visibility == Visibility.Visible && Math.Abs(Hardware.Stage.Position.XMm - 3.5) < 1e-3 && Math.Abs(Hardware.Stage.Position.YMm + 2.0) < 1e-3,
            "侧边 XY 载物台面板显示或定位同步异常。");
        ToggleDockedStagePanel("z");
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Require(ImZPanel.Visibility == Visibility.Visible && Math.Abs(Hardware.Stage.Position.ZMm - 22.0) < 1e-3,
            "侧边 Z 轴面板显示或高度同步异常。");
        ToggleDockedStagePanel("theta");
        await Hardware.Stage.MoveAbsoluteAsync(thetaDeg: 35.0);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        ImThetaPanel.SetRelativeZeroForVerification();
        Require(ImThetaPanel.ReadAngleLcdForVerification() == "0.00", $"θ 面板设 0° 后 T 模式未归零：{ImThetaPanel.ReadAngleLcdForVerification()}");
        await Hardware.Stage.MoveRelativeAsync(0, 0, 0, 15.0);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var thetaTLcd = ImThetaPanel.ReadAngleLcdForVerification();
        ImThetaPanel.SwitchModeForVerification(relativeT: false);
        var thetaMLcd = ImThetaPanel.ReadAngleLcdForVerification();
        Require(thetaTLcd == "15.00" && thetaMLcd == "50.00", $"θ 面板 M/T 切换读数异常：T={thetaTLcd}, M={thetaMLcd}");
        await Hardware.Stage.HomeAllAsync();
        CloseAllHardwareOverlays();

        // 4c. Docked Illumination Panels: ImQuickLightPopup & ImDetailLightPane (Live edit + Cancel restore)
        _program.Illumination = new IlluminationRecipe { TransmittedEnabled = true, TransmittedBrightness = 80 };
        await Hardware.Lighting.ApplyRecipeAsync(_program.Illumination);
        ToggleQuickIlluminationPopover(true);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Require(ImQuickLightPopup.Visibility == Visibility.Visible, "底栏快捷照明浮层未打开。");
        OpenDetailIlluminationPane();
        ImDetailLightPane.EditTransmittedForVerification(30);
        await Task.Delay(50);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Require(Hardware.Lighting.CurrentRecipe.TransmittedBrightness == 30, "右侧详细照明面板实时推送失败。");
        ImDetailLightPane.CancelForVerification();
        await Task.Delay(50);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Require(Hardware.Lighting.CurrentRecipe.TransmittedBrightness == 80 && ImDetailLightPane.Visibility == Visibility.Collapsed,
            $"右侧详细照明面板取消后未恢复备份配方：Trans={Hardware.Lighting.CurrentRecipe.TransmittedBrightness}");

        // =========================================================================
        // 5. Continuous Camera Production + Multi-Pass Average + CancelLastSave +
        //    Real Localhost PLC/MES Camera Triggers (TCP / Modbus FC06+FC16 / HTTP / Console)
        // =========================================================================
        var simProdProg = Path.Combine(root, "sim-prod-plate.fmprog");
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        await SaveProgramAt(simProdProg);

        PrepareProduction();
        await OpenProgramForMode(simProdProg);
        FeedSimulatorFromFile(refImg);
        await Hardware.Stage.HomeAllAsync();
        await Hardware.Lighting.ApplyRecipeAsync(new IlluminationRecipe());
        await Hardware.Camera.SetExposureAsync(8000, 0);

        // 5a. Continuous Camera Capture + Measure + CancelLastSave rollback
        SerialCounterBox.Text = "0001";
        var contCapPath = await CaptureCameraFrameForContinuousMeasureAsync();
        Require(File.Exists(contCapPath), "连续测量虚拟相机抓帧落盘失败。");
        await Measure();
        Require(_lastRun is { Verdict: "OK" } && SerialCounterBox.Text == "0002" && _lastSavedRecordPaths.Count > 0,
            $"连续相机拍摄测量或串号自增异常：Verdict={_lastRun?.Verdict}, SN={SerialCounterBox.Text}, Files={_lastSavedRecordPaths.Count}");
        var savedBeforeCancel = _lastSavedRecordPaths.ToList();
        CancelLastSave();
        Require(SerialCounterBox.Text == "0001" && savedBeforeCancel.All(p => !File.Exists(p)),
            "连续测量「取消保存」未清理记录文件或未回滚串行计数器。");
        NextCycle();

        // 5b. Multi-Pass Average Measurement (AverageCount = 3 on live camera vs static file single-pass guard)
        _program.AverageCount = 3;
        await CaptureCameraFrameForContinuousMeasureAsync();
        await Measure();
        Require(_lastRun is { Verdict: "OK" } && _lastRun.Items.Any(i => i.Message.Contains("3 次平均", StringComparison.Ordinal)),
            "实时相机多次平均测量模式 (AverageCount=3) 未生效。");
        NextCycle();
        await LoadImage(refImg, feedSimulator: false);
        await Measure();
        Require(_lastRun is { Verdict: "OK" } && !_lastRun.Items.Any(i => i.Message.Contains("3 次平均", StringComparison.Ordinal))
            && (_lastRun.Message ?? "").Contains("静态图像模式仅执行 1 次", StringComparison.Ordinal),
            "静态图像文件下 AverageCount>1 未锁定为单次执行。");
        _program.AverageCount = 1;
        NextCycle();

        // 5c. Live Multi-Protocol Industrial Comm + Virtual Camera Triggers (TCP M0,CAM + Modbus HR0=3/FC16 + HTTP captureCamera:true + Console)
        const int simTcpPort = 18510;
        const int simModbusPort = 15030;
        const int simHttpPort = 18590;
        CommService.UpdateSettings(new CommunicationSettings
        {
            BindAddress = "127.0.0.1",
            AutoStart = false,
            TcpEnabled = true, TcpPort = simTcpPort,
            ModbusEnabled = true, ModbusPort = simModbusPort, ModbusUnitId = 1,
            HttpEnabled = true, HttpPort = simHttpPort,
            ProgramSlots = [new ProgramSlotMapping { SlotNumber = 1, Label = "SimPlate", ProgramPath = simProdProg }]
        }, restartIfRunning: false);

        var (commOk, commErrs) = CommService.Start();
        Require(commOk && CommService.TcpRunning && CommService.ModbusRunning && CommService.HttpRunning,
            "全仿真工业通信服务启动失败：" + string.Join("; ", commErrs));

        string tcpCamReply1, tcpCamReply2, tcpResetReply, consoleCamReply;
        float modbusCamFloat;
        bool modbusDoneCleared;
        int httpCamItems;
        long httpSavedPngBytes;
        try
        {
            // Place workpiece at a realistic slight offset + rotation on the virtual stage!
            await Hardware.Stage.MoveAbsoluteAsync(xMm: 2.0, yMm: -1.5, zMm: 25.0, thetaDeg: 6.0);

            // TCP: HELP / OP / M0,CAM (x2 to prove anti-corruption) / ST / RST
            using (var tcp = new TcpClient())
            {
                await tcp.ConnectAsync("127.0.0.1", simTcpPort);
                using var stream = tcp.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, leaveOpen: true);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
                async Task<string> Cmd(string c) { await writer.WriteLineAsync(c); return (await reader.ReadLineAsync()) ?? ""; }

                var helpReply = await Cmd("HELP");
                Require(helpReply.Contains("M0", StringComparison.Ordinal) && helpReply.Contains("RST", StringComparison.Ordinal), "TCP HELP 响应异常：" + helpReply);
                var opReply = await Cmd("OP,SIM-BOT");
                Require(opReply.StartsWith("OP,OK,", StringComparison.Ordinal), "TCP OP 设置失败：" + opReply);
                tcpCamReply1 = await Cmd("M0,CAM");
                Require(tcpCamReply1.StartsWith("M0,OK,", StringComparison.Ordinal), "TCP M0,CAM 相机抓拍测量失败：" + tcpCamReply1);
                tcpCamReply2 = await Cmd("M0,CAM");
                Require(tcpCamReply2.StartsWith("M0,OK,", StringComparison.Ordinal), "TCP M0,CAM 第二次连拍失败（可能底图漂移）：" + tcpCamReply2);
                tcpResetReply = await Cmd("RST");
                Require(tcpResetReply == "RST,OK", "TCP RST 清零计数器失败：" + tcpResetReply);
                var stAfterReset = await Cmd("ST");
                Require(stAfterReset.Contains(",0,0,", StringComparison.Ordinal), "TCP RST 后 ST 计数未归零：" + stAfterReset);
            }

            // Modbus-TCP: FC06 HR0=3 (Camera+Measure) + FC16 Clear Done + FC16 Load Slot 1
            using (var mb = new TcpClient())
            {
                await mb.ConnectAsync("127.0.0.1", simModbusPort);
                using var mbStream = mb.GetStream();
                ushort tx = 1;
                async Task<byte[]> TxPdu(byte[] pdu)
                {
                    var req = new byte[7 + pdu.Length];
                    BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(0, 2), tx++);
                    BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(2, 2), 0);
                    BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(4, 2), (ushort)(pdu.Length + 1));
                    req[6] = 1;
                    Buffer.BlockCopy(pdu, 0, req, 7, pdu.Length);
                    await mbStream.WriteAsync(req);
                    var hdr = new byte[7];
                    await ReadExactAsync(mbStream, hdr, 7);
                    var len = BinaryPrimitives.ReadUInt16BigEndian(hdr.AsSpan(4, 2));
                    var resp = new byte[len - 1];
                    await ReadExactAsync(mbStream, resp, resp.Length);
                    Require((resp[0] & 0x80) == 0, $"Modbus 异常响应 FC=0x{resp[0]:X2} Ex=0x{resp[1]:X2}");
                    return resp;
                }
                async Task<ushort[]> ReadIr(ushort start, ushort qty)
                {
                    var pdu = new byte[5]; pdu[0] = 0x04;
                    BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(1, 2), start);
                    BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(3, 2), qty);
                    var resp = await TxPdu(pdu);
                    var arr = new ushort[qty];
                    for (var i = 0; i < qty; i++) arr[i] = BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(2 + i * 2, 2));
                    return arr;
                }

                var irBefore = await ReadIr(0, 9);
                var seqBefore = irBefore[2];

                // FC06 HR0 = 3 (Capture Camera + Measure!)
                var wCam = new byte[5]; wCam[0] = 0x06;
                BinaryPrimitives.WriteUInt16BigEndian(wCam.AsSpan(1, 2), 0);
                BinaryPrimitives.WriteUInt16BigEndian(wCam.AsSpan(3, 2), 3);
                await TxPdu(wCam);

                ushort[] irAfter = irBefore;
                for (var k = 0; k < 45; k++)
                {
                    await Task.Delay(80);
                    irAfter = await ReadIr(0, 9);
                    if (irAfter[2] > seqBefore && (irAfter[0] & 0x0002) == 0) break;
                }
                Require(irAfter[2] > seqBefore && irAfter[1] == 1 && (irAfter[0] & 0x0004) != 0,
                    $"Modbus HR0=3 相机触发测量未成功：seq {seqBefore}->{irAfter[2]}, verdict={irAfter[1]}, status=0x{irAfter[0]:X4}");
                var fRegs = await ReadIr(10, 2);
                modbusCamFloat = BitConverter.UInt32BitsToSingle(((uint)fRegs[0] << 16) | fRegs[1]);
                Require(float.IsFinite(modbusCamFloat) && Math.Abs(modbusCamFloat - baseDia) < 3.0,
                    $"Modbus HR0=3 相机触发解码首项直径偏差过大：{modbusCamFloat} (base {baseDia:0.##})");

                // FC16 Write Multiple HR[0..2] = {0, 1, 1} -> Clear Done flag
                var fc16Ack = new byte[6 + 6];
                fc16Ack[0] = 0x10;
                BinaryPrimitives.WriteUInt16BigEndian(fc16Ack.AsSpan(1, 2), 0);
                BinaryPrimitives.WriteUInt16BigEndian(fc16Ack.AsSpan(3, 2), 3);
                fc16Ack[5] = 6;
                BinaryPrimitives.WriteUInt16BigEndian(fc16Ack.AsSpan(6, 2), 0);
                BinaryPrimitives.WriteUInt16BigEndian(fc16Ack.AsSpan(8, 2), 1);
                BinaryPrimitives.WriteUInt16BigEndian(fc16Ack.AsSpan(10, 2), 1);
                await TxPdu(fc16Ack);
                var irCleared = await ReadIr(0, 4);
                modbusDoneCleared = (irCleared[0] & 0x0004) == 0;
                Require(modbusDoneCleared, $"Modbus FC16 写 HR2=1 未清除 Done 标志：status=0x{irCleared[0]:X4}");

                // FC16 Write Multiple HR[0..1] = {2, 1} -> Load Slot 1
                var fc16Load = new byte[6 + 4];
                fc16Load[0] = 0x10;
                BinaryPrimitives.WriteUInt16BigEndian(fc16Load.AsSpan(1, 2), 0);
                BinaryPrimitives.WriteUInt16BigEndian(fc16Load.AsSpan(3, 2), 2);
                fc16Load[5] = 4;
                BinaryPrimitives.WriteUInt16BigEndian(fc16Load.AsSpan(6, 2), 2);
                BinaryPrimitives.WriteUInt16BigEndian(fc16Load.AsSpan(8, 2), 1);
                await TxPdu(fc16Load);
                ushort[] irLoaded = irCleared;
                for (var k = 0; k < 35; k++)
                {
                    await Task.Delay(80);
                    irLoaded = await ReadIr(0, 9);
                    if ((irLoaded[0] & 0x0002) == 0 && (irLoaded[0] & 0x0004) != 0) break;
                }
                Require(irLoaded[3] == 1 && irLoaded[8] == 0, $"Modbus FC16 切槽位 1 失败：activeSlot={irLoaded[3]}, err={irLoaded[8]}");
            }

            // HTTP REST: /api/programs, /api/program, /api/measure (captureCamera:true), /api/result/save-image, /api/counters/reset
            var httpOutPng = Path.Combine(root, "sim-http-saved-annotated.png");
            using (var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{simHttpPort}") })
            {
                var progsJson = await http.GetStringAsync("/api/programs");
                using (var pd = JsonDocument.Parse(progsJson))
                    Require(pd.RootElement.GetProperty("ok").GetBoolean() && pd.RootElement.GetProperty("slots").GetArrayLength() >= 1, "HTTP /api/programs 返回异常。");

                var swResp = await http.PostAsync("/api/program", new StringContent("{\"slot\":1}", Encoding.UTF8, "application/json"));
                Require(swResp.IsSuccessStatusCode, "HTTP POST /api/program 切槽位失败。");

                var camResp = await http.PostAsync("/api/measure", new StringContent("{\"captureCamera\":true}", Encoding.UTF8, "application/json"));
                var camBody = await camResp.Content.ReadAsStringAsync();
                Require(camResp.IsSuccessStatusCode, "HTTP POST /api/measure (captureCamera:true) 失败：" + camBody);
                using (var cd = JsonDocument.Parse(camBody))
                {
                    Require(cd.RootElement.GetProperty("verdict").GetString() == "OK" && cd.RootElement.GetProperty("located").GetBoolean(),
                        "HTTP 相机触发测量未判 OK 或未定位：" + camBody);
                    httpCamItems = cd.RootElement.GetProperty("itemCount").GetInt32();
                }

                var saveResp = await http.PostAsync("/api/result/save-image",
                    new StringContent(JsonSerializer.Serialize(new { path = httpOutPng }), Encoding.UTF8, "application/json"));
                Require(saveResp.IsSuccessStatusCode && File.Exists(httpOutPng) && new FileInfo(httpOutPng).Length > 4096,
                    "HTTP POST /api/result/save-image 保存标注图失败。");
                httpSavedPngBytes = new FileInfo(httpOutPng).Length;

                var rstResp = await http.PostAsync("/api/counters/reset", new StringContent("{}", Encoding.UTF8, "application/json"));
                Require(rstResp.IsSuccessStatusCode, "HTTP POST /api/counters/reset 失败。");
                var stResetJson = await http.GetStringAsync("/api/status");
                using (var sd = JsonDocument.Parse(stResetJson))
                    Require(sd.RootElement.GetProperty("okCount").GetInt32() == 0 && sd.RootElement.GetProperty("ngCount").GetInt32() == 0,
                        "HTTP /api/counters/reset 后计数未归零。");
            }

            // Built-in local console simulator
            consoleCamReply = await CommService.ExecuteLocalAsciiCommandAsync("M0,CAM");
            Require(consoleCamReply.StartsWith("M0,OK,", StringComparison.Ordinal), "内置通信控制台本地 M0,CAM 仿真失败：" + consoleCamReply);
        }
        finally
        {
            CommService.Stop();
            await Hardware.Stage.HomeAllAsync();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }

        // =========================================================================
        // 6. Advanced Setup/Production Tools Simulation:
        //    MeasurementDiagnosticWindow (5x jittered virtual camera repeatability),
        //    ArrayCopyWindow (Linear/Polar/Mirror), AnnotationEditorWindow + Persistence,
        //    Display Overlays, SearchProgramByCurrentImage, and ja-JP Live UI & Reports
        // =========================================================================
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        FeedSimulatorFromFile(refImg);

        // 6a. 5x Repeatability Diagnostics over simulated jittered camera captures
        var jitterPoses = new (double X, double Y, double Theta, string Tag)[]
        {
            (0.0, 0.0, 0.0, "基准位(0,0,0°)"),
            (1.0, 0.0, 2.0, "微偏#1(+1mm,+2°)"),
            (-1.0, 1.0, -2.0, "微偏#2(-1mm,-2°)"),
            (0.5, -1.0, 1.5, "微偏#3(+0.5mm,+1.5°)"),
            (-0.5, -0.5, -1.0, "微偏#4(-0.5mm,-1°)")
        };
        var jitterBatch = new List<(string Path, string Label)>();
        for (var idx = 0; idx < jitterPoses.Length; idx++)
        {
            var p = jitterPoses[idx];
            await Hardware.Stage.MoveAbsoluteAsync(xMm: p.X, yMm: p.Y, zMm: 25.0, thetaDeg: p.Theta);
            var f = await Hardware.Camera.GrabSingleFrameAsync();
            var fp = SaveFramePng(f, Path.Combine(root, $"sim-diag-run-{idx + 1}.png"));
            jitterBatch.Add((fp, p.Tag));
        }
        await Hardware.Stage.HomeAllAsync();

        var diagWin = new MeasurementDiagnosticWindow(_program, (img, _) => _engine.RunAsync(_program, img), jitterBatch[0].Path) { Owner = this };
        App.PrepareHiddenVerification(diagWin);
        diagWin.Show();
        await diagWin.RunBatchForVerificationAsync(jitterBatch);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var diagSamples = diagWin.SampleCountForVerification;
        var diagSummaries = diagWin.SummariesForVerification;
        Require(diagSamples == 5 && diagSummaries.Count >= 4 && diagSummaries.All(s => s.ValidRuns == 5),
            $"测量状态诊断 5 次仿真重复性运行异常：samples={diagSamples}, items={diagSummaries.Count}");
        await App.ExportVisual(diagWin, Path.Combine(root, "sim-measurement-diagnostic.png"));
        var diagCsvPath = Path.Combine(root, "sim-diagnostic-report.csv");
        diagWin.ExportCsvForVerification(diagCsvPath);
        Require(File.Exists(diagCsvPath) && File.ReadAllText(diagCsvPath).Contains("稳定性等级", StringComparison.Ordinal),
            "测量状态诊断 CSV 导出内容缺失。");
        diagWin.Close();

        // 6b. ArrayCopyWindow (Linear + Polar + Mirror)
        var copyCircle = _program.Items.First(i => i.Kind == MeasurementKind.Circle);
        var arrWin = new ArrayCopyWindow(_program, [copyCircle.Id], 1280, 960, 0) { Owner = this };
        App.PrepareHiddenVerification(arrWin);
        arrWin.Show();
        var linCopies = arrWin.PreviewTabForVerification(0); // default 3x2 -> 5 copies
        var polCopies = arrWin.PreviewTabForVerification(1); // default 5 polar copies
        await App.ExportVisual(arrWin, Path.Combine(root, "sim-array-copy.png"));
        var mirCopies = arrWin.PreviewTabForVerification(2); // 1 mirror copy
        arrWin.Close();
        Require(linCopies.Count == 5 && polCopies.Count == 5 && mirCopies.Count == 1,
            $"阵列复制三模式生成数量异常：Linear={linCopies.Count}, Polar={polCopies.Count}, Mirror={mirCopies.Count}");

        // 6c. AnnotationEditorWindow + Canvas Render + .fmprog Save/Reopen Persistence
        var annWin = new AnnotationEditorWindow(_program, 1280, 960) { Owner = this };
        App.PrepareHiddenVerification(annWin);
        annWin.Show();
        var annCount = annWin.AddNoteAndMarkerForVerification("仿真验证：关键孔径控制区", "基准倒角定位点");
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await App.ExportVisual(annWin, Path.Combine(root, "sim-annotation-editor.png"));
        annWin.Close();
        Require(annCount == 2 && _program.Annotations.Count == 2, $"批注编辑器新增批注数量异常：{annCount}");
        RefreshOverlays();
        await App.ExportVisual(this, Path.Combine(root, "sim-canvas-with-annotations.png"));
        var annProgPath = Path.Combine(root, "sim-annotated.fmprog");
        await SaveProgramAt(annProgPath);
        await OpenProgramForMode(annProgPath);
        Require(_program.Annotations.Count == 2, "画布文字批注与图形标记保存重开丢失。");

        // 6d. Display Overlays (Magnifier / Grid / SaturatedPixels / PositioningGuide)
        MenuShowMagnifier.IsChecked = true; ToggleMagnifierMenu_Click(MenuShowMagnifier, new RoutedEventArgs());
        MenuShowGrid.IsChecked = true; ToggleGrid_Click(MenuShowGrid, new RoutedEventArgs());
        MenuShowSaturated.IsChecked = true; ToggleSaturated_Click(MenuShowSaturated, new RoutedEventArgs());
        MenuShowGuide.IsChecked = true; TogglePositioningGuide_Click(MenuShowGuide, new RoutedEventArgs());
        Require(CanvasView.MagnifierEnabled && CanvasView.ShowGrid && CanvasView.ShowSaturatedPixels && CanvasView.ShowPositioningGuide,
            "画布显示辅助叠加层开关未同步生效。");
        await App.ExportVisual(this, Path.Combine(root, "sim-display-overlays.png"));
        MenuShowMagnifier.IsChecked = false; ToggleMagnifierMenu_Click(MenuShowMagnifier, new RoutedEventArgs());
        MenuShowGrid.IsChecked = false; ToggleGrid_Click(MenuShowGrid, new RoutedEventArgs());
        MenuShowSaturated.IsChecked = false; ToggleSaturated_Click(MenuShowSaturated, new RoutedEventArgs());
        MenuShowGuide.IsChecked = false; TogglePositioningGuide_Click(MenuShowGuide, new RoutedEventArgs());

        // 6e. Search Saved Program by Current Workpiece Image
        var matchedByImage = await SearchProgramByCurrentImageAsync();
        Require(!string.IsNullOrWhiteSpace(matchedByImage) && File.Exists(matchedByImage),
            "按当前工件图像自动检索本地程序库未命中匹配程序。");

        // 6f. Live Japanese (ja-JP) UI & HTML/Excel Report Simulation
        var prevLang = UiStrings.CurrentLanguage;
        string jaRunLabel, jaHomeLabel, jaItemHeader;
        try
        {
            await RunCycle();
            UiStrings.CurrentLanguage = "ja-JP";
            ApplyThemeAndLanguage();
            menu.RefreshThemeAndLanguage();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            jaRunLabel = RunButton.Content?.ToString() ?? "";
            jaHomeLabel = HomeSquareLabel.Text;
            jaItemHeader = UiStrings.T("report.col.item");
            Require(!string.IsNullOrWhiteSpace(jaRunLabel) && jaRunLabel == UiStrings.T("btn.measure") &&
                    jaHomeLabel == UiStrings.T("btn.home") && !string.IsNullOrWhiteSpace(jaItemHeader),
                $"日语模式实时界面切换异常：Run={jaRunLabel}, Home={jaHomeLabel}, Col={jaItemHeader}");
            await App.ExportVisual(this, Path.Combine(root, "sim-ja-workbench.png"));

            var jaHtml = SingleMeasurementReport.BuildHtml(_lastRun!, new SingleReportOptions { Language = "ja-JP", Title = "検査レポート" });
            Require(jaHtml.Contains($"<th>{jaItemHeader}</th>", StringComparison.Ordinal) && jaHtml.Contains("lang=\"ja\"", StringComparison.Ordinal),
                "日语 HTML 检验报告表头或语言属性未生效。");
            var jaXlsx = Path.Combine(root, "sim-ja-report.xlsx");
            ExportFormats.WriteXlsxReport(_lastRun!, jaXlsx, new SingleReportOptions { Language = "ja-JP", Title = "検査レポート" });
            using (var jz = ZipFile.OpenRead(jaXlsx))
            {
                using var jsr = new StreamReader(jz.GetEntry("xl/worksheets/sheet1.xml")!.Open());
                Require(jsr.ReadToEnd().Contains($"<t>{jaItemHeader}</t>", StringComparison.Ordinal), "日语 Excel 报告未写入日语表头。");
            }
        }
        finally
        {
            UiStrings.CurrentLanguage = prevLang;
            ApplyThemeAndLanguage();
            menu.RefreshThemeAndLanguage();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }

        // =========================================================================
        // 7. DXF-to-XLD SHAPE MODEL TEMPLATE MATCHING, AUTO-ALIGN & OFFLINE CAD
        // =========================================================================
        var repImg = Path.Combine(sampleDir, "real-repositioned.png");
        Require(File.Exists(repImg), "缺少 real-repositioned.png 旋转测试样本。");

        // 7a. Synthesize CAD DXF (in mm @ 10 px/mm, standard CAD Y-up) matching local-fixtures/plate-ref geometry
        var dxfPath = Path.Combine(root, "local-plate-cad.dxf");
        DxfImporter.WriteSampleDxf(dxfPath,
        [
            ("circle", 52.3, -59.6, 0, 0, 5.35),
            ("circle", 27.4, -35.5, 0, 0, 5.33),
            ("line", 18.0, -15.3, 109.0, -13.8, 0),
            ("line", 18.0, -72.2, 110.0, -70.4, 0)
        ]);

        // Start a brand-new Setup program on reference.png (NO photo template!)
        SetMode(false);
        New_Click(this, new RoutedEventArgs());
        await LoadImage(refImg);
        Require(!_program.Template.Enabled, "新建程序初始不应存在定位模板。");

        // 7b. Open CadImportWindow with intentionally WRONG scale (-8%), offset (+120/-80), and angle (+22°),
        // then run one-click native XLD Auto-Align against reference.png!
        var cwImgW = CanvasView.ImageSource!.PixelWidth;
        var cwImgH = CanvasView.ImageSource!.PixelHeight;
        var cadWin = new CadImportWindow(
            new CadOverlaySettings(), CanvasView.ImageSource, cwImgW, cwImgH,
            _program.Items, _program.Calibration, _engine, _setupImagePath, defaultTrainTemplate: true)
        { Owner = this };
        cadWin.Show();
        cadWin.ConfigureForVerification(dxfPath, scale: 9.2, offsetX: 120, offsetY: -80, flipY: true, convertToItems: true, trainTemplate: true, rotationDeg: 22.0);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var alignRes = await cadWin.AutoAlignAsync(allowScaleSearchOverride: true);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

        var alignedCircleA = DxfImporter.TransformPoint(52.3, -59.6, alignRes.AlignedSettings);
        var alignErrPx = double.Hypot(alignedCircleA.X - 523.0, alignedCircleA.Y - 596.0);
        Require(alignRes.Score >= 0.70, $"DXF 一键自动匹配对齐相似度过低：{alignRes.Score:P1}");
        Require(Math.Abs(alignRes.AlignedSettings.Scale - 10.0) <= 0.35, $"DXF 自动对齐比例误差过大：{alignRes.AlignedSettings.Scale:0.###} (期望 ~10.0)");
        Require(alignErrPx <= 3.5, $"DXF 自动对齐圆心偏差过大：{alignErrPx:0.00} px");
        await App.ExportVisual(cadWin, Path.Combine(root, "sim-cad-auto-align.png"));

        cadWin.ApplyAndValidate();
        var cadAppliedSettings = cadWin.Settings;
        var cadGeneratedItems = cadWin.GeneratedItems;
        var cadTrainRequested = cadWin.TrainTemplateRequested;
        cadWin.Close();

        Require(cadTrainRequested && cadGeneratedItems.Count >= 4, $"CAD 应用参数异常：Train={cadTrainRequested}, Generated={cadGeneratedItems.Count}");
        await ApplyCadImportResultAsync(cadAppliedSettings, cadGeneratedItems, cadTrainRequested, cwImgW, cwImgH);

        Require(_program.Template.Enabled && _program.Template.SourceKind == "dxf" && File.Exists(_program.Template.ModelPath),
            "DXF 轮廓模板未成功注册到当前程序。");
        Require(TemplateState.Text.Contains("DXF", StringComparison.Ordinal),
            $"主界面模板状态徽章未显示 DXF 模板标识：{TemplateState.Text}");

        // 7c. Measure REAL reference.png AND REAL -26° repositioned photograph using ONLY the pure-DXF .qgsm template!
        Require(_program.Template.ModelPath.EndsWith(".qgsm", StringComparison.OrdinalIgnoreCase),
            $"DXF 模板资产应为 .qgsm：{_program.Template.ModelPath}");
        var dxfRefRun = await _engine.RunAsync(_program, refImg);
        Require(dxfRefRun.Located && dxfRefRun.LocationScore >= 0.70 && dxfRefRun.Verdict == "OK",
            $"纯 DXF 模板测参考图失败：Located={dxfRefRun.Located}, Score={dxfRefRun.LocationScore:P1}, Verdict={dxfRefRun.Verdict}, Msg={dxfRefRun.Message}");

        await LoadImage(repImg);
        await RunCycle();
        var dxfRepRun = _lastRun!;
        Require(dxfRepRun.Located && dxfRepRun.LocationScore >= 0.70 && dxfRepRun.Verdict == "OK",
            $"纯 DXF 模板测真实旋转件(-26°)失败：Located={dxfRepRun.Located}, Score={dxfRepRun.LocationScore:P1}, Verdict={dxfRepRun.Verdict}, Msg={dxfRepRun.Message}");
        Require(Math.Abs(dxfRepRun.AngleDegrees - (-26.0)) <= 2.0,
            $"纯 DXF 模板测真实旋转件角度异常：{dxfRepRun.AngleDegrees:0.00}° (期望 ~-26°)");

        // Verify live pose-following cyan CAD overlay rotated onto the -26° workpiece!
        var posedCadCircle = CanvasView.CadShapes.FirstOrDefault(s => s.Kind == "circle");
        var posedCadErrPx = posedCadCircle is not null ? double.Hypot(posedCadCircle.X1 - 501.49, posedCadCircle.Y1 - 581.25) : 999.0;
        Require(posedCadErrPx <= 4.0,
            $"实测后青色 CAD 叠加线框未随工件姿态旋转跟随：圆心偏差 {posedCadErrPx:0.00} px (实际 ({posedCadCircle?.X1:0.0},{posedCadCircle?.Y1:0.0}))");
        await App.ExportVisual(this, Path.Combine(root, "sim-dxf-xld-repositioned.png"));

        // 7d. Live VirtualCamera + VirtualStage shifted/rotated frame measured with pure-DXF template!
        FeedSimulatorFromFile(refImg);
        await Hardware.Stage.MoveAbsoluteAsync(xMm: 3.0, yMm: -2.0, zMm: 25.0, thetaDeg: 15.0);
        var dxfCamFrame = await Hardware.GrabSafeAsync();
        var dxfLiveRun = await _engine.RunFrameAsync(_program, dxfCamFrame);
        Require(dxfLiveRun.Located && dxfLiveRun.LocationScore >= 0.65 && dxfLiveRun.Verdict == "OK",
            $"纯 DXF 模板测虚拟相机平移+15°旋转帧失败：Located={dxfLiveRun.Located}, Score={dxfLiveRun.LocationScore:P1}, Verdict={dxfLiveRun.Verdict}");
        Require(Math.Abs(Math.Abs(dxfLiveRun.AngleDegrees) - 15.0) <= 3.5,
            $"纯 DXF 模板测虚拟相机 15° 旋转帧角度异常：{dxfLiveRun.AngleDegrees:0.00}°");
        await Hardware.Stage.MoveAbsoluteAsync(xMm: 0.0, yMm: 0.0, zMm: 25.0, thetaDeg: 0.0);

        // 7e. Save & reopen .fmprog with DXF template + verify Pure Offline CAD Programming (ZERO reference image!)
        var dxfProgFile = Path.Combine(root, "dxf-template-roundtrip.fmprog");
        await _engine.SaveProgramAsync(_program, dxfProgFile);
        await OpenProgramForMode(dxfProgFile);
        Require(_program.Template.Enabled && _program.Template.SourceKind == "dxf" && File.Exists(_program.Template.ModelPath) && File.Exists(_program.CadOverlay.DxfPath),
            "DXF 模板程序保存重开后资产或 SourceKind 丢失。");
        var reopenedRepRun = await _engine.RunAsync(_program, repImg);
        Require(reopenedRepRun.Located && reopenedRepRun.Verdict == "OK",
            $"重开 DXF 模板程序后测旋转件失败：{reopenedRepRun.Verdict} / {reopenedRepRun.Message}");

        // Pure Offline CAD Mode: train directly from DXF with NO reference photograph (ReferenceImagePath = "")
        var offlineProg = new MeasurementProgram { Name = "纯离线CAD程序" };
        var offlineCad = new CadOverlaySettings { Enabled = true, Visible = true, DxfPath = dxfPath, Scale = 10.0, OffsetX = 0, OffsetY = 0, RotationDegrees = 0, FlipY = true };
        offlineProg.Items.AddRange(DxfImporter.GenerateMeasurementItems(DxfImporter.Parse(dxfPath), offlineCad, 1280, 960, "CAD离线图层"));
        var offlineTrain = await _engine.TrainTemplateFromDxfAsync(offlineProg, dxfPath, offlineCad, optionalReferenceImagePath: null);
        Require(string.IsNullOrEmpty(offlineProg.ReferenceImagePath) && offlineProg.Template.Enabled && offlineProg.Template.SourceKind == "dxf",
            "纯离线 CAD 建模状态异常。");
        var offlineRealRun = await _engine.RunAsync(offlineProg, repImg);
        Require(offlineRealRun.Located && offlineRealRun.LocationScore >= 0.70 && offlineRealRun.Verdict == "OK",
            $"纯离线 CAD 模板（零照片训练）直接测真实旋转件失败：Located={offlineRealRun.Located}, Score={offlineRealRun.LocationScore:P1}, Verdict={offlineRealRun.Verdict}");

        // 7f. Native ReadContoursXldDxf fallback test on an ELLIPSE DXF entity
        var ellipseDxfPath = Path.Combine(root, "native-ellipse.dxf");
        File.WriteAllText(ellipseDxfPath,
            "0\nSECTION\n2\nENTITIES\n0\nELLIPSE\n8\n0\n10\n50.0\n20\n-40.0\n30\n0.0\n11\n20.0\n21\n0.0\n31\n0.0\n40\n0.6\n41\n0.0\n42\n6.2831853\n0\nENDSEC\n0\nEOF\n",
            new UTF8Encoding(false));
        var ellipseDoc = await _engine.LoadDxfDocumentAsync(ellipseDxfPath);
        Require(ellipseDoc.Entities.Count >= 1, "底层 ReadContoursXldDxf 椭圆 DXF 回退读取失败。");

        // 7g. IM-H3C Engineering DXF: Layer Filtering (exclude TITLEBLOCK/CENTER/DIM) + DIMENSION/TEXT/MTEXT Tolerance Parsing + Auto-Align + Distance Generation
        var engDxfPath = Path.Combine(sampleDir, "engineering-drawing.dxf");
        Require(File.Exists(engDxfPath), "缺少 bundled 工程图样例 engineering-drawing.dxf。");
        SetMode(false);
        New_Click(this, new RoutedEventArgs());
        await LoadImage(refImg);
        var cal10PxPerMm = new CalibrationSettings
        {
            Method = "projective",
            Unit = "mm",
            ImageWidth = cwImgW,
            ImageHeight = cwImgH,
            ProjectiveMatrix = [0.1, 0, 0, 0, 0.1, 0, 0, 0, 1]
        };
        var engCadWin = new CadImportWindow(
            new CadOverlaySettings(), CanvasView.ImageSource, cwImgW, cwImgH,
            _program.Items, cal10PxPerMm, _engine, _setupImagePath, defaultTrainTemplate: true)
        { Owner = this };
        engCadWin.Show();
        await engCadWin.LoadDxfAsync(engDxfPath, autoFit: true);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

        Require(engCadWin.IsStandaloneDxfView, "有照片时新载入未对齐 DXF 应默认先进入独立 DXF 视图，避免未匹配线框叠加在原图上。");
        Require(engCadWin.ParsedLayers.Count >= 4, $"工程图 DXF 图层识别不足：{engCadWin.ParsedLayers.Count}");
        Require(engCadWin.ParsedAnnotations.Count >= 6, $"工程图 DXF 标注/文字识别不足：{engCadWin.ParsedAnnotations.Count}");
        var diaSymAnno = engCadWin.ParsedAnnotations.FirstOrDefault(a => a.FeatureHint == "diameter" && a.Nominal is > 10.69 and < 10.72);
        var diaAsymAnno = engCadWin.ParsedAnnotations.FirstOrDefault(a => a.FeatureHint == "diameter" && a.Nominal is > 10.64 and < 10.68);
        var distAnno = engCadWin.ParsedAnnotations.FirstOrDefault(a => a.FeatureHint == "linear" && a.Nominal is > 34.50 and < 34.70);
        var genTolAnno = engCadWin.ParsedAnnotations.FirstOrDefault(a => a.FeatureHint == "general_tol");
        Require(diaSymAnno is { LowerTolerance: -0.10, UpperTolerance: 0.10 }, $"对称直径公差解析异常：{diaSymAnno?.CleanText}");
        Require(diaAsymAnno is { LowerTolerance: -0.02, UpperTolerance: 0.05 }, $"非对称堆叠公差解析异常：{diaAsymAnno?.CleanText}");
        Require(distAnno is { LowerTolerance: -0.15, UpperTolerance: 0.15 }, $"线性孔距公差解析异常：{distAnno?.CleanText}");
        Require(genTolAnno is { LowerTolerance: -0.20, UpperTolerance: 0.20 }, $"未注一般公差解析异常：{genTolAnno?.CleanText}");

        // Auto-Align MUST succeed cleanly because TITLEBLOCK/CENTER/DIM were auto-excluded!
        var engAlign = await engCadWin.AutoAlignAsync(allowScaleSearchOverride: true);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Require(!engCadWin.IsStandaloneDxfView, "执行自动匹配对齐成功后应自动切换至原图叠合视图展示匹配结果。");
        Require(engAlign.Score >= 0.70, $"带图框工程图过滤后自动对齐失败：Score={engAlign.Score:P1}");
        Require(engAlign.AlignedSettings.ExcludedLayers.Any(l => l.Equals("TITLEBLOCK", StringComparison.OrdinalIgnoreCase)) &&
                engAlign.AlignedSettings.ExcludedLayers.Any(l => l.Equals("CENTER", StringComparison.OrdinalIgnoreCase)),
            "工程图过滤状态未正确保留 TITLEBLOCK/CENTER 屏蔽层。");
        await App.ExportVisual(engCadWin, Path.Combine(root, "sim-cad-imh3c-import.png"));

        // Verify converted items inherit exact DXF tolerances + auto-generated center-to-center Distance item!
        var engGenerated = DxfImporter.GenerateMeasurementItems(
            DxfImporter.Parse(engDxfPath), engAlign.AlignedSettings, cwImgW, cwImgH, "CAD导入图层", calibration: cal10PxPerMm);
        var genCircleA = engGenerated.FirstOrDefault(i => i.Kind == MeasurementKind.Circle && Math.Abs(i.Nominal - 10.70) < 0.015);
        var genCircleB = engGenerated.FirstOrDefault(i => i.Kind == MeasurementKind.Circle && Math.Abs(i.Nominal - 10.66) < 0.015);
        var genPitch = engGenerated.FirstOrDefault(i => i.Kind == MeasurementKind.Distance);
        Require(genCircleA is not null && Math.Abs(genCircleA.LowerTolerance - (-0.10)) < 1e-4 && Math.Abs(genCircleA.UpperTolerance - 0.10) < 1e-4,
            $"生成圆 A 未继承 DXF ±0.10 公差：{genCircleA?.Name} [{genCircleA?.LowerTolerance}, {genCircleA?.UpperTolerance}]");
        Require(genCircleB is not null && Math.Abs(genCircleB.LowerTolerance - (-0.02)) < 1e-4 && Math.Abs(genCircleB.UpperTolerance - 0.05) < 1e-4,
            $"生成圆 B 未继承 DXF +0.05/-0.02 堆叠公差：{genCircleB?.Name} [{genCircleB?.LowerTolerance}, {genCircleB?.UpperTolerance}]");
        Require(genPitch is not null && Math.Abs(genPitch.Nominal - 34.58) < 0.15 && Math.Abs(genPitch.UpperTolerance - 0.15) < 1e-4,
            $"未由线性 DIMENSION 自动生成两孔间距及 ±0.15 公差：{genPitch?.Name} nom={genPitch?.Nominal}");
        engCadWin.Close();

        // 7h. Standalone DXF & Standalone Template Views (with & without photo) + Matched-Only Photo Overlay Rules
        SetMode(false);
        New_Click(this, new RoutedEventArgs()); // Pure empty program: NO photo loaded!
        var offlineCadWin = new CadImportWindow(
            new CadOverlaySettings(), referenceImage: null, 1280, 960,
            [], cal10PxPerMm, _engine, referenceImagePath: null, defaultTrainTemplate: true, initialDxfPath: engDxfPath)
        { Owner = this };
        offlineCadWin.Show();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Require(offlineCadWin.PreviewCadShapeCount >= 4 && offlineCadWin.IsStandaloneDxfView,
            $"无照片离线模式下 CadImportWindow 未独立渲染 DXF 线框（PreviewCadShapeCount={offlineCadWin.PreviewCadShapeCount}）。");
        await App.ExportVisual(offlineCadWin, Path.Combine(root, "sim-cad-offline-preview.png"));
        offlineCadWin.ApplyAndValidate();
        var offlineSettings = offlineCadWin.Settings;
        var offlineTrainReq = offlineCadWin.TrainTemplateRequested;
        offlineCadWin.Close();

        // Applying DXF with NO photo must NOT fabricate a fake photo; must open standalone DXF & Template views!
        await ApplyCadImportResultAsync(offlineSettings, [], trainTemplate: offlineTrainReq, 1280, 960);
        await Task.Delay(120);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Require(string.IsNullOrEmpty(_setupImagePath) && CurrentStageViewMode == StageViewMode.Dxf && StandaloneDxfCanvas.CadShapes.Count >= 4,
            $"无照片导入 DXF 后应停留在独立 DXF 视图且不伪造参考照片（Img={_setupImagePath}, Mode={CurrentStageViewMode}, Shapes={StandaloneDxfCanvas.CadShapes.Count}）。");
        await App.ExportVisual(this, Path.Combine(root, "sim-main-standalone-dxf.png"));

        SetStageViewMode(StageViewMode.Template, syncInspector: true);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Require(CurrentStageViewMode == StageViewMode.Template && SelectedTemplatePane.Visibility == Visibility.Visible && TemplateStageHost.Visibility == Visibility.Visible,
            "无照片状态下切换至独立「定位模板」视图应同时显示模板主视图与右侧模板详情。");
        await App.ExportVisual(this, Path.Combine(root, "sim-main-standalone-template.png"));

        // Now test WITH a photo: apply aligned DXF on reference.png, verify card & inspector, then load rotated photo!
        SetMode(false);
        New_Click(this, new RoutedEventArgs());
        await LoadImage(refImg);
        await ApplyCadImportResultAsync(engAlign.AlignedSettings, engGenerated, trainTemplate: true, cwImgW, cwImgH);
        await Task.Delay(120);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        CloseSelectedPane_Click(this, new RoutedEventArgs());
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Require(TemplateInfoCard.Visibility == Visibility.Visible && TemplateCadStrip.Visibility == Visibility.Visible,
            "测量设定模式未显示独立的定位模板信息卡片或 DXF 叠加控制条。");
        await App.ExportVisual(this, Path.Combine(root, "sim-main-template-card.png"));

        SelectItem("template");
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Require(SelectedTemplatePane.Visibility == Visibility.Visible && SelectedTemplateCadCard.Visibility == Visibility.Visible && CanvasView.SelectedId == "template",
            "单击画布「定位模板」后未展开专用定位模板详情面板。");
        await App.ExportVisual(this, Path.Combine(root, "sim-main-template-selected.png"));

        SelectedTemplateShowCadCheck.IsChecked = false;
        TemplateShowCadCheck_Click(SelectedTemplateShowCadCheck, new RoutedEventArgs());
        Require(!_program.CadOverlay.Visible && CanvasView.CadShapes.Count == 0,
            "取消勾选「显示 DXF」后主画面未隐藏 CAD 线框。");
        SelectedTemplateShowCadCheck.IsChecked = true;
        TemplateShowCadCheck_Click(SelectedTemplateShowCadCheck, new RoutedEventArgs());
        Require(_program.CadOverlay.Visible && CanvasView.CadShapes.Count >= 4,
            "重新勾选「显示 DXF」后主画面未恢复显示 CAD 线框。");
        CloseSelectedPane_Click(this, new RoutedEventArgs());
        Require(SelectedTemplatePane.Visibility == Visibility.Collapsed && TemplateInfoCard.Visibility == Visibility.Visible,
            "关闭定位模板详情后未恢复显示常驻模板信息卡片。");

        // Strict "Photo only overlays matched results" check: loading a rotated photo BEFORE matching must show 0 unmatched DXF/template ghosts!
        await LoadImage(repImg);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Require(CurrentStageViewMode == StageViewMode.Photo && CanvasView.CadShapes.Count == 0 && CanvasView.MatchedTemplates.Count == 0,
            $"载入新待测旋转图但尚未匹配前，原图不应叠加未匹配的 DXF 或模板（Cad={CanvasView.CadShapes.Count}, MatchedTpl={CanvasView.MatchedTemplates.Count}）。");

        // After matching (RunCycle), photo must show BOTH matched template contours AND pose-followed DXF wireframe!
        await RunCycle();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Require(_lastRun is { Located: true } && CanvasView.MatchedTemplates.Count == 1 && CanvasView.CadShapes.Count >= 10,
            $"执行匹配后原图未叠加匹配后的模板轮廓与完整 DXF 线框（MatchedTpl={CanvasView.MatchedTemplates.Count}, Cad={CanvasView.CadShapes.Count}）。");
        await App.ExportVisual(this, Path.Combine(root, "sim-photo-matched-overlay.png"));

        // 7i. Complete Stamped-Part Engineering DXF (outer bracket + 2 holes + oval stadium slot) -> Pure-DXF 4-part scene.png match!
        var stampedDir = Path.Combine(AppContext.BaseDirectory, "samples", "stamped-part");
        var stampedDxf = Path.Combine(stampedDir, "engineering-drawing.dxf");
        var stampedRef = Path.Combine(stampedDir, "reference.png");
        var stampedScene = Path.Combine(stampedDir, "scene.png");
        Require(File.Exists(stampedDxf) && File.Exists(stampedRef) && File.Exists(stampedScene), "缺少 stamped-part 完整工程图样例。");
        SetMode(false);
        New_Click(this, new RoutedEventArgs());
        await LoadImage(stampedRef);
        var stInit = new CadOverlaySettings { Enabled = true, Visible = true, DxfPath = stampedDxf, Scale = 5.0, FlipY = true, ExcludedLayers = ["TITLEBLOCK", "CENTER", "DIM"] };
        var stAlign = await _engine.AlignDxfToImageAsync(stampedDxf, stampedRef, stInit, allowScaleSearch: true);
        Require(stAlign.Score >= 0.90, $"冲压件完整工程图 DXF 自动对齐分数过低：{stAlign.Score:0.000}");
        _program.Template.MultiWorkpiece = true;
        _program.Template.MaxWorkpieces = 6;
        _program.Template.MinScore = 0.55;
        await ApplyCadImportResultAsync(stAlign.AlignedSettings, DxfImporter.GenerateMeasurementItems(DxfImporter.Parse(stampedDxf), stAlign.AlignedSettings, 268, 132, "CAD导入图层"), trainTemplate: true, 268, 132);
        SetStageViewMode(StageViewMode.Dxf, syncInspector: false);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await App.ExportVisual(this, Path.Combine(root, "sim-stamped-dxf-standalone.png"));
        await LoadImage(stampedScene);
        await RunCycle();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Require(_lastRun is { Located: true } && _lastRun.Workpieces.Count == 4 && CanvasView.MatchedTemplates.Count == 4,
            $"冲压件完整 DXF 模板未在 4 件实拍图 scene.png 中检出全部 4 件（Workpieces={_lastRun?.Workpieces.Count}, MatchedTpl={CanvasView.MatchedTemplates.Count}）。");
        await App.ExportVisual(this, Path.Combine(root, "sim-stamped-dxf-4part.png"));

        // 7j. instrument Metrology Adapter Layer (ImEdgeCondition / ImToolCatalog / ImVisualPolicy) & Clean Viewport Verification
        foreach (var mk in Enum.GetValues<MeasurementKind>())
        {
            var spec = FlashMeasure.Core.Instrument.ImToolCatalog.Get(mk);
            Require(spec.Kind == mk && !string.IsNullOrWhiteSpace(spec.ManualSection),
                $"ImToolCatalog 缺少工具规格或手册章节：{mk}");
        }
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        var imHelperCircle = new MeasurementItem
        {
            Id = "im-helper-c1", Name = "圆辅助1", Kind = MeasurementKind.Circle,
            HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false,
            Roi = new() { CenterX = 523, CenterY = 596, Radius = 54, SearchWidth = 14 }
        };
        var imCircularity = new MeasurementItem
        {
            Id = "im-circ-1", Name = "真圆度10", Kind = MeasurementKind.Circularity,
            ReferenceA = imHelperCircle.Id, ValueMode = "minimum-zone",
            Nominal = 0, LowerTolerance = 0, UpperTolerance = 2.0,
            EvaluateTolerance = true, EvaluateLowerTolerance = false, EvaluateUpperTolerance = true
        };
        var imHelperLine = new MeasurementItem
        {
            Id = "im-helper-l1", Name = "直线辅助1", Kind = MeasurementKind.Line,
            HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false,
            Roi = new() { X1 = 180, Y1 = 153, X2 = 1090, Y2 = 138, SearchWidth = 12 }
        };
        var imStraightness = new MeasurementItem
        {
            Id = "im-straight-1", Name = "真直度8", Kind = MeasurementKind.Straightness,
            ReferenceA = imHelperLine.Id, ValueMode = "minimum-zone",
            Nominal = 0, LowerTolerance = 0, UpperTolerance = 2.0,
            EvaluateTolerance = true, EvaluateLowerTolerance = false, EvaluateUpperTolerance = true
        };
        _program.Datum.Enabled = false;
        _program.Items.Clear();
        _program.Items.AddRange([imHelperCircle, imCircularity, imHelperLine, imStraightness]);
        RefreshProgram();
        await RunCycle();
        SelectItem("");
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Require(CanvasView.Overlays.Any(o => o.Id == imCircularity.Id && o.Kind == "circularity" && o.SampleSegments is { Count: 2 }),
            "仪器视图适配：真圆度应以独立 circularity 类型绘制且携带内外双公差带。");
        Require(CanvasView.Overlays.Any(o => o.Id == imStraightness.Id && o.Kind == "straightness" && o.SampleSegments is { Count: 2 }),
            "仪器视图适配：真直度应以独立 straightness 类型绘制且携带上下双公差带。");
        Require(!CanvasView.Overlays.Any(o => o.Id == imHelperCircle.Id || o.Id == imHelperLine.Id),
            "仪器视图适配：未选中时自动辅助圆/直线不应在主画布重复叠画。");
        await App.ExportVisual(this, Path.Combine(root, "sim-instrument-circularity-unselected.png"));

        // Selecting Circularity shows distinct amber/cyan MZ tolerance zone rings & MAX/MIN markers while still suppressing duplicate helper circle!
        SelectItem(imCircularity.Id);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Require(!CanvasView.Overlays.Any(o => o.Id == imHelperCircle.Id),
            "仪器视图适配：选中真圆度时不应在其下方重复绘制源辅助圆。");
        await App.ExportVisual(this, Path.Combine(root, "sim-instrument-circularity-selected.png"));

        // Selecting the underlying helper circle (via 调A) immediately reveals it with instrument 5-control edge condition bar!
        SelectItem(imHelperCircle.Id);
        EdgeParamsExpander.IsExpanded = true;
        await ApplySelectedEdgeSensitivityAsync(imHelperCircle, FlashMeasure.Core.Instrument.ImEdgeSensitivity.Low, "低(抗反光)");
        await ApplySelectedEdgeNoiseAsync(imHelperCircle, FlashMeasure.Core.Instrument.ImNoiseRejection.Strong, "强抗毛刺");
        EdgeParamsExpander.IsExpanded = true;
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var imCond = FlashMeasure.Core.Instrument.ImEdgeCondition.FromItem(imHelperCircle);
        Require(CanvasView.Overlays.Any(o => o.Id == imHelperCircle.Id && o.CanEditRoi) &&
                imCond.Sensitivity == FlashMeasure.Core.Instrument.ImEdgeSensitivity.Low &&
                imCond.NoiseRejection == FlashMeasure.Core.Instrument.ImNoiseRejection.Strong,
            $"边缘条件适配异常：Sens={imCond.Sensitivity}, Noise={imCond.NoiseRejection}");
        var imRec = FlashMeasure.Core.Instrument.ImEdgeCondition.RecommendCaliperLayout(imHelperCircle);
        Require(imRec.CaliperCount is >= 24 and <= 96 && imRec.CaliperWidth > 0,
            $"自动卡尺推算异常：Count={imRec.CaliperCount}, Width={imRec.CaliperWidth}");
        await App.ExportVisual(this, Path.Combine(root, "sim-instrument-edge-inspector.png"));

        // Verify notched/spoked circles (thin-spoke + thick-spoke) auto-snap cleanly on both reference and rotated photos
        var snapRefMap = await _engine.ExtractSmartEdgesAsync(refImg);
        var snapRepMap = await _engine.ExtractSmartEdgesAsync(repImg);
        var refSpoke1 = MeasurementEngine.SnapCircle(snapRefMap, 274, 355);
        var refSpoke2 = MeasurementEngine.SnapCircle(snapRefMap, 518, 351);
        var repSpoke1 = MeasurementEngine.SnapCircle(snapRepMap, 383, 256);
        var repSpoke2 = MeasurementEngine.SnapCircle(snapRepMap, 605, 359);
        Require(refSpoke1 is { Radius: > 48 and < 58 } && refSpoke2 is { Radius: > 48 and < 58 } &&
                repSpoke1 is { Radius: > 48 and < 58 } && repSpoke2 is { Radius: > 48 and < 58 },
            "带辐条/缺口特征圆（参考图与旋转图）未能全部自动吸附。");

        // Verify merged continuous open arcs (corner-to-corner, not fragmented halves) & 1-click SnapEdgePoint
        var mergedArc1 = MeasurementEngine.SnapArc(snapRepMap, 1085, 495);
        var mergedArc2 = MeasurementEngine.SnapArc(snapRepMap, 965, 705);
        Require(mergedArc1 is not null && (mergedArc1.EndAngleDegrees - mergedArc1.StartAngleDegrees) >= 125 &&
                mergedArc2 is not null && (mergedArc2.EndAngleDegrees - mergedArc2.StartAngleDegrees) >= 135,
            $"圆弧片段未自动合并为完整圆弧：arc1={mergedArc1?.EndAngleDegrees - mergedArc1?.StartAngleDegrees:F1}°, arc2={mergedArc2?.EndAngleDegrees - mergedArc2?.StartAngleDegrees:F1}°");
        var snappedEp = MeasurementEngine.SnapEdgePoint(snapRepMap, 502, 527);
        Require(snappedEp is not null && Math.Sqrt(Math.Pow(snappedEp.ScanX2 - snappedEp.ScanX1, 2) + Math.Pow(snappedEp.ScanY2 - snappedEp.ScanY1, 2)) >= 20,
            "边缘点 1-Click 智能吸附未能自动生成法向扫描线。");

        // Verify instrument composite helpers visible (Circle-Circle Distance), true Angle arc glyph, Arc midpoint anchor, and sequential user numbering!
        await LoadImage(repImg);
        _program.Datum.Enabled = false;
        _program.Template.Enabled = false;
        _program.Items.Clear();
        var ccH1 = new MeasurementItem { Id = "cc-h1", Name = NextHelperItemName("圆"), Kind = MeasurementKind.Circle, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 383, CenterY = 256, Radius = 53.4, SearchWidth = 12 } };
        var ccH2 = new MeasurementItem { Id = "cc-h2", Name = NextHelperItemName("圆"), Kind = MeasurementKind.Circle, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 605, CenterY = 359, Radius = 53.6, SearchWidth = 12 } };
        var ccDistItem = new MeasurementItem { Id = "cc-d1", Name = NextUserItemName("圆心距"), Kind = MeasurementKind.Distance, ReferenceA = ccH1.Id, ReferenceB = ccH2.Id, EvaluateTolerance = false };
        _program.Items.AddRange([ccH1, ccH2, ccDistItem]);
        var longLines = snapRepMap.Lines.Where(l => l.Length >= 150).ToList();
        var edgeA = longLines[0];
        var edgeB = longLines.First(l =>
        {
            var ux = (edgeA.X2 - edgeA.X1) / edgeA.Length; var uy = (edgeA.Y2 - edgeA.Y1) / edgeA.Length;
            var vx = (l.X2 - l.X1) / l.Length; var vy = (l.Y2 - l.Y1) / l.Length;
            return Math.Abs(ux * vx + uy * vy) < 0.35;
        });
        var angL1 = new MeasurementItem { Id = "ang-l1", Name = NextHelperItemName("直线"), Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = edgeA.X1, Y1 = edgeA.Y1, X2 = edgeA.X2, Y2 = edgeA.Y2, SearchWidth = 10 } };
        var angL2 = new MeasurementItem { Id = "ang-l2", Name = NextHelperItemName("直线"), Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = edgeB.X1, Y1 = edgeB.Y1, X2 = edgeB.X2, Y2 = edgeB.Y2, SearchWidth = 10 } };
        var angItem = new MeasurementItem { Id = "ang-1", Name = NextUserItemName("两线夹角"), Kind = MeasurementKind.Angle, ReferenceA = angL1.Id, ReferenceB = angL2.Id, EvaluateTolerance = false };
        _program.Items.AddRange([angL1, angL2, angItem]);
        var arcItem = new MeasurementItem { Id = "arc-1", Name = NextUserItemName("圆弧半径"), Kind = MeasurementKind.Arc, EvaluateTolerance = false, Roi = new() { CenterX = 945, CenterY = 785, Radius = 80.7, StartAngleDegrees = -25, EndAngleDegrees = 121, SearchWidth = 12 } };
        _program.Items.Add(arcItem);
        Require(ccDistItem.Name == "圆心距1" && angItem.Name == "两线夹角2" && arcItem.Name == "圆弧半径3",
            $"用户测量项编号应连续排号（不含内部辅助要素），实际：{ccDistItem.Name}, {angItem.Name}, {arcItem.Name}");
        RefreshProgram();
        await RunCycle();
        SelectItem("");
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Require(CanvasView.Overlays.Any(o => o.Id == ccH1.Id && o.IsHelperGeometry) &&
                CanvasView.Overlays.Any(o => o.Id == ccH2.Id && o.IsHelperGeometry),
            "圆心距的两处源圆辅助要素应在画布上以简洁细线显示。");
        Require(CanvasView.Overlays.Any(o => o.Id == angItem.Id && o.Kind == "angle" && o.ArcStart.HasValue && o.ArcEnd.HasValue),
            "两线夹角应渲染为标准角度扇弧（kind=angle）而非直线段。");
        await App.ExportVisual(this, Path.Combine(root, "sim-instrument-composite-angle-arc.png"));

        // Verify unfragmented straight-line snapping (corner-aligned closed contour + symmetric merge) & full semicircle arc snap
        var refTopLine = MeasurementEngine.SnapLine(snapRefMap, 600, 145, 25);
        var refBotLine = MeasurementEngine.SnapLine(snapRefMap, 650, 714, 25);
        var refLeftLine = MeasurementEngine.SnapLine(snapRefMap, 154, 440, 25);
        var refRightLine = MeasurementEngine.SnapLine(snapRefMap, 1128, 420, 25);
        var refDChord = MeasurementEngine.SnapLine(snapRefMap, 1010, 586, 20);
        var refSemiArc = MeasurementEngine.SnapArc(snapRefMap, 1011, 505, 25);
        Require(refTopLine is { Length: >= 900 } && refBotLine is { Length: >= 900 } &&
                refLeftLine is { Length: >= 530 } && refRightLine is { Length: >= 530 } &&
                refDChord is { Length: >= 155 },
            $"参考图直边智能吸附不应分段：top={refTopLine?.Length:F1}, bot={refBotLine?.Length:F1}, left={refLeftLine?.Length:F1}, right={refRightLine?.Length:F1}, dChord={refDChord?.Length:F1}");
        Require(refSemiArc is not null && (refSemiArc.EndAngleDegrees - refSemiArc.StartAngleDegrees) >= 170.0,
            $"参考图半圆弧应完整连续吸附（>=170°），实际：{refSemiArc?.EndAngleDegrees - refSemiArc?.StartAngleDegrees:F1}°");

        var repTopLine = MeasurementEngine.SnapLine(snapRepMap, 860, 255, 25);
        var repLeftLine = MeasurementEngine.SnapLine(snapRepMap, 240, 270, 25);
        Require(repTopLine is { Length: >= 900 } && repLeftLine is { Length: >= 530 },
            $"旋转图直边智能吸附不应分段：top={repTopLine?.Length:F1}, left={repLeftLine?.Length:F1}");

        // Verify ROI search box end-caps align flush (<= 0.1 px) with fitted line & arc endpoints (including tilted line, shifted-center arc, wrapping arc & low-caliper bottom arc)
        await LoadImage(refImg);
        _program.Datum.Enabled = false;
        _program.Template.Enabled = false;
        _program.Items.Clear();
        var alignLineTilt = new MeasurementItem
        {
            Id = "align-line-tilt", Name = NextUserItemName("直线要素"), Kind = MeasurementKind.Line,
            EvaluateTolerance = false, MeasureSelect = "nearest", EdgeTransition = "all",
            Roi = new() { X1 = 300, Y1 = 710, X2 = 700, Y2 = 726, SearchWidth = 20 }
        };
        var alignArcSemi = new MeasurementItem
        {
            Id = "align-arc-semi", Name = NextUserItemName("圆弧半径"), Kind = MeasurementKind.Arc,
            EvaluateTolerance = false, MeasureSelect = "all", EdgeTransition = "all",
            Roi = new()
            {
                CenterX = refSemiArc!.CenterX, CenterY = refSemiArc.CenterY, Radius = refSemiArc.Radius,
                StartAngleDegrees = refSemiArc.StartAngleDegrees, EndAngleDegrees = refSemiArc.EndAngleDegrees,
                SearchWidth = 13
            }
        };
        var alignArcBot12 = new MeasurementItem
        {
            Id = "align-arc-bot12", Name = NextUserItemName("圆弧半径"), Kind = MeasurementKind.Arc,
            EvaluateTolerance = false, MeasureSelect = "all", EdgeTransition = "all", CaliperCount = 12,
            Roi = new() { CenterX = 522.8, CenterY = 595.5, Radius = 53.5, StartAngleDegrees = 190, EndAngleDegrees = 350, SearchWidth = 10 }
        };
        _program.Items.AddRange([alignLineTilt, alignArcSemi, alignArcBot12]);
        RefreshProgram();
        await RunCycle();
        Require(_lastRun is not null, "ROI 齐平对齐验证未能完成测量。");
        var resLineTilt = _lastRun!.Items.First(r => r.ItemId == alignLineTilt.Id);
        Require(resLineTilt.Verdict != "未测出" && resLineTilt.Geometry.Count == 2, $"倾斜直线 ROI 未测出：{resLineTilt.Message}");
        {
            var rDx = alignLineTilt.Roi.X2 - alignLineTilt.Roi.X1;
            var rDy = alignLineTilt.Roi.Y2 - alignLineTilt.Roi.Y1;
            var rLen = Math.Sqrt(rDx * rDx + rDy * rDy);
            var rUx = rDx / rLen; var rUy = rDy / rLen;
            var p0 = (resLineTilt.Geometry[0].X - alignLineTilt.Roi.X1) * rUx + (resLineTilt.Geometry[0].Y - alignLineTilt.Roi.Y1) * rUy;
            var p1 = (resLineTilt.Geometry[1].X - alignLineTilt.Roi.X1) * rUx + (resLineTilt.Geometry[1].Y - alignLineTilt.Roi.Y1) * rUy;
            var lo = Math.Min(p0, p1); var hi = Math.Max(p0, p1);
            Require(Math.Abs(lo) <= 0.1 && Math.Abs(rLen - hi) <= 0.1,
                $"倾斜直线拟合端点未与粉色搜索框端面齐平：lo={lo:F2}, hi={hi:F2}, roiLen={rLen:F2}");
        }
        static double ArcCapError(ItemResult r, MeasurementRoi roi, double fitDeg, double roiDeg)
        {
            var fc = r.Geometry[0];
            var fr = fitDeg * Math.PI / 180.0;
            var fx = fc.X + r.Radius * Math.Cos(fr);
            var fy = fc.Y - r.Radius * Math.Sin(fr);
            var rr = roiDeg * Math.PI / 180.0;
            var dx = Math.Cos(rr); var dy = -Math.Sin(rr);
            return Math.Abs((fx - roi.CenterX) * (-dy) + (fy - roi.CenterY) * dx);
        }
        foreach (var (itemCheck, labelCheck) in new[] { (alignArcSemi, "跨0°半圆弧"), (alignArcBot12, "下半圆12卡尺圆弧") })
        {
            var ar = _lastRun.Items.First(r => r.ItemId == itemCheck.Id);
            Require(ar.Verdict != "未测出" && ar.Geometry.Count >= 1, $"{labelCheck}未测出：{ar.Message}");
            var errS = ArcCapError(ar, itemCheck.Roi, ar.StartAngleDegrees, itemCheck.Roi.StartAngleDegrees);
            var errE = ArcCapError(ar, itemCheck.Roi, ar.EndAngleDegrees, itemCheck.Roi.EndAngleDegrees);
            Require(errS <= 0.15 && errE <= 0.15,
                $"{labelCheck}拟合弧端点未与粉色搜索框端面齐平：errS={errS:F2}px, errE={errE:F2}px");
        }
        var prevShowCal = CanvasView.ShowCaliperBoxes;
        CanvasView.ShowCaliperBoxes = true;
        SelectItem(alignArcSemi.Id);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await App.ExportVisual(this, Path.Combine(root, "sim-roi-end-alignment-arc.png"));
        SelectItem(alignLineTilt.Id);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await App.ExportVisual(this, Path.Combine(root, "sim-roi-end-alignment-line.png"));
        CanvasView.ShowCaliperBoxes = prevShowCal;

        // =========================================================================
        // 8. NATIVE ALGORITHM PARAMETERS, MULTI-POSE DISTORTION CALIBRATION & LICENSING
        // =========================================================================
        // 8a. Live WYSIWYG Shape-Model Contour Preview + Dual Contrast + Angle Range + Scale + Caliper Boxes
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        var nativeTplWin = new TemplateSettingsWindow(_program.Template, _engine, _setupImagePath, CanvasView.ImageSource, _program.CadOverlay) { Owner = this };
        nativeTplWin.Show();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var contourPreview = await nativeTplWin.RefreshContourPreviewAsync();
        Require(contourPreview is not null && contourPreview.FeaturePointCount >= 500 && contourPreview.ContourCount >= 4,
            $"模板特征轮廓实时预览异常：pts={contourPreview?.FeaturePointCount}, contours={contourPreview?.ContourCount}");
        await App.ExportVisual(nativeTplWin, Path.Combine(root, "sim-native-template-preview.png"));

        nativeTplWin.SetModelingForVerification("fixed", contrastHigh: 30, minContrast: 8, metric: "use_polarity", numLevels: 4, contrastLow: 12);
        nativeTplWin.SetSearchStrategyForVerification(angleStartDeg: -45, angleExtentDeg: 90, greediness: 0.85, subPixel: "least_squares", enableScale: true, scaleMin: 0.95, scaleMax: 1.05, maxDeformation: 2);
        nativeTplWin.ApplyAndValidate();
        Require(nativeTplWin.RetrainRequested && nativeTplWin.ContrastLow == 12 && nativeTplWin.EnableScaleSearch &&
                nativeTplWin.ResultTemplate?.ScaleMode == "isotropic" && nativeTplWin.ResultTemplate.MaxDeformation == 2 &&
                Math.Abs(nativeTplWin.AngleStartDegrees - (-45)) < 0.01 && Math.Abs(nativeTplWin.Greediness - 0.85) < 0.01,
            "原生 GenericShapeModel 模板参数窗口校验输出字段异常。");
        if (nativeTplWin.ResultTemplate is { } nextNative)
        {
            nextNative.Enabled = _program.Template.Enabled;
            nextNative.SourceKind = _program.Template.SourceKind;
            nextNative.ModelPath = _program.Template.ModelPath;
            nextNative.ReferenceX = _program.Template.ReferenceX;
            nextNative.ReferenceY = _program.Template.ReferenceY;
            nextNative.ReferenceAngle = _program.Template.ReferenceAngle;
            nextNative.Revision = _program.Template.Revision;
            nextNative.Roi = _program.Template.Roi;
            _program.Template = nextNative;
        }
        nativeTplWin.Close();

        await _engine.TrainTemplateAsync(_program, refImg, _program.Template.Roi);
        Require(_program.Template.ModelPath.EndsWith(".qgsm", StringComparison.OrdinalIgnoreCase),
            $"重新训练后的模板路径应为 .qgsm：{_program.Template.ModelPath}");
        var nativeRepRun = await _engine.RunAsync(_program, repImg);
        var nativeCircleBoxes = nativeRepRun.Items.FirstOrDefault(r => r.Kind == MeasurementKind.Circle)?.CaliperBoxes.Count ?? 0;
        Require(nativeRepRun.Located && nativeRepRun.Verdict == "OK" && Math.Abs(nativeRepRun.AngleDegrees - (-26.0)) <= 1.5 && nativeCircleBoxes >= 16,
            $"原生双阈值/窄角度/尺度模板复测失败：Located={nativeRepRun.Located}, Verdict={nativeRepRun.Verdict}, Ang={nativeRepRun.AngleDegrees:0.00}°, CaliperBoxes={nativeCircleBoxes}");

        // 8b. Multi-Pose Wide-FOV Radial Distortion Calibration (k1 = -0.16) + Standard Gauge Block Verification
        // Position the 7x5 board (30x20 mm) at ~85-100 mm Z so it fills ~65-75% of the 640x480 wide-FOV frame
        // where corner radial distortion is strongly observable (~6-10 px).
        var mpPoseSpecs = new (double tx, double ty, double tz, double rx, double ry, double rz)[]
        {
            (-15.0, -10.0, 118.0,   0.0,   0.0,   0.0), // Pose 0: flat reference work plane
            (-16.0,  -9.5, 122.0,  16.0, -12.0,   6.0),
            (-14.0, -10.5, 116.0, -15.0,  14.0,  -8.0),
            (-16.5,  -9.0, 126.0,  12.0,  16.0,  12.0),
            (-13.5, -11.0, 115.0, -18.0, -14.0, -12.0),
            (-15.0, -10.0, 124.0,  10.0, -18.0,  18.0)
        };
        var mpImagePaths = new List<string>(mpPoseSpecs.Length);
        for (var pi = 0; pi < mpPoseSpecs.Length; pi++)
        {
            var mpPath = Path.Combine(root, $"sim-distorted-board-{pi}.png");
            RenderSyntheticDistortedChessboardPng(mpPath, 640, 480, cols: 7, rows: 5, spacingMm: 5.0,
                fx: 1000.0, fy: 1000.0, cx: 320.0, cy: 240.0, k1: -0.35, k2: 0.05,
                mpPoseSpecs[pi].tx, mpPoseSpecs[pi].ty, mpPoseSpecs[pi].tz,
                mpPoseSpecs[pi].rx, mpPoseSpecs[pi].ry, mpPoseSpecs[pi].rz);
            mpImagePaths.Add(mpPath);
        }

        var calWin = new CalibrationWindow(new CalibrationSettings(), 640, 480, _engine) { Owner = this };
        calWin.Show();
        var mpRes = await calWin.SolveMultiPoseForVerificationAsync(mpImagePaths, 0, "chessboard", 7, 5, 5.0, "mm");
        var solvedK1 = mpRes.Settings.CameraParameters.Length >= 5 ? mpRes.Settings.CameraParameters[4] : 0;
        var solvedK3 = mpRes.Settings.CameraParameters.Length >= 7 ? mpRes.Settings.CameraParameters[6] : 0;
        var solvedFx = mpRes.Settings.CameraParameters.Length >= 1 ? mpRes.Settings.CameraParameters[0] : 0;
        var planarOnDistorted = await _engine.SolveBoardCalibrationAsync(mpImagePaths[0], "chessboard", 7, 5, 5.0, "mm");
        Require(mpRes.Settings.Method == "camera" && mpRes.Settings.LensType == "standard" &&
                mpRes.GlobalRmsPx <= 0.25 && mpRes.ReferencePlaneRmsWorld <= 0.05 &&
                solvedK1 < -0.03 && Math.Abs(solvedK3) < 1e-9 && Math.Abs(solvedFx - 1000.0) <= 25.0 &&
                mpRes.ReferencePlaneRmsWorld < planarOnDistorted.RmsWorld,
            $"多姿态畸变标定求解异常：RMS={mpRes.GlobalRmsPx:0.####}px, WorldRMS={mpRes.ReferencePlaneRmsWorld:0.#####}mm (单应 {planarOnDistorted.RmsWorld:0.#####}mm), fx={solvedFx:0.#}, k1={solvedK1:0.####}, k3={solvedK3:0.####}");

        // F-P1-03: verify FOV-corner 20 mm gauge accuracy (previously -1.457 mm / -7.3% with unconstrained k3 blowup!)
        static ImagePoint ProjectTrueBrown(double wx, double wy, double fx, double fy, double cx, double cy, double k1, double k2, double tx, double ty, double tz)
        {
            double xn = (wx + tx) / tz, yn = (wy + ty) / tz;
            double r2 = xn * xn + yn * yn;
            double rad = 1.0 + k1 * r2 + k2 * r2 * r2;
            return new ImagePoint(fx * xn * rad + cx, fy * yn * rad + cy);
        }
        var cornerGaugeImgA = ProjectTrueBrown(-12.0, -10.0, 1000.0, 1000.0, 320.0, 240.0, -0.35, 0.05, mpPoseSpecs[0].tx, mpPoseSpecs[0].ty, mpPoseSpecs[0].tz);
        var cornerGaugeImgB = ProjectTrueBrown(  8.0, -10.0, 1000.0, 1000.0, 320.0, 240.0, -0.35, 0.05, mpPoseSpecs[0].tx, mpPoseSpecs[0].ty, mpPoseSpecs[0].tz);
        var cornerWorld = await _engine.ConvertImagePointsToWorldAsync(mpRes.Settings, [cornerGaugeImgA, cornerGaugeImgB]);
        var cornerSpanMm = double.Hypot(cornerWorld[1].X - cornerWorld[0].X, cornerWorld[1].Y - cornerWorld[0].Y);
        Require(Math.Abs(cornerSpanMm - 20.0) < 0.35,
            $"F-P1-03 视场角 20mm 量块标定精度异常（k3 过拟合保护）：实测={cornerSpanMm:0.####}mm（理论 20.000mm）");

        var gaugeRec = calWin.AddGaugeRecordForVerification("10mm 0级量块", 10.000, 10.002, 0.010, "mm", "QA");
        Require(gaugeRec.Passed && Math.Abs(gaugeRec.Deviation - 0.002) < 1e-6, "标准量块校验判定或偏差计算异常。");
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await App.ExportVisual(calWin, Path.Combine(root, "sim-multipose-calibration.png"));

        var mpCalFile = Path.Combine(root, "multipose-widefov.fmcal");
        mpRes.Settings.GaugeChecks = [gaugeRec];
        ProgramStorage.SaveCalibration(mpRes.Settings, mpCalFile);
        var loadedMpCal = ProgramStorage.LoadCalibration(mpCalFile);
        Require(loadedMpCal.Method == "camera" && loadedMpCal.LensType == "standard" &&
                loadedMpCal.MultiPoseCount == mpPoseSpecs.Length && loadedMpCal.GaugeChecks.Count == 1 && loadedMpCal.GaugeChecks[0].Passed,
            "多姿态标定与量块校验记录 .fmcal 持久化往返失败。");
        calWin.Close();

        // 8c. Commercial ECDSA P-256 Offline Licensing (Timed, Expired, Tampered, Wrong-Machine, Permanent Bound)
        var devLic = FlashMeasure.Core.Licensing.LicenseService.Current.Validate();
        Require(devLic.IsOperational && devLic.MachineFingerprint.StartsWith("FM-", StringComparison.Ordinal),
            $"默认开发授权状态异常：{devLic.State} / {devLic.MachineFingerprint}");

        string licStorePath = Path.Combine(root, "test-license.key");
        using var ecdsaKey = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var pubSpki = ecdsaKey.ExportSubjectPublicKeyInfo();
        var curFp = FlashMeasure.Core.Licensing.MachineFingerprint.GetCurrent();
        var licProvider = new FlashMeasure.Core.Licensing.EcdsaOfflineLicenseProvider(pubSpki, licStorePath, () => curFp);

        Require(licProvider.Validate().State == FlashMeasure.Core.Licensing.LicenseState.NotActivated, "未激活态校验应为 NotActivated。");

        var timedToken = FlashMeasure.Core.Licensing.EcdsaOfflineLicenseProvider.SignToken(new FlashMeasure.Core.Licensing.OfflineLicensePayload
        {
            Mode = "timed", MachineFingerprint = "*", CustomerName = "试用客户",
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(7), Features = "ALL", TokenId = "T-001"
        }, ecdsaKey);
        var timedRes = licProvider.Activate(timedToken);
        Require(timedRes.State == FlashMeasure.Core.Licensing.LicenseState.Valid && timedRes.Mode == FlashMeasure.Core.Licensing.LicenseMode.OfflineTimedCode,
            $"限时离线授权码激活失败：{timedRes.State} / {timedRes.Message}");

        var expiredToken = FlashMeasure.Core.Licensing.EcdsaOfflineLicenseProvider.SignToken(new FlashMeasure.Core.Licensing.OfflineLicensePayload
        {
            Mode = "timed", MachineFingerprint = "*", CustomerName = "过期客户",
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(-2), Features = "ALL", TokenId = "T-EXP"
        }, ecdsaKey);
        Require(FlashMeasure.Core.Licensing.EcdsaOfflineLicenseProvider.VerifyToken(expiredToken, pubSpki, curFp).State == FlashMeasure.Core.Licensing.LicenseState.Expired,
            "已过期授权码未被拒绝。");

        var tampered = timedToken[..^3] + (timedToken.EndsWith("AAA", StringComparison.Ordinal) ? "BBB" : "AAA");
        Require(FlashMeasure.Core.Licensing.EcdsaOfflineLicenseProvider.VerifyToken(tampered, pubSpki, curFp).State == FlashMeasure.Core.Licensing.LicenseState.InvalidSignature,
            "篡改签名后的授权码未被拒绝。");

        var wrongFpToken = FlashMeasure.Core.Licensing.EcdsaOfflineLicenseProvider.SignToken(new FlashMeasure.Core.Licensing.OfflineLicensePayload
        {
            Mode = "permanent", MachineFingerprint = "FM-0000-0000-0000-0000", CustomerName = "其他机台", Features = "ALL", TokenId = "P-OTHER"
        }, ecdsaKey);
        Require(FlashMeasure.Core.Licensing.EcdsaOfflineLicenseProvider.VerifyToken(wrongFpToken, pubSpki, curFp).State == FlashMeasure.Core.Licensing.LicenseState.MachineMismatch,
            "跨设备指纹授权码未被拒绝。");

        var permToken = FlashMeasure.Core.Licensing.EcdsaOfflineLicenseProvider.SignToken(new FlashMeasure.Core.Licensing.OfflineLicensePayload
        {
            Mode = "permanent", MachineFingerprint = curFp, CustomerName = "正式客户A", Features = "ALL", TokenId = "P-001"
        }, ecdsaKey);
        var permRes = licProvider.Activate(permToken);
        var reloadedLic = new FlashMeasure.Core.Licensing.EcdsaOfflineLicenseProvider(pubSpki, licStorePath, () => curFp).Validate();
        Require(permRes.State == FlashMeasure.Core.Licensing.LicenseState.Valid &&
                reloadedLic.State == FlashMeasure.Core.Licensing.LicenseState.Valid &&
                reloadedLic.Mode == FlashMeasure.Core.Licensing.LicenseMode.OfflinePermanentBound,
            $"永久硬件绑定授权持久化校验失败：{reloadedLic.State} / {reloadedLic.Message}");

        return new
        {
            DefaultSyntheticTarget = new { Width = defaultSynthW, Height = defaultSynthH, Sharpness = defaultSynthSharpness },
            DriverCatalog = new { Cameras = camDriverCount, Lighting = lightDriverCount, Stages = stageDriverCount, UnboundVendorGracefulErrors = vendorErrorsCaught },
            OpticalPhysics = new
            {
                RingTopGradDelta = Math.Round(topGradDelta, 2),
                RingBottomGradDelta = Math.Round(botGradDelta, 2),
                RingLeftGradDelta = Math.Round(leftGradDelta, 2),
                RingRightGradDelta = Math.Round(rightGradDelta, 2),
                CoaxialDelta = Math.Round(coaxOnLum - coaxOffLum, 2),
                ExposureDelta = Math.Round(expHighLum - expLowLum, 2),
                Gain12dBDelta = Math.Round(gain12Lum - gain0Lum, 2),
                AutoBrightnessDrift = Math.Round(Math.Abs(autoLowExpLum - autoNormExpLum), 2),
                AllOffLum = Math.Round(allOffLum, 2)
            },
            ClosedLoopStageAndLens = new
            {
                BaselineDiameterPx = Math.Round(baseDia, 3),
                XyShiftObservedPx = new { dX = Math.Round(dxObs, 2), dY = Math.Round(dyObs, 2), Verdict = xyRun1.Verdict, RepeatDriftPx = Math.Round(Math.Abs(xyCircle2.Geometry[0].X - xyCircle1.Geometry[0].X), 3) },
                ThetaRotation15Deg = new { DetectedAngleDeg = Math.Round(rotRun.AngleDegrees, 2), DiameterPx = Math.Round(rotCircle.Value!.Value, 3), Verdict = rotRun.Verdict },
                ZDefocusToAfRecovery = new { DefocusSharpness = severeDefocus.FocusSharpness, BestZMm = afSweepRes.BestZMm, SweepSamples = afSweepRes.SweepCurve.Count, PostAfSharpness = postAfFrame.FocusSharpness, PostAfDiameterPx = Math.Round(afDia, 3) },
                HighPrecision2xLens = new { Diameter1x = Math.Round(baseDia, 3), Diameter2x = Math.Round(dia2x, 3), MeasuredMagnification = Math.Round(magRatio, 4) },
                RotaryUnitToggleVerified = true
            },
            HardwareDialogsAndPanels = new
            {
                BestLightingModesEvaluated = searchCandidates.Count,
                BestLightingRecommended = recommendedMode,
                BestLightingScore = recommendedScore,
                BestLightingCancelRestored = true,
                IlluminationLivePushAndCancelRestored = true,
                StageControlLcdSynced = true,
                DockedThetaRelativeT = thetaTLcd,
                DockedThetaMachineM = thetaMLcd,
                DockedDetailLightCancelRestored = true
            },
            ContinuousCameraAndPlcMes = new
            {
                ContinuousCameraAndCancelRollback = true,
                MultiPassAverageCount = 3,
                TcpCamMeasure1 = tcpCamReply1,
                TcpCamMeasure2 = tcpCamReply2,
                TcpResetCounters = tcpResetReply,
                ModbusHr0CameraFloat32 = Math.Round(modbusCamFloat, 3),
                ModbusFc16DoneCleared = modbusDoneCleared,
                HttpCameraItems = httpCamItems,
                HttpSavedPngBytes = httpSavedPngBytes,
                ConsoleLocalCamReply = consoleCamReply
            },
            AdvancedToolsAndJapanese = new
            {
                DiagnosticRepeatRuns = diagSamples,
                DiagnosticTrackedItems = diagSummaries.Count,
                ArrayCopyCounts = new { Linear = linCopies.Count, Polar = polCopies.Count, Mirror = mirCopies.Count },
                AnnotationsPersisted = _program.Annotations.Count,
                DisplayOverlaysVerified = true,
                ImageProgramSearchMatched = Path.GetFileName(matchedByImage),
                JapaneseUiRunButton = jaRunLabel,
                JapaneseReportHeader = jaItemHeader
            },
            DxfTemplateMatching = new
            {
                AutoAlignScore = Math.Round(alignRes.Score, 4),
                AutoAlignScale = Math.Round(alignRes.AlignedSettings.Scale, 4),
                AutoAlignCircleErrorPx = Math.Round(alignErrPx, 3),
                DxfRefScore = Math.Round(dxfRefRun.LocationScore, 4),
                DxfRepositionedScore = Math.Round(dxfRepRun.LocationScore, 4),
                DxfRepositionedAngleDeg = Math.Round(dxfRepRun.AngleDegrees, 2),
                PoseFollowingCadErrorPx = Math.Round(posedCadErrPx, 3),
                LiveCameraShiftedRotatedScore = Math.Round(dxfLiveRun.LocationScore, 4),
                LiveCameraAngleDeg = Math.Round(dxfLiveRun.AngleDegrees, 2),
                ReopenedRoundtripVerdict = reopenedRepRun.Verdict,
                OfflineZeroPhotoScore = Math.Round(offlineRealRun.LocationScore, 4),
                OfflineZeroPhotoVerdict = offlineRealRun.Verdict,
                OfflineContourCount = offlineTrain.ContourCount,
                NativeEllipseDxfEntities = ellipseDoc.Entities.Count
            },
            NativeAlignmentCalibAndLicensing = new
            {
                LiveContourPreviewPoints = contourPreview!.FeaturePointCount,
                LiveContourPreviewPolylines = contourPreview!.ContourCount,
                DualContrastScaledAngleRunScore = Math.Round(nativeRepRun.LocationScore, 4),
                NativeCaliperBoxCount = nativeCircleBoxes,
                MultiPoseGlobalRmsPx = Math.Round(mpRes.GlobalRmsPx, 4),
                MultiPoseWorldRmsMm = Math.Round(mpRes.ReferencePlaneRmsWorld, 5),
                MultiPoseRecoveredFx = Math.Round(solvedFx, 2),
                MultiPoseRecoveredK1 = Math.Round(solvedK1, 4),
                GaugeBlockDeviationMm = Math.Round(gaugeRec.Deviation, 5),
                GaugeBlockPassed = gaugeRec.Passed,
                EcdsaOfflineLicensingVerified = true,
                MachineFingerprint = curFp
            }
        };
    }

    private static void RenderSyntheticDistortedChessboardPng(
        string outPath, int width, int height, int cols, int rows, double spacingMm,
        double fx, double fy, double cx, double cy, double k1, double k2,
        double tx, double ty, double tz, double rxDeg, double ryDeg, double rzDeg)
    {
        double rx = rxDeg * Math.PI / 180.0, ry = ryDeg * Math.PI / 180.0, rz = rzDeg * Math.PI / 180.0;
        double crx = Math.Cos(rx), srx = Math.Sin(rx);
        double cry = Math.Cos(ry), sry = Math.Sin(ry);
        double crz = Math.Cos(rz), srz = Math.Sin(rz);

        // Homography H = [r1, r2, t] mapping board (X, Y, 1) -> camera ray (Xc, Yc, Zc)
        double h00 = cry * crz, h01 = crz * srx * sry - crx * srz, h02 = tx;
        double h10 = cry * srz, h11 = crx * crz + srx * sry * srz, h12 = ty;
        double h20 = -sry,      h21 = cry * srx,                   h22 = tz;

        // Invert 3x3 H
        double det = h00 * (h11 * h22 - h12 * h21) - h01 * (h10 * h22 - h12 * h20) + h02 * (h10 * h21 - h11 * h20);
        double inv00 = (h11 * h22 - h12 * h21) / det, inv01 = (h02 * h21 - h01 * h22) / det, inv02 = (h01 * h12 - h02 * h11) / det;
        double inv10 = (h12 * h20 - h10 * h22) / det, inv11 = (h00 * h22 - h02 * h20) / det, inv12 = (h02 * h10 - h00 * h12) / det;
        double inv20 = (h10 * h21 - h11 * h20) / det, inv21 = (h01 * h20 - h00 * h21) / det, inv22 = (h00 * h11 - h01 * h10) / det;

        // Chessboard inner corners span [0..(cols-1)*s] x [0..(rows-1)*s], so squares span [-s..cols*s] x [-s..rows*s]
        double minX = -spacingMm, maxX = cols * spacingMm;
        double minY = -spacingMm, maxY = rows * spacingMm;
        double pad = spacingMm * 1.4;

        var pixels = new byte[width * height * 4];
        for (var v = 0; v < height; v++)
        {
            var rowOff = v * width * 4;
            for (var u = 0; u < width; u++)
            {
                int sum = 0;
                for (var sy = 0; sy < 4; sy++)
                for (var sx = 0; sx < 4; sx++)
                {
                    double xd = (u + (sx + 0.5) * 0.25 - cx) / fx;
                    double yd = (v + (sy + 0.5) * 0.25 - cy) / fy;
                    double xn = xd, yn = yd;
                    for (var it = 0; it < 6; it++)
                    {
                        double r2 = xn * xn + yn * yn;
                        double radial = 1.0 + k1 * r2 + k2 * r2 * r2;
                        xn = xd / radial;
                        yn = yd / radial;
                    }
                    double wx = inv00 * xn + inv01 * yn + inv02;
                    double wy = inv10 * xn + inv11 * yn + inv12;
                    double ww = inv20 * xn + inv21 * yn + inv22;
                    double bx = wx / ww, by = wy / ww;

                    byte lum;
                    if (bx >= minX && bx <= maxX && by >= minY && by <= maxY)
                    {
                        int ix = (int)Math.Floor(bx / spacingMm);
                        int iy = (int)Math.Floor(by / spacingMm);
                        lum = ((ix + iy) & 1) == 0 ? (byte)22 : (byte)236;
                    }
                    else if (bx >= minX - pad && bx <= maxX + pad && by >= minY - pad && by <= maxY + pad)
                    {
                        lum = 236; // Crisp white board margin
                    }
                    else
                    {
                        lum = 128;
                    }
                    sum += lum;
                }
                var g = (byte)(sum >> 4);
                var off = rowOff + u * 4;
                pixels[off] = pixels[off + 1] = pixels[off + 2] = g;
                pixels[off + 3] = 255;
            }
        }
        var wb = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        wb.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(wb));
        using var fs = File.Create(outPath);
        enc.Save(fs);
    }
}

internal static class HardwareDeviceManagerSimExtensions
{
    internal static Task<CameraFrame> GrabSafeAsync(this HardwareDeviceManager mgr) => mgr.Camera.GrabSingleFrameAsync();
}
