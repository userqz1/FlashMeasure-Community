using QiVision;
using O = QiVision.QOperatorSet;

namespace FlashMeasure.Core;

public sealed partial class MeasurementEngine
{
    // =========================================================================
    // Shared ROI Mask Helpers (instrument layout spec: 有效/无效屏蔽区域)
    // =========================================================================
    internal static List<ImagePoint[]> BuildTransformedMasks(MeasurementItem item, Func<double, double, ImagePoint> transform)
    {
        if (item.Masks is not { Count: > 0 }) return [];
        var quads = new List<ImagePoint[]>(item.Masks.Count);
        foreach (var m in item.Masks)
        {
            var l = Math.Min(m.X1, m.X2); var r = Math.Max(m.X1, m.X2);
            var t = Math.Min(m.Y1, m.Y2); var b = Math.Max(m.Y1, m.Y2);
            if (r - l < 1 || b - t < 1) continue;
            quads.Add([transform(l, t), transform(r, t), transform(r, b), transform(l, b)]);
        }
        return quads;
    }

    internal static bool IsPointMasked(ImagePoint p, List<ImagePoint[]> masks)
    {
        if (masks.Count == 0) return false;
        for (var m = 0; m < masks.Count; m++)
        {
            if (PointInConvexQuad(p, masks[m])) return true;
        }
        return false;
    }

    internal static bool PointInConvexQuad(ImagePoint p, ImagePoint[] q)
    {
        if (q.Length != 4) return false;
        var hasPos = false; var hasNeg = false;
        for (var i = 0; i < 4; i++)
        {
            var a = q[i];
            var b = q[(i + 1) & 3];
            var cross = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
            if (cross > 1e-9) hasPos = true;
            else if (cross < -1e-9) hasNeg = true;
            if (hasPos && hasNeg) return false;
        }
        return true;
    }

    // =========================================================================
    // Dispatcher for Phase 1 & Phase 2 Direct Rectangular-ROI Tools
    // =========================================================================
    private static bool TryMeasureAdvanced2D(QImage image, MeasurementProgram program, MeasurementItem item, ItemResult result,
        Func<double, double, ImagePoint> transform, WorldConverter converter, int width, int height)
    {
        switch (item.Kind)
        {
            case MeasurementKind.ExtremePoint:
                MeasureExtremePoint(image, item, result, transform, converter, width, height);
                return true;
            case MeasurementKind.AreaPerimeter:
                MeasureAreaPerimeter(image, item, result, transform, converter, width, height);
                return true;
            case MeasurementKind.Profile:
                MeasureProfileComparison(image, program, item, result, transform, converter, width, height);
                return true;
            default:
                return false;
        }
    }

    // =========================================================================
    // Shared Native QiVision Subpixel Contour Extraction inside Rect ROI
    // =========================================================================
    private static List<List<ImagePoint>> ExtractSubpixelContoursInRect(
        QImage image, MeasurementItem item, Func<double, double, ImagePoint> transform,
        int width, int height, List<ImagePoint[]> masks, out ImagePoint[] roiQuad, out List<ImagePoint> maskedOut)
    {
        maskedOut = [];
        var l = Math.Min(item.Roi.X1, item.Roi.X2);
        var r = Math.Max(item.Roi.X1, item.Roi.X2);
        var t = Math.Min(item.Roi.Y1, item.Roi.Y2);
        var b = Math.Max(item.Roi.Y1, item.Roi.Y2);
        if (r - l < 6 || b - t < 6) throw new ArgumentException("矩形测量区域至少需要 6 × 6 px。");

        roiQuad = [transform(l, t), transform(r, t), transform(r, b), transform(l, b)];
        var minX = Math.Clamp((int)Math.Floor(roiQuad.Min(p => p.X)) - 2, 0, width - 1);
        var minY = Math.Clamp((int)Math.Floor(roiQuad.Min(p => p.Y)) - 2, 0, height - 1);
        var maxX = Math.Clamp((int)Math.Ceiling(roiQuad.Max(p => p.X)) + 2, 0, width - 1);
        var maxY = Math.Clamp((int)Math.Ceiling(roiQuad.Max(p => p.Y)) + 2, 0, height - 1);
        if (maxX - minX < 4 || maxY - minY < 4)
            throw new ArgumentException("变换后的测量矩形超出图像范围。");

        var sigma = Math.Clamp(item.EdgeSigma <= 0 ? 1.0 : item.EdgeSigma, 0.5, 5.0);
        var high = Math.Clamp(item.EdgeThreshold <= 0 ? 20.0 : item.EdgeThreshold, 4.0, 200.0);
        var low = Math.Max(2.0, high * 0.45);

        var result = new List<List<ImagePoint>>();
        O.GenRectangle1(out var region, minY, minX, maxY, maxX);
        using (region)
        {
            O.ReduceDomain(image, region, out var domainImage);
            using (domainImage)
            {
                O.EdgesSubPix(domainImage, out var rawEdges, "canny", sigma, low, high);
                if (rawEdges.Count == 0 && high > 10 && high <= 22.0)
                {
                    rawEdges.Dispose();
                    O.EdgesSubPix(domainImage, out rawEdges, "canny", Math.Max(0.8, sigma * 0.8), 4.0, Math.Max(8.0, high * 0.5));
                }
                using (rawEdges)
                {
                    for (var i = 0; i < rawEdges.Count; i++)
                    {
                        using var contour = rawEdges.Get(i);
                        O.GetContourXld(contour, out var rows, out var cols);
                        using (rows) using (cols)
                        {
                            var n = rows.Count;
                            if (n < 3) continue;
                            var run = new List<ImagePoint>(n);
                            for (var k = 0; k < n; k++)
                            {
                                var pt = new ImagePoint(cols.GetDouble(k), rows.GetDouble(k));
                                if (!FinitePoint(pt) || !PointInConvexQuad(pt, roiQuad))
                                {
                                    if (run.Count >= 3) { result.Add(run); run = new List<ImagePoint>(); }
                                    else run.Clear();
                                    continue;
                                }
                                if (IsPointMasked(pt, masks))
                                {
                                    maskedOut.Add(pt);
                                    if (run.Count >= 3) { result.Add(run); run = new List<ImagePoint>(); }
                                    else run.Clear();
                                    continue;
                                }
                                run.Add(pt);
                            }
                            if (run.Count >= 3) result.Add(run);
                        }
                    }
                }
            }
        }
        return result;
    }

    // =========================================================================
    // Tool 1: ExtremePoint (最大点 / 最小点, instrument layout spec)
    // =========================================================================
    private static void MeasureExtremePoint(QImage image, MeasurementItem item, ItemResult result,
        Func<double, double, ImagePoint> transform, WorldConverter converter, int width, int height)
    {
        var masks = BuildTransformedMasks(item, transform);
        var contours = ExtractSubpixelContoursInRect(image, item, transform, width, height, masks, out var roiQuad, out var maskedOut);
        var allPts = contours.SelectMany(c => c).ToList();
        if (allPts.Count == 0)
            throw new InvalidOperationException("矩形区域内未检测到有效亚像素边缘点；请调整区域、边缘阈值或屏蔽区。");

        // Local workpiece-aligned X/Y unit vectors from transformed ROI quad
        var origin = roiQuad[0];
        var ux = roiQuad[1].X - roiQuad[0].X; var uy = roiQuad[1].Y - roiQuad[0].Y;
        var uLen = Math.Max(1e-9, Math.Sqrt(ux * ux + uy * uy)); ux /= uLen; uy /= uLen;
        var vx = roiQuad[3].X - roiQuad[0].X; var vy = roiQuad[3].Y - roiQuad[0].Y;
        var vLen = Math.Max(1e-9, Math.Sqrt(vx * vx + vy * vy)); vx /= vLen; vy /= vLen;

        var mode = string.IsNullOrEmpty(item.ValueMode) ? "top" : item.ValueMode;
        ImagePoint best = mode switch
        {
            "bottom" => allPts.MaxBy(p => (p.X - origin.X) * vx + (p.Y - origin.Y) * vy)!,
            "left" => allPts.MinBy(p => (p.X - origin.X) * ux + (p.Y - origin.Y) * uy)!,
            "right" => allPts.MaxBy(p => (p.X - origin.X) * ux + (p.Y - origin.Y) * uy)!,
            _ => allPts.MinBy(p => (p.X - origin.X) * vx + (p.Y - origin.Y) * vy)!
        };
        var modeLabel = mode switch { "bottom" => "最下点 (Max Y)", "left" => "最左点 (Min X)", "right" => "最右点 (Max X)", _ => "最上点 (Min Y)" };
        var bestWorld = converter.Convert([best])[0];
        result.Geometry = [best];
        result.EdgePoints = DownsamplePoints(allPts, 140);
        result.RejectedEdgePoints = DownsamplePoints(maskedOut, 80);
        result.Value = null;
        result.Unit = converter.Unit;
        result.IsReference = true;
        result.EvaluationMethod = $"亚像素极值点提取（{modeLabel} · 候选点 {allPts.Count}）";
        result.Message = $"坐标 ({bestWorld.X:0.###}, {bestWorld.Y:0.###}) {converter.Unit}" + (maskedOut.Count > 0 ? $" · 已屏蔽 {maskedOut.Count} 点" : "");
    }

