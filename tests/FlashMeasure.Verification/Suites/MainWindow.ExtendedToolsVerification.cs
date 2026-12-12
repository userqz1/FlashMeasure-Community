using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.Core;

namespace FlashMeasure.App;

public partial class MainWindow
{
    internal async Task<object> VerifyInstrumentFeaturesAsync(string root)
    {
        static void Require(bool pass, string msg) { if (!pass) throw new InvalidOperationException(msg); }

        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        await RunCycle();
        Require(_lastRun?.Verdict == "OK", "圆孔板参考图试测失败。");

        // 1. Batch Tolerance Window + ISO 2768 table + Warning threshold
        var batchWin = new BatchToleranceWindow(_program, _lastRun) { Owner = this };
        App.PrepareHiddenVerification(batchWin);
        batchWin.Show();
        batchWin.ApplyToleranceTable(1, true);
        await App.ExportVisual(batchWin, Path.Combine(root, "batch-tolerance.png"));
        batchWin.Close();

        // Configure explicit warning band on the first circle so real-repositioned triggers Warning OK (yellow)
        CaptureUndo();
        var circles = _program.Items.Where(i => i.Kind == MeasurementKind.Circle).ToList();
        var lines = _program.Items.Where(i => i.Kind == MeasurementKind.Line).ToList();
        Require(circles.Count >= 2 && lines.Count >= 2, "圆孔板示例缺少基础圆或直线要素。");
        var circle = circles[0];
        circle.LowerTolerance = -1.0;
        circle.UpperTolerance = 1.0;
        circle.WarningLowerTolerance = -0.004;
        circle.WarningUpperTolerance = 0.004;

        // 2. Overview Edit Window: reorder + hide one reference line + Undo/Redo check
        var originalFirstId = _program.Items[0].Id;
        var originalSecondId = _program.Items[1].Id;
        var hiddenLine = lines[0];
        var overview = new OverviewEditWindow(_program, _lastRun) { Owner = this };
        App.PrepareHiddenVerification(overview);
        overview.Show();
        overview.SelectRowForVerification(1);
        overview.MoveSelected(-1);
        overview.SetVisibilityForVerification(hiddenLine.Id, false);
        await App.ExportVisual(overview, Path.Combine(root, "overview-edit.png"));
        CaptureUndo();
        overview.ApplyAndValidate();
        overview.Close();
        Require(_program.Items[0].Id == originalSecondId && _program.Items[1].Id == originalFirstId, "概括编辑上移排序未生效。");
        Require(!_program.Items.Single(i => i.Id == hiddenLine.Id).ShowInResults, "概括编辑隐藏要素未生效。");

        // Verify Undo & Redo roundtrip
        Undo_Click(this, new RoutedEventArgs());
        Require(_program.Items[0].Id == originalFirstId, "撤销未恢复原顺序。");
        Redo_Click(this, new RoutedEventArgs());
        Require(_program.Items[0].Id == originalSecondId && !_program.Items.Single(i => i.Id == hiddenLine.Id).ShowInResults, "重做未恢复排序与隐藏状态。");

        // 3. Save & Reopen in Continuous mode
        var saved = Path.Combine(root, "instrument-aligned.fmprog");
        await SaveProgramAt(saved);
        PrepareProduction();
        await OpenProgramForMode(saved);
        var reopenedCircle = _program.Items.Single(i => i.Id == circle.Id);
        Require(reopenedCircle.WarningUpperTolerance == 0.004 && reopenedCircle.WarningLowerTolerance == -0.004, "警报阈值保存重开丢失。");
        Require(!_program.Items.Single(i => i.Id == hiddenLine.Id).ShowInResults, "显示设定保存重开丢失。");

        // 4. Fill instrument batch metadata & execute on real-repositioned
        LotNumberBox.Text = "LOT-2026A";
        SerialCounterBox.Text = "0001";
        OperatorBox.Text = "张工";
        await LoadImage(Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "plate-ref", "real-repositioned.png"));
        var filesBefore = Directory.Exists(Path.Combine(_dataDir, "records")) ? Directory.GetFiles(Path.Combine(_dataDir, "records"), "*", SearchOption.AllDirectories).Length : 0;
        await RunCycle();
        var run = _lastRun ?? throw new Exception("连续测量未产出结果。");
        Require(run.Verdict == "OK" && run.HasWarning, "带警告 OK（黄色判定）未触发。");
        Require(run.LotNumber == "LOT-2026A" && run.SerialNumber == "0001" && run.OperatorName == "张工", "附加信息未写入测量结果。");
        Require(SerialCounterBox.Text == "0002", "串行计数器未自动递增。");
        Require(OledResultList.Items.Count == _program.Items.Count(i => i.ShowInResults), "隐藏要素不应出现在连续测量结果列表中。");
        await App.ExportVisual(this, Path.Combine(root, "warning-ok-continuous.png"));

