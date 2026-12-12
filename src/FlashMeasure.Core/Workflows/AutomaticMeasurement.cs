using System.Diagnostics;
using System.Text.Json;
using QiVision;
using O = QiVision.QOperatorSet;

namespace FlashMeasure.Core;

public sealed class AutomaticMeasurementOptions
{
    public string DetectionMode { get; set; } = "smart-contours"; // "smart-contours" | "threshold-circles"
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
    public bool UseRoi { get; set; }
    public string Polarity { get; set; } = "bright";
    public double Threshold { get; set; } = 120;
    public double MinimumDiameter { get; set; } = 8;
    public double MaximumDiameter { get; set; } = 300;
    public double MinimumCircularity { get; set; } = .4;
    public double MinimumInnerOuterRatio { get; set; } = .6;
    public double EdgeThreshold { get; set; } = 15;
    public int MaximumCircles { get; set; } = 20;
    public bool DetectCircles { get; set; } = true;
    public bool DetectLines { get; set; } = true;
    public bool DetectArcs { get; set; } = true;
    public double MinimumLineLength { get; set; } = 60;
    public double MinimumArcLength { get; set; } = 0;
    public int MaximumLines { get; set; } = 16;
    public int MaximumArcs { get; set; } = 10;
    public bool IncludeCenterDistances { get; set; } = true;
    public CalibrationSettings? Calibration { get; set; }
}

public sealed class AutomaticCircleCandidate
{
    public int Number { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double InitialRadius { get; set; }
    public double RegionArea { get; set; }
    public double Circularity { get; set; }
    public double InnerOuterRatio { get; set; }
}

public sealed class AutomaticMeasurementResult
{
    public AutomaticMeasurementOptions Options { get; set; } = new();
    public MeasurementProgram GeneratedProgram { get; set; } = new();
    public RunResult Measurement { get; set; } = new();
    public List<AutomaticCircleCandidate> Candidates { get; set; } = [];
    public int ThresholdComponentCount { get; set; }
    public int RejectedIncompleteOrNonCircularCount { get; set; }
    public int DetectedLineCount { get; set; }
    public int DetectedArcCount { get; set; }
    public Dictionary<string, string> ItemCategories { get; set; } = new(StringComparer.Ordinal);
    public HashSet<string> MaxWidthIds { get; set; } = new(StringComparer.Ordinal);
    public string Scope { get; set; } = "自动轮廓识别与尺寸测量（宽度 / 高度差 / 孔环 / 孔间距 / 孔位置 / R 半径 / 角度）；未作公差合格判断。";
}

public sealed partial class MeasurementEngine
{
    public Task<AutomaticMeasurementResult> AutomaticMeasureAsync(string imagePath, AutomaticMeasurementOptions options)
    {
        var snapshot = JsonSerializer.Deserialize<AutomaticMeasurementOptions>(JsonSerializer.Serialize(options))!;
        return Schedule(() => RunAutomatic(imagePath, snapshot));
    }

    private AutomaticMeasurementResult RunAutomatic(string imagePath, AutomaticMeasurementOptions options)
    {
        var timer = Stopwatch.StartNew();
        var mode = string.Equals(options.DetectionMode, "threshold-circles", StringComparison.OrdinalIgnoreCase)
            ? "threshold-circles"
            : "smart-contours";
        if (!double.IsFinite(options.MinimumDiameter) || !double.IsFinite(options.MaximumDiameter) || options.MinimumDiameter < 6 || options.MaximumDiameter <= options.MinimumDiameter)
            throw new ArgumentException("最小直径须不小于 6 px，最大直径须大于最小直径。");
        if (!double.IsFinite(options.EdgeThreshold) || options.EdgeThreshold <= 0)
            throw new ArgumentException("计量检测阈值须大于 0。");
        if (mode == "threshold-circles")
        {
            if (options.MaximumCircles < 1 || options.MaximumCircles > 99)
                throw new ArgumentException("最大圆数量须为 1～99。");
            if (options.Polarity is not ("bright" or "dark")) throw new ArgumentException("圆孔极性须选择亮圆或暗圆。");
            if (!double.IsFinite(options.Threshold) || options.Threshold < 0 || options.Threshold > 255) throw new ArgumentException("灰度阈值须为 0～255。");
            if (!double.IsFinite(options.MinimumCircularity) || options.MinimumCircularity < .3 || options.MinimumCircularity > 1 || !double.IsFinite(options.MinimumInnerOuterRatio) || options.MinimumInnerOuterRatio < .5 || options.MinimumInnerOuterRatio > 1)
                throw new ArgumentException("候选圆度须在 0.3～1、内外圆比例须在 0.5～1 之间。");
        }
        else
        {
            if (options.MaximumCircles < 0 || options.MaximumCircles > 99 ||
                options.MaximumLines < 0 || options.MaximumLines > 99 ||
                options.MaximumArcs < 0 || options.MaximumArcs > 99)
                throw new ArgumentException("线、圆、圆弧最大数量须在 0～99 之间。");
            var hasAnyEnabled = (options.DetectCircles && options.MaximumCircles > 0) ||
                                (options.DetectLines && options.MaximumLines > 0) ||
                                (options.DetectArcs && options.MaximumArcs > 0);
            if (!hasAnyEnabled)
                throw new ArgumentException("请至少保留一种最大数量大于 0 的自动识别要素（线、圆或圆弧）。");
            if (!double.IsFinite(options.MinimumLineLength) || options.MinimumLineLength < 12)
                throw new ArgumentException("最小直线长度须不小于 12 px。");
            if (!double.IsFinite(options.MinimumArcLength) || options.MinimumArcLength < 0)
                throw new ArgumentException("最小圆弧长度须不小于 0 px。");
        }

        var fullPath = Path.GetFullPath(imagePath);
        var result = new AutomaticMeasurementResult { Options = options };
        var program = result.GeneratedProgram;
        program.Name = mode == "smart-contours" ? "自动测量" : "圆孔自动测量";
        program.ReferenceImagePath = fullPath;
        if (options.Calibration is { Method: not "none" } cal)
        {
            program.Calibration = JsonSerializer.Deserialize<CalibrationSettings>(JsonSerializer.Serialize(cal))!;
        }
        var activeUnit = program.Calibration.Method == "none" ? "px" : program.Calibration.Unit;
        result.Scope = mode == "smart-contours"
            ? $"自动轮廓识别与工程尺寸测量；单位 {activeUnit}，未作公差合格判断。"
            : $"完整圆孔/圆的自动识别与计量；单位 {activeUnit}，未作公差合格判断。";

        if (mode == "smart-contours")
        {
            RunSmartContoursAutomatic(fullPath, options, result, program, activeUnit);
        }
        else
        {
            RunThresholdCirclesAutomatic(fullPath, options, result, program, activeUnit);
        }

        result.Measurement.ElapsedMilliseconds = timer.Elapsed.TotalMilliseconds;
        return result;
    }

