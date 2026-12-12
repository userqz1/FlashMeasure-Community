using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.Core;
using FlashMeasure.Core.Localization;

namespace FlashMeasure.App;

/// <summary>Renders a crisp, full-aspect-ratio annotated workpiece PNG directly from a RunResult for reports (HTML, Excel, XPS, Print, Preview).</summary>
public static class AnnotatedReportRenderer
{
    private static readonly SolidColorBrush OkBrush = Freeze(Color.FromRgb(0, 230, 64));
    private static readonly SolidColorBrush WarnBrush = Freeze(Color.FromRgb(255, 214, 0));
    private static readonly SolidColorBrush NgBrush = Freeze(Color.FromRgb(255, 59, 59));
    private static readonly SolidColorBrush RefBrush = Freeze(Color.FromRgb(0, 212, 255));
    private static readonly SolidColorBrush FailBrush = Freeze(Color.FromRgb(245, 166, 35));
    private static readonly SolidColorBrush LabelBg = Freeze(Color.FromArgb(224, 14, 18, 24));
    private static readonly SolidColorBrush EdgeDotBrush = Freeze(Color.FromArgb(200, 0, 212, 255));
    private static readonly SolidColorBrush OutlierBrush = Freeze(Color.FromRgb(255, 59, 59));
    private static readonly Typeface LabelFace = new(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface BadgeFace = new(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private static SolidColorBrush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public static bool TryRender(RunResult run, MeasurementProgram? program, int decimals, out BitmapSource? bitmap, out byte[]? pngBytes)
    {
        bitmap = null;
        pngBytes = null;
        if (run is null || string.IsNullOrWhiteSpace(run.ImagePath) || !File.Exists(run.ImagePath))
            return false;
        try
        {
            var src = new BitmapImage();
            src.BeginInit();
            src.CacheOption = BitmapCacheOption.OnLoad;
            src.UriSource = new Uri(Path.GetFullPath(run.ImagePath));
            src.EndInit();
            src.Freeze();

            int srcW = src.PixelWidth, srcH = src.PixelHeight;
            if (srcW <= 0 || srcH <= 0) return false;

            const double maxW = 1200.0;
            const double maxH = 840.0;
            var scale = Math.Min(1.0, Math.Min(maxW / srcW, maxH / srcH));
            int outW = Math.Max(1, (int)Math.Round(srcW * scale));
            int outH = Math.Max(1, (int)Math.Round(srcH * scale));

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, outW, outH));
                dc.DrawImage(src, new Rect(0, 0, outW, outH));

                var byId = program?.Items.ToDictionary(i => i.Id, StringComparer.Ordinal) ?? [];
                var hiddenLayers = program?.HiddenLayers is { Count: > 0 }
                    ? new HashSet<string>(program.HiddenLayers, StringComparer.Ordinal)
                    : null;
                var runImgFull = Path.GetFullPath(run.ImagePath);
                var placedLabels = new List<LayoutRect>();

                var shapeToleranceSources = new HashSet<string>(StringComparer.Ordinal);
                if (program is not null)
                    foreach (var p in program.Items)
                        if (p.ShowInResults && p.Kind is MeasurementKind.Circularity or MeasurementKind.Straightness or MeasurementKind.Parallelism or MeasurementKind.Perpendicularity && !string.IsNullOrWhiteSpace(p.ReferenceA))
                            shapeToleranceSources.Add(p.ReferenceA);

                void RenderItems(IReadOnlyList<ItemResult> items, string prefix)
                {
                    foreach (var r in items)
                    {
                        if (!r.Visible || r.Geometry.Count == 0) continue;
                        if (!string.IsNullOrWhiteSpace(r.SourceImagePath) &&
                            !string.Equals(Path.GetFullPath(r.SourceImagePath), runImgFull, StringComparison.OrdinalIgnoreCase))
                            continue;
                        byId.TryGetValue(r.ItemId, out var progItem);
                        if (progItem?.IsAutoHelper == true && shapeToleranceSources.Contains(r.ItemId)) continue;
                        if (hiddenLayers is not null && progItem is not null)
                        {
                            var layer = string.IsNullOrWhiteSpace(progItem.Layer) ? "默认图层" : progItem.Layer;
                            if (hiddenLayers.Contains(layer)) continue;
                        }

                        var isRef = SingleMeasurementReport.IsReference(r) && r.Verdict is "OK" or "参考";
                        var brush = r.Verdict == "NG" ? NgBrush
                                  : r.Verdict == "未测出" ? FailBrush
                                  : r.IsWarning ? WarnBrush
                                  : isRef ? RefBrush
                                  : OkBrush;
                        var strokeW = isRef ? 1.5 : 2.1;
                        var pen = new Pen(brush, strokeW); pen.Freeze();
                        var thinPen = new Pen(brush, 1.2); thinPen.Freeze();
                        var subNgPen = new Pen(NgBrush, 1.8); subNgPen.Freeze();

                        Point P(ImagePoint pt) => new(pt.X * scale, pt.Y * scale);
                        var a = P(r.Geometry[0]);
                        var b = r.Geometry.Count > 1 ? P(r.Geometry[1]) : a;

                        // Sample segments (EdgeWidth, Pitch; for shape/orientation GD&T show tolerance zone only on NG)
                        var isShapeGdt = r.Kind is MeasurementKind.Circularity or MeasurementKind.Straightness or MeasurementKind.Parallelism or MeasurementKind.Perpendicularity;
                        if (!isShapeGdt || r.Verdict == "NG")
                        {
                            for (var sIdx = 0; sIdx < r.SampleGeometry.Count; sIdx++)
                            {
                                var seg = r.SampleGeometry[sIdx];
                                if (seg.Count < 2) continue;
                                var segNg = sIdx < r.SampleResults.Count && r.SampleResults[sIdx].Verdict == "NG";
                                var sPen = isShapeGdt
                                    ? new Pen(sIdx == 0 ? WarnBrush : RefBrush, 1.2) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) }
                                    : (segNg ? subNgPen : thinPen);
                                for (var k = 0; k < seg.Count - 1; k++)
                                    dc.DrawLine(sPen, P(seg[k]), P(seg[k + 1]));
                            }
                        }

                        // Dashed extension lines for auxiliary / GD&T features (PerpendicularLine, Intersection, Midpoint, TangentCircle, Position, Symmetry)
                        if (r.ExtensionLines.Count > 0 && r.Kind is not (MeasurementKind.Distance or MeasurementKind.Angle))
                        {
                            var auxExtPen = new Pen(brush, Math.Max(1.0, strokeW * 0.6)) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) };
                            auxExtPen.Freeze();
                            foreach (var ext in r.ExtensionLines)
                                for (var ei = 1; ei < ext.Count; ei++)
                                    dc.DrawLine(auxExtPen, P(ext[ei - 1]), P(ext[ei]));
                        }

