using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace FlashMeasure.Core.Communication;

/// <summary>
/// Pure .NET 8 standard Modbus-TCP Slave/Server (FC03 Read Holding, FC04 Read Input, FC06 Write Single, FC16 Write Multiple).
/// Register Map:
///   Holding Registers (PLC -> Instrument):
///     HR 0 = Command (0=Idle, 1=Measure, 2=LoadSlot HR1, 3=Camera+Measure, 4=ResetCounters)
///     HR 1 = Target Program Slot (1..999)
///     HR 2 = Clear Done Flag (write 1 to ack)
///   Input Registers (Instrument -> PLC; also readable via FC03 at same addresses 100..239 for single-bank PLCs):
///     IR 0 = Status bits (bit0=Ready, bit1=Busy, bit2=Done, bit3=Error)
///     IR 1 = Overall Verdict (0=None, 1=OK, 2=WARN_OK, 3=NG, 4=FAIL)
///     IR 2 = Cycle Sequence Counter (1..65535)
///     IR 3 = Active Program Slot
///     IR 4 = Measured Item Count (0..40)
///     IR 5 = OK Total Count
///     IR 6 = NG/Other Total Count
///     IR 7 = Last Cycle Elapsed ms
///     IR 8 = Last Command Error Code (0=OK)
///     IR 10..89  = Item 1..40 IEEE-754 float32 (2 words per item, Big-Endian ABCD)
///     IR 100..139 = Item 1..40 Verdict Codes (1=OK, 2=WARN_OK, 3=NG, 4=FAIL, 5=REF)
/// </summary>
internal sealed class ModbusTcpServer : IDisposable
{
    private readonly IndustrialCommService _owner;
    private readonly IPAddress _bindAddr;
    private readonly int _port;
    private readonly byte _unitId;
    private readonly ushort[] _holding = new ushort[256];
    private readonly ushort[] _input = new ushort[160];
    private readonly object _regLock = new();
    private int _lastDoneCycleSeq = -1;
    private int _cmdInFlight;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;

    public bool IsRunning => _listener is not null && _cts is { IsCancellationRequested: false };
    public int Port => _port;

    public ModbusTcpServer(IndustrialCommService owner, IPAddress bindAddr, int port, byte unitId)
    {
        _owner = owner;
        _bindAddr = bindAddr;
        _port = port;
        _unitId = unitId;
        _input[0] = 0x0001; // Ready
    }

    public void Start()
    {
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(_bindAddr, _port);
        _listener.Start();
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
        _owner.Log("MODBUS", "SYS", $"{_bindAddr}:{_port}", $"Listening on Modbus-TCP {_bindAddr}:{_port} (Unit ID {_unitId})");
    }

    public void UpdateFromSnapshot(RemoteStatusSnapshot snap, int lastErrorCode = 0, bool markDone = false)
    {
        lock (_regLock)
        {
            ushort status = 0;
            if (snap.Ready && !snap.Busy) status |= 0x0001;
            if (snap.Busy) status |= 0x0002;
            if (markDone)
            {
                status |= 0x0004;
                if (snap.CycleSequence > 0) _lastDoneCycleSeq = snap.CycleSequence;
            }
            else if ((_input[0] & 0x0004) != 0)
            {
                status |= 0x0004;
            }
            if (lastErrorCode != 0) status |= 0x0008;

            _input[0] = status;
            _input[1] = VerdictCode(snap.LastVerdict, snap.LastHasWarning);
            _input[2] = (ushort)(snap.CycleSequence & 0xFFFF);
            _input[3] = (ushort)Math.Clamp(snap.ActiveSlot, 0, 65535);
            _input[5] = (ushort)Math.Clamp(snap.OkCount, 0, 65535);
            _input[6] = (ushort)Math.Clamp(snap.NgCount, 0, 65535);
            _input[7] = (ushort)Math.Clamp((int)Math.Round(snap.LastElapsedMs), 0, 65535);
            _input[8] = (ushort)Math.Clamp(lastErrorCode, 0, 65535);

            Array.Clear(_input, 10, 80);
            Array.Clear(_input, 100, 40);

            if (snap.LastRun is not null)
            {
                var items = TcpCommandServer.FlattenItems(snap.LastRun);
                var count = Math.Min(40, items.Count);
                _input[4] = (ushort)count;
                for (var i = 0; i < count; i++)
                {
                    var it = items[i];
                    var f = it.Value is double dv && double.IsFinite(dv) ? (float)dv : float.NaN;
                    var bits = BitConverter.SingleToUInt32Bits(f);
                    _input[10 + i * 2] = (ushort)((bits >> 16) & 0xFFFF);
                    _input[11 + i * 2] = (ushort)(bits & 0xFFFF);
                    _input[100 + i] = VerdictCode(SingleMeasurementReport.VerdictText(it), it.IsWarning);
                }
            }
            else
            {
                _input[4] = 0;
            }

            // Mirror IR 0..139 into HR 100..239 for PLCs that read only Holding Registers (FC03)
            Array.Copy(_input, 0, _holding, 100, 140);
        }
    }