    private void RunSmartContoursAutomatic(string imagePath, AutomaticMeasurementOptions options, AutomaticMeasurementResult result, MeasurementProgram program, string activeUnit)
    {
        var smart = ExtractSmartEdges(imagePath);
        var imageWidth = smart.Width;
        var imageHeight = smart.Height;
        using (var chk = new WorldConverter(program.Calibration))
            chk.CheckImageSize(imageWidth, imageHeight);
        double left = 0, top = 0, right = imageWidth - 1, bottom = imageHeight - 1;
        if (options.UseRoi)
        {
            var roiValues = new[] { options.X1, options.Y1, options.X2, options.Y2 };
            if (roiValues.Any(v => !double.IsFinite(v))) throw new ArgumentException("测量区域坐标无效。");
            left = Math.Min(options.X1, options.X2); right = Math.Max(options.X1, options.X2);
            top = Math.Min(options.Y1, options.Y2); bottom = Math.Max(options.Y1, options.Y2);
            if (left < 0 || top < 0 || right >= imageWidth || bottom >= imageHeight || right - left < 16 || bottom - top < 16)
                throw new ArgumentException("矩形测量区域须位于图像内，宽高至少 16 px。");
        }

        var selectedCircles = new List<SmartSnapCircle>();
        if (options.DetectCircles && options.MaximumCircles > 0)
        {
            foreach (var c in smart.Circles)
            {
                var dia = c.Radius * 2;
                if (dia < options.MinimumDiameter || dia > options.MaximumDiameter) continue;
                var sw = Math.Clamp(c.Radius * 0.16, 4, 15);
                var margin = c.Radius + sw + 3;
                if (c.CenterX - margin < left || c.CenterY - margin < top || c.CenterX + margin > right || c.CenterY + margin > bottom) continue;
                selectedCircles.Add(c);
            }
            selectedCircles = selectedCircles.OrderBy(c => Math.Round(c.CenterY / 40.0)).ThenBy(c => c.CenterX).Take(options.MaximumCircles).ToList();
            for (var i = 0; i < selectedCircles.Count; i++)
            {
                var c = selectedCircles[i];
                var sw = Math.Clamp(c.Radius * 0.16, 4, 15);
                result.Candidates.Add(new AutomaticCircleCandidate
                {
                    Number = i + 1, X = c.CenterX, Y = c.CenterY, InitialRadius = c.Radius,
                    RegionArea = Math.PI * c.Radius * c.Radius, Circularity = 1.0, InnerOuterRatio = 1.0
                });
                program.Items.Add(new MeasurementItem
                {
                    Id = "auto-circle-" + (i + 1),
                    Name = $"圆孔{i + 1}直径",
                    Kind = MeasurementKind.Circle,
                    EvaluateTolerance = false,
                    EdgeThreshold = options.EdgeThreshold,
                    EdgeTransition = "all",
                    ValueMode = "diameter",
                    CaliperCount = 64,
                    Roi = new MeasurementRoi { CenterX = c.CenterX, CenterY = c.CenterY, Radius = c.Radius, SearchWidth = sw }
                });
            }
        }

        if (options.DetectLines && options.MaximumLines > 0)
        {
            var mergedLines = MergeAutomaticCollinearLines(smart.Lines, left, top, right, bottom, options.MinimumLineLength, options.MaximumLines);
            for (var i = 0; i < mergedLines.Count; i++)
            {
                var l = mergedLines[i];
                var lineSw = Math.Clamp(l.SuggestedSearchWidth > 0 ? l.SuggestedSearchWidth : 8.5, 4.0, 10.0);
                var (roi, masks) = BuildInsetLineRoiAndGapMasks(l, smart.Arcs, mergedLines, lineSw, left, top, right, bottom);
                if (roi is null) continue;
                program.Items.Add(new MeasurementItem
                {
                    Id = "auto-line-" + (i + 1),
                    Name = $"直边{i + 1}",
                    Kind = MeasurementKind.Line,
                    HideLabel = true,
                    EvaluateTolerance = false,
                    EdgeThreshold = options.EdgeThreshold,
                    EdgeTransition = "all",
                    MeasureSelect = "nearest",
                    CaliperCount = 48,
                    Roi = roi,
                    Masks = masks
                });
            }
        }

        if (options.DetectArcs && options.MaximumArcs > 0)
        {
            var pickedArcs = new List<SmartSnapCircle>();
            foreach (var a in smart.Arcs)
            {
                if (a.IsClosed) continue;
                var span = a.EndAngleDegrees - a.StartAngleDegrees;
                if (span < 35 || span > 310) continue;
                var arcLen = a.Radius * (span * Math.PI / 180.0);
                if (options.MinimumArcLength > 0 && arcLen < options.MinimumArcLength) continue;
                var dia = a.Radius * 2;
                if (dia < options.MinimumDiameter || dia > options.MaximumDiameter) continue;
                // Skip arc fragments that already belong to a detected full circle
                if (selectedCircles.Any(c =>
                    Math.Sqrt(Math.Pow(c.CenterX - a.CenterX, 2) + Math.Pow(c.CenterY - a.CenterY, 2)) < Math.Max(14, c.Radius * 0.28) &&
                    Math.Abs(c.Radius - a.Radius) < Math.Max(12, c.Radius * 0.25)))
                    continue;
                var sw = Math.Clamp(a.Radius * 0.16, 4, 14);
                var margin = a.Radius + sw + 3;
                if (a.CenterX - margin < left || a.CenterY - margin < top || a.CenterX + margin > right || a.CenterY + margin > bottom) continue;
                if (pickedArcs.Any(ex => Math.Abs(ex.CenterX - a.CenterX) < 8 && Math.Abs(ex.CenterY - a.CenterY) < 8 && Math.Abs(ex.Radius - a.Radius) < 8))
                    continue;
                pickedArcs.Add(a);
                if (pickedArcs.Count >= options.MaximumArcs) break;
            }
            for (var i = 0; i < pickedArcs.Count; i++)
            {
                var a = pickedArcs[i];
                var sw = Math.Clamp(a.Radius * 0.16, 4, 14);
                var span = a.EndAngleDegrees - a.StartAngleDegrees;
                // Trim angular ends slightly so calipers stay inside the fillet arc and avoid straight tangent transitions
                var angTrim = Math.Clamp(span * 0.08, 3.0, 8.5);
                var startDeg = span - 2.0 * angTrim >= 22.0 ? a.StartAngleDegrees + angTrim : a.StartAngleDegrees;
                var endDeg = span - 2.0 * angTrim >= 22.0 ? a.EndAngleDegrees - angTrim : a.EndAngleDegrees;
                program.Items.Add(new MeasurementItem
                {
                    Id = "auto-arc-" + (i + 1),
                    Name = $"圆弧{i + 1}半径",
                    Kind = MeasurementKind.Arc,
                    EvaluateTolerance = false,
                    EdgeThreshold = options.EdgeThreshold,
                    EdgeTransition = "all",
                    MeasureSelect = "nearest",
                    ValueMode = "radius",
                    CaliperCount = 36,
                    Roi = new MeasurementRoi
                    {
                        CenterX = a.CenterX, CenterY = a.CenterY, Radius = a.Radius,
                        SearchWidth = sw, StartAngleDegrees = startDeg, EndAngleDegrees = endDeg
                    }
                });
            }
        }

        result.ThresholdComponentCount = smart.Circles.Count + smart.Lines.Count + smart.Arcs.Count;
        if (program.Items.Count == 0)
        {
            result.Measurement = new RunResult
            {
                ProgramName = program.Name,
                ImagePath = imagePath,
                ImageWidth = imageWidth,
                ImageHeight = imageHeight,
                Unit = activeUnit,
                Verdict = "未测出",
                Message = "测量范围内未提取到满足条件的圆孔、直边或圆弧特征。"
            };
            return;
        }

        var native = Run(program, imagePath);
        using var supportConv = new WorldConverter(program.Calibration);
        var byId = program.Items.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var acceptedCircles = native.Items.Where(i => i.Kind == MeasurementKind.Circle && HasSmartCircleSupport(i, supportConv) &&
            i.Radius * 2 >= options.MinimumDiameter * 0.85 && i.Radius * 2 <= options.MaximumDiameter * 1.15).ToList();
        var acceptedLines = native.Items.Where(i => i.Kind == MeasurementKind.Line && i.Verdict == "OK" && i.Value is double lv && double.IsFinite(lv) && i.Geometry.Count >= 2 && i.EdgePoints.Count >= 12).ToList();
        var acceptedArcs = native.Items.Where(i =>
        {
            if (i.Kind != MeasurementKind.Arc || i.Verdict != "OK" || i.Value is not double av || !double.IsFinite(av) || i.Geometry.Count == 0 || i.EdgePoints.Count < 12)
                return false;
            if (i.Radius * 2 < options.MinimumDiameter * 0.85 || i.Radius * 2 > options.MaximumDiameter * 1.15)
                return false;
            if (byId.TryGetValue(i.ItemId, out var src) && Math.Abs(i.Radius - src.Roi.Radius) > Math.Max(12, src.Roi.Radius * 0.35))
                return false;
            return true;
        }).ToList();

        var accepted = acceptedCircles.Concat(acceptedArcs).Concat(acceptedLines).ToList();
        result.RejectedIncompleteOrNonCircularCount = native.Items.Count - accepted.Count;
        result.DetectedLineCount = acceptedLines.Count;
        result.DetectedArcCount = acceptedArcs.Count;

        var acceptedIds = accepted.Select(i => i.ItemId).ToHashSet(StringComparer.Ordinal);
        program.Items = program.Items.Where(i => acceptedIds.Contains(i.Id)).ToList();
        var progById = program.Items.ToDictionary(i => i.Id, StringComparer.Ordinal);

        for (var n = 0; n < acceptedCircles.Count; n++)
        {
            var nm = $"圆孔{n + 1}直径";
            acceptedCircles[n].Name = nm;
            progById[acceptedCircles[n].ItemId].Name = nm;
            result.ItemCategories[acceptedCircles[n].ItemId] = "hole-diameter";
        }
        for (var n = 0; n < acceptedArcs.Count; n++)
        {
            var nm = $"圆弧{n + 1}半径";
            acceptedArcs[n].Name = nm;
            progById[acceptedArcs[n].ItemId].Name = nm;
            result.ItemCategories[acceptedArcs[n].ItemId] = "arc-r";
        }
        for (var n = 0; n < acceptedLines.Count; n++)
        {
            var nm = $"直边{n + 1}";
            acceptedLines[n].Name = nm;
            var lineProgItem = progById[acceptedLines[n].ItemId];
            lineProgItem.Name = nm;
            lineProgItem.HideLabel = true;
            result.ItemCategories[acceptedLines[n].ItemId] = "base-line";
        }

        native.Items = accepted;

        // Compute all 7 engineering dimension categories in one pass using calibrated WorldConverter
        if (accepted.Count > 0)
        {
            using var converter = new WorldConverter(program.Calibration);
            AppendWidthsAndSteps(program, native, acceptedLines, converter, result);
            AppendHoleRoundnessAndConcentricity(program, native, acceptedCircles, converter, result);
            var (datumV, datumH) = FindDatumEdges(acceptedLines);
            if (datumH is not null)
                program.Datum = new DatumSettings { Enabled = true, Mode = "line", LineItemId = datumH.Item.ItemId, Axis = "x" };
            else if (datumV is not null)
                program.Datum = new DatumSettings { Enabled = true, Mode = "line", LineItemId = datumV.Item.ItemId, Axis = "y" };
            AppendCenterDistances(program, native, acceptedCircles, options.IncludeCenterDistances, result);
            AppendDirectionalPitches(program, native, acceptedCircles, datumH, datumV, options.IncludeCenterDistances, converter, result);
            AppendHolePositions(program, native, acceptedCircles, datumV, datumH, converter, result);
            AppendAngles(program, native, acceptedLines, imageWidth, imageHeight, converter, result);
        }

        var nativeErrMsg = native.Verdict == "未测出" && !string.IsNullOrWhiteSpace(native.Message) ? native.Message : null;
        native.Verdict = accepted.Count > 0 ? "OK" : "未测出";
        var engineeringCount = native.Items.Count(i => result.ItemCategories.GetValueOrDefault(i.ItemId, "") != "base-line");
        native.Message = accepted.Count > 0
            ? $"自动识别完成：{acceptedCircles.Count} 圆孔、{acceptedLines.Count} 直边、{acceptedArcs.Count} 圆弧，生成 {engineeringCount} 项尺寸（单位 {native.Unit}，未作公差判定）。"
            : nativeErrMsg ?? "候选轮廓未通过亚像素计量核验，未测出有效特征。";
        result.Measurement = native;
    }

    private sealed record LineInfo(ItemResult Item, ImagePoint A, ImagePoint B, double Len, double Ux, double Uy, double AngleRad);

    private static List<LineInfo> ExtractLineInfos(List<ItemResult> lines)
    {
        var infos = new List<LineInfo>(lines.Count);
        foreach (var l in lines)
        {
            if (l.Geometry.Count < 2) continue;
            var a = l.Geometry[0]; var b = l.Geometry[1];
            if (!IsFinitePoint(a) || !IsFinitePoint(b)) continue;
            var dx = b.X - a.X; var dy = b.Y - a.Y;
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (!double.IsFinite(len) || len < 4.0) continue;
            var ang = Math.Atan2(dy, dx);
            if (ang < 0) ang += Math.PI;
            infos.Add(new LineInfo(l, a, b, len, dx / len, dy / len, ang));
        }
        return infos;
    }

    private static (LineInfo? DatumV, LineInfo? DatumH) FindDatumEdges(List<ItemResult> acceptedLines)
    {
        var infos = ExtractLineInfos(acceptedLines);
        // Near-vertical (±30° from vertical): |cos(ang)| < sin(30°) = 0.5
        var datumV = infos.Where(l => Math.Abs(Math.Cos(l.AngleRad)) < 0.5).OrderByDescending(l => l.Len).FirstOrDefault();
        // Near-horizontal (±30° from horizontal): |sin(ang)| < sin(30°) = 0.5
        var datumH = infos.Where(l => Math.Abs(Math.Sin(l.AngleRad)) < 0.5).OrderByDescending(l => l.Len).FirstOrDefault();
        return (datumV, datumH);
    }

