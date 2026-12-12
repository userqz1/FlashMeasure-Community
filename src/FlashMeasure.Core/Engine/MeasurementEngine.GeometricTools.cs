using QiVision;
using O = QiVision.QOperatorSet;

namespace FlashMeasure.Core;

/// <summary>
/// ISO 965-1 / ISO 965-2 metric coarse thread tolerance specifications (mm)
/// for external class 6g and internal class 6H across M1 to M30.
/// </summary>
public sealed record ThreadToleranceSpec(
    string Code,
    string Size,
    string Class,
    bool IsExternal,
    double NominalMajorMm,
    double PitchMm,
    double MajorMinMm,
    double? MajorMaxMm,
    double PitchMinMm,
    double PitchMaxMm,
    double MinorMinMm,
    double MinorMaxMm);

public static class ThreadToleranceCatalog
{
    public static IReadOnlyList<ThreadToleranceSpec> All { get; } =
    [
        // External 6g (ISO 965-2 coarse)
        new("M1-6g",   "M1",   "6g", true,  1.0,  0.25, 0.915,  0.982,  0.764,  0.820,  0.613,  0.675),
        new("M1.6-6g", "M1.6", "6g", true,  1.6,  0.35, 1.496,  1.581,  1.291,  1.354,  1.075,  1.151),
        new("M2-6g",   "M2",   "6g", true,  2.0,  0.40, 1.886,  1.981,  1.654,  1.721,  1.423,  1.490),
        new("M2.5-6g", "M2.5", "6g", true,  2.5,  0.45, 2.380,  2.480,  2.117,  2.188,  1.855,  1.928),
        new("M3-6g",   "M3",   "6g", true,  3.0,  0.50, 2.874,  2.980,  2.580,  2.655,  2.272,  2.367),
        new("M4-6g",   "M4",   "6g", true,  4.0,  0.70, 3.838,  3.978,  3.433,  3.523,  3.002,  3.119),
        new("M5-6g",   "M5",   "6g", true,  5.0,  0.80, 4.826,  4.976,  4.361,  4.456,  3.869,  3.995),
        new("M6-6g",   "M6",   "6g", true,  6.0,  1.00, 5.794,  5.974,  5.212,  5.324,  4.596,  4.747),
        new("M8-6g",   "M8",   "6g", true,  8.0,  1.25, 7.760,  7.972,  7.042,  7.160,  6.272,  6.438),
        new("M10-6g",  "M10",  "6g", true, 10.0,  1.50, 9.732,  9.968,  8.862,  8.994,  7.938,  8.128),
        new("M12-6g",  "M12",  "6g", true, 12.0,  1.75, 11.701, 11.966, 10.679, 10.829, 9.601,  9.819),
        new("M16-6g",  "M16",  "6g", true, 16.0,  2.00, 15.682, 15.962, 14.503, 14.663, 13.271, 13.508),
        new("M20-6g",  "M20",  "6g", true, 20.0,  2.50, 19.623, 19.958, 18.164, 18.334, 16.624, 16.891),
        new("M24-6g",  "M24",  "6g", true, 24.0,  3.00, 23.577, 23.952, 21.803, 22.003, 19.955, 20.271),
        new("M30-6g",  "M30",  "6g", true, 30.0,  3.50, 29.522, 29.947, 27.462, 27.674, 25.306, 25.653),
        // Internal 6H (ISO 965-2 coarse: internal thread major diameter only specifies a minimum limit D_min, no upper limit)
        new("M1-6H",   "M1",   "6H", false, 1.0,  0.25, 1.000,  null,   0.838,  0.913,  0.729,  0.800),
        new("M1.6-6H", "M1.6", "6H", false, 1.6,  0.35, 1.600,  null,   1.373,  1.458,  1.221,  1.321),
        new("M2-6H",   "M2",   "6H", false, 2.0,  0.40, 2.000,  null,   1.740,  1.830,  1.567,  1.679),
        new("M2.5-6H", "M2.5", "6H", false, 2.5,  0.45, 2.500,  null,   2.208,  2.303,  2.013,  2.138),
        new("M3-6H",   "M3",   "6H", false, 3.0,  0.50, 3.000,  null,   2.675,  2.775,  2.459,  2.599),
        new("M4-6H",   "M4",   "6H", false, 4.0,  0.70, 4.000,  null,   3.545,  3.663,  3.242,  3.422),
        new("M5-6H",   "M5",   "6H", false, 5.0,  0.80, 5.000,  null,   4.480,  4.605,  4.134,  4.334),
        new("M6-6H",   "M6",   "6H", false, 6.0,  1.00, 6.000,  null,   5.350,  5.500,  4.917,  5.153),
        new("M8-6H",   "M8",   "6H", false, 8.0,  1.25, 8.000,  null,   7.188,  7.348,  6.647,  6.912),
        new("M10-6H",  "M10",  "6H", false, 10.0, 1.50, 10.000, null,   9.026,  9.206,  8.376,  8.676),
        new("M12-6H",  "M12",  "6H", false, 12.0, 1.75, 12.000, null,   10.863, 11.063, 10.106, 10.441),
        new("M16-6H",  "M16",  "6H", false, 16.0, 2.00, 16.000, null,   14.701, 14.913, 13.835, 14.210),
        new("M20-6H",  "M20",  "6H", false, 20.0, 2.50, 20.000, null,   18.376, 18.600, 17.294, 17.744),
        new("M24-6H",  "M24",  "6H", false, 24.0, 3.00, 24.000, null,   22.051, 22.316, 20.752, 21.252),
        new("M30-6H",  "M30",  "6H", false, 30.0, 3.50, 30.000, null,   27.727, 28.007, 26.211, 26.771)
    ];

    public static bool TryGet(string? code, out ThreadToleranceSpec? spec)
    {
        spec = null;
        if (string.IsNullOrWhiteSpace(code)) return false;
        var normalized = code.Trim().Replace(' ', '-').Replace('_', '-');
        spec = All.FirstOrDefault(s => string.Equals(s.Code, normalized, StringComparison.OrdinalIgnoreCase));
        if (spec is not null) return true;
        // Allow shorthand like "M6" -> default external "M6-6g"
        spec = All.FirstOrDefault(s => s.IsExternal && string.Equals(s.Size, normalized, StringComparison.OrdinalIgnoreCase));
        return spec is not null;
    }

    public static (double Nominal, double LowerTolerance, double UpperTolerance)? GetToleranceBand(string? code, string valueMode)
    {
        var ex = GetToleranceBandEx(code, valueMode);
        return ex is null ? null : (ex.Value.Nominal, ex.Value.LowerTolerance, ex.Value.UpperTolerance);
    }

    public static (double Nominal, double LowerTolerance, double UpperTolerance, bool EvaluateUpper)? GetToleranceBandEx(string? code, string valueMode)
    {
        if (!TryGet(code, out var spec) || spec is null) return null;
        return valueMode switch
        {
            "minor" => Band(spec.MinorMinMm, spec.MinorMaxMm),
            "pitch-diameter" => Band(spec.PitchMinMm, spec.PitchMaxMm),
            "pitch" => (spec.PitchMm, -Math.Round(spec.PitchMm * 0.03, 4), Math.Round(spec.PitchMm * 0.03, 4), true),
            "flank-angle" => (60.0, -1.5, 1.5, true),
            _ => spec.MajorMaxMm is double maxMm ? Band(spec.MajorMinMm, maxMm) : (spec.MajorMinMm, 0.0, 0.0, false)
        };

        static (double Nominal, double Lower, double Upper, bool EvaluateUpper) Band(double min, double max)
        {
            var mid = Math.Round((min + max) * 0.5, 4);
            return (mid, Math.Round(min - mid, 4), Math.Round(max - mid, 4), true);
        }
    }
}

public sealed partial class MeasurementEngine
{
    private static bool IsDeferredCompositeItem(MeasurementItem item) =>
        item.Kind == MeasurementKind.GaugeLine && !string.IsNullOrWhiteSpace(item.ReferenceA);

    private static bool IsExtendedDerivedItem(MeasurementItem item) =>
        item.Kind is MeasurementKind.ApproxLine or MeasurementKind.ApproxCircle
            or MeasurementKind.MidCircle or MeasurementKind.PointAngleLine
            or MeasurementKind.Thickness or MeasurementKind.CircleCross
        || IsDeferredCompositeItem(item);

    // =========================================================================
    // Dispatcher for Direct instrument 2D Tools (PeakLine, PeakCircle, Thread, Direct GaugeLine)
    // =========================================================================
    private static bool TryMeasureExtendedDirect(QImage image, MeasurementItem item, ItemResult result,
        Func<double, double, ImagePoint> transform, WorldConverter converter, int width, int height)
    {
        switch (item.Kind)
        {
            case MeasurementKind.PeakLine:
                MeasurePeakLine(image, item, result, transform, converter, width, height);
                return true;
            case MeasurementKind.PeakCircle:
                MeasurePeakCircle(image, item, result, transform, converter, width, height);
                return true;
            case MeasurementKind.Thread:
                MeasureThread(image, item, result, transform, converter, width, height);
                return true;
            case MeasurementKind.GaugeLine:
                MeasureGaugeLine(image, item, result, null, transform, converter, width, height);
                return true;
            default:
                return false;
        }
    }

