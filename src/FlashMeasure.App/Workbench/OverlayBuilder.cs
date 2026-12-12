using System.Globalization;
using System.IO;
using System.Windows;
using FlashMeasure.App.Controls;
using FlashMeasure.Core;
using FlashMeasure.Core.Instrument;
using FlashMeasure.Core.Localization;

namespace FlashMeasure.App;

/// <summary>
/// Pure stateless mapper from domain MeasurementProgram + RunResult to MeasurementCanvas overlays.
/// Keeps canvas visualization rules decoupled from MainWindow state and WPF controls, aligned to instrument visual policy.
/// </summary>
internal static class OverlayBuilder
{
    public sealed record BuildInput(
        MeasurementProgram Program,
        RunResult? LastRun,
        IntegrationRunResult? LastIntegrationRun,
        IntegrationPlan? IntegrationPlan,
        bool Production,
        string ImagePath,
        int SelectedViewIndex,
        string GuidedFirstId,
        string SelectedCanvasId,
        string LabelDisplayMode,
        Func<MeasurementItem?, bool> IsLayerHidden,
        Func<double, string?, string> FormatNumber,
        IReadOnlySet<string>? SecondaryHighlightIds = null);

    public static List<CanvasOverlay> Build(BuildInput input)
    {
        var overlays = new List<CanvasOverlay>();
        var drawnIds = new HashSet<string>(StringComparer.Ordinal);
        var program = input.Program;
        var lastRun = input.LastRun;
        var guidedFirstId = input.GuidedFirstId ?? "";

        // Collect source IDs referenced by visible single-contour shape tolerances (Circularity / Straightness)
        // so legacy hidden-label source circles/lines don't double-paint underneath them, while preserving
        // user features that merely have HideLabel = true.
        var shapeToleranceSources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in program.Items)
        {
            if (!p.ShowInResults || input.IsLayerHidden(p)) continue;
            if (ImToolCatalog.Get(p.Kind).SuppressesSourceHelperOnSelect && !string.IsNullOrWhiteSpace(p.ReferenceA))
                shapeToleranceSources.Add(p.ReferenceA);
        }

        var rawSelectedId = input.SelectedCanvasId ?? "";
        var cleanSelectedId = rawSelectedId;
        var wpColon = cleanSelectedId.IndexOf(':');
        if (wpColon >= 0 && cleanSelectedId.StartsWith("wp", StringComparison.Ordinal))
            cleanSelectedId = cleanSelectedId[(wpColon + 1)..];
        var selectedProgItem = string.IsNullOrEmpty(cleanSelectedId)
            ? null
            : program.Items.FirstOrDefault(p => p.Id == cleanSelectedId);

        var onSetupRefImage = !input.Production && input.ImagePath.Length > 0 &&
            (program.ReferenceImagePath.Length == 0 ||
             Path.GetFullPath(input.ImagePath).Equals(Path.GetFullPath(program.ReferenceImagePath), StringComparison.OrdinalIgnoreCase));

        var useDirectRoiCoords = onSetupRefImage &&
            (lastRun == null || (input.SelectedViewIndex == 0 && lastRun.Workpieces.Count <= 1 &&
             !(input.LastIntegrationRun is { Steps.Count: > 1 } && input.IntegrationPlan?.Mode == "step-by-step-images")));

