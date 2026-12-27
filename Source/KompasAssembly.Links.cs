using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    private void VerifyCandidate(ComDispatch docs, LostModel link, ModelCandidate candidate)
    {
        using var existing = docs.GetObject("Item", candidate.Path);
        using var doc = existing?.Retain() ?? docs.Call("Open", candidate.Path, false, true) as ComDispatch ??
            throw new UserInputException("КОМПАС не открыл " + candidate.Relative);
        if (!string.Equals(doc.Get<string>("PathName"), candidate.Path, StringComparison.OrdinalIgnoreCase) ||
            existing == null && doc.GetBool("Visible"))
            throw new UserInputException("КОМПАС вернул другой документ. Обновите состав.");
        try
        {
            if (doc.GetBool("Changed"))
                throw new UserInputException("У найденной модели есть несохранённые изменения. " + candidate.Relative);
            int type = link.Source.EndsWith(".m3d", StringComparison.OrdinalIgnoreCase) ? PartType : AssemblyType;
            if (doc.GetInt("DocumentType") != type)
                throw new UserInputException("Тип модели не совпадает. " + candidate.Relative);
            using var model = As(doc, "IKompasDocument3D1");
            using var part = model.RequireObject("MainTopPart");
            using var versions = As(part, "IEmbodimentsManager");
            var numbers = new List<string> { ExportFiles.WithoutCode(part.Get<string>("Marking")) };
            int count = versions.GetInt("EmbodimentCount");
            for (int i = 0; i < count; i++)
                numbers.Add((versions.Call("GetEmbodimentMarking", i, 7, false) as string ?? "").Trim());
            if (!link.HasAllMarkings(numbers))
                throw new UserInputException("В файле нет нужного обозначения или исполнения. " + candidate.Relative);
        }
        finally { if (existing == null) doc.Call("Close", 0); }
    }

    internal (AssemblyComposition? Data, string Message, bool Error) RestoreLinks(AssemblyComposition snapshot,
        ModelLinkSearch search, Dictionary<LostModel, ModelCandidate> choices, CancellationToken token)
    {
        using var doc = ActiveAssembly(token, snapshot);
        void CheckDocument()
        {
            if (!doc.GetBool("Active") || !snapshot.MatchesDocument(doc))
                throw new UserInputException("Активная сборка сменилась. Обновите состав.");
            if (doc.GetBool("ReadOnly"))
                throw new UserInputException("Откройте сборку для редактирования и обновите состав.");
        }
        CheckDocument();
        if (choices.Count == 0) throw new UserInputException("Выберите файлы для восстановления.");
        snapshot.Complete.CheckCurrent(ReadDocument(doc,token));
        using var docs = application.RequireObject("Documents");
        using var main = As(doc, "IKompasDocument3D1");
        using var model = As(doc, "IKompasDocument3D");
        using var top = main.RequireObject("MainTopPart");
        using var parts = top.RequireObject("Parts");
        var paths = StringComparer.OrdinalIgnoreCase;
        var byPath = choices.Keys.ToDictionary(l => l.Source, paths);
        var affected = new List<(int Index, int Reference, LostModel Link, string Number)>();
        void CheckFile(LostModel link)
        {
            var file = choices[link];
            if (!search.Links.Contains(link) || !paths.Equals(link.Owner, snapshot.Product.FileName) ||
                !link.Matches.Contains(file) || !paths.Equals(Path.GetFileName(link.Source), Path.GetFileName(file.Path)) ||
                File.Exists(link.Source) || !file.Current(search.Root))
                throw new UserInputException("Пути или файлы изменились. Повторите поиск связей.");
        }
        int messages = application.GetInt("HideMessage");
        bool started = false;
        string? failure = null;
        try
        {
            application.Set("HideMessage", 2);
            foreach (var link in choices.Keys)
            {
                token.ThrowIfCancellationRequested();
                CheckFile(link);
                VerifyCandidate(docs, link, choices[link]);
            }
            // Walk actual occurrences, not the grouped BOM. Never edit the
            // internals of another document through its parent assembly.
            int count = parts.GetInt("Count");
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                using var part = parts.RequireObject("Part", i);
                if (!byPath.TryGetValue(part.Get<string>("FileName"), out var link)) continue;
                using var feature = As(part, "IFeature7");
                if (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked") || part.GetBool("IsLocal")) continue;
                affected.Add((i, part.GetInt("Reference"), link, ExportFiles.WithoutCode(part.Get<string>("Marking"))));
            }
            foreach (var link in choices.Keys)
            {
                CheckFile(link);
                if (!affected.Where(a => a.Link == link).Select(a => a.Number).OrderBy(m => m, paths)
                    .SequenceEqual(link.Markings.OrderBy(m => m, paths), paths))
                    throw new UserInputException("Вхождения компонента изменились. Обновите состав.");
            }
            CheckDocument();
            token.ThrowIfCancellationRequested();
            // Finish the short write/rebuild cycle even if the user cancels.
            // A document-wide path replacement alone leaves unloaded embodiments.
            bool group = model.GetBool("EnableUndo") && !model.GetBool("UndoContainer");
            if (group) model.Set("UndoContainer", true);
            try
            {
                foreach (var item in affected)
                {
                    CheckDocument();
                    using var part = parts.RequireObject("Part", item.Index);
                    if (part.GetInt("Reference") != item.Reference ||
                        !paths.Equals(part.Get<string>("FileName"), item.Link.Source))
                        throw new UserInputException("Компонент изменился во время восстановления.");
                    started = true;
                    part.Set("FileName", choices[item.Link].Path);
                    if (!Convert.ToBoolean(part.Call("Update")))
                        throw new UserInputException("Не удалось обновить " + Path.GetFileName(item.Link.Source));
                }
                if (!Convert.ToBoolean(model.Call("RebuildDocument")))
                    throw new UserInputException("Не удалось перестроить сборку.");
                foreach (var item in affected)
                {
                    using var part = parts.RequireObject("Part", item.Index);
                    using var feature = As(part, "IFeature7");
                    using var versions = As(part, "IEmbodimentsManager");
                    if (!paths.Equals(part.Get<string>("FileName"), choices[item.Link].Path) ||
                        !paths.Equals(ExportFiles.WithoutCode(part.Get<string>("Marking")), item.Number) ||
                        versions.GetInt("CurrentEmbodimentIndex") < 0 || !feature.GetBool("Valid") ||
                        item.Number.Length != 0 && versions.Call("GetCurrentEmbodimentMarking", 7, false) is string number &&
                            number.Trim().Length > 0 && !paths.Equals(item.Number, number.Trim()))
                        throw new UserInputException("Проверьте исполнение " + Path.GetFileName(item.Link.Source));
                }
            }
            finally { if (group) model.Set("UndoContainer", false); }
        }
        catch (Exception ex) when (started) { failure = ex.Message; }
        finally { application.Set("HideMessage", messages); }

        // KOMPAS has no transaction rollback here. Re-read even after a partial
        // update so the old tree is never presented as a successful repair.
        AssemblyComposition? updated = null;
        try { CheckDocument(); updated = ReadDocument(doc,CancellationToken.None); }
        catch (Exception ex) { failure = (failure + " " + ex.Message).Trim(); }
        if (failure != null)
            return (updated, failure + " Возможны частичные изменения. Проверьте сборку в КОМПАСе перед сохранением.", true);
        int blanks=updated!.Rows.Where(r=>r.CanDxf || r.CanIges).Sum(r=>r.Quantity)-
            snapshot.Complete.Rows.Where(r=>r.CanDxf || r.CanIges).Sum(r=>r.Quantity);
        int missing=updated.Rows.Count(r=>r.MissingLink);
        return (updated,$"Восстановлено файловых связей · {choices.Count}. Вхождений · {affected.Count}. "+
            (blanks>0 ? $"Дополнительно доступны для выгрузки · {blanks} шт. " : "")+
            (missing>0 ? $"Позиций без связи · {missing}. " : "")+
            "Проверьте и сохраните сборку в КОМПАСе, обновите состав и пересчитайте заготовки.",false);
    }
}
