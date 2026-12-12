using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlashMeasure.Core;

public sealed class LocalSettings
{
    public int FormatVersion { get; set; } = 1;
    public string DataDirectory { get; set; } = LocalSettingsStore.ResolveDefaultDataDirectory();
    public bool AutoSaveCsv { get; set; } = true;
    public bool AutoSaveJson { get; set; } = true;
    public bool AutoSaveSnapshotImage { get; set; }
    public string CsvDelimiter { get; set; } = ",";
    public string CsvFileNamePattern { get; set; } = "{Program}_{Date}_{Time}";
    public List<string> CsvExportColumns { get; set; } = [];
    public string MachineId { get; set; } = "FM-01";
    public string DefaultCompanyName { get; set; } = "";
    public string DefaultOperatorName { get; set; } = "";
    public int LengthDecimals { get; set; } = 3;
    public int AngleDecimals { get; set; } = 2;
    public bool ShowToleranceBar { get; set; } = true;
    public bool DefaultEnlargedOled { get; set; } = true;
    public bool BeepOnNg { get; set; }
    public bool ConfirmBeforeSave { get; set; }
    public string UiLanguage { get; set; } = "zh-CN"; // zh-CN | en-US | ja-JP
    public string UiTheme { get; set; } = "industrial-classic"; // industrial-classic | modern-light | precision-dark
    public string BrandName { get; set; } = "FLASH MEASURE";
    public string BrandChineseTitle { get; set; } = "闪测工作台";
    public string BrandSeriesCode { get; set; } = "FM";
    public string BrandSubtitle { get; set; } = "二维图像尺寸测量系统";
    public bool MultiUserEnabled { get; set; }
    public List<UserAccount> Users { get; set; } = [];
    public List<string> RecentPrograms { get; set; } = [];
    public AccessProtectionSettings AccessProtection { get; set; } = new();
    public Hardware.HardwareConnectionConfig Hardware { get; set; } = new();
    public Communication.CommunicationSettings Communication { get; set; } = new();
    public MachineCalibrationSettings DefaultCalibration { get; set; } = new();
}
public sealed class MachineCalibrationSettings
{
    public bool AutoApplyOnNew { get; set; } = true;
    public bool AutoSwitchWithLensMode { get; set; } = true;
    public string WideFieldCalibrationPath { get; set; } = "";
    public string HighPrecisionCalibrationPath { get; set; } = "";

    public MachineCalibrationSettings Clone() => new()
    {
        AutoApplyOnNew = AutoApplyOnNew,
        AutoSwitchWithLensMode = AutoSwitchWithLensMode,
        WideFieldCalibrationPath = WideFieldCalibrationPath,
        HighPrecisionCalibrationPath = HighPrecisionCalibrationPath
    };
}
public enum UserRole { Operator, Engineer, Admin }
public sealed class UserAccount
{
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public UserRole Role { get; set; } = UserRole.Operator;
    public bool Enabled { get; set; } = true;
    public int Iterations { get; set; } = 300000;
    public string Salt { get; set; } = "";
    public string Hash { get; set; } = "";
}
public sealed class AuditLogEntry
{
    public long Seq { get; set; }
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public string User { get; set; } = "本地默认";
    public string Role { get; set; } = "Admin";
    public string Action { get; set; } = "";
    public string Detail { get; set; } = "";
    public string PrevHash { get; set; } = "";
    public string EntryHash { get; set; } = "";
    public string HashMode { get; set; } = "";
}

public sealed record AuditLogVerificationResult(
    bool IsValid,
    int TotalEntries,
    int VerifiedEntries,
    int LegacyUnchainedEntries,
    int CorruptedLineCount,
    long LastSequence,
    string LastHash,
    string Message,
    List<string> Issues);
public sealed class AccessProtectionSettings
{
    public bool Enabled { get; set; }
    public string Algorithm { get; set; } = "PBKDF2-SHA256";
    public int Iterations { get; set; } = 600000;
    public string Salt { get; set; } = "";
    public string Hash { get; set; } = "";
}

/// <summary>App-local preferences. A missing file is a read-only default; corrupt existing settings are not silently reset.</summary>
public static class LocalSettingsStore
{
    public static string ResolveDefaultDataDirectory()
    {
        var baseDir = AppContext.BaseDirectory;
        var portableMarker = Path.Combine(baseDir, "portable.mode");
        if (File.Exists(portableMarker))
            return Path.Combine(baseDir, "data");

        // Under Program Files (standard commercial install), always use %ProgramData%\FlashMeasure\data
        // so non-admin factory operators never crash with UnauthorizedAccessException.
        var commonAppData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (!string.IsNullOrWhiteSpace(commonAppData))
            return Path.Combine(commonAppData, "FlashMeasure", "data");

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
            return Path.Combine(localAppData, "FlashMeasure", "data");

        return Path.Combine(baseDir, "data");
    }

