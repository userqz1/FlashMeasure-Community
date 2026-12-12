using System.Diagnostics;
using QiVision;
using O = QiVision.QOperatorSet;
using static FlashMeasure.Core.QiVisionSession;

namespace FlashMeasure.Core;

/// <summary>Live GenericShapeModel feature contour preview (normalized 0..1 inside the template ROI crop).</summary>
public sealed record ShapeModelPreviewResult(
    List<List<ImagePoint>> NormalizedContours,
    int FeaturePointCount,
    int ContourCount,
    double RoiWidth,
    double RoiHeight,
    string Summary);

/// <summary>One matched workpiece pose produced by live GenericShapeModel test-matching inside TemplateSettingsWindow.</summary>
public sealed record TemplateTestMatchItem(
    double X,
    double Y,
    double AngleDegrees,
    double Score,
    double ScaleRow,
    double ScaleColumn,
    List<ImagePoint> Corners,
    List<List<ImagePoint>> MatchedContours);

/// <summary>Result of live GenericShapeModel test-matching on the reference image or an external sample image.</summary>
public sealed record TemplateTestMatchResult(
    List<TemplateTestMatchItem> Matches,
    double RoiWidth,
    double RoiHeight,
    double ElapsedMs,
    string Summary);

public sealed partial class MeasurementEngine
{
    private static string ResolveScaleMode(TemplateSettings t)
    {
        if (string.Equals(t.ScaleMode, "anisotropic", StringComparison.OrdinalIgnoreCase))
            return "anisotropic";
        if (string.Equals(t.ScaleMode, "isotropic", StringComparison.OrdinalIgnoreCase) || t.EnableScaleSearch)
            return "isotropic";
        return "none";
    }

    private static (double AngleStartRad, double AngleExtentRad) ResolveAngleRangeRad(TemplateSettings t)
    {
        var startDeg = double.IsFinite(t.AngleStartDegrees) ? Math.Clamp(t.AngleStartDegrees, -360.0, 360.0) : -180.0;
        var extentDeg = double.IsFinite(t.AngleExtentDegrees) && t.AngleExtentDegrees > 0
            ? Math.Clamp(t.AngleExtentDegrees, 0.5, 360.0)
            : 360.0;
        return (startDeg * Math.PI / 180.0, extentDeg * Math.PI / 180.0);
    }

    private static (double Min, double Max) ResolveScaleRange(TemplateSettings t) =>
        ResolveAxisScaleRange(t.ScaleMin, t.ScaleMax);

    private static (double Min, double Max) ResolveAxisScaleRange(double rawMin, double rawMax)
    {
        var sMin = double.IsFinite(rawMin) && rawMin > 0 ? Math.Clamp(rawMin, 0.2, 4.0) : 0.95;
        var sMax = double.IsFinite(rawMax) && rawMax > 0 ? Math.Clamp(rawMax, 0.2, 4.0) : 1.05;
        if (sMax < sMin) (sMin, sMax) = (sMax, sMin);
        return (sMin, sMax);
    }

    private static double ResolveGreediness(TemplateSettings t) =>
        double.IsFinite(t.Greediness) ? Math.Clamp(t.Greediness, 0.0, 1.0) : 0.75;

    private static string ResolveSubPixel(TemplateSettings t) =>
        t.SubPixel is "none" or "interpolation" or "least_squares" or "least_squares_high" or "least_squares_very_high"
            ? t.SubPixel
            : "least_squares";

    private static string ResolveMetric(TemplateSettings t, bool isXld) =>
        t.Metric is "auto" or "use_polarity" or "ignore_global_polarity" or "ignore_local_polarity" or "ignore_color_polarity"
            ? t.Metric
            : (isXld ? "ignore_local_polarity" : "use_polarity");

    private static string ResolveOptimization(TemplateSettings t) =>
        t.Optimization is "auto" or "none" or "point_reduction_low" or "point_reduction_medium" or "point_reduction_high"
            ? t.Optimization
            : "auto";

    internal static void SetGenericParam(QGenericShapeModel model, string name, QTuple value)
    {
        using var key = Strings(name);
        using (value)
            O.SetGenericShapeModelParam(model, key, value);
    }

    internal static string GetGenericParamText(QGenericShapeModel model, string name)
    {
        try
        {
            using var key = Strings(name);
            O.GetGenericShapeModelParam(model, key, out var val);
            using (val)
            {
                if (val.Count == 0) return "";
                return val.GetElementType(0) switch
                {
                    TupleElementType.String => val.GetString(0),
                    TupleElementType.Integer => val.GetInt64(0).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    TupleElementType.Real => val.GetDouble(0).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
                    _ => ""
                };
            }
        }
        catch { return ""; }
    }

    internal static bool TryGetTrainedImageOrigin(QGenericShapeModel model, out double originRow, out double originCol)
    {
        originRow = originCol = 0.0;
        try
        {
            using var kr = Strings("origin_row_image");
            using var kc = Strings("origin_column_image");
            O.GetGenericShapeModelParam(model, kr, out var vr);
            O.GetGenericShapeModelParam(model, kc, out var vc);
            using (vr) using (vc)
            {
                if (vr.Count > 0 && vc.Count > 0)
                {
                    var r = vr.GetDouble(0);
                    var c = vc.GetDouble(0);
                    if (double.IsFinite(r) && double.IsFinite(c))
                    {
                        originRow = r;
                        originCol = c;
                        return true;
                    }
                }
            }
        }
        catch { }
        return false;
    }

