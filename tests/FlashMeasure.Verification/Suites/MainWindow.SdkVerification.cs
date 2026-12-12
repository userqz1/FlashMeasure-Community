using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.Core;
using FlashMeasure.Core.Communication;
using FlashMeasure.Core.Hardware;
using QiVision;

namespace FlashMeasure.App;

public partial class MainWindow
{
    internal async Task<object> VerifySdkFeaturesAsync(string root)
    {
        static void Require(bool pass, string msg) { if (!pass) throw new InvalidOperationException(msg); }

        // =========================================================================
        // 1. Caliper measurement parameters (Line / Circle / Arc) + Preview + Save/Reopen + Honest EvaluationMethod
        // =========================================================================
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        var circleItem = _program.Items.First(i => i.Kind == MeasurementKind.Circle);
        var lineItem = _program.Items.First(i => i.Kind == MeasurementKind.Line);

        var draftCircle = ProgramStorage.Snapshot(_program).Items.Single(i => i.Id == circleItem.Id);
        draftCircle.CaliperCount = 48;
        draftCircle.CaliperWidth = 3.0;
        draftCircle.EdgeSigma = 1.4;
        draftCircle.EdgeThreshold = 22;
        draftCircle.EdgeTransition = "all";
        draftCircle.MeasureSelect = "first";
        draftCircle.FitMethod = "tukey";
        draftCircle.OutlierDistanceThreshold = 1.5;
        draftCircle.IgnorePointCount = 2;
        draftCircle.MinScore = 0.4;
        draftCircle.MinCoverage = 0.4;

        var caliperEditor = CreateToolEditor(circleItem);
        App.PrepareHiddenVerification(caliperEditor);
        caliperEditor.Show();
        caliperEditor.SetDraftForVerification(draftCircle);
        await caliperEditor.PreviewForVerificationAsync();
        var previewRun = caliperEditor.LastPreviewRun ?? throw new Exception("卡尺参数预览未返回结果。");
        var previewCircleRes = previewRun.Items.Single(i => i.ItemId == circleItem.Id);
        Require(previewCircleRes.Verdict == "OK", "卡尺参数预览圆测量失败：" + previewCircleRes.Message);
        Require(previewCircleRes.EvaluationMethod.Contains("Tukey", StringComparison.Ordinal) && previewCircleRes.EvaluationMethod.Contains("卡尺 48", StringComparison.Ordinal) && previewCircleRes.EvaluationMethod.Contains("非最小区域", StringComparison.Ordinal),
            "圆评定方法标注不准确：" + previewCircleRes.EvaluationMethod);
        await App.ExportVisual(caliperEditor, Path.Combine(root, "sdk-caliper-editor.png"));
        var appliedCircle = caliperEditor.ApplyDraftForVerification();
        caliperEditor.Close();
        CommitToolDraft(appliedCircle);

        // Configure Line with Huber fit + last edge + ignore 1 point, and add an Arc with exposed caliper params
        var liveLine = _program.Items.Single(i => i.Id == lineItem.Id);
        liveLine.CaliperCount = 36;
        liveLine.CaliperWidth = 2.5;
        liveLine.EdgeSigma = 1.2;
        liveLine.MeasureSelect = "last";
        liveLine.FitMethod = "huber";
        liveLine.OutlierDistanceThreshold = 1.8;
        liveLine.IgnorePointCount = 1;

        var arcItem = new MeasurementItem
        {
            Name = "圆弧卡尺验证",
            Kind = MeasurementKind.Arc,
            Roi = new MeasurementRoi
            {
                CenterX = circleItem.Roi.CenterX,
                CenterY = circleItem.Roi.CenterY,
                Radius = circleItem.Roi.Radius,
                SearchWidth = circleItem.Roi.SearchWidth,
                StartAngleDegrees = 20,
                EndAngleDegrees = 200
            },
            EdgeThreshold = 20,
            EdgeTransition = "all",
            CaliperCount = 32,
            CaliperWidth = 2.0,
            EdgeSigma = 1.1,
            MeasureSelect = "first",
            FitMethod = "ransac",
            OutlierDistanceThreshold = 2.0,
            IgnorePointCount = 1,
            Nominal = circleItem.Roi.Radius,
            LowerTolerance = -3.0,
            UpperTolerance = 3.0,
            EvaluateTolerance = true
        };
        _program.Items.Add(arcItem);
        await RunCycle();
        Require(_lastRun?.Verdict == "OK", "直线/圆/圆弧自定义卡尺参数试测失败：" + _lastRun?.Message);

        var caliperProgPath = Path.Combine(root, "sdk-caliper.fmprog");
        await SaveProgramAt(caliperProgPath);
        await OpenProgramForMode(caliperProgPath);
        var reopenedC = _program.Items.Single(i => i.Id == circleItem.Id);
        var reopenedL = _program.Items.Single(i => i.Id == lineItem.Id);
        var reopenedA = _program.Items.Single(i => i.Id == arcItem.Id);
        Require(reopenedC.CaliperCount == 48 && Math.Abs(reopenedC.CaliperWidth - 3.0) < 1e-9 && Math.Abs(reopenedC.EdgeSigma - 1.4) < 1e-9 && reopenedC.MeasureSelect == "first" && reopenedC.FitMethod == "tukey" && reopenedC.IgnorePointCount == 2,
            "圆卡尺参数保存重开未保持原值。");
        Require(reopenedL.CaliperCount == 36 && reopenedL.MeasureSelect == "last" && reopenedL.FitMethod == "huber" && reopenedL.IgnorePointCount == 1,
            "直线卡尺参数保存重开未保持原值。");
        Require(reopenedA.CaliperCount == 32 && reopenedA.FitMethod == "ransac" && reopenedA.IgnorePointCount == 1,
            "圆弧卡尺参数保存重开未保持原值。");
        await RunCycle();
        var reopenedCaliperRun = _lastRun ?? throw new Exception("卡尺程序重开复测失败。");
        Require(reopenedCaliperRun.Verdict == "OK", "卡尺程序重开复测未 OK：" + reopenedCaliperRun.Message);
        var caliperReportHtml = SingleMeasurementReport.BuildHtml(reopenedCaliperRun);
        Require(caliperReportHtml.Contains("Tukey 双权稳健拟合", StringComparison.Ordinal) && caliperReportHtml.Contains("Huber 加权稳健拟合", StringComparison.Ordinal) && caliperReportHtml.Contains("非最大内切圆 MIC", StringComparison.Ordinal),
            "HTML 报告未如实写出当前稳健拟合评定方法。");

        // =========================================================================
        // 2. Template contrast/polarity + Multi-template FindGenericShapeModel (.fmrec + .qgsm) + Skip ONLY out-of-bounds incomplete workpieces
        // =========================================================================
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        var contrastEst = await _engine.DetermineTemplateParamsAsync(_setupImagePath, _program.Template.Roi);
        Require(contrastEst.ContrastHigh > 0, "QiVision 自动评估模板对比度失败。");

        var tplWin = new TemplateSettingsWindow(_program.Template, _engine, _setupImagePath) { Owner = this };
        App.PrepareHiddenVerification(tplWin);
        tplWin.Show();
        tplWin.SetModelingForVerification("auto", 24, 6, "ignore_local_polarity", 4);
        tplWin.ApplyAndValidate();
        Require(tplWin.RetrainRequested, "修改建模对比度与极性后应触发重训模板。");
        await App.ExportVisual(tplWin, Path.Combine(root, "sdk-template-settings.png"));
        tplWin.Close();

        _program.Template.ContrastMode = "auto";
        _program.Template.Metric = "ignore_local_polarity";
        _program.Template.NumLevels = 4;
        await _engine.TrainTemplateAsync(_program, _setupImagePath, _program.Template.Roi);
        Require(_program.Template.ModelPath.EndsWith(".qgsm", StringComparison.OrdinalIgnoreCase),
            $"训练后的模板资产必须为 .qgsm：{_program.Template.ModelPath}");
        var modelPlatePath = Path.Combine(root, "model-plate.fmprog");
        await SaveProgramAt(modelPlatePath);
        await OpenProgramForMode(modelPlatePath);
        Require(_program.Template.ContrastMode == "auto" && _program.Template.Metric == "ignore_local_polarity" &&
                _program.Template.ModelPath.EndsWith(".qgsm", StringComparison.OrdinalIgnoreCase),
            "模板对比度/极性或 .qgsm 资产路径保存重开丢失。");

        // Verify MaxOverlap = 0.00 passes through verbatim (never silently reset to 0.35 / 0.5) & draft cache accelerates repeat TestMatch
        {
            var ovDraft = new TemplateSettings
            {
                Enabled = true,
                Roi = _program.Template.Roi,
                MaxOverlap = 0.0,
                MinScore = 0.5,
                MultiWorkpiece = true,
                MaxWorkpieces = 16
            };
            var ovProg = new MeasurementProgram { Name = "ov0-check", ReferenceImagePath = _setupImagePath, Template = ovDraft };
            await _engine.TrainTemplateAsync(ovProg, _setupImagePath, ovDraft.Roi);
            QOperatorSet.ReadGenericShapeModel(ovProg.Template.ModelPath, out var gmOv);
            using (gmOv)
            {
                using var pOv = new QTuple(); pOv.Assign(new[] { "max_overlap" });
                QOperatorSet.GetGenericShapeModelParam(gmOv, pOv, out var storedOv);
                using (storedOv)
                    Require(storedOv.Count > 0 && Math.Abs(storedOv.GetDouble(0)) < 1e-6,
                        $"MaxOverlap=0.00 透传失败：QiVision 实际存入 {(storedOv.Count > 0 ? storedOv.GetDouble(0).ToString("0.###") : "empty")}");
            }
            var repImg = Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "plate-ref", "real-repositioned.png");
            var firstTest = await _engine.TestMatchTemplateAsync(_setupImagePath, repImg, ovDraft);
            var swCached = System.Diagnostics.Stopwatch.StartNew();
            var cachedTest = await _engine.TestMatchTemplateAsync(_setupImagePath, repImg, ovDraft);
            swCached.Stop();
            Require(firstTest.Matches.Count >= 1 && cachedTest.Matches.Count >= 1 && swCached.ElapsedMilliseconds < 150,
                $"模板草稿缓存测试匹配异常：matches={cachedTest.Matches.Count}, cachedMs={swCached.ElapsedMilliseconds}");
        }

        await LoadDemoFrom("stamped-part");
        // Train positioning template on the distinctive left hole-pair feature so a part protruding past the right frame edge is still located and then cleanly skipped as incomplete!
        await _engine.TrainTemplateAsync(_program, _setupImagePath, new MeasurementRoi { X1 = 30, Y1 = 28, X2 = 135, Y2 = 102 });
        var modelStampedPath = Path.Combine(root, "model-stamped.fmprog");
        await SaveProgramAt(modelStampedPath);

        var recWin = new ModelRecognitionWindow { Owner = this };
        App.PrepareHiddenVerification(recWin);
        recWin.Show();
        recWin.AddProgramForVerification(modelPlatePath, "圆孔板-A", 0.45);
        recWin.AddProgramForVerification(modelStampedPath, "冲压件-B", 0.45);
        var recPlanPath = Path.Combine(root, "multi-model.fmrec");
        recWin.SavePlanForVerification(recPlanPath);
        await App.ExportVisual(recWin, Path.Combine(root, "sdk-model-recognition.png"));
        recWin.Close();

        // Composite scene: 1 complete circle-plate + 1 complete stamped-part + 1 cut-off out-of-bounds stamped-part
        var multiModelScenePath = Path.Combine(root, "multi-model-scene.png");
        CreateMultiModelSceneWithIncompletePart(
            Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "plate-ref", "reference.png"),
            Path.Combine(AppContext.BaseDirectory, "samples", "stamped-part", "reference.png"),
            multiModelScenePath);

        PrepareProduction();
        await OpenProgramForMode(recPlanPath);
        await LoadImage(multiModelScenePath);
        await RunCycle();
        var recRun = _lastRun ?? throw new Exception("多模板型号识别未产出结果。");
        Require(recRun.Verdict == "OK", "多模板同框逐件测量失败：" + recRun.Message);
        Require(recRun.Workpieces.Count == 2, $"期望完整测得 2 件（圆孔板-A + 冲压件-B），实际 {recRun.Workpieces.Count} 件：{recRun.Message}");
        Require(recRun.Workpieces.Any(w => w.ProgramName == "圆孔板-A") && recRun.Workpieces.Any(w => w.ProgramName == "冲压件-B"),
            "多模板未正确识别并派发两个不同型号程序：" + recRun.RecognizedModelName);
        Require(recRun.SkippedIncompleteWorkpieces >= 1,
            $"未跳过超出画面的不完整残件（SkippedIncompleteWorkpieces={recRun.SkippedIncompleteWorkpieces}）。");
        await App.ExportVisual(this, Path.Combine(root, "sdk-multi-model-continuous.png"));

        // Reopen .fmrec on single stamped-part image -> verify automatic single-model dispatch
        NextCycle();
        await LoadImage(Path.Combine(AppContext.BaseDirectory, "samples", "stamped-part", "reference.png"));
        await RunCycle();
        var singleRecRun = _lastRun ?? throw new Exception("单件自动型号识别未产出结果。");
        Require(singleRecRun.Verdict == "OK" && singleRecRun.RecognizedModelName == "冲压件-B",
            $"单件自动识别应匹配「冲压件-B」且 OK，实际：{singleRecRun.RecognizedModelName} / {singleRecRun.Verdict}");

        // =========================================================================
        // 3. Automatic Board Calibration (Chessboard + CircleGrid) -> RMS -> Save .fmcal -> Real mm Measurement
        // =========================================================================
        var chessPath = Path.Combine(root, "board-chess-7x5.png");
        var cgridPath = Path.Combine(root, "board-circle-6x4.png");
        var testMmPath = Path.Combine(root, "calib-target-25mm-50mm.png");
        WriteChessboardPng(chessPath, 640, 480, 7, 5, 48, 128, 96); // 48 px = 5.0 mm -> 9.6 px/mm
        WriteCircleGridPng(cgridPath, 640, 480, 6, 4, 56, 160, 140); // 56 px = 4.0 mm -> 14.0 px/mm
        WriteCalibratedTargetPng(testMmPath, 640, 480, 240, 480);      // 240 px circle = 25.000 mm, 480 px bar = 50.000 mm

        SetMode(false);
        New_Click(this, new RoutedEventArgs());
        await LoadImage(testMmPath);

        var calWin = new CalibrationWindow(_program.Calibration, 640, 480, _engine) { Owner = this };
        App.PrepareHiddenVerification(calWin);
        calWin.Show();
        var gridRes = await calWin.SolveBoardForVerificationAsync(cgridPath, "circle-symmetric", 6, 4, 4.0, "mm");
        Require(gridRes.PointCount == 24 && gridRes.RmsPx < 0.5, $"圆点阵自动标定失败：点数={gridRes.PointCount}, RMS={gridRes.RmsPx:0.####} px");
        var chessRes = await calWin.SolveBoardForVerificationAsync(chessPath, "chessboard", 7, 5, 5.0, "mm");
        Require(chessRes.PointCount == 35 && chessRes.RmsPx < 0.25 && chessRes.RmsWorld < 0.03,
            $"棋盘格自动标定精度异常：点数={chessRes.PointCount}, RMS={chessRes.RmsPx:0.####} px / {chessRes.RmsWorld:0.#####} mm");
        await App.ExportVisual(calWin, Path.Combine(root, "sdk-auto-calibration.png"));
        calWin.Close();

        var fmcalPath = Path.Combine(root, "chessboard-5mm.fmcal");
        ProgramStorage.SaveCalibration(chessRes.Settings, fmcalPath);
        var loadedCal = ProgramStorage.LoadCalibration(fmcalPath);
        Require(loadedCal.Method == "projective" && loadedCal.ProjectiveMatrix.Length == 9 && loadedCal.ReprojectionRmsPx is < 0.25,
            "标定文件 .fmcal 保存重开失败。");

        _program.Name = "自动标定毫米验证";
        _program.ReferenceImagePath = testMmPath;
        _program.Calibration = loadedCal;
        var mmCircle = new MeasurementItem
        {
            Name = "25mm标准圆孔",
            Kind = MeasurementKind.Circle,
            Roi = new MeasurementRoi { CenterX = 320, CenterY = 240, Radius = 120, SearchWidth = 18 },
            EdgeThreshold = 20,
            EdgeTransition = "all",
            ValueMode = "diameter",
            Nominal = 25.0,
            LowerTolerance = -0.2,
            UpperTolerance = 0.2,
            EvaluateTolerance = true
        };
        var mmLeftEdge = new MeasurementItem
        {
            Name = "50mm标尺左边",
            Kind = MeasurementKind.Line,
            Roi = new MeasurementRoi { X1 = 80, Y1 = 42, X2 = 80, Y2 = 96, SearchWidth = 18 },
            EdgeThreshold = 20,
            EdgeTransition = "all",
            EvaluateTolerance = false
        };
        var mmRightEdge = new MeasurementItem
        {
            Name = "50mm标尺右边",
            Kind = MeasurementKind.Line,
            Roi = new MeasurementRoi { X1 = 560, Y1 = 42, X2 = 560, Y2 = 96, SearchWidth = 18 },
            EdgeThreshold = 20,
            EdgeTransition = "all",
            EvaluateTolerance = false
        };
        var mmBar = new MeasurementItem
        {
            Name = "50mm标准间距",
            Kind = MeasurementKind.Distance,
            ReferenceA = mmLeftEdge.Id,
            ReferenceB = mmRightEdge.Id,
            Nominal = 50.0,
            LowerTolerance = -0.25,
            UpperTolerance = 0.25,
            EvaluateTolerance = true
        };
        _program.Items.Add(mmCircle);
        _program.Items.Add(mmLeftEdge);
        _program.Items.Add(mmRightEdge);
        _program.Items.Add(mmBar);
        var calProgPath = Path.Combine(root, "sdk-calibrated-mm.fmprog");
        await SaveProgramAt(calProgPath);
        await OpenProgramForMode(calProgPath);
        await RunCycle();
        var calRun = _lastRun ?? throw new Exception("标定毫米程序复测失败。");
        var mmCircleVal = calRun.Items.Single(i => i.ItemId == mmCircle.Id).Value ?? 0;
        var mmBarVal = calRun.Items.Single(i => i.ItemId == mmBar.Id).Value ?? 0;
        Require(calRun.Verdict == "OK" && calRun.Unit == "mm", $"自动标定毫米测量失败：{calRun.Verdict} / {calRun.Unit} / {calRun.Message}");
        Require(Math.Abs(mmCircleVal - 25.0) < 0.15, $"25.00 mm 标准圆实测偏差过大：{mmCircleVal:0.####} mm");
        Require(Math.Abs(mmBarVal - 50.0) < 0.2, $"50.00 mm 标准间距实测偏差过大：{mmBarVal:0.####} mm");
        await App.ExportVisual(this, Path.Combine(root, "sdk-calibrated-mm-result.png"));

        // =========================================================================
        // 4. EdgeWidth per-caliper tolerance + CircularPitch (12-tooth OK, 11-tooth missing-tooth NG, cumulative & partial-cumulative)
        // =========================================================================
        var notchImgPath = Path.Combine(root, "width-local-defect.png");
        WriteWidthNotchPng(notchImgPath, 640, 480);

        New_Click(this, new RoutedEventArgs());
        await LoadImage(notchImgPath);
        _program.Name = "宽度逐段公差验证";
        _program.ReferenceImagePath = notchImgPath;
        var widthItem = new MeasurementItem
        {
            Name = "条宽逐卡尺判定",
            Kind = MeasurementKind.EdgeWidth,
            Roi = new MeasurementRoi { X1 = 100, Y1 = 240, X2 = 540, Y2 = 240, SearchWidth = 75 },
            EdgeThreshold = 20,
            EdgeTransition = "all",
            SampleCount = 24,
            MinimumSamples = 12,
            SelectionMode = "first",
            ValueMode = "average",
            Nominal = 100.0,
            LowerTolerance = -3.0,
            UpperTolerance = 3.0,
            EvaluateTolerance = true,
            EvaluateEachSample = false
        };
        _program.Items.Add(widthItem);
        await RunCycle();
        var wResAvgOnly = _lastRun!.Items.Single(i => i.ItemId == widthItem.Id);
        Require(wResAvgOnly.Verdict == "OK", $"未启逐卡尺时整体均值应在公差内 OK，实际 {wResAvgOnly.Verdict} ({wResAvgOnly.Value:0.###})");

        widthItem.EvaluateEachSample = true;
        var widthProgPath = Path.Combine(root, "sdk-width-local.fmprog");
        await SaveProgramAt(widthProgPath);
        await OpenProgramForMode(widthProgPath);
        Require(_program.Items.Single(i => i.Id == widthItem.Id).EvaluateEachSample, "宽度逐段公差开关保存重开丢失。");
        await RunCycle();
        var wResEach = _lastRun!.Items.Single(i => i.ItemId == widthItem.Id);
        var wNgCount = wResEach.SampleResults.Count(s => s.Verdict == "NG");
        Require(wResEach.Verdict == "NG" && wNgCount >= 1, $"启用逐卡尺公差后局部缺口应判 NG，实际 {wResEach.Verdict} / NG段={wNgCount}");
        await App.ExportVisual(this, Path.Combine(root, "sdk-width-local-ng.png"));

        // CircularPitch on 12-tooth gear & 11-tooth missing-tooth gear
        var gear12Path = Path.Combine(root, "gear-12-teeth.png");
        var gear11Path = Path.Combine(root, "gear-11-missing-tooth.png");
        WriteGearPng(gear12Path, 640, 480, 12, missingToothIndex: -1);
        WriteGearPng(gear11Path, 640, 480, 12, missingToothIndex: 3);
        var idealPitchPx = Math.Tau * 110.0 / 12.0; // 57.595865 px

        New_Click(this, new RoutedEventArgs());
        await LoadImage(gear12Path);
        _program.Name = "圆周节距与缺齿验证";
        _program.ReferenceImagePath = gear12Path;
        var circPitch = new MeasurementItem
        {
            Name = "12齿轮圆周节距",
            Kind = MeasurementKind.CircularPitch,
            Roi = new MeasurementRoi { CenterX = 320, CenterY = 240, Radius = 110, SearchWidth = 10 },
            EdgeThreshold = 20,
            EdgeTransition = "positive",
            PitchPattern = "positive",
            PitchMeasureType = "single",
            CircularFullCircle = true,
            ProfileSigma = 1.0,
            MinimumFeatureSpacing = 12,
            Nominal = idealPitchPx,
            LowerTolerance = -2.0,
            UpperTolerance = 2.0,
            EvaluateTolerance = true,
            EvaluateEachSample = true,
            EvaluateCount = true,
            ExpectedPitchCount = 12,
            DetectMissingTooth = true,
            MissingToothRatio = 1.5
        };
        _program.Items.Add(circPitch);
        var gearProgPath = Path.Combine(root, "sdk-circular-pitch.fmprog");
        await SaveProgramAt(gearProgPath);
        await OpenProgramForMode(gearProgPath);
        var reopenedGearItem = _program.Items.Single(i => i.Id == circPitch.Id);
        Require(reopenedGearItem.Kind == MeasurementKind.CircularPitch && reopenedGearItem.CircularFullCircle && reopenedGearItem.EvaluateCount && reopenedGearItem.ExpectedPitchCount == 12 && reopenedGearItem.DetectMissingTooth,
            "圆周节距参数保存重开丢失。");
        await RunCycle();
        var gear12Res = _lastRun!.Items.Single(i => i.ItemId == circPitch.Id);
        Require(gear12Res.Verdict == "OK" && gear12Res.DetectedCount == 12 && gear12Res.MissingToothCount == 0 && gear12Res.Value is double gv && Math.Abs(gv - idealPitchPx) < 0.8,
            $"12齿完好齿轮圆周节距验证失败：{gear12Res.Verdict} / 齿数={gear12Res.DetectedCount} / 值={gear12Res.Value:0.###} / {gear12Res.Message}");
        await App.ExportVisual(this, Path.Combine(root, "sdk-circular-pitch-ok.png"));

        // Cumulative pitch error Fp mode
        reopenedGearItem.PitchMeasureType = "cumulative";
        reopenedGearItem.EvaluateEachSample = false;
        reopenedGearItem.UpperTolerance = 2.5;
        await RunCycle();
        var gearCumRes = _lastRun!.Items.Single(i => i.ItemId == circPitch.Id);
        Require(gearCumRes.Verdict == "OK" && gearCumRes.Value is double fp && fp >= 0 && fp < 2.5,
            $"累积节距误差 Fp 验证失败：{gearCumRes.Verdict} / Fp={gearCumRes.Value:0.####}");

        // Partial cumulative pitch error mode (first 6 teeth)
        reopenedGearItem.PitchMeasureType = "partial-cumulative";
        reopenedGearItem.LimitToExpectedCount = true;
        reopenedGearItem.ExpectedPitchCount = 6;
        reopenedGearItem.EvaluateCount = true;
        reopenedGearItem.EvaluateEachSample = true;
        reopenedGearItem.LowerTolerance = -2.5;
        reopenedGearItem.UpperTolerance = 2.5;
        await RunCycle();
        var gearPartCumRes = _lastRun!.Items.Single(i => i.ItemId == circPitch.Id);
        Require(gearPartCumRes.Verdict == "OK" && gearPartCumRes.DetectedCount == 6 && gearPartCumRes.Samples.Count == 6,
            $"部分累积节距误差验证失败：{gearPartCumRes.Verdict} / 段数={gearPartCumRes.DetectedCount}");

        // Missing tooth detection on 11-tooth gear using the saved & reopened 12-tooth program
        PrepareProduction();
        await OpenProgramForMode(gearProgPath);
        await LoadImage(gear11Path);
        await RunCycle();
        var gear11Res = _lastRun!.Items.Single(i => i.ItemId == circPitch.Id);
        Require(gear11Res.Verdict == "NG" && gear11Res.DetectedCount == 11 && gear11Res.MissingToothCount == 1,
            $"缺齿齿轮应检出 11 齿与 1 处缺齿并判 NG，实际：{gear11Res.Verdict} / 齿数={gear11Res.DetectedCount} / 缺齿={gear11Res.MissingToothCount}");
        await App.ExportVisual(this, Path.Combine(root, "sdk-circular-pitch-missing.png"));

