using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using static KompasDrawingTools.AssemblyPackage;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    internal string ProcessPackage(AssemblyPackage job, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (job.Plan != null) CheckOutputSources(job.Plan.Data, token);
        using var docs = application.RequireObject("Documents");
        if (ModifiedFiles(docs, token).Overlaps(job.Map.Keys))
            throw new UserInputException("У исходных документов есть несохранённые изменения.");
        int messages = application.GetInt("HideMessage");
        bool started = false;
        int created=0;
        try
        {
            application.Set("HideMessage", 2);
            if (job.Mode == PackageMode.Replace)
            {
                using var original = ActiveAssembly(token, job.Plan!.Data);
                try { ApplyReplacements(docs, job, token, preflight:true); }
                finally { if (!original.GetBool("Active")) original.Set("Active", true); }
                CheckOutputSources(job.Plan!.Data, token);
            }
            job.BeginOutput(token);
            started = true;
            if (job.Mode == PackageMode.Pdf) return ConvertDrawings(docs, job, token);
            foreach (var file in job.Files)
            {
                token.ThrowIfCancellationRequested();
                file.Check();
                File.Copy(file.Source, file.Target, false);
                created++;
                File.SetAttributes(file.Target, FileAttributes.Normal);
            }
            foreach (var file in job.Files)
            {
                token.ThrowIfCancellationRequested();
                PreparePackageCopy(docs, job, file, token);
            }
            foreach (var file in job.Files)
            {
                token.ThrowIfCancellationRequested();
                WithPackageFile(docs, file.Target, true, doc => VerifyFile(job, file, doc));
            }
            if (job.Mode == PackageMode.Previous)
                foreach (var file in job.Files)
                {
                    token.ThrowIfCancellationRequested();
                    // SaveAsEx may switch the document identity. Only ever use
                    // a private copy, even when no links needed to change.
                    string earlier = Path.Combine(job.DirectoryName, Guid.NewGuid().ToString("N") + Path.GetExtension(file.Target));
                    WithPackageFile(docs, file.Target, false, doc =>
                    {
                        using var api = As(doc, "IKompasDocument1");
                        // ksSDV_Kompas_19 ... ksSDV_Kompas_22 are 25 ... 28.
                        if (!Convert.ToBoolean(api.Call("SaveAsEx", earlier, job.Version + 6)) ||
                            !File.Exists(earlier) || new FileInfo(earlier).Length == 0)
                            throw new UserInputException("КОМПАС не сохранил файл в версии v" + job.Version + ".\n" + file.Target);
                    });
                    ReplacePackageCopy(earlier, file.Target, token);
                    WithPackageFile(docs, file.Target, true, doc => VerifyFile(job, file, doc));
                }
            if (job.Mode == PackageMode.Replace)
            {
                CheckOutputSources(job.Plan!.Data, token);
                ApplyReplacements(docs, job, token, preflight:false);
                return job.ReplacementResult(created);
            }
            if (job.Plan != null) CheckOutputSources(job.Plan.Data, token);
            foreach (var file in job.Files)
            {
                // KOMPAS sometimes backs up the untouched seed of a newly
                // copied drawing. Never remove a pre-existing or edited file.
                string backup = file.Target + ".bak";
                if (File.Exists(backup) && SameBytes(backup, file.Source)) File.Delete(backup);
            }
            var detached = job.Files.SelectMany(f => f.DetachedPatterns).ToArray();
            return "Проверено файлов · " + job.Files.Count + "\n" + job.DirectoryName +
                (job.PositionWarning.Length == 0 ? "" : "\n\n" + job.PositionWarning) +
                (detached.Length == 0 ? "" : "\nСохранены отдельными вхождениями с проверкой положения\n" +
                    string.Join("\n", detached));
        }
        catch (Exception ex) when (started)
        {
            if (job.Mode==PackageMode.Replace)
                throw new UserInputException((ex is OperationCanceledException ? "Замена остановлена. " : "Замена прервана. ")+
                    job.ReplacementResult(created)+(ex is OperationCanceledException ? "" : "\n"+ex.Message));
            throw new UserInputException((ex is OperationCanceledException ? "Операция остановлена." : ex.Message) +
                "\nКомплект не завершён. Проверьте файлы в папке\n" + job.DirectoryName);
        }
        finally { application.Set("HideMessage", messages); }
    }

    private static void ReplacePackageCopy(string prepared, string target, CancellationToken token)
    {
        // CAD may finish closing a model on another thread. Retry sharing
        // violations on our own output only.
        for (int n = 0; ; n++)
        {
            token.ThrowIfCancellationRequested();
            try { File.Replace(prepared, target, null); return; }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33 && n < 30)
            { if (token.WaitHandle.WaitOne(100)) token.ThrowIfCancellationRequested(); }
        }
    }

    private static bool SameBytes(string backup, string original)
    {
        using var a = File.OpenRead(backup);
        using var b = File.OpenRead(original);
        using var hash = System.Security.Cryptography.SHA256.Create();
        return a.Length == b.Length && hash.ComputeHash(a).SequenceEqual(hash.ComputeHash(b));
    }

    private static void WithPackageFile(ComDispatch docs, string path, bool readOnly, Action<ComDispatch> use)
    {
        using var existing = docs.GetObject("Item", path);
        if (existing != null) throw new UserInputException("Закройте открытый файл результата.\n" + path);
        using var doc = docs.Call("Open", path, false, readOnly) as ComDispatch ??
            throw new UserInputException("КОМПАС не открыл копию.\n" + path);
        if (doc.GetBool("Visible") || !Paths.Equals(doc.Get<string>("PathName"), path))
            throw new UserInputException("КОМПАС вернул другой документ.\n" + path);
        try
        {
            if (!readOnly && doc.GetBool("ReadOnly")) throw new UserInputException("Копия открыта только для чтения.\n" + path);
            use(doc);
        }
        finally { doc.Call("Close", 0); }
    }

    internal const int ExternalRefContextFile = 32; // ksEFTExternalRefContextFile

    private static (string name, int kind)[]? TypedExternalFiles(ComDispatch api)
    {
        using var files = new ComDispatch.OutValue();
        using var types = new ComDispatch.OutValue();
        if (Convert.ToBoolean(api.Call("GetExternalFilesNamesEx", false, files, types)) &&
            files.Variant is Array names && types.Variant is Array kinds && names.Length == kinds.Length)
        {
            return names.Cast<string>().Zip(kinds.Cast<object>(), (name, type) => (name, kind: Convert.ToInt32(type)))
                .ToArray();
        }
        return null;
    }

    private static IEnumerable<(string Path, bool Context)> ExternalPaths(ComDispatch api, bool includeModels = false)
    {
        if (TypedExternalFiles(api) is { } typed)
        {
            // ksExternalFilesTypesEnum: style, layout, attribute and model libraries,
            // system services and standard products keep their installed providers.
            return typed
                .Where(x => x.kind is not (1 or 2 or 3 or 4 or 5 or 7 or 9 or 10 or 17 or 18 or 20 or 36)
                    || includeModels && SupportModels.IsModel(x.name))
                .Where(x => !string.IsNullOrWhiteSpace(x.name))
                // ReplaceExternalFilesNames operates on a name, even if the
                // same file also appears under another reference type.
                .GroupBy(x => x.name, Paths)
                .Select(g => (g.Key, g.Any(x => x.kind == ExternalRefContextFile)));
        }
        object? raw = api.GetOptional("ExternalFilesNames", false);
        if (raw == null) return Array.Empty<(string, bool)>();
        if (raw is Array links) return links.Cast<string>().Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(Paths).Select(path => (path, false));
        throw new UserInputException("КОМПАС не вернул список внешних ссылок.");
    }

    private static string FullLink(string file, string link) =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, link));

    // v23 stores a context exactly as supplied. Ordinary model, view and
    // specification references use the CAD resolver and expect full names.
    internal static string PackageLinkName(AssemblyPackage job, string target, bool context) =>
        context && job.Mode is PackageMode.Copy or PackageMode.Previous && job.Map.Values.Contains(target, Paths)
            ? @".\" + Path.GetFileName(target)
            : target;

    // A relative reference may be resolved by KOMPAS next to the moved
    // document. Do not guess between several files with the same basename.
    internal static string ResolveTarget(AssemblyPackage job, PackageFile owner, string raw)
    {
        if (ExcludedSource(job, owner, raw) != null)
            throw new UserInputException("В «" + Path.GetFileName(owner.Target) +
                "» сохранилась связь с исключённым компонентом. Проверьте зависимости.\n" + raw);
        string full = FullLink(owner.Target, raw);
        if (job.Map.TryGetValue(full, out var target)) return target;
        if (job.Allowed.Contains(full) || job.Map.Values.Contains(full, Paths)) return full;
        if (job.Mode == PackageMode.Replace) return full;
        string fromSource = FullLink(owner.Source, raw);
        if (job.Map.TryGetValue(fromSource, out target)) return target;
        if (job.Allowed.Contains(fromSource)) return fromSource;
        // Once a copy has a new name, KOMPAS may fall back to a saved
        // absolute path in the previous project. An existing file there
        // must be identical to the one selected in this package.
        string? match = UniquePackageSource(job, full);
        if (match != null && !job.ExcludedFiles.Contains(match) && (!File.Exists(full) || SameBytes(full, match)))
            return job.Map.TryGetValue(match, out target) ? target : match;
        throw new UserInputException("В комплект не включена внешняя ссылка «" + Path.GetFileName(owner.Target) + "».\n" + raw);
    }

    private static string? UniquePackageSource(AssemblyPackage job, string path)
    {
        string name = Path.GetFileName(path);
        var matches = job.Map.Keys.Concat(job.Allowed).Concat(job.ExcludedFiles)
            .Where(p => Paths.Equals(Path.GetFileName(p), name)).Distinct(Paths).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    internal static string? ExcludedSource(AssemblyPackage job, PackageFile owner, string link)
    {
        if (job.ExcludedFiles.Count == 0 || string.IsNullOrWhiteSpace(link)) return null;
        string path = FullLink(owner.Target, link);
        if (job.ExcludedFiles.Contains(path)) return path;
        if (job.Map.Values.Contains(path, Paths) || job.Map.ContainsKey(path) || job.Allowed.Contains(path)) return null;
        // v23 expands a relative path against the new directory even when
        // that file was deliberately omitted. Undo just that directory change.
        if (Paths.Equals(Path.GetDirectoryName(path), job.DirectoryName) && !File.Exists(path))
            link = Path.GetFileName(path);
        string source = FullLink(owner.Source, link);
        if (job.ExcludedFiles.Contains(source)) return source;
        // A moved assembly can report the former absolute path for a part
        // even though the source tree resolved the local copy. A basename
        // alone must never authorize removing a component or a spec row.
        if (!Path.IsPathRooted(link) || !File.Exists(path)) return null;
        string? match = UniquePackageSource(job, path);
        return match != null && job.ExcludedFiles.Contains(match) && File.Exists(match) &&
            SameBytes(path, match) ? match : null;
    }

    private void PreparePackageCopy(ComDispatch docs, AssemblyPackage job, PackageFile file, CancellationToken token)
    {
        // On a failed Save, KOMPAS can hold an empty file open even after
        // Close. Switch to a disposable name to release the handle. Never
        // deliver that SaveAs result: it can lose the model's attached KD.
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            string? temporary = null;
            WithPackageFile(docs, file.Target, false, doc =>
            {
                if (PrepareFile(job, file, doc)) return;
                if (attempt == 2 || new FileInfo(file.Target).Length != 0 ||
                    !Paths.Equals(doc.Get<string>("PathName"), file.Target) || doc.GetBool("Visible"))
                    throw new UserInputException("Изменения в копии не сохранены.\n" + file.Target);
                temporary = Path.Combine(Path.GetDirectoryName(file.Target)!,
                    Guid.NewGuid().ToString("N") + Path.GetExtension(file.Target));
                doc.Call("SaveAs", temporary);
                if (!Paths.Equals(doc.Get<string>("PathName"), temporary) || !File.Exists(temporary))
                    throw new UserInputException("КОМПАС не освободил файл копии.\n" + file.Target);
            });
            if (temporary == null) return;
            // Reset only our failed, zero-byte output to the untouched seed.
            file.CheckSource();
            if (token.WaitHandle.WaitOne((attempt + 1) * 500)) token.ThrowIfCancellationRequested();
            string seed = Path.Combine(Path.GetDirectoryName(file.Target)!, Guid.NewGuid().ToString("N") + Path.GetExtension(file.Target));
            File.Copy(file.Source, seed, false);
            File.SetAttributes(seed, FileAttributes.Normal);
            if (new FileInfo(file.Target).Length != 0)
                throw new UserInputException("Файл копии изменился при сохранении.\n" + file.Target);
            ReplacePackageCopy(seed, file.Target, token);
            File.Delete(temporary);
            file.ExpectedMarking = null;
        }
    }

    private bool PrepareFile(AssemblyPackage job, PackageFile file, ComDispatch doc)
    {
        using var api = As(doc, "IKompasDocument1");
        bool changed = false;
        bool rebuild = false;
        if (file.Item is { } item && job.Mode != PackageMode.Previous)
        {
            using var model = As(doc, "IKompasDocument3D1");
            using var raw = model.RequireObject("MainTopPart");
            using var part = As(raw, "IPart7");
            using var versions = As(part, "IEmbodimentsManager");
            if (versions.GetInt("CurrentEmbodimentIndex") != item.Source.Embodiment)
                throw new UserInputException("В файле активно другое исполнение.\n" + file.Source);
            if (item.Changed) SetIdentity(doc, part, item);
            if (job.Replacements.TryGetValue(item, out var children))
            {
                UpdateChildren(job, item, doc, part, children, false);
                rebuild = true;
            }
            // A deletion in an unresolved assembly can drop unrelated array
            // members. Establish all kept insertions before editing the tree.
            if (file.Removals.Count > 0)
            {
                RemoveCopyComponents(job, file, doc, part);
                rebuild = true;
            }
            changed = true;
        }
        file.ExpectedLinks.Clear();
        file.ExpectedContexts.Clear();
        string? modelPath = file.Owner != null && file.Item == null ? job.Map[file.Owner.Source.FileName] : null;
        // A view also lists indirect components of its old assembly. Relink
        // the view and rebuild before rejecting any remaining excluded paths.
        var links = ExternalPaths(api).Where(link => ExcludedSource(job, file, link.Path) == null)
            .Select(link => (link.Path, link.Context, target: ResolveTarget(job, file, link.Path)))
            .OrderByDescending(link => Paths.Equals(link.target, modelPath)).ToArray();
        foreach (var (old, context, target) in links)
        {
            file.ExpectedLinks.Add(target);
            string name = PackageLinkName(job, target, context);
            bool relative = !Path.IsPathRooted(name);
            if (relative) file.ExpectedContexts.Add(target);
            if (Paths.Equals(relative ? old : FullLink(file.Target, old), name)) continue;
            // FALSE is essential: never recurse into an original document.
            if (!Convert.ToBoolean(api.Call("ReplaceExternalFilesNames", false, old, name)))
            {
                // KOMPAS lists indirect components in an assembly drawing.
                // Changing the view's assembly can already replace them.
                // VerifyFile checks every expected path after reopening.
                if (modelPath != null && PackageDocument.IsModel(target) &&
                    ExternalPaths(api).Any(link => Paths.Equals(FullLink(file.Target, link.Path), target))) continue;
                throw new UserInputException("Не удалось заменить ссылку в «" + Path.GetFileName(file.Target) + "».\n" + old);
            }
            rebuild |= PackageDocument.IsModel(target);
            changed = true;
        }
        if (modelPath != null && job.Mode == PackageMode.Copy && job.Plan!.Exclusions.Any())
        {
            using var sheet = As(doc, file.Target.EndsWith(".spw", StringComparison.OrdinalIgnoreCase)
                ? "ISpecificationDocument" : "IKompasDocument2D1");
            sheet.Call("RebuildDocument");
            changed = true;
        }
        if (modelPath != null && UpdateDocumentMarking(doc, file)) changed = true;
        if (modelPath != null && UpdateSpecificationCodes(doc, file, job, verify:false)) changed = true;
        if (PackageDocument.IsDrawing(file.Target) && ClearFirstUse(doc, file.Target, verify:false)) changed = true;
        if (!changed) return true;
        if (rebuild && PackageDocument.IsModel(file.Target))
        {
            using var model = As(doc, "IKompasDocument3D");
            if (!Convert.ToBoolean(model.Call("RebuildDocument")))
                throw new UserInputException("КОМПАС не перестроил копию.\n" + file.Target);
        }
        if (!Paths.Equals(doc.Get<string>("PathName"), file.Target) || doc.GetBool("Visible") || doc.GetBool("ReadOnly"))
            throw new UserInputException("Сменился файл копии.");
        doc.Call("Save");
        return !doc.GetBool("Changed") && File.Exists(file.Target) && new FileInfo(file.Target).Length > 0;
    }

    // Stamp cell 25 (first application) is independent of the designation
    // in cell 2. A continuation sheet may not have this cell.
    private static bool ClearFirstUse(ComDispatch doc, string path, bool verify)
    {
        const int firstUse = 25;
        using var sheets = doc.RequireObject("LayoutSheets");
        bool changed = false;
        int count = sheets.GetInt("Count");
        for (int i = 0; i < count; i++)
        {
            using var sheet = sheets.RequireObject("Item", i);
            using var stamp = sheet.GetObject("Stamp");
            using var cell = stamp?.GetObject("Text", firstUse);
            if (cell == null || string.IsNullOrEmpty(cell.Get<string>("Str"))) continue;
            if (verify)
                throw new UserInputException("Не удалось очистить графу «Перв. примен.» на листе " +
                    (i + 1) + ".\n" + path);
            cell.Set("Str", "");
            // v23 can report false even when the update succeeds. Check
            // the saved cell after reopening the copy in read-only mode.
            stamp!.Call("Update");
            changed = true;
        }
        return changed;
    }

    private static string StampMarking(ComDispatch doc)
    {
        using var sheets = doc.RequireObject("LayoutSheets");
        using var first = sheets.RequireObject("Item", 0);
        using var stamp = first.RequireObject("Stamp");
        using var cell = stamp.RequireObject("Text", 2);
        return cell.Get<string>("Str").Trim();
    }

    internal static string? CopiedMarking(DesignationItem owner, string old)
    {
        // Preserve independent document designations and the drawing suffix.
        if (owner.Original.Length == 0 || owner.Original == owner.Code ||
            !old.StartsWith(owner.Original, StringComparison.Ordinal) ||
            !SpecificationRows.MatchesCode(old, owner.Original)) return null;
        return owner.Code + old.Substring(owner.Original.Length);
    }

    private bool UpdateDocumentMarking(ComDispatch doc, PackageFile file)
    {
        string old = StampMarking(doc);
        string? marking = CopiedMarking(file.Owner!, old);
        if (marking == null) return false;
        using var manager = As(application, "IPropertyMng");
        using var keeper = As(doc, "IPropertyKeeper");
        using var field = Property(manager, doc, 4d);
        using var value = new ComDispatch.OutValue();
        using var linked = new ComDispatch.OutValue(VarEnum.VT_BOOL);
        if (!Convert.ToBoolean(keeper.Call("GetPropertyValue", field, value, false, linked)))
            throw new UserInputException("Не удалось прочитать обозначение.\n" + file.Target);
        if (Marshal.ReadInt16(linked.Pointer) != 0)
        {
            // Keep the live model field. Writing literal text would detach it.
            using var sheet = As(doc, Path.GetExtension(file.Target).Equals(".cdw", StringComparison.OrdinalIgnoreCase)
                ? "IKompasDocument2D1" : "ISpecificationDocument");
            sheet.Call("RebuildDocument");
        }
        else if (Convert.ToString(value.Variant)?.Trim() == old)
            keeper.Call("SetPropertyValue", field, marking, false);
        if (StampMarking(doc) != marking)
            throw new UserInputException("Не обновилось обозначение в штампе.\n" + file.Target);
        file.ExpectedMarking = marking;
        return true;
    }

    private bool UpdateSpecificationCodes(ComDispatch doc, PackageFile file, AssemblyPackage job, bool verify)
    {
        if (!file.Target.EndsWith(".spw", StringComparison.OrdinalIgnoreCase)) return false;
        using var sheet = As(doc, "ISpecificationDocument");
        using var descriptions = sheet.RequireObject("SpecificationDescriptions");
        var owners = job.Files.ToDictionary(f => f.Target, f => f.Owner, Paths);
        bool changed = false;
        for (int d = 0; d < descriptions.GetInt("Count"); d++)
        {
            using var description = descriptions.RequireObject("Item", d);
            using var rows = description.RequireObject("BaseObjects");
            for (int r = rows.GetInt("Count") - 1; r >= 0; r--)
            {
                using var row = rows.RequireObject("Item", r);
                if (row.GetBool("EditSourceObject")) continue;
                // Only a manual row whose attachments all identify the same
                // copied item can be changed without altering a live source.
                using var attachments = row.RequireObject("AttachedDocuments");
                if (job.ExcludedFiles.Count > 0 && OnlyExcludedAttachments(attachments, job, file))
                {
                    if (verify || !Convert.ToBoolean(row.Call("Delete")))
                        throw new UserInputException("В спецификации осталась исключённая позиция.\n" + file.Target);
                    changed = true;
                    continue;
                }
                DesignationItem? owner = null;
                for (int a = 0; a < attachments.GetInt("Count"); a++)
                {
                    using var attachment = attachments.RequireObject("Item", a);
                    string path = FullLink(file.Target, attachment.Get<string>("Name"));
                    if (attachment.GetBool("Transmit") || !owners.TryGetValue(path, out var item) ||
                        item == null || owner != null && owner != item)
                    {
                        owner = null;
                        break;
                    }
                    owner = item;
                }
                if (owner == null) continue;
                using var columns = row.RequireObject("Columns");
                for (int c = 0; c < columns.GetInt("Count"); c++)
                {
                    using var column = columns.RequireObject("Item", c);
                    if (column.GetInt("ColumnType") != 4) continue;
                    using var text = column.GetObject("Text");
                    if (text == null) continue;
                    string? next = CopiedMarking(owner, text.Get<string>("Str").Trim());
                    if (next == null) continue;
                    if (!verify) text.Set("Str", next);
                    if (verify || !Convert.ToBoolean(row.Call("Update")) || text.Get<string>("Str").Trim() != next)
                        throw new UserInputException("Не обновилось обозначение «" + next + "» в спецификации.\n" + file.Target);
                    changed = true;
                }
            }
        }
        return changed;
    }

    // A manual specification row belongs to an excluded model only when
    // every attachment is excluded and at least one is the actual model.
    private static bool OnlyExcludedAttachments(ComDispatch attachments, AssemblyPackage job, PackageFile file)
    {
        bool model = false;
        for (int a = 0; a < attachments.GetInt("Count"); a++)
        {
            using var attachment = attachments.RequireObject("Item", a);
            string? path = ExcludedSource(job, file, attachment.Get<string>("Name"));
            if (path == null || attachment.GetBool("Transmit")) return false;
            model |= PackageDocument.IsModel(path);
        }
        return model;
    }

    private void SetIdentity(ComDispatch doc, ComDispatch obj, DesignationItem item)
    {
        using var manager = As(application, "IPropertyMng");
        using var keeper = As(obj, "IPropertyKeeper");
        void Set(double id, string value)
        {
            using var field = Property(manager, doc, id);
            if (!Convert.ToBoolean(keeper.Call("SetPropertyValue", field, value, false)))
                throw new UserInputException("Не удалось записать «" + field.Get<string>("Name") + "» для «" + item.Name + "».");
        }
        if (item.Code != item.Original) Set(4d, item.Code);
        if (item.Name != item.Source.DisplayName) Set(5d, item.Name);
    }

    private static bool Matches(ComDispatch part, DesignationItem item, bool original)
    {
        string code = ExportFiles.WithoutCode(part.Get<string>("Marking"));
        string name = part.Get<string>("Name").Split(new[] { "@/" }, StringSplitOptions.None)[0].Trim();
        return code == (original ? item.Original : item.Code) && (item.Source.NameFromFile ||
            name == (original || item.Name == item.Source.DisplayName ? item.Source.Name : item.Name));
    }

    private void VerifyFile(AssemblyPackage job, PackageFile file, ComDispatch doc)
    {
        using var api = As(doc, "IKompasDocument1");
        var missing = new HashSet<string>(file.ExpectedLinks, Paths);
        var contexts = new HashSet<string>(file.ExpectedContexts, Paths);
        foreach (var (link, context) in ExternalPaths(api))
        {
            string actual = FullLink(file.Target, link);
            missing.Remove(actual);
            if (!Paths.Equals(actual, ResolveTarget(job, file, link)) || !File.Exists(actual))
                throw new UserInputException("Осталась неверная ссылка в «" + Path.GetFileName(file.Target) + "».\n" + link);
            if (context)
            {
                string name = PackageLinkName(job, actual, true);
                if (!Path.IsPathRooted(name) && !Paths.Equals(link, name))
                    throw new UserInputException("Контекст в «" + Path.GetFileName(file.Target) +
                        "» привязан к папке. Перенос комплекта нарушит связь.\n" + link);
                contexts.Remove(actual);
            }
        }
        if (contexts.Count > 0)
            throw new UserInputException("После сохранения потерян контекст в «" + Path.GetFileName(file.Target) + "».\n" + contexts.First());
        if (missing.Count > 0)
            throw new UserInputException("После сохранения потеряна ссылка в «" + Path.GetFileName(file.Target) + "».\n" + missing.First());
        if (file.ExpectedMarking != null && StampMarking(doc) != file.ExpectedMarking)
            throw new UserInputException("После открытия не совпало обозначение в штампе.\n" + file.Target);
        if (PackageDocument.IsDrawing(file.Target)) ClearFirstUse(doc, file.Target, verify:true);
        if (job.Mode == PackageMode.Copy && file.Item == null) UpdateSpecificationCodes(doc, file, job, verify:true);
        if (file.Item is not { } item) return;
        using var model = As(doc, "IKompasDocument3D1");
        using var raw = model.RequireObject("MainTopPart");
        using var part = As(raw, "IPart7");
        if (!Matches(part, item, job.Mode == PackageMode.Previous))
            throw new UserInputException("Проверьте свойства сохранённой модели.\n" + file.Target);
        if (file.RemainingParts.HasValue)
        {
            using var parts = part.RequireObject("Parts");
            if (parts.GetInt("Count") != file.RemainingParts.Value)
                throw new UserInputException("После открытия изменился состав копии «" + item.Name + "».");
            if (file.DetachedPatterns.Count != 0) CheckCopyPositions(file, parts, null);
        }
        var owner = job.Mode == PackageMode.Copy ? job.Plan!.NumberingOwner(item) : item.Owner;
        var children = owner.Children.Select(n => job.Plan![n])
            .Where(i => job.Mode != PackageMode.Copy || !i.Excluded)
            .Where(i => !i.Library && (!i.Local || i.Changed && job.Mode != PackageMode.Previous ||
                job.Mode == PackageMode.Copy && i.Body)).Distinct().ToList();
        UpdateChildren(job, item, doc, part, children, true);
    }

    private void RemoveCopyComponents(AssemblyPackage job, PackageFile file, ComDispatch doc, ComDispatch top)
    {
        // Never descend into the referenced part: it can still be the original.
        // Operate solely on insertions of the new, hidden parent document.
        if (job.Mode != PackageMode.Copy || file.Item is not { Assembly: true } ||
            !Paths.Equals(file.Target, doc.Get<string>("PathName")) || doc.GetBool("Visible") || doc.GetBool("ReadOnly") ||
            !Paths.Equals(Path.GetDirectoryName(file.Target), job.DirectoryName) || job.Map.ContainsKey(file.Target))
            throw new UserInputException("Не удалось подтвердить файл копии сборки.");
        using var parts = top.RequireObject("Parts");
        int count = parts.GetInt("Count");
        var remove = new HashSet<int>();
        foreach (var child in file.Removals)
        {
            var source = child.Item;
            var error = "Не удалось подтвердить вхождения «" + source.Description + "». Обновите состав.";
            if (child.PartIndices?.Count != child.InParent || child.InParent < 1)
                throw new UserInputException(error);
            foreach (int slot in child.PartIndices!)
            {
                if (slot < 0 || slot >= count) throw new UserInputException(error);
                using var raw = parts.RequireObject("Part", slot);
                using var part = As(raw, "IPart7");
                using var feature = As(part, "IFeature7");
                using var versions = As(part, "IEmbodimentsManager");
                string path = part.Get<string>("FileName");
                if (part.GetBool("IsLocal")) path = file.Source + "|" + path;
                if (!Paths.Equals(path, source.FileName) && !Paths.Equals(ExcludedSource(job, file, path), source.FileName))
                    throw new UserInputException(error + "\n" + path);
                if (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked") ||
                    ExportFiles.CleanMarking(part.Get<string>("Marking")) != source.Marking ||
                    !remove.Add(part.GetInt("Reference"))) throw new UserInputException(error);
                // A removed file is absent from the new directory by design.
                // Resolve this insertion in the copy just until its deletion.
                if (versions.GetInt("CurrentEmbodimentIndex") < 0 && !part.GetBool("IsLocal") &&
                    !Paths.Equals(path, source.FileName))
                {
                    part.Set("FileName", source.FileName);
                    if (!Convert.ToBoolean(part.Call("Update"))) throw new UserInputException(error);
                }
                if (versions.GetInt("CurrentEmbodimentIndex") != source.Embodiment)
                    throw new UserInputException("Не подтверждено исполнение «" + source.Description + "» в копии.");
            }
        }
        using var model = As(doc, "IKompasDocument3D");
        if (!Convert.ToBoolean(model.Call("RebuildDocument")) || parts.GetInt("Count") != count)
            throw new UserInputException("Перед исключением не удалось подтвердить состав «" + file.Item.Name + "».");
        PreserveDependentPatterns(file, top, parts, remove);
        // Removing an array seed can also remove its dependents. Re-read
        // the collection after each deletion, never re-use a shifted index.
        file.RemainingParts = count - remove.Count;
        for (int n = 0; n < parts.GetInt("Count");)
        {
            using var raw = parts.RequireObject("Part", n);
            using var part = As(raw, "IPart7");
            if (!remove.Contains(part.GetInt("Reference"))) { n++; continue; }
            using var feature = As(part, "IFeature7");
            int before = parts.GetInt("Count");
            if (!Convert.ToBoolean(feature.Call("Delete")) || parts.GetInt("Count") >= before)
                throw new UserInputException("КОМПАС не удалил вхождение из копии «" + file.Item.Name +
                    "». Проверьте массивы и зависимости.");
        }
        if (parts.GetInt("Count") != file.RemainingParts)
            throw new UserInputException("При исключении изменились другие вхождения в «" + file.Item.Name + "».");
    }

    // The axis of a component array can belong to a part being removed.
    // Dissolve only arrays with that direct dependency, never unrelated
    // patterns or arrays whose seed is itself going away.
    private void PreserveDependentPatterns(PackageFile file, ComDispatch top, ComDispatch parts, HashSet<int> remove)
    {
        file.DetachedPatterns.Clear();
        file.ExpectedPositions.Clear();
        using var container = As(top, "IModelContainer");
        using var patterns = container.RequireObject("FeaturePatterns");
        for (int i = patterns.GetInt("Count") - 1; i >= 0; i--)
        {
            using var raw = patterns.RequireObject("Item", i);
            using var pattern = As(raw, "IFeaturePattern");
            using var relations = As(raw, "IModelObject1");
            // ksRTStrong = 2
            if (!Objects(relations.GetOptional("Parents", 2)).Any(p => remove.Contains(p.GetInt("Reference")))) continue;
            var seeds = Objects(pattern.GetOptional("InitialObjects")).Select(p => p.GetInt("Reference")).ToArray();
            if (seeds.Length == 0 || seeds.All(remove.Contains)) continue;
            var components = new HashSet<int>();
            for (int n = 0; n < parts.GetInt("Count"); n++)
            {
                using var part = parts.RequireObject("Part", n);
                components.Add(part.GetInt("Reference"));
            }
            if (!seeds.All(components.Contains)) continue;
            if (file.DetachedPatterns.Count == 0) CheckCopyPositions(file, parts, remove);
            int before = patterns.GetInt("Count");
            string name = file.Item!.Name + " · " + pattern.Get<string>("Name");
            // In v23 Destroy can return false after successfully converting
            // the occurrences. Check the collection and the reopened file.
            pattern.Call("Destroy");
            if (patterns.GetInt("Count") != before - 1)
                throw new UserInputException("Не удалось сохранить вхождения зависимого массива «" + name + "».");
            file.DetachedPatterns.Add(name);
        }
    }

    private void CheckCopyPositions(PackageFile file, ComDispatch parts, HashSet<int>? removing)
    {
        var missing = file.ExpectedPositions.ToList();
        var error = "Не подтверждено положение компонентов после изменения массива в «" + file.Item!.Name + "».";
        for (int i = 0; i < parts.GetInt("Count"); i++)
        {
            using var raw = parts.RequireObject("Part", i);
            using var part = As(raw, "IPart7");
            if (removing?.Contains(part.GetInt("Reference")) == true) continue;
            using var feature = As(raw, "IFeature7");
            if (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked")) continue;
            using var versions = As(part, "IEmbodimentsManager");
            int version = versions.GetInt("CurrentEmbodimentIndex");
            string path = part.Get<string>("FileName");
            using var placement = part.RequireObject("Placement");
            if (placement.Call("GetMatrix3D") is not double[] { Length: 16 } matrix) throw new UserInputException(error);
            if (removing != null) file.ExpectedPositions.Add((path, version, matrix));
            else
            {
                int index = missing.FindIndex(p => Paths.Equals(p.Path, path) && p.Version == version &&
                    p.Placement.Zip(matrix, (x, y) => Math.Abs(x - y) < .00001).All(equal => equal));
                if (index < 0) throw new UserInputException(error + "\n" + path);
                missing.RemoveAt(index);
            }
        }
        if (missing.Count != 0) throw new UserInputException(error);
    }

    // Updating an array seed can change other insertions too. Capture their
    // original identity before touching any file reference in the open parent.
    private Dictionary<int,DesignationItem> ReplacementReferences(AssemblyPackage job, DesignationItem parent,
        ComDispatch top, CancellationToken token)
    {
        var refs=new Dictionary<int,DesignationItem>();
        var expected=job.Replacements[parent].Where(i=>!i.Local).ToArray();
        if (expected.Length==0) return refs;
        var files=expected.ToLookup(i=>i.Source.FileName,Paths);
        using var parts=top.RequireObject("Parts");
        int count=parts.GetInt("Count");
        for (int n=0; n<count; ++n)
        {
            token.ThrowIfCancellationRequested();
            using var raw=parts.RequireObject("Part",n);
            using var part=As(raw,"IPart7");
            if (part.GetBool("IsLocal")) continue;
            var candidates=files[part.Get<string>("FileName")];
            if (!candidates.Any()) continue;
            using var feature=As(part,"IFeature7");
            if (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked")) continue;
            var items=candidates.Where(i=>Matches(part,i,true)).ToArray();
            int id=part.GetInt("Reference");
            if (items.Length!=1 || refs.ContainsKey(id))
                throw new UserInputException("Не удалось подтвердить исходное вхождение в «"+parent.Name+"». Обновите состав.");
            refs.Add(id,items[0]);
        }
        foreach (var i in expected)
        {
            int planned=parent.Owner.Children.Where(n=>job.Plan![n]==i).Sum(n=>n.InParent);
            if (planned==0 || refs.Values.Count(x=>x==i)!=planned)
                throw new UserInputException("Изменилось число вхождений «"+i.Name+"» в «"+parent.Name+"». Обновите состав.");
        }
        return refs;
    }

    private void UpdateChildren(AssemblyPackage job, DesignationItem parent, ComDispatch doc, ComDispatch top,
        List<DesignationItem> children, bool verify,IReadOnlyDictionary<int,DesignationItem>? original=null)
    {
        if (children.Count == 0) return;
        var hits = children.ToDictionary(i => i, i => 0);
        void Local(ComDispatch obj, bool body)
        {
            int id = body ? obj.GetInt("BodyId") : 0;
            var found = children.Where(i => i.Local && (i.Source.Kind == ComponentKind.Body) == body &&
                (body ? i.Owner.BodyIds?.Contains(id) == true : Matches(obj, i, !verify))).ToArray();
            if (found.Length > 1) throw new UserInputException("Неоднозначные локальные компоненты в «" + parent.Name + "».");
            if (found.Length == 0) return;
            if (!Matches(obj, found[0], !verify))
                throw new UserInputException("Не совпадают свойства тела «" + found[0].Name + "». Получено «" +
                    obj.Get<string>("Marking") + " " + obj.Get<string>("Name") + "».");
            hits[found[0]]++;
            if (!verify) SetIdentity(doc, obj, found[0]);
        }
        if (children.Any(i => i.Source.Kind == ComponentKind.Body))
        {
            using var feature = As(top, "IFeature7");
            foreach (var raw in Objects(feature.GetById(2010, "ResultBodies")))
            {
                using var body = As(raw, "IBody7");
                if (body.GetBool("IsSolid")) Local(body, true);
            }
        }
        if (children.Any(i => i.Source.Kind != ComponentKind.Body))
        {
            using var first = top.RequireObject("Parts");
            var copy = !verify && job.Mode == PackageMode.Copy ? job.Files.Single(f => f.Item == parent) : null;
            int count = first.GetInt("Count");
            var seen=original==null ? null : new HashSet<int>();
            ComDispatch RefreshedParts()
            {
                using var model=As(doc,"IKompasDocument3D1");
                using var root=model.RequireObject("MainTopPart");
                using var active=As(root,"IPart7");
                using var current=active.RequireObject("Parts");
                if (current.GetInt("Count")!=count)
                    throw new UserInputException("Изменился состав «"+parent.Name+"». Проверьте вхождения.");
                return current.Retain();
            }
            bool refresh=false;
            IEnumerable<ComDispatch> Insertions()
            {
                ComDispatch? current=null;
                try
                {
                    for (int n=0; n<count; n++)
                    {
                        // Updating an insertion invalidates IParts7 in v23.
                        // Reacquire it from the document only after an edit.
                        if (refresh)
                        {
                            current?.Dispose();
                            current=null;
                            current=RefreshedParts();
                            refresh=false;
                        }
                        yield return (current ?? first).RequireObject("Part",n);
                    }
                }
                finally { current?.Dispose(); }
            }
            foreach (var insertion in Insertions())
            {
                using var raw=insertion;
                using var part = As(raw, "IPart7");
                using var feature = As(part, "IFeature7");
                if (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked")) continue;
                if (part.GetBool("IsLocal")) { Local(part,false); refresh=!verify; continue; }
                string actual = part.Get<string>("FileName");
                if (copy != null && ExcludedSource(job, copy, actual) != null) continue;
                string? resolved = copy != null &&
                    !job.Map.ContainsKey(actual) && !job.Allowed.Contains(actual) && !part.GetBool("Standard")
                    ? ResolveTarget(job, copy, actual) : null;
                DesignationItem? expectedItem=null;
                if (original!=null)
                {
                    int reference=part.GetInt("Reference");
                    if (!original.TryGetValue(reference,out expectedItem)) continue;
                    if (!seen!.Add(reference))
                        throw new UserInputException("Повторное вхождение при замене в «"+parent.Name+"». Обновите состав.");
                }
                foreach (var i in children.Where(c => !c.Local))
                {
                    if (expectedItem!=null && expectedItem!=i) continue;
                    string path = i.Source.FileName;
                    if (!job.Map.TryGetValue(path, out var dest)) dest = path;
                    bool redirected=expectedItem!=null && Paths.Equals(actual,dest);
                    if (!Paths.Equals(actual, verify ? dest : path) && !Paths.Equals(resolved, dest) && !redirected) continue;
                    // Updating the seed of an array can also redirect later
                    // occurrences. Count them once and verify the new identity.
                    if (verify || Paths.Equals(actual, dest))
                    {
                        if (!feature.GetBool("Valid") || !Matches(part, i, job.Mode == PackageMode.Previous))
                            throw new UserInputException("Проверьте заменённый компонент «" + i.Name + "». Ожидается " +
                                (job.Mode == PackageMode.Previous ? i.Original : i.Code) + ", получено " +
                                part.Get<string>("Marking") + " " + part.Get<string>("Name") +
                                (feature.GetBool("Valid") ? "" : ". В модели есть ошибки.") + "\n" + actual);
                    }
                    else
                    {
                        // The shared marking may update before the per-instance
                        // file path. Only accept that state after a known hit.
                        if (!Matches(part, i, true) && !(hits[i] > 0 && Matches(part, i, false)))
                            throw new UserInputException("Вхождение «" + i.Name + "» изменилось. Ожидается " +
                                i.Original + ", получено " + part.Get<string>("Marking") + " " +
                                part.Get<string>("Name") + "\n" + actual);
                        part.Set("FileName", dest);
                        if (!Convert.ToBoolean(part.Call("Update")))
                            throw new UserInputException("Не удалось заменить компонент «" + i.Name + "».");
                        refresh=true;
                    }
                    hits[i]++;
                    break;
                }
            }
        }
        foreach (var i in children)
        {
            int expected = parent.Owner.Children.Where(n => job.Plan![n] == i).Sum(n => n.InParent);
            if (hits[i] == 0 || hits[i] != expected)
                throw new UserInputException("Не совпадает число вхождений «" + i.Name + "» в «" + parent.Name + "».");
        }
    }

    private void ApplyReplacements(ComDispatch docs, AssemblyPackage job, CancellationToken token, bool preflight)
    {
        void WithParent(DesignationItem parent, Action? begin)
        {
            string path = parent.Source.FileName;
            using var existing = docs.GetObject("Item", path);
            using var doc = existing?.Retain() ?? OpenModelFile(docs, path, false, token);
            if (!doc.GetBool("Visible") || doc.GetBool("ReadOnly") || doc.GetBool("Changed") ||
                !Paths.Equals(doc.Get<string>("PathName"), path) || File.GetLastWriteTimeUtc(path) != parent.Source.FileTime)
                throw new UserInputException("Откройте для редактирования и проверьте сохранённый узел «" + parent.Name + "».");
            using var main = As(doc, "IKompasDocument3D1");
            using var raw = main.RequireObject("MainTopPart");
            using var top = As(raw, "IPart7");
            if (!Matches(top, parent, true)) throw new UserInputException("Сменился родительский узел.");
            var original = ReplacementReferences(job,parent,top,token);
            if (begin==null) return;
            using var model = As(doc, "IKompasDocument3D");
            bool group = model.GetBool("EnableUndo") && !model.GetBool("UndoContainer");
            begin();
            if (group) model.Set("UndoContainer", true);
            try
            {
                UpdateChildren(job, parent, doc, top, job.Replacements[parent], false,original);
                if (!Convert.ToBoolean(model.Call("RebuildDocument")))
                    throw new UserInputException("Не удалось перестроить «" + parent.Name + "».");
                using var rebuilt = main.RequireObject("MainTopPart");
                using var current = As(rebuilt,"IPart7");
                UpdateChildren(job, parent, doc, current, job.Replacements[parent], true,original);
            }
            finally { if (group) model.Set("UndoContainer", false); }
            // Deliberately leave the visible document open. The user saves it.
        }
        if (preflight)
        {
            foreach (var parent in job.Parents) { token.ThrowIfCancellationRequested(); WithParent(parent, null); }
            return;
        }
        job.ReplaceParents(token,WithParent);
    }

    private static void ConvertDrawing(ComDispatch docs, ComDispatch converter, PackageFile file, CancellationToken token)
    {
        // Pdf2d reads a file from disk. Never clear a stamp on the source
        // document, even temporarily, or save changes in a user's session.
        string scratch = Path.Combine(Path.GetTempPath(), "KDT-" + Guid.NewGuid().ToString("N") + Path.GetExtension(file.Source));
        File.Copy(file.Source, scratch, false);
        try
        {
            File.SetAttributes(scratch, FileAttributes.Normal);
            bool changed = false;
            WithPackageFile(docs, scratch, false, doc =>
            {
                changed = ClearFirstUse(doc, file.Source, verify:false);
                if (!changed) return;
                if (!Paths.Equals(doc.Get<string>("PathName"), scratch) || doc.GetBool("Visible") || doc.GetBool("ReadOnly"))
                    throw new UserInputException("Сменился временный документ.\n" + file.Source);
                doc.Call("Save");
                if (doc.GetBool("Changed") || new FileInfo(scratch).Length == 0)
                    throw new UserInputException("Не удалось подготовить документ к выгрузке.\n" + file.Source);
            });
            if (changed) WithPackageFile(docs, scratch, true, doc => ClearFirstUse(doc, file.Source, verify:true));
            token.ThrowIfCancellationRequested();
            file.Check();
            // The CAD converter does not reserve its output. Publish with a
            // no-replace move even if a competing writer arrived since Check.
            string prepared=Path.Combine(Path.GetDirectoryName(file.Target)!,Guid.NewGuid().ToString("N")+".pdf");
            try
            {
                if (Convert.ToInt32(converter.Call("Convert", changed ? scratch : file.Source, prepared, 0, false)) != 1 ||
                    !File.Exists(prepared) || new FileInfo(prepared).Length < 5)
                    throw new UserInputException("Не удалось выгрузить PDF.\n" + file.Source);
                file.PublishPdf(prepared,token);
            }
            finally { if (File.Exists(prepared)) File.Delete(prepared); }
        }
        finally
        {
            File.Delete(scratch);
            File.Delete(scratch + ".bak");
        }
    }

    private string ConvertDrawings(ComDispatch docs, AssemblyPackage job, CancellationToken token)
    {
        string bin = Legacy().Call("ksSystemPath", 5) as string ?? "";
        using var converter = application.RequireObject("Converter", Path.Combine(bin, "Pdf2d.dll"));
        var converted = new List<string>();
        foreach (var file in job.Files)
        {
            token.ThrowIfCancellationRequested();
            file.Check();
            ConvertDrawing(docs, converter, file, token);
            converted.Add(file.Target);
        }
        if (job.Pdf == PdfMode.Separate) return "Выгружено PDF · " + converted.Count + "\n" + job.DirectoryName;
        int pages = DocumentAlbum.Write(converted, job.Album, token);
        if (job.Pdf == PdfMode.Album)
            foreach (string path in converted) File.Delete(path);
        return "Документов · " + converted.Count + "   Листов в альбоме · " + pages + "\n" + job.Album;
    }
}
