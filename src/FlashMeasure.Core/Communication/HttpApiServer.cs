using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FlashMeasure.Core.Communication;

/// <summary>
/// Zero-dependency HTTP/1.1 JSON &amp; PNG REST API server built on TcpListener (requires NO Windows URLACL/Admin rights).
/// Endpoints:
///   GET  /api/status
///   GET  /api/programs
///   POST /api/program           {"slot":1} or {"program":"..."} or {"path":"..."}
///   POST /api/metadata          {"lot":"...","serial":"...","operator":"..."}
///   POST /api/measure           {"imagePath":"...","captureCamera":false}
///   GET  /api/result/latest
///   GET  /api/result/image      (image/png)
///   POST /api/result/save-image {"path":"..."}
///   POST /api/counters/reset
/// </summary>
internal sealed class HttpApiServer : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly IndustrialCommService _owner;
    private readonly IPAddress _bindAddr;
    private readonly int _port;
    private readonly SemaphoreSlim _clientSlots = new(16, 16);
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;

    public bool IsRunning => _listener is not null && _cts is { IsCancellationRequested: false };
    public int Port => _port;

    public HttpApiServer(IndustrialCommService owner, IPAddress bindAddr, int port)
    {
        _owner = owner;
        _bindAddr = bindAddr;
        _port = port;
    }

    public void Start()
    {
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(_bindAddr, _port);
        _listener.Start();
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
        _owner.Log("HTTP", "SYS", $"{_bindAddr}:{_port}", $"Listening on http://{_bindAddr}:{_port}/api/status");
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
                    _owner.Log("HTTP", "ERR", $"{_bindAddr}:{_port}", ex.Message);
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
                try { client.Dispose(); } catch { }
                return;
            }
            using (client)
            using (var stream = client.GetStream())
            using (var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                client.ReceiveTimeout = 10000;
                readTimeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
                var req = await ReadHttpRequestAsync(stream, readTimeoutCts.Token);
                if (req is null) return;

                _owner.Log("HTTP", "RX", remote, $"{req.Method} {req.Path}");
                var (statusCode, statusText, contentType, bodyBytes) = await DispatchAsync(req);
                _owner.Log("HTTP", "TX", remote, $"{statusCode} {statusText} ({bodyBytes.Length} B)");

                var head =
                    $"HTTP/1.1 {statusCode} {statusText}\r\n" +
                    $"Content-Type: {contentType}\r\n" +
                    $"Content-Length: {bodyBytes.Length}\r\n" +
                    $"X-Content-Type-Options: nosniff\r\n" +
                    $"Connection: close\r\n\r\n";
                var headBytes = Encoding.ASCII.GetBytes(head);
                await stream.WriteAsync(headBytes, ct);
                if (bodyBytes.Length > 0) await stream.WriteAsync(bodyBytes, ct);
                await stream.FlushAsync(ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (Exception ex)
        {
            _owner.Log("HTTP", "ERR", remote, ex.Message);
        }
        finally
        {
            if (acquired) _clientSlots.Release();
        }
    }

    private bool IsAuthorized(HttpRequest req)
    {
        var expected = (_owner.Settings.ApiToken ?? "").Trim();
        if (string.IsNullOrEmpty(expected))
            return !string.Equals(_owner.Settings.BindAddress, "0.0.0.0", StringComparison.Ordinal);

        string? provided = null;
        if (req.Headers.TryGetValue("X-API-Key", out var apiKey) && !string.IsNullOrWhiteSpace(apiKey))
            provided = apiKey.Trim();
        else if (req.Headers.TryGetValue("Authorization", out var auth) &&
                 auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            provided = auth[7..].Trim();

        if (string.IsNullOrEmpty(provided)) return false;
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var providedBytes = Encoding.UTF8.GetBytes(provided);
        return expectedBytes.Length == providedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    private async Task<(int Code, string Text, string ContentType, byte[] Body)> DispatchAsync(HttpRequest req)
    {
        var method = req.Method.ToUpperInvariant();
        var path = req.Path.Split('?')[0].TrimEnd('/').ToLowerInvariant();
        if (path.Length == 0) path = "/";

        if (method == "OPTIONS")
            return (405, "Method Not Allowed", "text/plain", []);

        if (!IsAuthorized(req))
            return JsonError(401, "Unauthorized", "Missing or invalid API token (X-API-Key or Authorization: Bearer).");

        try
        {
            if (method == "GET" && path is "/" or "/api/status")
            {
                var st = await _owner.Host.GetStatusAsync();
                return JsonOk(new
                {
                    ok = true,
                    ready = st.Ready,
                    busy = st.Busy,
                    mode = st.Mode,
                    programName = st.ProgramName,
                    programPath = st.ProgramPath,
                    activeSlot = st.ActiveSlot,
                    okCount = st.OkCount,
                    ngCount = st.NgCount,
                    lotNumber = st.LotNumber,
                    serialNumber = st.SerialNumber,
                    operatorName = st.OperatorName,
                    lastVerdict = TcpCommandServer.NormalizeAsciiVerdict(st.LastVerdict, st.LastHasWarning),
                    lastElapsedMs = st.LastElapsedMs,
                    cycleSequence = st.CycleSequence,
                    services = new
                    {
                        tcp = _owner.TcpRunning ? _owner.Settings.TcpPort : (int?)null,
                        modbus = _owner.ModbusRunning ? _owner.Settings.ModbusPort : (int?)null,
                        http = _owner.HttpRunning ? _owner.Settings.HttpPort : (int?)null
                    }
                });
            }

            if (method == "GET" && path == "/api/programs")
            {
                var local = await _owner.Host.ListLocalProgramsAsync();
                return JsonOk(new
                {
                    ok = true,
                    slots = _owner.Settings.ProgramSlots,
                    localPrograms = local
                });
            }

            if (method == "POST" && path == "/api/program")
            {
                string? query = null;
                int? slot = null;
                if (!string.IsNullOrWhiteSpace(req.Body))
                {
                    using var doc = JsonDocument.Parse(req.Body);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("slot", out var slotEl) && slotEl.TryGetInt32(out var s)) slot = s;
                    if (root.TryGetProperty("path", out var pathEl)) query = pathEl.GetString();
                    else if (root.TryGetProperty("program", out var progEl)) query = progEl.GetString();
                }
                var key = slot.HasValue ? slot.Value.ToString() : (query ?? "");
                if (string.IsNullOrWhiteSpace(key))
                    return JsonError(400, "Bad Request", "Missing 'slot', 'program', or 'path'.");
                var outcome = await _owner.ExecuteLoadProgramAsync(key);
                if (!outcome.Success) return JsonError(400, "Bad Request", outcome.Message, outcome.ErrorCode);
                return JsonOk(new
                {
                    ok = true,
                    programName = outcome.Snapshot?.ProgramName ?? "",
                    programPath = outcome.Snapshot?.ProgramPath ?? "",
                    activeSlot = outcome.Snapshot?.ActiveSlot ?? 0
                });
            }

            if (method == "POST" && path == "/api/metadata")
            {
                string? lot = null, serial = null, op = null;
                if (!string.IsNullOrWhiteSpace(req.Body))
                {
                    using var doc = JsonDocument.Parse(req.Body);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("lot", out var l)) lot = l.GetString();
                    if (root.TryGetProperty("serial", out var s)) serial = s.GetString();
                    if (root.TryGetProperty("operator", out var o)) op = o.GetString();
                }
                var outcome = await _owner.Host.SetMetadataAsync(lot, serial, op);
                return outcome.Success
                    ? JsonOk(new { ok = true, message = outcome.Message })
                    : JsonError(400, "Bad Request", outcome.Message);
            }

            if (method == "POST" && path == "/api/measure")
            {
                string? imagePath = null;
                var captureCam = false;
                if (!string.IsNullOrWhiteSpace(req.Body))
                {
                    using var doc = JsonDocument.Parse(req.Body);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("imagePath", out var ip)) imagePath = ip.GetString();
                    if (root.TryGetProperty("captureCamera", out var cc) && cc.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        captureCam = cc.GetBoolean();
                }
                var outcome = await _owner.ExecuteTriggerMeasureAsync(imagePath, captureCam);
                if (!outcome.Success || outcome.Result is null)
                    return JsonError(409, "Conflict", outcome.Message, outcome.ErrorCode);
                return JsonOk(_owner.BuildResultDto(outcome.Result, outcome.Snapshot?.CycleSequence ?? 0));
            }

            if (method == "GET" && path == "/api/result/latest")
            {
                var st = await _owner.Host.GetStatusAsync();
                if (st.LastRun is null) return JsonError(404, "Not Found", "No measurement result available.");
                return JsonOk(_owner.BuildResultDto(st.LastRun, st.CycleSequence));
            }

            if (method == "GET" && path == "/api/result/image")
            {
                var png = await _owner.Host.GetLatestAnnotatedPngAsync();
                if (png is null || png.Length == 0) return JsonError(404, "Not Found", "No image available.");
                return (200, "OK", "image/png", png);
            }

            if (method == "POST" && path == "/api/result/save-image")
            {
                string? outPath = null;
                if (!string.IsNullOrWhiteSpace(req.Body))
                {
                    using var doc = JsonDocument.Parse(req.Body);
                    if (doc.RootElement.TryGetProperty("path", out var p)) outPath = p.GetString();
                }
                if (string.IsNullOrWhiteSpace(outPath)) return JsonError(400, "Bad Request", "Missing 'path'.");
                var outcome = await _owner.Host.SaveAnnotatedImageAsync(outPath);
                return outcome.Success
                    ? JsonOk(new { ok = true, path = outcome.SavedPath })
                    : JsonError(400, "Bad Request", outcome.Message);
            }

            if (method == "POST" && path == "/api/counters/reset")
            {
                var outcome = await _owner.Host.ResetCountersAsync();
                return outcome.Success ? JsonOk(new { ok = true }) : JsonError(400, "Bad Request", outcome.Message);
            }

            return JsonError(404, "Not Found", $"Endpoint not found: {method} {path}");
        }
        catch (Exception ex)
        {
            return JsonError(500, "Internal Server Error", ex.Message);
        }
    }

    private static (int, string, string, byte[]) JsonOk(object payload)
        => (200, "OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts)));

    private static (int, string, string, byte[]) JsonError(int code, string text, string error, int errCode = 0)
        => (code, text, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { ok = false, errorCode = errCode, error }, JsonOpts)));

    private sealed record HttpRequest(string Method, string Path, Dictionary<string, string> Headers, string Body);

    private static async Task<HttpRequest?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[4096];
        using var ms = new MemoryStream();
        var headerEnd = -1;
        while (headerEnd < 0 && ms.Length < 65536)
        {
            var n = await stream.ReadAsync(buffer, ct);
            if (n == 0) return null;
            ms.Write(buffer, 0, n);
            var arr = ms.GetBuffer();
            var total = (int)ms.Length;
            for (var i = 0; i <= total - 4; i++)
            {
                if (arr[i] == '\r' && arr[i + 1] == '\n' && arr[i + 2] == '\r' && arr[i + 3] == '\n')
                {
                    headerEnd = i;
                    break;
                }
            }
        }
        if (headerEnd < 0) return null;

        var headerText = Encoding.ASCII.GetString(ms.GetBuffer(), 0, headerEnd);
        var lines = headerText.Split("\r\n");
        if (lines.Length == 0) return null;
        var reqParts = lines[0].Split(' ');
        if (reqParts.Length < 2) return null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var contentLength = 0;
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon > 0)
            {
                var hName = lines[i][..colon].Trim();
                var hVal = lines[i][(colon + 1)..].Trim();
                if (hName.Length > 0) headers[hName] = hVal;
                if (hName.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    int.TryParse(hVal, out contentLength);
            }
        }

        var bodyStart = headerEnd + 4;
        var alreadyHave = (int)ms.Length - bodyStart;
        contentLength = Math.Clamp(contentLength, 0, 1024 * 1024);
        var bodyBytes = new byte[contentLength];
        if (alreadyHave > 0 && contentLength > 0)
        {
            var copy = Math.Min(alreadyHave, contentLength);
            Buffer.BlockCopy(ms.GetBuffer(), bodyStart, bodyBytes, 0, copy);
            var remaining = contentLength - copy;
            var offset = copy;
            while (remaining > 0)
            {
                var n = await stream.ReadAsync(bodyBytes.AsMemory(offset, remaining), ct);
                if (n == 0) break;
                offset += n;
                remaining -= n;
            }
        }
        else if (contentLength > 0)
        {
            var offset = 0;
            while (offset < contentLength)
            {
                var n = await stream.ReadAsync(bodyBytes.AsMemory(offset, contentLength - offset), ct);
                if (n == 0) break;
                offset += n;
            }
        }

        return new HttpRequest(reqParts[0], reqParts[1], headers, contentLength > 0 ? Encoding.UTF8.GetString(bodyBytes) : "");
    }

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
