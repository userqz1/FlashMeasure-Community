using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FlashMeasure.App.Controls;

/// <summary>All coordinates are original image pixels: X = column, Y = row.</summary>
public sealed record CanvasOverlay(
    string Id, string Kind, double X1, double Y1, double X2, double Y2,
    string Label, string Status, IReadOnlyList<Point>? Points = null, double? ArcStart = null, double? ArcEnd = null, IReadOnlyList<Point>? DisplayContour = null, IReadOnlyList<IReadOnlyList<Point>>? SampleSegments = null, IReadOnlyList<string>? SampleStatuses = null,
    IReadOnlyList<Point>? RejectedPoints = null, double SearchWidth = 0, double? LabelOffsetX = null, double? LabelOffsetY = null, string EdgeTransition = "all",
    double? RoiX1 = null, double? RoiY1 = null, double? RoiX2 = null, double? RoiY2 = null,
    bool IsRectRoi = false, IReadOnlyList<Rect>? MaskRects = null, IReadOnlyList<Point>? BurrPoints = null,
    IReadOnlyList<IReadOnlyList<Point>>? ExtensionLines = null, double DimensionOffset = 0,
    double? RoiArcStart = null, double? RoiArcEnd = null, bool CanEditRoi = false,
    IReadOnlyList<IReadOnlyList<Point>>? CaliperBoxes = null,
    bool IsHelperGeometry = false,
    IReadOnlyList<IReadOnlyList<Point>>? DisplayContours = null);

/// <summary>CAD wireframe entity in image pixel coordinates for DXF overlay display.</summary>
public sealed record CanvasCadShape(
    string Kind, double X1, double Y1, double X2, double Y2,
    IReadOnlyList<Point>? Polyline = null, double? ArcStart = null, double? ArcEnd = null, string? Label = null);

/// <summary>Matched template pose rendered on the workpiece photo strictly after matching succeeds.</summary>
public sealed record CanvasMatchedTemplate(
    int Index, double RefX, double RefY, double PoseX, double PoseY,
    double DeltaAngleDegrees, double Score, bool ShowBadge = false);

