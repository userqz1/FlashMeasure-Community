using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlashMeasure.Core;

public static class ProgramStorage
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true, PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };
    public static MeasurementProgram Snapshot(MeasurementProgram program) =>
        JsonSerializer.Deserialize<MeasurementProgram>(JsonSerializer.Serialize(program, JsonOptions), JsonOptions)!;
    public static void Save(MeasurementProgram program, string path)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var assetDir = path + ".assets";
        Directory.CreateDirectory(assetDir);
        var snapshot = Snapshot(program);
        var keptAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var programDir = Path.GetDirectoryName(path)!;
        string CopyAsset(string source, string name)
        {
            if (!File.Exists(source)) throw new FileNotFoundException("程序资源不存在", source);
            var destination = Path.Combine(assetDir, name);
            if (!string.Equals(Path.GetFullPath(source), destination, StringComparison.OrdinalIgnoreCase)) File.Copy(source, destination, true);
            keptAssets.Add(destination);
            return Path.GetRelativePath(programDir, destination);
        }
        var assetRevision = Guid.NewGuid().ToString("N");
        string? newRefFull = null, newModelFull = null, newDxfFull = null;
        if (!string.IsNullOrWhiteSpace(program.ReferenceImagePath))
        {
            snapshot.ReferenceImagePath = CopyAsset(program.ReferenceImagePath, "reference-" + assetRevision + Path.GetExtension(program.ReferenceImagePath));
            newRefFull = Path.GetFullPath(snapshot.ReferenceImagePath, programDir);
        }
        if (program.Template.Enabled)
        {
            snapshot.Template.ModelPath = CopyAsset(program.Template.ModelPath, "location-" + assetRevision + ".qgsm");
            newModelFull = Path.GetFullPath(snapshot.Template.ModelPath, programDir);
        }
        else if (!string.IsNullOrWhiteSpace(program.Template.ModelPath) && File.Exists(program.Template.ModelPath))
        {
            snapshot.Template.ModelPath = CopyAsset(program.Template.ModelPath, "location-" + assetRevision + ".qgsm");
            newModelFull = Path.GetFullPath(snapshot.Template.ModelPath, programDir);
        }
        if (program.CadOverlay is { Enabled: true } && !string.IsNullOrWhiteSpace(program.CadOverlay.DxfPath))
        {
            snapshot.CadOverlay.DxfPath = CopyAsset(program.CadOverlay.DxfPath, "cad-" + assetRevision + ".dxf");
            newDxfFull = Path.GetFullPath(snapshot.CadOverlay.DxfPath, programDir);
        }
        else if (!string.IsNullOrWhiteSpace(program.CadOverlay?.DxfPath) && File.Exists(program.CadOverlay.DxfPath))
        {
            snapshot.CadOverlay.DxfPath = CopyAsset(program.CadOverlay.DxfPath, "cad-" + assetRevision + ".dxf");
            newDxfFull = Path.GetFullPath(snapshot.CadOverlay.DxfPath, programDir);
        }
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".new";
        var jsonBytes = new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(snapshot, JsonOptions));
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(jsonBytes, 0, jsonBytes.Length);
                fs.Flush(flushToDisk: true);
            }
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp)) try { File.Delete(temp); } catch { }
        }
        program.FilePath = path;
        if (newRefFull is not null) program.ReferenceImagePath = newRefFull;
        if (newModelFull is not null) program.Template.ModelPath = newModelFull;
        if (newDxfFull is not null && program.CadOverlay is not null) program.CadOverlay.DxfPath = newDxfFull;
        try
        {
            foreach (var f in Directory.EnumerateFiles(assetDir))
            {
                var fn = Path.GetFileName(f);
                if (!keptAssets.Contains(f) &&
                    (fn.StartsWith("reference-", StringComparison.OrdinalIgnoreCase) ||
                     fn.StartsWith("location-", StringComparison.OrdinalIgnoreCase) ||
                     fn.StartsWith("cad-", StringComparison.OrdinalIgnoreCase)))
                {
                    try { File.Delete(f); } catch { }
                }
            }
        }
        catch { }
    }
    public static MeasurementProgram Load(string path)
    {
        path = Path.GetFullPath(path);
        MeasurementProgram program;
        try
        {
            program = JsonSerializer.Deserialize<MeasurementProgram>(File.ReadAllText(path), JsonOptions)
                ?? throw new InvalidDataException("无法读取测量程序。");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"测量程序文件已损坏或格式无效：{ex.Message}", ex);
        }
        if (program.FormatVersion != 1) throw new InvalidDataException("不支持此测量程序版本。");
        var directory = Path.GetDirectoryName(path)!;
        program.Items ??= [];
        program.Annotations ??= [];
        program.Template ??= new();
        program.Calibration ??= new();
        program.Datum ??= new();
        program.Illumination ??= new();
        program.LayerConditions ??= [];
        program.HiddenLayers ??= [];
        program.CadOverlay ??= new();
        if (!string.IsNullOrWhiteSpace(program.ReferenceImagePath)) program.ReferenceImagePath = Path.GetFullPath(program.ReferenceImagePath, directory);
        if (!string.IsNullOrWhiteSpace(program.Template.ModelPath)) program.Template.ModelPath = Path.GetFullPath(program.Template.ModelPath, directory);
        if (!string.IsNullOrWhiteSpace(program.CadOverlay.DxfPath))
            program.CadOverlay.DxfPath = Path.GetFullPath(program.CadOverlay.DxfPath, directory);
        foreach (var item in program.Items)
        {
            if (string.IsNullOrWhiteSpace(item.Layer)) item.Layer = "默认图层";
            if (string.IsNullOrWhiteSpace(item.MaterialCondition)) item.MaterialCondition = "RFS";
        }
        program.FilePath = path;
        return program;
    }
    public static CalibrationSettings LoadCalibration(string path) => JsonSerializer.Deserialize<CalibrationSettings>(File.ReadAllText(path), JsonOptions) ?? throw new InvalidDataException("标定文件无效。");
    public static void SaveCalibration(CalibrationSettings settings, string path)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".new";
        var jsonBytes = new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(settings, JsonOptions));
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(jsonBytes, 0, jsonBytes.Length);
                fs.Flush(flushToDisk: true);
            }
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp)) try { File.Delete(temp); } catch { }
        }
    }
    public static void AppendCsv(RunResult result, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var header = !File.Exists(path) || new FileInfo(path).Length == 0;
        static string E(string? text) => "\"" + (text ?? "").Replace("\"", "\"\"") + "\"";
        static string N(double value) => double.IsFinite(value) ? value.ToString("G17", CultureInfo.InvariantCulture) : "";
        using var writer = new StreamWriter(path, true, new UTF8Encoding(true));
        if (header) writer.WriteLine("时间,程序,图像,整体判定,定位分数,项目ID,项目,类型,测量值,单位,公称,下限,上限,判定,说明,软件版本,SDK版本,程序摘要,公差摘要,标定方式,标定摘要,追溯ID");
        var prov = result.Provenance;
        var sdkTag = prov is null ? "" : (string.IsNullOrWhiteSpace(prov.SdkSourceCommit) ? prov.SdkApiVersion : $"{prov.SdkApiVersion}@{ProvenanceTracker.Short(prov.SdkSourceCommit, 9)}");
        foreach (var (_, wpPrefix, item) in MeasurementCatalog.EnumerateAllItems(result))
            writer.WriteLine(string.Join(",",
                E(result.Timestamp.ToString("O")), E(result.ProgramName), E(result.ImagePath), E(result.Verdict), N(result.LocationScore),
                E(item.ItemId), E(wpPrefix + item.Name), item.Kind, item.Value is double value ? N(value) : "", E(item.Unit),
                item.IsReference ? "" : N(item.Nominal), !item.IsReference && item.HasLowerLimit ? N(item.LowerLimit) : "", !item.IsReference && item.HasUpperLimit ? N(item.UpperLimit) : "",
                E(item.Verdict), E(item.Message),
                E(prov?.AppVersion ?? ""), E(sdkTag), E(ProvenanceTracker.Short(prov?.ProgramSha256, 16)),
                E(ProvenanceTracker.Short(prov?.ToleranceSha256, 16)), E(prov?.CalibrationMethod ?? ""),
                E(ProvenanceTracker.Short(prov?.CalibrationSha256, 16)), E(prov?.RunId ?? "")));
    }
}

