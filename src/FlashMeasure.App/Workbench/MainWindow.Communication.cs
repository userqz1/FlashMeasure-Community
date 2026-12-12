using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlashMeasure.Core;
using FlashMeasure.Core.Communication;

namespace FlashMeasure.App;

public partial class MainWindow : ICommunicationHost
{
    private IndustrialCommService? _commService;
    private int _commCycleSequence;
    private int _activeCommSlot;

    internal IndustrialCommService CommService => _commService ??= CreateCommService();

    private IndustrialCommService CreateCommService()
    {
        var svc = new IndustrialCommService(this, _options.Communication);
        svc.StateChanged += () => Dispatcher.BeginInvoke(UpdateCommIndicator);
        return svc;
    }

    private void InitializeIndustrialComm()
    {
        var svc = CommService;
        if (!_diagnostic && _options.Communication.AutoStart)
            svc.Start();
        UpdateCommIndicator();
    }

    private void DisposeIndustrialComm()
    {
        if (_commService is null) return;
        _commService.Dispose();
        _commService = null;
    }

    internal void UpdateCommIndicator()
    {
        if (CommIndicatorButton is null || CommIndicatorDot is null || CommIndicatorLabel is null) return;
        var svc = _commService;
        var running = svc?.IsRunning == true;
        CommIndicatorDot.Fill = running ? Hex("#16A34A") : Hex("#94A3B8");
        CommIndicatorLabel.Text = running ? "COMM ON" : "COMM OFF";
        CommIndicatorLabel.Foreground = running ? Hex("#14704E") : (Brush)FindResource("TextSecondary");

        if (running && svc is not null)
        {
            var active = new List<string>();
            if (svc.TcpRunning) active.Add($"TCP:{svc.Settings.TcpPort}");
            if (svc.ModbusRunning) active.Add($"Modbus:{svc.Settings.ModbusPort}");
            if (svc.HttpRunning) active.Add($"HTTP:{svc.Settings.HttpPort}");
            CommIndicatorButton.ToolTip = UiStrings.F("comm.indicator.running_tip", string.Join(" · ", active));
        }
        else
        {
            CommIndicatorButton.ToolTip = UiStrings.T("comm.indicator.stopped_tip");
        }
    }

    private void PublishCommSnapshot(int errorCode = 0, bool markDone = true)
    {
        if (_commService is null || !_commService.IsRunning) return;
        _commService.PublishSnapshot(BuildCommSnapshotOnUiThread(), errorCode, markDone);
    }

    private RemoteStatusSnapshot BuildCommSnapshotOnUiThread() => new()
    {
        Ready = !_busy && (_production ? _productionProgramReady : _setupProgramReady),
        Busy = _busy,
        Mode = _singleMode ? "single" : _production ? "continuous" : "setup",
        ProgramName = _program?.Name ?? "",
        ProgramPath = _program?.FilePath ?? "",
        ActiveSlot = _activeCommSlot,
        OkCount = _okCount,
        NgCount = _ngCount,
        LotNumber = LotNumberBox?.Text?.Trim() ?? "",
        SerialNumber = SerialCounterBox?.Text?.Trim() ?? "",
        OperatorName = OperatorBox?.Text?.Trim() ?? "",
        LastVerdict = _lastRun?.Verdict ?? "NONE",
        LastHasWarning = _lastRun?.HasWarning == true,
        LastElapsedMs = _lastRun?.ElapsedMilliseconds ?? 0,
        CycleSequence = _commCycleSequence,
        LastRun = _lastRun
    };

