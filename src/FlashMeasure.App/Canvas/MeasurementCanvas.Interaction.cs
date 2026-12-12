using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FlashMeasure.App.Controls;

public sealed partial class MeasurementCanvas
{
    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (!HasViewport) return;
        Focus();
        var mouse = e.GetPosition(this);
        if (e.ChangedButton == MouseButton.Middle)
        {
            var now = DateTime.UtcNow;
            if ((now - _lastMiddleDownUtc).TotalMilliseconds <= 350)
            {
                _lastMiddleDownUtc = DateTime.MinValue;
                FitToView();
                e.Handled = true;
                return;
            }
            _lastMiddleDownUtc = now;
            _panning = true;
            _panButton = MouseButton.Middle;
            _lastMouse = mouse;
            CaptureMouse();
            Cursor = Cursors.ScrollAll;
            e.Handled = true;
            return;
        }
        if (e.ChangedButton == MouseButton.Left && (_panMode || Keyboard.IsKeyDown(Key.Space)))
        {
            _panning = true;
            _panButton = MouseButton.Left;
            _lastMouse = mouse;
            CaptureMouse();
            Cursor = Cursors.ScrollAll;
            e.Handled = true;
            return;
        }
        if (e.ChangedButton == MouseButton.Right)
        {
            if (_drawing || _clickPts.Count > 0 || _drawingTool != "select" || _guidedFlowActive || !string.IsNullOrEmpty(_guidedFirstId))
            {
                _suppressNextContextMenu = true;
                if (_drawing)
                {
                    _drawing = false;
                    if (IsMouseCaptured) ReleaseMouseCapture();
                }
                else if (_clickPts.Count > 0)
                {
                    _clickPts.RemoveAt(_clickPts.Count - 1);
                }
                else
                {
                    RightClickCancelRequested?.Invoke();
                }
                InvalidateVisual();
                e.Handled = true;
                return;
            }
            _suppressNextContextMenu = false;
            var imgPt = ToImage(mouse);
            var hits = WithinImage(imgPt) ? HitTestAllOverlays(imgPt) : new List<CanvasOverlay>();
            if (TryHitLabel(mouse) is { } rLabel && !string.IsNullOrEmpty(rLabel.Label.Id))
            {
                var labelOv = _overlays.FirstOrDefault(o => o.Id == rLabel.Label.Id);
                if (labelOv is not null)
                {
                    hits.RemoveAll(o => o.Id == labelOv.Id);
                    hits.Insert(0, labelOv);
                }
            }
            if (hits.Count > 0 && hits[0].Id != _selectedId)
            {
                SelectedId = hits[0].Id;
                OverlaySelected?.Invoke(hits[0].Id);
            }
            ContextMenuPreparing?.Invoke(imgPt, hits);
            return;
        }
        if (e.ChangedButton != MouseButton.Left) return;
        if (TryGetMinimapRect(out var mapRect) && mapRect.Contains(mouse))
        {
            _draggingMinimap = true;
            CaptureMouse();
            Cursor = Cursors.Hand;
            PanToMinimapPoint(mouse);
            e.Handled = true;
            return;
        }
        var p = ToImage(mouse);
        if (_drawingTool == "select")
        {
            if (!_guidedFlowActive && WithinImage(p) && _allowHandleEditing && TryHitHandle(p, out var editOv, out var handle))
            {
                if (e.ClickCount >= 2 && handle == "dim-offset")
                {
                    if (Math.Abs(editOv.DimensionOffset) > 0.5)
                        DimensionOffsetEdited?.Invoke(editOv.Id, null);
                    else
                        OverlayDoubleClicked?.Invoke(editOv.Id);
                    e.Handled = true;
                    return;
                }
                if (e.ClickCount >= 2 && (handle == "move" || (editOv.Kind.Equals("point", StringComparison.OrdinalIgnoreCase) && handle == "a")))
                {
                    OverlayDoubleClicked?.Invoke(editOv.Id);
                    e.Handled = true;
                    return;
                }
                _editingOrigin = editOv;
                _editingHandle = handle;
                (_editX1, _editY1, _editX2, _editY2) = GetRoiCoords(editOv);
                _editSearchWidth = editOv.SearchWidth > 0 ? editOv.SearchWidth : 12;
                var (initArcS, initArcE) = GetRoiArcAngles(editOv);
                _editArcStart = initArcS ?? 0;
                _editArcEnd = initArcE ?? 180;
                _editDimOffset = editOv.DimensionOffset;
                if (handle is "c1" or "c2" or "c3")
                {
                    var r0 = Math.Sqrt(Math.Pow(_editX2 - _editX1, 2) + Math.Pow(_editY2 - _editY1, 2));
                    (_editP1, _editP2, _editP3) = GetCircle3ControlPoints(_editX1, _editY1, r0);
                }
                else if (handle is "arc-p1" or "arc-p2" or "arc-p3")
                {
                    var r0 = Math.Sqrt(Math.Pow(_editX2 - _editX1, 2) + Math.Pow(_editY2 - _editY1, 2));
                    (_editP1, _editP2, _editP3) = GetArc3ControlPoints(_editX1, _editY1, r0, _editArcStart, _editArcEnd);
                }
                _editGrabStart = p;
                CaptureMouse();
                Cursor = CursorForHandle(editOv, handle, p);
                InvalidateVisual();
                e.Handled = true;
                return;
            }
            if (!_guidedFlowActive && TryHitLabel(mouse) is { } hitLabel && !string.IsNullOrEmpty(hitLabel.Label.Id))
            {
                if (e.ClickCount >= 2)
                {
                    if (hitLabel.Label.CustomOffsetX is not null || hitLabel.Label.CustomOffsetY is not null)
                        LabelMoved?.Invoke(hitLabel.Label.Id, null, null);
                    else
                        OverlayDoubleClicked?.Invoke(hitLabel.Label.Id);
                    InvalidateVisual();
                    e.Handled = true;
                    return;
                }
                _draggingLabelId = hitLabel.Label.Id;
                _draggingLabelStartMouse = mouse;
                var curTopLeftImg = ToImage(hitLabel.Bounds.TopLeft);
                _draggingLabelOriginOffset = new Vector(curTopLeftImg.X - hitLabel.Label.FeatureImage.X, curTopLeftImg.Y - hitLabel.Label.FeatureImage.Y);
                _draggingLabelLiveOffset = _draggingLabelOriginOffset;
                _draggingLabelMoved = false;
                CaptureMouse();
                Cursor = Cursors.SizeAll;
                InvalidateVisual();
                e.Handled = true;
                return;
            }
            var target = WithinImage(p) ? (_guidedFlowActive ? HitTestCompatibleGuidedOverlay(p) : HitTestOverlay(p)) : null;
            if (e.ClickCount >= 2 && target is not null && !string.IsNullOrEmpty(target.Id))
            {
                SelectedId = target.Id;
                OverlaySelected?.Invoke(target.Id);
                OverlayDoubleClicked?.Invoke(target.Id);
                e.Handled = true;
                return;
            }
            _leftPanPending = true;
            _leftDownScreen = mouse;
            _lastMouse = mouse;
            _leftPendingSelectId = target?.Id ?? "";
            CaptureMouse();
            e.Handled = true;
            return;
        }
        if (!WithinImage(p)) return;
        if (_drawingTool == "point")
        {
            if (_guidedFlowActive && HitTestCompatibleGuidedOverlay(p) is { } ptHit)
            {
                SelectedId = ptHit.Id;
                OverlaySelected?.Invoke(ptHit.Id);
            }
            else
            {
                RegionDrawn?.Invoke("point", p.X, p.Y, p.X, p.Y);
            }
        }
        else
        {
            _leftDownScreen = mouse;
            _start = _end = p;
            _drawing = _clickPts.Count == 0;
            CaptureMouse();
            InvalidateVisual();
        }
        e.Handled = true;
    }

    protected override void OnContextMenuOpening(System.Windows.Controls.ContextMenuEventArgs e)
    {
        if (_suppressNextContextMenu)
        {
            _suppressNextContextMenu = false;
            e.Handled = true;
            return;
        }
        base.OnContextMenuOpening(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var mouse = e.GetPosition(this);
        _pointer = ToImage(mouse);
        if (_draggingMinimap)
        {
            PanToMinimapPoint(mouse);
            return;
        }
        if (_leftPanPending && (mouse - _leftDownScreen).Length >= 4)
        {
            _leftPanPending = false;
            _panning = true;
            _panButton = MouseButton.Left;
            Cursor = Cursors.ScrollAll;
        }
        if (_panning)
        {
            _pan += mouse - _lastMouse;
            _lastMouse = mouse;
        }
        else if (_draggingLabelId is not null)
        {
            var deltaScreen = mouse - _draggingLabelStartMouse;
            if (deltaScreen.Length >= 3) _draggingLabelMoved = true;
            var scale = Math.Max(0.05, View().Scale);
            _draggingLabelLiveOffset = _draggingLabelOriginOffset + new Vector(deltaScreen.X / scale, deltaScreen.Y / scale);
        }
        else if (_editingHandle is not null && _editingOrigin is not null)
        {
            UpdateEditedHandle(ToImage(mouse, true));
        }
        else if (_drawing)
        {
            _end = ToImage(mouse, true);
        }
        else if (_panMode)
        {
            _hoverOverlayId = "";
            Cursor = Cursors.SizeAll;
        }
        else if (TryGetMinimapRect(out var hoverMap) && hoverMap.Contains(mouse))
        {
            _hoverOverlayId = "";
            Cursor = Cursors.Hand;
        }
        else if (_drawingTool == "select")
        {
            if (_guidedFlowActive)
            {
                var compatHit = WithinImage(_pointer.Value) ? HitTestCompatibleGuidedOverlay(_pointer.Value) : null;
                _hoverOverlayId = compatHit?.Id ?? "";
                Cursor = compatHit is not null ? Cursors.Hand : Cursors.Arrow;
            }
            else if (_allowHandleEditing && WithinImage(_pointer.Value) && TryHitHandle(_pointer.Value, out var hOv, out var hoverHandle))
            {
                _hoverOverlayId = "";
                Cursor = CursorForHandle(hOv, hoverHandle, _pointer.Value);
            }
            else if (TryHitLabel(mouse) is { } hLab)
            {
                _hoverOverlayId = hLab.Label.Id;
                Cursor = Cursors.SizeAll;
            }
            else if (WithinImage(_pointer.Value) && HitTestOverlay(_pointer.Value) is { } hOver)
            {
                _hoverOverlayId = hOver.Id;
                Cursor = Cursors.Hand;
            }
            else
            {
                _hoverOverlayId = "";
                Cursor = Cursors.Arrow;
            }
        }
        else if (WithinImage(_pointer.Value))
        {
            _hoverSnapLine = null;
            _hoverSnapCircle = null;
            _hoverSnapEdgePoint = null;
            _hoverSnapTemplate = null;
            if (_clickPts.Count == 0 && _guidedFlowActive)
            {
                var compatHit = HitTestCompatibleGuidedOverlay(_pointer.Value);
                _hoverOverlayId = compatHit?.Id ?? "";
                if (compatHit is not null)
                {
                    Cursor = Cursors.Hand;
                }
                else
                {
                    UpdateSmartSnapHover(_pointer.Value);
                    Cursor = (_hoverSnapLine is not null || _hoverSnapCircle is not null || _hoverSnapEdgePoint is not null || _hoverSnapTemplate is not null) ? Cursors.Hand : Cursors.Cross;
                }
            }
            else
            {
                _hoverOverlayId = "";
                if (_clickPts.Count == 0) UpdateSmartSnapHover(_pointer.Value);
                Cursor = (_hoverSnapLine is not null || _hoverSnapCircle is not null || _hoverSnapEdgePoint is not null || _hoverSnapTemplate is not null) ? Cursors.Hand : Cursors.Cross;
            }
        }
        else
        {
            _hoverOverlayId = "";
            _hoverSnapLine = null;
            _hoverSnapCircle = null;
            _hoverSnapEdgePoint = null;
            _hoverSnapTemplate = null;
            Cursor = Cursors.Cross;
        }
        if (_pointer is { } pt && WithinImage(pt)) PointerProbed?.Invoke(pt.X, pt.Y, SampleGrayLevel(pt.X, pt.Y));
        else PointerProbed?.Invoke(-1, -1, null);
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (_draggingMinimap && e.ChangedButton == MouseButton.Left)
        {
            _draggingMinimap = false;
            ReleaseMouseCapture();
            Cursor = _panMode ? Cursors.SizeAll : (_drawingTool == "select" ? Cursors.Arrow : Cursors.Cross);
            e.Handled = true;
        }
        else if (_panning && e.ChangedButton == _panButton)
        {
            _panning = false;
            ReleaseMouseCapture();
            Cursor = _panMode ? Cursors.SizeAll : (_drawingTool == "select" ? Cursors.Arrow : Cursors.Cross);
            e.Handled = true;
        }
        else if (_draggingLabelId is not null && e.ChangedButton == MouseButton.Left)
        {
            var id = _draggingLabelId;
            var moved = _draggingLabelMoved;
            var finalOff = _draggingLabelLiveOffset;
            _draggingLabelId = null;
            _draggingLabelMoved = false;
            ReleaseMouseCapture();
            Cursor = Cursors.Arrow;
            if (moved) LabelMoved?.Invoke(id, finalOff.X, finalOff.Y);
            else { SelectedId = id; OverlaySelected?.Invoke(id); }
            InvalidateVisual();
            e.Handled = true;
        }
        else if (_leftPanPending && e.ChangedButton == MouseButton.Left)
        {
            _leftPanPending = false;
            ReleaseMouseCapture();
            SelectedId = _leftPendingSelectId;
            OverlaySelected?.Invoke(SelectedId);
            InvalidateVisual();
            e.Handled = true;
        }
        else if (_editingHandle is not null && _editingOrigin is not null && e.ChangedButton == MouseButton.Left)
        {
            UpdateEditedHandle(ToImage(e.GetPosition(this), true));
            var finished = _editingOrigin;
            var finishedHandle = _editingHandle;
            double x1 = _editX1, y1 = _editY1, x2 = _editX2, y2 = _editY2;
            double sw = _editSearchWidth, arcS = _editArcStart, arcE = _editArcEnd, dimOff = _editDimOffset;
            _editingHandle = null; _editingOrigin = null;
            ReleaseMouseCapture();
            Cursor = Cursors.Arrow;
            InvalidateVisual();
            if (finishedHandle == "dim-offset")
            {
                if (Math.Abs(dimOff - finished.DimensionOffset) > 0.3)
                    DimensionOffsetEdited?.Invoke(finished.Id, Math.Abs(dimOff) < 1.5 ? null : Math.Round(dimOff, 1));
            }
            else if (finishedHandle is "sw-circle-out" or "sw-circle-in")
            {
                var rNew = Math.Sqrt(Math.Pow(x2 - x1, 2) + Math.Pow(y2 - y1, 2));
                var (origX1, origY1, origX2, origY2) = GetRoiCoords(finished);
                var rOrig = Math.Sqrt(Math.Pow(origX2 - origX1, 2) + Math.Pow(origY2 - origY1, 2));
                if (Math.Abs(rNew - rOrig) > 0.2 || Math.Abs(sw - finished.SearchWidth) > 0.2)
                    CircleRingEdited?.Invoke(finished.Id, Math.Round(rNew, 2), Math.Round(sw, 1));
            }
            else if (finishedHandle is "sw+" or "sw-")
            {
                var (origX1, origY1, origX2, origY2) = GetRoiCoords(finished);
                if (Math.Abs(sw - finished.SearchWidth) > 0.2 || Math.Abs(x1 - origX1) > 0.2 || Math.Abs(y1 - origY1) > 0.2 || Math.Abs(x2 - origX2) > 0.2 || Math.Abs(y2 - origY2) > 0.2)
                    LineBoxEdited?.Invoke(finished.Id, Math.Round(x1, 2), Math.Round(y1, 2), Math.Round(x2, 2), Math.Round(y2, 2), Math.Round(sw, 1));
            }
            else if (finishedHandle == "sw-circle")
            {
                if (Math.Abs(sw - finished.SearchWidth) > 0.2) SearchWidthEdited?.Invoke(finished.Id, Math.Round(sw, 1));
            }
            else if (finishedHandle is "arc-p1" or "arc-p2" or "arc-p3")
            {
                var rNew = Math.Sqrt(Math.Pow(x2 - x1, 2) + Math.Pow(y2 - y1, 2));
                var (origX1, origY1, origX2, origY2) = GetRoiCoords(finished);
                var (origArcS, origArcE) = GetRoiArcAngles(finished);
                var rOrig = Math.Sqrt(Math.Pow(origX2 - origX1, 2) + Math.Pow(origY2 - origY1, 2));
                if (Math.Abs(x1 - origX1) > 0.2 || Math.Abs(y1 - origY1) > 0.2 || Math.Abs(rNew - rOrig) > 0.2 ||
                    Math.Abs(arcS - (origArcS ?? 0)) > 0.2 || Math.Abs(arcE - (origArcE ?? 180)) > 0.2)
                    ArcEdited3Pt?.Invoke(finished.Id, x1, y1, rNew, Math.Round(arcS, 1), Math.Round(arcE, 1));
            }
            else if (finishedHandle is "arc-start" or "arc-end")
            {
                var (origArcS, origArcE) = GetRoiArcAngles(finished);
                if (Math.Abs(arcS - (origArcS ?? 0)) > 0.2 || Math.Abs(arcE - (origArcE ?? 180)) > 0.2)
                    ArcAnglesEdited?.Invoke(finished.Id, Math.Round(arcS, 1), Math.Round(arcE, 1));
            }
            else
            {
                var (origX1, origY1, origX2, origY2) = GetRoiCoords(finished);
                if (Math.Abs(x1 - origX1) > 0.25 || Math.Abs(y1 - origY1) > 0.25 || Math.Abs(x2 - origX2) > 0.25 || Math.Abs(y2 - origY2) > 0.25)
                    RegionEdited?.Invoke(finished.Id, finished.Kind, x1, y1, x2, y2);
            }
            e.Handled = true;
        }
        else if ((_drawing || _clickPts.Count > 0) && e.ChangedButton == MouseButton.Left)
        {
            var screenEnd = e.GetPosition(this);
            _end = ToImage(screenEnd, true);
            var wasDrawing = _drawing;
            _drawing = false;
            if (IsMouseCaptured) ReleaseMouseCapture();

            if (_clickPts.Count > 0)
            {
                HandleMultiClickPoint(_end);
                InvalidateVisual();
                e.Handled = true;
                return;
            }

            if (wasDrawing && (screenEnd - _leftDownScreen).Length < 6)
            {
                var compatibleHit = _guidedFlowActive && WithinImage(_end) ? HitTestCompatibleGuidedOverlay(_end) : null;
                if (compatibleHit is not null)
                {
                    SelectedId = compatibleHit.Id;
                    OverlaySelected?.Invoke(compatibleHit.Id);
                }
                else if (TryCommitSmartSnapClick(_end))
                {
                    // SmartSnap 1-click subpixel feature committed
                }
                else if (_drawingTool is "line" or "datum" or "edge-point" or "circle" or "arc")
                {
                    // Start 2-click line/edge-point or 3-click circle/arc placement
                    _clickPts.Add(_end);
                }
                else if (_guidedFlowActive && WithinImage(_end) && HitTestOverlay(_end) is { } fallbackHit)
                {
                    SelectedId = fallbackHit.Id;
                    OverlaySelected?.Invoke(fallbackHit.Id);
                }
            }
            else if (wasDrawing && (_end - _start).Length >= .5)
            {
                var effEnd = (_drawingTool is "line" or "datum" or "edge-point") && (Keyboard.Modifiers & ModifierKeys.Shift) != 0
                    ? Snap45(_start, _end)
                    : _end;
                RegionDrawn?.Invoke(_drawingTool, _start.X, _start.Y, effEnd.X, effEnd.Y);
            }
            InvalidateVisual();
            e.Handled = true;
        }
    }

    private void HandleMultiClickPoint(Point pt)
    {
        if (_drawingTool is "line" or "datum" or "edge-point")
        {
            var p0 = _clickPts[0];
            var p1 = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? Snap45(p0, pt) : pt;
            if ((p1 - p0).Length < 4) return;
            _clickPts.Clear();
            RegionDrawn?.Invoke(_drawingTool, p0.X, p0.Y, p1.X, p1.Y);
            return;
        }
        if (_drawingTool is "circle" or "arc")
        {
            if (_clickPts.Count == 1)
            {
                if ((pt - _clickPts[0]).Length < 3) return;
                _clickPts.Add(pt);
                return;
            }
            if (_clickPts.Count >= 2)
            {
                var p1 = _clickPts[0];
                var p2 = _clickPts[1];
                if ((pt - p1).Length < 3 || (pt - p2).Length < 3) return;
                if (_drawingTool == "circle")
                {
                    if (TrySolve3PointCircle(p1, p2, pt, out var cx, out var cy, out var r))
                    {
                        _clickPts.Clear();
                        RegionDrawn?.Invoke("circle", cx, cy, cx + r, cy);
                    }
                }
                else
                {
                    if (TrySolve3PointArc(p1, p2, pt, out var cx, out var cy, out var r, out var sDeg, out var eDeg))
                    {
                        _clickPts.Clear();
                        ArcDrawn3Pt?.Invoke(cx, cy, r, sDeg, eDeg);
                    }
                }
            }
        }
    }


    private static Point Snap45(Point origin, Point target)
    {
        var dx = target.X - origin.X;
        var dy = target.Y - origin.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6) return target;
        var ang = Math.Round(Math.Atan2(dy, dx) / (Math.PI / 4.0)) * (Math.PI / 4.0);
        return new Point(origin.X + len * Math.Cos(ang), origin.Y + len * Math.Sin(ang));
    }


    private static Point GetOverlayAnchorPoint(CanvasOverlay ov) =>
        ov.Kind.ToLowerInvariant() is "circle" or "arc" or "circular-pitch" or "point"
            ? new Point(ov.X1, ov.Y1)
            : new Point((ov.X1 + ov.X2) * 0.5, (ov.Y1 + ov.Y2) * 0.5);

    public static bool TrySolve3PointCircle(Point p1, Point p2, Point p3, out double cx, out double cy, out double radius)
    {
        cx = cy = radius = 0;
        var d = 2.0 * (p1.X * (p2.Y - p3.Y) + p2.X * (p3.Y - p1.Y) + p3.X * (p1.Y - p2.Y));
        if (Math.Abs(d) < 1e-3) return false;
        var a1 = p1.X * p1.X + p1.Y * p1.Y;
        var a2 = p2.X * p2.X + p2.Y * p2.Y;
        var a3 = p3.X * p3.X + p3.Y * p3.Y;
        cx = (a1 * (p2.Y - p3.Y) + a2 * (p3.Y - p1.Y) + a3 * (p1.Y - p2.Y)) / d;
        cy = (a1 * (p3.X - p2.X) + a2 * (p1.X - p3.X) + a3 * (p2.X - p1.X)) / d;
        radius = Math.Sqrt((p1.X - cx) * (p1.X - cx) + (p1.Y - cy) * (p1.Y - cy));
        return double.IsFinite(cx) && double.IsFinite(cy) && double.IsFinite(radius) && radius is >= 4.0 and <= 50000.0;
    }

    public static bool TrySolve3PointArc(Point p1, Point p2, Point p3, out double cx, out double cy, out double radius, out double startDeg, out double endDeg)
    {
        startDeg = endDeg = 0;
        if (!TrySolve3PointCircle(p1, p2, p3, out cx, out cy, out radius)) return false;
        static double Norm(double deg) { deg %= 360.0; return deg < 0 ? deg + 360.0 : deg; }
        var a1 = Norm(Math.Atan2(cy - p1.Y, p1.X - cx) * 180.0 / Math.PI);
        var a2 = Norm(Math.Atan2(cy - p2.Y, p2.X - cx) * 180.0 / Math.PI);
        var a3 = Norm(Math.Atan2(cy - p3.Y, p3.X - cx) * 180.0 / Math.PI);
        var ccw12 = Norm(a2 - a1);
        var ccw13 = Norm(a3 - a1);
        if (ccw12 < ccw13)
        {
            startDeg = a1;
            endDeg = a1 + ccw13;
        }
        else
        {
            var ccw31 = Norm(a1 - a3);
            startDeg = a3;
            endDeg = a3 + ccw31;
        }
        var span = endDeg - startDeg;
        return span >= 5.0 && span <= 358.0;
    }

    private static Cursor CursorForHandle(CanvasOverlay ov, string handle, Point p)
    {
        if (handle == "move") return Cursors.SizeAll;
        if (handle is "tl" or "br") return Cursors.SizeNWSE;
        if (handle is "tr" or "bl") return Cursors.SizeNESW;
        var (ox1, oy1, ox2, oy2) = GetRoiCoords(ov);
        var kind = ov.Kind.ToLowerInvariant();
        if (handle == "a" && kind is "circle" or "arc" or "circular-pitch") return Cursors.SizeAll;
        if (handle is "sw+" or "sw-" or "dim-offset")
        {
            var dx = ox2 - ox1; var dy = oy2 - oy1;
            var ang = ((Math.Atan2(dx, -dy) * 180.0 / Math.PI) % 180.0 + 180.0) % 180.0;
            return CursorForAngle(ang);
        }
        if (handle is "sw-circle" or "sw-circle-out" or "sw-circle-in" or "r-circle")
        {
            var ang = ((Math.Atan2(p.Y - oy1, p.X - ox1) * 180.0 / Math.PI) % 180.0 + 180.0) % 180.0;
            return CursorForAngle(ang);
        }
        return Cursors.Cross;
    }

    private static Cursor CursorForAngle(double deg0To180)
    {
        if (deg0To180 < 22.5 || deg0To180 >= 157.5) return Cursors.SizeWE;
        if (deg0To180 < 67.5) return Cursors.SizeNWSE;
        if (deg0To180 < 112.5) return Cursors.SizeNS;
        return Cursors.SizeNESW;
    }

    private bool IsOverlayCompatibleForGuided(CanvasOverlay overlay)
    {
        var k = overlay.Kind.ToLowerInvariant();
        if (k == "dimension" && overlay.CanEditRoi) k = "line";
        if (k is "dimension" or "angle" or "template" or "rectangle" or "sample-path" or "circular-pitch" or "profile" or "circularity" or "straightness") return false;
        if (!string.IsNullOrWhiteSpace(GuidedAcceptKind))
        {
            foreach (var token in GuidedAcceptKind.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var match = token switch
                {
                    "line" => k == "line",
                    "point" => k == "point",
                    "circle" => k is "circle" or "arc",
                    "arc" => k == "arc",
                    "circle-or-point" => k is "circle" or "arc" or "point",
                    "any" => k is "line" or "circle" or "arc" or "point",
                    _ => false
                };
                if (match) return true;
            }
            return false;
        }
        return _drawingTool switch
        {
            "line" or "datum" => k == "line",
            "edge-point" or "point" => k == "point",
            "circle" => k is "circle" or "arc",
            "arc" => k == "arc",
            _ => k is "line" or "circle" or "arc" or "point"
        };
    }

    internal CanvasOverlay? HitTestCompatibleGuidedOverlay(Point p)
    {
        var scale = Math.Max(0.1, View().Scale);
        var tolerance = 13 / scale;
        var pointTolerance = 18 / scale;
        CanvasOverlay? bestOv = null;
        var bestScore = double.MaxValue;
        foreach (var overlay in _overlays.AsEnumerable().Reverse())
        {
            if (string.IsNullOrEmpty(overlay.Id) || overlay.Id == _guidedFirstId) continue;
            if (!IsOverlayCompatibleForGuided(overlay)) continue;
            if (!IsFinite(overlay.X1, overlay.Y1, overlay.X2, overlay.Y2)) continue;
            var isPoint = overlay.Kind.Equals("point", StringComparison.OrdinalIgnoreCase);
            var d = OverlayHitDistance(overlay, p);
            if (d > (isPoint ? pointTolerance : tolerance)) continue;
            // Prefer point overlays when a point sits directly on top of a line or circle center
            var score = isPoint ? d - 4.0 / scale : d;
            if (score < bestScore) { bestScore = score; bestOv = overlay; }
        }
        return bestOv;
    }

    private PlacedLabel? TryHitLabel(Point screenPt)
    {
        for (var i = _lastPlacedLabels.Count - 1; i >= 0; i--)
            if (_lastPlacedLabels[i].Bounds.Contains(screenPt))
                return _lastPlacedLabels[i];
        return null;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!HasViewport) return;
        var cursor = e.GetPosition(this);
        var before = ToImage(cursor);
        _zoom = Math.Clamp(_zoom * Math.Pow(1.18, e.Delta / 120.0), .2, 30);
        var after = ToScreen(before);
        _pan += cursor - after;
        InvalidateVisual();
        ZoomChanged?.Invoke(View().Scale * 100);
        e.Handled = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _pointer = null;
        _hoverOverlayId = "";
        _hoverSnapLine = null;
        _hoverSnapCircle = null;
        _hoverSnapEdgePoint = null;
        _hoverSnapTemplate = null;
        PointerProbed?.Invoke(-1, -1, null);
        InvalidateVisual();
    }

    private void UpdateSmartSnapHover(Point imgPt)
    {
        _hoverSnapLine = null;
        _hoverSnapCircle = null;
        _hoverSnapEdgePoint = null;
        _hoverSnapTemplate = null;
        if (!_smartSnapEnabled || _smartEdges is null || (Keyboard.Modifiers & ModifierKeys.Alt) != 0) return;
        var maxDist = Math.Clamp(14.0 / Math.Max(0.1, View().Scale), 6.0, 26.0);
        if (_drawingTool is "line" or "datum")
        {
            _hoverSnapLine = FlashMeasure.Core.MeasurementEngine.SnapLine(_smartEdges, imgPt.X, imgPt.Y, maxDist);
        }
        else if (_drawingTool == "circle")
        {
            _hoverSnapCircle = FlashMeasure.Core.MeasurementEngine.SnapCircle(_smartEdges, imgPt.X, imgPt.Y, maxDist);
            _hoverSnapIsArc = false;
        }
        else if (_drawingTool == "arc")
        {
            _hoverSnapCircle = FlashMeasure.Core.MeasurementEngine.SnapArc(_smartEdges, imgPt.X, imgPt.Y, maxDist);
            _hoverSnapIsArc = true;
        }
        else if (_drawingTool == "edge-point")
        {
            _hoverSnapEdgePoint = FlashMeasure.Core.MeasurementEngine.SnapEdgePoint(_smartEdges, imgPt.X, imgPt.Y, maxDist);
        }
        else if (_drawingTool == "template")
        {
            var pad = Math.Clamp(18.0 / Math.Max(0.1, View().Scale), 10.0, 32.0);
            _hoverSnapTemplate = FlashMeasure.Core.MeasurementEngine.SnapTemplateRegion(_smartEdges, imgPt.X, imgPt.Y, pad);
        }
    }

    private bool TryCommitSmartSnapClick(Point imgPt)
    {
        if (!_smartSnapEnabled || _smartEdges is null || (Keyboard.Modifiers & ModifierKeys.Alt) != 0) return false;
        var maxDist = Math.Clamp(14.0 / Math.Max(0.1, View().Scale), 6.0, 26.0);
        if (_drawingTool is "line" or "datum")
        {
            var snap = FlashMeasure.Core.MeasurementEngine.SnapLine(_smartEdges, imgPt.X, imgPt.Y, maxDist);
            if (snap is null) return false;
            _hoverSnapLine = null;
            if (SmartLineSnapped is not null) SmartLineSnapped(_drawingTool, snap);
            else RegionDrawn?.Invoke(_drawingTool, snap.X1, snap.Y1, snap.X2, snap.Y2);
            return true;
        }
        if (_drawingTool == "circle")
        {
            var snap = FlashMeasure.Core.MeasurementEngine.SnapCircle(_smartEdges, imgPt.X, imgPt.Y, maxDist);
            if (snap is null) return false;
            _hoverSnapCircle = null;
            if (SmartCircleSnapped is not null) SmartCircleSnapped(snap);
            else RegionDrawn?.Invoke("circle", snap.CenterX, snap.CenterY, snap.CenterX + snap.Radius, snap.CenterY);
            return true;
        }
        if (_drawingTool == "arc")
        {
            var snap = FlashMeasure.Core.MeasurementEngine.SnapArc(_smartEdges, imgPt.X, imgPt.Y, maxDist);
            if (snap is null) return false;
            _hoverSnapCircle = null;
            if (SmartArcSnapped is not null) SmartArcSnapped(snap);
            else ArcDrawn3Pt?.Invoke(snap.CenterX, snap.CenterY, snap.Radius, snap.StartAngleDegrees, snap.EndAngleDegrees);
            return true;
        }
        if (_drawingTool == "edge-point")
        {
            var snap = FlashMeasure.Core.MeasurementEngine.SnapEdgePoint(_smartEdges, imgPt.X, imgPt.Y, maxDist);
            if (snap is null) return false;
            _hoverSnapEdgePoint = null;
            RegionDrawn?.Invoke("edge-point", snap.ScanX1, snap.ScanY1, snap.ScanX2, snap.ScanY2);
            return true;
        }
        if (_drawingTool == "template")
        {
            var pad = Math.Clamp(18.0 / Math.Max(0.1, View().Scale), 10.0, 32.0);
            var snap = FlashMeasure.Core.MeasurementEngine.SnapTemplateRegion(_smartEdges, imgPt.X, imgPt.Y, pad);
            if (snap is null) return false;
            _hoverSnapTemplate = null;
            RegionDrawn?.Invoke("template", snap.X1, snap.Y1, snap.X2, snap.Y2);
            return true;
        }
        return false;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _drawing = false;
        _panning = false;
        _draggingMinimap = false;
        _leftPanPending = false;
        _editingHandle = null;
        _editingOrigin = null;
        _draggingLabelId = null;
        Cursor = _panMode ? Cursors.SizeAll : (_drawingTool == "select" ? Cursors.Arrow : Cursors.Cross);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape) { CancelInteraction(); e.Handled = true; }
        else if (e.Key == Key.Home) { FitToView(); e.Handled = true; }
    }

    public void CancelInteraction()
    {
        _drawing = false;
        _clickPts.Clear();
        _panning = false;
        _draggingMinimap = false;
        _leftPanPending = false;
        _editingHandle = null;
        _editingOrigin = null;
        _draggingLabelId = null;
        _hoverOverlayId = "";
        _hoverSnapLine = null;
        _hoverSnapCircle = null;
        _hoverSnapTemplate = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        InvalidateVisual();
    }

    private bool TryHitHandle(Point p, out CanvasOverlay overlay, out string handle)
    {
        overlay = null!; handle = "";
        if (string.IsNullOrEmpty(_selectedId)) return false;
        var selected = _overlays.FirstOrDefault(o => o.Id == _selectedId);
        if (selected is null) return false;
        var (rx1, ry1, rx2, ry2) = GetRoiCoords(selected);
        if (!IsFinite(rx1, ry1, rx2, ry2)) return false;
        var scale = Math.Max(0.1, View().Scale);
        var sP = ToScreen(p);
        var kind = selected.Kind.ToLowerInvariant();
        if (kind == "dimension")
        {
            if (selected.CanEditRoi)
            {
                var rA = ToScreen(new Point(rx1, ry1));
                var rB = ToScreen(new Point(rx2, ry2));
                if ((sP - rA).Length <= 11) { overlay = selected; handle = "a"; return true; }
                if ((sP - rB).Length <= 11) { overlay = selected; handle = "b"; return true; }
            }
            var dA = ToScreen(new Point(selected.X1, selected.Y1));
            var dB = ToScreen(new Point(selected.X2, selected.Y2));
            var dv = dB - dA;
            if (dv.Length <= 6) return false;
            dv.Normalize();
            var dn = new Vector(-dv.Y, dv.X);
            var sOff = selected.DimensionOffset * scale;
            if (SegmentDistance(sP, dA + dn * sOff, dB + dn * sOff) <= 9)
            {
                overlay = selected;
                handle = selected.CanEditRoi && Math.Abs(selected.DimensionOffset) < 1.0 ? "move" : "dim-offset";
                return true;
            }
            return false;
        }
        if (!selected.CanEditRoi) return false;
        if (selected.IsRectRoi || kind is "template" or "rectangle")
        {
            double l = Math.Min(rx1, rx2), r = Math.Max(rx1, rx2);
            double t = Math.Min(ry1, ry2), b = Math.Max(ry1, ry2);
            var tol = 10 / scale;
            if ((p - new Point(l, t)).Length <= tol) { overlay = selected; handle = "tl"; return true; }
            if ((p - new Point(r, t)).Length <= tol) { overlay = selected; handle = "tr"; return true; }
            if ((p - new Point(l, b)).Length <= tol) { overlay = selected; handle = "bl"; return true; }
            if ((p - new Point(r, b)).Length <= tol) { overlay = selected; handle = "br"; return true; }
            if (p.X >= l && p.X <= r && p.Y >= t && p.Y <= b) { overlay = selected; handle = "move"; return true; }
            return false;
        }
        var a = new Point(rx1, ry1);
        var bPt = new Point(rx2, ry2);
        var sA = ToScreen(a);
        var sB = ToScreen(bPt);

        // ===== instrument layout spec: Circle & Arc 3-point control squares, ring border width, interior move =====
        if (kind is "circle" or "arc" or "circular-pitch")
        {
            var rImg = Math.Sqrt(Math.Pow(rx2 - rx1, 2) + Math.Pow(ry2 - ry1, 2));
            var rPx = (sB - sA).Length;
            var distC = (sP - sA).Length;
            var dRim = Math.Abs(distC - rPx);
            var bandPx = selected.SearchWidth > 0 ? Math.Max(3, selected.SearchWidth * scale) : 0;
            var isSectorCircularPitch = kind == "circular-pitch" && GetRoiArcAngles(selected) is { Start: not null, End: not null };

            // Priority 1: 3 numbered square control points directly on circle/arc curve (cursor: +)
            if (rImg > 1)
            {
                if (kind == "arc" || isSectorCircularPitch)
                {
                    var (rArcS, rArcE) = GetRoiArcAngles(selected);
                    var (p1, p2, p3) = GetArc3ControlPoints(rx1, ry1, rImg, rArcS ?? 0, rArcE ?? 180);
                    if ((sP - ToScreen(p1)).Length <= 11) { overlay = selected; handle = "arc-p1"; return true; }
                    if ((sP - ToScreen(p2)).Length <= 11) { overlay = selected; handle = "arc-p2"; return true; }
                    if ((sP - ToScreen(p3)).Length <= 11) { overlay = selected; handle = "arc-p3"; return true; }
                }
                else
                {
                    var (p1, p2, p3) = GetCircle3ControlPoints(rx1, ry1, rImg);
                    if ((sP - ToScreen(p1)).Length <= 11) { overlay = selected; handle = "c1"; return true; }
                    if ((sP - ToScreen(p2)).Length <= 11) { overlay = selected; handle = "c2"; return true; }
                    if ((sP - ToScreen(p3)).Length <= 11) { overlay = selected; handle = "c3"; return true; }
                }
            }

            // Priority 2: Independent outer / inner pink search borders -> resize only that ring (Shift = symmetric)
            if (bandPx >= 3 && IsWithinArcSpan(selected, p))
            {
                var dOuter = Math.Abs(distC - (rPx + bandPx));
                var dInner = rPx > bandPx + 3 ? Math.Abs(distC - (rPx - bandPx)) : double.MaxValue;
                var borderTol = bandPx >= 8 ? 7.0 : 4.5;
                if (dOuter <= borderTol && dOuter <= dInner && (bandPx >= 8 || dOuter < dRim))
                {
                    overlay = selected; handle = "sw-circle-out"; return true;
                }
                if (dInner <= borderTol && (bandPx >= 8 || dInner < dRim))
                {
                    overlay = selected; handle = "sw-circle-in"; return true;
                }
                // Priority 2.5: Dragging the dashed ROI center circle scales the whole ring concentrically (keeping ring width fixed)
                if (bandPx >= 10 && dRim <= 5.5)
                {
                    overlay = selected; handle = "r-circle"; return true;
                }
            }

            // Priority 3: Anywhere inside the pink detection ring band OR center square -> translate entire ROI (cursor: ✥)
            if (distC <= 11) { overlay = selected; handle = "move"; return true; }
            if (dRim <= Math.Max(8, bandPx) && IsWithinArcSpan(selected, p)) { overlay = selected; handle = "move"; return true; }
            if (kind != "arc" && distC <= Math.Min(rPx * 0.45, 22)) { overlay = selected; handle = "move"; return true; }
            return false;
        }

        // ===== instrument layout spec: Edge Point scan line endpoints & body move =====
        if (kind == "point")
        {
            if ((sB - sA).Length > 6)
            {
                if ((sP - sA).Length <= 10) { overlay = selected; handle = "a"; return true; }
                if ((sP - sB).Length <= 10) { overlay = selected; handle = "b"; return true; }
                if (SegmentDistance(sP, sA, sB) <= 8) { overlay = selected; handle = "move"; return true; }
            }
            else if ((sP - sA).Length <= 11) { overlay = selected; handle = "a"; return true; }
            return false;
        }

        // ===== instrument layout spec: Line endpoints, pink border width, interior move =====
        if ((sP - sA).Length <= 11) { overlay = selected; handle = "a"; return true; }
        if ((sP - sB).Length <= 11) { overlay = selected; handle = "b"; return true; }

        if (kind is "line" or "sample-path")
        {
            var sDelta = sB - sA;
            var segLenPx = sDelta.Length;
            if (segLenPx > 4)
            {
                var u = sDelta / segLenPx;
                var n = new Vector(-u.Y, u.X);
                var along = Vector.Multiply(sP - sA, u);
                var perp = Vector.Multiply(sP - sA, n);
                var absPerp = Math.Abs(perp);
                var bandPx = selected.SearchWidth > 0 ? Math.Max(3, selected.SearchWidth * scale) : 0;
                if (bandPx >= 3 && along >= -4 && along <= segLenPx + 4)
                {
                    var dPlus = Math.Abs(perp - bandPx);
                    var dMinus = Math.Abs(perp + bandPx);
                    var borderTol = bandPx >= 8 ? 6.5 : 4.5;
                    if (dPlus <= borderTol && (bandPx >= 8 || dPlus < absPerp)) { overlay = selected; handle = "sw+"; return true; }
                    if (dMinus <= borderTol && (bandPx >= 8 || dMinus < absPerp)) { overlay = selected; handle = "sw-"; return true; }
                }
                if (along >= -2 && along <= segLenPx + 2 && absPerp <= Math.Max(8, bandPx))
                {
                    overlay = selected; handle = "move"; return true;
                }
            }
            return false;
        }
        if (SegmentDistance(sP, sA, sB) <= 9) { overlay = selected; handle = "move"; return true; }
        return false;
    }

    private static bool IsWithinArcSpan(CanvasOverlay ov, Point p)
    {
        var (rArcS, rArcE) = GetRoiArcAngles(ov);
        if (!(ov.Kind.Equals("arc", StringComparison.OrdinalIgnoreCase) || ov.Kind.Equals("circular-pitch", StringComparison.OrdinalIgnoreCase)) ||
            rArcS is not { } s || rArcE is not { } e) return true;
        var (cx, cy, _, _) = GetRoiCoords(ov);
        var ang = Math.Atan2(cy - p.Y, p.X - cx) * 180.0 / Math.PI;
        while (ang < s - 12) ang += 360;
        while (ang > e + 12) ang -= 360;
        return ang >= s - 12 && ang <= e + 12;
    }

    private void UpdateEditedHandle(Point p)
    {
        if (_editingOrigin is null || _editingHandle is null || !HasViewport) return;
        double maxW = ContentWidth - 1, maxH = ContentHeight - 1;
        var (ox1, oy1, ox2, oy2) = GetRoiCoords(_editingOrigin);
        var kind = _editingOrigin.Kind.ToLowerInvariant();
        if (_editingHandle == "dim-offset")
        {
            var a = new Point(_editingOrigin.X1, _editingOrigin.Y1);
            var b = new Point(_editingOrigin.X2, _editingOrigin.Y2);
            var delta = b - a;
            if (delta.Length > 1)
            {
                delta.Normalize();
                var normal = new Vector(-delta.Y, delta.X);
                var rawOff = Vector.Multiply(p - a, normal);
                _editDimOffset = Math.Abs(rawOff) < 3.0 ? 0.0 : Math.Clamp(rawOff, -Math.Max(maxW, maxH), Math.Max(maxW, maxH));
            }
            return;
        }
        if (_editingHandle is "sw+" or "sw-")
        {
            var a = new Point(ox1, oy1);
            var b = new Point(ox2, oy2);
            var delta = b - a;
            if (delta.Length > 1)
            {
                delta.Normalize();
                var normal = new Vector(-delta.Y, delta.X);
                var origW = _editingOrigin.SearchWidth > 0 ? _editingOrigin.SearchWidth : 10.0;
                var perp = Vector.Multiply(p - a, normal);
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                {
                    _editX1 = ox1; _editY1 = oy1;
                    _editX2 = ox2; _editY2 = oy2;
                    _editSearchWidth = Math.Clamp(Math.Abs(perp), 2, 200);
                    return;
                }
                double posSide, negSide;
                if (_editingHandle == "sw+")
                {
                    negSide = -origW;
                    posSide = Math.Clamp(perp, negSide + 4.0, negSide + 400.0);
                }
                else
                {
                    posSide = origW;
                    negSide = Math.Clamp(perp, posSide - 400.0, posSide - 4.0);
                }
                var shift = (posSide + negSide) * 0.5;
                _editX1 = Math.Clamp(ox1 + normal.X * shift, 0, maxW);
                _editY1 = Math.Clamp(oy1 + normal.Y * shift, 0, maxH);
                _editX2 = Math.Clamp(ox2 + normal.X * shift, 0, maxW);
                _editY2 = Math.Clamp(oy2 + normal.Y * shift, 0, maxH);
                _editSearchWidth = Math.Clamp((posSide - negSide) * 0.5, 2, 200);
            }
            return;
        }
        if (_editingHandle is "sw-circle-out" or "sw-circle-in")
        {
            var origR = Math.Sqrt(Math.Pow(ox2 - ox1, 2) + Math.Pow(oy2 - oy1, 2));
            var origW = _editingOrigin.SearchWidth > 0 ? _editingOrigin.SearchWidth : 12.0;
            var dist = Math.Sqrt(Math.Pow(p.X - ox1, 2) + Math.Pow(p.Y - oy1, 2));
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            {
                _editX1 = ox1; _editY1 = oy1;
                _editX2 = ox1 + origR; _editY2 = oy1;
                _editSearchWidth = Math.Clamp(Math.Abs(dist - origR), 2, 200);
                return;
            }
            var origIn = Math.Max(1.0, origR - origW);
            var origOut = origR + origW;
            double newIn, newOut;
            if (_editingHandle == "sw-circle-out")
            {
                newIn = origIn;
                newOut = Math.Clamp(dist, newIn + 4.0, newIn + 400.0);
            }
            else
            {
                newOut = origOut;
                var minIn = Math.Max(1.0, newOut - 400.0);
                var maxIn = Math.Max(minIn, newOut - 4.0);
                newIn = Math.Clamp(dist, minIn, maxIn);
            }
            var newR = (newIn + newOut) * 0.5;
            var newW = Math.Clamp((newOut - newIn) * 0.5, 2, 200);
            _editX1 = ox1; _editY1 = oy1;
            _editX2 = ox1 + newR; _editY2 = oy1;
            _editSearchWidth = newW;
            return;
        }
        if (_editingHandle == "r-circle")
        {
            var origW = _editingOrigin.SearchWidth > 0 ? _editingOrigin.SearchWidth : 12.0;
            var dist = Math.Sqrt(Math.Pow(p.X - ox1, 2) + Math.Pow(p.Y - oy1, 2));
            var newR = Math.Clamp(dist, Math.Max(4.0, origW + 1.0), Math.Max(maxW, maxH) * 2.0);
            _editX1 = ox1; _editY1 = oy1;
            _editX2 = ox1 + newR; _editY2 = oy1;
            _editSearchWidth = origW;
            return;
        }
        if (_editingHandle == "sw-circle")
        {
            var origR = Math.Sqrt(Math.Pow(ox2 - ox1, 2) + Math.Pow(oy2 - oy1, 2));
            var dist = Math.Sqrt(Math.Pow(p.X - ox1, 2) + Math.Pow(p.Y - oy1, 2));
            _editSearchWidth = Math.Clamp(Math.Abs(dist - origR), 2, 200);
            return;
        }
        if (_editingHandle is "c1" or "c2" or "c3")
        {
            var cp = new Point(Math.Clamp(p.X, 1, maxW - 1), Math.Clamp(p.Y, 1, maxH - 1));
            var p1 = _editingHandle == "c1" ? cp : _editP1;
            var p2 = _editingHandle == "c2" ? cp : _editP2;
            var p3 = _editingHandle == "c3" ? cp : _editP3;
            if (TrySolve3PointCircle(p1, p2, p3, out var ncx, out var ncy, out var nr) && nr >= 4 && nr <= Math.Max(maxW, maxH) * 4)
            {
                _editP1 = p1; _editP2 = p2; _editP3 = p3;
                _editX1 = ncx; _editY1 = ncy;
                _editX2 = ncx + nr; _editY2 = ncy;
            }
            return;
        }
        if (_editingHandle is "arc-p1" or "arc-p2" or "arc-p3")
        {
            var cp = new Point(Math.Clamp(p.X, 1, maxW - 1), Math.Clamp(p.Y, 1, maxH - 1));
            var p1 = _editingHandle == "arc-p1" ? cp : _editP1;
            var p2 = _editingHandle == "arc-p2" ? cp : _editP2;
            var p3 = _editingHandle == "arc-p3" ? cp : _editP3;
            if (TrySolve3PointArc(p1, p2, p3, out var ncx, out var ncy, out var nr, out var nStart, out var nEnd) && nr >= 4 && nr <= Math.Max(maxW, maxH) * 4)
            {
                _editP1 = p1; _editP2 = p2; _editP3 = p3;
                _editX1 = ncx; _editY1 = ncy;
                _editX2 = ncx + nr; _editY2 = ncy;
                _editArcStart = nStart;
                _editArcEnd = nEnd;
            }
            return;
        }
        if (_editingHandle is "arc-start" or "arc-end")
        {
            var deg = Math.Atan2(oy1 - p.Y, p.X - ox1) * 180.0 / Math.PI;
            if (_editingHandle == "arc-start")
            {
                var target = deg;
                while (target > _editArcEnd - 10) target -= 360;
                while (target < _editArcEnd - 360) target += 360;
                _editArcStart = Math.Clamp(target, _editArcEnd - 359, _editArcEnd - 10);
            }
            else
            {
                var target = deg;
                while (target < _editArcStart + 10) target += 360;
                while (target > _editArcStart + 360) target -= 360;
                _editArcEnd = Math.Clamp(target, _editArcStart + 10, _editArcStart + 359);
            }
            return;
        }
        if (_editingOrigin.IsRectRoi || kind is "template" or "rectangle")
        {
            double l = Math.Clamp(Math.Min(ox1, ox2), 0, maxW);
            double r = Math.Clamp(Math.Max(ox1, ox2), l, maxW);
            double t = Math.Clamp(Math.Min(oy1, oy2), 0, maxH);
            double b = Math.Clamp(Math.Max(oy1, oy2), t, maxH);
            var minSize = kind == "template" ? 16.0 : 6.0;
            switch (_editingHandle)
            {
                case "tl":
                    _editX1 = Math.Clamp(p.X, 0, Math.Max(0, r - minSize));
                    _editY1 = Math.Clamp(p.Y, 0, Math.Max(0, b - minSize));
                    _editX2 = r; _editY2 = b;
                    break;
                case "tr":
                    _editX1 = l;
                    _editY1 = Math.Clamp(p.Y, 0, Math.Max(0, b - minSize));
                    _editX2 = Math.Clamp(p.X, Math.Min(maxW, l + minSize), maxW);
                    _editY2 = b;
                    break;
                case "bl":
                    _editX1 = Math.Clamp(p.X, 0, Math.Max(0, r - minSize));
                    _editY1 = t; _editX2 = r;
                    _editY2 = Math.Clamp(p.Y, Math.Min(maxH, t + minSize), maxH);
                    break;
                case "br":
                    _editX1 = l; _editY1 = t;
                    _editX2 = Math.Clamp(p.X, Math.Min(maxW, l + minSize), maxW);
                    _editY2 = Math.Clamp(p.Y, Math.Min(maxH, t + minSize), maxH);
                    break;
                case "move":
                    var minDx = -l; var maxDx = Math.Max(minDx, maxW - r);
                    var minDy = -t; var maxDy = Math.Max(minDy, maxH - b);
                    var dx = Math.Clamp(p.X - _editGrabStart.X, minDx, maxDx);
                    var dy = Math.Clamp(p.Y - _editGrabStart.Y, minDy, maxDy);
                    _editX1 = l + dx; _editY1 = t + dy; _editX2 = r + dx; _editY2 = b + dy;
                    break;
            }
            return;
        }
        if (kind is "circle" or "arc" or "circular-pitch")
        {
            var origR = Math.Sqrt(Math.Pow(ox2 - ox1, 2) + Math.Pow(oy2 - oy1, 2));
            if (_editingHandle == "a")
            {
                _editX1 = Math.Clamp(p.X, 2, maxW - 2);
                _editY1 = Math.Clamp(p.Y, 2, maxH - 2);
                _editX2 = _editX1 + origR; _editY2 = _editY1;
            }
            else if (_editingHandle == "move")
            {
                var dx = p.X - _editGrabStart.X; var dy = p.Y - _editGrabStart.Y;
                _editX1 = Math.Clamp(ox1 + dx, 2, maxW - 2);
                _editY1 = Math.Clamp(oy1 + dy, 2, maxH - 2);
                _editX2 = _editX1 + origR; _editY2 = _editY1;
            }
            else
            {
                var newR = Math.Max(4, Math.Sqrt(Math.Pow(p.X - ox1, 2) + Math.Pow(p.Y - oy1, 2)));
                _editX1 = ox1; _editY1 = oy1;
                _editX2 = _editX1 + newR; _editY2 = _editY1;
            }
            return;
        }
        if (kind == "point" && _editingHandle == "a" && Math.Abs(ox2 - ox1) < 1e-3 && Math.Abs(oy2 - oy1) < 1e-3)
        {
            _editX1 = _editX2 = Math.Clamp(p.X, 0, maxW);
            _editY1 = _editY2 = Math.Clamp(p.Y, 0, maxH);
            return;
        }
        switch (_editingHandle)
        {
            case "a": _editX1 = p.X; _editY1 = p.Y; _editX2 = ox2; _editY2 = oy2; break;
            case "b": _editX1 = ox1; _editY1 = oy1; _editX2 = p.X; _editY2 = p.Y; break;
            case "move":
                var dx = p.X - _editGrabStart.X; var dy = p.Y - _editGrabStart.Y;
                _editX1 = Math.Clamp(ox1 + dx, 0, maxW); _editY1 = Math.Clamp(oy1 + dy, 0, maxH);
                _editX2 = Math.Clamp(ox2 + dx, 0, maxW); _editY2 = Math.Clamp(oy2 + dy, 0, maxH);
                break;
        }
    }

    internal void SimulateHandleDragForVerification(string id, string handle, double targetX, double targetY)
    {
        var ov = _overlays.FirstOrDefault(o => o.Id == id) ?? throw new InvalidOperationException("找不到待拖拽句柄的覆盖层：" + id);
        var (ox1, oy1, ox2, oy2) = GetRoiCoords(ov);
        _editingOrigin = ov; _editingHandle = handle;
        _editX1 = ox1; _editY1 = oy1; _editX2 = ox2; _editY2 = oy2;
        _editSearchWidth = ov.SearchWidth > 0 ? ov.SearchWidth : 12;
        var (initArcS, initArcE) = GetRoiArcAngles(ov);
        _editArcStart = initArcS ?? 0;
        _editArcEnd = initArcE ?? 180;
        if (handle is "c1" or "c2" or "c3")
        {
            var r0 = Math.Sqrt(Math.Pow(ox2 - ox1, 2) + Math.Pow(oy2 - oy1, 2));
            (_editP1, _editP2, _editP3) = GetCircle3ControlPoints(ox1, oy1, r0);
        }
        else if (handle is "arc-p1" or "arc-p2" or "arc-p3")
        {
            var r0 = Math.Sqrt(Math.Pow(ox2 - ox1, 2) + Math.Pow(oy2 - oy1, 2));
            (_editP1, _editP2, _editP3) = GetArc3ControlPoints(ox1, oy1, r0, _editArcStart, _editArcEnd);
        }
        _editGrabStart = new Point((ox1 + ox2) / 2, (oy1 + oy2) / 2);
        UpdateEditedHandle(new Point(targetX, targetY));
        double x1 = _editX1, y1 = _editY1, x2 = _editX2, y2 = _editY2, sw = _editSearchWidth, arcS = _editArcStart, arcE = _editArcEnd;
        _editingHandle = null; _editingOrigin = null;
        if (handle is "sw-circle-out" or "sw-circle-in")
        {
            var newR = Math.Sqrt(Math.Pow(x2 - x1, 2) + Math.Pow(y2 - y1, 2));
            CircleRingEdited?.Invoke(ov.Id, Math.Round(newR, 2), Math.Round(sw, 1));
        }
        else if (handle is "sw+" or "sw-")
        {
            LineBoxEdited?.Invoke(ov.Id, Math.Round(x1, 2), Math.Round(y1, 2), Math.Round(x2, 2), Math.Round(y2, 2), Math.Round(sw, 1));
        }
        else if (handle == "sw-circle")
        {
            SearchWidthEdited?.Invoke(ov.Id, Math.Round(sw, 1));
        }
        else if (handle is "arc-p1" or "arc-p2" or "arc-p3")
        {
            var newR = Math.Sqrt(Math.Pow(x2 - x1, 2) + Math.Pow(y2 - y1, 2));
            ArcEdited3Pt?.Invoke(ov.Id, x1, y1, newR, Math.Round(arcS, 1), Math.Round(arcE, 1));
        }
        else
        {
            RegionEdited?.Invoke(ov.Id, ov.Kind, x1, y1, x2, y2);
        }
    }

    internal void SimulateThreePointDrawForVerification(string tool, Point p1, Point p2, Point p3)
    {
        DrawingTool = tool;
        _clickPts.Clear();
        _clickPts.Add(p1);
        HandleMultiClickPoint(p2);
        HandleMultiClickPoint(p3);
    }

    internal List<CanvasOverlay> HitTestAllOverlays(Point p)
    {
        var tolerance = 11 / Math.Max(0.1, View().Scale);
        var hits = new List<(CanvasOverlay Overlay, double Distance)>();
        foreach (var overlay in _overlays.AsEnumerable().Reverse())
        {
            if (!IsFinite(overlay.X1, overlay.Y1, overlay.X2, overlay.Y2)) continue;
            var distance = OverlayHitDistance(overlay, p);
            if (distance <= tolerance) hits.Add((overlay, distance));
        }
        return hits.OrderBy(h => h.Distance).Select(h => h.Overlay).ToList();
    }

    private CanvasOverlay? HitTestOverlay(Point p) => HitTestOverlay(p, out _);

    private CanvasOverlay? HitTestOverlay(Point p, out double bestDistance)
    {
        var tolerance = 11 / Math.Max(0.1, View().Scale);
        CanvasOverlay? nearest = null;
        var best = tolerance;
        foreach (var overlay in _overlays.AsEnumerable().Reverse())
        {
            if (!IsFinite(overlay.X1, overlay.Y1, overlay.X2, overlay.Y2)) continue;
            var distance = OverlayHitDistance(overlay, p);
            if (distance <= best) { best = distance; nearest = overlay; }
        }
        bestDistance = nearest is not null ? best : double.MaxValue;
        return nearest;
    }

    private static double OverlayHitDistance(CanvasOverlay overlay, Point p)
    {
        var a = new Point(overlay.X1, overlay.Y1);
        var b = new Point(overlay.X2, overlay.Y2);
        var kind = overlay.Kind.ToLowerInvariant();
        if (overlay.IsRectRoi || kind is "template" or "rectangle")
        {
            var (rx1, ry1, rx2, ry2) = GetRoiCoords(overlay);
            var rect = new Rect(new Point(rx1, ry1), new Point(rx2, ry2));
            if (rect.Contains(p)) return 0;
            var rectDist = Math.Min(Math.Min(SegmentDistance(p, rect.TopLeft, rect.TopRight),
                SegmentDistance(p, rect.TopRight, rect.BottomRight)),
                Math.Min(SegmentDistance(p, rect.BottomRight, rect.BottomLeft),
                SegmentDistance(p, rect.BottomLeft, rect.TopLeft)));
            if (overlay.DisplayContours is { Count: > 0 } rectMulti)
                return Math.Min(rectDist, rectMulti.Where(c => c.Count > 1).Select(c => Enumerable.Range(1, c.Count - 1).Min(i => SegmentDistance(p, c[i - 1], c[i]))).DefaultIfEmpty(double.PositiveInfinity).Min());
            if (overlay.DisplayContour is { Count: > 1 } rectContour)
                return Math.Min(rectDist, Enumerable.Range(1, rectContour.Count - 1).Min(i => SegmentDistance(p, rectContour[i - 1], rectContour[i])));
            return rectDist;
        }
        if (overlay.DisplayContours is { Count: > 0 } multiContour)
            return multiContour.Where(c => c.Count > 1).Select(c => Enumerable.Range(1, c.Count - 1).Min(i => SegmentDistance(p, c[i - 1], c[i]))).DefaultIfEmpty(double.PositiveInfinity).Min();
        if (overlay.DisplayContour is { Count: > 1 } contour)
            return Enumerable.Range(1, contour.Count - 1).Min(i => SegmentDistance(p, contour[i - 1], contour[i]));
        if (kind is "arc" or "angle" && overlay.ArcStart is { } arcS && overlay.ArcEnd is { } arcE)
        {
            var r = (b - a).Length;
            var centerDist = (p - a).Length;
            var ang = Math.Atan2(a.Y - p.Y, p.X - a.X) * 180.0 / Math.PI;
            while (ang < arcS) ang += 360;
            while (ang > arcS + 360) ang -= 360;
            if (ang <= arcE) return Math.Min(centerDist, Math.Abs(centerDist - r));
            var pStart = new Point(a.X + r * Math.Cos(arcS * Math.PI / 180.0), a.Y - r * Math.Sin(arcS * Math.PI / 180.0));
            var pEnd = new Point(a.X + r * Math.Cos(arcE * Math.PI / 180.0), a.Y - r * Math.Sin(arcE * Math.PI / 180.0));
            return Math.Min(centerDist, Math.Min((p - pStart).Length, (p - pEnd).Length));
        }
        if (kind is "circle" or "circularity" or "arc" or "circular-pitch")
            return Math.Min((p - a).Length, Math.Abs((p - a).Length - (b - a).Length));
        if (overlay.IsRectRoi || kind is "template" or "rectangle")
        {
            var rect = new Rect(a, b);
            if (rect.Contains(p)) return 0;
            return Math.Min(Math.Min(SegmentDistance(p, rect.TopLeft, rect.TopRight),
                SegmentDistance(p, rect.TopRight, rect.BottomRight)),
                Math.Min(SegmentDistance(p, rect.BottomRight, rect.BottomLeft),
                SegmentDistance(p, rect.BottomLeft, rect.TopLeft)));
        }
        if (kind == "point") return (p - a).Length;
        if (kind == "dimension" && Math.Abs(overlay.DimensionOffset) > 0.5 && (b - a).Length > 2)
        {
            var dv = b - a;
            dv.Normalize();
            var dn = new Vector(-dv.Y, dv.X);
            return SegmentDistance(p, a + dn * overlay.DimensionOffset, b + dn * overlay.DimensionOffset);
        }
        var fitDist = SegmentDistance(p, a, b);
        if (overlay.RoiX1.HasValue && overlay.RoiY1.HasValue && overlay.RoiX2.HasValue && overlay.RoiY2.HasValue)
            fitDist = Math.Min(fitDist, SegmentDistance(p, new Point(overlay.RoiX1.Value, overlay.RoiY1.Value), new Point(overlay.RoiX2.Value, overlay.RoiY2.Value)));
        return fitDist;
    }

    private static double SegmentDistance(Point p, Point a, Point b)
    {
        var segment = b - a;
        var lengthSquared = segment.LengthSquared;
        if (lengthSquared <= 1e-15) return (p - a).Length;
        var t = Math.Clamp(Vector.Multiply(p - a, segment) / lengthSquared, 0, 1);
        return (p - (a + segment * t)).Length;
    }
}
