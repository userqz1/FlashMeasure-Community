namespace FlashMeasure.Core.Hardware;

/// <summary>Built-in 4-channel virtual lighting controller (Transmitted / Coaxial / 4-Sector Ring).</summary>
public sealed class VirtualLightingController : ILightingController
{
    public string DriverId => "simulator";
    public string DisplayName => "虚拟 4 通道光源控制器";
    public bool IsConnected { get; private set; }
    public IlluminationRecipe CurrentRecipe { get; private set; } = new();

    public event Action<IlluminationRecipe>? RecipeApplied;

    public Task ConnectAsync(HardwareConnectionConfig config, CancellationToken ct = default)
    {
        IsConnected = true;
        return Task.CompletedTask;
    }

    public Task DisconnectAsync(CancellationToken ct = default)
    {
        IsConnected = false;
        return Task.CompletedTask;
    }

    public Task ApplyRecipeAsync(IlluminationRecipe recipe, CancellationToken ct = default)
    {
        CurrentRecipe = recipe.Clone();
        RecipeApplied?.Invoke(CurrentRecipe);
        return Task.CompletedTask;
    }

    public Task TurnAllOffAsync(CancellationToken ct = default)
    {
        var off = CurrentRecipe.Clone();
        off.TransmittedEnabled = false;
        off.CoaxialEnabled = false;
        off.RingEnabled = false;
        CurrentRecipe = off;
        RecipeApplied?.Invoke(CurrentRecipe);
        return Task.CompletedTask;
    }

    public void Dispose() => IsConnected = false;
}

/// <summary>Built-in virtual 4-axis motorized stage (X: ±50 mm, Y: ±50 mm, Z: 0..50 mm, θ: 0..360°).</summary>
public sealed class VirtualStageController : IStageController
{
    private readonly object _lock = new();
    private StagePosition _position = new(0, 0, 25.0, 0, IsHomed: true, IsBusy: false);

    public string DriverId => "simulator";
    public string DisplayName => "虚拟电动载物台 (X/Y/Z/θ)";
    public bool IsConnected { get; private set; }
    public bool HasRotaryAxis { get; private set; } = true;
    public StagePosition Position { get { lock (_lock) return _position; } }

    public event Action<StagePosition>? PositionChanged;

    public Task ConnectAsync(HardwareConnectionConfig config, CancellationToken ct = default)
    {
        HasRotaryAxis = config.EnableRotaryUnit;
        IsConnected = true;
        PositionChanged?.Invoke(Position);
        return Task.CompletedTask;
    }

    public Task DisconnectAsync(CancellationToken ct = default)
    {
        IsConnected = false;
        return Task.CompletedTask;
    }

    public Task HomeAllAsync(CancellationToken ct = default)
    {
        UpdatePosition(new StagePosition(0, 0, 25.0, 0, IsHomed: true, IsBusy: false));
        return Task.CompletedTask;
    }

    public Task MoveRelativeAsync(double dxMm, double dyMm, double dzMm, double dThetaDeg, CancellationToken ct = default)
    {
        var cur = Position;
        return MoveAbsoluteAsync(
            cur.XMm + dxMm,
            cur.YMm + dyMm,
            cur.ZMm + dzMm,
            cur.ThetaDeg + dThetaDeg,
            ct);
    }

    public Task MoveAbsoluteAsync(double? xMm = null, double? yMm = null, double? zMm = null, double? thetaDeg = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var cur = Position;
        var nx = Math.Round(Math.Clamp(xMm ?? cur.XMm, -50.0, 50.0), 3);
        var ny = Math.Round(Math.Clamp(yMm ?? cur.YMm, -50.0, 50.0), 3);
        var nz = Math.Round(Math.Clamp(zMm ?? cur.ZMm, 0.0, 75.0), 3);
        var nt = thetaDeg.HasValue ? NormalizeAngle(thetaDeg.Value) : cur.ThetaDeg;
        UpdatePosition(new StagePosition(nx, ny, nz, Math.Round(nt, 2), IsHomed: true, IsBusy: false));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        var cur = Position;
        if (cur.IsBusy) UpdatePosition(cur with { IsBusy = false });
        return Task.CompletedTask;
    }

    private void UpdatePosition(StagePosition next)
    {
        lock (_lock) _position = next;
        PositionChanged?.Invoke(next);
    }

    private static double NormalizeAngle(double deg)
    {
        var a = deg % 360.0;
        return a < 0 ? a + 360.0 : a;
    }

