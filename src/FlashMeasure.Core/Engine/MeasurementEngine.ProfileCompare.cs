using QiVision;

namespace FlashMeasure.Core;

public sealed partial class MeasurementEngine
{
    private sealed record CachedDxfEntry(string Key, DxfDocument Doc);
    private static volatile CachedDxfEntry? _cachedDxf;

    /// <summary>instrument layout spec &amp; 7-13: Subpixel workpiece contour vs DXF nominal profile comparison with Best-Fit ICP and color-coded deviation whiskers.</summary>
    private static void MeasureProfileComparison(QImage image, MeasurementProgram program, MeasurementItem item, ItemResult result,
        Func<double, double, ImagePoint> transform, WorldConverter converter, int width, int height)
    {
        var cad = program.CadOverlay;
        if (cad is null || !cad.Enabled || string.IsNullOrWhiteSpace(cad.DxfPath) || !File.Exists(cad.DxfPath))
            throw new InvalidOperationException("轮廓度比对需要先在「CAD / DXF 图纸导入」中载入并启用理论图纸 (.dxf)。");

        var stamp = File.GetLastWriteTimeUtc(cad.DxfPath).Ticks.ToString();
        var key = Path.GetFullPath(cad.DxfPath) + "|" + stamp;
        DxfDocument doc;
        var cached = _cachedDxf;
        if (cached is not null && cached.Key == key) doc = cached.Doc;
        else { doc = LoadDxfDocumentSync(cad.DxfPath); _cachedDxf = new CachedDxfEntry(key, doc); }

        var refEntities = DxfImporter.TransformToImage(doc, cad);
        if (refEntities.Count == 0)
            throw new InvalidOperationException("DXF 图纸中没有可用于轮廓度比对的几何实体。");

        var masks = BuildTransformedMasks(item, transform);
        var contours = ExtractSubpixelContoursInRect(image, item, transform, width, height, masks, out _, out var maskedOut);
        // Filter out short noise/dust contour fragments (< 8 points) when substantive workpiece contours exist
        var significantContours = contours.Where(c => c.Count >= 8).ToList();
        var activeContours = significantContours.Count > 0 ? significantContours : contours;
        var rawPts = activeContours.OrderByDescending(c => c.Count).SelectMany(c => c).ToList();
        if (rawPts.Count < 8)
            throw new InvalidOperationException("轮廓度区域内未检测到足够亚像素边缘点（至少需 8 点）。");

        var isCalibrated = !string.Equals(converter.Unit, "px", StringComparison.OrdinalIgnoreCase);
        var evalPts = isCalibrated ? converter.Convert(rawPts) : rawPts;
        // B1-17: In calibrated mode, map raw CAD nominal entities directly into Euclidean world space
        // (anchored at reference centroid + local orthonormal world basis) without passing straight CAD entities
        // through nonlinear lens distortion, then apply pure world-space rigid pose delta.
        var evalEntities = isCalibrated
            ? BuildWorldSpaceNominalDxfEntities(doc, cad, refEntities, program, transform, converter, width, height)
            : TransformDxfEntities(refEntities, transform);
        if (evalEntities.Count == 0)
            throw new InvalidOperationException("DXF 图纸中没有可用于轮廓度比对的几何实体。");
        var yDown = !isCalibrated;
        // F-P1-04: Precompute consistent outward normals for closed LINE/POLYLINE chains and open curves.
        var normalFlips = PrecomputeEntityNormalFlips(evalEntities);

        var imgCx = rawPts.Average(p => p.X);
        var imgCy = rawPts.Average(p => p.Y);
        var worldPerPx = 1.0;
        if (isCalibrated)
        {
            var probeW = converter.Convert([new(imgCx, imgCy), new(imgCx + 10.0, imgCy), new(imgCx, imgCy + 10.0)]);
            var sx = Distance(probeW[0], probeW[1]) / 10.0;
            var sy = Distance(probeW[0], probeW[2]) / 10.0;
            var avg = 0.5 * (sx + sy);
            if (double.IsFinite(avg) && avg > 1e-9) worldPerPx = avg;
        }

        var fitSample = DownsamplePoints(evalPts, 200);
        var bestFit = item.ValueMode != "fixed";
        double dx = 0, dy = 0, dTheta = 0;
        var mCx = evalPts.Average(p => p.X);
        var mCy = evalPts.Average(p => p.Y);
        var evalSpan = Math.Max(
            evalPts.Max(p => p.X) - evalPts.Min(p => p.X),
            evalPts.Max(p => p.Y) - evalPts.Min(p => p.Y));
        var warmCorrDist = Math.Max(Math.Max(80.0, item.Roi.SearchWidth * 5.0) * worldPerPx, evalSpan * 0.35);
        var refineCorrDist = Math.Max(40.0, item.Roi.SearchWidth * 3.0) * worldPerPx;

        if (bestFit)
        {
            // F-P0-11: Centered 2D Kabsch warm-start + coupled 3x3 Point-to-Plane Gauss-Newton ICP
            SolveBestFitProfileIcp(
                fitSample, evalEntities, normalFlips, yDown,
                mCx, mCy, worldPerPx, warmCorrDist, refineCorrDist,
                out dx, out dy, out dTheta);
        }

        var cosF = Math.Cos(dTheta); var sinF = Math.Sin(dTheta);
        var evalUpper = item.EvaluateTolerance && item.EvaluateUpperTolerance;
        var evalLower = item.EvaluateTolerance && item.EvaluateLowerTolerance;
        var useAsymmetricZone = evalLower && evalUpper;
        var allowedBilateral = evalUpper ? Math.Max(0, item.Nominal + item.UpperTolerance) : double.MaxValue;
        var halfTol = evalUpper ? allowedBilateral * 0.5 : double.MaxValue;
        var zoneLow = useAsymmetricZone ? item.Nominal + item.LowerTolerance : (evalUpper ? -halfTol : double.NegativeInfinity);
        var zoneHigh = useAsymmetricZone ? item.Nominal + item.UpperTolerance : (evalUpper ? halfTol : double.PositiveInfinity);
        var hasZoneCheck = evalUpper || evalLower;
        if (!useAsymmetricZone && evalLower && !evalUpper)
            zoneLow = item.Nominal + item.LowerTolerance;

        // Evaluate ALL extracted subpixel points so local burrs/dents are never missed by downsampling
        var evaluated = new List<(ImagePoint ImgPt, ImagePoint EvalPt, double ResWorldX, double ResWorldY, double SignedDevWorld)>(evalPts.Count);
        var maxPos = double.NegativeInfinity;
        var maxNeg = double.PositiveInfinity;
        var maxAbs = 0.0;
        int worstPosIdx = -1, worstNegIdx = -1;
        var totalNgCount = 0;

        for (var i = 0; i < evalPts.Count; i++)
        {
            var wp = evalPts[i];
            var aligned = bestFit
                ? new ImagePoint(mCx + (wp.X - mCx) * cosF - (wp.Y - mCy) * sinF + dx,
                                 mCy + (wp.X - mCx) * sinF + (wp.Y - mCy) * cosF + dy)
                : wp;
            var (nom, distWorld, nx, ny) = ClosestPointOnDxf(aligned, evalEntities, normalFlips, yDown);
            if (!double.IsFinite(distWorld)) continue;
            var errX = aligned.X - nom.X; var errY = aligned.Y - nom.Y;
            var dotN = errX * nx + errY * ny;
            double sign;
            if (Math.Abs(dotN) > 1e-12)
                sign = dotN >= 0 ? 1.0 : -1.0;
            else
            {
                var outX = aligned.X - mCx; var outY = aligned.Y - mCy;
                sign = (errX * outX + errY * outY) >= 0 ? 1.0 : -1.0;
            }
            var signedDev = distWorld * sign;
            // Rotate local residual vector back by -dTheta into live world frame so whisker reflects pure shape error
            var vxW = bestFit ? errX * cosF + errY * sinF : errX;
            var vyW = bestFit ? -errX * sinF + errY * cosF : errY;

            var idx = evaluated.Count;
            evaluated.Add((rawPts[i], wp, vxW, vyW, signedDev));
            if (signedDev > maxPos) { maxPos = signedDev; worstPosIdx = idx; }
            if (signedDev < maxNeg) { maxNeg = signedDev; worstNegIdx = idx; }
            if (Math.Abs(signedDev) > maxAbs) maxAbs = Math.Abs(signedDev);
            if (hasZoneCheck && (signedDev < zoneLow || signedDev > zoneHigh)) totalNgCount++;
        }

        if (evaluated.Count < 6)
            throw new InvalidOperationException("无法将实测轮廓与 DXF 理论实体建立有效对应，请检查 DXF 叠加位置与缩放。");

        var profileVal = 2.0 * maxAbs; // ISO 1101 bilateral profile tolerance value

        // Downsample to ~100 display whiskers while guaranteeing worst positive & negative peaks are preserved
        var displayIndices = new SortedSet<int>();
        if (evaluated.Count <= 100)
        {
            for (var i = 0; i < evaluated.Count; i++) displayIndices.Add(i);
        }
        else
        {
            var step = (double)(evaluated.Count - 1) / 99.0;
            for (var k = 0; k < 100; k++) displayIndices.Add((int)Math.Round(k * step));
            if (worstPosIdx >= 0) displayIndices.Add(worstPosIdx);
            if (worstNegIdx >= 0) displayIndices.Add(worstNegIdx);
        }

        var whiskerPairs = new List<(ImagePoint Measured, double VecImgX, double VecImgY, double SignedDevWorld, double DevPx)>(displayIndices.Count);
        foreach (var idx in displayIndices)
        {
            var ev = evaluated[idx];
            double vxImg, vyImg;
            if (isCalibrated)
            {
                var tipImg = converter.ImageFromWorld([new ImagePoint(ev.EvalPt.X + ev.ResWorldX, ev.EvalPt.Y + ev.ResWorldY)])[0];
                vxImg = tipImg.X - ev.ImgPt.X;
                vyImg = tipImg.Y - ev.ImgPt.Y;
            }
            else
            {
                vxImg = ev.ResWorldX;
                vyImg = ev.ResWorldY;
            }
            var devPx = double.Hypot(vxImg, vyImg);
            whiskerPairs.Add((ev.ImgPt, vxImg, vyImg, ev.SignedDevWorld, devPx));
        }

        var maxPx = Math.Max(0.2, whiskerPairs.Max(p => p.DevPx));
        var whiskerGain = Math.Clamp(16.0 / maxPx, 2.0, 20.0);

        result.Value = profileVal;
        result.Unit = converter.Unit;
        result.ProfileMaxPositive = maxPos;
        result.ProfileMaxNegative = maxNeg;
        result.Geometry = [new ImagePoint(imgCx, imgCy)];
        result.DisplayContour = activeContours.OrderByDescending(c => c.Count).First();
        result.EdgePoints = whiskerPairs.Select(p => p.Measured).ToList();
        result.RejectedEdgePoints = DownsamplePoints(maskedOut, 80);
        result.Samples = whiskerPairs.Select(p => p.SignedDevWorld).ToList();
        result.EvaluatesEachSample = useAsymmetricZone;

        // Build color-coded exaggerated deviation whiskers (SampleGeometry + SampleResults)
        result.SampleGeometry = new List<List<ImagePoint>>(whiskerPairs.Count);
        result.SampleResults = new List<SampleResult>(whiskerPairs.Count);
        for (var i = 0; i < whiskerPairs.Count; i++)
        {
            var pr = whiskerPairs[i];
            var tip = new ImagePoint(pr.Measured.X + pr.VecImgX * whiskerGain, pr.Measured.Y + pr.VecImgY * whiskerGain);
            result.SampleGeometry.Add([pr.Measured, tip]);
            var ok = !hasZoneCheck || (pr.SignedDevWorld >= zoneLow && pr.SignedDevWorld <= zoneHigh);
            result.SampleResults.Add(new SampleResult
            {
                Index = i + 1,
                Value = pr.SignedDevWorld,
                LowerLimit = double.IsFinite(zoneLow) ? zoneLow : 0,
                UpperLimit = double.IsFinite(zoneHigh) ? zoneHigh : 0,
                HasLowerLimit = double.IsFinite(zoneLow),
                HasUpperLimit = double.IsFinite(zoneHigh),
                Verdict = hasZoneCheck ? (ok ? "OK" : "NG") : "OK"
            });
        }

        var fitTag = bestFit ? $"最佳匹配 (ΔX={dx:0.###}, ΔY={dy:0.###} {converter.Unit}, Δθ={dTheta * 180 / Math.PI:0.##}°)" : "固定叠加比对";
        result.EvaluationMethod = $"DXF 轮廓度比对 · {fitTag} · 全轮廓 {evaluated.Count} 点";
        result.Message = $"最大正偏 {maxPos:+0.####;-0.####;0} · 最大负偏 {maxNeg:+0.####;-0.####;0} {converter.Unit}" +
                         (hasZoneCheck ? $" · 超差 {totalNgCount}/{evaluated.Count} 点" : "");
    }

