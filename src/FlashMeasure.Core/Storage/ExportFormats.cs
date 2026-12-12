using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using FlashMeasure.Core.Localization;

namespace FlashMeasure.Core;

/// <summary>Pure .NET 8 OpenXML (.xlsx) report exporter, custom Excel template filler, and Q-DAS (.dfq) SPC exporter.</summary>
public static class ExportFormats
{
    private static string X(string? s) => SecurityElement.Escape(s ?? "") ?? "";
    private static string N(double? v, int decimals = 4) => v is { } d && double.IsFinite(d)
        ? d.ToString("0." + new string('#', Math.Clamp(decimals, 1, 6)), CultureInfo.InvariantCulture) : "—";

    /// <summary>Writes a standalone styled Excel (.xlsx) inspection report using pure OpenXML Zip packaging.</summary>
    public static void WriteXlsxReport(RunResult result, string path, SingleReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        options ??= new SingleReportOptions();
        var lang = string.IsNullOrWhiteSpace(options.Language) ? LocalizationManager.CurrentLanguage : options.Language;
        string T(string key) => LocalizationManager.T(key, lang);
        string DispV(string v) => LocalizationManager.VerdictDisplay(v, false, lang);

        var dec = Math.Clamp(options.LengthDecimals, 1, 6);
        var overall = result.Verdict == "OK" && result.HasWarning ? "警告OK" : result.Verdict;
        var rows = new List<(string[] Cells, int[] Styles)>();

        rows.Add(([options.Title, "", "", "", "", "", "", ""], [1, 1, 1, 1, 1, 1, 1, 1]));
        rows.Add(([T("report.field.company"), options.CompanyName, T("report.field.program"), result.ProgramName, T("report.field.verdict"), DispV(overall), T("report.field.elapsed_ms"), N(result.ElapsedMilliseconds, 1)], [2, 0, 2, 0, 2, VerdictStyle(overall), 2, 0]));
        rows.Add(([T("report.field.timestamp"), result.Timestamp.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss"), T("report.field.lot"), string.IsNullOrEmpty(options.LotNumber) ? result.LotNumber : options.LotNumber, T("report.field.serial"), string.IsNullOrEmpty(options.SerialNumber) ? result.SerialNumber : options.SerialNumber, T("report.field.operator"), string.IsNullOrEmpty(options.OperatorName) ? result.OperatorName : options.OperatorName], [2, 0, 2, 0, 2, 0, 2, 0]));
        if (!string.IsNullOrWhiteSpace(result.RecognizedModelName) || result.SkippedIncompleteWorkpieces > 0 || !string.IsNullOrWhiteSpace(options.Remarks))
            rows.Add(([T("report.field.model"), result.RecognizedModelName, T("report.field.skipped_short"), result.SkippedIncompleteWorkpieces.ToString(), T("report.field.remarks"), options.Remarks, T("report.field.image_file"), Path.GetFileName(result.ImagePath)], [2, 0, 2, 0, 2, 0, 2, 0]));
        if (result.Provenance is { } prov)
        {
            var sdkVer = string.IsNullOrWhiteSpace(prov.SdkSourceCommit) ? prov.SdkApiVersion : $"{prov.SdkApiVersion}@{ProvenanceTracker.Short(prov.SdkSourceCommit, 9)}";
            rows.Add((["软件/SDK版本", $"v{prov.AppVersion} / {sdkVer}", "程序摘要", ProvenanceTracker.Short(prov.ProgramSha256, 16), "公差摘要", ProvenanceTracker.Short(prov.ToleranceSha256, 16), "标定摘要", $"{prov.CalibrationMethod}/{ProvenanceTracker.Short(prov.CalibrationSha256, 12)}"], [2, 0, 2, 0, 2, 0, 2, 0]));
        }
        byte[]? embedPng = null;
        if (options.IncludeImage)
        {
            if (options.UseAnnotatedImage && options.AnnotatedImagePng is { Length: > 0 } ap)
                embedPng = ap;
            else
            {
                var imgPath = options.ImagePath ?? result.ImagePath;
                if (!string.IsNullOrWhiteSpace(imgPath) && File.Exists(imgPath) &&
                    imgPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    try { var fi = new FileInfo(imgPath); if (fi.Length is > 32 and < 12 * 1024 * 1024) embedPng = File.ReadAllBytes(imgPath); }
                    catch { }
                }
                else if (options.AnnotatedImagePng is { Length: > 0 } convertedPng)
                {
                    embedPng = convertedPng;
                }
            }
        }

        int imageAnchorRow = -1;
        if (embedPng is { Length: > 24 })
        {
            var imgCap = !string.IsNullOrWhiteSpace(options.ImageCaption) ? options.ImageCaption : T("report.caption.annotated");
            rows.Add(([imgCap, "", "", "", "", "", "", ""], [2, 2, 2, 2, 2, 2, 2, 2]));
            imageAnchorRow = rows.Count; // 0-based row right below caption
            for (var r = 0; r < 16; r++) rows.Add(([""], [0]));
        }

        rows.Add(([""], [0]));
        var headers = new List<string> { T("report.col.item"), T("report.col.measured"), T("report.col.unit") };
        var widths = new List<double> { 26, 13, 8 };
        if (options.ShowNominal) { headers.Add(T("report.col.nominal")); widths.Add(12); }
        if (options.ShowLimits) { headers.Add(T("report.col.lower")); widths.Add(12); headers.Add(T("report.col.upper")); widths.Add(12); }
        headers.Add(T("report.col.verdict")); widths.Add(10);
        if (options.ShowMethod) { headers.Add(T("report.col.method")); widths.Add(48); }
        rows.Add((headers.ToArray(), Enumerable.Repeat(3, headers.Count).ToArray()));

        IEnumerable<(ItemResult Item, string Prefix)> source = result.Workpieces.Count > 1
            ? result.Workpieces.SelectMany(wp => wp.Items.Select(it => (it, $"[#{wp.Index}{(string.IsNullOrWhiteSpace(wp.ProgramName) ? "" : " " + wp.ProgramName)}] ")))
            : result.Items.Select(it => (it, ""));

        foreach (var (it, prefix) in source)
        {
            if (options.VisibleOnly && !it.Visible) continue;
            var isRef = SingleMeasurementReport.IsReference(it);
            var verdict = SingleMeasurementReport.VerdictText(it);
            var measTxt = SingleMeasurementReport.MeasurementText(it, dec);
            if (measTxt == "要素已生成") measTxt = T("verdict.ref_short");
            var detail = string.IsNullOrWhiteSpace(it.EvaluationMethod) ? it.Message : string.IsNullOrWhiteSpace(it.Message) ? it.EvaluationMethod : $"【{it.EvaluationMethod}】{it.Message}";
            var cells = new List<string> { prefix + it.Name, measTxt, it.Unit };
            var styles = new List<int> { 0, 0, 0 };
            if (options.ShowNominal) { cells.Add(isRef ? "—" : N(it.Nominal, dec)); styles.Add(0); }
            if (options.ShowLimits) { cells.Add(isRef || !it.HasLowerLimit ? "—" : N(it.LowerLimit, dec)); styles.Add(0); cells.Add(isRef || !it.HasUpperLimit ? "—" : N(it.UpperLimit, dec)); styles.Add(0); }
            cells.Add(DispV(verdict)); styles.Add(VerdictStyle(verdict));
            if (options.ShowMethod) { cells.Add(detail); styles.Add(0); }
            rows.Add((cells.ToArray(), styles.ToArray()));
        }

        while (widths.Count < 8) widths.Add(14);
        WriteSimpleWorkbook(path, T("report.sheet.inspection"), rows, widths.ToArray(), embedPng, imageAnchorRow);
    }

    /// <summary>Writes a standalone Excel (.xlsx) SPC statistics workbook.</summary>
    public static void WriteStatisticsXlsx(StatisticsSeries s, string path)
    {
        ArgumentNullException.ThrowIfNull(s);
        var rows = new List<(string[] Cells, int[] Styles)>
        {
            ([$"{s.ProgramName} — {s.ItemName} 统计分析报告", "", "", "", "", "", "", ""], [1, 1, 1, 1, 1, 1, 1, 1]),
            (["总样本数", s.Total.ToString(), "合格数 OK", s.Ok.ToString(), "不合格 NG", s.Ng.ToString(), "未测出", s.Failed.ToString()], [2, 0, 2, 4, 2, 5, 2, 0]),
            (["均值 Mean", N(s.Mean, 4), "标准差 s", N(s.SampleStandardDeviation, 4), "Cp(参考)", N(s.Cp, 3), "Cpk(参考)", N(s.Cpk, 3)], [2, 0, 2, 0, 2, 0, 2, 0]),
            (["设计值", N(s.Nominal, 4), "下限", N(s.LowerLimit, 4), "上限", N(s.UpperLimit, 4), "单位", s.Unit], [2, 0, 2, 0, 2, 0, 2, 0]),
            ([""], [0]),
            (["序号", "时间", "批号", "串行", "担当者", "测量值", "单位", "判定"], [3, 3, 3, 3, 3, 3, 3, 3])
        };
        foreach (var p in s.Points)
        {
            rows.Add(([
                p.Sequence.ToString(),
                p.Timestamp.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss"),
                p.LotNumber, p.SerialNumber, p.OperatorName,
                N(p.Value, 5), p.Unit, p.Verdict
            ], [0, 0, 0, 0, 0, 0, 0, VerdictStyle(p.Verdict)]));
        }
        WriteSimpleWorkbook(path, "统计分析", rows, [10, 21, 15, 12, 12, 14, 10, 12]);
    }

    /// <summary>Creates a sample custom Excel template (.xlsx) with placeholders that factory engineers can re-style in Excel.</summary>
    public static void WriteSampleXlsxTemplate(string path)
    {
        var rows = new List<(string[] Cells, int[] Styles)>
        {
            (["{{COMPANY}} — 尺寸检验单模板", "", "", "", "", "", ""], [1, 1, 1, 1, 1, 1, 1]),
            (["程序名称", "{{PROGRAM}}", "检验日期", "{{DATE}}", "综合判定", "{{VERDICT}}", ""], [2, 0, 2, 0, 2, 0, 0]),
            (["批号", "{{LOT}}", "串行计数", "{{SERIAL}}", "担当者", "{{OPERATOR}}", ""], [2, 0, 2, 0, 2, 0, 0]),
            (["备注", "{{REMARKS}}", "", "", "", "", ""], [2, 0, 0, 0, 0, 0, 0]),
            ([""], [0]),
            (["序号", "检验项目", "设计值", "下限", "上限", "实测值", "判定"], [3, 3, 3, 3, 3, 3, 3])
        };
        for (var i = 1; i <= 12; i++)
            rows.Add(([i.ToString(), $"{{{{ITEM_{i}_NAME}}}}", $"{{{{ITEM_{i}_NOMINAL}}}}", $"{{{{ITEM_{i}_LOWER}}}}", $"{{{{ITEM_{i}_UPPER}}}}", $"{{{{ITEM_{i}_VALUE}}}}", $"{{{{ITEM_{i}_VERDICT}}}}"], [0, 0, 0, 0, 0, 0, 0]));
        WriteSimpleWorkbook(path, "检验单", rows, [8, 24, 12, 12, 12, 14, 10]);
    }

    /// <summary>Fills an existing customer Excel template (.xlsx) by replacing {{PLACEHOLDER}} tokens while preserving all workbook formatting.</summary>
    public static void FillXlsxTemplate(string templatePath, RunResult result, string outputPath, SingleReportOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(templatePath) || !File.Exists(templatePath))
            throw new FileNotFoundException("Excel 模板文件不存在。", templatePath);
        ArgumentNullException.ThrowIfNull(result);
        options ??= new SingleReportOptions();
        var dec = Math.Clamp(options.LengthDecimals, 1, 6);
        var overall = result.Verdict == "OK" && result.HasWarning ? "警告OK" : result.Verdict;

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["{{TITLE}}"] = options.Title,
            ["{{COMPANY}}"] = options.CompanyName,
            ["{{PROGRAM}}"] = result.ProgramName,
            ["{{DATE}}"] = result.Timestamp.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss"),
            ["{{VERDICT}}"] = overall,
            ["{{LOT}}"] = string.IsNullOrEmpty(options.LotNumber) ? result.LotNumber : options.LotNumber,
            ["{{SERIAL}}"] = string.IsNullOrEmpty(options.SerialNumber) ? result.SerialNumber : options.SerialNumber,
            ["{{OPERATOR}}"] = string.IsNullOrEmpty(options.OperatorName) ? result.OperatorName : options.OperatorName,
            ["{{REMARKS}}"] = options.Remarks,
            ["{{IMAGE}}"] = Path.GetFileName(result.ImagePath),
            ["{{MODEL}}"] = result.RecognizedModelName
        };

        var items = result.Workpieces.Count > 1
            ? result.Workpieces.SelectMany(w => w.Items.Select(it => (Item: it, Prefix: $"[#{w.Index}{(string.IsNullOrWhiteSpace(w.ProgramName) ? "" : " " + w.ProgramName)}] "))).ToList()
            : result.Items.Select(it => (Item: it, Prefix: "")).ToList();
        if (options.VisibleOnly)
            items = items.Where(x => x.Item.Visible).ToList();
        for (var i = 0; i < items.Count; i++)
        {
            var (it, prefix) = items[i];
            var idx = i + 1;
            var isRef = SingleMeasurementReport.IsReference(it);
            var valText = SingleMeasurementReport.MeasurementText(it, dec);
            var vText = SingleMeasurementReport.VerdictText(it);
            var dispName = prefix + it.Name;
            map[$"{{{{ITEM_{idx}_NAME}}}}"] = dispName;
            map[$"{{{{ITEM_{idx}_VALUE}}}}"] = valText;
            map[$"{{{{ITEM_{idx}_UNIT}}}}"] = it.Unit;
            map[$"{{{{ITEM_{idx}_NOMINAL}}}}"] = isRef ? "—" : N(it.Nominal, dec);
            map[$"{{{{ITEM_{idx}_LOWER}}}}"] = isRef || !it.HasLowerLimit ? "—" : N(it.LowerLimit, dec);
            map[$"{{{{ITEM_{idx}_UPPER}}}}"] = isRef || !it.HasUpperLimit ? "—" : N(it.UpperLimit, dec);
            map[$"{{{{ITEM_{idx}_VERDICT}}}}"] = vText;
            map[$"{{{{ITEM_{idx}_METHOD}}}}"] = it.EvaluationMethod;
            map[$"{{{{ITEM:{dispName}}}}}"] = valText;
            map[$"{{{{VERDICT:{dispName}}}}}"] = vText;
            map.TryAdd($"{{{{ITEM:{it.Name}}}}}", valText);
            map.TryAdd($"{{{{VERDICT:{it.Name}}}}}", vText);
        }
        for (var k = items.Count + 1; k <= 60; k++)
        {
            map[$"{{{{ITEM_{k}_NAME}}}}"] = "";
            map[$"{{{{ITEM_{k}_VALUE}}}}"] = "";
            map[$"{{{{ITEM_{k}_UNIT}}}}"] = "";
            map[$"{{{{ITEM_{k}_NOMINAL}}}}"] = "";
            map[$"{{{{ITEM_{k}_LOWER}}}}"] = "";
            map[$"{{{{ITEM_{k}_UPPER}}}}"] = "";
            map[$"{{{{ITEM_{k}_VERDICT}}}}"] = "";
            map[$"{{{{ITEM_{k}_METHOD}}}}"] = "";
        }

        outputPath = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var temp = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var srcZip = ZipFile.OpenRead(templatePath))
            using (var dstZip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                foreach (var entry in srcZip.Entries)
                {
                    var outEntry = dstZip.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                    var isTargetXml = entry.FullName.Equals("xl/sharedStrings.xml", StringComparison.OrdinalIgnoreCase)
                                   || (entry.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase)
                                       && entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
                    if (isTargetXml)
                    {
                        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                        var xml = reader.ReadToEnd();
                        xml = Regex.Replace(xml, @"\{\{[^{}]+\}\}", m =>
                        {
                            var rawKey = m.Value;
                            if (map.TryGetValue(rawKey, out var direct)) return X(direct);
                            var decoded = WebUtility.HtmlDecode(rawKey);
                            return map.TryGetValue(decoded, out var decVal) ? X(decVal) : rawKey;
                        });
                        using var writer = new StreamWriter(outEntry.Open(), new UTF8Encoding(false));
                        writer.Write(xml);
                    }
                    else
                    {
                        using var srcStream = entry.Open();
                        using var dstStream = outEntry.Open();
                        srcStream.CopyTo(dstStream);
                    }
                }
            }
            File.Move(temp, outputPath, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    /// <summary>Writes standard Q-DAS ASCII (.dfq) file for a single measurement cycle (or multi-workpiece batch).</summary>
    public static void WriteQdasDfq(RunResult result, string path, SingleReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        var lot = !string.IsNullOrWhiteSpace(options?.LotNumber) ? options.LotNumber : result.LotNumber;
        var oper = !string.IsNullOrWhiteSpace(options?.OperatorName) ? options.OperatorName : result.OperatorName;
        var serial = !string.IsNullOrWhiteSpace(options?.SerialNumber) ? options.SerialNumber : result.SerialNumber;
        var allSourceItems = result.Workpieces.Count > 1
            ? result.Workpieces.SelectMany(w => w.Items)
            : result.Items;
        var seenItemIds = new HashSet<string>(StringComparer.Ordinal);
        var scalarItems = new List<ItemResult>();
        foreach (var it in allSourceItems)
        {
            if (!it.Visible || SingleMeasurementReport.IsReference(it)) continue;
            if (seenItemIds.Add(it.ItemId)) scalarItems.Add(it);
        }
        if (scalarItems.Count == 0) throw new InvalidOperationException("当前结果没有可导出至 Q-DAS 的数值测量项目。");
        var sb = new StringBuilder();
        sb.AppendLine($"K0100 {scalarItems.Count}");
        sb.AppendLine($"K1001 {CleanQdas(result.ProgramName)}");
        sb.AppendLine($"K1002 FlashMeasure Inspection");
        for (var idx = 0; idx < scalarItems.Count; idx++)
        {
            var c = idx + 1;
            var it = scalarItems[idx];
            sb.AppendLine($"K2001/{c} {c}");
            sb.AppendLine($"K2002/{c} {CleanQdas(it.Name)}");
            if (double.IsFinite(it.Nominal)) sb.AppendLine($"K2101/{c} {it.Nominal.ToString("G15", CultureInfo.InvariantCulture)}");
            if (it.HasLowerLimit && double.IsFinite(it.LowerLimit)) sb.AppendLine($"K2110/{c} {it.LowerLimit.ToString("G15", CultureInfo.InvariantCulture)}");
            if (it.HasUpperLimit && double.IsFinite(it.UpperLimit)) sb.AppendLine($"K2111/{c} {it.UpperLimit.ToString("G15", CultureInfo.InvariantCulture)}");
            sb.AppendLine($"K2142/{c} {CleanQdas(it.Unit)}");
        }
        var ts = result.Timestamp.ToOffset(TimeSpan.FromHours(8)).ToString("dd.MM.yyyy/HH:mm:ss", CultureInfo.InvariantCulture);
        var batches = result.Workpieces.Count > 1 ? result.Workpieces.Select(w => w.Items).ToList() : [result.Items];
        foreach (var batch in batches)
        {
            for (var idx = 0; idx < scalarItems.Count; idx++)
            {
                var c = idx + 1;
                var match = batch.FirstOrDefault(x => x.ItemId == scalarItems[idx].ItemId);
                if (match?.Value is double val && double.IsFinite(val))
                {
                    sb.AppendLine($"K0001/{c} {val.ToString("G15", CultureInfo.InvariantCulture)}");
                    sb.AppendLine($"K0002/{c} 0");
                }
                else
                {
                    sb.AppendLine($"K0002/{c} 256"); // Q-DAS missing/failed attribute
                }
                sb.AppendLine($"K0004/{c} {ts}");
                if (!string.IsNullOrWhiteSpace(lot)) sb.AppendLine($"K0006/{c} {CleanQdas(lot)}");
                if (!string.IsNullOrWhiteSpace(oper)) sb.AppendLine($"K0008/{c} {CleanQdas(oper)}");
                if (!string.IsNullOrWhiteSpace(serial)) sb.AppendLine($"K0014/{c} {CleanQdas(serial)}");
            }
        }
        WriteAtomic(path, sb.ToString());
    }

    /// <summary>Writes standard Q-DAS ASCII (.dfq) file for a StatisticsSeries extract.</summary>
    public static void WriteStatisticsQdasDfq(StatisticsSeries s, string path)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Total == 0 || s.IsOverall) throw new InvalidOperationException("Q-DAS (.dfq) 导出请选择具体的单个测量项目（非整体汇总）。");
        var sb = new StringBuilder();
        sb.AppendLine("K0100 1");
        sb.AppendLine($"K1001 {CleanQdas(s.ProgramName)}");
        sb.AppendLine("K2001/1 1");
        sb.AppendLine($"K2002/1 {CleanQdas(s.ItemName)}");
        if (s.Nominal is double nom) sb.AppendLine($"K2101/1 {nom.ToString("G15", CultureInfo.InvariantCulture)}");
        if (s.LowerLimit is double lsl) sb.AppendLine($"K2110/1 {lsl.ToString("G15", CultureInfo.InvariantCulture)}");
        if (s.UpperLimit is double usl) sb.AppendLine($"K2111/1 {usl.ToString("G15", CultureInfo.InvariantCulture)}");
        sb.AppendLine($"K2142/1 {CleanQdas(s.Unit)}");
        foreach (var p in s.Points)
        {
            if (p.Value is double val && double.IsFinite(val))
            {
                sb.AppendLine($"K0001/1 {val.ToString("G15", CultureInfo.InvariantCulture)}");
                sb.AppendLine("K0002/1 0");
            }
            else sb.AppendLine("K0002/1 256");
            sb.AppendLine($"K0004/1 {p.Timestamp.ToOffset(TimeSpan.FromHours(8)).ToString("dd.MM.yyyy/HH:mm:ss", CultureInfo.InvariantCulture)}");
            if (!string.IsNullOrWhiteSpace(p.LotNumber)) sb.AppendLine($"K0006/1 {CleanQdas(p.LotNumber)}");
            if (!string.IsNullOrWhiteSpace(p.OperatorName)) sb.AppendLine($"K0008/1 {CleanQdas(p.OperatorName)}");
            if (!string.IsNullOrWhiteSpace(p.SerialNumber)) sb.AppendLine($"K0014/1 {CleanQdas(p.SerialNumber)}");
        }
        WriteAtomic(path, sb.ToString());
    }