    public void Dispose() => IsConnected = false;
}

/// <summary>
/// Built-in real-time optical camera simulator.
/// Responds physically to IlluminationRecipe (backlight / coaxial / 4-sector ring / exposure / gain),
/// OpticalLensMode (WideField vs HighPrecision zoom), and StagePosition (XY shift, θ rotation, Z defocus blur).
/// </summary>
public sealed class VirtualCameraDevice : ICameraDevice
{
    private readonly HardwareDeviceManager _manager;
    private readonly object _srcLock = new();
    private byte[]? _basePixels;
    private int _baseW, _baseH, _baseStride;
    private string _baseName = "虚拟标定工件";
    private CancellationTokenSource? _liveCts;
    private Task? _liveTask;
    private double _pixelsPerMm = 12.0;

    /// <summary>Simulated optimal focal plane in mm (AutoFocus searches and locks onto this Z plane).</summary>
    public double SimulatedBestFocusZMm { get; set; } = 25.0;

    public string DriverId => "simulator";
    public string DisplayName => "虚拟光学工业相机";
    public bool IsConnected { get; private set; }
    public bool IsLive { get; private set; }
    public OpticalLensMode LensMode { get; private set; } = OpticalLensMode.WideField;
    public double ExposureMicroseconds { get; private set; } = 8000;
    public double GainDb { get; private set; } = 0;

    public event Action<CameraFrame>? FrameReceived;
    public event Action<bool>? LiveStateChanged;

    public VirtualCameraDevice(HardwareDeviceManager manager)
    {
        _manager = manager;
        EnsureDefaultSyntheticScene();
    }

    public void SetBaseImage(byte[] bgraPixels, int width, int height, int stride, string sourceName)
    {
        if (width <= 0 || height <= 0 || stride < width * 4 || bgraPixels.Length < stride * height) return;
        lock (_srcLock)
        {
            _basePixels = (byte[])bgraPixels.Clone();
            _baseW = width;
            _baseH = height;
            _baseStride = stride;
            _baseName = string.IsNullOrWhiteSpace(sourceName) ? "当前视场工件" : sourceName;
        }
    }

    public bool TryGetBaseSource(out byte[] pixels, out int w, out int h, out int stride, out string name)
    {
        lock (_srcLock)
        {
            if (_basePixels is null) { pixels = []; w = h = stride = 0; name = ""; return false; }
            pixels = (byte[])_basePixels.Clone(); w = _baseW; h = _baseH; stride = _baseStride; name = _baseName;
            return true;
        }
    }

    public Task ConnectAsync(HardwareConnectionConfig config, CancellationToken ct = default)
    {
        _pixelsPerMm = Math.Clamp(config.StagePixelsPerMm, 1.0, 200.0);
        IsConnected = true;
        return Task.CompletedTask;
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        await StopLiveAsync(ct);
        IsConnected = false;
    }

