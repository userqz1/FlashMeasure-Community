using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.Core;

namespace FlashMeasure.App.Controls;

/// <summary>Precision Roundness Polar Plot with Gaussian UPR low-pass filter, LSC/MZC/MIC/MCC reference circle fitting, envelope rings, and peak/valley callouts.</summary>
public sealed class RoundnessPolarChart : FrameworkElement
{
    private const double GaussianAlpha = 0.46971863934982566; // sqrt(ln(2) / pi) for exact 50% cutoff transmission

    private ItemResult? _item;
    private double _magnification; // 0 = auto
    private int _cutoffUpr; // 0 = none, 15 / 50 / 150 UPR
    private string _referenceMethod = "LSC"; // LSC | MZC | MIC | MCC
    private List<(double Ang, double Deg, double Dev)> _samples = [];
    private double _nominalRadiusWorld = 1.0;

    public ItemResult? Item
    {
        get => _item;
        set { _item = value; ComputeStats(); InvalidateVisual(); }
    }

    public double Magnification
    {
        get => _magnification;
        set { _magnification = Math.Max(0, value); InvalidateVisual(); }
    }

    /// <summary>Gaussian low-pass filter cutoff in undulations per revolution (0 = unfiltered, 15, 50, 150 UPR).</summary>
    public int CutoffUpr
    {
        get => _cutoffUpr;
        set
        {
            var clamped = Math.Max(0, value);
            if (_cutoffUpr == clamped) return;
            _cutoffUpr = clamped;
            ComputeStats();
            InvalidateVisual();
        }
    }

    /// <summary>Reference circle evaluation method: LSC (最小二乘圆), MZC (最小区域圆), MIC (最大内切圆), MCC (最小外接圆).</summary>
    public string ReferenceMethod
    {
        get => _referenceMethod;
        set
        {
            var norm = NormalizeMethod(value);
            if (_referenceMethod == norm) return;
            _referenceMethod = norm;
            ComputeStats();
            InvalidateVisual();
        }
    }

    public double EffectiveMagnification { get; private set; } = 1;
    public double EvaluatedRoundness { get; private set; }
    public double MaxPositiveDeviation { get; private set; }
    public double MaxNegativeDeviation { get; private set; }
    public double MaxPositiveAngleDeg { get; private set; }
    public double MaxNegativeAngleDeg { get; private set; }
    public double PeakToValley { get; private set; }

    private static string NormalizeMethod(string? method) =>
        (method ?? "LSC").Trim().ToUpperInvariant() switch
        {
            "MZC" => "MZC",
            "MIC" => "MIC",
            "MCC" => "MCC",
            _ => "LSC"
        };

    private static string MethodDisplayName(string method) => method switch
    {
        "MZC" => "最小区域圆 (MZC)",
        "MIC" => "最大内切圆 (MIC)",
        "MCC" => "最小外接圆 (MCC)",
        _ => "最小二乘圆 (LSC)"
    };

    private static double Hypot(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);

