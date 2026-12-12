using System.IO;
using System.IO.Compression;
using System.Windows;
using FlashMeasure.Core;

namespace FlashMeasure.App;

public partial class MainWindow
{
    internal async Task<object> VerifySoftwareFeaturesAsync(string root)
    {
        static void Require(bool pass, string msg) { if (!pass) throw new InvalidOperationException(msg); }

        // =========================================================================
        // 1. Interactive Canvas ROI Grab-Handle Drag Editing + Undo Restoration
        // =========================================================================
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        var circle = _program.Items.First(i => i.Kind == MeasurementKind.Circle);
        var origCx = circle.Roi.CenterX;
        var origCy = circle.Roi.CenterY;
        var origR = circle.Roi.Radius;
        ItemList.SelectedItem = circle;
        Require(CanvasView.AllowHandleEditing, "设定模式下参考图未开启画布手柄拖拽编辑。");

        CanvasView.SimulateHandleDragForVerification(circle.Id, "b", origCx + origR + 8.0, origCy);
        var resizedR = _program.Items.Single(i => i.Id == circle.Id).Roi.Radius;
        Require(Math.Abs(resizedR - (origR + 8.0)) < 0.2, $"拖拽半径手柄未生效：预期 {origR + 8.0:0.##}，实际 {resizedR:0.##}");

        CanvasView.SimulateHandleDragForVerification(circle.Id, "a", origCx + 6.0, origCy - 4.0);
        var movedItem = _program.Items.Single(i => i.Id == circle.Id);
        Require(Math.Abs(movedItem.Roi.CenterX - (origCx + 6.0)) < 0.2 && Math.Abs(movedItem.Roi.CenterY - (origCy - 4.0)) < 0.2,
            "拖拽圆心手柄平移未生效。");

        Undo_Click(this, new RoutedEventArgs());
        Undo_Click(this, new RoutedEventArgs());
        var restored = _program.Items.Single(i => i.Id == circle.Id);
        Require(Math.Abs(restored.Roi.Radius - origR) < 0.1 && Math.Abs(restored.Roi.CenterX - origCx) < 0.1,
            "ROI 拖拽后 Undo 未能恢复原始几何。");

        // =========================================================================
        // 2. Multi-Layer Management (Group + Visibility Toggle + Save/Reopen)
        // =========================================================================
        var lineIds = _program.Items.Where(i => i.Kind == MeasurementKind.Line).Select(i => i.Id).ToList();
        var circleIds = _program.Items.Where(i => i.Kind == MeasurementKind.Circle).Select(i => i.Id).ToList();
        var layerWin = new LayerManagerWindow(_program) { Owner = this };
        App.PrepareHiddenVerification(layerWin);
        layerWin.Show();
        foreach (var id in lineIds) layerWin.SetItemLayerForVerification(id, "外形尺寸");
        foreach (var id in circleIds) layerWin.SetItemLayerForVerification(id, "孔位尺寸");
        layerWin.SetLayerVisibleForVerification("外形尺寸", false);
        await App.ExportVisual(layerWin, Path.Combine(root, "sw-layers.png"));
        layerWin.ApplyChanges();
        layerWin.Close();
        RefreshProgram();

        var visibleOverlayIds = CanvasView.Overlays.Select(o => o.Id).ToHashSet(StringComparer.Ordinal);
        Require(lineIds.All(id => !visibleOverlayIds.Contains(id)), "隐藏「外形尺寸」图层后直线仍在画布上显示。");
        Require(circleIds.All(id => visibleOverlayIds.Contains(id)), "未隐藏的「孔位尺寸」图层圆未在画布上显示。");

        var layersProgPath = Path.Combine(root, "sw-layers.fmprog");
        await SaveProgramAt(layersProgPath);
        await OpenProgramForMode(layersProgPath);
        Require(_program.HiddenLayers.Contains("外形尺寸"), "图层隐藏状态保存重开丢失。");
        Require(_program.Items.Single(i => i.Id == circleIds[0]).Layer == "孔位尺寸", "要素所属图层保存重开丢失。");
        var verifiedHiddenLayers = _program.HiddenLayers.Count;

        // =========================================================================
        // 3. CAD (DXF) Import, Wireframe Alignment, Asset Bundling & Entity-to-Item Conversion
        // =========================================================================
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        var imgW = CanvasView.ImageSource?.PixelWidth ?? 640;
        var imgH = CanvasView.ImageSource?.PixelHeight ?? 480;
        var c1 = _program.Items.First(i => i.Kind == MeasurementKind.Circle);
        var c2 = _program.Items.Last(i => i.Kind == MeasurementKind.Circle);
        var l1 = _program.Items.First(i => i.Kind == MeasurementKind.Line);
        var srcDxfPath = Path.Combine(root, "plate-cad-source.dxf");
        DxfImporter.WriteSampleDxf(srcDxfPath, [
            ("circle", c1.Roi.CenterX, c1.Roi.CenterY, 0, 0, c1.Roi.Radius),
            ("circle", c2.Roi.CenterX, c2.Roi.CenterY, 0, 0, c2.Roi.Radius),
            ("line", l1.Roi.X1, l1.Roi.Y1, l1.Roi.X2, l1.Roi.Y2, 0)
        ]);

        var cadWin = new CadImportWindow(_program.CadOverlay, CanvasView.ImageSource, imgW, imgH) { Owner = this };
        App.PrepareHiddenVerification(cadWin);
        cadWin.Show();
        cadWin.ConfigureForVerification(srcDxfPath, 1.0, 0, 0, flipY: false, convertToItems: true);
        await App.ExportVisual(cadWin, Path.Combine(root, "sw-cad-import.png"));
        cadWin.ApplyAndValidate();
        var cadSettings = cadWin.Settings;
        var cadGenerated = cadWin.GeneratedItems;
        cadWin.Close();

        Require(cadGenerated.Count >= 3 && cadGenerated.All(g => g.Layer == "CAD导入图层"), $"DXF 自动转要素数量异常：{cadGenerated.Count}");
        _program.CadOverlay = cadSettings;
        _program.Items.AddRange(cadGenerated);
        RefreshProgram();
        Require(CanvasView.CadShapes.Count >= 3, "主画面未叠加 DXF 青色线框。");
        await App.ExportVisual(this, Path.Combine(root, "sw-cad-canvas.png"));

        var cadProgPath = Path.Combine(root, "sw-cad.fmprog");
        await SaveProgramAt(cadProgPath);
        File.Delete(srcDxfPath); // Prove DXF was bundled into .fmprog.assets!
        await OpenProgramForMode(cadProgPath);
        Require(_program.CadOverlay.Enabled && File.Exists(_program.CadOverlay.DxfPath) && CanvasView.CadShapes.Count >= 3,
            "DXF 图纸打包保存后删除原路径重开未能恢复叠加。");
        var verifiedCadShapes = CanvasView.CadShapes.Count;

        // =========================================================================
        // 4. GD&T MMC Ⓜ Bonus Tolerance + Cross-Program Integration Formulas & OR Logic
        // =========================================================================
        SetMode(false);
        await LoadDemoFrom("local-fixtures/plate-ref");
        _program.Datum.Enabled = false;
        await RunCycle();
        var baseRun = _lastRun ?? throw new Exception("MMC 基准预测失败。");
        var holeItem = _program.Items.First(i => i.Kind == MeasurementKind.Circle);
        var holeBase = baseRun.Items.Single(r => r.ItemId == holeItem.Id);
        var actualDia = holeBase.Value ?? throw new Exception("基准圆孔直径为空。");
        var actualCenter = holeBase.Geometry[0];

        // Configure hole tolerance so actualDia > LowerLimit by ~1.5 px → MMC bonus ≈ +1.5 px
        holeItem.Nominal = actualDia - 0.5;
        holeItem.LowerTolerance = -1.0;
        holeItem.UpperTolerance = 2.0;
        holeItem.EvaluateTolerance = true;

        // Add Position GD&T with target offset 0.25 px (Position = 2 * 0.25 = 0.50 px)
        // Under RFS (UpperLimit = 0.15 px), 0.50 > 0.15 → NG; under MMC (+1.50 px bonus), UpperLimit = 1.65 → OK!
        var rfsPos = new MeasurementItem
        {
            Name = "圆孔RFS对照位置度",
            Kind = MeasurementKind.Position,
            ReferenceA = holeItem.Id,
            MaterialCondition = "RFS",
            TargetX = actualCenter.X + 0.25,
            TargetY = actualCenter.Y,
            Nominal = 0,
            LowerTolerance = 0,
            UpperTolerance = 0.15,
            EvaluateTolerance = true
        };
        var mmcPos = new MeasurementItem
        {
            Name = "圆孔MMC位置度",
            Kind = MeasurementKind.Position,
            ReferenceA = holeItem.Id,
            MaterialCondition = "MMC",
            SizeReferenceId = holeItem.Id,
            TargetX = actualCenter.X + 0.25,
            TargetY = actualCenter.Y,
            Nominal = 0,
            LowerTolerance = 0,
            UpperTolerance = 0.15,
            EvaluateTolerance = true
        };
        _program.Items.Add(rfsPos);
        _program.Items.Add(mmcPos);
        await RunCycle();
        var mmcRun = _lastRun ?? throw new Exception("MMC 实测失败。");
        var rfsRes = mmcRun.Items.Single(r => r.ItemId == rfsPos.Id);
        var mmcRes = mmcRun.Items.Single(r => r.ItemId == mmcPos.Id);
        Require(rfsRes.Verdict == "NG", $"RFS 对照位置度预期应为 NG，实际 {rfsRes.Verdict}（值 {rfsRes.Value:0.###}）");
        Require(mmcRes.Verdict == "OK", $"MMC 实体补偿位置度未判定 OK：{mmcRes.Value:0.###} / 上限 {mmcRes.UpperLimit:0.###} ({mmcRes.Message})");
        Require(mmcRes.UpperLimit > 1.2 && mmcRes.EvaluationMethod.Contains("MMC Ⓜ 实体补偿", StringComparison.Ordinal),
            "MMC 实体补偿动态上限或评定说明不正确：" + mmcRes.EvaluationMethod);

        var mmcProgPath = Path.Combine(root, "sw-mmc.fmprog");
        await SaveProgramAt(mmcProgPath);
        await OpenProgramForMode(mmcProgPath);
        var reopenedMmc = _program.Items.Single(i => i.Id == mmcPos.Id);
        Require(reopenedMmc.MaterialCondition == "MMC" && reopenedMmc.SizeReferenceId == holeItem.Id,
            "MMC 实体补偿配置保存重开丢失。");

        // Create two programs for Chapter 5 Cross-Program Formulas + AND/OR logic
        var stepOkProg = Path.Combine(root, "sw-int-step1.fmprog");
        await LoadDemoFrom("local-fixtures/plate-ref");
        await SaveProgramAt(stepOkProg);

        var stepNgProg = Path.Combine(root, "sw-int-step2.fmprog");
        var hole2 = _program.Items.First(i => i.Kind == MeasurementKind.Circle);
        hole2.Nominal = 50.0; hole2.LowerTolerance = -0.1; hole2.UpperTolerance = 0.1; hole2.EvaluateTolerance = true;
        await SaveProgramAt(stepNgProg);

        var intPlanPath = Path.Combine(root, "sw-integration-formula.fmint");
        var intPlan = new IntegrationPlan
        {
            Name = "跨程序公式与OR逻辑验证",
            LogicMode = "OR",
            Entries =
            [
                new IntegrationEntry { Name = "步骤A", ProgramPath = stepOkProg, Enabled = true },
                new IntegrationEntry { Name = "步骤B", ProgramPath = stepNgProg, Enabled = true }
            ],
            CrossFormulas =
            [
                new IntegrationFormula
                {
                    Name = "双步骤孔径均值",
                    Formula = $"(\"步骤A / {hole2.Name}\" + \"步骤B / {hole2.Name}\") / 2",
                    Nominal = 107.0,
                    LowerTolerance = -3.0,
                    UpperTolerance = 3.0,
                    EvaluateTolerance = true
                }
            ]
        };
        IntegrationStorage.Save(intPlan, intPlanPath);
        var reloadedPlan = IntegrationStorage.Load(intPlanPath);
        Require(reloadedPlan.LogicMode == "OR" && reloadedPlan.CrossFormulas.Count == 1, "整合方案 OR 逻辑或跨程序公式保存重开丢失。");

        var intWin = new IntegrationWindow(intPlanPath) { Owner = this };
        App.PrepareHiddenVerification(intWin);
        intWin.Show();
        await App.ExportVisual(intWin, Path.Combine(root, "sw-integration-formula.png"));
        intWin.Close();

        var repoImg = Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "plate-ref", "real-repositioned.png");
        var orRun = await IntegrationExecutor.RunAsync(_engine, reloadedPlan, repoImg);
        var formulaItem = orRun.Summary.Items.SingleOrDefault(i => i.Name == "双步骤孔径均值")
            ?? throw new Exception("跨程序整合公式未出现在综合结果中。");
        Require(formulaItem.Verdict == "OK" && formulaItem.Value is double fVal && fVal > 100 && fVal < 115,
            $"跨程序整合公式求值异常：{formulaItem.Value} ({formulaItem.Message})");
        Require(orRun.Steps[0].Result.Verdict == "OK" && orRun.Steps[1].Result.Verdict == "NG", "整合两步骤预期应为一步 OK 一步 NG。");
        Require(orRun.Summary.Verdict == "OK", "OR 逻辑下存在 OK 步骤但综合未判 OK：" + orRun.Summary.Message);

