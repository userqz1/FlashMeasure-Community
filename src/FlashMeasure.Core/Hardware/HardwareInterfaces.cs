namespace FlashMeasure.Core.Hardware;

/// <summary>Optical magnification lens mode (instrument layout spec: 广角测量模式 / 高精度测量模式).</summary>
public enum OpticalLensMode
{
    WideField = 0,
    HighPrecision = 1
}

/// <summary>
/// Persisted per-program illumination, exposure &amp; optical recipe (instrument layout spec).
/// Automatically serialized inside .fmprog files so each workpiece restores its exact lighting.
/// </summary>
public sealed class IlluminationRecipe
{
    public bool TransmittedEnabled { get; set; } = true;
    public int TransmittedBrightness { get; set; } = 80;

    public bool CoaxialEnabled { get; set; }
    public int CoaxialBrightness { get; set; } = 0;

    public bool RingEnabled { get; set; }
    public bool RingTopEnabled { get; set; } = true;
    public bool RingBottomEnabled { get; set; } = true;
    public bool RingLeftEnabled { get; set; } = true;
    public bool RingRightEnabled { get; set; } = true;
    public int RingTop { get; set; } = 40;
    public int RingBottom { get; set; } = 40;
    public int RingLeft { get; set; } = 40;
    public int RingRight { get; set; } = 40;

    public double ExposureMicroseconds { get; set; } = 8000;
    public double GainDb { get; set; } = 0;
    public bool AutoBrightness { get; set; }
    public OpticalLensMode LensMode { get; set; } = OpticalLensMode.WideField;
    public double FocusZMm { get; set; } = 25.0;

    public IlluminationRecipe Clone() => new()
    {
        TransmittedEnabled = TransmittedEnabled,
        TransmittedBrightness = Math.Clamp(TransmittedBrightness, 0, 100),
        CoaxialEnabled = CoaxialEnabled,
        CoaxialBrightness = Math.Clamp(CoaxialBrightness, 0, 100),
        RingEnabled = RingEnabled,
        RingTopEnabled = RingTopEnabled,
        RingBottomEnabled = RingBottomEnabled,
        RingLeftEnabled = RingLeftEnabled,
        RingRightEnabled = RingRightEnabled,
        RingTop = Math.Clamp(RingTop, 0, 100),
        RingBottom = Math.Clamp(RingBottom, 0, 100),
        RingLeft = Math.Clamp(RingLeft, 0, 100),
        RingRight = Math.Clamp(RingRight, 0, 100),
        ExposureMicroseconds = Math.Clamp(ExposureMicroseconds, 50, 500000),
        GainDb = Math.Clamp(GainDb, 0, 24),
        AutoBrightness = AutoBrightness,
        LensMode = LensMode,
        FocusZMm = Math.Clamp(FocusZMm, 0, 100)
    };
}

/// <summary>Live coordinates of motorized XY / Z / θ stage (instrument layout spec, 3-6, 4-5).</summary>
public sealed record StagePosition(
    double XMm,
    double YMm,
    double ZMm,
    double ThetaDeg,
    bool IsHomed = true,
    bool IsBusy = false);

/// <summary>Platform-independent BGRA32 camera frame with real-time focus sharpness metric.</summary>
public sealed record CameraFrame(
    byte[] BgraPixels,
    int Width,
    int Height,
    int Stride,
    DateTimeOffset Timestamp,
    string SourceDescription,
    double FocusSharpness);

public sealed record FocusSample(double ZMm, double Sharpness);

public sealed record AutoFocusResult(
    bool Success,
    double BestZMm,
    double BestSharpness,
    List<FocusSample> SweepCurve,
    string Message);

public sealed record HardwareDriverDescriptor(
    string DriverId,
    string DisplayName,
    string Category,
    bool IsBuiltIn,
    string Notes);

/// <summary>Persisted hardware connection &amp; driver selection (stored in LocalSettings.Hardware).</summary>
public sealed class HardwareConnectionConfig
{
    public string CameraDriverId { get; set; } = "simulator";
    public string CameraEndpoint { get; set; } = "Virtual-Optical-Sim";
    public string LightingDriverId { get; set; } = "simulator";
    public string LightingPort { get; set; } = "SIM-LIGHT-4CH";
    public string StageDriverId { get; set; } = "simulator";
    public string StageEndpoint { get; set; } = "SIM-STAGE-XYZT";
    public bool EnableRotaryUnit { get; set; } = true;
    public double StagePixelsPerMm { get; set; } = 12.0;