    internal static void ApplyGenericCreationParams(QGenericShapeModel model, TemplateSettings t, bool isXld)
    {
        SetGenericParam(model, "num_levels", t.NumLevels is >= 1 and <= 31 ? Integers(t.NumLevels) : Strings("auto"));
        SetGenericParam(model, "angle_step",
            double.IsFinite(t.AngleStepDegrees) && t.AngleStepDegrees > 0
                ? Numbers(t.AngleStepDegrees * Math.PI / 180.0)
                : Strings("auto"));
        SetGenericParam(model, "metric", Strings(ResolveMetric(t, isXld)));
        SetGenericParam(model, "optimization", Strings(ResolveOptimization(t)));
        SetGenericParam(model, "origin_row", Numbers(double.IsFinite(t.OriginRow) ? t.OriginRow : 0.0));
        SetGenericParam(model, "origin_column", Numbers(double.IsFinite(t.OriginColumn) ? t.OriginColumn : 0.0));

        if (!isXld)
        {
            var isAutoContrast = string.Equals(t.ContrastMode, "auto", StringComparison.OrdinalIgnoreCase);
            if (isAutoContrast)
            {
                SetGenericParam(model, "contrast_low", Strings("auto"));
                SetGenericParam(model, "contrast_high", Strings("auto"));
                SetGenericParam(model, "min_contrast", Strings("auto"));
            }
            else
            {
                var high = Math.Clamp(t.ContrastHigh <= 0 ? 24 : t.ContrastHigh, 1, 255);
                SetGenericParam(model, "contrast_high", Integers(high));
                SetGenericParam(model, "contrast_low", t.ContrastLow > 0 && t.ContrastLow < high ? Integers(t.ContrastLow) : Strings("auto"));
                SetGenericParam(model, "min_contrast", t.MinContrast > 0 ? Integers(Math.Clamp(t.MinContrast, 1, high)) : Strings("auto"));
            }
            SetGenericParam(model, "min_size", t.MinSize > 0 ? Integers(t.MinSize) : Strings("auto"));
        }
        else
        {
            SetGenericParam(model, "min_contrast", t.MinContrast > 0 ? Integers(Math.Clamp(t.MinContrast, 1, 255)) : Strings("auto"));
        }

        var scaleMode = ResolveScaleMode(t);
        if (scaleMode == "isotropic")
        {
            var (sMin, sMax) = ResolveScaleRange(t);
            SetGenericParam(model, "iso_scale_min", Numbers(sMin));
            SetGenericParam(model, "iso_scale_max", Numbers(sMax));
            SetGenericParam(model, "iso_scale_step",
                double.IsFinite(t.IsoScaleStep) && t.IsoScaleStep > 0 ? Numbers(t.IsoScaleStep) : Strings("auto"));
        }
        else if (scaleMode == "anisotropic")
        {
            var (rMin, rMax) = ResolveAxisScaleRange(t.ScaleRowMin, t.ScaleRowMax);
            var (cMin, cMax) = ResolveAxisScaleRange(t.ScaleColumnMin, t.ScaleColumnMax);
            SetGenericParam(model, "scale_row_min", Numbers(rMin));
            SetGenericParam(model, "scale_row_max", Numbers(rMax));
            SetGenericParam(model, "scale_row_step",
                double.IsFinite(t.ScaleRowStep) && t.ScaleRowStep > 0 ? Numbers(t.ScaleRowStep) : Strings("auto"));
            SetGenericParam(model, "scale_column_min", Numbers(cMin));
            SetGenericParam(model, "scale_column_max", Numbers(cMax));
            SetGenericParam(model, "scale_column_step",
                double.IsFinite(t.ScaleColumnStep) && t.ScaleColumnStep > 0 ? Numbers(t.ScaleColumnStep) : Strings("auto"));
        }

        var sampleMethod = t.SampleBasedTraining is "none" or "per_level" or "linear" or "contour_pruning"
            ? t.SampleBasedTraining : "per_level";
        SetGenericParam(model, "sample_based_training", Strings(sampleMethod));
        SetGenericParam(model, "contour_pruning_threshold",
            Numbers(Math.Clamp(double.IsFinite(t.ContourPruningThreshold) ? t.ContourPruningThreshold : 0.5, -1.0, 1.0)));

        if (!string.IsNullOrWhiteSpace(t.ModelIdentifier) &&
            !t.ModelIdentifier.Equals("all", StringComparison.OrdinalIgnoreCase) &&
            !t.ModelIdentifier.Equals("best", StringComparison.OrdinalIgnoreCase))
        {
            SetGenericParam(model, "model_identifier", Strings(t.ModelIdentifier.Trim()));
        }
    }

