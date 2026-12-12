using System.Globalization;
using System.Text;

namespace FlashMeasure.Core;

/// <summary>instrument layout spec: Exports measured geometric entities &amp; contours to standard ASCII AutoCAD DXF (R12/R2000 compatible).</summary>
public static class DxfExporter
{
    public static int ExportRunToDxf(RunResult run, MeasurementProgram? program, string path, bool flipYForCad = true)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (run.Items.Count == 0) throw new InvalidOperationException("尚无测量结果可供 DXF 导出。");

        var cal = program?.Calibration ?? new CalibrationSettings { Method = "none", Unit = run.Unit };
        using var camConverter = cal.Method == "camera" ? new MeasurementEngine.WorldConverter(cal) : null;
        var converter = camConverter is not null
            ? (Func<ImagePoint, ImagePoint>)(pt => camConverter.Convert([pt])[0])
            : CreateWorldTransform(cal);
        var heightRef = run.ImageHeight > 0 ? run.ImageHeight : 1024;
        var probeCx = run.ImageWidth > 0 ? run.ImageWidth * 0.5 : 320.0;
        var probeCy = run.ImageHeight > 0 ? run.ImageHeight * 0.5 : 240.0;
        var worldYIsDown = cal.Method == "none"
            || (converter(new ImagePoint(probeCx, probeCy + 10.0)).Y - converter(new ImagePoint(probeCx, probeCy)).Y) >= 0;
        ImagePoint ToCad(ImagePoint img)
        {
            var w = converter(img);
            if (!flipYForCad) return w;
            if (cal.Method == "none") return new ImagePoint(w.X, heightRef - w.Y);
            return worldYIsDown ? new ImagePoint(w.X, -w.Y) : w;
        }
        static string F(double v) => (double.IsFinite(v) ? v : 0).ToString("0.######", CultureInfo.InvariantCulture);

        var sb = new StringBuilder();
        sb.AppendLine("0").AppendLine("SECTION").AppendLine("2").AppendLine("HEADER");
        sb.AppendLine("9").AppendLine("$ACADVER").AppendLine("1").AppendLine("AC1009");
        sb.AppendLine("9").AppendLine("$INSUNITS").AppendLine("70").AppendLine(run.Unit == "mm" ? "4" : "0");
        sb.AppendLine("0").AppendLine("ENDSEC");
        sb.AppendLine("0").AppendLine("SECTION").AppendLine("2").AppendLine("ENTITIES");

        var hiddenLayers = program?.HiddenLayers is { Count: > 0 } hl
            ? new HashSet<string>(hl, StringComparer.Ordinal)
            : null;
        var progById = program?.Items.ToDictionary(x => x.Id, StringComparer.Ordinal);

