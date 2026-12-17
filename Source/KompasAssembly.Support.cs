using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Xml.Linq;
using static KompasDrawingTools.AssemblyPackage;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    // Deleting an array seed in KOMPAS also deletes its dependent occurrences.
    // Instead create a clean, single-embodiment diagnostic assembly bottom up.
    // The only document on which we call SaveAs is a new hidden document.
    internal SupportSubset PrepareSubset(SupportSelection selection, IProgress<string>? progress, CancellationToken token)
    {
        CheckSupportSources(selection, token);
        var result = new SupportSubset(selection);
        try
        {
            progress?.Report("Открытие сохранённых моделей в отдельном КОМПАСе");
            WithSupportSession(cad => cad.BuildSubset(result, progress, token));
            CheckSupportSources(selection, token);
            result.Finish(token);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    internal void CheckSupportSources(SupportSelection selection, CancellationToken token)
    {
        using var docs = application.RequireObject("Documents");
        using var root = LoadedProduct(docs, selection.Tree);
        var modified = ModifiedFiles(docs, token);
        bool diskOnly = selection.Tree.Complete.ReadOnlyAtInspection && root.GetBool("ReadOnly");
        foreach (var node in selection.Included)
        {
            token.ThrowIfCancellationRequested();
            if (node.Item.Kind == ComponentKind.Body) continue;
            if ((node.Item.SourceChanged || modified.Contains(node.Item.FileName)) &&
                !(node.Parent == null && diskOnly))
                throw new AssemblySourceException("Есть несохранённые изменения. Проверьте модель и обновите состав.");
            CheckSource(null, node.Item);
        }
    }

    private void BuildSubset(SupportSubset result, IProgress<string>? progress, CancellationToken token)
    {
        using var docs = application.RequireObject("Documents");
        var built = new HashSet<string>(Paths);
        var files = result.Documents.ToArray();
        int index = 0;
        foreach (var node in files)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report($"Подготовка копий · {++index} из {files.Length}");
            if (!built.Add(result.Target(node))) continue;
            if (result.Selection.Selected.Contains(node)) result.CopyPart(node);
            else WriteSubsetDocument(docs, result, node, token);
        }
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")]
    private static extern uint SupportProcessId(IntPtr handle, out uint pid);

    // This session reads saved models only, even when opening an A3D makes
    // KOMPAS set Changed on the user's read-only document. Never close, save
    // or change the visibility of an existing instance.
    internal static void WithSupportSession(Action<KompasAssembly> work)
    {
        var existing = new HashSet<int>();
        foreach (var process in System.Diagnostics.Process.GetProcessesByName("KOMPAS"))
            using (process) existing.Add(process.Id);
        var type = Type.GetTypeFromProgID("KOMPAS.Application.5") ??
            throw new UserInputException("Для работы с копиями нужен КОМПАС-3D v23.");
        var raw = Activator.CreateInstance(type)!;
        try
        {
            using var api = ComDispatch.FromRuntimeObject(raw);
            using var cad = new KompasAssembly(api);
            var app = cad.application;
            using var docs = app.RequireObject("Documents");
            if (SupportProcessId(new IntPtr(app.GetInt("MainWindowHandle")), out uint pid) == 0 ||
                pid == 0 || existing.Contains((int)pid) || app.GetBool("Visible") || docs.GetInt("Count") != 0)
                throw new UserInputException("Не удалось запустить отдельный КОМПАС для копий.");
            try
            {
                app.Set("HideMessage", 2);
                work(cad);
            }
            finally
            {
                if (!app.GetBool("Visible") && docs.GetInt("Count") == 0) app.Call("Quit");
            }
        }
        finally { Marshal.ReleaseComObject(raw); }
    }

    private static void RequireSubset(bool ok, ComponentNode node, string reason)
    {
        if (!ok) throw new UserInputException(reason + " · " + node.Item.Description);
    }

    private void WriteSubsetDocument(ComDispatch docs, SupportSubset subset, ComponentNode node, CancellationToken token)
    {
        var row = node.Item;
        string path = subset.Target(node);
        int type = row.Kind == ComponentKind.Part ? PartType : AssemblyType;
        var children = node.Children.Where(subset.Selection.Included.Contains).ToArray();
        var bodies = children.Where(n => n.Item.Kind == ComponentKind.Body).ToArray();
        var links = new List<(string File, int Version, double[] Placement)>();
        var solids = new Dictionary<int, ComponentNode>();
        void Build(ComDispatch source)
        {
            token.ThrowIfCancellationRequested();
            RequireSubset(Paths.Equals(source.Get<string>("PathName"), row.FileName) &&
                source.GetInt("DocumentType") == type, node, "Не удалось подтвердить исходную модель");
            using var src = As(source, "IKompasDocument3D");
            using var original = src.RequireObject("TopPart");
            using var versions = As(original, "IEmbodimentsManager");
            RequireSubset(versions.GetInt("CurrentEmbodimentIndex") == row.Embodiment,
                node, "В файле активно другое исполнение");
            using var created = docs.Call("Add", type, false) as ComDispatch ??
                throw new UserInputException("КОМПАС не создал временный документ.");
            try
            {
                RequireSubset(!created.GetBool("Visible") && !created.IsSameObject(source) &&
                    string.IsNullOrEmpty(created.Get<string>("PathName")), node, "Документ не пуст");
                using var model = As(created, "IKompasDocument3D");
                using var raw = model.RequireObject("TopPart");
                using var output = As(raw, "IPart7");
                CopySupportFields(source, original, created, output, false);
                if (bodies.Length != 0)
                    CopySupportBodies(source, src, original, created, output, bodies, solids, token);

                using var initial = original.RequireObject("Parts");
                using var components = output.RequireObject("Parts");
                var used = new HashSet<int>();
                foreach (var child in children.Where(n => n.Item.Kind != ComponentKind.Body))
                {
                    RequireSubset(child.PartIndices?.Count == child.InParent && child.InParent > 0,
                        child, "Не удалось сопоставить вхождения");
                    foreach (int index in child.PartIndices!.OrderBy(i => i))
                    {
                        token.ThrowIfCancellationRequested();
                        RequireSubset(used.Add(index) && index >= 0 && index < initial.GetInt("Count"),
                            child, "Неверный индекс вхождения");
                        using var old = initial.RequireObject("Part", index);
                        using var oldPart = As(old, "IPart7");
                        using var oldFeature = As(old, "IFeature7");
                        using var originalVersion = As(old, "IEmbodimentsManager");
                        RequireSubset(!oldFeature.GetBool("Excluded") && !oldFeature.GetBool("IsRollBacked") &&
                            Paths.Equals(oldPart.Get<string>("FileName"), child.Item.FileName) &&
                            originalVersion.GetInt("CurrentEmbodimentIndex") == child.Item.Embodiment &&
                            ExportFiles.CleanMarking(oldPart.Get<string>("Marking").Trim()) == child.Item.Marking,
                            child, "Вхождение изменилось. Обновите состав");
                        var matrix = SupportPlacement(oldPart, child);
                        string target = subset.Target(child);
                        int version = subset.Selection.Selected.Contains(child) ? child.Item.Embodiment : 0;
                        using var added = components.Call("AddFromFile", target, true, true) as ComDispatch ??
                            throw new UserInputException("Не удалось вставить копию «" + child.Item.Description + "».");
                        using var part = As(added, "IPart7");
                        using var manager = As(part, "IEmbodimentsManager");
                        if (manager.GetInt("CurrentEmbodimentIndex") != version)
                        {
                            // SetCurrentEmbodiment changes the displayed variant. Commit it
                            // on this occurrence before setting its placement and saving.
                            RequireSubset(Convert.ToBoolean(manager.Call("SetCurrentEmbodiment", version)) &&
                                Convert.ToBoolean(part.Call("Update")) && manager.GetInt("CurrentEmbodimentIndex") == version,
                                child, "Не удалось сохранить исполнение детали");
                        }
                        using var position = part.RequireObject("Placement");
                        RequireSubset(Convert.ToBoolean(position.Call("InitByMatrix3D", matrix)),
                            child, "Не удалось восстановить положение");
                        // v23 can return false for a fixed component even when the matrix
                        // is saved. Compare the actual coordinates after reopening.
                        part.Call("UpdatePlacement", true);
                        links.Add((target, version, matrix));
                    }
                }
                token.ThrowIfCancellationRequested();
                RequireSubset(Convert.ToBoolean(model.Call("RebuildDocument")), node, "Копия не перестроена");
                RequireSubset(!created.GetBool("Visible") && !File.Exists(path) &&
                    Paths.Equals(Path.GetDirectoryName(path), subset.DirectoryPath), node, "Не удалось проверить папку копии");
                created.Call("SaveAs", path);
                RequireSubset(Paths.Equals(created.Get<string>("PathName"), path) &&
                    File.Exists(path) && new FileInfo(path).Length > 0, node, "КОМПАС не сохранил копию");
            }
            finally { created.Call("Close", 0); }
        }

        using var open = docs.GetObject("Item", row.FileName);
        if (open != null) Build(open);
        else WithPackageFile(docs, row.FileName, true, Build);

        // Re-open every generated level. A missing or extra occurrence or BЧ
        // invalidates the entire selection, even if SaveAs reported success.
        token.ThrowIfCancellationRequested();
        WithPackageFile(docs, path, true, saved =>
        {
            using var model = As(saved, "IKompasDocument3D");
            using var raw = model.RequireObject("TopPart");
            using var top = As(raw, "IPart7");
            using var parts = top.RequireObject("Parts");
            using var feature = As(top, "IFeature7");
            RequireSubset(parts.GetInt("Count") == links.Count, node, "Изменилось число компонентов");
            for (int i = 0; i < parts.GetInt("Count"); i++)
            {
                token.ThrowIfCancellationRequested();
                using var component = parts.RequireObject("Part", i);
                using var part = As(component, "IPart7");
                using var manager = As(component, "IEmbodimentsManager");
                var placement = SupportPlacement(part, node);
                int match = links.FindIndex(l => Paths.Equals(l.File, part.Get<string>("FileName")) &&
                    manager.GetInt("CurrentEmbodimentIndex") == l.Version &&
                    l.Placement.Zip(placement, (a, b) => Math.Abs(a-b) < .00001).All(b => b));
                RequireSubset(match >= 0 && part.GetInt("LoadState") == 0, node,
                    "В копии нарушена ссылка, исполнение или положение детали");
                links.RemoveAt(match);
            }
            using var properties = As(application, "IPropertyMng");
            using var format = Property(properties, saved, 1d);
            foreach (var obj in Objects(feature.GetById(2010, "ResultBodies")))
            {
                using var body = As(obj, "IBody7");
                int id = body.GetInt("BodyId");
                if (!solids.TryGetValue(id, out var expected))
                    throw new UserInputException("В копии обнаружено лишнее тело. Передача отменена.");
                using var keeper = As(body, "IPropertyKeeper");
                RequireSubset(body.GetBool("IsSolid") &&
                    ExportFiles.CleanMarking(body.Get<string>("Marking").Trim()) == expected.Item.Marking &&
                    body.Get<string>("Name").Trim() == expected.Item.BodyName &&
                    (!expected.Item.NoDrawing || ReadProperty(keeper, format) == "БЧ"),
                    expected, "Не удалось подтвердить свойства тела");
                solids.Remove(id);
            }
            RequireSubset(solids.Count == 0, node, "В копии потеряно тело");
        });
    }

    private static double[] SupportPlacement(ComDispatch part, ComponentNode node)
    {
        using var placement = part.RequireObject("Placement");
        if (placement.Call("GetMatrix3D") is double[] { Length: 16 } matrix &&
            matrix.All(x => !double.IsNaN(x) && !double.IsInfinity(x))) return matrix;
        throw new UserInputException("Нет координат компонента «" + node.Item.Description + "».");
    }

    private void CopySupportBodies(ComDispatch source, ComDispatch src, ComDispatch original, ComDispatch created,
        ComDispatch output, ComponentNode[] bodies, Dictionary<int, ComponentNode> solids, CancellationToken token)
    {
        using var feature = As(original, "IFeature7");
        using var container = As(output, "IModelContainer");
        using var copies = container.RequireObject("CopiesGeometry");
        using var results = As(output, "IFeature7");
        var wanted = new Dictionary<int, ComponentNode>();
        foreach (var n in bodies)
        {
            RequireSubset(n.BodyIds?.Count == n.InParent && n.InParent > 0, n, "Неоднозначный состав тел");
            foreach (int id in n.BodyIds!)
            {
                RequireSubset(!wanted.ContainsKey(id), n, "Повтор идентификатора тела");
                wanted.Add(id, n);
            }
        }
        foreach (var obj in Objects(feature.GetById(2010, "ResultBodies")))
        {
            token.ThrowIfCancellationRequested();
            using var body = As(obj, "IBody7");
            int id = body.GetInt("BodyId");
            if (!wanted.TryGetValue(id, out var n)) continue;
            RequireSubset(body.GetBool("IsSolid") && body.Get<string>("Name").Trim() == n.Item.BodyName &&
                ExportFiles.CleanMarking(body.Get<string>("Marking").Trim()) == n.Item.Marking,
                n, "Тело изменилось. Обновите состав");
            using var copy = copies.Call("Add") as ComDispatch ??
                throw new UserInputException("Не удалось создать копию геометрии.");
            copy.Set("ContextObjects", false);
            RequireSubset(Convert.ToBoolean(copy.Call("AddInitialObjectsFromExternalDocument", src, null, body)) &&
                Convert.ToBoolean(copy.Call("Update")) && Convert.ToBoolean(copy.Call("Destroy")),
                n, "Не удалось перенести тело без связи с исходной сборкой");
            int count = solids.Count;
            foreach (var item in Objects(results.GetById(2010, "ResultBodies")))
            {
                using var outputBody = As(item, "IBody7");
                int key = outputBody.GetInt("BodyId");
                if (solids.ContainsKey(key)) continue;
                CopySupportFields(source, body, created, outputBody, true);
                solids.Add(key, n);
            }
            RequireSubset(solids.Count == count + 1, n, "Неоднозначная геометрия тела");
            wanted.Remove(id);
        }
        if (wanted.Count != 0)
            throw new UserInputException("В модели не найдены выбранные тела. Обновите состав.");
    }

    private void CopySupportFields(ComDispatch source, ComDispatch from, ComDispatch target, ComDispatch to, bool body)
    {
        using var manager = As(application, "IPropertyMng");
        using var read = As(from, "IPropertyKeeper");
        using var write = As(to, "IPropertyKeeper");
        foreach (double id in body ? new[] { 1d, 4d, 5d, 9d, 20d } : new[] { 1d, 4d, 5d, 20d })
        {
            using var field = Property(manager, source, id);
            using var dest = Property(manager, target, id);
            string value = ReadProperty(read, field);
            if (!body && id == 4d && value.Length != 0)
            {
                using var product = As(source, "IProductDataManager");
                var xml = XDocument.Parse(product.Get<string>("MetaProductInfo"));
                value = SupportPrivacy.StructuredMarking(xml, value) ?? value;
            }
            if (value.Length > 0 && !Convert.ToBoolean(write.Call("SetPropertyValue", dest, value, false)))
                throw new UserInputException("Не удалось перенести свойство «" + field.Get<string>("Name") + "».");
        }
        if (body)
        {
            using var original = As(from, "IMassInertiaParam7");
            using var copy = As(to, "IMassInertiaParam7");
            double density = original.Get<double>("Density");
            string material = original.Get<string>("Material");
            if (material != "" && density > 0) copy.Call("SetMaterial", material, density);
            to.Call("Update");
        }
    }
}
