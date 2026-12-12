namespace FlashMeasure.Core.Instrument;

/// <summary>instrument layout spec edge polarity direction along scan arrow.</summary>
public enum ImEdgePolarity
{
    Auto,
    DarkToLight,
    LightToDark
}

/// <summary>instrument layout spec edge selection priority when multiple edges lie in the search band.</summary>
public enum ImEdgePosition
{
    Nearest,
    First,
    Last,
    Strongest,
    All
}

/// <summary>instrument simplified edge sensitivity preset (maps cleanly to QiVision threshold, sigma, and min_score).</summary>
public enum ImEdgeSensitivity
{
    High,
    Standard,
    Low,
    Custom
}

/// <summary>instrument simplified outlier &amp; burr rejection profile (maps cleanly to QiVision fit_method, distance_threshold, ignore_point_count).</summary>
public enum ImNoiseRejection
{
    Standard,
    Strong,
    Smooth,
    Custom
}

/// <summary>
/// Resolved native QiVision caliper &amp; metrology execution parameters synthesized by the instrument adapter.
/// </summary>
public sealed record QiVisionEdgeParams(
    double SearchHalfWidth,
    double EdgeThreshold,
    string EdgeTransition,
    string MeasureSelect,
    int CaliperCount,
    double CaliperWidth,
    double EdgeSigma,
    string FitMethod,
    double OutlierDistanceThreshold,
    int IgnorePointCount,
    double MinScore,
    double MinCoverage);

