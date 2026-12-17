using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;

namespace KompasDrawingTools;

// Only managed snapshots leave the owning STA. Keep the application, but
// reacquire the live document and check the snapshot for each operation.
internal sealed partial class KompasAssembly : IDisposable
{
    private const int AssemblyType = 5, PartType = 4;
    private readonly ComDispatch application;
    private readonly ITypeLib library;
    private readonly Dictionary<string, (Guid Id, Dictionary<string, int> Members)> ids = new();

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
        catch (UserInputException)
        {
            if (!launch)
                throw new AssemblyUnavailableException("Нет связи с КОМПАСом. Выберите файл через «Открыть сборку…» или запустите обе программы с одинаковыми правами.");
            // Start with API5 so IGES and bend labels also use this instance
            // when KOMPAS is not advertised by GetActiveObject.
            var type = Type.GetTypeFromProgID("KOMPAS.Application.5") ??
                throw new UserInputException("КОМПАС-3D не зарегистрирован на этом компьютере.");
            var instance = Activator.CreateInstance(type)!;
            try
            {
                using var api = ComDispatch.FromRuntimeObject(instance);
                application = api.Call("ksGetApplication7") as ComDispatch ??
                    throw new UserInputException("Недоступен API 7 КОМПАСа.");
                legacy = api.Retain();
            }
            finally { Marshal.ReleaseComObject(instance); }
        }
        try
        {
            library = application.GetTypeLibrary();
            // In an existing interactive session API5 may already be registered.
            // Capture it while available, but only if both handles match.
            if (legacy == null)
            {
                try { Legacy(); }
                catch (Exception ex) when (ex is COMException or UserInputException) { }
            }
        }
        catch { legacy?.Dispose(); application.Dispose(); throw; }
    }

    internal bool Connected()
    {
        try { application.GetBool("Visible"); return true; }
        catch (COMException ex) when (AssemblyUnavailableException.Disconnected(ex)) { return false; }
    }

    internal AssemblyComposition OpenAssembly(string file, CancellationToken token, bool readOnly = true, bool forPackage = false)
    {
        string path = Path.GetFullPath(file);
        if (!path.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new UserInputException("Выберите файл сборки КОМПАСа (.a3d).");
        token.ThrowIfCancellationRequested();
        application.Set("Visible", true);
        using var docs = application.RequireObject("Documents");
        using var existing = docs.GetObject("Item", path);
        bool reuse = existing != null && existing.GetBool("Visible");
        SessionDiagnostics.Note($"Открытие A3D · документ найден {existing != null} · видим {reuse} · запрошен ReadOnly={readOnly}");
        using var doc = reuse ? existing!.Retain() : OpenModelFile(docs, path, readOnly, token);
        if (doc.GetInt("DocumentType") != AssemblyType || !doc.GetBool("Visible") ||
            !path.Equals(doc.Get<string>("PathName"), StringComparison.OrdinalIgnoreCase))
            throw new UserInputException("КОМПАС вернул другой документ.");
        if (!doc.GetBool("Active")) doc.Set("Active", true);
        if (!doc.GetBool("Active")) throw new UserInputException("Не удалось активировать сборку в КОМПАСе.");
        var data = Read(token, null, !reuse, forPackage);
        if (data.Reference != doc.GetInt("Reference")) throw new UserInputException("Активный документ изменился.");
        return data;
    }

    private ComDispatch As(ComDispatch item, string name)
    {
        if (!ids.TryGetValue(name, out var type))
            ids.Add(name, type = (ComDispatch.FindInterface(library, name), new Dictionary<string, int>()));
        return item.QueryInterface(type.Id, type.Members);
    }

    private ComDispatch ActiveAssembly()
    {
        var doc = application.GetObject("ActiveDocument");
        try
        {
            if (doc == null || doc.GetInt("DocumentType") != AssemblyType)
                throw new AssemblyUnavailableException("Сделайте сборку (.a3d) активной в КОМПАСе и нажмите «Обновить состав».");
            return doc;
        }
        catch { doc?.Dispose(); throw; }
    }

    internal AssemblyComposition Read(CancellationToken token, AssemblyComposition? previous = null) =>
        Read(token, previous, false);

    internal AssemblyComposition ReadPackage(CancellationToken token) => Read(token, null, false, forPackage: true);

    private AssemblyComposition Read(CancellationToken token, AssemblyComposition? previous, bool justOpened, bool forPackage = false)
    {
        using var doc = ActiveAssembly();
        bool dirtyAtStart = doc.GetBool("Changed");
        SessionDiagnostics.Note($"Чтение A3D · запуск {justOpened} · Changed={dirtyAtStart} · ReadOnly={doc.GetBool("ReadOnly")} · комплект КД {forPackage}");
        using var docs = application.RequireObject("Documents");
        var modified = ModifiedFiles(docs, token);
        SessionDiagnostics.Note($"Документов {docs.GetInt("Count")} · с изменениями {modified.Count}");
        using var top = ReadAssemblyRoot(doc, token);
        var composition = new AssemblyComposition { Reference = doc.GetInt("Reference") };
        using var properties = As(application, "IPropertyMng");
        using var material = Property(properties, doc, 9d);
        using var section = Property(properties, doc, 20d);
        using var format = Property(properties, doc, 1d);
        var optional = OptionalProperties(properties, doc);
        using var length = optional.Length;
        using var billet = optional.Billet;
        composition.Inspections.Clean = !dirtyAtStart && !doc.GetBool("Changed") && modified.Count == 0;
        var reuse = previous?.Reference == composition.Reference ? previous.Complete.Inspections : null;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        Visit(top, null, composition, new[] { material, section, format }, length, billet, Array.Empty<int>(), token, reuse, forPackage);
        SessionDiagnostics.Note($"Обход дерева · {timer.ElapsedMilliseconds} мс · позиций {composition.Rows.Count} · исключено {composition.Excluded} · повторное использование {composition.Inspections.Hits}");
        if (!doc.GetBool("Active")) throw new UserInputException("Активная сборка сменилась. Обновите состав.");
        // Warn as soon as the tree is displayed. The exporter still checks the
        // live source again just before each file is written.
        modified.UnionWith(ModifiedFiles(docs, token));
        bool dirtyAtEnd = doc.GetBool("Changed");
        composition.Inspections.Clean &= modified.Count == 0 && !dirtyAtEnd;
        if (!composition.Inspections.Clean && composition.Inspections.Hits != 0)
            throw new UserInputException("Во время сверки модель изменилась. Обновите состав.");
        composition.RecordSources(modified,dirtyAtStart,dirtyAtEnd,justOpened,doc.GetBool("ReadOnly"));
        composition.ExplainMissingLinks();
        return composition;
    }

    private static HashSet<string> ModifiedFiles(ComDispatch docs, CancellationToken token)
    {
        var modified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = docs.GetInt("Count");
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            using var current = docs.GetObject("Item", i);
            if (current != null && current.GetBool("Changed")) modified.Add(current.Get<string>("PathName"));
        }
        return modified;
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
        if (!row.IsItem || row.Section != SpecificationSection.Parts) return;
        row.NoDrawing = ReadProperty(keeper, fields[2]).Equals("БЧ", StringComparison.OrdinalIgnoreCase);
        if (row.NoDrawing && row.Spec.Sheet)
            row.Plate = PlateBlank.Parse(row.BodyName) ?? PlateBlank.Parse(row.Name);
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
                Read("Volume"), mass.GetInt("LengthUnits"), Read("Density"));
        }
        catch (COMException) { return default; }
    }

    private (ComDispatch? Length, ComDispatch? Billet) OptionalProperties(ComDispatch manager, ComDispatch doc)
    {
        ComDispatch? length=null, billet=null;
        try
        {
            foreach (var obj in Objects(manager.Call("GetProperties", doc)))
            {
                using var property = As(obj, "IProperty");
                var name=property.Get<string>("Name").Trim();
                if (name.Equals("Длина профиля", StringComparison.OrdinalIgnoreCase)) length??=property.Retain();
                if (ProductMaterial.BilletField(name)) billet??=property.Retain();
                if (length!=null && billet!=null) break;
            }
        }
        catch (COMException) { }
        return (length,billet);
    }

    private void ReadBillet(ComDispatch part, ComponentRow row, ComDispatch? property, CancellationToken token)
    {
        // A billet is a child of the M3D. Its own material belongs to the
        // original product, not to the operation that modifies it.
        var names=new List<string>();
        double? mass=0;
        using var parts=part.RequireObject("Parts");
        int count=parts.GetInt("Count");
        for (int i=0;i<count;i++)
        {
            token.ThrowIfCancellationRequested();
            using var child=parts.RequireObject("Part",i);
            using var source=As(child,"IPart7");
            if (!source.GetBool("IsBillet")) continue;
            using var feature=As(source,"IFeature7");
            if (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked")) continue;
            var stock=new ComponentRow { Marking=source.Get<string>("Marking"), Name=source.Get<string>("Name").Trim() };
            names.Add(stock.Description.Length!=0 ? stock.Description :
                Path.GetFileNameWithoutExtension(source.Get<string>("FileName")));
            mass+=ReadAmount(source).Kg;
        }
        if (names.Count!=0)
        {
            row.Material=ProductMaterial.BilletMaterial(string.Join(" + ",names));
            row.Amount=new MaterialAmount(mass,null);
        }
        else if (property!=null && row.Material.Length==0)
        {
            using var keeper=As(part,"IPropertyKeeper");
            string value=ReadProperty(keeper,property);
            if (value.Length!=0) row.Material=ProductMaterial.BilletMaterial(value);
        }
    }

    private static void SetTubeLength(ComponentRow row, double? mm)
    {
        // Suppress numerical noise from CAD transformations at the 6/12 m boundaries.
        row.TubeLengthMm = mm.HasValue ? Math.Round(mm.Value,6) : null;
        row.Dimensions = row.TubeLengthMm is double length ? ProductMaterial.Dimension(length) : "";
    }

    private double? ProfileLength(ComDispatch source, ComDispatch? length, ComponentRow row, ProductMaterial? bodyStock = null,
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
        if (ProfileMillimetres(raw) is double mm) return mm;
        if (bodyStock == null) return null;
        var bounds = BodyBounds(source);
        var measured = bounds is { } size ? bodyStock.AxialMillimeters(size.X, size.Y, size.Z, turned) : null;
        return measured ?? StockChecks.CaptionLength(row.BodyName);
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

    private void Visit(ComDispatch sourcePart, ComponentNode? parent, AssemblyComposition composition,
        ComDispatch[] fields, ComDispatch? length, ComDispatch? billet, int[] path, CancellationToken token,
        ComponentInspections? previous, bool forPackage)
    {
        token.ThrowIfCancellationRequested();
        if (parent?.Depth >= 100) throw new UserInputException("Слишком много уровней вложенности сборок. Проверьте ссылки.");
        using var part = As(sourcePart, "IPart7");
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
        else if (!feature.GetBool("Valid"))
        {
            row.Problem="Ошибка в модели";
            if (!detail) row.InvalidOperation=InvalidOperation(feature,token);
        }
        else if (parent != null && !string.Equals(Path.GetExtension(source), detail ? ".m3d" : ".a3d",
                     StringComparison.OrdinalIgnoreCase)) row.Problem = "Нужна модель КОМПАСа";
        if (!local && File.Exists(source)) row.FileTime = File.GetLastWriteTimeUtc(source);
        // An M3D is a single file in the package. Inspecting its individual
        // solids for stock and flat patterns can take minutes on wire meshes.
        // Assembly bodies still need their IDs and creating operations below.
        if (forPackage && detail)
        {
            composition.Add(row, parent);
            return;
        }
        if (parent != null && (row.Purchased || row.Section == SpecificationSection.Materials))
        {
            if (row.SupplyKind == BlankKind.Hose) ReadHoseLength(part,row,length);
            // The specification lists a purchased component as one item.
            // Its internal bodies and assemblies are not manufacturing items.
            composition.Add(row, parent);
            return;
        }
        string? identity = null;
        if (detail)
        {
            if (row.Material.Length == 0)
            {
                try { row.Material = part.Get<string>("Material"); }
                catch (COMException) { }
            }
            if ((row.Material.Length==0 || row.Spec.Billet) && !row.MissingLink && part.GetInt("LoadState")==0)
                ReadBillet(part,row,billet,token);
            if (row.Spec.Billet)
            {
                // Keep a single procurement position, even when the resulting
                // bodies have their own sheet/tube material or sheet features.
                composition.Add(row,parent);
                return;
            }
            if (row.Problem=="" && row.Spec.CheckBody)
            {
                // IPart7 exposes cuts local to this instance separately from
                // its own operations. Do not scan the whole subtree here.
                try { row.AssemblyMachining=Convert.ToBoolean(part.Call("IsLocalResultExist",false)); }
                catch (COMException) { row.AssemblyMachining=true; }
            }
            if (composition.Inspections.Clean && row.Problem.Length == 0)
            {
                row.SourceDigest = composition.Inspections.Digest(row.FileName, row.FileTime);
                identity = ComponentInspections.Identity(row);
                if (composition.Inspections.Reuse(previous, identity) is ComponentRow inspected)
                {
                    composition.Add(inspected, parent);
                    return;
                }
            }
        }
        var bodies = new List<ComponentRow>();
        if (row.AssemblyMachining)
        {
            // Read the occurrence for diagnostics only. Stock lengths, stock mass,
            // sheet profiles and options must describe the part before machining.
            var assembled=ReadAmount(part);
            try
            {
                var bounds=row.Spec.Pipe || row.Spec.RoundBar ? TubeBounds(part) : null;
                double? size=bounds is { } dims ? row.Spec.AxialMillimeters(dims.X,dims.Y,dims.Z) : null;
                WithStockPart(row,(saved,savedFeature)=>
                    ReadStockGeometry(saved,savedFeature,row,bodies,true,fields,length,token));
                row.StockIssue=StockChecks.SourceDifference(row,assembled.M3,size);
                foreach (var body in bodies)
                {
                    body.AssemblyMachining=true;
                    body.StockIssue=row.StockIssue;
                }
            }
            catch (Exception ex) when (ex is UserInputException or COMException or IOException or UnauthorizedAccessException)
            {
                bodies.Clear();
                row.HasBodies=false;
                row.Problem="Не удалось проверить исходную деталь до сборочной обработки. "+ex.Message;
            }
        }
        else ReadStockGeometry(part,feature,row,bodies,detail,fields,length,token);

        if (bodies.Count == 1) composition.Inspections.Remember(identity, row);
        var node = composition.Add(row, parent);
        if (!detail || bodies.Count > 1)
        {
            // Local bodies share the owner's bytes, but have individual IDs
            // and occurrence paths. Digest each physical file once per walk.
            if (bodies.Count != 0 && composition.Inspections.Clean && row.Problem == "")
                foreach (var body in bodies)
                    body.SourceDigest = composition.Inspections.Digest(row.FileName, row.FileTime);
            foreach (var body in bodies)
                if (!StockChecks.Placeholder(body)) composition.Add(body, node);
        }
        if (detail || part.GetInt("LoadState") != 0) return;

        using var parts = part.RequireObject("Parts");
        int count = parts.GetInt("Count");
        for (int i = 0; i < count; i++)
        {
            using var child = parts.RequireObject("Part", i);
            Visit(child, node, composition, fields, length, billet, path.Concat(new[] { i }).ToArray(), token, previous, forPackage);
        }
    }

    private string InvalidOperation(ComDispatch owner,CancellationToken token)
    {
        try
        {
            foreach (var obj in Objects(owner.GetOptional("ModelObjects",0)))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using var operation=As(obj,"IFeature7");
                    if (!operation.GetBool("Valid") && !operation.GetBool("Excluded") && !operation.GetBool("IsRollBacked"))
                        return operation.Get<string>("Name").Trim();
                }
                catch (Exception ex) when (ex is COMException or InvalidCastException) { }
            }
        }
        catch (COMException) { }
        return "";
    }

    private void WithStockPart(ComponentRow row,Action<ComDispatch,ComDispatch> inspect)
    {
        using var original=ActiveAssembly();
        using var docs=application.RequireObject("Documents");
        WithComponentModel(docs,original,row,(_,_,part,feature,_,_)=>inspect(part,feature));
    }

    private void ReadStockGeometry(ComDispatch part,ComDispatch feature,ComponentRow row,List<ComponentRow> bodies,
        bool detail,ComDispatch[] fields,ComDispatch? length,CancellationToken token)
    {
        if (detail)
        {
            try { ReadSheet(part, row); }
            catch (COMException) { /* Keep the sheet data already read, even if thickness is unavailable. */ }
        }
        // A single solid in an M3D normally inherits its part's material.
        // Bodies created directly in an A3D (or in a multi-solid part) own
        // their properties and must be exported independently.

        if (part.GetInt("LoadState") == 0)
        {
            var solids = feature.GetById(2010, "ResultBodies");
            foreach (var solid in Objects(solids))
            {
                token.ThrowIfCancellationRequested();
                using var body = As(solid, "IBody7");
                if (!body.GetBool("IsSolid")) continue;
                var bodyRow = ReadBody(body, row, fields[0]);
                if (!detail || solids is Array { Length: > 1 }) ReadFields(body, bodyRow, fields);
                if (!detail && !bodyRow.Purchased && bodyRow.Section != SpecificationSection.Materials)
                    bodyRow.CreatedByEasySteel = CreatedByEasySteel(body);
                bool multiple=solids is Array { Length: > 1 };
                if (detail && !multiple && row.Material.Length==0) row.Material=bodyRow.Material;
                if (bodyRow.SupplyKind == BlankKind.Hose)
                {
                    ReadHoseLength(body,bodyRow,length);
                    bodies.Add(bodyRow);
                    continue;
                }
                if (bodyRow.Spec.CheckBody || detail && row.Spec.CheckBody)
                    bodyRow.Amount = ReadAmount(body);
                if (bodyRow.Spec.Pipe || detail && row.Spec.Pipe)
                {
                    var spec=bodyRow.Spec.Pipe ? bodyRow.Spec : row.Spec;
                    var target=detail && !multiple ? row : bodyRow;
                    var bounds=BodyBounds(body);
                    double? measured=bounds is { } b ? spec.AxialMillimeters(b.X,b.Y,b.Z) : null;
                    if (target==row) StockChecks.ConfirmProfile(row,bodyRow,bounds);
                    bool named=target.NoDrawing && (StockChecks.CaptionLength(target.BodyName) ??
                        StockChecks.CaptionLength(target.Name))!=null;
                    if (named && measured==null) measured=ObliqueTubeLength(body,spec);
                    target.CaptionIssue=StockChecks.LengthIssue(target,measured);
                    SetTubeLength(bodyRow,named && measured!=null ? measured : ProfileLength(body,length,bodyRow,spec));
                }
                if ((bodyRow.Spec.RoundBar || detail && !multiple && row.Spec.RoundBar) &&
                    ProfileLength(body,length,bodyRow,detail && !multiple ? row.Spec : bodyRow.Spec) is double mm)
                    bodyRow.BarLengthMm=Math.Round(mm,6);
                // Query the resulting body, not the number of modelling operations.
                // One sheet operation can create several bends. An empty VARIANT means none.
                if (row.Sheet)
                {
                    using var features=As(body,"IFeature7");
                    bodyRow.HasBends=Objects(features.GetOptional("ModelObjects",540)).Any();
                    if (!multiple) row.HasBends=bodyRow.HasBends;
                }
                if ((!detail || multiple) && !StockChecks.Placeholder(bodyRow) && (!row.Sheet || bodyRow.Spec.FlatCandidate || bodyRow.FlangePart))
                    InspectFlatBody(part, body, bodyRow, bodyRow.Amount.M3);
                else if (!multiple && (row.Spec.Sheet && !row.Sheet || row.Spec.FlatCandidate || row.FlangePart))
                    InspectFlatBody(part, body, row, bodyRow.Amount.M3);
                bodies.Add(bodyRow);
            }
        }
        if (detail && bodies.Count == 1 && (row.Spec.Pipe || row.Spec.Sheet || row.Spec.RoundBar))
        {
            row.Amount = ReadAmount(part);
            if (row.Amount.Kg == null) row.Amount = bodies[0].Amount;
            else if (row.Amount.DensityKgM3 == null)
                row.Amount = new MaterialAmount(row.Amount.Kg,row.Amount.M3,bodies[0].Amount.DensityKgM3);
            if (row.Spec.RoundBar && (ProfileLength(part,length,row) ?? bodies[0].BarLengthMm) is double bar)
                row.BarLengthMm=Math.Round(bar,6);
        }
        if (detail && row.Spec.Pipe && bodies.Count <= 1)
        {
            double? bodyLength=bodies.Count == 1 ? bodies[0].TubeLengthMm : null;
            bool preferBody=row.ConfirmedProfile!=null || row.NoDrawing && StockChecks.CaptionLength(row.Name)!=null;
            SetTubeLength(row,preferBody && bodyLength!=null ? bodyLength : ProfileLength(part, length, row) ?? bodyLength);
            if (row.RoundPart && bodies.Count == 1)
            {
                ReadTubeFeatures(part, row);
                if (row.Dimensions == "" && (row.TubeFeatures.Threads > 0 || row.TubeFeatures.Chamfers > 0))
                    foreach (var obj in Objects(feature.GetById(2010, "ResultBodies")))
                    {
                        using var tube = As(obj, "IBody7");
                        if (tube.GetBool("IsSolid")) SetTubeLength(row,ProfileLength(tube, null, row, row.Spec, true));
                    }
            }
        }
        if (detail && bodies.Count > 1 && row.Problem.Length == 0)
        {
            row.HasBodies = true;
            if (row.Sheet && bodies.Any(b => b.Spec.Sheet))
                MatchSheetBodies(part, row, bodies);
        }
        if (bodies.Count>0 && (BendRules.MetalSheet(row) || bodies.Any(BendRules.MetalSheet)))
            ReadRolledShells(part,row,bodies,detail);
    }

    private bool CreatedByEasySteel(ComDispatch body)
    {
        try
        {
            using var feature = As(body, "IFeature7");
            // ksMultiTree returns the operations of this particular solid in order.
            // Keep library operations intact. A later EasySteel cut or hole must
            // never turn a solid made by a different operation into a steel part.
            using var history = Objects(feature.GetOptional("SubFeatures", 1, true, false)).GetEnumerator();
            if (!history.MoveNext()) return false;
            using var creator = As(history.Current, "IUserParameters");
            string name = (creator.GetOptional("LibraryName") as string ?? "").Trim();
            if (name.Equals("EasySteel", StringComparison.OrdinalIgnoreCase)) return true;
            string file = creator.GetOptional("LibraryFileName") as string ?? "";
            return string.Equals(Path.GetFileName(file), "EasySteel.rtw", StringComparison.OrdinalIgnoreCase);
        }
        catch (COMException ex) when (!AssemblyUnavailableException.Shared(ex)) { return false; }
        catch (InvalidCastException) { return false; }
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