        reloadedPlan.LogicMode = "AND";
        var andRun = await IntegrationExecutor.RunAsync(_engine, reloadedPlan, repoImg);
        Require(andRun.Summary.Verdict == "NG", "AND 逻辑下含 NG 步骤但综合未判 NG：" + andRun.Summary.Message);

        // =========================================================================
        // 5. Excel (.xlsx), Custom Excel Template Auto-Fill & Q-DAS (.dfq) Exports
        // =========================================================================
        var xlsxPath = Path.Combine(root, "sw-report.xlsx");
        var tplPath = Path.Combine(root, "sw-factory-template.xlsx");
        var filledPath = Path.Combine(root, "sw-factory-filled.xlsx");
        var dfqPath = Path.Combine(root, "sw-export.dfq");
        var statXlsxPath = Path.Combine(root, "sw-stats.xlsx");
        var statDfqPath = Path.Combine(root, "sw-stats.dfq");

        var reportOpts = new SingleReportOptions
        {
            Title = "闪测工作台纯软件验收报告",
            CompanyName = "测试质检部",
            LotNumber = "LOT-SW-01",
            SerialNumber = "0001",
            OperatorName = "质检员",
            LengthDecimals = 3
        };
        ExportFormats.WriteXlsxReport(mmcRun, xlsxPath, reportOpts);
        ExportFormats.WriteSampleXlsxTemplate(tplPath);
        ExportFormats.FillXlsxTemplate(tplPath, mmcRun, filledPath, reportOpts);
        ExportFormats.WriteQdasDfq(mmcRun, dfqPath);

