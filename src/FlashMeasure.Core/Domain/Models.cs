using System.Text.Json.Serialization;

namespace FlashMeasure.Core;

public enum MeasurementKind
{
    Line, Circle, Distance, Arc, Point, Angle, Midpoint, Intersection,
    ParallelLine, PerpendicularLine, CircleCenter, CoordinateX, CoordinateY,
    EdgeWidth, CenterLine, LinearPitch, CircularPitch, TangentLine, TangentCircle,
    Straightness, Circularity, Parallelism, Perpendicularity,
    Position, Concentricity, Symmetry, Calculation,
    ExtremePoint, CombineLine, CombineCircle, CornerRadius, Chamfer, Slot, AreaPerimeter, Profile,
    ApproxLine, ApproxCircle, MidCircle, PointAngleLine, PeakLine, PeakCircle, Thickness, CircleCross, Thread, GaugeLine
}
public sealed class LayerCondition
{
    public string LayerName { get; set; } = "默认图层";
    public string LightingSummary { get; set; } = "默认照明";
    public int TransmittedLevel { get; set; } = 85;
    public int CoaxialLevel { get; set; }
    public int RingLevel { get; set; } = 35;
    public double ExposureUs { get; set; } = 8000;
    public double ZHeightMm { get; set; } = 25.0;
    public double ThetaAngleDeg { get; set; }
    public bool AutoFocus { get; set; }
}
public sealed class CanvasAnnotation
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "批注001";
    public string Kind { get; set; } = "note"; // note | marker
    public string MarkerShape { get; set; } = "arrow"; // arrow | circle | rect
    public string Text { get; set; } = "批注说明";
    public double X { get; set; } = 80;
    public double Y { get; set; } = 80;
    public double Width { get; set; } = 160;
    public double Height { get; set; } = 56;
    public double AngleDegrees { get; set; }
    public double FontSize { get; set; } = 12;
    public string TextColorHex { get; set; } = "#111827";
    public string BackgroundColorHex { get; set; } = "#FFF59D";
    public int OpacityPercent { get; set; } = 85;
}
public sealed class MaskRect
{
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
}
public sealed class ImagePoint
{
    public double X { get; set; }
    public double Y { get; set; }
    public ImagePoint() { }
    public ImagePoint(double x, double y) { X = x; Y = y; }
}
// Image coordinates: X=column, Y=row. Line uses X1/Y1 → X2/Y2;
// circle/arc/circular-pitch uses CenterX/CenterY/Radius. Template rectangle uses the two corners.
public sealed class MeasurementRoi
{
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
    public double CenterX { get; set; }
    public double CenterY { get; set; }
    public double Radius { get; set; }
    public double SearchWidth { get; set; } = 15;
    public double StartAngleDegrees { get; set; } = 0;
    public double EndAngleDegrees { get; set; } = 180;
}
public sealed class MeasurementItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "测量项目";
    public MeasurementKind Kind { get; set; }
    public MeasurementRoi Roi { get; set; } = new();
    public double Nominal { get; set; }
    public double LowerTolerance { get; set; } = -1;
    public double UpperTolerance { get; set; } = 1;
    public double? WarningLowerTolerance { get; set; }
    public double? WarningUpperTolerance { get; set; }
    public double MicAccuracy { get; set; } = 0.001;
    public double ValueOffset { get; set; }
    public bool ShowInResults { get; set; } = true;
    public bool HideLabel { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? IsAutoHelper { get; set; }
    public double? LabelOffsetX { get; set; }
    public double? LabelOffsetY { get; set; }
    public bool EvaluateTolerance { get; set; } = true;
    public bool EvaluateLowerTolerance { get; set; } = true;
    public bool EvaluateUpperTolerance { get; set; } = true;
    public string ReferenceA { get; set; } = "";
    public string ReferenceB { get; set; } = "";
    public string ValueMode { get; set; } = "";
    public int SampleCount { get; set; } = 24;
    public int MinimumSamples { get; set; } = 8;
    public string SelectionMode { get; set; } = "first";
    public string GaugePairMode { get; set; } = "outer-span"; // outer-span | first-pair | last-pair
    public double MinimumFeatureSpacing { get; set; } = 3;
    public string PitchPattern { get; set; } = "";
    public string PitchMeasureType { get; set; } = "single";
    public bool CircularFullCircle { get; set; } = true;
    public bool EvaluateCount { get; set; }
    public int ExpectedPitchCount { get; set; }
    public bool LimitToExpectedCount { get; set; }
    public bool DetectMissingTooth { get; set; }
    public double MissingToothRatio { get; set; } = 1.5;
    public bool EvaluateEachSample { get; set; }
    public double ProfileSigma { get; set; } = 1;
    public int SolutionIndex { get; set; }
    public double ConstructionRadius { get; set; } = 10;
    public double LineLength { get; set; } = 100;
    public string ReferenceC { get; set; } = "";
    public double EdgeThreshold { get; set; } = 20;
    public string EdgeTransition { get; set; } = "all";
    // Exposed QiVision Metrology caliper & robust fitting parameters (defaults match legacy behavior)
    public int CaliperCount { get; set; } = 64;
    public double CaliperWidth { get; set; } = 2.0;
    public double EdgeSigma { get; set; } = 1.0;
    public string MeasureSelect { get; set; } = "all";
    public string FitMethod { get; set; } = "ransac";
    public double OutlierDistanceThreshold { get; set; } = 2.0;
    public int IgnorePointCount { get; set; }
    public double MinScore { get; set; } = 0.35;
    public double MinCoverage { get; set; } = 0.35;
    public string Formula { get; set; } = "";
    public string FormulaUnit { get; set; } = "auto";
    public double TargetX { get; set; }
    public double TargetY { get; set; }
    // Pure-software alignment: Layer grouping & GD&T Material Condition (RFS / MMC / LMC)
    public string Layer { get; set; } = "默认图层";
    public string MaterialCondition { get; set; } = "RFS";
    public string MaterialFeatureType { get; set; } = "internal";
    public string SizeReferenceId { get; set; } = "";
    public bool ManualMeasurement { get; set; }
    public List<MaskRect> Masks { get; set; } = [];
    // instrument extended 2D tools & burr/notch inspection
    public List<string> ReferenceIds { get; set; } = [];
    public double ConstructionAngleDegrees { get; set; }
    public bool EnableBurrCheck { get; set; }
    public double BurrThresholdPx { get; set; } = 2.5;
    public int BurrMinCount { get; set; } = 1;
    public string ThreadStandard { get; set; } = "";
    public double? DimensionOffset { get; set; }
}
public sealed class TemplateSettings
{
    public bool Enabled { get; set; }
    public string SourceKind { get; set; } = "image"; // "image" | "dxf"
    public MeasurementRoi Roi { get; set; } = new();
    public string ModelPath { get; set; } = "";
    public double ReferenceX { get; set; }
    public double ReferenceY { get; set; }
    public double ReferenceAngle { get; set; }
    public string Revision { get; set; } = "";