    private static void SolveBestFitProfileIcp(
        List<ImagePoint> fitSample,
        List<DxfEntity> evalEntities,
        double[] normalFlips,
        bool yDown,
        double mCx,
        double mCy,
        double worldPerPx,
        double warmCorrDist,
        double refineCorrDist,
        out double bestDx,
        out double bestDy,
        out double bestDTheta)
    {
        double dx = 0, dy = 0, dTheta = 0;
        bestDx = 0; bestDy = 0; bestDTheta = 0;
        var convStep = 1e-4 * worldPerPx;
        var bestScore = double.PositiveInfinity;
        var bestInliers = 0;

        static void ComposeRigidIncrement(
            ref double curDx, ref double curDy, ref double curTheta,
            double refCx, double refCy,
            double pivotX, double pivotY,
            double stepX, double stepY, double stepAng)
        {
            var c = Math.Cos(stepAng);
            var s = Math.Sin(stepAng);
            var vx = refCx + curDx - pivotX;
            var vy = refCy + curDy - pivotY;
            curDx = pivotX + vx * c - vy * s + stepX - refCx;
            curDy = pivotY + vx * s + vy * c + stepY - refCy;
            curTheta += stepAng;
        }

        double EvaluateFit(double cDx, double cDy, double cTheta, double gate, out int inlierCount)
        {
            var c = Math.Cos(cTheta);
            var s = Math.Sin(cTheta);
            double sumSq = 0;
            inlierCount = 0;
            foreach (var p in fitSample)
            {
                var tx = mCx + (p.X - mCx) * c - (p.Y - mCy) * s + cDx;
                var ty = mCy + (p.X - mCx) * s + (p.Y - mCy) * c + cDy;
                var (_, dist, _, _) = ClosestPointOnDxf(new ImagePoint(tx, ty), evalEntities, normalFlips, yDown);
                if (!double.IsFinite(dist) || dist > gate) continue;
                sumSq += dist * dist;
                inlierCount++;
            }
            return inlierCount > 0 ? Math.Sqrt(sumSq / inlierCount) : double.PositiveInfinity;
        }

        bestScore = EvaluateFit(0, 0, 0, warmCorrDist, out bestInliers);
        var corrT = new List<ImagePoint>(fitSample.Count);
        var corrQ = new List<ImagePoint>(fitSample.Count);
        var corrN = new List<(double Nx, double Ny)>(fitSample.Count);

        var forceWarmGate = false;
        for (var iter = 0; iter < 45; iter++)
        {
            var gate = (iter < 10 || forceWarmGate) ? warmCorrDist : refineCorrDist;
            corrT.Clear(); corrQ.Clear(); corrN.Clear();
            var cos = Math.Cos(dTheta);
            var sin = Math.Sin(dTheta);
            double sumTx = 0, sumTy = 0, sumQx = 0, sumQy = 0, sumSq = 0;

            foreach (var p in fitSample)
            {
                var tx = mCx + (p.X - mCx) * cos - (p.Y - mCy) * sin + dx;
                var ty = mCy + (p.X - mCx) * sin + (p.Y - mCy) * cos + dy;
                var (closest, dist, nx, ny) = ClosestPointOnDxf(new ImagePoint(tx, ty), evalEntities, normalFlips, yDown);
                if (!double.IsFinite(dist) || dist > gate) continue;
                corrT.Add(new ImagePoint(tx, ty));
                corrQ.Add(closest);
                corrN.Add((nx, ny));
                sumTx += tx; sumTy += ty;
                sumQx += closest.X; sumQy += closest.Y;
                sumSq += dist * dist;
            }

            var cnt = corrT.Count;
            if (cnt < 6)
            {
                if (!forceWarmGate && gate < warmCorrDist)
                {
                    forceWarmGate = true;
                    continue;
                }
                break;
            }

            var curRms = Math.Sqrt(sumSq / cnt);
            if (cnt >= bestInliers - 2 && curRms < bestScore)
            {
                bestScore = curRms;
                bestInliers = Math.Max(bestInliers, cnt);
                bestDx = dx; bestDy = dy; bestDTheta = dTheta;
            }

            var meanTx = sumTx / cnt;
            var meanTy = sumTy / cnt;
            double stepX, stepY, stepAng;

            var useKabsch = iter < 2 || (iter < 5 && curRms > 6.0 * worldPerPx);
            if (useKabsch)
            {
                // Exact centered 2D Procrustes / Kabsch step: decouples centroid translation from rotation
                var meanQx = sumQx / cnt;
                var meanQy = sumQy / cnt;
                double num = 0, den = 0;
                for (var i = 0; i < cnt; i++)
                {
                    var rtx = corrT[i].X - meanTx;
                    var rty = corrT[i].Y - meanTy;
                    var rqx = corrQ[i].X - meanQx;
                    var rqy = corrQ[i].Y - meanQy;
                    num += rtx * rqy - rty * rqx;
                    den += rtx * rqx + rty * rqy;
                }
                stepAng = Math.Clamp(Math.Atan2(num, den), -0.5, 0.5);
                stepX = meanQx - meanTx;
                stepY = meanQy - meanTy;
            }
            else
            {
                // Coupled 3x3 Point-to-Plane Gauss-Newton with weak isotropic Point-to-Point stabilizer
                const double pt2ptWeight = 0.02;
                double h00 = 1e-9, h01 = 0, h02 = 0, h11 = 1e-9, h12 = 0, h22 = 1e-9;
                double g0 = 0, g1 = 0, g2 = 0;

                for (var i = 0; i < cnt; i++)
                {
                    var rx = corrT[i].X - meanTx;
                    var ry = corrT[i].Y - meanTy;
                    var ex = corrQ[i].X - corrT[i].X;
                    var ey = corrQ[i].Y - corrT[i].Y;
                    var (nx, ny) = corrN[i];
                    var nLen = Math.Sqrt(nx * nx + ny * ny);
                    if (nLen > 0.5)
                    {
                        var j0 = nx;
                        var j1 = ny;
                        var j2 = rx * ny - ry * nx;
                        var b = ex * nx + ey * ny;
                        h00 += j0 * j0; h01 += j0 * j1; h02 += j0 * j2;
                        h11 += j1 * j1; h12 += j1 * j2;
                        h22 += j2 * j2;
                        g0 += j0 * b; g1 += j1 * b; g2 += j2 * b;
                    }
                    // Weak point-to-point stabilizer prevents free tangential drift on pure circles/lines
                    h00 += pt2ptWeight;
                    h11 += pt2ptWeight;
                    h02 += pt2ptWeight * (-ry);
                    h12 += pt2ptWeight * rx;
                    h22 += pt2ptWeight * (rx * rx + ry * ry);
                    g0 += pt2ptWeight * ex;
                    g1 += pt2ptWeight * ey;
                    g2 += pt2ptWeight * (rx * ey - ry * ex);
                }

                if (!TrySolve3x3(h00, h01, h02, h01, h11, h12, h02, h12, h22, g0, g1, g2, out stepX, out stepY, out stepAng))
                    break;
                stepAng = Math.Clamp(stepAng, -0.25, 0.25);
            }

            if (!double.IsFinite(stepX) || !double.IsFinite(stepY) || !double.IsFinite(stepAng))
                break;

            double candDx = dx, candDy = dy, candTheta = dTheta;
            ComposeRigidIncrement(ref candDx, ref candDy, ref candTheta, mCx, mCy, meanTx, meanTy, stepX, stepY, stepAng);

            // Backtracking guard ensures monotonic convergence even near sharp corners
            var candRms = EvaluateFit(candDx, candDy, candTheta, gate, out var candInliers);
            if (candInliers < 6 || candRms > curRms * 1.05 + 1e-6 * worldPerPx)
            {
                candDx = dx; candDy = dy; candTheta = dTheta;
                ComposeRigidIncrement(ref candDx, ref candDy, ref candTheta, mCx, mCy, meanTx, meanTy, stepX * 0.5, stepY * 0.5, stepAng * 0.5);
                candRms = EvaluateFit(candDx, candDy, candTheta, gate, out candInliers);
            }

            dx = candDx; dy = candDy; dTheta = candTheta;
            if (candInliers >= bestInliers - 2 && candRms < bestScore)
            {
                bestScore = candRms;
                bestInliers = Math.Max(bestInliers, candInliers);
                bestDx = dx; bestDy = dy; bestDTheta = dTheta;
            }

            if (Math.Abs(stepX) < convStep && Math.Abs(stepY) < convStep && Math.Abs(stepAng) < 1e-6)
                break;
        }
    }

