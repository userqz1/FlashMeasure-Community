namespace FlashMeasure.Core;

/// <summary>UI-agnostic 2D point in screen/render coordinates for label layout calculations.</summary>
public readonly record struct LayoutPoint(double X, double Y)
{
    public double DistanceTo(LayoutPoint other) => double.Hypot(X - other.X, Y - other.Y);
    public double DistanceSquaredTo(LayoutPoint other)
    {
        var dx = X - other.X;
        var dy = Y - other.Y;
        return dx * dx + dy * dy;
    }
}

/// <summary>UI-agnostic axis-aligned rectangle in screen/render coordinates.</summary>
public readonly record struct LayoutRect(double X, double Y, double Width, double Height)
{
    public static readonly LayoutRect Empty = new(0, 0, -1, -1);

    public bool IsEmpty => Width < 0 || Height < 0;
    public double Left => X;
    public double Top => Y;
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public LayoutPoint TopLeft => new(X, Y);
    public LayoutPoint Center => new(X + Width * 0.5, Y + Height * 0.5);

    public bool Contains(LayoutPoint p) =>
        !IsEmpty && p.X >= Left && p.X <= Right && p.Y >= Top && p.Y <= Bottom;

    public bool Contains(LayoutRect inner) =>
        !IsEmpty && !inner.IsEmpty &&
        inner.Left >= Left - 1e-6 && inner.Top >= Top - 1e-6 &&
        inner.Right <= Right + 1e-6 && inner.Bottom <= Bottom + 1e-6;

    public bool IntersectsWith(LayoutRect other) => !Intersect(this, other).IsEmpty;

    public LayoutRect Inflated(double dx, double dy) =>
        IsEmpty ? Empty : new(X - dx, Y - dy, Math.Max(0, Width + dx * 2), Math.Max(0, Height + dy * 2));

    public static LayoutRect Intersect(LayoutRect a, LayoutRect b)
    {
        if (a.IsEmpty || b.IsEmpty) return Empty;
        var l = Math.Max(a.Left, b.Left);
        var t = Math.Max(a.Top, b.Top);
        var r = Math.Min(a.Right, b.Right);
        var bot = Math.Min(a.Bottom, b.Bottom);
        return r > l && bot > t ? new(l, t, r - l, bot - t) : Empty;
    }
}

/// <summary>Pre-measured label candidate passed into <see cref="LabelLayoutEngine.LayoutBatch"/>.</summary>
public readonly record struct LabelLayoutItem(
    int Index,
    double Width,
    double Height,
    LayoutPoint PreferredTopLeft,
    LayoutPoint Feature,
    bool IsPinned,
    LayoutPoint PinnedTopLeft,
    bool IsSelected);

/// <summary>Resolved placement returned by <see cref="LabelLayoutEngine.LayoutBatch"/>.</summary>
public readonly record struct LabelLayoutPlacement(int Index, LayoutRect Bounds, bool Moved);

/// <summary>
/// Pure geometry, UI-free callout label layout solver shared by the interactive WPF measurement canvas
/// and offline report renderers. Supports:
/// - Pinned/dragged label reservation;
/// - Zoomed-in off-screen culling;
/// - instrument-style monotonic 4-side peripheral rail placement for dense overview scenes;
/// - 12-direction radial fan placement with feature/circle keepout avoidance for zoomed or clustered views;
/// - Strict viewport clamping and collision-free fallback grid search.
/// </summary>
public static class LabelLayoutEngine
{
    public const double DefaultGap = 5.0;

