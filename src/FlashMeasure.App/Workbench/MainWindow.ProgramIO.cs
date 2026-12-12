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
    // ===== Undo / Redo Stack =====
    void CaptureUndo()
    {
        if (_production) return;
        var json = JsonSerializer.Serialize(_program, ProgramStorage.JsonOptions);
        if (_undoStack.Count > 0 && _undoStack.Peek() == json) return;
        _undoStack.Push(json);
        if (_undoStack.Count > MaxHistoryDepth)
        {
            var trimmed = _undoStack.Take(MaxHistoryDepth).Reverse().ToList();
            _undoStack.Clear();
            foreach (var s in trimmed) _undoStack.Push(s);
        }
        _redoStack.Clear();
        UpdateControls();
    }

    void ClearHistory()
    {
        _undoStack.Clear();
        _redoStack.Clear();
    }

    void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || _undoStack.Count == 0) return;
        ClearActiveTool();
        var filePath = _program.FilePath;
        var liveRef = _program.ReferenceImagePath;
        var liveModel = _program.Template.ModelPath;
        var liveDxf = _program.CadOverlay.DxfPath;
        _redoStack.Push(JsonSerializer.Serialize(_program, ProgramStorage.JsonOptions));
        var restored = JsonSerializer.Deserialize<MeasurementProgram>(_undoStack.Pop(), ProgramStorage.JsonOptions)!;
        RestoreLiveAssetPathsIfMissing(restored, filePath, liveRef, liveModel, liveDxf);
        _program = restored;
        Changed("已撤销上一步设定修改。");
        _ = AutoMeasureAfterInteractiveEditAsync();
    }

    void Redo_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || _redoStack.Count == 0) return;
        ClearActiveTool();
        var filePath = _program.FilePath;
        var liveRef = _program.ReferenceImagePath;
        var liveModel = _program.Template.ModelPath;
        var liveDxf = _program.CadOverlay.DxfPath;
        _undoStack.Push(JsonSerializer.Serialize(_program, ProgramStorage.JsonOptions));
        var restored = JsonSerializer.Deserialize<MeasurementProgram>(_redoStack.Pop(), ProgramStorage.JsonOptions)!;
        RestoreLiveAssetPathsIfMissing(restored, filePath, liveRef, liveModel, liveDxf);
        _program = restored;
        Changed("已重做设定修改。");
        _ = AutoMeasureAfterInteractiveEditAsync();
    }

    private static void RestoreLiveAssetPathsIfMissing(MeasurementProgram target, string filePath, string liveRef, string liveModel, string liveDxf)
    {
        target.FilePath = filePath;
        if (!string.IsNullOrWhiteSpace(target.ReferenceImagePath) && !File.Exists(target.ReferenceImagePath) && !string.IsNullOrWhiteSpace(liveRef) && File.Exists(liveRef))
            target.ReferenceImagePath = liveRef;
        if (!string.IsNullOrWhiteSpace(target.Template.ModelPath) && !File.Exists(target.Template.ModelPath) && !string.IsNullOrWhiteSpace(liveModel) && File.Exists(liveModel))
            target.Template.ModelPath = liveModel;
        if (!string.IsNullOrWhiteSpace(target.CadOverlay.DxfPath) && !File.Exists(target.CadOverlay.DxfPath) && !string.IsNullOrWhiteSpace(liveDxf) && File.Exists(liveDxf))
            target.CadOverlay.DxfPath = liveDxf;
    }

    private static void RewriteStackAssetPaths(Stack<string> stack, (string OldPath, string NewPath)[] replacements)
    {
        if (stack.Count == 0) return;
        var valid = replacements.Where(r => !string.IsNullOrWhiteSpace(r.OldPath) && !string.IsNullOrWhiteSpace(r.NewPath) && !string.Equals(r.OldPath, r.NewPath, StringComparison.OrdinalIgnoreCase)).ToList();
        if (valid.Count == 0) return;
        var items = stack.Reverse().ToList();
        stack.Clear();
        foreach (var raw in items)
        {
            var updated = raw;
            foreach (var (oldPath, newPath) in valid)
            {
                var oldJson = JsonSerializer.Serialize(oldPath, ProgramStorage.JsonOptions);
                var newJson = JsonSerializer.Serialize(newPath, ProgramStorage.JsonOptions);
                updated = updated.Replace(oldJson, newJson, StringComparison.OrdinalIgnoreCase);
            }
            stack.Push(updated);
        }
    }


    static bool IsSupportedDropFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".png" or ".bmp" or ".jpg" or ".jpeg" or ".tif" or ".tiff" or ".dxf" or ".fmprog" or ".fmint" or ".fmrec" or ".fmcal";
    }

    void Window_DragOver(object sender, DragEventArgs e)
    {
        if (!_busy && e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Any(IsSupportedDropFile))
        {
            e.Effects = DragDropEffects.Copy;
            if (FileDropHint is not null) FileDropHint.Visibility = Visibility.Visible;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    void Window_DragLeave(object sender, DragEventArgs e)
    {
        if (FileDropHint is not null) FileDropHint.Visibility = Visibility.Collapsed;
    }

    async void Window_Drop(object sender, DragEventArgs e)
    {
        if (FileDropHint is not null) FileDropHint.Visibility = Visibility.Collapsed;
        if (_busy || !e.Data.GetDataPresent(DataFormats.FileDrop) ||
            e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        var target = files.FirstOrDefault(IsSupportedDropFile);
        if (target is null) return;
        e.Handled = true;
        await HandleDroppedFileAsync(target);
    }

    internal async Task<bool> HandleDroppedFileAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".fmprog" or ".fmint" or ".fmrec")
        {
            if (_singleMode) { Status("单品测量模式不支持打开程序文件，请直接拖入工件图像。"); return false; }
            if (!_diagnostic && !CanDiscard()) return false;
            await Guard(() => OpenProgramForMode(path));
            return true;
        }
        if (ext == ".fmcal")
        {
            if (_production) { Status("连续测量模式不支持直接拖入修改标定，请在测量设定或单品测量中载入 .fmcal。"); return false; }
            await Guard(async () =>
            {
                var cal = ProgramStorage.LoadCalibration(path);
                await _engine.ValidateCalibrationAsync(cal);
                CaptureUndo();
                _program.Calibration = cal;
                Changed($"已载入标定文件「{Path.GetFileName(path)}」（单位：{cal.Unit}）。");
                await AutoMeasureAfterInteractiveEditAsync();
            });
            return true;
        }
        if (ext == ".dxf")
        {
            if (_production) { Status("连续测量模式不支持直接拖入 CAD 图纸，请在测量设定模式下导入 .dxf。"); return false; }
            if (!_setupProgramReady) _setupProgramReady = true;
            await OpenCadImportAsync(forceDefaultTrainTemplate: false, initialDxfPath: path);
            return true;
        }
        if (ext is ".png" or ".bmp" or ".jpg" or ".jpeg" or ".tif" or ".tiff")
        {
            if (_production)
            {
                if (!_productionProgramReady) { Status("连续测量模式下请先选择或拖入测量程序 (.fmprog)，再拖入待测图像。"); return false; }
                if (_awaitingNext) NextCycle();
                await Guard(() => LoadImage(path));
                return true;
            }
            if (!_setupProgramReady) _setupProgramReady = true;
            await Guard(() => LoadImage(path));
            return true;
        }
        return false;
    }


    bool CanDiscard() => !_dirty || _diagnostic || UiDialog.Show(this, "当前程序有未保存的修改。继续将放弃这些修改。", "未保存的程序", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

    void New_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || !CanDiscard()) return;
        StopLivePreviewImmediate();
        var keptCal = _singleMode && _program.Calibration.Method != "none" ? _program.Calibration : null;
        var keptIllum = _singleMode ? _program.Illumination.Clone() : null;
        ClearHistory(); _copiedItemJson = null; _pasteCascade = 0;
        _integrationPlan = null; _recognitionPlan = null;
        _program = _singleMode
            ? new MeasurementProgram { Name = "单品测量", Calibration = keptCal ?? new(), Illumination = keptIllum ?? new() }
            : new();
        var inheritedCal = keptCal is null && ApplyMachineDefaultCalibrationIfAvailable(_program);
        _setupProgramReady = true; _setupImagePath = ""; _dirty = false; _sampleLoaded = false;
        var calHint = inheritedCal ? $"（已继承本机{MachineCalibrationStore.ModeLabel(_program.Illumination.LensMode)}标定 · {_program.Calibration.Unit}）" : "";
        SetMode(false);
        ClearInput(_singleMode
            ? $"已新建单品测量{calHint} · 请导入工件图像，再添加测量要素。"
            : $"新建程序{calHint} · 请先导入参考图像，再添加测量要素。");
        _ = _engine.ReleaseMemoryCacheAsync(keepSharedMode: true);
        RefreshProgram();
    }

    async void Open_Click(object sender, RoutedEventArgs e) => await ChooseProgram();

    private readonly Dictionary<string, MeasurementProgram> _recognitionModelCache = new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsInsideAssetsDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var dir = Path.GetDirectoryName(path);
        while (!string.IsNullOrEmpty(dir))
        {
            var name = Path.GetFileName(dir);
            if (name.EndsWith(".assets", StringComparison.OrdinalIgnoreCase)) return true;
            var parent = Path.GetDirectoryName(dir);
            if (string.Equals(parent, dir, StringComparison.OrdinalIgnoreCase)) break;
            dir = parent;
        }
        return false;
    }

    private MeasurementItem? FindProgramItemForResult(string itemId, string? modelName = null)
    {
        var direct = _program.Items.FirstOrDefault(p => p.Id == itemId);
        if (direct is not null) return direct;
        if (!string.IsNullOrWhiteSpace(modelName) && _recognitionModelCache.TryGetValue(modelName, out var modelProg))
        {
            var m = modelProg.Items.FirstOrDefault(p => p.Id == itemId);
            if (m is not null) return m;
        }
        foreach (var prog in _recognitionModelCache.Values)
        {
            var m = prog.Items.FirstOrDefault(p => p.Id == itemId);
            if (m is not null) return m;
        }
        return null;
    }

    async Task ChooseProgram()
    {
        if (_busy || _singleMode || !CanDiscard()) return;
        var browser = new ProgramBrowserWindow(_dataDir, _production, allowWrite: !_production)
        {
            Owner = this,
            OnSearchByImageAsync = SearchProgramByCurrentImageAsync
        };
        if (browser.ShowDialog() == true && !string.IsNullOrWhiteSpace(browser.SelectedPath))
            await Guard(() => OpenProgramForMode(browser.SelectedPath));
    }

    private bool _syncingProdProgramCombo;
    private sealed record ProdProgramOption(string DisplayName, string FilePath)
    {
        public override string ToString() => DisplayName;
    }

    void PopulateProdProgramCombo()
    {
        if (ProdProgramCombo is null) return;
        _syncingProdProgramCombo = true;
        try
        {
            var list = new List<ProdProgramOption>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void TryAdd(string? path, string? displayOverride = null)
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
                var full = Path.GetFullPath(path);
                if (!seen.Add(full)) return;
                var label = string.IsNullOrWhiteSpace(displayOverride) ? Path.GetFileName(full) : displayOverride;
                list.Add(new ProdProgramOption(label, full));
            }

            if (!string.IsNullOrWhiteSpace(_program.FilePath))
                TryAdd(_program.FilePath, string.IsNullOrWhiteSpace(_program.Name) ? Path.GetFileName(_program.FilePath) : _program.Name);

            try
            {
                foreach (var rp in LocalSettingsStore.Load().RecentPrograms)
                    TryAdd(rp);
            }
            catch { }

            if (Directory.Exists(_dataDir))
            {
                foreach (var ext in new[] { "*.fmprog", "*.fmrec", "*.fmint" })
                {
                    try
                    {
                        foreach (var f in Directory.EnumerateFiles(_dataDir, ext, SearchOption.TopDirectoryOnly).OrderByDescending(File.GetLastWriteTimeUtc).Take(20))
                            TryAdd(f);
                    }
                    catch { }
                }
            }

            ProdProgramCombo.ItemsSource = list;
            if (!string.IsNullOrWhiteSpace(_program.FilePath))
            {
                var fullCur = Path.GetFullPath(_program.FilePath);
                ProdProgramCombo.SelectedItem = list.FirstOrDefault(x => string.Equals(x.FilePath, fullCur, StringComparison.OrdinalIgnoreCase));
            }
            else if (_productionProgramReady && !string.IsNullOrWhiteSpace(_program.Name))
            {
                var curOpt = new ProdProgramOption(_program.Name, "");
                list.Insert(0, curOpt);
                ProdProgramCombo.ItemsSource = null;
                ProdProgramCombo.ItemsSource = list;
                ProdProgramCombo.SelectedItem = curOpt;
            }
            else
            {
                ProdProgramCombo.SelectedIndex = -1;
            }
        }
        finally
        {
            _syncingProdProgramCombo = false;
        }
    }

    async void ProdProgramCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingProdProgramCombo || _busy || !_production) return;
        if (ProdProgramCombo.SelectedItem is not ProdProgramOption opt || string.IsNullOrWhiteSpace(opt.FilePath)) return;
        if (!string.IsNullOrWhiteSpace(_program.FilePath) && string.Equals(Path.GetFullPath(_program.FilePath), opt.FilePath, StringComparison.OrdinalIgnoreCase))
            return;
        await Guard(() => OpenProgramForMode(opt.FilePath));
    }

    async void ProdAutoSearchBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_production) return;
        string? matched = null;
        await Guard(async () =>
        {
            matched = await SearchProgramByCurrentImageAsync();
            if (!string.IsNullOrWhiteSpace(matched) && File.Exists(matched))
                await OpenProgramForMode(matched);
        });
    }

    void ProdMoreMenuBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ProdMoreMenuBtn?.ContextMenu is not { } menu) return;
        if (ProdMenuGuideItem is not null)
            ProdMenuGuideItem.IsChecked = _program.ShowPositioningGuide || MenuShowGuide?.IsChecked == true;
        UpdateHotFolderUi();
        menu.PlacementTarget = ProdMoreMenuBtn;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    async void OpenAutoSwitchPlan_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dlg = new OpenFileDialog
        {
            Title = "读取自动切换设定 (.fmrec / .fmint)",
            Filter = "自动切换 / 整合方案|*.fmrec;*.fmint|所有文件|*.*",
            InitialDirectory = Directory.Exists(_dataDir) ? _dataDir : Environment.CurrentDirectory
        };
        if (dlg.ShowDialog(this) == true && File.Exists(dlg.FileName))
            await Guard(() => OpenProgramForMode(dlg.FileName));
    }

    async Task OpenProgramForMode(string path)
    {
        if (string.Equals(Path.GetExtension(path), ".fmrec", StringComparison.OrdinalIgnoreCase))
        {
            if (!_production) throw new InvalidOperationException("多模板型号识别方案请在连续测量模式打开，或通过菜单中的「多模板自动型号识别」编辑。");
            var plan = RecognitionStorage.Load(path); var display = RecognitionStorage.CreateDisplayProgram(plan);
            _recognitionModelCache.Clear();
            foreach (var entry in plan.Entries.Where(e => e.Enabled))
            {
                try
                {
                    var loadedModel = ProgramStorage.Load(entry.ProgramPath);
                    var key = string.IsNullOrWhiteSpace(entry.Name) ? loadedModel.Name : entry.Name;
                    _recognitionModelCache[key] = loadedModel;
                }
                catch { }
            }
            ClearHistory(); _copiedItemJson = null; _pasteCascade = 0; _program = display; _integrationPlan = null; _recognitionPlan = plan; _dirty = false; _setupProgramReady = false; _sampleLoaded = false; _setupImagePath = ""; _productionProgramReady = true;
            ClearInput($"多模板识别方案已就绪（{plan.Entries.Count(e => e.Enabled)} 个型号）。放置工件后点击「执行测量」。"); RefreshProgram(); SetMode(true);
            PublishCommSnapshot(0, markDone: false);
            if (!_diagnostic)
            {
                FeedSimulatorFromFirstEnabledProgram(plan.Entries.Where(e => e.Enabled).Select(e => e.ProgramPath));
                await ResumeLivePreviewForContinuousAsync();
            }
            return;
        }
        if (string.Equals(Path.GetExtension(path), ".fmint", StringComparison.OrdinalIgnoreCase))
        {
            if (!_production) throw new InvalidOperationException("整合方案请在主菜单的测量设定整合中编辑。");
            var plan = IntegrationStorage.Load(path); var display = IntegrationStorage.CreateDisplayProgram(plan);
            _recognitionModelCache.Clear();
            ClearHistory(); _copiedItemJson = null; _pasteCascade = 0; _program = display; _integrationPlan = plan; _recognitionPlan = null; _dirty = false; _setupProgramReady = false; _sampleLoaded = false; _setupImagePath = ""; _productionProgramReady = true;
            ClearInput("整合方案已就绪。放置工件后点击「执行测量」。"); RefreshProgram(); SetMode(true);
            PublishCommSnapshot(0, markDone: false);
            if (!_diagnostic)
            {
                FeedSimulatorFromFirstEnabledProgram(plan.Entries.Where(e => e.Enabled).Select(e => e.ProgramPath));
                await ResumeLivePreviewForContinuousAsync();
            }
            return;
        }
        var p = await _engine.LoadProgramAsync(path);
        if (p.Items.Count == 0) throw new InvalidDataException("所选程序没有测量项目，请先在测量设定中完成程序。");
        if (p.Template.Enabled && !File.Exists(p.Template.ModelPath)) throw new FileNotFoundException("程序定位模型不存在，请恢复同名.assets资源文件夹。");
        var hasCadOffline = p.CadOverlay is { Enabled: true } && File.Exists(p.CadOverlay.DxfPath);
        if (!_production && !File.Exists(p.ReferenceImagePath) && !hasCadOffline)
            throw new FileNotFoundException("程序参考图像不存在，请恢复同名.assets资源文件夹。");
        (ImageInfo Info, BitmapImage Bitmap)? decoded = null;
        var openRefPath = p.ReferenceImagePath;
        if (!_production && File.Exists(openRefPath)) decoded = await DecodeImage(openRefPath);
        _recognitionModelCache.Clear();
        await _engine.ReleaseMemoryCacheAsync(keepSharedMode: true);
        ClearHistory(); _copiedItemJson = null; _pasteCascade = 0; _integrationPlan = null; _recognitionPlan = null; _program = p; _dirty = false; _setupProgramReady = !_production; _sampleLoaded = false; _setupImagePath = ""; _productionProgramReady = _production;
        ClearInput(_production ? "程序已选定 · 放置工件后点击下方「执行测量」或按 F5。" : "程序已打开，尚未执行试测。"); RefreshProgram(); SetMode(_production);
        if (decoded is { } prepared) CommitImage(openRefPath, prepared.Info, prepared.Bitmap);
        else if (!_production && hasCadOffline) SetStageViewMode(StageViewMode.Dxf, syncInspector: false);
        RecordRecentProgram(path);
        PublishCommSnapshot(0, markDone: false);
        if (_production)
        {
            PopulateProdProgramCombo();
            if (!_diagnostic)
            {
                FeedSimulatorFromFile(p.ReferenceImagePath);
                await ResumeLivePreviewForContinuousAsync();
            }
        }
        Status(_production ? "程序已选定，放置工件后点击「执行测量」或按 F5。" : "程序已打开；需要时主动执行设定试测。");
    }

    async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || _singleMode) return;
        if (ProgramNameBox is not null && !string.IsNullOrWhiteSpace(ProgramNameBox.Text) && _program.Name != ProgramNameBox.Text.Trim())
        {
            CaptureUndo();
            _program.Name = ProgramNameBox.Text.Trim();
            _dirty = true;
        }
        if (!await TryApplySelectedPaneEditsAsync(onlyIfDirty: true)) return;
        var hasRefOrCad = File.Exists(_program.ReferenceImagePath) ||
            (_program.Template.Enabled && _program.CadOverlay.Enabled && File.Exists(_program.CadOverlay.DxfPath));
        if (_program.Items.Count == 0 || !hasRefOrCad) { Status("请先选择参考图像（或导入 DXF 模板）并添加测量项目，再保存程序。"); return; }
        var isExplicitSaveAs = ReferenceEquals(sender, MenuSaveAsProg);
        var samplesRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "samples"));
        var hasWritableExistingPath = !string.IsNullOrWhiteSpace(_program.FilePath)
            && File.Exists(_program.FilePath)
            && !Path.GetFullPath(_program.FilePath).StartsWith(samplesRoot, StringComparison.OrdinalIgnoreCase);
        var isOverwriteExisting = !isExplicitSaveAs && hasWritableExistingPath;
        MeasurementProgram? confirmedDraft = null;
        if (!_diagnostic && !isOverwriteExisting)
        {
            confirmedDraft = ProgramStorage.Snapshot(_program);
            confirmedDraft.FilePath = _program.FilePath;
            var confirmImg = IsOnSetupReferenceImage() ? CanvasView.ImageSource : null;
            var confirmWin = new ConfirmSaveProgramWindow(confirmedDraft, confirmImg) { Owner = this };
            if (confirmWin.ShowDialog() != true) return;
        }
        else if (!_program.Template.Enabled && !_diagnostic && UiDialog.Show(this, "尚未注册定位图样。保存后只能作固定位置测量，是否继续？", "未注册图样", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (isOverwriteExisting)
        {
            await Guard(() => SaveProgramAt(_program.FilePath));
            return;
        }
        Directory.CreateDirectory(_dataDir);
        var saveName = confirmedDraft?.Name ?? _program.Name;
        var d = new SaveFileDialog { Title = "保存测量设定程序", Filter = "测量程序|*.fmprog", FileName = SafeFileName(saveName) + ".fmprog", InitialDirectory = _dataDir };
        if (_program.FilePath.Length > 0) { d.FileName = Path.GetFileName(_program.FilePath); d.InitialDirectory = Path.GetDirectoryName(_program.FilePath); }
        if (d.ShowDialog(this) != true) return;
        if (confirmedDraft is not null)
        {
            CaptureUndo();
            _program.Name = confirmedDraft.Name;
            _program.Template.Enabled = confirmedDraft.Template.Enabled;
            _program.EnableBurrNotchCheck = confirmedDraft.EnableBurrNotchCheck;
            _program.LengthDecimals = confirmedDraft.LengthDecimals;
            _program.AngleDecimals = confirmedDraft.AngleDecimals;
            _program.AverageCount = confirmedDraft.AverageCount;
            _program.AutoSaveCsvPath = confirmedDraft.AutoSaveCsvPath;
            _program.ShowPositioningGuide = confirmedDraft.ShowPositioningGuide;
            _program.AutoTriggerOnWorkpiece = confirmedDraft.AutoTriggerOnWorkpiece;
            RefreshProgram();
        }
        await Guard(() => SaveProgramAt(d.FileName));
    }

    async Task SaveProgramAt(string path)
    {
        var oldRef = _program.ReferenceImagePath;
        var oldModel = _program.Template.ModelPath;
        var oldDxf = _program.CadOverlay.DxfPath;
        var wasOnRef = !string.IsNullOrWhiteSpace(_setupImagePath) &&
            (string.IsNullOrWhiteSpace(oldRef) ||
             Path.GetFullPath(_setupImagePath).Equals(Path.GetFullPath(oldRef), StringComparison.OrdinalIgnoreCase));

        await _engine.SaveProgramAsync(_program, path);
        _dirty = false;

        if (wasOnRef && !string.IsNullOrWhiteSpace(_program.ReferenceImagePath) && File.Exists(_program.ReferenceImagePath))
        {
            _imagePath = _program.ReferenceImagePath;
            _setupImagePath = _program.ReferenceImagePath;
            ImageTitle.Text = Path.GetFileName(_imagePath);
        }

        var replacements = new[]
        {
            (oldRef, _program.ReferenceImagePath),
            (oldModel, _program.Template.ModelPath),
            (oldDxf, _program.CadOverlay.DxfPath)
        };
        RewriteStackAssetPaths(_undoStack, replacements);
        RewriteStackAssetPaths(_redoStack, replacements);

        RecordRecentProgram(path);
        AccessGuard.Log(_dataDir, "保存测量程序", $"{_program.Name} ({_program.Items.Count} 项) -> {path}");
        RefreshProgram();
        RefreshOverlays();
        Status("测量设定程序和资源已保存，可进入连续测量选择该程序。");
    }

    private void FeedSimulatorFromFirstEnabledProgram(IEnumerable<string> programPaths)
    {
        foreach (var progPath in programPaths)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(progPath) || !File.Exists(progPath)) continue;
                var loaded = ProgramStorage.Load(progPath);
                if (!string.IsNullOrWhiteSpace(loaded.ReferenceImagePath) && File.Exists(loaded.ReferenceImagePath))
                {
                    FeedSimulatorFromFile(loaded.ReferenceImagePath);
                    if (string.IsNullOrWhiteSpace(_program.ReferenceImagePath))
                        _program.ReferenceImagePath = loaded.ReferenceImagePath;
                    return;
                }
            }
            catch { }
        }
    }

    void RecordRecentProgram(string path)
    {
        if (_diagnostic || string.IsNullOrWhiteSpace(path)) return;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".fmprog" or ".fmint" or ".fmrec")) return;
        try
        {
            var full = Path.GetFullPath(path);
            var settings = LocalSettingsStore.Load();
            settings.RecentPrograms.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
            settings.RecentPrograms.Insert(0, full);
            if (settings.RecentPrograms.Count > 12) settings.RecentPrograms = settings.RecentPrograms.Take(12).ToList();
            LocalSettingsStore.Save(settings);
        }
        catch { }
    }

    static string SafeFileName(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _lastRun == null) { Status("请先执行一次测量。"); return; }
        var d = new SaveFileDialog { Title = "导出本次测量结果", Filter = "CSV 文件|*.csv", FileName = "测量结果-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".csv" };
        if (d.ShowDialog(this) == true) { WriteCsv(_lastRun, d.FileName, _options.CsvDelimiter, _options.CsvExportColumns); Status("已导出 CSV：" + d.FileName); }
    }

    static string BuildCsvStem(RunResult result, string? pattern)
    {
        var pat = string.IsNullOrWhiteSpace(pattern) ? "{Program}_{Date}_{Time}" : pattern.Trim();
        var now = DateTime.Now;
        var raw = pat
            .Replace("{Program}", string.IsNullOrWhiteSpace(result.ProgramName) ? "Program" : result.ProgramName, StringComparison.OrdinalIgnoreCase)
            .Replace("{Date}", now.ToString("yyyyMMdd"), StringComparison.OrdinalIgnoreCase)
            .Replace("{Time}", now.ToString("HHmmss-fff"), StringComparison.OrdinalIgnoreCase)
            .Replace("{Lot}", result.LotNumber ?? "", StringComparison.OrdinalIgnoreCase)
            .Replace("{Serial}", result.SerialNumber ?? "", StringComparison.OrdinalIgnoreCase);
        var safe = SafeFileName(raw).Trim('_', '-', ' ');
        if (string.IsNullOrWhiteSpace(safe)) safe = now.ToString("HHmmss-fff");
        return safe + "-" + Guid.NewGuid().ToString("N")[..4];
    }

    static void WriteCsv(RunResult result, string path, string delimiter = ",", IReadOnlyList<string>? selectedColumns = null)
    {
        var sep = delimiter is "," or "\t" or ";" ? delimiter : ",";
        static string Cell(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        var useCustom = selectedColumns is { Count: > 0 };
        bool HasCol(params string[] keys) => !useCustom || keys.Any(k => selectedColumns!.Contains(k, StringComparer.OrdinalIgnoreCase));
        var header = new List<string> { "时间", "程序", "图像", "批号", "串行计数", "担当者" };
        if (HasCol("Name")) header.Add("项目");
        if (HasCol("Value")) header.Add("测量值");
        if (HasCol("Unit")) header.Add("单位");
        if (HasCol("Nominal")) header.Add("设计值");
        if (HasCol("Lower", "LowerLimit")) header.Add("下限");
        if (HasCol("Upper", "UpperLimit")) header.Add("上限");
        if (HasCol("Verdict")) header.Add("判定");
        if (HasCol("DatumXY")) { header.Add("基准X"); header.Add("基准Y"); }
        if (HasCol("Method", "EvaluationMethod")) header.Add("说明");
        var b = new StringBuilder(string.Join(sep, header) + "\r\n");
        void AppendRow(string itemName, ItemResult i)
        {
            var cols = new List<string?> { result.Timestamp.ToString("O"), result.ProgramName, result.ImagePath, result.LotNumber, result.SerialNumber, result.OperatorName };
            if (HasCol("Name")) cols.Add(itemName);
            if (HasCol("Value")) cols.Add(i.Value?.ToString("G17", CultureInfo.InvariantCulture) ?? "");
            if (HasCol("Unit")) cols.Add(i.Unit);
            if (HasCol("Nominal")) cols.Add(i.Nominal.ToString("G17", CultureInfo.InvariantCulture));
            if (HasCol("Lower", "LowerLimit")) cols.Add(i.HasLowerLimit ? i.LowerLimit.ToString("G17", CultureInfo.InvariantCulture) : "");
            if (HasCol("Upper", "UpperLimit")) cols.Add(i.HasUpperLimit ? i.UpperLimit.ToString("G17", CultureInfo.InvariantCulture) : "");
            if (HasCol("Verdict")) cols.Add(i.IsWarning ? "警告OK" : i.Verdict);
            if (HasCol("DatumXY")) { cols.Add(i.DatumX?.ToString("G17", CultureInfo.InvariantCulture) ?? ""); cols.Add(i.DatumY?.ToString("G17", CultureInfo.InvariantCulture) ?? ""); }
            if (HasCol("Method", "EvaluationMethod")) cols.Add(i.Message);
            b.AppendLine(string.Join(sep, cols.Select(Cell)));
        }
        if (result.Workpieces.Count > 1)
        {
            foreach (var wp in result.Workpieces)
                foreach (var i in wp.Items) AppendRow($"[工件#{wp.Index}] {i.Name}", i);
        }
        else
        {
            foreach (var i in result.Items) AppendRow(i.Name, i);
        }
        File.WriteAllText(path, b.ToString(), new UTF8Encoding(true));
    }

    void CopyItem_Click(object sender, RoutedEventArgs e) => CopySelectedItem();
    void PasteItem_Click(object sender, RoutedEventArgs e) => PasteCopiedItem();
    void Duplicate_Click(object sender, RoutedEventArgs e) => DuplicateSelectedItem();

    internal bool CopySelectedItem()
    {
        if (_busy || _production || Selected is not { } src) return false;
        _copiedItemJson = JsonSerializer.Serialize(src, ProgramStorage.JsonOptions);
        _pasteCascade = 0;
        Status($"已复制「{src.Name}」（按 Ctrl+V 或右键粘贴）。");
        return true;
    }

    internal MeasurementItem? PasteCopiedItem()
    {
        if (_busy || _production || !_setupProgramReady || string.IsNullOrEmpty(_copiedItemJson)) return null;
        var copy = JsonSerializer.Deserialize<MeasurementItem>(_copiedItemJson, ProgramStorage.JsonOptions);
        if (copy is null) return null;
        CaptureUndo();
        _pasteCascade++;
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = copy.Name + (_pasteCascade == 1 ? " 副本" : $" 副本{_pasteCascade}");
        if (MeasurementCatalog.IsDirect(copy.Kind))
        {
            var maxW = CanvasView.ImageSource?.PixelWidth ?? 10000;
            var maxH = CanvasView.ImageSource?.PixelHeight ?? 10000;
            var shift = 16.0 * _pasteCascade;
            double dx, dy;
            if (copy.Kind is MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.CircularPitch or MeasurementKind.PeakCircle)
            {
                var nx = Math.Clamp(copy.Roi.CenterX + shift, copy.Roi.Radius + 4, Math.Max(copy.Roi.Radius + 4, maxW - copy.Roi.Radius - 4));
                var ny = Math.Clamp(copy.Roi.CenterY + shift, copy.Roi.Radius + 4, Math.Max(copy.Roi.Radius + 4, maxH - copy.Roi.Radius - 4));
                dx = nx - copy.Roi.CenterX; dy = ny - copy.Roi.CenterY;
                copy.Roi.CenterX = nx; copy.Roi.CenterY = ny;
            }
            else
            {
                var nx1 = Math.Clamp(copy.Roi.X1 + shift, 4, maxW - 4);
                var ny1 = Math.Clamp(copy.Roi.Y1 + shift, 4, maxH - 4);
                dx = nx1 - copy.Roi.X1; dy = ny1 - copy.Roi.Y1;
                copy.Roi.X1 = nx1; copy.Roi.Y1 = ny1;
                copy.Roi.X2 = Math.Clamp(copy.Roi.X2 + dx, 4, maxW - 4);
                copy.Roi.Y2 = Math.Clamp(copy.Roi.Y2 + dy, 4, maxH - 4);
            }
            foreach (var mask in copy.Masks)
            {
                mask.X1 = Math.Clamp(mask.X1 + dx, 0, maxW);
                mask.Y1 = Math.Clamp(mask.Y1 + dy, 0, maxH);
                mask.X2 = Math.Clamp(mask.X2 + dx, 0, maxW);
                mask.Y2 = Math.Clamp(mask.Y2 + dy, 0, maxH);
            }
        }
        _program.Items.Add(copy);
        Changed($"已粘贴「{copy.Name}」，可直接拖拽调整位置。");
        SelectItem(copy.Id);
        _ = AutoMeasureAfterInteractiveEditAsync();
        return copy;
    }

    internal MeasurementItem? DuplicateSelectedItem()
    {
        if (_busy || _production || Selected is not { } src) return null;
        CaptureUndo();
        var copy = JsonSerializer.Deserialize<MeasurementItem>(JsonSerializer.Serialize(src, ProgramStorage.JsonOptions), ProgramStorage.JsonOptions)!;
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = src.Name + " 副本";
        if (MeasurementCatalog.IsDirect(copy.Kind))
        {
            var maxW = CanvasView.ImageSource?.PixelWidth ?? 10000;
            var maxH = CanvasView.ImageSource?.PixelHeight ?? 10000;
            const double shift = 14;
            double dx, dy;
            if (copy.Kind is MeasurementKind.Circle or MeasurementKind.Arc or MeasurementKind.CircularPitch or MeasurementKind.PeakCircle)
            {
                var nx = Math.Clamp(copy.Roi.CenterX + shift, copy.Roi.Radius + 4, Math.Max(copy.Roi.Radius + 4, maxW - copy.Roi.Radius - 4));
                var ny = Math.Clamp(copy.Roi.CenterY + shift, copy.Roi.Radius + 4, Math.Max(copy.Roi.Radius + 4, maxH - copy.Roi.Radius - 4));
                dx = nx - copy.Roi.CenterX; dy = ny - copy.Roi.CenterY;
                copy.Roi.CenterX = nx; copy.Roi.CenterY = ny;
            }
            else
            {
                var nx1 = Math.Clamp(copy.Roi.X1 + shift, 4, maxW - 4);
                var ny1 = Math.Clamp(copy.Roi.Y1 + shift, 4, maxH - 4);
                dx = nx1 - copy.Roi.X1; dy = ny1 - copy.Roi.Y1;
                copy.Roi.X1 = nx1; copy.Roi.Y1 = ny1;
                copy.Roi.X2 = Math.Clamp(copy.Roi.X2 + dx, 4, maxW - 4);
                copy.Roi.Y2 = Math.Clamp(copy.Roi.Y2 + dy, 4, maxH - 4);
            }
            foreach (var mask in copy.Masks)
            {
                mask.X1 = Math.Clamp(mask.X1 + dx, 0, maxW);
                mask.Y1 = Math.Clamp(mask.Y1 + dy, 0, maxH);
                mask.X2 = Math.Clamp(mask.X2 + dx, 0, maxW);
                mask.Y2 = Math.Clamp(mask.Y2 + dy, 0, maxH);
            }
        }
        _program.Items.Add(copy);
        Changed($"已复制项目「{copy.Name}」，可直接拖动调整位置。");
        SelectItem(copy.Id);
        _ = AutoMeasureAfterInteractiveEditAsync();
        return copy;
    }

    void ExportAnnotatedImage_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || CanvasView.ImageSource == null) { Status("当前画面没有可导出的图像。"); return; }
        var d = new SaveFileDialog { Title = "导出当前带标注画面 PNG", Filter = "PNG 图像|*.png", FileName = "标注结果-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png" };
        if (d.ShowDialog(this) == true)
        {
            try { ExportCanvasPng(d.FileName); Status("已导出带标注画面：" + d.FileName); }
            catch (Exception ex) { Status("导出标注画面失败：" + ex.Message); }
        }
    }

    internal void ExportCanvasPng(string path)
    {
        CanvasView.UpdateLayout();
        var w = Math.Max(640, (int)Math.Ceiling(CanvasView.ActualWidth));
        var h = Math.Max(480, (int)Math.Ceiling(CanvasView.ActualHeight));
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(CanvasView);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    async void BatchInspect_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_production || !_productionProgramReady) { Status("请先进入连续测量并选择设定程序，再执行批量检图。"); return; }
        var d = new OpenFileDialog { Title = "选择多张待测图像（将按顺序连续执行测量与记录）", Filter = "图像文件|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff|所有文件|*.*", Multiselect = true };
        if (_imagePath.Length > 0) d.InitialDirectory = Path.GetDirectoryName(_imagePath);
        if (d.ShowDialog(this) != true || d.FileNames.Length == 0) return;
        await Guard(() => RunBatchInspectionAsync(d.FileNames));
    }

    internal async Task<(int Total, int Ok, int Ng, int Failed)> RunBatchInspectionAsync(IReadOnlyList<string> imagePaths)
    {
        if (!_production || !_productionProgramReady) throw new InvalidOperationException("批量检图需要在连续测量模式下先选择程序。");
        if (imagePaths.Count == 0) return (0, 0, 0, 0);
        int ok = 0, ng = 0, fail = 0;
        for (var idx = 0; idx < imagePaths.Count; idx++)
        {
            var imgPath = imagePaths[idx];
            if (_awaitingNext) NextCycle();
            Status($"批量检图 {idx + 1}/{imagePaths.Count}：{Path.GetFileName(imgPath)}…");
            await LoadImage(imgPath);
            await Measure(suppressInteractivePrompts: true);
            if (_lastRun?.Verdict == "OK") ok++;
            else if (_lastRun?.Verdict == "NG") ng++;
            else fail++;
        }
        Status($"批量检图完成：共 {imagePaths.Count} 张 · OK {ok} / NG {ng} / 未测出 {fail}");
        return (imagePaths.Count, ok, ng, fail);
    }

    async void Calibration_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || !_setupProgramReady) return;
        var activeMode = _hardware?.Camera.LensMode ?? _program.Illumination.LensMode;
        var dialog = new CalibrationWindow(
            _program.Calibration,
            CanvasView.ImageSource?.PixelWidth ?? 0,
            CanvasView.ImageSource?.PixelHeight ?? 0,
            _engine,
            activeMode,
            latestRun: _lastRun)
        { Owner = this };
        var accepted = dialog.ShowDialog() == true;
        if (dialog.MachineDefaultChanged && !_usesIsolatedOptions)
        {
            try { _options = LocalSettingsStore.Load(); } catch { }
        }
        if (accepted) await Guard(async () =>
        {
            await _engine.ValidateCalibrationAsync(dialog.Settings);
            CaptureUndo();
            _program.Calibration = dialog.Settings;
            AccessGuard.Log(_dataDir, "应用标定配置", $"{dialog.Settings.Method} · {dialog.Settings.Unit} · {dialog.Settings.Description}");
            Changed("标定配置已验证并应用。请按新单位复核所有设计值和公差。");
            _ = AutoMeasureAfterInteractiveEditAsync();
        });
    }

    void LayerManager_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || !_setupProgramReady) return;
        var before = JsonSerializer.Serialize(_program, ProgramStorage.JsonOptions);
        var currentCond = BuildCurrentLayerCondition();
        var dlg = new LayerManagerWindow(_program, currentCond) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        _undoStack.Push(before); _redoStack.Clear();
        if (!_singleMode) _dirty = true;
        RefreshProgram();
        UpdateControls();
        Status($"图层设置已更新（当前隐藏图层：{_program.HiddenLayers.Count} 个）。");
    }

    async void CadImport_Click(object sender, RoutedEventArgs e) => await OpenCadImportAsync(forceDefaultTrainTemplate: false);

    internal async Task OpenCadImportAsync(bool forceDefaultTrainTemplate, string? initialDxfPath = null)
    {
        if (_busy || _production || !_setupProgramReady) return;
        var hasPhoto = !string.IsNullOrWhiteSpace(_setupImagePath) && File.Exists(_setupImagePath);
        var w = CanvasView.ImageSource?.PixelWidth ?? (_program.Calibration.ImageWidth > 0 ? _program.Calibration.ImageWidth : 1280);
        var h = CanvasView.ImageSource?.PixelHeight ?? (_program.Calibration.ImageHeight > 0 ? _program.Calibration.ImageHeight : 960);
        var defaultTrain = forceDefaultTrainTemplate || string.Equals(_program.Template.SourceKind, "dxf", StringComparison.OrdinalIgnoreCase);
        var dlg = new CadImportWindow(
            _program.CadOverlay, CanvasView.ImageSource, w, h,
            _program.Items, _program.Calibration, _engine,
            hasPhoto ? _setupImagePath : null, defaultTrain, initialDxfPath)
        { Owner = this };
        if (dlg.ShowDialog() != true) return;
        await ApplyCadImportResultAsync(dlg.Settings, dlg.GeneratedItems, dlg.TrainTemplateRequested, w, h);
    }

    internal async Task ApplyCadImportResultAsync(
        CadOverlaySettings settings,
        List<MeasurementItem> generatedItems,
        bool trainTemplate,
        int canvasWidth = 1280,
        int canvasHeight = 960)
    {
        CaptureUndo();
        _lastRun = null;
        _cachedCadDoc = null;
        _cachedCadDocPath = "";
        _cachedCadDocTicks = 0;
        _program.CadOverlay = settings;
        if (!settings.Enabled && string.Equals(_program.Template.SourceKind, "dxf", StringComparison.OrdinalIgnoreCase))
            _program.Template.SourceKind = "image";
        if (generatedItems.Count > 0) _program.Items.AddRange(generatedItems);
        if (!_singleMode) _dirty = true;

        if (settings.Enabled && !string.IsNullOrWhiteSpace(settings.DxfPath) && File.Exists(settings.DxfPath))
        {
            // Preload complex DXF (SPLINE / ELLIPSE / INSERT / bulge) into cache for CanvasView
            try
            {
                var full = Path.GetFullPath(settings.DxfPath);
                _cachedCadDoc = await _engine.LoadDxfDocumentAsync(full);
                _cachedCadDocPath = full;
                _cachedCadDocTicks = File.GetLastWriteTimeUtc(full).Ticks;
            }
            catch { }

            var hasPhoto = !string.IsNullOrWhiteSpace(_setupImagePath) && File.Exists(_setupImagePath);

            if (trainTemplate)
            {
                CadTemplateTrainResult? trainRes = null;
                await Guard(async () =>
                {
                    trainRes = await _engine.TrainTemplateFromDxfAsync(
                        _program, settings.DxfPath, settings,
                        hasPhoto ? _setupImagePath : null);
                });
                AccessGuard.Log(_dataDir, "CAD(DXF)图纸叠加与模板注册",
                    $"{Path.GetFileName(settings.DxfPath)} (生成要素 {generatedItems.Count} 个，模板={(trainRes is not null ? "成功" : "失败")})");
                RefreshProgram();
                UpdateControls();
                if (!hasPhoto || !settings.IsAligned)
                    SetStageViewMode(StageViewMode.Dxf, syncInspector: false);
                if (trainRes is not null)
                {
                    var genNote = generatedItems.Count > 0 ? $"，并生成 {generatedItems.Count} 个要素" : "";
                    Status(trainRes.Message + genNote + "。");
                }
                if (hasPhoto && settings.IsAligned && generatedItems.Count > 0) _ = AutoMeasureAfterInteractiveEditAsync();
                return;
            }
        }

        AccessGuard.Log(_dataDir, "CAD(DXF)图纸叠加", settings.Enabled ? $"{Path.GetFileName(settings.DxfPath)} (生成要素 {generatedItems.Count} 个)" : "清除 CAD 叠加");
        RefreshProgram();
        UpdateControls();
        var hasLoadedPhoto = !string.IsNullOrWhiteSpace(_setupImagePath) && File.Exists(_setupImagePath);
        if (settings.Enabled && (!hasLoadedPhoto || !settings.IsAligned))
            SetStageViewMode(StageViewMode.Dxf, syncInspector: false);
        else if (!settings.Enabled && _stageViewMode == StageViewMode.Dxf)
            SetStageViewMode(StageViewMode.Photo, syncInspector: false);
        Status(settings.Enabled
            ? (settings.IsAligned && hasLoadedPhoto
                ? $"已对齐并叠加 CAD 图纸：{Path.GetFileName(settings.DxfPath)}"
                : $"已载入独立 DXF 图纸：{Path.GetFileName(settings.DxfPath)}（可在「DXF 图纸」独立查看，或对齐/匹配后叠加至原图）")
              + (generatedItems.Count > 0 ? $"，并自动生成 {generatedItems.Count} 个要素。" : "。")
            : "已清除 CAD 图纸叠加。");
        if (hasLoadedPhoto && settings.IsAligned && generatedItems.Count > 0) _ = AutoMeasureAfterInteractiveEditAsync();
    }

    private async Task<string> SynthesizeCadBlueprintImageAsync(CadOverlaySettings cad, int width, int height)
    {
        width = Math.Clamp(width, 320, 4096);
        height = Math.Clamp(height, 240, 4096);
        var doc = await _engine.LoadDxfDocumentAsync(cad.DxfPath);
        var shapes = CadImportWindow.ToCanvasShapes(doc, cad);

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Hex("#101824"), null, new Rect(0, 0, width, height));
            var gridPen = new Pen(Hex("#1A2638"), 1.0);
            gridPen.Freeze();
            for (var x = 0; x <= width; x += 64)
                dc.DrawLine(gridPen, new Point(x, 0), new Point(x, height));
            for (var y = 0; y <= height; y += 64)
                dc.DrawLine(gridPen, new Point(0, y), new Point(width, y));

            var linePen = new Pen(Hex("#E2EDF8"), 2.0) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            linePen.Freeze();
            foreach (var shape in shapes)
            {
                var k = shape.Kind.ToLowerInvariant();
                if (k == "line")
                    dc.DrawLine(linePen, new Point(shape.X1, shape.Y1), new Point(shape.X2, shape.Y2));
                else if (k == "circle")
                {
                    var r = double.Hypot(shape.X2 - shape.X1, shape.Y2 - shape.Y1);
                    if (r > 0.5) dc.DrawEllipse(null, linePen, new Point(shape.X1, shape.Y1), r, r);
                }
                else if (k == "arc" && shape.ArcStart is double st && shape.ArcEnd is double en)
                {
                    var r = double.Hypot(shape.X2 - shape.X1, shape.Y2 - shape.Y1);
                    if (r > 0.5)
                    {
                        var span = en - st;
                        while (span <= 0) span += 360;
                        var steps = Math.Max(12, (int)Math.Ceiling(span / 3));
                        var geom = new StreamGeometry();
                        using (var ctx = geom.Open())
                        {
                            for (var i = 0; i <= steps; i++)
                            {
                                var ang = (st + span * i / steps) * Math.PI / 180.0;
                                var pt = new Point(shape.X1 + r * Math.Cos(ang), shape.Y1 - r * Math.Sin(ang));
                                if (i == 0) ctx.BeginFigure(pt, false, false);
                                else ctx.LineTo(pt, true, false);
                            }
                        }
                        geom.Freeze();
                        dc.DrawGeometry(null, linePen, geom);
                    }
                }
                else if (shape.Polyline is { Count: > 1 } poly)
                {
                    var geom = new StreamGeometry();
                    using (var ctx = geom.Open())
                    {
                        ctx.BeginFigure(poly[0], false, false);
                        for (var i = 1; i < poly.Count; i++) ctx.LineTo(poly[i], true, false);
                    }
                    geom.Freeze();
                    dc.DrawGeometry(null, linePen, geom);
                }
            }
        }

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();

        var dir = Path.Combine(Path.GetTempPath(), "FlashMeasure", "cad-blueprints");
        Directory.CreateDirectory(dir);
        var outPath = Path.Combine(dir, "cad-blueprint-" + Guid.NewGuid().ToString("N") + ".png");
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using (var fs = File.Create(outPath)) enc.Save(fs);
        return outPath;
    }

    async void OpenBarcodeSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_production) return;
        var win = new Window
        {
            Title = UiStrings.L("扫码枪切换程序 / 录入批次", "Barcode Switch Program / Lot"),
            Width = 430,
            Height = 165,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Owner = this
        };
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock
        {
            Text = UiStrings.L("请扫描条码或输入（支持 PROG:程序名|LOT:批号|SN:串行|OP:担当者）：", "Scan or enter barcode (PROG:name|LOT:lot|SN:0001|OP:user):"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });
        var box = new TextBox { Height = 28, FontSize = 12, Padding = new Thickness(6, 3, 6, 3) };
        panel.Children.Add(box);
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var ok = new Button { Content = UiStrings.L("确定", "OK"), Width = 78, Height = 28, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = UiStrings.L("取消", "Cancel"), Width = 78, Height = 28, IsCancel = true };
        ok.Click += (_, _) => win.DialogResult = true;
        btns.Children.Add(ok);
        btns.Children.Add(cancel);
        panel.Children.Add(btns);
        win.Content = panel;
        win.Loaded += (_, _) => box.Focus();
        if (win.ShowDialog() != true) return;
        var raw = box.Text.Trim();
        if (string.IsNullOrEmpty(raw)) return;
        await Guard(() => ProcessBarcodeInputAsync(raw));
    }

    /// <summary>Barcode scanner parser: supports "PROG:name|LOT:xxx|SN:001|OP:xxx" or plain lot/program name.</summary>
    internal async Task<bool> ProcessBarcodeInputAsync(string raw)
    {
        if (!_production) return false;
        string? progQuery = null, lot = null, sn = null, op = null;
        var tokens = raw.Split(['|', ';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var explicitProgRequested = false;
        foreach (var tok in tokens)
        {
            var colon = tok.IndexOf(':');
            if (colon > 0)
            {
                var k = tok[..colon].Trim().ToUpperInvariant();
                var v = tok[(colon + 1)..].Trim();
                if (k is "PROG" or "MODEL" or "P") { progQuery = v; explicitProgRequested = true; }
                else if (k is "LOT" or "L") lot = v;
                else if (k is "SN" or "SERIAL" or "S") sn = v;
                else if (k is "OP" or "USER") op = v;
            }
            else if (tokens.Length == 1)
            {
                progQuery = tok;
                lot = tok;
            }
        }

        var switchedProgram = false;
        var progNotFound = false;
        if (!string.IsNullOrWhiteSpace(progQuery))
        {
            var matched = FindProgramByBarcode(progQuery);
            if (matched is not null)
            {
                await OpenProgramForMode(matched);
                switchedProgram = true;
                if (tokens.Length == 1) lot = null; // Plain token matched a program name directly
            }
            else if (explicitProgRequested)
            {
                progNotFound = true;
            }
        }
        if (!string.IsNullOrWhiteSpace(lot)) LotNumberBox.Text = lot;
        if (!string.IsNullOrWhiteSpace(sn)) SerialCounterBox.Text = sn;
        if (!string.IsNullOrWhiteSpace(op)) OperatorBox.Text = op;

        var note = switchedProgram ? $"扫码切换程序 → {_program.Name}"
            : progNotFound ? $"警告：未找到与「{progQuery}」匹配的程序"
            : "扫码录入批次信息";
        if (!string.IsNullOrWhiteSpace(lot)) note += $" · 批号 {lot}";
        if (!string.IsNullOrWhiteSpace(sn)) note += $" · 串行 {sn}";
        Status(note);
        if (progNotFound && !_diagnostic)
            UiDialog.Show(this, $"条码指定的程序「{progQuery}」未在本机程序库或示例目录中找到，当前程序保持不变。", "扫码切程序未命中", MessageBoxButton.OK, MessageBoxImage.Warning);
        return switchedProgram;
    }

    private string? FindProgramByBarcode(string query)
    {
        var roots = new[] { _dataDir, Path.Combine(AppContext.BaseDirectory, "samples") }.Where(Directory.Exists);
        foreach (var dir in roots)
        {
            foreach (var ext in new[] { "*.fmrec", "*.fmprog", "*.fmint" })
            {
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(dir, ext, SearchOption.AllDirectories); }
                catch { continue; }
                foreach (var f in files)
                {
                    if (IsInsideAssetsDirectory(f)) continue;
                    var stem = Path.GetFileNameWithoutExtension(f);
                    if (string.Equals(stem, query, StringComparison.OrdinalIgnoreCase) || stem.Contains(query, StringComparison.OrdinalIgnoreCase))
                        return f;
                }
            }
        }
        return null;
    }

    async void ModelRecognition_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _singleMode || _production) return;
        if (!_diagnostic && !AccessGuard.EnsureSettingsAccess(this)) return;
        var editor = new ModelRecognitionWindow { Owner = this };
        if (editor.ShowDialog() == true && File.Exists(editor.SelectedPlanPath))
        {
            if (!_production && !CanDiscard()) return;
            PrepareProduction();
            await Guard(() => OpenProgramForMode(editor.SelectedPlanPath));
        }
    }

    async void Demo_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _production || !CanDiscard()) return; var picker = new SampleWindow { Owner = this }; if (picker.ShowDialog() != true) return;
        if (_singleMode) { _sampleName = picker.SelectedSample; _sampleLoaded = true; await Guard(() => LoadImage(ExampleImagePath("reference.png"))); }
        else await Guard(() => LoadDemoFrom(picker.SelectedSample));
    }

    void SingleReport_Click(object sender, RoutedEventArgs e)
    {
        if (_lastRun is null || _lastRun.Items.Count == 0) { Status("当前尚无有效测量项目结果，无法生成单品报告。"); return; }
        var opts = new SingleReportOptions
        {
            Language = UiStrings.CurrentLanguage,
            Title = UiStrings.T(_singleMode ? "report.title.single" : _production ? "report.title.continuous" : "report.title.setup"),
            ImageCaption = UiStrings.T("report.caption.annotated"),
            CompanyName = _options.DefaultCompanyName,
            LotNumber = _lastRun.LotNumber,
            SerialNumber = _lastRun.SerialNumber,
            OperatorName = string.IsNullOrEmpty(_lastRun.OperatorName) ? _options.DefaultOperatorName : _lastRun.OperatorName,
            LengthDecimals = _options.LengthDecimals
        };
        new ReportWindow(_lastRun, opts, _program) { Owner = this }.ShowDialog();
    }

    string ExampleImagePath(string name)
    {
        var folder = _sampleName switch { "local-fixtures/plate-tools" => "local-fixtures/plate-ref", "local-fixtures/leads-pitch" => "local-fixtures/leads-profile", _ => _sampleName };
        if (folder == "local-fixtures/leads-profile" && name == "reference.png") name = "leads.png";
        return Path.Combine(AppContext.BaseDirectory, "samples", folder, name);
    }

    async Task LoadSampleImage(string name) { if (_busy) return; await Guard(() => LoadImage(ExampleImagePath(name))); }
    async void SampleReference_Click(object sender, RoutedEventArgs e) => await LoadSampleImage("reference.png");
    async void SampleRotated_Click(object sender, RoutedEventArgs e) => await LoadSampleImage("rotated-known.png");
    async void SampleScene_Click(object sender, RoutedEventArgs e) => await LoadSampleImage(_sampleName == "stamped-part" ? "scene.png" : "real-repositioned.png");
    async void SampleFailure_Click(object sender, RoutedEventArgs e) => await LoadSampleImage("no-workpiece.png");
    Task LoadDemo() => LoadDemoFrom(_sampleName);

    async Task LoadDemoFrom(string sampleName)
    {
        var sample = Path.Combine(AppContext.BaseDirectory, "samples", sampleName);
        var path = Path.Combine(sample, "demo.fmprog");
        if (!File.Exists(path)) throw new InvalidOperationException("示例程序不存在，请恢复完整Release样例目录。");
        var candidate = await _engine.LoadProgramAsync(path);
        if (candidate.Template.Enabled && !File.Exists(candidate.Template.ModelPath)) throw new FileNotFoundException("示例定位模型不存在。");
        var prepared = await DecodeImage(candidate.ReferenceImagePath);
        ClearHistory(); _integrationPlan = null; _recognitionPlan = null; _program = candidate; _sampleName = sampleName; _program.FilePath = ""; _dirty = false; _lastRun = null; _setupProgramReady = true; _sampleLoaded = true; SetMode(false); RefreshProgram();
        CommitImage(_program.ReferenceImagePath, prepared.Info, prepared.Bitmap); ImageTitle.Text = _program.Name + " · 参考图";
        Status("示例已显式载入，尚未测量。请主动试测、保存，再进入连续测量选择程序。");
    }

    internal Task LoadExampleAsync(string name) => Guard(() => LoadDemoFrom(name));

}
