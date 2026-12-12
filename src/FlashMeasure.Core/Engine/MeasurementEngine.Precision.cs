using QiVision;
using O = QiVision.QOperatorSet;

namespace FlashMeasure.Core;

public sealed partial class MeasurementEngine
{
    private static void EvaluateMinimumZone(MeasurementItem item, ItemResult result,
        MeasurementItem source, ItemResult? previous, QImage image, Func<double, double, ImagePoint> transform,
        WorldConverter converter, int width, int height)
    {
        var straightness = item.Kind == MeasurementKind.Straightness;
        if (straightness ? !MeasurementCatalog.IsLineKind(source.Kind) :
            !(MeasurementCatalog.IsCircleKind(source.Kind) || MeasurementCatalog.IsArcKind(source.Kind)))
            throw new InvalidOperationException("最小区域评定需要引用对应的实测要素。");
        // F-P1-14: Never bypass a failed upstream element by silently re-sampling raw edges
        if (previous is null || previous.Verdict is not ("OK" or "NG" or "参考"))
            throw new InvalidOperationException($"最小区域评定引用的上游要素「{source.Name}」未测出，无法评定。");
        var reusePrevious = previous.EdgePoints.Count > 0 &&
                            (straightness ? source.Kind != MeasurementKind.Line : source.Kind is not (MeasurementKind.Circle or MeasurementKind.Arc));

        var samples = reusePrevious
            ? previous.EdgePoints
            : SamplePrecisionEdges(image, source, transform, width, height, false);
        var minimum = straightness ? 3 : 6;
        if (samples.Count < minimum)
            throw new InvalidOperationException($"最小区域评定至少需要 {minimum} 个有效测点。");

        var points = converter.Convert(samples);
        using var contour = PrecisionContour(points);
        result.EdgePoints = [.. samples];
        result.Unit = converter.Unit;
        if (straightness)
        {
            O.MinimumZoneStraightness(contour, out var lowerRow, out var lowerColumn,
                out var upperRow, out var upperColumn, out var normalRow, out var normalColumn, out var bandWidth);
            result.Value = bandWidth;
            var lower = new ImagePoint(lowerColumn, lowerRow);
            var upper = new ImagePoint(upperColumn, upperRow);
            var tx = -normalRow;
            var ty = normalColumn;
            var start = points.Min(p => (p.X - lower.X) * tx + (p.Y - lower.Y) * ty);
            var end = points.Max(p => (p.X - lower.X) * tx + (p.Y - lower.Y) * ty);
            var upperOffset = (upper.X - lower.X) * tx + (upper.Y - lower.Y) * ty;
            var first = converter.ImageFromWorld([Offset(lower, start), Offset(lower, end)]);
            var second = converter.ImageFromWorld([Offset(upper, start - upperOffset), Offset(upper, end - upperOffset)]);
            var meanLine = new List<ImagePoint>
            {
                new((first[0].X + second[0].X) * 0.5, (first[0].Y + second[0].Y) * 0.5),
                new((first[1].X + second[1].X) * 0.5, (first[1].Y + second[1].Y) * 0.5)
            };
            result.Geometry = meanLine;
            result.SampleGeometry = [first, second];
            result.EvaluationMethod = "最小区域直线度（MZ）";
            ImagePoint Offset(ImagePoint point, double distance) => new(point.X + distance * tx, point.Y + distance * ty);
        }
        else
        {
            O.MinimumZoneRoundness(contour, out var row, out var column,
                out var innerRadius, out var outerRadius, out var bandWidth);
            result.Value = bandWidth;
            var meanRadius = (innerRadius + outerRadius) * 0.5;
            SetPrecisionCircle(result, converter, new(column, row), meanRadius);
            result.SampleGeometry =
            [
                ProjectCircle(converter, new(column, row), outerRadius),
                ProjectCircle(converter, new(column, row), innerRadius)
            ];
            result.EvaluationMethod = "最小区域圆度（MZ）";
        }
        result.Message = (source.Kind == MeasurementKind.Arc ? "圆弧采样 · " : "") + $"有效测点 {points.Count}";
    }

    private static void MeasureInscribedCircle(QImage image, MeasurementItem item, ItemResult result,
        Func<double, double, ImagePoint> transform, WorldConverter converter, int width, int height)
    {
        if (!double.IsFinite(item.MicAccuracy) || item.MicAccuracy <= 0)
            throw new ArgumentException("求解精度必须大于 0。");

        var samples = SamplePrecisionEdges(image, item, transform, width, height, true, "孔壁");
        var points = converter.Convert(samples);
        using var contour = PrecisionContour([.. points, points[0]]);
        O.MaximumInscribedCircleXld(contour, item.MicAccuracy, out var row, out var column,
            out var radius, out var upperRadius);
        result.Value = 2 * radius;
        result.ValueUpperBound = 2 * upperRadius;
        result.Unit = converter.Unit;
        result.EdgePoints = samples;
        SetPrecisionCircle(result, converter, new(column, row), radius);
        result.EvaluationMethod = "亚像素最大内切圆（MIC）";
    }