    private void ComputeStats()
    {
        _samples = [];
        EvaluatedRoundness = MaxPositiveDeviation = MaxNegativeDeviation = MaxPositiveAngleDeg = MaxNegativeAngleDeg = PeakToValley = 0;
        _nominalRadiusWorld = 1.0;

        if (_item is null || _item.Geometry.Count == 0 || _item.EdgePoints.Count < 6) return;

        var rawCenter = _item.Geometry[0];
        var rawPts = _item.EdgePoints;
        var rawDists = new double[rawPts.Count];
        double rawSum = 0, rawMin = double.PositiveInfinity, rawMax = double.NegativeInfinity;
        for (var i = 0; i < rawPts.Count; i++)
        {
            var d = Hypot(rawPts[i].X - rawCenter.X, rawPts[i].Y - rawCenter.Y);
            rawDists[i] = d;
            rawSum += d;
            if (d < rawMin) rawMin = d;
            if (d > rawMax) rawMax = d;
        }
        var rawMeanR = rawSum / rawPts.Count;
        var rawPvPx = rawMax - rawMin;

        // World unit scale calibration from measured item
        var unitPerPx = 1.0;
        if (_item.Kind == MeasurementKind.Circularity && _item.Value is double circVal && circVal > 1e-9 && rawPvPx > 1e-9)
            unitPerPx = circVal / rawPvPx;
        else if (MeasurementCatalog.IsCircleKind(_item.Kind) && _item.Value is double dVal && dVal > 1e-9 && rawMeanR > 1e-9)
            unitPerPx = (_item.MeasurementMode == "radius" ? dVal : dVal * 0.5) / rawMeanR;
        else if (MeasurementCatalog.IsArcKind(_item.Kind) && _item.Value is double aVal && aVal > 1e-9 && rawMeanR > 1e-9)
            unitPerPx = aVal / rawMeanR;

        // Step 1: Fit baseline LSC center for uniform polar resampling & filter
        var (lscX, lscY, lscR) = FitLsc(rawPts, rawCenter.X, rawCenter.Y);

        // Step 2: Optional ISO 12181-2 Circular Gaussian Low-Pass UPR Filter
        List<(double X, double Y)> evalPts;
        if (_cutoffUpr > 0)
        {
            var bins = _cutoffUpr >= 100 ? 720 : 360;
            var resampledR = ResamplePolarUniform(rawPts, lscX, lscY, bins);
            var filteredR = ApplyCircularGaussianFilter(resampledR, _cutoffUpr);
            evalPts = new List<(double X, double Y)>(bins);
            for (var i = 0; i < bins; i++)
            {
                var ang = i * Math.Tau / bins;
                evalPts.Add((lscX + filteredR[i] * Math.Cos(ang), lscY - filteredR[i] * Math.Sin(ang)));
            }
        }
        else
        {
            evalPts = rawPts.Select(p => (p.X, p.Y)).ToList();
        }

        // Step 3: Evaluate Reference Circle Center & Radius (LSC / MZC / MIC / MCC)
        var (refX, refY, refR) = FitReferenceCircle(evalPts, _referenceMethod, lscX, lscY, lscR, Math.Max(0.25, rawPvPx));
        _nominalRadiusWorld = Math.Max(1e-3, refR * unitPerPx);

        // Step 4: Polar radial deviations sorted by azimuth
        _samples = evalPts
            .Select(p =>
            {
                var ang = Math.Atan2(refY - p.Y, p.X - refX);
                if (ang < 0) ang += Math.Tau;
                var dist = Hypot(p.X - refX, p.Y - refY);
                return (Ang: ang, Deg: ang * 180.0 / Math.PI, Dev: (dist - refR) * unitPerPx);
            })
            .OrderBy(s => s.Ang)
            .ToList();

        if (_samples.Count == 0) return;
        var maxPos = _samples.MaxBy(s => s.Dev);
        var minNeg = _samples.MinBy(s => s.Dev);
        MaxPositiveDeviation = maxPos.Dev;
        MaxNegativeDeviation = minNeg.Dev;
        MaxPositiveAngleDeg = maxPos.Deg;
        MaxNegativeAngleDeg = minNeg.Deg;
        PeakToValley = maxPos.Dev - minNeg.Dev;
        EvaluatedRoundness = PeakToValley;
    }

    private static double[] ResamplePolarUniform(IReadOnlyList<ImagePoint> pts, double cx, double cy, int bins)
    {
        var polar = pts
            .Select(p =>
            {
                var ang = Math.Atan2(cy - p.Y, p.X - cx);
                if (ang < 0) ang += Math.Tau;
                return (Ang: ang, R: Hypot(p.X - cx, p.Y - cy));
            })
            .OrderBy(p => p.Ang)
            .ToList();

        var m = polar.Count;
        var result = new double[bins];
        var j = 0;
        for (var i = 0; i < bins; i++)
        {
            var theta = i * Math.Tau / bins;
            while (j < m && polar[j].Ang < theta) j++;

            int i1 = j % m;
            int i0 = (i1 - 1 + m) % m;
            var a0 = polar[i0].Ang;
            var a1 = polar[i1].Ang;
            var span = a1 - a0;
            if (span <= 0) span += Math.Tau;
            var dt = theta - a0;
            if (dt < 0) dt += Math.Tau;
            var t = span > 1e-12 ? Math.Clamp(dt / span, 0.0, 1.0) : 0.0;
            result[i] = polar[i0].R + (polar[i1].R - polar[i0].R) * t;
        }
        return result;
    }