    public Task StartLiveAsync(CancellationToken ct = default)
    {
        if (!IsConnected) IsConnected = true;
        if (IsLive) return Task.CompletedTask;
        IsLive = true;
        LiveStateChanged?.Invoke(true);
        _liveCts = new CancellationTokenSource();
        var token = _liveCts.Token;
        _liveTask = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var frame = RenderCurrentFrame();
                    FrameReceived?.Invoke(frame);
                }
                catch { }
                try { await Task.Delay(110, token); }
                catch (OperationCanceledException) { break; }
            }
        }, token);
        return Task.CompletedTask;
    }

    public async Task StopLiveAsync(CancellationToken ct = default)
    {
        if (!IsLive) return;
        IsLive = false;
        try { _liveCts?.Cancel(); } catch { }
        if (_liveTask is not null)
        {
            try { await _liveTask.WaitAsync(TimeSpan.FromMilliseconds(500), ct); } catch { }
            _liveTask = null;
        }
        _liveCts?.Dispose();
        _liveCts = null;
        LiveStateChanged?.Invoke(false);
    }

    public Task<CameraFrame> GrabSingleFrameAsync(CancellationToken ct = default)
    {
        if (!IsConnected) IsConnected = true;
        return Task.Run(RenderCurrentFrame, ct);
    }

    public Task SetExposureAsync(double exposureMicroseconds, double gainDb, CancellationToken ct = default)
    {
        ExposureMicroseconds = Math.Clamp(exposureMicroseconds, 50, 500000);
        GainDb = Math.Clamp(gainDb, 0, 24);
        return Task.CompletedTask;
    }

    public Task SetLensModeAsync(OpticalLensMode mode, CancellationToken ct = default)
    {
        LensMode = mode;
        return Task.CompletedTask;
    }

    private CameraFrame RenderCurrentFrame()
    {
        byte[] src;
        int srcW, srcH, srcStride;
        string srcName;
        lock (_srcLock)
        {
            if (_basePixels is null) EnsureDefaultSyntheticScene();
            src = _basePixels!;
            srcW = _baseW;
            srcH = _baseH;
            srcStride = _baseStride;
            srcName = _baseName;
        }

        // Keep live preview fast and smooth while preserving full native resolution on single capture
        var maxDim = IsLive ? 720 : Math.Max(srcW, srcH);
        var downScale = Math.Max(srcW, srcH) > maxDim ? (double)maxDim / Math.Max(srcW, srcH) : 1.0;
        var outW = Math.Max(64, (int)Math.Round(srcW * downScale));
        var outH = Math.Max(64, (int)Math.Round(srcH * downScale));
        var outStride = outW * 4;
        var dst = new byte[outStride * outH];

        var recipe = _manager.Lighting.CurrentRecipe;
        var pos = _manager.Stage.Position;

        // Lighting optical gain calculation
        var expGain = Math.Clamp(recipe.AutoBrightness ? 1.0 : (ExposureMicroseconds / 8000.0) * Math.Pow(10.0, GainDb / 20.0), 0.15, 3.0);
        var transFactor = recipe.TransmittedEnabled ? recipe.TransmittedBrightness / 80.0 : 0.12;
        var coaxAdd = recipe.CoaxialEnabled ? (recipe.CoaxialBrightness / 100.0) * 58.0 : 0.0;
        var ringT = recipe.RingEnabled && recipe.RingTopEnabled ? recipe.RingTop / 100.0 : 0.0;
        var ringB = recipe.RingEnabled && recipe.RingBottomEnabled ? recipe.RingBottom / 100.0 : 0.0;
        var ringL = recipe.RingEnabled && recipe.RingLeftEnabled ? recipe.RingLeft / 100.0 : 0.0;
        var ringR = recipe.RingEnabled && recipe.RingRightEnabled ? recipe.RingRight / 100.0 : 0.0;
        var hasRing = ringT > 0 || ringB > 0 || ringL > 0 || ringR > 0;

        // Optical magnification & stage XY/θ inverse mapping
        var mag = LensMode == OpticalLensMode.HighPrecision ? 2.0 : 1.0;
        var rad = -pos.ThetaDeg * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        var shiftSrcX = pos.XMm * _pixelsPerMm;
        var shiftSrcY = -pos.YMm * _pixelsPerMm;
        var srcCx = srcW * 0.5;
        var srcCy = srcH * 0.5;
        var outCx = outW * 0.5;
        var outCy = outH * 0.5;
        var invScale = 1.0 / (downScale * mag);
        var bgGray = (byte)Math.Clamp((int)Math.Round(220 * transFactor * expGain + coaxAdd * 0.5), 8, 252);

        for (var y = 0; y < outH; y++)
        {
            var ny = (double)y / outH;
            var dyOut = (y - outCy) * invScale;
            var rowOff = y * outStride;
            for (var x = 0; x < outW; x++)
            {
                var dxOut = (x - outCx) * invScale;
                var rx = dxOut * cos - dyOut * sin + srcCx - shiftSrcX;
                var ry = dxOut * sin + dyOut * cos + srcCy - shiftSrcY;

                int ix = (int)Math.Round(rx);
                int iy = (int)Math.Round(ry);
                byte b, g, r;
                if ((uint)ix < (uint)srcW && (uint)iy < (uint)srcH)
                {
                    var sOff = iy * srcStride + ix * 4;
                    b = src[sOff];
                    g = src[sOff + 1];
                    r = src[sOff + 2];

                    var lum = (r + g + b) / 3.0;
                    // Backlight scales bright background strongly; ring & coaxial illuminate dark part surface
                    var surfaceWeight = Math.Clamp((150.0 - lum) / 150.0, 0.0, 1.0);
                    double ringBoost = 0;
                    if (hasRing)
                    {
                        var nx = (double)x / outW;
                        var directional = ringT * (1.0 - ny * 0.65) + ringB * (0.35 + ny * 0.65)
                                        + ringL * (1.0 - nx * 0.65) + ringR * (0.35 + nx * 0.65);
                        ringBoost = directional * 26.0 * (0.35 + 0.65 * surfaceWeight);
                    }
                    var scale = transFactor * expGain;
                    var offset = (coaxAdd * (0.4 + 0.6 * surfaceWeight) + ringBoost) * expGain;
                    b = ClampByte(b * scale + offset);
                    g = ClampByte(g * scale + offset);
                    r = ClampByte(r * scale + offset);
                }
                else
                {
                    b = g = r = bgGray;
                }

                var dOff = rowOff + x * 4;
                dst[dOff] = b;
                dst[dOff + 1] = g;
                dst[dOff + 2] = r;
                dst[dOff + 3] = 255;
            }
        }

        // Physical Z-axis optical defocus simulation (separable box blur proportional to |Z - BestZ|)
        var defocusMm = Math.Abs(pos.ZMm - SimulatedBestFocusZMm);
        var blurRadius = (int)Math.Clamp(Math.Round(defocusMm * 0.7), 0, 9);
        if (blurRadius >= 1)
            ApplySeparableBoxBlur(dst, outW, outH, outStride, blurRadius);

        var sharpness = ComputeLaplacianSharpness(dst, outW, outH, outStride);
        var modeTag = LensMode == OpticalLensMode.HighPrecision ? "高精度" : "广角";
        return new CameraFrame(
            dst, outW, outH, outStride,
            DateTimeOffset.Now,
            $"{srcName} · {modeTag} · Z={pos.ZMm:0.0}mm",
            Math.Round(sharpness, 2));
    }

    public static double ComputeLaplacianSharpness(byte[] bgra, int w, int h, int stride)
    {
        if (w < 8 || h < 8) return 0;
        var step = Math.Max(1, Math.Min(w, h) / 180);
        double sumSq = 0;
        int count = 0;
        for (var y = step; y < h - step; y += step)
        {
            var row = y * stride;
            var up = (y - step) * stride;
            var dn = (y + step) * stride;
            for (var x = step; x < w - step; x += step)
            {
                var off = x * 4;
                var c = bgra[row + off + 1];
                var lap = 4 * c - bgra[up + off + 1] - bgra[dn + off + 1] - bgra[row + off - step * 4 + 1] - bgra[row + off + step * 4 + 1];
                sumSq += lap * lap;
                count++;
            }
        }
        return count > 0 ? Math.Sqrt(sumSq / count) : 0;
    }

    private static void ApplySeparableBoxBlur(byte[] bgra, int w, int h, int stride, int r)
    {
        var tmp = new byte[bgra.Length];
        var diam = 2 * r + 1;
        // Horizontal pass (grayscale-coupled for speed — optical cameras are mostly monochrome/neutral)
        for (var y = 0; y < h; y++)
        {
            var row = y * stride;
            int sb = 0, sg = 0, sr = 0;
            for (var k = -r; k <= r; k++)
            {
                var cx = Math.Clamp(k, 0, w - 1) * 4;
                sb += bgra[row + cx]; sg += bgra[row + cx + 1]; sr += bgra[row + cx + 2];
            }
            for (var x = 0; x < w; x++)
            {
                var o = row + x * 4;
                tmp[o] = (byte)(sb / diam);
                tmp[o + 1] = (byte)(sg / diam);
                tmp[o + 2] = (byte)(sr / diam);
                tmp[o + 3] = 255;
                var rem = Math.Clamp(x - r, 0, w - 1) * 4;
                var add = Math.Clamp(x + r + 1, 0, w - 1) * 4;
                sb += bgra[row + add] - bgra[row + rem];
                sg += bgra[row + add + 1] - bgra[row + rem + 1];
                sr += bgra[row + add + 2] - bgra[row + rem + 2];
            }
        }
        // Vertical pass
        for (var x = 0; x < w; x++)
        {
            var xo = x * 4;
            int sb = 0, sg = 0, sr = 0;
            for (var k = -r; k <= r; k++)
            {
                var cy = Math.Clamp(k, 0, h - 1) * stride + xo;
                sb += tmp[cy]; sg += tmp[cy + 1]; sr += tmp[cy + 2];
            }
            for (var y = 0; y < h; y++)
            {
                var o = y * stride + xo;
                bgra[o] = (byte)(sb / diam);
                bgra[o + 1] = (byte)(sg / diam);
                bgra[o + 2] = (byte)(sr / diam);
                bgra[o + 3] = 255;
                var rem = Math.Clamp(y - r, 0, h - 1) * stride + xo;
                var add = Math.Clamp(y + r + 1, 0, h - 1) * stride + xo;
                sb += tmp[add] - tmp[rem];
                sg += tmp[add + 1] - tmp[rem + 1];
                sr += tmp[add + 2] - tmp[rem + 2];
            }
        }
    }

    private void EnsureDefaultSyntheticScene()
    {
        const int w = 640, h = 480;
        var stride = w * 4;
        var buf = new byte[stride * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var insidePlate = x is >= 110 and <= 530 && y is >= 90 and <= 390;
                var d1 = Math.Sqrt(Math.Pow(x - 220, 2) + Math.Pow(y - 240, 2));
                var d2 = Math.Sqrt(Math.Pow(x - 420, 2) + Math.Pow(y - 240, 2));
                var hole = d1 < 46 || d2 < 46;
                var val = (byte)(insidePlate && !hole ? 26 : 226);
                var o = y * stride + x * 4;
                buf[o] = buf[o + 1] = buf[o + 2] = val;
                buf[o + 3] = 255;
            }
        }
        _basePixels = buf; _baseW = w; _baseH = h; _baseStride = stride; _baseName = "虚拟标定工件";
    }

    private static byte ClampByte(double v) => v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)Math.Round(v);

    public void Dispose()
    {
        try { _liveCts?.Cancel(); } catch { }
        _liveCts?.Dispose();
        IsLive = false;
        IsConnected = false;
    }
}