/// <summary>
/// Manages device-level factory default calibrations (.fmcal) per optical lens mode (Wide-Field / High-Precision),
/// stored portably under &lt;DataDirectory&gt;/calibration/ so new programs, Single Run, and Auto Measure inherit mm units automatically.
/// </summary>
public static class MachineCalibrationStore
{
    public const string WideFieldSourceTag = "machine-wide";
    public const string HighPrecisionSourceTag = "machine-high";

    public static string SourceTagFor(Hardware.OpticalLensMode mode) =>
        mode == Hardware.OpticalLensMode.HighPrecision ? HighPrecisionSourceTag : WideFieldSourceTag;

    public static string ModeLabel(Hardware.OpticalLensMode mode) =>
        mode == Hardware.OpticalLensMode.HighPrecision ? "高精度" : "广视野";

    public static bool IsMachineDefault(CalibrationSettings? cal) =>
        cal is not null && cal.CalibrationSource is WideFieldSourceTag or HighPrecisionSourceTag;

    public static string GetConfiguredRawPath(LocalSettings? settings, Hardware.OpticalLensMode mode)
    {
        var cfg = settings?.DefaultCalibration;
        if (cfg is null) return "";
        return mode == Hardware.OpticalLensMode.HighPrecision
            ? (cfg.HighPrecisionCalibrationPath ?? "").Trim()
            : (cfg.WideFieldCalibrationPath ?? "").Trim();
    }