    /// <summary>ISO 12181-2 circular Gaussian low-pass convolution with 50% amplitude transmission at cutoffUpr.</summary>
    private static double[] ApplyCircularGaussianFilter(double[] radii, int cutoffUpr)
    {
        var m = radii.Length;
        var sigmaBins = m * GaussianAlpha / (Math.Sqrt(2.0 * Math.PI) * cutoffUpr);
        var halfSpan = Math.Clamp((int)Math.Ceiling(4.5 * sigmaBins), 1, m / 2);

        var weights = new double[halfSpan * 2 + 1];
        double wSum = 0;
        for (var k = -halfSpan; k <= halfSpan; k++)
        {
            var u = (double)k / m; // revolution fraction
            var arg = cutoffUpr * u / GaussianAlpha;
            var w = Math.Exp(-Math.PI * arg * arg);
            weights[k + halfSpan] = w;
            wSum += w;
        }
        for (var i = 0; i < weights.Length; i++) weights[i] /= wSum;

        var filtered = new double[m];
        for (var i = 0; i < m; i++)
        {
            double acc = 0;
            for (var k = -halfSpan; k <= halfSpan; k++)
            {
                var idx = (i + k + m) % m;
                acc += radii[idx] * weights[k + halfSpan];
            }
            filtered[i] = acc;
        }
        return filtered;
    }

    private static (double Cx, double Cy, double R) FitLsc(IReadOnlyList<ImagePoint> pts, double initX, double initY)
    {
        var list = new List<(double X, double Y)>(pts.Count);
        foreach (var p in pts) list.Add((p.X, p.Y));
        return FitLscTuples(list, initX, initY);
    }

    private static (double Cx, double Cy, double R) FitLscTuples(IReadOnlyList<(double X, double Y)> pts, double initX, double initY)
    {
        var n = pts.Count;
        var cx = initX;
        var cy = initY;

        // Algebraic Kåsa estimate centered on mean for conditioning
        double mx = 0, my = 0;
        for (var i = 0; i < n; i++) { mx += pts[i].X; my += pts[i].Y; }
        mx /= n; my /= n;

        double suu = 0, suv = 0, svv = 0, suuu = 0, svvv = 0, suvv = 0, svuu = 0;
        for (var i = 0; i < n; i++)
        {
            var u = pts[i].X - mx;
            var v = pts[i].Y - my;
            var u2 = u * u;
            var v2 = v * v;
            suu += u2; suv += u * v; svv += v2;
            suuu += u2 * u; svvv += v2 * v;
            suvv += u * v2; svuu += v * u2;
        }
        var det = suu * svv - suv * suv;
        if (Math.Abs(det) > 1e-9)
        {
            var rhs1 = 0.5 * (suuu + suvv);
            var rhs2 = 0.5 * (svvv + svuu);
            cx = mx + (rhs1 * svv - rhs2 * suv) / det;
            cy = my + (suu * rhs2 - suv * rhs1) / det;
        }

        // Geometric Gauss-Newton refinement for exact Euclidean LSC
        var rMean = 0.0;
        for (var iter = 0; iter < 6; iter++)
        {
            double a00 = 0, a01 = 0, a02 = 0, a11 = 0, a12 = 0;
            double b0 = 0, b1 = 0, b2 = 0;
            rMean = 0;
            for (var i = 0; i < n; i++)
                rMean += Hypot(pts[i].X - cx, pts[i].Y - cy);
            rMean /= n;

            for (var i = 0; i < n; i++)
            {
                var dx = pts[i].X - cx;
                var dy = pts[i].Y - cy;
                var ri = Hypot(dx, dy);
                if (ri < 1e-9) continue;
                var ux = -dx / ri;
                var uy = -dy / ri;
                var res = ri - rMean;
                a00 += ux * ux; a01 += ux * uy; a02 += ux;
                a11 += uy * uy; a12 += uy;
                b0 -= ux * res; b1 -= uy * res; b2 -= res;
            }
            if (!TrySolve3x3(a00, a01, a02, a01, a11, a12, a02, a12, n, b0, b1, b2, out var dcx, out var dcy, out _))
                break;
            cx += dcx;
            cy += dcy;
            if (Hypot(dcx, dcy) < 1e-7) break;
        }

        rMean = 0;
        for (var i = 0; i < n; i++) rMean += Hypot(pts[i].X - cx, pts[i].Y - cy);
        rMean /= n;
        return (cx, cy, rMean);
    }