    // ---- 1. 建模板参数 (GenericShapeModel creation controls; 0 = "auto") ----
    public int NumLevels { get; set; } = 0;                 // num_levels: 0 = "auto", 1..31
    public double AngleStepDegrees { get; set; } = 0.0;     // angle_step: 0 = "auto", >0 deg -> rad
    public string ContrastMode { get; set; } = "auto";      // "auto" | "fixed"
    public int ContrastLow { get; set; } = 0;               // contrast_low: 0 = "auto"
    public int ContrastHigh { get; set; } = 24;             // contrast_high: 0 = "auto"
    public int MinSize { get; set; } = 0;                   // min_size: 0 = "auto"
    public int MinContrast { get; set; } = 6;               // min_contrast: 0 = "auto"
    public string Metric { get; set; } = "use_polarity";    // auto | use_polarity | ignore_global_polarity | ignore_local_polarity | ignore_color_polarity
    public string Optimization { get; set; } = "auto";      // auto | none | point_reduction_low | point_reduction_medium | point_reduction_high
    public double OriginRow { get; set; } = 0.0;            // origin_row
    public double OriginColumn { get; set; } = 0.0;         // origin_column

    // ---- 2. 旋转与缩放参数 ----
    public double AngleStartDegrees { get; set; } = -180.0; // angle_start (deg -> rad)
    public double AngleExtentDegrees { get; set; } = 360.0; // angle_end = angle_start + angle_extent (deg -> rad)
    public string ScaleMode { get; set; } = "none";         // none | isotropic | anisotropic
    public bool EnableScaleSearch { get; set; }             // synced with ScaleMode != "none"
    public double ScaleMin { get; set; } = 0.95;            // iso_scale_min
    public double ScaleMax { get; set; } = 1.05;            // iso_scale_max
    public double IsoScaleStep { get; set; } = 0.0;         // iso_scale_step: 0 = "auto"
    public double ScaleRowMin { get; set; } = 0.95;         // scale_row_min
    public double ScaleRowMax { get; set; } = 1.05;         // scale_row_max
    public double ScaleRowStep { get; set; } = 0.0;         // scale_row_step: 0 = "auto"
    public double ScaleColumnMin { get; set; } = 0.95;      // scale_column_min
    public double ScaleColumnMax { get; set; } = 1.05;      // scale_column_max
    public double ScaleColumnStep { get; set; } = 0.0;      // scale_column_step: 0 = "auto"
    public double RestrictIsoScaleMin { get; set; } = 0.0;  // restrict_iso_scale_min: 0 = "auto"
    public double RestrictIsoScaleMax { get; set; } = 0.0;  // restrict_iso_scale_max: 0 = "auto"
    public double RestrictScaleRowMin { get; set; } = 0.0;  // restrict_scale_row_min: 0 = "auto"
    public double RestrictScaleRowMax { get; set; } = 0.0;  // restrict_scale_row_max: 0 = "auto"
    public double RestrictScaleColumnMin { get; set; } = 0.0; // restrict_scale_column_min: 0 = "auto"
    public double RestrictScaleColumnMax { get; set; } = 0.0; // restrict_scale_column_max: 0 = "auto"

