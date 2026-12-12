using System;
using System.Windows;
using System.Windows.Media;

namespace FlashMeasure.App.Controls;

/// <summary>industrial optical metrology Page 6-13 tolerance indicator bar with optional warning threshold ticks and Warning-OK yellow dot.</summary>
public sealed class ToleranceBar : FrameworkElement
{
    public static readonly DependencyProperty HasLimitsProperty =
        DependencyProperty.Register(nameof(HasLimits), typeof(bool), typeof(ToleranceBar),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(ToleranceBar),
            new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty NominalProperty =
        DependencyProperty.Register(nameof(Nominal), typeof(double), typeof(ToleranceBar),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LowerLimitProperty =
        DependencyProperty.Register(nameof(LowerLimit), typeof(double), typeof(ToleranceBar),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UpperLimitProperty =
        DependencyProperty.Register(nameof(UpperLimit), typeof(double), typeof(ToleranceBar),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty WarningLowerLimitProperty =
        DependencyProperty.Register(nameof(WarningLowerLimit), typeof(double?), typeof(ToleranceBar),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty WarningUpperLimitProperty =
        DependencyProperty.Register(nameof(WarningUpperLimit), typeof(double?), typeof(ToleranceBar),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsWarningProperty =
        DependencyProperty.Register(nameof(IsWarning), typeof(bool), typeof(ToleranceBar),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty VerdictProperty =
        DependencyProperty.Register(nameof(Verdict), typeof(string), typeof(ToleranceBar),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public bool HasLimits { get => (bool)GetValue(HasLimitsProperty); set => SetValue(HasLimitsProperty, value); }
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Nominal { get => (double)GetValue(NominalProperty); set => SetValue(NominalProperty, value); }
    public double LowerLimit { get => (double)GetValue(LowerLimitProperty); set => SetValue(LowerLimitProperty, value); }
    public double UpperLimit { get => (double)GetValue(UpperLimitProperty); set => SetValue(UpperLimitProperty, value); }
    public double? WarningLowerLimit { get => (double?)GetValue(WarningLowerLimitProperty); set => SetValue(WarningLowerLimitProperty, value); }
    public double? WarningUpperLimit { get => (double?)GetValue(WarningUpperLimitProperty); set => SetValue(WarningUpperLimitProperty, value); }
    public bool IsWarning { get => (bool)GetValue(IsWarningProperty); set => SetValue(IsWarningProperty, value); }
    public string Verdict { get => (string)GetValue(VerdictProperty); set => SetValue(VerdictProperty, value); }

    private static readonly Brush OuterTrackBrush = Freeze("#2D323A");
    private static readonly Brush InnerBandBrush = Freeze("#69727F");
    private static readonly Brush TickBrush = Freeze("#14171B");
    private static readonly Brush LimitEdgeBrush = Freeze("#C0C7D1");
    private static readonly Brush OkDotBrush = Freeze("#00E65B");
    private static readonly Brush WarningOkDotBrush = Freeze("#FFD600");
    private static readonly Brush NgDotBrush = Freeze("#FF3B3B");
    private static readonly Brush FailDotBrush = Freeze("#F5A623");
    private static readonly Brush NeutralDotBrush = Freeze("#D8E0EA");

    private static SolidColorBrush Freeze(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 12 || h < 6 || !HasLimits || !double.IsFinite(LowerLimit) || !double.IsFinite(UpperLimit) || UpperLimit <= LowerLimit)
            return;

        var barH = Math.Min(6, Math.Max(4, h - 4));
        var barY = (h - barH) / 2;

        // Outer dark gray bar (outside tolerance)
        dc.DrawRectangle(OuterTrackBrush, null, new Rect(0, barY, w, barH));

        // Inner lighter gray tolerance band [0.20*w .. 0.80*w]
        var bandLeft = w * 0.20;
        var bandWidth = w * 0.60;
        var bandRight = bandLeft + bandWidth;
        dc.DrawRectangle(InnerBandBrush, null, new Rect(bandLeft, barY, bandWidth, barH));

        var limitPen = new Pen(LimitEdgeBrush, 1);
        dc.DrawLine(limitPen, new Point(bandLeft, barY - 1), new Point(bandLeft, barY + barH + 1));
        dc.DrawLine(limitPen, new Point(bandRight, barY - 1), new Point(bandRight, barY + barH + 1));

        var span = UpperLimit - LowerLimit;

        // Nominal tick
        if (double.IsFinite(Nominal))
        {
            var nomFrac = Math.Clamp((Nominal - LowerLimit) / span, 0, 1);
            var nomX = bandLeft + nomFrac * bandWidth;
            dc.DrawLine(new Pen(TickBrush, 1.5), new Point(nomX, barY), new Point(nomX, barY + barH));
        }

        // instrument layout spec: white dots for warning lower/upper thresholds
        if (WarningLowerLimit is double wlo && double.IsFinite(wlo))
        {
            var x = bandLeft + Math.Clamp((wlo - LowerLimit) / span, 0, 1) * bandWidth;
            dc.DrawEllipse(Brushes.White, new Pen(TickBrush, 0.7), new Point(x, h / 2), 2.0, 2.0);
        }
        if (WarningUpperLimit is double whi && double.IsFinite(whi))
        {
            var x = bandLeft + Math.Clamp((whi - LowerLimit) / span, 0, 1) * bandWidth;
            dc.DrawEllipse(Brushes.White, new Pen(TickBrush, 0.7), new Point(x, h / 2), 2.0, 2.0);
        }

        // Measured value dot (green=OK, yellow=Warning OK, red=NG)
        if (double.IsFinite(Value) && Verdict != "未测出")
        {
            var rel = (Value - LowerLimit) / span;
            double x;
            if (rel < 0) x = Math.Max(3, bandLeft + Math.Max(-1, rel) * (bandLeft - 3));
            else if (rel > 1) x = Math.Min(w - 3, bandRight + Math.Min(1, rel - 1) * (w - bandRight - 3));
            else x = bandLeft + rel * bandWidth;

            var dotBrush = Verdict == "OK" ? (IsWarning ? WarningOkDotBrush : OkDotBrush) : Verdict == "NG" ? NgDotBrush : Verdict == "未测出" ? FailDotBrush : NeutralDotBrush;
            dc.DrawEllipse(dotBrush, new Pen(TickBrush, 1), new Point(x, h / 2), 3.3, 3.3);
        }
    }
}
