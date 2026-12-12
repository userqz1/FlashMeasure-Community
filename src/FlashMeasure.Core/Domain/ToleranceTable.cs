using System.Globalization;
using System.Text.Json;

namespace FlashMeasure.Core;

public sealed record ToleranceBand(double MaxSize, double Tolerance);

public sealed class ToleranceTablePreset
{
    public string Name { get; set; } = "自定义公差表";
    public string Description { get; set; } = "";
    public bool IsBuiltIn { get; set; }
    /// <summary>Optional ISO 2768-2 (GB/T 1184) general geometrical tolerance class: "" (none), "H", "K", or "L".</summary>
    public string GeometricClass { get; set; } = "";
    public List<ToleranceBand> LinearBands { get; set; } = [];
    public List<ToleranceBand> AngleBands { get; set; } = [];

    public double LookupLinear(double absNominal)
    {
        if (LinearBands.Count == 0) return 0;
        foreach (var b in LinearBands.OrderBy(x => x.MaxSize))
            if (absNominal <= b.MaxSize) return b.Tolerance;
        return LinearBands.OrderBy(x => x.MaxSize).Last().Tolerance;
    }

    /// <summary>ISO 2768-1 Table 3 angular general tolerance looked up by the length of the shorter side in mm.</summary>
    public double LookupAngle(double shorterSideMm)
    {
        if (AngleBands.Count == 0) return 0;
        var key = double.IsFinite(shorterSideMm) && shorterSideMm > 0 ? shorterSideMm : 10.0;
        foreach (var b in AngleBands.OrderBy(x => x.MaxSize))
            if (key <= b.MaxSize) return b.Tolerance;
        return AngleBands.OrderBy(x => x.MaxSize).Last().Tolerance;
    }
}

/// <summary>
/// ISO 2768-2:1989 (equivalent to GB/T 1184) general geometrical tolerances for classes H (fine), K (medium), and L (coarse):
/// Table 1 (Straightness/Flatness), Table 4 (Circular Run-out), Table 5 (Perpendicularity), Table 6 (Symmetry),
/// plus Clause 5.2 (Circularity) and Clause 5.4 (Parallelism).
/// </summary>
public static class Iso2768Part2
{
    public static readonly ToleranceBand[] StraightnessH = [new(10, 0.02), new(30, 0.05), new(100, 0.10), new(300, 0.20), new(1000, 0.30), new(3000, 0.40)];
    public static readonly ToleranceBand[] StraightnessK = [new(10, 0.05), new(30, 0.10), new(100, 0.20), new(300, 0.40), new(1000, 0.60), new(3000, 0.80)];
    public static readonly ToleranceBand[] StraightnessL = [new(10, 0.10), new(30, 0.20), new(100, 0.40), new(300, 0.80), new(1000, 1.20), new(3000, 1.60)];

    public static readonly ToleranceBand[] PerpendicularityH = [new(100, 0.20), new(300, 0.30), new(1000, 0.40), new(3000, 0.50)];
    public static readonly ToleranceBand[] PerpendicularityK = [new(100, 0.40), new(300, 0.60), new(1000, 0.80), new(3000, 1.00)];
    public static readonly ToleranceBand[] PerpendicularityL = [new(100, 0.60), new(300, 1.00), new(1000, 1.50), new(3000, 2.00)];

    public static readonly ToleranceBand[] SymmetryH = [new(100, 0.50), new(300, 0.50), new(1000, 0.50), new(3000, 0.50)];
    public static readonly ToleranceBand[] SymmetryK = [new(100, 0.60), new(300, 0.60), new(1000, 0.80), new(3000, 1.00)];
    public static readonly ToleranceBand[] SymmetryL = [new(100, 0.60), new(300, 1.00), new(1000, 1.50), new(3000, 2.00)];

    public static string NormalizeClass(string? geoClass) => (geoClass ?? "").Trim().ToUpperInvariant() switch
    {
        "H" => "H",
        "K" => "K",
        "L" => "L",
        _ => ""
    };

    private static double LookupBand(ToleranceBand[] bands, double lengthMm)
    {
        var key = double.IsFinite(lengthMm) && lengthMm > 0 ? lengthMm : bands[0].MaxSize;
        foreach (var b in bands)
            if (key <= b.MaxSize) return b.Tolerance;
        return bands[^1].Tolerance;
    }