    private static bool TrySolve3x3(
        double a00, double a01, double a02,
        double a10, double a11, double a12,
        double a20, double a21, double a22,
        double b0, double b1, double b2,
        out double x0, out double x1, out double x2)
    {
        x0 = x1 = x2 = 0;
        var m = new double[3, 4]
        {
            { a00, a01, a02, b0 },
            { a10, a11, a12, b1 },
            { a20, a21, a22, b2 }
        };

        for (var col = 0; col < 3; col++)
        {
            var pivot = col;
            var maxAbs = Math.Abs(m[col, col]);
            for (var row = col + 1; row < 3; row++)
            {
                var v = Math.Abs(m[row, col]);
                if (v > maxAbs) { maxAbs = v; pivot = row; }
            }
            if (!double.IsFinite(maxAbs) || maxAbs < 1e-14) return false;
            if (pivot != col)
            {
                for (var k = col; k < 4; k++)
                    (m[col, k], m[pivot, k]) = (m[pivot, k], m[col, k]);
            }
            var diag = m[col, col];
            for (var row = col + 1; row < 3; row++)
            {
                var factor = m[row, col] / diag;
                for (var k = col + 1; k < 4; k++)
                    m[row, k] -= factor * m[col, k];
            }
        }

        x2 = m[2, 3] / m[2, 2];
        x1 = (m[1, 3] - m[1, 2] * x2) / m[1, 1];
        x0 = (m[0, 3] - m[0, 1] * x1 - m[0, 2] * x2) / m[0, 0];
        return double.IsFinite(x0) && double.IsFinite(x1) && double.IsFinite(x2);
    }

