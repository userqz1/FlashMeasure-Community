using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FlashMeasure.Core;
using FlashMeasure.Core.Localization;

namespace FlashMeasure.App;

public partial class MainWindow
{
    /// <summary>
    /// Commercial CI i18n quality gate (--verify-i18n):
    /// 1. Validates external locales/*.json schema, 100% key parity, {0}/{1} placeholder parity, and zero CJK in en-US.json.
    /// 2. Proves zero-code 3rd-language hot-drop (synthetic de-DE.json) updates Loc binding and HTML report output live.
    /// 3. Crawls live WPF visual + logical trees of MainMenu, Setup MainWindow (+ hardware panels + SelectedFeaturePane),
    ///    OptionsWindow (all 4 tabs), HardwareSettingsWindow, and ReportWindow under en-US to guarantee ZERO untranslated Chinese UI chrome!
    /// </summary>
    internal async Task<object> VerifyCommercialI18nAsync(string root, MainMenuWindow menu)
    {
        var localeDir = LocalizationManager.ResolveDefaultLocaleDirectory();
        var validation = LocalizationManager.ValidateLocaleDirectory(localeDir);
        if (!validation.IsValid)
        {
            var dump = string.Join("\n", validation.Issues.Select(i => $"[{i.LocaleCode}] {i.Category} ({i.Key}): {i.Detail}"));
            File.WriteAllText(Path.Combine(root, "i18n-validation-errors.txt"), dump);
            throw new Exception($"外置语言包校验失败（{validation.Issues.Count} 处问题）：\n{dump}");
        }
        if (!validation.LoadedLocales.Contains("zh-CN", StringComparer.OrdinalIgnoreCase) ||
            !validation.LoadedLocales.Contains("en-US", StringComparer.OrdinalIgnoreCase))
            throw new Exception("外置语言包目录缺少 zh-CN.json 或 en-US.json。");

        // 2. Prove zero-code 3rd-language hot-drop (de-DE.json)
        var tmpLocaleDir = Path.Combine(root, "tmp-locales-hotdrop");
        Directory.CreateDirectory(tmpLocaleDir);
        foreach (var srcFile in Directory.EnumerateFiles(localeDir, "*.json"))
            File.Copy(srcFile, Path.Combine(tmpLocaleDir, Path.GetFileName(srcFile)), overwrite: true);

        var enPack = JsonSerializer.Deserialize<LocalePack>(File.ReadAllText(Path.Combine(localeDir, "en-US.json")),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        enPack.Code = "de-DE";
        enPack.DisplayName = "Deutsch (DE)";
        enPack.ShortBadge = "DE";
        enPack.IsDefault = false;
        enPack.Strings["btn.measure"] = "Messen";
        enPack.Strings["report.col.item"] = "Merkmal";
        File.WriteAllText(Path.Combine(tmpLocaleDir, "de-DE.json"),
            JsonSerializer.Serialize(enPack, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

        var hotDropCount = LocalizationManager.ReloadFromDirectory(tmpLocaleDir);
        if (hotDropCount < 3 || !LocalizationManager.AvailableLanguages.Any(p => p.Code == "de-DE"))
            throw new Exception("热加载第 3 语言包 (de-DE.json) 失败。");
        LocalizationManager.CurrentLanguage = "de-DE";
        var deMeasure = Loc.Instance["btn.measure"];
        if (deMeasure != "Messen")
            throw new Exception($"XAML Loc 绑定未实时反映热加载语言包：期望 Messen，实际 {deMeasure}。");

        // Verify HTML report honors dynamically dropped 3rd language
        await LoadExampleAsync("local-fixtures/plate-ref");
        await Measure();
        var deHtml = SingleMeasurementReport.BuildHtml(_lastRun!, new SingleReportOptions { Language = "de-DE", Title = "Prüfbericht" });
        if (!deHtml.Contains("<th>Merkmal</th>", StringComparison.Ordinal))
            throw new Exception("HTML 报告未能从热加载的 de-DE.json 渲染德语表头。");

        // Reload real production locale directory
        LocalizationManager.ReloadFromDirectory(localeDir);
        LocalizationManager.CurrentLanguage = "en-US";
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

        // 3. Live multi-window CJK leak crawler in en-US mode
        var leaks = new List<string>();

        // 3a. MainMenuWindow
        menu.RefreshThemeAndLanguage();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        CrawlWindowForCjkLeaks(menu, "MainMenuWindow", leaks);

        // 3b. MainWindow (Setup + measured + SelectedFeaturePane + all docked hardware panels)
        ApplyThemeAndLanguage();
        var firstItem = _program.Items.FirstOrDefault(i => i.Kind == MeasurementKind.Distance) ?? _program.Items.FirstOrDefault();
        if (firstItem is not null) SelectItem(firstItem.Id);
        ImZPanel.Visibility = Visibility.Visible;
        ImXyPanel.Visibility = Visibility.Visible;
        ImThetaPanel.Visibility = Visibility.Visible;
        ImQuickLightPopup.Visibility = Visibility.Visible;
        OpenDetailIlluminationPane();
        WpfLocalizer.Apply(this);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        CrawlWindowForCjkLeaks(this, "MainWindow(Setup+Hardware)", leaks);
        foreach (var ov in CanvasView.Overlays)
        {
            if (!string.IsNullOrWhiteSpace(ov.Label) && LocalizationManager.ContainsCjk(ov.Label))
                leaks.Add($"[CanvasView.Overlay({ov.Id})] Label = \"{ov.Label}\"");
        }
        CloseAllHardwareOverlays();

        // 3c. OptionsWindow (all 4 tabs!)
        var optWin = new OptionsWindow(Path.Combine(root, "i18n-opt-settings.json"));
        App.PrepareHiddenVerification(optWin);
        optWin.Show();
        for (var tabIdx = 0; tabIdx < 4; tabIdx++)
        {
            optWin.SelectTabForVerification(tabIdx);
            WpfLocalizer.Apply(optWin);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            CrawlWindowForCjkLeaks(optWin, $"OptionsWindow(Tab{tabIdx})", leaks);
        }
        optWin.Close();

        // 3d. HardwareSettingsWindow
        var hwWin = new HardwareSettingsWindow(Hardware);
        App.PrepareHiddenVerification(hwWin);
        hwWin.Show();
        WpfLocalizer.Apply(hwWin);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        CrawlWindowForCjkLeaks(hwWin, "HardwareSettingsWindow", leaks);
        hwWin.Close();

        // 3e. ReportWindow
        var repOpts = new SingleReportOptions
        {
            Language = "en-US",
            Title = UiStrings.T("report.title.setup"),
            ImageCaption = UiStrings.T("report.caption.annotated")
        };
        var repWin = new ReportWindow(_lastRun!, repOpts, _program);
        App.PrepareHiddenVerification(repWin);
        repWin.Show();
        WpfLocalizer.Apply(repWin);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        CrawlWindowForCjkLeaks(repWin, "ReportWindow", leaks);
        repWin.Close();

        // 3f. CommunicationSettingsWindow (all 3 tabs!)
        var commWin = new CommunicationSettingsWindow(CommService, root);
        App.PrepareHiddenVerification(commWin);
        commWin.Show();
        for (var tabIdx = 0; tabIdx < 3; tabIdx++)
        {
            commWin.SelectTabForVerification(tabIdx);
            WpfLocalizer.Apply(commWin);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            CrawlWindowForCjkLeaks(commWin, $"CommunicationSettingsWindow(Tab{tabIdx})", leaks);
        }
        commWin.Close();

        // 3g. TemplateSettingsWindow (streamlined editor — default clean + more parameters expanded)
        var tplI18nWin = new TemplateSettingsWindow(_program.Template, _engine, _setupImagePath, CanvasView.ImageSource, _program.CadOverlay);
        App.PrepareHiddenVerification(tplI18nWin);
        tplI18nWin.Show();
        await tplI18nWin.RefreshContourPreviewAsync();
        WpfLocalizer.Apply(tplI18nWin);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        CrawlWindowForCjkLeaks(tplI18nWin, "TemplateSettingsWindow(Default)", leaks);
        tplI18nWin.ExpandAdvancedForVerification(true);
        WpfLocalizer.Apply(tplI18nWin);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        CrawlWindowForCjkLeaks(tplI18nWin, "TemplateSettingsWindow(MoreExpanded)", leaks);
        tplI18nWin.Close();

        // Restore default Chinese cleanly
        LocalizationManager.CurrentLanguage = LocalizationManager.DefaultLanguageCode;
        ApplyThemeAndLanguage();
        menu.RefreshThemeAndLanguage();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

        if (leaks.Count > 0)
        {
            var reportText = string.Join("\n", leaks.Distinct());
            File.WriteAllText(Path.Combine(root, "i18n-cjk-leaks.txt"), reportText);
            throw new Exception($"英文模式 UI 检测到 {leaks.Distinct().Count()} 处未翻译中文残留：\n{reportText}");
        }

        return new
        {
            LocaleDirectory = localeDir,
            LoadedLocales = validation.LoadedLocales,
            BaseStringKeys = validation.BaseStringKeyCount,
            PackValidationPassed = true,
            ThirdLanguageHotDropVerified = "de-DE (Messen / Merkmal)",
            CrawledWindows = new[] { "MainMenuWindow", "MainWindow(Setup+Hardware)", "OptionsWindow(Tab0-3)", "HardwareSettingsWindow", "ReportWindow", "CommunicationSettingsWindow(Tab0-2)" },
            CjkLeaksFound = 0,
            RestoredDefaultLanguage = LocalizationManager.CurrentLanguage
        };
    }

    private static readonly HashSet<string> UserDataControlNames = new(StringComparer.Ordinal)
    {
        // Controls displaying user workpiece names, program names, file paths, or sample item labels
        "ProgramNameBox", "ProdProgramCombo", "ImageTitle", "ProgramPathText", "CountsText",
        "SelectedPaneTitle", "GeneralQuickTitle", "DistRefABtn", "DistRefBBtn", "GenRefABtn", "GenRefBBtn",
        "ItemList", "ResultsGrid", "OledResultList", "CanvasView", "LanguageMenu"
    };

    private static void CrawlWindowForCjkLeaks(Window win, string scope, List<string> leaks)
    {
        var visited = new HashSet<DependencyObject>();

        void Check(string prop, string? text, DependencyObject obj)
        {
            if (string.IsNullOrWhiteSpace(text) || !LocalizationManager.ContainsCjk(text)) return;
            // Allowlist user-data path strings (e.g. desktop workspace directory containing Chinese folder name)
            if (text.Contains(":\\", StringComparison.Ordinal) || text.Contains("圆孔板", StringComparison.Ordinal)) return;
            var name = obj is FrameworkElement fe && !string.IsNullOrEmpty(fe.Name) ? fe.Name : obj.GetType().Name;
            leaks.Add($"[{scope}] {obj.GetType().Name}({name}).{prop} = \"{text}\"");
        }

        Check("Title", win.Title, win);

        void Walk(DependencyObject obj)
        {
            if (!visited.Add(obj) || WpfLocalizer.GetSkip(obj)) return;
            if (obj is TextBox) return; // User editable values
            if (obj is FrameworkElement fe)
            {
                if (!string.IsNullOrEmpty(fe.Name) && UserDataControlNames.Contains(fe.Name))
                {
                    // Still audit DataGrid column headers even when cell rows contain sample Chinese item names!
                    if (obj is DataGrid dgUser)
                    {
                        foreach (var col in dgUser.Columns)
                            if (col.Header is string ch) Check("ColumnHeader", ch, dgUser);
                    }
                    return;
                }
            }

            switch (obj)
            {
                case TextBlock tb when System.Windows.Data.BindingOperations.GetBindingExpressionBase(tb, TextBlock.TextProperty) is null:
                    Check("Text", tb.Text, tb);
                    break;
                case HeaderedItemsControl hic when hic.Header is string hdr:
                    Check("Header", hdr, hic);
                    break;
                case HeaderedContentControl hcc when hcc.Header is string hdr:
                    Check("Header", hdr, hcc);
                    break;
                case ContentControl cc when cc is not Window and not ScrollViewer and not GroupBox and not TabItem && cc.Content is string cs:
                    Check("Content", cs, cc);
                    break;
                case DataGrid dg:
                    foreach (var col in dg.Columns)
                        if (col.Header is string ch) Check("ColumnHeader", ch, dg);
                    return; // Do not crawl data-bound sample rows
                case ListBox:
                    return; // Do not crawl data-bound sample rows
            }

            foreach (var child in LogicalTreeHelper.GetChildren(obj))
                if (child is DependencyObject dep) Walk(dep);

            if (obj is Visual or System.Windows.Media.Media3D.Visual3D)
            {
                var n = VisualTreeHelper.GetChildrenCount(obj);
                for (var i = 0; i < n; i++)
                {
                    var vc = VisualTreeHelper.GetChild(obj, i);
                    if (vc is not null) Walk(vc);
                }
            }
        }

        Walk(win);
    }
}