        using (var z = ZipFile.OpenRead(xlsxPath))
        {
            Require(z.GetEntry("xl/worksheets/sheet1.xml") is not null && z.GetEntry("xl/styles.xml") is not null, "生成的报告 .xlsx 结构不完整。");
        }
        using (var zf = ZipFile.OpenRead(filledPath))
        {
            var e = zf.GetEntry("xl/worksheets/sheet1.xml") ?? throw new Exception("填充后的 .xlsx 缺少工作表。");
            using var sr = new StreamReader(e.Open());
            var xml = sr.ReadToEnd();
            Require(!xml.Contains("{{PROGRAM}}", StringComparison.Ordinal) && !xml.Contains("{{ITEM_1_VALUE}}", StringComparison.Ordinal),
                "自定义 Excel 模板中存在未替换的占位符。");
            Require(xml.Contains("LOT-SW-01", StringComparison.Ordinal) && xml.Contains("测试质检部", StringComparison.Ordinal),
                "自定义 Excel 模板未写入真实抬头/批号数据。");
        }
        var dfqText = File.ReadAllText(dfqPath);
        Require(dfqText.Contains("K0100", StringComparison.Ordinal) && dfqText.Contains("K2002/1", StringComparison.Ordinal) &&
                dfqText.Contains("K0001/1", StringComparison.Ordinal) && dfqText.Contains("K2110/1", StringComparison.Ordinal),
            "Q-DAS (.dfq) 缺少必需 K-field 字段。");

