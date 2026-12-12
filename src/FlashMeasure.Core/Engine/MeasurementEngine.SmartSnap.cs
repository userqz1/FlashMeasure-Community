using QiVision;
using O = QiVision.QOperatorSet;

namespace FlashMeasure.Core;

public sealed partial class MeasurementEngine
{
    private (string Key, SmartEdgeMap Map)? _smartEdgeCache;

    /// <summary>Extracts subpixel lines, circles and arcs using native QiVision XLD operators for Smart Edge Click &amp; live hover snapping.</summary>
    public Task<SmartEdgeMap> ExtractSmartEdgesAsync(string imagePath)
    {
        var full = Path.GetFullPath(imagePath);
        return Schedule(() => ExtractSmartEdges(full));
    }

    private SmartEdgeMap ExtractSmartEdges(string fullPath)
    {
        var stamp = File.Exists(fullPath) ? File.GetLastWriteTimeUtc(fullPath).Ticks.ToString() : "0";
        var cacheKey = fullPath + "|" + stamp;
        if (_smartEdgeCache is { } cached && cached.Key == cacheKey)
            return cached.Map;

        var lines = new List<SmartSnapLine>();
        var circles = new List<SmartSnapCircle>();
        var arcs = new List<SmartSnapCircle>();
        var rawContours = new List<List<ImagePoint>>();
        int width, height;

        using var image = ReadGrayImage(fullPath);
        O.GetImageSize(image, out var wLong, out var hLong);
        width = checked((int)wLong);
        height = checked((int)hLong);

        O.EdgesSubPix(image, out var rawEdges, "canny", 1.2, 12.0, 28.0);
        if (rawEdges.Count == 0)
        {
            rawEdges.Dispose();
            O.EdgesSubPix(image, out rawEdges, "canny", 1.0, 6.0, 16.0);
        }

        using (rawEdges)
        {
            var count = rawEdges.Count;
            for (var i = 0; i < count; i++)
            {
                using var contour = rawEdges.Get(i);
                O.LengthXld(contour, out var len);
                if (!double.IsFinite(len) || len < 14) continue;

                // 0. Capture lightweight decimated polyline for live template-edge preview & workpiece clustering
                CollectTemplatePreviewContour(contour, width, height, rawContours);

                // 1. Check whole contour as a closed/nearly-closed circle (and robust inlier circle for notched/spoked circles)
                if (!TryAddCircleCandidate(contour, len, width, height, circles))
                    TryAddRobustCircleFromContour(contour, len, width, height, circles);

                // 2. Extract exact straight subpixel runs via Douglas-Peucker corner splitting on QiVision subpixel points
                ExtractStraightRunsFromContour(contour, width, height, lines);

                // 2b. Split closed contours at sharp geometric corners (angle turn > 35 deg) before arc classification
                // so pie-sectors, half-circles, and corner-bounded arcs never collapse when SegmentContoursXld merges
                // wrap-around line/chord groups across sharp vertices on closed loops.
                ExtractCornerSplitPrimitivesFromClosedContour(contour, width, height, lines, circles, arcs);

                // 3. Segment contour into arcs (and additional straight runs) via QiVision SegmentContoursXld
                QContourArray? segments = null;
                try
                {
                    O.SegmentContoursXld(contour, out segments, "lines_circles", 1.8, 2.5);
                }
                catch
                {
                    segments = null;
                }

                if (segments is not null)
                {
                    using (segments)
                    {
                        for (var j = 0; j < segments.Count; j++)
                        {
                            using var seg = segments.Get(j);
                            ClassifySegment(seg, width, height, lines, circles, arcs);
                        }
                    }
                }
                else
                {
                    ClassifySegment(contour, width, height, lines, circles, arcs);
                }
            }
        }

        // 3. Merge fragmented adjacent concentric arcs into full continuous arcs, and fragmented collinear lines into full straight edges
        MergeAdjacentConcentricArcs(arcs);
        MergeCollinearAdjacentLines(lines);

        // 4. Merge concentric arcs (e.g., holes interrupted by keyways, notches, or crosshairs) into full circle candidates
        MergeConcentricArcsIntoCircles(arcs, circles, width, height);

        // 5. Compute exact QiVision caliper polarity & adaptive SearchWidth so thin bars/slits never jump to opposite edge!
        var enrichedLines = EnrichLinePolarityAndSearchWidth(image, lines, width, height);

        // 5. Cluster extracted contours into smart workpiece template candidates for 1-click template snap
        var templateRegions = BuildTemplateRegions(rawContours, width, height);

        var map = new SmartEdgeMap(
            fullPath,
            width,
            height,
            enrichedLines.OrderByDescending(l => l.Length).ToList(),
            circles.OrderBy(c => c.Radius).ToList(),
            arcs.OrderByDescending(a => a.Radius * Math.Abs(a.EndAngleDegrees - a.StartAngleDegrees)).ToList(),
            rawContours,
            templateRegions);

        _smartEdgeCache = (cacheKey, map);
        return map;
    }

    private static List<SmartSnapLine> EnrichLinePolarityAndSearchWidth(QImage image, List<SmartSnapLine> lines, int width, int height)
    {
        if (lines.Count == 0) return lines;
        const int samplesPerLine = 5;
        const double probeOffset = 2.5;
        var sampleRows = new List<long>(lines.Count * samplesPerLine * 2);
        var sampleCols = new List<long>(lines.Count * samplesPerLine * 2);
        var ranges = new (int Start, int Count)[lines.Count];

        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            var len = Math.Sqrt((l.X2 - l.X1) * (l.X2 - l.X1) + (l.Y2 - l.Y1) * (l.Y2 - l.Y1));
            if (len < 1e-6) { ranges[i] = (sampleRows.Count, 0); continue; }
            // QiVision AddMetrologyObjectLineMeasure caliper scan normal: N = (-dy/L, +dx/L)
            var nx = -(l.Y2 - l.Y1) / len;
            var ny = (l.X2 - l.X1) / len;
            var start = sampleRows.Count;
            var cnt = 0;
            for (var s = 0; s < samplesPerLine; s++)
            {
                var t = 0.2 + 0.15 * s;
                var px = l.X1 + (l.X2 - l.X1) * t;
                var py = l.Y1 + (l.Y2 - l.Y1) * t;
                var rMinus = (long)Math.Clamp(Math.Round(py - ny * probeOffset), 0, height - 1);
                var cMinus = (long)Math.Clamp(Math.Round(px - nx * probeOffset), 0, width - 1);
                var rPlus = (long)Math.Clamp(Math.Round(py + ny * probeOffset), 0, height - 1);
                var cPlus = (long)Math.Clamp(Math.Round(px + nx * probeOffset), 0, width - 1);
                sampleRows.Add(rMinus); sampleCols.Add(cMinus);
                sampleRows.Add(rPlus); sampleCols.Add(cPlus);
                cnt++;
            }
            ranges[i] = (start, cnt);
        }

        var polarities = new string[lines.Count];
        Array.Fill(polarities, "all");
        if (sampleRows.Count > 0)
        {
            try
            {
                using var rTuple = Integers(sampleRows.ToArray());
                using var cTuple = Integers(sampleCols.ToArray());
                O.GetGrayval(image, rTuple, cTuple, out var grayVals);
                using (grayVals)
                {
                    if (grayVals.Count == sampleRows.Count)
                    {
                        for (var i = 0; i < lines.Count; i++)
                        {
                            var (start, cnt) = ranges[i];
                            if (cnt == 0) continue;
                            double diffSum = 0;
                            for (var k = 0; k < cnt; k++)
                            {
                                var gMinus = grayVals.GetDouble(start + k * 2);
                                var gPlus = grayVals.GetDouble(start + k * 2 + 1);
                                diffSum += gPlus - gMinus;
                            }
                            var avgDiff = diffSum / cnt;
                            if (avgDiff >= 12.0) polarities[i] = "positive";
                            else if (avgDiff <= -12.0) polarities[i] = "negative";
                        }
                    }
                }
            }
            catch { }
        }

