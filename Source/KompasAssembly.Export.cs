using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace KompasDrawingTools;

[Flags]
internal enum ExportOptions
{
    None = 0, BendAngles = 1, DebugFragment = 2, Mark = 4, RightAngles = 64,
    // An absent flag in existing layouts keeps the original thin lines.
    HideChamferLines = 256, BeforeLouvers = 512, BeforeDrilling = 1024,
    Preform = BeforeLouvers | BeforeDrilling,
    SheetPreparation = Preform | MaxThickness | RemoveChamfers,
    Sheet = BendAngles | RightAngles | DebugFragment | Mark,
    RemoveChamfers = 8, RemoveThreads = 16, Tube = RemoveChamfers | RemoveThreads, MaxThickness = 32, Allowance = 128
}

internal sealed partial class KompasAssembly
{
    // A direct export or a partial calculation need not follow a full review.
    // Reuse its geometry tests, including the exceptions for verified prisms
    // and unmachined tubes. A failed read cannot prove a difference.
    private void VerifyDuplicateGeometry(AssemblyComposition data,ProductionItem item,CancellationToken token)
    {
        item.VerifiedTube=SimpleTube(data,item.Row,token);
        if (item.Row.TubeBlank==null) return;
        try { item.VerifiedBlank=BlankSignature(data,item.Row,token); }
        catch (Exception ex) when (ex is not AssemblySourceException && !AssemblyUnavailableException.Shared(ex) &&
            ex is UserInputException or COMException or InvalidCastException)
        {
            // An unreadable execution cannot prove that two IGES files agree.
            item.VerifiedBlank=null;
        }
    }

    private void CheckOutputGeometry(AssemblyComposition snapshot,AssemblyComposition current,
        IEnumerable<ComponentRow> selected,CancellationToken token)
    {
        var candidates=new List<ProductionItem>();
        foreach (var row in ProductionBatch.DuplicateCandidates(snapshot.Positions,selected))
        {
            token.ThrowIfCancellationRequested();
            var item=new ProductionItem(row);
            candidates.Add(item);
            try
            {
                bool verified=snapshot.VerifiedSource(row,current);
                item.Geometry=Signature(snapshot,row,verified,token,out _);
                if (row.Kind==ComponentKind.Body && row.NoDrawing && row.FromSolid && row.CanDxf && !row.Sheet)
                    item.SetLayout(PreviewSheet(snapshot,row,ExportOptions.None,false,useCache:verified,token:token));
            }
            catch (Exception ex) when (ex is not AssemblySourceException && !AssemblyUnavailableException.Shared(ex) &&
                ex is UserInputException or COMException or InvalidCastException) { }
        }
        ProductionBatch.CheckGeometryConflicts(candidates,i=>VerifyDuplicateGeometry(snapshot,i,token));
    }