    public static string DefaultPath => Path.Combine(ResolveDefaultDataDirectory(), "options.json");
    private static readonly JsonSerializerOptions JsonOptions = new(){WriteIndented=true,PropertyNameCaseInsensitive=true};
    public static LocalSettings Load(string? path=null)
    {
        var location=NormalizeLocalPath(path??DefaultPath,"设置文件");
        if(!File.Exists(location))
        {
            if (path is null) TryMigrateLegacyOptionsOnce(location);
            if(!File.Exists(location)) return new();
        }
        try
        {
            var text=File.ReadAllText(location);using var document=JsonDocument.Parse(text);
            if(document.RootElement.ValueKind!=JsonValueKind.Object||!document.RootElement.TryGetProperty("FormatVersion",out _)||!document.RootElement.TryGetProperty("AccessProtection",out var protection)||protection.ValueKind!=JsonValueKind.Object||!protection.TryGetProperty("Enabled",out var enabled)||enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))throw new InvalidDataException("本机设置结构损坏，未作为无密码状态放行。");
            var settings=JsonSerializer.Deserialize<LocalSettings>(text,JsonOptions)??throw new InvalidDataException("本机设置内容为空。");
            Validate(settings);return settings;
        }
        catch(JsonException ex){throw new InvalidDataException("本机设置文件损坏；没有自动重置操作保护，请检查设置文件。",ex);}
    }

    private static void TryMigrateLegacyOptionsOnce(string targetOptionsPath)
    {
        try
        {
            var legacy = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "data", "options.json"));
            if (string.Equals(legacy, targetOptionsPath, StringComparison.OrdinalIgnoreCase)) return;
            if (!File.Exists(legacy)) return;
            var dir = Path.GetDirectoryName(targetOptionsPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            File.Copy(legacy, targetOptionsPath, overwrite: false);
        }
        catch { }
    }

    public static void Save(LocalSettings settings,string? path=null)
    {
        ArgumentNullException.ThrowIfNull(settings);Validate(settings);
        var location=NormalizeLocalPath(path??DefaultPath,"设置文件");Directory.CreateDirectory(Path.GetDirectoryName(location)!);
        var temp=location+"."+Guid.NewGuid().ToString("N")+".new";
        try
        {
            var payload = new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(settings,JsonOptions));
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(payload, 0, payload.Length);
                fs.Flush(true);
            }
            File.Move(temp,location,true);
        }
        finally{try{if(File.Exists(temp))File.Delete(temp);}catch{}}
    }
    public static void Validate(LocalSettings settings)
    {
        if(settings.FormatVersion!=1)throw new InvalidDataException("不支持此本机设置版本。");
        settings.DataDirectory=NormalizeLocalPath(settings.DataDirectory,"数据输出目录");
        settings.LengthDecimals=Math.Clamp(settings.LengthDecimals,1,6);
        settings.AngleDecimals=Math.Clamp(settings.AngleDecimals,1,4);
        if(settings.CsvDelimiter is not ("," or "\t" or ";"))settings.CsvDelimiter=",";
        settings.CsvFileNamePattern=string.IsNullOrWhiteSpace(settings.CsvFileNamePattern)?"{Program}_{Date}_{Time}":settings.CsvFileNamePattern.Trim();
        settings.CsvExportColumns??=[];
        settings.MachineId=string.IsNullOrWhiteSpace(settings.MachineId)?"FM-01":settings.MachineId.Trim();
        settings.DefaultCompanyName=(settings.DefaultCompanyName??"").Trim();
        settings.DefaultOperatorName=(settings.DefaultOperatorName??"").Trim();
        if(string.IsNullOrWhiteSpace(settings.UiLanguage))settings.UiLanguage="zh-CN";
        if(settings.UiTheme is not ("industrial-classic" or "modern-light" or "precision-dark"))settings.UiTheme="industrial-classic";
        settings.BrandName=string.IsNullOrWhiteSpace(settings.BrandName)?"FLASH MEASURE":settings.BrandName.Trim();
        settings.BrandChineseTitle=string.IsNullOrWhiteSpace(settings.BrandChineseTitle)?"闪测工作台":settings.BrandChineseTitle.Trim();
        settings.BrandSeriesCode=string.IsNullOrWhiteSpace(settings.BrandSeriesCode)?"FM":settings.BrandSeriesCode.Trim();
        settings.BrandSubtitle=string.IsNullOrWhiteSpace(settings.BrandSubtitle)?"二维图像尺寸测量系统":settings.BrandSubtitle.Trim();
        settings.Users??=[];
        settings.Hardware??=new();
        settings.Communication??=new();
        settings.Communication.Normalize();
        settings.DefaultCalibration??=new();
        settings.DefaultCalibration.WideFieldCalibrationPath=(settings.DefaultCalibration.WideFieldCalibrationPath??"").Trim();
        settings.DefaultCalibration.HighPrecisionCalibrationPath=(settings.DefaultCalibration.HighPrecisionCalibrationPath??"").Trim();
        settings.RecentPrograms=(settings.RecentPrograms??[]).Where(p=>!string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();
        if(settings.AccessProtection is null)throw new InvalidDataException("操作保护配置缺失，不能作为未保护状态继续。");
        PasswordProtection.ValidateConfiguration(settings.AccessProtection);
    }
    public static string NormalizeLocalPath(string path,string description="路径")
    {
        if(string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path)||path.StartsWith("\\\\",StringComparison.Ordinal))throw new ArgumentException(description+"须为本机绝对路径，当前不支持网络共享路径。");
        if(path.IndexOfAny(Path.GetInvalidPathChars())>=0)throw new ArgumentException(description+"含无效字符。");
        return Path.GetFullPath(path);
    }
    /// <summary>Only call after an explicit user save. It creates/probes the chosen output folder.</summary>
    public static void ProbeOutputDirectory(string path)
    {
        path=NormalizeLocalPath(path,"数据输出目录");Directory.CreateDirectory(path);
        var probe=Path.Combine(path,".flashmeasure-write-"+Guid.NewGuid().ToString("N")+".tmp");
        try{using var stream=new FileStream(probe,FileMode.CreateNew,FileAccess.Write,FileShare.None);stream.WriteByte(0);}
        finally{if(File.Exists(probe))File.Delete(probe);}
    }
}