/// <summary>
/// Universal Contrast-Based Auto-Focus service (instrument layout spec AF).
/// Works identically for both VirtualCameraDevice and any future real industrial ICameraDevice + IStageController!
/// </summary>
public sealed class ContrastAutoFocusService : IAutoFocusService
{
    public async Task<AutoFocusResult> RunAutoFocusAsync(
        ICameraDevice camera,
        IStageController stage,
        double scanHalfRangeMm = 12.0,
        int coarseSteps = 13,
        CancellationToken ct = default)
    {
        if (!stage.IsConnected)
            return new AutoFocusResult(false, stage.Position.ZMm, 0, [], "电动 Z 轴载物台未连接。");
        if (!camera.IsConnected)
            return new AutoFocusResult(false, stage.Position.ZMm, 0, [], "相机未连接，无法采集对焦清晰度图像。");

        var startZ = stage.Position.ZMm;
        var zMin = Math.Max(0.0, startZ - scanHalfRangeMm);
        var zMax = Math.Min(75.0, startZ + scanHalfRangeMm);
        var steps = Math.Max(5, coarseSteps);
        var coarseStep = Math.Max(1.0, (zMax - zMin) / (steps - 1));
        var samples = new List<FocusSample>(steps + 15);

        async Task<double> ProbeAsync(double z)
        {
            ct.ThrowIfCancellationRequested();
            var clamped = Math.Clamp(z, 0.0, 75.0);
            await stage.MoveAbsoluteAsync(zMm: clamped, ct: ct);
            var frame = await camera.GrabSingleFrameAsync(ct);
            var score = frame.FocusSharpness > 0 ? frame.FocusSharpness : VirtualCameraDevice.ComputeLaplacianSharpness(frame.BgraPixels, frame.Width, frame.Height, frame.Stride);
            samples.Add(new FocusSample(Math.Round(clamped, 3), Math.Round(score, 2)));
            return score;
        }

        // Coarse sweep
        var bestZ = startZ;
        var bestScore = -1.0;
        for (var i = 0; i < steps; i++)
        {
            var z = zMin + (zMax - zMin) * i / (steps - 1);
            var score = await ProbeAsync(z);
            if (score > bestScore) { bestScore = score; bestZ = z; }
        }

        // Adaptive boundary expansion: if sharpness is still peaking at the scan window edge,
        // continue stepping in that direction across full Z travel (0..75 mm) until the true peak is bracketed.
        var expandDir = bestZ >= zMax - coarseStep * 0.6 && zMax < 75.0 ? 1.0
                      : bestZ <= zMin + coarseStep * 0.6 && zMin > 0.0 ? -1.0
                      : 0.0;
        if (expandDir != 0.0)
        {
            var z = expandDir > 0 ? zMax : zMin;
            var declines = 0;
            while (declines < 2)
            {
                var nextZ = Math.Clamp(z + expandDir * coarseStep, 0.0, 75.0);
                if (Math.Abs(nextZ - z) < 0.05) break;
                z = nextZ;
                var score = await ProbeAsync(z);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestZ = z;
                    declines = 0;
                }
                else
                {
                    declines++;
                }
            }
        }