    internal static void ApplyGenericSearchParams(
        QGenericShapeModel model,
        TemplateSettings t,
        int? maxMatchesOverride = null,
        double? minScoreOverride = null,
        double? maxOverlapOverride = null,
        string? identifierOverride = null,
        bool? forcePrepareContours = null,
        bool? forceScoreVis = null)
    {
        var (angleStart, angleExtent) = ResolveAngleRangeRad(t);
        SetGenericParam(model, "angle_start", Numbers(angleStart));
        SetGenericParam(model, "angle_end", Numbers(angleStart + angleExtent));

        var minScore = Math.Clamp(minScoreOverride ?? t.MinScore, 0.05, 0.99);
        SetGenericParam(model, "min_score", Numbers(minScore));

        var maxMatches = maxMatchesOverride ?? (t.MultiWorkpiece ? Math.Clamp(t.MaxWorkpieces, 0, 256) : 1);
        SetGenericParam(model, "num_matches", maxMatches <= 0 ? Strings("all") : Integers(maxMatches));

        var maxOverlap = Math.Clamp(maxOverlapOverride ?? (double.IsFinite(t.MaxOverlap) && t.MaxOverlap >= 0.0 ? t.MaxOverlap : 0.35), 0.0, 1.0);
        SetGenericParam(model, "max_overlap", Numbers(maxOverlap));
        SetGenericParam(model, "greediness", Numbers(ResolveGreediness(t)));
        SetGenericParam(model, "subpixel", Strings(ResolveSubPixel(t)));
        SetGenericParam(model, "max_deformation", Integers(Math.Clamp(t.MaxDeformation, 0, 32)));

        SetGenericParam(model, "pyramid_level_highest",
            t.PyramidLevelHighest is >= 1 and <= 31 ? Integers(t.PyramidLevelHighest) : Strings("auto"));
        SetGenericParam(model, "pyramid_level_lowest",
            Integers(Math.Clamp(t.PyramidLevelLowest <= 0 ? 1 : t.PyramidLevelLowest, 1, 31)));
        SetGenericParam(model, "pyramid_level_robust_tracking",
            Strings(t.PyramidLevelRobustTracking ? "true" : "false"));

        var borderPolicy = t.BorderShapeModels is "true" or "false" or "system" ? t.BorderShapeModels : "system";
        SetGenericParam(model, "border_shape_models", Strings(borderPolicy));
        SetGenericParam(model, "strict_boundaries", Strings(t.StrictBoundaries ? "true" : "false"));
        SetGenericParam(model, "max_overlap_global_enable", Strings(t.MaxOverlapGlobalEnable ? "true" : "false"));
        SetGenericParam(model, "num_matches_global_enable", Strings(t.NumMatchesGlobalEnable ? "true" : "false"));
        SetGenericParam(model, "timeout",
            double.IsFinite(t.TimeoutMs) && t.TimeoutMs > 0 ? Numbers(t.TimeoutMs) : Strings("false"));

        SetGenericParam(model, "model_cache", Strings(t.ModelCache ? "true" : "false"));
        SetGenericParam(model, "time_measurement", Strings(t.TimeMeasurement ? "pipeline" : "false"));
        SetGenericParam(model, "prepare_contours_for_visualization",
            Strings((forcePrepareContours ?? t.PrepareContoursForVisualization) ? "true" : "false"));
        SetGenericParam(model, "prepare_clutter_region_for_visualization",
            Strings(t.PrepareClutterRegionForVisualization ? "true" : "false"));
        SetGenericParam(model, "score_visualization",
            Strings((forceScoreVis ?? t.ScoreVisualization) ? "true" : "false"));

        // Apply active-mode scale search restrictions safely (only matching trained scale_type)
        var activeScaleType = GetGenericParamText(model, "scale_type");
        if (activeScaleType == "isotropic")
        {
            SetGenericParam(model, "restrict_iso_scale_min",
                double.IsFinite(t.RestrictIsoScaleMin) && t.RestrictIsoScaleMin > 0 ? Numbers(t.RestrictIsoScaleMin) : Strings("auto"));
            SetGenericParam(model, "restrict_iso_scale_max",
                double.IsFinite(t.RestrictIsoScaleMax) && t.RestrictIsoScaleMax > 0 ? Numbers(t.RestrictIsoScaleMax) : Strings("auto"));
        }
        else if (activeScaleType == "anisotropic")
        {
            SetGenericParam(model, "restrict_scale_row_min",
                double.IsFinite(t.RestrictScaleRowMin) && t.RestrictScaleRowMin > 0 ? Numbers(t.RestrictScaleRowMin) : Strings("auto"));
            SetGenericParam(model, "restrict_scale_row_max",
                double.IsFinite(t.RestrictScaleRowMax) && t.RestrictScaleRowMax > 0 ? Numbers(t.RestrictScaleRowMax) : Strings("auto"));
            SetGenericParam(model, "restrict_scale_column_min",
                double.IsFinite(t.RestrictScaleColumnMin) && t.RestrictScaleColumnMin > 0 ? Numbers(t.RestrictScaleColumnMin) : Strings("auto"));
            SetGenericParam(model, "restrict_scale_column_max",
                double.IsFinite(t.RestrictScaleColumnMax) && t.RestrictScaleColumnMax > 0 ? Numbers(t.RestrictScaleColumnMax) : Strings("auto"));
        }

        if (!string.IsNullOrWhiteSpace(identifierOverride))
            SetGenericParam(model, "model_identifier", Strings(identifierOverride));
    }

