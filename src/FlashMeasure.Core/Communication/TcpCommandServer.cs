using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace FlashMeasure.Core.Communication;

/// <summary>
/// industrial optical metrology / industrial vision style ASCII TCP/IP command server.
/// Commands: PING, VER, ST, PW,&lt;slot|name|path&gt;, LOT,&lt;v&gt;, SN,&lt;v&gt;, OP,&lt;v&gt;, M0[,image|CAM], T1[,image|CAM], SR, SRJ, SAV,&lt;png&gt;, RST, HELP.
/// </summary>
internal sealed class TcpCommandServer : IDisposable
{
    private const int MaxLineBytes = 8192;
    private static readonly TimeSpan IdleReadTimeout = TimeSpan.FromSeconds(60);

    private readonly IndustrialCommService _owner;
    private readonly IPAddress _bindAddr;
    private readonly int _port;
    private readonly string _delim;
    private readonly SemaphoreSlim _clientSlots = new(16, 16);
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;

    public bool IsRunning => _listener is not null && _cts is { IsCancellationRequested: false };
    public int Port => _port;

    public TcpCommandServer(IndustrialCommService owner, IPAddress bindAddr, int port, string delimiter)
    {
        _owner = owner;
        _bindAddr = bindAddr;
        _port = port;
        _delim = string.IsNullOrEmpty(delimiter) ? "," : delimiter;
    }