/// <summary>Image viewer and ROI editor. It contains no SDK or measurement logic.</summary>
public sealed partial class MeasurementCanvas : FrameworkElement
{
    private BitmapSource? _image;
    private int _virtualWidth;
    private int _virtualHeight;
    private List<CanvasOverlay> _overlays = new();
    private List<CanvasCadShape> _cadShapes = new();
    private bool _showCad = true;
    private string _drawingTool = "select";
    private string _selectedId = "";
    private HashSet<string> _secondaryHighlightIds = new(StringComparer.Ordinal);
    private string _guidedFirstId = "";
    private bool _guidedFlowActive;
    private string _hoverOverlayId = "";
    private bool _allowHandleEditing;
    private double _zoom = 1;
    private Vector _pan;
    private string _edgeDisplayMode = "all"; // all | fit-only | edges-only | hidden
    private bool _showCaliperBoxes;
    private bool _showLabels = true;
    private bool _magnifierEnabled;
    private bool _showGrid;
    private bool _showSaturatedPixels;
    private WriteableBitmap? _saturatedOverlayBitmap;
    private BitmapSource? _saturatedSourceRef;
    private bool _saturatedHasPixels;
    private byte[]? _saturatedPixelBuf;
    private byte[]? _saturatedMaskBuf;
    private long _lastSaturatedRebuildMs;
    private bool _showPositioningGuide;
    private BitmapSource? _positioningGuideImage;
    private FlashMeasure.Core.SmartEdgeMap? _smartEdges;
    private bool _smartSnapEnabled = true;
    private FlashMeasure.Core.SmartSnapLine? _hoverSnapLine;
    private FlashMeasure.Core.SmartSnapCircle? _hoverSnapCircle;
    private FlashMeasure.Core.SmartSnapEdgePoint? _hoverSnapEdgePoint;
    private FlashMeasure.Core.SmartTemplateRegion? _hoverSnapTemplate;
    private bool _hoverSnapIsArc;
    private List<FlashMeasure.Core.CanvasAnnotation> _annotations = new();
    private bool _drawing;
    private readonly List<Point> _clickPts = new(); // 2-click line / 3-click circle & arc
    private DateTime _lastMiddleDownUtc = DateTime.MinValue;
    private bool _panning;
    private bool _panMode;
    private bool _draggingMinimap;
    private bool _leftPanPending;
    private MouseButton _panButton = MouseButton.Middle;
    private Point _leftDownScreen;
    private string _leftPendingSelectId = "";
    private bool _suppressNextContextMenu;
    private string? _editingHandle; // "a" | "b" | "move" | "tl" | "tr" | "bl" | "br" | "sw+" | "sw-" | "sw-circle" | "c1" | "c2" | "c3" | "arc-p1" | "arc-p2" | "arc-p3" | "arc-start" | "arc-end"
    private CanvasOverlay? _editingOrigin;
    private double _editX1, _editY1, _editX2, _editY2;
    private double _editSearchWidth, _editArcStart, _editArcEnd, _editDimOffset;
    private Point _editP1, _editP2, _editP3;
    private Point _editGrabStart;
    private string? _draggingLabelId;
    private Point _draggingLabelStartMouse;
    private Vector _draggingLabelOriginOffset;
    private Vector _draggingLabelLiveOffset;
    private bool _draggingLabelMoved;
    private List<PlacedLabel> _lastPlacedLabels = [];
    internal IReadOnlyList<Rect> LastPlacedLabelBounds => _lastPlacedLabels.Select(p => p.Bounds).ToList();
    private Point _start;
    private Point _end;
    private Point _lastMouse;
    private Point? _pointer;
    private const double ViewPadding = 22;
    private static readonly Brush BackgroundBrush = Brush("#0B0D10");
    private static readonly Brush MutedBrush = Brush("#7A8696");
    private static readonly Brush RoiBrush = Brush("#3BB2FF");
    private static readonly Brush SelectedBrush = Brush("#29B6F6");
    private static readonly Brush HoverGlowBrush = Brush("#6638BDF8");
    private static readonly Brush SecondaryGlowBrush = Brush("#75FF2E93");
    private static readonly Brush GuidedGlowBrush = Brush("#77FF9800");
    private static readonly Brush CadBrush = Brush("#00E5FF");
    private static readonly Brush RefBrush = Brush("#00D4FF");
    private static readonly Brush WhiteBrush = Brush("#E8EEF5");
    private static readonly Brush AmberBrush = Brush("#FFB020");
    private static readonly Brush OutlierBrush = Brush("#FF3B3B");
    private static readonly Brush SnapHoverBrush = Brush("#FF9800");
    private static readonly Brush ScanArrowBrush = Brush("#FF2E93");
    private static readonly Brush ScanBandFillBrush = Brush("#26FF2E93");
    private static readonly Brush ScanBandFillSecondaryBrush = Brush("#16FF2E93");
    private static readonly Brush ScanContrastHaloBrush = Brush("#AA090D14");
    private static readonly Brush TemplateContourBrush = Brush("#22FF66");
    private static readonly Brush TemplateContourGlowBrush = Brush("#4822FF66");
    private static readonly Brush TemplateFillBrush = Brush("#1622FF66");
    private sealed record OverlayLabel(string Id, string Text, Point Preferred, Point Feature, Point FeatureImage, Brush Color, double? CustomOffsetX, double? CustomOffsetY, bool IsPoseBadge = false);
    private sealed record PlacedLabel(OverlayLabel Label, FormattedText Text, Rect Bounds, bool Moved);