    private static QGenericShapeModel CreateAndTrainGenericModelFromImage(
        QImage image,
        TemplateSettings t,
        out double left,
        out double top,
        out double right,
        out double bottom)
    {
        O.GetImageSize(image, out var width, out var height);
        var roi = t.Roi;
        left = Math.Min(roi.X1, roi.X2);
        right = Math.Max(roi.X1, roi.X2);
        top = Math.Min(roi.Y1, roi.Y2);
        bottom = Math.Max(roi.Y1, roi.Y2);
        if (left < 0 || top < 0 || right >= width || bottom >= height || right - left < 16 || bottom - top < 16)
            throw new ArgumentException("定位模板区域须在图像内，且宽高至少 16 px。");

        var roiW = right - left;
        var roiH = bottom - top;
        O.GenRectangle1(out var region, top, left, bottom, right);
        try
        {
            foreach (var m in t.IgnoreMasks ?? [])
            {
                var ml = left + Math.Clamp(Math.Min(m.X1, m.X2), 0, 1) * roiW;
                var mr = left + Math.Clamp(Math.Max(m.X1, m.X2), 0, 1) * roiW;
                var mt = top + Math.Clamp(Math.Min(m.Y1, m.Y2), 0, 1) * roiH;
                var mb = top + Math.Clamp(Math.Max(m.Y1, m.Y2), 0, 1) * roiH;
                if (mr - ml < 1 || mb - mt < 1) continue;
                O.GenRectangle1(out var maskReg, mt, ml, mb, mr);
                using (maskReg)
                {
                    O.Difference(region, maskReg, out var diff);
                    region.Dispose();
                    region = diff;
                }
            }

            O.ReduceDomain(image, region, out var domainImage);
            using (domainImage)
            {
                O.CreateGenericShapeModel(out var model);
                try
                {
                    ApplyGenericCreationParams(model, t, isXld: false);

                    // Attach optional clutter regions before TrainGenericShapeModel if enabled
                    if (t.UseClutter && t.ClutterRegions is { Count: > 0 })
                    {
                        QRegion? clutterUnion = null;
                        try
                        {
                            foreach (var cr in t.ClutterRegions)
                            {
                                var cl = left + Math.Clamp(Math.Min(cr.X1, cr.X2), 0, 1) * roiW;
                                var crr = left + Math.Clamp(Math.Max(cr.X1, cr.X2), 0, 1) * roiW;
                                var ct = top + Math.Clamp(Math.Min(cr.Y1, cr.Y2), 0, 1) * roiH;
                                var cb = top + Math.Clamp(Math.Max(cr.Y1, cr.Y2), 0, 1) * roiH;
                                if (crr - cl < 1 || cb - ct < 1) continue;
                                O.GenRectangle1(out var cReg, ct, cl, cb, crr);
                                if (clutterUnion is null)
                                    clutterUnion = cReg;
                                else
                                {
                                    using (cReg)
                                    {
                                        O.Union2(clutterUnion, cReg, out var merged);
                                        clutterUnion.Dispose();
                                        clutterUnion = merged;
                                    }
                                }
                            }
                            if (clutterUnion is not null)
                            {
                                O.SetGenericShapeModelClutterRegion(clutterUnion, model);
                                SetGenericParam(model, "use_clutter", Strings("true"));
                                SetGenericParam(model, "max_clutter", Numbers(Math.Max(0.0, double.IsFinite(t.MaxClutter) ? t.MaxClutter : 0.0)));
                                SetGenericParam(model, "clutter_contrast", t.ClutterContrast > 0 ? Integers(t.ClutterContrast) : Strings("auto"));
                                SetGenericParam(model, "clutter_border_mode", Strings(t.ClutterBorderMode == "clutter_border_empty" ? "clutter_border_empty" : "clutter_border_average"));
                            }
                        }
                        finally
                        {
                            clutterUnion?.Dispose();
                        }
                    }

                    O.TrainGenericShapeModel(domainImage, model);
                    // Apply search parameters AFTER training so scale restrictions validate against trained scale bounds
                    ApplyGenericSearchParams(model, t);
                    return model;
                }
                catch
                {
                    model.Dispose();
                    throw;
                }
            }
        }
        finally
        {
            region.Dispose();
        }
    }

    private static QGenericShapeModel CreateAndTrainGenericModelFromContours(
        QContourArray contours,
        TemplateSettings t)
    {
        O.CreateGenericShapeModel(out var model);
        try
        {
            ApplyGenericCreationParams(model, t, isXld: true);
            O.TrainGenericShapeModelFromContours(contours, model);
            // Apply search parameters AFTER training so scale restrictions validate against trained scale bounds
            ApplyGenericSearchParams(model, t);
            return model;
        }
        catch
        {
            model.Dispose();
            throw;
        }
    }

    private static List<MatchPose> FindTemplateMatches(
        QImage image,
        QGenericShapeModel model,
        TemplateSettings settings,
        int maxMatches)
    {
        ApplyGenericSearchParams(model, settings, maxMatchesOverride: maxMatches, forcePrepareContours: false);
        using var imgArray = new QImageArray([image]);
        QGenericShapeModelResult result;
        long matchCount;
        try
        {
            O.FindGenericShapeModel(imgArray, [model], out result, out matchCount);
        }
        catch (QiVisionException ex) when (IsTimeout(ex))
        {
            var lim = double.IsFinite(settings.TimeoutMs) && settings.TimeoutMs > 0 ? $"（上限 {settings.TimeoutMs:0} ms）" : "";
            throw new TimeoutException($"工件模板定位超时{lim}：请适当放宽超时阈值、缩小搜索角度/缩放范围或提高贪婪度。", ex);
        }
        using (result)
        {
            if (matchCount <= 0)
                throw new InvalidOperationException("工件未定位：未找到满足相似度的模板；请检查工件是否完整入镜、照明、搜索角度范围或模板参数。");

            using var selAll = Strings("all");
            O.GetGenericShapeModelResult(result, selAll, "row", out var rows);
            O.GetGenericShapeModelResult(result, selAll, "column", out var cols);
            O.GetGenericShapeModelResult(result, selAll, "angle", out var angles);
            O.GetGenericShapeModelResult(result, selAll, "score", out var scores);
            O.GetGenericShapeModelResult(result, selAll, "scale_row", out var scaleRows);
            O.GetGenericShapeModelResult(result, selAll, "scale_column", out var scaleCols);
            using (rows) using (cols) using (angles) using (scores) using (scaleRows) using (scaleCols)
            {
                var list = new List<MatchPose>(scores.Count);
                for (var i = 0; i < scores.Count; i++)
                {
                    var sr = i < scaleRows.Count ? scaleRows.GetDouble(i) : 1.0;
                    var sc = i < scaleCols.Count ? scaleCols.GetDouble(i) : 1.0;
                    if (!double.IsFinite(sr) || sr <= 1e-4) sr = 1.0;
                    if (!double.IsFinite(sc) || sc <= 1e-4) sc = 1.0;
                    list.Add(new MatchPose(cols.GetDouble(i), rows.GetDouble(i), angles.GetDouble(i), scores.GetDouble(i), sr, sc));
                }
                if (list.Count > 1)
                    list = list.OrderBy(p => Math.Round(p.Y / 80.0)).ThenBy(p => p.X).ToList();
                return list;
            }
        }
    }

    private sealed class CachedDraftModel : IDisposable
    {
        public string Key { get; init; } = "";
        public required QGenericShapeModel Model { get; init; }
        public double RefX { get; init; }
        public double RefY { get; init; }
        public double RefAngle { get; init; }
        public double Left { get; init; }
        public double Top { get; init; }
        public double Right { get; init; }
        public double Bottom { get; init; }
        public void Dispose() => Model.Dispose();
    }

