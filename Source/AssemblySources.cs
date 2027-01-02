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

// A filtered tree and its stock rows are shallow copies. They must share the
// decision, including revocation, without marking any document as saved.
internal sealed class AssemblyChangeApproval
{
    internal readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase);
    internal volatile bool Granted;
}

internal sealed partial class AssemblyComposition
{
    internal bool MatchesDocument(ComDispatch doc) => Reference == doc.GetInt("Reference") &&
        string.Equals(Complete.ReaderPath ?? Product.FileName, doc.Get<string>("PathName"), StringComparison.OrdinalIgnoreCase);

    internal string SourceNotice { get; private set; } = "";
    internal string SourceDetails { get; private set; } = "";
    internal string SourceState { get; private set; } = "";
    internal bool ReadOnlyAtInspection { get; private set; }

    private AssemblyChangeApproval changes = new();
    internal bool IgnoringAssemblyChanges => Complete.changes.Granted;
    private bool IsMainFile(ComponentRow row) =>
        string.Equals(row.FileName, Product.FileName, StringComparison.OrdinalIgnoreCase);
    internal bool CanIgnoreAssemblyChanges => !Complete.FromDisk && Complete.changes.Files.Count != 0 &&
        Complete.Product.FileName.Length != 0;

    internal int ChangedFileCount => Complete.changes.Files.Count;

