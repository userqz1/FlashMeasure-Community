using System.Security.Cryptography;

namespace FlashMeasure.Core.Communication;

public sealed class ProgramSlotMapping
{
    public int SlotNumber { get; set; } = 1;
    public string ProgramPath { get; set; } = "";
    public string Label { get; set; } = "";

    public ProgramSlotMapping Clone() => new()
    {
        SlotNumber = SlotNumber,
        ProgramPath = ProgramPath,
        Label = Label
    };
}

/// <summary>Persistent configuration for built-in Industrial Communication Services (TCP ASCII, Modbus-TCP, HTTP REST).</summary>
public sealed class CommunicationSettings
{
    public bool AutoStart { get; set; }
    public string BindAddress { get; set; } = "127.0.0.1"; // "127.0.0.1" (local) or "0.0.0.0" (LAN PLC/MES)
    public bool TcpEnabled { get; set; } = true;
    public int TcpPort { get; set; } = 8500;
    public string TcpDelimiter { get; set; } = ",";
    public bool ModbusEnabled { get; set; } = true;
    public int ModbusPort { get; set; } = 5020;
    public byte ModbusUnitId { get; set; } = 1;
    public bool HttpEnabled { get; set; } = true;
    public int HttpPort { get; set; } = 8580;
    public string ApiToken { get; set; } = "";
    public List<ProgramSlotMapping> ProgramSlots { get; set; } = [];

    public static string GenerateApiToken() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    public CommunicationSettings Clone() => new()
    {
        AutoStart = AutoStart,
        BindAddress = BindAddress,
        TcpEnabled = TcpEnabled,
        TcpPort = TcpPort,
        TcpDelimiter = TcpDelimiter,
        ModbusEnabled = ModbusEnabled,
        ModbusPort = ModbusPort,
        ModbusUnitId = ModbusUnitId,
        HttpEnabled = HttpEnabled,
        HttpPort = HttpPort,
        ApiToken = ApiToken,
        ProgramSlots = (ProgramSlots ?? []).Select(s => s.Clone()).ToList()
    };

    public void Normalize()
    {
        BindAddress = string.Equals(BindAddress?.Trim(), "0.0.0.0", StringComparison.Ordinal) ? "0.0.0.0" : "127.0.0.1";
        TcpPort = Math.Clamp(TcpPort, 1024, 65535);
        ModbusPort = Math.Clamp(ModbusPort, 1, 65535);
        HttpPort = Math.Clamp(HttpPort, 1024, 65535);
        if (ModbusUnitId == 0) ModbusUnitId = 1;
        if (TcpDelimiter is not ("," or ";" or "\t" or " ")) TcpDelimiter = ",";
        ApiToken = (ApiToken ?? "").Trim();
        if (string.Equals(BindAddress, "0.0.0.0", StringComparison.Ordinal) && string.IsNullOrEmpty(ApiToken))
            ApiToken = GenerateApiToken();
        ProgramSlots ??= [];
    }
}

public sealed record CommLogEntry(
    DateTimeOffset Timestamp,
    string Protocol,
    string Direction,
    string Remote,
    string Message)
{
    public string TimeText => Timestamp.ToString("HH:mm:ss.fff");
}

public sealed class RemoteStatusSnapshot
{
    public bool Ready { get; init; }
    public bool Busy { get; init; }
    public string Mode { get; init; } = "setup";
    public string ProgramName { get; init; } = "";
    public string ProgramPath { get; init; } = "";
    public int ActiveSlot { get; init; }
    public int OkCount { get; init; }
    public int NgCount { get; init; }
    public string LotNumber { get; init; } = "";
    public string SerialNumber { get; init; } = "";
    public string OperatorName { get; init; } = "";
    public string LastVerdict { get; init; } = "NONE";
    public bool LastHasWarning { get; init; }
    public double LastElapsedMs { get; init; }
    public int CycleSequence { get; init; }
    public RunResult? LastRun { get; init; }
}

public sealed record RemoteCommandOutcome(
    bool Success,
    int ErrorCode,
    string Message,
    RemoteStatusSnapshot? Snapshot = null,
    RunResult? Result = null,
    string? SavedPath = null)
{
    public static RemoteCommandOutcome Ok(string message, RemoteStatusSnapshot? snap = null, RunResult? result = null, string? savedPath = null)
        => new(true, 0, message, snap, result, savedPath);

    public static RemoteCommandOutcome Fail(int code, string message, RemoteStatusSnapshot? snap = null)
        => new(false, code, message, snap);
}

/// <summary>Host contract implemented by MainWindow (or a headless runtime) to execute remote PLC/MES commands safely.</summary>
public interface ICommunicationHost
{
    Task<RemoteStatusSnapshot> GetStatusAsync();
    Task<RemoteCommandOutcome> LoadProgramAsync(string programQueryOrPath, int? slotNumber = null);
    Task<RemoteCommandOutcome> TriggerMeasureAsync(string? imagePath = null, bool captureCamera = false);
    Task<RemoteCommandOutcome> SetMetadataAsync(string? lot = null, string? serial = null, string? op = null);
    Task<RemoteCommandOutcome> SaveAnnotatedImageAsync(string outputPath);
    Task<byte[]?> GetLatestAnnotatedPngAsync();
    Task<RemoteCommandOutcome> ResetCountersAsync();
    Task<IReadOnlyList<string>> ListLocalProgramsAsync();
}