        // Fine sweep around coarse peak (±1.5 mm)
        var fineMin = Math.Max(0.0, bestZ - 1.5);
        var fineMax = Math.Min(75.0, bestZ + 1.5);
        for (var i = 0; i < 7; i++)
        {
            var z = fineMin + (fineMax - fineMin) * i / 6.0;
            var score = await ProbeAsync(z);
            if (score > bestScore) { bestScore = score; bestZ = z; }
        }

        // Move cleanly to sharpest focal plane
        await stage.MoveAbsoluteAsync(zMm: bestZ, ct: ct);
        return new AutoFocusResult(true, Math.Round(bestZ, 3), Math.Round(bestScore, 2), samples, $"AF 自动对焦完成：最佳 Z = {bestZ:0.00} mm（清晰度 {bestScore:0.0}）");
    }
}

// =========================================================================
// Unbound Real-Device Adapter Placeholders (Clear Guidance Until SDK Added)
// =========================================================================

internal sealed class UnboundVendorCameraDevice(string id, string name) : ICameraDevice
{
    public string DriverId => id;
    public string DisplayName => name;
    public bool IsConnected => false;
    public bool IsLive => false;
    public OpticalLensMode LensMode => OpticalLensMode.WideField;
    public double ExposureMicroseconds => 8000;
    public double GainDb => 0;
    public event Action<CameraFrame>? FrameReceived { add { } remove { } }
    public event Action<bool>? LiveStateChanged { add { } remove { } }
    private NotSupportedException NotPlugged() => new($"尚未安装「{name}」真机驱动插件。请在硬件配置中切换为「内置光学虚拟相机」，或联系供应商安装对应硬件驱动。");
    public Task ConnectAsync(HardwareConnectionConfig config, CancellationToken ct = default) => throw NotPlugged();
    public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task StartLiveAsync(CancellationToken ct = default) => throw NotPlugged();
    public Task StopLiveAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task<CameraFrame> GrabSingleFrameAsync(CancellationToken ct = default) => throw NotPlugged();
    public Task SetExposureAsync(double exposureMicroseconds, double gainDb, CancellationToken ct = default) => throw NotPlugged();
    public Task SetLensModeAsync(OpticalLensMode mode, CancellationToken ct = default) => throw NotPlugged();
    public void Dispose() { }
}

