using System.Diagnostics;
using QiVision;
using O = QiVision.QOperatorSet;

namespace FlashMeasure.Core;

public sealed partial class MeasurementEngine
{
    /// <summary>Multi-template recognition via unified QiVision FindGenericShapeModel: recognizes models, dispatches each workpiece to its program, skips only out-of-bounds incomplete workpieces.</summary>
    public Task<RunResult> RunRecognitionAsync(ModelRecognitionPlan plan, string imagePath) => Schedule(() => RunRecognition(plan, imagePath));

    private static RunResult RunRecognition(ModelRecognitionPlan plan, string imagePath)
    {
        var timer = Stopwatch.StartNew();
        var run = new RunResult { ProgramName = plan.Name, ImagePath = imagePath };
        var loadedModels = new List<QGenericShapeModel>();
        var converters = new List<WorldConverter>();
        try
        {
            RecognitionStorage.Validate(plan);
            var enabledEntries = plan.Entries.Where(e => e.Enabled).ToList();
            var programs = new List<MeasurementProgram>(enabledEntries.Count);
            var minScores = new List<double>(enabledEntries.Count);
            var idToIndex = new Dictionary<string, int>(StringComparer.Ordinal);

            var maxMatches = plan.MultiWorkpiece ? Math.Clamp(plan.MaxWorkpieces, 1, 32) : 8;
            var maxOverlap = Math.Clamp(double.IsFinite(plan.MaxOverlap) && plan.MaxOverlap >= 0.0 ? plan.MaxOverlap : 0.35, 0.0, 1.0);

            for (var idx = 0; idx < enabledEntries.Count; idx++)
            {
                var entry = enabledEntries[idx];
                var prog = ProgramStorage.Load(entry.ProgramPath);
                programs.Add(prog);
                var model = ReadGenericModel(prog.Template.ModelPath);
                var score = Math.Clamp((entry.MinScoreOverride ?? prog.Template.MinScore) <= 0 ? 0.45 : (entry.MinScoreOverride ?? prog.Template.MinScore), 0.1, 0.95);
                var modelId = $"m{idx}";
                idToIndex[modelId] = idx;
                ApplyGenericSearchParams(
                    model,
                    prog.Template,
                    maxMatchesOverride: maxMatches,
                    minScoreOverride: score,
                    maxOverlapOverride: maxOverlap,
                    identifierOverride: modelId,
                    forcePrepareContours: false);
                loadedModels.Add(model);
                converters.Add(new WorldConverter(prog.Calibration));
                minScores.Add(score);
            }

            using var image = ReadGrayImage(imagePath);
            O.GetImageSize(image, out var width, out var height);
            run.ImageWidth = checked((int)width);
            run.ImageHeight = checked((int)height);

            // Unified multi-model FindGenericShapeModel across all enabled models simultaneously
            using var imgArray = new QImageArray([image]);
            QGenericShapeModelResult result;
            long matchCount;
            try
            {
                O.FindGenericShapeModel(imgArray, loadedModels, out result, out matchCount);
            }
            catch (QiVisionException ex) when (QiVisionSession.IsTimeout(ex))
            {
                throw new TimeoutException("多模板型号识别超时（QV_STATUS_TIMEOUT）：请适当放宽模板超时阈值或减少并发模型数量。", ex);
            }

            var candidates = new List<(int ModelIdx, MatchPose Pose)>();
            using (result)
            {
                if (matchCount > 0)
                {
                    using var selAll = Strings("all");
                    O.GetGenericShapeModelResult(result, selAll, "row", out var rows);
                    O.GetGenericShapeModelResult(result, selAll, "column", out var cols);
                    O.GetGenericShapeModelResult(result, selAll, "angle", out var angles);
                    O.GetGenericShapeModelResult(result, selAll, "score", out var scores);
                    O.GetGenericShapeModelResult(result, selAll, "scale_row", out var scaleRows);
                    O.GetGenericShapeModelResult(result, selAll, "scale_column", out var scaleCols);
                    O.GetGenericShapeModelResult(result, selAll, "model_identifier", out var modelIds);
                    using (rows) using (cols) using (angles) using (scores) using (scaleRows) using (scaleCols) using (modelIds)
                    {
                        for (var i = 0; i < scores.Count; i++)
                        {
                            var idStr = modelIds.GetString(i);
                            if (!idToIndex.TryGetValue(idStr, out var mIdx)) continue;
                            var sc = scores.GetDouble(i);
                            if (sc < minScores[mIdx]) continue;
                            var sr = i < scaleRows.Count ? scaleRows.GetDouble(i) : 1.0;
                            var sCol = i < scaleCols.Count ? scaleCols.GetDouble(i) : 1.0;
                            if (!double.IsFinite(sr) || sr <= 1e-4) sr = 1.0;
                            if (!double.IsFinite(sCol) || sCol <= 1e-4) sCol = 1.0;
                            candidates.Add((mIdx, new MatchPose(cols.GetDouble(i), rows.GetDouble(i), angles.GetDouble(i), sc, sr, sCol)));
                        }
                    }
                }
            }

            if (candidates.Count == 0)
                throw new InvalidOperationException("多模板识别未检出满足相似度的已知型号工件；请检查视野内工件、模板对比度及极性配置。");

            // F-P1-05: Suppress lower-score ghost/cross-model matches using rotated OBB symmetric containment & intersection area
            candidates = SuppressContainedDuplicates(candidates, programs, maxOverlap);

            // F-P2-02: Enforce global MaxWorkpieces cap across all enabled models (score-first selection, then spatial ordering)
            var skipped = 0;
            if (plan.MultiWorkpiece)
            {
                var kept = new List<(int ModelIdx, MatchPose Pose)>(Math.Min(candidates.Count, maxMatches));
                foreach (var cand in candidates.OrderByDescending(c => c.Pose.Score))
                {
                    if (plan.SkipOutOfBoundsWorkpieces && !AreDirectRoisInsideImage(programs[cand.ModelIdx], cand.Pose, run.ImageWidth, run.ImageHeight))
                    {
                        skipped++;
                        continue;
                    }
                    kept.Add(cand);
                    if (kept.Count >= maxMatches) break;
                }
                candidates = kept.OrderBy(c => Math.Round(c.Pose.Y / 80.0)).ThenBy(c => c.Pose.X).ToList();
            }
            else
            {
                candidates = candidates.OrderByDescending(c => c.Pose.Score).ToList();
            }

            foreach (var cand in candidates)
            {
                var prog = programs[cand.ModelIdx];
                var entry = enabledEntries[cand.ModelIdx];
                var conv = converters[cand.ModelIdx];
                var pose = cand.Pose;

                if (!plan.MultiWorkpiece && plan.SkipOutOfBoundsWorkpieces && !AreDirectRoisInsideImage(prog, pose, run.ImageWidth, run.ImageHeight))
                {
                    skipped++;
                    continue;
                }

                conv.CheckImageSize(run.ImageWidth, run.ImageHeight);
                var single = EvaluatePose(image, prog, conv, run.ImageWidth, run.ImageHeight, pose, true);
                var modelLabel = string.IsNullOrWhiteSpace(entry.Name) ? prog.Name : entry.Name;
                run.Workpieces.Add(new WorkpieceRunResult
                {
                    Index = run.Workpieces.Count + 1,
                    ProgramName = modelLabel,
                    Verdict = single.Verdict,
                    HasWarning = single.HasWarning,
                    LocationScore = single.LocationScore,
                    AngleDegrees = single.AngleDegrees,
                    LocationX = single.LocationX,
                    LocationY = single.LocationY,
                    Provenance = ProvenanceTracker.BuildForProgram(prog, imagePath),
                    Items = single.Items
                });

                if (!plan.MultiWorkpiece) break;
            }

            run.SkippedIncompleteWorkpieces = skipped;
            if (run.Workpieces.Count == 0)
                throw new InvalidOperationException($"检出 {skipped} 个超出画面边界的不完整工件并已跳过，画面内无完整可测工件。");

            var first = run.Workpieces[0];
            var modelSummary = string.Join(" / ", run.Workpieces.Select(w => w.ProgramName).Distinct(StringComparer.Ordinal));
            run.Located = true;
            run.RecognizedModelName = modelSummary;
            run.LocationScore = first.LocationScore;
            run.LocationX = first.LocationX;
            run.LocationY = first.LocationY;
            run.AngleDegrees = first.AngleDegrees;
            run.Provenance = first.Provenance;
            run.Items = first.Items;
            run.Unit = first.Items.FirstOrDefault()?.Unit ?? "px";
            run.Verdict = run.Workpieces.Any(w => w.Verdict == "未测出") ? "未测出"
                        : run.Workpieces.Any(w => w.Verdict == "NG") ? "NG" : "OK";
            run.HasWarning = run.Verdict == "OK" && run.Workpieces.Any(w => w.HasWarning);

            var skipNote = skipped > 0 ? $"，已跳过超画面残件 {skipped} 件" : "";
            if (!plan.MultiWorkpiece || run.Workpieces.Count == 1)
            {
                run.ProgramName = $"{plan.Name} [{first.ProgramName}]";
                run.Message = $"多模板自动识别 → {first.ProgramName} · 相似度 {first.LocationScore:0.000}{skipNote}";
            }
            else
            {
                var okN = run.Workpieces.Count(w => w.Verdict == "OK");
                var ngN = run.Workpieces.Count(w => w.Verdict == "NG");
                var failN = run.Workpieces.Count(w => w.Verdict == "未测出");
                run.Message = $"多模板同时检测 · 共测 {run.Workpieces.Count} 件（型号：{modelSummary}；OK {okN} / NG {ngN}" +
                              (failN > 0 ? $" / 未测出 {failN}" : "") + "）" + skipNote;
            }
        }
        catch (Exception e)
        {
            run.Message = e.Message;
            run.Verdict = "未测出";
            run.Items.Clear();
            run.Workpieces.Clear();
        }
        finally
        {
            foreach (var m in loadedModels) m.Dispose();
            foreach (var c in converters) c.Dispose();
        }
        run.ElapsedMilliseconds = timer.Elapsed.TotalMilliseconds;
        return run;
    }

