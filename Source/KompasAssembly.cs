using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;

namespace KompasDrawingTools;

// All COM interfaces live on one STA and are released before the managed
// snapshot is handed to the form. A new session verifies it before export.
internal sealed partial class KompasAssembly : IDisposable
{
    private const int AssemblyType = 5, PartType = 4;
    private readonly ComDispatch application;
    private readonly ITypeLib library;
    private readonly Dictionary<string, Guid> ids = new();

    private ComDispatch? legacy;

    // The API5 object must belong to the same KOMPAS process as its API7 documents.
    // Integration tests can supply a dedicated, empty instance.
    internal KompasAssembly(ComDispatch api5)
    {
        application = api5.Call("ksGetApplication7") as ComDispatch ??
            throw new UserInputException("Недоступен API 7 КОМПАСа.");
        try { library = application.GetTypeLibrary(); legacy = api5.Retain(); }
        catch { application.Dispose(); throw; }
    }

    private ComDispatch Legacy()
    {
        if (legacy==null)
        {
            using var api = ComDispatch.FromRunningObject("KOMPAS.Application.5") ??
                throw new UserInputException("Недоступен API 5 КОМПАСа.");
            using var associated=api.Call("ksGetApplication7") as ComDispatch;
            if (associated==null || !application.IsSameObject(associated))
                throw new UserInputException("API 5 и API 7 подключены к разным экземплярам КОМПАСа. Откройте сборку в одном экземпляре.");
            legacy=api.Retain();
        }
        return legacy;
    }

    internal KompasAssembly(bool launch = false)
    {
        try { application = KompasDrawing.ConnectApplication(); }
        catch (UserInputException) when (launch)
        {
            var type = Type.GetTypeFromProgID("KOMPAS.Application.7") ??
                throw new UserInputException("КОМПАС-3D не зарегистрирован на этом компьютере.");
            var instance = Activator.CreateInstance(type)!;
            try { application = ComDispatch.FromRuntimeObject(instance); }
            finally { Marshal.ReleaseComObject(instance); }
        }
        try { library = application.GetTypeLibrary(); }
        catch { application.Dispose(); throw; }
    }

    internal AssemblyComposition OpenAssembly(string file, CancellationToken token)
    {
        string path = Path.GetFullPath(file);
        if (!path.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new UserInputException("Выберите файл сборки КОМПАСа (.a3d).");
        token.ThrowIfCancellationRequested();
        application.Set("Visible", true);
        using var docs = application.RequireObject("Documents");
        using var existing = docs.GetObject("Item", path);
        using var doc = existing != null && existing.GetBool("Visible") ? existing.Retain() :
            docs.Call("Open", path, true, false) as ComDispatch ??
            throw new UserInputException("КОМПАС не открыл выбранную сборку.");
        if (doc.GetInt("DocumentType") != AssemblyType || !doc.GetBool("Visible") ||
            !path.Equals(doc.Get<string>("PathName"), StringComparison.OrdinalIgnoreCase))
            throw new UserInputException("КОМПАС вернул другой документ.");
        if (!doc.GetBool("Active")) doc.Set("Active", true);
        if (!doc.GetBool("Active")) throw new UserInputException("Не удалось активировать сборку в КОМПАСе.");
        var data = Read(token);
        if (data.Reference != doc.GetInt("Reference")) throw new UserInputException("Активный документ изменился.");
        return data;
    }

    private ComDispatch As(ComDispatch item, string name)
    {
        if (!ids.TryGetValue(name, out var id))
            ids.Add(name, id = ComDispatch.FindInterface(library, name));
        return item.QueryInterface(id);
    }

    private ComDispatch ActiveAssembly()
    {
        var doc = application.GetObject("ActiveDocument");
        try
        {
            if (doc == null || doc.GetInt("DocumentType") != AssemblyType)
                throw new UserInputException("Откройте сборку (.a3d) в КОМПАСе и сделайте её активной.");
            return doc;
        }
        catch { doc?.Dispose(); throw; }
    }

    internal AssemblyComposition Read(CancellationToken token)
    {
        using var doc = ActiveAssembly();
        using var model = As(doc, "IKompasDocument3D1");
        using var top = model.RequireObject("MainTopPart");
        var composition = new AssemblyComposition { Reference = doc.GetInt("Reference") };
        using var properties = As(application, "IPropertyMng");
        using var material = Property(properties, doc, 9d);
        using var section = Property(properties, doc, 20d);
        using var format = Property(properties, doc, 1d);
        using var length = ProfileLengthProperty(properties, doc);
        Visit(top, null, composition, new[] { material, section, format }, length, Array.Empty<int>(), token);
        if (!doc.GetBool("Active")) throw new UserInputException("Активная сборка сменилась. Обновите состав.");
        // Warn as soon as the tree is displayed. The exporter still checks the
        // live source again just before each file is written.
        using var docs = application.RequireObject("Documents");
        var modified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = docs.GetInt("Count");
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            using var current = docs.GetObject("Item", i);
            if (current != null && current.GetBool("Changed")) modified.Add(current.Get<string>("PathName"));
        }
        foreach (var row in composition.Rows)
            row.SourceChanged = (row.BaseDxf || row.CanIges || row.Kind is ComponentKind.Part or ComponentKind.Body) && modified.Contains(row.FileName);
        composition.ExplainMissingLinks();
        return composition;
    }

