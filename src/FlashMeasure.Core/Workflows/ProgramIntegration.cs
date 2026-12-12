using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlashMeasure.Core;

public sealed class IntegrationEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string ProgramPath { get; set; } = "";
    public bool Enabled { get; set; } = true;
}
public sealed class IntegrationFormula
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "跨程序运算";
    public string Formula { get; set; } = "";
    public double Nominal { get; set; }
    public double LowerTolerance { get; set; } = -1;
    public double UpperTolerance { get; set; } = 1;
    public string Unit { get; set; } = "auto";
    public bool EvaluateTolerance { get; set; } = true;
}
public sealed class IntegrationPlan
{
    public int FormatVersion { get; set; } = 1;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "新建整合设定";
    // This first file-source mode deliberately holds the photographed workpiece fixed.
    public string Mode { get; set; } = "same-image-sequence";
    /// <summary>Composite verdict rule across enabled steps: "AND" (default, all OK) or "OR" (any step OK).</summary>
    public string LogicMode { get; set; } = "AND";
    public List<IntegrationEntry> Entries { get; set; } = [];
    public List<IntegrationFormula> CrossFormulas { get; set; } = [];
    [JsonIgnore] public string FilePath { get; set; } = "";
}
public sealed class IntegrationStepResult
{
    public int Sequence { get; set; }
    public string EntryId { get; set; } = "";
    public string ProgramName { get; set; } = "";
    public string ProgramPath { get; set; } = "";
    public RunResult Result { get; set; } = new();
}
public sealed class IntegrationRunResult
{
    public RunResult Summary { get; set; } = new();
    public List<IntegrationStepResult> Steps { get; set; } = [];
    public string InputSha256 { get; set; } = "";
}
public static class IntegrationStorage
{
    public const int MaximumPrograms = 9;
    public const string FileExtension = ".fmint";
    public static string ItemId(IntegrationEntry entry,string id) => entry.Id + "/" + id;
    public static string ItemName(IntegrationEntry entry,string programName,string name) => (string.IsNullOrWhiteSpace(entry.Name)?programName:entry.Name) + " / " + name;
    public static void Validate(IntegrationPlan plan)
    {
        if(plan.FormatVersion!=1)throw new InvalidDataException("不支持此整合方案版本。");
        if(plan.Mode is not ("same-image-sequence" or "step-by-step-images"))throw new InvalidDataException("不支持的整合模式（仅支持 same-image-sequence 或 step-by-step-images）。");
        if(plan.Entries is null||plan.Entries.Count==0||plan.Entries.Count>MaximumPrograms)throw new InvalidDataException("整合方案须包含 1～9 个已保存的测量程序。");
        if(!plan.Entries.Any(e=>e.Enabled))throw new InvalidDataException("请至少启用一个测量程序。");
        if(plan.Entries.Any(e=>e is null||string.IsNullOrWhiteSpace(e.Id)||string.IsNullOrWhiteSpace(e.ProgramPath))||plan.Entries.Select(e=>e.Id).Distinct(StringComparer.Ordinal).Count()!=plan.Entries.Count)throw new InvalidDataException("整合方案条目为空、缺少标识或标识重复。");
        for(var i=0;i<plan.Entries.Count;i++)
        {
            var entry=plan.Entries[i];
            if(!entry.Enabled)continue;
            if(!File.Exists(entry.ProgramPath))throw new FileNotFoundException($"第 {i+1} 项测量程序不存在：{entry.Name}",entry.ProgramPath);
            var p=ProgramStorage.Load(entry.ProgramPath);
            if(p.Items is null||p.Items.Count==0)throw new InvalidDataException($"第 {i+1} 项程序没有测量项目：{entry.Name}");
            if(p.Template.Enabled&&!File.Exists(p.Template.ModelPath))throw new FileNotFoundException($"第 {i+1} 项程序的定位模型不存在。",p.Template.ModelPath);
        }
        if (plan.CrossFormulas is not null)
        {
            for (var i = 0; i < plan.CrossFormulas.Count; i++)
            {
                var cf = plan.CrossFormulas[i];
                if (cf is null || string.IsNullOrWhiteSpace(cf.Formula))
                    throw new InvalidDataException($"第 {i + 1} 项跨程序公式为空。");
                if (cf.EvaluateTolerance && cf.LowerTolerance > cf.UpperTolerance)
                    throw new InvalidDataException($"跨程序公式「{cf.Name}」的下偏差不得大于上偏差。");
                try
                {
                    FormulaEvaluator.ValidateSyntax(cf.Formula);
                }
                catch (Exception ex)
                {
                    throw new InvalidDataException($"跨程序公式「{cf.Name}」语法错误：{ex.Message}", ex);
                }
            }
        }
    }
    public static IntegrationPlan Load(string path)
    {
        path=Path.GetFullPath(path);
        var plan=JsonSerializer.Deserialize<IntegrationPlan>(File.ReadAllText(path),ProgramStorage.JsonOptions)??throw new InvalidDataException("无法读取整合方案。");
        var folder=Path.GetDirectoryName(path)!;
        if(plan.Entries is null)throw new InvalidDataException("整合方案缺少程序列表。");
        foreach(var entry in plan.Entries)
        {
            if(entry is null||string.IsNullOrWhiteSpace(entry.ProgramPath))throw new InvalidDataException("整合方案包含空程序路径。");
            entry.ProgramPath=Path.GetFullPath(entry.ProgramPath,folder);
        }
        plan.FilePath=path;Validate(plan);return plan;
    }
    public static void Save(IntegrationPlan plan,string path)
    {
        Validate(plan);path=Path.GetFullPath(path);
        var folder=Path.GetDirectoryName(path)!;Directory.CreateDirectory(folder);
        var revisionFolder=Path.Combine(path+".assets",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(revisionFolder);
        var snapshot=JsonSerializer.Deserialize<IntegrationPlan>(JsonSerializer.Serialize(plan,ProgramStorage.JsonOptions),ProgramStorage.JsonOptions)!;
        for(var i=0;i<snapshot.Entries.Count;i++)
        {
            var entry=snapshot.Entries[i];
            if(!File.Exists(plan.Entries[i].ProgramPath))continue;
            var p=ProgramStorage.Load(plan.Entries[i].ProgramPath);
            var destination=Path.Combine(revisionFolder,$"program-{i+1:00}.fmprog");ProgramStorage.Save(p,destination);
            entry.ProgramPath=Path.GetRelativePath(folder,destination);
            if(string.IsNullOrWhiteSpace(entry.Name))entry.Name=p.Name;
        }
        var temp=path+"."+Guid.NewGuid().ToString("N")+".new";
        File.WriteAllText(temp,JsonSerializer.Serialize(snapshot,ProgramStorage.JsonOptions),new UTF8Encoding(false));File.Move(temp,path,true);
        var restored=Load(path);plan.FilePath=path;plan.Name=restored.Name;plan.Entries=restored.Entries;plan.LogicMode=restored.LogicMode;plan.CrossFormulas=restored.CrossFormulas;
        try
        {
            var assetsRoot = path + ".assets";
            if (Directory.Exists(assetsRoot))
            {
                foreach (var dir in Directory.EnumerateDirectories(assetsRoot))
                {
                    if (!string.Equals(Path.GetFullPath(dir), Path.GetFullPath(revisionFolder), StringComparison.OrdinalIgnoreCase))
                    {
                        try { Directory.Delete(dir, recursive: true); } catch { }
                    }
                }
            }
        }
        catch { }
    }
    public static MeasurementProgram CreateDisplayProgram(IntegrationPlan plan)
    {
        Validate(plan);
        var display=new MeasurementProgram {Id=plan.Id,Name=plan.Name,FilePath=plan.FilePath};
        foreach(var entry in plan.Entries.Where(e=>e.Enabled))
        {
            var source=ProgramStorage.Load(entry.ProgramPath);var copy=ProgramStorage.Snapshot(source);
            foreach(var item in copy.Items)
            {
                item.Id=ItemId(entry,item.Id);item.Name=ItemName(entry,source.Name,item.Name);
                if(item.ReferenceA.Length>0)item.ReferenceA=ItemId(entry,item.ReferenceA);
                if(item.ReferenceB.Length>0)item.ReferenceB=ItemId(entry,item.ReferenceB);
                if(item.ReferenceC.Length>0)item.ReferenceC=ItemId(entry,item.ReferenceC);
                display.Items.Add(item);
            }
        }
        foreach(var cf in plan.CrossFormulas ?? [])
        {
            display.Items.Add(new MeasurementItem
            {
                Id = "cross/" + cf.Id,
                Name = cf.Name,
                Kind = MeasurementKind.Calculation,
                Formula = cf.Formula,
                FormulaUnit = cf.Unit,
                Nominal = cf.Nominal,
                LowerTolerance = cf.LowerTolerance,
                UpperTolerance = cf.UpperTolerance,
                EvaluateTolerance = cf.EvaluateTolerance
            });
        }
        return display;
    }
}
public static class IntegrationExecutor
{
    /// <summary>Executes one single face/step of a step-by-step multi-face integration plan against its own image.</summary>
    public static async Task<IntegrationStepResult> RunSingleStepAsync(MeasurementEngine engine, IntegrationEntry entry, int sequence, string imagePath)
    {
        if (!File.Exists(imagePath)) throw new FileNotFoundException("请先选择当前面待测图像。", imagePath);
        RunResult step;
        MeasurementProgram? program = null;
        try
        {
            program = await engine.LoadProgramAsync(entry.ProgramPath);
            step = await engine.RunAsync(program, imagePath);
            step.ImagePath = Path.GetFullPath(imagePath);
        }
        catch (Exception error)
        {
            step = new RunResult { ProgramName = program?.Name ?? entry.Name, ImagePath = Path.GetFullPath(imagePath), Verdict = "未测出", Message = error.Message };
            if (program is not null)
                foreach (var item in program.Items)
                    step.Items.Add(new ItemResult { ItemId = item.Id, Name = item.Name, Kind = item.Kind, Nominal = item.Nominal, LowerLimit = item.Nominal + item.LowerTolerance, UpperLimit = item.Nominal + item.UpperTolerance, Message = error.Message, Verdict = "未测出" });
        }
        return new IntegrationStepResult { Sequence = sequence, EntryId = entry.Id, ProgramName = step.ProgramName, ProgramPath = entry.ProgramPath, Result = step };
    }