    // ---- 3. 搜索、精度与变形控制参数 (修改后无需重训) ----
    public double MinScore { get; set; } = 0.45;            // min_score [0..1]
    public bool MultiWorkpiece { get; set; }                // num_matches = MultiWorkpiece ? MaxWorkpieces : 1
    public int MaxWorkpieces { get; set; } = 10;            // num_matches (0 = "all", >=1)
    public double MaxOverlap { get; set; } = 0.35;          // max_overlap [0..1]
    public double Greediness { get; set; } = 0.75;          // greediness [0..1]
    public string SubPixel { get; set; } = "least_squares"; // none | interpolation | least_squares | least_squares_high | least_squares_very_high
    public int MaxDeformation { get; set; } = 0;            // max_deformation [0..32]
    public int PyramidLevelHighest { get; set; } = 0;       // pyramid_level_highest: 0 = "auto", 1..31
    public int PyramidLevelLowest { get; set; } = 1;        // pyramid_level_lowest: 1..31
    public bool PyramidLevelRobustTracking { get; set; }    // pyramid_level_robust_tracking
    public string BorderShapeModels { get; set; } = "system"; // system | true | false
    public bool StrictBoundaries { get; set; }              // strict_boundaries
    public bool MaxOverlapGlobalEnable { get; set; }        // max_overlap_global_enable
    public bool NumMatchesGlobalEnable { get; set; }        // num_matches_global_enable
    public double TimeoutMs { get; set; } = 0.0;            // timeout: <=0 = "false", >0 ms
    public bool SkipOutOfBoundsWorkpieces { get; set; } = true;

