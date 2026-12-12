using System.Net;

namespace FlashMeasure.Core.Communication;

/// <summary>
/// Unified background Industrial Communication Service orchestrating TCP/IP ASCII, Modbus-TCP, and HTTP/JSON REST servers.
/// Thread-safe, zero external dependencies, non-intrusive to the WPF UI.
/// </summary>
public sealed class IndustrialCommService : IDisposable
{
    private readonly object _logLock = new();
    private readonly object _lifecycleLock = new();
    private readonly LinkedList<CommLogEntry> _logs = new();
    private const int MaxLogs = 300;

    private TcpCommandServer? _tcp;
    private ModbusTcpServer? _modbus;
    private HttpApiServer? _http;
    private CommunicationSettings _settings;

    public ICommunicationHost Host { get; }
    public CommunicationSettings Settings => _settings;

    public bool TcpRunning => _tcp?.IsRunning == true;
    public bool ModbusRunning => _modbus?.IsRunning == true;
    public bool HttpRunning => _http?.IsRunning == true;
    public bool IsRunning => TcpRunning || ModbusRunning || HttpRunning;

    public event Action<CommLogEntry>? LogAdded;
    public event Action? StateChanged;

    public IndustrialCommService(ICommunicationHost host, CommunicationSettings? settings = null)
    {
        Host = host ?? throw new ArgumentNullException(nameof(host));
        _settings = (settings ?? new CommunicationSettings()).Clone();
        _settings.Normalize();
    }

    public IReadOnlyList<CommLogEntry> GetLogsSnapshot()
    {
        lock (_logLock) { return _logs.ToList(); }
    }

    public void ClearLogs()
    {
        lock (_logLock) { _logs.Clear(); }
    }

    public void Log(string protocol, string direction, string remote, string message)
    {
        var entry = new CommLogEntry(DateTimeOffset.Now, protocol, direction, remote, message);
        lock (_logLock)
        {
            _logs.AddLast(entry);
            while (_logs.Count > MaxLogs) _logs.RemoveFirst();
        }
        LogAdded?.Invoke(entry);
    }

    public (bool AllStarted, List<string> Errors) UpdateSettings(CommunicationSettings settings, bool restartIfRunning = true)
    {
        lock (_lifecycleLock)
        {
            var wasRunning = IsRunning;
            if (wasRunning && restartIfRunning) Stop();
            _settings = settings.Clone();
            _settings.Normalize();
            if (wasRunning && restartIfRunning) return Start();
            StateChanged?.Invoke();
            return (true, []);
        }
    }

    public (bool AllStarted, List<string> Errors) Start()
    {
        lock (_lifecycleLock)
        {
            Stop();
            _settings.Normalize();
            var errors = new List<string>();
            var bindIp = IPAddress.TryParse(_settings.BindAddress, out var parsed) ? parsed : IPAddress.Loopback;

            if (_settings.TcpEnabled)
            {
                try
                {
                    _tcp = new TcpCommandServer(this, bindIp, _settings.TcpPort, _settings.TcpDelimiter);
                    _tcp.Start();
                }
                catch (Exception ex)
                {
                    _tcp?.Dispose(); _tcp = null;
                    errors.Add($"TCP:{_settings.TcpPort} — {ex.Message}");
                    Log("TCP", "ERR", $"{bindIp}:{_settings.TcpPort}", ex.Message);
                }
            }

            if (_settings.ModbusEnabled)
            {
                try
                {
                    _modbus = new ModbusTcpServer(this, bindIp, _settings.ModbusPort, _settings.ModbusUnitId);
                    _modbus.Start();
                }
                catch (Exception ex)
                {
                    _modbus?.Dispose(); _modbus = null;
                    errors.Add($"Modbus:{_settings.ModbusPort} — {ex.Message}");
                    Log("MODBUS", "ERR", $"{bindIp}:{_settings.ModbusPort}", ex.Message);
                }
            }

            if (_settings.HttpEnabled)
            {
                try
                {
                    _http = new HttpApiServer(this, bindIp, _settings.HttpPort);
                    _http.Start();
                }
                catch (Exception ex)
                {
                    _http?.Dispose(); _http = null;
                    errors.Add($"HTTP:{_settings.HttpPort} — {ex.Message}");
                    Log("HTTP", "ERR", $"{bindIp}:{_settings.HttpPort}", ex.Message);
                }
            }

            _ = SyncSnapshotToModbusAsync();
            StateChanged?.Invoke();
            return (errors.Count == 0, errors);
        }
    }

    public void Stop()
    {
        lock (_lifecycleLock)
        {
            var was = IsRunning;
            _tcp?.Dispose(); _tcp = null;
            _modbus?.Dispose(); _modbus = null;
            _http?.Dispose(); _http = null;
            if (was)
            {
                Log("SYS", "SYS", "local", "Industrial communication services stopped");
                StateChanged?.Invoke();
            }
        }
    }

