using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using FlashMeasure.Core.Localization;

namespace FlashMeasure.Core;

public sealed class SingleReportOptions
{
    public string Title { get; set; } = "单品测量报告";
    public string CompanyName { get; set; } = "";
    public string OperatorName { get; set; } = "";
    public string LotNumber { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public string Remarks { get; set; } = "";
    public bool IncludeImage { get; set; } = true;
    public bool IncludeProgramQrCode { get; set; } = true;
    public string ProgramPath { get; set; } = "";
    public bool VisibleOnly { get; set; }
    public bool ShowNominal { get; set; } = true;
    public bool ShowLimits { get; set; } = true;
    public bool ShowMethod { get; set; } = true;
    public int LengthDecimals { get; set; } = 3;
    public string? ImagePath { get; set; }
    public byte[]? AnnotatedImagePng { get; set; }
    public bool UseAnnotatedImage { get; set; } = true;
    public string ImageCaption { get; set; } = "工件实测图（绿=OK · 黄=警告OK · 红=NG · 青=参考要素）";
    public byte[]? PolarChartPng { get; set; }
    public string PolarChartCaption { get; set; } = "";
    public string Language { get; set; } = "zh-CN";
    public string BrandTitle { get; set; } = "";
}

/// <summary>Exports one completed cycle or statistical analysis as self-contained HTML reports; never acquires or measures.</summary>
public static class SingleMeasurementReport
{
    private static string H(string? text) => WebUtility.HtmlEncode(text ?? "");
    private static string N(double? value, int decimals = 6)
    {
        if (value is not { } v || !double.IsFinite(v)) return "—";
        var fmt = decimals <= 0 ? "0" : "0." + new string('#', Math.Clamp(decimals, 1, 6));
        return v.ToString(fmt, CultureInfo.InvariantCulture);
    }
    public static bool IsReference(ItemResult item) => item.IsReference || (item.Message ?? "").Contains("不作实体边长", StringComparison.Ordinal);
    public static string VerdictText(ItemResult item)
    {
        if (item.Verdict == "未测出") return "未测出";
        if (IsReference(item) && (item.Geometry.Count > 0 || item.Value is { } rv && double.IsFinite(rv))) return "参考";
        if (item.Verdict == "OK" && item.IsWarning) return "警告OK";
        return item.Value is { } value && double.IsFinite(value) ? item.Verdict : "未测出";
    }
    public static string MeasurementText(ItemResult item, int decimals = 6) => item.Value is { } v && double.IsFinite(v) ? N(v, decimals) : VerdictText(item) == "参考" ? "要素已生成" : "—";

    private static string QrCaption(string lang) =>
        string.Equals(lang, LocalizationManager.DefaultLanguageCode, StringComparison.OrdinalIgnoreCase)
            ? "程序二维码"
            : lang.StartsWith("ja", StringComparison.OrdinalIgnoreCase)
                ? "プログラムQR"
                : "Program QR";

    public static string BuildHtml(RunResult result, SingleReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Items is null || result.Items.Count == 0) throw new InvalidOperationException("尚无单品测量结果，请先执行测量。");
        options ??= new();
        var lang = string.IsNullOrWhiteSpace(options.Language) ? LocalizationManager.CurrentLanguage : options.Language;
        string T(string key) => LocalizationManager.T(key, lang);
        string F(string key, params object[] args) => LocalizationManager.FFor(lang, key, args);
        string DispVerdict(string v) => LocalizationManager.VerdictDisplay(v, false, lang);

