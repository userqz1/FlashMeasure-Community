using System.IO;
using System.Text.Json;
using System.Windows;
using FlashMeasure.Core;
namespace FlashMeasure.App;
public partial class MainWindow
{
    internal async Task<object> VerifyAlignmentAsync(string root)
    {
        static void Require(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        static MeasurementItem Copy(MeasurementItem item)=>JsonSerializer.Deserialize<MeasurementItem>(JsonSerializer.Serialize(item,ProgramStorage.JsonOptions),ProgramStorage.JsonOptions)!;
        int RecordFiles()=>Directory.Exists(_dataDir)?Directory.GetFiles(_dataDir,"*.json",SearchOption.AllDirectories).Length:0;
        await LoadDemoFrom("local-fixtures/leads-pitch");Require(_lastRun==null,"新样例载入不能自动测量。");
        var original=Copy(_program.Items.Single());var before=JsonSerializer.Serialize(_program,ProgramStorage.JsonOptions);var filesBefore=RecordFiles();
        var editor=CreateToolEditor(original);App.PrepareHiddenVerification(editor);editor.Show();
        editor.SetRegionForVerification("line",70,50,900,50);Require(editor.ApplyDraftForVerification().Roi.X1==70,"图上选区未回填到参数。");
        await editor.PreviewForVerificationAsync();
        var preview=editor.LastPreviewRun?.Items.Single(i=>i.ItemId==original.Id)??throw new Exception("缺少实际预览结果。");
        var meanInside=preview.Value>=preview.LowerLimit&&preview.Value<=preview.UpperLimit;
        Require(preview.Verdict=="NG"&&meanInside&&preview.SampleResults.Any(sample=>sample.Verdict=="NG"),"预览必须暴露均值合格时的局部超差。");
        Require(before==JsonSerializer.Serialize(_program,ProgramStorage.JsonOptions)&&_lastRun==null&&RecordFiles()==filesBefore,"应用预览不应修改正式程序、主结果或记录。");
        await App.ExportVisual(editor,Path.Combine(root,"tool-apply-preview.png"));
        var patterns=new[]{"all","positive","negative","black-width","white-width","black-center","white-center"};
        foreach(var pattern in patterns){var draft=Copy(original);draft.PitchPattern=pattern;editor.SetDraftForVerification(draft);Require(editor.ApplyDraftForVerification().PitchPattern==pattern,"节距图样未从实际参数窗正确保存："+pattern);}
        var blank=Copy(original);blank.Roi.X1=400;blank.Roi.X2=700;blank.Roi.Y1=blank.Roi.Y2=400;
        editor.SetDraftForVerification(blank);await editor.PreviewForVerificationAsync();
        Require(editor.LastPreviewRun?.Items.Single(i=>i.ItemId==original.Id).Verdict=="未测出","失败预览不能沿用旧成功结果。");
        await App.ExportVisual(editor,Path.Combine(root,"tool-preview-failure.png"));editor.Close();
        Require(before==JsonSerializer.Serialize(_program,ProgramStorage.JsonOptions)&&RecordFiles()==filesBefore,"取消预览不得提交草稿。");

        var added=Copy(original);added.Id=Guid.NewGuid().ToString("N");added.Name="下一步提交的节距";
        var next=CreateToolEditor(null);App.PrepareHiddenVerification(next);next.Show();next.SetDraftForVerification(added);next.CommitNextForVerification();
        Require(_program.Items.Count==2&&_program.Items.Any(i=>i.Id==added.Id)&&next.Item.Id!=added.Id&&next.Item.Kind==added.Kind,"下一步未提交当前项目或未保持同工具的新草稿。");
        await App.ExportVisual(next,Path.Combine(root,"tool-next-new-draft.png"));next.Close();Require(_program.Items.Count==2,"取消应只保留已通过下一步提交的项目。");
        var confirmed=Copy(original);confirmed.Id=Guid.NewGuid().ToString("N");confirmed.Name="确定提交的黑宽度";confirmed.PitchPattern="black-width";confirmed.EvaluateTolerance=false;confirmed.EvaluateEachSample=false;
        var confirm=CreateToolEditor(null);App.PrepareHiddenVerification(confirm);confirm.Show();confirm.SetDraftForVerification(confirmed);CommitToolDraft(confirm.ApplyDraftForVerification());confirm.Close();
        var saved=Path.Combine(root,"节距图样与逐段公差.fmprog");await SaveProgramAt(saved);PrepareProduction();await OpenProgramForMode(saved);
        Require(_lastRun==null&&_inspectionImagePath=="","重开不能把参考图变成待测输入。");
        Require(_program.Items.Single(i=>i.Id==original.Id).PitchPattern=="positive"&&_program.Items.Single(i=>i.Id==original.Id).EvaluateEachSample,"程序保存重开丢失图样/逐段判定。");
        await LoadImage(Path.Combine(AppContext.BaseDirectory,"samples","local-fixtures","leads-profile","leads.png"));await RunCycle();
        var actual=_lastRun??throw new Exception("缺少生产复测结果。");var local=actual.Items.Single(i=>i.ItemId==original.Id);
        Require(actual.Verdict=="NG"&&local.Value>=local.LowerLimit&&local.Value<=local.UpperLimit&&local.SampleResults.Count==local.Samples.Count&&local.SampleResults.Any(sample=>sample.Verdict=="NG"),"保存重开后的逐段判定未保持。");
        await App.ExportVisual(this,Path.Combine(root,"pitch-local-ng.png"));
        var details=new MeasurementDetailsWindow(local,CanvasView.ImageSource){Owner=this};App.PrepareHiddenVerification(details);details.Show();details.SelectSegmentForVerification(local.SampleResults.First(sample=>sample.Verdict=="NG").Index);var csv=Path.Combine(root,"逐段明细.csv");details.ExportCsv(csv);Require(File.ReadAllLines(csv).Length==local.Samples.Count+1,"逐段CSV行数错误。");await App.ExportVisual(details,Path.Combine(root,"pitch-segment-details.png"));details.Close();
        var records=new RecordsWindow(Path.Combine(_dataDir,"records")){Owner=this};App.PrepareHiddenVerification(records);records.Show();await records.InitialLoad;
        var persisted=records.CreateStoredDetailsForVerification(_program.Name,original.Id);App.PrepareHiddenVerification(persisted);persisted.Show();await App.ExportVisual(persisted,Path.Combine(root,"stored-segment-details.png"));persisted.Close();records.Close();
        var persistedJson=Directory.GetFiles(Path.Combine(_dataDir,"records"),"*.json",SearchOption.AllDirectories).Select(path=>JsonSerializer.Deserialize<RunResult>(File.ReadAllText(path),ProgramStorage.JsonOptions)).First(run=>run?.ProgramName==actual.ProgramName&&run.Items.Any(i=>i.ItemId==original.Id&&i.Samples.Count>0));
        Require(persistedJson!.Items.Single(i=>i.ItemId==original.Id).SampleResults.Count==local.SampleResults.Count,"记录没有保留逐段实际结果。");
        await RunCycle();await LoadImage(Path.Combine(AppContext.BaseDirectory,"samples","local-fixtures","leads-profile","no-workpiece.png"));await RunCycle();Require(_lastRun?.Verdict=="未测出","空白图必须显示本次失败。");
        _dirty=false;
        return new{ManualPages="4-58~4-62 / 6-15",ExplicitSampleHasNoResult=true,PreviewDoesNotCommitOrWriteRecords=true,RegionDrawingUpdatesDraft=true,PreviewMean=preview.Value,PreviewVerdict=preview.Verdict,MeanWithinLimits=meanInside,PatternsRoundtrip=patterns,FailurePreviewClearsSuccess=true,CancelDoesNotCommit=true,NextCommitsAndKeepsSameKind=true,ConfirmedItemSaved=true,ProgramReopenRequiresImage=true,FixedImageRetestVerdict=actual.Verdict,SegmentCount=local.Samples.Count,NgSegments=local.SampleResults.Count(sample=>sample.Verdict=="NG"),SegmentMinimum=local.Samples.Min(),SegmentMaximum=local.Samples.Max(),DetailsAndStoredRecordOpened=true,SegmentSelectionAndCsvExport=true,BlankVerdict="未测出",NativeSdkModified=false};
    }
}