        // 5. Sort by error + label display mode switch (delta)
        SortByErrorBox.IsChecked = true;
        var firstSorted = OledResultList.Items.Cast<OledResultRow>().First();
        Require(firstSorted.IsWarning && firstSorted.Id == circle.Id, "按误差排序未将带警告项目排至首位。");
        LabelModeCombo.SelectedIndex = 2; // ±delta
        await App.ExportVisual(this, Path.Combine(root, "sorted-delta-continuous.png"));
        LabelModeCombo.SelectedIndex = 0;
        SortByErrorBox.IsChecked = false;

        // 6. instrument layout spec Cancel Save
        var filesAfterSave = Directory.GetFiles(Path.Combine(_dataDir, "records"), "*", SearchOption.AllDirectories).Length;
        Require(filesAfterSave == filesBefore + 2, "连续测量应保存 CSV 与 JSON 两个文件。");
        CancelLastSave();
        var filesAfterCancel = Directory.GetFiles(Path.Combine(_dataDir, "records"), "*", SearchOption.AllDirectories).Length;
        Require(filesAfterCancel == filesBefore, "取消保存未删除上次测量生成的文件。");
        Require(SerialCounterBox.Text == "0001" && !NextImageButton.IsEnabled, "取消保存后计数器未回滚或按钮未置灰。");

        // 7. Geometric Tolerances (instrument layout spec) + Formula Calculation
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        await RunCycle();
        var refRun = _lastRun ?? throw new Exception("参考图试测失败。");
        var c1 = _program.Items.Where(i => i.Kind == MeasurementKind.Circle).ElementAt(0);
        var c2 = _program.Items.Where(i => i.Kind == MeasurementKind.Circle).ElementAt(1);
        var l1 = _program.Items.Where(i => i.Kind == MeasurementKind.Line).ElementAt(0);
        var l2 = _program.Items.Where(i => i.Kind == MeasurementKind.Line).ElementAt(1);
        var c1Res = refRun.Items.Single(r => r.ItemId == c1.Id);
        var c2Res = refRun.Items.Single(r => r.ItemId == c2.Id);

        _program.Items.Add(new MeasurementItem { Name = "顶边真直度", Kind = MeasurementKind.Straightness, ReferenceA = l1.Id, Nominal = 0, LowerTolerance = 0, UpperTolerance = 5.0, EvaluateTolerance = true });
        _program.Items.Add(new MeasurementItem { Name = "孔1真圆度", Kind = MeasurementKind.Circularity, ReferenceA = c1.Id, Nominal = 0, LowerTolerance = 0, UpperTolerance = 5.0, EvaluateTolerance = true });
        _program.Items.Add(new MeasurementItem { Name = "上下边平行度", Kind = MeasurementKind.Parallelism, ReferenceA = l1.Id, ReferenceB = l2.Id, Nominal = 0, LowerTolerance = 0, UpperTolerance = 10.0, EvaluateTolerance = true });
        _program.Items.Add(new MeasurementItem { Name = "直角度校验", Kind = MeasurementKind.Perpendicularity, ReferenceA = l1.Id, ReferenceB = l2.Id, Nominal = 0, LowerTolerance = 0, UpperTolerance = 2000.0, EvaluateTolerance = true });
        _program.Items.Add(new MeasurementItem { Name = "孔1位置度", Kind = MeasurementKind.Position, ReferenceA = c1.Id, TargetX = c1Res.DatumX ?? c1Res.Geometry[0].X, TargetY = c1Res.DatumY ?? c1Res.Geometry[0].Y, Nominal = 0, LowerTolerance = 0, UpperTolerance = 2.0, EvaluateTolerance = true });
        _program.Items.Add(new MeasurementItem { Name = "双孔同心度", Kind = MeasurementKind.Concentricity, ReferenceA = c1.Id, ReferenceB = c2.Id, Nominal = 0, LowerTolerance = 0, UpperTolerance = 1000.0, EvaluateTolerance = true });
        _program.Items.Add(new MeasurementItem { Name = "双孔对称度", Kind = MeasurementKind.Symmetry, ValueMode = "pair-to-datum", ReferenceA = c1.Id, ReferenceB = c2.Id, ReferenceC = l1.Id, Nominal = 0, LowerTolerance = 0, UpperTolerance = 2000.0, EvaluateTolerance = true });

