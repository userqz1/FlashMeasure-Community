using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using FlashMeasure.Core;

namespace FlashMeasure.App;

/// <summary>
/// Commercial V1.0 runtime backbone: single-instance mutex guard, structured rotating crash/app logs,
/// unhandled exception capture, and one-click sanitized diagnostic bundle (.zip) export.
/// </summary>
public static class CommercialRuntime
{
    private const string GlobalMutexName = @"Global\FlashMeasure.Workbench.SingleInstance.V1";
    private const string LocalMutexName = @"Local\FlashMeasure.Workbench.SingleInstance.V1";
    private static Mutex? _instanceMutex;
    private static readonly object LogLock = new();
    private static bool _hooksInstalled;

    public static string LogsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlashMeasure", "logs");

    public static string CurrentLogPath =>
        Path.Combine(LogsDirectory, $"app-{DateTime.Now:yyyyMMdd}.log");

    public static string ProductVersion =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
        ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)
        ?? "1.1.0";

    public static bool TryAcquireSingleInstance(bool bypassForDiagnostics)
    {
        if (bypassForDiagnostics) return true;
        try
        {
            try { _instanceMutex = new Mutex(initiallyOwned: true, GlobalMutexName, out var createdGlobal); if (createdGlobal) return true; }
            catch (UnauthorizedAccessException)
            {
                _instanceMutex = new Mutex(initiallyOwned: true, LocalMutexName, out var createdLocal);
                if (createdLocal) return true;
            }
            _instanceMutex?.Dispose();
            _instanceMutex = null;
            TryFocusExistingInstance();
            return false;
        }
        catch
        {
            return true;
        }
    }

    public static void ReleaseSingleInstance()
    {
        try { _instanceMutex?.ReleaseMutex(); } catch { }
        try { _instanceMutex?.Dispose(); } catch { }
        _instanceMutex = null;
    }

    public static void InstallGlobalLogging()
    {
        if (_hooksInstalled) return;
        _hooksInstalled = true;
        PruneOldLogs(retentionDays: 14);
        LogInfo($"Startup FlashMeasure v{ProductVersion} (.NET {Environment.Version}, OS {Environment.OSVersion}, x64={Environment.Is64BitProcess})");

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            LogError("AppDomain.UnhandledException", e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString() ?? "Unknown fatal error"));
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogError("TaskScheduler.UnobservedTaskException", e.Exception);
            e.SetObserved();
        };
    }

    public static void LogInfo(string message) => WriteLog("INFO", message, null);

    public static void LogWarning(string message, Exception? ex = null) => WriteLog("WARN", message, ex);

    public static void LogError(string context, Exception ex) => WriteLog("ERROR", context, ex);

    private const long MaxLogFileBytes = 10L * 1024 * 1024;

    private static void WriteLog(string level, string message, Exception? ex)
    {
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(LogsDirectory);
                var logPath = CurrentLogPath;
                if (File.Exists(logPath) && new FileInfo(logPath).Length >= MaxLogFileBytes)
                {
                    var rotated = logPath + ".1";
                    File.Move(logPath, rotated, overwrite: true);
                }
                var sb = new StringBuilder();
                sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("] [").Append(level).Append("] ").AppendLine(message);
                if (ex is not null)
                    sb.AppendLine(ex.ToString());
                File.AppendAllText(logPath, sb.ToString(), Encoding.UTF8);
            }
        }
        catch { }
    }

    private static void PruneOldLogs(int retentionDays)
    {
        try
        {
            if (!Directory.Exists(LogsDirectory)) return;
            var cutoff = DateTime.Now.AddDays(-retentionDays);
            foreach (var file in Directory.GetFiles(LogsDirectory, "app-*.log*"))
            {
                if (File.GetLastWriteTime(file) < cutoff)
                    try { File.Delete(file); } catch { }
            }
        }
        catch { }
    }

    /// <summary>Exports recent logs, sanitized configuration, and runtime environment summary into a support .zip bundle.</summary>
    public static int ExportDiagnosticBundle(string destinationZipPath)
    {
        var count = 0;
        var dir = Path.GetDirectoryName(destinationZipPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        if (File.Exists(destinationZipPath)) File.Delete(destinationZipPath);

        using var archive = ZipFile.Open(destinationZipPath, ZipArchiveMode.Create);

        // 1. Environment & product summary JSON
        var settings = LoadSafeSettings();
        var envSummary = new
        {
            ExportedAt = DateTime.Now.ToString("O"),
            Product = AppTheme.BrandName,
            ChineseTitle = AppTheme.BrandChineseTitle,
            Version = ProductVersion,
            DotNetRuntime = RuntimeInformation.FrameworkDescription,
            OS = RuntimeInformation.OSDescription,
            Arch = RuntimeInformation.ProcessArchitecture.ToString(),
            MachineName = Environment.MachineName,
            ProcessorCount = Environment.ProcessorCount,
            WorkingSetMb = Math.Round(Environment.WorkingSet / (1024.0 * 1024.0), 1),
            UiLanguage = settings.UiLanguage,
            UiTheme = "industrial-classic",
            MachineId = settings.MachineId,
            DataDirectory = settings.DataDirectory,
            BaseDirectory = AppContext.BaseDirectory
        };
        WriteZipText(archive, "environment.json", JsonSerializer.Serialize(envSummary, new JsonSerializerOptions { WriteIndented = true }));
        count++;

        // 2. Sanitized settings.json (strip security password hashes / secrets)
        var sanitized = new
        {
            settings.DataDirectory,
            settings.MachineId,
            settings.UiLanguage,
            UiTheme = "industrial-classic",
            settings.BrandName,
            settings.BrandChineseTitle,
            settings.BrandSeriesCode,
            settings.BrandSubtitle,
            settings.AutoSaveCsv,
            settings.AutoSaveJson,
            settings.AutoSaveSnapshotImage,
            settings.ConfirmBeforeSave,
            settings.CsvDelimiter,
            settings.CsvFileNamePattern,
            settings.LengthDecimals,
            settings.AngleDecimals,
            settings.ShowToleranceBar,
            settings.DefaultEnlargedOled,
            settings.BeepOnNg,
            CommunicationAutoStart = settings.Communication?.AutoStart ?? false,
            TcpEnabled = settings.Communication?.TcpEnabled ?? false,
            ModbusEnabled = settings.Communication?.ModbusEnabled ?? false,
            HttpEnabled = settings.Communication?.HttpEnabled ?? false
        };
        WriteZipText(archive, "settings-sanitized.json", JsonSerializer.Serialize(sanitized, new JsonSerializerOptions { WriteIndented = true }));
        count++;

        // 3. Up to 7 most recent log files
        if (Directory.Exists(LogsDirectory))
        {
            var logs = Directory.GetFiles(LogsDirectory, "*.log")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Take(7);
            foreach (var log in logs)
            {
                try
                {
                    var text = ReadSharedText(log);
                    WriteZipText(archive, "logs/" + Path.GetFileName(log), text);
                    count++;
                }
                catch { }
            }
        }

        LogInfo($"Exported diagnostic bundle ({count} entries) -> {destinationZipPath}");
        return count;
    }

    public static void OpenLogsFolder()
    {
        try
        {
            Directory.CreateDirectory(LogsDirectory);
            Process.Start(new ProcessStartInfo { FileName = LogsDirectory, UseShellExecute = true });
        }
        catch { }
    }

    private static LocalSettings LoadSafeSettings()
    {
        try { return LocalSettingsStore.Load(); } catch { return new LocalSettings(); }
    }

    private static string ReadSharedText(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var sr = new StreamReader(fs, Encoding.UTF8);
        return sr.ReadToEnd();
    }

    private static void WriteZipText(ZipArchive archive, string entryName, string content)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(content);
    }

    private static void TryFocusExistingInstance()
    {
        try
        {
            var current = Process.GetCurrentProcess();
            foreach (var proc in Process.GetProcessesByName(current.ProcessName))
            {
                if (proc.Id == current.Id) continue;
                var hwnd = proc.MainWindowHandle;
                if (hwnd != IntPtr.Zero)
                {
                    if (IsIconic(hwnd)) ShowWindow(hwnd, 9); // SW_RESTORE
                    SetForegroundWindow(hwnd);
                    break;
                }
            }
        }
        catch { }
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
}