    public MeasurementCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.Arrow;
        SizeChanged += (_, _) => InvalidateVisual();
    }

    public BitmapSource? ImageSource
    {
        get => _image;
        set
        {
            _image = value;
            _saturatedOverlayBitmap = null;
            _saturatedSourceRef = null;
            _smartEdges = null;
            _hoverSnapLine = null;
            _hoverSnapCircle = null;
            _hoverSnapEdgePoint = null;
            _hoverSnapTemplate = null;
            FitToView();
        }
    }

    public FlashMeasure.Core.SmartEdgeMap? SmartEdges
    {
        get => _smartEdges;
        set { _smartEdges = value; _hoverSnapLine = null; _hoverSnapCircle = null; _hoverSnapEdgePoint = null; _hoverSnapTemplate = null; InvalidateVisual(); }
    }

    public bool SmartSnapEnabled
    {
        get => _smartSnapEnabled;
        set
        {
            _smartSnapEnabled = value;
            if (!value) { _hoverSnapLine = null; _hoverSnapCircle = null; _hoverSnapEdgePoint = null; _hoverSnapTemplate = null; }
            InvalidateVisual();
        }
    }

    internal FlashMeasure.Core.SmartTemplateRegion? PreviewTemplateSnapForVerification(Point imgPt)
    {
        _drawingTool = "template";
        _smartSnapEnabled = true;
        _pointer = imgPt;
        _hoverSnapLine = null;
        _hoverSnapCircle = null;
        _hoverSnapTemplate = FlashMeasure.Core.MeasurementEngine.SnapTemplateRegion(_smartEdges, imgPt.X, imgPt.Y, 24);
        InvalidateVisual();
        return _hoverSnapTemplate;
    }

    public List<CanvasOverlay> Overlays
    {
        get => _overlays;
        set { _overlays = value ?? new(); InvalidateVisual(); }
    }

    public List<CanvasCadShape> CadShapes
    {
        get => _cadShapes;
        set { _cadShapes = value ?? new(); InvalidateVisual(); }
    }

    /// <summary>Configures a virtual pixel viewport so CAD (DXF) wireframes render & zoom cleanly even when no camera photo is loaded.</summary>
    public void SetVirtualCanvasSize(int width, int height)
    {
        _virtualWidth = Math.Max(0, width);
        _virtualHeight = Math.Max(0, height);
        if (!HasImage) FitToView();
        else InvalidateVisual();
    }

    public bool ShowCad
    {
        get => _showCad;
        set { _showCad = value; InvalidateVisual(); }
    }

    public bool AllowHandleEditing
    {
        get => _allowHandleEditing;
        set { _allowHandleEditing = value; if (!value) CancelInteraction(); InvalidateVisual(); }
    }

    public bool IsInteracting => _editingHandle is not null || _draggingLabelId is not null || _drawing || _clickPts.Count > 0 || _draggingMinimap;

    public bool PanMode
    {
        get => _panMode;
        set
        {
            _panMode = value;
            CancelInteraction();
            Cursor = _panMode ? Cursors.SizeAll : (_drawingTool == "select" ? Cursors.Arrow : Cursors.Cross);
            InvalidateVisual();
        }
    }

    public Point CurrentPanOffset => new(_pan.X, _pan.Y);

    public void PanBy(double dx, double dy)
    {
        if (!HasViewport) return;
        _pan += new Vector(dx, dy);
        InvalidateVisual();
    }

    public string DrawingTool
    {
        get => _drawingTool;
        set
        {
            _drawingTool = (value ?? "select").ToLowerInvariant();
            if (_drawingTool != "select") _panMode = false;
            CancelInteraction();
            Cursor = _panMode ? Cursors.SizeAll : (_drawingTool == "select" ? Cursors.Arrow : Cursors.Cross);
            InvalidateVisual();
        }
    }

    public string SelectedId
    {
        get => _selectedId;
        set { _selectedId = value ?? ""; InvalidateVisual(); }
    }

    public IReadOnlyCollection<string> SecondaryHighlightIds
    {
        get => _secondaryHighlightIds;
        set
        {
            _secondaryHighlightIds = value is null
                ? new HashSet<string>(StringComparer.Ordinal)
                : new HashSet<string>(value.Where(s => !string.IsNullOrEmpty(s)), StringComparer.Ordinal);
            InvalidateVisual();
        }
    }

    public string GuidedFirstId
    {
        get => _guidedFirstId;
        set { _guidedFirstId = value ?? ""; InvalidateVisual(); }
    }

    public bool GuidedFlowActive
    {
        get => _guidedFlowActive;
        set { _guidedFlowActive = value; InvalidateVisual(); }
    }

    /// <summary>Pipe-separated overlay kinds accepted during guided selection (e.g. "circle|point", "line", "any").</summary>
    public string GuidedAcceptKind { get; set; } = "";

    private IReadOnlyList<List<FlashMeasure.Core.ImagePoint>>? _templateModelContours;
    private List<CanvasMatchedTemplate> _matchedTemplates = new();
    private bool _showMatchedTemplateContours;

    /// <summary>Exact trained GenericShapeModel (.qgsm) contours in reference-image pixel coordinates for WYSIWYG template preview.</summary>
    public IReadOnlyList<List<FlashMeasure.Core.ImagePoint>>? TemplateModelContours
    {
        get => _templateModelContours;
        set { _templateModelContours = value; InvalidateVisual(); }
    }

    /// <summary>Matched workpiece template poses rendered on the photo only after localization succeeds.</summary>
    public List<CanvasMatchedTemplate> MatchedTemplates
    {
        get => _matchedTemplates;
        set { _matchedTemplates = value ?? new(); InvalidateVisual(); }
    }

    /// <summary>When false (instrument clean default), matched .qgsm green contours are hidden once measurement features exist so edges never double-shadow.</summary>
    public bool ShowMatchedTemplateContours
    {
        get => _showMatchedTemplateContours;
        set { _showMatchedTemplateContours = value; InvalidateVisual(); }
    }

    public Point? LastImagePointer => _pointer;

    public string EdgeDisplayMode
    {
        get => _edgeDisplayMode;
        set { _edgeDisplayMode = value ?? "all"; InvalidateVisual(); }
    }

    public bool ShowCaliperBoxes
    {
        get => _showCaliperBoxes;
        set { _showCaliperBoxes = value; InvalidateVisual(); }
    }

    public bool ShowLabels
    {
        get => _showLabels;
        set { _showLabels = value; InvalidateVisual(); }
    }

    public bool MagnifierEnabled
    {
        get => _magnifierEnabled;
        set { _magnifierEnabled = value; InvalidateVisual(); }
    }

    public bool ShowGrid
    {
        get => _showGrid;
        set { _showGrid = value; InvalidateVisual(); }
    }

    public bool ShowSaturatedPixels
    {
        get => _showSaturatedPixels;
        set { _showSaturatedPixels = value; InvalidateVisual(); }
    }

    public bool ShowPositioningGuide
    {
        get => _showPositioningGuide;
        set { _showPositioningGuide = value; InvalidateVisual(); }
    }

    public BitmapSource? PositioningGuideImage
    {
        get => _positioningGuideImage;
        set { _positioningGuideImage = value; InvalidateVisual(); }
    }

    public List<FlashMeasure.Core.CanvasAnnotation> Annotations
    {
        get => _annotations;
        set { _annotations = value ?? new(); InvalidateVisual(); }
    }

    /// <summary>Sets absolute zoom percent (e.g. 100 = 1:1 image pixels), or null for fit-to-view.</summary>
    public void SetZoomPercent(double? percent)
    {
        if (!HasViewport || percent is null) { FitToView(); return; }
        var fit = Math.Min(Math.Max(1, ActualWidth - 2 * ViewPadding) / ContentWidth,
                           Math.Max(1, ActualHeight - 2 * ViewPadding) / ContentHeight);
        if (fit <= 0) return;
        _zoom = Math.Clamp((percent.Value / 100.0) / fit, 0.1, 30);
        _pan = new Vector();
        InvalidateVisual();
        ZoomChanged?.Invoke(View().Scale * 100);
    }

    /// <summary>Zooms in or out around the viewport center by a multiplicative factor (e.g. 1.25 or 0.8).</summary>
    public void ZoomStep(double factor)
    {
        if (!HasViewport || factor <= 0) return;
        _zoom = Math.Clamp(_zoom * factor, 0.2, 30);
        InvalidateVisual();
        ZoomChanged?.Invoke(View().Scale * 100);
    }

    /// <summary>Samples 8-bit grayscale intensity (0-255) at integer image coordinates.</summary>
    public int? SampleGrayLevel(double imageX, double imageY)
    {
        if (!HasImage) return null;
        var ix = (int)Math.Floor(imageX);
        var iy = (int)Math.Floor(imageY);
        if (ix < 0 || iy < 0 || ix >= _image!.PixelWidth || iy >= _image.PixelHeight) return null;
        try
        {
            var bpp = (_image.Format.BitsPerPixel + 7) / 8;
            if (bpp <= 0 || bpp > 8) return null;
            var buf = new byte[bpp];
            _image.CopyPixels(new Int32Rect(ix, iy, 1, 1), buf, bpp, 0);
            return bpp >= 3 ? (int)Math.Round(0.114 * buf[0] + 0.587 * buf[1] + 0.299 * buf[2]) : buf[0];
        }
        catch { return null; }
    }

    public double CurrentZoomPercent => HasViewport ? View().Scale * 100 : 100;
    public bool IsZoomedIn => _zoom > 1.05;

    /// <summary>Kind, X1, Y1, X2, Y2, in image pixels. Circle: center and radius point.</summary>
    public event Action<string, double, double, double, double>? RegionDrawn;
    /// <summary>Fired when user clicks on a SmartSnap-highlighted subpixel edge line.</summary>
    public event Action<string, FlashMeasure.Core.SmartSnapLine>? SmartLineSnapped;
    /// <summary>Fired when user clicks on a SmartSnap-highlighted subpixel circle.</summary>
    public event Action<FlashMeasure.Core.SmartSnapCircle>? SmartCircleSnapped;
    /// <summary>Fired when user clicks on a SmartSnap-highlighted subpixel arc.</summary>
    public event Action<FlashMeasure.Core.SmartSnapCircle>? SmartArcSnapped;
    /// <summary>Fired when user finishes a 3-point Arc (cx, cy, radius, startDeg, endDeg).</summary>
    public event Action<double, double, double, double, double>? ArcDrawn3Pt;
    /// <summary>Fired when an existing ROI overlay is resized or translated by dragging its handles.</summary>
    public event Action<string, string, double, double, double, double>? RegionEdited;
    /// <summary>Fired when user drags the search-band width handle or pink search border on a selected ROI.</summary>
    public event Action<string, double>? SearchWidthEdited;
    /// <summary>Fired when user independently drags the inner or outer pink border of a circle/arc ring (id, newRadius, newSearchWidth).</summary>
    public event Action<string, double, double>? CircleRingEdited;
    /// <summary>Fired when user independently drags one pink side border of a line/band ROI (id, x1, y1, x2, y2, newSearchWidth).</summary>
    public event Action<string, double, double, double, double, double>? LineBoxEdited;
    /// <summary>Fired when user drags an arc start/end angle handle.</summary>
    public event Action<string, double, double>? ArcAnglesEdited;
    /// <summary>Fired when user reshapes an arc via any of its 3 on-curve control points (cx, cy, radius, startDeg, endDeg).</summary>
    public event Action<string, double, double, double, double, double>? ArcEdited3Pt;
    /// <summary>Fired when user drags a callout label to a custom offset (or double-clicks to reset with null, null).</summary>
    public event Action<string, double?, double?>? LabelMoved;
    /// <summary>Fired when user drags a dimension arrow perpendicularly to offset it with witness lines (null resets to 0).</summary>
    public event Action<string, double?>? DimensionOffsetEdited;
    public event Action<string>? OverlaySelected;
    /// <summary>Fired when user double-clicks a geometry/dimension overlay on the canvas in select mode.</summary>
    public event Action<string>? OverlayDoubleClicked;
    /// <summary>Fired on right-click during an active drawing tool (after stepping back multi-click points) to cancel the tool.</summary>
    public event Action? RightClickCancelRequested;
    /// <summary>Fired before the canvas context menu opens: passes image point and all overlapping overlays sorted nearest-first.</summary>
    public event Action<Point, IReadOnlyList<CanvasOverlay>>? ContextMenuPreparing;
    public event Action<double>? ZoomChanged;
    /// <summary>Live pointer image coordinate and 8-bit grayscale intensity probe (-1, -1, null when leaving image).</summary>
    public event Action<double, double, int?>? PointerProbed;

    public void FitToView()
    {
        _zoom = 1;
        _pan = new Vector();
        CancelInteraction();
        InvalidateVisual();
        if (HasViewport) ZoomChanged?.Invoke(View().Scale * 100);
    }

    // Useful after editing an item in the existing list.
    public void Refresh() => InvalidateVisual();

    public void InvalidateLiveFrame()
    {
        var now = Environment.TickCount64;
        if (now - _lastSaturatedRebuildMs >= 200)
        {
            _saturatedSourceRef = null;
        }
        InvalidateVisual();
    }

    private bool HasImage => _image is { PixelWidth: > 0, PixelHeight: > 0 };
    private bool HasVirtualCanvas => !HasImage && _virtualWidth > 0 && _virtualHeight > 0 && ((_showCad && _cadShapes.Count > 0) || _overlays.Count > 0);
    private bool HasViewport => HasImage || HasVirtualCanvas;
    private double ContentWidth => HasImage ? _image!.PixelWidth : Math.Max(1, _virtualWidth);
    private double ContentHeight => HasImage ? _image!.PixelHeight : Math.Max(1, _virtualHeight);

    private (double Scale, Point Origin) View()
    {
        if (!HasViewport) return (1, new Point());
        var cw = ContentWidth;
        var ch = ContentHeight;
        var fit = Math.Min(Math.Max(1, ActualWidth - 2 * ViewPadding) / cw,
                           Math.Max(1, ActualHeight - 2 * ViewPadding) / ch);
        var scale = fit * _zoom;
        return (scale, new Point((ActualWidth - cw * scale) / 2 + _pan.X,
                                (ActualHeight - ch * scale) / 2 + _pan.Y));
    }

    private Point ToScreen(Point image)
    {
        var (scale, origin) = View();
        return new Point(origin.X + image.X * scale, origin.Y + image.Y * scale);
    }

    private Point ToImage(Point screen, bool clamp = false)
    {
        var (scale, origin) = View();
        var x = (screen.X - origin.X) / scale;
        var y = (screen.Y - origin.Y) / scale;
        if (clamp && HasViewport)
        {
            x = Math.Clamp(x, 0, ContentWidth - 1);
            y = Math.Clamp(y, 0, ContentHeight - 1);
        }
        return new Point(x, y);
    }

    private bool WithinImage(Point p) => HasViewport && p.X >= 0 && p.Y >= 0 &&
        p.X < ContentWidth && p.Y < ContentHeight;

}
