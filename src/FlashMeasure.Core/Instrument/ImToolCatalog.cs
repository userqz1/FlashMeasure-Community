namespace FlashMeasure.Core.Instrument;

/// <summary>industrial optical metrology Chapter 4 right-side vertical tool tabs.</summary>
public enum ImToolCategory
{
    BasicMeasure,
    Auxiliary,
    Application,
    GeometricTolerance,
    Feature
}

/// <summary>Canonical instrument canvas visual glyph family (decoupled from raw QiVision operators).</summary>
public enum ImVisualGlyph
{
    Line,
    Circle,
    Arc,
    Point,
    Dimension,
    Angle,
    Circularity,
    Straightness,
    PitchLinear,
    PitchCircular,
    Profile,
    RectFeature
}

/// <summary>
/// Single-source-of-truth instrument tool specification linking category, manual reference, output modes,
/// edge-condition capability, and clean canvas glyph rendering for each <see cref="MeasurementKind"/>.
/// </summary>
public sealed record ImToolSpec(
    MeasurementKind Kind,
    ImToolCategory Category,
    string ManualSection,
    string ModeGroupLabel,
    IReadOnlyList<(string Label, string Mode)> OutputModes,
    ImVisualGlyph VisualGlyph,
    bool SupportsImEdgeCondition,
    bool SupportsPolarChart = false,
    bool SupportsMask = false,
    bool SuppressesSourceHelperOnSelect = false);

/// <summary>Registry of all 44 measurement / auxiliary / GD&amp;T / feature tools aligned to instrument workbench.</summary>
public static class ImToolCatalog
{
    private static readonly IReadOnlyList<(string Label, string Mode)> EmptyModes = [];

