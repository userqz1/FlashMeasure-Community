using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FlashMeasure.Core;

public sealed class DxfEntity
{
    public string Kind { get; set; } = "line"; // line | circle | arc | polyline
    public string Layer { get; set; } = "0";
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
    public double Radius { get; set; }
    public double StartAngleDeg { get; set; }
    public double EndAngleDeg { get; set; }
    public bool Closed { get; set; }
    public List<ImagePoint> Vertices { get; set; } = [];
}

/// <summary>Parsed DXF DIMENSION / TEXT / MTEXT annotation with decoded CAD symbols and nominal/tolerance values.</summary>
public sealed class DxfAnnotation
{
    public string Kind { get; set; } = "text"; // dimension | text | mtext
    public string Layer { get; set; } = "0";
    public string RawText { get; set; } = "";
    public string CleanText { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double? AnchorX { get; set; }
    public double? AnchorY { get; set; }
    public double? AnchorX2 { get; set; }
    public double? AnchorY2 { get; set; }
    public string FeatureHint { get; set; } = "generic"; // diameter | radius | linear | angle | general_tol | generic
    public double? Nominal { get; set; }
    public double? LowerTolerance { get; set; }
    public double? UpperTolerance { get; set; }
    public bool HasTolerance => LowerTolerance.HasValue || UpperTolerance.HasValue;
    public string ToleranceDisplay =>
        !HasTolerance ? "—"
        : (LowerTolerance.HasValue && UpperTolerance.HasValue && Math.Abs(UpperTolerance.Value + LowerTolerance.Value) < 1e-6 && UpperTolerance.Value > 0)
            ? $"±{UpperTolerance.Value:0.###}"
            : $"{(UpperTolerance ?? 0):+0.###;-0.###;0}/{(LowerTolerance ?? 0):+0.###;-0.###;0}";
}

/// <summary>Summary metadata for one DXF layer, including automatic non-contour heuristic classification.</summary>
public sealed record DxfLayerInfo(string Name, int EntityCount, int AnnotationCount, bool SuggestedExcluded);

public sealed class DxfDocument
{
    public string FilePath { get; set; } = "";
    public List<DxfEntity> Entities { get; set; } = [];
    public List<DxfAnnotation> Annotations { get; set; } = [];
    public List<DxfLayerInfo> Layers { get; set; } = [];
    public double MinX { get; set; }
    public double MinY { get; set; }
    public double MaxX { get; set; }
    public double MaxY { get; set; }
    public int LineCount => Entities.Count(e => e.Kind == "line");
    public int CircleCount => Entities.Count(e => e.Kind == "circle");
    public int ArcCount => Entities.Count(e => e.Kind == "arc");
    public int PolylineCount => Entities.Count(e => e.Kind == "polyline");
    public int ToleranceAnnotationCount => Annotations.Count(a => a.HasTolerance);
}

/// <summary>
/// Pure C# ASCII DXF parser supporting:
/// - Geometry: LINE, CIRCLE, ARC, LWPOLYLINE, POLYLINE
/// - Annotations &amp; Tolerances: DIMENSION, TEXT, MTEXT (%%c/Ø, %%p/±, %%d/°, \U+..., \S+up^lo;, +up/-lo)
/// - Layer discovery &amp; non-contour filtering (titleblock/border/center/dim/text)
/// - Image coordinate transform &amp; tolerance-aware MeasurementItem generation.
/// </summary>
public static partial class DxfImporter
{
    private static readonly string[] NonContourLayerKeywords =
    [
        "dim", "dimension", "text", "txt", "title", "titleblock", "border", "frame",
        "center", "cen", "axis", "anno", "annotation", "note", "hatch", "defpoints",
        "hidden", "phantom", "viewport", "vport", "format", "sheet", "stamp", "bom",
        "标注", "尺寸", "图框", "标题", "文字", "注释", "说明", "中心线", "轴线", "辅助", "剖面", "阴影"
    ];