    public static double LookupStraightness(double lengthMm, string geoClass) => NormalizeClass(geoClass) switch
    {
        "H" => LookupBand(StraightnessH, lengthMm),
        "K" => LookupBand(StraightnessK, lengthMm),
        "L" => LookupBand(StraightnessL, lengthMm),
        _ => 0
    };

    public static double LookupPerpendicularity(double shorterSideMm, string geoClass) => NormalizeClass(geoClass) switch
    {
        "H" => LookupBand(PerpendicularityH, shorterSideMm),
        "K" => LookupBand(PerpendicularityK, shorterSideMm),
        "L" => LookupBand(PerpendicularityL, shorterSideMm),
        _ => 0
    };

    public static double LookupSymmetry(double longerFeatureMm, string geoClass) => NormalizeClass(geoClass) switch
    {
        "H" => LookupBand(SymmetryH, longerFeatureMm),
        "K" => LookupBand(SymmetryK, longerFeatureMm),
        "L" => LookupBand(SymmetryL, longerFeatureMm),
        _ => 0
    };

    public static double LookupCircularRunout(string geoClass) => NormalizeClass(geoClass) switch
    {
        "H" => 0.10,
        "K" => 0.20,
        "L" => 0.50,
        _ => 0
    };

    /// <summary>
    /// Looks up the ISO 2768-2 general geometrical tolerance (mm) for a GD&amp;T measurement kind.
    /// Returns 0 for kinds not governed by ISO 2768-2 (e.g., Position / Profile).
    /// </summary>
    public static double LookupGeometric(MeasurementKind kind, double featureLengthMm, string geoClass, double? associatedLinearTolMm = null)
    {
        var cls = NormalizeClass(geoClass);
        if (cls.Length == 0) return 0;
        return kind switch
        {
            MeasurementKind.Straightness => LookupStraightness(featureLengthMm, cls),
            MeasurementKind.Perpendicularity => LookupPerpendicularity(featureLengthMm, cls),
            MeasurementKind.Symmetry => LookupSymmetry(featureLengthMm, cls),
            MeasurementKind.Concentricity => LookupCircularRunout(cls),
            MeasurementKind.Circularity => associatedLinearTolMm is double dt && dt > 0
                ? Math.Min(dt, LookupCircularRunout(cls))
                : LookupCircularRunout(cls),
            MeasurementKind.Parallelism => associatedLinearTolMm is double st && st > 0
                ? Math.Max(st, LookupStraightness(featureLengthMm, cls))
                : LookupStraightness(featureLengthMm, cls),
            _ => 0
        };
    }
}

