using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using FlashMeasure.Core;
using FlashMeasure.App.Controls;

namespace FlashMeasure.App;

public partial class MainWindow
{
    async Task<(ImageInfo Info, BitmapImage Bitmap)> DecodeImage(string path)
    {
        var info = await _engine.ReadImageAsync(path);
        var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.UriSource = new Uri(Path.GetFullPath(path)); bitmap.EndInit(); bitmap.Freeze();
        return (info, bitmap);
    }

    Task LoadImage(string path) => LoadImage(path, feedSimulator: true);

    async Task LoadImage(string path, bool feedSimulator)
    {
        EnsureAcquisitionAllowed();
        if (_livePreviewActive) await StopLivePreviewAsync(restorePreviousStatic: false);
        var decoded = await DecodeImage(path);
        CommitImage(path, decoded.Info, decoded.Bitmap, feedSimulator);
    }

    void CommitImage(string path, ImageInfo info, BitmapImage bitmap, bool feedSimulator = true)
    {
        _imagePath = path; if (_production) _inspectionImagePath = path; else _setupImagePath = path; _awaitingNext = false;
        _lastImageFromLiveCamera = false; _lastCameraCapturedPath = "";
        if (_singleMode) _program.ReferenceImagePath = path;
        CanvasView.ImageSource = bitmap; EmptyHint.Visibility = Visibility.Collapsed;
        SetStageViewMode(StageViewMode.Photo, syncInspector: false);
        CanvasView.SmartSnapEnabled = !_production && !IsManualMeasureOn;
        if (!_production && !_diagnostic && File.Exists(path)) _ = RefreshSmartEdgesAsync(path);
        if (feedSimulator) FeedSimulatorFromBitmap(bitmap, Path.GetFileName(path));
        ImageTitle.Text = Path.GetFileName(path); ImageSizeText.Text = $"{info.Width} × {info.Height} px";
        _lastRun = null; ResultsGrid.ItemsSource = null; OledResultList.ItemsSource = null;
        VerdictText.Text = "待测量"; VerdictText.Foreground = Hex("#38BDF8");
        RunInfoText.Text = "按 F5 执行测量"; RefreshCadOverlay(); RefreshTemplateInfoPanel(); RefreshOverlays();
        DrawHint.Text = _production ? "连续测量 · 按 F5 或点击「执行测量」" : _singleMode ? "单品测量 · 选择右侧工具直接在图上测量" : "测量设定 · 可添加要素或试测";
        Status((_production ? "待测图像已选择，请执行测量：" : _singleMode ? "工件图像已载入：" : "参考图像已选择：") + Path.GetFileName(path));
        UpdateControls(); UpdateProductionStandby();
        if (!UiStrings.IsDefaultLanguage) WpfLocalizer.Apply(this);
    }

    async void Image_Click(object sender, RoutedEventArgs e) => await ChooseImage();

    // 1-to-1 instrument Bottom-Right 3 Common Buttons:
    // Setup:      [新建]     [注册图样] [保存设定]
    // Continuous: [取消保存] [打印]     [保存]
    // Single:    [新建]     [打印]     [保存]
    void NextImage_Click(object sender, RoutedEventArgs e)
    {
        if (_production)
        {
            if (_integrationPlan is { Mode: "step-by-step-images" } && _multiFaceIndex > 0 && _lastSavedRecordPaths.Count == 0)
                ResetMultiFaceSequence();
            else
                CancelLastSave();
        }
        else New_Click(sender, e);
    }

    internal void ResetMultiFaceSequence()
    {
        if (_busy || !_production) return;
        _multiFaceSteps.Clear();
        _multiFaceIndex = 0;
        ClearInput("已放弃当前逐面序列 · 请放置第 1 面工件后点击「执行测量」或按 F5");
    }

