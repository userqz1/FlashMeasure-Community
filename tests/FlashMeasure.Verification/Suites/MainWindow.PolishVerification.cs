using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.Core;
using FlashMeasure.Core.Communication;
using FlashMeasure.Core.Licensing;

namespace FlashMeasure.App;

public partial class MainWindow
{
    internal async Task<object> VerifyPolishFeaturesAsync(string root, MainMenuWindow menu)
    {
        static void Require(bool pass, string msg) { if (!pass) throw new InvalidOperationException(msg); }

        // =========================================================================
        // 1. Chapter 5: Multi-Face Step-by-Step Image Switching Integration
        // =========================================================================
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        var holeName = _program.Items.First(i => i.Kind == MeasurementKind.Circle).Name;
        var face1Prog = Path.Combine(root, "polish-face1.fmprog");
        var face2Prog = Path.Combine(root, "polish-face2.fmprog");
        await SaveProgramAt(face1Prog);
        await SaveProgramAt(face2Prog);

        var mfPlanPath = Path.Combine(root, "polish-multiface.fmint");
        var mfPlan = new IntegrationPlan
        {
            Name = "逐面换图整合验证",
            Mode = "step-by-step-images",
            LogicMode = "AND",
            Entries =
            [
                new IntegrationEntry { Name = "正面", ProgramPath = face1Prog, Enabled = true },
                new IntegrationEntry { Name = "反面", ProgramPath = face2Prog, Enabled = true }
            ],
            CrossFormulas =
            [
                new IntegrationFormula
                {
                    Name = "正反面孔径均值",
                    Formula = $"(\"正面 / {holeName}\" + \"反面 / {holeName}\") / 2",
                    Nominal = 107.0,
                    LowerTolerance = -3.0,
                    UpperTolerance = 3.0,
                    EvaluateTolerance = true
                }
            ]
        };
        IntegrationStorage.Save(mfPlan, mfPlanPath);
        var reloadedMf = IntegrationStorage.Load(mfPlanPath);
        Require(reloadedMf.Mode == "step-by-step-images", "逐面整合模式保存重开丢失。");

        PrepareProduction();
        await OpenProgramForMode(mfPlanPath);
        var refImg = Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "plate-ref", "reference.png");
        var repoImg = Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "plate-ref", "real-repositioned.png");

        // Face 1
        await LoadImage(refImg);
        await Measure();
        Require(!_awaitingNext && _multiFaceIndex == 1 && _multiFaceSteps.Count == 1, "逐面整合完成第 1 面后应继续引导选择第 2 面图像。");

        // Face 2
        await LoadImage(repoImg);
        await Measure();
        Require(_awaitingNext && _lastIntegrationRun is { Steps.Count: 2 }, "逐面整合第 2 面完成后未生成双面综合结果。");
        Require(!string.Equals(_lastIntegrationRun!.Steps[0].Result.ImagePath, _lastIntegrationRun.Steps[1].Result.ImagePath, StringComparison.OrdinalIgnoreCase),
            "逐面整合两步骤使用了相同图像，未体现换图。");
        var crossFaceItem = _lastIntegrationRun.Summary.Items.SingleOrDefault(i => i.Name == "正反面孔径均值")
            ?? throw new Exception("逐面整合跨面公式缺失。");
        Require(crossFaceItem.Verdict == "OK" && _lastIntegrationRun.Summary.Verdict == "OK",
            $"逐面整合综合判定异常：{_lastIntegrationRun.Summary.Verdict} ({_lastIntegrationRun.Summary.Message})");
        await App.ExportVisual(this, Path.Combine(root, "polish-multiface-continuous.png"));

        // =========================================================================
        // 2. Chapter 7: Statistics All-Items Capability Summary + Anomaly Temporary Exclusion
        // =========================================================================
        var statDir = Path.Combine(root, "polish-stats-records");
        Directory.CreateDirectory(statDir);
        var baseRun = _lastIntegrationRun.Steps[0].Result;
        var run2 = _lastIntegrationRun.Steps[1].Result;
        var outlierRun = JsonSerializer.Deserialize<RunResult>(JsonSerializer.Serialize(baseRun))!;
        outlierRun.Timestamp = DateTimeOffset.Now.AddSeconds(5);
        var outlierCircle = outlierRun.Items.First(i => i.Kind == MeasurementKind.Circle);
        outlierCircle.Value = (outlierCircle.Value ?? 107.0) + 5.0;
        outlierCircle.Verdict = "NG";
        outlierRun.Verdict = "NG";

        var rec1 = Path.Combine(statDir, "r1.json");
        var rec2 = Path.Combine(statDir, "r2.json");
        var rec3 = Path.Combine(statDir, "r3-outlier.json");
        File.WriteAllText(rec1, JsonSerializer.Serialize(baseRun));
        File.WriteAllText(rec2, JsonSerializer.Serialize(run2));
        File.WriteAllText(rec3, JsonSerializer.Serialize(outlierRun));

        var statWin = new StatisticsWindow(statDir) { Owner = this };
        App.PrepareHiddenVerification(statWin);
        statWin.Show();
        var circleId = baseRun.Items.First(i => i.Kind == MeasurementKind.Circle).ItemId;
        var beforeExcl = await statWin.ExtractForVerificationAsync(baseRun.ProgramName, circleId);
        Require(statWin.AllItemSummaries.Count >= 4, $"全项目能力汇总数量不足：{statWin.AllItemSummaries.Count}");
        Require(beforeExcl.Total == 3 && beforeExcl.Mean is double mBefore && mBefore > 108.0, "含异常点抽取均值不符合预期。");
        statWin.SelectTabForVerification(4); // 全项目能力汇总 tab
        await App.ExportVisual(statWin, Path.Combine(root, "polish-stats-allitems.png"));

        statWin.ExcludeRecordForVerification(2); // Exclude the +5px outlier in memory
        var afterExcl = statWin.CurrentSeries!;
        Require(afterExcl.Total == 2 && afterExcl.Mean is double mAfter && mAfter < 107.5, $"异常点剔除后均值未回归：{afterExcl.Mean}");
        Require(File.Exists(rec3), "临时剔除异常点不应删除磁盘上的原始记录文件。");
        var allItemsCsv = Path.Combine(root, "polish-all-items-spc.csv");
        ProductionStatistics.ExportAllItemsCsv(statWin.AllItemSummaries, allItemsCsv);
        Require(File.ReadAllText(allItemsCsv).Contains("Cpk(参考)", StringComparison.Ordinal), "全项目汇总 CSV 导出失败。");
        statWin.Close();

        // =========================================================================
        // 3. Chapter 8/6: Report Detailed Field Selection (HTML & Excel)
        // =========================================================================
        var repWin = new ReportWindow(baseRun, new SingleReportOptions { Title = "字段定制验收报告", CompanyName = "质检中心" }) { Owner = this };
        App.PrepareHiddenVerification(repWin);
        repWin.Show();
        repWin.SetCustomFieldsForVerification("精简版报告", "质检中心", "LOT-C1", "关闭设计值与上下限列", showNominal: false, showLimits: false, showMethod: false);
        await App.ExportVisual(repWin, Path.Combine(root, "polish-report-fields.png"));
        var customOpts = repWin.GetCurrentOptionsForVerification();
        repWin.Close();

        var compactHtml = SingleMeasurementReport.BuildHtml(baseRun, customOpts);
        Require(!compactHtml.Contains("<th>设计值</th>", StringComparison.Ordinal) && !compactHtml.Contains("<th>下限</th>", StringComparison.Ordinal) && !compactHtml.Contains("<th>评定方法与说明</th>", StringComparison.Ordinal),
            "报告 HTML 未按勾选隐藏设计值/上下限/评定方法列。");
        var compactXlsx = Path.Combine(root, "polish-compact-report.xlsx");
        ExportFormats.WriteXlsxReport(baseRun, compactXlsx, customOpts);
        using (var z = ZipFile.OpenRead(compactXlsx))
        {
            using var sr = new StreamReader(z.GetEntry("xl/worksheets/sheet1.xml")!.Open());
            var xml = sr.ReadToEnd();
            Require(!xml.Contains("<t>设计值</t>", StringComparison.Ordinal) && !xml.Contains("<t>评定方法与说明</t>", StringComparison.Ordinal) &&
                    xml.Contains("<t>关闭设计值与上下限列</t>", StringComparison.Ordinal), "Excel 报告未按勾选隐藏列或遗漏备注。");
        }

        // =========================================================================
        // 4. Chapter 12/4: Program Browser Classification Folder + Zip Package + Full Backup/Restore
        // =========================================================================
        var browserRoot = Path.Combine(root, "polish-programs");
        Directory.CreateDirectory(browserRoot);
        var pkgZip = Path.Combine(root, "polish-single-program.zip");
        SettingsBackupService.ExportSingleProgramZip(face1Prog, pkgZip);

        var browser = new ProgramBrowserWindow(browserRoot, true) { Owner = this };
        App.PrepareHiddenVerification(browser);
        browser.Show();
        var subDir = browser.CreateSubfolder("客户A-圆孔件");
        var importedProg = SettingsBackupService.ImportSingleProgramZip(pkgZip, subDir);
        Require(File.Exists(importedProg), "程序压缩包导入失败。");
        var loadedImported = ProgramStorage.Load(importedProg);
        Require(loadedImported.Items.Count > 0 && File.Exists(loadedImported.ReferenceImagePath), "导入的程序包配套资源缺失。");
        browser.LoadDirectory(subDir);
        await App.ExportVisual(browser, Path.Combine(root, "polish-browser-folders.png"));
        browser.Close();

        var bakOptsPath = Path.Combine(root, "polish-bak-options.json");
        var bakSettings = new LocalSettings { DataDirectory = browserRoot, UiTheme = "modern-light", BrandName = "CUSTOM CORP" };
        LocalSettingsStore.Save(bakSettings, bakOptsPath);
        var fullBakZip = Path.Combine(root, "polish-system-backup.zip");
        var backedCount = SettingsBackupService.ExportBackupZip(bakOptsPath, browserRoot, fullBakZip);
        Require(backedCount >= 2, $"系统备份打包文件数异常：{backedCount}");

        var restoreDir = Path.Combine(root, "polish-restored-data");
        var restoreOptsPath = Path.Combine(root, "polish-restored-options.json");
        var restoredCount = SettingsBackupService.ImportBackupZip(fullBakZip, restoreDir, restoreOptsPath);
        var restoredOpts = LocalSettingsStore.Load(restoreOptsPath);
        Require(restoredCount >= 2 && restoredOpts.BrandName == "CUSTOM CORP" && restoredOpts.UiTheme == "modern-light",
            "系统配置与程序备份还原内容不匹配。");

        // =========================================================================
        // 5. Canvas Pixel Grayscale Probe + ZoomStep + Live Multi-Language Switch
        // =========================================================================
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        var graySample = CanvasView.SampleGrayLevel(100, 100);
        Require(graySample is >= 0 and <= 255, "画布像素灰度探针返回无效值。");
        var zoomBefore = CanvasView.CurrentZoomPercent;
        CanvasView.ZoomStep(1.25);
        var zoomAfter = CanvasView.CurrentZoomPercent;
        Require(zoomAfter > zoomBefore * 1.15, $"画布悬浮缩放步进未生效：{zoomBefore:0.#}% → {zoomAfter:0.#}%");
        CanvasView.PanBy(45, -30);
        Require(Math.Abs(CanvasView.CurrentPanOffset.X - 45) < 0.1 && Math.Abs(CanvasView.CurrentPanOffset.Y + 30) < 0.1, "画布平移偏移未生效。");
        CanvasView.FitToView();
        Require(Math.Abs(CanvasView.CurrentPanOffset.X) < 0.1 && Math.Abs(CanvasView.CurrentPanOffset.Y) < 0.1, "画布适应窗口未归零平移偏移。");

        UiStrings.CurrentLanguage = "en-US";
        ApplyThemeAndLanguage();
        menu.RefreshThemeAndLanguage();
        var enRunText = RunButton.Content?.ToString() ?? "";
        var enHomeText = HomeSquareLabel.Text;
        Require(enRunText == "Measure" && enHomeText == "Main Menu", $"工作台实时英文切换失败：Run={enRunText}, Home={enHomeText}");
        UiStrings.CurrentLanguage = "zh-CN";
        ApplyThemeAndLanguage();
        menu.RefreshThemeAndLanguage();

        // =========================================================================
        // 6. Single Locked Classic Color Scheme + Custom Brand Identity Verification
        // =========================================================================
        var themeOptWin = new OptionsWindow(bakOptsPath) { Owner = this };
        App.PrepareHiddenVerification(themeOptWin);
        themeOptWin.Show();
        themeOptWin.SelectTabForVerification(2); // 品牌标识 tab
        await App.ExportVisual(themeOptWin, Path.Combine(root, "polish-options-brand.png"));
        themeOptWin.Close();

        AppTheme.ApplyFromSettings(new LocalSettings
        {
            UiTheme = "industrial-classic",
            BrandName = "APEX VISION",
            BrandChineseTitle = "精密闪测系统",
            BrandSeriesCode = "AV",
            BrandSubtitle = "高精密光学二维测量平台"
        });
        Require(AppTheme.Current.Key == "industrial-classic" && AppTheme.BrandName == "APEX VISION",
            "固定单一配色 + 自定义品牌标识应用失败。");
        AppTheme.ApplyFromSettings(new LocalSettings());

        // Verify Commercial V1.0 Brand Assets, About/Splash Windows & Diagnostic Support Bundle Export
        Require(AppTheme.LogoImage is not null && AppTheme.WindowIconImage is not null,
            "商业版应用图标资源 Assets/app.ico 或 Assets/logo_256.png 未加载。");
        var aboutWin = new AboutWindow { Owner = this };
        App.PrepareHiddenVerification(aboutWin);
        aboutWin.Show();
        await App.ExportVisual(aboutWin, Path.Combine(root, "polish-about-v1.png"));
        aboutWin.Close();
        var splashWin = new SplashWindow();
        App.PrepareHiddenVerification(splashWin);
        splashWin.Show();
        await App.ExportVisual(splashWin, Path.Combine(root, "polish-splash-v1.png"));
        splashWin.Close();
        var diagZip = Path.Combine(root, "diagnostics-verify.zip");
        var diagCount = CommercialRuntime.ExportDiagnosticBundle(diagZip);
        Require(File.Exists(diagZip) && diagCount >= 2 && new FileInfo(diagZip).Length > 200,
            $"诊断包导出失败：count={diagCount}");

        var mfSteps = _lastIntegrationRun.Steps.Count;
        var mfVerdict = _lastIntegrationRun.Summary.Verdict;

        // =========================================================================
        // 7. UX Interaction Regression Checks (StartNewSetup, Continuous Empty CTA, All Tool Tabs Gating)
        // =========================================================================
        PrepareProduction();
        Require(EmptyImportBtn.IsEnabled && (EmptyImportBtn.Content?.ToString()?.Contains("选择测量程序") == true),
            $"连续测量未选程序时画布中央主按钮应可直接选程序：{EmptyImportBtn.Content} / Enabled={EmptyImportBtn.IsEnabled}");

        var newSetupWin = new MainWindow(production: false, diagnostic: true, dataDirectory: root, startNewSetup: true);
        newSetupWin.Show();
        Require(newSetupWin.ImportImageButton.IsEnabled && newSetupWin.DatumStripButton.IsEnabled && newSetupWin.AuxToolsPanel.IsEnabled && newSetupWin.EmptyImportBtn.IsEnabled,
            "测量设定「新建」进入后应立即启用导入图像、坐标系设定与全部工具标签页。");
        newSetupWin.Close();

        // =========================================================================
        // 8. Canvas Instrument-Style UX: Smart Edge Snap, Red Outliers, SearchWidth/Arc Handles, Helper Denoising & Draggable Labels
        // =========================================================================
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        var smartMap = await _engine.ExtractSmartEdgesAsync(_setupImagePath);
        Require(smartMap.Lines.Count >= 4 && smartMap.Circles.Count >= 2,
            $"Smart Edge Snap 轮廓提取数量不足：Lines={smartMap.Lines.Count}, Circles={smartMap.Circles.Count}");
        var snappedHole = MeasurementEngine.SnapCircle(smartMap, 523, 596, 30);
        Require(snappedHole is not null && Math.Abs(snappedHole.Radius - 53.5) < 4.0,
            $"Smart Edge Snap 未能吸附到下方圆孔：{snappedHole?.Radius}");
        var snappedCrossHole = MeasurementEngine.SnapCircle(smartMap, 274, 355, 30);
        Require(snappedCrossHole is not null && Math.Abs(snappedCrossHole.Radius - 53.3) < 4.5,
            $"Smart Edge Snap 未能通过断弧聚类吸附到左上十字圆孔：{snappedCrossHole?.Radius}");
        var snappedEdge = MeasurementEngine.SnapLine(smartMap, 635, 145, 25);
        Require(snappedEdge is not null && snappedEdge.Length > 100 && snappedEdge.Polarity is "positive" or "negative",
            $"Smart Edge Snap 未能吸附到板上直边或未识别极性：{snappedEdge?.Length} / {snappedEdge?.Polarity}");

        // Regression test for narrow parallel bars/slits (e.g., ~10-16px U-bar legs):
        // Verify two closely spaced parallel edges lock to opposite polarities + tight SearchWidth and never collapse to 0 px!
        SmartSnapLine? thinEdgeA = null, thinEdgeB = null;
        double thinExpectedGap = 0;
        foreach (var la in smartMap.Lines.Where(l => l.Length is >= 55 and <= 120 && l.Polarity is "positive" or "negative"))
        {
            var adx = la.X2 - la.X1; var ady = la.Y2 - la.Y1;
            var alen = Math.Sqrt(adx * adx + ady * ady);
            var amidX = (la.X1 + la.X2) * 0.5; var amidY = (la.Y1 + la.Y2) * 0.5;
            foreach (var lb in smartMap.Lines.Where(l => l != la && l.Length is >= 55 and <= 120 && l.Polarity is "positive" or "negative"))
            {
                var bdx = lb.X2 - lb.X1; var bdy = lb.Y2 - lb.Y1;
                var blen = Math.Sqrt(bdx * bdx + bdy * bdy);
                var cos = Math.Abs((adx * bdx + ady * bdy) / (alen * blen));
                if (cos < 0.98) continue;
                var bmidX = (lb.X1 + lb.X2) * 0.5; var bmidY = (lb.Y1 + lb.Y2) * 0.5;
                var centerSep = Math.Sqrt(Math.Pow(bmidX - amidX, 2) + Math.Pow(bmidY - amidY, 2));
                if (centerSep is >= 6.0 and <= 20.0)
                {
                    thinEdgeA = la; thinEdgeB = lb; thinExpectedGap = centerSep;
                    break;
                }
            }
            if (thinEdgeA is not null) break;
        }
        Require(thinEdgeA is not null && thinEdgeB is not null, "未在样图中找到窄条双边用于线-线防跳边回归测试。");
        var ea = thinEdgeA!; var eb = thinEdgeB!;
        Require(ea.SuggestedSearchWidth < thinExpectedGap * 0.6 && eb.SuggestedSearchWidth < thinExpectedGap * 0.6,
            $"窄条边自适应搜索半宽未收窄：swA={ea.SuggestedSearchWidth}, swB={eb.SuggestedSearchWidth}, gap={thinExpectedGap:0.#}");
        var thinProg = new MeasurementProgram
        {
            Name = "窄条线间距离防跳边回归",
            ReferenceImagePath = _setupImagePath,
            Items =
            [
                new MeasurementItem { Id = "thin-a", Name = "窄边A", Kind = MeasurementKind.Line, HideLabel = true, EvaluateTolerance = false, EdgeTransition = ea.Polarity, Roi = new() { X1 = ea.X1, Y1 = ea.Y1, X2 = ea.X2, Y2 = ea.Y2, SearchWidth = ea.SuggestedSearchWidth } },
                new MeasurementItem { Id = "thin-b", Name = "窄边B", Kind = MeasurementKind.Line, HideLabel = true, EvaluateTolerance = false, EdgeTransition = eb.Polarity, Roi = new() { X1 = eb.X1, Y1 = eb.Y1, X2 = eb.X2, Y2 = eb.Y2, SearchWidth = eb.SuggestedSearchWidth } },
                new MeasurementItem { Id = "thin-d", Name = "窄条宽度", Kind = MeasurementKind.Distance, ReferenceA = "thin-a", ReferenceB = "thin-b", ValueMode = "euclidean", EvaluateTolerance = false }
            ]
        };
        var thinRun = await _engine.RunAsync(thinProg, _setupImagePath);
        var thinA = thinRun.Items.Single(r => r.ItemId == "thin-a");
        var thinB = thinRun.Items.Single(r => r.ItemId == "thin-b");
        var thinDist = thinRun.Items.Single(r => r.ItemId == "thin-d");
        Require(thinDist.Verdict == "OK" && thinDist.Value is double td && td >= 5.0 && Math.Abs(td - thinExpectedGap) < 3.0,
            $"窄条线-线发生跳边折叠：实测={thinDist.Value:0.###} px, 预期≈{thinExpectedGap:0.#} px");
        Require(thinA.RejectedEdgePoints.Count <= 4 && thinB.RejectedEdgePoints.Count <= 4,
            $"窄条线-线存在对侧干扰离群点：A剔除={thinA.RejectedEdgePoints.Count}, B剔除={thinB.RejectedEdgePoints.Count}");

        // Verify instrument-style "nearest" (中心线附近优先) prevents jumping EVEN with wide SearchWidth=14 + EdgeTransition="all"!
        var nearestWideProg = new MeasurementProgram
        {
            Name = "中心线附近优先验证",
            ReferenceImagePath = _setupImagePath,
            Items =
            [
                new MeasurementItem { Id = "nr-a", Name = "窄边A-中心优先", Kind = MeasurementKind.Line, EvaluateTolerance = false, EdgeTransition = "all", MeasureSelect = "nearest", Roi = new() { X1 = ea.X1, Y1 = ea.Y1, X2 = ea.X2, Y2 = ea.Y2, SearchWidth = 14.0 } },
                new MeasurementItem { Id = "nr-b", Name = "窄边B-中心优先", Kind = MeasurementKind.Line, EvaluateTolerance = false, EdgeTransition = "all", MeasureSelect = "nearest", Roi = new() { X1 = eb.X1, Y1 = eb.Y1, X2 = eb.X2, Y2 = eb.Y2, SearchWidth = 14.0 } },
                new MeasurementItem { Id = "nr-d", Name = "窄条宽度-中心优先", Kind = MeasurementKind.Distance, ReferenceA = "nr-a", ReferenceB = "nr-b", ValueMode = "euclidean", EvaluateTolerance = false }
            ]
        };
        var nearestRun = await _engine.RunAsync(nearestWideProg, _setupImagePath);
        var nrDist = nearestRun.Items.Single(r => r.ItemId == "nr-d");
        Require(nrDist.Verdict == "OK" && nrDist.Value is double nrd && nrd >= 5.0 && Math.Abs(nrd - thinExpectedGap) < 3.0,
            $"中心线附近优先(nearest)在宽搜索框下发生跳边：实测={nrDist.Value:0.###} px, 预期≈{thinExpectedGap:0.#} px");

        // Verify EdgeQuickBar + FlipDirection + Live Edge Strength Profile Chart + Pink Scan Arrows
        var topLineItem = _program.Items.First(i => i.Kind == MeasurementKind.Line);
        SelectItem(topLineItem.Id);
        await UpdateSelectedEdgeSettingAsync(topLineItem, polarity: "all", measureSelect: "strongest", threshold: 18);
        var strongRes = _lastRun?.Items.SingleOrDefault(r => r.ItemId == topLineItem.Id);
        if (strongRes is null) { await RunCycle(); strongRes = _lastRun!.Items.Single(r => r.ItemId == topLineItem.Id); }
        Require(strongRes.Verdict == "OK" && strongRes.EvaluationMethod.Contains("最强边缘优先", StringComparison.Ordinal),
            "最强边缘优先(strongest)评定失败：" + strongRes.EvaluationMethod);

        var origLineX1 = topLineItem.Roi.X1;
        await FlipSelectedEdgeDirectionAsync(topLineItem);
        Require(Math.Abs(topLineItem.Roi.X2 - origLineX1) < 0.01, "反转直线扫描方向未调换始终点。");
        await FlipSelectedEdgeDirectionAsync(topLineItem); // restore

        EdgeProfileToggle.IsChecked = true;
        var edgeProfile = await RefreshEdgeProfileChartAsync();
        Require(edgeProfile is not null && edgeProfile.Offsets.Length >= 17 && edgeProfile.Strengths.Max() > 15 && edgeProfile.Peaks.Any(p => p.IsSelected),
            $"实时边缘强度曲线采样异常：Offsets={edgeProfile?.Offsets.Length}, Peaks={edgeProfile?.Peaks.Count}");
        await App.ExportVisual(this, Path.Combine(root, "polish-edge-profile-pink-arrows.png"));
        EdgeProfileToggle.IsChecked = false;

        // Verify new instrument interaction alignment:
        // (a) 3-point Circle & 3-point Arc geometry + live drawing
        Require(Controls.MeasurementCanvas.TrySolve3PointCircle(new(200, 100), new(100, 200), new(200, 300), out var c3x, out var c3y, out var c3r)
            && Math.Abs(c3x - 200) < 0.01 && Math.Abs(c3y - 200) < 0.01 && Math.Abs(c3r - 100) < 0.01,
            $"3点定圆求解异常：({c3x:0.##},{c3y:0.##}) R={c3r:0.##}");
        Require(Controls.MeasurementCanvas.TrySolve3PointArc(new(300, 200), new(200, 100), new(100, 200), out var a3x, out var a3y, out var a3r, out var a3s, out var a3e)
            && Math.Abs(a3x - 200) < 0.01 && Math.Abs(a3y - 200) < 0.01 && Math.Abs(a3r - 100) < 0.01 && Math.Abs(a3s - 0) < 0.5 && Math.Abs(a3e - 180) < 0.5,
            $"3点定弧求解异常：({a3x:0.##},{a3y:0.##}) R={a3r:0.##} {a3s:0.#}°..{a3e:0.#}°");

        var itemsBefore3Pt = _program.Items.Count;
        CanvasView.SimulateThreePointDrawForVerification("arc", new(960, 260), new(900, 210), new(840, 260));
        Require(_program.Items.Count == itemsBefore3Pt + 1 && _program.Items[^1].Kind == MeasurementKind.Arc,
            "画布 3 点定弧未能创建圆弧要素。");
        var createdArc3Pt = _program.Items[^1];

        // (b) Silent LivePreviewMeasureAsync updates _lastRun without writing setup-trials files
        var trialsDir = Path.Combine(_dataDir, "setup-trials");
        var trialFilesBefore = Directory.Exists(trialsDir) ? Directory.GetFiles(trialsDir, "*", SearchOption.AllDirectories).Length : 0;
        _lastRun = null;
        await LivePreviewMeasureAsync();
        var trialFilesAfter = Directory.Exists(trialsDir) ? Directory.GetFiles(trialsDir, "*", SearchOption.AllDirectories).Length : 0;
        Require(_lastRun is not null && trialFilesAfter == trialFilesBefore,
            $"静默实时预览异常：hasRun={_lastRun is not null}, trialsBefore={trialFilesBefore}, trialsAfter={trialFilesAfter}");

        // (c) Copy/Paste (Ctrl+C / Ctrl+V) + Undo + Orphan helper cleanup on delete
        SelectItem(createdArc3Pt.Id);
        Require(CopySelectedItem(), "Ctrl+C 复制选中要素失败。");
        var pastedArc = PasteCopiedItem();
        Require(pastedArc is not null && pastedArc.Id != createdArc3Pt.Id && Math.Abs(pastedArc.Roi.CenterX - createdArc3Pt.Roi.CenterX) > 10,
            "Ctrl+V 粘贴要素未产生偏移副本。");
        SelectItem(pastedArc!.Id);
        Require(DeleteSelectedItem() == 1, "删除粘贴副本失败。");
        SelectItem(createdArc3Pt.Id);
        Require(DeleteSelectedItem() == 1, "删除 3 点圆弧失败。");

        // Orphan HideLabel helper cleanup when deleting composite Distance
        var helperLine = new MeasurementItem { Name = "临时隐形线", Kind = MeasurementKind.Line, HideLabel = true, Roi = new() { X1 = 100, Y1 = 100, X2 = 200, Y2 = 100 } };
        var tempDist = new MeasurementItem { Name = "临时组合距", Kind = MeasurementKind.Distance, ReferenceA = helperLine.Id, ReferenceB = topLineItem.Id };
        _program.Items.Add(helperLine);
        _program.Items.Add(tempDist);
        RefreshProgram(tempDist.Id);
        var removedWithOrphan = DeleteSelectedItem();
        Require(removedWithOrphan == 2 && !_program.Items.Any(x => x.Id == helperLine.Id),
            $"删除组合尺寸时未自动清理孤立隐藏辅助线：removed={removedWithOrphan}");

        // Deleting ONE constituent helper of a composite pair (e.g. 圆A of 圆-圆) MUST cascade to the Distance AND clean its orphaned partner 圆B,
        // while preserving any partner that is still referenced by another measurement!
        var pairCircA = new MeasurementItem { Name = "组合圆A", Kind = MeasurementKind.Circle, HideLabel = true, Roi = new() { CenterX = 200, CenterY = 200, Radius = 25, SearchWidth = 8 } };
        var pairCircB = new MeasurementItem { Name = "组合圆B", Kind = MeasurementKind.Circle, HideLabel = true, Roi = new() { CenterX = 320, CenterY = 200, Radius = 25, SearchWidth = 8 } };
        var pairDist = new MeasurementItem { Name = "临时圆心距", Kind = MeasurementKind.Distance, ReferenceA = pairCircA.Id, ReferenceB = pairCircB.Id };
        _program.Items.AddRange([pairCircA, pairCircB, pairDist]);
        RefreshProgram(pairCircA.Id);
        var removedWholePair = DeleteSelectedItem(forceCascade: true);
        Require(removedWholePair == 3 && !_program.Items.Any(x => x.Id == pairCircA.Id || x.Id == pairCircB.Id || x.Id == pairDist.Id),
            $"删除组合圆之一时未将整组（圆A + 圆心距 + 配套圆B）一并清理：removed={removedWholePair}");

        var sharedCircA = new MeasurementItem { Name = "共享组圆A", Kind = MeasurementKind.Circle, HideLabel = true, Roi = new() { CenterX = 200, CenterY = 200, Radius = 25, SearchWidth = 8 } };
        var sharedCircB = new MeasurementItem { Name = "共享组圆B", Kind = MeasurementKind.Circle, HideLabel = true, Roi = new() { CenterX = 320, CenterY = 200, Radius = 25, SearchWidth = 8 } };
        var sharedDist1 = new MeasurementItem { Name = "共享圆心距1", Kind = MeasurementKind.Distance, ReferenceA = sharedCircA.Id, ReferenceB = sharedCircB.Id };
        var sharedDist2 = new MeasurementItem { Name = "共享圆到线2", Kind = MeasurementKind.Distance, ReferenceA = sharedCircB.Id, ReferenceB = topLineItem.Id };
        _program.Items.AddRange([sharedCircA, sharedCircB, sharedDist1, sharedDist2]);
        RefreshProgram(sharedCircA.Id);
        var removedUnsharedOnly = DeleteSelectedItem(forceCascade: true);
        Require(removedUnsharedOnly == 2 && !_program.Items.Any(x => x.Id == sharedCircA.Id || x.Id == sharedDist1.Id) &&
                _program.Items.Any(x => x.Id == sharedCircB.Id) && _program.Items.Any(x => x.Id == sharedDist2.Id),
            $"删除组合圆A时误删了仍被其他测量引用的共享圆B：removed={removedUnsharedOnly}");
        SelectItem(sharedDist2.Id);
        Require(DeleteSelectedItem() == 2 && !_program.Items.Any(x => x.Id == sharedCircB.Id),
            "清理最后一个引用共享圆B的测量项时未同步清理孤立圆B。");

        // (d) Linked Secondary Highlight + DistanceQuickBar Jump Chips + Symmetric Tolerance Auto-Fill
        await LivePreviewMeasureAsync();
        var firstDist = _program.Items.First(i => i.Kind == MeasurementKind.Distance);
        SelectItem(firstDist.Id);
        Require(CanvasView.SecondaryHighlightIds.Contains(firstDist.ReferenceA) && CanvasView.SecondaryHighlightIds.Contains(firstDist.ReferenceB),
            "选中距离项时画布未联动高亮其引用的源要素。");
        Require(DistanceQuickBar.Visibility == System.Windows.Visibility.Visible && DistRefABtn.Visibility == System.Windows.Visibility.Visible && DistRefBBtn.Visibility == System.Windows.Visibility.Visible,
            "选中距离项时右上角浮条未显示源要素快捷跳转按钮（调A/调B）。");
        LowerToleranceBox.Text = "0";
        UpperToleranceBox.Text = "0.25";
        UpperTolerance_LostFocus(UpperToleranceBox, new System.Windows.RoutedEventArgs());
        Require(LowerToleranceBox.Text == "0", $"单边公差 [0, +0.25] 不应被 LostFocus 静默覆盖：实际={LowerToleranceBox.Text}");
        await App.ExportVisual(this, Path.Combine(root, "polish-distance-linked-refs.png"));

        // Verify RejectedEdgePoints, HideLabel denoising, SearchWidth handle edit, and Draggable LabelOffset persistence
        var uxCircle = _program.Items.First(i => i.Kind == MeasurementKind.Circle);
        uxCircle.IgnorePointCount = 4;
        var uxLine = _program.Items.First(i => i.Kind == MeasurementKind.Line);
        uxLine.HideLabel = true;
        var uxDist = _program.Items.First(i => i.Kind == MeasurementKind.Distance);
        OnCanvasLabelMoved(uxDist.Id, 65, -45);
        OnCanvasSearchWidthEdited(uxCircle.Id, 20.0);
        Require(Math.Abs(uxCircle.Roi.SearchWidth - 20.0) < 0.01 && uxDist.LabelOffsetX == 65 && uxDist.LabelOffsetY == -45,
            "搜索半宽句柄更新或标注框拖拽偏移未生效。");
        await RunCycle();
        var uxCircleRes = _lastRun!.Items.Single(i => i.ItemId == uxCircle.Id);
        Require(uxCircleRes.RejectedEdgePoints.Count >= 4,
            $"剔除的离群边缘点未回传画布显示：{uxCircleRes.RejectedEdgePoints.Count}");
        SelectItem(uxCircle.Id);
        RefreshOverlays();
        var hiddenLineOv = CanvasView.Overlays.Single(o => o.Id == uxLine.Id);
        Require(string.IsNullOrEmpty(hiddenLineOv.Label), "未选中辅助边线时应自动降噪隐藏其文字标签。");
        await App.ExportVisual(this, Path.Combine(root, "polish-canvas-smart-ux.png"));

        var uxProgPath = Path.Combine(root, "polish-smart-ux.fmprog");
        await SaveProgramAt(uxProgPath);
        await OpenProgramForMode(uxProgPath);
        var reopenedDist = _program.Items.Single(i => i.Id == uxDist.Id);
        var reopenedHelper = _program.Items.Single(i => i.Id == uxLine.Id);
        Require(reopenedDist.LabelOffsetX == 65 && reopenedDist.LabelOffsetY == -45 && reopenedHelper.HideLabel,
            "标注框拖拽偏移或辅助线降噪标记保存重开后丢失。");

        // =========================================================================
        // 9. Package A & B: Distance Min/Max/XY, MCC Outer Shaft, External MMC,
        //    One-Sided Tolerance & Cpk, Annotated Report Embedding (HTML/XLSX),
        //    Hot-Folder Continuous Auto-Inspection & Smart Contour Auto-Measure (mm)
        // =========================================================================
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        await RunCycle();
        var ccDist = _program.Items.First(i => i.Kind == MeasurementKind.Distance &&
            _program.Items.Any(a => a.Id == i.ReferenceA && a.Kind == MeasurementKind.Circle) &&
            _program.Items.Any(b => b.Id == i.ReferenceB && b.Kind == MeasurementKind.Circle));
        var dCenter = _lastRun!.Items.Single(r => r.ItemId == ccDist.Id).Value!.Value;

        SelectItem(ccDist.Id);
        await SwitchDistanceModeAsync(ccDist, "minimum");
        var dMinRes = _lastRun!.Items.Single(r => r.ItemId == ccDist.Id);
        var dMin = dMinRes.Value!.Value;
        Require(dMin < dCenter - 90 && dMinRes.EvaluationMethod.Contains("最小距离", StringComparison.Ordinal),
            $"圆-圆最小壁厚距异常：center={dCenter:0.##}, min={dMin:0.##}, method={dMinRes.EvaluationMethod}");

        await SwitchDistanceModeAsync(ccDist, "maximum");
        var dMaxRes = _lastRun!.Items.Single(r => r.ItemId == ccDist.Id);
        var dMax = dMaxRes.Value!.Value;
        Require(dMax > dCenter + 90 && Math.Abs((dMax + dMin) / 2.0 - dCenter) < 1.5 && dMaxRes.EvaluationMethod.Contains("最大跨距", StringComparison.Ordinal),
            $"圆-圆最大跨距异常：center={dCenter:0.##}, max={dMax:0.##}, method={dMaxRes.EvaluationMethod}");

        await SwitchDistanceModeAsync(ccDist, "x");
        var dX = _lastRun!.Items.Single(r => r.ItemId == ccDist.Id).Value!.Value;
        Require(dX > 10 && dX < dCenter, $"距离 X 投影异常：x={dX:0.##}, center={dCenter:0.##}");
        await SwitchDistanceModeAsync(ccDist, "minimum"); // Leave on minimum for annotated report visual!

        // External shaft MMC bonus verification (sizeUpper - actualSize) + One-Sided Tolerance + One-Sided Cpk
        var extCircle = _program.Items.First(i => i.Kind == MeasurementKind.Circle);
        var extCircleRes0 = _lastRun!.Items.Single(r => r.ItemId == extCircle.Id);
        var extActual = extCircleRes0.Value!.Value;
        var extCenter = extCircleRes0.Geometry[0];
        extCircle.Nominal = extActual;
        extCircle.LowerTolerance = -0.2;
        extCircle.UpperTolerance = 2.0; // sizeUpper = extActual + 2.0 -> external MMC bonus = +2.0 (internal MMC bonus would be +0.2)
        extCircle.EvaluateTolerance = true;
        extCircle.EvaluateLowerTolerance = true;
        extCircle.EvaluateUpperTolerance = false; // One-sided lower-only test!

        var extMmcPos = new MeasurementItem
        {
            Name = "外轴MMC位置度",
            Kind = MeasurementKind.Position,
            ReferenceA = extCircle.Id,
            MaterialCondition = "MMC",
            MaterialFeatureType = "external",
            SizeReferenceId = extCircle.Id,
            TargetX = extCenter.X + 0.5, // Position = 2 * 0.5 = 1.0 px; base upper = 0.2 -> needs >0.8 bonus (only external MMC gives +2.0!)
            TargetY = extCenter.Y,
            Nominal = 0,
            LowerTolerance = 0,
            UpperTolerance = 0.2,
            EvaluateTolerance = true,
            EvaluateLowerTolerance = false,
            EvaluateUpperTolerance = true
        };
        _program.Datum.Enabled = false;
        _program.Items.Add(extMmcPos);
        await RunCycle();
        var extCircleRunRes = _lastRun!.Items.Single(r => r.ItemId == extCircle.Id);
        var extMmcRes = _lastRun!.Items.Single(r => r.ItemId == extMmcPos.Id);
        Require(extCircleRunRes.Verdict == "OK" && extCircleRunRes.HasLowerLimit && !extCircleRunRes.HasUpperLimit,
            "单边仅限下限公差判定或标记异常。");
        Require(extMmcRes.Verdict == "OK" && !extMmcRes.HasLowerLimit && extMmcRes.HasUpperLimit &&
                extMmcRes.EvaluationMethod.Contains("外轴/外宽基准", StringComparison.Ordinal) && extMmcRes.UpperLimit > 1.8,
            $"外轴 MMC 实体补偿未按外轴公式放宽公差：{extMmcRes.Verdict}, 上限={extMmcRes.UpperLimit:0.###}, {extMmcRes.EvaluationMethod}");

        // One-sided SPC Cpk (Cpu) verification
        var oneSidedRun2 = JsonSerializer.Deserialize<RunResult>(JsonSerializer.Serialize(_lastRun!))!;
        oneSidedRun2.Timestamp = DateTimeOffset.Now.AddSeconds(3);
        oneSidedRun2.Items.Single(r => r.ItemId == extMmcPos.Id).Value = (extMmcRes.Value ?? 1.0) + 0.12;
        var oneSidedStats = ProductionStatistics.Analyze([new("os1.json", _lastRun!), new("os2.json", oneSidedRun2)], extMmcPos.Id, 6);
        Require(oneSidedStats.Cp is null && oneSidedStats.Cpk is double osCpk && double.IsFinite(osCpk) && oneSidedStats.LowerLimit is null && oneSidedStats.UpperLimit is double,
            $"单边上限公差统计 Cpk 计算异常：Cp={oneSidedStats.Cp}, Cpk={oneSidedStats.Cpk}");

        // MCC (Minimum Circumscribed Circle) verification on calibrated 86x70px ellipse (expected MCC = 2*86/9.6 = 17.9167 mm)
        var precBoard = Path.Combine(root, "precision-board.fmcal");
        var precTarget = Path.Combine(root, "precision-target.png");
        double mccMeasuredMm = 0;
        if (File.Exists(precBoard) && File.Exists(precTarget))
        {
            var mccProg = new MeasurementProgram
            {
                Name = "外轴MCC验证",
                ReferenceImagePath = precTarget,
                Calibration = ProgramStorage.LoadCalibration(precBoard),
                Items =
                [
                    new MeasurementItem
                    {
                        Name = "椭圆外轴MCC直径",
                        Kind = MeasurementKind.Circle,
                        ValueMode = "minimum-circumscribed",
                        Roi = new() { CenterX = 320, CenterY = 315, Radius = 78, SearchWidth = 18 },
                        EdgeTransition = "positive", MeasureSelect = "first", EdgeThreshold = 15, CaliperCount = 96,
                        Nominal = 17.917, LowerTolerance = -0.15, UpperTolerance = 0.15, EvaluateTolerance = true
                    }
                ]
            };
            var mccRun = await _engine.RunAsync(mccProg, precTarget);
            var mccItem = mccRun.Items[0];
            mccMeasuredMm = mccItem.Value ?? 0;
            Require(mccItem.Verdict == "OK" && mccItem.Unit == "mm" && Math.Abs(mccMeasuredMm - 17.9167) < 0.08 &&
                    mccItem.EvaluationMethod.Contains("MCC", StringComparison.Ordinal),
                $"最小外接圆 MCC 精度异常：实测 {mccMeasuredMm:0.####} mm (期望 17.917 mm), {mccItem.EvaluationMethod}");
        }

        // Report Auto-Embedded Annotated Workpiece Image (HTML + Excel DrawingML + Preview)
        var annReportWin = new ReportWindow(_lastRun!, new SingleReportOptions { Title = "带标注实测图检验报告", CompanyName = "质检中心" }, _program) { Owner = this };
        App.PrepareHiddenVerification(annReportWin);
        annReportWin.Show();
        await App.ExportVisual(annReportWin, Path.Combine(root, "polish-report-annotated.png"));
        var annOpts = annReportWin.GetCurrentOptionsForVerification();
        annReportWin.Close();
        Require(annOpts.AnnotatedImagePng is { Length: > 5000 }, "报告窗口未自动渲染带标注工件实测图 PNG。");
        File.WriteAllBytes(Path.Combine(root, "polish-annotated-embed.png"), annOpts.AnnotatedImagePng!);
        var annHtml = SingleMeasurementReport.BuildHtml(_lastRun!, annOpts);
        Require(annHtml.Contains("data:image/png;base64,", StringComparison.Ordinal) && annHtml.Contains("工件实测标注图", StringComparison.Ordinal),
            "HTML 报告未内嵌带标注工件实测图。");
        var annXlsxPath = Path.Combine(root, "polish-annotated-report.xlsx");
        ExportFormats.WriteXlsxReport(_lastRun!, annXlsxPath, annOpts);
        using (var z = ZipFile.OpenRead(annXlsxPath))
        {
            Require(z.GetEntry("xl/media/image1.png") is not null && z.GetEntry("xl/drawings/drawing1.xml") is not null &&
                    z.GetEntry("xl/worksheets/_rels/sheet1.xml.rels") is not null,
                "Excel (.xlsx) 报告未正确嵌入带标注工件实测图 DrawingML 部件。");
        }

        // Hot-Folder Continuous Auto-Inspection verification
        var hotDir = Path.Combine(root, "polish-hotfolder");
        Directory.CreateDirectory(hotDir);
        PrepareProduction();
        await OpenProgramForMode(face1Prog);
        StartHotFolderWatch(hotDir);
        File.Copy(refImg, Path.Combine(hotDir, "hot-01.png"), true);
        File.Copy(repoImg, Path.Combine(hotDir, "hot-02.png"), true);
        var waitDeadline = Environment.TickCount64 + 15000;
        while (HotFolderMeasuredCount < 2 && Environment.TickCount64 < waitDeadline)
            await Task.Delay(120);
        var hotCount = HotFolderMeasuredCount;
        var hotVerdict = _lastRun?.Verdict ?? "未测出";
        StopHotFolderWatch();
        Require(hotCount >= 2 && hotVerdict == "OK", $"热目录监控自动连测未完成：已测 {hotCount} 张，末次判定 {hotVerdict}");

        // Upgraded Smart-Contour Automatic Measurement (Circles + Lines + Arcs + Calibrated mm)
        var autoSmartWin = new AutomaticMeasurementWindow() { Owner = this };
        App.PrepareHiddenVerification(autoSmartWin);
        autoSmartWin.Show();
        var smartAutoRes = await autoSmartWin.RunForVerificationAsync(refImg, new AutomaticMeasurementOptions
        {
            DetectionMode = "smart-contours",
            DetectCircles = true,
            DetectLines = true,
            DetectArcs = true,
            IncludeCenterDistances = true
        });
        var smartAutoCircles = smartAutoRes.Measurement.Items.Count(i => i.Kind == MeasurementKind.Circle && i.Verdict == "OK");
        var smartAutoLines = smartAutoRes.Measurement.Items.Count(i => i.Kind == MeasurementKind.Line && i.Verdict == "OK");
        Require(smartAutoRes.Measurement.Verdict == "OK" && smartAutoCircles >= 3 && smartAutoLines >= 4,
            $"智能轮廓自动测量特征不足：Circles={smartAutoCircles}, Lines={smartAutoLines}, Verdict={smartAutoRes.Measurement.Verdict}");
        await App.ExportVisual(autoSmartWin, Path.Combine(root, "polish-auto-smart-contours.png"));

        // Verify Auto-Measure -> Setup Program one-click conversion
        var convertedAutoProg = autoSmartWin.BuildConvertedProgram();
        Require(convertedAutoProg.Items.Count >= 6 &&
                convertedAutoProg.Items.Any(i => i.Kind == MeasurementKind.Circle) &&
                convertedAutoProg.Items.Any(i => i.Kind == MeasurementKind.Line) &&
                convertedAutoProg.Items.Any(i => i.Kind == MeasurementKind.Distance),
            $"自动测量转程序内容不足：Items={convertedAutoProg.Items.Count}");

        string autoCalUnit = "px";
        if (File.Exists(precBoard) && File.Exists(precTarget))
        {
            var calAutoRes = await autoSmartWin.RunForVerificationAsync(precTarget, new AutomaticMeasurementOptions
            {
                DetectionMode = "smart-contours",
                DetectCircles = true,
                DetectLines = true,
                DetectArcs = false,
                MinimumLineLength = 50,
                Calibration = ProgramStorage.LoadCalibration(precBoard)
            });
            autoCalUnit = calAutoRes.Measurement.Unit;
            Require(calAutoRes.Measurement.Verdict == "OK" && autoCalUnit == "mm",
                $"自动测量标定 mm 单位未生效：{calAutoRes.Measurement.Verdict}, Unit={autoCalUnit}");
        }
        autoSmartWin.Close();

        // Load converted Auto-Measure program into Setup Mode and verify measurement + Quick Tolerance Popover + Line-Point + Drag-Drop + Dark ToolLibraryWindow
        await LoadConvertedProgramAsync(convertedAutoProg);
        await LivePreviewMeasureAsync();
        Require(_lastRun is not null && _lastRun.Items.Count == convertedAutoProg.Items.Count && _lastRun.Items.Any(i => i.Verdict == "OK"),
            $"自动测量转入设定页后试测失败：Verdict={_lastRun?.Verdict}");

        // Quick Tolerance Popover on canvas
        var convCircle = _program.Items.First(i => i.Kind == MeasurementKind.Circle);
        SelectItem(convCircle.Id);
        QuickTolToggle_Click(this, new System.Windows.RoutedEventArgs());
        Require(QuickTolPanel.Visibility == System.Windows.Visibility.Visible, "画布就地快捷公差浮窗未打开。");
        QuickTolUseMeasured_Click(this, new System.Windows.RoutedEventArgs());
        QuickTolLowBox.Text = "0";
        QuickTolHighBox.Text = "2.5";
        QuickTolHigh_LostFocus(QuickTolHighBox, new System.Windows.RoutedEventArgs());
        Require(QuickTolLowBox.Text == "0", $"快捷公差浮窗不应静默覆盖单边公差 [0, +2.5]：{QuickTolLowBox.Text}");
        QuickTolLowBox.Text = "-2.5";
        await App.ExportVisual(this, Path.Combine(root, "polish-quick-tolerance-popover.png"));
        QuickTolApply_Click(this, new System.Windows.RoutedEventArgs());
        Require(convCircle.EvaluateTolerance && Math.Abs(convCircle.LowerTolerance + 2.5) < 0.01 && Math.Abs(convCircle.UpperTolerance - 2.5) < 0.01,
            "就地快捷公差浮窗应用失败。");

        // Guided Line-Point distance creation (existing line + dragged edge-point)
        var convLine = _program.Items.First(i => i.Kind == MeasurementKind.Line);
        var itemsBeforeLp = _program.Items.Count;
        GuidedDistance_Click(BtnLinePoint, new System.Windows.RoutedEventArgs());
        OnOverlaySelected(convLine.Id);
        RegionDrawn("edge-point", 420, 140, 420, 185);
        Require(_program.Items.Count == itemsBeforeLp + 2 &&
                _program.Items[^2].Kind == MeasurementKind.Point &&
                _program.Items[^1].Kind == MeasurementKind.Distance,
            "线-点一键引导工具未能自动创建边缘点与点到线距离。");
        var createdEdgePt = _program.Items[^2];
        var createdLpDist = _program.Items[^1];

        // Regression 1: EdgePoint must show EdgeQuickBar when selected
        SelectItem(createdEdgePt.Id);
        Require(EdgeQuickBar.Visibility == System.Windows.Visibility.Visible, "选中边缘点时未显示边缘扫描快捷条。");

        // Regression 2: Manual Measure + Circle-Point reverse order (Point first -> Circle second) + overlapping hit-test
        var manualPtBefore = _program.Items.Count;
        var overlapCenterItem = new MeasurementItem
        {
            Name = "圆心重合点",
            Kind = MeasurementKind.CircleCenter,
            ReferenceA = convCircle.Id
        };
        _program.Items.Add(overlapCenterItem);
        await LivePreviewMeasureAsync();
        var ccPtRes = _lastRun!.Items.Single(r => r.ItemId == overlapCenterItem.Id);
        Require(ccPtRes.Geometry.Count == 1, "圆心点未生成。");

        // Hit-test compatibility filter: when a Point sits exactly on a Circle's center, guided point selection MUST pick the Point!
        CanvasView.GuidedFlowActive = true;
        CanvasView.GuidedFirstId = "";
        CanvasView.GuidedAcceptKind = "point";
        var hitAtCenter = CanvasView.HitTestCompatibleGuidedOverlay(new System.Windows.Point(ccPtRes.Geometry[0].X, ccPtRes.Geometry[0].Y));
        Require(hitAtCenter is not null && hitAtCenter.Id == overlapCenterItem.Id,
            $"重叠拾取未优先命中兼容点要素：命中 {hitAtCenter?.Id} (期望 {overlapCenterItem.Id})");
        CanvasView.GuidedFlowActive = false;
        CanvasView.GuidedAcceptKind = "";

        // Manual Measure toggle + Circle-Point (Circle -> Manual single-click Point) + X/Y orthogonal geometry verification
        ManualMeasureQuickSwitch.IsChecked = true;
        GuidedDistance_Click(BtnCirclePoint, new System.Windows.RoutedEventArgs());
        OnOverlaySelected(convCircle.Id);
        Require(CanvasView.DrawingTool == "point", $"开启手动测量后圆-点第 2 步未切为手动单点模式：{CanvasView.DrawingTool}");
        var cRes0 = _lastRun!.Items.Single(r => r.ItemId == convCircle.Id);
        var mPtX = cRes0.Geometry[0].X + cRes0.Radius + 40.0;
        var mPtY = cRes0.Geometry[0].Y + 30.0;
        RegionDrawn("point", mPtX, mPtY, mPtX, mPtY);
        var cpDist = _program.Items[^1];
        var cpManPt = _program.Items[^2];
        Require(cpManPt.Kind == MeasurementKind.Point && cpManPt.ManualMeasurement && cpDist.Kind == MeasurementKind.Distance,
            "圆-点手动测量单点创建失败。");
        await LivePreviewMeasureAsync();
        var cpCenterVal = _lastRun!.Items.Single(r => r.ItemId == cpDist.Id).Value!.Value;
        await SwitchDistanceModeAsync(cpDist, "minimum");
        var cpMinRes = _lastRun!.Items.Single(r => r.ItemId == cpDist.Id);
        Require(Math.Abs(cpMinRes.Value!.Value - (cpCenterVal - cRes0.Radius)) < 0.05,
            $"圆-点最小距不准确：min={cpMinRes.Value:0.###}, 期望={cpCenterVal - cRes0.Radius:0.###}");
        await SwitchDistanceModeAsync(cpDist, "maximum");
        var cpMaxRes = _lastRun!.Items.Single(r => r.ItemId == cpDist.Id);
        Require(Math.Abs(cpMaxRes.Value!.Value - (cpCenterVal + cRes0.Radius)) < 0.05,
            $"圆-点最大距不准确：max={cpMaxRes.Value:0.###}, 期望={cpCenterVal + cRes0.Radius:0.###}");
        await SwitchDistanceModeAsync(cpDist, "x");
        var cpXRes = _lastRun!.Items.Single(r => r.ItemId == cpDist.Id);
        Require(cpXRes.Geometry.Count == 2 &&
                Math.Abs(cpXRes.Geometry[1].Y - cpXRes.Geometry[0].Y) < 1e-3 &&
                Math.Abs(Math.Abs(cpXRes.Geometry[1].X - cpXRes.Geometry[0].X) - cpXRes.Value!.Value) < 1e-2 &&
                cpXRes.ExtensionLines.Count == 1,
            $"圆-点 X 投影箭头或尺寸界线异常：val={cpXRes.Value:0.###}, dy={Math.Abs(cpXRes.Geometry[1].Y - cpXRes.Geometry[0].Y):0.###}, ext={cpXRes.ExtensionLines.Count}");

        // Extension line verification when Circle-Line perpendicular foot lies outside a slanted line segment (just like user screenshot!)
        var extSlantLine = new MeasurementItem
        {
            Name = "斜边参考线",
            Kind = MeasurementKind.Line,
            ManualMeasurement = true,
            Roi = new() { X1 = cRes0.Geometry[0].X + 180, Y1 = cRes0.Geometry[0].Y - 120, X2 = cRes0.Geometry[0].X + 250, Y2 = cRes0.Geometry[0].Y - 190 }
        };
        var extCircLineDist = new MeasurementItem
        {
            Name = "圆到斜边延长距",
            Kind = MeasurementKind.Distance,
            ReferenceA = convCircle.Id,
            ReferenceB = extSlantLine.Id,
            ValueMode = "euclidean"
        };
        _program.Items.AddRange([extSlantLine, extCircLineDist]);
        await LivePreviewMeasureAsync();
        var extClRes = _lastRun!.Items.Single(r => r.ItemId == extCircLineDist.Id);
        Require(extClRes.ExtensionLines.Count == 1 && extClRes.ExtensionLines[0].Count == 2,
            $"圆到斜边垂足出界时未生成延长虚线：extCount={extClRes.ExtensionLines.Count}");
        SelectItem(extCircLineDist.Id);
        await App.ExportVisual(this, Path.Combine(root, "polish-distance-extension-lines.png"));
        _program.Items.RemoveAll(i => i.Id == extSlantLine.Id || i.Id == extCircLineDist.Id);
        await SwitchDistanceModeAsync(cpDist, "y");
        var cpYRes = _lastRun!.Items.Single(r => r.ItemId == cpDist.Id);
        Require(cpYRes.Geometry.Count == 2 &&
                Math.Abs(cpYRes.Geometry[1].X - cpYRes.Geometry[0].X) < 1e-3 &&
                Math.Abs(Math.Abs(cpYRes.Geometry[1].Y - cpYRes.Geometry[0].Y) - cpYRes.Value!.Value) < 1e-2,
            $"圆-点 Y 投影箭头未垂直对齐或长度不等：val={cpYRes.Value:0.###}, dx={Math.Abs(cpYRes.Geometry[1].X - cpYRes.Geometry[0].X):0.###}");

        // Reverse order Circle-Point: click Point FIRST, then Circle SECOND!
        ManualMeasureQuickSwitch.IsChecked = false;
        GuidedDistance_Click(BtnCirclePoint, new System.Windows.RoutedEventArgs());
        OnOverlaySelected(cpManPt.Id);
        Require(_guidedFlow is { FirstId: not null } && _guidedFlow.ResolvedStep2Accept == "circle",
            "圆-点引导工具反向先选点时未自动切换第 2 步为选圆。");
        OnOverlaySelected(convCircle.Id);
        var cpReverseDist = _program.Items[^1];
        Require(cpReverseDist.Kind == MeasurementKind.Distance && cpReverseDist.ReferenceA == cpManPt.Id && cpReverseDist.ReferenceB == convCircle.Id,
            "圆-点反向拾取未成功创建距离项。");

        // Non-parallel Line-Line (> 5° angle) must succeed in euclidean, minimum, and maximum modes with arrow length == value
        var tiltedLineA = new MeasurementItem { Name = "斜边A", Kind = MeasurementKind.Line, ManualMeasurement = true, Roi = new() { X1 = 200, Y1 = 200, X2 = 400, Y2 = 200 } };
        var tiltedLineB = new MeasurementItem { Name = "斜边B", Kind = MeasurementKind.Line, ManualMeasurement = true, Roi = new() { X1 = 200, Y1 = 240, X2 = 400, Y2 = 300 } };
        var tiltedDist = new MeasurementItem { Name = "非平行线距", Kind = MeasurementKind.Distance, ReferenceA = tiltedLineA.Id, ReferenceB = tiltedLineB.Id, ValueMode = "euclidean" };
        _program.Items.AddRange([tiltedLineA, tiltedLineB, tiltedDist]);
        await LivePreviewMeasureAsync();
        var tdEuc = _lastRun!.Items.Single(r => r.ItemId == tiltedDist.Id);
        Require(tdEuc.Verdict != "未测出" && tdEuc.Value is double tvEuc && Math.Abs(tvEuc - 70.0) < 0.05,
            $"非平行线默认中点垂距失败：verdict={tdEuc.Verdict}, val={tdEuc.Value}, msg={tdEuc.Message}");
        SelectItem(tiltedDist.Id);
        await SwitchDistanceModeAsync(tiltedDist, "minimum");
        var tdMin = _lastRun!.Items.Single(r => r.ItemId == tiltedDist.Id);
        Require(tdMin.Value is double tvMin && Math.Abs(tvMin - 40.0) < 0.05, $"非平行线最小距异常：{tdMin.Value}");
        await SwitchDistanceModeAsync(tiltedDist, "maximum");
        var tdMax = _lastRun!.Items.Single(r => r.ItemId == tiltedDist.Id);
        Require(tdMax.Value is double tvMax && Math.Abs(tvMax - 100.0) < 0.05, $"非平行线最大距异常：{tdMax.Value}");

        // Clean up temporary regression items so subsequent polish flow stays clean
        _program.Items.RemoveAll(i => i.Id is var id && (id == overlapCenterItem.Id || id == cpManPt.Id || id == cpDist.Id || id == cpReverseDist.Id || id == tiltedLineA.Id || id == tiltedLineB.Id || id == tiltedDist.Id || id == createdLpDist.Id || id == createdEdgePt.Id));
        _ = manualPtBefore;

        // Guided Line-Line Step-1 clean instrument-style feedback (no cluttered "已锁定" label), right-click step-back & ROI separation
        await LivePreviewMeasureAsync();
        var itemsBeforeStep1 = _program.Items.Count;
        GuidedDistance_Click(BtnLineLine, new System.Windows.RoutedEventArgs());
        RegionDrawn("line", 340, 115, 920, 115);
        var step1Id = CanvasView.GuidedFirstId;
        var step1OverlayImmediate = CanvasView.Overlays.FirstOrDefault(o => o.Id == step1Id);
        Require(!string.IsNullOrEmpty(step1Id) && step1OverlayImmediate is not null &&
                !step1OverlayImmediate.Label.Contains("已锁定", StringComparison.Ordinal) &&
                ActiveToolTitleText.Text.Contains("2/2", StringComparison.Ordinal),
            $"线-线第 1 步在已有测量结果时未干净显示到画布：step1Id={step1Id}, hasOv={step1OverlayImmediate is not null}, label={step1OverlayImmediate?.Label}");
        await LivePreviewMeasureAsync();
        await App.ExportVisual(this, Path.Combine(root, "polish-guided-step1-feedback.png"));

        // Right-click in Step 2 must step back to Step 1 and cleanly remove the temporary auto-created Step-1 helper
        OnCanvasRightClickCancel();
        Require(string.IsNullOrEmpty(CanvasView.GuidedFirstId) &&
                _guidedFlow is { FirstId: null } &&
                _program.Items.Count == itemsBeforeStep1 &&
                !_program.Items.Any(i => i.Id == step1Id) &&
                ActiveToolTitleText.Text.Contains("1/2", StringComparison.Ordinal),
            $"线-线第 2 步右键撤回失败：items={_program.Items.Count} (期望 {itemsBeforeStep1}), guidedFirst={CanvasView.GuidedFirstId}");
        ClearActiveTool();
        Require(_guidedFlow is null && !CanvasView.GuidedFlowActive, "退出引导工具后未清理 GuidedFlowActive 状态。");

        // Verify ROI box stays strictly where manually dragged (never snaps back onto fitted edge!) + ManualMeasure switch sync + Redraw direct mode
        SelectItem(convLine.Id);
        var origRoiY1 = convLine.Roi.Y1;
        var origRoiMidX = (convLine.Roi.X1 + convLine.Roi.X2) * 0.5;
        var origRoiMidY = (convLine.Roi.Y1 + convLine.Roi.Y2) * 0.5;
        CanvasView.SimulateHandleDragForVerification(convLine.Id, "move", origRoiMidX, origRoiMidY + 5.0);
        await LivePreviewMeasureAsync();
        var shiftedLineOv = CanvasView.Overlays.Single(o => o.Id == convLine.Id);
        Require(shiftedLineOv.RoiY1.HasValue && Math.Abs(shiftedLineOv.RoiY1.Value - (origRoiY1 + 5.0)) < 0.2,
            $"手动平移直线 ROI 后搜索框被吸附回弹：期望 RoiY1={origRoiY1 + 5.0:0.##}，实际={shiftedLineOv.RoiY1}");

        ManualMeasureQuickSwitch.IsChecked = true;
        Require(ManualMeasureToggle.IsChecked == true && IsManualMeasureOn, "开启底栏「手动测量」开关后未同步到工具引导条。");
        ManualMeasureToggle.IsChecked = false;
        Require(ManualMeasureQuickSwitch.IsChecked != true && !IsManualMeasureOn, "关闭「手动测量」开关后未同步到底栏。");
        Redraw_Click(this, new System.Windows.RoutedEventArgs());
        Require(CanvasView.DrawingTool == "line" && !CanvasView.GuidedFlowActive, "进入「重画区域」模式后未切换为直接手动绘制。");
        ClearActiveTool();
        Require(CanvasView.DrawingTool == "select", "退出重画区域后未恢复选择模式。");

        // ToolLibraryWindow with live pink search band & independent single-side/ring handle editing (before & after Apply-Preview)
        var previewToolWin = CreateToolEditor(convCircle);
        App.PrepareHiddenVerification(previewToolWin);
        previewToolWin.Show();
        var initToolCirc = previewToolWin.ApplyDraftForVerification();
        var origCircIn = initToolCirc.Roi.Radius - initToolCirc.Roi.SearchWidth;
        var targetCircOut = initToolCirc.Roi.Radius + initToolCirc.Roi.SearchWidth + 14.0;
        previewToolWin.PreviewCanvasForVerification.SimulateHandleDragForVerification("draft", "sw-circle-out", initToolCirc.Roi.CenterX + targetCircOut, initToolCirc.Roi.CenterY);
        var editedToolCirc = previewToolWin.ApplyDraftForVerification();
        Require(Math.Abs((editedToolCirc.Roi.Radius - editedToolCirc.Roi.SearchWidth) - origCircIn) < 0.3 &&
                Math.Abs((editedToolCirc.Roi.Radius + editedToolCirc.Roi.SearchWidth) - targetCircOut) < 0.3,
            $"工具编辑窗独立拖圆外粉框未生效：got [{editedToolCirc.Roi.Radius - editedToolCirc.Roi.SearchWidth:0.##}, {editedToolCirc.Roi.Radius + editedToolCirc.Roi.SearchWidth:0.##}]");
        await previewToolWin.PreviewForVerificationAsync();
        var postPreviewTargetIn = Math.Max(6.0, origCircIn - 6.0);
        previewToolWin.PreviewCanvasForVerification.SimulateHandleDragForVerification("draft", "sw-circle-in", editedToolCirc.Roi.CenterX + postPreviewTargetIn, editedToolCirc.Roi.CenterY);
        var editedToolCirc2 = previewToolWin.ApplyDraftForVerification();
        Require(Math.Abs((editedToolCirc2.Roi.Radius - editedToolCirc2.Roi.SearchWidth) - postPreviewTargetIn) < 0.3 &&
                Math.Abs((editedToolCirc2.Roi.Radius + editedToolCirc2.Roi.SearchWidth) - targetCircOut) < 0.3,
            $"工具编辑窗预览后独立拖圆内粉框未生效：got [{editedToolCirc2.Roi.Radius - editedToolCirc2.Roi.SearchWidth:0.##}, {editedToolCirc2.Roi.Radius + editedToolCirc2.Roi.SearchWidth:0.##}]");
        await App.ExportVisual(previewToolWin, Path.Combine(root, "polish-tool-library-handles.png"));
        previewToolWin.Close();

        var previewLineWin = CreateToolEditor(convLine);
        App.PrepareHiddenVerification(previewLineWin);
        previewLineWin.Show();
        var initToolLine = previewLineWin.ApplyDraftForVerification();
        var tlDx = initToolLine.Roi.X2 - initToolLine.Roi.X1;
        var tlDy = initToolLine.Roi.Y2 - initToolLine.Roi.Y1;
        var tlLen = Math.Sqrt(tlDx * tlDx + tlDy * tlDy);
        var tlNx = -tlDy / tlLen; var tlNy = tlDx / tlLen;
        var tlMidX = (initToolLine.Roi.X1 + initToolLine.Roi.X2) * 0.5;
        var tlMidY = (initToolLine.Roi.Y1 + initToolLine.Roi.Y2) * 0.5;
        var origSwLine = initToolLine.Roi.SearchWidth;
        previewLineWin.PreviewCanvasForVerification.SimulateHandleDragForVerification("draft", "sw+", tlMidX + tlNx * (origSwLine + 12.0), tlMidY + tlNy * (origSwLine + 12.0));
        var editedToolLine = previewLineWin.ApplyDraftForVerification();
        Require(Math.Abs(editedToolLine.Roi.SearchWidth - (origSwLine + 6.0)) < 0.3,
            $"工具编辑窗独立拖直线粉框未生效：expected SW={origSwLine + 6.0:0.##}, got {editedToolLine.Roi.SearchWidth:0.##}");
        await previewLineWin.PreviewForVerificationAsync();
        previewLineWin.PreviewCanvasForVerification.SimulateHandleDragForVerification("draft", "sw-", tlMidX - tlNx * (origSwLine + 8.0), tlMidY - tlNy * (origSwLine + 8.0));
        var editedToolLine2 = previewLineWin.ApplyDraftForVerification();
        Require(Math.Abs(editedToolLine2.Roi.SearchWidth - (origSwLine + 10.0)) < 0.35,
            $"工具编辑窗预览后独立拖直线负侧粉框未生效：expected SW={origSwLine + 10.0:0.##}, got {editedToolLine2.Roi.SearchWidth:0.##}");
        previewLineWin.Close();

        var tempArcForEdit = new MeasurementItem
        {
            Name = "圆弧编辑验证",
            Kind = MeasurementKind.Arc,
            Roi = new() { CenterX = 523, CenterY = 596, Radius = 54, SearchWidth = 10, StartAngleDegrees = 20, EndAngleDegrees = 160 }
        };
        var previewArcWin = CreateToolEditor(tempArcForEdit);
        App.PrepareHiddenVerification(previewArcWin);
        previewArcWin.Show();
        previewArcWin.PreviewCanvasForVerification.SimulateHandleDragForVerification("draft", "arc-p3", 523 + 54 * Math.Cos(175 * Math.PI / 180.0), 596 - 54 * Math.Sin(175 * Math.PI / 180.0));
        var editedToolArc = previewArcWin.ApplyDraftForVerification();
        Require(Math.Abs(editedToolArc.Roi.EndAngleDegrees - 175.0) < 1.5,
            $"工具编辑窗拖圆弧 3 点句柄未生效：expected End≈175°, got {editedToolArc.Roi.EndAngleDegrees:0.##}°");
        previewArcWin.Close();

        // Drag-and-Drop image file & program file
        var droppedImgOk = await HandleDroppedFileAsync(refImg);
        var droppedProgOk = await HandleDroppedFileAsync(uxProgPath);
        Require(droppedImgOk && droppedProgOk, $"拖放文件载入失败：img={droppedImgOk}, prog={droppedProgOk}");

        // =========================================================================
        // 10. Phase 1 (2D Complete Toolkit + ROI Mask) & Phase 2 (DXF Profile,
        //     Roundness Polar Plot, Tolerance Tables, DXF Export)
        // =========================================================================
        // 10a. Exact ground-truth backlit synthetic industrial workpiece (Corner R32, Chamfer C30/45°, Stadium Slot 220x70 R35 C150, Hole D100)
        var advPartPath = Path.Combine(root, "polish-advanced-part.png");
        RenderAdvanced2DTestPart(advPartPath);
        var advProg = new MeasurementProgram
        {
            Name = "高阶2D工具精度验收",
            ReferenceImagePath = advPartPath,
            Items =
            [
                new MeasurementItem { Id = "gt-top", Name = "顶边基准", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 160, Y1 = 90, X2 = 740, Y2 = 90, SearchWidth = 10 }, EdgeThreshold = 20 },
                new MeasurementItem { Id = "gt-left", Name = "左边基准", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 110, Y1 = 140, X2 = 110, Y2 = 510, SearchWidth = 10 }, EdgeThreshold = 20 },
                new MeasurementItem { Id = "gt-right", Name = "右边基准", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 790, Y1 = 140, X2 = 790, Y2 = 510, SearchWidth = 10 }, EdgeThreshold = 20 },
                new MeasurementItem { Id = "gt-slot-top", Name = "槽上直边", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 262, Y1 = 275, X2 = 398, Y2 = 275, SearchWidth = 10 }, EdgeThreshold = 20 },
                new MeasurementItem { Id = "gt-slot-bot", Name = "槽下直边", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 262, Y1 = 345, X2 = 398, Y2 = 345, SearchWidth = 10 }, EdgeThreshold = 20 },
                new MeasurementItem { Id = "gt-corner-r", Name = "左上角R", Kind = MeasurementKind.CornerRadius, ReferenceA = "gt-top", ReferenceB = "gt-left", ValueMode = "radius", EvaluateTolerance = false },
                new MeasurementItem { Id = "gt-chamfer-c", Name = "右上C面尺寸", Kind = MeasurementKind.Chamfer, ReferenceA = "gt-top", ReferenceB = "gt-right", ValueMode = "c-size", EvaluateTolerance = false },
                new MeasurementItem { Id = "gt-chamfer-ang", Name = "右上C面角度", Kind = MeasurementKind.Chamfer, ReferenceA = "gt-top", ReferenceB = "gt-right", ValueMode = "angle", EvaluateTolerance = false },
                new MeasurementItem { Id = "gt-chamfer-on-fillet", Name = "误用C面测圆角", Kind = MeasurementKind.Chamfer, ReferenceA = "gt-top", ReferenceB = "gt-left", ValueMode = "c-size", EvaluateTolerance = false },
                new MeasurementItem { Id = "gt-corner-r-on-chamfer", Name = "误用角R测倒角", Kind = MeasurementKind.CornerRadius, ReferenceA = "gt-top", ReferenceB = "gt-right", ValueMode = "radius", EvaluateTolerance = false },
                new MeasurementItem { Id = "gt-slot-l", Name = "槽孔总长", Kind = MeasurementKind.Slot, ReferenceA = "gt-slot-top", ReferenceB = "gt-slot-bot", ValueMode = "length", EvaluateTolerance = false },
                new MeasurementItem { Id = "gt-slot-w", Name = "槽孔宽度", Kind = MeasurementKind.Slot, ReferenceA = "gt-slot-top", ReferenceB = "gt-slot-bot", ValueMode = "width", EvaluateTolerance = false },
                new MeasurementItem { Id = "gt-slot-c", Name = "槽孔圆心距", Kind = MeasurementKind.Slot, ReferenceA = "gt-slot-top", ReferenceB = "gt-slot-bot", ValueMode = "center-distance", EvaluateTolerance = false },
                new MeasurementItem { Id = "gt-slot-r", Name = "槽孔端R", Kind = MeasurementKind.Slot, ReferenceA = "gt-slot-top", ReferenceB = "gt-slot-bot", ValueMode = "radius", EvaluateTolerance = false },
                new MeasurementItem { Id = "gt-area", Name = "圆孔面积", Kind = MeasurementKind.AreaPerimeter, ValueMode = "area", Roi = new() { X1 = 550, Y1 = 235, X2 = 700, Y2 = 385 }, EdgeThreshold = 20 },
                new MeasurementItem { Id = "gt-perim", Name = "圆孔周长", Kind = MeasurementKind.AreaPerimeter, ValueMode = "perimeter", Roi = new() { X1 = 550, Y1 = 235, X2 = 700, Y2 = 385 }, EdgeThreshold = 20 }
            ]
        };
        var advRun = await _engine.RunAsync(advProg, advPartPath);
        double ValOf(string id) => advRun.Items.Single(x => x.ItemId == id).Value ?? throw new InvalidOperationException($"项目 {id} 未测出：{advRun.Items.Single(x => x.ItemId == id).Message}");
        var gtCornerR = ValOf("gt-corner-r");
        var gtChamferC = ValOf("gt-chamfer-c");
        var gtChamferAng = ValOf("gt-chamfer-ang");
        var gtSlotL = ValOf("gt-slot-l");
        var gtSlotW = ValOf("gt-slot-w");
        var gtSlotC = ValOf("gt-slot-c");
        var gtSlotR = ValOf("gt-slot-r");
        var gtArea = ValOf("gt-area");
        var gtPerim = ValOf("gt-perim");
        Require(Math.Abs(gtCornerR - 32.0) < 1.5, $"角 R 精度异常：实测 {gtCornerR:0.###} (理论 32.0)");
        var chItem = advRun.Items.Single(x => x.ItemId == "gt-chamfer-c");
        Require(Math.Abs(gtChamferC - 30.0) < 1.5 && Math.Abs(gtChamferAng - 45.0) < 1.5,
            $"C 面精度异常：C={gtChamferC:0.###} (理论 30.0), 角度={gtChamferAng:0.##}° (理论 45°), Method={chItem.EvaluationMethod}, Msg={chItem.Message}");
        var chOnFillet = advRun.Items.Single(x => x.ItemId == "gt-chamfer-on-fillet");
        Require(chOnFillet.Verdict == "未测出" && chOnFillet.Message.Contains("角 R", StringComparison.Ordinal) && chOnFillet.Geometry.Count == 1,
            $"C 面工具应识别并拒测平滑倒圆角并保留拐角定位点：Verdict={chOnFillet.Verdict}, Geom={chOnFillet.Geometry.Count}, Msg={chOnFillet.Message}");
        var chFailLabel = OverlayBuilder.FormatOverlayLabel(chOnFillet, null, "", "name-value", (v, _) => v.ToString("0.###"));
        Require(chFailLabel.Contains("请改用「角 R」", StringComparison.Ordinal), $"C 面误测圆角的画布标签未提示改用角 R：{chFailLabel}");
        var rOnChamfer = advRun.Items.Single(x => x.ItemId == "gt-corner-r-on-chamfer");
        Require(rOnChamfer.Verdict == "未测出" && rOnChamfer.Message.Contains("C 面", StringComparison.Ordinal) && rOnChamfer.Geometry.Count == 1,
            $"角 R 工具应识别并拒测平面倒角并保留拐角定位点：Verdict={rOnChamfer.Verdict}, Geom={rOnChamfer.Geometry.Count}, Msg={rOnChamfer.Message}");
        var rFailLabel = OverlayBuilder.FormatOverlayLabel(rOnChamfer, null, "", "name-value", (v, _) => v.ToString("0.###"));
        Require(rFailLabel.Contains("请改用「C 面」", StringComparison.Ordinal), $"角 R 误测倒角的画布标签未提示改用 C 面：{rFailLabel}");
        Require(Math.Abs(gtSlotL - 220.0) < 1.5 && Math.Abs(gtSlotW - 70.0) < 1.2 && Math.Abs(gtSlotC - 150.0) < 1.5 && Math.Abs(gtSlotR - 35.0) < 1.2,
            $"槽孔精度异常：L={gtSlotL:0.##}, W={gtSlotW:0.##}, C={gtSlotC:0.##}, R={gtSlotR:0.##}");
        var expectedArea = Math.PI * 50.0 * 50.0;
        var expectedPerim = 2.0 * Math.PI * 50.0;
        Require(Math.Abs(gtArea - expectedArea) / expectedArea < 0.025 && Math.Abs(gtPerim - expectedPerim) / expectedPerim < 0.025,
            $"面积/周长精度异常：Area={gtArea:0.#} (理论 {expectedArea:0.#}), Perim={gtPerim:0.##} (理论 {expectedPerim:0.##})");

        // 10b. Real camera image (local-fixtures/plate-ref): ExtremePoint, CombineLine, CombineCircle, CornerRadius, AreaPerimeter & ROI Mask
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        var plateTopItem = _program.Items.First(i => i.Id == "plate-top");
        var circleAItem = _program.Items.First(i => i.Id == "circle-a");

        var extremeTop = new MeasurementItem { Id = "p1-ext-top", Name = "圆孔最上极点", Kind = MeasurementKind.ExtremePoint, ValueMode = "top", EvaluateTolerance = false, Roi = new() { X1 = 455, Y1 = 528, X2 = 591, Y2 = 664 } };
        var extremeDist = new MeasurementItem { Id = "p1-ext-dist", Name = "极点到顶边距", Kind = MeasurementKind.Distance, ReferenceA = extremeTop.Id, ReferenceB = plateTopItem.Id, ValueMode = "euclidean", EvaluateTolerance = false };
        var combSegA = new MeasurementItem { Id = "p1-cl-a", Name = "结合边左段", Kind = MeasurementKind.Line, HideLabel = true, EvaluateTolerance = false, Roi = new() { X1 = 200, Y1 = 152, X2 = 460, Y2 = 148, SearchWidth = 12 } };
        var combSegB = new MeasurementItem { Id = "p1-cl-b", Name = "结合边右段", Kind = MeasurementKind.Line, HideLabel = true, EvaluateTolerance = false, Roi = new() { X1 = 660, Y1 = 145, X2 = 1050, Y2 = 138, SearchWidth = 12 } };
        var combLine = new MeasurementItem { Id = "p1-comb-line", Name = "顶部结合直线", Kind = MeasurementKind.CombineLine, ReferenceA = combSegA.Id, ReferenceB = combSegB.Id, EvaluateTolerance = false };
        var combArcA = new MeasurementItem { Id = "p1-cc-a", Name = "结合弧上段", Kind = MeasurementKind.Arc, HideLabel = true, EvaluateTolerance = false, Roi = new() { CenterX = 523, CenterY = 596, Radius = 54, StartAngleDegrees = 20, EndAngleDegrees = 160, SearchWidth = 12 } };
        var combArcB = new MeasurementItem { Id = "p1-cc-b", Name = "结合弧下段", Kind = MeasurementKind.Arc, HideLabel = true, EvaluateTolerance = false, Roi = new() { CenterX = 523, CenterY = 596, Radius = 54, StartAngleDegrees = 200, EndAngleDegrees = 340, SearchWidth = 12 } };
        var combCircle = new MeasurementItem { Id = "p1-comb-circ", Name = "双弧结合圆", Kind = MeasurementKind.CombineCircle, ReferenceA = combArcA.Id, ReferenceB = combArcB.Id, ValueMode = "diameter", EvaluateTolerance = false };
        var rrTop = new MeasurementItem { Id = "p1-rr-top", Name = "方孔上直边", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 245, Y1 = 539, X2 = 310, Y2 = 538, SearchWidth = 10 } };
        var rrLeft = new MeasurementItem { Id = "p1-rr-left", Name = "方孔左直边", Kind = MeasurementKind.Line, HideLabel = true, IsAutoHelper = true, EvaluateTolerance = false, Roi = new() { X1 = 227, Y1 = 558, X2 = 228, Y2 = 642, SearchWidth = 10 } };
        var realCornerR = new MeasurementItem { Id = "p1-real-r", Name = "方孔角R", Kind = MeasurementKind.CornerRadius, ReferenceA = rrTop.Id, ReferenceB = rrLeft.Id, ValueMode = "radius", EvaluateTolerance = false };
        var realChamferReject = new MeasurementItem { Id = "p1-real-c-rej", Name = "方孔误测C面", Kind = MeasurementKind.Chamfer, ReferenceA = rrTop.Id, ReferenceB = rrLeft.Id, ValueMode = "c-size", EvaluateTolerance = false };
        var realArea = new MeasurementItem { Id = "p1-real-area", Name = "下方孔面积", Kind = MeasurementKind.AreaPerimeter, ValueMode = "area", EvaluateTolerance = false, Roi = new() { X1 = 455, Y1 = 528, X2 = 591, Y2 = 664 } };
        var realCirc = new MeasurementItem { Id = "p1-circ", Name = "圆孔真圆度", Kind = MeasurementKind.Circularity, ReferenceA = circleAItem.Id, ValueMode = "minimum-zone", Nominal = 0, LowerTolerance = 0, UpperTolerance = 1.5, EvaluateTolerance = true, EvaluateLowerTolerance = false, EvaluateUpperTolerance = true };
        _program.Items.AddRange([extremeTop, extremeDist, combSegA, combSegB, combLine, combArcA, combArcB, combCircle, rrTop, rrLeft, realCornerR, realChamferReject, realArea, realCirc]);
        RefreshProgram(plateTopItem.Id);

        // Add ROI Mask on plate-top via live canvas RegionDrawn("mask", ...) flow
        RegionDrawn("mask", 480, 120, 660, 180);
        await RunCycle();
        var maskedTopRes = _lastRun!.Items.Single(x => x.ItemId == plateTopItem.Id);
        var extTopRes = _lastRun.Items.Single(x => x.ItemId == extremeTop.Id);
        var extDistRes = _lastRun.Items.Single(x => x.ItemId == extremeDist.Id);
        var combLineRes = _lastRun.Items.Single(x => x.ItemId == combLine.Id);
        var combCircRes = _lastRun.Items.Single(x => x.ItemId == combCircle.Id);
        var realCornerRes = _lastRun.Items.Single(x => x.ItemId == realCornerR.Id);
        var realChamferRejRes = _lastRun.Items.Single(x => x.ItemId == realChamferReject.Id);
        var realAreaRes = _lastRun.Items.Single(x => x.ItemId == realArea.Id);
        var realCircRes = _lastRun.Items.Single(x => x.ItemId == realCirc.Id);

        Require(maskedTopRes.Verdict == "OK" && maskedTopRes.RejectedEdgePoints.Count > 0 && maskedTopRes.EvaluationMethod.Contains("已屏蔽", StringComparison.Ordinal),
            $"ROI 局部屏蔽未生效：Verdict={maskedTopRes.Verdict}, Rej={maskedTopRes.RejectedEdgePoints.Count}, Method={maskedTopRes.EvaluationMethod}");
        Require(CanvasView.Overlays.Single(o => o.Id == plateTopItem.Id).MaskRects is { Count: 1 }, "画布未渲染 ROI 局部屏蔽框。");
        Require(extTopRes.Verdict == "OK" && extTopRes.Geometry.Count == 1 && Math.Abs(extTopRes.Geometry[0].Y - 542.5) < 4.0 && extDistRes.Verdict == "OK",
            $"最大/最小极值点或极点距离异常：pt={extTopRes.Geometry.FirstOrDefault()}, dist={extDistRes.Value}");
        Require(combLineRes.Verdict == "OK" && combLineRes.Value is double clSpan && clSpan > 780 && combLineRes.EdgePoints.Count >= 16,
            $"线的结合异常：span={combLineRes.Value}, pts={combLineRes.EdgePoints.Count}");
        Require(combCircRes.Verdict == "OK" && combCircRes.Value is double ccDia && Math.Abs(ccDia - 107.0) < 2.5,
            $"圆的结合异常：dia={combCircRes.Value}");
        Require(realCornerRes.Verdict == "OK" && realCornerRes.Value is double rcR && rcR is >= 20 and <= 30,
            $"实拍图双线角 R 识别异常：R={realCornerRes.Value} ({realCornerRes.Message})");
        Require(realChamferRejRes.Verdict == "未测出" && realChamferRejRes.Message.Contains("角 R", StringComparison.Ordinal),
            $"实拍图圆角方孔不应被误判为 C 面：Verdict={realChamferRejRes.Verdict}, Val={realChamferRejRes.Value}, Msg={realChamferRejRes.Message}");
        Require(realAreaRes.Verdict == "OK" && realAreaRes.Value is double ra && Math.Abs(ra - Math.PI * 53.5 * 53.5) / (Math.PI * 53.5 * 53.5) < 0.04,
            $"实拍图闭合面积异常：Area={realAreaRes.Value}");
        SelectItem(plateTopItem.Id);
        await App.ExportVisual(this, Path.Combine(root, "polish-phase1-tools-mask.png"));
        CanvasView.ZoomStep(2.0);
        await App.ExportVisual(this, Path.Combine(root, "polish-zoomed-minimap.png"));
        CanvasView.FitToView();

        // 10c. Phase 2 Killer #1: DXF Export & Round-Trip Parse Verification
        var exportedDxfPath = Path.Combine(root, "polish-exported-measured.dxf");
        var exportedEntities = DxfExporter.ExportRunToDxf(_lastRun, _program, exportedDxfPath, flipYForCad: true);
        var reparsedDxf = DxfImporter.Parse(exportedDxfPath);
        Require(exportedEntities >= 6 && reparsedDxf.Entities.Count >= 6 && reparsedDxf.CircleCount >= 2 && reparsedDxf.LineCount >= 2,
            $"DXF 导出/回读异常：exported={exportedEntities}, parsed={reparsedDxf.Entities.Count}, circles={reparsedDxf.CircleCount}, lines={reparsedDxf.LineCount}");

        // 10d. Phase 2 Killer #2: DXF Profile Comparison (Best-Fit ICP + Color-Coded Deviation Whiskers)
        var nominalDxfPath = Path.Combine(root, "polish-nominal-profile.dxf");
        DxfImporter.WriteSampleDxf(nominalDxfPath,
        [
            ("circle", 523.0, 596.0, 0, 0, 52.8), // Slightly tighter nominal radius to generate vivid green/red deviation whiskers
            ("circle", 274.0, 355.0, 0, 0, 53.3),
            ("line", 180.0, 153.0, 1090.0, 138.0, 0),
            ("line", 180.0, 722.0, 1100.0, 704.0, 0)
        ]);
        _program.CadOverlay = new CadOverlaySettings
        {
            Enabled = true,
            DxfPath = nominalDxfPath,
            Scale = 1.0,
            OffsetX = 2.0,
            OffsetY = -1.5,
            FlipY = false
        };
        RefreshCadOverlay();
        var profileItem = new MeasurementItem
        {
            Id = "p2-dxf-profile",
            Name = "圆孔DXF轮廓度",
            Kind = MeasurementKind.Profile,
            ValueMode = "best-fit",
            Roi = new() { X1 = 455, Y1 = 528, X2 = 591, Y2 = 664 },
            Nominal = 0,
            LowerTolerance = 0,
            UpperTolerance = 2.5,
            EvaluateTolerance = true,
            EvaluateLowerTolerance = false,
            EvaluateUpperTolerance = true
        };
        _program.Items.Add(profileItem);
        await RunCycle();
        var profileRes = _lastRun!.Items.Single(x => x.ItemId == profileItem.Id);
        Require(profileRes.Verdict == "OK" && profileRes.Value is double profVal && profVal > 0 && profVal < 2.5 &&
                profileRes.SampleGeometry.Count >= 20 && profileRes.SampleResults.Count == profileRes.SampleGeometry.Count &&
                profileRes.ProfileMaxPositive.HasValue && profileRes.ProfileMaxNegative.HasValue,
            $"DXF 轮廓度比对异常：Verdict={profileRes.Verdict}, Val={profileRes.Value}, Samples={profileRes.SampleGeometry.Count}, Msg={profileRes.Message}");
        SelectItem(profileItem.Id);
        await App.ExportVisual(this, Path.Combine(root, "polish-phase2-dxf-profile.png"));

        // 10e. Phase 2 Killer #3: Roundness Polar Plot Window + PNG + Automatic HTML Report Embedding
        var polarPng = Controls.RoundnessPolarChart.RenderToPng(realCircRes, 0, 640, 480);
        Require(polarPng is { Length: > 3000 }, $"真圆度极坐标图 PNG 渲染异常：bytes={polarPng?.Length}");
        var polarWin = new RoundnessPolarWindow(_lastRun, realCirc.Id) { Owner = this };
        App.PrepareHiddenVerification(polarWin);
        polarWin.Show();
        await App.ExportVisual(polarWin, Path.Combine(root, "polish-phase2-roundness-polar.png"));
        polarWin.Close();

        var polarRepWin = new ReportWindow(_lastRun, new SingleReportOptions { Title = "含真圆度极坐标检验报告", CompanyName = "质检中心" }, _program) { Owner = this };
        App.PrepareHiddenVerification(polarRepWin);
        polarRepWin.Show();
        var polarRepOpts = polarRepWin.GetCurrentOptionsForVerification();
        polarRepWin.Close();
        Require(polarRepOpts.PolarChartPng is { Length: > 3000 }, "报告窗口未自动附带真圆度极坐标放大图。");
        var polarRepHtml = SingleMeasurementReport.BuildHtml(_lastRun, polarRepOpts);
        Require(polarRepHtml.Contains("真圆度极坐标放大图", StringComparison.Ordinal), "HTML 检验报告未嵌入真圆度极坐标图区块。");

        // 10f. Phase 2 Killer #4: Standard & User Tolerance Table (.fmtol Save/Load/Apply + UI Window)
        var customTolPath = Path.Combine(ToleranceTableStore.DefaultFolder(root), "客户精密标准.fmtol");
        var customTol = new ToleranceTablePreset
        {
            Name = "客户精密标准",
            Description = "自动化验收自定义分段公差表",
            LinearBands = [new(10, 0.03), new(50, 0.08), new(200, 0.15), new(1000, 0.30)],
            AngleBands = [new(10000, 0.25)]
        };
        ToleranceTableStore.Save(customTol, customTolPath);
        var loadedTol = ToleranceTableStore.Load(customTolPath);
        Require(loadedTol.LinearBands.Count == 4 && Math.Abs(loadedTol.LookupLinear(107.0) - 0.15) < 1e-6 && Math.Abs(loadedTol.LookupAngle(45.0) - 0.25) < 1e-6,
            "自定义 .fmtol 公差表保存重读或查表失败。");
        var tolCloneProg = ProgramStorage.Snapshot(_program);
        var tolUpdatedCount = ToleranceTableStore.ApplyToProgram(tolCloneProg, _lastRun, loadedTol, fillMissingNominal: true, with80PercentWarning: true);
        var tolCircleAfter = tolCloneProg.Items.Single(i => i.Id == circleAItem.Id);
        Require(tolUpdatedCount >= 4 && Math.Abs(tolCircleAfter.UpperTolerance - 0.15) < 1e-6 && Math.Abs(tolCircleAfter.LowerTolerance + 0.15) < 1e-6 && tolCircleAfter.WarningUpperTolerance is double wu && Math.Abs(wu - 0.12) < 1e-6,
            $"公差表一键套用失败：updated={tolUpdatedCount}, tol=±{tolCircleAfter.UpperTolerance}, warn={tolCircleAfter.WarningUpperTolerance}");
        var tolWin = new ToleranceTableWindow(root) { Owner = this };
        App.PrepareHiddenVerification(tolWin);
        tolWin.Show();
        await App.ExportVisual(tolWin, Path.Combine(root, "polish-phase2-tolerance-table.png"));
        tolWin.Close();

        // 10g. 1-to-1 instrument Manual Screen Layout Verification (Pages 4-2 Setup & 8-2 Single Measurement)
        ToolsTabs.SelectedIndex = 0;
        CloseSelectedPane_Click(this, new System.Windows.RoutedEventArgs());
        Require(BottomResultsBorder.Visibility == System.Windows.Visibility.Collapsed && SelectedFeaturePane.Visibility == System.Windows.Visibility.Collapsed,
            "测量设定主画面默认应全高显示黑色画布且展示4列无边框工具网格。");
        await App.ExportVisual(this, Path.Combine(root, "polish-instrument-setup-main.png"));

        var singleVerifyWin = new MainWindow(production: false, diagnostic: true, dataDirectory: root, single: true);
        singleVerifyWin.Show();
        await singleVerifyWin.LoadImage(refImg);
        Require(singleVerifyWin.ProgramMetaBox.Visibility == System.Windows.Visibility.Collapsed &&
                singleVerifyWin.BottomResultsBorder.Visibility == System.Windows.Visibility.Collapsed &&
                singleVerifyWin.TemplateGroupPanel.Visibility == System.Windows.Visibility.Collapsed,
            "单品测量画面应隐藏测量设定数据栏与底部表格并保持全高黑色画布。");
        await App.ExportVisual(singleVerifyWin, Path.Combine(root, "polish-instrument-single-main.png"));
        singleVerifyWin.Close();

        // 10h. Regression Verification: Tool Parameter Editing/Apply Immediate Effect + instrument Manual Single-Segment Mode
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        await LivePreviewMeasureAsync();
        var paramCircle = _program.Items.First(i => i.Kind == MeasurementKind.Circle);
        paramCircle.EvaluateTolerance = false;
        paramCircle.ValueOffset = 0;
        paramCircle.ValueMode = "diameter";
        paramCircle.MeasureSelect = "nearest";
        await LivePreviewMeasureAsync();
        var baseDiaRes = _lastRun!.Items.Single(r => r.ItemId == paramCircle.Id);
        var baseDiaVal = baseDiaRes.Value!.Value;
        Require(baseDiaRes.Verdict == "OK", "基准圆直径试测应为 OK。");

        // (1a) Unrounded Nominal rounding in QuickTolApply_Click MUST NOT falsely auto-enable EvaluateTolerance when user did not edit tolerance!
        paramCircle.Nominal = 23.456789123;
        paramCircle.EvaluateTolerance = false;
        SelectItem(paramCircle.Id);
        QuickTolApply_Click(this, new System.Windows.RoutedEventArgs());
        Require(!paramCircle.EvaluateTolerance, "未修改公差字段时点击应用不应因小数舍入误差误启用公差判定。");

        // (1b) QuickTolApply_Click MUST auto-enable EvaluateTolerance when user edits Nominal/Limits while previously unchecked,
        //      and ValueOffset compensation MUST immediately shift measured value!
        SelectItem(paramCircle.Id);
        Require(QuickTolEvalBox.IsChecked == false, "未启用公差项应显示未勾选公差判定。");
        QuickTolNomBox.Text = "10.0";
        QuickTolLowBox.Text = "-0.5";
        QuickTolHighBox.Text = "0.5";
        QuickOffsetBox.Text = "2.5";
        QuickTolApply_Click(this, new System.Windows.RoutedEventArgs());
        await LivePreviewMeasureAsync();
        var afterTolRes = _lastRun!.Items.Single(r => r.ItemId == paramCircle.Id);
        Require(paramCircle.EvaluateTolerance && afterTolRes.Verdict == "NG",
            $"修改设计值/公差后点击应用未自动生效并判 NG：eval={paramCircle.EvaluateTolerance}, verdict={afterTolRes.Verdict}");
        Require(Math.Abs(afterTolRes.Value!.Value - (baseDiaVal + 2.5)) < 0.05,
            $"补偿值修改未生效：base={baseDiaVal:0.###}, after={afterTolRes.Value:0.###}");

        // (1c) ConfirmSelectedPane_Click (blue 确定 button) MUST auto-apply dirty edits instead of silently discarding them,
        //      and zero-width positive shifted tolerance (+3 / +3) MUST be rejected cleanly!
        SelectItem(paramCircle.Id);
        QuickTolLowBox.Text = "3";
        QuickTolHighBox.Text = "3";
        QuickTolEvalBox.IsChecked = true;
        var rejectedZeroWidth = false;
        try { await TryApplySelectedPaneEditsAsync(onlyIfDirty: false); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("区间宽度为 0", StringComparison.Ordinal)) { rejectedZeroWidth = true; }
        Require(rejectedZeroWidth, "下偏差=+3、上偏差=+3 零宽度正偏公差未被拦截提醒。");

        PopulateQuickTolPanel();
        SelectItem(paramCircle.Id);
        QuickWidthBox.Text = "14";
        QuickOffsetBox.Text = "1.25";
        Require(await TryApplySelectedPaneEditsAsync(onlyIfDirty: true), "蓝色「确定」自动保存脏字段失败。");
        Require(Math.Abs(paramCircle.Roi.SearchWidth - 14.0) < 0.01 && Math.Abs(paramCircle.ValueOffset - 1.25) < 0.01,
            $"蓝色「确定」未保存修改后的半宽与补偿值：sw={paramCircle.Roi.SearchWidth}, offset={paramCircle.ValueOffset}");

        // (2) Circle quick mode switch (diameter -> radius -> MIC even under MeasureSelect="nearest"!)
        paramCircle.ValueOffset = 0;
        paramCircle.EvaluateTolerance = false;
        CircleQuickMode_Click(CircModeRadBtn, new System.Windows.RoutedEventArgs());
        await LivePreviewMeasureAsync();
        var radVal = _lastRun!.Items.Single(r => r.ItemId == paramCircle.Id).Value!.Value;
        Require(Math.Abs(radVal - baseDiaVal * 0.5) < 0.1, $"圆切换半径模式未生效：dia={baseDiaVal:0.###}, rad={radVal:0.###}");

        CircleQuickMode_Click(CircModeMicBtn, new System.Windows.RoutedEventArgs());
        await LivePreviewMeasureAsync();
        var micRes = _lastRun!.Items.Single(r => r.ItemId == paramCircle.Id);
        Require(micRes.Verdict == "OK" && micRes.Value is double micVal && micVal > 0 && micVal <= baseDiaVal + 1.0,
            $"中心附近(nearest)下切换最大内切圆(MIC)失败：{micRes.Verdict} / {micRes.Message}");
        paramCircle.ValueMode = "diameter";

        // (3) EdgeQuickParamsApply_Click (SearchWidth + EdgeThreshold) & FitMethod (huber / tukey) under priority selection
        QuickWidthBox.Text = "16";
        QuickThresholdBox.Text = "22";
        EdgeQuickParamsApply_Click(this, new System.Windows.RoutedEventArgs());
        Require(Math.Abs(paramCircle.Roi.SearchWidth - 16.0) < 0.01 && Math.Abs(paramCircle.EdgeThreshold - 22.0) < 0.01,
            "右侧面板搜索半宽与边缘阈值应用未生效。");
        paramCircle.FitMethod = "huber";
        await LivePreviewMeasureAsync();
        var huberRes = _lastRun!.Items.Single(r => r.ItemId == paramCircle.Id);
        Require(huberRes.Verdict == "OK" && huberRes.EvaluationMethod.Contains("Huber", StringComparison.Ordinal),
            "Huber 稳健拟合未生效：" + huberRes.EvaluationMethod);
        paramCircle.FitMethod = "tukey";
        await LivePreviewMeasureAsync();
        var tukeyRes = _lastRun!.Items.Single(r => r.ItemId == paramCircle.Id);
        Require(tukeyRes.Verdict == "OK" && tukeyRes.EvaluationMethod.Contains("Tukey", StringComparison.Ordinal),
            "Tukey 稳健拟合未生效：" + tukeyRes.EvaluationMethod);

        // (3b) Independent outer / inner circle ring drag + concentric center-ring drag + collapsed edge expander by default
        SelectItem(paramCircle.Id);
        Require(EdgeParamsExpander.IsExpanded == false, "选中圆要素时，边缘抽取参数折叠栏默认应收起保持面板清爽。");
        Require(EdgeCircleModePanel.Visibility == System.Windows.Visibility.Visible && QuickTolPanel.Visibility == System.Windows.Visibility.Visible,
            "圆输出方式与名称/公差卡片应直接置顶可见。");
        paramCircle.Roi.Radius = 60.0;
        paramCircle.Roi.SearchWidth = 10.0;
        RefreshOverlays();
        // Drag outer ring from R_out=70 -> 90: inner ring MUST stay fixed at 50!
        CanvasView.SimulateHandleDragForVerification(paramCircle.Id, "sw-circle-out", paramCircle.Roi.CenterX + 90.0, paramCircle.Roi.CenterY);
        var inAfterOut = paramCircle.Roi.Radius - paramCircle.Roi.SearchWidth;
        var outAfterOut = paramCircle.Roi.Radius + paramCircle.Roi.SearchWidth;
        Require(Math.Abs(inAfterOut - 50.0) < 0.25 && Math.Abs(outAfterOut - 90.0) < 0.25,
            $"独立拖外粉圆时内粉圆不应变化：expected [50, 90], got [{inAfterOut:0.##}, {outAfterOut:0.##}]");
        RefreshOverlays();
        // Drag inner ring from R_in=50 -> 40: outer ring MUST stay fixed at 90!
        CanvasView.SimulateHandleDragForVerification(paramCircle.Id, "sw-circle-in", paramCircle.Roi.CenterX + 40.0, paramCircle.Roi.CenterY);
        var inAfterIn = paramCircle.Roi.Radius - paramCircle.Roi.SearchWidth;
        var outAfterIn = paramCircle.Roi.Radius + paramCircle.Roi.SearchWidth;
        Require(Math.Abs(inAfterIn - 40.0) < 0.25 && Math.Abs(outAfterIn - 90.0) < 0.25,
            $"独立拖内粉圆时外粉圆不应变化：expected [40, 90], got [{inAfterIn:0.##}, {outAfterIn:0.##}]");
        RefreshOverlays();
        // Drag center reference circle to R=55: ring half-width (25) stays fixed!
        var swBeforeConcentric = paramCircle.Roi.SearchWidth;
        CanvasView.SimulateHandleDragForVerification(paramCircle.Id, "r-circle", paramCircle.Roi.CenterX + 55.0, paramCircle.Roi.CenterY);
        Require(Math.Abs(paramCircle.Roi.Radius - 55.0) < 0.25 && Math.Abs(paramCircle.Roi.SearchWidth - swBeforeConcentric) < 0.15,
            $"同心拖中心虚线圆应保持环宽不变：R={paramCircle.Roi.Radius:0.##}, SW={paramCircle.Roi.SearchWidth:0.##} (was {swBeforeConcentric:0.##})");

        // Restore paramCircle ROI before subsequent checks
        paramCircle.Roi.Radius = 54.0;
        paramCircle.Roi.SearchWidth = 14.0;

        // (3c) Overhanging Arc ROI must trim fitted display arc strictly to detected edge corners while keeping ROI handles intact
        var testArcItem = new MeasurementItem
        {
            Name = "圆弧过长防溢出验证",
            Kind = MeasurementKind.Arc,
            EvaluateTolerance = false,
            MeasureSelect = "all",
            Roi = new MeasurementRoi
            {
                CenterX = 768.0, CenterY = 398.0, Radius = 80.0, SearchWidth = 22.0,
                StartAngleDegrees = 20.0, EndAngleDegrees = 225.0 // overhangs empty space at BOTH ends of the ~45..180° top-right wedge
            }
        };
        // Verify pure SnapFittedArcAnglesToInliers directly (both overhanging and flush-in-edge cases)
        var wedgeCenter = new ImagePoint(200, 200);
        var wedgeInliers = Enumerable.Range(0, 30)
            .Select(k => 45.0 + 135.0 * k / 29.0)
            .Select(deg => new ImagePoint(200 + 80 * Math.Cos(deg * Math.PI / 180.0), 200 - 80 * Math.Sin(deg * Math.PI / 180.0)))
            .ToList();
        var (trimS, trimE) = MeasurementEngine.SnapFittedArcAnglesToInliers(20.0, 225.0, wedgeCenter, 80.0, wedgeInliers, 64, 2.0);
        Require(Math.Abs(trimS - 45.0) < 1.5 && Math.Abs(trimE - 180.0) < 1.5,
            $"过长圆弧 ROI 拟合弧未收束到真实边缘端点：expected [45..180], got [{trimS:0.0}..{trimE:0.0}]");
        var (flushS, flushE) = MeasurementEngine.SnapFittedArcAnglesToInliers(45.0, 180.0, wedgeCenter, 80.0, wedgeInliers, 64, 2.0);
        Require(Math.Abs(flushS - 45.0) < 0.05 && Math.Abs(flushE - 180.0) < 0.05,
            $"满边圆弧 ROI 拟合弧未齐平端点：expected [45..180], got [{flushS:0.0}..{flushE:0.0}]");
        _ = testArcItem;

        // (3d) Independent single-side pink border drag on Line search boxes (sw+ locks -normal side; sw- locks +normal side)
        var boxLine = _program.Items.First(i => i.Kind == MeasurementKind.Line);
        var origLx1 = boxLine.Roi.X1; var origLy1 = boxLine.Roi.Y1;
        var origLx2 = boxLine.Roi.X2; var origLy2 = boxLine.Roi.Y2;
        var origLSw = boxLine.Roi.SearchWidth;
        boxLine.Roi.X1 = 300; boxLine.Roi.Y1 = 200; boxLine.Roi.X2 = 300; boxLine.Roi.Y2 = 360; boxLine.Roi.SearchWidth = 10;
        RefreshOverlays();
        // For vertical downward line (300,200)->(300,360): normal N = (-1, 0), so +side is x=290, -side is x=310.
        // Drag sw+ from x=290 to x=270 -> -side MUST stay locked at x=310! New center x=290, new SW=20.
        CanvasView.SimulateHandleDragForVerification(boxLine.Id, "sw+", 270, 280);
        var negSideAfterPos = boxLine.Roi.X1 + boxLine.Roi.SearchWidth;
        var posSideAfterPos = boxLine.Roi.X1 - boxLine.Roi.SearchWidth;
        Require(Math.Abs(negSideAfterPos - 310.0) < 0.3 && Math.Abs(posSideAfterPos - 270.0) < 0.3,
            $"独立拖直线 +侧粉边时 -侧不应移动：expected [270, 310], got [{posSideAfterPos:0.##}, {negSideAfterPos:0.##}]");
        RefreshOverlays();
        // Drag sw- from x=310 to x=300 -> +side MUST stay locked at x=270! New center x=285, new SW=15.
        CanvasView.SimulateHandleDragForVerification(boxLine.Id, "sw-", 300, 280);
        var negSideAfterNeg = boxLine.Roi.X1 + boxLine.Roi.SearchWidth;
        var posSideAfterNeg = boxLine.Roi.X1 - boxLine.Roi.SearchWidth;
        Require(Math.Abs(posSideAfterNeg - 270.0) < 0.3 && Math.Abs(negSideAfterNeg - 300.0) < 0.3,
            $"独立拖直线 -侧粉边时 +侧不应移动：expected [270, 300], got [{posSideAfterNeg:0.##}, {negSideAfterNeg:0.##}]");
        boxLine.Roi.X1 = origLx1; boxLine.Roi.Y1 = origLy1; boxLine.Roi.X2 = origLx2; boxLine.Roi.Y2 = origLy2; boxLine.Roi.SearchWidth = origLSw;
        RefreshOverlays();

        // (4) instrument layout spec Manual Measurement Mode: direct 2-point single-segment length + tolerance OK/NG
        ManualMeasureQuickSwitch.IsChecked = true;
        var beforeManualCount = _program.Items.Count;
        GuidedDistance_Click(BtnPointPoint, new System.Windows.RoutedEventArgs());
        RegionDrawn("line", 200, 200, 350, 200); // exact 150 px horizontal manual segment
        Require(_program.Items.Count == beforeManualCount + 1, "手动测量两点单线段未创建测量项目。");
        var manualSeg = _program.Items[^1];
        Require(manualSeg.ManualMeasurement && manualSeg.Kind == MeasurementKind.Line, "手动测量单线段标志异常。");
        manualSeg.Nominal = 150.0;
        manualSeg.LowerTolerance = -1.0;
        manualSeg.UpperTolerance = 1.0;
        manualSeg.EvaluateTolerance = true;
        await LivePreviewMeasureAsync();
        var manualOkRes = _lastRun!.Items.Single(r => r.ItemId == manualSeg.Id);
        Require(manualOkRes.Verdict == "OK" && manualOkRes.Value is double mLen && Math.Abs(mLen - 150.0) < 0.01,
            $"手动测量单线段长度异常：len={manualOkRes.Value}, verdict={manualOkRes.Verdict}");
        manualSeg.Nominal = 100.0;
        await LivePreviewMeasureAsync();
        var manualNgRes = _lastRun!.Items.Single(r => r.ItemId == manualSeg.Id);
        Require(manualNgRes.Verdict == "NG", $"手动测量单线段公差超差应判 NG，实际 {manualNgRes.Verdict}");
        var manualOledRow = OledResultList.ItemsSource.Cast<OledResultRow>().Single(r => r.Id == manualSeg.Id);
        Require(manualOledRow.BadgeText == "NG", $"手动线段在 OLED 结果列表中被误标为参考而非 NG：{manualOledRow.BadgeText}");

        // (5) ToleranceTableStore.ApplyToProgram MUST skip hidden construction helpers (HideLabel && !EvaluateTolerance) and include ManualMeasurement segments
        var helperSkipProg = new MeasurementProgram
        {
            Name = "公差表辅助圆跳过验证",
            Items =
            [
                new MeasurementItem { Id = "h-circ", Name = "圆4", Kind = MeasurementKind.Circle, HideLabel = true, EvaluateTolerance = false, Nominal = 0 },
                new MeasurementItem { Id = "m-seg", Name = "手动线段1", Kind = MeasurementKind.Line, ManualMeasurement = true, EvaluateTolerance = false, Nominal = 150.0 }
            ]
        };
        var skippedHelperApplied = ToleranceTableStore.ApplyToProgram(helperSkipProg, null, ToleranceTableStore.BuiltInPresets()[1], fillMissingNominal: false, with80PercentWarning: false);
        Require(skippedHelperApplied == 1 && !helperSkipProg.Items[0].EvaluateTolerance && helperSkipProg.Items[1].EvaluateTolerance,
            $"公差表批量应用未正确跳过隐藏辅助圆或遗漏手动线段：count={skippedHelperApplied}, helperEval={helperSkipProg.Items[0].EvaluateTolerance}, manualEval={helperSkipProg.Items[1].EvaluateTolerance}");

        ManualMeasureQuickSwitch.IsChecked = false;
        SelectItem(paramCircle.Id);
        await App.ExportVisual(this, Path.Combine(root, "polish-circle-params-pane.png"));

        // Verify ROI search box length == actual caliper search coverage & flush fitted line endpoints
        // (tests both long line with default nearest/cc=20 and all/cc=64, plus interior corner stop)
        {
            var flushProg = new MeasurementProgram { Name = "ROI长度对齐验证" };
            var lNearest20 = new MeasurementItem
            {
                Id = "roi-len-n20", Name = "长边20卡尺", Kind = MeasurementKind.Line,
                MeasureSelect = "nearest", CaliperCount = 20, CaliperWidth = 2.0, EdgeTransition = "all", EdgeThreshold = 20,
                EvaluateTolerance = false, Roi = new() { X1 = 200, Y1 = 152, X2 = 900, Y2 = 140, SearchWidth = 15 }
            };
            var lAll64 = new MeasurementItem
            {
                Id = "roi-len-a64", Name = "长边64卡尺", Kind = MeasurementKind.Line,
                MeasureSelect = "all", CaliperCount = 64, CaliperWidth = 2.0, EdgeTransition = "all", EdgeThreshold = 20,
                EvaluateTolerance = false, Roi = new() { X1 = 200, Y1 = 152, X2 = 900, Y2 = 140, SearchWidth = 15 }
            };
            var lOverhang = new MeasurementItem
            {
                Id = "roi-len-overhang", Name = "超边角直线", Kind = MeasurementKind.Line,
                MeasureSelect = "nearest", CaliperCount = 64, CaliperWidth = 2.0, EdgeTransition = "all", EdgeThreshold = 20,
                EvaluateTolerance = false, Roi = new() { X1 = 60, Y1 = 154, X2 = 500, Y2 = 146, SearchWidth = 15 }
            };
            flushProg.Items.Add(lNearest20);
            flushProg.Items.Add(lAll64);
            flushProg.Items.Add(lOverhang);
            var flushRun = await _engine.RunAsync(flushProg, _imagePath);
            var rN20 = flushRun.Items.Single(i => i.ItemId == lNearest20.Id);
            var rA64 = flushRun.Items.Single(i => i.ItemId == lAll64.Id);
            var rOver = flushRun.Items.Single(i => i.ItemId == lOverhang.Id);
            var roiLen700 = Math.Sqrt(Math.Pow(900 - 200, 2) + Math.Pow(140 - 152, 2));
            Require(rN20.Geometry.Count == 2 && Math.Abs((rN20.Value ?? 0) - roiLen700) <= 1.5,
                $"20卡尺直线拟合长度未与ROI搜索框齐平：roi={roiLen700:0.##}, fit={rN20.Value:0.##}");
            Require(rN20.EdgePoints.Count >= 18 && rN20.EdgePoints.Min(p => p.X) <= 203.5 && rN20.EdgePoints.Max(p => p.X) >= 896.5,
                $"20卡尺首末搜索点缩进过大：X=[{rN20.EdgePoints.Min(p => p.X):0.#}..{rN20.EdgePoints.Max(p => p.X):0.#}]");
            Require(rA64.Geometry.Count == 2 && Math.Abs((rA64.Value ?? 0) - roiLen700) <= 1.5,
                $"64卡尺直线拟合长度未与ROI搜索框齐平：roi={roiLen700:0.##}, fit={rA64.Value:0.##}");
            // Overhang line starts at X=60 (outside black plate border around X=150) — must NOT falsely stretch into empty space!
            Require(rOver.Geometry.Count == 2 && rOver.Geometry.Min(p => p.X) > 130.0 && rOver.Geometry.Max(p => p.X) >= 498.5,
                $"超边角直线异常延伸或未对齐有效端：geomX=[{rOver.Geometry.Min(p => p.X):0.#}..{rOver.Geometry.Max(p => p.X):0.#}]");
        }

        // =========================================================================
        // 11. Pluggable Hardware Layer + Optical Simulator (Play/Stop, Illumination,
        //     High-Precision/Wide Lens, XY/Z/θ Stage, Real Contrast Auto-Focus & Capture)
        // =========================================================================
        await Hardware.ConnectAllAsync();
        await Hardware.Stage.MoveAbsoluteAsync(xMm: 4.0, yMm: -2.5, zMm: 14.0, thetaDeg: 90.0);
        Require(Math.Abs(Hardware.Stage.Position.XMm - 4.0) < 0.01 && Math.Abs(Hardware.Stage.Position.ZMm - 14.0) < 0.01 && Math.Abs(Hardware.Stage.Position.ThetaDeg - 90.0) < 0.01,
            "虚拟电动载物台 XY/Z/θ 绝对定位失败。");
        var defocusedFrame = await Hardware.Camera.GrabSingleFrameAsync();

        // Execute real contrast Auto-Focus sweep from defocused Z=14mm -> expects recovery near optimal focal plane Z=25mm
        var afResult = await ExecuteAutoFocusCoreAsync();
        var focusedFrame = await Hardware.Camera.GrabSingleFrameAsync();
        Require(afResult.Success && Math.Abs(afResult.BestZMm - 25.0) <= 1.2 && focusedFrame.FocusSharpness > defocusedFrame.FocusSharpness * 1.4,
            $"AF 自动对焦未寻找到清晰焦面：bestZ={afResult.BestZMm:0.##}mm, defocusSharp={defocusedFrame.FocusSharpness:0.#}, focusSharp={focusedFrame.FocusSharpness:0.#}");

        // Illumination brightness optical response check
        await Hardware.Lighting.ApplyRecipeAsync(new FlashMeasure.Core.Hardware.IlluminationRecipe { TransmittedEnabled = true, TransmittedBrightness = 100, RingEnabled = true, RingTop = 80, RingBottom = 80, RingLeft = 80, RingRight = 80 });
        var brightFrame = await Hardware.Camera.GrabSingleFrameAsync();
        await Hardware.Lighting.ApplyRecipeAsync(new FlashMeasure.Core.Hardware.IlluminationRecipe { TransmittedEnabled = true, TransmittedBrightness = 25, RingEnabled = false });
        var dimFrame = await Hardware.Camera.GrabSingleFrameAsync();
        double MeanLum(byte[] bgra) { double s = 0; for (var idx = 0; idx < bgra.Length; idx += 16) s += bgra[idx + 1]; return s / (bgra.Length / 16.0); }
        Require(MeanLum(brightFrame.BgraPixels) > MeanLum(dimFrame.BgraPixels) + 35.0,
            $"多通道照明配方未在仿真光学画面上产生明显亮度变化：bright={MeanLum(brightFrame.BgraPixels):0.#}, dim={MeanLum(dimFrame.BgraPixels):0.#}");
        await Hardware.Lighting.ApplyRecipeAsync(new FlashMeasure.Core.Hardware.IlluminationRecipe());
        await Hardware.Stage.HomeAllAsync();

        // Live preview + Lens mode switch + 1-to-1 instrument Docked Hardware Panels (Pages 3-5, 3-6, 4-200, 4-201, 4-202)
        await StartLivePreviewAsync();
        await SwitchLensModeAsync(FlashMeasure.Core.Hardware.OpticalLensMode.HighPrecision);
        Require(Hardware.Camera.IsLive && Hardware.Camera.LensMode == FlashMeasure.Core.Hardware.OpticalLensMode.HighPrecision && VerdictText.Text == "正在播放",
            "实时相机取流或高精度切镜状态未同步。");

        // Page 3-5: Z 控件 with plotted 0..75mm focus sharpness waveform
        ToggleDockedStagePanel("z");
        Require(ImZPanel.Visibility == System.Windows.Visibility.Visible, "手册 3-5 Z 控件竖条未显示。");
        await App.ExportVisual(this, Path.Combine(root, "polish-hw-instrument-z.png"));

        // Page 3-6 Left: XY 控件 full-FOV thumbnail + cyan current viewport box + ◀▲▼▶
        ToggleDockedStagePanel("xy");
        Require(ImXyPanel.Visibility == System.Windows.Visibility.Visible, "手册 3-6 XY 控件视野导览窗未显示。");
        await App.ExportVisual(this, Path.Combine(root, "polish-hw-instrument-xy.png"));

        // Page 3-6 Right: θ 控件 left vertical rotary angle ruler
        await SwitchLensModeAsync(FlashMeasure.Core.Hardware.OpticalLensMode.WideField);
        ToggleDockedStagePanel("theta");
        Require(ImThetaPanel.Visibility == System.Windows.Visibility.Visible, "手册 3-6 θ 控件左侧旋转角度尺未显示。");
        await App.ExportVisual(this, Path.Combine(root, "polish-hw-instrument-theta.png"));

        // Page 4-202: Quick Illumination Popover docked above bottom bar
        CloseAllHardwareOverlays();
        ToggleQuickIlluminationPopover(true);
        Require(ImQuickLightPopup.Visibility == System.Windows.Visibility.Visible, "手册 4-202 简易照明浮窗未显示。");
        await App.ExportVisual(this, Path.Combine(root, "polish-hw-instrument-light-quick.png"));

        // Page 4-201: Orange-header Right-Console "调整照明·曝光" full pane
        OpenDetailIlluminationPane();
        Require(ImDetailLightPane.Visibility == System.Windows.Visibility.Visible && ImQuickLightPopup.Visibility == System.Windows.Visibility.Collapsed,
            "手册 4-201 右侧橙色顶栏调整照明·曝光面板未打开。");
        await App.ExportVisual(this, Path.Combine(root, "polish-hw-instrument-light-detail.png"));
        CloseAllHardwareOverlays();

        var hwCfgWin = new HardwareSettingsWindow(Hardware) { Owner = this };
        App.PrepareHiddenVerification(hwCfgWin);
        hwCfgWin.Show();
        await App.ExportVisual(hwCfgWin, Path.Combine(root, "polish-hw-settings.png"));
        hwCfgWin.Close();

        // Re-clicking active tool button must cleanly deselect/cancel it
        GuidedDistance_Click(BtnLineLine, new System.Windows.RoutedEventArgs());
        Require(_guidedFlow is not null && ActiveToolBanner.Visibility == System.Windows.Visibility.Visible, "首次单击工具图标应进入激活状态。");
        GuidedDistance_Click(BtnLineLine, new System.Windows.RoutedEventArgs());
        Require(_guidedFlow is null && ActiveToolBanner.Visibility == System.Windows.Visibility.Collapsed && !CanvasView.GuidedFlowActive,
            "再次单击已选中的工具图标应立即取消选中。");

        var capturedPng = await CaptureCameraFrameToWorkspaceAsync();
        Require(File.Exists(capturedPng) && !Hardware.Camera.IsLive, "相机单帧拍摄未落盘或未停止实时预览。");

        // =========================================================================
        // 12. Full Bilingual (zh-CN <-> en-US) Verification across Windows & Reports
        // =========================================================================
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        await RunCycle();
        UiStrings.CurrentLanguage = "en-US";
        ApplyThemeAndLanguage();
        menu.RefreshThemeAndLanguage();
        Require(MainDropMenu.Header?.ToString() == "☰ Menu(M)" &&
                ResultsGrid.Columns[0].Header?.ToString() == "Item" &&
                (TabBasic.Header as System.Windows.Controls.TextBlock)?.Text == "Basic",
            $"英文完整切换校验失败：Menu={MainDropMenu.Header}, Col0={ResultsGrid.Columns[0].Header}");
        await App.ExportVisual(menu, Path.Combine(root, "polish-en-main-menu.png"));
        CloseSelectedPane_Click(this, new System.Windows.RoutedEventArgs());
        await App.ExportVisual(this, Path.Combine(root, "polish-en-setup-main.png"));

        var enDist = _program.Items.First(i => i.Kind == MeasurementKind.Distance);
        SelectItem(enDist.Id);
        await App.ExportVisual(this, Path.Combine(root, "polish-en-selected-pane.png"));

        OpenDetailIlluminationPane();
        await App.ExportVisual(this, Path.Combine(root, "polish-en-light-detail.png"));
        CloseAllHardwareOverlays();

        var enOptWin = new OptionsWindow(bakOptsPath) { Owner = this };
        App.PrepareHiddenVerification(enOptWin);
        enOptWin.Show();
        await App.ExportVisual(enOptWin, Path.Combine(root, "polish-en-options.png"));
        enOptWin.Close();

        var enHtml = SingleMeasurementReport.BuildHtml(_lastRun!, new SingleReportOptions { Language = "en-US", Title = "English Inspection Report" });
        Require(enHtml.Contains("<th>Measured</th>", StringComparison.Ordinal) && enHtml.Contains("<th>Verdict</th>", StringComparison.Ordinal),
            "英文 HTML 检验报告表头未切换为英文。");
        var enXlsx = Path.Combine(root, "polish-en-report.xlsx");
        ExportFormats.WriteXlsxReport(_lastRun!, enXlsx, new SingleReportOptions { Language = "en-US", Title = "English Inspection Report" });
        using (var ez = ZipFile.OpenRead(enXlsx))
        {
            using var esr = new StreamReader(ez.GetEntry("xl/worksheets/sheet1.xml")!.Open());
            var exml = esr.ReadToEnd();
            Require(exml.Contains("Measured", StringComparison.Ordinal) && exml.Contains("Verdict", StringComparison.Ordinal),
                "英文 Excel 报告未切换为英文表头。");
        }

        // Restore Chinese default cleanly
        UiStrings.CurrentLanguage = "zh-CN";
        ApplyThemeAndLanguage();
        menu.RefreshThemeAndLanguage();

        // =========================================================================
        // 13. Full P0 Audit Regression Suite (All 16 Verified P0 Bugs)
        // =========================================================================
        {
            // P0-01: Editable DataGrids in ToleranceTable / LayerManager / ModelRecognition / Integration must NOT be read-only
            static IEnumerable<System.Windows.Controls.DataGrid> FindGrids(DependencyObject rootObj)
            {
                if (rootObj is System.Windows.Controls.DataGrid dg) yield return dg;
                foreach (var child in LogicalTreeHelper.GetChildren(rootObj).OfType<DependencyObject>())
                    foreach (var g in FindGrids(child)) yield return g;
            }
            var p0Tol = new ToleranceTableWindow(root) { Owner = this };
            Require(FindGrids(p0Tol).Count(g => !g.IsReadOnly) >= 2, "P0-01: ToleranceTableWindow 分段表仍为只读。");
            var p0Layer = new LayerManagerWindow(_program) { Owner = this };
            Require(FindGrids(p0Layer).Count(g => !g.IsReadOnly) >= 2, "P0-01: LayerManagerWindow 图层表仍为只读。");
            var p0Rec = new ModelRecognitionWindow { Owner = this };
            Require(FindGrids(p0Rec).Any(g => !g.IsReadOnly), "P0-01: ModelRecognitionWindow 型号表仍为只读。");
            var p0Int = new IntegrationWindow { Owner = this };
            Require(FindGrids(p0Int).Count(g => !g.IsReadOnly) >= 2, "P0-01: IntegrationWindow 整合表仍为只读。");

            // P0-02: [0, +T] one-sided tolerance must NOT be overwritten on LostFocus
            SetMode(false);
            await LoadDemoFrom("local-fixtures/plate-ref");
            var p0Circ = _program.Items.First(i => i.Kind == MeasurementKind.Circle);
            SelectItem(p0Circ.Id);
            QuickTolLowBox.Text = "0";
            QuickTolHighBox.Text = "0.021";
            QuickTolHigh_LostFocus(QuickTolHighBox, new RoutedEventArgs());
            Require(QuickTolLowBox.Text == "0", $"P0-02: [0, +0.021] 单边公差被 LostFocus 篡改为 {QuickTolLowBox.Text}");
            LowerToleranceBox.Text = "0";
            UpperToleranceBox.Text = "0.021";
            UpperTolerance_LostFocus(UpperToleranceBox, new RoutedEventArgs());
            Require(LowerToleranceBox.Text == "0", $"P0-02: Tab5 [0, +0.021] 单边公差被 LostFocus 篡改为 {LowerToleranceBox.Text}");

            // P0-03: Tiny/edge rectangle ROI handle drag must never throw Math.Clamp ArgumentException
            var prevOvs = CanvasView.Overlays;
            CanvasView.Overlays = [new("tiny-rect", "rectangle", 1, 1, 7, 7, "tiny", "", IsRectRoi: true)];
            CanvasView.SelectedId = "tiny-rect";
            foreach (var h in new[] { "tl", "tr", "bl", "br", "move" })
                CanvasView.SimulateHandleDragForVerification("tiny-rect", h, 0, 0);
            CanvasView.Overlays = prevOvs;

            // P0-04: Multi-workpiece overlay ID with wpN: prefix must select underlying item cleanly
            SelectItem("wp2:" + p0Circ.Id);
            Require(Selected?.Id == p0Circ.Id && CanvasView.SelectedId == "wp2:" + p0Circ.Id,
                $"P0-04: 多工件 wp2: 前缀选中失败：Selected={Selected?.Id}, CanvasSelected={CanvasView.SelectedId}");

            // P0-05: GaugeLine(width) is measurable (not reference) and preserves EvaluateTolerance in ToolLibraryWindow
            var gaugeWidthItem = new MeasurementItem
            {
                Name = "规线宽度测试", Kind = MeasurementKind.GaugeLine, ValueMode = "width",
                EvaluateTolerance = true, Nominal = 50, LowerTolerance = -2, UpperTolerance = 2,
                Roi = new() { X1 = 200, Y1 = 200, X2 = 360, Y2 = 200, SearchWidth = 10 }
            };
            var gaugeOffsetItem = new MeasurementItem { Name = "规线偏移测试", Kind = MeasurementKind.GaugeLine, ValueMode = "offset" };
            Require(!MeasurementCatalog.IsReferenceItem(gaugeWidthItem) && MeasurementCatalog.IsReferenceItem(gaugeOffsetItem),
                "P0-05: MeasurementCatalog.IsReferenceItem 对 GaugeLine 分类错误。");
            var gaugeEditor = CreateToolEditor(gaugeWidthItem);
            App.PrepareHiddenVerification(gaugeEditor);
            gaugeEditor.Show();
            var savedGauge = gaugeEditor.ApplyDraftForVerification();
            gaugeEditor.Close();
            Require(savedGauge.EvaluateTolerance, "P0-05: ToolLibraryWindow 保存 GaugeLine(width) 时清空了 EvaluateTolerance。");

            // P0-06: ToolLibraryWindow accepts manual Point with zero-length ROI and shows preview overlay
            var manualPtItem = new MeasurementItem
            {
                Name = "手动点验证", Kind = MeasurementKind.Point, ManualMeasurement = true,
                Roi = new() { X1 = 300, Y1 = 250, X2 = 300, Y2 = 250, SearchWidth = 10 }
            };
            var manPtEditor = CreateToolEditor(manualPtItem);
            App.PrepareHiddenVerification(manPtEditor);
            manPtEditor.Show();
            Require(manPtEditor.PreviewCanvasForVerification.Overlays.Count == 1, "P0-06: ToolLibraryWindow 未显示手动点预览覆盖层。");
            var savedManPt = manPtEditor.ApplyDraftForVerification();
            manPtEditor.Close();
            Require(savedManPt.ManualMeasurement && Math.Abs(savedManPt.Roi.X1 - 300) < 0.01, "P0-06: ToolLibraryWindow 拒绝保存手动点。");

            // P0-07: TrainTemplateAsync applies and preserves Template.IgnoreMasks
            var maskTplProg = new MeasurementProgram { Name = "模板屏蔽验证" };
            maskTplProg.Template.IgnoreMasks = [new MaskRect { X1 = 0.05, Y1 = 0.05, X2 = 0.20, Y2 = 0.20 }];
            await _engine.TrainTemplateAsync(maskTplProg, refImg, new MeasurementRoi { X1 = 150, Y1 = 110, X2 = 1100, Y2 = 750 });
            Require(maskTplProg.Template.Enabled && maskTplProg.Template.IgnoreMasks.Count == 1,
                $"P0-07: TrainTemplateAsync 未保留 IgnoreMasks：count={maskTplProg.Template.IgnoreMasks.Count}");

            // P0-08: TransformDatum two-lines under projective calibration must NOT translate image vector past horizon
            var projProg = new MeasurementProgram
            {
                Name = "透视基准验证",
                Calibration = new CalibrationSettings
                {
                    Method = "projective", Unit = "mm",
                    ProjectiveMatrix = [0.1, 0.0, -20.0, 0.0, 0.1, 0.0, 0.0, -0.0011, 1.0]
                },
                Datum = new DatumSettings { Enabled = true, Mode = "two-lines", LineItemId = "dl1", SecondLineItemId = "dl2" },
                Items =
                [
                    new MeasurementItem { Id = "dl1", Name = "X轴线", Kind = MeasurementKind.Line, ManualMeasurement = true, Roi = new() { X1 = 200, Y1 = 200, X2 = 800, Y2 = 200 } },
                    new MeasurementItem { Id = "dl2", Name = "Y轴线", Kind = MeasurementKind.Line, ManualMeasurement = true, Roi = new() { X1 = 500, Y1 = 100, X2 = 500, Y2 = 900 } },
                    new MeasurementItem { Id = "dp", Name = "测点", Kind = MeasurementKind.Point, ManualMeasurement = true, Roi = new() { X1 = 560, Y1 = 200, X2 = 560, Y2 = 200 } },
                    new MeasurementItem { Id = "dcx", Name = "基准X", Kind = MeasurementKind.CoordinateX, ReferenceA = "dp", EvaluateTolerance = false }
                ]
            };
            var projRun = await _engine.RunAsync(projProg, refImg);
            var projCx = projRun.Items.Single(r => r.ItemId == "dcx").Value;
            Require(projCx is double pcx && pcx > 25.0 && pcx < 50.0,
                $"P0-08: 透视标定 two-lines 基准 CoordinateX 异常（预期约 +35 mm）：val={projCx}, msg={projRun.Items.Single(r => r.ItemId == "dcx").Message}");

            // P0-09 & P0-10: Synthetic image for Masked distractor (P0-09) + 35% step outlier RANSAC (P0-10)
            var synthP0Img = Path.Combine(root, "p0-ransac-mask.png");
            {
                const int w = 400, h = 240;
                var px = new byte[w * h];
                // Main horizontal step edge at y=100 across x=40..360; 35% outlier step shifted to y=114 across x=250..360
                for (var y = 0; y < h; y++)
                    for (var x = 0; x < w; x++)
                    {
                        var edgeY = x >= 250 ? 114 : 100;
                        px[y * w + x] = y >= edgeY ? (byte)220 : (byte)20;
                    }
                // Also add a bright distractor bar at y=160..163 and true edge at y=170 for P0-09 mask test
                for (var y = 159; y <= 163; y++)
                    for (var x = 40; x < 360; x++)
                        px[y * w + x] = 220;
                for (var y = 170; y < 220; y++)
                    for (var x = 40; x < 360; x++)
                        px[y * w + x] = 20;
                var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Gray8, null, px, w);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                using (var fs = File.Create(synthP0Img)) enc.Save(fs);
            }
            var p0EdgeProg = new MeasurementProgram
            {
                Name = "P0掩膜与RANSAC验证",
                Items =
                [
                    new MeasurementItem
                    {
                        Id = "p0-ransac", Name = "含35%离群直线", Kind = MeasurementKind.Line,
                        MeasureSelect = "nearest", FitMethod = "ransac", CaliperCount = 40, EdgeThreshold = 25, EdgeTransition = "positive",
                        OutlierDistanceThreshold = 2.0, EvaluateTolerance = false,
                        Roi = new() { X1 = 50, Y1 = 100, X2 = 350, Y2 = 100, SearchWidth = 20 }
                    },
                    new MeasurementItem
                    {
                        Id = "p0-masked", Name = "遮干扰边保留真边", Kind = MeasurementKind.Line,
                        MeasureSelect = "nearest", FitMethod = "ransac", CaliperCount = 24, EdgeThreshold = 25, EdgeTransition = "negative",
                        EvaluateTolerance = false,
                        Roi = new() { X1 = 50, Y1 = 160, X2 = 350, Y2 = 160, SearchWidth = 18 },
                        Masks = [new MaskRect { X1 = 40, Y1 = 156, X2 = 360, Y2 = 166 }]
                    }
                ]
            };
            var p0EdgeRun = await _engine.RunAsync(p0EdgeProg, synthP0Img);
            var ransacRes = p0EdgeRun.Items.Single(r => r.ItemId == "p0-ransac");
            Require(ransacRes.Verdict == "OK" && ransacRes.Geometry.Count == 2 &&
                    Math.Abs(ransacRes.Geometry[0].Y - 99.5) < 1.5 && Math.Abs(ransacRes.Geometry[1].Y - 99.5) < 1.5,
                $"P0-10: RANSAC 被 35% 离群点拉歪：Y1={ransacRes.Geometry.FirstOrDefault()?.Y:0.##}, Y2={ransacRes.Geometry.LastOrDefault()?.Y:0.##}");
            var maskedRes = p0EdgeRun.Items.Single(r => r.ItemId == "p0-masked");
            Require(maskedRes.Verdict == "OK" && maskedRes.Geometry.Count == 2 && Math.Abs(maskedRes.Geometry[0].Y - 169.5) < 1.5,
                $"P0-09: 屏蔽干扰边后未能保留后方真实边缘：{maskedRes.Verdict} / {maskedRes.Message}");

            // P0-11: Calculation referencing LinearPitch(angle) under rotated datum must receive post-datum angle!
            var p0PitchProg = new MeasurementProgram
            {
                Name = "P0-节距角基准公式验证",
                Datum = new DatumSettings { Enabled = true, Mode = "line", LineItemId = "rot-datum" },
                Items =
                [
                    new MeasurementItem { Id = "rot-datum", Name = "旋转基准", Kind = MeasurementKind.Line, ManualMeasurement = true, Roi = new() { X1 = 100, Y1 = 100, X2 = 200, Y2 = 150 } },
                    new MeasurementItem { Id = "lp-ang", Name = "节距角", Kind = MeasurementKind.LinearPitch, PitchPattern = "all", PitchMeasureType = "angle", EdgeTransition = "all", EdgeThreshold = 20, EvaluateTolerance = false, Roi = new() { X1 = 100, Y1 = 50, X2 = 100, Y2 = 210, SearchWidth = 10 } },
                    new MeasurementItem { Id = "calc-ang", Name = "公式引用角", Kind = MeasurementKind.Calculation, Formula = "\"节距角\"", FormulaUnit = "°", EvaluateTolerance = false }
                ]
            };
            var p0PitchRun = await _engine.RunAsync(p0PitchProg, synthP0Img);
            var lpAngVal = p0PitchRun.Items.Single(r => r.ItemId == "lp-ang").Value;
            var calcAngVal = p0PitchRun.Items.Single(r => r.ItemId == "calc-ang").Value;
            Require(lpAngVal is double lv && calcAngVal is double cv && Math.Abs(lv - cv) < 0.05,
                $"P0-11: Calculation 读取了基准对齐前的旧节距角：pitch={lpAngVal}, calc={calcAngVal}");

            // P0-12: MMC bonus clamped to size tolerance band + TangentCircle accepts "参考" PointAngleLine
            var p0GdtProg = new MeasurementProgram
            {
                Name = "P0-MMC封顶与相切参考线",
                Items =
                [
                    new MeasurementItem { Id = "h-big", Name = "超差大孔", Kind = MeasurementKind.Circle, ManualMeasurement = true, ValueMode = "diameter", Nominal = 50, LowerTolerance = -1, UpperTolerance = 1, EvaluateTolerance = true, Roi = new() { CenterX = 200, CenterY = 200, Radius = 40 } },
                    new MeasurementItem { Id = "pos-mmc", Name = "MMC位置度", Kind = MeasurementKind.Position, ReferenceA = "h-big", SizeReferenceId = "h-big", MaterialCondition = "MMC", MaterialFeatureType = "internal", TargetX = 195, TargetY = 200, Nominal = 0, LowerTolerance = 0, UpperTolerance = 1, EvaluateTolerance = true, EvaluateLowerTolerance = false, EvaluateUpperTolerance = true },
                    new MeasurementItem { Id = "base-pt", Name = "基点", Kind = MeasurementKind.Point, ManualMeasurement = true, Roi = new() { X1 = 100, Y1 = 100, X2 = 100, Y2 = 100 } },
                    new MeasurementItem { Id = "ref-pal1", Name = "点角线1", Kind = MeasurementKind.PointAngleLine, ReferenceA = "base-pt", ConstructionAngleDegrees = 0, LineLength = 120 },
                    new MeasurementItem { Id = "ref-pal2", Name = "点角线2", Kind = MeasurementKind.PointAngleLine, ReferenceA = "base-pt", ConstructionAngleDegrees = 90, LineLength = 120 },
                    new MeasurementItem { Id = "tan-ref", Name = "参考线相切圆", Kind = MeasurementKind.TangentCircle, ReferenceA = "ref-pal1", ReferenceB = "ref-pal2", ValueMode = "fixed-radius", ConstructionRadius = 20 }
                ]
            };
            var p0GdtRun = await _engine.RunAsync(p0GdtProg, synthP0Img);
            var posMmcRes = p0GdtRun.Items.Single(r => r.ItemId == "pos-mmc");
            Require(posMmcRes.Verdict == "NG" && posMmcRes.UpperLimit <= 3.01,
                $"P0-12: MMC 补偿未按尺寸公差带封顶：UpperLimit={posMmcRes.UpperLimit:0.###}, Verdict={posMmcRes.Verdict}");
            var tanRefRes = p0GdtRun.Items.Single(r => r.ItemId == "tan-ref");
            Require(tanRefRes.Verdict == "OK" && tanRefRes.Radius > 15,
                $"P0-12: TangentCircle 拒绝引用参考线 PointAngleLine：{tanRefRes.Verdict} / {tanRefRes.Message}");

            // P0-13: CSV legacy alias keys & Multi-Workpiece statistics expansion
            var aliasCsv = Path.Combine(root, "p0-csv-alias.csv");
            WriteCsv(p0GdtRun, aliasCsv, ",", ["Name", "Value", "LowerLimit", "UpperLimit", "EvaluationMethod"]);
            var aliasCsvText = File.ReadAllText(aliasCsv);
            Require(aliasCsvText.Contains("下限", StringComparison.Ordinal) && aliasCsvText.Contains("上限", StringComparison.Ordinal) && aliasCsvText.Contains("说明", StringComparison.Ordinal),
                "P0-13: CSV 自定义列导出遗漏 下限/上限/说明。");
            var mwRun = new RunResult
            {
                ProgramName = "多工件统计验证", Verdict = "NG",
                Items = [new ItemResult { ItemId = "d1", Name = "孔径", Value = 10.0, Unit = "mm", Verdict = "OK", Nominal = 10, LowerLimit = 9.5, UpperLimit = 10.5 }],
                Workpieces =
                [
                    new WorkpieceRunResult { Index = 1, Verdict = "OK", Items = [new ItemResult { ItemId = "d1", Name = "孔径", Value = 10.0, Unit = "mm", Verdict = "OK", Nominal = 10, LowerLimit = 9.5, UpperLimit = 10.5 }] },
                    new WorkpieceRunResult { Index = 2, Verdict = "NG", Items = [new ItemResult { ItemId = "d1", Name = "孔径", Value = 11.2, Unit = "mm", Verdict = "NG", Nominal = 10, LowerLimit = 9.5, UpperLimit = 10.5 }] }
                ]
            };
            var mwStats = ProductionStatistics.Analyze([new ProductionRecord(Path.Combine(root, "mw1.json"), mwRun)], "d1");
            Require(mwStats.Total == 2 && mwStats.Ok == 1 && mwStats.Ng == 1 && mwStats.Points.All(pt => !string.IsNullOrEmpty(pt.FilePath)),
                $"P0-13/14: 多工件统计丢弃2号工件或缺失 FilePath：Total={mwStats.Total}, Ok={mwStats.Ok}, Ng={mwStats.Ng}");

            // P0-14: ArrayCopyService formula remapping with double quotes
            var arrProg = new MeasurementProgram
            {
                Name = "阵列公式验证",
                Items =
                [
                    new MeasurementItem { Id = "c1", Name = "圆A", Kind = MeasurementKind.Circle, Roi = new() { CenterX = 100, CenterY = 100, Radius = 20 } },
                    new MeasurementItem { Id = "f1", Name = "倍径", Kind = MeasurementKind.Calculation, Formula = "\"圆A\" * 2" }
                ]
            };
            var arrClones = ArrayCopyService.LinearArrayCopy(arrProg, ["c1", "f1"], stepX: 60, stepY: 0, countX: 2, countY: 1);
            var copiedCirc = arrClones.Single(x => x.Kind == MeasurementKind.Circle);
            var copiedCalc = arrClones.Single(x => x.Kind == MeasurementKind.Calculation);
            Require(copiedCalc.Formula != "\"圆A\" * 2" && copiedCalc.Formula.Contains($"\"{copiedCirc.Name}\"", StringComparison.Ordinal),
                $"P0-14: 阵列复制未重映射双引号公式：{copiedCalc.Formula} (目标圆名={copiedCirc.Name})");

            // P0-15: ContrastAutoFocusService safely handles disconnected camera without throwing
            var afRes = await new FlashMeasure.Core.Hardware.ContrastAutoFocusService().RunAutoFocusAsync(
                new FlashMeasure.Core.Hardware.VirtualCameraDevice(Hardware), Hardware.Stage);
            Require(!afRes.Success && afRes.Message.Contains("相机未连接", StringComparison.Ordinal),
                $"P0-15: 相机未连接时 AF 未安全返回失败：{afRes.Success} / {afRes.Message}");

            // P0-16: SettingsBackupService blocks Zip Slip rooted/traversal entries & rewrites DataDirectory
            var evilZip = Path.Combine(root, "p0-evil-backup.zip");
            var evilRestoreDir = Path.Combine(root, "p0-restore-safe");
            var evilRestoreOpts = Path.Combine(root, "p0-restore-opts.json");
            var evilOutside = Path.Combine(root, "p0-restore-safe_evil.txt");
            if (File.Exists(evilZip)) File.Delete(evilZip);
            using (var z = ZipFile.Open(evilZip, ZipArchiveMode.Create))
            {
                var optEntry = z.CreateEntry("options.json");
                using (var sw = new StreamWriter(optEntry.Open(), new System.Text.UTF8Encoding(false)))
                    sw.Write(JsonSerializer.Serialize(new LocalSettings { DataDirectory = @"D:\OtherMachine\Data", BrandName = "SAFE" }, ProgramStorage.JsonOptions));
                var slip1 = z.CreateEntry("data/../p0-restore-safe_evil.txt");
                using (var sw = new StreamWriter(slip1.Open())) sw.Write("evil");
                var slip2 = z.CreateEntry("data/" + evilOutside.Replace('\\', '/'));
                using (var sw = new StreamWriter(slip2.Open())) sw.Write("evil2");
            }
            var safeRestored = SettingsBackupService.ImportBackupZip(evilZip, evilRestoreDir, evilRestoreOpts);
            var safeOpts = LocalSettingsStore.Load(evilRestoreOpts);
            Require(safeRestored == 1 && !File.Exists(evilOutside) &&
                    string.Equals(Path.GetFullPath(safeOpts.DataDirectory), Path.GetFullPath(evilRestoreDir), StringComparison.OrdinalIgnoreCase),
                $"P0-16: Zip Slip 防护或 DataDirectory 重写失败：count={safeRestored}, outside={File.Exists(evilOutside)}, dir={safeOpts.DataDirectory}");
        }

        // =========================================================================
        // 14. Full P1 Audit Regression Suite (All 26 Verified P1 Bugs)
        // =========================================================================
        {
            // P1-02 / P1-03 / P1-04 / P1-05 / P1-09: Overlay CanEditRoi, Rect ROI flag, CancelInteraction, GaugeLine default offset
            SetMode(false);
            await LoadDemoFrom("local-fixtures/plate-ref");
            await LivePreviewMeasureAsync();
            var p1Circ = _program.Items.First(i => i.Kind == MeasurementKind.Circle);
            var p1Line = _program.Items.First(i => i.Kind == MeasurementKind.Line);
            var p1RefGauge = new MeasurementItem { Id = "p1-ref-gauge", Name = "关联规线", Kind = MeasurementKind.GaugeLine, ValueMode = "offset", ReferenceA = p1Line.Id, ConstructionRadius = 12 };
            var p1Mid = new MeasurementItem { Id = "p1-mid", Name = "辅助中点", Kind = MeasurementKind.Midpoint, ReferenceA = p1Circ.Id, ReferenceB = p1Circ.Id };
            var p1Area = new MeasurementItem { Id = "p1-area", Name = "矩形面积框", Kind = MeasurementKind.AreaPerimeter, Roi = new() { X1 = 205, Y1 = 505, X2 = 355, Y2 = 695 } };
            _program.Items.AddRange([p1RefGauge, p1Mid, p1Area]);
            await LivePreviewMeasureAsync();
            var p1Ovs = OverlayBuilder.Build(new OverlayBuilder.BuildInput(
                _program, _lastRun, null, null, false, _setupImagePath, 0, "", "", "name-value", _ => false, (v, _) => v.ToString("0.##")));
            Require(p1Ovs.First(o => o.Id == p1Circ.Id).CanEditRoi, "P1-03: 直接圆要素应允许画布 ROI 编辑。");
            Require(!p1Ovs.First(o => o.Id == p1Mid.Id).CanEditRoi, "P1-03: 派生中点要素不应暴露可拖拽 ROI 手柄。");
            Require(!p1Ovs.First(o => o.Id == p1RefGauge.Id).CanEditRoi, "P1-09: 引用基准线的偏置测量仪线不应暴露自由 ROI 手柄。");
            Require(p1Ovs.First(o => o.Id == p1Area.Id) is { IsRectRoi: true, CanEditRoi: true }, "P1-02: 框选面积要素应标记 IsRectRoi 且可编辑。");
            CanvasView.CancelInteraction();
            Require(!CanvasView.IsInteracting, "P1-04/05: CancelInteraction 后 IsInteracting 应为 false。");

            var beforeGaugeCount = _program.Items.Count;
            Tool_Click(new System.Windows.Controls.Button { Tag = "gauge-line" }, new RoutedEventArgs());
            RegionDrawn("line", 200, 220, 340, 220);
            Require(_program.Items.Count == beforeGaugeCount + 1 && _program.Items[^1].Kind == MeasurementKind.GaugeLine && Math.Abs(_program.Items[^1].ConstructionRadius) < 1e-9,
                $"P1-09: 画布直接绘制测量仪线时 ConstructionRadius 应为 0，实际={_program.Items[^1].ConstructionRadius}");
            _program.Items.RemoveAll(i => i.Id is "p1-ref-gauge" or "p1-mid" or "p1-area" || i == _program.Items[^1]);

            // P1-13 / P1-14: ToolLibraryWindow GaugeLine ref zero-length ROI & cycle check + FormulaEditorWindow indirect cycle & non-colliding dry-eval
            var p1CycleProg = new MeasurementProgram
            {
                Name = "P1依赖与公式验证",
                Items =
                [
                    new MeasurementItem { Id = "ca", Name = "圆A", Kind = MeasurementKind.Circle, Roi = new() { CenterX = 100, CenterY = 100, Radius = 25 } },
                    new MeasurementItem { Id = "cb", Name = "圆B", Kind = MeasurementKind.Circle, Roi = new() { CenterX = 200, CenterY = 100, Radius = 25 } },
                    new MeasurementItem { Id = "la", Name = "线A", Kind = MeasurementKind.Line, Roi = new() { X1 = 50, Y1 = 50, X2 = 150, Y2 = 50 } },
                    new MeasurementItem { Id = "fa", Name = "公式A", Kind = MeasurementKind.Calculation, Formula = "\"公式B\" + 1" },
                    new MeasurementItem { Id = "fb", Name = "公式B", Kind = MeasurementKind.Calculation, Formula = "\"圆A\" * 2" }
                ]
            };
            var diffFormulaWin = new FormulaEditorWindow(p1CycleProg, null) { Owner = this };
            diffFormulaWin.SetFormulaForVerification("倒数差", "1 / (\"圆A\" - \"圆B\")", 0, -1, 1, evaluate: false);
            var validDiffItem = diffFormulaWin.ApplyAndValidate();
            Require(validDiffItem.Formula.Contains("圆A", StringComparison.Ordinal), "P1-14: 非零探测值应允许 1/(\"圆A\"-\"圆B\") 通过语法预校验。");

            var cycFormulaWin = new FormulaEditorWindow(p1CycleProg, null, p1CycleProg.Items.Single(i => i.Id == "fb")) { Owner = this };
            cycFormulaWin.SetFormulaForVerification("公式B", "\"公式A\" + 1", 0, -1, 1, evaluate: false);
            var caughtFormulaCycle = false;
            try { cycFormulaWin.ApplyAndValidate(); }
            catch (FormatException ex) when (ex.Message.Contains("循环引用", StringComparison.Ordinal)) { caughtFormulaCycle = true; }
            Require(caughtFormulaCycle, "P1-14: FormulaEditorWindow 未拦截间接循环引用 (公式B -> 公式A -> 公式B)。");

            var refGaugeEditor = new ToolLibraryWindow(p1CycleProg, new MeasurementItem { Id = "gl-ref", Name = "引用规线", Kind = MeasurementKind.GaugeLine, ValueMode = "offset", ReferenceA = "la", Roi = new() { X1 = 0, Y1 = 0, X2 = 0, Y2 = 0 } }) { Owner = this };
            App.PrepareHiddenVerification(refGaugeEditor);
            refGaugeEditor.Show();
            var savedRefGauge = refGaugeEditor.ApplyDraftForVerification();
            refGaugeEditor.Close();
            Require(savedRefGauge.ReferenceA == "la", "P1-13: 引用基准线的 GaugeLine 应豁免 8px 扫描路径长度限制。");

            // P1-17: ConfirmSaveProgramWindow must disable pattern search when no trained model file exists
            var noModelProg = new MeasurementProgram { Name = "无模型程序" };
            noModelProg.Template.Enabled = true;
            noModelProg.Template.ModelPath = Path.Combine(root, "does-not-exist-model.qgsm");
            var confirmWin = new ConfirmSaveProgramWindow(noModelProg) { Owner = this };
            static IEnumerable<System.Windows.Controls.CheckBox> FindCheckBoxes(DependencyObject d)
            {
                if (d is System.Windows.Controls.CheckBox cb) yield return cb;
                foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
                    foreach (var x in FindCheckBoxes(c)) yield return x;
            }
            var patChk = FindCheckBoxes(confirmWin).First(c => Equals(c.Content, "进行模式搜索"));
            Require(!patChk.IsEnabled && patChk.IsChecked != true, "P1-17: 无已训练模型文件时「进行模式搜索」复选框应自动禁用并取消勾选。");

            // P1-19 / P1-20: Japanese Kanji L() lookup must NOT fall back to English; Diagnostic bundle must NOT leak sdk.lock or industrial-classic
            var prevLang = UiStrings.CurrentLanguage;
            try
            {
                UiStrings.CurrentLanguage = "ja-JP";
                var jaLineText = UiStrings.L("直线要素", "Line");
                Require(jaLineText == "直線", $"P1-19: 日语模式下 UiStrings.L(\"直线要素\", \"Line\") 应返回日语汉字「直線」，实际={jaLineText}");
            }
            finally
            {
                UiStrings.CurrentLanguage = prevLang;
            }
            var p1DiagZip = Path.Combine(root, "p1-diag-bundle.zip");
            CommercialRuntime.ExportDiagnosticBundle(p1DiagZip);
            using (var dz = ZipFile.OpenRead(p1DiagZip))
            {
                Require(!dz.Entries.Any(e => e.FullName.Contains("sdk.lock", StringComparison.OrdinalIgnoreCase)),
                    "P1-20: 诊断包不应暴露内部 sdk.lock.json。");
                var envEntry = dz.GetEntry("environment.json");
                Require(envEntry is not null, "P1-20: 诊断包缺少 environment.json。");
                using var sr = new StreamReader(envEntry!.Open());
                var envJson = sr.ReadToEnd();
                Require(envJson.Contains("industrial-classic", StringComparison.OrdinalIgnoreCase),
                    "P1-20: environment.json 应输出标准主题标识 industrial-classic。");
            }

            // P1-21: PointAngleLine LineLength in world units under calibration + MinimumZone Straightness on CombineLine
            var p1CalProg = new MeasurementProgram
            {
                Name = "P1世界长度与最小区域验证",
                Calibration = new CalibrationSettings
                {
                    Method = "affine", Unit = "mm", ImageWidth = 0, ImageHeight = 0,
                    ImagePoints = [new(0, 0), new(100, 0), new(0, 100)],
                    WorldPoints = [new(0, 0), new(10, 0), new(0, 10)]
                },
                Items =
                [
                    new MeasurementItem { Id = "pt0", Name = "基点", Kind = MeasurementKind.Point, ManualMeasurement = true, Roi = new() { X1 = 100, Y1 = 100, X2 = 100, Y2 = 100 } },
                    new MeasurementItem { Id = "pal-w", Name = "世界长点角线", Kind = MeasurementKind.PointAngleLine, ReferenceA = "pt0", ConstructionAngleDegrees = 0, LineLength = 20 }
                ]
            };
            var p1CalRun = await _engine.RunAsync(p1CalProg, refImg);
            var palWRes = p1CalRun.Items.Single(r => r.ItemId == "pal-w");
            var palImgLen = palWRes.Geometry.Count == 2 ? double.Hypot(palWRes.Geometry[1].X - palWRes.Geometry[0].X, palWRes.Geometry[1].Y - palWRes.Geometry[0].Y) : 0;
            Require(palWRes.Verdict != "未测出" && Math.Abs(palImgLen - 200.0) < 2.0,
                $"P1-21: PointAngleLine 在 10px/mm 标定下 LineLength=20 应投影为 200px，实际={palImgLen:0.##}px");

            // P1-22: MeasureThread ISO pitch diameter, Samples only in pitch mode, and flank-angle fails honestly on flat bar
            var synthThreadImg = Path.Combine(root, "p1-thread-synth.png");
            var synthFlatImg = Path.Combine(root, "p1-flat-bar.png");
            {
                const int tw = 400, th = 260;
                var tpx = new byte[tw * th];
                var fpx = new byte[tw * th];
                for (var y = 0; y < th; y++)
                    for (var x = 0; x < tw; x++)
                    {
                        var phase = ((x % 40) + 40) % 40; // period = 40px, symmetric triangular tooth of depth 20px
                        var toothOffset = phase < 20 ? phase : (40 - phase); // 0..20
                        var yTop = 60 + toothOffset;     // 60 (crest) .. 80 (root)
                        var yBot = 200 - toothOffset;    // 200 (crest) .. 180 (root)
                        tpx[y * tw + x] = (y >= yTop && y <= yBot) ? (byte)20 : (byte)220;
                        fpx[y * tw + x] = (y >= 90 && y <= 170) ? (byte)20 : (byte)220;
                    }
                foreach (var (arr, outPath) in new[] { (tpx, synthThreadImg), (fpx, synthFlatImg) })
                {
                    var bmp = BitmapSource.Create(tw, th, 96, 96, PixelFormats.Gray8, null, arr, tw);
                    var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                    using var fs = File.Create(outPath); enc.Save(fs);
                }
            }
            var threadProg = new MeasurementProgram
            {
                Name = "P1螺纹验证",
                Items =
                [
                    new MeasurementItem { Id = "th-maj", Name = "大径", Kind = MeasurementKind.Thread, ValueMode = "major", EdgeThreshold = 20, EvaluateTolerance = false, Roi = new() { X1 = 40, Y1 = 45, X2 = 360, Y2 = 215 } },
                    new MeasurementItem { Id = "th-pit", Name = "螺距", Kind = MeasurementKind.Thread, ValueMode = "pitch", EdgeThreshold = 20, EvaluateTolerance = false, Roi = new() { X1 = 40, Y1 = 45, X2 = 360, Y2 = 215 } },
                    new MeasurementItem { Id = "th-pd",  Name = "中径", Kind = MeasurementKind.Thread, ValueMode = "pitch-diameter", EdgeThreshold = 20, EvaluateTolerance = false, Roi = new() { X1 = 40, Y1 = 45, X2 = 360, Y2 = 215 } }
                ]
            };
            var threadRun = await _engine.RunAsync(threadProg, synthThreadImg);
            var thMaj = threadRun.Items.Single(r => r.ItemId == "th-maj");
            var thPit = threadRun.Items.Single(r => r.ItemId == "th-pit");
            var thPd  = threadRun.Items.Single(r => r.ItemId == "th-pd");
            Require(thMaj.Verdict == "OK" && thMaj.Value is double mv && Math.Abs(mv - 140.0) < 4.0 && thMaj.Samples.Count == 0,
                $"P1-22: 螺纹大径实测异常或误填了螺距逐段明细：val={thMaj.Value}, samples={thMaj.Samples.Count}");
            Require(thPit.Verdict == "OK" && thPit.Value is double pv && Math.Abs(pv - 40.0) < 3.0 && thPit.Samples.Count >= 3,
                $"P1-22: 螺纹螺距或逐段明细异常：val={thPit.Value}, samples={thPit.Samples.Count}");
            Require(thPd.Verdict == "OK" && thPd.Value is double pdv && Math.Abs(pdv - 120.0) < 4.0 && thPd.Samples.Count == 0,
                $"P1-22: 螺纹 ISO 50% 占空比中径异常：val={thPd.Value}, samples={thPd.Samples.Count}");

            var flatFlankProg = new MeasurementProgram
            {
                Name = "P1光杆牙型角防伪造",
                Items = [new MeasurementItem { Id = "th-fa", Name = "牙型角", Kind = MeasurementKind.Thread, ValueMode = "flank-angle", EdgeThreshold = 20, EvaluateTolerance = false, Roi = new() { X1 = 40, Y1 = 65, X2 = 360, Y2 = 195 } }]
            };
            var flatFlankRun = await _engine.RunAsync(flatFlankProg, synthFlatImg);
            Require(flatFlankRun.Items[0].Verdict == "未测出" && flatFlankRun.Items[0].Value is null,
                $"P1-22: 无牙型轮廓时 flank-angle 不应伪造 60° 合格值：verdict={flatFlankRun.Items[0].Verdict}, val={flatFlankRun.Items[0].Value}");

            // P1-23: DXF FlipY=false arc mirroring, world nominal generation, and R12 POLYLINE export (no LWPOLYLINE)
            var testDxfDoc = new DxfDocument
            {
                Entities =
                [
                    new DxfEntity { Kind = "arc", Layer = "0", X1 = 50, Y1 = 50, Radius = 10, StartAngleDeg = 0, EndAngleDeg = 90 },
                    new DxfEntity { Kind = "circle", Layer = "0", X1 = 50, Y1 = 50, Radius = 5 }
                ]
            };
            var noFlipTransformed = DxfImporter.TransformToImage(testDxfDoc, new CadOverlaySettings { FlipY = false, Scale = 10, OffsetX = 100, OffsetY = 100, RotationDegrees = 0 });
            Require(Math.Abs(noFlipTransformed[0].StartAngleDeg - (-90.0)) < 1e-6 && Math.Abs(noFlipTransformed[0].EndAngleDeg - 0.0) < 1e-6,
                $"P1-23: DXF FlipY=false 圆弧镜像角度错误：[{noFlipTransformed[0].StartAngleDeg}, {noFlipTransformed[0].EndAngleDeg}]");
            var calGenItems = DxfImporter.GenerateMeasurementItems(testDxfDoc, new CadOverlaySettings { FlipY = true, Scale = 10, OffsetX = 100, OffsetY = 700 }, 1000, 1000,
                calibration: new CalibrationSettings { Method = "affine", Unit = "mm" });
            var genCirc = calGenItems.First(i => i.Kind == MeasurementKind.Circle);
            Require(Math.Abs(genCirc.Nominal - 10.0) < 1e-6,
                $"P1-23: 标定程序由 DXF 生成要素应保留物理公称值 10mm，而非像素值：{genCirc.Nominal}");

            var dxfExportPath = Path.Combine(root, "p1-r12-export.dxf");
            var dxfTestRun = new RunResult
            {
                ProgramName = "R12验证", Unit = "mm", ImageWidth = 400, ImageHeight = 300,
                Items =
                [
                    new ItemResult { ItemId = "pkc", Name = "峰值圆1", Kind = MeasurementKind.PeakCircle, Verdict = "OK", Radius = 25, Geometry = [new(120, 120)] },
                    new ItemResult { ItemId = "thd", Name = "螺纹1", Kind = MeasurementKind.Thread, Verdict = "OK", DisplayContour = [new(50, 80), new(100, 90), new(150, 80)] },
                    new ItemResult { ItemId = "arc1", Name = "圆弧1", Kind = MeasurementKind.Arc, Verdict = "OK", Radius = 30, StartAngleDegrees = 10, EndAngleDegrees = 140, Geometry = [new(200, 150)] }
                ]
            };
            var dxfCount = DxfExporter.ExportRunToDxf(dxfTestRun, null, dxfExportPath);
            var dxfRawText = File.ReadAllText(dxfExportPath);
            Require(dxfCount == 3 && dxfRawText.Contains("POLYLINE", StringComparison.Ordinal) && dxfRawText.Contains("VERTEX", StringComparison.Ordinal) &&
                    dxfRawText.Contains("SEQEND", StringComparison.Ordinal) && !dxfRawText.Contains("LWPOLYLINE", StringComparison.Ordinal),
                $"P1-23: DXF R12 导出实体数或格式异常：count={dxfCount}");
            var reParsedR12 = DxfImporter.Parse(dxfExportPath);
            Require(reParsedR12.Entities.Count == 3, $"P1-23: 导出的 R12 DXF 回读实体数不匹配：{reParsedR12.Entities.Count}");

            // P1-24: ToleranceTableStore classifies Thread(flank-angle) and Pitch(angle) under AngleBands (ISO 2768-1 Table 3 by shorter-side mm, conservative <=10mm when side length unavailable)
            var isoM = ToleranceTableStore.BuiltInPresets().First(p => p.Name.Contains("2768-m", StringComparison.Ordinal));
            var angTolProg = new MeasurementProgram
            {
                Name = "角度公差分类验证",
                Items =
                [
                    new MeasurementItem { Id = "t-ang", Name = "牙型角", Kind = MeasurementKind.Thread, ValueMode = "flank-angle", Nominal = 60 },
                    new MeasurementItem { Id = "p-ang", Name = "节距角", Kind = MeasurementKind.LinearPitch, PitchMeasureType = "angle", Nominal = 30 }
                ]
            };
            var angApplied = ToleranceTableStore.ApplyToProgram(angTolProg, null, isoM, fillMissingNominal: false);
            var expectedConservativeAngleTol = isoM.LookupAngle(10.0);
            Require(angApplied == 2 &&
                    Math.Abs(angTolProg.Items[0].UpperTolerance - expectedConservativeAngleTol) < 1e-6 &&
                    Math.Abs(angTolProg.Items[1].UpperTolerance - expectedConservativeAngleTol) < 1e-6,
                $"P1-24: 螺纹牙型角或节距角度未套用 ISO 2768-1 角度公差表：t={angTolProg.Items[0].UpperTolerance}, p={angTolProg.Items[1].UpperTolerance}");

            // P1-25: ExportFormats remarks + FillXlsxTemplate VisibleOnly/XML-decode + Q-DAS options + DiagnosticService + ProgramIntegration
            var p1RepRun = new RunResult
            {
                ProgramName = "P1报表验证", Unit = "mm", Verdict = "OK", LotNumber = "OLD-LOT", OperatorName = "OLD-OP",
                Items =
                [
                    new ItemResult { ItemId = "vis-hidden", Name = "隐藏项", Kind = MeasurementKind.Circle, Visible = false, Value = 9.9, Unit = "mm", Verdict = "OK" },
                    new ItemResult { ItemId = "vis-amp", Name = "A&B", Kind = MeasurementKind.Circle, Visible = true, Value = 12.345, Unit = "mm", Verdict = "OK", Nominal = 12.3, LowerLimit = 12.0, UpperLimit = 12.6, HasLowerLimit = true, HasUpperLimit = true },
                    new ItemResult { ItemId = "ref-only", Name = "纯参考线", Kind = MeasurementKind.Line, Visible = true, Value = null, Unit = "mm", Verdict = "参考", IsReference = true }
                ]
            };
            var p1Xlsx = Path.Combine(root, "p1-remarks-report.xlsx");
            ExportFormats.WriteXlsxReport(p1RepRun, p1Xlsx, new SingleReportOptions { ShowNominal = false, ShowLimits = false, ShowMethod = false, Remarks = "P1-REMARK-888" });
            using (var xz = ZipFile.OpenRead(p1Xlsx))
            {
                using var xsr = new StreamReader(xz.GetEntry("xl/worksheets/sheet1.xml")!.Open());
                Require(xsr.ReadToEnd().Contains("P1-REMARK-888", StringComparison.Ordinal), "P1-25: 精简列 Excel 报告遗漏备注行。");
            }
            var p1TplIn = Path.Combine(root, "p1-tpl-in.xlsx");
            var p1TplOut = Path.Combine(root, "p1-tpl-out.xlsx");
            if (File.Exists(p1TplIn)) File.Delete(p1TplIn);
            using (var tz = ZipFile.Open(p1TplIn, ZipArchiveMode.Create))
            {
                using var sw = new StreamWriter(tz.CreateEntry("xl/worksheets/sheet1.xml").Open(), new System.Text.UTF8Encoding(false));
                sw.Write("<worksheet><sheetData><row><c t=\"inlineStr\"><is><t>{{ITEM_1_NAME}}|{{ITEM:A&amp;B}}</t></is></c></row></sheetData></worksheet>");
            }
            ExportFormats.FillXlsxTemplate(p1TplIn, p1RepRun, p1TplOut, new SingleReportOptions { VisibleOnly = true });
            using (var toz = ZipFile.OpenRead(p1TplOut))
            {
                using var tsr = new StreamReader(toz.GetEntry("xl/worksheets/sheet1.xml")!.Open());
                var filledXml = tsr.ReadToEnd();
                Require(filledXml.Contains("A&amp;B|12.345", StringComparison.Ordinal) && !filledXml.Contains("隐藏项", StringComparison.Ordinal),
                    $"P1-25: FillXlsxTemplate 未尊重 VisibleOnly 或 XML 实体解码失败：{filledXml}");
            }
            var p1Dfq = Path.Combine(root, "p1-override.dfq");
            ExportFormats.WriteQdasDfq(p1RepRun, p1Dfq, new SingleReportOptions { LotNumber = "LOT-P1", OperatorName = "OP-P1" });
            var dfqText = File.ReadAllText(p1Dfq);
            Require(dfqText.Contains("K0006/1 LOT-P1", StringComparison.Ordinal) && dfqText.Contains("K0008/1 OP-P1", StringComparison.Ordinal),
                "P1-25: WriteQdasDfq 未应用报告弹窗覆盖的批号/担当者。");

            var diagSingle = MeasurementDiagnosticService.Analyze([new DiagnosticRunSample(1, "run1", p1RepRun)]);
            Require(diagSingle.Single(d => d.ItemId == "ref-only").StabilityGrade == "参考",
                $"P1-25: 诊断服务将纯参考要素误判为异常：{diagSingle.Single(d => d.ItemId == "ref-only").StabilityGrade}");
            Require(diagSingle.Single(d => d.ItemId == "vis-amp").StabilityGrade == "样本不足",
                $"P1-25: 诊断服务对单次样本(N=1)应评定为「样本不足」：{diagSingle.Single(d => d.ItemId == "vis-amp").StabilityGrade}");

            var dotPlan = new IntegrationPlan
            {
                Name = "含点号名称整合",
                Entries = [new IntegrationEntry { Id = "e1", Name = "面1", Enabled = true }],
                CrossFormulas = [new IntegrationFormula { Id = "cf1", Name = "跨面和", Formula = "\"面1.孔.A\" * 2", EvaluateTolerance = false }]
            };
            var dotConsol = IntegrationExecutor.ConsolidateSteps(dotPlan, [
                new IntegrationStepResult
                {
                    Sequence = 1, EntryId = "e1", ProgramName = "面1",
                    Result = new RunResult { ProgramName = "面1", Unit = "mm", Verdict = "OK", Items = [new ItemResult { ItemId = "k1", Name = "孔.A", Kind = MeasurementKind.Circle, Value = 15.0, Unit = "mm", Verdict = "OK" }] }
                }
            ], 5.0);
            var dotCrossRes = dotConsol.Summary.Items.Single(i => i.ItemId == "cross/cf1");
            Require(dotCrossRes.Verdict == "OK" && dotCrossRes.Value is double dcv && Math.Abs(dcv - 30.0) < 1e-6 && !dotCrossRes.HasLowerLimit && !dotCrossRes.HasUpperLimit,
                $"P1-25: 整合跨面公式含点号项名解析或 EvaluateTolerance=false 边界标记异常：val={dotCrossRes.Value}, hasL={dotCrossRes.HasLowerLimit}, hasU={dotCrossRes.HasUpperLimit}");

            // P1-26: ProgramStorage.Save copies disabled DXF, updates in-memory paths, and prunes stale revision assets
            var p1SaveProgPath = Path.Combine(root, "p1-asset-prune.fmprog");
            var p1SaveProg = new MeasurementProgram
            {
                Name = "资源清理验证",
                ReferenceImagePath = synthFlatImg,
                CadOverlay = new CadOverlaySettings { Enabled = false, DxfPath = dxfExportPath },
                Items = [new MeasurementItem { Id = "l1", Name = "线1", Kind = MeasurementKind.Line, Roi = new() { X1 = 10, Y1 = 10, X2 = 100, Y2 = 10 } }]
            };
            ProgramStorage.Save(p1SaveProg, p1SaveProgPath);
            ProgramStorage.Save(p1SaveProg, p1SaveProgPath);
            var pruneAssets = Directory.GetFiles(p1SaveProgPath + ".assets");
            Require(pruneAssets.Count(f => Path.GetFileName(f).StartsWith("reference-", StringComparison.OrdinalIgnoreCase)) == 1 &&
                    pruneAssets.Count(f => Path.GetFileName(f).StartsWith("cad-", StringComparison.OrdinalIgnoreCase)) == 1 &&
                    p1SaveProg.CadOverlay.DxfPath.Contains(".assets", StringComparison.OrdinalIgnoreCase),
                $"P1-26: ProgramStorage.Save 未保存禁用 DXF 或未清理旧版资产：assets=[{string.Join(", ", pruneAssets.Select(Path.GetFileName))}]");
        }

        // =========================================================================
        // 15. Full P2 Polish Regression Suite (All 14 Verified P2 Items)
        // =========================================================================
        {
            // P2-01: Angle callout respects AngleDecimals; MagnifierButton syncs MenuShowMagnifier
            var angRes = new ItemResult { Name = "夹角1", Kind = MeasurementKind.Angle, Value = 45.1234, Unit = "°", Verdict = "OK" };
            var angCallout = OverlayBuilder.FormatOverlayLabel(angRes, null, "", "value-only", (v, u) => v.ToString(u == "°" ? "0.0" : "0.000", System.Globalization.CultureInfo.InvariantCulture));
            Require(angCallout == "45.1 °", $"P2-01: 角度标注未按 AngleDecimals 格式化：{angCallout}");
            MagnifierButton.IsChecked = true;
            Require(MenuShowMagnifier.IsChecked, "P2-01: 工具栏放大镜未同步菜单项勾选状态。");
            MagnifierButton.IsChecked = false;
            Require(!MenuShowMagnifier.IsChecked, "P2-01: 关闭工具栏放大镜未同步取消菜单项勾选。");

            // P2-02: Unsaved QuickTolPanel edits survive UpdateQuickBars(); extended tools expose quick sub-mode chips
            SetMode(false);
            await LoadDemoFrom("local-fixtures/plate-ref");
            await LivePreviewMeasureAsync();
            var p2Circ = _program.Items.First(i => i.Kind == MeasurementKind.Circle);
            SelectItem(p2Circ.Id);
            QuickTolNomBox.Text = "999.5";
            UpdateQuickBars();
            Require(QuickTolNomBox.Text == "999.5", $"P2-02: UpdateQuickBars 覆盖了未提交的 QuickTolNomBox 文本：{QuickTolNomBox.Text}");
            PopulateQuickTolPanel(); // restore

            var p2Thread = new MeasurementItem { Id = "p2-th", Name = "螺纹快捷", Kind = MeasurementKind.Thread, ValueMode = "major", Roi = new() { X1 = 100, Y1 = 100, X2 = 220, Y2 = 160 } };
            _program.Items.Add(p2Thread);
            SelectItem(p2Thread.Id);
            Require(GenSubModePanel.Children.Count == 5, $"P2-02: Thread 应显示 5 个快捷模式芯片，实际={GenSubModePanel.Children.Count}");
            _program.Items.Remove(p2Thread);

            // P2-03: ToolLibraryWindow manual Circle skips caliper validation
            var manCircItem = new MeasurementItem { Name = "手动圆测试", Kind = MeasurementKind.Circle, ManualMeasurement = true, CaliperCount = 1, Roi = new() { CenterX = 200, CenterY = 200, Radius = 40 } };
            var manCircEditor = new ToolLibraryWindow(_program, manCircItem) { Owner = this };
            App.PrepareHiddenVerification(manCircEditor);
            manCircEditor.Show();
            var savedManCirc = manCircEditor.ApplyDraftForVerification();
            manCircEditor.Close();
            Require(savedManCirc.ManualMeasurement, "P2-03: 手动圆应豁免卡尺参数强校验。");

            // P2-04: BatchToleranceWindow clears stale warning limits when withWarn == false
            var p2BatchProg = new MeasurementProgram
            {
                Name = "P2批量公差验证",
                Items = [new MeasurementItem { Id = "c1", Name = "孔径", Kind = MeasurementKind.Circle, Nominal = 20, LowerTolerance = -2, UpperTolerance = 2, WarningLowerTolerance = -1.5, WarningUpperTolerance = 1.5, EvaluateTolerance = true }]
            };
            var p2BatchWin = new BatchToleranceWindow(p2BatchProg, null, root) { Owner = this };
            p2BatchWin.ApplyToleranceTable(gradeOverride: 0, withWarningOverride: false);
            p2BatchWin.ApplyAndValidate();
            Require(p2BatchProg.Items[0].WarningLowerTolerance is null && p2BatchProg.Items[0].WarningUpperTolerance is null,
                "P2-04: 关闭 80% 警报套用更严公差表时未清空旧警报限。");

            // P2-05: TemplateSettingsWindow skips disabled contrast/multi inputs; Setup QR rejects .fmint
            var p2Tpl = new TemplateSettings { ContrastMode = "auto", ContrastHigh = 24, MinContrast = 8, MultiWorkpiece = false, MaxWorkpieces = 8, MaxOverlap = 0.4 };
            var p2TplWin = new TemplateSettingsWindow(p2Tpl, _engine, null, null) { Owner = this };
            p2TplWin.SetModelingForVerification("auto", 0, 999, "use_polarity", 0);
            p2TplWin.ApplyAndValidate();
            Require(p2TplWin.ContrastMode == "auto", "P2-05: 自动对比度模式下不应校验已禁用的手动对比度输入框。");

            var fakeFmint = Path.Combine(root, "p2-fake-plan.fmint");
            File.WriteAllText(fakeFmint, "{}");
            var fakeQrHtml = Path.Combine(root, "p2-fake-qr.html");
            var qrPayload = QrCodeHelper.BuildProgramPayload("测试整合", fakeFmint);
            File.WriteAllText(fakeQrHtml, $"<div data-fm-qr=\"{System.Net.WebUtility.HtmlEncode(qrPayload)}\"></div>");
            var setupBrowser = new ProgramBrowserWindow(root, allowIntegration: false);
            Require(!setupBrowser.TryLocateProgramFromQrFile(fakeQrHtml, out _, out var qrErr) && qrErr.Contains("仅支持打开单个测量程序", StringComparison.Ordinal),
                $"P2-05: 设定模式二维码召回未拦截 .fmint：{qrErr}");

            // P2-07 & P2-08 & P2-13: Stats HTML fixes :0.1 -> :0.0 (100.0% not 1001%), honors en-US/ja-JP & BrandTitle
            var p2StatsSeries = new StatisticsSeries
            {
                ProgramName = "P2统计", ItemId = "d1", ItemName = "孔径", Unit = "mm",
                Total = 2, Valid = 2, NumericCount = 2, Ok = 2, Ng = 0, Mean = 10.0, Minimum = 9.9, Maximum = 10.1,
                Points = [new StatisticsPoint(1, DateTimeOffset.Now, "img.png", 10.0, "mm", "OK", 9.5, 10.5, "", 10.0)]
            };
            var p2StatsHtml = SingleMeasurementReport.BuildStatisticsReportHtml(p2StatsSeries, null, null,
                new SingleReportOptions { Title = "Stats Report", Language = "en-US", BrandTitle = "ACME OPTICS" });
            Require(p2StatsHtml.Contains("100.0%", StringComparison.Ordinal) && !p2StatsHtml.Contains("1001%", StringComparison.Ordinal) &&
                    p2StatsHtml.Contains("ACME OPTICS", StringComparison.Ordinal) && p2StatsHtml.Contains("lang=\"en\"", StringComparison.Ordinal),
                "P2-08/P2-13: 统计 HTML 报告未修复 100.0% 格式或未响应语言与自定义品牌。");

            var prevLang2 = UiStrings.CurrentLanguage;
            try
            {
                UiStrings.CurrentLanguage = "ja-JP";
                Require(UiStrings.L("导出诊断包 (.zip)…", "Export Diagnostics (.zip)…") == "診断パック出力 (.zip)…",
                    "P2-07: 日语模式下 AboutWindow 诊断按钮译文缺失。");
            }
            finally { UiStrings.CurrentLanguage = prevLang2; }

            // P2-10: EdgeWidth masked calipers deducted from 50% denominator
            var p2MaskBarImg = Path.Combine(root, "p2-masked-bar.png");
            {
                const int bw = 300, bh = 200;
                var bpx = new byte[bw * bh];
                for (var y = 0; y < bh; y++)
                    for (var x = 0; x < bw; x++)
                        bpx[y * bw + x] = (y >= 70 && y <= 130) ? (byte)20 : (byte)220;
                var bmp = BitmapSource.Create(bw, bh, 96, 96, PixelFormats.Gray8, null, bpx, bw);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                using var fs = File.Create(p2MaskBarImg); enc.Save(fs);
            }
            var p2WidthProg = new MeasurementProgram
            {
                Name = "P2宽度屏蔽分母验证",
                Items =
                [
                    new MeasurementItem
                    {
                        Id = "ew-mask", Name = "半遮蔽宽度", Kind = MeasurementKind.EdgeWidth,
                        SampleCount = 12, MinimumSamples = 3, EdgeThreshold = 20, EdgeTransition = "all", SelectionMode = "first",
                        EvaluateTolerance = false,
                        Roi = new() { X1 = 40, Y1 = 100, X2 = 260, Y2 = 100, SearchWidth = 50 },
                        Masks = [new MaskRect { X1 = 145, Y1 = 40, X2 = 280, Y2 = 160 }]
                    }
                ]
            };
            var p2WidthRun = await _engine.RunAsync(p2WidthProg, p2MaskBarImg);
            Require(p2WidthRun.Items[0].Verdict == "OK" && p2WidthRun.Items[0].Value is double pwv && Math.Abs(pwv - 60.0) < 2.0,
                $"P2-10: 屏蔽超半数卡尺后 EdgeWidth 未从分母扣除被屏蔽卡尺：{p2WidthRun.Items[0].Verdict} / {p2WidthRun.Items[0].Message}");

            // P2-13: AnalyzeProfile respects explicit per-sample OK verdict & AnnotatedReportRenderer does not stretch small images
            var p2ProfRun = new RunResult
            {
                ProgramName = "轮廓统计验证", Verdict = "OK", Unit = "mm",
                Items =
                [
                    new ItemResult
                    {
                        ItemId = "ew1", Name = "宽度1", Kind = MeasurementKind.EdgeWidth, Unit = "mm", Verdict = "OK",
                        Nominal = 10.0, LowerLimit = 9.9, UpperLimit = 10.1, HasLowerLimit = true, HasUpperLimit = true,
                        Samples = [10.5, 10.5],
                        SampleResults = [new SampleResult { Index = 1, Value = 10.5, Verdict = "OK" }, new SampleResult { Index = 2, Value = 10.5, Verdict = "OK" }]
                    }
                ]
            };
            var p2ProfStats = ProductionStatistics.AnalyzeProfile([new ProductionRecord("p1.json", p2ProfRun)], "ew1");
            Require(p2ProfStats.Stations.All(st => st.NgCount == 0), "P2-13: AnalyzeProfile 覆写了显式逐段 OK 判定。");

            var tinyImgPath = Path.Combine(root, "p2-tiny-200x150.png");
            {
                var tinyPx = new byte[200 * 150];
                Array.Fill(tinyPx, (byte)128);
                var tbmp = BitmapSource.Create(200, 150, 96, 96, PixelFormats.Gray8, null, tinyPx, 200);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(tbmp));
                using var fs = File.Create(tinyImgPath); enc.Save(fs);
            }
            var tinyRun = new RunResult { ProgramName = "小图渲染", ImagePath = tinyImgPath, ImageWidth = 200, ImageHeight = 150, Verdict = "OK", Items = [new ItemResult { ItemId = "c1", Name = "小圆", Kind = MeasurementKind.Circle, Verdict = "OK", Radius = 20, Geometry = [new(100, 75)] }] };
            Require(AnnotatedReportRenderer.TryRender(tinyRun, null, 2, out var tinyBmp, out _) && tinyBmp is { PixelWidth: 200, PixelHeight: 150 },
                $"P2-13: 小图标注渲染被拉伸错位：{tinyBmp?.PixelWidth}x{tinyBmp?.PixelHeight}");

            // Manual Walkthrough End-to-End Verification & Illustrated Manual Captures
            await LoadDemoFrom("local-fixtures/plate-ref");
            CanvasView.SmartEdges = await _engine.ExtractSmartEdgesAsync(_setupImagePath);
            Require(CanvasView.SmartEdges is { RawContours.Count: >= 5, TemplateRegions.Count: >= 1 },
                "手册走查: 载图后未生成模板预览轮廓或自动吸附区域。");

            // 1. Verify G-key grid toggle & .fmcal drag-and-drop
            MenuShowGrid.IsChecked = true;
            ToggleGrid_Click(this, new RoutedEventArgs());
            Require(CanvasView.ShowGrid, "手册走查: 坐标网格切换失败。");
            MenuShowGrid.IsChecked = false;
            ToggleGrid_Click(this, new RoutedEventArgs());
            Require(!CanvasView.ShowGrid, "手册走查: 坐标网格关闭失败。");

            var walkCalPath = Path.Combine(root, "walkthrough-drop.fmcal");
            ProgramStorage.SaveCalibration(new CalibrationSettings
            {
                Method = "affine",
                Unit = "mm",
                Description = "拖放标定走查",
                ImagePoints = [new(0, 0), new(100, 0), new(0, 100)],
                WorldPoints = [new(0, 0), new(10, 0), new(0, 10)]
            }, walkCalPath);
            var droppedCalOk = await HandleDroppedFileAsync(walkCalPath);
            Require(droppedCalOk && _program.Calibration.Method == "affine" && _program.Calibration.Unit == "mm",
                "手册走查: 拖放 .fmcal 标定文件未生效。");
            await LoadDemoFrom("local-fixtures/plate-ref");
            CanvasView.SmartEdges = await _engine.ExtractSmartEdgesAsync(_setupImagePath);

            // 2. Capture live template hover-snap + green template contour preview on main canvas
            var snappedTpl = CanvasView.PreviewTemplateSnapForVerification(new Point(640, 480));
            Require(snappedTpl is { EdgePointCount: >= 30 }, "手册走查: 定位模板自动吸附未命中工件区域。");
            await App.ExportVisual(this, Path.Combine(root, "manual-template-green-preview.png"));
            CanvasView.DrawingTool = "select";

            // 3. Capture redesigned ToolLibraryWindow Tab 2 (Edge + live EdgeProfileChart) & Tab 3 (Expert)
            var walkCircle = _program.Items.First(i => i.Kind == MeasurementKind.Circle);
            var walkToolWin = CreateToolEditor(walkCircle);
            App.PrepareHiddenVerification(walkToolWin);
            walkToolWin.Show();
            await walkToolWin.PreviewForVerificationAsync();
            walkToolWin.SelectTabForVerification(1);
            await App.ExportVisual(walkToolWin, Path.Combine(root, "manual-tool-tab2-edge.png"));
            walkToolWin.SelectTabForVerification(2);
            await App.ExportVisual(walkToolWin, Path.Combine(root, "manual-tool-tab3-expert.png"));
            walkToolWin.Close();

            // 4. Capture DatumWindow & IntegrationWindow & TemplateSettingsWindow (Advanced Expanded)
            var walkDatumWin = new DatumWindow(_program, _lastRun) { Owner = this };
            App.PrepareHiddenVerification(walkDatumWin);
            walkDatumWin.Show();
            await App.ExportVisual(walkDatumWin, Path.Combine(root, "manual-datum-dialog.png"));
            walkDatumWin.Close();

            var walkIntegWin = new IntegrationWindow(mfPlanPath) { Owner = this };
            App.PrepareHiddenVerification(walkIntegWin);
            walkIntegWin.Show();
            await App.ExportVisual(walkIntegWin, Path.Combine(root, "manual-integration-dialog.png"));
            walkIntegWin.Close();

            var walkTplAdvWin = new TemplateSettingsWindow(_program.Template, _engine, _setupImagePath, CanvasView.ImageSource, _program.CadOverlay) { Owner = this };
            App.PrepareHiddenVerification(walkTplAdvWin);
            walkTplAdvWin.Show();
            var walkPreview = await walkTplAdvWin.RefreshContourPreviewAsync();
            var trainedMainContours = await _engine.GetTrainedTemplateContoursAsync(_program.Template);
            Require(walkPreview is not null && trainedMainContours.Count == walkPreview.ContourCount && trainedMainContours.Count > 0,
                $"主画布 .qgsm 模板轮廓数 ({trainedMainContours.Count}) 与弹窗预览轮廓数 ({walkPreview?.ContourCount}) 不一致。");
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await App.ExportVisual(walkTplAdvWin, Path.Combine(root, "manual-template-clean.png"));
            walkTplAdvWin.Close();

            // Verify empty no-image TemplateSettingsWindow renders interactive CTA card (never a dead black screen)
            var walkEmptyTplWin = new TemplateSettingsWindow(new TemplateSettings(), _engine, null, null) { Owner = this };
            App.PrepareHiddenVerification(walkEmptyTplWin);
            walkEmptyTplWin.Show();
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await App.ExportVisual(walkEmptyTplWin, Path.Combine(root, "manual-template-empty.png"));
            walkEmptyTplWin.Close();

            // instrument layout spec: Verify pattern alignment directly on the main workbench via VerifyTemplateOnImageAsync (preserving ReferenceImagePath + showing ReturnRefImageButton)
            var walkRotPath = Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "plate-ref", "rotated-known.png");
            if (File.Exists(walkRotPath))
            {
                var origRefPath = _program.ReferenceImagePath;
                var walkRotRun = await VerifyTemplateOnImageAsync(walkRotPath);
                Require(walkRotRun is { Located: true } && walkRotRun.LocationScore >= 0.70,
                    $"主工作台换图验证定位失败：{walkRotRun?.Message}");
                Require(string.Equals(_program.ReferenceImagePath, origRefPath, StringComparison.OrdinalIgnoreCase) &&
                        ReturnRefImageButton.Visibility == Visibility.Visible,
                    "主工作台换图验证应保留程序参考图路径并显示「返回参考图」按钮。");
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                await App.ExportVisual(this, Path.Combine(root, "manual-template-verify-main.png"));
                await LoadImage(origRefPath);
            }

            var walkAutoWin = new TemplateSettingsWindow(new TemplateSettings(), _engine, _setupImagePath, CanvasView.ImageSource) { Owner = this };
            App.PrepareHiddenVerification(walkAutoWin);
            walkAutoWin.Show();
            var autoFramed = await walkAutoWin.AutoSelectWorkpieceForVerificationAsync();
            walkAutoWin.ApplyAndValidate();
            Require(autoFramed && walkAutoWin.RoiChanged && walkAutoWin.RetrainRequested,
                "定位模板弹窗内「自动框选」未能自动生成有效模板框并标记训练。");
            walkAutoWin.Close();

            // 5. Verify default-hidden caliper boxes, toolbar/menu sync, and non-overlapping sparse caliper thinning
            Require(!CanvasView.ShowCaliperBoxes && !MenuShowCalipers.IsChecked,
                "卡尺视觉清理: 默认应隐藏主画布卡尺框。");
            var smallBoxes = new List<IReadOnlyList<Point>>(64);
            for (var ci = 0; ci < 64; ci++)
            {
                var ang = ci * Math.Tau / 64.0;
                var nx = Math.Cos(ang); var ny = Math.Sin(ang);
                var tx = -ny; var ty = nx;
                var cx0 = 100.0 + 9.0 * nx; var cy0 = 100.0 + 9.0 * ny;
                smallBoxes.Add(
                [
                    new(cx0 - nx * 5.3 - tx * 2.0, cy0 - ny * 5.3 - ty * 2.0),
                    new(cx0 + nx * 5.3 - tx * 2.0, cy0 + ny * 5.3 - ty * 2.0),
                    new(cx0 + nx * 5.3 + tx * 2.0, cy0 + ny * 5.3 + ty * 2.0),
                    new(cx0 - nx * 5.3 + tx * 2.0, cy0 - ny * 5.3 + ty * 2.0)
                ]);
            }
            var sparseSmall = Controls.MeasurementCanvas.SelectSparseNonOverlappingCalipers(smallBoxes, isClosedCircle: true, isCircular: true);
            Require(sparseSmall.Count is >= 4 and <= 8,
                $"卡尺视觉清理: 小圆(R=9, 64卡尺)抽稀数量异常：{sparseSmall.Count}（期望 4~8 个无重叠示意框）。");
            var largeBoxes = new List<IReadOnlyList<Point>>(64);
            for (var ci = 0; ci < 64; ci++)
            {
                var ang = ci * Math.Tau / 64.0;
                var nx = Math.Cos(ang); var ny = Math.Sin(ang);
                var tx = -ny; var ty = nx;
                var cx0 = 200.0 + 45.0 * nx; var cy0 = 200.0 + 45.0 * ny;
                largeBoxes.Add(
                [
                    new(cx0 - nx * 8.0 - tx * 2.0, cy0 - ny * 8.0 - ty * 2.0),
                    new(cx0 + nx * 8.0 - tx * 2.0, cy0 + ny * 8.0 - ty * 2.0),
                    new(cx0 + nx * 8.0 + tx * 2.0, cy0 + ny * 8.0 + ty * 2.0),
                    new(cx0 - nx * 8.0 + tx * 2.0, cy0 - ny * 8.0 + ty * 2.0)
                ]);
            }
            var sparseLarge = Controls.MeasurementCanvas.SelectSparseNonOverlappingCalipers(largeBoxes, isClosedCircle: true, isCircular: true);
            Require(sparseLarge.Count == 16, $"卡尺视觉清理: 大圆(R=45)抽稀数量应为 16，实测 {sparseLarge.Count}。");

            // Select measured circle and capture clean default view vs sparse caliper toggle view
            await RunCycle();
            SelectItem(walkCircle.Id);
            await App.ExportVisual(this, Path.Combine(root, "verify-circle-clean-default.png"));
            SelectEdgeModeTag("all-calipers");
            Require(CanvasView.ShowCaliperBoxes && MenuShowCalipers.IsChecked,
                "卡尺视觉清理: 切换顶部「边缘+卡尺」后未同步开启卡尺框与显示菜单。");
            await App.ExportVisual(this, Path.Combine(root, "verify-circle-sparse-calipers.png"));
            MenuShowCalipers.IsChecked = false;
            ToggleCalipers_Click(this, new RoutedEventArgs());
            Require(!CanvasView.ShowCaliperBoxes && (EdgeModeCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string == "all",
                "卡尺视觉清理: 关闭显示菜单「显示卡尺框」后未同步回切「边缘+拟合」。");

            // 6. Verify Device-Level Factory Default Calibration (Wide-Field / High-Precision), Auto-Inheritance, Lens Switch & Backup
            var mCalRoot = Path.Combine(root, "machine-cal-test");
            var mCalData = Path.Combine(mCalRoot, "data");
            var mCalOptPath = Path.Combine(mCalRoot, "options.json");
            Directory.CreateDirectory(mCalData);
            var mSt = new LocalSettings { DataDirectory = mCalData };
            LocalSettingsStore.Save(mSt, mCalOptPath);

            var wideCal = new CalibrationSettings
            {
                Method = "affine", Unit = "mm", Description = "出厂广视野标定 (10 px/mm)",
                ImageWidth = 1280, ImageHeight = 1024,
                ImagePoints = [new(0, 0), new(100, 0), new(0, 100)],
                WorldPoints = [new(0, 0), new(10, 0), new(0, 10)]
            };
            var highCal = new CalibrationSettings
            {
                Method = "affine", Unit = "mm", Description = "出厂高精度标定 (50 px/mm)",
                ImageWidth = 1280, ImageHeight = 1024,
                ImagePoints = [new(0, 0), new(100, 0), new(0, 100)],
                WorldPoints = [new(0, 0), new(2, 0), new(0, 2)]
            };

            var calDefWin = new CalibrationWindow(wideCal, 1280, 1024, _engine, FlashMeasure.Core.Hardware.OpticalLensMode.WideField, mCalOptPath, bypassAccessCheckForVerification: true) { Owner = this };
            App.PrepareHiddenVerification(calDefWin);
            calDefWin.Show();
            var savedWidePath = await calDefWin.SaveAsMachineDefaultForVerificationAsync(FlashMeasure.Core.Hardware.OpticalLensMode.WideField);
            Require(File.Exists(savedWidePath) && calDefWin.MachineDefaultChanged, "设备级标定: 通过标定窗口保存广视野默认标定失败。");
            var mStAfterWide = LocalSettingsStore.Load(mCalOptPath);
            var savedHighPath = MachineCalibrationStore.SaveMachineDefault(mStAfterWide, FlashMeasure.Core.Hardware.OpticalLensMode.HighPrecision, highCal, mCalOptPath);
            Require(File.Exists(savedHighPath), "设备级标定: 保存高精度默认标定失败。");
            await App.ExportVisual(calDefWin, Path.Combine(root, "verify-calibration-machine-default.png"));
            calDefWin.Close();

            var optDefWin = new OptionsWindow(mCalOptPath) { Owner = this };
            App.PrepareHiddenVerification(optDefWin);
            optDefWin.Show();
            optDefWin.SelectTabForVerification(3);
            await App.ExportVisual(optDefWin, Path.Combine(root, "verify-options-machine-default.png"));
            optDefWin.Close();

            var autoInheritWin = new AutomaticMeasurementWindow(null, mCalOptPath) { Owner = this };
            App.PrepareHiddenVerification(autoInheritWin);
            autoInheritWin.Show();
            var inheritedAutoCal = autoInheritWin.ActiveCalibrationForVerification;
            autoInheritWin.Close();
            Require(inheritedAutoCal is { Method: "affine", Unit: "mm", CalibrationSource: MachineCalibrationStore.WideFieldSourceTag },
                $"设备级标定: 自动测量窗口未自动继承广视野出厂标定（实际：{inheritedAutoCal?.Method}/{inheritedAutoCal?.CalibrationSource}）。");

            // Test MainWindow auto-inheritance & live Wide <-> High lens-mode calibration auto-switch
            var prevDefCal = _options.DefaultCalibration.Clone();
            var prevDataDirOpt = _options.DataDirectory;
            try
            {
                var reloadedMSt = LocalSettingsStore.Load(mCalOptPath);
                _options.DataDirectory = reloadedMSt.DataDirectory;
                _options.DefaultCalibration = reloadedMSt.DefaultCalibration.Clone();
                var freshProg = new MeasurementProgram();
                Require(ApplyMachineDefaultCalibrationIfAvailable(freshProg, FlashMeasure.Core.Hardware.OpticalLensMode.WideField) &&
                        freshProg.Calibration.CalibrationSource == MachineCalibrationStore.WideFieldSourceTag &&
                        freshProg.Calibration.Unit == "mm",
                    "设备级标定: 新建程序未自动继承广视野出厂标定。");

                _program.Calibration = freshProg.Calibration;
                await SwitchLensModeAsync(FlashMeasure.Core.Hardware.OpticalLensMode.HighPrecision);
                Require(_program.Calibration.CalibrationSource == MachineCalibrationStore.HighPrecisionSourceTag &&
                        _program.Calibration.WorldPoints[1].X == 2,
                    "设备级标定: 切换至高精度镜头模式后未自动切换高精度出厂标定。");
                await SwitchLensModeAsync(FlashMeasure.Core.Hardware.OpticalLensMode.WideField);
                Require(_program.Calibration.CalibrationSource == MachineCalibrationStore.WideFieldSourceTag &&
                        _program.Calibration.WorldPoints[1].X == 10,
                    "设备级标定: 切回广视野镜头模式后未自动切回广视野出厂标定。");
            }
            finally
            {
                _options.DataDirectory = prevDataDirOpt;
                _options.DefaultCalibration = prevDefCal;
                _program.Calibration = new CalibrationSettings();
            }

            // Test backup & restore preserves both factory .fmcal files portably
            var mBakZip = Path.Combine(mCalRoot, "machine-cal-backup.zip");
            var mRestoreData = Path.Combine(mCalRoot, "restored-data");
            var mRestoreOpt = Path.Combine(mCalRoot, "restored-options.json");
            var mBakCount = SettingsBackupService.ExportBackupZip(mCalOptPath, mCalData, mBakZip);
            Require(mBakCount >= 3, $"设备级标定: 配置备份未打包出厂标定文件（仅 {mBakCount} 项）。");
            SettingsBackupService.ImportBackupZip(mBakZip, mRestoreData, mRestoreOpt);
            var restoredMSt = LocalSettingsStore.Load(mRestoreOpt);
            Require(MachineCalibrationStore.TryLoadDefault(restoredMSt, FlashMeasure.Core.Hardware.OpticalLensMode.WideField, out var rwCal, out _) && rwCal?.Unit == "mm" &&
                    MachineCalibrationStore.TryLoadDefault(restoredMSt, FlashMeasure.Core.Hardware.OpticalLensMode.HighPrecision, out var rhCal, out _) && rhCal?.WorldPoints[1].X == 2,
                "设备级标定: 从备份包还原后广视野/高精度出厂标定未恢复。");
        }

        // =========================================================================
        // 15. Batch 1 Commercial Hardening Regression Gate (B1-05/06/07/08/16/18/20/23)
        // =========================================================================
        await VerifyBatch1CommercialHardeningAsync(root);

        return new
        {
            MultiFaceIntegration = new { Mode = reloadedMf.Mode, Steps = mfSteps, CrossFaceFormula = crossFaceItem.Value, Verdict = mfVerdict },
            StatisticsAdvanced = new { AllItemsCount = statWin.AllItemSummaries.Count, MeanBeforeExclusion = beforeExcl.Mean, MeanAfterExclusion = afterExcl.Mean, SourceFilePreserved = File.Exists(rec3) },
            ReportFieldCustomization = new { CompactHtmlOmitsNominal = true, CompactXlsxBytes = new FileInfo(compactXlsx).Length },
            FoldersAndBackup = new { SubfolderCreated = Path.GetFileName(subDir), BackedUpFiles = backedCount, RestoredFiles = restoredCount, RestoredTheme = restoredOpts.UiTheme },
            CanvasProbeAndLanguage = new { SampleGray100x100 = graySample, ZoomBefore = Math.Round(zoomBefore, 1), ZoomAfter = Math.Round(zoomAfter, 1), LiveEnRunButton = enRunText },
            UxInteractionsVerified = new { StartNewSetupImmediateReady = true, ContinuousEmptyCtaClickable = true },
            SmartCanvasUx = new { DetectedLines = smartMap.Lines.Count, DetectedCircles = smartMap.Circles.Count, SnappedHoleRadius = Math.Round(snappedHole!.Radius, 2), RejectedOutliersRendered = uxCircleRes.RejectedEdgePoints.Count, HelperLabelDenoised = true, LabelOffsetPersisted = true },
            PackageAB = new
            {
                DistanceCenter = Math.Round(dCenter, 3),
                DistanceMinWall = Math.Round(dMin, 3),
                DistanceMaxSpan = Math.Round(dMax, 3),
                DistanceXProj = Math.Round(dX, 3),
                MccOuterShaftMm = Math.Round(mccMeasuredMm, 4),
                ExternalMmcDynamicUpper = Math.Round(extMmcRes.UpperLimit, 3),
                OneSidedCpk = Math.Round(oneSidedStats.Cpk!.Value, 3),
                AnnotatedReportPngBytes = annOpts.AnnotatedImagePng!.Length,
                AnnotatedXlsxBytes = new FileInfo(annXlsxPath).Length,
                HotFolderAutoMeasured = hotCount,
                SmartAutoCircles = smartAutoCircles,
                SmartAutoLines = smartAutoLines,
                SmartAutoCalibratedUnit = autoCalUnit
            },
            Phase1Advanced2D = new
            {
                SyntheticCornerR = Math.Round(gtCornerR, 3),
                SyntheticChamferC = Math.Round(gtChamferC, 3),
                SyntheticChamferAngle = Math.Round(gtChamferAng, 2),
                SyntheticSlotL = Math.Round(gtSlotL, 3),
                SyntheticSlotW = Math.Round(gtSlotW, 3),
                SyntheticSlotC = Math.Round(gtSlotC, 3),
                SyntheticSlotR = Math.Round(gtSlotR, 3),
                SyntheticArea = Math.Round(gtArea, 2),
                SyntheticPerimeter = Math.Round(gtPerim, 2),
                RealExtremeTopY = Math.Round(extTopRes.Geometry[0].Y, 2),
                RealCombineLineSpan = Math.Round(combLineRes.Value ?? 0, 2),
                RealCombineCircleDia = Math.Round(combCircRes.Value ?? 0, 2),
                RealCornerR = Math.Round(realCornerRes.Value ?? 0, 2),
                RealArea = Math.Round(realAreaRes.Value ?? 0, 1),
                MaskedRejectedCount = maskedTopRes.RejectedEdgePoints.Count
            },
            Phase2Killers = new
            {
                DxfExportedEntities = exportedEntities,
                DxfReparsedEntities = reparsedDxf.Entities.Count,
                ProfileDeviationValue = Math.Round(profileRes.Value ?? 0, 4),
                ProfileWhiskerCount = profileRes.SampleGeometry.Count,
                RoundnessPolarPngBytes = polarPng!.Length,
                ReportPolarEmbedded = true,
                ToleranceTableUpdatedItems = tolUpdatedCount
            },
            P0AuditRegressionsPassed = 16,
            P1AuditRegressionsPassed = 26,
            P2AuditRegressionsPassed = 14,
            Theme = "industrial-classic"
        };
    }

    private static void RenderAdvanced2DTestPart(string outputPath)
    {
        const int w = 900, h = 620;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = new SolidColorBrush(Color.FromRgb(226, 230, 236));
            var part = new SolidColorBrush(Color.FromRgb(24, 28, 34));
            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));

            // Outer silhouette (110,90)-(790,530) with exact R32 top-left fillet & C30 (45°) top-right chamfer
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(142, 90), true, true);
                ctx.LineTo(new Point(760, 90), true, false);
                ctx.LineTo(new Point(790, 120), true, false); // C30 45° chamfer
                ctx.LineTo(new Point(790, 530), true, false);
                ctx.LineTo(new Point(110, 530), true, false);
                ctx.LineTo(new Point(110, 122), true, false);
                ctx.ArcTo(new Point(142, 90), new Size(32, 32), 0, false, SweepDirection.Clockwise, true, false); // R32 fillet
            }
            geo.Freeze();
            dc.DrawGeometry(part, null, geo);

            // Bright backlit stadium slot cutout: center (330, 310), total L=220, W=70, R=35, center-dist=150
            dc.DrawRoundedRectangle(bg, null, new Rect(220, 275, 220, 70), 35, 35);

            // Bright backlit circular through-hole: center (625, 310), R=50 (D=100)
            dc.DrawEllipse(bg, null, new Point(625, 310), 50, 50);
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(outputPath);
        enc.Save(fs);
    }

    private async Task VerifyBatch1CommercialHardeningAsync(string root)
    {
        static void Require(bool pass, string msg) { if (!pass) throw new InvalidOperationException(msg); }

        var b1Root = Path.Combine(root, "batch1-regressions");
        Directory.CreateDirectory(b1Root);

        // B1-05: MachineFingerprint stability & ECDSA offline license clock rollback detection
        var fp1 = MachineFingerprint.GetCurrent();
        var fp2 = MachineFingerprint.GetCurrent();
        var fpHex = fp1.StartsWith("FM-", StringComparison.Ordinal) ? fp1[3..].Replace("-", "") : fp1;
        Require(fp1.StartsWith("FM-", StringComparison.Ordinal) && fpHex.Length == 16 && fp1 == fp2 && fpHex.All(c => Uri.IsHexDigit(c)),
            $"B1-05: 机器指纹不稳定或格式异常：{fp1}");
        using (var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            var spki = ecdsa.ExportSubjectPublicKeyInfo();
            var licPath = Path.Combine(b1Root, "trial-license.key");
            var fakeNow = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);
            var provider = new EcdsaOfflineLicenseProvider(spki, licPath, () => fp1, () => fakeNow);
            var token = EcdsaOfflineLicenseProvider.SignToken(new OfflineLicensePayload
            {
                Mode = "timed",
                MachineFingerprint = fp1,
                CustomerName = "TrialQA",
                ExpiresAtUtc = fakeNow.AddDays(30),
                Features = "ALL",
                TokenId = "B1-TEST"
            }, ecdsa);
            var actInfo = provider.Activate(token);
            Require(actInfo.IsOperational && actInfo.State == LicenseState.Valid, $"B1-05: 合法离线限时授权码激活失败：{actInfo.Message}");
            fakeNow = fakeNow.AddHours(3);
            Require(provider.Validate().IsOperational, "B1-05: 正常推进时钟后授权应保持有效。");
            fakeNow = fakeNow.AddHours(-2); // Roll back 2h (> 15m tolerance)
            var rbInfo = provider.Validate();
            Require(!rbInfo.IsOperational, "B1-05: 系统时钟回拨 2 小时未被防回拨校验拦截。");
        }

        // B1-06: LAN bind auto-generates API token; unsafe comm paths rejected
        var lanCfg = new CommunicationSettings { BindAddress = "0.0.0.0", ApiToken = "" };
        lanCfg.Normalize();
        Require(!string.IsNullOrWhiteSpace(lanCfg.ApiToken) && lanCfg.ApiToken.Length >= 24,
            "B1-06: 0.0.0.0 局域网绑定未自动生成 API Token。");
        Require(ResolveSandboxedCommReadPath(@"\\127.0.0.1\c$\a.png", allowSlotDirectories: false) is null,
            "B1-06: 未拦截 UNC 路径读取。");
        Require(ResolveSandboxedCommReadPath(@"..\secret.png", allowSlotDirectories: false) is null,
            "B1-06: 未拦截 .. 路径穿越读取。");
        Require(ResolveSandboxedCommWritePath(@"C:\Windows\Temp\escape.png") is null,
            "B1-06: 未拦截越权目录写入。");

        // B1-07 & B1-08: Backup isolates security/audit/license & 0-byte audit truncation detected
        var secData = Path.Combine(b1Root, "sec-data");
        Directory.CreateDirectory(secData);
        AuditLogStore.Append(secData, "测试审计", "验证防清零锚点", "Admin", "ADMIN");
        Require(AuditLogStore.VerifyIntegrity(secData).IsValid, "B1-08: 新建审计链应验签通过。");
        var srcOptPath = Path.Combine(b1Root, "src-options.json");
        var srcOpt = new LocalSettings { DataDirectory = secData, UiTheme = "industrial-classic", AccessProtection = new AccessProtectionSettings { Enabled = false } };
        LocalSettingsStore.Save(srcOpt, srcOptPath);
        File.WriteAllText(Path.Combine(secData, "license.key"), "DUMMY");
        var secZip = Path.Combine(b1Root, "sec-backup.zip");
        SettingsBackupService.ExportBackupZip(srcOptPath, secData, secZip);
        using (var z = ZipFile.OpenRead(secZip))
        {
            var names = z.Entries.Select(e => e.FullName).ToList();
            Require(!names.Any(n => n.Contains("audit-log.jsonl", StringComparison.OrdinalIgnoreCase)
                || n.Contains(".audit-hmac.key", StringComparison.OrdinalIgnoreCase)
                || n.Contains(".audit-head.json", StringComparison.OrdinalIgnoreCase)
                || n.Contains("license.key", StringComparison.OrdinalIgnoreCase)),
                "B1-07: 配置备份包泄露了审计或授权密钥文件。");
        }
        var dstData = Path.Combine(b1Root, "dst-data");
        var dstOptPath = Path.Combine(b1Root, "dst-options.json");
        var dstOpt = new LocalSettings { DataDirectory = dstData, MultiUserEnabled = true };
        PasswordProtection.SetPassword(dstOpt, null, "Admin@1234");
        LocalSettingsStore.Save(dstOpt, dstOptPath);
        SettingsBackupService.ImportBackupZip(secZip, dstData, dstOptPath, allowOverwriteSecurity: false);
        var afterRestore = LocalSettingsStore.Load(dstOptPath);
        Require(afterRestore.AccessProtection.Enabled && afterRestore.MultiUserEnabled,
            "B1-07: 还原配置备份意外覆盖了本机安全权限配置。");
        File.WriteAllText(Path.Combine(secData, "audit-log.jsonl"), ""); // Truncate to 0 bytes
        var truncCheck = AuditLogStore.VerifyIntegrity(secData);
        Require(!truncCheck.IsValid && truncCheck.Issues.Count > 0,
            "B1-08: audit-log.jsonl 被清零后未被 VerifyIntegrity 判为篡改。");

        // B1-16: Circle-to-Line Symmetry must equal 2 * centerEccentricity (NOT 2 * (ecc + radius))
        var symImg = Path.Combine(b1Root, "b1-symmetry.png");
        RenderCircleLineSymmetryPart(symImg);
        var symProg = new MeasurementProgram { Name = "B1-16 对称度真值" };
        var symLine = new MeasurementItem
        {
            Id = "sym-datum", Name = "基准线", Kind = MeasurementKind.Line,
            EdgeThreshold = 25, EdgeTransition = "all",
            Roi = new MeasurementRoi { X1 = 40, Y1 = 160, X2 = 220, Y2 = 160, SearchWidth = 20 }
        };
        var symCircle = new MeasurementItem
        {
            Id = "sym-circle", Name = "测试圆", Kind = MeasurementKind.Circle,
            EdgeThreshold = 25, EdgeTransition = "all",
            Roi = new MeasurementRoi { CenterX = 320, CenterY = 170, Radius = 50, SearchWidth = 18 }
        };
        var symItem = new MeasurementItem
        {
            Id = "sym-val", Name = "圆对称度", Kind = MeasurementKind.Symmetry,
            ReferenceA = symCircle.Id, ReferenceB = symLine.Id, ValueMode = "center-to-datum",
            EvaluateTolerance = false
        };
        symProg.Items.AddRange([symLine, symCircle, symItem]);
        var symRun = await _engine.RunAsync(symProg, symImg);
        var symRes = symRun.Items.Single(x => x.ItemId == symItem.Id);
        Require(symRes.Verdict == "OK" && symRes.Value is double sv && Math.Abs(sv - 20.0) < 1.2,
            $"B1-16: 直径100px圆心偏心10px的对称度应≈20.0px（非120px），实际={symRes.Value}");

        // B1-18: Angled 45° Line-to-Circle X Projection uses infinite line extension (invariant to Line ROI shift)
        var angImg = Path.Combine(b1Root, "b1-angled-x.png");
        RenderAngledLineCirclePart(angImg);
        async Task<double> MeasureAngledXAsync(double lx1, double ly1, double lx2, double ly2)
        {
            var p = new MeasurementProgram { Name = "B1-18 斜线X投影" };
            var ln = new MeasurementItem
            {
                Id = "ln", Name = "45度斜边", Kind = MeasurementKind.Line,
                EdgeThreshold = 25, EdgeTransition = "all",
                Roi = new MeasurementRoi { X1 = lx1, Y1 = ly1, X2 = lx2, Y2 = ly2, SearchWidth = 18 }
            };
            var ci = new MeasurementItem
            {
                Id = "ci", Name = "圆孔", Kind = MeasurementKind.Circle,
                EdgeThreshold = 25, EdgeTransition = "all",
                Roi = new MeasurementRoi { CenterX = 460, CenterY = 220, Radius = 30, SearchWidth = 16 }
            };
            var dist = new MeasurementItem
            {
                Id = "dx", Name = "X距离", Kind = MeasurementKind.Distance,
                ReferenceA = ln.Id, ReferenceB = ci.Id, ValueMode = "x",
                EvaluateTolerance = false
            };
            p.Items.AddRange([ln, ci, dist]);
            var r = await _engine.RunAsync(p, angImg);
            var dr = r.Items.Single(x => x.ItemId == "dx");
            Require(dr.Verdict == "OK" && dr.Value.HasValue, $"B1-18: 斜线到圆 X 距离未测出：{dr.Message}");
            return dr.Value!.Value;
        }
        var xPos1 = await MeasureAngledXAsync(90, 90, 170, 170);
        var xPos2 = await MeasureAngledXAsync(260, 260, 340, 340);
        Require(Math.Abs(xPos1 - 240.0) < 2.0 && Math.Abs(xPos2 - 240.0) < 2.0 && Math.Abs(xPos1 - xPos2) < 0.5,
            $"B1-18: 45°斜线平移 ROI 后 X 距离应恒定≈240px，实际 pos1={xPos1:0.###}, pos2={xPos2:0.###}");

        // B1-20: ISO 2768-m unit scaling for um and inch
        var isoM = ToleranceTableStore.BuiltInPresets().First(p => p.Name.Contains("2768-m", StringComparison.OrdinalIgnoreCase));
        var umProg = new MeasurementProgram { Calibration = new CalibrationSettings { Method = "affine", Unit = "um" } };
        umProg.Items.Add(new MeasurementItem { Id = "u1", Name = "D1", Kind = MeasurementKind.Circle, Nominal = 10000.0 });
        ToleranceTableStore.ApplyToProgram(umProg, null, isoM, overwriteExisting: true);
        Require(Math.Abs(umProg.Items[0].UpperTolerance - 200.0) < 1e-6 && Math.Abs(umProg.Items[0].LowerTolerance + 200.0) < 1e-6,
            $"B1-20: um 单位下 10000um 套 ISO 2768-m 应为 ±200um，实际={umProg.Items[0].LowerTolerance}~{umProg.Items[0].UpperTolerance}");

        var inProg = new MeasurementProgram { Calibration = new CalibrationSettings { Method = "affine", Unit = "inch" } };
        inProg.Items.Add(new MeasurementItem { Id = "i1", Name = "D1", Kind = MeasurementKind.Circle, Nominal = 1.0 });
        ToleranceTableStore.ApplyToProgram(inProg, null, isoM, overwriteExisting: true);
        var expectedInTol = 0.2 / 25.4;
        Require(Math.Abs(inProg.Items[0].UpperTolerance - expectedInTol) < 1e-5,
            $"B1-20: inch 单位下 1.0 inch 套 ISO 2768-m 应为 ±{expectedInTol:0.#####} inch，实际={inProg.Items[0].UpperTolerance}");

        // B1-23: CalibrationWindow Tab 3 read-only workbench measurement binding
        var mmCal = new CalibrationSettings { Method = "affine", Unit = "mm" };
        var calNoRun = new CalibrationWindow(mmCal, 640, 480, _engine, latestRun: null) { Owner = this };
        Require(!calNoRun.CanAddGaugeFromUiForVerification && string.IsNullOrEmpty(calNoRun.GaugeMeasuredTextForVerification),
            "B1-23: 无工作台实测结果时标定窗 Tab 3 应禁用添加且实测值留空。");
        var fakeCalRun = new RunResult
        {
            Verdict = "OK", Unit = "mm",
            Items = [new ItemResult { ItemId = "g1", Name = "量块宽度", Kind = MeasurementKind.Distance, Value = 10.002, Unit = "mm", Verdict = "OK" }]
        };
        var calWithRun = new CalibrationWindow(mmCal, 640, 480, _engine, latestRun: fakeCalRun) { Owner = this };
        Require(calWithRun.CanAddGaugeFromUiForVerification && calWithRun.GaugeMeasuredTextForVerification == "10.002",
            $"B1-23: 传入工作台实测结果后标定窗应自动带入 10.002，实际={calWithRun.GaugeMeasuredTextForVerification}");

        // Automatic Measurement Hygiene:
        // (1) Collinear fragmented edge merge + automatic gap MaskRect across a 24 px notch
        // (2) Corner-aware end-inset caliper placement staying away from R=28 corner fillets
        // (3) Complex 8-hole plate MST+Gabriel pitch pruning (<=12 instead of 28 spiderweb pairs) + ZERO overlapping canvas labels
        var notchedPartPath = Path.Combine(root, "auto-notched-rounded.png");
        RenderNotchedRoundedPlate(notchedPartPath);
        var notchedRes = await _engine.AutomaticMeasureAsync(notchedPartPath, new AutomaticMeasurementOptions
        {
            DetectionMode = "smart-contours",
            DetectCircles = false,
            DetectLines = true,
            DetectArcs = true,
            MinimumLineLength = 60,
            MaximumLines = 16,
            MaximumArcs = 8
        });
        Require(notchedRes.Measurement.Verdict == "OK", $"缺口圆角件自动测量失败：{notchedRes.Measurement.Message}");
        var topLines = notchedRes.Measurement.Items
            .Where(i => i.Kind == MeasurementKind.Line && i.Verdict == "OK" && i.Geometry.Count >= 2 &&
                        Math.Abs(((i.Geometry[0].Y + i.Geometry[1].Y) * 0.5) - 90.0) < 6.0 &&
                        Math.Abs(i.Geometry[1].Y - i.Geometry[0].Y) < 8.0)
            .ToList();
        Require(topLines.Count == 1,
            $"共线断边未合并为单条顶边（24 px 缺口）：实得顶边数={topLines.Count}");
        var topProgItem = notchedRes.GeneratedProgram.Items.Single(p => p.Id == topLines[0].ItemId);
        Require(topProgItem.Masks.Count >= 1,
            $"共线断边合并后未在缺口处生成自动屏蔽区 MaskRect：Masks={topProgItem.Masks.Count}");
        var bottomLine = notchedRes.Measurement.Items
            .FirstOrDefault(i => i.Kind == MeasurementKind.Line && i.Verdict == "OK" && i.Geometry.Count >= 2 &&
                                 Math.Abs(((i.Geometry[0].Y + i.Geometry[1].Y) * 0.5) - 330.0) < 6.0 &&
                                 Math.Abs(i.Geometry[1].Y - i.Geometry[0].Y) < 8.0);
        Require(bottomLine is not null, "缺口圆角件未检出底边。");
        var bottomProgItem = notchedRes.GeneratedProgram.Items.Single(p => p.Id == bottomLine!.ItemId);
        var botMinX = Math.Min(bottomProgItem.Roi.X1, bottomProgItem.Roi.X2);
        var botMaxX = Math.Max(bottomProgItem.Roi.X1, bottomProgItem.Roi.X2);
        Require(botMinX >= 144.0 && botMaxX <= 416.0,
            $"底边卡尺未自动缩进避开两端 R=28 圆角过渡区（平直段 138..422）：ROI X={botMinX:0.#}..{botMaxX:0.#}");
        var outerWidthV = notchedRes.Measurement.Items
            .Where(i => notchedRes.ItemCategories.GetValueOrDefault(i.ItemId) == "width-v" && i.Value is double)
            .Max(i => i.Value!.Value);
        var outerWidthH = notchedRes.Measurement.Items
            .Where(i => notchedRes.ItemCategories.GetValueOrDefault(i.ItemId) == "width-h" && i.Value is double)
            .Max(i => i.Value!.Value);
        Require(Math.Abs(outerWidthV - 240.0) < 1.2 && Math.Abs(outerWidthH - 340.0) < 1.2,
            $"缺口圆角件外廓宽/高偏差过大：W={outerWidthH:0.##} (期望340), H={outerWidthV:0.##} (期望240)");

        var densePartPath = Path.Combine(root, "auto-dense-8holes.png");
        RenderDenseEightHolePlate(densePartPath);
        var denseWin = new AutomaticMeasurementWindow() { Owner = this };
        App.PrepareHiddenVerification(denseWin);
        denseWin.Show();
        var denseRes = await denseWin.RunForVerificationAsync(densePartPath, new AutomaticMeasurementOptions
        {
            DetectionMode = "smart-contours",
            DetectCircles = true,
            DetectLines = true,
            DetectArcs = true,
            IncludeCenterDistances = true,
            MaximumCircles = 20,
            MaximumLines = 16,
            MaximumArcs = 8
        });
        await App.ExportVisual(denseWin, Path.Combine(root, "polish-auto-dense-hygiene.png"));
        var denseCircles = denseRes.Measurement.Items.Count(i => i.Kind == MeasurementKind.Circle && i.Verdict == "OK");
        var denseDirectPitches = denseRes.Measurement.Items.Count(i => denseRes.ItemCategories.GetValueOrDefault(i.ItemId) == "pitch-direct");
        var densePlaced = denseWin.PlacedLabelBounds;
        var labelOverlaps = 0;
        for (var i = 0; i < densePlaced.Count; i++)
        for (var j = i + 1; j < densePlaced.Count; j++)
        {
            var inter = Rect.Intersect(densePlaced[i], densePlaced[j]);
            if (!inter.IsEmpty && inter.Width > 0.5 && inter.Height > 0.5)
                labelOverlaps++;
        }
        denseWin.Close();
        Require(denseCircles == 8, $"密集 8 孔件应识别 8 个圆孔，实际={denseCircles}");
        Require(denseDirectPitches == 10,
            $"密集 2×4 八孔阵经 MST+Gabriel 剪枝应精确保留 10 条正交邻边（6 横 + 4 纵，零交叉对角线）：实际={denseDirectPitches}");
        Require(densePlaced.Count >= 12 && labelOverlaps == 0,
            $"密集 8 孔件画布标注框出现重叠：labels={densePlaced.Count}, overlaps={labelOverlaps}");

        // Zoomed-in single-hole multi-dimension cluster regression: 6 labels sharing one circle anchor must fan out
        // strictly inside viewport with 0 overlaps and without burying the hole center itself.
        var zoomBounds = new LayoutRect(6, 6, 628, 468);
        var holeKeepout = new List<LayoutRect> { new(275, 155, 90, 90) };
        var clusterPlaced = new List<LayoutRect>();
        for (var k = 0; k < 6; k++)
        {
            var pref = new LayoutRect(320, 195, 145, 22);
            var placedRect = LabelLayoutEngine.PlaceSingle(
                pref, zoomBounds, clusterPlaced, workBox: null, preferredSide: -1, keepouts: holeKeepout, featureAnchor: new LayoutPoint(320, 200));
            Require(zoomBounds.Contains(placedRect), $"放大局部标注超出视口被裁切：{placedRect}");
            Require(!placedRect.Contains(new LayoutPoint(320, 200)), $"放大局部标注压盖在孔心上：{placedRect}");
            foreach (var prev in clusterPlaced)
            {
                var ov = LayoutRect.Intersect(prev, placedRect);
                Require(ov.IsEmpty || ov.Width <= 0.5 || ov.Height <= 0.5, $"同孔多标注扇形排版发生重叠：{prev} vs {placedRect}");
            }
            clusterPlaced.Add(placedRect);
        }

        // TangentCircle label regression: displays actual radius R instead of raw "要素"
        var tcRes = new ItemResult
        {
            ItemId = "tc-1", Name = "相切圆9", Kind = MeasurementKind.TangentCircle,
            IsReference = true, Verdict = "OK", Radius = 25, Unit = "px",
            EvaluationMethod = "两线相切圆（象限 1/4 · R=25 px）"
        };
        var tcLabel = OverlayBuilder.FormatOverlayLabel(tcRes, new MeasurementItem { Id = "tc-1", Kind = MeasurementKind.TangentCircle, ConstructionRadius = 25 }, "", "name-value", (v, _) => v.ToString("0.###"));
        Require(tcLabel.Contains("R 25 px", StringComparison.Ordinal) && !tcLabel.Contains("要素", StringComparison.Ordinal),
            $"相切圆画布标注应显示半径 R 而非「要素」：实际={tcLabel}");
    }

    private static void RenderNotchedRoundedPlate(string outputPath)
    {
        const int w = 560, h = 420;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = new SolidColorBrush(Color.FromRgb(22, 26, 32));
            var fg = new SolidColorBrush(Color.FromRgb(232, 236, 240));
            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
            // Rounded rectangle X=110..450 (W=340), Y=90..330 (H=240), corner fillets R=28
            dc.DrawRoundedRectangle(fg, null, new Rect(110, 90, 340, 240), 28, 28);
            // 24 px-wide, 18 px-deep notch centered on the top straight edge (X=268..292, Y=90..108)
            dc.DrawRectangle(bg, null, new Rect(268, 80, 24, 28));
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(outputPath);
        enc.Save(fs);
    }

    private static void RenderDenseEightHolePlate(string outputPath)
    {
        const int w = 640, h = 480;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = new SolidColorBrush(Color.FromRgb(22, 26, 32));
            var fg = new SolidColorBrush(Color.FromRgb(232, 236, 240));
            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
            dc.DrawRoundedRectangle(fg, null, new Rect(80, 70, 480, 340), 16, 16);
            double[] xs = [155, 265, 375, 485];
            double[] ys = [165, 315];
            foreach (var cy in ys)
                foreach (var cx in xs)
                    dc.DrawEllipse(bg, null, new Point(cx, cy), 22, 22);
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(outputPath);
        enc.Save(fs);
    }

    private static void RenderCircleLineSymmetryPart(string outputPath)
    {
        const int w = 640, h = 480;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = new SolidColorBrush(Color.FromRgb(235, 238, 242));
            var fg = new SolidColorBrush(Color.FromRgb(24, 28, 34));
            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
            // Sharp horizontal datum edge strictly at y = 160
            dc.DrawRectangle(fg, null, new Rect(0, 0, w, 160));
            // Circle radius 50 centered at (320, 170) -> eccentricity = 10 px, true symmetry = 20 px
            // Place circle below datum edge? Wait: y=170 with R=50 overlaps y=160! Use dark circle inside light band or light top/bottom!
            // Better: horizontal edge at y=160 (dark rect y=0..160) on left & right? No, circle at (320, 170) with R=50 crosses y=160.
            // Put dark thin strip y=0..160 only on x=0..240 and x=400..640? Even cleaner: datum line at y=160 on x=40..220 & x=420..600, wait: line ROI is x=60..580!
            // Simplest non-overlapping geometry: datum edge at y=160 (y=0..160 dark), and circle center at (320, 230) -> wait, eccentricity = 70 -> sym = 140!
            // Let's keep circle center (320, 170) and draw a horizontal datum line at y=160 ONLY as a crisp 2px? No, edges need contrast!
            // Put circle centered at (320, 170) R=50 inside a bright cutout (240..400), while datum line ROI x=60..220 is strictly at y=160!
            dc.DrawRectangle(bg, null, new Rect(240, 90, 160, 160));
            dc.DrawEllipse(fg, null, new Point(320, 170), 50, 50);
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(outputPath);
        enc.Save(fs);
    }

    private static void RenderAngledLineCirclePart(string outputPath)
    {
        const int w = 640, h = 480;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = new SolidColorBrush(Color.FromRgb(235, 238, 242));
            var fg = new SolidColorBrush(Color.FromRgb(24, 28, 34));
            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
            // Dark polygon with exact 45-degree hypotenuse along y = x from (0,0) to (480,480)
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(0, 0), true, true);
                ctx.LineTo(new Point(480, 480), true, false);
                ctx.LineTo(new Point(0, 480), true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(fg, null, geo);
            // Crisp dark circle centered at (460, 220), R = 30
            dc.DrawEllipse(fg, null, new Point(460, 220), 30, 30);
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(outputPath);
        enc.Save(fs);
    }
}