    private static string CleanQdas(string? text) => (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
    private static int VerdictStyle(string? v) => v == "OK" ? 4 : v == "警告OK" ? 6 : v == "NG" ? 5 : 0;

    private static void WriteAtomic(string path, string content)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".new";
        try { File.WriteAllText(tmp, content, new UTF8Encoding(false)); File.Move(tmp, path, true); }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    private static string ColRef(int colIndex)
    {
        var sb = new StringBuilder();
        var n = colIndex + 1;
        while (n > 0) { var rem = (n - 1) % 26; sb.Insert(0, (char)('A' + rem)); n = (n - 1) / 26; }
        return sb.ToString();
    }

    private static (int Width, int Height) ReadPngSize(byte[] png)
    {
        if (png.Length >= 24 && png[0] == 0x89 && png[1] == 0x50 && png[2] == 0x4E && png[3] == 0x47)
        {
            var w = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
            var h = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
            if (w > 0 && h > 0) return (w, h);
        }
        return (640, 480);
    }

    private static void WriteSimpleWorkbook(string path, string sheetName, List<(string[] Cells, int[] Styles)> rows, double[] colWidths, byte[]? embeddedImagePng = null, int imageAnchorRow = -1)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var hasImage = embeddedImagePng is { Length: > 24 } && imageAnchorRow >= 0;
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                var contentTypes = hasImage
                    ? """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Default Extension="png" ContentType="image/png"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/><Override PartName="/xl/drawings/drawing1.xml" ContentType="application/vnd.openxmlformats-officedocument.drawing+xml"/></Types>"""
                    : """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/></Types>""";
                WriteEntry(zip, "[Content_Types].xml", contentTypes);
                WriteEntry(zip, "_rels/.rels",
                    """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
                WriteEntry(zip, "xl/_rels/workbook.xml.rels",
                    """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>""");
                WriteEntry(zip, "xl/workbook.xml",
                    $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="{X(sheetName)}" sheetId="1" r:id="rId1"/></sheets></workbook>""");
                // Styles: 0=default, 1=title, 2=meta-label, 3=table-header, 4=OK green, 5=NG red, 6=Warn yellow
                WriteEntry(zip, "xl/styles.xml",
                    """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><fonts count="6"><font><sz val="10"/><name val="Microsoft YaHei UI"/></font><font><b/><sz val="14"/><color rgb="FFFFFFFF"/><name val="Microsoft YaHei UI"/></font><font><b/><sz val="10"/><color rgb="FF1F2A37"/><name val="Microsoft YaHei UI"/></font><font><b/><sz val="10"/><color rgb="FF14704E"/><name val="Microsoft YaHei UI"/></font><font><b/><sz val="10"/><color rgb="FFC42B2B"/><name val="Microsoft YaHei UI"/></font><font><b/><sz val="10"/><color rgb="FF9C6F00"/><name val="Microsoft YaHei UI"/></font></fonts><fills count="7"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FF1E3A5F"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFEAF0F6"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFE7F4EE"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFFFF0F0"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFFFF8DB"/></patternFill></fill></fills><borders count="2"><border/><border><left style="thin"><color rgb="FFCBD5E1"/></left><right style="thin"><color rgb="FFCBD5E1"/></right><top style="thin"><color rgb="FFCBD5E1"/></top><bottom style="thin"><color rgb="FFCBD5E1"/></bottom></border></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="7"><xf numFmtId="0" fontId="0" fillId="0" borderId="1" applyBorder="1"/><xf numFmtId="0" fontId="1" fillId="2" borderId="0" applyFont="1" applyFill="1"/><xf numFmtId="0" fontId="2" fillId="3" borderId="1" applyFont="1" applyFill="1" applyBorder="1"/><xf numFmtId="0" fontId="2" fillId="3" borderId="1" applyFont="1" applyFill="1" applyBorder="1"/><xf numFmtId="0" fontId="3" fillId="4" borderId="1" applyFont="1" applyFill="1" applyBorder="1"/><xf numFmtId="0" fontId="4" fillId="5" borderId="1" applyFont="1" applyFill="1" applyBorder="1"/><xf numFmtId="0" fontId="5" fillId="6" borderId="1" applyFont="1" applyFill="1" applyBorder="1"/></cellXfs></styleSheet>""");

                var sheet = new StringBuilder();
                sheet.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><cols>""");
                for (var c = 0; c < colWidths.Length; c++)
                    sheet.Append($"<col min=\"{c + 1}\" max=\"{c + 1}\" width=\"{colWidths[c].ToString("0.#", CultureInfo.InvariantCulture)}\" customWidth=\"1\"/>");
                sheet.Append("</cols><sheetData>");
                for (var r = 0; r < rows.Count; r++)
                {
                    var (cells, styles) = rows[r];
                    var rowHt = hasImage && r >= imageAnchorRow && r < imageAnchorRow + 16 ? " ht=\"18\" customHeight=\"1\"" : "";
                    sheet.Append($"<row r=\"{r + 1}\"{rowHt}>");
                    for (var c = 0; c < cells.Length; c++)
                    {
                        var st = c < styles.Length ? styles[c] : 0;
                        var cellRef = ColRef(c) + (r + 1);
                        sheet.Append($"<c r=\"{cellRef}\" s=\"{st}\" t=\"inlineStr\"><is><t>{X(cells[c])}</t></is></c>");
                    }
                    sheet.Append("</row>");
                }
                sheet.Append("</sheetData>");
                if (hasImage) sheet.Append("<drawing r:id=\"rId1\"/>");
                sheet.Append("</worksheet>");
                WriteEntry(zip, "xl/worksheets/sheet1.xml", sheet.ToString());

                if (hasImage && embeddedImagePng is not null)
                {
                    var (pw, ph) = ReadPngSize(embeddedImagePng);
                    var scale = Math.Min(560.0 / pw, 355.0 / ph);
                    var cxEmu = (long)Math.Round(pw * scale * 9525);
                    var cyEmu = (long)Math.Round(ph * scale * 9525);
                    WriteEntry(zip, "xl/worksheets/_rels/sheet1.xml.rels",
                        """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/drawing" Target="../drawings/drawing1.xml"/></Relationships>""");
                    WriteEntry(zip, "xl/drawings/_rels/drawing1.xml.rels",
                        """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="../media/image1.png"/></Relationships>""");
                    WriteEntry(zip, "xl/drawings/drawing1.xml",
                        $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><xdr:wsDr xmlns:xdr="http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><xdr:oneCellAnchor><xdr:from><xdr:col>0</xdr:col><xdr:colOff>95250</xdr:colOff><xdr:row>{imageAnchorRow}</xdr:row><xdr:rowOff>47625</xdr:rowOff></xdr:from><xdr:ext cx="{cxEmu}" cy="{cyEmu}"/><xdr:pic><xdr:nvPicPr><xdr:cNvPr id="2" name="WorkpieceAnnotated"/><xdr:cNvPicPr><a:picLocks noChangeAspect="1"/></xdr:cNvPicPr></xdr:nvPicPr><xdr:blipFill><a:blip r:embed="rId1"/><a:stretch><a:fillRect/></a:stretch></xdr:blipFill><xdr:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="{cxEmu}" cy="{cyEmu}"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></xdr:spPr></xdr:pic><xdr:clientData/></xdr:oneCellAnchor></xdr:wsDr>""");
                    var imgEntry = zip.CreateEntry("xl/media/image1.png", CompressionLevel.NoCompression);
                    using var imgStream = imgEntry.Open();
                    imgStream.Write(embeddedImagePng, 0, embeddedImagePng.Length);
                }
            }
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static void WriteEntry(ZipArchive zip, string entryName, string text)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
    }
}
