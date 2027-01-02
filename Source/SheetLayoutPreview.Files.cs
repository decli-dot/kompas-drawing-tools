using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;

namespace KompasDrawingTools;

internal sealed partial class SheetLayoutPreview
{
    private readonly ComponentRow product;
    private readonly string directory,windowTitle;
    private readonly string? recoveryFolder;
    private bool autosaveFailed;
    private readonly Timer cleanup=new() { Interval=750 };
    private int cleanupAttempts;
    private SheetEdits? cleanupTarget;

    private void RetryCleanup()
    {
        cleanup.Stop();
        cleanupAttempts=3;
        cleanupTarget=edits;
        cleanup.Start();
    }

    private void CleanupTick(object? sender,EventArgs args)
    {
        if (--cleanupAttempts==0) cleanup.Stop();
        if (cleanupTarget!=edits || !edits.IsSaved) { cleanup.Stop();return; }
        if (!edits.RetryCleanup()) return;
        cleanup.Stop();
        if (!autosaveFailed) return;
        autosaveFailed=false;
        Describe();
    }

    internal bool Autosaved => recoveryFolder!=null && edits.HasVerifiedRecovery;
    private readonly CommandButton openProject=new("Открыть раскрой…")
        { Icon=Symbol.Folder,CompactGlyph="",AccessibleName="Открыть раскрой…" };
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
        string? warning=edits.Save(path,product,OtherVariants());
        if (warning!=null) RetryCleanup();
        autosaveFailed=false;
        UpdateEditor();
        return warning;
    }

    private IEnumerable<SheetEdits> OtherVariants()
    {
        if (previousPlan?.Edits is { } previous) yield return previous;
        foreach (var variant in corrections) yield return variant;
    }

    internal static string? ChooseSavePath(IWin32Window owner,ComponentRow product,string directory,SheetEdits edits)
    {
        string? path=edits.FileName;
        string name="Раскрой "+ExportFiles.Stem(product)+(edits.Subset ? " (выбор)" : "")+
            " · зазор "+ProductMaterial.Mm(edits.Gap)+" мм"+(edits.AutomaticCutouts ? " · в вырезах" : "");
        using var dialog=new SaveFileDialog
        {
            Title="Сохранить раскрой с историей правок",Filter=SheetLayoutFile.Filter,
            DefaultExt=SheetLayoutFile.Extension.TrimStart('.'),AddExtension=true,
            OverwritePrompt=true,RestoreDirectory=true,InitialDirectory=InitialFolder(product,directory,path),
            FileName=path==null ? name+SheetLayoutFile.Extension : Path.GetFileName(path)
        };
        return dialog.ShowDialog(owner)==DialogResult.OK ? dialog.FileName : null;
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
            if (edits.SavedSeparately)
            {
                details.ForeColor=InterfaceStyle.Accent;
                InterfaceStyle.SetLiveText(details,"Правки сохранены в новой автокопии.",true);
            }
        }
        catch (Exception ex)
        {
            autosaveFailed=true;
            details.ForeColor=InterfaceStyle.Error;
            if (edits.IsSaved) RetryCleanup();
            SessionDiagnostics.Note($"Раскрой · {(edits.IsSaved ? "сбой очистки" : "сбой автосохранения")} · 0x{ex.HResult:X8}");
            InterfaceStyle.SetLiveText(details,edits.IsSaved
                ? "Раскрой сохранён. Старая автокопия пока не удалена."
                : "Сохраните правки под другим именем (Ctrl+Shift+S).",true);
        }
        UpdateEditor();
    }

    private void SaveProject(bool choosePath)
    {
        try
        {
            if (!choosePath && !edits.CheckSavedFile())
            {
                Checkpoint();
                ContentDialog.Warn(this,"Файл раскроя изменился",
                    "Файл заменён, удалён или недоступен для проверки. Выберите имя для сохранения текущего варианта.");
            }
            string? path=choosePath || edits.FileName==null ? ChooseSavePath(this,product,directory,edits) : edits.FileName;
            if (path==null) return;
            if (SaveLayout(path) is string warning) ContentDialog.Warn(this,"Раскрой сохранён",
                    "Не удалось удалить предыдущую автокопию. Для дальнейшей работы используйте сохранённый файл.",warning);
            details.ForeColor=InterfaceStyle.Accent;
            InterfaceStyle.SetLiveText(details,"Раскрой сохранён   ·   "+path,true);
        }
        catch (Exception ex)
        {
            ContentDialog.Fail(this,"Не удалось сохранить раскрой",ex);
        }
    }
}