        var dec = Math.Clamp(options.LengthDecimals, 1, 6);
        var overallLabel = result.Verdict == "OK" && result.HasWarning ? "警告OK" : result.Verdict;
        var b = new StringBuilder($"<!doctype html><html lang=\"{H(T("report.html_lang"))}\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>");
        b.Append(H(options.Title)).Append("</title><style>");
        b.Append("body{font:14px 'Microsoft YaHei UI','Segoe UI',sans-serif;color:#203044;background:#eef2f5;margin:0}main{max-width:1180px;background:white;margin:24px auto;padding:30px;border:1px solid #cdd8e2}header{border-bottom:3px solid #d99332;display:flex;justify-content:space-between;align-items:center;gap:20px;padding-bottom:14px}h1{font-size:26px;margin:0 0 6px}.company{font-size:13px;font-weight:600;color:#2c5282;margin-bottom:4px}.sub{color:#657b8d;font-size:12px}.header-right{display:flex;align-items:center;gap:14px;flex-shrink:0}.badge{padding:10px 20px;border-radius:4px;font-size:24px;font-weight:bold;align-self:center}.qr-box{display:flex;flex-direction:column;align-items:center;border:1px solid #d4dde7;border-radius:4px;padding:4px 6px;background:#fff}.qr-cap{font-size:10px;color:#5a6e82;margin-top:2px;letter-spacing:.3px}.ok{color:#187b62;background:#e7f4ee}.warn{color:#9c6f00;background:#fff8db}.ng{color:#b52f39;background:#fff0f0}.fail{color:#996c12;background:#fff5dc}.reference{color:#63788a}.metadata{display:grid;grid-template-columns:1fr 1fr;gap:7px 28px;margin:18px 0;font-size:13px}.wide{grid-column:1/-1;overflow-wrap:anywhere}.image{margin:22px 0;text-align:center;background:#f2f5f7;padding:14px}.image img{max-width:100%;max-height:440px;object-fit:contain}.image figcaption{font-size:12px;color:#63788a;margin-top:9px}h2{font-size:16px;color:#1f3348;margin:20px 0 8px;border-left:4px solid #ea8322;padding-left:8px}table{border-collapse:collapse;width:100%;margin:12px 0;table-layout:fixed}th,td{border:1px solid #cfd9e2;padding:7px 8px;text-align:left;overflow-wrap:anywhere;font-size:12px}th{background:#eaf0f4}th:first-child{width:19%}th:last-child{width:23%}.message{white-space:pre-wrap}.notice{background:#f4f7f9;border-left:3px solid #8ba2b6;padding:12px;font-size:12px;line-height:1.8;margin-top:16px}footer{margin-top:20px;color:#6a7f90;font-size:11px;overflow-wrap:anywhere}@page{size:A4 landscape;margin:12mm}@media print{body{background:white}main{border:0;padding:0;margin:0;max-width:none}.image img{max-height:300px}tr{break-inside:avoid}thead{display:table-header-group}header,.metadata{break-inside:avoid}}");
        b.Append("</style></head><body><main><header><div>");
        if (!string.IsNullOrWhiteSpace(options.CompanyName)) b.Append("<div class=\"company\">").Append(H(options.CompanyName)).Append("</div>");
        b.Append("<h1>").Append(H(options.Title)).Append("</h1><div class=\"sub\">").Append(H(T("report.subtitle.html"))).Append("</div></div><div class=\"header-right\"><div class=\"badge ").Append(Css(overallLabel)).Append("\">").Append(H(DispVerdict(overallLabel))).Append("</div>");
        if (options.IncludeProgramQrCode)
        {
            var qrPayload = QrCodeHelper.BuildProgramPayload(result.ProgramName, options.ProgramPath);
            b.Append("<div class=\"qr-box\" data-fm-qr=\"").Append(H(qrPayload)).Append("\">")
             .Append(QrCodeHelper.RenderSvg(qrPayload, 84))
             .Append("<span class=\"qr-cap\">").Append(H(QrCaption(lang))).Append("</span></div>");
        }
        b.Append("</div></header>");
        b.Append("<section class=\"metadata\">");
        Field(b, T("report.field.timestamp"), result.Timestamp.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture));
        Field(b, T("report.field.program"), result.ProgramName); Field(b, T("report.field.elapsed"), N(result.ElapsedMilliseconds, 1) + " ms");
        if (!string.IsNullOrWhiteSpace(result.RecognizedModelName)) Field(b, T("report.field.model"), result.RecognizedModelName);
        if (result.SkippedIncompleteWorkpieces > 0) Field(b, T("report.field.skipped"), $"{result.SkippedIncompleteWorkpieces}");
        Field(b, T("report.field.alignment"), result.Workpieces.Count > 1 ? F("report.field.alignment_multi", result.Workpieces.Count) : result.Located ? F("report.field.alignment_ok", result.LocationScore.ToString("0.000", CultureInfo.InvariantCulture)) : T("report.field.alignment_none"));
        Field(b, T("report.field.image_size"), $"{result.ImageWidth} × {result.ImageHeight} px"); Field(b, T("report.field.angle"), N(result.AngleDegrees, 2) + "°");
        var opName = !string.IsNullOrWhiteSpace(options.OperatorName) ? options.OperatorName : result.OperatorName;
        var lotNo = !string.IsNullOrWhiteSpace(options.LotNumber) ? options.LotNumber : result.LotNumber;
        var serialNo = !string.IsNullOrWhiteSpace(options.SerialNumber) ? options.SerialNumber : result.SerialNumber;
        if (!string.IsNullOrWhiteSpace(lotNo)) Field(b, T("report.field.lot"), lotNo);
        if (!string.IsNullOrWhiteSpace(serialNo)) Field(b, T("report.field.serial"), serialNo);
        if (!string.IsNullOrWhiteSpace(opName)) Field(b, T("report.field.operator"), opName);
        if (!string.IsNullOrWhiteSpace(options.Remarks)) Field(b, T("report.field.remarks"), options.Remarks, true);
        if (result.Provenance is { } prov) Field(b, "追溯指纹", ProvenanceTracker.FormatShortSummary(prov) + (string.IsNullOrWhiteSpace(prov.RunId) ? "" : $" · ID {prov.RunId}"), true);
        Field(b, T("report.field.image_source"), result.ImagePath, true); Field(b, T("report.field.summary"), result.Message, true); b.Append("</section>");
        if (options.IncludeImage)
        {
            string? image = null;
            var imageNote = "";
            if (options.UseAnnotatedImage && options.AnnotatedImagePng is { Length: > 0 } png)
                image = "data:image/png;base64," + Convert.ToBase64String(png);
            else
            {
                image = TryImage(options.ImagePath ?? result.ImagePath, out imageNote);
                if (image is null && options.AnnotatedImagePng is { Length: > 0 } fallbackPng)
                    image = "data:image/png;base64," + Convert.ToBase64String(fallbackPng);
            }
            b.Append("<figure class=\"image\">");
            if (image is not null) b.Append("<img alt=\"").Append(H(options.ImageCaption)).Append("\" src=\"").Append(image).Append("\">");
            else b.Append("<p>").Append(H(imageNote)).Append("</p>");
            b.Append("<figcaption>").Append(H(options.ImageCaption)).Append("</figcaption></figure>");
        }
        if (options.PolarChartPng is { Length: > 0 } polarPng)
        {
            var pCap = string.IsNullOrWhiteSpace(options.PolarChartCaption) ? T("report.caption.polar") : options.PolarChartCaption;
            b.Append("<figure class=\"image\"><img alt=\"").Append(H(pCap)).Append("\" src=\"data:image/png;base64,")
             .Append(Convert.ToBase64String(polarPng)).Append("\"><figcaption>")
             .Append(H(pCap))
             .Append("</figcaption></figure>");
        }

