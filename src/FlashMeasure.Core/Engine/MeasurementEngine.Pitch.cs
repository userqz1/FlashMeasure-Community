using QiVision;
using O = QiVision.QOperatorSet;

namespace FlashMeasure.Core;

public sealed partial class MeasurementEngine
{
    private sealed record PitchEdge(ImagePoint Point, double Amplitude, double Position);
    private sealed record PitchPair(ImagePoint First, ImagePoint Second, double Strength, double Position, double FirstPos, double SecondPos);

    private static void MeasureLinearPitch(QImage image, MeasurementItem item, ItemResult result, WorldConverter converter,
        ImagePoint a, ImagePoint b, double tx, double ty, int width, int height)
    {
        // An empty pattern retains the 0.4 contract and its minimum of three
        // same-polarity edges. Explicit patterns follow the manual's scan modes.
        var legacy = string.IsNullOrEmpty(item.PitchPattern);
        var pattern = legacy ? item.EdgeTransition : item.PitchPattern;
        if (legacy && pattern is not ("positive" or "negative"))
            throw new ArgumentException("旧版直线节距须选择暗到明或明到暗的一种极性；全边缘及宽度图样请在完整工具参数中明确选择。");
        if (pattern is not ("all" or "positive" or "negative" or "black-width" or "white-width" or "black-center" or "white-center"))
            throw new ArgumentException("不支持的直线节距图样。");
        if (!double.IsFinite(item.MinimumFeatureSpacing) || item.MinimumFeatureSpacing < .25 || item.MinimumFeatureSpacing > 200)
            throw new ArgumentException("同极性最小边缘间隔须为0.25～200 px。");
        var center = new ImagePoint((a.X + b.X) / 2, (a.Y + b.Y) / 2); var halfLength = Distance(a, b) / 2;
        if (!ProfileRectangleFits(center, tx, ty, halfLength, item.Roi.SearchWidth, width, height))
            throw new ArgumentException("节距扫描区域超出图像，已停止测量以避免边界伪边缘。");
        O.GenMeasureRectangle2(center.Y, center.X, Math.Atan2(-ty, tx), halfLength, item.Roi.SearchWidth, width, height, "bilinear", out var handle);
        using (handle)
        {
            var isAngle = item.PitchMeasureType == "angle";
            static double SegmentTiltDeg(ImagePoint p0, ImagePoint p1) =>
                NormalizeSignedDegrees(Math.Atan2(p1.Y - p0.Y, p1.X - p0.X) * 180.0 / Math.PI);

            // F-P1-23: In angle mode, sample 5 parallel sub-stripes across the ROI lateral width around each edge
            // to measure the true 2D local flank orientation (instead of returning the constant ROI centerline angle).
            var wScan = converter.Convert([a, b]);
            var wScanDx = wScan[1].X - wScan[0].X;
            var wScanDy = wScan[1].Y - wScan[0].Y;
            var nxImg = -ty;
            var nyImg = tx;
            double? MeasureLocalEdgeNormalAngleDeg(ImagePoint edgeCenter, string edgeTransition)
            {
                var sw = item.Roi.SearchWidth;
                if (sw < 3.0) return null;
                var localHalfLen = Math.Clamp(Math.Max(item.MinimumFeatureSpacing * 1.5, sw * 0.9), 6.0, 28.0);
                var stripeHalfW = Math.Clamp(sw * 0.14, 0.8, 3.0);
                var offsets = new[] { -0.60, -0.30, 0.0, 0.30, 0.60 };
                var flankPts = new List<ImagePoint>(offsets.Length);
                var phiStripe = Math.Atan2(-ty, tx);
                foreach (var frac in offsets)
                {
                    var off = frac * sw;
                    var sc = new ImagePoint(edgeCenter.X + off * nxImg, edgeCenter.Y + off * nyImg);
                    if (!ProfileRectangleFits(sc, tx, ty, localHalfLen, stripeHalfW, width, height)) continue;
                    O.GenMeasureRectangle2(sc.Y, sc.X, phiStripe, localHalfLen, stripeHalfW, width, height, "bilinear", out var sh);
                    using (sh)
                    {
                        O.MeasurePos(image, sh, item.ProfileSigma, item.EdgeThreshold, edgeTransition, "all",
                            out var sr, out var sCols, out var sAmps, out var sDists);
                        using (sr) using (sCols) using (sAmps) using (sDists)
                        {
                            ImagePoint? best = null;
                            var bestProj = double.PositiveInfinity;
                            for (var k = 0; k < sr.Count; k++)
                            {
                                var pt = new ImagePoint(sCols.GetDouble(k), sr.GetDouble(k));
                                if (!FinitePoint(pt)) continue;
                                var proj = Math.Abs((pt.X - sc.X) * tx + (pt.Y - sc.Y) * ty);
                                if (proj < bestProj) { bestProj = proj; best = pt; }
                            }
                            if (best is ImagePoint hit) flankPts.Add(hit);
                        }
                    }
                }
                if (flankPts.Count < 3) return null;
                var flankW = converter.Convert(flankPts);
                if (!FitLineWithTangentSpan(flankW, null, out var fp1, out var fp2)) return null;
                var fdx = fp2.X - fp1.X; var fdy = fp2.Y - fp1.Y;
                var fLen = Math.Sqrt(fdx * fdx + fdy * fdy);
                if (!double.IsFinite(fLen) || fLen < 1e-9) return null;
                // Flank normal oriented positively along the ROI world scan direction
                double fnx = -fdy / fLen, fny = fdx / fLen;
                if (fnx * wScanDx + fny * wScanDy < 0) { fnx = -fnx; fny = -fny; }
                return NormalizeSignedDegrees(Math.Atan2(fny, fnx) * 180.0 / Math.PI);
            }

            List<List<ImagePoint>> sampleGeometry;
            List<double> values;
            List<ImagePoint> support;
            var pairMode = pattern is "black-width" or "white-width" or "black-center" or "white-center";
            if (pairMode)
            {
                var transition = pattern.StartsWith("black", StringComparison.Ordinal) ? "negative" : "positive";
                var secondTransition = transition == "negative" ? "positive" : "negative";
                O.MeasurePairs(image, handle, item.ProfileSigma, item.EdgeThreshold, transition, "all",
                    out var r1, out var c1, out var amp1, out var r2, out var c2, out var amp2, out var intra, out var inter);
                using (r1) using (c1) using (amp1) using (r2) using (c2) using (amp2) using (intra) using (inter)
                {
                    if (r1.Count != c1.Count || r1.Count != r2.Count || r1.Count != c2.Count || r1.Count != amp1.Count || r1.Count != amp2.Count)
                        throw new InvalidDataException("SDK节距成对边缘输出数量不一致。");
                    var raw = new List<PitchPair>();
                    for (var i = 0; i < r1.Count; i++)
                    {
                        var first = new ImagePoint(c1.GetDouble(i), r1.GetDouble(i)); var second = new ImagePoint(c2.GetDouble(i), r2.GetDouble(i));
                        var strength = Math.Abs(amp1.GetDouble(i)) + Math.Abs(amp2.GetDouble(i));
                        if (!FinitePoint(first) || !FinitePoint(second) || !double.IsFinite(strength) || Distance(first, second) < .25) continue;
                        var p1 = (first.X - a.X) * tx + (first.Y - a.Y) * ty;
                        var p2 = (second.X - a.X) * tx + (second.Y - a.Y) * ty;
                        raw.Add(new(first, second, strength, (p1 + p2) / 2, p1, p2));
                    }
                    var pairs = DeduplicatePitchPairs(raw, item.MinimumFeatureSpacing);
                    var centers = pattern is "black-center" or "white-center";
                    var required = centers ? 2 : 1;
                    if (pairs.Count < required) throw new InvalidOperationException($"{PitchPatternLabel(pattern)}只有{pairs.Count}组完整边缘对，至少需要{required}组。请检查ROI、阈值和图样。");
                    if (centers)
                    {
                        var worldCenters = pairs.Select(pair =>
                        {
                            var endpoints = converter.Convert([pair.First, pair.Second]);
                            return new ImagePoint((endpoints[0].X + endpoints[1].X) / 2, (endpoints[0].Y + endpoints[1].Y) / 2);
                        }).ToList();
                        support = converter.ImageFromWorld(worldCenters);
                        values = Enumerable.Range(0, worldCenters.Count - 1)
                            .Select(i =>
                            {
                                if (!isAngle) return Distance(worldCenters[i], worldCenters[i + 1]);
                                var a1 = MeasureLocalEdgeNormalAngleDeg(pairs[i].First, transition);
                                var a2 = MeasureLocalEdgeNormalAngleDeg(pairs[i].Second, secondTransition);
                                if (a1 is double d1 && a2 is double d2)
                                    return NormalizeSignedDegrees(d1 + 0.5 * NormalizeSignedDegrees(d2 - d1));
                                return a1 ?? a2 ?? SegmentTiltDeg(worldCenters[i], worldCenters[i + 1]);
                            })
                            .ToList();
                        sampleGeometry = Enumerable.Range(0, support.Count - 1).Select(i => new List<ImagePoint> { support[i], support[i + 1] }).ToList();
                    }
                    else
                    {
                        support = pairs.SelectMany(pair => new[] { pair.First, pair.Second }).ToList();
                        values = pairs.Select(pair =>
                        {
                            var world = converter.Convert([pair.First, pair.Second]);
                            if (!isAngle) return Distance(world[0], world[1]);
                            var a1 = MeasureLocalEdgeNormalAngleDeg(pair.First, transition);
                            var a2 = MeasureLocalEdgeNormalAngleDeg(pair.Second, secondTransition);
                            if (a1 is double d1 && a2 is double d2)
                                return NormalizeSignedDegrees(d1 + 0.5 * NormalizeSignedDegrees(d2 - d1));
                            return a1 ?? a2 ?? SegmentTiltDeg(world[0], world[1]);
                        }).ToList();
                        sampleGeometry = pairs.Select(pair => new List<ImagePoint> { pair.First, pair.Second }).ToList();
                    }
                }
            }
            else
            {
                O.MeasurePos(image, handle, item.ProfileSigma, item.EdgeThreshold, pattern, "all", out var rows, out var columns, out var amplitudes, out var distances);
                using (rows) using (columns) using (amplitudes) using (distances)
                {
                    if (rows.Count != columns.Count || rows.Count != amplitudes.Count) throw new InvalidDataException("SDK节距边缘输出数量不一致。");
                    var raw = Enumerable.Range(0, rows.Count).Select(i => new PitchEdge(new(columns.GetDouble(i), rows.GetDouble(i)), amplitudes.GetDouble(i),
                        (columns.GetDouble(i) - a.X) * tx + (rows.GetDouble(i) - a.Y) * ty)).Where(edge => FinitePoint(edge.Point) && double.IsFinite(edge.Amplitude) && edge.Amplitude != 0).ToList();
                    var accepted = raw.GroupBy(edge => Math.Sign(edge.Amplitude)).SelectMany(group => DeduplicatePitchEdges(group.ToList(), item.MinimumFeatureSpacing)).OrderBy(edge => edge.Position).ToList();
                    var required = legacy ? 3 : 2;
                    if (accepted.Count < required) throw new InvalidOperationException($"{PitchPatternLabel(pattern)}有效边缘只有{accepted.Count}个，至少需要{required}个。请检查ROI、最小间隔和阈值。");
                    support = accepted.Select(edge => edge.Point).ToList(); var world = converter.Convert(support);
                    values = Enumerable.Range(0, world.Count - 1)
                        .Select(i =>
                        {
                            if (!isAngle) return Distance(world[i], world[i + 1]);
                            var edgeTr = accepted[i].Amplitude >= 0 ? "positive" : "negative";
                            return MeasureLocalEdgeNormalAngleDeg(accepted[i].Point, edgeTr) ?? SegmentTiltDeg(world[i], world[i + 1]);
                        })
                        .ToList();
                    sampleGeometry = Enumerable.Range(0, support.Count - 1).Select(i => new List<ImagePoint> { support[i], support[i + 1] }).ToList();
                }
            }
            if (isAngle && values.Count > 1)
            {
                var anchor = values[0];
                for (var i = 1; i < values.Count; i++)
                    values[i] = anchor + NormalizeSignedDegrees(values[i] - anchor);
            }
            FinalizePitchResult(item, result, converter, pattern, false, values, sampleGeometry, support,
                [sampleGeometry[0][0], sampleGeometry[^1][^1]], 0, 0, 0);
        }
    }

