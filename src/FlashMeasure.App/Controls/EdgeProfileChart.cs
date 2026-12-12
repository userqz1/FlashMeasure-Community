using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using FlashMeasure.Core;

namespace FlashMeasure.App.Controls;

/// <summary>Live instrument-style Edge Strength Profile chart along the pink scan arrow with interactive threshold line.</summary>
public sealed class EdgeProfileChart : FrameworkElement
{
    private EdgeProfileData? _profile;
    private double _liveThreshold;
    private bool _draggingThreshold;
    private double? _dragScaleMax;
    private Point? _hoverPos;

    private static readonly Brush BgBrush = Freeze(Color.FromArgb(236, 14, 18, 26));
    private static readonly Brush PlotBgBrush = Freeze(Color.FromRgb(10, 13, 18));
    private static readonly Brush GridBrush = Freeze(Color.FromArgb(65, 148, 163, 184));
    private static readonly Brush CenterLineBrush = Freeze(Color.FromArgb(140, 255, 79, 163));
    private static readonly Brush GrayCurveBrush = Freeze(Color.FromArgb(145, 56, 189, 248));
    private static readonly Brush StrengthStrokeBrush = Freeze(Color.FromRgb(255, 79, 163));
    private static readonly Brush StrengthFillBrush = Freeze(Color.FromArgb(60, 255, 79, 163));
    private static readonly Brush ThresholdBrush = Freeze(Color.FromRgb(255, 214, 0));
    private static readonly Brush SelectedPeakBrush = Freeze(Color.FromRgb(0, 230, 64));
    private static readonly Brush OtherPeakBrush = Freeze(Color.FromRgb(0, 212, 255));
    private static readonly Brush SuppressedPeakBrush = Freeze(Color.FromRgb(120, 134, 150));
    private static readonly Brush TextBrush = Freeze(Color.FromRgb(226, 232, 240));
    private static readonly Brush MutedTextBrush = Freeze(Color.FromRgb(148, 163, 184));
    private static readonly Typeface Face = new(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface BoldFace = new(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private static SolidColorBrush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public event Action<double>? ThresholdChanged;

    public EdgeProfileData? Profile
    {
        get => _profile;
        set
        {
            _profile = value;
            if (value is not null && !_draggingThreshold) _liveThreshold = value.Threshold;
            InvalidateVisual();
        }
    }

    public EdgeProfileChart()
    {
        MinWidth = 220;
        Height = 142;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        Cursor = Cursors.Arrow;
    }

    private Rect PlotRect() => new(32, 24, Math.Max(40, ActualWidth - 42), Math.Max(40, ActualHeight - 44));

    private double MaxStrength()
    {
        if (_draggingThreshold && _dragScaleMax is { } locked) return locked;
        if (_profile is null) return 60;
        var curveMax = _profile.Strengths.Length > 0 ? _profile.Strengths.Max() : 0;
        var peakMax = _profile.Peaks.Count > 0 ? _profile.Peaks.Max(p => p.Strength) : 0;
        return Math.Max(40.0, Math.Max(Math.Max(curveMax, peakMax) * 1.18, _liveThreshold * 1.35));
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth > 0 ? ActualWidth : Width;
        var h = ActualHeight > 0 ? ActualHeight : Height;
        var outer = new Rect(0, 0, w, h);
        dc.DrawRoundedRectangle(BgBrush, new Pen(StrengthStrokeBrush, 1.0), outer, 6, 6);

        var plot = PlotRect();
        dc.DrawRectangle(PlotBgBrush, new Pen(GridBrush, 1.0), plot);

        var dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText MakeText(string s, Typeface face, double size, Brush brush) =>
            new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush, dip);

        if (_profile is null || _profile.Offsets.Length < 2)
        {
            var emptyFt = MakeText(UiStrings.L("选中直线 / 圆 / 圆弧后显示边缘强度曲线", "Select a line, circle, or arc to view edge profile"), Face, 10.5, MutedTextBrush);
            dc.DrawText(emptyFt, new Point(plot.X + 12, plot.Y + plot.Height * 0.42));
            return;
        }

        var polLabel = _profile.Polarity switch
        {
            "positive" => UiStrings.L("暗→明", "D→L"),
            "negative" => UiStrings.L("明→暗", "L→D"),
            _ => UiStrings.L("任意极性", "Any")
        };
        var selLabel = _profile.MeasureSelect switch
        {
            "nearest" => UiStrings.L("中心附近", "Nearest"),
            "first" => UiStrings.L("首边缘", "First"),
            "last" => UiStrings.L("末边缘", "Last"),
            "strongest" => UiStrings.L("最强边缘", "Strongest"),
            _ => UiStrings.L("全部", "All")
        };
        var hitCount = _profile.Peaks.Count(p => p.Strength >= _liveThreshold);
        var hdr = MakeText($"{UiStrings.L("边缘强度图", "Edge Profile")} · {polLabel} · {selLabel} ({UiStrings.L("命中", "Hits")} {hitCount})", BoldFace, 10.0, TextBrush);
        dc.DrawText(hdr, new Point(10, 5));

        var thrFt = MakeText($"{UiStrings.L("阈值", "Thr")} {_liveThreshold:0.#}", BoldFace, 10.5, ThresholdBrush);
        dc.DrawText(thrFt, new Point(w - thrFt.Width - 26, 5));

        var sw = Math.Max(1.0, _profile.SearchWidth);
        var maxS = MaxStrength();

        double XOf(double off) => plot.X + (off + sw) / (2 * sw) * plot.Width;
        double YOfStrength(double s) => plot.Bottom - Math.Clamp(s / maxS, 0, 1) * plot.Height;
        double YOfGray(double g) => plot.Bottom - Math.Clamp(g / 255.0, 0, 1) * plot.Height;

        // Horizontal grid ticks + center vertical line (0 px)
        var gridPen = new Pen(GridBrush, 0.7) { DashStyle = DashStyles.Dot };
        dc.DrawLine(gridPen, new Point(plot.Left, plot.Top + plot.Height * 0.5), new Point(plot.Right, plot.Top + plot.Height * 0.5));
        var centerPen = new Pen(CenterLineBrush, 1.0) { DashStyle = DashStyles.Dash };
        var cx = XOf(0);
        dc.DrawLine(centerPen, new Point(cx, plot.Top), new Point(cx, plot.Bottom));

        // Grayscale profile (subtle cyan dashed line)
        var grayGeo = new StreamGeometry();
        using (var ctx = grayGeo.Open())
        {
            for (var i = 0; i < _profile.Offsets.Length; i++)
            {
                var pt = new Point(XOf(_profile.Offsets[i]), YOfGray(_profile.Grays[i]));
                if (i == 0) ctx.BeginFigure(pt, false, false);
                else ctx.LineTo(pt, true, false);
            }
        }
        grayGeo.Freeze();
        dc.DrawGeometry(null, new Pen(GrayCurveBrush, 1.0) { DashStyle = DashStyles.Dash }, grayGeo);

        // Edge gradient strength area + bright pink stroke
        var fillGeo = new StreamGeometry();
        var strokeGeo = new StreamGeometry();
        using (var fCtx = fillGeo.Open())
        using (var sCtx = strokeGeo.Open())
        {
            fCtx.BeginFigure(new Point(XOf(_profile.Offsets[0]), plot.Bottom), true, true);
            for (var i = 0; i < _profile.Offsets.Length; i++)
            {
                var pt = new Point(XOf(_profile.Offsets[i]), YOfStrength(_profile.Strengths[i]));
                fCtx.LineTo(pt, false, false);
                if (i == 0) sCtx.BeginFigure(pt, false, false);
                else sCtx.LineTo(pt, true, false);
            }
            fCtx.LineTo(new Point(XOf(_profile.Offsets[^1]), plot.Bottom), false, false);
        }
        fillGeo.Freeze();
        strokeGeo.Freeze();
        dc.DrawGeometry(StrengthFillBrush, null, fillGeo);
        dc.DrawGeometry(null, new Pen(StrengthStrokeBrush, 1.6), strokeGeo);

        // Draggable yellow threshold horizontal line
        var thrY = YOfStrength(_liveThreshold);
        var thrPen = new Pen(ThresholdBrush, _draggingThreshold ? 2.0 : 1.3) { DashStyle = DashStyles.Dash };
        dc.DrawLine(thrPen, new Point(plot.Left, thrY), new Point(plot.Right, thrY));
        dc.DrawEllipse(ThresholdBrush, null, new Point(plot.Left + 3, thrY), 3, 3);
        dc.DrawEllipse(ThresholdBrush, null, new Point(plot.Right - 3, thrY), 3, 3);

        // Native MeasurePos detected peaks
        foreach (var pk in _profile.Peaks)
        {
            var px = Math.Clamp(XOf(pk.OffsetPx), plot.Left + 2, plot.Right - 2);
            var py = Math.Clamp(YOfStrength(pk.Strength), plot.Top + 2, plot.Bottom - 2);
            if (pk.IsSelected)
            {
                dc.DrawEllipse(null, new Pen(SelectedPeakBrush, 1.6), new Point(px, py), 5.5, 5.5);
                dc.DrawEllipse(SelectedPeakBrush, null, new Point(px, py), 2.8, 2.8);
            }
            else if (pk.Strength >= _liveThreshold)
            {
                dc.DrawEllipse(OtherPeakBrush, null, new Point(px, py), 2.8, 2.8);
            }
            else
            {
                dc.DrawEllipse(SuppressedPeakBrush, null, new Point(px, py), 2.2, 2.2);
            }
        }

        // Axis labels (-SW, 0 center, +SW scan ->)
        DrawSmallText(dc, maxS.ToString("0", CultureInfo.InvariantCulture), 4, plot.Top - 2, MutedTextBrush, dip);
        DrawSmallText(dc, "0", 16, plot.Bottom - 10, MutedTextBrush, dip);
        DrawSmallText(dc, $"-{sw:0.#}", plot.Left, plot.Bottom + 3, MutedTextBrush, dip);
        DrawSmallText(dc, UiStrings.L("0 中心线", "0 Center"), cx - 18, plot.Bottom + 3, StrengthStrokeBrush, dip);
        var rightLabel = $"+{sw:0.#} {UiStrings.L("扫描→", "Scan→")}";
        var rFt = MakeText(rightLabel, Face, 9.5, StrengthStrokeBrush);
        dc.DrawText(rFt, new Point(plot.Right - rFt.Width, plot.Bottom + 3));

        // Interactive hover crosshair readout (when not dragging threshold)
        if (!_draggingThreshold && _hoverPos is { } hp && plot.Contains(hp))
        {
            var ratioX = Math.Clamp((hp.X - plot.Left) / Math.Max(1, plot.Width), 0, 1);
            var sampleIdx = Math.Clamp((int)Math.Round(ratioX * (_profile.Offsets.Length - 1)), 0, _profile.Offsets.Length - 1);
            var offVal = _profile.Offsets[sampleIdx];
            var grayVal = _profile.Grays[sampleIdx];
            var strVal = _profile.Strengths[sampleIdx];
            var hx = XOf(offVal);
            dc.DrawLine(new Pen(MutedTextBrush, 0.8) { DashStyle = DashStyles.Dot }, new Point(hx, plot.Top), new Point(hx, plot.Bottom));
            dc.DrawEllipse(StrengthStrokeBrush, new Pen(TextBrush, 1), new Point(hx, YOfStrength(strVal)), 3, 3);
            var tip = $"{offVal:+0.0;-0.0;0.0}px  {UiStrings.L("强", "G")}:{strVal:0.#}  {UiStrings.L("灰", "L")}:{grayVal:0}";
            var tipFt = MakeText(tip, Face, 9.5, TextBrush);
            var tipW = tipFt.Width + 8;
            var tipMaxX = Math.Max(plot.Left + 2, plot.Right - tipW - 2);
            var tipX = Math.Clamp(hx + 6, plot.Left + 2, tipMaxX);
            var tipRect = new Rect(tipX, plot.Top + 3, tipW, 15);
            dc.DrawRoundedRectangle(BgBrush, new Pen(GridBrush, 0.8), tipRect, 2, 2);
            dc.DrawText(tipFt, new Point(tipRect.X + 4, tipRect.Y + 1));
        }
    }

    private static void DrawSmallText(DrawingContext dc, string text, double x, double y, Brush brush, double dip)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, 9.5, brush, dip);
        dc.DrawText(ft, new Point(x, y));
    }

    private double ThresholdFromY(double y)
    {
        var plot = PlotRect();
        var ratio = Math.Clamp((plot.Bottom - y) / Math.Max(1, plot.Height), 0.02, 0.96);
        return Math.Clamp(Math.Round(ratio * MaxStrength(), 1), 1.0, 200.0);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_profile is null) return;
        var p = e.GetPosition(this);
        var plot = PlotRect();
        if (plot.Contains(p))
        {
            _dragScaleMax = MaxStrength();
            _draggingThreshold = true;
            _liveThreshold = ThresholdFromY(p.Y);
            CaptureMouse();
            Cursor = Cursors.SizeNS;
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_draggingThreshold)
        {
            _draggingThreshold = false;
            _dragScaleMax = null;
            Cursor = Cursors.Arrow;
            InvalidateVisual();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_profile is null) return;
        var p = e.GetPosition(this);
        _hoverPos = p;
        if (_draggingThreshold)
        {
            _liveThreshold = ThresholdFromY(p.Y);
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        var plot = PlotRect();
        var thrY = plot.Bottom - Math.Clamp(_liveThreshold / MaxStrength(), 0, 1) * plot.Height;
        Cursor = plot.Contains(p) && Math.Abs(p.Y - thrY) <= 8 ? Cursors.SizeNS : Cursors.Arrow;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hoverPos = null;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_draggingThreshold) return;
        _draggingThreshold = false;
        _dragScaleMax = null;
        ReleaseMouseCapture();
        Cursor = Cursors.Arrow;
        var committed = _liveThreshold;
        InvalidateVisual();
        ThresholdChanged?.Invoke(committed);
        e.Handled = true;
    }
}