    private static List<DxfEntity> BuildWorldSpaceNominalDxfEntities(
        DxfDocument doc,
        CadOverlaySettings cad,
        List<DxfEntity> refEntities,
        MeasurementProgram program,
        Func<double, double, ImagePoint> transform,
        WorldConverter converter,
        int width,
        int height)
    {
        var refWorld = TransformRawDxfDirectlyToWorld(doc, cad, converter);
        if (refWorld.Count == 0)
            refWorld = ConvertDxfEntitiesToWorld(refEntities, converter);
        if (refWorld.Count == 0) return refWorld;

        // Determine reference anchor in reference image coordinates
        double anchorX, anchorY;
        if (program.Template.Enabled && double.IsFinite(program.Template.ReferenceX) && double.IsFinite(program.Template.ReferenceY))
        {
            anchorX = program.Template.ReferenceX;
            anchorY = program.Template.ReferenceY;
        }
        else
        {
            var (cx, cy, _) = ComputeEntitiesCentroidAndSpan(refEntities);
            anchorX = cx;
            anchorY = cy;
        }

        var step = 20.0;
        var sxDir = anchorX + step < width - 1 ? step : -step;
        var syDir = anchorY + step < height - 1 ? step : -step;
        var r0 = new ImagePoint(anchorX, anchorY);
        var r1 = new ImagePoint(anchorX + sxDir, anchorY);
        var r2 = new ImagePoint(anchorX, anchorY + syDir);
        var l0 = transform(r0.X, r0.Y);
        var l1 = transform(r1.X, r1.Y);
        var l2 = transform(r2.X, r2.Y);

        // Identity transform (fixed pose / template disabled): return reference world DXF verbatim
        if (Distance(r0, l0) < 1e-6 && Distance(r1, l1) < 1e-6 && Distance(r2, l2) < 1e-6)
            return refWorld;

        var wPts = converter.Convert([r0, r1, r2, l0, l1, l2]);
        var wr0 = wPts[0]; var wr1 = wPts[1]; var wr2 = wPts[2];
        var wl0 = wPts[3]; var wl1 = wPts[4]; var wl2 = wPts[5];

        // Pure world-space 2D rigid rotation from unitized local axes (eliminates local distortion scale bias)
        var dr1x = wr1.X - wr0.X; var dr1y = wr1.Y - wr0.Y;
        var dr2x = wr2.X - wr0.X; var dr2y = wr2.Y - wr0.Y;
        var dl1x = wl1.X - wl0.X; var dl1y = wl1.Y - wl0.Y;
        var dl2x = wl2.X - wl0.X; var dl2y = wl2.Y - wl0.Y;
        var nr1 = Math.Sqrt(dr1x * dr1x + dr1y * dr1y);
        var nr2 = Math.Sqrt(dr2x * dr2x + dr2y * dr2y);
        var nl1 = Math.Sqrt(dl1x * dl1x + dl1y * dl1y);
        var nl2 = Math.Sqrt(dl2x * dl2x + dl2y * dl2y);
        double worldDeltaRad = 0;
        if (nr1 > 1e-9 && nr2 > 1e-9 && nl1 > 1e-9 && nl2 > 1e-9)
        {
            dr1x /= nr1; dr1y /= nr1; dr2x /= nr2; dr2y /= nr2;
            dl1x /= nl1; dl1y /= nl1; dl2x /= nl2; dl2y /= nl2;
            var cosSum = dr1x * dl1x + dr1y * dl1y + dr2x * dl2x + dr2y * dl2y;
            var sinSum = dr1x * dl1y - dr1y * dl1x + dr2x * dl2y - dr2y * dl2x;
            worldDeltaRad = Math.Atan2(sinSum, cosSum);
        }

        return RigidTransformWorldEntities(refWorld, wr0, wl0, worldDeltaRad);
    }

