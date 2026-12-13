using System;
using System.IO;
using System.Windows.Forms;

namespace KompasDrawingTools;

internal sealed partial class SheetLayoutPreview
{
    private readonly ComponentRow product;
    private readonly string directory,windowTitle;
    private readonly string? recoveryFolder;
    private bool autosaveFailed;
    internal bool Autosaved => recoveryFolder!=null && edits.AutosavedAt.HasValue &&
        edits.RecoveryPath!=null && File.Exists(edits.RecoveryPath);
    private readonly CommandButton openProject=new("Открыть раскрой…")
        { CompactGlyph="\uE8E5",AccessibleName="Открыть раскрой" };
    private readonly CommandButton saveProject=new("Сохранить раскрой…")
        { CompactGlyph="\uE74E",AccessibleName="Сохранить раскрой" };
    internal string? RequestedFile { get; private set; }

    private static string InitialFolder(ComponentRow product,string folder,string? path)
    {
        if (path!=null && Directory.Exists(Path.GetDirectoryName(path))) return Path.GetDirectoryName(path)!;
        if (Directory.Exists(folder)) return folder;
        if (File.Exists(product.FileName)) return Path.GetDirectoryName(product.FileName)!;
        return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    internal static string? ChooseFile(IWin32Window owner,ComponentRow product,string folder,string? path)
    {
        using var dialog=new OpenFileDialog
        {
            Title="Открыть раскрой для текущей сборки",Filter=SheetLayoutFile.Filter,
            CheckFileExists=true,RestoreDirectory=true,InitialDirectory=InitialFolder(product,folder,path)
        };
        return dialog.ShowDialog(owner)==DialogResult.OK ? dialog.FileName : null;
    }

    private void RequestFile()
    {
        if (ChooseFile(this,product,directory,edits.FileName) is not string path) return;
        RequestedFile=path;
        DialogResult=DialogResult.Retry;
    }

    private void RememberView()
    {
        edits.ActiveSheet=Transferring ? sourceSheet : sheets.SelectedIndex;
        edits.ActiveParts=Transferring ? sourceParts : Selection;
        edits.AngleStep=degrees.Value;
        edits.Manual=manual.Checked;
    }

    internal string? SaveLayout(string path)
    {
        if (Transferring || viewer.Moving) throw new UserInputException("Сначала завершите перенос детали.");
        RememberView();
        string? warning=edits.Save(path,product);
        autosaveFailed=false;
        UpdateEditor();
        return warning;
    }

    // Only committed changes reach this method. Write synchronously so the
    // last accepted move survives even if the process stops before idle.
    private void Checkpoint()
    {
        RememberView();
        try
        {
            edits.Autosave(recoveryFolder,product);
            autosaveFailed=false;
        }
        catch (Exception ex)
        {
            autosaveFailed=true;
            details.ForeColor=InterfaceStyle.Error;
            InterfaceStyle.SetLiveText(details,"Не удалось обновить автокопию. Сохраните раскрой вручную. "+ex.Message,true);
        }
        UpdateEditor();
    }

    private void SaveProject(bool choosePath)
    {
        try
        {
            string? path=edits.FileName;
            if (choosePath || path==null)
            {
                using var dialog=new SaveFileDialog
                {
                    Title="Сохранить раскрой с историей правок",Filter=SheetLayoutFile.Filter,
                    DefaultExt=SheetLayoutFile.Extension.TrimStart('.'),AddExtension=true,
                    OverwritePrompt=true,RestoreDirectory=true,InitialDirectory=InitialFolder(product,directory,path),
                    FileName=path==null ? "Раскрой "+ExportFiles.Stem(product)+(edits.Subset ? " (выбор)" : "")+
                        SheetLayoutFile.Extension : Path.GetFileName(path)
                };
                if (dialog.ShowDialog(this)!=DialogResult.OK) return;
                path=dialog.FileName;
            }
            if (SaveLayout(path) is string warning) ContentDialog.Inform(this,"Раскрой сохранён",warning);
            details.ForeColor=InterfaceStyle.Accent;
            InterfaceStyle.SetLiveText(details,"Раскрой сохранён   ·   "+path,true);
        }
        catch (Exception ex)
        {
            ContentDialog.Inform(this,"Не удалось сохранить раскрой",ex.Message);
        }
    }
}
