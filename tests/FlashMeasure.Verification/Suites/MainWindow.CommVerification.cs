using System.Buffers.Binary;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using FlashMeasure.Core.Communication;

namespace FlashMeasure.App;

public partial class MainWindow
{
    /// <summary>
    /// End-to-end closed-loop industrial communication verification (--verify-comm):
    /// Spins up TCP ASCII + Modbus-TCP Slave + HTTP/JSON REST servers on localhost high ports,
    /// then connects real TcpClient (ASCII), real Modbus-TCP binary client (FC03/FC04/FC06 + IEEE-754 float decode),
    /// and real HttpClient (GET/POST JSON + binary PNG download) and validates live CommunicationSettingsWindow UI.
    /// </summary>
    internal async Task<object> VerifyIndustrialCommAsync(string root)
    {
        static void Require(bool cond, string msg) { if (!cond) throw new InvalidOperationException(msg); }

        var sampleDir = Path.Combine(AppContext.BaseDirectory, "samples", "local-fixtures", "plate-ref");
        var progPath = Path.Combine(sampleDir, "demo.fmprog");
        var testImgPath = Path.Combine(sampleDir, "rotated-known.png");
        Require(File.Exists(progPath) && File.Exists(testImgPath), "缺少通信验收所需的内置示例程序或测试图像。");

        // Switch to Continuous mode to mirror real factory production cell operation
        PrepareProduction();

        const int tcpPort = 18500;
        const int modbusPort = 15020;
        const int httpPort = 18580;

        var testCfg = new CommunicationSettings
        {
            BindAddress = "127.0.0.1",
            AutoStart = false,
            TcpEnabled = true,
            TcpPort = tcpPort,
            ModbusEnabled = true,
            ModbusPort = modbusPort,
            ModbusUnitId = 1,
            HttpEnabled = true,
            HttpPort = httpPort,
            ProgramSlots =
            [
                new ProgramSlotMapping { SlotNumber = 1, Label = "CirclePlate", ProgramPath = progPath }
            ]
        };

        CommService.UpdateSettings(testCfg, restartIfRunning: false);
        var (allStarted, errs) = CommService.Start();
        Require(allStarted && CommService.TcpRunning && CommService.ModbusRunning && CommService.HttpRunning,
            "工业通信服务启动失败：" + string.Join("; ", errs));
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Require(CommIndicatorLabel.Text == "COMM ON", "右下角通信指示灯未变为 COMM ON。");

        try
        {
            // =========================================================================
            // 1. Real TCP/IP ASCII Client Test (instrument style commands)
            // =========================================================================
            string tcpPing, tcpPw, tcpLot, tcpSn, tcpMeasure, tcpSr, tcpSrj, tcpSav;
            var tcpSavedPng = Path.Combine(root, "comm-tcp-saved.png");
            using (var tcp = new TcpClient())
            {
                await tcp.ConnectAsync("127.0.0.1", tcpPort);
                using var stream = tcp.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, leaveOpen: true);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };

                async Task<string> SendTcp(string cmd)
                {
                    await writer.WriteLineAsync(cmd);
                    return (await reader.ReadLineAsync()) ?? "";
                }

                tcpPing = await SendTcp("PING");
                Require(tcpPing.StartsWith("OK,FlashMeasure", StringComparison.Ordinal), "TCP PING 响应异常：" + tcpPing);

                tcpPw = await SendTcp("PW,1");
                Require(tcpPw.StartsWith("PW,OK,", StringComparison.Ordinal), "TCP PW,1 切程序失败：" + tcpPw);

                tcpLot = await SendTcp("LOT,LOT-COMM-01");
                Require(tcpLot.StartsWith("LOT,OK,", StringComparison.Ordinal), "TCP LOT 设置失败：" + tcpLot);

                tcpSn = await SendTcp("SN,0042");
                Require(tcpSn.StartsWith("SN,OK,", StringComparison.Ordinal), "TCP SN 设置失败：" + tcpSn);

                tcpMeasure = await SendTcp($"M0,{testImgPath}");
                Require(tcpMeasure.StartsWith("M0,OK,", StringComparison.Ordinal), "TCP M0 触发测量未返回 OK：" + tcpMeasure);

                tcpSr = await SendTcp("SR");
                Require(tcpSr.StartsWith("SR,OK,", StringComparison.Ordinal) && tcpSr.Contains('='), "TCP SR 读取结果异常：" + tcpSr);

                tcpSrj = await SendTcp("SRJ");
                using (var doc = JsonDocument.Parse(tcpSrj))
                {
                    Require(doc.RootElement.GetProperty("ok").GetBoolean() && doc.RootElement.GetProperty("verdict").GetString() == "OK",
                        "TCP SRJ JSON 结果异常：" + tcpSrj);
                }

                tcpSav = await SendTcp($"SAV,{tcpSavedPng}");
                Require(tcpSav.StartsWith("SAV,OK,", StringComparison.Ordinal) && File.Exists(tcpSavedPng) && new FileInfo(tcpSavedPng).Length > 4096,
                    "TCP SAV 保存标注图失败：" + tcpSav);

                // B1-06 security: reject UNC read path and out-of-sandbox SAV write path
                var badUnc = await SendTcp(@"M0,\\127.0.0.1\c$\nonexistent.png");
                Require(badUnc.StartsWith("ER,", StringComparison.OrdinalIgnoreCase), "B1-06: TCP M0 未拦截 UNC 路径：" + badUnc);
                var badSav = await SendTcp(@"SAV,C:\Windows\Temp\fm-escape.png");
                Require(badSav.StartsWith("ER,", StringComparison.OrdinalIgnoreCase), "B1-06: TCP SAV 未拦截越权写入路径：" + badSav);
            }

