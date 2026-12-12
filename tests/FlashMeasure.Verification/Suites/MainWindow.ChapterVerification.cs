using System.IO;
using FlashMeasure.Core;
namespace FlashMeasure.App;
public partial class MainWindow
{
 internal async Task<object> VerifyChaptersAsync(string root)
 {
    static void Require(bool pass,string message){if(!pass)throw new InvalidOperationException(message);}
    var saved=Path.Combine(root,"操作路径验证.fmprog");var original=ProgramStorage.Load(saved);
    var circleOnly=ProgramStorage.Snapshot(original);circleOnly.Name="圆孔子程序";circleOnly.Datum.Enabled=false;circleOnly.Items=circleOnly.Items.Where(i=>i.Kind==MeasurementKind.Circle).ToList();
    var child=Path.Combine(root,"圆孔子程序.fmprog");await _engine.SaveProgramAsync(circleOnly,child);
    var plan=new IntegrationPlan{Name="整合操作验证",Entries=[new IntegrationEntry{Name="完整测量",ProgramPath=saved},new IntegrationEntry{Name="圆孔测量",ProgramPath=child},new IntegrationEntry{Name="不执行",ProgramPath=child,Enabled=false}]};
    var integrationPath=Path.Combine(root,"顺序整合.fmint");IntegrationStorage.Save(plan,integrationPath);
    PrepareProduction();await OpenProgramForMode(integrationPath);
    Require(_integrationPlan!=null&&_inspectionImagePath==""&&CanvasView.ImageSource==null,"整合方案选择后不得自动采图。");
    await LoadImage(Path.Combine(AppContext.BaseDirectory,"samples","local-fixtures","plate-ref","real-repositioned.png"));await RunCycle();
    Require(_lastRun?.Verdict=="OK"&&_lastIntegrationRun?.Steps.Count==2&&_lastRun.Items.Count==8,"整合方案未按顺序执行两个启用程序。");
    var execution=_lastIntegrationRun??throw new Exception("整合缺少逐步结果。");
    Require(execution.Steps[0].ProgramPath.Contains("program-01")&&execution.Steps[1].ProgramPath.Contains("program-02"),"整合执行顺序错误。");
    await App.ExportVisual(this,Path.Combine(root,"integration-result.png"));
    var stats=new StatisticsWindow(Path.Combine(root,"records")){Owner=this};App.PrepareHiddenVerification(stats);stats.Show();await stats.InitialLoad;
    var series=await stats.ExtractForVerificationAsync(original.Name,original.Items.First(i=>i.Kind==MeasurementKind.Circle).Id);
    Require(series.Total==2&&series.Valid==1&&series.Failed==1&&series.Mean is double,"统计没有使用本次真实生产记录或失败被算作有效值。");
    await App.ExportVisual(stats,Path.Combine(root,"statistics.png"));stats.Close();
    var single=new MainWindow(false,true,root,single:true){Owner=this};single.Show();var singleReceipt=await single.VerifySingleAsync(root);single.Close();
    var automatic=new AutomaticMeasurementWindow(){Owner=this};App.PrepareHiddenVerification(automatic);automatic.Show();
    Require(!automatic.HasMeasuredResult,"自动测量入口不应自行选图或产生结果。");
    var automaticResult=await automatic.RunForVerificationAsync(Path.Combine(AppContext.BaseDirectory,"samples","local-fixtures","plate-ref","reference.png"));
    var circles=automaticResult.Measurement.Items.Count(i=>i.Kind==MeasurementKind.Circle&&i.Value!=null&&i.Verdict=="OK");
    Require(circles>0&&string.IsNullOrEmpty(automaticResult.GeneratedProgram.FilePath),"圆孔自动测量应无需预存程序并实际测得圆孔。");
    await App.ExportVisual(automatic,Path.Combine(root,"automatic-circles.png"));
    var automaticFailure=await automatic.RunForVerificationAsync(Path.Combine(AppContext.BaseDirectory,"samples","local-fixtures","plate-ref","no-workpiece.png"));
    Require(automaticFailure.Measurement.Verdict=="未测出","自动圆孔测量空白图应未测出。");automatic.Close();
    var optionsPath=Path.Combine(root,"isolated-options.json");LocalSettingsStore.Save(new LocalSettings{DataDirectory=root},optionsPath);
    var optionsWindow=new OptionsWindow(optionsPath){Owner=this};App.PrepareHiddenVerification(optionsWindow);optionsWindow.Show();await App.ExportVisual(optionsWindow,Path.Combine(root,"options.png"));optionsWindow.Close();
    var protectionWindow=new AccessProtectionWindow(optionsPath){Owner=this};App.PrepareHiddenVerification(protectionWindow);protectionWindow.Show();await App.ExportVisual(protectionWindow,Path.Combine(root,"access-protection.png"));protectionWindow.Close();
    var recordsBefore=Directory.GetFiles(Path.Combine(root,"records"),"*",SearchOption.AllDirectories).Length;
    _options.AutoSaveCsv=false;_options.AutoSaveJson=false;NextCycle();
    await LoadImage(Path.Combine(AppContext.BaseDirectory,"samples","local-fixtures","plate-ref","real-repositioned.png"));await RunCycle();
    Require(_lastRun?.Verdict=="OK"&&Directory.GetFiles(Path.Combine(root,"records"),"*",SearchOption.AllDirectories).Length==recordsBefore,"关闭自动CSV/JSON输出仍应测量，但不得新增结果记录。");
    return new{Options=new{DefaultProtectionDisabled=!LocalSettingsStore.Load(optionsPath).AccessProtection.Enabled,NoAutomaticOutputWhenDisabled=true,IsolatedOptionsPath=optionsPath},Automatic=new{DefaultEmpty=true,NoSavedProgramRequired=true,MeasuredCircles=circles,BlankVerdict=automaticFailure.Measurement.Verdict},Integration=new{EnabledPrograms=2,Items=8,Verdict="OK",OrderedExecution=true,RecordsWithStepDetails=true},Statistics=new{series.Total,series.Valid,series.Failed,series.Mean,HistogramTotal=series.Histogram.Sum(b=>b.Count)},Single=singleReceipt};
 }
 async Task<object> VerifySingleAsync(string root)
 {
    if(!_singleMode||!_setupProgramReady||_program.Items.Count!=0||_imagePath!="")throw new Exception("单品入口不应预加载程序或图片。");
    await LoadImage(Path.Combine(AppContext.BaseDirectory,"samples","local-fixtures","plate-ref","reference.png"));
    _program.Name="单品圆孔操作验证";_program.ReferenceImagePath=_setupImagePath;
    _program.Items.Add(new MeasurementItem{Name="当次圆孔",Kind=MeasurementKind.Circle,Roi=new(){CenterX=523,CenterY=596,Radius=54,SearchWidth=12},Nominal=107,LowerTolerance=-1,UpperTolerance=1});
    RefreshProgram();await RunCycle();if(_lastRun?.Verdict!="OK"||_program.FilePath!="")throw new Exception("单品模式应无需打开或保存程序即可当次设项测量。");
    var report=Path.Combine(root,"单品报告.html");SingleMeasurementReport.WriteHtml(_lastRun,report);
    var reportWindow=new ReportWindow(_lastRun){Owner=this};App.PrepareHiddenVerification(reportWindow);reportWindow.Show();await App.ExportVisual(reportWindow,Path.Combine(root,"single-report.png"));reportWindow.Close();
    return new{NoSavedProgramRequired=true,Verdict=_lastRun.Verdict,Value=_lastRun.Items[0].Value,Report=report,SeparateRecordDirectory=Directory.Exists(Path.Combine(root,"single-results"))};
 }
}
