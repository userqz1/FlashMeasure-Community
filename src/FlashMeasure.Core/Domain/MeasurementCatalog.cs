using System.Collections.ObjectModel;
namespace FlashMeasure.Core;
public static class MeasurementCatalog
{
    public static bool IsDirect(MeasurementKind k) => k is MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.Point or MeasurementKind.EdgeWidth or MeasurementKind.CenterLine or MeasurementKind.LinearPitch or MeasurementKind.CircularPitch or MeasurementKind.ExtremePoint or MeasurementKind.AreaPerimeter or MeasurementKind.Profile or MeasurementKind.PeakLine or MeasurementKind.PeakCircle or MeasurementKind.Thread or MeasurementKind.GaugeLine;
    public static bool IsRectDirect(MeasurementKind k) => k is MeasurementKind.ExtremePoint or MeasurementKind.AreaPerimeter or MeasurementKind.Profile or MeasurementKind.Thread;
    public static bool IsPitchKind(MeasurementKind k) => k is MeasurementKind.LinearPitch or MeasurementKind.CircularPitch;
    public static bool IsDerived(MeasurementKind k) => !IsDirect(k);
    public static bool IsGeometricTolerance(MeasurementKind k) => k is MeasurementKind.Straightness or MeasurementKind.Circularity or MeasurementKind.Parallelism or MeasurementKind.Perpendicularity or MeasurementKind.Position or MeasurementKind.Concentricity or MeasurementKind.Symmetry or MeasurementKind.Profile;
    public static bool IsPointKind(MeasurementKind k) => k is MeasurementKind.Point or MeasurementKind.Midpoint or MeasurementKind.Intersection or MeasurementKind.CircleCenter or MeasurementKind.ExtremePoint;
    public static bool IsLineKind(MeasurementKind k) => k is MeasurementKind.Line or MeasurementKind.ParallelLine or MeasurementKind.PerpendicularLine or MeasurementKind.CenterLine or MeasurementKind.TangentLine or MeasurementKind.CombineLine or MeasurementKind.Chamfer or MeasurementKind.ApproxLine or MeasurementKind.PointAngleLine or MeasurementKind.PeakLine or MeasurementKind.GaugeLine;
    public static bool IsCircleKind(MeasurementKind k) => k is MeasurementKind.Circle or MeasurementKind.TangentCircle or MeasurementKind.CombineCircle or MeasurementKind.ApproxCircle or MeasurementKind.MidCircle or MeasurementKind.PeakCircle;
    public static bool IsArcKind(MeasurementKind k) => k is MeasurementKind.Arc or MeasurementKind.CornerRadius;
    public static bool CanReferenceGeometry(MeasurementKind k) => k is MeasurementKind.Line or MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.Point || IsPointKind(k) || IsLineKind(k) || IsCircleKind(k) || IsArcKind(k);
    public static bool IsReferenceKind(MeasurementKind k) => (IsPointKind(k) || IsLineKind(k) || k == MeasurementKind.TangentCircle) && k != MeasurementKind.Chamfer;
    public static bool IsReferenceItem(MeasurementItem item) => IsReferenceKind(item.Kind) && !(item.Kind == MeasurementKind.Line && item.ManualMeasurement) && !(item.Kind == MeasurementKind.GaugeLine && item.ValueMode == "width");
    public static IEnumerable<(int WorkpieceIndex, string WorkpiecePrefix, ItemResult Item)> EnumerateAllItems(RunResult run)
    {
        if (run.Workpieces is { Count: > 1 })
        {
            foreach (var wp in run.Workpieces)
            {
                var prefix = $"#{wp.Index} ";
                foreach (var item in wp.Items)
                    yield return (wp.Index, prefix, item);
            }
            yield break;
        }
        foreach (var item in run.Items)
            yield return (0, "", item);
    }
    public static void ValidateMode(MeasurementItem item)
    {
        var allowed = item.Kind switch
        {
            MeasurementKind.Circle => new[] { "", "diameter", "radius", "maximum-inscribed", "minimum-circumscribed" },
            MeasurementKind.CombineCircle or MeasurementKind.ApproxCircle or MeasurementKind.MidCircle => new[] { "", "diameter", "radius" },
            MeasurementKind.PeakCircle => new[] { "", "maximum-inscribed", "minimum-circumscribed", "diameter", "radius" },
            MeasurementKind.PeakLine => new[] { "", "max", "min", "outer", "inner" },
            MeasurementKind.Thickness => new[] { "", "radial", "diameter-diff", "average", "minimum", "maximum" },
            MeasurementKind.CircleCross => new[] { "", "diameter", "x-span", "y-span", "angle-span" },
            MeasurementKind.Thread => new[] { "", "major", "minor", "pitch-diameter", "pitch", "flank-angle" },
            MeasurementKind.GaugeLine => new[] { "", "offset", "width" },
            MeasurementKind.Straightness or MeasurementKind.Circularity => new[] { "", "default", "fitted-reference", "minimum-zone" },
            MeasurementKind.Arc or MeasurementKind.CornerRadius => new[] { "", "radius" },
            MeasurementKind.Distance => new[] { "", "euclidean", "minimum", "maximum", "x", "y" },
            MeasurementKind.Angle => new[] { "", "acute", "obtuse" },
            MeasurementKind.TangentLine => new[] { "", "default", "external", "internal" },
            MeasurementKind.TangentCircle => new[] { "", "fixed-radius", "reference-radius" },
            MeasurementKind.EdgeWidth => new[] { "", "default", "average", "maximum", "minimum" },
            MeasurementKind.Position => new[] { "", "default", "diameter", "radial" },
            MeasurementKind.Symmetry => new[] { "", "default", "center-to-datum", "pair-to-datum" },
            MeasurementKind.ExtremePoint => new[] { "", "top", "bottom", "left", "right" },
            MeasurementKind.Chamfer => new[] { "", "c-size", "length", "angle" },
            MeasurementKind.Slot => new[] { "", "length", "width", "center-distance", "radius" },
            MeasurementKind.AreaPerimeter => new[] { "", "area", "perimeter" },
            MeasurementKind.Profile => new[] { "", "best-fit", "fixed" },
            _ => new[] { "", "default" }
        };
        if (!allowed.Contains(item.ValueMode)) throw new ArgumentException("此工具不支持所选测量方式。");
    }
    public static string KindLabel(MeasurementKind k) => k switch
    {
        MeasurementKind.Line => "直线要素 · 拟合跨度",
        MeasurementKind.Circle => "圆 · 直径/半径",
        MeasurementKind.Distance => "要素距离",
        MeasurementKind.Arc => "圆弧 · 半径",
        MeasurementKind.Point => "边缘点",
        MeasurementKind.Angle => "两直线夹角",
        MeasurementKind.Midpoint => "中点",
        MeasurementKind.Intersection => "两直线交点",
        MeasurementKind.ParallelLine => "平行辅助线",
        MeasurementKind.PerpendicularLine => "垂直辅助线",
        MeasurementKind.CircleCenter => "圆/圆弧中心",
        MeasurementKind.CoordinateX => "基准 X 坐标",
        MeasurementKind.CoordinateY => "基准 Y 坐标",
        MeasurementKind.EdgeWidth => "边缘宽度 · 平均/最大/最小",
        MeasurementKind.CenterLine => "边缘中心线",
        MeasurementKind.LinearPitch => "直线节距",
        MeasurementKind.CircularPitch => "圆周节距",
        MeasurementKind.TangentLine => "切线",
        MeasurementKind.TangentCircle => "相切圆",
        MeasurementKind.Straightness => "真直度（几何公差）",
        MeasurementKind.Circularity => "真圆度（几何公差）",
        MeasurementKind.Parallelism => "平行度（几何公差）",
        MeasurementKind.Perpendicularity => "直角度（几何公差）",
        MeasurementKind.Position => "点的位置度（几何公差）",
        MeasurementKind.Concentricity => "同心度（几何公差）",
        MeasurementKind.Symmetry => "对称度（几何公差）",
        MeasurementKind.Calculation => "运算公式",
        MeasurementKind.ExtremePoint => "最大/最小点（极值点）",
        MeasurementKind.CombineLine => "线的结合（多段合并直线）",
        MeasurementKind.CombineCircle => "圆的结合（多段合并圆）",
        MeasurementKind.CornerRadius => "角 R · 倒圆角半径",
        MeasurementKind.Chamfer => "C 面 · 倒角尺寸/角度",
        MeasurementKind.Slot => "槽孔 · 长/宽/端R/心距",
        MeasurementKind.AreaPerimeter => "面积 / 周长（闭合轮廓）",
        MeasurementKind.Profile => "轮廓度 · DXF 偏差比对",
        MeasurementKind.ApproxLine => "近似直线（多点拟合直线）",
        MeasurementKind.ApproxCircle => "近似圆（多点拟合圆）",
        MeasurementKind.MidCircle => "中间圆（双圆均值圆）",
        MeasurementKind.PointAngleLine => "点通过线（过点定角直线）",
        MeasurementKind.PeakLine => "峰值线（最外/最内包络线）",
        MeasurementKind.PeakCircle => "峰值圆（最大内切/最小外接圆）",
        MeasurementKind.Thickness => "粗细 / 内外径差",
        MeasurementKind.CircleCross => "圆径十字（定角跨距）",
        MeasurementKind.Thread => "螺丝 / 螺纹测量",
        MeasurementKind.GaugeLine => "测量仪线（虚拟规线）",
        _ => k.ToString()
    };
}
