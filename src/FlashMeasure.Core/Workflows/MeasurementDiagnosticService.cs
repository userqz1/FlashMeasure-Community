using System.Globalization;
using System.Text;

namespace FlashMeasure.Core;

public sealed record DiagnosticRunSample(int RunIndex, string SourceName, RunResult Result);

public sealed record DiagnosticItemSummary(
    string ItemId,
    string Name,
    string Unit,
    int TotalRuns,
    int ValidRuns,
    int NgCount,
    double? Mean,
    double? Min,
    double? Max,
    double? Range,
    double? StdDev,
    double? SixSigma,
    double AvgEdgeCount,
    string StabilityGrade,
    string Advice);

/// <summary>
/// Repeatability and edge-detection stability diagnostic analyzer over repeated measurement runs.
/// </summary>
public static class MeasurementDiagnosticService
{
    public static List<DiagnosticItemSummary> Analyze(IReadOnlyList<DiagnosticRunSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Count == 0)
            return [];

        var totalRuns = samples.Count;
        var orderedIds = new List<string>();
        var idSet = new HashSet<string>(StringComparer.Ordinal);
        var anyVisible = samples.Any(s => s.Result.Items.Any(i => i.Visible));

        foreach (var sample in samples)
        {
            if (sample.Result?.Items is null) continue;
            foreach (var item in sample.Result.Items)
            {
                if (string.IsNullOrWhiteSpace(item.ItemId)) continue;
                if (anyVisible && !item.Visible) continue;
                if (idSet.Add(item.ItemId))
                    orderedIds.Add(item.ItemId);
            }
        }