    private static void AppendWidthsAndSteps(
        MeasurementProgram program, RunResult native, List<ItemResult> acceptedLines,
        WorldConverter converter, AutomaticMeasurementResult result)
    {
        var infos = ExtractLineInfos(acceptedLines);
        if (infos.Count < 2) return;

        // F-P1-26: Evaluate parallel alignment, overlap, and perpendicular widths directly in calibrated world space
        // using the exact same 5° parallel tolerance as MeasurementEngine.ElementDistance so replay matches identically.
        var wInfos = new List<(LineInfo Raw, ImagePoint WA, ImagePoint WB, double WLen, double WUx, double WUy)>(infos.Count);
        foreach (var l in infos)
        {
            var wp = converter.Convert([l.A, l.B]);
            var wdx = wp[1].X - wp[0].X; var wdy = wp[1].Y - wp[0].Y;
            var wLen = Math.Sqrt(wdx * wdx + wdy * wdy);
            if (!double.IsFinite(wLen) || wLen < 1e-9) continue;
            wInfos.Add((l, wp[0], wp[1], wLen, wdx / wLen, wdy / wLen));
        }
        if (wInfos.Count < 2) return;

        var cos5 = Math.Cos(5.0 * Math.PI / 180.0);
        var widthCandidates = new List<(LineInfo L1, LineInfo L2, string Cat, string DirLabel, ImagePoint P1, ImagePoint P2, double PerpPx, double WorldVal, double Score)>();
        var stepCandidates = new List<(LineInfo L1, LineInfo L2, string Cat, string DirLabel, ImagePoint P1, ImagePoint P2, double PerpPx, double WorldVal, double Score)>();

        for (var i = 0; i < wInfos.Count; i++)
        for (var j = i + 1; j < wInfos.Count; j++)
        {
            var wl1 = wInfos[i]; var wl2 = wInfos[j];
            var l1 = wl1.Raw; var l2 = wl2.Raw;
            var wDot = wl1.WUx * wl2.WUx + wl1.WUy * wl2.WUy;
            if (Math.Abs(wDot) < cos5) continue;

            // Mean line direction in image space for horizontal/vertical UI label classification
            var imgDot = l1.Ux * l2.Ux + l1.Uy * l2.Uy;
            var sign = imgDot >= 0 ? 1.0 : -1.0;
            var mx = l1.Ux + sign * l2.Ux;
            var my = l1.Uy + sign * l2.Uy;
            var mLen = Math.Sqrt(mx * mx + my * my);
            if (mLen < 1e-6) continue;
            var meanAng = Math.Atan2(my, mx);
            var isNearVerticalLine = Math.Abs(Math.Cos(meanAng)) < 0.5;
            var isNearHorizontalLine = Math.Abs(Math.Sin(meanAng)) < 0.5;
            if (!isNearVerticalLine && !isNearHorizontalLine) continue;

            // Project L2 world endpoints onto L1's world axis (exact parity with ElementDistance)
            var t2a = (wl2.WA.X - wl1.WA.X) * wl1.WUx + (wl2.WA.Y - wl1.WA.Y) * wl1.WUy;
            var t2b = (wl2.WB.X - wl1.WA.X) * wl1.WUx + (wl2.WB.Y - wl1.WA.Y) * wl1.WUy;
            var lo2 = Math.Min(t2a, t2b);
            var hi2 = Math.Max(t2a, t2b);
            var ovLo = Math.Max(0.0, lo2);
            var ovHi = Math.Min(wl1.WLen, hi2);
            var overlapW = ovHi - ovLo;
            var minWLen = Math.Min(wl1.WLen, wl2.WLen);
            var overlapRatio = minWLen > 1e-9 ? overlapW / minWLen : 0.0;

            if (overlapRatio >= 0.20)
            {
                // Opposing parallel width candidate in world space
                var tMid = (ovLo + ovHi) * 0.5;
                var p1W = new ImagePoint(wl1.WA.X + tMid * wl1.WUx, wl1.WA.Y + tMid * wl1.WUy);
                var sOn2 = (p1W.X - wl2.WA.X) * wl2.WUx + (p1W.Y - wl2.WA.Y) * wl2.WUy;
                var p2W = new ImagePoint(wl2.WA.X + sOn2 * wl2.WUx, wl2.WA.Y + sOn2 * wl2.WUy);
                var worldVal = Distance(p1W, p2W);
                if (!double.IsFinite(worldVal) || worldVal <= 1e-9) continue;

                var imgPts = converter.ImageFromWorld([p1W, p2W]);
                var p1 = imgPts[0]; var p2 = imgPts[1];
                if (!IsFinitePoint(p1) || !IsFinitePoint(p2)) continue;
                var perpPx = Distance(p1, p2);
                if (perpPx < 6.0) continue;

                var cat = isNearVerticalLine ? "width-h" : "width-v";
                var dirLabel = isNearVerticalLine ? "横向宽度" : "纵向宽度";
                var overlapPxApprox = overlapRatio * Math.Min(l1.Len, l2.Len);
                var score = overlapPxApprox * 0.65 + (l1.Len + l2.Len) * 0.20;
                widthCandidates.Add((l1, l2, cat, dirLabel, p1, p2, perpPx, worldVal, score));
            }
            else if (overlapW <= 0.0)
            {
                // Non-overlapping parallel step (高度差) candidate in world space
                var gapRatio = minWLen > 1e-9 ? (hi2 <= 0.0 ? -hi2 : lo2 - wl1.WLen) / minWLen : 0.0;
                var p1W = hi2 <= 0.0 ? wl1.WA : wl1.WB;
                var sOn2 = (p1W.X - wl2.WA.X) * wl2.WUx + (p1W.Y - wl2.WA.Y) * wl2.WUy;
                var p2W = new ImagePoint(wl2.WA.X + sOn2 * wl2.WUx, wl2.WA.Y + sOn2 * wl2.WUy);
                var worldVal = Distance(p1W, p2W);
                if (!double.IsFinite(worldVal) || worldVal <= 1e-9) continue;

                var imgPts = converter.ImageFromWorld([p1W, p2W]);
                var p1 = imgPts[0]; var p2 = imgPts[1];
                if (!IsFinitePoint(p1) || !IsFinitePoint(p2)) continue;
                var perpPx = Distance(p1, p2);
                if (perpPx < 4.0) continue;

                var cat = isNearVerticalLine ? "step-h" : "step-v";
                var dirLabel = isNearVerticalLine ? "横向高度差" : "纵向高度差";
                var gapPxApprox = Math.Max(0.0, gapRatio * Math.Min(l1.Len, l2.Len));
                var score = (l1.Len + l2.Len) / (1.0 + gapPxApprox * 0.02);
                stepCandidates.Add((l1, l2, cat, dirLabel, p1, p2, perpPx, worldVal, score));
            }
        }

        // Deduplicate & cap widths (always prioritize outer max H/V widths first, then top interior widths up to 8)
        var keptWidths = new List<(LineInfo L1, LineInfo L2, string Cat, string DirLabel, ImagePoint P1, ImagePoint P2, double PerpPx, double WorldVal, double Score)>();
        bool IsDuplicateWidth((LineInfo L1, LineInfo L2, string Cat, string DirLabel, ImagePoint P1, ImagePoint P2, double PerpPx, double WorldVal, double Score) cand)
        {
            var cmx = (cand.P1.X + cand.P2.X) * 0.5;
            var cmy = (cand.P1.Y + cand.P2.Y) * 0.5;
            return keptWidths.Any(ex =>
            {
                if (ex.Cat != cand.Cat) return false;
                var emx = (ex.P1.X + ex.P2.X) * 0.5;
                var emy = (ex.P1.Y + ex.P2.Y) * 0.5;
                var valTol = Math.Max(6.0, Math.Min(ex.PerpPx, cand.PerpPx) * 0.03);
                return Math.Abs(ex.PerpPx - cand.PerpPx) < valTol &&
                       Math.Sqrt((emx - cmx) * (emx - cmx) + (emy - cmy) * (emy - cmy)) < 28.0;
            });
        }

        // Seed overall outer max horizontal and vertical widths first so complex interior features never crowd them out
        foreach (var dirCat in new[] { "width-h", "width-v" })
        {
            var outer = widthCandidates.Where(c => c.Cat == dirCat).OrderByDescending(c => c.WorldVal).ThenByDescending(c => c.Score).FirstOrDefault();
            if (outer.L1 is not null && !IsDuplicateWidth(outer))
                keptWidths.Add(outer);
        }

        foreach (var cand in widthCandidates.OrderByDescending(c => c.Score))
        {
            if (keptWidths.Count >= 8) break;
            if (keptWidths.Count(x => x.Cat == cand.Cat) >= 4) continue;
            if (IsDuplicateWidth(cand)) continue;
            keptWidths.Add(cand);
        }

        string? maxWidthHId = null; double maxWidthHVal = -1;
        string? maxWidthVId = null; double maxWidthVVal = -1;

        for (var idx = 0; idx < keptWidths.Count; idx++)
        {
            var w = keptWidths[idx];
            var id = $"auto-width-{idx + 1}";
            var name = $"宽度 {idx + 1}";
            program.Items.Add(new MeasurementItem
            {
                Id = id, Name = name, Kind = MeasurementKind.Distance,
                ReferenceA = w.L1.Item.ItemId, ReferenceB = w.L2.Item.ItemId,
                ValueMode = "euclidean", EvaluateTolerance = false
            });
            native.Items.Add(new ItemResult
            {
                ItemId = id, Name = name, Kind = MeasurementKind.Distance,
                Value = w.WorldVal, Unit = converter.Unit, Verdict = "OK",
                HasLowerLimit = false, HasUpperLimit = false,
                Geometry = [w.P1, w.P2],
                EvaluationMethod = w.DirLabel,
                Message = $"{w.DirLabel}（{w.L1.Item.Name} ↔ {w.L2.Item.Name}）"
            });
            result.ItemCategories[id] = w.Cat;

            if (w.Cat == "width-h" && w.WorldVal > maxWidthHVal) { maxWidthHVal = w.WorldVal; maxWidthHId = id; }
            if (w.Cat == "width-v" && w.WorldVal > maxWidthVVal) { maxWidthVVal = w.WorldVal; maxWidthVId = id; }
        }
        if (maxWidthHId is not null) result.MaxWidthIds.Add(maxWidthHId);
        if (maxWidthVId is not null) result.MaxWidthIds.Add(maxWidthVId);

        // Deduplicate & cap steps (top 6, max 3 per direction)
        var keptSteps = new List<(LineInfo L1, LineInfo L2, string Cat, string DirLabel, ImagePoint P1, ImagePoint P2, double PerpPx, double WorldVal, double Score)>();
        foreach (var cand in stepCandidates.OrderByDescending(c => c.Score))
        {
            if (keptSteps.Count >= 6) break;
            if (keptSteps.Count(x => x.Cat == cand.Cat) >= 3) continue;
            var cmx = (cand.P1.X + cand.P2.X) * 0.5;
            var cmy = (cand.P1.Y + cand.P2.Y) * 0.5;
            var dup = keptSteps.Any(ex =>
            {
                if (ex.Cat != cand.Cat) return false;
                var emx = (ex.P1.X + ex.P2.X) * 0.5;
                var emy = (ex.P1.Y + ex.P2.Y) * 0.5;
                return Math.Abs(ex.PerpPx - cand.PerpPx) < 5.0 &&
                       Math.Sqrt((emx - cmx) * (emx - cmx) + (emy - cmy) * (emy - cmy)) < 24.0;
            });
            if (dup) continue;
            keptSteps.Add(cand);
        }

        for (var idx = 0; idx < keptSteps.Count; idx++)
        {
            var s = keptSteps[idx];
            var id = $"auto-step-{idx + 1}";
            var name = $"高度差 {idx + 1}";
            program.Items.Add(new MeasurementItem
            {
                Id = id, Name = name, Kind = MeasurementKind.Distance,
                ReferenceA = s.L1.Item.ItemId, ReferenceB = s.L2.Item.ItemId,
                ValueMode = "euclidean", EvaluateTolerance = false
            });
            native.Items.Add(new ItemResult
            {
                ItemId = id, Name = name, Kind = MeasurementKind.Distance,
                Value = s.WorldVal, Unit = converter.Unit, Verdict = "OK",
                HasLowerLimit = false, HasUpperLimit = false,
                Geometry = [s.P1, s.P2],
                EvaluationMethod = s.DirLabel,
                Message = $"{s.DirLabel}（{s.L1.Item.Name} ↔ {s.L2.Item.Name}）"
            });
            result.ItemCategories[id] = s.Cat;
        }
    }