    void CommConfig_Click(object sender, RoutedEventArgs e)
    {
        if (!_diagnostic && !AccessGuard.EnsureSettingsAccess(this)) return;
        var dlg = new CommunicationSettingsWindow(CommService, _dataDir) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _options.Communication = dlg.ResultSettings.Clone();
            if (!_diagnostic)
            {
                try
                {
                    var st = LocalSettingsStore.Load();
                    st.Communication = _options.Communication.Clone();
                    LocalSettingsStore.Save(st);
                    AccessGuard.Log(_dataDir, "更新工业通信配置", $"Bind={_options.Communication.BindAddress}, TCP={_options.Communication.TcpPort}, Modbus={_options.Communication.ModbusPort}, HTTP={_options.Communication.HttpPort}");
                }
                catch { }
            }
            UpdateCommIndicator();
            Status(UiStrings.T("comm.status.saved"));
        }
    }

    // ===== ICommunicationHost Implementation (marshaled safely to WPF UI Dispatcher) =====

    Task<RemoteStatusSnapshot> ICommunicationHost.GetStatusAsync()
        => Dispatcher.InvokeAsync(BuildCommSnapshotOnUiThread).Task;

    async Task<RemoteCommandOutcome> ICommunicationHost.LoadProgramAsync(string programQueryOrPath, int? slotNumber)
    {
        var op = Dispatcher.InvokeAsync(async () =>
        {
            if (_busy) return RemoteCommandOutcome.Fail(1, "Instrument is busy.", BuildCommSnapshotOnUiThread());
            var resolved = ResolveProgramPathForComm(programQueryOrPath);
            if (resolved is null || !File.Exists(resolved))
                return RemoteCommandOutcome.Fail(2, $"Program not found: {programQueryOrPath}", BuildCommSnapshotOnUiThread());

            try
            {
                await RunHeadlessGuardedAsync(() => OpenProgramForMode(resolved));
                _activeCommSlot = slotNumber ?? CommService.Settings.ProgramSlots
                    .FirstOrDefault(s => string.Equals(s.ProgramPath, resolved, StringComparison.OrdinalIgnoreCase))?.SlotNumber ?? 0;
                var snap = BuildCommSnapshotOnUiThread();
                PublishCommSnapshot(0, markDone: false);
                if (!_diagnostic) AccessGuard.Log(_dataDir, "远程切换程序", $"{snap.ProgramName} (Slot={_activeCommSlot})");
                return RemoteCommandOutcome.Ok($"Loaded program: {snap.ProgramName}", snap);
            }
            catch (Exception ex)
            {
                return RemoteCommandOutcome.Fail(9, ex.Message, BuildCommSnapshotOnUiThread());
            }
        });
        return await await op;
    }

    async Task<RemoteCommandOutcome> ICommunicationHost.TriggerMeasureAsync(string? imagePath, bool captureCamera)
    {
        var op = Dispatcher.InvokeAsync(async () =>
        {
            if (_busy) return RemoteCommandOutcome.Fail(1, "Instrument is busy.", BuildCommSnapshotOnUiThread());
            if (_production && !_productionProgramReady)
                return RemoteCommandOutcome.Fail(2, "No active program loaded.", BuildCommSnapshotOnUiThread());
            if (!_production && !_setupProgramReady)
                return RemoteCommandOutcome.Fail(2, "No active program loaded.", BuildCommSnapshotOnUiThread());

            var errCode = 9;
            try
            {
                string? validatedImagePath = null;
                if (!string.IsNullOrWhiteSpace(imagePath))
                {
                    validatedImagePath = ResolveSandboxedCommReadPath(imagePath, allowSlotDirectories: false);
                    if (validatedImagePath is null)
                    {
                        errCode = 4;
                        return RemoteCommandOutcome.Fail(errCode, $"Image path rejected (outside allowed data/samples directory or unsafe path): {imagePath}", BuildCommSnapshotOnUiThread());
                    }
                    if (!File.Exists(validatedImagePath))
                    {
                        errCode = 3;
                        return RemoteCommandOutcome.Fail(errCode, $"Image file not found: {validatedImagePath}", BuildCommSnapshotOnUiThread());
                    }
                }

                await RunHeadlessGuardedAsync(async () =>
                {
                    if (_production && _awaitingNext) NextCycle();
                    _lastRun = null;

                    var needCameraGrab = captureCamera
                        || (_production && string.IsNullOrWhiteSpace(validatedImagePath) && string.IsNullOrWhiteSpace(_inspectionImagePath));

                    if (!string.IsNullOrWhiteSpace(validatedImagePath))
                    {
                        await LoadImage(validatedImagePath);
                    }
                    else if (needCameraGrab)
                    {
                        if (!Hardware.Camera.IsConnected)
                        {
                            if (captureCamera) await Hardware.ConnectAllAsync();
                            else
                            {
                                errCode = 3;
                                throw new InvalidOperationException("No image loaded and camera is not connected.");
                            }
                        }
                        if (_livePreviewActive) await StopLivePreviewAsync(restorePreviousStatic: false);
                        await Hardware.Lighting.ApplyRecipeAsync(_program.Illumination);
                        await Hardware.Camera.SetExposureAsync(_program.Illumination.ExposureMicroseconds, _program.Illumination.GainDb);
                        await Hardware.Camera.SetLensModeAsync(_program.Illumination.LensMode);
                        var frame = await Hardware.GrabFrameResilientAsync();
                        var captureDir = Path.Combine(_dataDir, "comm-captures");
                        Directory.CreateDirectory(captureDir);
                        var capPath = Path.Combine(captureDir, $"comm-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
                        var wb = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
                        wb.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.BgraPixels, frame.Stride, 0);
                        var enc = new PngBitmapEncoder();
                        enc.Frames.Add(BitmapFrame.Create(wb));
                        using (var fs = File.Create(capPath)) enc.Save(fs);
                        PruneRollingFiles(captureDir, 200);
                        await LoadImage(capPath, feedSimulator: false);
                        _lastCameraCapturedPath = capPath;
                        _lastImageFromLiveCamera = true;
                    }
                    else if (!_production && string.IsNullOrWhiteSpace(_setupImagePath))
                    {
                        errCode = 3;
                        throw new InvalidOperationException("No image loaded.");
                    }

                    await Measure(suppressInteractivePrompts: true);
                });

                if (_lastRun is null)
                    return RemoteCommandOutcome.Fail(9, "Measurement did not produce a result.", BuildCommSnapshotOnUiThread());

                var snap = BuildCommSnapshotOnUiThread();
                return RemoteCommandOutcome.Ok(_lastRun.Verdict, snap, _lastRun);
            }
            catch (Exception ex)
            {
                return RemoteCommandOutcome.Fail(errCode, ex.Message, BuildCommSnapshotOnUiThread());
            }
        });
        return await await op;
    }

    async Task<RemoteCommandOutcome> ICommunicationHost.SetMetadataAsync(string? lot, string? serial, string? opName)
    {
        return await Dispatcher.InvokeAsync(() =>
        {
            if (lot is not null) LotNumberBox.Text = lot.Trim();
            if (serial is not null) SerialCounterBox.Text = serial.Trim();
            if (opName is not null) OperatorBox.Text = opName.Trim();
            return RemoteCommandOutcome.Ok("Metadata updated.", BuildCommSnapshotOnUiThread());
        });
    }

    async Task<RemoteCommandOutcome> ICommunicationHost.SaveAnnotatedImageAsync(string outputPath)
    {
        return await Dispatcher.InvokeAsync(() =>
        {
            try
            {
                if (_lastRun is null && CanvasView.ImageSource is null)
                    return RemoteCommandOutcome.Fail(3, "No active image to export.", BuildCommSnapshotOnUiThread());
                var full = ResolveSandboxedCommWritePath(outputPath);
                if (full is null)
                    return RemoteCommandOutcome.Fail(4, "Output path rejected (must stay inside local data directory; UNC and '..' are disallowed).", BuildCommSnapshotOnUiThread());
                if (!full.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) full += ".png";
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                if (_lastRun is not null && AnnotatedReportRenderer.TryRender(_lastRun, _program, _options.LengthDecimals, out _, out var annPng) && annPng is { Length: > 0 })
                    File.WriteAllBytes(full, annPng);
                else if (CanvasView.ImageSource is not null)
                    ExportCanvasPng(full);
                else
                    return RemoteCommandOutcome.Fail(3, "No active image to export.", BuildCommSnapshotOnUiThread());
                return RemoteCommandOutcome.Ok("Saved annotated PNG.", BuildCommSnapshotOnUiThread(), savedPath: full);
            }
            catch (Exception ex)
            {
                return RemoteCommandOutcome.Fail(9, ex.Message, BuildCommSnapshotOnUiThread());
            }
        });
    }

    async Task<byte[]?> ICommunicationHost.GetLatestAnnotatedPngAsync()
    {
        return await Dispatcher.InvokeAsync(() =>
        {
            if (_lastRun is not null && AnnotatedReportRenderer.TryRender(_lastRun, _program, _options.LengthDecimals, out _, out var annPng) && annPng is { Length: > 0 })
                return annPng;
            if (CanvasView.ImageSource is null) return null;
            CanvasView.UpdateLayout();
            var w = Math.Max(640, (int)Math.Ceiling(CanvasView.ActualWidth));
            var h = Math.Max(480, (int)Math.Ceiling(CanvasView.ActualHeight));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(CanvasView);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        });
    }

    async Task<RemoteCommandOutcome> ICommunicationHost.ResetCountersAsync()
    {
        return await Dispatcher.InvokeAsync(() =>
        {
            _okCount = 0;
            _ngCount = 0;
            CountsText.Text = UiStrings.F("dyn.counts", 0, 0);
            var snap = BuildCommSnapshotOnUiThread();
            PublishCommSnapshot(0, markDone: false);
            if (!_diagnostic) AccessGuard.Log(_dataDir, "远程清零计数", "PLC/MES 触发计数清零");
            return RemoteCommandOutcome.Ok("Counters reset.", snap);
        });
    }

    Task<IReadOnlyList<string>> ICommunicationHost.ListLocalProgramsAsync()
    {
        var list = new List<string>();
        var roots = new[] { _dataDir, Path.Combine(AppContext.BaseDirectory, "samples") }.Where(Directory.Exists);
        foreach (var dir in roots)
        {
            foreach (var ext in new[] { "*.fmprog", "*.fmrec", "*.fmint" })
            {
                try
                {
                    list.AddRange(Directory.EnumerateFiles(dir, ext, SearchOption.AllDirectories)
                        .Where(f => !IsInsideAssetsDirectory(f)));
                }
                catch { }
            }
        }
        return Task.FromResult<IReadOnlyList<string>>(list.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList());
    }

    private static bool IsUnsafeCommPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return true;
        var s = raw.Trim();
        if (s.IndexOf('\0') >= 0) return true;
        if (s.StartsWith(@"\\", StringComparison.Ordinal) || s.StartsWith("//", StringComparison.Ordinal)) return true;
        foreach (var seg in s.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg == "..") return true;
        }
        return false;
    }

    private static bool IsUnderDirectory(string candidateFullPath, string rootDir)
    {
        if (string.IsNullOrWhiteSpace(rootDir)) return false;
        var fullRoot = Path.GetFullPath(rootDir);
        var prefix = fullRoot.EndsWith(Path.DirectorySeparatorChar) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        return candidateFullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private string? ResolveSandboxedCommReadPath(string rawPath, bool allowSlotDirectories)
    {
        if (IsUnsafeCommPath(rawPath)) return null;
        var trimmed = rawPath.Trim();
        var allowedRoots = new List<string>
        {
            Path.GetFullPath(_dataDir),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "samples"))
        };
        if (allowSlotDirectories)
        {
            foreach (var slot in CommService.Settings.ProgramSlots)
            {
                if (!string.IsNullOrWhiteSpace(slot.ProgramPath) && !IsUnsafeCommPath(slot.ProgramPath))
                {
                    var dir = Path.GetDirectoryName(Path.GetFullPath(slot.ProgramPath));
                    if (!string.IsNullOrWhiteSpace(dir)) allowedRoots.Add(dir);
                }
            }
        }

        try
        {
            if (Path.IsPathRooted(trimmed))
            {
                var full = Path.GetFullPath(trimmed);
                return allowedRoots.Any(r => IsUnderDirectory(full, r)) ? full : null;
            }
            foreach (var root in allowedRoots)
            {
                var full = Path.GetFullPath(Path.Combine(root, trimmed));
                if (IsUnderDirectory(full, root) && File.Exists(full)) return full;
            }
            var defaultCandidate = Path.GetFullPath(Path.Combine(allowedRoots[0], trimmed));
            return IsUnderDirectory(defaultCandidate, allowedRoots[0]) ? defaultCandidate : null;
        }
        catch { return null; }
    }

    private string? ResolveSandboxedCommWritePath(string rawPath)
    {
        if (IsUnsafeCommPath(rawPath)) return null;
        var trimmed = rawPath.Trim();
        try
        {
            var dataRoot = Path.GetFullPath(_dataDir);
            var full = Path.IsPathRooted(trimmed)
                ? Path.GetFullPath(trimmed)
                : Path.GetFullPath(Path.Combine(dataRoot, "comm-exports", trimmed));
            return IsUnderDirectory(full, dataRoot) ? full : null;
        }
        catch { return null; }
    }

    private string? ResolveProgramPathForComm(string queryOrPath)
    {
        var q = (queryOrPath ?? "").Trim();
        if (string.IsNullOrEmpty(q) || IsUnsafeCommPath(q)) return null;

        if (q.IndexOfAny(['\\', '/', ':']) >= 0)
        {
            var sandboxed = ResolveSandboxedCommReadPath(q, allowSlotDirectories: true);
            return sandboxed is not null && File.Exists(sandboxed) ? sandboxed : null;
        }

        // Check sample folder name directly (e.g. "stamped-part" -> samples/stamped-part/demo.fmprog)
        var samplesRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "samples"));
        var sampleDirect = Path.GetFullPath(Path.Combine(samplesRoot, q, "demo.fmprog"));
        if (IsUnderDirectory(sampleDirect, samplesRoot) && File.Exists(sampleDirect)) return sampleDirect;

        return FindProgramByBarcode(q);
    }
}
