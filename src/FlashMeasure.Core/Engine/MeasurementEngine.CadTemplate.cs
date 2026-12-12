using System.Globalization;
using QiVision;
using O = QiVision.QOperatorSet;
using static FlashMeasure.Core.QiVisionSession;

namespace FlashMeasure.Core;

public sealed record CadAutoAlignResult(
    CadOverlaySettings AlignedSettings,
    double Score,
    double MatchedX,
    double MatchedY,
    double MatchedAngleDegrees,
    double MatchedScaleFactor,
    string Message);

public sealed record CadTemplateTrainResult(
    string ModelPath,
    double ReferenceX,
    double ReferenceY,
    double ReferenceAngle,
    int ContourCount,
    string Metric,
    int NumLevels,
    double? ReferenceVerifyScore,
    double? ReferenceVerifyOffsetPx,
    double? ReferenceVerifyAngleDegrees,
    string Message);

public sealed partial class MeasurementEngine
{
    /// <summary>
    /// Computes physical pixels-per-world-unit (e.g. px/mm) from an active calibration so CAD DXF files
    /// in mm can initialize directly at true physical scale. Returns null when uncalibrated.
    /// </summary>
    public static double? TryComputeCalibratedPixelsPerUnit(CalibrationSettings? calibration)
    {
        if (calibration is null || string.IsNullOrWhiteSpace(calibration.Method) || calibration.Method == "none")
            return null;
        try
        {
            using var conv = new WorldConverter(calibration);
            var cx = calibration.ImageWidth > 0 ? calibration.ImageWidth * 0.5 : 320.0;
            var cy = calibration.ImageHeight > 0 ? calibration.ImageHeight * 0.5 : 240.0;
            const double probePx = 100.0;
            var pts = conv.Convert([new(cx, cy), new(cx + probePx, cy), new(cx, cy + probePx)]);
            var wx = double.Hypot(pts[1].X - pts[0].X, pts[1].Y - pts[0].Y);
            var wy = double.Hypot(pts[2].X - pts[0].X, pts[2].Y - pts[0].Y);
            var avgWorld = 0.5 * (wx + wy);
            if (!double.IsFinite(avgWorld) || avgWorld <= 1e-9) return null;
            var pxPerUnit = probePx / avgWorld;
            return double.IsFinite(pxPerUnit) && pxPerUnit > 1e-6 ? pxPerUnit : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Loads a DXF document using the semantic ASCII parser and automatically falls back to the native
    /// XLD DXF reader for advanced CAD entities (SPLINE / ELLIPSE / INSERT / polyline bulge arcs).
    /// </summary>
    public Task<DxfDocument> LoadDxfDocumentAsync(string dxfPath) => Schedule(() => LoadDxfDocumentSync(dxfPath));

    private static DxfDocument LoadDxfDocumentSync(string dxfPath)
    {
        if (string.IsNullOrWhiteSpace(dxfPath) || !File.Exists(dxfPath))
            throw new FileNotFoundException("DXF 文件不存在。", dxfPath);
        var full = Path.GetFullPath(dxfPath);

        var hasAdvanced = DxfImporter.ContainsAdvancedDxfEntities(full);
        if (!hasAdvanced)
        {
            try { return DxfImporter.Parse(full); }
            catch (InvalidDataException) { }
        }

        // F-P1-02: Hybrid loader preserves exact analytic standard entities (CIRCLE/ARC/LINE/non-bulge POLYLINE)
        // with their true DXF layer names, and tessellates ONLY advanced entities (SPLINE/ELLIPSE/INSERT/bulge)
        // per layer with fine adaptive chord tolerance (0.001–0.01 DXF units) instead of coarse 0.2 + "CAD_XLD".
        DxfDocument? doc = null;
        try { doc = DxfImporter.ParseStandardOnly(full); }
        catch { doc = null; }

        double approxErr = 0.005;
        if (doc is not null && doc.Entities.Count > 0)
        {
            var span = Math.Max(doc.MaxX - doc.MinX, doc.MaxY - doc.MinY);
            if (double.IsFinite(span) && span > 1e-6)
                approxErr = Math.Clamp(span * 1e-4, 0.001, 0.01);
        }

        static void AppendContoursAsLayer(QContourArray contours, string layerName, List<DxfEntity> target)
        {
            for (var i = 0; i < contours.Count; i++)
            {
                using var c = contours.Get(i);
                O.GetContourXld(c, out var rows, out var cols);
                using (rows) using (cols)
                {
                    if (rows.Count < 2) continue;
                    var verts = new List<ImagePoint>(rows.Count);
                    for (var k = 0; k < rows.Count; k++)
                    {
                        var x = cols.GetDouble(k);
                        var y = rows.GetDouble(k);
                        if (double.IsFinite(x) && double.IsFinite(y))
                            verts.Add(new ImagePoint(x, y));
                    }
                    if (verts.Count < 2) continue;
                    var closed = double.Hypot(verts[0].X - verts[^1].X, verts[0].Y - verts[^1].Y) < 1e-4;
                    target.Add(new DxfEntity { Kind = "polyline", Layer = layerName, Vertices = verts, Closed = closed });
                }
            }
        }

        if (doc is not null)
        {
            var tempDir = Path.Combine(GetAsciiTempDirectory("FlashMeasure", "dxf-adv"), Guid.NewGuid().ToString("N"));
            try
            {
                var perLayerAdvanced = DxfImporter.WriteAdvancedEntitiesByLayer(full, tempDir);
                foreach (var (layerName, layerFile) in perLayerAdvanced)
                {
                    using var advContours = ReadNativeDxfContours(layerFile, approxErr);
                    AppendContoursAsLayer(advContours, layerName, doc.Entities);
                }
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    try { Directory.Delete(tempDir, recursive: true); } catch { }
            }

            if (doc.Entities.Count > 0)
            {
                DxfImporter.RebuildLayers(doc);
                DxfImporter.ComputeBounds(doc);
                return doc;
            }
        }

        // Fallback (e.g. non-standard DXF structure): read full file with fine tolerance
        using var nativeContours = ReadNativeDxfContours(full, maxApproxError: approxErr);
        var fallbackDoc = new DxfDocument { FilePath = full };
        AppendContoursAsLayer(nativeContours, "CAD_XLD", fallbackDoc.Entities);
        if (fallbackDoc.Entities.Count == 0)
            throw new InvalidDataException("DXF 文件中未解析到任何有效几何轮廓。");

        if (doc is not null)
            fallbackDoc.Annotations.AddRange(doc.Annotations);
        DxfImporter.RebuildLayers(fallbackDoc);
        DxfImporter.ComputeBounds(fallbackDoc);
        return fallbackDoc;
    }

    /// <summary>
    /// Automatically locates a DXF CAD drawing inside a real camera/reference image using native XLD
    /// shape-model matching (supporting 360° rotation and optional scale search), returning exact aligned
    /// CadOverlaySettings.
    /// </summary>
    public Task<CadAutoAlignResult> AlignDxfToImageAsync(
        string dxfPath,
        string imagePath,
        CadOverlaySettings initialSettings,
        bool allowScaleSearch = true,
        double scaleMinFactor = 0.75,
        double scaleMaxFactor = 1.30,
        double minScore = 0.35) => Schedule(() =>
    {
        if (string.IsNullOrWhiteSpace(dxfPath) || !File.Exists(dxfPath))
            throw new FileNotFoundException("DXF 图纸文件不存在。", dxfPath);
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            throw new FileNotFoundException("参考图像文件不存在。", imagePath);

        var fullDxf = Path.GetFullPath(dxfPath);
        var baseScale = double.IsFinite(initialSettings.Scale) && initialSettings.Scale > 1e-6 ? initialSettings.Scale : 1.0;
        var flipY = initialSettings.FlipY;
        var sMin = Math.Clamp(Math.Min(scaleMinFactor, scaleMaxFactor), 0.45, 1.0);
        var sMax = Math.Clamp(Math.Max(scaleMinFactor, scaleMaxFactor), 1.0, 2.2);
        var effMinScore = Math.Clamp(minScore, 0.2, 0.9);

        using var image = ReadGrayImage(imagePath);
        O.GetImageSize(image, out var imgW, out var imgH);

        (double Row, double Col, double Angle, double Scale, double Score, double OrigRow, double OrigCol)? RunAlignPass(
            double passScale, bool scaled, double passSMin, double passSMax, double scoreFloor)
        {
            var probeCad = new CadOverlaySettings
            {
                Enabled = true, Visible = true, DxfPath = fullDxf,
                Scale = passScale, OffsetX = 0, OffsetY = 0, RotationDegrees = 0, FlipY = flipY,
                ExcludedLayers = [.. (initialSettings.ExcludedLayers ?? [])],
                ApplyParsedTolerances = initialSettings.ApplyParsedTolerances
            };
            using var contourBundle = BuildXldContoursFromDxf(fullDxf, probeCad);
            var (minR, maxR, minC, maxC, _) = ComputeContourArrayBounds(contourBundle.Array);
            var span = Math.Max(maxR - minR, maxC - minC);
            if (span < 6 || span > Math.Max(imgW, imgH) * 6.0)
                return null;

            var numLevels = EstimateXldNumLevels(span);
            var alignDraft = new TemplateSettings
            {
                SourceKind = "dxf",
                NumLevels = numLevels,
                Metric = "ignore_local_polarity",
                MinContrast = 8,
                AngleStartDegrees = -180.0,
                AngleExtentDegrees = 360.0,
                ScaleMode = scaled ? "isotropic" : "none",
                EnableScaleSearch = scaled,
                ScaleMin = passSMin,
                ScaleMax = passSMax,
                SubPixel = "least_squares",
                MaxOverlap = 0.35
            };
            using var model = CreateAndTrainGenericModelFromContours(contourBundle.Array, alignDraft);
            var (origRow, origCol) = ResolveGenericXldModelOrigin(model, minR, maxR, minC, maxC);
            var attempts = new[]
            {
                (Score: scoreFloor, Greediness: 0.75),
                (Score: Math.Max(0.24, scoreFloor * 0.72), Greediness: 0.55)
            };
            using var imgArray = new QImageArray([image]);
            foreach (var (sc, greed) in attempts)
            {
                alignDraft.MinScore = sc;
                alignDraft.Greediness = greed;
                ApplyGenericSearchParams(model, alignDraft, maxMatchesOverride: 1, forcePrepareContours: false);
                QGenericShapeModelResult res;
                long count;
                try
                {
                    O.FindGenericShapeModel(imgArray, [model], out res, out count);
                }
                catch (QiVisionException ex) when (IsTimeout(ex))
                {
                    throw new TimeoutException("CAD 图纸模板匹配超时（QV_STATUS_TIMEOUT）：请适当缩小比例/角度搜索范围。", ex);
                }
                using (res)
                {
                    if (count > 0)
                    {
                        using var sel0 = Integers(0);
                        O.GetGenericShapeModelResult(res, sel0, "row", out var rows);
                        O.GetGenericShapeModelResult(res, sel0, "column", out var cols);
                        O.GetGenericShapeModelResult(res, sel0, "angle", out var angs);
                        O.GetGenericShapeModelResult(res, sel0, "score", out var scores);
                        O.GetGenericShapeModelResult(res, sel0, "scale_column", out var scales);
                        using (rows) using (cols) using (angs) using (scores) using (scales)
                        {
                            var foundScale = scaled && scales.Count > 0 ? scales.GetDouble(0) : 1.0;
                            return (rows.GetDouble(0), cols.GetDouble(0), angs.GetDouble(0), foundScale, scores.GetDouble(0), origRow, origCol);
                        }
                    }
                }
            }
            return null;
        }

        var workingScale = baseScale;
        var hit = RunAlignPass(workingScale, allowScaleSearch, sMin, sMax, effMinScore);

        // If scale search is allowed and the first range missed (e.g. initial AutoFit scale is far off),
        // probe wider physical scale bands cleanly.
        if (hit is null && allowScaleSearch)
        {
            foreach (var factor in new[] { 0.62, 1.50 })
            {
                var probeScale = baseScale * factor;
                var probeHit = RunAlignPass(probeScale, true, 0.75, 1.32, Math.Max(0.28, effMinScore * 0.85));
                if (probeHit is not null && (hit is null || probeHit.Value.Score > hit.Value.Score))
                {
                    workingScale = probeScale;
                    hit = probeHit;
                }
            }
        }

        if (hit is null)
            throw new InvalidOperationException("未能在当前图像中自动匹配到该 DXF 图纸轮廓；请先大致调整比例因子或勾选「翻转 Y 轴」后重试。");

        // Stage 2 subpixel scale refinement when scale shifted noticeably (> 1.5%)
        if (allowScaleSearch && Math.Abs(hit.Value.Scale - 1.0) > 0.015)
        {
            var refinedBase = workingScale * hit.Value.Scale;
            var refined = RunAlignPass(refinedBase, true, 0.96, 1.04, Math.Max(0.28, hit.Value.Score * 0.75));
            if (refined is not null && refined.Value.Score >= hit.Value.Score - 0.03)
            {
                workingScale = refinedBase;
                hit = refined;
            }
        }

        var (foundRow, foundCol, foundAngle, foundScale, foundScore, origRow, origCol) = hit.Value;
        var finalScale = workingScale * foundScale;
        var cos = Math.Cos(foundAngle);
        var sin = Math.Sin(foundAngle);
        var finalOffsetX = foundCol - foundScale * (cos * origCol + sin * origRow);
        var finalOffsetY = foundRow - foundScale * (-sin * origCol + cos * origRow);
        var finalRotDeg = NormalizeAngleDegrees(-foundAngle * 180.0 / Math.PI);

        var aligned = new CadOverlaySettings
        {
            Enabled = true,
            Visible = initialSettings.Visible,
            DxfPath = fullDxf,
            Scale = finalScale,
            OffsetX = finalOffsetX,
            OffsetY = finalOffsetY,
            RotationDegrees = finalRotDeg,
            FlipY = flipY,
            ExcludedLayers = [.. (initialSettings.ExcludedLayers ?? [])],
            ApplyParsedTolerances = initialSettings.ApplyParsedTolerances,
            IsAligned = true
        };

        var totalScaleRatio = finalScale / baseScale;
        var msg = $"DXF 自动匹配对齐成功 · 分数 {foundScore:0.000} · 比例 {finalScale:0.####} px/单位 · 角度 {finalRotDeg:0.00}°";
        return new CadAutoAlignResult(aligned, foundScore, foundCol, foundRow, finalRotDeg, totalScaleRatio, msg);
    });

    /// <summary>
    /// Trains a unified GenericShapeModel (.qgsm) directly from DXF CAD contours via native
    /// TrainGenericShapeModelFromContours — works both with a reference photograph and in pure offline CAD mode.
    /// </summary>
    public Task<CadTemplateTrainResult> TrainTemplateFromDxfAsync(
        MeasurementProgram program,
        string dxfPath,
        CadOverlaySettings cadSettings,
        string? optionalReferenceImagePath = null,
        string? metricOverride = null) => Schedule(() =>
    {
        ArgumentNullException.ThrowIfNull(program);
        if (string.IsNullOrWhiteSpace(dxfPath) || !File.Exists(dxfPath))
            throw new FileNotFoundException("DXF 图纸文件不存在。", dxfPath);

        var fullDxf = Path.GetFullPath(dxfPath);
        var effectiveCad = new CadOverlaySettings
        {
            Enabled = true,
            Visible = cadSettings.Visible,
            DxfPath = fullDxf,
            Scale = double.IsFinite(cadSettings.Scale) && cadSettings.Scale > 1e-6 ? cadSettings.Scale : 1.0,
            OffsetX = double.IsFinite(cadSettings.OffsetX) ? cadSettings.OffsetX : 0,
            OffsetY = double.IsFinite(cadSettings.OffsetY) ? cadSettings.OffsetY : 0,
            RotationDegrees = double.IsFinite(cadSettings.RotationDegrees) ? cadSettings.RotationDegrees : 0,
            FlipY = cadSettings.FlipY,
            ExcludedLayers = [.. (cadSettings.ExcludedLayers ?? [])],
            ApplyParsedTolerances = cadSettings.ApplyParsedTolerances,
            IsAligned = cadSettings.IsAligned
        };

        using var contourBundle = BuildXldContoursFromDxf(fullDxf, effectiveCad);
        var (minR, maxR, minC, maxC, pointCount) = ComputeContourArrayBounds(contourBundle.Array);
        var span = Math.Max(maxR - minR, maxC - minC);
        if (pointCount < 4 || span < 6)
            throw new InvalidOperationException("DXF 轮廓尺寸过小或点数不足，请检查比例因子后再注册模板。");

        var draft = ProgramStorage.Snapshot(program).Template;
        var wasDxf = string.Equals(draft.SourceKind, "dxf", StringComparison.OrdinalIgnoreCase);
        draft.SourceKind = "dxf";
        draft.Metric = !string.IsNullOrWhiteSpace(metricOverride)
            ? ResolveMetric(new TemplateSettings { Metric = metricOverride }, isXld: true)
            : (wasDxf ? ResolveMetric(draft, isXld: true) : "ignore_local_polarity");
        draft.NumLevels = draft.NumLevels is >= 2 and <= 6 && wasDxf ? draft.NumLevels : EstimateXldNumLevels(span);
        draft.MinContrast = Math.Clamp(draft.MinContrast > 0 ? draft.MinContrast : 8, 2, 60);
        draft.SubPixel = ResolveSubPixel(draft);
        draft.ScaleMode = ResolveScaleMode(draft);
        draft.EnableScaleSearch = draft.ScaleMode != "none";
        draft.MinScore = draft.MinScore is >= 0.1 and <= 0.95 ? draft.MinScore : 0.45;

        using var model = CreateAndTrainGenericModelFromContours(contourBundle.Array, draft);
        var (origRow, origCol) = ResolveGenericXldModelOrigin(model, minR, maxR, minC, maxC);
        var folder = GetAsciiTempDirectory("FlashMeasure", "models");
        var modelPath = Path.Combine(folder, program.Id + "-dxf-" + Guid.NewGuid().ToString("N") + ".qgsm");
        ApplyGenericSearchParams(model, draft);
        WriteGenericModel(model, modelPath);

        double? verifyScore = null, verifyOffsetPx = null, verifyAngleDeg = null;
        if (!string.IsNullOrWhiteSpace(optionalReferenceImagePath) && File.Exists(optionalReferenceImagePath))
        {
            try
            {
                using var refImg = ReadGrayImage(optionalReferenceImagePath);
                var probe = ProgramStorage.Snapshot(program).Template;
                probe.MinScore = Math.Min(Math.Clamp(draft.MinScore, 0.25, 0.9), 0.35);
                probe.AngleStartDegrees = draft.AngleStartDegrees;
                probe.AngleExtentDegrees = draft.AngleExtentDegrees;
                probe.Greediness = ResolveGreediness(draft);
                probe.SubPixel = draft.SubPixel;
                probe.ScaleMode = draft.ScaleMode;
                probe.EnableScaleSearch = draft.EnableScaleSearch;
                var probeMatches = FindTemplateMatches(refImg, model, probe, 1);
                var p0 = probeMatches[0];
                verifyScore = p0.Score;
                verifyOffsetPx = double.Hypot(p0.X - origCol, p0.Y - origRow);
                verifyAngleDeg = NormalizeAngleDegrees(p0.Angle * 180.0 / Math.PI);
            }
            catch { }
        }

        draft.Enabled = true;
        draft.Roi = new MeasurementRoi
        {
            X1 = Math.Round(minC, 2),
            Y1 = Math.Round(minR, 2),
            X2 = Math.Round(maxC, 2),
            Y2 = Math.Round(maxR, 2),
            SearchWidth = 15
        };
        draft.ModelPath = modelPath;
        draft.ReferenceX = origCol;
        draft.ReferenceY = origRow;
        draft.ReferenceAngle = 0.0;
        draft.Revision = Guid.NewGuid().ToString("N");
        draft.ContrastMode = "auto";
        program.Template = draft;
        program.CadOverlay = effectiveCad;
        if (!string.IsNullOrWhiteSpace(optionalReferenceImagePath) && File.Exists(optionalReferenceImagePath))
            program.ReferenceImagePath = Path.GetFullPath(optionalReferenceImagePath);

        var msg = verifyScore is double vs
            ? $"已由 DXF 轮廓注册定位模板（{contourBundle.Array.Count} 条轮廓 · 参考图校验分数 {vs:0.000}，偏差 {verifyOffsetPx:0.0} px）"
            : !string.IsNullOrWhiteSpace(optionalReferenceImagePath) && File.Exists(optionalReferenceImagePath)
                ? $"已由 DXF 轮廓注册定位模板（{contourBundle.Array.Count} 条轮廓 · 当前参考图未检出匹配，建议先执行「自动匹配对齐」）"
                : $"已由 DXF 轮廓离线注册定位模板（{contourBundle.Array.Count} 条轮廓 · 无需实物照片即可投入 360° 测量定位）";

        return new CadTemplateTrainResult(
            modelPath, origCol, origRow, 0.0, contourBundle.Array.Count, draft.Metric, draft.NumLevels,
            verifyScore, verifyOffsetPx, verifyAngleDeg, msg);
    });

    private sealed class OwnedContourArray : IDisposable
    {
        public QContourArray Array { get; }
        private readonly List<QContour> _items;
        public OwnedContourArray(QContourArray array, List<QContour> items) { Array = array; _items = items; }
        public void Dispose()
        {
            Array.Dispose();
            foreach (var c in _items)
                try { c.Dispose(); } catch { }
            _items.Clear();
        }
    }

    private static QContourArray ReadNativeDxfContours(string fullDxfPath, double maxApproxError)
    {
        return WithNativePath(fullDxfPath, p =>
        {
            O.ReadContoursXldDxf(out var contours, p, 5, Math.Clamp(maxApproxError, 0.0005, 1.0), false, out var warnings);
            warnings.Dispose();
            return contours;
        });
    }

    private static OwnedContourArray BuildXldContoursFromDxf(string fullDxfPath, CadOverlaySettings settings)
    {
        var owned = new List<QContour>();
        try
        {
            DxfDocument? parsed = null;
            var useNativeReader = DxfImporter.ContainsAdvancedDxfEntities(fullDxfPath);
            if (!useNativeReader)
            {
                try { parsed = DxfImporter.Parse(fullDxfPath); }
                catch (InvalidDataException) { useNativeReader = true; }
            }

            if (useNativeReader || parsed is null || parsed.Entities.Count == 0)
            {
                var approxErr = Math.Clamp(0.2 / Math.Max(settings.Scale, 0.01), 0.002, 0.5);
                var nativeInputPath = fullDxfPath;
                string? tempFiltered = null;
                if (settings.ExcludedLayers is { Count: > 0 })
                {
                    tempFiltered = Path.Combine(GetAsciiTempDirectory("FlashMeasure", "dxf"), "filtered-" + Guid.NewGuid().ToString("N") + ".dxf");
                    DxfImporter.WriteFilteredDxfCopy(fullDxfPath, settings.ExcludedLayers, tempFiltered);
                    nativeInputPath = tempFiltered;
                }
                try
                {
                using var nativeContours = ReadNativeDxfContours(nativeInputPath, approxErr);
                for (var i = 0; i < nativeContours.Count; i++)
                {
                    using var raw = nativeContours.Get(i);
                    O.GetContourXld(raw, out var rows, out var cols);
                    using (rows) using (cols)
                    {
                        if (rows.Count < 2) continue;
                        var tRows = new List<double>(rows.Count);
                        var tCols = new List<double>(cols.Count);
                        for (var k = 0; k < rows.Count; k++)
                        {
                            var pt = DxfImporter.TransformPoint(cols.GetDouble(k), rows.GetDouble(k), settings);
                            if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y)) continue;
                            if (tRows.Count > 0 && double.Hypot(pt.X - tCols[^1], pt.Y - tRows[^1]) < 0.05) continue;
                            tRows.Add(pt.Y);
                            tCols.Add(pt.X);
                        }
                        if (tRows.Count < 2) continue;
                        using var rT = Numbers([.. tRows]);
                        using var cT = Numbers([.. tCols]);
                        O.GenContourPolygonXld(out var c, rT, cT);
                        owned.Add(c);
                    }
                }
                }
                finally
                {
                    if (tempFiltered is not null) try { File.Delete(tempFiltered); } catch { }
                }
            }
            else
            {
                foreach (var e in DxfImporter.TransformToImage(parsed, settings))
                {
                    if (e.Kind == "circle")
                    {
                        if (!double.IsFinite(e.X1) || !double.IsFinite(e.Y1) || !double.IsFinite(e.Radius) || e.Radius < 1.5) continue;
                        O.GenCircleContourXld(out var c, e.Y1, e.X1, e.Radius, 0.0, Math.Tau, "positive", 1.0);
                        owned.Add(c);
                    }
                    else if (e.Kind == "line")
                    {
                        if (!double.IsFinite(e.X1) || !double.IsFinite(e.Y1) || !double.IsFinite(e.X2) || !double.IsFinite(e.Y2)) continue;
                        if (double.Hypot(e.X2 - e.X1, e.Y2 - e.Y1) < 2.0) continue;
                        O.GenLineContourXld(out var c, e.Y1, e.X1, e.Y2, e.X2);
                        owned.Add(c);
                    }
                    else if (e.Kind == "arc")
                    {
                        if (!double.IsFinite(e.X1) || !double.IsFinite(e.Y1) || !double.IsFinite(e.Radius) || e.Radius < 1.5) continue;
                        var span = e.EndAngleDeg - e.StartAngleDeg;
                        while (span <= 0) span += 360.0;
                        while (span > 360.0) span -= 360.0;
                        var arcLenPx = e.Radius * span * Math.PI / 180.0;
                        if (arcLenPx < 2.0) continue;
                        var steps = Math.Clamp((int)Math.Ceiling(arcLenPx / 1.0), 8, 720);
                        var rowsArr = new double[steps + 1];
                        var colsArr = new double[steps + 1];
                        for (var k = 0; k <= steps; k++)
                        {
                            var ang = (e.StartAngleDeg + span * k / steps) * Math.PI / 180.0;
                            colsArr[k] = e.X1 + e.Radius * Math.Cos(ang);
                            rowsArr[k] = e.Y1 - e.Radius * Math.Sin(ang);
                        }
                        using var rT = Numbers(rowsArr);
                        using var cT = Numbers(colsArr);
                        O.GenContourPolygonXld(out var c, rT, cT);
                        owned.Add(c);
                    }
                    else if (e.Vertices.Count >= 2)
                    {
                        var tRows = new List<double>(e.Vertices.Count);
                        var tCols = new List<double>(e.Vertices.Count);
                        foreach (var v in e.Vertices)
                        {
                            if (!double.IsFinite(v.X) || !double.IsFinite(v.Y)) continue;
                            if (tRows.Count > 0 && double.Hypot(v.X - tCols[^1], v.Y - tRows[^1]) < 0.05) continue;
                            tRows.Add(v.Y);
                            tCols.Add(v.X);
                        }
                        if (tRows.Count < 2) continue;
                        using var rT = Numbers([.. tRows]);
                        using var cT = Numbers([.. tCols]);
                        O.GenContourPolygonXld(out var c, rT, cT);
                        owned.Add(c);
                    }
                }
            }

            if (owned.Count == 0)
                throw new InvalidOperationException("DXF 文件中没有可用于创建模板的有效轮廓（请检查比例设置或图纸实体）。");

            return new OwnedContourArray(new QContourArray(owned), owned);
        }
        catch
        {
            foreach (var c in owned)
                try { c.Dispose(); } catch { }
            throw;
        }
    }