        void AppendItemOverlays(IReadOnlyList<ItemResult> items, string wpPrefix, string idPrefix)
        {
            var seq = 0;
            for (var idx = 0; idx < items.Count; idx++)
            {
                var r = items[idx];
                var progItem = program.Items.FirstOrDefault(p => p.Id == r.ItemId);
                if (!r.Visible || input.IsLayerHidden(progItem)) continue;
                seq++;
                if (r.Geometry.Count == 0) continue;
                drawnIds.Add(r.ItemId);

                var ovId = idPrefix + r.ItemId;
                if (ImVisualPolicy.ShouldSuppressAutoHelperGeometry(
                    progItem, ovId, rawSelectedId, guidedFirstId,
                    shapeToleranceSources, input.SecondaryHighlightIds, selectedProgItem?.Kind))
                    continue;

                var a = r.Geometry[0];
                var b = r.Geometry.Count > 1 ? r.Geometry[1] : a;
                var isManualSeg = r.Kind == MeasurementKind.Line && progItem?.ManualMeasurement == true && progItem.HideLabel != true;
                var kind = ImVisualPolicy.ResolveOverlayKind(r.Kind, isManualSeg, r.Geometry.Count);
                if (r.Verdict == "未测出" && r.Geometry.Count == 1) kind = "point";
                else if (kind == "angle" && r.Radius <= 0) kind = "line"; // Parallel lines fallback
                var circle = kind is "circle" or "circularity" or "arc" or "angle" or "circular-pitch";
                var isHelperGeom = ImVisualPolicy.IsSubtleHelperGeometry(progItem);

                var prefix = wpPrefix + (input.Production ? $"[{seq}] " : "");
                var isRef = (r.IsReference || (progItem is not null && MeasurementCatalog.IsReferenceItem(progItem))) && r.Verdict is "OK" or "参考";
                var status = r.IsWarning ? "WARN" : isRef ? "REF" : r.Verdict;
                var isGuidedFirst = !string.IsNullOrEmpty(guidedFirstId) && ovId == guidedFirstId;
                var showLabel = progItem?.HideLabel != true || (rawSelectedId == ovId && !isGuidedFirst);
                var labelText = showLabel ? FormatOverlayLabel(r, progItem, prefix, input.LabelDisplayMode, input.FormatNumber) : "";

                double? roiX1 = null, roiY1 = null, roiX2 = null, roiY2 = null;
                double? roiArcStart = null, roiArcEnd = null;
                var isRectRoi = false;
                IReadOnlyList<Rect>? maskRects = null;
                var isRefGauge = progItem?.Kind == MeasurementKind.GaugeLine && !string.IsNullOrWhiteSpace(progItem.ReferenceA);
                var canEditRoi = !input.Production && useDirectRoiCoords && string.IsNullOrEmpty(idPrefix) && progItem is not null &&
                                 MeasurementCatalog.IsDirect(progItem.Kind) && !isRefGauge;
                if (canEditRoi && progItem is not null)
                {
                    var pr = progItem.Roi;
                    var pCirc = progItem.Kind is MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.CircularPitch or MeasurementKind.PeakCircle;
                    isRectRoi = MeasurementCatalog.IsRectDirect(progItem.Kind);
                    roiX1 = pCirc ? pr.CenterX : pr.X1;
                    roiY1 = pCirc ? pr.CenterY : pr.Y1;
                    roiX2 = pCirc ? pr.CenterX + pr.Radius : pr.X2;
                    roiY2 = pCirc ? pr.CenterY : pr.Y2;
                    if (progItem.Kind == MeasurementKind.Arc || (progItem.Kind == MeasurementKind.CircularPitch && !progItem.CircularFullCircle))
                    {
                        roiArcStart = pr.StartAngleDegrees;
                        roiArcEnd = pr.EndAngleDegrees;
                    }
                    if (progItem.Masks.Count > 0)
                        maskRects = progItem.Masks.Select(m => new Rect(new Point(Math.Min(m.X1, m.X2), Math.Min(m.Y1, m.Y2)), new Point(Math.Max(m.X1, m.X2), Math.Max(m.Y1, m.Y2)))).ToList();
                }

                var searchWidth = !input.Production && progItem is not null && MeasurementCatalog.IsDirect(progItem.Kind) && !progItem.ManualMeasurement &&
                                  !(progItem.Kind == MeasurementKind.GaugeLine && progItem.ValueMode != "width")
                    ? progItem.Roi.SearchWidth : 0;

                overlays.Add(new(
                    ovId, kind, a.X, a.Y, circle ? a.X + r.Radius : b.X, circle ? a.Y : b.Y,
                    labelText, status,
                    r.EdgePoints.Select(p => new Point(p.X, p.Y)).ToList(),
                    r.StartAngleDegrees, r.EndAngleDegrees,
                    r.DisplayContour.Select(p => new Point(p.X, p.Y)).ToList(),
                    r.SampleGeometry.Select(points => (IReadOnlyList<Point>)points.Select(p => new Point(p.X, p.Y)).ToList()).ToList(),
                    (r.EvaluatesEachSample || r.MissingToothCount > 0 || r.Kind == MeasurementKind.Profile) ? r.SampleResults.Select(sample => sample.Verdict).ToList() : null,
                    r.RejectedEdgePoints.Count > 0 ? r.RejectedEdgePoints.Select(p => new Point(p.X, p.Y)).ToList() : null,
                    searchWidth,
                    progItem?.LabelOffsetX, progItem?.LabelOffsetY, progItem?.EdgeTransition ?? "all",
                    roiX1, roiY1, roiX2, roiY2, isRectRoi, maskRects,
                    r.BurrPoints.Count > 0 ? r.BurrPoints.Select(p => new Point(p.X, p.Y)).ToList() : null,
                    r.ExtensionLines.Count > 0 ? r.ExtensionLines.Select(seg => (IReadOnlyList<Point>)seg.Select(p => new Point(p.X, p.Y)).ToList()).ToList() : null,
                    progItem?.DimensionOffset ?? 0,
                    roiArcStart, roiArcEnd, canEditRoi,
                    r.CaliperBoxes.Count > 0 ? r.CaliperBoxes.Select(box => (IReadOnlyList<Point>)box.Select(p => new Point(p.X, p.Y)).ToList()).ToList() : null,
                    isHelperGeom,
                    r.DisplayContours.Count > 0 ? r.DisplayContours.Select(poly => (IReadOnlyList<Point>)poly.Select(p => new Point(p.X, p.Y)).ToList()).ToList() : null));
            }
        }