    private static (double Cx, double Cy, double R) FitReferenceCircle(
        IReadOnlyList<(double X, double Y)> pts, string method, double lscX, double lscY, double lscR, double initSpan)
    {
        if (method == "LSC")
            return FitLscTuples(pts, lscX, lscY);

        var maxShift = Math.Max(2.0, lscR * 0.45);

        (double MinR, double MaxR) RadiiStats(double cx, double cy)
        {
            double mn = double.PositiveInfinity, mx = double.NegativeInfinity;
            for (var i = 0; i < pts.Count; i++)
            {
                var d = Hypot(pts[i].X - cx, pts[i].Y - cy);
                if (d < mn) mn = d;
                if (d > mx) mx = d;
            }
            return (mn, mx);
        }

        double Objective(double cx, double cy)
        {
            var shift = Hypot(cx - lscX, cy - lscY);
            if (shift > maxShift) return 1e18 + shift;
            var (mn, mx) = RadiiStats(cx, cy);
            return method switch
            {
                "MZC" => mx - mn,
                "MIC" => -mn,
                "MCC" => mx,
                _ => mx - mn
            };
        }

        var (optX, optY) = Optimize2D(lscX, lscY, Math.Max(0.25, initSpan * 0.5), Objective);
        var (minFinal, maxFinal) = RadiiStats(optX, optY);
        var refR = method switch
        {
            "MZC" => 0.5 * (minFinal + maxFinal),
            "MIC" => minFinal,
            "MCC" => maxFinal,
            _ => 0.5 * (minFinal + maxFinal)
        };
        return (optX, optY, refR);
    }

    private static (double X, double Y) Optimize2D(double x0, double y0, double step, Func<double, double, double> f)
    {
        // Phase 1: Nelder-Mead simplex search (handles minimax ridges smoothly)
        var vx = new[] { x0, x0 + step, x0 };
        var vy = new[] { y0, y0, y0 + step };
        var vf = new[] { f(vx[0], vy[0]), f(vx[1], vy[1]), f(vx[2], vy[2]) };

        for (var iter = 0; iter < 160; iter++)
        {
            // Sort 3 vertices ascending by vf
            for (var a = 0; a < 2; a++)
            {
                for (var b = a + 1; b < 3; b++)
                {
                    if (vf[b] < vf[a])
                    {
                        (vx[a], vx[b]) = (vx[b], vx[a]);
                        (vy[a], vy[b]) = (vy[b], vy[a]);
                        (vf[a], vf[b]) = (vf[b], vf[a]);
                    }
                }
            }

            var diam = Math.Max(Hypot(vx[1] - vx[0], vy[1] - vy[0]), Hypot(vx[2] - vx[0], vy[2] - vy[0]));
            if (diam < 1e-6) break;

            var cx = 0.5 * (vx[0] + vx[1]);
            var cy = 0.5 * (vy[0] + vy[1]);
            var rx = cx + (cx - vx[2]);
            var ry = cy + (cy - vy[2]);
            var rf = f(rx, ry);

            if (rf < vf[0])
            {
                var ex = cx + 2.0 * (rx - cx);
                var ey = cy + 2.0 * (ry - cy);
                var ef = f(ex, ey);
                if (ef < rf) { vx[2] = ex; vy[2] = ey; vf[2] = ef; }
                else { vx[2] = rx; vy[2] = ry; vf[2] = rf; }
            }
            else if (rf < vf[1])
            {
                vx[2] = rx; vy[2] = ry; vf[2] = rf;
            }
            else
            {
                var kx = rf < vf[2] ? cx + 0.5 * (rx - cx) : cx + 0.5 * (vx[2] - cx);
                var ky = rf < vf[2] ? cy + 0.5 * (ry - cy) : cy + 0.5 * (vy[2] - cy);
                var kf = f(kx, ky);
                if (kf < Math.Min(rf, vf[2]))
                {
                    vx[2] = kx; vy[2] = ky; vf[2] = kf;
                }
                else
                {
                    for (var i = 1; i < 3; i++)
                    {
                        vx[i] = vx[0] + 0.5 * (vx[i] - vx[0]);
                        vy[i] = vy[0] + 0.5 * (vy[i] - vy[0]);
                        vf[i] = f(vx[i], vy[i]);
                    }
                }
            }
        }

        // Phase 2: 8-direction compass polish for sharp minimax convergence
        var bx = vx[0]; var by = vy[0]; var bf = vf[0];
        var initVal = f(x0, y0);
        if (initVal < bf) { bx = x0; by = y0; bf = initVal; }

        ReadOnlySpan<double> dirsX = [1, -1, 0, 0, 0.70710678, -0.70710678, 0.70710678, -0.70710678];
        ReadOnlySpan<double> dirsY = [0, 0, 1, -1, 0.70710678, 0.70710678, -0.70710678, -0.70710678];
        var s = Math.Max(1e-3, step * 0.25);
        for (var k = 0; k < 28 && s > 1e-6; k++)
        {
            var improved = false;
            for (var d = 0; d < 8; d++)
            {
                var nx = bx + dirsX[d] * s;
                var ny = by + dirsY[d] * s;
                var nf = f(nx, ny);
                if (nf < bf) { bx = nx; by = ny; bf = nf; improved = true; }
            }
            if (!improved) s *= 0.5;
        }
        return (bx, by);
    }