    /// <summary>
    /// B1-17: Transforms raw CAD nominal entities directly into undistorted Euclidean world coordinates
    /// using only a single anchor point + local orthonormal world basis (eliminating lens distortion warp
    /// of straight nominal lines and circular radii).
    /// </summary>
    private static List<DxfEntity> TransformRawDxfDirectlyToWorld(DxfDocument doc, CadOverlaySettings cad, WorldConverter converter)
    {
        var rawEntities = doc.Entities.Where(e => !DxfImporter.IsLayerExcluded(e.Layer, cad.ExcludedLayers)).ToList();
        if (rawEntities.Count == 0) return [];

        var (cadCx, cadCy, cadSpan) = ComputeEntitiesCentroidAndSpan(rawEntities);
        var probeCad = Math.Clamp(cadSpan * 0.05, 0.25, 10.0);
        var p0Img = DxfImporter.TransformPoint(cadCx, cadCy, cad);
        var pxImg = DxfImporter.TransformPoint(cadCx + probeCad, cadCy, cad);
        var pyImg = DxfImporter.TransformPoint(cadCx, cadCy + probeCad, cad);

        var wPts = converter.Convert([p0Img, pxImg, pyImg]);
        var w0 = wPts[0];
        var wx = wPts[1];
        var wy = wPts[2];

        var vxX = wx.X - w0.X; var vxY = wx.Y - w0.Y;
        var vyX = wy.X - w0.X; var vyY = wy.Y - w0.Y;
        var lenX = Math.Sqrt(vxX * vxX + vxY * vxY);
        var lenY = Math.Sqrt(vyX * vyX + vyY * vyY);
        if (!double.IsFinite(lenX) || !double.IsFinite(lenY) || lenX < 1e-9 || lenY < 1e-9)
            return [];

        // Orthonormalize local CAD axes in world space (preserves reflection/handedness cleanly)
        var uxX = vxX / lenX; var uxY = vxY / lenX;
        var crossZ = uxX * (vyY / lenY) - uxY * (vyX / lenY);
        var hand = crossZ >= 0 ? 1.0 : -1.0;
        var uyX = -hand * uxY;
        var uyY = hand * uxX;

        // Compute Euclidean CAD->World scale; snap within 3% of 1.0 to exact 1:1 nominal mm (prevents barrel-distortion scale bias)
        var rawScale = 0.5 * (lenX + lenY) / probeCad;
        var worldScale = Math.Abs(rawScale - 1.0) < 0.03 ? 1.0 : rawScale;
        var rotDeg = Math.Atan2(uxY, uxX) * 180.0 / Math.PI;

        ImagePoint MapCadToWorld(double x, double y)
        {
            var dx = (x - cadCx) * worldScale;
            var dy = (y - cadCy) * worldScale;
            return new ImagePoint(
                w0.X + dx * uxX + dy * uyX,
                w0.Y + dx * uxY + dy * uyY);
        }

        static double Norm360(double d) { d %= 360.0; return d < 0 ? d + 360.0 : d; }

        var list = new List<DxfEntity>(rawEntities.Count);
        foreach (var e in rawEntities)
        {
            if (e.Kind == "line")
            {
                var p1 = MapCadToWorld(e.X1, e.Y1);
                var p2 = MapCadToWorld(e.X2, e.Y2);
                list.Add(new DxfEntity { Kind = "line", Layer = e.Layer, X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y });
            }
            else if (e.Kind == "circle" && e.Radius > 0)
            {
                var c = MapCadToWorld(e.X1, e.Y1);
                list.Add(new DxfEntity { Kind = "circle", Layer = e.Layer, X1 = c.X, Y1 = c.Y, Radius = e.Radius * worldScale });
            }
            else if (e.Kind == "arc" && e.Radius > 0)
            {
                var c = MapCadToWorld(e.X1, e.Y1);
                double sDeg, eDeg;
                if (hand >= 0)
                {
                    sDeg = Norm360(e.StartAngleDeg + rotDeg);
                    eDeg = Norm360(e.EndAngleDeg + rotDeg);
                }
                else
                {
                    sDeg = Norm360(rotDeg - e.EndAngleDeg);
                    eDeg = Norm360(rotDeg - e.StartAngleDeg);
                }
                list.Add(new DxfEntity
                {
                    Kind = "arc", Layer = e.Layer, X1 = c.X, Y1 = c.Y, Radius = e.Radius * worldScale,
                    StartAngleDeg = sDeg, EndAngleDeg = eDeg
                });
            }
            else if (e.Vertices.Count >= 2)
            {
                list.Add(new DxfEntity
                {
                    Kind = "polyline", Layer = e.Layer, Closed = e.Closed,
                    Vertices = e.Vertices.Select(v => MapCadToWorld(v.X, v.Y)).ToList()
                });
            }
        }
        return list;
    }

