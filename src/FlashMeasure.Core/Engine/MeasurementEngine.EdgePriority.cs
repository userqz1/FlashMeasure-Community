using QiVision;
using O = QiVision.QOperatorSet;

namespace FlashMeasure.Core;

public sealed partial class MeasurementEngine
{
    /// <summary>
    /// instrument-style single-point-per-caliper priority selection ("nearest" to centerline/rim or "strongest" contrast)
    /// backed by native QiVision MeasurePos + FitLineContourXld / FitCircleContourXld with robust outlier rejection.
    /// </summary>
    private static void MeasureWithPrioritySelection(
        QImage image, MeasurementItem item, ItemResult result,
        Func<double, double, ImagePoint> transform, WorldConverter converter, int width, int height,
        int caliperCount, double caliperWidth, double edgeSigma, string measureSelect,
        string fitMethod, double outlierDist, int ignoreCount, double minCoverage)
    {
        var roi = item.Roi;
        var masks = BuildTransformedMasks(item, transform);
        var candidates = new List<ImagePoint>(caliperCount);
        var candidateCalipers = new List<int>(caliperCount);
        var maskedRejected = new List<ImagePoint>();
        var maskedCalipers = 0;
        var hitCalipers = 0;
        double arcStartDeg = 0, arcEndDeg = 360;
        ImagePoint? roiCenter = null;
        var scaledRadius = roi.Radius;
        var scaledSearchWidth = roi.SearchWidth;

        if (item.Kind == MeasurementKind.Line)
        {
            var a = transform(roi.X1, roi.Y1);
            var b = transform(roi.X2, roi.Y2);
            var len = Distance(a, b);
            if (!double.IsFinite(len) || len < 8) throw new ArgumentException("直线测量区域至少长 8 px。");
            scaledSearchWidth = TransformSearchWidth(roi, transform);
            CheckEnvelope(a, scaledSearchWidth + 3, width, height);
            CheckEnvelope(b, scaledSearchWidth + 3, width, height);
            // Exact QiVision AddMetrologyObjectLineMeasure caliper scan normal: N = (-dy/L, +dx/L)
            var nx = -(b.Y - a.Y) / len;
            var ny = (b.X - a.X) / len;
            var boxStride = caliperCount > 64 ? Math.Max(1, caliperCount / 48) : 1;
            for (var i = 0; i < caliperCount; i++)
            {
                var t = CaliperLineT(i, caliperCount, len, caliperWidth);
                var center = new ImagePoint(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y));
                if (i % boxStride == 0 || i == caliperCount - 1)
                    result.CaliperBoxes.Add(BuildCaliperBoxPolygon(center, nx, ny, scaledSearchWidth, caliperWidth));
                var found = SamplePriorityEdges(image, center, nx, ny, scaledSearchWidth, caliperWidth, edgeSigma,
                    item.EdgeThreshold, item.EdgeTransition, measureSelect, width, height, masks, maskedRejected, out var hadMasked);
                if (found.Count > 0)
                {
                    hitCalipers++;
                    candidates.AddRange(found);
                    for (var k = 0; k < found.Count; k++) candidateCalipers.Add(i);
                }
                else if (hadMasked || IsPointMasked(center, masks))
                {
                    maskedCalipers++;
                    if (!hadMasked) maskedRejected.Add(center);
                }
            }
        }
        else
        {
            var c = transform(roi.CenterX, roi.CenterY);
            roiCenter = c;
            if (!double.IsFinite(roi.Radius) || roi.Radius < 3) throw new ArgumentException("圆半径至少为 3 px。");
            (scaledRadius, scaledSearchWidth, _) = TransformCircularRoi(roi, transform);
            if (!double.IsFinite(scaledRadius) || scaledRadius < 3) throw new ArgumentException("缩放后的圆半径至少为 3 px。");

            var initial = item.Kind == MeasurementKind.Arc ? roi.StartAngleDegrees * Math.PI / 180 : 0;
            var span = item.Kind == MeasurementKind.Arc
                ? (roi.EndAngleDegrees - roi.StartAngleDegrees) * Math.PI / 180
                : Math.Tau;
            if (!double.IsFinite(span) || span <= 0 || span > Math.Tau)
                throw new ArgumentException("圆弧终止角必须大于开始角，范围不超过360°。");
            var startPt = transform(roi.CenterX + roi.Radius * Math.Cos(initial),
                roi.CenterY - roi.Radius * Math.Sin(initial));
            var baseAngle = Math.Atan2(c.Y - startPt.Y, startPt.X - c.X);
            if (item.Kind == MeasurementKind.Arc)
            {
                if (baseAngle < 0) baseAngle += Math.Tau;
                CheckArcEnvelope(c, scaledRadius, baseAngle, span, scaledSearchWidth + 3, width, height);
                arcStartDeg = baseAngle * 180 / Math.PI;
                arcEndDeg = (baseAngle + span) * 180 / Math.PI;
                result.StartAngleDegrees = arcStartDeg;
                result.EndAngleDegrees = arcEndDeg;
            }
            else
            {
                CheckEnvelope(c, scaledRadius + scaledSearchWidth + 3, width, height);
            }
            var boxStride = caliperCount > 64 ? Math.Max(1, caliperCount / 48) : 1;
            for (var i = 0; i < caliperCount; i++)
            {
                var theta = CaliperArcAngle(i, caliperCount, baseAngle, span, scaledRadius, caliperWidth);
                var nx = Math.Cos(theta);
                var ny = -Math.Sin(theta);
                var center = new ImagePoint(c.X + scaledRadius * nx, c.Y + scaledRadius * ny);
                if (i % boxStride == 0 || i == caliperCount - 1)
                    result.CaliperBoxes.Add(BuildCaliperBoxPolygon(center, nx, ny, scaledSearchWidth, caliperWidth));
                var found = SamplePriorityEdges(image, center, nx, ny, scaledSearchWidth, caliperWidth, edgeSigma,
                    item.EdgeThreshold, item.EdgeTransition, measureSelect, width, height, masks, maskedRejected, out var hadMasked);
                if (found.Count > 0)
                {
                    hitCalipers++;
                    candidates.AddRange(found);
                    for (var k = 0; k < found.Count; k++) candidateCalipers.Add(i);
                }
                else if (hadMasked || IsPointMasked(center, masks))
                {
                    maskedCalipers++;
                    if (!hadMasked) maskedRejected.Add(center);
                }
            }
        }

        var minPts = item.Kind == MeasurementKind.Line ? 3 : 6;
        var activeCalipers = Math.Max(minPts, caliperCount - maskedCalipers);
        var required = Math.Max(minPts, (int)Math.Ceiling(activeCalipers * minCoverage));
        if (hitCalipers < required || candidates.Count < minPts)
            throw new InvalidOperationException($"有效边缘不足（命中 {hitCalipers}/{activeCalipers} 道卡尺，需至少 {required} 道）；请检查搜索区域、屏蔽区、极性与边缘阈值。");