        // Also test Statistics Excel & Q-DAS export on real 2-run records
        var statRecords = new[]
        {
            new ProductionRecord("r1.json", mmcRun),
            new ProductionRecord("r2.json", baseRun)
        };
        var summaryStats = ProductionStatistics.Analyze(statRecords, holeItem.Id, 10);
        ExportFormats.WriteStatisticsXlsx(summaryStats, statXlsxPath);
        ExportFormats.WriteStatisticsQdasDfq(summaryStats, statDfqPath);
        Require(new FileInfo(statXlsxPath).Length > 1500 && File.ReadAllText(statDfqPath).Contains("K0001/1", StringComparison.Ordinal),
            "统计 Excel 或 Q-DAS 导出失败。");

        var repWin = new ReportWindow(mmcRun, reportOpts) { Owner = this };
        App.PrepareHiddenVerification(repWin);
        repWin.Show();
        await App.ExportVisual(repWin, Path.Combine(root, "sw-report-exports.png"));
        repWin.Close();

        // =========================================================================
        // 6. Barcode Scanner Program Switch + ConfirmBeforeSave + Multi-Language (UiStrings)
        // =========================================================================
        var barcodeProgPath = Path.Combine(root, "BC-PART-01.fmprog");
        await LoadDemoFrom("local-fixtures/plate-ref");
        await SaveProgramAt(barcodeProgPath);

