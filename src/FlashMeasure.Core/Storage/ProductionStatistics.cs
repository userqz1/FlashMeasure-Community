using System.IO;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlashMeasure.Core;

public sealed record ProductionRecord(string FilePath, RunResult Run)
{
    private readonly string? _machineId;
    public string MachineId
    {
        get => _machineId ?? Run.MachineId ?? "";
        init => _machineId = value;
    }

    public ProductionRecord(string filePath, RunResult run, string? machineId) : this(filePath, run)
    {
        _machineId = string.IsNullOrWhiteSpace(machineId) ? null : machineId.Trim();
    }
}

public sealed record StatisticsLoadResult(IReadOnlyList<ProductionRecord> Records, int InvalidFiles, string? Error);

public sealed record StatisticsFilter(
    string ProgramName,
    DateTime? FromDate = null,
    DateTime? ToDate = null,
    int? LatestCount = null,
    string? LotNumber = null,
    string? OperatorName = null,
    string? MachineId = null);

public sealed record StatisticsItem(string Id, string Name);

public sealed record StatisticsPoint(
    int Sequence,
    DateTimeOffset Timestamp,
    string ImagePath,
    double? Value,
    string Unit,
    string Verdict,
    double? LowerLimit,
    double? UpperLimit,
    string Message,
    double? TrendValue,
    string LotNumber = "",
    string SerialNumber = "",
    string OperatorName = "",
    string MachineId = "",
    string FilePath = "",
    int WorkpieceIndex = 0);

public sealed record HistogramBin(string Label, double Lower, double Upper, int Count);

public enum ProfileStatisticsMode
{
    AllValues = 0,
    WithinTolerance = 1,
    NgDistribution = 2,
    DeviationDispersion = 3,
    DeviationSlope = 4
}

public sealed record ProfileStationStats(
    int Index,
    double PositionValue,
    string PositionLabel,
    int SampleCount,
    double Mean,
    double Min,
    double Max,
    double WithinTolMean,
    int NgCount,
    double NgRate,
    double StdDev,
    double SlopePerRun,
    double TotalDrift,
    double? ReferenceX = null,
    double? ReferenceY = null);

public sealed class ProfileStatisticsResult
{
    public string ProgramName { get; init; } = "";
    public string ItemId { get; init; } = "";
    public string ItemName { get; init; } = "";
    public MeasurementKind ItemKind { get; init; }
    public string Unit { get; init; } = "";
    public string SourceDescription { get; init; } = "";
    public int TotalRuns { get; init; }
    public int ValidRuns { get; init; }
    public int StationCount => Stations.Count;
    public bool HasTolerance { get; init; }
    public double? LowerTolerance { get; init; }
    public double? UpperTolerance { get; init; }
    public IReadOnlyList<ProfileStationStats> Stations { get; init; } = [];
    public string SummaryNote { get; init; } = "";
}

public sealed class StatisticsSeries
{
    public string ProgramName { get; init; } = "";
    public string ItemId { get; init; } = "";
    public string ItemName { get; init; } = "整体";
    public bool IsOverall => ItemId.Length == 0;
    public string Unit { get; init; } = "";
    public int Total { get; init; }
    public int Valid { get; init; }
    public int NumericCount { get; init; }
    public int Failed { get; init; }
    public int Ok { get; init; }
    public int Ng { get; init; }
    public double? Mean { get; init; }
    public double? Minimum { get; init; }
    public double? Maximum { get; init; }
    public double? SampleStandardDeviation { get; init; }
    public double? Nominal { get; init; }
    public double? LowerLimit { get; init; }
    public double? UpperLimit { get; init; }
    public double? Cp { get; init; }
    public double? Cpk { get; init; }
    public string CapabilityNote { get; init; } = "";
    public IReadOnlyList<StatisticsPoint> Points { get; init; } = [];
    public IReadOnlyList<HistogramBin> Histogram { get; init; } = [];
}

