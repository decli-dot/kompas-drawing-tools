using System;
using System.Linq;
using System.Windows.Forms;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPage
{
    private ReportsDialog? reportsWindow;
    private ReportKind[]? reportSelection;

    private bool CanPrepareReports(AssemblyComposition data)
    {
        var source=data.Complete;
        if(source.SourceNotice.Length==0 || source.IgnoringAssemblyChanges) return true;
        Message(source.CanIgnoreAssemblyChanges ? SourceChoiceReminder : source.SourceNotice,true);
        return false;
    }

    private void ShowReportsWindow(ReportKind? only=null)
    {
        var data=composition;
        if(data==null || Busy || reportsWindow!=null || closeAfter || !CanPrepareReports(data)) return;
        table.EndEdit();
        var product=data.Product;
        var previous=reportDestinations.For(product);
        var current=InReports ? null : (table.CurrentRow?.Tag as ComponentNode)?.Item;
        bool HasBends(ComponentRow row)=>positionKinds.TryGetValue(row,out var kind) &&
            kind is BlankKind.BentSheet or BlankKind.PlainPlate or BlankKind.Plate
            ? kind==BlankKind.BentSheet : row.Sheet && row.HasBends;
        var scope=new ReportScope(data,selected,current,CurrentOptions(data),Volume,HasBends);
        using var dialog=new ReportsDialog(scope,production,previous.Current(ExportFolder),recentFolders,previous.Export,
            only is ReportKind kind ? new[]{kind} : reportSelection);
        dialog.LocationPanel.DestinationChanged+=path=>RememberReportFolder(product,path,false);
        dialog.StopRequested+=StopOperation;
        dialog.Requested+=(files,previewFile)=>
        {
            if(data!=composition || Busy || closeAfter || !CanPrepareReports(data)) return;
            bool write=previewFile==null;
            if(write)
            {
                if(!only.HasValue) reportSelection=dialog.Kinds;
                if(files.Any(f=>f.Kind==ReportKind.Cards)) production.A3=dialog.Draft.A3;
                if(files.Any(f=>f.Kind==ReportKind.Blanks) && production.Sections!=dialog.Draft.Sections)
                {
                    production.Sections=dialog.Draft.Sections;
                    reportView?.ApplySections(production.Sections);
                }
            }
            var package=new ReportPackage(scope,files,dialog.Draft);
            package.Settings.Corrections=corrections.ToArray();
            PrepareReports(dialog,package,previewFile);
        };
        reportsWindow=dialog;
        try { dialog.ShowDialog(this); }
        finally { reportsWindow=null; }
    }

    private void PrepareReports(ReportsDialog dialog,ReportPackage package,ReportTarget? previewFile)
    {
        var data=package.Scope.Data;
        string target=dialog.Destination;
        bool write=previewFile==null;
        dialog.BeginJob(!write);
        Run(write ? "Подготовка отчётов…" : "Подготовка предпросмотра…",token=>
        {
            var session=preview.Worker.Connect();
            if(write) session.CheckOutputSources(data,token);
            var batch=session.InspectProduct(data,package.Choices,package.Check,true,token,text=>Post(()=>Message(text)),
                cards:package.WithCards,blankReport:package.MeasureStock,progress:InspectProgress);
            Post(()=>Message("Подготовка данных отчётов…"));
            package.Prepare(batch,token);
            token.ThrowIfCancellationRequested();
            if(write)
            {
                void CheckSources()=>session.CheckOutputSources(data,token,batch.Items);
                CheckSources();
                package.Write(target,token,CheckSources,(name,index,count)=>InspectProgress("Формирование отчётов",name,index,count));
            }
            return batch;
        },batch=>
        {
            if(!write) { Message("Предпросмотр готов.");return; }
            if(batch.Plan is { Sheets:>0 }) Remember(batch.Plan);
            if(batch.Reports!=null) AcceptReports(batch.Reports);
            AcceptReview(batch,package.Check);
            CompleteFiles(package.Output);
        },cancelled:write ? "Формирование остановлено. Готовые файлы сохранены." : "Предпросмотр отменён.",
        keepTable:!write,finished:failure=>
        {
            if(dialog.IsDisposed) return;
            if(write && failure!=null)
            {
                log.Clear();
                log.Add(status.Text);
                if(package.Output.Details.Length!=0) log.Add(package.Output.Details);
            }
            dialog.Finished(package,previewFile,failure,status.Text);
        });
    }
}