    public static List<LabelLayoutPlacement> LayoutBatch(
        LayoutRect bounds,
        IReadOnlyList<LabelLayoutItem> items,
        IReadOnlyList<LayoutRect>? geometryFootprints = null,
        IReadOnlyList<LayoutRect>? extraKeepouts = null,
        bool isZoomed = false)
    {
        if (bounds.IsEmpty || bounds.Width <= 12 || bounds.Height <= 12 || items.Count == 0)
            return [];

        var visibleCull = bounds.Inflated(24, 24);
        var visible = new List<LabelLayoutItem>(items.Count);
        double minFx = double.PositiveInfinity, minFy = double.PositiveInfinity;
        double maxFx = double.NegativeInfinity, maxFy = double.NegativeInfinity;

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (isZoomed && !item.IsPinned && !item.IsSelected &&
                (!double.IsFinite(item.Feature.X) || !double.IsFinite(item.Feature.Y) || !visibleCull.Contains(item.Feature)))
            {
                continue;
            }

            if (double.IsFinite(item.Feature.X) && double.IsFinite(item.Feature.Y) && visibleCull.Contains(item.Feature))
            {
                if (item.Feature.X < minFx) minFx = item.Feature.X;
                if (item.Feature.Y < minFy) minFy = item.Feature.Y;
                if (item.Feature.X > maxFx) maxFx = item.Feature.X;
                if (item.Feature.Y > maxFy) maxFy = item.Feature.Y;
            }
            visible.Add(item);
        }

        if (visible.Count == 0) return [];

        var occupied = new List<LayoutRect>(visible.Count);
        var placedMap = new Dictionary<int, LabelLayoutPlacement>(visible.Count);

        // Pass 1: Reserve all user-dragged / custom-offset labels first so auto placement never covers them.
        foreach (var item in visible)
        {
            if (!item.IsPinned) continue;
            var rect = ClampToBounds(item.PinnedTopLeft, item.Width, item.Height, bounds);
            occupied.Add(rect);
            placedMap[item.Index] = new LabelLayoutPlacement(item.Index, rect, Moved: true);
        }

        var autoItems = visible.Where(v => !v.IsPinned).ToList();
        var keepouts = new List<LayoutRect>(autoItems.Count + (extraKeepouts?.Count ?? 0));
        foreach (var m in autoItems)
        {
            if (double.IsFinite(m.Feature.X) && double.IsFinite(m.Feature.Y))
                keepouts.Add(new LayoutRect(m.Feature.X - 12, m.Feature.Y - 12, 24, 24));
        }
        if (extraKeepouts is { Count: > 0 })
            keepouts.AddRange(extraKeepouts);

        if (!isZoomed && geometryFootprints is { Count: > 0 })
        {
            for (var i = 0; i < geometryFootprints.Count; i++)
            {
                var fp = geometryFootprints[i];
                if (fp.IsEmpty || !fp.Inflated(1, 1).IntersectsWith(bounds)) continue;
                if (fp.Left < minFx) minFx = fp.Left;
                if (fp.Top < minFy) minFy = fp.Top;
                if (fp.Right > maxFx) maxFx = fp.Right;
                if (fp.Bottom > maxFy) maxFy = fp.Bottom;
            }
        }

        var hasWorkBox = double.IsFinite(minFx) && double.IsFinite(minFy) && maxFx >= minFx && maxFy >= minFy;
        var rawWorkBox = hasWorkBox
            ? new LayoutRect(minFx - 10, minFy - 10, (maxFx - minFx) + 20, (maxFy - minFy) + 20)
            : new LayoutRect(bounds.Left + bounds.Width * 0.25, bounds.Top + bounds.Height * 0.25, bounds.Width * 0.5, bounds.Height * 0.5);
        var workBox = LayoutRect.Intersect(rawWorkBox, bounds);
        if (workBox.IsEmpty) workBox = rawWorkBox;
        var workCenter = workBox.Center;

        // Only use outer peripheral rails when there is real outer margin around the workpiece envelope.
        var freeTop = workBox.Top - bounds.Top;
        var freeBottom = bounds.Bottom - workBox.Bottom;
        var freeLeft = workBox.Left - bounds.Left;
        var freeRight = bounds.Right - workBox.Right;
        var openSides = (freeTop >= 30 ? 1 : 0) + (freeBottom >= 30 ? 1 : 0) + (freeLeft >= 96 ? 1 : 0) + (freeRight >= 96 ? 1 : 0);