/// <summary>Read-only descriptive statistics and multi-run profile statistics over persisted production cycles.</summary>
public static class ProductionStatistics
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };
    private static readonly TimeSpan LocalOffset = TimeSpan.FromHours(8);

    public static Task<StatisticsLoadResult> LoadAsync(string directory) => Task.Run(() => Load(directory));

    public static StatisticsLoadResult Load(string directory)
    {
        var records = new List<ProductionRecord>(); var invalid = 0;
        if (!Directory.Exists(directory)) return new(records, 0, null);
        try
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories))
            {
                try
                {
                    var text = File.ReadAllText(path); using var document = JsonDocument.Parse(text);
                    var root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Timestamp", out _) || !root.TryGetProperty("ProgramName", out _) || !root.TryGetProperty("Items", out var items) || items.ValueKind != JsonValueKind.Array)
                    { invalid++; continue; }
                    var run = JsonSerializer.Deserialize<RunResult>(text, JsonOptions);
                    if (run is null || string.IsNullOrWhiteSpace(run.ProgramName) || run.Timestamp == default || run.Items is null || run.Items.Any(i => i is null || string.IsNullOrWhiteSpace(i.ItemId)))
                    { invalid++; continue; }
                    records.Add(new ProductionRecord(Path.GetFullPath(path), run, run.MachineId));
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { invalid++; }
            }
            return new(records.OrderBy(r => r.Run.Timestamp).ThenBy(r => r.FilePath, StringComparer.Ordinal).ToArray(), invalid, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return new(records.OrderBy(r => r.Run.Timestamp).ToArray(), invalid, ex.Message); }
    }

    public static IReadOnlyList<string> ProgramsInDateRange(IEnumerable<ProductionRecord> records, DateTime? fromDate, DateTime? toDate)
    {
        if (fromDate is { } from && toDate is { } to && from.Date > to.Date)
            throw new ArgumentException("开始日期不得晚于结束日期。");
        return records
            .Where(r => fromDate is null || r.Run.Timestamp.ToOffset(LocalOffset).Date >= fromDate.Value.Date)
            .Where(r => toDate is null || r.Run.Timestamp.ToOffset(LocalOffset).Date <= toDate.Value.Date)
            .Select(r => r.Run.ProgramName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
    }

    public static IReadOnlyList<string> MachineIds(IEnumerable<ProductionRecord> records, string? programName = null) =>
        records
            .Where(r => string.IsNullOrWhiteSpace(programName) || r.Run.ProgramName == programName)
            .Select(r => (r.MachineId ?? "").Trim())
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public static IReadOnlyList<ProductionRecord> Extract(IEnumerable<ProductionRecord> records, StatisticsFilter filter)
    {
        if (string.IsNullOrWhiteSpace(filter.ProgramName)) throw new ArgumentException("请选择测量设定程序。");
        if (filter.FromDate is { } from && filter.ToDate is { } to && from.Date > to.Date) throw new ArgumentException("开始日期不得晚于结束日期。");
        if (filter.LatestCount is <= 0) throw new ArgumentException("过去件数必须大于0。");
        var selected = records.Where(r => r.Run.ProgramName == filter.ProgramName)
            .Where(r => filter.FromDate is null || r.Run.Timestamp.ToOffset(LocalOffset).Date >= filter.FromDate.Value.Date)
            .Where(r => filter.ToDate is null || r.Run.Timestamp.ToOffset(LocalOffset).Date <= filter.ToDate.Value.Date)
            .Where(r => string.IsNullOrWhiteSpace(filter.LotNumber) || string.Equals(r.Run.LotNumber?.Trim(), filter.LotNumber.Trim(), StringComparison.OrdinalIgnoreCase))
            .Where(r => string.IsNullOrWhiteSpace(filter.OperatorName) || string.Equals(r.Run.OperatorName?.Trim(), filter.OperatorName.Trim(), StringComparison.OrdinalIgnoreCase))
            .Where(r => string.IsNullOrWhiteSpace(filter.MachineId) || string.Equals((r.MachineId ?? "").Trim(), filter.MachineId.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.Run.Timestamp).ThenBy(r => r.FilePath, StringComparer.Ordinal).ToList();
        if (filter.LatestCount is { } count && selected.Count > count) selected = selected.GetRange(selected.Count - count, count);
        return selected;
    }

    public static IReadOnlyList<StatisticsItem> Items(IEnumerable<ProductionRecord> records) =>
        records.SelectMany(r => MeasurementCatalog.EnumerateAllItems(r.Run).Select(x => x.Item)).GroupBy(i => i.ItemId, StringComparer.Ordinal).Select(g => new StatisticsItem(g.Key, g.Last().Name)).OrderBy(i => i.Name, StringComparer.Ordinal).ToArray();

    /// <summary>Returns items eligible for multi-run profile/contour statistics (Profile first, then Circularity/Straightness, then multi-point/multi-sample items).</summary>
    public static IReadOnlyList<StatisticsItem> ProfileEligibleItems(IEnumerable<ProductionRecord> records)
    {
        return records
            .SelectMany(r => MeasurementCatalog.EnumerateAllItems(r.Run).Select(x => x.Item))
            .Where(i => i.Verdict != "未测出" &&
                        (i.Kind == MeasurementKind.Profile || i.Samples.Count >= 2 || i.EdgePoints.Count >= 6))
            .GroupBy(i => i.ItemId, StringComparer.Ordinal)
            .Select(g =>
            {
                var last = g.Last();
                var priority = last.Kind switch
                {
                    MeasurementKind.Profile => 0,
                    MeasurementKind.Circularity => 1,
                    MeasurementKind.Straightness => 2,
                    _ when last.Samples.Count >= 2 => 3,
                    _ => 4
                };
                return (Priority: priority, Item: new StatisticsItem(g.Key, last.Name));
            })
            .OrderBy(x => x.Priority)
            .ThenBy(x => x.Item.Name, StringComparer.Ordinal)
            .Select(x => x.Item)
            .ToArray();
    }

    /// <summary>Computes multi-run per-station profile statistics (mean, in-tolerance mean, NG heat rate, dispersion s, and time-axis drift slope).</summary>
    public static ProfileStatisticsResult AnalyzeProfile(IReadOnlyList<ProductionRecord> records, string itemId)
    {
        var programName = records.FirstOrDefault()?.Run.ProgramName ?? "";
        if (records.Count == 0 || string.IsNullOrWhiteSpace(itemId))
            return new ProfileStatisticsResult { ProgramName = programName, ItemId = itemId ?? "", SummaryNote = "尚未抽取包含多点轮廓数据的测量记录。" };

        var matched = new List<ItemResult>();
        foreach (var rec in records)
        {
            foreach (var (_, _, it) in MeasurementCatalog.EnumerateAllItems(rec.Run))
            {
                if (it.ItemId == itemId && it.Verdict != "未测出" &&
                    (it.Kind == MeasurementKind.Profile || it.Samples.Count >= 2 || it.EdgePoints.Count >= 6))
                    matched.Add(it);
            }
        }

        var latest = matched.LastOrDefault() ?? records.SelectMany(r => MeasurementCatalog.EnumerateAllItems(r.Run).Select(x => x.Item)).LastOrDefault(i => i.ItemId == itemId);
        var itemName = latest?.Name ?? itemId;
        var itemKind = latest?.Kind ?? MeasurementKind.Profile;
        var unit = latest?.Unit ?? "";

        if (matched.Count == 0)
        {
            return new ProfileStatisticsResult
            {
                ProgramName = programName,
                ItemId = itemId,
                ItemName = itemName,
                ItemKind = itemKind,
                Unit = unit,
                TotalRuns = records.Count,
                ValidRuns = 0,
                SummaryNote = "当前项目在所选范围内缺少有效的轮廓/边缘采样点。"
            };
        }

        // Determine uniform per-run deviation extraction mode
        var useSamples = matched.Any(i => i.Kind == MeasurementKind.Profile || i.Samples.Count >= 2);
        var isCircular = !useSamples && itemKind is MeasurementKind.Circularity or MeasurementKind.Circle or MeasurementKind.CombineCircle
            or MeasurementKind.Arc or MeasurementKind.ApproxCircle or MeasurementKind.PeakCircle or MeasurementKind.MidCircle or MeasurementKind.TangentCircle;

        var runCurves = new List<(double[] Devs, bool[] Ngs, double?[] RefX, double?[] RefY)>();
        var stationCount = 60;
        var sourceDesc = "轮廓逐点偏离统计";
        var hasTol = false;
        double lowerTol = 0, upperTol = 0;

        if (useSamples)
        {
            var lengths = matched.Where(i => i.Samples.Count >= 2).Select(i => i.Samples.Count).OrderBy(x => x).ToList();
            if (lengths.Count > 0)
            {
                stationCount = Math.Clamp(lengths[lengths.Count / 2], 2, 120);
                sourceDesc = itemKind == MeasurementKind.Profile ? "DXF 轮廓度逐点偏离" : "多点采样序列偏离";

                // Resolve reference tolerance band from latest item
                if (latest is not null)
                {
                    if (itemKind == MeasurementKind.Profile && latest.HasUpperLimit && latest.UpperLimit > 0)
                    {
                        hasTol = true;
                        lowerTol = -latest.UpperLimit * 0.5;
                        upperTol = latest.UpperLimit * 0.5;
                    }
                    else if (latest.SampleResults.Count > 0 && (latest.SampleResults[0].HasLowerLimit || latest.SampleResults[0].HasUpperLimit))
                    {
                        var sr0 = latest.SampleResults[0];
                        var nom = itemKind == MeasurementKind.Profile ? 0.0 : (double.IsFinite(latest.Nominal) ? latest.Nominal : 0.0);
                        hasTol = true;
                        lowerTol = sr0.HasLowerLimit ? sr0.LowerLimit - nom : double.NegativeInfinity;
                        upperTol = sr0.HasUpperLimit ? sr0.UpperLimit - nom : double.PositiveInfinity;
                    }
                    else if (latest.HasLowerLimit || latest.HasUpperLimit)
                    {
                        var nom = double.IsFinite(latest.Nominal) ? latest.Nominal : 0.0;
                        hasTol = true;
                        lowerTol = latest.HasLowerLimit ? latest.LowerLimit - nom : double.NegativeInfinity;
                        upperTol = latest.HasUpperLimit ? latest.UpperLimit - nom : double.PositiveInfinity;
                    }
                }

                foreach (var it in matched)
                {
                    if (it.Samples.Count < 2) continue;
                    var nom = it.Kind == MeasurementKind.Profile ? 0.0 : (double.IsFinite(it.Nominal) ? it.Nominal : 0.0);
                    var rawDevs = it.Samples.Select(v => v - nom).ToArray();
                    var rawNgs = new bool[rawDevs.Length];
                    for (var k = 0; k < rawDevs.Length; k++)
                    {
                        if (k < it.SampleResults.Count)
                            rawNgs[k] = string.Equals(it.SampleResults[k].Verdict, "NG", StringComparison.OrdinalIgnoreCase);
                        else if (hasTol)
                            rawNgs[k] = rawDevs[k] < lowerTol - 1e-12 || rawDevs[k] > upperTol + 1e-12;
                    }

                    var resDevs = ResampleSeries(rawDevs, stationCount);
                    var resNgs = ResampleFlags(rawNgs, stationCount);
                    var refX = new double?[stationCount];
                    var refY = new double?[stationCount];
                    if (it.EdgePoints.Count >= 2)
                    {
                        for (var s = 0; s < stationCount; s++)
                        {
                            var idx = Math.Clamp((int)Math.Round(s * (it.EdgePoints.Count - 1) / (double)Math.Max(1, stationCount - 1)), 0, it.EdgePoints.Count - 1);
                            refX[s] = it.EdgePoints[idx].X;
                            refY[s] = it.EdgePoints[idx].Y;
                        }
                    }
                    runCurves.Add((resDevs, resNgs, refX, refY));
                }
            }
        }
        else if (isCircular)
        {
            stationCount = 72; // Every 5 degrees around 0..355 deg
            sourceDesc = itemKind == MeasurementKind.Circularity ? "真圆度极角径向轮廓" : "圆轮廓极角径向偏离";
            if (latest is not null)
            {
                if (itemKind == MeasurementKind.Circularity && latest.HasUpperLimit && latest.UpperLimit > 0)
                {
                    hasTol = true;
                    lowerTol = -latest.UpperLimit * 0.5;
                    upperTol = latest.UpperLimit * 0.5;
                }
                else if ((latest.HasLowerLimit || latest.HasUpperLimit) && double.IsFinite(latest.Nominal))
                {
                    var scale = latest.MeasurementMode == "radius" ? 1.0 : 0.5;
                    hasTol = true;
                    lowerTol = latest.HasLowerLimit ? (latest.LowerLimit - latest.Nominal) * scale : double.NegativeInfinity;
                    upperTol = latest.HasUpperLimit ? (latest.UpperLimit - latest.Nominal) * scale : double.PositiveInfinity;
                }
            }

            foreach (var it in matched)
            {
                if (it.EdgePoints.Count < 6 || it.Geometry.Count == 0) continue;
                var center = it.Geometry[0];
                var polar = it.EdgePoints.Select(p =>
                {
                    var ang = Math.Atan2(center.Y - p.Y, p.X - center.X);
                    if (ang < 0) ang += Math.Tau;
                    return (Ang: ang, Dist: Hypot(p.X - center.X, p.Y - center.Y), Pt: p);
                }).OrderBy(x => x.Ang).ToList();

                var meanR = polar.Average(x => x.Dist);
                var pvPx = polar.Max(x => x.Dist) - polar.Min(x => x.Dist);
                var unitPerPx = 1.0;
                if (it.Kind == MeasurementKind.Circularity && it.Value is double cv && cv > 1e-9 && pvPx > 1e-9)
                    unitPerPx = cv / pvPx;
                else if (it.Kind is MeasurementKind.Circle or MeasurementKind.CombineCircle && it.Value is double dv && dv > 1e-9 && meanR > 1e-9)
                    unitPerPx = (it.MeasurementMode == "radius" ? dv : dv * 0.5) / meanR;
                else if (it.Kind == MeasurementKind.Arc && it.Value is double av && av > 1e-9 && meanR > 1e-9)
                    unitPerPx = av / meanR;

                var devs = new double[stationCount];
                var ngs = new bool[stationCount];
                var refX = new double?[stationCount];
                var refY = new double?[stationCount];
                var m = polar.Count;
                var cursor = 0;
                for (var s = 0; s < stationCount; s++)
                {
                    var theta = s * Math.Tau / stationCount;
                    while (cursor < m && polar[cursor].Ang < theta) cursor++;
                    var i1 = cursor % m;
                    var i0 = (i1 - 1 + m) % m;
                    var span = polar[i1].Ang - polar[i0].Ang;
                    if (span <= 0) span += Math.Tau;
                    var dt = theta - polar[i0].Ang;
                    if (dt < 0) dt += Math.Tau;
                    var t = span > 1e-12 ? Math.Clamp(dt / span, 0.0, 1.0) : 0.0;
                    var rInterp = polar[i0].Dist + (polar[i1].Dist - polar[i0].Dist) * t;
                    var dev = (rInterp - meanR) * unitPerPx;
                    devs[s] = dev;
                    ngs[s] = hasTol && (dev < lowerTol - 1e-12 || dev > upperTol + 1e-12);
                    refX[s] = center.X + rInterp * Math.Cos(theta);
                    refY[s] = center.Y - rInterp * Math.Sin(theta);
                }
                runCurves.Add((devs, ngs, refX, refY));
            }
        }
        else
        {
            stationCount = 60;
            sourceDesc = itemKind == MeasurementKind.Straightness ? "直线度沿线轮廓偏离" : "边缘轮廓沿线偏离";
            if (latest is not null && itemKind == MeasurementKind.Straightness && latest.HasUpperLimit && latest.UpperLimit > 0)
            {
                hasTol = true;
                lowerTol = -latest.UpperLimit * 0.5;
                upperTol = latest.UpperLimit * 0.5;
            }

            foreach (var it in matched)
            {
                if (it.EdgePoints.Count < 6) continue;
                ImagePoint a, b;
                if (it.Geometry.Count >= 2)
                {
                    a = it.Geometry[0];
                    b = it.Geometry[1];
                }
                else
                {
                    a = it.EdgePoints[0];
                    b = it.EdgePoints[^1];
                }
                var dx = b.X - a.X;
                var dy = b.Y - a.Y;
                var len = Hypot(dx, dy);
                if (len < 1e-9) continue;
                var ux = dx / len; var uy = dy / len;
                var nx = -uy; var ny = ux;

                var proj = it.EdgePoints.Select(p =>
                {
                    var rx = p.X - a.X; var ry = p.Y - a.Y;
                    var s = (rx * ux + ry * uy) / len;
                    var perp = rx * nx + ry * ny;
                    return (S: s, Perp: perp, Pt: p);
                }).OrderBy(x => x.S).ToList();

                var minS = proj[0].S;
                var maxS = proj[^1].S;
                var spanS = Math.Max(1e-6, maxS - minS);
                var pvPx = proj.Max(x => x.Perp) - proj.Min(x => x.Perp);
                var unitPerPx = 1.0;
                if (it.Kind == MeasurementKind.Straightness && it.Value is double sv && sv > 1e-9 && pvPx > 1e-9)
                    unitPerPx = sv / pvPx;
                else if (it.Kind is MeasurementKind.Line or MeasurementKind.CombineLine && it.Value is double lv && lv > 1e-9 && len > 1e-9)
                    unitPerPx = lv / len;

                var rawDevs = proj.Select(x => x.Perp * unitPerPx).ToArray();
                var resDevs = ResampleSeries(rawDevs, stationCount);
                var resNgs = new bool[stationCount];
                var refX = new double?[stationCount];
                var refY = new double?[stationCount];
                for (var s = 0; s < stationCount; s++)
                {
                    resNgs[s] = hasTol && (resDevs[s] < lowerTol - 1e-12 || resDevs[s] > upperTol + 1e-12);
                    var idx = Math.Clamp((int)Math.Round(s * (proj.Count - 1) / (double)(stationCount - 1)), 0, proj.Count - 1);
                    refX[s] = proj[idx].Pt.X;
                    refY[s] = proj[idx].Pt.Y;
                }
                _ = spanS;
                runCurves.Add((resDevs, resNgs, refX, refY));
            }
        }

        if (runCurves.Count == 0)
        {
            return new ProfileStatisticsResult
            {
                ProgramName = programName,
                ItemId = itemId,
                ItemName = itemName,
                ItemKind = itemKind,
                Unit = unit,
                SourceDescription = sourceDesc,
                TotalRuns = records.Count,
                ValidRuns = 0,
                SummaryNote = "所选记录无法提取有效的轮廓统计站位。"
            };
        }

        var nRuns = runCurves.Count;
        var stations = new ProfileStationStats[stationCount];
        var lastCurve = runCurves[^1];

        // Precompute run-index mean & variance for OLS time-axis drift slope
        var tMean = 0.5 * (nRuns - 1);
        double tVar = 0;
        for (var t = 0; t < nRuns; t++)
        {
            var dt = t - tMean;
            tVar += dt * dt;
        }

        for (var j = 0; j < stationCount; j++)
        {
            double sum = 0, mn = double.PositiveInfinity, mx = double.NegativeInfinity;
            double inTolSum = 0;
            var inTolCnt = 0;
            var ngCnt = 0;

            for (var t = 0; t < nRuns; t++)
            {
                var v = runCurves[t].Devs[j];
                sum += v;
                if (v < mn) mn = v;
                if (v > mx) mx = v;
                var isNg = runCurves[t].Ngs[j];
                if (isNg) ngCnt++;
                else { inTolSum += v; inTolCnt++; }
            }

            var mean = sum / nRuns;
            double withinTolMean;
            if (!hasTol)
                withinTolMean = mean;
            else if (inTolCnt > 0)
                withinTolMean = inTolSum / inTolCnt;
            else
                withinTolMean = Math.Clamp(mean, double.IsFinite(lowerTol) ? lowerTol : mean, double.IsFinite(upperTol) ? upperTol : mean);

            double sumSq = 0, cov = 0;
            for (var t = 0; t < nRuns; t++)
            {
                var diff = runCurves[t].Devs[j] - mean;
                sumSq += diff * diff;
                cov += (t - tMean) * diff;
            }
            var std = nRuns >= 2 ? Math.Sqrt(sumSq / (nRuns - 1)) : 0.0;
            var slope = nRuns >= 2 && tVar > 1e-12 ? cov / tVar : 0.0;
            var totalDrift = slope * Math.Max(0, nRuns - 1);

            double posVal;
            string posLbl;
            if (isCircular)
            {
                posVal = j * 360.0 / stationCount;
                posLbl = $"{posVal:0}°";
            }
            else if (useSamples)
            {
                posVal = j + 1;
                posLbl = $"#{j + 1}";
            }
            else
            {
                posVal = 100.0 * j / Math.Max(1, stationCount - 1);
                posLbl = $"{posVal:0}%";
            }

            stations[j] = new ProfileStationStats(
                j + 1, posVal, posLbl, nRuns, mean, mn, mx, withinTolMean,
                ngCnt, (double)ngCnt / nRuns, std, slope, totalDrift,
                lastCurve.RefX[j], lastCurve.RefY[j]);
        }

        var tolText = !hasTol
            ? "未设公差带（仅分布分析）"
            : (double.IsFinite(lowerTol), double.IsFinite(upperTol)) switch
            {
                (true, true) => $"公差带 [{lowerTol.ToString("0.####", CultureInfo.InvariantCulture)}, {upperTol.ToString("0.####", CultureInfo.InvariantCulture)}] {unit}",
                (false, true) => $"公差带 [≤ {upperTol.ToString("0.####", CultureInfo.InvariantCulture)}] {unit}",
                (true, false) => $"公差带 [≥ {lowerTol.ToString("0.####", CultureInfo.InvariantCulture)}] {unit}",
                _ => "未设公差带（仅分布分析）"
            };

        return new ProfileStatisticsResult
        {
            ProgramName = programName,
            ItemId = itemId,
            ItemName = itemName,
            ItemKind = itemKind,
            Unit = unit,
            SourceDescription = sourceDesc,
            TotalRuns = records.Count,
            ValidRuns = nRuns,
            HasTolerance = hasTol,
            LowerTolerance = hasTol && double.IsFinite(lowerTol) ? lowerTol : null,
            UpperTolerance = hasTol && double.IsFinite(upperTol) ? upperTol : null,
            Stations = stations,
            SummaryNote = $"{sourceDesc} · 有效 {nRuns}/{records.Count} 次 · {stationCount} 站位 · {tolText}"
        };
    }

    private static double Hypot(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);

    private static double[] ResampleSeries(double[] source, int targetCount)
    {
        if (source.Length == targetCount) return (double[])source.Clone();
        var dst = new double[targetCount];
        if (source.Length == 1)
        {
            Array.Fill(dst, source[0]);
            return dst;
        }
        var denom = Math.Max(1, targetCount - 1);
        for (var i = 0; i < targetCount; i++)
        {
            var pos = i * (source.Length - 1) / (double)denom;
            var i0 = (int)Math.Floor(pos);
            var i1 = Math.Min(source.Length - 1, i0 + 1);
            var t = pos - i0;
            dst[i] = source[i0] + (source[i1] - source[i0]) * t;
        }
        return dst;
    }

    private static bool[] ResampleFlags(bool[] source, int targetCount)
    {
        if (source.Length == targetCount) return (bool[])source.Clone();
        var dst = new bool[targetCount];
        var denom = Math.Max(1, targetCount - 1);
        for (var i = 0; i < targetCount; i++)
        {
            var idx = Math.Clamp((int)Math.Round(i * (source.Length - 1) / (double)denom), 0, source.Length - 1);
            dst[i] = source[idx];
        }
        return dst;
    }

    public static StatisticsSeries Analyze(IReadOnlyList<ProductionRecord> records, string? itemId = null, int binCount = 10)
    {
        if (binCount is < 1 or > 100) throw new ArgumentException("直方图分割数必须为1～100。");
        if (records.Select(r => r.Run.ProgramName).Distinct(StringComparer.Ordinal).Count() > 1) throw new ArgumentException("请先选定一个测量程序。");
        if (string.IsNullOrEmpty(itemId))
        {
            var ok = records.Count(r => r.Run.Verdict == "OK"); var ng = records.Count(r => r.Run.Verdict == "NG"); var cumulativeOk = 0;
            var points = records.Select((r, index) => { if (r.Run.Verdict == "OK") cumulativeOk++; return new StatisticsPoint(index + 1, r.Run.Timestamp, r.Run.ImagePath, null, "%", r.Run.Verdict, null, null, r.Run.Message, 100d * cumulativeOk / (index + 1), r.Run.LotNumber ?? "", r.Run.SerialNumber ?? "", r.Run.OperatorName ?? "", r.MachineId ?? "", r.FilePath); }).ToArray();
            return new StatisticsSeries
            {
                ProgramName = records.FirstOrDefault()?.Run.ProgramName ?? "", Total = records.Count, Valid = ok + ng, Failed = records.Count - ok - ng, Ok = ok, Ng = ng, Unit = "%", Points = points,
                Histogram = [new("OK", 0, 1, ok), new("NG", 1, 2, ng), new("未测出", 2, 3, records.Count - ok - ng)], CapabilityNote = "整体显示计数与累计合格率，能力指数请选单个测量项目。"
            };
        }
        var rowsList = new List<(ProductionRecord Record, int WpIndex, ItemResult? Item)>(records.Count);
        foreach (var rec in records)
        {
            if (rec.Run.Workpieces is { Count: > 1 } wps)
            {
                var isMixedModel = wps.Select(w => w.ProgramName ?? "").Distinct(StringComparer.Ordinal).Count() > 1;
                foreach (var wp in wps)
                {
                    var found = wp.Items.FirstOrDefault(i => i.ItemId == itemId);
                    if (found is null && isMixedModel) continue;
                    rowsList.Add((rec, wp.Index, found));
                }
            }
            else
            {
                rowsList.Add((rec, 0, rec.Run.Items.FirstOrDefault(i => i.ItemId == itemId)));
            }
        }
        var rows = rowsList.ToArray();
        var present = rows.Where(p => p.Item is not null).Select(p => p.Item!).ToArray();
        var values = present.Where(i => i.Value is { } v && double.IsFinite(v) && i.Verdict != "未测出").ToArray();
        var successful = present.Where(i => i.Verdict != "未测出" && (i.Value is { } v && double.IsFinite(v) || i.IsReference && i.Geometry.Count > 0)).ToArray();
        var units = present.Select(i => i.Unit ?? "").Distinct(StringComparer.Ordinal).ToArray();
        var sameUnit = units.Length == 1 && (!string.IsNullOrWhiteSpace(units[0]) || present.All(i => i.Kind == MeasurementKind.Calculation));
        var nums = values.Select(i => i.Value!.Value).ToArray();
        double? mean = sameUnit && nums.Length > 0 ? nums.Average() : null;
        double? std = sameUnit && nums.Length >= 2 ? Math.Sqrt(nums.Sum(v => Math.Pow(v - mean!.Value, 2)) / (nums.Length - 1)) : null;
        var hasLower = present.Length > 0 && present.All(i => i.HasLowerLimit && double.IsFinite(i.LowerLimit));
        var hasUpper = present.Length > 0 && present.All(i => i.HasUpperLimit && double.IsFinite(i.UpperLimit));
        var validSpecs = (hasLower && hasUpper && present.All(i => double.IsFinite(i.Nominal) && i.LowerLimit < i.UpperLimit))
            || (hasUpper && !hasLower && present.All(i => double.IsFinite(i.Nominal)))
            || (hasLower && !hasUpper && present.All(i => double.IsFinite(i.Nominal)));
        var sameSpec = present.Select(i => (i.Nominal, i.HasLowerLimit, i.HasUpperLimit, i.HasLowerLimit ? i.LowerLimit : 0d, i.HasUpperLimit ? i.UpperLimit : 0d, i.Kind, i.MeasurementMode, i.EvaluatesEachSample)).Distinct().Count() == 1;
        var referenceOnly = present.Any(i => i.IsReference || (i.Message ?? "").Contains("不作实体边长", StringComparison.Ordinal));
        var localCriteria = present.Any(i => i.EvaluatesEachSample);
        var isOneSided = hasLower != hasUpper;
        var note = !sameUnit ? "单位不一致，不合并数值统计和能力计算。"
            : !validSpecs ? "未提供有效公差规格，不计算能力指数。"
            : !sameSpec ? "所选记录的设计值、规格或测量方式发生变化，不合并计算能力。"
            : referenceOnly ? "该项为参考要素或不参与公差；无标量时不计算数值统计，不计算能力指数。"
            : localCriteria ? "此项目包含逐段判定；趋势值是每件均值，不以均值分布代替局部尺寸计算Cp/Cpk。"
            : nums.Length < 2 ? "有效测量值不足2个，不计算标准差和能力指数。"
            : std is null || std <= 0 ? "样本标准差为0，不计算能力指数。"
            : !hasLower ? "单边上限公差：Cpk 按 Cpu = (USL − 均值)/(3s) 计算（无双边 Cp）；仅作参考。"
            : !hasUpper ? "单边下限公差：Cpk 按 Cpl = (均值 − LSL)/(3s) 计算（无双边 Cp）；仅作参考。"
            : "Cp/Cpk 采用样本标准差 s（n−1）；仅作参考，未确认过程稳定性或分布假设。";
        var capability = sameUnit && validSpecs && sameSpec && !referenceOnly && !localCriteria && nums.Length >= 2 && std is > 0;
        var first = present.FirstOrDefault();
        var points2 = rows.Select((p, index) =>
        {
            var baseMsg = p.Item?.Message ?? "该次记录缺少此项目";
            var msg = p.WpIndex > 0 ? $"[#{p.WpIndex}] " + baseMsg : baseMsg;
            return new StatisticsPoint(index + 1, p.Record.Run.Timestamp, p.Record.Run.ImagePath,
                p.Item?.Value is { } v && double.IsFinite(v) && p.Item.Verdict != "未测出" ? v : null, p.Item?.Unit ?? "", p.Item?.Verdict ?? "未测出",
                p.Item is { HasLowerLimit: true } ? p.Item.LowerLimit : null, p.Item is { HasUpperLimit: true } ? p.Item.UpperLimit : null,
                msg,
                sameUnit && p.Item?.Value is { } tv && double.IsFinite(tv) && p.Item.Verdict != "未测出" ? tv : null,
                p.Record.Run.LotNumber ?? "", p.Record.Run.SerialNumber ?? "", p.Record.Run.OperatorName ?? "", p.Record.MachineId ?? "", p.Record.FilePath, p.WpIndex);
        }).ToArray();
        double? cp = capability && !isOneSided ? (first!.UpperLimit - first.LowerLimit) / (6 * std!.Value) : null;
        double? cpk = !capability ? null
            : hasLower && hasUpper ? Math.Min(first!.UpperLimit - mean!.Value, mean.Value - first.LowerLimit) / (3 * std!.Value)
            : hasUpper ? (first!.UpperLimit - mean!.Value) / (3 * std!.Value)
            : (mean!.Value - first!.LowerLimit) / (3 * std!.Value);
        return new StatisticsSeries
        {
            ProgramName = records.FirstOrDefault()?.Run.ProgramName ?? "", ItemId = itemId, ItemName = present.LastOrDefault()?.Name ?? itemId, Unit = sameUnit ? units[0] : "混合单位", Total = rows.Length, Valid = successful.Length, NumericCount = nums.Length, Failed = rows.Length - successful.Length, Ok = successful.Count(i => i.Verdict == "OK"), Ng = successful.Count(i => i.Verdict == "NG"),
            Mean = mean, Minimum = sameUnit && nums.Length > 0 ? nums.Min() : null, Maximum = sameUnit && nums.Length > 0 ? nums.Max() : null, SampleStandardDeviation = std,
            Nominal = sameSpec ? first?.Nominal : null, LowerLimit = sameSpec && validSpecs && hasLower ? first?.LowerLimit : null, UpperLimit = sameSpec && validSpecs && hasUpper ? first?.UpperLimit : null,
            Cp = cp, Cpk = cpk,
            CapabilityNote = note, Points = points2, Histogram = sameUnit ? BuildHistogram(nums, binCount) : []
        };
    }

    private static IReadOnlyList<HistogramBin> BuildHistogram(double[] values, int count)
    {
        if (values.Length == 0) return [];
        var min = values.Min(); var max = values.Max();
        if (min == max) return [new(min.ToString("0.####", CultureInfo.InvariantCulture), min, max, values.Length)];
        var width = (max - min) / count; var counts = new int[count];
        foreach (var value in values) counts[Math.Min(count - 1, (int)((value - min) / width))]++;
        return Enumerable.Range(0, count).Select(i => new HistogramBin($"{min + i * width:0.###}–{min + (i + 1) * width:0.###}", min + i * width, min + (i + 1) * width, counts[i])).ToArray();
    }

    public static IReadOnlyList<StatisticsSeries> AnalyzeAllItems(IReadOnlyList<ProductionRecord> records, int binCount = 10) =>
        Items(records).Select(item => Analyze(records, item.Id, binCount)).ToArray();

    public static void ExportAllItemsCsv(IReadOnlyList<StatisticsSeries> seriesList, string path)
    {
        static string E(string? text) => "\"" + (text ?? "").Replace("\"", "\"\"") + "\"";
        static string N(double? v) => v?.ToString("G15", CultureInfo.InvariantCulture) ?? "";
        var b = new StringBuilder("程序,测量项目,单位,总数,有效,未测出,OK,NG,均值,样本标准差s,最小值,最大值,设计值,下限,上限,Cp(参考),Cpk(参考),能力说明\r\n");
        foreach (var s in seriesList)
            b.AppendLine(string.Join(",", E(s.ProgramName), E(s.ItemName), E(s.Unit), s.Total, s.Valid, s.Failed, s.Ok, s.Ng, N(s.Mean), N(s.SampleStandardDeviation), N(s.Minimum), N(s.Maximum), N(s.Nominal), N(s.LowerLimit), N(s.UpperLimit), N(s.Cp), N(s.Cpk), E(s.CapabilityNote)));
        File.WriteAllText(path, b.ToString(), new UTF8Encoding(true));
    }

    public static void ExportCsv(StatisticsSeries s, string path)
    {
        static string E(string? text) => "\"" + (text ?? "").Replace("\"", "\"\"") + "\"";
        static string N(double? v) => v?.ToString("G17", CultureInfo.InvariantCulture) ?? "";
        var b = new StringBuilder("程序,项目,单位,总数,有效,失败,OK,NG,均值,最小值,最大值,样本标准差s,Cp,Cpk,能力说明\r\n");
        b.AppendLine(string.Join(",", E(s.ProgramName), E(s.ItemName), E(s.Unit), s.Total, s.Valid, s.Failed, s.Ok, s.Ng, N(s.Mean), N(s.Minimum), N(s.Maximum), N(s.SampleStandardDeviation), N(s.Cp), N(s.Cpk), E(s.CapabilityNote)));
        b.AppendLine(); b.AppendLine("序号,时间,批号,串行计数,担当者,图像,测量值,单位,下限,上限,判定,说明");
        foreach (var p in s.Points) b.AppendLine(string.Join(",", p.Sequence, E(p.Timestamp.ToString("O")), E(p.LotNumber), E(p.SerialNumber), E(p.OperatorName), E(p.ImagePath), N(p.Value), E(p.Unit), N(p.LowerLimit), N(p.UpperLimit), E(p.Verdict), E(p.Message)));
        File.WriteAllText(path, b.ToString(), new UTF8Encoding(true));
    }
}
