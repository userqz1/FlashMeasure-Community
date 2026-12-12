using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace FlashMeasure.App;

public partial class MainWindow
{
    private FileSystemWatcher? _hotWatcher;
    private string _hotFolderPath = "";
    private readonly ConcurrentQueue<string> _hotQueue = new();
    private readonly HashSet<string> _hotEnqueued = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (long WriteTicks, long Length)> _hotProcessed = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _hotLock = new();
    private readonly System.Threading.SemaphoreSlim _hotDrainGate = new(1, 1);
    private int _hotMeasuredCount;

    private static readonly HashSet<string> HotImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".bmp", ".jpg", ".jpeg", ".tif", ".tiff" };

    internal bool IsHotFolderWatching => _hotWatcher is not null;
    internal int HotFolderMeasuredCount => _hotMeasuredCount;

    void HotFolderMenu_Click(object sender, RoutedEventArgs e)
    {
        if (!_production || !_productionProgramReady)
        {
            Status("请先在连续测量模式下选择程序，再启动热目录监控。");
            return;
        }
        if (IsHotFolderWatching)
        {
            StopHotFolderWatch();
            Status("已停止热目录自动监控。");
            return;
        }
        var dlg = new OpenFolderDialog
        {
            Title = "选择连续测量热监控图像目录（新存入图像将自动检测）",
            InitialDirectory = Directory.Exists(_hotFolderPath) ? _hotFolderPath : _dataDir
        };
        if (dlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dlg.FolderName)) return;
        try
        {
            StartHotFolderWatch(dlg.FolderName);
        }
        catch (Exception ex)
        {
            Status("热目录监控启动失败：" + ex.Message);
        }
    }

    internal void StartHotFolderWatch(string folderPath)
    {
        if (!_production || !_productionProgramReady)
            throw new InvalidOperationException("热目录监控需要在连续测量模式下先选择程序。");
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            throw new DirectoryNotFoundException("热监控目录不存在：" + folderPath);

        StopHotFolderWatch();
        _hotFolderPath = Path.GetFullPath(folderPath);
        _hotMeasuredCount = 0;
        lock (_hotLock)
        {
            while (_hotQueue.TryDequeue(out _)) { }
            _hotEnqueued.Clear();
            _hotProcessed.Clear();
        }

        var watcher = new FileSystemWatcher(_hotFolderPath)
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.LastWrite | NotifyFilters.Size,
            EnableRaisingEvents = true
        };
        watcher.Created += OnHotFolderFileEvent;
        watcher.Changed += OnHotFolderFileEvent;
        watcher.Renamed += OnHotFolderFileEvent;
        _hotWatcher = watcher;

        UpdateHotFolderUi();
        UpdateControls();
        Status($"热目录监控已启动：{_hotFolderPath}（等待新工件图像自动触发连续测量…）");
    }

    internal void StopHotFolderWatch()
    {
        if (_hotWatcher is not null)
        {
            try
            {
                _hotWatcher.EnableRaisingEvents = false;
                _hotWatcher.Created -= OnHotFolderFileEvent;
                _hotWatcher.Changed -= OnHotFolderFileEvent;
                _hotWatcher.Renamed -= OnHotFolderFileEvent;
                _hotWatcher.Dispose();
            }
            catch { }
            _hotWatcher = null;
        }
        lock (_hotLock)
        {
            while (_hotQueue.TryDequeue(out _)) { }
            _hotEnqueued.Clear();
            _hotProcessed.Clear();
        }
        UpdateHotFolderUi();
    }

    private void UpdateHotFolderUi()
    {
        if (ProdMenuHotFolderItem is null) return;
        if (IsHotFolderWatching)
        {
            var folderName = Path.GetFileName(_hotFolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            ProdMenuHotFolderItem.Header = UiStrings.L($"停止热目录监控 [{folderName}]（已测 {_hotMeasuredCount}）", $"Stop Hot Folder [{folderName}] ({_hotMeasuredCount})");
        }
        else
        {
            ProdMenuHotFolderItem.Header = UiStrings.L("热目录自动监控…", "Hot Folder Auto-Monitor…");
        }
    }

    private void OnHotFolderFileEvent(object sender, FileSystemEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.FullPath)) return;
        var ext = Path.GetExtension(e.FullPath);
        if (!HotImageExtensions.Contains(ext)) return;
        var full = Path.GetFullPath(e.FullPath);
        lock (_hotLock)
        {
            if (!_hotEnqueued.Add(full)) return;
            _hotQueue.Enqueue(full);
        }
        Dispatcher.BeginInvoke(() => _ = DrainHotFolderQueueAsync());
    }

    private async Task DrainHotFolderQueueAsync()
    {
        if (!await _hotDrainGate.WaitAsync(0)) return;
        try
        {
            while (IsHotFolderWatching && _production && _productionProgramReady && _hotQueue.TryDequeue(out var filePath))
            {
                try
                {
                    var ready = await WaitForFileReadyAsync(filePath, 3500);
                    if (!ready || !File.Exists(filePath)) continue;

                    var info = new FileInfo(filePath);
                    var sig = (info.LastWriteTimeUtc.Ticks, info.Length);
                    lock (_hotLock)
                    {
                        if (_hotProcessed.TryGetValue(filePath, out var prev) && prev == sig)
                            continue;
                    }

                    // Wait cleanly while another measurement / PLC command is running (up to 30s)
                    var waitDeadline = Environment.TickCount64 + 30_000;
                    while (_busy && IsHotFolderWatching && Environment.TickCount64 < waitDeadline)
                        await Task.Delay(50);
                    if (!IsHotFolderWatching || !_production || !_productionProgramReady) break;
                    if (_busy)
                    {
                        Status($"热目录等待超时，已跳过：{Path.GetFileName(filePath)}");
                        continue;
                    }

                    var measured = false;
                    for (var attempt = 0; attempt < 3 && !measured && IsHotFolderWatching; attempt++)
                    {
                        if (_busy) { await Task.Delay(60); continue; }
                        try
                        {
                            await RunHeadlessGuardedAsync(async () =>
                            {
                                if (_awaitingNext) NextCycle();
                                await LoadImage(filePath);
                                await Measure(suppressInteractivePrompts: true);
                                _hotMeasuredCount++;
                                UpdateHotFolderUi();
                            });
                            measured = true;
                            lock (_hotLock)
                            {
                                if (_hotProcessed.Count > 2000) _hotProcessed.Clear();
                                _hotProcessed[filePath] = sig;
                            }
                        }
                        catch (InvalidOperationException ex) when (ex.Message.Contains("busy", StringComparison.OrdinalIgnoreCase) && attempt < 2)
                        {
                            await Task.Delay(80);
                        }
                        catch (Exception ex)
                        {
                            Status($"热目录跳过异常图像 {Path.GetFileName(filePath)}：{ex.Message}");
                            break;
                        }
                    }
                }
                finally
                {
                    lock (_hotLock) { _hotEnqueued.Remove(filePath); }
                }
            }
        }
        finally
        {
            _hotDrainGate.Release();
            if (IsHotFolderWatching && !_hotQueue.IsEmpty)
                _ = Dispatcher.BeginInvoke(() => _ = DrainHotFolderQueueAsync());
        }
    }

    private static async Task<bool> WaitForFileReadyAsync(string path, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        long lastLen = -1;
        while (Environment.TickCount64 < deadline)
        {
            try
            {
                if (!File.Exists(path)) return false;
                var info = new FileInfo(path);
                if (info.Length > 0)
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (stream.Length == lastLen && lastLen > 0) return true;
                    lastLen = stream.Length;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            await Task.Delay(80);
        }
        return File.Exists(path) && new FileInfo(path).Length > 0;
    }
}