        if (!isZoomed && autoItems.Count >= 2 && openSides >= 2)
        {
            var topSide = new List<LabelLayoutItem>();
            var bottomSide = new List<LabelLayoutItem>();
            var leftSide = new List<LabelLayoutItem>();
            var rightSide = new List<LabelLayoutItem>();

            var halfW = Math.Max(24.0, workBox.Width * 0.5);
            var halfH = Math.Max(24.0, workBox.Height * 0.5);
            foreach (var m in autoItems)
            {
                var nx = (m.Feature.X - workCenter.X) / halfW;
                var ny = (m.Feature.Y - workCenter.Y) / halfH;
                var sideScores = new[]
                {
                    (Side: 0, Score: (freeTop >= 26 ? 0.0 : 4.0) + (ny + 1.0)),     // Top
                    (Side: 1, Score: (freeRight >= 80 ? 0.0 : 4.0) + (1.0 - nx)),   // Right
                    (Side: 2, Score: (freeBottom >= 26 ? 0.0 : 4.0) + (1.0 - ny)),  // Bottom
                    (Side: 3, Score: (freeLeft >= 80 ? 0.0 : 4.0) + (nx + 1.0))     // Left
                };
                switch (sideScores.OrderBy(s => s.Score).First().Side)
                {
                    case 0: topSide.Add(m); break;
                    case 1: rightSide.Add(m); break;
                    case 2: bottomSide.Add(m); break;
                    default: leftSide.Add(m); break;
                }
            }

            topSide.Sort((a, b) => a.Feature.X.CompareTo(b.Feature.X));
            bottomSide.Sort((a, b) => a.Feature.X.CompareTo(b.Feature.X));
            leftSide.Sort((a, b) =>
            {
                var cmp = a.Feature.Y.CompareTo(b.Feature.Y);
                return cmp != 0 ? cmp : a.Feature.X.CompareTo(b.Feature.X);
            });
            rightSide.Sort((a, b) =>
            {
                var cmp = a.Feature.Y.CompareTo(b.Feature.Y);
                return cmp != 0 ? cmp : b.Feature.X.CompareTo(a.Feature.X);
            });

            void PlaceRailGroup(List<LabelLayoutItem> group, int side)
            {
                const double railPad = 12.0;
                foreach (var item in group)
                {
                    var idealTopLeft = side switch
                    {
                        0 => new LayoutPoint(item.Feature.X - item.Width * 0.5, workBox.Top - item.Height - railPad),
                        1 => new LayoutPoint(workBox.Right + railPad, item.Feature.Y - item.Height * 0.5),
                        2 => new LayoutPoint(item.Feature.X - item.Width * 0.5, workBox.Bottom + railPad),
                        _ => new LayoutPoint(workBox.Left - item.Width - railPad, item.Feature.Y - item.Height * 0.5)
                    };
                    var preferred = new LayoutRect(idealTopLeft.X, idealTopLeft.Y, item.Width, item.Height);
                    var rect = PlaceSingle(preferred, bounds, occupied, workBox, side, keepouts);
                    var moved = rect.Center.DistanceTo(item.Feature) > 12.0;
                    occupied.Add(rect);
                    placedMap[item.Index] = new LabelLayoutPlacement(item.Index, rect, moved);
                }
            }

            PlaceRailGroup(topSide, 0);
            PlaceRailGroup(rightSide, 1);
            PlaceRailGroup(bottomSide, 2);
            PlaceRailGroup(leftSide, 3);
        }
        else
        {
            var orderedAuto = autoItems
                .OrderByDescending(m => m.IsSelected)
                .ThenBy(m => m.Feature.Y)
                .ThenBy(m => m.Feature.X)
                .ToList();
            foreach (var m in orderedAuto)
            {
                var preferred = new LayoutRect(m.PreferredTopLeft.X, m.PreferredTopLeft.Y, m.Width, m.Height);
                var rect = PlaceSingle(preferred, bounds, occupied, workBox: null, preferredSide: -1, keepouts: keepouts, featureAnchor: m.Feature);
                var moved = rect.Center.DistanceTo(m.Feature) > 12.0;
                occupied.Add(rect);
                placedMap[m.Index] = new LabelLayoutPlacement(m.Index, rect, moved);
            }
        }