/// <summary>Built-in ISO 2768-1/2 general tolerance tables + user-defined .fmtol persistence.</summary>
public static class ToleranceTableStore
{
    public static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static List<ToleranceTablePreset> BuiltInPresets() =>
    [
        new ToleranceTablePreset
        {
            Name = "ISO 2768-fH 精级",
            Description = "ISO 2768-1 精密级（f）尺寸角度 + ISO 2768-2 精级（H）形位一般公差",
            IsBuiltIn = true,
            GeometricClass = "H",
            LinearBands = [new(3, 0.05), new(6, 0.05), new(30, 0.10), new(120, 0.15), new(400, 0.20), new(1000, 0.30), new(2000, 0.50)],
            AngleBands = [new(10, 1.0), new(50, 0.5), new(120, 0.33), new(400, 0.17), new(10000, 0.08)]
        },
        new ToleranceTablePreset
        {
            Name = "ISO 2768-mK 中级",
            Description = "ISO 2768-1 中等级（m）尺寸角度 + ISO 2768-2 中级（K）形位一般公差（机加工默认）",
            IsBuiltIn = true,
            GeometricClass = "K",
            LinearBands = [new(3, 0.10), new(6, 0.10), new(30, 0.20), new(120, 0.30), new(400, 0.50), new(1000, 0.80), new(2000, 1.20)],
            AngleBands = [new(10, 1.0), new(50, 0.5), new(120, 0.33), new(400, 0.17), new(10000, 0.08)]
        },
        new ToleranceTablePreset
        {
            Name = "ISO 2768-cL 粗级",
            Description = "ISO 2768-1 粗糙级（c）尺寸角度 + ISO 2768-2 粗级（L）形位一般公差（冲压/钣金）",
            IsBuiltIn = true,
            GeometricClass = "L",
            LinearBands = [new(3, 0.20), new(6, 0.30), new(30, 0.50), new(120, 0.80), new(400, 1.20), new(1000, 2.00), new(2000, 3.00)],
            AngleBands = [new(10, 1.5), new(50, 1.0), new(120, 0.5), new(400, 0.25), new(10000, 0.17)]
        },
        new ToleranceTablePreset
        {
            Name = "ISO 2768-vL 极粗级",
            Description = "ISO 2768-1 最粗级（v）尺寸角度 + ISO 2768-2 粗级（L）形位一般公差",
            IsBuiltIn = true,
            GeometricClass = "L",
            LinearBands = [new(3, 0.20), new(6, 0.50), new(30, 1.00), new(120, 1.50), new(400, 2.50), new(1000, 4.00), new(2000, 6.00)],
            AngleBands = [new(10, 3.0), new(50, 2.0), new(120, 1.0), new(400, 0.5), new(10000, 0.33)]
        },
        new ToleranceTablePreset
        {
            Name = "精密电子件（±0.02～±0.08）",
            Description = "连接器/精密电子件紧公差预设表",
            IsBuiltIn = true,
            GeometricClass = "H",
            LinearBands = [new(5, 0.02), new(20, 0.03), new(50, 0.05), new(150, 0.08), new(1000, 0.12)],
            AngleBands = [new(10000, 0.25)]
        }
    ];