    private static readonly Dictionary<MeasurementKind, ImToolSpec> Specs = new()
    {
        // ---- 基本测量 (instrument layout spec) ----
        [MeasurementKind.Distance] = new(
            MeasurementKind.Distance, ImToolCategory.BasicMeasure, "4-24", "距离评定模式",
            [("中心 / 直接", "euclidean"), ("最小距(壁厚)", "minimum"), ("最大跨距", "maximum"), ("X 投影", "x"), ("Y 投影", "y")],
            ImVisualGlyph.Dimension, SupportsImEdgeCondition: false),

        [MeasurementKind.Circle] = new(
            MeasurementKind.Circle, ImToolCategory.BasicMeasure, "4-29", "圆输出方式",
            [("直径 ∅", "diameter"), ("半径 R", "radius"), ("最大内切圆", "maximum-inscribed"), ("最小外接圆", "minimum-circumscribed")],
            ImVisualGlyph.Circle, SupportsImEdgeCondition: true, SupportsPolarChart: true, SupportsMask: true),

        [MeasurementKind.Arc] = new(
            MeasurementKind.Arc, ImToolCategory.BasicMeasure, "4-30", "圆弧输出",
            [("半径 R", "radius")],
            ImVisualGlyph.Arc, SupportsImEdgeCondition: true, SupportsPolarChart: true, SupportsMask: true),

        [MeasurementKind.Angle] = new(
            MeasurementKind.Angle, ImToolCategory.BasicMeasure, "4-34", "角度范围",
            [("锐角 (≤90°)", "acute"), ("钝角 (≥90°)", "obtuse")],
            ImVisualGlyph.Angle, SupportsImEdgeCondition: false),

        [MeasurementKind.CoordinateX] = new(
            MeasurementKind.CoordinateX, ImToolCategory.BasicMeasure, "4-34", "", EmptyModes,
            ImVisualGlyph.Point, SupportsImEdgeCondition: false),

        [MeasurementKind.CoordinateY] = new(
            MeasurementKind.CoordinateY, ImToolCategory.BasicMeasure, "4-34", "", EmptyModes,
            ImVisualGlyph.Point, SupportsImEdgeCondition: false),

        [MeasurementKind.Calculation] = new(
            MeasurementKind.Calculation, ImToolCategory.BasicMeasure, "4-36", "", EmptyModes,
            ImVisualGlyph.Point, SupportsImEdgeCondition: false),

        // ---- 辅助工具 (instrument layout spec) ----
        [MeasurementKind.Midpoint] = new(
            MeasurementKind.Midpoint, ImToolCategory.Auxiliary, "4-42", "", EmptyModes,
            ImVisualGlyph.Point, SupportsImEdgeCondition: false),

        [MeasurementKind.Intersection] = new(
            MeasurementKind.Intersection, ImToolCategory.Auxiliary, "4-43", "", EmptyModes,
            ImVisualGlyph.Point, SupportsImEdgeCondition: false),

        [MeasurementKind.CombineLine] = new(
            MeasurementKind.CombineLine, ImToolCategory.Auxiliary, "4-44", "", EmptyModes,
            ImVisualGlyph.Line, SupportsImEdgeCondition: false),

        [MeasurementKind.CombineCircle] = new(
            MeasurementKind.CombineCircle, ImToolCategory.Auxiliary, "4-45", "圆输出项",
            [("直径 ∅", "diameter"), ("半径 R", "radius")],
            ImVisualGlyph.Circle, SupportsImEdgeCondition: false, SupportsPolarChart: true),

        [MeasurementKind.CenterLine] = new(
            MeasurementKind.CenterLine, ImToolCategory.Auxiliary, "4-46", "", EmptyModes,
            ImVisualGlyph.Line, SupportsImEdgeCondition: false, SupportsMask: true),

        [MeasurementKind.PerpendicularLine] = new(
            MeasurementKind.PerpendicularLine, ImToolCategory.Auxiliary, "4-47", "", EmptyModes,
            ImVisualGlyph.Line, SupportsImEdgeCondition: false),

        [MeasurementKind.ParallelLine] = new(
            MeasurementKind.ParallelLine, ImToolCategory.Auxiliary, "4-48", "", EmptyModes,
            ImVisualGlyph.Line, SupportsImEdgeCondition: false),

        [MeasurementKind.TangentLine] = new(
            MeasurementKind.TangentLine, ImToolCategory.Auxiliary, "4-49", "公切线类型",
            [("外公切线", "external"), ("内公切线", "internal")],
            ImVisualGlyph.Line, SupportsImEdgeCondition: false),

        [MeasurementKind.CircleCenter] = new(
            MeasurementKind.CircleCenter, ImToolCategory.Auxiliary, "4-50", "", EmptyModes,
            ImVisualGlyph.Point, SupportsImEdgeCondition: false),

        [MeasurementKind.TangentCircle] = new(
            MeasurementKind.TangentCircle, ImToolCategory.Auxiliary, "4-51", "半径模式",
            [("固定半径", "fixed-radius"), ("参考半径", "reference-radius")],
            ImVisualGlyph.Circle, SupportsImEdgeCondition: false),

        [MeasurementKind.MidCircle] = new(
            MeasurementKind.MidCircle, ImToolCategory.Auxiliary, "4-52", "圆输出项",
            [("直径 ∅", "diameter"), ("半径 R", "radius")],
            ImVisualGlyph.Circle, SupportsImEdgeCondition: false),

        [MeasurementKind.PointAngleLine] = new(
            MeasurementKind.PointAngleLine, ImToolCategory.Auxiliary, "4-53", "", EmptyModes,
            ImVisualGlyph.Line, SupportsImEdgeCondition: false),

        [MeasurementKind.ApproxLine] = new(
            MeasurementKind.ApproxLine, ImToolCategory.Auxiliary, "4-54", "", EmptyModes,
            ImVisualGlyph.Line, SupportsImEdgeCondition: false),

        [MeasurementKind.ApproxCircle] = new(
            MeasurementKind.ApproxCircle, ImToolCategory.Auxiliary, "4-55", "圆输出项",
            [("直径 ∅", "diameter"), ("半径 R", "radius")],
            ImVisualGlyph.Circle, SupportsImEdgeCondition: false),

        // ---- 应用工具 (instrument layout spec) ----
        [MeasurementKind.LinearPitch] = new(
            MeasurementKind.LinearPitch, ImToolCategory.Application, "4-58", "", EmptyModes,
            ImVisualGlyph.PitchLinear, SupportsImEdgeCondition: false),

        [MeasurementKind.CircularPitch] = new(
            MeasurementKind.CircularPitch, ImToolCategory.Application, "4-64", "", EmptyModes,
            ImVisualGlyph.PitchCircular, SupportsImEdgeCondition: false),

        [MeasurementKind.EdgeWidth] = new(
            MeasurementKind.EdgeWidth, ImToolCategory.Application, "4-70", "宽度评定",
            [("平均宽度", "average"), ("最大宽度", "maximum"), ("最小宽度", "minimum")],
            ImVisualGlyph.Line, SupportsImEdgeCondition: false, SupportsMask: true),

        [MeasurementKind.Thickness] = new(
            MeasurementKind.Thickness, ImToolCategory.Application, "4-74", "粗细 / 径差输出",
            [("径向厚度", "radial"), ("直径差", "diameter-diff"), ("平均", "average"), ("最小", "minimum"), ("最大", "maximum")],
            ImVisualGlyph.Dimension, SupportsImEdgeCondition: false),

        [MeasurementKind.CornerRadius] = new(
            MeasurementKind.CornerRadius, ImToolCategory.Application, "4-81", "角 R 输出",
            [("半径 R", "radius")],
            ImVisualGlyph.Arc, SupportsImEdgeCondition: false, SupportsMask: false),

        [MeasurementKind.Chamfer] = new(
            MeasurementKind.Chamfer, ImToolCategory.Application, "4-82", "C 面输出项",
            [("C 值", "c-size"), ("斜边长", "length"), ("倒角角度", "angle")],
            ImVisualGlyph.Line, SupportsImEdgeCondition: false, SupportsMask: false),

        [MeasurementKind.Slot] = new(
            MeasurementKind.Slot, ImToolCategory.Application, "4-83", "槽孔输出项",
            [("总长 L", "length"), ("槽宽 W", "width"), ("圆心距", "center-distance"), ("端圆角 R", "radius")],
            ImVisualGlyph.RectFeature, SupportsImEdgeCondition: false, SupportsMask: false),

        [MeasurementKind.AreaPerimeter] = new(
            MeasurementKind.AreaPerimeter, ImToolCategory.Application, "4-90", "输出项",
            [("闭合面积", "area"), ("闭合周长", "perimeter")],
            ImVisualGlyph.RectFeature, SupportsImEdgeCondition: false, SupportsMask: true),

        [MeasurementKind.CircleCross] = new(
            MeasurementKind.CircleCross, ImToolCategory.Application, "4-94", "圆径十字输出",
            [("直径 ∅", "diameter"), ("X 跨距", "x-span"), ("Y 跨距", "y-span"), ("定角跨距", "angle-span")],
            ImVisualGlyph.Line, SupportsImEdgeCondition: false),

        [MeasurementKind.Thread] = new(
            MeasurementKind.Thread, ImToolCategory.Application, "4-98", "螺纹输出项",
            [("大径", "major"), ("小径", "minor"), ("中径", "pitch-diameter"), ("螺距", "pitch"), ("牙型角", "flank-angle")],
            ImVisualGlyph.RectFeature, SupportsImEdgeCondition: false, SupportsMask: true),

        // ---- 几何公差 (instrument layout spec) ----
        [MeasurementKind.Straightness] = new(
            MeasurementKind.Straightness, ImToolCategory.GeometricTolerance, "4-110", "评定算法",
            [("最小区域 (MZ)", "minimum-zone"), ("拟合参考", "fitted-reference")],
            ImVisualGlyph.Straightness, SupportsImEdgeCondition: false, SuppressesSourceHelperOnSelect: true),

        [MeasurementKind.Circularity] = new(
            MeasurementKind.Circularity, ImToolCategory.GeometricTolerance, "4-111", "评定算法",
            [("最小区域 (MZ)", "minimum-zone"), ("拟合参考", "fitted-reference")],
            ImVisualGlyph.Circularity, SupportsImEdgeCondition: false, SupportsPolarChart: true, SuppressesSourceHelperOnSelect: true),

        [MeasurementKind.Profile] = new(
            MeasurementKind.Profile, ImToolCategory.GeometricTolerance, "4-112", "DXF 比对方式",
            [("Best-Fit 拟合", "best-fit"), ("固定坐标", "fixed")],
            ImVisualGlyph.Profile, SupportsImEdgeCondition: false, SupportsMask: true),

        [MeasurementKind.Parallelism] = new(
            MeasurementKind.Parallelism, ImToolCategory.GeometricTolerance, "4-114", "", EmptyModes,
            ImVisualGlyph.Straightness, SupportsImEdgeCondition: false, SuppressesSourceHelperOnSelect: true),

        [MeasurementKind.Perpendicularity] = new(
            MeasurementKind.Perpendicularity, ImToolCategory.GeometricTolerance, "4-115", "", EmptyModes,
            ImVisualGlyph.Straightness, SupportsImEdgeCondition: false, SuppressesSourceHelperOnSelect: true),

        [MeasurementKind.Position] = new(
            MeasurementKind.Position, ImToolCategory.GeometricTolerance, "4-117", "位置度模式",
            [("∅ 2×径向", "diameter"), ("径向偏移", "radial")],
            ImVisualGlyph.Point, SupportsImEdgeCondition: false),

        [MeasurementKind.Concentricity] = new(
            MeasurementKind.Concentricity, ImToolCategory.GeometricTolerance, "4-119", "", EmptyModes,
            ImVisualGlyph.Line, SupportsImEdgeCondition: false),

        [MeasurementKind.Symmetry] = new(
            MeasurementKind.Symmetry, ImToolCategory.GeometricTolerance, "4-120", "对称方式",
            [("要素对基准", "center-to-datum"), ("双要素中点", "pair-to-datum")],
            ImVisualGlyph.Line, SupportsImEdgeCondition: false),

        // ---- 要素工具 (instrument layout spec) ----
        [MeasurementKind.Point] = new(
            MeasurementKind.Point, ImToolCategory.Feature, "4-124", "", EmptyModes,
            ImVisualGlyph.Point, SupportsImEdgeCondition: true),

        [MeasurementKind.ExtremePoint] = new(
            MeasurementKind.ExtremePoint, ImToolCategory.Feature, "4-126", "极值方向",
            [("最上点", "top"), ("最下点", "bottom"), ("最左点", "left"), ("最右点", "right")],
            ImVisualGlyph.Point, SupportsImEdgeCondition: false, SupportsMask: true),

        [MeasurementKind.Line] = new(
            MeasurementKind.Line, ImToolCategory.Feature, "4-128", "", EmptyModes,
            ImVisualGlyph.Line, SupportsImEdgeCondition: true, SupportsMask: true),

        [MeasurementKind.PeakLine] = new(
            MeasurementKind.PeakLine, ImToolCategory.Feature, "4-132", "峰值方向",
            [("最外侧峰", "max"), ("最内侧谷", "min")],
            ImVisualGlyph.Line, SupportsImEdgeCondition: false, SupportsMask: true),

        [MeasurementKind.GaugeLine] = new(
            MeasurementKind.GaugeLine, ImToolCategory.Feature, "4-134", "测量仪线模式",
            [("偏置规线", "offset"), ("跨边宽度", "width")],
            ImVisualGlyph.Line, SupportsImEdgeCondition: false, SupportsMask: true),

        [MeasurementKind.PeakCircle] = new(
            MeasurementKind.PeakCircle, ImToolCategory.Feature, "4-138", "峰值圆输出",
            [("最大内切圆", "maximum-inscribed"), ("最小外接圆", "minimum-circumscribed"), ("直径 ∅", "diameter"), ("半径 R", "radius")],
            ImVisualGlyph.Circle, SupportsImEdgeCondition: false, SupportsPolarChart: true, SupportsMask: true),
    };

    public static ImToolSpec Get(MeasurementKind kind) =>
        Specs.TryGetValue(kind, out var spec)
            ? spec
            : new(kind, ImToolCategory.Feature, "", "", EmptyModes, ImVisualGlyph.Line, false);

    public static IReadOnlyCollection<ImToolSpec> All => Specs.Values;

    /// <summary>Returns the concise instrument sub-mode picker metadata for the selected item's right-side card.</summary>
    public static (string Label, IReadOnlyList<(string Text, string Mode)> Modes)? GetQuickOutputModes(MeasurementItem item)
    {
        if (item.Kind == MeasurementKind.Circle && item.ManualMeasurement)
            return ("圆输出项", [("直径 ∅", "diameter"), ("半径 R", "radius")]);
        var spec = Get(item.Kind);
        if (spec.OutputModes.Count <= 1) return null;
        // Distance and non-manual Circle have dedicated top cards in the inspector.
        if (item.Kind is MeasurementKind.Distance or MeasurementKind.Circle) return null;
        return (spec.ModeGroupLabel, spec.OutputModes);
    }
}