    private CachedDraftModel? _draftModelCache;
    private (string Key, QGenericShapeModel Model)? _loadedModelCache;

    private void ClearModelCachesOnWorker()
    {
        _draftModelCache?.Dispose();
        _draftModelCache = null;
        if (_loadedModelCache is { } loaded)
        {
            loaded.Model.Dispose();
            _loadedModelCache = null;
        }
    }

    private QGenericShapeModel GetOrLoadGenericModel(string modelPath)
    {
        var full = Path.GetFullPath(modelPath);
        var ticks = File.Exists(full) ? File.GetLastWriteTimeUtc(full).Ticks : 0L;
        var key = $"{full}|{ticks}";
        if (_loadedModelCache is { } cached && cached.Key == key)
            return cached.Model;
        if (_loadedModelCache is { } old)
        {
            old.Model.Dispose();
            _loadedModelCache = null;
        }
        var loaded = ReadGenericModel(full);
        _loadedModelCache = (key, loaded);
        return loaded;
    }

    private static string BuildDraftCreationCacheKey(string? refImagePath, TemplateSettings draft, CadOverlaySettings? cadOverlay)
    {
        var sb = new System.Text.StringBuilder(256);
        var isDxf = string.Equals(draft.SourceKind, "dxf", StringComparison.OrdinalIgnoreCase);
        sb.Append(isDxf ? "dxf|" : "img|");
        if (isDxf && cadOverlay is not null)
        {
            var dp = string.IsNullOrWhiteSpace(cadOverlay.DxfPath) ? "" : Path.GetFullPath(cadOverlay.DxfPath);
            var dt = File.Exists(dp) ? File.GetLastWriteTimeUtc(dp).Ticks : 0L;
            sb.Append(dp).Append('|').Append(dt).Append('|')
              .Append(cadOverlay.Scale).Append('|').Append(cadOverlay.OffsetX).Append('|').Append(cadOverlay.OffsetY)
              .Append('|').Append(cadOverlay.RotationDegrees).Append('|').Append(cadOverlay.FlipY).Append('|');
        }
        else if (!string.IsNullOrWhiteSpace(refImagePath))
        {
            var fp = Path.GetFullPath(refImagePath);
            var ft = File.Exists(fp) ? File.GetLastWriteTimeUtc(fp).Ticks : 0L;
            sb.Append(fp).Append('|').Append(ft).Append('|');
        }
        var r = draft.Roi;
        sb.Append($"{r.X1:R},{r.Y1:R},{r.X2:R},{r.Y2:R}|");
        sb.Append($"{draft.NumLevels}|{draft.AngleStepDegrees:R}|{draft.Metric}|{draft.Optimization}|{draft.OriginRow:R}|{draft.OriginColumn:R}|");
        sb.Append($"{draft.ContrastMode}|{draft.ContrastLow}|{draft.ContrastHigh}|{draft.MinContrast}|{draft.MinSize}|");
        sb.Append($"{ResolveScaleMode(draft)}|{draft.ScaleMin:R}|{draft.ScaleMax:R}|{draft.IsoScaleStep:R}|");
        sb.Append($"{draft.ScaleRowMin:R}|{draft.ScaleRowMax:R}|{draft.ScaleRowStep:R}|{draft.ScaleColumnMin:R}|{draft.ScaleColumnMax:R}|{draft.ScaleColumnStep:R}|");
        sb.Append($"{draft.SampleBasedTraining}|{draft.ContourPruningThreshold:R}|{draft.ModelIdentifier}|");
        sb.Append($"{draft.UseClutter}|{draft.MaxClutter:R}|{draft.ClutterContrast}|{draft.ClutterBorderMode}|");
        if (draft.IgnoreMasks is { Count: > 0 } masks)
            foreach (var m in masks) sb.Append($"M:{m.X1:R},{m.Y1:R},{m.X2:R},{m.Y2:R};");
        if (draft.ClutterRegions is { Count: > 0 } clutters)
            foreach (var c in clutters) sb.Append($"C:{c.X1:R},{c.Y1:R},{c.X2:R},{c.Y2:R};");
        return sb.ToString();
    }

    private CachedDraftModel GetOrTrainDraftModel(string? refImagePath, TemplateSettings draft, CadOverlaySettings? cadOverlay)
    {
        var key = BuildDraftCreationCacheKey(refImagePath, draft, cadOverlay);
        if (_draftModelCache is { } hit && hit.Key == key)
            return hit;

        _draftModelCache?.Dispose();
        _draftModelCache = null;

        if (string.Equals(draft.SourceKind, "dxf", StringComparison.OrdinalIgnoreCase) &&
            cadOverlay is { Enabled: true } && File.Exists(cadOverlay.DxfPath))
        {
            using var bundle = BuildXldContoursFromDxf(cadOverlay.DxfPath, cadOverlay);
            var (minR, maxR, minC, maxC, _) = ComputeContourArrayBounds(bundle.Array);
            var xldModel = CreateAndTrainGenericModelFromContours(bundle.Array, draft);
            var (origRow, origCol) = ResolveGenericXldModelOrigin(xldModel, minR, maxR, minC, maxC);
            _draftModelCache = new CachedDraftModel
            {
                Key = key, Model = xldModel,
                RefX = origCol, RefY = origRow, RefAngle = 0.0,
                Left = minC, Top = minR, Right = maxC, Bottom = maxR
            };
            return _draftModelCache;
        }

        if (string.IsNullOrWhiteSpace(refImagePath) || !File.Exists(refImagePath))
            throw new FileNotFoundException("缺少参考图像，无法建立或预览模板。", refImagePath);

        using var refImage = ReadGrayImage(refImagePath);
        var model = CreateAndTrainGenericModelFromImage(refImage, draft, out var left, out var top, out var right, out var bottom);
        double refX, refY, refAngle = 0.0;
        if (TryGetTrainedImageOrigin(model, out var imgOrigRow, out var imgOrigCol))
        {
            refX = imgOrigCol;
            refY = imgOrigRow;
        }
        else
        {
            refX = 0.5 * (left + right) + (double.IsFinite(draft.OriginColumn) ? draft.OriginColumn : 0.0);
            refY = 0.5 * (top + bottom) + (double.IsFinite(draft.OriginRow) ? draft.OriginRow : 0.0);
            try
            {
                var probe = new TemplateSettings
                {
                    AngleStartDegrees = -10.0,
                    AngleExtentDegrees = 20.0,
                    MinScore = 0.25,
                    MaxOverlap = 0.5,
                    Greediness = 0.75,
                    SubPixel = "interpolation",
                    ScaleMode = draft.ScaleMode,
                    EnableScaleSearch = draft.EnableScaleSearch
                };
                var p0 = FindTemplateMatches(refImage, model, probe, 1)[0];
                refX = p0.X;
                refY = p0.Y;
                refAngle = p0.Angle;
            }
            catch { }
        }

        _draftModelCache = new CachedDraftModel
        {
            Key = key, Model = model,
            RefX = refX, RefY = refY, RefAngle = refAngle,
            Left = left, Top = top, Right = right, Bottom = bottom
        };
        return _draftModelCache;
    }

