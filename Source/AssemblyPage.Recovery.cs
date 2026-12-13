using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPage
{
    private readonly string? recoveryRoot;
    private readonly HashSet<string> offeredRecovery=new(StringComparer.OrdinalIgnoreCase);
    internal event Action<bool>? LayoutAutosaveChanged;

    private void ConfigureProduction()
    {
        bool previous=production.LayoutAutosave;
        ProductionDialog.Settings(this,production);
        if (previous==production.LayoutAutosave) return;
        try { LayoutAutosaveChanged?.Invoke(production.LayoutAutosave); }
        catch (Exception ex)
        {
            production.LayoutAutosave=previous;
            ContentDialog.Inform(this,"Настройка автосохранения не изменена",ex.Message);
        }
    }

    internal string? RecoveryFolder(ComponentRow product)
    {
        if (recoveryRoot==null) return null;
        string id=SheetLayoutFile.Id(product).TrimEnd('=').Replace('/','_').Replace('+','-');
        return Path.Combine(recoveryRoot,"Recovery",id);
    }

    private void OfferRecovery(AssemblyComposition data)
    {
        if (!production.LayoutAutosave || !IsHandleCreated || RecoveryFolder(data.Product) is not string folder ||
            !Directory.Exists(folder) || offeredRecovery.Contains(folder)) return;
        // Display runs inside Run's completion handler. Wait for it to release
        // the current operation before starting the next KOMPAS inspection.
        Post(()=>
        {
            if (composition==data && !Busy && !closeAfter && Visible && offeredRecovery.Add(folder))
                RestoreLayout(folder,true);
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
