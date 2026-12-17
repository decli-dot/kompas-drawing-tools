using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using static KompasDrawingTools.AssemblyPackage;
using Model = KompasDrawingTools.SupportPrivacy.Model;
using Identity = KompasDrawingTools.SupportPrivacy.Identity;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    // Work on scratch copies in an isolated session. Only the explicitly
    // requested files qualify as link targets, never their neighbours.
    internal void TransformSupport(SupportPrivacy job, IProgress<string>? progress, CancellationToken token)
    {
        if (job.Restore)
            foreach (var file in job.Models) SupportLabels.Transform(file, null, token);
        using var docs = application.RequireObject("Documents");
        var finished = new HashSet<Model>();
        var visiting = new HashSet<Model>();
        // SaveAs drops attachments to drawing/specification documents. These
        // never enter the job. A retained attachment fails the post-save audit.
        bool IsAttachment(string name) => name.EndsWith(".cdw", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".spw", StringComparison.OrdinalIgnoreCase);
        // Resolve all assembly dependencies before writing even the first
        // disposable file. Some are used only by an inactive embodiment.
        var contextsToResolve = new List<(Model Owner, string Path)>();
        foreach (var file in job.Models.OrderByDescending(m => m.Input.Source.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase)))
        {
            token.ThrowIfCancellationRequested();
            WithPackageFile(docs, file.Seed, true, doc =>
            {
                using var api = As(doc, "IKompasDocument1");
                if (job.Restore && file.Identities.Count > 1 && file.Identities[0].Key == null)
                {
                    // Restoring a linked elbow rebuilds the tube body names
                    // automatically. Validate them before changing any paths.
                    using var model = As(doc, "IKompasDocument3D");
                    using var top = model.RequireObject("TopPart");
                    using var feature = As(top, "IFeature7");
                    int bodies = 0;
                    foreach (var item in Objects(feature.GetById(2010, "ResultBodies")))
                    {
                        using var body = As(item, "IBody7");
                        int bodyId = body.GetInt("BodyId");
                        var saved = file.Identities.Skip(1).SingleOrDefault(i => i.Body == bodyId);
                        if (saved == null) continue;
                        CheckIdentity(body, saved, false);
                        bodies++;
                    }
                    if (bodies != file.Identities.Count - 1) throw new UserInputException("Не подтверждены все тела модели.");
                }
                var unavailable = new HashSet<string>(Paths);
                foreach (var link in ExternalPaths(api, true))
                    if (!IsAttachment(link.Path))
                    {
                        if (link.Context)
                        {
                            contextsToResolve.Add((file, link.Path));
                            continue;
                        }
                        try { file.Dependencies.Add(job.Resolve(file, link.Path)); }
                        catch (UserInputException) when (SupportModels.IsModel(link.Path))
                        {
                            unavailable.Add(Path.GetFileName(link.Path));
                        }
                    }
                if (unavailable.Count != 0)
                    throw new UserInputException("В модели «" + Path.GetFileName(file.Input.Source) +
                        "» не сопоставлены файлы (" + unavailable.Count + "). Проверьте связи всех исполнений.\n" +
                        string.Join("\n", unavailable.OrderBy(x => x).Take(10)));
                if (!job.Restore && file.Dependencies.Count != 0)
                {
                    using var model = As(doc, "IKompasDocument3D");
                    using var root = model.RequireObject("TopPart");
                    using var parts = root.RequireObject("Parts");
                    for (int i = 0; i < parts.GetInt("Count"); i++)
                    {
                        using var raw = parts.RequireObject("Part", i);
                        using var part = As(raw, "IPart7");
                        if (part.GetBool("IsLocal")) continue;
                        var target = job.Resolve(file, part.Get<string>("FileName"));
                        file.OriginalInstances.Add(i, (target, part.Get<string>("Marking").Trim(), part.Get<string>("Name")));
                    }
                }
            });
        }
        foreach (var link in contextsToResolve)
            link.Owner.Contexts.Add(job.Resolve(link.Owner, link.Path, true));

        void Visit(Model file)
        {
            token.ThrowIfCancellationRequested();
            if (finished.Contains(file)) return;
            if (!visiting.Add(file) || visiting.Count > 128)
                throw new UserInputException("В моделях есть циклическая или слишком глубокая ссылка.");
            foreach (var child in file.Dependencies.OrderBy(m => m.Input.Source, Paths)) Visit(child);
            progress?.Report((job.Restore ? "Восстановление" : "Замена обозначений") + $" · {finished.Count + 1} из {job.Models.Count}");
            token.ThrowIfCancellationRequested();
            WithPackageFile(docs, file.Seed, false, doc =>
            {
                using var api = As(doc, "IKompasDocument1");
                foreach (var link in ExternalPaths(api, true).OrderByDescending(l =>
                    l.Path.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase)).ToArray())
                {
                    if (IsAttachment(link.Path)) continue;
                    var target = job.Resolve(file, link.Path, link.Context);
                    if (!link.Context && !finished.Contains(target))
                        throw new UserInputException("Не обработана зависимость " + target.Alias + ".");
                    if (Convert.ToBoolean(api.Call("ReplaceExternalFilesNames", false,
                        link.Path, link.Context ? @".\" + Path.GetFileName(target.Output) : target.Output))) continue;
                    // Changing an assembly link may already replace its nested
                    // paths. Require the expected targets on disk after SaveAs.
                    if (file.Dependencies.Any(m => m.Dependencies.Contains(target) || m.Contexts.Contains(target)) ||
                        ExternalPaths(api, true).Any(l => Paths.Equals(FullLink(file.Seed, l.Path), target.Output)) ||
                        link.Context && target == file) continue;
                    throw new UserInputException("Не удалось обновить связь «" + Path.GetFileName(link.Path) + "» в " + file.Alias + ".");
                }
                // The live component object can still represent a missing old
                // reference until this private seed is closed and loaded again.
                if (file.Dependencies.Count + file.Contexts.Count > 0)
                {
                    if (doc.GetBool("Visible") || doc.GetBool("ReadOnly") || !Paths.Equals(doc.Get<string>("PathName"),file.Seed))
                        throw new UserInputException("Не подтверждена временная модель.");
                    doc.Call("Save");
                }
            });
            WithPackageFile(docs, file.Seed, false, doc =>
            {
                using var model = As(doc, "IKompasDocument3D");
                if (file.Dependencies.Count != 0 && !Convert.ToBoolean(model.Call("RebuildDocument")))
                    throw new UserInputException("Не удалось перестроить связи в копии.");
                XDocument? xml = null;
                if (!job.Restore)
                {
                    // A stale drawing path survives SetPropertyValue(4/5) and SaveAs.
                    // Clear the format source on the copy before changing identities.
                    using var product = As(doc, "IProductDataManager");
                    string meta = product.Get<string>("MetaProductInfo");
                    xml = XDocument.Parse(meta, LoadOptions.PreserveWhitespace);
                    bool changed = false;
                    foreach (var p in xml.Descendants("property").Where(p => (string?)p.Attribute("id") == "additionalDelimiter"))
                    {
                        string value = (string?)p.Attribute("value") ?? "";
                        if (value.Length <= 3 && !value.Contains("\\")) continue;
                        p.SetAttributeValue("value", "");
                        changed = true;
                    }
                    foreach (var a in xml.Descendants().Attributes("formatSourceDocument"))
                    {
                        a.Value = "";
                        changed = true;
                    }
                    foreach (var d in xml.Descendants("document").Where(d => d.Parent != null).ToArray())
                    {
                        if (!d.Elements("property").Any(p => (string?)p.Attribute("id") == "fullFileName" &&
                            IsAttachment((string?)p.Attribute("value") ?? ""))) continue;
                        d.Remove();
                        changed = true;
                    }
                    if (changed) product.Set("MetaProductInfo", xml.ToString(SaveOptions.DisableFormatting));
                }
                using var current = model.RequireObject("TopPart");
                using var instances = current.RequireObject("Parts");
                for (int i = 0; i < instances.GetInt("Count"); i++)
                {
                    token.ThrowIfCancellationRequested();
                    using var item = instances.RequireObject("Part", i);
                    using var part = As(item, "IPart7");
                    if (part.GetBool("IsLocal"))
                    {
                        TransformLocal(doc, part, file, i, job.Restore, false);
                        continue;
                    }
                    var child = job.Resolve(file, part.Get<string>("FileName"));
                    if (!file.Dependencies.Contains(child)) throw new UserInputException("Не удалось сопоставить модель " +
                        child.Alias + " в " + file.Alias + ".");
                    using var version = As(part, "IEmbodimentsManager");
                    int index = version.GetInt("CurrentEmbodimentIndex");
                    if (index < 0 || index >= child.Versions.Count)
                        throw new UserInputException("Неверное исполнение вхождения " + child.Alias + " (" + index +
                            " из " + child.Versions.Count + ", загрузка " + part.GetInt("LoadState") + ").");
                    var identity = InstanceIdentity(file, child, i, index, job.Restore);
                    file.Occurrences.Add((child, index, identity));
                    if (part.Get<string>("Marking").Trim() == identity.Code && part.Get<string>("Name") == identity.Title)
                        continue;
                    using var keeper = As(part, "IPropertyKeeper");
                    using var manager = As(application, "IPropertyMng");
                    using var marking = Property(manager, doc, 4d);
                    using var title = Property(manager, doc, 5d);
                    keeper.Call("SetPropertyValue", marking, identity.RestoreValue, false);
                    if (!identity.KeepTitle)
                        keeper.Call("SetPropertyValue", title, identity.Title, false);
                }
                TransformIdentities(doc, model, file, job.Restore, false, token);
                if (xml != null && file.Identities[0].Key == null)
                    file.Identities[0].StructuredCode = SupportPrivacy.StructuredMarking(xml, file.Identities[0].Code);
                RefreshSupportSpecification(doc, token);
                token.ThrowIfCancellationRequested();
                if (doc.GetBool("Visible") || doc.GetBool("ReadOnly") || File.Exists(file.Output) ||
                    !Paths.Equals(doc.Get<string>("PathName"), file.Seed) ||
                    !Paths.Equals(Path.GetDirectoryName(file.Output), job.Folder))
                    throw new UserInputException("Не подтверждена папка копий.");
                doc.Call("SaveAs", file.Output);
                if (!Paths.Equals(doc.Get<string>("PathName"), file.Output) || !File.Exists(file.Output) ||
                    new FileInfo(file.Output).Length == 0) throw new UserInputException("КОМПАС не сохранил копию «" + Path.GetFileName(file.Output) + "».");
            });
            token.ThrowIfCancellationRequested();
            // v23 constructs an embedded resource key from the owner's marking
            // on open. SaveAs still uses the old key even after SetPropertyValue.
            // Refresh only this job's new copy, before a parent caches its paths.
            if (file.Locals.Count != 0)
                WithPackageFile(docs, file.Output, false, copy => copy.Call("Save"));
            Verify(file);
            file.Input.Verify();
            visiting.Remove(file);
            finished.Add(file);
        }
        void Verify(Model file)
        {
            file.Versions.Clear();
            WithPackageFile(docs, file.Output, true, doc =>
            {
                using var api = As(doc, "IKompasDocument1");
                var actual = new HashSet<string>(ExternalPaths(api, true).Select(l => FullLink(file.Output, l.Path)), Paths);
                // KOMPAS may report nested references only after it has
                // resolved a previously missing immediate subassembly.
                var allowed = new HashSet<string>(Paths);
                void Allow(Model dependency)
                {
                    if (allowed.Add(dependency.Output))
                        foreach (var link in dependency.Dependencies) Allow(link);
                }
                Allow(file);
                var contexts = job.Models.Where(m => allowed.Contains(m.Output)).SelectMany(m => m.Contexts)
                    .Select(m => m.Output).ToArray();
                allowed.Remove(file.Output);
                allowed.UnionWith(contexts);
                if (!actual.IsSubsetOf(allowed) || !actual.IsSupersetOf(file.Dependencies.Select(m => m.Output)))
                    throw new UserInputException("Не подтверждены ссылки " + file.Alias + " · " +
                        string.Join(", ",actual.Except(allowed,Paths).Select(Path.GetFileName).Take(3)) +
                        " · отсутствуют " + string.Join(", ",file.Dependencies.Select(m=>m.Output).Except(actual,Paths).Select(Path.GetFileName).Take(3)));
                using var model = As(doc, "IKompasDocument3D");
                TransformIdentities(doc, model, file, job.Restore, true, token);
                var original = file.Identities[0];
                if (job.Restore && original.Key == null && original.StructuredCode != null)
                {
                    using var product = As(doc, "IProductDataManager");
                    var xml = XDocument.Parse(product.Get<string>("MetaProductInfo"));
                    if (!SupportPrivacy.SameMarking(SupportPrivacy.StructuredMarking(xml, original.Code), original.StructuredCode))
                        throw new UserInputException("КОМПАС не подтвердил поля обозначения после восстановления.");
                }
                using var top = model.RequireObject("TopPart");
                using var children = top.RequireObject("Parts");
                var remaining = file.Occurrences.ToList();
                int locals = 0;
                for (int i = 0; i < children.GetInt("Count"); i++)
                {
                    using var raw = children.RequireObject("Part", i);
                    using var part = As(raw, "IPart7");
                    if (part.GetBool("IsLocal"))
                    {
                        TransformLocal(doc, part, file, i, job.Restore, true);
                        locals++;
                        continue;
                    }
                    string path = part.Get<string>("FileName");
                    var child = file.Dependencies.SingleOrDefault(m => Paths.Equals(m.Output, path));
                    if (child == null || part.GetInt("LoadState") != 0)
                        throw new UserInputException("Есть неподтверждённый компонент в " + file.Alias + ". Передача остановлена.");
                    using var version = As(part, "IEmbodimentsManager");
                    int index = version.GetInt("CurrentEmbodimentIndex");
                    var expected = remaining.FindIndex(x => x.Target == child && x.Index == index);
                    if (expected < 0) throw new UserInputException("В копии изменилось исполнение " + child.Alias + ".");
                    CheckIdentity(part, remaining[expected].Expected, true);
                    remaining.RemoveAt(expected);
                }
                if (remaining.Count != 0 || locals != file.Locals.Count)
                    throw new UserInputException("В копии изменился состав вхождений.");
            });
        }
        foreach (var file in job.Models) Visit(file);
        if (!job.Restore)
        {
            progress?.Report("Проверка подписей в истории построения");
            var audit = new SupportAudit(job.Models);
            foreach (var file in job.Models)
            {
                token.ThrowIfCancellationRequested();
                try { SupportLabels.Transform(file, audit, token); }
                catch (UserInputException ex) { throw new UserInputException(file.Alias + " · " + ex.Message); }
            }
            foreach (var file in job.Models.Where(m => m.Labels.Count != 0))
                Verify(file);
        }
    }

    private static Identity InstanceIdentity(Model file, Model child, int part, int version, bool restore)
    {
        var basis = child.Versions[version];
        string key = "@" + Path.GetFileName(restore ? child.Input.Source : child.Output) + "/" + version;
        if (restore)
        {
            var item = file.Overrides.SingleOrDefault(x => x.Body == part);
            if (item == null) return basis;
            if (item.Key != key) throw new UserInputException("Изменилось исполнение компонента с собственным именем.");
            if (item.Code == basis.Code) item.StructuredCode = basis.StructuredCode;
            return item;
        }
        if (!file.OriginalInstances.TryGetValue(part, out var row) || row.Target != child)
            throw new UserInputException("Не подтверждён порядок компонентов " + file.Alias + ".");
        var original = child.Identities.First(x => x.Body == 0 && x.Alias == basis.Code && x.Label == basis.Title);
        if (row.Title == original.Title && row.Code == original.Code) return basis;

        // A single library model can represent multiple catalogue positions.
        // Preserve the grouping in the copy and the actual per-instance names
        // in the encrypted map. The native embodiment index is independent.
        string label = basis.Title;
        if (row.Title != original.Title)
            label = basis.KeepTitle ? row.Title :
                file.Overrides.FirstOrDefault(x => x.Key == key && x.Title == row.Title && x.Code == row.Code)?.Label ??
                "Позиция " + file.Alias + "-" + part.ToString("0000");
        file.Overrides.Add(new Identity { Key = key, Body = part, Title = row.Title, Code = row.Code,
            KeepTitle = basis.KeepTitle, Alias = basis.Code, Label = label });
        return new Identity { Code = basis.Code, Title = label, KeepTitle = basis.KeepTitle, Alias = basis.Alias };
    }

    private void TransformLocal(ComDispatch doc, ComDispatch part, Model file, int index, bool restore, bool verify)
    {
        using var manager = As(application, "IPropertyMng");
        using var format = Property(manager, doc, 1d);
        using var keeper = As(part, "IPropertyKeeper");
        bool keep = ReadProperty(keeper, format).Equals("БЧ", StringComparison.OrdinalIgnoreCase);
        Identity id;
        if (!restore && !verify)
        {
            string alias = file.Alias + "-L" + index.ToString("0000");
            string name = part.Get<string>("Name");
            id = new Identity { Body = index, Code = part.Get<string>("Marking").Trim(), Title = name,
                Alias = alias, KeepTitle = keep, Label = keep ? name : "Элемент " + alias };
            file.Locals.Add(id);
        }
        else
        {
            id = file.Locals.SingleOrDefault(i => i.Body == index) ??
                throw new UserInputException("Изменился состав локальных компонентов.");
            if (id.KeepTitle != keep || part.GetInt("LoadState") != 0)
                throw new UserInputException("Не подтверждён локальный компонент.");
        }
        if (verify) { CheckIdentity(part, id, restore); return; }
        if (restore) CheckIdentity(part, id, false);
        using var number = Property(manager, doc, 4d);
        using var title = Property(manager, doc, 5d);
        if (!Convert.ToBoolean(keeper.Call("SetPropertyValue", number, restore ? id.RestoreValue : id.Alias, false)) ||
            !keep && !Convert.ToBoolean(keeper.Call("SetPropertyValue", title, restore ? id.Title : id.Label, false)))
            throw new UserInputException("Не удалось изменить свойства локальной детали.");
        part.Call("Update");
    }

    // v23 lazily refreshes the embedded specification. SaveAs alone can
    // serialize designations cached before the model was last renumbered.
    private static void RefreshSupportSpecification(ComDispatch doc, CancellationToken token)
    {
        using var descriptions = doc.RequireObject("SpecificationDescriptions");
        for (int d = 0; d < descriptions.GetInt("Count"); d++)
        {
            using var description = descriptions.RequireObject("Item", d);
            using var rows = description.RequireObject("BaseObjects");
            int count = rows.GetInt("Count");
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                using var row = rows.RequireObject("Item", i);
                using var columns = row.RequireObject("Columns");
                for (int j = 0; j < columns.GetInt("Count"); j++)
                {
                    using var column = columns.RequireObject("Item", j);
                    if (column.GetInt("ColumnType") is not (4 or 5)) continue;
                    using var text = column.GetObject("Text");
                    _ = text?.Get<string>("Str");
                }
            }
        }
    }

    private static void CheckIdentity(ComDispatch obj, Identity identity, bool restore)
    {
        string code = ExportFiles.CleanMarking(obj.Get<string>("Marking"));
        string name = obj.Get<string>("Name");
        string expected = ExportFiles.CleanMarking(restore ? identity.Code : identity.Alias);
        if (code != expected || name != (restore ? identity.Title : identity.Label))
            throw new UserInputException("КОМПАС не подтвердил " + (code != expected ? "обозначение" : "наименование") +
                " в копии " + identity.Alias + (restore ? " после восстановления." : " при проверке копии."));
    }

    private void TransformIdentities(ComDispatch doc, ComDispatch model, Model file, bool restore, bool verify, CancellationToken token)
    {
        using var manager = As(application, "IPropertyMng");
        using var format = Property(manager, doc, 1d);
        using var number = Property(manager, doc, 4d);
        using var title = Property(manager, doc, 5d);
        using var raw = model.RequireObject("TopPart");
        using var top = As(raw, "IPart7");
        using var versions = As(top, "IEmbodimentsManager");
        int versionCount = versions.GetInt("EmbodimentCount");
        if (!verify) file.Current = versions.GetInt("CurrentEmbodimentIndex");
        else if (file.Current != versions.GetInt("CurrentEmbodimentIndex"))
            throw new UserInputException("Изменилось активное исполнение модели " + file.Alias + ".");
        if (versionCount > 1 || file.Identities.Any(i => i.Key != null))
        {
            using var product = As(doc, "IProductDataManager");
            var meta = XDocument.Parse(product.Get<string>("MetaProductInfo"), LoadOptions.PreserveWhitespace);
            SupportPrivacy.TransformVersions(meta, file, versionCount, restore, verify);
            if (!verify)
            {
                product.Set("MetaProductInfo", meta.ToString(SaveOptions.DisableFormatting));
                // v23 caches the sheet variables (including their qualified
                // names) separately for each embodiment. Refresh each one
                // on the private copy and finish on the original selection.
                for (int step = 1; step <= versionCount; step++)
                {
                    token.ThrowIfCancellationRequested();
                    int index = (file.Current + step) % versionCount;
                    if (!Convert.ToBoolean(versions.Call("SetCurrentEmbodiment", index)) ||
                        versions.GetInt("CurrentEmbodimentIndex") != index)
                        throw new UserInputException("Не удалось загрузить исполнение " + index + " модели " + file.Alias + ".");
                    model.Call("RebuildDocument");
                    RefreshSupportSpecification(doc, token);
                }
            }
            else
            {
                for (int i = 0; i < versionCount; i++)
                {
                    using var e = versions.RequireObject("Embodiment", i);
                    string code = ((string?)versions.Call("GetEmbodimentMarking", i, 15, false) ?? "").Trim();
                    string titleText = e.Get<string>("Name");
                    var source = file.Identities.FirstOrDefault(x => x.Body == 0 &&
                        (restore ? x.Code : x.Alias) == code && (restore ? x.Title : x.Label) == titleText) ??
                        throw new UserInputException("Не подтверждено исполнение " + i + " модели " + file.Alias + ".");
                    file.Versions.Add(new Identity { Code = code, Title = titleText, Alias = file.Alias,
                        KeepTitle = source.KeepTitle, StructuredCode = (string?)versions.Call("GetEmbodimentMarking", i, 15, true) });
                }
            }
            return;
        }
        using var feature = As(top, "IFeature7");
        if (restore && !verify) CheckIdentity(top, file.Identities[0], false);
        int seen = 0;
        void Transform(ComDispatch obj, bool body)
        {
            token.ThrowIfCancellationRequested();
            using var keeper = As(obj, "IPropertyKeeper");
            bool keep = ReadProperty(keeper, format).Equals("БЧ", StringComparison.OrdinalIgnoreCase);
            string code = obj.Get<string>("Marking").Trim();
            string name = obj.Get<string>("Name");
            int id = body ? obj.GetInt("BodyId") : 0;
            // Unnumbered result geometry inside an ordinary part is not an
            // independent specification position. Preserve its feature names.
            if (body && code == "" && !keep &&
                (file.Input.Source.EndsWith(".m3d", StringComparison.OrdinalIgnoreCase) ||
                System.Text.RegularExpressions.Regex.IsMatch(name, @"^Тело( [0-9]+)?$"))) return;
            Identity identity;
            if (!restore && !verify)
            {
                string alias = file.Alias + (body ? "-B" + seen.ToString("0000") : "");
                // Array instances can share the source body's properties.
                // Writing the first instance also updates all of its copies.
                var source = body ? file.Identities.Skip(1).FirstOrDefault(i => i.Alias == code && i.Label == name) : null;
                if (source != null)
                {
                    code = source.Code;
                    name = source.Title;
                    alias = source.Alias;
                }
                else if (body && code.Length != 0)
                    alias = file.Identities.Skip(1).FirstOrDefault(i => i.Code == code && i.Title == name &&
                        i.KeepTitle == keep)?.Alias ?? alias;
                identity = new Identity { Body = id, Code = code, Title = name, Alias = alias,
                    Label = keep ? name : (body ? "Элемент " : "Модель ") + alias, KeepTitle = keep };
                file.Identities.Add(identity);
            }
            else
            {
                identity = body ? file.Identities.Skip(1).SingleOrDefault(i => i.Body == id) ??
                    throw new UserInputException("В копии изменился состав тел.") : file.Identities.First();
                if (identity.KeepTitle != keep) throw new UserInputException("В копии изменился признак БЧ.");
            }
            seen++;
            if (verify) { CheckIdentity(obj, identity, restore); return; }
            if (restore && body && code == identity.Code && name == identity.Title &&
                file.Identities.Any(i => i != identity && i.Alias == identity.Alias)) return;
            if (!Convert.ToBoolean(keeper.Call("SetPropertyValue", number, restore ? identity.RestoreValue : identity.Alias, false)) ||
                !keep && !Convert.ToBoolean(keeper.Call("SetPropertyValue", title, restore ? identity.Title : identity.Label, false)))
                throw new UserInputException("Не удалось записать свойства копии.");
            if (body) obj.Call("Update");
        }
        Transform(top, false);
        foreach (var item in Objects(feature.GetById(2010, "ResultBodies")))
        {
            using var body = As(item, "IBody7");
            Transform(body, true);
        }
        if (seen != file.Identities.Count) throw new UserInputException("КОМПАС не подтвердил состав тел в копии.");
        if (verify)
        {
            var id = file.Identities[0];
            file.Versions.Add(restore ? id : new Identity { Code = id.Alias, Title = id.Label, Alias = id.Alias, KeepTitle = id.KeepTitle });
        }
    }
}