    private static void AppendHoleRoundnessAndConcentricity(
        MeasurementProgram program, RunResult native, List<ItemResult> acceptedCircles,
        WorldConverter converter, AutomaticMeasurementResult result)
    {
        // Circularity (真圆度) for each circle with >= 8 edge points
        for (var i = 0; i < acceptedCircles.Count; i++)
        {
            var c = acceptedCircles[i];
            if (c.Geometry.Count == 0 || !IsFinitePoint(c.Geometry[0]) || c.EdgePoints.Count < 8) continue;
            var ptsW = converter.Convert(c.EdgePoints);
            ImagePoint centerW;
            if (converter.Unit == "px")
            {
                centerW = c.Geometry[0];
            }
            else
            {
                try
                {
                    using var wr = Numbers(ptsW.Select(p => p.Y).ToArray());
                    using var wc = Numbers(ptsW.Select(p => p.X).ToArray());
                    O.GenContourPolygonXld(out var contour, wr, wc);
                    using (contour)
                    {
                        O.FitCircleContourXld(contour, "geometric", out var cy, out var cx, out _, out _, out _);
                        centerW = double.IsFinite(cx) && double.IsFinite(cy)
                            ? new ImagePoint(cx, cy)
                            : converter.Convert([c.Geometry[0]])[0];
                    }
                }
                catch
                {
                    centerW = converter.Convert([c.Geometry[0]])[0];
                }
            }

            var minR = double.PositiveInfinity;
            var maxR = double.NegativeInfinity;
            foreach (var p in ptsW)
            {
                var r = Distance(p, centerW);
                if (r < minR) minR = r;
                if (r > maxR) maxR = r;
            }
            var pv = maxR - minR;
            if (!double.IsFinite(pv) || pv < 0) continue;

            var id = $"auto-circularity-{i + 1}";
            var name = $"圆孔{i + 1}真圆度";
            program.Items.Add(new MeasurementItem
            {
                Id = id, Name = name, Kind = MeasurementKind.Circularity,
                ReferenceA = c.ItemId, EvaluateTolerance = false
            });
            native.Items.Add(new ItemResult
            {
                ItemId = id, Name = name, Kind = MeasurementKind.Circularity,
                Value = pv, Unit = converter.Unit, Verdict = "OK",
                HasLowerLimit = false, HasUpperLimit = false,
                Geometry = [c.Geometry[0]], Radius = c.Radius,
                EdgePoints = [.. c.EdgePoints],
                EvaluationMethod = "径向峰谷差真圆度",
                Message = $"真圆度（{c.EdgePoints.Count} 个亚像素边缘点径向极差）"
            });
            result.ItemCategories[id] = "hole-circularity";
        }

        // Concentricity (同心度) for nested / nearly concentric circle pairs
        for (var i = 0; i < acceptedCircles.Count; i++)
        for (var j = i + 1; j < acceptedCircles.Count; j++)
        {
            var c1 = acceptedCircles[i]; var c2 = acceptedCircles[j];
            if (c1.Geometry.Count == 0 || c2.Geometry.Count == 0) continue;
            var p1 = c1.Geometry[0]; var p2 = c2.Geometry[0];
            if (!IsFinitePoint(p1) || !IsFinitePoint(p2)) continue;
            if (Math.Abs(c1.Radius - c2.Radius) < 3.0) continue;
            var distPx = Distance(p1, p2);
            if (distPx > Math.Max(6.0, Math.Min(c1.Radius, c2.Radius) * 0.45)) continue;

            var wPts = converter.Convert([p1, p2]);
            var ecc = Distance(wPts[0], wPts[1]);
            var conc = 2.0 * ecc;
            if (!double.IsFinite(conc)) continue;

            var id = $"auto-concentricity-{i + 1}-{j + 1}";
            var name = $"圆{i + 1}-圆{j + 1}同心度";
            program.Items.Add(new MeasurementItem
            {
                Id = id, Name = name, Kind = MeasurementKind.Concentricity,
                ReferenceA = c1.ItemId, ReferenceB = c2.ItemId, EvaluateTolerance = false
            });
            native.Items.Add(new ItemResult
            {
                ItemId = id, Name = name, Kind = MeasurementKind.Concentricity,
                Value = conc, Unit = converter.Unit, Verdict = "OK",
                HasLowerLimit = false, HasUpperLimit = false,
                Geometry = [p1, p2],
                EvaluationMethod = "同心度（2×圆心偏心距）",
                Message = $"圆{i + 1}与圆{j + 1}同心度（偏心距 {ecc:0.####} {converter.Unit}）"
            });
            result.ItemCategories[id] = "hole-concentricity";
        }
    }

    private static void AppendDirectionalPitches(
        MeasurementProgram program, RunResult native, List<ItemResult> acceptedCircles,
        LineInfo? datumH, LineInfo? datumV, bool includeDistances,
        WorldConverter converter, AutomaticMeasurementResult result)
    {
        if (!includeDistances || acceptedCircles.Count < 2) return;

        // F-P0-13: Construct a strictly orthogonal world coordinate frame matching program.Datum
        // (never leaving axisV=(0,1) when datumH is tilted or swapping X/Y when only datumV exists).
        ImagePoint axisH = new(1, 0);
        ImagePoint axisV = new(0, 1);
        if (datumH is not null)
        {
            var wh = converter.Convert([datumH.A, datumH.B]);
            var dx = wh[1].X - wh[0].X; var dy = wh[1].Y - wh[0].Y;
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (len > 1e-9)
            {
                if (dx < 0) { dx = -dx; dy = -dy; }
                axisH = new(dx / len, dy / len);
                axisV = new(-axisH.Y, axisH.X);
            }
        }
        else if (datumV is not null)
        {
            var wv = converter.Convert([datumV.A, datumV.B]);
            var dx = wv[1].X - wv[0].X; var dy = wv[1].Y - wv[0].Y;
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (len > 1e-9)
            {
                if (dy < 0) { dx = -dx; dy = -dy; }
                axisV = new(dx / len, dy / len);
                axisH = new(axisV.Y, -axisV.X);
            }
        }

        // Use clean MST + Gabriel neighbor graph to prevent O(N^2) spiderweb clutter on multi-hole parts
        var selectedPairs = SelectCleanCirclePitchPairs(acceptedCircles, maxPairs: 10);
        var keptH = new List<(ImagePoint Mid, double SpanPx)>();
        var keptV = new List<(ImagePoint Mid, double SpanPx)>();

        foreach (var (i, j) in selectedPairs)
        {
            var c1 = acceptedCircles[i]; var c2 = acceptedCircles[j];
            var a = c1.Geometry[0]; var b = c2.Geometry[0];
            var w = converter.Convert([a, b]);
            var dxW = w[1].X - w[0].X; var dyW = w[1].Y - w[0].Y;

            // Horizontal pitch (横向孔距): filter by actual projected datum-axis span (>= 3 px) and deduplicate redundant spans
            var projH = dxW * axisH.X + dyW * axisH.Y;
            var valH = Math.Abs(projH);
            if (keptH.Count < 8 && double.IsFinite(valH) && valH > 1e-9)
            {
                var pEndW = new ImagePoint(w[0].X + projH * axisH.X, w[0].Y + projH * axisH.Y);
                var imgPts = converter.ImageFromWorld([w[0], pEndW]);
                if (imgPts.Count == 2 && IsFinitePoint(imgPts[0]) && IsFinitePoint(imgPts[1]))
                {
                    var spanPx = Distance(imgPts[0], imgPts[1]);
                    var mid = new ImagePoint((imgPts[0].X + imgPts[1].X) * 0.5, (imgPts[0].Y + imgPts[1].Y) * 0.5);
                    var dupH = keptH.Any(k => Math.Abs(k.SpanPx - spanPx) < Math.Max(5.0, spanPx * 0.03) && Distance(k.Mid, mid) < 20.0);
                    if (spanPx >= 3.0 && !dupH)
                    {
                        keptH.Add((mid, spanPx));
                        var idH = $"auto-pitch-h-{i + 1}-{j + 1}";
                        var nameH = $"圆{i + 1}－圆{j + 1}横向孔距";
                        program.Items.Add(new MeasurementItem
                        {
                            Id = idH, Name = nameH, Kind = MeasurementKind.Distance,
                            ReferenceA = c1.ItemId, ReferenceB = c2.ItemId,
                            ValueMode = "x", EvaluateTolerance = false
                        });
                        native.Items.Add(new ItemResult
                        {
                            ItemId = idH, Name = nameH, Kind = MeasurementKind.Distance,
                            Value = valH, Unit = converter.Unit, Verdict = "OK",
                            HasLowerLimit = false, HasUpperLimit = false,
                            Geometry = [imgPts[0], imgPts[1]],
                            EvaluationMethod = "横向孔心距",
                            Message = datumH is not null ? $"沿基准边「{datumH.Item.Name}」的横向孔间距"
                                : datumV is not null ? $"垂直于基准边「{datumV.Item.Name}」的横向孔间距"
                                : "沿水平方向的横向孔间距"
                        });
                        result.ItemCategories[idH] = "pitch-h";
                    }
                }
            }

            // Vertical pitch (纵向孔距): filter by actual projected datum-axis span (>= 3 px) and deduplicate redundant spans
            var projV = dxW * axisV.X + dyW * axisV.Y;
            var valV = Math.Abs(projV);
            if (keptV.Count < 8 && double.IsFinite(valV) && valV > 1e-9)
            {
                var pEndW = new ImagePoint(w[0].X + projV * axisV.X, w[0].Y + projV * axisV.Y);
                var imgPts = converter.ImageFromWorld([w[0], pEndW]);
                if (imgPts.Count == 2 && IsFinitePoint(imgPts[0]) && IsFinitePoint(imgPts[1]))
                {
                    var spanPx = Distance(imgPts[0], imgPts[1]);
                    var mid = new ImagePoint((imgPts[0].X + imgPts[1].X) * 0.5, (imgPts[0].Y + imgPts[1].Y) * 0.5);
                    var dupV = keptV.Any(k => Math.Abs(k.SpanPx - spanPx) < Math.Max(5.0, spanPx * 0.03) && Distance(k.Mid, mid) < 20.0);
                    if (spanPx >= 3.0 && !dupV)
                    {
                        keptV.Add((mid, spanPx));
                        var idV = $"auto-pitch-v-{i + 1}-{j + 1}";
                        var nameV = $"圆{i + 1}－圆{j + 1}纵向孔距";
                        program.Items.Add(new MeasurementItem
                        {
                            Id = idV, Name = nameV, Kind = MeasurementKind.Distance,
                            ReferenceA = c1.ItemId, ReferenceB = c2.ItemId,
                            ValueMode = "y", EvaluateTolerance = false
                        });
                        native.Items.Add(new ItemResult
                        {
                            ItemId = idV, Name = nameV, Kind = MeasurementKind.Distance,
                            Value = valV, Unit = converter.Unit, Verdict = "OK",
                            HasLowerLimit = false, HasUpperLimit = false,
                            Geometry = [imgPts[0], imgPts[1]],
                            EvaluationMethod = "纵向孔心距",
                            Message = datumV is not null ? $"沿基准边「{datumV.Item.Name}」的纵向孔间距"
                                : datumH is not null ? $"垂直于基准边「{datumH.Item.Name}」的纵向孔间距"
                                : "沿垂直方向的纵向孔间距"
                        });
                        result.ItemCategories[idV] = "pitch-v";
                    }
                }
            }
        }
    }