    /// <summary>instrument layout spec Circular Pitch via QiVision GenMeasureArc + MeasurePos / MeasurePairs.</summary>
    private static void MeasureCircularPitch(QImage image, MeasurementItem item, ItemResult result,
        Func<double, double, ImagePoint> transform, WorldConverter converter, int width, int height)
    {
        var roi = item.Roi;
        var pattern = string.IsNullOrEmpty(item.PitchPattern) ? item.EdgeTransition : item.PitchPattern;
        if (pattern is not ("all" or "positive" or "negative" or "black-width" or "white-width" or "black-center" or "white-center"))
            throw new ArgumentException("不支持的圆周节距图样。");
        if (!double.IsFinite(item.MinimumFeatureSpacing) || item.MinimumFeatureSpacing < .25 || item.MinimumFeatureSpacing > 200)
            throw new ArgumentException("同极性最小边缘间隔须为0.25～200 px。");
        if (!double.IsFinite(roi.Radius) || roi.Radius < 6)
            throw new ArgumentException("圆周节距扫描半径至少为 6 px。");

        var c = transform(roi.CenterX, roi.CenterY);
        var (scaledRadius, scaledSearchWidth, _) = TransformCircularRoi(roi, transform);
        if (!double.IsFinite(scaledRadius) || scaledRadius < 6)
            throw new ArgumentException("缩放后的圆周节距扫描半径至少为 6 px。");

        double angleStart, angleExtent;
        if (item.CircularFullCircle)
        {
            CheckEnvelope(c, scaledRadius + scaledSearchWidth + 3, width, height);
            var refStart = transform(roi.CenterX + roi.Radius, roi.CenterY);
            angleStart = Math.Atan2(c.Y - refStart.Y, refStart.X - c.X);
            angleExtent = Math.Tau;
        }
        else
        {
            var span = (roi.EndAngleDegrees - roi.StartAngleDegrees) * Math.PI / 180;
            if (!double.IsFinite(span) || span <= 0 || span > Math.Tau)
                throw new ArgumentException("圆周节距圆弧终止角必须大于开始角，范围不超过 360°。");
            var initRad = roi.StartAngleDegrees * Math.PI / 180;
            var refStart = transform(roi.CenterX + roi.Radius * Math.Cos(initRad), roi.CenterY - roi.Radius * Math.Sin(initRad));
            angleStart = Math.Atan2(c.Y - refStart.Y, refStart.X - c.X);
            angleExtent = span;
            CheckArcEnvelope(c, scaledRadius, angleStart, angleExtent, scaledSearchWidth + 3, width, height);
        }

        bool TryArcAngleOffset(ImagePoint p, out double offsetRad)
        {
            var ang = Math.Atan2(c.Y - p.Y, p.X - c.X);
            var diff = (ang - angleStart) % Math.Tau;
            if (diff < 0) diff += Math.Tau;
            if (item.CircularFullCircle)
            {
                offsetRad = diff;
                return true;
            }
            // Partial arc: prevent subpixel start-boundary edges (e.g. -0.02°) from wrapping to ~360°
            var margin = Math.Min(2.0 * Math.PI / 180.0, Math.Max(0.0, (Math.Tau - angleExtent) * 0.45));
            if (diff > Math.Tau - margin)
            {
                offsetRad = 0.0;
                return true;
            }
            if (diff > angleExtent + margin)
            {
                offsetRad = 0.0;
                return false;
            }
            offsetRad = Math.Min(diff, angleExtent);
            return true;
        }

        List<ImagePoint> BuildArcPolyline(double offsetStartRad, double deltaRad)
        {
            // F-P2-06: Use <= 0.5 deg angular step (vs 4 deg) cutting chord-length underestimation by 64x (< 1 um on Ø100 mm gear)
            var steps = Math.Clamp((int)Math.Ceiling(Math.Abs(deltaRad) / (Math.PI / 360.0)), 8, 720);
            var pts = new List<ImagePoint>(steps + 1);
            for (var s = 0; s <= steps; s++)
            {
                var theta = angleStart + offsetStartRad + deltaRad * s / steps;
                pts.Add(new ImagePoint(c.X + scaledRadius * Math.Cos(theta), c.Y - scaledRadius * Math.Sin(theta)));
            }
            return pts;
        }

        double ArcWorldLength(List<ImagePoint> arcImagePts)
        {
            var worldPts = converter.Convert(arcImagePts);
            double sum = 0;
            for (var k = 0; k < worldPts.Count - 1; k++) sum += Distance(worldPts[k], worldPts[k + 1]);
            return sum;
        }

        var isAngle = item.PitchMeasureType == "angle";
        double ArcWorldAngleDeg(List<ImagePoint> arcImagePts, double rawDeltaRad)
        {
            if (converter.Unit == "px") return rawDeltaRad * 180.0 / Math.PI;
            var worldPts = converter.Convert(arcImagePts);
            var wc = converter.Convert([c])[0];
            double sumRad = 0;
            for (var k = 0; k < worldPts.Count - 1; k++)
            {
                var a1 = Math.Atan2(worldPts[k].Y - wc.Y, worldPts[k].X - wc.X);
                var a2 = Math.Atan2(worldPts[k + 1].Y - wc.Y, worldPts[k + 1].X - wc.X);
                var da = a2 - a1;
                while (da > Math.PI) da -= Math.Tau;
                while (da < -Math.PI) da += Math.Tau;
                sumRad += Math.Abs(da);
            }
            return sumRad * 180.0 / Math.PI;
        }

        O.GenMeasureArc(c.Y, c.X, scaledRadius, angleStart, angleExtent, scaledSearchWidth, width, height, "bilinear", out var handle);
        using (handle)
        {
            var circumference = Math.Tau * scaledRadius;
            var sampleGeometry = new List<List<ImagePoint>>();
            var values = new List<double>();
            List<ImagePoint> support;
            var pairMode = pattern is "black-width" or "white-width" or "black-center" or "white-center";
            if (pairMode)
            {
                var transition = pattern.StartsWith("black", StringComparison.Ordinal) ? "negative" : "positive";
                O.MeasurePairs(image, handle, item.ProfileSigma, item.EdgeThreshold, transition, "all",
                    out var r1, out var c1, out var amp1, out var r2, out var c2, out var amp2, out var intra, out var inter);
                using (r1) using (c1) using (amp1) using (r2) using (c2) using (amp2) using (intra) using (inter)
                {
                    if (r1.Count != c1.Count || r1.Count != r2.Count || r1.Count != c2.Count || r1.Count != amp1.Count || r1.Count != amp2.Count)
                        throw new InvalidDataException("SDK圆周节距成对边缘输出数量不一致。");
                    var raw = new List<PitchPair>();
                    for (var i = 0; i < r1.Count; i++)
                    {
                        var first = new ImagePoint(c1.GetDouble(i), r1.GetDouble(i));
                        var second = new ImagePoint(c2.GetDouble(i), r2.GetDouble(i));
                        var strength = Math.Abs(amp1.GetDouble(i)) + Math.Abs(amp2.GetDouble(i));
                        if (!FinitePoint(first) || !FinitePoint(second) || !double.IsFinite(strength) || Distance(first, second) < .25) continue;
                        if (!TryArcAngleOffset(first, out var a1) || !TryArcAngleOffset(second, out var a2)) continue;
                        var delta = a2 - a1;
                        if (delta < 0)
                        {
                            if (item.CircularFullCircle) delta += Math.Tau;
                            else continue;
                        }
                        var mid = item.CircularFullCircle ? (a1 + delta / 2) % Math.Tau : a1 + delta / 2;
                        raw.Add(new(first, second, strength, mid * scaledRadius, a1, a1 + delta));
                    }
                    var pairs = DeduplicatePitchPairs(raw, item.MinimumFeatureSpacing);
                    if (item.CircularFullCircle && pairs.Count >= 2 && (circumference - pairs[^1].Position) + pairs[0].Position < item.MinimumFeatureSpacing)
                    {
                        // Preserve strict ascending Position order: remove the weaker seam endpoint in place.
                        if (pairs[^1].Strength > pairs[0].Strength) pairs.RemoveAt(0);
                        else pairs.RemoveAt(pairs.Count - 1);
                    }
                    var centers = pattern is "black-center" or "white-center";
                    var required = centers ? 2 : 1;
                    if (pairs.Count < required) throw new InvalidOperationException($"圆周{PitchPatternLabel(pattern)}只有{pairs.Count}组完整边缘对，至少需要{required}组。");
                    if (centers)
                    {
                        support = pairs.Select(p =>
                        {
                            var th = angleStart + p.Position / scaledRadius;
                            return new ImagePoint(c.X + scaledRadius * Math.Cos(th), c.Y - scaledRadius * Math.Sin(th));
                        }).ToList();
                        var intervalCount = item.CircularFullCircle ? pairs.Count : pairs.Count - 1;
                        for (var i = 0; i < intervalCount; i++)
                        {
                            var o1 = pairs[i].Position / scaledRadius;
                            var o2 = i + 1 < pairs.Count ? pairs[i + 1].Position / scaledRadius : pairs[0].Position / scaledRadius + Math.Tau;
                            var dRad = o2 - o1;
                            if (dRad <= 1e-6) continue;
                            var poly = BuildArcPolyline(o1, dRad);
                            sampleGeometry.Add(poly);
                            values.Add(isAngle ? ArcWorldAngleDeg(poly, dRad) : ArcWorldLength(poly));
                        }
                    }
                    else
                    {
                        support = pairs.SelectMany(p => new[] { p.First, p.Second }).ToList();
                        foreach (var pair in pairs)
                        {
                            var dRad = pair.SecondPos - pair.FirstPos;
                            if (dRad <= 1e-6) continue;
                            var poly = BuildArcPolyline(pair.FirstPos, dRad);
                            sampleGeometry.Add(poly);
                            values.Add(isAngle ? ArcWorldAngleDeg(poly, dRad) : ArcWorldLength(poly));
                        }
                    }
                }
            }
            else
            {
                O.MeasurePos(image, handle, item.ProfileSigma, item.EdgeThreshold, pattern, "all", out var rows, out var columns, out var amplitudes, out var distances);
                using (rows) using (columns) using (amplitudes) using (distances)
                {
                    if (rows.Count != columns.Count || rows.Count != amplitudes.Count) throw new InvalidDataException("SDK圆周节距边缘输出数量不一致。");
                    var raw = new List<PitchEdge>();
                    for (var i = 0; i < rows.Count; i++)
                    {
                        var pt = new ImagePoint(columns.GetDouble(i), rows.GetDouble(i));
                        var amp = amplitudes.GetDouble(i);
                        if (!FinitePoint(pt) || !double.IsFinite(amp) || amp == 0) continue;
                        if (!TryArcAngleOffset(pt, out var aOff)) continue;
                        raw.Add(new(pt, amp, aOff * scaledRadius));
                    }
                    var accepted = raw.GroupBy(e => Math.Sign(e.Amplitude))
                        .SelectMany(g =>
                        {
                            var dedup = DeduplicatePitchEdges(g.ToList(), item.MinimumFeatureSpacing);
                            if (item.CircularFullCircle && dedup.Count >= 2 && (circumference - dedup[^1].Position) + dedup[0].Position < item.MinimumFeatureSpacing)
                            {
                                if (Math.Abs(dedup[^1].Amplitude) > Math.Abs(dedup[0].Amplitude)) dedup.RemoveAt(0);
                                else dedup.RemoveAt(dedup.Count - 1);
                            }
                            return dedup;
                        }).OrderBy(e => e.Position).ToList();

                    if (accepted.Count < 2)
                        throw new InvalidOperationException($"圆周{PitchPatternLabel(pattern)}有效边缘只有{accepted.Count}个，至少需要2个。请检查圆周ROI、半径、极性和阈值。");
                    support = accepted.Select(e => e.Point).ToList();
                    var intervalCount = item.CircularFullCircle ? accepted.Count : accepted.Count - 1;
                    for (var i = 0; i < intervalCount; i++)
                    {
                        var o1 = accepted[i].Position / scaledRadius;
                        var o2 = i + 1 < accepted.Count ? accepted[i + 1].Position / scaledRadius : accepted[0].Position / scaledRadius + Math.Tau;
                        var dRad = o2 - o1;
                        if (dRad <= 1e-6) continue;
                        var poly = BuildArcPolyline(o1, dRad);
                        sampleGeometry.Add(poly);
                        values.Add(isAngle ? ArcWorldAngleDeg(poly, dRad) : ArcWorldLength(poly));
                    }
                }
            }
            if (values.Count == 0)
                throw new InvalidOperationException("圆周节距未能形成有效弧段间隔。");
            FinalizePitchResult(item, result, converter, pattern, true, values, sampleGeometry, support,
                [c], scaledRadius, angleStart * 180 / Math.PI, (angleStart + angleExtent) * 180 / Math.PI);
        }
    }

