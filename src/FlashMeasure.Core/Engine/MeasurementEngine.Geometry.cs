using QiVision;
using O = QiVision.QOperatorSet;

namespace FlashMeasure.Core;

public sealed partial class MeasurementEngine
{
    /// <summary>instrument layout spec Geometric Tolerances evaluated in calibrated world (or px) coordinates.</summary>
    private static bool TryDeriveGeometricTolerance(
        MeasurementItem item, ItemResult result,
        ItemResult a, ItemResult? b, ItemResult? c,
        Func<(double X, double Y, double Angle)> getFrame,
        WorldConverter converter)
    {
        if (!MeasurementCatalog.IsGeometricTolerance(item.Kind)) return false;

        switch (item.Kind)
        {
            case MeasurementKind.Straightness:
            {
                if (!MeasurementCatalog.IsLineKind(a.Kind) || a.Geometry.Count != 2)
                    throw new InvalidOperationException("真直度必须引用直线要素。");
                if (a.EdgePoints.Count < 3)
                    throw new InvalidOperationException("真直度需要至少 3 个实际检测边缘点（请引用实测直线或中心线）。");
                var ptsW = converter.Convert(a.EdgePoints);
                // F-P2-09: Refit orthogonal TLS line directly on world-space points instead of projecting onto potentially distorted pixel-fitted endpoints
                ImagePoint wLine0, wLine1;
                if (!FitLineWithTangentSpan(ptsW, null, out wLine0, out wLine1))
                {
                    var fallbackW = converter.Convert(a.Geometry);
                    wLine0 = fallbackW[0];
                    wLine1 = fallbackW[1];
                }
                var dx = wLine1.X - wLine0.X;
                var dy = wLine1.Y - wLine0.Y;
                var len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-10) throw new InvalidOperationException("引用直线退化，无法计算真直度。");
                var nx = -dy / len;
                var ny = dx / len;
                var minD = double.PositiveInfinity;
                var maxD = double.NegativeInfinity;
                var minT = double.PositiveInfinity;
                var maxT = double.NegativeInfinity;
                var ux = dx / len;
                var uy = dy / len;
                foreach (var p in ptsW)
                {
                    var d = (p.X - wLine0.X) * nx + (p.Y - wLine0.Y) * ny;
                    var t = (p.X - wLine0.X) * ux + (p.Y - wLine0.Y) * uy;
                    if (d < minD) minD = d;
                    if (d > maxD) maxD = d;
                    if (t < minT) minT = t;
                    if (t > maxT) maxT = t;
                }
                result.Value = maxD - minD;
                result.Unit = converter.Unit;
                result.Geometry = converter.ImageFromWorld([wLine0, wLine1]);
                result.EdgePoints = [.. a.EdgePoints];
                if (double.IsFinite(minT) && double.IsFinite(maxT) && maxT > minT)
                {
                    ImagePoint BandPt(double t, double d) => new(wLine0.X + t * ux + d * nx, wLine0.Y + t * uy + d * ny);
                    result.SampleGeometry =
                    [
                        converter.ImageFromWorld([BandPt(minT, minD), BandPt(maxT, minD)]),
                        converter.ImageFromWorld([BandPt(minT, maxD), BandPt(maxT, maxD)])
                    ];
                }
                result.EvaluationMethod = "世界坐标 TLS 拟合直线法向残差峰谷差（非最小区域直线度 MZ）";
                result.Message = $"真直度 · {ptsW.Count} 个实测边缘点（世界坐标 TLS 拟合直线法向极差，非最小区域法）";
                return true;
            }
            case MeasurementKind.Circularity:
            {
                if (!MeasurementCatalog.IsCircleKind(a.Kind) && !MeasurementCatalog.IsArcKind(a.Kind))
                    throw new InvalidOperationException("真圆度必须引用圆或圆弧要素。");
                if (a.EdgePoints.Count < 6)
                    throw new InvalidOperationException("真圆度需要至少 6 个实际检测边缘点（请引用实测圆或圆弧）。");
                var ptsW = converter.Convert(a.EdgePoints);
                var centerW = converter.Convert([a.Geometry[0]])[0];
                var minR = double.PositiveInfinity;
                var maxR = double.NegativeInfinity;
                foreach (var p in ptsW)
                {
                    var r = Distance(p, centerW);
                    if (r < minR) minR = r;
                    if (r > maxR) maxR = r;
                }
                result.Value = maxR - minR;
                result.Unit = converter.Unit;
                result.Geometry = [.. a.Geometry];
                result.Radius = a.Radius;
                result.StartAngleDegrees = a.StartAngleDegrees;
                result.EndAngleDegrees = a.EndAngleDegrees;
                result.EdgePoints = [.. a.EdgePoints];
                if (double.IsFinite(minR) && double.IsFinite(maxR) && minR > 0 && maxR > 0)
                {
                    result.SampleGeometry =
                    [
                        ProjectCircle(converter, centerW, maxR),
                        ProjectCircle(converter, centerW, minR)
                    ];
                }
                result.EvaluationMethod = "拟合基准圆径向峰谷差（非最小区域圆度 MZ / 非最大内切圆 MIC）";
                result.Message = $"真圆度 · {ptsW.Count} 个实测边缘点（拟合基准圆径向极差，非最小区域法）";
                return true;
            }
            case MeasurementKind.Parallelism:
            case MeasurementKind.Perpendicularity:
            {
                if (!MeasurementCatalog.IsLineKind(a.Kind) || a.Geometry.Count != 2)
                    throw new InvalidOperationException("被测要素 A 必须为直线。");
                if (b is null || !MeasurementCatalog.IsLineKind(b.Kind) || b.Geometry.Count != 2)
                    throw new InvalidOperationException("基准要素 B 必须为直线。");
                var datumW = converter.Convert(b.Geometry);
                var bdx = datumW[1].X - datumW[0].X;
                var bdy = datumW[1].Y - datumW[0].Y;
                var blen = Math.Sqrt(bdx * bdx + bdy * bdy);
                if (blen < 1e-10) throw new InvalidOperationException("基准直线退化。");
                var ux = bdx / blen;
                var uy = bdy / blen;
                var sampleSrc = a.EdgePoints.Count >= 2 ? a.EdgePoints : a.Geometry;
                var ptsW = converter.Convert(sampleSrc);
                // Parallelism measures spread perpendicular to datum (-uy, ux);
                // Perpendicularity measures spread parallel to datum (ux, uy), i.e., perpendicular to a line 90° from datum.
                var axisX = item.Kind == MeasurementKind.Parallelism ? -uy : ux;
                var axisY = item.Kind == MeasurementKind.Parallelism ? ux : uy;
                var minP = double.PositiveInfinity;
                var maxP = double.NegativeInfinity;
                var minAlong = double.PositiveInfinity;
                var maxAlong = double.NegativeInfinity;
                // Along-zone unit vector perpendicular to evaluation axis
                var alongX = -axisY;
                var alongY = axisX;
                foreach (var p in ptsW)
                {
                    var proj = (p.X - datumW[0].X) * axisX + (p.Y - datumW[0].Y) * axisY;
                    var along = (p.X - datumW[0].X) * alongX + (p.Y - datumW[0].Y) * alongY;
                    if (proj < minP) minP = proj;
                    if (proj > maxP) maxP = proj;
                    if (along < minAlong) minAlong = along;
                    if (along > maxAlong) maxAlong = along;
                }
                result.Value = maxP - minP;
                result.Unit = converter.Unit;
                result.Geometry = [.. a.Geometry];
                result.EdgePoints = [.. a.EdgePoints];
                if (double.IsFinite(minAlong) && double.IsFinite(maxAlong) && maxAlong > minAlong)
                {
                    ImagePoint ZonePt(double al, double pr) => new(
                        datumW[0].X + al * alongX + pr * axisX,
                        datumW[0].Y + al * alongY + pr * axisY);
                    result.SampleGeometry =
                    [
                        converter.ImageFromWorld([ZonePt(minAlong, minP), ZonePt(maxAlong, minP)]),
                        converter.ImageFromWorld([ZonePt(minAlong, maxP), ZonePt(maxAlong, maxP)])
                    ];
                }
                var label = item.Kind == MeasurementKind.Parallelism ? "平行度" : "直角度";
                result.EvaluationMethod = $"基于拟合基准线「{b.Name}」的实测边缘点投影极差";
                result.Message = a.EdgePoints.Count >= 2 ? $"{label} · 相对「{b.Name}」({ptsW.Count} 点)" : $"{label} · 相对「{b.Name}」(构造线端点)";
                return true;
            }
            case MeasurementKind.Position:
            {
                if (!double.IsFinite(item.TargetX) || !double.IsFinite(item.TargetY))
                    throw new InvalidDataException("位置度理论坐标 (TargetX, TargetY) 必须为有限数字。");
                var frame = getFrame();
                var ptW = Center(converter.Convert(a.Geometry));
                var dx = ptW.X - frame.X;
                var dy = ptW.Y - frame.Y;
                var ax = dx * Math.Cos(frame.Angle) + dy * Math.Sin(frame.Angle);
                var ay = -dx * Math.Sin(frame.Angle) + dy * Math.Cos(frame.Angle);
                var radial = Math.Sqrt(Math.Pow(ax - item.TargetX, 2) + Math.Pow(ay - item.TargetY, 2));
                var isRadial = item.ValueMode == "radial";
                result.Value = isRadial ? radial : 2.0 * radial;
                result.Unit = converter.Unit;
                var actualImg = Center(a.Geometry);
                result.Geometry = [actualImg];
                var targetW = new ImagePoint(
                    frame.X + item.TargetX * Math.Cos(frame.Angle) - item.TargetY * Math.Sin(frame.Angle),
                    frame.Y + item.TargetX * Math.Sin(frame.Angle) + item.TargetY * Math.Cos(frame.Angle));
                var targetImg = converter.ImageFromWorld([targetW])[0];
                if (FinitePoint(targetImg) && Distance(actualImg, targetImg) > 1.5)
                    result.ExtensionLines = [[targetImg, actualImg]];
                result.DatumX = ax;
                result.DatumY = ay;
                result.Message = isRadial
                    ? $"位置度（半径偏移）· 理论 ({item.TargetX:0.###}, {item.TargetY:0.###})"
                    : $"位置度（∅ 2×径向偏移）· 理论 ({item.TargetX:0.###}, {item.TargetY:0.###})";
                return true;
            }
            case MeasurementKind.Concentricity:
            {
                if ((!MeasurementCatalog.IsCircleKind(a.Kind) && !MeasurementCatalog.IsArcKind(a.Kind)) ||
                    b is null || (!MeasurementCatalog.IsCircleKind(b.Kind) && !MeasurementCatalog.IsArcKind(b.Kind) && !MeasurementCatalog.IsPointKind(b.Kind)))
                    throw new InvalidOperationException("同心度要求被测要素 A 为圆/圆弧，基准 B 为圆/圆弧或点。");
                var caW = Center(converter.Convert(a.Geometry));
                var cbW = Center(converter.Convert(b.Geometry));
                var ecc = Distance(caW, cbW);
                result.Value = 2.0 * ecc;
                result.Unit = converter.Unit;
                result.Geometry = [Center(a.Geometry), Center(b.Geometry)];
                result.Message = $"同心度（∅ 2×偏心距 {ecc:0.####}）· 基准「{b.Name}」";
                return true;
            }
            case MeasurementKind.Symmetry:
            {
                if (item.ValueMode == "pair-to-datum")
                {
                    if (b is null || c is null || !MeasurementCatalog.IsLineKind(c.Kind) || c.Geometry.Count != 2)
                        throw new InvalidOperationException("双要素对称度需要 A、B 两个要素以及基准直线 C。");
                    var datumW = converter.Convert(c.Geometry);
                    var gaW = converter.Convert(a.Geometry);
                    var gbW = converter.Convert(b.Geometry);

                    ImagePoint worstMidW;
                    double maxOff;
                    if (gaW.Count == 2 && gbW.Count == 2)
                    {
                        // F-P1-20: Evaluate cross-section midpoints along the datum axis so tilted/skewed opposing slot walls are captured!
                        var dLen = Math.Max(1e-12, Distance(datumW[0], datumW[1]));
                        var ux = (datumW[1].X - datumW[0].X) / dLen;
                        var uy = (datumW[1].Y - datumW[0].Y) / dLen;
                        var ta0 = (gaW[0].X - datumW[0].X) * ux + (gaW[0].Y - datumW[0].Y) * uy;
                        var ta1 = (gaW[1].X - datumW[0].X) * ux + (gaW[1].Y - datumW[0].Y) * uy;
                        var tb0 = (gbW[0].X - datumW[0].X) * ux + (gbW[0].Y - datumW[0].Y) * uy;
                        var tb1 = (gbW[1].X - datumW[0].X) * ux + (gbW[1].Y - datumW[0].Y) * uy;
                        var aLo = Math.Min(ta0, ta1); var aHi = Math.Max(ta0, ta1);
                        var bLo = Math.Min(tb0, tb1); var bHi = Math.Max(tb0, tb1);
                        var ovLo = Math.Max(aLo, bLo);
                        var ovHi = Math.Min(aHi, bHi);

                        static bool TryPointAtDatumStation(ImagePoint p0, ImagePoint p1, ImagePoint d0, double dux, double duy, double station, out ImagePoint hit)
                        {
                            var s0 = (p0.X - d0.X) * dux + (p0.Y - d0.Y) * duy;
                            var s1 = (p1.X - d0.X) * dux + (p1.Y - d0.Y) * duy;
                            var ds = s1 - s0;
                            if (Math.Abs(ds) < 1e-9) { hit = new ImagePoint(0, 0); return false; }
                            var alpha = (station - s0) / ds;
                            hit = new ImagePoint(p0.X + alpha * (p1.X - p0.X), p0.Y + alpha * (p1.Y - p0.Y));
                            return true;
                        }

                        const int stations = 21;
                        maxOff = -1.0;
                        worstMidW = new ImagePoint((Center(gaW).X + Center(gbW).X) * 0.5, (Center(gaW).Y + Center(gbW).Y) * 0.5);
                        if (ovHi - ovLo > 1e-6)
                        {
                            for (var k = 0; k < stations; k++)
                            {
                                var st = ovLo + (ovHi - ovLo) * k / (stations - 1);
                                if (!TryPointAtDatumStation(gaW[0], gaW[1], datumW[0], ux, uy, st, out var pa) ||
                                    !TryPointAtDatumStation(gbW[0], gbW[1], datumW[0], ux, uy, st, out var pb))
                                    continue;
                                var mid = new ImagePoint(0.5 * (pa.X + pb.X), 0.5 * (pa.Y + pb.Y));
                                var off = PointToLinePerpDistance(mid, datumW[0], datumW[1]);
                                if (off > maxOff) { maxOff = off; worstMidW = mid; }
                            }
                            // Also evaluate actual edge-point pairs across datum bins so bowed slot walls are captured
                            if (a.EdgePoints.Count >= 5 && b.EdgePoints.Count >= 5)
                            {
                                var eaW = converter.Convert(a.EdgePoints);
                                var ebW = converter.Convert(b.EdgePoints);
                                var bins = Math.Clamp(Math.Min(eaW.Count, ebW.Count) / 2, 4, 16);
                                var binWidth = (ovHi - ovLo) / bins;
                                for (var bi = 0; bi < bins; bi++)
                                {
                                    var bStart = ovLo + bi * binWidth;
                                    var bEnd = bStart + binWidth + 1e-9;
                                    double sumAx = 0, sumAy = 0, sumBx = 0, sumBy = 0;
                                    int cntA = 0, cntB = 0;
                                    foreach (var p in eaW)
                                    {
                                        var s = (p.X - datumW[0].X) * ux + (p.Y - datumW[0].Y) * uy;
                                        if (s >= bStart && s <= bEnd) { sumAx += p.X; sumAy += p.Y; cntA++; }
                                    }
                                    foreach (var p in ebW)
                                    {
                                        var s = (p.X - datumW[0].X) * ux + (p.Y - datumW[0].Y) * uy;
                                        if (s >= bStart && s <= bEnd) { sumBx += p.X; sumBy += p.Y; cntB++; }
                                    }
                                    if (cntA > 0 && cntB > 0)
                                    {
                                        var mid = new ImagePoint(0.5 * (sumAx / cntA + sumBx / cntB), 0.5 * (sumAy / cntA + sumBy / cntB));
                                        var off = PointToLinePerpDistance(mid, datumW[0], datumW[1]);
                                        if (off > maxOff) { maxOff = off; worstMidW = mid; }
                                    }
                                }
                            }
                        }
                        if (maxOff < 0)
                        {
                            // Fallback when lines are perpendicular to datum: align orientations and pair stations
                            var bFlip = (gaW[1].X - gaW[0].X) * (gbW[1].X - gbW[0].X) + (gaW[1].Y - gaW[0].Y) * (gbW[1].Y - gbW[0].Y) < 0;
                            var b0 = bFlip ? gbW[1] : gbW[0];
                            var b1 = bFlip ? gbW[0] : gbW[1];
                            for (var k = 0; k < stations; k++)
                            {
                                var f = (double)k / (stations - 1);
                                var pa = new ImagePoint(gaW[0].X + f * (gaW[1].X - gaW[0].X), gaW[0].Y + f * (gaW[1].Y - gaW[0].Y));
                                var pb = new ImagePoint(b0.X + f * (b1.X - b0.X), b0.Y + f * (b1.Y - b0.Y));
                                var mid = new ImagePoint(0.5 * (pa.X + pb.X), 0.5 * (pa.Y + pb.Y));
                                var off = PointToLinePerpDistance(mid, datumW[0], datumW[1]);
                                if (off > maxOff) { maxOff = off; worstMidW = mid; }
                            }
                        }
                    }
                    else
                    {
                        var caW = Center(gaW);
                        var cbW = Center(gbW);
                        worstMidW = new ImagePoint((caW.X + cbW.X) / 2, (caW.Y + cbW.Y) / 2);
                        maxOff = PointToLinePerpDistance(worstMidW, datumW[0], datumW[1]);
                    }

                    result.Value = 2.0 * maxOff;
                    result.Unit = converter.Unit;
                    result.Geometry = [Center(a.Geometry), Center(b.Geometry)];
                    var footW = ProjectPointOnLine(worstMidW, datumW[0], datumW[1]);
                    var extPair = converter.ImageFromWorld([worstMidW, footW]);
                    if (Distance(extPair[0], extPair[1]) > 1.5)
                        result.ExtensionLines = [extPair];
                    result.Message = $"对称度（∅ 2×最大中心偏移）· 基准「{c.Name}」";
                    return true;
                }
                else
                {
                    if (b is null || !MeasurementCatalog.IsLineKind(b.Kind) || b.Geometry.Count != 2)
                        throw new InvalidOperationException("对称度基准 B 必须为直线或中心线。");
                    var datumW = converter.Convert(b.Geometry);
                    // Only evaluate EdgePoints for Line/Centerline features; for Circle/Arc/Point evaluate the derived center point (2× center eccentricity, NOT 2× radius!)
                    List<ImagePoint> sampleW;
                    if (MeasurementCatalog.IsLineKind(a.Kind))
                    {
                        var evalSrc = a.EdgePoints.Count >= 3 ? a.EdgePoints : a.Geometry;
                        sampleW = converter.Convert(evalSrc);
                    }
                    else
                    {
                        sampleW = [Center(converter.Convert(a.Geometry))];
                    }
                    ImagePoint worstPtW = sampleW[0];
                    var maxOff = -1.0;
                    foreach (var p in sampleW)
                    {
                        var off = PointToLinePerpDistance(p, datumW[0], datumW[1]);
                        if (off > maxOff) { maxOff = off; worstPtW = p; }
                    }
                    result.Value = 2.0 * maxOff;
                    result.Unit = converter.Unit;
                    result.Geometry = [.. a.Geometry];
                    var footW = ProjectPointOnLine(worstPtW, datumW[0], datumW[1]);
                    var extPair = converter.ImageFromWorld([worstPtW, footW]);
                    if (Distance(extPair[0], extPair[1]) > 1.5)
                        result.ExtensionLines = [extPair];
                    result.Message = $"对称度（∅ 2×最大中心偏移）· 基准「{b.Name}」";
                    return true;
                }
            }
            default:
                return false;
        }
    }

    private static ImagePoint ProjectPointOnLine(ImagePoint p, ImagePoint l0, ImagePoint l1)
    {
        var dx = l1.X - l0.X;
        var dy = l1.Y - l0.Y;
        var lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-18) return l0;
        var t = ((p.X - l0.X) * dx + (p.Y - l0.Y) * dy) / lenSq;
        return new ImagePoint(l0.X + t * dx, l0.Y + t * dy);
    }

    private static double PointToLinePerpDistance(ImagePoint p, ImagePoint l0, ImagePoint l1)
    {
        var dx = l1.X - l0.X;
        var dy = l1.Y - l0.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-10) throw new InvalidOperationException("基准直线退化。");
        return Math.Abs((p.X - l0.X) * (-dy) + (p.Y - l0.Y) * dx) / len;
    }
}