    private static void MeasureCircumscribedCircle(QImage image, MeasurementItem item, ItemResult result,
        Func<double, double, ImagePoint> transform, WorldConverter converter, int width, int height)
    {
        var samples = SamplePrecisionEdges(image, item, transform, width, height, true, "外轮廓");
        var points = converter.Convert(samples);
        using var contour = PrecisionContour([.. points, points[0]]);
        O.SmallestCircleXld(contour, out var row, out var column, out var radius);
        if (!double.IsFinite(row) || !double.IsFinite(column) || !double.IsFinite(radius) || radius <= 0)
            throw new InvalidOperationException("最小外接圆求解失败，请检查外轮廓区域、极性与卡尺设置。");
        result.Value = 2 * radius;
        result.Unit = converter.Unit;
        result.EdgePoints = samples;
        SetPrecisionCircle(result, converter, new(column, row), radius);
        result.EvaluationMethod = "亚像素最小外接圆（MCC）";
        result.Message = $"外轮廓测点 {points.Count} · 最小外接圆直径 {result.Value:0.####} {converter.Unit}";
    }

    private static List<ImagePoint> SamplePrecisionEdges(QImage image, MeasurementItem source,
        Func<double, double, ImagePoint> transform, int width, int height, bool closedHole, string wallLabel = "孔壁")
    {
        var roi = source.Roi;
        var count = source.CaliperCount <= 0 ? 64 : source.CaliperCount;
        var halfWidth = source.CaliperWidth <= 0 ? 2.0 : source.CaliperWidth;
        var sigma = source.EdgeSigma <= 0 ? 1.0 : source.EdgeSigma;
        var select = string.IsNullOrEmpty(source.MeasureSelect) ? "all" : source.MeasureSelect;
        var coverage = source.MinCoverage < 0 ? .35 : source.MinCoverage;
        var threshold = source.EdgeThreshold;
        if (count is < 4 or > 512 || !double.IsFinite(halfWidth) || halfWidth is < .5 or > 50 ||
            !double.IsFinite(sigma) || sigma is < .4 or > 10 ||
            !double.IsFinite(roi.SearchWidth) || roi.SearchWidth is < 2 or > 200 ||
            !double.IsFinite(threshold) || threshold <= 0 ||
            (!closedHole && (!double.IsFinite(coverage) || coverage is < 0 or > 1)) ||
            select is not ("all" or "first" or "last" or "nearest" or "strongest") || source.EdgeTransition is not ("all" or "positive" or "negative"))
            throw new ArgumentException("精密评定的卡尺参数无效。");

        if (closedHole && count < 8) throw new ArgumentException($"精密闭合圆评定至少需要 8 道卡尺。");
        var masks = BuildTransformedMasks(source, transform);
        var samples = new List<ImagePoint>(count);
        var hits = 0;
        var maskedCalipers = 0;
        var holePolarity = 0;
        var searchWidth = roi.SearchWidth;
        if (source.Kind == MeasurementKind.Line)
        {
            var a = transform(roi.X1, roi.Y1);
            var b = transform(roi.X2, roi.Y2);
            var length = Distance(a, b);
            if (!double.IsFinite(length) || length < 8) throw new ArgumentException("直线测量区域至少长 8 px。");
            searchWidth = TransformSearchWidth(roi, transform);
            CheckEnvelope(a, searchWidth + 3, width, height);
            CheckEnvelope(b, searchWidth + 3, width, height);
            var nx = (a.Y - b.Y) / length;
            var ny = (b.X - a.X) / length;
            for (var i = 0; i < count; i++)
            {
                var t = CaliperLineT(i, count, length, halfWidth);
                Read(new(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y)), nx, ny);
            }
        }
        else
        {
            var center = transform(roi.CenterX, roi.CenterY);
            if (!double.IsFinite(roi.Radius) || roi.Radius < 3)
                throw new ArgumentException("圆半径至少为 3 px。");
            var (scaledRadius, scaledSw, _) = TransformCircularRoi(roi, transform);
            searchWidth = scaledSw;
            if (!double.IsFinite(scaledRadius) || scaledRadius < 3)
                throw new ArgumentException("缩放后的圆半径至少为 3 px。");
            if (closedHole && scaledRadius <= searchWidth)
                throw new ArgumentException($"{wallLabel}搜索半宽须小于圆形区域半径。");

            var initial = source.Kind == MeasurementKind.Arc ? roi.StartAngleDegrees * Math.PI / 180 : 0;
            var span = source.Kind == MeasurementKind.Arc
                ? (roi.EndAngleDegrees - roi.StartAngleDegrees) * Math.PI / 180
                : Math.Tau;
            if (!double.IsFinite(span) || span <= 0 || span > Math.Tau)
                throw new ArgumentException("圆弧范围须大于 0° 且不超过 360°。");
            var start = transform(roi.CenterX + roi.Radius * Math.Cos(initial),
                roi.CenterY - roi.Radius * Math.Sin(initial));
            var angle = Math.Atan2(center.Y - start.Y, start.X - center.X);
            if (source.Kind == MeasurementKind.Arc)
                CheckArcEnvelope(center, scaledRadius, angle, span, searchWidth + 3, width, height);
            else
                CheckEnvelope(center, scaledRadius + searchWidth + 3, width, height);
            for (var i = 0; i < count; i++)
            {
                var theta = CaliperArcAngle(i, count, angle, span, scaledRadius, halfWidth);
                var nx = Math.Cos(theta);
                var ny = -Math.Sin(theta);
                Read(new(center.X + scaledRadius * nx, center.Y + scaledRadius * ny), nx, ny);
            }
        }

