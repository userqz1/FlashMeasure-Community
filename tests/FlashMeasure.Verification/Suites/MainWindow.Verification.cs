using System.IO;
using System.Text.Json;
using System.Windows;
using FlashMeasure.Core;
namespace FlashMeasure.App;
public partial class MainWindow
{
 internal async Task<object> VerifyManualFlowAsync(string root)
 {
    static void Require(bool pass,string message){if(!pass)throw new InvalidOperationException(message);}
    Require(!_production&&_imagePath==""&&_setupImagePath==""&&_lastRun==null&&!_setupProgramReady,"进入设定页必须先新建或打开，不能带入图片或结果。");
    New_Click(this,new RoutedEventArgs());
    Require(_setupProgramReady&&CanvasView.ImageSource==null,"新建程序不应自动选图。");
    _sampleName="local-fixtures/plate-ref";
    await LoadDemo();
    Require(_lastRun==null&&ResultsGrid.ItemsSource==null&&_inspectionImagePath=="","显式载入示例不能自动测量或产生复测输入。");
    var item=_program.Items.First(i=>i.Kind==MeasurementKind.Circle);SelectItem(item.Id);
    LowerToleranceBox.Text="-0.25";UpperToleranceBox.Text="0.75";Apply_Click(this,new RoutedEventArgs());
    Require(item.LowerTolerance==-.25&&item.UpperTolerance==.75,"上下偏差必须独立保存。");
    await RunCycle();Require(_lastRun?.Verdict=="OK","设定页主动试测失败。");
    var retainedProgram=_program;var retainedImage=CanvasView.ImageSource;var retainedResult=_lastRun;
    var corruptImage=Path.Combine(root,"损坏参考图.png");File.WriteAllText(corruptImage,"invalid image bytes");
    var corrupt=ProgramStorage.Snapshot(_program);corrupt.ReferenceImagePath=corruptImage;
    var corruptDirectory=Path.Combine(root,"invalid-sample");Directory.CreateDirectory(corruptDirectory);
    var corruptProgram=Path.Combine(corruptDirectory,"demo.fmprog");await _engine.SaveProgramAsync(corrupt,corruptProgram);
    var corruptOpenRejected=false;try{await OpenProgramForMode(corruptProgram);}catch{corruptOpenRejected=true;}
    Require(corruptOpenRejected&&ReferenceEquals(_program,retainedProgram)&&ReferenceEquals(CanvasView.ImageSource,retainedImage)&&ReferenceEquals(_lastRun,retainedResult),"损坏参考图打开失败必须保留当前程序、画面及判定。");
    var previousSampleName=_sampleName;var corruptDemoRejected=false;try{await LoadDemoFrom(corruptDirectory);}catch{corruptDemoRejected=true;}
    Require(corruptDemoRejected&&ReferenceEquals(_program,retainedProgram)&&ReferenceEquals(CanvasView.ImageSource,retainedImage)&&_sampleName==previousSampleName,"损坏示例加载失败必须保留当前程序、画面和示例来源。");
    var path=Path.Combine(root,"操作路径验证.fmprog");await SaveProgramAt(path);
    PrepareProduction();
    var blockedBeforeProgram=false;try{EnsureAcquisitionAllowed();}catch(InvalidOperationException){blockedBeforeProgram=true;}
    Require(blockedBeforeProgram,"未选程序时不能取得待测图像。");
    await OpenProgramForMode(path);
    var reopenedCircle=_program.Items.First(i=>i.Kind==MeasurementKind.Circle);
    Require(reopenedCircle.LowerTolerance==-.25&&reopenedCircle.UpperTolerance==.75,"保存重开后上下偏差发生变化。");
    Require(_productionProgramReady&&_inspectionImagePath==""&&_imagePath==""&&CanvasView.ImageSource==null&&_lastRun==null,"连续测量选择程序后不应自动使用参考图或保留旧判定。");
    var blockedBeforeImage=false;try{await Measure();}catch(InvalidOperationException ex){blockedBeforeImage=ex.Message.Contains("待测图像");}
    Require(blockedBeforeImage,"选程序后，仍须显式取得本次待测图像。");
    await LoadImage(Path.Combine(AppContext.BaseDirectory,"samples","local-fixtures","plate-ref","real-repositioned.png"));
    Require(_lastRun==null,"载入待测图像不能自动测量。");
    await RunCycle();var actual=_lastRun!;Require(actual.Verdict=="OK"&&actual.Located&&_awaitingNext,"真实重新摆放复测未成功或未进入下一步状态。");
    var blockedUntilNext=false;try{EnsureAcquisitionAllowed();}catch(InvalidOperationException){blockedUntilNext=true;}
    Require(blockedUntilNext,"确认结果前必须通过下一步才能取得新图像。");
    await App.ExportVisual(this,Path.Combine(root,"continuous-measurement.png"));
    await RunCycle();Require(_inspectionImagePath==""&&_lastRun==null&&!_awaitingNext,"下一步必须清除本次输入和判定，等待新工件。");
    await LoadImage(Path.Combine(AppContext.BaseDirectory,"samples","local-fixtures","plate-ref","no-workpiece.png"));
    await RunCycle();Require(_lastRun?.Verdict=="未测出","空白待测图应显示未测出。");
    var recordFiles=Directory.GetFiles(Path.Combine(root,"records"),"*.json",SearchOption.AllDirectories);
    Require(recordFiles.Length==2,"连续测量应记录两次显式执行，设定试测应隔离。");
    var viewer=new RecordsWindow(Path.Combine(root,"records")){Owner=this};App.PrepareHiddenVerification(viewer);viewer.Show();await viewer.InitialLoad;
    Require(viewer.RecordCount==2&&viewer.DetailCount==_program.Items.Count,"记录窗口未加载真实周期和项目明细。");
    await App.ExportVisual(viewer,Path.Combine(root,"records.png"));viewer.Close();
    return new{NewProgramBlank=true,ExplicitSampleHasNoResult=true,AsymmetricToleranceSaved=true,SetupTrial="OK",CorruptReferencePreservesCurrent=corruptOpenRejected,CorruptExamplePreservesCurrent=corruptDemoRejected,SaveAndReopen=path,SelectProgramBeforeAcquisition=blockedBeforeProgram,ReferenceNotUsedAsInspection=true,AcquisitionRequired=blockedBeforeImage,RealRepositioned=new{actual.Verdict,actual.LocationScore,actual.AngleDegrees,Items=actual.Items.Select(i=>new{i.Name,i.Value,i.Unit,i.Verdict})},AcquisitionBlockedUntilNext=blockedUntilNext,NextStepClearsInput=true,BlankInput="未测出",ProductionRecordCount=recordFiles.Length,SetupTrialRecordsSeparate=true,RecordViewerShowsTwoRuns=true};
 }
}