    // ---- 4. 杂波抑制 / 样本训练 / 可视化与缓存 ----
    public bool UseClutter { get; set; }                    // use_clutter
    public double MaxClutter { get; set; } = 0.0;           // max_clutter
    public int ClutterContrast { get; set; } = 0;           // clutter_contrast: 0 = "auto", >=1
    public string ClutterBorderMode { get; set; } = "clutter_border_average"; // clutter_border_average | clutter_border_empty
    public string SampleBasedTraining { get; set; } = "per_level"; // none | per_level | linear | contour_pruning
    public double ContourPruningThreshold { get; set; } = 0.5;     // contour_pruning_threshold [-1..1]
    public string ModelIdentifier { get; set; } = "";       // model_identifier
    public bool ModelCache { get; set; } = true;            // model_cache
    public bool TimeMeasurement { get; set; }               // time_measurement: "pipeline" | "false"
    public bool PrepareContoursForVisualization { get; set; } = true;      // prepare_contours_for_visualization
    public bool PrepareClutterRegionForVisualization { get; set; } = true; // prepare_clutter_region_for_visualization
    public bool ScoreVisualization { get; set; }            // score_visualization

    // ---- 局部屏蔽区 / 杂波区 (归一化 0..1 相对 Roi) ----
    public List<MaskRect> IgnoreMasks { get; set; } = [];
    public List<MaskRect> ClutterRegions { get; set; } = [];
}
public sealed class DatumSettings
{
    public bool Enabled { get; set; }
    public double OriginX { get; set; }
    public double OriginY { get; set; }
    public double AngleDegrees { get; set; }
    public string LineItemId { get; set; } = "";
    public string Mode { get; set; } = "line";
    public string SecondLineItemId { get; set; } = "";
    public string PointItemId { get; set; } = "";
    public string Axis { get; set; } = "x"; // x | y (reference axis assigned to LineItemId)
    public bool ReverseXAxis { get; set; }
    public List<string> BestFitItemIds { get; set; } = [];
    public List<ImagePoint> BestFitReferencePoints { get; set; } = [];
}
public sealed class GaugeBlockCheckRecord
{
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public string Label { get; set; } = "标准量块";
    public double NominalValue { get; set; }
    public double MeasuredValue { get; set; }
    public double Tolerance { get; set; } = 0.01;
    public string Unit { get; set; } = "mm";
    public string OperatorName { get; set; } = "";
    [JsonIgnore] public double Deviation => MeasuredValue - NominalValue;
    [JsonIgnore] public bool Passed => double.IsFinite(Deviation) && Math.Abs(Deviation) <= Math.Abs(Tolerance);
}
public sealed class CalibrationSettings
{
    public string Method { get; set; } = "none";
    public string LensType { get; set; } = "telecentric"; // telecentric | standard
    public string Unit { get; set; } = "mm";
    public string Description { get; set; } = "";
    public string CameraModel { get; set; } = "area_scan_brown";
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public double[] CameraParameters { get; set; } = [];
    public double[] WorldInCameraPose { get; set; } = [];
    public double[] ProjectiveMatrix { get; set; } = [];
    public string BoardPattern { get; set; } = "";
    public int BoardColumns { get; set; }
    public int BoardRows { get; set; }
    public double BoardSpacingMm { get; set; }
    public int MultiPoseCount { get; set; }
    public double? ReprojectionRmsPx { get; set; }
    public double? ReprojectionRmsWorld { get; set; }
    public double PlaneZ { get; set; }
    public List<ImagePoint> ImagePoints { get; set; } = [];
    public List<ImagePoint> WorldPoints { get; set; } = [];
    public List<GaugeBlockCheckRecord> GaugeChecks { get; set; } = [];
    /// <summary>Optional provenance tag: "" (custom/program) | "machine-wide" | "machine-high".</summary>
    public string CalibrationSource { get; set; } = "";
}
public sealed class CadOverlaySettings
{
    public bool Enabled { get; set; }
    public bool Visible { get; set; } = true;
    public string DxfPath { get; set; } = "";
    public double Scale { get; set; } = 1.0;
    public double OffsetX { get; set; }
    public double OffsetY { get; set; }
    public double RotationDegrees { get; set; }
    public bool FlipY { get; set; } = true;
    /// <summary>DXF layer names excluded from overlay, alignment, template training, profile compare, and item generation (e.g. TITLEBLOCK / DIM / CENTER).</summary>
    public List<string> ExcludedLayers { get; set; } = [];
    /// <summary>When generating MeasurementItems from DXF, automatically apply matched DIMENSION / TEXT / MTEXT tolerances.</summary>
    public bool ApplyParsedTolerances { get; set; } = true;
    /// <summary>True only after this DXF has been explicitly aligned/matched to the reference photo (unaligned DXFs stay in standalone DXF view until matched).</summary>
    public bool IsAligned { get; set; } = true;
}
public sealed class MeasurementProgram
{
    public int FormatVersion { get; set; } = 1;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "未命名测量程序";
    public string ReferenceImagePath { get; set; } = "";
    public TemplateSettings Template { get; set; } = new();
    public DatumSettings Datum { get; set; } = new();
    public CalibrationSettings Calibration { get; set; } = new();
    public CadOverlaySettings CadOverlay { get; set; } = new();
    public Hardware.IlluminationRecipe Illumination { get; set; } = new();
    public List<string> HiddenLayers { get; set; } = [];
    public List<LayerCondition> LayerConditions { get; set; } = [];
    public List<CanvasAnnotation> Annotations { get; set; } = [];
    public int AverageCount { get; set; } = 1;
    public bool EnableBurrNotchCheck { get; set; }
    public string AutoSaveCsvPath { get; set; } = "";
    public bool ShowPositioningGuide { get; set; }
    public bool AutoTriggerOnWorkpiece { get; set; }
    public int? LengthDecimals { get; set; }
    public int? AngleDecimals { get; set; }
    public List<MeasurementItem> Items { get; set; } = [];
    [JsonIgnore] public string FilePath { get; set; } = "";
}
public sealed class SampleResult
{
    public int Index { get; set; }
    public double Value { get; set; }
    public double LowerLimit { get; set; }
    public double UpperLimit { get; set; }
    public bool HasLowerLimit { get; set; } = true;
    public bool HasUpperLimit { get; set; } = true;
    public string Verdict { get; set; } = "未评估";
}
public sealed class ItemResult
{
    public string ItemId { get; set; } = "";
    public string Name { get; set; } = "";
    public MeasurementKind Kind { get; set; }
    public bool IsReference { get; set; }
    public double? Value { get; set; }
    [JsonIgnore] public double? RawValue { get; set; }
    public double? ValueUpperBound { get; set; }
    public string Unit { get; set; } = "px";
    public string Verdict { get; set; } = "未测出";
    public string Message { get; set; } = "";
    public string EvaluationMethod { get; set; } = "";
    public double Nominal { get; set; }
    public double LowerLimit { get; set; }
    public double UpperLimit { get; set; }
    public bool HasLowerLimit { get; set; } = true;
    public bool HasUpperLimit { get; set; } = true;
    public double? WarningLowerLimit { get; set; }
    public double? WarningUpperLimit { get; set; }
    public bool IsWarning { get; set; }
    public bool Visible { get; set; } = true;
    public List<ImagePoint> Geometry { get; set; } = [];
    public List<ImagePoint> EdgePoints { get; set; } = [];
    public List<ImagePoint> RejectedEdgePoints { get; set; } = [];
    [JsonIgnore] public List<List<ImagePoint>> CaliperBoxes { get; set; } = [];
    public double Radius { get; set; }
    public List<double> Samples { get; set; } = [];
    public bool EvaluatesEachSample { get; set; }
    public string MeasurementMode { get; set; } = "";
    public int DetectedCount { get; set; }
    public int MissingToothCount { get; set; }
    public double? CumulativeError { get; set; }
    public List<SampleResult> SampleResults { get; set; } = [];
    public List<List<ImagePoint>> SampleGeometry { get; set; } = [];
    public List<List<ImagePoint>> ExtensionLines { get; set; } = [];
    public List<ImagePoint> DisplayContour { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public List<List<ImagePoint>> DisplayContours { get; set; } = [];
    public double StartAngleDegrees { get; set; }
    public double EndAngleDegrees { get; set; }
    public double? DatumX { get; set; }
    public double? DatumY { get; set; }
    public double? ProfileMaxPositive { get; set; }
    public double? ProfileMaxNegative { get; set; }
    public int BurrCount { get; set; }
    public double? MaxBurrDeviation { get; set; }
    public List<ImagePoint> BurrPoints { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string SourceImagePath { get; set; } = "";
}
public sealed class RunProvenance
{
    public string RunId { get; set; } = "";
    public string AppVersion { get; set; } = "";
    public string SdkApiVersion { get; set; } = "";
    public string SdkSourceCommit { get; set; } = "";
    public string SdkCombinationDigest { get; set; } = "";
    public string ProgramId { get; set; } = "";
    public string ProgramFilePath { get; set; } = "";
    public string ProgramSha256 { get; set; } = "";
    public string ToleranceSha256 { get; set; } = "";
    public string CalibrationMethod { get; set; } = "none";
    public string CalibrationUnit { get; set; } = "px";
    public string CalibrationSource { get; set; } = "";
    public string CalibrationSha256 { get; set; } = "";
    public double? CalibrationRmsPx { get; set; }
    public string SnapshotArchivePath { get; set; } = "";
    public string CalibrationSnapshotPath { get; set; } = "";
    public string ImageSha256 { get; set; } = "";
}
public sealed class RunResult
{
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public string ImagePath { get; set; } = "";
    public string ProgramName { get; set; } = "";
    public string RecognizedModelName { get; set; } = "";
    public string MachineId { get; set; } = "";
    public string Verdict { get; set; } = "未测出";
    public bool HasWarning { get; set; }
    public string LotNumber { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public string OperatorName { get; set; } = "";
    public string Message { get; set; } = "";
    public string Unit { get; set; } = "px";
    public double ElapsedMilliseconds { get; set; }
    public bool Located { get; set; }
    public double LocationScore { get; set; }
    public double AngleDegrees { get; set; }
    public double LocationX { get; set; }
    public double LocationY { get; set; }
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public int SkippedIncompleteWorkpieces { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RunProvenance? Provenance { get; set; }
    public List<ItemResult> Items { get; set; } = [];
    public List<WorkpieceRunResult> Workpieces { get; set; } = [];
}
public sealed class WorkpieceRunResult
{
    public int Index { get; set; }
    public string ProgramName { get; set; } = "";
    public string Verdict { get; set; } = "未测出";
    public bool HasWarning { get; set; }
    public double LocationScore { get; set; }
    public double AngleDegrees { get; set; }
    public double LocationX { get; set; }
    public double LocationY { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RunProvenance? Provenance { get; set; }
    public List<ItemResult> Items { get; set; } = [];
}
public sealed record ImageInfo(string Path, int Width, int Height);
public sealed record TemplateContrastEstimate(double ContrastLow, double ContrastHigh, int MinComponentSize, double MinContrast);
public sealed record BoardCalibrationResult(CalibrationSettings Settings, List<ImagePoint> DetectedPoints, double RmsPx, double RmsWorld, int PointCount);
public sealed record SmartSnapLine(double X1, double Y1, double X2, double Y2, double Length, string Polarity = "all", double SuggestedSearchWidth = 8.0);
public sealed record SmartSnapCircle(double CenterX, double CenterY, double Radius, bool IsClosed, double StartAngleDegrees, double EndAngleDegrees);
public sealed record SmartSnapEdgePoint(double X, double Y, double ScanX1, double ScanY1, double ScanX2, double ScanY2);
public sealed record SmartTemplateRegion(double X1, double Y1, double X2, double Y2, int EdgePointCount, int ContourCount);
public sealed record SmartEdgeMap(
    string ImagePath,
    int Width,
    int Height,
    List<SmartSnapLine> Lines,
    List<SmartSnapCircle> Circles,
    List<SmartSnapCircle> Arcs,
    List<List<ImagePoint>>? RawContours = null,
    List<SmartTemplateRegion>? TemplateRegions = null);
public sealed record EdgeProfilePeak(double OffsetPx, double Strength, bool IsPositive, bool IsSelected);
public sealed record EdgeProfileData(
    double SearchWidth, double Threshold, string Polarity, string MeasureSelect,
    double[] Offsets, double[] Grays, double[] Strengths, List<EdgeProfilePeak> Peaks);