        PrepareProduction();
        var switched = await ProcessBarcodeInputAsync("PROG:BC-PART-01|LOT:LOT-8801|SN:0042|OP:扫码员");
        Require(switched, "扫码切换程序未能匹配并加载目标程序。");
        Require(LotNumberBox.Text == "LOT-8801" && SerialCounterBox.Text == "0042" && OperatorBox.Text == "扫码员",
            $"扫码解析批次字段失败：Lot={LotNumberBox.Text}, SN={SerialCounterBox.Text}, Op={OperatorBox.Text}");
        await App.ExportVisual(this, Path.Combine(root, "sw-barcode-continuous.png"));

        var isoOptsPath = Path.Combine(root, "sw-options.json");
        var isoOptsDir = Path.Combine(root, "sw-opts-data");
        Directory.CreateDirectory(isoOptsDir);
        var optWin = new OptionsWindow(isoOptsPath) { Owner = this };
        App.PrepareHiddenVerification(optWin);
        optWin.Show();
        optWin.SetSoftwareOptionsForVerification(confirmBeforeSave: true, uiLanguage: "en-US", dataDirectory: isoOptsDir);
        optWin.SaveForVerification();
        optWin.Close();
        var reloadedOpts = LocalSettingsStore.Load(isoOptsPath);
        Require(reloadedOpts.ConfirmBeforeSave && reloadedOpts.UiLanguage == "en-US", "ConfirmBeforeSave 或界面语言选项保存重开丢失。");
        var enMenuLabel = UiStrings.T("menu.continuous");
        Require(enMenuLabel == "Run Measurement", "英文语言包切换异常：" + enMenuLabel);
        UiStrings.CurrentLanguage = "ja-JP";
        var jaMenuLabel = UiStrings.T("menu.continuous");
        Require(jaMenuLabel == "連続測定", "日文语言包切换异常：" + jaMenuLabel);
        UiStrings.CurrentLanguage = "zh-CN";