        var entityCount = 0;
        foreach (var (_, wpPrefix, item) in MeasurementCatalog.EnumerateAllItems(run))
        {
            if (item.Verdict == "未测出") continue;
            MeasurementItem? progItem = null;
            if (progById is not null && progById.TryGetValue(item.ItemId, out progItem))
            {
                var itemLayer = string.IsNullOrWhiteSpace(progItem.Layer) ? "默认图层" : progItem.Layer;
                if (hiddenLayers is not null && hiddenLayers.Contains(itemLayer)) continue;
            }
            var layer = SanitizeLayer(wpPrefix + item.Name);

            if (MeasurementCatalog.IsLineKind(item.Kind) || item.Kind == MeasurementKind.Chamfer)
            {
                if (item.Geometry.Count >= 2)
                {
                    var p1 = ToCad(item.Geometry[0]);
                    var p2 = ToCad(item.Geometry[1]);
                    WriteLine(sb, layer, p1, p2);
                    entityCount++;
                }
            }
            else if (MeasurementCatalog.IsCircleKind(item.Kind))
            {
                if (item.Geometry.Count >= 1 && item.Radius > 0)
                {
                    var c = ToCad(item.Geometry[0]);
                    double rad;
                    if (cal.Method != "none" && progItem is not null && item.Kind != MeasurementKind.CircularPitch &&
                        item.Value is double wVal && double.IsFinite(wVal) && wVal > 0 &&
                        string.Equals(item.Unit, run.Unit, StringComparison.OrdinalIgnoreCase))
                    {
                        rad = progItem.ValueMode == "radius" ? wVal : wVal * 0.5;
                    }
                    else
                    {
                        var edgeX = ToCad(new ImagePoint(item.Geometry[0].X + item.Radius, item.Geometry[0].Y));
                        var edgeY = ToCad(new ImagePoint(item.Geometry[0].X, item.Geometry[0].Y + item.Radius));
                        rad = 0.5 * (double.Hypot(edgeX.X - c.X, edgeX.Y - c.Y) + double.Hypot(edgeY.X - c.X, edgeY.Y - c.Y));
                    }
                    if (rad > 1e-6)
                    {
                        WriteCircle(sb, layer, c, rad);
                        entityCount++;
                    }
                }
            }
            else if (MeasurementCatalog.IsArcKind(item.Kind))
            {
                if (item.Geometry.Count >= 1 && item.Radius > 0)
                {
                    var cImg = item.Geometry[0];
                    var c = ToCad(cImg);
                    var sImgDeg = item.StartAngleDegrees;
                    var eImgDeg = item.EndAngleDegrees;
                    while (eImgDeg <= sImgDeg) eImgDeg += 360.0;
                    var mImgDeg = 0.5 * (sImgDeg + eImgDeg);
                    ImagePoint ImgOnArc(double deg) => new(cImg.X + item.Radius * Math.Cos(deg * Math.PI / 180.0), cImg.Y - item.Radius * Math.Sin(deg * Math.PI / 180.0));
                    var pS = ToCad(ImgOnArc(sImgDeg));
                    var pM = ToCad(ImgOnArc(mImgDeg));
                    var pE = ToCad(ImgOnArc(eImgDeg));
                    double rad;
                    if (cal.Method != "none" && progItem is not null &&
                        progItem.ValueMode is not ("arc-length" or "sweep-angle") &&
                        item.Value is double wVal && double.IsFinite(wVal) && wVal > 0 &&
                        string.Equals(item.Unit, run.Unit, StringComparison.OrdinalIgnoreCase))
                    {
                        rad = progItem.ValueMode == "diameter" ? wVal * 0.5 : wVal;
                    }
                    else
                    {
                        rad = (double.Hypot(pS.X - c.X, pS.Y - c.Y) + double.Hypot(pM.X - c.X, pM.Y - c.Y) + double.Hypot(pE.X - c.X, pE.Y - c.Y)) / 3.0;
                    }
                    if (rad > 1e-6)
                    {
                        var a1 = NormDeg(Math.Atan2(pS.Y - c.Y, pS.X - c.X) * 180.0 / Math.PI);
                        var a2 = NormDeg(Math.Atan2(pM.Y - c.Y, pM.X - c.X) * 180.0 / Math.PI);
                        var a3 = NormDeg(Math.Atan2(pE.Y - c.Y, pE.X - c.X) * 180.0 / Math.PI);
                        var (sDeg, eDeg) = NormDeg(a2 - a1) <= NormDeg(a3 - a1) ? (a1, a3) : (a3, a1);
                        WriteArc(sb, layer, c, rad, sDeg, eDeg);
                        entityCount++;
                    }
                }
            }
            else if (item.Kind == MeasurementKind.EdgeWidth)
            {
                var pairs = item.SampleGeometry.Where(s => s.Count >= 2).ToList();
                if (pairs.Count >= 2)
                {
                    WriteR12Polyline(sb, layer, pairs.Select(s => ToCad(s[0])).ToList(), false);
                    WriteR12Polyline(sb, layer, pairs.Select(s => ToCad(s[1])).ToList(), false);
                    entityCount += 2;
                }
                else if (item.Geometry.Count >= 2)
                {
                    WriteLine(sb, layer, ToCad(item.Geometry[0]), ToCad(item.Geometry[1]));
                    entityCount++;
                }
            }
            else if (item.Kind is MeasurementKind.Slot or MeasurementKind.AreaPerimeter or MeasurementKind.Profile or MeasurementKind.Thread)
            {
                if (item.DisplayContours.Count > 0)
                {
                    var closed = item.Kind is MeasurementKind.Slot or MeasurementKind.AreaPerimeter;
                    foreach (var poly in item.DisplayContours)
                    {
                        if (poly.Count < 2) continue;
                        WriteR12Polyline(sb, layer, poly.Select(ToCad).ToList(), closed);
                        entityCount++;
                    }
                }
                else if (item.DisplayContour.Count >= 2)
                {
                    var pts = item.DisplayContour.Select(ToCad).ToList();
                    var closed = item.Kind is MeasurementKind.Slot or MeasurementKind.AreaPerimeter;
                    WriteR12Polyline(sb, layer, pts, closed);
                    entityCount++;
                }
            }
            else if (MeasurementCatalog.IsPointKind(item.Kind))
            {
                if (item.Geometry.Count >= 1)
                {
                    var p = ToCad(item.Geometry[0]);
                    sb.AppendLine("0").AppendLine("POINT").AppendLine("8").AppendLine(layer);
                    sb.AppendLine("10").AppendLine(F(p.X)).AppendLine("20").AppendLine(F(p.Y)).AppendLine("30").AppendLine("0");
                    entityCount++;
                }
            }
            else if (item.Kind is MeasurementKind.Distance or MeasurementKind.CircleCross && item.Geometry.Count >= 2)
            {
                WriteLine(sb, item.Kind == MeasurementKind.Distance ? "DIMENSIONS" : layer, ToCad(item.Geometry[0]), ToCad(item.Geometry[1]));
                entityCount++;
            }
        }