                        // Primary feature geometry
                        var isCircle = MeasurementCatalog.IsCircleKind(r.Kind) || r.Kind is MeasurementKind.Circularity or MeasurementKind.CircularPitch;
                        var isArc = MeasurementCatalog.IsArcKind(r.Kind);
                        Point anchor;

                        if (r.DisplayContours.Count > 0)
                        {
                            var geo = new StreamGeometry();
                            Point? firstAnchor = null;
                            using (var ctx = geo.Open())
                            {
                                foreach (var poly in r.DisplayContours)
                                {
                                    if (poly.Count < 2) continue;
                                    ctx.BeginFigure(P(poly[0]), false, false);
                                    for (var k = 1; k < poly.Count; k++)
                                        ctx.LineTo(P(poly[k]), true, false);
                                    firstAnchor ??= P(poly[poly.Count / 2]);
                                }
                            }
                            geo.Freeze();
                            dc.DrawGeometry(null, pen, geo);
                            anchor = isCircle ? new Point(a.X, a.Y - r.Radius * scale) : (firstAnchor ?? a);
                        }
                        else if (r.DisplayContour.Count >= 3)
                        {
                            var geo = new StreamGeometry();
                            using (var ctx = geo.Open())
                            {
                                ctx.BeginFigure(P(r.DisplayContour[0]), false, false);
                                for (var k = 1; k < r.DisplayContour.Count; k++)
                                    ctx.LineTo(P(r.DisplayContour[k]), true, false);
                            }
                            geo.Freeze();
                            dc.DrawGeometry(null, pen, geo);
                            anchor = isCircle ? new Point(a.X, a.Y - r.Radius * scale) : P(r.DisplayContour[r.DisplayContour.Count / 2]);
                        }
                        else if ((isArc || r.Kind == MeasurementKind.Angle) && r.Radius > 0)
                        {
                            if (r.Kind == MeasurementKind.Angle && r.ExtensionLines.Count > 0)
                            {
                                var extPen = new Pen(brush, Math.Max(1.0, strokeW * 0.6)) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) };
                                extPen.Freeze();
                                foreach (var ext in r.ExtensionLines)
                                    for (var ei = 1; ei < ext.Count; ei++)
                                        dc.DrawLine(extPen, P(ext[ei - 1]), P(ext[ei]));
                            }
                            var rad = r.Radius * scale;
                            var sRad = r.StartAngleDegrees * Math.PI / 180.0;
                            var eRad = r.EndAngleDegrees * Math.PI / 180.0;
                            var p0 = new Point(a.X + rad * Math.Cos(sRad), a.Y - rad * Math.Sin(sRad));
                            var p1 = new Point(a.X + rad * Math.Cos(eRad), a.Y - rad * Math.Sin(eRad));
                            var largeArc = Math.Abs(r.EndAngleDegrees - r.StartAngleDegrees) > 180;
                            var geo = new StreamGeometry();
                            using (var ctx = geo.Open())
                            {
                                ctx.BeginFigure(p0, false, false);
                                ctx.ArcTo(p1, new Size(rad, rad), 0, largeArc, SweepDirection.Counterclockwise, true, false);
                            }
                            geo.Freeze();
                            dc.DrawGeometry(null, pen, geo);
                            var midRad = (sRad + eRad) * 0.5;
                            anchor = new Point(a.X + rad * Math.Cos(midRad), a.Y - rad * Math.Sin(midRad));
                        }
                        else if (isCircle && r.Radius > 0)
                        {
                            var rad = r.Radius * scale;
                            dc.DrawEllipse(null, pen, a, rad, rad);
                            dc.DrawLine(thinPen, new Point(a.X - 5, a.Y), new Point(a.X + 5, a.Y));
                            dc.DrawLine(thinPen, new Point(a.X, a.Y - 5), new Point(a.X, a.Y + 5));
                            anchor = new Point(a.X, a.Y - rad);
                        }
                        else if (r.Kind is MeasurementKind.Distance or MeasurementKind.Thickness)
                        {
                            var extPen = new Pen(brush, Math.Max(1.0, strokeW * 0.65)) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) };
                            extPen.Freeze();
                            foreach (var ext in r.ExtensionLines)
                            {
                                if (ext.Count < 2) continue;
                                var e0 = P(ext[0]); var e1 = P(ext[1]);
                                var ev = e1 - e0;
                                if (ev.Length > 1)
                                {
                                    ev.Normalize();
                                    dc.DrawLine(extPen, e0, e1 + ev * 5);
                                }
                            }
                            var da = a; var db = b;
                            var dimOff = progItem?.DimensionOffset ?? 0;
                            var dv = b - a;
                            if (Math.Abs(dimOff) > 1.0 && dv.Length > 2)
                            {
                                dv.Normalize();
                                var dn = new Vector(-dv.Y, dv.X);
                                var sOff = dimOff * scale;
                                da = a + dn * sOff;
                                db = b + dn * sOff;
                                var ovSign = Math.Sign(sOff);
                                dc.DrawLine(extPen, a, da + dn * (ovSign * 5));
                                dc.DrawLine(extPen, b, db + dn * (ovSign * 5));
                            }
                            if ((db - da).Length > 2)
                            {
                                dc.DrawLine(pen, da, db);
                                DrawArrowHead(dc, brush, da, db);
                                DrawArrowHead(dc, brush, db, da);
                            }
                            else
                            {
                                dc.DrawLine(pen, new Point(da.X - 5, da.Y), new Point(da.X + 5, da.Y));
                                dc.DrawLine(pen, new Point(da.X, da.Y - 5), new Point(da.X, da.Y + 5));
                            }
                            anchor = new Point((da.X + db.X) * 0.5, (da.Y + db.Y) * 0.5);
                        }
                        else if (MeasurementCatalog.IsPointKind(r.Kind) || r.Geometry.Count == 1)
                        {
                            dc.DrawLine(pen, new Point(a.X - 6, a.Y), new Point(a.X + 6, a.Y));
                            dc.DrawLine(pen, new Point(a.X, a.Y - 6), new Point(a.X, a.Y + 6));
                            dc.DrawEllipse(null, thinPen, a, 4, 4);
                            anchor = a;
                        }
                        else
                        {
                            if ((b - a).Length <= 3.0)
                            {
                                dc.DrawLine(pen, new Point(a.X - 6, a.Y), new Point(a.X + 6, a.Y));
                                dc.DrawLine(pen, new Point(a.X, a.Y - 6), new Point(a.X, a.Y + 6));
                                dc.DrawEllipse(null, thinPen, a, 4, 4);
                            }
                            else
                            {
                                dc.DrawLine(pen, a, b);
                            }
                            anchor = new Point((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
                        }

                        // Subtle subpixel edge dots
                        if (r.EdgePoints.Count > 0)
                        {
                            var step = Math.Max(1, r.EdgePoints.Count / 48);
                            for (var k = 0; k < r.EdgePoints.Count; k += step)
                                dc.DrawEllipse(EdgeDotBrush, null, P(r.EdgePoints[k]), 1.6, 1.6);
                        }

                        // Red X rejected outlier markers
                        if (r.RejectedEdgePoints.Count > 0)
                        {
                            var xPen = new Pen(OutlierBrush, 1.6); xPen.Freeze();
                            foreach (var rp in r.RejectedEdgePoints)
                            {
                                var q = P(rp);
                                dc.DrawLine(xPen, new Point(q.X - 3.5, q.Y - 3.5), new Point(q.X + 3.5, q.Y + 3.5));
                                dc.DrawLine(xPen, new Point(q.X - 3.5, q.Y + 3.5), new Point(q.X + 3.5, q.Y - 3.5));
                            }
                        }

                        // Denoise helper edges whose HideLabel == true
                        if (progItem?.HideLabel == true) continue;

                        // Callout label box
                        var dispName = LocalizationManager.IsDefaultLanguage ? r.Name : LocalizationManager.TranslateUi(r.Name);
                        var valStr = SingleMeasurementReport.MeasurementText(r, decimals);
                        var labelText = r.Value is double && double.IsFinite(r.Value.Value)
                            ? $"{prefix}{dispName}  {valStr} {r.Unit}"
                            : $"{prefix}{dispName}  {LocalizationManager.VerdictDisplay(r.Verdict, r.IsWarning)}";

                        var ft = new FormattedText(labelText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelFace, 12.5, brush, 1.0);
                        var boxW = ft.Width + 12;
                        var boxH = ft.Height + 6;
                        double lx, ly;
                        if (progItem?.LabelOffsetX is double ox && progItem?.LabelOffsetY is double oy)
                        {
                            lx = anchor.X + ox * scale;
                            ly = anchor.Y + oy * scale;
                        }
                        else
                        {
                            lx = anchor.X + 10;
                            ly = anchor.Y - boxH - 8;
                        }

                        // Place without overlapping existing labels using the UI-free Core LabelLayoutEngine
                        var reportBounds = new LayoutRect(8, 42, Math.Max(16, outW - 16), Math.Max(16, outH - 50));
                        var placedLayout = progItem?.LabelOffsetX is double && progItem?.LabelOffsetY is double
                            ? new LayoutRect(
                                Math.Clamp(lx, reportBounds.Left, Math.Max(reportBounds.Left, reportBounds.Right - boxW)),
                                Math.Clamp(ly, reportBounds.Top, Math.Max(reportBounds.Top, reportBounds.Bottom - boxH)),
                                boxW, boxH)
                            : LabelLayoutEngine.PlaceSingle(
                                new LayoutRect(lx, ly, boxW, boxH),
                                reportBounds,
                                placedLabels,
                                featureAnchor: new LayoutPoint(anchor.X, anchor.Y));
                        placedLabels.Add(placedLayout);
                        var rect = new Rect(placedLayout.X, placedLayout.Y, placedLayout.Width, placedLayout.Height);

                        // Leader line from anchor to nearest label box edge
                        var boxCenter = new Point(rect.X + rect.Width * 0.5, rect.Y + rect.Height * 0.5);
                        if (Math.Sqrt(Math.Pow(boxCenter.X - anchor.X, 2) + Math.Pow(boxCenter.Y - anchor.Y, 2)) > 16)
                        {
                            var leaderPen = new Pen(brush, 1.1) { DashStyle = DashStyles.Dash }; leaderPen.Freeze();
                            dc.DrawLine(leaderPen, anchor, ClosestPointOnRect(rect, anchor));
                        }

                        var boxPen = new Pen(brush, 1.2); boxPen.Freeze();
                        dc.DrawRoundedRectangle(LabelBg, boxPen, rect, 3, 3);
                        dc.DrawText(ft, new Point(rect.X + 6, rect.Y + 3));
                    }
                }

                if (run.Workpieces.Count > 1)
                {
                    foreach (var wp in run.Workpieces)
                        RenderItems(wp.Items, $"#{wp.Index} ");
                }
                else
                {
                    RenderItems(run.Items, "");
                }

                // Render user canvas annotations (text notes and graphical markers) so exported reports match workbench view
                if (program?.Annotations is { Count: > 0 } annotations)
                    DrawAnnotations(dc, annotations, scale);

                // Crisp top-left verdict & program watermark badge
                var isOverallWarn = run.Verdict == "OK" && run.HasWarning;
                var overallLabel = LocalizationManager.VerdictDisplay(run.Verdict, run.HasWarning);
                var overallBrush = isOverallWarn ? WarnBrush : run.Verdict == "OK" ? OkBrush : run.Verdict == "NG" ? NgBrush : FailBrush;
                var badgeText = $"{overallLabel}  |  {run.ProgramName}  ({run.Unit})";
                var badgeFt = new FormattedText(badgeText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, BadgeFace, 13.5, overallBrush, 1.0);
                var badgeRect = new Rect(10, 10, badgeFt.Width + 18, badgeFt.Height + 8);
                var badgePen = new Pen(overallBrush, 1.5); badgePen.Freeze();
                dc.DrawRoundedRectangle(LabelBg, badgePen, badgeRect, 4, 4);
                dc.DrawText(badgeFt, new Point(badgeRect.X + 9, badgeRect.Y + 4));
            }

            var rtb = new RenderTargetBitmap(outW, outH, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();

            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var ms = new MemoryStream();
            enc.Save(ms);
            pngBytes = ms.ToArray();
            bitmap = rtb;
            return true;
        }
        catch
        {
            bitmap = null;
            pngBytes = null;
            return false;
        }
    }

    private static void DrawArrowHead(DrawingContext dc, Brush brush, Point tip, Point tail)
    {
        var dx = tip.X - tail.X; var dy = tip.Y - tail.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 6) return;
        var ux = dx / len; var uy = dy / len;
        var px = -uy; var py = ux;
        const double headLen = 9.0, halfW = 3.8;
        var p1 = new Point(tip.X - ux * headLen + px * halfW, tip.Y - uy * headLen + py * halfW);
        var p2 = new Point(tip.X - ux * headLen - px * halfW, tip.Y - uy * headLen - py * halfW);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(tip, true, true);
            ctx.LineTo(p1, true, false);
            ctx.LineTo(p2, true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(brush, null, geo);
    }

    private static void DrawAnnotations(DrawingContext dc, IReadOnlyList<CanvasAnnotation> annotations, double scale)
    {
        static SolidColorBrush ParseBrush(string? hex, Color fallback)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(hex) && new BrushConverter().ConvertFromString(hex) is SolidColorBrush scb)
                {
                    var copy = new SolidColorBrush(scb.Color);
                    copy.Freeze();
                    return copy;
                }
            }
            catch { }
            return Freeze(fallback);
        }

        foreach (var ann in annotations)
        {
            if (ann is null) continue;
            var pos = new Point(ann.X * scale, ann.Y * scale);
            var w = Math.Max(24, ann.Width * scale);
            var h = Math.Max(20, ann.Height * scale);
            var op = Math.Clamp(ann.OpacityPercent, 10, 100) / 100.0;
            var bgBrush = ParseBrush(ann.BackgroundColorHex, Color.FromRgb(255, 245, 157));
            var fgBrush = ParseBrush(ann.TextColorHex, Color.FromRgb(17, 24, 39));

            dc.PushTransform(new RotateTransform(ann.AngleDegrees, pos.X + w * 0.5, pos.Y + h * 0.5));
            if (string.Equals(ann.Kind, "marker", StringComparison.OrdinalIgnoreCase))
            {
                var pen = new Pen(bgBrush, 2.2); pen.Freeze();
                var shape = (ann.MarkerShape ?? "arrow").ToLowerInvariant();
                if (shape == "circle")
                    dc.DrawEllipse(null, pen, new Point(pos.X + w * 0.5, pos.Y + h * 0.5), w * 0.5, h * 0.5);
                else if (shape == "rect")
                    dc.DrawRectangle(null, pen, new Rect(pos.X, pos.Y, w, h));
                else
                {
                    var p0 = new Point(pos.X, pos.Y + h * 0.5);
                    var p1 = new Point(pos.X + w, pos.Y + h * 0.5);
                    dc.DrawLine(pen, p0, p1);
                    DrawArrowHead(dc, bgBrush, p1, p0);
                }
                if (!string.IsNullOrWhiteSpace(ann.Text))
                {
                    var ft = new FormattedText(ann.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelFace, Math.Clamp(ann.FontSize, 9, 28), bgBrush, 1.0);
                    dc.DrawText(ft, new Point(pos.X, Math.Max(2, pos.Y - ft.Height - 2)));
                }
            }
            else
            {
                var rect = new Rect(pos.X, pos.Y, w, h);
                var borderPen = new Pen(fgBrush, 1.1); borderPen.Freeze();
                dc.PushOpacity(op);
                dc.DrawRoundedRectangle(bgBrush, borderPen, rect, 3, 3);
                dc.Pop();
                if (!string.IsNullOrWhiteSpace(ann.Text))
                {
                    var ft = new FormattedText(ann.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelFace, Math.Clamp(ann.FontSize, 8, 36), fgBrush, 1.0)
                    {
                        MaxTextWidth = Math.Max(12, w - 8),
                        MaxTextHeight = Math.Max(12, h - 6)
                    };
                    dc.DrawText(ft, new Point(rect.Left + 4, rect.Top + 3));
                }
            }
            dc.Pop();
        }
    }

    private static Point ClosestPointOnRect(Rect r, Point p) =>
        new(Math.Clamp(p.X, r.Left, r.Right), Math.Clamp(p.Y, r.Top, r.Bottom));
}