/// <summary>Local operation protection, not an operating-system security boundary.</summary>
public static class PasswordProtection
{
    public const int IterationCount=600000;
    public static void ValidateConfiguration(AccessProtectionSettings protection)
    {
        if(!protection.Enabled)return;
        if(protection.Algorithm!="PBKDF2-SHA256"||protection.Iterations<100000||protection.Iterations>2000000)throw new InvalidDataException("不支持或无效的操作保护参数。");
        try{if(Convert.FromBase64String(protection.Salt).Length!=32||Convert.FromBase64String(protection.Hash).Length!=32)throw new InvalidDataException("操作保护盐或校验值长度无效。");}
        catch(FormatException ex){throw new InvalidDataException("操作保护配置损坏，未作为无密码状态放行。",ex);}
    }
    public static bool Verify(AccessProtectionSettings protection,string password)
    {
        ArgumentNullException.ThrowIfNull(protection);ArgumentNullException.ThrowIfNull(password);
        if(!protection.Enabled||password.Length>128)return false;ValidateConfiguration(protection);
        var salt=Convert.FromBase64String(protection.Salt);var expected=Convert.FromBase64String(protection.Hash);
        var derived=Rfc2898DeriveBytes.Pbkdf2(password.AsSpan(),salt,protection.Iterations,HashAlgorithmName.SHA256,32);
        try{return CryptographicOperations.FixedTimeEquals(derived,expected);}
        finally{CryptographicOperations.ZeroMemory(derived);CryptographicOperations.ZeroMemory(expected);}
    }
    public static void SetPassword(LocalSettings settings,string? currentPassword,string newPassword)
    {
        ArgumentNullException.ThrowIfNull(settings);ArgumentNullException.ThrowIfNull(newPassword);
        if(settings.AccessProtection.Enabled&&!Verify(settings.AccessProtection,currentPassword??""))throw new UnauthorizedAccessException("原密码不正确，未更改操作保护。");
        if(newPassword.Length is <8 or >128)throw new ArgumentException("新密码长度须为8～128个字符。");
        var salt=RandomNumberGenerator.GetBytes(32);var derived=Rfc2898DeriveBytes.Pbkdf2(newPassword.AsSpan(),salt,IterationCount,HashAlgorithmName.SHA256,32);
        try{settings.AccessProtection=new(){Enabled=true,Algorithm="PBKDF2-SHA256",Iterations=IterationCount,Salt=Convert.ToBase64String(salt),Hash=Convert.ToBase64String(derived)};}
        finally{CryptographicOperations.ZeroMemory(derived);}
    }
    public static void Disable(LocalSettings settings,string currentPassword)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if(settings.AccessProtection.Enabled&&!Verify(settings.AccessProtection,currentPassword))throw new UnauthorizedAccessException("原密码不正确，未关闭操作保护。");
        settings.AccessProtection=new();
    }
}