    async void EmptyPrimary_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_production)
        {
            if (!_productionProgramReady) await ChooseProgram();
            else await Guard(StartLivePreviewAsync);
            return;
        }
        if (!_setupProgramReady) New_Click(sender, e);
        else await ChooseImage();
    }

    async void EmptySecondary_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production) return;
        if (!_setupProgramReady) await ChooseProgram();
        else Demo_Click(sender, e);
    }

    async void EmptyDxf_Click(object sender, RoutedEventArgs e) => await OpenCadImportAsync(forceDefaultTrainTemplate: false);

    async Task ChooseImage()
    {
        if (_busy) return; if (_production && !_productionProgramReady) { Status("请先选择测量设定程序，再选择待测图像。"); return; }
        var dialog = new OpenFileDialog { Title = _production ? "选择本次待测图像" : "选择设定参考图像", Filter = "图像文件|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff|所有文件|*.*" };
        if (_imagePath.Length > 0) dialog.InitialDirectory = Path.GetDirectoryName(_imagePath);
        if (dialog.ShowDialog(this) == true) await Guard(() => LoadImage(dialog.FileName));
    }

    void BottomMid_Click(object sender, RoutedEventArgs e)
    {
        if (_production || _singleMode) SingleReport_Click(sender, e);
        else TemplateSettings_Click(sender, e);
    }

    void BottomRight_Click(object sender, RoutedEventArgs e)
    {
        if (_production) SingleReport_Click(sender, e);
        else if (_singleMode) Export_Click(sender, e);
        else Save_Click(sender, e);
    }

    // instrument layout spec: Cancel Save deletes only the immediately preceding continuous measurement files
    internal void CancelLastSave()
    {
        if (_busy || !_production || (_lastSavedRecordPaths.Count == 0 && string.IsNullOrEmpty(_lastAppendedCustomCsvPath))) return;
        var deleted = 0;
        foreach (var file in _lastSavedRecordPaths)
        {
            try { if (File.Exists(file)) { File.Delete(file); deleted++; } }
            catch (IOException) { }
        }
        _lastSavedRecordPaths.Clear();
        if (!string.IsNullOrEmpty(_lastAppendedCustomCsvPath) && _lastAppendedCustomCsvPrevLength >= 0)
        {
            try
            {
                if (File.Exists(_lastAppendedCustomCsvPath))
                {
                    if (_lastAppendedCustomCsvPrevLength == 0)
                    {
                        File.Delete(_lastAppendedCustomCsvPath);
                    }
                    else
                    {
                        using var fs = new FileStream(_lastAppendedCustomCsvPath, FileMode.Open, FileAccess.Write, FileShare.Read);
                        if (fs.Length > _lastAppendedCustomCsvPrevLength)
                        {
                            fs.SetLength(_lastAppendedCustomCsvPrevLength);
                            fs.Flush(flushToDisk: true);
                        }
                    }
                    deleted++;
                }
            }
            catch (IOException) { }
        }
        _lastAppendedCustomCsvPath = null;
        _lastAppendedCustomCsvPrevLength = -1;

        if (_lastCycleWasOk && _okCount > 0) _okCount--;
        else if (!_lastCycleWasOk && _ngCount > 0) _ngCount--;
        if (_commCycleSequence > 0) _commCycleSequence--;
        CountsText.Text = $"合格 {_okCount}  其他 {_ngCount}";
        if (!string.IsNullOrEmpty(_lastSerialBeforeIncrement)) SerialCounterBox.Text = _lastSerialBeforeIncrement;
        if (!_diagnostic)
        {
            try
            {
                SessionRecoveryStore.SaveCheckpoint(_dataDir, new SessionCheckpoint
                {
                    SessionId = _program.Id,
                    ProductionMode = true,
                    ProgramPath = _program.FilePath,
                    ProgramName = _program.Name,
                    LotNumber = LotNumberBox.Text.Trim(),
                    SerialNumber = SerialCounterBox.Text.Trim(),
                    OperatorName = OperatorBox.Text.Trim(),
                    OkCount = _okCount,
                    NgCount = _ngCount
                });
            }
            catch { }
        }
        RecordPathText.Text = $"已取消保存上次测量结果（撤销 {deleted} 项输出）";
        Status("已取消保存上次测量记录。");
        PublishCommSnapshot(0, markDone: false);
        UpdateControls();
    }

    void EnlargedResult_Changed(object sender, RoutedEventArgs e) => UpdateViewportLayout();
    void ShowResultsTableToggle_Changed(object sender, RoutedEventArgs e) => UpdateViewportLayout();

    void UpdateViewportLayout()
    {
        if (BottomResultsRow is null || BottomResultsBorder is null) return;
        // 1-to-1 instrument layout spec, 6-2, 8-2: Full-height black optical viewport by default; bottom table opens only on demand!
        var showTable = ShowResultsTableToggle?.IsChecked == true || (_production && EnlargedResultBox?.IsChecked == false);
        BottomResultsRow.Height = showTable ? new GridLength(180) : new GridLength(0);
        BottomResultsBorder.Visibility = showTable ? Visibility.Visible : Visibility.Collapsed;
    }

    void UpdateProductionStandby()
    {
        if (ProductionStandbyPanel is null) return;
        ProductionStandbyPanel.Visibility = (!_production || _lastRun != null) ? Visibility.Collapsed : Visibility.Visible;
        if (!_productionProgramReady)
        {
            ProductionStandbyTitle.Text = UiStrings.L("① 请选择测量设定数据", "1. Select Measurement Program");
            ProductionStandbyHint.Text = UiStrings.L("从上方下拉框或点击「打开」按钮载入测量程序", "Select a program from the dropdown above or click Open");
        }
        else if (_integrationPlan is { Mode: "step-by-step-images" } mfPlan)
        {
            var enabled = mfPlan.Entries.Where(e => e.Enabled).ToList();
            var cur = _multiFaceIndex < enabled.Count ? enabled[_multiFaceIndex] : enabled.LastOrDefault();
            var faceName = cur is null ? "—" : (UiStrings.IsDefaultLanguage ? cur.Name : FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(cur.Name));
            ProductionStandbyTitle.Text = UiStrings.IsDefaultLanguage
                ? $"逐面整合 · 第 {_multiFaceIndex + 1}/{enabled.Count} 面"
                : UiStrings.IsEnglish
                    ? $"Multi-Face · Face {_multiFaceIndex + 1}/{enabled.Count}"
                    : $"面別統合 · 第 {_multiFaceIndex + 1}/{enabled.Count} 面";
            ProductionStandbyHint.Text = UiStrings.IsDefaultLanguage
                ? $"当前面：{faceName}\n请放置工件后点击下方「执行测量」或按 F5"
                : UiStrings.IsEnglish
                    ? $"Current Face: {faceName}\nPlace workpiece and click Measure or press F5"
                    : $"現在の面：{faceName}\nワークを配置して下の「測定実行」または F5 を押してください";
        }
        else
        {
            var progName = UiStrings.IsDefaultLanguage ? _program.Name : FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(_program.Name);
            ProductionStandbyTitle.Text = UiStrings.L("连续测量就绪", "Ready for Continuous Inspection");
            ProductionStandbyHint.Text = UiStrings.IsDefaultLanguage
                ? $"{progName}（{_program.Items.Count} 项）\n放置工件后点击下方「执行测量」或按 F5"
                : UiStrings.IsEnglish
                    ? $"{progName} ({_program.Items.Count} items)\nPlace workpiece and click Measure or press F5"
                    : $"{progName}（{_program.Items.Count} 項目）\nワークを配置して下の「測定実行」または F5 を押してください";
        }
    }

    void UpdateControls()
    {
        RunButton.IsEnabled = !_busy && (!_production || _productionProgramReady);
        RunButton.Content = _production && _awaitingNext ? UiStrings.T("btn.next") : UiStrings.T("btn.measure");
        NewProgramButton.Visibility = _production ? Visibility.Collapsed : Visibility.Visible;
        OpenProgramButton.Visibility = _singleMode ? Visibility.Collapsed : Visibility.Visible;
        SaveProgramButton.Visibility = (_singleMode || _production) ? Visibility.Collapsed : Visibility.Visible;
        ImportImageButton.Visibility = _production ? Visibility.Collapsed : Visibility.Visible;
        if (TopFileImportSep is not null) TopFileImportSep.Visibility = _production ? Visibility.Collapsed : Visibility.Visible;
        if (MenuNewProgram is not null) MenuNewProgram.IsEnabled = !_busy && !_production;
        if (MenuImportImage is not null) MenuImportImage.IsEnabled = !_busy && (_production ? _productionProgramReady && !_awaitingNext : _setupProgramReady);
        if (MenuLoadDemo is not null) MenuLoadDemo.IsEnabled = !_busy && !_production;
        if (MenuOverwriteSave is not null) MenuOverwriteSave.IsEnabled = !_busy && !_production && !_singleMode && _setupProgramReady;
        if (MenuSaveAsProg is not null) MenuSaveAsProg.IsEnabled = !_busy && !_production && !_singleMode && _setupProgramReady;
        if (MenuTemplateSettings is not null) MenuTemplateSettings.IsEnabled = !_busy && !_production && !_singleMode && _setupProgramReady;
        if (MenuRunPatternSearch is not null) MenuRunPatternSearch.IsEnabled = !_busy && !_production && !_singleMode && _setupProgramReady;
        if (MenuVerifyTemplateImage is not null) MenuVerifyTemplateImage.IsEnabled = !_busy && !_production && !_singleMode && _setupProgramReady;
        if (MenuOpenProgram is not null) MenuOpenProgram.IsEnabled = !_busy && !_singleMode;
        if (MenuOpenQrProgram is not null) MenuOpenQrProgram.IsEnabled = !_busy && !_singleMode;
        if (MenuModelRecognition is not null) MenuModelRecognition.IsEnabled = !_busy && !_production && !_singleMode;
        var setupEditAllowed = !_busy && !_production && _setupProgramReady;
        if (MenuDatumSettings is not null) MenuDatumSettings.IsEnabled = setupEditAllowed;
        if (MenuBatchTolerance is not null) MenuBatchTolerance.IsEnabled = setupEditAllowed && _program.Items.Count > 0;
        if (MenuToleranceTable is not null) MenuToleranceTable.IsEnabled = !_busy && !_production;
        if (MenuOverviewEdit is not null) MenuOverviewEdit.IsEnabled = setupEditAllowed && _program.Items.Count > 0;
        if (MenuCalibration is not null) MenuCalibration.IsEnabled = setupEditAllowed;
        if (MenuCadImport is not null) MenuCadImport.IsEnabled = setupEditAllowed;
        if (MenuLibrary is not null) MenuLibrary.IsEnabled = setupEditAllowed;
        if (MenuFormula is not null) MenuFormula.IsEnabled = setupEditAllowed;
        if (MenuLayerManager is not null) MenuLayerManager.IsEnabled = setupEditAllowed;
        if (MenuEditRoot is not null) MenuEditRoot.IsEnabled = !_busy && !_production;
        if (MenuAnnotationsRoot is not null) MenuAnnotationsRoot.IsEnabled = setupEditAllowed;
        if (MenuHwConfig is not null) MenuHwConfig.IsEnabled = !_busy && !_production;
        if (MenuCommConfig is not null) MenuCommConfig.IsEnabled = !_busy && !_production;
        LoadDemoButton.Visibility = _production ? Visibility.Collapsed : Visibility.Visible;
        LoadDemoButton.ToolTip = _singleMode ? "载入样例图" : UiStrings.T("tb.sample");
        SingleReportButton.Visibility = _singleMode ? Visibility.Visible : Visibility.Collapsed;
        NewProgramButton.ToolTip = _singleMode ? "新建单品测量 (Ctrl+N)" : UiStrings.T("tb.new") + " (Ctrl+N)";
        NewProgramButton.IsEnabled = !_busy && !_production;
        SaveProgramButton.IsEnabled = !_busy && !_production && _setupProgramReady;
        UndoButton.IsEnabled = !_busy && !_production && _undoStack.Count > 0;
        RedoButton.IsEnabled = !_busy && !_production && _redoStack.Count > 0;
        OpenProgramButton.IsEnabled = !_busy;
        OpenProgramButton.ToolTip = _production ? UiStrings.T("tb.select_prog") : UiStrings.T("tb.open") + " (Ctrl+O)";
        if (TopReportButton is not null) TopReportButton.IsEnabled = !_busy && _lastRun is { Items.Count: > 0 };
        if (BottomPolarButton is not null) BottomPolarButton.IsEnabled = !_busy && _lastRun is { Items.Count: > 0 };
        SelectProgramButton.IsEnabled = !_busy;
        SelectProgramButton.Visibility = _singleMode ? Visibility.Collapsed : Visibility.Visible;
        if (ProdProgramCombo is not null) ProdProgramCombo.IsEnabled = !_busy;
        if (ProdFolderBtn is not null) ProdFolderBtn.IsEnabled = !_busy;
        if (ProdAutoSearchBtn is not null) ProdAutoSearchBtn.IsEnabled = !_busy;
        if (ProdMoreMenuBtn is not null) ProdMoreMenuBtn.IsEnabled = !_busy;
        ImportImageButton.IsEnabled = !_busy && (_production ? _productionProgramReady && !_awaitingNext : _setupProgramReady);
        UpdateEmptyCanvasCta();
        var canAbortMultiFace = _production && _integrationPlan is { Mode: "step-by-step-images" } && _multiFaceIndex > 0 && _lastSavedRecordPaths.Count == 0;
        NextImageButton.Content = _production
            ? (canAbortMultiFace ? UiStrings.L("重测第1面", "Restart Face 1") : UiStrings.T("btn.cancel_save"))
            : UiStrings.T("tb.new");
        NextImageButton.IsEnabled = !_busy && (_production ? (canAbortMultiFace || _lastSavedRecordPaths.Count > 0 || !string.IsNullOrEmpty(_lastAppendedCustomCsvPath)) : true);
        BottomMidButton.Content = (_production || _singleMode) ? UiStrings.T("btn.print") : UiStrings.T("btn.reg_tpl");
        BottomMidButton.IsEnabled = !_busy && ((_production || _singleMode) ? _lastRun is { Items.Count: > 0 } : _setupProgramReady);
        BottomRightButton.Content = _production ? UiStrings.T("btn.single_report") : _singleMode ? UiStrings.T("btn.save_result") : UiStrings.T("btn.save_prog");
        BottomRightButton.IsEnabled = !_busy && ((_production || _singleMode) ? _lastRun is { Items.Count: > 0 } : _setupProgramReady);
        DatumStripButton.IsEnabled = !_busy && !_production && _setupProgramReady;
        CalibrationButton.IsEnabled = !_busy && !_production && _setupProgramReady;
        BatchToleranceButton.IsEnabled = OverviewEditButton.IsEnabled = !_busy && !_production && _setupProgramReady && _program.Items.Count > 0;
        DuplicateButton.IsEnabled = !_busy && !_production && Selected != null;
        if (ToolbarDeleteButton != null) ToolbarDeleteButton.IsEnabled = !_busy && !_production && Selected != null;
        var toolsEnabled = !_busy && !_production && _setupProgramReady;
        DrawingTools.IsEnabled = toolsEnabled;
        if (AuxToolsPanel is not null) AuxToolsPanel.IsEnabled = toolsEnabled;
        if (AppToolsPanel is not null) AppToolsPanel.IsEnabled = toolsEnabled;
        if (GdtToolsPanel is not null) GdtToolsPanel.IsEnabled = toolsEnabled;
        if (FeatureToolsPanel is not null) FeatureToolsPanel.IsEnabled = toolsEnabled;
        LayerButton.IsEnabled = CadButton.IsEnabled = !_busy && !_production && _setupProgramReady;
        CanvasView.AllowHandleEditing = !_busy && !_production && _setupProgramReady && _imagePath.Length > 0 &&
            (_singleMode || _program.ReferenceImagePath.Length == 0 || Path.GetFullPath(_imagePath).Equals(Path.GetFullPath(_program.ReferenceImagePath), StringComparison.OrdinalIgnoreCase));
        SampleRotatedMenuItem.IsEnabled = SampleSceneMenuItem.IsEnabled = _sampleName is not ("local-fixtures/leads-profile" or "local-fixtures/leads-pitch");
        SampleImageMenu.IsEnabled = !_busy && (!_production || _productionProgramReady && !_awaitingNext);
        SampleImageMenu.Visibility = (!_production && !_singleMode && _sampleLoaded) ? Visibility.Visible : Visibility.Collapsed;
        if (ReturnRefImageButton is not null)
        {
            var showReturnRef = !_production && !_singleMode && _setupProgramReady &&
                !string.IsNullOrWhiteSpace(_program.ReferenceImagePath) && File.Exists(_program.ReferenceImagePath) &&
                !IsOnSetupReferenceImage();
            ReturnRefImageButton.Visibility = showReturnRef ? Visibility.Visible : Visibility.Collapsed;
            ReturnRefImageButton.IsEnabled = !_busy && showReturnRef;
        }
        CanvasView.SmartSnapEnabled = !_production && !IsManualMeasureOn;
    }

    void UpdateEmptyCanvasCta()
    {
        if (EmptyTitleText is null || EmptySubText is null || EmptyImportBtn is null || EmptySampleBtn is null) return;
        if (_production)
        {
            EmptySampleBtn.Visibility = Visibility.Collapsed;
            if (EmptyDxfBtn is not null) EmptyDxfBtn.Visibility = Visibility.Collapsed;
            if (!_productionProgramReady)
            {
                EmptyTitleText.Text = "① 请选择测量设定数据";
                EmptySubText.Text = "从右侧下拉框或程序库选择 .fmprog / .fmrec / .fmint";
                EmptyImportBtn.Content = "选择测量程序…";
                EmptyImportBtn.IsEnabled = !_busy;
            }
            else
            {
                EmptyTitleText.Text = "等待相机实时画面";
                EmptySubText.Text = "当前程序：" + _program.Name;
                EmptyImportBtn.Content = "启动实时预览";
                EmptyImportBtn.IsEnabled = !_busy && !_awaitingNext;
            }
            return;
        }
        if (!_setupProgramReady)
        {
            EmptyTitleText.Text = "请新建或打开测量设定程序";
            EmptySubText.Text = "先新建空白测量程序，或打开已有程序继续编辑";
            EmptyImportBtn.Content = "新建测量程序";
            EmptyImportBtn.IsEnabled = !_busy;
            EmptySampleBtn.Content = "打开已有程序…";
            EmptySampleBtn.Visibility = Visibility.Visible;
            EmptySampleBtn.IsEnabled = !_busy;
            if (EmptyDxfBtn is not null) EmptyDxfBtn.Visibility = Visibility.Collapsed;
            return;
        }
        EmptyTitleText.Text = "尚无工件图像";
        EmptySubText.Text = _singleMode ? "请先导入工件图像，或载入样例图开始单品测量" : "请先导入参考图像、载入样例图，或直接导入 DXF 离线编程";
        EmptyImportBtn.Content = "导入工件图像…";
        EmptyImportBtn.IsEnabled = !_busy;
        EmptySampleBtn.Content = "载入样例图…";
        EmptySampleBtn.Visibility = Visibility.Visible;
        EmptySampleBtn.IsEnabled = !_busy;
        if (EmptyDxfBtn is not null)
        {
            EmptyDxfBtn.Visibility = _singleMode ? Visibility.Collapsed : Visibility.Visible;
            EmptyDxfBtn.IsEnabled = !_busy;
        }
    }

    void ClearInput(string message)
    {
        _imagePath = ""; _inspectionImagePath = ""; _awaitingNext = false; _templateSelected = false; CanvasView.ImageSource = null; CanvasView.Overlays = [];
        _lastImageFromLiveCamera = false; _lastCameraCapturedPath = "";
        _multiFaceSteps.Clear(); _multiFaceIndex = 0;
        EmptyHint.Visibility = Visibility.Visible;
        ImageTitle.Text = _production ? "相机实时画面" : "设定参考图像 · 尚未选择";
        ImageSizeText.Text = "—";
        _lastRun = null; _lastIntegrationRun = null; _selectedViewIndex = 0;
        if (ViewModeBar != null) ViewModeBar.Visibility = Visibility.Collapsed;
        ResultsGrid.ItemsSource = null; OledResultList.ItemsSource = null;
        VerdictText.Text = "待测量"; VerdictText.Foreground = Hex("#38BDF8");
        RunInfoText.Text = "就绪"; RecordPathText.Text = "尚未执行本次测量";
        DrawHint.Text = message; Status(message);
        RefreshTemplateInfoPanel();
        UpdateControls(); UpdateProductionStandby();
    }

    void SetMode(bool production)
    {
        if (!production) StopHotFolderWatch();
        _production = production; ClearActiveTool(); UpdateQuickBars();
        DeleteButton.IsEnabled = !production; CalibrationButton.IsEnabled = !production; ProgramNameBox.IsReadOnly = production;
        if (TemplateGroupPanel is not null) TemplateGroupPanel.Visibility = _singleMode ? Visibility.Collapsed : Visibility.Visible;
        // 1-to-1 instrument layout spec: Single Measurement has NO "测量设定数据" program header box!
        if (ProgramMetaBox is not null) ProgramMetaBox.Visibility = _singleMode ? Visibility.Collapsed : Visibility.Visible;
        if (SetupProgramRow is not null) SetupProgramRow.Visibility = production ? Visibility.Collapsed : Visibility.Visible;
        if (ProdProgramRow is not null) ProdProgramRow.Visibility = production ? Visibility.Visible : Visibility.Collapsed;
        if (ProgramStatusRow is not null) ProgramStatusRow.Visibility = production ? Visibility.Collapsed : Visibility.Visible;
        if (CountsText is not null) CountsText.Visibility = production ? Visibility.Visible : Visibility.Collapsed;
        if (CountsSep is not null) CountsSep.Visibility = production ? Visibility.Visible : Visibility.Collapsed;

        var (modeBg, modeBorder) = AppTheme.ModeBannerBrushes(production, _singleMode);
        PanelHeaderBorder.Background = modeBg;
        PanelHeaderBorder.BorderBrush = modeBorder;
        PanelTitle.Text = _singleMode ? UiStrings.T("mode.single") : production ? UiStrings.T("mode.continuous") : UiStrings.T("mode.setup");

        SetupAreaHost.Visibility = production ? Visibility.Collapsed : Visibility.Visible;
        ProductionAreaHost.Visibility = production ? Visibility.Visible : Visibility.Collapsed;

        EditorPanel.Visibility = Selected != null && !production ? Visibility.Visible : Visibility.Collapsed;
        DrawingTools.Visibility = production ? Visibility.Collapsed : Visibility.Visible;
        DrawHint.Text = _singleMode ? "单品测量 · 选择右侧工具在图上直接测量" : production ? "连续测量 · 放置工件后点击「执行测量」" : "测量设定 · 参考图像仅用于设定和试测";
        if (production) PopulateProdProgramCombo();
        RefreshStageViewUi();
        UpdateViewportLayout(); UpdateControls(); UpdateProductionStandby();
    }

    void PrepareProduction()
    {
        StopHotFolderWatch();
        StopLivePreviewImmediate();
        _integrationPlan = null; _recognitionPlan = null; _recognitionModelCache.Clear(); _program = new MeasurementProgram { Name = "请选择测量设定程序" }; _dirty = false; _sampleLoaded = false; _productionProgramReady = false; _setupImagePath = "";
        _okCount = _ngCount = 0; _lastSavedRecordPaths.Clear();
        CountsText.Text = "合格 0  其他 0"; SerialCounterBox.Text = "0001";
        SetMode(true); ClearInput("① 请选择测量设定数据"); RefreshProgram();
    }

    async void Setup_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_production || !_diagnostic && !AccessGuard.EnsureSettingsAccess(this)) return;
        if (_livePreviewActive) await StopLivePreviewAsync(restorePreviousStatic: false);
        _setupProgramReady = _program.FilePath.Length > 0; _lastSavedRecordPaths.Clear();
        SetMode(false); _productionProgramReady = false; ClearInput("测量设定 · 请选择参考图像");
        if (File.Exists(_program.ReferenceImagePath)) await Guard(() => LoadImage(_program.ReferenceImagePath));
    }

    async void Production_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || _singleMode || !CanDiscard()) return;
        PrepareProduction(); await ChooseProgram();
    }

    async void Run_Click(object sender, RoutedEventArgs e) => await Guard(RunCycle);

    async Task RunCycle()
    {
        if (_production && _awaitingNext) { await NextCycleAsync(resumeLivePreview: true); return; }
        await Measure();
    }

    /// <summary>Synchronous cycle reset without launching fire-and-forget live preview (safe for batch/hot-folder/comm/capture callers).</summary>
    void NextCycle()
    {
        StopLivePreviewImmediate();
        ClearInput("放置下一工件后点击「执行测量」或按 F5");
    }

    internal async Task NextCycleAsync(bool resumeLivePreview = true)
    {
        ClearInput("放置下一工件后点击「执行测量」或按 F5");
        if (resumeLivePreview && _production && _productionProgramReady && !_diagnostic)
            await ResumeLivePreviewForContinuousAsync();
    }

    private async Task ResumeLivePreviewForContinuousAsync()
    {
        try
        {
            await StartLivePreviewAsync();
            SyncPositioningGuideOverlay();
        }
        catch (Exception ex)
        {
            Status("实时预览启动失败：" + ex.Message);
        }
    }

    void EnsureAcquisitionAllowed()
    {
        if (_production && !_productionProgramReady) throw new InvalidOperationException("请先选择测量设定程序，再取得待测图像。");
        if (!_production && !_setupProgramReady) throw new InvalidOperationException("请先新建或打开测量设定程序。");
        if (_production && _awaitingNext) throw new InvalidOperationException("请先确认结果并点击下一步，再取得新工件图像。");
    }

    void Home_Click(object sender, RoutedEventArgs e) { if (!_busy) Close(); }
    void History_Click(object sender, RoutedEventArgs e) => new RecordsWindow(Path.Combine(_dataDir, _singleMode ? "single-results" : "records")) { Owner = this }.ShowDialog();

    static string IncrementSerial(string current)
    {
        var trimmed = (current ?? "").Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0)
            return (n + 1).ToString("D" + Math.Max(4, trimmed.Length), CultureInfo.InvariantCulture);
        return trimmed;
    }

    Task Measure() => Measure(suppressInteractivePrompts: false);

    async Task Measure(bool suppressInteractivePrompts)
    {
        if (_production && !_productionProgramReady) throw new InvalidOperationException("请先选择测量设定程序。");
        if (_production && !_diagnostic)
        {
            var disk = SessionRecoveryStore.CheckDiskSpace(_dataDir);
            if (!disk.HasEnoughSpace)
                throw new IOException(disk.Message + "，已中止本轮测量以防止数据写入损坏。请清理磁盘后重试。");
        }
        if (_production && _inspectionImagePath.Length == 0 && !_diagnostic)
        {
            FlashMeasure.Core.Hardware.IlluminationRecipe? stepRecipe = null;
            if (_integrationPlan is { Mode: "step-by-step-images" } stepPlan)
            {
                var enabledEntries = stepPlan.Entries.Where(e => e.Enabled).ToList();
                var faceIdx = _multiFaceIndex < enabledEntries.Count ? _multiFaceIndex : 0;
                if (faceIdx < enabledEntries.Count)
                {
                    try
                    {
                        var faceProg = ProgramStorage.Load(enabledEntries[faceIdx].ProgramPath);
                        stepRecipe = faceProg.Illumination;
                        if (!string.IsNullOrWhiteSpace(faceProg.ReferenceImagePath) && File.Exists(faceProg.ReferenceImagePath))
                            FeedSimulatorFromFile(faceProg.ReferenceImagePath);
                    }
                    catch { }
                }
            }
            await CaptureCameraFrameForContinuousMeasureAsync(stepRecipe);
        }
        else if (!_production && _setupImagePath.Length == 0 && _livePreviewActive && !_diagnostic)
        {
            await CaptureCameraFrameToWorkspaceAsync();
        }
        else if (_livePreviewActive)
        {
            await StopLivePreviewAsync(restorePreviousStatic: false);
        }
        var measurementImage = _production ? _inspectionImagePath : _setupImagePath;
        if (measurementImage.Length == 0) throw new InvalidOperationException(_production ? "尚未获取本次待测图像。" : "请先选择设定参考图像。");
        if (_program.Items.Count == 0 && !_program.Template.Enabled) throw new InvalidOperationException("请先在设置模式添加测量项目或注册定位图样。");
        Status("正在定位工件并执行测量…"); VerdictText.Text = "测量中"; VerdictText.Foreground = Hex("#38BDF8");
        if (_recognitionPlan is { } recPlan)
        {
            _lastIntegrationRun = null;
            _lastRun = await _engine.RunRecognitionAsync(recPlan, measurementImage);
        }
        else if (_integrationPlan is { Mode: "step-by-step-images" } mfPlan)
        {
            var enabled = mfPlan.Entries.Where(e => e.Enabled).ToList();
            if (_multiFaceIndex >= enabled.Count) { _multiFaceSteps.Clear(); _multiFaceIndex = 0; }
            var currentEntry = enabled[_multiFaceIndex];
            var stepResult = await IntegrationExecutor.RunSingleStepAsync(_engine, currentEntry, _multiFaceIndex + 1, measurementImage);
            _multiFaceSteps.Add(stepResult);
            _multiFaceIndex++;

            if (_multiFaceIndex < enabled.Count)
            {
                // Intermediate face complete: display without incrementing OK/NG counters or signaling PLC Done
                _lastIntegrationRun = null;
                _lastRun = stepResult.Result;
                _inspectionImagePath = "";
                DisplayResult(_lastRun, isFinalCycle: false);
                _awaitingNext = false;
                UpdateControls();
                var nextEntry = enabled[_multiFaceIndex];
                if (!_diagnostic)
                {
                    try
                    {
                        var nextProg = ProgramStorage.Load(nextEntry.ProgramPath);
                        if (!string.IsNullOrWhiteSpace(nextProg.ReferenceImagePath) && File.Exists(nextProg.ReferenceImagePath))
                            FeedSimulatorFromFile(nextProg.ReferenceImagePath);
                    }
                    catch { }
                }
                DrawHint.Text = $"第 {_multiFaceIndex}/{enabled.Count} 面「{currentEntry.Name}」完成（{stepResult.Result.Verdict}）；请放置第 {_multiFaceIndex + 1}/{enabled.Count} 面「{nextEntry.Name}」后点击「执行测量」（或点「重测第1面」放弃）。";
                Status(DrawHint.Text);
                return;
            }

            // Final face complete: consolidate all faces, cross-program formulas, AND/OR composite verdict!
            _lastIntegrationRun = IntegrationExecutor.ConsolidateSteps(mfPlan, _multiFaceSteps);
            _lastRun = _lastIntegrationRun.Summary;
            _multiFaceSteps.Clear();
            _multiFaceIndex = 0;
        }
        else
        {
            _lastIntegrationRun = _integrationPlan is { } plan ? await IntegrationRunner.RunAsync(_engine, plan, measurementImage) : null;
            if (_lastIntegrationRun is not null)
            {
                _lastRun = _lastIntegrationRun.Summary;
            }
            else if (_program.AverageCount > 1)
            {
                var isLiveCameraSource = _lastImageFromLiveCamera
                    && !string.IsNullOrEmpty(_lastCameraCapturedPath)
                    && string.Equals(measurementImage, _lastCameraCapturedPath, StringComparison.OrdinalIgnoreCase)
                    && Hardware.Camera.IsConnected;
                if (isLiveCameraSource)
                {
                    var passes = Math.Clamp(_program.AverageCount, 2, 20);
                    var runs = new List<RunResult>(passes)
                    {
                        await _engine.RunAsync(_program, measurementImage)
                    };
                    for (var p = 1; p < passes; p++)
                    {
                        Status($"实时相机多帧平均采图中 ({p + 1}/{passes})…");
                        var extraFrame = await Hardware.GrabFrameResilientAsync();
                        runs.Add(await _engine.RunFrameAsync(_program, extraFrame));
                    }
                    _lastRun = AverageRunResults(runs, _program, measurementImage);
                }
                else
                {
                    _lastRun = await _engine.RunAsync(_program, measurementImage);
                    const string staticNote = "静态图像模式仅执行 1 次（多帧平均仅实时相机采集生效）";
                    _lastRun.Message = string.IsNullOrWhiteSpace(_lastRun.Message)
                        ? staticNote
                        : $"{_lastRun.Message} · {staticNote}";
                    Status(staticNote);
                }
            }
            else
            {
                _lastRun = await _engine.RunAsync(_program, measurementImage);
            }
        }
        _lastRun.MachineId = _options.MachineId;
        _lastRun.Provenance ??= ProvenanceTracker.BuildForProgram(_program, measurementImage);

        if (_production)
        {
            _lastRun.LotNumber = LotNumberBox.Text.Trim();
            _lastRun.SerialNumber = SerialCounterBox.Text.Trim();
            _lastRun.OperatorName = OperatorBox.Text.Trim();
        }

        // Render result immediately so user can inspect verdict/image before ConfirmBeforeSave
        DisplayResult(_lastRun, isFinalCycle: false);

        var savedFiles = new List<string>();
        var savedPaths = new List<string>();
        string? appendedCustomCsvPath = null;
        long appendedCustomCsvPrevLen = -1;
        var saveWarnings = new List<string>();
        var allowSave = _options.AutoSaveCsv || _options.AutoSaveJson || (_production && _options.AutoSaveSnapshotImage);
        var cycleAccepted = true;
        if (allowSave && _production && _options.ConfirmBeforeSave && !_diagnostic && !suppressInteractivePrompts)
        {
            var confirm = UiDialog.Show(this, $"本次测量综合判定：{_lastRun.Verdict}（{_lastRun.Items.Count} 项）\n是否保存本次测量记录文件并计入生产统计？", "输出前确认", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
            {
                allowSave = false;
                cycleAccepted = false;
            }
        }
        if (cycleAccepted)
        {
            if (_production)
            {
                _lastSerialBeforeIncrement = _lastRun.SerialNumber;
                if (!string.IsNullOrEmpty(_lastRun.SerialNumber)) SerialCounterBox.Text = IncrementSerial(_lastRun.SerialNumber);
            }
            if (_lastRun.Verdict == "OK") _okCount++; else _ngCount++;
            _commCycleSequence++;
            CountsText.Text = $"合格 {_okCount}  其他 {_ngCount}";
            if (_production && !_diagnostic)
            {
                try
                {
                    SessionRecoveryStore.SaveCheckpoint(_dataDir, new SessionCheckpoint
                    {
                        SessionId = _program.Id,
                        ProductionMode = true,
                        ProgramPath = _program.FilePath,
                        ProgramName = _program.Name,
                        LotNumber = _lastRun.LotNumber,
                        SerialNumber = SerialCounterBox.Text.Trim(),
                        OperatorName = _lastRun.OperatorName,
                        OkCount = _okCount,
                        NgCount = _ngCount
                    });
                }
                catch (Exception ex) { saveWarnings.Add($"会话恢复点写入失败：{ex.Message}"); }
            }
        }
        if (allowSave)
        {
            try
            {
                ProvenanceTracker.ArchiveSnapshot(_dataDir, _program, _lastRun.Provenance);
            }
            catch (Exception ex)
            {
                saveWarnings.Add($"追溯快照归档失败：{ex.Message}");
            }

            try
            {
                var records = Path.Combine(_dataDir, _production ? "records" : _singleMode ? "single-results" : "setup-trials", DateTime.Now.ToString("yyyy-MM-dd"));
                Directory.CreateDirectory(records);
                var csvStem = BuildCsvStem(_lastRun, _options.CsvFileNamePattern);
                var path = Path.Combine(records, csvStem + ".csv");
                if (_options.AutoSaveCsv)
                {
                    WriteCsv(_lastRun, path, _options.CsvDelimiter, _options.CsvExportColumns);
                    savedFiles.Add(Path.GetFileName(path)); savedPaths.Add(path);
                    if (!string.IsNullOrWhiteSpace(_program.AutoSaveCsvPath))
                    {
                        try
                        {
                            var customTarget = _program.AutoSaveCsvPath.Trim();
                            if (customTarget.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
                            {
                                // Explicit .csv file path: record byte length before append so CancelLastSave can roll back cleanly
                                var fullCustom = Path.GetFullPath(customTarget);
                                var prevLen = File.Exists(fullCustom) ? new FileInfo(fullCustom).Length : 0L;
                                ProgramStorage.AppendCsv(_lastRun, fullCustom);
                                appendedCustomCsvPath = fullCustom;
                                appendedCustomCsvPrevLen = prevLen;
                            }
                            else
                            {
                                var customDir = Directory.Exists(customTarget) ? customTarget : Path.GetDirectoryName(customTarget);
                                if (!string.IsNullOrWhiteSpace(customDir))
                                {
                                    Directory.CreateDirectory(customDir);
                                    var extraPath = Path.Combine(customDir, Path.GetFileName(path));
                                    WriteCsv(_lastRun, extraPath, _options.CsvDelimiter, _options.CsvExportColumns);
                                    savedPaths.Add(extraPath);
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            saveWarnings.Add($"附加 CSV 保存失败：{ex.Message}");
                        }
                    }
                }
                if (_options.AutoSaveJson)
                {
                    var jsonPath = Path.ChangeExtension(path, ".json");
                    var tmpJson = jsonPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllText(tmpJson, JsonSerializer.Serialize(_lastRun, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                        File.Move(tmpJson, jsonPath, overwrite: true);
                    }
                    finally { if (File.Exists(tmpJson)) try { File.Delete(tmpJson); } catch { } }
                    savedFiles.Add(Path.GetFileName(jsonPath)); savedPaths.Add(jsonPath);
                }
                if (_production && _options.AutoSaveSnapshotImage)
                {
                    var snapPath = Path.ChangeExtension(path, ".png");
                    if (AnnotatedReportRenderer.TryRender(_lastRun, _program, _options.LengthDecimals, out _, out var annPng) && annPng is { Length: > 0 })
                        File.WriteAllBytes(snapPath, annPng);
                    else
                        ExportCanvasPng(snapPath);
                    savedFiles.Add(Path.GetFileName(snapPath)); savedPaths.Add(snapPath);
                }
                if (_options.AutoSaveJson && _lastIntegrationRun != null)
                {
                    var detailFolder = Path.Combine(_dataDir, "sequence-details", DateTime.Now.ToString("yyyy-MM-dd")); Directory.CreateDirectory(detailFolder);
                    var detailPath = Path.Combine(detailFolder, Path.GetFileName(Path.ChangeExtension(path, ".json")));
                    File.WriteAllText(detailPath, JsonSerializer.Serialize(_lastIntegrationRun, ProgramStorage.JsonOptions));
                    savedPaths.Add(detailPath);
                }
            }
            catch (Exception ex)
            {
                saveWarnings.Add($"记录写入失败（磁盘满/权限异常）：{ex.Message}");
                AccessGuard.Log(_dataDir, "记录写入失败", ex.Message);
            }
        }
        if (_options.BeepOnNg && !_diagnostic && !suppressInteractivePrompts && _lastRun.Verdict != "OK") System.Media.SystemSounds.Exclamation.Play();
        _lastSavedRecordPaths = _production ? savedPaths : [];
        _lastAppendedCustomCsvPath = _production ? appendedCustomCsvPath : null;
        _lastAppendedCustomCsvPrevLength = _production ? appendedCustomCsvPrevLen : -1;
        _lastCycleWasOk = _lastRun.Verdict == "OK";
        _awaitingNext = _production; UpdateControls(); UpdateProductionStandby();
        _commCycleFinishedInGuard = cycleAccepted;
        DrawHint.Text = _production ? "确认本次结果后点击「下一步」，再更换工件。" : _singleMode ? "本次单品测量完成，可输出报告或新建。" : "设定试测完成，可修改参数或保存程序。";
        var warnSuffix = saveWarnings.Count > 0 ? "  ⚠ " + string.Join("；", saveWarnings) : "";
        RecordPathText.Text = (!cycleAccepted ? "已放弃保存本次测量记录（未计入统计）" : savedFiles.Count == 0 ? "自动输出已关闭，可手动导出本次结果" : (_production ? "已记录：" : _singleMode ? "单品结果：" : "设定试测：") + string.Join(" / ", savedFiles)) + warnSuffix;
        Status((_lastRun.Message.Length > 0 ? _lastRun.Message : $"测量完成 · {_lastRun.Items.Count} 项 · {_lastRun.ElapsedMilliseconds:0} ms") + warnSuffix);
    }

    void DisplayResult(RunResult run, bool isFinalCycle = true)
    {
        _selectedViewIndex = 0;
        PopulateViewModeBar(run);
        RefreshResultViews(run);

        VerdictText.Text = run.Verdict;
        VerdictText.Foreground = run.Verdict == "OK" ? (run.HasWarning ? WarnTextBrush : OkTextBrush) : run.Verdict == "NG" ? NgTextBrush : Hex("#F5A623");
        var warnNote = run.HasWarning ? "带警告 · " : "";
        var skipNote = run.SkippedIncompleteWorkpieces > 0 ? $" · 跳残件 {run.SkippedIncompleteWorkpieces}" : "";
        var badItems = run.Items.Where(i => i.Verdict is "NG" or "未测出").ToList();
        if (run.Verdict is "NG" or "未测出" && badItems.Count > 0)
        {
            var firstBad = badItems[0];
            var tag = firstBad.Verdict == "NG"
                ? UiStrings.L("超差：", "NG: ")
                : UiStrings.L("未测：", "Fail: ");
            var more = badItems.Count > 1 ? $" (+{badItems.Count - 1})" : "";
            RunInfoText.Text = $"{tag}{firstBad.Name}{more} · {run.ElapsedMilliseconds:0} ms";
            var tipLines = badItems.Take(8).Select(b =>
                $"[{UiStrings.T(b.Verdict == "NG" ? "verdict.ng" : "verdict.fail")}] {b.Name}" +
                (string.IsNullOrWhiteSpace(b.Message) ? "" : $" — {b.Message}"));
            var extraTip = badItems.Count > 8 ? $"\n… (+{badItems.Count - 8})" : "";
            VerdictLcdBorder.ToolTip = string.Join("\n", tipLines) + extraTip + "\n" + UiStrings.L("点击定位异常项", "Click to jump to failed item");
            VerdictLcdBorder.Cursor = Cursors.Hand;
        }
        else
        {
            RunInfoText.Text = run.Workpieces.Count > 1
                ? warnNote + $"多工件 {run.Workpieces.Count} 件{skipNote} · {run.ElapsedMilliseconds:0} ms"
                : !string.IsNullOrWhiteSpace(run.RecognizedModelName)
                    ? warnNote + $"{run.RecognizedModelName} · {run.LocationScore:0.000}{skipNote}"
                    : warnNote + (run.Located ? $"{run.ElapsedMilliseconds:0} ms · 定位 {run.LocationScore:0.000} · {run.AngleDegrees:0.0}°" : $"{run.ElapsedMilliseconds:0} ms · {run.Unit}");
            VerdictLcdBorder.ToolTip = string.IsNullOrWhiteSpace(run.Message) ? null : run.Message;
            VerdictLcdBorder.Cursor = Cursors.Arrow;
        }
        if (isFinalCycle)
        {
            if (run.Verdict == "OK") _okCount++; else _ngCount++;
            _commCycleSequence++;
            CountsText.Text = $"合格 {_okCount}  其他 {_ngCount}";
        }
        SetStageViewMode(StageViewMode.Photo, syncInspector: false);
        RefreshCadOverlay(); RefreshTemplateInfoPanel(); RefreshOverlays(); UpdateProductionStandby(); UpdateSelectedFeaturePaneHeader();
        if (!UiStrings.IsDefaultLanguage) WpfLocalizer.Apply(this);
    }

    int _failedJumpCursor = -1;

    void VerdictLcdBorder_Click(object sender, MouseButtonEventArgs e)
    {
        if (_lastRun is null) return;
        var badItems = _lastRun.Items.Where(i => i.Verdict is "NG" or "未测出").ToList();
        if (badItems.Count == 0) return;
        _failedJumpCursor = (_failedJumpCursor + 1) % badItems.Count;
        var target = badItems[_failedJumpCursor];
        if (!_production)
        {
            _selectedPaneDismissed = false;
            SelectItem(target.ItemId);
        }
        else
        {
            CanvasView.SelectedId = target.ItemId;
        }
        if (CanvasView.IsZoomedIn)
            CanvasView.FitToView();
        Status($"[{target.Verdict}] {target.Name}" + (string.IsNullOrWhiteSpace(target.Message) ? "" : $" — {target.Message}"));
    }

    void PopulateViewModeBar(RunResult run)
    {
        if (ViewModeBar is null || ViewModeCombo is null) return;
        _syncingViewMode = true;
        ViewModeCombo.Items.Clear();
        if (run.Workpieces.Count > 1)
        {
            var skipTag = run.SkippedIncompleteWorkpieces > 0 ? $"，跳残件 {run.SkippedIncompleteWorkpieces}" : "";
            ViewModeCombo.Items.Add($"综合结果（共 {run.Workpieces.Count} 件{skipTag}）：{run.Verdict}");
            foreach (var wp in run.Workpieces)
            {
                var modelTag = !string.IsNullOrWhiteSpace(wp.ProgramName) ? $" [{wp.ProgramName}]" : "";
                ViewModeCombo.Items.Add($"工件 #{wp.Index}{modelTag}：{(wp.HasWarning ? "警告OK" : wp.Verdict)}（{wp.LocationScore:0.000}, {wp.AngleDegrees:0.0}°）");
            }
            ViewModeCombo.SelectedIndex = 0;
            ViewModeBar.Visibility = Visibility.Visible;
        }
        else if (_lastIntegrationRun is { Steps.Count: > 1 } integ)
        {
            ViewModeCombo.Items.Add($"综合结果（{integ.Steps.Count} 步）：{run.Verdict}");
            foreach (var step in integ.Steps)
                ViewModeCombo.Items.Add($"[{step.Sequence}] {step.ProgramName}：{step.Result.Verdict}");
            ViewModeCombo.SelectedIndex = 0;
            ViewModeBar.Visibility = Visibility.Visible;
        }
        else
        {
            ViewModeBar.Visibility = Visibility.Collapsed;
        }
        _syncingViewMode = false;
    }

    async void ViewModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingViewMode || _lastRun is null || ViewModeCombo.SelectedIndex < 0) return;
        _selectedViewIndex = ViewModeCombo.SelectedIndex;
        if (_lastIntegrationRun is { Steps.Count: > 1 } integ && _integrationPlan?.Mode == "step-by-step-images")
        {
            var targetPath = _selectedViewIndex > 0 && _selectedViewIndex <= integ.Steps.Count
                ? integ.Steps[_selectedViewIndex - 1].Result.ImagePath
                : integ.Steps[^1].Result.ImagePath;
            if (!string.IsNullOrWhiteSpace(targetPath) && File.Exists(targetPath) && !string.Equals(targetPath, _imagePath, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var prepared = await DecodeImage(targetPath);
                    _imagePath = targetPath;
                    CanvasView.ImageSource = prepared.Bitmap;
                    ImageTitle.Text = Path.GetFileName(targetPath);
                    ImageSizeText.Text = $"{prepared.Info.Width} × {prepared.Info.Height} px";
                }
                catch { }
            }
        }
        RefreshResultViews(_lastRun);
        RefreshCadOverlay();
        RefreshOverlays();
    }

    void RefreshResultViews(RunResult run)
    {
        List<ItemResult> activeItems;
        string itemPrefix = "";
        if (run.Workpieces.Count > 1 && _selectedViewIndex > 0 && _selectedViewIndex <= run.Workpieces.Count)
        {
            activeItems = run.Workpieces[_selectedViewIndex - 1].Items;
            itemPrefix = $"[#{_selectedViewIndex}] ";
        }
        else if (_lastIntegrationRun is { Steps.Count: > 1 } integ && _selectedViewIndex > 0 && _selectedViewIndex <= integ.Steps.Count)
        {
            activeItems = integ.Steps[_selectedViewIndex - 1].Result.Items;
        }
        else
        {
            activeItems = run.Items;
        }

        if (run.Workpieces.Count > 1 && _selectedViewIndex == 0)
        {
            var allRows = new List<ResultRow>();
            foreach (var wp in run.Workpieces)
            {
                var wpVisible = _production ? wp.Items.Where(i => i.Visible) : wp.Items;
                foreach (var i in wpVisible) allRows.Add(ToResultRow(i, $"[#{wp.Index}] ", wp.ProgramName));
            }
            ResultsGrid.ItemsSource = allRows;
        }
        else
        {
            var wpModelName = run.Workpieces.Count > 1 && _selectedViewIndex > 0 && _selectedViewIndex <= run.Workpieces.Count
                ? run.Workpieces[_selectedViewIndex - 1].ProgramName
                : run.Workpieces.FirstOrDefault()?.ProgramName;
            var visibleItems = _production ? activeItems.Where(i => i.Visible).ToList() : activeItems;
            ResultsGrid.ItemsSource = visibleItems.Select(i => ToResultRow(i, itemPrefix, wpModelName)).ToList();
        }
        PopulateOledResults(run);
    }

    ResultRow ToResultRow(ItemResult i, string prefix, string? workpieceProgramName = null)
    {
        var progItem = FindProgramItemForResult(i.ItemId, workpieceProgramName);
        var isRefLine = i.Kind == MeasurementKind.Line && progItem?.ManualMeasurement != true;
        var hasTol = !i.IsReference && !isRefLine && (progItem != null
            ? (progItem.EvaluateTolerance || i.EvaluatesEachSample)
            : (((i.HasLowerLimit && i.HasUpperLimit && i.UpperLimit > i.LowerLimit) || i.HasLowerLimit != i.HasUpperLimit) && !(i.Message ?? "").Contains("不参与尺寸公差", StringComparison.Ordinal)));
        var msg = i.Message ?? "";
        var methodNote = string.IsNullOrWhiteSpace(i.EvaluationMethod)
            ? msg
            : string.IsNullOrWhiteSpace(msg) ? i.EvaluationMethod : $"【{i.EvaluationMethod}】{msg}";
        return new(
            i.ItemId, prefix + i.Name + (i.Visible ? "" : " [隐藏]"),
            i.Value is { } v ? Fmt(v, i.Unit) : i.IsReference && i.Verdict == "OK" ? "要素" : "—",
            i.Unit,
            hasTol && i.HasLowerLimit ? Fmt(i.LowerLimit, i.Unit) : "—",
            hasTol && i.HasUpperLimit ? Fmt(i.UpperLimit, i.Unit) : "—",
            i.IsWarning ? "警告OK" : i.Verdict, methodNote,
            i.DatumX is { } x ? Fmt(x) : "—",
            i.DatumY is { } y ? Fmt(y) : "—");
    }

    void PopulateOledResults(RunResult run)
    {
        var barVis = _options.ShowToleranceBar ? Visibility.Visible : Visibility.Collapsed;
        if (run.Workpieces.Count > 1 && _selectedViewIndex == 0)
        {
            var wpRows = new List<OledResultRow>(run.Workpieces.Count);
            foreach (var wp in run.Workpieces)
            {
                var isWarn = wp.HasWarning;
                var badgeText = wp.Verdict == "未测出" ? "Fail" : isWarn ? UiStrings.L("警告", "WARN") : wp.Verdict;
                var textBrush = wp.Verdict == "未测出" ? FailTextBrush : wp.Verdict == "NG" ? NgTextBrush : isWarn ? WarnTextBrush : OkTextBrush;
                var badgeBg = wp.Verdict == "未测出" ? FailBadgeBg : wp.Verdict == "NG" ? NgBadgeBg : isWarn ? WarnBadgeBg : OkBadgeBg;
                var badgeBorder = wp.Verdict == "未测出" ? FailBadgeBorder : wp.Verdict == "NG" ? NgBadgeBorder : isWarn ? WarnBadgeBorder : OkBadgeBorder;
                var measuredVisible = wp.Items.Where(i => i.Visible && !i.IsReference && !(i.Kind == MeasurementKind.Line && FindProgramItemForResult(i.ItemId, wp.ProgramName)?.ManualMeasurement != true)).ToList();
                var countPool = measuredVisible.Count > 0 ? measuredVisible : wp.Items.Where(i => i.Visible).ToList();
                var okItems = countPool.Count(i => i.Verdict is "OK" or "参考");
                var totalVis = countPool.Count;
                var sortScore = wp.Verdict == "未测出" ? 1e9 : wp.Verdict == "NG" ? 1e6 : isWarn ? 1e3 : 0;
                var modelTag = !string.IsNullOrWhiteSpace(wp.ProgramName) ? $" [{wp.ProgramName}]" : "";
                wpRows.Add(new OledResultRow(
                    $"__wp__:{wp.Index}", wp.Index,
                    $"工件 #{wp.Index}{modelTag}（{wp.LocationScore:0.000} · {wp.AngleDegrees:0.0}°）",
                    $"{okItems}/{totalVis}", "项OK",
                    wp.Verdict, badgeText, textBrush, badgeBg, badgeBorder, textBrush,
                    false, double.NaN, 0, 0, 0, null, null, isWarn, sortScore,
                    $"位置 ({wp.LocationX:0.0}, {wp.LocationY:0.0}) · 单击或双击查看该工件详细结果", Visibility.Collapsed));
            }
            if (SortByErrorBox.IsChecked == true)
                wpRows = wpRows.OrderByDescending(r => r.SortErrorScore).ThenBy(r => r.Index).ToList();
            OledResultList.ItemsSource = wpRows;
            return;
        }

        IReadOnlyList<ItemResult> sourceItems =
            run.Workpieces.Count > 1 && _selectedViewIndex > 0 && _selectedViewIndex <= run.Workpieces.Count
                ? run.Workpieces[_selectedViewIndex - 1].Items
                : _lastIntegrationRun is { Steps.Count: > 1 } integ && _selectedViewIndex > 0 && _selectedViewIndex <= integ.Steps.Count
                    ? integ.Steps[_selectedViewIndex - 1].Result.Items
                    : run.Items;

        var activeWpModelName = run.Workpieces.Count > 1 && _selectedViewIndex > 0 && _selectedViewIndex <= run.Workpieces.Count
            ? run.Workpieces[_selectedViewIndex - 1].ProgramName
            : run.Workpieces.FirstOrDefault()?.ProgramName;
        var oled = new List<OledResultRow>(sourceItems.Count);
        var seq = 0;
        for (var idx = 0; idx < sourceItems.Count; idx++)
        {
            var i = sourceItems[idx];
            if (!i.Visible) continue;
            seq++;
            var progItem = FindProgramItemForResult(i.ItemId, activeWpModelName);
            var isRefLine = i.Kind == MeasurementKind.Line && progItem?.ManualMeasurement != true;
            var isRef = i.IsReference || isRefLine || (progItem != null ? (!progItem.EvaluateTolerance && !i.EvaluatesEachSample) : (i.Message ?? "").Contains("不参与尺寸公差", StringComparison.Ordinal));
            var hasLimits = !isRef && i.HasLowerLimit && i.HasUpperLimit && i.UpperLimit > i.LowerLimit;

            string badgeText;
            Brush textBrush, badgeBg, badgeBorder, badgeFg;
            double sortScore;
            if (i.Verdict == "未测出")
            {
                badgeText = "Fail"; textBrush = FailTextBrush; badgeBg = FailBadgeBg; badgeBorder = FailBadgeBorder; badgeFg = FailTextBrush;
                sortScore = 1e9;
            }
            else if (isRef)
            {
                badgeText = UiStrings.L("参考", "REF"); textBrush = RefTextBrush; badgeBg = RefBadgeBg; badgeBorder = RefBadgeBorder; badgeFg = RefTextBrush;
                sortScore = -1;
            }
            else if (i.Verdict == "NG")
            {
                badgeText = "NG"; textBrush = NgTextBrush; badgeBg = NgBadgeBg; badgeBorder = NgBadgeBorder; badgeFg = NgTextBrush;
                var half = Math.Max(1e-9, (i.UpperLimit - i.LowerLimit) / 2);
                sortScore = 1e6 + (i.Value is double nv ? Math.Abs(nv - i.Nominal) / half : 0);
            }
            else if (i.IsWarning)
            {
                badgeText = UiStrings.L("警告", "WARN"); textBrush = WarnTextBrush; badgeBg = WarnBadgeBg; badgeBorder = WarnBadgeBorder; badgeFg = WarnTextBrush;
                var half = Math.Max(1e-9, (i.UpperLimit - i.LowerLimit) / 2);
                sortScore = 1e3 + (i.Value is double wv ? Math.Abs(wv - i.Nominal) / half : 0);
            }
            else
            {
                badgeText = "OK"; textBrush = OkTextBrush; badgeBg = OkBadgeBg; badgeBorder = OkBadgeBorder; badgeFg = OkTextBrush;
                var half = Math.Max(1e-9, (i.UpperLimit - i.LowerLimit) / 2);
                sortScore = hasLimits && i.Value is double ov ? Math.Abs(ov - i.Nominal) / half : 0;
            }

            var hasVal = i.Value.HasValue && double.IsFinite(i.Value.Value);
            var valText = hasVal ? FmtFixed(i.Value!.Value, i.Unit) : (isRef && i.Verdict == "OK" ? UiStrings.L("已构造", "Ref") : "-----");
            var dispItemName = UiStrings.IsDefaultLanguage ? i.Name : FlashMeasure.Core.Localization.LocalizationManager.TranslateUi(i.Name);
            oled.Add(new OledResultRow(
                i.ItemId, seq, dispItemName, valText, hasVal ? i.Unit : "",
                i.Verdict, badgeText, textBrush, badgeBg, badgeBorder, badgeFg,
                hasLimits, i.Value ?? double.NaN, i.Nominal, i.LowerLimit, i.UpperLimit,
                i.WarningLowerLimit, i.WarningUpperLimit, i.IsWarning, sortScore, i.Message ?? "", barVis));
        }

        if (SortByErrorBox.IsChecked == true)
            oled = oled.OrderByDescending(r => r.SortErrorScore).ThenBy(r => r.Index).ToList();
        else
            oled = oled.OrderBy(r => r.SortErrorScore < 0 ? 1 : 0).ThenBy(r => r.Index).ToList();

        OledResultList.ItemsSource = oled;
    }


    void RefreshOverlays()
    {
        var secondary = CanvasView.SecondaryHighlightIds is { } sec && sec.Any()
            ? new HashSet<string>(sec, StringComparer.Ordinal)
            : null;
        CanvasView.Overlays = OverlayBuilder.Build(new OverlayBuilder.BuildInput(
            _program, _lastRun, _lastIntegrationRun, _integrationPlan,
            _production, _imagePath, _selectedViewIndex,
            _guidedFlow?.FirstId ?? "", CanvasView.SelectedId ?? "",
            _labelDisplayMode, IsLayerHidden, Fmt, secondary));
        CanvasView.MatchedTemplates = BuildMatchedTemplateOverlays();
        CanvasView.Annotations = _program.Annotations ?? [];
        SyncPositioningGuideOverlay();
    }

    List<CanvasMatchedTemplate> BuildMatchedTemplateOverlays()
    {
        if (_lastRun is not { Located: true } run || !_program.Template.Enabled)
            return [];
        var refX = _program.Template.ReferenceX;
        var refY = _program.Template.ReferenceY;
        var onSetupRef = !_production && _imagePath.Length > 0 && IsOnSetupReferenceImage();
        if (run.Workpieces.Count > 1)
        {
            if (_selectedViewIndex > 0 && _selectedViewIndex <= run.Workpieces.Count)
            {
                var wp = run.Workpieces[_selectedViewIndex - 1];
                return [new CanvasMatchedTemplate(wp.Index, refX, refY, wp.LocationX, wp.LocationY, wp.AngleDegrees, wp.LocationScore, ShowBadge: true)];
            }
            return run.Workpieces
                .Select(wp => new CanvasMatchedTemplate(wp.Index, refX, refY, wp.LocationX, wp.LocationY, wp.AngleDegrees, wp.LocationScore, ShowBadge: true))
                .ToList();
        }
        return [new CanvasMatchedTemplate(1, refX, refY, run.LocationX, run.LocationY, run.AngleDegrees, run.LocationScore, ShowBadge: !onSetupRef)];
    }

    void Results_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (ResultsGrid.SelectedItem is ResultRow r) SelectItem(r.Id); }
    void OledResultList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OledResultList.SelectedItem is not OledResultRow r) return;
        if (r.Id.StartsWith("__wp__:", StringComparison.Ordinal)) return;
        SelectItem(r.Id);
    }
    void OledResultList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (OledResultList.SelectedItem is not OledResultRow r) return;
        if (r.Id.StartsWith("__wp__:", StringComparison.Ordinal) && int.TryParse(r.Id[7..], out var wpIdx) && wpIdx > 0 && wpIdx < ViewModeCombo.Items.Count)
        {
            ViewModeCombo.SelectedIndex = wpIdx;
            return;
        }
        ShowMeasurementDetails(r.Id, _selectedViewIndex > 0 ? _selectedViewIndex : null);
    }
    void Fit_Click(object sender, RoutedEventArgs e)
    {
        _syncingZoom = true; ZoomCombo.SelectedIndex = 0; _syncingZoom = false;
        CanvasView.FitToView();
    }

}
