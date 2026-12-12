using System.Text;
using System.Text.Json;

namespace FlashMeasure.Core;

public sealed class ModelRecognitionEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string ProgramPath { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public double? MinScoreOverride { get; set; }
}

/// <summary>Multi-template model recognition plan (.fmrec): matches multiple trained .fmprog models via FindGenericShapeModel and dispatches each workpiece to its corresponding program.</summary>
public sealed class ModelRecognitionPlan
{
    public int FormatVersion { get; set; } = 1;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "多模板自动型号识别";
    public bool MultiWorkpiece { get; set; } = true;
    public int MaxWorkpieces { get; set; } = 12;
    public double MaxOverlap { get; set; } = 0.35;
    public bool SkipOutOfBoundsWorkpieces { get; set; } = true;
    public List<ModelRecognitionEntry> Entries { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore] public string FilePath { get; set; } = "";
}

public static class RecognitionStorage
{
    public const string FileExtension = ".fmrec";
    public const int MaximumModels = 16;

    public static void Validate(ModelRecognitionPlan plan)
    {
        if (plan.FormatVersion != 1) throw new InvalidDataException("不支持此多模板识别方案版本。");
        if (plan.Entries is null || plan.Entries.Count == 0 || plan.Entries.Count > MaximumModels)
            throw new InvalidDataException($"多模板识别方案须包含 1～{MaximumModels} 个已注册定位图样的测量程序。");
        if (!plan.Entries.Any(e => e.Enabled))
            throw new InvalidDataException("请至少启用一个待识别型号程序。");
        if (plan.MaxWorkpieces < 1 || plan.MaxWorkpieces > 32)
            throw new InvalidDataException("最大工件检出数须为 1～32。");
        if (!double.IsFinite(plan.MaxOverlap) || plan.MaxOverlap < 0.0 || plan.MaxOverlap > 1.0)
            throw new InvalidDataException("最大允许重叠率须为 0.00～1.00。");
        foreach (var entry in plan.Entries.Where(e => e.Enabled))
        {
            if (string.IsNullOrWhiteSpace(entry.ProgramPath) || !File.Exists(entry.ProgramPath))
                throw new FileNotFoundException($"型号程序文件不存在：{entry.Name}", entry.ProgramPath);
            var p = ProgramStorage.Load(entry.ProgramPath);
            if (p.Items.Count == 0) throw new InvalidDataException($"型号程序没有测量项目：{p.Name}");
            if (!p.Template.Enabled || !File.Exists(p.Template.ModelPath))
                throw new InvalidDataException($"多模板识别要求每个启用程序都已注册有效定位图样：{p.Name}");
        }
    }

    public static void Save(ModelRecognitionPlan plan, string path)
    {
        Validate(plan);
        path = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var assetDir = path + ".assets";
        Directory.CreateDirectory(assetDir);
        var snapshot = JsonSerializer.Deserialize<ModelRecognitionPlan>(JsonSerializer.Serialize(plan, ProgramStorage.JsonOptions), ProgramStorage.JsonOptions)!;
        for (var i = 0; i < snapshot.Entries.Count; i++)
        {
            var entry = snapshot.Entries[i];
            if (!File.Exists(entry.ProgramPath)) continue;
            var loaded = ProgramStorage.Load(entry.ProgramPath);
            var safeId = string.Concat((entry.Id ?? $"m{i + 1}").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            var bundledPath = Path.Combine(assetDir, $"model-{i + 1:D2}-{safeId}.fmprog");
            ProgramStorage.Save(loaded, bundledPath);
            entry.ProgramPath = Path.GetRelativePath(dir, bundledPath);
            if (string.IsNullOrWhiteSpace(entry.Name)) entry.Name = loaded.Name;
        }
        var temp = path + ".new";
        File.WriteAllText(temp, JsonSerializer.Serialize(snapshot, ProgramStorage.JsonOptions), new UTF8Encoding(false));
        File.Move(temp, path, true);
        plan.FilePath = path;
        for (var i = 0; i < plan.Entries.Count; i++)
            if (!string.IsNullOrWhiteSpace(snapshot.Entries[i].ProgramPath))
                plan.Entries[i].ProgramPath = Path.GetFullPath(snapshot.Entries[i].ProgramPath, dir);
    }

    public static ModelRecognitionPlan Load(string path)
    {
        path = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(path)!;
        var plan = JsonSerializer.Deserialize<ModelRecognitionPlan>(File.ReadAllText(path), ProgramStorage.JsonOptions)
            ?? throw new InvalidDataException("无法读取多模板识别方案。");
        plan.Entries ??= [];
        foreach (var entry in plan.Entries)
            if (entry is not null && !string.IsNullOrWhiteSpace(entry.ProgramPath))
                entry.ProgramPath = Path.GetFullPath(entry.ProgramPath, dir);
        plan.FilePath = path;
        Validate(plan);
        return plan;
    }

    public static MeasurementProgram CreateDisplayProgram(ModelRecognitionPlan plan)
    {
        var first = plan.Entries.First(e => e.Enabled);
        var p = ProgramStorage.Load(first.ProgramPath);
        return new MeasurementProgram
        {
            Id = plan.Id,
            Name = plan.Name,
            FilePath = plan.FilePath,
            Template = new TemplateSettings { Enabled = true, MultiWorkpiece = plan.MultiWorkpiece, MaxWorkpieces = plan.MaxWorkpieces, SkipOutOfBoundsWorkpieces = plan.SkipOutOfBoundsWorkpieces },
            Items = p.Items
        };
    }
}
