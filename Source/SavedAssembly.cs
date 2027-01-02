using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace KompasDrawingTools;

internal sealed partial class AssemblyComposition
{
    internal bool FromDisk { get; private set; }
    internal string? ReaderPath;
    internal int LocalizedReferences;

    internal string SavedVersionNotice()
    {
        if (StandalonePart)
            return "Сохранённая деталь «" + Path.GetFileName(Product.FileName) +
                "» откроется в отдельном экземпляре КОМПАСа только для чтения. " +
                "Несохранённые изменения останутся в исходном окне. Проверьте исполнение перед выгрузкой.";
        var files=Complete.Rows.Where(r=>r.SourceChanged).Select(r=>Path.GetFileName(r.FileName))
            .Where(n=>n.Length!=0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return "Сборка «"+Path.GetFileName(Product.FileName)+"» и её компоненты будут заново прочитаны с диска "+
            "в отдельном экземпляре КОМПАСа. Несохранённые правки в результат не попадут. "+
            "Подтверждённые сетевые ссылки на саму сборку программа исправит только во временной копии."+
            (files.Length==0 ? "" : "\r\n\r\nПри чтении отмечены изменения\r\n"+string.Join("\r\n",files.Take(12))+
                (files.Length>12 ? "\r\nИ ещё "+(files.Length-12) : ""))+
            "\r\n\r\nПосле загрузки проверьте исполнение, состав и количество. Выбор позиций и замен потребуется повторить. "+
            "Выгрузка начнётся только по вашей команде.";
    }

    internal void ConfirmDiskRead()
    {
        if (!ReadOnlyAtInspection || SourceNotice.Length!=0)
            throw new AssemblySourceException("Не удалось получить неизменённую модель с диска. "+SourceDetails);
        static bool Available(ComponentNode node)
        {
            var row=node.Item;
            if (row.MissingLink || row.PartiallyLoaded) return false;
            if (row.Kind==ComponentKind.Body || row.FileTime!=default) return true;

            // Embedded material has an owner|local key, not a file stamp.
            // CheckOutputSources rechecks the physical A3D before publication.
            var owner=node.ModelOwner.Item;
            return row.Kind==ComponentKind.Part && row.Section==SpecificationSection.Materials &&
                owner.Kind is ComponentKind.Product or ComponentKind.Assembly && owner.FileTime!=default &&
                owner.FileName.EndsWith(".a3d",StringComparison.OrdinalIgnoreCase) &&
                row.FileName.StartsWith(owner.FileName+"|",StringComparison.OrdinalIgnoreCase);
        }
        if (!nodes.Values.All(Available))
            throw new AssemblySourceException("Не все модели сохранённой сборки доступны или полностью загружены. Проверьте связи.");
        FromDisk=true;
    }
}

internal sealed partial class KompasAssembly
{
    private ComDispatch? savedSource;
    private SavedAssemblyCopy? savedCopy;

    private string WorkingModel(string source) => savedCopy?.Working(source) ?? source;

    // Prepare disk files while the private process starts. COM objects stay on
    // the worker STA. Always join the file task, even if CAD failed to start.
    private static KompasAssembly StartSavedSession(string path, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var prepare = Task.Run(() => SavedAssemblyCopy.Prepare(path, stop.Token));
        KompasAssembly cad;
        try { cad = NewPrivateSession(); }
        catch
        {
            stop.Cancel();
            try { prepare.GetAwaiter().GetResult()?.Dispose(); }
            catch (Exception ex) { SessionDiagnostics.Note($"Временная сборка · отмена подготовки · 0x{ex.HResult:X8}"); }
            throw;
        }
        try
        {
            cad.savedCopy = prepare.GetAwaiter().GetResult();
            return cad;
        }
        catch { cad.Dispose(); throw; }
    }