    internal string SourceChoiceText()
    {
        var tree = Complete;
        if (tree.StandalonePart)
            return "В детали «" + Path.GetFileName(tree.Product.FileName) + "» есть несохранённые изменения.\r\n\r\n" +
                "«Игнорировать изменения» разрешит выгрузку до обновления состава. Для DXF, IGES и расчётов " +
                "может использоваться сохранённая геометрия. Проверьте результат перед изготовлением.\r\n\r\n" +
                "«Прочитать с диска» откроет сохранённую деталь отдельно. «Отмена» оставит выгрузку заблокированной. " +
                "Правки в КОМПАСе сохранятся в открытом окне.";
        var files = tree.changes.Files;
        var names = files.ToLookup(p => Path.GetFileName(p),StringComparer.OrdinalIgnoreCase);
        string Name(string file)
        {
            string kind = file.Equals(tree.Product.FileName,StringComparison.OrdinalIgnoreCase) ? "Головная сборка" :
                file.EndsWith(".a3d",StringComparison.OrdinalIgnoreCase) ? "Подсборка" : "Деталь";
            var name = Path.GetFileName(file);
            return kind + " · " + (names[name].Count() == 1 ? name : file);
        }
        var list = files.OrderBy(p => p.Equals(tree.Product.FileName,StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(p => p,StringComparer.OrdinalIgnoreCase).Select(Name);
        return "«Игнорировать изменения» разрешит выгрузку по прочитанному составу до его обновления. " +
            "Программа не сохранит и не отменит ваши правки. Снять разрешение можно в меню «Сборка».\r\n\r\n" +
            (files.Any(p=>!p.Equals(tree.Product.FileName,StringComparison.OrdinalIgnoreCase)) ?
                "Для DXF, IGES, раскроя и отчётов может использоваться геометрия с диска. " +
                "Размеры, масса и количество могут отличаться от открытых моделей. Проверьте результат перед изготовлением.\r\n\r\n" : "") +
            "«Прочитать с диска» загрузит сохранённый комплект отдельно. «Отмена» оставит выгрузку заблокированной.\r\n\r\n" +
            "Файлы с несохранёнными изменениями · " + files.Count + "\r\n" + string.Join("\r\n",list);
    }

    internal void SetIgnoreAssemblyChanges(bool allow)
    {
        if (allow && !Complete.CanIgnoreAssemblyChanges)
            throw new AssemblySourceException("Состояние сборки или её компонентов изменилось. Обновите состав.");
        Complete.changes.Granted = allow;
    }

    internal void RecordSources(HashSet<string> changed, bool dirtyAtStart, bool dirtyAtEnd,
        bool justOpened, bool readOnly)
    {
        SourceNotice = SourceDetails = "";
        changes.Granted = false;
        changes = new AssemblyChangeApproval();
        ReadOnlyAtInspection = readOnly;
        foreach (var row in Rows)
        {
            row.SourceChanged = row.FileName.Length != 0 && changed.Contains(row.FileName) ||
                (dirtyAtStart || dirtyAtEnd) && (row == Product || row.FileName.Length != 0 && IsMainFile(row));
            if (row.SourceChanged && row.FileName.Length != 0) changes.Files.Add(row.FileName);
            row.ChangeApproval = row.SourceChanged ? changes : null;
        }
        SourceState = $"API 7 · открыта сейчас {justOpened} · ReadOnly={readOnly} · Changed до чтения={dirtyAtStart}, после={dirtyAtEnd} · изменённых позиций {Rows.Count(r => r.SourceChanged)}";
        SessionDiagnostics.Note(SourceState);
        if (StandalonePart)
        {
            if (Product.FileName.Length == 0 || Product.FileTime == default)
            {
                changes.Files.Clear();
                SourceNotice = "Для выгрузки сохраните деталь в КОМПАСе и обновите состав.";
            }
            else if (Product.SourceChanged)
                SourceNotice = "В детали есть несохранённые изменения. Выгрузка остановлена. Сохраните деталь или выберите способ работы с изменениями.";
            SourceDetails = SourceNotice;
            return;
        }
        if (Product.SourceChanged)
        {
            string when = dirtyAtStart
                ? justOpened ? "КОМПАС отметил изменения в сборке при открытии." :
                    "До чтения состава КОМПАС уже отметил изменения в сборке."
                : dirtyAtEnd ? "КОМПАС отметил изменения в сборке во время чтения состава." :
                    "При проверке открытых документов КОМПАС отметил изменения в сборке.";
            SourceNotice = when + (readOnly ? " Сборка открыта только для чтения." : "") + " Выгрузка остановлена.";
            if (readOnly || justOpened && dirtyAtStart)
            {
                // Changed says when the state was seen, not which file caused it.
                // A fresh read from disk can trigger the same recalculation.
                SourceDetails = SourceNotice + "\r\n\r\n" +
                    "После изменения подсборок КОМПАС может пересчитать головную сборку в памяти даже при открытии только для чтения.\r\n\r\n" +
                    "1. Сделайте копию всего комплекта. При сохранении головной сборки КОМПАС может записать и файлы подсборок.\r\n" +
                    "2. Откройте копию для редактирования. Проверьте связи, устраните ошибки в подсборках и перестройте головную сборку.\r\n" +
                    "3. Проверьте результат в КОМПАСе. Если всё верно, сохраните копию и заново откройте её через «Открыть документ…».";
                SourceNotice += " Проверьте связи и перестройте головную сборку на копии всего комплекта.";
            }
            else
                SourceNotice += " Проверьте правки в КОМПАСе, сохраните или отмените их и нажмите «Обновить состав».";
        }
        else if (Rows.FirstOrDefault(r => r.SourceChanged) is ComponentRow component)
            SourceNotice = "При чтении состава в «" + Path.GetFileName(component.FileName) +
                "» были несохранённые изменения. Если правки уже сохранены или отменены, нажмите «Обновить состав».";
        if (SourceDetails.Length == 0) SourceDetails = SourceNotice;
    }

    private static string Unsaved(ComponentRow component) =>
        "Выгрузка остановлена. Есть несохранённые изменения в «" +
        Path.GetFileName(component.FileName) + "». Проверьте модель в КОМПАСе и обновите состав.";

    internal void RequireSavedSources(bool productChanged, HashSet<string> modified)
    {
        var tree = Complete;
        if (tree.IgnoringAssemblyChanges)
        {
            if (!tree.CanIgnoreAssemblyChanges || tree.Product.SourceChanged != productChanged)
                throw new AssemblySourceException("Состояние сборки изменилось. Обновите состав перед выгрузкой.");
        }
        else
        {
            if (tree.SourceNotice.Length != 0) throw new AssemblySourceException(tree.SourceNotice);
            if (productChanged) throw new AssemblySourceException(Unsaved(tree.Product));
        }
        foreach (var row in tree.Rows)
        {
            if (row.FileName.Length == 0) continue;
            bool dirty = modified.Contains(row.FileName);
            if (dirty && !row.ChangeApproved) throw new AssemblySourceException(Unsaved(row));
            if (!dirty && row.ChangeApproved && !tree.IsMainFile(row))
                throw new AssemblySourceException("Состояние «" + Path.GetFileName(row.FileName) +
                    "» изменилось. Обновите состав перед выгрузкой.");
        }
    }
}

internal sealed partial class KompasAssembly
{
    internal void CheckOutputSources(AssemblyComposition data, CancellationToken token)
    {
        using var doc = ActiveAssembly(token, data);
        using var docs = application.RequireObject("Documents");
        CheckOutputSources(data, doc, docs, token, allFiles:true);
    }

    private void CheckOutputSources(AssemblyComposition data, ComDispatch doc,
        ComDispatch docs, CancellationToken token, bool allFiles=false)
    {
        token.ThrowIfCancellationRequested();
        using var model = As(doc, "IKompasDocument3D1");
        RequireAssemblyMode(doc, model, output: data);
        var modified = ModifiedFiles(docs, token);
        data.RequireSavedSources(doc.GetBool("Changed"), modified);
        if (data.StandalonePart)
        {
            using var root = ReadAssemblyRoot(doc, token);
            using var part = As(root, "IPart7");
            using var feature = As(part, "IFeature7");
            using var versions = As(part, "IEmbodimentsManager");
            if (part.GetInt("Reference") != data.Product.PartReference ||
                versions.GetInt("CurrentEmbodimentIndex") != data.Product.Embodiment ||
                Convert.ToInt64(feature.Get<object>("UpdateStamp")) != data.Product.Stamp)
                throw new AssemblySourceException("Деталь или её исполнение изменились. Обновите состав перед выгрузкой.");
        }
        else if (data.Complete.IgnoringAssemblyChanges)
        {
            // Changed stays true across subsequent edits. Compare the live
            // feature stamp again at publication, not just before conversion.
            using var root = ReadAssemblyRoot(doc, token);
            using var feature = As(root, "IFeature7");
            if (Convert.ToInt64(feature.Get<object>("UpdateStamp")) != data.Product.Stamp)
                throw new AssemblySourceException("После чтения сборка изменилась. Обновите состав перед выгрузкой.");
            RequireAssemblyMode(doc, model, output: data);
        }
        if (data.Complete.FromDisk != (savedSource!=null) || savedSource!=null &&
            (application.GetBool("Visible") || !doc.IsSameObject(savedSource) || !doc.GetBool("ReadOnly")))
            throw new AssemblySourceException("Сеанс сохранённой сборки изменился. Заново прочитайте её с диска.");
        savedCopy?.CheckSources(token, allFiles);
        // A saved edit no longer has Changed set. Check all file stamps for
        // reports and layouts, and before each export from an isolated reader.
        if (allFiles || data.Complete.FromDisk || data.IgnoringAssemblyChanges)
            foreach (var row in data.Complete.Rows)
            {
                token.ThrowIfCancellationRequested();
                if ((allFiles || data.Complete.FromDisk || row.ChangeApproved) &&
                    row.FileTime!=default && row.Kind is ComponentKind.Part or ComponentKind.Assembly)
                {
                    // The mirror checked every physical file above. Reuse that
                    // result only for the exact timestamp seen by this row.
                    if (savedCopy == null) CheckSource(null, row);
                    else if (!savedCopy.HasStamp(row.FileName, row.FileTime))
                        throw new AssemblySourceException("Компонент изменился. Заново прочитайте сборку с диска.");
                }
            }
        if (data.Product.FileTime == default || !File.Exists(data.Product.FileName) ||
            File.GetLastWriteTimeUtc(data.Product.FileName) != data.Product.FileTime)
            throw new AssemblySourceException("Файл модели изменился или недоступен. Обновите состав перед выгрузкой.");
    }
}
