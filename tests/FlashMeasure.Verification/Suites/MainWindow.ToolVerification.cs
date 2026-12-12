using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using FlashMeasure.Core;
namespace FlashMeasure.App;
public partial class MainWindow
{
 internal async Task<object> VerifyToolExtensionsAsync(string root)
 {
    static void Require(bool value,string message){if(!value)throw new InvalidOperationException(message);}
    _options.AutoSaveCsv=_options.AutoSaveJson=true;
    var samples=new SampleWindow{Owner=this};App.PrepareHiddenVerification(samples);samples.Show();await App.ExportVisual(samples,Path.Combine(root,"sample-selection.png"));samples.Close();
    await LoadDemoFrom("local-fixtures/plate-tools");
    Require(_lastRun==null,"新工具示例加载不应自动测量。");
    var kinds=new[]{MeasurementKind.EdgeWidth,MeasurementKind.CenterLine,MeasurementKind.TangentLine,MeasurementKind.TangentCircle};
    var parsed=new List<string>();
    foreach(var kind in kinds)
    {
        var original=_program.Items.First(i=>i.Kind==kind);
        var dialog=new ToolLibraryWindow(_program,original,1280,1024){Owner=this};App.PrepareHiddenVerification(dialog);dialog.Show();
        var applied=dialog.ApplyDraftForVerification();
        Require(applied.Id==original.Id&&applied.Kind==kind,"工具编辑丢失类型或项目标识。");
        Require(applied.SampleCount==original.SampleCount&&applied.MinimumSamples==original.MinimumSamples&&applied.SelectionMode==original.SelectionMode&&applied.ProfileSigma==original.ProfileSigma&&applied.SolutionIndex==original.SolutionIndex&&applied.ConstructionRadius==original.ConstructionRadius&&applied.LineLength==original.LineLength,"工具编辑参数没有完整往返。");
        var index=_program.Items.FindIndex(i=>i.Id==applied.Id);_program.Items[index]=applied;parsed.Add(kind.ToString());
        await App.ExportVisual(dialog,Path.Combine(root,"editor-"+kind+".png"));dialog.Close();
    }
    // Check the radius-reference selector using the actual measured width item as C.
    var radiusReference=ProgramStorage.Snapshot(_program).Items.First(i=>i.Kind==MeasurementKind.TangentCircle);radiusReference.ValueMode="reference-radius";radiusReference.ReferenceC="profile-width";
    var radiusDialog=new ToolLibraryWindow(_program,radiusReference,1280,1024){Owner=this};App.PrepareHiddenVerification(radiusDialog);radiusDialog.Show();var referenced=radiusDialog.ApplyDraftForVerification();radiusDialog.Close();
    Require(referenced.ReferenceC=="profile-width"&&referenced.ValueMode=="reference-radius","半径测量值引用C未保存。");
    await RunCycle();Require(_lastRun?.Verdict=="OK","新工具参考图试测失败："+_lastRun?.Message);
    var path=Path.Combine(root,"宽度与相切工具.fmprog");await SaveProgramAt(path);PrepareProduction();await OpenProgramForMode(path);
    Require(_inspectionImagePath==""&&_lastRun==null,"新工具程序重开后不应带入参考图结果。");
    await LoadImage(Path.Combine(AppContext.BaseDirectory,"samples","local-fixtures","plate-ref","real-repositioned.png"));await RunCycle();
    var retest=_lastRun??throw new Exception("缺少新工具复测结果。");
    Require(retest.Verdict=="OK"&&retest.Located,"新工具定位随动复测失败："+string.Join("；",retest.Items.Where(i=>i.Verdict=="未测出").Select(i=>i.Name+":"+i.Message)));
    var width=retest.Items.Single(i=>i.Kind==MeasurementKind.EdgeWidth);var center=retest.Items.Single(i=>i.Kind==MeasurementKind.CenterLine);var tangent=retest.Items.Single(i=>i.Kind==MeasurementKind.TangentLine);var circle=retest.Items.Single(i=>i.Kind==MeasurementKind.TangentCircle);
    Require(width.Value is >80 and <130&&width.Samples.Count>=12&&center.IsReference&&center.Value==null&&center.Geometry.Count==2,"宽度或中心线未形成真实有效样本。");
    Require(tangent.IsReference&&circle.IsReference&&tangent.Value==null&&circle.Value==null&&circle.DisplayContour.Count>100,"相切参考构造不能伪装为实体尺寸。");
    await App.ExportVisual(this,Path.Combine(root,"new-tools-retest.png"));
    // Entering the next cycle and explicitly taking an empty image must fail afresh.
    await RunCycle();await LoadImage(Path.Combine(AppContext.BaseDirectory,"samples","local-fixtures","plate-ref","no-workpiece.png"));await RunCycle();Require(_lastRun?.Verdict=="未测出","空白复测不得沿用新工具上次结果。");
    SetMode(false);await LoadDemoFrom("local-fixtures/leads-profile");
    var pitchItem=_program.Items.Single();var pitchDialog=new ToolLibraryWindow(_program,pitchItem,988,1018){Owner=this};App.PrepareHiddenVerification(pitchDialog);pitchDialog.Show();var pitchDraft=pitchDialog.ApplyDraftForVerification();await App.ExportVisual(pitchDialog,Path.Combine(root,"editor-LinearPitch.png"));pitchDialog.Close();
    Require(pitchDraft.EdgeTransition=="positive"&&pitchDraft.MinimumFeatureSpacing==5,"节距单极性或最小间距未往返。");_program.Items[0]=pitchDraft;
    await RunCycle();var pitch=_lastRun?.Items.Single()??throw new Exception("缺少节距结果。");Require(pitch.Verdict=="OK"&&pitch.Value is >5 and <20&&pitch.Samples.Count>=20,"真实引脚平均节距失败。");
    await App.ExportVisual(this,Path.Combine(root,"pitch-result.png"));
    var invalid=ProgramStorage.Snapshot(_program).Items[0];invalid.EdgeTransition="all";
    var invalidDialog=new ToolLibraryWindow(_program,invalid,988,1018){Owner=this};var invalidPitchRejected=false;try{invalidDialog.ApplyDraftForVerification();}catch(FormatException){invalidPitchRejected=true;}
    invalidDialog.Close();Require(invalidPitchRejected,"参数窗必须拒绝将混合极性当作节距。");
    // Draw-path controls use the same event handler as a user drawing a profile line.
    await LoadDemoFrom("local-fixtures/plate-tools");var priorCount=_program.Items.Count;
    Tool_Click(new Button{Tag="width"},new RoutedEventArgs());RegionDrawn("line",278,565,278,630);
    Require(_program.Items.Count==priorCount+1&&_program.Items[^1].Kind==MeasurementKind.EdgeWidth,"图上绘制宽度采样路径没有建立正确工具。");
    _dirty=false;
    return new{EditorKinds=parsed.Append("LinearPitch").ToArray(),ParameterRoundtrip=true,RadiusReferenceCPreserved=true,ReferenceVerdict="OK",RepositionedVerdict=retest.Verdict,Width=width.Value,ValidCalipers=width.Samples.Count,CenterLineIsReference=true,TangentContoursPreserved=true,BlankVerdict="未测出",Pitch=pitch.Value,PitchIntervals=pitch.Samples.Count,MixedPolarityRejected=invalidPitchRejected,DrawnWidthPathCreatesCorrectTool=true,NativeSdkModified=false};
 }
}