    private static (double MinR, double MaxR, double MinC, double MaxC, int Points) ComputeContourArrayBounds(QContourArray array)
    {
        double minR = double.PositiveInfinity, maxR = double.NegativeInfinity;
        double minC = double.PositiveInfinity, maxC = double.NegativeInfinity;
        var count = 0;
        for (var i = 0; i < array.Count; i++)
        {
            using var c = array.Get(i);
            O.GetContourXld(c, out var rows, out var cols);
            using (rows) using (cols)
            {
                for (var k = 0; k < rows.Count; k++)
                {
                    var r = rows.GetDouble(k);
                    var col = cols.GetDouble(k);
                    if (!double.IsFinite(r) || !double.IsFinite(col)) continue;
                    if (r < minR) minR = r;
                    if (r > maxR) maxR = r;
                    if (col < minC) minC = col;
                    if (col > maxC) maxC = col;
                    count++;
                }
            }
        }
        if (count == 0) return (0, 0, 0, 0, 0);
        return (minR, maxR, minC, maxC, count);
    }

    private static int EstimateXldNumLevels(double spanPx) =>
        spanPx < 48 ? 2 : spanPx < 140 ? 3 : 4;

    private static double NormalizeAngleDegrees(double deg)
    {
        while (deg > 180.0) deg -= 360.0;
        while (deg <= -180.0) deg += 360.0;
        return deg;
    }
}
