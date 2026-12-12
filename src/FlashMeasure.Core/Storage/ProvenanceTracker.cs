using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FlashMeasure.Core;

/// <summary>
/// Builds cryptographic provenance metadata (software version, SDK version/commit/digest,
/// canonical program/tolerance/calibration SHA-256 fingerprints, and content-addressed read-only snapshots)
/// so every historical measurement result can be audited, explained, and recomputed later.
/// </summary>
public static class ProvenanceTracker
{
    private sealed record RuntimeStamp(string AppVersion, string SdkApiVersion, string SdkSourceCommit, string SdkCombinationDigest);

    private static readonly JsonSerializerOptions CanonicalJson = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = null
    };

    private static readonly object CacheLock = new();
    private static RuntimeStamp? _runtimeCache;

    public static (string AppVersion, string SdkApiVersion, string SdkSourceCommit, string SdkCombinationDigest) GetRuntimeIdentity()
    {
        lock (CacheLock)
        {
            _runtimeCache ??= ResolveRuntimeStamp();
            return (_runtimeCache.AppVersion, _runtimeCache.SdkApiVersion, _runtimeCache.SdkSourceCommit, _runtimeCache.SdkCombinationDigest);
        }
    }

    public static RunProvenance BuildForProgram(MeasurementProgram program, string imagePath = "")
    {
        ArgumentNullException.ThrowIfNull(program);
        var rt = GetRuntimeIdentity();
        var cal = program.Calibration ?? new CalibrationSettings();
        return new RunProvenance
        {
            RunId = Guid.NewGuid().ToString("N")[..16],
            AppVersion = rt.AppVersion,
            SdkApiVersion = rt.SdkApiVersion,
            SdkSourceCommit = rt.SdkSourceCommit,
            SdkCombinationDigest = rt.SdkCombinationDigest,
            ProgramId = program.Id ?? "",
            ProgramFilePath = program.FilePath ?? "",
            ProgramSha256 = ComputeProgramSha256(program),
            ToleranceSha256 = ComputeToleranceSha256(program),
            CalibrationMethod = string.IsNullOrWhiteSpace(cal.Method) ? "none" : cal.Method,
            CalibrationUnit = string.Equals(cal.Method, "none", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(cal.Unit) ? "px" : cal.Unit,
            CalibrationSource = cal.CalibrationSource ?? "",
            CalibrationSha256 = ComputeCalibrationSha256(cal),
            CalibrationRmsPx = cal.ReprojectionRmsPx,
            ImageSha256 = ComputeFileSha256Safe(imagePath)
        };
    }

    public static RunProvenance BuildForIntegration(IntegrationPlan plan, IReadOnlyList<IntegrationStepResult> steps)
    {
        var rt = GetRuntimeIdentity();
        var progCombo = string.Join("|", steps.Select(s => $"{s.Sequence}:{s.EntryId}:{s.Result.Provenance?.ProgramSha256 ?? ""}"));
        var tolCombo = string.Join("|", steps.Select(s => $"{s.Sequence}:{s.EntryId}:{s.Result.Provenance?.ToleranceSha256 ?? ""}"));
        var calCombo = string.Join("|", steps.Select(s => $"{s.Sequence}:{s.EntryId}:{s.Result.Provenance?.CalibrationSha256 ?? ""}"));
        var firstProv = steps.Select(s => s.Result.Provenance).FirstOrDefault(p => p is not null);
        return new RunProvenance
        {
            RunId = Guid.NewGuid().ToString("N")[..16],
            AppVersion = rt.AppVersion,
            SdkApiVersion = rt.SdkApiVersion,
            SdkSourceCommit = rt.SdkSourceCommit,
            SdkCombinationDigest = rt.SdkCombinationDigest,
            ProgramId = plan.Id ?? "",
            ProgramFilePath = plan.FilePath ?? "",
            ProgramSha256 = Sha256Hex(progCombo),
            ToleranceSha256 = Sha256Hex(tolCombo),
            CalibrationMethod = firstProv?.CalibrationMethod ?? "none",
            CalibrationUnit = firstProv?.CalibrationUnit ?? "px",
            CalibrationSource = firstProv?.CalibrationSource ?? "",
            CalibrationSha256 = Sha256Hex(calCombo),
            CalibrationRmsPx = firstProv?.CalibrationRmsPx,
            ImageSha256 = steps.LastOrDefault()?.Result.Provenance?.ImageSha256 ?? ""
        };
    }

    public static string ComputeProgramSha256(MeasurementProgram program)
    {
        var clone = ProgramStorage.Snapshot(program);
        // Strip volatile local file paths so identical program logic yields the exact same fingerprint across machines
        clone.FilePath = "";
        clone.ReferenceImagePath = Path.GetFileName(clone.ReferenceImagePath ?? "");
        if (clone.Template is not null)
            clone.Template.ModelPath = Path.GetFileName(clone.Template.ModelPath ?? "");
        if (clone.CadOverlay is not null)
            clone.CadOverlay.DxfPath = Path.GetFileName(clone.CadOverlay.DxfPath ?? "");
        var json = JsonSerializer.Serialize(clone, CanonicalJson);
        return Sha256Hex(json);
    }

    public static string ComputeToleranceSha256(MeasurementProgram program)
    {
        var tolSpec = (program.Items ?? []).Select(i => new
        {
            i.Id,
            Kind = i.Kind.ToString(),
            i.Nominal,
            i.LowerTolerance,
            i.UpperTolerance,
            i.WarningLowerTolerance,
            i.WarningUpperTolerance,
            i.EvaluateTolerance,
            i.EvaluateLowerTolerance,
            i.EvaluateUpperTolerance,
            i.EvaluateEachSample,
            i.EvaluateCount,
            i.ExpectedPitchCount,
            i.LimitToExpectedCount,
            i.DetectMissingTooth,
            i.MissingToothRatio,
            i.MaterialCondition,
            i.MaterialFeatureType,
            i.SizeReferenceId,
            i.TargetX,
            i.TargetY,
            i.ValueOffset,
            i.ValueMode,
            i.PitchMeasureType,
            i.Formula,
            i.FormulaUnit,
            i.EnableBurrCheck,
            i.BurrThresholdPx,
            i.BurrMinCount,
            i.MicAccuracy
        }).ToList();
        return Sha256Hex(JsonSerializer.Serialize(tolSpec, CanonicalJson));
    }

    public static string ComputeCalibrationSha256(CalibrationSettings? cal)
    {
        cal ??= new CalibrationSettings();
        var spec = new
        {
            cal.Method,
            cal.LensType,
            cal.Unit,
            cal.CameraModel,
            cal.ImageWidth,
            cal.ImageHeight,
            cal.CameraParameters,
            cal.WorldInCameraPose,
            cal.ProjectiveMatrix,
            cal.PlaneZ,
            cal.ImagePoints,
            cal.WorldPoints,
            cal.BoardPattern,
            cal.BoardColumns,
            cal.BoardRows,
            cal.BoardSpacingMm
        };
        return Sha256Hex(JsonSerializer.Serialize(spec, CanonicalJson));
    }

    /// <summary>
    /// Archives content-addressed, read-only program and calibration snapshots under &lt;dataDir&gt;/snapshots/
    /// and binds their relative paths into <paramref name="provenance"/> for future recomputation and auditability.
    /// </summary>
    public static void ArchiveSnapshot(string dataDir, MeasurementProgram program, RunProvenance? provenance)
    {
        if (string.IsNullOrWhiteSpace(dataDir) || provenance is null) return;
        if (string.IsNullOrWhiteSpace(provenance.ProgramSha256))
            provenance.ProgramSha256 = ComputeProgramSha256(program);
        if (string.IsNullOrWhiteSpace(provenance.CalibrationSha256))
            provenance.CalibrationSha256 = ComputeCalibrationSha256(program.Calibration);

        var progKey = provenance.ProgramSha256.Length >= 16 ? provenance.ProgramSha256[..16] : provenance.ProgramSha256;
        var progSnapDir = Path.Combine(dataDir, "snapshots", "programs");
        Directory.CreateDirectory(progSnapDir);
        var progSnapFile = Path.Combine(progSnapDir, progKey + ".fmprog.snapshot.json");
        WriteReadOnlyIfAbsent(progSnapFile, () => JsonSerializer.Serialize(ProgramStorage.Snapshot(program), ProgramStorage.JsonOptions));
        provenance.SnapshotArchivePath = Path.GetRelativePath(dataDir, progSnapFile).Replace('\\', '/');

        if (program.Calibration is { } cal && !string.Equals(cal.Method, "none", StringComparison.OrdinalIgnoreCase))
        {
            var calKey = provenance.CalibrationSha256.Length >= 16 ? provenance.CalibrationSha256[..16] : provenance.CalibrationSha256;
            var calSnapDir = Path.Combine(dataDir, "snapshots", "calibrations");
            Directory.CreateDirectory(calSnapDir);
            var calSnapFile = Path.Combine(calSnapDir, calKey + ".fmcal.snapshot.json");
            WriteReadOnlyIfAbsent(calSnapFile, () => JsonSerializer.Serialize(cal, ProgramStorage.JsonOptions));
            provenance.CalibrationSnapshotPath = Path.GetRelativePath(dataDir, calSnapFile).Replace('\\', '/');
        }
    }

    public static MeasurementProgram? TryLoadArchivedProgram(string dataDir, RunProvenance? provenance)
    {
        if (string.IsNullOrWhiteSpace(dataDir) || provenance is null || string.IsNullOrWhiteSpace(provenance.SnapshotArchivePath))
            return null;
        var root = Path.GetFullPath(dataDir);
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, provenance.SnapshotArchivePath));
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        if (!File.Exists(full)) return null;
        return JsonSerializer.Deserialize<MeasurementProgram>(File.ReadAllText(full, Encoding.UTF8), ProgramStorage.JsonOptions);
    }

    public static List<string> ExplainDifferences(RunProvenance? baseline, RunProvenance? candidate)
    {
        var diffs = new List<string>();
        if (baseline is null || candidate is null)
        {
            diffs.Add("缺少完整追溯元数据，无法自动比对差异。");
            return diffs;
        }
        if (!string.Equals(baseline.AppVersion, candidate.AppVersion, StringComparison.Ordinal))
            diffs.Add($"软件版本变更：{baseline.AppVersion} → {candidate.AppVersion}");
        if (!string.Equals(baseline.SdkApiVersion, candidate.SdkApiVersion, StringComparison.Ordinal) ||
            !string.Equals(baseline.SdkSourceCommit, candidate.SdkSourceCommit, StringComparison.Ordinal))
            diffs.Add($"SDK 版本变更：{baseline.SdkApiVersion} ({Short(baseline.SdkSourceCommit, 9)}) → {candidate.SdkApiVersion} ({Short(candidate.SdkSourceCommit, 9)})");
        if (!string.Equals(baseline.CalibrationSha256, candidate.CalibrationSha256, StringComparison.OrdinalIgnoreCase))
            diffs.Add($"光学标定变更：{baseline.CalibrationMethod}/{Short(baseline.CalibrationSha256, 12)} → {candidate.CalibrationMethod}/{Short(candidate.CalibrationSha256, 12)}");
        if (!string.Equals(baseline.ToleranceSha256, candidate.ToleranceSha256, StringComparison.OrdinalIgnoreCase))
            diffs.Add($"公差/判定规则变更：{Short(baseline.ToleranceSha256, 12)} → {Short(candidate.ToleranceSha256, 12)}");
        if (!string.Equals(baseline.ProgramSha256, candidate.ProgramSha256, StringComparison.OrdinalIgnoreCase))
            diffs.Add($"测量程序配置变更：{Short(baseline.ProgramSha256, 12)} → {Short(candidate.ProgramSha256, 12)}");
        return diffs;
    }

    public static string FormatShortSummary(RunProvenance? p)
    {
        if (p is null) return "";
        var sdkTag = string.IsNullOrWhiteSpace(p.SdkSourceCommit)
            ? p.SdkApiVersion
            : $"{p.SdkApiVersion} ({Short(p.SdkSourceCommit, 9)})";
        return $"App v{p.AppVersion} · SDK {sdkTag} · 程序 {Short(p.ProgramSha256, 10)} · 公差 {Short(p.ToleranceSha256, 10)} · 标定 {p.CalibrationMethod}/{Short(p.CalibrationSha256, 10)}";
    }

    public static string Short(string? s, int len = 12) =>
        string.IsNullOrWhiteSpace(s) ? "—" : (s.Length <= len ? s : s[..len]);

    private static void WriteReadOnlyIfAbsent(string path, Func<string> contentFactory)
    {
        if (File.Exists(path)) return;
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var bytes = Encoding.UTF8.GetBytes(contentFactory());
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, FileOptions.WriteThrough))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            if (!File.Exists(path))
            {
                File.Move(tmp, path, overwrite: false);
                try { File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly); } catch { }
            }
        }
        catch (IOException) when (File.Exists(path))
        {
            // Another concurrent writer already archived this exact content-addressed SHA-256 snapshot
        }
        finally
        {
            if (File.Exists(tmp)) try { File.Delete(tmp); } catch { }
        }
    }

    private static string ComputeFileSha256Safe(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith("<", StringComparison.Ordinal)) return "";
        try
        {
            if (!File.Exists(path)) return "";
            var fi = new FileInfo(path);
            if (fi.Length <= 0 || fi.Length > 64L * 1024 * 1024) return "";
            using var fs = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
        }
        catch { return ""; }
    }

    private static string Sha256Hex(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static RuntimeStamp ResolveRuntimeStamp()
    {
        var asm = Assembly.GetEntryAssembly() ?? typeof(ProvenanceTracker).Assembly;
        var infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var appVer = !string.IsNullOrWhiteSpace(infoVer)
            ? infoVer.Trim()
            : (asm.GetName().Version?.ToString(3) ?? "1.0.0");

        string sdkVer = "";
        string sdkCommit = "";
        string sdkDigest = "";

        var lockPath = FindSdkLockPath();
        if (!string.IsNullOrWhiteSpace(lockPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(lockPath, Encoding.UTF8));
                var root = doc.RootElement;
                if (root.TryGetProperty("combinationDigest", out var cd))
                    sdkDigest = cd.GetString() ?? "";
                if (root.TryGetProperty("identity", out var id) && id.ValueKind == JsonValueKind.Object)
                {
                    if (id.TryGetProperty("operatorApiVersion", out var av)) sdkVer = av.GetString() ?? "";
                    if (id.TryGetProperty("sourceCommit", out var sc)) sdkCommit = sc.GetString() ?? "";
                }
                else
                {
                    if (root.TryGetProperty("operatorApiVersion", out var av)) sdkVer = av.GetString() ?? "";
                    if (root.TryGetProperty("sourceCommit", out var sc)) sdkCommit = sc.GetString() ?? "";
                }
            }
            catch { }
        }

        if (string.IsNullOrWhiteSpace(sdkVer))
        {
            try { sdkVer = QiVisionSession.GetVersion(); }
            catch { sdkVer = "unknown"; }
        }

        return new RuntimeStamp(appVer, sdkVer, sdkCommit, sdkDigest);
    }

    private static string? FindSdkLockPath()
    {
        var direct = Path.Combine(AppContext.BaseDirectory, "sdk.lock.json");
        if (File.Exists(direct)) return direct;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 7 && dir is not null; depth++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, ".sdk", "qivision", "sdk.lock.json");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}