    // =========================================================================
    // Tool 2 & 3: CombineLine / CombineCircle (线的结合 / 圆的结合, instrument layout spec/45)
    // =========================================================================
    private static void DeriveCombineLine(MeasurementItem item, ItemResult result, ItemResult a, ItemResult b, ItemResult? c, WorldConverter converter)
    {
        if (!MeasurementCatalog.IsLineKind(a.Kind) || !MeasurementCatalog.IsLineKind(b.Kind))
            throw new InvalidOperationException("线的结合必须引用直线要素。");
        if (c is not null && !MeasurementCatalog.IsLineKind(c.Kind))
            throw new InvalidOperationException("第 3 个结合引用也必须为直线要素。");

        var allPts = new List<ImagePoint>();
        var srcCount = 0;
        foreach (var src in new[] { a, b, c })
        {
            if (src is null) continue;
            srcCount++;
            if (src.EdgePoints.Count >= 2) allPts.AddRange(src.EdgePoints);
            else if (src.Geometry.Count >= 2) allPts.AddRange(src.Geometry);
        }
        if (allPts.Count < 3) throw new InvalidOperationException("结合直线的有效边缘点不足（需至少 3 点）。");

        var outlierDist = item.OutlierDistanceThreshold <= 0 ? 3.0 : item.OutlierDistanceThreshold;
        var fitMethod = string.IsNullOrEmpty(item.FitMethod) ? "ransac" : item.FitMethod;
        var isCalibrated = !string.Equals(converter.Unit, "px", StringComparison.OrdinalIgnoreCase);

        if (isCalibrated)
        {
            // F-P1-09: Fit combined line directly in calibrated world space with tangent-span endpoints
            var worldAll = converter.Convert(allPts);
            var anchor = new ImagePoint(allPts.Average(p => p.X), allPts.Average(p => p.Y));
            var worldPerPx = EstimateLocalWorldPerPixel(anchor, converter);
            var (wInliers, _, wStart, wEnd, inlierMask) = RobustFitLineWithMask(worldAll, Math.Max(1e-6, outlierDist * worldPerPx), Math.Max(0, item.IgnorePointCount), fitMethod);
            if (wInliers.Count < 2) throw new InvalidOperationException("结合直线稳健拟合失败。");

            var inliersImg = new List<ImagePoint>(wInliers.Count);
            var outliersImg = new List<ImagePoint>(allPts.Count - wInliers.Count);
            for (var k = 0; k < allPts.Count; k++)
            {
                if (inlierMask[k]) inliersImg.Add(allPts[k]);
                else outliersImg.Add(allPts[k]);
            }
            result.Geometry = converter.ImageFromWorld([wStart, wEnd]);
            result.EdgePoints = inliersImg;
            result.RejectedEdgePoints = outliersImg;
            result.Value = Distance(wStart, wEnd);
            result.IsReference = true;
            result.EvaluationMethod = $"线的结合（合并 {srcCount} 段 · 世界坐标稳健拟合 · 内点 {inliersImg.Count}/{allPts.Count}）";
            result.Message = $"合并跨度 {result.Value:0.###} {converter.Unit}";
            return;
        }

        var (inliers, outliers, fp1, fp2) = RobustFitLineXld(allPts, outlierDist, Math.Max(0, item.IgnorePointCount), fitMethod);
        if (inliers.Count < 2) throw new InvalidOperationException("结合直线稳健拟合失败。");

        // Project all inliers onto fitted line so endpoints cleanly bridge the gap between combined segments
        var len = Math.Max(1e-9, Distance(fp1, fp2));
        var ux = (fp2.X - fp1.X) / len; var uy = (fp2.Y - fp1.Y) / len;
        double minT = double.MaxValue, maxT = double.MinValue;
        foreach (var pt in inliers)
        {
            var t = (pt.X - fp1.X) * ux + (pt.Y - fp1.Y) * uy;
            if (t < minT) minT = t;
            if (t > maxT) maxT = t;
        }
        var pStart = new ImagePoint(fp1.X + minT * ux, fp1.Y + minT * uy);
        var pEnd = new ImagePoint(fp1.X + maxT * ux, fp1.Y + maxT * uy);
        result.Geometry = [pStart, pEnd];
        result.EdgePoints = inliers;
        result.RejectedEdgePoints = outliers;
        result.Value = Distance(pStart, pEnd);
        result.IsReference = true;
        result.EvaluationMethod = $"线的结合（合并 {srcCount} 段 · 内点 {inliers.Count}/{allPts.Count} · 切向包络拟合）";
        result.Message = $"合并跨度 {result.Value:0.###} {converter.Unit}";
    }

    private static void DeriveCombineCircle(MeasurementItem item, ItemResult result, ItemResult a, ItemResult b, ItemResult? c, WorldConverter converter)
    {
        static bool ValidCirc(MeasurementKind k) => MeasurementCatalog.IsCircleKind(k) || MeasurementCatalog.IsArcKind(k);
        if (!ValidCirc(a.Kind) || !ValidCirc(b.Kind))
            throw new InvalidOperationException("圆的结合必须引用圆或圆弧要素。");
        if (c is not null && !ValidCirc(c.Kind))
            throw new InvalidOperationException("第 3 个结合引用也必须为圆或圆弧要素。");

        var allPts = new List<ImagePoint>();
        var srcCount = 0;
        foreach (var src in new[] { a, b, c })
        {
            if (src is null) continue;
            srcCount++;
            if (src.EdgePoints.Count >= 3) allPts.AddRange(src.EdgePoints);
            else if (src.DisplayContour.Count >= 3) allPts.AddRange(src.DisplayContour);
        }
        if (allPts.Count < 6) throw new InvalidOperationException("结合圆的有效边缘点不足（需至少 6 点）。");

        var outlierDist = item.OutlierDistanceThreshold <= 0 ? 3.0 : item.OutlierDistanceThreshold;
        var fitMethod = string.IsNullOrEmpty(item.FitMethod) ? "ransac" : item.FitMethod;
        var (inliers, outliers, centerImg, radiusImg) = RobustFitCircleXld(allPts, outlierDist, Math.Max(0, item.IgnorePointCount), fitMethod);
        if (inliers.Count < 5 || !double.IsFinite(radiusImg) || radiusImg <= 0)
            throw new InvalidOperationException("结合圆稳健拟合失败，请确认被引用的圆/圆弧共圆。");

        result.Geometry = [centerImg];
        result.Radius = radiusImg;
        result.EdgePoints = inliers;
        result.RejectedEdgePoints = outliers;
        result.Unit = converter.Unit;
        if (converter.Unit == "px")
        {
            result.Value = item.ValueMode == "radius" ? radiusImg : 2 * radiusImg;
        }
        else
        {
            var worldPts = converter.Convert(inliers);
            using var contour = PrecisionContour(worldPts);
            O.FitCircleContourXld(contour, "geometric", out var wCr, out var wCc, out var wRad, out _, out _);
            if (double.IsFinite(wCr) && double.IsFinite(wCc))
                result.Geometry = converter.ImageFromWorld([new ImagePoint(wCc, wCr)]);
            result.Value = item.ValueMode == "radius" ? wRad : 2 * wRad;
        }
        result.EvaluationMethod = $"圆的结合（合并 {srcCount} 段 · 内点 {inliers.Count}/{allPts.Count} · FitCircleContourXld）";
    }

    // =========================================================================
    // Shared 2-Line Corner Wedge & Caliper Ray Helpers (instrument layout spec)
    // =========================================================================
    private readonly record struct CornerWedgeFrame(
        ImagePoint Vertex,
        ImagePoint U1,
        ImagePoint U2,
        ImagePoint BDir,
        ImagePoint TDir,
        ImagePoint N1In,
        ImagePoint N2In,
        double ThetaRad,
        double TanHalf,
        double DProbeMax);