        if (lastRun != null)
        {
            if (lastRun.Workpieces.Count > 1 && input.SelectedViewIndex == 0)
            {
                foreach (var wp in lastRun.Workpieces)
                    AppendItemOverlays(wp.Items, $"#{wp.Index} ", $"wp{wp.Index}:");
            }
            else if (lastRun.Workpieces.Count > 1 && input.SelectedViewIndex > 0 && input.SelectedViewIndex <= lastRun.Workpieces.Count)
            {
                var wp = lastRun.Workpieces[input.SelectedViewIndex - 1];
                AppendItemOverlays(wp.Items, $"#{wp.Index} ", "");
            }
            else if (input.LastIntegrationRun is { Steps.Count: > 1 } integ && input.SelectedViewIndex > 0 && input.SelectedViewIndex <= integ.Steps.Count)
            {
                AppendItemOverlays(integ.Steps[input.SelectedViewIndex - 1].Result.Items, "", "");
            }
            else if (input.LastIntegrationRun is { Steps.Count: > 1 } mfInteg && input.IntegrationPlan?.Mode == "step-by-step-images")
            {
                AppendItemOverlays(mfInteg.Steps[^1].Result.Items, $"[{mfInteg.Steps.Count}] ", "");
            }
            else
            {
                AppendItemOverlays(lastRun.Items, "", "");
            }
        }