        // Preserve original item order for deterministic rendering and hit-testing.
        var result = new List<LabelLayoutPlacement>(placedMap.Count);
        for (var i = 0; i < items.Count; i++)
            if (placedMap.TryGetValue(items[i].Index, out var pl))
                result.Add(pl);
        return result;
    }

    public static LayoutRect PlaceSingle(
        LayoutRect preferred,
        LayoutRect bounds,
        IReadOnlyList<LayoutRect> occupied,
        LayoutRect? workBox = null,
        int preferredSide = -1,
        IReadOnlyList<LayoutRect>? keepouts = null,
        LayoutPoint? featureAnchor = null,
        double gap = DefaultGap)
    {
        LayoutRect Clamp(LayoutPoint point) => ClampToBounds(point, preferred.Width, preferred.Height, bounds);

        double Overlap(LayoutRect candidate)
        {
            var padded = candidate.Inflated(gap * 0.5, gap * 0.5);
            var area = 0d;
            for (var i = 0; i < occupied.Count; i++)
            {
                var paddedUsed = occupied[i].Inflated(gap * 0.5, gap * 0.5);
                var inter = LayoutRect.Intersect(padded, paddedUsed);
                if (!inter.IsEmpty) area += inter.Width * inter.Height;
            }
            return area;
        }

        double CoverPenalty(LayoutRect candidate)
        {
            var penalty = 0.0;
            if (workBox is { } wb)
            {
                var inter = LayoutRect.Intersect(candidate, wb);
                if (!inter.IsEmpty) penalty += inter.Width * inter.Height * 0.25;
            }
            if (keepouts is { Count: > 0 })
            {
                for (var i = 0; i < keepouts.Count; i++)
                {
                    var inter = LayoutRect.Intersect(candidate, keepouts[i]);
                    if (!inter.IsEmpty) penalty += inter.Width * inter.Height * 0.45;
                }
            }
            return penalty;
        }

        double PlacementCost(LayoutRect candidate)
        {
            var dx = candidate.Left - preferred.Left;
            var dy = candidate.Top - preferred.Top;
            // On peripheral rails, strongly prefer sliding side-by-side along the primary rail before stacking into a 2nd tier
            // so outer labels' leader lines do not cross through inner label boxes.
            var distCost = preferredSide switch
            {
                0 or 2 => dx * dx * 0.002 + dy * dy * 0.045,
                1 or 3 => dx * dx * 0.045 + dy * dy * 0.002,
                _ => (dx * dx + dy * dy) * 0.01
            };
            return CoverPenalty(candidate) + distCost;
        }

        var anchorPt = featureAnchor ?? preferred.Center;
        var best = Clamp(preferred.TopLeft);
        var bestOverlap = Overlap(best);
        var bestCover = CoverPenalty(best);
        var bestScore = PlacementCost(best);
        if (bestOverlap == 0 && bestCover == 0 && bestScore < 4.0) return best;

        var origin = best.TopLeft;
        void Try(LayoutPoint point)
        {
            var candidate = Clamp(point);
            var overlap = Overlap(candidate);
            var cover = CoverPenalty(candidate);
            var score = PlacementCost(candidate);
            if (overlap < bestOverlap - 1e-3 || (Math.Abs(overlap - bestOverlap) <= 1e-3 && score < bestScore))
            {
                best = candidate;
                bestOverlap = overlap;
                bestCover = cover;
                bestScore = score;
            }
        }

        // 1. Primary peripheral rail (or 12-direction radial fan for local/zoomed clusters).
        if (preferredSide is 0 or 2)
        {
            var tierSign = preferredSide == 0 ? -1.0 : 1.0;
            var stepH = preferred.Height + gap;
            var stepW = Math.Max(18.0, preferred.Width * 0.35);
            for (var tier = 0; tier <= 3; tier++)
            {
                var yOut = origin.Y + tierSign * tier * stepH;
                var yIn = origin.Y - tierSign * tier * stepH;
                for (var k = 0; k <= 12; k++)
                {
                    var dx = k * stepW;
                    Try(new LayoutPoint(origin.X + dx, yOut));
                    if (k > 0) Try(new LayoutPoint(origin.X - dx, yOut));
                    if (tier > 0)
                    {
                        Try(new LayoutPoint(origin.X + dx, yIn));
                        if (k > 0) Try(new LayoutPoint(origin.X - dx, yIn));
                    }
                }
            }
        }
        else if (preferredSide is 1 or 3)
        {
            var tierSign = preferredSide == 3 ? -1.0 : 1.0;
            var stepW = preferred.Width + gap;
            var stepH = Math.Max(14.0, preferred.Height + gap);
            for (var tier = 0; tier <= 2; tier++)
            {
                var xOut = origin.X + tierSign * tier * stepW;
                var xIn = origin.X - tierSign * tier * stepW;
                for (var k = 0; k <= 14; k++)
                {
                    var dy = k * stepH;
                    Try(new LayoutPoint(xOut, origin.Y + dy));
                    if (k > 0) Try(new LayoutPoint(xOut, origin.Y - dy));
                    if (tier > 0)
                    {
                        Try(new LayoutPoint(xIn, origin.Y + dy));
                        if (k > 0) Try(new LayoutPoint(xIn, origin.Y - dy));
                    }
                }
            }
        }
        else
        {
            double[] radii = [28, 56, 88, 126, 168];
            const int dirs = 12;
            for (var rIdx = 0; rIdx < radii.Length; rIdx++)
            {
                var rad = radii[rIdx];
                for (var d = 0; d < dirs; d++)
                {
                    var theta = -Math.PI * 0.25 + d * (Math.Tau / dirs);
                    var cx = anchorPt.X + Math.Cos(theta) * (rad + preferred.Width * 0.42);
                    var cy = anchorPt.Y + Math.Sin(theta) * (rad + preferred.Height * 0.48);
                    Try(new LayoutPoint(cx - preferred.Width * 0.5, cy - preferred.Height * 0.5));
                }
            }
        }

        // 2. Directly beside every occupied label box (cardinal tangent slots).
        for (var i = 0; i < occupied.Count; i++)
        {
            var used = occupied[i];
            Try(new LayoutPoint(origin.X, used.Top - preferred.Height - gap));
            Try(new LayoutPoint(origin.X, used.Bottom + gap));
            Try(new LayoutPoint(used.Left - preferred.Width - gap, origin.Y));
            Try(new LayoutPoint(used.Right + gap, origin.Y));
            Try(new LayoutPoint(used.Left, used.Top - preferred.Height - gap));
            Try(new LayoutPoint(used.Left, used.Bottom + gap));
        }

        if (bestOverlap == 0 && bestCover == 0) return best;

        // 3. Clean viewport perimeter rails when local area is saturated.
        var perimStepX = Math.Max(20.0, Math.Min(90.0, (preferred.Width + gap) * 0.5));
        var perimStepY = Math.Max(14.0, preferred.Height + gap);
        for (var x = bounds.Left; x <= bounds.Right - preferred.Width + 0.5; x += perimStepX)
        {
            Try(new LayoutPoint(x, bounds.Top));
            Try(new LayoutPoint(x, bounds.Top + perimStepY));
            Try(new LayoutPoint(x, bounds.Bottom - preferred.Height));
            Try(new LayoutPoint(x, bounds.Bottom - preferred.Height - perimStepY));
        }
        for (var y = bounds.Top; y <= bounds.Bottom - preferred.Height + 0.5; y += perimStepY)
        {
            Try(new LayoutPoint(bounds.Left, y));
            Try(new LayoutPoint(bounds.Right - preferred.Width, y));
        }

        if (bestOverlap == 0) return best;

        // 4. Full viewport grid fallback: guarantees zero overlap whenever any open slot exists anywhere in bounds.
        var stepX = Math.Max(22.0, Math.Min(96.0, (preferred.Width + gap) * 0.5));
        var stepY = Math.Max(14.0, preferred.Height + gap);
        for (var y = bounds.Top; y <= bounds.Bottom - preferred.Height + 0.5; y += stepY)
            for (var x = bounds.Left; x <= bounds.Right - preferred.Width + 0.5; x += stepX)
                Try(new LayoutPoint(x, y));

        return best;
    }

    private static LayoutRect ClampToBounds(LayoutPoint topLeft, double width, double height, LayoutRect bounds) => new(
        Math.Clamp(topLeft.X, bounds.Left, Math.Max(bounds.Left, bounds.Right - width)),
        Math.Clamp(topLeft.Y, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - height)),
        width,
        height);
}
