using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.Core;

namespace FlashMeasure.App.Controls;

/// <summary>
/// Dedicated industrial preview canvas for the registered location template (.qgsm contours + ROI crop or DXF wireframe).
/// Used in both the compact sidebar Template Info Card thumbnail and the expanded Template Details inspector.
/// </summary>
public sealed class TemplatePreviewCanvas : FrameworkElement
{
    private TemplateSettings? _template;
    private BitmapSource? _refImage;
    private IReadOnlyList<List<ImagePoint>>? _modelContours;
    private IReadOnlyList<CanvasCadShape>? _cadShapes;
    private bool _isSelected;
    private double _zoom = 1.0;
    private Vector _pan;
    private bool _panning;
    private Point _lastMouse;

    public bool CompactMode { get; set; }
    public bool ShowCrosshair { get; set; } = true;
    public bool InteractiveViewport { get; set; }

    public TemplatePreviewCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        SizeChanged += (_, _) => InvalidateVisual();
    }

    public void FitToView()
    {
        _zoom = 1.0;
        _pan = new Vector();
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!InteractiveViewport) return;
        var factor = Math.Pow(1.18, e.Delta / 120.0);
        var nextZoom = Math.Clamp(_zoom * factor, 0.35, 16.0);
        var cursor = e.GetPosition(this);
        var cx = ActualWidth * 0.5;
        var cy = ActualHeight * 0.5;
        var ratio = nextZoom / _zoom;
        _pan = new Vector(
            cursor.X - cx - (cursor.X - cx - _pan.X) * ratio,
            cursor.Y - cy - (cursor.Y - cy - _pan.Y) * ratio);
        _zoom = nextZoom;
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (!InteractiveViewport) return;
        if (e.ChangedButton == MouseButton.Middle && e.ClickCount >= 2)
        {
            FitToView();
            e.Handled = true;
            return;
        }
        if (e.ChangedButton is MouseButton.Left or MouseButton.Middle)
        {
            _panning = true;
            _lastMouse = e.GetPosition(this);
            CaptureMouse();
            Cursor = Cursors.ScrollAll;
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!InteractiveViewport || !_panning) return;
        var cur = e.GetPosition(this);
        _pan += cur - _lastMouse;
        _lastMouse = cur;
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_panning) return;
        _panning = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        Cursor = InteractiveViewport ? Cursors.Hand : Cursors.Arrow;
        e.Handled = true;
    }

    public void SetState(
        TemplateSettings? template,
        BitmapSource? referenceImage,
        IReadOnlyList<List<ImagePoint>>? modelContours,
        IReadOnlyList<CanvasCadShape>? cadShapes,
        bool isSelected = false)
    {
        _template = template;
        _refImage = referenceImage;
        _modelContours = modelContours;
        _cadShapes = cadShapes;
        _isSelected = isSelected;
        InvalidateVisual();
    }

    private static SolidColorBrush Hex(string h)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!;
        b.Freeze();
        return b;
    }

    private static readonly Brush StageBg = Hex("#0E141D");
    private static readonly Brush CadGridBrush = Hex("#1C2A3C");
    private static readonly Brush FrameIdleBrush = Hex("#334155");
    private static readonly Brush FrameSelectedBrush = Hex("#2563EB");
    private static readonly Brush RoiPenBrush = Hex("#38BDF8");
    private static readonly Brush CadLineBrush = Hex("#00E5FF");
    private static readonly Brush ContourHaloBrush = Hex("#AA000000");
    private static readonly Brush ContourGreenBrush = Hex("#24E66B");
    private static readonly Brush CrosshairBrush = Hex("#FDE047");
    private static readonly Brush MaskFillBrush = Hex("#48EF4444");
    private static readonly Brush MaskStrokeBrush = Hex("#FF5252");
    private static readonly Brush VeilBrush = Hex("#58080C12");
    private static readonly Brush MutedTextBrush = Hex("#8A9AB0");
    private static readonly Brush SubtleTextBrush = Hex("#64748B");

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 8 || h < 8) return;

        var fullRect = new Rect(0, 0, w, h);
        dc.DrawRectangle(StageBg, null, fullRect);

        var t = _template;
        if (t is null || !t.Enabled)
        {
            DrawEmptyPlaceholder(dc, w, h);
            dc.DrawRectangle(null, new Pen(_isSelected ? FrameSelectedBrush : FrameIdleBrush, _isSelected ? 1.5 : 1.0), new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
            return;
        }

        var isDxf = string.Equals(t.SourceKind, "dxf", StringComparison.OrdinalIgnoreCase);
        if (!TryComputeBounds(t, isDxf, out var minX, out var minY, out var maxX, out var maxY))
        {
            DrawEmptyPlaceholder(dc, w, h);
            dc.DrawRectangle(null, new Pen(_isSelected ? FrameSelectedBrush : FrameIdleBrush, _isSelected ? 1.5 : 1.0), new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
            return;
        }

        var bw = Math.Max(4.0, maxX - minX);
        var bh = Math.Max(4.0, maxY - minY);
        var padFrac = CompactMode ? 0.08 : 0.12;
        var vMinX = minX - bw * padFrac;
        var vMinY = minY - bh * padFrac;
        var vW = bw * (1.0 + 2.0 * padFrac);
        var vH = bh * (1.0 + 2.0 * padFrac);

        var margin = CompactMode ? 3.0 : InteractiveViewport ? 24.0 : 8.0;
        var baseScale = Math.Min(Math.Max(1.0, w - margin * 2) / vW, Math.Max(1.0, h - margin * 2) / vH);
        var scale = InteractiveViewport ? baseScale * _zoom : baseScale;
        var ox = (w - vW * scale) * 0.5 - vMinX * scale + (InteractiveViewport ? _pan.X : 0.0);
        var oy = (h - vH * scale) * 0.5 - vMinY * scale + (InteractiveViewport ? _pan.Y : 0.0);

        Point Map(double ix, double iy) => new(ox + ix * scale, oy + iy * scale);

        dc.PushClip(new RectangleGeometry(fullRect));
        try
        {
            if (!isDxf && _refImage is { PixelWidth: > 0, PixelHeight: > 0 } img)
            {
                RenderOptions.SetBitmapScalingMode(this, scale >= 2.0 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
                var imgRect = new Rect(ox, oy, img.PixelWidth * scale, img.PixelHeight * scale);
                dc.DrawImage(img, imgRect);

                // Subtle outer veil around template ROI box
                var rL = Math.Min(t.Roi.X1, t.Roi.X2);
                var rT = Math.Min(t.Roi.Y1, t.Roi.Y2);
                var rR = Math.Max(t.Roi.X1, t.Roi.X2);
                var rB = Math.Max(t.Roi.Y1, t.Roi.Y2);
                if (rR - rL >= 4 && rB - rT >= 4)
                {
                    var roiRect = new Rect(Map(rL, rT), Map(rR, rB));
                    if (roiRect.Top > 0) dc.DrawRectangle(VeilBrush, null, new Rect(0, 0, w, roiRect.Top));
                    if (roiRect.Bottom < h) dc.DrawRectangle(VeilBrush, null, new Rect(0, roiRect.Bottom, w, h - roiRect.Bottom));
                    if (roiRect.Left > 0) dc.DrawRectangle(VeilBrush, null, new Rect(0, roiRect.Top, roiRect.Left, roiRect.Height));
                    if (roiRect.Right < w) dc.DrawRectangle(VeilBrush, null, new Rect(roiRect.Right, roiRect.Top, w - roiRect.Right, roiRect.Height));
                    var roiPen = new Pen(RoiPenBrush, CompactMode ? 0.9 : 1.2) { DashStyle = new DashStyle([4, 2.5], 0) };
                    roiPen.Freeze();
                    dc.DrawRectangle(null, roiPen, roiRect);

                    if (t.IgnoreMasks is { Count: > 0 })
                    {
                        var maskPen = new Pen(MaskStrokeBrush, CompactMode ? 0.8 : 1.1) { DashStyle = new DashStyle([3, 2], 0) };
                        maskPen.Freeze();
                        foreach (var m in t.IgnoreMasks)
                        {
                            var mr = new Rect(
                                roiRect.Left + m.X1 * roiRect.Width,
                                roiRect.Top + m.Y1 * roiRect.Height,
                                Math.Max(2, (m.X2 - m.X1) * roiRect.Width),
                                Math.Max(2, (m.Y2 - m.Y1) * roiRect.Height));
                            dc.DrawRectangle(MaskFillBrush, maskPen, mr);
                        }
                    }
                }
            }
            else
            {
                // CAD blueprint grid background
                var gridStep = CompactMode ? 14.0 : 20.0;
                var gridPen = new Pen(CadGridBrush, 0.8);
                gridPen.Freeze();
                for (double gx = gridStep; gx < w; gx += gridStep)
                    dc.DrawLine(gridPen, new Point(gx, 0), new Point(gx, h));
                for (double gy = gridStep; gy < h; gy += gridStep)
                    dc.DrawLine(gridPen, new Point(0, gy), new Point(w, gy));

                // Draw cyan CAD wireframe when DXF shapes are available
                if (_cadShapes is { Count: > 0 })
                    DrawCadShapes(dc, Map);
            }

            // Draw exact trained GenericShapeModel (.qgsm) green contours
            if (_modelContours is { Count: > 0 })
            {
                var haloPen = new Pen(ContourHaloBrush, CompactMode ? 2.0 : 2.8)
                {
                    LineJoin = PenLineJoin.Round,
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                var greenPen = new Pen(ContourGreenBrush, CompactMode ? 1.15 : 1.6)
                {
                    LineJoin = PenLineJoin.Round,
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                haloPen.Freeze();
                greenPen.Freeze();
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    foreach (var poly in _modelContours)
                    {
                        if (poly.Count < 2) continue;
                        ctx.BeginFigure(Map(poly[0].X, poly[0].Y), false, false);
                        for (var i = 1; i < poly.Count; i++)
                            ctx.LineTo(Map(poly[i].X, poly[i].Y), true, false);
                    }
                }
                geo.Freeze();
                dc.DrawGeometry(null, haloPen, geo);
                dc.DrawGeometry(null, greenPen, geo);
            }

            if (ShowCrosshair && !CompactMode && double.IsFinite(t.ReferenceX) && double.IsFinite(t.ReferenceY) && (t.ReferenceX != 0 || t.ReferenceY != 0))
            {
                var c = Map(t.ReferenceX, t.ReferenceY);
                var crossPen = new Pen(CrosshairBrush, 1.3);
                crossPen.Freeze();
                dc.DrawLine(crossPen, new Point(c.X - 7, c.Y), new Point(c.X + 7, c.Y));
                dc.DrawLine(crossPen, new Point(c.X, c.Y - 7), new Point(c.X, c.Y + 7));
            }

            if (!CompactMode)
            {
                var badge = isDxf
                    ? UiStrings.L("DXF 轮廓模板", "DXF Contour")
                    : $"ROI {Math.Abs(t.Roi.X2 - t.Roi.X1):0}×{Math.Abs(t.Roi.Y2 - t.Roi.Y1):0} px";
                var ft = MakeText(badge, 10, Brushes.White, FontWeights.SemiBold);
                dc.DrawRoundedRectangle(Hex("#CC0B1524"), new Pen(Hex("#476484"), 0.9), new Rect(6, 6, ft.Width + 10, ft.Height + 4), 2, 2);
                dc.DrawText(ft, new Point(11, 8));
            }
        }
        finally
        {
            dc.Pop();
        }

        dc.DrawRectangle(null, new Pen(_isSelected ? FrameSelectedBrush : FrameIdleBrush, _isSelected ? 1.5 : 1.0), new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
    }

    private void DrawCadShapes(DrawingContext dc, Func<double, double, Point> map)
    {
        var pen = new Pen(CadLineBrush, CompactMode ? 1.0 : 1.3)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();
        foreach (var s in _cadShapes!)
        {
            var k = s.Kind.ToLowerInvariant();
            if (k == "line" && IsFinite(s.X1, s.Y1, s.X2, s.Y2))
            {
                dc.DrawLine(pen, map(s.X1, s.Y1), map(s.X2, s.Y2));
            }
            else if (k == "circle" && IsFinite(s.X1, s.Y1, s.X2, s.Y2))
            {
                var c = map(s.X1, s.Y1);
                var r = (map(s.X2, s.Y2) - c).Length;
                if (r > 0.5) dc.DrawEllipse(null, pen, c, r, r);
            }
            else if (k == "arc" && IsFinite(s.X1, s.Y1, s.X2, s.Y2) && s.ArcStart is double st && s.ArcEnd is double en)
            {
                var c = map(s.X1, s.Y1);
                var r = (map(s.X2, s.Y2) - c).Length;
                if (r > 0.5)
                {
                    var span = en - st;
                    if (span <= 0) span += 360;
                    var steps = Math.Max(10, (int)Math.Ceiling(span / 6));
                    var g = new StreamGeometry();
                    using (var ctx = g.Open())
                        for (var i = 0; i <= steps; i++)
                        {
                            var ang = (st + span * i / steps) * Math.PI / 180.0;
                            var pt = new Point(c.X + r * Math.Cos(ang), c.Y - r * Math.Sin(ang));
                            if (i == 0) ctx.BeginFigure(pt, false, false);
                            else ctx.LineTo(pt, true, false);
                        }
                    g.Freeze();
                    dc.DrawGeometry(null, pen, g);
                }
            }
            else if (s.Polyline is { Count: > 1 } poly)
            {
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(map(poly[0].X, poly[0].Y), false, false);
                    for (var i = 1; i < poly.Count; i++)
                        ctx.LineTo(map(poly[i].X, poly[i].Y), true, false);
                }
                g.Freeze();
                dc.DrawGeometry(null, pen, g);
            }
        }
    }

    private void DrawEmptyPlaceholder(DrawingContext dc, double w, double h)
    {
        var dashPen = new Pen(Hex("#2C3D52"), 1.0) { DashStyle = new DashStyle([4, 3], 0) };
        dashPen.Freeze();
        var inset = CompactMode ? 7.0 : 18.0;
        if (w > inset * 2 + 8 && h > inset * 2 + 8)
            dc.DrawRectangle(null, dashPen, new Rect(inset, inset, w - inset * 2, h - inset * 2));

        var title = CompactMode
            ? UiStrings.L("未建立", "None")
            : UiStrings.L("尚未建立定位模板", "No Location Template");
        var ft = MakeText(title, CompactMode ? 9.5 : 11.5, MutedTextBrush, FontWeights.SemiBold);
        if (CompactMode)
        {
            dc.DrawText(ft, new Point((w - ft.Width) * 0.5, (h - ft.Height) * 0.5));
            return;
        }
        var sub = MakeText(UiStrings.L("点下方「框选模板」或「导入 DXF…」", "Click Frame ROI or Import DXF… below"), 10, SubtleTextBrush, FontWeights.Normal);
        var totalH = ft.Height + sub.Height + 4;
        var topY = (h - totalH) * 0.5;
        dc.DrawText(ft, new Point((w - ft.Width) * 0.5, topY));
        dc.DrawText(sub, new Point((w - sub.Width) * 0.5, topY + ft.Height + 4));
    }

    private bool TryComputeBounds(TemplateSettings t, bool isDxf, out double minX, out double minY, out double maxX, out double maxY)
    {
        double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity;
        double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;

        void Include(double x, double y)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y)) return;
            if (x < x0) x0 = x;
            if (y < y0) y0 = y;
            if (x > x1) x1 = x;
            if (y > y1) y1 = y;
        }

        if (!isDxf && IsFinite(t.Roi.X1, t.Roi.Y1, t.Roi.X2, t.Roi.Y2) &&
            Math.Abs(t.Roi.X2 - t.Roi.X1) >= 4 && Math.Abs(t.Roi.Y2 - t.Roi.Y1) >= 4)
        {
            Include(t.Roi.X1, t.Roi.Y1);
            Include(t.Roi.X2, t.Roi.Y2);
            minX = x0; minY = y0; maxX = x1; maxY = y1;
            return true;
        }

        if (_modelContours is { Count: > 0 })
        {
            foreach (var poly in _modelContours)
                foreach (var pt in poly)
                    Include(pt.X, pt.Y);
        }

        if (isDxf && _cadShapes is { Count: > 0 })
        {
            foreach (var s in _cadShapes)
            {
                var k = s.Kind.ToLowerInvariant();
                if (k == "line") { Include(s.X1, s.Y1); Include(s.X2, s.Y2); }
                else if (k is "circle" or "arc")
                {
                    var r = double.Hypot(s.X2 - s.X1, s.Y2 - s.Y1);
                    Include(s.X1 - r, s.Y1 - r);
                    Include(s.X1 + r, s.Y1 + r);
                }
                else if (s.Polyline is { Count: > 0 } poly)
                {
                    foreach (var p in poly) Include(p.X, p.Y);
                }
            }
        }

        if (!double.IsFinite(x0) && IsFinite(t.Roi.X1, t.Roi.Y1, t.Roi.X2, t.Roi.Y2) &&
            Math.Abs(t.Roi.X2 - t.Roi.X1) >= 4 && Math.Abs(t.Roi.Y2 - t.Roi.Y1) >= 4)
        {
            Include(t.Roi.X1, t.Roi.Y1);
            Include(t.Roi.X2, t.Roi.Y2);
        }

        minX = x0; minY = y0; maxX = x1; maxY = y1;
        return double.IsFinite(minX) && double.IsFinite(maxX) && (maxX - minX >= 1 || maxY - minY >= 1);
    }

    private static bool IsFinite(params double[] vals) => vals.All(double.IsFinite);

    private static FormattedText MakeText(string text, double size, Brush brush, FontWeight weight)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), size, brush, 1.0);
        ft.SetFontWeight(weight);
        return ft;
    }
}