        if (result.Workpieces.Count > 1)
        {
            b.Append("<h2>").Append(H(F("report.multi.heading", result.Workpieces.Count))).Append("</h2>");
            foreach (var wp in result.Workpieces)
            {
                var wpItems = options.VisibleOnly ? wp.Items.Where(i => i.Visible).ToList() : wp.Items;
                var wpLabel = wp.Verdict == "OK" && wp.HasWarning ? "警告OK" : wp.Verdict;
                var modelTag = string.IsNullOrWhiteSpace(wp.ProgramName) ? "" : $" [{wp.ProgramName}]";
                b.Append("<p><strong>").Append(H(F("report.multi.part_prefix", wp.Index))).Append(H(modelTag)).Append("</strong> · ").Append(H(T("report.multi.verdict_label"))).Append("<span class=\"").Append(Css(wpLabel)).Append("\">").Append(H(DispVerdict(wpLabel)))
                 .Append("</span> · ").Append(H(T("report.multi.score_label"))).Append(wp.LocationScore.ToString("0.000", CultureInfo.InvariantCulture)).Append(" · ").Append(H(T("report.multi.angle_label"))).Append(N(wp.AngleDegrees, 2)).Append("°</p>");
                AppendItemTable(b, wpItems, dec, options, lang);
            }
        }
        else
        {
            var items = options.VisibleOnly ? result.Items.Where(i => i.Visible).ToList() : result.Items;
            var valid = items.Count(i => VerdictText(i) != "未测出");
            b.Append("<p>").Append(H(F("report.summary.bar",
                items.Count, valid, items.Count - valid,
                items.Count(i => i.Verdict == "NG"),
                items.Count(i => i.IsWarning),
                items.Count(i => VerdictText(i) == "参考")))).Append("</p>");
            AppendItemTable(b, items, dec, options, lang);
        }

