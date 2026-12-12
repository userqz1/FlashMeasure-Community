using System.Text.Json;
using FlashMeasure.Core;
var root=Path.GetFullPath(args.Length>0?args[0]:".");
var output=Path.Combine(root,"artifacts","validation");Directory.CreateDirectory(output);
using var engine=new MeasurementEngine();
var receipts=new List<object>();
foreach(var sample in new[]{"stamped-part","local-fixtures/plate-ref"})
{
 var dir=Path.Combine(root,"samples",sample);
 var original=await engine.LoadProgramAsync(Path.Combine(dir,"demo.fmprog"));
 var save=Path.Combine(output,sample+".fmprog");await engine.SaveProgramAsync(original,save);
 var program=await engine.LoadProgramAsync(save);
 foreach(var (name,file) in new[]{("reference",program.ReferenceImagePath),("repositioned",Path.Combine(dir,sample=="stamped-part"?"scene.png":"real-repositioned.png")),("no-workpiece",Path.Combine(dir,"no-workpiece.png"))})
 {
  var result=await engine.RunAsync(program,file);
  var expected=name=="no-workpiece"?"未测出":"OK";
  if(result.Verdict!=expected || name!="no-workpiece"&&(!result.Located||result.Items.Any(i=>i.Value==null)))throw new Exception($"{sample}/{name}: expected {expected}, got {result.Verdict}: {result.Message}");
  File.WriteAllText(Path.Combine(output,$"{sample}-{name}.json"),JsonSerializer.Serialize(result,ProgramStorage.JsonOptions));
  ProgramStorage.AppendCsv(result,Path.Combine(output,"results.csv"));
  receipts.Add(new{Sample=sample,Input=name,Expected=expected,Actual=result.Verdict,result.LocationScore,result.ElapsedMilliseconds});
  Console.WriteLine($"{sample}/{name}: {result.Verdict}, score {result.LocationScore:F4}");
 }
 var first=program.Items.First(i=>i.Kind==MeasurementKind.Circle);first.Nominal+=100;first.EvaluateTolerance=true;
 var ng=await engine.RunAsync(program,program.ReferenceImagePath);if(ng.Verdict!="NG")throw new Exception("超差样例未显示NG");
 receipts.Add(new{Sample=sample,Input="out-of-tolerance",Expected="NG",Actual=ng.Verdict});
}
File.WriteAllText(Path.Combine(output,"workflow-summary.json"),JsonSerializer.Serialize(receipts,ProgramStorage.JsonOptions));
Console.WriteLine("设置程序→保存→重开→真实定位复测→结果记录：通过；空白与超差判定：通过。");