        // Compute adaptive SearchWidth from nearest parallel neighboring edge (keeps search band cleanly inside narrow slits/bars)
        var result = new List<SmartSnapLine>(lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            var a = lines[i];
            var adx = a.X2 - a.X1; var ady = a.Y2 - a.Y1;
            var alen = Math.Max(1e-6, Math.Sqrt(adx * adx + ady * ady));
            var aux = adx / alen; var auy = ady / alen;
            var minParallelGap = double.MaxValue;

            for (var j = 0; j < lines.Count; j++)
            {
                if (i == j) continue;
                var b = lines[j];
                var bdx = b.X2 - b.X1; var bdy = b.Y2 - b.Y1;
                var blen = Math.Max(1e-6, Math.Sqrt(bdx * bdx + bdy * bdy));
                var cos = Math.Abs((adx * bdx + ady * bdy) / (alen * blen));
                if (cos < 0.96) continue; // Not parallel (~16 deg)

                // Check longitudinal overlap along A's direction
                var t1 = (b.X1 - a.X1) * aux + (b.Y1 - a.Y1) * auy;
                var t2 = (b.X2 - a.X1) * aux + (b.Y2 - a.Y1) * auy;
                var lo = Math.Min(t1, t2); var hi = Math.Max(t1, t2);
                if (hi < 0 || lo > alen) continue;

                // F-P2-03(1): Evaluate clearance across start/mid/end of actual longitudinal overlap so narrow slots near endpoints are never missed
                var ovLo = Math.Max(0.0, lo);
                var ovHi = Math.Min(alen, hi);
                var ovMid = 0.5 * (ovLo + ovHi);
                void SampleOverlap(double s)
                {
                    var px = a.X1 + aux * s;
                    var py = a.Y1 + auy * s;
                    var dist = PointToSegmentDistance(px, py, b.X1, b.Y1, b.X2, b.Y2);
                    if (dist > 2.2 && dist < minParallelGap) minParallelGap = dist;
                }
                SampleOverlap(ovLo);
                SampleOverlap(ovMid);
                SampleOverlap(ovHi);
            }

            var sw = minParallelGap < 26.0 ? Math.Clamp(Math.Round(minParallelGap * 0.42, 1), 2.5, 10.0) : 8.0;
            result.Add(a with { Polarity = polarities[i], SuggestedSearchWidth = sw });
        }
        return result;
    }

    /// <summary>
    /// Merges adjacent/overlapping concentric arc fragments split by SegmentContoursXld into single continuous corner-to-corner arcs.
    /// </summary>
    private static void MergeAdjacentConcentricArcs(List<SmartSnapCircle> arcs)
    {
        if (arcs.Count < 2) return;
        bool mergedAny;
        do
        {
            mergedAny = false;
            for (var i = 0; i < arcs.Count; i++)
            {
                var a = arcs[i];
                if (a.IsClosed) continue;
                var tolC = Math.Max(7.0, a.Radius * 0.12);
                var tolR = Math.Max(5.0, a.Radius * 0.09);
                for (var j = i + 1; j < arcs.Count; j++)
                {
                    var b = arcs[j];
                    if (b.IsClosed) continue;
                    if (Math.Abs(a.CenterX - b.CenterX) > tolC ||
                        Math.Abs(a.CenterY - b.CenterY) > tolC ||
                        Math.Abs(a.Radius - b.Radius) > tolR)
                        continue;

                    if (!TryMergeAngleIntervals(a.StartAngleDegrees, a.EndAngleDegrees, b.StartAngleDegrees, b.EndAngleDegrees, 20.0, out var mStart, out var mEnd))
                        continue;

                    var wA = Math.Max(1.0, a.EndAngleDegrees - a.StartAngleDegrees);
                    var wB = Math.Max(1.0, b.EndAngleDegrees - b.StartAngleDegrees);
                    var wTot = wA + wB;
                    var cx = (a.CenterX * wA + b.CenterX * wB) / wTot;
                    var cy = (a.CenterY * wA + b.CenterY * wB) / wTot;
                    var r = (a.Radius * wA + b.Radius * wB) / wTot;
                    var span = Math.Min(360.0, mEnd - mStart);
                    var isClosed = span >= 340.0;
                    var normStart = isClosed ? 0.0 : ((mStart % 360.0) + 360.0) % 360.0;
                    arcs[i] = new SmartSnapCircle(cx, cy, r, isClosed, Math.Round(normStart, 1), Math.Round(isClosed ? 360.0 : normStart + Math.Min(359.5, span), 1));
                    arcs.RemoveAt(j);
                    mergedAny = true;
                    break;
                }
                if (mergedAny) break;
            }
        } while (mergedAny);
    }

    internal static bool TryMergeAngleIntervals(double s1, double e1, double s2, double e2, double maxGapDeg, out double outStart, out double outEnd)
    {
        outStart = outEnd = 0;
        var span1 = Math.Max(0, e1 - s1);
        var span2 = Math.Max(0, e2 - s2);
        if (span1 <= 0 || span2 <= 0) return false;
        // Shift interval 2 by -360, 0, +360 to test wraparound adjacency.
        // F-P2-03(3): When gap <= maxGapDeg and hi - lo > 360, the two arcs overlap on BOTH ends and form a full 360-deg closed circle!
        foreach (var shift in new[] { 0.0, 360.0, -360.0 })
        {
            var a2 = s2 + shift;
            var b2 = e2 + shift;
            var lo = Math.Min(s1, a2);
            var hi = Math.Max(e1, b2);
            var gap = Math.Max(a2 - e1, s1 - b2);
            if (gap <= maxGapDeg)
            {
                outStart = lo;
                outEnd = Math.Min(hi, lo + 360.0);
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Merges adjacent/overlapping collinear straight fragments along the same continuous edge without bridging across real notches/gaps.
    /// Evaluates join-seam lateral alignment and merged-chord deviation symmetrically (longest anchors first) so long straight edges
    /// with slight optical bow never fail to reunite due to far-endpoint lever-arm amplification.
    /// </summary>
    private static void MergeCollinearAdjacentLines(List<SmartSnapLine> lines)
    {
        if (lines.Count < 2) return;
        lines.Sort((x, y) => y.Length.CompareTo(x.Length));
        bool mergedAny;
        do
        {
            mergedAny = false;
            for (var i = 0; i < lines.Count; i++)
            {
                var a = lines[i];
                var adx = a.X2 - a.X1; var ady = a.Y2 - a.Y1;
                var aLen = Math.Sqrt(adx * adx + ady * ady);
                if (aLen < 1e-6) continue;
                var ux = adx / aLen; var uy = ady / aLen;
                var nx = -uy; var ny = ux;

                for (var j = i + 1; j < lines.Count; j++)
                {
                    var b = lines[j];
                    var bdx = b.X2 - b.X1; var bdy = b.Y2 - b.Y1;
                    var bLen = Math.Sqrt(bdx * bdx + bdy * bdy);
                    if (bLen < 1e-6) continue;
                    var dot = Math.Abs((adx * bdx + ady * bdy) / (aLen * bLen));
                    var minLen = Math.Min(aLen, bLen);
                    var minCos = minLen >= 80.0 ? 0.9990 : 0.9978; // <= ~2.5 deg for long edges, <= ~3.8 deg for short fragments
                    if (dot < minCos) continue;

                    // Longitudinal overlap / gap along anchor A's axis
                    var tB1 = (b.X1 - a.X1) * ux + (b.Y1 - a.Y1) * uy;
                    var tB2 = (b.X2 - a.X1) * ux + (b.Y2 - a.Y1) * uy;
                    var bMin = Math.Min(tB1, tB2);
                    var bMax = Math.Max(tB1, tB2);
                    var gap = Math.Max(bMin - aLen, -bMax);
                    if (gap > 8.0) continue; // Preserve genuine notches / crosshair slots (> 8 px)

                    var dB1 = Math.Abs((b.X1 - a.X1) * nx + (b.Y1 - a.Y1) * ny);
                    var dB2 = Math.Abs((b.X2 - a.X1) * nx + (b.Y2 - a.Y1) * ny);

                    // Case 1: B is completely subsumed inside A (duplicate fragment from dual extraction)
                    if (bMin >= -3.0 && bMax <= aLen + 3.0)
                    {
                        if (dB1 <= 2.4 && dB2 <= 2.4)
                        {
                            lines.RemoveAt(j);
                            mergedAny = true;
                            break;
                        }
                        continue;
                    }

                    // Case 2: Overlapping segments — check lateral alignment of overlap region
                    if (gap < 0)
                    {
                        if (dB1 > 2.4 || dB2 > 2.4) continue;
                    }
                    else
                    {
                        // Case 3: Adjacent segments meeting across a small gap (0..14 px) — check join-seam step symmetrically
                        var bnx = -bdy / bLen; var bny = bdx / bLen;
                        var aEnd = bMin >= aLen ? new ImagePoint(a.X2, a.Y2) : new ImagePoint(a.X1, a.Y1);
                        var bEnd = (Math.Abs(tB1 - (bMin >= aLen ? aLen : 0.0)) <= Math.Abs(tB2 - (bMin >= aLen ? aLen : 0.0)))
                            ? new ImagePoint(b.X1, b.Y1) : new ImagePoint(b.X2, b.Y2);
                        var seamStepA = Math.Abs((bEnd.X - aEnd.X) * nx + (bEnd.Y - aEnd.Y) * ny);
                        var seamStepB = Math.Abs((aEnd.X - bEnd.X) * bnx + (aEnd.Y - bEnd.Y) * bny);
                        if (seamStepA > 2.0 || seamStepB > 2.0) continue;
                    }

                    // Recompute length-weighted merged axis & extreme endpoints
                    var sign = (adx * bdx + ady * bdy) >= 0 ? 1.0 : -1.0;
                    var mvx = ux * aLen + (bdx / bLen) * sign * bLen;
                    var mvy = uy * aLen + (bdy / bLen) * sign * bLen;
                    var mNorm = Math.Max(1e-6, Math.Sqrt(mvx * mvx + mvy * mvy));
                    var mux = mvx / mNorm; var muy = mvy / mNorm;
                    var mnx = -muy; var mny = mux;
                    var mx = ((a.X1 + a.X2) * 0.5 * aLen + (b.X1 + b.X2) * 0.5 * bLen) / (aLen + bLen);
                    var my = ((a.Y1 + a.Y2) * 0.5 * aLen + (b.Y1 + b.Y2) * 0.5 * bLen) / (aLen + bLen);

                    var ptsT = new[]
                    {
                        (a.X1 - mx) * mux + (a.Y1 - my) * muy,
                        (a.X2 - mx) * mux + (a.Y2 - my) * muy,
                        (b.X1 - mx) * mux + (b.Y1 - my) * muy,
                        (b.X2 - mx) * mux + (b.Y2 - my) * muy
                    };
                    var minT = ptsT.Min();
                    var maxT = ptsT.Max();
                    var mergedLen = maxT - minT;

                    // Verify all 4 endpoints sit tightly on the merged straight axis (allowing mild <=0.4% lens bow on very long edges)
                    var maxEndDev = Math.Max(
                        Math.Max(Math.Abs((a.X1 - mx) * mnx + (a.Y1 - my) * mny), Math.Abs((a.X2 - mx) * mnx + (a.Y2 - my) * mny)),
                        Math.Max(Math.Abs((b.X1 - mx) * mnx + (b.Y1 - my) * mny), Math.Abs((b.X2 - mx) * mnx + (b.Y2 - my) * mny)));
                    if (maxEndDev > Math.Max(2.2, mergedLen * 0.004)) continue;

                    var nx1 = mx + minT * mux; var ny1 = my + minT * muy;
                    var nx2 = mx + maxT * mux; var ny2 = my + maxT * muy;
                    lines[i] = new SmartSnapLine(nx1, ny1, nx2, ny2, mergedLen);
                    lines.RemoveAt(j);
                    mergedAny = true;
                    break;
                }
                if (mergedAny)
                {
                    lines.Sort((x, y) => y.Length.CompareTo(x.Length));
                    break;
                }
            }
        } while (mergedAny);
    }

    private static void MergeConcentricArcsIntoCircles(List<SmartSnapCircle> arcs, List<SmartSnapCircle> circles, int width, int height)
    {
        if (arcs.Count == 0) return;
        var used = new bool[arcs.Count];
        for (var i = 0; i < arcs.Count; i++)
        {
            if (used[i]) continue;
            var seed = arcs[i];
            if (seed.Radius < 5 || seed.Radius > Math.Min(width, height) * 0.48) continue;
            var group = new List<SmartSnapCircle> { seed };
            used[i] = true;
            var tolCenter = Math.Max(8.0, seed.Radius * 0.14);
            var tolRadius = Math.Max(6.0, seed.Radius * 0.11);
            for (var j = i + 1; j < arcs.Count; j++)
            {
                if (used[j]) continue;
                var cand = arcs[j];
                if (Math.Abs(cand.CenterX - seed.CenterX) <= tolCenter &&
                    Math.Abs(cand.CenterY - seed.CenterY) <= tolCenter &&
                    Math.Abs(cand.Radius - seed.Radius) <= tolRadius)
                {
                    group.Add(cand);
                    used[j] = true;
                }
            }
            var bins = new HashSet<int>();
            double sumW = 0, sumX = 0, sumY = 0, sumR = 0;
            foreach (var a in group)
            {
                var span = Math.Max(1.0, a.EndAngleDegrees - a.StartAngleDegrees);
                sumW += span; sumX += a.CenterX * span; sumY += a.CenterY * span; sumR += a.Radius * span;
                var steps = Math.Max(2, (int)Math.Ceiling(span / 10.0));
                for (var s = 0; s <= steps; s++)
                {
                    var deg = (a.StartAngleDegrees + span * s / steps) % 360.0;
                    if (deg < 0) deg += 360.0;
                    bins.Add(Math.Min(23, (int)(deg / 15.0)));
                }
            }
            if (bins.Count < 11 || sumW < 150) continue; // Require ~165°+ cumulative circular coverage
            var cx = sumX / sumW; var cy = sumY / sumW; var r = sumR / sumW;
            if (cx - r < 2 || cy - r < 2 || cx + r >= width - 2 || cy + r >= height - 2) continue;
            if (!circles.Any(ex => Math.Abs(ex.CenterX - cx) < 5 && Math.Abs(ex.CenterY - cy) < 5 && Math.Abs(ex.Radius - r) < 5))
                circles.Add(new SmartSnapCircle(cx, cy, r, true, 0, 360));
        }
    }

    private static void ExtractCornerSplitPrimitivesFromClosedContour(
        QContour contour, int width, int height,
        List<SmartSnapLine> lines, List<SmartSnapCircle> circles, List<SmartSnapCircle> arcs)
    {
        O.GetContourXld(contour, out var rows, out var cols);
        using (rows) using (cols)
        {
            var n = rows.Count;
            if (n < 24) return;
            var rawPts = new ImagePoint[n];
            for (var i = 0; i < n; i++) rawPts[i] = new ImagePoint(cols.GetDouble(i), rows.GetDouble(i));
            if (Distance(rawPts[0], rawPts[n - 1]) >= 4.0) return;

            var ringLen = Distance(rawPts[0], rawPts[n - 1]) < 0.5 ? n - 1 : n;
            if (ringLen < 24) return;
            var step = Math.Clamp(ringLen / 40, 4, 10);
            var cosVals = new double[ringLen];
            for (var i = 0; i < ringLen; i++)
            {
                var prev = rawPts[(i - step + ringLen) % ringLen];
                var curr = rawPts[i];
                var next = rawPts[(i + step) % ringLen];
                var v1x = curr.X - prev.X; var v1y = curr.Y - prev.Y;
                var v2x = next.X - curr.X; var v2y = next.Y - curr.Y;
                var n1 = Math.Sqrt(v1x * v1x + v1y * v1y);
                var n2 = Math.Sqrt(v2x * v2x + v2y * v2y);
                cosVals[i] = (n1 < 1.0 || n2 < 1.0) ? 1.0 : (v1x * v2x + v1y * v2y) / (n1 * n2);
            }

            // Detect local turning-angle maxima (cos < 0.82 => > 35 deg sharp corner)
            var corners = new List<int>();
            for (var i = 0; i < ringLen; i++)
            {
                if (cosVals[i] >= 0.82) continue;
                var isLocalMin = true;
                for (var d = -step; d <= step; d++)
                {
                    if (d != 0 && cosVals[(i + d + ringLen) % ringLen] < cosVals[i])
                    {
                        isLocalMin = false;
                        break;
                    }
                }
                if (!isLocalMin) continue;
                if (corners.Count > 0 && i - corners[^1] <= step)
                {
                    if (cosVals[i] < cosVals[corners[^1]]) corners[^1] = i;
                }
                else
                {
                    corners.Add(i);
                }
            }
            if (corners.Count >= 2 && (corners[0] + ringLen - corners[^1]) <= step)
            {
                if (cosVals[corners[^1]] < cosVals[corners[0]]) corners[0] = corners[^1];
                corners.RemoveAt(corners.Count - 1);
            }
            if (corners.Count < 2) return;

            for (var s = 0; s < corners.Count; s++)
            {
                var a = corners[s];
                var b = corners[(s + 1) % corners.Count];
                var spanPts = (b - a + ringLen) % ringLen;
                if (spanPts < 12) continue;
                var subR = new double[spanPts + 1];
                var subC = new double[spanPts + 1];
                for (var k = 0; k <= spanPts; k++)
                {
                    var pt = rawPts[(a + k) % ringLen];
                    subR[k] = pt.Y;
                    subC[k] = pt.X;
                }
                using var rT = Numbers(subR);
                using var cT = Numbers(subC);
                O.GenContourPolygonXld(out var subContour, rT, cT);
                using (subContour)
                    ClassifySegment(subContour, width, height, lines, circles, arcs);
            }
        }
    }

    private static void ExtractStraightRunsFromContour(QContour contour, int width, int height, List<SmartSnapLine> lines)
    {
        O.GetContourXld(contour, out var rows, out var cols);
        using (rows) using (cols)
        {
            var n = rows.Count;
            if (n < 10) return;
            var rawPts = new ImagePoint[n];
            for (var i = 0; i < n; i++) rawPts[i] = new ImagePoint(cols.GetDouble(i), rows.GetDouble(i));

            // For closed contours, rotate index 0 to the sharpest true corner so arbitrary Canny trace starts
            // NEVER slice a continuous straight edge in half!
            var closed = Distance(rawPts[0], rawPts[n - 1]) < 4.0;
            ImagePoint[] pts;
            var splitIndices = new List<int> { 0 };
            if (closed && n >= 20)
            {
                var ringLen = Distance(rawPts[0], rawPts[n - 1]) < 0.5 ? n - 1 : n;
                var cornerStep = Math.Clamp(ringLen / 40, 4, 10);
                var bestCorner = 0;
                var minCos = 2.0;
                for (var i = 0; i < ringLen; i++)
                {
                    var prev = rawPts[(i - cornerStep + ringLen) % ringLen];
                    var curr = rawPts[i];
                    var next = rawPts[(i + cornerStep) % ringLen];
                    var v1x = curr.X - prev.X; var v1y = curr.Y - prev.Y;
                    var v2x = next.X - curr.X; var v2y = next.Y - curr.Y;
                    var n1 = Math.Sqrt(v1x * v1x + v1y * v1y);
                    var n2 = Math.Sqrt(v2x * v2x + v2y * v2y);
                    if (n1 < 1.0 || n2 < 1.0) continue;
                    var cos = (v1x * v2x + v1y * v2y) / (n1 * n2);
                    if (cos < minCos) { minCos = cos; bestCorner = i; }
                }
                pts = new ImagePoint[ringLen + 1];
                for (var i = 0; i < ringLen; i++) pts[i] = rawPts[(bestCorner + i) % ringLen];
                pts[ringLen] = pts[0];

                var farIdx = 1;
                var farDist = -1.0;
                for (var i = 1; i < ringLen; i++)
                {
                    var d = Distance(pts[0], pts[i]);
                    if (d > farDist) { farDist = d; farIdx = i; }
                }
                RdpSplit(pts, 0, farIdx, 1.8, splitIndices);
                splitIndices.Add(farIdx);
                RdpSplit(pts, farIdx, ringLen, 1.8, splitIndices);
                splitIndices.Add(ringLen);
            }
            else
            {
                pts = rawPts;
                RdpSplit(pts, 0, n - 1, 1.8, splitIndices);
                splitIndices.Add(n - 1);
            }

            var lastPtIdx = pts.Length - 1;
            for (var s = 0; s < splitIndices.Count - 1; s++)
            {
                var i0 = splitIndices[s];
                var i1 = splitIndices[s + 1];
                var count = i1 - i0 + 1;
                if (count < 10) continue;
                var chord = Distance(pts[i0], pts[i1]);
                if (chord < 16) continue;

                // Seed PCA on trimmed interior to avoid rounded-corner fillet pull, then expand endpoints back to true corner/tangent!
                var trim = count >= 24 ? Math.Min(5, count / 10) : 0;
                var s0 = i0 + trim;
                var s1 = i1 - trim;
                if (s1 - s0 + 1 < 8) { s0 = i0; s1 = i1; }

                if (!TryFitStraightPca(pts, s0, s1, out var mx, out var my, out var ux, out var uy, out var minT, out var maxT, out var rms, out var maxDev))
                    continue;
                var seedLen = maxT - minT;
                if (seedLen < 12 || rms > 1.05 || maxDev > 2.4) continue;
                if (HasCircularBow(pts, s0, s1, mx, my, -uy, ux, seedLen)) continue;

                // Non-destructive expansion back toward true sharp corners / fillet tangent points
                var nx = -uy; var ny = ux;
                var e0 = s0;
                var minExpand = Math.Max(0, i0 - 3);
                while (e0 > minExpand)
                {
                    var cand = pts[e0 - 1];
                    var d = Math.Abs((cand.X - mx) * nx + (cand.Y - my) * ny);
                    if (d > 0.85) break;
                    e0--;
                }
                var e1 = s1;
                var maxExpand = Math.Min(lastPtIdx, i1 + 3);
                while (e1 < maxExpand)
                {
                    var cand = pts[e1 + 1];
                    var d = Math.Abs((cand.X - mx) * nx + (cand.Y - my) * ny);
                    if (d > 0.85) break;
                    e1++;
                }

                if (!TryFitStraightPca(pts, e0, e1, out mx, out my, out ux, out uy, out minT, out maxT, out rms, out maxDev))
                    continue;
                var len = maxT - minT;
                if (len < 18 || rms > 1.15 || maxDev > 2.6) continue;
                if (HasCircularBow(pts, e0, e1, mx, my, -uy, ux, len)) continue;

                var x1 = mx + minT * ux; var y1 = my + minT * uy;
                var x2 = mx + maxT * ux; var y2 = my + maxT * uy;
                if (x1 < 5 || y1 < 5 || x1 >= width - 5 || y1 >= height - 5 ||
                    x2 < 5 || y2 < 5 || x2 >= width - 5 || y2 >= height - 5) continue;

                // Avoid adding near-duplicate overlapping line segments
                var midX = (x1 + x2) / 2; var midY = (y1 + y2) / 2;
                if (!lines.Any(l => Math.Abs(l.Length - len) < 12 && PointToSegmentDistance(midX, midY, l.X1, l.Y1, l.X2, l.Y2) < 3.0))
                    lines.Add(new SmartSnapLine(x1, y1, x2, y2, len));
            }
        }
    }

    private static bool TryFitStraightPca(
        ImagePoint[] pts, int s0, int s1,
        out double mx, out double my, out double ux, out double uy,
        out double minT, out double maxT, out double rms, out double maxDev)
    {
        mx = my = ux = uy = minT = maxT = rms = maxDev = 0;
        var m = s1 - s0 + 1;
        if (m < 4) return false;
        for (var k = s0; k <= s1; k++) { mx += pts[k].X; my += pts[k].Y; }
        mx /= m; my /= m;
        double sxx = 0, syy = 0, sxy = 0;
        for (var k = s0; k <= s1; k++)
        {
            var dx = pts[k].X - mx; var dy = pts[k].Y - my;
            sxx += dx * dx; syy += dy * dy; sxy += dx * dy;
        }
        var angle = 0.5 * Math.Atan2(2 * sxy, sxx - syy);
        ux = Math.Cos(angle); uy = Math.Sin(angle);
        var nx = -uy; var ny = ux;
        minT = double.MaxValue; maxT = double.MinValue;
        double sumSq = 0;
        for (var k = s0; k <= s1; k++)
        {
            var dx = pts[k].X - mx; var dy = pts[k].Y - my;
            var t = dx * ux + dy * uy;
            var d = Math.Abs(dx * nx + dy * ny);
            if (t < minT) minT = t;
            if (t > maxT) maxT = t;
            sumSq += d * d;
            if (d > maxDev) maxDev = d;
        }
        rms = Math.Sqrt(sumSq / m);
        return double.IsFinite(rms) && maxT > minT;
    }

    /// <summary>
    /// Detects systematic parabolic bow (circular arc sagitta) along a contour run so curved circle/arc
    /// segments are never misclassified as straight line chords, while keeping long straight edges with
    /// tiny optical distortion intact.
    /// </summary>
    private static bool HasCircularBow(ImagePoint[] pts, int s0, int s1, double mx, double my, double nx, double ny, double len)
    {
        var m = s1 - s0 + 1;
        if (m < 10 || len < 14) return false;
        var q = Math.Max(2, m / 4);
        double endSum = 0, midSum = 0;
        var endCnt = 0;
        var midCnt = 0;
        for (var k = s0; k < s0 + q; k++) { endSum += (pts[k].X - mx) * nx + (pts[k].Y - my) * ny; endCnt++; }
        for (var k = s1 - q + 1; k <= s1; k++) { endSum += (pts[k].X - mx) * nx + (pts[k].Y - my) * ny; endCnt++; }
        for (var k = s0 + q; k <= s1 - q; k++) { midSum += (pts[k].X - mx) * nx + (pts[k].Y - my) * ny; midCnt++; }
        if (endCnt == 0 || midCnt == 0) return false;
        var bow = Math.Abs(midSum / midCnt - endSum / endCnt);
        return bow > Math.Max(0.42, len * 0.012);
    }

    private static void RdpSplit(ImagePoint[] pts, int first, int last, double epsilon, List<int> result)
    {
        if (last - first < 4) return;
        var a = pts[first]; var b = pts[last];
        var maxDist = -1.0;
        var bestIdx = -1;
        for (var i = first + 1; i < last; i++)
        {
            var d = PointToSegmentDistance(pts[i].X, pts[i].Y, a.X, a.Y, b.X, b.Y);
            if (d > maxDist) { maxDist = d; bestIdx = i; }
        }
        if (maxDist > epsilon && bestIdx > first && bestIdx < last)
        {
            RdpSplit(pts, first, bestIdx, epsilon, result);
            result.Add(bestIdx);
            RdpSplit(pts, bestIdx, last, epsilon, result);
        }
    }

    private static bool TryAddCircleCandidate(QContour contour, double length, int width, int height, List<SmartSnapCircle> circles)
    {
        if (length < 24) return false;
        O.GetContourXld(contour, out var rows, out var cols);
        using (rows) using (cols)
        {
            if (rows.Count < 16) return false;
            try
            {
                O.FitCircleContourXld(contour, "algebraic", out var cr, out var cc, out var rad, out _, out _);
                if (!double.IsFinite(cr) || !double.IsFinite(cc) || !double.IsFinite(rad)) return false;
                if (rad < 4 || rad > Math.Min(width, height) * 0.48) return false;
                if (cc - rad < 2 || cr - rad < 2 || cc + rad >= width - 2 || cr + rad >= height - 2) return false;

                double sumSq = 0;
                double maxErr = 0;
                var bins = new HashSet<int>();
                for (var k = 0; k < rows.Count; k++)
                {
                    var dx = cols.GetDouble(k) - cc;
                    var dy = rows.GetDouble(k) - cr;
                    var err = Math.Abs(Math.Sqrt(dx * dx + dy * dy) - rad);
                    sumSq += err * err;
                    if (err > maxErr) maxErr = err;
                    var ang = Math.Atan2(-dy, dx);
                    if (ang < 0) ang += Math.Tau;
                    bins.Add(Math.Min(23, (int)(ang / Math.Tau * 24)));
                }
                var rms = Math.Sqrt(sumSq / rows.Count);
                if (bins.Count < 17 || rms > Math.Max(1.6, rad * 0.025) || maxErr > Math.Max(4.0, rad * 0.08))
                    return false;

                if (!circles.Any(existing => Math.Abs(existing.CenterX - cc) < 4 && Math.Abs(existing.CenterY - cr) < 4 && Math.Abs(existing.Radius - rad) < 4))
                    circles.Add(new SmartSnapCircle(cc, cr, rad, true, 0, 360));
                return true;
            }
            catch { return false; }
        }
    }

    /// <summary>
    /// Detects circles interrupted by protruding spokes, keyways, tabs, or notches inside a single closed contour
    /// via deterministic 3-point RANSAC + geometric inlier refinement, while rejecting rectangles, slots, and semicircles.
    /// </summary>
    private static void TryAddRobustCircleFromContour(QContour contour, double length, int width, int height, List<SmartSnapCircle> circles)
    {
        if (length < 80) return;
        O.GetContourXld(contour, out var rows, out var cols);
        using (rows) using (cols)
        {
            var n = rows.Count;
            if (n < 48) return;

            var pts = new ImagePoint[n];
            for (var i = 0; i < n; i++)
                pts[i] = new ImagePoint(cols.GetDouble(i), rows.GetDouble(i));

            // Require a closed or nearly-closed contour
            if (Distance(pts[0], pts[n - 1]) > 8.0) return;

            var maxRad = Math.Min(width, height) * 0.45;
            // Deterministic sub-sample of ~48 contour points for fast 3-point circle hypotheses
            var sampleCount = Math.Min(48, n);
            var sample = new ImagePoint[sampleCount];
            for (var i = 0; i < sampleCount; i++)
                sample[i] = pts[(int)((long)i * n / sampleCount)];

            // Deterministic stride-based evaluation (checks ~240 well-separated triples in <0.3 ms)
            double bestCx = 0, bestCy = 0, bestR = 0;
            var bestScore = 0;
            var step1 = Math.Max(1, sampleCount / 16);
            var step2 = Math.Max(2, sampleCount / 8);
            var step3 = Math.Max(3, sampleCount / 5);

            for (var a = 0; a < sampleCount; a += step1)
            {
                for (var o1 = 3; o1 <= sampleCount / 2; o1 += step2)
                {
                    var b = (a + o1) % sampleCount;
                    for (var o2 = o1 + 3; o2 < sampleCount - 2; o2 += step3)
                    {
                        var c = (a + o2) % sampleCount;
                        if (!TrySnapCircumcircle(sample[a], sample[b], sample[c], out var cx, out var cy, out var r))
                            continue;
                        if (r < 8 || r > maxRad) continue;
                        if (cx - r < 2 || cy - r < 2 || cx + r >= width - 2 || cy + r >= height - 2) continue;

                        var tol = Math.Max(1.6, Math.Min(3.2, r * 0.03));
                        var hits = 0;
                        var quadMask = 0;
                        for (var k = 0; k < sampleCount; k++)
                        {
                            var dx = sample[k].X - cx;
                            var dy = sample[k].Y - cy;
                            if (Math.Abs(Math.Sqrt(dx * dx + dy * dy) - r) <= tol)
                            {
                                hits++;
                                quadMask |= 1 << ((dx >= 0 ? 1 : 0) | (dy >= 0 ? 2 : 0));
                            }
                        }
                        // Require >= 3 quadrants (excludes D-shapes / semicircles) and strong sample consensus
                        var qCount = ((quadMask & 1) != 0 ? 1 : 0) + ((quadMask & 2) != 0 ? 1 : 0) +
                                     ((quadMask & 4) != 0 ? 1 : 0) + ((quadMask & 8) != 0 ? 1 : 0);
                        if (qCount < 3 || hits < Math.Max(16, (int)(sampleCount * 0.35))) continue;
                        if (hits > bestScore)
                        {
                            bestScore = hits;
                            bestCx = cx; bestCy = cy; bestR = r;
                        }
                    }
                }
            }

            if (bestScore == 0) return;

            // Collect full-contour inliers around the winning circle hypothesis
            var initTol = Math.Max(2.0, Math.Min(3.5, bestR * 0.035));
            var inliers = new List<ImagePoint>(n);
            for (var i = 0; i < n; i++)
            {
                var dx = pts[i].X - bestCx;
                var dy = pts[i].Y - bestCy;
                if (Math.Abs(Math.Sqrt(dx * dx + dy * dy) - bestR) <= initTol)
                    inliers.Add(pts[i]);
            }
            if (inliers.Count < Math.Max(30, (int)(n * 0.32))) return;

            // Refine with QiVision geometric circle fit on the clean inlier set
            double refCx = bestCx, refCy = bestCy, refR = bestR;
            try
            {
                using var rArr = Numbers(inliers.Select(p => p.Y).ToArray());
                using var cArr = Numbers(inliers.Select(p => p.X).ToArray());
                O.GenContourPolygonXld(out var inlierContour, rArr, cArr);
                using (inlierContour)
                {
                    O.FitCircleContourXld(inlierContour, "geometric", out var fCr, out var fCc, out var fRad, out _, out _);
                    if (double.IsFinite(fCr) && double.IsFinite(fCc) && double.IsFinite(fRad) && fRad >= 8 && fRad <= maxRad)
                    {
                        refCx = fCc; refCy = fCr; refR = fRad;
                    }
                }
            }
            catch { }

            if (refCx - refR < 2 || refCy - refR < 2 || refCx + refR >= width - 2 || refCy + refR >= height - 2)
                return;

            // Strict final verification: tight RMS, multi-quadrant angular coverage, and true circular curvature (rejects polygons/rectangles)
            var finalTol = Math.Max(1.5, Math.Min(2.4, refR * 0.025));
            double sumSq = 0;
            var finalCount = 0;
            var bins = new HashSet<int>();
            var quads = 0;
            var curvedArcRuns = 0;
            var curvedInlierPoints = 0;
            var hasDualHalfCurvedRun = false;
            var runStart = -1;

            void CloseRun(int runEnd)
            {
                if (runStart < 0) return;
                var runLen = runEnd - runStart + 1;
                if (runLen >= 14)
                {
                    // Check true circular curvature (sagitta from chord) so straight polygon/wedge sides never count as circular arcs
                    var midIdx = (runStart + runEnd) / 2;
                    var p0 = pts[runStart];
                    var p1 = pts[runEnd];
                    var pm = pts[midIdx];
                    var sagitta = PointToSegmentDistance(pm.X, pm.Y, p0.X, p0.Y, p1.X, p1.Y);
                    if (sagitta >= 1.5)
                    {
                        curvedArcRuns++;
                        curvedInlierPoints += runLen;
                        // F-P2-03(2): Verify dual-half curvature so a single continuous ~240-330 deg arc (e.g. single-keyway circle) is accepted
                        if (runLen >= 24)
                        {
                            var q1 = pts[(runStart + midIdx) / 2];
                            var q3 = pts[(midIdx + runEnd) / 2];
                            var sag1 = PointToSegmentDistance(q1.X, q1.Y, p0.X, p0.Y, pm.X, pm.Y);
                            var sag2 = PointToSegmentDistance(q3.X, q3.Y, pm.X, pm.Y, p1.X, p1.Y);
                            if (sag1 >= 0.8 && sag2 >= 0.8) hasDualHalfCurvedRun = true;
                        }
                    }
                }
                runStart = -1;
            }

            for (var i = 0; i < n; i++)
            {
                var dx = pts[i].X - refCx;
                var dy = pts[i].Y - refCy;
                var err = Math.Abs(Math.Sqrt(dx * dx + dy * dy) - refR);
                if (err <= finalTol)
                {
                    sumSq += err * err;
                    finalCount++;
                    var ang = Math.Atan2(-dy, dx);
                    if (ang < 0) ang += Math.Tau;
                    bins.Add(Math.Min(23, (int)(ang / Math.Tau * 24)));
                    quads |= 1 << Math.Min(3, (int)(ang / (Math.PI * 0.5)));
                    if (runStart < 0) runStart = i;
                }
                else
                {
                    CloseRun(i - 1);
                }
            }
            CloseRun(n - 1);

            var quadCount = ((quads & 1) != 0 ? 1 : 0) + ((quads & 2) != 0 ? 1 : 0) +
                            ((quads & 4) != 0 ? 1 : 0) + ((quads & 8) != 0 ? 1 : 0);
            var hasCurvedSupport = curvedArcRuns >= 2 || (curvedArcRuns == 1 && hasDualHalfCurvedRun);
            if (finalCount < Math.Max(40, (int)(n * 0.35)) || bins.Count < 14 || quadCount < 3 ||
                !hasCurvedSupport || curvedInlierPoints < finalCount * 0.60)
                return;

            var rms = Math.Sqrt(sumSq / finalCount);
            if (rms > 1.15) return;

            // Ensure inlier points actually span a significant fraction of the theoretical circle circumference
            var expectedCircPts = Math.Tau * refR * 0.45;
            if (finalCount < expectedCircPts) return;

            if (!circles.Any(existing => Math.Abs(existing.CenterX - refCx) < 5 && Math.Abs(existing.CenterY - refCy) < 5 && Math.Abs(existing.Radius - refR) < 5))
                circles.Add(new SmartSnapCircle(refCx, refCy, refR, true, 0, 360));
        }
    }

    private static bool TrySnapCircumcircle(ImagePoint p1, ImagePoint p2, ImagePoint p3, out double cx, out double cy, out double r)
    {
        cx = cy = r = 0;
        var ax = p1.X; var ay = p1.Y;
        var bx = p2.X; var by = p2.Y;
        var cxp = p3.X; var cyp = p3.Y;
        var d = 2.0 * (ax * (by - cyp) + bx * (cyp - ay) + cxp * (ay - by));
        if (Math.Abs(d) < 1e-3) return false;
        var a2 = ax * ax + ay * ay;
        var b2 = bx * bx + by * by;
        var c2 = cxp * cxp + cyp * cyp;
        cx = (a2 * (by - cyp) + b2 * (cyp - ay) + c2 * (ay - by)) / d;
        cy = (a2 * (cxp - bx) + b2 * (ax - cxp) + c2 * (bx - ax)) / d;
        r = Math.Sqrt((cx - ax) * (cx - ax) + (cy - ay) * (cy - ay));
        return double.IsFinite(cx) && double.IsFinite(cy) && double.IsFinite(r);
    }

    private static void ClassifySegment(QContour seg, int width, int height, List<SmartSnapLine> lines, List<SmartSnapCircle> circles, List<SmartSnapCircle> arcs)
    {
        O.GetContourXld(seg, out var rows, out var cols);
        using (rows) using (cols)
        {
            var n = rows.Count;
            if (n < 8) return;

            var segPts = new ImagePoint[n];
            for (var k = 0; k < n; k++) segPts[k] = new ImagePoint(cols.GetDouble(k), rows.GetDouble(k));

            // Test straight line fit via native QiVision FitLineContourXld (rejecting curved circular arcs!)
            try
            {
                O.FitLineContourXld(seg, out var r1, out var c1, out var r2, out var c2, out _, out _, out _);
                if (double.IsFinite(r1) && double.IsFinite(c1) && double.IsFinite(r2) && double.IsFinite(c2))
                {
                    var len = Math.Sqrt((c2 - c1) * (c2 - c1) + (r2 - r1) * (r2 - r1));
                    if (len >= 16)
                    {
                        var nx = -(r2 - r1) / len;
                        var ny = (c2 - c1) / len;
                        double sumSq = 0, maxDev = 0;
                        for (var k = 0; k < n; k++)
                        {
                            var d = Math.Abs((segPts[k].X - c1) * nx + (segPts[k].Y - r1) * ny);
                            sumSq += d * d;
                            if (d > maxDev) maxDev = d;
                        }
                        var rms = Math.Sqrt(sumSq / n);
                        var isCurved = HasCircularBow(segPts, 0, n - 1, (c1 + c2) * 0.5, (r1 + r2) * 0.5, nx, ny, len);
                        if (!isCurved && rms <= 0.95 && maxDev <= 2.2)
                        {
                            // Keep segment comfortably inside image bounds so metrology calipers stay valid
                            if (c1 >= 5 && r1 >= 5 && c1 < width - 5 && r1 < height - 5 &&
                                c2 >= 5 && r2 >= 5 && c2 < width - 5 && r2 < height - 5)
                            {
                                var midX = (c1 + c2) * 0.5; var midY = (r1 + r2) * 0.5;
                                if (!lines.Any(l => Math.Abs(l.Length - len) < 12 && PointToSegmentDistance(midX, midY, l.X1, l.Y1, l.X2, l.Y2) < 2.5))
                                    lines.Add(new SmartSnapLine(c1, r1, c2, r2, len));
                            }
                            return;
                        }
                    }
                }
            }
            catch { }

            // Otherwise test circular arc fit via native QiVision FitCircleContourXld
            if (n < 12) return;
            try
            {
                O.FitCircleContourXld(seg, "algebraic", out var cr, out var cc, out var rad, out _, out _);
                if (!double.IsFinite(cr) || !double.IsFinite(cc) || !double.IsFinite(rad)) return;
                if (rad < 6 || rad > Math.Max(width, height) * 0.65) return;

                double sumSq = 0, maxErr = 0;
                var angles = new List<double>(n);
                for (var k = 0; k < n; k++)
                {
                    var dx = cols.GetDouble(k) - cc;
                    var dy = rows.GetDouble(k) - cr;
                    var err = Math.Abs(Math.Sqrt(dx * dx + dy * dy) - rad);
                    sumSq += err * err;
                    if (err > maxErr) maxErr = err;
                    angles.Add(Math.Atan2(-dy, dx) * 180.0 / Math.PI);
                }
                var rms = Math.Sqrt(sumSq / n);
                if (rms > Math.Max(1.5, rad * 0.025) || maxErr > Math.Max(3.5, rad * 0.07)) return;

                // Unwrap continuous angle sequence along contour points to get exact [startDeg, endDeg]
                double unwrapped = angles[0];
                double minA = unwrapped, maxA = unwrapped;
                for (var k = 1; k < angles.Count; k++)
                {
                    var diff = angles[k] - angles[k - 1];
                    while (diff > 180) diff -= 360;
                    while (diff < -180) diff += 360;
                    unwrapped += diff;
                    if (unwrapped < minA) minA = unwrapped;
                    if (unwrapped > maxA) maxA = unwrapped;
                }
                var span = maxA - minA;
                if (span < 15 || span > 365) return;

                if (span >= 270 && cc - rad >= 2 && cr - rad >= 2 && cc + rad < width - 2 && cr + rad < height - 2)
                {
                    if (!circles.Any(existing => Math.Abs(existing.CenterX - cc) < 4 && Math.Abs(existing.CenterY - cr) < 4 && Math.Abs(existing.Radius - rad) < 4))
                        circles.Add(new SmartSnapCircle(cc, cr, rad, true, 0, 360));
                }

                var normMinA = ((minA % 360.0) + 360.0) % 360.0;
                var clampedSpan = Math.Min(359.5, span);
                var startDeg = Math.Round(normMinA, 1);
                var endDeg = Math.Round(normMinA + clampedSpan, 1);
                if (endDeg > startDeg + 15)
                    arcs.Add(new SmartSnapCircle(cc, cr, rad, span >= 340, startDeg, endDeg));
            }
            catch { }
        }
    }

    public static SmartSnapLine? SnapLine(SmartEdgeMap? map, double x, double y, double maxDistPx = 22)
    {
        if (map is null || map.Lines.Count == 0) return null;
        SmartSnapLine? best = null;
        var bestScore = double.MaxValue;
        foreach (var line in map.Lines)
        {
            var dist = PointToSegmentDistance(x, y, line.X1, line.Y1, line.X2, line.Y2);
            if (dist > maxDistPx) continue;
            // Tiny preference for longer edges only as a tie-breaker so the edge closest to cursor always wins
            var score = dist - Math.Min(0.8, line.Length / 400.0);
            if (score < bestScore) { bestScore = score; best = line; }
        }
        return best;
    }

    public static SmartSnapCircle? SnapCircle(SmartEdgeMap? map, double x, double y, double maxDistPx = 24)
    {
        if (map is null || map.Circles.Count == 0) return null;
        // 1. Prefer clicking directly near a circle's rim
        SmartSnapCircle? bestRim = null;
        var bestRimDist = double.MaxValue;
        foreach (var c in map.Circles)
        {
            var dCenter = Math.Sqrt((x - c.CenterX) * (x - c.CenterX) + (y - c.CenterY) * (y - c.CenterY));
            var rimDist = Math.Abs(dCenter - c.Radius);
            if (rimDist <= maxDistPx && rimDist < bestRimDist)
            {
                bestRimDist = rimDist;
                bestRim = c;
            }
        }
        if (bestRim is not null) return bestRim;

        // 2. Also allow clicking anywhere inside a hole/circle -> snap to smallest enclosing circle
        SmartSnapCircle? enclosing = null;
        foreach (var c in map.Circles)
        {
            var dCenter = Math.Sqrt((x - c.CenterX) * (x - c.CenterX) + (y - c.CenterY) * (y - c.CenterY));
            if (dCenter <= c.Radius && (enclosing is null || c.Radius < enclosing.Radius))
                enclosing = c;
        }
        return enclosing;
    }

    public static SmartSnapCircle? SnapArc(SmartEdgeMap? map, double x, double y, double maxDistPx = 24)
    {
        if (map is null) return null;
        SmartSnapCircle? best = null;
        var bestDist = double.MaxValue;
        foreach (var a in map.Arcs)
        {
            var dx = x - a.CenterX;
            var dy = y - a.CenterY;
            var d = Math.Abs(Math.Sqrt(dx * dx + dy * dy) - a.Radius);
            if (d > maxDistPx) continue;
            if (!AngleWithinArc(Math.Atan2(-dy, dx) * 180.0 / Math.PI, a.StartAngleDegrees, a.EndAngleDegrees, 14)) continue;
            if (d < bestDist) { bestDist = d; best = a; }
        }
        if (best is not null) return best;

        // Fallback: if clicking on a closed circle rim while using Arc tool, snap a ±45° arc around click angle
        var circle = SnapCircle(map, x, y, maxDistPx);
        if (circle is not null)
        {
            var ang = Math.Atan2(-(y - circle.CenterY), x - circle.CenterX) * 180.0 / Math.PI;
            return new SmartSnapCircle(circle.CenterX, circle.CenterY, circle.Radius, false, Math.Round(ang - 45, 1), Math.Round(ang + 45, 1));
        }
        return null;
    }

    /// <summary>
    /// 1-click instrument edge-point snapping: finds the closest subpixel edge (line, circle, arc, or raw contour)
    /// and automatically builds a short ±12 px scan arrow perpendicular to that edge.
    /// </summary>
    public static SmartSnapEdgePoint? SnapEdgePoint(SmartEdgeMap? map, double x, double y, double maxDistPx = 22)
    {
        if (map is null) return null;
        const double scanHalf = 12.0;
        var bestDist = maxDistPx;
        SmartSnapEdgePoint? best = null;

        void Consider(double px, double py, double nx, double ny, double dist)
        {
            if (dist >= bestDist || !double.IsFinite(px) || !double.IsFinite(py) || !double.IsFinite(nx) || !double.IsFinite(ny))
                return;
            var nLen = Math.Sqrt(nx * nx + ny * ny);
            if (nLen < 1e-6) return;
            nx /= nLen; ny /= nLen;
            bestDist = dist;
            best = new SmartSnapEdgePoint(
                px, py,
                px - nx * scanHalf, py - ny * scanHalf,
                px + nx * scanHalf, py + ny * scanHalf);
        }

        foreach (var l in map.Lines)
        {
            var dx = l.X2 - l.X1; var dy = l.Y2 - l.Y1;
            var lenSq = dx * dx + dy * dy;
            if (lenSq < 1e-6) continue;
            var t = Math.Clamp(((x - l.X1) * dx + (y - l.Y1) * dy) / lenSq, 0, 1);
            var px = l.X1 + t * dx; var py = l.Y1 + t * dy;
            var dist = Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py));
            if (dist < bestDist)
            {
                var len = Math.Sqrt(lenSq);
                Consider(px, py, -dy / len, dx / len, dist);
            }
        }

        foreach (var c in map.Circles)
        {
            var dx = x - c.CenterX; var dy = y - c.CenterY;
            var dCenter = Math.Sqrt(dx * dx + dy * dy);
            if (dCenter < 1e-4) continue;
            var dist = Math.Abs(dCenter - c.Radius);
            if (dist < bestDist)
            {
                var ux = dx / dCenter; var uy = dy / dCenter;
                Consider(c.CenterX + ux * c.Radius, c.CenterY + uy * c.Radius, ux, uy, dist);
            }
        }

        foreach (var a in map.Arcs)
        {
            var dx = x - a.CenterX; var dy = y - a.CenterY;
            var dCenter = Math.Sqrt(dx * dx + dy * dy);
            if (dCenter < 1e-4) continue;
            var dist = Math.Abs(dCenter - a.Radius);
            if (dist < bestDist && AngleWithinArc(Math.Atan2(-dy, dx) * 180.0 / Math.PI, a.StartAngleDegrees, a.EndAngleDegrees, 10))
            {
                var ux = dx / dCenter; var uy = dy / dCenter;
                Consider(a.CenterX + ux * a.Radius, a.CenterY + uy * a.Radius, ux, uy, dist);
            }
        }

        if (best is null && map.RawContours is { Count: > 0 } contours)
        {
            foreach (var poly in contours)
            {
                for (var i = 0; i < poly.Count - 1; i++)
                {
                    var p0 = poly[i]; var p1 = poly[i + 1];
                    var dx = p1.X - p0.X; var dy = p1.Y - p0.Y;
                    var lenSq = dx * dx + dy * dy;
                    if (lenSq < 1e-6) continue;
                    var t = Math.Clamp(((x - p0.X) * dx + (y - p0.Y) * dy) / lenSq, 0, 1);
                    var px = p0.X + t * dx; var py = p0.Y + t * dy;
                    var dist = Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py));
                    if (dist < bestDist)
                    {
                        var len = Math.Sqrt(lenSq);
                        Consider(px, py, -dy / len, dx / len, dist);
                    }
                }
            }
        }

        return best;
    }

    public static SmartTemplateRegion? SnapTemplateRegion(SmartEdgeMap? map, double x, double y, double padPx = 18)
    {
        if (map?.TemplateRegions is not { Count: > 0 } regions) return null;
        SmartTemplateRegion? best = null;
        var bestArea = double.MaxValue;
        foreach (var r in regions)
        {
            if (x >= r.X1 - padPx && x <= r.X2 + padPx && y >= r.Y1 - padPx && y <= r.Y2 + padPx)
            {
                var area = (r.X2 - r.X1) * (r.Y2 - r.Y1);
                if (area < bestArea) { bestArea = area; best = r; }
            }
        }
        return best;
    }

    public static (int ContourCount, int PointCount) CountContoursInRect(SmartEdgeMap? map, double x1, double y1, double x2, double y2)
    {
        if (map?.RawContours is not { Count: > 0 } contours) return (0, 0);
        var minX = Math.Min(x1, x2);
        var maxX = Math.Max(x1, x2);
        var minY = Math.Min(y1, y2);
        var maxY = Math.Max(y1, y2);
        int cCount = 0, pCount = 0;
        foreach (var poly in contours)
        {
            var inside = 0;
            foreach (var p in poly)
            {
                if (p.X >= minX && p.X <= maxX && p.Y >= minY && p.Y <= maxY) inside++;
            }
            if (inside >= 2) { cCount++; pCount += inside; }
        }
        return (cCount, pCount);
    }

    private static void CollectTemplatePreviewContour(QContour contour, int width, int height, List<List<ImagePoint>> output)
    {
        O.GetContourXld(contour, out var rows, out var cols);
        using (rows) using (cols)
        {
            var n = rows.Count;
            if (n < 6) return;
            var stride = Math.Max(1, n / 240);
            var poly = new List<ImagePoint>(n / stride + 2);
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            int borderPts = 0;
            for (var i = 0; i < n; i += stride)
            {
                var x = cols.GetDouble(i);
                var y = rows.GetDouble(i);
                if (!double.IsFinite(x) || !double.IsFinite(y)) continue;
                poly.Add(new ImagePoint(x, y));
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (y < minY) minY = y; if (y > maxY) maxY = y;
                if (x <= 2.5 || y <= 2.5 || x >= width - 3.5 || y >= height - 3.5) borderPts++;
            }
            if ((n - 1) % stride != 0)
            {
                var lx = cols.GetDouble(n - 1);
                var ly = rows.GetDouble(n - 1);
                if (double.IsFinite(lx) && double.IsFinite(ly)) poly.Add(new ImagePoint(lx, ly));
            }
            if (poly.Count < 4) return;
            // Skip artificial sensor-border edge lines hugging the extreme 2px image edge
            if (borderPts > poly.Count * 0.75) return;
            if ((maxX - minX) < 3 && (maxY - minY) < 3) return;
            output.Add(poly);
        }
    }

    private static List<SmartTemplateRegion> BuildTemplateRegions(List<List<ImagePoint>> rawContours, int width, int height)
    {
        if (rawContours.Count == 0 || width <= 32 || height <= 32) return [];
        var boxes = new List<(double X1, double Y1, double X2, double Y2, int Pts, int Contours)>();
        foreach (var poly in rawContours)
        {
            double x1 = double.MaxValue, y1 = double.MaxValue, x2 = double.MinValue, y2 = double.MinValue;
            foreach (var p in poly)
            {
                if (p.X < x1) x1 = p.X; if (p.X > x2) x2 = p.X;
                if (p.Y < y1) y1 = p.Y; if (p.Y > y2) y2 = p.Y;
            }
            // Ignore frame-hugging border artifacts spanning >97% of both image dimensions
            if ((x2 - x1) > width * 0.97 && (y2 - y1) > height * 0.97) continue;
            boxes.Add((x1, y1, x2, y2, poly.Count, 1));
        }
        if (boxes.Count == 0) return [];

        // Iteratively merge overlapping, nested, or closely adjacent contour boxes into workpiece clusters
        var gap = Math.Clamp(Math.Min(width, height) * 0.015, 6.0, 16.0);
        var merged = true;
        while (merged && boxes.Count > 1)
        {
            merged = false;
            for (var i = 0; i < boxes.Count && !merged; i++)
            {
                var a = boxes[i];
                for (var j = i + 1; j < boxes.Count; j++)
                {
                    var b = boxes[j];
                    var near = a.X1 <= b.X2 + gap && a.X2 + gap >= b.X1 && a.Y1 <= b.Y2 + gap && a.Y2 + gap >= b.Y1;
                    if (!near) continue;
                    var nx1 = Math.Min(a.X1, b.X1);
                    var ny1 = Math.Min(a.Y1, b.Y1);
                    var nx2 = Math.Max(a.X2, b.X2);
                    var ny2 = Math.Max(a.Y2, b.Y2);
                    boxes[i] = (nx1, ny1, nx2, ny2, a.Pts + b.Pts, a.Contours + b.Contours);
                    boxes.RemoveAt(j);
                    merged = true;
                    break;
                }
            }
        }

        var pad = Math.Clamp(Math.Min(width, height) * 0.018, 10.0, 22.0);
        var result = new List<SmartTemplateRegion>();
        foreach (var b in boxes)
        {
            if ((b.X2 - b.X1) < 24 || (b.Y2 - b.Y1) < 24 || b.Pts < 12) continue;
            var rx1 = Math.Round(Math.Clamp(b.X1 - pad, 2.0, width - 2.0), 1);
            var ry1 = Math.Round(Math.Clamp(b.Y1 - pad, 2.0, height - 2.0), 1);
            var rx2 = Math.Round(Math.Clamp(b.X2 + pad, 2.0, width - 2.0), 1);
            var ry2 = Math.Round(Math.Clamp(b.Y2 + pad, 2.0, height - 2.0), 1);
            if ((rx2 - rx1) >= 24 && (ry2 - ry1) >= 24)
                result.Add(new SmartTemplateRegion(rx1, ry1, rx2, ry2, b.Pts, b.Contours));
        }

        return result.OrderByDescending(r => r.EdgePointCount).ToList();
    }

    private static bool AngleWithinArc(double angleDeg, double startDeg, double endDeg, double padDeg)
    {
        var span = endDeg - startDeg;
        if (span >= 359) return true;
        var rel = (angleDeg - startDeg) % 360.0;
        if (rel < 0) rel += 360.0;
        return rel <= span + padDeg || rel >= 360.0 - padDeg;
    }

    private static double PointToSegmentDistance(double px, double py, double x1, double y1, double x2, double y2)
    {
        var vx = x2 - x1; var vy = y2 - y1;
        var lenSq = vx * vx + vy * vy;
        if (lenSq < 1e-9) return Math.Sqrt((px - x1) * (px - x1) + (py - y1) * (py - y1));
        var t = Math.Clamp(((px - x1) * vx + (py - y1) * vy) / lenSq, 0, 1);
        var cx = x1 + t * vx; var cy = y1 + t * vy;
        return Math.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy));
    }
}