    internal void Export(AssemblyComposition snapshot, IReadOnlyList<ExportChoice> choices, string folder,
        CancellationToken token, Action<ExportChoice, ExportResult> completed, ProductionOptions? folders = null,
        Func<ExportChoice,string,bool>? confirmKeepThreads = null,ExportTargets? targets = null)
    {
        using var original = ActiveAssembly(token, snapshot);
        using var docs = application.RequireObject("Documents");
        CheckOutputSources(snapshot, original, docs, token);
        var current = ReadDocument(original, token, snapshot);
        snapshot.CheckCurrent(current);
        if (snapshot.Complete.IgnoringAssemblyChanges) current.SetIgnoreAssemblyChanges(true);
        CheckOutputSources(current, original, docs, token);
        CheckOutputGeometry(snapshot,current,choices.Where(c=>c.Selected).Select(c=>c.Row),token);
        targets ??= new ExportTargets(choices,folder,folders,keepBoth:true);
        foreach (var choice in choices.Where(c => c.Selected))
        {
            token.ThrowIfCancellationRequested();
            if (!original.GetBool("Active")) throw new UserInputException("Активная сборка сменилась. Выгрузка остановлена.");
            var result = new ExportResult();
            var effective = choice;
            try
            {
                var row = choice.Row;
                row.RequireExportableGeometry();
                var destination = targets[choice];
                void Verify()
                {
                    CheckOutputSources(snapshot, original, docs, token);
                    CheckSource(null, row);
                }
                Verify();
                bool verified = snapshot.VerifiedSource(row,current) && !original.GetBool("Changed");
                var ready = verified ? ReusableProjection(snapshot, choice) : null;
                bool plain = verified && AssemblyGeometryCache.PlainTube(choice);
                var tube = plain ? snapshot.Geometry.Tube(row) : null;
                if (ready != null || tube != null)
                {
                    using var open = docs.GetObject("Item", WorkingModel(row.FileName));
                    CheckSource(open, row);
                    WithCurrentPart(original, snapshot, row, token, null);
                    if (ComponentInspections.HashFile(row.FileName, row.FileTime) != row.SourceDigest)
                        throw new UserInputException("Файл модели изменился или недоступен. Обновите состав.");
                    if (ready != null)
                    {
                        result = SheetGeometryCache.CopyFlat(ready);
                        result.Notes.Add("Использована проверенная развёртка текущего сеанса.");
                        snapshot.Flats.RecordHit();
                    }
                }
                try
                {
                    if (tube != null)
                    {
                        destination.Publish(result, token, path => tube.Write(path,result), Verify);
                        result.Notes.Add("Использован проверенный IGES текущего сеанса.");
                    }
                    else if (result.Preview != null)
                        destination.Publish(result, token, path => WriteSheet(docs, original, choice, path, result), Verify);
                    else
                    {
                        AssemblyGeometryCache.IgesFile? converted = null;
                        if (verified && savedCopy != null && CanReadCopiedPlate(choice))
                            result = ReadCopiedPlate(docs, original, snapshot, current, row, token) ?? result;
                        destination.Publish(result, token, path =>
                        {
                            if (result.Preview != null) WriteSheet(docs, original, choice, path, result);
                            else ExportComponent(docs, original, choice, path, result, verifiedSource:verified, token:token, tree:snapshot);
                            if (plain) converted = snapshot.Geometry.Capture(row,result,path + ".igs");
                        }, Verify);
                        if (converted != null && result.Errors.Count == 0 && result.Files.Count == 1)
                            snapshot.Geometry.Remember(row, converted);
                        // Bend notices are recalculated from the flat on every use.
                        // Other converter warnings still disqualify it from caching.
                        if (verified && result.Preview != null && result.Errors.Count == 0 &&
                            !result.Warnings.Except(result.CheckBends(row)).Any())
                            snapshot.Flats.Put(row, choice.Options, false, SheetGeometryCache.CopyFlat(result));
                    }
                    if (verified) snapshot.Geometry.RememberSection(choice,result);
                }
                catch (TubePreparationException ex) when (choice.Iges && !choice.Dxf &&
                    choice.Options.HasFlag(ExportOptions.RemoveThreads) && result.Files.Count == 0 && confirmKeepThreads != null)
                {
                    token.ThrowIfCancellationRequested();
                    if (!confirmKeepThreads(choice,ex.Reason)) throw;
                    token.ThrowIfCancellationRequested();
                    if (!original.GetBool("Active"))
                        throw new UserInputException("Активная сборка сменилась. Повтор отменён.");
                    // Discard measurements of the blocked body. A fresh copy must
                    // pass the same checks, including the remaining chamfer option.
                    var retry = new ExportChoice(row, true, false, choice.Options & ~ExportOptions.RemoveThreads);
                    result = new ExportResult();
                    Verify();
                    destination.Publish(result,token,path=>ExportComponent(docs, original, retry, path, result, token:token),Verify);
                    if (result.Files.Count != 0 && result.Errors.Count == 0)
                    {
                        effective = retry;
                        if (verified) snapshot.Geometry.RememberSection(retry,result);
                        result.Warnings.Add(ex.Reason+" При повторной выгрузке IGES резьба сохранена.");
                    }
                }
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or AssemblySourceException) &&
                !AssemblyUnavailableException.Shared(ex))
            {
                if (result.Recovery.Count==0) result.Errors.Add(ex.Message);
                else result.Notes.Add("Выгрузка прервана. "+ex.Message);
            }
            catch (OperationCanceledException) when (result.Recovery.Count!=0)
            {
                // Forward the recovery paths even when cancellation interrupted a pair.
                completed(effective,result);
                throw;
            }
            result.Warnings.AddRange(StockChecks.Issues(choice.Row).Except(result.Warnings));
            completed(effective, result);
        }
    }

    // In a locked, read-only mirror, reopening an A3D for every plain
    // rectangular plate can contact its old network location each time.
    // Never infer a rectangle from the caption or reuse a cached contour.
    internal static bool CanReadCopiedPlate(ExportChoice choice)
    {
        var row = choice.Row;
        return choice.Dxf && !choice.Iges && choice.Options == ExportOptions.None &&
            row.Kind == ComponentKind.Body && row.FromSolid && row.Rectangle && row.Plate != null &&
            row.PartPath.Length > 0 && row.Occurrence == null && !row.AssemblyMachining &&
            !row.UsesCheckedBody && !row.PartiallyLoaded && row.CutChoice == null &&
            row.FileName.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase);
    }

    private ExportResult? ReadCopiedPlate(ComDispatch docs, ComDispatch original, AssemblyComposition snapshot,
        AssemblyComposition? current, ComponentRow row, CancellationToken token, bool details=false)
    {
        // Export always requires a second inspection. Interactive measurement
        // can verify the file and remeasure the live body in the saved copy.
        ExportResult? result;
        if (current!=null) result=snapshot.ReportRectangle(row,current,ExportOptions.None);
        else
        {
            if (savedCopy==null || !savedCopy.HasStamp(row.FileName,row.FileTime) ||
                !snapshot.ReadOnlyAtInspection || !snapshot.Complete.Inspections.Clean ||
                row.SourceChanged || row.MissingLink || row.BodyId<=0 || row.PartReference==0 ||
                row.SourceDigest==null || row.SourceDigest!=ComponentInspections.HashFile(row.FileName,row.FileTime))
                return null;
            result=new ExportResult { Dimensions=row.Plate!.Size };
        }
        if (result == null) return null;
        string working = WorkingModel(row.FileName);
        using var open = docs.GetObject("Item", working);
        if (open != null) return null;
        bool confirmed = false;
        try
        {
            WithCurrentPart(original, snapshot, row, token, part =>
            {
                using var versions = As(part, "IEmbodimentsManager");
                using var feature = As(part, "IFeature7");
                if (!string.Equals(part.Get<string>("FileName"), working, StringComparison.OrdinalIgnoreCase) ||
                    versions.GetInt("CurrentEmbodimentIndex") != row.Embodiment ||
                    part.GetBool("LeftHandedCS") || Convert.ToBoolean(part.Call("IsLocalResultExist", false)) ||
                    !feature.GetBool("Valid") || feature.GetInt("ObjectError") != 0) return;
                using var body = FindBody(original, feature, row, token);
                var amount = ReadAmount(body);
                if (!row.Amount.SameVolume(amount)) return;
                var check = row.ForBranch(1);
                var flat = InspectFlatBody(part, body, check, amount.M3);
                if (flat == null || !check.Rectangle || check.ModelThickness != row.ModelThickness ||
                    check.Blank != null || check.ProfileKey != null) return;
                if (details) result.Solid=SolidMesh(part,row,token);
                result.Preview = flat;
                confirmed = true;
            });
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException ||
            ex is COMException && !AssemblyUnavailableException.Shared(ex)) { return null; }
        token.ThrowIfCancellationRequested();
        if (!confirmed) return null;
        result.Notes.Add("Пластина БЧ · " + row.Plate!.Description);
        SessionDiagnostics.Note("Временная сборка · грани пластины подтверждены без открытия подсборки");
        return result;
    }

    // Reuse only native projections built from live CAD in this session.
    // Solid contours, multi-body, rolled and simplified geometry still go
    // through their independent face/feature verification during export.
    internal static ExportResult? ReusableProjection(AssemblyComposition snapshot, ExportChoice choice)
    {
        var row = choice.Row;
        if (!choice.Dxf || choice.Iges || row.Kind != ComponentKind.Part || !row.Sheet || row.FromSolid ||
            row.SourceDigest == null || row.RolledShell || row.HasLouvers || row.HasBodies || row.SourceChanged) return null;
        foreach (bool detailed in new[] { false, true })
            if (snapshot.Flats.Find(row, choice.Options, detailed) is ExportResult candidate &&
                !candidate.FromPreviewStore && candidate.Preview?.Closed == true &&
                candidate.Errors.Count == 0 && candidate.Warnings.Count == 0) return candidate;
        return null;
    }

    private void WriteSheet(ComDispatch docs, ComDispatch previous, ExportChoice choice,
        string destination, ExportResult result)
    {
        var flat = result.Preview!;
        result.Warnings.AddRange(result.CheckBends(choice.Row));
        ExportFiles.Write(result, destination + ".dxf", flat.Save);
        if (choice.Options.HasFlag(ExportOptions.DebugFragment) && result.Files.Count > 0)
            ExportFiles.Write(result, destination + ".frw", path => WriteFragment(docs, previous, flat, path));
    }

    // Use exactly the same private copy, embodiment and projection as export.
    // A null destination returns geometry to the viewer without publishing files.
    internal (string Size, ReviewIssue[] SheetIssues, BlankKind Kind, bool ChamferLines) MeasureSheet(AssemblyComposition snapshot, ComponentRow row, CancellationToken token = default)
    {
        var flat = PreviewSheet(snapshot, row, ExportOptions.None, false, interactive: true, token: token);
        return (flat.Dimensions, flat.CheckSheet(row), BlankTypes.For(row,flat.HasFolds), flat.Preview!.HasChamferLines);
    }

    internal ExportResult PreviewSheet(AssemblyComposition snapshot, ComponentRow row, ExportOptions options,
        bool details = true, bool useCache = true, bool interactive = false, PreviewMesh? currentModel = null,
        ExportResult? exported = null, CancellationToken token = default)
    {
        using var original = ActiveAssembly(token, snapshot);
        if (!row.CanDxf) throw new UserInputException("Обновите состав.");
        options |= row.Preparation;
        using var docs = application.RequireObject("Documents");
        // Saved previews never become a production input, even when promoted
        // to the in-memory cache. Cutting and reports require live CAD geometry.
        bool cleanPreview = interactive && useCache && !row.SourceChanged && !original.GetBool("Changed");
        if (!useCache || interactive && !cleanPreview) currentModel = null;
        ExportResult? Memory(bool detailed)
        {
            var value = useCache ? snapshot.Flats.Find(row, options, detailed) : null;
            if (!cleanPreview && value?.FromPreviewStore == true) return null;
            // A model saved unfolded needs the folded solid from a private copy.
            if (!interactive && details && value?.SourceUnfolded == true) return null;
            return value;
        }
        var cached = Memory(details);
        bool otherView = useCache && cached == null;
        if (otherView) cached = Memory(!details);
        if (useCache && exported?.Preview != null && !exported.FromPreviewStore && exported.Preview.Selection==row.CutChoice &&
            exported.Errors.Count == 0 && exported.FlatOptions == SheetGeometryCache.Flags(options) &&
            !(details && exported.SourceUnfolded))
        {
            cached = exported;
            otherView = details;
        }
        var store = cleanPreview && row.CutChoice==null && SheetGeometryCache.Flags(options) == ExportOptions.None ? snapshot.Flats.Storage : null;
        if (cached == null && snapshot.Flats.ReadStoredPreviews && store?.Find(row) is ExportResult stored)
        {
            snapshot.Flats.Put(row, options, false, stored);
            cached = stored;
            otherView = details;
        }
        if (cached != null)
        {
            try
            {
                using var open = docs.GetObject("Item", WorkingModel(row.FileName));
                CheckSource(open, row);
                var view = otherView ? SheetGeometryCache.CopyFlat(cached) : cached;
                if (otherView) view.Warnings.AddRange(cached.Warnings);
                WithCurrentPart(original, snapshot, row, token, otherView && details ? part =>
                {
                    // Same local coordinates as ReadPreview. Keep the geometry
                    // used for hover separate from the cached 1:1 projection.
                    try { view.Solid = currentModel ?? SolidMesh(part, row, token); }
                    catch (Exception ex) when (ex is UserInputException or COMException)
                    { view.Warnings.Add("Без изометрии · " + ex.Message); }
                } : null);
                if (otherView && details) snapshot.Flats.Put(row, options, true, view);
                snapshot.Flats.RecordHit();
                return view;
            }
            catch { snapshot.Flats.Forget(row); throw; }
        }
        // On a cache miss read the folded model with the projection. The
        // occurrence supplied by a review may itself be shown unfolded.
        if (!interactive) currentModel = null;
        if (useCache && details) WithCurrentPart(original, snapshot, row, token, null);
        var choice=new ExportChoice(row,false,true,options);
        bool needSolid=details && currentModel==null;
        var result=cleanPreview && savedCopy!=null && CanReadCopiedPlate(choice)
            ? ReadCopiedPlate(docs,original,snapshot,null,row,token,needSolid) : null;
        if (result==null)
        {
            result=new ExportResult();
            ExportComponent(docs,original,choice,null,result,needSolid,token:token,tree:snapshot);
        }
        if (details && currentModel != null) result.Solid = currentModel;
        if (useCache) snapshot.Flats.Put(row, options, details, result);
        store?.Save(row, result);
        return result;
    }

    internal ExportResult PreviewTube(AssemblyComposition snapshot, ComponentRow row, ExportOptions options, CancellationToken token = default)
    {
        using var original = ActiveAssembly(token, snapshot);
        if (!row.CanIges)
            throw new UserInputException("Обновите состав.");
        using var docs = application.RequireObject("Documents");
        var result = new ExportResult();
        ExportComponent(docs, original, new ExportChoice(row, true, false, options), null, result, true, token:token);
        return result;
    }

    private PreviewMesh SolidMesh(ComDispatch part, ComponentRow row, CancellationToken token = default)
    {
        var mesh = new PreviewMesh();
        ReadGeometry(part, row.Kind == ComponentKind.Body ? row : null, System.Numerics.Matrix4x4.Identity, 0, mesh, token);
        if (mesh.Indices.Count == 0) throw new UserInputException("Нет геометрии для предпросмотра.");
        return mesh;
    }

    private static void CheckSource(ComDispatch? existing, ComponentRow row)
    {
        if (!File.Exists(row.FileName) || File.GetLastWriteTimeUtc(row.FileName) != row.FileTime)
            throw new AssemblySourceException("Файл «"+Path.GetFileName(row.FileName)+"» изменился или недоступен. Обновите состав.");
        if (existing != null && existing.GetBool("Changed") &&
            !(row.ChangeApproved && string.Equals(existing.Get<string>("PathName"),row.FileName,StringComparison.OrdinalIgnoreCase)))
            throw new AssemblySourceException("Есть несохранённые изменения в «"+Path.GetFileName(row.FileName)+
                "». Проверьте модель и обновите состав.");
    }

    internal void CheckLayoutSources(StockPlan plan, CancellationToken token, int? sheetNumber = null)
    {
        using var docs=application.RequireObject("Documents");
        foreach (var row in plan.SheetLayouts(sheetNumber).SelectMany(s=>s.Board.Parts).Select(p=>p.Shape.Item.Row).Distinct())
        {
            token.ThrowIfCancellationRequested();
            using var open=docs.GetObject("Item",WorkingModel(row.FileName));
            CheckSource(open,row);
        }
    }

    private void ExportComponent(ComDispatch docs, ComDispatch original, ExportChoice choice, string? destination,
        ExportResult result, bool details = false, bool verifiedSource = false, CancellationToken token = default,
        AssemblyComposition? tree = null)
    {
        token.ThrowIfCancellationRequested();
        var row = choice.Row;
        var options = choice.Options;
        FlatParameters? inputs=null;
        bool readInsertion=false;
        bool proveSymmetry=false;
        // A plain IGES writes only the staged output. Never pass a live editor,
        // a different execution, an unfold or a simplification to this path.
        if (destination != null && !details && CanExportSavedIges(choice, verifiedSource))
        {
            using var existing = docs.GetObject("Item", WorkingModel(row.FileName));
            if (existing == null)
            {
                void VerifyFile()
                {
                    if (ComponentInspections.HashFile(row.FileName, row.FileTime) != row.SourceDigest)
                        throw new AssemblySourceException("Файл модели изменился или недоступен. Обновите состав.");
                }
                VerifyFile();
                if (TryReadSavedPart(docs, original, row, ExportSelected, null, result, token))
                {
                    VerifyFile();
                    return;
                }
            }
        }
        inputs = choice.Dxf && !choice.Iges && tree != null && CanFitFlat(row) && CanReadSavedPart(row)
            ? FlatInputs(original,tree,row,token) : null;
        void ExportCopy() => WithComponentModel(docs,original,row,ExportSelected,result:result,token:token,
            requireSymmetry: CanCheckReflectedBlank(choice) ? () => proveSymmetry=true : null);
        ExportCopy();
        if (readInsertion)
        {
            // The hidden editor is closed. Verify the live occurrence before
            // opening a fresh copy. Ordinary sheets need no second traversal.
            inputs=FlatInputs(original,tree!,row,token) ?? throw new UserInputException(SheetMismatch);
            ExportCopy();
        }

        void ExportSelected(ComDispatch doc,ComDispatch model,ComDispatch selected,ComDispatch feature,
            string source,bool privatePart)
        {
            token.ThrowIfCancellationRequested();
            using var body = row.Kind == ComponentKind.Body ? FindBody(doc, feature, row,token) : null;
            if (choice.Dxf && row.HasSheetVolume &&
                (readInsertion || !FlatParameters.SameVolume(row.Amount.M3,ReadAmount(selected).M3)))
            {
                if (!privatePart || choice.Iges || tree==null || proveSymmetry || row.PartPath.Length==0 ||
                    row.Embodiment!=0 || row.AssemblyMachining || row.ModelThickness is not (>0 and <double.PositiveInfinity) ||
                    !CanReadSavedPart(row) || !OneExecution(selected))
                    throw new UserInputException(SheetMismatch);
                if (!readInsertion) { readInsertion=true; return; }
                FitPrivateSheet(doc,model,selected,feature,source,inputs!,row,result,token);
            }
            if (choice.Iges && body != null && destination != null)
                ExportFiles.Write(result, destination + ".igs", path => WriteBody(docs, doc, model, body, path));
            else if (choice.Iges)
            {
                if (row.CheckTubeBlank)
                {
                    var blank=SelectTubeBlank(doc,model,selected,source,privatePart,row,token);
                    if (row.TubeBlank!=blank)
                        throw new AssemblySourceException("Изменился вариант «Развёртка» трубы. Обновите состав.");
                    if (blank is { } stock)
                        result.Notes.Add($"Вариант «Развёртка» выбранного исполнения · {ProductMaterial.Mm(stock.Length)} мм.");
                }
                if ((options & ExportOptions.Tube) != 0)
                {
                    if (!privatePart || !row.TubePart || doc.GetBool("ReadOnly"))
                        throw new UserInputException("Для исключения операций нужна временная копия детали.");
                    var before = TubeMesh(doc);
                    using var blankPart=row.TubeBlank.HasValue ? model.RequireObject("TopPart") : null;
                    SimplifyTube(model, blankPart ?? selected, choice, result);
                    var after = TubeMesh(doc);
                    before.CheckPassage(after, options);
                    if (destination == null)
                    {
                        result.Changes = before;
                        result.Solid = after;
                        before.HighlightDifference(after);
                        return;
                    }
                }
                else if (row.RoundPart)
                {
                    var size=TubeBounds(selected);
                    CheckTubeSize(selected,row,size,size,result);
                }
                if (destination == null)
                {
                    using var rebuilt = model.RequireObject("TopPart");
                    result.Solid = row.RoundPart && privatePart ? TubeMesh(doc) : SolidMesh(rebuilt, row, token);
                    return;
                }
                bool topology = row.NeedsIgesTopology;
                ExportFiles.Write(result, destination + ".igs",
                    path => WriteIges(doc, path, topology: topology), requireSolid: topology);
            }
            if (choice.Dxf)
            {
                CuttingDxf flat;
                if (row.FromSolid)
                {
                    // A single-body M3D is represented by its part row. For
                    // assemblies use the particular body verified by FindBody.
                    var check = row.ForBranch(1);
                    CuttingDxf? verified = null;
                    if (body != null) verified = InspectFlatBody(selected, body, check, ReadAmount(body).M3);
                    else verified = ReadSingleFlat(selected,feature,check,out _,token);
                    if (verified == null || row.Blank?.Key != check.Blank?.Key ||
                        check.Blank!=null && (!row.PrepareBlank || (options&check.Blank.Flag)==0) ||
                        row.Rectangle != check.Rectangle || row.ProfileKey != check.ProfileKey)
                    {
                        var fitted = privatePart && inputs!=null && body==null
                            ? FitPrivateFlat(doc,model,selected,feature,source,inputs,row,result,details,token) : null;
                        if (fitted==null)
                            throw new UserInputException((inputs==null
                                ? "Контур тела не подтверждён. Обновите состав. "
                                : "Контур вставки не подтверждён. Проверьте внешние переменные и исполнение детали. ") + check.FlatIssue);
                        flat=fitted;
                        // The failed first pass describes the default M3D, not the rebuilt insertion.
                        check=row;
                    }
                    else
                    {
                        flat = check.Flange?.Build(options.HasFlag(ExportOptions.Allowance),result.Notes) ?? verified;
                        if (details) result.Solid = SolidMesh(selected, row, token);
                    }
                    if (check.ProfileKey?.StartsWith("Chamfer/",StringComparison.Ordinal)==true)
                        result.Notes.Add("Односторонние фаски оставлены для обработки после резки. Контур по полной грани.");
                    else if (check.Flange==null) result.Notes.Add(check.Blank?.Description ?? (row.Plate != null ? "Пластина БЧ · " + row.Plate.Description :
                        "Контур реза по двум противоположным граням · толщина " + ProductMaterial.Mm(check.ModelThickness!.Value) + " мм"));
                }
                else
                {
                    // Building an unfold can change bend parameters and save a model.
                    if (!privatePart) throw new UserInputException("Для развёртки нужна временная копия детали.");
                    using var fittedSheet=readInsertion ? model.RequireObject("TopPart") : null;
                    flat = BuildUnfold(docs, doc, fittedSheet ?? selected, source, body, options, result, row, details, token,
                        proveSymmetry);
                }
                if (row.CutChoice is { } selection)
                {
                    flat=selection.Apply(flat);
                    result.Notes.Add(selection.Description);
                }
                var layout = new SheetLayout(flat);
                result.PlateWarning = StockChecks.PlateIssue(row, layout);
                if (result.PlateWarning.Length != 0) result.Warnings.Add(result.PlateWarning);
                result.Dimensions = result.PlateWarning == "" ? row.Plate?.Size ?? layout.Dimensions : layout.Dimensions;
                if (options.HasFlag(ExportOptions.Mark))
                {
                    if (string.IsNullOrWhiteSpace(row.ExportMarking))
                        result.Warnings.Add("Без маркировки — нет обозначения в модели.");
                    else
                    {
                        var letters = LoadLabel(docs, doc, true, row.ExportMarking, textOnly: true);
                        string? location = layout.Place(flat, letters);
                        if (location == null)
                            result.Warnings.Add("Без маркировки — недостаточно места даже при высоте 2,5 мм.");
                        else result.Notes.Add(location);
                    }
                }
                // Place lettering and arrows against the same projection in either mode.
                // Only the finished, private flat is filtered, before caching or publishing.
                if (flat.HasChamferLines)
                {
                    if (options.HasFlag(ExportOptions.HideChamferLines))
                    {
                        flat.HideChamferLines();
                        result.Notes.Add("Внутренние линии фасок скрыты.");
                    }
                    else result.Notes.Add($"Внутренние линии фасок перенесены на слой {CuttingDxf.ChamferLayer} тонкой линией.");
                }
                // The order report uses exactly the contour sent to the
                // converter, with no second opening of the part.
                result.FlatOptions = SheetGeometryCache.Flags(options);
                result.Preview = flat;
                if (destination == null) return;
                WriteSheet(docs, doc, choice, destination, result);
            }
        }
    }

    internal static bool CanCheckReflectedBlank(ExportChoice choice)
    {
        var row=choice.Row;
        return choice.Dxf && !choice.Iges && row.Kind==ComponentKind.Part && row.CanDxf &&
            row.Sheet && row.HasBends && !row.FromSolid && row.ModelThickness is >0 && !row.HasSheetChamfers &&
            !row.Preform && !row.RolledShell && !row.AssemblyMachining && row.CutChoice==null &&
            !row.SourceChanged && row.Embodiment==0 && row.ModelNumber is { Length: >0 } &&
            row.Occurrence is { UnchangedWithoutCode: false } occurrence &&
            string.Equals(row.ModelNumber,occurrence.Number,StringComparison.OrdinalIgnoreCase);
    }

    private static int ComponentEmbodiment(ComDispatch versions, ComponentRow row)
    {
        if (row.Occurrence is not PartOccurrence occurrence) return row.Embodiment;
        // The M3D document exposes IEmbodiment objects for the full tree.
        // Flag 7 keeps the embodiment and additional number, without the document code.
        string Number(int i) => ExportFiles.CleanMarking(versions.Call("GetEmbodimentMarking", i, 7, false) as string ?? "");
        bool LeftHanded(int i)
        {
            using var version = versions.RequireObject("Embodiment", i);
            return version.GetBool("LeftHandedCS");
        }
        bool IsChild(int child, int parent)
        {
            using var version = versions.RequireObject("Embodiment", child);
            using var owner = version.GetObject("Owner");
            using var source = versions.RequireObject("Embodiment", parent);
            return owner != null && owner.IsSameObject(source);
        }
        return occurrence.Resolve(row.Embodiment, versions.GetInt("EmbodimentCount"), Number, LeftHanded, IsChild);
    }

    // Reflection can change placement alone. Only the same indexed, uncoded
    // execution may use this exception, after rechecking its number in the M3D.
    private static bool SameComponentSide(ComDispatch current, PartOccurrence occurrence, bool left, bool sameIndex)
    {
        if (left == occurrence.LeftHanded) return true;
        if (!sameIndex || !occurrence.UnchangedWithoutCode) return false;
        ModelNumber(current, occurrence.Number, out bool same);
        return same;
    }

    // Moving an M3D to TEMP can make KOMPAS resolve its references over the network.
    // A read-only inspection must never borrow a user's existing document.
    internal static bool CanReadStockInPlace(ComponentRow row, bool readingStock, bool alreadyOpen, bool readingBeam = false) =>
        readingStock && !alreadyOpen &&
        (readingBeam ? !row.AssemblyMachining && row.Beam == null && row.BeamIssue.Length > 0 : row.AssemblyMachining) &&
        CanReadSavedPart(row);

    internal static bool CanExportSavedIges(ExportChoice choice, bool verifiedSource) =>
        verifiedSource && AssemblyGeometryCache.PlainTube(choice) && !choice.Row.CheckTubeBlank && choice.Row.AssemblyMachining &&
        choice.Row.SourceDigest != null && choice.Row.Occurrence is { UnchangedWithoutCode: true, Number.Length: > 0 } &&
        CanReadSavedPart(choice.Row);

    private static bool CanReadSavedPart(ComponentRow row) =>
        row.Kind == ComponentKind.Part && row.Occurrence.HasValue && row.FileTime != default && row.Problem.Length == 0 &&
        !row.SourceChanged && !row.MissingLink && !row.PartiallyLoaded &&
        row.FileName.EndsWith(".m3d", StringComparison.OrdinalIgnoreCase) && ComponentInspections.OnFixedDrive(row.FileName);

    // Keep this path separate from editing a private copy. No selection, rebuild
    // or save is permitted even when a different execution must be inspected.
    private bool TryReadSavedPart(ComDispatch docs, ComDispatch original, ComponentRow row,
        Action<ComDispatch,ComDispatch,ComDispatch,ComDispatch,string,bool> inspect, Func<ComDispatch,bool>? tryReadBeam, ExportResult? plainIges = null,
        CancellationToken token = default)
    {
        string working = WorkingModel(row.FileName);
        int messages = application.GetInt("HideMessage");
        return WithCleanup(() =>
        {
            application.Set("HideMessage", 2);
            token.ThrowIfCancellationRequested();
            ComDispatch? opened;
            try { opened = docs.Call("Open", working, false, true) as ComDispatch; }
            catch (COMException ex) when (!AssemblyUnavailableException.Shared(ex)) { return false; }
            using var doc = opened;
            if (doc == null) return false;
            if (doc.GetBool("Visible") || !string.Equals(doc.Get<string>("PathName"), working, StringComparison.OrdinalIgnoreCase))
                throw new UserInputException("КОМПАС вернул другой документ.");
            return WithCleanup(() =>
            {
                token.ThrowIfCancellationRequested();
                if (doc.GetInt("DocumentType") != PartType || !doc.GetBool("ReadOnly") || doc.GetBool("Changed"))
                    return false;
                CheckSource(doc, row);
                using var model = As(doc, "IKompasDocument3D");
                using var part = model.RequireObject("TopPart");
                using var versions = As(part, "IEmbodimentsManager");
                int active = versions.GetInt("CurrentEmbodimentIndex");
                // A mirror resolved to a child needs the geometry comparison on a copy.
                if (ComponentEmbodiment(versions, row) != row.Embodiment) return false;
                bool confirmed = true;
                if (tryReadBeam != null) confirmed = tryReadBeam(versions);
                else
                {
                    if (active != row.Embodiment || row.Occurrence is not PartOccurrence occurrence) return false;
                    bool left = part.GetBool("LeftHandedCS");
                    if (!SameComponentSide(versions, occurrence, left, sameIndex:true)) return false;
                    using var feature = As(part, "IFeature7");
                    if (!feature.GetBool("Valid") || feature.GetInt("ObjectError") != 0) return false;
                    if (plainIges != null)
                    {
                        ModelNumber(versions, occurrence.Number, out bool sameNumber);
                        if (!sameNumber) return false;
                    }
                    inspect(doc, model, part, feature, working, false);
                    if (plainIges != null)
                    {
                        if (!doc.GetBool("ReadOnly") || doc.GetBool("Visible") ||
                            !string.Equals(doc.Get<string>("PathName"), working, StringComparison.OrdinalIgnoreCase))
                            throw new AssemblySourceException("Документ детали изменился. Обновите состав.");
                        plainIges.VerifiedEmbodiment = (active, left);
                    }
                }
                if (versions.GetInt("CurrentEmbodimentIndex") != active)
                    throw new AssemblySourceException("Исполнение детали изменилось. Обновите состав.");
                CheckSource(doc, row);
                return confirmed;
            }, () => CloseHidden(doc, original));
        }, () => application.Set("HideMessage", messages));
    }

    // Register only files we created, on this CAD session. A name in TEMP
    // alone is not proof of ownership, even if it looks like our scratch name.
    private readonly HashSet<string> ownedPartCopies = new(StringComparer.OrdinalIgnoreCase);

    // Inspect stock, preview and publish using the same embodiment checks.
    private void WithComponentModel(ComDispatch docs, ComDispatch original, ComponentRow row,
        Action<ComDispatch,ComDispatch,ComDispatch,ComDispatch,string,bool> inspect, bool readingStock = false,
        ExportResult? result = null, string[]? assemblyFiles = null, Func<ComDispatch,bool>? tryReadBeam = null,
        CancellationToken token = default, Action? requireSymmetry = null, bool useLayout = true)
    {
        token.ThrowIfCancellationRequested();
        string working = WorkingModel(row.FileName);
        using var existing = docs.GetObject("Item", working);
        bool detail = string.Equals(Path.GetExtension(working), ".m3d", StringComparison.OrdinalIgnoreCase);
        // Inspect saved geometry only. An open editor may contain unapproved changes.
        CheckSource(readingStock && detail ? null : existing, row);
        if (result == null && assemblyFiles == null &&
            CanReadStockInPlace(row, readingStock, existing != null, tryReadBeam != null))
        {
            if (TryReadSavedPart(docs, original, row, inspect, tryReadBeam, token: token)) return;
            token.ThrowIfCancellationRequested();
            CheckSource(null, row);
        }

        // A private copy allows a different embodiment or an unfold operation
        // without changing the file used by KOMPAS or an open editor.
        bool copyAssembly=assemblyFiles!=null;
        (byte[] Data, string Library)? localized = null;
        bool retryOriginal = false;
        var images = detail ? DetailResources(original, working, token, useLayout, out localized) : Array.Empty<string>();
        using var mirror = copyAssembly || images.Length > 0 ? new AssemblyScratch() : null;
        string? scratch;
        if (detail)
        {
            string folder = images.Length == 0 ? Path.GetTempPath() : mirror!.PartFolder(working, images, token);
            scratch = Path.Combine(folder, "KDT-" + Guid.NewGuid().ToString("N") + ".m3d");
        }
        else scratch = mirror?.Copy(working,assemblyFiles!);
        string[]? retry=null;
        string source = working;
        int messages = application.GetInt("HideMessage");
        WithCleanup(() =>
        {
            if (scratch != null)
            {
                source = scratch;
                if (detail)
                {
                    if (localized is { } local)
                    {
                        using var stream = new FileStream(source, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                        ownedPartCopies.Add(source);
                        stream.Write(local.Data, 0, local.Data.Length);
                    }
                    else
                    {
                        File.Copy(working, source);
                        ownedPartCopies.Add(source);
                    }
                    File.SetAttributes(source, FileAttributes.Normal);
                }
            }
            // Even a hidden associative view can ask to write recalculated
            // mass properties. ksHideMessageNo must never become "Yes".
            application.Set("HideMessage", 2);
            token.ThrowIfCancellationRequested();
            ComDispatch? opened;
            try
            {
                opened = scratch == null && existing != null ? existing.Retain() :
                    docs.Call("Open", source, false, !detail) as ComDispatch;
            }
            catch (COMException ex) when (localized != null && !AssemblyUnavailableException.Shared(ex))
            {
                opened = null;
            }
            if (opened == null && localized != null)
            {
                // A rejected buffer is optional. Do not retry if the editor
                // appeared despite the error or this is no longer our process.
                using var pending = docs.GetObject("Item", source);
                if (pending == null && owner?.StillPrivate == true) { retryOriginal = true; return; }
            }
            using var doc = opened ?? throw new UserInputException("Не удалось открыть модель компонента.");
            bool owned = !doc.GetBool("Visible") && (scratch != null || existing == null) &&
                string.Equals(doc.Get<string>("PathName"), source, StringComparison.OrdinalIgnoreCase);
            if (!owned && (scratch != null || existing == null || !doc.IsSameObject(existing)))
                throw new UserInputException("КОМПАС вернул другой документ.");
            WithCleanup(() =>
            {
                token.ThrowIfCancellationRequested();
                if (doc.GetInt("DocumentType") != (detail ? PartType : AssemblyType))
                    throw new UserInputException("Тип модели не соответствует составу.");
                if (localized is { } local)
                {
                    if (!UsesLayout(doc, local.Library)) { retryOriginal = true; return; }
                    SessionDiagnostics.Note("Временная деталь · локальная библиотека оформления подтверждена");
                }
                // A referenced A3D can be recalculated as it opens, even read-only.
                // Inspect the flag here while this temporary editor still exists.
                if (scratch == null && owned) CheckSource(doc,row);
                if (copyAssembly && !doc.GetBool("ReadOnly"))
                    throw new UserInputException("Копия подсборки должна быть открыта только для чтения.");
                using var model = As(doc, "IKompasDocument3D");
                using var part = model.RequireObject("TopPart");
                using var versions = As(part, "IEmbodimentsManager");
                int index;
                bool reflectedBlank=false;
                try { index=ComponentEmbodiment(versions,row); }
                catch (UnresolvedMirrorException) when (requireSymmetry!=null && detail && owned && scratch!=null)
                {
                    // Only the sole, explicitly coded source may be unfolded for
                    // this check. A local rename or possible child stays ambiguous.
                    if (versions.GetInt("EmbodimentCount")!=1 || versions.GetInt("CurrentEmbodimentIndex")!=0 ||
                        !string.Equals(ModelNumber(versions,row.Marking,out _),row.ModelNumber,
                            StringComparison.OrdinalIgnoreCase)) throw;
                    index=0;
                    reflectedBlank=true;
                }
                // Never switch an editor for the source A3D, even if it is
                // hidden. Retry on an isolated copy after this scope closes.
                if (scratch==null && versions.GetInt("CurrentEmbodimentIndex")!=index)
                {
                    retry=AssemblyReferences(doc,part,working);
                    return;
                }
                void Select(ComDispatch manager, int target)
                {
                    token.ThrowIfCancellationRequested();
                    if (manager.GetInt("CurrentEmbodimentIndex") == target) return;
                    if (scratch == null || !owned)
                        throw new UserInputException("В сборке выбрано другое исполнение. Проверьте его в КОМПАСе.");
                    if (!Convert.ToBoolean(manager.Call("SetCurrentEmbodiment", target)) ||
                        manager.GetInt("CurrentEmbodimentIndex") != target)
                        throw new UserInputException("Не удалось открыть нужное исполнение.");
                    if (detail) SaveCopy(doc, scratch);
                }

                string? insertedShape = null;
                if (index == row.Embodiment) Select(versions, index);
                else
                {
                    // A child can also have different holes or dimensions.
                    // Check local meshes before accepting a change of handedness.
                    Select(versions, row.Embodiment);
                    using var inserted = model.RequireObject("TopPart");
                    insertedShape = SolidMesh(inserted, row, token).Signature();
                    using var manager = As(inserted, "IEmbodimentsManager");
                    Select(manager, index);
                }

                using var selected = model.RequireObject("TopPart");
                if (copyAssembly)
                {
                    using var current=As(selected,"IEmbodimentsManager");
                    if (current.GetInt("CurrentEmbodimentIndex")!=row.Embodiment)
                        throw new UserInputException("КОМПАС не подтвердил исполнение подсборки.");
                    result?.Notes.Add("Исполнение подсборки проверено на временной копии.");
                }
                (int Index, bool LeftHanded)? verified = null;
                if (row.Occurrence is PartOccurrence occurrence)
                {
                    using var current = As(selected, "IEmbodimentsManager");
                    bool left = selected.GetBool("LeftHandedCS");
                    bool sameSide = SameComponentSide(current, occurrence, left, index == row.Embodiment);
                    bool exactNumber = occurrence.UnchangedWithoutCode;
                    if (!exactNumber && (index != row.Embodiment || result != null && row.Kind == ComponentKind.Part))
                    {
                        // A free local name can keep its original index, but cannot prove a pair.
                        try
                        {
                            exactNumber = current.Call("GetCurrentEmbodimentMarking", 7, false) is string number &&
                                string.Equals(occurrence.Number,ExportFiles.CleanMarking(number),StringComparison.OrdinalIgnoreCase);
                        }
                        catch (COMException) when (index == row.Embodiment) { }
                    }
                    if (current.GetInt("CurrentEmbodimentIndex")!=index || (reflectedBlank
                        ? sameSide || !exactNumber
                        : !sameSide || index!=row.Embodiment && !exactNumber))
                        throw new UserInputException("КОМПАС не подтвердил исполнение и зеркальность детали.");
                    if (reflectedBlank) requireSymmetry!();
                    else if (row.Kind == ComponentKind.Part && exactNumber && occurrence.Number.Length != 0)
                        verified = (index,left);
                }
                using var feature = As(selected, "IFeature7");
                // A3D can be invalid because of a different component.
                // A checked local body is identified and rechecked by FindBody.
                if ((!feature.GetBool("Valid") && (detail || !row.UsesCheckedBody)) || feature.GetInt("ObjectError") != 0)
                    throw new UserInputException(copyAssembly ?
                        "Не подтверждена геометрия выбранного исполнения. Проверьте модель и связи подсборки." :
                        "Проверьте модель и внешние ссылки компонента.");
                if (insertedShape != null)
                {
                    if (SolidMesh(selected, row, token).Signature() != insertedShape)
                        throw new UserInputException("Не удалось подтвердить совпадение геометрии зеркального исполнения и вставленной детали. Проверьте исполнение в сборке.");
                    result?.Notes.Add($"Зеркальное исполнение подтверждено. Индекс в сборке {row.Embodiment}, для выгрузки {index}.");
                }
                token.ThrowIfCancellationRequested();
                inspect(doc,model,selected,feature,source,detail && owned);
                if (result != null) result.VerifiedEmbodiment = verified;
                if (!detail) CheckSource(copyAssembly ? existing : doc,row);
            }, () => { if (owned) CloseHidden(doc, original); });
        }, () => WithCleanup(() => application.Set("HideMessage", messages), () =>
        {
            if (detail && scratch != null && ownedPartCopies.Remove(scratch))
                WithCleanup(() => File.Delete(scratch), () => File.Delete(scratch + ".bak"));
        }));
        if (retryOriginal)
        {
            SessionDiagnostics.Note("Временная деталь · оформление не подтверждено · повтор без замены");
            WithComponentModel(docs, original, row, inspect, readingStock, result, assemblyFiles, tryReadBeam,
                token, requireSymmetry, useLayout: false);
        }
        else if (retry!=null)
            WithComponentModel(docs,original,row,inspect,readingStock,result,retry,token:token);
    }

    private void WriteBody(ComDispatch docs, ComDispatch host, ComDispatch model, ComDispatch body, string path)
    {
        // Copy one B-rep into a new, unsaved part. Hiding the rest of the
        // assembly would depend on the user's IGES visibility settings.
        using var target = docs.Call("Add", PartType, false) as ComDispatch ??
            throw new UserInputException("Не удалось создать временную деталь.");
        WithCleanup(() =>
        {
            using var dest = As(target, "IKompasDocument3D");
            using var top = dest.RequireObject("TopPart");
            using var container = As(top, "IModelContainer");
            using var copies = container.RequireObject("CopiesGeometry");
            using var copy = copies.Call("Add") as ComDispatch ??
                throw new UserInputException("Не удалось добавить копию геометрии.");
            copy.Set("ContextObjects", false);
            using var feature = As(top, "IFeature7");
            if (!Convert.ToBoolean(copy.Call("AddInitialObjectsFromExternalDocument", model, null, body)) ||
                !Convert.ToBoolean(copy.Call("Update")) || !feature.GetBool("Valid") ||
                Objects(feature.GetById(2010, "ResultBodies")).Count() != 1)
                throw new UserInputException("Не удалось выделить одно тело трубы.");
            WriteIges(target, path);
        }, () => CloseHidden(target, host));
    }

    private ComDispatch FindBody(ComDispatch host, ComDispatch feature, ComponentRow row,
        CancellationToken token = default)
    {
        foreach (var item in Objects(feature.GetById(2010, "ResultBodies")))
        {
            using var body = As(item, "IBody7");
            if (body.GetInt("BodyId") != row.BodyId) continue;
            using var properties = As(application, "IPropertyMng");
            using var material = properties.Call("GetProperty", host, 9d) as ComDispatch ??
                throw new UserInputException("Нет свойства «Материал».");
            // ReadBody has only the source properties. InspectFlatBody verifies
            // the measured thickness and profile again before writing the DXF.
            if (!body.GetBool("IsSolid") || ReadBody(body, row, material).SourceKey != row.SourceKey)
                throw new UserInputException("Свойства тела изменились. Обновите состав.");
            if (row.UsesCheckedBody)
            {
                if (BodyHistoryProblem(body,token) is string issue)
                    throw new UserInputException("Проверьте тело в КОМПАСе · "+issue);
                if (!row.Amount.SameVolume(ReadAmount(body)))
                    throw new UserInputException("Изменился объём тела. Обновите состав.");
            }
            return body.Retain();
        }
        throw new UserInputException("Исходное тело не найдено.");
    }

    // A secondary cleanup error must not hide the original CAD error or turn
    // cancellation into a failure of just one part. A lost CAD session still stops the batch.
    internal static T WithCleanup<T>(Func<T> operation, Action cleanup)
    {
        T result;
        try { result = operation(); }
        catch (Exception primary)
        {
            try { cleanup(); }
            catch (Exception extra) when (AssemblyUnavailableException.Shared(primary) ||
                !AssemblyUnavailableException.Shared(extra))
            {
                SessionDiagnostics.Note($"Временный документ · {primary.GetType().Name} 0x{primary.HResult:X8}" +
                    $" · завершение · {extra.GetType().Name} 0x{extra.HResult:X8}");
            }
            throw;
        }
        cleanup();
        return result;
    }

    private static void WithCleanup(Action operation, Action cleanup) =>
        WithCleanup(() => { operation(); return true; }, cleanup);

    private static void CloseHidden(ComDispatch document, ComDispatch previous)
    {
        WithCleanup(() =>
        {
            if (document.GetBool("Active")) previous.Set("Active", true);
        }, () =>
        {
            if (document.GetBool("Visible") || !Convert.ToBoolean(document.Call("Close", 0)))
                throw new UserInputException("Не удалось закрыть временный документ.");
        });
    }

    private void SaveCopy(ComDispatch doc, string path)
    {
        if (!AssemblyScratch.CanSavePart(path, ownedPartCopies) ||
            !string.Equals(doc.Get<string>("PathName"), path, StringComparison.OrdinalIgnoreCase) ||
            doc.GetBool("Visible") || doc.GetBool("ReadOnly"))
            throw new UserInputException("Временная копия модели недоступна.");
        doc.Call("Save");
        if (doc.GetBool("Changed")) throw new UserInputException("КОМПАС не сохранил временную копию.");
    }

    // After RebuildDocument some hidden M3D faces have no display tessellation.
    // Use the same solids converter on both sides of the tube comparison.
    private PreviewMesh TubeMesh(ComDispatch doc)
    {
        string file = Path.Combine(Path.GetTempPath(), "KDT-" + Guid.NewGuid().ToString("N") + ".stl");
        try
        {
            WriteIges(doc, file, true);
            using var reader = new BinaryReader(File.OpenRead(file));
            reader.ReadBytes(80);
            uint count = reader.ReadUInt32();
            var mesh = new PreviewMesh();
            if (count == 0 || count > 1500000 || reader.BaseStream.Length != 84 + count * 50L)
            {
                // Some converter profiles emit ASCII even with FormatBinary set.
                reader.BaseStream.Position = 0;
                using var text = new StreamReader(reader.BaseStream);
                string? line;
                while ((line = text.ReadLine()) != null)
                {
                    if (!line.TrimStart().StartsWith("vertex ", StringComparison.OrdinalIgnoreCase)) continue;
                    var p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    float Number(int n) => float.Parse(p[n], System.Globalization.CultureInfo.InvariantCulture);
                    if (p.Length != 4 || mesh.Points.Count >= 4500000) throw new InvalidDataException("Некорректная сетка трубы.");
                    mesh.Indices.Add(mesh.Points.Count);
                    mesh.Points.Add(new System.Numerics.Vector3(Number(1), Number(2), Number(3)));
                }
                if (mesh.Points.Count == 0 || mesh.Points.Count % 3 != 0)
                    throw new UserInputException("Не удалось прочитать сетку трубы.");
                return mesh;
            }
            for (int i = 0; i < count; i++)
            {
                reader.ReadBytes(12);
                for (int j = 0; j < 3; j++)
                {
                    mesh.Indices.Add(mesh.Points.Count);
                    mesh.Points.Add(new System.Numerics.Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()));
                }
                reader.ReadUInt16();
            }
            return mesh;
        }
        finally { File.Delete(file); }
    }

    private void WriteIges(ComDispatch doc, string path, bool mesh = false, bool topology = false)
    {
        // IKompasDocument.SaveAs("*.igs") can produce a native ZIP with an
        // IGES extension. API5 actually transfers the 3D model to C3D Converter.
        var api = Legacy();
        using var model = api.Call("TransferInterface", doc, 1, 0) as ComDispatch ??
            throw new UserInputException("Нет доступа к модели для IGES.");
        using var options = model.Call("AdditionFormatParam") as ComDispatch ??
            throw new UserInputException("Недоступны настройки IGES.");
        options.Call("Init");
        options.Set("format", mesh ? 6 : 4);
        if (mesh) options.Set("formatBinary", true);
        // API5 spells the flag this way. Keep the ordinary surface transfer
        // for other tubes. Sewing separate faces loses the seams of folded profiles.
        else if (topology) options.Set("topolgyIncluded", true);
        options.Set("lengthUnits", 1); // ksLUnMM
        options.Call("SetObjectsOptions", 0, true); // solids
        foreach (int option in new[] { 2, 4, 6, 10, 14, 16 }) options.Call("SetObjectsOptions", option, false);
        if (!Convert.ToBoolean(model.Call("SaveAsToAdditionFormat", path, options)))
            throw new UserInputException("КОМПАС не подтвердил преобразование модели.");
    }
}