    private readonly record struct WorkpieceObb(
        ImagePoint[] Quad,
        double Area,
        double MinX,
        double MinY,
        double MaxX,
        double MaxY);

    private static List<(int ModelIdx, MatchPose Pose)> SuppressContainedDuplicates(
        List<(int ModelIdx, MatchPose Pose)> raw,
        List<MeasurementProgram> programs,
        double maxOverlap)
    {
        var kept = new List<(int ModelIdx, MatchPose Pose)>(raw.Count);
        var obbs = new List<WorkpieceObb>(raw.Count);
        var overlapLimit = Math.Clamp(double.IsFinite(maxOverlap) && maxOverlap > 0.0 ? maxOverlap : 0.35, 0.15, 0.95);

        foreach (var cand in raw.OrderByDescending(c => c.Pose.Score))
        {
            var prog = programs[cand.ModelIdx];
            var candObb = ComputeWorkpieceObb(prog, cand.Pose);
            var candCenter = new ImagePoint(cand.Pose.X, cand.Pose.Y);

            var suppressed = false;
            for (var i = 0; i < kept.Count; i++)
            {
                var keptObb = obbs[i];
                var keptCenter = new ImagePoint(kept[i].Pose.X, kept[i].Pose.Y);
                if (PointInObbQuad(candCenter, keptObb.Quad) ||
                    PointInObbQuad(keptCenter, candObb.Quad))
                {
                    suppressed = true;
                    break;
                }
                var minArea = Math.Min(candObb.Area, keptObb.Area);
                if (minArea > 1e-6 &&
                    ConvexQuadIntersectionArea(candObb, keptObb) > overlapLimit * minArea)
                {
                    suppressed = true;
                    break;
                }
            }
            if (suppressed) continue;

            kept.Add(cand);
            obbs.Add(candObb);
        }
        return kept;
    }

