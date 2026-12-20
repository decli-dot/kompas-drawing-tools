using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace KompasDrawingTools;

internal sealed partial class AssemblyComposition
{
    internal bool FromDisk { get; private set; }

    internal string SavedVersionNotice()
    {
        if (StandalonePart)
            return "Сохранённая деталь «" + Path.GetFileName(Product.FileName) +
                "» откроется в отдельном экземпляре КОМПАСа только для чтения. " +
                "Несохранённые изменения останутся в исходном окне. Проверьте исполнение перед выгрузкой.";
        var files=Complete.Rows.Where(r=>r.SourceChanged).Select(r=>Path.GetFileName(r.FileName))
            .Where(n=>n.Length!=0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return "Сборка «"+Path.GetFileName(Product.FileName)+"» и её компоненты будут заново прочитаны с диска "+
            "в отдельном экземпляре КОМПАСа. Несохранённые правки в результат не попадут."+
            (files.Length==0 ? "" : "\r\n\r\nПри чтении отмечены изменения\r\n"+string.Join("\r\n",files.Take(12))+
                (files.Length>12 ? "\r\nИ ещё "+(files.Length-12) : ""))+
            "\r\n\r\nПосле загрузки проверьте исполнение, состав и количество. Выбор позиций и замен потребуется повторить. "+
            "Выгрузка начнётся только по вашей команде.";
    }

    internal void ConfirmDiskRead()
    {
        if (!ReadOnlyAtInspection || SourceNotice.Length!=0)
            throw new AssemblySourceException("Не удалось получить неизменённую модель с диска. "+SourceDetails);
        if (Rows.Any(r=>r.MissingLink || r.PartiallyLoaded || r.FileTime==default &&
            r.Kind is ComponentKind.Product or ComponentKind.Assembly or ComponentKind.Part))
            throw new AssemblySourceException("Не все модели сохранённой сборки доступны или полностью загружены. Проверьте связи.");
        FromDisk=true;
    }
}

internal sealed partial class KompasAssembly
{
    private ComDispatch? savedSource;

    internal static (KompasAssembly Session,AssemblyComposition Data) OpenSaved(string path,CancellationToken token)
    {
        int expected = ModelType(path, allowPart:true);
        if (!Path.IsPathRooted(path) || !File.Exists(path))
            throw new UserInputException("Сначала сохраните модель в КОМПАСе.");
        token.ThrowIfCancellationRequested();
        var cad=NewPrivateSession();
        try
        {
            token.ThrowIfCancellationRequested();
            using var docs=cad.application.RequireObject("Documents");
            var time=File.GetLastWriteTimeUtc(path);
            var source=cad.savedSource=OpenModelFile(docs,path,true,token);
            if (source.GetInt("DocumentType")!=expected || !source.GetBool("ReadOnly") ||
                !path.Equals(source.Get<string>("PathName"),StringComparison.OrdinalIgnoreCase))
                throw new AssemblySourceException("КОМПАС не подтвердил открытие сохранённой модели только для чтения.");
            if (!source.GetBool("Active")) source.Set("Active",true);
            var data=cad.ReadDocument(source,token,justOpened:true);
            if (data.Product.FileTime!=time)
                throw new AssemblySourceException("Во время чтения файл модели изменился. Повторите загрузку.");
            cad.CheckOutputSources(data,token);
            token.ThrowIfCancellationRequested();
            return (cad,data);
        }
        catch { cad.Dispose(); throw; }
    }

    private void CloseSavedSource()
    {
        // Only the hidden, verified process we launched can be closed here.
        // Never discard an editor that has become interactive.
        try
        {
            if (owner?.StillPrivate == true && savedSource!.GetBool("ReadOnly"))
                savedSource.Call("Close",0);
        }
        catch (COMException ex) { SessionDiagnostics.Note($"Закрытие отдельного сеанса · 0x{ex.HResult:X8}"); }
        finally { savedSource?.Dispose(); }
    }
}
