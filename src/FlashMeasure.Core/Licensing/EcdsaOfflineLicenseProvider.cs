using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FlashMeasure.Core.Licensing;

public sealed class OfflineLicensePayload
{
    public int Version { get; set; } = 1;
    public string Mode { get; set; } = "permanent"; // "timed" | "permanent"
    public string MachineFingerprint { get; set; } = "*";
    public string CustomerName { get; set; } = "";
    public DateTimeOffset? ExpiresAtUtc { get; set; }
    public string Features { get; set; } = "ALL";
    public string TokenId { get; set; } = "";
}

/// <summary>
/// Pure .NET 8 ECDSA P-256 (SHA-256) offline license provider supporting both
/// timed one-time activation codes and permanent machine-fingerprint bound licenses.
/// Token format: FM1.&lt;base64url(payloadJson)&gt;.&lt;base64url(ecdsaP256Signature)&gt;
/// </summary>
public sealed class EcdsaOfflineLicenseProvider : ILicenseProvider
{
    private const string TokenPrefix = "FM1";
    private static readonly TimeSpan ClockRollbackTolerance = TimeSpan.FromMinutes(15);
    private readonly byte[] _publicKeySpkiDer;
    private readonly string _storagePath;
    private readonly string _clockMarkPath;
    private readonly Func<string> _fingerprintSource;
    private readonly Func<DateTimeOffset> _clockUtc;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public string ProviderId => "ecdsa-p256-offline";
    public string DisplayName => "ECDSA P-256 离线授权（限时码 / 永久硬件绑定）";

    public EcdsaOfflineLicenseProvider(
        byte[] publicKeySpkiDer,
        string? storagePath = null,
        Func<string>? fingerprintSource = null,
        Func<DateTimeOffset>? clockUtc = null)
    {
        ArgumentNullException.ThrowIfNull(publicKeySpkiDer);
        if (publicKeySpkiDer.Length == 0) throw new ArgumentException("ECDSA 公钥不能为空。", nameof(publicKeySpkiDer));
        _publicKeySpkiDer = (byte[])publicKeySpkiDer.Clone();
        _storagePath = !string.IsNullOrWhiteSpace(storagePath)
            ? Path.GetFullPath(storagePath)
            : Path.Combine(LocalSettingsStore.ResolveDefaultDataDirectory(), "license.key");
        _clockMarkPath = _storagePath + ".clock";
        _fingerprintSource = fingerprintSource ?? MachineFingerprint.GetCurrent;
        _clockUtc = clockUtc ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Loads an ECDSA P-256 public key from PEM (-----BEGIN PUBLIC KEY-----) or raw Base64 SPKI DER.</summary>
    public static byte[] ParsePublicKeyPem(string pemOrBase64)
    {
        if (string.IsNullOrWhiteSpace(pemOrBase64))
            throw new ArgumentException("公钥内容为空。", nameof(pemOrBase64));
        using var ecdsa = ECDsa.Create();
        var trimmed = pemOrBase64.Trim();
        if (trimmed.Contains("BEGIN PUBLIC KEY", StringComparison.Ordinal))
            ecdsa.ImportFromPem(trimmed);
        else
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(trimmed), out _);
        return ecdsa.ExportSubjectPublicKeyInfo();
    }