    private static List<(ImagePoint Pt, double D, double Amp)> ScanRayEdges(
        QImage image, ImagePoint origin, double dirX, double dirY,
        double dStart, double dEnd, double halfWidth, double sigma, double threshold, int width, int height)
    {
        if (dEnd <= dStart + 2.0) return [];
        var pad = Math.Max(3.0, halfWidth + 2.0);
        double minX = pad, maxX = width - 1.0 - pad;
        double minY = pad, maxY = height - 1.0 - pad;
        if (maxX <= minX || maxY <= minY) return [];

        double tMin = dStart, tMax = dEnd;
        static bool ClipSlab(double o, double d, double lo, double hi, ref double t0, ref double t1)
        {
            if (Math.Abs(d) < 1e-12) return o >= lo && o <= hi;
            var a = (lo - o) / d;
            var b = (hi - o) / d;
            if (a > b) (a, b) = (b, a);
            if (a > t0) t0 = a;
            if (b < t1) t1 = b;
            return t1 > t0;
        }
        if (!ClipSlab(origin.X, dirX, minX, maxX, ref tMin, ref tMax)) return [];
        if (!ClipSlab(origin.Y, dirY, minY, maxY, ref tMin, ref tMax)) return [];
        if (tMax - tMin < 4.0) return [];

        var midD = 0.5 * (tMin + tMax);
        var len1 = 0.5 * (tMax - tMin);
        var center = new ImagePoint(origin.X + midD * dirX, origin.Y + midD * dirY);
        if (!ProfileRectangleFits(center, dirX, dirY, len1, halfWidth, width, height))
        {
            len1 = Math.Max(2.0, len1 - 1.5);
            if (!ProfileRectangleFits(center, dirX, dirY, len1, halfWidth, width, height)) return [];
        }

        O.GenMeasureRectangle2(center.Y, center.X, Math.Atan2(-dirY, dirX), len1, halfWidth, width, height, "bilinear", out var handle);
        using (handle)
        {
            O.MeasurePos(image, handle, sigma, threshold, "all", "all", out var rows, out var cols, out var amps, out _);
            using (rows) using (cols) using (amps)
            {
                if (rows.Count == 0 || rows.Count != cols.Count || rows.Count != amps.Count) return [];
                var hits = new List<(ImagePoint Pt, double D, double Amp)>(rows.Count);
                for (var i = 0; i < rows.Count; i++)
                {
                    var pt = new ImagePoint(cols.GetDouble(i), rows.GetDouble(i));
                    if (!FinitePoint(pt)) continue;
                    var d = (pt.X - origin.X) * dirX + (pt.Y - origin.Y) * dirY;
                    hits.Add((pt, d, amps.GetDouble(i)));
                }
                hits.Sort((p, q) => p.D.CompareTo(q.D));
                return hits;
            }
        }
    }

    private static CornerWedgeFrame BuildCornerWedge(ItemResult a, ItemResult b, int width, int height, string toolName)
    {
        if (!MeasurementCatalog.IsLineKind(a.Kind) || a.Geometry.Count != 2 ||
            !MeasurementCatalog.IsLineKind(b.Kind) || b.Geometry.Count != 2)
            throw new InvalidOperationException($"{toolName}需要引用两条构成拐角的直线要素。");

        var v = LineIntersection(a.Geometry, b.Geometry);
        static ImagePoint RayFromVertex(ImagePoint vertex, List<ImagePoint> seg)
        {
            var mid = new ImagePoint((seg[0].X + seg[1].X) * 0.5, (seg[0].Y + seg[1].Y) * 0.5);
            var dx = mid.X - vertex.X;
            var dy = mid.Y - vertex.Y;
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-3)
            {
                dx = seg[1].X - seg[0].X;
                dy = seg[1].Y - seg[0].Y;
                len = Math.Sqrt(dx * dx + dy * dy);
            }
            if (len < 1e-9) throw new InvalidOperationException("引用直线退化，无法建立拐角坐标系。");
            return new ImagePoint(dx / len, dy / len);
        }

        var u1 = RayFromVertex(v, a.Geometry);
        var u2 = RayFromVertex(v, b.Geometry);
        var cosTheta = Math.Clamp(u1.X * u2.X + u1.Y * u2.Y, -1.0, 1.0);
        var thetaRad = Math.Acos(cosTheta);
        var thetaDeg = thetaRad * 180.0 / Math.PI;
        if (thetaDeg < 15.0 || thetaDeg > 165.0)
            throw new InvalidOperationException($"构成{toolName}的两条直线夹角为 {thetaDeg:0.1}°，近乎平行或共线，无法形成有效拐角。");

        var bx = u1.X + u2.X;
        var by = u1.Y + u2.Y;
        var bLen = Math.Max(1e-9, Math.Sqrt(bx * bx + by * by));
        var bDir = new ImagePoint(bx / bLen, by / bLen);
        var tDir = new ImagePoint(-bDir.Y, bDir.X);

        var n1 = new ImagePoint(-u1.Y, u1.X);
        if (n1.X * u2.X + n1.Y * u2.Y < 0) n1 = new ImagePoint(-n1.X, -n1.Y);
        var n2 = new ImagePoint(-u2.Y, u2.X);
        if (n2.X * u1.X + n2.Y * u1.Y < 0) n2 = new ImagePoint(-n2.X, -n2.Y);

        var tA0 = (a.Geometry[0].X - v.X) * u1.X + (a.Geometry[0].Y - v.Y) * u1.Y;
        var tA1 = (a.Geometry[1].X - v.X) * u1.X + (a.Geometry[1].Y - v.Y) * u1.Y;
        var tB0 = (b.Geometry[0].X - v.X) * u2.X + (b.Geometry[0].Y - v.Y) * u2.Y;
        var tB1 = (b.Geometry[1].X - v.X) * u2.X + (b.Geometry[1].Y - v.Y) * u2.Y;
        var nearA = Math.Max(0.0, Math.Min(tA0, tA1));
        var farA = Math.Max(10.0, Math.Max(tA0, tA1));
        var nearB = Math.Max(0.0, Math.Min(tB0, tB1));
        var farB = Math.Max(10.0, Math.Max(tB0, tB1));

        var legEst = Math.Max(Math.Max(nearA, nearB), 12.0);
        var maxLegBound = Math.Max(Math.Max(farA, farB) * 1.15 + 32.0, 80.0);
        var dProbeMax = Math.Clamp(Math.Max(legEst * 2.2 + 24.0, 64.0), 40.0, Math.Min(maxLegBound, Math.Min(width, height) * 0.48));