    public HardwareConnectionConfig Clone() => new()
    {
        CameraDriverId = CameraDriverId,
        CameraEndpoint = CameraEndpoint,
        LightingDriverId = LightingDriverId,
        LightingPort = LightingPort,
        StageDriverId = StageDriverId,
        StageEndpoint = StageEndpoint,
        EnableRotaryUnit = EnableRotaryUnit,
        StagePixelsPerMm = StagePixelsPerMm
    };
}

// =========================================================================
// Pluggable Hardware Interfaces — Drop in Real Vendor SDKs Without Changing UI
// =========================================================================

public interface ICameraDevice : IDisposable
{
    string DriverId { get; }
    string DisplayName { get; }
    bool IsConnected { get; }
    bool IsLive { get; }
    OpticalLensMode LensMode { get; }
    double ExposureMicroseconds { get; }
    double GainDb { get; }

    event Action<CameraFrame>? FrameReceived;
    event Action<bool>? LiveStateChanged;

    Task ConnectAsync(HardwareConnectionConfig config, CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);
    Task StartLiveAsync(CancellationToken ct = default);
    Task StopLiveAsync(CancellationToken ct = default);
    Task<CameraFrame> GrabSingleFrameAsync(CancellationToken ct = default);
    Task SetExposureAsync(double exposureMicroseconds, double gainDb, CancellationToken ct = default);
    Task SetLensModeAsync(OpticalLensMode mode, CancellationToken ct = default);
}

public interface ILightingController : IDisposable
{
    string DriverId { get; }
    string DisplayName { get; }
    bool IsConnected { get; }
    IlluminationRecipe CurrentRecipe { get; }

    event Action<IlluminationRecipe>? RecipeApplied;

    Task ConnectAsync(HardwareConnectionConfig config, CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);
    Task ApplyRecipeAsync(IlluminationRecipe recipe, CancellationToken ct = default);
    Task TurnAllOffAsync(CancellationToken ct = default);
}

public interface IStageController : IDisposable
{
    string DriverId { get; }
    string DisplayName { get; }
    bool IsConnected { get; }
    bool HasRotaryAxis { get; }
    StagePosition Position { get; }

    event Action<StagePosition>? PositionChanged;

    Task ConnectAsync(HardwareConnectionConfig config, CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);
    Task HomeAllAsync(CancellationToken ct = default);
    Task MoveRelativeAsync(double dxMm, double dyMm, double dzMm, double dThetaDeg, CancellationToken ct = default);
    Task MoveAbsoluteAsync(double? xMm = null, double? yMm = null, double? zMm = null, double? thetaDeg = null, CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);
}

public interface IAutoFocusService
{
    Task<AutoFocusResult> RunAutoFocusAsync(
        ICameraDevice camera,
        IStageController stage,
        double scanHalfRangeMm = 12.0,
        int coarseSteps = 13,
        CancellationToken ct = default);
}

/// <summary>
/// Central facade managing pluggable Camera, Lighting, Stage, and AutoFocus devices.
/// To integrate real hardware (e.g. Hikvision MVS, Basler Pylon, OPT RS232, ZMotion/PLC),
/// register factories via RegisterCameraFactory / RegisterLightingFactory / RegisterStageFactory.
/// </summary>
public sealed class HardwareDeviceManager : IDisposable
{
    private readonly Dictionary<string, (HardwareDriverDescriptor Desc, Func<HardwareDeviceManager, ICameraDevice> Factory)> _cameraDrivers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (HardwareDriverDescriptor Desc, Func<HardwareDeviceManager, ILightingController> Factory)> _lightingDrivers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (HardwareDriverDescriptor Desc, Func<HardwareDeviceManager, IStageController> Factory)> _stageDrivers = new(StringComparer.OrdinalIgnoreCase);

    public HardwareConnectionConfig Config { get; private set; }
    public ICameraDevice Camera { get; private set; }
    public ILightingController Lighting { get; private set; }
    public IStageController Stage { get; private set; }
    public IAutoFocusService AutoFocus { get; }

    public IReadOnlyList<HardwareDriverDescriptor> AvailableCameraDrivers => _cameraDrivers.Values.Select(x => x.Desc).ToList();
    public IReadOnlyList<HardwareDriverDescriptor> AvailableLightingDrivers => _lightingDrivers.Values.Select(x => x.Desc).ToList();
    public IReadOnlyList<HardwareDriverDescriptor> AvailableStageDrivers => _stageDrivers.Values.Select(x => x.Desc).ToList();

    public event Action? DevicesReconfigured;
    public event Action<string, string>? HardwareFaultOccurred;
    public event Action<string, string>? HardwareFaultRecovered;

