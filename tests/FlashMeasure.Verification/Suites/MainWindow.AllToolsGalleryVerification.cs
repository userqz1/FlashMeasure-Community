using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FlashMeasure.Core;

namespace FlashMeasure.App;

public partial class MainWindow
{
    /// <summary>
    /// Exhaustive 45-tool visual & geometric verification gallery covering EVERY MeasurementKind
    /// across all 5 instrument tabs (基本测量 / 辅助工具 / 应用工具 / 几何公差 / 要素工具).
    /// Exports uncluttered per-group full-window PNGs so every single tool's geometry, label,
    /// extension lines, arrowheads, and inspector controls can be visually audited.
    /// </summary>
    internal async Task<object> VerifyAllToolsGalleryAsync(string root)
    {
        static void Require(bool pass, string msg) { if (!pass) throw new InvalidOperationException(msg); }

        static double PointToLineDist(ImagePoint p, ImagePoint l0, ImagePoint l1)
        {
            var dx = l1.X - l0.X; var dy = l1.Y - l0.Y;
            var len = Math.Sqrt(dx * dx + dy * dy);
            return len < 1e-9 ? double.NaN : Math.Abs(dx * (p.Y - l0.Y) - dy * (p.X - l0.X)) / len;
        }

        static double ProjectionT(ImagePoint p, ImagePoint l0, ImagePoint l1)
        {
            var dx = l1.X - l0.X; var dy = l1.Y - l0.Y;
            var lenSq = dx * dx + dy * dy;
            return lenSq < 1e-9 ? double.NaN : ((p.X - l0.X) * dx + (p.Y - l0.Y) * dy) / lenSq;
        }

        var coveredKinds = new HashSet<MeasurementKind>();
        var galleryFiles = new List<string>();

        void RecordRunCoverage(RunResult run, params MeasurementKind[] expectedKinds)
        {
            foreach (var k in expectedKinds)
            {
                var hits = run.Items.Where(r => r.Kind == k).ToList();
                Require(hits.Count > 0, $"图鉴场景缺少预期工具：{k}");
                foreach (var h in hits)
                    Require(h.Verdict is "OK" or "参考", $"工具 {k} ({h.Name}) 未测出：{h.Verdict} / {h.Message}");
                coveredKinds.Add(k);
            }
        }

        async Task ResetSceneAsync(string imagePath, int tabIndex)
        {
            SetMode(false);
            New_Click(this, new RoutedEventArgs());
            await LoadImage(imagePath);
            _program.Template.Enabled = false;
            _program.Datum.Enabled = false;
            _program.CadOverlay.Enabled = false;
            _program.CadOverlay.Visible = false;
            _program.Items.Clear();
            ToolsTabs.SelectedIndex = tabIndex;
        }

        async Task<RunResult> MeasureAndCaptureAsync(string fileName, string selectId = "")
        {
            RefreshProgram();
            await RunCycle();
            var run = _lastRun ?? throw new InvalidOperationException($"场景 {fileName} 未产生测量结果。");
            SelectItem(selectId);
            CanvasView.FitToView();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var outPath = Path.Combine(root, fileName);
            await App.ExportVisual(this, outPath);
            galleryFiles.Add(fileName);
            return run;
        }

        var refImg = Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "plate-ref", "reference.png");
        var repImg = Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "plate-ref", "real-repositioned.png");
        var icPinImg = Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "leads-profile", "leads.png");
        var plateDxf = Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "plate-ref", "engineering-drawing.dxf");

        // =========================================================================
        // 1. TAB 1: 基本测量 (7/7: Circle, Arc, Distance, Angle, CoordinateX, CoordinateY, Calculation)
        // =========================================================================
        await ResetSceneAsync(refImg, 0);
        var bTop = new MeasurementItem { Id = "b-top", Name = "辅助直线_1", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 180, Y1 = 153, X2 = 1090, Y2 = 138, SearchWidth = 12 } };
        var bLeft = new MeasurementItem { Id = "b-left", Name = "辅助直线_2", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 228, Y1 = 540, X2 = 228, Y2 = 650, SearchWidth = 12 } };
        var bC1 = new MeasurementItem { Id = "b-c1", Name = "圆直径1", Kind = MeasurementKind.Circle, EvaluateTolerance = false, Roi = new() { CenterX = 523, CenterY = 596, Radius = 54, SearchWidth = 12 } };
        var bC2 = new MeasurementItem { Id = "b-c2", Name = "辅助圆_1", Kind = MeasurementKind.Circle, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 274, CenterY = 355, Radius = 54, SearchWidth = 12 } };
        var bArc = new MeasurementItem { Id = "b-arc", Name = "圆弧半径2", Kind = MeasurementKind.Arc, EvaluateTolerance = false, Roi = new() { CenterX = 768, CenterY = 349, Radius = 54, StartAngleDegrees = 20, EndAngleDegrees = 160, SearchWidth = 12 } };
        var bDist = new MeasurementItem { Id = "b-dist", Name = "圆心距3", Kind = MeasurementKind.Distance, ReferenceA = bC1.Id, ReferenceB = bC2.Id, EvaluateTolerance = false };
        var bAng = new MeasurementItem { Id = "b-ang", Name = "两线夹角4", Kind = MeasurementKind.Angle, ReferenceA = bTop.Id, ReferenceB = bLeft.Id, EvaluateTolerance = false };
        var bCoordX = new MeasurementItem { Id = "b-cx", Name = "基准X5", Kind = MeasurementKind.CoordinateX, ReferenceA = bC1.Id, EvaluateTolerance = false };
        var bCoordY = new MeasurementItem { Id = "b-cy", Name = "基准Y6", Kind = MeasurementKind.CoordinateY, ReferenceA = bC2.Id, EvaluateTolerance = false };
        var bCalc = new MeasurementItem { Id = "b-calc", Name = "公式均值7", Kind = MeasurementKind.Calculation, Formula = "(\"圆直径1\"+\"圆心距3\")/2", EvaluateTolerance = false };
        _program.Datum = new DatumSettings { Enabled = true, Mode = "line", LineItemId = bTop.Id };
        _program.Items.AddRange([bTop, bLeft, bC1, bC2, bArc, bDist, bAng, bCoordX, bCoordY, bCalc]);
        var runBasic = await MeasureAndCaptureAsync("gallery-01-basic.png");
        RecordRunCoverage(runBasic, MeasurementKind.Circle, MeasurementKind.Arc, MeasurementKind.Distance,
            MeasurementKind.Angle, MeasurementKind.CoordinateX, MeasurementKind.CoordinateY, MeasurementKind.Calculation);

        // =========================================================================
        // 2. TAB 2A: 辅助工具 — 切线 (外/内/点圆) + 垂线 (垂足在线内/线外) + 平行线 + 点通过线
        //    (Directly verifies the exact TangentLine & PerpendicularLine bugs reported by user!)
        // =========================================================================
        await ResetSceneAsync(refImg, 1);
        var aC1 = new MeasurementItem { Id = "a-c1", Name = "辅助圆_1", Kind = MeasurementKind.Circle, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 274, CenterY = 355, Radius = 54, SearchWidth = 12 } };
        var aC2 = new MeasurementItem { Id = "a-c2", Name = "辅助圆_2", Kind = MeasurementKind.Circle, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 523, CenterY = 596, Radius = 54, SearchWidth = 12 } };
        var aC3 = new MeasurementItem { Id = "a-c3", Name = "辅助圆_3", Kind = MeasurementKind.Circle, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 768, CenterY = 349, Radius = 54, SearchWidth = 12 } };
        // Short top-edge segment right above aC2 (foot INSIDE segment!) and another short segment to the right (foot OUTSIDE segment!)
        var aShortIn = new MeasurementItem { Id = "a-short-in", Name = "短直边A", Kind = MeasurementKind.Line, EvaluateTolerance = false, Roi = new() { X1 = 440, Y1 = 149, X2 = 620, Y2 = 146, SearchWidth = 12 } };
        var aShortOut = new MeasurementItem { Id = "a-short-out", Name = "短直边B", Kind = MeasurementKind.Line, EvaluateTolerance = false, Roi = new() { X1 = 820, Y1 = 142, X2 = 980, Y2 = 140, SearchWidth = 12 } };
        var aEdgePt = new MeasurementItem { Id = "a-pt", Name = "边缘点", Kind = MeasurementKind.Point, EvaluateTolerance = false, Roi = new() { X1 = 310, Y1 = 600, X2 = 345, Y2 = 600, SearchWidth = 12 } };
        // Deliberately use small default LineLength=100 (as created by UI) to prove TangentLine ALWAYS bridges both circles!
        var aTanExt = new MeasurementItem { Id = "a-tan-ext", Name = "外公切线1", Kind = MeasurementKind.TangentLine, ReferenceA = aC1.Id, ReferenceB = aC2.Id, ValueMode = "external", SolutionIndex = 0, LineLength = 100 };
        var aTanInt = new MeasurementItem { Id = "a-tan-int", Name = "内公切线2", Kind = MeasurementKind.TangentLine, ReferenceA = aC2.Id, ReferenceB = aC3.Id, ValueMode = "internal", SolutionIndex = 0, LineLength = 100 };
        var aTanPt = new MeasurementItem { Id = "a-tan-pt", Name = "点圆切线3", Kind = MeasurementKind.TangentLine, ReferenceA = aC1.Id, ReferenceB = aEdgePt.Id, ValueMode = "external", SolutionIndex = 1, LineLength = 100 };
        var aPerpIn = new MeasurementItem { Id = "a-perp-in", Name = "垂线(线内)4", Kind = MeasurementKind.PerpendicularLine, ReferenceA = aShortIn.Id, ReferenceB = aC2.Id };
        var aPerpOut = new MeasurementItem { Id = "a-perp-out", Name = "垂线(延长)5", Kind = MeasurementKind.PerpendicularLine, ReferenceA = aShortOut.Id, ReferenceB = aC3.Id };
        var aPara = new MeasurementItem { Id = "a-para", Name = "平行线6", Kind = MeasurementKind.ParallelLine, ReferenceA = aShortIn.Id, ReferenceB = aC2.Id };
        var aPtAng = new MeasurementItem { Id = "a-ptang", Name = "点通过线7", Kind = MeasurementKind.PointAngleLine, ReferenceA = aC3.Id, ConstructionAngleDegrees = 45, LineLength = 140 };
        _program.Items.AddRange([aC1, aC2, aC3, aShortIn, aShortOut, aEdgePt, aTanExt, aTanInt, aTanPt, aPerpIn, aPerpOut, aPara, aPtAng]);
        var runAuxA = await MeasureAndCaptureAsync("gallery-02-aux-tangents-perp.png", selectId: aTanExt.Id);
        RecordRunCoverage(runAuxA, MeasurementKind.TangentLine, MeasurementKind.PerpendicularLine, MeasurementKind.ParallelLine, MeasurementKind.PointAngleLine);

        // Strict geometric proof for TangentLine (both circles genuinely connected, tangency residuals < 1e-3 px!)
        var rC1 = runAuxA.Items.Single(r => r.ItemId == aC1.Id);
        var rC2 = runAuxA.Items.Single(r => r.ItemId == aC2.Id);
        var rC3 = runAuxA.Items.Single(r => r.ItemId == aC3.Id);
        var rTanExt = runAuxA.Items.Single(r => r.ItemId == aTanExt.Id);
        var rTanInt = runAuxA.Items.Single(r => r.ItemId == aTanInt.Id);
        Require(rTanExt.Geometry.Count == 2 && rTanExt.EdgePoints.Count == 2, "外公切线缺少完整端点或双切点。");
        var tExt0 = ProjectionT(rTanExt.EdgePoints[0], rTanExt.Geometry[0], rTanExt.Geometry[1]);
        var tExt1 = ProjectionT(rTanExt.EdgePoints[1], rTanExt.Geometry[0], rTanExt.Geometry[1]);
        Require(tExt0 is > 0.02 and < 0.98 && tExt1 is > 0.02 and < 0.98,
            $"外公切线线段未完整连接两圆切点：t1={tExt0:0.000}, t2={tExt1:0.000}");
        Require(Math.Abs(PointToLineDist(rC1.Geometry[0], rTanExt.Geometry[0], rTanExt.Geometry[1]) - rC1.Radius) < 1e-3 &&
                Math.Abs(PointToLineDist(rC2.Geometry[0], rTanExt.Geometry[0], rTanExt.Geometry[1]) - rC2.Radius) < 1e-3,
            "外公切线到两圆心距离与半径不一致。");
        var tInt0 = ProjectionT(rTanInt.EdgePoints[0], rTanInt.Geometry[0], rTanInt.Geometry[1]);
        var tInt1 = ProjectionT(rTanInt.EdgePoints[1], rTanInt.Geometry[0], rTanInt.Geometry[1]);
        Require(tInt0 is > 0.02 and < 0.98 && tInt1 is > 0.02 and < 0.98,
            $"内公切线线段未完整连接两圆切点：t1={tInt0:0.000}, t2={tInt1:0.000}");
        // Verify new GeneralQuickBar solution chips rendered for selected TangentLine!
        Require(GenAuxRowSection.Visibility == Visibility.Visible && GenAuxRowPanel.Children.Count == 2,
            $"TangentLine 右侧应显示 2 个切线位置快捷芯片，实际={GenAuxRowPanel.Children.Count}");

        // Strict geometric proof for PerpendicularLine (connects foot & through at 90.00°, emits dashed extension when outside, emits right-angle ┐!)
        var rShortIn = runAuxA.Items.Single(r => r.ItemId == aShortIn.Id);
        var rPerpIn = runAuxA.Items.Single(r => r.ItemId == aPerpIn.Id);
        var rPerpOut = runAuxA.Items.Single(r => r.ItemId == aPerpOut.Id);
        Require(rPerpIn.Geometry.Count == 2 && rPerpIn.EdgePoints.Count == 2 && rPerpIn.SampleGeometry.Count == 1,
            "垂线(线内)未输出垂足、经过点或直角符号。");
        var perpDot = Math.Abs(
            ((rShortIn.Geometry[1].X - rShortIn.Geometry[0].X) * (rPerpIn.Geometry[1].X - rPerpIn.Geometry[0].X) +
             (rShortIn.Geometry[1].Y - rShortIn.Geometry[0].Y) * (rPerpIn.Geometry[1].Y - rPerpIn.Geometry[0].Y)) /
            (Math.Sqrt(Math.Pow(rShortIn.Geometry[1].X - rShortIn.Geometry[0].X, 2) + Math.Pow(rShortIn.Geometry[1].Y - rShortIn.Geometry[0].Y, 2)) *
             Math.Sqrt(Math.Pow(rPerpIn.Geometry[1].X - rPerpIn.Geometry[0].X, 2) + Math.Pow(rPerpIn.Geometry[1].Y - rPerpIn.Geometry[0].Y, 2))));
        Require(perpDot < 1e-4, $"垂线与基准直线夹角偏离 90°：|cos|={perpDot:G5}");
        var pFootT = ProjectionT(rPerpIn.EdgePoints[0], rPerpIn.Geometry[0], rPerpIn.Geometry[1]);
        var pThroughT = ProjectionT(rPerpIn.EdgePoints[1], rPerpIn.Geometry[0], rPerpIn.Geometry[1]);
        Require(pFootT is > 0.01 and < 0.99 && pThroughT is > 0.01 and < 0.99,
            $"垂线未完整连接基准线垂足与圆心：tFoot={pFootT:0.000}, tThrough={pThroughT:0.000}");
        Require(rPerpOut.ExtensionLines.Count == 1, "垂足落在短直边外部时，垂线应生成虚线延长线。");

        // =========================================================================
        // 3. TAB 2B: 辅助工具 — 中点 + 交点 + 圆心点 + 结合直线 + 结合圆 + 中心线
        // =========================================================================
        await ResetSceneAsync(refImg, 1);
        var pC1 = new MeasurementItem { Id = "p-c1", Name = "辅助圆_1", Kind = MeasurementKind.Circle, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 274, CenterY = 355, Radius = 54, SearchWidth = 12 } };
        var pC2 = new MeasurementItem { Id = "p-c2", Name = "辅助圆_2", Kind = MeasurementKind.Circle, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 518, CenterY = 351, Radius = 54, SearchWidth = 12 } };
        var pC3 = new MeasurementItem { Id = "p-c3", Name = "辅助圆_3", Kind = MeasurementKind.Circle, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 768, CenterY = 349, Radius = 54, SearchWidth = 12 } };
        var pTopL = new MeasurementItem { Id = "p-topl", Name = "辅助直线_1", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 220, Y1 = 152, X2 = 460, Y2 = 148, SearchWidth = 12 } };
        var pTopR = new MeasurementItem { Id = "p-topr", Name = "辅助直线_2", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 680, Y1 = 145, X2 = 960, Y2 = 140, SearchWidth = 12 } };
        var pVert = new MeasurementItem { Id = "p-vert", Name = "辅助直线_3", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 228, Y1 = 540, X2 = 228, Y2 = 650, SearchWidth = 12 } };
        var pArcA = new MeasurementItem { Id = "p-arca", Name = "辅助弧_1", Kind = MeasurementKind.Arc, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 523, CenterY = 596, Radius = 54, StartAngleDegrees = 10, EndAngleDegrees = 140, SearchWidth = 12 } };
        var pArcB = new MeasurementItem { Id = "p-arcb", Name = "辅助弧_2", Kind = MeasurementKind.Arc, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 523, CenterY = 596, Radius = 54, StartAngleDegrees = 190, EndAngleDegrees = 320, SearchWidth = 12 } };
        var pMid = new MeasurementItem { Id = "p-mid", Name = "中点1", Kind = MeasurementKind.Midpoint, ReferenceA = pC1.Id, ReferenceB = pC2.Id };
        var pInter = new MeasurementItem { Id = "p-inter", Name = "交点2", Kind = MeasurementKind.Intersection, ReferenceA = pTopL.Id, ReferenceB = pVert.Id };
        var pCenter = new MeasurementItem { Id = "p-ctr", Name = "圆心点3", Kind = MeasurementKind.CircleCenter, ReferenceA = pC3.Id };
        var pCombL = new MeasurementItem { Id = "p-combl", Name = "结合直线4", Kind = MeasurementKind.CombineLine, ReferenceA = pTopL.Id, ReferenceB = pTopR.Id };
        var pCombC = new MeasurementItem { Id = "p-combc", Name = "结合圆5", Kind = MeasurementKind.CombineCircle, ReferenceA = pArcA.Id, ReferenceB = pArcB.Id, EvaluateTolerance = false };
        var pCenterL = new MeasurementItem { Id = "p-cl", Name = "中心线6", Kind = MeasurementKind.CenterLine, Roi = new() { X1 = 278, Y1 = 555, X2 = 278, Y2 = 640, SearchWidth = 70 }, SampleCount = 20, MinimumSamples = 10, SelectionMode = "first", ProfileSigma = 1 };
        _program.Items.AddRange([pC1, pC2, pC3, pTopL, pTopR, pVert, pArcA, pArcB, pMid, pInter, pCenter, pCombL, pCombC, pCenterL]);
        var runAuxB = await MeasureAndCaptureAsync("gallery-03-aux-points-combine.png");
        RecordRunCoverage(runAuxB, MeasurementKind.Midpoint, MeasurementKind.Intersection, MeasurementKind.CircleCenter,
            MeasurementKind.CombineLine, MeasurementKind.CombineCircle, MeasurementKind.CenterLine);
        Require(runAuxB.Items.Single(r => r.ItemId == pInter.Id).ExtensionLines.Count >= 1, "外延交点应带有虚线延长指引线。");
        Require(runAuxB.Items.Single(r => r.ItemId == pMid.Id).ExtensionLines.Count == 1, "中点应带有连线指引线。");

        // =========================================================================
        // 4. TAB 2C: 辅助工具 — 相切圆 (选中展示4象限芯片!) + 中间圆 + 近似直线 + 近似圆
        // =========================================================================
        await ResetSceneAsync(refImg, 1);
        var fC1 = new MeasurementItem { Id = "f-c1", Name = "辅助圆_1", Kind = MeasurementKind.Circle, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 274, CenterY = 355, Radius = 54, SearchWidth = 12 } };
        var fC2 = new MeasurementItem { Id = "f-c2", Name = "辅助圆_2", Kind = MeasurementKind.Circle, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 518, CenterY = 351, Radius = 54, SearchWidth = 12 } };
        var fC3 = new MeasurementItem { Id = "f-c3", Name = "辅助圆_3", Kind = MeasurementKind.Circle, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 523, CenterY = 596, Radius = 54, SearchWidth = 12 } };
        var fTop = new MeasurementItem { Id = "f-top", Name = "辅助直线_1", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 180, Y1 = 153, X2 = 1090, Y2 = 138, SearchWidth = 12 } };
        var fVert = new MeasurementItem { Id = "f-vert", Name = "辅助直线_2", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 228, Y1 = 540, X2 = 228, Y2 = 650, SearchWidth = 12 } };
        var fTanCirc = new MeasurementItem { Id = "f-tanc", Name = "相切圆1", Kind = MeasurementKind.TangentCircle, ReferenceA = fTop.Id, ReferenceB = fVert.Id, ValueMode = "fixed-radius", ConstructionRadius = 42, SolutionIndex = 0 };
        var fMidCirc = new MeasurementItem { Id = "f-midc", Name = "中间圆2", Kind = MeasurementKind.MidCircle, ReferenceA = fC1.Id, ReferenceB = fC2.Id, EvaluateTolerance = false };
        var fApproxL = new MeasurementItem { Id = "f-appl", Name = "近似直线3", Kind = MeasurementKind.ApproxLine, ReferenceIds = [fC1.Id, fC2.Id, fC3.Id] };
        var fApproxC = new MeasurementItem { Id = "f-appc", Name = "近似圆4", Kind = MeasurementKind.ApproxCircle, ReferenceIds = [fC1.Id, fC2.Id, fC3.Id], EvaluateTolerance = false };
        _program.Items.AddRange([fC1, fC2, fC3, fTop, fVert, fTanCirc, fMidCirc, fApproxL, fApproxC]);
        var runAuxC = await MeasureAndCaptureAsync("gallery-04-aux-circles-fit.png", selectId: fTanCirc.Id);
        RecordRunCoverage(runAuxC, MeasurementKind.TangentCircle, MeasurementKind.MidCircle, MeasurementKind.ApproxLine, MeasurementKind.ApproxCircle);
        Require(GenAuxRowSection.Visibility == Visibility.Visible && GenAuxRowPanel.Children.Count == 4,
            $"TangentCircle 右侧应显示 4 个相切象限芯片，实际={GenAuxRowPanel.Children.Count}");

        // =========================================================================
        // 5. TAB 3A: 应用工具 (真实图像) — 宽度 + 粗细/平行厚度 + 角R + 面积周长 + 圆径十字
        // =========================================================================
        await ResetSceneAsync(refImg, 2);
        var appTop = new MeasurementItem { Id = "app-top", Name = "辅助直线_1", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 180, Y1 = 153, X2 = 1090, Y2 = 138, SearchWidth = 12 } };
        var appBot = new MeasurementItem { Id = "app-bot", Name = "辅助直线_2", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 180, Y1 = 722, X2 = 1100, Y2 = 704, SearchWidth = 12 } };
        var appCirc = new MeasurementItem { Id = "app-c", Name = "辅助圆_1", Kind = MeasurementKind.Circle, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 523, CenterY = 596, Radius = 54, SearchWidth = 12 } };
        var appWidth = new MeasurementItem { Id = "app-w", Name = "矩形宽度1", Kind = MeasurementKind.EdgeWidth, Roi = new() { X1 = 278, Y1 = 560, X2 = 278, Y2 = 635, SearchWidth = 70 }, SampleCount = 20, MinimumSamples = 10, SelectionMode = "first", ProfileSigma = 1, EvaluateTolerance = false };
        var appThick = new MeasurementItem { Id = "app-thk", Name = "板厚2", Kind = MeasurementKind.Thickness, ReferenceA = appTop.Id, ReferenceB = appBot.Id, ValueMode = "average", EvaluateTolerance = false };
        var appCross = new MeasurementItem { Id = "app-cross", Name = "圆径十字3", Kind = MeasurementKind.CircleCross, ReferenceA = appCirc.Id, ValueMode = "x-span", EvaluateTolerance = false };
        var appArea = new MeasurementItem { Id = "app-area", Name = "面积4", Kind = MeasurementKind.AreaPerimeter, ValueMode = "area", Roi = new() { X1 = 205, Y1 = 505, X2 = 355, Y2 = 695 }, EdgeThreshold = 20, EvaluateTolerance = false };
        _program.Items.AddRange([appTop, appBot, appCirc, appWidth, appThick, appCross, appArea]);
        var runAppReal = await MeasureAndCaptureAsync("gallery-05-app-real.png");
        RecordRunCoverage(runAppReal, MeasurementKind.EdgeWidth, MeasurementKind.Thickness, MeasurementKind.CircleCross, MeasurementKind.AreaPerimeter);
        Require(CanvasView.Overlays.Any(o => o.Id == appThick.Id && o.Kind == "dimension"), "粗细/厚度应以双箭头 dimension 形式渲染。");

        // =========================================================================
        // 6A. TAB 3B: 应用工具 (特征轮廓标准件) — 角R + C面 + 槽孔 + 面积周长
        // =========================================================================
        var advPartImg = Path.Combine(root, "gallery-adv-part.png");
        RenderAdvanced2DTestPart(advPartImg);
        await ResetSceneAsync(advPartImg, 2);
        var scTop = new MeasurementItem { Id = "sc-top", Name = "辅助直线_顶", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 160, Y1 = 90, X2 = 740, Y2 = 90, SearchWidth = 10 }, EdgeThreshold = 20 };
        var scLeft = new MeasurementItem { Id = "sc-left", Name = "辅助直线_左", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 110, Y1 = 140, X2 = 110, Y2 = 510, SearchWidth = 10 }, EdgeThreshold = 20 };
        var scRight = new MeasurementItem { Id = "sc-right", Name = "辅助直线_右", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 790, Y1 = 140, X2 = 790, Y2 = 510, SearchWidth = 10 }, EdgeThreshold = 20 };
        var scSlotTop = new MeasurementItem { Id = "sc-slot-top", Name = "辅助直线_槽上", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 262, Y1 = 275, X2 = 398, Y2 = 275, SearchWidth = 10 }, EdgeThreshold = 20 };
        var scSlotBot = new MeasurementItem { Id = "sc-slot-bot", Name = "辅助直线_槽下", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 262, Y1 = 345, X2 = 398, Y2 = 345, SearchWidth = 10 }, EdgeThreshold = 20 };
        var scCorner = new MeasurementItem { Id = "sc-r", Name = "左上角R1", Kind = MeasurementKind.CornerRadius, ReferenceA = scTop.Id, ReferenceB = scLeft.Id, ValueMode = "radius", EvaluateTolerance = false };
        var scChamf = new MeasurementItem { Id = "sc-c", Name = "右上C面2", Kind = MeasurementKind.Chamfer, ReferenceA = scTop.Id, ReferenceB = scRight.Id, ValueMode = "c-size", EvaluateTolerance = false };
        var scSlot = new MeasurementItem { Id = "sc-slot", Name = "腰形槽孔3", Kind = MeasurementKind.Slot, ReferenceA = scSlotTop.Id, ReferenceB = scSlotBot.Id, ValueMode = "length", EvaluateTolerance = false };
        var scArea = new MeasurementItem { Id = "sc-area", Name = "圆孔面积4", Kind = MeasurementKind.AreaPerimeter, ValueMode = "area", Roi = new() { X1 = 550, Y1 = 235, X2 = 700, Y2 = 385 }, EdgeThreshold = 20, EvaluateTolerance = false };
        _program.Items.AddRange([scTop, scLeft, scRight, scSlotTop, scSlotBot, scCorner, scChamf, scSlot, scArea]);
        var runAdvPart = await MeasureAndCaptureAsync("gallery-06a-app-slot-chamfer-corner.png");
        RecordRunCoverage(runAdvPart, MeasurementKind.CornerRadius, MeasurementKind.Chamfer, MeasurementKind.Slot, MeasurementKind.AreaPerimeter);

        // =========================================================================
        // 6B. TAB 3C: 应用工具 — 螺丝/螺纹 (Thread)
        // =========================================================================
        var threadImg = Path.Combine(root, "gallery-thread.png");
        RenderGalleryThreadSpecimen(threadImg);
        await ResetSceneAsync(threadImg, 2);
        var thMaj = new MeasurementItem { Id = "th-maj", Name = "螺纹大径1", Kind = MeasurementKind.Thread, ValueMode = "major", Roi = new() { X1 = 60, Y1 = 60, X2 = 540, Y2 = 300 }, EdgeThreshold = 20, EvaluateTolerance = false };
        _program.Items.Add(thMaj);
        var runThread = await MeasureAndCaptureAsync("gallery-06b-app-thread.png");
        RecordRunCoverage(runThread, MeasurementKind.Thread);

        // =========================================================================
        // 6C. TAB 3D: 应用工具 — 圆周节距 (CircularPitch)
        // =========================================================================
        var gearImg = Path.Combine(root, "gallery-gear.png");
        WriteGearPng(gearImg, 480, 480, 16, -1);
        await ResetSceneAsync(gearImg, 2);
        var cPitch = new MeasurementItem { Id = "cp-1", Name = "齿轮圆周节距1", Kind = MeasurementKind.CircularPitch, PitchPattern = "positive", CircularFullCircle = true, EdgeTransition = "positive", EdgeThreshold = 20, MinimumFeatureSpacing = 6, ProfileSigma = 1, Roi = new() { CenterX = 240, CenterY = 240, Radius = 110, SearchWidth = 8 }, EvaluateTolerance = false };
        _program.Items.Add(cPitch);
        var runCPitch = await MeasureAndCaptureAsync("gallery-06c-app-circular-pitch.png");
        RecordRunCoverage(runCPitch, MeasurementKind.CircularPitch);

        // =========================================================================
        // 7. TAB 3E: 应用工具 — 直线节距 (LinearPitch, real ic_pin.png)
        // =========================================================================
        await ResetSceneAsync(icPinImg, 2);
        var lPitch = new MeasurementItem { Id = "lp-1", Name = "引脚直线节距1", Kind = MeasurementKind.LinearPitch, EdgeTransition = "positive", EdgeThreshold = 20, MinimumFeatureSpacing = 5, ProfileSigma = 1, Roi = new() { X1 = 70, Y1 = 50, X2 = 900, Y2 = 50, SearchWidth = 4 }, EvaluateTolerance = false };
        _program.Items.Add(lPitch);
        var runLPitch = await MeasureAndCaptureAsync("gallery-07-app-linear-pitch.png");
        RecordRunCoverage(runLPitch, MeasurementKind.LinearPitch);

        // =========================================================================
        // 8A. TAB 4A: 几何公差 (7/8: Straightness, Circularity, Parallelism, Perpendicularity,
        //             Position, Concentricity, Symmetry)
        // =========================================================================
        await ResetSceneAsync(refImg, 3);
        var gTop = new MeasurementItem { Id = "g-top", Name = "辅助直线_1", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 180, Y1 = 153, X2 = 1090, Y2 = 138, SearchWidth = 12 } };
        var gBot = new MeasurementItem { Id = "g-bot", Name = "辅助直线_2", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 180, Y1 = 722, X2 = 1100, Y2 = 704, SearchWidth = 12 } };
        var gLeft = new MeasurementItem { Id = "g-left", Name = "辅助直线_3", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 228, Y1 = 540, X2 = 228, Y2 = 650, SearchWidth = 12 } };
        var gC1 = new MeasurementItem { Id = "g-c1", Name = "辅助圆_1", Kind = MeasurementKind.Circle, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 274, CenterY = 355, Radius = 54, SearchWidth = 12 } };
        var gC2 = new MeasurementItem { Id = "g-c2", Name = "辅助圆_2", Kind = MeasurementKind.Circle, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 523, CenterY = 596, Radius = 54, SearchWidth = 12 } };
        var gC2Clone = new MeasurementItem { Id = "g-c2b", Name = "辅助圆_3", Kind = MeasurementKind.Circle, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 523, CenterY = 596, Radius = 54, SearchWidth = 12 } };
        var gC3 = new MeasurementItem { Id = "g-c3", Name = "辅助圆_4", Kind = MeasurementKind.Circle, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { CenterX = 768, CenterY = 349, Radius = 54, SearchWidth = 12 } };
        var gStr = new MeasurementItem { Id = "g-str", Name = "真直度1", Kind = MeasurementKind.Straightness, ReferenceA = gTop.Id, ValueMode = "minimum-zone", Nominal = 0, LowerTolerance = 0, UpperTolerance = 5, EvaluateTolerance = true, EvaluateLowerTolerance = false, EvaluateUpperTolerance = true };
        var gCir = new MeasurementItem { Id = "g-cir", Name = "真圆度2", Kind = MeasurementKind.Circularity, ReferenceA = gC1.Id, ValueMode = "minimum-zone", Nominal = 0, LowerTolerance = 0, UpperTolerance = 5, EvaluateTolerance = true, EvaluateLowerTolerance = false, EvaluateUpperTolerance = true };
        var gPar = new MeasurementItem { Id = "g-par", Name = "平行度3", Kind = MeasurementKind.Parallelism, ReferenceA = gBot.Id, ReferenceB = gTop.Id, Nominal = 0, LowerTolerance = 0, UpperTolerance = 20, EvaluateTolerance = true, EvaluateLowerTolerance = false, EvaluateUpperTolerance = true };
        var gPerp = new MeasurementItem { Id = "g-perp", Name = "直角度4", Kind = MeasurementKind.Perpendicularity, ReferenceA = gLeft.Id, ReferenceB = gTop.Id, Nominal = 0, LowerTolerance = 0, UpperTolerance = 20, EvaluateTolerance = true, EvaluateLowerTolerance = false, EvaluateUpperTolerance = true };
        // Offset target by (14, -10) so Position offset vector is clearly visible!
        var gPos = new MeasurementItem { Id = "g-pos", Name = "位置度5", Kind = MeasurementKind.Position, ReferenceA = gC3.Id, TargetX = 782, TargetY = 339, Nominal = 0, LowerTolerance = 0, UpperTolerance = 50, EvaluateTolerance = true, EvaluateLowerTolerance = false, EvaluateUpperTolerance = true };
        var gConc = new MeasurementItem { Id = "g-conc", Name = "同心度6", Kind = MeasurementKind.Concentricity, ReferenceA = gC2.Id, ReferenceB = gC2Clone.Id, Nominal = 0, LowerTolerance = 0, UpperTolerance = 5, EvaluateTolerance = true, EvaluateLowerTolerance = false, EvaluateUpperTolerance = true };
        var gSym = new MeasurementItem { Id = "g-sym", Name = "对称度7", Kind = MeasurementKind.Symmetry, ValueMode = "pair-to-datum", ReferenceA = gC1.Id, ReferenceB = gC3.Id, ReferenceC = gTop.Id, Nominal = 0, LowerTolerance = 0, UpperTolerance = 600, EvaluateTolerance = true, EvaluateLowerTolerance = false, EvaluateUpperTolerance = true };
        _program.Items.AddRange([gTop, gBot, gLeft, gC1, gC2, gC2Clone, gC3, gStr, gCir, gPar, gPerp, gPos, gConc, gSym]);
        var runGdt = await MeasureAndCaptureAsync("gallery-08a-gdt.png", selectId: gPar.Id);
        RecordRunCoverage(runGdt, MeasurementKind.Straightness, MeasurementKind.Circularity, MeasurementKind.Parallelism,
            MeasurementKind.Perpendicularity, MeasurementKind.Position, MeasurementKind.Concentricity, MeasurementKind.Symmetry);
        Require(runGdt.Items.Single(r => r.ItemId == gPar.Id).SampleGeometry.Count == 2, "平行度应输出上下两条公差带边界。");
        Require(runGdt.Items.Single(r => r.ItemId == gPos.Id).ExtensionLines.Count == 1, "位置度偏离理论点时应显示偏移指引线。");
        Require(runGdt.Items.Single(r => r.ItemId == gSym.Id).ExtensionLines.Count == 1, "对称度应显示到基准直线的垂足指引线。");

        // =========================================================================
        // 8B. TAB 4B: 几何公差 — 轮廓度 (Profile vs DXF)
        // =========================================================================
        await ResetSceneAsync(refImg, 3);
        var profDxf = Path.Combine(root, "gallery-profile-ref.dxf");
        DxfImporter.WriteSampleDxf(profDxf,
        [
            ("circle", 52.3, -59.6, 0, 0, 5.35),
            ("circle", 27.4, -35.5, 0, 0, 5.33),
            ("line", 18.0, -15.3, 109.0, -13.8, 0),
            ("line", 18.0, -72.2, 110.0, -70.4, 0)
        ]);
        _program.CadOverlay = new CadOverlaySettings
        {
            Enabled = true, Visible = true, DxfPath = profDxf,
            Scale = 10.0, OffsetX = 0, OffsetY = 0, RotationDegrees = 0, FlipY = true, IsAligned = true
        };
        RefreshCadOverlay();
        var gProf = new MeasurementItem { Id = "g-prof", Name = "轮廓度(DXF)1", Kind = MeasurementKind.Profile, ValueMode = "best-fit", Roi = new() { X1 = 455, Y1 = 528, X2 = 591, Y2 = 664 }, Nominal = 0, LowerTolerance = 0, UpperTolerance = 10, EvaluateTolerance = true, EvaluateLowerTolerance = false, EvaluateUpperTolerance = true };
        _program.Items.Add(gProf);
        var runProf = await MeasureAndCaptureAsync("gallery-08b-gdt-profile.png");
        RecordRunCoverage(runProf, MeasurementKind.Profile);

        // =========================================================================
        // 9. TAB 5: 要素工具 (6/6: Point, ExtremePoint, Line, PeakLine, GaugeLine, PeakCircle)
        // =========================================================================
        await ResetSceneAsync(refImg, 4);
        var ePt = new MeasurementItem { Id = "e-pt", Name = "边缘点1", Kind = MeasurementKind.Point, Roi = new() { X1 = 310, Y1 = 600, X2 = 345, Y2 = 600, SearchWidth = 12 } };
        var eExt = new MeasurementItem { Id = "e-ext", Name = "最上极值点2", Kind = MeasurementKind.ExtremePoint, ValueMode = "top", Roi = new() { X1 = 455, Y1 = 528, X2 = 591, Y2 = 664 }, EdgeThreshold = 20 };
        var eLine = new MeasurementItem { Id = "e-line", Name = "直线要素3", Kind = MeasurementKind.Line, Roi = new() { X1 = 180, Y1 = 722, X2 = 1100, Y2 = 704, SearchWidth = 12 } };
        var ePeakL = new MeasurementItem { Id = "e-pkl", Name = "峰值线4", Kind = MeasurementKind.PeakLine, ValueMode = "max", Roi = new() { X1 = 220, Y1 = 152, X2 = 960, Y2 = 140, SearchWidth = 14 } };
        var eGaugeOff = new MeasurementItem { Id = "e-gl-off", Name = "测量仪线(偏移)5", Kind = MeasurementKind.GaugeLine, ValueMode = "offset", ReferenceA = eLine.Id, ConstructionRadius = 35, SolutionIndex = 0 };
        var eGaugeW = new MeasurementItem { Id = "e-gl-w", Name = "测量仪线(宽度)6", Kind = MeasurementKind.GaugeLine, ValueMode = "width", Roi = new() { X1 = 200, Y1 = 600, X2 = 360, Y2 = 600, SearchWidth = 6 }, EdgeThreshold = 20, EvaluateTolerance = false };
        var ePeakC = new MeasurementItem { Id = "e-pkc", Name = "峰值圆(MIC)7", Kind = MeasurementKind.PeakCircle, ValueMode = "maximum-inscribed", Roi = new() { CenterX = 274, CenterY = 355, Radius = 54, SearchWidth = 12 }, EvaluateTolerance = false };
        _program.Items.AddRange([ePt, eExt, eLine, ePeakL, eGaugeOff, eGaugeW, ePeakC]);
        var runFeat = await MeasureAndCaptureAsync("gallery-09-features.png", selectId: eGaugeOff.Id);
        RecordRunCoverage(runFeat, MeasurementKind.Point, MeasurementKind.ExtremePoint, MeasurementKind.Line,
            MeasurementKind.PeakLine, MeasurementKind.GaugeLine, MeasurementKind.PeakCircle);
        Require(GenAuxRowSection.Visibility == Visibility.Visible && GenAuxRowPanel.Children.Count == 2,
            $"GaugeLine 右侧应显示 2 个偏移方向芯片，实际={GenAuxRowPanel.Children.Count}");

        // =========================================================================
        // Final Exhaustiveness Proof: EVERY SINGLE MeasurementKind enum value covered!
        // =========================================================================
        var allKinds = Enum.GetValues<MeasurementKind>();
        var missing = allKinds.Where(k => !coveredKinds.Contains(k)).ToList();
        Require(missing.Count == 0, $"图鉴验证仍有遗漏工具（未覆盖 {missing.Count}/{allKinds.Length}）：{string.Join(", ", missing)}");

        _dirty = false;
        return new
        {
            TotalMeasurementKinds = allKinds.Length,
            CoveredMeasurementKinds = coveredKinds.Count,
            AllToolsPassed = true,
            TangentLineBridgesBothCircles = true,
            PerpendicularLineConnectsAndExtends = true,
            GalleryScreenshots = galleryFiles
        };
    }

    private static void RenderGalleryThreadSpecimen(string outPath)
    {
        const int w = 600, h = 360;
        const double cy = 180.0;
        const double pitch = 44.0;
        const double rMinor = 52.0;
        const double rMajor = 82.0;
        var pixels = new byte[w * h];
        for (var y = 0; y < h; y++)
        {
            var dy = Math.Abs(y - cy);
            for (var x = 0; x < w; x++)
            {
                double rEdge;
                if (x < 75 || x > 525)
                    rEdge = 0.0;
                else
                {
                    var phase = ((x - 75.0) % pitch) / pitch;
                    var tri = phase <= 0.5 ? phase * 2.0 : (1.0 - phase) * 2.0;
                    // Flat ISO crest & root (trapezoidal 60° style tooth profile)
                    var clamped = Math.Clamp((tri - 0.12) / 0.76, 0.0, 1.0);
                    rEdge = rMinor + (rMajor - rMinor) * clamped;
                }
                var inside = rEdge > 0 ? Math.Clamp((rEdge - dy + 0.5) / 1.5 + 0.5, 0.0, 1.0) : 0.0;
                pixels[y * w + x] = (byte)Math.Round(235.0 - inside * 210.0);
            }
        }
        WriteGray8Png(outPath, w, h, pixels);
    }
}