    public static bool IsSuggestedNonContourLayer(string? layerName)
    {
        if (string.IsNullOrWhiteSpace(layerName)) return false;
        var norm = layerName.Trim().ToLowerInvariant();
        if (norm is "0" or "contour" or "outline" or "part" or "profile" or "geometry" or "visible" or "object" or "cad_outline" or "cad_holes" or "轮廓" or "外形")
            return false;
        foreach (var kw in NonContourLayerKeywords)
            if (norm.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    public static bool IsLayerExcluded(string? layer, IReadOnlyCollection<string>? excludedLayers)
    {
        if (excludedLayers is null || excludedLayers.Count == 0) return false;
        var name = string.IsNullOrWhiteSpace(layer) ? "0" : layer.Trim();
        foreach (var ex in excludedLayers)
            if (string.Equals(ex.Trim(), name, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    public static List<string> GetSuggestedExcludedLayers(DxfDocument doc)
    {
        var suggested = doc.Layers.Where(l => l.SuggestedExcluded).Select(l => l.Name).ToList();
        // Safety guard: never exclude EVERY geometric layer if all layers matched heuristics
        var remainingGeom = doc.Entities.Count(e => !IsLayerExcluded(e.Layer, suggested));
        return remainingGeom > 0 ? suggested : [];
    }

    public static DxfDocument Parse(string path) => ParseCore(path, skipBulgedPolylines: false, allowEmptyEntities: false);

    /// <summary>
    /// Parses only standard analytic ASCII DXF entities (LINE / CIRCLE / ARC / non-bulge LWPOLYLINE / non-bulge POLYLINE)
    /// and all annotations while skipping bulged polylines (which are delegated to the native XLD DXF reader per layer).
    /// </summary>
    internal static DxfDocument ParseStandardOnly(string path) => ParseCore(path, skipBulgedPolylines: true, allowEmptyEntities: true);

    private static DxfDocument ParseCore(string path, bool skipBulgedPolylines, bool allowEmptyEntities)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new FileNotFoundException("DXF 图纸文件不存在。", path);

        var lines = File.ReadAllLines(path);
        var pairs = new List<(int Code, string Value)>(lines.Length / 2);
        for (var i = 0; i + 1 < lines.Length; i += 2)
        {
            if (int.TryParse(lines[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
                pairs.Add((code, lines[i + 1].Trim()));
        }

        var doc = new DxfDocument { FilePath = Path.GetFullPath(path) };
        var inEntities = false;
        var iPair = 0;
        while (iPair < pairs.Count)
        {
            var (code, val) = pairs[iPair];
            if (code == 0 && val.Equals("SECTION", StringComparison.OrdinalIgnoreCase))
            {
                if (iPair + 1 < pairs.Count && pairs[iPair + 1].Code == 2 && pairs[iPair + 1].Value.Equals("ENTITIES", StringComparison.OrdinalIgnoreCase))
                {
                    inEntities = true;
                    iPair += 2;
                    continue;
                }
            }
            if (code == 0 && val.Equals("ENDSEC", StringComparison.OrdinalIgnoreCase))
            {
                inEntities = false;
                iPair++;
                continue;
            }
            if (!inEntities) { iPair++; continue; }

            if (code == 0 && val.Equals("LINE", StringComparison.OrdinalIgnoreCase))
            {
                var e = new DxfEntity { Kind = "line" };
                iPair++;
                while (iPair < pairs.Count && pairs[iPair].Code != 0)
                {
                    var (c, v) = pairs[iPair++];
                    switch (c)
                    {
                        case 8: e.Layer = string.IsNullOrWhiteSpace(v) ? "0" : v; break;
                        case 10: e.X1 = ParseD(v); break;
                        case 20: e.Y1 = ParseD(v); break;
                        case 11: e.X2 = ParseD(v); break;
                        case 21: e.Y2 = ParseD(v); break;
                    }
                }
                doc.Entities.Add(e);
                continue;
            }
            if (code == 0 && (val.Equals("CIRCLE", StringComparison.OrdinalIgnoreCase) || val.Equals("ARC", StringComparison.OrdinalIgnoreCase)))
            {
                var isArc = val.Equals("ARC", StringComparison.OrdinalIgnoreCase);
                var e = new DxfEntity { Kind = isArc ? "arc" : "circle" };
                iPair++;
                while (iPair < pairs.Count && pairs[iPair].Code != 0)
                {
                    var (c, v) = pairs[iPair++];
                    switch (c)
                    {
                        case 8: e.Layer = string.IsNullOrWhiteSpace(v) ? "0" : v; break;
                        case 10: e.X1 = ParseD(v); break;
                        case 20: e.Y1 = ParseD(v); break;
                        case 40: e.Radius = ParseD(v); break;
                        case 50: e.StartAngleDeg = ParseD(v); break;
                        case 51: e.EndAngleDeg = ParseD(v); break;
                    }
                }
                if (e.Radius > 0) doc.Entities.Add(e);
                continue;
            }
            if (code == 0 && val.Equals("LWPOLYLINE", StringComparison.OrdinalIgnoreCase))
            {
                var e = new DxfEntity { Kind = "polyline" };
                double? pendingX = null;
                var hasBulge = false;
                iPair++;
                while (iPair < pairs.Count && pairs[iPair].Code != 0)
                {
                    var (c, v) = pairs[iPair++];
                    switch (c)
                    {
                        case 8: e.Layer = string.IsNullOrWhiteSpace(v) ? "0" : v; break;
                        case 70: e.Closed = (ParseI(v) & 1) != 0; break;
                        case 10: pendingX = ParseD(v); break;
                        case 20:
                            if (pendingX is double px) { e.Vertices.Add(new ImagePoint(px, ParseD(v))); pendingX = null; }
                            break;
                        case 42:
                            if (Math.Abs(ParseD(v)) > 1e-6) hasBulge = true;
                            break;
                    }
                }
                if (e.Closed && e.Vertices.Count >= 2) e.Vertices.Add(new ImagePoint(e.Vertices[0].X, e.Vertices[0].Y));
                if (e.Vertices.Count >= 2 && !(skipBulgedPolylines && hasBulge)) doc.Entities.Add(e);
                continue;
            }
            if (code == 0 && val.Equals("POLYLINE", StringComparison.OrdinalIgnoreCase))
            {
                var e = new DxfEntity { Kind = "polyline" };
                var hasBulge = false;
                iPair++;
                while (iPair < pairs.Count && pairs[iPair].Code != 0)
                {
                    var (c, v) = pairs[iPair++];
                    if (c == 8) e.Layer = string.IsNullOrWhiteSpace(v) ? "0" : v;
                    else if (c == 70) e.Closed = (ParseI(v) & 1) != 0;
                }
                while (iPair < pairs.Count)
                {
                    if (pairs[iPair].Code == 0 && pairs[iPair].Value.Equals("SEQEND", StringComparison.OrdinalIgnoreCase)) { iPair++; break; }
                    if (pairs[iPair].Code == 0 && pairs[iPair].Value.Equals("VERTEX", StringComparison.OrdinalIgnoreCase))
                    {
                        double vx = 0, vy = 0; iPair++;
                        while (iPair < pairs.Count && pairs[iPair].Code != 0)
                        {
                            var (c, v) = pairs[iPair++];
                            if (c == 10) vx = ParseD(v);
                            else if (c == 20) vy = ParseD(v);
                            else if (c == 42 && Math.Abs(ParseD(v)) > 1e-6) hasBulge = true;
                        }
                        e.Vertices.Add(new ImagePoint(vx, vy));
                    }
                    else iPair++;
                }
                if (e.Closed && e.Vertices.Count >= 2) e.Vertices.Add(new ImagePoint(e.Vertices[0].X, e.Vertices[0].Y));
                if (e.Vertices.Count >= 2 && !(skipBulgedPolylines && hasBulge)) doc.Entities.Add(e);
                continue;
            }
            if (code == 0 && (val.Equals("TEXT", StringComparison.OrdinalIgnoreCase) || val.Equals("MTEXT", StringComparison.OrdinalIgnoreCase)))
            {
                var isMtext = val.Equals("MTEXT", StringComparison.OrdinalIgnoreCase);
                var layer = "0";
                var textSb = new StringBuilder();
                double x = 0, y = 0;
                iPair++;
                while (iPair < pairs.Count && pairs[iPair].Code != 0)
                {
                    var (c, v) = pairs[iPair++];
                    switch (c)
                    {
                        case 8: layer = string.IsNullOrWhiteSpace(v) ? "0" : v; break;
                        case 3: if (isMtext) textSb.Append(v); break;
                        case 1: textSb.Append(v); break;
                        case 10: x = ParseD(v); break;
                        case 20: y = ParseD(v); break;
                    }
                }
                var raw = textSb.ToString().Trim();
                if (!string.IsNullOrEmpty(raw))
                    doc.Annotations.Add(ParseAnnotation(isMtext ? "mtext" : "text", layer, raw, x, y, null, null, null, null, null, null));
                continue;
            }
            if (code == 0 && val.Equals("DIMENSION", StringComparison.OrdinalIgnoreCase))
            {
                var layer = "0";
                var overrideText = "";
                double? actualMeas = null;
                int dimType = 0;
                double d10 = 0, d20 = 0, d11 = 0, d21 = 0;
                double? d13 = null, d23 = null, d14 = null, d24 = null, d15 = null, d25 = null;
                bool has11 = false;
                iPair++;
                while (iPair < pairs.Count && pairs[iPair].Code != 0)
                {
                    var (c, v) = pairs[iPair++];
                    switch (c)
                    {
                        case 8: layer = string.IsNullOrWhiteSpace(v) ? "0" : v; break;
                        case 1: overrideText = v; break;
                        case 42: actualMeas = ParseD(v); break;
                        case 70: dimType = ParseI(v) & 0x1F; break;
                        case 10: d10 = ParseD(v); break;
                        case 20: d20 = ParseD(v); break;
                        case 11: d11 = ParseD(v); has11 = true; break;
                        case 21: d21 = ParseD(v); break;
                        case 13: d13 = ParseD(v); break;
                        case 23: d23 = ParseD(v); break;
                        case 14: d14 = ParseD(v); break;
                        case 24: d24 = ParseD(v); break;
                        case 15: d15 = ParseD(v); break;
                        case 25: d25 = ParseD(v); break;
                    }
                }
                var tx = has11 ? d11 : d10;
                var ty = has11 ? d21 : d20;
                string? dimHint = dimType switch
                {
                    3 => "diameter",
                    4 => "radius",
                    2 or 5 => "angle",
                    0 or 1 or 6 => "linear",
                    _ => null
                };
                // For diameter/radius dimensions, 10/20 and 15/25 lie on the circle/arc perimeter; midpoint is center for diameter!
                double? a1x = d13, a1y = d23, a2x = d14, a2y = d24;
                if (dimType == 3 && d15.HasValue && d25.HasValue)
                {
                    a1x = 0.5 * (d10 + d15.Value);
                    a1y = 0.5 * (d20 + d25.Value);
                }
                else if (dimType == 4)
                {
                    a1x = d10; a1y = d20;
                    if (d15.HasValue && d25.HasValue) { a2x = d15; a2y = d25; }
                }
                else if (!a1x.HasValue)
                {
                    a1x = d10; a1y = d20;
                }
                if (!actualMeas.HasValue && a1x.HasValue && a1y.HasValue && a2x.HasValue && a2y.HasValue && dimType is 0 or 1)
                    actualMeas = double.Hypot(a2x.Value - a1x.Value, a2y.Value - a1y.Value);

                doc.Annotations.Add(ParseAnnotation("dimension", layer, overrideText, tx, ty, a1x, a1y, a2x, a2y, actualMeas, dimHint));
                continue;
            }
            iPair++;
        }

        if (!allowEmptyEntities && doc.Entities.Count == 0)
            throw new InvalidDataException("DXF 文件中未解析到支持的几何实体（LINE / CIRCLE / ARC / LWPOLYLINE / POLYLINE）。");

        RebuildLayers(doc);
        ComputeBounds(doc);
        return doc;
    }

    internal static void RebuildLayers(DxfDocument doc)
    {
        var map = new Dictionary<string, (int Geom, int Anno)>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in doc.Entities)
        {
            var name = string.IsNullOrWhiteSpace(e.Layer) ? "0" : e.Layer.Trim();
            map[name] = map.TryGetValue(name, out var c) ? (c.Geom + 1, c.Anno) : (1, 0);
        }
        foreach (var a in doc.Annotations)
        {
            var name = string.IsNullOrWhiteSpace(a.Layer) ? "0" : a.Layer.Trim();
            map[name] = map.TryGetValue(name, out var c) ? (c.Geom, c.Anno + 1) : (0, 1);
        }
        doc.Layers = map
            .Select(kv => new DxfLayerInfo(kv.Key, kv.Value.Geom, kv.Value.Anno, IsSuggestedNonContourLayer(kv.Key)))
            .OrderBy(l => l.SuggestedExcluded ? 1 : 0)
            .ThenByDescending(l => l.EntityCount)
            .ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static void ComputeBounds(DxfDocument doc)
    {
        var (minX, minY, maxX, maxY) = ComputeFilteredBounds(doc, null);
        doc.MinX = minX; doc.MinY = minY; doc.MaxX = maxX; doc.MaxY = maxY;
    }

    public static (double MinX, double MinY, double MaxX, double MaxY) ComputeFilteredBounds(DxfDocument doc, IReadOnlyCollection<string>? excludedLayers)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        void Add(double x, double y) { if (x < minX) minX = x; if (x > maxX) maxX = x; if (y < minY) minY = y; if (y > maxY) maxY = y; }
        foreach (var e in doc.Entities)
        {
            if (IsLayerExcluded(e.Layer, excludedLayers)) continue;
            if (e.Kind == "line") { Add(e.X1, e.Y1); Add(e.X2, e.Y2); }
            else if (e.Kind is "circle" or "arc") { Add(e.X1 - e.Radius, e.Y1 - e.Radius); Add(e.X1 + e.Radius, e.Y1 + e.Radius); }
            else foreach (var v in e.Vertices) Add(v.X, v.Y);
        }
        if (!double.IsFinite(minX)) return (doc.MinX, doc.MinY, doc.MaxX, doc.MaxY);
        return (minX, minY, maxX, maxY);
    }

    /// <summary>Decodes AutoCAD TEXT/MTEXT/DIMENSION escapes and extracts nominal + symmetric/asymmetric tolerances.</summary>
    public static DxfAnnotation ParseAnnotation(
        string kind,
        string layer,
        string rawText,
        double x,
        double y,
        double? anchorX,
        double? anchorY,
        double? anchorX2,
        double? anchorY2,
        double? actualMeasurement,
        string? dimTypeHint)
    {
        var text = rawText ?? "";
        // Substitute AutoCAD "<>" placeholder with group-42 measured value
        if (actualMeasurement is double meas && double.IsFinite(meas))
        {
            var measStr = meas.ToString("0.###", CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(text))
                text = dimTypeHint == "diameter" ? "Ø" + measStr : dimTypeHint == "radius" ? "R" + measStr : measStr;
            else if (text.Contains("<>", StringComparison.Ordinal))
                text = text.Replace("<>", measStr, StringComparison.Ordinal);
        }

        // Decode AutoCAD special symbols & Unicode escapes
        text = text.Replace("%%c", "Ø", StringComparison.OrdinalIgnoreCase)
                   .Replace("%%p", "±", StringComparison.OrdinalIgnoreCase)
                   .Replace("%%d", "°", StringComparison.OrdinalIgnoreCase)
                   .Replace("\\U+2205", "Ø", StringComparison.OrdinalIgnoreCase)
                   .Replace("\\U+00B1", "±", StringComparison.OrdinalIgnoreCase)
                   .Replace("\\U+00B0", "°", StringComparison.OrdinalIgnoreCase)
                   .Replace("\\P", " ", StringComparison.Ordinal);

        // Extract MTEXT stacked tolerance before stripping braces: \S+0.05^-0.02; or \S+0.05/-0.02;
        double? upperTol = null;
        double? lowerTol = null;
        var stackMatch = MtextStackRegex().Match(text);
        if (stackMatch.Success)
        {
            var uStr = stackMatch.Groups[1].Value.Trim();
            var lStr = stackMatch.Groups[2].Value.Trim();
            if (TryParseSigned(uStr, out var uVal) && TryParseSigned(lStr, out var lVal))
            {
                upperTol = uVal;
                lowerTol = lVal;
                text = text[..stackMatch.Index] + $" {uVal:+0.###;-0.###;0}/{lVal:+0.###;-0.###;0}" + text[(stackMatch.Index + stackMatch.Length)..];
            }
        }

        // Strip remaining MTEXT control sequences (\f...;, \H...;, \W...;, \C...;, \A...;, braces)
        var clean = MtextControlRegex().Replace(text, "");
        clean = clean.Replace("{", "").Replace("}", "").Trim();
        clean = MultiSpaceRegex().Replace(clean, " ");

        // Detect feature hint
        var hint = dimTypeHint ?? "generic";
        if (clean.Contains("未注", StringComparison.OrdinalIgnoreCase) ||
            clean.Contains("一般公差", StringComparison.OrdinalIgnoreCase) ||
            clean.Contains("general tol", StringComparison.OrdinalIgnoreCase))
        {
            hint = "general_tol";
        }
        else if (clean.Contains('Ø') || clean.Contains('Φ') || clean.Contains('φ') || clean.Contains("DIA", StringComparison.OrdinalIgnoreCase))
        {
            hint = "diameter";
        }
        else if (RadiusPrefixRegex().IsMatch(clean))
        {
            hint = "radius";
        }
        else if (clean.Contains('°'))
        {
            hint = "angle";
        }
        else if (hint == "generic" && actualMeasurement.HasValue)
        {
            hint = "linear";
        }

        // Parse symmetric tolerance (±0.05)
        if (!upperTol.HasValue && !lowerTol.HasValue)
        {
            var symMatch = SymTolRegex().Match(clean);
            if (symMatch.Success && double.TryParse(symMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var tol) && tol >= 0)
            {
                upperTol = tol;
                lowerTol = -tol;
            }
        }

        // Parse asymmetric slash/space tolerance (+0.05/-0.02 or +0.05 -0.02)
        if (!upperTol.HasValue && !lowerTol.HasValue)
        {
            var asymMatch = AsymTolRegex().Match(clean);
            if (asymMatch.Success && TryParseSigned(asymMatch.Groups[1].Value, out var uVal) && TryParseSigned(asymMatch.Groups[2].Value, out var lVal))
            {
                upperTol = uVal;
                lowerTol = lVal;
            }
        }

        // Ensure lower <= upper if both present
        if (lowerTol.HasValue && upperTol.HasValue && lowerTol.Value > upperTol.Value)
            (lowerTol, upperTol) = (upperTol, lowerTol);

        // Parse nominal value (prefer explicit number before ±/+/-, fallback to DXF group 42)
        double? nominal = actualMeasurement;
        var hasTol = upperTol.HasValue || lowerTol.HasValue;
        if (hint != "general_tol" && (kind == "dimension" || hint != "generic" || hasTol))
        {
            var nomText = clean;
            var tolIdx = nomText.IndexOf('±');
            if (tolIdx > 0) nomText = nomText[..tolIdx];
            var plusIdx = nomText.IndexOf('+');
            if (plusIdx > 0) nomText = nomText[..plusIdx];
            var nomMatch = NominalRegex().Match(nomText);
            if (nomMatch.Success && double.TryParse(nomMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedNom) && parsedNom > 0)
            {
                nominal = parsedNom;
                if (hint == "generic" && (kind == "dimension" || hasTol)) hint = "linear";
            }
        }
        else
        {
            nominal = null;
        }

        return new DxfAnnotation
        {
            Kind = kind,
            Layer = layer,
            RawText = rawText ?? "",
            CleanText = clean,
            X = x,
            Y = y,
            AnchorX = anchorX,
            AnchorY = anchorY,
            AnchorX2 = anchorX2,
            AnchorY2 = anchorY2,
            FeatureHint = hint,
            Nominal = nominal,
            LowerTolerance = lowerTol,
            UpperTolerance = upperTol
        };
    }

    private static bool TryParseSigned(string s, out double val)
    {
        var trimmed = s.Trim().Replace(" ", "");
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out val) && double.IsFinite(val);
    }

    /// <summary>Creates a temporary ASCII DXF file excluding entities on ExcludedLayers so native XLD DXF readers honor layer filtering.</summary>
    public static string WriteFilteredDxfCopy(string sourceDxfPath, IReadOnlyCollection<string> excludedLayers, string destinationPath)
    {
        var lines = File.ReadAllLines(sourceDxfPath);
        var pairs = new List<(string CodeLine, int Code, string Value)>(lines.Length / 2);
        for (var i = 0; i + 1 < lines.Length; i += 2)
        {
            var cLine = lines[i];
            if (int.TryParse(cLine.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
                pairs.Add((cLine, code, lines[i + 1]));
        }

        var sb = new StringBuilder(lines.Length * 12);
        var inEntities = false;
        var idx = 0;
        while (idx < pairs.Count)
        {
            var p = pairs[idx];
            if (p.Code == 0 && p.Value.Trim().Equals("SECTION", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine(p.CodeLine); sb.AppendLine(p.Value);
                idx++;
                if (idx < pairs.Count)
                {
                    sb.AppendLine(pairs[idx].CodeLine); sb.AppendLine(pairs[idx].Value);
                    if (pairs[idx].Code == 2 && pairs[idx].Value.Trim().Equals("ENTITIES", StringComparison.OrdinalIgnoreCase))
                        inEntities = true;
                    idx++;
                }
                continue;
            }
            if (p.Code == 0 && p.Value.Trim().Equals("ENDSEC", StringComparison.OrdinalIgnoreCase))
            {
                inEntities = false;
                sb.AppendLine(p.CodeLine); sb.AppendLine(p.Value);
                idx++;
                continue;
            }
            if (!inEntities)
            {
                sb.AppendLine(p.CodeLine); sb.AppendLine(p.Value);
                idx++;
                continue;
            }

            // Inside ENTITIES: collect one full entity (including VERTEX..SEQEND for POLYLINE)
            if (p.Code == 0)
            {
                var start = idx;
                var entType = p.Value.Trim();
                var layer = "0";
                idx++;
                var isPoly = entType.Equals("POLYLINE", StringComparison.OrdinalIgnoreCase);
                while (idx < pairs.Count)
                {
                    if (pairs[idx].Code == 0)
                    {
                        if (isPoly)
                        {
                            var sub = pairs[idx].Value.Trim();
                            if (sub.Equals("VERTEX", StringComparison.OrdinalIgnoreCase)) { idx++; continue; }
                            if (sub.Equals("SEQEND", StringComparison.OrdinalIgnoreCase))
                            {
                                idx++;
                                while (idx < pairs.Count && pairs[idx].Code != 0) idx++;
                                break;
                            }
                        }
                        break;
                    }
                    if (pairs[idx].Code == 8) layer = pairs[idx].Value.Trim();
                    idx++;
                }

                // Always skip TEXT / MTEXT / DIMENSION from XLD contour training & skip excluded layers
                var isAnnoEntity = entType.Equals("TEXT", StringComparison.OrdinalIgnoreCase) ||
                                   entType.Equals("MTEXT", StringComparison.OrdinalIgnoreCase) ||
                                   entType.Equals("DIMENSION", StringComparison.OrdinalIgnoreCase);
                if (!isAnnoEntity && !IsLayerExcluded(layer, excludedLayers))
                {
                    for (var k = start; k < idx; k++)
                    {
                        sb.AppendLine(pairs[k].CodeLine);
                        sb.AppendLine(pairs[k].Value);
                    }
                }
                continue;
            }
            sb.AppendLine(p.CodeLine); sb.AppendLine(p.Value);
            idx++;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destinationPath))!);
        File.WriteAllText(destinationPath, sb.ToString(), new UTF8Encoding(false));
        return destinationPath;
    }

    /// <summary>
    /// F-P1-02: Splits advanced CAD entities (SPLINE / ELLIPSE / INSERT / bulged LWPOLYLINE &amp; POLYLINE)
    /// into temporary per-layer ASCII DXF files preserving HEADER / TABLES / BLOCKS so the native XLD DXF reader
    /// can tessellate each layer with fine chord tolerance while preserving original DXF layer names.
    /// </summary>
    internal static Dictionary<string, string> WriteAdvancedEntitiesByLayer(string sourceDxfPath, string tempDir)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lines = File.ReadAllLines(sourceDxfPath);
        var pairs = new List<(string CodeLine, int Code, string Value)>(lines.Length / 2);
        for (var i = 0; i + 1 < lines.Length; i += 2)
        {
            var cLine = lines[i];
            if (int.TryParse(cLine.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
                pairs.Add((cLine, code, lines[i + 1]));
        }

        var prefix = new StringBuilder();
        var suffix = new StringBuilder();
        var entitiesByLayer = new Dictionary<string, (string CanonicalName, StringBuilder Body)>(StringComparer.OrdinalIgnoreCase);

        var state = 0; // 0 = before ENTITIES body, 1 = inside ENTITIES body, 2 = after ENTITIES ENDSEC
        var idx = 0;
        while (idx < pairs.Count)
        {
            var p = pairs[idx];
            if (state == 0)
            {
                if (p.Code == 0 && p.Value.Trim().Equals("SECTION", StringComparison.OrdinalIgnoreCase))
                {
                    prefix.AppendLine(p.CodeLine); prefix.AppendLine(p.Value);
                    idx++;
                    if (idx < pairs.Count)
                    {
                        prefix.AppendLine(pairs[idx].CodeLine); prefix.AppendLine(pairs[idx].Value);
                        if (pairs[idx].Code == 2 && pairs[idx].Value.Trim().Equals("ENTITIES", StringComparison.OrdinalIgnoreCase))
                            state = 1;
                        idx++;
                    }
                    continue;
                }
                prefix.AppendLine(p.CodeLine); prefix.AppendLine(p.Value);
                idx++;
                continue;
            }
            if (state == 2)
            {
                suffix.AppendLine(p.CodeLine); suffix.AppendLine(p.Value);
                idx++;
                continue;
            }

            // Inside ENTITIES section
            if (p.Code == 0 && p.Value.Trim().Equals("ENDSEC", StringComparison.OrdinalIgnoreCase))
            {
                state = 2;
                suffix.AppendLine(p.CodeLine); suffix.AppendLine(p.Value);
                idx++;
                continue;
            }

            if (p.Code == 0)
            {
                var start = idx;
                var entType = p.Value.Trim();
                var layer = "0";
                var hasBulge = false;
                idx++;
                var isPoly = entType.Equals("POLYLINE", StringComparison.OrdinalIgnoreCase);
                var isLwPoly = entType.Equals("LWPOLYLINE", StringComparison.OrdinalIgnoreCase);
                while (idx < pairs.Count)
                {
                    if (pairs[idx].Code == 0)
                    {
                        if (isPoly)
                        {
                            var sub = pairs[idx].Value.Trim();
                            if (sub.Equals("VERTEX", StringComparison.OrdinalIgnoreCase)) { idx++; continue; }
                            if (sub.Equals("SEQEND", StringComparison.OrdinalIgnoreCase))
                            {
                                idx++;
                                while (idx < pairs.Count && pairs[idx].Code != 0) idx++;
                                break;
                            }
                        }
                        break;
                    }
                    if (pairs[idx].Code == 8 && !string.IsNullOrWhiteSpace(pairs[idx].Value))
                        layer = pairs[idx].Value.Trim();
                    else if ((isPoly || isLwPoly) && pairs[idx].Code == 42 && Math.Abs(ParseD(pairs[idx].Value)) > 1e-6)
                        hasBulge = true;
                    idx++;
                }

                var isAdvanced = entType.Equals("SPLINE", StringComparison.OrdinalIgnoreCase) ||
                                 entType.Equals("ELLIPSE", StringComparison.OrdinalIgnoreCase) ||
                                 entType.Equals("INSERT", StringComparison.OrdinalIgnoreCase) ||
                                 hasBulge;
                if (isAdvanced)
                {
                    if (!entitiesByLayer.TryGetValue(layer, out var bucket))
                    {
                        bucket = (layer, new StringBuilder());
                        entitiesByLayer[layer] = bucket;
                    }
                    for (var k = start; k < idx; k++)
                    {
                        bucket.Body.AppendLine(pairs[k].CodeLine);
                        bucket.Body.AppendLine(pairs[k].Value);
                    }
                }
                continue;
            }
            idx++;
        }

        if (entitiesByLayer.Count == 0) return result;
        Directory.CreateDirectory(tempDir);
        var fileIndex = 0;
        var prefixStr = prefix.ToString();
        var suffixStr = suffix.ToString();
        foreach (var (_, (canonicalLayer, body)) in entitiesByLayer)
        {
            var dest = Path.Combine(tempDir, $"adv-{fileIndex++}.dxf");
            File.WriteAllText(dest, prefixStr + body + suffixStr, new UTF8Encoding(false));
            result[canonicalLayer] = dest;
        }
        return result;
    }

    /// <summary>Returns true if the DXF text references advanced CAD entities (SPLINE / ELLIPSE / INSERT / polyline bulge) handled by the native XLD DXF reader.</summary>
    public static bool ContainsAdvancedDxfEntities(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        try
        {
            var lines = File.ReadAllLines(path);
            var inEntities = false;
            var inBulgeOwner = false;
            for (var i = 0; i + 1 < lines.Length; i += 2)
            {
                if (!int.TryParse(lines[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code)) continue;
                var val = lines[i + 1].Trim();
                if (code == 2 && val.Equals("ENTITIES", StringComparison.OrdinalIgnoreCase)) { inEntities = true; continue; }
                if (inEntities && code == 0 && val.Equals("ENDSEC", StringComparison.OrdinalIgnoreCase)) break;
                if (!inEntities) continue;
                if (code == 0)
                {
                    if (val.Equals("SPLINE", StringComparison.OrdinalIgnoreCase) ||
                        val.Equals("ELLIPSE", StringComparison.OrdinalIgnoreCase) ||
                        val.Equals("INSERT", StringComparison.OrdinalIgnoreCase))
                        return true;
                    inBulgeOwner = val.Equals("LWPOLYLINE", StringComparison.OrdinalIgnoreCase) ||
                                   val.Equals("VERTEX", StringComparison.OrdinalIgnoreCase);
                }
                else if (inBulgeOwner && code == 42 && Math.Abs(ParseD(val)) > 1e-6)
                {
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    /// <summary>
    /// Transforms a reference-space CadOverlaySettings by a rigid fixture pose delta
    /// (from Template ReferenceX/Y/Angle to live PoseX/Y with CCW deltaAngleDegrees in image coordinates).
    /// </summary>
    public static CadOverlaySettings TransformOverlayByPose(
        CadOverlaySettings referenceCad,
        double refX, double refY,
        double poseX, double poseY,
        double deltaAngleDegrees)
    {
        var dPhi = deltaAngleDegrees * Math.PI / 180.0;
        var cos = Math.Cos(dPhi);
        var sin = Math.Sin(dPhi);
        var dx = referenceCad.OffsetX - refX;
        var dy = referenceCad.OffsetY - refY;
        var newOffsetX = poseX + cos * dx + sin * dy;
        var newOffsetY = poseY - sin * dx + cos * dy;
        var newRot = referenceCad.RotationDegrees - deltaAngleDegrees;
        while (newRot > 180.0) newRot -= 360.0;
        while (newRot <= -180.0) newRot += 360.0;
        return new CadOverlaySettings
        {
            Enabled = referenceCad.Enabled,
            Visible = referenceCad.Visible,
            DxfPath = referenceCad.DxfPath,
            Scale = referenceCad.Scale,
            OffsetX = newOffsetX,
            OffsetY = newOffsetY,
            RotationDegrees = newRot,
            FlipY = referenceCad.FlipY,
            ExcludedLayers = [.. (referenceCad.ExcludedLayers ?? [])],
            ApplyParsedTolerances = referenceCad.ApplyParsedTolerances,
            IsAligned = true
        };
    }

    public static ImagePoint TransformPoint(double x, double y, CadOverlaySettings s)
    {
        var scale = double.IsFinite(s.Scale) && s.Scale > 0 ? s.Scale : 1.0;
        var rad = s.RotationDegrees * Math.PI / 180.0;
        var cos = Math.Cos(rad); var sin = Math.Sin(rad);
        var sy = s.FlipY ? -y : y;
        var rx = (x * cos - sy * sin) * scale + s.OffsetX;
        var ry = (x * sin + sy * cos) * scale + s.OffsetY;
        return new ImagePoint(rx, ry);
    }

    public static List<DxfEntity> TransformToImage(DxfDocument doc, CadOverlaySettings s)
    {
        var scale = double.IsFinite(s.Scale) && s.Scale > 0 ? s.Scale : 1.0;
        var excluded = s.ExcludedLayers;
        var list = new List<DxfEntity>(doc.Entities.Count);
        foreach (var e in doc.Entities)
        {
            if (IsLayerExcluded(e.Layer, excluded)) continue;
            if (e.Kind == "line")
            {
                var p1 = TransformPoint(e.X1, e.Y1, s); var p2 = TransformPoint(e.X2, e.Y2, s);
                list.Add(new DxfEntity { Kind = "line", Layer = e.Layer, X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y });
            }
            else if (e.Kind is "circle" or "arc")
            {
                var c = TransformPoint(e.X1, e.Y1, s);
                var rPx = e.Radius * scale;
                double sDeg, eDeg;
                if (s.FlipY)
                {
                    sDeg = e.StartAngleDeg - s.RotationDegrees;
                    eDeg = e.EndAngleDeg - s.RotationDegrees;
                }
                else
                {
                    sDeg = -(e.EndAngleDeg + s.RotationDegrees);
                    eDeg = -(e.StartAngleDeg + s.RotationDegrees);
                }
                list.Add(new DxfEntity
                {
                    Kind = e.Kind, Layer = e.Layer, X1 = c.X, Y1 = c.Y, X2 = c.X + rPx, Y2 = c.Y,
                    Radius = rPx, StartAngleDeg = sDeg, EndAngleDeg = eDeg
                });
            }
            else
            {
                var verts = e.Vertices.Select(v => TransformPoint(v.X, v.Y, s)).ToList();
                list.Add(new DxfEntity { Kind = "polyline", Layer = e.Layer, Vertices = verts, Closed = e.Closed });
            }
        }
        return list;
    }

    /// <summary>
    /// Converts active (non-excluded) DXF LINE / CIRCLE / ARC entities inside the image frame into FlashMeasure
    /// MeasurementItems, automatically applying matched DIMENSION / TEXT / MTEXT tolerances and creating linked
    /// center-to-center / edge-to-edge Distance items from linear DIMENSION entities.
    /// </summary>
    public static List<MeasurementItem> GenerateMeasurementItems(
        DxfDocument doc,
        CadOverlaySettings s,
        int imageWidth,
        int imageHeight,
        string layerName = "CAD导入图层",
        int maxItems = 20,
        CalibrationSettings? calibration = null)
    {
        var scale = double.IsFinite(s.Scale) && s.Scale > 0 ? s.Scale : 1.0;
        var excluded = s.ExcludedLayers;
        var useWorldNominal = calibration is not null && !string.IsNullOrWhiteSpace(calibration.Method) && calibration.Method != "none";
        var tolUnitFactor = useWorldNominal ? 1.0 : scale;
        var defaultTol = useWorldNominal ? 0.2 : 2.0;

        // Check if drawing has a general tolerance note (e.g. "GENERAL TOL: ±0.10")
        var genTol = s.ApplyParsedTolerances
            ? doc.Annotations.FirstOrDefault(a => a.FeatureHint == "general_tol" && a.HasTolerance)
            : null;
        var fallbackLower = genTol?.LowerTolerance is double gl ? gl * tolUnitFactor : -defaultTol;
        var fallbackUpper = genTol?.UpperTolerance is double gu ? gu * tolUnitFactor : defaultTol;

        var usedAnnos = new HashSet<DxfAnnotation>();
        var activePairs = new List<(DxfEntity Raw, DxfEntity Img)>(doc.Entities.Count);
        foreach (var raw in doc.Entities)
        {
            if (IsLayerExcluded(raw.Layer, excluded)) continue;
            if (raw.Kind == "line")
            {
                var p1 = TransformPoint(raw.X1, raw.Y1, s);
                var p2 = TransformPoint(raw.X2, raw.Y2, s);
                activePairs.Add((raw, new DxfEntity { Kind = "line", Layer = raw.Layer, X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y }));
            }
            else if (raw.Kind is "circle" or "arc")
            {
                var c = TransformPoint(raw.X1, raw.Y1, s);
                var rPx = raw.Radius * scale;
                var (sDeg, eDeg) = s.FlipY
                    ? (raw.StartAngleDeg - s.RotationDegrees, raw.EndAngleDeg - s.RotationDegrees)
                    : (-(raw.EndAngleDeg + s.RotationDegrees), -(raw.StartAngleDeg + s.RotationDegrees));
                activePairs.Add((raw, new DxfEntity
                {
                    Kind = raw.Kind, Layer = raw.Layer, X1 = c.X, Y1 = c.Y, X2 = c.X + rPx, Y2 = c.Y,
                    Radius = rPx, StartAngleDeg = sDeg, EndAngleDeg = eDeg
                }));
            }
        }

        var created = new List<MeasurementItem>();
        var createdMeta = new List<(MeasurementItem Item, DxfEntity Raw)>();

        bool InImage(double x, double y, double margin = 6) =>
            x >= margin && y >= margin && x < imageWidth - margin && y < imageHeight - margin;

        DxfAnnotation? FindMatchingAnnotation(string targetHint, double cadNominal, double cx, double cy)
        {
            if (!s.ApplyParsedTolerances || doc.Annotations.Count == 0) return null;
            DxfAnnotation? best = null;
            var bestScore = double.PositiveInfinity;
            foreach (var a in doc.Annotations)
            {
                if (usedAnnos.Contains(a) || a.FeatureHint == "general_tol" || !a.Nominal.HasValue) continue;
                var hintOk = a.FeatureHint == targetHint || (targetHint == "linear" && a.FeatureHint == "generic");
                if (!hintOk) continue;
                var nomDiff = Math.Abs(a.Nominal.Value - cadNominal);
                var nomTol = Math.Max(0.06 * cadNominal, 0.35);
                if (nomDiff > nomTol) continue;
                var ax = a.AnchorX ?? a.X;
                var ay = a.AnchorY ?? a.Y;
                var dist = double.Hypot(ax - cx, ay - cy);
                var score = dist + nomDiff * 25.0 - (a.HasTolerance ? 5.0 : 0.0);
                if (score < bestScore) { bestScore = score; best = a; }
            }
            if (best is not null) usedAnnos.Add(best);
            return best;
        }

        foreach (var (raw, e) in activePairs)
        {
            if (created.Count >= maxItems) break;
            if (e.Kind == "circle" && e.Radius >= 6 && InImage(e.X1, e.Y1, e.Radius + 8))
            {
                var cadDia = raw.Radius * 2.0;
                var matched = FindMatchingAnnotation("diameter", cadDia, raw.X1, raw.Y1);
                var nom = useWorldNominal ? (matched?.Nominal ?? cadDia) : ((matched?.Nominal ?? cadDia) * scale);
                var lo = matched?.LowerTolerance is double ml ? ml * tolUnitFactor : fallbackLower;
                var hi = matched?.UpperTolerance is double mu ? mu * tolUnitFactor : fallbackUpper;
                var item = new MeasurementItem
                {
                    Name = matched is not null && matched.HasTolerance
                        ? $"CAD圆{created.Count + 1} ({matched.CleanText})"
                        : $"CAD圆{created.Count + 1}",
                    Kind = MeasurementKind.Circle,
                    Layer = layerName,
                    Roi = new MeasurementRoi { CenterX = e.X1, CenterY = e.Y1, Radius = e.Radius, SearchWidth = Math.Clamp(e.Radius * 0.2, 6, 18) },
                    Nominal = Math.Round(nom, 4),
                    LowerTolerance = Math.Round(lo, 4),
                    UpperTolerance = Math.Round(hi, 4),
                    EvaluateTolerance = true
                };
                created.Add(item);
                createdMeta.Add((item, raw));
            }
            else if (e.Kind == "line")
            {
                var len = double.Hypot(e.X2 - e.X1, e.Y2 - e.Y1);
                var rawLen = double.Hypot(raw.X2 - raw.X1, raw.Y2 - raw.Y1);
                if (len >= 16 && InImage(e.X1, e.Y1, 14) && InImage(e.X2, e.Y2, 14))
                {
                    var mx = 0.5 * (raw.X1 + raw.X2);
                    var my = 0.5 * (raw.Y1 + raw.Y2);
                    var matched = FindMatchingAnnotation("linear", rawLen, mx, my);
                    var nom = useWorldNominal ? (matched?.Nominal ?? rawLen) : ((matched?.Nominal ?? rawLen) * scale);
                    var item = new MeasurementItem
                    {
                        Name = matched is not null && matched.HasTolerance
                            ? $"CAD线{created.Count + 1} ({matched.CleanText})"
                            : $"CAD线{created.Count + 1}",
                        Kind = MeasurementKind.Line,
                        Layer = layerName,
                        Roi = new MeasurementRoi { X1 = e.X1, Y1 = e.Y1, X2 = e.X2, Y2 = e.Y2, SearchWidth = 12 },
                        Nominal = Math.Round(nom, 4),
                        LowerTolerance = matched?.LowerTolerance is double ml ? Math.Round(ml * tolUnitFactor, 4) : Math.Round(fallbackLower, 4),
                        UpperTolerance = matched?.UpperTolerance is double mu ? Math.Round(mu * tolUnitFactor, 4) : Math.Round(fallbackUpper, 4),
                        EvaluateTolerance = matched?.HasTolerance == true
                    };
                    created.Add(item);
                    createdMeta.Add((item, raw));
                }
            }
            else if (e.Kind == "arc" && e.Radius >= 6 && InImage(e.X1, e.Y1, e.Radius + 8))
            {
                var span = e.EndAngleDeg - e.StartAngleDeg;
                while (span <= 0) span += 360;
                while (span > 360) span -= 360;
                var matched = FindMatchingAnnotation("radius", raw.Radius, raw.X1, raw.Y1);
                var nom = useWorldNominal ? (matched?.Nominal ?? raw.Radius) : ((matched?.Nominal ?? raw.Radius) * scale);
                var lo = matched?.LowerTolerance is double ml ? ml * tolUnitFactor : fallbackLower;
                var hi = matched?.UpperTolerance is double mu ? mu * tolUnitFactor : fallbackUpper;
                var item = new MeasurementItem
                {
                    Name = matched is not null && matched.HasTolerance
                        ? $"CAD圆弧{created.Count + 1} ({matched.CleanText})"
                        : $"CAD圆弧{created.Count + 1}",
                    Kind = MeasurementKind.Arc,
                    Layer = layerName,
                    Roi = new MeasurementRoi { CenterX = e.X1, CenterY = e.Y1, Radius = e.Radius, StartAngleDegrees = e.StartAngleDeg, EndAngleDegrees = e.StartAngleDeg + Math.Min(359, span), SearchWidth = 12 },
                    Nominal = Math.Round(nom, 4),
                    LowerTolerance = Math.Round(lo, 4),
                    UpperTolerance = Math.Round(hi, 4),
                    EvaluateTolerance = true
                };
                created.Add(item);
                createdMeta.Add((item, raw));
            }
        }

        // Auto-generate Distance items for linear DIMENSION annotations connecting two created circles or two parallel lines!
        if (s.ApplyParsedTolerances && created.Count < maxItems)
        {
            var circles = createdMeta.Where(m => m.Item.Kind == MeasurementKind.Circle).ToList();
            foreach (var dim in doc.Annotations)
            {
                if (created.Count >= maxItems) break;
                if (usedAnnos.Contains(dim) || dim.Kind != "dimension" || dim.FeatureHint != "linear") continue;
                if (!dim.AnchorX.HasValue || !dim.AnchorY.HasValue || !dim.AnchorX2.HasValue || !dim.AnchorY2.HasValue) continue;

                var p1 = new ImagePoint(dim.AnchorX.Value, dim.AnchorY.Value);
                var p2 = new ImagePoint(dim.AnchorX2.Value, dim.AnchorY2.Value);
                var c1 = circles.OrderBy(c => double.Hypot(c.Raw.X1 - p1.X, c.Raw.Y1 - p1.Y)).FirstOrDefault();
                var c2 = circles.OrderBy(c => double.Hypot(c.Raw.X1 - p2.X, c.Raw.Y1 - p2.Y)).FirstOrDefault();
                if (c1.Item is not null && c2.Item is not null && c1.Item.Id != c2.Item.Id)
                {
                    var d1 = double.Hypot(c1.Raw.X1 - p1.X, c1.Raw.Y1 - p1.Y);
                    var d2 = double.Hypot(c2.Raw.X1 - p2.X, c2.Raw.Y1 - p2.Y);
                    var snapTol = Math.Max(2.0, Math.Max(c1.Raw.Radius, c2.Raw.Radius) * 0.45);
                    if (d1 <= snapTol && d2 <= snapTol)
                    {
                        var trueDist = double.Hypot(c2.Raw.X1 - c1.Raw.X1, c2.Raw.Y1 - c1.Raw.Y1);
                        var nom = useWorldNominal ? (dim.Nominal ?? trueDist) : ((dim.Nominal ?? trueDist) * scale);
                        var lo = dim.LowerTolerance is double ml ? ml * tolUnitFactor : fallbackLower;
                        var hi = dim.UpperTolerance is double mu ? mu * tolUnitFactor : fallbackUpper;
                        created.Add(new MeasurementItem
                        {
                            Name = $"CAD间距 ({dim.CleanText})",
                            Kind = MeasurementKind.Distance,
                            Layer = layerName,
                            ReferenceA = c1.Item.Id,
                            ReferenceB = c2.Item.Id,
                            Nominal = Math.Round(nom, 4),
                            LowerTolerance = Math.Round(lo, 4),
                            UpperTolerance = Math.Round(hi, 4),
                            EvaluateTolerance = dim.HasTolerance
                        });
                        usedAnnos.Add(dim);
                    }
                }
            }
        }

        return created;
    }

    public static void WriteSampleDxf(string path, IEnumerable<(string Kind, double X1, double Y1, double X2, double Y2, double R)> entities)
    {
        var sb = new StringBuilder();
        sb.AppendLine("0\nSECTION\n2\nHEADER\n0\nENDSEC\n0\nSECTION\n2\nENTITIES");
        foreach (var e in entities)
        {
            if (e.Kind == "circle")
                sb.AppendLine($"0\nCIRCLE\n8\nCAD_HOLES\n10\n{e.X1.ToString("R", CultureInfo.InvariantCulture)}\n20\n{e.Y1.ToString("R", CultureInfo.InvariantCulture)}\n40\n{e.R.ToString("R", CultureInfo.InvariantCulture)}");
            else
                sb.AppendLine($"0\nLINE\n8\nCAD_OUTLINE\n10\n{e.X1.ToString("R", CultureInfo.InvariantCulture)}\n20\n{e.Y1.ToString("R", CultureInfo.InvariantCulture)}\n11\n{e.X2.ToString("R", CultureInfo.InvariantCulture)}\n21\n{e.Y2.ToString("R", CultureInfo.InvariantCulture)}");
        }
        sb.AppendLine("0\nENDSEC\n0\nEOF");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    private static double ParseD(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    private static int ParseI(string s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    [GeneratedRegex(@"\\S([+-]?\d+(?:\.\d+)?)\s*[\^/#]\s*([+-]?\d+(?:\.\d+)?);?", RegexOptions.IgnoreCase)]
    private static partial Regex MtextStackRegex();

    [GeneratedRegex(@"\\[A-Za-z][^;]*;")]
    private static partial Regex MtextControlRegex();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"(?:^|[\s(])R\s*\d", RegexOptions.IgnoreCase)]
    private static partial Regex RadiusPrefixRegex();

    [GeneratedRegex(@"±\s*(\d+(?:\.\d+)?)")]
    private static partial Regex SymTolRegex();

    [GeneratedRegex(@"([+-]\s*\d+(?:\.\d+)?)\s*(?:/|\s)\s*([+-]\s*\d+(?:\.\d+)?)")]
    private static partial Regex AsymTolRegex();

    [GeneratedRegex(@"(\d+(?:\.\d+)?)")]
    private static partial Regex NominalRegex();
}