    internal static (KompasAssembly Session,AssemblyComposition Data) OpenSaved(string path,CancellationToken token)
    {
        int expected = ModelType(path, allowPart:true);
        if (!Path.IsPathRooted(path) || !File.Exists(path))
            throw new UserInputException("Сначала сохраните модель в КОМПАСе.");
        token.ThrowIfCancellationRequested();
        var time = File.GetLastWriteTimeUtc(path);
        // Never borrow the visible editor, including for a fallback. A copy
        // rejected by the CAD resolver must not stay in its document cache.
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            var cad = attempt == 0 && expected == AssemblyType
                ? StartSavedSession(path, token) : NewPrivateSession();
            try
            {
                token.ThrowIfCancellationRequested();
                var data = cad.ReadSavedDocument(path, expected, token);
                if (data.Product.FileTime != time)
                    throw new AssemblySourceException("Во время чтения файл модели изменился. Повторите загрузку.");
                cad.CheckOutputSources(data, token);
                token.ThrowIfCancellationRequested();
                return (cad, data);
            }
            catch (Exception ex)
            {
                bool retry = cad.savedCopy != null && ex is not AssemblySourceException &&
                    !AssemblyUnavailableException.Shared(ex) &&
                    ex is InvalidDataException or IOException or InvalidCastException or COMException or UserInputException;
                try
                {
                    if (retry && !token.IsCancellationRequested) cad.savedCopy!.CheckSources(token, true);
                }
                finally { cad.Dispose(); }
                token.ThrowIfCancellationRequested();
                if (!retry || !cad.PrivateProcessExited) throw;
                SessionDiagnostics.Note($"КОМПАС · временная сборка не подтверждена · обычное чтение · 0x{ex.HResult:X8}");
            }
        }
    }

    private AssemblyComposition ReadSavedDocument(string path, int expected, CancellationToken token)
    {
        using var docs = application.RequireObject("Documents");
        string opened = savedCopy?.Document ?? path;
        if (owner?.StillPrivate != true || docs.GetInt("Count") != 0)
            throw new AssemblySourceException("Отдельный сеанс КОМПАСа изменился. Повторите чтение с диска.");
        var source = savedSource = OpenModelFile(docs, opened, true, token);
        token.ThrowIfCancellationRequested();
        if (source.GetInt("DocumentType") != expected || !source.GetBool("ReadOnly") ||
            !opened.Equals(source.Get<string>("PathName"), StringComparison.OrdinalIgnoreCase))
            throw new AssemblySourceException("КОМПАС не подтвердил открытие сохранённой модели только для чтения.");
        if (!source.GetBool("Active")) source.Set("Active", true);
        if (savedCopy != null)
        {
            using var api = As(source, "IKompasDocument1");
            if (!savedCopy.Confirmed(TypedExternalFiles(api)) || source.GetBool("Changed"))
                throw new InvalidDataException("КОМПАС не подтвердил ссылки временной сборки.");
            SessionDiagnostics.Note($"КОМПАС · подтверждено локальных ссылок на сборки {savedCopy.Count}");
        }
        var data = ReadDocument(source, token, justOpened: true);
        if (!string.Equals(data.Product.FileName, path, StringComparison.OrdinalIgnoreCase))
            throw new AssemblySourceException("КОМПАС вернул другое изделие. Повторите чтение с диска.");
        return data;
    }

    private void CloseSavedSource()
    {
        // Only the hidden, verified process we launched can be closed here.
        // Never discard an editor that has become interactive.
        try
        {
            if (owner?.StillPrivate == true && savedSource!.GetBool("ReadOnly"))
            {
                var wait = System.Diagnostics.Stopwatch.StartNew();
                try { savedSource.Call("Close",0); }
                finally { SessionDiagnostics.Note($"КОМПАС · Close · {wait.ElapsedMilliseconds} мс"); }
            }
        }
        catch (COMException ex) { SessionDiagnostics.Note($"Закрытие отдельного сеанса · 0x{ex.HResult:X8}"); }
        finally { savedSource?.Dispose(); }
    }
}