    /// <summary>
    /// Extracts live GenericShapeModel feature contours (GetGenericShapeModelContours) and reads back
    /// actual resolved training parameters for WYSIWYG preview inside TemplateSettingsWindow.
    /// </summary>
    public Task<ShapeModelPreviewResult> PreviewTemplateContoursAsync(
        string? imagePath,
        TemplateSettings draft,
        CadOverlaySettings? cadOverlay = null) => Schedule(() =>
    {
        ArgumentNullException.ThrowIfNull(draft);
        var cached = GetOrTrainDraftModel(imagePath, draft, cadOverlay);
        var isDxf = string.Equals(draft.SourceKind, "dxf", StringComparison.OrdinalIgnoreCase) && cadOverlay is { Enabled: true };
        var roiW = Math.Max(1.0, cached.Right - cached.Left);
        var roiH = Math.Max(1.0, cached.Bottom - cached.Top);
        var originOffsetX = cached.RefX - cached.Left;
        var originOffsetY = cached.RefY - cached.Top;
        return ExtractNormalizedGenericModelPreview(cached.Model, roiW, roiH, originOffsetX, originOffsetY, isDxf ? "DXF" : null);
    });

    private static ShapeModelPreviewResult ExtractNormalizedGenericModelPreview(
        QGenericShapeModel model,
        double roiW,
        double roiH,
        double originOffsetX,
        double originOffsetY,
        string? sourceTag)
    {
        O.GetGenericShapeModelContours(out var contours, model);
        var polylines = new List<List<ImagePoint>>(contours.Count);
        var totalPts = 0;
        using (contours)
        {
            for (var i = 0; i < contours.Count; i++)
            {
                using var c = contours.Get(i);
                O.GetContourXld(c, out var rows, out var cols);
                using (rows) using (cols)
                {
                    if (rows.Count < 2) continue;
                    var step = rows.Count > 400 ? Math.Max(1, rows.Count / 300) : 1;
                    var poly = new List<ImagePoint>((rows.Count + step - 1) / step + 1);
                    for (var k = 0; k < rows.Count; k += step)
                    {
                        var nx = (cols.GetDouble(k) + originOffsetX) / roiW;
                        var ny = (rows.GetDouble(k) + originOffsetY) / roiH;
                        if (double.IsFinite(nx) && double.IsFinite(ny))
                            poly.Add(new ImagePoint(nx, ny));
                    }
                    if (step > 1 && rows.Count > 1)
                    {
                        var last = rows.Count - 1;
                        var nx = (cols.GetDouble(last) + originOffsetX) / roiW;
                        var ny = (rows.GetDouble(last) + originOffsetY) / roiH;
                        if (double.IsFinite(nx) && double.IsFinite(ny))
                            poly.Add(new ImagePoint(nx, ny));
                    }
                    if (poly.Count >= 2) polylines.Add(poly);
                    totalPts += rows.Count;
                }
            }
        }

        var lv = GetGenericParamText(model, "num_levels");
        var cLow = GetGenericParamText(model, "contrast_low");
        var cHigh = GetGenericParamText(model, "contrast_high");
        var minC = GetGenericParamText(model, "min_contrast");
        var metric = GetGenericParamText(model, "metric");
        var tag = sourceTag is not null
            ? $"{sourceTag} · {lv}层 · 最小对比度 {minC}"
            : $"{lv}层 · 对比度 [{cLow},{cHigh}]";

        var summary = $"特征点 {totalPts} · 轮廓 {polylines.Count} · {tag}";
        return new ShapeModelPreviewResult(polylines, totalPts, polylines.Count, roiW, roiH, summary);
    }