    private static void FinalizePitchResult(MeasurementItem item, ItemResult result, WorldConverter converter, string pattern, bool circular,
        List<double> values, List<List<ImagePoint>> sampleGeometry, List<ImagePoint> support,
        List<ImagePoint> geometry, double radius, double startDeg, double endDeg)
    {
        var pitchType = item.PitchMeasureType is "cumulative" or "partial-cumulative" or "angle" ? item.PitchMeasureType : "single";
        if (values.Any(v => !double.IsFinite(v) || (pitchType != "angle" && v <= 0) || (circular && pitchType == "angle" && v <= 0)))
            throw new InvalidOperationException("节距坐标变换产生退化或无效间隔。");

        // instrument layout spec: optionally limit to expected tooth/pitch count
        if (item.LimitToExpectedCount && item.ExpectedPitchCount > 0 && values.Count > item.ExpectedPitchCount)
        {
            values = values.Take(item.ExpectedPitchCount).ToList();
            sampleGeometry = sampleGeometry.Take(item.ExpectedPitchCount).ToList();
        }

        result.DetectedCount = values.Count;
        var unit = pitchType == "angle" ? "°" : converter.Unit;

        List<double>? cumDeviations = null;
        if (item.Nominal > 0)
        {
            cumDeviations = new List<double>(values.Count);
            double acc = 0;
            foreach (var v in values) { acc += v - item.Nominal; cumDeviations.Add(acc); }
            var totalCum = Math.Max(0, cumDeviations.Max()) - Math.Min(0, cumDeviations.Min());
            result.CumulativeError = totalCum;
        }

        if (pitchType is "cumulative" or "partial-cumulative")
        {
            if (item.Nominal <= 0 || cumDeviations is null)
                throw new ArgumentException($"{PitchMeasureTypeLabel(pitchType)}要求设计值（理论单节距）大于 0。");
            // F-P2-05: Use ISO 1328 peak-to-valley cumulative deviation (max(0, max(cum)) - min(0, min(cum))) for both cumulative and
            // partial-cumulative so closed-circle gears never degenerate to 0 at the last tooth while preserving signed Samples.
            result.Value = result.CumulativeError!.Value;
            result.Samples = cumDeviations;
        }
        else
        {
            result.Value = values.Average();
            result.Samples = values;
        }

        result.SampleGeometry = sampleGeometry;
        result.Geometry = geometry;
        result.Radius = radius;
        result.StartAngleDegrees = startDeg;
        result.EndAngleDegrees = endDeg;
        result.EdgePoints = support;
        result.Unit = unit;
        result.IsReference = false;

        var kindTag = circular ? $"圆周节距弧扫描（GenMeasureArc，{(item.CircularFullCircle ? "整圆" : "圆弧")}）" : "直线节距扫描（GenMeasureRectangle2）";
        result.EvaluationMethod = $"{kindTag} · {PitchPatternLabel(pattern)} · {PitchMeasureTypeLabel(pitchType)}（σ={item.ProfileSigma:0.##}）";

        var cumNote = result.CumulativeError is double ce ? $"，总累积误差 Fp={ce:0.####}" : "";
        var missingNote = item.DetectMissingTooth ? $"，缺齿检测阈值>{item.MissingToothRatio:0.##}×公称" : "，保留全部有效样本，未自动剔除缺齿";
        result.Message = pitchType switch
        {
            "angle" => circular
                ? $"圆周{PitchPatternLabel(pattern)}·圆心角：共{values.Count}段，平均{values.Average():0.####}°，范围{values.Min():0.####}°～{values.Max():0.####}°{cumNote}。"
                : $"直线{PitchPatternLabel(pattern)}·倾角：共{values.Count}段，平均{values.Average():0.####}°，范围{values.Min():0.####}°～{values.Max():0.####}°。",
            "single" => $"{(circular ? "圆周" : "")}{PitchPatternLabel(pattern)}：间隔{values.Count}个，平均{values.Average():0.######} {unit}，范围{values.Min():0.######}～{values.Max():0.######}{cumNote}{missingNote}。",
            _ => $"{(circular ? "圆周" : "")}{PitchPatternLabel(pattern)}·{PitchMeasureTypeLabel(pitchType)}：共{values.Count}段，单段均值{values.Average():0.######} {unit}，测量结果={result.Value:0.######} {unit}{cumNote}。"
        };
    }