    // =========================================================================
    // Unified Topological Derived Resolver (supports legacy + instrument tools)
    // =========================================================================
    private static bool ProcessExtendedDerivedItems(MeasurementProgram program, RunResult run, WorldConverter converter,
        QImage image, Func<double, double, ImagePoint> transform, int width, int height)
    {
        static bool IsGeometryKind(MeasurementKind k) => k is MeasurementKind.Midpoint or MeasurementKind.Intersection
            or MeasurementKind.ParallelLine or MeasurementKind.PerpendicularLine or MeasurementKind.CircleCenter
            or MeasurementKind.TangentLine or MeasurementKind.TangentCircle or MeasurementKind.CombineLine
            or MeasurementKind.CombineCircle or MeasurementKind.ApproxLine or MeasurementKind.ApproxCircle
            or MeasurementKind.MidCircle or MeasurementKind.PointAngleLine or MeasurementKind.GaugeLine
            or MeasurementKind.CornerRadius or MeasurementKind.Chamfer or MeasurementKind.Slot;

        var programIds = program.Items.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        var pending = program.Items
            .Where(i => MeasurementCatalog.IsDerived(i.Kind) || IsDeferredCompositeItem(i))
            .ToList();

        IEnumerable<string> DatumDependencies(string selfId)
        {
            if (!program.Datum.Enabled) yield break;
            var d = program.Datum;
            if (d.Mode == "best-fit")
            {
                if (d.BestFitItemIds is { Count: > 0 })
                {
                    foreach (var id in d.BestFitItemIds)
                        if (!string.IsNullOrWhiteSpace(id) && id != selfId && programIds.Contains(id))
                            yield return id;
                }
                yield break;
            }
            if (!string.IsNullOrWhiteSpace(d.LineItemId) && d.LineItemId != selfId && programIds.Contains(d.LineItemId))
                yield return d.LineItemId;
            if (d.Mode == "two-lines" && !string.IsNullOrWhiteSpace(d.SecondLineItemId) && d.SecondLineItemId != selfId && programIds.Contains(d.SecondLineItemId))
                yield return d.SecondLineItemId;
            if (d.Mode == "line-point" && !string.IsNullOrWhiteSpace(d.PointItemId) && d.PointItemId != selfId && programIds.Contains(d.PointItemId))
                yield return d.PointItemId;
        }

        IEnumerable<string> References(MeasurementItem item)
        {
            if (item.Kind == MeasurementKind.Calculation)
            {
                IReadOnlyList<string> names;
                try { names = FormulaEvaluator.ExtractReferencedNames(item.Formula); }
                catch { yield break; }
                foreach (var name in names)
                {
                    var match = program.Items.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal))
                             ?? program.Items.FirstOrDefault(p => string.Equals(p.Id, name, StringComparison.Ordinal));
                    yield return match?.Id ?? ("__missing__:" + name);
                }
                yield break;
            }
            if (item.Kind is MeasurementKind.ApproxLine or MeasurementKind.ApproxCircle)
            {
                foreach (var id in CollectReferenceIdList(item)) yield return id;
                yield break;
            }
            if (item.Kind == MeasurementKind.GaugeLine)
            {
                if (!string.IsNullOrWhiteSpace(item.ReferenceA)) yield return item.ReferenceA;
                yield break;
            }
            yield return item.ReferenceA;
            if (item.Kind is MeasurementKind.Distance or MeasurementKind.Angle or MeasurementKind.Midpoint or MeasurementKind.Intersection
                or MeasurementKind.ParallelLine or MeasurementKind.PerpendicularLine or MeasurementKind.TangentLine or MeasurementKind.TangentCircle
                or MeasurementKind.CombineLine or MeasurementKind.CombineCircle
                or MeasurementKind.Parallelism or MeasurementKind.Perpendicularity or MeasurementKind.Concentricity or MeasurementKind.Symmetry
                or MeasurementKind.MidCircle or MeasurementKind.Thickness
                or MeasurementKind.CornerRadius or MeasurementKind.Chamfer or MeasurementKind.Slot)
                yield return item.ReferenceB;
            if ((item.Kind == MeasurementKind.TangentCircle && item.ValueMode == "reference-radius") ||
                (item.Kind == MeasurementKind.Symmetry && item.ValueMode == "pair-to-datum") ||
                (item.Kind is MeasurementKind.CombineLine or MeasurementKind.CombineCircle && !string.IsNullOrWhiteSpace(item.ReferenceC)))
                yield return item.ReferenceC;
            if (MeasurementCatalog.IsGeometricTolerance(item.Kind) && item.MaterialCondition is "MMC" or "LMC" && !string.IsNullOrWhiteSpace(item.SizeReferenceId))
                yield return item.SizeReferenceId;
            if (item.Kind is MeasurementKind.PointAngleLine or MeasurementKind.CircleCross or MeasurementKind.CoordinateX
                or MeasurementKind.CoordinateY or MeasurementKind.Position
                || (item.Kind == MeasurementKind.Distance && item.ValueMode is "x" or "y"))
            {
                foreach (var did in DatumDependencies(item.Id)) yield return did;
            }
        }

        bool IsReady(MeasurementItem item) => References(item).All(id => run.Items.Any(r => r.ItemId == id));

        ItemResult Ref(string id)
        {
            var r = run.Items.FirstOrDefault(r => r.ItemId == id);
            if (r is null || r.Verdict == "未测出" || r.Geometry.Count == 0)
                throw new InvalidOperationException("引用要素未测出或不存在。");
            return r;
        }

        (double X, double Y, double Angle) Frame()
        {
            if (!program.Datum.Enabled) return (0, 0, 0);
            return TransformDatum(program, run, converter)
                ?? throw new InvalidOperationException("基准要素未测出，不能计算基准方向或坐标。");
        }

        var pitchDatumApplied = false;
        while (pending.Count > 0)
        {
            var ready = pending.FirstOrDefault(i => IsGeometryKind(i.Kind) && IsReady(i))
                     ?? pending.FirstOrDefault(i => i.Kind != MeasurementKind.Calculation && IsReady(i));
            if (ready is null)
            {
                if (program.Datum.Enabled && !pitchDatumApplied)
                {
                    var datumOrigin = TransformDatum(program, run, converter);
                    if (datumOrigin is not null)
                    {
                        ApplyDatumToLinearPitchAngles(program, run, datumOrigin.Value.Angle);
                        pitchDatumApplied = true;
                    }
                }
                ready = pending.FirstOrDefault(IsReady);
            }
            if (ready is null)
            {
                foreach (var missing in pending)
                {
                    var failed = NewResult(missing, converter.Unit);
                    failed.Message = "引用要素不存在、形成循环或引用顺序无法解析。";
                    run.Items.Add(failed);
                }
                break;
            }
            pending.Remove(ready);
            var result = NewResult(ready, converter.Unit);
            try
            {
                MeasurementCatalog.ValidateMode(ready);
                DeriveOne(ready, result);
                ApplyMaterialConditionBonus(program, run, ready, result);
                Judge(ready, result);
                ApplyBurrNotchCheck(program, ready, result, transform, converter);
            }
            catch (Exception e)
            {
                result.Value = null;
                result.Verdict = "未测出";
                result.Message = e.Message;
            }
            run.Items.Add(result);
        }
        return pitchDatumApplied;

        void DeriveOne(MeasurementItem item, ItemResult result)
        {
            switch (item.Kind)
            {
                case MeasurementKind.ApproxLine:
                    DeriveApproxLine(item, result, run, converter);
                    return;
                case MeasurementKind.ApproxCircle:
                    DeriveApproxCircle(item, result, run, converter);
                    return;
                case MeasurementKind.MidCircle:
                    DeriveMidCircle(item, result, Ref(item.ReferenceA), Ref(item.ReferenceB), converter);
                    return;
                case MeasurementKind.PointAngleLine:
                    DerivePointAngleLine(program, item, result, Ref(item.ReferenceA), Frame, converter);
                    return;
                case MeasurementKind.Thickness:
                    DeriveThickness(item, result, Ref(item.ReferenceA), Ref(item.ReferenceB), converter);
                    return;
                case MeasurementKind.CircleCross:
                    DeriveCircleCross(program, item, result, Ref(item.ReferenceA), Frame, converter);
                    return;
                case MeasurementKind.GaugeLine:
                    MeasureGaugeLine(image, item, result, Ref(item.ReferenceA), transform, converter, width, height);
                    return;
                case MeasurementKind.CornerRadius:
                    DeriveCornerRadius(image, item, result, Ref(item.ReferenceA), Ref(item.ReferenceB), converter, width, height);
                    return;
                case MeasurementKind.Chamfer:
                    DeriveChamfer(image, item, result, Ref(item.ReferenceA), Ref(item.ReferenceB), converter, width, height);
                    return;
                case MeasurementKind.Slot:
                    DeriveSlot(image, item, result, Ref(item.ReferenceA), Ref(item.ReferenceB), converter, width, height);
                    return;
            }

            if (item.Kind == MeasurementKind.Calculation)
            {
                var evaluated = FormulaEvaluator.Evaluate(item.Formula, name =>
                {
                    var target = run.Items.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.Ordinal))
                              ?? run.Items.FirstOrDefault(r => string.Equals(r.ItemId, name, StringComparison.Ordinal));
                    if (target is null) throw new InvalidOperationException($"公式引用了不存在的测量项目「{name}」。");
                    if (target.Verdict == "未测出" || target.Value is not double val || !double.IsFinite(val))
                        throw new InvalidOperationException($"公式引用的项目「{name}」未测出有效数值。");
                    return val;
                });
                result.Value = evaluated;
                result.Unit = string.IsNullOrEmpty(item.FormulaUnit) || item.FormulaUnit == "auto"
                    ? converter.Unit
                    : item.FormulaUnit == "none" ? "" : item.FormulaUnit;
                result.Message = $"公式：{item.Formula}";
                return;
            }

            if (item.ValueMode == "minimum-zone" && item.Kind is (MeasurementKind.Straightness or MeasurementKind.Circularity))
            {
                var source = program.Items.FirstOrDefault(i => i.Id == item.ReferenceA)
                    ?? throw new InvalidOperationException("引用的实测要素不存在。");
                var previous = run.Items.FirstOrDefault(i => i.ItemId == source.Id && i.Verdict != "未测出");
                EvaluateMinimumZone(item, result, source, previous, image, transform, converter, width, height);
                return;
            }

            var a = Ref(item.ReferenceA);
            ItemResult? b = null;
            if (item.Kind is MeasurementKind.Distance or MeasurementKind.Angle or MeasurementKind.Midpoint or MeasurementKind.Intersection
                or MeasurementKind.ParallelLine or MeasurementKind.PerpendicularLine or MeasurementKind.TangentLine or MeasurementKind.TangentCircle
                or MeasurementKind.CombineLine or MeasurementKind.CombineCircle
                or MeasurementKind.Parallelism or MeasurementKind.Perpendicularity or MeasurementKind.Concentricity or MeasurementKind.Symmetry)
                b = Ref(item.ReferenceB);
            ItemResult? c = null;
            if (item.Kind == MeasurementKind.TangentCircle && item.ValueMode == "reference-radius")
                c = run.Items.FirstOrDefault(r => r.ItemId == item.ReferenceC) ?? throw new InvalidOperationException("半径参考测量不存在。");
            else if ((item.Kind == MeasurementKind.Symmetry && item.ValueMode == "pair-to-datum") ||
                     (item.Kind is MeasurementKind.CombineLine or MeasurementKind.CombineCircle && !string.IsNullOrWhiteSpace(item.ReferenceC)))
                c = Ref(item.ReferenceC);

            if (item.Kind == MeasurementKind.CombineLine) { DeriveCombineLine(item, result, a, b!, c, converter); return; }
            if (item.Kind == MeasurementKind.CombineCircle) { DeriveCombineCircle(item, result, a, b!, c, converter); return; }

            if (TryDeriveTangency(item, result, a, b, c, converter)) return;
            if (TryDeriveGeometricTolerance(item, result, a, b, c, Frame, converter)) return;

            var ga = converter.Convert(a.Geometry); var gb = b is null ? null : converter.Convert(b.Geometry);
            switch (item.Kind)
            {
                case MeasurementKind.CircleCenter:
                    if (!MeasurementCatalog.IsCircleKind(a.Kind) && !MeasurementCatalog.IsArcKind(a.Kind)) throw new InvalidOperationException("中心点必须引用圆或圆弧。");
                    result.Geometry = [a.Geometry[0]];
                    result.EvaluationMethod = $"圆心提取（「{a.Name}」）";
                    return;
                case MeasurementKind.Midpoint:
                {
                    var pa = Center(ga); var pb = Center(gb!);
                    var midW = new ImagePoint((pa.X + pb.X) / 2, (pa.Y + pb.Y) / 2);
                    result.Geometry = converter.ImageFromWorld([midW]);
                    var paImg = Center(a.Geometry); var pbImg = Center(b!.Geometry);
                    if (Distance(paImg, pbImg) > 3.0)
                        result.ExtensionLines = [[paImg, pbImg]];
                    result.EvaluationMethod = $"两点中点（「{a.Name}」—「{b.Name}」）";
                    return;
                }
                case MeasurementKind.Intersection:
                {
                    var interW = LineIntersection(ga, gb!);
                    var interImg = converter.ImageFromWorld([interW])[0];
                    result.Geometry = [interImg];
                    var exts = new List<List<ImagePoint>>(2);
                    AppendLineExtensionToPoint(a.Geometry, interImg, exts);
                    AppendLineExtensionToPoint(b!.Geometry, interImg, exts);
                    result.ExtensionLines = exts;
                    result.EvaluationMethod = $"两直线交点（「{a.Name}」×「{b.Name}」）";
                    return;
                }
                case MeasurementKind.ParallelLine:
                    DeriveParallelLine(result, a, b!, converter);
                    return;
                case MeasurementKind.PerpendicularLine:
                    DerivePerpendicularLine(result, a, b!, converter);
                    return;
                case MeasurementKind.Angle:
                {
                    if (!MeasurementCatalog.IsLineKind(a.Kind) || !MeasurementCatalog.IsLineKind(b!.Kind)) throw new InvalidOperationException("角度测量需要两条直线。");
                    var ux = ga[1].X - ga[0].X; var uy = ga[1].Y - ga[0].Y; var vx = gb![1].X - gb[0].X; var vy = gb[1].Y - gb[0].Y;
                    var norm = Math.Sqrt((ux * ux + uy * uy) * (vx * vx + vy * vy)); if (norm < 1e-12) throw new InvalidOperationException("直线长度不足，不能计算夹角。");
                    var acute = Math.Acos(Math.Clamp(Math.Abs((ux * vx + uy * vy) / norm), 0, 1)) * 180 / Math.PI;
                    var isObtuse = item.ValueMode == "obtuse";
                    result.Value = isObtuse ? 180 - acute : acute;
                    result.Unit = "°";

                    // Compute true instrument layout spec vertex, angle arc span, and dashed extension rays in image coordinates
                    var a0 = a.Geometry[0]; var a1 = a.Geometry[1];
                    var b0 = b.Geometry[0]; var b1 = b.Geometry[1];
                    var dax = a1.X - a0.X; var day = a1.Y - a0.Y;
                    var dbx = b1.X - b0.X; var dby = b1.Y - b0.Y;
                    var det = dax * dby - day * dbx;
                    var la = Math.Sqrt(dax * dax + day * day);
                    var lb = Math.Sqrt(dbx * dbx + dby * dby);
                    if (la > 1e-6 && lb > 1e-6 && Math.Abs(det) / (la * lb) > 0.015)
                    {
                        var tA = ((b0.X - a0.X) * dby - (b0.Y - a0.Y) * dbx) / det;
                        var vxImg = a0.X + tA * dax;
                        var vyImg = a0.Y + tA * day;
                        var vertex = new ImagePoint(vxImg, vyImg);
                        var midA = new ImagePoint((a0.X + a1.X) * 0.5, (a0.Y + a1.Y) * 0.5);
                        var midB = new ImagePoint((b0.X + b1.X) * 0.5, (b0.Y + b1.Y) * 0.5);
                        var distA = Distance(vertex, midA);
                        var distB = Distance(vertex, midB);
                        var maxSpan = Math.Max(la, lb) * 4.5 + 300.0;
                        if (double.IsFinite(vxImg) && double.IsFinite(vyImg) && distA <= maxSpan && distB <= maxSpan)
                        {
                            // Orient ray A from vertex toward line A's midpoint, and ray B toward line B's midpoint
                            var rAx = dax / la; var rAy = day / la;
                            if ((midA.X - vxImg) * rAx + (midA.Y - vyImg) * rAy < 0) { rAx = -rAx; rAy = -rAy; }
                            var rBx = dbx / lb; var rBy = dby / lb;
                            if ((midB.X - vxImg) * rBx + (midB.Y - vyImg) * rBy < 0) { rBx = -rBx; rBy = -rBy; }

                            // Match acute vs obtuse sector requested by item.ValueMode
                            var dotAB = rAx * rBx + rAy * rBy;
                            if ((!isObtuse && dotAB < 0) || (isObtuse && dotAB > 0)) { rBx = -rBx; rBy = -rBy; }

                            // Image-space math angles (CCW from +X, with Y-up matching DrawArcPath)
                            var angA = Math.Atan2(-rAy, rAx) * 180.0 / Math.PI;
                            var angB = Math.Atan2(-rBy, rBx) * 180.0 / Math.PI;
                            var diff = angB - angA;
                            while (diff <= -180) diff += 360;
                            while (diff > 180) diff -= 360;
                            var startDeg = diff >= 0 ? angA : angB;
                            var endDeg = startDeg + Math.Abs(diff);

                            var minDist = Math.Min(distA, distB);
                            var arcR = Math.Clamp(minDist > 18 ? minDist * 0.65 : 36.0, 26.0, 72.0);
                            result.Geometry = [vertex];
                            result.Radius = arcR;
                            result.StartAngleDegrees = startDeg;
                            result.EndAngleDegrees = endDeg;

                            // Dashed witness/extension lines from each segment to vertex & arc tips when needed
                            var ext = new List<List<ImagePoint>>(2);
                            var nearA = Distance(vertex, a0) <= Distance(vertex, a1) ? a0 : a1;
                            var nearB = Distance(vertex, b0) <= Distance(vertex, b1) ? b0 : b1;
                            var tipA = new ImagePoint(vxImg + rAx * (arcR + 10.0), vyImg + rAy * (arcR + 10.0));
                            var tipB = new ImagePoint(vxImg + rBx * (arcR + 10.0), vyImg + rBy * (arcR + 10.0));
                            if (Distance(vertex, nearA) > 4.0 || Distance(vertex, tipA) > 4.0) ext.Add([nearA, vertex, tipA]);
                            if (Distance(vertex, nearB) > 4.0 || Distance(vertex, tipB) > 4.0) ext.Add([nearB, vertex, tipB]);
                            result.ExtensionLines = ext;
                            return;
                        }
                    }
                    result.Geometry = [Center(a.Geometry), Center(b.Geometry)];
                    return;
                }
                case MeasurementKind.CoordinateX:
                case MeasurementKind.CoordinateY:
                    var frame = Frame(); var point = Center(ga); var cx = point.X - frame.X; var cy = point.Y - frame.Y;
                    result.Value = item.Kind == MeasurementKind.CoordinateX ? cx * Math.Cos(frame.Angle) + cy * Math.Sin(frame.Angle) : -cx * Math.Sin(frame.Angle) + cy * Math.Cos(frame.Angle); result.Geometry = [Center(a.Geometry)]; return;
                case MeasurementKind.Distance:
                    var distFrame = item.ValueMode is "x" or "y" ? Frame() : ((double X, double Y, double Angle)?)null;
                    (result.Value, result.Geometry, var distMethod, result.ExtensionLines) = ElementDistance(a, b!, converter, item.ValueMode, distFrame);
                    result.EvaluationMethod = distMethod;
                    return;
                default: throw new InvalidOperationException("此测量工具尚未实现。");
            }
        }
    }

    private static void AppendLineExtensionToPoint(List<ImagePoint> seg, ImagePoint target, List<List<ImagePoint>> extensions)
    {
        if (seg.Count != 2) return;
        var p0 = seg[0]; var p1 = seg[1];
        var dx = p1.X - p0.X; var dy = p1.Y - p0.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6) return;
        var t = ((target.X - p0.X) * dx + (target.Y - p0.Y) * dy) / (len * len);
        if (t < -0.005 && Distance(p0, target) > 2.5) extensions.Add([p0, target]);
        else if (t > 1.005 && Distance(p1, target) > 2.5) extensions.Add([p1, target]);
    }

    private static double EstimateLocalPixelsPerWorldUnit(WorldConverter converter, ImagePoint worldOrigin, double ux, double uy)
    {
        if (converter.Unit == "px") return 1.0;
        var probe = converter.ImageFromWorld([worldOrigin, new ImagePoint(worldOrigin.X + ux, worldOrigin.Y + uy)]);
        var d = Distance(probe[0], probe[1]);
        return double.IsFinite(d) && d > 1e-6 ? d : 1.0;
    }

    private static void DerivePerpendicularLine(ItemResult result, ItemResult a, ItemResult b, WorldConverter converter)
    {
        // Support either (Line, Point/Circle) or (Point/Circle, Line) seamlessly
        var lineSrc = a;
        var ptSrc = b;
        if ((!MeasurementCatalog.IsLineKind(lineSrc.Kind) || lineSrc.Geometry.Count != 2) &&
            MeasurementCatalog.IsLineKind(ptSrc.Kind) && ptSrc.Geometry.Count == 2)
        {
            (lineSrc, ptSrc) = (ptSrc, lineSrc);
        }
        if (!MeasurementCatalog.IsLineKind(lineSrc.Kind) || lineSrc.Geometry.Count != 2)
            throw new InvalidOperationException("垂直辅助线需要至少一条直线要素与一个经过的点/圆要素。");

        var ga = converter.Convert(lineSrc.Geometry);
        var throughW = Center(converter.Convert(ptSrc.Geometry));
        var dx = ga[1].X - ga[0].X;
        var dy = ga[1].Y - ga[0].Y;
        var baseLen = Math.Sqrt(dx * dx + dy * dy);
        if (!double.IsFinite(baseLen) || baseLen < 1e-10)
            throw new InvalidOperationException("基准方向直线退化，无法构造垂直线。");

        var ux = dx / baseLen;
        var uy = dy / baseLen;
        var nx = -uy;
        var ny = ux;

        // Exact perpendicular foot of throughW onto infinite line (ga[0], ga[1])
        var tFoot = (throughW.X - ga[0].X) * ux + (throughW.Y - ga[0].Y) * uy;
        var footW = new ImagePoint(ga[0].X + tFoot * ux, ga[0].Y + tFoot * uy);
        var signedDist = (throughW.X - ga[0].X) * nx + (throughW.Y - ga[0].Y) * ny;
        var distW = Math.Abs(signedDist);

        var pxPerUnit = EstimateLocalPixelsPerWorldUnit(converter, footW, nx, ny);
        var distPx = distW * pxPerUnit;

        double sLo, sHi;
        if (distPx < 20.0)
        {
            // Point lies directly on (or nearly on) the base line: center a crisp ~150 px perpendicular line
            var halfW = Math.Clamp(baseLen * 0.45, 55.0 / pxPerUnit, 110.0 / pxPerUnit);
            var midS = signedDist * 0.5;
            sLo = midS - halfW;
            sHi = midS + halfW;
        }
        else
        {
            // Always connect footW <-> throughW with clean instrument overshoot past both endpoints
            var padW = Math.Clamp(distW * 0.14, 16.0 / pxPerUnit, 34.0 / pxPerUnit);
            sLo = Math.Min(0.0, signedDist) - padW;
            sHi = Math.Max(0.0, signedDist) + padW;
        }

        var p1W = new ImagePoint(footW.X + sLo * nx, footW.Y + sLo * ny);
        var p2W = new ImagePoint(footW.X + sHi * nx, footW.Y + sHi * ny);
        var geomImg = converter.ImageFromWorld([p1W, p2W]);
        var footImg = converter.ImageFromWorld([footW])[0];
        var throughImg = converter.ImageFromWorld([throughW])[0];

        result.Geometry = geomImg;
        result.EdgePoints = Distance(footImg, throughImg) > 2.0 ? [footImg, throughImg] : [footImg];

        // Dashed extension along base line if perpendicular foot lies outside segment [ga[0], ga[1]]
        var exts = new List<List<ImagePoint>>(1);
        AppendLineExtensionToPoint(lineSrc.Geometry, footImg, exts);
        result.ExtensionLines = exts;

        // Crisp 90° right-angle bracket (┐) right at footW
        var uSign = tFoot <= baseLen * 0.5 ? 1.0 : -1.0;
        var nSign = signedDist >= 0 ? 1.0 : -1.0;
        var sqW = 9.0 / pxPerUnit;
        var c1W = new ImagePoint(footW.X + uSign * sqW * ux, footW.Y + uSign * sqW * uy);
        var c2W = new ImagePoint(c1W.X + nSign * sqW * nx, c1W.Y + nSign * sqW * ny);
        var c3W = new ImagePoint(footW.X + nSign * sqW * nx, footW.Y + nSign * sqW * ny);
        result.SampleGeometry = [converter.ImageFromWorld([c1W, c2W, c3W])];

        result.EvaluationMethod = $"过「{ptSrc.Name}」垂直于「{lineSrc.Name}」（垂距 {distW:0.###} {converter.Unit}）";
        result.Message = $"垂距 {distW:0.###} {converter.Unit} · 过「{ptSrc.Name}」垂直于「{lineSrc.Name}」";
    }

    private static void DeriveParallelLine(ItemResult result, ItemResult a, ItemResult b, WorldConverter converter)
    {
        var lineSrc = a;
        var ptSrc = b;
        if ((!MeasurementCatalog.IsLineKind(lineSrc.Kind) || lineSrc.Geometry.Count != 2) &&
            MeasurementCatalog.IsLineKind(ptSrc.Kind) && ptSrc.Geometry.Count == 2)
        {
            (lineSrc, ptSrc) = (ptSrc, lineSrc);
        }
        if (!MeasurementCatalog.IsLineKind(lineSrc.Kind) || lineSrc.Geometry.Count != 2)
            throw new InvalidOperationException("平行辅助线需要至少一条直线要素与一个经过的点/圆要素。");

        var ga = converter.Convert(lineSrc.Geometry);
        var throughW = Center(converter.Convert(ptSrc.Geometry));
        var dx = ga[1].X - ga[0].X;
        var dy = ga[1].Y - ga[0].Y;
        var baseLen = Math.Sqrt(dx * dx + dy * dy);
        if (!double.IsFinite(baseLen) || baseLen < 1e-10)
            throw new InvalidOperationException("基准方向直线退化，无法构造平行线。");

        var ux = dx / baseLen;
        var uy = dy / baseLen;
        var nx = -uy;
        var ny = ux;
        var offsetW = Math.Abs((throughW.X - ga[0].X) * nx + (throughW.Y - ga[0].Y) * ny);

        var pxPerUnit = EstimateLocalPixelsPerWorldUnit(converter, throughW, ux, uy);
        var s0 = (ga[0].X - throughW.X) * ux + (ga[0].Y - throughW.Y) * uy;
        var s1 = (ga[1].X - throughW.X) * ux + (ga[1].Y - throughW.Y) * uy;
        var minBaseS = Math.Min(s0, s1);
        var maxBaseS = Math.Max(s0, s1);
        var padW = 20.0 / pxPerUnit;

        double sLo, sHi;
        if (minBaseS <= baseLen && maxBaseS >= -baseLen)
        {
            // Align cleanly alongside the reference line while guaranteeing throughW is comfortably inside
            sLo = Math.Min(minBaseS, -padW);
            sHi = Math.Max(maxBaseS, padW);
            var minTotal = 110.0 / pxPerUnit;
            if (sHi - sLo < minTotal)
            {
                var mid = (sLo + sHi) * 0.5;
                sLo = mid - minTotal * 0.5;
                sHi = mid + minTotal * 0.5;
            }
        }
        else
        {
            var halfW = Math.Clamp(baseLen * 0.5, 65.0 / pxPerUnit, 180.0 / pxPerUnit);
            sLo = -halfW;
            sHi = halfW;
        }

        var p1W = new ImagePoint(throughW.X + sLo * ux, throughW.Y + sLo * uy);
        var p2W = new ImagePoint(throughW.X + sHi * ux, throughW.Y + sHi * uy);
        result.Geometry = converter.ImageFromWorld([p1W, p2W]);
        result.EdgePoints = converter.ImageFromWorld([throughW]);
        result.EvaluationMethod = $"过「{ptSrc.Name}」平行于「{lineSrc.Name}」（间距 {offsetW:0.###} {converter.Unit}）";
        result.Message = $"与基准线间距 {offsetW:0.###} {converter.Unit} · 过「{ptSrc.Name}」平行于「{lineSrc.Name}」";
    }

    private static List<string> CollectReferenceIdList(MeasurementItem item)
    {
        var ids = new List<string>();
        if (item.ReferenceIds is { Count: > 0 })
        {
            foreach (var id in item.ReferenceIds)
                if (!string.IsNullOrWhiteSpace(id) && !ids.Contains(id, StringComparer.Ordinal))
                    ids.Add(id);
        }
        if (ids.Count == 0)
        {
            foreach (var fallback in new[] { item.ReferenceA, item.ReferenceB, item.ReferenceC })
                if (!string.IsNullOrWhiteSpace(fallback) && !ids.Contains(fallback, StringComparer.Ordinal))
                    ids.Add(fallback);
        }
        return ids;
    }

    private static List<ImagePoint> CollectPointsFromReferences(MeasurementItem item, RunResult run)
    {
        var ids = CollectReferenceIdList(item);
        var pts = new List<ImagePoint>(ids.Count);
        foreach (var id in ids)
        {
            var r = run.Items.FirstOrDefault(x => x.ItemId == id);
            if (r is null || r.Verdict == "未测出" || r.Geometry.Count == 0) continue;
            var pt = r.Geometry.Count == 1 ? r.Geometry[0] : Center(r.Geometry);
            if (FinitePoint(pt)) pts.Add(pt);
        }
        return pts;
    }

    // =========================================================================
    // 1. ApproxLine (近似直线, instrument 4-51) - Total Least Squares / PCA
    // =========================================================================
    private static void DeriveApproxLine(MeasurementItem item, ItemResult result, RunResult run, WorldConverter converter)
    {
        var ptsImg = CollectPointsFromReferences(item, run);
        if (ptsImg.Count < 2)
            throw new InvalidOperationException($"近似直线至少需要 2 个有效参考点/圆心（当前有效 {ptsImg.Count} 点）。");

        var ptsW = converter.Convert(ptsImg);
        var mx = ptsW.Average(p => p.X);
        var my = ptsW.Average(p => p.Y);
        double sxx = 0, syy = 0, sxy = 0;
        foreach (var p in ptsW)
        {
            var dx = p.X - mx;
            var dy = p.Y - my;
            sxx += dx * dx;
            syy += dy * dy;
            sxy += dx * dy;
        }
        if (sxx + syy < 1e-18)
            throw new InvalidOperationException("近似直线的参考点重合，无法拟合直线。");

        // Major PCA eigenvector angle handles horizontal, vertical, and oblique lines without singularity
        var theta = 0.5 * Math.Atan2(2.0 * sxy, sxx - syy);
        var ux = Math.Cos(theta);
        var uy = Math.Sin(theta);
        if ((ptsW[^1].X - ptsW[0].X) * ux + (ptsW[^1].Y - ptsW[0].Y) * uy < 0)
        {
            ux = -ux;
            uy = -uy;
        }
        var nx = -uy;
        var ny = ux;

        double minT = double.PositiveInfinity, maxT = double.NegativeInfinity, sumSqErr = 0;
        foreach (var p in ptsW)
        {
            var dx = p.X - mx;
            var dy = p.Y - my;
            var t = dx * ux + dy * uy;
            var e = dx * nx + dy * ny;
            if (t < minT) minT = t;
            if (t > maxT) maxT = t;
            sumSqErr += e * e;
        }
        var span = maxT - minT;
        if (!double.IsFinite(span) || span < 1e-9)
            throw new InvalidOperationException("近似直线跨度退化。");

        var startW = new ImagePoint(mx + minT * ux, my + minT * uy);
        var endW = new ImagePoint(mx + maxT * ux, my + maxT * uy);
        var rms = Math.Sqrt(sumSqErr / ptsW.Count);

        result.Geometry = converter.ImageFromWorld([startW, endW]);
        result.EdgePoints = ptsImg;
        result.Value = span;
        result.Unit = converter.Unit;
        result.IsReference = true;
        result.Verdict = "参考";
        result.EvaluationMethod = $"近似直线 PCA/TLS 最小二乘拟合（{ptsImg.Count} 点 · RMS {rms:0.####} {converter.Unit}）";
        result.Message = $"拟合跨度 {span:0.###} {converter.Unit}（{ptsImg.Count} 个参考点）";
    }

    // =========================================================================
    // 2. ApproxCircle (近似圆, instrument 4-53) - Centered Kåsa Algebraic Least-Squares
    // =========================================================================
    private static void DeriveApproxCircle(MeasurementItem item, ItemResult result, RunResult run, WorldConverter converter)
    {
        var ptsImg = CollectPointsFromReferences(item, run);
        if (ptsImg.Count < 3)
            throw new InvalidOperationException($"近似圆至少需要 3 个有效参考点/圆心（当前有效 {ptsImg.Count} 点）。");

        var ptsW = converter.Convert(ptsImg);
        var mx = ptsW.Average(p => p.X);
        var my = ptsW.Average(p => p.Y);
        double suu = 0, svv = 0, suv = 0, suz = 0, svz = 0, sumZ = 0;
        foreach (var p in ptsW)
        {
            var u = p.X - mx;
            var v = p.Y - my;
            var z = u * u + v * v;
            suu += u * u;
            svv += v * v;
            suv += u * v;
            suz += u * z;
            svz += v * z;
            sumZ += z;
        }
        var det = suu * svv - suv * suv;
        var scale = suu + svv;
        if (!double.IsFinite(det) || scale < 1e-18 || Math.Abs(det) < 1e-16 * scale * scale)
            throw new InvalidOperationException("近似圆的参考点共线或退化，无法唯一确定圆。");

        var a = 0.5 * (suz * svv - svz * suv) / det;
        var b = 0.5 * (suu * svz - suv * suz) / det;
        var cx = mx + a;
        var cy = my + b;
        var rSq = a * a + b * b + sumZ / ptsW.Count;
        if (!double.IsFinite(cx) || !double.IsFinite(cy) || !double.IsFinite(rSq) || rSq <= 1e-18)
            throw new InvalidOperationException("近似圆求解产生无效半径。");
        var r = Math.Sqrt(rSq);
        var centerW = new ImagePoint(cx, cy);
        var rms = Math.Sqrt(ptsW.Average(p => Math.Pow(Distance(p, centerW) - r, 2)));

        SetPrecisionCircle(result, converter, centerW, r);
        result.EdgePoints = ptsImg;
        result.Value = item.ValueMode == "radius" ? r : 2.0 * r;
        result.Unit = converter.Unit;
        result.IsReference = false;
        result.EvaluationMethod = $"近似圆 Kåsa 最小二乘拟合（{ptsImg.Count} 点 · RMS {rms:0.####} {converter.Unit}）";
        result.Message = item.ValueMode == "radius"
            ? $"半径 R={r:0.####} {converter.Unit}（{ptsImg.Count} 个参考点）"
            : $"直径 ∅={2.0 * r:0.####} {converter.Unit}（{ptsImg.Count} 个参考点）";
    }

    // =========================================================================
    // 3. MidCircle (中间圆, instrument 4-52)
    // =========================================================================
    private static void DeriveMidCircle(MeasurementItem item, ItemResult result, ItemResult a, ItemResult b, WorldConverter converter)
    {
        static bool IsCircOrArc(ItemResult r) =>
            (MeasurementCatalog.IsCircleKind(r.Kind) || MeasurementCatalog.IsArcKind(r.Kind)) && r.Geometry.Count >= 1 && r.Radius > 0;
        if (!IsCircOrArc(a) || !IsCircOrArc(b))
            throw new InvalidOperationException("中间圆必须引用两个有效圆或圆弧要素。");

        var caW = converter.Convert([a.Geometry[0]])[0];
        var cbW = converter.Convert([b.Geometry[0]])[0];
        var r1 = CircleWorldRadius(a, caW, converter);
        var r2 = CircleWorldRadius(b, cbW, converter);
        var midW = new ImagePoint((caW.X + cbW.X) * 0.5, (caW.Y + cbW.Y) * 0.5);
        var meanR = (r1 + r2) * 0.5;
        if (!double.IsFinite(meanR) || meanR <= 0)
            throw new InvalidOperationException("中间圆半径计算无效。");

        SetPrecisionCircle(result, converter, midW, meanR);
        result.Value = item.ValueMode == "radius" ? meanR : 2.0 * meanR;
        result.Unit = converter.Unit;
        result.IsReference = false;
        result.EvaluationMethod = $"中间圆（双圆圆心中点 + 平均半径 · 「{a.Name}」/「{b.Name}」）";
        result.Message = item.ValueMode == "radius"
            ? $"平均半径 R={meanR:0.####} {converter.Unit}"
            : $"平均直径 ∅={2.0 * meanR:0.####} {converter.Unit}";
    }

    // =========================================================================
    // 4. PointAngleLine (点通过线, instrument 4-50)
    // =========================================================================
    private static void DerivePointAngleLine(MeasurementProgram program, MeasurementItem item, ItemResult result,
        ItemResult a, Func<(double X, double Y, double Angle)> getFrame, WorldConverter converter)
    {
        if (!double.IsFinite(item.ConstructionAngleDegrees))
            throw new ArgumentException("点通过线的构造角度必须为有限数字。");

        var ptImg = a.Geometry.Count == 1 ? a.Geometry[0] : Center(a.Geometry);
        var ptW = converter.Convert([ptImg])[0];
        var baseAngle = program.Datum.Enabled ? getFrame().Angle : 0.0;
        var totalRad = baseAngle + item.ConstructionAngleDegrees * Math.PI / 180.0;
        var ux = Math.Cos(totalRad);
        var uy = Math.Sin(totalRad);

        // LineLength is specified in the active world unit (mm when calibrated, px when uncalibrated), matching DeriveTangentLine
        var lenW = double.IsFinite(item.LineLength) && item.LineLength > 0 ? item.LineLength : 100.0;
        var halfLenW = lenW * 0.5;
        var p1W = new ImagePoint(ptW.X - halfLenW * ux, ptW.Y - halfLenW * uy);
        var p2W = new ImagePoint(ptW.X + halfLenW * ux, ptW.Y + halfLenW * uy);

        result.Geometry = converter.ImageFromWorld([p1W, p2W]);
        result.EdgePoints = [ptImg];
        result.Value = Distance(p1W, p2W);
        result.Unit = converter.Unit;
        result.IsReference = true;
        result.Verdict = "参考";
        result.EvaluationMethod = program.Datum.Enabled
            ? $"点通过线（过「{a.Name}」· 相对基准 {item.ConstructionAngleDegrees:0.##}°）"
            : $"点通过线（过「{a.Name}」· 相对 X 轴 {item.ConstructionAngleDegrees:0.##}°）";
        result.Message = $"角度 {item.ConstructionAngleDegrees:0.##}° · 构造长度 {result.Value:0.###} {converter.Unit}";
    }

    // =========================================================================
    // 5. PeakLine (峰值线, instrument 4-135)
    // =========================================================================
    private static void MeasurePeakLine(QImage image, MeasurementItem item, ItemResult result,
        Func<double, double, ImagePoint> transform, WorldConverter converter, int width, int height)
    {
        var roi = item.Roi;
        if (!double.IsFinite(roi.SearchWidth) || roi.SearchWidth < 2 || roi.SearchWidth > 200)
            throw new ArgumentException("峰值线边缘搜索半宽必须为 2～200 px。");

        var a = transform(roi.X1, roi.Y1);
        var b = transform(roi.X2, roi.Y2);
        var len = Distance(a, b);
        if (!double.IsFinite(len) || len < 8)
            throw new ArgumentException("峰值线测量区域至少长 8 px。");
        CheckEnvelope(a, roi.SearchWidth + 3, width, height);
        CheckEnvelope(b, roi.SearchWidth + 3, width, height);

        var caliperCount = item.CaliperCount <= 0 ? 64 : Math.Clamp(item.CaliperCount, 4, 512);
        var caliperWidth = item.CaliperWidth <= 0 ? 2.0 : Math.Clamp(item.CaliperWidth, 0.5, 50.0);
        var edgeSigma = item.EdgeSigma <= 0 ? 1.0 : Math.Clamp(item.EdgeSigma, 0.4, 10.0);
        var threshold = item.EdgeThreshold <= 0 ? 20.0 : item.EdgeThreshold;
        var transition = item.EdgeTransition is "positive" or "negative" ? item.EdgeTransition : "all";
        var select = string.IsNullOrEmpty(item.MeasureSelect) ? "all" : item.MeasureSelect;
        var masks = BuildTransformedMasks(item, transform);

        var tx = (b.X - a.X) / len;
        var ty = (b.Y - a.Y) / len;
        var nx = -ty;
        var ny = tx;

        var candidates = new List<ImagePoint>(caliperCount);
        var rejected = new List<ImagePoint>();

        for (var i = 0; i < caliperCount; i++)
        {
            var t = CaliperLineT(i, caliperCount, len, caliperWidth);
            var center = new ImagePoint(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y));
            if (IsPointMasked(center, masks)) { rejected.Add(center); continue; }

            if (select == "all")
            {
                if (!ProfileRectangleFits(center, nx, ny, roi.SearchWidth, caliperWidth, width, height)) continue;
                O.GenMeasureRectangle2(center.Y, center.X, Math.Atan2(-ny, nx), roi.SearchWidth, caliperWidth, width, height, "bilinear", out var handle);
                using (handle)
                {
                    O.MeasurePos(image, handle, edgeSigma, threshold, transition, "all", out var rows, out var cols, out var amps, out var dists);
                    using (rows) using (cols) using (amps) using (dists)
                    {
                        for (var j = 0; j < rows.Count; j++)
                        {
                            var pt = new ImagePoint(cols.GetDouble(j), rows.GetDouble(j));
                            if (!FinitePoint(pt)) continue;
                            if (IsPointMasked(pt, masks)) rejected.Add(pt);
                            else candidates.Add(pt);
                        }
                    }
                }
            }
            else
            {
                var found = SamplePriorityEdges(image, center, nx, ny, roi.SearchWidth, caliperWidth, edgeSigma,
                    threshold, transition, select, width, height, masks, rejected, out _);
                if (found.Count > 0) candidates.AddRange(found);
            }
        }

        if (candidates.Count < 2)
            throw new InvalidOperationException($"峰值线有效边缘点不足（检出 {candidates.Count} 点，至少需要 2 点）。");

        // F-P2-10: Rank peak points and translate the envelope line in calibrated world coordinates so anisotropic/perspective calibration never skews peak selection or normal offset
        var wRef = converter.Convert([a, b, new ImagePoint(a.X + nx, a.Y + ny)]);
        var wA = wRef[0];
        var wB = wRef[1];
        var wProbe = wRef[2];
        var wLen = Distance(wA, wB);
        if (!double.IsFinite(wLen) || wLen < 1e-9)
            throw new InvalidOperationException("峰值线世界坐标参考线退化。");
        var wtx = (wB.X - wA.X) / wLen;
        var wty = (wB.Y - wA.Y) / wLen;
        var wnx = -wty;
        var wny = wtx;
        if ((wProbe.X - wA.X) * wnx + (wProbe.Y - wA.Y) * wny < 0)
        {
            wnx = -wnx;
            wny = -wny;
        }
        var wCandidates = converter.Convert(candidates);

        var isMin = item.ValueMode is "min" or "inner";
        var scored = candidates
            .Select((p, idx) => (Pt: p, Offset: (wCandidates[idx].X - wA.X) * wnx + (wCandidates[idx].Y - wA.Y) * wny))
            .OrderBy(x => isMin ? x.Offset : -x.Offset)
            .ToList();

        var skip = Math.Max(0, item.IgnorePointCount);
        if (skip > 0 && scored.Count - skip >= 2)
        {
            for (var k = 0; k < skip; k++) rejected.Add(scored[k].Pt);
            scored = scored.Skip(skip).ToList();
        }

        var peak = scored[0];
        var wp1 = new ImagePoint(wA.X + peak.Offset * wnx, wA.Y + peak.Offset * wny);
        var wp2 = new ImagePoint(wB.X + peak.Offset * wnx, wB.Y + peak.Offset * wny);

        result.Geometry = converter.ImageFromWorld([wp1, wp2]);
        result.EdgePoints = scored.Select(x => x.Pt).ToList();
        result.RejectedEdgePoints = rejected;
        result.Value = Distance(wp1, wp2);
        result.Unit = converter.Unit;
        result.IsReference = true;
        result.Verdict = "参考";
        var modeLabel = isMin ? "最内/最小峰值 (Min)" : "最外/最大峰值 (Max)";
        result.EvaluationMethod = $"峰值线包络拟合（{modeLabel} · {result.EdgePoints.Count} 点 · 偏移 {peak.Offset:+0.####;-0.####;0} {converter.Unit}）";
        result.Message = $"{modeLabel} · 峰值偏移 {peak.Offset:+0.####;-0.####;0} {converter.Unit} · 跨度 {result.Value:0.###} {converter.Unit}";
    }

    // =========================================================================
    // 6. PeakCircle (峰值圆, instrument 4-140) - MCC / MIC
    // =========================================================================
    private static void MeasurePeakCircle(QImage image, MeasurementItem item, ItemResult result,
        Func<double, double, ImagePoint> transform, WorldConverter converter, int width, int height)
    {
        var roi = item.Roi;
        if (!double.IsFinite(roi.SearchWidth) || roi.SearchWidth < 2 || roi.SearchWidth > 200)
            throw new ArgumentException("峰值圆边缘搜索半宽必须为 2～200 px。");
        if (!double.IsFinite(roi.Radius) || roi.Radius < 3)
            throw new ArgumentException("峰值圆半径至少为 3 px。");

        var c = transform(roi.CenterX, roi.CenterY);
        var (scaledRadius, scaledSearchWidth, _) = TransformCircularRoi(roi, transform);
        if (!double.IsFinite(scaledRadius) || scaledRadius < 3)
            throw new ArgumentException("缩放后的峰值圆半径至少为 3 px。");
        CheckEnvelope(c, scaledRadius + scaledSearchWidth + 3, width, height);

        var caliperCount = item.CaliperCount <= 0 ? 64 : Math.Clamp(item.CaliperCount, 8, 512);
        var caliperWidth = item.CaliperWidth <= 0 ? 2.0 : Math.Clamp(item.CaliperWidth, 0.5, 50.0);
        var edgeSigma = item.EdgeSigma <= 0 ? 1.0 : Math.Clamp(item.EdgeSigma, 0.4, 10.0);
        var threshold = item.EdgeThreshold <= 0 ? 20.0 : item.EdgeThreshold;
        var transition = item.EdgeTransition is "positive" or "negative" ? item.EdgeTransition : "all";
        // PeakCircle MUST pick at most 1 edge per radial caliper to prevent self-intersecting sawtooth polygons on washers/rings.
        var select = string.IsNullOrEmpty(item.MeasureSelect) || item.MeasureSelect == "all" ? "nearest" : item.MeasureSelect;
        var minCoverage = item.MinCoverage < 0 ? 0.35 : Math.Clamp(item.MinCoverage, 0, 1.0);
        var masks = BuildTransformedMasks(item, transform);

        var startPt = transform(roi.CenterX + roi.Radius, roi.CenterY);
        var baseAngle = Math.Atan2(c.Y - startPt.Y, startPt.X - c.X);
        var detected = new List<(double Angle, ImagePoint Pt)>(caliperCount);
        var rejected = new List<ImagePoint>();

        var maskedCalipers = 0;
        for (var i = 0; i < caliperCount; i++)
        {
            var theta = baseAngle + Math.Tau * i / caliperCount;
            var nx = Math.Cos(theta);
            var ny = -Math.Sin(theta);
            var center = new ImagePoint(c.X + scaledRadius * nx, c.Y + scaledRadius * ny);
            var found = SamplePriorityEdges(image, center, nx, ny, scaledSearchWidth, caliperWidth, edgeSigma,
                threshold, transition, select, width, height, masks, rejected, out var hadMasked);
            if (found.Count > 0)
            {
                // Enforce single point per caliper (strictly monotonic in angle)
                var chosen = found.Count == 1
                    ? found[0]
                    : found.OrderBy(p => Math.Abs(Distance(p, c) - scaledRadius)).First();
                detected.Add((theta, chosen));
            }
            else if (hadMasked || IsPointMasked(center, masks))
            {
                maskedCalipers++;
                if (!hadMasked) rejected.Add(center);
            }
        }

        var isInscribed = item.ValueMode == "maximum-inscribed";
        var isRadius = item.ValueMode == "radius";
        var activeCalipers = Math.Max(6, caliperCount - maskedCalipers);
        var required = Math.Max(6, (int)Math.Ceiling(activeCalipers * minCoverage));
        if (detected.Count < required)
            throw new InvalidOperationException($"峰值圆有效边缘点不足（{detected.Count}/{activeCalipers}，至少需要 {required} 点）。");

        detected.Sort((u, v) => u.Angle.CompareTo(v.Angle));
        if (isInscribed)
        {
            // Prevent secant-chord radius shrinkage across large masked/missing wall gaps
            double maxGapDeg = 0.0;
            for (var i = 0; i < detected.Count; i++)
            {
                var nextAng = i + 1 < detected.Count ? detected[i + 1].Angle : detected[0].Angle + Math.Tau;
                var gapDeg = (nextAng - detected[i].Angle) * 180.0 / Math.PI;
                if (gapDeg > maxGapDeg) maxGapDeg = gapDeg;
            }
            if (detected.Count < 8 || maxGapDeg > 30.0)
                throw new InvalidOperationException($"峰值圆最大内切圆（MIC）存在 {maxGapDeg:0.0}° 闭合缺口（有效 {detected.Count}/{caliperCount} 道），直弦闭合会产生严重缩径偏差，请确保孔壁连续完整。");
        }

        var edgePts = detected.Select(x => x.Pt).ToList();
        var worldPts = converter.Convert(edgePts);

        ImagePoint fitCenterW;
        double fitRadiusW;
        double? fitUpperRadiusW = null;

        if (isInscribed)
        {
            var solved = false;
            fitCenterW = new ImagePoint(worldPts.Average(p => p.X), worldPts.Average(p => p.Y));
            fitRadiusW = 0;
            var acc = double.IsFinite(item.MicAccuracy) && item.MicAccuracy > 0 ? item.MicAccuracy : 0.001;
            try
            {
                using var contour = PrecisionContour([.. worldPts, worldPts[0]]);
                O.MaximumInscribedCircleXld(contour, acc, out var row, out var col, out var rad, out var upperRad);
                if (double.IsFinite(row) && double.IsFinite(col) && double.IsFinite(rad) && rad > 0)
                {
                    fitCenterW = new ImagePoint(col, row);
                    fitRadiusW = rad;
                    if (double.IsFinite(upperRad) && upperRad >= rad) fitUpperRadiusW = upperRad;
                    solved = true;
                }
            }
            catch { }
            if (!solved)
            {
                var (fbCenter, fbRad, fbUpper) = SolveMaxInscribedCircleFallback(worldPts, acc);
                fitCenterW = fbCenter;
                fitRadiusW = fbRad;
                if (double.IsFinite(fbUpper) && fbUpper >= fbRad) fitUpperRadiusW = fbUpper;
            }
        }
        else
        {
            var solved = false;
            fitCenterW = new ImagePoint(worldPts.Average(p => p.X), worldPts.Average(p => p.Y));
            fitRadiusW = 0;
            try
            {
                using var contour = PrecisionContour([.. worldPts, worldPts[0]]);
                O.SmallestCircleXld(contour, out var row, out var col, out var rad);
                if (double.IsFinite(row) && double.IsFinite(col) && double.IsFinite(rad) && rad > 0)
                {
                    fitCenterW = new ImagePoint(col, row);
                    fitRadiusW = rad;
                    solved = true;
                }
            }
            catch { }
            if (!solved)
                (fitCenterW, fitRadiusW) = SolveMinCircumscribedCircleFallback(worldPts);
        }

        if (!double.IsFinite(fitRadiusW) || fitRadiusW <= 0)
            throw new InvalidOperationException("峰值圆求解失败，请检查圆区域、极性与卡尺设置。");

        SetPrecisionCircle(result, converter, fitCenterW, fitRadiusW);
        result.EdgePoints = edgePts;
        result.RejectedEdgePoints = rejected;
        result.Value = isRadius ? fitRadiusW : 2.0 * fitRadiusW;
        if (fitUpperRadiusW is double ur)
            result.ValueUpperBound = isRadius ? ur : 2.0 * ur;
        result.Unit = converter.Unit;
        result.IsReference = false;
        var modeLabel = isInscribed ? "最大内切圆 (MIC)" : "最小外接圆 (MCC)";
        result.EvaluationMethod = $"峰值圆 · {modeLabel}（{edgePts.Count} 个边缘点）";
        result.Message = isRadius
            ? $"{modeLabel} · 半径 R={fitRadiusW:0.####} {converter.Unit}（{edgePts.Count} 点）"
            : $"{modeLabel} · 直径 ∅={2.0 * fitRadiusW:0.####} {converter.Unit}（{edgePts.Count} 点）";
    }

    private static (ImagePoint Center, double Radius) SolveMinCircumscribedCircleFallback(List<ImagePoint> pts)
    {
        // Deterministic incremental Welzl minimum enclosing circle
        var p = new List<ImagePoint>(pts);
        var c = p[0];
        var r = 0.0;
        for (var i = 0; i < p.Count; i++)
        {
            if (Distance(c, p[i]) <= r + 1e-11) continue;
            c = p[i];
            r = 0.0;
            for (var j = 0; j < i; j++)
            {
                if (Distance(c, p[j]) <= r + 1e-11) continue;
                c = new ImagePoint((p[i].X + p[j].X) * 0.5, (p[i].Y + p[j].Y) * 0.5);
                r = Distance(c, p[i]);
                for (var k = 0; k < j; k++)
                {
                    if (Distance(c, p[k]) <= r + 1e-11) continue;
                    if (TryCircumcircle(p[i], p[j], p[k], out var cc, out var cr))
                    {
                        c = cc;
                        r = cr;
                    }
                }
            }
        }
        return (c, r);
    }

    private static bool TryCircumcircle(ImagePoint a, ImagePoint b, ImagePoint c, out ImagePoint center, out double radius)
    {
        center = a;
        radius = 0;
        var ax = b.X - a.X; var ay = b.Y - a.Y;
        var bx = c.X - a.X; var by = c.Y - a.Y;
        var d = 2.0 * (ax * by - ay * bx);
        if (Math.Abs(d) < 1e-12) return false;
        var a2 = ax * ax + ay * ay;
        var b2 = bx * bx + by * by;
        var ux = (by * a2 - ay * b2) / d;
        var uy = (ax * b2 - bx * a2) / d;
        center = new ImagePoint(a.X + ux, a.Y + uy);
        radius = Math.Sqrt(ux * ux + uy * uy);
        return double.IsFinite(radius) && radius > 0;
    }

    /// <summary>
    /// Exact branch-and-bound Polylabel (Pole of Inaccessibility) solver for Maximum Inscribed Circle:
    /// strictly enforces point-in-polygon containment and computes exact distance to polygon edges (not vertices),
    /// preventing unbounded divergence and vertex-vs-edge radius overestimation.
    /// </summary>
    internal static (ImagePoint Center, double Radius, double UpperRadius) SolveMaxInscribedCircleFallback(List<ImagePoint> poly, double accuracy = 0.001)
    {
        if (poly.Count < 3) return (poly.Count > 0 ? poly[0] : new ImagePoint(0, 0), 0.0, 0.0);

        double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
        foreach (var p in poly)
        {
            if (p.X < minX) minX = p.X;
            if (p.X > maxX) maxX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Y > maxY) maxY = p.Y;
        }
        var width = maxX - minX;
        var height = maxY - minY;
        var cellSize = Math.Min(width, height);
        if (!double.IsFinite(cellSize) || cellSize <= 1e-12)
            return (new ImagePoint((minX + maxX) * 0.5, (minY + maxY) * 0.5), 0.0, 0.0);

        var tol = Math.Max(double.IsFinite(accuracy) && accuracy > 0 ? accuracy : 1e-3, Math.Max(width, height) * 1e-6);
        const double sqrt2 = 1.4142135623730951;

        static double SignedDistToPolygon(double x, double y, List<ImagePoint> ring)
        {
            var inside = false;
            var minDistSq = double.PositiveInfinity;
            var n = ring.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                var a = ring[i];
                var b = ring[j];
                if (((a.Y > y) != (b.Y > y)) &&
                    (x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X))
                    inside = !inside;

                var dx = b.X - a.X;
                var dy = b.Y - a.Y;
                var lenSq = dx * dx + dy * dy;
                double px = a.X, py = a.Y;
                if (lenSq > 1e-18)
                {
                    var t = Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / lenSq, 0.0, 1.0);
                    px = a.X + t * dx;
                    py = a.Y + t * dy;
                }
                var ex = x - px;
                var ey = y - py;
                var dSq = ex * ex + ey * ey;
                if (dSq < minDistSq) minDistSq = dSq;
            }
            var dist = Math.Sqrt(minDistSq);
            return inside ? dist : -dist;
        }

        // Seed with Shoelace centroid and bounding-box center
        double area2 = 0, cxNum = 0, cyNum = 0;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var cross = poly[j].X * poly[i].Y - poly[i].X * poly[j].Y;
            area2 += cross;
            cxNum += (poly[j].X + poly[i].X) * cross;
            cyNum += (poly[j].Y + poly[i].Y) * cross;
        }
        var bestX = Math.Abs(area2) > 1e-12 ? cxNum / (3.0 * area2) : (minX + maxX) * 0.5;
        var bestY = Math.Abs(area2) > 1e-12 ? cyNum / (3.0 * area2) : (minY + maxY) * 0.5;
        var bestDist = SignedDistToPolygon(bestX, bestY, poly);
        var bboxX = (minX + maxX) * 0.5;
        var bboxY = (minY + maxY) * 0.5;
        var bboxDist = SignedDistToPolygon(bboxX, bboxY, poly);
        if (bboxDist > bestDist) { bestX = bboxX; bestY = bboxY; bestDist = bboxDist; }

        var pq = new PriorityQueue<(double X, double Y, double H, double Dist, double Max), double>();
        var h0 = cellSize * 0.5;
        for (var x = minX; x < maxX; x += cellSize)
        {
            for (var y = minY; y < maxY; y += cellSize)
            {
                var cx = x + h0;
                var cy = y + h0;
                var d = SignedDistToPolygon(cx, cy, poly);
                var maxPot = d + h0 * sqrt2;
                pq.Enqueue((cx, cy, h0, d, maxPot), -maxPot);
            }
        }

        var maxExpansions = 4000;
        var bestUpper = bestDist;
        while (pq.Count > 0 && maxExpansions-- > 0)
        {
            var cell = pq.Dequeue();
            if (cell.Dist > bestDist)
            {
                bestX = cell.X;
                bestY = cell.Y;
                bestDist = cell.Dist;
            }
            bestUpper = Math.Max(bestDist, cell.Max);
            if (cell.Max - bestDist <= tol) break;

            var nh = cell.H * 0.5;
            if (nh < 1e-12) continue;
            ReadOnlySpan<(double Ox, double Oy)> offsets = [(-nh, -nh), (nh, -nh), (-nh, nh), (nh, nh)];
            foreach (var (ox, oy) in offsets)
            {
                var nx = cell.X + ox;
                var ny = cell.Y + oy;
                var nd = SignedDistToPolygon(nx, ny, poly);
                var nMax = nd + nh * sqrt2;
                if (nMax > bestDist)
                    pq.Enqueue((nx, ny, nh, nd, nMax), -nMax);
            }
        }
        if (pq.Count > 0)
            bestUpper = Math.Max(bestDist, pq.Peek().Max);

        if (bestDist <= 0) return (new ImagePoint(bestX, bestY), 0.0, 0.0);
        return (new ImagePoint(bestX, bestY), bestDist, Math.Max(bestDist, bestUpper));
    }

    // =========================================================================
    // 7. Thickness (粗细 / 内外径差, instrument 4-75~77)
    // =========================================================================
    private static void DeriveThickness(MeasurementItem item, ItemResult result, ItemResult a, ItemResult b, WorldConverter converter)
    {
        static bool IsCirc(ItemResult r) =>
            (MeasurementCatalog.IsCircleKind(r.Kind) || MeasurementCatalog.IsArcKind(r.Kind)) && r.Geometry.Count >= 1 && r.Radius > 0;
        static bool IsLine(ItemResult r) =>
            MeasurementCatalog.IsLineKind(r.Kind) && r.Geometry.Count == 2;

        var mode = string.IsNullOrEmpty(item.ValueMode) ? "radial" : item.ValueMode;

        if (IsCirc(a) && IsCirc(b))
        {
            var caW = converter.Convert([a.Geometry[0]])[0];
            var cbW = converter.Convert([b.Geometry[0]])[0];
            var r1 = CircleWorldRadius(a, caW, converter);
            var r2 = CircleWorldRadius(b, cbW, converter);
            var centerDist = Distance(caW, cbW);
            var radialDiff = Math.Abs(r1 - r2);

            var outerC = r1 >= r2 ? caW : cbW;
            var outerR = r1 >= r2 ? r1 : r2;
            var innerC = r1 >= r2 ? cbW : caW;
            var innerR = r1 >= r2 ? r2 : r1;
            var ux = centerDist > 1e-12 ? (innerC.X - outerC.X) / centerDist : 1.0;
            var uy = centerDist > 1e-12 ? (innerC.Y - outerC.Y) / centerDist : 0.0;

            double val;
            ImagePoint segA, segB;
            string modeLabel;
            switch (mode)
            {
                case "diameter-diff":
                    val = 2.0 * radialDiff;
                    segA = new ImagePoint(innerC.X + innerR * ux, innerC.Y + innerR * uy);
                    segB = new ImagePoint(outerC.X + outerR * ux, outerC.Y + outerR * uy);
                    modeLabel = "内外径差 (2|R1-R2|)";
                    break;
                case "minimum":
                    val = Math.Max(0.0, radialDiff - centerDist);
                    segA = new ImagePoint(innerC.X + innerR * ux, innerC.Y + innerR * uy);
                    segB = new ImagePoint(outerC.X + outerR * ux, outerC.Y + outerR * uy);
                    modeLabel = "最小壁厚 (|R1-R2|-e)";
                    break;
                case "maximum":
                    val = radialDiff + centerDist;
                    segA = new ImagePoint(innerC.X - innerR * ux, innerC.Y - innerR * uy);
                    segB = new ImagePoint(outerC.X - outerR * ux, outerC.Y - outerR * uy);
                    modeLabel = "最大壁厚 (|R1-R2|+e)";
                    break;
                default: // "radial" or "average"
                    val = radialDiff;
                    var vx = -uy;
                    var vy = ux;
                    segA = new ImagePoint(innerC.X + innerR * vx, innerC.Y + innerR * vy);
                    segB = new ImagePoint(outerC.X + outerR * vx, outerC.Y + outerR * vy);
                    modeLabel = mode == "average" ? "平均径向壁厚 (|R1-R2|)" : "径向壁厚 (|R1-R2|)";
                    break;
            }

            result.Geometry = converter.ImageFromWorld([segA, segB]);
            result.Value = val;
            result.Unit = converter.Unit;
            result.IsReference = false;
            result.EvaluationMethod = $"粗细 / 内外径差（双圆 · {modeLabel} · 偏心距 {centerDist:0.####} {converter.Unit}）";
            result.Message = $"R1={r1:0.###} · R2={r2:0.###} · {modeLabel}={val:0.####} {converter.Unit}";
            return;
        }

        if (IsLine(a) && IsLine(b))
        {
            var ga = converter.Convert(a.Geometry);
            var gb = converter.Convert(b.Geometry);
            var dx1 = ga[1].X - ga[0].X; var dy1 = ga[1].Y - ga[0].Y;
            var dx2 = gb[1].X - gb[0].X; var dy2 = gb[1].Y - gb[0].Y;
            var len1 = Math.Sqrt(dx1 * dx1 + dy1 * dy1);
            var len2 = Math.Sqrt(dx2 * dx2 + dy2 * dy2);
            if (len1 < 1e-10 || len2 < 1e-10)
                throw new InvalidOperationException("引用直线退化，无法计算平行粗细。");
            var cosAng = Math.Abs((dx1 * dx2 + dy1 * dy2) / (len1 * len2));
            if (cosAng < Math.Cos(15.0 * Math.PI / 180.0))
                throw new InvalidOperationException("两直线夹角超过 15°，不能作为平行壁厚/粗细测量。");

            var ux = dx1 / len1; var uy = dy1 / len1;
            var tb0 = (gb[0].X - ga[0].X) * ux + (gb[0].Y - ga[0].Y) * uy;
            var tb1 = (gb[1].X - ga[0].X) * ux + (gb[1].Y - ga[0].Y) * uy;
            var ovLo = Math.Max(0.0, Math.Min(tb0, tb1));
            var ovHi = Math.Min(len1, Math.Max(tb0, tb1));
            var tStart = ovHi > ovLo + 1e-6 ? ovLo : 0.0;
            var tEnd = ovHi > ovLo + 1e-6 ? ovHi : len1;

            const int stations = 21;
            var samples = new List<(double Dist, ImagePoint Pa, ImagePoint Pb)>(stations);
            var len2Sq = dx2 * dx2 + dy2 * dy2;
            for (var i = 0; i < stations; i++)
            {
                var t = tStart + (tEnd - tStart) * i / (stations - 1);
                var pA = new ImagePoint(ga[0].X + t * ux, ga[0].Y + t * uy);
                var s = ((pA.X - gb[0].X) * dx2 + (pA.Y - gb[0].Y) * dy2) / len2Sq;
                var pB = new ImagePoint(gb[0].X + s * dx2, gb[0].Y + s * dy2);
                samples.Add((Distance(pA, pB), pA, pB));
            }

            var avgD = samples.Average(x => x.Dist);
            var minSample = samples.MinBy(x => x.Dist);
            var maxSample = samples.MaxBy(x => x.Dist);
            var midSample = samples[stations / 2];

            var (val, chosenA, chosenB, modeLabel) = mode switch
            {
                "minimum" => (minSample.Dist, minSample.Pa, minSample.Pb, "最小平行厚度"),
                "maximum" => (maxSample.Dist, maxSample.Pa, maxSample.Pb, "最大平行厚度"),
                _ => (avgD, midSample.Pa, midSample.Pb, "平均平行厚度")
            };

            result.Geometry = converter.ImageFromWorld([chosenA, chosenB]);
            result.Samples = samples.Select(x => x.Dist).ToList();
            result.Value = val;
            result.Unit = converter.Unit;
            result.IsReference = false;
            result.EvaluationMethod = $"粗细 / 平行线厚度（{modeLabel}）";
            result.Message = $"平均 {avgD:0.####} · 最小 {minSample.Dist:0.####} · 最大 {maxSample.Dist:0.####} {converter.Unit}";
            return;
        }

        throw new InvalidOperationException("粗细 / 内外径差要求引用两个圆/圆弧，或两条平行直线。");
    }

    // =========================================================================
    // 8. CircleCross (圆径十字, instrument 4-84)
    // =========================================================================
    private static void DeriveCircleCross(MeasurementProgram program, MeasurementItem item, ItemResult result,
        ItemResult a, Func<(double X, double Y, double Angle)> getFrame, WorldConverter converter)
    {
        if ((!MeasurementCatalog.IsCircleKind(a.Kind) && !MeasurementCatalog.IsArcKind(a.Kind))
            || a.Geometry.Count == 0 || !double.IsFinite(a.Radius) || a.Radius <= 0)
            throw new InvalidOperationException("圆径十字必须引用有效圆或圆弧要素。");

        var mode = string.IsNullOrEmpty(item.ValueMode) ? "diameter" : item.ValueMode;
        var baseAngle = program.Datum.Enabled ? getFrame().Angle : 0.0;
        var offsetDeg = mode switch
        {
            "x-span" => 0.0,
            "y-span" => 90.0,
            _ => double.IsFinite(item.ConstructionAngleDegrees) ? item.ConstructionAngleDegrees : 0.0
        };
        var thetaRad = baseAngle + offsetDeg * Math.PI / 180.0;
        var ux = Math.Cos(thetaRad);
        var uy = Math.Sin(thetaRad);

        var cW = converter.Convert([a.Geometry[0]])[0];
        var rW = CircleWorldRadius(a, cW, converter);
        double rPos = rW, rNeg = rW;

        if (mode is "x-span" or "y-span" or "angle-span" && a.EdgePoints.Count >= 12)
        {
            var edgeW = converter.Convert(a.EdgePoints);
            var cosCone = Math.Cos(12.0 * Math.PI / 180.0);
            var posR = new List<double>();
            var negR = new List<double>();
            foreach (var p in edgeW)
            {
                var dx = p.X - cW.X;
                var dy = p.Y - cW.Y;
                var d = Math.Sqrt(dx * dx + dy * dy);
                if (d < 1e-9) continue;
                var dot = (dx * ux + dy * uy) / d;
                if (dot >= cosCone) posR.Add(d);
                else if (dot <= -cosCone) negR.Add(d);
            }
            if (posR.Count >= 2 && negR.Count >= 2)
            {
                rPos = posR.Average();
                rNeg = negR.Average();
            }
        }

        var span = rPos + rNeg;
        var p1W = new ImagePoint(cW.X - rNeg * ux, cW.Y - rNeg * uy);
        var p2W = new ImagePoint(cW.X + rPos * ux, cW.Y + rPos * uy);
        var perp1W = new ImagePoint(cW.X + rW * uy, cW.Y - rW * ux);
        var perp2W = new ImagePoint(cW.X - rW * uy, cW.Y + rW * ux);

        result.Geometry = converter.ImageFromWorld([p1W, p2W]);
        result.SampleGeometry = [converter.ImageFromWorld([perp1W, perp2W])];
        result.Radius = a.Radius;
        result.Value = span;
        result.Unit = converter.Unit;
        result.IsReference = false;
        var modeLabel = mode switch
        {
            "x-span" => "X 方向直径跨距",
            "y-span" => "Y 方向直径跨距",
            "angle-span" => $"定角 {offsetDeg:0.##}° 直径跨距",
            _ => $"圆径十字 ({offsetDeg:0.##}°)"
        };
        result.EvaluationMethod = $"圆径十字（{modeLabel} · 引用「{a.Name}」）";
        result.Message = $"跨距 ∅={span:0.####} {converter.Unit}（角度 {offsetDeg:0.##}°）";
    }

    // =========================================================================
    // 9. Thread (螺丝 / 螺纹测量, instrument 4-91~93)
    // =========================================================================
    private static void MeasureThread(QImage image, MeasurementItem item, ItemResult result,
        Func<double, double, ImagePoint> transform, WorldConverter converter, int width, int height)
    {
        var roi = item.Roi;
        var l = Math.Min(roi.X1, roi.X2);
        var r = Math.Max(roi.X1, roi.X2);
        var t = Math.Min(roi.Y1, roi.Y2);
        var b = Math.Max(roi.Y1, roi.Y2);
        if (r - l < 12 || b - t < 12)
            throw new ArgumentException("螺纹测量矩形区域至少需要 12 × 12 px。");

        var q0 = transform(l, t);
        var q1 = transform(r, t);
        var q2 = transform(r, b);
        var q3 = transform(l, b);
        var lenX = Distance(q0, q1);
        var lenY = Distance(q0, q3);

        double ax, ay, axisLen, cx, cy, crossLen;
        if (lenX >= lenY)
        {
            axisLen = lenX; crossLen = lenY;
            ax = (q1.X - q0.X) / lenX; ay = (q1.Y - q0.Y) / lenX;
            cx = (q3.X - q0.X) / lenY; cy = (q3.Y - q0.Y) / lenY;
        }
        else
        {
            axisLen = lenY; crossLen = lenX;
            ax = (q3.X - q0.X) / lenY; ay = (q3.Y - q0.Y) / lenY;
            cx = (q1.X - q0.X) / lenX; cy = (q1.Y - q0.Y) / lenX;
        }
        var mid = new ImagePoint((q0.X + q2.X) * 0.5, (q0.Y + q2.Y) * 0.5);
        var masks = BuildTransformedMasks(item, transform);

        var sigma = Math.Clamp(item.EdgeSigma <= 0 ? 0.8 : item.EdgeSigma, 0.4, 2.5);
        var threshold = item.EdgeThreshold <= 0 ? 20.0 : item.EdgeThreshold;
        var step = Math.Clamp(axisLen / 240.0, 0.5, 1.5);
        var stationCount = Math.Clamp((int)Math.Round(axisLen / step), 24, 300);
        var halfAxis = axisLen * 0.5 - 1.5;
        var halfCrossBase = crossLen * 0.5 - 1.0;
        const double caliperHalfW = 0.8;

        var stations = new List<(double S, double UpperV, double LowerV)>(stationCount);
        for (var i = 0; i < stationCount; i++)
        {
            var s = -halfAxis + (2.0 * halfAxis) * i / (stationCount - 1);
            var stCenter = new ImagePoint(mid.X + s * ax, mid.Y + s * ay);
            if (IsPointMasked(stCenter, masks)) continue;

            // Clamp halfCross to remain strictly inside image bounds
            var maxHalfX = Math.Abs(cx) > 1e-6
                ? Math.Min(stCenter.X - 2.0, width - 2.0 - stCenter.X) / Math.Abs(cx) - Math.Abs(cy) * caliperHalfW / Math.Abs(cx)
                : double.PositiveInfinity;
            var maxHalfY = Math.Abs(cy) > 1e-6
                ? Math.Min(stCenter.Y - 2.0, height - 2.0 - stCenter.Y) / Math.Abs(cy) - Math.Abs(cx) * caliperHalfW / Math.Abs(cy)
                : double.PositiveInfinity;
            var halfCross = Math.Min(halfCrossBase, Math.Min(maxHalfX, maxHalfY));
            if (halfCross < 4.0 || !ProfileRectangleFits(stCenter, cx, cy, halfCross, caliperHalfW, width, height)) continue;

            O.GenMeasureRectangle2(stCenter.Y, stCenter.X, Math.Atan2(-cy, cx), halfCross, caliperHalfW, width, height, "bilinear", out var handle);
            using (handle)
            {
                O.MeasurePos(image, handle, sigma, threshold, "all", "all", out var rows, out var cols, out var amps, out var dists);
                using (rows) using (cols) using (amps) using (dists)
                {
                    if (rows.Count < 2) continue;
                    var edges = new List<(double V, double AbsAmp)>(rows.Count);
                    var maxAmp = 0.0;
                    for (var j = 0; j < rows.Count; j++)
                    {
                        var pt = new ImagePoint(cols.GetDouble(j), rows.GetDouble(j));
                        if (!FinitePoint(pt) || IsPointMasked(pt, masks)) continue;
                        var v = (pt.X - stCenter.X) * cx + (pt.Y - stCenter.Y) * cy;
                        var aAmp = Math.Abs(amps.GetDouble(j));
                        if (aAmp > maxAmp) maxAmp = aAmp;
                        edges.Add((v, aAmp));
                    }
                    var strong = edges.Where(e => e.AbsAmp >= maxAmp * 0.35).ToList();
                    if (strong.Count < 2) continue;
                    var vMin = strong.Min(e => e.V);
                    var vMax = strong.Max(e => e.V);
                    if (vMax - vMin < 4.0) continue;
                    stations.Add((s, vMin, vMax));
                }
            }
        }

        if (stations.Count < 10)
            throw new InvalidOperationException($"螺纹轮廓有效扫描截面不足（仅 {stations.Count} 处）；请确保矩形完整框住螺纹上下双侧牙形并检查阈值。");

        // Pass 1: coarse linear detrending solely to detect upper/lower crest & root locations even under large ROI tilt
        var meanS = stations.Average(x => x.S);
        var coarseM = stations.Average(x => 0.5 * (x.UpperV + x.LowerV));
        double cNum = 0, cDen = 0;
        foreach (var st in stations)
        {
            var ds = st.S - meanS;
            var dm = 0.5 * (st.UpperV + st.LowerV) - coarseM;
            cNum += ds * dm;
            cDen += ds * ds;
        }
        var coarseSlope = cDen > 1e-9 ? Math.Clamp(cNum / cDen, -0.35, 0.35) : 0.0;
        double CoarseCenterV(double s) => coarseM + coarseSlope * (s - meanS);

        var sArr = stations.Select(x => x.S).ToArray();
        var rUpper0 = stations.Select(x => CoarseCenterV(x.S) - x.UpperV).ToArray();
        var rLower0 = stations.Select(x => x.LowerV - CoarseCenterV(x.S)).ToArray();

        var minSep = Math.Max(2.0, item.MinimumFeatureSpacing);
        var (uCrests0, uRoots0) = DetectThreadExtrema(sArr, rUpper0, minSep);
        var (lCrests0, lRoots0) = DetectThreadExtrema(sArr, rLower0, minSep);

        if (uCrests0.Count < 2 || lCrests0.Count < 2 || uRoots0.Count < 1 || lRoots0.Count < 1)
            throw new InvalidOperationException($"未能检出足够周期螺纹牙峰/牙谷（上侧 {uCrests0.Count} 峰/{uRoots0.Count} 谷，下侧 {lCrests0.Count} 峰/{lRoots0.Count} 谷）；请框选至少 3 个完整螺距。");

        // Pass 2: exact phase-free thread centerline from upper & lower crest/root envelopes!
        // Single-start threads have upper/lower profiles 180° out of phase (P/2 shift); fitting OLS to 0.5*(UpperV+LowerV)
        // creates several degrees of phantom tilt, whereas each side's crests/roots lie on exact parallel tangent lines.
        static double FitEnvelopeSlope(List<(double S, double V)> crests, List<(double S, double V)> roots, double fallback)
        {
            double num = 0, den = 0;
            static void Accumulate(List<(double S, double V)> pts, ref double nAcc, ref double dAcc)
            {
                if (pts.Count < 2) return;
                var ms = pts.Average(p => p.S);
                var mv = pts.Average(p => p.V);
                foreach (var p in pts)
                {
                    var ds = p.S - ms;
                    nAcc += ds * (p.V - mv);
                    dAcc += ds * ds;
                }
            }
            Accumulate(crests, ref num, ref den);
            Accumulate(roots, ref num, ref den);
            return den > 1e-6 ? num / den : fallback;
        }

        var uCrestSV = uCrests0.Select(e => (e.S, V: CoarseCenterV(e.S) - e.R)).ToList();
        var uRootSV = uRoots0.Select(e => (e.S, V: CoarseCenterV(e.S) - e.R)).ToList();
        var lCrestSV = lCrests0.Select(e => (e.S, V: CoarseCenterV(e.S) + e.R)).ToList();
        var lRootSV = lRoots0.Select(e => (e.S, V: CoarseCenterV(e.S) + e.R)).ToList();

        var slopeUpper = FitEnvelopeSlope(uCrestSV, uRootSV, coarseSlope);
        var slopeLower = FitEnvelopeSlope(lCrestSV, lRootSV, coarseSlope);
        var centerSlope = Math.Clamp(0.5 * (slopeUpper + slopeLower), -0.35, 0.35);
        var uAtMean = uCrestSV.Average(p => p.V - slopeUpper * (p.S - meanS));
        var lAtMean = lCrestSV.Average(p => p.V - slopeLower * (p.S - meanS));
        var meanM = 0.5 * (uAtMean + lAtMean);
        double CenterLineV(double s) => meanM + centerSlope * (s - meanS);

        // Re-extract subpixel crests/roots against the exact phase-free centerline
        var rUpper = stations.Select(x => CenterLineV(x.S) - x.UpperV).ToArray();
        var rLower = stations.Select(x => x.LowerV - CenterLineV(x.S)).ToArray();
        var (uCrests, uRoots) = DetectThreadExtrema(sArr, rUpper, minSep);
        var (lCrests, lRoots) = DetectThreadExtrema(sArr, rLower, minSep);
        if (uCrests.Count < 2 || lCrests.Count < 2 || uRoots.Count < 1 || lRoots.Count < 1)
        {
            uCrests = uCrests0; uRoots = uRoots0; lCrests = lCrests0; lRoots = lRoots0;
        }

        ImagePoint ToImg(double s, double v) => new(mid.X + s * ax + v * cx, mid.Y + s * ay + v * cy);
        ImagePoint UpperPt(double s, double rad) => ToImg(s, CenterLineV(s) - rad);
        ImagePoint LowerPt(double s, double rad) => ToImg(s, CenterLineV(s) + rad);

        var uCrestImg = uCrests.Select(e => UpperPt(e.S, e.R)).ToList();
        var uRootImg = uRoots.Select(e => UpperPt(e.S, e.R)).ToList();
        var lCrestImg = lCrests.Select(e => LowerPt(e.S, e.R)).ToList();
        var lRootImg = lRoots.Select(e => LowerPt(e.S, e.R)).ToList();

        var axisStartImg = ToImg(sArr[0], CenterLineV(sArr[0]));
        var axisEndImg = ToImg(sArr[^1], CenterLineV(sArr[^1]));
        var axisW = converter.Convert([axisStartImg, axisEndImg]);
        var wLen = Math.Max(1e-12, Distance(axisW[0], axisW[1]));
        var wax = (axisW[1].X - axisW[0].X) / wLen;
        var way = (axisW[1].Y - axisW[0].Y) / wLen;
        var wcx = -way;
        var wcy = wax;

        double WorldS(ImagePoint w) => (w.X - axisW[0].X) * wax + (w.Y - axisW[0].Y) * way;
        double WorldV(ImagePoint w) => (w.X - axisW[0].X) * wcx + (w.Y - axisW[0].Y) * wcy;

        var uCrestW = converter.Convert(uCrestImg);
        var uRootW = converter.Convert(uRootImg);
        var lCrestW = converter.Convert(lCrestImg);
        var lRootW = converter.Convert(lRootImg);

        var major = Math.Abs(lCrestW.Average(WorldV) - uCrestW.Average(WorldV));
        var minor = Math.Abs(lRootW.Average(WorldV) - uRootW.Average(WorldV));
        if (minor > major) (major, minor) = (minor, major);

        var pitchSamples = new List<double>();
        var uCrestS = uCrestW.Select(WorldS).OrderBy(x => x).ToList();
        var lCrestS = lCrestW.Select(WorldS).OrderBy(x => x).ToList();
        for (var i = 0; i + 1 < uCrestS.Count; i++)
        {
            var dp = uCrestS[i + 1] - uCrestS[i];
            if (dp > 1e-6) pitchSamples.Add(dp);
        }
        for (var i = 0; i + 1 < lCrestS.Count; i++)
        {
            var dp = lCrestS[i + 1] - lCrestS[i];
            if (dp > 1e-6) pitchSamples.Add(dp);
        }
        if (pitchSamples.Count == 0)
            throw new InvalidOperationException("螺纹螺距采样失败，未形成有效相邻牙距。");
        var pitch = pitchSamples.Average();

        // Compute flank V-angles & ISO pitch diameter (radial level where tooth width == groove width == P/2)
        var uProfileW = converter.Convert(stations.Select(st => ToImg(st.S, st.UpperV)).ToList());
        var lProfileW = converter.Convert(stations.Select(st => ToImg(st.S, st.LowerV)).ToList());
        var uSW = uProfileW.Select(WorldS).ToArray();
        var uRW = uProfileW.Select(w => Math.Abs(WorldV(w))).ToArray();
        var lSW = lProfileW.Select(WorldS).ToArray();
        var lRW = lProfileW.Select(w => Math.Abs(WorldV(w))).ToArray();

        static double SolveHalfDutyRadius(double[] sVals, double[] rVals, double sMin, double sMax, double rLow, double rHigh)
        {
            if (sVals.Length < 4 || rHigh <= rLow + 1e-9 || sMax <= sMin + 1e-9) return 0.5 * (rLow + rHigh);
            double lo = rLow, hi = rHigh;
            for (var iter = 0; iter < 32; iter++)
            {
                var mid = 0.5 * (lo + hi);
                double above = 0, total = 0;
                for (var i = 0; i + 1 < sVals.Length; i++)
                {
                    double s0 = sVals[i], s1 = sVals[i + 1];
                    double r0 = rVals[i], r1 = rVals[i + 1];
                    if (s1 < s0) { (s0, s1) = (s1, s0); (r0, r1) = (r1, r0); }
                    if (s1 <= sMin || s0 >= sMax) continue;
                    var fullLen = s1 - s0;
                    if (fullLen < 1e-12) continue;
                    // Exact linear clipping of boundary segments to [sMin, sMax] to eliminate upward pitch-diameter bias
                    var t0 = Math.Clamp((sMin - s0) / fullLen, 0.0, 1.0);
                    var t1 = Math.Clamp((sMax - s0) / fullLen, 0.0, 1.0);
                    if (t1 <= t0 + 1e-12) continue;
                    var segLen = (t1 - t0) * fullLen;
                    var cr0 = r0 + t0 * (r1 - r0);
                    var cr1 = r0 + t1 * (r1 - r0);
                    total += segLen;
                    double a = cr0 - mid, b = cr1 - mid;
                    if (a >= 0 && b >= 0) above += segLen;
                    else if (a > 0 && b < 0) above += segLen * (a / (a - b));
                    else if (a < 0 && b > 0) above += segLen * (b / (b - a));
                }
                if (total <= 1e-12) return 0.5 * (rLow + rHigh);
                if (above / total > 0.5) lo = mid; else hi = mid;
            }
            return 0.5 * (lo + hi);
        }

        var uSpanMin = uCrestS.Count >= 2 ? uCrestS[0] : uSW[0];
        var uSpanMax = uCrestS.Count >= 2 ? uCrestS[^1] : uSW[^1];
        var lSpanMin = lCrestS.Count >= 2 ? lCrestS[0] : lSW[0];
        var lSpanMax = lCrestS.Count >= 2 ? lCrestS[^1] : lSW[^1];
        var uPitchR = SolveHalfDutyRadius(uSW, uRW, uSpanMin, uSpanMax, uRootW.Average(w => Math.Abs(WorldV(w))), uCrestW.Average(w => Math.Abs(WorldV(w))));
        var lPitchR = SolveHalfDutyRadius(lSW, lRW, lSpanMin, lSpanMax, lRootW.Average(w => Math.Abs(WorldV(w))), lCrestW.Average(w => Math.Abs(WorldV(w))));
        var solvedPitchDia = uPitchR + lPitchR;
        var pitchDiameter = double.IsFinite(solvedPitchDia) && solvedPitchDia > minor && solvedPitchDia < major
            ? solvedPitchDia
            : (major + minor) * 0.5;

        var flankAngles = new List<double>();
        CollectThreadFlankAngles(uSW, uRW, uCrests, uRoots, flankAngles);
        CollectThreadFlankAngles(lSW, lRW, lCrests, lRoots, flankAngles);
        double? flankAngle = flankAngles.Count > 0 ? Math.Clamp(flankAngles.Average(), 5.0, 175.0) : null;

        var mode = string.IsNullOrEmpty(item.ValueMode) ? "major" : item.ValueMode;
        if (mode == "flank-angle" && flankAngle is null)
            throw new InvalidOperationException("未能拟合出有效螺纹牙侧斜面，无法计算牙型角；请提高对比度或框选至少 3 个完整牙型。");
        result.Value = mode switch
        {
            "minor" => minor,
            "pitch-diameter" => pitchDiameter,
            "pitch" => pitch,
            "flank-angle" => flankAngle!.Value,
            _ => major
        };
        result.Unit = mode == "flank-angle" ? "°" : converter.Unit;
        result.Samples = mode == "pitch" ? pitchSamples : [];
        result.DetectedCount = Math.Max(uCrests.Count, lCrests.Count);
        result.IsReference = false;
        result.Geometry = [axisStartImg, axisEndImg];

        var upperCrestR = uCrests.Average(e => e.R);
        var lowerCrestR = lCrests.Average(e => e.R);
        var upperRootR = uRoots.Average(e => e.R);
        var lowerRootR = lRoots.Average(e => e.R);
        result.SampleGeometry =
        [
            [UpperPt(sArr[0], upperCrestR), UpperPt(sArr[^1], upperCrestR)],
            [LowerPt(sArr[0], lowerCrestR), LowerPt(sArr[^1], lowerCrestR)],
            [UpperPt(sArr[0], upperRootR), UpperPt(sArr[^1], upperRootR)],
            [LowerPt(sArr[0], lowerRootR), LowerPt(sArr[^1], lowerRootR)]
        ];
        result.EdgePoints = [.. uCrestImg, .. lCrestImg, .. uRootImg, .. lRootImg];
        var upperFlank = DownsamplePoints(stations.Select(st => ToImg(st.S, st.UpperV)).ToList(), 120);
        var lowerFlank = DownsamplePoints(stations.Select(st => ToImg(st.S, st.LowerV)).ToList(), 120);
        result.DisplayContours = [upperFlank, lowerFlank];
        result.DisplayContour = [];

        var modeLabel = mode switch
        {
            "minor" => "小径",
            "pitch-diameter" => "中径",
            "pitch" => "螺距",
            "flank-angle" => "牙型角",
            _ => "大径"
        };
        var stdNote = ThreadToleranceCatalog.TryGet(item.ThreadStandard, out var stdSpec) && stdSpec is not null
            ? $" · 标准 {stdSpec.Code} (P={stdSpec.PitchMm:0.##})"
            : "";
        var flankText = flankAngle is double fa ? $"{fa:0.0}°" : "—";
        result.EvaluationMethod = $"螺纹亚像素轮廓解析（{modeLabel} · 上/下 {uCrests.Count}/{lCrests.Count} 牙）";
        result.Message = $"大径 {major:0.###} · 中径 {pitchDiameter:0.###} · 小径 {minor:0.###} · 螺距 {pitch:0.###} {converter.Unit} · 牙型角 {flankText}{stdNote}";
    }

    private readonly record struct ThreadExtremum(int Index, double S, double R);

    private static (List<ThreadExtremum> Crests, List<ThreadExtremum> Roots) DetectThreadExtrema(double[] s, double[] r, double minSpacing)
    {
        var n = r.Length;
        var crests = new List<ThreadExtremum>();
        var roots = new List<ThreadExtremum>();
        if (n < 6) return (crests, roots);

        var sorted = r.OrderBy(v => v).ToArray();
        var amp = sorted[(int)(0.95 * (n - 1))] - sorted[(int)(0.05 * (n - 1))];
        if (amp < 0.8) return (crests, roots);

        var smooth = new double[n];
        smooth[0] = r[0];
        smooth[^1] = r[^1];
        for (var i = 1; i < n - 1; i++)
            smooth[i] = 0.25 * r[i - 1] + 0.5 * r[i] + 0.25 * r[i + 1];

        var prominence = Math.Max(0.45, amp * 0.28);
        var plateauTol = Math.Max(0.15, amp * 0.03);

        ThreadExtremum Refine(int approxIdx, bool isMax)
        {
            var lo = Math.Max(0, approxIdx - 2);
            var hi = Math.Min(n - 1, approxIdx + 2);
            var bestIdx = approxIdx;
            for (var k = lo; k <= hi; k++)
                if (isMax ? r[k] > r[bestIdx] : r[k] < r[bestIdx]) bestIdx = k;
            var bestVal = r[bestIdx];

            // Handle flat ISO crests/roots symmetrically by centering the plateau
            var pLo = bestIdx;
            var pHi = bestIdx;
            while (pLo > 0 && Math.Abs(r[pLo - 1] - bestVal) <= plateauTol) pLo--;
            while (pHi < n - 1 && Math.Abs(r[pHi + 1] - bestVal) <= plateauTol) pHi++;
            if (pHi > pLo)
            {
                var avgS = 0.5 * (s[pLo] + s[pHi]);
                var midIdx = (pLo + pHi) / 2;
                return new ThreadExtremum(midIdx, avgS, bestVal);
            }
            if (bestIdx > 0 && bestIdx < n - 1)
            {
                var denom = r[bestIdx - 1] - 2.0 * r[bestIdx] + r[bestIdx + 1];
                if (Math.Abs(denom) > 1e-9)
                {
                    var delta = Math.Clamp(0.5 * (r[bestIdx - 1] - r[bestIdx + 1]) / denom, -0.5, 0.5);
                    var stepS = 0.5 * (s[bestIdx + 1] - s[bestIdx - 1]);
                    var interpR = bestVal - 0.25 * (r[bestIdx - 1] - r[bestIdx + 1]) * delta;
                    return new ThreadExtremum(bestIdx, s[bestIdx] + delta * stepS, isMax ? Math.Max(bestVal, interpR) : Math.Min(bestVal, interpR));
                }
            }
            return new ThreadExtremum(bestIdx, s[bestIdx], bestVal);
        }

        // Hysteresis alternating peak/valley state machine
        var lookingForCrest = true;
        var curMax = smooth[0]; var curMaxIdx = 0;
        var curMin = smooth[0]; var curMinIdx = 0;
        var initialized = false;

        for (var i = 1; i < n; i++)
        {
            var v = smooth[i];
            if (!initialized)
            {
                if (v > curMax) { curMax = v; curMaxIdx = i; }
                if (v < curMin) { curMin = v; curMinIdx = i; }
                if (curMax - v >= prominence)
                {
                    initialized = true;
                    if (curMaxIdx > 0) crests.Add(Refine(curMaxIdx, true));
                    curMin = v; curMinIdx = i;
                    lookingForCrest = false;
                }
                else if (v - curMin >= prominence)
                {
                    initialized = true;
                    if (curMinIdx > 0) roots.Add(Refine(curMinIdx, false));
                    curMax = v; curMaxIdx = i;
                    lookingForCrest = true;
                }
                continue;
            }

            if (lookingForCrest)
            {
                if (v > curMax) { curMax = v; curMaxIdx = i; }
                else if (curMax - v >= prominence)
                {
                    var ext = Refine(curMaxIdx, true);
                    if (crests.Count == 0 || ext.S - crests[^1].S >= minSpacing)
                        crests.Add(ext);
                    curMin = v; curMinIdx = i;
                    lookingForCrest = false;
                }
            }
            else
            {
                if (v < curMin) { curMin = v; curMinIdx = i; }
                else if (v - curMin >= prominence)
                {
                    var ext = Refine(curMinIdx, false);
                    if (roots.Count == 0 || ext.S - roots[^1].S >= minSpacing)
                        roots.Add(ext);
                    curMax = v; curMaxIdx = i;
                    lookingForCrest = true;
                }
            }
        }
        return (crests, roots);
    }

    private static void CollectThreadFlankAngles(double[] sW, double[] rW,
        List<ThreadExtremum> crests, List<ThreadExtremum> roots, List<double> outputDeg)
    {
        var events = crests.Select(c => (IsCrest: true, E: c))
            .Concat(roots.Select(rt => (IsCrest: false, E: rt)))
            .OrderBy(x => x.E.Index)
            .ToList();
        if (events.Count < 3) return;

        double? FitFlankHalfAngleRad(int idxA, int idxB)
        {
            if (idxB <= idxA) return null;
            var rLo = Math.Min(rW[idxA], rW[idxB]);
            var rHi = Math.Max(rW[idxA], rW[idxB]);
            var span = rHi - rLo;
            if (span < 1e-6) return null;

            // Use middle 60% of flank height to avoid flat crests & rounded roots
            var bandLo = rLo + 0.2 * span;
            var bandHi = rHi - 0.2 * span;
            var pts = new List<(double S, double R)>();
            for (var k = idxA; k <= idxB; k++)
                if (rW[k] >= bandLo && rW[k] <= bandHi)
                    pts.Add((sW[k], rW[k]));

            double slope;
            if (pts.Count >= 2)
            {
                var ms = pts.Average(p => p.S);
                var mr = pts.Average(p => p.R);
                double num = 0, den = 0;
                foreach (var p in pts) { var ds = p.S - ms; num += ds * (p.R - mr); den += ds * ds; }
                if (den < 1e-12) return null;
                slope = num / den;
            }
            else
            {
                var ds = sW[idxB] - sW[idxA];
                if (Math.Abs(ds) < 1e-9) return null;
                slope = (rW[idxB] - rW[idxA]) / ds;
            }
            var absSlope = Math.Abs(slope);
            if (!double.IsFinite(absSlope) || absSlope < 1e-4) return null;
            return Math.Atan2(1.0, absSlope);
        }

        for (var i = 1; i < events.Count - 1; i++)
        {
            if (events[i - 1].IsCrest == events[i].IsCrest || events[i].IsCrest == events[i + 1].IsCrest) continue;
            var left = FitFlankHalfAngleRad(events[i - 1].E.Index, events[i].E.Index);
            var right = FitFlankHalfAngleRad(events[i].E.Index, events[i + 1].E.Index);
            if (left is double lh && right is double rh)
            {
                var vDeg = (lh + rh) * 180.0 / Math.PI;
                if (double.IsFinite(vDeg) && vDeg > 5.0 && vDeg < 175.0)
                    outputDeg.Add(vDeg);
            }
        }
    }

    // =========================================================================
    // 10. GaugeLine (测量仪线, instrument 4-146)
    // =========================================================================
    private static void MeasureGaugeLine(QImage image, MeasurementItem item, ItemResult result,
        ItemResult? referenceLine, Func<double, double, ImagePoint> transform, WorldConverter converter, int width, int height)
    {
        ImagePoint b1Img, b2Img;
        if (referenceLine is not null)
        {
            if (!MeasurementCatalog.IsLineKind(referenceLine.Kind) || referenceLine.Geometry.Count != 2)
                throw new InvalidOperationException("测量仪线引用的基准要素必须为直线。");
            b1Img = referenceLine.Geometry[0];
            b2Img = referenceLine.Geometry[1];
        }
        else
        {
            b1Img = transform(item.Roi.X1, item.Roi.Y1);
            b2Img = transform(item.Roi.X2, item.Roi.Y2);
            if (Distance(b1Img, b2Img) < 8)
                throw new ArgumentException("测量仪线区域至少长 8 px（或请引用基准直线）。");
        }

        var bW = converter.Convert([b1Img, b2Img]);
        var bLen = Distance(bW[0], bW[1]);
        if (!double.IsFinite(bLen) || bLen < 1e-9)
            throw new InvalidOperationException("测量仪线的基准直线退化。");

        var ux = (bW[1].X - bW[0].X) / bLen;
        var uy = (bW[1].Y - bW[0].Y) / bLen;
        var nx = -uy;
        var ny = ux;
        var rawOffset = double.IsFinite(item.ConstructionRadius) ? item.ConstructionRadius : 0.0;
        var signedOffset = (item.SolutionIndex & 1) == 1 ? -rawOffset : rawOffset;

        var g1W = new ImagePoint(bW[0].X + signedOffset * nx, bW[0].Y + signedOffset * ny);
        var g2W = new ImagePoint(bW[1].X + signedOffset * nx, bW[1].Y + signedOffset * ny);
        var gImg = converter.ImageFromWorld([g1W, g2W]);

        if (item.ValueMode != "width")
        {
            result.Geometry = gImg;
            result.Value = Distance(g1W, g2W);
            result.Unit = converter.Unit;
            result.IsReference = true;
            result.Verdict = "参考";
            result.EvaluationMethod = referenceLine is not null
                ? $"测量仪线（相对「{referenceLine.Name}」偏移 {signedOffset:+0.###;-0.###;0} {converter.Unit}）"
                : $"测量仪线（ROI 偏移 {signedOffset:+0.###;-0.###;0} {converter.Unit}）";
            result.Message = $"偏移 {signedOffset:+0.###;-0.###;0} {converter.Unit} · 规线跨度 {result.Value:0.###} {converter.Unit}";
            return;
        }

        // Width mode: intersect edges along the virtual gauge line
        var gLenImg = Distance(gImg[0], gImg[1]);
        if (!double.IsFinite(gLenImg) || gLenImg < 4)
            throw new InvalidOperationException("虚拟规线在图像中长度不足，无法扫描交点宽度。");

        var gx = (gImg[1].X - gImg[0].X) / gLenImg;
        var gy = (gImg[1].Y - gImg[0].Y) / gLenImg;
        var gCenter = new ImagePoint((gImg[0].X + gImg[1].X) * 0.5, (gImg[0].Y + gImg[1].Y) * 0.5);
        var halfW = Math.Clamp(item.CaliperWidth <= 0 ? 2.0 : item.CaliperWidth, 0.5, 20.0);
        var halfLen = gLenImg * 0.5;
        if (!ProfileRectangleFits(gCenter, gx, gy, halfLen, halfW, width, height))
        {
            var maxX = Math.Abs(gx) > 1e-6 ? Math.Min(gCenter.X - 2.0, width - 2.0 - gCenter.X) / Math.Abs(gx) - Math.Abs(gy) * halfW / Math.Abs(gx) : double.PositiveInfinity;
            var maxY = Math.Abs(gy) > 1e-6 ? Math.Min(gCenter.Y - 2.0, height - 2.0 - gCenter.Y) / Math.Abs(gy) - Math.Abs(gx) * halfW / Math.Abs(gy) : double.PositiveInfinity;
            halfLen = Math.Min(halfLen, Math.Min(maxX, maxY));
        }
        if (halfLen < 3.0 || !ProfileRectangleFits(gCenter, gx, gy, halfLen, halfW, width, height))
            throw new InvalidOperationException("偏移后的测量仪线超出图像范围，无法扫描交点。");

        var sigma = Math.Clamp(item.EdgeSigma <= 0 ? 1.0 : item.EdgeSigma, 0.4, 10.0);
        var threshold = item.EdgeThreshold <= 0 ? 20.0 : item.EdgeThreshold;
        var transition = item.EdgeTransition is "positive" or "negative" ? item.EdgeTransition : "all";
        var masks = BuildTransformedMasks(item, transform);

        var hits = new List<(double Proj, ImagePoint Pt)>();
        O.GenMeasureRectangle2(gCenter.Y, gCenter.X, Math.Atan2(-gy, gx), halfLen, halfW, width, height, "bilinear", out var handle);
        using (handle)
        {
            O.MeasurePos(image, handle, sigma, threshold, transition, "all", out var rows, out var cols, out var amps, out var dists);
            using (rows) using (cols) using (amps) using (dists)
            {
                for (var i = 0; i < rows.Count; i++)
                {
                    var pt = new ImagePoint(cols.GetDouble(i), rows.GetDouble(i));
                    if (!FinitePoint(pt) || IsPointMasked(pt, masks)) continue;
                    var proj = (pt.X - gCenter.X) * gx + (pt.Y - gCenter.Y) * gy;
                    hits.Add((proj, pt));
                }
            }
        }

        hits = hits.OrderBy(h => h.Proj).ToList();
        if (hits.Count < 2)
            throw new InvalidOperationException($"测量仪线仅检出 {hits.Count} 个边缘交点（至少需要 2 个以计算截距宽度）。");

        // F-P1-22: Use explicit GaugePairMode defaulting to "outer-span" (hits[0]..hits[^1]) so hollow rings/pipes measure full outer span
        var pairMode = string.IsNullOrWhiteSpace(item.GaugePairMode) ? "outer-span" : item.GaugePairMode;
        var (pStart, pEnd) = pairMode switch
        {
            "first-pair" => (hits[0].Pt, hits[1].Pt),
            "last-pair" => (hits[^2].Pt, hits[^1].Pt),
            _ => (hits[0].Pt, hits[^1].Pt)
        };
        var wHits = converter.Convert([pStart, pEnd]);
        var spanW = Distance(wHits[0], wHits[1]);

        result.Geometry = [pStart, pEnd];
        result.SampleGeometry = [gImg];
        result.EdgePoints = hits.Select(h => h.Pt).ToList();
        result.Value = spanW;
        result.Unit = converter.Unit;
        result.IsReference = false;
        result.EvaluationMethod = $"测量仪线交点宽度（偏移 {signedOffset:+0.###;-0.###;0} {converter.Unit} · 检出 {hits.Count} 交点）";
        result.Message = $"规线截距宽度 {spanW:0.####} {converter.Unit}";
    }

    // =========================================================================
    // Burr / Notch Inspection (instrument 4-155 & 10-43)
    // =========================================================================
    private static void ApplyBurrNotchToDerived(MeasurementProgram program, RunResult run,
        Func<double, double, ImagePoint> transform, WorldConverter converter)
    {
        foreach (var item in program.Items.Where(i => i.Kind is MeasurementKind.CombineLine or MeasurementKind.CombineCircle))
        {
            var res = run.Items.FirstOrDefault(r => r.ItemId == item.Id);
            if (res is not null) ApplyBurrNotchCheck(program, item, res, transform, converter);
        }
    }

    private static void ApplyBurrNotchCheck(MeasurementProgram program, MeasurementItem item, ItemResult result,
        Func<double, double, ImagePoint> transform, WorldConverter converter)
    {
        if (item.Kind is not (MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc
            or MeasurementKind.CombineLine or MeasurementKind.CombineCircle
            or MeasurementKind.PeakLine or MeasurementKind.PeakCircle)) return;
        if (!program.EnableBurrNotchCheck && !item.EnableBurrCheck) return;
        if (result.Verdict == "未测出" || result.Geometry.Count == 0) return;

        var thresholdPx = Math.Max(0.5, double.IsFinite(item.BurrThresholdPx) ? item.BurrThresholdPx : 2.5);
        var minCount = Math.Max(1, item.BurrMinCount);
        var masks = BuildTransformedMasks(item, transform);

        var isLine = item.Kind is MeasurementKind.Line or MeasurementKind.CombineLine or MeasurementKind.PeakLine;
        var isCircle = item.Kind is MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.CombineCircle or MeasurementKind.PeakCircle;
        if (isLine && result.Geometry.Count != 2) return;
        if (isCircle && (!double.IsFinite(result.Radius) || result.Radius <= 0)) return;

        var isCalibrated = !string.Equals(converter.Unit, "px", StringComparison.OrdinalIgnoreCase);
        var burrPts = new List<ImagePoint>();
        var maxDevWorld = 0.0;

        if (isCalibrated)
        {
            // F-P1-25: Evaluate burr/notch residuals directly in calibrated world coordinates so perspective/lens distortion never triggers false burr NGs!
            var anchor = isLine
                ? new ImagePoint(0.5 * (result.Geometry[0].X + result.Geometry[1].X), 0.5 * (result.Geometry[0].Y + result.Geometry[1].Y))
                : result.Geometry[0];
            var worldPerPx = EstimateLocalWorldPerPixel(anchor, converter);
            var thresholdWorld = thresholdPx * worldPerPx;

            double wl0x = 0, wl0y = 0, wlnx = 0, wlny = 0;
            ImagePoint cW = new(0, 0);
            double rW = 0;
            if (isLine)
            {
                var lw = converter.Convert(result.Geometry);
                var lenW = Distance(lw[0], lw[1]);
                if (!double.IsFinite(lenW) || lenW < 1e-12) return;
                wl0x = lw[0].X; wl0y = lw[0].Y;
                wlnx = -(lw[1].Y - lw[0].Y) / lenW;
                wlny = (lw[1].X - lw[0].X) / lenW;
            }
            else
            {
                cW = converter.Convert(result.Geometry)[0];
                rW = CircleWorldRadius(result, cW, converter);
                if (!double.IsFinite(rW) || rW <= 1e-9) return;
            }

            void InspectWorldList(List<ImagePoint> source)
            {
                var validImg = new List<ImagePoint>(source.Count);
                foreach (var pt in source)
                {
                    if (!FinitePoint(pt) || IsPointMasked(pt, masks)) continue;
                    validImg.Add(pt);
                }
                if (validImg.Count == 0) return;
                var wPts = converter.Convert(validImg);
                for (var i = 0; i < validImg.Count; i++)
                {
                    var wPt = wPts[i];
                    var devW = isLine
                        ? Math.Abs((wPt.X - wl0x) * wlnx + (wPt.Y - wl0y) * wlny)
                        : Math.Abs(Distance(wPt, cW) - rW);
                    if (double.IsFinite(devW) && devW > thresholdWorld)
                    {
                        burrPts.Add(validImg[i]);
                        if (devW > maxDevWorld) maxDevWorld = devW;
                    }
                }
            }

            InspectWorldList(result.EdgePoints);
            InspectWorldList(result.RejectedEdgePoints);
        }
        else
        {
            double l0x = 0, l0y = 0, lnx = 0, lny = 0;
            if (isLine)
            {
                var p0 = result.Geometry[0];
                var p1 = result.Geometry[1];
                var len = Distance(p0, p1);
                if (len < 1e-9) return;
                l0x = p0.X; l0y = p0.Y;
                lnx = -(p1.Y - p0.Y) / len;
                lny = (p1.X - p0.X) / len;
            }
            var cImg = result.Geometry[0];
            var rImg = result.Radius;

            void InspectPixelList(List<ImagePoint> source)
            {
                foreach (var pt in source)
                {
                    if (!FinitePoint(pt) || IsPointMasked(pt, masks)) continue;
                    var devPx = isLine
                        ? Math.Abs((pt.X - l0x) * lnx + (pt.Y - l0y) * lny)
                        : Math.Abs(Distance(pt, cImg) - rImg);
                    if (double.IsFinite(devPx) && devPx > thresholdPx)
                    {
                        burrPts.Add(pt);
                        if (devPx > maxDevWorld) maxDevWorld = devPx;
                    }
                }
            }

            InspectPixelList(result.EdgePoints);
            InspectPixelList(result.RejectedEdgePoints);
        }

        result.BurrPoints = burrPts;
        result.BurrCount = burrPts.Count;
        if (burrPts.Count == 0)
        {
            result.MaxBurrDeviation = null;
            return;
        }
        result.MaxBurrDeviation = maxDevWorld;

        if (result.BurrCount >= minCount)
        {
            var note = $"毛边/缺口 {result.BurrCount} 处 (最大 {maxDevWorld:0.###} {result.Unit})";
            result.Message = string.IsNullOrEmpty(result.Message) ? note : result.Message + " · " + note;
            if (result.Verdict == "OK" && !result.IsReference)
            {
                result.Verdict = "NG";
                result.IsWarning = false;
            }
        }
    }

    // =========================================================================
    // Best-Fit Datum Solver (instrument 4-185, 2D Rigid Kabsch / Procrustes + PCA Fallback)
    // =========================================================================
    private static (double X, double Y, double Angle)? TransformBestFitDatum(MeasurementProgram program, RunResult run, WorldConverter converter)
    {
        var datum = program.Datum;
        var ids = datum.BestFitItemIds ?? [];
        var refs = datum.BestFitReferencePoints ?? [];
        if (ids.Count == 0) return null;

        var hasMatchedRefs = refs.Count == ids.Count && refs.Count > 0;
        var measuredImg = new List<ImagePoint>(ids.Count);
        var refImg = new List<ImagePoint>(ids.Count);

        for (var i = 0; i < ids.Count; i++)
        {
            var itemRes = run.Items.FirstOrDefault(r => r.ItemId == ids[i] && r.Verdict != "未测出" && r.Geometry.Count > 0);
            if (itemRes is null) continue;
            var pt = itemRes.Geometry.Count == 1 ? itemRes.Geometry[0] : Center(itemRes.Geometry);
            if (!FinitePoint(pt)) continue;
            measuredImg.Add(pt);
            if (hasMatchedRefs && FinitePoint(refs[i])) refImg.Add(refs[i]);
        }

        if (measuredImg.Count == 0) return null;
        // F-P2-12: Multi-feature best-fit datum requires >= 2 surviving features to constrain rotation; never silently collapse to 0 deg
        if (ids.Count >= 2 && measuredImg.Count < 2) return null;
        var measuredW = converter.Convert(measuredImg);
        var reverseOffset = datum.ReverseXAxis ? Math.PI : 0.0;

        if (hasMatchedRefs && refImg.Count == measuredImg.Count && measuredW.Count >= 2)
        {
            var refW = converter.Convert(refImg);
            var pmx = measuredW.Average(p => p.X);
            var pmy = measuredW.Average(p => p.Y);
            var qmx = refW.Average(q => q.X);
            var qmy = refW.Average(q => q.Y);

            // 2D Kabsch / Procrustes optimal rigid rotation p_i ≈ O + R(theta) * q_i
            double cSum = 0, sSum = 0;
            for (var i = 0; i < measuredW.Count; i++)
            {
                var px = measuredW[i].X - pmx;
                var py = measuredW[i].Y - pmy;
                var qx = refW[i].X - qmx;
                var qy = refW[i].Y - qmy;
                cSum += qx * px + qy * py;
                sSum += qx * py - qy * px;
            }
            var theta = (cSum * cSum + sSum * sSum > 1e-18) ? Math.Atan2(sSum, cSum) : 0.0;
            var cos = Math.Cos(theta);
            var sin = Math.Sin(theta);
            var originX = pmx - (cos * qmx - sin * qmy);
            var originY = pmy - (sin * qmx + cos * qmy);
            return (originX, originY, theta + reverseOffset);
        }

        // Deterministic fallback: centroid as Origin, PCA principal direction as X-axis
        var cx = measuredW.Average(p => p.X);
        var cy = measuredW.Average(p => p.Y);
        if (measuredW.Count == 1)
            return (cx, cy, datum.AngleDegrees * Math.PI / 180.0 + reverseOffset);

        double sxx = 0, syy = 0, sxy = 0;
        foreach (var p in measuredW)
        {
            var dx = p.X - cx;
            var dy = p.Y - cy;
            sxx += dx * dx;
            syy += dy * dy;
            sxy += dx * dy;
        }
        var pcaAngle = (sxx + syy > 1e-18) ? 0.5 * Math.Atan2(2.0 * sxy, sxx - syy) : 0.0;
        if ((measuredW[^1].X - measuredW[0].X) * Math.Cos(pcaAngle) + (measuredW[^1].Y - measuredW[0].Y) * Math.Sin(pcaAngle) < 0)
            pcaAngle += Math.PI;

        return (cx, cy, pcaAngle + reverseOffset);
    }

    // =========================================================================
    // LinearPitch Angle Datum Alignment Helper
    // =========================================================================
    private static void ApplyDatumToLinearPitchAngles(MeasurementProgram program, RunResult run, double datumAngleRad)
    {
        var datumDeg = datumAngleRad * 180.0 / Math.PI;
        foreach (var item in program.Items.Where(i => i.Kind == MeasurementKind.LinearPitch && i.PitchMeasureType == "angle"))
        {
            var res = run.Items.FirstOrDefault(r => r.ItemId == item.Id);
            if (res is null || res.Verdict == "未测出" || res.Samples.Count == 0) continue;

            var firstAng = NormalizeSignedDegrees((res.Samples[0] - item.ValueOffset) - datumDeg);
            var adjusted = res.Samples
                .Select(s => firstAng + NormalizeSignedDegrees(((s - item.ValueOffset) - datumDeg) - firstAng))
                .ToList();
            res.Samples = adjusted;
            res.Value = NormalizeSignedDegrees(adjusted.Average());
            res.Unit = "°";
            if (res.CumulativeError.HasValue && item.Nominal > 0)
            {
                double cum = 0, minCum = 0, maxCum = 0;
                foreach (var a in adjusted)
                {
                    cum += a - item.Nominal;
                    if (cum < minCum) minCum = cum;
                    if (cum > maxCum) maxCum = cum;
                }
                res.CumulativeError = maxCum - minCum;
            }
            res.Message = $"直线节距倾角（相对基准）：共{adjusted.Count}段，平均{res.Value:0.####}°，范围{adjusted.Min():0.####}°～{adjusted.Max():0.####}°。";
            Judge(item, res);
        }
    }

    private static double NormalizeSignedDegrees(double deg)
    {
        var a = deg % 360.0;
        if (a > 180.0) a -= 360.0;
        if (a <= -180.0) a += 360.0;
        return a;
    }
}