    /// <summary>
    /// Extracts the exact trained GenericShapeModel contours from a saved .qgsm model file and transforms them
    /// into reference-image pixel coordinates so the main canvas displays 100% WYSIWYG template contours.
    /// </summary>
    public Task<List<List<ImagePoint>>> GetTrainedTemplateContoursAsync(TemplateSettings template) => Schedule(() =>
    {
        if (template is null || !template.Enabled || string.IsNullOrWhiteSpace(template.ModelPath) || !File.Exists(template.ModelPath))
            return [];

        using var model = ReadGenericModel(template.ModelPath);
        O.GetGenericShapeModelContours(out var contours, model);
        var polylines = new List<List<ImagePoint>>(contours.Count);
        using (contours)
        {
            O.VectorAngleToRigid(0.0, 0.0, 0.0, template.ReferenceY, template.ReferenceX, template.ReferenceAngle, out var hom);
            using (hom)
            {
                for (var i = 0; i < contours.Count; i++)
                {
                    using var c = contours.Get(i);
                    O.GetContourXld(c, out var rows, out var cols);
                    using (rows) using (cols)
                    {
                        if (rows.Count < 2) continue;
                        O.AffineTransPoint2d(hom, rows, cols, out var outRows, out var outCols);
                        using (outRows) using (outCols)
                        {
                            var step = outRows.Count > 400 ? Math.Max(1, outRows.Count / 300) : 1;
                            var poly = new List<ImagePoint>((outRows.Count + step - 1) / step + 1);
                            for (var k = 0; k < outRows.Count; k += step)
                            {
                                var x = outCols.GetDouble(k);
                                var y = outRows.GetDouble(k);
                                if (double.IsFinite(x) && double.IsFinite(y))
                                    poly.Add(new ImagePoint(x, y));
                            }
                            if (step > 1 && outRows.Count > 1)
                            {
                                var last = outRows.Count - 1;
                                var x = outCols.GetDouble(last);
                                var y = outRows.GetDouble(last);
                                if (double.IsFinite(x) && double.IsFinite(y))
                                    poly.Add(new ImagePoint(x, y));
                            }
                            if (poly.Count >= 2) polylines.Add(poly);
                        }
                    }
                }
            }
        }
        return polylines;
    });

