namespace FlashMeasure.Core.Instrument;

/// <summary>
/// industrial optical metrology clean viewport visual policy:
/// - Dedicated glyphs for Circularity &amp; Straightness (never paints diameter dashed chords or double green rims).
/// - Suppresses duplicate geometry from auto-created hidden helper circles/lines so composite &amp; GD&amp;T views stay razor-clean.
/// - Shows tolerance zone bands &amp; subpixel edge dots on demand (selected / failed / explicit edge-only mode).
/// - Avoids double-shadowing measured edges with matched .qgsm template contours unless explicitly enabled or inspecting template.
/// </summary>
public static class ImVisualPolicy
{
    /// <summary>Maps domain <see cref="MeasurementKind"/> to its canonical instrument canvas overlay kind.</summary>
    public static string ResolveOverlayKind(MeasurementKind kind, bool isManualSegment, int geometryCount)
    {
        if (isManualSegment) return "dimension";
        var spec = ImToolCatalog.Get(kind);
        return spec.VisualGlyph switch
        {
            ImVisualGlyph.Circularity => "circularity",
            ImVisualGlyph.Straightness => "straightness",
            ImVisualGlyph.Dimension => "dimension",
            ImVisualGlyph.Angle => "angle",
            ImVisualGlyph.PitchLinear => "sample-path",
            ImVisualGlyph.PitchCircular => "circular-pitch",
            ImVisualGlyph.Profile => "profile",
            ImVisualGlyph.Arc => "arc",
            ImVisualGlyph.Circle => "circle",
            ImVisualGlyph.Point => "point",
            _ => geometryCount == 1 ? "point" : "line"
        };
    }

    /// <summary>
    /// True when <paramref name="item"/> is an internal construction helper created automatically for a composite or GD&amp;T tool.
    /// </summary>
    public static bool IsAutoConstructionHelper(MeasurementItem? item, IReadOnlySet<string>? shapeToleranceSourceIds = null)
    {
        if (item is null) return false;
        if (item.IsAutoHelper == true) return true;
        return item.IsAutoHelper is null
            && item.HideLabel
            && !item.EvaluateTolerance
            && shapeToleranceSourceIds is not null
            && shapeToleranceSourceIds.Contains(item.Id);
    }

    /// <summary>
    /// Determines whether an auto-helper's fitted geometry should be completely suppressed from the main canvas.
    /// Per industrial optical metrology:
    /// - Single-contour shape tolerances (Circularity / Straightness) already draw the exact same circle/line,
    ///   so their source auto-helper MUST be suppressed to prevent double-rimming.
    /// - Multi-element composite tools (Distance, Angle, Concentricity, etc.) DO display their two source circles/lines
    ///   in a clean thin helper style (without labels) so operators immediately see which edges/circles are measured!
    /// </summary>
    public static bool ShouldSuppressAutoHelperGeometry(
        MeasurementItem? item,
        string overlayId,
        string selectedCanvasId,
        string guidedFirstId,
        IReadOnlySet<string>? shapeToleranceSourceIds,
        IReadOnlySet<string>? secondaryHighlightIds,
        MeasurementKind? selectedItemKind)
    {
        if (!IsAutoConstructionHelper(item, shapeToleranceSourceIds))
            return false;

        // Always draw if the user explicitly selected this helper (e.g., via 「调A」/「调B」 or 要素一览)
        // or if it is currently the active Step-1 feature of a 2-step guided flow.
        if (string.Equals(overlayId, selectedCanvasId, StringComparison.Ordinal) ||
            (!string.IsNullOrEmpty(guidedFirstId) && string.Equals(overlayId, guidedFirstId, StringComparison.Ordinal)))
            return false;

        // Suppress ONLY when this helper's contour is already painted by a visible Circularity / Straightness item!
        if (shapeToleranceSourceIds is not null && item is not null && shapeToleranceSourceIds.Contains(item.Id))
            return true;

        return false;
    }

    /// <summary>
    /// True when an overlay represents a visible composite auto-helper (e.g., the two source circles of Circle-Circle Distance
    /// or the two source lines of Angle) that should render in instrument's clean, subtle thin-outline style without clutter.
    /// </summary>
    public static bool IsSubtleHelperGeometry(MeasurementItem? item) =>
        item is not null && item.IsAutoHelper == true;

    /// <summary>
    /// Determines whether subpixel edge sample points should be painted for a given overlay.
    /// Under default instrument clean mode ("all"), dense edge dots appear on the selected, edited, previewed,
    /// or NG/failed item instead of fogging every feature on the workpiece.
    /// </summary>
    public static bool ShouldDrawEdgePoints(
        string edgeDisplayMode,
        bool isSelected,
        bool isPreview,
        bool isEditing,
        string status)
    {
        if (isPreview) return true;
        if (edgeDisplayMode == "edges-only") return true;
        if (edgeDisplayMode != "all") return false;
        return isSelected || isEditing || status is "NG" or "未测出" or "FAIL" or "ERROR";
    }

    /// <summary>
    /// Determines whether GD&amp;T tolerance zone boundaries (e.g., MZ inner/outer rings for Circularity,
    /// upper/lower parallel zone lines for Straightness) should be drawn.
    /// Normal unselected view shows ONE clean contour (instrument clean view); selecting the feature reveals the zone band!
    /// </summary>
    public static bool ShouldDrawToleranceZone(string overlayKind, bool isSelected, bool isHovered, string status)
    {
        if (overlayKind is not ("circularity" or "straightness"))
            return true;
        return isSelected || isHovered || status == "NG";
    }

    /// <summary>
    /// Determines whether matched .qgsm green model contours should be painted over the workpiece photo.
    /// Keeps pure-template localization (0 measurement overlays) and explicit template inspection crystal clear,
    /// while preventing green template contours from double-rimming measured circles and lines during normal inspection.
    /// </summary>
    public static bool ShouldDrawMatchedTemplateContours(
        bool showMatchedTemplateContours,
        int measurementOverlayCount,
        string selectedCanvasId)
    {
        if (showMatchedTemplateContours) return true;
        if (measurementOverlayCount == 0) return true;
        return string.Equals(selectedCanvasId, "template", StringComparison.Ordinal);
    }
}