        if (closedHole)
        {
            if (maskedCalipers > 0)
                throw new InvalidOperationException($"{wallLabel}包含被屏蔽区域（{maskedCalipers}/{count} 道卡尺），无法进行完整闭合{wallLabel}评定；请清除屏蔽区或改用普通圆拟合。");
            if (hits != count || samples.Count < 8)
                throw new InvalidOperationException($"{wallLabel}未完整测得（{hits}/{count} 道卡尺）。请调整区域、极性或卡尺数量后复测。");
            return samples;
        }

        var effectiveCount = Math.Max(1, count - maskedCalipers);
        if (hits < Math.Ceiling(effectiveCount * coverage))
            throw new InvalidOperationException($"有效卡尺覆盖率不足（{hits}/{effectiveCount}）。");
        return samples;

        void Read(ImagePoint center, double nx, double ny)
        {
            if (!ProfileRectangleFits(center, nx, ny, searchWidth, halfWidth, width, height)) return;
            O.GenMeasureRectangle2(center.Y, center.X, Math.Atan2(-ny, nx), searchWidth,
                halfWidth, width, height, "bilinear", out var handle);
            using (handle)
            {
                var sdkSelect = (masks.Count > 0 || select is "nearest" or "strongest") ? "all" : select;
                O.MeasurePos(image, handle, sigma, threshold, source.EdgeTransition, sdkSelect,
                    out var rows, out var columns, out var amplitudes, out var distances);
                using (rows) using (columns) using (amplitudes) using (distances)
                {
                    if (rows.Count != columns.Count || rows.Count != amplitudes.Count)
                        throw new InvalidDataException("SDK 卡尺输出数量不一致。");
                    if (rows.Count == 0)
                    {
                        if (IsPointMasked(center, masks)) maskedCalipers++;
                        return;
                    }
                    var unmaskedIdx = new List<int>(rows.Count);
                    for (var j = 0; j < rows.Count; j++)
                        if (!IsPointMasked(new ImagePoint(columns.GetDouble(j), rows.GetDouble(j)), masks)) unmaskedIdx.Add(j);
                    if (unmaskedIdx.Count == 0) { maskedCalipers++; return; }
                    if (select == "first" && unmaskedIdx.Count > 1)
                        unmaskedIdx = [unmaskedIdx[0]];
                    else if (select == "last" && unmaskedIdx.Count > 1)
                        unmaskedIdx = [unmaskedIdx[^1]];
                    else if (select == "nearest" && unmaskedIdx.Count > 1)
                    {
                        var best = unmaskedIdx.OrderBy(j => Math.Abs((columns.GetDouble(j) - center.X) * nx + (rows.GetDouble(j) - center.Y) * ny)).First();
                        unmaskedIdx = [best];
                    }
                    else if (select == "strongest" && unmaskedIdx.Count > 1)
                    {
                        var best = unmaskedIdx.OrderByDescending(j => Math.Abs(amplitudes.GetDouble(j))).First();
                        unmaskedIdx = [best];
                    }
                    if (closedHole)
                    {
                        if (unmaskedIdx.Count != 1)
                            throw new InvalidOperationException("卡尺测得多个候选孔壁。请选择孔壁极性或首/末边缘后复测。");
                        var polarity = Math.Sign(amplitudes.GetDouble(unmaskedIdx[0]));
                        if (holePolarity != 0 && holePolarity != polarity)
                            throw new InvalidOperationException("一周孔壁极性不一致，无法确认完整闭合轮廓。");
                        holePolarity = polarity;
                    }
                    hits++;
                    foreach (var j in unmaskedIdx)
                        samples.Add(new(columns.GetDouble(j), rows.GetDouble(j)));
                }
            }
        }
    }

    private static QContour PrecisionContour(List<ImagePoint> points)
    {
        using var rows = Numbers(points.Select(p => p.Y).ToArray());
        using var columns = Numbers(points.Select(p => p.X).ToArray());
        O.GenContourPolygonXld(out var contour, rows, columns);
        return contour;
    }

    private static void SetPrecisionCircle(ItemResult result, WorldConverter converter, ImagePoint center, double radius)
    {
        result.Geometry = converter.ImageFromWorld([center]);
        result.DisplayContour = ProjectCircle(converter, center, radius);
        result.Radius = Distance(result.Geometry[0], result.DisplayContour[0]);
    }

    private static List<ImagePoint> ProjectCircle(WorldConverter converter, ImagePoint center, double radius) =>
        converter.ImageFromWorld(Enumerable.Range(0, 97).Select(i =>
        {
            var angle = Math.Tau * i / 96;
            return new ImagePoint(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle));
        }).ToList());
}