    /// <summary>Updates Modbus-TCP register mirror whenever a manual or remote measurement finishes.</summary>
    public void PublishSnapshot(RemoteStatusSnapshot snap, int errorCode = 0, bool markDone = true)
    {
        _modbus?.UpdateFromSnapshot(snap, errorCode, markDone);
    }

    public async Task SyncSnapshotToModbusAsync()
    {
        if (_modbus is null) return;
        try
        {
            var snap = await Host.GetStatusAsync();
            _modbus.UpdateFromSnapshot(snap, 0, markDone: false);
        }
        catch { }
    }

    /// <summary>Resolves slot numbers (e.g. "1" or "001") via ProgramSlots before forwarding to Host.</summary>
    public async Task<RemoteCommandOutcome> ExecuteLoadProgramAsync(string queryOrSlot)
    {
        var trimmed = (queryOrSlot ?? "").Trim();
        int? slotNum = null;
        var resolvedTarget = trimmed;
        if (int.TryParse(trimmed, out var parsedSlot) && parsedSlot > 0)
        {
            slotNum = parsedSlot;
            var mapped = _settings.ProgramSlots.FirstOrDefault(s => s.SlotNumber == parsedSlot && !string.IsNullOrWhiteSpace(s.ProgramPath));
            if (mapped is null)
            {
                var snap = await Host.GetStatusAsync();
                var fail = RemoteCommandOutcome.Fail(2, $"Program slot {parsedSlot} is not configured.", snap);
                PublishSnapshot(snap, fail.ErrorCode, markDone: false);
                return fail;
            }
            resolvedTarget = mapped.ProgramPath;
        }
        var outcome = await Host.LoadProgramAsync(resolvedTarget, slotNum);
        if (outcome.Snapshot is not null) PublishSnapshot(outcome.Snapshot, outcome.Success ? 0 : outcome.ErrorCode, markDone: false);
        return outcome;
    }

    public async Task<RemoteCommandOutcome> ExecuteTriggerMeasureAsync(string? imagePath, bool captureCamera)
    {
        var outcome = await Host.TriggerMeasureAsync(imagePath, captureCamera);
        if (!outcome.Success && outcome.Snapshot is not null)
            PublishSnapshot(outcome.Snapshot, outcome.ErrorCode, markDone: true);
        return outcome;
    }

    /// <summary>Executes an ASCII command directly (used by the built-in Communication Console simulator).</summary>
    public async Task<string> ExecuteLocalAsciiCommandAsync(string commandLine)
    {
        var trimmed = (commandLine ?? "").Trim();
        if (trimmed.Length == 0) return "";
        Log("TEST", "RX", "console", trimmed);
        var processor = _tcp ?? new TcpCommandServer(this, IPAddress.Loopback, _settings.TcpPort, _settings.TcpDelimiter);
        var reply = await processor.ProcessCommandAsync(trimmed);
        Log("TEST", "TX", "console", reply.Length > 260 ? reply[..260] + "…" : reply);
        return reply;
    }

    public object BuildResultDto(RunResult run, int cycleSequence)
    {
        static double? SafeNum(double v, int digits = 6) => double.IsFinite(v) ? Math.Round(v, digits) : null;
        var items = TcpCommandServer.FlattenItems(run);
        return new
        {
            ok = true,
            verdict = TcpCommandServer.NormalizeAsciiVerdict(run.Verdict, run.HasWarning),
            hasWarning = run.HasWarning,
            cycleSequence,
            programName = run.ProgramName,
            timestamp = run.Timestamp,
            elapsedMs = SafeNum(run.ElapsedMilliseconds, 2) ?? 0,
            unit = run.Unit,
            located = run.Located,
            locationScore = SafeNum(run.LocationScore, 4) ?? 0,
            angleDegrees = SafeNum(run.AngleDegrees, 3) ?? 0,
            lotNumber = run.LotNumber,
            serialNumber = run.SerialNumber,
            operatorName = run.OperatorName,
            itemCount = items.Count,
            items = items.Select(it => new
            {
                id = it.ItemId,
                name = it.Name,
                value = it.Value is double dv && double.IsFinite(dv) ? (double?)Math.Round(dv, 6) : null,
                unit = it.Unit,
                nominal = SafeNum(it.Nominal, 6) ?? 0,
                lower = it.HasLowerLimit && double.IsFinite(it.LowerLimit) ? (double?)it.LowerLimit : null,
                upper = it.HasUpperLimit && double.IsFinite(it.UpperLimit) ? (double?)it.UpperLimit : null,
                verdict = TcpCommandServer.NormalizeAsciiVerdict(SingleMeasurementReport.VerdictText(it), it.IsWarning),
                isWarning = it.IsWarning,
                isReference = SingleMeasurementReport.IsReference(it)
            }).ToArray()
        };
    }

    public void Dispose() => Stop();
}