    public static string ResolveConfiguredPath(LocalSettings? settings, Hardware.OpticalLensMode mode)
    {
        if (settings is null) return "";
        var raw = GetConfiguredRawPath(settings, mode);
        if (string.IsNullOrWhiteSpace(raw)) return "";
        if (Path.IsPathRooted(raw)) return Path.GetFullPath(raw);
        var root = string.IsNullOrWhiteSpace(settings.DataDirectory) ? Path.Combine(AppContext.BaseDirectory, "data") : settings.DataDirectory;
        return Path.GetFullPath(Path.Combine(root, raw));
    }

    public static bool TryLoadDefault(
        LocalSettings? settings,
        Hardware.OpticalLensMode mode,
        out CalibrationSettings? calibration,
        out string resolvedPath,
        bool ignoreAutoApplyFlag = false)
    {
        calibration = null;
        resolvedPath = "";
        if (settings is null) return false;
        var cfg = settings.DefaultCalibration ?? new();
        if (!ignoreAutoApplyFlag && !cfg.AutoApplyOnNew) return false;

        resolvedPath = ResolveConfiguredPath(settings, mode);
        if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath)) return false;
        try
        {
            var loaded = ProgramStorage.LoadCalibration(resolvedPath);
            if (string.IsNullOrWhiteSpace(loaded.Method) || string.Equals(loaded.Method, "none", StringComparison.OrdinalIgnoreCase))
                return false;
            loaded.CalibrationSource = SourceTagFor(mode);
            calibration = loaded;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string SaveMachineDefault(
        LocalSettings settings,
        Hardware.OpticalLensMode mode,
        CalibrationSettings calibration,
        string? settingsPath = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(calibration);
        if (string.IsNullOrWhiteSpace(calibration.Method) || string.Equals(calibration.Method, "none", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("当前为未标定状态，无法设为本机默认标定。");

        var copy = JsonSerializer.Deserialize<CalibrationSettings>(
            JsonSerializer.Serialize(calibration, ProgramStorage.JsonOptions),
            ProgramStorage.JsonOptions)!;
        copy.CalibrationSource = SourceTagFor(mode);

        var fileName = mode == Hardware.OpticalLensMode.HighPrecision ? "factory-high.fmcal" : "factory-wide.fmcal";
        var relPath = Path.Combine("calibration", fileName).Replace('\\', '/');
        var dataRoot = string.IsNullOrWhiteSpace(settings.DataDirectory) ? Path.Combine(AppContext.BaseDirectory, "data") : settings.DataDirectory;
        var fullPath = Path.GetFullPath(Path.Combine(dataRoot, "calibration", fileName));

        ProgramStorage.SaveCalibration(copy, fullPath);

        settings.DefaultCalibration ??= new();
        if (mode == Hardware.OpticalLensMode.HighPrecision)
            settings.DefaultCalibration.HighPrecisionCalibrationPath = relPath;
        else
            settings.DefaultCalibration.WideFieldCalibrationPath = relPath;
        LocalSettingsStore.Save(settings, settingsPath);
        return fullPath;
    }

    public static string ImportFileAsMachineDefault(
        LocalSettings settings,
        Hardware.OpticalLensMode mode,
        string sourceFmcalPath,
        string? settingsPath = null)
    {
        if (string.IsNullOrWhiteSpace(sourceFmcalPath) || !File.Exists(sourceFmcalPath))
            throw new FileNotFoundException("标定文件不存在。", sourceFmcalPath);
        var loaded = ProgramStorage.LoadCalibration(sourceFmcalPath);
        return SaveMachineDefault(settings, mode, loaded, settingsPath);
    }

    public static void ClearMachineDefault(LocalSettings settings, Hardware.OpticalLensMode mode, string? settingsPath = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.DefaultCalibration ??= new();
        if (mode == Hardware.OpticalLensMode.HighPrecision)
            settings.DefaultCalibration.HighPrecisionCalibrationPath = "";
        else
            settings.DefaultCalibration.WideFieldCalibrationPath = "";
        LocalSettingsStore.Save(settings, settingsPath);
    }

    public static string DescribeSlot(LocalSettings? settings, Hardware.OpticalLensMode mode)
    {
        if (TryLoadDefault(settings, mode, out var cal, out _, ignoreAutoApplyFlag: true) && cal is not null)
        {
            var rms = cal.ReprojectionRmsWorld is double rw && double.IsFinite(rw)
                ? $" · RMS {rw:0.####} {cal.Unit}"
                : cal.ReprojectionRmsPx is double rp && double.IsFinite(rp)
                    ? $" · RMS {rp:0.###} px"
                    : "";
            var methodTag = cal.Method switch
            {
                "projective" => "远心单应",
                "camera" => "多姿态畸变",
                "affine" => "平面点对",
                _ => cal.Method
            };
            return $"已配置 · {cal.Unit}（{methodTag}{rms}）";
        }
        var configured = GetConfiguredRawPath(settings, mode);
        return string.IsNullOrWhiteSpace(configured) ? "未配置（默认像素 px）" : $"文件缺失：{configured}";
    }
}