    public HardwareDeviceManager(HardwareConnectionConfig? initialConfig = null)
    {
        Config = initialConfig?.Clone() ?? new HardwareConnectionConfig();
        AutoFocus = new ContrastAutoFocusService();

        // Register built-in full optical simulator drivers
        RegisterCameraFactory(
            new("simulator", "内置光学虚拟相机（仿真取流 / 切镜 / 离焦）", "camera", true, "支持实时帧流、高精度/广角切换、Z 轴离焦与 XY/θ 运动联动"),
            mgr => new VirtualCameraDevice(mgr));
        RegisterLightingFactory(
            new("simulator", "内置 4 通道虚拟光源控制器（背光 / 同轴 / 4区环光）", "lighting", true, "实时调节仿真画面的背光、同轴与四象限环形照明效果"),
            _ => new VirtualLightingController());
        RegisterStageFactory(
            new("simulator", "内置虚拟电动载物台（X / Y / Z / θ 四轴）", "stage", true, "支持相对点动、绝对定位、回原点与 AF 自动对焦联调"),
            _ => new VirtualStageController());

        // Register standard industrial adapter placeholders (clear errors until vendor SDK DLL is plugged in)
        RegisterCameraFactory(
            new("hikvision-mvs", "海康机器人 MVS 工业相机（预留驱动接口）", "camera", false, "安装海康 MVS 工业相机驱动插件后自动启用"),
            _ => new UnboundVendorCameraDevice("hikvision-mvs", "海康 MVS 相机"));
        RegisterCameraFactory(
            new("basler-pylon", "Basler Pylon 工业相机（预留驱动接口）", "camera", false, "安装 Basler Pylon 工业相机驱动插件后自动启用"),
            _ => new UnboundVendorCameraDevice("basler-pylon", "Basler Pylon 相机"));
        RegisterCameraFactory(
            new("daheng-galaxy", "大恒水星 Galaxy 工业相机（预留驱动接口）", "camera", false, "安装大恒水星工业相机驱动插件后自动启用"),
            _ => new UnboundVendorCameraDevice("daheng-galaxy", "大恒 Galaxy 相机"));

        RegisterLightingFactory(
            new("opt-serial", "OPT / 串口 4 通道光源控制器（预留 RS-232 接口）", "lighting", false, "安装 OPT 串口光源驱动插件后自动启用"),
            _ => new UnboundVendorLightingController("opt-serial", "OPT 串口光源控制器"));
        RegisterLightingFactory(
            new("modbus-tcp-light", "以太网 / Modbus-TCP 光源控制器（预留接口）", "lighting", false, "安装网口光源驱动插件后自动启用"),
            _ => new UnboundVendorLightingController("modbus-tcp-light", "网口光源控制器"));

        RegisterStageFactory(
            new("zmotion-tcp", "正运动 ZMotion 运动控制卡（预留接口）", "stage", false, "安装正运动控制卡驱动插件后自动启用"),
            _ => new UnboundVendorStageController("zmotion-tcp", "ZMotion 运动控制卡"));
        RegisterStageFactory(
            new("plc-modbus-stage", "PLC / Modbus-TCP 电动载物台（预留接口）", "stage", false, "安装 PLC 电动载物台驱动插件后自动启用"),
            _ => new UnboundVendorStageController("plc-modbus-stage", "PLC 载物台控制器"));

        Lighting = CreateLighting(Config.LightingDriverId);
        Stage = CreateStage(Config.StageDriverId);
        Camera = CreateCamera(Config.CameraDriverId);
    }

    public void RegisterCameraFactory(HardwareDriverDescriptor desc, Func<HardwareDeviceManager, ICameraDevice> factory)
        => _cameraDrivers[desc.DriverId] = (desc, factory);

    public void RegisterLightingFactory(HardwareDriverDescriptor desc, Func<HardwareDeviceManager, ILightingController> factory)
        => _lightingDrivers[desc.DriverId] = (desc, factory);

    public void RegisterStageFactory(HardwareDriverDescriptor desc, Func<HardwareDeviceManager, IStageController> factory)
        => _stageDrivers[desc.DriverId] = (desc, factory);

    private ICameraDevice CreateCamera(string id)
        => _cameraDrivers.TryGetValue(id, out var entry) ? entry.Factory(this) : _cameraDrivers["simulator"].Factory(this);

    private ILightingController CreateLighting(string id)
        => _lightingDrivers.TryGetValue(id, out var entry) ? entry.Factory(this) : _lightingDrivers["simulator"].Factory(this);

    private IStageController CreateStage(string id)
        => _stageDrivers.TryGetValue(id, out var entry) ? entry.Factory(this) : _stageDrivers["simulator"].Factory(this);