/// <summary>Multi-role local user account service (Operator / Engineer / Admin) using PBKDF2-SHA256.</summary>
public static class UserAccountService
{
    public const int UserIterations = 300000;
    public static UserAccount CreateAccount(string username, string displayName, UserRole role, string password)
    {
        username = (username ?? "").Trim();
        if (username.Length is < 2 or > 32) throw new ArgumentException("账号名长度须为 2～32 字符。");
        if (password is null || password.Length is < 6 or > 128) throw new ArgumentException("用户密码长度须为 6～128 字符。");
        var salt = RandomNumberGenerator.GetBytes(32);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password.AsSpan(), salt, UserIterations, HashAlgorithmName.SHA256, 32);
        try
        {
            return new UserAccount
            {
                Username = username,
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? username : displayName.Trim(),
                Role = role,
                Enabled = true,
                Iterations = UserIterations,
                Salt = Convert.ToBase64String(salt),
                Hash = Convert.ToBase64String(hash)
            };
        }
        finally { CryptographicOperations.ZeroMemory(hash); }
    }

    public static bool VerifyAccount(UserAccount account, string password)
    {
        if (!account.Enabled || string.IsNullOrEmpty(password) || password.Length > 128) return false;
        try
        {
            var salt = Convert.FromBase64String(account.Salt);
            var expected = Convert.FromBase64String(account.Hash);
            var derived = Rfc2898DeriveBytes.Pbkdf2(password.AsSpan(), salt, Math.Clamp(account.Iterations, 100000, 2000000), HashAlgorithmName.SHA256, 32);
            try { return CryptographicOperations.FixedTimeEquals(derived, expected); }
            finally { CryptographicOperations.ZeroMemory(derived); CryptographicOperations.ZeroMemory(expected); }
        }
        catch { return false; }
    }

    public static UserAccount? Authenticate(LocalSettings settings, string username, string password)
    {
        var acc = settings.Users.FirstOrDefault(u => u.Enabled && string.Equals(u.Username, (username ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
        return acc is not null && VerifyAccount(acc, password) ? acc : null;
    }

    public static string RoleLabel(UserRole role) => role switch
    {
        UserRole.Admin => "管理员 (Admin)",
        UserRole.Engineer => "工艺员 (Engineer)",
        _ => "操作员 (Operator)"
    };
}

/// <summary>
/// Tamper-evident hash-chained local audit log (audit-log.jsonl) using a DPAPI-protected HMAC-SHA256 key
/// plus an authenticated head anchor (.audit-head.json) to detect edits, deletions, reordering, and tail truncation.
/// Write failures are never silently discarded: strict callers receive exceptions, and non-throwing callers
/// record LastWriteError, increment FailedWriteCount, raise WriteFailed, and emit an emergency local notice.
/// </summary>
public static class AuditLogStore
{
    private const string GenesisHash = "0000000000000000000000000000000000000000000000000000000000000000";
    private const string HmacDpapiMode = "HMAC-SHA256-DPAPI";
    private const string HmacLocalMode = "HMAC-SHA256-LOCAL";
    private static readonly object IoLock = new();
    private static readonly JsonSerializerOptions CompactJson = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("FlashMeasure.AuditLog.HMAC.V1");

    public static event Action<string, Exception>? WriteFailed;
    public static string? LastWriteError { get; private set; }
    public static int FailedWriteCount { get; private set; }

    public static void ResetDiagnosticsForTesting()
    {
        lock (IoLock)
        {
            LastWriteError = null;
            FailedWriteCount = 0;
        }
    }

    public static string DefaultLogPath(string dataDir) => Path.Combine(dataDir, "audit-log.jsonl");
    public static string HeadAnchorPath(string dataDir) => Path.Combine(dataDir, ".audit-head.json");
    public static string KeyFilePath(string dataDir) => Path.Combine(dataDir, ".audit-hmac.key");

    private sealed class AuditHeadAnchor
    {
        public long LastSeq { get; set; }
        public string LastHash { get; set; } = "";
        public string HashMode { get; set; } = "";
        public DateTimeOffset UpdatedAt { get; set; }
        public string HeadMac { get; set; } = "";
    }

    /// <summary>
    /// Strictly appends a chained, HMAC-authenticated audit entry with durable flush-to-disk.
    /// Throws on any I/O, permission, or key-protection failure.
    /// </summary>
    public static AuditLogEntry AppendStrict(string dataDir, string user, string role, string action, string detail)
    {
        if (string.IsNullOrWhiteSpace(dataDir))
            throw new ArgumentException("审计日志数据目录不能为空。", nameof(dataDir));

        lock (IoLock)
        {
            Directory.CreateDirectory(dataDir);
            var (key, mode) = LoadOrCreateKey(dataDir);
            try
            {
                var logPath = DefaultLogPath(dataDir);
                var headPath = HeadAnchorPath(dataDir);

                long prevSeq = 0;
                string prevHash = GenesisHash;

                if (File.Exists(headPath))
                {
                    var head = ReadHeadAnchor(headPath);
                    if (head is not null && head.LastSeq > 0 && !string.IsNullOrWhiteSpace(head.LastHash))
                    {
                        prevSeq = head.LastSeq;
                        prevHash = head.LastHash;
                    }
                }
                else if (File.Exists(logPath))
                {
                    // Recover chain tail from existing log file if head anchor has not been created yet
                    foreach (var rawLine in File.ReadLines(logPath, Encoding.UTF8))
                    {
                        if (string.IsNullOrWhiteSpace(rawLine)) continue;
                        try
                        {
                            var prev = JsonSerializer.Deserialize<AuditLogEntry>(rawLine);
                            if (prev is not null && prev.Seq > 0 && !string.IsNullOrWhiteSpace(prev.EntryHash))
                            {
                                prevSeq = prev.Seq;
                                prevHash = prev.EntryHash;
                            }
                        }
                        catch { }
                    }
                    // If chained entries already exist but .audit-head.json was removed, record a permanent tamper alert
                    if (prevSeq > 0)
                    {
                        var alertEntry = new AuditLogEntry
                        {
                            Seq = prevSeq + 1,
                            Timestamp = DateTimeOffset.Now,
                            User = "SYSTEM",
                            Role = "System",
                            Action = "审计告警(锚点丢失)",
                            Detail = $"检测到链尾锚点文件 .audit-head.json 缺失（上次末条 #{prevSeq}），已记录异常并恢复续链。",
                            PrevHash = prevHash,
                            HashMode = mode
                        };
                        alertEntry.EntryHash = ComputeEntryMac(key, alertEntry);
                        var alertBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(alertEntry, CompactJson) + Environment.NewLine);
                        using (var fsAlert = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough))
                        {
                            fsAlert.Write(alertBytes, 0, alertBytes.Length);
                            fsAlert.Flush(flushToDisk: true);
                        }
                        prevSeq = alertEntry.Seq;
                        prevHash = alertEntry.EntryHash;
                    }
                }

                var entry = new AuditLogEntry
                {
                    Seq = prevSeq + 1,
                    Timestamp = DateTimeOffset.Now,
                    User = user ?? "本地默认",
                    Role = role ?? "Default",
                    Action = action ?? "",
                    Detail = detail ?? "",
                    PrevHash = prevHash,
                    HashMode = mode
                };
                entry.EntryHash = ComputeEntryMac(key, entry);

                var lineBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entry, CompactJson) + Environment.NewLine);
                using (var fs = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough))
                {
                    fs.Write(lineBytes, 0, lineBytes.Length);
                    fs.Flush(flushToDisk: true);
                }

                var nextHead = new AuditHeadAnchor
                {
                    LastSeq = entry.Seq,
                    LastHash = entry.EntryHash,
                    HashMode = mode,
                    UpdatedAt = entry.Timestamp,
                    HeadMac = ComputeHeadMac(key, entry.Seq, entry.EntryHash, mode)
                };
                WriteHeadAnchorAtomic(headPath, nextHead);
                return entry;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    /// <summary>
    /// Attempts to append an audit entry without crashing the active measurement cycle,
    /// while surfacing failures through out parameters, LastWriteError, WriteFailed, and emergency log.
    /// </summary>
    public static bool TryAppend(string dataDir, string user, string role, string action, string detail, out AuditLogEntry? entry, out string? error)
    {
        try
        {
            entry = AppendStrict(dataDir, user, role, action, detail);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            entry = null;
            error = $"审计日志写入失败（{action}）：{ex.Message}";
            RecordWriteFailure(dataDir, action, ex, error);
            return false;
        }
    }

    public static void Append(string dataDir, string user, string role, string action, string detail)
    {
        TryAppend(dataDir, user, role, action, detail, out _, out _);
    }

    public static AuditLogVerificationResult VerifyIntegrity(string dataDir)
    {
        var issues = new List<string>();
        if (string.IsNullOrWhiteSpace(dataDir))
            return new AuditLogVerificationResult(false, 0, 0, 0, 0, 0, "", "审计日志目录无效。", ["审计日志目录为空"]);

        lock (IoLock)
        {
            var logPath = DefaultLogPath(dataDir);
            var headPath = HeadAnchorPath(dataDir);
            var keyPath = KeyFilePath(dataDir);

            var hasLog = File.Exists(logPath);
            var hasHead = File.Exists(headPath);

            if (!hasLog && !hasHead)
                return new AuditLogVerificationResult(true, 0, 0, 0, 0, 0, "", "尚无审计日志记录。", issues);

            if (!hasLog && hasHead)
            {
                issues.Add("审计日志文件 audit-log.jsonl 缺失，但锚点文件 .audit-head.json 存在（疑似日志被整体删除）。");
                return new AuditLogVerificationResult(false, 0, 0, 0, 0, 0, "", issues[0], issues);
            }

            byte[]? key = null;
            string? keyLoadError = null;
            if (File.Exists(keyPath))
            {
                try { (key, _) = LoadExistingKey(keyPath); }
                catch (Exception ex) { keyLoadError = ex.Message; }
            }

            try
            {
                var totalEntries = 0;
                var verifiedEntries = 0;
                var legacyUnchained = 0;
                var corruptedLines = 0;
                long expectedSeq = 1;
                string expectedPrevHash = GenesisHash;
                long lastSeq = 0;
                string lastHash = "";
                var lineNo = 0;

                foreach (var rawLine in File.ReadLines(logPath, Encoding.UTF8))
                {
                    lineNo++;
                    if (string.IsNullOrWhiteSpace(rawLine)) continue;
                    AuditLogEntry? item;
                    try
                    {
                        item = JsonSerializer.Deserialize<AuditLogEntry>(rawLine);
                        if (item is null) throw new InvalidDataException("空记录");
                    }
                    catch (Exception ex)
                    {
                        corruptedLines++;
                        if (issues.Count < 20) issues.Add($"第 {lineNo} 行 JSON 结构损坏：{ex.Message}");
                        continue;
                    }

                    totalEntries++;
                    if (item.Seq <= 0 && string.IsNullOrWhiteSpace(item.EntryHash))
                    {
                        legacyUnchained++;
                        if (issues.Count < 20) issues.Add($"第 {lineNo} 行缺少序号与哈希签章（未加签旧日志或签章被剥离）。");
                        continue;
                    }

                    if (key is null)
                    {
                        if (issues.Count < 20)
                            issues.Add(keyLoadError is not null
                                ? $"无法解封审计签名密钥（{keyLoadError}），第 {lineNo} 行验签失败。"
                                : $"审计签名密钥 .audit-hmac.key 缺失，第 {lineNo} 行无法验签。");
                        continue;
                    }

                    var entryOk = true;
                    if (item.Seq != expectedSeq)
                    {
                        entryOk = false;
                        if (issues.Count < 20) issues.Add($"第 {lineNo} 行序号断裂：期望 #{expectedSeq}，实际 #{item.Seq}（疑似删改或重排）。");
                    }
                    if (!string.Equals(item.PrevHash, expectedPrevHash, StringComparison.OrdinalIgnoreCase))
                    {
                        entryOk = false;
                        if (issues.Count < 20) issues.Add($"第 {lineNo} 行（#{item.Seq}）前驱哈希不匹配（链条断裂）。");
                    }

                    var recomputed = ComputeEntryMac(key, item);
                    var actualBytes = Encoding.ASCII.GetBytes((item.EntryHash ?? "").ToLowerInvariant());
                    var expectedBytes = Encoding.ASCII.GetBytes(recomputed);
                    if (actualBytes.Length != expectedBytes.Length || !CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes))
                    {
                        entryOk = false;
                        if (issues.Count < 20) issues.Add($"第 {lineNo} 行（#{item.Seq}）HMAC 摘要校验失败（记录内容已被篡改）。");
                    }

                    if (entryOk) verifiedEntries++;
                    lastSeq = item.Seq;
                    lastHash = item.EntryHash ?? "";
                    expectedSeq = item.Seq + 1;
                    expectedPrevHash = lastHash;
                }

                // Verify head anchor against 0-byte clearing / tail truncation / replacement
                if (totalEntries == 0 && hasHead)
                {
                    var head = ReadHeadAnchor(headPath);
                    if (head is null || head.LastSeq > 0)
                        issues.Add($"检测到审计日志被清空或截断为 0 字节（锚点记录末条 #{head?.LastSeq ?? 0}）。");
                }
                else if (totalEntries > 0 && verifiedEntries > 0)
                {
                    if (!hasHead)
                    {
                        issues.Add("链尾锚点文件 .audit-head.json 缺失，无法排除尾部截断风险。");
                    }
                    else
                    {
                        var head = ReadHeadAnchor(headPath);
                        if (head is null || key is null)
                        {
                            issues.Add("链尾锚点文件损坏或密钥缺失。");
                        }
                        else
                        {
                            var expectedHeadMac = ComputeHeadMac(key, head.LastSeq, head.LastHash, head.HashMode);
                            var actualHeadBytes = Encoding.ASCII.GetBytes((head.HeadMac ?? "").ToLowerInvariant());
                            var expectedHeadBytes = Encoding.ASCII.GetBytes(expectedHeadMac);
                            if (actualHeadBytes.Length != expectedHeadBytes.Length || !CryptographicOperations.FixedTimeEquals(actualHeadBytes, expectedHeadBytes))
                            {
                                issues.Add("链尾锚点 .audit-head.json 签章失效（锚点已被篡改）。");
                            }
                            else if (head.LastSeq != lastSeq || !string.Equals(head.LastHash, lastHash, StringComparison.OrdinalIgnoreCase))
                            {
                                issues.Add($"检测到日志尾部截断或替换：锚点记录末条 #{head.LastSeq}，当前文件末条 #{lastSeq}。");
                            }
                        }
                    }
                }

                var isValid = issues.Count == 0 && corruptedLines == 0 && legacyUnchained == 0 && verifiedEntries == totalEntries;
                var msg = isValid
                    ? $"链式验签通过 · 共 {verifiedEntries} 条记录（末条 #{lastSeq} · {(lastHash.Length >= 12 ? lastHash[..12] : lastHash)}）"
                    : $"检测到审计日志完整性异常（有效 {verifiedEntries}/{totalEntries}，损坏 {corruptedLines}，未加签 {legacyUnchained}）：{issues.FirstOrDefault() ?? "校验未通过"}";

                return new AuditLogVerificationResult(isValid, totalEntries, verifiedEntries, legacyUnchained, corruptedLines, lastSeq, lastHash, msg, issues);
            }
            finally
            {
                if (key is not null) CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    public static List<AuditLogEntry> ReadAll(string dataDir, int maxEntries = 500)
    {
        var path = DefaultLogPath(dataDir);
        if (!File.Exists(path)) return [];
        var list = new List<AuditLogEntry>();
        lock (IoLock)
        {
            foreach (var line in File.ReadLines(path, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var item = JsonSerializer.Deserialize<AuditLogEntry>(line);
                    if (item is not null) list.Add(item);
                }
                catch { }
            }
        }
        list.Reverse();
        return list.Take(maxEntries).ToList();
    }

    public static void ExportCsv(IEnumerable<AuditLogEntry> entries, string csvPath)
    {
        static string E(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        var lines = new List<string> { "序号,时间,账号,角色,操作,详情,哈希校验码" };
        lines.AddRange(entries.Select(e => string.Join(",",
            e.Seq > 0 ? e.Seq.ToString(CultureInfo.InvariantCulture) : "",
            E(e.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")),
            E(e.User), E(e.Role), E(e.Action), E(e.Detail),
            E(string.IsNullOrWhiteSpace(e.EntryHash) ? "未加签" : e.EntryHash))));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(csvPath))!);
        File.WriteAllLines(csvPath, lines, new UTF8Encoding(true));
    }

    private static string ComputeEntryMac(byte[] key, AuditLogEntry e)
    {
        var payload = string.Join("|",
            "V1",
            e.Seq.ToString(CultureInfo.InvariantCulture),
            e.Timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            e.User ?? "",
            e.Role ?? "",
            e.Action ?? "",
            e.Detail ?? "",
            (e.PrevHash ?? "").ToLowerInvariant());
        return Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }

    private static string ComputeHeadMac(byte[] key, long lastSeq, string lastHash, string mode)
    {
        var payload = $"HEAD|V1|{lastSeq.ToString(CultureInfo.InvariantCulture)}|{(lastHash ?? "").ToLowerInvariant()}|{mode ?? ""}";
        return Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }

    private static AuditHeadAnchor? ReadHeadAnchor(string headPath)
    {
        try { return JsonSerializer.Deserialize<AuditHeadAnchor>(File.ReadAllText(headPath, Encoding.UTF8)); }
        catch { return null; }
    }

    private static void WriteHeadAnchorAtomic(string headPath, AuditHeadAnchor head)
    {
        var tmp = headPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(head, CompactJson));
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, headPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) try { File.Delete(tmp); } catch { }
        }
    }

    private static (byte[] Key, string Mode) LoadOrCreateKey(string dataDir)
    {
        var keyPath = KeyFilePath(dataDir);
        if (File.Exists(keyPath))
            return LoadExistingKey(keyPath);

        var rawKey = RandomNumberGenerator.GetBytes(32);
        string mode;
        byte[] stored;
        if (OperatingSystem.IsWindows() && TryDpapiProtect(rawKey, out var protectedBlob))
        {
            mode = HmacDpapiMode;
            stored = protectedBlob;
        }
        else
        {
            mode = HmacLocalMode;
            stored = (byte[])rawKey.Clone();
        }

        var envelope = $"{mode}:{Convert.ToBase64String(stored)}";
        var tmp = keyPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, envelope, new UTF8Encoding(false));
            File.Move(tmp, keyPath, overwrite: true);
            try { File.SetAttributes(keyPath, File.GetAttributes(keyPath) | FileAttributes.Hidden); } catch { }
        }
        finally
        {
            if (File.Exists(tmp)) try { File.Delete(tmp); } catch { }
        }
        return (rawKey, mode);
    }

    private static (byte[] Key, string Mode) LoadExistingKey(string keyPath)
    {
        var text = File.ReadAllText(keyPath, Encoding.UTF8).Trim();
        var sep = text.IndexOf(':');
        if (sep <= 0) throw new InvalidDataException("审计密钥格式无效。");
        var mode = text[..sep];
        var blob = Convert.FromBase64String(text[(sep + 1)..]);
        if (string.Equals(mode, HmacDpapiMode, StringComparison.Ordinal))
        {
            if (!OperatingSystem.IsWindows() || !TryDpapiUnprotect(blob, out var raw))
                throw new CryptographicException("DPAPI 解封审计密钥失败。");
            return (raw, mode);
        }
        if (string.Equals(mode, HmacLocalMode, StringComparison.Ordinal) && blob.Length == 32)
            return (blob, mode);
        throw new InvalidDataException($"不支持的审计密钥模式：{mode}");
    }

    private static void RecordWriteFailure(string dataDir, string action, Exception ex, string message)
    {
        lock (IoLock)
        {
            LastWriteError = message;
            FailedWriteCount++;
        }
        try
        {
            var emergencyDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlashMeasure");
            Directory.CreateDirectory(emergencyDir);
            var line = $"{DateTimeOffset.Now:O} | dataDir={dataDir} | action={action} | error={ex.GetType().Name}: {ex.Message}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(emergencyDir, "audit-write-failures.log"), line, new UTF8Encoding(false));
        }
        catch { }
        try { WriteFailed?.Invoke(message, ex); } catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn, string? szDataDescr, ref DataBlob pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn, IntPtr ppszDataDescr, ref DataBlob pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static bool TryDpapiProtect(byte[] plain, out byte[] cipher)
    {
        cipher = [];
        var inPin = GCHandle.Alloc(plain, GCHandleType.Pinned);
        var entPin = GCHandle.Alloc(DpapiEntropy, GCHandleType.Pinned);
        var outBlob = default(DataBlob);
        try
        {
            var inBlob = new DataBlob { cbData = plain.Length, pbData = inPin.AddrOfPinnedObject() };
            var entBlob = new DataBlob { cbData = DpapiEntropy.Length, pbData = entPin.AddrOfPinnedObject() };
            if (!CryptProtectData(ref inBlob, "FlashMeasureAuditKey", ref entBlob, IntPtr.Zero, IntPtr.Zero, 0x5 /* CRYPTPROTECT_UI_FORBIDDEN | CRYPTPROTECT_LOCAL_MACHINE */, out outBlob))
                return false;
            cipher = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, cipher, 0, outBlob.cbData);
            return true;
        }
        catch { return false; }
        finally
        {
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            inPin.Free();
            entPin.Free();
        }
    }

    private static bool TryDpapiUnprotect(byte[] cipher, out byte[] plain)
    {
        plain = [];
        var inPin = GCHandle.Alloc(cipher, GCHandleType.Pinned);
        var entPin = GCHandle.Alloc(DpapiEntropy, GCHandleType.Pinned);
        var outBlob = default(DataBlob);
        try
        {
            var inBlob = new DataBlob { cbData = cipher.Length, pbData = inPin.AddrOfPinnedObject() };
            var entBlob = new DataBlob { cbData = DpapiEntropy.Length, pbData = entPin.AddrOfPinnedObject() };
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, 0x1 /* CRYPTPROTECT_UI_FORBIDDEN */, out outBlob))
                return false;
            plain = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, plain, 0, outBlob.cbData);
            return true;
        }
        catch { return false; }
        finally
        {
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            inPin.Free();
            entPin.Free();
        }
    }
}