        // =========================================================================
        // 7. Multi-Role RBAC Accounts (Operator/Engineer/Admin) & Append-Only Audit Log
        // =========================================================================
        var rbacDir = Path.Combine(root, "rbac-data");
        Directory.CreateDirectory(rbacDir);
        var rbacOptsPath = Path.Combine(root, "sw-rbac-options.json");
        var rbacSettings = new LocalSettings
        {
            DataDirectory = rbacDir,
            MultiUserEnabled = true,
            Users =
            [
                UserAccountService.CreateAccount("admin", "系统管理员", UserRole.Admin, "Admin#2026"),
                UserAccountService.CreateAccount("eng1", "张工艺", UserRole.Engineer, "Eng#2026"),
                UserAccountService.CreateAccount("op1", "李操作", UserRole.Operator, "Op#2026")
            ]
        };
        LocalSettingsStore.Save(rbacSettings, rbacOptsPath);
        var reloadedRbac = LocalSettingsStore.Load(rbacOptsPath);
        var authAdmin = UserAccountService.Authenticate(reloadedRbac, "admin", "Admin#2026");
        var authWrong = UserAccountService.Authenticate(reloadedRbac, "admin", "WrongPwd!");
        var authOp = UserAccountService.Authenticate(reloadedRbac, "op1", "Op#2026");
        var authEng = UserAccountService.Authenticate(reloadedRbac, "eng1", "Eng#2026");
        Require(authAdmin?.Role == UserRole.Admin && authWrong is null, "多角色 PBKDF2 登录验证或错密码拦截异常。");
        Require(authOp?.Role == UserRole.Operator && authOp.Role < UserRole.Engineer && authEng?.Role == UserRole.Engineer,
            "操作员/工艺员角色权限层级判断异常。");

        AuditLogStore.Append(rbacDir, "admin", "Admin", "创建多角色账号", "新增 admin / eng1 / op1");
        AuditLogStore.Append(rbacDir, "eng1", "Engineer", "保存测量程序", "sw-mmc.fmprog（启用 MMC Ⓜ 补偿）");
        AuditLogStore.Append(rbacDir, "op1", "Operator", "扫码切换程序", "BC-PART-01 · 批号 LOT-8801");
        var auditRows = AuditLogStore.ReadAll(rbacDir);
        Require(auditRows.Count >= 3, $"审计日志读取条数不足：{auditRows.Count}");
        var auditCsvPath = Path.Combine(root, "sw-audit-log.csv");
        AuditLogStore.ExportCsv(auditRows, auditCsvPath);
        Require(File.ReadAllText(auditCsvPath).Contains("保存测量程序", StringComparison.Ordinal), "审计日志 CSV 导出内容缺失。");

        var secWin = new AccessProtectionWindow(rbacOptsPath) { Owner = this };
        App.PrepareHiddenVerification(secWin);
        secWin.Show();
        secWin.SelectTabForVerification(1);
        await App.ExportVisual(secWin, Path.Combine(root, "sw-security-rbac.png"));
        secWin.SelectTabForVerification(2);
        await App.ExportVisual(secWin, Path.Combine(root, "sw-security-audit.png"));