    private static void AppendHolePositions(
        MeasurementProgram program, RunResult native, List<ItemResult> acceptedCircles,
        LineInfo? datumV, LineInfo? datumH, WorldConverter converter, AutomaticMeasurementResult result)
    {
        if (acceptedCircles.Count == 0 || (datumV is null && datumH is null)) return;

        for (var i = 0; i < acceptedCircles.Count; i++)
        {
            var c = acceptedCircles[i];
            if (c.Geometry.Count == 0 || !IsFinitePoint(c.Geometry[0])) continue;
            var center = c.Geometry[0];

            if (datumV is not null)
            {
                if (TryCircleToLineFoot(center, datumV, converter, out var valH, out var footImg))
                {
                    var id = $"auto-hole-pos-h-{i + 1}";
                    var name = $"孔{i + 1}横向位置";
                    program.Items.Add(new MeasurementItem
                    {
                        Id = id, Name = name, Kind = MeasurementKind.Distance,
                        ReferenceA = c.ItemId, ReferenceB = datumV.Item.ItemId,
                        ValueMode = "euclidean", EvaluateTolerance = false
                    });
                    native.Items.Add(new ItemResult
                    {
                        ItemId = id, Name = name, Kind = MeasurementKind.Distance,
                        Value = valH, Unit = converter.Unit, Verdict = "OK",
                        HasLowerLimit = false, HasUpperLimit = false,
                        Geometry = [center, footImg],
                        EvaluationMethod = "孔横向位置",
                        Message = $"圆孔{i + 1}中心至纵向基准边「{datumV.Item.Name}」垂直距离"
                    });
                    result.ItemCategories[id] = "hole-pos-h";
                }
            }

            if (datumH is not null)
            {
                if (TryCircleToLineFoot(center, datumH, converter, out var valV, out var footImg))
                {
                    var id = $"auto-hole-pos-v-{i + 1}";
                    var name = $"孔{i + 1}纵向位置";
                    program.Items.Add(new MeasurementItem
                    {
                        Id = id, Name = name, Kind = MeasurementKind.Distance,
                        ReferenceA = c.ItemId, ReferenceB = datumH.Item.ItemId,
                        ValueMode = "euclidean", EvaluateTolerance = false
                    });
                    native.Items.Add(new ItemResult
                    {
                        ItemId = id, Name = name, Kind = MeasurementKind.Distance,
                        Value = valV, Unit = converter.Unit, Verdict = "OK",
                        HasLowerLimit = false, HasUpperLimit = false,
                        Geometry = [center, footImg],
                        EvaluationMethod = "孔纵向位置",
                        Message = $"圆孔{i + 1}中心至横向基准边「{datumH.Item.Name}」垂直距离"
                    });
                    result.ItemCategories[id] = "hole-pos-v";
                }
            }
        }
    }

    private static bool TryCircleToLineFoot(ImagePoint centerImg, LineInfo datum, WorldConverter converter, out double worldDist, out ImagePoint footImg)
    {
        worldDist = 0; footImg = centerImg;
        var w = converter.Convert([centerImg, datum.A, datum.B]);
        var ldx = w[2].X - w[1].X; var ldy = w[2].Y - w[1].Y;
        var lenSq = ldx * ldx + ldy * ldy;
        if (lenSq < 1e-18) return false;
        var t = ((w[0].X - w[1].X) * ldx + (w[0].Y - w[1].Y) * ldy) / lenSq;
        var footW = new ImagePoint(w[1].X + t * ldx, w[1].Y + t * ldy);
        worldDist = Distance(w[0], footW);
        if (!double.IsFinite(worldDist)) return false;
        var back = converter.ImageFromWorld([footW]);
        if (back.Count == 0 || !IsFinitePoint(back[0])) return false;
        footImg = back[0];
        return true;
    }

    private static void AppendAngles(
        MeasurementProgram program, RunResult native, List<ItemResult> acceptedLines,
        int imageWidth, int imageHeight, WorldConverter converter, AutomaticMeasurementResult result)
    {
        var infos = ExtractLineInfos(acceptedLines);
        if (infos.Count < 2) return;

        var adjList = new List<(LineInfo L1, LineInfo L2, double Deg, ImagePoint P1, ImagePoint P2, double Score)>();
        var oppList = new List<(LineInfo L1, LineInfo L2, double Deg, ImagePoint P1, ImagePoint P2, double Score)>();

        for (var i = 0; i < infos.Count; i++)
        for (var j = i + 1; j < infos.Count; j++)
        {
            var l1 = infos[i]; var l2 = infos[j];
            var ga = converter.Convert([l1.A, l1.B]);
            var gb = converter.Convert([l2.A, l2.B]);
            var ux = ga[1].X - ga[0].X; var uy = ga[1].Y - ga[0].Y;
            var vx = gb[1].X - gb[0].X; var vy = gb[1].Y - gb[0].Y;
            var norm = Math.Sqrt((ux * ux + uy * uy) * (vx * vx + vy * vy));
            if (norm < 1e-12) continue;
            var acuteDeg = Math.Acos(Math.Clamp(Math.Abs((ux * vx + uy * vy) / norm), 0, 1)) * 180.0 / Math.PI;
            if (!double.IsFinite(acuteDeg)) continue;

            var dAA = Distance(l1.A, l2.A);
            var dAB = Distance(l1.A, l2.B);
            var dBA = Distance(l1.B, l2.A);
            var dBB = Distance(l1.B, l2.B);
            var minEndDist = Math.Min(Math.Min(dAA, dAB), Math.Min(dBA, dBB));

            var mid1 = new ImagePoint((l1.A.X + l1.B.X) * 0.5, (l1.A.Y + l1.B.Y) * 0.5);
            var mid2 = new ImagePoint((l2.A.X + l2.B.X) * 0.5, (l2.A.Y + l2.B.Y) * 0.5);
            var anchor1 = mid1;
            var cornerDist = double.PositiveInfinity;
            if (TryIntersectLines2D(l1.A, l1.B, l2.A, l2.B, out var inter) &&
                inter.X >= -imageWidth * 0.1 && inter.X <= imageWidth * 1.1 &&
                inter.Y >= -imageHeight * 0.1 && inter.Y <= imageHeight * 1.1 &&
                Distance(inter, mid1) <= Math.Max(l1.Len, l2.Len) * 1.5 + 80)
            {
                anchor1 = inter;
                var d1 = Math.Min(Distance(inter, l1.A), Distance(inter, l1.B));
                var d2 = Math.Min(Distance(inter, l2.A), Distance(inter, l2.B));
                cornerDist = Math.Max(d1, d2);
            }

            // Treat lines meeting at a corner (including lines trimmed back from corner R-fillets / chamfers) as adjacent
            var isAdjacent = minEndDist <= 40.0 || cornerDist <= 48.0;
            if (isAdjacent)
            {
                if (acuteDeg is >= 10.0 and <= 170.0)
                {
                    var effDist = Math.Min(minEndDist, cornerDist);
                    var score = (l1.Len + l2.Len) / (1.0 + effDist * 0.1);
                    adjList.Add((l1, l2, acuteDeg, anchor1, mid2, score));
                }
            }
            else if (acuteDeg is >= 5.0 and <= 175.0)
            {
                var score = l1.Len + l2.Len;
                oppList.Add((l1, l2, acuteDeg, mid1, mid2, score));
            }
        }

        // Deduplicate adjacent angles sharing the same corner vertex and cap at 8
        var keptAdj = new List<(LineInfo L1, LineInfo L2, double Deg, ImagePoint P1, ImagePoint P2, double Score)>();
        foreach (var a in adjList.OrderByDescending(x => x.Score))
        {
            if (keptAdj.Count >= 8) break;
            if (keptAdj.Any(ex => Distance(ex.P1, a.P1) < 18.0 && Math.Abs(ex.Deg - a.Deg) < 3.0)) continue;
            keptAdj.Add(a);
        }

        var adjIdx = 0;
        foreach (var a in keptAdj)
        {
            adjIdx++;
            var id = $"auto-angle-adj-{adjIdx}";
            var name = $"相邻角度 {adjIdx}";
            program.Items.Add(new MeasurementItem
            {
                Id = id, Name = name, Kind = MeasurementKind.Angle,
                ReferenceA = a.L1.Item.ItemId, ReferenceB = a.L2.Item.ItemId,
                ValueMode = "acute", EvaluateTolerance = false
            });
            native.Items.Add(new ItemResult
            {
                ItemId = id, Name = name, Kind = MeasurementKind.Angle,
                Value = a.Deg, Unit = "°", Verdict = "OK",
                HasLowerLimit = false, HasUpperLimit = false,
                Geometry = [a.P1, a.P2],
                EvaluationMethod = "相邻两直线夹角",
                Message = $"相邻夹角（{a.L1.Item.Name} ∠ {a.L2.Item.Name}）"
            });
            result.ItemCategories[id] = "angle-adj";
        }

        // Deduplicate & cap opposite angles at 4 (suppress redundant ~90° opposite pairs when adjacent corners already cover them)
        var keptOpp = new List<(LineInfo L1, LineInfo L2, double Deg, ImagePoint P1, ImagePoint P2, double Score)>();
        foreach (var o in oppList.OrderByDescending(x => x.Score))
        {
            if (keptOpp.Count >= 4) break;
            if (keptAdj.Count > 0 && Math.Abs(o.Deg - 90.0) < 2.0) continue;
            if (keptOpp.Any(ex => Math.Abs(ex.Deg - o.Deg) < 2.0 && Distance(ex.P1, o.P1) < 28.0 && Distance(ex.P2, o.P2) < 28.0)) continue;
            keptOpp.Add(o);
        }

        var oppIdx = 0;
        foreach (var o in keptOpp)
        {
            oppIdx++;
            var id = $"auto-angle-opp-{oppIdx}";
            var name = $"相对角度 {oppIdx}";
            program.Items.Add(new MeasurementItem
            {
                Id = id, Name = name, Kind = MeasurementKind.Angle,
                ReferenceA = o.L1.Item.ItemId, ReferenceB = o.L2.Item.ItemId,
                ValueMode = "acute", EvaluateTolerance = false
            });
            native.Items.Add(new ItemResult
            {
                ItemId = id, Name = name, Kind = MeasurementKind.Angle,
                Value = o.Deg, Unit = "°", Verdict = "OK",
                HasLowerLimit = false, HasUpperLimit = false,
                Geometry = [o.P1, o.P2],
                EvaluationMethod = "相对两直线夹角",
                Message = $"相对夹角（{o.L1.Item.Name} ∠ {o.L2.Item.Name}）"
            });
            result.ItemCategories[id] = "angle-opp";
        }
    }