    private static ComDispatch Property(ComDispatch manager, ComDispatch doc, double id) =>
        manager.Call("GetProperty", doc, id) as ComDispatch ??
            throw new UserInputException($"Недоступно свойство модели {id}.");

    private static string ReadProperty(ComDispatch keeper, ComDispatch property)
    {
        using var value = new ComDispatch.OutValue();
        using var fromSource = new ComDispatch.OutValue(VarEnum.VT_BOOL);
        return Convert.ToBoolean(keeper.Call("GetPropertyValue", property, value, false, fromSource))
            ? (Convert.ToString(value.Variant) ?? "").Trim() : "";
    }

    private void ReadFields(ComDispatch source, ComponentRow row, ComDispatch[] fields)
    {
        using var keeper = As(source, "IPropertyKeeper");
        row.SectionName = ReadProperty(keeper, fields[1]);
        if (row.Purchased) return;
        if (row.Kind != ComponentKind.Body) row.Material = ReadProperty(keeper, fields[0]);
        if (row.Section == SpecificationSection.Materials) row.Amount = ReadAmount(source);
        if (row.Kind != ComponentKind.Body || row.Section != SpecificationSection.Parts ||
            !row.FileName.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase)) return;
        var plate = row.Spec.Sheet ? PlateBlank.Parse(row.BodyName) : null;
        if (plate == null && !System.Text.RegularExpressions.Regex.IsMatch(row.BodyName, @"@/.+@/\s*L\s*=",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return;
        row.NoDrawing = ReadProperty(keeper, fields[2]).Equals("БЧ", StringComparison.OrdinalIgnoreCase);
        if (row.NoDrawing && plate != null)
        {
            row.Plate = plate;
            row.Dimensions = plate.Size;
        }
    }

    private MaterialAmount ReadAmount(ComDispatch source)
    {
        try
        {
            using var mass = As(source, "IMassInertiaParam7");
            double? Read(string key)
            {
                try { return mass.Get<double>(key); }
                catch (COMException) { return null; }
            }
            // Keep the model's mass (including a manually assigned value).
            // Never set units or write mass properties on the open document.
            return MaterialAmount.FromModel(Read("Mass"), mass.GetInt("MassUnits"),
                Read("Volume"), mass.GetInt("LengthUnits"));
        }
        catch (COMException) { return default; }
    }

    private ComDispatch? ProfileLengthProperty(ComDispatch manager, ComDispatch doc)
    {
        try
        {
            foreach (var obj in Objects(manager.Call("GetProperties", doc)))
            {
                using var property = As(obj, "IProperty");
                if (property.Get<string>("Name").Trim().Equals("Длина профиля", StringComparison.OrdinalIgnoreCase))
                    return property.Retain();
            }
        }
        catch (COMException) { }
        return null;
    }

    private static void SetTubeLength(ComponentRow row, double? mm)
    {
        // Suppress numerical noise from CAD transformations at the 6/12 m boundaries.
        row.TubeLengthMm = mm.HasValue ? Math.Round(mm.Value,6) : null;
        row.Dimensions = row.TubeLengthMm is double length ? ProductMaterial.Dimension(length) : "";
    }

    private double? TubeLength(ComDispatch source, ComDispatch? length, ComponentRow row, ProductMaterial? bodyStock = null,
        bool turned = false)
    {
        string raw = "";
        if (length != null)
        {
            try
            {
                using var keeper = As(source, "IPropertyKeeper");
                raw = ReadProperty(keeper, length);
            }
            catch (COMException) { }
        }
        if (string.IsNullOrEmpty(raw) || raw == "0")
            raw = System.Text.RegularExpressions.Regex.Match(row.BodyName, @"@/\s*L\s*=\s*([\d.,]+)").Groups[1].Value;
        if (double.TryParse(raw.Replace("мм", "").Replace(',', '.'), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double mm) && mm > 0)
            return mm;
        if (bodyStock == null) return null;
        var bounds = BodyBounds(source);
        return bounds is { } size ? bodyStock.AxialMillimeters(size.X, size.Y, size.Z, turned) : null;
    }

    private static (double X, double Y, double Z)? BodyBounds(ComDispatch source)
    {
        try
        {
            using var x = new ComDispatch.OutDouble();
            using var y = new ComDispatch.OutDouble();
            using var z = new ComDispatch.OutDouble();
            using var x2 = new ComDispatch.OutDouble();
            using var y2 = new ComDispatch.OutDouble();
            using var z2 = new ComDispatch.OutDouble();
            if (Convert.ToBoolean(source.Call("GetGabarit", x, y, z, x2, y2, z2)))
                return (x2.Value - x.Value, y2.Value - y.Value, z2.Value - z.Value);
        }
        catch (COMException) { }
        return null;
    }

    private static string? ModelNumber(ComDispatch versions, string marking)
    {
        if (marking.Length == 0) return null;
        try
        {
            // ksVMBaseMarking | ksVMEmbodimentNumber | ksVMAdditionalNumber.
            // The remaining flag (8) is the document code.
            var number = (versions.Call("GetCurrentEmbodimentMarking", 1 | 2 | 4, false) as string)?.Trim();
            if (number!=null) number=ExportFiles.CleanMarking(number);
            if (!string.IsNullOrEmpty(number) && number != marking &&
                marking.StartsWith(number, StringComparison.Ordinal))
            {
                var code = (versions.Call("GetCurrentEmbodimentMarking", 8, false) as string)?.Trim();
                if (code!=null && marking.Substring(number!.Length).Trim()==ExportFiles.CleanMarking(code)) return number;
            }
        }
        catch (COMException) { }
        return null;
    }

    private void Visit(ComDispatch part, ComponentNode? parent, AssemblyComposition composition,
        ComDispatch[] fields, ComDispatch? length, int[] path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (parent?.Depth >= 100) throw new UserInputException("Слишком много уровней вложенности сборок. Проверьте ссылки.");
        using var feature = As(part, "IFeature7");
        if (parent != null && (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked")))
        {
            composition.Excluded++;
            return;
        }

        using var versions = As(part, "IEmbodimentsManager");
        bool detail = part.GetBool("Detail");
        bool local = parent != null && part.GetBool("IsLocal");
        string source = part.Get<string>("FileName");
        var row = new ComponentRow
        {
            Kind = parent == null ? ComponentKind.Product : detail ? ComponentKind.Part : ComponentKind.Assembly,
            FileName = local ? parent!.Item.FileName + "|" + source : source,
            Name = part.Get<string>("Name").Trim(),
            PartPath = path, PartReference = part.GetInt("Reference"),
            Marking = part.Get<string>("Marking").Trim(),
            Standard = part.GetBool("Standard"),
            Embodiment = versions.GetInt("CurrentEmbodimentIndex"),
            Stamp = Convert.ToInt64(feature.Get<object>("UpdateStamp"))
        };
        ReadFields(part, row, fields);
        if (!row.Purchased) row.ModelNumber = ModelNumber(versions, row.Marking);
        if (row.Name.Length == 0 && File.Exists(source))
        {
            row.Name = Path.GetFileNameWithoutExtension(source);
            row.NameFromFile = true;
        }
        if (local) row.Problem = "Локальный компонент";
        else if (parent != null && !File.Exists(source))
        {
            row.MissingLink=true;
            row.Problem="Нет файла модели";
        }
        else if (part.GetInt("LoadState") != 0) row.Problem = "Загрузите полностью";
        else if (!feature.GetBool("Valid")) row.Problem = "Ошибка в модели";
        else if (parent != null && !string.Equals(Path.GetExtension(source), detail ? ".m3d" : ".a3d",
                     StringComparison.OrdinalIgnoreCase)) row.Problem = "Нужна модель КОМПАСа";
        if (!local && File.Exists(source)) row.FileTime = File.GetLastWriteTimeUtc(source);
        if (parent != null && (row.Purchased || row.Section == SpecificationSection.Materials))
        {
            // The specification lists a purchased component as one item.
            // Its internal bodies and assemblies are not manufacturing items.
            composition.Add(row, parent);
            return;
        }
        if (detail)
        {
            if (row.Material.Length == 0)
            {
                try { row.Material = part.Get<string>("Material"); }
                catch (COMException) { }
            }
            try { ReadSheet(part, row); }
            catch (COMException) { /* Keep the sheet data already read, even if thickness is unavailable. */ }
        }
        // A single solid in an M3D normally inherits its part's material.
        // Bodies created directly in an A3D (or in a multi-solid part) own
        // their properties and must be exported independently.
        var bodies = new List<ComponentRow>();
        if (part.GetInt("LoadState") == 0)
        {
            var solids = feature.GetById(2010, "ResultBodies");
            foreach (var solid in Objects(solids))
            {
                using var body = As(solid, "IBody7");
                if (!body.GetBool("IsSolid")) continue;
                var bodyRow = ReadBody(body, row, fields[0]);
                if (!detail || solids is Array { Length: > 1 }) ReadFields(body, bodyRow, fields);
                bool multiple=solids is Array { Length: > 1 };
                if (detail && !multiple && row.Material.Length==0) row.Material=bodyRow.Material;
                if (bodyRow.Spec.CheckBody || detail && row.Spec.CheckBody)
                    bodyRow.Amount = ReadAmount(body);
                if (bodyRow.Spec.Pipe || detail && row.Spec.Pipe)
                    SetTubeLength(bodyRow,TubeLength(body, length, bodyRow, bodyRow.Spec.Pipe ? bodyRow.Spec : row.Spec));
                // Query the resulting body, not the number of modelling operations.
                // One sheet operation can create several bends. An empty VARIANT means none.
                if (row.Sheet)
                {
                    using var features=As(body,"IFeature7");
                    bodyRow.HasBends=Objects(features.GetOptional("ModelObjects",540)).Any();
                    if (!multiple) row.HasBends=bodyRow.HasBends;
                }
                if (!detail || multiple && (!row.Sheet || bodyRow.Spec.FlatCandidate || bodyRow.FlangePart))
                    InspectFlatBody(part, body, bodyRow, bodyRow.Amount.M3);
                else if (!multiple && (row.Spec.Sheet && !row.Sheet || row.Spec.FlatCandidate || row.FlangePart))
                    InspectFlatBody(part, body, row, bodyRow.Amount.M3);
                bodies.Add(bodyRow);
            }
        }
        if (detail && bodies.Count == 1 && (row.Spec.Pipe || row.Spec.Sheet))
        {
            row.Amount = ReadAmount(part);
            if (row.Amount.Kg == null) row.Amount = bodies[0].Amount;
        }
        if (detail && row.Spec.Pipe && bodies.Count <= 1)
        {
            SetTubeLength(row,TubeLength(part, length, row) ?? (bodies.Count == 1 ? bodies[0].TubeLengthMm : null));
            if (row.RoundPart && bodies.Count == 1)
            {
                ReadTubeFeatures(part, row);
                if (row.Dimensions == "" && row.TubeFeatures.Threads > 0)
                    foreach (var obj in Objects(feature.GetById(2010, "ResultBodies")))
                    {
                        using var tube = As(obj, "IBody7");
                        if (tube.GetBool("IsSolid")) SetTubeLength(row,TubeLength(tube, null, row, row.Spec, true));
                    }
            }
        }
        if (detail && bodies.Count > 1 && row.Problem.Length == 0)
        {
            row.HasBodies = true;
            if (row.Sheet && bodies.Any(b => b.Spec.Sheet))
                MatchSheetBodies(part, row, bodies);
        }
        var node = composition.Add(row, parent);
        if (!detail || bodies.Count > 1)
            foreach (var body in bodies) composition.Add(body, node);
        if (detail || part.GetInt("LoadState") != 0) return;

        using var parts = part.RequireObject("Parts");
        int count = parts.GetInt("Count");
        for (int i = 0; i < count; i++)
        {
            using var child = parts.RequireObject("Part", i);
            Visit(child, node, composition, fields, length, path.Concat(new[] { i }).ToArray(), token);
        }
    }

    private ComponentRow ReadBody(ComDispatch body, ComponentRow owner, ComDispatch material)
    {
        using var keeper = As(body, "IPropertyKeeper");
        string name = body.Get<string>("Name").Trim();
        string raw = ReadProperty(keeper, material);
        return new ComponentRow
        {
            Kind = ComponentKind.Body, FileName = owner.FileName, Embodiment = owner.Embodiment,
            FileTime = owner.FileTime, Stamp = owner.Stamp, BodyId = body.GetInt("BodyId"),
            BodyName = name, PartPath = owner.PartPath, PartReference = owner.PartReference,
            Name = name.Split(new[] { "@/" }, StringSplitOptions.None)[0].Trim(),
            Marking = body.Get<string>("Marking").Trim(), Material = raw, Problem = owner.Problem
        };
    }

    private void ReadSheet(ComDispatch part, ComponentRow row)
    {
        using var sheet = As(part, "ISheetMetalContainer");
        using var parameters = sheet.RequireObject("SheetMetalBendUnfoldParameters");
        using var bodies = sheet.RequireObject("SheetMetalBodies");
        using var converted = sheet.RequireObject("ConvertsToSheetMetals");
        int count = bodies.GetInt("Count");
        row.Unfold = parameters.GetBool("IsCreated");
        row.Sheet = row.Unfold || count > 0 || converted.GetInt("Count") > 0;
        if (count == 1)
        {
            using var body = bodies.RequireObject("Item", 0);
            row.ModelThickness = body.Get<double>("Thickness");
        }
    }

    // A part can contain both stock and unrelated bodies. Only offer a body
    // for cutting when a sheet operation actually produced that solid.
    private void MatchSheetBodies(ComDispatch part, ComponentRow owner, List<ComponentRow> bodies)
    {
        using var sheet = As(part, "ISheetMetalContainer");
        foreach (string collection in new[] { "SheetMetalBodies", "ConvertsToSheetMetals" })
        {
            using var operations = sheet.RequireObject(collection);
            int count = operations.GetInt("Count");
            for (int i = 0; i < count; i++)
            {
                using var operation = operations.RequireObject("Item", i);
                using var feature = As(operation, "IFeature7");
                if (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked")) continue;
                foreach (var item in Objects(feature.GetById(2010, "ResultBodies")))
                {
                    using var solid = As(item, "IBody7");
                    int id = solid.GetInt("FinalBodyId");
                    var body = bodies.Find(b => b.BodyId == id && b.Spec.Sheet);
                    if (body == null) continue;
                    body.Sheet = true;
                    body.Unfold = owner.Unfold;
                    if (collection == "SheetMetalBodies") body.ModelThickness = operation.Get<double>("Thickness");
                }
            }
        }
    }

    // KOMPAS returns either one IDispatch or a SAFEARRAY of IDispatch.
    // Values yielded here are borrowed until the next iteration.
    private static IEnumerable<ComDispatch> Objects(object? result)
    {
        if (result is ComDispatch single)
        {
            using (single) yield return single;
        }
        else if (result is Array objects)
        {
            try
            {
                foreach (object value in objects)
                {
                    using var item = ComDispatch.FromRuntimeObject(value);
                    yield return item;
                }
            }
            finally
            {
                foreach (object value in objects) if (Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
            }
        }
    }

    public void Dispose()
    {
        legacy?.Dispose();
        Marshal.ReleaseComObject(library);
        application.Dispose();
    }
}