        // Formula Editor Window visual + commit
        var formulaWin = new FormulaEditorWindow(_program, refRun) { Owner = this };
        App.PrepareHiddenVerification(formulaWin);
        formulaWin.Show();
        var expr = $"(\"{c1.Name}\"+\"{c2.Name}\")/2";
        var expectedAvg = ((c1Res.Value ?? 0) + (c2Res.Value ?? 0)) / 2.0;
        formulaWin.SetFormulaForVerification("双孔平均直径", expr, expectedAvg, -1.0, 1.0, true, "auto");
        await App.ExportVisual(formulaWin, Path.Combine(root, "formula-editor.png"));
        var formulaItem = formulaWin.ApplyAndValidate();
        formulaWin.Close();
        _program.Items.Add(formulaItem);

        // Verify scientific functions in FormulaEvaluator directly
        Require(Math.Abs(FormulaEvaluator.Evaluate("Sin(30) + Cos(60)", _ => 0) - 1.0) < 1e-9, "公式三角函数角度制校验失败。");
        Require(Math.Abs(FormulaEvaluator.Evaluate("Chord(10, 60)", _ => 0) - 10.0) < 1e-9, "公式 Chord 函数校验失败。");
        Require(Math.Abs(FormulaEvaluator.Evaluate("Arc(10, 180) / Pi", _ => 0) - 10.0) < 1e-9, "公式 Arc/Pi 函数校验失败。");
        Require(Math.Abs(FormulaEvaluator.Evaluate("Max(2, 8, 5) - Min(2, 8, 5)", _ => 0) - 6.0) < 1e-9, "公式 Max/Min 函数校验失败。");

        ToolsTabs.SelectedIndex = 3; // 几何公差 tab
        await RunCycle();
        var gdtRun = _lastRun ?? throw new Exception("几何公差与公式试测失败。");
        Require(gdtRun.Verdict == "OK", "几何公差与公式综合判定应为 OK：" + gdtRun.Message);
        var straightVal = gdtRun.Items.Single(i => i.Name == "顶边真直度").Value ?? throw new Exception("真直度未测出。");
        var circVal = gdtRun.Items.Single(i => i.Name == "孔1真圆度").Value ?? throw new Exception("真圆度未测出。");
        var paraVal = gdtRun.Items.Single(i => i.Name == "上下边平行度").Value ?? throw new Exception("平行度未测出。");
        var posVal = gdtRun.Items.Single(i => i.Name == "孔1位置度").Value ?? throw new Exception("位置度未测出。");
        var calcVal = gdtRun.Items.Single(i => i.Name == "双孔平均直径").Value ?? throw new Exception("运算公式未测出。");
        Require(straightVal >= 0 && straightVal < 5.0 && circVal >= 0 && circVal < 5.0 && paraVal >= 0 && posVal < 1e-6, "几何公差数值超出合理物理范围。");
        Require(Math.Abs(calcVal - expectedAvg) < 1e-6, "运算公式结果与手算不一致。");
        await App.ExportVisual(this, Path.Combine(root, "gdt-tab-setup.png"));
        ToolsTabs.SelectedIndex = 0;