        return new CornerWedgeFrame(v, u1, u2, bDir, tDir, n1, n2, thetaRad, Math.Tan(thetaRad * 0.5), dProbeMax);
    }

    private static void AttachCornerDiagnosticAnchor(ItemResult result, ItemResult a, ItemResult b, CornerWedgeFrame w)
    {
        if (!FinitePoint(w.Vertex)) return;
        static ImagePoint NearestEnd(IReadOnlyList<ImagePoint> seg, ImagePoint target)
            => seg.Count >= 2 && Distance(seg[1], target) < Distance(seg[0], target) ? seg[1] : seg[0];
        result.Geometry = [w.Vertex];
        if (a.Geometry.Count >= 1 && b.Geometry.Count >= 1)
            result.ExtensionLines = [[NearestEnd(a.Geometry, w.Vertex), w.Vertex], [NearestEnd(b.Geometry, w.Vertex), w.Vertex]];
    }

    private static (double D1, double D2) CornerWedgeLineDistances(CornerWedgeFrame w, ImagePoint p)
    {
        var dx = p.X - w.Vertex.X;
        var dy = p.Y - w.Vertex.Y;
        return (dx * w.N1In.X + dy * w.N1In.Y, dx * w.N2In.X + dy * w.N2In.Y);
    }

    private static (List<ImagePoint> Points, double DMid, double AmpSign, double ActiveThreshold) ScanCornerWedgeCluster(
        QImage image, CornerWedgeFrame w, double sigma, double baseThreshold,
        double lineMargin, double sSpanScale, int width, int height)
    {
        double activeThreshold = baseThreshold;
        var probeHits = new List<(double D, double Amp)>();

        for (var attempt = 0; attempt < 2 && probeHits.Count == 0; attempt++)
        {
            var thr = attempt == 0 ? baseThreshold : Math.Max(6.0, baseThreshold * 0.5);
            activeThreshold = thr;
            foreach (var s in new[] { -2.0, -1.0, 0.0, 1.0, 2.0 })
            {
                var dEntry = Math.Abs(s) / Math.Max(0.15, w.TanHalf);
                if (dEntry >= w.DProbeMax * 0.5) continue;
                var origin = new ImagePoint(w.Vertex.X + s * w.TDir.X, w.Vertex.Y + s * w.TDir.Y);
                var hits = ScanRayEdges(image, origin, w.BDir.X, w.BDir.Y, dEntry - 3.5, w.DProbeMax, 1.0, sigma, thr, width, height);
                foreach (var h in hits)
                {
                    if (h.D <= 0.6) continue;
                    var (d1, d2) = CornerWedgeLineDistances(w, h.Pt);
                    if (d1 > Math.Min(lineMargin, 1.2) && d2 > Math.Min(lineMargin, 1.2))
                    {
                        probeHits.Add((h.D, h.Amp));
                        break;
                    }
                }
            }
        }

        if (probeHits.Count == 0)
            throw new InvalidOperationException("两条直线的交点处未检测到有效拐角边缘（可能为尖角或边缘对比度过低）。");

        probeHits.Sort((p, q) => p.D.CompareTo(q.D));
        var dMid = probeHits[probeHits.Count / 2].D;
        var ampMed = probeHits.OrderBy(h => h.Amp).ElementAt(probeHits.Count / 2).Amp;
        var ampSign = ampMed >= 0 ? 1.0 : -1.0;

        var effLineMargin = Math.Min(lineMargin, Math.Max(0.45, dMid * 0.22));
        var sSpan = Math.Clamp(dMid * w.TanHalf * sSpanScale + 8.0, 10.0, Math.Min(w.DProbeMax * Math.Max(0.5, w.TanHalf) + 12.0, Math.Max(width, height) * 0.45));
        var minStep = dMid < 10.0 ? 0.5 : 1.0;
        var stepS = Math.Clamp(sSpan / 28.0, minStep, 2.2);
        var halfCount = Math.Clamp((int)Math.Ceiling(sSpan / stepS), 8, 42);
        var dMaxScan = Math.Min(w.DProbeMax, dMid * 2.8 + 16.0);

        var rayHits = new (ImagePoint Pt, double D, double S)?[2 * halfCount + 1];
        for (var k = -halfCount; k <= halfCount; k++)
        {
            var s = k * stepS;
            var dEntry = Math.Abs(s) / Math.Max(0.15, w.TanHalf);
            if (dEntry >= dMaxScan - 2.0) continue;
            var origin = new ImagePoint(w.Vertex.X + s * w.TDir.X, w.Vertex.Y + s * w.TDir.Y);
            var hits = ScanRayEdges(image, origin, w.BDir.X, w.BDir.Y, dEntry - 3.5, dMaxScan, Math.Clamp(stepS * 0.6, 0.5, 1.4), sigma, activeThreshold, width, height);
            foreach (var h in hits)
            {
                if (h.D <= 0.5 || h.Amp * ampSign <= 0) continue;
                var (d1, d2) = CornerWedgeLineDistances(w, h.Pt);
                if (d1 > effLineMargin && d2 > effLineMargin)
                {
                    rayHits[k + halfCount] = (h.Pt, h.D, s);
                    break;
                }
            }
        }

        // Walk outward from s = 0 in both directions to isolate the single continuous corner bevel/arc
        var selected = new List<(ImagePoint Pt, double D, double S)>();
        var centerIdx = halfCount;
        var seedD = dMid;
        if (rayHits[centerIdx] is { } ch && Math.Abs(ch.D - dMid) <= Math.Max(5.0, dMid * 0.35))
        {
            selected.Add(ch);
            seedD = ch.D;
        }
        void WalkDirection(int dir)
        {
            var prevD = seedD;
            var prevS = 0.0;
            var missed = 0;
            for (var step = 1; step <= halfCount; step++)
            {
                var idx = centerIdx + dir * step;
                if (rayHits[idx] is { } hit)
                {
                    var maxJump = Math.Max(4.5, Math.Abs(hit.S - prevS) * 2.35);
                    if (Math.Abs(hit.D - prevD) <= maxJump)
                    {
                        selected.Add(hit);
                        prevD = hit.D;
                        prevS = hit.S;
                        missed = 0;
                        continue;
                    }
                }
                if (++missed > 1) break;
            }
        }
        WalkDirection(-1);
        WalkDirection(+1);
        selected.Sort((p, q) => p.S.CompareTo(q.S));

        return (selected.Select(x => x.Pt).ToList(), dMid, ampSign, activeThreshold);
    }

    private static (double LineRms, double BowTowardVertex, ImagePoint CircleCenter, double CircleRadius, double CircleRms, double ArcSpanDeg)
        AnalyzeCornerEdgeCurvature(List<ImagePoint> pts, CornerWedgeFrame w)
    {
        double lineRms = 0, bowTowardV = 0, circleRms = double.PositiveInfinity, circleRad = double.NaN, arcSpan = 0;
        var circleCenter = w.Vertex;

        using (var linePoly = PrecisionContour(pts))
        {
            O.FitLineContourXld(linePoly, out var r1, out var c1, out var r2, out var c2, out _, out _, out _);
            if (double.IsFinite(r1) && double.IsFinite(c1) && double.IsFinite(r2) && double.IsFinite(c2))
            {
                var lp1 = new ImagePoint(c1, r1);
                var lp2 = new ImagePoint(c2, r2);
                var lLen = Math.Max(1e-9, Distance(lp1, lp2));
                var nx = -(lp2.Y - lp1.Y) / lLen;
                var ny = (lp2.X - lp1.X) / lLen;
                lineRms = Math.Sqrt(pts.Average(p => Math.Pow((p.X - lp1.X) * nx + (p.Y - lp1.Y) * ny, 2)));
            }
        }

        // Signed sagitta of middle third relative to chord [pts[0], pts[^1]] toward the corner vertex (-bDir)
        var chordA = pts[0];
        var chordB = pts[^1];
        var cdx = chordB.X - chordA.X;
        var cdy = chordB.Y - chordA.Y;
        var cLen = Math.Sqrt(cdx * cdx + cdy * cdy);
        if (cLen > 2.0)
        {
            var cnx = -cdy / cLen;
            var cny = cdx / cLen;
            if (cnx * (-w.BDir.X) + cny * (-w.BDir.Y) < 0) { cnx = -cnx; cny = -cny; }
            var i0 = pts.Count / 3;
            var i1 = Math.Max(i0 + 1, pts.Count - pts.Count / 3);
            double sumBow = 0;
            for (var i = i0; i < i1; i++)
                sumBow += (pts[i].X - chordA.X) * cnx + (pts[i].Y - chordA.Y) * cny;
            bowTowardV = sumBow / Math.Max(1, i1 - i0);
        }

        if (pts.Count >= 5)
        {
            using var circPoly = PrecisionContour(pts);
            O.FitCircleContourXld(circPoly, "geometric", out var cr, out var cc, out var rad, out _, out _);
            if (double.IsFinite(cr) && double.IsFinite(cc) && double.IsFinite(rad) && rad > 1.5)
            {
                circleCenter = new ImagePoint(cc, cr);
                circleRad = rad;
                circleRms = Math.Sqrt(pts.Average(p => Math.Pow(Distance(p, circleCenter) - rad, 2)));
                (_, _, arcSpan) = ComputeArcAngles(pts, circleCenter);
            }
        }

        return (lineRms, bowTowardV, circleCenter, circleRad, circleRms, arcSpan);
    }

    private static ImagePoint ProjectPointOntoLine(ImagePoint p, ImagePoint a, ImagePoint b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var len2 = dx * dx + dy * dy;
        if (len2 < 1e-12) return a;
        var t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2;
        return new ImagePoint(a.X + t * dx, a.Y + t * dy);
    }

    private static (double StartDeg, double EndDeg) SpanAnglesThroughMid(ImagePoint center, ImagePoint p1, ImagePoint p2, ImagePoint midDir)
    {
        var midDeg = Math.Atan2(-midDir.Y, midDir.X) * 180.0 / Math.PI;
        static double WrapNear(double deg, double target)
        {
            while (deg < target - 180.0) deg += 360.0;
            while (deg > target + 180.0) deg -= 360.0;
            return deg;
        }
        var a1 = WrapNear(Math.Atan2(center.Y - p1.Y, p1.X - center.X) * 180.0 / Math.PI, midDeg);
        var a2 = WrapNear(Math.Atan2(center.Y - p2.Y, p2.X - center.X) * 180.0 / Math.PI, midDeg);
        var start = Math.Min(a1, a2);
        var end = Math.Max(a1, a2);
        while (start < 0.0) { start += 360.0; end += 360.0; }
        while (start >= 360.0) { start -= 360.0; end -= 360.0; }
        return (start, end);
    }

    // =========================================================================
    // Tool 4: CornerRadius (角 R · 倒圆角半径, instrument layout spec 2-Line Guided)
    // =========================================================================
    private static void DeriveCornerRadius(QImage image, MeasurementItem item, ItemResult result,
        ItemResult a, ItemResult b, WorldConverter converter, int width, int height)
    {
        var w = BuildCornerWedge(a, b, width, height, "角 R");
        AttachCornerDiagnosticAnchor(result, a, b, w);
        var sigma = Math.Clamp(item.EdgeSigma <= 0 ? 1.0 : item.EdgeSigma, 0.5, 4.0);
        var baseThr = Math.Clamp(item.EdgeThreshold <= 0 ? 18.0 : item.EdgeThreshold, 5.0, 200.0);

        // Estimate circular fillet tangent span relative to bisector depth so wide fillets are fully scanned
        var sinHalf = Math.Max(0.12, Math.Sin(w.ThetaRad * 0.5));
        var filletSpanScale = Math.Clamp(1.35 * Math.Cos(w.ThetaRad * 0.5) / Math.Max(0.15, (1.0 / sinHalf - 1.0) * w.TanHalf), 2.2, 4.5);

        var (stageAPts, dMid, ampSign, activeThr) = ScanCornerWedgeCluster(image, w, sigma, baseThr, 1.3, filletSpanScale, width, height);
        result.EdgePoints = stageAPts;
        if (stageAPts.Count < 6)
            throw new InvalidOperationException("两直线拐角处检测到的有效圆角边缘点不足（少于 6 点），请确认两条直线形成倒圆角。");

        var geom = AnalyzeCornerEdgeCurvature(stageAPts, w);
        // F-P1-18: Relative sagitta & RMS ratio check prevents false chamfer rejection on small-R or obtuse-angle fillets
        var expectedSagitta = double.IsFinite(geom.CircleRadius) && geom.ArcSpanDeg > 2.0
            ? geom.CircleRadius * (1.0 - Math.Cos(geom.ArcSpanDeg * Math.PI / 360.0))
            : 0.0;
        var clearlyCurved = double.IsFinite(geom.CircleRadius) && geom.CircleRadius > 0
            && geom.BowTowardVertex >= Math.Max(0.12, 0.35 * expectedSagitta)
            && (geom.CircleRms < geom.LineRms * 0.72 || geom.BowTowardVertex >= 0.45);
        if (!clearlyCurved && geom.LineRms < 0.40)
            throw new InvalidOperationException("拐角边缘呈平面直线状（疑似倒角 C 面），请改用「C 面」工具测量。");
        if (!double.IsFinite(geom.CircleRadius) || geom.CircleRadius < 2.0 || geom.CircleRadius > Math.Max(w.DProbeMax * 8.0, 800.0))
            throw new InvalidOperationException("两直线拐角处未能拟合出有效倒圆角半径。");

        var finalInliers = stageAPts;
        var finalOutliers = new List<ImagePoint>();
        var imgCenter = geom.CircleCenter;
        var imgRadius = geom.CircleRadius;

        // Stage B: Precision inward-scanning radial calipers strictly inside the tangent arc (0° incidence angle!)
        if ((imgCenter.X - w.Vertex.X) * w.BDir.X + (imgCenter.Y - w.Vertex.Y) * w.BDir.Y > 0)
        {
            var (tStartDeg, tEndDeg) = SpanAnglesThroughMid(
                imgCenter,
                new ImagePoint(imgCenter.X - w.N1In.X * imgRadius, imgCenter.Y - w.N1In.Y * imgRadius),
                new ImagePoint(imgCenter.X - w.N2In.X * imgRadius, imgCenter.Y - w.N2In.Y * imgRadius),
                new ImagePoint(-w.BDir.X, -w.BDir.Y));
            var tSpan = tEndDeg - tStartDeg;
            if (tSpan is >= 18.0 and <= 170.0)
            {
                var insetDeg = Math.Min(tSpan * 0.11, 9.0);
                var calCount = Math.Clamp((int)Math.Ceiling(imgRadius * (tSpan * Math.PI / 180.0) / 1.8), 17, 45);
                var band = Math.Clamp(imgRadius * 0.25, 4.0, 14.0);
                var radialPts = new List<ImagePoint>(calCount);
                for (var i = 0; i < calCount; i++)
                {
                    var deg = tStartDeg + insetDeg + (tSpan - 2.0 * insetDeg) * i / Math.Max(1, calCount - 1);
                    var rad = deg * Math.PI / 180.0;
                    // Scan INWARD toward center so gradient polarity matches +ampSign from bisector probe
                    var outX = Math.Cos(rad);
                    var outY = -Math.Sin(rad);
                    var inX = -outX;
                    var inY = -outY;
                    var rOuter = imgRadius + band;
                    var rInner = Math.Max(2.0, imgRadius - band);
                    var startPt = new ImagePoint(imgCenter.X + rOuter * outX, imgCenter.Y + rOuter * outY);
                    var hits = ScanRayEdges(image, startPt, inX, inY, 0.0, rOuter - rInner, 1.0, sigma, activeThr, width, height);
                    ImagePoint? best = null;
                    var bestErr = double.MaxValue;
                    var stageBMargin = Math.Min(1.2, Math.Max(0.45, imgRadius * 0.08));
                    foreach (var h in hits)
                    {
                        if (h.Amp * ampSign <= 0) continue;
                        var (d1, d2) = CornerWedgeLineDistances(w, h.Pt);
                        if (d1 <= stageBMargin || d2 <= stageBMargin) continue;
                        var rErr = Math.Abs(Distance(h.Pt, imgCenter) - imgRadius);
                        if (rErr < bestErr && rErr <= band)
                        {
                            bestErr = rErr;
                            best = h.Pt;
                        }
                    }
                    if (best is { } bp) radialPts.Add(bp);
                }

                if (radialPts.Count >= 6)
                {
                    var (rInliers, rOutliers, rc, rr) = RobustFitCircleXld(radialPts, Math.Clamp(imgRadius * 0.04, 1.0, 2.5), 0, "ransac");
                    if (rInliers.Count >= 6 && double.IsFinite(rr) && rr >= 2.0 &&
                        (rc.X - w.Vertex.X) * w.BDir.X + (rc.Y - w.Vertex.Y) * w.BDir.Y > 0)
                    {
                        var rRms = Math.Sqrt(rInliers.Average(p => Math.Pow(Distance(p, rc) - rr, 2)));
                        if (rRms <= Math.Max(1.2, rr * 0.05))
                        {
                            finalInliers = rInliers;
                            finalOutliers = rOutliers;
                            imgCenter = rc;
                            imgRadius = rr;
                        }
                    }
                }
            }
        }

        if ((imgCenter.X - w.Vertex.X) * w.BDir.X + (imgCenter.Y - w.Vertex.Y) * w.BDir.Y <= 0)
            throw new InvalidOperationException("拟合圆心未落在两直线内角侧，请确认两条直线构成倒圆角。");
        var finalRms = Math.Sqrt(finalInliers.Average(p => Math.Pow(Distance(p, imgCenter) - imgRadius, 2)));
        if (finalRms > Math.Max(1.6, imgRadius * 0.07))
            throw new InvalidOperationException($"拐角圆弧拟合残差过大（RMS={finalRms:0.##} px），请确认此处为平滑倒圆角。");

        double worldRadius = imgRadius;
        var outCenter = imgCenter;
        if (converter.Unit != "px")
        {
            var worldPts = converter.Convert(finalInliers);
            using var wc = PrecisionContour(worldPts);
            O.FitCircleContourXld(wc, "geometric", out var wCy, out var wCx, out var wr, out _, out _);
            if (!double.IsFinite(wr) || wr <= 0)
                throw new InvalidOperationException("标定模式下角 R 世界坐标圆弧拟合失败。");
            worldRadius = wr;
            if (double.IsFinite(wCx) && double.IsFinite(wCy))
            {
                var back = converter.ImageFromWorld([new ImagePoint(wCx, wCy)])[0];
                if (FinitePoint(back)) outCenter = back;
            }
        }

        var t1Img = ProjectPointOntoLine(outCenter, a.Geometry[0], a.Geometry[1]);
        var t2Img = ProjectPointOntoLine(outCenter, b.Geometry[0], b.Geometry[1]);
        var (arcStartDeg, arcEndDeg) = SpanAnglesThroughMid(outCenter, t1Img, t2Img, new ImagePoint(-w.BDir.X, -w.BDir.Y));

        result.Value = worldRadius;
        result.Unit = converter.Unit;
        result.Geometry = [outCenter];
        result.Radius = imgRadius;
        result.StartAngleDegrees = arcStartDeg;
        result.EndAngleDegrees = arcEndDeg;
        result.DisplayContour = SampleArcDisplay(outCenter, imgRadius, arcStartDeg, arcEndDeg);
        result.ExtensionLines = [[t1Img, w.Vertex], [t2Img, w.Vertex]];
        result.EdgePoints = finalInliers;
        result.RejectedEdgePoints = finalOutliers;
        result.EvaluationMethod = $"角 R 双线引导拟合（跨度 {arcEndDeg - arcStartDeg:0.0}° · {finalInliers.Count} 点 · RMS {finalRms:0.##} px · FitCircleContourXld）";
        result.Message = $"R = {worldRadius:0.###} {converter.Unit}（两直线夹角 {w.ThetaRad * 180.0 / Math.PI:0.0}°）";
    }

    // =========================================================================
    // Tool 5: Chamfer (C 面 · 倒角尺寸与角度, instrument layout spec 2-Line Guided)
    // =========================================================================
    private static void DeriveChamfer(QImage image, MeasurementItem item, ItemResult result,
        ItemResult a, ItemResult b, WorldConverter converter, int width, int height)
    {
        var w = BuildCornerWedge(a, b, width, height, "C 面");
        AttachCornerDiagnosticAnchor(result, a, b, w);
        var sigma = Math.Clamp(item.EdgeSigma <= 0 ? 1.0 : item.EdgeSigma, 0.5, 4.0);
        var baseThr = Math.Clamp(item.EdgeThreshold <= 0 ? 18.0 : item.EdgeThreshold, 5.0, 200.0);

        var (bevelPts, _, _, _) = ScanCornerWedgeCluster(image, w, sigma, baseThr, 1.5, 2.4, width, height);
        result.EdgePoints = bevelPts;
        if (bevelPts.Count < 4)
            throw new InvalidOperationException("两直线拐角处检测到的倒角斜面边缘点不足（少于 4 点），请确认此处存在平面倒角。");

        // Curvature guard: cleanly reject smooth circular R fillets instead of fitting a crooked secant chord!
        var geom = AnalyzeCornerEdgeCurvature(bevelPts, w);
        if (bevelPts.Count >= 6 && double.IsFinite(geom.CircleRadius) && geom.CircleRadius >= 2.5 &&
            geom.ArcSpanDeg >= 20.0 && geom.BowTowardVertex >= 0.70 &&
            geom.CircleRms < geom.LineRms * 0.48 && geom.LineRms > 0.22)
        {
            var estWorldR = converter.Unit == "px"
                ? geom.CircleRadius
                : Distance(
                    converter.Convert([geom.CircleCenter])[0],
                    converter.Convert([new ImagePoint(geom.CircleCenter.X + geom.CircleRadius, geom.CircleCenter.Y)])[0]);
            throw new InvalidOperationException($"检测到平滑倒圆角弧段（估算 R ≈ {estWorldR:0.##} {converter.Unit}，非平面倒角），请改用「角 R」工具测量。");
        }

        // Trim 1-2 micro-transition points at ends on wide bevels to prevent corner-rounding bias
        var corePts = bevelPts.Count >= 10 ? bevelPts.GetRange(1, bevelPts.Count - 2) : bevelPts;
        var (inliers, outliers, fp1, fp2) = RobustFitLineXld(corePts, 1.4, 0, "ransac");
        if (inliers.Count < 3 || Distance(fp1, fp2) < 1.5)
            throw new InvalidOperationException("倒角斜面直线拟合失败，请确认拐角为平直倒角。");

        // Compute exact intersections in calibrated world coordinates
        var laW = converter.Convert(a.Geometry);
        var lbW = converter.Convert(b.Geometry);
        var bevW = converter.Convert([fp1, fp2]);
        var vW = LineIntersection(laW, lbW);
        var i1W = LineIntersection(laW, bevW);
        var i2W = LineIntersection(lbW, bevW);

        var leg1 = Distance(vW, i1W);
        var leg2 = Distance(vW, i2W);
        var bevelLen = Distance(i1W, i2W);
        if (!double.IsFinite(leg1) || !double.IsFinite(leg2) || !double.IsFinite(bevelLen) ||
            leg1 <= 1e-9 || leg2 <= 1e-9 || bevelLen <= 1e-9)
            throw new InvalidOperationException("倒角斜面与两条基准直线的交点几何异常。");

        var backPts = converter.ImageFromWorld([i1W, i2W, vW]);
        var i1Img = backPts[0];
        var i2Img = backPts[1];
        var vImg = backPts[2];
        var leg1Px = Distance(vImg, i1Img);
        var leg2Px = Distance(vImg, i2Img);
        var bevelLenPx = Distance(i1Img, i2Img);
        var ray1Dot = (i1Img.X - vImg.X) * w.U1.X + (i1Img.Y - vImg.Y) * w.U1.Y;
        var ray2Dot = (i2Img.X - vImg.X) * w.U2.X + (i2Img.Y - vImg.Y) * w.U2.Y;
        if (!FinitePoint(i1Img) || !FinitePoint(i2Img) || !FinitePoint(vImg) ||
            leg1Px < 1.5 || leg2Px < 1.5 || bevelLenPx < 1.5 || ray1Dot <= 0 || ray2Dot <= 0)
            throw new InvalidOperationException("倒角斜面与两条基准直线的交点几何异常。");

        var cSize = (leg1 + leg2) * 0.5;
        var bevelAngle = LineAngleDeg(vW, i1W, i1W, i2W);
        var midImg = new ImagePoint((i1Img.X + i2Img.X) * 0.5, (i1Img.Y + i2Img.Y) * 0.5);

        var mode = string.IsNullOrEmpty(item.ValueMode) ? "c-size" : item.ValueMode;
        result.Geometry = [i1Img, i2Img];
        result.DisplayContour = [i1Img, midImg, i2Img];
        result.ExtensionLines = [[i1Img, vImg], [i2Img, vImg]];
        result.SampleGeometry = [];
        result.EdgePoints = inliers;
        result.RejectedEdgePoints = outliers;
        result.Unit = mode == "angle" ? "°" : converter.Unit;
        result.Value = mode switch { "length" => bevelLen, "angle" => bevelAngle, _ => cSize };
        result.EvaluationMethod = $"C 面双线引导拟合（C={cSize:0.###} · 斜边={bevelLen:0.###} · 角度={bevelAngle:0.0}° · {inliers.Count} 点）";
        result.Message = $"两直角边截距 {leg1:0.###} / {leg2:0.###} {converter.Unit}";
    }

    // =========================================================================
    // Tool 6: Slot (槽孔 · 长/宽/端R/圆心距, instrument layout spec 2-Line Guided)
    // =========================================================================
    private static void DeriveSlot(QImage image, MeasurementItem item, ItemResult result,
        ItemResult a, ItemResult b, WorldConverter converter, int width, int height)
    {
        if (!MeasurementCatalog.IsLineKind(a.Kind) || a.Geometry.Count != 2 ||
            !MeasurementCatalog.IsLineKind(b.Kind) || b.Geometry.Count != 2)
            throw new InvalidOperationException("槽孔测量需要引用槽孔两侧的两条平行直线要素。");

        static ImagePoint UnitDir(ImagePoint p0, ImagePoint p1)
        {
            var dx = p1.X - p0.X; var dy = p1.Y - p0.Y;
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-6) throw new InvalidOperationException("引用直线退化，无法建立槽孔坐标系。");
            return new ImagePoint(dx / len, dy / len);
        }

        var uA = UnitDir(a.Geometry[0], a.Geometry[1]);
        var uB = UnitDir(b.Geometry[0], b.Geometry[1]);
        if (uA.X * uB.X + uA.Y * uB.Y < 0) uB = new ImagePoint(-uB.X, -uB.Y);
        var cosPar = Math.Clamp(uA.X * uB.X + uA.Y * uB.Y, -1.0, 1.0);
        if (cosPar < 0.96)
            throw new InvalidOperationException($"两条引用直线夹角为 {Math.Acos(cosPar) * 180.0 / Math.PI:0.1}°，不够平行，请选择槽孔两侧的平行直边。");

        var tx = uA.X + uB.X; var ty = uA.Y + uB.Y;
        var tLen = Math.Max(1e-9, Math.Sqrt(tx * tx + ty * ty));
        var tDir = new ImagePoint(tx / tLen, ty / tLen);
        var nDir = new ImagePoint(-tDir.Y, tDir.X);

        var mPt = new ImagePoint(
            (a.Geometry[0].X + a.Geometry[1].X + b.Geometry[0].X + b.Geometry[1].X) * 0.25,
            (a.Geometry[0].Y + a.Geometry[1].Y + b.Geometry[0].Y + b.Geometry[1].Y) * 0.25);
        var sA = 0.5 * (((a.Geometry[0].X - mPt.X) * nDir.X + (a.Geometry[0].Y - mPt.Y) * nDir.Y)
                      + ((a.Geometry[1].X - mPt.X) * nDir.X + (a.Geometry[1].Y - mPt.Y) * nDir.Y));
        var sB = 0.5 * (((b.Geometry[0].X - mPt.X) * nDir.X + (b.Geometry[0].Y - mPt.Y) * nDir.Y)
                      + ((b.Geometry[1].X - mPt.X) * nDir.X + (b.Geometry[1].Y - mPt.Y) * nDir.Y));
        var wImg = Math.Abs(sA - sB);
        if (wImg < 4.0)
            throw new InvalidOperationException("两条平行直线间距过小（不足 4 px），无法构成有效槽孔。");

        var rNom = wImg * 0.5;
        var cMid = new ImagePoint(mPt.X + 0.5 * (sA + sB) * nDir.X, mPt.Y + 0.5 * (sA + sB) * nDir.Y);
        var allT = new[]
        {
            (a.Geometry[0].X - cMid.X) * tDir.X + (a.Geometry[0].Y - cMid.Y) * tDir.Y,
            (a.Geometry[1].X - cMid.X) * tDir.X + (a.Geometry[1].Y - cMid.Y) * tDir.Y,
            (b.Geometry[0].X - cMid.X) * tDir.X + (b.Geometry[0].Y - cMid.Y) * tDir.Y,
            (b.Geometry[1].X - cMid.X) * tDir.X + (b.Geometry[1].Y - cMid.Y) * tDir.Y
        };
        var halfLineSpan = Math.Max(Math.Abs(allT.Min()), Math.Abs(allT.Max()));
        var maxRayDist = Math.Min(Math.Sqrt((double)width * width + (double)height * height), halfLineSpan + Math.Max(rNom * 6.0, 260.0));

        var sigma = Math.Clamp(item.EdgeSigma <= 0 ? 1.0 : item.EdgeSigma, 0.5, 4.0);
        var baseThr = Math.Clamp(item.EdgeThreshold <= 0 ? 18.0 : item.EdgeThreshold, 5.0, 200.0);

        (ImagePoint Center, double Radius, List<ImagePoint> Inliers, List<ImagePoint> Outliers) FitSlotEnd(ImagePoint endDir, string endLabel)
        {
            double activeThr = baseThr;
            var apexHits = new List<(double D, double Amp)>();
            for (var attempt = 0; attempt < 2 && apexHits.Count == 0; attempt++)
            {
                var thr = attempt == 0 ? baseThr : Math.Max(6.0, baseThr * 0.5);
                activeThr = thr;
                foreach (var off in new[] { -rNom * 0.14, 0.0, rNom * 0.14 })
                {
                    var orig = new ImagePoint(cMid.X + off * nDir.X, cMid.Y + off * nDir.Y);
                    var hits = ScanRayEdges(image, orig, endDir.X, endDir.Y, 0.0, maxRayDist, Math.Clamp(rNom * 0.12, 1.0, 3.5), sigma, thr, width, height);
                    var first = hits.FirstOrDefault(h => h.D > 2.0);
                    if (first.D > 2.0) apexHits.Add((first.D, first.Amp));
                }
            }
            if (apexHits.Count == 0)
                throw new InvalidOperationException($"沿槽孔轴线未能检测到{endLabel}半圆端面，请确认两条平行直线位于同一闭合槽孔两侧。");

            apexHits.Sort((p, q) => p.D.CompareTo(q.D));
            var dApex = apexHits[apexHits.Count / 2].D;
            var ampSign = apexHits.OrderBy(h => h.Amp).ElementAt(apexHits.Count / 2).Amp >= 0 ? 1.0 : -1.0;

            var c0 = new ImagePoint(cMid.X + (dApex - rNom) * endDir.X, cMid.Y + (dApex - rNom) * endDir.Y);
            var endAngRad = Math.Atan2(-endDir.Y, endDir.X);
            var searchBand = Math.Clamp(rNom * 0.35, 6.0, 24.0);
            const int calCount = 25;
            var pts = new List<ImagePoint>(calCount);
            for (var i = 0; i < calCount; i++)
            {
                var relDeg = -76.0 + 152.0 * i / (calCount - 1);
                var ang = endAngRad + relDeg * Math.PI / 180.0;
                var rx = Math.Cos(ang);
                var ry = -Math.Sin(ang);
                var rStart = Math.Max(2.0, rNom - searchBand);
                var rEnd = rNom + searchBand;
                var hits = ScanRayEdges(image, c0, rx, ry, rStart, rEnd, Math.Clamp(rNom * 0.08, 0.9, 2.2), sigma, activeThr, width, height);
                ImagePoint? best = null;
                var bestErr = double.MaxValue;
                foreach (var h in hits)
                {
                    if (h.Amp * ampSign <= 0) continue;
                    var err = Math.Abs(h.D - rNom);
                    if (err < bestErr)
                    {
                        bestErr = err;
                        best = h.Pt;
                    }
                }
                if (best is { } bp) pts.Add(bp);
            }

            if (pts.Count < 6)
                throw new InvalidOperationException($"槽孔{endLabel}半圆有效边缘点不足（{pts.Count} 点）。");

            var (inliers, outliers, cFit, rFit) = RobustFitCircleXld(pts, Math.Clamp(rNom * 0.06, 1.2, 3.0), 0, "ransac");
            if (inliers.Count < 5 || !double.IsFinite(rFit) || rFit < rNom * 0.60 || rFit > rNom * 1.45)
                throw new InvalidOperationException($"槽孔{endLabel}端圆弧拟合异常（R={rFit:0.##} px，理论半宽 {rNom:0.##} px）。");
            return (cFit, rFit, inliers, outliers);
        }

        var (cHi, rHi, inHi, outHi) = FitSlotEnd(tDir, "正端");
        var (cLo, rLo, inLo, outLo) = FitSlotEnd(new ImagePoint(-tDir.X, -tDir.Y), "负端");

        // Exact world-space metrics
        var laW = converter.Convert(a.Geometry);
        var lbW = converter.Convert(b.Geometry);
        static double PointToLineDist(ImagePoint p, ImagePoint l0, ImagePoint l1)
        {
            var dx = l1.X - l0.X; var dy = l1.Y - l0.Y;
            var l = Math.Max(1e-9, Math.Sqrt(dx * dx + dy * dy));
            return Math.Abs((p.X - l0.X) * (-dy / l) + (p.Y - l0.Y) * (dx / l));
        }
        var midAW = new ImagePoint((laW[0].X + laW[1].X) * 0.5, (laW[0].Y + laW[1].Y) * 0.5);
        var midBW = new ImagePoint((lbW[0].X + lbW[1].X) * 0.5, (lbW[0].Y + lbW[1].Y) * 0.5);
        var slotWidth = 0.5 * (PointToLineDist(midAW, lbW[0], lbW[1]) + PointToLineDist(midBW, laW[0], laW[1]));

        ImagePoint cLoW, cHiW;
        double rLoW, rHiW;
        if (converter.Unit == "px")
        {
            cLoW = cLo; cHiW = cHi; rLoW = rLo; rHiW = rHi;
        }
        else
        {
            var wLoPts = converter.Convert(inLo);
            var wHiPts = converter.Convert(inHi);
            using var cl = PrecisionContour(wLoPts);
            using var ch = PrecisionContour(wHiPts);
            O.FitCircleContourXld(cl, "geometric", out var loCy, out var loCx, out rLoW, out _, out _);
            O.FitCircleContourXld(ch, "geometric", out var hiCy, out var hiCx, out rHiW, out _, out _);
            if (!double.IsFinite(rLoW) || !double.IsFinite(rHiW) || rLoW <= 0 || rHiW <= 0)
                throw new InvalidOperationException("标定模式下槽孔两端圆弧世界坐标拟合失败。");
            cLoW = new ImagePoint(loCx, loCy);
            cHiW = new ImagePoint(hiCx, hiCy);
        }

        var centerDist = Distance(cLoW, cHiW);
        var endRWorld = (rLoW + rHiW) * 0.5;
        var slotLength = centerDist + rLoW + rHiW;

        // F-P2-11: Back-project calibrated world arc centers into Geometry so downstream Distance/Position referencing the slot remain unbiased
        var outCenters = converter.Unit == "px" ? new List<ImagePoint> { cLo, cHi } : converter.ImageFromWorld([cLoW, cHiW]);
        var centerImgLo = outCenters[0];
        var centerImgHi = outCenters[1];

        var axisAngDeg = Math.Atan2(-(centerImgHi.Y - centerImgLo.Y), centerImgHi.X - centerImgLo.X) * 180.0 / Math.PI;
        var arcHi = SampleArcDisplay(centerImgHi, rHi, axisAngDeg - 90.0, axisAngDeg + 90.0);
        var arcLo = SampleArcDisplay(centerImgLo, rLo, axisAngDeg + 90.0, axisAngDeg + 270.0);
        var stadiumContour = new List<ImagePoint>(arcHi.Count + arcLo.Count + 1);
        stadiumContour.AddRange(arcHi);
        stadiumContour.AddRange(arcLo);
        stadiumContour.Add(arcHi[0]);

        var allEdges = new List<ImagePoint>(inLo.Count + inHi.Count);
        allEdges.AddRange(inLo);
        allEdges.AddRange(inHi);
        var allRejected = new List<ImagePoint>(outLo.Count + outHi.Count);
        allRejected.AddRange(outLo);
        allRejected.AddRange(outHi);

        var mode = string.IsNullOrEmpty(item.ValueMode) ? "length" : item.ValueMode;
        result.Value = mode switch
        {
            "width" => slotWidth,
            "center-distance" => centerDist,
            "radius" => endRWorld,
            _ => slotLength
        };
        result.Unit = converter.Unit;
        result.Geometry = [centerImgLo, centerImgHi];
        result.Radius = (rLo + rHi) * 0.5;
        result.DisplayContour = stadiumContour;
        result.SampleGeometry = [[centerImgLo, centerImgHi]];
        result.EdgePoints = allEdges;
        result.RejectedEdgePoints = allRejected;
        var modeName = mode switch { "width" => "槽宽 W", "center-distance" => "圆心距 C", "radius" => "端圆弧 R", _ => "槽总长 L" };
        result.EvaluationMethod = $"槽孔双线引导解析（{modeName} · 两端圆弧 {allEdges.Count} 点 · FitCircleContourXld）";
        result.Message = $"总长 {slotLength:0.###} · 槽宽 {slotWidth:0.###} · 心距 {centerDist:0.###} · 端R {endRWorld:0.###} {converter.Unit}";
    }

    // =========================================================================
    // Tool 7: AreaPerimeter (面积 / 周长, instrument layout spec)
    // =========================================================================
    private static void MeasureAreaPerimeter(QImage image, MeasurementItem item, ItemResult result,
        Func<double, double, ImagePoint> transform, WorldConverter converter, int width, int height)
    {
        var masks = BuildTransformedMasks(item, transform);
        var contours = ExtractSubpixelContoursInRect(image, item, transform, width, height, masks, out _, out var maskedOut);
        var pts = MergeDominantClosedContour(contours);
        if (pts.Count < 8)
            throw new InvalidOperationException("区域内未检测到闭合轮廓，请完整框选待测孔/工件轮廓。");

        var worldPts = converter.Convert(pts);
        double area2 = 0, perim = 0, cxNum = 0, cyNum = 0;
        for (var i = 0; i < worldPts.Count; i++)
        {
            var a = worldPts[i];
            var b = worldPts[(i + 1) % worldPts.Count];
            var cross = a.X * b.Y - b.X * a.Y;
            area2 += cross;
            cxNum += (a.X + b.X) * cross;
            cyNum += (a.Y + b.Y) * cross;
            perim += Distance(a, b);
        }
        var area = Math.Abs(area2) * 0.5;
        if (!double.IsFinite(area) || !double.IsFinite(perim) || area <= 1e-6)
            throw new InvalidOperationException("闭合轮廓面积无效。");

        // F-P1-19: Exact Shoelace area centroid (invariant to vertex density), projected back to image space
        var centroidW = Math.Abs(area2) > 1e-12
            ? new ImagePoint(cxNum / (3.0 * area2), cyNum / (3.0 * area2))
            : new ImagePoint(worldPts.Average(p => p.X), worldPts.Average(p => p.Y));
        var centroidImg = converter.ImageFromWorld([centroidW])[0];
        var isPerim = item.ValueMode == "perimeter";
        result.Value = isPerim ? perim : area;
        result.Unit = isPerim ? converter.Unit : converter.Unit + "²";
        result.Geometry = [centroidImg];
        result.DisplayContour = [.. pts, pts[0]];
        result.EdgePoints = DownsamplePoints(pts, 180);
        result.RejectedEdgePoints = DownsamplePoints(maskedOut, 80);
        result.EvaluationMethod = isPerim ? $"亚像素闭合轮廓周长（{pts.Count} 点）" : $"亚像素闭合轮廓面积（Shoelace · {pts.Count} 点）";
        result.Message = $"面积 {area:0.###} {converter.Unit}² · 周长 {perim:0.###} {converter.Unit}";
    }

    // =========================================================================
    // Geometry Utility Helpers for Advanced 2D Tools
    // =========================================================================
    private static List<ImagePoint> MergeDominantClosedContour(List<List<ImagePoint>> contours)
    {
        if (contours.Count == 0) return [];
        // F-P1-19: Stitch all fragmented open chains FIRST, enforce true closure (reject open L-shapes),
        // then pick the dominant closed loop by enclosed area (preventing tiny closed dust specks from beating a segmented workpiece).
        var pool = contours.Where(c => c.Count >= 3).Select(c => new List<ImagePoint>(c)).ToList();
        if (pool.Count == 0) return [];

        static double ContourAbsArea(List<ImagePoint> pts)
        {
            double area2 = 0;
            for (var i = 0; i < pts.Count; i++)
            {
                var a = pts[i];
                var b = pts[(i + 1) % pts.Count];
                area2 += a.X * b.Y - b.X * a.Y;
            }
            return Math.Abs(area2) * 0.5;
        }

        static bool IsTrulyClosed(List<ImagePoint> pts)
        {
            if (pts.Count < 8) return false;
            var perim = ContourPerimeter(pts);
            if (perim < 8.0) return false;
            var maxGap = Math.Clamp(perim * 0.06, 8.0, 24.0);
            return Distance(pts[0], pts[^1]) <= maxGap;
        }

        var closedChains = new List<List<ImagePoint>>();
        var openPool = new List<List<ImagePoint>>();
        foreach (var c in pool)
        {
            if (IsTrulyClosed(c)) closedChains.Add(c);
            else openPool.Add(c);
        }

        // Stitch remaining open chains greedily from largest fragments
        openPool = openPool.OrderByDescending(ContourPerimeter).ToList();
        while (openPool.Count > 0)
        {
            var chain = openPool[0];
            openPool.RemoveAt(0);
            var grew = true;
            while (grew && openPool.Count > 0)
            {
                grew = false;
                var head = chain[0];
                var tail = chain[^1];
                var bestIdx = -1; var bestDist = 18.0; var attachToHead = false; var reverse = false;
                for (var i = 0; i < openPool.Count; i++)
                {
                    var c = openPool[i];
                    var dTailStart = Distance(tail, c[0]);
                    var dTailEnd = Distance(tail, c[^1]);
                    var dHeadEnd = Distance(head, c[^1]);
                    var dHeadStart = Distance(head, c[0]);
                    if (dTailStart < bestDist) { bestDist = dTailStart; bestIdx = i; attachToHead = false; reverse = false; }
                    if (dTailEnd < bestDist) { bestDist = dTailEnd; bestIdx = i; attachToHead = false; reverse = true; }
                    if (dHeadEnd < bestDist) { bestDist = dHeadEnd; bestIdx = i; attachToHead = true; reverse = false; }
                    if (dHeadStart < bestDist) { bestDist = dHeadStart; bestIdx = i; attachToHead = true; reverse = true; }
                }
                if (bestIdx >= 0)
                {
                    var next = openPool[bestIdx];
                    if (reverse) next.Reverse();
                    if (attachToHead) chain.InsertRange(0, next);
                    else chain.AddRange(next);
                    openPool.RemoveAt(bestIdx);
                    grew = true;
                }
            }
            if (IsTrulyClosed(chain))
                closedChains.Add(chain);
        }

        if (closedChains.Count == 0) return [];
        return closedChains
            .OrderByDescending(ContourAbsArea)
            .ThenByDescending(ContourPerimeter)
            .First();
    }

    private static double ContourPerimeter(List<ImagePoint> pts)
    {
        double len = 0;
        for (var i = 1; i < pts.Count; i++) len += Distance(pts[i - 1], pts[i]);
        return len;
    }

    private static (double StartDeg, double EndDeg, double SpanDeg) ComputeArcAngles(List<ImagePoint> pts, ImagePoint center)
    {
        var angles = pts.Select(p =>
        {
            var a = Math.Atan2(center.Y - p.Y, p.X - center.X) * 180.0 / Math.PI;
            return a < 0 ? a + 360.0 : a;
        }).OrderBy(a => a).ToList();
        var maxGap = -1.0; var gapIdx = 0;
        for (var i = 0; i < angles.Count; i++)
        {
            var next = i + 1 < angles.Count ? angles[i + 1] : angles[0] + 360.0;
            var gap = next - angles[i];
            if (gap > maxGap) { maxGap = gap; gapIdx = i; }
        }
        var start = angles[(gapIdx + 1) % angles.Count];
        var span = Math.Clamp(360.0 - maxGap, 0, 360);
        return (start, start + span, span);
    }

    private static List<ImagePoint> SampleArcDisplay(ImagePoint center, double radius, double startDeg, double endDeg)
    {
        var steps = Math.Max(16, (int)Math.Ceiling(Math.Abs(endDeg - startDeg) / 4.0));
        var pts = new List<ImagePoint>(steps + 1);
        for (var i = 0; i <= steps; i++)
        {
            var ang = (startDeg + (endDeg - startDeg) * i / steps) * Math.PI / 180.0;
            pts.Add(new ImagePoint(center.X + radius * Math.Cos(ang), center.Y - radius * Math.Sin(ang)));
        }
        return pts;
    }

    private static double LineAngleDeg(ImagePoint a1, ImagePoint a2, ImagePoint b1, ImagePoint b2)
    {
        var ux = a2.X - a1.X; var uy = a2.Y - a1.Y;
        var vx = b2.X - b1.X; var vy = b2.Y - b1.Y;
        var norm = Math.Sqrt((ux * ux + uy * uy) * (vx * vx + vy * vy));
        if (norm < 1e-12) return 0;
        return Math.Acos(Math.Clamp(Math.Abs((ux * vx + uy * vy) / norm), 0, 1)) * 180.0 / Math.PI;
    }

    private static List<ImagePoint> DownsamplePoints(List<ImagePoint> pts, int maxCount)
    {
        if (pts.Count <= maxCount) return pts;
        var step = (double)pts.Count / maxCount;
        var list = new List<ImagePoint>(maxCount);
        for (var i = 0; i < maxCount; i++) list.Add(pts[(int)(i * step)]);
        return list;
    }
}
