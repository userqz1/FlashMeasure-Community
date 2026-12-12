namespace FlashMeasure.Core;

/// <summary>
/// Evaluates calibration reprojection quality and standard gauge block verification records.
/// </summary>
public static class CalibrationGaugeVerifier
{
    public static (string Grade, string ColorHex, string Advice) EvaluateReprojectionQuality(double? rmsPx)
    {
        if (rmsPx is not double v || !double.IsFinite(v))
            return ("未评估", "#64748B", "尚无重投影误差数据。");
        if (v <= 0.15)
            return ("优秀", "#14704E", "亚像素精度优秀，适合精密计量。");
        if (v <= 0.45)
            return ("良好", "#1D5696", "精度良好，建议用标准量块复核实测偏差。");
        return ("偏大", "#B85B00", "重投影误差偏大，建议检查焦距清晰度、光照均匀性或改用多姿态畸变标定。");
    }

    public static GaugeBlockCheckRecord CreateRecord(
        string label,
        double nominalValue,
        double measuredValue,
        double tolerance,
        string unit = "mm",
        string operatorName = "")
    {
        if (!double.IsFinite(nominalValue) || nominalValue <= 0)
            throw new ArgumentException("标准量块标称尺寸须为正数。");
        if (!double.IsFinite(measuredValue) || measuredValue <= 0)
            throw new ArgumentException("量块实测值须为正数。");
        if (!double.IsFinite(tolerance) || tolerance <= 0)
            throw new ArgumentException("允许误差须为正数。");

        return new GaugeBlockCheckRecord
        {
            Timestamp = DateTimeOffset.Now,
            Label = string.IsNullOrWhiteSpace(label) ? $"标准量块 {nominalValue:0.###}{unit}" : label.Trim(),
            NominalValue = nominalValue,
            MeasuredValue = measuredValue,
            Tolerance = Math.Abs(tolerance),
            Unit = string.IsNullOrWhiteSpace(unit) ? "mm" : unit.Trim(),
            OperatorName = operatorName?.Trim() ?? ""
        };
    }

    public static string FormatSummary(GaugeBlockCheckRecord record)
    {
        var dev = record.Deviation;
        var umNote = string.Equals(record.Unit, "mm", StringComparison.OrdinalIgnoreCase)
            ? $" ({dev * 1000.0:+0.0;-0.0;0.0} μm)"
            : "";
        return $"[{(record.Passed ? "OK" : "NG")}] {record.Label}：标称 {record.NominalValue:0.####} / 实测 {record.MeasuredValue:0.####} {record.Unit}，偏差 {dev:+0.#####;-0.#####;0}{umNote}（允许 ±{record.Tolerance:0.####}）";
    }
}
