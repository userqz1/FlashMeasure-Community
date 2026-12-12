using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.Core.Instrument;

namespace FlashMeasure.App.Controls;

public sealed partial class MeasurementCanvas
{
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(BackgroundBrush, null, new Rect(RenderSize));
        if (!HasViewport)
        {
            // Subtle optical reticle crosshair when empty (avoids duplicating parent EmptyHint text)
            var cx = ActualWidth / 2;
            var cy = ActualHeight / 2;
            var reticle = new Pen(Brush("#1F252E"), 1);
            dc.DrawLine(reticle, new Point(0, cy), new Point(ActualWidth, cy));
            dc.DrawLine(reticle, new Point(cx, 0), new Point(cx, ActualHeight));
            var r = Math.Min(ActualWidth, ActualHeight) * 0.36;
            if (r > 24) dc.DrawEllipse(null, reticle, new Point(cx, cy), r, r);
            return;
        }
        var (scale, origin) = View();
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        var imageRect = new Rect(origin, new Size(ContentWidth * scale, ContentHeight * scale));
        if (HasImage)
        {
            dc.DrawImage(_image!, imageRect);
            if (_showPositioningGuide) DrawPositioningGuide(dc, imageRect);
            if (_showSaturatedPixels) DrawSaturatedOverlay(dc, imageRect);
        }
        else
        {
            // Pure offline CAD blueprint viewport (renders DXF cleanly without a camera photo)
            dc.DrawRectangle(Brush("#0E1520"), null, imageRect);
            DrawCoordinateGrid(dc, imageRect, scale);
        }
        if (_showGrid && HasImage) DrawCoordinateGrid(dc, imageRect, scale);
        dc.DrawRectangle(null, new Pen(Brush(HasImage ? "#3B424D" : "#355070"), 1), imageRect);
        if (_showCad && _cadShapes.Count > 0) DrawCadShapes(dc);
        // Lay out measurement labels and matched-template pose badges together via LabelLayoutEngine after drawing geometry.
        var labels = new List<OverlayLabel>();
        if (HasImage && _edgeDisplayMode != "hidden" && _matchedTemplates.Count > 0)
            DrawMatchedTemplateOverlays(dc, labels);
        if (_edgeDisplayMode != "hidden")
        {
            foreach (var item in _overlays.OrderBy(item => item.Id == _guidedFirstId ? 2 : item.Id == _selectedId ? 1 : 0))
            {
                if (!IsFinite(item.X1, item.Y1, item.X2, item.Y2)) continue;
                var isEditingThis = _editingOrigin is not null && item.Id == _editingOrigin.Id;
                var active = isEditingThis
                    ? (_editingHandle == "dim-offset"
                        ? item with { DimensionOffset = _editDimOffset }
                        : item.RoiX1.HasValue
                            ? item with { RoiX1 = _editX1, RoiY1 = _editY1, RoiX2 = _editX2, RoiY2 = _editY2, SearchWidth = _editSearchWidth, RoiArcStart = (item.Kind.Equals("arc", StringComparison.OrdinalIgnoreCase) || (item.Kind.Equals("circular-pitch", StringComparison.OrdinalIgnoreCase) && item.RoiArcStart.HasValue)) ? _editArcStart : item.RoiArcStart, RoiArcEnd = (item.Kind.Equals("arc", StringComparison.OrdinalIgnoreCase) || (item.Kind.Equals("circular-pitch", StringComparison.OrdinalIgnoreCase) && item.RoiArcEnd.HasValue)) ? _editArcEnd : item.RoiArcEnd }
                            : item with { X1 = _editX1, Y1 = _editY1, X2 = _editX2, Y2 = _editY2, SearchWidth = _editSearchWidth, ArcStart = (item.Kind.Equals("arc", StringComparison.OrdinalIgnoreCase) || (item.Kind.Equals("circular-pitch", StringComparison.OrdinalIgnoreCase) && item.ArcStart.HasValue)) ? _editArcStart : item.ArcStart, ArcEnd = (item.Kind.Equals("arc", StringComparison.OrdinalIgnoreCase) || (item.Kind.Equals("circular-pitch", StringComparison.OrdinalIgnoreCase) && item.ArcEnd.HasValue)) ? _editArcEnd : item.ArcEnd })
                    : item;
                var isSelected = active.Id == _selectedId;
                var isGuidedFirst = !string.IsNullOrEmpty(_guidedFirstId) && active.Id == _guidedFirstId;
                var isSecondary = !isSelected && _secondaryHighlightIds.Contains(active.Id);
                var isHovered = !isSelected && !_drawing && !_panning && !string.IsNullOrEmpty(_hoverOverlayId) && active.Id == _hoverOverlayId;
                DrawOverlay(dc, active, isSelected, false, labels, isSecondary, isHovered, isGuidedFirst, isEditingThis);
            }
        }
        string? liveBadge = null;
        if (_drawing)
        {
            var effEnd = (_drawingTool is "line" or "datum" or "edge-point") && (Keyboard.Modifiers & ModifierKeys.Shift) != 0
                ? Snap45(_start, _end)
                : _end;
            double? previewStart = null, previewEnd = null;
            if (_drawingTool == "arc")
            {
                var mid = Math.Atan2(_start.Y - effEnd.Y, effEnd.X - _start.X) * 180.0 / Math.PI;
                previewStart = mid - 45;
                previewEnd = mid + 45;
            }
            if (_drawingTool == "mask")
            {
                var mr = new Rect(ToScreen(_start), ToScreen(effEnd));
                dc.DrawRectangle(Brush("#38FF3B3B"), new Pen(OutlierBrush, 1.5) { DashStyle = DashStyles.Dash }, mr);
                dc.DrawLine(new Pen(Brush("#AAFF4D4F"), 1.0), mr.TopLeft, mr.BottomRight);
                dc.DrawLine(new Pen(Brush("#AAFF4D4F"), 1.0), mr.TopRight, mr.BottomLeft);
                liveBadge = $"屏蔽区 {Math.Abs(effEnd.X - _start.X):0.0} × {Math.Abs(effEnd.Y - _start.Y):0.0} px";
            }
            else if (_drawingTool == "edge-point")
            {
                DrawEdgePointScanPreview(dc, _start, effEnd, 12.0);
                liveBadge = FormatDragBadge(_drawingTool, _start, effEnd);
            }
            else if (_drawingTool == "template")
            {
                var tx1 = Math.Min(_start.X, effEnd.X);
                var ty1 = Math.Min(_start.Y, effEnd.Y);
                var tx2 = Math.Max(_start.X, effEnd.X);
                var ty2 = Math.Max(_start.Y, effEnd.Y);
                DrawTemplateEdgePreview(dc, new Rect(tx1, ty1, Math.Max(0, tx2 - tx1), Math.Max(0, ty2 - ty1)), drawFrame: true);
                var (cCnt, pCnt) = FlashMeasure.Core.MeasurementEngine.CountContoursInRect(_smartEdges, tx1, ty1, tx2, ty2);
                liveBadge = pCnt > 0
                    ? $"模板区域 {tx2 - tx1:0.0} × {ty2 - ty1:0.0} px · 预览 {cCnt} 条边缘 ({pCnt} 点)"
                    : $"模板区域 {tx2 - tx1:0.0} × {ty2 - ty1:0.0} px · 框内暂无明显边缘";
            }
            else
            {
                var previewSw = _drawingTool is "line" or "datum" ? 10.0 : 12.0;
                DrawOverlay(dc, new CanvasOverlay("", _drawingTool, _start.X, _start.Y,
                    effEnd.X, effEnd.Y, "", "", null, previewStart, previewEnd, SearchWidth: previewSw), true, true, labels);
                liveBadge = FormatDragBadge(_drawingTool, _start, effEnd);
            }
        }
        else if (_clickPts.Count > 0 && _pointer is { } clickCur)
        {
            liveBadge = DrawMultiClickPreview(dc, clickCur, labels);
        }
        else if (_editingHandle is not null && _editingOrigin is not null)
        {
            var curR = Math.Sqrt(Math.Pow(_editX2 - _editX1, 2) + Math.Pow(_editY2 - _editY1, 2));
            var curIn = Math.Max(0, curR - _editSearchWidth);
            var curOut = curR + _editSearchWidth;
            liveBadge = _editingHandle switch
            {
                "dim-offset" => $"尺寸线偏移 {_editDimOffset:+0.0;-0.0;0} px（双击复位）",
                "sw+" or "sw-" => $"搜索框总宽 {_editSearchWidth * 2:0.0} px（半宽 ±{_editSearchWidth:0.0} · Shift 对称）",
                "sw-circle" => $"搜索半宽 ±{_editSearchWidth:0.0} px",
                "sw-circle-out" => $"外环 R {curOut:0.0} · 内环 R {curIn:0.0} · 环宽 {_editSearchWidth * 2:0.0} px（Shift 对称）",
                "sw-circle-in" => $"内环 R {curIn:0.0} · 外环 R {curOut:0.0} · 环宽 {_editSearchWidth * 2:0.0} px（Shift 对称）",
                "r-circle" => $"整体圆环 R {curR:0.0} px（内 {curIn:0.0} ～ 外 {curOut:0.0}）",
                "arc-start" or "arc-end" => $"圆弧角 {_editArcStart:0.0}° ～ {_editArcEnd:0.0}°（跨度 {_editArcEnd - _editArcStart:0.0}°）",
                "arc-p1" or "arc-p2" or "arc-p3" =>
                    $"R {curR:0.0} px  ∠ {_editArcStart:0.0}°～{_editArcEnd:0.0}°",
                "c1" or "c2" or "c3" =>
                    $"∅ {curR * 2:0.0} px  (R {curR:0.0})",
                _ when _editingOrigin.Kind.Equals("template", StringComparison.OrdinalIgnoreCase) =>
                    FormatTemplateResizeBadge(_editX1, _editY1, _editX2, _editY2),
                _ when _editingOrigin.IsRectRoi || _editingOrigin.Kind.Equals("rectangle", StringComparison.OrdinalIgnoreCase) =>
                    $"宽 {Math.Abs(_editX2 - _editX1):0.0} × 高 {Math.Abs(_editY2 - _editY1):0.0} px",
                _ when _editingOrigin.Kind.Equals("circle", StringComparison.OrdinalIgnoreCase) =>
                    $"∅ {curR * 2:0.0} px  (R {curR:0.0})",
                _ when _editingOrigin.Kind.Equals("line", StringComparison.OrdinalIgnoreCase) || _editingOrigin.Kind.Equals("point", StringComparison.OrdinalIgnoreCase) || _editingOrigin.Kind.Equals("dimension", StringComparison.OrdinalIgnoreCase) =>
                    $"L {curR:0.0} px  ∠ {Math.Atan2(_editY2 - _editY1, _editX2 - _editX1) * 180.0 / Math.PI:0.0}°",
                _ => null
            };
        }
        else if (_smartSnapEnabled && (_hoverSnapLine is not null || _hoverSnapCircle is not null || _hoverSnapEdgePoint is not null || _hoverSnapTemplate is not null))
        {
            var glowPen = new Pen(Brush("#55FF9800"), 6.0);
            var snapPen = new Pen(SnapHoverBrush, 2.3);
            if (_hoverSnapTemplate is { } st)
            {
                DrawTemplateEdgePreview(dc, new Rect(st.X1, st.Y1, Math.Max(0, st.X2 - st.X1), Math.Max(0, st.Y2 - st.Y1)), drawFrame: true);
                liveBadge = $"智能吸附模板 {st.X2 - st.X1:0.0} × {st.Y2 - st.Y1:0.0} px · {st.ContourCount} 条边缘（单击确认 / 拖拽自选 / Alt手动）";
            }
            else if (_hoverSnapEdgePoint is { } sep)
            {
                var sp = ToScreen(new Point(sep.X, sep.Y));
                var sa = ToScreen(new Point(sep.ScanX1, sep.ScanY1));
                var sb = ToScreen(new Point(sep.ScanX2, sep.ScanY2));
                var sDir = sb - sa;
                if (sDir.Length > 1) sDir.Normalize();
                dc.DrawLine(glowPen, sa, sb);
                dc.DrawLine(snapPen, sa, sb);
                DrawFilledArrowHead(dc, SnapHoverBrush, sb, -sDir, true);
                DrawCross(dc, sp, WhiteBrush, 6);
                dc.DrawEllipse(SnapHoverBrush, new Pen(WhiteBrush, 1.2), sp, 3.8, 3.8);
                liveBadge = "智能吸附边缘点（单击确认 · 拖拽自定方向 · 按住 Alt 手动）";
            }
            else if (_hoverSnapLine is { } sl)
            {
                var sa = ToScreen(new Point(sl.X1, sl.Y1));
                var sb = ToScreen(new Point(sl.X2, sl.Y2));
                dc.DrawLine(glowPen, sa, sb);
                dc.DrawLine(snapPen, sa, sb);
                dc.DrawEllipse(SnapHoverBrush, null, sa, 3.5, 3.5);
                dc.DrawEllipse(SnapHoverBrush, null, sb, 3.5, 3.5);
                liveBadge = $"智能吸附直边 L {sl.Length:0.0} px（单击确认 · 按住 Alt 手动）";
            }
            else if (_hoverSnapCircle is { } sc)
            {
                var scCenter = ToScreen(new Point(sc.CenterX, sc.CenterY));
                var scRad = sc.Radius * scale;
                if (_hoverSnapIsArc && !sc.IsClosed && sc.EndAngleDegrees > sc.StartAngleDegrees && sc.EndAngleDegrees - sc.StartAngleDegrees < 359.5)
                {
                    DrawArcPath(dc, glowPen, scCenter, scRad, sc.StartAngleDegrees, sc.EndAngleDegrees);
                    DrawArcPath(dc, snapPen, scCenter, scRad, sc.StartAngleDegrees, sc.EndAngleDegrees);
                    liveBadge = $"智能吸附圆弧 R {sc.Radius:0.0} px（单击确认 · 按住 Alt 手动）";
                }
                else
                {
                    dc.DrawEllipse(null, glowPen, scCenter, scRad, scRad);
                    dc.DrawEllipse(null, snapPen, scCenter, scRad, scRad);
                    DrawCross(dc, scCenter, SnapHoverBrush, 5);
                    liveBadge = $"智能吸附圆 ∅ {sc.Radius * 2:0.0} px（单击确认 · 按住 Alt 手动）";
                }
            }
        }
        if (_annotations.Count > 0) DrawAnnotations(dc, scale);
        if (_edgeDisplayMode != "hidden")
        {
            if (_showLabels) DrawLabels(dc, labels, scale);
            else
            {
                var poseOnly = labels.Where(l => l.IsPoseBadge).ToList();
                if (poseOnly.Count > 0) DrawLabels(dc, poseOnly, scale);
                else _lastPlacedLabels = [];
            }
        }
        else _lastPlacedLabels = [];
        if (!string.IsNullOrEmpty(liveBadge) && _pointer is { } badgePtr)
            DrawLiveBadge(dc, ToScreen(badgePtr), liveBadge);
        if (_magnifierEnabled && HasImage && _pointer is { } magPt && WithinImage(magPt)) DrawMagnifier(dc, magPt);
        if (HasImage && _zoom > 1.05) DrawOverviewMinimap(dc);
        dc.Pop();
    }

    private bool TryGetMinimapRect(out Rect mapRect)
    {
        mapRect = Rect.Empty;
        if (!HasImage || _zoom <= 1.05 || ActualWidth < 260 || ActualHeight < 200) return false;
        const double maxW = 132, maxH = 98, pad = 10;
        var aspect = (double)_image!.PixelWidth / Math.Max(1, _image.PixelHeight);
        double w, h;
        if (aspect >= maxW / maxH) { w = maxW; h = Math.Max(42, maxW / aspect); }
        else { h = maxH; w = Math.Max(52, maxH * aspect); }
        mapRect = new Rect(ActualWidth - w - pad, ActualHeight - h - pad, w, h);
        return true;
    }

    private void DrawOverviewMinimap(DrawingContext dc)
    {
        if (!TryGetMinimapRect(out var map)) return;
        var frame = map; frame.Inflate(2, 2);
        dc.DrawRectangle(Brush("#D80A0D12"), new Pen(Brush("#7094A8C0"), 1), frame);
        dc.DrawImage(_image!, map);
        // Compute visible image sub-rect on main canvas
        var tl = ToImage(new Point(0, 0));
        var br = ToImage(new Point(ActualWidth, ActualHeight));
        var ix1 = Math.Clamp(tl.X, 0, _image!.PixelWidth);
        var iy1 = Math.Clamp(tl.Y, 0, _image.PixelHeight);
        var ix2 = Math.Clamp(br.X, 0, _image.PixelWidth);
        var iy2 = Math.Clamp(br.Y, 0, _image.PixelHeight);
        var rx1 = map.Left + ix1 / _image.PixelWidth * map.Width;
        var ry1 = map.Top + iy1 / _image.PixelHeight * map.Height;
        var rx2 = map.Left + ix2 / _image.PixelWidth * map.Width;
        var ry2 = map.Top + iy2 / _image.PixelHeight * map.Height;
        var vis = new Rect(new Point(rx1, ry1), new Point(rx2, ry2));
        // Dim outside the visible window using a combined geometry
        var dim = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(map), new RectangleGeometry(vis));
        dc.DrawGeometry(Brush("#78000000"), null, dim);
        dc.DrawRectangle(null, new Pen(SelectedBrush, 1.5), vis);
    }

    private void PanToMinimapPoint(Point mouse)
    {
        if (!TryGetMinimapRect(out var map)) return;
        var imgX = Math.Clamp((mouse.X - map.Left) / map.Width, 0, 1) * _image!.PixelWidth;
        var imgY = Math.Clamp((mouse.Y - map.Top) / map.Height, 0, 1) * _image.PixelHeight;
        var scale = View().Scale;
        var baseX = (ActualWidth - _image.PixelWidth * scale) / 2;
        var baseY = (ActualHeight - _image.PixelHeight * scale) / 2;
        _pan = new Vector(ActualWidth * 0.5 - (baseX + imgX * scale), ActualHeight * 0.5 - (baseY + imgY * scale));
        InvalidateVisual();
    }

    private static (double X1, double Y1, double X2, double Y2) GetRoiCoords(CanvasOverlay ov) =>
        ov.RoiX1.HasValue && ov.RoiY1.HasValue && ov.RoiX2.HasValue && ov.RoiY2.HasValue
            ? (ov.RoiX1.Value, ov.RoiY1.Value, ov.RoiX2.Value, ov.RoiY2.Value)
            : (ov.X1, ov.Y1, ov.X2, ov.Y2);

    private static (double? Start, double? End) GetRoiArcAngles(CanvasOverlay ov) =>
        ov.RoiArcStart.HasValue && ov.RoiArcEnd.HasValue
            ? (ov.RoiArcStart, ov.RoiArcEnd)
            : (ov.ArcStart, ov.ArcEnd);

    private void DrawOverlay(DrawingContext dc, CanvasOverlay item, bool selected, bool preview, List<OverlayLabel> labels, bool isSecondary = false, bool isHovered = false, bool isGuidedFirst = false, bool isEditing = false)
    {
        var kind = item.Kind.ToLowerInvariant();
        var isSubtleHelper = item.IsHelperGeometry && !selected && !isGuidedFirst && !isSecondary && !isHovered && !preview
            && item.Status is not ("NG" or "未测出" or "FAIL" or "ERROR" or "WARN");
        var color = (selected || isGuidedFirst) && !preview ? SelectedBrush
            : isSubtleHelper ? Brush("#B034D399")
            : StatusBrush(item.Status);
        var pen = new Pen(color, selected ? 2.1 : isGuidedFirst ? 2.0 : isHovered ? 2.1 : isSubtleHelper ? 1.25 : 1.5);
        var roiPen = new Pen(preview ? WhiteBrush : color, 1) { DashStyle = DashStyles.Dash };
        var a = ToScreen(new Point(item.X1, item.Y1));
        var b = ToScreen(new Point(item.X2, item.Y2));
        var (rx1, ry1, rx2, ry2) = GetRoiCoords(item);
        var roiA = ToScreen(new Point(rx1, ry1));
        var roiB = ToScreen(new Point(rx2, ry2));
        var anchor = a;
        var featureAnchor = a;
        var haloBrush = isHovered ? HoverGlowBrush : isSecondary ? SecondaryGlowBrush : null;
        var haloPen = haloBrush is not null ? new Pen(haloBrush, 5.0) : null;

        var showFit = preview || isEditing || _edgeDisplayMode is "all" or "fit-only";
        var showEdges = ImVisualPolicy.ShouldDrawEdgePoints(_edgeDisplayMode, selected, preview, isEditing, item.Status);
        var isEditingRoi = isEditing && _editingHandle != "dim-offset";
        var fadeStaleFit = isEditingRoi && item.RoiX1.HasValue && !preview;
        var fitColor = fadeStaleFit ? Brush("#4829B6F6") : color;
        var fitPen = fadeStaleFit
            ? new Pen(fitColor, 1.1) { DashStyle = new DashStyle(new[] { 3.0, 3.0 }, 0) }
            : pen;
        var fitHaloPen = fadeStaleFit ? null : haloPen;

        if (showFit)
        {
        var multiContours = item.DisplayContours is { Count: > 0 } mcs
            ? mcs.Select(poly => poly.Where(p => IsFinite(p.X, p.Y)).Select(ToScreen).ToList()).Where(pts => pts.Count > 1).ToList()
            : null;
        if (multiContours is { Count: > 0 } || item.DisplayContour is { Count: > 1 })
        {
            if (item.ExtensionLines is { Count: > 0 } dcExts)
            {
                var extPen = new Pen(color, selected ? 1.25 : 1.0) { DashStyle = new DashStyle(new[] { 4.5, 3.0 }, 0) };
                foreach (var poly in dcExts)
                    for (var ei = 1; ei < poly.Count; ei++)
                        if (IsFinite(poly[ei - 1].X, poly[ei - 1].Y, poly[ei].X, poly[ei].Y))
                            dc.DrawLine(extPen, ToScreen(poly[ei - 1]), ToScreen(poly[ei]));
            }
            var polylines = multiContours is { Count: > 0 }
                ? multiContours
                : [item.DisplayContour!.Where(p => IsFinite(p.X, p.Y)).Select(ToScreen).ToList()];
            var allPts = new List<Point>();
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                foreach (var pts in polylines)
                {
                    if (pts.Count <= 1) continue;
                    context.BeginFigure(pts[0], false, false);
                    context.PolyLineTo(pts.Skip(1).ToArray(), true, false);
                    allPts.AddRange(pts);
                }
            }
            if (allPts.Count > 1)
            {
                geometry.Freeze();
                if (fitHaloPen != null) dc.DrawGeometry(null, fitHaloPen, geometry);
                dc.DrawGeometry(null, fitPen, geometry);
                var corner = new Point(allPts.Max(p => p.X), allPts.Min(p => p.Y));
                anchor = corner + new Vector(5, -20);
                featureAnchor = allPts.MinBy(p => (p - corner).LengthSquared);
            }
            if (kind == "arc" && item.ArcStart is { } dcArcS0 && item.ArcEnd is { } dcArcE0)
            {
                var dcRad = (b - a).Length;
                DrawCross(dc, a, fitColor, 5);
                var midRad = (dcArcS0 + dcArcE0) * 0.5 * Math.PI / 180.0;
                var midDir = new Vector(Math.Cos(midRad), -Math.Sin(midRad));
                featureAnchor = a + midDir * dcRad;
                if (!fadeStaleFit && dcRad > 14)
                {
                    var radPen = new Pen(fitColor, 1.0) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) };
                    dc.DrawLine(radPen, a, featureAnchor);
                    DrawFilledArrowHead(dc, fitColor, featureAnchor, -midDir);
                }
                anchor = featureAnchor + midDir * 22 + new Vector(midDir.X >= 0 ? 6 : -116, midDir.Y >= 0 ? 2 : -22);
            }
            else if (kind == "circle" || (kind == "circularity" && selected)) DrawCross(dc, a, fitColor, kind == "circularity" ? 4 : 5);
            if (!item.IsRectRoi && (_allowHandleEditing || preview) && (preview || selected || isSecondary || isGuidedFirst || isEditing) && item.SearchWidth > 0)
            {
                if (kind is "circle" or "arc" or "circular-pitch")
                {
                    var (dcArcS, dcArcE) = GetRoiArcAngles(item);
                    var showDcGuide = isEditingRoi || (!isSecondary && item.RoiX1.HasValue && !preview);
                    DrawCircleSearchBand(dc, kind, roiA, (roiB - roiA).Length, item.SearchWidth, dcArcS, dcArcE, isSecondary, showDcGuide, isEditingRoi);
                }
                else if (kind is "line" or "sample-path")
                {
                    var showDcGuide = isEditingRoi || (!isSecondary && item.RoiX1.HasValue && !preview);
                    DrawLineSearchBox(dc, kind, roiA, roiB, item.SearchWidth, showDcGuide, isSecondary, isEditingRoi);
                }
            }
        }
        else if (kind is "circle" or "circularity" or "arc" or "angle" or "circular-pitch")
        {
            var radius = (b - a).Length;
            var roiRadius = (roiB - roiA).Length;
            var (roiArcStart, roiArcEnd) = GetRoiArcAngles(item);
            if (radius > 0 && double.IsFinite(radius))
            {
                if (kind == "circular-pitch")
                {
                    if (roiArcStart is { } cpStart && roiArcEnd is { } cpEnd && cpEnd > cpStart && cpEnd - cpStart < 359.5)
                    {
                        if (fitHaloPen != null) DrawArcPath(dc, fitHaloPen, a, radius, cpStart, cpEnd);
                        DrawArcPath(dc, fadeStaleFit ? fitPen : roiPen, a, radius, cpStart, cpEnd);
                    }
                    else
                    {
                        if (fitHaloPen != null) dc.DrawEllipse(null, fitHaloPen, a, radius, radius);
                        dc.DrawEllipse(null, fadeStaleFit ? fitPen : roiPen, a, radius, radius);
                    }
                    DrawCross(dc, a, fitColor, 5);
                    anchor = new Point(a.X + radius + 5, a.Y - radius - 5);
                    featureAnchor = a + new Vector(radius / Math.Sqrt(2), -radius / Math.Sqrt(2));
                }
                else if (kind == "angle" && item.ArcStart is { } angStart && item.ArcEnd is { } angEnd)
                {
                    // instrument layout spec: dashed witness extensions + crisp angle arc with dual tangent arrowheads
                    if (item.ExtensionLines is { Count: > 0 } angExts)
                    {
                        var extPen = new Pen(color, selected ? 1.25 : 1.0) { DashStyle = new DashStyle(new[] { 4.5, 3.0 }, 0) };
                        foreach (var poly in angExts)
                        {
                            for (var ei = 1; ei < poly.Count; ei++)
                            {
                                if (!IsFinite(poly[ei - 1].X, poly[ei - 1].Y, poly[ei].X, poly[ei].Y)) continue;
                                dc.DrawLine(extPen, ToScreen(poly[ei - 1]), ToScreen(poly[ei]));
                            }
                        }
                    }
                    if (fitHaloPen != null) DrawArcPath(dc, fitHaloPen, a, radius, angStart, angEnd);
                    DrawArcPath(dc, fitPen, a, radius, angStart, angEnd);
                    var sRad = angStart * Math.PI / 180.0;
                    var eRad = angEnd * Math.PI / 180.0;
                    var pStart = new Point(a.X + radius * Math.Cos(sRad), a.Y - radius * Math.Sin(sRad));
                    var pEnd = new Point(a.X + radius * Math.Cos(eRad), a.Y - radius * Math.Sin(eRad));
                    if (radius * (eRad - sRad) > 16)
                    {
                        DrawFilledArrowHead(dc, fitColor, pStart, new Vector(-Math.Sin(sRad), -Math.Cos(sRad)));
                        DrawFilledArrowHead(dc, fitColor, pEnd, new Vector(Math.Sin(eRad), Math.Cos(eRad)));
                    }
                    var midRad = (sRad + eRad) * 0.5;
                    var midDir = new Vector(Math.Cos(midRad), -Math.Sin(midRad));
                    featureAnchor = a + midDir * radius;
                    anchor = featureAnchor + midDir * 22 + new Vector(midDir.X >= 0 ? 4 : -108, midDir.Y >= 0 ? 2 : -18);
                }
                else if (kind == "arc" && item.ArcStart is { } start && item.ArcEnd is { } end)
                {
                    if (fitHaloPen != null) DrawArcPath(dc, fitHaloPen, a, radius, start, end);
                    DrawArcPath(dc, fitPen, a, radius, start, end);
                    DrawCross(dc, a, fitColor, 5);
                    // Anchor strictly to the ACTUAL arc midpoint (instrument layout spec) + crisp radius indicator arrow
                    var midRad = (start + end) * 0.5 * Math.PI / 180.0;
                    var midDir = new Vector(Math.Cos(midRad), -Math.Sin(midRad));
                    featureAnchor = a + midDir * radius;
                    if (!fadeStaleFit && radius > 14)
                    {
                        var radPen = new Pen(fitColor, 1.0) { DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0) };
                        dc.DrawLine(radPen, a, featureAnchor);
                        DrawFilledArrowHead(dc, fitColor, featureAnchor, -midDir);
                    }
                    anchor = featureAnchor + midDir * 22 + new Vector(midDir.X >= 0 ? 6 : -116, midDir.Y >= 0 ? 2 : -22);
                }
                else if (kind == "circularity")
                {
                    // instrument clean roundness glyph: crisp single fitted contour (never draws a horizontal diameter chord)
                    if (fitHaloPen != null) dc.DrawEllipse(null, fitHaloPen, a, radius, radius);
                    dc.DrawEllipse(null, fitPen, a, radius, radius);
                    if (selected) DrawCross(dc, a, fitColor, 4);
                    anchor = new Point(a.X + radius + 5, a.Y - radius - 5);
                    featureAnchor = a + new Vector(radius / Math.Sqrt(2), -radius / Math.Sqrt(2));
                }
                else
                {
                    // instrument clean circle glyph: crisp fitted rim + subtle center cross (no distracting horizontal chord)
                    if (fitHaloPen != null) dc.DrawEllipse(null, fitHaloPen, a, radius, radius);
                    dc.DrawEllipse(null, fitPen, a, radius, radius);
                    DrawCross(dc, a, fitColor, 5);
                    anchor = new Point(a.X + radius + 5, a.Y - radius - 5);
                    featureAnchor = a + new Vector(radius / Math.Sqrt(2), -radius / Math.Sqrt(2));
                }
            }
            // Pink search band & scan arrows always follow the user's actual ROI (never snap back to fitted circle/arc).
            // Suppress redundant dashed ROI circle when it nearly coincides with the solid fitted circle (or unmeasured ROI).
            if (!item.IsRectRoi && (_allowHandleEditing || preview) && item.SearchWidth > 0 && kind is not ("circularity" or "angle") && (preview || selected || isSecondary || isGuidedFirst || isEditing) && roiRadius > 0 && double.IsFinite(roiRadius))
            {
                var hasSeparateFit = item.RoiX1.HasValue && !preview;
                var roiCoincidentWithFit = hasSeparateFit && !isEditingRoi &&
                    (roiA - a).Length < 4.5 && Math.Abs(roiRadius - radius) < 4.5;
                var showCircleGuide = isEditingRoi || (hasSeparateFit && !roiCoincidentWithFit && !isSecondary);
                DrawCircleSearchBand(dc, kind, roiA, roiRadius, item.SearchWidth, roiArcStart, roiArcEnd, isSecondary, showCircleGuide, isEditingRoi);
            }
        }
        else if (kind is "template" or "rectangle")
        {
            if (kind == "template" && (preview || selected || isHovered || isEditing))
            {
                var tx1 = Math.Min(item.X1, item.X2);
                var ty1 = Math.Min(item.Y1, item.Y2);
                var tx2 = Math.Max(item.X1, item.X2);
                var ty2 = Math.Max(item.Y1, item.Y2);
                DrawTemplateEdgePreview(dc, new Rect(tx1, ty1, Math.Max(0, tx2 - tx1), Math.Max(0, ty2 - ty1)), drawFrame: false, preferModelContours: !preview && !isEditing);
            }
            var rect = new Rect(a, b);
            if (haloPen != null) dc.DrawRectangle(null, haloPen, rect);
            dc.DrawRectangle(null, roiPen, rect);
            var len = Math.Min(14, Math.Min(rect.Width, rect.Height) / 3);
            foreach (var corner in new[] { rect.TopLeft, rect.TopRight, rect.BottomLeft, rect.BottomRight })
            {
                var sx = corner.X == rect.Left ? 1 : -1;
                var sy = corner.Y == rect.Top ? 1 : -1;
                dc.DrawLine(pen, corner, corner + new Vector(sx * len, 0));
                dc.DrawLine(pen, corner, corner + new Vector(0, sy * len));
            }
            anchor = new Point(rect.Left, rect.Top - 26);
            featureAnchor = rect.TopLeft;
        }
        else if (kind == "point")
        {
            if (item.ExtensionLines is { Count: > 0 } ptExts)
            {
                var extPen = new Pen(color, selected ? 1.25 : 1.0) { DashStyle = new DashStyle(new[] { 4.5, 3.0 }, 0) };
                foreach (var poly in ptExts)
                    for (var ei = 1; ei < poly.Count; ei++)
                        if (IsFinite(poly[ei - 1].X, poly[ei - 1].Y, poly[ei].X, poly[ei].Y))
                            dc.DrawLine(extPen, ToScreen(poly[ei - 1]), ToScreen(poly[ei]));
            }
            if (haloPen != null) dc.DrawEllipse(null, haloPen, a, 7, 7);
            DrawCross(dc, a, color, 7);
            dc.DrawEllipse(null, pen, a, 5, 5);
            // instrument layout spec: show scan-line vector when an edge point is selected/edited/unmeasured/failed
            var showPointScan = preview || selected || isSecondary || isGuidedFirst || isEditing
                || string.IsNullOrEmpty(item.Status) || item.Status is "FAIL" or "未测出";
            if (showPointScan && (roiB - roiA).Length > 4)
            {
                var scanHaloPen = new Pen(ScanContrastHaloBrush, 4.0) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                var scanPen = new Pen(ScanArrowBrush, 2.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                var dir = roiB - roiA;
                dir.Normalize();
                dc.DrawLine(scanHaloPen, roiA, roiB);
                dc.DrawLine(scanPen, roiA, roiB);
                DrawFilledArrowHead(dc, ScanArrowBrush, roiB, -dir, true);
            }
            anchor = new Point(a.X + 10, a.Y - 20);
        }
        else if (kind == "dimension")
        {
            var extPen = new Pen(color, selected ? 1.35 : 1.1) { DashStyle = new DashStyle(new[] { 4.5, 3.0 }, 0) };
            var baseDelta = b - a;
            var baseLen = baseDelta.Length;
            var baseDir = baseLen > 2 ? baseDelta / baseLen : new Vector(1, 0);

            // instrument layout spec: draw dashed line extension / orthogonal witness lines when foot lies outside segment or X/Y projected
            if (item.ExtensionLines is { Count: > 0 } extLines)
            {
                foreach (var seg in extLines)
                {
                    if (seg.Count < 2 || !IsFinite(seg[0].X, seg[0].Y, seg[1].X, seg[1].Y)) continue;
                    var e0 = ToScreen(seg[0]);
                    var e1 = ToScreen(seg[1]);
                    var ev = e1 - e0;
                    var eLen = ev.Length;
                    if (eLen < 1.0) continue;
                    var eUnit = ev / eLen;
                    // Extend slightly past arrowhead tip (CAD witness overshoot)
                    dc.DrawLine(extPen, e0, e1 + eUnit * 6.0);

                    // Draw subtle perpendicular right-angle corner symbol (┐) when extension meets dimension line at 90°
                    if (baseLen > 12 && eLen > 10 && Math.Abs(Vector.Multiply(eUnit, baseDir)) < 0.08)
                    {
                        var atA = (e1 - a).Length < 3.0;
                        var atB = (e1 - b).Length < 3.0;
                        if (atA || atB)
                        {
                            var footPt = atA ? a : b;
                            var dimIn = atA ? baseDir : -baseDir;
                            var extIn = -eUnit;
                            const double sq = 6.5;
                            var c1 = footPt + dimIn * sq;
                            var c2 = c1 + extIn * sq;
                            var c3 = footPt + extIn * sq;
                            var sqPen = new Pen(color, 1.0);
                            dc.DrawLine(sqPen, c1, c2);
                            dc.DrawLine(sqPen, c2, c3);
                        }
                    }
                }
            }

            // Optional perpendicular dimension-line offset (instrument layout spec Step 3: drag dimension line out with witness lines)
            var da = a;
            var db = b;
            if (Math.Abs(item.DimensionOffset) > 1.0 && baseLen > 2)
            {
                var scale = View().Scale;
                var n = new Vector(-baseDir.Y, baseDir.X);
                var sOff = item.DimensionOffset * scale;
                da = a + n * sOff;
                db = b + n * sOff;
                var ovDir = n * Math.Sign(sOff);
                dc.DrawLine(extPen, a, da + ovDir * 6.0);
                dc.DrawLine(extPen, b, db + ovDir * 6.0);
            }

            if (haloPen != null) dc.DrawLine(haloPen, da, db);
            var delta = db - da;
            if (delta.Length > 2)
            {
                dc.DrawLine(pen, da, db);
                delta.Normalize();
                var normal = new Vector(-delta.Y, delta.X);
                dc.DrawLine(pen, da - normal * 6, da + normal * 6);
                dc.DrawLine(pen, db - normal * 6, db + normal * 6);
                DrawFilledArrowHead(dc, color, da, delta);
                DrawFilledArrowHead(dc, color, db, -delta);
            }
            else
            {
                // Zero-distance contact / intersection marker so label & point never disappear
                DrawCross(dc, da, color, 6);
                dc.DrawEllipse(null, pen, da, 4.5, 4.5);
            }
            var dimMid = new Point((da.X + db.X) * 0.5, (da.Y + db.Y) * 0.5);
            var dimScreenLen = (db - da).Length;
            var isHorizDim = Math.Abs(db.X - da.X) >= Math.Abs(db.Y - da.Y);
            anchor = dimScreenLen < 110
                ? (isHorizDim ? new Point(Math.Max(da.X, db.X) + 14, dimMid.Y - 12) : new Point(dimMid.X + 16, dimMid.Y - 12))
                : new Point(dimMid.X + 8, dimMid.Y - 29);
            featureAnchor = dimMid;
        }
        else
        {
            if (item.ExtensionLines is { Count: > 0 } lineExts)
            {
                var extPen = new Pen(color, selected ? 1.25 : 1.0) { DashStyle = new DashStyle(new[] { 4.5, 3.0 }, 0) };
                foreach (var poly in lineExts)
                    for (var ei = 1; ei < poly.Count; ei++)
                        if (IsFinite(poly[ei - 1].X, poly[ei - 1].Y, poly[ei].X, poly[ei].Y))
                            dc.DrawLine(extPen, ToScreen(poly[ei - 1]), ToScreen(poly[ei]));
            }
            var delta = b - a;
            if (kind != "sample-path" && delta.Length <= 3.0)
            {
                // Concentricity / near-zero span marker so nearly-coincident points never vanish
                if (fitHaloPen != null) dc.DrawEllipse(null, fitHaloPen, a, 7, 7);
                DrawCross(dc, a, fitColor, 6.5);
                dc.DrawEllipse(null, fitPen, a, 4.8, 4.8);
            }
            else
            {
                if (kind != "sample-path" && fitHaloPen != null) dc.DrawLine(fitHaloPen, a, b);
                if (kind != "sample-path") dc.DrawLine(fitPen, a, b);
                if (delta.Length > 0 && kind != "sample-path")
                {
                    delta.Normalize();
                    var normal = new Vector(-delta.Y, delta.X);
                    dc.DrawLine(fitPen, a - normal * 5, a + normal * 5);
                    dc.DrawLine(fitPen, b - normal * 5, b + normal * 5);
                }
            }
            // Pink search box & scan arrows always follow the user's actual ROI (instrument layout spec)
            if (!item.IsRectRoi && (_allowHandleEditing || preview) && kind is "line" or "sample-path" && item.SearchWidth > 0 && (preview || selected || isSecondary || isGuidedFirst || isEditing))
            {
                var hasSeparateLineFit = item.RoiX1.HasValue && !preview;
                var lineCoincidentWithFit = hasSeparateLineFit && !isEditingRoi &&
                    (((roiA - a).Length < 4.5 && (roiB - b).Length < 4.5) ||
                     ((roiA - b).Length < 4.5 && (roiB - a).Length < 4.5));
                var showLineGuide = isEditingRoi || (hasSeparateLineFit && !lineCoincidentWithFit && !isSecondary);
                DrawLineSearchBox(dc, kind, roiA, roiB, item.SearchWidth, showLineGuide, isSecondary, isEditingRoi);
            }
            if (kind == "datum")
            {
                var axis = b - a;
                if (axis.Length > .01)
                {
                    axis.Normalize();
                    DrawArrow(dc, fitPen, a, a + axis * 42);
                    DrawArrow(dc, fitPen, a, a + new Vector(axis.Y, -axis.X) * 32);
                    DrawCross(dc, a, fitColor, 5);
                }
            }
            var lineBandClear = (selected || isEditing) && kind is "line" or "sample-path" && item.SearchWidth > 0
                ? item.SearchWidth * View().Scale + 24
                : 0;
            anchor = new Point((a.X + b.X) / 2 + 8, (a.Y + b.Y) / 2 - Math.Max(29, lineBandClear));
            featureAnchor = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        }
        }
        else
        {
            anchor = new Point((a.X + b.X) / 2 + 8, (a.Y + b.Y) / 2 - 24);
            featureAnchor = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        }

        if(showFit && !fadeStaleFit && item.SampleSegments is {} sampleSegments && ImVisualPolicy.ShouldDrawToleranceZone(kind, selected, isHovered, item.Status))
        {
            var isPitchPath = kind is "sample-path" or "circular-pitch";
            var isProfileWhiskers = kind == "profile";
            var isTolZone = kind is "circularity" or "straightness";
            for(var sampleIndex=0;sampleIndex<sampleSegments.Count;sampleIndex++)
            {
                var segment=sampleSegments[sampleIndex];var status=item.SampleStatuses is {} statuses&&sampleIndex<statuses.Count?statuses[sampleIndex]:null;
                var sampleColor = isTolZone
                    ? (sampleIndex == 0 ? AmberBrush : RefBrush)
                    : (status=="未评估"?WhiteBrush:status is null?color:StatusBrush(status));
                var isNgSeg = string.Equals(status, "NG", StringComparison.OrdinalIgnoreCase);
                var isCompactAux = status is null && !isTolZone && !isPitchPath && !isProfileWhiskers && sampleSegments.Count <= 4;
                var isRightAngleBracket = isCompactAux && segment.Count == 3 &&
                    ((ToScreen(segment[1]) - ToScreen(segment[0])).Length + (ToScreen(segment[2]) - ToScreen(segment[1])).Length) < 38.0;
                var thickness = isTolZone ? 1.25 : isProfileWhiskers ? (isNgSeg ? 2.4 : 1.5) : isPitchPath ? (selected ? 3.2 : 2.2) : isNgSeg ? 2.2 : isCompactAux ? 1.15 : status == "OK" ? 1.2 : 0.75;
                var dash = isTolZone ? new DashStyle(new[] { 4.5, 3.0 }, 0)
                    : isRightAngleBracket ? DashStyles.Solid
                    : isCompactAux ? new DashStyle(new[] { 4.5, 3.0 }, 0)
                    : (isPitchPath || isProfileWhiskers || isNgSeg) ? DashStyles.Solid : DashStyles.Dot;
                var samplePen=new Pen(sampleColor,thickness){DashStyle=dash};
                for(var i=1;i<segment.Count;i++)if(IsFinite(segment[i-1].X,segment[i-1].Y,segment[i].X,segment[i].Y))dc.DrawLine(samplePen,ToScreen(segment[i-1]),ToScreen(segment[i]));
            }
            // Highlight MAX/MIN extrema markers on selected Circularity or Straightness/Parallelism/Perpendicularity (instrument GD&T inspection cue)
            if (isTolZone && selected && item.Points is { Count: >= 3 } tolPts)
            {
                Point? maxPt = null, minPt = null;
                double maxVal = double.NegativeInfinity, minVal = double.PositiveInfinity;
                if (kind == "circularity")
                {
                    var ctrImg = new Point(item.X1, item.Y1);
                    foreach (var p in tolPts)
                    {
                        if (!IsFinite(p.X, p.Y)) continue;
                        var r = (p - ctrImg).Length;
                        if (r > maxVal) { maxVal = r; maxPt = p; }
                        if (r < minVal) { minVal = r; minPt = p; }
                    }
                }
                else
                {
                    Point refP0 = new(item.X1, item.Y1), refP1 = new(item.X2, item.Y2);
                    if (sampleSegments.Count >= 2 && sampleSegments[0].Count >= 2 &&
                        IsFinite(sampleSegments[0][0].X, sampleSegments[0][0].Y, sampleSegments[0][^1].X, sampleSegments[0][^1].Y))
                    {
                        refP0 = sampleSegments[0][0];
                        refP1 = sampleSegments[0][^1];
                    }
                    var dv = refP1 - refP0;
                    var dLen = dv.Length;
                    if (dLen > 1e-6)
                    {
                        var nx = -dv.Y / dLen;
                        var ny = dv.X / dLen;
                        foreach (var p in tolPts)
                        {
                            if (!IsFinite(p.X, p.Y)) continue;
                            var sd = (p.X - refP0.X) * nx + (p.Y - refP0.Y) * ny;
                            if (sd > maxVal) { maxVal = sd; maxPt = p; }
                            if (sd < minVal) { minVal = sd; minPt = p; }
                        }
                    }
                }
                if (maxPt is { } mxp) DrawDiamondHandle(dc, Brush("#FFFF6D00"), new Pen(WhiteBrush, 1.0), ToScreen(mxp), 4.6);
                if (minPt is { } mnp) DrawDiamondHandle(dc, Brush("#FF00E5FF"), new Pen(WhiteBrush, 1.0), ToScreen(mnp), 4.6);
            }
        }
        if (item.IsRectRoi && (selected || isEditing) && !preview)
        {
            var rRect = new Rect(roiA, roiB);
            dc.DrawRectangle(null, new Pen(ScanArrowBrush, 1.2) { DashStyle = DashStyles.Dash }, rRect);
        }
        if (item.MaskRects is { Count: > 0 } masks && (selected || isEditing || isSecondary))
        {
            var maskFill = Brush("#36FF3B3B");
            var maskBorder = new Pen(OutlierBrush, 1.3) { DashStyle = DashStyles.Dash };
            var maskCross = new Pen(Brush("#99FF4D4F"), 0.9);
            foreach (var mr in masks)
            {
                var sr = new Rect(ToScreen(mr.TopLeft), ToScreen(mr.BottomRight));
                dc.DrawRectangle(maskFill, maskBorder, sr);
                dc.DrawLine(maskCross, sr.TopLeft, sr.BottomRight);
                dc.DrawLine(maskCross, sr.TopRight, sr.BottomLeft);
            }
        }
        if (_showCaliperBoxes && showEdges && selected && !isEditingRoi && !preview && item.CaliperBoxes is { Count: > 0 } caliperBoxes)
        {
            var isCircular = kind is "circle" or "arc" or "circular-pitch";
            var (calArcS, calArcE) = GetRoiArcAngles(item);
            var isClosedCircle = kind == "circle" || (kind == "circular-pitch" && !(calArcS is { } cs && calArcE is { } ce && ce > cs && ce - cs < 359.5));
            var sparseBoxes = SelectSparseNonOverlappingCalipers(caliperBoxes, isClosedCircle, isCircular);
            var calPen = new Pen(Brush("#AA38BDF8"), 1.0);
            foreach (var box in sparseBoxes)
            {
                var pts = box.Where(p => IsFinite(p.X, p.Y)).Select(ToScreen).ToList();
                if (pts.Count < 3) continue;
                var geom = new StreamGeometry();
                using (var ctx = geom.Open())
                {
                    ctx.BeginFigure(pts[0], false, true);
                    for (var bi = 1; bi < pts.Count; bi++) ctx.LineTo(pts[bi], true, false);
                }
                geom.Freeze();
                dc.DrawGeometry(null, calPen, geom);
            }
        }
        if (showEdges && !fadeStaleFit && item.Points is { } edgePoints)
            foreach (var point in edgePoints) if (IsFinite(point.X, point.Y)) dc.DrawEllipse(color, null, ToScreen(point), selected ? 1.9 : 1.3, selected ? 1.9 : 1.3);
        if (showEdges && !fadeStaleFit && item.RejectedPoints is { Count: > 0 } rejectedPoints)
        {
            var rejPen = new Pen(OutlierBrush, selected ? 1.8 : 1.4);
            var sz = selected ? 3.8 : 3.0;
            foreach (var rp in rejectedPoints)
            {
                if (!IsFinite(rp.X, rp.Y)) continue;
                var sp = ToScreen(rp);
                dc.DrawLine(rejPen, new Point(sp.X - sz, sp.Y - sz), new Point(sp.X + sz, sp.Y + sz));
                dc.DrawLine(rejPen, new Point(sp.X - sz, sp.Y + sz), new Point(sp.X + sz, sp.Y - sz));
            }
        }
        if (!fadeStaleFit && item.BurrPoints is { Count: > 0 } burrPoints)
        {
            var burrFill = Brush("#CCFF1744");
            var burrPen = new Pen(Brush("#FFF59D"), 1.3);
            foreach (var bp in burrPoints)
            {
                if (!IsFinite(bp.X, bp.Y)) continue;
                DrawDiamondHandle(dc, burrFill, burrPen, ToScreen(bp), selected ? 4.8 : 3.8);
            }
        }
        if (selected && !preview && _allowHandleEditing && _drawingTool == "select" && item.CanEditRoi)
        {
            var handleFill = _allowHandleEditing ? WhiteBrush : BackgroundBrush;
            var handlePen = new Pen(_allowHandleEditing ? SelectedBrush : pen.Brush, _allowHandleEditing ? 1.9 : 1.6);
            var centerPen = new Pen(ScanArrowBrush, 1.9);
            var isSectorCircularPitch = kind == "circular-pitch" && GetRoiArcAngles(item) is { Start: not null, End: not null };
            if (item.IsRectRoi || kind is "template" or "rectangle")
            {
                var rect = new Rect(roiA, roiB);
                foreach (var c in new[] { rect.TopLeft, rect.TopRight, rect.BottomLeft, rect.BottomRight })
                    dc.DrawRectangle(handleFill, handlePen, new Rect(c.X - 4.5, c.Y - 4.5, 9, 9));
            }
            else if (kind == "arc" || isSectorCircularPitch)
            {
                // instrument layout spec: subtle center square + 3 numbered control points strictly ON the arc curve (1=start, 2=mid, 3=end)
                dc.DrawRectangle(handleFill, centerPen, new Rect(roiA.X - 3.5, roiA.Y - 3.5, 7, 7));
                var rImg = Math.Sqrt(Math.Pow(rx2 - rx1, 2) + Math.Pow(ry2 - ry1, 2));
                if (rImg > 1)
                {
                    var (rArcS, rArcE) = GetRoiArcAngles(item);
                    var sDeg = rArcS ?? 0;
                    var eDeg = rArcE ?? 180;
                    var (p1, p2, p3) = isEditing && _editingHandle is "arc-p1" or "arc-p2" or "arc-p3"
                        ? (_editP1, _editP2, _editP3)
                        : GetArc3ControlPoints(rx1, ry1, rImg, sDeg, eDeg);
                    DrawNumberedControlSquare(dc, ToScreen(p1), "1", handleFill, handlePen);
                    DrawNumberedControlSquare(dc, ToScreen(p2), "2", handleFill, handlePen);
                    DrawNumberedControlSquare(dc, ToScreen(p3), "3", handleFill, handlePen);
                }
            }
            else if (kind is "circle" or "circular-pitch")
            {
                // instrument layout spec: subtle center square + 3 numbered square control points on circumference
                dc.DrawRectangle(handleFill, centerPen, new Rect(roiA.X - 3.5, roiA.Y - 3.5, 7, 7));
                var rImg = Math.Sqrt(Math.Pow(rx2 - rx1, 2) + Math.Pow(ry2 - ry1, 2));
                if (rImg > 1)
                {
                    var (p1, p2, p3) = isEditing && _editingHandle is "c1" or "c2" or "c3"
                        ? (_editP1, _editP2, _editP3)
                        : GetCircle3ControlPoints(rx1, ry1, rImg);
                    DrawNumberedControlSquare(dc, ToScreen(p1), "1", handleFill, handlePen);
                    DrawNumberedControlSquare(dc, ToScreen(p2), "2", handleFill, handlePen);
                    DrawNumberedControlSquare(dc, ToScreen(p3), "3", handleFill, handlePen);
                }
            }
            else if (kind == "point")
            {
                // instrument layout spec: show both scan-line endpoint squares when edge point has a scan segment
                dc.DrawRectangle(handleFill, handlePen, new Rect(roiA.X - 4, roiA.Y - 4, 8, 8));
                if ((roiB - roiA).Length > 4)
                    dc.DrawRectangle(handleFill, handlePen, new Rect(roiB.X - 4, roiB.Y - 4, 8, 8));
            }
            else
            {
                // instrument layout spec: two matching square endpoint handles on line / sample-path / standalone manual segment
                dc.DrawRectangle(handleFill, handlePen, new Rect(roiA.X - 4.5, roiA.Y - 4.5, 9, 9));
                dc.DrawRectangle(handleFill, handlePen, new Rect(roiB.X - 4.5, roiB.Y - 4.5, 9, 9));
            }
        }
        if (!string.IsNullOrWhiteSpace(item.Label))
        {
            var featImg = ToImage(featureAnchor);
            labels.Add(new OverlayLabel(item.Id, item.Label, anchor, featureAnchor, featImg, color, item.LabelOffsetX, item.LabelOffsetY));
        }
    }

    private string FormatTemplateResizeBadge(double x1, double y1, double x2, double y2)
    {
        var w = Math.Abs(x2 - x1);
        var h = Math.Abs(y2 - y1);
        var (cCnt, pCnt) = FlashMeasure.Core.MeasurementEngine.CountContoursInRect(_smartEdges, x1, y1, x2, y2);
        return pCnt > 0
            ? $"模板框 {w:0.0} × {h:0.0} px · 预览 {cCnt} 条边缘 ({pCnt} 点)"
            : $"模板框 {w:0.0} × {h:0.0} px";
    }

    private void DrawTemplateEdgePreview(DrawingContext dc, Rect imgRect, bool drawFrame, bool preferModelContours = false)
    {
        if (imgRect.Width < 2 || imgRect.Height < 2) return;
        var sTopLeft = ToScreen(imgRect.TopLeft);
        var sBotRight = ToScreen(imgRect.BottomRight);
        var screenRect = new Rect(sTopLeft, sBotRight);
        if (screenRect.Width < 2 || screenRect.Height < 2) return;

        if (drawFrame)
            dc.DrawRectangle(TemplateFillBrush, null, screenRect);

        var usingTrainedModel = preferModelContours && _templateModelContours is { Count: > 0 };
        var contours = usingTrainedModel ? _templateModelContours : _smartEdges?.RawContours;
        if (contours is { Count: > 0 })
        {
            var minX = imgRect.Left;
            var maxX = imgRect.Right;
            var minY = imgRect.Top;
            var maxY = imgRect.Bottom;
            var glowPen = new Pen(TemplateContourGlowBrush, 4.2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            var edgePen = new Pen(TemplateContourBrush, 1.6) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

            if (!usingTrainedModel)
                dc.PushClip(new RectangleGeometry(screenRect));
            try
            {
                var batch = new StreamGeometry();
                using (var ctx = batch.Open())
                {
                    foreach (var poly in contours)
                    {
                        if (poly.Count < 2) continue;
                        if (!usingTrainedModel)
                        {
                            var anyIn = false;
                            for (var i = 0; i < poly.Count; i++)
                            {
                                var p = poly[i];
                                if (p.X >= minX && p.X <= maxX && p.Y >= minY && p.Y <= maxY) { anyIn = true; break; }
                            }
                            if (!anyIn) continue;
                        }

                        ctx.BeginFigure(ToScreen(new Point(poly[0].X, poly[0].Y)), false, false);
                        for (var i = 1; i < poly.Count; i++)
                            ctx.LineTo(ToScreen(new Point(poly[i].X, poly[i].Y)), true, false);
                    }
                }
                batch.Freeze();
                dc.DrawGeometry(null, glowPen, batch);
                dc.DrawGeometry(null, edgePen, batch);
            }
            finally
            {
                if (!usingTrainedModel)
                    dc.Pop();
            }
        }

        if (drawFrame)
        {
            var haloFrame = new Pen(ScanContrastHaloBrush, 3.6);
            var dashFrame = new Pen(TemplateContourBrush, 1.8) { DashStyle = new DashStyle(new[] { 6.0, 3.5 }, 0) };
            var cornerPen = new Pen(TemplateContourBrush, 2.4);
            dc.DrawRectangle(null, haloFrame, screenRect);
            dc.DrawRectangle(null, dashFrame, screenRect);
            var len = Math.Min(16, Math.Min(screenRect.Width, screenRect.Height) / 3);
            foreach (var corner in new[] { screenRect.TopLeft, screenRect.TopRight, screenRect.BottomLeft, screenRect.BottomRight })
            {
                var sx = corner.X == screenRect.Left ? 1 : -1;
                var sy = corner.Y == screenRect.Top ? 1 : -1;
                dc.DrawLine(cornerPen, corner, corner + new Vector(sx * len, 0));
                dc.DrawLine(cornerPen, corner, corner + new Vector(0, sy * len));
            }
        }
    }

    internal static List<IReadOnlyList<Point>> SelectSparseNonOverlappingCalipers(
        IReadOnlyList<IReadOnlyList<Point>> boxes, bool isClosedCircle, bool isCircular)
    {
        var valid = new List<IReadOnlyList<Point>>(boxes.Count);
        foreach (var b in boxes)
        {
            if (b is null || b.Count < 3) continue;
            var ok = true;
            for (var i = 0; i < b.Count; i++)
            {
                if (!IsFinite(b[i].X, b[i].Y)) { ok = false; break; }
            }
            if (ok) valid.Add(b);
        }
        var n = valid.Count;
        if (n <= 1) return valid;

        var maxCount = isCircular ? 16 : 20;
        var inflated = new List<List<Point>>(n);
        for (var i = 0; i < n; i++) inflated.Add(InflatePolygon(valid[i], 1.04));

        var candidates = new List<int>();
        if (isClosedCircle)
        {
            foreach (var sym in new[] { 16, 12, 10, 8, 6, 4, 2 })
                if (sym <= n) candidates.Add(sym);
            if (candidates.Count == 0 || candidates[0] < Math.Min(n, maxCount))
            {
                for (var k = Math.Min(n, maxCount); k >= 2; k--)
                    if (!candidates.Contains(k)) candidates.Add(k);
                candidates.Sort((x, y) => y.CompareTo(x));
            }
        }
        else
        {
            for (var k = Math.Min(n, maxCount); k >= 2; k--)
                candidates.Add(k);
        }

        List<int> PickIndices(int k)
        {
            var indices = new List<int>(k);
            if (k >= n)
            {
                for (var i = 0; i < n; i++) indices.Add(i);
                return indices;
            }
            if (isClosedCircle)
            {
                for (var i = 0; i < k; i++)
                    indices.Add((int)Math.Floor(i * (double)n / k) % n);
            }
            else
            {
                for (var i = 0; i < k; i++)
                    indices.Add(k == 1 ? 0 : (int)Math.Round(i * (double)(n - 1) / (k - 1)));
            }
            return indices;
        }

        foreach (var k in candidates)
        {
            var idx = PickIndices(k);
            var overlap = false;
            for (var i = 0; i < idx.Count && !overlap; i++)
            {
                for (var j = i + 1; j < idx.Count; j++)
                {
                    if (idx[i] == idx[j] || PolygonsOverlap(inflated[idx[i]], inflated[idx[j]]))
                    {
                        overlap = true;
                        break;
                    }
                }
            }
            if (!overlap)
                return idx.Select(i => valid[i]).ToList();
        }

        // Fallback when search width >= radius so all calipers cross the center: show at most 4 evenly spaced boxes
        var fallbackIdx = PickIndices(Math.Min(4, n));
        return fallbackIdx.Distinct().Select(i => valid[i]).ToList();
    }

    private static List<Point> InflatePolygon(IReadOnlyList<Point> poly, double factor)
    {
        double cx = 0, cy = 0;
        for (var i = 0; i < poly.Count; i++) { cx += poly[i].X; cy += poly[i].Y; }
        cx /= poly.Count; cy /= poly.Count;
        var res = new List<Point>(poly.Count);
        for (var i = 0; i < poly.Count; i++)
            res.Add(new Point(cx + (poly[i].X - cx) * factor, cy + (poly[i].Y - cy) * factor));
        return res;
    }

    private static bool PolygonsOverlap(IReadOnlyList<Point> a, IReadOnlyList<Point> b)
    {
        static bool HasSeparatingAxis(IReadOnlyList<Point> p1, IReadOnlyList<Point> p2)
        {
            for (var i = 0; i < p1.Count; i++)
            {
                var v0 = p1[i];
                var v1 = p1[(i + 1) % p1.Count];
                var ax = -(v1.Y - v0.Y);
                var ay = v1.X - v0.X;
                if (ax * ax + ay * ay < 1e-12) continue;
                double min1 = double.PositiveInfinity, max1 = double.NegativeInfinity;
                for (var k = 0; k < p1.Count; k++)
                {
                    var proj = p1[k].X * ax + p1[k].Y * ay;
                    if (proj < min1) min1 = proj;
                    if (proj > max1) max1 = proj;
                }
                double min2 = double.PositiveInfinity, max2 = double.NegativeInfinity;
                for (var k = 0; k < p2.Count; k++)
                {
                    var proj = p2[k].X * ax + p2[k].Y * ay;
                    if (proj < min2) min2 = proj;
                    if (proj > max2) max2 = proj;
                }
                if (max1 < min2 || max2 < min1) return true;
            }
            return false;
        }
        return !HasSeparatingAxis(a, b) && !HasSeparatingAxis(b, a);
    }

    private void DrawLineSearchBox(DrawingContext dc, string kind, Point roiA, Point roiB, double searchWidth, bool showCenterGuide, bool isSecondary, bool emphasizeGuide = false)
    {
        var roiDelta = roiB - roiA;
        var segLen = roiDelta.Length;
        if (segLen <= 0.5 || !double.IsFinite(segLen)) return;
        var roiDir = roiDelta / segLen;
        var roiNormal = new Vector(-roiDir.Y, roiDir.X);
        var bandPx = searchWidth > 0 ? Math.Max(2.0, searchWidth * View().Scale) : 8.0;

        var c1 = roiA + roiNormal * bandPx;
        var c2 = roiB + roiNormal * bandPx;
        var c3 = roiB - roiNormal * bandPx;
        var c4 = roiA - roiNormal * bandPx;

        // Subtle translucent magenta search zone fill for instant readability
        var boxGeom = new StreamGeometry();
        using (var ctx = boxGeom.Open())
        {
            ctx.BeginFigure(c1, true, true);
            ctx.LineTo(c2, true, false);
            ctx.LineTo(c3, true, false);
            ctx.LineTo(c4, true, false);
        }
        boxGeom.Freeze();
        dc.DrawGeometry(isSecondary ? ScanBandFillSecondaryBrush : ScanBandFillBrush, null, boxGeom);

        var dash = new DashStyle(new[] { 6.0, 3.5 }, 0);
        var haloDashPen = new Pen(ScanContrastHaloBrush, isSecondary ? 2.6 : 3.2) { DashStyle = dash };
        var pinkDashPen = new Pen(ScanArrowBrush, isSecondary ? 1.4 : 1.85) { DashStyle = dash };
        var haloArrowPen = new Pen(ScanContrastHaloBrush, isSecondary ? 3.0 : 3.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var pinkArrowPen = new Pen(ScanArrowBrush, isSecondary ? 1.7 : 2.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

        if (showCenterGuide)
        {
            var centerGuidePen = emphasizeGuide
                ? new Pen(Brush("#EE38BDF8"), 1.45) { DashStyle = new DashStyle(new[] { 4.5, 3.0 }, 0) }
                : new Pen(Brush("#8838BDF8"), 1.0) { DashStyle = new DashStyle(new[] { 4.0, 3.5 }, 0) };
            dc.DrawLine(centerGuidePen, roiA, roiB);
        }
        dc.DrawGeometry(null, haloDashPen, boxGeom);
        dc.DrawGeometry(null, pinkDashPen, boxGeom);

        if (kind == "sample-path")
        {
            // LinearPitch scans along roiA -> roiB
            var pad = Math.Min(10.0, segLen * 0.15);
            var tip = roiB - roiDir * pad;
            var tail = roiA + roiDir * pad;
            if ((tip - tail).Length > 6)
            {
                dc.DrawLine(haloArrowPen, tail, tip);
                dc.DrawLine(pinkArrowPen, tail, tip);
                DrawFilledArrowHead(dc, ScanArrowBrush, tip, -roiDir, true);
            }
            return;
        }
        // Scan-direction arrows strictly inside ±bandPx along exact QiVision normal N = (-dy/L, +dx/L)
        var arrowHalf = bandPx;
        foreach (var frac in new[] { 0.25, 0.5, 0.75 })
        {
            var p = roiA + (roiB - roiA) * frac;
            var tail = p - roiNormal * arrowHalf;
            var tip = p + roiNormal * arrowHalf;
            dc.DrawLine(haloArrowPen, tail, tip);
            dc.DrawLine(pinkArrowPen, tail, tip);
            if (arrowHalf >= 3.5) DrawFilledArrowHead(dc, ScanArrowBrush, tip, -roiNormal, true);
        }
    }

    private void DrawCircleSearchBand(DrawingContext dc, string kind, Point roiA, double roiRadius, double searchWidth, double? arcStart, double? arcEnd, bool isSecondary, bool showCenterGuide = false, bool emphasizeGuide = false)
    {
        if (roiRadius <= 0.5 || !double.IsFinite(roiRadius)) return;
        var scale = View().Scale;
        var bandPx = searchWidth > 0 ? Math.Max(2.0, searchWidth * scale) : 7.0;
        var isArcSpan = (kind == "arc" || kind == "circular-pitch") && arcStart is { } sa && arcEnd is { } ea && ea > sa && ea - sa < 359.5;
        var sDeg = isArcSpan ? arcStart!.Value : 0;
        var eDeg = isArcSpan ? arcEnd!.Value : 360;
        var dash = new DashStyle(new[] { 6.0, 3.5 }, 0);
        var haloDashPen = new Pen(ScanContrastHaloBrush, isSecondary ? 2.5 : 3.2) { DashStyle = dash };
        var pinkDashPen = new Pen(ScanArrowBrush, isSecondary ? 1.4 : 1.85) { DashStyle = dash };
        var haloArrowPen = new Pen(ScanContrastHaloBrush, isSecondary ? 3.0 : 3.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var pinkArrowPen = new Pen(ScanArrowBrush, isSecondary ? 1.7 : 2.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var rIn = Math.Max(1, roiRadius - bandPx);
        var rOut = roiRadius + bandPx;
        var fillBrush = isSecondary ? ScanBandFillSecondaryBrush : ScanBandFillBrush;
        var centerGuidePen = showCenterGuide
            ? (emphasizeGuide
                ? new Pen(Brush("#EE38BDF8"), 1.45) { DashStyle = new DashStyle(new[] { 4.5, 3.0 }, 0) }
                : new Pen(Brush("#8838BDF8"), 1.0) { DashStyle = new DashStyle(new[] { 4.0, 3.5 }, 0) })
            : null;

        if (isArcSpan)
        {
            // Fill arc sector annulus
            var sectorFill = BuildArcBandGeometry(roiA, rIn, rOut, sDeg, eDeg);
            dc.DrawGeometry(fillBrush, null, sectorFill);

            if (centerGuidePen is not null) DrawArcPath(dc, centerGuidePen, roiA, roiRadius, sDeg, eDeg);
            DrawArcPath(dc, haloDashPen, roiA, rIn, sDeg, eDeg);
            DrawArcPath(dc, pinkDashPen, roiA, rIn, sDeg, eDeg);
            DrawArcPath(dc, haloDashPen, roiA, rOut, sDeg, eDeg);
            DrawArcPath(dc, pinkDashPen, roiA, rOut, sDeg, eDeg);
            var sRadCap = sDeg * Math.PI / 180.0;
            var eRadCap = eDeg * Math.PI / 180.0;
            var spIn = new Point(roiA.X + rIn * Math.Cos(sRadCap), roiA.Y - rIn * Math.Sin(sRadCap));
            var spOut = new Point(roiA.X + rOut * Math.Cos(sRadCap), roiA.Y - rOut * Math.Sin(sRadCap));
            var epIn = new Point(roiA.X + rIn * Math.Cos(eRadCap), roiA.Y - rIn * Math.Sin(eRadCap));
            var epOut = new Point(roiA.X + rOut * Math.Cos(eRadCap), roiA.Y - rOut * Math.Sin(eRadCap));
            dc.DrawLine(haloDashPen, spIn, spOut);
            dc.DrawLine(pinkDashPen, spIn, spOut);
            dc.DrawLine(haloDashPen, epIn, epOut);
            dc.DrawLine(pinkDashPen, epIn, epOut);
        }
        else
        {
            // Fill circular annulus ring using even-odd rule
            var ringFill = new PathGeometry { FillRule = FillRule.EvenOdd };
            ringFill.AddGeometry(new EllipseGeometry(roiA, rOut, rOut));
            if (roiRadius > bandPx + 1) ringFill.AddGeometry(new EllipseGeometry(roiA, rIn, rIn));
            ringFill.Freeze();
            dc.DrawGeometry(fillBrush, null, ringFill);

            if (centerGuidePen is not null) dc.DrawEllipse(null, centerGuidePen, roiA, roiRadius, roiRadius);
            if (roiRadius > bandPx + 1)
            {
                dc.DrawEllipse(null, haloDashPen, roiA, rIn, rIn);
                dc.DrawEllipse(null, pinkDashPen, roiA, rIn, rIn);
            }
            dc.DrawEllipse(null, haloDashPen, roiA, rOut, rOut);
            dc.DrawEllipse(null, pinkDashPen, roiA, rOut, rOut);
        }
        var arrowCount = isArcSpan ? 3 : 4;
        for (var i = 0; i < arrowCount; i++)
        {
            var deg = isArcSpan
                ? sDeg + (eDeg - sDeg) * (i + 0.5) / arrowCount
                : i * 90.0 + 45.0;
            var radAng = deg * Math.PI / 180.0;
            var unit = new Vector(Math.Cos(radAng), -Math.Sin(radAng));
            var pTail = roiA + unit * rIn;
            var pTip = roiA + unit * rOut;
            dc.DrawLine(haloArrowPen, pTail, pTip);
            dc.DrawLine(pinkArrowPen, pTail, pTip);
            if (rOut - rIn >= 7.0) DrawFilledArrowHead(dc, ScanArrowBrush, pTip, -unit, true);
        }
    }

    private static StreamGeometry BuildArcBandGeometry(Point center, double rIn, double rOut, double startDeg, double endDeg)
    {
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            var count = Math.Max(8, (int)Math.Ceiling(Math.Abs(endDeg - startDeg) / 4));
            for (var j = 0; j <= count; j++)
            {
                var ang = (startDeg + (endDeg - startDeg) * j / count) * Math.PI / 180.0;
                var pt = new Point(center.X + rOut * Math.Cos(ang), center.Y - rOut * Math.Sin(ang));
                if (j == 0) ctx.BeginFigure(pt, true, true); else ctx.LineTo(pt, true, false);
            }
            for (var j = count; j >= 0; j--)
            {
                var ang = (startDeg + (endDeg - startDeg) * j / count) * Math.PI / 180.0;
                var pt = new Point(center.X + rIn * Math.Cos(ang), center.Y - rIn * Math.Sin(ang));
                ctx.LineTo(pt, true, false);
            }
        }
        geom.Freeze();
        return geom;
    }

    private void DrawEdgePointScanPreview(DrawingContext dc, Point imgA, Point imgB, double searchWidth)
    {
        var sA = ToScreen(imgA);
        var sB = ToScreen(imgB);
        var v = sB - sA;
        if (v.Length < 1.5) return;
        var dir = v / v.Length;
        var normal = new Vector(-dir.Y, dir.X);
        var halfPx = Math.Max(2.5, (searchWidth * 0.5) * View().Scale);

        var c1 = sA + normal * halfPx;
        var c2 = sB + normal * halfPx;
        var c3 = sB - normal * halfPx;
        var c4 = sA - normal * halfPx;
        var boxGeom = new StreamGeometry();
        using (var ctx = boxGeom.Open())
        {
            ctx.BeginFigure(c1, true, true);
            ctx.LineTo(c2, true, false);
            ctx.LineTo(c3, true, false);
            ctx.LineTo(c4, true, false);
        }
        boxGeom.Freeze();
        dc.DrawGeometry(ScanBandFillBrush, null, boxGeom);

        var dash = new DashStyle(new[] { 6.0, 3.5 }, 0);
        dc.DrawGeometry(null, new Pen(ScanContrastHaloBrush, 3.0) { DashStyle = dash }, boxGeom);
        dc.DrawGeometry(null, new Pen(ScanArrowBrush, 1.75) { DashStyle = dash }, boxGeom);

        var haloScanPen = new Pen(ScanContrastHaloBrush, 3.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var scanPen = new Pen(ScanArrowBrush, 2.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawLine(haloScanPen, sA, sB);
        dc.DrawLine(scanPen, sA, sB);
        DrawFilledArrowHead(dc, ScanArrowBrush, sB, -dir, true);
    }

    private static void DrawArcPath(DrawingContext dc, Pen pen, Point center, double radius, double startDeg, double endDeg)
    {
        if (radius <= 0.5) return;
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            var count = Math.Max(8, (int)Math.Ceiling(Math.Abs(endDeg - startDeg) / 3));
            for (var j = 0; j <= count; j++)
            {
                var angle = (startDeg + (endDeg - startDeg) * j / count) * Math.PI / 180.0;
                var pt = new Point(center.X + radius * Math.Cos(angle), center.Y - radius * Math.Sin(angle));
                if (j == 0) context.BeginFigure(pt, false, false); else context.LineTo(pt, true, false);
            }
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private static (Point P1, Point P2, Point P3) GetCircle3ControlPoints(double cx, double cy, double r)
    {
        const double d1 = 120.0 * Math.PI / 180.0;
        const double d2 = 240.0 * Math.PI / 180.0;
        return (
            new Point(cx + r * Math.Cos(d1), cy - r * Math.Sin(d1)),
            new Point(cx + r * Math.Cos(d2), cy - r * Math.Sin(d2)),
            new Point(cx + r, cy)
        );
    }

    private static (Point P1, Point P2, Point P3) GetArc3ControlPoints(double cx, double cy, double r, double startDeg, double endDeg)
    {
        var midDeg = (startDeg + endDeg) * 0.5;
        var r1 = startDeg * Math.PI / 180.0;
        var r2 = midDeg * Math.PI / 180.0;
        var r3 = endDeg * Math.PI / 180.0;
        return (
            new Point(cx + r * Math.Cos(r1), cy - r * Math.Sin(r1)),
            new Point(cx + r * Math.Cos(r2), cy - r * Math.Sin(r2)),
            new Point(cx + r * Math.Cos(r3), cy - r * Math.Sin(r3))
        );
    }

    private void DrawNumberedControlSquare(DrawingContext dc, Point center, string num, Brush fill, Pen borderPen)
    {
        dc.DrawRectangle(fill, borderPen, new Rect(center.X - 4.5, center.Y - 4.5, 9, 9));
        var ft = Format(num, 9.5, WhiteBrush);
        var tx = center.X + 6;
        var ty = center.Y - 12;
        dc.DrawRoundedRectangle(Brush("#B80B0D10"), null, new Rect(tx - 1.5, ty - 0.5, ft.Width + 3, ft.Height + 1), 2, 2);
        dc.DrawText(ft, new Point(tx, ty));
    }

    private static void DrawDiamondHandle(DrawingContext dc, Brush fill, Pen pen, Point center, double r)
    {
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(new Point(center.X, center.Y - r), true, true);
            ctx.LineTo(new Point(center.X + r, center.Y), true, false);
            ctx.LineTo(new Point(center.X, center.Y + r), true, false);
            ctx.LineTo(new Point(center.X - r, center.Y), true, false);
        }
        geom.Freeze();
        dc.DrawGeometry(fill, pen, geom);
    }

    private void DrawMatchedTemplateOverlays(DrawingContext dc, List<OverlayLabel> labels)
    {
        if (_matchedTemplates.Count == 0) return;
        var drawContours = _templateModelContours is { Count: > 0 } &&
            ImVisualPolicy.ShouldDrawMatchedTemplateContours(_showMatchedTemplateContours, _overlays.Count, _selectedId);
        var glowPen = new Pen(Brush("#4022FF66"), 3.2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var edgePen = new Pen(TemplateContourBrush, 1.45) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var crossPen = new Pen(Brush("#FDE047"), 1.3);
        glowPen.Freeze(); edgePen.Freeze(); crossPen.Freeze();

        foreach (var m in _matchedTemplates)
        {
            var ctr = ToScreen(new Point(m.PoseX, m.PoseY));
            var topY = double.PositiveInfinity;
            var leftX = ctr.X;
            if (_templateModelContours is { Count: > 0 } contours)
            {
                var dPhi = m.DeltaAngleDegrees * Math.PI / 180.0;
                var cos = Math.Cos(dPhi);
                var sin = Math.Sin(dPhi);
                var batch = drawContours ? new StreamGeometry() : null;
                using (var ctx = batch?.Open())
                {
                    foreach (var poly in contours)
                    {
                        if (poly.Count < 2) continue;
                        for (var i = 0; i < poly.Count; i++)
                        {
                            var dx = poly[i].X - m.RefX;
                            var dy = poly[i].Y - m.RefY;
                            var sp = ToScreen(new Point(m.PoseX + cos * dx + sin * dy, m.PoseY - sin * dx + cos * dy));
                            if (sp.Y < topY) topY = sp.Y;
                            if (ctx is not null)
                            {
                                if (i == 0) ctx.BeginFigure(sp, false, false);
                                else ctx.LineTo(sp, true, false);
                            }
                        }
                    }
                }
                if (batch is not null)
                {
                    batch.Freeze();
                    dc.DrawGeometry(null, glowPen, batch);
                    dc.DrawGeometry(null, edgePen, batch);
                }
            }

            // Also consider workpiece-tagged overlays (multi-workpiece / multi-model runs where template contour is hidden or per-model)
            var wpPrefix = $"wp{m.Index}:";
            var wpMinX = double.PositiveInfinity;
            var wpMinY = double.PositiveInfinity;
            foreach (var ov in _overlays)
            {
                if (!ov.Id.StartsWith(wpPrefix, StringComparison.Ordinal)) continue;
                var k = ov.Kind?.ToLowerInvariant() ?? "";
                if (k is "template" or "rectangle" or "roi") continue;
                var p1 = ToScreen(new Point(ov.X1, ov.Y1));
                var p2 = ToScreen(new Point(ov.X2, ov.Y2));
                if (k is "circle" or "arc" or "circular-pitch")
                {
                    var r = (p2 - p1).Length;
                    if (p1.Y - r < wpMinY) wpMinY = p1.Y - r;
                    if (p1.X - r < wpMinX) wpMinX = p1.X - r;
                }
                else
                {
                    var yMin = Math.Min(p1.Y, p2.Y);
                    var xMin = Math.Min(p1.X, p2.X);
                    if (yMin < wpMinY) wpMinY = yMin;
                    if (xMin < wpMinX) wpMinX = xMin;
                }
            }
            if (double.IsFinite(wpMinY)) topY = double.IsFinite(topY) ? Math.Min(topY, wpMinY) : wpMinY;
            if (double.IsFinite(wpMinX)) leftX = Math.Min(ctr.X, wpMinX + 46);
            if (!double.IsFinite(topY)) topY = ctr.Y - 18;

            dc.DrawLine(crossPen, new Point(ctr.X - 6, ctr.Y), new Point(ctr.X + 6, ctr.Y));
            dc.DrawLine(crossPen, new Point(ctr.X, ctr.Y - 6), new Point(ctr.X, ctr.Y + 6));

            if (m.ShowBadge && double.IsFinite(topY))
            {
                var badge = $"#{m.Index}  {m.Score:0.000}  ({m.DeltaAngleDegrees:+0.0;-0.0;0.0}°)";
                var ft = Format(badge, 10.5, Brush("#86EFAC"));
                var bw = ft.Width + 12;
                var bh = ft.Height + 4;
                var bx = Math.Clamp(leftX - bw * 0.5, 6, Math.Max(6, ActualWidth - bw - 6));
                var by = Math.Max(6, topY - bh - 10);
                var anchorPt = new Point(Math.Clamp(leftX, 6, Math.Max(6, ActualWidth - 6)), Math.Min(ctr.Y, topY));
                labels.Add(new OverlayLabel("", badge, new Point(bx + 5, by + 3), anchorPt, new Point(m.PoseX, m.PoseY), Brush("#86EFAC"), null, null, IsPoseBadge: true));
            }
        }
    }

    private void DrawCadShapes(DrawingContext dc)
    {
        var haloPen = new Pen(Brush("#99000000"), HasImage ? 3.2 : 2.6)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        var cadPen = HasImage
            ? new Pen(CadBrush, 1.65) { DashStyle = new DashStyle(new[] { 7.0, 2.5 }, 0), LineJoin = PenLineJoin.Round }
            : new Pen(CadBrush, 1.75) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        haloPen.Freeze();
        cadPen.Freeze();
        foreach (var shape in _cadShapes)
        {
            var k = shape.Kind.ToLowerInvariant();
            if (k == "line" && IsFinite(shape.X1, shape.Y1, shape.X2, shape.Y2))
            {
                var p1 = ToScreen(new Point(shape.X1, shape.Y1));
                var p2 = ToScreen(new Point(shape.X2, shape.Y2));
                dc.DrawLine(haloPen, p1, p2);
                dc.DrawLine(cadPen, p1, p2);
            }
            else if (k == "circle" && IsFinite(shape.X1, shape.Y1, shape.X2, shape.Y2))
            {
                var c = ToScreen(new Point(shape.X1, shape.Y1));
                var r = (ToScreen(new Point(shape.X2, shape.Y2)) - c).Length;
                if (r > 0.5)
                {
                    dc.DrawEllipse(null, haloPen, c, r, r);
                    dc.DrawEllipse(null, cadPen, c, r, r);
                }
            }
            else if (k == "arc" && IsFinite(shape.X1, shape.Y1, shape.X2, shape.Y2) && shape.ArcStart is double st && shape.ArcEnd is double en)
            {
                var c = ToScreen(new Point(shape.X1, shape.Y1));
                var r = (ToScreen(new Point(shape.X2, shape.Y2)) - c).Length;
                if (r > 0.5)
                {
                    var span = en - st; if (span <= 0) span += 360;
                    var steps = Math.Max(10, (int)Math.Ceiling(span / 4));
                    var geom = new StreamGeometry();
                    using (var ctx = geom.Open())
                        for (var i = 0; i <= steps; i++)
                        {
                            var ang = (st + span * i / steps) * Math.PI / 180;
                            var pt = new Point(c.X + r * Math.Cos(ang), c.Y - r * Math.Sin(ang));
                            if (i == 0) ctx.BeginFigure(pt, false, false); else ctx.LineTo(pt, true, false);
                        }
                    geom.Freeze();
                    dc.DrawGeometry(null, haloPen, geom);
                    dc.DrawGeometry(null, cadPen, geom);
                }
            }
            else if (k == "text" && IsFinite(shape.X1, shape.Y1) && !string.IsNullOrWhiteSpace(shape.Label))
            {
                var pt = ToScreen(new Point(shape.X1, shape.Y1));
                var ft = Format(shape.Label, 10.5, AmberBrush);
                var padRect = new Rect(pt.X - 3, pt.Y - ft.Height * 0.5 - 1.5, ft.Width + 6, ft.Height + 3);
                dc.DrawRoundedRectangle(Brush("#CC0C131D"), new Pen(Brush("#70F59E0B"), 0.8), padRect, 2, 2);
                dc.DrawText(ft, new Point(pt.X, pt.Y - ft.Height * 0.5));
            }
            else if (shape.Polyline is { Count: > 1 } poly)
            {
                var pts = poly.Where(p => IsFinite(p.X, p.Y)).Select(ToScreen).ToList();
                if (pts.Count > 1)
                {
                    var geom = new StreamGeometry();
                    using (var ctx = geom.Open()) { ctx.BeginFigure(pts[0], false, false); ctx.PolyLineTo(pts.Skip(1).ToArray(), true, false); }
                    geom.Freeze();
                    dc.DrawGeometry(null, haloPen, geom);
                    dc.DrawGeometry(null, cadPen, geom);
                }
            }
        }
    }

    private static void DrawCross(DrawingContext dc, Point center, Brush brush, double length)
    {
        var pen = new Pen(brush, 1);
        dc.DrawLine(pen, center + new Vector(-length, 0), center + new Vector(length, 0));
        dc.DrawLine(pen, center + new Vector(0, -length), center + new Vector(0, length));
    }

    private static void DrawArrow(DrawingContext dc, Pen pen, Point from, Point to)
    {
        dc.DrawLine(pen, from, to);
        var unit = to - from;
        if (unit.Length < 0.01) return;
        unit.Normalize();
        var normal = new Vector(-unit.Y, unit.X);
        dc.DrawLine(pen, to, to - unit * 7 + normal * 4);
        dc.DrawLine(pen, to, to - unit * 7 - normal * 4);
    }

    private static void DrawFilledArrowHead(DrawingContext dc, Brush brush, Point tip, Vector intoLine, bool withContrastOutline = false)
    {
        var normal = new Vector(-intoLine.Y, intoLine.X);
        var len = withContrastOutline ? 10.0 : 9.0;
        var halfW = withContrastOutline ? 4.4 : 3.8;
        var p1 = tip + intoLine * len + normal * halfW;
        var p2 = tip + intoLine * len - normal * halfW;
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(tip, true, true);
            ctx.LineTo(p1, true, false);
            ctx.LineTo(p2, true, false);
        }
        geom.Freeze();
        var outline = withContrastOutline ? new Pen(ScanContrastHaloBrush, 1.0) : null;
        dc.DrawGeometry(brush, outline, geom);
    }

    private void DrawLabels(DrawingContext dc, IReadOnlyList<OverlayLabel> labels, double scale)
    {
        // Pure uncluttered optical viewport: labels can use the full viewport height.
        var bounds = new Rect(6, 6, Math.Max(0, ActualWidth - 12), Math.Max(0, ActualHeight - 12));
        if (bounds.Width <= 12 || bounds.Height <= 12 || labels.Count == 0) { _lastPlacedLabels = []; return; }

        var isZoomed = _zoom > 1.05;
        var layoutBounds = new FlashMeasure.Core.LayoutRect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        var formattedTexts = new FormattedText[labels.Count];
        var layoutItems = new List<FlashMeasure.Core.LabelLayoutItem>(labels.Count);

        for (var idx = 0; idx < labels.Count; idx++)
        {
            var label = labels[idx];
            var fontSize = label.IsPoseBadge ? 10.5 : 12.0;
            var text = Format(label.Text, fontSize, label.Color);
            text.MaxTextWidth = Math.Max(1, bounds.Width - 12);
            text.MaxTextHeight = Math.Max(1, bounds.Height - 6);
            text.Trimming = TextTrimming.CharacterEllipsis;
            formattedTexts[idx] = text;

            var padW = label.IsPoseBadge ? 12.0 : 10.0;
            var padH = label.IsPoseBadge ? 4.0 : 6.0;
            var w = Math.Min(bounds.Width, text.Width + padW);
            var h = Math.Min(bounds.Height, text.Height + padH);
            var isDraggingThis = _draggingLabelId == label.Id && !string.IsNullOrEmpty(label.Id);
            var isPinned = isDraggingThis || (label.CustomOffsetX is double && label.CustomOffsetY is double);
            var isSelectedLabel = !string.IsNullOrEmpty(_selectedId) && string.Equals(label.Id, _selectedId, StringComparison.Ordinal);

            var pinnedTopLeft = new FlashMeasure.Core.LayoutPoint();
            if (isPinned)
            {
                var ox = isDraggingThis ? _draggingLabelLiveOffset.X : label.CustomOffsetX!.Value;
                var oy = isDraggingThis ? _draggingLabelLiveOffset.Y : label.CustomOffsetY!.Value;
                var screenTopLeft = ToScreen(new Point(label.FeatureImage.X + ox, label.FeatureImage.Y + oy));
                pinnedTopLeft = new FlashMeasure.Core.LayoutPoint(screenTopLeft.X, screenTopLeft.Y);
            }

            layoutItems.Add(new FlashMeasure.Core.LabelLayoutItem(
                idx,
                w,
                h,
                new FlashMeasure.Core.LayoutPoint(label.Preferred.X - 5, label.Preferred.Y - 3),
                new FlashMeasure.Core.LayoutPoint(label.Feature.X, label.Feature.Y),
                isPinned,
                pinnedTopLeft,
                isSelectedLabel));
        }

        // Collect screen-space geometry footprints and compact circle keepouts for the UI-free LabelLayoutEngine.
        var footprints = new List<FlashMeasure.Core.LayoutRect>();
        var circleKeepouts = new List<FlashMeasure.Core.LayoutRect>();
        foreach (var ov in _overlays)
        {
            var k = ov.Kind?.ToLowerInvariant() ?? "";
            if (k is "template" or "rectangle" or "roi") continue;
            if (k is "circle" or "arc" or "circular-pitch")
            {
                var c = ToScreen(new Point(ov.X1, ov.Y1));
                var r = Math.Sqrt(Math.Pow(ov.X2 - ov.X1, 2) + Math.Pow(ov.Y2 - ov.Y1, 2)) * scale;
                if (double.IsFinite(c.X) && double.IsFinite(c.Y) && double.IsFinite(r) && r >= 0)
                {
                    footprints.Add(new FlashMeasure.Core.LayoutRect(c.X - r, c.Y - r, r * 2, r * 2));
                    if (r >= 6 && r <= 95)
                        circleKeepouts.Add(new FlashMeasure.Core.LayoutRect(c.X - r * 0.85, c.Y - r * 0.85, r * 1.7, r * 1.7));
                }
            }
            else
            {
                var p1 = ToScreen(new Point(ov.X1, ov.Y1));
                var p2 = ToScreen(new Point(ov.X2, ov.Y2));
                if (double.IsFinite(p1.X) && double.IsFinite(p1.Y) && double.IsFinite(p2.X) && double.IsFinite(p2.Y))
                {
                    footprints.Add(new FlashMeasure.Core.LayoutRect(
                        Math.Min(p1.X, p2.X), Math.Min(p1.Y, p2.Y),
                        Math.Max(1.0, Math.Abs(p2.X - p1.X)), Math.Max(1.0, Math.Abs(p2.Y - p1.Y))));
                    // Keep labels and pose badges off dimension shafts so callouts never ride over green dimension lines.
                    if (k == "dimension")
                    {
                        for (var s = 1; s <= 3; s++)
                        {
                            var t = s * 0.25;
                            var mx = p1.X + (p2.X - p1.X) * t;
                            var my = p1.Y + (p2.Y - p1.Y) * t;
                            circleKeepouts.Add(new FlashMeasure.Core.LayoutRect(mx - 14, my - 14, 28, 28));
                        }
                    }
                }
            }
        }

        var placements = FlashMeasure.Core.LabelLayoutEngine.LayoutBatch(
            layoutBounds, layoutItems, footprints, circleKeepouts, isZoomed);

        var placed = new List<PlacedLabel>(placements.Count);
        for (var i = 0; i < placements.Count; i++)
        {
            var pl = placements[i];
            var rect = new Rect(pl.Bounds.X, pl.Bounds.Y, pl.Bounds.Width, pl.Bounds.Height);
            placed.Add(new PlacedLabel(labels[pl.Index], formattedTexts[pl.Index], rect, pl.Moved));
        }

        _lastPlacedLabels = placed.Where(p => !p.Label.IsPoseBadge).ToList();

        // Draw connectors first with subtle contrast halo + anchor dot so leader lines remain crisp and never cross text.
        var leaderHaloBrush = Brush("#A80A0D12");
        var leaderHaloPen = new Pen(leaderHaloBrush, 2.0);
        leaderHaloPen.Freeze();
        var poseLeaderPen = new Pen(Brush("#9922C55E"), 0.9) { DashStyle = new DashStyle(new[] { 3.0, 2.5 }, 0) };
        poseLeaderPen.Freeze();
        foreach (var item in placed.Where(item => item.Moved))
        {
            var feature = item.Label.Feature;
            var end = new Point(Math.Clamp(feature.X, item.Bounds.Left, item.Bounds.Right),
                Math.Clamp(feature.Y, item.Bounds.Top, item.Bounds.Bottom));
            if ((feature - end).Length > 10)
            {
                dc.DrawLine(leaderHaloPen, feature, end);
                dc.DrawLine(item.Label.IsPoseBadge ? poseLeaderPen : new Pen(item.Label.Color, .95), feature, end);
                if (bounds.Contains(feature))
                    dc.DrawEllipse(item.Label.IsPoseBadge ? Brush("#22C55E") : item.Label.Color, new Pen(leaderHaloBrush, 0.8), feature, 2.1, 2.1);
            }
        }
        foreach (var item in placed)
        {
            if (item.Label.IsPoseBadge)
            {
                dc.DrawRoundedRectangle(Brush("#D80F172A"), new Pen(Brush("#22C55E"), 1.0), item.Bounds, 3, 3);
                dc.DrawText(item.Text, item.Bounds.TopLeft + new Vector(6, 2));
                continue;
            }
            var isDraggingThis = _draggingLabelId == item.Label.Id && !string.IsNullOrEmpty(item.Label.Id);
            dc.DrawRoundedRectangle(Brush("#DC0C0F14"), new Pen(isDraggingThis ? AmberBrush : item.Label.Color, isDraggingThis ? 1.6 : 1), item.Bounds, 2, 2);
            dc.DrawText(item.Text, item.Bounds.TopLeft + new Vector(5, 2.5));
        }
    }

    private void DrawText(DrawingContext dc, string value, Point p, double size, Brush brush) =>
        dc.DrawText(Format(value, size, brush), p);

    private FormattedText Format(string value, double size, Brush brush) => new(value,
        CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"),
        size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static Brush Brush(string value)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(value)!;
        brush.Freeze();
        return brush;
    }

    private void DrawMagnifier(DrawingContext dc, Point imagePt)
    {
        const double loupeSize = 156;
        const double magZoom = 4.0;
        var screenPt = ToScreen(imagePt);
        var x = screenPt.X + 24;
        var y = screenPt.Y - loupeSize - 18;
        if (x + loupeSize > ActualWidth - 8) x = screenPt.X - loupeSize - 24;
        if (y < 8) y = screenPt.Y + 24;
        x = Math.Clamp(x, 8, Math.Max(8, ActualWidth - loupeSize - 8));
        y = Math.Clamp(y, 8, Math.Max(8, ActualHeight - loupeSize - 32));

        var box = new Rect(x, y, loupeSize, loupeSize);
        dc.DrawRectangle(BackgroundBrush, null, box);
        dc.PushClip(new RectangleGeometry(box));
        var imgW = _image!.PixelWidth * magZoom;
        var imgH = _image.PixelHeight * magZoom;
        var imgLeft = box.X + loupeSize / 2 - imagePt.X * magZoom;
        var imgTop = box.Y + loupeSize / 2 - imagePt.Y * magZoom;
        dc.DrawImage(_image, new Rect(imgLeft, imgTop, imgW, imgH));
        var cross = new Pen(Brush("#CC29B6F6"), 1);
        var cx = box.X + loupeSize / 2;
        var cy = box.Y + loupeSize / 2;
        dc.DrawLine(cross, new Point(box.Left, cy), new Point(box.Right, cy));
        dc.DrawLine(cross, new Point(cx, box.Top), new Point(cx, box.Bottom));
        dc.DrawRectangle(Brush("#D00B0D10"), null, new Rect(box.Left, box.Bottom - 20, box.Width, 20));
        DrawText(dc, $"4×  X:{imagePt.X:0.0}  Y:{imagePt.Y:0.0}", new Point(box.Left + 6, box.Bottom - 17), 10, WhiteBrush);
        dc.Pop();
        dc.DrawRectangle(null, new Pen(Brush("#29B6F6"), 1.5), box);
    }

    private void DrawCoordinateGrid(DrawingContext dc, Rect imageRect, double scale)
    {
        if (!HasViewport || scale <= 0) return;
        double stepImg = 50;
        var targetScreen = 64.0;
        foreach (var cand in new[] { 10.0, 20.0, 25.0, 50.0, 100.0, 200.0, 500.0 })
        {
            if (cand * scale >= targetScreen * 0.7) { stepImg = cand; break; }
        }
        var gridPen = new Pen(Brush(HasImage ? "#4490A4AE" : "#24476B8A"), 0.85) { DashStyle = DashStyles.Dash };
        var centerPen = new Pen(Brush(HasImage ? "#7738BDF8" : "#3A38BDF8"), 1.0);
        for (double x = stepImg; x < ContentWidth; x += stepImg)
        {
            var sx = imageRect.Left + x * scale;
            dc.DrawLine(gridPen, new Point(sx, imageRect.Top), new Point(sx, imageRect.Bottom));
            if (HasImage) DrawText(dc, $"{x:0}", new Point(sx + 2, imageRect.Top + 2), 9, Brush("#AA90A4AE"));
        }
        for (double y = stepImg; y < ContentHeight; y += stepImg)
        {
            var sy = imageRect.Top + y * scale;
            dc.DrawLine(gridPen, new Point(imageRect.Left, sy), new Point(imageRect.Right, sy));
            if (HasImage) DrawText(dc, $"{y:0}", new Point(imageRect.Left + 3, sy + 1), 9, Brush("#AA90A4AE"));
        }
        var midX = imageRect.Left + imageRect.Width * 0.5;
        var midY = imageRect.Top + imageRect.Height * 0.5;
        dc.DrawLine(centerPen, new Point(midX, imageRect.Top), new Point(midX, imageRect.Bottom));
        dc.DrawLine(centerPen, new Point(imageRect.Left, midY), new Point(imageRect.Right, midY));
    }

    private void DrawSaturatedOverlay(DrawingContext dc, Rect imageRect)
    {
        if (!HasImage) return;
        if (!ReferenceEquals(_saturatedSourceRef, _image))
        {
            _saturatedSourceRef = _image;
            _lastSaturatedRebuildMs = Environment.TickCount64;
            _saturatedHasPixels = UpdateSaturatedOverlayBitmap(_image!);
        }
        if (_saturatedHasPixels && _saturatedOverlayBitmap is not null)
            dc.DrawImage(_saturatedOverlayBitmap, imageRect);
    }

    private bool UpdateSaturatedOverlayBitmap(BitmapSource src)
    {
        try
        {
            var w = src.PixelWidth;
            var h = src.PixelHeight;
            if (w <= 0 || h <= 0) return false;
            var stride = w * 4;
            var needed = stride * h;
            if (_saturatedPixelBuf is null || _saturatedPixelBuf.Length != needed)
                _saturatedPixelBuf = new byte[needed];
            if (_saturatedMaskBuf is null || _saturatedMaskBuf.Length != needed)
                _saturatedMaskBuf = new byte[needed];
            else
                Array.Clear(_saturatedMaskBuf, 0, needed);

            var bgra = src.Format == PixelFormats.Bgra32
                ? src
                : new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            bgra.CopyPixels(_saturatedPixelBuf, stride, 0);

            var pixels = _saturatedPixelBuf;
            var mask = _saturatedMaskBuf;
            var any = false;
            for (var i = 0; i < needed; i += 4)
            {
                var lum = (pixels[i] * 29 + pixels[i + 1] * 150 + pixels[i + 2] * 77) >> 8;
                if (lum >= 250 || pixels[i] >= 252 || pixels[i + 1] >= 252 || pixels[i + 2] >= 252)
                {
                    mask[i] = 0;       // B
                    mask[i + 1] = 230; // G
                    mask[i + 2] = 255; // R (bright yellow highlight)
                    mask[i + 3] = 205; // A
                    any = true;
                }
            }
            if (!any) return false;
            if (_saturatedOverlayBitmap is null || _saturatedOverlayBitmap.PixelWidth != w || _saturatedOverlayBitmap.PixelHeight != h)
                _saturatedOverlayBitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
            _saturatedOverlayBitmap.WritePixels(new Int32Rect(0, 0, w, h), mask, stride, 0);
            return true;
        }
        catch { return false; }
    }

    private void DrawPositioningGuide(DrawingContext dc, Rect imageRect)
    {
        if (_positioningGuideImage is not null)
        {
            dc.PushOpacity(0.32);
            dc.DrawImage(_positioningGuideImage, imageRect);
            dc.Pop();
        }
        var guidePen = new Pen(Brush("#AA00E676"), 1.3) { DashStyle = DashStyles.DashDot };
        var cx = imageRect.Left + imageRect.Width * 0.5;
        var cy = imageRect.Top + imageRect.Height * 0.5;
        dc.DrawLine(guidePen, new Point(imageRect.Left, cy), new Point(imageRect.Right, cy));
        dc.DrawLine(guidePen, new Point(cx, imageRect.Top), new Point(cx, imageRect.Bottom));
        var r = Math.Min(imageRect.Width, imageRect.Height) * 0.34;
        if (r > 18) dc.DrawEllipse(null, guidePen, new Point(cx, cy), r, r);
    }

    private void DrawAnnotations(DrawingContext dc, double scale)
    {
        var occupiedBoxes = new List<Rect>(_annotations.Count * 2);
        // Pass 1: Draw sticky notes first and record their screen rectangles so marker captions avoid overlapping them.
        foreach (var ann in _annotations)
        {
            if (ann is null || string.Equals(ann.Kind, "marker", StringComparison.OrdinalIgnoreCase)) continue;
            var pos = ToScreen(new Point(ann.X, ann.Y));
            var w = Math.Max(24, ann.Width * scale);
            var h = Math.Max(20, ann.Height * scale);
            var op = Math.Clamp(ann.OpacityPercent, 10, 100) / 100.0;
            Brush bgBrush;
            Brush fgBrush;
            try { bgBrush = Brush(string.IsNullOrWhiteSpace(ann.BackgroundColorHex) ? "#FFF59D" : ann.BackgroundColorHex); } catch { bgBrush = Brush("#FFF59D"); }
            try { fgBrush = Brush(string.IsNullOrWhiteSpace(ann.TextColorHex) ? "#111827" : ann.TextColorHex); } catch { fgBrush = Brush("#111827"); }

            var rect = new Rect(pos.X, pos.Y, w, h);
            occupiedBoxes.Add(rect);
            dc.PushTransform(new RotateTransform(ann.AngleDegrees, pos.X + w * 0.5, pos.Y + h * 0.5));
            dc.PushOpacity(op);
            dc.DrawRoundedRectangle(bgBrush, new Pen(fgBrush, 1.1), rect, 3, 3);
            dc.Pop();
            var ft = Format(ann.Text ?? "", Math.Clamp(ann.FontSize, 8, 36), fgBrush);
            ft.MaxTextWidth = Math.Max(12, w - 8);
            ft.MaxTextHeight = Math.Max(12, h - 6);
            dc.DrawText(ft, new Point(rect.Left + 4, rect.Top + 3));
            dc.Pop();
        }

        // Pass 2: Draw graphic markers using foreground stroke (matching AnnotationEditorWindow preview) and crisp non-overlapping caption pills.
        var captionBg = Brush("#DD0C0F14");
        foreach (var ann in _annotations)
        {
            if (ann is null || !string.Equals(ann.Kind, "marker", StringComparison.OrdinalIgnoreCase)) continue;
            var pos = ToScreen(new Point(ann.X, ann.Y));
            var w = Math.Max(24, ann.Width * scale);
            var h = Math.Max(20, ann.Height * scale);
            var op = Math.Clamp(ann.OpacityPercent, 10, 100) / 100.0;
            Brush bgBrush;
            Brush fgBrush;
            try { bgBrush = Brush(string.IsNullOrWhiteSpace(ann.BackgroundColorHex) ? "#FEF2F2" : ann.BackgroundColorHex); } catch { bgBrush = Brush("#FEF2F2"); }
            try { fgBrush = Brush(string.IsNullOrWhiteSpace(ann.TextColorHex) ? "#DC2626" : ann.TextColorHex); } catch { fgBrush = Brush("#DC2626"); }

            var shape = (ann.MarkerShape ?? "arrow").ToLowerInvariant();
            dc.PushTransform(new RotateTransform(ann.AngleDegrees, pos.X + w * 0.5, pos.Y + h * 0.5));
            var pen = new Pen(fgBrush, 2.2);
            if (shape == "circle")
            {
                dc.PushOpacity(op * 0.35);
                dc.DrawEllipse(bgBrush, null, new Point(pos.X + w * 0.5, pos.Y + h * 0.5), w * 0.5, h * 0.5);
                dc.Pop();
                dc.DrawEllipse(null, pen, new Point(pos.X + w * 0.5, pos.Y + h * 0.5), w * 0.5, h * 0.5);
            }
            else if (shape == "rect")
            {
                dc.PushOpacity(op * 0.35);
                dc.DrawRectangle(bgBrush, null, new Rect(pos.X, pos.Y, w, h));
                dc.Pop();
                dc.DrawRectangle(null, pen, new Rect(pos.X, pos.Y, w, h));
            }
            else
            {
                var haloPen = new Pen(Brush("#B00C0F14"), 4.0);
                DrawArrow(dc, haloPen, new Point(pos.X, pos.Y + h * 0.5), new Point(pos.X + w, pos.Y + h * 0.5));
                DrawArrow(dc, pen, new Point(pos.X, pos.Y + h * 0.5), new Point(pos.X + w, pos.Y + h * 0.5));
            }
            dc.Pop();

            if (!string.IsNullOrWhiteSpace(ann.Text))
            {
                var ft = Format(ann.Text.Trim(), Math.Clamp(ann.FontSize, 9, 24), WhiteBrush);
                var pillW = ft.Width + 10;
                var pillH = ft.Height + 4;
                var candidates = new[]
                {
                    new Rect(pos.X, pos.Y - pillH - 4, pillW, pillH),
                    new Rect(pos.X, pos.Y + h + 4, pillW, pillH),
                    new Rect(pos.X + w + 6, pos.Y + (h - pillH) * 0.5, pillW, pillH),
                    new Rect(pos.X - pillW - 6, pos.Y + (h - pillH) * 0.5, pillW, pillH)
                };
                var pillRect = candidates[0];
                foreach (var c in candidates)
                {
                    var clamped = new Rect(
                        Math.Clamp(c.X, 4, Math.Max(4, ActualWidth - c.Width - 4)),
                        Math.Clamp(c.Y, 4, Math.Max(4, ActualHeight - c.Height - 4)),
                        c.Width, c.Height);
                    if (!occupiedBoxes.Any(b => b.IntersectsWith(clamped)))
                    {
                        pillRect = clamped;
                        break;
                    }
                }
                occupiedBoxes.Add(pillRect);
                dc.DrawRoundedRectangle(captionBg, new Pen(fgBrush, 1.1), pillRect, 2.5, 2.5);
                dc.DrawText(ft, new Point(pillRect.Left + 5, pillRect.Top + 2));
            }
        }
    }

    private static Brush StatusBrush(string status) => status?.ToUpperInvariant() switch
    {
        "OK" or "PASS" or "合格" => Brush("#00E640"),
        "WARN" or "WARNING" or "警告" => Brush("#FFD600"),
        "NG" or "不合格" => Brush("#FF3B3B"),
        "FAIL" or "ERROR" or "未测出" => Brush("#FFA726"),
        "REF" or "参考" => RefBrush,
        _ => RoiBrush
    };

    private static bool IsFinite(params double[] values) => values.All(double.IsFinite);


    private string? DrawMultiClickPreview(DrawingContext dc, Point cursor, List<OverlayLabel> labels)
    {
        var ptPen = new Pen(WhiteBrush, 1.4);
        foreach (var cp in _clickPts)
        {
            var sp = ToScreen(cp);
            dc.DrawEllipse(GuidedGlowBrush, null, sp, 9.5, 9.5);
            dc.DrawEllipse(SnapHoverBrush, ptPen, sp, 4.5, 4.5);
        }
        if (_drawingTool is "line" or "datum" or "edge-point" && _clickPts.Count == 1)
        {
            var p0 = _clickPts[0];
            var p1 = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? Snap45(p0, cursor) : cursor;
            if ((p1 - p0).Length < 3)
                return "已落起点 · 移动光标单击终点完成（右键撤回）";
            if (_drawingTool == "edge-point")
                DrawEdgePointScanPreview(dc, p0, p1, 12.0);
            else
                DrawOverlay(dc, new CanvasOverlay("", "line", p0.X, p0.Y, p1.X, p1.Y, "", "", SearchWidth: 10), true, true, labels);
            return FormatDragBadge(_drawingTool, p0, p1);
        }
        if (_drawingTool is "circle" or "arc")
        {
            if (_clickPts.Count == 1)
            {
                dc.DrawLine(new Pen(SnapHoverBrush, 1.2) { DashStyle = DashStyles.Dash }, ToScreen(_clickPts[0]), ToScreen(cursor));
                return _drawingTool == "circle" ? "3点定圆：单击圆周第 2 点" : "3点定弧：单击圆弧中点 (2/3)";
            }
            if (_clickPts.Count == 2)
            {
                var p1 = _clickPts[0];
                var p2 = _clickPts[1];
                if (_drawingTool == "circle" && TrySolve3PointCircle(p1, p2, cursor, out var cx, out var cy, out var r))
                {
                    DrawOverlay(dc, new CanvasOverlay("", "circle", cx, cy, cx + r, cy, "", "", SearchWidth: 12), true, true, labels);
                    return $"∅ {r * 2:0.0} px  (R {r:0.0}) · 单击第3点定圆";
                }
                if (_drawingTool == "arc" && TrySolve3PointArc(p1, p2, cursor, out var acx, out var acy, out var ar, out var sDeg, out var eDeg))
                {
                    DrawOverlay(dc, new CanvasOverlay("", "arc", acx, acy, acx + ar, acy, "", "", null, sDeg, eDeg, SearchWidth: 12), true, true, labels);
                    return $"R {ar:0.0} px  跨度 {eDeg - sDeg:0.0}° · 单击第3点定弧";
                }
                dc.DrawLine(new Pen(SnapHoverBrush, 1.2) { DashStyle = DashStyles.Dash }, ToScreen(p1), ToScreen(p2));
                dc.DrawLine(new Pen(SnapHoverBrush, 1.2) { DashStyle = DashStyles.Dash }, ToScreen(p2), ToScreen(cursor));
                return "3 点共线，请移动光标选择第 3 点";
            }
        }
        return null;
    }

    private static string? FormatDragBadge(string tool, Point a, Point b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1) return null;
        return tool switch
        {
            "circle" or "circular-pitch" => $"∅ {len * 2:0.0} px  (R {len:0.0})",
            "arc" => $"R {len:0.0} px  (90° 预览)",
            "template" or "rectangle" or "mask" or "area" or "extreme-point" or "profile" => $"{Math.Abs(dx):0.0} × {Math.Abs(dy):0.0} px",
            _ => $"L {len:0.0} px  ∠ {Math.Atan2(dy, dx) * 180.0 / Math.PI:0.0}°"
        };
    }

    private void DrawLiveBadge(DrawingContext dc, Point screenCursor, string text)
    {
        if (!FlashMeasure.Core.Localization.LocalizationManager.IsDefaultLanguage)
            text = FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(text);
        var ft = Format(text, 11, WhiteBrush);
        var w = ft.Width + 14;
        var h = ft.Height + 6;
        var x = screenCursor.X + 16;
        var y = screenCursor.Y - h - 10;
        if (x + w > ActualWidth - 8) x = screenCursor.X - w - 16;
        if (y < 8) y = screenCursor.Y + 18;
        x = Math.Clamp(x, 6, Math.Max(6, ActualWidth - w - 6));
        y = Math.Clamp(y, 6, Math.Max(6, ActualHeight - h - 28));
        var rect = new Rect(x, y, w, h);
        dc.DrawRoundedRectangle(Brush("#E6101824"), new Pen(SelectedBrush, 1.1), rect, 4, 4);
        dc.DrawText(ft, new Point(rect.X + 7, rect.Y + 3));
    }
}