    private static List<DxfEntity> RigidTransformWorldEntities(
        List<DxfEntity> worldEntities,
        ImagePoint refOrigin,
        ImagePoint liveOrigin,
        double deltaRad)
    {
        var cos = Math.Cos(deltaRad);
        var sin = Math.Sin(deltaRad);
        var deltaDeg = deltaRad * 180.0 / Math.PI;
        ImagePoint Map(double x, double y)
        {
            var dx = x - refOrigin.X;
            var dy = y - refOrigin.Y;
            return new ImagePoint(
                liveOrigin.X + dx * cos - dy * sin,
                liveOrigin.Y + dx * sin + dy * cos);
        }

        var list = new List<DxfEntity>(worldEntities.Count);
        foreach (var e in worldEntities)
        {
            if (e.Kind == "line")
            {
                var p1 = Map(e.X1, e.Y1);
                var p2 = Map(e.X2, e.Y2);
                list.Add(new DxfEntity { Kind = "line", Layer = e.Layer, X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y });
            }
            else if (e.Kind == "circle")
            {
                var c = Map(e.X1, e.Y1);
                list.Add(new DxfEntity { Kind = "circle", Layer = e.Layer, X1 = c.X, Y1 = c.Y, Radius = e.Radius });
            }
            else if (e.Kind == "arc")
            {
                var c = Map(e.X1, e.Y1);
                list.Add(new DxfEntity
                {
                    Kind = "arc", Layer = e.Layer, X1 = c.X, Y1 = c.Y, Radius = e.Radius,
                    StartAngleDeg = e.StartAngleDeg + deltaDeg, EndAngleDeg = e.EndAngleDeg + deltaDeg
                });
            }
            else if (e.Vertices.Count >= 2)
            {
                list.Add(new DxfEntity
                {
                    Kind = "polyline", Layer = e.Layer, Closed = e.Closed,
                    Vertices = e.Vertices.Select(v => Map(v.X, v.Y)).ToList()
                });
            }
        }
        return list;
    }

    private static List<DxfEntity> ConvertDxfEntitiesToWorld(List<DxfEntity> imageEntities, WorldConverter converter)
    {
        var list = new List<DxfEntity>(imageEntities.Count);
        foreach (var e in imageEntities)
        {
            if (e.Kind == "line")
            {
                var pts = converter.Convert([new(e.X1, e.Y1), new(e.X2, e.Y2)]);
                list.Add(new DxfEntity { Kind = "line", Layer = e.Layer, X1 = pts[0].X, Y1 = pts[0].Y, X2 = pts[1].X, Y2 = pts[1].Y });
            }
            else if (e.Kind == "circle" && e.Radius > 0)
            {
                // Sample 12 perimeter points and fit world circle algebraically so mild distortion at reference pose stays exact
                const int samples = 12;
                var imgRing = new List<ImagePoint>(samples);
                for (var k = 0; k < samples; k++)
                {
                    var ang = Math.Tau * k / samples;
                    imgRing.Add(new ImagePoint(e.X1 + e.Radius * Math.Cos(ang), e.Y1 - e.Radius * Math.Sin(ang)));
                }
                var wRing = converter.Convert(imgRing);
                var mx = wRing.Average(p => p.X);
                var my = wRing.Average(p => p.Y);
                double sUU = 0, sUV = 0, sVV = 0, sU = 0, sV = 0, sUR = 0, sVR = 0, sR = 0;
                foreach (var p in wRing)
                {
                    var u = p.X - mx; var v = p.Y - my;
                    var rhs = u * u + v * v;
                    sUU += u * u; sUV += u * v; sVV += v * v;
                    sU += u; sV += v;
                    sUR += u * rhs; sVR += v * rhs; sR += rhs;
                }
                ImagePoint c;
                double r;
                if (TrySolve3x3(sUU, sUV, sU, sUV, sVV, sV, sU, sV, samples, sUR, sVR, sR, out var a2, out var b2, out _))
                {
                    c = new ImagePoint(mx + 0.5 * a2, my + 0.5 * b2);
                    r = wRing.Average(p => Distance(c, p));
                }
                else
                {
                    c = converter.Convert([new(e.X1, e.Y1)])[0];
                    r = wRing.Average(p => Distance(c, p));
                }
                if (double.IsFinite(r) && r > 1e-9)
                    list.Add(new DxfEntity { Kind = "circle", Layer = e.Layer, X1 = c.X, Y1 = c.Y, Radius = r });
            }
            else if (e.Kind == "arc" && e.Radius > 0)
            {
                var sImg = e.StartAngleDeg; var eImg = e.EndAngleDeg;
                while (eImg <= sImg) eImg += 360.0;
                var mImg = 0.5 * (sImg + eImg);
                ImagePoint OnImgArc(double deg) => new(e.X1 + e.Radius * Math.Cos(deg * Math.PI / 180.0), e.Y1 - e.Radius * Math.Sin(deg * Math.PI / 180.0));
                var pts = converter.Convert([new(e.X1, e.Y1), OnImgArc(sImg), OnImgArc(mImg), OnImgArc(eImg)]);
                var c = pts[0];
                var r = (Distance(c, pts[1]) + Distance(c, pts[2]) + Distance(c, pts[3])) / 3.0;
                if (double.IsFinite(r) && r > 1e-9)
                {
                    static double Norm360(double d) { d %= 360.0; return d < 0 ? d + 360.0 : d; }
                    var a1 = Norm360(Math.Atan2(pts[1].Y - c.Y, pts[1].X - c.X) * 180.0 / Math.PI);
                    var a2 = Norm360(Math.Atan2(pts[2].Y - c.Y, pts[2].X - c.X) * 180.0 / Math.PI);
                    var a3 = Norm360(Math.Atan2(pts[3].Y - c.Y, pts[3].X - c.X) * 180.0 / Math.PI);
                    var (sDeg, enDeg) = Norm360(a2 - a1) <= Norm360(a3 - a1) ? (a1, a3) : (a3, a1);
                    list.Add(new DxfEntity { Kind = "arc", Layer = e.Layer, X1 = c.X, Y1 = c.Y, Radius = r, StartAngleDeg = sDeg, EndAngleDeg = enDeg });
                }
            }
            else if (e.Vertices.Count >= 2)
            {
                var wVerts = converter.Convert(e.Vertices).ToList();
                list.Add(new DxfEntity { Kind = "polyline", Layer = e.Layer, Closed = e.Closed, Vertices = wVerts });
            }
        }
        return list;
    }

