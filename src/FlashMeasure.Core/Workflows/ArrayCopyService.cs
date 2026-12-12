using System.Text.Json;

namespace FlashMeasure.Core;

/// <summary>
/// Geometry array-copy, polar rotation copy, mirror copy, and ROI scaling service.
/// Automatically resolves and remaps hidden construction helper dependencies so every
/// copied composite measurement remains self-contained and independent.
/// </summary>
public static class ArrayCopyService
{
    private const int MaxLinearInstances = 400;
    private const int MaxPolarCopies = 180;

    /// <summary>
    /// Resolves the requested source item IDs together with any hidden helper dependencies
    /// (<c>!ShowInResults</c>) referenced via ReferenceA/B/C, SizeReferenceId, or ReferenceIds,
    /// preserving original program order so dependencies always precede dependents.
    /// </summary>
    public static List<MeasurementItem> CollectDependencyClosure(
        MeasurementProgram program,
        IReadOnlyList<string> sourceIds)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(sourceIds);

        if (sourceIds.Count == 0 || program.Items.Count == 0)
            return [];

        var byId = new Dictionary<string, MeasurementItem>(StringComparer.Ordinal);
        foreach (var item in program.Items)
        {
            if (!string.IsNullOrWhiteSpace(item.Id))
                byId[item.Id] = item;
        }

        var closure = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<MeasurementItem>();