        // 8. EdgeWidth Max/Min vs Average on real local-fixtures/plate-tools sample
        await LoadDemoFrom("local-fixtures/plate-tools");
        var widthItem = _program.Items.First(i => i.Kind == MeasurementKind.EdgeWidth);
        widthItem.ValueMode = "average";
        await RunCycle();
        var avgWidth = _lastRun!.Items.Single(i => i.ItemId == widthItem.Id).Value ?? throw new Exception("平均宽度未测出。");
        widthItem.ValueMode = "maximum";
        await RunCycle();
        var maxWidth = _lastRun!.Items.Single(i => i.ItemId == widthItem.Id).Value ?? throw new Exception("最大宽度未测出。");
        widthItem.ValueMode = "minimum";
        await RunCycle();
        var minWidth = _lastRun!.Items.Single(i => i.ItemId == widthItem.Id).Value ?? throw new Exception("最小宽度未测出。");
        Require(maxWidth >= avgWidth && avgWidth >= minWidth && minWidth > 0, "最大/平均/最小宽度大小关系不成立。");

        // 9. Multi-Workpiece Simultaneous Detection on real 2-workpiece composite photograph
        await LoadDemoFrom("local-fixtures/plate-ref");
        _program.Template.MultiWorkpiece = true;
        _program.Template.MaxWorkpieces = 4;
        var multiProgPath = Path.Combine(root, "multi-workpiece.fmprog");
        await SaveProgramAt(multiProgPath);