    /// <summary>
    /// Builds a temporary GenericShapeModel from the user's unsaved TemplateSettings draft and runs live
    /// test matching against the reference image or an external sample photograph, returning exact rotated
    /// ROI corners and native GetGenericShapeModelResultContours overlays.
    /// </summary>
    public Task<TemplateTestMatchResult> TestMatchTemplateAsync(
        string? refImagePath,
        string testImagePath,
        TemplateSettings draft,
        CadOverlaySettings? cadOverlay = null) => Schedule(() =>
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (string.IsNullOrWhiteSpace(testImagePath) || !File.Exists(testImagePath))
            throw new FileNotFoundException("找不到试匹配图像文件。", testImagePath);

        var maxMatches = draft.MultiWorkpiece ? Math.Clamp(draft.MaxWorkpieces, 0, 256) : 1;
        var cached = GetOrTrainDraftModel(refImagePath, draft, cadOverlay);
        return RunGenericTestMatch(
            cached.Model, testImagePath, draft, maxMatches,
            cached.RefX, cached.RefY, cached.RefAngle,
            cached.Left, cached.Top, cached.Right, cached.Bottom);
    });

    private static TemplateTestMatchResult RunGenericTestMatch(
        QGenericShapeModel model,
        string testImagePath,
        TemplateSettings draft,
        int maxMatches,
        double refX,
        double refY,
        double refAngle,
        double roiLeft,
        double roiTop,
        double roiRight,
        double roiBottom)
    {
        var roiW = Math.Max(1.0, roiRight - roiLeft);
        var roiH = Math.Max(1.0, roiBottom - roiTop);

        ApplyGenericSearchParams(model, draft, maxMatchesOverride: maxMatches, forcePrepareContours: true);

        using var testImg = ReadGrayImage(testImagePath);
        using var imgArray = new QImageArray([testImg]);
        var sw = Stopwatch.StartNew();
        QGenericShapeModelResult result;
        long matchCount;
        try
        {
            O.FindGenericShapeModel(imgArray, [model], out result, out matchCount);
        }
        catch (QiVisionException ex) when (IsTimeout(ex))
        {
            sw.Stop();
            var lim = double.IsFinite(draft.TimeoutMs) && draft.TimeoutMs > 0 ? $"（超过 {draft.TimeoutMs:0} ms）" : "";
            return new TemplateTestMatchResult([], roiW, roiH, sw.Elapsed.TotalMilliseconds,
                $"模板试匹配超时{lim}（QV_STATUS_TIMEOUT）：请放宽超时阈值、缩小搜索角度/缩放范围或提高贪婪度。");
        }
        sw.Stop();

        using (result)
        {
            if (matchCount <= 0)
            {
                return new TemplateTestMatchResult([], roiW, roiH, sw.Elapsed.TotalMilliseconds,
                    "未找到满足条件的匹配结果；可调低 min_score、扩大 angle_start/angle_end 或检查参数。");
            }

            using var selAll = Strings("all");
            O.GetGenericShapeModelResult(result, selAll, "row", out var rows);
            O.GetGenericShapeModelResult(result, selAll, "column", out var cols);
            O.GetGenericShapeModelResult(result, selAll, "angle", out var angles);
            O.GetGenericShapeModelResult(result, selAll, "score", out var scores);
            O.GetGenericShapeModelResult(result, selAll, "scale_row", out var sRows);
            O.GetGenericShapeModelResult(result, selAll, "scale_column", out var sCols);

            var items = new List<TemplateTestMatchItem>(scores.Count);
            using (rows) using (cols) using (angles) using (scores) using (sRows) using (sCols)
            {
                using var cornerRows = Numbers(roiTop, roiTop, roiBottom, roiBottom);
                using var cornerCols = Numbers(roiLeft, roiRight, roiRight, roiLeft);

                for (var i = 0; i < scores.Count; i++)
                {
                    var mx = cols.GetDouble(i);
                    var my = rows.GetDouble(i);
                    var ma = angles.GetDouble(i);
                    var ms = scores.GetDouble(i);
                    var sr = i < sRows.Count ? sRows.GetDouble(i) : 1.0;
                    var sc = i < sCols.Count ? sCols.GetDouble(i) : 1.0;

                    var corners = new List<ImagePoint>(4);
                    // Transform ROI corners accounting for rotation, refAngle & scale
                    using var boxHom = CreateFixtureMatrix(
                        new TemplateSettings { ReferenceX = refX, ReferenceY = refY, ReferenceAngle = refAngle },
                        new MatchPose(mx, my, ma, ms, sr, sc));
                    O.AffineTransPoint2d(boxHom, cornerRows, cornerCols, out var outRows, out var outCols);
                    using (outRows) using (outCols)
                    {
                        for (var c = 0; c < 4; c++)
                            corners.Add(new ImagePoint(outCols.GetDouble(c), outRows.GetDouble(c)));
                    }

                    // Directly fetch native matched contours in search-image coordinates!
                    var matchedContours = new List<List<ImagePoint>>();
                    try
                    {
                        using var selOne = Integers(i);
                        O.GetGenericShapeModelResultContours(out var resContours, result, selOne);
                        using (resContours)
                        {
                            for (var ci = 0; ci < resContours.Count; ci++)
                            {
                                using var ct = resContours.Get(ci);
                                O.GetContourXld(ct, out var cr, out var cc);
                                using (cr) using (cc)
                                {
                                    if (cr.Count < 2) continue;
                                    var step = cr.Count > 240 ? Math.Max(1, cr.Count / 180) : 1;
                                    var poly = new List<ImagePoint>((cr.Count + step - 1) / step + 1);
                                    for (var k = 0; k < cr.Count; k += step)
                                    {
                                        var x = cc.GetDouble(k);
                                        var y = cr.GetDouble(k);
                                        if (double.IsFinite(x) && double.IsFinite(y))
                                            poly.Add(new ImagePoint(x, y));
                                    }
                                    if (step > 1 && cr.Count > 1)
                                    {
                                        var last = cr.Count - 1;
                                        var x = cc.GetDouble(last);
                                        var y = cr.GetDouble(last);
                                        if (double.IsFinite(x) && double.IsFinite(y))
                                            poly.Add(new ImagePoint(x, y));
                                    }
                                    if (poly.Count >= 2) matchedContours.Add(poly);
                                }
                            }
                        }
                    }
                    catch { }

                    var angleDeg = NormalizeAngleDegrees((ma - refAngle) * 180.0 / Math.PI);
                    items.Add(new TemplateTestMatchItem(mx, my, angleDeg, ms, sr, sc, corners, matchedContours));
                }
            }

            if (items.Count > 1)
                items = items.OrderBy(p => Math.Round(p.Y / 80.0)).ThenBy(p => p.X).ToList();

            var elapsedMs = sw.Elapsed.TotalMilliseconds;
            var scaleNote = items.Count == 1 && (Math.Abs(items[0].ScaleRow - 1.0) > 0.002 || Math.Abs(items[0].ScaleColumn - 1.0) > 0.002)
                ? $" · scale=({items[0].ScaleRow:0.###}, {items[0].ScaleColumn:0.###})"
                : "";
            var summary = items.Count == 1
                ? $"检出 1 件 · score={items[0].Score:0.000} · angle={items[0].AngleDegrees:+0.0;-0.0;0.0}°{scaleNote} · {elapsedMs:0.0} ms"
                : $"检出 {items.Count} 件 · 最高 score={items.Max(x => x.Score):0.000} · {elapsedMs:0.0} ms";
            return new TemplateTestMatchResult(items, roiW, roiH, elapsedMs, summary);
        }
    }

    private static (double OriginRow, double OriginCol) ResolveGenericXldModelOrigin(
        QGenericShapeModel model,
        double inMinR,
        double inMaxR,
        double inMinC,
        double inMaxC)
    {
        var fallbackR = 0.5 * (inMinR + inMaxR);
        var fallbackC = 0.5 * (inMinC + inMaxC);
        try
        {
            O.GetGenericShapeModelContours(out var modelContours, model);
            using (modelContours)
            {
                var (mMinR, mMaxR, mMinC, mMaxC, mPts) = ComputeContourArrayBounds(modelContours);
                if (mPts > 0)
                    return (fallbackR - 0.5 * (mMinR + mMaxR), fallbackC - 0.5 * (mMinC + mMaxC));
            }
        }
        catch { }
        return (fallbackR, fallbackC);
    }

    private static void ExtractMetrologyCaliperBoxes(QMetrologyModel model, int index, List<List<ImagePoint>> target)
    {
        try
        {
            O.GetMetrologyObjectMeasureContours(out var contours, model, index);
            using (contours)
            {
                var stride = contours.Count > 64 ? Math.Max(1, contours.Count / 48) : 1;
                for (var i = 0; i < contours.Count; i++)
                {
                    if (i % stride != 0 && i != contours.Count - 1) continue;
                    using var c = contours.Get(i);
                    O.GetContourXld(c, out var rows, out var cols);
                    using (rows) using (cols)
                    {
                        if (rows.Count < 3) continue;
                        var box = new List<ImagePoint>(rows.Count);
                        for (var k = 0; k < rows.Count; k++)
                        {
                            var x = cols.GetDouble(k);
                            var y = rows.GetDouble(k);
                            if (double.IsFinite(x) && double.IsFinite(y))
                                box.Add(new ImagePoint(x, y));
                        }
                        if (box.Count >= 3) target.Add(box);
                    }
                }
            }
        }
        catch { }
    }

    private static List<ImagePoint> BuildCaliperBoxPolygon(ImagePoint center, double nx, double ny, double halfLen, double halfWidth)
    {
        var tx = -ny;
        var ty = nx;
        return
        [
            new(center.X - nx * halfLen - tx * halfWidth, center.Y - ny * halfLen - ty * halfWidth),
            new(center.X + nx * halfLen - tx * halfWidth, center.Y + ny * halfLen - ty * halfWidth),
            new(center.X + nx * halfLen + tx * halfWidth, center.Y + ny * halfLen + ty * halfWidth),
            new(center.X - nx * halfLen + tx * halfWidth, center.Y - ny * halfLen + ty * halfWidth)
        ];
    }
}
