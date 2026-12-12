using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace FlashMeasure.Core.Licensing;

/// <summary>
/// Deterministic machine fingerprint (FM-XXXX-XXXX-XXXX-XXXX) using pure .NET 8 BCL SHA-256.
/// Anchors on Windows Cryptography MachineGuid + system volume serial rather than volatile NIC MACs
/// so USB adapters, VPNs, Hyper-V, or Docker virtual Ethernet cards never invalidate customer licenses.
/// </summary>
public static class MachineFingerprint
{
    private static string? _cached;

    public static string GetCurrent()
    {
        if (!string.IsNullOrEmpty(_cached)) return _cached;
        var machineAnchor = TryReadStableOsAnchor();
        var volumeAnchor = TryReadSystemVolumeSerial();
        var raw = string.Join("|",
            "FlashMeasure-V2",
            machineAnchor,
            volumeAnchor,
            Environment.ProcessorCount.ToString(),
            Environment.Is64BitOperatingSystem ? "x64" : "x86");
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        var hex = Convert.ToHexString(hash.AsSpan(0, 8));
        _cached = $"FM-{hex[0..4]}-{hex[4..8]}-{hex[8..12]}-{hex[12..16]}";
        return _cached;
    }

    private static string TryReadStableOsAnchor()
    {
        if (OperatingSystem.IsWindows())
        {
            var guid = TryReadWindowsMachineGuid();
            if (!string.IsNullOrWhiteSpace(guid)) return "win-guid:" + guid.Trim().ToLowerInvariant();
        }
        return "host:" + Environment.MachineName + ":" + Environment.UserDomainName;
    }

    private static string TryReadSystemVolumeSerial()
    {
        if (!OperatingSystem.IsWindows()) return "vol:none";
        try
        {
            var sysDrive = Path.GetPathRoot(Environment.SystemDirectory);
            if (string.IsNullOrWhiteSpace(sysDrive)) sysDrive = @"C:\";
            if (GetVolumeInformationW(sysDrive, null, 0, out var serial, out _, out _, null, 0) && serial != 0)
                return $"vol:{serial:X8}";
        }
        catch { }
        return "vol:unknown";
    }

    private static string? TryReadWindowsMachineGuid()
    {
        const uint HKEY_LOCAL_MACHINE = 0x80000002;
        const int KEY_READ = 0x20019;
        const int KEY_WOW64_64KEY = 0x0100;
        var hKey = IntPtr.Zero;
        try
        {
            if (RegOpenKeyExW((UIntPtr)HKEY_LOCAL_MACHINE, @"SOFTWARE\Microsoft\Cryptography", 0, KEY_READ | KEY_WOW64_64KEY, out hKey) != 0)
                return null;
            uint type = 0;
            uint size = 0;
            if (RegQueryValueExW(hKey, "MachineGuid", IntPtr.Zero, ref type, null, ref size) != 0 || size < 4 || size > 1024)
                return null;
            var buf = new byte[size];
            if (RegQueryValueExW(hKey, "MachineGuid", IntPtr.Zero, ref type, buf, ref size) != 0)
                return null;
            return Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hKey != IntPtr.Zero) try { RegCloseKey(hKey); } catch { }
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegOpenKeyExW(UIntPtr hKey, string subKey, int ulOptions, int samDesired, out IntPtr hkResult);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegQueryValueExW(IntPtr hKey, string lpValueName, IntPtr lpReserved, ref uint lpType, byte[]? lpData, ref uint lpcbData);

    [DllImport("advapi32.dll")]
    private static extern int RegCloseKey(IntPtr hKey);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetVolumeInformationW(
        string lpRootPathName, StringBuilder? lpVolumeNameBuffer, int nVolumeNameSize,
        out uint lpVolumeSerialNumber, out uint lpMaximumComponentLength, out uint lpFileSystemFlags,
        StringBuilder? lpFileSystemNameBuffer, int nFileSystemNameSize);
}