    /// <summary>
    /// Searches for a deployed <c>license-pubkey.pem</c> (in app dir or ProgramData\FlashMeasure) and,
    /// if found, configures <see cref="LicenseService"/> for mandatory offline ECDSA activation at startup.
    /// </summary>
    public static bool TryConfigureFromPublicKeyFile(string? explicitPemPath = null, string? storagePath = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitPemPath)) candidates.Add(explicitPemPath);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "license-pubkey.pem"));
        candidates.Add(Path.Combine(LocalSettingsStore.ResolveDefaultDataDirectory(), "license-pubkey.pem"));

        foreach (var path in candidates)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
            var spki = ParsePublicKeyPem(File.ReadAllText(path, Encoding.UTF8));
            LicenseService.Current = new EcdsaOfflineLicenseProvider(spki, storagePath);
            LicenseService.EnforceAtStartup = true;
            return true;
        }
        return false;
    }

    public string GetMachineFingerprint() => _fingerprintSource();

    public LicenseInfo Validate()
    {
        var fp = GetMachineFingerprint();
        if (!File.Exists(_storagePath))
            return new LicenseInfo(LicenseState.NotActivated, LicenseMode.OfflinePermanentBound, "", fp, null, "", "尚未激活商业授权，请输入离线授权码。");

        try
        {
            var token = File.ReadAllText(_storagePath, Encoding.UTF8).Trim();
            var now = _clockUtc();
            var info = VerifyToken(token, _publicKeySpkiDer, fp, now);
            if (info.State == LicenseState.Valid && info.Mode == LicenseMode.OfflineTimedCode)
            {
                if (IsClockRolledBack(now, fp, out var highWater))
                {
                    return new LicenseInfo(LicenseState.Expired, info.Mode, info.CustomerName, fp, info.ExpiresAtUtc, info.Features,
                        $"检测到系统时钟被回拨（当前 {now.ToLocalTime():yyyy-MM-dd HH:mm} 早于历史运行时间 {highWater.ToLocalTime():yyyy-MM-dd HH:mm}），限时授权已锁定。");
                }
                UpdateClockHighWaterMark(now, fp);
            }
            return info;
        }
        catch (Exception ex)
        {
            return new LicenseInfo(LicenseState.InvalidSignature, LicenseMode.OfflinePermanentBound, "", fp, null, "", "读取授权文件失败：" + ex.Message);
        }
    }

    public LicenseInfo Activate(string licenseCode)
    {
        var fp = GetMachineFingerprint();
        var now = _clockUtc();
        var result = VerifyToken(licenseCode, _publicKeySpkiDer, fp, now);
        if (result.State == LicenseState.Valid)
        {
            if (result.Mode == LicenseMode.OfflineTimedCode && IsClockRolledBack(now, fp, out var highWater))
            {
                return new LicenseInfo(LicenseState.Expired, result.Mode, result.CustomerName, fp, result.ExpiresAtUtc, result.Features,
                    $"检测到系统时钟被回拨（早于 {highWater.ToLocalTime():yyyy-MM-dd HH:mm}），请先校准系统时间后再激活限时授权。");
            }
            AtomicWriteUtf8(_storagePath, licenseCode.Trim());
            if (result.Mode == LicenseMode.OfflineTimedCode)
                UpdateClockHighWaterMark(now, fp);
        }
        return result;
    }

    public void ClearActivation()
    {
        try { if (File.Exists(_storagePath)) File.Delete(_storagePath); } catch { }
    }

    private bool IsClockRolledBack(DateTimeOffset nowUtc, string fp, out DateTimeOffset highWaterUtc)
    {
        highWaterUtc = DateTimeOffset.MinValue;
        try
        {
            if (!File.Exists(_clockMarkPath)) return false;
            var line = File.ReadAllText(_clockMarkPath, Encoding.UTF8).Trim();
            var parts = line.Split('|');
            if (parts.Length != 2 || !long.TryParse(parts[0], out var ticks)) return false;
            var expectedMac = ComputeClockMac(ticks, fp);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(parts[1]), Encoding.ASCII.GetBytes(expectedMac)))
                return false;
            highWaterUtc = new DateTimeOffset(ticks, TimeSpan.Zero);
            return nowUtc < highWaterUtc - ClockRollbackTolerance;
        }
        catch
        {
            return false;
        }
    }

    private void UpdateClockHighWaterMark(DateTimeOffset nowUtc, string fp)
    {
        try
        {
            var ticks = nowUtc.UtcTicks;
            if (IsClockRolledBack(nowUtc, fp, out var existing)) return;
            if (existing.UtcTicks >= ticks) return;
            var mac = ComputeClockMac(ticks, fp);
            AtomicWriteUtf8(_clockMarkPath, $"{ticks}|{mac}");
        }
        catch { }
    }

    private string ComputeClockMac(long utcTicks, string fp)
    {
        var key = SHA256.HashData(_publicKeySpkiDer);
        using var hmac = new HMACSHA256(key);
        var mac = hmac.ComputeHash(Encoding.UTF8.GetBytes($"FM-CLOCK-V1|{fp}|{utcTicks}"));
        return Convert.ToHexString(mac);
    }

    private static void AtomicWriteUtf8(string destinationPath, string content)
    {
        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        var temp = destinationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var bytes = new UTF8Encoding(false).GetBytes(content);
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
            File.Move(temp, destinationPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    /// <summary>Signs a license payload using an ECDSA P-256 private key (for keygen tools and verification tests).</summary>
    public static string SignToken(OfflineLicensePayload payload, ECDsa privateKey)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(privateKey);
        var payloadBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts));
        var signature = privateKey.SignData(payloadBytes, HashAlgorithmName.SHA256);
        return $"{TokenPrefix}.{Base64UrlEncode(payloadBytes)}.{Base64UrlEncode(signature)}";
    }

    /// <summary>Verifies an ECDSA P-256 offline license token against public key, machine fingerprint, and UTC time.</summary>
    public static LicenseInfo VerifyToken(string? token, byte[] publicKeySpkiDer, string currentFingerprint, DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        if (string.IsNullOrWhiteSpace(token))
            return new LicenseInfo(LicenseState.NotActivated, LicenseMode.OfflinePermanentBound, "", currentFingerprint, null, "", "授权码为空。");

        var parts = token.Trim().Split('.');
        if (parts.Length != 3 || !string.Equals(parts[0], TokenPrefix, StringComparison.Ordinal))
            return new LicenseInfo(LicenseState.InvalidSignature, LicenseMode.OfflinePermanentBound, "", currentFingerprint, null, "", "授权码格式无效（应为 FM1.<payload>.<sig>）。");

        byte[] payloadBytes, sigBytes;
        try
        {
            payloadBytes = Base64UrlDecode(parts[1]);
            sigBytes = Base64UrlDecode(parts[2]);
        }
        catch
        {
            return new LicenseInfo(LicenseState.InvalidSignature, LicenseMode.OfflinePermanentBound, "", currentFingerprint, null, "", "授权码 Base64 编码损坏。");
        }

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(publicKeySpkiDer, out _);
            if (!ecdsa.VerifyData(payloadBytes, sigBytes, HashAlgorithmName.SHA256))
                return new LicenseInfo(LicenseState.InvalidSignature, LicenseMode.OfflinePermanentBound, "", currentFingerprint, null, "", "授权码数字签名校验失败，请核对是否被篡改。");
        }
        catch (Exception ex)
        {
            return new LicenseInfo(LicenseState.InvalidSignature, LicenseMode.OfflinePermanentBound, "", currentFingerprint, null, "", "公钥或签名结构无效：" + ex.Message);
        }

        OfflineLicensePayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<OfflineLicensePayload>(payloadBytes, JsonOpts);
        }
        catch
        {
            return new LicenseInfo(LicenseState.InvalidSignature, LicenseMode.OfflinePermanentBound, "", currentFingerprint, null, "", "授权载荷 JSON 解析失败。");
        }
        if (payload is null || payload.Version != 1)
            return new LicenseInfo(LicenseState.InvalidSignature, LicenseMode.OfflinePermanentBound, "", currentFingerprint, null, "", "不支持的授权码版本。");

        var isTimed = string.Equals(payload.Mode, "timed", StringComparison.OrdinalIgnoreCase);
        var mode = isTimed ? LicenseMode.OfflineTimedCode : LicenseMode.OfflinePermanentBound;

        var boundFp = (payload.MachineFingerprint ?? "").Trim();
        if (!string.IsNullOrEmpty(boundFp) && boundFp != "*" &&
            !string.Equals(boundFp, currentFingerprint, StringComparison.OrdinalIgnoreCase))
        {
            return new LicenseInfo(LicenseState.MachineMismatch, mode, payload.CustomerName, currentFingerprint, payload.ExpiresAtUtc, payload.Features,
                $"授权码已绑定至其他设备（目标 {boundFp}，本机 {currentFingerprint}）。");
        }

        if (payload.ExpiresAtUtc is DateTimeOffset exp && now > exp)
        {
            return new LicenseInfo(LicenseState.Expired, mode, payload.CustomerName, currentFingerprint, exp, payload.Features,
                $"授权已于 {exp.ToLocalTime():yyyy-MM-dd HH:mm} 到期，请续期或输入永久授权码。");
        }

        var msg = mode == LicenseMode.OfflineTimedCode && payload.ExpiresAtUtc is DateTimeOffset expOk
            ? $"离线限时授权有效（{payload.CustomerName} · 有效期至 {expOk.ToLocalTime():yyyy-MM-dd}）"
            : $"永久硬件绑定授权有效（{payload.CustomerName} · 设备 {currentFingerprint}）";

        return new LicenseInfo(LicenseState.Valid, mode, payload.CustomerName, currentFingerprint, payload.ExpiresAtUtc, payload.Features, msg);
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string s)
    {
        var padded = s.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2: padded += "=="; break;
            case 3: padded += "="; break;
        }
        return Convert.FromBase64String(padded);
    }
}