    private static bool TrySolve3x3(
        double a00, double a01, double a02,
        double a10, double a11, double a12,
        double a20, double a21, double a22,
        double b0, double b1, double b2,
        out double x0, out double x1, out double x2)
    {
        x0 = x1 = x2 = 0;
        var det = a00 * (a11 * a22 - a12 * a21)
                - a01 * (a10 * a22 - a12 * a20)
                + a02 * (a10 * a21 - a11 * a20);
        if (Math.Abs(det) < 1e-12) return false;
        x0 = (b0 * (a11 * a22 - a12 * a21) - a01 * (b1 * a22 - a12 * b2) + a02 * (b1 * a21 - a11 * b2)) / det;
        x1 = (a00 * (b1 * a22 - a12 * b2) - b0 * (a10 * a22 - a12 * a20) + a02 * (a10 * b2 - b1 * a20)) / det;
        x2 = (a00 * (a11 * b2 - b1 * a21) - a01 * (a10 * b2 - b1 * a20) + b0 * (a10 * a21 - a11 * a20)) / det;
        return double.IsFinite(x0) && double.IsFinite(x1) && double.IsFinite(x2);
    }

    private static SolidColorBrush Hex(string h)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(h)!;
        b.Freeze();
        return b;
    }

    private static readonly Brush BgBrush = Hex("#0D1117");
    private static readonly Brush GridBrush = Hex("#243040");
    private static readonly Brush AxisTextBrush = Hex("#8B9CB0");
    private static readonly Brush MeanRingBrush = Hex("#38BDF8");
    private static readonly Brush TolRingBrush = Hex("#F59E0B");
    private static readonly Brush OkCurveBrush = Hex("#00E65B");
    private static readonly Brush NgCurveBrush = Hex("#FF3B3B");
    private static readonly Brush MaxDotBrush = Hex("#FF5252");
    private static readonly Brush MinDotBrush = Hex("#38BDF8");
    private static readonly Brush WhiteBrush = Hex("#E8EEF5");

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 40 || h < 40) return;

        dc.DrawRectangle(BgBrush, null, new Rect(0, 0, w, h));

        var cx = w * 0.5;
        var cy = h * 0.52;
        var plotR = Math.Max(30, Math.Min(w, h) * 0.37);

        // Draw polar angle spokes and concentric grid circles
        var gridPen = new Pen(GridBrush, 1.0);
        var dashGridPen = new Pen(GridBrush, 0.9) { DashStyle = DashStyles.Dash };
        for (var ring = 1; ring <= 4; ring++)
        {
            var r = plotR * ring / 4.0;
            dc.DrawEllipse(null, ring == 3 ? gridPen : dashGridPen, new Point(cx, cy), r, r);
        }
        for (var deg = 0; deg < 360; deg += 45)
        {
            var rad = deg * Math.PI / 180.0;
            var outer = new Point(cx + plotR * Math.Cos(rad), cy - plotR * Math.Sin(rad));
            dc.DrawLine(gridPen, new Point(cx, cy), outer);
            var lblPt = new Point(cx + (plotR + 16) * Math.Cos(rad), cy - (plotR + 16) * Math.Sin(rad));
            var ft = Format($"{deg}°", 10, AxisTextBrush);
            dc.DrawText(ft, new Point(lblPt.X - ft.Width / 2, lblPt.Y - ft.Height / 2));
        }

        if (_item is null || _samples.Count < 6)
        {
            var empty = Format("请选择已测出的圆或真圆度项目以查看极坐标图", 12, AxisTextBrush);
            dc.DrawText(empty, new Point(cx - empty.Width / 2, cy - empty.Height / 2));
            return;
        }

        var maxPos = _samples.MaxBy(s => s.Dev);
        var minNeg = _samples.MinBy(s => s.Dev);
        var maxAbsDev = Math.Max(1e-6, _samples.Max(s => Math.Abs(s.Dev)));
        var hasTol = _item.Kind == MeasurementKind.Circularity && _item.HasUpperLimit && _item.UpperLimit > 0;
        var halfTol = hasTol ? _item.UpperLimit * 0.5 : double.PositiveInfinity;
        var tolUpperDev = _referenceMethod == "MIC" ? _item.UpperLimit : _referenceMethod == "MCC" ? 0.0 : halfTol;
        var tolLowerDev = _referenceMethod == "MIC" ? 0.0 : _referenceMethod == "MCC" ? -_item.UpperLimit : -halfTol;

        var baseRing = _referenceMethod switch
        {
            "MIC" => plotR * 0.58,
            "MCC" => plotR * 0.78,
            _ => plotR * 0.68
        };
        var maxExcursionPx = _referenceMethod is "MIC" or "MCC" ? plotR * 0.36 : plotR * 0.28;

        double pxPerUnit;
        if (_magnification > 0)
        {
            pxPerUnit = (baseRing / _nominalRadiusWorld) * _magnification;
            EffectiveMagnification = _magnification;
        }
        else
        {
            var tolScale = _referenceMethod is "MIC" or "MCC" ? _item.UpperLimit : halfTol;
            var scaleRef = hasTol ? Math.Max(maxAbsDev, tolScale * 1.15) : maxAbsDev;
            pxPerUnit = maxExcursionPx / Math.Max(1e-6, scaleRef);
            EffectiveMagnification = Math.Max(1, Math.Round(pxPerUnit * _nominalRadiusWorld / baseRing));
        }

        // Reference circle (LSC / MZC / MIC / MCC)
        var meanPen = new Pen(MeanRingBrush, 1.15) { DashStyle = DashStyles.Dash };
        dc.DrawEllipse(null, meanPen, new Point(cx, cy), baseRing, baseRing);

        // Min/Max inscribed & circumscribed envelope circles
        var outerEnvR = Math.Clamp(baseRing + maxPos.Dev * pxPerUnit, 12, plotR * 0.99);
        var innerEnvR = Math.Clamp(baseRing + minNeg.Dev * pxPerUnit, 12, plotR * 0.99);
        var envPen = new Pen(Hex("#667DD3FC"), 0.95) { DashStyle = DashStyles.Dot };
        dc.DrawEllipse(null, envPen, new Point(cx, cy), outerEnvR, outerEnvR);
        dc.DrawEllipse(null, envPen, new Point(cx, cy), innerEnvR, innerEnvR);

        // Tolerance band rings (if Circularity with upper limit)
        if (hasTol)
        {
            var tolPen = new Pen(TolRingBrush, 1.2) { DashStyle = DashStyles.Dash };
            var tolOut = Math.Clamp(baseRing + tolUpperDev * pxPerUnit, 10, plotR * 0.99);
            var tolIn = Math.Clamp(baseRing + tolLowerDev * pxPerUnit, 10, plotR * 0.99);
            dc.DrawEllipse(null, tolPen, new Point(cx, cy), tolOut, tolOut);
            dc.DrawEllipse(null, tolPen, new Point(cx, cy), tolIn, tolIn);
        }

        // Magnified closed polar error curve (colored green inside tolerance, red outside)
        var screenPts = _samples.Select(s =>
        {
            var r = Math.Clamp(baseRing + s.Dev * pxPerUnit, 8, plotR * 0.99);
            var isOut = hasTol && (s.Dev > tolUpperDev + 1e-12 || s.Dev < tolLowerDev - 1e-12);
            return (Pt: new Point(cx + r * Math.Cos(s.Ang), cy - r * Math.Sin(s.Ang)), Out: isOut);
        }).ToList();

        var okPen = new Pen(OkCurveBrush, 2.0);
        var ngPen = new Pen(NgCurveBrush, 2.3);
        var isOpenArc = MeasurementCatalog.IsArcKind(_item.Kind);
        var segCount = isOpenArc ? Math.Max(0, screenPts.Count - 1) : screenPts.Count;
        for (var i = 0; i < segCount; i++)
        {
            var a = screenPts[i];
            var b = screenPts[(i + 1) % screenPts.Count];
            dc.DrawLine(a.Out || b.Out ? ngPen : okPen, a.Pt, b.Pt);
        }

        // Highlight Max Peak & Min Valley dots (clamped inside viewport so labels never clip)
        var maxIdx = _samples.FindIndex(s => s.Ang == maxPos.Ang && s.Dev == maxPos.Dev);
        var minIdx = _samples.FindIndex(s => s.Ang == minNeg.Ang && s.Dev == minNeg.Dev);
        if (maxIdx >= 0)
        {
            dc.DrawEllipse(MaxDotBrush, new Pen(WhiteBrush, 1.2), screenPts[maxIdx].Pt, 4.5, 4.5);
            var ftMax = Format($"MAX {maxPos.Dev:+0.####;-0.####;0} ({maxPos.Deg:0.#}°)", 10, MaxDotBrush);
            var lx = Math.Clamp(screenPts[maxIdx].Pt.X + 7, 10, Math.Max(10, w - ftMax.Width - 10));
            var ly = Math.Clamp(screenPts[maxIdx].Pt.Y - 16, 28, Math.Max(28, h - 38));
            dc.DrawText(ftMax, new Point(lx, ly));
        }
        if (minIdx >= 0)
        {
            dc.DrawEllipse(MinDotBrush, new Pen(WhiteBrush, 1.2), screenPts[minIdx].Pt, 4.5, 4.5);
            var ftMin = Format($"MIN {minNeg.Dev:+0.####;-0.####;0} ({minNeg.Deg:0.#}°)", 10, MinDotBrush);
            var lx = Math.Clamp(screenPts[minIdx].Pt.X + 7, 10, Math.Max(10, w - ftMin.Width - 10));
            var ly = Math.Clamp(screenPts[minIdx].Pt.Y + 4, 28, Math.Max(28, h - 38));
            dc.DrawText(ftMin, new Point(lx, ly));
        }

        // Top header summary inside chart
        var unit = _item.Unit;
        var filterTag = _cutoffUpr > 0 ? $"{UiStrings.L("高斯", "Gauss")} {_cutoffUpr} UPR" : UiStrings.L("无滤波", "Unfiltered");
        var title = Format($"{_item.Name}  ·  {UiStrings.L("评定圆度", "Roundness")} {EvaluatedRoundness:0.####} {unit}  ·  {_referenceMethod}  ·  {filterTag}  ·  {EffectiveMagnification:0}×", 11.2, WhiteBrush);
        dc.DrawText(title, new Point(12, 8));

        var legend = Format($"— {UiStrings.L("轮廓偏差", "Profile Dev")}   -- {MethodDisplayName(_referenceMethod)}   -- {UiStrings.L("公差带", "Tol Band")}   ● {UiStrings.L("MAX / MIN 极值", "MAX / MIN")}", 10, AxisTextBrush);
        dc.DrawText(legend, new Point(12, h - 20));
    }

    private FormattedText Format(string text, double size, Brush brush) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"),
            size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    public static byte[]? RenderToPng(ItemResult item, double magnification = 0, int width = 560, int height = 420) =>
        RenderToPng(item, magnification, width, height, 0, "LSC");

    public static byte[]? RenderToPng(ItemResult item, double magnification, int width, int height, int cutoffUpr, string referenceMethod)
    {
        if (item.Geometry.Count == 0 || item.EdgePoints.Count < 6) return null;
        var chart = new RoundnessPolarChart
        {
            CutoffUpr = cutoffUpr,
            ReferenceMethod = referenceMethod,
            Magnification = magnification,
            Item = item,
            Width = width,
            Height = height
        };
        chart.Measure(new Size(width, height));
        chart.Arrange(new Rect(0, 0, width, height));
        chart.UpdateLayout();
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(chart);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }
}
