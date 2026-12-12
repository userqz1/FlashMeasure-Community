using System.IO;
using System.Text;
using System.Text.Json;

namespace FlashMeasure.Core;

public sealed class SessionCheckpoint
{
    public string SessionId { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
    public bool ProductionMode { get; set; }
    public string ProgramPath { get; set; } = "";
    public string ProgramName { get; set; } = "";
    public string LotNumber { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public string OperatorName { get; set; } = "";
    public int OkCount { get; set; }
    public int NgCount { get; set; }
    public MeasurementProgram? DirtyProgramSnapshot { get; set; }
}

public sealed record DiskSpaceStatus(bool HasEnoughSpace, long AvailableBytes, long MinimumRequiredBytes, string RootPath, string Message);

/// <summary>
/// Atomic crash-recovery session checkpointing and disk-space preflight guard for long-running production lines.
/// Normal shutdown clears the checkpoint; an abnormal exit leaves active-session.json so the next boot can recover.
/// </summary>
public static class SessionRecoveryStore
{
    public static string CheckpointPath(string dataDir) => Path.Combine(dataDir, "recovery", "active-session.json");

    public static void SaveCheckpoint(string dataDir, SessionCheckpoint checkpoint)
    {
        if (string.IsNullOrWhiteSpace(dataDir)) throw new ArgumentException("数据目录不能为空。", nameof(dataDir));
        ArgumentNullException.ThrowIfNull(checkpoint);
        var path = CheckpointPath(dataDir);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        checkpoint.UpdatedAt = DateTimeOffset.Now;
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(checkpoint, ProgramStorage.JsonOptions));
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, FileOptions.WriteThrough))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) try { File.Delete(tmp); } catch { }
        }
    }

    public static SessionCheckpoint? TryLoadCrashCheckpoint(string dataDir, out string? warning)
    {
        warning = null;
        if (string.IsNullOrWhiteSpace(dataDir)) return null;
        var path = CheckpointPath(dataDir);
        if (!File.Exists(path)) return null;
        try
        {
            var cp = JsonSerializer.Deserialize<SessionCheckpoint>(File.ReadAllText(path, Encoding.UTF8), ProgramStorage.JsonOptions);
            if (cp is null || string.IsNullOrWhiteSpace(cp.SessionId))
            {
                warning = "异常恢复检查点内容不完整，已忽略。";
                return null;
            }
            return cp;
        }
        catch (Exception ex)
        {
            warning = $"异常恢复检查点已损坏（{ex.Message}），已跳过自动恢复。";
            return null;
        }
    }

    public static void ClearCheckpoint(string dataDir)
    {
        if (string.IsNullOrWhiteSpace(dataDir)) return;
        var path = CheckpointPath(dataDir);
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    public static DiskSpaceStatus CheckDiskSpace(string directoryPath, long minimumFreeBytes = 50L * 1024 * 1024)
    {
        try
        {
            var full = Path.GetFullPath(directoryPath);
            var root = Path.GetPathRoot(full) ?? full;
            var drive = new DriveInfo(root);
            var avail = drive.AvailableFreeSpace;
            var ok = avail >= minimumFreeBytes;
            var msg = ok
                ? $"磁盘空间正常（{root} 可用 {avail / (1024.0 * 1024.0):0.0} MB）"
                : $"磁盘可用空间不足（{root} 仅剩 {avail / (1024.0 * 1024.0):0.1} MB，建议至少保留 {minimumFreeBytes / (1024.0 * 1024.0):0.0} MB）";
            return new DiskSpaceStatus(ok, avail, minimumFreeBytes, root, msg);
        }
        catch (Exception ex)
        {
            return new DiskSpaceStatus(false, 0, minimumFreeBytes, directoryPath, $"无法检测磁盘空间：{ex.Message}");
        }
    }
}