        return new
        {
            CaliperParameters = new
            {
                CircleMethod = previewCircleRes.EvaluationMethod,
                LineFit = reopenedL.FitMethod,
                ArcFit = reopenedA.FitMethod,
                SaveReopenVerdict = reopenedCaliperRun.Verdict,
                ReportHonestMethod = true
            },
            TemplateAndMultiModel = new
            {
                AutoContrastHigh = contrastEst.ContrastHigh,
                SavedContrastMode = "auto",
                SavedMetric = "ignore_local_polarity",
                RecognizedModels = recRun.RecognizedModelName,
                MeasuredWorkpieces = recRun.Workpieces.Count,
                SkippedIncompleteWorkpieces = recRun.SkippedIncompleteWorkpieces,
                MultiModelVerdict = recRun.Verdict,
                SingleModelDispatched = singleRecRun.RecognizedModelName
            },
            Precision = await VerifyPrecisionMetrologyAsync(root, chessRes),
            AutoCalibration = new
            {
                CircleGridPoints = gridRes.PointCount,
                CircleGridRmsPx = gridRes.RmsPx,
                ChessboardPoints = chessRes.PointCount,
                ChessboardRmsPx = chessRes.RmsPx,
                ChessboardRmsMm = chessRes.RmsWorld,
                MeasuredCircle25Mm = mmCircleVal,
                MeasuredBar50Mm = mmBarVal,
                Unit = calRun.Unit,
                Verdict = calRun.Verdict
            },
            WidthAndCircularPitch = new
            {
                WidthAverageOnlyVerdict = wResAvgOnly.Verdict,
                WidthLocalNgVerdict = wResEach.Verdict,
                WidthLocalNgSegments = wNgCount,
                Gear12MeanPitchPx = gear12Res.Value,
                Gear12Count = gear12Res.DetectedCount,
                Gear12CumulativeFp = gearCumRes.Value,
                Gear12PartialCumulativeCount = gearPartCumRes.DetectedCount,
                Gear11MissingCount = gear11Res.MissingToothCount,
                Gear11DetectedCount = gear11Res.DetectedCount,
                Gear11Verdict = gear11Res.Verdict
            },
            FormBRuntime = await VerifyFormBRuntimeContractsAsync(root),
            AlgorithmBatch1 = await VerifyAlgorithmBatch1RegressionsAsync(root),
            AlgorithmBatch2 = await VerifyAlgorithmBatch2RegressionsAsync(root),
            AlgorithmBatch3 = await VerifyAlgorithmBatch3RegressionsAsync(root),
            AlgorithmBatch4 = await VerifyAlgorithmBatch4RegressionsAsync(root),
            AlgorithmP2 = await VerifyAlgorithmP2RegressionsAsync(root),
            DeliveryHardening = await VerifyDeliveryHardeningAsync(root)
        };
    }

    private sealed class FlakyCameraDevice : ICameraDevice
    {
        private readonly int _failGrabsBeforeSuccess;
        private int _grabAttempts;
        public int ConnectCalls { get; private set; }
        public int DisconnectCalls { get; private set; }
        public string DriverId => "flaky-test-cam";
        public string DisplayName => "故障注入测试相机";
        public bool IsConnected { get; private set; }
        public bool IsLive { get; private set; }
        public OpticalLensMode LensMode { get; private set; } = OpticalLensMode.WideField;
        public double ExposureMicroseconds { get; private set; } = 8000;
        public double GainDb { get; private set; }
        public event Action<CameraFrame>? FrameReceived;
        public event Action<bool>? LiveStateChanged;

        public FlakyCameraDevice(int failGrabsBeforeSuccess) => _failGrabsBeforeSuccess = failGrabsBeforeSuccess;

        public Task ConnectAsync(HardwareConnectionConfig config, CancellationToken ct = default)
        {
            ConnectCalls++;
            IsConnected = true;
            return Task.CompletedTask;
        }
        public Task DisconnectAsync(CancellationToken ct = default)
        {
            DisconnectCalls++;
            IsConnected = false;
            IsLive = false;
            return Task.CompletedTask;
        }
        public Task StartLiveAsync(CancellationToken ct = default) { IsLive = true; LiveStateChanged?.Invoke(true); return Task.CompletedTask; }
        public Task StopLiveAsync(CancellationToken ct = default) { IsLive = false; LiveStateChanged?.Invoke(false); return Task.CompletedTask; }
        public Task SetExposureAsync(double exposureMicroseconds, double gainDb, CancellationToken ct = default) { ExposureMicroseconds = exposureMicroseconds; GainDb = gainDb; return Task.CompletedTask; }
        public Task SetLensModeAsync(OpticalLensMode mode, CancellationToken ct = default) { LensMode = mode; return Task.CompletedTask; }
        public Task<CameraFrame> GrabSingleFrameAsync(CancellationToken ct = default)
        {
            _grabAttempts++;
            if (_grabAttempts <= _failGrabsBeforeSuccess)
            {
                IsConnected = false;
                throw new IOException($"Simulated camera cable drop on attempt {_grabAttempts}");
            }
            const int w = 64, h = 64;
            var px = new byte[w * h * 4];
            for (var i = 0; i < px.Length; i += 4) { px[i] = 180; px[i + 1] = 180; px[i + 2] = 180; px[i + 3] = 255; }
            var frame = new CameraFrame(px, w, h, w * 4, DateTimeOffset.Now, "flaky-recovered", 42.0);
            FrameReceived?.Invoke(frame);
            return Task.FromResult(frame);
        }
        public void Dispose() { IsConnected = false; IsLive = false; }
    }

    private sealed class MinimalCommHost : ICommunicationHost
    {
        private readonly RemoteStatusSnapshot _snap = new()
        {
            Ready = true,
            ProgramName = "HardeningProg",
            LotNumber = "LOT-1",
            SerialNumber = "001",
            OperatorName = "OP1",
            LastVerdict = "OK",
            LastElapsedMs = 5.0
        };
        public Task<RemoteStatusSnapshot> GetStatusAsync() => Task.FromResult(_snap);
        public Task<RemoteCommandOutcome> LoadProgramAsync(string programQueryOrPath, int? slotNumber = null) => Task.FromResult(RemoteCommandOutcome.Ok("Switched", _snap));
        public Task<RemoteCommandOutcome> TriggerMeasureAsync(string? imagePath = null, bool captureCamera = false) => Task.FromResult(RemoteCommandOutcome.Ok("OK", _snap, new RunResult { ProgramName = "HardeningProg", Verdict = "OK" }));
        public Task<RemoteCommandOutcome> SetMetadataAsync(string? lot = null, string? serial = null, string? op = null) => Task.FromResult(RemoteCommandOutcome.Ok("Updated", _snap));
        public Task<RemoteCommandOutcome> SaveAnnotatedImageAsync(string outputPath) => Task.FromResult(RemoteCommandOutcome.Ok(outputPath, _snap, savedPath: outputPath));
        public Task<byte[]?> GetLatestAnnotatedPngAsync() => Task.FromResult<byte[]?>(null);
        public Task<RemoteCommandOutcome> ResetCountersAsync() => Task.FromResult(RemoteCommandOutcome.Ok("Reset", _snap));
        public Task<IReadOnlyList<string>> ListLocalProgramsAsync() => Task.FromResult<IReadOnlyList<string>>(["HardeningProg"]);
    }

    private async Task<object> VerifyDeliveryHardeningAsync(string root)
    {
        static void Require(bool pass, string msg) { if (!pass) throw new InvalidOperationException(msg); }
        var dir = Path.Combine(root, "delivery-hardening");
        Directory.CreateDirectory(dir);

        // =========================================================================
        // 1. Tamper-Evident Audit Log (DPAPI HMAC-SHA256 Chain + Head Anchor + Non-Silent Failure)
        // =========================================================================
        var auditDir = Path.Combine(dir, "audit-chain");
        Directory.CreateDirectory(auditDir);
        AuditLogStore.ResetDiagnosticsForTesting();

        var e1 = AuditLogStore.AppendStrict(auditDir, "admin", "Admin", "登录", "本地登录成功");
        var e2 = AuditLogStore.AppendStrict(auditDir, "eng1", "Engineer", "修改公差", "孔径公差 ±0.05 -> ±0.03");
        var e3 = AuditLogStore.AppendStrict(auditDir, "eng1", "Engineer", "保存标定", "广角棋盘格标定 RMS=0.04 px");
        var e4 = AuditLogStore.AppendStrict(auditDir, "op1", "Operator", "开始连测", "批号 LOT-20261206");
        Require(e1.Seq == 1 && e4.Seq == 4 && e2.PrevHash == e1.EntryHash && e4.PrevHash == e3.EntryHash && !string.IsNullOrWhiteSpace(e4.EntryHash),
            "审计日志链式序号或前驱哈希未正确串联。");

        var validCheck = AuditLogStore.VerifyIntegrity(auditDir);
        Require(validCheck.IsValid && validCheck.VerifiedEntries == 4 && validCheck.LastSequence == 4,
            $"正常审计日志链式验签失败：{validCheck.Message}");

        var logPath = AuditLogStore.DefaultLogPath(auditDir);
        var originalLog = File.ReadAllText(logPath, Encoding.UTF8);

        // Tamper 1: In-place field edit
        var editedLog = originalLog.Replace("0.03", "0.09", StringComparison.Ordinal);
        Require(!string.Equals(editedLog, originalLog, StringComparison.Ordinal), "测试用原地篡改未改变日志文本。");
        File.WriteAllText(logPath, editedLog, new UTF8Encoding(false));
        var editCheck = AuditLogStore.VerifyIntegrity(auditDir);
        Require(!editCheck.IsValid && editCheck.Issues.Any(i => i.Contains("HMAC") || i.Contains("篡改")),
            $"审计日志未检测出原地内容篡改：{editCheck.Message}");

        // Tamper 2: Middle line deletion
        var origLines = originalLog.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        File.WriteAllText(logPath, string.Join(Environment.NewLine, origLines[0], origLines[2], origLines[3]) + Environment.NewLine, new UTF8Encoding(false));
        var delCheck = AuditLogStore.VerifyIntegrity(auditDir);
        Require(!delCheck.IsValid && delCheck.Issues.Any(i => i.Contains("序号断裂") || i.Contains("前驱哈希")),
            $"审计日志未检测出中间行删除：{delCheck.Message}");

        // Tamper 3: Tail truncation (delete last entry #4 while head anchor records #4)
        File.WriteAllText(logPath, string.Join(Environment.NewLine, origLines[0], origLines[1], origLines[2]) + Environment.NewLine, new UTF8Encoding(false));
        var truncCheck = AuditLogStore.VerifyIntegrity(auditDir);
        Require(!truncCheck.IsValid && truncCheck.Issues.Any(i => i.Contains("截断")),
            $"审计日志未检测出尾部截断：{truncCheck.Message}");

        // Tamper 4: Strip signatures (downgrade to unchained JSONL)
        File.WriteAllText(logPath, "{\"Timestamp\":\"2026-12-06T00:00:00Z\",\"User\":\"x\",\"Role\":\"Admin\",\"Action\":\"伪造\",\"Detail\":\"无签章\"}" + Environment.NewLine, new UTF8Encoding(false));
        var stripCheck = AuditLogStore.VerifyIntegrity(auditDir);
        Require(!stripCheck.IsValid && stripCheck.LegacyUnchainedEntries == 1,
            $"审计日志未拦截签章剥离攻击：{stripCheck.Message}");

        // Restore valid log & verify write-failure surfacing (read-only audit log MUST throw in AppendStrict & fire WriteFailed in TryAppend)
        File.WriteAllText(logPath, originalLog, new UTF8Encoding(false));
        Require(AuditLogStore.VerifyIntegrity(auditDir).IsValid, "恢复正常日志后验签应通过。");

        var failEventFired = false;
        Action<string, Exception> failHandler = (_, _) => failEventFired = true;
        AuditLogStore.WriteFailed += failHandler;
        try
        {
            File.SetAttributes(logPath, FileAttributes.ReadOnly);
            var strictThrew = false;
            try { AuditLogStore.AppendStrict(auditDir, "admin", "Admin", "只读写入测试", "应抛出异常"); }
            catch (UnauthorizedAccessException) { strictThrew = true; }
            catch (IOException) { strictThrew = true; }
            Require(strictThrew, "只读审计日志文件上 AppendStrict 未抛出异常。");

            var tryOk = AuditLogStore.TryAppend(auditDir, "admin", "Admin", "只读写入测试2", "应上报失败", out _, out var errMsg);
            Require(!tryOk && !string.IsNullOrWhiteSpace(errMsg) && failEventFired && AuditLogStore.FailedWriteCount >= 1 && !string.IsNullOrWhiteSpace(AuditLogStore.LastWriteError),
                $"只读审计日志写入失败被静默忽略：tryOk={tryOk}, event={failEventFired}, err={errMsg}");
        }
        finally
        {
            AuditLogStore.WriteFailed -= failHandler;
            File.SetAttributes(logPath, FileAttributes.Normal);
            AuditLogStore.ResetDiagnosticsForTesting();
        }

        // =========================================================================
        // 2. Complete Result Provenance & Immutable Read-Only Snapshot Archiving
        // =========================================================================
        var provDir = Path.Combine(dir, "provenance");
        Directory.CreateDirectory(provDir);
        var provImgPath = Path.Combine(provDir, "master-hole.png");
        {
            const int w = 320, h = 260;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)24);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    if (Math.Sqrt((x - 160.0) * (x - 160.0) + (y - 130.0) * (y - 130.0)) <= 40.0)
                        buf[y * w + x] = 232;
            WriteGray8Png(provImgPath, w, h, buf);
        }
        var provProg = new MeasurementProgram
        {
            Name = "追溯标准孔程序",
            Calibration = new CalibrationSettings
            {
                Method = "affine", Unit = "mm", ImageWidth = 320, ImageHeight = 260,
                ImagePoints = [new(0, 0), new(100, 0), new(0, 100)],
                WorldPoints = [new(0, 0), new(10.0, 0), new(0, 10.0)]
            },
            Items =
            [
                new MeasurementItem
                {
                    Id = "hole-1", Name = "标准孔径", Kind = MeasurementKind.Circle, ValueMode = "diameter",
                    Nominal = 8.0, LowerTolerance = -0.15, UpperTolerance = 0.15, EvaluateTolerance = true,
                    EdgeThreshold = 20, Roi = new MeasurementRoi { CenterX = 160, CenterY = 130, Radius = 40, SearchWidth = 12 }
                }
            ]
        };
        var provRun1 = await _engine.RunAsync(provProg, provImgPath);
        Require(provRun1.Verdict == "OK" && provRun1.Provenance is not null, "结果缺少 Provenance 追溯对象。");
        var p1 = provRun1.Provenance!;
        Require(!string.IsNullOrWhiteSpace(p1.RunId) && !string.IsNullOrWhiteSpace(p1.AppVersion)
            && p1.SdkApiVersion == "2.2.0" && p1.SdkSourceCommit.StartsWith("3e89287e", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(p1.SdkCombinationDigest) && p1.ProgramSha256.Length == 64
            && p1.ToleranceSha256.Length == 64 && p1.CalibrationSha256.Length == 64 && p1.ImageSha256.Length == 64,
            $"追溯元数据不完整：app={p1.AppVersion}, sdk={p1.SdkApiVersion}@{p1.SdkSourceCommit}, prog={p1.ProgramSha256.Length}, img={p1.ImageSha256.Length}");

        ProvenanceTracker.ArchiveSnapshot(provDir, provProg, p1);
        var archivedFull = Path.Combine(provDir, p1.SnapshotArchivePath);
        var archivedCalFull = Path.Combine(provDir, p1.CalibrationSnapshotPath);
        Require(File.Exists(archivedFull) && File.GetAttributes(archivedFull).HasFlag(FileAttributes.ReadOnly) && File.Exists(archivedCalFull),
            "程序或标定只读追溯快照未正确归档。");

        // Mutate live program tolerance & calibration, then verify archived snapshot recomputes IDENTICAL baseline value & ExplainDifferences works!
        var origVal = provRun1.Items[0].Value!.Value;
        var tolModProg = ProgramStorage.Snapshot(provProg);
        tolModProg.Items[0].UpperTolerance = 0.25;
        var provRunTol = await _engine.RunAsync(tolModProg, provImgPath);
        var tolDiffs = ProvenanceTracker.ExplainDifferences(p1, provRunTol.Provenance);
        Require(p1.ToleranceSha256 != provRunTol.Provenance!.ToleranceSha256
            && p1.CalibrationSha256 == provRunTol.Provenance.CalibrationSha256
            && tolDiffs.Any(d => d.Contains("公差")),
            $"修改公差后 ToleranceSha256 或差异解释未命中：{string.Join("; ", tolDiffs)}");

        var calModProg = ProgramStorage.Snapshot(provProg);
        calModProg.Calibration.WorldPoints = [new(0, 0), new(10.2, 0), new(0, 10.2)];
        var provRunCal = await _engine.RunAsync(calModProg, provImgPath);
        var calDiffs = ProvenanceTracker.ExplainDifferences(p1, provRunCal.Provenance);
        Require(p1.CalibrationSha256 != provRunCal.Provenance!.CalibrationSha256 && calDiffs.Any(d => d.Contains("标定")),
            $"修改标定后 CalibrationSha256 或差异解释未命中：{string.Join("; ", calDiffs)}");

        var reloadedFromArchive = ProvenanceTracker.TryLoadArchivedProgram(provDir, p1);
        Require(reloadedFromArchive is not null, "从归档只读快照重新加载程序失败。");
        var recomputedRun = await _engine.RunAsync(reloadedFromArchive!, provImgPath);
        Require(Math.Abs(recomputedRun.Items[0].Value!.Value - origVal) < 1e-9,
            $"基于只读快照复算结果不一致：orig={origVal:G17}, recomputed={recomputedRun.Items[0].Value:G17}");

        // Check HTML, CSV, and XLSX exports embed provenance
        var provCsv = Path.Combine(provDir, "prov.csv");
        ProgramStorage.AppendCsv(provRun1, provCsv);
        Require(File.ReadAllText(provCsv, Encoding.UTF8).Contains(p1.ProgramSha256[..16], StringComparison.OrdinalIgnoreCase),
            "CSV 导出缺少程序追溯摘要。");
        var provHtml = SingleMeasurementReport.BuildHtml(provRun1, new SingleReportOptions { IncludeImage = false });
        Require(provHtml.Contains(p1.SdkApiVersion, StringComparison.Ordinal) && provHtml.Contains(p1.ProgramSha256[..10], StringComparison.OrdinalIgnoreCase),
            "HTML 报告缺少追溯指纹。");
        var provXlsx = Path.Combine(provDir, "prov.xlsx");
        ExportFormats.WriteXlsxReport(provRun1, provXlsx, new SingleReportOptions { IncludeImage = false });
        Require(new FileInfo(provXlsx).Length > 1000, "XLSX 追溯报告导出异常。");

        // =========================================================================
        // 3. Complex-Condition Adversarial Suite (Glare / Blur / Burr-Notch / Occlusion / Weak Edge / Decoy)
        //    Red-line policy: ZERO False-OK and ZERO Mis-Localization!
        // =========================================================================
        var advDir = Path.Combine(dir, "adversarial");
        Directory.CreateDirectory(advDir);
        var advRefPath = Path.Combine(advDir, "ref-part.png");
        static byte[] RenderMasterPart(int w, int h, double cx, double cy, double holeR, bool addKeyTab = true)
        {
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)22);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var dx = x - cx; var dy = y - cy;
                    var inBody = Math.Abs(dx) <= 78 && Math.Abs(dy) <= 58;
                    var inTab = addKeyTab && dx >= -78 && dx <= -35 && dy >= -74 && dy <= -58;
                    if ((inBody || inTab) && Math.Sqrt(dx * dx + dy * dy) > holeR)
                        buf[y * w + x] = 220;
                }
            return buf;
        }
        WriteGray8Png(advRefPath, 320, 260, RenderMasterPart(320, 260, 160, 135, 30.0));

        var advProg = new MeasurementProgram
        {
            Name = "复杂工况红线程序",
            ReferenceImagePath = advRefPath,
            Template = new TemplateSettings { MinScore = 0.60, AngleStartDegrees = -20, AngleExtentDegrees = 40 },
            Items =
            [
                new MeasurementItem
                {
                    Id = "adv-hole", Name = "中心孔径", Kind = MeasurementKind.Circle, ValueMode = "diameter",
                    Nominal = 60.0, LowerTolerance = -1.5, UpperTolerance = 1.5, EvaluateTolerance = true,
                    CaliperCount = 48, EdgeThreshold = 25,
                    Roi = new MeasurementRoi { CenterX = 160, CenterY = 135, Radius = 30, SearchWidth = 14 }
                }
            ]
        };
        await _engine.TrainTemplateAsync(advProg, advRefPath, new MeasurementRoi { X1 = 68, Y1 = 50, X2 = 252, Y2 = 205 });
        var advCleanRun = await _engine.RunAsync(advProg, advRefPath);
        Require(advCleanRun.Verdict == "OK", $"复杂工况基准图未通过：{advCleanRun.Verdict} / {advCleanRun.Message}");

        // 3a. Specular Glare washout on out-of-tolerance hole (D=68 vs 60±1.5) -> NEVER OK
        var glarePath = Path.Combine(advDir, "glare-defect.png");
        {
            var buf = RenderMasterPart(320, 260, 160, 135, 34.0);
            for (var y = 0; y < 260; y++)
                for (var x = 0; x < 320; x++)
                    if (Math.Abs((x - 160) * 0.6 + (y - 135) * 0.8) < 22) buf[y * 320 + x] = 255;
            WriteGray8Png(glarePath, 320, 260, buf);
        }
        var glareRun = await _engine.RunAsync(advProg, glarePath);
        Require(glareRun.Verdict != "OK", $"对抗测试[强反光超差件]发生误判合格(False-OK)！Value={glareRun.Items.FirstOrDefault()?.Value}");

        // 3b. Heavy Defocus Blur (7x7 box blur) on oversized defect (D=66 vs 60±1.5) -> NEVER OK
        var blurPath = Path.Combine(advDir, "blur-defect.png");
        {
            var src = RenderMasterPart(320, 260, 160, 135, 33.0);
            var dst = new byte[320 * 260];
            for (var y = 0; y < 260; y++)
                for (var x = 0; x < 320; x++)
                {
                    int sum = 0, cnt = 0;
                    for (var dy = -3; dy <= 3; dy++)
                        for (var dx = -3; dx <= 3; dx++)
                        {
                            var nx = x + dx; var ny = y + dy;
                            if (nx >= 0 && nx < 320 && ny >= 0 && ny < 260) { sum += src[ny * 320 + nx]; cnt++; }
                        }
                    dst[y * 320 + x] = (byte)(sum / cnt);
                }
            WriteGray8Png(blurPath, 320, 260, dst);
        }
        var blurRun = await _engine.RunAsync(advProg, blurPath);
        Require(blurRun.Verdict != "OK", $"对抗测试[重度离焦超差件]发生误判合格(False-OK)！Value={blurRun.Items.FirstOrDefault()?.Value}");

        // 3c. Sharp Burr / Deep Notch with EnableBurrNotchCheck=true -> MUST be NG with BurrCount >= 1
        var notchPath = Path.Combine(advDir, "notch-burr.png");
        {
            var buf = RenderMasterPart(320, 260, 160, 135, 30.0);
            // Carve a 6-px deep radial notch on the right side of the bore
            for (var y = 128; y <= 142; y++)
                for (var x = 186; x <= 198; x++)
                    buf[y * 320 + x] = 22;
            WriteGray8Png(notchPath, 320, 260, buf);
        }
        var burrProg = ProgramStorage.Snapshot(advProg);
        burrProg.EnableBurrNotchCheck = true;
        burrProg.Items[0].EnableBurrCheck = true;
        burrProg.Items[0].BurrThresholdPx = 2.0;
        burrProg.Items[0].BurrMinCount = 1;
        var notchRun = await _engine.RunAsync(burrProg, notchPath);
        var notchItem = notchRun.Items.Single(i => i.ItemId == "adv-hole");
        Require(notchRun.Verdict == "NG" && notchItem.BurrCount >= 1,
            $"对抗测试[毛刺/缺口件]未判 NG 或未检出缺口：Verdict={notchRun.Verdict}, BurrCount={notchItem.BurrCount}");

        // 3d. Partial Occlusion (45% black occluder covering top-right of part) -> NEVER mis-locate > 5 px and pass OK
        var occlPath = Path.Combine(advDir, "occluded-part.png");
        {
            var buf = RenderMasterPart(320, 260, 160, 135, 30.0);
            for (var y = 0; y < 145; y++)
                for (var x = 155; x < 320; x++)
                    buf[y * 320 + x] = 18;
            WriteGray8Png(occlPath, 320, 260, buf);
        }
        var occlRun = await _engine.RunAsync(advProg, occlPath);
        var occlMisLocated = occlRun.Located && Math.Sqrt(Math.Pow(occlRun.LocationX - advCleanRun.LocationX, 2) + Math.Pow(occlRun.LocationY - advCleanRun.LocationY, 2)) > 5.0;
        Require(!(occlMisLocated && occlRun.Verdict == "OK"),
            $"对抗测试[45%局部遮挡]发生错误定位并误判合格！pos=({occlRun.LocationX:0.#},{occlRun.LocationY:0.#}) vs ({advCleanRun.LocationX:0.#},{advCleanRun.LocationY:0.#})");

        // 3e. Weak Low-Contrast Edge (delta gray = 10 on EdgeThreshold = 30) -> MUST safely fail as "未测出"
        var weakPath = Path.Combine(advDir, "weak-edge.png");
        {
            var buf = new byte[320 * 260];
            Array.Fill(buf, (byte)120);
            for (var y = 0; y < 260; y++)
                for (var x = 0; x < 320; x++)
                    if (Math.Sqrt((x - 160.0) * (x - 160.0) + (y - 135.0) * (y - 135.0)) <= 30.0)
                        buf[y * 320 + x] = 130;
            WriteGray8Png(weakPath, 320, 260, buf);
        }
        var weakProg = ProgramStorage.Snapshot(advProg);
        weakProg.Template.Enabled = false;
        weakProg.Items[0].EdgeThreshold = 30;
        var weakRun = await _engine.RunAsync(weakProg, weakPath);
        Require(weakRun.Verdict == "未测出", $"对抗测试[弱边缘低对比]应安全拒测（未测出），实际：{weakRun.Verdict}");

        // 3f. Decoy / Wrong Workpiece (completely different geometry) -> zero false localization
        var decoyPath = Path.Combine(advDir, "decoy-part.png");
        {
            var buf = new byte[320 * 260];
            Array.Fill(buf, (byte)22);
            for (var y = 0; y < 260; y++)
                for (var x = 0; x < 320; x++)
                {
                    var d = Math.Abs(x - 160) + Math.Abs(y - 135);
                    if (d <= 55 && d >= 25) buf[y * 320 + x] = 220;
                }
            WriteGray8Png(decoyPath, 320, 260, buf);
        }
        var decoyRun = await _engine.RunAsync(advProg, decoyPath);
        Require(!decoyRun.Located && decoyRun.Verdict == "未测出",
            $"对抗测试[异形错料工件]发生错误定位：Located={decoyRun.Located}, Score={decoyRun.LocationScore:0.000}, Verdict={decoyRun.Verdict}");

        // =========================================================================
        // 4. Long-Run Soak & Fault-Injection Recovery Verification
        // =========================================================================
        // 4a. Continuous 60-cycle soak (RunAsync + RunFrameAsync) + native memory cache & managed heap check
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var memBeforeMb = GC.GetTotalMemory(true) / (1024.0 * 1024.0);
        var soakVals = new List<double>(60);
        var framePixels = new byte[320 * 260 * 4];
        {
            var gray = RenderMasterPart(320, 260, 160, 135, 30.0);
            for (var i = 0; i < gray.Length; i++)
            {
                framePixels[i * 4] = gray[i];
                framePixels[i * 4 + 1] = gray[i];
                framePixels[i * 4 + 2] = gray[i];
                framePixels[i * 4 + 3] = 255;
            }
        }
        var soakFrame = new CameraFrame(framePixels, 320, 260, 320 * 4, DateTimeOffset.Now, "soak-live-frame", 50.0);
        for (var cycle = 0; cycle < 60; cycle++)
        {
            var r = (cycle % 2 == 0)
                ? await _engine.RunAsync(advProg, advRefPath)
                : await _engine.RunFrameAsync(advProg, soakFrame);
            Require(r.Verdict == "OK" && r.Items[0].Value is double sv, $"连测第 {cycle + 1} 次异常：{r.Verdict}");
            soakVals.Add(r.Items[0].Value!.Value);
        }
        var memCacheAfter = await _engine.ReleaseMemoryCacheAsync(keepSharedMode: true);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var memAfterMb = GC.GetTotalMemory(true) / (1024.0 * 1024.0);
        var soakRange = soakVals.Max() - soakVals.Min();
        Require(soakRange < 1e-6 && memCacheAfter == 0 && (memAfterMb - memBeforeMb) < 40.0,
            $"60 次连测稳定性异常：range={soakRange:G6}, memCache={memCacheAfter}, heapDeltaMb={memAfterMb - memBeforeMb:0.0}");

        // 4b. Simulated Camera Disconnect & Automatic Reconnect
        var flakyCam = new FlakyCameraDevice(failGrabsBeforeSuccess: 1);
        var camFaultCount = 0;
        var camRecoverCount = 0;
        using (var hwMgr = new HardwareDeviceManager(new HardwareConnectionConfig { CameraDriverId = "flaky-test-cam" }))
        {
            hwMgr.RegisterCameraFactory(new("flaky-test-cam", "故障注入测试相机", "camera", true, "test"), _ => flakyCam);
            hwMgr.HardwareFaultOccurred += (_, _) => camFaultCount++;
            hwMgr.HardwareFaultRecovered += (_, _) => camRecoverCount++;
            await hwMgr.ReconfigureAsync(new HardwareConnectionConfig { CameraDriverId = "flaky-test-cam" });
            var recoveredFrame = await hwMgr.GrabFrameResilientAsync(maxRetries: 2, retryDelayMs: 10);
            Require(recoveredFrame.Width == 64 && recoveredFrame.Height == 64 && camFaultCount >= 1 && camRecoverCount >= 1 && flakyCam.ConnectCalls >= 2,
                $"相机断连自动重连验证失败：faults={camFaultCount}, rec={camRecoverCount}, connects={flakyCam.ConnectCalls}");
        }

        // 4c. TCP Industrial Communication Abrupt Client Disconnect & Reconnect
        int ephemeralPort;
        using (var probeSock = new TcpListener(IPAddress.Loopback, 0))
        {
            probeSock.Start();
            ephemeralPort = ((IPEndPoint)probeSock.LocalEndpoint).Port;
            probeSock.Stop();
        }
        var commCfg = new CommunicationSettings { TcpEnabled = true, TcpPort = ephemeralPort, ModbusEnabled = false, HttpEnabled = false, BindAddress = "127.0.0.1" };
        using (var commSvc = new IndustrialCommService(new MinimalCommHost(), commCfg))
        {
            var (started, errs) = commSvc.Start();
            Require(started && commSvc.TcpRunning, $"TCP 容错测试服务启动失败：{string.Join("; ", errs)}");
            // Client 1 connects, sends PING, then abruptly aborts socket
            using (var c1 = new TcpClient())
            {
                await c1.ConnectAsync(IPAddress.Loopback, ephemeralPort);
                using var s1 = c1.GetStream();
                await s1.WriteAsync(Encoding.ASCII.GetBytes("PING\r\n"));
                var buf1 = new byte[64];
                var n1 = await s1.ReadAsync(buf1);
                Require(Encoding.ASCII.GetString(buf1, 0, n1).Contains("OK,FlashMeasure", StringComparison.OrdinalIgnoreCase), "TCP 首连 PING 响应异常。");
                c1.LingerState = new LingerOption(true, 0); // Force TCP RST abrupt disconnect
            }
            await Task.Delay(30);
            // Client 2 reconnects and verifies server stayed completely healthy
            using (var c2 = new TcpClient())
            {
                await c2.ConnectAsync(IPAddress.Loopback, ephemeralPort);
                using var s2 = c2.GetStream();
                await s2.WriteAsync(Encoding.ASCII.GetBytes("ST\r\n"));
                var buf2 = new byte[256];
                var n2 = await s2.ReadAsync(buf2);
                var stReply = Encoding.ASCII.GetString(buf2, 0, n2);
                Require(stReply.Contains("READY", StringComparison.OrdinalIgnoreCase), $"TCP 断连重连后状态异常：{stReply}");
            }
            commSvc.Stop();
        }

        // 4d. Crash-Recovery Session Journal & Disk Space Preflight
        var recDir = Path.Combine(dir, "crash-recovery");
        Directory.CreateDirectory(recDir);
        SessionRecoveryStore.SaveCheckpoint(recDir, new SessionCheckpoint
        {
            SessionId = "crash-sess-01",
            ProductionMode = true,
            ProgramPath = provImgPath,
            ProgramName = "追溯标准孔程序",
            LotNumber = "LOT-CRASH-99",
            SerialNumber = "0046",
            OperatorName = "OP-A",
            OkCount = 42,
            NgCount = 3,
            DirtyProgramSnapshot = provProg
        });
        var recovered = SessionRecoveryStore.TryLoadCrashCheckpoint(recDir, out var cpWarn);
        Require(recovered is not null && cpWarn is null && recovered.OkCount == 42 && recovered.NgCount == 3
            && recovered.LotNumber == "LOT-CRASH-99" && recovered.DirtyProgramSnapshot?.Items.Count == 1,
            $"异常退出恢复点读取失败：{cpWarn}");

        // Corrupt checkpoint MUST NOT crash startup
        File.WriteAllText(SessionRecoveryStore.CheckpointPath(recDir), "{corrupted-json", Encoding.UTF8);
        var corruptRecovered = SessionRecoveryStore.TryLoadCrashCheckpoint(recDir, out var corruptWarn);
        Require(corruptRecovered is null && !string.IsNullOrWhiteSpace(corruptWarn), "损坏恢复点未安全降级。");
        SessionRecoveryStore.ClearCheckpoint(recDir);
        Require(!File.Exists(SessionRecoveryStore.CheckpointPath(recDir)), "正常退出未清理恢复点。");

        var diskStatus = SessionRecoveryStore.CheckDiskSpace(recDir);
        Require(diskStatus.AvailableBytes > 0, $"磁盘空间预检失败：{diskStatus.Message}");

        return new
        {
            AuditVerifiedEntries = validCheck.VerifiedEntries,
            AuditHashMode = e4.HashMode,
            AuditTamperDetected = !editCheck.IsValid && !delCheck.IsValid && !truncCheck.IsValid && !stripCheck.IsValid,
            AuditReadOnlyWriteBlocked = true,
            ProvenanceSdkVersion = p1.SdkApiVersion,
            ProvenanceSdkCommit = ProvenanceTracker.Short(p1.SdkSourceCommit, 9),
            ProvenanceSnapshotReadOnly = true,
            ProvenanceRecomputeMatch = true,
            AdversarialZeroFalseOk = true,
            AdversarialGlareVerdict = glareRun.Verdict,
            AdversarialBlurVerdict = blurRun.Verdict,
            AdversarialNotchBurrCount = notchItem.BurrCount,
            AdversarialWeakEdgeVerdict = weakRun.Verdict,
            AdversarialDecoyVerdict = decoyRun.Verdict,
            SoakCycles = soakVals.Count,
            SoakRangePx = Math.Round(soakRange, 6),
            SoakMemCacheAfter = memCacheAfter,
            CameraReconnectRecovered = true,
            TcpReconnectRecovered = true,
            CrashRecoveryVerified = true,
            DiskSpaceOk = diskStatus.HasEnoughSpace
        };
    }

    private async Task<object> VerifyAlgorithmP2RegressionsAsync(string root)
    {
        static void Require(bool pass, string msg) { if (!pass) throw new InvalidOperationException(msg); }
        var dir = Path.Combine(root, "algo-p2");
        Directory.CreateDirectory(dir);

        // 1. F-P2-01: Planar chessboard calibration subpixel fallback tolerates mildly blurred/noisy board without aborting
        var p2ChessPath = Path.Combine(dir, "p2-chessboard.png");
        {
            const int w = 420, h = 340, cell = 42;
            var raw = new double[w * h];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var bx = (x - 84) / (double)cell;
                    var by = (y - 65) / (double)cell;
                    var inBoard = bx >= 0 && bx < 6 && by >= 0 && by < 5;
                    var white = !inBoard || (((int)Math.Floor(bx) + (int)Math.Floor(by)) % 2 == 0);
                    raw[y * w + x] = white ? 225.0 : 35.0;
                }
            // Apply mild 3x3 box blur + deterministic noise to stress subpixel corner refinement
            var buf = new byte[w * h];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    double sum = 0; int cnt = 0;
                    for (var dy = -1; dy <= 1; dy++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            var nx = x + dx; var ny = y + dy;
                            if (nx >= 0 && nx < w && ny >= 0 && ny < h) { sum += raw[ny * w + nx]; cnt++; }
                        }
                    var noise = (((x * 37 + y * 17) % 7) - 3) * 1.2;
                    buf[y * w + x] = (byte)Math.Clamp((int)Math.Round(sum / cnt + noise), 0, 255);
                }
            WriteGray8Png(p2ChessPath, w, h, buf);
        }
        var p2CalRes = await _engine.SolveBoardCalibrationAsync(p2ChessPath, "chessboard", 5, 4, 2.0, "mm");
        Require(p2CalRes.PointCount == 20 && p2CalRes.RmsPx < 1.0 && p2CalRes.RmsWorld < 0.1,
            $"F-P2-01 棋盘格平面标定失败：pts={p2CalRes.PointCount}, rmsPx={p2CalRes.RmsPx:0.####}");

        // 2. F-P2-02: Multi-model recognition enforces global MaxWorkpieces cap across all enabled models
        var modAPath = Path.Combine(dir, "p2-model-a.png");
        var modBPath = Path.Combine(dir, "p2-model-b.png");
        var multiCapScenePath = Path.Combine(dir, "p2-multicap-scene.png");
        {
            static void DrawPartA(byte[] buf, int w, int h, double cx, double cy)
            {
                for (var y = 0; y < h; y++)
                    for (var x = 0; x < w; x++)
                    {
                        var dx = x - cx; var dy = y - cy;
                        var d = Math.Sqrt(dx * dx + dy * dy);
                        if (d <= 36 && d >= 14) buf[y * w + x] = 230;
                        if (Math.Abs(dx) <= 6 && Math.Abs(dy) <= 42) buf[y * w + x] = 230;
                    }
            }
            static void DrawPartB(byte[] buf, int w, int h, double cx, double cy)
            {
                for (var y = 0; y < h; y++)
                    for (var x = 0; x < w; x++)
                    {
                        var dx = x - cx; var dy = y - cy;
                        if (Math.Abs(dx) <= 34 && Math.Abs(dy) <= 34 && !(Math.Abs(dx) <= 14 && Math.Abs(dy) <= 14))
                            buf[y * w + x] = 230;
                    }
            }

            var bufA = new byte[160 * 160]; Array.Fill(bufA, (byte)22); DrawPartA(bufA, 160, 160, 80, 80); WriteGray8Png(modAPath, 160, 160, bufA);
            var bufB = new byte[160 * 160]; Array.Fill(bufB, (byte)22); DrawPartB(bufB, 160, 160, 80, 80); WriteGray8Png(modBPath, 160, 160, bufB);
            var bufScene = new byte[440 * 320]; Array.Fill(bufScene, (byte)22);
            DrawPartA(bufScene, 440, 320, 110, 90);
            DrawPartA(bufScene, 440, 320, 330, 90);
            DrawPartB(bufScene, 440, 320, 110, 230);
            DrawPartB(bufScene, 440, 320, 330, 230);
            WriteGray8Png(multiCapScenePath, 440, 320, bufScene);
        }
        var progAPath = Path.Combine(dir, "prog-a.fmprog");
        var progBPath = Path.Combine(dir, "prog-b.fmprog");
        var progA = new MeasurementProgram
        {
            Name = "P2ModelA",
            ReferenceImagePath = modAPath,
            Template = new TemplateSettings { MinScore = 0.55, AngleStartDegrees = -20, AngleExtentDegrees = 40 },
            Items = [new MeasurementItem { Id = "a-pt", Name = "A中心", Kind = MeasurementKind.Point, ManualMeasurement = true, Roi = new MeasurementRoi { X1 = 80, Y1 = 80 } }]
        };
        var progB = new MeasurementProgram
        {
            Name = "P2ModelB",
            ReferenceImagePath = modBPath,
            Template = new TemplateSettings { MinScore = 0.55, AngleStartDegrees = -20, AngleExtentDegrees = 40 },
            Items = [new MeasurementItem { Id = "b-pt", Name = "B中心", Kind = MeasurementKind.Point, ManualMeasurement = true, Roi = new MeasurementRoi { X1 = 80, Y1 = 80 } }]
        };
        await _engine.TrainTemplateAsync(progA, modAPath, new MeasurementRoi { X1 = 25, Y1 = 25, X2 = 135, Y2 = 135 });
        await _engine.TrainTemplateAsync(progB, modBPath, new MeasurementRoi { X1 = 25, Y1 = 25, X2 = 135, Y2 = 135 });
        ProgramStorage.Save(progA, progAPath);
        ProgramStorage.Save(progB, progBPath);
        var recPlanCap2 = new ModelRecognitionPlan
        {
            Name = "P2CapTest",
            MultiWorkpiece = true,
            MaxWorkpieces = 2,
            MaxOverlap = 0.35,
            Entries =
            [
                new ModelRecognitionEntry { Name = "ModelA", ProgramPath = progAPath, Enabled = true },
                new ModelRecognitionEntry { Name = "ModelB", ProgramPath = progBPath, Enabled = true }
            ]
        };
        var recCap2Run = await _engine.RunRecognitionAsync(recPlanCap2, multiCapScenePath);
        Require(recCap2Run.Workpieces.Count == 2,
            $"F-P2-02 多模板全局截断失败：MaxWorkpieces=2 时应返回 2 件，实际返回 {recCap2Run.Workpieces.Count} 件");
        recPlanCap2.MaxWorkpieces = 4;
        var recCap4Run = await _engine.RunRecognitionAsync(recPlanCap2, multiCapScenePath);
        Require(recCap4Run.Workpieces.Count == 4,
            $"F-P2-02 多模板 MaxWorkpieces=4 应返回全部 4 件，实际返回 {recCap4Run.Workpieces.Count} 件");

        // 3. F-P2-03: SmartSnap (1) endpoint narrow-slot search width, (2) single-keyway notched circle, (3) double-ended overlapping arc merge
        var snapPath = Path.Combine(dir, "p2-smartsnap.png");
        {
            const int w = 480, h = 280;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)24);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    // Single-keyway notched circle at (120, 140) R=48 with one 34-deg keyway notch on the right (+X)
                    var dx = x - 120.0; var dy = y - 140.0;
                    var d = Math.Sqrt(dx * dx + dy * dy);
                    var inKeyway = dx > 25 && Math.Abs(dy) <= 13;
                    if (d <= 48.0 && !inKeyway) buf[y * w + x] = 230;
                    // Long horizontal bar y in [90..130], x in [230..440] with a narrow 9-px parallel slot ONLY at the left endpoint [230..285]
                    if (x >= 230 && x <= 440 && y >= 90 && y <= 130) buf[y * w + x] = 230;
                    if (x >= 230 && x <= 285 && y >= 74 && y <= 81) buf[y * w + x] = 230; // parallel edge 9 px above left end of bar
                }
            WriteGray8Png(snapPath, w, h, buf);
        }
        var snapMap = await _engine.ExtractSmartEdgesAsync(snapPath);
        var keywayCircle = snapMap.Circles.FirstOrDefault(c =>
            Math.Abs(c.CenterX - 120.0) < 4.0 && Math.Abs(c.CenterY - 140.0) < 4.0 && Math.Abs(c.Radius - 48.0) < 4.0);
        Require(keywayCircle is not null,
            $"F-P2-03(2) SmartSnap 未检出单键槽开缺口圆（共检出 {snapMap.Circles.Count} 圆）");
        var topBarEdge = snapMap.Lines.FirstOrDefault(l =>
            Math.Abs(0.5 * (l.Y1 + l.Y2) - 90.0) < 3.0 && l.Length > 150.0);
        Require(topBarEdge is not null && topBarEdge.SuggestedSearchWidth < 6.0,
            $"F-P2-03(1) SmartSnap 端点窄槽搜索宽度未收窄：line={topBarEdge}, sw={topBarEdge?.SuggestedSearchWidth:0.##}");

        static CalibrationSettings MakeAffineCal(int imgW, int imgH, double sx, double sy) => new()
        {
            Method = "affine",
            Unit = "mm",
            ImageWidth = imgW,
            ImageHeight = imgH,
            ImagePoints = [new(0, 0), new(100, 0), new(0, 100)],
            WorldPoints = [new(0, 0), new(100 * sx, 0), new(0, 100 * sy)]
        };

        // 4. F-P2-04: Manual circle & arc 4-direction mean radius under anisotropic calibration
        var anisoCal = MakeAffineCal(480, 280, 0.05, 0.10);
        var manualProg = new MeasurementProgram
        {
            Name = "P2ManualCircle",
            Calibration = anisoCal,
            Items =
            [
                new MeasurementItem { Id = "mc", Name = "手动圆半径", Kind = MeasurementKind.Circle, ManualMeasurement = true, ValueMode = "radius", Roi = new MeasurementRoi { CenterX = 200, CenterY = 140, Radius = 40 } },
                new MeasurementItem { Id = "ma", Name = "手动弧半径", Kind = MeasurementKind.Arc, ManualMeasurement = true, Roi = new MeasurementRoi { CenterX = 200, CenterY = 140, Radius = 40, StartAngleDegrees = 0, EndAngleDegrees = 180 } }
            ]
        };
        var manualRun = await _engine.RunAsync(manualProg, snapPath);
        var mcVal = manualRun.Items.Single(i => i.ItemId == "mc").Value!.Value;
        var maVal = manualRun.Items.Single(i => i.ItemId == "ma").Value!.Value;
        Require(Math.Abs(mcVal - 3.0) < 1e-6 && Math.Abs(maVal - 3.0) < 1e-6,
            $"F-P2-04 各向异性手动圆/弧应取四向均半径 3.0 mm，实际圆={mcVal:0.######}，弧={maVal:0.######}");

        // 5. F-P2-05 & F-P2-06: Closed eccentric gear partial-cumulative Fp (non-zero) + fine <=0.5 deg arc polyline precision
        var gearFinePath = Path.Combine(dir, "p2-gear-fine.png");
        WriteGearPng(gearFinePath, 360, 360, 12, -1);
        var gearIdealCircMm = Math.Tau * 100.0 * 0.5; // R=100 px, scale=0.5 mm/px => Ø100 mm gear (C = 314.15927 mm)
        var gearIdealPitchMm = gearIdealCircMm / 12.0;
        var gearFineProg = new MeasurementProgram
        {
            Name = "P2GearFine",
            Calibration = MakeAffineCal(360, 360, 0.5, 0.5),
            Items =
            [
                new MeasurementItem
                {
                    Id = "gp-fine", Name = "Ø100齿轮弧长", Kind = MeasurementKind.CircularPitch,
                    CircularFullCircle = true, PitchPattern = "positive", PitchMeasureType = "single",
                    Nominal = gearIdealPitchMm, ProfileSigma = 1.0, EdgeThreshold = 25, MinimumFeatureSpacing = 12,
                    EvaluateTolerance = false,
                    Roi = new MeasurementRoi { CenterX = 180, CenterY = 180, Radius = 100, SearchWidth = 10 }
                },
                // Eccentric center (+6 px X shift) on closed gear in partial-cumulative mode: last cumDev ~0, Fp MUST be > 5 mm!
                new MeasurementItem
                {
                    Id = "gp-ecc", Name = "偏心闭圆部分累积", Kind = MeasurementKind.CircularPitch,
                    CircularFullCircle = true, PitchPattern = "positive", PitchMeasureType = "partial-cumulative",
                    Nominal = gearIdealPitchMm, ProfileSigma = 1.0, EdgeThreshold = 25, MinimumFeatureSpacing = 12,
                    LimitToExpectedCount = false, EvaluateTolerance = false,
                    Roi = new MeasurementRoi { CenterX = 186, CenterY = 180, Radius = 100, SearchWidth = 10 }
                }
            ]
        };
        var gearFineRun = await _engine.RunAsync(gearFineProg, gearFinePath);
        var gpFine = gearFineRun.Items.Single(i => i.ItemId == "gp-fine");
        var gpEcc = gearFineRun.Items.Single(i => i.ItemId == "gp-ecc");
        var totalCircErrMm = Math.Abs(gpFine.Samples.Sum() - gearIdealCircMm);
        Require(gpFine.Verdict == "OK" && gpFine.DetectedCount == 12 && totalCircErrMm < 0.015,
            $"F-P2-06 Ø100 mm 闭圆弧长总误差超标：{totalCircErrMm:0.####} mm（应 < 0.015 mm，旧 4° 折线为 -0.0638 mm）");
        Require(gpEcc.Verdict == "OK" && gpEcc.DetectedCount == 12 && gpEcc.Samples.Count == 12
            && Math.Abs(gpEcc.Samples[^1]) < 0.5 && gpEcc.Value is double eccFp && eccFp > 5.0,
            $"F-P2-05 闭圆偏心齿轮 partial-cumulative 退化失败：Value={gpEcc.Value:0.###}，末项={gpEcc.Samples.LastOrDefault():0.###}");

        // 6. F-P2-07: Pitch NMS deduplication resists mid-gap weak noise bridge between two real teeth
        var nmsPath = Path.Combine(dir, "p2-pitch-nms.png");
        {
            const int w = 260, h = 120;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)20);
            int[] toothX = [60, 84, 108, 132];
            for (var y = 30; y < 90; y++)
            {
                foreach (var tx in toothX)
                    for (var x = tx; x < tx + 8; x++) buf[y * w + x] = 235;
                // Weak mid-gap noise bridge at x=96 (12 px from 84 and 12 px from 108, spacing=15 px!)
                for (var x = 96; x < 99; x++) buf[y * w + x] = 58;
            }
            WriteGray8Png(nmsPath, w, h, buf);
        }
        var nmsProg = new MeasurementProgram
        {
            Name = "P2PitchNms",
            Items =
            [
                new MeasurementItem
                {
                    Id = "lp-nms", Name = "抗桥接噪点节距", Kind = MeasurementKind.LinearPitch,
                    PitchPattern = "positive", PitchMeasureType = "single",
                    ProfileSigma = 0.8, EdgeThreshold = 14, MinimumFeatureSpacing = 15,
                    EvaluateTolerance = false,
                    Roi = new MeasurementRoi { X1 = 40, Y1 = 60, X2 = 160, Y2 = 60, SearchWidth = 10 }
                }
            ]
        };
        var nmsRun = await _engine.RunAsync(nmsProg, nmsPath);
        var nmsRes = nmsRun.Items.Single(i => i.ItemId == "lp-nms");
        Require(nmsRes.Verdict == "OK" && nmsRes.DetectedCount == 3 && nmsRes.Value is double nmsMean && Math.Abs(nmsMean - 24.0) < 0.8,
            $"F-P2-07 NMS 节距去重未能防止噪点桥接吞齿：DetectedCount={nmsRes.DetectedCount}, Mean={nmsRes.Value:0.###}");

        // 7. F-P2-08: EdgeWidth excludes edge-masked calipers from coverage denominator
        var maskWidthPath = Path.Combine(dir, "p2-mask-width.png");
        {
            const int w = 360, h = 220;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)24);
            for (var y = 80; y < 140; y++)
                for (var x = 30; x < 330; x++) buf[y * w + x] = 232;
            WriteGray8Png(maskWidthPath, w, h, buf);
        }
        var maskWidthProg = new MeasurementProgram
        {
            Name = "P2MaskWidth",
            Items =
            [
                new MeasurementItem
                {
                    Id = "ew-mask", Name = "边掩膜宽度", Kind = MeasurementKind.EdgeWidth,
                    SampleCount = 12, MinimumSamples = 3, ProfileSigma = 1.0, EdgeThreshold = 20,
                    EdgeTransition = "all", SelectionMode = "strongest", EvaluateTolerance = false,
                    Roi = new MeasurementRoi { X1 = 60, Y1 = 110, X2 = 300, Y2 = 110, SearchWidth = 45 },
                    // Mask covers ONLY top edge (y=70..92) on first 8 calipers while leaving caliper centers (y=110) unmasked
                    Masks = [new MaskRect { X1 = 50, Y1 = 70, X2 = 235, Y2 = 92 }]
                }
            ]
        };
        var maskWidthRun = await _engine.RunAsync(maskWidthProg, maskWidthPath);
        var maskWidthRes = maskWidthRun.Items.Single(i => i.ItemId == "ew-mask");
        Require(maskWidthRes.Verdict == "OK" && maskWidthRes.Value is double mwv && Math.Abs(mwv - 60.0) < 0.8,
            $"F-P2-08 边缘掩膜不应虚降卡尺覆盖率导致误失败：{maskWidthRes.Verdict} / {maskWidthRes.Value:0.###} / {maskWidthRes.Message}");

        // 8. F-P2-09: Straightness refits orthogonal TLS line in world coordinates (immune to tilted PeakLine reference)
        var straightProg = new MeasurementProgram
        {
            Name = "P2StraightnessTls",
            Calibration = MakeAffineCal(360, 220, 0.1, 0.1),
            Items =
            [
                new MeasurementItem
                {
                    Id = "pk-tilted", Name = "倾角峰值线", Kind = MeasurementKind.PeakLine,
                    ValueMode = "max", CaliperCount = 24, EdgeThreshold = 20, EdgeTransition = "all", MeasureSelect = "first",
                    EvaluateTolerance = false,
                    // ROI intentionally tilted by ~3 deg relative to horizontal true edge y=80
                    Roi = new MeasurementRoi { X1 = 60, Y1 = 74, X2 = 300, Y2 = 86, SearchWidth = 24 }
                },
                new MeasurementItem
                {
                    Id = "str-tls", Name = "世界TLS真直度", Kind = MeasurementKind.Straightness,
                    ReferenceA = "pk-tilted", EvaluateTolerance = false
                }
            ]
        };
        var straightRun = await _engine.RunAsync(straightProg, maskWidthPath);
        var strRes = straightRun.Items.Single(i => i.ItemId == "str-tls");
        Require(strRes.Verdict == "OK" && strRes.Value is double strVal && strVal < 0.08,
            $"F-P2-09 真直度未在世界坐标重拟 TLS 直线：{strRes.Verdict} / {strRes.Value:0.####} mm（应 < 0.08 mm，旧投影约 1.2 mm）");

        // 9. F-P2-10: MeasurePeakLine ranks peaks and translates orthogonally in calibrated world coordinates
        var peakWorldPath = Path.Combine(dir, "p2-peak-world.png");
        {
            const int w = 320, h = 320;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)24);
            // Bright region below diagonal y = x + 6 with a clean protrusion bump of +10 px along normal near midpoint
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var bump = (x >= 145 && x <= 175) ? 10.0 : 0.0;
                    if (y >= x + 6.0 + bump) buf[y * w + x] = 232;
                }
            WriteGray8Png(peakWorldPath, w, h, buf);
        }
        var peakAnisoCal = MakeAffineCal(320, 320, 0.20, 0.05);
        var peakWorldProg = new MeasurementProgram
        {
            Name = "P2PeakLineWorld",
            Calibration = peakAnisoCal,
            Items =
            [
                new MeasurementItem
                {
                    Id = "pk-world", Name = "世界峰值线", Kind = MeasurementKind.PeakLine,
                    ValueMode = "max", CaliperCount = 24, EdgeThreshold = 20, EdgeTransition = "positive", MeasureSelect = "first",
                    EvaluateTolerance = false,
                    Roi = new MeasurementRoi { X1 = 80, Y1 = 80, X2 = 240, Y2 = 240, SearchWidth = 28 }
                }
            ]
        };
        var peakWorldRun = await _engine.RunAsync(peakWorldProg, peakWorldPath);
        var pkWorldRes = peakWorldRun.Items.Single(i => i.ItemId == "pk-world");
        Require(pkWorldRes.Verdict != "未测出" && pkWorldRes.Geometry.Count == 2,
            $"F-P2-10 峰值线世界测量失败：{pkWorldRes.Message}");
        // Verify world shift (wp1 - wA) is orthogonal to world reference tangent (wB - wA) (pixel translation shears by > 1.2 mm!)
        {
            var wA = new ImagePoint(80 * 0.20, 80 * 0.05);
            var wB = new ImagePoint(240 * 0.20, 240 * 0.05);
            var wP1 = new ImagePoint(pkWorldRes.Geometry[0].X * 0.20, pkWorldRes.Geometry[0].Y * 0.05);
            var wtX = wB.X - wA.X; var wtY = wB.Y - wA.Y;
            var wtLen = Math.Sqrt(wtX * wtX + wtY * wtY);
            var tangentialSlipMm = Math.Abs(((wP1.X - wA.X) * wtX + (wP1.Y - wA.Y) * wtY) / wtLen);
            Require(tangentialSlipMm < 0.02,
                $"F-P2-10 峰值线未沿世界法向平移（切向滑移={tangentialSlipMm:0.####} mm，应 < 0.02 mm）");
        }

        // 10. F-P2-11: DeriveSlot back-projects calibrated world arc centers into Geometry
        var slotPath = Path.Combine(dir, "p2-slot-cal.png");
        {
            const int w = 400, h = 240;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)24);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var cx = Math.Clamp((double)x, 140.0, 260.0);
                    var d = Math.Sqrt((x - cx) * (x - cx) + (y - 120.0) * (y - 120.0));
                    if (d <= 32.0) buf[y * w + x] = 232;
                }
            WriteGray8Png(slotPath, w, h, buf);
        }
        // Perspective projective calibration (row-major H mapping [row, col, 1] -> [worldY, worldX, w])
        double[] slotH = [0.102, -0.001, 0.0, 0.002, 0.098, 0.0, 0.00005, 0.00018, 1.0];
        var slotHomCal = new CalibrationSettings
        {
            Method = "projective", Unit = "mm", ImageWidth = 400, ImageHeight = 240,
            ProjectiveMatrix = slotH
        };
        var slotProg = new MeasurementProgram
        {
            Name = "P2SlotWorldCenters",
            Calibration = slotHomCal,
            Items =
            [
                new MeasurementItem { Id = "sl-top", Name = "槽上边", Kind = MeasurementKind.Line, EdgeThreshold = 20, Roi = new MeasurementRoi { X1 = 150, Y1 = 88, X2 = 250, Y2 = 88, SearchWidth = 10 } },
                new MeasurementItem { Id = "sl-bot", Name = "槽下边", Kind = MeasurementKind.Line, EdgeThreshold = 20, Roi = new MeasurementRoi { X1 = 150, Y1 = 152, X2 = 250, Y2 = 152, SearchWidth = 10 } },
                new MeasurementItem { Id = "sl-cd", Name = "槽心距", Kind = MeasurementKind.Slot, ReferenceA = "sl-top", ReferenceB = "sl-bot", ValueMode = "center-distance", EvaluateTolerance = false }
            ]
        };
        var slotRun = await _engine.RunAsync(slotProg, slotPath);
        var slotRes = slotRun.Items.Single(i => i.ItemId == "sl-cd");
        Require(slotRes.Verdict == "OK" && slotRes.Geometry.Count == 2 && slotRes.Value is double slotCd,
            $"F-P2-11 槽孔测量失败：{slotRes.Verdict} / {slotRes.Message}");
        {
            ImagePoint ProjWorld(ImagePoint p)
            {
                var r = p.Y; var c = p.X;
                var denom = slotH[6] * r + slotH[7] * c + slotH[8];
                var wy = (slotH[0] * r + slotH[1] * c + slotH[2]) / denom;
                var wx = (slotH[3] * r + slotH[4] * c + slotH[5]) / denom;
                return new ImagePoint(wx, wy);
            }
            var w0 = ProjWorld(slotRes.Geometry[0]);
            var w1 = ProjWorld(slotRes.Geometry[1]);
            var geomCenterDist = Math.Sqrt(Math.Pow(w1.X - w0.X, 2) + Math.Pow(w1.Y - w0.Y, 2));
            Require(Math.Abs(geomCenterDist - slotRes.Value!.Value) < 1e-4,
                $"F-P2-11 槽孔输出 Geometry 圆心与世界拟合心距不一致：geom={geomCenterDist:0.######}, value={slotRes.Value:0.######}");
        }

        // 11. F-P2-12: Multi-feature BestFitDatum returns datum failure (never silent 0 deg) when < 2 features survive
        var bfProg = new MeasurementProgram
        {
            Name = "P2BestFitDegrade",
            Datum = new DatumSettings { Enabled = true, Mode = "best-fit", BestFitItemIds = ["bf-ok", "bf-miss"] },
            Items =
            [
                new MeasurementItem { Id = "bf-ok", Name = "有效孔", Kind = MeasurementKind.Point, ManualMeasurement = true, Roi = new MeasurementRoi { X1 = 140, Y1 = 120 } },
                // Placed on blank dark background so edge detection fails ("未测出")
                new MeasurementItem { Id = "bf-miss", Name = "失效孔", Kind = MeasurementKind.Circle, EdgeThreshold = 30, Roi = new MeasurementRoi { CenterX = 45, CenterY = 45, Radius = 18, SearchWidth = 8 } },
                new MeasurementItem { Id = "bf-x", Name = "基准X", Kind = MeasurementKind.CoordinateX, ReferenceA = "bf-ok", EvaluateTolerance = false }
            ]
        };
        var bfRun = await _engine.RunAsync(bfProg, slotPath);
        var bfXRes = bfRun.Items.Single(i => i.ItemId == "bf-x");
        Require(bfXRes.Verdict == "未测出",
            $"F-P2-12 多特征最佳拟合基准仅剩 1 点时应报基准失效（未测出），实际：{bfXRes.Verdict} / {bfXRes.Value}");

        // 12. F-P2-13: AutomaticMeasurement accepts true physical circle under anisotropic calibration (pixel residual > 3.8 px, world residual ~0)
        var anisoCirclePath = Path.Combine(dir, "p2-aniso-circle.png");
        {
            const int w = 360, h = 320;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)22);
            // Physical circle R_world = 5.0 mm under sx=0.082, sy=0.094 mm/px => pixel ellipse rx=60.98 px, ry=53.19 px
            const double rx = 5.0 / 0.082, ry = 5.0 / 0.094;
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var nx = (x - 180.0) / rx;
                    var ny = (y - 160.0) / ry;
                    if (nx * nx + ny * ny <= 1.0) buf[y * w + x] = 232;
                }
            WriteGray8Png(anisoCirclePath, w, h, buf);
        }
        var anisoAutoCal = MakeAffineCal(360, 320, 0.082, 0.094);
        var autoAnisoRes = await _engine.AutomaticMeasureAsync(anisoCirclePath, new AutomaticMeasurementOptions
        {
            DetectionMode = "threshold-circles",
            Calibration = anisoAutoCal,
            Polarity = "bright",
            Threshold = 128,
            MinimumDiameter = 60,
            MaximumDiameter = 160,
            MinimumCircularity = 0.75,
            MinimumInnerOuterRatio = 0.60,
            EdgeThreshold = 20,
            IncludeCenterDistances = false
        });
        var autoAnisoCircle = autoAnisoRes.Measurement.Items.FirstOrDefault(i => i.Kind == MeasurementKind.Circle && i.Verdict == "OK");
        Require(autoAnisoCircle is not null && autoAnisoCircle.Value is double autoD && Math.Abs(autoD - 10.0) < 0.2,
            $"F-P2-13 各向异性标定下真物理圆被误拒：verdict={autoAnisoRes.Measurement.Verdict}, count={autoAnisoRes.Measurement.Items.Count}, val={autoAnisoCircle?.Value:0.###}");

        // 13. F-P2-14(1): ArrayCopyService.MirrorCopy compensates datum angle 2*alpha for PointAngleLine & CircleCross
        var mirProg = new MeasurementProgram
        {
            Name = "P2MirrorDatum",
            Datum = new DatumSettings { Enabled = true, Mode = "line", OriginX = 100, OriginY = 100, AngleDegrees = 30.0 },
            Items =
            [
                new MeasurementItem { Id = "m-pt", Name = "基准点", Kind = MeasurementKind.Point, ManualMeasurement = true, Roi = new MeasurementRoi { X1 = 150, Y1 = 120 } },
                new MeasurementItem { Id = "m-pal", Name = "点通过线", Kind = MeasurementKind.PointAngleLine, ReferenceA = "m-pt", ConstructionAngleDegrees = 10.0 },
                new MeasurementItem { Id = "m-circ", Name = "圆", Kind = MeasurementKind.Circle, ManualMeasurement = true, Roi = new MeasurementRoi { CenterX = 150, CenterY = 120, Radius = 25 } },
                new MeasurementItem { Id = "m-cc", Name = "圆径十字", Kind = MeasurementKind.CircleCross, ReferenceA = "m-circ", ValueMode = "angle-span", ConstructionAngleDegrees = 10.0 }
            ]
        };
        var mirH = ArrayCopyService.MirrorCopy(mirProg, ["m-pt", "m-pal", "m-circ", "m-cc"], horizontal: true, axisCoord: 200.0);
        var mirV = ArrayCopyService.MirrorCopy(mirProg, ["m-pt", "m-pal", "m-circ", "m-cc"], horizontal: false, axisCoord: 200.0);
        var palH = mirH.Single(i => i.Kind == MeasurementKind.PointAngleLine).ConstructionAngleDegrees;
        var ccH = mirH.Single(i => i.Kind == MeasurementKind.CircleCross).ConstructionAngleDegrees;
        var palV = mirV.Single(i => i.Kind == MeasurementKind.PointAngleLine).ConstructionAngleDegrees;
        Require(Math.Abs(palH - 110.0) < 1e-6 && Math.Abs(ccH - 110.0) < 1e-6 && Math.Abs(palV - 290.0) < 1e-6,
            $"F-P2-14 镜像复制基准角 2α 补偿错误：H=({palH:0.###}, {ccH:0.###}) 应为 110°，V={palV:0.###} 应为 290°");

        // 14. F-P2-14(2): MeasurementDiagnosticService unwraps ±180° angles AND flags cross-run unit mismatches
        var diagRuns = new List<DiagnosticRunSample>
        {
            new(1, "r1", new RunResult { Verdict = "OK", Items = [
                new ItemResult { ItemId = "ang-wrap", Name = "跨180°角", Kind = MeasurementKind.Angle, Value = 179.8, Unit = "°", Verdict = "OK", Visible = true },
                new ItemResult { ItemId = "unit-mix", Name = "混单位项", Kind = MeasurementKind.Circle, Value = 10.0, Unit = "mm", Verdict = "OK", Visible = true }
            ]}),
            new(2, "r2", new RunResult { Verdict = "OK", Items = [
                new ItemResult { ItemId = "ang-wrap", Name = "跨180°角", Kind = MeasurementKind.Angle, Value = -179.9, Unit = "°", Verdict = "OK", Visible = true },
                new ItemResult { ItemId = "unit-mix", Name = "混单位项", Kind = MeasurementKind.Circle, Value = 10.02, Unit = "mm", Verdict = "OK", Visible = true }
            ]}),
            new(3, "r3", new RunResult { Verdict = "OK", Items = [
                new ItemResult { ItemId = "ang-wrap", Name = "跨180°角", Kind = MeasurementKind.Angle, Value = 179.9, Unit = "°", Verdict = "OK", Visible = true },
                new ItemResult { ItemId = "unit-mix", Name = "混单位项", Kind = MeasurementKind.Circle, Value = 200.0, Unit = "px", Verdict = "OK", Visible = true }
            ]}),
            new(4, "r4", new RunResult { Verdict = "OK", Items = [
                new ItemResult { ItemId = "ang-wrap", Name = "跨180°角", Kind = MeasurementKind.Angle, Value = -179.8, Unit = "°", Verdict = "OK", Visible = true },
                new ItemResult { ItemId = "unit-mix", Name = "混单位项", Kind = MeasurementKind.Circle, Value = 200.2, Unit = "px", Verdict = "OK", Visible = true }
            ]})
        };
        var p2Diag = MeasurementDiagnosticService.Analyze(diagRuns);
        var angDiag = p2Diag.Single(d => d.ItemId == "ang-wrap");
        var mixDiag = p2Diag.Single(d => d.ItemId == "unit-mix");
        Require(angDiag.Range is double angRng && Math.Abs(angRng - 0.4) < 1e-6 && angDiag.StdDev is double angSd && angSd < 0.2
            && angDiag.Mean is double angMean && Math.Abs(Math.Abs(angMean) - 180.0) < 1e-6,
            $"F-P2-14 跨 ±180° 角度解卷绕失败：Mean={angDiag.Mean:0.####}, Range={angDiag.Range:0.####}, StdDev={angDiag.StdDev:0.####}");
        Require(mixDiag.StabilityGrade == "不稳定" && mixDiag.Mean is null && mixDiag.Range is null && mixDiag.Unit == "mm/px" && mixDiag.Advice.Contains("单位不一致"),
            $"F-P2-14 跨次单位不一致未拦截：Grade={mixDiag.StabilityGrade}, Unit={mixDiag.Unit}, Mean={mixDiag.Mean}, Advice={mixDiag.Advice}");

        return new
        {
            PlanarCalRmsPx = Math.Round(p2CalRes.RmsPx, 4),
            MultiCap2Count = recCap2Run.Workpieces.Count,
            MultiCap4Count = recCap4Run.Workpieces.Count,
            SmartSnapKeywayRadius = Math.Round(keywayCircle!.Radius, 2),
            SmartSnapEndpointSlotSw = topBarEdge!.SuggestedSearchWidth,
            AnisoManualCircleR = Math.Round(mcVal, 4),
            Gear100MmCircErrMm = Math.Round(totalCircErrMm, 5),
            EccentricGearPartialCumFp = Math.Round(gpEcc.Value!.Value, 3),
            PitchNmsDetectedCount = nmsRes.DetectedCount,
            PitchNmsMeanPx = Math.Round(nmsRes.Value!.Value, 3),
            MaskedEdgeWidthPx = Math.Round(maskWidthRes.Value!.Value, 3),
            StraightnessTlsMm = Math.Round(strRes.Value!.Value, 5),
            BestFitSingleFeatureVerdict = bfXRes.Verdict,
            AnisoAutoCircleDiaMm = Math.Round(autoAnisoCircle!.Value!.Value, 3),
            MirrorDatumAngleH = Math.Round(palH, 2),
            MirrorDatumAngleV = Math.Round(palV, 2),
            AngleWrapRangeDeg = Math.Round(angDiag.Range!.Value, 4),
            UnitMismatchGrade = mixDiag.StabilityGrade,
            UnitMismatchLabel = mixDiag.Unit
        };
    }

    private async Task<object> VerifyAlgorithmBatch4RegressionsAsync(string root)
    {
        static void Require(bool pass, string msg) { if (!pass) throw new InvalidOperationException(msg); }
        var dir = Path.Combine(root, "algo-batch4");
        Directory.CreateDirectory(dir);

        // 1. F-P1-08: Huber/Tukey IRLS + LM-damped circle fit under gross outliers (no deadlock / divergence)
        var irlsImgPath = Path.Combine(dir, "irls-outliers.png");
        {
            const int w = 320, h = 260;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)25);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    // Horizontal edge at y=100 with a 25% protrusion up to y=76 on x in [210..265]
                    var yTop = (x >= 210 && x <= 265) ? 76 : 100;
                    if (x >= 35 && x <= 285 && y >= yTop && y <= 130) buf[y * w + x] = 230;
                    // Circle centered (160, 195) R=38 with localized bump R=49 on angle 0°..48°
                    var dx = x - 160.0; var dy = y - 195.0;
                    var ang = Math.Atan2(-dy, dx) * 180.0 / Math.PI;
                    if (ang < 0) ang += 360.0;
                    var rad = (ang >= 0.0 && ang <= 48.0) ? 49.0 : 38.0;
                    if (double.Hypot(dx, dy) <= rad) buf[y * w + x] = 230;
                }
            WriteGray8Png(irlsImgPath, w, h, buf);
        }
        var irlsProg = new MeasurementProgram
        {
            Name = "Batch4-HuberTukey稳健拟合",
            Items =
            [
                new MeasurementItem
                {
                    Id = "l-tukey", Name = "Tukey直边", Kind = MeasurementKind.Line,
                    FitMethod = "tukey", MeasureSelect = "nearest", CaliperCount = 36, EdgeThreshold = 20, OutlierDistanceThreshold = 2.5,
                    EvaluateTolerance = false, Roi = new() { X1 = 45, Y1 = 100, X2 = 275, Y2 = 100, SearchWidth = 32 }
                },
                new MeasurementItem
                {
                    Id = "c-huber", Name = "Huber圆", Kind = MeasurementKind.Circle, ValueMode = "diameter",
                    FitMethod = "huber", MeasureSelect = "nearest", CaliperCount = 48, EdgeThreshold = 20, OutlierDistanceThreshold = 2.5,
                    EvaluateTolerance = false, Roi = new() { CenterX = 160, CenterY = 195, Radius = 38, SearchWidth = 18 }
                }
            ]
        };
        var irlsRun = await _engine.RunAsync(irlsProg, irlsImgPath);
        var lTukey = irlsRun.Items.Single(i => i.ItemId == "l-tukey");
        var cHuber = irlsRun.Items.Single(i => i.ItemId == "c-huber");
        Require(lTukey.Verdict == "OK" && lTukey.Geometry.Count == 2 &&
                Math.Abs(lTukey.Geometry[0].Y - 100.0) < 2.0 && Math.Abs(lTukey.Geometry[1].Y - 100.0) < 2.0,
            $"F-P1-08 Tukey IRLS 直线被离群点拉偏或死锁：Verdict={lTukey.Verdict}, Y=({lTukey.Geometry.FirstOrDefault()?.Y:0.##},{lTukey.Geometry.LastOrDefault()?.Y:0.##})");
        Require(cHuber.Verdict == "OK" && cHuber.Value is double cHuberDia && Math.Abs(cHuberDia - 76.0) < 2.0,
            $"F-P1-08 Huber LM 阻尼圆拟合异常：Verdict={cHuber.Verdict}, Dia={cHuber.Value} (期望≈76px)");

        // 2. F-P1-09: CombineLine on reversed collinear segments preserves full span (never collapses to 0)
        var combProg = new MeasurementProgram
        {
            Name = "Batch4-反向结合直线",
            Items =
            [
                new MeasurementItem { Id = "cl-1", Name = "反向段1", Kind = MeasurementKind.Line, ManualMeasurement = true, Roi = new() { X1 = 150, Y1 = 100, X2 = 50, Y2 = 100 } },
                new MeasurementItem { Id = "cl-2", Name = "反向段2", Kind = MeasurementKind.Line, ManualMeasurement = true, Roi = new() { X1 = 250, Y1 = 100, X2 = 150, Y2 = 100 } },
                new MeasurementItem { Id = "cl-comb", Name = "结合线", Kind = MeasurementKind.CombineLine, ReferenceA = "cl-1", ReferenceB = "cl-2", EvaluateTolerance = false }
            ]
        };
        var combRun = await _engine.RunAsync(combProg, irlsImgPath);
        var combRes = combRun.Items.Single(i => i.ItemId == "cl-comb");
        Require(combRes.Verdict is "OK" or "参考" && combRes.Value is double combLen && Math.Abs(combLen - 200.0) < 1.0,
            $"F-P1-09 反向共线 CombineLine 塌缩为零长：Verdict={combRes.Verdict}, Len={combRes.Value} (期望=200px)");

        // 3. F-P1-10: Large-radius partial Arc whose center is far outside the image passes exact arc envelope check
        var bigArcPath = Path.Combine(dir, "large-r500-arc.png");
        {
            const int w = 320, h = 240;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)25);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    if (double.Hypot(x - 160.0, y - 620.0) <= 500.0) buf[y * w + x] = 230;
            WriteGray8Png(bigArcPath, w, h, buf);
        }
        var bigArcProg = new MeasurementProgram
        {
            Name = "Batch4-大半径圆弧精确包围盒",
            Items =
            [
                new MeasurementItem
                {
                    Id = "arc-r500", Name = "R500大圆弧", Kind = MeasurementKind.Arc,
                    CaliperCount = 32, EdgeThreshold = 20, MeasureSelect = "all", EvaluateTolerance = false,
                    Roi = new() { CenterX = 160, CenterY = 620, Radius = 500, StartAngleDegrees = 78, EndAngleDegrees = 102, SearchWidth = 12 }
                }
            ]
        };
        var bigArcRun = await _engine.RunAsync(bigArcProg, bigArcPath);
        var bigArcRes = bigArcRun.Items.Single(i => i.ItemId == "arc-r500");
        Require(bigArcRes.Verdict == "OK" && bigArcRes.Value is double bigArcR && Math.Abs(bigArcR - 500.0) < 20.0,
            $"F-P1-10 大半径局部圆弧被整圆判界误拒：Verdict={bigArcRes.Verdict}, R={bigArcRes.Value}, Msg={bigArcRes.Message}");

        // 4. F-P1-11 + F-P1-25: Calibrated world-space circle fit & world-space burr check under k1=-0.35 corner distortion
        var b4DistCal = new CalibrationSettings
        {
            Method = "camera", Unit = "mm", ImageWidth = 640, ImageHeight = 480,
            CameraModel = "area_scan_brown",
            CameraParameters = [600.0, 600.0, 320.0, 240.0, -0.35, 0.05, 0.0, 0.0, 0.0],
            WorldInCameraPose = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 100.0],
            PlaneZ = 0.0
        };
        var b4CornerCircPath = Path.Combine(dir, "dist-corner-r12-clean.png");
        ImagePoint cornerCircImgCenter;
        {
            const int w = 640, h = 480;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)25);
            using var cam = new QTuple();
            cam.Append("area_scan_brown");
            foreach (var v in b4DistCal.CameraParameters) cam.Append(v);
            cam.Append((long)w); cam.Append((long)h);
            using var mat = new QTuple();
            foreach (var v in b4DistCal.WorldInCameraPose) mat.Append(v);
            QOperatorSet.HomMat3dToPose(mat, out var pose);
            using (pose)
            {
                using var cwX = new QTuple(); cwX.Append(-24.0);
                using var cwY = new QTuple(); cwY.Append(-18.0);
                using var cwZ = new QTuple(); cwZ.Append(0.0);
                QOperatorSet.Project3dPointPose(cwX, cwY, cwZ, pose, cam, out var cRow, out var cCol);
                using (cRow) using (cCol) cornerCircImgCenter = new ImagePoint(cCol.GetDouble(0), cRow.GetDouble(0));

                int x0 = Math.Max(0, (int)cornerCircImgCenter.X - 95), x1 = Math.Min(w - 1, (int)cornerCircImgCenter.X + 95);
                int y0 = Math.Max(0, (int)cornerCircImgCenter.Y - 95), y1 = Math.Min(h - 1, (int)cornerCircImgCenter.Y + 95);
                using var rArr = new QTuple(); using var cArr = new QTuple();
                for (var py = y0; py <= y1; py++)
                    for (var px = x0; px <= x1; px++) { rArr.Append((double)py); cArr.Append((double)px); }
                QOperatorSet.ImagePointsToWorldPlane(rArr, cArr, cam, pose, 0.0, out var wxs, out var wys);
                using (wxs) using (wys)
                {
                    var k = 0;
                    for (var py = y0; py <= y1; py++)
                        for (var px = x0; px <= x1; px++, k++)
                            if (double.Hypot(wxs.GetDouble(k) - (-24.0), wys.GetDouble(k) - (-18.0)) <= 12.0)
                                buf[py * w + px] = 230;
                }
            }
            WriteGray8Png(b4CornerCircPath, w, h, buf);
        }
        var b4DistProg = new MeasurementProgram
        {
            Name = "Batch4-畸变角区世界空间拟合与毛刺",
            Calibration = b4DistCal,
            Items =
            [
                new MeasurementItem
                {
                    Id = "c-dist-burr", Name = "畸变角区无毛刺圆", Kind = MeasurementKind.Circle, ValueMode = "diameter",
                    CaliperCount = 48, EdgeThreshold = 20, FitMethod = "huber", OutlierDistanceThreshold = 1.5,
                    EnableBurrCheck = true, BurrThresholdPx = 2.0, BurrMinCount = 1,
                    Nominal = 24.0, LowerTolerance = -0.35, UpperTolerance = 0.35, EvaluateTolerance = true,
                    Roi = new() { CenterX = cornerCircImgCenter.X, CenterY = cornerCircImgCenter.Y, Radius = 63, SearchWidth = 18 }
                }
            ]
        };
        var b4DistRun = await _engine.RunAsync(b4DistProg, b4CornerCircPath);
        var b4DistRes = b4DistRun.Items.Single(i => i.ItemId == "c-dist-burr");
        Require(b4DistRes.Verdict == "OK" && b4DistRes.BurrCount == 0 &&
                b4DistRes.Value is double b4DistDia && Math.Abs(b4DistDia - 24.0) < 0.30,
            $"F-P1-11/25 畸变角区世界空间圆拟合或毛刺检查异常：Verdict={b4DistRes.Verdict}, Dia={b4DistRes.Value}mm, BurrCount={b4DistRes.BurrCount}, Msg={b4DistRes.Message}");

        // 5. F-P1-12: Per-caliper hitCalipers coverage check rejects sparse multi-edge noise cluster
        var sparseNoisePath = Path.Combine(dir, "sparse-multiedge-noise.png");
        {
            const int w = 300, h = 200;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)25);
            // 4 alternating bright stripes ONLY in x in [58..82] (~4 calipers out of 40, producing ~24 edge points!)
            for (var y = 0; y < h; y++)
                for (var x = 58; x <= 82; x++)
                    if (y is (>= 80 and <= 85) or (>= 92 and <= 97) or (>= 104 and <= 109) or (>= 116 and <= 121))
                        buf[y * w + x] = 230;
            WriteGray8Png(sparseNoisePath, w, h, buf);
        }
        var covProg = new MeasurementProgram
        {
            Name = "Batch4-按命中卡尺数校验覆盖率",
            Items =
            [
                new MeasurementItem
                {
                    Id = "l-sparse", Name = "稀疏杂波直线", Kind = MeasurementKind.Line,
                    MeasureSelect = "all", CaliperCount = 40, MinCoverage = 0.35, EdgeThreshold = 20, EvaluateTolerance = false,
                    Roi = new() { X1 = 50, Y1 = 100, X2 = 250, Y2 = 100, SearchWidth = 28 },
                    Masks = [new MaskRect { X1 = 10, Y1 = 10, X2 = 14, Y2 = 14 }] // enters MeasureWithPrioritySelection
                }
            ]
        };
        var covRun = await _engine.RunAsync(covProg, sparseNoisePath);
        var covRes = covRun.Items.Single(i => i.ItemId == "l-sparse");
        Require(covRes.Verdict == "未测出",
            $"F-P1-12 仅 ~4/40 道卡尺命中的多边缘杂波绕过了 35% 覆盖率校验：Verdict={covRes.Verdict}");

        // 6. F-P1-13: MeasurePoint lateral SearchWidth/2 envelope check AND Masks filtering
        var ptImgPath = Path.Combine(dir, "point-two-edges.png");
        {
            const int w = 260, h = 160;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)25);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    if ((x >= 95 && x <= 110) || x >= 165) buf[y * w + x] = 230;
            WriteGray8Png(ptImgPath, w, h, buf);
        }
        var ptProg = new MeasurementProgram
        {
            Name = "Batch4-边缘点侧向边界与掩膜",
            Items =
            [
                new MeasurementItem
                {
                    Id = "pt-oob", Name = "侧向超界点", Kind = MeasurementKind.Point, EdgeThreshold = 20,
                    Roi = new() { X1 = 40, Y1 = 6, X2 = 200, Y2 = 6, SearchWidth = 40 }
                },
                new MeasurementItem
                {
                    Id = "pt-masked", Name = "掩膜跳过首边点", Kind = MeasurementKind.Point,
                    EdgeThreshold = 20, EdgeTransition = "positive", MeasureSelect = "first",
                    Roi = new() { X1 = 60, Y1 = 80, X2 = 210, Y2 = 80, SearchWidth = 10 },
                    Masks = [new MaskRect { X1 = 85, Y1 = 60, X2 = 120, Y2 = 100 }]
                }
            ]
        };
        var ptRun = await _engine.RunAsync(ptProg, ptImgPath);
        var ptOob = ptRun.Items.Single(i => i.ItemId == "pt-oob");
        var ptMasked = ptRun.Items.Single(i => i.ItemId == "pt-masked");
        Require(ptOob.Verdict == "未测出", $"F-P1-13 边缘点忽略 SearchWidth/2 侧向越界未拦截：Verdict={ptOob.Verdict}");
        Require(ptMasked.Verdict != "未测出" && ptMasked.Geometry.Count == 1 && Math.Abs(ptMasked.Geometry[0].X - 165.0) < 2.0,
            $"F-P1-13 边缘点未跳过掩膜区：Verdict={ptMasked.Verdict}, X={ptMasked.Geometry.FirstOrDefault()?.X:0.##} (期望≈165px)");

        // 7. F-P1-14 + F-P1-15: EvaluateMinimumZone rejects failed upstream & Datum failure invalidates LinearPitch(angle)
        var guardProg = new MeasurementProgram
        {
            Name = "Batch4-上游失败与基准失效作废",
            Datum = new DatumSettings { Enabled = true, Mode = "line", LineItemId = "fail-line" },
            Items =
            [
                new MeasurementItem
                {
                    Id = "fail-line", Name = "失败直边", Kind = MeasurementKind.Line,
                    CaliperCount = 16, EdgeThreshold = 250, EvaluateTolerance = false,
                    Roi = new() { X1 = 60, Y1 = 80, X2 = 200, Y2 = 80, SearchWidth = 10 }
                },
                new MeasurementItem
                {
                    Id = "mz-from-fail", Name = "引用失败直线的直线度", Kind = MeasurementKind.Straightness,
                    ReferenceA = "fail-line", EvaluateTolerance = false
                },
                new MeasurementItem
                {
                    Id = "lp-ang-nodatum", Name = "失基准节距角", Kind = MeasurementKind.LinearPitch,
                    PitchPattern = "all", PitchMeasureType = "angle", EdgeTransition = "all", EdgeThreshold = 20, EvaluateTolerance = false,
                    Roi = new() { X1 = 60, Y1 = 80, X2 = 210, Y2 = 80, SearchWidth = 12 }
                }
            ]
        };
        var guardRun = await _engine.RunAsync(guardProg, ptImgPath);
        Require(guardRun.Items.Single(i => i.ItemId == "mz-from-fail").Verdict == "未测出",
            "F-P1-14 最小区域评定绕过失败上游要素误报 OK。");
        Require(guardRun.Items.Single(i => i.ItemId == "lp-ang-nodatum").Verdict == "未测出",
            "F-P1-15 基准建立失败时 LinearPitch(angle) 未作废。");

        // 8. F-P1-16: Clamped partial-arc min distance + ValueOffset does not pollute derived geometry
        var arcDistProg = new MeasurementProgram
        {
            Name = "Batch4-圆弧约束距与偏置隔离",
            Calibration = new CalibrationSettings
            {
                Method = "affine", Unit = "mm", ImageWidth = 320, ImageHeight = 260,
                ImagePoints = [new(0, 0), new(100, 0), new(0, 100)],
                WorldPoints = [new(0, 0), new(10.0, 0), new(0, 10.0)]
            },
            Items =
            [
                new MeasurementItem
                {
                    Id = "arc-90", Name = "90度弧", Kind = MeasurementKind.Arc, ManualMeasurement = true, EvaluateTolerance = false,
                    Roi = new() { CenterX = 200, CenterY = 180, Radius = 50, StartAngleDegrees = 0, EndAngleDegrees = 90 }
                },
                new MeasurementItem
                {
                    Id = "pt-left", Name = "左侧点", Kind = MeasurementKind.Point, ManualMeasurement = true,
                    Roi = new() { X1 = 100, Y1 = 180, X2 = 100, Y2 = 180 }
                },
                new MeasurementItem
                {
                    Id = "d-arc-min", Name = "弧到点最小距", Kind = MeasurementKind.Distance,
                    ReferenceA = "arc-90", ReferenceB = "pt-left", ValueMode = "minimum", EvaluateTolerance = false
                },
                new MeasurementItem
                {
                    Id = "c-off", Name = "带偏置圆", Kind = MeasurementKind.Circle, ManualMeasurement = true,
                    ValueMode = "diameter", ValueOffset = 5.0, EvaluateTolerance = false,
                    Roi = new() { CenterX = 200, CenterY = 180, Radius = 50 }
                },
                new MeasurementItem
                {
                    Id = "d-off-min", Name = "偏置圆最小距", Kind = MeasurementKind.Distance,
                    ReferenceA = "c-off", ReferenceB = "pt-left", ValueMode = "minimum", EvaluateTolerance = false
                }
            ]
        };
        var arcDistRun = await _engine.RunAsync(arcDistProg, irlsImgPath);
        var dArcMin = arcDistRun.Items.Single(i => i.ItemId == "d-arc-min").Value;
        var cOffVal = arcDistRun.Items.Single(i => i.ItemId == "c-off").Value;
        var dOffMin = arcDistRun.Items.Single(i => i.ItemId == "d-off-min").Value;
        // 90° arc [0..90] at (20,18)mm R=5mm to point (10,18)mm -> closest point is top endpoint (20,13)mm, dist = sqrt(10^2+5^2) = 11.1803mm (NOT 5.0mm!)
        Require(dArcMin is double dam && Math.Abs(dam - Math.Sqrt(125.0)) < 0.05,
            $"F-P1-16 90°圆弧最小距取了弧外幽灵点：实得={dArcMin}mm (期望=11.180mm，旧版=5.0mm)");
        Require(cOffVal is double cov && Math.Abs(cov - 15.0) < 0.05 && dOffMin is double dom && Math.Abs(dom - 5.0) < 0.05,
            $"F-P1-16 ValueOffset 污染了衍生圆半径：圆示值={cOffVal}mm，最小距={dOffMin}mm (期望=5.0mm)");

        // 9. F-P1-18: Small R=10px @ 90° fillet accepted by CornerRadius (not falsely rejected as chamfer)
        var fillet10Path = Path.Combine(dir, "fillet-r10.png");
        {
            const int w = 240, h = 240;
            var buf = new byte[w * h];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var inside = 0;
                    for (var sy = 0; sy < 4; sy++)
                        for (var sx = 0; sx < 4; sx++)
                        {
                            var px = x + (sx + 0.5) * 0.25;
                            var py = y + (sy + 0.5) * 0.25;
                            if (px < 40.0 || px > 180.0 || py < 40.0 || py > 180.0) continue;
                            // Exact continuous R=10.0px fillet tangent to x=180 and y=40 (center at 170, 50)
                            if (px > 170.0 && py < 50.0 && double.Hypot(px - 170.0, py - 50.0) > 10.0) continue;
                            inside++;
                        }
                    buf[y * w + x] = (byte)(25 + inside * 207 / 16);
                }
            WriteGray8Png(fillet10Path, w, h, buf);
        }
        var filletProg = new MeasurementProgram
        {
            Name = "Batch4-小R10圆角防误杀",
            Items =
            [
                new MeasurementItem { Id = "f-top", Name = "顶边", Kind = MeasurementKind.Line, CaliperCount = 24, EdgeThreshold = 20, EvaluateTolerance = false, Roi = new() { X1 = 55, Y1 = 40, X2 = 150, Y2 = 40, SearchWidth = 10 } },
                new MeasurementItem { Id = "f-right", Name = "右边", Kind = MeasurementKind.Line, CaliperCount = 24, EdgeThreshold = 20, EvaluateTolerance = false, Roi = new() { X1 = 180, Y1 = 70, X2 = 180, Y2 = 165, SearchWidth = 10 } },
                new MeasurementItem { Id = "f-r10", Name = "R10圆角", Kind = MeasurementKind.CornerRadius, ReferenceA = "f-top", ReferenceB = "f-right", EvaluateTolerance = false }
            ]
        };
        var filletRun = await _engine.RunAsync(filletProg, fillet10Path);
        var filletRes = filletRun.Items.Single(i => i.ItemId == "f-r10");
        Require(filletRes.Verdict == "OK" && filletRes.Value is double fR && Math.Abs(fR - 10.0) < 1.8,
            $"F-P1-18 小半径 R10px 圆角被固定矢高门槛误杀：Verdict={filletRes.Verdict}, R={filletRes.Value}, Msg={filletRes.Message}");

        // 10. F-P1-19: AreaPerimeter rejects open L-shape & computes true Shoelace area centroid
        var openLPath = Path.Combine(dir, "open-l-contour.png");
        {
            const int w = 240, h = 240;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)25);
            for (var y = 80; y < h; y++)
                for (var x = 80; x < w; x++)
                    buf[y * w + x] = 230;
            WriteGray8Png(openLPath, w, h, buf);
        }
        var openAreaProg = new MeasurementProgram
        {
            Name = "Batch4-开放轮廓面积拒判",
            Items =
            [
                new MeasurementItem
                {
                    Id = "area-open", Name = "开放L形面积", Kind = MeasurementKind.AreaPerimeter, ValueMode = "area",
                    EdgeThreshold = 25, EvaluateTolerance = false,
                    Roi = new() { X1 = 50, Y1 = 50, X2 = 200, Y2 = 200, SearchWidth = 10 }
                }
            ]
        };
        var openAreaRun = await _engine.RunAsync(openAreaProg, openLPath);
        Require(openAreaRun.Items.Single(i => i.ItemId == "area-open").Verdict == "未测出",
            "F-P1-19 开放 L 形轮廓被强行直弦闭合误算面积。");

        // 11. F-P1-20: Symmetry(pair-to-datum) captures tilted opposing slot walls
        var symTiltProg = new MeasurementProgram
        {
            Name = "Batch4-倾斜槽壁对称度",
            Items =
            [
                new MeasurementItem { Id = "sym-d", Name = "基准轴", Kind = MeasurementKind.Line, ManualMeasurement = true, Roi = new() { X1 = 80, Y1 = 150, X2 = 220, Y2 = 150 } },
                // Both walls centered on datum at x=150 (y=130 & y=170) yet tilted +2° -> dy = ±1.745px at x=100,200 -> Symmetry = 2*1.745 = 3.49px!
                new MeasurementItem { Id = "sym-w1", Name = "上槽壁", Kind = MeasurementKind.Line, ManualMeasurement = true, Roi = new() { X1 = 100, Y1 = 128.255, X2 = 200, Y2 = 131.745 } },
                new MeasurementItem { Id = "sym-w2", Name = "下槽壁", Kind = MeasurementKind.Line, ManualMeasurement = true, Roi = new() { X1 = 100, Y1 = 168.255, X2 = 200, Y2 = 171.745 } },
                new MeasurementItem { Id = "sym-pair", Name = "双壁对称度", Kind = MeasurementKind.Symmetry, ValueMode = "pair-to-datum", ReferenceA = "sym-w1", ReferenceB = "sym-w2", ReferenceC = "sym-d", EvaluateTolerance = false }
            ]
        };
        var symTiltRun = await _engine.RunAsync(symTiltProg, irlsImgPath);
        var symTiltVal = symTiltRun.Items.Single(i => i.ItemId == "sym-pair").Value;
        Require(symTiltVal is double stv && Math.Abs(stv - 3.49) < 0.2,
            $"F-P1-20 倾斜槽壁双要素对称度漏检偏斜：实得={symTiltVal}px (期望≈3.49px，旧版=0.0px)");

        // 12. F-P1-21 + F-P1-22: Tangency on calibrated PeakCircle(MIC) & GaugeLine(width) outer-span on hollow ring
        var ringImgPath = Path.Combine(dir, "hollow-ring-id40-od100.png");
        {
            const int w = 260, h = 260;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)25);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var d = double.Hypot(x - 130.0, y - 130.0);
                    // Slightly oval inner wall (to trigger >1% LSQ residual!) inside R=50 OD
                    var dOval = Math.Sqrt(Math.Pow((x - 130.0) / 22.0, 2) + Math.Pow((y - 130.0) / 20.0, 2));
                    if (d <= 50.0 && dOval >= 1.0) buf[y * w + x] = 230;
                }
            WriteGray8Png(ringImgPath, w, h, buf);
        }
        var ringProg = new MeasurementProgram
        {
            Name = "Batch4-包络圆相切与规线外跨距",
            Calibration = new CalibrationSettings
            {
                Method = "affine", Unit = "mm", ImageWidth = 260, ImageHeight = 260,
                ImagePoints = [new(0, 0), new(100, 0), new(0, 100)],
                WorldPoints = [new(0, 0), new(10.0, 0), new(0, 10.0)]
            },
            Items =
            [
                new MeasurementItem
                {
                    Id = "pk-mic", Name = "椭圆孔MIC", Kind = MeasurementKind.PeakCircle, ValueMode = "maximum-inscribed",
                    CaliperCount = 48, EdgeThreshold = 20, EdgeTransition = "positive", MeasureSelect = "first",
                    MicAccuracy = 0.01, EvaluateTolerance = false,
                    Roi = new() { CenterX = 130, CenterY = 130, Radius = 21, SearchWidth = 8 }
                },
                new MeasurementItem
                {
                    Id = "pt-ext", Name = "外点", Kind = MeasurementKind.Point, ManualMeasurement = true,
                    Roi = new() { X1 = 220, Y1 = 130, X2 = 220, Y2 = 130 }
                },
                new MeasurementItem
                {
                    Id = "tan-mic", Name = "MIC切线", Kind = MeasurementKind.TangentLine,
                    ReferenceA = "pk-mic", ReferenceB = "pt-ext", SolutionIndex = 0, EvaluateTolerance = false
                },
                new MeasurementItem
                {
                    Id = "gl-ring", Name = "空心环规线总宽", Kind = MeasurementKind.GaugeLine, ValueMode = "width",
                    ConstructionRadius = 0, EdgeThreshold = 20, EvaluateTolerance = false,
                    Roi = new() { X1 = 60, Y1 = 130, X2 = 200, Y2 = 130, SearchWidth = 6 }
                }
            ]
        };
        var ringRun = await _engine.RunAsync(ringProg, ringImgPath);
        var tanMicRes = ringRun.Items.Single(i => i.ItemId == "tan-mic");
        var glRingRes = ringRun.Items.Single(i => i.ItemId == "gl-ring");
        Require(tanMicRes.Verdict is "OK" or "参考",
            $"F-P1-21 标定椭圆孔 PeakCircle(MIC) 构造切线失败：{tanMicRes.Verdict} / {tanMicRes.Message}");
        Require(glRingRes.Verdict == "OK" && glRingRes.Value is double glW && Math.Abs(glW - 10.0) < 0.35,
            $"F-P1-22 空心环测量仪线宽度误测单壁厚：实得={glRingRes.Value}mm (期望≈10.0mm，旧版≈2.9mm)");

        // 13. F-P1-23: LinearPitch(angle) detects true 15°-tilted parallel teeth instead of constant 0° ROI angle
        var tiltTeethPath = Path.Combine(dir, "tilted-15deg-teeth.png");
        {
            const int w = 320, h = 200;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)25);
            var rad = 15.0 * Math.PI / 180.0;
            var cos = Math.Cos(rad); var sin = Math.Sin(rad);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var s = x * cos + y * sin;
                    var phase = ((s % 40.0) + 40.0) % 40.0;
                    if (phase < 18.0) buf[y * w + x] = 230;
                }
            WriteGray8Png(tiltTeethPath, w, h, buf);
        }
        var tiltPitchProg = new MeasurementProgram
        {
            Name = "Batch4-倾斜15度直线节距角",
            Items =
            [
                new MeasurementItem
                {
                    Id = "lp-tilt15", Name = "15度齿面角", Kind = MeasurementKind.LinearPitch,
                    PitchPattern = "positive", PitchMeasureType = "angle",
                    ProfileSigma = 1.0, EdgeThreshold = 20, MinimumFeatureSpacing = 8.0, EvaluateTolerance = false,
                    Roi = new() { X1 = 40, Y1 = 100, X2 = 280, Y2 = 100, SearchWidth = 18 }
                }
            ]
        };
        var tiltPitchRun = await _engine.RunAsync(tiltPitchProg, tiltTeethPath);
        var tiltPitchRes = tiltPitchRun.Items.Single(i => i.ItemId == "lp-tilt15");
        Require(tiltPitchRes.Verdict == "OK" && tiltPitchRes.Value is double tpAng && Math.Abs(tpAng - 15.0) < 1.5,
            $"F-P1-23 倾斜 15° 齿面 LinearPitch(angle) 恒报 0°：Verdict={tiltPitchRes.Verdict}, Ang={tiltPitchRes.Value}° (期望≈15.0°)");

        // 14. F-P0-13 + F-P1-26: AutomaticMeasurement 20°-tilted orthogonal datum (zero transverse leak) & vertical-only datum parity
        var autoTiltPath = Path.Combine(dir, "auto-plate-20deg.png");
        {
            const int w = 520, h = 420;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)25);
            var ang = 20.0 * Math.PI / 180.0;
            var cos = Math.Cos(-ang); var sin = Math.Sin(-ang);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var lx = (x - 260.0) * cos - (y - 210.0) * sin;
                    var ly = (x - 260.0) * sin + (y - 210.0) * cos;
                    // Plate 280x130 with two circular holes strictly collinear along long axis at lx = -60 and +60, ly = 0
                    var inPlate = Math.Abs(lx) <= 140.0 && Math.Abs(ly) <= 65.0;
                    var inHole1 = double.Hypot(lx + 60.0, ly) <= 22.0;
                    var inHole2 = double.Hypot(lx - 60.0, ly) <= 22.0;
                    if (inPlate && !inHole1 && !inHole2) buf[y * w + x] = 230;
                }
            WriteGray8Png(autoTiltPath, w, h, buf);
        }
        var autoCal = new CalibrationSettings
        {
            Method = "affine", Unit = "mm", ImageWidth = 520, ImageHeight = 420,
            ImagePoints = [new(0, 0), new(100, 0), new(0, 100)],
            WorldPoints = [new(0, 0), new(10.0, 0), new(0, 10.0)]
        };
        var autoTiltRes = await _engine.AutomaticMeasureAsync(autoTiltPath, new AutomaticMeasurementOptions { Calibration = autoCal, IncludeCenterDistances = true });
        var pitchH = autoTiltRes.Measurement.Items.FirstOrDefault(i => autoTiltRes.ItemCategories.GetValueOrDefault(i.ItemId) == "pitch-h");
        var pitchV = autoTiltRes.Measurement.Items.FirstOrDefault(i => autoTiltRes.ItemCategories.GetValueOrDefault(i.ItemId) == "pitch-v");
        Require(pitchH is { Value: double phVal } && Math.Abs(phVal - 12.0) < 0.35,
            $"F-P0-13 倾斜 20° 工件横向孔距异常：pitchH={pitchH?.Value}mm (期望≈12.0mm)");
        Require(pitchV is null || (pitchV.Value is double pvVal && pvVal < 0.35),
            $"F-P0-13 倾斜 20° 工件非正交基准泄漏假纵向孔距：pitchV={pitchV?.Value}mm (旧版泄漏≈4.1mm)");
        // Replay exported auto program and verify zero jump on widths & pitches
        var autoReplay = await _engine.RunAsync(autoTiltRes.GeneratedProgram, autoTiltPath);
        var replayPitchH = autoReplay.Items.Single(i => i.ItemId == pitchH!.ItemId);
        Require(replayPitchH.Verdict == "OK" && replayPitchH.Value is double rph && Math.Abs(rph - pitchH!.Value!.Value) < 0.25,
            $"F-P0-13/26 自动测量导出程序回放与即时结果不一致：instant={pitchH?.Value}, replay={replayPitchH.Value}");

        // 15. F-P0-14 + F-P1-27: ArrayCopyService world-space Position target & mirror normal preservation + ExtremePoint flip
        var arrCalProg = new MeasurementProgram
        {
            Name = "Batch4-阵列世界靶点与镜像法向",
            Calibration = new CalibrationSettings
            {
                Method = "affine", Unit = "mm", ImageWidth = 600, ImageHeight = 400,
                ImagePoints = [new(0, 0), new(100, 0), new(0, 100)],
                WorldPoints = [new(0, 0), new(5.0, 0), new(0, 5.0)] // 0.05 mm/px
            },
            Items =
            [
                new MeasurementItem { Id = "ac-c", Name = "孔1", Kind = MeasurementKind.Circle, Roi = new() { CenterX = 200, CenterY = 100, Radius = 20 } },
                new MeasurementItem { Id = "ac-pos", Name = "位置度1", Kind = MeasurementKind.Position, ReferenceA = "ac-c", TargetX = 10.0, TargetY = 5.0 },
                new MeasurementItem { Id = "ac-l", Name = "竖直边", Kind = MeasurementKind.Line, EdgeTransition = "positive", Roi = new() { X1 = 100, Y1 = 80, X2 = 100, Y2 = 200, SearchWidth = 10 } },
                new MeasurementItem { Id = "ac-ep", Name = "最左点", Kind = MeasurementKind.ExtremePoint, ValueMode = "left", Roi = new() { X1 = 80, Y1 = 80, X2 = 140, Y2 = 160 } }
            ]
        };
        var linClones = ArrayCopyService.LinearArrayCopy(arrCalProg, ["ac-pos"], stepX: 100.0, stepY: 40.0, countX: 2, countY: 1);
        var clonedPos = linClones.Single(i => i.Kind == MeasurementKind.Position);
        // 100 px @ 0.05 mm/px = +5.0 mm -> TargetX = 15.0 mm (NOT 110.0 mm!)
        Require(Math.Abs(clonedPos.TargetX - 15.0) < 1e-6 && Math.Abs(clonedPos.TargetY - 5.0) < 1e-6,
            $"F-P0-14 标定阵列复制将像素步距直接加到 mm 靶点：Target=({clonedPos.TargetX:0.###},{clonedPos.TargetY:0.###}) (期望=(15,5))");
        var mirClones = ArrayCopyService.MirrorCopy(arrCalProg, ["ac-l", "ac-ep", "ac-pos"], horizontal: true, axisCoord: 300.0);
        var mirLine = mirClones.Single(i => i.Kind == MeasurementKind.Line);
        var mirEp = mirClones.Single(i => i.Kind == MeasurementKind.ExtremePoint);
        var mirPos = mirClones.Single(i => i.Kind == MeasurementKind.Position);
        // Original line (100,80)->(100,200) has N=(-1,0); mirrored across X=300 must swap endpoints to (500,200)->(500,80) so N'=(+1,0)=Mirror(N)!
        var mirNx = -(mirLine.Roi.Y2 - mirLine.Roi.Y1);
        Require(mirNx > 0, $"F-P1-27 水平镜像直线未交换端点导致扫边法向反转：({mirLine.Roi.X1},{mirLine.Roi.Y1})->({mirLine.Roi.X2},{mirLine.Roi.Y2})");
        Require(mirEp.ValueMode == "right", $"F-P1-27 水平镜像 ExtremePoint 未翻转 left->right：实际={mirEp.ValueMode}");
        Require(Math.Abs(mirPos.TargetX - 20.0) < 1e-6 && Math.Abs(mirPos.TargetY - 5.0) < 1e-6,
            $"F-P0-14 水平镜像世界靶点异常：Target=({mirPos.TargetX:0.###},{mirPos.TargetY:0.###}) (期望=(20,5))");

        // 16. F-P1-28 + F-P1-29 + F-P1-30: FormulaEvaluator precedence/domain, Integration unit check, MSA %EV diagnostics
        var negPow = FormulaEvaluator.Evaluate("-2^2", _ => 0);
        var parPow = FormulaEvaluator.Evaluate("(-2)^2", _ => 0);
        var fracPow = FormulaEvaluator.Evaluate("2^-3", _ => 0);
        Require(Math.Abs(negPow - (-4.0)) < 1e-12 && Math.Abs(parPow - 4.0) < 1e-12 && Math.Abs(fracPow - 0.125) < 1e-12,
            $"F-P1-28 幂运算与一元负号优先级错误：-2^2={negPow}, (-2)^2={parPow}, 2^-3={fracPow}");
        var tan90Threw = false; try { FormulaEvaluator.Evaluate("Tan(90)", _ => 0); } catch { tan90Threw = true; }
        var asinThrew = false; try { FormulaEvaluator.Evaluate("Asin(1.2)", _ => 0); } catch { asinThrew = true; }
        var nanMaxThrew = false; try { FormulaEvaluator.Evaluate("Max(\"A\", 1)", _ => double.NaN); } catch { nanMaxThrew = true; }
        Require(tan90Threw && asinThrew && nanMaxThrew,
            $"F-P1-28 异常域未拦截：tan90={tan90Threw}, asin={asinThrew}, nanMax={nanMaxThrew}");

        // F-P1-29: Integration cross-formula rejects mixing mm and px
        var unitPlan = new IntegrationPlan
        {
            Name = "Batch4-单位冲突校验",
            Entries =
            [
                new IntegrationEntry { Id = "e1", Name = "工步mm", Enabled = true },
                new IntegrationEntry { Id = "e2", Name = "工步px", Enabled = true }
            ],
            CrossFormulas = [new IntegrationFormula { Id = "cf1", Name = "混单位和", Formula = "\"工步mm.宽\" + \"工步px.宽\"", EvaluateTolerance = false }]
        };
        var unitSteps = new List<IntegrationStepResult>
        {
            new() { EntryId = "e1", ProgramName = "工步mm", Result = new RunResult { Verdict = "OK", Unit = "mm", Located = true, Items = [new ItemResult { ItemId = "w", Name = "宽", Value = 10.0, Unit = "mm", Verdict = "OK" }] } },
            new() { EntryId = "e2", ProgramName = "工步px", Result = new RunResult { Verdict = "OK", Unit = "px", Located = true, Items = [new ItemResult { ItemId = "w", Name = "宽", Value = 200.0, Unit = "px", Verdict = "OK" }] } }
        };
        var unitConsolidation = IntegrationExecutor.ConsolidateSteps(unitPlan, unitSteps);
        var cfRes = unitConsolidation.Summary.Items.Single(i => i.ItemId == "cross/cf1");
        Require(cfRes.Verdict == "未测出" && cfRes.Message.Contains("单位", StringComparison.Ordinal),
            $"F-P1-29 跨程序公式未拦截 mm+px 混用：Verdict={cfRes.Verdict}, Val={cfRes.Value}, Msg={cfRes.Message}");

        // F-P1-30: Unilateral GD&T span (0..0.10, NOT 0.20) + MSA %EV = 6σ/Tol (>30% -> 不稳定)
        var gdtVals = new[] { 0.010, 0.020, 0.032, 0.015, 0.025 }; // Range=0.022, StdDev=0.00856, 6σ=0.0514 -> %EV=51.4% (>30%)
        var diagSamples = gdtVals.Select((v, idx) => new DiagnosticRunSample(idx + 1, $"r{idx + 1}", new RunResult
        {
            Verdict = "OK",
            Items = [new ItemResult
            {
                ItemId = "rd1", Name = "圆度", Kind = MeasurementKind.Circularity, Value = v, Unit = "mm", Verdict = "OK",
                Nominal = 0.0, LowerLimit = 0.0, UpperLimit = 0.10, HasLowerLimit = false, HasUpperLimit = true,
                EdgePoints = Enumerable.Repeat(new ImagePoint(10, 10), 32).ToList()
            }]
        })).ToList();
        var diagSummary = MeasurementDiagnosticService.Analyze(diagSamples).Single(s => s.ItemId == "rd1");
        Require(diagSummary.StabilityGrade == "不稳定",
            $"F-P1-30 单侧 GD&T 6σ/Tol=51.4% 仍被低估为「{diagSummary.StabilityGrade}」而非「不稳定」");

        return new
        {
            TukeyLineY = lTukey.Geometry[0].Y,
            HuberCircleDiaPx = cHuber.Value,
            ReversedCombineLinePx = combRes.Value,
            LargeArcR500Px = bigArcRes.Value,
            DistortedCornerDiaMm = b4DistRes.Value,
            DistortedCornerBurrCount = b4DistRes.BurrCount,
            SparseNoiseRejected = covRes.Verdict == "未测出",
            MaskedPointX = ptMasked.Geometry[0].X,
            ArcClampedMinDistMm = dArcMin,
            OffsetIsolatedMinDistMm = dOffMin,
            SmallFilletR10Px = filletRes.Value,
            OpenContourAreaRejected = openAreaRun.Items.Single(i => i.ItemId == "area-open").Verdict == "未测出",
            TiltedSlotSymmetryPx = symTiltVal,
            CalibratedMicTangentOk = tanMicRes.Verdict is "OK" or "参考",
            HollowRingGaugeWidthMm = glRingRes.Value,
            Tilted15DegPitchAngle = tiltPitchRes.Value,
            AutoTilt20PitchHMm = pitchH!.Value,
            AutoTilt20PitchVMm = pitchV?.Value ?? 0.0,
            ArrayClonedTargetXMm = clonedPos.TargetX,
            MirrorExtremePointMode = mirEp.ValueMode,
            FormulaNegPow = negPow,
            UnitMismatchRejected = cfRes.Verdict == "未测出",
            MsaUnilateralEvGrade = diagSummary.StabilityGrade
        };
    }

    private async Task<object> VerifyAlgorithmBatch3RegressionsAsync(string root)
    {
        static void Require(bool pass, string msg) { if (!pass) throw new InvalidOperationException(msg); }
        var dir = Path.Combine(root, "algo-batch3");
        Directory.CreateDirectory(dir);

        // 1. F-P0-10: Template scale (1.15x isotropic) propagates through fixture matrix AND circular ROI radius
        var refScalePath = Path.Combine(dir, "scale-ref-100.png");
        var liveScalePath = Path.Combine(dir, "scale-live-115.png");
        static void RenderScaledPart(string path, double cx, double cy, double scale)
        {
            const int w = 640, h = 360;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)25);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var lx = (x - cx) / scale;
                    var ly = (y - cy) / scale;
                    // Distinct asymmetric L-bracket around origin [-55..55] x [-65..65] with top-right cutout
                    var inL = lx >= -55 && lx <= 55 && ly >= -65 && ly <= 65 && !(lx > 0 && ly < 5);
                    // Offset circle at (+200, 0) with radius 40 px
                    var inCirc = double.Hypot(lx - 200.0, ly) <= 40.0;
                    if (inL || inCirc) buf[y * w + x] = 230;
                }
            WriteGray8Png(path, w, h, buf);
        }
        RenderScaledPart(refScalePath, 110.0, 180.0, 1.0);
        RenderScaledPart(liveScalePath, 130.0, 190.0, 1.15);

        var scaleProg = new MeasurementProgram
        {
            Name = "Batch3-模板缩放夹具透传",
            Template = new TemplateSettings
            {
                ScaleMode = "isotropic", EnableScaleSearch = true,
                ScaleMin = 0.85, ScaleMax = 1.25,
                AngleStartDegrees = -15, AngleExtentDegrees = 30,
                MinScore = 0.55
            },
            Items =
            [
                new MeasurementItem
                {
                    Id = "c-offset", Name = "偏心圆", Kind = MeasurementKind.Circle, ValueMode = "diameter",
                    CaliperCount = 36, EdgeThreshold = 20, EvaluateTolerance = false,
                    // Tight 10px search band: without scale propagation the 1.15x shifted circle (+30px center, +6px radius) completely misses!
                    Roi = new() { CenterX = 310, CenterY = 180, Radius = 40, SearchWidth = 10 }
                }
            ]
        };
        await _engine.TrainTemplateAsync(scaleProg, refScalePath, new MeasurementRoi { X1 = 35, Y1 = 95, X2 = 185, Y2 = 265 });
        var scaleRun = await _engine.RunAsync(scaleProg, liveScalePath);
        var scaleCircle = scaleRun.Items.Single(i => i.ItemId == "c-offset");
        Require(scaleRun.Located && scaleCircle.Verdict == "OK" &&
                scaleCircle.Value is double scDia && Math.Abs(scDia - 92.0) < 1.8,
            $"F-P0-10 1.15x 模板缩放夹具/圆ROI未透传：Located={scaleRun.Located}, Verdict={scaleCircle.Verdict}, Dia={scaleCircle.Value} (期望≈92.0px), Msg={scaleCircle.Message}");

        // 2. F-P0-11: Coupled 2D rigid Best-Fit ICP converges cleanly on shifted+rotated open L-shape and 10°-rotated closed rect
        // 2a. Open L-shape shifted (+18, -10) px and rotated +6°
        var lDxfPath = Path.Combine(dir, "open-l.dxf");
        File.WriteAllText(lDxfPath,
            "0\nSECTION\n2\nENTITIES\n" +
            "0\nLINE\n8\n0\n10\n100\n20\n100\n11\n280\n21\n100\n" +
            "0\nLINE\n8\n0\n10\n100\n20\n100\n11\n100\n21\n260\n" +
            "0\nENDSEC\n0\nEOF\n",
            new System.Text.UTF8Encoding(false));
        var lImgPath = Path.Combine(dir, "open-l-shifted-rot6.png");
        {
            const int w = 400, h = 340;
            var buf = new byte[w * h];
            var ang = 6.0 * Math.PI / 180.0;
            var cos = Math.Cos(-ang); var sin = Math.Sin(-ang);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var inside = 0;
                    for (var sy = 0; sy < 4; sy++)
                        for (var sx = 0; sx < 4; sx++)
                        {
                            var px = x + (sx + 0.5) * 0.25 - 18.0 - 150.0;
                            var py = y + (sy + 0.5) * 0.25 + 10.0 - 150.0;
                            var rx = px * cos - py * sin + 150.0;
                            var ry = px * sin + py * cos + 150.0;
                            if (rx >= 100.0 && ry >= 100.0) inside++;
                        }
                    buf[y * w + x] = (byte)(25 + inside * 205 / 16);
                }
            WriteGray8Png(lImgPath, w, h, buf);
        }
        var lProg = new MeasurementProgram
        {
            Name = "Batch3-ICP开放L形",
            CadOverlay = new CadOverlaySettings { Enabled = true, Visible = true, DxfPath = lDxfPath, Scale = 1.0, OffsetX = 0, OffsetY = 0, RotationDegrees = 0, FlipY = false },
            Items =
            [
                new MeasurementItem
                {
                    Id = "prof-l", Name = "L形最佳匹配", Kind = MeasurementKind.Profile, ValueMode = "best-fit",
                    EdgeSigma = 1.0, EdgeThreshold = 25, EvaluateTolerance = false,
                    Roi = new() { X1 = 80, Y1 = 60, X2 = 255, Y2 = 215, SearchWidth = 15 }
                }
            ]
        };
        var lRun = await _engine.RunAsync(lProg, lImgPath);
        var lRes = lRun.Items.Single(i => i.ItemId == "prof-l");
        Require(lRes.Verdict == "OK" && lRes.Value is double lProfErr && lProfErr < 1.2,
            $"F-P0-11 开放 L 形 (+18,-10,6°) Best-Fit ICP 未收敛：Verdict={lRes.Verdict}, Profile={lRes.Value} px (期望<1.2px), Msg={lRes.Message}");

        // 2b. Closed 180x90 rectangle rotated +10° and shifted (+10, -8) px
        var rectDxfPath = Path.Combine(dir, "closed-rect.dxf");
        File.WriteAllText(rectDxfPath,
            "0\nSECTION\n2\nENTITIES\n" +
            "0\nLWPOLYLINE\n8\n0\n90\n4\n70\n1\n" +
            "10\n110\n20\n115\n10\n290\n20\n115\n10\n290\n20\n205\n10\n110\n20\n205\n" +
            "0\nENDSEC\n0\nEOF\n",
            new System.Text.UTF8Encoding(false));
        var rectImgPath = Path.Combine(dir, "closed-rect-rot10.png");
        {
            const int w = 400, h = 320;
            var buf = new byte[w * h];
            var ang = 10.0 * Math.PI / 180.0;
            var cos = Math.Cos(-ang); var sin = Math.Sin(-ang);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var inside = 0;
                    for (var sy = 0; sy < 4; sy++)
                        for (var sx = 0; sx < 4; sx++)
                        {
                            var px = x + (sx + 0.5) * 0.25 - 10.0 - 200.0;
                            var py = y + (sy + 0.5) * 0.25 + 8.0 - 160.0;
                            var rx = px * cos - py * sin + 200.0;
                            var ry = px * sin + py * cos + 160.0;
                            if (rx >= 110.0 && rx <= 290.0 && ry >= 115.0 && ry <= 205.0) inside++;
                        }
                    buf[y * w + x] = (byte)(25 + inside * 205 / 16);
                }
            WriteGray8Png(rectImgPath, w, h, buf);
        }
        var rectProg = new MeasurementProgram
        {
            Name = "Batch3-ICP闭合矩形10度",
            CadOverlay = new CadOverlaySettings { Enabled = true, Visible = true, DxfPath = rectDxfPath, Scale = 1.0, OffsetX = 0, OffsetY = 0, RotationDegrees = 0, FlipY = false },
            Items =
            [
                new MeasurementItem
                {
                    Id = "prof-rect", Name = "矩形10度最佳匹配", Kind = MeasurementKind.Profile, ValueMode = "best-fit",
                    EdgeSigma = 1.0, EdgeThreshold = 25, EvaluateTolerance = false,
                    Roi = new() { X1 = 60, Y1 = 55, X2 = 345, Y2 = 265, SearchWidth = 15 }
                }
            ]
        };
        var rectRun = await _engine.RunAsync(rectProg, rectImgPath);
        var rectRes = rectRun.Items.Single(i => i.ItemId == "prof-rect");
        Require(rectRes.Verdict == "OK" && rectRes.Value is double rectProfErr && rectProfErr < 1.2,
            $"F-P0-11 闭合矩形 (+10,-8,10°) Best-Fit ICP 未收敛：Verdict={rectRes.Verdict}, Profile={rectRes.Value} px (期望<1.2px), Msg={rectRes.Message}");

        // 3. F-P0-12: World-space nominal DXF under severe barrel distortion (k1=-0.35) when shifted from center to FOV corner
        var distCal = new CalibrationSettings
        {
            Method = "camera",
            Unit = "mm",
            ImageWidth = 640,
            ImageHeight = 480,
            CameraModel = "area_scan_brown",
            CameraParameters = [600.0, 600.0, 320.0, 240.0, -0.35, 0.05, 0.0, 0.0, 0.0],
            WorldInCameraPose = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 100.0],
            PlaneZ = 0.0
        };
        var distRefPath = Path.Combine(dir, "dist-center-r10.png");
        var distCornerPath = Path.Combine(dir, "dist-corner-r10.png");
        void RenderDistortedWorldPart(string path, double worldShiftX, double worldShiftY)
        {
            const int w = 640, h = 480;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)25);
            using var cam = new QTuple();
            cam.Append("area_scan_brown");
            foreach (var v in distCal.CameraParameters) cam.Append(v);
            cam.Append((long)w); cam.Append((long)h);
            using var mat = new QTuple();
            foreach (var v in distCal.WorldInCameraPose) mat.Append(v);
            QOperatorSet.HomMat3dToPose(mat, out var pose);
            using (pose)
            {
                // Estimate pixel bounding box of the world part [worldShiftX-16 .. worldShiftX+30] x [worldShiftY-16 .. worldShiftY+16]
                var xs = new List<double>();
                var ys = new List<double>();
                for (var gy = -16.0; gy <= 16.0; gy += 8.0)
                    for (var gx = -16.0; gx <= 30.0; gx += 8.0)
                    {
                        xs.Add(worldShiftX + gx);
                        ys.Add(worldShiftY + gy);
                    }
                using var wxT = new QTuple(); using var wyT = new QTuple(); using var wzT = new QTuple();
                for (var i = 0; i < xs.Count; i++) { wxT.Append(xs[i]); wyT.Append(ys[i]); wzT.Append(0.0); }
                QOperatorSet.Project3dPointPose(wxT, wyT, wzT, pose, cam, out var pRows, out var pCols);
                int minX = w - 1, maxX = 0, minY = h - 1, maxY = 0;
                using (pRows) using (pCols)
                {
                    for (var i = 0; i < pRows.Count; i++)
                    {
                        var px = (int)Math.Floor(pCols.GetDouble(i));
                        var py = (int)Math.Floor(pRows.GetDouble(i));
                        if (px < minX) minX = px; if (px > maxX) maxX = px;
                        if (py < minY) minY = py; if (py > maxY) maxY = py;
                    }
                }
                minX = Math.Clamp(minX - 6, 0, w - 1); maxX = Math.Clamp(maxX + 6, 0, w - 1);
                minY = Math.Clamp(minY - 6, 0, h - 1); maxY = Math.Clamp(maxY + 6, 0, h - 1);

                var bw = maxX - minX + 1;
                var bh = maxY - minY + 1;
                using var rArr = new QTuple(); using var cArr = new QTuple();
                for (var py = minY; py <= maxY; py++)
                    for (var px = minX; px <= maxX; px++)
                    {
                        rArr.Append((double)py);
                        cArr.Append((double)px);
                    }
                QOperatorSet.ImagePointsToWorldPlane(rArr, cArr, cam, pose, 0.0, out var wxs, out var wys);
                using (wxs) using (wys)
                {
                    var k = 0;
                    for (var py = minY; py <= maxY; py++)
                        for (var px = minX; px <= maxX; px++, k++)
                        {
                            var lx = wxs.GetDouble(k) - worldShiftX;
                            var ly = wys.GetDouble(k) - worldShiftY;
                            // Zero-defect R=10.000mm circle at (0,0) + asymmetric L-block template at (+19, 0)
                            var inCirc = double.Hypot(lx, ly) <= 10.0;
                            var inBlock = lx >= 13.0 && lx <= 25.0 && ly >= -7.0 && ly <= 7.0 && !(lx > 19.0 && ly < 0.0);
                            if (inCirc || inBlock) buf[py * w + px] = 230;
                        }
                }
            }
            WriteGray8Png(path, w, h, buf);
        }
        RenderDistortedWorldPart(distRefPath, 0.0, 0.0);
        RenderDistortedWorldPart(distCornerPath, -24.0, -18.0);

        var circle10DxfPath = Path.Combine(dir, "circle-r10mm.dxf");
        File.WriteAllText(circle10DxfPath,
            "0\nSECTION\n2\nENTITIES\n0\nCIRCLE\n8\nCONTOUR\n10\n0.0\n20\n0.0\n40\n10.0\n0\nENDSEC\n0\nEOF\n",
            new System.Text.UTF8Encoding(false));

        var distProg = new MeasurementProgram
        {
            Name = "Batch3-畸变世界空间DXF轮廓度",
            Calibration = distCal,
            Template = new TemplateSettings
            {
                ScaleMode = "isotropic", EnableScaleSearch = true,
                ScaleMin = 0.78, ScaleMax = 1.15,
                AngleStartDegrees = -15, AngleExtentDegrees = 30,
                MinScore = 0.55
            },
            CadOverlay = new CadOverlaySettings
            {
                Enabled = true, Visible = true, DxfPath = circle10DxfPath,
                // At frame center (320, 240), R=10mm projects to 59.79px => Scale = 5.979 px/mm
                Scale = 5.979, OffsetX = 320.0, OffsetY = 240.0, RotationDegrees = 0.0, FlipY = false
            },
            Items =
            [
                new MeasurementItem
                {
                    Id = "prof-dist", Name = "畸变角区R10轮廓度", Kind = MeasurementKind.Profile, ValueMode = "best-fit",
                    EdgeSigma = 1.0, EdgeThreshold = 25, EvaluateTolerance = false,
                    Roi = new() { X1 = 248, Y1 = 168, X2 = 392, Y2 = 312, SearchWidth = 12 }
                }
            ]
        };
        await _engine.TrainTemplateAsync(distProg, distRefPath, new MeasurementRoi { X1 = 388, Y1 = 188, X2 = 482, Y2 = 292 });
        var distCornerRun = await _engine.RunAsync(distProg, distCornerPath);
        var distProfRes = distCornerRun.Items.Single(i => i.ItemId == "prof-dist");
        Require(distCornerRun.Located && distProfRes.Verdict == "OK" &&
                distProfRes.Value is double distProfMm && distProfMm < 0.25,
            $"F-P0-12 畸变角区世界空间 DXF 轮廓度虚高：Located={distCornerRun.Located}, Verdict={distProfRes.Verdict}, Profile={distProfRes.Value} mm (期望<0.25mm), Msg={distProfRes.Message}");

        // 4. F-P1-02: Fine DXF discretization + original layer preservation on advanced DXF (CIRCLE + bulged LWPOLYLINE + ELLIPSE + TITLEBLOCK)
        var advDxfPath = Path.Combine(dir, "advanced-layers-fine.dxf");
        File.WriteAllText(advDxfPath,
            "0\nSECTION\n2\nENTITIES\n" +
            // Standard Ø2.68mm circle on CONTOUR
            "0\nCIRCLE\n8\nCONTOUR\n10\n10.0\n20\n10.0\n40\n1.34\n" +
            // Bulged LWPOLYLINE forming an exact Ø2.68mm circle at (20, 10) on CONTOUR
            "0\nLWPOLYLINE\n8\nCONTOUR\n90\n2\n70\n1\n10\n18.66\n20\n10.0\n42\n1.0\n10\n21.34\n20\n10.0\n42\n1.0\n" +
            // ELLIPSE on CONTOUR
            "0\nELLIPSE\n8\nCONTOUR\n10\n35.0\n20\n10.0\n30\n0.0\n11\n5.0\n21\n0.0\n31\n0.0\n40\n0.6\n41\n0.0\n42\n6.2831853\n" +
            // TITLEBLOCK border on TITLEBLOCK
            "0\nLWPOLYLINE\n8\nTITLEBLOCK\n90\n4\n70\n1\n10\n0\n20\n0\n10\n50\n20\n0\n10\n50\n20\n30\n10\n0\n20\n30\n" +
            "0\nENDSEC\n0\nEOF\n",
            new System.Text.UTF8Encoding(false));
        var advDoc = await _engine.LoadDxfDocumentAsync(advDxfPath);
        var advLayerNames = advDoc.Layers.Select(l => l.Name).ToArray();
        Require(advLayerNames.Contains("CONTOUR") && advLayerNames.Contains("TITLEBLOCK") && !advLayerNames.Contains("CAD_XLD"),
            $"F-P1-02 高级 DXF 图层名丢失或被抹为 CAD_XLD：Layers=[{string.Join(",", advLayerNames)}]");
        var filteredAdv = DxfImporter.TransformToImage(advDoc, new CadOverlaySettings { Scale = 10.0, FlipY = false, ExcludedLayers = ["TITLEBLOCK"] });
        Require(filteredAdv.All(e => !string.Equals(e.Layer, "TITLEBLOCK", StringComparison.OrdinalIgnoreCase)) && filteredAdv.Count >= 3,
            $"F-P1-02 ExcludedLayers 未生效或实体丢失：count={filteredAdv.Count}");
        var stdCircleEnt = advDoc.Entities.FirstOrDefault(e => e.Kind == "circle" && Math.Abs(e.X1 - 10.0) < 0.01);
        Require(stdCircleEnt is not null && Math.Abs(stdCircleEnt.Radius - 1.34) < 1e-6,
            "F-P1-02 混合高级 DXF 中标准 CIRCLE 未保留解析圆几何。");
        var bulgedHoleEnt = advDoc.Entities.FirstOrDefault(e =>
            e.Kind == "polyline" && e.Layer == "CONTOUR" && e.Vertices.Count >= 16 &&
            Math.Abs(e.Vertices.Average(v => v.X) - 20.0) < 0.2 && Math.Abs(e.Vertices.Average(v => v.Y) - 10.0) < 0.2);
        Require(bulgedHoleEnt is not null, "F-P1-02 带凸度 LWPOLYLINE 小圆孔未被精细离散并保留在 CONTOUR 图层。");
        double maxChordRadErr = 0;
        for (var k = 1; k < bulgedHoleEnt!.Vertices.Count; k++)
        {
            var mx = 0.5 * (bulgedHoleEnt.Vertices[k - 1].X + bulgedHoleEnt.Vertices[k].X);
            var my = 0.5 * (bulgedHoleEnt.Vertices[k - 1].Y + bulgedHoleEnt.Vertices[k].Y);
            var err = Math.Abs(double.Hypot(mx - 20.0, my - 10.0) - 1.34);
            if (err > maxChordRadErr) maxChordRadErr = err;
        }
        Require(maxChordRadErr < 0.01,
            $"F-P1-02 Ø2.68mm 凸度圆孔弦高误差过大：{maxChordRadErr:0.####} mm (期望<0.01mm，旧版≈0.102mm)");

        // 5. F-P1-04: Consistent outward normals on LINE-based closed rectangle regardless of CAD drawing direction
        var lineRectDxfPath = Path.Combine(dir, "line-rect-same-dir.dxf");
        File.WriteAllText(lineRectDxfPath,
            "0\nSECTION\n2\nENTITIES\n" +
            // Top & Bottom BOTH drawn left->right; Left & Right BOTH drawn top->bottom
            "0\nLINE\n8\n0\n10\n100\n20\n100\n11\n260\n21\n100\n" +
            "0\nLINE\n8\n0\n10\n100\n20\n200\n11\n260\n21\n200\n" +
            "0\nLINE\n8\n0\n10\n100\n20\n100\n11\n100\n21\n200\n" +
            "0\nLINE\n8\n0\n10\n260\n20\n100\n11\n260\n21\n200\n" +
            "0\nENDSEC\n0\nEOF\n",
            new System.Text.UTF8Encoding(false));
        var oversizeImgPath = Path.Combine(dir, "line-rect-oversize3.png");
        {
            const int w = 360, h = 300;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)25);
            // Oversized by +3 px outward on ALL four sides: [97..263] x [97..203]
            for (var y = 97; y <= 203; y++)
                for (var x = 97; x <= 263; x++)
                    buf[y * w + x] = 230;
            WriteGray8Png(oversizeImgPath, w, h, buf);
        }
        var lineNormProg = new MeasurementProgram
        {
            Name = "Batch3-LINE一致外法向",
            CadOverlay = new CadOverlaySettings { Enabled = true, Visible = true, DxfPath = lineRectDxfPath, Scale = 1.0, OffsetX = 0, OffsetY = 0, RotationDegrees = 0, FlipY = false },
            Items =
            [
                new MeasurementItem
                {
                    Id = "prof-norm", Name = "四边外扩正偏验证", Kind = MeasurementKind.Profile, ValueMode = "fixed",
                    EdgeSigma = 1.0, EdgeThreshold = 25, EvaluateTolerance = false,
                    Roi = new() { X1 = 80, Y1 = 80, X2 = 280, Y2 = 220, SearchWidth = 12 }
                }
            ]
        };
        var lineNormRun = await _engine.RunAsync(lineNormProg, oversizeImgPath);
        var lineNormRes = lineNormRun.Items.Single(i => i.ItemId == "prof-norm");
        Require(lineNormRes.Verdict == "OK" && lineNormRes.ProfileMaxPositive > 2.0 && lineNormRes.ProfileMaxNegative > 1.5,
            $"F-P1-04 LINE 闭合矩形外法向符号反转：maxPos={lineNormRes.ProfileMaxPositive:0.###}, maxNeg={lineNormRes.ProfileMaxNegative:0.###} (四边外扩+3px应全为正偏!)");

        // 6. F-P1-05: Multi-template OBB deduplication preserves parallel 45°-rotated elongated parts inside each other's AABB
        var barRefPath = Path.Combine(dir, "bar-ref-0deg.png");
        var barTwo45Path = Path.Combine(dir, "bar-two-45deg.png");
        static bool InsideAsymBar(double lx, double ly) =>
            lx >= -100.0 && lx <= 100.0 && ly >= -18.0 && ly <= 18.0 && !(lx > 75.0 && ly < -4.0);
        {
            const int w = 420, h = 220;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)25);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    if (InsideAsymBar(x - 210.0, y - 110.0)) buf[y * w + x] = 230;
            WriteGray8Png(barRefPath, w, h, buf);
        }
        {
            const int w = 520, h = 520;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)25);
            var ang = 45.0 * Math.PI / 180.0;
            var cos = Math.Cos(-ang); var sin = Math.Sin(-ang);
            // Two parallel 200x36 bars at 45° separated by 64 px normal distance (28 px clear gap)
            // Center delta = (-45.25, +45.25) which falls strictly inside a 45° bar's 167x167 AABB (±83.5 px)!
            var centers = new (double Cx, double Cy)[] { (237.0, 237.0), (282.25, 282.25) };
            // Perpendicular to 45° axis (ux=0.707, uy=0.707) is (-0.707, +0.707):
            centers = [(237.0, 282.0), (282.25, 236.75)];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    foreach (var (cx, cy) in centers)
                    {
                        var dx = x - cx; var dy = y - cy;
                        var lx = dx * cos - dy * sin;
                        var ly = dx * sin + dy * cos;
                        if (InsideAsymBar(lx, ly)) { buf[y * w + x] = 230; break; }
                    }
                }
            WriteGray8Png(barTwo45Path, w, h, buf);
        }
        var barProg = new MeasurementProgram
        {
            Name = "Batch3-斜放长条工件",
            Template = new TemplateSettings
            {
                AngleStartDegrees = -180, AngleExtentDegrees = 360,
                MinScore = 0.55, MaxOverlap = 0.35
            },
            Items =
            [
                new MeasurementItem
                {
                    Id = "bar-top", Name = "长条上边", Kind = MeasurementKind.Line,
                    CaliperCount = 20, EdgeThreshold = 20, EvaluateTolerance = false,
                    Roi = new() { X1 = 125, Y1 = 92, X2 = 275, Y2 = 92, SearchWidth = 10 }
                }
            ]
        };
        await _engine.TrainTemplateAsync(barProg, barRefPath, new MeasurementRoi { X1 = 95, Y1 = 78, X2 = 325, Y2 = 142 });
        var barProgPath = Path.Combine(dir, "bar-45.fmprog");
        ProgramStorage.Save(barProg, barProgPath);
        var recPlan = new ModelRecognitionPlan
        {
            Name = "Batch3-OBB多件去重",
            MultiWorkpiece = true,
            MaxWorkpieces = 8,
            MaxOverlap = 0.35,
            SkipOutOfBoundsWorkpieces = true,
            Entries = [new ModelRecognitionEntry { Name = "斜放长条", ProgramPath = barProgPath, Enabled = true }]
        };
        var recRun = await _engine.RunRecognitionAsync(recPlan, barTwo45Path);
        Require(recRun.Located && recRun.Workpieces.Count == 2 && recRun.Verdict == "OK",
            $"F-P1-05 45°并行长条多件被 AABB 误删：Located={recRun.Located}, Count={recRun.Workpieces.Count} (期望=2), Verdict={recRun.Verdict}, Msg={recRun.Message}");

        return new
        {
            Scaled115OffsetCircleDiaPx = scaleCircle.Value,
            IcpOpenLProfilePx = lRes.Value,
            IcpClosedRect10DegProfilePx = rectRes.Value,
            DistortedCornerProfileMm = distProfRes.Value,
            AdvancedDxfLayers = advLayerNames,
            BulgedHoleChordErrMm = maxChordRadErr,
            LineRectMaxPosPx = lineNormRes.ProfileMaxPositive,
            LineRectMaxNegPx = lineNormRes.ProfileMaxNegative,
            Parallel45WorkpieceCount = recRun.Workpieces.Count
        };
    }

    private async Task<object> VerifyAlgorithmBatch2RegressionsAsync(string root)
    {
        static void Require(bool pass, string msg) { if (!pass) throw new InvalidOperationException(msg); }
        var dir = Path.Combine(root, "algo-batch2");
        Directory.CreateDirectory(dir);

        // 1. F-P0-02 + F-P0-08: Precision MIC rejects masked gap; PeakCircle washer no-sawtooth, upper bound, & gap rejection
        var washerPath = Path.Combine(dir, "washer-id90-od114.png");
        {
            const int w = 260, h = 260;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)25);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var r = double.Hypot(x - 130.0, y - 130.0);
                    // Bright washer ring: ID radius = 45 px (D=90), OD radius = 57 px (D=114)
                    if (r >= 45.0 && r <= 57.0) buf[y * w + x] = 230;
                }
            WriteGray8Png(washerPath, w, h, buf);
        }
        var borePath = Path.Combine(dir, "bore-d100.png");
        {
            const int w = 260, h = 260;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)230);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    if (double.Hypot(x - 130.0, y - 130.0) <= 50.0) buf[y * w + x] = 25;
            WriteGray8Png(borePath, w, h, buf);
        }
        // F-P0-02: Precision MIC with 30° mask MUST fail (no secant chord shrinkage)
        var maskedMicProg = new MeasurementProgram
        {
            Name = "Batch2-精密MIC掩膜拒判",
            Items =
            [
                new MeasurementItem
                {
                    Id = "mic-masked", Name = "掩膜精密MIC", Kind = MeasurementKind.Circle, ValueMode = "maximum-inscribed",
                    CaliperCount = 48, EdgeThreshold = 20, EdgeTransition = "positive", MeasureSelect = "first",
                    MicAccuracy = 0.01, EvaluateTolerance = false,
                    Roi = new() { CenterX = 130, CenterY = 130, Radius = 50, SearchWidth = 12 },
                    Masks = [new MaskRect { X1 = 165, Y1 = 110, X2 = 195, Y2 = 150 }]
                },
                new MeasurementItem
                {
                    Id = "mic-clean", Name = "完整精密MIC", Kind = MeasurementKind.Circle, ValueMode = "maximum-inscribed",
                    CaliperCount = 48, EdgeThreshold = 20, EdgeTransition = "positive", MeasureSelect = "first",
                    MicAccuracy = 0.01, EvaluateTolerance = false,
                    Roi = new() { CenterX = 130, CenterY = 130, Radius = 50, SearchWidth = 12 }
                }
            ]
        };
        var micRun = await _engine.RunAsync(maskedMicProg, borePath);
        var micMaskedRes = micRun.Items.Single(i => i.ItemId == "mic-masked");
        var micCleanRes = micRun.Items.Single(i => i.ItemId == "mic-clean");
        Require(micMaskedRes.Verdict == "未测出" && micMaskedRes.Message.Contains("屏蔽", StringComparison.Ordinal),
            $"F-P0-02 精密 MIC 未拒绝带掩膜缺口孔壁：Verdict={micMaskedRes.Verdict}, Val={micMaskedRes.Value}, Msg={micMaskedRes.Message}");
        Require(micCleanRes.Verdict == "OK" && micCleanRes.Value is double mcDia && Math.Abs(mcDia - 100.0) < 1.2,
            $"F-P0-02 完整精密 MIC 测量异常：Verdict={micCleanRes.Verdict}, Val={micCleanRes.Value}");

        // F-P0-08: PeakCircle on thin washer with default MeasureSelect="all" & wide SearchWidth=18 (both ID=45 & OD=57 visible!)
        var peakProg = new MeasurementProgram
        {
            Name = "Batch2-峰值圆双边防锯齿与缺口保护",
            Items =
            [
                new MeasurementItem
                {
                    Id = "pk-washer", Name = "垫圈内孔峰值圆", Kind = MeasurementKind.PeakCircle, ValueMode = "maximum-inscribed",
                    CaliperCount = 64, EdgeThreshold = 20, EdgeTransition = "all", MeasureSelect = "all",
                    MicAccuracy = 0.01, EvaluateTolerance = false,
                    Roi = new() { CenterX = 130, CenterY = 130, Radius = 45, SearchWidth = 18 }
                },
                new MeasurementItem
                {
                    Id = "pk-gap", Name = "大缺口峰值圆MIC", Kind = MeasurementKind.PeakCircle, ValueMode = "maximum-inscribed",
                    CaliperCount = 64, EdgeThreshold = 20, EdgeTransition = "all", MeasureSelect = "all",
                    MicAccuracy = 0.01, EvaluateTolerance = false,
                    Roi = new() { CenterX = 130, CenterY = 130, Radius = 45, SearchWidth = 18 },
                    Masks = [new MaskRect { X1 = 135, Y1 = 60, X2 = 220, Y2 = 200 }]
                }
            ]
        };
        var peakRun = await _engine.RunAsync(peakProg, washerPath);
        var pkWasher = peakRun.Items.Single(i => i.ItemId == "pk-washer");
        var pkGap = peakRun.Items.Single(i => i.ItemId == "pk-gap");
        Require(pkWasher.Verdict == "OK" && pkWasher.Value is double pkDia && Math.Abs(pkDia - 90.0) < 1.5 &&
                pkWasher.EdgePoints.Count <= 64 && pkWasher.ValueUpperBound is double pkUb && pkUb >= pkDia,
            $"F-P0-08 垫圈峰值圆锯齿/上界异常：Verdict={pkWasher.Verdict}, Val={pkWasher.Value}, Upper={pkWasher.ValueUpperBound}, Pts={pkWasher.EdgePoints.Count}");
        Require(pkGap.Verdict == "未测出" && pkGap.Message.Contains("缺口", StringComparison.Ordinal),
            $"F-P0-08 峰值圆 MIC 未拦截大缺口直弦截断：Verdict={pkGap.Verdict}, Val={pkGap.Value}, Msg={pkGap.Message}");

        // 2. F-P0-09: SolveMaxInscribedCircleFallback Polylabel containment & exact edge-distance accuracy on regular octagon & C-shape
        var fbMethod = typeof(MeasurementEngine).GetMethod("SolveMaxInscribedCircleFallback",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("未找到 SolveMaxInscribedCircleFallback 方法。");
        var octagon = Enumerable.Range(0, 8)
            .Select(k => new ImagePoint(100.0 * Math.Cos(Math.Tau * k / 8.0), 100.0 * Math.Sin(Math.Tau * k / 8.0)))
            .ToList();
        var octRes = ((ImagePoint Center, double Radius, double UpperRadius))fbMethod.Invoke(null, [octagon, 0.001])!;
        var expectedOctR = 100.0 * Math.Cos(Math.PI / 8.0); // 92.38795...
        Require(Math.Abs(octRes.Radius - expectedOctR) < 0.05 && double.Hypot(octRes.Center.X, octRes.Center.Y) < 0.05 &&
                octRes.UpperRadius >= octRes.Radius,
            $"F-P0-09 Polylabel 八边形内切圆精度异常：R={octRes.Radius:0.####} (期望 {expectedOctR:0.####}), C=({octRes.Center.X:0.###},{octRes.Center.Y:0.###})");

        // Non-convex C-shaped channel (inner wall R=30, outer wall R=40, opening 120° on right): true MIC radius <= 5.0 (NEVER diverges to infinity!)
        var cRing = new List<ImagePoint>();
        for (var deg = 60; deg <= 300; deg += 15)
            cRing.Add(new ImagePoint(40.0 * Math.Cos(deg * Math.PI / 180.0), 40.0 * Math.Sin(deg * Math.PI / 180.0)));
        for (var deg = 300; deg >= 60; deg -= 15)
            cRing.Add(new ImagePoint(30.0 * Math.Cos(deg * Math.PI / 180.0), 30.0 * Math.Sin(deg * Math.PI / 180.0)));
        var cRingRes = ((ImagePoint Center, double Radius, double UpperRadius))fbMethod.Invoke(null, [cRing, 0.01])!;
        Require(cRingRes.Radius > 3.5 && cRingRes.Radius < 5.5,
            $"F-P0-09 Polylabel 非凸开口 C 形通道越界/发散：R={cRingRes.Radius:0.###} (期望≈5.0)");

        // 3. F-P0-07 + F-P1-17: Single-start 180°-out-of-phase screw (4.5 pitches @ 0.05mm/px: P=2.00mm, Major=6.00mm, Minor=4.80mm, PitchDia=5.40mm)
        var screwPath = Path.Combine(dir, "single-start-m10.png");
        {
            const int w = 440, h = 300;
            const double cy = 150.0, pPx = 40.0, rMax = 60.0, rMin = 48.0;
            static double TriWave(double phase)
            {
                var f = phase - Math.Floor(phase); // [0, 1)
                return f < 0.5 ? 2.0 * f : 2.0 * (1.0 - f); // 0 at root, 1 at crest (exact half-duty = 0.5)
            }
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)235);
            for (var y = 0; y < h; y++)
                for (var x = 40; x < 400; x++)
                {
                    var rUp = rMin + (rMax - rMin) * TriWave((x - 40.0) / pPx);
                    // Single-start helix: lower flank is shifted by EXACTLY P/2 (180° out of phase!)
                    var rLo = rMin + (rMax - rMin) * TriWave((x - 40.0) / pPx + 0.5);
                    // Exact subpixel anti-aliased boundaries at y = cy - rUp and y = cy + rLo
                    var dIn = Math.Min(y - (cy - rUp), (cy + rLo) - y);
                    var cov = Math.Clamp(dIn + 0.5, 0.0, 1.0);
                    buf[y * w + x] = (byte)Math.Round(235.0 - 215.0 * cov);
                }
            WriteGray8Png(screwPath, w, h, buf);
        }
        var threadCal = new CalibrationSettings
        {
            Method = "affine", Unit = "mm", ImageWidth = 440, ImageHeight = 300,
            ImagePoints = [new(0, 0), new(20, 0), new(0, 20)],
            WorldPoints = [new(0, 0), new(1.0, 0), new(0, 1.0)] // 0.05 mm/px
        };
        // Frame 4.5 pitches (180 px > 150 px height -> horizontal axis) where old OLS midpoint fit produced >3° phantom tilt!
        var threadRoi = new MeasurementRoi { X1 = 60, Y1 = 75, X2 = 240, Y2 = 225 };
        var threadProg = new MeasurementProgram
        {
            Name = "Batch2-单头180度反相螺纹",
            Calibration = threadCal,
            Items =
            [
                new MeasurementItem { Id = "th-maj", Name = "大径", Kind = MeasurementKind.Thread, ValueMode = "major", EdgeThreshold = 20, EvaluateTolerance = false, Roi = threadRoi },
                new MeasurementItem { Id = "th-min", Name = "小径", Kind = MeasurementKind.Thread, ValueMode = "minor", EdgeThreshold = 20, EvaluateTolerance = false, Roi = threadRoi },
                new MeasurementItem { Id = "th-pd",  Name = "中径", Kind = MeasurementKind.Thread, ValueMode = "pitch-diameter", EdgeThreshold = 20, EvaluateTolerance = false, Roi = threadRoi },
                new MeasurementItem { Id = "th-pit", Name = "螺距", Kind = MeasurementKind.Thread, ValueMode = "pitch", EdgeThreshold = 20, EvaluateTolerance = false, Roi = threadRoi }
            ]
        };
        var thRun = await _engine.RunAsync(threadProg, screwPath);
        var thMaj = thRun.Items.Single(i => i.ItemId == "th-maj");
        var thMin = thRun.Items.Single(i => i.ItemId == "th-min");
        var thPd = thRun.Items.Single(i => i.ItemId == "th-pd");
        var thPit = thRun.Items.Single(i => i.ItemId == "th-pit");
        Require(thMaj.Verdict == "OK" && thMaj.Geometry.Count == 2, $"F-P0-07 单头螺纹未测出：{thMaj.Verdict} / {thMaj.Message}");
        var axisTiltDeg = Math.Abs(Math.Atan2(thMaj.Geometry[1].Y - thMaj.Geometry[0].Y, thMaj.Geometry[1].X - thMaj.Geometry[0].X) * 180.0 / Math.PI);
        Require(axisTiltDeg < 0.35, $"F-P0-07 单头反相螺纹中心线伪倾角过大：{axisTiltDeg:0.###}°（应 < 0.35°）");
        Require(thMaj.Value is double dMaj && Math.Abs(dMaj - 6.0) < 0.04, $"F-P0-07 单头螺纹大径偏差：{thMaj.Value} mm (理论 6.000)");
        Require(thMin.Value is double dMin && Math.Abs(dMin - 4.8) < 0.04, $"F-P0-07 单头螺纹小径偏差：{thMin.Value} mm (理论 4.800)");
        Require(thPd.Value is double dPd && Math.Abs(dPd - 5.4) < 0.035, $"F-P1-17 单头螺纹中径偏差：{thPd.Value} mm (理论 5.400)");
        Require(thPit.Value is double dPit && Math.Abs(dPit - 2.0) < 0.03, $"F-P0-07 单头螺纹螺距偏差：{thPit.Value} mm (理论 2.000)");

        // 4. F-P1-24: Partial-arc CircularPitch with edge right at StartAngle (-0.02° subpixel negative offset) must NOT wrap to 359.98°
        var partGearPath = Path.Combine(dir, "partial-arc-gear.png");
        {
            const int gw = 320, gh = 320;
            var gBuf = new byte[gw * gh];
            Array.Fill(gBuf, (byte)25);
            double gcx = 160.0, gcy = 160.0, halfSector = Math.Tau / 24.0; // 15° tooth, 15° gap => 30° pitch
            for (var y = 0; y < gh; y++)
                for (var x = 0; x < gw; x++)
                {
                    double dx = x - gcx, dy = y - gcy, rad = double.Hypot(dx, dy);
                    // Shift rising edge by -0.05° so it sits fractionally before angleStart = 0°
                    double ang = Math.Atan2(-dy, dx) + 0.05 * Math.PI / 180.0;
                    if (ang < 0) ang += Math.Tau;
                    if (ang >= Math.Tau) ang -= Math.Tau;
                    if (rad >= 76 && rad <= 134 && ((int)(ang / halfSector) % 2 == 0)) gBuf[y * gw + x] = 232;
                }
            WriteGray8Png(partGearPath, gw, gh, gBuf);
        }
        var partPitchProg = new MeasurementProgram
        {
            Name = "Batch2-局部弧节距起点防绕卷",
            Items =
            [
                new MeasurementItem
                {
                    Id = "cp-part", Name = "局部弧圆周节距", Kind = MeasurementKind.CircularPitch,
                    CircularFullCircle = false, PitchPattern = "positive", PitchMeasureType = "angle",
                    ProfileSigma = 1.0, EdgeThreshold = 20, MinimumFeatureSpacing = 4.0,
                    EvaluateTolerance = false,
                    Roi = new() { CenterX = 160, CenterY = 160, Radius = 105, StartAngleDegrees = 0.0, EndAngleDegrees = 125.0, SearchWidth = 12 }
                }
            ]
        };
        var partPitchRun = await _engine.RunAsync(partPitchProg, partGearPath);
        var partCpRes = partPitchRun.Items.Single(i => i.ItemId == "cp-part");
        Require(partCpRes.Verdict == "OK" && partCpRes.DetectedCount >= 3 &&
                partCpRes.Value is double partDeg && Math.Abs(partDeg - 30.0) < 1.2,
            $"F-P1-24 局部弧起点亚像素负角绕卷异常：Verdict={partCpRes.Verdict}, Count={partCpRes.DetectedCount}, Mean={partCpRes.Value}° (期望≈30°)");

        return new
        {
            MaskedPrecisionMicRejected = micMaskedRes.Verdict == "未测出",
            CleanPrecisionMicDiaPx = micCleanRes.Value,
            WasherPeakCircleDiaPx = pkWasher.Value,
            WasherPeakCircleUpperPx = pkWasher.ValueUpperBound,
            GappedPeakMicRejected = pkGap.Verdict == "未测出",
            PolylabelOctagonRadius = octRes.Radius,
            PolylabelCRingRadius = cRingRes.Radius,
            SingleStartThreadAxisTiltDeg = axisTiltDeg,
            SingleStartThreadMajorMm = thMaj.Value,
            SingleStartThreadMinorMm = thMin.Value,
            SingleStartThreadPitchDiaMm = thPd.Value,
            SingleStartThreadPitchMm = thPit.Value,
            PartialArcPitchMeanDeg = partCpRes.Value,
            PartialArcPitchCount = partCpRes.DetectedCount
        };
    }

    private async Task<object> VerifyAlgorithmBatch1RegressionsAsync(string root)
    {
        static void Require(bool pass, string msg) { if (!pass) throw new InvalidOperationException(msg); }
        var dir = Path.Combine(root, "algo-batch1");
        Directory.CreateDirectory(dir);

        // 1. F-P0-01: ElementDistance X/Y singularity-free & symmetric on 0.05°-tilted horizontal lines
        var xyImgPath = Path.Combine(dir, "xy-tilt.png");
        {
            const int w = 360, h = 280;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)25);
            var slope = Math.Tan(0.05 * Math.PI / 180.0);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var yTop = 80.0 + slope * (x - 180.0);
                    var yBot = 140.0 + slope * (x - 180.0);
                    if (x >= 40 && x <= 320 && y >= yTop && y <= yBot) buf[y * w + x] = 230;
                    var dc = double.Hypot(x - 195.0, y - 215.0);
                    if (dc <= 28.0) buf[y * w + x] = 230;
                }
            WriteGray8Png(xyImgPath, w, h, buf);
        }
        var xyProg = new MeasurementProgram
        {
            Name = "Batch1-XY投影防奇异",
            Items =
            [
                new MeasurementItem { Id = "l-top", Name = "微倾上边", Kind = MeasurementKind.Line, EvaluateTolerance = false, CaliperCount = 24, EdgeThreshold = 20, Roi = new() { X1 = 60, Y1 = 80, X2 = 300, Y2 = 80, SearchWidth = 10 } },
                new MeasurementItem { Id = "l-bot", Name = "微倾下边", Kind = MeasurementKind.Line, EvaluateTolerance = false, CaliperCount = 24, EdgeThreshold = 20, Roi = new() { X1 = 75, Y1 = 140, X2 = 315, Y2 = 140, SearchWidth = 10 } },
                new MeasurementItem { Id = "c-ref", Name = "参考圆", Kind = MeasurementKind.Circle, EvaluateTolerance = false, CaliperCount = 32, EdgeThreshold = 20, Roi = new() { CenterX = 195, CenterY = 215, Radius = 28, SearchWidth = 10 } },
                new MeasurementItem { Id = "dx-lc", Name = "线圆X距", Kind = MeasurementKind.Distance, ReferenceA = "l-top", ReferenceB = "c-ref", ValueMode = "x", EvaluateTolerance = false },
                new MeasurementItem { Id = "dx-ab", Name = "线线X距AB", Kind = MeasurementKind.Distance, ReferenceA = "l-top", ReferenceB = "l-bot", ValueMode = "x", EvaluateTolerance = false },
                new MeasurementItem { Id = "dx-ba", Name = "线线X距BA", Kind = MeasurementKind.Distance, ReferenceA = "l-bot", ReferenceB = "l-top", ValueMode = "x", EvaluateTolerance = false },
                new MeasurementItem { Id = "dy-ab", Name = "线线Y距AB", Kind = MeasurementKind.Distance, ReferenceA = "l-top", ReferenceB = "l-bot", ValueMode = "y", EvaluateTolerance = false }
            ]
        };
        var xyRun = await _engine.RunAsync(xyProg, xyImgPath);
        var dxLc = xyRun.Items.Single(i => i.ItemId == "dx-lc").Value;
        var dxAb = xyRun.Items.Single(i => i.ItemId == "dx-ab").Value;
        var dxBa = xyRun.Items.Single(i => i.ItemId == "dx-ba").Value;
        var dyAb = xyRun.Items.Single(i => i.ItemId == "dy-ab").Value;
        Require(dxLc is double vLc && Math.Abs(vLc - 15.0) < 2.0, $"F-P0-01 线圆X投影异常（期望≈15px）：{dxLc}");
        Require(dxAb is double vAb && dxBa is double vBa && Math.Abs(vAb - 15.0) < 2.0 && Math.Abs(vAb - vBa) < 1e-6,
            $"F-P0-01 线线X投影不对称或奇异：AB={dxAb}, BA={dxBa}");
        Require(dyAb is double vDy && Math.Abs(vDy - 60.0) < 2.0, $"F-P0-01 线线Y投影异常（期望≈60px）：{dyAb}");

        // 2. F-P0-03: MMC/LMC bonus scaling for radial Position (0.5x) & Symmetry with radius-mode circle (2.0x)
        var mmcProg = new MeasurementProgram
        {
            Name = "Batch1-MMC实体补偿系数",
            Items =
            [
                new MeasurementItem
                {
                    Id = "c-dia", Name = "直径孔", Kind = MeasurementKind.Circle, ValueMode = "diameter",
                    Nominal = 56.0, LowerTolerance = -2.0, UpperTolerance = 2.0, EvaluateTolerance = true,
                    CaliperCount = 32, EdgeThreshold = 20, Roi = new() { CenterX = 195, CenterY = 215, Radius = 28, SearchWidth = 10 }
                },
                new MeasurementItem
                {
                    Id = "c-rad", Name = "半径孔", Kind = MeasurementKind.Circle, ValueMode = "radius",
                    Nominal = 28.0, LowerTolerance = -1.0, UpperTolerance = 1.0, EvaluateTolerance = true,
                    CaliperCount = 32, EdgeThreshold = 20, Roi = new() { CenterX = 195, CenterY = 215, Radius = 28, SearchWidth = 10 }
                },
                new MeasurementItem
                {
                    Id = "l-sym", Name = "对称基准线", Kind = MeasurementKind.Line, EvaluateTolerance = false,
                    CaliperCount = 24, EdgeThreshold = 20, Roi = new() { X1 = 60, Y1 = 80, X2 = 300, Y2 = 80, SearchWidth = 10 }
                },
                new MeasurementItem
                {
                    Id = "pos-rad", Name = "径向MMC位置度", Kind = MeasurementKind.Position, ValueMode = "radial",
                    ReferenceA = "c-dia", SizeReferenceId = "c-dia", MaterialCondition = "MMC", MaterialFeatureType = "internal",
                    TargetX = 195.0, TargetY = 215.0, Nominal = 0.0, LowerTolerance = 0.0, UpperTolerance = 0.5,
                    EvaluateTolerance = true, EvaluateLowerTolerance = false, EvaluateUpperTolerance = true
                },
                new MeasurementItem
                {
                    Id = "sym-rad", Name = "半径源MMC对称度", Kind = MeasurementKind.Symmetry,
                    ReferenceA = "c-rad", ReferenceB = "l-sym", SizeReferenceId = "c-rad", MaterialCondition = "MMC", MaterialFeatureType = "internal",
                    Nominal = 0.0, LowerTolerance = 0.0, UpperTolerance = 0.5,
                    EvaluateTolerance = true, EvaluateLowerTolerance = false, EvaluateUpperTolerance = true
                }
            ]
        };
        var mmcRun = await _engine.RunAsync(mmcProg, xyImgPath);
        var cDiaVal = mmcRun.Items.Single(i => i.ItemId == "c-dia").Value!.Value;
        var cRadVal = mmcRun.Items.Single(i => i.ItemId == "c-rad").Value!.Value;
        var posRadRes = mmcRun.Items.Single(i => i.ItemId == "pos-rad");
        var symRadRes = mmcRun.Items.Single(i => i.ItemId == "sym-rad");
        var expPosUpper = 0.5 + Math.Clamp(cDiaVal - 54.0, 0.0, 4.0) * 0.5;
        var expSymUpper = 0.5 + Math.Clamp(cRadVal - 27.0, 0.0, 2.0) * 2.0;
        Require(Math.Abs(posRadRes.UpperLimit - expPosUpper) < 1e-4,
            $"F-P0-03 Position(radial) MMC 补偿系数错误：实得上限={posRadRes.UpperLimit:0.####}，期望={expPosUpper:0.####}");
        Require(Math.Abs(symRadRes.UpperLimit - expSymUpper) < 1e-4,
            $"F-P0-03 Symmetry(radius源) MMC 补偿系数错误：实得上限={symRadRes.UpperLimit:0.####}，期望={expSymUpper:0.####}");

        // 3. F-P0-04: DeriveChamfer precision micro-chamfer C0.25 mm (< 0.5 world unit!) under 0.01 mm/px calibration
        var microChamferPath = Path.Combine(dir, "micro-chamfer-c025.png");
        {
            const int w = 320, h = 240;
            var buf = new byte[w * h];
            Array.Fill(buf, (byte)25);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    // Rectangle [50..270] x [40..200] with exact 25px (C0.25mm @ 0.01mm/px) 45° chamfer at top-right (270,40)
                    if (x >= 50 && x <= 270 && y >= 40 && y <= 200 && (x - 245) + (40 - y) <= 0)
                        buf[y * w + x] = 232;
                }
            WriteGray8Png(microChamferPath, w, h, buf);
        }
        var microChamferProg = new MeasurementProgram
        {
            Name = "Batch1-微倒角C0.25mm",
            Calibration = new CalibrationSettings
            {
                Method = "affine", Unit = "mm", ImageWidth = 320, ImageHeight = 240,
                ImagePoints = [new(0, 0), new(100, 0), new(0, 100)],
                WorldPoints = [new(0, 0), new(1.0, 0), new(0, 1.0)]
            },
            Items =
            [
                new MeasurementItem { Id = "mc-top", Name = "顶边", Kind = MeasurementKind.Line, EvaluateTolerance = false, CaliperCount = 24, EdgeThreshold = 20, Roi = new() { X1 = 70, Y1 = 40, X2 = 220, Y2 = 40, SearchWidth = 10 } },
                new MeasurementItem { Id = "mc-right", Name = "右边", Kind = MeasurementKind.Line, EvaluateTolerance = false, CaliperCount = 24, EdgeThreshold = 20, Roi = new() { X1 = 270, Y1 = 85, X2 = 270, Y2 = 185, SearchWidth = 10 } },
                new MeasurementItem { Id = "mc-c", Name = "精密倒角C0.25", Kind = MeasurementKind.Chamfer, ReferenceA = "mc-top", ReferenceB = "mc-right", ValueMode = "c-size", EvaluateTolerance = false }
            ]
        };
        var microChamferRun = await _engine.RunAsync(microChamferProg, microChamferPath);
        var mcRes = microChamferRun.Items.Single(i => i.ItemId == "mc-c");
        Require(mcRes.Verdict == "OK" && mcRes.Value is double mcVal && Math.Abs(mcVal - 0.25) < 0.015,
            $"F-P0-04 C0.25mm 精密倒角测量失败：Verdict={mcRes.Verdict}, Val={mcRes.Value}, Msg={mcRes.Message}");

        // 4. F-P0-05: CircularPitch seam dedup preserves ascending order (no +360° phantom wrap)
        var seamGearPath = Path.Combine(dir, "seam-gear-12.png");
        {
            const int gw = 320, gh = 320;
            var gBuf = new byte[gw * gh];
            Array.Fill(gBuf, (byte)25);
            double gcx = 160.0, gcy = 160.0, halfSector = Math.Tau / 24.0;
            for (var y = 0; y < gh; y++)
                for (var x = 0; x < gw; x++)
                {
                    double dx = x - gcx, dy = y - gcy, rad = double.Hypot(dx, dy);
                    double ang = Math.Atan2(-dy, dx) + halfSector * 0.5;
                    if (ang < 0) ang += Math.Tau;
                    if (ang >= Math.Tau) ang -= Math.Tau;
                    if (rad >= 76 && rad <= 134 && ((int)(ang / halfSector) % 2 == 0)) gBuf[y * gw + x] = 232;
                }
            WriteGray8Png(seamGearPath, gw, gh, gBuf);
        }
        var seamPitchProg = new MeasurementProgram
        {
            Name = "Batch1-圆周节距接缝排序",
            Items =
            [
                new MeasurementItem
                {
                    Id = "cp-seam", Name = "跨缝12齿角节距", Kind = MeasurementKind.CircularPitch,
                    CircularFullCircle = true, PitchPattern = "white-center", PitchMeasureType = "angle",
                    ProfileSigma = 1.0, EdgeThreshold = 20, MinimumFeatureSpacing = 4.0,
                    Nominal = 30.0, LowerTolerance = -2.0, UpperTolerance = 2.0, EvaluateTolerance = true,
                    Roi = new() { CenterX = 160, CenterY = 160, Radius = 105, SearchWidth = 12 }
                }
            ]
        };
        var seamPitchRun = await _engine.RunAsync(seamPitchProg, seamGearPath);
        var cpRes = seamPitchRun.Items.Single(i => i.ItemId == "cp-seam");
        Require(cpRes.Verdict == "OK" && cpRes.DetectedCount == 12 && cpRes.MissingToothCount == 0 &&
                cpRes.Value is double cpDeg && Math.Abs(cpDeg - 30.0) < 0.8,
            $"F-P0-05 跨接缝圆周节距异常：Verdict={cpRes.Verdict}, Count={cpRes.DetectedCount}, Mean={cpRes.Value}°, Missing={cpRes.MissingToothCount}");

        // 5. F-P0-15: IntegrationStorage.Validate deterministic syntax validation (accepts Asin/Acos/Sqrt, rejects bad syntax)
        var dummyProgPath = Path.Combine(dir, "dummy.fmprog");
        ProgramStorage.Save(xyProg, dummyProgPath);
        var validPlan = new IntegrationPlan
        {
            Name = "Batch1-公式语法测试",
            Entries = [new IntegrationEntry { Name = "工步1", ProgramPath = dummyProgPath }],
            CrossFormulas =
            [
                new IntegrationFormula { Name = "反三角", Formula = "Asin(\"A\" / \"B\") + Acos(\"A\" / \"B\")", EvaluateTolerance = false },
                new IntegrationFormula { Name = "差值开方", Formula = "Sqrt(\"A\" - \"B\") + 1 / (\"A\" - \"B\")", EvaluateTolerance = false }
            ]
        };
        IntegrationStorage.Validate(validPlan);
        var badFormulaRejected = false;
        try
        {
            IntegrationStorage.Validate(new IntegrationPlan
            {
                Name = "非法公式",
                Entries = [new IntegrationEntry { Name = "工步1", ProgramPath = dummyProgPath }],
                CrossFormulas = [new IntegrationFormula { Name = "参数数错", Formula = "Asin(\"A\", \"B\")", EvaluateTolerance = false }]
            });
        }
        catch (InvalidDataException) { badFormulaRejected = true; }
        Require(badFormulaRejected, "F-P0-15 IntegrationStorage.Validate 未拦截参数数量错误的公式。");

        // 6. F-P1-01 + F-P1-06 + F-P1-07: Scale restriction training, masked preview alignment, and multi-part tray no-wrong-lock
        var trayImgPath = Path.Combine(dir, "two-part-tray.png");
        {
            const int tw = 360, th = 200;
            var tBuf = new byte[tw * th];
            Array.Fill(tBuf, (byte)25);
            // Left part (target ROI x=20..160): medium-bright 60x100 rect at x=80..140, y=50..150
            for (var y = 50; y <= 150; y++)
                for (var x = 80; x <= 140; x++)
                    tBuf[y * tw + x] = 175;
            // Right identical part (outside ROI): higher contrast 60x100 rect at x=240..300, y=50..150
            for (var y = 50; y <= 150; y++)
                for (var x = 240; x <= 300; x++)
                    tBuf[y * tw + x] = 245;
            WriteGray8Png(trayImgPath, tw, th, tBuf);
        }
        var trayProg = new MeasurementProgram
        {
            Name = "Batch1-模板原点与缩放限制",
            Template = new TemplateSettings
            {
                ScaleMode = "isotropic", EnableScaleSearch = true,
                ScaleMin = 0.85, ScaleMax = 1.15,
                RestrictIsoScaleMin = 0.90, RestrictIsoScaleMax = 1.10,
                IgnoreMasks = [new MaskRect { X1 = 0.0, Y1 = 0.0, X2 = 0.40, Y2 = 1.0 }]
            }
        };
        await _engine.TrainTemplateAsync(trayProg, trayImgPath, new MeasurementRoi { X1 = 20, Y1 = 20, X2 = 160, Y2 = 180 });
        Require(trayProg.Template.ReferenceX >= 70 && trayProg.Template.ReferenceX <= 155 &&
                Math.Abs(trayProg.Template.ReferenceAngle) < 1e-6,
            $"F-P1-07 多件料盘训练锁错工件或偏转：Ref=({trayProg.Template.ReferenceX:0.##},{trayProg.Template.ReferenceY:0.##}), Ang={trayProg.Template.ReferenceAngle:0.###}");
        var maskedPreview = await _engine.PreviewTemplateContoursAsync(trayImgPath, trayProg.Template);
        var minPreviewNx = maskedPreview.NormalizedContours.SelectMany(c => c).Min(p => p.X);
        var maxPreviewNx = maskedPreview.NormalizedContours.SelectMany(c => c).Max(p => p.X);
        // True rect is x=80..140 inside ROI x=20..160 (w=140) => nx should be [60/140=0.429 .. 120/140=0.857], NOT shifted left into masked [0..0.40]!
        Require(minPreviewNx >= 0.40 && maxPreviewNx <= 0.90,
            $"F-P1-06 掩膜模板绿边预览偏位：nx=[{minPreviewNx:0.###}..{maxPreviewNx:0.###}]（期望≈[0.429..0.857]）");

        // 7. S3 cleanup: cross-0° partial arc executes through native AddMetrologyObjectArcMeasure (non-empty CaliperBoxes!)
        var crossArcProg = new MeasurementProgram
        {
            Name = "Batch1-跨0度原生Metrology圆弧",
            Items =
            [
                new MeasurementItem
                {
                    Id = "arc-cross0", Name = "跨0度圆弧", Kind = MeasurementKind.Arc,
                    MeasureSelect = "all", CaliperCount = 16, EdgeThreshold = 20, EvaluateTolerance = false,
                    Roi = new() { CenterX = 195, CenterY = 215, Radius = 28, StartAngleDegrees = 330, EndAngleDegrees = 410, SearchWidth = 10 }
                }
            ]
        };
        var crossArcRun = await _engine.RunAsync(crossArcProg, xyImgPath);
        var arcRes = crossArcRun.Items.Single(i => i.ItemId == "arc-cross0");
        Require(arcRes.Verdict == "OK" && arcRes.Value is double arcR && Math.Abs(arcR - 28.0) < 1.0 &&
                arcRes.CaliperBoxes.Count == 16,
            $"S3 跨0°圆弧原生 Metrology 异常：Verdict={arcRes.Verdict}, R={arcRes.Value}, CaliperBoxes={arcRes.CaliperBoxes.Count}");

        return new
        {
            XyLineCirclePx = dxLc,
            XyLineLineSymDiff = Math.Abs(dxAb!.Value - dxBa!.Value),
            MmcRadialPosUpper = posRadRes.UpperLimit,
            MmcRadiusSymUpper = symRadRes.UpperLimit,
            MicroChamferMm = mcRes.Value,
            SeamPitchMeanDeg = cpRes.Value,
            SeamPitchCount = cpRes.DetectedCount,
            FormulaValidationPassed = badFormulaRejected,
            TrayTemplateRefX = trayProg.Template.ReferenceX,
            MaskedPreviewNxRange = new[] { Math.Round(minPreviewNx, 3), Math.Round(maxPreviewNx, 3) },
            CrossZeroArcRadiusPx = arcRes.Value,
            CrossZeroArcCaliperBoxes = arcRes.CaliperBoxes.Count
        };
    }

    private async Task<object> VerifyFormBRuntimeContractsAsync(string root)
    {
        static void Require(bool pass, string msg) { if (!pass) throw new InvalidOperationException(msg); }
        static string Sha256File(string path)
        {
            using var fs = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
        }

        // 1. Verify Form-B paired runtime DLLs (QiVision.dll + qivision_c.dll) and zero legacy DLLs
        var baseDir = AppContext.BaseDirectory;
        var coreDll = Path.Combine(baseDir, "QiVision.dll");
        var capiDll = Path.Combine(baseDir, "qivision_c.dll");
        var nativeDll = Path.Combine(baseDir, "QiVision.Native.dll");
        Require(File.Exists(coreDll), $"缺少 Form-B 主核 QiVision.dll：{coreDll}");
        Require(File.Exists(capiDll), $"缺少 Form-B 薄壳 qivision_c.dll：{capiDll}");
        Require(File.Exists(nativeDll), $"缺少 C# 绑定 QiVision.Native.dll：{nativeDll}");
        Require(!File.Exists(Path.Combine(baseDir, "qivision_runtime_private.dll")),
            "运行目录仍残留旧版 qivision_runtime_private.dll。");
        Require(!File.Exists(Path.Combine(baseDir, "VCOMP140.dll")),
            "运行目录不应携带 VCOMP140.dll。");
        Require(!File.Exists(Path.Combine(baseDir, "onnxruntime.dll")),
            "运行目录根目录不应携带 onnxruntime.dll。");
        Require(!File.Exists(Path.Combine(baseDir, "ZXing.dll")),
            "运行目录仍残留已移除的 ZXing.dll。");
        Require(!File.Exists(Path.Combine(baseDir, "licenses", "ZXing-LICENSE.txt")),
            "运行目录 licenses 下仍残留已移除的 ZXing-LICENSE.txt。");

        var eulaPath = Path.Combine(baseDir, "licenses", "QiVision-LICENSE.txt");
        Require(File.Exists(eulaPath), $"缺少商业 EULA 许可文件：{eulaPath}");
        var eulaInfo = new FileInfo(eulaPath);
        var eulaSha = Sha256File(eulaPath);
        var eulaText = File.ReadAllText(eulaPath);
        Require(eulaInfo.Length == 4506 && eulaSha == "b18852dc603e8715cda2c70edfe276b23954a7efbfed55ef85a9471df1a50c5f"
            && eulaText.Contains("QiVision Commercial Software License Agreement (EULA)", StringComparison.Ordinal)
            && !eulaText.Contains("Permission is hereby granted, free of charge", StringComparison.Ordinal),
            $"QiVision-LICENSE.txt 未同步为最新闭源商业 EULA：len={eulaInfo.Length}, sha256={eulaSha}");

        var coreInfo = new FileInfo(coreDll);
        var capiInfo = new FileInfo(capiDll);
        var nativeInfo = new FileInfo(nativeDll);
        var coreSha = Sha256File(coreDll);
        var capiSha = Sha256File(capiDll);
        var nativeSha = Sha256File(nativeDll);
        Require(coreInfo.Length == 40460800 && coreSha == "43a31117c52dbbea301dcf56ae46a6e05aacfaf12a2f2570785a951982dabc05",
            $"QiVision.dll 校验不匹配：len={coreInfo.Length}, sha256={coreSha}");
        Require(capiInfo.Length == 1476096 && capiSha == "cdb4a70d983e30885b7aa24cc1b02122197eada1963c9ee3f78e7dff04a58eab",
            $"qivision_c.dll 校验不匹配：len={capiInfo.Length}, sha256={capiSha}");
        Require(nativeInfo.Length == 735232 && nativeSha == "1f81e81dc93fb75b414de330aaf64d0f4fed42d200e61228b56975d9cd2a36b1",
            $"QiVision.Native.dll 校验不匹配：len={nativeInfo.Length}, sha256={nativeSha}");

        var sdkVersion = await _engine.GetSdkVersionAsync();
        Require(sdkVersion == "2.2.0", $"QiVision Operator API 版本应为 2.2.0，实际：{sdkVersion}");

        // 1b. Native & C# symbol binding smoke check (GigE Vision + Wave 1/2/3 + 3e89287ea Calib Batch 1+2 = 1,545 C ABI exports)
        var openGigeMethod = typeof(QOperatorSet).GetMethod("OpenGigeVisionAcquisition");
        var forceGigeMethod = typeof(QOperatorSet).GetMethod("ForceGigeVisionIp");
        Require(openGigeMethod is not null && forceGigeMethod is not null,
            "QiVision.Native 缺少 OpenGigeVisionAcquisition / ForceGigeVisionIp 托管绑定方法。");
        string[] waveManagedMethods =
        [
            // Wave 1 (3351e077, +8)
            "FitLineContourXldRobust",
            "FitCircleContourXldRobust",
            "FitEllipseContourXldRobust",
            "FitRectangle2ContourXld",
            "WriteBarCodeModel",
            "ReadBarCodeModel",
            "SerializeBarCodeModel",
            "DeserializeBarCodeModel",
            // Wave 2 (b4d895657, +21 -> 1,468)
            "FindSurfaceModelParams",
            "RefineSurfaceModelPose",
            "WriteCamPar",
            "ReadCamPar",
            "WritePose",
            "ReadPose",
            "CalibrateSheetOfLight",
            "SerializeSheetOfLightModel",
            "DeserializeSheetOfLightModel",
            "BinocularDisparityMgm",
            "TriangulatePointCloudGreedy",
            "SetPointCloudColors",
            "GetPointCloudColors",
            "SetPointCloudIntensities",
            "GetPointCloudIntensities",
            "SerializeVariationModel",
            "DeserializeVariationModel",
            "WriteDeformableModel",
            "ReadDeformableModel",
            "SerializeDeformableModel",
            "DeserializeDeformableModel",
            // Wave 3 (c3a01a3e9, +31 -> 1,502 with 3 C ABI 2.2 utilities)
            "FillUpShape",
            "SelectGray",
            "DistanceRrMin",
            "InnerRadius",
            "SetFuzzyMeasure",
            "ResetFuzzyMeasure",
            "GenBlendedProjectiveMosaic",
            "ExposureFusion",
            "MergeHdrImages",
            "TonemapHdr",
            "FocusFusion",
            "ClassifyImageClassKnn",
            "TrainGmmClassifierEx",
            "ClassifyImageClassGmm",
            "ClassifyImageClassSvm",
            "CreateBeadInspectionModelContours",
            "SetBeadInspectionParam",
            "GetBeadInspectionParam",
            "SerializeBeadInspectionModel",
            "DeserializeBeadInspectionModel",
            "WriteBeadInspectionModel",
            "ReadBeadInspectionModel",
            "SerializeComponentModel",
            "DeserializeComponentModel",
            "WriteComponentModel",
            "ReadComponentModel",
            "MeasurePointCloudCylindricity",
            "MeasurePointCloudSurfaceProfile",
            "MeasurePointCloudParallelism",
            "MeasurePointCloudPerpendicularity",
            "MeasurePointCloudRunout",
            // Calib Batch 1+2 (3e89287ea, +43 -> 1,545 C ABI exports)
            "ChangeRadialDistortionCamPar",
            "CamParToCamMat",
            "ImageToWorldPlane",
            "PoseCompose",
            "PoseInvert"
        ];
        string[] capi22UtilityExports =
        [
            "QV_GetAbiVersion",
            "QV_GetCapabilities",
            "QV_SetLogCallback"
        ];
        foreach (var mName in waveManagedMethods)
        {
            Require(typeof(QOperatorSet).GetMethods().Any(m => m.Name == mName),
                $"QiVision.Native 缺少 3e89287ea 新增托管绑定方法：{mName}");
        }
        var capiLib = NativeLibrary.Load(capiDll);
        bool hasQvOpenGige, hasQvForceGige;
        var waveExportsFound = 0;
        var capi22UtilitiesFound = 0;
        try
        {
            hasQvOpenGige = NativeLibrary.TryGetExport(capiLib, "QV_OpenGigeVisionAcquisition", out var p1) && p1 != IntPtr.Zero;
            hasQvForceGige = NativeLibrary.TryGetExport(capiLib, "QV_ForceGigeVisionIp", out var p2) && p2 != IntPtr.Zero;
            foreach (var mName in waveManagedMethods)
            {
                if (NativeLibrary.TryGetExport(capiLib, "QV_" + mName, out var sym) && sym != IntPtr.Zero)
                    waveExportsFound++;
            }
            foreach (var uSym in capi22UtilityExports)
            {
                if (NativeLibrary.TryGetExport(capiLib, uSym, out var sym) && sym != IntPtr.Zero)
                    capi22UtilitiesFound++;
            }
        }
        finally
        {
            NativeLibrary.Free(capiLib);
        }
        Require(hasQvOpenGige && hasQvForceGige,
            $"qivision_c.dll 缺少免 CTI GigE Vision C ABI 导出符号：Open={hasQvOpenGige}, ForceIp={hasQvForceGige}");
        Require(waveExportsFound == waveManagedMethods.Length && capi22UtilitiesFound == capi22UtilityExports.Length,
            $"qivision_c.dll 缺少 Wave 1-3 / C ABI 2.2 新增导出符号：ops={waveExportsFound}/{waveManagedMethods.Length}, utils={capi22UtilitiesFound}/{capi22UtilityExports.Length}");

        // Verify SetGrayval + FromExternalBuffer COW: external buffer stays untouched (42) while handle reads back mutated value (199)
        const int cowW = 16, cowH = 16;
        var cowPtr = Marshal.AllocHGlobal(cowW * cowH);
        var cowInit = new byte[cowW * cowH];
        Array.Fill(cowInit, (byte)42);
        Marshal.Copy(cowInit, 0, cowPtr, cowInit.Length);
        var cowReleased = 0;
        byte externalByteAfterSet;
        double handleByteAfterSet;
        try
        {
            using (var cowImg = QImage.FromExternalBuffer(
                cowPtr, (nuint)cowInit.Length, (nuint)cowW, cowW, cowH, "byte", 1, "gray",
                onRelease: () =>
                {
                    Interlocked.Increment(ref cowReleased);
                    Marshal.FreeHGlobal(cowPtr);
                }))
            {
                using var rRow = QTuple.From(5);
                using var rCol = QTuple.From(7);
                using var rVal = QTuple.From(199);
                QOperatorSet.SetGrayval(cowImg, rRow, rCol, rVal);
                externalByteAfterSet = Marshal.ReadByte(cowPtr, 5 * cowW + 7);
                QOperatorSet.GetGrayval(cowImg, rRow, rCol, out var readBack);
                using (readBack)
                {
                    handleByteAfterSet = readBack.GetDouble(0);
                }
            }
        }
        catch
        {
            if (Volatile.Read(ref cowReleased) == 0) Marshal.FreeHGlobal(cowPtr);
            throw;
        }
        Require(externalByteAfterSet == 42 && Math.Abs(handleByteAfterSet - 199.0) < 1e-6 && Volatile.Read(ref cowReleased) == 1,
            $"SetGrayval + FromExternalBuffer COW 行为异常：externalByte={externalByteAfterSet} (期望42), handleReadback={handleByteAfterSet} (期望199), released={cowReleased}");

        // 2. Zero-copy QImage.FromExternalBuffer (non-compact stride + release callback + failure-path safety)
        const int extW = 240, extH = 240, extPad = 37;
        const int extStride = extW + extPad;
        var extTotal = extStride * extH;
        var rawPtr = Marshal.AllocHGlobal(extTotal);
        var releaseCount = 0;
        var managedBuf = new byte[extTotal];
        Array.Fill(managedBuf, (byte)0xA5); // Sentinel in padding bytes
        for (var y = 0; y < extH; y++)
        {
            var rowOff = y * extStride;
            for (var x = 0; x < extW; x++)
            {
                var d = Math.Sqrt((x - 120.0) * (x - 120.0) + (y - 120.0) * (y - 120.0));
                managedBuf[rowOff + x] = d <= 45.0 ? (byte)30 : (byte)225;
            }
        }
        Marshal.Copy(managedBuf, 0, rawPtr, extTotal);

        var extProg = new MeasurementProgram
        {
            Name = "FormB外部缓冲零拷贝测试",
            Items =
            [
                new MeasurementItem
                {
                    Id = "ext-c1", Name = "外部缓冲圆", Kind = MeasurementKind.Circle,
                    EvaluateTolerance = false, CaliperCount = 32, EdgeThreshold = 20,
                    Roi = new() { CenterX = 120, CenterY = 120, Radius = 45, SearchWidth = 14 }
                }
            ]
        };
        var extRun = await _engine.RunExternalGrayBufferAsync(
            extProg, rawPtr, (nuint)extTotal, (nuint)extStride, extW, extH,
            onRelease: () =>
            {
                Interlocked.Increment(ref releaseCount);
                Marshal.FreeHGlobal(rawPtr);
            },
            sourceName: "external-padded-stride-test");
        var extDia = extRun.Items.Single(i => i.ItemId == "ext-c1").Value;
        Require(extRun.Verdict == "OK" && extDia is double dv && Math.Abs(dv - 90.0) < 0.8,
            $"QImage.FromExternalBuffer 非紧密 stride 测量失败：{extRun.Verdict} / dia={extDia} / {extRun.Message}");
        Require(Volatile.Read(ref releaseCount) == 1,
            $"FromExternalBuffer 释放回调应精确触发 1 次，实际 {releaseCount} 次。");

        // Verify failure path NEVER triggers release callback (null pointer -> native error, callback must stay 0)
        var failReleaseCount = 0;
        var invalidRun = await _engine.RunExternalGrayBufferAsync(
            extProg, IntPtr.Zero, 0, 0, 64, 64,
            onRelease: () => Interlocked.Increment(ref failReleaseCount),
            sourceName: "external-invalid-null-test");
        var invalidRejected = invalidRun.Verdict != "OK" && !string.IsNullOrWhiteSpace(invalidRun.Message);
        Require(invalidRejected && Volatile.Read(ref failReleaseCount) == 0,
            $"FromExternalBuffer 失败路径违反契约：Verdict={invalidRun.Verdict}, Msg={invalidRun.Message}, failReleaseCount={failReleaseCount}");

        // 3. Extension ABI v2 discovery & operator listing (zero-copy qivision_ext_*.dll host)
        var (extPkgs, extOps) = await _engine.DiscoverExtensionsAsync();

        // 4. Runtime contracts: thread_num, global_mem_cache, compute_device_policy (default off) & tsp_compute_device_policy, cancel_requested
        int tSet2 = 0, tSet1 = 0, tRestored = 0;
        long cacheUsedAfterIdle = -1;
        string defaultGlobalGpuPolicy = "";
        string gpuPolicy = "";
        string cancelMessage = "";
        bool cancelInterrupted = false;
        bool recoveredOk = false;
        try
        {
            tSet2 = await _engine.SetThreadNumAsync(2);
            Require(tSet2 == 2, $"set_system(thread_num, 2) 未动态生效：{tSet2}");
            tSet1 = await _engine.SetThreadNumAsync(1);
            Require(tSet1 == 1, $"set_system(thread_num, 1) 未动态生效：{tSet1}");
            tRestored = await _engine.SetThreadNumAsync(0);
            Require(tRestored >= 1, $"set_system(thread_num, default) 恢复异常：{tRestored}");

            defaultGlobalGpuPolicy = await _engine.GetGlobalComputeDevicePolicyAsync();
            Require(defaultGlobalGpuPolicy == "off",
                $"默认 compute_device_policy 默认应为 off，实际：{defaultGlobalGpuPolicy}");
            var nvcudaLoadedBeforeAuto = System.Diagnostics.Process.GetCurrentProcess().Modules
                .Cast<System.Diagnostics.ProcessModule>()
                .Any(m => string.Equals(m.ModuleName, "nvcuda.dll", StringComparison.OrdinalIgnoreCase));
            Require(!nvcudaLoadedBeforeAuto,
                "零唤醒独显策略违例：在 compute_device_policy=off 路径下进程不应加载 nvcuda.dll。");

            gpuPolicy = await _engine.SetComputeDevicePolicyAsync("auto");
            Require(gpuPolicy == "auto", $"set_system(tsp_compute_device_policy, auto) 读回异常：{gpuPolicy}");

            // Populate frame cache via real 2D run, then reclaim synchronously with global_mem_cache=idle
            await LoadDemoFrom("local-fixtures/plate-ref");
            var plateProg = ProgramStorage.Snapshot(_program);
            var plateImg = _setupImagePath;
            var warmRun = await _engine.RunAsync(plateProg, plateImg);
            Require(warmRun.Verdict == "OK", $"热身运行失败：{warmRun.Message}");

            cacheUsedAfterIdle = await _engine.ReleaseMemoryCacheAsync(keepSharedMode: false);
            var cacheCheckAfterIdle = await _engine.GetGlobalMemCacheUsedAsync();
            Require(cacheUsedAfterIdle == 0 && cacheCheckAfterIdle == 0,
                $"set_system(global_mem_cache, idle) 后未同步归零：immediate={cacheUsedAfterIdle}, recheck={cacheCheckAfterIdle}");
            await _engine.ReleaseMemoryCacheAsync(keepSharedMode: true);

            // Cooperative cancellation & clean recovery
            _engine.RequestCancel();
            Require(_engine.IsCancelRequested(), "cancel_requested 置 true 后未读回 true。");
            var cancelRun = await _engine.RunAsync(plateProg, plateImg);
            cancelMessage = cancelRun.Message ?? "";
            cancelInterrupted = cancelRun.Verdict != "OK" && !cancelRun.Located;
            Require(cancelInterrupted,
                $"cancel_requested=true 未中断后续算子执行：Verdict={cancelRun.Verdict}, Located={cancelRun.Located}, Msg={cancelMessage}");

            _engine.ClearCancel();
            Require(!_engine.IsCancelRequested(), "cancel_requested 复位 false 后未读回 false。");
            var recoverRun = await _engine.RunAsync(plateProg, plateImg);
            recoveredOk = recoverRun.Verdict == "OK" && recoverRun.Located;
            Require(recoveredOk, $"cancel_requested 复位后未能正常恢复运行：{recoverRun.Verdict} / {recoverRun.Message}");
        }
        finally
        {
            _engine.ClearCancel();
            await _engine.SetComputeDevicePolicyAsync("default");
            await _engine.SetThreadNumAsync(0);
            await _engine.ReleaseMemoryCacheAsync(keepSharedMode: true);
        }

        // 5. Commit f943db59f (Audit Batch 1-4 + edcab9ec1) hardening & regression smoke checks
        // 5a. Windows UTF-8 Chinese path direct ReadImage / WriteGenericShapeModel / ReadGenericShapeModel / origin_*_image
        var zhDir = Path.Combine(root, "中文路径验收_Batch4", "子目录_模板");
        Directory.CreateDirectory(zhDir);
        var zhImgPath = Path.Combine(zhDir, "测试工件_中文.png");
        var zhModelPath = Path.Combine(zhDir, "测试模板_中文.qgsm");
        WriteCalibratedTargetPng(zhImgPath, 240, 240, 96.0, 88.0);
        double zhOriginRow, zhOriginCol, zhMatchScore;
        QOperatorSet.ReadImage(out var zhImg, zhImgPath);
        using (zhImg)
        {
            QOperatorSet.GenRectangle1(out var zhRoi, 24.0, 40.0, 216.0, 200.0);
            using (zhRoi)
            {
                QOperatorSet.ReduceDomain(zhImg, zhRoi, out var zhDomain);
                using (zhDomain)
                {
                    QOperatorSet.CreateGenericShapeModel(out var zhModel);
                    using (zhModel)
                    {
                        QOperatorSet.TrainGenericShapeModel(zhDomain, zhModel);
                        using var kRow = QTuple.From("origin_row_image");
                        using var kCol = QTuple.From("origin_column_image");
                        QOperatorSet.GetGenericShapeModelParam(zhModel, kRow, out var vRow);
                        QOperatorSet.GetGenericShapeModelParam(zhModel, kCol, out var vCol);
                        using (vRow) using (vCol)
                        {
                            zhOriginRow = vRow.GetDouble(0);
                            zhOriginCol = vCol.GetDouble(0);
                        }
                        QOperatorSet.WriteGenericShapeModel(zhModel, zhModelPath);
                    }
                }
            }
            Require(File.Exists(zhModelPath) && new FileInfo(zhModelPath).Length > 0,
                $"中文路径写入模板文件失败：{zhModelPath}");
            QOperatorSet.ReadGenericShapeModel(zhModelPath, out var zhLoaded);
            using (zhLoaded)
            {
                using var kScore = QTuple.From("min_score");
                using var vScore = QTuple.From(0.5);
                QOperatorSet.SetGenericShapeModelParam(zhLoaded, kScore, vScore);
                using var arr = new QImageArray([zhImg]);
                QOperatorSet.FindGenericShapeModel(arr, [zhLoaded], out var zhRes, out var zhCnt);
                using (zhRes)
                {
                    Require(zhCnt >= 1, $"中文路径加载模板后未能匹配（count={zhCnt}）。");
                    using var sel0 = QTuple.From(0);
                    QOperatorSet.GetGenericShapeModelResult(zhRes, sel0, "score", out var sT);
                    using (sT) zhMatchScore = sT.GetDouble(0);
                }
            }
        }
        Require(Math.Abs(zhOriginRow - 120.0) < 2.0 && Math.Abs(zhOriginCol - 120.0) < 2.0 && zhMatchScore > 0.9,
            $"中文路径读写或 origin_*_image 异常：origin=({zhOriginRow:0.##},{zhOriginCol:0.##}), score={zhMatchScore:0.###}");

        // 5b. Batch 3-4 Float32 NaN strict rejection in MeasurePos
        bool nanRejected = false;
        {
            const int nw = 64, nh = 32;
            var fBuf = new float[nw * nh];
            for (var y = 0; y < nh; y++)
                for (var x = 0; x < nw; x++)
                    fBuf[y * nw + x] = x < 32 ? 20.0f : 220.0f;
            fBuf[16 * nw + 32] = float.NaN;
            var fPtr = Marshal.AllocHGlobal(fBuf.Length * sizeof(float));
            var fRel = 0;
            try
            {
                Marshal.Copy(fBuf, 0, fPtr, fBuf.Length);
                using var fImg = QImage.FromExternalBuffer(
                    fPtr, (nuint)(fBuf.Length * sizeof(float)), (nuint)(nw * sizeof(float)), nw, nh, "real", 1, "gray",
                    onRelease: () => { Interlocked.Increment(ref fRel); Marshal.FreeHGlobal(fPtr); });
                QOperatorSet.GenMeasureRectangle2(16.0, 32.0, 0.0, 20.0, 4.0, nw, nh, "bilinear", out var mh);
                using (mh)
                {
                    try
                    {
                        QOperatorSet.MeasurePos(fImg, mh, 1.0, 20.0, "all", "all",
                            out var mr, out var mc, out var ma, out var md);
                        mr.Dispose(); mc.Dispose(); ma.Dispose(); md.Dispose();
                    }
                    catch (QiVisionException)
                    {
                        nanRejected = true;
                    }
                }
            }
            finally
            {
                if (Volatile.Read(ref fRel) == 0) Marshal.FreeHGlobal(fPtr);
            }
        }
        Require(nanRejected, "Batch 3-4 Float32 NaN 在 MeasurePos 中未抛出 QiVisionException 拒绝。");

        // 5c. Batch 2 C# binding concurrent double-dispose, release-callback exception isolation & multi-thread worker stress
        var cbThrowTriggered = 0;
        {
            var tPtr = Marshal.AllocHGlobal(32 * 32);
            try
            {
                using var throwImg = QImage.FromExternalBuffer(
                    tPtr, 32 * 32, 32, 32, 32, "byte", 1, "gray",
                    onRelease: () =>
                    {
                        Interlocked.Increment(ref cbThrowTriggered);
                        Marshal.FreeHGlobal(tPtr);
                        throw new InvalidOperationException("intentional release callback exception isolation test");
                    });
            }
            catch
            {
                if (Volatile.Read(ref cbThrowTriggered) == 0) Marshal.FreeHGlobal(tPtr);
                throw;
            }
        }
        Require(Volatile.Read(ref cbThrowTriggered) == 1, "外部缓冲释放回调异常隔离测试未正常触发释放。");

        var concurrentDisposeCompleted = 0;
        for (var round = 0; round < 16; round++)
        {
            QOperatorSet.GenRectangle1(out var reg, 1.0, 1.0, 15.0, 15.0);
            var bufPtr = Marshal.AllocHGlobal(32 * 32);
            var bufRel = 0;
            var img = QImage.FromExternalBuffer(bufPtr, 32 * 32, 32, 32, 32, "byte", 1, "gray",
                onRelease: () => { Interlocked.Increment(ref bufRel); Marshal.FreeHGlobal(bufPtr); });
            var tasks = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            {
                img.Dispose();
                reg.Dispose();
            })).ToArray();
            await Task.WhenAll(tasks);
            Require(Volatile.Read(ref bufRel) == 1, $"并发 Dispose 下释放回调次数异常：{bufRel}");
            concurrentDisposeCompleted++;
        }

        // Multi-thread native caliper + ThreadScratchGovernance worker-exit RAII stress (8 transient threads x 8 iterations)
        var stressErrors = new System.Collections.Concurrent.ConcurrentBag<Exception>();
        var stressThreads = Enumerable.Range(0, 8).Select(tid => new Thread(() =>
        {
            try
            {
                for (var iter = 0; iter < 8; iter++)
                {
                    const int sw = 64, sh = 64;
                    var sp = Marshal.AllocHGlobal(sw * sh);
                    var sb = new byte[sw * sh];
                    for (var y = 0; y < sh; y++)
                        for (var x = 0; x < sw; x++)
                            sb[y * sw + x] = x < 32 ? (byte)20 : (byte)230;
                    Marshal.Copy(sb, 0, sp, sb.Length);
                    var sRel = 0;
                    try
                    {
                        using var sImg = QImage.FromExternalBuffer(sp, (nuint)sb.Length, (nuint)sw, sw, sh, "byte", 1, "gray",
                            onRelease: () => { Interlocked.Increment(ref sRel); Marshal.FreeHGlobal(sp); });
                        QOperatorSet.GenMeasureRectangle2(32.0, 32.0, 0.0, 20.0, 4.0, sw, sh, "bilinear", out var smh);
                        using (smh)
                        {
                            QOperatorSet.MeasurePos(sImg, smh, 1.0, 20.0, "positive", "first",
                                out var sr, out var sc, out var sa, out var sd);
                            using (sr) using (sc) using (sa) using (sd)
                            {
                                if (sc.Count < 1 || Math.Abs(sc.GetDouble(0) - 31.5) > 1.5)
                                    throw new InvalidOperationException($"并发卡尺边位异常：cnt={sc.Count}");
                            }
                        }
                    }
                    finally
                    {
                        if (Volatile.Read(ref sRel) == 0) Marshal.FreeHGlobal(sp);
                    }
                }
            }
            catch (Exception ex) { stressErrors.Add(ex); }
        })).ToArray();
        foreach (var th in stressThreads) th.Start();
        foreach (var th in stressThreads) th.Join();
        Require(stressErrors.IsEmpty, $"多线程并发/退出 RAII 压测失败：{stressErrors.FirstOrDefault()?.Message}");

        // 5d. edcab9ec1 SDK fixes: rotated 90-deg (7x5 portrait) chessboard right-handedness (det > 0) & full-circle arc seam pair closure
        var rotChessPath = Path.Combine(zhDir, "棋盘格_90度.png");
        WriteChessboardPng(rotChessPath, 420, 520, 5, 7, 46, 70, 50);
        double chessDet90;
        QOperatorSet.ReadImage(out var rotChessImg, rotChessPath);
        using (rotChessImg)
        {
            using var pre = new QTuple();
            QOperatorSet.FindChessboardCorners(rotChessImg, 7, 5, pre, out var cr, out var cc, out var cFound);
            using (cr) using (cc)
            {
                Require(cFound && cr.Count == 35, $"90° 棋盘格角点检出失败：found={cFound}, cnt={cr.Count}");
                chessDet90 = (cc.GetDouble(1) - cc.GetDouble(0)) * (cr.GetDouble(7) - cr.GetDouble(0))
                           - (cr.GetDouble(1) - cr.GetDouble(0)) * (cc.GetDouble(7) - cc.GetDouble(0));
            }
        }
        Require(chessDet90 > 0, $"edcab9ec1 90° 棋盘格右手系校验失败：det={chessDet90:0.##}");

        // Full-circle arc with 12 teeth shifted by half-tooth so tooth #0 straddles angle=0 seam!
        int seamPairsFound;
        {
            const int gw = 320, gh = 320;
            var gBuf = new byte[gw * gh];
            Array.Fill(gBuf, (byte)25);
            double gcx = gw / 2.0, gcy = gh / 2.0;
            double halfSector = Math.Tau / 24.0;
            for (var y = 0; y < gh; y++)
                for (var x = 0; x < gw; x++)
                {
                    double dx = x - gcx, dy = y - gcy, rad = Math.Sqrt(dx * dx + dy * dy);
                    double ang = Math.Atan2(-dy, dx) + halfSector * 0.5; // shift so a tooth spans across 0 rad!
                    if (ang < 0) ang += Math.Tau;
                    if (ang >= Math.Tau) ang -= Math.Tau;
                    if (rad >= 80 && rad <= 130 && ((int)(ang / halfSector) % 2 == 0)) gBuf[y * gw + x] = 232;
                }
            var gp = Marshal.AllocHGlobal(gBuf.Length);
            var gRel = 0;
            try
            {
                Marshal.Copy(gBuf, 0, gp, gBuf.Length);
                using var gImg = QImage.FromExternalBuffer(gp, (nuint)gBuf.Length, (nuint)gw, gw, gh, "byte", 1, "gray",
                    onRelease: () => { Interlocked.Increment(ref gRel); Marshal.FreeHGlobal(gp); });
                QOperatorSet.GenMeasureArc(gcy, gcx, 105.0, 0.0, Math.Tau, 12.0, gw, gh, "bilinear", out var ah);
                using (ah)
                {
                    QOperatorSet.MeasurePairs(gImg, ah, 1.0, 20.0, "positive", "all",
                        out var r1, out var c1, out var a1, out var r2, out var c2, out var a2, out var intra, out var inter);
                    using (r1) using (c1) using (a1) using (r2) using (c2) using (a2) using (intra) using (inter)
                        seamPairsFound = r1.Count;
                }
            }
            finally
            {
                if (Volatile.Read(ref gRel) == 0) Marshal.FreeHGlobal(gp);
            }
        }
        Require(seamPairsFound == 12, $"edcab9ec1 整圆 GenMeasureArc 跨 0° 接缝丢齿：期望 12 对，实检 {seamPairsFound} 对。");

        // 5e. c3a01a3e9 stability regressions: high-texture uint8 EdgesSubPix (no OOB crash) + Float32 Reduced-Domain out-of-domain NaN isolation
        int highTexCannyCount, highTexSobelCount;
        {
            const int tw = 512, th = 512;
            var tBuf = new byte[tw * th];
            uint rng = 0x13579BDFu;
            for (var y = 0; y < th; y++)
            {
                for (var x = 0; x < tw; x++)
                {
                    rng = rng * 1664525u + 1013904223u;
                    bool checker = (((x / 3) + (y / 3)) & 1) == 0;
                    int baseVal = checker ? 220 : 35;
                    int jitter = (int)((rng >> 24) & 0x1Fu) - 16;
                    tBuf[y * tw + x] = (byte)Math.Clamp(baseVal + jitter, 0, 255);
                }
            }
            var tp = Marshal.AllocHGlobal(tBuf.Length);
            var tRel = 0;
            try
            {
                Marshal.Copy(tBuf, 0, tp, tBuf.Length);
                using var tImg = QImage.FromExternalBuffer(tp, (nuint)tBuf.Length, (nuint)tw, tw, th, "byte", 1, "gray",
                    onRelease: () => { Interlocked.Increment(ref tRel); Marshal.FreeHGlobal(tp); });
                QOperatorSet.EdgesSubPix(tImg, out var eCanny, "canny", 1.0, 15.0, 35.0);
                using (eCanny) highTexCannyCount = eCanny.Count;
                QOperatorSet.EdgesSubPix(tImg, out var eSobel, "sobel_fast", 1.0, 15.0, 35.0);
                using (eSobel) highTexSobelCount = eSobel.Count;
            }
            finally
            {
                if (Volatile.Read(ref tRel) == 0) Marshal.FreeHGlobal(tp);
            }
        }
        Require(highTexCannyCount > 0 && highTexSobelCount > 0,
            $"c3a01a3e9 高纹理 uint8 EdgesSubPix 异常：canny={highTexCannyCount}, sobel_fast={highTexSobelCount}");

        double reducedDomainMeanCenter;
        {
            const int fw = 64, fh = 64;
            var fBuf = new float[fw * fh];
            Array.Fill(fBuf, float.NaN);
            for (var y = 12; y <= 52; y++)
                for (var x = 12; x <= 52; x++)
                    fBuf[y * fw + x] = 100.0f;
            var fp = Marshal.AllocHGlobal(fBuf.Length * sizeof(float));
            var fRel = 0;
            try
            {
                Marshal.Copy(fBuf, 0, fp, fBuf.Length);
                using var fImg = QImage.FromExternalBuffer(fp, (nuint)(fBuf.Length * sizeof(float)), (nuint)(fw * sizeof(float)), fw, fh, "real", 1, "gray",
                    onRelease: () => { Interlocked.Increment(ref fRel); Marshal.FreeHGlobal(fp); });
                QOperatorSet.GenRectangle1(out var fDom, 12.0, 12.0, 52.0, 52.0);
                using (fDom)
                {
                    QOperatorSet.ReduceDomain(fImg, fDom, out var fRed);
                    using (fRed)
                    {
                        QOperatorSet.MeanImage(fRed, out var fMean, 5, 5);
                        using (fMean)
                        {
                            using var rr = QTuple.From(32);
                            using var cc = QTuple.From(32);
                            QOperatorSet.GetGrayval(fMean, rr, cc, out var gv);
                            using (gv) reducedDomainMeanCenter = gv.GetDouble(0);
                        }
                    }
                }
            }
            finally
            {
                if (Volatile.Read(ref fRel) == 0) Marshal.FreeHGlobal(fp);
            }
        }
        Require(double.IsFinite(reducedDomainMeanCenter) && Math.Abs(reducedDomainMeanCenter - 100.0) < 1e-3,
            $"c3a01a3e9 Float32 Reduced-Domain 域外 NaN 污染修复回归失败：center={reducedDomainMeanCenter}");

        return new
        {
            SdkVersion = sdkVersion,
            QiVisionDllPath = coreDll,
            QiVisionDllBytes = coreInfo.Length,
            QiVisionDllSha256 = coreSha,
            QiVisionCDllPath = capiDll,
            QiVisionCDllBytes = capiInfo.Length,
            QiVisionCDllSha256 = capiSha,
            QiVisionNativeDllBytes = nativeInfo.Length,
            QiVisionNativeDllSha256 = nativeSha,
            GigeVisionSymbolsBound = hasQvOpenGige && hasQvForceGige,
            Wave1To3ExportsVerified = waveExportsFound,
            Capi22UtilitiesVerified = capi22UtilitiesFound,
            CommercialEulaVerified = true,
            SetGrayvalCowExternalByte = externalByteAfterSet,
            SetGrayvalCowHandleReadback = handleByteAfterSet,
            SetGrayvalCowReleaseCount = cowReleased,
            RuntimePrivatePresent = false,
            ExternalBufferPaddedDiameterPx = extDia,
            ExternalBufferReleaseCount = releaseCount,
            ExternalBufferFailPathReleaseCount = failReleaseCount,
            ExtensionPackagesLoaded = extPkgs.Length,
            ExtensionOperatorsListed = extOps.Length,
            ThreadNumVerified = new[] { tSet2, tSet1, tRestored },
            DefaultGlobalComputeDevicePolicy = defaultGlobalGpuPolicy,
            ComputeDevicePolicy = gpuPolicy,
            GlobalMemCacheUsedAfterIdle = cacheUsedAfterIdle,
            CancelInterrupted = cancelInterrupted,
            CancelMessage = cancelMessage,
            RecoveredAfterCancel = recoveredOk,
            ChinesePathOriginRow = zhOriginRow,
            ChinesePathOriginCol = zhOriginCol,
            ChinesePathMatchScore = zhMatchScore,
            Float32NanRejected = nanRejected,
            ReleaseCallbackExceptionIsolated = cbThrowTriggered == 1,
            ConcurrentDisposeRounds = concurrentDisposeCompleted,
            MultiThreadStressPassed = stressErrors.IsEmpty,
            RotatedChessboardRightHandedDet = chessDet90,
            FullCircleArcSeamPairs = seamPairsFound,
            HighTextureEdgesSubPixCanny = highTexCannyCount,
            HighTextureEdgesSubPixSobelFast = highTexSobelCount,
            Float32ReducedDomainNanIsolatedMean = reducedDomainMeanCenter
        };
    }

    private static void WriteGray8Png(string path, int w, int h, byte[] pixels)
    {
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Gray8, null, pixels, w);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static void WriteChessboardPng(string path, int w, int h, int cols, int rows, int sq, int ox, int oy)
    {
        var buf = new byte[w * h];
        Array.Fill(buf, (byte)235);
        for (var y = oy; y < oy + (rows + 1) * sq && y < h; y++)
            for (var x = ox; x < ox + (cols + 1) * sq && x < w; x++)
                if (((y - oy) / sq + (x - ox) / sq) % 2 == 0) buf[y * w + x] = 20;
        WriteGray8Png(path, w, h, buf);
    }

    private static void WriteCircleGridPng(string path, int w, int h, int cols, int rows, int sp, int ox, int oy)
    {
        var buf = new byte[w * h];
        Array.Fill(buf, (byte)235);
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < cols; c++)
            {
                double cy = oy + r * sp, cx = ox + c * sp;
                for (var y = Math.Max(0, (int)cy - 18); y <= Math.Min(h - 1, (int)cy + 18); y++)
                    for (var x = Math.Max(0, (int)cx - 18); x <= Math.Min(w - 1, (int)cx + 18); x++)
                        if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= 13 * 13) buf[y * w + x] = 25;
            }
        WriteGray8Png(path, w, h, buf);
    }

    private static void WriteCalibratedTargetPng(string path, int w, int h, double circleDiaPx, double barWidthPx)
    {
        var buf = new byte[w * h];
        Array.Fill(buf, (byte)25);
        double cx = w / 2.0, cy = h / 2.0, r = circleDiaPx / 2.0;
        double barHalf = barWidthPx / 2.0;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                if (d <= r) buf[y * w + x] = 230;
                if (y >= 32 && y <= 104 && Math.Abs(x - cx) <= barHalf) buf[y * w + x] = 230;
            }
        WriteGray8Png(path, w, h, buf);
    }

    private static void WriteWidthNotchPng(string path, int w, int h)
    {
        var buf = new byte[w * h];
        Array.Fill(buf, (byte)25);
        for (var y = 0; y < h; y++)
            for (var x = 60; x < 580; x++)
            {
                var halfH = (x >= 295 && x <= 345) ? 43 : 50; // 100 px bar with 86 px local notch
                if (Math.Abs(y - 240) <= halfH) buf[y * w + x] = 230;
            }
        WriteGray8Png(path, w, h, buf);
    }

    private static void WriteGearPng(string path, int w, int h, int teeth, int missingToothIndex)
    {
        var buf = new byte[w * h];
        Array.Fill(buf, (byte)25);
        double cx = w / 2.0, cy = h / 2.0;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                double dx = x - cx, dy = y - cy, rad = Math.Sqrt(dx * dx + dy * dy);
                double ang = Math.Atan2(-dy, dx); if (ang < 0) ang += Math.Tau;
                int sector = (int)(ang / (Math.Tau / (teeth * 2)));
                int toothIdx = sector / 2;
                if (rad >= 76 && rad <= 144 && sector % 2 == 0 && toothIdx != missingToothIndex)
                    buf[y * w + x] = 232;
            }
        WriteGray8Png(path, w, h, buf);
    }

    private static void CreateMultiModelSceneWithIncompletePart(string platePath, string stampedPath, string outputPath)
    {
        var plate = new BitmapImage(); plate.BeginInit(); plate.CacheOption = BitmapCacheOption.OnLoad; plate.UriSource = new Uri(Path.GetFullPath(platePath)); plate.EndInit();
        var stamped = new BitmapImage(); stamped.BeginInit(); stamped.CacheOption = BitmapCacheOption.OnLoad; stamped.UriSource = new Uri(Path.GetFullPath(stampedPath)); stamped.EndInit();

        // Canvas holds full plate on left (0..plateW), full stamped-part on top-right, and a cut-off stamped-part on lower-right edge (35% clipped off right boundary)
        var outW = plate.PixelWidth + stamped.PixelWidth + 90;
        var outH = Math.Max(plate.PixelHeight, stamped.PixelHeight * 3 + 120);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(22, 24, 28)), null, new Rect(0, 0, outW, outH));
            dc.DrawImage(plate, new Rect(0, 0, plate.PixelWidth, plate.PixelHeight));
            // Complete stamped part well inside frame
            dc.DrawImage(stamped, new Rect(plate.PixelWidth + 40, 120, stamped.PixelWidth, stamped.PixelHeight));
            // Incomplete stamped part protruding past the right frame boundary (left positioning feature is inside frame so FindShapeModels locates it cleanly, while right edge measurement ROI extends outside width!)
            var cutX = outW - 185;
            dc.DrawImage(stamped, new Rect(cutX, 460, stamped.PixelWidth, stamped.PixelHeight));
        }
        var rtb = new RenderTargetBitmap(outW, outH, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(outputPath);
        enc.Save(fs);
    }
}