/// <summary>instrument workbench backup &amp; restore service for local configuration, programs, and calibration files (.zip).</summary>
public static class SettingsBackupService
{
    private static readonly string[] BackupExts = [".fmprog", ".fmint", ".fmrec", ".fmcal", ".dxf", ".png", ".bmp", ".jpg", ".qgsm", ".json"];
    private static readonly HashSet<string> ProtectedSecurityFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ".audit-hmac.key",
        ".audit-head.json",
        "audit-log.jsonl",
        "license.key",
        "license.key.clock"
    };

    private static bool IsProtectedSecurityFile(string pathOrRelative)
    {
        var name = Path.GetFileName(pathOrRelative ?? "");
        return !string.IsNullOrEmpty(name) && ProtectedSecurityFiles.Contains(name);
    }

    public static int ExportBackupZip(string settingsPath, string dataDir, string outputZipPath)
    {
        outputZipPath = Path.GetFullPath(outputZipPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputZipPath)!);
        var temp = outputZipPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var count = 0;
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                var fullSettings = string.IsNullOrWhiteSpace(settingsPath) ? "" : Path.GetFullPath(settingsPath);
                if (File.Exists(settingsPath))
                {
                    zip.CreateEntryFromFile(settingsPath, "options.json", CompressionLevel.Optimal);
                    count++;
                }
                if (Directory.Exists(dataDir))
                {
                    var fullRoot = Path.GetFullPath(dataDir);
                    foreach (var file in Directory.EnumerateFiles(fullRoot, "*", SearchOption.AllDirectories))
                    {
                        if (!string.IsNullOrEmpty(fullSettings) && string.Equals(Path.GetFullPath(file), fullSettings, StringComparison.OrdinalIgnoreCase))
                            continue;
                        var rel = Path.GetRelativePath(fullRoot, file).Replace('\\', '/');
                        if (IsProtectedSecurityFile(rel)) continue;
                        // Skip large transient records/setup-trials logs during config/program backup
                        if (rel.StartsWith("records/", StringComparison.OrdinalIgnoreCase) ||
                            rel.StartsWith("setup-trials/", StringComparison.OrdinalIgnoreCase) ||
                            rel.StartsWith("single-results/", StringComparison.OrdinalIgnoreCase) ||
                            rel.StartsWith("sequence-details/", StringComparison.OrdinalIgnoreCase)) continue;
                        var ext = Path.GetExtension(file).ToLowerInvariant();
                        if (!BackupExts.Contains(ext) && !rel.Contains(".assets/", StringComparison.OrdinalIgnoreCase)) continue;
                        zip.CreateEntryFromFile(file, "data/" + rel, CompressionLevel.Optimal);
                        count++;
                    }
                }
            }
            File.Move(temp, outputZipPath, true);
            return count;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static bool TryResolveSafeZipPath(string rootDir, string relativePath, out string destFullPath)
    {
        destFullPath = "";
        if (string.IsNullOrWhiteSpace(relativePath)) return false;
        var norm = relativePath.Replace('\\', '/');
        if (norm.StartsWith('/') || norm.Contains("..", StringComparison.Ordinal) || norm.Contains(':') || Path.IsPathRooted(norm))
            return false;
        var rootFull = Path.GetFullPath(rootDir);
        var rootPrefix = rootFull.EndsWith(Path.DirectorySeparatorChar) ? rootFull : rootFull + Path.DirectorySeparatorChar;
        var dest = Path.GetFullPath(Path.Combine(rootFull, norm));
        if (!dest.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) return false;
        destFullPath = dest;
        return true;
    }

    public static int ImportBackupZip(string zipPath, string targetDataDir, string? targetSettingsPath = null, bool allowOverwriteSecurity = false)
    {
        if (!File.Exists(zipPath)) throw new FileNotFoundException("备份包文件不存在。", zipPath);
        targetDataDir = Path.GetFullPath(targetDataDir);
        Directory.CreateDirectory(targetDataDir);
        var count = 0;
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var norm = entry.FullName.Replace('\\', '/');
            if (norm.Contains("..", StringComparison.Ordinal)) continue;
            if (norm.Equals("options.json", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(targetSettingsPath))
            {
                var fullTargetSettings = Path.GetFullPath(targetSettingsPath);
                Directory.CreateDirectory(Path.GetDirectoryName(fullTargetSettings)!);
                LocalSettings? existingSecurity = null;
                if (!allowOverwriteSecurity && File.Exists(fullTargetSettings))
                {
                    try { existingSecurity = LocalSettingsStore.Load(fullTargetSettings); }
                    catch { }
                }
                var tmpSettings = fullTargetSettings + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    entry.ExtractToFile(tmpSettings, true);
                    var validated = LocalSettingsStore.Load(tmpSettings);
                    validated.DataDirectory = targetDataDir;
                    if (existingSecurity is not null)
                    {
                        validated.AccessProtection = existingSecurity.AccessProtection;
                        validated.MultiUserEnabled = existingSecurity.MultiUserEnabled;
                        validated.Users = existingSecurity.Users;
                    }
                    LocalSettingsStore.Save(validated, fullTargetSettings);
                }
                finally { if (File.Exists(tmpSettings)) File.Delete(tmpSettings); }
                count++;
                continue;
            }
            if (norm.StartsWith("data/", StringComparison.OrdinalIgnoreCase))
            {
                var rel = norm[5..];
                if (IsProtectedSecurityFile(rel)) continue;
                if (!TryResolveSafeZipPath(targetDataDir, rel, out var dest)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, true);
                count++;
            }
        }
        return count;
    }

    public static void ExportSingleProgramZip(string programPath, string outputZipPath)
    {
        programPath = Path.GetFullPath(programPath);
        if (!File.Exists(programPath)) throw new FileNotFoundException("程序文件不存在。", programPath);
        var assetsDir = programPath + ".assets";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputZipPath))!);
        var temp = outputZipPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                var fileName = Path.GetFileName(programPath);
                zip.CreateEntryFromFile(programPath, fileName, CompressionLevel.Optimal);
                if (Directory.Exists(assetsDir))
                {
                    foreach (var f in Directory.EnumerateFiles(assetsDir, "*", SearchOption.AllDirectories))
                    {
                        var rel = Path.GetRelativePath(assetsDir, f).Replace('\\', '/');
                        zip.CreateEntryFromFile(f, fileName + ".assets/" + rel, CompressionLevel.Optimal);
                    }
                }
            }
            File.Move(temp, outputZipPath, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static string ImportSingleProgramZip(string zipPath, string targetDir)
    {
        if (!File.Exists(zipPath)) throw new FileNotFoundException("程序包文件不存在。", zipPath);
        targetDir = Path.GetFullPath(targetDir);
        Directory.CreateDirectory(targetDir);
        string? mainProgram = null;
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var norm = entry.FullName.Replace('\\', '/');
            if (!TryResolveSafeZipPath(targetDir, norm, out var dest)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, true);
            var ext = Path.GetExtension(dest).ToLowerInvariant();
            if (mainProgram is null && ext is ".fmprog" or ".fmint" or ".fmrec" && !norm.Contains(".assets/", StringComparison.OrdinalIgnoreCase))
                mainProgram = dest;
        }
        return mainProgram ?? throw new InvalidDataException("程序包中未找到有效的 .fmprog / .fmint / .fmrec 文件。");
    }
}