    public async Task ConnectAllAsync(CancellationToken ct = default)
    {
        await Lighting.ConnectAsync(Config, ct);
        await Stage.ConnectAsync(Config, ct);
        await Camera.ConnectAsync(Config, ct);
    }

    /// <summary>
    /// Ensures the camera is connected, attempting clean disconnect + reconnect if dropped.
    /// </summary>
    public async Task<bool> EnsureCameraConnectedAsync(CancellationToken ct = default)
    {
        if (Camera.IsConnected) return true;
        try
        {
            try { await Camera.DisconnectAsync(ct); } catch { }
            await Camera.ConnectAsync(Config, ct);
            if (Camera.IsConnected)
            {
                HardwareFaultRecovered?.Invoke("camera", $"相机 {Camera.DisplayName} 已自动重连恢复。");
                return true;
            }
        }
        catch (Exception ex)
        {
            HardwareFaultOccurred?.Invoke("camera", $"相机重连失败：{ex.Message}");
        }
        return false;
    }

    /// <summary>
    /// Grabs a single frame with automatic disconnect/reconnect recovery for transient camera drop-outs.
    /// </summary>
    public async Task<CameraFrame> GrabFrameResilientAsync(int maxRetries = 2, int retryDelayMs = 150, CancellationToken ct = default)
    {
        var attempts = Math.Clamp(maxRetries, 0, 5) + 1;
        Exception? lastError = null;
        var wasLive = Camera.IsLive;

        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!Camera.IsConnected)
                {
                    HardwareFaultOccurred?.Invoke("camera", $"检测到相机断开连接，正在执行第 {attempt} 次重连…");
                    await Camera.ConnectAsync(Config, ct);
                }
                var frame = await Camera.GrabSingleFrameAsync(ct);
                if (attempt > 1)
                {
                    if (wasLive && !Camera.IsLive)
                    {
                        try { await Camera.StartLiveAsync(ct); } catch { }
                    }
                    HardwareFaultRecovered?.Invoke("camera", $"相机在第 {attempt} 次尝试后重连取图成功。");
                }
                return frame;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                lastError = ex;
                HardwareFaultOccurred?.Invoke("camera", $"采图异常（第 {attempt}/{attempts} 次）：{ex.Message}");
                if (attempt >= attempts) break;
                try { if (Camera.IsLive) await Camera.StopLiveAsync(ct); } catch { }
                try { await Camera.DisconnectAsync(ct); } catch { }
                if (retryDelayMs > 0) await Task.Delay(retryDelayMs, ct);
                try { await Camera.ConnectAsync(Config, ct); } catch { }
            }
        }

        throw new IOException($"相机采图连续 {attempts} 次失败（已尝试自动重连）：{lastError?.Message}", lastError);
    }

    public async Task ReconfigureAsync(HardwareConnectionConfig newConfig, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(newConfig);
        await StopAndDisconnectAllAsync(ct);

        byte[]? preservedBasePixels = null;
        int preservedW = 0, preservedH = 0, preservedStride = 0;
        string preservedName = "";
        if (Camera is VirtualCameraDevice oldVirtual && oldVirtual.TryGetBaseSource(out var px, out var w, out var h, out var st, out var nm))
        {
            preservedBasePixels = px; preservedW = w; preservedH = h; preservedStride = st; preservedName = nm;
        }

        Camera.Dispose();
        Lighting.Dispose();
        Stage.Dispose();

        Config = newConfig.Clone();
        Lighting = CreateLighting(Config.LightingDriverId);
        Stage = CreateStage(Config.StageDriverId);
        Camera = CreateCamera(Config.CameraDriverId);

        if (Camera is VirtualCameraDevice newVirtual && preservedBasePixels is not null)
            newVirtual.SetBaseImage(preservedBasePixels, preservedW, preservedH, preservedStride, preservedName);

        await ConnectAllAsync(ct);
        DevicesReconfigured?.Invoke();
    }

    public async Task StopAndDisconnectAllAsync(CancellationToken ct = default)
    {
        try { if (Camera.IsLive) await Camera.StopLiveAsync(ct); } catch { }
        try { await Camera.DisconnectAsync(ct); } catch { }
        try { await Lighting.DisconnectAsync(ct); } catch { }
        try { await Stage.DisconnectAsync(ct); } catch { }
    }

    public void FeedSimulatedSceneImage(byte[] bgraPixels, int width, int height, int stride, string sourceName)
    {
        if (Camera is VirtualCameraDevice vcam)
            vcam.SetBaseImage(bgraPixels, width, height, stride, sourceName);
    }

    public void Dispose()
    {
        try { Camera.Dispose(); } catch { }
        try { Lighting.Dispose(); } catch { }
        try { Stage.Dispose(); } catch { }
    }
}