    private static bool TryIntersectLines2D(ImagePoint a1, ImagePoint a2, ImagePoint b1, ImagePoint b2, out ImagePoint intersection)
    {
        intersection = new ImagePoint();
        var d1x = a2.X - a1.X; var d1y = a2.Y - a1.Y;
        var d2x = b2.X - b1.X; var d2y = b2.Y - b1.Y;
        var denom = d1x * d2y - d1y * d2x;
        if (Math.Abs(denom) < 1e-9) return false;
        var t = ((b1.X - a1.X) * d2y - (b1.Y - a1.Y) * d2x) / denom;
        var ix = a1.X + t * d1x;
        var iy = a1.Y + t * d1y;
        if (!double.IsFinite(ix) || !double.IsFinite(iy)) return false;
        intersection = new ImagePoint(ix, iy);
        return true;
    }

    private static bool IsFinitePoint(ImagePoint p) => double.IsFinite(p.X) && double.IsFinite(p.Y);

    private void RunThresholdCirclesAutomatic(string imagePath, AutomaticMeasurementOptions options, AutomaticMeasurementResult result, MeasurementProgram program, string activeUnit)
    {
        using (var source = ReadImage(imagePath))
        {
            O.GetImageSize(source, out var imageWidth, out var imageHeight); O.CountChannels(source, out var channels);
            using (var chk = new WorldConverter(program.Calibration))
                chk.CheckImageSize((int)imageWidth, (int)imageHeight);
            QImage? converted = null;
            try
            {
                var image = source;
                if (channels == 3) { O.Rgb1ToGray(source, out converted, "bt601"); image = converted; }
                else if (channels != 1) throw new ArgumentException("当前自动圆孔测量支持单通道灰度或三通道彩色图像。");
                O.GetImageType(image, out var type); using (type) { if (type.Count == 0 || type.GetString(0) != "byte") throw new ArgumentException("当前自动圆孔阈值仅支持8位图像，请选用8位灰度或彩色图像。"); }
                var left = 0d; var top = 0d; var right = (double)imageWidth - 1; var bottom = (double)imageHeight - 1;
                if (options.UseRoi)
                {
                    var roiValues = new[] { options.X1, options.Y1, options.X2, options.Y2 }; if (roiValues.Any(v => !double.IsFinite(v))) throw new ArgumentException("测量区域坐标无效。");
                    left = Math.Min(options.X1, options.X2); right = Math.Max(options.X1, options.X2); top = Math.Min(options.Y1, options.Y2); bottom = Math.Max(options.Y1, options.Y2);
                    if (left < 0 || top < 0 || right >= imageWidth || bottom >= imageHeight || right - left < 16 || bottom - top < 16) throw new ArgumentException("矩形测量区域须位于图像内，宽高至少16 px。");
                }
                O.GenRectangle1(out var roi, top, left, bottom, right);
                using (roi)
                {
                    O.ReduceDomain(image, roi, out var reduced);
                    using (reduced)
                    {
                        O.Threshold(reduced, out var binary, options.Polarity == "bright" ? options.Threshold : 0, options.Polarity == "bright" ? 255 : options.Threshold);
                        using (binary)
                        {
                            O.Connection(binary, out var connected, "eight");
                            using (connected)
                            {
                                O.CountObj(connected, out var componentCount); result.ThresholdComponentCount = checked((int)componentCount);
                                using var features = Strings("area", "circularity");
                                using var minima = Numbers(Math.PI * Math.Pow(options.MinimumDiameter / 2, 2) * .75, options.MinimumCircularity);
                                using var maxima = Numbers(Math.PI * Math.Pow(options.MaximumDiameter / 2, 2) * 1.1, 1);
                                O.SelectShape(connected, out var selected, features, "and", minima, maxima);
                                using (selected)
                                {
                                    O.CountObj(selected, out var selectedCount); result.RejectedIncompleteOrNonCircularCount = result.ThresholdComponentCount - checked((int)selectedCount);
                                    if (selectedCount > 0)
                                    {
                                        O.AreaCenter(selected, out var areas, out var areaRows, out var areaColumns); O.Circularity(selected, out var circularities);
                                        O.SmallestCircle(selected, out var rows, out var columns, out var radii); O.InnerCircle(selected, out var innerRows, out var innerColumns, out var innerRadii);
                                        using (areas) using (areaRows) using (areaColumns) using (circularities) using (rows) using (columns) using (radii) using (innerRows) using (innerColumns) using (innerRadii)
                                        {
                                            for (var i = 0; i < radii.Count; i++)
                                            {
                                                var outerRadius = radii.GetDouble(i); var radius = innerRadii.GetDouble(i); var x = innerColumns.GetDouble(i); var y = innerRows.GetDouble(i); var ratio = radius / outerRadius;
                                                var searchWidth = Math.Clamp(radius * .15, 3, 15); var margin = radius + searchWidth + 3;
                                                if (!double.IsFinite(radius) || 2 * radius < options.MinimumDiameter || 2 * radius > options.MaximumDiameter || ratio < options.MinimumInnerOuterRatio || x - margin < left || y - margin < top || x + margin > right || y + margin > bottom) { result.RejectedIncompleteOrNonCircularCount++; continue; }
                                                result.Candidates.Add(new AutomaticCircleCandidate { X = x, Y = y, InitialRadius = radius, RegionArea = areas.GetDouble(i), Circularity = circularities.GetDouble(i), InnerOuterRatio = ratio });
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            finally { converted?.Dispose(); }
        }
        result.Candidates = result.Candidates.OrderBy(c => c.Y).ThenBy(c => c.X).Take(options.MaximumCircles).ToList();
        for (var i = 0; i < result.Candidates.Count; i++)
        {
            var candidate = result.Candidates[i]; candidate.Number = i + 1;
            program.Items.Add(new MeasurementItem { Id = "auto-circle-" + (i + 1), Name = "圆孔" + (i + 1) + "直径", Kind = MeasurementKind.Circle, EvaluateTolerance = false, EdgeThreshold = options.EdgeThreshold, EdgeTransition = "all", ValueMode = "diameter", Roi = new MeasurementRoi { CenterX = candidate.X, CenterY = candidate.Y, Radius = candidate.InitialRadius, SearchWidth = Math.Clamp(candidate.InitialRadius * .15, 3, 15) } });
        }
        if (program.Items.Count == 0) result.Measurement = new RunResult { ProgramName = program.Name, ImagePath = imagePath, Unit = activeUnit, Verdict = "未测出", Message = "测量区域内未找到满足直径、圆度和完整边界条件的圆孔。" };
        else
        {
            var native = Run(program, imagePath);
            using var supportConv = new WorldConverter(program.Calibration);
            var accepted = native.Items.Where(i => HasCompleteCircleSupport(i, supportConv)).ToList();
            result.RejectedIncompleteOrNonCircularCount += native.Items.Count - accepted.Count;
            var acceptedIds = accepted.Select(i => i.ItemId).ToHashSet();
            program.Items = program.Items.Where(i => acceptedIds.Contains(i.Id)).ToList();
            for (var n = 0; n < accepted.Count; n++)
            {
                accepted[n].Name = $"圆孔{n + 1}直径";
                program.Items.First(i => i.Id == accepted[n].ItemId).Name = accepted[n].Name;
                result.ItemCategories[accepted[n].ItemId] = "hole-diameter";
            }
            native.Items = accepted.ToList();
            AppendCenterDistances(program, native, accepted, options.IncludeCenterDistances, result);
            native.Verdict = accepted.Count > 0 ? "OK" : "未测出";
            native.Message = accepted.Count > 0 ? $"自动识别并核验保留 {accepted.Count} 个完整圆孔（单位 {native.Unit}，未作公差合格判定）。" : "候选未通过完整周向边缘核验，未测出可靠完整圆。";
            result.Measurement = native;
        }
    }

    private static void AppendCenterDistances(MeasurementProgram program, RunResult native, List<ItemResult> acceptedCircles, bool includeDistances, AutomaticMeasurementResult? autoResult = null)
    {
        if (!includeDistances || acceptedCircles.Count < 2) return;
        using var converter = new WorldConverter(program.Calibration);
        var selectedPairs = SelectCleanCirclePitchPairs(acceptedCircles, maxPairs: Math.Min(12, acceptedCircles.Count + 4));
        foreach (var (i, j) in selectedPairs)
        {
            var a = acceptedCircles[i].Geometry[0];
            var b = acceptedCircles[j].Geometry[0];
            var w = converter.Convert([a, b]);
            var value = Distance(w[0], w[1]);
            if (!double.IsFinite(value)) continue;
            var id = $"auto-distance-{i + 1}-{j + 1}";
            var name = $"圆{i + 1}－圆{j + 1}中心距";
            program.Items.Add(new MeasurementItem { Id = id, Name = name, Kind = MeasurementKind.Distance, ReferenceA = acceptedCircles[i].ItemId, ReferenceB = acceptedCircles[j].ItemId, ValueMode = "euclidean", EvaluateTolerance = false });
            native.Items.Add(new ItemResult { ItemId = id, Name = name, Kind = MeasurementKind.Distance, Value = value, Unit = converter.Unit, Verdict = "OK", HasLowerLimit = false, HasUpperLimit = false, Geometry = [a, b], EvaluationMethod = "两圆中心距", Message = "圆心直线距离" });
            if (autoResult is not null) autoResult.ItemCategories[id] = "pitch-direct";
        }
    }

    // =========================================================================
    // Automatic Measurement Geometry Hygiene Helpers:
    //   1. Collinear fragmented straight-edge consolidation (with gap tracking & auto ROI masks)
    //   2. Corner-aware end-inset caliper placement (avoiding R-fillets & C-chamfers)
    //   3. MST + Gabriel neighbor graph for clutter-free hole pitches
    // =========================================================================

    internal sealed class AutoLineCandidate
    {
        public double X1 { get; set; }
        public double Y1 { get; set; }
        public double X2 { get; set; }
        public double Y2 { get; set; }
        public double Length => Math.Sqrt((X2 - X1) * (X2 - X1) + (Y2 - Y1) * (Y2 - Y1));
        public string Polarity { get; set; } = "all";
        public double SuggestedSearchWidth { get; set; } = 8.5;
        public List<(double T0, double T1)> CoveredIntervals { get; set; } = [];
        public double CoveredLength => CoveredIntervals.Sum(iv => Math.Max(0.0, iv.T1 - iv.T0));
    }

    internal static List<AutoLineCandidate> MergeAutomaticCollinearLines(
        IReadOnlyList<SmartSnapLine> rawLines,
        double left, double top, double right, double bottom,
        double minLineLength, int maxLines)
    {
        var minFragLen = Math.Max(14.0, Math.Min(minLineLength * 0.35, 32.0));
        var candidates = new List<AutoLineCandidate>();
        foreach (var l in rawLines)
        {
            if (l.Length < minFragLen) continue;
            var sw = Math.Clamp(l.SuggestedSearchWidth > 0 ? l.SuggestedSearchWidth : 8.5, 4.0, 10.0);
            var margin = sw + 3.0;
            if (l.X1 < left + margin || l.Y1 < top + margin || l.X1 > right - margin || l.Y1 > bottom - margin ||
                l.X2 < left + margin || l.Y2 < top + margin || l.X2 > right - margin || l.Y2 > bottom - margin)
                continue;
            candidates.Add(new AutoLineCandidate
            {
                X1 = l.X1, Y1 = l.Y1, X2 = l.X2, Y2 = l.Y2,
                Polarity = string.IsNullOrWhiteSpace(l.Polarity) ? "all" : l.Polarity,
                SuggestedSearchWidth = sw,
                CoveredIntervals = [(0.0, l.Length)]
            });
        }

        if (candidates.Count >= 2)
        {
            candidates.Sort((x, y) => y.CoveredLength.CompareTo(x.CoveredLength));
            bool mergedAny;
            do
            {
                mergedAny = false;
                for (var i = 0; i < candidates.Count; i++)
                {
                    var a = candidates[i];
                    var adx = a.X2 - a.X1; var ady = a.Y2 - a.Y1;
                    var aLen = a.Length;
                    if (aLen < 1e-6) continue;
                    var aux = adx / aLen; var auy = ady / aLen;
                    var anx = -auy; var any = aux;

                    for (var j = i + 1; j < candidates.Count; j++)
                    {
                        var b = candidates[j];
                        var bdx = b.X2 - b.X1; var bdy = b.Y2 - b.Y1;
                        var bLen = b.Length;
                        if (bLen < 1e-6) continue;

                        var signedDot = (adx * bdx + ady * bdy) / (aLen * bLen);
                        var absDot = Math.Abs(signedDot);
                        var minSegLen = Math.Min(aLen, bLen);
                        var minCos = minSegLen >= 60.0 ? 0.9990 : 0.9978; // <= ~2.5° long / ~3.8° short
                        if (absDot < minCos) continue;

                        // Check polarity consistency along the aligned direction
                        var bPolAligned = signedDot >= 0 ? b.Polarity
                            : b.Polarity == "positive" ? "negative"
                            : b.Polarity == "negative" ? "positive"
                            : "all";
                        if (a.Polarity != "all" && bPolAligned != "all" && a.Polarity != bPolAligned)
                            continue;

                        // Longitudinal gap / overlap along A's axis
                        var tB1 = (b.X1 - a.X1) * aux + (b.Y1 - a.Y1) * auy;
                        var tB2 = (b.X2 - a.X1) * aux + (b.Y2 - a.Y1) * auy;
                        var bMin = Math.Min(tB1, tB2);
                        var bMax = Math.Max(tB1, tB2);
                        var gap = Math.Max(bMin - aLen, -bMax);
                        var maxAllowedGap = Math.Min(64.0, Math.Max(18.0, 0.45 * Math.Min(a.CoveredLength, b.CoveredLength)));
                        if (gap > maxAllowedGap) continue;

                        // Lateral collinearity check
                        var dB1 = Math.Abs((b.X1 - a.X1) * anx + (b.Y1 - a.Y1) * any);
                        var dB2 = Math.Abs((b.X2 - a.X1) * anx + (b.Y2 - a.Y1) * any);
                        if (gap <= 0.0)
                        {
                            if (dB1 > 2.6 || dB2 > 2.6) continue;
                        }
                        else
                        {
                            var bnx = -bdy / bLen; var bny = bdx / bLen;
                            var aEnd = bMin >= aLen ? new ImagePoint(a.X2, a.Y2) : new ImagePoint(a.X1, a.Y1);
                            var bEnd = (Math.Abs(tB1 - (bMin >= aLen ? aLen : 0.0)) <= Math.Abs(tB2 - (bMin >= aLen ? aLen : 0.0)))
                                ? new ImagePoint(b.X1, b.Y1) : new ImagePoint(b.X2, b.Y2);
                            var seamA = Math.Abs((bEnd.X - aEnd.X) * anx + (bEnd.Y - aEnd.Y) * any);
                            var seamB = Math.Abs((aEnd.X - bEnd.X) * bnx + (aEnd.Y - bEnd.Y) * bny);
                            if (seamA > 2.4 || seamB > 2.4) continue;
                        }

                        // Compute length-weighted merged axis
                        var sign = signedDot >= 0 ? 1.0 : -1.0;
                        var wA = a.CoveredLength; var wB = b.CoveredLength;
                        var mvx = aux * wA + (bdx / bLen) * sign * wB;
                        var mvy = auy * wA + (bdy / bLen) * sign * wB;
                        var mNorm = Math.Max(1e-6, Math.Sqrt(mvx * mvx + mvy * mvy));
                        var mux = mvx / mNorm; var muy = mvy / mNorm;
                        var mnx = -muy; var mny = mux;
                        var mx = ((a.X1 + a.X2) * 0.5 * wA + (b.X1 + b.X2) * 0.5 * wB) / (wA + wB);
                        var my = ((a.Y1 + a.Y2) * 0.5 * wA + (b.Y1 + b.Y2) * 0.5 * wB) / (wA + wB);

                        double ProjM(double px, double py) => (px - mx) * mux + (py - my) * muy;
                        double DevM(double px, double py) => Math.Abs((px - mx) * mnx + (py - my) * mny);

                        var tA0 = ProjM(a.X1, a.Y1); var tA1 = ProjM(a.X2, a.Y2);
                        var tBm0 = ProjM(b.X1, b.Y1); var tBm1 = ProjM(b.X2, b.Y2);
                        var minT = Math.Min(Math.Min(tA0, tA1), Math.Min(tBm0, tBm1));
                        var maxT = Math.Max(Math.Max(tA0, tA1), Math.Max(tBm0, tBm1));
                        var mergedLen = maxT - minT;
                        if (mergedLen < 1e-6) continue;

                        var maxEndDev = Math.Max(Math.Max(DevM(a.X1, a.Y1), DevM(a.X2, a.Y2)), Math.Max(DevM(b.X1, b.Y1), DevM(b.X2, b.Y2)));
                        if (maxEndDev > Math.Max(2.5, mergedLen * 0.004)) continue;

                        // Project both covered interval lists onto the merged [0, mergedLen] axis
                        var intervals = new List<(double T0, double T1)>(a.CoveredIntervals.Count + b.CoveredIntervals.Count);
                        foreach (var (s0, s1) in a.CoveredIntervals)
                        {
                            var p0x = a.X1 + aux * s0; var p0y = a.Y1 + auy * s0;
                            var p1x = a.X1 + aux * s1; var p1y = a.Y1 + auy * s1;
                            var u0 = ProjM(p0x, p0y) - minT;
                            var u1 = ProjM(p1x, p1y) - minT;
                            intervals.Add((Math.Clamp(Math.Min(u0, u1), 0.0, mergedLen), Math.Clamp(Math.Max(u0, u1), 0.0, mergedLen)));
                        }
                        var bux = bdx / bLen; var buy = bdy / bLen;
                        foreach (var (s0, s1) in b.CoveredIntervals)
                        {
                            var p0x = b.X1 + bux * s0; var p0y = b.Y1 + buy * s0;
                            var p1x = b.X1 + bux * s1; var p1y = b.Y1 + buy * s1;
                            var u0 = ProjM(p0x, p0y) - minT;
                            var u1 = ProjM(p1x, p1y) - minT;
                            intervals.Add((Math.Clamp(Math.Min(u0, u1), 0.0, mergedLen), Math.Clamp(Math.Max(u0, u1), 0.0, mergedLen)));
                        }
                        var mergedIntervals = ConsolidateIntervals(intervals, mergeGapPx: 2.5);
                        var totalCovered = mergedIntervals.Sum(iv => iv.T1 - iv.T0);
                        if (totalCovered / mergedLen < 0.55) continue;

                        a.X1 = mx + minT * mux;
                        a.Y1 = my + minT * muy;
                        a.X2 = mx + maxT * mux;
                        a.Y2 = my + maxT * muy;
                        a.Polarity = a.Polarity != "all" ? a.Polarity : bPolAligned;
                        a.SuggestedSearchWidth = Math.Min(a.SuggestedSearchWidth, b.SuggestedSearchWidth);
                        a.CoveredIntervals = mergedIntervals;

                        candidates.RemoveAt(j);
                        mergedAny = true;
                        break;
                    }
                    if (mergedAny) break;
                }
            } while (mergedAny);
        }

        // Filter by final minimum length, deduplicate near-overlapping parallel edges, and cap at maxLines
        var picked = new List<AutoLineCandidate>();
        foreach (var l in candidates.OrderByDescending(c => c.CoveredLength))
        {
            if (l.Length < minLineLength) continue;
            if (l.CoveredLength < Math.Max(16.0, minLineLength * 0.60)) continue;
            var midX = (l.X1 + l.X2) * 0.5;
            var midY = (l.Y1 + l.Y2) * 0.5;
            var ang = Math.Atan2(l.Y2 - l.Y1, l.X2 - l.X1);
            var dup = picked.Any(ex =>
            {
                var d = PointToSegmentDistance(midX, midY, ex.X1, ex.Y1, ex.X2, ex.Y2);
                if (d > 8.5) return false;
                var exAng = Math.Atan2(ex.Y2 - ex.Y1, ex.X2 - ex.X1);
                return Math.Abs(Math.Sin(ang - exAng)) < 0.16;
            });
            if (dup) continue;
            picked.Add(l);
            if (picked.Count >= maxLines) break;
        }
        return picked;
    }

    private static List<(double T0, double T1)> ConsolidateIntervals(List<(double T0, double T1)> raw, double mergeGapPx)
    {
        if (raw.Count == 0) return [];
        raw.Sort((a, b) => a.T0.CompareTo(b.T0));
        var res = new List<(double T0, double T1)> { raw[0] };
        for (var i = 1; i < raw.Count; i++)
        {
            var cur = raw[i];
            var last = res[^1];
            if (cur.T0 <= last.T1 + mergeGapPx)
                res[^1] = (last.T0, Math.Max(last.T1, cur.T1));
            else
                res.Add(cur);
        }
        return res;
    }

    /// <summary>
    /// Computes an automatically inset straight-line caliper ROI that stays cleanly away from corner R-fillets,
    /// C-chamfers, and adjacent perpendicular edges, and emits automatic ROI exclusion masks over any merged interior gaps.
    /// </summary>
    internal static (MeasurementRoi? Roi, List<MaskRect> Masks) BuildInsetLineRoiAndGapMasks(
        AutoLineCandidate line,
        IReadOnlyList<SmartSnapCircle> arcs,
        IReadOnlyList<AutoLineCandidate> allLines,
        double searchWidth,
        double left, double top, double right, double bottom)
    {
        var len = line.Length;
        if (!double.IsFinite(len) || len < 12.0) return (null, []);
        var ux = (line.X2 - line.X1) / len;
        var uy = (line.Y2 - line.Y1) / len;
        var nx = -uy;
        var ny = ux;

        var pStart = new ImagePoint(line.X1, line.Y1);
        var pEnd = new ImagePoint(line.X2, line.Y2);

        // 1. Base end inset proportional to edge length (4..12 px)
        var baseInset = Math.Clamp(len * 0.08, 4.0, 12.0);
        var trimStart = baseInset;
        var trimEnd = baseInset;

        // 2. Corner R-fillet arc proximity: push calipers further back from curved transitions
        foreach (var a in arcs)
        {
            if (a.IsClosed || a.Radius < 3.0) continue;
            var span = a.EndAngleDegrees - a.StartAngleDegrees;
            if (span < 20.0 || span > 330.0) continue;
            var sRad = a.StartAngleDegrees * Math.PI / 180.0;
            var eRad = a.EndAngleDegrees * Math.PI / 180.0;
            var arcP1 = new ImagePoint(a.CenterX + a.Radius * Math.Cos(sRad), a.CenterY - a.Radius * Math.Sin(sRad));
            var arcP2 = new ImagePoint(a.CenterX + a.Radius * Math.Cos(eRad), a.CenterY - a.Radius * Math.Sin(eRad));
            var nearTol = Math.Max(14.0, a.Radius * 0.45 + 4.0);
            var filletInset = Math.Clamp(a.Radius * 0.28 + 4.0, 8.0, 24.0);

            var dStart = Math.Min(Distance(pStart, arcP1), Distance(pStart, arcP2));
            if (dStart <= nearTol) trimStart = Math.Max(trimStart, filletInset);

            var dEnd = Math.Min(Distance(pEnd, arcP1), Distance(pEnd, arcP2));
            if (dEnd <= nearTol) trimEnd = Math.Max(trimEnd, filletInset);
        }

        // 3. Adjacent non-parallel line / chamfer proximity: prevent caliper half-width from crossing into neighbor edge
        var sin15 = Math.Sin(15.0 * Math.PI / 180.0);
        var lineNearTol = Math.Max(12.0, searchWidth * 1.35);
        foreach (var other in allLines)
        {
            if (ReferenceEquals(other, line)) continue;
            var oLen = other.Length;
            if (oLen < 1e-6) continue;
            var oux = (other.X2 - other.X1) / oLen;
            var ouy = (other.Y2 - other.Y1) / oLen;
            var sinAngle = Math.Abs(ux * ouy - uy * oux);
            if (sinAngle < sin15) continue;

            // Detect short chamfer bevel (~25°..65° turn, <= 65 px) vs regular perpendicular corner
            var isChamfer = oLen <= 65.0 && sinAngle >= 0.42 && sinAngle <= 0.91;
            var cornerInset = isChamfer
                ? Math.Clamp(searchWidth * 1.15 + 4.0, 8.0, 20.0)
                : Math.Clamp(searchWidth * 0.95 + 2.0, 6.0, 16.0);

            if (PointToSegmentDistance(pStart.X, pStart.Y, other.X1, other.Y1, other.X2, other.Y2) <= lineNearTol)
                trimStart = Math.Max(trimStart, cornerInset);
            if (PointToSegmentDistance(pEnd.X, pEnd.Y, other.X1, other.Y1, other.X2, other.Y2) <= lineNearTol)
                trimEnd = Math.Max(trimEnd, cornerInset);
        }

        // 4. Preserve a solid core span (>= max(18 px, 46% of line length))
        var minCoreLen = Math.Min(len, Math.Max(18.0, len * 0.46));
        var maxTotalTrim = Math.Max(0.0, len - minCoreLen);
        if (trimStart + trimEnd > maxTotalTrim && trimStart + trimEnd > 1e-6)
        {
            var scale = maxTotalTrim / (trimStart + trimEnd);
            trimStart *= scale;
            trimEnd *= scale;
        }

        var x1 = line.X1 + ux * trimStart;
        var y1 = line.Y1 + uy * trimStart;
        var x2 = line.X2 - ux * trimEnd;
        var y2 = line.Y2 - uy * trimEnd;

        var margin = searchWidth + 3.0;
        if (x1 < left + margin || y1 < top + margin || x1 > right - margin || y1 > bottom - margin ||
            x2 < left + margin || y2 < top + margin || x2 > right - margin || y2 > bottom - margin)
        {
            // Fallback to untrimmed endpoints if trimming moved outside ROI (should not happen)
            x1 = line.X1; y1 = line.Y1; x2 = line.X2; y2 = line.Y2;
            trimStart = 0.0; trimEnd = 0.0;
        }

        // 5. Generate automatic exclusion masks for any genuine interior gaps merged across collinear fragments
        var masks = new List<MaskRect>();
        var activeStart = trimStart;
        var activeEnd = len - trimEnd;
        var intervals = line.CoveredIntervals;
        for (var k = 0; k + 1 < intervals.Count; k++)
        {
            var g0 = Math.Max(activeStart, intervals[k].T1 - 1.5);
            var g1 = Math.Min(activeEnd, intervals[k + 1].T0 + 1.5);
            if (g1 - g0 < 3.0) continue;

            var p0x = line.X1 + ux * g0; var p0y = line.Y1 + uy * g0;
            var p1x = line.X1 + ux * g1; var p1y = line.Y1 + uy * g1;
            var halfLat = searchWidth + 3.0;
            var xs = new[] { p0x - nx * halfLat, p0x + nx * halfLat, p1x - nx * halfLat, p1x + nx * halfLat };
            var ys = new[] { p0y - ny * halfLat, p0y + ny * halfLat, p1y - ny * halfLat, p1y + ny * halfLat };
            masks.Add(new MaskRect
            {
                X1 = xs.Min(),
                Y1 = ys.Min(),
                X2 = xs.Max(),
                Y2 = ys.Max()
            });
        }

        var roi = new MeasurementRoi { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, SearchWidth = searchWidth };
        return (roi, masks);
    }

    /// <summary>
    /// Selects a clean, non-redundant set of hole center-distance pairs using an Euclidean Minimum Spanning Tree
    /// augmented with short Gabriel-graph neighbor edges (preserving 2-hole/3-hole full pairs while eliminating
    /// O(N^2) cross-diagonal spiderwebs on multi-hole complex parts).
    /// </summary>
    internal static List<(int I, int J)> SelectCleanCirclePitchPairs(List<ItemResult> circles, int maxPairs)
    {
        var n = circles.Count;
        if (n < 2) return [];
        var validIdx = new List<int>(n);
        for (var i = 0; i < n; i++)
            if (circles[i].Geometry.Count > 0 && IsFinitePoint(circles[i].Geometry[0]))
                validIdx.Add(i);

        var m = validIdx.Count;
        if (m < 2) return [];

        // Small hole count (2..3): keep all pairs cleanly
        if (m <= 3)
        {
            var all = new List<(int I, int J)>();
            for (var a = 0; a < m; a++)
            for (var b = a + 1; b < m; b++)
                all.Add((validIdx[a], validIdx[b]));
            return all;
        }

        // Build all candidate edges sorted by Euclidean pixel distance
        var edges = new List<(int A, int B, double DistSq)>(m * (m - 1) / 2);
        for (var a = 0; a < m; a++)
        for (var b = a + 1; b < m; b++)
        {
            var pa = circles[validIdx[a]].Geometry[0];
            var pb = circles[validIdx[b]].Geometry[0];
            var dx = pb.X - pa.X; var dy = pb.Y - pa.Y;
            edges.Add((a, b, dx * dx + dy * dy));
        }
        edges.Sort((x, y) => x.DistSq.CompareTo(y.DistSq));

        // 1. Kruskal Euclidean MST (m - 1 shortest edges connecting all holes)
        var parent = Enumerable.Range(0, m).ToArray();
        int Find(int x)
        {
            while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; }
            return x;
        }

        var selected = new List<(int I, int J)>(Math.Min(maxPairs, m + 4));
        var chosenSet = new HashSet<(int, int)>();
        foreach (var e in edges)
        {
            var ra = Find(e.A); var rb = Find(e.B);
            if (ra == rb) continue;
            parent[ra] = rb;
            chosenSet.Add((e.A, e.B));
            selected.Add((validIdx[e.A], validIdx[e.B]));
            if (selected.Count >= maxPairs) return selected;
        }

        // 2. Augment with short Gabriel-graph edges (closes clean 2x2 / rectangular grids without adding X-diagonals)
        foreach (var e in edges)
        {
            if (selected.Count >= maxPairs) break;
            if (chosenSet.Contains((e.A, e.B))) continue;
            var pa = circles[validIdx[e.A]].Geometry[0];
            var pb = circles[validIdx[e.B]].Geometry[0];
            var isGabriel = true;
            for (var k = 0; k < m; k++)
            {
                if (k == e.A || k == e.B) continue;
                var pk = circles[validIdx[k]].Geometry[0];
                var daSq = (pk.X - pa.X) * (pk.X - pa.X) + (pk.Y - pa.Y) * (pk.Y - pa.Y);
                var dbSq = (pk.X - pb.X) * (pk.X - pb.X) + (pk.Y - pb.Y) * (pk.Y - pb.Y);
                // Reject chords whose diameter circle contains OR touches a 3rd hole (eliminates 90° rectangular grid diagonals cleanly)
                if (daSq + dbSq <= e.DistSq * 1.02)
                {
                    isGabriel = false;
                    break;
                }
            }
            if (!isGabriel) continue;
            chosenSet.Add((e.A, e.B));
            selected.Add((validIdx[e.A], validIdx[e.B]));
        }

        return selected;
    }

    internal static bool HasCompleteCircleSupport(ItemResult item, WorldConverter converter) =>
        HasCircleSupport(item, converter, minEdges: 48, maxPixelResidual: 2.5, minBins: 24);

    internal static bool HasSmartCircleSupport(ItemResult item, WorldConverter converter) =>
        HasCircleSupport(item, converter, minEdges: 24, maxPixelResidual: 3.0, minBins: 14);

    private static bool HasCircleSupport(ItemResult item, WorldConverter converter, int minEdges, double maxPixelResidual, int minBins)
    {
        if (item.Kind != MeasurementKind.Circle || item.Verdict != "OK" || item.Value is not double value || !double.IsFinite(value) || item.Geometry.Count == 0 || item.Radius <= 0 || item.EdgePoints.Count < minEdges)
            return false;
        var bins = new HashSet<int>();
        if (converter.Unit == "px")
        {
            var c = item.Geometry[0];
            foreach (var p in item.EdgePoints)
            {
                var distance = Math.Sqrt(Math.Pow(p.X - c.X, 2) + Math.Pow(p.Y - c.Y, 2));
                if (Math.Abs(distance - item.Radius) > maxPixelResidual) continue;
                var angle = Math.Atan2(p.Y - c.Y, p.X - c.X);
                if (angle < 0) angle += Math.Tau;
                bins.Add(Math.Min(31, (int)(angle / Math.Tau * 32)));
            }
        }
        else
        {
            // F-P2-13: Evaluate radial residuals in calibrated world space so true physical circles under strong lens distortion or anisotropy are never rejected
            var cImg = item.Geometry[0];
            var probe = converter.Convert([cImg, new ImagePoint(cImg.X + 1.0, cImg.Y), new ImagePoint(cImg.X, cImg.Y + 1.0)]);
            var cW = probe[0];
            var rW = CircleWorldRadius(item, cW, converter);
            if (!double.IsFinite(rW) || rW <= 0) return false;
            var worldPerPx = Math.Max(Distance(cW, probe[1]), Distance(cW, probe[2]));
            if (!double.IsFinite(worldPerPx) || worldPerPx <= 0) worldPerPx = rW / Math.Max(1.0, item.Radius);
            var maxWorldResidual = maxPixelResidual * worldPerPx;
            var wEdges = converter.Convert(item.EdgePoints);
            foreach (var pw in wEdges)
            {
                var distance = Distance(pw, cW);
                if (Math.Abs(distance - rW) > maxWorldResidual) continue;
                var angle = Math.Atan2(pw.Y - cW.Y, pw.X - cW.X);
                if (angle < 0) angle += Math.Tau;
                bins.Add(Math.Min(31, (int)(angle / Math.Tau * 32)));
            }
        }
        return bins.Count >= minBins;
    }
}
