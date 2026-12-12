namespace FlashMeasure.Core.Instrument;

/// <summary>
/// Clean instrument pattern / template summary facade over <see cref="TemplateSettings"/> (GenericShapeModel .qgsm).
/// Keeps template status formatting &amp; matching-parameter interpretation consistent across MainWindow,
/// TemplateSettingsWindow, and standalone Template view.
/// </summary>
public sealed record ImPatternSummary(
    bool Enabled,
    bool IsDxfSource,
    double MinScore,
    double AngleStartDegrees,
    double AngleExtentDegrees,
    bool MultiWorkpiece,
    int MaxWorkpieces,
    string PolarityMode,
    bool ScaleEnabled,
    int IgnoreMaskCount)
{
    public static ImPatternSummary FromSettings(TemplateSettings t) => new(
        t.Enabled,
        string.Equals(t.SourceKind, "dxf", StringComparison.OrdinalIgnoreCase),
        t.MinScore,
        t.AngleStartDegrees,
        t.AngleExtentDegrees,
        t.MultiWorkpiece,
        t.MaxWorkpieces,
        string.IsNullOrWhiteSpace(t.Metric) ? "use_polarity" : t.Metric,
        t.EnableScaleSearch || !string.Equals(t.ScaleMode, "none", StringComparison.OrdinalIgnoreCase),
        t.IgnoreMasks.Count);

    public string FormatModeLabel(bool english = false)
    {
        if (!Enabled) return english ? "Not Registered" : "未建立";
        return IsDxfSource
            ? (english ? "DXF Contour" : "DXF 轮廓")
            : (english ? "Image Shape" : "图像形状");
    }

    public string FormatSearchRange(bool english = false)
    {
        var angleTxt = Math.Abs(AngleExtentDegrees - 360.0) < 0.5
            ? "360°"
            : $"{AngleStartDegrees:0.#}°~{AngleStartDegrees + AngleExtentDegrees:0.#}°";
        var countTxt = MultiWorkpiece
            ? (english ? $"Multi ≤{MaxWorkpieces}" : $"多工件 ≤{MaxWorkpieces}")
            : (english ? "Single" : "单工件");
        return $"{angleTxt} · {countTxt} · {(english ? "Score" : "分数")} ≥ {MinScore:0.00}";
    }
}