    private static ushort VerdictCode(string? verdict, bool hasWarning)
    {
        if (verdict == "OK" && hasWarning) return 2;
        return verdict switch
        {
            "OK" => 1,
            "警告OK" => 2,
            "NG" => 3,
            "未测出" => 4,
            "参考" => 5,
            _ => 0
        };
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
                    _owner.Log("MODBUS", "ERR", $"{_bindAddr}:{_port}", ex.Message);
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        var remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
        _owner.Log("MODBUS", "SYS", remote, "PLC connected");
        var header = new byte[7];
        try
        {
            using (client)
            using (var stream = client.GetStream())
            {
                while (!ct.IsCancellationRequested)
                {
                    if (!await ReadExactAsync(stream, header, 7, ct)) break;
                    var txId = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(0, 2));
                    var protoId = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2, 2));
                    var len = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4, 2));
                    var unit = header[6];
                    if (protoId != 0 || len < 2 || len > 260) break;

                    var pduLen = len - 1;
                    var pdu = new byte[pduLen];
                    if (!await ReadExactAsync(stream, pdu, pduLen, ct)) break;

                    // Accept matching unit ID or broadcast/wildcard 0/255
                    if (unit != _unitId && unit != 0 && unit != 255) continue;

                    var respPdu = HandlePdu(pdu, remote);
                    var resp = new byte[7 + respPdu.Length];
                    BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(0, 2), txId);
                    BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(2, 2), 0);
                    BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(4, 2), (ushort)(respPdu.Length + 1));
                    resp[6] = unit;
                    Buffer.BlockCopy(respPdu, 0, resp, 7, respPdu.Length);
                    await stream.WriteAsync(resp, ct);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (Exception ex)
        {
            _owner.Log("MODBUS", "ERR", remote, ex.Message);
        }
        finally
        {
            _owner.Log("MODBUS", "SYS", remote, "PLC disconnected");
        }
    }

    private byte[] HandlePdu(byte[] pdu, string remote)
    {
        var fc = pdu[0];
        try
        {
            switch (fc)
            {
                case 0x03: // Read Holding Registers
                case 0x04: // Read Input Registers
                {
                    if (pdu.Length < 5) return ErrorPdu(fc, 0x03);
                    var start = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(1, 2));
                    var qty = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3, 2));
                    var bank = fc == 0x03 ? _holding : _input;
                    if (qty < 1 || qty > 125) return ErrorPdu(fc, 0x03);
                    if (start + qty > bank.Length) return ErrorPdu(fc, 0x02);

                    var resp = new byte[2 + qty * 2];
                    resp[0] = fc;
                    resp[1] = (byte)(qty * 2);
                    lock (_regLock)
                    {
                        for (var i = 0; i < qty; i++)
                            BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(2 + i * 2, 2), bank[start + i]);
                    }
                    return resp;
                }

                case 0x06: // Write Single Holding Register
                {
                    if (pdu.Length < 5) return ErrorPdu(fc, 0x03);
                    var addr = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(1, 2));
                    var val = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3, 2));
                    if (addr >= 100) return ErrorPdu(fc, 0x02); // 100+ is read-only mirror

                    lock (_regLock) { _holding[addr] = val; }
                    _owner.Log("MODBUS", "RX", remote, $"FC06 Write HR[{addr}] = {val}");
                    OnHoldingRegisterWritten(addr, val, remote);
                    return pdu[..5];
                }

                case 0x10: // Write Multiple Holding Registers
                {
                    if (pdu.Length < 6) return ErrorPdu(fc, 0x03);
                    var start = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(1, 2));
                    var qty = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(3, 2));
                    var byteCount = pdu[5];
                    if (qty < 1 || qty > 123 || byteCount != qty * 2 || pdu.Length < 6 + byteCount)
                        return ErrorPdu(fc, 0x03);
                    if (start + qty > 100)
                        return ErrorPdu(fc, 0x02);

                    ushort cmdVal = 0, ackVal = 0;
                    var hasCmd = start <= 0 && start + qty > 0;
                    var hasAck = start <= 2 && start + qty > 2;
                    lock (_regLock)
                    {
                        for (var i = 0; i < qty; i++)
                            _holding[start + i] = BinaryPrimitives.ReadUInt16BigEndian(pdu.AsSpan(6 + i * 2, 2));
                        if (hasCmd) cmdVal = _holding[0];
                        if (hasAck) ackVal = _holding[2];
                    }
                    _owner.Log("MODBUS", "RX", remote, $"FC16 Write HR[{start}..{start + qty - 1}]");
                    if (hasAck) OnHoldingRegisterWritten(2, ackVal, remote);
                    if (hasCmd) OnHoldingRegisterWritten(0, cmdVal, remote);

                    var resp = new byte[5];
                    resp[0] = fc;
                    BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(1, 2), start);
                    BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(3, 2), qty);
                    return resp;
                }

                default:
                    return ErrorPdu(fc, 0x01); // Illegal function
            }
        }
        catch
        {
            return ErrorPdu(fc, 0x04); // Slave device failure
        }
    }

    private void OnHoldingRegisterWritten(ushort addr, ushort val, string remote)
    {
        if (addr == 2 && val != 0)
        {
            lock (_regLock)
            {
                _input[0] = (ushort)(_input[0] & ~0x0004); // Clear Done flag
                _holding[2] = 0;
                _holding[100] = _input[0];
            }
            return;
        }

        if (addr != 0 || val == 0) return;

        if (Interlocked.CompareExchange(ref _cmdInFlight, 1, 0) != 0)
        {
            lock (_regLock)
            {
                _holding[0] = 0;
                _input[0] = (ushort)(_input[0] | 0x0008); // Error=1 (Busy)
                _input[8] = 1;
                _holding[100] = _input[0];
                _holding[108] = _input[8];
            }
            _owner.Log("MODBUS", "TX", remote, $"Cmd {val} rejected (ERR 1: Busy)");
            return;
        }

        ushort targetSlot;
        lock (_regLock)
        {
            targetSlot = _holding[1];
            _holding[0] = 0; // Auto-clear command register
            _input[0] = (ushort)((_input[0] & ~0x000D) | 0x0002); // Busy=1, Ready=0, Done=0, Error=0
            _holding[100] = _input[0];
        }

        _ = Task.Run(async () =>
        {
            try
            {
                RemoteCommandOutcome outcome = val switch
                {
                    1 => await _owner.ExecuteTriggerMeasureAsync(null, captureCamera: false),
                    2 => await _owner.ExecuteLoadProgramAsync(targetSlot.ToString()),
                    3 => await _owner.ExecuteTriggerMeasureAsync(null, captureCamera: true),
                    4 => await _owner.Host.ResetCountersAsync(),
                    _ => RemoteCommandOutcome.Fail(9, $"Unknown Modbus HR0 command {val}")
                };
                var snap = outcome.Snapshot ?? await _owner.Host.GetStatusAsync();
                bool alreadyMarkedDoneForCycle;
                lock (_regLock)
                {
                    alreadyMarkedDoneForCycle = (val is 1 or 3) && outcome.Success &&
                        snap.CycleSequence > 0 && snap.CycleSequence == _lastDoneCycleSeq;
                }
                if (!alreadyMarkedDoneForCycle)
                    UpdateFromSnapshot(snap, outcome.Success ? 0 : Math.Max(1, outcome.ErrorCode), markDone: true);
                _owner.Log("MODBUS", "TX", remote, $"Cmd {val} -> {(outcome.Success ? "OK" : "ERR " + outcome.ErrorCode)} ({outcome.Message})");
            }
            catch (Exception ex)
            {
                try
                {
                    var snap = await _owner.Host.GetStatusAsync();
                    UpdateFromSnapshot(snap, 9, markDone: true);
                }
                catch
                {
                    lock (_regLock)
                    {
                        _input[0] = (ushort)((_input[0] & ~0x0002) | 0x000D); // Ready=1, Busy=0, Done=1, Error=1
                        _input[8] = 9;
                        _holding[100] = _input[0];
                        _holding[108] = _input[8];
                    }
                }
                _owner.Log("MODBUS", "ERR", remote, ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _cmdInFlight, 0);
            }
        });
    }

    private static byte[] ErrorPdu(byte fc, byte exCode) => [(byte)(fc | 0x80), exCode];

    private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buf, int count, CancellationToken ct)
    {
        var read = 0;
        while (read < count)
        {
            var n = await stream.ReadAsync(buf.AsMemory(read, count - read), ct);
            if (n == 0) return false;
            read += n;
        }
        return true;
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
