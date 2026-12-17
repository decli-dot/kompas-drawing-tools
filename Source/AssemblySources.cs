using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace KompasDrawingTools;

// A source change invalidates the batch, including files already prepared in memory.
// Keep this distinct from an error converting a single item.
internal sealed class AssemblySourceException : UserInputException
{
    internal AssemblySourceException(string message) : base(message) { }
}

internal sealed partial class AssemblyComposition
{
    internal string SourceNotice { get; private set; } = "";
    internal string SourceState { get; private set; } = "";
    internal bool ReadOnlyAtInspection { get; private set; }

    internal void RecordSources(HashSet<string> changed, bool dirtyAtStart, bool dirtyAtEnd,
        bool justOpened, bool readOnly)
    {
        ReadOnlyAtInspection = readOnly;
        foreach (var row in Rows)
            row.SourceChanged = row.FileName.Length != 0 && changed.Contains(row.FileName);
        Product.SourceChanged |= dirtyAtStart || dirtyAtEnd;
        SourceState = $"API 7 · открыта сейчас {justOpened} · ReadOnly={readOnly} · Changed до чтения={dirtyAtStart}, после={dirtyAtEnd} · изменённых позиций {Rows.Count(r => r.SourceChanged)}";
        SessionDiagnostics.Note(SourceState);
        if (Product.SourceChanged)
        {
            string when = dirtyAtStart
                ? justOpened ? "КОМПАС отметил сборку изменённой при открытии." :
                    "До чтения состава КОМПАС уже выставил признак изменения сборки."
                : "КОМПАС отметил сборку изменённой во время чтения состава.";
            SourceNotice = when + (readOnly ? " Открыта только для чтения. Проверьте связи и перестроение на копии." :
                " Проверьте и сохраните или отмените правки в КОМПАСе.") +
                " Выгрузка остановлена. Обновите состав после проверки.";
        }
        else if (Rows.FirstOrDefault(r => r.SourceChanged) is ComponentRow component)
            SourceNotice = "При чтении состава в «" + Path.GetFileName(component.FileName) +
                "» были несохранённые изменения. Если правки уже сохранены или отменены, нажмите «Обновить состав».";
    }

    private static string Unsaved(ComponentRow component) =>
        "Выгрузка остановлена. Есть несохранённые изменения в «" +
        Path.GetFileName(component.FileName) + "». Проверьте модель в КОМПАСе и обновите состав.";

    internal void RequireSavedSources(bool productChanged, HashSet<string> modified)
    {
        // Never promote a snapshot taken from a dirty editor to a saved snapshot,
        // even if the user has since saved or discarded the changes.
        var tree = Complete;
        if (tree.SourceNotice.Length != 0) throw new AssemblySourceException(tree.SourceNotice);
        if (productChanged) throw new AssemblySourceException(Unsaved(tree.Product));
        foreach (var row in tree.Rows)
            if (row.FileName.Length != 0 && modified.Contains(row.FileName))
                throw new AssemblySourceException(Unsaved(row));
    }
}

internal sealed partial class KompasAssembly
{
    internal void CheckOutputSources(AssemblyComposition data, CancellationToken token)
    {
        using var doc = ActiveAssembly();
        using var docs = application.RequireObject("Documents");
        // A report or a layout can outlive the original CAD inspection.
        // A saved edit no longer has Changed set, so also check file stamps.
        foreach (var row in data.Complete.Rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.FileTime != default && row.Kind is ComponentKind.Part or ComponentKind.Assembly)
                CheckSource(null,row);
        }
        CheckOutputSources(data, doc, docs, token);
    }

    private static void CheckOutputSources(AssemblyComposition data, ComDispatch doc,
        ComDispatch docs, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!doc.GetBool("Active") || doc.GetInt("Reference") != data.Reference ||
            !string.Equals(doc.Get<string>("PathName"), data.Product.FileName, StringComparison.OrdinalIgnoreCase))
            throw new AssemblySourceException("Активная сборка сменилась. Обновите состав перед выгрузкой.");
        var modified = ModifiedFiles(docs, token);
        data.RequireSavedSources(doc.GetBool("Changed"), modified);
        if (data.Product.FileTime == default || !File.Exists(data.Product.FileName) ||
            File.GetLastWriteTimeUtc(data.Product.FileName) != data.Product.FileTime)
            throw new AssemblySourceException("Файл сборки изменился или недоступен. Обновите состав перед выгрузкой.");
    }
}