        var twoPartsImagePath = Path.Combine(root, "two-workpieces-scene.png");
        CreateTwoWorkpieceScene(
            Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "plate-ref", "reference.png"),
            Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "plate-ref", "real-repositioned.png"),
            twoPartsImagePath);

        PrepareProduction();
        await OpenProgramForMode(multiProgPath);
        LotNumberBox.Text = "LOT-MULTI-01";
        SerialCounterBox.Text = "0010";
        OperatorBox.Text = "王工";
        await LoadImage(twoPartsImagePath);
        await RunCycle();
        var multiRun = _lastRun ?? throw new Exception("多工件检测未产出结果。");
        Require(multiRun.Workpieces.Count == 2, $"期望检出 2 个工件，实际检出 {multiRun.Workpieces.Count} 个。");
        Require(multiRun.Verdict == "OK", "双工件同时检测应为 OK：" + multiRun.Message);
        Require(ViewModeBar.Visibility == Visibility.Visible && ViewModeCombo.Items.Count == 3, "多工件显示模式下拉未显示。");
        await App.ExportVisual(this, Path.Combine(root, "multi-workpiece-summary.png"));
        ViewModeCombo.SelectedIndex = 2; // Switch to Workpiece #2 (repositioned/rotated)
        await App.ExportVisual(this, Path.Combine(root, "multi-workpiece-part2.png"));
        var wp2Angle = multiRun.Workpieces[1].AngleDegrees;

        // Second lot run for Statistics Lot/Operator filtering check
        NextCycle();
        LotNumberBox.Text = "LOT-MULTI-02";
        OperatorBox.Text = "李工";
        await LoadImage(Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "plate-ref", "reference.png"));
        await RunCycle();

        // 10. instrument Thumbnail Program Browser
        var browser = new ProgramBrowserWindow(root, true) { Owner = this };
        App.PrepareHiddenVerification(browser);
        browser.Show();
        Require(browser.EntryCount >= 2, "缩略图程序浏览器未扫描到测试程序。");
        browser.SelectIndexForVerification(0);
        await App.ExportVisual(browser, Path.Combine(root, "program-browser.png"));
        browser.Close();

        // 11. Statistics Lot/Operator Filtering + Chart PNG + Full Inspection HTML Report (Ch 7)
        var statsDir = Path.Combine(_dataDir, "records");
        var statsWin = new StatisticsWindow(statsDir) { Owner = this };
        App.PrepareHiddenVerification(statsWin);
        statsWin.Show();
        var filteredSeries = await statsWin.ExtractForVerificationAsync(_program.Name, _program.Items.First(i => i.Kind == MeasurementKind.Circle).Id, lotNumber: "LOT-MULTI-01", operatorName: "王工");
        var matchedFiles = filteredSeries.Points.Select(p => p.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        Require(matchedFiles == 1 && filteredSeries.Total == 2, $"批号+担当者筛选期望 1 笔记录（2 件多工件），实际 {matchedFiles} 笔 / {filteredSeries.Total} 件。");
        statsWin.SelectTabForVerification(1); // Trend tab
        var chartExportPath = Path.Combine(root, "stats-trend-export.png");
        statsWin.ExportChartPng(chartExportPath, false);
        Require(File.Exists(chartExportPath) && new FileInfo(chartExportPath).Length > 1000, "统计图表 PNG 导出失败。");
        var statsReportHtml = Path.Combine(root, "statistics-report.html");
        statsWin.ExportStatisticsReportHtml(statsReportHtml);
        Require(File.Exists(statsReportHtml) && File.ReadAllText(statsReportHtml).Contains("data:image/png;base64,", StringComparison.Ordinal), "统计检验 HTML 报告未内嵌图表。");
        await App.ExportVisual(statsWin, Path.Combine(root, "statistics-filtered.png"));
        statsWin.Close();

        // 12. Enhanced ReportWindow (Custom Header + Real XPS Export + Multi-Workpiece HTML)
        var repWin = new ReportWindow(multiRun, new SingleReportOptions { Title = "多工件连续检验报告", CompanyName = "星光精密质检部", LengthDecimals = 3 }) { Owner = this };
        App.PrepareHiddenVerification(repWin);
        repWin.Show();
        repWin.SetCustomFieldsForVerification("多工件连续检验报告", "星光精密质检部", "LOT-MULTI-01", "软件对齐验收备注");
        var xpsPath = Path.Combine(root, "multi-report.xps");
        repWin.WriteXps(xpsPath);
        Require(File.Exists(xpsPath) && new FileInfo(xpsPath).Length > 4000, "XPS 报告未生成或内容为空。");
        await App.ExportVisual(repWin, Path.Combine(root, "report-enhanced.png"));
        repWin.Close();

        // 13. Multi-Tab OptionsWindow roundtrip (isolated config file, never touches real options.json)
        var optPath = Path.Combine(root, "options-ext.json");
        var optWin = new OptionsWindow(optPath) { Owner = this };
        App.PrepareHiddenVerification(optWin);
        optWin.Show();
        optWin.SetPreferencesForVerification(4, ";", "星光精密质检部", "陈工", true);
        optWin.SaveForVerification();
        await App.ExportVisual(optWin, Path.Combine(root, "options-extended.png"));
        optWin.Close();
        var reloadedOpt = LocalSettingsStore.Load(optPath);
        Require(reloadedOpt.LengthDecimals == 4 && reloadedOpt.CsvDelimiter == ";" && reloadedOpt.DefaultCompanyName == "星光精密质检部" && reloadedOpt.DefaultOperatorName == "陈工", "扩展选项保存重开验证失败。");

        // 14. SetupEntryWindow + WorkflowHelpWindow visual verification
        var entryWin = new SetupEntryWindow([saved, multiProgPath]) { Owner = this };
        App.PrepareHiddenVerification(entryWin);
        entryWin.Show();
        await App.ExportVisual(entryWin, Path.Combine(root, "setup-entry.png"));
        entryWin.Close();

        var helpWin = new WorkflowHelpWindow { Owner = this };
        App.PrepareHiddenVerification(helpWin);
        helpWin.Show();
        await App.ExportVisual(helpWin, Path.Combine(root, "workflow-help.png"));
        helpWin.Close();

        // 15. Continuous Batch Inspection (2 real images) + RecordsWindow filtering & summary CSV
        LotNumberBox.Text = "LOT-BATCH-99";
        SerialCounterBox.Text = "0100";
        OperatorBox.Text = "赵工";
        var batchRes = await RunBatchInspectionAsync([
            Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "plate-ref", "reference.png"),
            Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "plate-ref", "real-repositioned.png")
        ]);
        Require(batchRes.Total == 2 && batchRes.Ok == 2 && SerialCounterBox.Text == "0102", "连续批量检图未完成 2 张或串行号未递增。");

        var recWin = new RecordsWindow(statsDir) { Owner = this };
        App.PrepareHiddenVerification(recWin);
        recWin.Show();
        await recWin.InitialLoad;
        recWin.FilterForVerification("OK", "LOT-BATCH-99");
        Require(recWin.RecordCount == 2, $"记录筛选期望 2 条，实际 {recWin.RecordCount} 条。");
        var summaryCsv = Path.Combine(root, "records-summary.csv");
        recWin.ExportSummaryCsv(summaryCsv);
        Require(File.Exists(summaryCsv) && File.ReadAllLines(summaryCsv).Length == 3, "记录汇总 CSV 行数不正确。");
        await App.ExportVisual(recWin, Path.Combine(root, "records-filtered.png"));
        recWin.Close();

        // 16. Setup Duplicate Item + Annotated Canvas PNG export
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        await RunCycle();
        SelectItem(_program.Items[0].Id);
        var beforeCount = _program.Items.Count;
        var dup = DuplicateSelectedItem();
        Require(dup != null && _program.Items.Count == beforeCount + 1, "复制测量项目未生效。");
        var annotatedPng = Path.Combine(root, "annotated-canvas.png");
        ExportCanvasPng(annotatedPng);
        Require(File.Exists(annotatedPng) && new FileInfo(annotatedPng).Length > 5000, "带标注画面 PNG 导出失败。");

        _dirty = false;
        return new
        {
            BatchToleranceDialog = true,
            OverviewReorderAndHide = true,
            UndoRedoVerified = true,
            WarningOkYellowTriggered = run.HasWarning,
            BatchMetadataPersisted = new { run.LotNumber, run.SerialNumber, run.OperatorName },
            SerialAutoIncrementAndRollback = true,
            SortByErrorVerified = true,
            CancelSaveDeletedLastCycle = true,
            GeometricTolerances = new { Straightness = straightVal, Circularity = circVal, Parallelism = paraVal, Position = posVal },
            FormulaCalculation = new { Expression = expr, Value = calcVal, Expected = expectedAvg },
            EdgeWidthModes = new { Min = minWidth, Avg = avgWidth, Max = maxWidth },
            MultiWorkpiece = new { DetectedCount = multiRun.Workpieces.Count, Verdict = multiRun.Verdict, Part2AngleDegrees = wp2Angle },
            ProgramBrowserEntries = browser.EntryCount,
            StatisticsLotFilterCount = filteredSeries.Total,
            StatisticsChartPngExported = true,
            StatisticsHtmlReportExported = true,
            ReportXpsExported = true,
            ExtendedOptionsRoundtrip = true,
            ContinuousBatchInspection = new { batchRes.Total, batchRes.Ok },
            RecordsFilteredCount = 2,
            DuplicateItemAndCanvasExport = true
        };
    }

    private static void CreateTwoWorkpieceScene(string leftImagePath, string rightImagePath, string outputPath)
    {
        static BitmapSource LoadBmp(string p)
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(Path.GetFullPath(p));
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        var left = LoadBmp(leftImagePath);
        var right = LoadBmp(rightImagePath);
        var totalW = left.PixelWidth + right.PixelWidth;
        var totalH = Math.Max(left.PixelHeight, right.PixelHeight);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, totalW, totalH));
            dc.DrawImage(left, new Rect(0, 0, left.PixelWidth, left.PixelHeight));
            dc.DrawImage(right, new Rect(left.PixelWidth, 0, right.PixelWidth, right.PixelHeight));
        }
        var rtb = new RenderTargetBitmap(totalW, totalH, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        // Convert to Gray8 so QiVision receives clean single-channel 8-bit image matching original photographs
        var gray = new FormatConvertedBitmap(rtb, PixelFormats.Gray8, null, 0);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(gray));
        using var fs = File.Create(outputPath);
        enc.Save(fs);
    }
}