    /// <summary>Runs a multi-face integration plan where each enabled step receives its own image (instrument layout spec).</summary>
    public static async Task<IntegrationRunResult> RunMultiFaceAsync(MeasurementEngine engine, IntegrationPlan plan, IReadOnlyList<string> imagePaths)
    {
        IntegrationStorage.Validate(plan);
        var enabled = plan.Entries.Where(e => e.Enabled).ToList();
        if (imagePaths.Count != enabled.Count)
            throw new ArgumentException($"逐面整合启用了 {enabled.Count} 个步骤，但提供了 {imagePaths.Count} 张图像。");
        var timer = Stopwatch.StartNew();
        var steps = new List<IntegrationStepResult>(enabled.Count);
        for (var i = 0; i < enabled.Count; i++)
            steps.Add(await RunSingleStepAsync(engine, enabled[i], i + 1, imagePaths[i]));
        return ConsolidateSteps(plan, steps, timer.Elapsed.TotalMilliseconds);
    }

    /// <summary>Consolidates completed multi-face or same-image steps, evaluates cross-program formulas and AND/OR logic.</summary>
    public static IntegrationRunResult ConsolidateSteps(IntegrationPlan plan, IReadOnlyList<IntegrationStepResult> steps, double elapsedMs = 0, string inputSha256 = "")
    {
        var enabled = plan.Entries.Where(e => e.Enabled).ToList();
        var result = new IntegrationRunResult { InputSha256 = inputSha256 };
        result.Steps.AddRange(steps);
        var summary = result.Summary;
        summary.ProgramName = plan.Name;
        summary.ImagePath = steps.LastOrDefault()?.Result.ImagePath ?? "";
        summary.Timestamp = DateTimeOffset.Now;
        summary.Provenance = ProvenanceTracker.BuildForIntegration(plan, steps);

        foreach (var stepResult in result.Steps)
        {
            var entry = enabled.FirstOrDefault(e => e.Id == stepResult.EntryId) ?? new IntegrationEntry { Id = stepResult.EntryId, Name = stepResult.ProgramName };
            foreach (var item in stepResult.Result.Items)
            {
                var copy = JsonSerializer.Deserialize<ItemResult>(JsonSerializer.Serialize(item, ProgramStorage.JsonOptions), ProgramStorage.JsonOptions)!;
                copy.ItemId = IntegrationStorage.ItemId(entry, item.ItemId);
                copy.Name = IntegrationStorage.ItemName(entry, stepResult.ProgramName, item.Name);
                copy.SourceImagePath = stepResult.Result.ImagePath;
                summary.Items.Add(copy);
            }
        }

        var units = result.Steps.Select(s => s.Result.Unit).Where(u => !string.IsNullOrWhiteSpace(u)).Distinct(StringComparer.Ordinal).ToList();
        summary.Unit = units.Count == 1 ? units[0] : units.Count == 0 ? "px" : "多单位";

        // Evaluate cross-program formulas referencing "程序名 / 项目名" or "程序名.项目名" (longest entry prefix first to support names containing '.')
        var entryPrefixes = result.Steps
            .Select(s =>
            {
                var e = enabled.FirstOrDefault(x => x.Id == s.EntryId);
                return string.IsNullOrWhiteSpace(e?.Name) ? s.ProgramName : e.Name;
            })
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(n => n.Length)
            .ToList();
        var crossResults = new List<ItemResult>();
        foreach (var cf in plan.CrossFormulas ?? [])
        {
            var r = new ItemResult
            {
                ItemId = "cross/" + cf.Id, Name = cf.Name, Kind = MeasurementKind.Calculation,
                Nominal = cf.Nominal, LowerLimit = cf.Nominal + cf.LowerTolerance, UpperLimit = cf.Nominal + cf.UpperTolerance,
                HasLowerLimit = cf.EvaluateTolerance, HasUpperLimit = cf.EvaluateTolerance,
                Unit = string.IsNullOrEmpty(cf.Unit) || cf.Unit == "auto" ? summary.Unit : cf.Unit == "none" ? "" : cf.Unit,
                Visible = true, EvaluationMethod = "跨程序整合公式求值"
            };
            try
            {
                ItemResult ResolveCrossTarget(string name)
                {
                    var normalized = name;
                    var matchedPrefix = entryPrefixes.FirstOrDefault(p => name.StartsWith(p + ".", StringComparison.Ordinal));
                    if (matchedPrefix is not null)
                    {
                        normalized = matchedPrefix + " / " + name[(matchedPrefix.Length + 1)..];
                    }
                    else
                    {
                        var dot = name.IndexOf('.');
                        if (dot > 0) normalized = name[..dot] + " / " + name[(dot + 1)..];
                    }
                    var target = summary.Items.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.Ordinal) || string.Equals(x.Name, normalized, StringComparison.Ordinal))
                              ?? summary.Items.FirstOrDefault(x => x.Name.EndsWith(" / " + name, StringComparison.Ordinal));
                    if (target is null) throw new InvalidOperationException($"跨程序公式引用的项目「{name}」不存在。");
                    if (target.Verdict == "未测出" || target.Value is not double d || !double.IsFinite(d))
                        throw new InvalidOperationException($"跨程序公式引用的项目「{name}」未测出。");
                    return target;
                }

                // F-P1-29: Enforce physical unit compatibility across cross-program formula terms (rejects mm+px, mm+°, etc.)
                var inferredUnit = FormulaEvaluator.ValidateUnitCompatibility(cf.Formula, name => ResolveCrossTarget(name).Unit);
                var val = FormulaEvaluator.Evaluate(cf.Formula, name => ResolveCrossTarget(name).Value!.Value);
                if ((string.IsNullOrEmpty(cf.Unit) || cf.Unit == "auto") && !string.IsNullOrWhiteSpace(inferredUnit))
                    r.Unit = inferredUnit;
                r.Value = val;
                r.Verdict = !cf.EvaluateTolerance || (val >= r.LowerLimit && val <= r.UpperLimit) ? "OK" : "NG";
                r.Message = $"跨程序公式：{cf.Formula}";
            }
            catch (Exception ex) { r.Value = null; r.Verdict = "未测出"; r.Message = ex.Message; }
            crossResults.Add(r);
            summary.Items.Add(r);
        }