        if (useDirectRoiCoords)
        {
            var runItemsById = lastRun?.Items.ToDictionary(x => x.ItemId, StringComparer.Ordinal);
            foreach (var i in program.Items.Where(i => MeasurementCatalog.IsDirect(i.Kind) && (i.ShowInResults || i.Id == guidedFirstId) && !input.IsLayerHidden(i) && !drawnIds.Contains(i.Id)))
            {
                if (ImVisualPolicy.ShouldSuppressAutoHelperGeometry(
                    i, i.Id, rawSelectedId, guidedFirstId,
                    shapeToleranceSources, input.SecondaryHighlightIds, selectedProgItem?.Kind))
                    continue;
                var r = i.Roi;
                var circle = i.Kind is MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.CircularPitch or MeasurementKind.PeakCircle;
                var isRect = MeasurementCatalog.IsRectDirect(i.Kind);
                var k = isRect ? "rectangle" : i.Kind == MeasurementKind.Arc ? "arc" : i.Kind == MeasurementKind.CircularPitch ? "circular-pitch" : circle ? "circle" : i.Kind == MeasurementKind.Point ? "point" : "line";
                var isGuidedFirst = !string.IsNullOrEmpty(guidedFirstId) && i.Id == guidedFirstId;
                ItemResult? failRes = null;
                runItemsById?.TryGetValue(i.Id, out failRes);
                var isFailed = failRes?.Verdict == "未测出";
                var status = isFailed ? "未测出" : "";
                var showLabel = !i.HideLabel || (input.SelectedCanvasId == i.Id && !isGuidedFirst);
                var dispName = DisplayName(i.Name);
                var labelText = showLabel ? (isFailed ? dispName + "  " + LocalizationManager.VerdictDisplay("未测出") : dispName) : "";
                var mRects = i.Masks.Count > 0 ? i.Masks.Select(m => new Rect(new Point(Math.Min(m.X1, m.X2), Math.Min(m.Y1, m.Y2)), new Point(Math.Max(m.X1, m.X2), Math.Max(m.Y1, m.Y2)))).ToList() : null;
                var isRefGauge = i.Kind == MeasurementKind.GaugeLine && !string.IsNullOrWhiteSpace(i.ReferenceA);
                var effSw = (i.ManualMeasurement || (i.Kind == MeasurementKind.GaugeLine && i.ValueMode != "width")) ? 0 : r.SearchWidth;
                double? roiArcS = (i.Kind == MeasurementKind.Arc || (i.Kind == MeasurementKind.CircularPitch && !i.CircularFullCircle)) ? r.StartAngleDegrees : null;
                double? roiArcE = (i.Kind == MeasurementKind.Arc || (i.Kind == MeasurementKind.CircularPitch && !i.CircularFullCircle)) ? r.EndAngleDegrees : null;
                overlays.Add(new(
                    i.Id, k, circle ? r.CenterX : r.X1, circle ? r.CenterY : r.Y1,
                    circle ? r.CenterX + r.Radius : r.X2, circle ? r.CenterY : r.Y2,
                    labelText, status, null, roiArcS, roiArcE, null, null, null, null,
                    effSw, i.LabelOffsetX, i.LabelOffsetY, i.EdgeTransition,
                    IsRectRoi: isRect, MaskRects: mRects, RoiArcStart: roiArcS, RoiArcEnd: roiArcE, CanEditRoi: !isRefGauge,
                    IsHelperGeometry: ImVisualPolicy.IsSubtleHelperGeometry(i)));
            }
            if (program.Template.Enabled && !input.Production && onSetupRefImage && (lastRun == null || input.SelectedCanvasId == "template"))
            {
                var r = program.Template.Roi;
                overlays.Add(new("template", "template", r.X1, r.Y1, r.X2, r.Y2, UiStrings.L("定位模板", "Pattern"), "", CanEditRoi: true));
            }
        }

