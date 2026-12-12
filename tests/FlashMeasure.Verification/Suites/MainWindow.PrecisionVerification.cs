using System.IO;
using System.Windows;
using FlashMeasure.Core;

namespace FlashMeasure.App;

public partial class MainWindow
{
    internal async Task<object> VerifyPrecisionMetrologyAsync(string root, BoardCalibrationResult? calibration = null)
    {
        const double pixelsPerMm = 9.6;
        const double lineDeviation = 8 / pixelsPerMm;
        const double roundness = 16 / pixelsPerMm;
        const double inscribedDiameter = 140 / pixelsPerMm;
        const int width = 640;
        const int height = 480;

        if (calibration is null)
        {
            var boardPath = Path.Combine(root, "precision-board.png");
            WriteChessboardPng(boardPath, width, height, 7, 5, 48, 128, 96);
            calibration = await _engine.SolveBoardCalibrationAsync(boardPath, "chessboard", 7, 5, 5.0, "mm");
        }
        Require(calibration.PointCount == 35 && calibration.RmsPx < .25 && calibration.RmsWorld < .03,
            "棋盘格标定未达到验收精度。");
        var calibrationPath = Path.Combine(root, "precision-board.fmcal");
        ProgramStorage.SaveCalibration(calibration.Settings, calibrationPath);

        var targetPath = Path.Combine(root, "precision-target.png");
        var openHolePath = Path.Combine(root, "precision-open-hole.png");
        WriteTarget(targetPath, false);
        WriteTarget(openHolePath, true);
        SetMode(false);
        New_Click(this, new RoutedEventArgs());
        await LoadImage(targetPath);
        _program.Name = "毫米精密计量";
        _program.Calibration = ProgramStorage.LoadCalibration(calibrationPath);

        var line = new MeasurementItem
        {
            Name = "台阶边缘", Kind = MeasurementKind.Line, ShowInResults = false, EvaluateTolerance = false,
            Roi = new() { X1 = 72, Y1 = 94, X2 = 568, Y2 = 94, SearchWidth = 16 },
            EdgeTransition = "positive", EdgeThreshold = 15, CaliperCount = 64,
            MeasureSelect = "first", OutlierDistanceThreshold = 0.4
        };
        var ellipse = new MeasurementItem
        {
            Name = "椭圆孔", Kind = MeasurementKind.Circle, ShowInResults = false, EvaluateTolerance = false,
            Roi = new() { CenterX = 320, CenterY = 315, Radius = 78, SearchWidth = 18 },
            EdgeTransition = "positive", MeasureSelect = "first", EdgeThreshold = 15, CaliperCount = 96,
            OutlierDistanceThreshold = 12
        };
        _program.Items.Add(line);
        _program.Items.Add(ellipse);

        var straight = new MeasurementItem
        {
            Name = "最小区域直线度", Kind = MeasurementKind.Straightness, ValueMode = "minimum-zone",
            ReferenceA = line.Id, Nominal = 0, LowerTolerance = 0, UpperTolerance = 1.0
        };
        var round = new MeasurementItem
        {
            Name = "最小区域圆度", Kind = MeasurementKind.Circularity, ValueMode = "minimum-zone",
            ReferenceA = ellipse.Id, Nominal = 0, LowerTolerance = 0, UpperTolerance = 2.0
        };
        var hole = new MeasurementItem
        {
            Name = "最大内切圆直径", Kind = MeasurementKind.Circle, ValueMode = "maximum-inscribed",
            Roi = ellipse.Roi, EdgeTransition = ellipse.EdgeTransition, MeasureSelect = ellipse.MeasureSelect,
            EdgeThreshold = ellipse.EdgeThreshold, CaliperCount = ellipse.CaliperCount,
            MicAccuracy = .003, Nominal = inscribedDiameter, LowerTolerance = -.09, UpperTolerance = .09
        };
        var results = new List<ItemResult>();
        foreach (var item in new[] { straight, round, hole })
        {
            var editor = CreateToolEditor(null);
            App.PrepareHiddenVerification(editor);
            editor.Show();
            editor.SetDraftForVerification(item);
            await editor.PreviewForVerificationAsync();
            var preview = editor.LastPreviewRun?.Items.Single(i => i.ItemId == item.Id)
                ?? throw new InvalidOperationException($"未得到「{item.Name}」的预览结果。");
            Require(preview.Verdict == "OK" && preview.Unit == "mm", $"「{item.Name}」预览：{preview.Verdict} {preview.Message}");
            results.Add(preview);
            var applied = editor.ApplyDraftForVerification();
            editor.Close();
            CommitToolDraft(applied);
        }

        Check(results[0], lineDeviation, .035, "MZ");
        Check(results[1], roundness, .06, "MZ");
        Check(results[2], inscribedDiameter, .07, "MIC");
        Require(results[0].EdgePoints.Count == line.CaliperCount,
            "最小区域直线度丢弃了拟合离群测点。");
        Require(results[2].ValueUpperBound >= results[2].Value, "最大内切圆直径区间无效。");

        var programPath = Path.Combine(root, "precision-metrology.fmprog");
        await SaveProgramAt(programPath);
        await OpenProgramForMode(programPath);
        await RunCycle();
        var reopened = _lastRun ?? throw new InvalidOperationException("精密计量程序重开未返回测量结果。");
        Require(reopened.Verdict == "OK", $"精密计量程序重开复测：{reopened.Verdict} {reopened.Message}");
        Require(_program.Calibration.Method == "projective" && _program.Calibration.Unit == "mm" &&
                _program.Items.Single(i => i.Id == straight.Id).ValueMode == "minimum-zone" &&
                _program.Items.Single(i => i.Id == round.Id).ValueMode == "minimum-zone" &&
                _program.Items.Single(i => i.Id == hole.Id) is { ValueMode: "maximum-inscribed", MicAccuracy: .003 },
            "精密计量程序重开后标定或评定方式丢失。");
        foreach (var measured in results)
        {
            var after = reopened.Items.Single(i => i.ItemId == measured.ItemId);
            Require(after.Value == measured.Value && after.Verdict == measured.Verdict &&
                    after.EvaluationMethod == measured.EvaluationMethod && after.ValueUpperBound == measured.ValueUpperBound,
                $"「{measured.Name}」保存重开后的测量结果发生变化。");
        }

        var html = SingleMeasurementReport.BuildHtml(reopened);
        Require(html.Contains("最小区域直线度（MZ）") && html.Contains("最小区域圆度（MZ）") &&
                html.Contains("亚像素最大内切圆（MIC）") && html.Contains("直径范围"),
            "报告缺少实际评定方法或最大内切圆的直径范围。");
        File.WriteAllText(Path.Combine(root, "precision-report.html"), html);

        var limits = ProgramStorage.Snapshot(_program);
        var mic = limits.Items.Single(i => i.Id == hole.Id);
        mic.UpperTolerance = -.15;
        mic.LowerTolerance = -.3;
        var rejectedRun = await _engine.RunAsync(limits, targetPath);
        var rejected = rejectedRun.Items.Single(i => i.ItemId == hole.Id);
        Require(rejected.Verdict == "NG" && rejectedRun.Verdict == "NG", "孔径区间完全超差时必须判 NG。");

        mic.MicAccuracy = .2;
        mic.UpperTolerance = 1;
        var coarse = (await _engine.RunAsync(limits, targetPath)).Items.Single(i => i.ItemId == hole.Id);
        Require(coarse.Value is double && coarse.ValueUpperBound > coarse.Value,
            "用于验收公差边界的直径区间没有宽度。");
        mic.Nominal = 0;
        mic.LowerTolerance = (coarse.Value!.Value + coarse.ValueUpperBound!.Value) / 2;
        mic.UpperTolerance = mic.LowerTolerance + .5;
        var uncertainRun = await _engine.RunAsync(limits, targetPath);
        var uncertain = uncertainRun.Items.Single(i => i.ItemId == hole.Id);
        Require(uncertain.Verdict == "未测出" && uncertainRun.Verdict == "未测出" && uncertain.Message.Contains("跨越公差"),
            "直径区间跨越公差时应要求复测。");

        var missingRun = await _engine.RunAsync(_program, openHolePath);
        var missing = missingRun.Items.Single(i => i.ItemId == hole.Id);
        Require(missing.Verdict == "未测出" && missingRun.Verdict == "未测出" && missing.Message.Contains("孔壁"),
            "有缺口的孔壁应停止最大内切圆评定。");

        var legacy = ProgramStorage.Snapshot(_program);
        var legacyLine = legacy.Items.Single(i => i.Id == straight.Id);
        legacyLine.ValueMode = "";
        legacy.Items.Single(i => i.Id == round.Id).ValueMode = "default";
        var legacyRun = await _engine.RunAsync(legacy, targetPath);
        Require(legacyRun.Items.Single(i => i.ItemId == straight.Id).EvaluationMethod.Contains("拟合直线法向残差") &&
                legacyRun.Items.Single(i => i.ItemId == round.Id).EvaluationMethod.Contains("拟合基准圆径向峰谷差"),
            "旧工程的拟合评定被改写。");

        object Receipt(ItemResult item, double expected) => new
        {
            ExpectedMm = expected, MeasuredMm = item.Value, UpperBoundMm = item.ValueUpperBound,
            Points = item.EdgePoints.Count, item.Verdict, item.EvaluationMethod
        };
        return new
        {
            Fixture = "棋盘格与独立阶差/椭圆孔图像",
            calibration.PointCount, calibration.RmsPx, calibration.RmsWorld,
            Straightness = Receipt(results[0], lineDeviation),
            Roundness = Receipt(results[1], roundness),
            InscribedDiameter = Receipt(results[2], inscribedDiameter),
            Reopened = reopened.Verdict, Rejected = rejected.Verdict,
            Uncertain = uncertain.Message, MissingHoleWall = missing.Message, LegacyFittedReference = true
        };

        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        static void Check(ItemResult item, double expected, double tolerance, string method) =>
            Require(item.Value is double actual && Math.Abs(actual - expected) <= tolerance &&
                    item.EvaluationMethod.Contains(method, StringComparison.Ordinal),
                $"{item.Name}：预计 {expected:G8} mm，实测 {item.Value:G8} mm，{item.Message}");

        static void WriteTarget(string path, bool missingWall)
        {
            var pixels = new byte[width * height];
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                double level;
                if (y < 175)
                {
                    var edgeY = x is >= 280 and <= 360 ? 98 : 90;
                    level = Math.Clamp((y - edgeY + .5) / 1.5 + .5, 0, 1);
                }
                else
                {
                    var dx = x - 320;
                    var dy = y - 315;
                    var radial = Math.Sqrt(dx * dx / (86.0 * 86) + dy * dy / (70.0 * 70));
                    level = missingWall && dx > 0 && Math.Abs(dy) <= 18
                        ? 0
                        : Math.Clamp((radial - 1) * 70 / 1.5 + .5, 0, 1);
                }
                pixels[y * width + x] = (byte)Math.Round(25 + 205 * level);
            }
            WriteGray8Png(path, width, height, pixels);
        }
    }
}