    public static string DefaultFolder(string dataDir)
    {
        var dir = Path.Combine(dataDir, "tolerance-tables");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static List<ToleranceTablePreset> LoadAll(string dataDir)
    {
        var list = BuiltInPresets();
        var dir = DefaultFolder(dataDir);
        foreach (var file in Directory.EnumerateFiles(dir, "*.fmtol").OrderBy(f => f))
        {
            try
            {
                var preset = Load(file);
                preset.IsBuiltIn = false;
                list.Add(preset);
            }
            catch { }
        }
        return list;
    }

    public static ToleranceTablePreset Load(string path)
    {
        var text = File.ReadAllText(path);
        var preset = JsonSerializer.Deserialize<ToleranceTablePreset>(text, JsonOptions)
            ?? throw new InvalidDataException("公差表文件格式无效。");
        if (string.IsNullOrWhiteSpace(preset.Name))
            preset.Name = Path.GetFileNameWithoutExtension(path);
        return preset;
    }

    public static void Save(ToleranceTablePreset preset, string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        var copy = new ToleranceTablePreset
        {
            Name = string.IsNullOrWhiteSpace(preset.Name) ? "自定义公差表" : preset.Name.Trim(),
            Description = preset.Description ?? "",
            IsBuiltIn = false,
            GeometricClass = Iso2768Part2.NormalizeClass(preset.GeometricClass),
            LinearBands = preset.LinearBands.Where(b => double.IsFinite(b.MaxSize) && b.MaxSize > 0 && double.IsFinite(b.Tolerance) && b.Tolerance > 0).OrderBy(b => b.MaxSize).ToList(),
            AngleBands = preset.AngleBands.Where(b => double.IsFinite(b.MaxSize) && b.MaxSize > 0 && double.IsFinite(b.Tolerance) && b.Tolerance > 0).OrderBy(b => b.MaxSize).ToList()
        };
        if (copy.LinearBands.Count == 0)
            throw new InvalidOperationException("公差表至少需要一条有效的线性尺寸分段。");
        File.WriteAllText(path, JsonSerializer.Serialize(copy, JsonOptions));
    }

    public static double UnitScaleFromMm(string? unit) => (unit ?? "mm").Trim().ToLowerInvariant() switch
    {
        "um" or "µm" or "μm" => 1000.0,
        "inch" or "in" => 1.0 / 25.4,
        _ => 1.0
    };

    /// <summary>
    /// Resolves the ISO 2768-1 Table 3 shorter-side length (in mm) for an angle measurement item.
    /// Falls back to the conservative &lt;= 10 mm band when source side lengths are unavailable or uncalibrated,
    /// avoiding the defect of passing angle degrees into mm length bands.
    /// </summary>
    public static double ResolveAngleShortLegMm(MeasurementProgram program, RunResult? lastRun, MeasurementItem item, double unitScale)
    {
        if (program.Calibration.Method == "none" || unitScale <= 0 || !double.IsFinite(unitScale))
            return 10.0;

        double? RefLengthMm(string? refId)
        {
            if (string.IsNullOrWhiteSpace(refId)) return null;
            var res = lastRun?.Items.FirstOrDefault(r => string.Equals(r.ItemId, refId, StringComparison.Ordinal));
            if (res is { Value: double v } && double.IsFinite(v) && v > 0 && res.Unit != "°")
            {
                var scale = UnitScaleFromMm(res.Unit);
                if (scale > 0 && res.Unit != "px") return v / scale;
            }
            var src = program.Items.FirstOrDefault(i => string.Equals(i.Id, refId, StringComparison.Ordinal));
            if (src is not null && MeasurementCatalog.IsLineKind(src.Kind))
            {
                if (program.Calibration.ProjectiveMatrix is { Length: 9 } h)
                {
                    static (double X, double Y)? MapH(double[] m, double x, double y)
                    {
                        var w = m[6] * x + m[7] * y + m[8];
                        if (!double.IsFinite(w) || Math.Abs(w) < 1e-12) return null;
                        return ((m[0] * x + m[1] * y + m[2]) / w, (m[3] * x + m[4] * y + m[5]) / w);
                    }
                    if (MapH(h, src.Roi.X1, src.Roi.Y1) is { } p1 && MapH(h, src.Roi.X2, src.Roi.Y2) is { } p2)
                    {
                        var dx = p2.X - p1.X;
                        var dy = p2.Y - p1.Y;
                        var worldLen = Math.Sqrt(dx * dx + dy * dy);
                        if (worldLen > 0 && double.IsFinite(worldLen))
                            return worldLen / unitScale;
                    }
                }
                else if (program.Calibration.ImagePoints.Count >= 2 && program.Calibration.WorldPoints.Count >= 2)
                {
                    var ip0 = program.Calibration.ImagePoints[0];
                    var ip1 = program.Calibration.ImagePoints[1];
                    var wp0 = program.Calibration.WorldPoints[0];
                    var wp1 = program.Calibration.WorldPoints[1];
                    var imgDist = Math.Sqrt(Math.Pow(ip1.X - ip0.X, 2) + Math.Pow(ip1.Y - ip0.Y, 2));
                    var wrdDist = Math.Sqrt(Math.Pow(wp1.X - wp0.X, 2) + Math.Pow(wp1.Y - wp0.Y, 2));
                    var roiPx = Math.Sqrt(Math.Pow(src.Roi.X2 - src.Roi.X1, 2) + Math.Pow(src.Roi.Y2 - src.Roi.Y1, 2));
                    if (imgDist > 1e-6 && wrdDist > 1e-6 && roiPx > 0)
                        return (roiPx * (wrdDist / imgDist)) / unitScale;
                }
            }
            return null;
        }

        var lenA = RefLengthMm(item.ReferenceA);
        var lenB = RefLengthMm(item.ReferenceB);
        if (lenA is double a && lenB is double b) return Math.Min(a, b);
        if (lenA is double onlyA) return onlyA;
        if (lenB is double onlyB) return onlyB;
        return 10.0;
    }

    /// <summary>Resolves the reference feature length or diameter (in mm) used to look up ISO 2768-2 GD&amp;T bands.</summary>
    public static double ResolveGeometricFeatureLengthMm(MeasurementProgram program, RunResult? lastRun, MeasurementItem item, double unitScale)
    {
        if (program.Calibration.Method == "none" || unitScale <= 0 || !double.IsFinite(unitScale))
            return 10.0;

        double? FeatureLenMm(string? refId)
        {
            if (string.IsNullOrWhiteSpace(refId)) return null;
            var res = lastRun?.Items.FirstOrDefault(r => string.Equals(r.ItemId, refId, StringComparison.Ordinal));
            if (res is { Value: double v } && double.IsFinite(v) && v > 0 && res.Unit != "°" && res.Unit != "px")
            {
                var s = UnitScaleFromMm(res.Unit);
                if (s > 0)
                {
                    var valMm = v / s;
                    var srcItem = program.Items.FirstOrDefault(i => string.Equals(i.Id, refId, StringComparison.Ordinal));
                    if (srcItem is { Kind: MeasurementKind.Circle or MeasurementKind.Arc } && srcItem.ValueMode == "radius")
                        return valMm * 2.0;
                    return valMm;
                }
            }
            var src = program.Items.FirstOrDefault(i => string.Equals(i.Id, refId, StringComparison.Ordinal));
            if (src is null) return null;
            if (MeasurementCatalog.IsCircleKind(src.Kind) || MeasurementCatalog.IsArcKind(src.Kind))
            {
                if (src.Nominal > 0) return (src.ValueMode == "radius" ? src.Nominal * 2.0 : src.Nominal) / unitScale;
            }
            if (MeasurementCatalog.IsLineKind(src.Kind) && program.Calibration.ProjectiveMatrix is { Length: 9 } h)
            {
                static (double X, double Y)? MapH(double[] m, double x, double y)
                {
                    var w = m[6] * x + m[7] * y + m[8];
                    if (!double.IsFinite(w) || Math.Abs(w) < 1e-12) return null;
                    return ((m[0] * x + m[1] * y + m[2]) / w, (m[3] * x + m[4] * y + m[5]) / w);
                }
                if (MapH(h, src.Roi.X1, src.Roi.Y1) is { } p1 && MapH(h, src.Roi.X2, src.Roi.Y2) is { } p2)
                {
                    var len = Math.Sqrt(Math.Pow(p2.X - p1.X, 2) + Math.Pow(p2.Y - p1.Y, 2));
                    if (len > 0 && double.IsFinite(len)) return len / unitScale;
                }
            }
            return null;
        }

        var lenA = FeatureLenMm(item.ReferenceA);
        var lenB = FeatureLenMm(item.ReferenceB);
        if (item.Kind == MeasurementKind.Perpendicularity)
        {
            if (lenA is double a && lenB is double b) return Math.Min(a, b);
            return lenA ?? lenB ?? 10.0;
        }
        if (item.Kind is MeasurementKind.Symmetry or MeasurementKind.Parallelism)
        {
            if (lenA is double a && lenB is double b) return Math.Max(a, b);
            return lenA ?? lenB ?? 10.0;
        }
        return lenA ?? lenB ?? 10.0;
    }

    /// <summary>Computes the tolerance magnitude (in the program's active unit) for an item under a preset (ISO 2768-1 + ISO 2768-2).</summary>
    public static double ResolvePresetToleranceInUnit(
        MeasurementProgram program,
        RunResult? lastRun,
        MeasurementItem item,
        ToleranceTablePreset preset,
        double unitScale,
        double nominalInUnit)
    {
        var isAngle = item.Kind == MeasurementKind.Angle
                   || (item.Kind == MeasurementKind.Chamfer && item.ValueMode == "angle")
                   || (item.Kind == MeasurementKind.Thread && item.ValueMode == "flank-angle")
                   || (MeasurementCatalog.IsPitchKind(item.Kind) && item.PitchMeasureType == "angle");
        if (isAngle)
        {
            var shortLegMm = ResolveAngleShortLegMm(program, lastRun, item, unitScale);
            return preset.LookupAngle(shortLegMm);
        }

        if (MeasurementCatalog.IsGeometricTolerance(item.Kind))
        {
            var geoClass = Iso2768Part2.NormalizeClass(preset.GeometricClass);
            if (geoClass.Length > 0)
            {
                var featLenMm = ResolveGeometricFeatureLengthMm(program, lastRun, item, unitScale);
                double? assocLinearTolMm = null;
                if (item.Kind == MeasurementKind.Circularity)
                {
                    var refCircle = program.Items.FirstOrDefault(i => i.Id == item.ReferenceA);
                    if (refCircle is not null && refCircle.EvaluateTolerance
                        && refCircle.EvaluateLowerTolerance && refCircle.EvaluateUpperTolerance
                        && refCircle.UpperTolerance > refCircle.LowerTolerance)
                    {
                        assocLinearTolMm = (refCircle.UpperTolerance - refCircle.LowerTolerance) / unitScale;
                    }
                    else
                    {
                        // ISO 2768-2 Clause 5.2: numerical value of diameter tolerance (= 2 × ±t for symmetric ISO 2768-1)
                        assocLinearTolMm = 2.0 * preset.LookupLinear(featLenMm);
                    }
                }
                var gdtMm = Iso2768Part2.LookupGeometric(item.Kind, featLenMm, geoClass, assocLinearTolMm);
                // ISO 2768-2 does not govern Position or Profile (returns 0 → skip instead of fabricating a fake tolerance)
                return gdtMm > 0 ? Math.Round(gdtMm * unitScale, 5) : 0;
            }
            // Fallback for custom user tables without an ISO 2768-2 class
            var gdtFallbackMm = preset.LookupLinear(Math.Abs(nominalInUnit) / unitScale);
            return Math.Round(gdtFallbackMm * unitScale, 5);
        }

        var nominalMm = Math.Abs(nominalInUnit) / unitScale;
        var tolMm = preset.LookupLinear(nominalMm);
        return Math.Round(tolMm * unitScale, 5);
    }

    public static int ApplyToProgram(
        MeasurementProgram program,
        RunResult? lastRun,
        ToleranceTablePreset preset,
        bool fillMissingNominal = true,
        bool with80PercentWarning = true,
        bool overwriteExisting = true)
    {
        var applied = 0;
        var unit = program.Calibration.Method == "none" ? "px" : program.Calibration.Unit;
        var unitScale = UnitScaleFromMm(unit);
        foreach (var item in program.Items)
        {
            if (MeasurementCatalog.IsReferenceItem(item)) continue;
            if (item.HideLabel && !item.EvaluateTolerance) continue;
            if (!overwriteExisting && item.EvaluateTolerance) continue;
            // Skip non-linear-dimension items whose units (mm², custom formula) are incompatible with ISO 2768 linear bands
            if (item.Kind == MeasurementKind.Calculation) continue;
            if (item.Kind == MeasurementKind.AreaPerimeter && (string.IsNullOrEmpty(item.ValueMode) || item.ValueMode == "area")) continue;

            var isGdt = MeasurementCatalog.IsGeometricTolerance(item.Kind);
            var isCumulativePitch = MeasurementCatalog.IsPitchKind(item.Kind) && item.PitchMeasureType is "cumulative" or "partial-cumulative";
            var res = lastRun?.Items.FirstOrDefault(r => r.ItemId == item.Id);
            if (fillMissingNominal && !isGdt && !isCumulativePitch && Math.Abs(item.Nominal) < 1e-12 && res?.Value is double mv && double.IsFinite(mv))
                item.Nominal = Math.Round(mv, item.Kind == MeasurementKind.Angle ? 1 : 2);
            var tol = ResolvePresetToleranceInUnit(program, lastRun, item, preset, unitScale, item.Nominal);
            if (tol <= 0) continue;
            item.EvaluateTolerance = true;
            if (isGdt)
            {
                item.Nominal = 0;
                item.LowerTolerance = 0;
                item.UpperTolerance = tol;
                item.EvaluateLowerTolerance = false;
                item.EvaluateUpperTolerance = true;
                item.WarningLowerTolerance = null;
                item.WarningUpperTolerance = with80PercentWarning ? Math.Round(tol * 0.8, 5) : null;
            }
            else
            {
                item.EvaluateLowerTolerance = true;
                item.EvaluateUpperTolerance = true;
                item.LowerTolerance = -tol;
                item.UpperTolerance = tol;
                if (with80PercentWarning)
                {
                    var w = Math.Round(tol * 0.8, 5);
                    item.WarningLowerTolerance = -w;
                    item.WarningUpperTolerance = w;
                }
                else
                {
                    item.WarningLowerTolerance = null;
                    item.WarningUpperTolerance = null;
                }
            }
            applied++;
        }
        return applied;
    }
}