        var isCalibrated = !string.Equals(converter.Unit, "px", StringComparison.OrdinalIgnoreCase);
        var maskTag = maskedRejected.Count > 0 ? $" · 已屏蔽 {maskedRejected.Count} 点" : "";
        var selectLabel = measureSelect switch { "nearest" => "中心线附近优先", "strongest" => "最强边缘优先", "first" => "首边缘优先", "last" => "末边缘优先", _ => "卡尺筛选" };
        if (item.Kind == MeasurementKind.Line)
        {
            var roiA = transform(roi.X1, roi.Y1);
            var roiB = transform(roi.X2, roi.Y2);
            if (isCalibrated)
            {
                var worldCandidates = converter.Convert(candidates);
                var worldPerPx = EstimateLocalWorldPerPixel(new ImagePoint(0.5 * (roiA.X + roiB.X), 0.5 * (roiA.Y + roiB.Y)), converter);
                var worldOutlier = Math.Max(1e-6, outlierDist * worldPerPx);
                var (wInliers, _, wp1, wp2, inlierMask) = RobustFitLineWithMask(worldCandidates, worldOutlier, ignoreCount, fitMethod);
                if (wInliers.Count < 2) throw new InvalidOperationException("稳健拟合后有效内点不足，未能拟合直线。");

                var inliersImg = new List<ImagePoint>(wInliers.Count);
                var outliersImg = new List<ImagePoint>(candidates.Count - wInliers.Count);
                var firstCaliperHit = false;
                var lastCaliperHit = false;
                for (var k = 0; k < candidates.Count; k++)
                {
                    if (inlierMask[k])
                    {
                        inliersImg.Add(candidates[k]);
                        var calIdx = candidateCalipers[k];
                        if (calIdx == 0) firstCaliperHit = true;
                        if (calIdx == caliperCount - 1) lastCaliperHit = true;
                    }
                    else outliersImg.Add(candidates[k]);
                }

                var roiW = converter.Convert([roiA, roiB]);
                (wp1, wp2) = SnapFittedLineEndpointsToRoi(wp1, wp2, roiW[0], roiW[1],
                    scaledSearchWidth * worldPerPx, caliperCount, caliperWidth * worldPerPx, firstCaliperHit, lastCaliperHit);
                result.EdgePoints = inliersImg;
                result.RejectedEdgePoints = [.. outliersImg, .. maskedRejected];
                result.Geometry = converter.ImageFromWorld([wp1, wp2]);
                result.Value = Distance(wp1, wp2);
                result.EvaluationMethod = $"{selectLabel} · {DescribeFitMethod(fitMethod, item.Kind)} → 世界坐标稳健直线拟合 · 内点 {inliersImg.Count}/{candidates.Count}{maskTag}（卡尺 {caliperCount}，σ={edgeSigma:0.##}，选择 {measureSelect}）";
            }
            else
            {
                var (inliers, outliers, p1, p2, inlierMask) = RobustFitLineWithMask(candidates, outlierDist, ignoreCount, fitMethod);
                if (inliers.Count < 2) throw new InvalidOperationException("稳健拟合后有效内点不足，未能拟合直线。");
                var firstCaliperHit = false;
                var lastCaliperHit = false;
                for (var k = 0; k < candidates.Count; k++)
                {
                    if (!inlierMask[k]) continue;
                    var calIdx = candidateCalipers[k];
                    if (calIdx == 0) firstCaliperHit = true;
                    if (calIdx == caliperCount - 1) lastCaliperHit = true;
                }
                (p1, p2) = SnapFittedLineEndpointsToRoi(p1, p2, roiA, roiB, scaledSearchWidth, caliperCount, caliperWidth, firstCaliperHit, lastCaliperHit);
                result.EdgePoints = inliers;
                result.RejectedEdgePoints = [.. outliers, .. maskedRejected];
                result.Geometry = [p1, p2];
                result.Value = Distance(p1, p2);
                result.EvaluationMethod = $"{selectLabel} · {DescribeFitMethod(fitMethod, item.Kind)} · 内点 {inliers.Count}/{candidates.Count}{maskTag}（卡尺 {caliperCount}，σ={edgeSigma:0.##}，选择 {measureSelect}）";
            }
        }
        else
        {
            if (isCalibrated)
            {
                var worldCandidates = converter.Convert(candidates);
                var worldPerPx = EstimateLocalWorldPerPixel(roiCenter ?? candidates[0], converter);
                var worldOutlier = Math.Max(1e-6, outlierDist * worldPerPx);
                var (wInliers, _, wCenter, wRad, inlierMask) = RobustFitCircleWithMask(worldCandidates, worldOutlier, ignoreCount, fitMethod, isFullCircle: item.Kind == MeasurementKind.Circle);
                if (wInliers.Count < 5 || !double.IsFinite(wRad) || wRad <= 0)
                    throw new InvalidOperationException("世界坐标稳健拟合后有效内点不足，未能拟合圆/圆弧。");

                var inliersImg = new List<ImagePoint>(wInliers.Count);
                var outliersImg = new List<ImagePoint>(candidates.Count - wInliers.Count);
                var firstCaliperHit = false;
                var lastCaliperHit = false;
                for (var k = 0; k < candidates.Count; k++)
                {
                    if (inlierMask[k])
                    {
                        inliersImg.Add(candidates[k]);
                        var calIdx = candidateCalipers[k];
                        if (calIdx == 0) firstCaliperHit = true;
                        if (calIdx == caliperCount - 1) lastCaliperHit = true;
                    }
                    else outliersImg.Add(candidates[k]);
                }

                var (centerImg, radiusImg) = WorldCircleToImage(wCenter, wRad, converter, inliersImg);
                result.EdgePoints = inliersImg;
                result.RejectedEdgePoints = [.. outliersImg, .. maskedRejected];
                result.Geometry = [centerImg];
                result.Radius = radiusImg;
                result.Value = (item.ValueMode == "radius" || item.Kind == MeasurementKind.Arc) ? wRad : 2.0 * wRad;
                if (item.Kind == MeasurementKind.Arc)
                {
                    (result.StartAngleDegrees, result.EndAngleDegrees) = SnapFittedArcAnglesToInliers(
                        arcStartDeg, arcEndDeg, centerImg, radiusImg,
                        roiCenter ?? centerImg, scaledRadius, scaledSearchWidth,
                        inliersImg, caliperCount, caliperWidth, firstCaliperHit, lastCaliperHit);
                }
                result.EvaluationMethod = $"{selectLabel} · {DescribeFitMethod(fitMethod, item.Kind)} → 世界坐标稳健圆拟合 · 内点 {inliersImg.Count}/{candidates.Count}{maskTag}（卡尺 {caliperCount}，σ={edgeSigma:0.##}，选择 {measureSelect}）";
            }
            else
            {
                var (inliers, outliers, centerImg, radiusImg, inlierMask) = RobustFitCircleWithMask(candidates, outlierDist, ignoreCount, fitMethod, isFullCircle: item.Kind == MeasurementKind.Circle);
                if (inliers.Count < 5 || !double.IsFinite(radiusImg) || radiusImg <= 0)
                    throw new InvalidOperationException("稳健拟合后有效内点不足，未能拟合圆/圆弧。");
                result.EdgePoints = inliers;
                result.RejectedEdgePoints = [.. outliers, .. maskedRejected];
                result.Geometry = [centerImg];
                result.Radius = radiusImg;
                if (item.Kind == MeasurementKind.Arc)
                {
                    var firstCaliperHit = false;
                    var lastCaliperHit = false;
                    for (var k = 0; k < candidates.Count; k++)
                    {
                        if (!inlierMask[k]) continue;
                        var calIdx = candidateCalipers[k];
                        if (calIdx == 0) firstCaliperHit = true;
                        if (calIdx == caliperCount - 1) lastCaliperHit = true;
                    }
                    (result.StartAngleDegrees, result.EndAngleDegrees) = SnapFittedArcAnglesToInliers(
                        arcStartDeg, arcEndDeg, centerImg, radiusImg,
                        roiCenter ?? centerImg, scaledRadius, scaledSearchWidth,
                        inliers, caliperCount, caliperWidth, firstCaliperHit, lastCaliperHit);
                }
                result.EvaluationMethod = $"{selectLabel} · {DescribeFitMethod(fitMethod, item.Kind)} · 内点 {inliers.Count}/{candidates.Count}{maskTag}（卡尺 {caliperCount}，σ={edgeSigma:0.##}，选择 {measureSelect}）";
                result.Value = (item.ValueMode == "radius" || item.Kind == MeasurementKind.Arc) ? radiusImg : 2 * radiusImg;
            }
        }
    }

    /// <summary>
    /// Places line calipers so the outer footprints (±caliperWidth) of the first and last calipers
    /// align flush with the ROI endpoints [0..length], matching native AddMetrologyObjectLineMeasure.
    /// </summary>
    internal static double CaliperLineT(int index, int count, double length, double caliperWidth)
    {
        if (count <= 1 || length <= 1e-6) return 0.5;
        var inset = Math.Min(Math.Max(0.5, caliperWidth), length * 0.25);
        var startT = inset / length;
        var endT = 1.0 - startT;
        return startT + (endT - startT) * index / (count - 1);
    }

    /// <summary>
    /// Places arc calipers so the outer footprints (±caliperWidth/radius) of the first and last calipers
    /// align flush with [baseAngle .. baseAngle + span], matching native AddMetrologyObjectArcMeasure.
    /// </summary>
    internal static double CaliperArcAngle(int index, int count, double baseAngle, double span, double radius, double caliperWidth)
    {
        if (span >= Math.Tau - 1e-6) return baseAngle + span * index / Math.Max(1, count);
        if (count <= 1) return baseAngle + span * 0.5;
        var angInset = Math.Min(Math.Max(0.5, caliperWidth) / Math.Max(radius, 1.0), span * 0.25);
        var startAng = baseAngle + angInset;
        var effSpan = Math.Max(0.0, span - 2.0 * angInset);
        return startAng + effSpan * index / (count - 1);
    }

    /// <summary>
    /// Extends fitted line endpoints flush to the pink ROI box end-caps whenever the boundary caliper (0 or N-1)
    /// detected an inlier edge (intersecting the fitted line directly with the ROI end-cap line so even tilted ROIs
    /// align to 0.00 px!), while stopping cleanly at true interior corners when the ROI overhangs empty space.
    /// </summary>
    internal static (ImagePoint P1, ImagePoint P2) SnapFittedLineEndpointsToRoi(
        ImagePoint p1, ImagePoint p2, ImagePoint roiA, ImagePoint roiB,
        double searchWidth, int caliperCount, double caliperWidth,
        bool firstCaliperHit = false, bool lastCaliperHit = false)
    {
        var fitLen = Distance(p1, p2);
        var roiLen = Distance(roiA, roiB);
        if (fitLen < 1e-6 || roiLen < 1e-6) return (p1, p2);
        var ux = (p2.X - p1.X) / fitLen;
        var uy = (p2.Y - p1.Y) / fitLen;
        var rDirX = (roiB.X - roiA.X) / roiLen;
        var rDirY = (roiB.Y - roiA.Y) / roiLen;
        var rNormX = -rDirY;
        var rNormY = rDirX;
        if (ux * rDirX + uy * rDirY < 0)
        {
            (p1, p2) = (p2, p1);
            ux = -ux; uy = -uy;
        }
        var cosAngle = ux * rDirX + uy * rDirY;
        var inset = Math.Min(Math.Max(0.5, caliperWidth), roiLen * 0.25);
        var snapTol = inset + 0.85;
        var capHalf = Math.Max(2.0, searchWidth) + 1.5;

        ImagePoint outP1 = p1;
        ImagePoint outP2 = p2;
        if (cosAngle > 0.5)
        {
            var sCapA = ((roiA.X - p1.X) * rDirX + (roiA.Y - p1.Y) * rDirY) / cosAngle;
            var capA = new ImagePoint(p1.X + sCapA * ux, p1.Y + sCapA * uy);
            var capAInBox = Math.Abs((capA.X - roiA.X) * rNormX + (capA.Y - roiA.Y) * rNormY) <= capHalf;
            if (capAInBox && ((firstCaliperHit && Math.Abs(sCapA) <= inset + Math.Max(2.5, searchWidth * 0.6)) ||
                              (sCapA < 0 && -sCapA <= snapTol)))
                outP1 = capA;

            var sCapB = ((roiB.X - p1.X) * rDirX + (roiB.Y - p1.Y) * rDirY) / cosAngle;
            var capB = new ImagePoint(p1.X + sCapB * ux, p1.Y + sCapB * uy);
            var capBInBox = Math.Abs((capB.X - roiB.X) * rNormX + (capB.Y - roiB.Y) * rNormY) <= capHalf;
            if (capBInBox && ((lastCaliperHit && Math.Abs(sCapB - fitLen) <= inset + Math.Max(2.5, searchWidth * 0.6)) ||
                              (sCapB > fitLen && (sCapB - fitLen) <= snapTol)))
                outP2 = capB;
        }
        return (outP1, outP2);
    }

    /// <summary>
    /// Computes the fitted arc display span [startDeg .. endDeg] from actual detected inliers around the fitted center:
    /// snaps flush to the ROI start/end angle when inliers reach the boundary caliper footprint, and stops right at
    /// the true edge corner when the ROI overhangs into empty space (never drawing green fitted arc in empty space).
    /// </summary>
    public static (double StartDeg, double EndDeg) SnapFittedArcAnglesToInliers(
        double roiStartDeg, double roiEndDeg, ImagePoint fittedCenter, double fittedRadius,
        IReadOnlyList<ImagePoint> inliers, int caliperCount, double caliperWidth) =>
        SnapFittedArcAnglesToInliers(roiStartDeg, roiEndDeg, fittedCenter, fittedRadius,
            fittedCenter, fittedRadius, 0.0, inliers, caliperCount, caliperWidth, false, false);

    internal static (double StartDeg, double EndDeg) SnapFittedArcAnglesToInliers(
        double roiStartDeg, double roiEndDeg, ImagePoint fittedCenter, double fittedRadius,
        ImagePoint roiCenter, double roiRadius, double searchWidth,
        IReadOnlyList<ImagePoint> inliers, int caliperCount, double caliperWidth,
        bool firstCaliperHit, bool lastCaliperHit)
    {
        var roiSpan = roiEndDeg - roiStartDeg;
        if (inliers.Count < 2 || !double.IsFinite(roiSpan) || roiSpan <= 1e-3 || roiSpan >= 359.5)
            return (roiStartDeg, roiEndDeg);

        // Compute the exact angles (around fittedCenter!) where the pink ROI band's radial start-cap and end-cap
        // intersect the fitted circle. Comparing against these cap angles avoids false 3°-6° end gaps whenever
        // the user's ROI center differs by a few pixels from the fitted circle center.
        var capStartDeg = ComputeArcCapAngleOnFittedCircle(roiCenter, roiRadius, searchWidth, roiStartDeg, fittedCenter, fittedRadius);
        var capEndDeg = ComputeArcCapAngleOnFittedCircle(roiCenter, roiRadius, searchWidth, roiEndDeg, fittedCenter, fittedRadius);
        while (capEndDeg <= capStartDeg) capEndDeg += 360.0;
        if (capEndDeg - capStartDeg > 359.8) { capStartDeg = roiStartDeg; capEndDeg = roiEndDeg; }

        var capMid = (capStartDeg + capEndDeg) * 0.5;
        double minAng = double.PositiveInfinity, maxAng = double.NegativeInfinity;
        var valid = 0;
        foreach (var pt in inliers)
        {
            if (!FinitePoint(pt)) continue;
            var ang = Math.Atan2(fittedCenter.Y - pt.Y, pt.X - fittedCenter.X) * 180.0 / Math.PI;
            while (ang < capMid - 180.0) ang += 360.0;
            while (ang > capMid + 180.0) ang -= 360.0;
            if (ang < capStartDeg - 25.0 || ang > capEndDeg + 25.0) continue;
            if (ang < minAng) minAng = ang;
            if (ang > maxAng) maxAng = ang;
            valid++;
        }
        if (valid < 2 || maxAng - minAng < 1.0) return (capStartDeg, capEndDeg);

        var angInsetDeg = Math.Min(Math.Max(0.5, caliperWidth) / Math.Max(fittedRadius, 1.0), roiSpan * Math.PI / 180.0 * 0.25) * 180.0 / Math.PI;
        var snapTolDeg = angInsetDeg + 1.0;

        var startDeg = firstCaliperHit
            ? capStartDeg
            : (minAng - capStartDeg <= snapTolDeg) ? Math.Min(capStartDeg, minAng) : minAng;
        var endDeg = lastCaliperHit
            ? capEndDeg
            : (capEndDeg - maxAng <= snapTolDeg) ? Math.Max(capEndDeg, maxAng) : maxAng;
        if (endDeg - startDeg < 1.0) return (capStartDeg, capEndDeg);
        return (startDeg, endDeg);
    }

    private static double ComputeArcCapAngleOnFittedCircle(
        ImagePoint roiCenter, double roiRadius, double searchWidth, double roiAngleDeg,
        ImagePoint fittedCenter, double fittedRadius)
    {
        if (Distance(roiCenter, fittedCenter) < 1e-4) return roiAngleDeg;
        var rad = roiAngleDeg * Math.PI / 180.0;
        var dx = Math.Cos(rad);
        var dy = -Math.Sin(rad);
        var ox = roiCenter.X - fittedCenter.X;
        var oy = roiCenter.Y - fittedCenter.Y;
        // Solve |o + t * d|^2 = fittedRadius^2 for t in [max(0, roiRadius - sw), roiRadius + sw]
        var b = ox * dx + oy * dy;
        var c = ox * ox + oy * oy - fittedRadius * fittedRadius;
        var disc = b * b - c;
        ImagePoint hit;
        var swPad = Math.Max(2.0, searchWidth) + 2.0;
        var rLo = Math.Max(0.0, roiRadius - swPad);
        var rHi = roiRadius + swPad;
        if (disc >= 0)
        {
            var sq = Math.Sqrt(disc);
            var t1 = -b - sq;
            var t2 = -b + sq;
            var ok1 = t1 >= rLo && t1 <= rHi;
            var ok2 = t2 >= rLo && t2 <= rHi;
            double? chosen = (ok1, ok2) switch
            {
                (true, true) => Math.Abs(t1 - roiRadius) <= Math.Abs(t2 - roiRadius) ? t1 : t2,
                (true, false) => t1,
                (false, true) => t2,
                _ => null
            };
            hit = chosen is double t
                ? new ImagePoint(roiCenter.X + t * dx, roiCenter.Y + t * dy)
                : new ImagePoint(roiCenter.X + roiRadius * dx, roiCenter.Y + roiRadius * dy);
        }
        else
        {
            hit = new ImagePoint(roiCenter.X + roiRadius * dx, roiCenter.Y + roiRadius * dy);
        }
        var ang = Math.Atan2(fittedCenter.Y - hit.Y, hit.X - fittedCenter.X) * 180.0 / Math.PI;
        while (ang < roiAngleDeg - 180.0) ang += 360.0;
        while (ang > roiAngleDeg + 180.0) ang -= 360.0;
        return double.IsFinite(ang) ? ang : roiAngleDeg;
    }

    private static List<ImagePoint> SamplePriorityEdges(
        QImage image, ImagePoint center, double nx, double ny,
        double searchWidth, double caliperWidth, double sigma, double threshold,
        string transition, string selectMode, int width, int height,
        List<ImagePoint[]> masks, List<ImagePoint> maskedRejected, out bool hadMasked)
    {
        hadMasked = false;
        if (!ProfileRectangleFits(center, nx, ny, searchWidth, caliperWidth, width, height)) return [];
        O.GenMeasureRectangle2(center.Y, center.X, Math.Atan2(-ny, nx), searchWidth, caliperWidth, width, height, "bilinear", out var handle);
        using (handle)
        {
            O.MeasurePos(image, handle, sigma, threshold, transition, "all", out var rows, out var cols, out var amps, out var dists);
            using (rows) using (cols) using (amps) using (dists)
            {
                if (rows.Count == 0 || rows.Count != cols.Count || rows.Count != amps.Count) return [];
                var unmasked = new List<(ImagePoint Pt, double Amp)>(rows.Count);
                for (var j = 0; j < rows.Count; j++)
                {
                    var pt = new ImagePoint(cols.GetDouble(j), rows.GetDouble(j));
                    if (!FinitePoint(pt)) continue;
                    if (IsPointMasked(pt, masks))
                    {
                        maskedRejected.Add(pt);
                        hadMasked = true;
                    }
                    else
                    {
                        unmasked.Add((pt, amps.GetDouble(j)));
                    }
                }
                if (unmasked.Count == 0) return [];
                if (selectMode == "all")
                    return unmasked.Select(u => u.Pt).ToList();

                var bestIdx = 0;
                if (selectMode == "first")
                {
                    bestIdx = 0;
                }
                else if (selectMode == "last")
                {
                    bestIdx = unmasked.Count - 1;
                }
                else if (selectMode == "nearest")
                {
                    var bestAbsOff = double.MaxValue;
                    for (var j = 0; j < unmasked.Count; j++)
                    {
                        var off = Math.Abs((unmasked[j].Pt.X - center.X) * nx + (unmasked[j].Pt.Y - center.Y) * ny);
                        if (off < bestAbsOff) { bestAbsOff = off; bestIdx = j; }
                    }
                }
                else
                {
                    var bestAmp = -1.0;
                    for (var j = 0; j < unmasked.Count; j++)
                    {
                        var a = Math.Abs(unmasked[j].Amp);
                        if (a > bestAmp) { bestAmp = a; bestIdx = j; }
                    }
                }
                return [unmasked[bestIdx].Pt];
            }
        }
    }

    /// <summary>
    /// F-P1-09: Weighted orthogonal Total Least Squares line fit projecting ALL support points onto the tangent
    /// direction [minT, maxT] so endpoints never collapse on reversed/unordered point sets.
    /// </summary>
    private static bool FitLineWithTangentSpan(
        IReadOnlyList<ImagePoint> pts,
        IReadOnlyList<double>? weights,
        out ImagePoint p1,
        out ImagePoint p2)
    {
        p1 = pts.Count > 0 ? pts[0] : new ImagePoint(0, 0);
        p2 = pts.Count > 1 ? pts[^1] : p1;
        if (pts.Count < 2) return false;

        double sw = 0, mx = 0, my = 0;
        for (var i = 0; i < pts.Count; i++)
        {
            var w = weights is not null ? weights[i] : 1.0;
            if (!double.IsFinite(w) || w <= 0) continue;
            sw += w;
            mx += w * pts[i].X;
            my += w * pts[i].Y;
        }
        if (sw <= 1e-12) return false;
        mx /= sw;
        my /= sw;

        double sxx = 0, syy = 0, sxy = 0;
        for (var i = 0; i < pts.Count; i++)
        {
            var w = weights is not null ? weights[i] : 1.0;
            if (!double.IsFinite(w) || w <= 0) continue;
            var dx = pts[i].X - mx;
            var dy = pts[i].Y - my;
            sxx += w * dx * dx;
            syy += w * dy * dy;
            sxy += w * dx * dy;
        }
        if (sxx + syy <= 1e-18) return false;

        var theta = 0.5 * Math.Atan2(2.0 * sxy, sxx - syy);
        var ux = Math.Cos(theta);
        var uy = Math.Sin(theta);
        double minT = double.PositiveInfinity, maxT = double.NegativeInfinity;
        for (var i = 0; i < pts.Count; i++)
        {
            var t = (pts[i].X - mx) * ux + (pts[i].Y - my) * uy;
            if (t < minT) minT = t;
            if (t > maxT) maxT = t;
        }
        if (!double.IsFinite(minT) || !double.IsFinite(maxT) || maxT - minT <= 1e-12) return false;

        var a = new ImagePoint(mx + minT * ux, my + minT * uy);
        var b = new ImagePoint(mx + maxT * ux, my + maxT * uy);
        // Preserve natural start->end orientation if pts[0] and pts[^1] are separated
        if ((b.X - a.X) * (pts[^1].X - pts[0].X) + (b.Y - a.Y) * (pts[^1].Y - pts[0].Y) < 0)
            (a, b) = (b, a);
        p1 = a;
        p2 = b;
        return true;
    }

    private static (List<ImagePoint> Inliers, List<ImagePoint> Outliers, ImagePoint P1, ImagePoint P2) RobustFitLineXld(
        List<ImagePoint> pts, double outlierDist, int ignoreCount, string fitMethod = "ransac")
    {
        var (inliers, outliers, p1, p2, _) = RobustFitLineWithMask(pts, outlierDist, ignoreCount, fitMethod);
        return (inliers, outliers, p1, p2);
    }

    /// <summary>
    /// F-P1-08 &amp; F-P1-09: Scale-invariant robust line fitting supporting RANSAC, Huber IRLS, and Tukey biweight IRLS.
    /// Huber/Tukey initialize from a RANSAC robust seed, run soft-weighted IRLS over all points without premature hard
    /// trimming, guard Tukey against zero-weight deadlock, and preserve converged IRLS parameters.
    /// </summary>
    private static (List<ImagePoint> Inliers, List<ImagePoint> Outliers, ImagePoint P1, ImagePoint P2, bool[] InlierMask) RobustFitLineWithMask(
        List<ImagePoint> pts, double outlierDist, int ignoreCount, string fitMethod = "ransac")
    {
        var n = pts.Count;
        var mask = new bool[n];
        if (n < 2)
        {
            for (var i = 0; i < n; i++) mask[i] = true;
            return (new List<ImagePoint>(pts), [], n > 0 ? pts[0] : new ImagePoint(0, 0), n > 0 ? pts[^1] : new ImagePoint(0, 0), mask);
        }

        var effOutlier = double.IsFinite(outlierDist) && outlierDist > 1e-9 ? outlierDist : 2.0;
        var maxKeep = Math.Max(2, n - Math.Max(0, ignoreCount));
        FitLineWithTangentSpan(pts, null, out var p1, out var p2);

        // Step 0: Robust RANSAC seed for RANSAC, Huber, and Tukey so gross outliers never corrupt initial fit
        if (n >= 3)
        {
            var bestInliers = -1;
            var bestScore = double.MaxValue;
            ImagePoint bestA = p1, bestB = p2;

            void EvalPair(int i, int j)
            {
                var a = pts[i]; var b = pts[j];
                var d = Distance(a, b);
                if (d < 1e-9) return;
                var nx = -(b.Y - a.Y) / d;
                var ny = (b.X - a.X) / d;
                var inliers = 0;
                var score = 0.0;
                for (var k = 0; k < n; k++)
                {
                    var res = Math.Abs((pts[k].X - a.X) * nx + (pts[k].Y - a.Y) * ny);
                    if (res <= effOutlier) { inliers++; score += res; }
                    else score += effOutlier;
                }
                if (inliers > bestInliers || (inliers == bestInliers && score < bestScore))
                {
                    bestInliers = inliers;
                    bestScore = score;
                    bestA = a;
                    bestB = b;
                }
            }

            if (n <= 36)
            {
                for (var i = 0; i < n; i++)
                    for (var j = i + 1; j < n; j++)
                        EvalPair(i, j);
            }
            else
            {
                var rng = new Random(42);
                for (var s = 0; s < 240; s++)
                {
                    var i = rng.Next(n);
                    var j = rng.Next(n - 1);
                    if (j >= i) j++;
                    EvalPair(i, j);
                }
            }

            if (bestInliers >= 2)
            {
                p1 = bestA;
                p2 = bestB;
            }
        }

        if (fitMethod is "huber" or "tukey")
        {
            // Soft IRLS over ALL points (no early hard trimming!)
            var weights = new double[n];
            var residuals = new double[n];
            var convEps = 1e-6 * Math.Max(1.0, effOutlier);
            for (var iter = 0; iter < 12; iter++)
            {
                var len = Distance(p1, p2);
                if (len < 1e-12) break;
                var nx = -(p2.Y - p1.Y) / len;
                var ny = (p2.X - p1.X) / len;
                for (var k = 0; k < n; k++)
                    residuals[k] = Math.Abs((pts[k].X - p1.X) * nx + (pts[k].Y - p1.Y) * ny);

                var sortedR = (double[])residuals.Clone();
                Array.Sort(sortedR);
                var mad = sortedR[n / 2] * 1.4826;
                var cScale = fitMethod == "huber"
                    ? Math.Max(1e-6, Math.Max(effOutlier * 0.5, 1.345 * mad))
                    : Math.Max(1e-6, Math.Max(effOutlier, 4.685 * mad));

                double sw = 0;
                for (var k = 0; k < n; k++)
                {
                    var r = residuals[k];
                    double w;
                    if (fitMethod == "huber") w = r <= cScale ? 1.0 : cScale / r;
                    else { var u = r / cScale; w = u < 1.0 ? Math.Pow(1.0 - u * u, 2) : 0.0; }
                    weights[k] = w;
                    sw += w;
                }
                // Guard Tukey against all-zero weight deadlock by falling back to Huber weights
                if (sw <= 1e-9)
                {
                    var hScale = Math.Max(1e-6, effOutlier * 0.5);
                    for (var k = 0; k < n; k++)
                    {
                        var r = residuals[k];
                        weights[k] = r <= hScale ? 1.0 : hScale / r;
                    }
                }

                if (!FitLineWithTangentSpan(pts, weights, out var nextP1, out var nextP2)) break;
                var shift = Math.Min(
                    Distance(nextP1, p1) + Distance(nextP2, p2),
                    Distance(nextP1, p2) + Distance(nextP2, p1));
                p1 = nextP1;
                p2 = nextP2;
                if (shift < convEps) break;
            }

            // Classify final inliers/outliers against the converged IRLS line & project inliers onto it
            var finalLen = Math.Max(1e-12, Distance(p1, p2));
            var fnx = -(p2.Y - p1.Y) / finalLen;
            var fny = (p2.X - p1.X) / finalLen;
            var fux = (p2.X - p1.X) / finalLen;
            var fuy = (p2.Y - p1.Y) / finalLen;
            var order = Enumerable.Range(0, n)
                .OrderBy(k => Math.Abs((pts[k].X - p1.X) * fnx + (pts[k].Y - p1.Y) * fny))
                .ToList();
            var keep = new HashSet<int>();
            for (var rank = 0; rank < order.Count; rank++)
            {
                var idx = order[rank];
                var res = Math.Abs((pts[idx].X - p1.X) * fnx + (pts[idx].Y - p1.Y) * fny);
                if (rank < maxKeep && (res <= effOutlier || keep.Count < 2))
                    keep.Add(idx);
            }
            var inliers = new List<ImagePoint>(keep.Count);
            var outliers = new List<ImagePoint>(n - keep.Count);
            for (var k = 0; k < n; k++)
            {
                mask[k] = keep.Contains(k);
                if (mask[k]) inliers.Add(pts[k]);
                else outliers.Add(pts[k]);
            }
            if (inliers.Count >= 2)
            {
                double minT = double.PositiveInfinity, maxT = double.NegativeInfinity;
                foreach (var pt in inliers)
                {
                    var t = (pt.X - p1.X) * fux + (pt.Y - p1.Y) * fuy;
                    if (t < minT) minT = t;
                    if (t > maxT) maxT = t;
                }
                if (maxT - minT > 1e-12)
                {
                    var s1 = new ImagePoint(p1.X + minT * fux, p1.Y + minT * fuy);
                    var s2 = new ImagePoint(p1.X + maxT * fux, p1.Y + maxT * fuy);
                    if ((s2.X - s1.X) * (inliers[^1].X - inliers[0].X) + (s2.Y - s1.Y) * (inliers[^1].Y - inliers[0].Y) < 0)
                        (s1, s2) = (s2, s1);
                    p1 = s1; p2 = s2;
                }
            }
            return (inliers, outliers, p1, p2, mask);
        }

        // RANSAC iterative inlier refinement with exact index-set convergence
        HashSet<int>? prevKeep = null;
        var active = new List<ImagePoint>(pts);
        var rejected = new List<ImagePoint>();
        for (var iter = 0; iter < 6; iter++)
        {
            var len = Distance(p1, p2);
            if (len < 1e-12) break;
            var nx = -(p2.Y - p1.Y) / len;
            var ny = (p2.X - p1.X) / len;
            var order = Enumerable.Range(0, n)
                .OrderBy(k => Math.Abs((pts[k].X - p1.X) * nx + (pts[k].Y - p1.Y) * ny))
                .ToList();
            var keep = new HashSet<int>();
            for (var rank = 0; rank < order.Count; rank++)
            {
                var idx = order[rank];
                var res = Math.Abs((pts[idx].X - p1.X) * nx + (pts[idx].Y - p1.Y) * ny);
                if (rank < maxKeep && (res <= effOutlier || keep.Count < 2))
                    keep.Add(idx);
            }
            var same = prevKeep is not null && keep.SetEquals(prevKeep);
            prevKeep = keep;
            active = new List<ImagePoint>(keep.Count);
            rejected = new List<ImagePoint>(n - keep.Count);
            for (var k = 0; k < n; k++)
            {
                mask[k] = keep.Contains(k);
                if (mask[k]) active.Add(pts[k]);
                else rejected.Add(pts[k]);
            }
            if (active.Count >= 2)
                FitLineWithTangentSpan(active, null, out p1, out p2);
            if (same) break;
        }
        return (active, rejected, p1, p2, mask);
    }

    private static (List<ImagePoint> Inliers, List<ImagePoint> Outliers, ImagePoint Center, double Radius) RobustFitCircleXld(
        List<ImagePoint> pts, double outlierDist, int ignoreCount, string fitMethod = "ransac")
    {
        var (inliers, outliers, center, radius, _) = RobustFitCircleWithMask(pts, outlierDist, ignoreCount, fitMethod);
        return (inliers, outliers, center, radius);
    }

    /// <summary>
    /// F-P1-08: Scale-invariant robust circle fitting supporting RANSAC, Huber IRLS, and Tukey biweight IRLS
    /// with Levenberg-Marquardt damping (preventing short-arc Gauss-Newton divergence) and exact index-set convergence.
    /// </summary>
    private static (List<ImagePoint> Inliers, List<ImagePoint> Outliers, ImagePoint Center, double Radius, bool[] InlierMask) RobustFitCircleWithMask(
        List<ImagePoint> pts, double outlierDist, int ignoreCount, string fitMethod = "ransac", bool isFullCircle = false)
    {
        var n = pts.Count;
        var mask = new bool[n];
        if (n < 3)
        {
            for (var i = 0; i < n; i++) mask[i] = true;
            return (new List<ImagePoint>(pts), [], n > 0 ? pts[0] : new ImagePoint(0, 0), 0, mask);
        }

        var effOutlier = double.IsFinite(outlierDist) && outlierDist > 1e-9 ? outlierDist : 2.0;
        var maxKeep = Math.Max(5, n - Math.Max(0, ignoreCount));
        var minFullConsensus = isFullCircle ? Math.Max(6, (int)Math.Ceiling(n * 0.50)) : 5;
        ImagePoint center = pts[0];
        double radius = 0;

        static int CountInlierQuadrants(IReadOnlyList<ImagePoint> list, ImagePoint c)
        {
            var qMask = 0;
            for (var i = 0; i < list.Count; i++)
            {
                var dx = list[i].X - c.X;
                var dy = list[i].Y - c.Y;
                qMask |= 1 << ((dx >= 0 ? 1 : 0) | (dy >= 0 ? 2 : 0));
            }
            return ((qMask & 1) != 0 ? 1 : 0) + ((qMask & 2) != 0 ? 1 : 0) +
                   ((qMask & 4) != 0 ? 1 : 0) + ((qMask & 8) != 0 ? 1 : 0);
        }

        // Initial algebraic / geometric circle seed on all points
        using (var initContour = PrecisionContour(pts))
        {
            O.FitCircleContourXld(initContour, "geometric", out var ir, out var ic, out var irad, out _, out _);
            if (double.IsFinite(ir) && double.IsFinite(ic) && double.IsFinite(irad) && irad > 0)
            {
                center = new(ic, ir);
                radius = irad;
            }
        }
        var initCenter = center;
        var initRadius = radius;

        // Step 0: Robust RANSAC 3-point circumcircle seed for RANSAC, Huber, AND Tukey
        if (n >= 6)
        {
            var bestInliers = -1;
            var bestScore = double.MaxValue;
            ImagePoint bestC = center;
            double bestR = radius;
            var rng = new Random(42);
            var trials = Math.Min(360, Math.Max(120, n * 5));
            for (var s = 0; s < trials; s++)
            {
                var i = rng.Next(n);
                var j = rng.Next(n - 1);
                if (j >= i) j++;
                var k = rng.Next(n - 2);
                var lo = Math.Min(i, j); var hi = Math.Max(i, j);
                if (k >= lo) k++;
                if (k >= hi) k++;
                if (!TryCircumcircle(pts[i], pts[j], pts[k], out var cx, out var cy, out var r)) continue;
                var c = new ImagePoint(cx, cy);
                var inliers = 0;
                var qMask = 0;
                var score = 0.0;
                for (var m = 0; m < n; m++)
                {
                    var dx = pts[m].X - cx;
                    var dy = pts[m].Y - cy;
                    var res = Math.Abs(Math.Sqrt(dx * dx + dy * dy) - r);
                    if (res <= effOutlier)
                    {
                        inliers++;
                        score += res;
                        qMask |= 1 << ((dx >= 0 ? 1 : 0) | (dy >= 0 ? 2 : 0));
                    }
                    else score += effOutlier;
                }
                if (isFullCircle)
                {
                    var qCount = ((qMask & 1) != 0 ? 1 : 0) + ((qMask & 2) != 0 ? 1 : 0) +
                                 ((qMask & 4) != 0 ? 1 : 0) + ((qMask & 8) != 0 ? 1 : 0);
                    if (inliers < minFullConsensus || qCount < 3) continue;
                }
                if (inliers > bestInliers || (inliers == bestInliers && score < bestScore))
                {
                    bestInliers = inliers;
                    bestScore = score;
                    bestC = c;
                    bestR = r;
                }
            }
            if (bestInliers >= minFullConsensus && bestR > 0)
            {
                center = bestC;
                radius = bestR;
            }
        }

        if (fitMethod is "huber" or "tukey" && radius > 0)
        {
            // Levenberg-Marquardt damped IRLS over ALL points (prevents short-arc divergence and Tukey deadlock)
            var residuals = new double[n];
            var convEps = 1e-6 * Math.Max(1.0, effOutlier);
            var lambda = 1e-3;

            double EvalRobustLoss(ImagePoint c, double r, double cScale, bool isHuber)
            {
                double sum = 0;
                for (var k = 0; k < n; k++)
                {
                    var ar = Math.Abs(Distance(pts[k], c) - r);
                    if (isHuber)
                        sum += ar <= cScale ? 0.5 * ar * ar : cScale * (ar - 0.5 * cScale);
                    else
                    {
                        var u = ar / cScale;
                        sum += u < 1.0 ? (cScale * cScale / 6.0) * (1.0 - Math.Pow(1.0 - u * u, 3)) : (cScale * cScale / 6.0);
                    }
                }
                return sum;
            }

            for (var iter = 0; iter < 15; iter++)
            {
                for (var k = 0; k < n; k++)
                    residuals[k] = Math.Abs(Distance(pts[k], center) - radius);

                var sortedR = (double[])residuals.Clone();
                Array.Sort(sortedR);
                var mad = sortedR[n / 2] * 1.4826;
                var useHuber = fitMethod == "huber";
                var cScale = useHuber
                    ? Math.Max(1e-6, Math.Max(effOutlier * 0.5, 1.345 * mad))
                    : Math.Max(1e-6, Math.Max(effOutlier, 4.685 * mad));

                double a00 = 0, a01 = 0, a02 = 0, a11 = 0, a12 = 0, a22 = 0, b0 = 0, b1 = 0, b2 = 0, sw = 0;
                for (var k = 0; k < n; k++)
                {
                    var dx = pts[k].X - center.X; var dy = pts[k].Y - center.Y;
                    var dist = Math.Sqrt(dx * dx + dy * dy);
                    if (dist < 1e-12) continue;
                    var res = dist - radius;
                    var ar = Math.Abs(res);
                    double w;
                    if (useHuber) w = ar <= cScale ? 1.0 : cScale / ar;
                    else { var u = ar / cScale; w = u < 1.0 ? Math.Pow(1.0 - u * u, 2) : 0.0; }
                    if (w <= 0) continue;
                    sw += w;
                    var j0 = -dx / dist; var j1 = -dy / dist; var j2 = -1.0;
                    a00 += w * j0 * j0; a01 += w * j0 * j1; a02 += w * j0 * j2;
                    a11 += w * j1 * j1; a12 += w * j1 * j2; a22 += w * j2 * j2;
                    b0 -= w * j0 * res; b1 -= w * j1 * res; b2 -= w * j2 * res;
                }

                // Fallback to Huber weighting if Tukey zeroed out all points
                if (sw <= 1e-9 && !useHuber)
                {
                    useHuber = true;
                    cScale = Math.Max(1e-6, effOutlier * 0.5);
                    a00 = a01 = a02 = a11 = a12 = a22 = b0 = b1 = b2 = 0;
                    for (var k = 0; k < n; k++)
                    {
                        var dx = pts[k].X - center.X; var dy = pts[k].Y - center.Y;
                        var dist = Math.Sqrt(dx * dx + dy * dy);
                        if (dist < 1e-12) continue;
                        var res = dist - radius;
                        var ar = Math.Abs(res);
                        var w = ar <= cScale ? 1.0 : cScale / ar;
                        var j0 = -dx / dist; var j1 = -dy / dist; var j2 = -1.0;
                        a00 += w * j0 * j0; a01 += w * j0 * j1; a02 += w * j0 * j2;
                        a11 += w * j1 * j1; a12 += w * j1 * j2; a22 += w * j2 * j2;
                        b0 -= w * j0 * res; b1 -= w * j1 * res; b2 -= w * j2 * res;
                    }
                }

                var curLoss = EvalRobustLoss(center, radius, cScale, useHuber);
                var accepted = false;
                double stepMag = 0;
                for (var attempt = 0; attempt < 6; attempt++)
                {
                    var d0 = Math.Max(1e-6, a00) * lambda;
                    var d1 = Math.Max(1e-6, a11) * lambda;
                    var d2 = Math.Max(1e-6, a22) * lambda;
                    if (TrySolve3x3(a00 + d0, a01, a02, a11 + d1, a12, a22 + d2, b0, b1, b2, out var dcx, out var dcy, out var dr) &&
                        double.IsFinite(dcx) && double.IsFinite(dcy) && double.IsFinite(dr) && radius + dr > 1e-6)
                    {
                        var candC = new ImagePoint(center.X + dcx, center.Y + dcy);
                        var candR = radius + dr;
                        var candLoss = EvalRobustLoss(candC, candR, cScale, useHuber);
                        if (candLoss <= curLoss + 1e-12)
                        {
                            center = candC;
                            radius = candR;
                            stepMag = Math.Abs(dcx) + Math.Abs(dcy) + Math.Abs(dr);
                            lambda = Math.Max(1e-7, lambda * 0.3);
                            accepted = true;
                            break;
                        }
                    }
                    lambda = Math.Min(1e6, lambda * 5.0);
                }
                if (!accepted || stepMag < convEps) break;
            }

            var order = Enumerable.Range(0, n)
                .OrderBy(k => Math.Abs(Distance(pts[k], center) - radius))
                .ToList();
            var keep = new HashSet<int>();
            for (var rank = 0; rank < order.Count; rank++)
            {
                var idx = order[rank];
                if (rank < maxKeep && (Math.Abs(Distance(pts[idx], center) - radius) <= effOutlier || keep.Count < 5))
                    keep.Add(idx);
            }
            var inliers = new List<ImagePoint>(keep.Count);
            var outliers = new List<ImagePoint>(n - keep.Count);
            for (var k = 0; k < n; k++)
            {
                mask[k] = keep.Contains(k);
                if (mask[k]) inliers.Add(pts[k]);
                else outliers.Add(pts[k]);
            }
            if (isFullCircle && initRadius > 0 && (inliers.Count < minFullConsensus || CountInlierQuadrants(inliers, center) < 3))
            {
                Array.Fill(mask, true);
                return (new List<ImagePoint>(pts), [], initCenter, initRadius, mask);
            }
            return (inliers, outliers, center, radius, mask);
        }

        // RANSAC iterative inlier refinement with exact index-set convergence
        HashSet<int>? prevKeep = null;
        var active = new List<ImagePoint>(pts);
        var rejected = new List<ImagePoint>();
        for (var iter = 0; iter < 6; iter++)
        {
            if (radius <= 0) break;
            var order = Enumerable.Range(0, n)
                .OrderBy(k => Math.Abs(Distance(pts[k], center) - radius))
                .ToList();
            var keep = new HashSet<int>();
            for (var rank = 0; rank < order.Count; rank++)
            {
                var idx = order[rank];
                if (rank < maxKeep && (Math.Abs(Distance(pts[idx], center) - radius) <= effOutlier || keep.Count < 5))
                    keep.Add(idx);
            }
            var same = prevKeep is not null && keep.SetEquals(prevKeep);
            prevKeep = keep;
            active = new List<ImagePoint>(keep.Count);
            rejected = new List<ImagePoint>(n - keep.Count);
            for (var k = 0; k < n; k++)
            {
                mask[k] = keep.Contains(k);
                if (mask[k]) active.Add(pts[k]);
                else rejected.Add(pts[k]);
            }
            if (isFullCircle && (active.Count < minFullConsensus || CountInlierQuadrants(active, center) < 3))
                break;
            if (active.Count >= 5)
            {
                using var contour = PrecisionContour(active);
                O.FitCircleContourXld(contour, "geometric", out var cr, out var cc, out var rad, out _, out _);
                if (double.IsFinite(cr) && double.IsFinite(cc) && double.IsFinite(rad) && rad > 0)
                {
                    center = new(cc, cr);
                    radius = rad;
                }
            }
            if (same) break;
        }
        // Prevent full-circle RANSAC from discarding >50% of a non-circular (e.g. elliptical) contour to chase a 1-sided osculating circle
        if (isFullCircle && initRadius > 0 && (active.Count < minFullConsensus || CountInlierQuadrants(active, center) < 3))
        {
            Array.Fill(mask, true);
            return (new List<ImagePoint>(pts), [], initCenter, initRadius, mask);
        }
        return (active, rejected, center, radius, mask);
    }

    private static bool TryCircumcircle(ImagePoint p1, ImagePoint p2, ImagePoint p3, out double cx, out double cy, out double r)
    {
        cx = cy = r = 0;
        var d = 2.0 * (p1.X * (p2.Y - p3.Y) + p2.X * (p3.Y - p1.Y) + p3.X * (p1.Y - p2.Y));
        if (!double.IsFinite(d) || Math.Abs(d) < 1e-12) return false;
        var a1 = p1.X * p1.X + p1.Y * p1.Y;
        var a2 = p2.X * p2.X + p2.Y * p2.Y;
        var a3 = p3.X * p3.X + p3.Y * p3.Y;
        cx = (a1 * (p2.Y - p3.Y) + a2 * (p3.Y - p1.Y) + a3 * (p1.Y - p2.Y)) / d;
        cy = (a1 * (p3.X - p2.X) + a2 * (p1.X - p3.X) + a3 * (p2.X - p1.X)) / d;
        r = Math.Sqrt((p1.X - cx) * (p1.X - cx) + (p1.Y - cy) * (p1.Y - cy));
        return double.IsFinite(cx) && double.IsFinite(cy) && double.IsFinite(r) && r is >= 1e-6 and <= 1e7;
    }

    private static bool TrySolve3x3(double a00, double a01, double a02, double a11, double a12, double a22,
        double b0, double b1, double b2, out double x0, out double x1, out double x2)
    {
        x0 = x1 = x2 = 0;
        var det = a00 * (a11 * a22 - a12 * a12) - a01 * (a01 * a22 - a12 * a02) + a02 * (a01 * a12 - a11 * a02);
        if (Math.Abs(det) < 1e-12) return false;
        x0 = (b0 * (a11 * a22 - a12 * a12) - a01 * (b1 * a22 - a12 * b2) + a02 * (b1 * a12 - a11 * b2)) / det;
        x1 = (a00 * (b1 * a22 - a12 * b2) - b0 * (a01 * a22 - a12 * a02) + a02 * (a01 * b2 - b1 * a02)) / det;
        x2 = (a00 * (a11 * b2 - b1 * a12) - a01 * (a01 * b2 - b1 * a02) + b0 * (a01 * a12 - a11 * a02)) / det;
        return true;
    }

    /// <summary>Samples the middle caliper's grayscale profile, gradient strength curve, and native MeasurePos peaks for the live Edge Strength Chart.</summary>
    public Task<EdgeProfileData?> SampleEdgeProfileAsync(string imagePath, MeasurementItem item)
    {
        var snapshot = ProgramStorage.Snapshot(new MeasurementProgram { Items = [item] }).Items[0];
        var fullPath = Path.GetFullPath(imagePath);
        return Schedule(() => SampleEdgeProfile(fullPath, snapshot));
    }

    private static EdgeProfileData? SampleEdgeProfile(string imagePath, MeasurementItem item)
    {
        if (item.Kind is not (MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc)) return null;
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath)) return null;

        using var image = ReadGrayImage(imagePath);
        O.GetImageSize(image, out var wLong, out var hLong);
        int width = checked((int)wLong), height = checked((int)hLong);

        var roi = item.Roi;
        var sw = Math.Clamp(roi.SearchWidth, 2, 200);
        var calW = Math.Clamp(item.CaliperWidth <= 0 ? 2.0 : item.CaliperWidth, 0.5, 50);
        var sigma = Math.Clamp(item.EdgeSigma <= 0 ? 1.0 : item.EdgeSigma, 0.4, 10);
        var threshold = item.EdgeThreshold <= 0 ? 20.0 : item.EdgeThreshold;
        var polarity = item.EdgeTransition is "positive" or "negative" ? item.EdgeTransition : "all";
        var select = string.IsNullOrEmpty(item.MeasureSelect) ? "all" : item.MeasureSelect;

        ImagePoint center;
        double nx, ny;
        if (item.Kind == MeasurementKind.Line)
        {
            var dx = roi.X2 - roi.X1; var dy = roi.Y2 - roi.Y1;
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 4) return null;
            center = new((roi.X1 + roi.X2) * 0.5, (roi.Y1 + roi.Y2) * 0.5);
            nx = -dy / len; ny = dx / len;
        }
        else
        {
            if (roi.Radius < 3) return null;
            var deg = item.Kind == MeasurementKind.Arc ? (roi.StartAngleDegrees + roi.EndAngleDegrees) * 0.5 : 0.0;
            var rad = deg * Math.PI / 180.0;
            nx = Math.Cos(rad); ny = -Math.Sin(rad);
            center = new(roi.CenterX + roi.Radius * nx, roi.CenterY + roi.Radius * ny);
        }

        // Sample grayscale along [-sw, +sw] (averaging 3 parallel strips along tangent)
        var tx = -ny; var ty = nx;
        var step = sw <= 25 ? 0.5 : sw / 50.0;
        var count = Math.Clamp((int)Math.Round(2 * sw / step) + 1, 17, 161);
        var offsets = new double[count];
        var rows = new long[count * 3];
        var cols = new long[count * 3];
        var stripOff = Math.Min(calW, 2.0);

        for (var i = 0; i < count; i++)
        {
            var off = -sw + (2 * sw) * i / (count - 1);
            offsets[i] = off;
            var bx = center.X + off * nx;
            var by = center.Y + off * ny;
            for (var s = -1; s <= 1; s++)
            {
                var idx = i * 3 + (s + 1);
                cols[idx] = (long)Math.Clamp(Math.Round(bx + s * stripOff * tx), 0, width - 1);
                rows[idx] = (long)Math.Clamp(Math.Round(by + s * stripOff * ty), 0, height - 1);
            }
        }

        var grays = new double[count];
        using (var rt = Integers(rows))
        using (var ct = Integers(cols))
        {
            O.GetGrayval(image, rt, ct, out var vals);
            using (vals)
            {
                for (var i = 0; i < count; i++)
                    grays[i] = (vals.GetDouble(i * 3) + vals.GetDouble(i * 3 + 1) + vals.GetDouble(i * 3 + 2)) / 3.0;
            }
        }

        // Compute 1D Gaussian-smoothed central derivative magnitude matching QiVision sigma
        var dxStep = (2 * sw) / (count - 1);
        var sigSamples = Math.Max(0.8, sigma / dxStep);
        var kRad = Math.Clamp((int)Math.Ceiling(sigSamples * 3), 1, 18);
        var kernel = new double[kRad * 2 + 1];
        double kSum = 0;
        for (var k = -kRad; k <= kRad; k++)
        {
            var v = Math.Exp(-0.5 * (k * k) / (sigSamples * sigSamples));
            kernel[k + kRad] = v;
            kSum += v;
        }
        var smoothed = new double[count];
        for (var i = 0; i < count; i++)
        {
            double acc = 0;
            for (var k = -kRad; k <= kRad; k++)
                acc += grays[Math.Clamp(i + k, 0, count - 1)] * kernel[k + kRad];
            smoothed[i] = acc / kSum;
        }
        var strengths = new double[count];
        var gain = Math.Sqrt(2 * Math.PI) * sigma;
        for (var i = 1; i < count - 1; i++)
            strengths[i] = Math.Abs(smoothed[i + 1] - smoothed[i - 1]) / (2 * dxStep) * gain;
        strengths[0] = strengths[1];
        strengths[^1] = strengths[^2];

        // Query exact native QiVision MeasurePos peaks on this middle caliper
        var peaks = new List<EdgeProfilePeak>();
        if (ProfileRectangleFits(center, nx, ny, sw, calW, width, height))
        {
            O.GenMeasureRectangle2(center.Y, center.X, Math.Atan2(-ny, nx), sw, calW, width, height, "bilinear", out var handle);
            using (handle)
            {
                O.MeasurePos(image, handle, sigma, Math.Max(2.0, threshold * 0.5), polarity, "all", out var pr, out var pc, out var pa, out var pd);
                using (pr) using (pc) using (pa) using (pd)
                {
                    var above = new List<(double Off, double Amp, bool Pos)>();
                    for (var j = 0; j < pr.Count; j++)
                    {
                        var off = (pc.GetDouble(j) - center.X) * nx + (pr.GetDouble(j) - center.Y) * ny;
                        var amp = pa.GetDouble(j);
                        var absAmp = Math.Abs(amp);
                        if (absAmp >= threshold) above.Add((off, absAmp, amp >= 0));
                        else peaks.Add(new EdgeProfilePeak(off, absAmp, amp >= 0, false));
                    }
                    int winIdx = -1;
                    if (above.Count > 0)
                    {
                        winIdx = select switch
                        {
                            "first" => Enumerable.Range(0, above.Count).OrderBy(k => above[k].Off).First(),
                            "last" => Enumerable.Range(0, above.Count).OrderByDescending(k => above[k].Off).First(),
                            "nearest" => Enumerable.Range(0, above.Count).OrderBy(k => Math.Abs(above[k].Off)).First(),
                            "strongest" => Enumerable.Range(0, above.Count).OrderByDescending(k => above[k].Amp).First(),
                            _ => -2 // "all" -> all above threshold are selected
                        };
                    }
                    for (var k = 0; k < above.Count; k++)
                        peaks.Add(new EdgeProfilePeak(above[k].Off, above[k].Amp, above[k].Pos, winIdx == -2 || k == winIdx));
                }
            }
        }

        // Fine-align the continuous gradient waveform amplitude to QiVision MeasurePos peak scale
        if (peaks.Count > 0)
        {
            var topPeak = peaks.OrderByDescending(p => p.Strength).First();
            var idx = Math.Clamp((int)Math.Round((topPeak.OffsetPx + sw) / dxStep), 0, count - 1);
            double localMax = 0;
            for (var k = Math.Max(0, idx - 2); k <= Math.Min(count - 1, idx + 2); k++)
                localMax = Math.Max(localMax, strengths[k]);
            if (localMax > 1e-3 && topPeak.Strength > 1e-3)
            {
                var fineScale = Math.Clamp(topPeak.Strength / localMax, 0.5, 2.0);
                for (var i = 0; i < count; i++) strengths[i] *= fineScale;
            }
        }

        return new EdgeProfileData(sw, threshold, polarity, select, offsets, grays, strengths, peaks);
    }
}
