using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPage
{
    private static DialogSubject SourceSubject(AssemblyComposition source,string note) =>
        new(source.Product.Description,note,source.StandalonePart ? Symbol.Drawing : Symbol.Assembly);

    internal static ContentDialog SourceChoiceDialog(AssemblyComposition source) =>
        new("Несохранённые изменения в моделях",
            "Если игнорировать изменения, при выгрузке возможны расхождения с открытой моделью. "+
            "Проверьте размеры и количество перед изготовлением.\r\n\r\n"+
            "Чтение с диска откроет сохранённую версию отдельно. При отмене выгрузка останется заблокированной.",
            "Игнорировать изменения","Прочитать с диска",dialogWidth:700,details:source.SourceChoiceText(),
            subject:SourceSubject(source,$"Файлов с изменениями · {source.ChangedFileCount}"));

    private static void ShowBlockedSource(IWin32Window owner,AssemblyComposition source)
    {
        string message=source.SourceNotice;
        if (source.CanIgnoreAssemblyChanges && owner is ExportDialog)
            message+="\r\nЗакройте экспорт и нажмите «Выбрать источник…» в составе.";
        ContentDialog.Warn(owner,"Выгрузка заблокирована",message,
            source.SourceDetails==source.SourceNotice ? null : source.SourceDetails,
            SourceSubject(source,source.StandalonePart ? "Деталь" : "Сборка"));
    }

    private readonly List<string> recentFolders=new();
    private ExportDialog? exportWindow;
    private int lastExportTab;
    private OperationMeter ActiveMeter => exportWindow?.Progress ?? reportsWindow?.Progress ?? activity;
    private readonly ReportDestinations reportDestinations;

    private void RememberReportFolder(ComponentRow product,string target,bool export)
    {
        try
        {
            reportDestinations.Set(product,target,export,ProductionPreferencesChanged);
        }
        catch(Exception ex)
        {
            string note="Папку отчётов не удалось запомнить. "+ex.Message;
            log.Add(note);
            Message(note,true);
        }
    }
    internal string ExportFolder { get; private set; }="";

    private void ShowDestination()
    {
        string path=ExportFolder.Length==0 ? "Выбрать папку…" : ExportFolder;
        string compact=ExportDestination.Compact(path,s=>
            TextRenderer.MeasureText(s,destinationLink.Font).Width<=destinationLink.ClientSize.Width);
        if(destinationLink.Text!=compact) destinationLink.Text=compact;
        destinationLink.AccessibleName="Изменить папку выгрузки · "+path;
        hints.SetToolTip(destinationLink,destinationLink.AccessibleName);
    }

    private void SetDestination(string target)
    {
        ExportFolder=target;
        ShowDestination();
        if(composition==null) return;
        string parent=ExportDestination.Parent(target,composition.Product);
        recentFolders.RemoveAll(p=>string.Equals(p,parent,StringComparison.OrdinalIgnoreCase));
        recentFolders.Insert(0,parent);
        if(recentFolders.Count>3) recentFolders.RemoveAt(3);
    }

    private void ChooseFolder()
    {
        if(composition==null || Busy) return;
        using var picker=new ExportFolderDialog(composition.Product,ExportFolder,recentFolders);
        if(picker.ShowDialog(this)==DialogResult.OK) SetDestination(picker.Destination);
    }

    internal TransferProduction ProductionSettings => TransferProduction.From(production);

    internal void RestoreProduction(TransferProduction settings)
    {
        var draft = production.Copy();
        settings.Apply(draft);
        ApplyProduction(draft, persist: false);
    }

    private void ApplyProduction(ProductionOptions draft, bool persist)
    {
        bool renamed=!production.Naming.SameAs(draft.Naming);
        bool layout=(production.SheetGap,production.Kerf,production.UseCutouts)!=
            (draft.SheetGap,draft.Kerf,draft.UseCutouts);
        if(!renamed && !layout && production.Levels.SequenceEqual(draft.Levels) &&
            production.SheetDxf==draft.SheetDxf && production.LayoutAutosave==draft.LayoutAutosave) return;
        // A profile import has already committed this group in the same transaction as the drawing settings.
        if(persist) ProductionPreferencesChanged?.Invoke(draft.SavePreferences);
        production=draft;
        if(renamed && composition!=null)
        {
            RefreshChecks();
            if(!InReports) ShowDetail(false);
        }
        if(layout) InvalidateReports();
    }

    private void ConfigureProduction(ExportDialog owner)
    {
        void Save(ProductionOptions draft) => ApplyProduction(draft, persist: true);
        using var dialog=new ExportSettingsDialog(owner.Scope,ExportFolder,production,Save,lastExportTab);
        if(dialog.ShowDialog(owner)==DialogResult.OK) lastExportTab=dialog.CurrentTab;
    }

    private void ShowExportWindow()
    {
        if(composition==null || Busy || exportWindow!=null) return;
        table.EndEdit();
        var scope=new ExportScope(composition,selected,OptionsFor);
        using var dialog=new ExportDialog(scope,ExportFolder,recentFolders,log,InReports || ReviewOnly);
        dialog.SettingsRequested+=()=>ConfigureProduction(dialog);
        dialog.DestinationChanged+=SetDestination;
        dialog.StopRequested+=StopOperation;
        dialog.StartRequested+=()=>
        {
            if(composition!=scope.Data || Busy || closeAfter) return;
            var source=composition.Complete;
            if(source.SourceNotice.Length>0 && !source.IgnoringAssemblyChanges)
            {
                Message(source.CanIgnoreAssemblyChanges ? SourceChoiceReminder : source.SourceNotice,true);
                ShowBlockedSource(dialog,source);
                return;
            }
            Export(!scope.Selected,dialog:dialog);
        };
        exportWindow=dialog;
        try { dialog.ShowDialog(this); }
        finally { exportWindow=null; }
    }
}