            // =========================================================================
            // 2. Real Modbus-TCP Binary Client Test (FC04 Input / FC03 Mirror / FC06 Trigger)
            // =========================================================================
            ushort modbusVerdictBefore, modbusSeqBefore, modbusSeqAfter, modbusVerdictAfter, modbusItemCount;
            float modbusFirstValue;
            using (var mb = new TcpClient())
            {
                await mb.ConnectAsync("127.0.0.1", modbusPort);
                using var mbStream = mb.GetStream();
                ushort tx = 1;

                async Task<byte[]> TransactAsync(byte[] pdu)
                {
                    var req = new byte[7 + pdu.Length];
                    BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(0, 2), tx++);
                    BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(2, 2), 0);
                    BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(4, 2), (ushort)(pdu.Length + 1));
                    req[6] = 1;
                    Buffer.BlockCopy(pdu, 0, req, 7, pdu.Length);
                    await mbStream.WriteAsync(req);

                    var hdr = new byte[7];
                    await ReadExactAsync(mbStream, hdr, 7);
                    var len = BinaryPrimitives.ReadUInt16BigEndian(hdr.AsSpan(4, 2));
                    var respPdu = new byte[len - 1];
                    await ReadExactAsync(mbStream, respPdu, respPdu.Length);
                    Require((respPdu[0] & 0x80) == 0, $"Modbus 异常响应 FC=0x{respPdu[0]:X2} Ex=0x{respPdu[1]:X2}");
                    return respPdu;
                }

                async Task<ushort[]> ReadRegsAsync(byte fc, ushort start, ushort qty)
                {
                    var pdu = new byte[5];
                    pdu[0] = fc;
                    BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(1, 2), start);
                    BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(3, 2), qty);
                    var resp = await TransactAsync(pdu);
                    var arr = new ushort[qty];
                    for (var i = 0; i < qty; i++)
                        arr[i] = BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(2 + i * 2, 2));
                    return arr;
                }

                // Read IR 0..8 via FC04
                var ir = await ReadRegsAsync(0x04, 0, 9);
                modbusVerdictBefore = ir[1];
                modbusSeqBefore = ir[2];
                modbusItemCount = ir[4];
                Require(modbusVerdictBefore == 1 && modbusItemCount >= 3, $"Modbus IR 状态异常：verdict={modbusVerdictBefore}, items={modbusItemCount}");

                // Verify FC03 mirror at HR 100..108 matches IR 0..8
                var mirror = await ReadRegsAsync(0x03, 100, 9);
                Require(mirror[1] == ir[1] && mirror[2] == ir[2] && mirror[4] == ir[4], "Modbus FC03 HR100 镜像寄存器与 IR 不一致。");

                // Trigger new measurement via FC06 Write HR 0 = 1
                var wPdu = new byte[5];
                wPdu[0] = 0x06;
                BinaryPrimitives.WriteUInt16BigEndian(wPdu.AsSpan(1, 2), 0);
                BinaryPrimitives.WriteUInt16BigEndian(wPdu.AsSpan(3, 2), 1);
                await TransactAsync(wPdu);

                // Poll IR 2 (Cycle Sequence) until incremented
                modbusSeqAfter = modbusSeqBefore;
                modbusVerdictAfter = 0;
                for (var attempt = 0; attempt < 40; attempt++)
                {
                    await Task.Delay(80);
                    var poll = await ReadRegsAsync(0x04, 0, 9);
                    if (poll[2] > modbusSeqBefore && (poll[0] & 0x0002) == 0)
                    {
                        modbusSeqAfter = poll[2];
                        modbusVerdictAfter = poll[1];
                        break;
                    }
                }
                Require(modbusSeqAfter > modbusSeqBefore && modbusVerdictAfter == 1,
                    $"Modbus FC06 触发测量未在超时内完成或判定非 OK：seq {modbusSeqBefore}->{modbusSeqAfter}, verdict={modbusVerdictAfter}");

                // Read IEEE-754 float32 for Item 1 at IR 10..11
                var floatRegs = await ReadRegsAsync(0x04, 10, 2);
                uint bits = ((uint)floatRegs[0] << 16) | floatRegs[1];
                modbusFirstValue = BitConverter.UInt32BitsToSingle(bits);
                Require(float.IsFinite(modbusFirstValue) && modbusFirstValue > 10,
                    $"Modbus IEEE-754 浮点数解码异常：{modbusFirstValue}");
                // B1-06: Verify Modbus exception codes (qty=126 -> 0x03 Illegal Data Value; start=999 -> 0x02 Illegal Data Address)
                async Task<(byte Fc, byte ExCode)> ExpectModbusExceptionAsync(byte fc, ushort start, ushort qty)
                {
                    var pdu = new byte[5];
                    pdu[0] = fc;
                    BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(1, 2), start);
                    BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(3, 2), qty);
                    var req = new byte[7 + pdu.Length];
                    BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(0, 2), tx++);
                    BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(2, 2), 0);
                    BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(4, 2), (ushort)(pdu.Length + 1));
                    req[6] = 1;
                    Buffer.BlockCopy(pdu, 0, req, 7, pdu.Length);
                    await mbStream.WriteAsync(req);
                    var hdr = new byte[7];
                    await ReadExactAsync(mbStream, hdr, 7);
                    var len = BinaryPrimitives.ReadUInt16BigEndian(hdr.AsSpan(4, 2));
                    var resp = new byte[len - 1];
                    await ReadExactAsync(mbStream, resp, resp.Length);
                    return (resp[0], resp.Length > 1 ? resp[1] : (byte)0);
                }
                var (exFcQty, exCodeQty) = await ExpectModbusExceptionAsync(0x03, 0, 126);
                Require(exFcQty == 0x83 && exCodeQty == 0x03, $"B1-06: Modbus FC03 qty=126 应返回异常 0x03，实际 FC=0x{exFcQty:X2}, Ex=0x{exCodeQty:X2}");
                var (exFcAddr, exCodeAddr) = await ExpectModbusExceptionAsync(0x03, 999, 1);
                Require(exFcAddr == 0x83 && exCodeAddr == 0x02, $"B1-06: Modbus FC03 start=999 应返回异常 0x02，实际 FC=0x{exFcAddr:X2}, Ex=0x{exCodeAddr:X2}");
            }

            // =========================================================================
            // 3. Real HTTP / JSON REST API Client Test (+ B1-06 CORS & Token Auth)
            // =========================================================================
            int httpItemsCount;
            int httpPngBytes;
            using (var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{httpPort}") })
            {
                var stText = await http.GetStringAsync("/api/status");
                using (var stDoc = JsonDocument.Parse(stText))
                    Require(stDoc.RootElement.GetProperty("ok").GetBoolean() && stDoc.RootElement.GetProperty("lastVerdict").GetString() == "OK",
                        "HTTP GET /api/status 返回异常：" + stText);

                var metaResp = await http.PostAsync("/api/metadata",
                    new StringContent(JsonSerializer.Serialize(new { lot = "HTTP-LOT-99", serial = "0100", @operator = "MES-BOT" }), Encoding.UTF8, "application/json"));
                Require(metaResp.IsSuccessStatusCode, "HTTP POST /api/metadata 失败。");

                var measResp = await http.PostAsync("/api/measure",
                    new StringContent(JsonSerializer.Serialize(new { imagePath = testImgPath }), Encoding.UTF8, "application/json"));
                var measJson = await measResp.Content.ReadAsStringAsync();
                Require(measResp.IsSuccessStatusCode, "HTTP POST /api/measure 失败：" + measJson);
                using (var mDoc = JsonDocument.Parse(measJson))
                {
                    Require(mDoc.RootElement.GetProperty("verdict").GetString() == "OK", "HTTP 测量判定非 OK：" + measJson);
                    httpItemsCount = mDoc.RootElement.GetProperty("itemCount").GetInt32();
                    Require(httpItemsCount >= 3, "HTTP 返回测量项数量不足。");
                }

                var latestResp = await http.GetStringAsync("/api/result/latest");
                using (var lDoc = JsonDocument.Parse(latestResp))
                    Require(lDoc.RootElement.GetProperty("lotNumber").GetString() == "HTTP-LOT-99", "HTTP /api/result/latest 未包含更新后的批号。");

                var imgResp = await http.GetAsync("/api/result/image");
                Require(imgResp.IsSuccessStatusCode && imgResp.Content.Headers.ContentType?.MediaType == "image/png", "HTTP /api/result/image 未返回 image/png。");
                Require(!imgResp.Headers.Contains("Access-Control-Allow-Origin"), "B1-06: HTTP 响应不应暴露 Access-Control-Allow-Origin 通配头。");
                var pngBytes = await imgResp.Content.ReadAsByteArrayAsync();
                httpPngBytes = pngBytes.Length;
                Require(pngBytes.Length > 4096 && pngBytes[0] == 0x89 && pngBytes[1] == 0x50 && pngBytes[2] == 0x4E && pngBytes[3] == 0x47,
                    "HTTP /api/result/image 返回的 PNG 文件头无效。");
            }

            // B1-06: Verify HTTP API Token enforcement (401 without token, 200 with X-API-Key)
            testCfg.ApiToken = "TEST-B1-API-TOKEN-99887766";
            var (tokStarted, tokErrs) = CommService.UpdateSettings(testCfg, restartIfRunning: true);
            Require(tokStarted, "B1-06: 启用 API Token 重启通信服务失败：" + string.Join("; ", tokErrs));
            using (var httpAuth = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{httpPort}"), Timeout = TimeSpan.FromSeconds(10) })
            {
                var unauth = await httpAuth.GetAsync("/api/status");
                Require((int)unauth.StatusCode == 401, $"B1-06: 未携带 API Token 访问 /api/status 应返回 401，实际={(int)unauth.StatusCode}");
                using var reqWithKey = new HttpRequestMessage(HttpMethod.Get, "/api/status");
                reqWithKey.Headers.Add("X-API-Key", testCfg.ApiToken);
                var authed = await httpAuth.SendAsync(reqWithKey);
                Require(authed.IsSuccessStatusCode, $"B1-06: 携带正确 X-API-Key 访问 /api/status 应返回 200，实际={(int)authed.StatusCode}");
            }

            // =========================================================================
            // 4. Visual Audit of CommunicationSettingsWindow (Services + Live Traffic Log)
            // =========================================================================
            var logs = CommService.GetLogsSnapshot();
            Require(logs.Any(l => l.Protocol == "TCP") && logs.Any(l => l.Protocol == "MODBUS") && logs.Any(l => l.Protocol == "HTTP"),
                "实时通信日志未完整记录 TCP / MODBUS / HTTP 三类协议报文。");

            var commWin = new CommunicationSettingsWindow(CommService, root);
            App.PrepareHiddenVerification(commWin);
            commWin.Show();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await App.ExportVisual(commWin, Path.Combine(root, "comm-settings-services.png"));
            commWin.SelectTabForVerification(2);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await App.ExportVisual(commWin, Path.Combine(root, "comm-settings-monitor.png"));
            commWin.Close();

            return new
            {
                TcpPort = tcpPort,
                ModbusPort = modbusPort,
                HttpPort = httpPort,
                TcpPing = tcpPing,
                TcpProgramSwitch = tcpPw,
                TcpMeasureReply = tcpMeasure,
                TcpSavedPngBytes = new FileInfo(tcpSavedPng).Length,
                ModbusSequence = $"{modbusSeqBefore} -> {modbusSeqAfter}",
                ModbusVerdictCode = modbusVerdictAfter,
                ModbusItem1Float32 = modbusFirstValue,
                HttpItemsCount = httpItemsCount,
                HttpPngBytes = httpPngBytes,
                LoggedTrafficEntries = logs.Count
            };
        }
        finally
        {
            CommService.Stop();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    private static async Task ReadExactAsync(NetworkStream stream, byte[] buf, int count)
    {
        var read = 0;
        while (read < count)
        {
            var n = await stream.ReadAsync(buf.AsMemory(read, count - read));
            if (n == 0) throw new EndOfStreamException("Modbus TCP stream closed prematurely.");
            read += n;
        }
    }
}