    // F-P2-07: Descending-strength Non-Maximum Suppression (NMS) prevents weak mid-gap noise from chaining and swallowing real teeth
    private static List<PitchEdge> DeduplicatePitchEdges(List<PitchEdge> edges, double spacing)
    {
        if (edges.Count <= 1 || spacing <= 0) return edges.OrderBy(edge => edge.Position).ToList();
        var accepted = new List<PitchEdge>(edges.Count);
        foreach (var edge in edges.OrderByDescending(e => Math.Abs(e.Amplitude)).ThenBy(e => e.Position))
        {
            if (!accepted.Any(kept => Math.Abs(kept.Position - edge.Position) < spacing))
                accepted.Add(edge);
        }
        return accepted.OrderBy(edge => edge.Position).ToList();
    }
    private static List<PitchPair> DeduplicatePitchPairs(List<PitchPair> pairs, double spacing)
    {
        if (pairs.Count <= 1 || spacing <= 0) return pairs.OrderBy(pair => pair.Position).ToList();
        var accepted = new List<PitchPair>(pairs.Count);
        foreach (var pair in pairs.OrderByDescending(p => p.Strength).ThenBy(p => p.Position))
        {
            if (!accepted.Any(kept => Math.Abs(kept.Position - pair.Position) < spacing))
                accepted.Add(pair);
        }
        return accepted.OrderBy(pair => pair.Position).ToList();
    }
    private static string PitchPatternLabel(string pattern) => pattern switch
    {
        "all" => "全边缘间", "positive" => "暗→明边缘间", "negative" => "明→暗边缘间",
        "black-width" => "黑宽度", "white-width" => "白宽度", "black-center" => "黑中心间", "white-center" => "白中心间", _ => "节距"
    };
    private static string PitchMeasureTypeLabel(string pitchType) => pitchType switch
    {
        "cumulative" => "累积节距误差",
        "partial-cumulative" => "部分累积节距误差",
        "angle" => "角度节距",
        _ => "单节距"
    };
}