        var summaries = new List<DiagnosticItemSummary>(orderedIds.Count);
        foreach (var itemId in orderedIds)
        {
            var present = new List<ItemResult>(totalRuns);
            foreach (var sample in samples)
            {
                var hit = sample.Result?.Items.FirstOrDefault(i => string.Equals(i.ItemId, itemId, StringComparison.Ordinal));
                if (hit is not null)
                    present.Add(hit);
            }

            if (present.Count == 0) continue;

            var latest = present[^1];
            var name = string.IsNullOrWhiteSpace(latest.Name) ? itemId : latest.Name;
            var unit = latest.Unit ?? "";
            var kind = latest.Kind;

            // F-P2-14(2a): Check cross-run unit consistency so incompatible units (e.g. px vs mm) are never silently mixed into statistics
            var distinctUnits = present
                .Where(r => !string.Equals(r.Verdict, "未测出", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(r.Unit))
                .Select(r => r.Unit.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var hasUnitMismatch = distinctUnits.Count > 1;
            if (hasUnitMismatch)
                unit = string.Join("/", distinctUnits);

            var validValues = new List<double>(present.Count);
            var ngCount = 0;
            var failCount = 0;
            var totalEdges = 0L;
            var isPureReference = SingleMeasurementReport.IsReference(latest);

            foreach (var r in present)
            {
                totalEdges += r.EdgePoints?.Count ?? 0;
                if (string.Equals(r.Verdict, "NG", StringComparison.OrdinalIgnoreCase))
                    ngCount++;
                if (string.Equals(r.Verdict, "未测出", StringComparison.Ordinal))
                {
                    failCount++;
                    continue;
                }
                if (r.Value is double v && double.IsFinite(v))
                {
                    validValues.Add(v);
                }
            }

            var validRuns = isPureReference && validValues.Count == 0
                ? present.Count - failCount
                : validValues.Count;

            double? mean = null;
            double? min = null;
            double? max = null;
            double? range = null;
            double? stdDev = null;
            double? sixSigma = null;

            if (!hasUnitMismatch && validValues.Count > 0)
            {
                // F-P2-14(2b): Unwrap angular values around the first sample so sequences straddling ±180° or 0°/360° never explode Range/StdDev to ~360°
                var isAngle = string.Equals(unit, "°", StringComparison.Ordinal);
                var statValues = validValues;
                if (isAngle && validValues.Count >= 2)
                {
                    var anchor = validValues[0];
                    statValues = new List<double>(validValues.Count);
                    for (var i = 0; i < validValues.Count; i++)
                        statValues.Add(anchor + NormalizeSignedDegrees(validValues[i] - anchor));
                }

                var rawMean = statValues.Average();
                min = statValues.Min();
                max = statValues.Max();
                range = max.Value - min.Value;
                if (isAngle && validValues.Count >= 2)
                {
                    var usesPositive360 = validValues.Any(v => v > 180.0) && validValues.All(v => v >= 0.0);
                    mean = usesPositive360
                        ? ((rawMean % 360.0) + 360.0) % 360.0
                        : NormalizeSignedDegrees(rawMean);
                }
                else
                {
                    mean = rawMean;
                }

                if (statValues.Count >= 2)
                {
                    var sumSq = 0.0;
                    for (var i = 0; i < statValues.Count; i++)
                    {
                        var d = statValues[i] - rawMean;
                        sumSq += d * d;
                    }
                    stdDev = Math.Sqrt(sumSq / (statValues.Count - 1));
                    sixSigma = stdDev * 6.0;
                }
            }

            var avgEdgeCount = present.Count > 0 ? (double)totalEdges / present.Count : 0.0;
            var tolSpan = hasUnitMismatch ? null : ResolveToleranceSpan(present);
            var isDirectEdge = MeasurementCatalog.IsDirect(kind);

            var (grade, advice) = hasUnitMismatch
                ? ("不稳定", $"跨次测量单位不一致（{string.Join(" / ", distinctUnits)}）：禁止混算统计量，请统一标定配置后重新采样")
                : EvaluateStability(
                    totalRuns, validRuns, ngCount, range, sixSigma, tolSpan, avgEdgeCount, isDirectEdge, isPureReference);

            summaries.Add(new DiagnosticItemSummary(
                itemId,
                name,
                unit,
                totalRuns,
                validRuns,
                ngCount,
                mean,
                min,
                max,
                range,
                stdDev,
                sixSigma,
                avgEdgeCount,
                grade,
                advice));
        }

        return summaries;
    }

    public static void ExportCsv(
        IReadOnlyList<DiagnosticItemSummary> summaries,
        IReadOnlyList<DiagnosticRunSample> samples,
        string csvPath)
    {
        ArgumentNullException.ThrowIfNull(summaries);
        ArgumentNullException.ThrowIfNull(samples);
        if (string.IsNullOrWhiteSpace(csvPath))
            throw new ArgumentException("导出路径不能为空。", nameof(csvPath));

        var fullPath = Path.GetFullPath(csvPath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        static string Esc(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        static string Num(double? v, string fmt = "0.######") =>
            v is double d && double.IsFinite(d) ? d.ToString(fmt, CultureInfo.InvariantCulture) : "";

        using var writer = new StreamWriter(fullPath, false, new UTF8Encoding(true));

        // Section 1: Summary table
        writer.WriteLine("要素稳定性诊断汇总");
        writer.WriteLine("项目ID,项目名称,单位,总次数,有效次数,NG次数,均值,最小值,最大值,极差,标准差(σ),6σ,平均边缘点数,稳定性等级,优化建议");
        foreach (var s in summaries)
        {
            writer.WriteLine(string.Join(",",
                Esc(s.ItemId),
                Esc(s.Name),
                Esc(s.Unit),
                s.TotalRuns.ToString(CultureInfo.InvariantCulture),
                s.ValidRuns.ToString(CultureInfo.InvariantCulture),
                s.NgCount.ToString(CultureInfo.InvariantCulture),
                Num(s.Mean),
                Num(s.Min),
                Num(s.Max),
                Num(s.Range),
                Num(s.StdDev),
                Num(s.SixSigma),
                s.AvgEdgeCount.ToString("0.0", CultureInfo.InvariantCulture),
                Esc(s.StabilityGrade),
                Esc(s.Advice)));
        }

        // Section 2: Per-run matrix
        writer.WriteLine();
        writer.WriteLine("逐次测量明细矩阵");
        var matrixHeader = new List<string> { "次序", "图像来源", "整体判定", "耗时(ms)" };
        foreach (var s in summaries)
            matrixHeader.Add(Esc(string.IsNullOrEmpty(s.Unit) ? s.Name : $"{s.Name} ({s.Unit})"));
        writer.WriteLine(string.Join(",", matrixHeader));

        foreach (var sample in samples)
        {
            var row = new List<string>(4 + summaries.Count)
            {
                sample.RunIndex.ToString(CultureInfo.InvariantCulture),
                Esc(sample.SourceName),
                Esc(sample.Result?.Verdict ?? "未测出"),
                (sample.Result?.ElapsedMilliseconds ?? 0).ToString("0.0", CultureInfo.InvariantCulture)
            };

            foreach (var s in summaries)
            {
                var hit = sample.Result?.Items.FirstOrDefault(i => string.Equals(i.ItemId, s.ItemId, StringComparison.Ordinal));
                if (hit is null || string.Equals(hit.Verdict, "未测出", StringComparison.Ordinal) || hit.Value is not double val || !double.IsFinite(val))
                {
                    row.Add(Esc("未测出"));
                }
                else
                {
                    var valText = val.ToString("0.######", CultureInfo.InvariantCulture);
                    row.Add(string.Equals(hit.Verdict, "NG", StringComparison.OrdinalIgnoreCase)
                        ? Esc($"{valText} [NG]")
                        : valText);
                }
            }

            writer.WriteLine(string.Join(",", row));
        }
    }

    private static double? ResolveToleranceSpan(IReadOnlyList<ItemResult> present)
    {
        for (var i = present.Count - 1; i >= 0; i--)
        {
            var r = present[i];
            if (r.HasLowerLimit && r.HasUpperLimit
                && double.IsFinite(r.LowerLimit) && double.IsFinite(r.UpperLimit)
                && r.UpperLimit > r.LowerLimit)
            {
                return r.UpperLimit - r.LowerLimit;
            }
            // F-P1-30: Unilateral tolerances (GD&T 0..T, upper-only or lower-only) MUST use exact single-sided span, NOT 2x!
            if (r.HasUpperLimit && double.IsFinite(r.UpperLimit) && double.IsFinite(r.Nominal)
                && r.UpperLimit > r.Nominal)
            {
                return r.UpperLimit - r.Nominal;
            }
            if (r.HasLowerLimit && double.IsFinite(r.LowerLimit) && double.IsFinite(r.Nominal)
                && r.Nominal > r.LowerLimit)
            {
                return r.Nominal - r.LowerLimit;
            }
        }
        return null;
    }

    private static (string Grade, string Advice) EvaluateStability(
        int totalRuns,
        int validRuns,
        int ngCount,
        double? range,
        double? sixSigma,
        double? tolSpan,
        double avgEdgeCount,
        bool isDirectEdge,
        bool isPureReference = false)
    {
        var hasValidSpan = tolSpan is double ts && ts > 1e-9;
        var span = hasValidSpan ? tolSpan!.Value : 0.0;

        if (validRuns < totalRuns)
            return ("不稳定", "存在未测出：建议放宽边缘阈值或扩大搜索半宽，并核查工件定位与照明对比度");

        if (isPureReference)
            return ("参考", "参考构造要素（仅作辅助定位/构造，不参与尺寸公差波动评定）");

        if (ngCount > 0)
            return ("不稳定", "存在 NG 判定：建议复核公差上下限设定、边缘极性过滤或工件实际偏差");

        if (validRuns < 2)
            return ("样本不足", "当前仅有 1 次有效样本，请至少执行 2 次重复测量（推荐 ≥ 5 次）以评估重复性");

        // F-P1-30: Grade repeatability by industrial AIAG MSA %EV = 6σ / Tol (<10% 良好 / 10-30% 注意 / >30% 不稳定)
        var metric = sixSigma ?? range;
        if (hasValidSpan && metric is double evVal && double.IsFinite(evVal))
        {
            var evRatio = evVal / span;
            if (evRatio > 0.30)
                return ("不稳定", $"重复性 6σ 占公差带 {evRatio:P1}（> 30%）：建议增加卡尺数、开启稳健拟合或优化光学照明均匀度");
            if (evRatio > 0.10)
                return ("注意", $"重复性 6σ 占公差带 {evRatio:P1}（10%～30%）：建议适当增加卡尺采样数并启用稳健拟合");
        }

        if (isDirectEdge && avgEdgeCount < 10.0)
            return ("注意", "有效边缘点偏少（不足 10 点）：建议扩大检测区域、微调边缘阈值或增强背光/环光对比度");

        return ("良好", "重复性稳定，状态良好");
    }

    private static double NormalizeSignedDegrees(double deg)
    {
        var a = deg % 360.0;
        if (a > 180.0) a -= 360.0;
        if (a <= -180.0) a += 360.0;
        return a;
    }
}