        var isOr = string.Equals(plan.LogicMode, "OR", StringComparison.OrdinalIgnoreCase);
        var crossFail = crossResults.Any(c => c.Verdict == "未测出");
        var crossNg = crossResults.Any(c => c.Verdict == "NG");
        if (isOr)
        {
            var anyStepOk = result.Steps.Any(s => s.Result.Verdict == "OK");
            var allStepFail = result.Steps.All(s => s.Result.Verdict is not ("OK" or "NG"));
            summary.Verdict = (crossFail || allStepFail) ? "未测出" : (anyStepOk && !crossNg) ? "OK" : "NG";
        }
        else
        {
            summary.Verdict = (crossFail || result.Steps.Any(s => s.Result.Verdict is not ("OK" or "NG") || s.Result.Items.Count == 0 || s.Result.Items.Where(i => i.Visible).Any(i => i.Verdict is not ("OK" or "NG" or "参考"))))
                ? "未测出" : (crossNg || result.Steps.Any(s => s.Result.Verdict == "NG")) ? "NG" : "OK";
        }
        summary.HasWarning = summary.Verdict == "OK" && result.Steps.Any(s => s.Result.HasWarning);
        summary.Located = result.Steps.Count > 0 && result.Steps.All(s => s.Result.Located);
        summary.LocationScore = summary.Located ? result.Steps.Min(s => s.Result.LocationScore) : 0;
        var lastStep = result.Steps.LastOrDefault()?.Result;
        if (lastStep is not null) { summary.ImageWidth = lastStep.ImageWidth; summary.ImageHeight = lastStep.ImageHeight; summary.LocationX = lastStep.LocationX; summary.LocationY = lastStep.LocationY; summary.AngleDegrees = lastStep.AngleDegrees; }
        summary.ElapsedMilliseconds = elapsedMs > 0 ? elapsedMs : result.Steps.Sum(s => s.Result.ElapsedMilliseconds);
        var modeNote = plan.Mode == "step-by-step-images" ? "逐面换图整合" : "同图串行整合";
        var logicNote = isOr ? "（OR 逻辑：任一步合格即OK）" : "";
        var crossNote = crossResults.Count > 0 ? $" · 跨程序公式 {crossResults.Count} 项" : "";
        summary.Message = $"{modeNote} {result.Steps.Count} 个程序已完成{logicNote}{crossNote}：" + string.Join("；", result.Steps.Select(s => $"{s.Sequence}. {s.ProgramName} {s.Result.Verdict}"));
        return result;
    }

    public static async Task<IntegrationRunResult> RunAsync(MeasurementEngine engine,IntegrationPlan plan,string imagePath)
    {
        IntegrationStorage.Validate(plan);
        if(!File.Exists(imagePath))throw new FileNotFoundException("请先明确选择本次待测图像。",imagePath);
        var timer=Stopwatch.StartNew();
        var enabled=plan.Entries.Where(e=>e.Enabled).ToList();
        var frozenFolder=Path.Combine(Path.GetTempPath(),"FlashMeasure","integration-frames");Directory.CreateDirectory(frozenFolder);
        var frozenImage=Path.Combine(frozenFolder,Guid.NewGuid().ToString("N")+Path.GetExtension(imagePath));
        File.Copy(imagePath,frozenImage);
        string inputSha;
        using(var input=File.OpenRead(frozenImage))inputSha=Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
        try
        {
            var steps = new List<IntegrationStepResult>(enabled.Count);
            for(var i=0;i<enabled.Count;i++)
            {
                var step = await RunSingleStepAsync(engine, enabled[i], i + 1, frozenImage);
                step.Result.ImagePath = Path.GetFullPath(imagePath);
                steps.Add(step);
            }
            return ConsolidateSteps(plan, steps, timer.Elapsed.TotalMilliseconds, inputSha);
        }
        finally{try{File.Delete(frozenImage);}catch(IOException){}}
    }
}