    private static List<DxfEntity> TransformDxfEntities(List<DxfEntity> entities, Func<double, double, ImagePoint> transform)
    {
        var list = new List<DxfEntity>(entities.Count);
        foreach (var e in entities)
        {
            if (e.Kind == "line")
            {
                var p1 = transform(e.X1, e.Y1); var p2 = transform(e.X2, e.Y2);
                list.Add(new DxfEntity { Kind = "line", Layer = e.Layer, X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y });
            }
            else if (e.Kind is "circle" or "arc")
            {
                var c = transform(e.X1, e.Y1);
                var pRx = transform(e.X1 + e.Radius, e.Y1);
                var pRy = transform(e.X1, e.Y1 + e.Radius);
                var rad = 0.5 * (Distance(c, pRx) + Distance(c, pRy));
                var rot = Math.Atan2(c.Y - pRx.Y, pRx.X - c.X) * 180.0 / Math.PI;
                list.Add(new DxfEntity
                {
                    Kind = e.Kind, Layer = e.Layer, X1 = c.X, Y1 = c.Y, Radius = rad,
                    StartAngleDeg = e.StartAngleDeg + rot, EndAngleDeg = e.EndAngleDeg + rot
                });
            }
            else if (e.Vertices.Count >= 2)
            {
                list.Add(new DxfEntity { Kind = "polyline", Layer = e.Layer, Closed = e.Closed, Vertices = e.Vertices.Select(v => transform(v.X, v.Y)).ToList() });
            }
        }
        return list;
    }