    public void Start()
    {
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(_bindAddr, _port);
        _listener.Start();
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
        _owner.Log("TCP", "SYS", $"{_bindAddr}:{_port}", $"Listening on TCP {_bindAddr}:{_port}");
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    _owner.Log("TCP", "ERR", $"{_bindAddr}:{_port}", ex.Message);
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        var remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
        var acquired = false;
        try
        {
            acquired = await _clientSlots.WaitAsync(500, ct);
            if (!acquired)
            {
                _owner.Log("TCP", "ERR", remote, "Connection limit (16) reached");
                try { client.Dispose(); } catch { }
                return;
            }
            _owner.Log("TCP", "SYS", remote, "Client connected");
            using (client)
            using (var stream = client.GetStream())
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true })
            {
                var lineReader = new BoundedLineReader(stream, MaxLineBytes);
                while (!ct.IsCancellationRequested)
                {
                    using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    idleCts.CancelAfter(IdleReadTimeout);
                    var (eof, line, tooLong) = await lineReader.ReadLineAsync(idleCts.Token);
                    if (tooLong)
                    {
                        _owner.Log("TCP", "ERR", remote, $"Command exceeded {MaxLineBytes} bytes; closing connection.");
                        await writer.WriteLineAsync($"ER{_delim}LINE_TOO_LONG".AsMemory(), ct);
                        break;
                    }
                    if (eof) break;
                    var trimmed = (line ?? "").Trim();
                    if (trimmed.Length == 0) continue;

                    _owner.Log("TCP", "RX", remote, trimmed);
                    var reply = await ProcessCommandAsync(trimmed);
                    _owner.Log("TCP", "TX", remote, reply.Length > 260 ? reply[..260] + "…" : reply);
                    await writer.WriteLineAsync(reply.AsMemory(), ct);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (Exception ex)
        {
            _owner.Log("TCP", "ERR", remote, ex.Message);
        }
        finally
        {
            if (acquired)
            {
                _clientSlots.Release();
                _owner.Log("TCP", "SYS", remote, "Client disconnected");
            }
        }
    }

    private sealed class BoundedLineReader(NetworkStream stream, int maxBytes)
    {
        private readonly byte[] _buf = new byte[4096];
        private int _pos;
        private int _len;

        public async Task<(bool Eof, string? Line, bool TooLong)> ReadLineAsync(CancellationToken ct)
        {
            using var lineBytes = new MemoryStream(128);
            while (true)
            {
                while (_pos < _len)
                {
                    var b = _buf[_pos++];
                    if (b == (byte)'\n')
                    {
                        var arr = lineBytes.GetBuffer();
                        var count = (int)lineBytes.Length;
                        if (count > 0 && arr[count - 1] == (byte)'\r') count--;
                        return (false, Encoding.UTF8.GetString(arr, 0, count), false);
                    }
                    if (lineBytes.Length >= maxBytes)
                        return (false, null, true);
                    lineBytes.WriteByte(b);
                }

                _pos = 0;
                _len = await stream.ReadAsync(_buf, ct);
                if (_len == 0)
                {
                    if (lineBytes.Length == 0) return (true, null, false);
                    return (false, Encoding.UTF8.GetString(lineBytes.GetBuffer(), 0, (int)lineBytes.Length), false);
                }
            }
        }
    }

    internal async Task<string> ProcessCommandAsync(string raw)
    {
        var d = _delim;
        var sepIdx = raw.IndexOfAny([',', ' ', '\t']);
        var cmd = (sepIdx < 0 ? raw : raw[..sepIdx]).Trim().ToUpperInvariant();
        var arg = sepIdx < 0 ? "" : raw[(sepIdx + 1)..].Trim();

        try
        {
            switch (cmd)
            {
                case "PING":
                case "VER":
                {
                    var ver = typeof(TcpCommandServer).Assembly.GetName().Version?.ToString(3) ?? "1.1.0";
                    return $"OK{d}FlashMeasure{d}{ver}";
                }

                case "HELP":
                    return "OK,COMMANDS: PING|VER|ST|PW,<slot/name>|LOT,<v>|SN,<v>|OP,<v>|M0[,img/CAM]|T1[,img/CAM]|SR|SRJ|SAV,<png>|RST";

                case "ST":
                {
                    var st = await _owner.Host.GetStatusAsync();
                    var state = st.Busy ? "BUSY" : st.Ready ? "READY" : "IDLE";
                    var verdict = NormalizeAsciiVerdict(st.LastVerdict, st.LastHasWarning);
                    return string.Join(d, "ST", state, st.Mode.ToUpperInvariant(), Sanitize(st.ProgramName), st.ActiveSlot, st.OkCount, st.NgCount, verdict, st.CycleSequence);
                }

                case "PW":
                {
                    if (string.IsNullOrWhiteSpace(arg)) return $"ER{d}PW{d}MISSING_ARG";
                    var outcome = await _owner.ExecuteLoadProgramAsync(arg);
                    return outcome.Success
                        ? string.Join(d, "PW", "OK", Sanitize(outcome.Snapshot?.ProgramName ?? ""), outcome.Snapshot?.ActiveSlot ?? 0)
                        : string.Join(d, "ER", "PW", outcome.ErrorCode, Sanitize(outcome.Message));
                }

                case "LOT":
                {
                    var outcome = await _owner.Host.SetMetadataAsync(lot: arg);
                    return outcome.Success ? $"LOT{d}OK{d}{Sanitize(arg)}" : $"ER{d}LOT{d}{Sanitize(outcome.Message)}";
                }

                case "SN":
                {
                    var outcome = await _owner.Host.SetMetadataAsync(serial: arg);
                    return outcome.Success ? $"SN{d}OK{d}{Sanitize(arg)}" : $"ER{d}SN{d}{Sanitize(outcome.Message)}";
                }

                case "OP":
                {
                    var outcome = await _owner.Host.SetMetadataAsync(op: arg);
                    return outcome.Success ? $"OP{d}OK{d}{Sanitize(arg)}" : $"ER{d}OP{d}{Sanitize(outcome.Message)}";
                }

                case "M0":
                case "T1":
                {
                    var captureCam = string.Equals(arg, "CAM", StringComparison.OrdinalIgnoreCase);
                    var imgPath = !captureCam && !string.IsNullOrWhiteSpace(arg) ? arg : null;
                    var outcome = await _owner.ExecuteTriggerMeasureAsync(imgPath, captureCam);
                    if (!outcome.Success || outcome.Result is null)
                        return string.Join(d, "ER", cmd, outcome.ErrorCode, Sanitize(outcome.Message));

                    var run = outcome.Result;
                    var vCode = NormalizeAsciiVerdict(run.Verdict, run.HasWarning);
                    var values = FlattenMeasuredValues(run);
                    var parts = new List<string>
                    {
                        cmd,
                        vCode,
                        values.Count.ToString(CultureInfo.InvariantCulture),
                        run.ElapsedMilliseconds.ToString("0.0", CultureInfo.InvariantCulture)
                    };
                    parts.AddRange(values);
                    return string.Join(d, parts);
                }

                case "SR":
                {
                    var st = await _owner.Host.GetStatusAsync();
                    if (st.LastRun is null) return $"ER{d}SR{d}NO_RESULT";
                    var run = st.LastRun;
                    var vCode = NormalizeAsciiVerdict(run.Verdict, run.HasWarning);
                    var items = FlattenItems(run);
                    var parts = new List<string> { "SR", vCode, items.Count.ToString(CultureInfo.InvariantCulture) };
                    foreach (var it in items)
                    {
                        var val = it.Value is double v && double.IsFinite(v) ? v.ToString("0.####", CultureInfo.InvariantCulture) : "NA";
                        var iv = NormalizeAsciiVerdict(SingleMeasurementReport.VerdictText(it), it.IsWarning);
                        parts.Add($"{Sanitize(it.Name)}={val}:{iv}");
                    }
                    return string.Join(d, parts);
                }

                case "SRJ":
                {
                    var st = await _owner.Host.GetStatusAsync();
                    if (st.LastRun is null) return "{\"ok\":false,\"error\":\"NO_RESULT\"}";
                    return JsonSerializer.Serialize(_owner.BuildResultDto(st.LastRun, st.CycleSequence));
                }

                case "SAV":
                {
                    if (string.IsNullOrWhiteSpace(arg)) return $"ER{d}SAV{d}MISSING_PATH";
                    var outcome = await _owner.Host.SaveAnnotatedImageAsync(arg);
                    return outcome.Success
                        ? $"SAV{d}OK{d}{outcome.SavedPath}"
                        : $"ER{d}SAV{d}{Sanitize(outcome.Message)}";
                }

                case "RST":
                {
                    var outcome = await _owner.Host.ResetCountersAsync();
                    return outcome.Success ? $"RST{d}OK" : $"ER{d}RST{d}{Sanitize(outcome.Message)}";
                }

                default:
                    return $"ER{d}UNKNOWN_CMD{d}{Sanitize(cmd)}";
            }
        }
        catch (Exception ex)
        {
            return $"ER{d}{cmd}{d}{Sanitize(ex.Message)}";
        }
    }

    internal static string NormalizeAsciiVerdict(string? verdict, bool hasWarning)
    {
        if (verdict == "OK" && hasWarning) return "WARN_OK";
        return verdict switch
        {
            "OK" => "OK",
            "警告OK" => "WARN_OK",
            "NG" => "NG",
            "未测出" => "FAIL",
            "参考" => "REF",
            null or "" => "NONE",
            _ => verdict
        };
    }

    internal static List<ItemResult> FlattenItems(RunResult run)
    {
        if (run.Workpieces.Count > 1)
            return run.Workpieces.SelectMany(w => w.Items).Where(i => i.Visible).ToList();
        return run.Items.Where(i => i.Visible).ToList();
    }

    private static List<string> FlattenMeasuredValues(RunResult run)
    {
        var items = FlattenItems(run);
        var list = new List<string>(items.Count);
        foreach (var it in items)
            list.Add(it.Value is double v && double.IsFinite(v) ? v.ToString("0.####", CultureInfo.InvariantCulture) : "NA");
        return list;
    }

    private static string Sanitize(string? s) => (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Replace(',', ';').Trim();

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        try { _acceptTask?.Wait(250); } catch { }
        _cts?.Dispose();
        _cts = null;
    }
}
