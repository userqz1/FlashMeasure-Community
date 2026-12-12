using System.Text.Json;
using FlashMeasure.Core;
var root=Path.GetFullPath(args.Length>0?args[0]:".");var output=Path.Combine(root,"artifacts","validation","tangency");Directory.CreateDirectory(output);
using var engine=new MeasurementEngine();
static void Need(bool ok,string message){if(!ok)throw new Exception(message);}
static MeasurementItem Ref(string id,MeasurementKind kind,string a,string b="",string mode="default",int solution=0)=>new(){Id=id,Name=id,Kind=kind,ReferenceA=a,ReferenceB=b,ValueMode=mode,SolutionIndex=solution,LineLength=200,ConstructionRadius=20,EvaluateTolerance=false};
var p=ProgramStorage.Load(Path.Combine(root,"samples","local-fixtures","plate-ref","demo.fmprog"));
p.Name="真实圆孔板相切构造";p.Id="tangency-real-fixture";
foreach(var i in p.Items)i.EvaluateTolerance=false;
p.Items.Add(Ref("point-a",MeasurementKind.CircleCenter,"circle-a"));p.Items.Add(Ref("point-b",MeasurementKind.CircleCenter,"circle-b"));
p.Items.Add(Ref("perpendicular",MeasurementKind.PerpendicularLine,"plate-top","point-a"));
p.Items.Add(Ref("parallel",MeasurementKind.ParallelLine,"plate-top","point-a"));
var radius=JsonSerializer.Deserialize<MeasurementItem>(JsonSerializer.Serialize(p.Items.First(i=>i.Id=="circle-a"),ProgramStorage.JsonOptions),ProgramStorage.JsonOptions)!;
radius.Id="measured-radius";radius.Name="实际圆孔半径";radius.ValueMode="radius";p.Items.Add(radius);
foreach(var mode in new[]{"external","internal"})for(var index=0;index<2;index++)p.Items.Add(Ref($"{mode}-{index}",MeasurementKind.TangentLine,"circle-a","circle-b",mode,index));
for(var index=0;index<2;index++)p.Items.Add(Ref($"point-tangent-{index}",MeasurementKind.TangentLine,"circle-a","point-b","external",index));
for(var index=0;index<4;index++)p.Items.Add(Ref($"fixed-circle-{index}",MeasurementKind.TangentCircle,"plate-top","perpendicular","fixed-radius",index));
var referenced=Ref("referenced-circle",MeasurementKind.TangentCircle,"plate-top","perpendicular","reference-radius");referenced.ReferenceC="measured-radius";p.Items.Add(referenced);
var saved=Path.Combine(output,"真实相切工具.fmprog");await engine.SaveProgramAsync(p,saved);p=await engine.LoadProgramAsync(saved);
Need(p.Items.Count(i=>i.Kind==MeasurementKind.TangentLine)==6&&p.Items.Count(i=>i.Kind==MeasurementKind.TangentCircle)==5,"新工具类型保存重开丢失。");
var result=await engine.RunAsync(p,p.ReferenceImagePath);File.WriteAllText(Path.Combine(output,"reference-result.json"),JsonSerializer.Serialize(result,ProgramStorage.JsonOptions));
foreach(var i in result.Items)Console.WriteLine($"{i.ItemId} {i.Verdict} {i.Message}");
Need(result.Verdict=="OK","实际图像相切程序未整体成功。");
ItemResult R(string id)=>result.Items.Single(i=>i.ItemId==id);
static double Distance(ImagePoint a,ImagePoint b)=>Math.Sqrt(Math.Pow(a.X-b.X,2)+Math.Pow(a.Y-b.Y,2));
static double LineDistance(ImagePoint p,IReadOnlyList<ImagePoint> line){var dx=line[1].X-line[0].X;var dy=line[1].Y-line[0].Y;return Math.Abs(dx*(p.Y-line[0].Y)-dy*(p.X-line[0].X))/Math.Sqrt(dx*dx+dy*dy);}
var residuals=new List<double>();
foreach(var i in result.Items.Where(i=>i.Kind==MeasurementKind.TangentLine))
{
 Need(i.IsReference&&i.Value==null&&i.Geometry.Count==2&&i.DisplayContour.Count==33,"切线必须保留真实参考语义和显示轮廓。");
 residuals.Add(Math.Abs(LineDistance(R("circle-a").Geometry[0],i.Geometry)-R("circle-a").Radius));
 residuals.Add(i.ItemId.StartsWith("point-")?LineDistance(R("point-b").Geometry[0],i.Geometry):Math.Abs(LineDistance(R("circle-b").Geometry[0],i.Geometry)-R("circle-b").Radius));
}
foreach(var i in result.Items.Where(i=>i.Kind==MeasurementKind.TangentCircle))
{
 var expected=i.ItemId=="referenced-circle"?R("measured-radius").Value!.Value:20;
 Need(i.IsReference&&i.Value==null&&i.Geometry.Count==1&&i.DisplayContour.Count==129,"相切圆必须保留真实参考语义和世界轮廓。");
 residuals.Add(Math.Abs(LineDistance(i.Geometry[0],R("plate-top").Geometry)-expected));residuals.Add(Math.Abs(LineDistance(i.Geometry[0],R("perpendicular").Geometry)-expected));
}
Need(residuals.Max()<1e-7,"相切残差不满足数值构造精度。");
Need(Distance(R("fixed-circle-0").Geometry[0],R("fixed-circle-1").Geometry[0])>1&&Distance(R("external-0").Geometry[0],R("external-1").Geometry[0])>1,"两个分支没有产生不同解。");
var bad=ProgramStorage.Snapshot(p);bad.Name="相切失败边界";
bad.Items.Add(Ref("inside-point",MeasurementKind.TangentLine,"circle-a","point-a","external"));
bad.Items.Add(Ref("parallel-circle",MeasurementKind.TangentCircle,"plate-top","parallel","fixed-radius"));
bad.Items.Add(Ref("bad-line-index",MeasurementKind.TangentLine,"circle-a","circle-b","external",2));
bad.Items.Add(Ref("bad-circle-index",MeasurementKind.TangentCircle,"plate-top","perpendicular","fixed-radius",4));
var failed=await engine.RunAsync(bad,p.ReferenceImagePath);File.WriteAllText(Path.Combine(output,"failures-result.json"),JsonSerializer.Serialize(failed,ProgramStorage.JsonOptions));
foreach(var id in new[]{"inside-point","parallel-circle","bad-line-index","bad-circle-index"})Need(failed.Items.Single(i=>i.ItemId==id).Verdict=="未测出",id+" 应明确失败。");
Need(failed.Verdict=="未测出","失败构造不能得到整体OK。");
var affine=ProgramStorage.Snapshot(p);affine.Name="相似标定世界相切";affine.Calibration=new(){Method="affine",Unit="mm",ImageWidth=1280,ImageHeight=1024,ImagePoints=[new(0,0),new(1000,0),new(0,1000),new(1000,1000)],WorldPoints=[new(0,0),new(100,0),new(0,100),new(100,100)]};
foreach(var i in affine.Items){i.LineLength=20;i.ConstructionRadius=2;i.EvaluateTolerance=false;}
var worldResult=await engine.RunAsync(affine,p.ReferenceImagePath);File.WriteAllText(Path.Combine(output,"world-result.json"),JsonSerializer.Serialize(worldResult,ProgramStorage.JsonOptions));Need(worldResult.Verdict=="OK","世界坐标相切程序失败。");
var anisotropic=ProgramStorage.Snapshot(affine);anisotropic.Name="非圆世界映射拒绝";anisotropic.Calibration.WorldPoints=[new(0,0),new(100,0),new(0,200),new(100,200)];
var distorted=await engine.RunAsync(anisotropic,p.ReferenceImagePath);File.WriteAllText(Path.Combine(output,"non-circular-world-result.json"),JsonSerializer.Serialize(distorted,ProgramStorage.JsonOptions));
Need(distorted.Items.Where(i=>i.Kind==MeasurementKind.TangentLine).All(i=>i.Verdict=="未测出"&&i.Message.Contains("圆的几何一致性")),"非等比例严重非圆输入应拒绝圆相切构造。");
var receipt=new{RealSource=p.ReferenceImagePath,ProgramSavedAndReopened=true,ReferenceVerdict=result.Verdict,TangentLineCount=6,TangentCircleCount=5,MaximumTangencyResidualPx=residuals.Max(),DistinctSolutions=true,NoSolutionFailures=4,NoSolutionVerdict=failed.Verdict,WorldCalibrationVerdict=worldResult.Verdict,NonCircularWorldRejected=true,ConsistencyGate="radial RMS <= 1% radius; construction gate, not dimensional tolerance",NativeSdkModified=false};
File.WriteAllText(Path.Combine(output,"receipt.json"),JsonSerializer.Serialize(receipt,ProgramStorage.JsonOptions));Console.WriteLine("TANGENCY_OK");