        b.Append("<div class=\"notice\">").Append(H(T("report.notice.unit")));
        if (result.Unit == "px" || result.Items.Any(i => i.Unit == "px")) b.Append(H(T("report.notice.px")));
        b.Append(H(T("report.notice.tail"))).Append("</div><footer>").Append(H(T("report.footer.html"))).Append(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)).Append("</footer></main></body></html>");
        return b.ToString();
    }

    private static void AppendItemTable(StringBuilder b, IReadOnlyList<ItemResult> items, int decimals, SingleReportOptions opts, string lang)
    {
        string T(string key) => LocalizationManager.T(key, lang);
        b.Append("<table><thead><tr><th>").Append(H(T("report.col.item"))).Append("</th><th>").Append(H(T("report.col.measured"))).Append("</th><th>").Append(H(T("report.col.unit"))).Append("</th>");
        if (opts.ShowNominal) b.Append("<th>").Append(H(T("report.col.nominal"))).Append("</th>");
        if (opts.ShowLimits) b.Append("<th>").Append(H(T("report.col.lower"))).Append("</th><th>").Append(H(T("report.col.upper"))).Append("</th>");
        b.Append("<th>").Append(H(T("report.col.verdict"))).Append("</th>");
        if (opts.ShowMethod) b.Append("<th>").Append(H(T("report.col.method"))).Append("</th>");
        b.Append("</tr></thead><tbody>");
        foreach (var item in items)
        {
            var reference = IsReference(item); var verdict = VerdictText(item);
            var dispVerdict = LocalizationManager.VerdictDisplay(verdict, false, lang);
            var measTxt = MeasurementText(item, decimals);
            if (measTxt == "要素已生成") measTxt = T("verdict.ref_generated");
            var detailText = string.IsNullOrWhiteSpace(item.EvaluationMethod)
                ? item.Message
                : string.IsNullOrWhiteSpace(item.Message) ? item.EvaluationMethod : $"【{item.EvaluationMethod}】\n{item.Message}";
            b.Append("<tr><td>").Append(H(item.Name)).Append("</td><td>").Append(H(measTxt)).Append("</td><td>").Append(H(item.Unit)).Append("</td>");
            if (opts.ShowNominal) b.Append("<td>").Append(reference ? "—" : H(N(item.Nominal, decimals))).Append("</td>");
            if (opts.ShowLimits) b.Append("<td>").Append(reference || !item.HasLowerLimit ? "—" : H(N(item.LowerLimit, decimals))).Append("</td><td>").Append(reference || !item.HasUpperLimit ? "—" : H(N(item.UpperLimit, decimals))).Append("</td>");
            b.Append("<td class=\"").Append(reference && verdict != "未测出" ? "reference" : Css(verdict)).Append("\">").Append(H(dispVerdict)).Append("</td>");
            if (opts.ShowMethod) b.Append("<td class=\"message\">").Append(H(detailText)).Append("</td>");
            b.Append("</tr>");
        }
        b.Append("</tbody></table>");
    }

    /// <summary>Statistical Inspection Report (HTML with embedded Trend &amp; Histogram PNGs and optional program QR code).</summary>
    public static string BuildStatisticsReportHtml(StatisticsSeries s, string? trendPngPath, string? histPngPath, SingleReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Total == 0) throw new InvalidOperationException("当前抽取范围没有可导出报告的统计数据。");
        options ??= new SingleReportOptions { Title = $"{s.ProgramName} · 统计检验报告" };
        var dec = Math.Clamp(options.LengthDecimals, 1, 6);
        var lang = string.IsNullOrWhiteSpace(options.Language) ? LocalizationManager.CurrentLanguage : options.Language;
        string T(string key) => LocalizationManager.T(key, lang);
        string F(string key, params object[] args) => LocalizationManager.FFor(lang, key, args);
        string L(string zh, string en, string ja) =>
            string.Equals(lang, LocalizationManager.DefaultLanguageCode, StringComparison.OrdinalIgnoreCase) ? zh
            : lang.StartsWith("ja", StringComparison.OrdinalIgnoreCase) ? ja : en;
        string DispVerdict(string v) => LocalizationManager.VerdictDisplay(v, false, lang);

        var passRate = s.Total > 0 ? 100.0 * s.Ok / s.Total : 0;
        var b = new StringBuilder($"<!doctype html><html lang=\"{H(T("report.html_lang"))}\"><head><meta charset=\"utf-8\"><title>");
        b.Append(H(options.Title)).Append("</title><style>");
        b.Append("body{font:13.5px 'Microsoft YaHei UI',sans-serif;color:#1f2a37;background:#eef2f5;margin:0}main{max-width:1180px;background:#fff;margin:20px auto;padding:28px;border:1px solid #cbd5e1}header{border-bottom:3px solid #ea8322;display:flex;justify-content:space-between;align-items:center;gap:16px;padding-bottom:12px}h1{font-size:23px;margin:0}.company{font-size:12.5px;font-weight:600;color:#1e4e8c;margin-bottom:4px}.sub{color:#5a6978;font-size:12px;margin-top:4px}.header-right{display:flex;align-items:center;gap:12px;flex-shrink:0}.qr-box{display:flex;flex-direction:column;align-items:center;border:1px solid #d4dde7;border-radius:4px;padding:3px 5px;background:#fff}.qr-cap{font-size:10px;color:#5a6978;margin-top:2px}.kpi{display:grid;grid-template-columns:repeat(6,1fr);gap:10px;margin:16px 0}.card{background:#f7f9fc;border:1px solid #d4dde7;padding:10px 12px;border-radius:3px}.card .lbl{font-size:11px;color:#5a6978}.card .val{font-size:17px;font-weight:700;color:#17395c;margin-top:4px}.charts{display:grid;grid-template-columns:1fr 1fr;gap:14px;margin:16px 0}.chart-box{border:1px solid #d4dde7;padding:8px;background:#fcfdff;text-align:center}.chart-box img{max-width:100%;height:auto}h2{font-size:15px;border-left:4px solid #2c7fd0;padding-left:8px;margin:18px 0 8px}table{border-collapse:collapse;width:100%;margin:8px 0}th,td{border:1px solid #cfd9e2;padding:6px 8px;font-size:12px;text-align:left}th{background:#eaf0f6}.ok{color:#14704e;font-weight:600}.ng{color:#c42b2b;font-weight:600}.fail{color:#9e6a0e}.note{background:#f4f7fa;border-left:3px solid #7f97af;padding:10px 12px;font-size:12px;margin-top:12px}footer{margin-top:16px;color:#6c7c8c;font-size:11px}@page{size:A4 landscape;margin:10mm}@media print{body{background:#fff}main{border:0;margin:0;padding:0;max-width:none}tr{break-inside:avoid}}</style></head><body><main><header><div>");
        if (!string.IsNullOrWhiteSpace(options.CompanyName)) b.Append("<div class=\"company\">").Append(H(options.CompanyName)).Append("</div>");
        b.Append("<h1>").Append(H(options.Title)).Append("</h1><div class=\"sub\">").Append(H(F("report.stats.sub", s.ProgramName, s.ItemName, s.IsOverall ? "%" : s.Unit))).Append("</div></div><div class=\"header-right\"><div class=\"sub\">").Append(H(F("report.stats.generated", DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)))).Append("</div>");
        if (options.IncludeProgramQrCode && !string.IsNullOrWhiteSpace(s.ProgramName))
        {
            var qrPayload = QrCodeHelper.BuildProgramPayload(s.ProgramName, options.ProgramPath);
            b.Append("<div class=\"qr-box\" data-fm-qr=\"").Append(H(qrPayload)).Append("\">")
             .Append(QrCodeHelper.RenderSvg(qrPayload, 76))
             .Append("<span class=\"qr-cap\">").Append(H(QrCaption(lang))).Append("</span></div>");
        }
        b.Append("</div></header>");

        b.Append("<section class=\"kpi\">");
        Kpi(b, T("report.stats.kpi.total"), s.Total.ToString());
        Kpi(b, T("report.stats.kpi.pass_rate"), $"{passRate:0.0}% ({s.Ok}/{s.Total})");
        Kpi(b, T("report.stats.kpi.mean"), N(s.Mean, dec));
        Kpi(b, T("report.stats.kpi.std"), N(s.SampleStandardDeviation, dec));
        Kpi(b, T("report.stats.kpi.cp"), N(s.Cp, 3));
        Kpi(b, T("report.stats.kpi.cpk"), N(s.Cpk, 3));
        b.Append("</section>");

        var trendImg = TryImage(trendPngPath, out _);
        var histImg = TryImage(histPngPath, out _);
        if (trendImg is not null || histImg is not null)
        {
            b.Append("<section class=\"charts\">");
            if (trendImg is not null) b.Append("<div class=\"chart-box\"><img alt=\"").Append(H(L("趋势图", "Trend Chart", "トレンド図"))).Append("\" src=\"").Append(trendImg).Append("\"></div>");
            if (histImg is not null) b.Append("<div class=\"chart-box\"><img alt=\"").Append(H(L("直方图", "Histogram", "ヒストグラム"))).Append("\" src=\"").Append(histImg).Append("\"></div>");
            b.Append("</section>");
        }

        b.Append("<h2>").Append(H(T("report.stats.heading.summary"))).Append("</h2><table><thead><tr><th>")
         .Append(H(T("report.col.nominal"))).Append("</th><th>").Append(H(T("report.col.lower"))).Append("</th><th>").Append(H(T("report.col.upper"))).Append("</th><th>")
         .Append(H(L("最小值", "Min", "最小値"))).Append("</th><th>").Append(H(L("最大值", "Max", "最大値"))).Append("</th><th>").Append(H(L("极差 R", "Range R", "範囲 R"))).Append("</th><th>3s / 6s</th><th>")
         .Append(H(L("NG / 未测出", "NG / Fail", "NG / 未検出"))).Append("</th></tr></thead><tbody><tr><td>")
         .Append(N(s.Nominal, dec)).Append("</td><td>").Append(N(s.LowerLimit, dec)).Append("</td><td>").Append(N(s.UpperLimit, dec))
         .Append("</td><td>").Append(N(s.Minimum, dec)).Append("</td><td>").Append(N(s.Maximum, dec))
         .Append("</td><td>").Append(s.Minimum is double mn && s.Maximum is double mx ? N(mx - mn, dec) : "—")
         .Append("</td><td>").Append(N(s.SampleStandardDeviation * 3, dec)).Append(" / ").Append(N(s.SampleStandardDeviation * 6, dec))
         .Append("</td><td>").Append(s.Ng).Append(" / ").Append(s.Failed).Append("</td></tr></tbody></table>");
        b.Append("<div class=\"note\">").Append(H(s.CapabilityNote)).Append("</div>");

        b.Append("<h2>").Append(H(F("report.stats.heading.samples", s.Points.Count))).Append("</h2><table><thead><tr><th>")
         .Append(H(L("序号", "#", "No."))).Append("</th><th>").Append(H(T("report.field.timestamp"))).Append("</th><th>").Append(H(T("report.field.lot"))).Append("</th><th>")
         .Append(H(T("report.field.serial"))).Append("</th><th>").Append(H(T("report.field.operator"))).Append("</th><th>").Append(H(T("report.col.measured"))).Append("</th><th>")
         .Append(H(T("report.col.unit"))).Append("</th><th>").Append(H(T("report.col.verdict"))).Append("</th><th>").Append(H(T("report.col.notes"))).Append("</th></tr></thead><tbody>");
        foreach (var p in s.Points)
        {
            b.Append("<tr><td>").Append(p.Sequence).Append("</td><td>").Append(H(p.Timestamp.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)))
             .Append("</td><td>").Append(H(string.IsNullOrEmpty(p.LotNumber) ? "—" : p.LotNumber))
             .Append("</td><td>").Append(H(string.IsNullOrEmpty(p.SerialNumber) ? "—" : p.SerialNumber))
             .Append("</td><td>").Append(H(string.IsNullOrEmpty(p.OperatorName) ? "—" : p.OperatorName))
             .Append("</td><td>").Append(N(p.Value, dec)).Append("</td><td>").Append(H(p.Unit))
             .Append("</td><td class=\"").Append(Css(p.Verdict)).Append("\">").Append(H(DispVerdict(p.Verdict)))
             .Append("</td><td>").Append(H(p.Message)).Append("</td></tr>");
        }
        var footerText = T("report.stats.footer");
        if (!string.IsNullOrWhiteSpace(options.BrandTitle))
            footerText = $"{options.BrandTitle} · " + L("统计分析报告 · 只读汇总既有测量记录。", "Statistical Analysis Report · Read-only summary of recorded runs.", "統計解析レポート・既記録測定データの参照専用集計。");
        b.Append("</tbody></table><footer>").Append(H(footerText)).Append("</footer></main></body></html>");
        return b.ToString();
    }

    private static void Kpi(StringBuilder b, string label, string val) =>
        b.Append("<div class=\"card\"><div class=\"lbl\">").Append(H(label)).Append("</div><div class=\"val\">").Append(H(val)).Append("</div></div>");

    public static void WriteHtml(RunResult result, string path, SingleReportOptions? options = null)
    {
        if (!new[] { ".html", ".htm" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)) throw new ArgumentException("HTML 单品报告请使用 .html 或 .htm 扩展名。");
        WriteTextAtomic(path, BuildHtml(result, options));
    }

    public static void WriteStatisticsHtml(StatisticsSeries series, string path, string? trendPngPath, string? histPngPath, SingleReportOptions? options = null)
    {
        if (!new[] { ".html", ".htm" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)) throw new ArgumentException("HTML 统计报告请使用 .html 或 .htm 扩展名。");
        WriteTextAtomic(path, BuildStatisticsReportHtml(series, trendPngPath, histPngPath, options));
    }

    private static void WriteTextAtomic(string path, string content)
    {
        path = Path.GetFullPath(path); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".new";
        try { File.WriteAllText(temporary, content, new UTF8Encoding(false)); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void Field(StringBuilder b, string title, string? value, bool wide = false) => b.Append("<div").Append(wide ? " class=\"wide\"" : "").Append("><strong>").Append(H(title)).Append("：</strong>").Append(H(value)).Append("</div>");
    private static string Css(string? verdict) => verdict == "OK" ? "ok" : verdict == "警告OK" ? "warn" : verdict == "NG" ? "ng" : "fail";
    private static string? TryImage(string? path, out string note)
    {
        note = "图像文件不可用，报告保留原始图像来源和测量结果。";
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith("\\\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(path) || !File.Exists(path)) return null;
        var mime = Path.GetExtension(path).ToLowerInvariant() switch { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".bmp" => "image/bmp", ".gif" => "image/gif", _ => null };
        if (mime is null) { note = "此图像格式未内嵌到 HTML；报告保留原始图像来源。"; return null; }
        try { var info = new FileInfo(path); if (info.Length > 25 * 1024 * 1024) { note = "图像超过25 MB，未内嵌；报告保留原始图像来源。"; return null; } return "data:" + mime + ";base64," + Convert.ToBase64String(File.ReadAllBytes(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