        foreach (var rawId in sourceIds)
        {
            if (string.IsNullOrWhiteSpace(rawId)) continue;
            if (byId.TryGetValue(rawId, out var item) && closure.Add(item.Id))
                queue.Enqueue(item);
        }

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            EnqueueHiddenHelper(cur.ReferenceA);
            EnqueueHiddenHelper(cur.ReferenceB);
            EnqueueHiddenHelper(cur.ReferenceC);
            EnqueueHiddenHelper(cur.SizeReferenceId);
            if (cur.ReferenceIds is { Count: > 0 })
            {
                foreach (var refId in cur.ReferenceIds)
                    EnqueueHiddenHelper(refId);
            }
            if (cur.Kind == MeasurementKind.Calculation && !string.IsNullOrWhiteSpace(cur.Formula))
            {
                IReadOnlyList<string> refNames;
                try { refNames = FormulaEvaluator.ExtractReferencedNames(cur.Formula); }
                catch { refNames = []; }
                foreach (var refName in refNames)
                {
                    var match = program.Items.FirstOrDefault(p => string.Equals(p.Name, refName, StringComparison.Ordinal))
                             ?? program.Items.FirstOrDefault(p => string.Equals(p.Id, refName, StringComparison.Ordinal));
                    if (match is not null) EnqueueHiddenHelper(match.Id);
                }
            }
        }

        void EnqueueHiddenHelper(string? refId)
        {
            if (string.IsNullOrWhiteSpace(refId)) return;
            if (!byId.TryGetValue(refId, out var helper)) return;
            if (!helper.ShowInResults && closure.Add(helper.Id))
                queue.Enqueue(helper);
        }

        return program.Items.Where(i => closure.Contains(i.Id)).ToList();
    }

    /// <summary>
    /// Rectangular X/Y linear array copy. Skips the (0, 0) original position.
    /// Returns the newly created items without mutating <paramref name="program"/>.
    /// </summary>
    public static List<MeasurementItem> LinearArrayCopy(
        MeasurementProgram program,
        IReadOnlyList<string> sourceIds,
        double stepX,
        double stepY,
        int countX,
        int countY)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(sourceIds);
        if (!double.IsFinite(stepX) || !double.IsFinite(stepY))
            throw new ArgumentException("步距必须为有限数值。");
        if (countX < 1 || countY < 1)
            throw new ArgumentOutOfRangeException(nameof(countX), "X/Y 方向数量须至少为 1。");
        if ((long)countX * countY > MaxLinearInstances)
            throw new ArgumentException($"单次阵列复制不能超过 {MaxLinearInstances} 组。");

        var bundle = CollectDependencyClosure(program, sourceIds);
        if (bundle.Count == 0 || (countX == 1 && countY == 1))
            return [];

        var usedNames = BuildUsedNameSet(program);
        var created = new List<MeasurementItem>(bundle.Count * (countX * countY - 1));
        using var targetCtx = TargetTransformContext.Create(program);

        for (var iy = 0; iy < countY; iy++)
        {
            for (var ix = 0; ix < countX; ix++)
            {
                if (ix == 0 && iy == 0) continue;

                var dx = ix * stepX;
                var dy = iy * stepY;
                var suffix = countY == 1 ? $"X{ix + 1}"
                    : countX == 1 ? $"Y{iy + 1}"
                    : $"R{iy + 1}C{ix + 1}";

                var clones = CloneBundleWithRemappedIds(bundle, suffix, usedNames);
                foreach (var clone in clones)
                    TranslateItem(clone, dx, dy, targetCtx);

                created.AddRange(clones);
            }
        }

        return created;
    }

    /// <summary>
    /// Polar rotational array copy around (<paramref name="centerX"/>, <paramref name="centerY"/>)
    /// by <c>k * stepAngleDeg</c> for <c>k = 1..copies</c>.
    /// Returns the newly created items without mutating <paramref name="program"/>.
    /// </summary>
    public static List<MeasurementItem> PolarRotateCopy(
        MeasurementProgram program,
        IReadOnlyList<string> sourceIds,
        double centerX,
        double centerY,
        double stepAngleDeg,
        int copies)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(sourceIds);
        if (!double.IsFinite(centerX) || !double.IsFinite(centerY) || !double.IsFinite(stepAngleDeg))
            throw new ArgumentException("旋转中心与步进角度必须为有限数值。");
        if (copies < 0 || copies > MaxPolarCopies)
            throw new ArgumentOutOfRangeException(nameof(copies), $"旋转复制份数须在 0～{MaxPolarCopies} 之间。");

        var bundle = CollectDependencyClosure(program, sourceIds);
        if (bundle.Count == 0 || copies == 0)
            return [];

        var usedNames = BuildUsedNameSet(program);
        var created = new List<MeasurementItem>(bundle.Count * copies);
        using var targetCtx = TargetTransformContext.Create(program);

        for (var k = 1; k <= copies; k++)
        {
            var angleDeg = k * stepAngleDeg;
            var clones = CloneBundleWithRemappedIds(bundle, $"P{k}", usedNames);
            foreach (var clone in clones)
                RotateItem(clone, centerX, centerY, angleDeg, targetCtx);

            created.AddRange(clones);
        }

        return created;
    }

    /// <summary>
    /// Mirror copy across vertical axis <c>X = axisCoord</c> (<paramref name="horizontal"/> = true)
    /// or horizontal axis <c>Y = axisCoord</c> (<paramref name="horizontal"/> = false).
    /// Returns the newly created items without mutating <paramref name="program"/>.
    /// </summary>
    public static List<MeasurementItem> MirrorCopy(
        MeasurementProgram program,
        IReadOnlyList<string> sourceIds,
        bool horizontal,
        double axisCoord)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(sourceIds);
        if (!double.IsFinite(axisCoord))
            throw new ArgumentException("镜像轴坐标必须为有限数值。");

        var bundle = CollectDependencyClosure(program, sourceIds);
        if (bundle.Count == 0)
            return [];

        var usedNames = BuildUsedNameSet(program);
        var suffix = horizontal ? "水平镜像" : "垂直镜像";
        var clones = CloneBundleWithRemappedIds(bundle, suffix, usedNames);
        using var targetCtx = TargetTransformContext.Create(program);

        foreach (var clone in clones)
            MirrorItem(clone, horizontal, axisCoord, targetCtx);

        return clones;
    }

    /// <summary>
    /// Enlarges or shrinks an item's detection region width and span length around its center.
    /// </summary>
    public static void ScaleRoi(MeasurementItem item, double factor)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!double.IsFinite(factor) || factor <= 0)
            throw new ArgumentOutOfRangeException(nameof(factor), "缩放倍率必须大于 0。");

        item.Roi ??= new MeasurementRoi();
        var roi = item.Roi;

        var baseSearchWidth = roi.SearchWidth > 0 ? roi.SearchWidth : 15.0;
        roi.SearchWidth = Math.Round(Math.Clamp(baseSearchWidth * factor, 2.0, 200.0), 3);

        if (IsCircleRoiKind(item.Kind))
            return;

        var mx = (roi.X1 + roi.X2) * 0.5;
        var my = (roi.Y1 + roi.Y2) * 0.5;
        var hx = (roi.X2 - roi.X1) * 0.5 * factor;
        var hy = (roi.Y2 - roi.Y1) * 0.5 * factor;

        if (MeasurementCatalog.IsRectDirect(item.Kind))
        {
            var halfW = Math.Max(3.0, Math.Abs(hx));
            var halfH = Math.Max(3.0, Math.Abs(hy));
            roi.X1 = mx - halfW;
            roi.X2 = mx + halfW;
            roi.Y1 = my - halfH;
            roi.Y2 = my + halfH;
        }
        else if (Math.Abs(roi.X2 - roi.X1) > 1e-6 || Math.Abs(roi.Y2 - roi.Y1) > 1e-6)
        {
            var len = Math.Sqrt(hx * hx + hy * hy);
            if (len < 2.0)
            {
                var origDx = roi.X2 - roi.X1;
                var origDy = roi.Y2 - roi.Y1;
                var origLen = Math.Max(1e-6, Math.Sqrt(origDx * origDx + origDy * origDy));
                hx = origDx / origLen * 2.0;
                hy = origDy / origLen * 2.0;
            }
            roi.X1 = mx - hx;
            roi.Y1 = my - hy;
            roi.X2 = mx + hx;
            roi.Y2 = my + hy;
        }
    }

    public static bool IsCircleRoiKind(MeasurementKind kind) =>
        kind is MeasurementKind.Circle
            or MeasurementKind.Arc
            or MeasurementKind.CircularPitch
            or MeasurementKind.PeakCircle;

    private static HashSet<string> BuildUsedNameSet(MeasurementProgram program)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in program.Items)
        {
            if (!string.IsNullOrWhiteSpace(item.Name))
                set.Add(item.Name);
        }
        return set;
    }

    private static List<MeasurementItem> CloneBundleWithRemappedIds(
        IReadOnlyList<MeasurementItem> bundle,
        string suffix,
        HashSet<string> usedNames)
    {
        var idMap = new Dictionary<string, string>(bundle.Count, StringComparer.Ordinal);
        var nameMap = new Dictionary<string, string>(bundle.Count, StringComparer.Ordinal);
        var clones = new List<MeasurementItem>(bundle.Count);

        foreach (var src in bundle)
        {
            var newId = Guid.NewGuid().ToString("N");
            idMap[src.Id] = newId;

            var baseName = string.IsNullOrWhiteSpace(src.Name) ? "测量项目" : src.Name.Trim();
            var newName = AllocateUniqueName($"{baseName}_{suffix}", usedNames);
            nameMap[src.Name] = newName;

            var clone = DeepClone(src);
            clone.Id = newId;
            clone.Name = newName;
            clones.Add(clone);
        }

        foreach (var clone in clones)
        {
            if (!string.IsNullOrEmpty(clone.ReferenceA) && idMap.TryGetValue(clone.ReferenceA, out var mappedA))
                clone.ReferenceA = mappedA;
            if (!string.IsNullOrEmpty(clone.ReferenceB) && idMap.TryGetValue(clone.ReferenceB, out var mappedB))
                clone.ReferenceB = mappedB;
            if (!string.IsNullOrEmpty(clone.ReferenceC) && idMap.TryGetValue(clone.ReferenceC, out var mappedC))
                clone.ReferenceC = mappedC;
            if (!string.IsNullOrEmpty(clone.SizeReferenceId) && idMap.TryGetValue(clone.SizeReferenceId, out var mappedSize))
                clone.SizeReferenceId = mappedSize;

            if (clone.ReferenceIds.Count > 0)
            {
                for (var i = 0; i < clone.ReferenceIds.Count; i++)
                {
                    var oldRef = clone.ReferenceIds[i];
                    if (idMap.TryGetValue(oldRef, out var mappedRef))
                        clone.ReferenceIds[i] = mappedRef;
                }
            }

            if (clone.Kind == MeasurementKind.Calculation && !string.IsNullOrWhiteSpace(clone.Formula))
            {
                clone.Formula = System.Text.RegularExpressions.Regex.Replace(
                    clone.Formula,
                    "([\"“])([^\"”]+)([\"”])",
                    m =>
                    {
                        var rawName = m.Groups[2].Value;
                        return nameMap.TryGetValue(rawName, out var mappedName)
                            ? m.Groups[1].Value + mappedName + m.Groups[3].Value
                            : m.Value;
                    });
            }
        }

        return clones;
    }

    private static string AllocateUniqueName(string candidate, HashSet<string> usedNames)
    {
        if (usedNames.Add(candidate))
            return candidate;

        var idx = 2;
        while (true)
        {
            var next = $"{candidate}_{idx}";
            if (usedNames.Add(next))
                return next;
            idx++;
        }
    }

    private static MeasurementItem DeepClone(MeasurementItem item)
    {
        var json = JsonSerializer.Serialize(item, ProgramStorage.JsonOptions);
        var clone = JsonSerializer.Deserialize<MeasurementItem>(json, ProgramStorage.JsonOptions)!;
        clone.Roi ??= new MeasurementRoi();
        clone.Masks ??= [];
        clone.ReferenceIds ??= [];
        return clone;
    }

    /// <summary>
    /// F-P0-14: Converts Position.TargetX/TargetY between datum-world coordinates and pixel space
    /// so calibrated array translations, rotations, and mirrors never add raw pixel offsets to mm targets.
    /// </summary>
    private sealed class TargetTransformContext : IDisposable
    {
        private readonly MeasurementEngine.WorldConverter? _converter;
        private readonly double _originX;
        private readonly double _originY;
        private readonly double _angleRad;

        private TargetTransformContext(MeasurementEngine.WorldConverter? converter, double originX, double originY, double angleRad)
        {
            _converter = converter;
            _originX = originX;
            _originY = originY;
            _angleRad = angleRad;
        }

        public static TargetTransformContext Create(MeasurementProgram program)
        {
            MeasurementEngine.WorldConverter? conv = null;
            if (program.Calibration is not null && !string.Equals(program.Calibration.Method, "none", StringComparison.OrdinalIgnoreCase))
            {
                try { conv = new MeasurementEngine.WorldConverter(program.Calibration); }
                catch { conv = null; }
            }

            double ox = 0, oy = 0, ang = 0;
            try
            {
                var datum = program.Datum;
                if (datum is { Enabled: true })
                {
                    ImagePoint ToWorld(ImagePoint p) => conv is not null ? conv.Convert([p])[0] : p;
                    if (!string.IsNullOrEmpty(datum.LineItemId))
                    {
                        var lineItem = program.Items.FirstOrDefault(i => i.Id == datum.LineItemId);
                        if (lineItem is not null)
                        {
                            var u0 = ToWorld(new ImagePoint(lineItem.Roi.X1, lineItem.Roi.Y1));
                            var u1 = ToWorld(new ImagePoint(lineItem.Roi.X2, lineItem.Roi.Y2));
                            var len = Math.Sqrt((u1.X - u0.X) * (u1.X - u0.X) + (u1.Y - u0.Y) * (u1.Y - u0.Y));
                            if (double.IsFinite(len) && len > 1e-9)
                            {
                                var wOrig = u0;
                                if (datum.Mode == "two-lines" && !string.IsNullOrEmpty(datum.SecondLineItemId))
                                {
                                    var other = program.Items.FirstOrDefault(i => i.Id == datum.SecondLineItemId);
                                    if (other is not null)
                                    {
                                        var v0 = ToWorld(new ImagePoint(other.Roi.X1, other.Roi.Y1));
                                        var v1 = ToWorld(new ImagePoint(other.Roi.X2, other.Roi.Y2));
                                        var dax = u1.X - u0.X; var day = u1.Y - u0.Y;
                                        var dbx = v1.X - v0.X; var dby = v1.Y - v0.Y;
                                        var denom = dax * dby - day * dbx;
                                        if (Math.Abs(denom) > 1e-12)
                                        {
                                            var t = ((v0.X - u0.X) * dby - (v0.Y - u0.Y) * dbx) / denom;
                                            wOrig = new ImagePoint(u0.X + t * dax, u0.Y + t * day);
                                        }
                                    }
                                }
                                else if (datum.Mode == "line-point" && !string.IsNullOrEmpty(datum.PointItemId))
                                {
                                    var ptItem = program.Items.FirstOrDefault(i => i.Id == datum.PointItemId);
                                    if (ptItem is not null)
                                    {
                                        var pImg = IsCircleRoiKind(ptItem.Kind)
                                            ? new ImagePoint(ptItem.Roi.CenterX, ptItem.Roi.CenterY)
                                            : new ImagePoint((ptItem.Roi.X1 + ptItem.Roi.X2) * 0.5, (ptItem.Roi.Y1 + ptItem.Roi.Y2) * 0.5);
                                        wOrig = ToWorld(pImg);
                                    }
                                }
                                var axisOff = string.Equals(datum.Axis, "y", StringComparison.OrdinalIgnoreCase) ? -Math.PI * 0.5 : 0.0;
                                ox = wOrig.X;
                                oy = wOrig.Y;
                                ang = Math.Atan2(u1.Y - u0.Y, u1.X - u0.X) + axisOff + (datum.ReverseXAxis ? Math.PI : 0.0);
                            }
                        }
                    }
                    else if (datum.Mode is "line" or "two-lines" or "line-point" or "best-fit")
                    {
                        var rad = datum.AngleDegrees * Math.PI / 180.0;
                        var p0 = ToWorld(new ImagePoint(datum.OriginX, datum.OriginY));
                        var p1 = ToWorld(new ImagePoint(datum.OriginX + 100.0 * Math.Cos(rad), datum.OriginY + 100.0 * Math.Sin(rad)));
                        ox = p0.X;
                        oy = p0.Y;
                        ang = Math.Atan2(p1.Y - p0.Y, p1.X - p0.X) + (datum.ReverseXAxis ? Math.PI : 0.0);
                    }
                }
            }
            catch { ox = oy = ang = 0; }

            return new TargetTransformContext(conv, ox, oy, ang);
        }

        public (double TargetX, double TargetY) TransformTarget(double targetX, double targetY, Func<double, double, (double X, double Y)> pixelTransform)
        {
            var cos = Math.Cos(_angleRad);
            var sin = Math.Sin(_angleRad);
            var wX = _originX + targetX * cos - targetY * sin;
            var wY = _originY + targetX * sin + targetY * cos;

            ImagePoint imgPt;
            try
            {
                imgPt = _converter is not null
                    ? _converter.ImageFromWorld([new ImagePoint(wX, wY)])[0]
                    : new ImagePoint(wX, wY);
            }
            catch
            {
                return pixelTransform(targetX, targetY);
            }

            var (nx, ny) = pixelTransform(imgPt.X, imgPt.Y);

            ImagePoint newW;
            try
            {
                newW = _converter is not null
                    ? _converter.Convert([new ImagePoint(nx, ny)])[0]
                    : new ImagePoint(nx, ny);
            }
            catch
            {
                return (nx, ny);
            }

            var dxW = newW.X - _originX;
            var dyW = newW.Y - _originY;
            var newTx = dxW * cos + dyW * sin;
            var newTy = -dxW * sin + dyW * cos;
            return (double.IsFinite(newTx) ? newTx : targetX, double.IsFinite(newTy) ? newTy : targetY);
        }

        /// <summary>
        /// F-P2-14: Mirrors a datum-relative construction angle (PointAngleLine / CircleCross) across the image mirror axis,
        /// compensating for active datum angle 2*alpha (as well as any calibrated Y-flip or anisotropy).
        /// </summary>
        public double MirrorRelativeAngle(double relAngleDeg, bool horizontal, double axisCoord)
        {
            var datumDeg = _angleRad * 180.0 / Math.PI;
            if (_converter is null)
            {
                return horizontal
                    ? NormalizeDegrees(180.0 - 2.0 * datumDeg - relAngleDeg)
                    : NormalizeDegrees(-2.0 * datumDeg - relAngleDeg);
            }

            try
            {
                var worldRad = _angleRad + relAngleDeg * Math.PI / 180.0;
                var baseW = new ImagePoint(_originX, _originY);
                var baseImg = _converter.ImageFromWorld([baseW])[0];
                if (double.IsFinite(baseImg.X) && double.IsFinite(baseImg.Y))
                {
                    var probe = _converter.Convert([new ImagePoint(baseImg.X + 10.0, baseImg.Y), new ImagePoint(baseImg.X, baseImg.Y + 10.0)]);
                    var dx0 = probe[0].X - baseW.X; var dy0 = probe[0].Y - baseW.Y;
                    var dx1 = probe[1].X - baseW.X; var dy1 = probe[1].Y - baseW.Y;
                    var stepW = Math.Max(1e-3, 0.5 * (Math.Sqrt(dx0 * dx0 + dy0 * dy0) + Math.Sqrt(dx1 * dx1 + dy1 * dy1)));
                    var tipW = new ImagePoint(baseW.X + stepW * Math.Cos(worldRad), baseW.Y + stepW * Math.Sin(worldRad));
                    var tipImg = _converter.ImageFromWorld([tipW])[0];
                    double Mx(double x) => horizontal ? 2.0 * axisCoord - x : x;
                    double My(double y) => horizontal ? y : 2.0 * axisCoord - y;
                    var mirW = _converter.Convert([new ImagePoint(Mx(baseImg.X), My(baseImg.Y)), new ImagePoint(Mx(tipImg.X), My(tipImg.Y))]);
                    var newWorldRad = Math.Atan2(mirW[1].Y - mirW[0].Y, mirW[1].X - mirW[0].X);
                    if (double.IsFinite(newWorldRad))
                        return NormalizeDegrees((newWorldRad - _angleRad) * 180.0 / Math.PI);
                }
            }
            catch { }

            return horizontal
                ? NormalizeDegrees(180.0 - 2.0 * datumDeg - relAngleDeg)
                : NormalizeDegrees(-2.0 * datumDeg - relAngleDeg);
        }

        public void Dispose() => _converter?.Dispose();
    }

    private static void TranslateItem(MeasurementItem item, double dx, double dy, TargetTransformContext targetCtx)
    {
        var r = item.Roi;
        r.X1 += dx;
        r.Y1 += dy;
        r.X2 += dx;
        r.Y2 += dy;
        r.CenterX += dx;
        r.CenterY += dy;

        if (item.Masks.Count > 0)
        {
            foreach (var m in item.Masks)
            {
                m.X1 += dx;
                m.Y1 += dy;
                m.X2 += dx;
                m.Y2 += dy;
            }
        }

        if (item.Kind == MeasurementKind.Position || Math.Abs(item.TargetX) > 1e-12 || Math.Abs(item.TargetY) > 1e-12)
        {
            (item.TargetX, item.TargetY) = targetCtx.TransformTarget(item.TargetX, item.TargetY, (px, py) => (px + dx, py + dy));
        }
    }

    private static void RotateItem(MeasurementItem item, double cx, double cy, double angleDeg, TargetTransformContext targetCtx)
    {
        var r = item.Roi;
        var rad = angleDeg * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);

        (double X, double Y) Rot(double x, double y)
        {
            var dx = x - cx;
            var dy = y - cy;
            return (cx + dx * cos - dy * sin, cy + dx * sin + dy * cos);
        }

        if (MeasurementCatalog.IsRectDirect(item.Kind))
        {
            var l = Math.Min(r.X1, r.X2);
            var rr = Math.Max(r.X1, r.X2);
            var t = Math.Min(r.Y1, r.Y2);
            var b = Math.Max(r.Y1, r.Y2);
            var c1 = Rot(l, t);
            var c2 = Rot(rr, t);
            var c3 = Rot(rr, b);
            var c4 = Rot(l, b);
            r.X1 = Math.Min(Math.Min(c1.X, c2.X), Math.Min(c3.X, c4.X));
            r.Y1 = Math.Min(Math.Min(c1.Y, c2.Y), Math.Min(c3.Y, c4.Y));
            r.X2 = Math.Max(Math.Max(c1.X, c2.X), Math.Max(c3.X, c4.X));
            r.Y2 = Math.Max(Math.Max(c1.Y, c2.Y), Math.Max(c3.Y, c4.Y));
        }
        else
        {
            (r.X1, r.Y1) = Rot(r.X1, r.Y1);
            (r.X2, r.Y2) = Rot(r.X2, r.Y2);
        }

        var oldCenterX = r.CenterX;
        var oldCenterY = r.CenterY;
        (r.CenterX, r.CenterY) = Rot(oldCenterX, oldCenterY);

        // Arc angles use mathematical CCW convention: x = cx + r*cos(a), y = cy - r*sin(a).
        // Under screen-clockwise rotation by angleDeg, the arc start/end angle shifts by -angleDeg.
        if (item.Kind is MeasurementKind.Arc or MeasurementKind.CircularPitch)
        {
            var span = r.EndAngleDegrees - r.StartAngleDegrees;
            var sRad = r.StartAngleDegrees * Math.PI / 180.0;
            var radius = Math.Max(1.0, r.Radius);
            var pStart = Rot(oldCenterX + radius * Math.Cos(sRad), oldCenterY - radius * Math.Sin(sRad));
            var newStart = NormalizeDegrees(Math.Atan2(r.CenterY - pStart.Y, pStart.X - r.CenterX) * 180.0 / Math.PI);
            r.StartAngleDegrees = newStart;
            r.EndAngleDegrees = newStart + span;
        }

        if (item.Masks.Count > 0)
        {
            foreach (var m in item.Masks)
            {
                var ml = Math.Min(m.X1, m.X2);
                var mr = Math.Max(m.X1, m.X2);
                var mt = Math.Min(m.Y1, m.Y2);
                var mb = Math.Max(m.Y1, m.Y2);
                var p1 = Rot(ml, mt);
                var p2 = Rot(mr, mt);
                var p3 = Rot(mr, mb);
                var p4 = Rot(ml, mb);
                m.X1 = Math.Min(Math.Min(p1.X, p2.X), Math.Min(p3.X, p4.X));
                m.Y1 = Math.Min(Math.Min(p1.Y, p2.Y), Math.Min(p3.Y, p4.Y));
                m.X2 = Math.Max(Math.Max(p1.X, p2.X), Math.Max(p3.X, p4.X));
                m.Y2 = Math.Max(Math.Max(p1.Y, p2.Y), Math.Max(p3.Y, p4.Y));
            }
        }

        if (item.Kind == MeasurementKind.Position || Math.Abs(item.TargetX) > 1e-12 || Math.Abs(item.TargetY) > 1e-12)
        {
            (item.TargetX, item.TargetY) = targetCtx.TransformTarget(item.TargetX, item.TargetY, Rot);
        }

        if (item.LabelOffsetX is double ox && item.LabelOffsetY is double oy)
        {
            item.LabelOffsetX = ox * cos - oy * sin;
            item.LabelOffsetY = ox * sin + oy * cos;
        }

        if (item.Kind is MeasurementKind.PointAngleLine or MeasurementKind.CircleCross || Math.Abs(item.ConstructionAngleDegrees) > 1e-12)
        {
            item.ConstructionAngleDegrees = NormalizeDegrees(item.ConstructionAngleDegrees + angleDeg);
        }
    }

    private static void MirrorItem(MeasurementItem item, bool horizontal, double axisCoord, TargetTransformContext targetCtx)
    {
        var r = item.Roi;

        double Mx(double x) => horizontal ? 2.0 * axisCoord - x : x;
        double My(double y) => horizontal ? y : 2.0 * axisCoord - y;

        var nx1 = Mx(r.X1);
        var ny1 = My(r.Y1);
        var nx2 = Mx(r.X2);
        var ny2 = My(r.Y2);

        if (MeasurementCatalog.IsRectDirect(item.Kind))
        {
            r.X1 = Math.Min(nx1, nx2);
            r.X2 = Math.Max(nx1, nx2);
            r.Y1 = Math.Min(ny1, ny2);
            r.Y2 = Math.Max(ny1, ny2);
        }
        else if (item.Kind is MeasurementKind.Line or MeasurementKind.PeakLine or MeasurementKind.GaugeLine
            or MeasurementKind.EdgeWidth or MeasurementKind.CenterLine)
        {
            // F-P1-27: Reflection reverses left-hand scan normal N = (-dy, dx). Swapping endpoints restores N' = Mirror(N)
            // so edge polarity (positive/negative), PeakLine inner/outer selection, and GaugeLine offset side remain intact!
            r.X1 = nx2;
            r.Y1 = ny2;
            r.X2 = nx1;
            r.Y2 = ny1;
        }
        else
        {
            r.X1 = nx1;
            r.Y1 = ny1;
            r.X2 = nx2;
            r.Y2 = ny2;
        }

        r.CenterX = Mx(r.CenterX);
        r.CenterY = My(r.CenterY);

        // Reflection reverses arc sweep direction; preserve positive CCW span (End > Start).
        if (item.Kind is MeasurementKind.Arc or MeasurementKind.CircularPitch)
        {
            var span = Math.Abs(r.EndAngleDegrees - r.StartAngleDegrees);
            var newStart = horizontal
                ? NormalizeDegrees(180.0 - r.EndAngleDegrees)
                : NormalizeDegrees(-r.EndAngleDegrees);
            r.StartAngleDegrees = newStart;
            r.EndAngleDegrees = newStart + span;
        }

        // F-P1-27: Flip directional polarity for mirrored ExtremePoint and CircularPitch
        if (item.Kind == MeasurementKind.ExtremePoint)
        {
            var cur = string.IsNullOrEmpty(item.ValueMode) ? "top" : item.ValueMode;
            if (horizontal)
            {
                if (cur == "left") item.ValueMode = "right";
                else if (cur == "right") item.ValueMode = "left";
            }
            else
            {
                if (cur == "top") item.ValueMode = "bottom";
                else if (cur == "bottom") item.ValueMode = "top";
            }
        }
        else if (item.Kind == MeasurementKind.CircularPitch)
        {
            static string FlipPol(string p) => p switch { "positive" => "negative", "negative" => "positive", _ => p };
            item.EdgeTransition = FlipPol(item.EdgeTransition);
            if (!string.IsNullOrEmpty(item.PitchPattern))
                item.PitchPattern = FlipPol(item.PitchPattern);
        }

        if (item.Masks.Count > 0)
        {
            foreach (var m in item.Masks)
            {
                var mx1 = Mx(m.X1);
                var mx2 = Mx(m.X2);
                var my1 = My(m.Y1);
                var my2 = My(m.Y2);
                m.X1 = Math.Min(mx1, mx2);
                m.X2 = Math.Max(mx1, mx2);
                m.Y1 = Math.Min(my1, my2);
                m.Y2 = Math.Max(my1, my2);
            }
        }

        if (item.Kind == MeasurementKind.Position || Math.Abs(item.TargetX) > 1e-12 || Math.Abs(item.TargetY) > 1e-12)
        {
            (item.TargetX, item.TargetY) = targetCtx.TransformTarget(item.TargetX, item.TargetY, (px, py) => (Mx(px), My(py)));
        }

        if (item.LabelOffsetX is double ox)
            item.LabelOffsetX = horizontal ? -ox : ox;
        if (item.LabelOffsetY is double oy)
            item.LabelOffsetY = horizontal ? oy : -oy;

        if (item.Kind is MeasurementKind.PointAngleLine or MeasurementKind.CircleCross || Math.Abs(item.ConstructionAngleDegrees) > 1e-12)
        {
            item.ConstructionAngleDegrees = targetCtx.MirrorRelativeAngle(item.ConstructionAngleDegrees, horizontal, axisCoord);
        }
    }

    private static double NormalizeDegrees(double deg)
    {
        var a = deg % 360.0;
        return a < 0 ? a + 360.0 : a;
    }
}