        return overlays;
    }

    private static string DisplayName(string rawName) =>
        string.IsNullOrEmpty(rawName) || LocalizationManager.IsDefaultLanguage
            ? rawName
            : LocalizationManager.TranslateUi(rawName);

    public static string FormatOverlayLabel(
        ItemResult r,
        MeasurementItem? progItem,
        string prefix,
        string labelDisplayMode,
        Func<double, string?, string> fmt)
    {
        var dispName = DisplayName(r.Name);
        var failTag = LocalizationManager.VerdictDisplay("未测出");
        var refSuffix = UiStrings.L("（参考）", " (Ref)");
        if (r.Verdict == "未测出")
        {
            var msg = r.Message ?? "";
            if (msg.Contains("请改用「角 R」", StringComparison.Ordinal))
                return prefix + dispName + "  " + UiStrings.L("未测出 · 疑似圆角，请改用「角 R」", "FAIL · Fillet detected, use Corner R");
            if (msg.Contains("请改用「C 面」", StringComparison.Ordinal))
                return prefix + dispName + "  " + UiStrings.L("未测出 · 疑似倒角，请改用「C 面」", "FAIL · Chamfer detected, use Chamfer");
            return prefix + dispName + "  " + failTag;
        }
        if (r.Value is not double v)
        {
            if (!r.IsReference) return prefix + dispName + "  " + failTag;
            if (r.Kind == MeasurementKind.TangentCircle)
            {
                var rText = FormatTangentCircleRadius(r, progItem, fmt);
                return string.IsNullOrEmpty(rText) ? prefix + dispName + refSuffix : prefix + dispName + "  " + rText;
            }
            return prefix + dispName + refSuffix;
        }
        var isRefLine = r.Kind == MeasurementKind.Line && progItem?.ManualMeasurement != true;
        var verdictTag = r.Verdict == "NG" ? " · NG" : r.IsWarning ? UiStrings.L(" · 警告", " · WARN") : "";
        static string FmtSigned(double delta, string? unit, Func<double, string?, string> fmt)
        {
            var absText = fmt(Math.Abs(delta), unit);
            return Math.Abs(delta) < 1e-12 ? "0" : (delta > 0 ? "+" : "-") + absText;
        }
        return labelDisplayMode switch
        {
            "value-only" => prefix + fmt(v, r.Unit) + " " + r.Unit + verdictTag,
            "delta" => (!r.IsReference && !isRefLine && (progItem?.EvaluateTolerance == true || r.EvaluatesEachSample))
                ? prefix + FmtSigned(v - r.Nominal, r.Unit, fmt) + " " + r.Unit + verdictTag
                : prefix + fmt(v, r.Unit) + " " + r.Unit + verdictTag,
            "nominal-tol" => (progItem?.EvaluateTolerance == true || r.EvaluatesEachSample)
                ? $"{prefix}{fmt(r.Nominal, r.Unit)} ({(r.HasUpperLimit ? FmtSigned(r.UpperLimit - r.Nominal, r.Unit, fmt) : "—")}/{(r.HasLowerLimit ? FmtSigned(r.LowerLimit - r.Nominal, r.Unit, fmt) : "—")}) {r.Unit}{verdictTag}"
                : prefix + fmt(v, r.Unit) + " " + r.Unit + verdictTag,
            _ => isRefLine
                ? prefix + dispName + refSuffix
                : prefix + dispName + "  " + fmt(v, r.Unit) + " " + r.Unit + verdictTag
        };
    }

    private static string FormatTangentCircleRadius(ItemResult r, MeasurementItem? progItem, Func<double, string?, string> fmt)
    {
        var eval = r.EvaluationMethod ?? "";
        var idx = eval.IndexOf("R=", StringComparison.Ordinal);
        if (idx >= 0)
        {
            var tail = eval[(idx + 2)..];
            var end = tail.IndexOfAny(['）', ')', '·']);
            var clean = (end >= 0 ? tail[..end] : tail).Trim();
            if (!string.IsNullOrWhiteSpace(clean)) return "R " + clean;
        }
        if (progItem is not null && !string.Equals(progItem.ValueMode, "reference-radius", StringComparison.OrdinalIgnoreCase) && progItem.ConstructionRadius > 0)
            return $"R {fmt(progItem.ConstructionRadius, r.Unit)} {r.Unit}";
        if (r.Radius > 0 && double.IsFinite(r.Radius))
            return $"R {fmt(r.Radius, r.Unit)} px";
        return "";
    }
}