    private static WorkpieceObb ComputeWorkpieceObb(MeasurementProgram program, MatchPose pose)
    {
        double locMinX = program.Template.ReferenceX, locMaxX = program.Template.ReferenceX;
        double locMinY = program.Template.ReferenceY, locMaxY = program.Template.ReferenceY;
        var hasBounds = false;

        void IncludeRef(double x, double y)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y)) return;
            if (!hasBounds)
            {
                locMinX = locMaxX = x;
                locMinY = locMaxY = y;
                hasBounds = true;
                return;
            }
            if (x < locMinX) locMinX = x; if (x > locMaxX) locMaxX = x;
            if (y < locMinY) locMinY = y; if (y > locMaxY) locMaxY = y;
        }

        var tRoi = program.Template.Roi;
        if (Math.Abs(tRoi.X2 - tRoi.X1) >= 4 && Math.Abs(tRoi.Y2 - tRoi.Y1) >= 4)
        {
            IncludeRef(Math.Min(tRoi.X1, tRoi.X2), Math.Min(tRoi.Y1, tRoi.Y2));
            IncludeRef(Math.Max(tRoi.X1, tRoi.X2), Math.Max(tRoi.Y1, tRoi.Y2));
        }
        foreach (var item in program.Items.Where(i => MeasurementCatalog.IsDirect(i.Kind)))
        {
            if (item.Kind == MeasurementKind.GaugeLine && !string.IsNullOrWhiteSpace(item.ReferenceA)) continue;
            var roi = item.Roi;
            if (item.Kind is MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.CircularPitch or MeasurementKind.PeakCircle)
            {
                var r = roi.Radius + roi.SearchWidth;
                IncludeRef(roi.CenterX - r, roi.CenterY - r);
                IncludeRef(roi.CenterX + r, roi.CenterY + r);
            }
            else if (MeasurementCatalog.IsRectDirect(item.Kind))
            {
                IncludeRef(Math.Min(roi.X1, roi.X2), Math.Min(roi.Y1, roi.Y2));
                IncludeRef(Math.Max(roi.X1, roi.X2), Math.Max(roi.Y1, roi.Y2));
            }
            else
            {
                IncludeRef(roi.X1, roi.Y1);
                IncludeRef(roi.X2, roi.Y2);
            }
        }

        if (!hasBounds)
        {
            IncludeRef(program.Template.ReferenceX - 8, program.Template.ReferenceY - 8);
            IncludeRef(program.Template.ReferenceX + 8, program.Template.ReferenceY + 8);
        }
        if (locMaxX - locMinX < 4) { locMinX -= 4; locMaxX += 4; }
        if (locMaxY - locMinY < 4) { locMinY -= 4; locMaxY += 4; }

        var quad = new ImagePoint[4];
        using var fixture = CreateFixtureMatrix(program.Template, pose);
        using (var rows = Numbers(locMinY, locMinY, locMaxY, locMaxY))
        using (var cols = Numbers(locMinX, locMaxX, locMaxX, locMinX))
        {
            O.AffineTransPoint2d(fixture, rows, cols, out var outRows, out var outCols);
            using (outRows) using (outCols)
            {
                for (var k = 0; k < 4; k++)
                    quad[k] = new ImagePoint(outCols.GetDouble(k), outRows.GetDouble(k));
            }
        }

        // Normalize to positive algebraic winding (Shoelace > 0) for uniform half-plane tests
        var signedArea2 = PolygonSignedArea2(quad);
        if (signedArea2 < 0)
        {
            Array.Reverse(quad);
            signedArea2 = -signedArea2;
        }
        var minX = Math.Min(Math.Min(quad[0].X, quad[1].X), Math.Min(quad[2].X, quad[3].X));
        var maxX = Math.Max(Math.Max(quad[0].X, quad[1].X), Math.Max(quad[2].X, quad[3].X));
        var minY = Math.Min(Math.Min(quad[0].Y, quad[1].Y), Math.Min(quad[2].Y, quad[3].Y));
        var maxY = Math.Max(Math.Max(quad[0].Y, quad[1].Y), Math.Max(quad[2].Y, quad[3].Y));
        return new WorkpieceObb(quad, 0.5 * signedArea2, minX, minY, maxX, maxY);
    }

    private static double Cross2D(ImagePoint a, ImagePoint b, ImagePoint p) =>
        (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);

    private static double PolygonSignedArea2(IReadOnlyList<ImagePoint> pts)
    {
        double area2 = 0;
        for (var i = 0; i < pts.Count; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % pts.Count];
            area2 += a.X * b.Y - b.X * a.Y;
        }
        return area2;
    }

    private static bool PointInObbQuad(ImagePoint pt, ImagePoint[] ccwQuad)
    {
        for (var i = 0; i < 4; i++)
        {
            var a = ccwQuad[i];
            var b = ccwQuad[(i + 1) & 3];
            if (Cross2D(a, b, pt) < -1e-9) return false;
        }
        return true;
    }

    /// <summary>Exact intersection area of two oriented bounding boxes via Sutherland-Hodgman convex polygon clipping.</summary>
    private static double ConvexQuadIntersectionArea(WorkpieceObb a, WorkpieceObb b)
    {
        if (a.MaxX < b.MinX || b.MaxX < a.MinX || a.MaxY < b.MinY || b.MaxY < a.MinY)
            return 0.0;

        var poly = new List<ImagePoint>(8) { a.Quad[0], a.Quad[1], a.Quad[2], a.Quad[3] };
        var next = new List<ImagePoint>(8);
        for (var e = 0; e < 4; e++)
        {
            if (poly.Count == 0) return 0.0;
            next.Clear();
            var clipA = b.Quad[e];
            var clipB = b.Quad[(e + 1) & 3];
            var prev = poly[^1];
            var prevCross = Cross2D(clipA, clipB, prev);
            var prevIn = prevCross >= -1e-9;

            for (var i = 0; i < poly.Count; i++)
            {
                var curr = poly[i];
                var currCross = Cross2D(clipA, clipB, curr);
                var currIn = currCross >= -1e-9;

                if (currIn)
                {
                    if (!prevIn)
                    {
                        var denom = prevCross - currCross;
                        var t = Math.Abs(denom) > 1e-12 ? prevCross / denom : 0.0;
                        next.Add(new ImagePoint(prev.X + t * (curr.X - prev.X), prev.Y + t * (curr.Y - prev.Y)));
                    }
                    next.Add(curr);
                }
                else if (prevIn)
                {
                    var denom = prevCross - currCross;
                    var t = Math.Abs(denom) > 1e-12 ? prevCross / denom : 0.0;
                    next.Add(new ImagePoint(prev.X + t * (curr.X - prev.X), prev.Y + t * (curr.Y - prev.Y)));
                }
                prev = curr;
                prevCross = currCross;
                prevIn = currIn;
            }
            (poly, next) = (next, poly);
        }

        return poly.Count >= 3 ? 0.5 * Math.Abs(PolygonSignedArea2(poly)) : 0.0;
    }
}
