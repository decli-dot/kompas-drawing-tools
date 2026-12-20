using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPage
{
    private readonly string? recoveryRoot;
    private readonly HashSet<string> offeredRecovery=new(StringComparer.OrdinalIgnoreCase);
    internal event Action<Action<Preferences>>? ProductionPreferencesChanged;

    internal bool ConfirmLayoutChanges(string action)
    {
        if (composition==null) return true;
        var product=composition.Product;
        IWin32Window owner=FindForm() ?? (IWin32Window)this;
        var variants=corrections.ToArray();
        for (int i=0;i<variants.Length;i++)
        {
            var edits=variants[i];
            if (!edits.Unsaved) continue;
            string scope=edits.Subset ? "выбранные позиции" : "вся сборка";
            string recovery=edits.AutosavedAt.HasValue && File.Exists(edits.RecoveryPath)
                ? "Автокопия останется доступна для восстановления."
                : "Без сохранения последние правки будут потеряны.";
            using var prompt=new ContentDialog("Сохранить изменения раскроя?",
                $"{product.Description}\r\n{scope} · зазор {ProductMaterial.Mm(edits.Gap)} мм"+
                (edits.AutomaticCutouts ? " · в вырезах" : "")+
                $"\r\n\r\n{action} закроет этот вариант. {recovery}","Сохранить…","Не сохранять");
            var result=prompt.ShowDialog(owner);
            if (result==DialogResult.No) continue;
            if (result!=DialogResult.OK) return false;
            try
            {
                string? path=SheetLayoutPreview.ChooseSavePath(owner,product,folder.Text,edits);
                if (path==null) return false;
                if (variants.Any(other=>other!=edits && other.UsesPath(path)))
                {
                    ContentDialog.Inform(owner,"Выберите другое имя",
                        "Этот файл связан с другим вариантом. Все правки оставлены в памяти.");
                    return false;
                }
                if (edits.Save(path,product) is string warning)
                    ContentDialog.Inform(owner,"Раскрой сохранён",warning);
            }
            catch (Exception ex)
            {
                ContentDialog.Inform(owner,"Не удалось сохранить раскрой",ex.Message);
                return false;
            }
        }
        return true;
    }

    private void ConfigureProduction()
    {
        bool previous=production.LayoutAutosave;
        var layout=(production.SheetGap,production.Kerf,production.UseCutouts);
        var naming=production.Naming;
        ProductionDialog.Settings(this,production);
        bool renamed = naming.Pattern != production.Naming.Pattern || naming.Limit != production.Naming.Limit;
        if (renamed || previous != production.LayoutAutosave)
        {
            try
            {
                ProductionPreferencesChanged?.Invoke(p =>
                {
                    if (previous != production.LayoutAutosave) p.LayoutAutosave = production.LayoutAutosave;
                    if (!renamed) return;
                    p.ExportNamePattern = production.Naming.Pattern.Length == 0 ? null : production.Naming.Pattern;
                    p.ExportNameLimit = production.Naming.Limit;
                });
            }
            catch (Exception ex)
            {
                production.LayoutAutosave = previous;
                production.Naming = naming;
                ContentDialog.Inform(this,"Не удалось сохранить параметры имён или автосохранения",ex.Message);
            }
        }
        if (naming!=production.Naming)
        {
            RefreshChecks();
            if (!InReports) ShowDetail(false);
        }
        if (layout!=(production.SheetGap,production.Kerf,production.UseCutouts)) InvalidateReports();
    }

    internal string? RecoveryFolder(ComponentRow product)
    {
        if (recoveryRoot==null) return null;
        string id=SheetLayoutFile.Id(product).TrimEnd('=').Replace('/','_').Replace('+','-');
        return Path.Combine(recoveryRoot,"Recovery",id);
    }

    private void OfferSetup(AssemblyComposition data, bool offerSource = true)
    {
        if (!IsHandleCreated) return;
        // Wait for the read to release its operation. Resolve the source before
        // prompting about layouts or sheet sizes for a possibly different tree.
        Post(()=>
        {
            if (composition!=data || Busy || closeAfter || !Visible) return;
            if (offerSource && data.Complete is { CanIgnoreAssemblyChanges: true, IgnoringAssemblyChanges: false } source)
            {
                ChooseAssemblySource(source);
                if (composition!=data || Busy || closeAfter || !Visible) return;
            }
            if (production.LayoutAutosave && RecoveryFolder(data.Product) is string folder &&
                Directory.Exists(folder) && offeredRecovery.Add(folder))
                RestoreLayout(folder,true);
            if (composition!=data || Busy || closeAfter || !Visible) return;
            // A standalone document may be opened just for review. Leave
            // stock size selection in the cutting menu for that workflow.
            if (data.StandalonePart) return;
            var missing=SheetFormat.Missing(data.Rows,production.Formats);
            if (missing.Length==0) return;
            using var dialog=ProductionDialog.Formats(missing,production,prompt:true);
            if (dialog.ShowDialog(this)==DialogResult.OK)
                Message("Габариты листов заданы для текущего изделия.");
        });
    }

    private void RestoreLayout(string folder,bool automatic)
    {
        if (composition==null || Busy || closeAfter) return;
        try
        {
            var files=new DirectoryInfo(folder).GetFiles("*"+SheetLayoutFile.Extension)
                .Where(f=>Guid.TryParseExact(Path.GetFileNameWithoutExtension(f.Name),"N",out _))
                .OrderByDescending(f=>f.LastWriteTimeUtc).ToArray();
            if (files.Length==0)
            {
                if (!automatic) Message("Для этой сборки нет автокопий раскроя.");
                return;
            }
            if (ProductionDialog.Recovery(this,composition.Product.Description,files) is string path)
                OpenLayout(path,recovery:true);
        }
        catch (Exception ex) { Message("Не удалось прочитать автокопии. "+ex.Message,true); }
    }
}