internal sealed class UnboundVendorLightingController(string id, string name) : ILightingController
{
    public string DriverId => id;
    public string DisplayName => name;
    public bool IsConnected => false;
    public IlluminationRecipe CurrentRecipe { get; private set; } = new();
    public event Action<IlluminationRecipe>? RecipeApplied { add { } remove { } }
    private NotSupportedException NotPlugged() => new($"尚未安装「{name}」真实光源驱动插件。请在硬件配置中切换为「内置虚拟光源控制器」，或联系供应商安装对应硬件驱动。");
    public Task ConnectAsync(HardwareConnectionConfig config, CancellationToken ct = default) => throw NotPlugged();
    public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task ApplyRecipeAsync(IlluminationRecipe recipe, CancellationToken ct = default) => throw NotPlugged();
    public Task TurnAllOffAsync(CancellationToken ct = default) => Task.CompletedTask;
    public void Dispose() { }
}

internal sealed class UnboundVendorStageController(string id, string name) : IStageController
{
    public string DriverId => id;
    public string DisplayName => name;
    public bool IsConnected => false;
    public bool HasRotaryAxis => true;
    public StagePosition Position => new(0, 0, 25, 0, IsHomed: false, IsBusy: false);
    public event Action<StagePosition>? PositionChanged { add { } remove { } }
    private NotSupportedException NotPlugged() => new($"尚未安装「{name}」真实运动控制驱动插件。请在硬件配置中切换为「内置虚拟电动载物台」，或联系供应商安装对应硬件驱动。");
    public Task ConnectAsync(HardwareConnectionConfig config, CancellationToken ct = default) => throw NotPlugged();
    public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task HomeAllAsync(CancellationToken ct = default) => throw NotPlugged();
    public Task MoveRelativeAsync(double dxMm, double dyMm, double dzMm, double dThetaDeg, CancellationToken ct = default) => throw NotPlugged();
    public Task MoveAbsoluteAsync(double? xMm = null, double? yMm = null, double? zMm = null, double? thetaDeg = null, CancellationToken ct = default) => throw NotPlugged();
    public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
    public void Dispose() { }
}
