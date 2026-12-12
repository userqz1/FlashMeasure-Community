using QiVision;
using O = QiVision.QOperatorSet;
namespace FlashMeasure.Core;
public sealed partial class MeasurementEngine
{
    internal static void ApplyMaterialConditionBonus(MeasurementProgram program, RunResult run, MeasurementItem item, ItemResult result)
    {
        if (!MeasurementCatalog.IsGeometricTolerance(item.Kind) || item.MaterialCondition is not ("MMC" or "LMC")) return;
        var sizeId = !string.IsNullOrWhiteSpace(item.SizeReferenceId) ? item.SizeReferenceId : item.ReferenceA;
        var sizeItem = program.Items.FirstOrDefault(p => p.Id == sizeId);
        var sizeRes = run.Items.FirstOrDefault(r => r.ItemId == sizeId);
        if (sizeItem is null || sizeRes?.Value is not double actualSize || !double.IsFinite(actualSize))
            throw new InvalidOperationException($"{item.MaterialCondition} 实体补偿引用的尺寸要素未测出。");
        if (sizeItem.Kind is not (MeasurementKind.Circle or MeasurementKind.CombineCircle or MeasurementKind.PeakCircle or MeasurementKind.EdgeWidth or MeasurementKind.Slot))
            throw new InvalidOperationException($"{item.MaterialCondition} 实体补偿须关联圆、结合圆、峰值圆、槽孔或宽度尺寸要素。");
        var sizeLower = sizeItem.Nominal + sizeItem.LowerTolerance;
        var sizeUpper = sizeItem.Nominal + sizeItem.UpperTolerance;
        if (sizeUpper <= sizeLower)
            throw new InvalidOperationException($"关联尺寸「{sizeItem.Name}」公差带无效，无法计算 {item.MaterialCondition} 补偿。");

        // Standard internal (hole/slot) vs external (shaft/outer width) bonus tolerance per ASME Y14.5 / ISO 2692
        var isExternal = string.Equals(item.MaterialFeatureType, "external", StringComparison.OrdinalIgnoreCase);
        var rawBonus = (item.MaterialCondition, isExternal) switch
        {
            ("MMC", false) => actualSize - sizeLower,
            ("LMC", false) => sizeUpper - actualSize,
            ("MMC", true) => sizeUpper - actualSize,
            ("LMC", true) => actualSize - sizeLower,
            _ => 0
        };
        var maxSizeBand = sizeUpper - sizeLower;
        var isRadiusSize = sizeItem.Kind is MeasurementKind.Circle or MeasurementKind.CombineCircle
            or MeasurementKind.PeakCircle or MeasurementKind.Slot
            && string.Equals(sizeItem.ValueMode, "radius", StringComparison.OrdinalIgnoreCase);
        var isRadialToleranceOutput = item.Kind == MeasurementKind.Position
            && string.Equals(item.ValueMode, "radial", StringComparison.OrdinalIgnoreCase);
        // Convert size departure to diametral/full-width bonus first, then convert to radial half-zone if Position is in radial mode.
        var bonusDiametral = Math.Clamp(rawBonus, 0, maxSizeBand) * (isRadiusSize ? 2.0 : 1.0);
        var bonus = isRadialToleranceOutput ? bonusDiametral * 0.5 : bonusDiametral;
        result.UpperLimit = item.Nominal + item.UpperTolerance + bonus;
        if (result.WarningUpperLimit is double wu) result.WarningUpperLimit = wu + bonus;
        var symbol = item.MaterialCondition == "MMC" ? "Ⓜ" : "Ⓛ";
        var featureLabel = isExternal ? "外轴/外宽基准" : "内孔基准";
        var bonusNote = $"{item.MaterialCondition} {symbol} 实体补偿 +{bonus:0.####} {result.Unit}（动态上限 {result.UpperLimit:0.####}，按「{sizeItem.Name}」{featureLabel}）";
        result.EvaluationMethod = string.IsNullOrWhiteSpace(result.EvaluationMethod) ? bonusNote : result.EvaluationMethod + " · " + bonusNote;
    }