        // Verify strict Admin-only lock on modifying security policy & machine calibration in multi-user mode
        try
        {
            AccessGuard.SetActiveUser(null);
            Require(!AccessGuard.IsCurrentUserAuthorized(reloadedRbac, UserRole.Engineer) &&
                    !AccessGuard.IsCurrentUserAuthorized(reloadedRbac, UserRole.Admin),
                "RBAC 权限校验: 未登录状态不应拥有工艺员或管理员权限。");
            secWin.SetMultiUserCheckedForVerification(false);
            Require(!secWin.TrySaveWithoutPromptForVerification() && LocalSettingsStore.Load(rbacOptsPath).MultiUserEnabled,
                "RBAC 安全漏洞: 未登录状态绕过关闭了多角色安全策略。");

            AccessGuard.SetActiveUser(authOp);
            Require(!AccessGuard.IsCurrentUserAuthorized(reloadedRbac, UserRole.Engineer) &&
                    !AccessGuard.IsCurrentUserAuthorized(reloadedRbac, UserRole.Admin) &&
                    !secWin.TrySaveWithoutPromptForVerification(),
                "RBAC 安全漏洞: 操作员不应允许保存安全策略或进入设定。");

            AccessGuard.SetActiveUser(authEng);
            Require(AccessGuard.IsCurrentUserAuthorized(reloadedRbac, UserRole.Engineer) &&
                    !AccessGuard.IsCurrentUserAuthorized(reloadedRbac, UserRole.Admin) &&
                    !secWin.TrySaveWithoutPromptForVerification() &&
                    LocalSettingsStore.Load(rbacOptsPath).MultiUserEnabled,
                "RBAC 安全漏洞: 工艺员应允许进入设定，但不得修改安全策略或覆盖出厂默认标定。");

            AccessGuard.SetActiveUser(authAdmin);
            Require(AccessGuard.IsCurrentUserAuthorized(reloadedRbac, UserRole.Admin),
                "RBAC 权限校验: 管理员账号未能通过 Admin 权限验证。");
            secWin.SetMultiUserCheckedForVerification(true);
            Require(secWin.TrySaveWithoutPromptForVerification(),
                "RBAC 权限校验: 管理员账号应允许正常保存安全策略。");
        }
        finally
        {
            AccessGuard.SetActiveUser(null);
            secWin.Close();
        }

        return new
        {
            RoiHandleDragAndUndo = new { OriginalRadius = origR, ResizedRadius = resizedR, RestoredRadius = restored.Roi.Radius },
            Layers = new { HiddenLayers = verifiedHiddenLayers, Persisted = true },
            CadDxfOverlay = new { ConvertedItems = cadGenerated.Count, ShapesOnCanvas = verifiedCadShapes, BundledInAssets = true },
            GdtMmcBonus = new { Verdict = mmcRes.Verdict, Value = mmcRes.Value, DynamicUpperLimit = mmcRes.UpperLimit, EvaluationMethod = mmcRes.EvaluationMethod },
            CrossIntegration = new { OrVerdict = orRun.Summary.Verdict, AndVerdict = andRun.Summary.Verdict, FormulaValue = formulaItem.Value },
            Exports = new { XlsxBytes = new FileInfo(xlsxPath).Length, FilledTemplateBytes = new FileInfo(filledPath).Length, QdasBytes = new FileInfo(dfqPath).Length, StatsXlsxBytes = new FileInfo(statXlsxPath).Length },
            BarcodeAndOptions = new { BarcodeSwitched = switched, Lot = LotNumberBox.Text, Serial = SerialCounterBox.Text, ConfirmBeforeSave = reloadedOpts.ConfirmBeforeSave, EnLabel = enMenuLabel, JaLabel = jaMenuLabel },
            RbacAndAudit = new { Users = reloadedRbac.Users.Count, AuditEntries = auditRows.Count }
        };
    }
}