    private static (double Cx, double Cy, double Span) ComputeEntitiesCentroidAndSpan(List<DxfEntity> entities)
    {
        double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
        double sumX = 0, sumY = 0;
        var count = 0;
        void Add(double x, double y)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y)) return;
            if (x < minX) minX = x; if (x > maxX) maxX = x;
            if (y < minY) minY = y; if (y > maxY) maxY = y;
            sumX += x; sumY += y; count++;
        }
        foreach (var e in entities)
        {
            if (e.Kind == "line")
            {
                Add(e.X1, e.Y1); Add(e.X2, e.Y2);
            }
            else if (e.Kind is "circle" or "arc")
            {
                Add(e.X1 - e.Radius, e.Y1); Add(e.X1 + e.Radius, e.Y1);
                Add(e.X1, e.Y1 - e.Radius); Add(e.X1, e.Y1 + e.Radius);
            }
            else
            {
                foreach (var v in e.Vertices) Add(v.X, v.Y);
            }
        }
        if (count == 0) return (0, 0, 1.0);
        return (sumX / count, sumY / count, Math.Max(maxX - minX, maxY - minY));
    }

    /// <summary>
    /// F-P1-04: Precomputes consistent outward normal orientation (+1 / -1) for every DXF entity:
    /// closed polylines and stitched closed loops of LINE/open-POLYLINE entities are oriented outward
    /// via Shoelace signed area; remaining open entities are oriented away from the nominal centroid.
    /// </summary>
    private static double[] PrecomputeEntityNormalFlips(List<DxfEntity> entities)
    {
        var flips = new double[entities.Count];
        Array.Fill(flips, 1.0);
        if (entities.Count == 0) return flips;

        var (nomCx, nomCy, span) = ComputeEntitiesCentroidAndSpan(entities);
        var tol = Math.Max(1e-5, span * 1e-4);

        static double ShoelaceArea2(IReadOnlyList<ImagePoint> pts)
        {
            double area2 = 0;
            for (var i = 0; i < pts.Count; i++)
            {
                var v1 = pts[i];
                var v2 = pts[(i + 1) % pts.Count];
                area2 += v1.X * v2.Y - v2.X * v1.Y;
            }
            return area2;
        }

        // Collect chainable LINE and open POLYLINE entities for closed-loop detection
        var chainable = new List<(int EntityIdx, List<ImagePoint> Verts)>();
        var oriented = new bool[entities.Count];

        for (var i = 0; i < entities.Count; i++)
        {
            var e = entities[i];
            if (e.Kind == "line")
            {
                var a = new ImagePoint(e.X1, e.Y1);
                var b = new ImagePoint(e.X2, e.Y2);
                if (Distance(a, b) > 1e-9)
                    chainable.Add((i, [a, b]));
            }
            else if (e.Kind != "circle" && e.Kind != "arc" && e.Vertices.Count >= 2)
            {
                var isExplicitlyClosed = e.Closed || Distance(e.Vertices[0], e.Vertices[^1]) <= tol;
                if (isExplicitlyClosed && e.Vertices.Count >= 3)
                {
                    var area2 = ShoelaceArea2(e.Vertices);
                    if (Math.Abs(area2) > 1e-9)
                    {
                        flips[i] = area2 > 0 ? -1.0 : 1.0;
                        oriented[i] = true;
                    }
                }
                else
                {
                    chainable.Add((i, e.Vertices));
                }
            }
        }

        // Trace closed loops formed by LINE / open POLYLINE entities regardless of CAD drawing direction
        var usedInLoop = new bool[chainable.Count];
        for (var start = 0; start < chainable.Count; start++)
        {
            if (usedInLoop[start]) continue;

            var chain = new List<(int ChainIdx, int Dir)> { (start, 1) };
            var inCurrent = new HashSet<int> { start };
            var loopStartPt = chainable[start].Verts[0];
            var curTip = chainable[start].Verts[^1];
            var closedLoop = false;

            while (true)
            {
                if (chain.Count >= 2 && Distance(curTip, loopStartPt) <= tol)
                {
                    closedLoop = true;
                    break;
                }

                var bestNext = -1;
                var bestDir = 1;
                var bestDist = tol;
                for (var c = 0; c < chainable.Count; c++)
                {
                    if (usedInLoop[c] || inCurrent.Contains(c)) continue;
                    var vs = chainable[c].Verts;
                    var dStart = Distance(curTip, vs[0]);
                    if (dStart <= bestDist)
                    {
                        bestDist = dStart; bestNext = c; bestDir = 1;
                    }
                    var dEnd = Distance(curTip, vs[^1]);
                    if (dEnd <= bestDist)
                    {
                        bestDist = dEnd; bestNext = c; bestDir = -1;
                    }
                }

                if (bestNext < 0) break;
                chain.Add((bestNext, bestDir));
                inCurrent.Add(bestNext);
                var nextVerts = chainable[bestNext].Verts;
                curTip = bestDir > 0 ? nextVerts[^1] : nextVerts[0];
            }

            if (!closedLoop) continue;

            var loopVerts = new List<ImagePoint>();
            foreach (var (cIdx, dir) in chain)
            {
                var vs = chainable[cIdx].Verts;
                if (dir > 0)
                {
                    for (var k = 0; k < vs.Count - 1; k++) loopVerts.Add(vs[k]);
                }
                else
                {
                    for (var k = vs.Count - 1; k >= 1; k--) loopVerts.Add(vs[k]);
                }
            }
            if (loopVerts.Count < 3) continue;

            var area2 = ShoelaceArea2(loopVerts);
            if (Math.Abs(area2) <= 1e-9) continue;
            var loopFlip = area2 > 0 ? -1.0 : 1.0;

            foreach (var (cIdx, dir) in chain)
            {
                usedInLoop[cIdx] = true;
                var eIdx = chainable[cIdx].EntityIdx;
                flips[eIdx] = dir > 0 ? loopFlip : -loopFlip;
                oriented[eIdx] = true;
            }
        }

        // Orient any remaining open LINE / open POLYLINE away from the nominal profile centroid
        for (var i = 0; i < entities.Count; i++)
        {
            if (oriented[i]) continue;
            var e = entities[i];
            double dotSum = 0;
            if (e.Kind == "line")
            {
                var dx = e.X2 - e.X1; var dy = e.Y2 - e.Y1;
                var mx = 0.5 * (e.X1 + e.X2) - nomCx;
                var my = 0.5 * (e.Y1 + e.Y2) - nomCy;
                dotSum = mx * (-dy) + my * dx;
            }
            else if (e.Kind != "circle" && e.Kind != "arc" && e.Vertices.Count >= 2)
            {
                for (var k = 1; k < e.Vertices.Count; k++)
                {
                    var a = e.Vertices[k - 1]; var b = e.Vertices[k];
                    var dx = b.X - a.X; var dy = b.Y - a.Y;
                    var mx = 0.5 * (a.X + b.X) - nomCx;
                    var my = 0.5 * (a.Y + b.Y) - nomCy;
                    dotSum += mx * (-dy) + my * dx;
                }
            }
            if (Math.Abs(dotSum) > 1e-9)
                flips[i] = dotSum >= 0 ? 1.0 : -1.0;
        }

        return flips;
    }

    private static (ImagePoint Closest, double Dist, double NormalX, double NormalY) ClosestPointOnDxf(
        ImagePoint p, List<DxfEntity> entities, double[] normalFlips, bool yDown)
    {
        var bestPt = p;
        var bestDist = double.PositiveInfinity;
        double bestNx = 0, bestNy = 0;

        void TestSegment(ImagePoint a, ImagePoint b, double normalFlip)
        {
            var dx = b.X - a.X; var dy = b.Y - a.Y;
            var lenSq = dx * dx + dy * dy;
            ImagePoint q;
            double nx = 0, ny = 0;
            if (lenSq <= 1e-12)
            {
                q = a;
            }
            else
            {
                var t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0, 1);
                q = new ImagePoint(a.X + t * dx, a.Y + t * dy);
                var invLen = normalFlip / Math.Sqrt(lenSq);
                nx = -dy * invLen;
                ny = dx * invLen;
            }
            var d = Distance(p, q);
            if (d < bestDist) { bestDist = d; bestPt = q; bestNx = nx; bestNy = ny; }
        }

        for (var ei = 0; ei < entities.Count; ei++)
        {
            var e = entities[ei];
            var entityFlip = ei < normalFlips.Length ? normalFlips[ei] : 1.0;
            if (e.Kind == "line")
            {
                TestSegment(new(e.X1, e.Y1), new(e.X2, e.Y2), entityFlip);
            }
            else if (e.Kind == "circle" && e.Radius > 0)
            {
                var dx = p.X - e.X1; var dy = p.Y - e.Y1;
                var dC = Math.Sqrt(dx * dx + dy * dy);
                double nx = dC > 1e-9 ? dx / dC : 1.0;
                double ny = dC > 1e-9 ? dy / dC : 0.0;
                var q = new ImagePoint(e.X1 + nx * e.Radius, e.Y1 + ny * e.Radius);
                var d = Distance(p, q);
                if (d < bestDist) { bestDist = d; bestPt = q; bestNx = nx; bestNy = ny; }
            }
            else if (e.Kind == "arc" && e.Radius > 0)
            {
                var ang = (yDown ? Math.Atan2(e.Y1 - p.Y, p.X - e.X1) : Math.Atan2(p.Y - e.Y1, p.X - e.X1)) * 180.0 / Math.PI;
                var s = e.StartAngleDeg; var en = e.EndAngleDeg;
                while (en <= s) en += 360.0;
                while (ang < s) ang += 360.0;
                while (ang >= s + 360.0) ang -= 360.0;
                double clamped = ang <= en ? ang : (Math.Min(Math.Abs(ang - en), Math.Abs(ang - 360.0 - s)) == Math.Abs(ang - en) ? en : s);
                var rad = clamped * Math.PI / 180.0;
                var nx = Math.Cos(rad);
                var ny = yDown ? -Math.Sin(rad) : Math.Sin(rad);
                var q = new ImagePoint(e.X1 + e.Radius * nx, e.Y1 + e.Radius * ny);
                var d = Distance(p, q);
                if (d < bestDist) { bestDist = d; bestPt = q; bestNx = nx; bestNy = ny; }
            }
            else if (e.Vertices.Count >= 2)
            {
                for (var i = 1; i < e.Vertices.Count; i++)
                    TestSegment(e.Vertices[i - 1], e.Vertices[i], entityFlip);
                if (e.Closed && e.Vertices.Count >= 3)
                    TestSegment(e.Vertices[^1], e.Vertices[0], entityFlip);
            }
        }
        return (bestPt, bestDist, bestNx, bestNy);
    }
}