/// <summary>
/// industrial optical metrology clean 5-control edge-detection condition model sitting on top of QiVision.
/// Provides lossless bidirectional conversion with <see cref="MeasurementItem"/> so all existing .fmprog files stay 100% compatible.
/// </summary>
public sealed record ImEdgeCondition(
    ImEdgePolarity Polarity,
    ImEdgePosition Position,
    ImEdgeSensitivity Sensitivity,
    ImNoiseRejection NoiseRejection,
    double SearchHalfWidth,
    double EdgeThreshold,
    int MaskCount)
{
    public static ImEdgeCondition FromItem(MeasurementItem item)
    {
        var polarity = (item.EdgeTransition ?? "all").ToLowerInvariant() switch
        {
            "positive" => ImEdgePolarity.DarkToLight,
            "negative" => ImEdgePolarity.LightToDark,
            _ => ImEdgePolarity.Auto
        };

        var defaultPos = item.Kind == MeasurementKind.Point ? ImEdgePosition.Nearest : ImEdgePosition.All;
        var position = (item.MeasureSelect ?? "").ToLowerInvariant() switch
        {
            "nearest" => ImEdgePosition.Nearest,
            "first" => ImEdgePosition.First,
            "last" => ImEdgePosition.Last,
            "strongest" => ImEdgePosition.Strongest,
            "all" => ImEdgePosition.All,
            _ => defaultPos
        };

        var sensitivity = InferSensitivity(item.EdgeThreshold, item.EdgeSigma);
        var noise = InferNoiseRejection(item.FitMethod, item.OutlierDistanceThreshold, item.IgnorePointCount);

        return new ImEdgeCondition(
            polarity,
            position,
            sensitivity,
            noise,
            item.Roi.SearchWidth,
            item.EdgeThreshold,
            item.Masks.Count);
    }

    public static ImEdgeSensitivity InferSensitivity(double threshold, double sigma)
    {
        if (threshold <= 11.5 && sigma <= 1.05) return ImEdgeSensitivity.High;
        if (Math.Abs(threshold - 20.0) <= 5.5 && Math.Abs(sigma - 1.0) <= 0.35) return ImEdgeSensitivity.Standard;
        if (threshold >= 34.0 && sigma >= 1.15) return ImEdgeSensitivity.Low;
        return ImEdgeSensitivity.Custom;
    }

    public static ImNoiseRejection InferNoiseRejection(string? fitMethod, double outlierDist, int ignoreCount)
    {
        var fit = string.IsNullOrWhiteSpace(fitMethod) ? "ransac" : fitMethod.ToLowerInvariant();
        if (fit == "tukey" && outlierDist <= 1.8 && ignoreCount >= 1) return ImNoiseRejection.Strong;
        if (fit == "huber" && ignoreCount == 0) return ImNoiseRejection.Smooth;
        if (fit == "ransac" && Math.Abs(outlierDist - 2.0) <= 0.5 && ignoreCount == 0) return ImNoiseRejection.Standard;
        return ImNoiseRejection.Custom;
    }

    public static string ToPolarityTag(ImEdgePolarity polarity) => polarity switch
    {
        ImEdgePolarity.DarkToLight => "positive",
        ImEdgePolarity.LightToDark => "negative",
        _ => "all"
    };

    public static string ToPositionTag(ImEdgePosition position) => position switch
    {
        ImEdgePosition.Nearest => "nearest",
        ImEdgePosition.First => "first",
        ImEdgePosition.Last => "last",
        ImEdgePosition.Strongest => "strongest",
        _ => "all"
    };

    /// <summary>Applies instrument sensitivity preset (High / Standard / Low) onto QiVision edge knobs.</summary>
    public static void ApplySensitivity(MeasurementItem item, ImEdgeSensitivity sensitivity)
    {
        switch (sensitivity)
        {
            case ImEdgeSensitivity.High:
                item.EdgeThreshold = 8.0;
                item.EdgeSigma = 0.8;
                item.MinScore = 0.25;
                item.MinCoverage = 0.25;
                break;
            case ImEdgeSensitivity.Low:
                item.EdgeThreshold = 40.0;
                item.EdgeSigma = 1.4;
                item.MinScore = 0.45;
                item.MinCoverage = 0.40;
                break;
            case ImEdgeSensitivity.Standard:
            default:
                item.EdgeThreshold = 20.0;
                item.EdgeSigma = 1.0;
                item.MinScore = 0.35;
                item.MinCoverage = 0.35;
                break;
        }
    }

    /// <summary>Applies instrument noise/burr rejection profile (Standard / Strong / Smooth) onto QiVision fitting knobs.</summary>
    public static void ApplyNoiseRejection(MeasurementItem item, ImNoiseRejection mode)
    {
        switch (mode)
        {
            case ImNoiseRejection.Strong:
                item.FitMethod = "tukey";
                item.OutlierDistanceThreshold = 1.5;
                item.IgnorePointCount = 2;
                break;
            case ImNoiseRejection.Smooth:
                item.FitMethod = "huber";
                item.OutlierDistanceThreshold = 2.5;
                item.IgnorePointCount = 0;
                break;
            case ImNoiseRejection.Standard:
            default:
                item.FitMethod = "ransac";
                item.OutlierDistanceThreshold = 2.0;
                item.IgnorePointCount = 0;
                break;
        }
    }

    /// <summary>
    /// Computes clean, scale-aware QiVision caliper count &amp; projection width automatically from ROI length / arc span,
    /// eliminating the need for operators to hand-tune raw caliper numbers.
    /// </summary>
    public static (int CaliperCount, double CaliperWidth, double MinCoverage) RecommendCaliperLayout(MeasurementItem item)
    {
        var roi = item.Roi;
        double spanPx = 120.0;
        if (item.Kind == MeasurementKind.Line)
        {
            var dx = roi.X2 - roi.X1;
            var dy = roi.Y2 - roi.Y1;
            spanPx = Math.Sqrt(dx * dx + dy * dy);
        }
        else if (item.Kind == MeasurementKind.Circle)
        {
            spanPx = Math.Tau * Math.Max(3.0, roi.Radius);
        }
        else if (item.Kind == MeasurementKind.Arc)
        {
            var deg = Math.Clamp(Math.Abs(roi.EndAngleDegrees - roi.StartAngleDegrees), 5.0, 360.0);
            spanPx = Math.Tau * Math.Max(3.0, roi.Radius) * (deg / 360.0);
        }

        var recommendedCount = (int)Math.Clamp(Math.Round(spanPx / 5.0), 24, 96);
        var recommendedWidth = spanPx < 48 ? 1.5 : spanPx > 320 ? 3.0 : 2.0;
        return (recommendedCount, recommendedWidth, 0.35);
    }

    /// <summary>Applies automatic scale-aware caliper layout directly onto the item.</summary>
    public static void ApplyRecommendedCalipers(MeasurementItem item)
    {
        var (count, width, cov) = RecommendCaliperLayout(item);
        item.CaliperCount = count;
        item.CaliperWidth = width;
        item.MinCoverage = cov;
    }

    /// <summary>
    /// Resolves validated QiVision execution parameters from a <see cref="MeasurementItem"/>
    /// with 100% backward compatibility for existing .fmprog files.
    /// </summary>
    public static QiVisionEdgeParams ResolveQiVisionParams(MeasurementItem item)
    {
        var searchWidth = item.Roi.SearchWidth;
        if (!double.IsFinite(searchWidth) || searchWidth < 2 || searchWidth > 200)
            throw new ArgumentException("边缘搜索半宽必须为 2～200 px。");

        var caliperCount = item.CaliperCount <= 0 ? 64 : item.CaliperCount;
        var caliperWidth = item.CaliperWidth <= 0 ? 2.0 : item.CaliperWidth;
        var edgeSigma = item.EdgeSigma <= 0 ? 1.0 : item.EdgeSigma;
        var edgeTransition = string.IsNullOrEmpty(item.EdgeTransition) ? "all" : item.EdgeTransition;
        var measureSelect = string.IsNullOrEmpty(item.MeasureSelect) ? "all" : item.MeasureSelect;
        var fitMethod = string.IsNullOrEmpty(item.FitMethod) ? "ransac" : item.FitMethod;
        var outlierDist = item.OutlierDistanceThreshold <= 0 ? 2.0 : item.OutlierDistanceThreshold;
        var ignoreCount = Math.Max(0, item.IgnorePointCount);
        var minScore = item.MinScore <= 0 ? 0.35 : item.MinScore;
        var minCoverage = item.MinCoverage < 0 ? 0.35 : item.MinCoverage;

        if (caliperCount is < 4 or > 512) throw new ArgumentException("卡尺数量须为 4～512。");
        if (!double.IsFinite(caliperWidth) || caliperWidth < 0.5 || caliperWidth > 50) throw new ArgumentException("卡尺投影半宽须为 0.5～50 px。");
        if (!double.IsFinite(edgeSigma) || edgeSigma < 0.4 || edgeSigma > 10) throw new ArgumentException("边缘平滑 Sigma 须为 0.4～10。");
        if (!double.IsFinite(item.EdgeThreshold) || item.EdgeThreshold <= 0) throw new ArgumentException("边缘阈值须大于 0。");
        if (edgeTransition is not ("all" or "positive" or "negative")) throw new ArgumentException("边缘极性须为 all、positive 或 negative。");
        if (measureSelect is not ("all" or "first" or "last" or "nearest" or "strongest")) throw new ArgumentException("边缘选择须为 all、first、last、nearest 或 strongest。");
        if (fitMethod is not ("ransac" or "huber" or "tukey")) throw new ArgumentException("拟合方法须为 ransac、huber 或 tukey。");
        if (!double.IsFinite(outlierDist) || outlierDist < 0.1 || outlierDist > 50) throw new ArgumentException("离群点距离阈值须为 0.1～50 px。");
        if (ignoreCount >= caliperCount - 2) throw new ArgumentException("强制剔除异常点数须小于卡尺数量减去 2。");
        if (!double.IsFinite(minScore) || minScore < 0.05 || minScore > 1.0) throw new ArgumentException("最小拟合分数须为 0.05～1.0。");
        if (!double.IsFinite(minCoverage) || minCoverage < 0 || minCoverage > 1.0) throw new ArgumentException("最小覆盖率须为 0～1.0。");

        return new QiVisionEdgeParams(
            searchWidth,
            item.EdgeThreshold,
            edgeTransition,
            measureSelect,
            caliperCount,
            caliperWidth,
            edgeSigma,
            fitMethod,
            outlierDist,
            ignoreCount,
            minScore,
            minCoverage);
    }

    /// <summary>Produces a concise instrument summary line for collapsed parameter cards.</summary>
    public static string FormatSummary(MeasurementItem item, bool english = false)
    {
        var cond = FromItem(item);
        var polTxt = cond.Polarity switch
        {
            ImEdgePolarity.DarkToLight => english ? "D→L" : "暗→明",
            ImEdgePolarity.LightToDark => english ? "L→D" : "明→暗",
            _ => english ? "Any" : "任意"
        };
        var posTxt = cond.Position switch
        {
            ImEdgePosition.Nearest => english ? "Nearest" : "基准附近",
            ImEdgePosition.First => english ? "First" : "首边缘",
            ImEdgePosition.Last => english ? "Last" : "末边缘",
            ImEdgePosition.Strongest => english ? "Strongest" : "最强",
            _ => english ? "All" : "全部"
        };
        var sensTxt = cond.Sensitivity switch
        {
            ImEdgeSensitivity.High => english ? "Sens:High" : "高灵敏",
            ImEdgeSensitivity.Standard => english ? "Sens:Std" : "标准灵敏",
            ImEdgeSensitivity.Low => english ? "Sens:Low" : "低灵敏",
            _ => english ? $"T:{item.EdgeThreshold:0.#}" : $"阈 {item.EdgeThreshold:0.#}"
        };
        var noiseTxt = cond.NoiseRejection switch
        {
            ImNoiseRejection.Strong => english ? " · Anti-Burr" : " · 强抗毛刺",
            ImNoiseRejection.Smooth => english ? " · Smooth" : " · 光滑加权",
            _ => ""
        };
        var maskTxt = item.Masks.Count > 0
            ? (english ? $" · Mask×{item.Masks.Count}" : $" · 屏蔽×{item.Masks.Count}")
            : "";
        return $"{polTxt} · {posTxt} · {sensTxt}{noiseTxt} · {(english ? "W" : "宽")} {item.Roi.SearchWidth:0.#}{maskTxt}";
    }
}
