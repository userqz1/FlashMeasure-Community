using System.Text.Json;
using FlashMeasure.Core;
var root=Path.GetFullPath(args.Length>0?args[0]:".");var output=Path.Combine(root,"artifacts","validation","pitch-alignment");Directory.CreateDirectory(output);
static void Require(bool value,string message){if(!value)throw new Exception(message);}
var image=Path.Combine(root,"samples","local-fixtures","leads-profile","leads.png");
using var engine=new MeasurementEngine();
MeasurementProgram Program(string pattern)=>new(){Name="节距图样核验",ReferenceImagePath=image,Items=[new(){Id="pitch",Name=pattern,Kind=MeasurementKind.LinearPitch,PitchPattern=pattern,EdgeTransition="positive",EvaluateTolerance=false,Roi=new(){X1=70,Y1=50,X2=900,Y2=50,SearchWidth=4},ProfileSigma=1,MinimumFeatureSpacing=5}]};
var patterns=new[]{"all","positive","negative","black-width","white-width","black-center","white-center"};var runs=new List<RunResult>();
foreach(var pattern in patterns)
{
    var run=await engine.RunAsync(Program(pattern),image);runs.Add(run);var item=run.Items.Single();Require(run.Verdict=="OK"&&item.Value is >0&&item.Samples.Count>0&&item.Samples.Count==item.SampleGeometry.Count&&item.SampleGeometry.All(segment=>segment.Count==2),"图样失败："+pattern+" "+item.Message);File.WriteAllText(Path.Combine(output,pattern+".json"),JsonSerializer.Serialize(run,ProgramStorage.JsonOptions));
}
var local=Program("positive");local.Items[0].EvaluateTolerance=true;local.Items[0].EvaluateEachSample=true;local.Items[0].Nominal=10.711;local.Items[0].LowerTolerance=-.2;local.Items[0].UpperTolerance=.2;
var ng=await engine.RunAsync(local,image);var measured=ng.Items.Single();Require(ng.Verdict=="NG"&&measured.Value>=measured.LowerLimit&&measured.Value<=measured.UpperLimit&&measured.SampleResults.Any(sample=>sample.Verdict=="NG"),"均值合格时局部NG没有形成整体NG。");
var saved=Path.Combine(output,"pitch.fmprog");await engine.SaveProgramAsync(local,saved);var reopened=await engine.LoadProgramAsync(saved);Require(reopened.Items[0].PitchPattern=="positive"&&reopened.Items[0].EvaluateEachSample,"新参数未持久化。");
var legacy=Program("");legacy.Items[0].EdgeTransition="negative";Require((await engine.RunAsync(legacy,image)).Verdict=="OK","旧单极性不兼容。");legacy.Items[0].EdgeTransition="all";Require((await engine.RunAsync(legacy,image)).Verdict=="未测出","旧空Pattern不应静默改变含义。");
var blank=await engine.RunAsync(local,Path.Combine(root,"samples","local-fixtures","leads-profile","no-workpiece.png"));Require(blank.Verdict=="未测出"&&blank.Items.Single().Value==null,"空白未明确失败。");
// One explicitly selected physical band can be measured without inventing a second interval.
var pair=runs.Single(run=>run.Items[0].Name=="white-width").Items[0].SampleGeometry[0];var one=Program("white-width");one.Items[0].Roi.X1=Math.Min(pair[0].X,pair[1].X)-2;one.Items[0].Roi.X2=Math.Max(pair[0].X,pair[1].X)+2;
var single=await engine.RunAsync(one,image);Require(single.Verdict=="OK"&&single.Items[0].Samples.Count==1,"单一完整白带应得到1个宽度。");
File.WriteAllText(Path.Combine(output,"local-ng.json"),JsonSerializer.Serialize(ng,ProgramStorage.JsonOptions));File.WriteAllText(Path.Combine(output,"single-pair.json"),JsonSerializer.Serialize(single,ProgramStorage.JsonOptions));
var receipt=new{Patterns=runs.Select(run=>new{Pattern=run.Items[0].Name,run.Verdict,Mean=run.Items[0].Value,Segments=run.Items[0].Samples.Count,Minimum=run.Items[0].Samples.Min(),Maximum=run.Items[0].Samples.Max()}),MeanInsideLimits=true,LocalVerdict=ng.Verdict,NgSegments=measured.SampleResults.Count(sample=>sample.Verdict=="NG"),SingleCompletePair=true,LegacyCompatible=true,BlankVerdict=blank.Verdict,ParameterRoundtrip=true,NativeSdkModified=false};File.WriteAllText(Path.Combine(output,"receipt.json"),JsonSerializer.Serialize(receipt,ProgramStorage.JsonOptions));Console.WriteLine(JsonSerializer.Serialize(receipt,ProgramStorage.JsonOptions));
