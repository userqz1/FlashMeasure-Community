namespace FlashMeasure.Core.Licensing;

public enum LicenseMode
{
    Unrestricted = 0,
    OfflineTimedCode = 1,
    OfflinePermanentBound = 2,
    HardwareDongle = 3
}

public enum LicenseState
{
    Valid = 0,
    UnrestrictedDev = 1,
    Expired = 2,
    MachineMismatch = 3,
    InvalidSignature = 4,
    NotActivated = 5
}

public sealed record LicenseInfo(
    LicenseState State,
    LicenseMode Mode,
    string CustomerName,
    string MachineFingerprint,
    DateTimeOffset? ExpiresAtUtc,
    string Features,
    string Message)
{
    public bool IsOperational => State is LicenseState.Valid or LicenseState.UnrestrictedDev;
}

/// <summary>
/// Pluggable commercial licensing abstraction.
/// Supports offline ECDSA P-256 timed/hardware-bound codes or future USB hardware dongles
/// without modifying metrology engine or UI workflows.
/// </summary>
public interface ILicenseProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    string GetMachineFingerprint();
    LicenseInfo Validate();
    LicenseInfo Activate(string licenseCode);
    void ClearActivation();
}

/// <summary>Default non-blocking provider for development, offline demos, and evaluation builds.</summary>
public sealed class UnrestrictedLicenseProvider : ILicenseProvider
{
    public string ProviderId => "unrestricted";
    public string DisplayName => "开发 / 演示无限制模式";
    public string GetMachineFingerprint() => MachineFingerprint.GetCurrent();

    public LicenseInfo Validate() => new(
        LicenseState.UnrestrictedDev,
        LicenseMode.Unrestricted,
        "评估版用户",
        GetMachineFingerprint(),
        null,
        "ALL",
        "本地评估授权模式（部署 license-pubkey.pem 后自动启用 ECDSA 离线授权校验）");

    public LicenseInfo Activate(string licenseCode) => Validate();
    public void ClearActivation() { }
}

/// <summary>Placeholder slot for future USB hardware dongle integration (e.g. SenseLock / Sentinel).</summary>
public sealed class HardwareDongleLicenseProvider : ILicenseProvider
{
    public string ProviderId => "hardware-dongle";
    public string DisplayName => "USB 硬件加密狗授权（预留接口）";
    public string GetMachineFingerprint() => MachineFingerprint.GetCurrent();

    public LicenseInfo Validate() => new(
        LicenseState.NotActivated,
        LicenseMode.HardwareDongle,
        "",
        GetMachineFingerprint(),
        null,
        "",
        "尚未接入具体型号 USB 加密狗运行库；请在出货前挂载加密狗 SDK 实现 ILicenseProvider。");

    public LicenseInfo Activate(string licenseCode) => Validate();
    public void ClearActivation() { }
}

/// <summary>Process-wide licensing service facade (swap Current at startup when shipping commercial locked builds).</summary>
public static class LicenseService
{
    private static ILicenseProvider _current = new UnrestrictedLicenseProvider();

    public static ILicenseProvider Current
    {
        get => _current;
        set => _current = value ?? throw new ArgumentNullException(nameof(value));
    }

    public static bool EnforceAtStartup { get; set; }
}