        sb.AppendLine("0").AppendLine("ENDSEC").AppendLine("0").AppendLine("EOF");
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return entityCount;

        static void WriteLine(StringBuilder s, string layer, ImagePoint a, ImagePoint b)
        {
            s.AppendLine("0").AppendLine("LINE").AppendLine("8").AppendLine(layer);
            s.AppendLine("10").AppendLine(F(a.X)).AppendLine("20").AppendLine(F(a.Y)).AppendLine("30").AppendLine("0");
            s.AppendLine("11").AppendLine(F(b.X)).AppendLine("21").AppendLine(F(b.Y)).AppendLine("31").AppendLine("0");
        }
        static void WriteCircle(StringBuilder s, string layer, ImagePoint c, double r)
        {
            s.AppendLine("0").AppendLine("CIRCLE").AppendLine("8").AppendLine(layer);
            s.AppendLine("10").AppendLine(F(c.X)).AppendLine("20").AppendLine(F(c.Y)).AppendLine("30").AppendLine("0");
            s.AppendLine("40").AppendLine(F(r));
        }
        static void WriteArc(StringBuilder s, string layer, ImagePoint c, double r, double sDeg, double eDeg)
        {
            s.AppendLine("0").AppendLine("ARC").AppendLine("8").AppendLine(layer);
            s.AppendLine("10").AppendLine(F(c.X)).AppendLine("20").AppendLine(F(c.Y)).AppendLine("30").AppendLine("0");
            s.AppendLine("40").AppendLine(F(r));
            s.AppendLine("50").AppendLine(F(sDeg)).AppendLine("51").AppendLine(F(eDeg));
        }
        static void WriteR12Polyline(StringBuilder s, string layer, List<ImagePoint> pts, bool closed)
        {
            s.AppendLine("0").AppendLine("POLYLINE").AppendLine("8").AppendLine(layer);
            s.AppendLine("66").AppendLine("1");
            s.AppendLine("10").AppendLine("0").AppendLine("20").AppendLine("0").AppendLine("30").AppendLine("0");
            s.AppendLine("70").AppendLine(closed ? "1" : "0");
            foreach (var p in pts)
            {
                s.AppendLine("0").AppendLine("VERTEX").AppendLine("8").AppendLine(layer);
                s.AppendLine("10").AppendLine(F(p.X)).AppendLine("20").AppendLine(F(p.Y)).AppendLine("30").AppendLine("0");
            }
            s.AppendLine("0").AppendLine("SEQEND").AppendLine("8").AppendLine(layer);
        }
    }

    private static Func<ImagePoint, ImagePoint> CreateWorldTransform(CalibrationSettings cal)
    {
        if (cal.Method == "projective" && cal.ProjectiveMatrix is { Length: 9 } h)
        {
            return p =>
            {
                var denom = h[6] * p.Y + h[7] * p.X + h[8];
                if (Math.Abs(denom) < 1e-12) return p;
                var wy = (h[0] * p.Y + h[1] * p.X + h[2]) / denom;
                var wx = (h[3] * p.Y + h[4] * p.X + h[5]) / denom;
                return new ImagePoint(wx, wy);
            };
        }
        if (cal.Method == "affine" && cal.ImagePoints.Count >= 3 && cal.WorldPoints.Count == cal.ImagePoints.Count)
        {
            // Solve simple 2D affine least squares directly (pure managed, no SDK handle needed for export)
            if (TryFitAffine(cal.ImagePoints, cal.WorldPoints, out var m))
                return p => new ImagePoint(m[0] * p.X + m[1] * p.Y + m[2], m[3] * p.X + m[4] * p.Y + m[5]);
        }
        return p => p;
    }

    private static bool TryFitAffine(List<ImagePoint> src, List<ImagePoint> dst, out double[] coeffs)
    {
        coeffs = [1, 0, 0, 0, 1, 0];
        var n = src.Count;
        double sxx = 0, sxy = 0, sx = 0, syy = 0, sy = 0;
        double sxu = 0, syu = 0, su = 0, sxv = 0, syv = 0, sv = 0;
        for (var i = 0; i < n; i++)
        {
            double x = src[i].X, y = src[i].Y, u = dst[i].X, v = dst[i].Y;
            sxx += x * x; sxy += x * y; sx += x; syy += y * y; sy += y;
            sxu += x * u; syu += y * u; su += u; sxv += x * v; syv += y * v; sv += v;
        }
        if (!Solve3x3(sxx, sxy, sx, sxy, syy, sy, sx, sy, n, sxu, syu, su, out var a, out var b, out var c)) return false;
        if (!Solve3x3(sxx, sxy, sx, sxy, syy, sy, sx, sy, n, sxv, syv, sv, out var d, out var e, out var f)) return false;
        coeffs = [a, b, c, d, e, f];
        return true;
    }

    private static bool Solve3x3(double a11, double a12, double a13, double a21, double a22, double a23, double a31, double a32, double a33,
        double b1, double b2, double b3, out double x, out double y, out double z)
    {
        x = y = z = 0;
        double det = a11 * (a22 * a33 - a23 * a32) - a12 * (a21 * a33 - a23 * a31) + a13 * (a21 * a32 - a22 * a31);
        if (Math.Abs(det) < 1e-12) return false;
        x = (b1 * (a22 * a33 - a23 * a32) - a12 * (b2 * a33 - a23 * b3) + a13 * (b2 * a32 - a22 * b3)) / det;
        y = (a11 * (b2 * a33 - a23 * b3) - b1 * (a21 * a33 - a23 * a31) + a13 * (a21 * b3 - b2 * a31)) / det;
        z = (a11 * (a22 * b3 - b2 * a32) - a12 * (a21 * b3 - b2 * a31) + b1 * (a21 * a32 - a22 * a31)) / det;
        return double.IsFinite(x) && double.IsFinite(y) && double.IsFinite(z);
    }

    private static double NormDeg(double d) { d %= 360.0; return d < 0 ? d + 360.0 : d; }

    private static string SanitizeLayer(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "0";
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
            if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-') sb.Append(ch);
            else sb.Append('_');
        return sb.Length > 0 ? sb.ToString() : "0";
    }
}
