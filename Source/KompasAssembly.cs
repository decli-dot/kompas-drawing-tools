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
    private PrivateKompas? owner;
    private bool disposed;
    internal bool Temporary => owner != null;
    internal bool PrivateProcessExited => owner?.Exited == true;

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

    internal KompasAssembly(bool launch = false, bool isolated = false)
    {
        var editor = isolated ? null : KompasDrawing.RunningEditor();
        if (editor != null) application = editor;
        else
        {
            if (!launch && !isolated)
                throw new AssemblyUnavailableException("Нет открытого окна КОМПАСа. Откройте документ в КОМПАСе или выберите файл на диске.");
            owner = PrivateKompas.Start();
            application = owner.Application.Retain();
            legacy = owner.Legacy.Retain();
        }
        try
        {
            if (isolated) application.Set("HideMessage", 2);
            library = application.GetTypeLibrary();
            // In an existing interactive session API5 may already be registered.
            // Capture it while available, but only if both handles match.
            if (legacy == null)
            {
                try { Legacy(); }
                catch (Exception ex) when (ex is COMException or UserInputException) { }
            }
        }
        catch
        {
            try { legacy?.Dispose(); application.Dispose(); }
            finally { if (owner != null) ClosePrivate(owner, owner.Dispose); }
            throw;
        }
    }

    internal bool Connected()
    {
        try { return owner != null ? owner.StillPrivate : application.GetBool("Visible"); }
        catch (COMException ex) when (AssemblyUnavailableException.Disconnected(ex)) { return false; }
    }

    internal AssemblyComposition OpenAssembly(string file, CancellationToken token, bool readOnly = true, bool forPackage = false) =>
        OpenDocument(file, token, readOnly, forPackage, allowPart: false);

    internal static int ModelType(string path, bool allowPart)
    {
        if (path.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase)) return AssemblyType;
        if (allowPart && path.EndsWith(".m3d", StringComparison.OrdinalIgnoreCase)) return PartType;
        throw new UserInputException(allowPart ? "Выберите сборку (.a3d) или деталь (.m3d) КОМПАСа." :
            "Выберите файл сборки КОМПАСа (.a3d).");
    }

    internal AssemblyComposition OpenDocument(string file, CancellationToken token, bool readOnly = true,
        bool forPackage = false, bool allowPart = true)
    {
        string path = Path.GetFullPath(file);
        int expected = ModelType(path, allowPart && !forPackage);
        if (!File.Exists(path)) throw new UserInputException("Не найден файл модели КОМПАСа.");
        token.ThrowIfCancellationRequested();
        if (savedSource!=null) throw new UserInputException("Сначала вернитесь к открытому в КОМПАСе документу.");
        if (owner != null)
        {
            application.Set("Visible", true);
            if (!application.GetBool("Visible")) throw new AssemblyUnavailableException("Не удалось показать окно КОМПАСа.");
            owner.HandOver();
            owner = null;
        }
        using var docs = application.RequireObject("Documents");
        using var existing = docs.GetObject("Item", path);
        bool reuse = existing != null && existing.GetBool("Visible");
        SessionDiagnostics.Note($"Открытие модели · документ найден {existing != null} · видим {reuse} · запрошен ReadOnly={readOnly}");
        token.ThrowIfCancellationRequested();
        using var doc = reuse ? existing!.Retain() : OpenModelFile(docs, path, readOnly, token);
        token.ThrowIfCancellationRequested();
        if (doc.GetInt("DocumentType") != expected || !doc.GetBool("Visible") ||
            !path.Equals(doc.Get<string>("PathName"), StringComparison.OrdinalIgnoreCase))
            throw new UserInputException("КОМПАС вернул другой документ.");
        if (!doc.GetBool("Active")) doc.Set("Active", true);
        if (!doc.GetBool("Active")) throw new UserInputException("Не удалось активировать документ в КОМПАСе.");
        var data = ReadDocument(doc, token, justOpened: !reuse, forPackage: forPackage);
        if (data.Reference != doc.GetInt("Reference")) throw new UserInputException("Активный документ изменился.");
        return data;
    }

    private ComDispatch As(ComDispatch item, string name, string? readMember = null, params string[] also)
    {
        if (!ids.TryGetValue(name, out var type))
            ids.Add(name, type = (ComDispatch.FindInterface(library, name), new Dictionary<string, int>()));
        // These API collections return only faces, edges or property
        // definitions. Other readers must opt in explicitly at the call.
        readMember ??= name switch
        {
            "IFace" => "IsPlanar",
            "IEdge" => "IsStraight",
            "IProperty" => "PropertyTypeId",
            _ => null
        };
        return readMember == null ? item.QueryInterface(type.Id, type.Members) :
            item.BindReader(type.Id, type.Members, readMember, also);
    }

    // An explicit refresh follows the user's active tab. Other operations
    // with a previous snapshot are tied to its document, even after a retry.
    internal AssemblyComposition Read(CancellationToken token, AssemblyComposition? previous = null, bool refresh = false)
    {
        using var doc = ActiveAssembly(token, refresh ? null : previous, allowPart: true);
        return ReadDocument(doc, token, previous);
    }

    internal AssemblyComposition ReadPackage(CancellationToken token)
    {
        using var doc = ActiveAssembly(token);
        return ReadDocument(doc, token, forPackage: true);
    }

    private AssemblyComposition ReadDocument(ComDispatch doc, CancellationToken token, AssemblyComposition? previous = null,
        bool justOpened = false, bool forPackage = false)
    {
        token.ThrowIfCancellationRequested();
        bool dirtyAtStart = doc.GetBool("Changed");
        bool standalone = doc.GetInt("DocumentType") == PartType;
        SessionDiagnostics.Note($"Чтение {(standalone ? "M3D" : "A3D")} · запуск {justOpened} · Changed={dirtyAtStart} · ReadOnly={doc.GetBool("ReadOnly")} · комплект КД {forPackage}");
        using var docs = application.RequireObject("Documents");
        var modified = ModifiedFiles(docs, token);
        SessionDiagnostics.Note($"Документов {docs.GetInt("Count")} · с изменениями {modified.Count}");
        using var top = ReadAssemblyRoot(doc, token);
        var composition = new AssemblyComposition
        {
            Reference = doc.GetInt("Reference"), ReaderPath = savedCopy?.Document,
            LocalizedReferences = savedCopy?.Count ?? 0
        };
        using var properties = As(application, "IPropertyMng");
        using var material = Property(properties, doc, 9d);
        using var section = Property(properties, doc, 20d);
        using var format = Property(properties, doc, 1d);
        composition.Inspections.Clean = !dirtyAtStart && !doc.GetBool("Changed") && modified.Count == 0;
        var reuse = previous != null && previous.MatchesDocument(doc) ? previous.Complete.Inspections : null;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        using (var optional = new StockFields(forPackage ? null : composition.Inspections,reuse))
        {
            ReadStockFields(properties,doc,optional);
            Visit(top, null, composition, new[] { material, section, format }, optional, Array.Empty<int>(), token,
                reuse, forPackage, new HashSet<string>(StringComparer.Ordinal), standalone ? doc.Get<string>("PathName") : null);
        }
        if (!forPackage) ReadTubeBlanks(composition,previous,docs,doc,token);
        SessionDiagnostics.Note($"Обход дерева · {timer.ElapsedMilliseconds} мс · позиций {composition.Rows.Count} · исключено {composition.Excluded} · повторное использование {composition.Inspections.Hits}");
        if (!doc.GetBool("Active") || !composition.MatchesDocument(doc))
            throw new AssemblyUnavailableException("Активный документ сменился. Обновите состав.");
        // Warn as soon as the tree is displayed. The exporter still checks the
        // live source again just before each file is written.
        modified.UnionWith(ModifiedFiles(docs, token));
        bool dirtyAtEnd = doc.GetBool("Changed");
        composition.Inspections.Clean &= modified.Count == 0 && !dirtyAtEnd;
        if (!composition.Inspections.Clean && composition.Inspections.Hits != 0)
            throw new UserInputException("Во время сверки модель изменилась. Обновите состав.");
        composition.RecordSources(modified,dirtyAtStart,dirtyAtEnd,justOpened,doc.GetBool("ReadOnly"));
        if (savedSource!=null)
        {
            if (application.GetBool("Visible") || !doc.IsSameObject(savedSource))
                throw new AssemblySourceException("Отдельный сеанс КОМПАСа изменился. Заново прочитайте сохранённую сборку.");
            composition.ConfirmDiskRead();
        }
        composition.ExplainMissingLinks();
        AssemblySupplies.SetContext(composition);
        StockChecks.CompareDensities(composition.Rows);
        return composition;
    }

    private HashSet<string> ModifiedFiles(ComDispatch docs, CancellationToken token)
    {
        var modified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = docs.GetInt("Count");
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            using var current = docs.GetObject("Item", i);
            if (current != null && current.GetBool("Changed"))
            {
                string file = current.Get<string>("PathName");
                modified.Add(savedCopy?.OriginalIfCopied(file) ?? file);
            }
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
        using var keeper = As(source, "IPropertyKeeper", "GetPropertyValue");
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
                try { return MaterialAmount.Number(mass.GetOptional(key)); }
                catch (COMException) { return null; }
            }
            // Keep the model's mass (including a manually assigned value).
            // Never set units or write mass properties on the open document.
            return MaterialAmount.FromModel(Read("Mass"), mass.GetInt("MassUnits"),
                Read("Volume"), mass.GetInt("LengthUnits"), Read("Density"));
        }
        catch (COMException) { return default; }
    }

    private void ReadStockFields(ComDispatch manager,ComDispatch doc,StockFields fields)
    {
        try
        {
            foreach (var obj in manager.CallObjects("GetProperties", doc))
            {
                using var property = As(obj, "IProperty");
                fields.Add(property);
            }
        }
        catch (COMException ex) when (!AssemblyUnavailableException.Shared(ex)) { }
    }

    private void ReadPartStock(ComDispatch part, ComponentRow row, ComDispatch? billet, CancellationToken token,
        bool? loaded = null)
    {
        if (row.Material.Length == 0)
        {
            try { row.Material = part.Get<string>("Material"); }
            catch (COMException) { }
        }
        if (!row.MissingLink && (loaded ?? part.GetInt("LoadState") == 0))
            ReadBillet(part,row,billet,token);
    }

    private void ReadBillet(ComDispatch part, ComponentRow row, ComDispatch? property, CancellationToken token)
    {
        // A billet is a child of the M3D. Its own material belongs to the
        // original product, not to the operation that modifies it.
        var names=new List<string>();
        double? mass=0;
        // ksAllParts includes copied inserts but may omit suppressed ones.
        // This is only for active billets. Keep indexed Parts for tree paths.
        foreach (var child in part.GetOptionalObjects("PartsEx", 0))
        {
            token.ThrowIfCancellationRequested();
            using var source=As(child,"IPart7");
            if (!source.GetBool("IsBillet")) continue;
            using var feature=As(source,"IFeature7");
            if (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked")) continue;
            var stock=new ComponentRow { Marking=source.Get<string>("Marking"), Name=source.Get<string>("Name").Trim() };
            names.Add(stock.Description.Length!=0 ? stock.Description :
                Path.GetFileNameWithoutExtension(source.Get<string>("FileName")));
            mass+=ReadAmount(source).Kg;
        }
        row.ApplyBillets(names,mass);
        if (names.Count==0 && property!=null && row.Material.Length==0)
        {
            using var keeper=As(part,"IPropertyKeeper");
            string value=ReadProperty(keeper,property);
            if (value.Length!=0) row.Material=ProductMaterial.BilletMaterial(value);
        }
    }

    internal static ProductMaterial TubeProfile(ComponentRow row,ComponentRow body,bool singleSolidPart,
        (double X,double Y,double Z)? bounds)
    {
        if (!body.Spec.Pipe) return row.Spec;
        if (!singleSolidPart || !row.Spec.Pipe || row.Spec.RoundPipe || body.Spec.RoundPipe) return body.Spec;

        // Keep the part's section unless the bounds support only the body's profile.
        StockChecks.ConfirmProfile(row,body,bounds);
        return row.Spec;
    }

    private double? ProfileLength(ComDispatch source, ComDispatch? length, ComponentRow row, ProductMaterial? bodyStock = null,
        bool turned = false)
    {
        string raw = "";
        if (length != null)
        {
            try
            {
                using var keeper = As(source, "IPropertyKeeper", "GetPropertyValue");
                raw = ReadProperty(keeper, length);
            }
            catch (COMException) { }
        }
        if (ProfileMillimetres(raw) is double mm) return mm;
        if (bodyStock == null) return null;
        var bounds = BodyBounds(source);
        var measured = bounds is { } size ? bodyStock.AxialMillimeters(size.X, size.Y, size.Z, turned) : null;
        return turned ? measured : measured ?? StockChecks.CaptionLength(row.BodyName);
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

    private static string? ModelNumber(ComDispatch versions, string marking, out bool unchangedWithoutCode)
    {
        unchangedWithoutCode = false;
        try
        {
            // Flags 1, 2 and 4 include the embodiment and additional numbers. Flag 8 is the document code.
            if (versions.Call("GetCurrentEmbodimentMarking", 1 | 2 | 4, false) is not string raw) return null;
            string number = ExportFiles.CleanMarking(raw);
            string? code = versions.Call("GetCurrentEmbodimentMarking", 8, false) as string;
            unchangedWithoutCode = PartOccurrence.SameUncodedMarking(marking, number, code);
            if (number.Length > 0 && number.Length < marking.Length && code != null &&
                marking.StartsWith(number, StringComparison.OrdinalIgnoreCase) &&
                marking.Substring(number.Length).Trim() == ExportFiles.CleanMarking(code)) return number;
        }
        catch (COMException) { }
        return null;
    }

    // A missing network source can occur hundreds of times. Only a negative
    // result is reused, only for this walk. Recheck every live source and
    // every source on refresh or before publishing.
    internal static DateTime? SourceStamp(string source, HashSet<string> missing)
    {
        if (string.IsNullOrEmpty(source) || missing.Contains(source)) return null;
        using var check = CadActivity.Begin("SourceStamp", System.Diagnostics.Stopwatch.GetTimestamp(), Array.Empty<object?>());
        try
        {
            var file = new FileInfo(source);
            if (file.Exists) return file.LastWriteTimeUtc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or
            ArgumentException or System.Security.SecurityException) { }
        missing.Add(source);
        return null;
    }

    private void Visit(ComDispatch sourcePart, ComponentNode? parent, AssemblyComposition composition,
        ComDispatch[] fields, StockFields optional, int[] path, CancellationToken token,
        ComponentInspections? previous, bool forPackage, HashSet<string> missing, string? standalonePath = null)
    {
        token.ThrowIfCancellationRequested();
        if (parent?.Depth >= 100) throw new UserInputException("Слишком много уровней вложенности сборок. Проверьте ссылки.");
        using var part = As(sourcePart, "IPart7", "LeftHandedCS");

        // On a clean recheck many occurrences need only the four named
        // state fields. Acquire the full feature before reading result bodies.
        bool checking = parent != null && composition.Inspections.Clean && previous?.Clean == true;
        using var feature = checking
            ? As(part,"IFeature7","Excluded","IsRollBacked","UpdateStamp","Valid")
            : As(part,"IFeature7");
        if (parent != null && (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked")))
        {
            composition.Excluded++;
            return;
        }

        using var versions = As(part, "IEmbodimentsManager", "CurrentEmbodimentIndex", "GetCurrentEmbodimentMarking");
        bool detail = part.GetBool("Detail");
        if (parent == null && detail != (standalonePath != null))
            throw new AssemblyUnavailableException("Тип модели не совпадает с документом. Завершите редактирование и обновите состав.");
        bool local = parent != null && part.GetBool("IsLocal");
        string source = standalonePath ?? part.Get<string>("FileName");
        if (savedCopy != null && !local) source = savedCopy.Original(source);
        // On first access KOMPAS can finish computing an M3D's inertia
        // and advance its UpdateStamp. Take the snapshot only afterwards.
        MaterialAmount? initial=standalonePath!=null && !forPackage ? ReadAmount(part) : null;
        var row = new ComponentRow
        {
            Kind = detail ? ComponentKind.Part : parent == null ? ComponentKind.Product : ComponentKind.Assembly,
            FileName = local ? parent!.Item.FileName + "|" + source : source,
            Name = part.Get<string>("Name").Trim(),
            PartPath = path, PartReference = part.GetInt("Reference"),
            Marking = part.Get<string>("Marking").Trim(),
            Standard = part.GetBool("Standard"),
            Embodiment = versions.GetInt("CurrentEmbodimentIndex"),
            Stamp = Convert.ToInt64(feature.Get<object>("UpdateStamp"))
        };
        token.ThrowIfCancellationRequested();
        ReadFields(part, row, fields);
        bool unchangedWithoutCode = false;
        if (!row.Purchased) row.ModelNumber = ModelNumber(versions, row.Marking, out unchangedWithoutCode);
        token.ThrowIfCancellationRequested();
        DateTime? modified = local && row.Name.Length != 0 ? null : SourceStamp(source, missing);
        token.ThrowIfCancellationRequested();
        if (row.Name.Length == 0 && modified.HasValue)
        {
            row.Name = Path.GetFileNameWithoutExtension(source);
            row.NameFromFile = true;
        }
        // Check the load state once for this occurrence. The saved stock
        // model opened for local machining has its own load state.
        bool? loaded = null;
        bool IsLoaded() => loaded ??= part.GetInt("LoadState") == 0;
        bool inspectLocalBodies=false;
        if (standalonePath != null && !modified.HasValue) row.Problem = "Сохраните деталь в КОМПАСе и обновите состав";
        else if (local)
        {
            row.Problem = "Локальный компонент";
            if (detail && row.Section==SpecificationSection.Materials) row.PartiallyLoaded=!IsLoaded();
        }
        else if (parent != null && !modified.HasValue)
        {
            row.MissingLink=true;
            row.Problem="Нет файла модели";
        }
        else if (!IsLoaded())
        {
            row.PartiallyLoaded=true;
            row.Problem = "Загрузите полностью";
        }
        else if (!feature.GetBool("Valid") || standalonePath != null && feature.GetInt("ObjectError") != 0)
        {
            row.Problem=ComponentRow.InvalidModel;
            // The fast reader has only the occurrence state. Inspect the full
            // feature of this execution, never the M3D's default execution.
            using var operations=checking ? As(part,"IFeature7") : null;
            (row.InvalidOperation,row.ModelErrorCode,inspectLocalBodies)=InvalidOperation(operations ?? feature,token);
        }
        else if (parent != null && !string.Equals(Path.GetExtension(source), detail ? ".m3d" : ".a3d",
                     StringComparison.OrdinalIgnoreCase)) row.Problem = "Нужна модель КОМПАСа";
        if (!local && modified.HasValue) row.FileTime = modified.Value;
        // An M3D is a single file in the package. Inspecting its individual
        // solids for stock and flat patterns can take minutes on wire meshes.
        // Assembly bodies still need their IDs and creating operations below.
        if (forPackage && detail)
        {
            composition.Add(row, parent);
            return;
        }
        if ((parent != null || standalonePath != null) && (row.Purchased || row.Section == SpecificationSection.Materials))
        {
            if (row.SupplyKind == BlankKind.Hose) ReadHoseLength(part,row,optional.Length);
            // The specification lists a purchased component as one item.
            // Its internal bodies and assemblies are not manufacturing items.
            composition.Add(row, parent);
            return;
        }
        if (!detail && parent!=null && !forPackage && !local && !row.MissingLink && !row.PartiallyLoaded &&
            source.EndsWith(".a3d",StringComparison.OrdinalIgnoreCase))
            optional=optional.Branch(source,fieldsForOwner=>ReadOwnerFields(source,fieldsForOwner));
        string? identity = null;
        if (detail)
        {
            ReadPartStock(part,row,optional.Billet,token,loaded);
            if (row.Spec.Billet)
            {
                // Keep a single procurement position, even when the resulting
                // bodies have their own sheet/tube material or sheet features.
                composition.Add(row,parent);
                return;
            }
            if (parent != null && row.Problem == "")
                row.Occurrence = new PartOccurrence(row.ExportMarking, part.GetBool("LeftHandedCS"), unchangedWithoutCode);
            if (parent != null && row.Problem=="" && row.Spec.CheckBody)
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
                WithStockPart(composition,row,token,(saved,savedFeature)=>
                    ReadStockGeometry(saved,savedFeature,row,bodies,true,fields,optional,token),readingStock:true);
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
        else
        {
            using var full=checking ? As(part,"IFeature7") : null;
            ReadStockGeometry(part,full ?? feature,row,bodies,detail,fields,optional,token,initial,loaded,
                inspectLocalBodies && !detail);
        }

        if (detail && !row.AssemblyMachining && row.Occurrence.HasValue && row.Problem=="" &&
            row.Beam==null && row.BeamIssue.Length>0 && bodies.Count==1 && bodies[0].Amount.M3 is double installed)
        {
            try
            {
                if (ConfirmBeam(composition, row, fields[0], installed, token) is { } beam)
                {
                    row.SetBeam(beam);
                    row.Amount = bodies[0].Amount;
                }
            }
            catch (Exception ex) when (ex is UserInputException or IOException or UnauthorizedAccessException ||
                ex is COMException && !AssemblyUnavailableException.Shared(ex))
            {
                row.BeamIssue+=". Не удалось подтвердить исполнение исходной детали";
            }
        }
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
            {
                // Keep the block until the complete tree confirms a separate
                // failing component and all occurrences have been inspected.
                if (body.CheckedAssemblyBody && body.Problem=="") body.Problem=ComponentRow.InvalidModel;
                if (!StockChecks.Placeholder(body)) composition.Add(body, node);
            }
        }
        if (detail || !IsLoaded()) return;

        using var parts = part.RequireObject("Parts");
        int count = parts.GetInt("Count");
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            using var child = parts.RequireObject("Part", i);
            Visit(child, node, composition, fields, optional, path.Concat(new[] { i }).ToArray(), token, previous, forPackage, missing);
        }
    }

    private static string OperationName(ComDispatch operation)
    {
        var name=operation.GetOptional("Name") as string;
        if (string.IsNullOrWhiteSpace(name)) name=operation.GetOptional("Label") as string;
        return (name ?? "").Replace('\r',' ').Replace('\n',' ').Trim();
    }

    private (string Name,int Code,bool CheckBodies) InvalidOperation(ComDispatch owner,CancellationToken token)
    {
        static bool Unavailable(Exception ex) =>
            ex is InvalidCastException || ex is COMException && !AssemblyUnavailableException.Shared(ex);
        static int ErrorCode(ComDispatch obj)
        {
            try { return obj.GetInt("ObjectError"); }
            catch (Exception ex) when (Unavailable(ex)) { return 0; }
        }

        token.ThrowIfCancellationRequested();
        int code=0;
        bool inspected=false, clean=true;
        try { code=owner.GetInt("ObjectError"); }
        catch (Exception ex) when (Unavailable(ex)) { clean=false; }
        try
        {
            foreach (var obj in owner.GetOptionalObjects("ModelObjects",0))
            {
                token.ThrowIfCancellationRequested();
                bool isFeature=false;
                try
                {
                    using var operation=As(obj,"IFeature7");
                    isFeature=inspected=true;
                    if (operation.GetBool("Valid") || operation.GetBool("Excluded") ||
                        operation.GetBool("IsRollBacked")) continue;
                    clean=false;
                    int error=ErrorCode(operation);
                    if (code==0) code=error;
                    string name=OperationName(operation);
                    if (name.Length!=0) return (name,error,false);
                }
                // A model object need not implement IFeature7. Keep looking
                // without swallowing cancellation or a lost KOMPAS session.
                catch (Exception ex) when (Unavailable(ex)) { if (isFeature) clean=false; }
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { clean=false; }
        return ("",code,inspected && clean && code==0);
    }

    // A solid can still be marked Valid after one of its operations failed.
    // Only trust a complete, current history for this specific A3D body.
    private string? BodyHistoryProblem(ComDispatch body,CancellationToken token)
    {
        const int stale = 0x2 | 0x100000 | 0x200000; // ksFSRebuild, ksFSUpdateNeeded, ksFSBrokenLink
        static bool Current(ComDispatch feature) => feature.GetBool("Valid") &&
            feature.GetInt("ObjectError")==0 && (feature.GetInt("State") & stale)==0;
        try
        {
            using var feature=As(body,"IFeature7");
            if (!Current(feature) || feature.GetBool("Excluded") || feature.GetBool("IsRollBacked"))
                return "Перестройте тело";
            bool active=false;
            foreach (var obj in feature.GetOptionalObjects("SubFeatures",1,true,false))
            {
                token.ThrowIfCancellationRequested();
                using var operation=As(obj,"IFeature7");
                if (operation.GetBool("Excluded") || operation.GetBool("IsRollBacked")) continue;
                if (!Current(operation))
                {
                    string name=OperationName(operation);
                    return name.Length>0 ? name : "Проверьте операции тела";
                }
                active=true;
            }
            return active ? null : "Нет истории тела";
        }
        catch (Exception ex) when (ex is InvalidCastException ||
            ex is COMException && !AssemblyUnavailableException.Shared(ex)) { return "Не проверены операции тела"; }
    }

    private void WithStockPart(AssemblyComposition data,ComponentRow row,CancellationToken token,
        Action<ComDispatch,ComDispatch> inspect,bool readingStock=false)
    {
        using var original=ActiveAssembly(token,data);
        using var docs=application.RequireObject("Documents");
        WithComponentModel(docs,original,row,(_,_,part,feature,_,_)=>inspect(part,feature),readingStock,token:token);
    }

    private void ReadStockGeometry(ComDispatch part,ComDispatch feature,ComponentRow row,List<ComponentRow> bodies,
        bool detail,ComDispatch[] fields,StockFields optional,CancellationToken token,MaterialAmount? singlePart=null,
        bool? loaded=null,bool inspectLocalBodies=false)
    {
        ComDispatch? Length() => optional.Resolve().Length;
        if (detail)
        {
            try { ReadSheet(part, row, token); }
            catch (COMException) { /* Keep the sheet data already read, even if thickness is unavailable. */ }
        }
        // A single solid in an M3D normally inherits its part's material.
        // Bodies created directly in an A3D (or in a multi-solid part) own
        // their properties and must be exported independently.
        if (loaded ?? part.GetInt("LoadState") == 0)
        {
            var solids = feature.GetObjectsById(2010, "ResultBodies");
            foreach (var solid in Objects(solids))
            {
                token.ThrowIfCancellationRequested();
                using var body = As(solid, "IBody7", "BodyId");
                if (!body.GetBool("IsSolid")) continue;
                var bodyRow = ReadBody(body, row, fields[0]);
                if (!detail || solids is Array { Length: > 1 }) ReadFields(body, bodyRow, fields);
                if (!detail && !bodyRow.Purchased && bodyRow.Section != SpecificationSection.Materials)
                    bodyRow.CreatedByEasySteel = CreatedByEasySteel(body);
                bool multiple=solids is Array { Length: > 1 };
                if (detail && !multiple && row.Material.Length==0) row.Material=bodyRow.Material;
                if (bodyRow.SupplyKind == BlankKind.Hose)
                {
                    ReadHoseLength(body,bodyRow,Length());
                    bodies.Add(bodyRow);
                    continue;
                }
                // Query the resulting body, not the number of modelling operations.
                // One sheet operation can create several bends. An empty VARIANT means none.
                if (row.Sheet)
                {
                    using var features=As(body,"IFeature7","ModelObjects");
                    bodyRow.HasBends=features.GetOptionalObjects("ModelObjects",540).Any();
                    if (!multiple) row.HasBends=bodyRow.HasBends;
                }
                // The first volume of a newly loaded A3D occurrence can be empty.
                // Reading the part's inertia initializes its solid without a rebuild.
                // Keep the body's own volume for all geometric checks.
                if (detail && !multiple && !row.AssemblyMachining &&
                    (row.Spec.Sheet && !row.Sheet || row.Spec.FlatCandidate || row.FlangePart))
                    singlePart??=ReadAmount(part);
                // Reading the solid initializes the part's density in some
                // assemblies. Preserve this order even on a single bent sheet.
                if (bodyRow.Spec.CheckBody || detail && row.Spec.CheckBody)
                    bodyRow.Amount = ReadAmount(body);
                if (inspectLocalBodies && bodyRow.IsItem && bodyRow.Spec.CheckBody)
                {
                    string? issue=bodyRow.BodyId<=0 ? "Нет номера тела" :
                        !bodyRow.Amount.M3.HasValue ? "Нет объёма тела" : BodyHistoryProblem(body,token);
                    if (issue==null)
                    {
                        // Run the normal sheet/profile checks on this solid. Visit
                        // restores the block before adding it to the shared table.
                        bodyRow.CheckedAssemblyBody=true;
                        bodyRow.Problem="";
                    }
                    else
                    {
                        bodyRow.Problem="Не подтверждена заготовка тела · "+issue;
                        bodyRow.ModelHint=("",issue,false);
                    }
                }
                var stockRow=detail && !multiple ? row : bodyRow;
                if (stockRow.Problem=="" && SealProfile.Matches(stockRow))
                {
                    stockRow.Seal=ReadSeal(part,body,stockRow,optional,detail && !multiple,bodyRow.Amount.M3,token);
                    bodies.Add(bodyRow);
                    continue;
                }
                if (stockRow.IsItem && stockRow.BeamCandidate && !row.Sheet && stockRow.Problem=="")
                {
                    string? key=!detail && bodyRow.CreatedByEasySteel
                        ? SteelBodyIdentity(part,body,bodyRow,optional,BodyBounds(body)).Key : null;
                    var saved=optional.Current?.ReuseBody(optional.Previous,key);
                    stockRow.SetBeam(saved?.Beam ?? MeasureBeam(body,bodyRow,row,optional,detail && !multiple,token));
                    if (key!=null && saved==null && stockRow.Beam is { } beam && stockRow.BeamIssue=="")
                        optional.Current!.RememberBody(key,new ComponentInspections.BodyMeasure(beam));
                    bodies.Add(bodyRow);
                    continue;
                }
                if (bodyRow.Spec.Pipe || detail && row.Spec.Pipe)
                {
                    var target=detail && !multiple ? row : bodyRow;
                    var bounds=BodyBounds(body);
                    var spec=TubeProfile(row,bodyRow,target==row,bounds);
                    bool profile=target.NoDrawing && spec.ProfileSection!=null;
                    // A mitre can leave the global bounds unchanged. Check both ends
                    // even when the dimensions look right or the caption omits L.
                    (double? Length,bool Oblique) cut=profile
                        ? StockProfileCut(part,body,row,bodyRow,target,spec,bounds,optional,token) : default;
                    double? measured=profile ? cut.Length :
                        bounds is { } b ? spec.AxialMillimeters(b.X,b.Y,b.Z) : null;
                    if (measured==null && target==row && (spec.RoundPipe || spec.ProfileSection.HasValue))
                        measured=SweptTubeLength(part,body,spec,target,token);
                    if (spec.RoundPipe && target.NoDrawing && measured==null)
                    {
                        bool named=(StockChecks.CaptionLength(target.BodyName) ?? StockChecks.CaptionLength(target.Name))!=null;
                        measured=CylinderLength(body,spec,fullWalls:!named);
                    }
                    target.ObliqueTubeCut=cut.Oblique;
                    target.CaptionIssue=StockChecks.LengthIssue(target,measured);
                    StockChecks.TubeLength(bodyRow,ProfileLength(body,Length(),bodyRow),measured,
                        StockChecks.CaptionLength(bodyRow.BodyName));
                    if (target==bodyRow)
                        StockChecks.CheckTubeVolume(bodyRow, () => ConfirmStraightTube(body, bodyRow, token));
                }
                if ((bodyRow.Spec.RoundBar || detail && !multiple && row.Spec.RoundBar) &&
                    ProfileLength(body,Length(),bodyRow,detail && !multiple ? row.Spec : bodyRow.Spec) is double mm)
                    bodyRow.BarLengthMm=Math.Round(mm,6);
                var tubeStock=bodyRow.CreatedByEasySteel && bodyRow.IsItem && bodyRow.Problem=="" &&
                    (bodyRow.Spec.FlatCandidate || bodyRow.Spec.Pipe) ? BodyTube(body,bodyRow,optional.Resolve()) : null;
                if (tubeStock!=null)
                {
                    bodyRow.MissingTubeStock="Сечение или длина по свойствам металлопроката не подтверждены геометрией. В раскрой труб не включена";
                    if (tubeStock.Spec.RoundPipe)
                        InspectFlatBody(part,body,bodyRow,bodyRow.Amount.M3,inherited:tubeStock);
                    else
                    {
                        var cut=MeasureProfileTube(body,tubeStock.Spec,token);
                        if (cut.Length is double measured)
                        {
                            bool verified=false;
                            if (tubeStock.LocalProfile && !cut.Oblique)
                            {
                                try { verified=StraightProfileKey(body,tubeStock.Spec,token)!=null; }
                                catch (Exception ex) when (ex is UserInputException or InvalidCastException ||
                                    ex is COMException && !AssemblyUnavailableException.Shared(ex)) { }
                            }
                            tubeStock.Confirm(bodyRow,measured,verified);
                        }
                        if (bodyRow.NoDrawing) bodyRow.ObliqueTubeCut=cut.Oblique;
                    }
                }
                else if ((!detail || multiple) && !StockChecks.Placeholder(bodyRow) && (!row.Sheet || bodyRow.Spec.FlatCandidate || bodyRow.FlangePart))
                    InspectFlatBody(part, body, bodyRow, bodyRow.Amount.M3);
                else if (!multiple && (row.Spec.Sheet && !row.Sheet || row.Spec.FlatCandidate || row.FlangePart))
                {
                    // In an A3D the result body's inertia can belong to another
                    // embodiment. Only an unmachined single-body occurrence has
                    // an independent part volume for the very same geometry.
                    double? fallback=row.Occurrence.HasValue && row.Spec.Sheet && !row.FlangePart
                        ? singlePart?.M3 : null;
                    InspectFlatBody(part, body, row, bodyRow.Amount.M3, fallback);
                    if (row.Turned!=null) row.Amount=bodyRow.Amount;
                }
                bodies.Add(bodyRow);
            }
        }
        if (detail && bodies.Count == 1) row.ConfirmBentSheet();
        if (detail && bodies.Count == 1 && (row.Spec.BarStock || row.Spec.Sheet || row.Spec.RoundBar))
        {
            row.Amount = singlePart ?? ReadAmount(part);
            if (row.Amount.Kg == null) row.Amount = bodies[0].Amount;
            else if (row.Amount.DensityKgM3 == null)
                row.Amount = new MaterialAmount(row.Amount.Kg,row.Amount.M3,bodies[0].Amount.DensityKgM3);
            if (row.Spec.RoundBar && (ProfileLength(part,Length(),row) ?? bodies[0].BarLengthMm) is double bar)
                row.BarLengthMm=Math.Round(bar,6);
        }
        if (detail && row.Spec.Pipe && bodies.Count <= 1)
        {
            var solid=bodies.Count==1 ? bodies[0] : null;
            var property=row.ConfirmedProfile==null ? ProfileLength(part,Length(),row) : null;
            StockChecks.TubeLength(row,property ?? solid?.DeclaredLengthMm,solid?.MeasuredLengthMm,
                StockChecks.CaptionLength(solid?.BodyName ?? ""));
            if (row.TubePart && bodies.Count == 1)
            {
                ReadTubeFeatures(part, row);
                if (row.RoundPart && row.Dimensions == "" && (row.TubeFeatures.Threads > 0 || row.TubeFeatures.Chamfers > 0))
                    foreach (var obj in Objects(feature.GetObjectsById(2010, "ResultBodies")))
                    {
                        using var tube = As(obj, "IBody7");
                        if (tube.GetBool("IsSolid"))
                            StockChecks.TubeLength(row,null,ProfileLength(tube,null,row,row.Spec,true));
                    }
            }
            StockChecks.CheckTubeVolume(row);
        }
        if (detail && bodies.Count > 1 && row.Problem.Length == 0)
        {
            row.HasBodies = true;
            row.GaugeIssue=""; // Gauge is checked per resulting solid below.
            if (row.Sheet && bodies.Any(b => b.Spec.Sheet))
                MatchSheetBodies(part, row, bodies, token);
        }
        if (bodies.Count>0 && (BendRules.MetalSheet(row) || bodies.Any(BendRules.MetalSheet)))
            ReadRolledShells(part,row,bodies,detail);
        if (bodies.Count>1) DistinguishBodies(feature,bodies,token);
        if (detail && bodies.Count == 1 && row.Sheet && row.CanDxf && !row.FromSolid && !row.RolledShell)
        {
            // An occurrence may not expose its operations. Keep the choice available
            // in that case. The private projection always verifies the actual faces.
            if (!row.HasBends)
            {
                try
                {
                    using var sheet=As(part,"ISheetMetalContainer","SheetMetalJalousies");
                    row.HasLouvers=ActiveLouvers(sheet);
                }
                catch (COMException ex) when (!AssemblyUnavailableException.Shared(ex)) { }
                catch (InvalidCastException) { }
            }
            try { row.HasSheetChamfers = ActiveChamfers(part).Count > 0; }
            catch (COMException ex) when (!AssemblyUnavailableException.Shared(ex)) { row.HasSheetChamfers = true; }
            catch (InvalidCastException) { row.HasSheetChamfers = true; }
        }
    }

    private bool CreatedByEasySteel(ComDispatch body)
    {
        try
        {
            using var feature = As(body, "IFeature7", "SubFeatures");
            // ksMultiTree returns the operations of this particular solid in order.
            // Keep library operations intact. A later EasySteel cut or hole must
            // never turn a solid made by a different operation into a steel part.
            using var history = feature.GetOptionalObjects("SubFeatures", 1, true, false).GetEnumerator();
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
        using var keeper = As(body, "IPropertyKeeper", "GetPropertyValue");
        string name = body.Get<string>("Name").Trim();
        string raw = ReadProperty(keeper, material);
        return new ComponentRow
        {
            Kind = ComponentKind.Body, FileName = owner.FileName, Embodiment = owner.Embodiment, Occurrence = owner.Occurrence,
            FileTime = owner.FileTime, Stamp = owner.Stamp, BodyId = body.GetInt("BodyId"),
            BodyName = name, PartPath = owner.PartPath, PartReference = owner.PartReference,
            Name = name.Split(new[] { "@/" }, StringSplitOptions.None)[0].Trim(),
            Marking = body.Get<string>("Marking").Trim(), Material = raw, Problem = owner.Problem
        };
    }

    private void ReadSheet(ComDispatch part, ComponentRow row, CancellationToken token)
    {
        using var sheet = As(part, "ISheetMetalContainer", "SheetMetalBendUnfoldParameters",
            "SheetMetalBodies", "ConvertsToSheetMetals");
        using var parameters = sheet.RequireObject("SheetMetalBendUnfoldParameters");
        using var bodies = sheet.RequireObject("SheetMetalBodies");
        int count = bodies.GetInt("Count");
        row.Unfold = parameters.GetBool("IsCreated");
        // Keep the existing fallback when the occurrence does not expose its
        // feature tree. A fully inspected tree with only suppressed features
        // cannot establish that the finished part is sheet metal.
        row.Sheet=row.Unfold || count>0;
        var gauges=new List<double>();
        for (int i=0;i<count;i++)
        {
            token.ThrowIfCancellationRequested();
            using var operation=bodies.RequireObject("Item",i);
            using var feature=As(operation,"IFeature7","Excluded","IsRollBacked");
            if (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked")) continue;
            gauges.Add(operation.Get<double>("Thickness"));
        }
        if (gauges.Count!=0)
        {
            StockChecks.SheetGauges(row,gauges);
            return;
        }
        // No need to fetch the conversion collection for an active sheet body.
        using var converted = sheet.RequireObject("ConvertsToSheetMetals");
        int conversions=converted.GetInt("Count");
        if (count==0 && conversions==0) return;
        row.Sheet=true;
        for (int i=0;i<conversions;i++)
        {
            token.ThrowIfCancellationRequested();
            using var operation=converted.RequireObject("Item",i);
            using var feature=As(operation,"IFeature7","Excluded","IsRollBacked");
            if (!feature.GetBool("Excluded") && !feature.GetBool("IsRollBacked")) return;
        }
        row.Sheet=row.Unfold=false;
    }

    // A part can contain both stock and unrelated bodies. Only offer a body
    // for cutting when a sheet operation actually produced that solid.
    private void MatchSheetBodies(ComDispatch part, ComponentRow owner, List<ComponentRow> bodies, CancellationToken token)
    {
        using var sheet = As(part, "ISheetMetalContainer");
        var gauges=new Dictionary<ComponentRow,List<double>>();
        foreach (string collection in new[] { "SheetMetalBodies", "ConvertsToSheetMetals" })
        {
            using var operations = sheet.RequireObject(collection);
            int count = operations.GetInt("Count");
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                using var operation = operations.RequireObject("Item", i);
                using var feature = As(operation, "IFeature7");
                if (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked")) continue;
                foreach (var item in Objects(feature.GetObjectsById(2010, "ResultBodies")))
                {
                    using var solid = As(item, "IBody7");
                    token.ThrowIfCancellationRequested();
                    int id = solid.GetInt("FinalBodyId");
                    var body = bodies.Find(b => b.BodyId == id && b.Spec.Sheet);
                    if (body == null) continue;
                    body.Sheet = true;
                    body.Unfold = owner.Unfold;
                    if (collection=="SheetMetalBodies")
                    {
                        if (!gauges.TryGetValue(body,out var sizes)) gauges.Add(body,sizes=new List<double>());
                        sizes.Add(operation.Get<double>("Thickness"));
                    }
                }
            }
        }
        foreach (var pair in gauges) StockChecks.SheetGauges(pair.Key,pair.Value);
    }

    private static IEnumerable<ComDispatch> Objects(object? result) => ComDispatch.Objects(result);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (owner == null) ReleaseSession();
        else ClosePrivate(owner, ReleaseSession);
    }

    private static void ClosePrivate(PrivateKompas process, Action release) =>
        AssemblyWorker.CloseOwned(release, () => (process.Exited, process.ShutdownStatus));

    private void ReleaseSession()
    {
        try
        {
            if (savedSource != null) CloseSavedSource();
            legacy?.Dispose();
            Marshal.ReleaseComObject(library);
            application.Dispose();
        }
        finally
        {
            try { owner?.Dispose(); }
            finally
            {
                savedCopy?.Release(owner?.Exited == true);
                AssemblyScratch.RetryCleanup();
            }
        }
    }
}