    private static ImagePoint Center(List<ImagePoint> geometry) => geometry.Count == 1 ? geometry[0] : new((geometry[0].X + geometry[1].X) / 2, (geometry[0].Y + geometry[1].Y) / 2);
    private static ImagePoint LineIntersection(List<ImagePoint> a, List<ImagePoint> b)
    {
        if (a.Count != 2 || b.Count != 2) throw new InvalidOperationException("交点需要两条直线。");
        O.IntersectionLines(a[0].Y, a[0].X, a[1].Y, a[1].X, b[0].Y, b[0].X, b[1].Y, b[1].X, out var rows, out var cols, out var overlapping);
        using (rows) using (cols)
        {
            if (overlapping != 0 || rows.Count == 0 || cols.Count == 0) throw new InvalidOperationException("两条线重合或平行，不能确定唯一交点。");
            return new(cols.GetDouble(0), rows.GetDouble(0));
        }
    }
    private static void MeasurePoint(QImage image, MeasurementItem item, ItemResult result, Func<double, double, ImagePoint> transform, WorldConverter converter, int width, int height)
    {
        if (!double.IsFinite(item.Roi.SearchWidth) || item.Roi.SearchWidth < 2 || item.Roi.SearchWidth > 200) throw new ArgumentException("边缘搜索半宽必须为2–200 px。");
        var a = transform(item.Roi.X1, item.Roi.Y1); var b = transform(item.Roi.X2, item.Roi.Y2); var length = Distance(a, b);
        if (length < 8) throw new ArgumentException("边缘点扫描线至少长8 px，并应穿过目标边缘。");
        var scaledSw = TransformSearchWidth(item.Roi, transform);
        var halfBand = Math.Max(1.0, scaledSw * 0.5);
        var center = new ImagePoint((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        var tx = (b.X - a.X) / length;
        var ty = (b.Y - a.Y) / length;
        // F-P1-13: Account for lateral half-band SearchWidth/2 in rotated scan-rectangle envelope check
        if (!ProfileRectangleFits(center, tx, ty, length * 0.5, Math.Max(3.0, halfBand), width, height))
            throw new ArgumentException("测量搜索区域超出图像，已停止该项目以避免边界伪测量。");
        var phi = Math.Atan2(-(b.Y - a.Y), b.X - a.X);
        var masks = BuildTransformedMasks(item, transform);
        O.GenMeasureRectangle2(center.Y, center.X, phi, length / 2, halfBand, width, height, "bilinear", out var handle);
        using (handle)
        {
            var sigma = item.EdgeSigma is >= 0.4 and <= 10.0 ? item.EdgeSigma : 1.0;
            O.MeasurePos(image, handle, sigma, item.EdgeThreshold, item.EdgeTransition, "all", out var rows, out var columns, out var amplitude, out var distance);
            using (rows) using (columns) using (amplitude) using (distance)
            {
                var candidates = new List<(ImagePoint Pt, double Amp)>(rows.Count);
                var maskedOut = new List<ImagePoint>();
                for (var i = 0; i < rows.Count; i++)
                {
                    var pt = new ImagePoint(columns.GetDouble(i), rows.GetDouble(i));
                    if (!FinitePoint(pt)) continue;
                    if (IsPointMasked(pt, masks)) { maskedOut.Add(pt); continue; }
                    candidates.Add((pt, amplitude.GetDouble(i)));
                }
                result.RejectedEdgePoints = maskedOut;
                if (candidates.Count == 0)
                    throw new InvalidOperationException(maskedOut.Count > 0 ? "扫描线边缘点均位于屏蔽区内，未测得有效边缘点。" : "扫描线未测得有效边缘点。");
                var sel = string.IsNullOrEmpty(item.MeasureSelect) ? "nearest" : item.MeasureSelect;
                var chosen = sel switch
                {
                    "first" => candidates[0].Pt,
                    "last" => candidates[^1].Pt,
                    "strongest" => candidates.OrderByDescending(c => Math.Abs(c.Amp)).First().Pt,
                    _ => candidates.OrderBy(c => Math.Pow(c.Pt.X - center.X, 2) + Math.Pow(c.Pt.Y - center.Y, 2)).First().Pt
                };
                result.Geometry = [chosen]; result.EdgePoints = [chosen]; result.Value = null;
            }
        }
    }
    private static void ProcessDerived(MeasurementProgram program, RunResult run, WorldConverter converter,
        QImage image, Func<double, double, ImagePoint> transform, int width, int height)
    {
        var geometryKinds = new[] { MeasurementKind.Midpoint, MeasurementKind.Intersection, MeasurementKind.ParallelLine, MeasurementKind.PerpendicularLine, MeasurementKind.CircleCenter, MeasurementKind.TangentLine, MeasurementKind.TangentCircle, MeasurementKind.CombineLine, MeasurementKind.CombineCircle, MeasurementKind.CornerRadius, MeasurementKind.Chamfer, MeasurementKind.Slot };
        Resolve(program.Items.Where(i => geometryKinds.Contains(i.Kind)).ToList());
        Resolve(program.Items.Where(i => MeasurementCatalog.IsDerived(i.Kind) && !geometryKinds.Contains(i.Kind) && i.Kind != MeasurementKind.Calculation).ToList());
        Resolve(program.Items.Where(i => i.Kind == MeasurementKind.Calculation).ToList());

        void Resolve(List<MeasurementItem> pending)
        {
            while (pending.Count > 0)
            {
                var ready = pending.FirstOrDefault(i => References(i).All(id => run.Items.Any(r => r.ItemId == id)));
                if (ready is null)
                {
                    foreach (var missing in pending) { var failed = NewResult(missing, converter.Unit); failed.Message = "引用要素不存在、形成循环或引用顺序无法解析。"; run.Items.Add(failed); }
                    break;
                }
                pending.Remove(ready); var result = NewResult(ready, converter.Unit);
                try { MeasurementCatalog.ValidateMode(ready); Derive(ready, result); ApplyMaterialConditionBonus(program, run, ready, result); Judge(ready, result); }
                catch (Exception e) { result.Value = null; result.Verdict = "未测出"; result.Message = e.Message; }
                run.Items.Add(result);
            }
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
            yield return item.ReferenceA;
            if (item.Kind is MeasurementKind.Distance or MeasurementKind.Angle or MeasurementKind.Midpoint or MeasurementKind.Intersection
                or MeasurementKind.ParallelLine or MeasurementKind.PerpendicularLine or MeasurementKind.TangentLine or MeasurementKind.TangentCircle
                or MeasurementKind.CombineLine or MeasurementKind.CombineCircle
                or MeasurementKind.Parallelism or MeasurementKind.Perpendicularity or MeasurementKind.Concentricity or MeasurementKind.Symmetry
                or MeasurementKind.CornerRadius or MeasurementKind.Chamfer or MeasurementKind.Slot)
                yield return item.ReferenceB;
            if ((item.Kind == MeasurementKind.TangentCircle && item.ValueMode == "reference-radius") ||
                (item.Kind == MeasurementKind.Symmetry && item.ValueMode == "pair-to-datum") ||
                (item.Kind is MeasurementKind.CombineLine or MeasurementKind.CombineCircle && !string.IsNullOrWhiteSpace(item.ReferenceC)))
                yield return item.ReferenceC;
            if (MeasurementCatalog.IsGeometricTolerance(item.Kind) && item.MaterialCondition is "MMC" or "LMC" && !string.IsNullOrWhiteSpace(item.SizeReferenceId))
                yield return item.SizeReferenceId;
        }

        ItemResult Ref(string id)
        {
            var r = run.Items.FirstOrDefault(r => r.ItemId == id);
            if (r is null || r.Verdict == "未测出" || r.Geometry.Count == 0) throw new InvalidOperationException("引用要素未测出或不存在。");
            return r;
        }

        (double X, double Y, double Angle) Frame()
        {
            if (!program.Datum.Enabled) return (0, 0, 0);
            return TransformDatum(program, run, converter) ?? throw new InvalidOperationException("基准要素未测出，不能计算基准方向或坐标。");
        }

        void Derive(MeasurementItem item, ItemResult result)
        {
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
                or MeasurementKind.Parallelism or MeasurementKind.Perpendicularity or MeasurementKind.Concentricity or MeasurementKind.Symmetry
                or MeasurementKind.CornerRadius or MeasurementKind.Chamfer or MeasurementKind.Slot)
                b = Ref(item.ReferenceB);
            ItemResult? c = null;
            if (item.Kind == MeasurementKind.TangentCircle && item.ValueMode == "reference-radius")
                c = run.Items.FirstOrDefault(r => r.ItemId == item.ReferenceC) ?? throw new InvalidOperationException("半径参考测量不存在。");
            else if ((item.Kind == MeasurementKind.Symmetry && item.ValueMode == "pair-to-datum") ||
                     (item.Kind is MeasurementKind.CombineLine or MeasurementKind.CombineCircle && !string.IsNullOrWhiteSpace(item.ReferenceC)))
                c = Ref(item.ReferenceC);

            if (item.Kind == MeasurementKind.CombineLine) { DeriveCombineLine(item, result, a, b!, c, converter); return; }
            if (item.Kind == MeasurementKind.CombineCircle) { DeriveCombineCircle(item, result, a, b!, c, converter); return; }
            if (item.Kind == MeasurementKind.CornerRadius) { DeriveCornerRadius(image, item, result, a, b!, converter, width, height); return; }
            if (item.Kind == MeasurementKind.Chamfer) { DeriveChamfer(image, item, result, a, b!, converter, width, height); return; }
            if (item.Kind == MeasurementKind.Slot) { DeriveSlot(image, item, result, a, b!, converter, width, height); return; }

            if (TryDeriveTangency(item, result, a, b, c, converter)) return;
            if (TryDeriveGeometricTolerance(item, result, a, b, c, Frame, converter)) return;

            var ga = converter.Convert(a.Geometry); var gb = b is null ? null : converter.Convert(b.Geometry);
            switch (item.Kind)
            {
                case MeasurementKind.CircleCenter:
                    if (!MeasurementCatalog.IsCircleKind(a.Kind) && !MeasurementCatalog.IsArcKind(a.Kind)) throw new InvalidOperationException("中心点必须引用圆或圆弧。");
                    result.Geometry = [a.Geometry[0]]; return;
                case MeasurementKind.Midpoint:
                    var pa = Center(ga); var pb = Center(gb!); result.Geometry = converter.ImageFromWorld([new((pa.X + pb.X) / 2, (pa.Y + pb.Y) / 2)]); return;
                case MeasurementKind.Intersection:
                    result.Geometry = [LineIntersection(a.Geometry, b!.Geometry)]; return;
                case MeasurementKind.ParallelLine:
                case MeasurementKind.PerpendicularLine:
                    if (!MeasurementCatalog.IsLineKind(a.Kind) || a.Geometry.Count != 2) throw new InvalidOperationException("辅助线的第一个引用必须为直线。");
                    var through = Center(gb!); var dx = ga[1].X - ga[0].X; var dy = ga[1].Y - ga[0].Y;
                    if (item.Kind == MeasurementKind.PerpendicularLine) (dx, dy) = (-dy, dx);
                    if (Math.Sqrt(dx * dx + dy * dy) < 1e-10) throw new InvalidOperationException("方向线退化。");
                    result.Geometry = converter.ImageFromWorld([new(through.X - dx / 2, through.Y - dy / 2), new(through.X + dx / 2, through.Y + dy / 2)]); return;
                case MeasurementKind.Angle:
                    if (!MeasurementCatalog.IsLineKind(a.Kind) || !MeasurementCatalog.IsLineKind(b!.Kind)) throw new InvalidOperationException("角度测量需要两条直线。");
                    var ux = ga[1].X - ga[0].X; var uy = ga[1].Y - ga[0].Y; var vx = gb![1].X - gb[0].X; var vy = gb[1].Y - gb[0].Y;
                    var norm = Math.Sqrt((ux * ux + uy * uy) * (vx * vx + vy * vy)); if (norm < 1e-12) throw new InvalidOperationException("直线长度不足，不能计算夹角。");
                    var acute = Math.Acos(Math.Clamp(Math.Abs((ux * vx + uy * vy) / norm), 0, 1)) * 180 / Math.PI;
                    result.Value = item.ValueMode == "obtuse" ? 180 - acute : acute; result.Unit = "°"; result.Geometry = [Center(a.Geometry), Center(b.Geometry)]; return;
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
}
