using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace KompasDrawingTools;

internal sealed class ProductionOptions
{
    internal SheetEdits[] Corrections = Array.Empty<SheetEdits>();
    internal SheetFormat[] Formats = Array.Empty<SheetFormat>();
    internal BlankSections Sections = BlankSections.Metal;
    internal bool Workbook, BlankReport, Cards, Report, A3, DetailedWorkbook;
    internal bool Pdo => Workbook && !Subset && !DetailedWorkbook;
    internal bool FullWorkbook, Subset, Volume, UseCutouts, SheetDxf;
    internal bool LayoutAutosave = true;
    internal double SheetGap = 3, Kerf = 2;
    internal ProductionOptions Copy()
    {
        var copy=(ProductionOptions)MemberwiseClone();
        copy.Levels=Levels.ToArray();
        return copy;
    }

    internal static ProductionOptions FromPreferences(Preferences? preferences,bool autosave)
    {
        var p=preferences;
        return new ProductionOptions
        {
            Naming=ExportNaming.Restore(p),
            LayoutAutosave=p?.LayoutAutosave ?? autosave,
            Levels=p?.ExportFolderLevels is { Length:3 } levels && levels.All(n=>n>=0 && n<Names.Length)
                ? levels.ToArray() : new[]{1,2,0},
            SheetGap=p?.ExportSheetGap is double gap && gap>=0 && gap<=1000 ? gap : 3,
            Kerf=p?.ExportKerf is double kerf && kerf>=0 && kerf<=1000 ? kerf : 2,
            UseCutouts=p?.ExportUseCutouts==true,
            SheetDxf=p?.ExportSheetDxf==true
        };
    }

    internal void SavePreferences(Preferences p)
    {
        Naming.SaveTo(p);
        p.ExportFolderLevels=Levels.ToArray();
        p.LayoutAutosave=LayoutAutosave;
        p.ExportSheetGap=SheetGap;
        p.ExportKerf=Kerf;
        p.ExportUseCutouts=UseCutouts;
        p.ExportSheetDxf=SheetDxf;
    }

    internal ProductionOptions ForOrder(bool subset, bool volume)
    {
        var result=Copy();
        result.Subset=subset;
        result.Volume=volume;
        result.Workbook=subset ? Workbook : FullWorkbook;
        return result;
    }
    internal readonly ExportHistory History=new();
    internal ExportNaming Naming = ExportNaming.Default;
    internal int[] Levels = { 0, 0, 0 };
    internal static readonly string[] Names = { "Нет", "Формат", "Марка материала", "Размер проката", "Толщина, мм" };

    internal string Folder(string root, ComponentRow row)
    {
        foreach (var group in Levels.Distinct())
        {
            string value = group switch
            {
                1 => row.CanDxf ? "DXF" : "IGES",
                2 => row.Spec.Grade.Length == 0 ? "Без марки" : row.Spec.Grade,
                3 => row.Spec.Stock,
                4 => ExportNaming.Thickness(row) is { Length: >0 } size ? size+" мм" : "Без толщины",
                _ => ""
            };
            if (value.Length != 0) root = Path.Combine(root, ExportFiles.SafeName(value));
        }
        return root;
    }

    internal static string Next(string dir, string name, string extension)
    {
        Directory.CreateDirectory(dir);
        string stem = Path.Combine(dir, ExportFiles.SafeName(name));
        string file = stem + extension;
        for (int n = 2; File.Exists(file); n++) file = stem + " (" + n + ")" + extension;
        return file;
    }
}

internal sealed class ProductionItem
{
    internal readonly ComponentRow Row;
    internal string Geometry = "";
    internal string? VerifiedTube, VerifiedBlank;
    internal BlankDrawing? PrintDrawing;
    internal string TechnologyIssue="";
    internal readonly ManualStock? Choice;
    internal BlankKind StockKind => Choice?.Kind ?? (PrintDrawing!=null ? BlankKind.Print3D :
        BlankTypes.For(Row.Spec.Sheet ? Row : VerifiedStock ?? Row,Layout?.HasFolds));
    internal bool InPurchase => StockKind==BlankKind.Unknown && Row.SupplyContext!="" &&
        Row.Problem=="" && Row.SheetIssue=="" && Row.MissingTubeStock=="" && Row.BeamIssue=="" && !Row.MissingLink;
    internal string StockReason
    {
        get
        {
            if (Choice!=null) return Choice.Description;
            if (PrintDrawing!=null) return "3D-печать по ТТ · "+PrintDrawing.Path;
            if (Row.Seal!=null) return Row.Seal.Description;
            if (StockKind!=BlankKind.Unknown || !Row.IsItem) return "";
            string reason=TechnologyIssue!="" ? TechnologyIssue :
                Row.Material=="" ? "Материал не задан" :
                Row.Turned is { } part && ManualStock.Available(Row)
                    ? part.Limits+". Выберите заготовку с припуском или готовую деталь в меню «Раскрой»" :
                ManualStock.Available(Row) && ManualStock.ReadyOnly(Row)
                    ? Row.StockReason+". Если деталь поступает целиком, выберите «Готовая деталь» в меню «Раскрой»" :
                Row.StockReason!="" ? Row.StockReason :
                "По материалу и геометрии нельзя установить способ изготовления";
            return (InPurchase ? "В составе узла. "+Row.SupplyContext+
                ". Уточните, требуется ли отдельное изготовление. " : "Не определён вид заготовки. ")+reason;
        }
    }
    internal ExportOptions LayoutOptions;
    internal ReviewIssues Issues { get; private set; } = new();

    internal ProductionItem ForReport()
    {
        // Placement may add warnings. Never feed a selection's notes into the
        // full inspection or duplicate the geometry obtained from KOMPAS.
        var copy=(ProductionItem)MemberwiseClone();
        copy.Issues=new ReviewIssues();
        copy.Issues.AddRange(Issues.Ordered());
        return copy;
    }
    internal ExportResult? Layout;
    internal bool ProjectionFailed { get; private set; }
    internal string InspectionError { get; private set; } = "";
    internal string SheetFailure
    {
        get
        {
            if (Row.SheetIssue.Length!=0) return Row.SheetIssue;
            if (Row.NeedsPreparation && !Row.PrepareBlank) return Row.BlankHint;
            if (InspectionError.Length!=0) return InspectionError;
            if (Row.SourceChanged && !Row.ChangeApproved) return Row.Warning;
            if (!Row.CanDxf) return "Нет листовой геометрии для развёртки";
            if (Layout?.Preview==null) return "Развёртка не получена. Проверьте модель и повторите построение";
            return Layout.Preview.Closed ? "Не определена площадь контура заготовки" : "Разомкнут контур развёртки";
        }
    }
    internal double? Area, OutsideArea, ProfileSectionMm2;
    internal ComponentRow? VerifiedStock;
    internal readonly ComponentRow CuttingRow;
    internal readonly List<FlatArea.Loop> Contours = new();
    internal string Size => Choice?.Length is double length ? ProductMaterial.Mm(length) :
        Layout?.Dimensions ?? Row.Dimensions;
    internal double? Millimeters => Choice?.Length ?? Row.Beam?.Length ?? Row.TubeLengthMm ?? (Row.CanIges && double.TryParse(Row.Dimensions.Replace(',', '.'),
        NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var mm) ? mm : (double?)null);
    internal double? Length => Millimeters / 1000;
    internal ProductionItem(ComponentRow row)
    {
        CuttingRow = Row = row;
        Choice=row.Manual;
        if (Choice==null) ProfileSectionMm2=row.TubeAreaMm2;
        if (Choice!=null)
        {
            CuttingRow=Choice.CuttingCopy(row);
            if (CuttingRow!=row) VerifiedStock=CuttingRow;
        }
        else if (row.CuttingTube is { } tube)
        {
            // A stock override must not change the source snapshot or enable IGES.
            CuttingRow=row.ForBranch(row.Quantity);
            CuttingRow.Material=tube.Material;
            if (tube.LocalProfile && row.TubeLengthMm is double length && length>0)
                ProfileSectionMm2=row.Amount.M3*1e9/length;
            else CuttingRow.Amount=default; // Inherited density belongs to the assembly.
            VerifiedStock=CuttingRow;
        }
        Issues.AddRange(ModelIssues(row));
        if (row.Preform && row.PrepareBlank) Issues.Add(row.PreparationNote,IssueLevel.Recommendation);
        if (!row.IsItem || row.Problem.Length > 0) return;
        if (row.CanIges && !Length.HasValue) Issues.Add("Не определена длина трубы");
        if ((row.CanIges || row.CanDxf) && !row.Amount.Kg.HasValue) Issues.Add("Нет массы в модели");
    }

    // Available immediately after reading the composition, before inspecting geometry.
    internal static IEnumerable<ReviewIssue> ModelIssues(ComponentRow row)
    {
        if (row.GeometryConflict.Length!=0) yield return new(row.GeometryConflict,IssueLevel.Error);
        if (row.ReportProblem) yield return new(row.Problem,IssueLevel.Error);
        var purchase = row.PurchaseIssue;
        if (purchase.Length != 0) yield return new(purchase);
        if (row.Purchased || row.Section == SpecificationSection.Materials || row.Problem.Length != 0) yield break;
        var warning = row.Warning;
        if (warning.Length != 0 && purchase.Length == 0) yield return ModelNotice(row,warning);
        if (!row.IsItem) yield break;
        foreach (var issue in StockChecks.Findings(row))
            if (issue.Level != IssueLevel.Warning || issue.Text != warning || purchase.Length != 0) yield return issue;
        if (row.Material.Length == 0) yield return new("Не задан материал");
        if (row.ExportMarking.Length == 0) yield return new("Нет обозначения");
        if (row.SheetIssue.Length>0 && row.SheetIssue!=warning)
            yield return new(row.SheetIssue,IssueLevel.Error);
        if (row.DensityIssue.Length>0 && row.DensityIssue!=warning) yield return new(row.DensityIssue);
        if (row.Spec.Sheet && !row.BaseDxf && row.SheetIssue=="") yield return new("Нет листовой геометрии для развёртки",IssueLevel.Error);
    }

    internal static ReviewIssue ModelNotice(ComponentRow row,string text) => new(text,
        text == StockChecks.SourceNotice ? IssueLevel.Recommendation :
        row.SheetIssue.Length != 0 && text == row.SheetIssue ? IssueLevel.Error : IssueLevel.Warning);

    internal void RecordInspectionFailure(Exception ex)
    {
        ProjectionFailed = Row.CanDxf && Layout == null;
        InspectionError=ex.Message;
        var failure = ReviewIssue.InspectionFailure(ex.Message,ex);
        Issues.Add(failure.Text,failure.Level);
    }

    internal void SetLayout(ExportResult result)
    {
        Layout = result;
        var flat = result.Preview!;
        Contours.Clear();
        Area = FlatArea.Measure(flat,Contours,out OutsideArea);
        Issues.AddRange(result.Warnings);
        if (!Area.HasValue) Issues.Add("Не удалось определить площадь по замкнутым контурам",IssueLevel.Error);
        Issues.AddRange(result.CheckSheet(Row));
        if (flat.Geometry.Any(c => c.Marking) && FlatArea.MarkIntersects(flat))
            Issues.Add("Маркировка пересекает контур или гиб",IssueLevel.Error);
    }
}

internal sealed class ProductionBatch
{
    internal readonly List<ProductionItem> Items = new();
    internal readonly ExportResult Output = new();
    internal readonly ComponentRow Product;
    private readonly IEnumerable<ComponentRow>? source;
    internal StockPlan? Plan;
    internal ProductionReports? Reports;
    internal ProductionBatch(ComponentRow product, IEnumerable<ComponentRow>? source = null) =>
        (Product,this.source)=(product,source);

    internal void PlanStock(ProductionOptions options,CancellationToken token)
    {
        Reports=null;
        Plan=StockPlan.Make(Items,source ?? Items.Select(i=>i.Row),options,token);
        Output.StockSummary=Plan.Summary;
        Output.StockDetails=Plan.Details;
        foreach (var note in Plan.Notes.Where(n=>n.Omitted && !n.Item.Issues.Contains(n.Note))) note.Item.Issues.Add(note.Note);
    }

    // One entry per position, including stock advice that does not prevent placement.
    internal IEnumerable<(ProductionItem Item, ReviewIssue[] Issues)> Review()
    {
        var notes = Plan?.Notes.Where(n=>!n.Omitted).ToLookup(n=>n.Item,n=>n.Finding);
        foreach (var item in Items)
        {
            if (notes == null || !notes.Contains(item)) yield return (item,item.Issues.Ordered());
            else
            {
                var list = new ReviewIssues();
                list.AddRange(item.Issues.Ordered());
                list.AddRange(notes[item]);
                yield return (item,list.Ordered());
            }
        }
    }

    // Both sides must have a usable projection of a named, verified M3D embodiment.
    // Placement, a suffix or a text note alone is insufficient.
    private static bool ConfirmedMirrors(ProductionItem first, ProductionItem second)
    {
        if (first.Row.FileName.Length == 0 ||
            !string.Equals(first.Row.FileName, second.Row.FileName, StringComparison.OrdinalIgnoreCase) ||
            first.Layout is not { FromPreviewStore: false, Errors.Count: 0, Preview.Closed: true, VerifiedEmbodiment: { } a } ||
            second.Layout is not { FromPreviewStore: false, Errors.Count: 0, Preview.Closed: true, VerifiedEmbodiment: { } b } ||
            a.Index == b.Index) return false;
        // An empty or marking-only projection also has no open endpoints.
        if (!first.Layout.Preview.Geometry.Any(c => c.Style == CuttingDxf.Cut) ||
            !second.Layout.Preview.Geometry.Any(c => c.Style == CuttingDxf.Cut)) return false;
        return a.LeftHanded != b.LeftHanded || FlatComparison.Mirrored(first.Layout.Preview, second.Layout.Preview);
    }

    // Ignore only triangulation differences. The two opposite faces of each
    // solid have already been checked in the common frame by InspectFlatBody.
    // A contour alone says nothing about a bend, a chamfer or a blind recess.
    private static bool IdenticalPrisms(ProductionItem a,ProductionItem b)
    {
        static bool Verified(ProductionItem item)
        {
            var row=item.Row;
            return row.Kind==ComponentKind.Body && row.NoDrawing && row.CanDxf && row.FromSolid &&
                !row.Sheet && !row.RolledShell && row.Blank==null && row.Flange==null && !row.AssemblyMachining &&
                (row.Rectangle || row.ProfileKey is { Length: >0 } key && !key.StartsWith("Chamfer/",StringComparison.Ordinal)) &&
                row.CutChoice==null && row.Spec.Grade.Length>0 && row.Spec.StockKey.Length>0 &&
                item.Layout is { FromPreviewStore:false, Errors.Count:0, HasFolds:false, Preview.Closed:true } result &&
                result.Preview.CutIssue.Length==0 && result.Preview.Geometry.All(c=>
                    c.Marking || c.Style==CuttingDxf.Cut && c.Kind is "LINE" or "ARC" or "CIRCLE") &&
                item.Area is >0 && row.ModelThickness is >0 && row.Amount.M3 is double volume &&
                Math.Abs(item.Area.Value*row.ModelThickness.Value/1000-volume)<=volume*1e-7;
        }
        if (!Verified(a) || !Verified(b) || a.Row.EmbodimentKey!=b.Row.EmbodimentKey ||
            a.Row.Spec.StockKey!=b.Row.Spec.StockKey || a.Row.ModelThickness!=b.Row.ModelThickness ||
            a.Row.Amount.Kg is not double mass || b.Row.Amount.Kg is not double other ||
            Math.Abs(mass-other)>mass*1e-7 || !a.Row.Amount.SameDensity(b.Row.Amount)) return false;
        string key=FlatComparison.CutKey(a.Layout!.Preview!,precise:true);
        return key.Length!=0 && key==FlatComparison.CutKey(b.Layout!.Preview!,precise:true);
    }

    // Check against the whole active composition, even for a single selected
    // row. Unrelated numbers never cause an extra geometry read.
    internal static IEnumerable<ComponentRow> DuplicateCandidates(IEnumerable<ComponentRow> source,
        IEnumerable<ComponentRow> selected)
    {
        var pending=new HashSet<ComponentRow>(selected.Where(r=>r.IsItem && r.GeometryConflict.Length==0));
        if (pending.Count==0) return Array.Empty<ComponentRow>();
        return source.Where(r=>r.IsItem && r.Problem.Length==0 && r.ExportMarking.Length>0)
            .GroupBy(r=>r.ExportMarking,StringComparer.OrdinalIgnoreCase)
            .Where(g=>g.Count()>1 && g.Any(pending.Contains)).SelectMany(g=>g);
    }

    internal static void CheckGeometryConflicts(IEnumerable<ProductionItem> known,Action<ProductionItem>? verify)
    {
        foreach (var group in known.GroupBy(i => i.Row.ExportMarking, StringComparer.OrdinalIgnoreCase))
        {
            if (!group.Skip(1).Any()) continue;
            // Different executions may have the same folded solid. Read the
            // actual export body only for numbers shared by several rows.
            if (!group.Any(i=>i.Row.TubeBlank.HasValue || i.Geometry.Length==0) &&
                !group.Select(i=>i.Geometry).Distinct().Skip(1).Any()) continue;
            if (verify!=null) foreach (var item in group) verify(item);
            bool measured = group.All(i => i.VerifiedTube != null);
            string Shape(ProductionItem i) => measured ? i.VerifiedTube! : i.Geometry;
            bool unknown = !measured && group.Any(i=>i.Geometry.Length==0);
            bool missingBlank = group.Any(i=>i.Row.TubeBlank!=null && string.IsNullOrEmpty(i.VerifiedBlank));
            bool Different(ProductionItem a,ProductionItem b) =>
                a.Row.TubeBlank?.Length!=b.Row.TubeBlank?.Length || a.VerifiedBlank!=b.VerifiedBlank ||
                Shape(a)!=Shape(b) && !IdenticalPrisms(a,b);
            foreach (var item in group)
            {
                var conflicts=group.Where(i=>i!=item && (unknown || missingBlank || Different(i,item)))
                    .Select(i=>i.Row.Description).Distinct().Take(5).ToArray();
                if (conflicts.Length==0) continue;
                if (item.Row.GeometryConflict.Length==0)
                {
                    string reason=missingBlank ? "Не удалось сверить развёртки труб с одним обозначением. Обновите состав" :
                        unknown ? "Не удалось сверить геометрию одного обозначения. Обновите состав" :
                        ComponentRow.DifferentGeometry;
                    item.Row.ReviewConflict=reason+" · "+string.Join(", ",conflicts);
                }
                item.Issues.Add(item.Row.GeometryConflict,IssueLevel.Error);
            }
        }
    }

    internal void CheckDuplicates(Action<ProductionItem>? verify=null)
    {
        var known = Items.Where(i => i.Row.IsItem && i.Row.Problem.Length==0 &&
            (verify!=null || i.Geometry.Length>0) && i.Row.ExportMarking.Length>0).ToArray();
        CheckGeometryConflicts(known,verify);
        var sheets = Items.Where(i => i.Layout?.Preview != null && i.Row.ExportMarking.Length > 0 &&
            i.Row.Spec.StockKey.Length > 0 && i.Row.Spec.Thickness.HasValue && i.Row.Spec.Grade.Length > 0);
        foreach (var material in sheets.GroupBy(i => i.Row.Spec.StockKey).Where(g => g.Count() > 1))
        foreach (var group in material.GroupBy(i => FlatComparison.CutKey(i.Layout!.Preview!)).Where(g => g.Key.Length > 0))
        foreach (var item in group)
        {
            var alike = group.Where(i => (item.Geometry == "" || item.Geometry != i.Geometry) &&
                !i.Row.ExportMarking.Equals(item.Row.ExportMarking, StringComparison.OrdinalIgnoreCase) &&
                !ConfirmedMirrors(item, i))
                .Select(i => i.Row.Description).Distinct().Take(5).ToArray();
            if (alike.Length > 0) item.Issues.Add("Совпадает контур реза · проверьте гибы и обработку · " + string.Join(", ", alike));
        }
        foreach (var group in known.GroupBy(i => i.Geometry))
        foreach (var item in group)
        {
            var others = group.Where(i => !i.Row.ExportMarking.Equals(item.Row.ExportMarking, StringComparison.OrdinalIgnoreCase) &&
                !ConfirmedMirrors(item, i));
            string? Reason(ProductionItem other)
            {
                if (string.Equals(other.Row.FileName, item.Row.FileName, StringComparison.OrdinalIgnoreCase))
                {
                    if (other.Row.Embodiment != item.Row.Embodiment &&
                        FlatComparison.Mirrored(item.Layout?.Preview, other.Layout?.Preview))
                        return "Зеркальные контуры · проверьте исполнение";
                    // The first occurrence of a shared row may itself be reflected.
                    // Use the same distinction as the quantity and export key.
                    if (item.Row.Occurrence is PartOccurrence a && other.Row.Occurrence is PartOccurrence b &&
                        a.SeparateSide != b.SeparateSide)
                        // A specific selection or geometry failure has already been reported on its position.
                        return item.ProjectionFailed || other.ProjectionFailed ? null : "Зеркальное размещение · проверьте исполнение";
                }
                return "Совпадает геометрия при разных обозначениях";
            }
            foreach (var matches in others.GroupBy(Reason).Where(g => g.Key != null))
                item.Issues.Add(matches.Key + " · " + string.Join(", ", matches.Select(i => i.Row.Description).Distinct().Take(5)));
        }
    }

    internal StockWorkbook.Book BlankDocument(ProductionOptions options,CancellationToken token)
    {
        var report=(Reports?.Blanks ?? BlankReportRow.Build(Items,token)).Where(options.Sections.Includes).ToList();
        var components=options.Sections.Components(Items.Select(i=>i.Row),options.Volume);
        if(report.Count==0 && components.Count==0)
            throw new UserInputException(BlankSections.EmptyHint(Items.Any(i=>i.Row.IsItem)));
        int missing=report.Count(r=>!r.MassKg.HasValue);
        Output.StockSummary=report.Count==0 ? $"Комплектующие · позиций {components.Sum(g=>g.Rows.Count)}" :
            $"Заготовки · позиций {report.Count} · штук {report.Sum(r=>r.Quantity)} · без расчёта массы {missing}";
        int incomplete=Plan?.MissingModels ?? StockPlan.CountMissingModels(Items,source);
        if(incomplete!=0) Output.StockSummary+=" · "+StockPlan.Incomplete(incomplete);
        return StockWorkbook.BlankReport(Product,report,token,components:components,inspection:Plan,missingModels:incomplete);
    }

    internal const string MissingRadius="Не определён внутренний радиус гиба";

    internal static bool MissingBendRadius(ExportResult flat) =>
        flat.Bends.Any(b=>b.InnerRadius is not double radius || !(radius>0 && radius<double.PositiveInfinity));

    internal static string? CardIssue(ProductionItem item)
    {
        if (item.Row.GeometryConflict.Length!=0) return item.Row.GeometryConflict;
        var result=item.Layout;
        if(result?.Preview==null) return item.SheetFailure;
        int axes=result.Preview.Geometry.Count(c=>c.Style==CuttingDxf.Fold);
        if(axes==0) return "На развёртке нет линий гиба";
        if(MissingBendRadius(result)) return MissingRadius;
        if(result.Bends.Count!=axes) return "Не все линии гиба сопоставлены с моделью";
        if(result.Solid==null) return "Не удалось построить изометрию детали";
        return null;
    }

    internal void WriteDocuments(string target, ProductionOptions options, CancellationToken token, bool summary = false,
        Action? beforePublish = null)
    {
        if (options.Workbook || options.SheetDxf || options.Report || summary) PlanStock(options,token);
        if (options.BlankReport)
        {
            try
            {
                var book=BlankDocument(options,token);
                ExportFiles.Write(Output,new ReportFile(ReportKind.Blanks).Next(target,Product),
                    file=>book.Save(file,token),beforePublish);
            }
            catch(UserInputException e) when(e is not AssemblySourceException) { Output.Errors.Add(e.Message); }
        }
        if (options.Workbook)
        {
            if (Items.Count == 0) Output.Errors.Add("Нет позиций для ведомости");
            else if (options.Pdo)
            {
                Reports=new ProductionReports(this,token);
                Reports.WriteExcel(target,true,Output,token,beforePublish);
            }
            else
            {
                var kind=!options.Subset ? ReportKind.Detailed : Items.All(i=>i.Row.Section==SpecificationSection.Materials)
                    ? ReportKind.Material : ReportKind.Selected;
                ExportFiles.Write(Output,new ReportFile(kind).Next(target,Product),
                    file=>StockWorkbook.Write(file,this,token),beforePublish);
            }
        }
        if (options.SheetDxf && Plan!.Sheets>0) WriteSheetFiles(target,Plan,token,options.Naming,beforePublish:beforePublish);
        if (options.Cards)
        {
            foreach(var item in Items.Where(i=>i.Row.CanDxf))
            {
                token.ThrowIfCancellationRequested();
                if(item.Layout?.HasFolds==false) continue;
                if(CardIssue(item) is string reason)
                {
                    Output.SkippedCards.Add("Карта пропущена · "+item.Row.Description+" · "+reason);
                    continue;
                }
                ExportFiles.Write(Output,new ReportFile(ReportKind.Cards,item.Row).Next(target,Product),
                    file=>ShopPdf.CardPages(item,Product,options.A3).Save(file,token),beforePublish);
            }
        }
        if (options.Report)
            ExportFiles.Write(Output,new ReportFile(ReportKind.Inspection).Next(target,Product),
                file=>ShopPdf.ReportPages(this).Save(file,token),beforePublish);
    }

    internal void WritePreview(string target,StockPlan plan,CancellationToken token,int? sheetNumber=null,
        Action? beforePublish = null,ExportNaming? naming=null)
    {
        if (sheetNumber is int n)
        {
            var sheet=plan.SheetLayouts(n).Single();
            Output.StockSummary=$"Лист № {n} из {plan.Sheets} · заготовок {sheet.Board.Parts.Count}";
            Output.StockDetails=Output.StockSummary+" · "+sheet.Group.Name+Environment.NewLine+plan.Parameters;
        }
        else
        {
            Output.StockSummary=plan.Summary;
            Output.StockDetails=plan.Details;
        }
        WriteSheetFiles(target,plan,token,naming ?? ExportNaming.Default,sheetNumber,beforePublish);
    }

    private void WriteSheetFiles(string target,StockPlan plan,CancellationToken token,ExportNaming naming,int? sheetNumber=null,
        Action? beforePublish = null)
    {
        var layouts=plan.SheetLayouts(sheetNumber).ToArray();
        foreach (var (number,group,board) in layouts)
        {
            token.ThrowIfCancellationRequested();
            // A saved preview can predate the most recent product check.
            foreach (var part in board.Parts) part.Shape.Item.Row.RequireExportableGeometry();
            if (!SheetNester.Valid(board,group.Length-2*StockPlan.Edge,group.Width-2*StockPlan.Edge,plan.Gap,plan.HasCutouts))
                throw new UserInputException($"Лист {number} не прошёл проверку границ и зазоров.");
        }
        string name=plan.Subset ? "Раскрой DXF (выбор)" : "Раскрой DXF";
        if (sheetNumber.HasValue) name+=$" (лист {sheetNumber:D2})";
        if (plan.Notes.Any(n=>n.Omitted && n.Item.Row.Spec.Sheet)) name+=" (неполный)";
        if (layouts.Length==0) return;
        // Only expose the final directory in one rename, on the same volume.
        // Never remove or merge an existing job, even after a concurrent run.
        // The staging directory and the converter's temporary DXF must fit
        // at the same time. Never shorten a material name or omit the warning.
        string Title(int number, StockGroup group) => $"{number:D2} _ {naming.SheetMaterial(group)}";
        string prefix = Path.Combine(target, "Не завершено ");
        int longest = layouts.Max(x => ExportFiles.SafeName(Title(x.Number, x.Group)).Length);
        int fileBudget = 1 + Math.Max(32, longest) + ".dxf".Length;
        string stage;
        do
        {
            token.ThrowIfCancellationRequested();
            stage = prefix + (prefix.Length + 32 + fileBudget < 260 ?
                Guid.NewGuid().ToString("N") : Path.GetRandomFileName());
        } while (Directory.Exists(stage) || File.Exists(stage));
        if (stage.Length + fileBudget >= 260)
        {
            Output.Errors.Add("Раскрой не выгружен. Выберите папку с более коротким путём.");
            return;
        }
        var pending=new ExportResult { Staged=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase) };
        var verified=new Dictionary<string,(long Length,DateTime Modified,byte[] Digest)>(StringComparer.OrdinalIgnoreCase);
        bool published=false;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? interrupted=null;
        try
        {
            Directory.CreateDirectory(stage);
            foreach (var (number,group,board) in layouts)
            {
                token.ThrowIfCancellationRequested();
                string title=Title(number, group);
                string file=ProductionOptions.Next(stage,title,".dxf");
                ExportFiles.Write(pending,file,temp=>CuttingDxf.SaveSheet(temp,group,board,token),beforePublish);
                if (pending.Errors.Count!=0)
                {
                    Output.Errors.AddRange(pending.Errors.Select(e=>"Раскрой не выгружен · "+title+" · "+e));
                    return;
                }
                var info=new FileInfo(file);
                verified.Add(file,(info.Length,info.LastWriteTimeUtc,pending.Staged[file]));
            }
            token.ThrowIfCancellationRequested();
            beforePublish?.Invoke();
            if ((File.GetAttributes(stage)&FileAttributes.ReparsePoint)!=0 ||
                pending.Files.Count!=layouts.Length || Directory.EnumerateFileSystemEntries(stage).Count()!=layouts.Length ||
                verified.Keys.Any(file=>!Unchanged(file,token)))
                throw new IOException("Состав временной папки изменился. Повторите выгрузку.");
            string folder=Path.Combine(target,name);
            for (int n=2; Directory.Exists(folder) || File.Exists(folder);n++)
            {
                token.ThrowIfCancellationRequested();
                folder=Path.Combine(target,name+" ("+n+")");
            }
            token.ThrowIfCancellationRequested();
            if (pending.Files.Any(f => Path.Combine(folder, Path.GetFileName(f)).Length >= 260))
                throw new PathTooLongException("Выберите папку с более коротким путём.");
            Directory.Move(stage,folder);
            published=true;
            Output.Files.AddRange(pending.Files.Select(f=>Path.Combine(folder,Path.GetFileName(f))));
        }
        catch (Exception ex) when (ex is OperationCanceledException or AssemblySourceException)
        {
            // Unwind the original cancellation only after verifying cleanup.
            // If a changed file remains, the folder needs immediate attention.
            interrupted=System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Output.Errors.Add("Раскрой не выгружен · "+ex.Message);
        }
        finally
        {
            Output.StockSummary+=" · DXF раскроя "+(published ? layouts.Length : 0);
            if (!published && Directory.Exists(stage))
            {
                // Delete only this run's untouched files, never the directory tree.
                try
                {
                    if ((File.GetAttributes(stage)&FileAttributes.ReparsePoint)!=0)
                        throw new IOException("Путь к временной папке изменился.");
                    foreach (string file in verified.Keys)
                        if (Unchanged(file)) File.Delete(file);
                    Directory.Delete(stage);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    var retained=pending.Files.Where(File.Exists).Select(Path.GetFileName)
                        .Concat(pending.Recovery.Select(issue=>Path.GetFileName(issue.FileName)));
                    string remains=string.Join(Environment.NewLine,retained.Distinct(StringComparer.OrdinalIgnoreCase));
                    string message="Раскрой не выпущен. Проверьте незавершённую папку до повторной выгрузки.\r\n"+
                        stage+"\r\n"+remains+"\r\n"+ex.Message;
                    Output.Errors.Add(message);
                    throw new UserInputException(message);
                }
            }
        }
        interrupted?.Throw();

        bool Unchanged(string file,CancellationToken check=default)
        {
            var current=new FileInfo(file);
            var original=verified[file];
            return current.Exists && (current.Attributes&FileAttributes.ReparsePoint)==0 &&
                current.Length==original.Length && current.LastWriteTimeUtc==original.Modified &&
                ExportFiles.Digest(file,check).SequenceEqual(original.Digest);
        }
    }
}

internal sealed partial class KompasAssembly
{
    internal ProductionBatch InspectProduct(AssemblyComposition data, Dictionary<ComponentRow,ExportOptions> choices,
        bool check, bool sheets, CancellationToken token, Action<string> status,
        Dictionary<ComponentRow,ExportResult>? exported = null, bool cards = false, bool blankReport = false,
        bool prepareVersion = false, Action<string,string,int,int>? progress = null)
    {
        status("Сверка состава перед подготовкой…");
        var current = Read(token, data);
        data.CheckCurrent(current);
        if (!check || choices.Count!=data.PositionCount) CheckOutputGeometry(data,current,choices.Keys,token);
        var batch = new ProductionBatch(data.Product,data.Rows);
        int total=choices.Keys.Count(r=>r.CanDxf && r.IsItem && r.Problem.Length==0), number=0, initialHits=data.Flats.Hits;
        void StartItem(string stage,ComponentRow item,int index,int count)
        {
            if (progress!=null) progress(stage,item.Description,index-1,count);
            else status($"{stage} · {index} из {count} · {item.Description}");
        }
        foreach (var pair in choices)
        {
            token.ThrowIfCancellationRequested();
            var row = pair.Key;
            var i = new ProductionItem(row) { LayoutOptions=pair.Value | row.Preparation };
            batch.Items.Add(i);
            if (check) StartItem("Проверка позиций",row,batch.Items.Count,choices.Count);
            if (!row.IsItem || row.Problem.Length != 0) continue;
            bool verified = data.VerifiedSource(row,current);
            PreviewMesh? model = null;
            // Collect signatures inside the existing pair of tree checks.
            // Snapshot still verifies the live tree after the documents are
            // written and retries any missing signature under its normal rules.
            if (check || prepareVersion && verified)
            {
                try
                {
                    if (!check) status("Подготовка версии · " + row.Description);
                    i.Geometry = Signature(data,row,verified,token,out model);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (check) i.Issues.Add("Проверка геометрии · " + ex.Message,IssueLevel.Error);
                }
            }
            try
            {
                if (row.CanDxf && (check || sheets))
                {
                    if (!check || progress==null) StartItem("Подготовка развёрток",row,++number,total);
                    // The export already has the native contour, bends and markings.
                    // Only bend cards need the folded solid in addition to the flat.
                    ExportResult? saved = null;
                    if (verified) exported?.TryGetValue(row,out saved);
                    // A checked batch may be used to write cards later.
                    bool solid = (check || cards) && row.HasBends && !row.FromSolid;
                    var rectangle=blankReport && !check && !cards && exported==null
                        ? data.ReportRectangle(row,current,i.LayoutOptions) : null;
                    i.SetLayout(rectangle ?? PreviewSheet(data,row,i.LayoutOptions,solid,useCache:verified,
                        currentModel:model,exported:saved,token:token));
                }
                if (check && row.RoundPart)
                {
                    var section = verified ? data.Geometry.Section(row,pair.Value) : null;
                    i.Issues.AddRange(section ?? PreviewTube(data, row, pair.Value, token).Warnings);
                }
                if (blankReport && row.Spec.Pipe && !row.Spec.RoundPipe && row.TubeAreaMm2==null && row.MissingTubeStock=="")
                    InspectBlankStock(data,i,token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                i.RecordInspectionFailure(ex);
            }
        }
        if (check) batch.CheckDuplicates(i=>VerifyDuplicateGeometry(data,i,token));
        if (check || sheets || blankReport) CheckBlankDrawings(data,batch,token,status,check);
        foreach (var item in batch.Items.Where(i=>i.Row.IsItem && i.Row.Problem=="" && i.Row.SheetIssue=="" &&
            i.Row.BeamIssue=="" && i.Row.MissingTubeStock==""))
        {
            string reason=item.StockReason;
            if (reason!="" && item.PrintDrawing==null && item.TechnologyIssue=="")
                item.Issues.Add(reason,item.InPurchase || item.Choice!=null || item.Row.Seal!=null
                    ? IssueLevel.Recommendation : IssueLevel.Warning);
        }
        int reused=data.Flats.Hits-initialHits;
        status(reused>0 ? $"Повторная сверка состава · использовано готовых развёрток {reused} из {total}" :
            "Повторная сверка состава…");
        data.CheckCurrent(Read(token, data));
        return batch;
    }
}

// Compute net material by nesting closed outlines, regardless of winding.
// Use exact area integrals for circular arcs. Only splines need numerical
// integration. Sampled rings are also used for the point-in-polygon test.
internal static class FlatArea
{
    // Retain the same closed cut paths for the area, nesting and stock diagram.
    internal sealed class Loop
    {
        internal readonly List<(double X,double Y)> Points = new();
        internal readonly List<bool> Curved = new();
        internal (double X,double Y,double Radius)? Circle;
        internal int Depth;
        internal Loop? Parent;
        internal readonly List<CuttingDxf.Curve> Curves=new();
        internal bool Hole;
        internal void Add((double X,double Y)[] points,CuttingDxf.Curve curve)
        {
            Curves.Add(curve);
            if (curve.Kind=="CIRCLE") Circle=(curve.Points[0],curve.Points[1],curve.Points[2]);
            if (Points.Count==0) Points.Add(points[0]);
            for (int j=1;j<points.Length;j++)
            {
                Points.Add(points[j]);
                Curved.Add(curve.Kind!="LINE");
            }
        }
    }

    private static double TwiceArea(CuttingDxf.Curve c, (double X,double Y)[] vertices)
    {
        var p = c.Points;
        if (c.EllipseArea is double ellipse)
        {
            var first = vertices[0];
            var last = vertices[vertices.Length-1];
            return first.X*last.Y - first.Y*last.X + 2*ellipse;
        }
        if (c.Kind == "CIRCLE") return 2*Math.PI*p[2]*p[2];
        if (c.Kind == "ARC")
        {
            double degrees = (p[4]-p[3])%360;
            double angle = (degrees > 0 ? degrees : degrees+360)*Math.PI/180;
            var a = vertices[0];
            var b = vertices[vertices.Length-1];
            return a.X*b.Y-a.Y*b.X + p[2]*p[2]*(angle-Math.Sin(angle));
        }
        double area = 0;
        for (int i=1; i<vertices.Length; i++)
            area += vertices[i-1].X*vertices[i].Y - vertices[i].X*vertices[i-1].Y;
        return area;
    }

    internal static double? Measure(CuttingDxf flat, List<Loop>? rings = null) => Measure(flat,rings,out _);

    // The viewer needs closed contours only. Do not compute nesting depths
    // or update the DXF review while preparing the screen fill.
    internal static List<(Loop Path, double Area, double Left, double Bottom, double Right, double Top)>?
        Trace(CuttingDxf flat, List<Loop>? rings=null)
    {
        if (!flat.Closed) return null;
        var edges=flat.Geometry.Where(c=>c.Style==CuttingDxf.Cut).Select(c=>
        {
            var points=SheetLayout.Sample(c).ToArray();
            return (Points:points, Area:TwiceArea(c,points), Curve:c,
                A:flat.Connection(points[0]), B:flat.Connection(points[points.Length-1]));
        }).ToArray();
        // The DXF validator already checks endpoint degrees. Link the same
        // snapped endpoints once instead of scanning every unused edge for
        // each segment of a long engraving or perforated sheet.
        var links=new Dictionary<(long,long),(int First,int Second)>();
        var used=new bool[edges.Length];
        bool Index((long,long) end,int i)
        {
            if (!links.TryGetValue(end,out var value)) links.Add(end,(i,-1));
            else if (value.Second<0) links[end]=(value.First,i);
            else return false;
            return true;
        }
        for (int i=0;i<edges.Length;i++)
        {
            var edge=edges[i];
            if (edge.A!=edge.B && (!Index(edge.A,i) || !Index(edge.B,i))) return null;
        }
        var loops = new List<(Loop Path, double Area, double Left, double Bottom, double Right, double Top)>();
        for (int i=edges.Length-1;i>=0;i--)
        {
            if (used[i]) continue;
            used[i]=true;
            var first=edges[i];
            var path = new Loop();
            path.Add(first.Points,first.Curve);
            var ring = path.Points;
            double area = first.Area;
            var end=first.B;
            while (end!=first.A)
            {
                if (!links.TryGetValue(end,out var pair)) return null;
                int next=used[pair.First] ? pair.Second : pair.First;
                if (next<0 || used[next]) return null;
                used[next]=true;
                var edge=edges[next];
                bool reverse=edge.A!=end;
                area+=reverse ? -edge.Area : edge.Area;
                if (reverse) Array.Reverse(edge.Points);
                path.Add(edge.Points,edge.Curve);
                end=reverse ? edge.A : edge.B;
            }
            // sin(2π) is slightly negative. A tiny gap at the seam of a
            // circle changes the crossing parity for other holes in its row.
            ring[ring.Count-1] = ring[0];
            loops.Add((path,Math.Abs(area),ring.Min(p=>p.X),ring.Min(p=>p.Y),ring.Max(p=>p.X),ring.Max(p=>p.Y)));
            rings?.Add(path);
        }
        return loops;
    }

    internal static double? Measure(CuttingDxf flat, List<Loop>? rings, out double? outsideArea)
    {
        outsideArea=null;
        var loops=Trace(flat,rings);
        if (loops==null) return null;
        double sum = 0, outside = 0;
        foreach (var (path,area,_,_,_,_) in loops)
        {
            var p = path.Points[0];
            int depth = 0;
            double parentArea=double.PositiveInfinity;
            foreach (var (other,otherArea,left,bottom,right,top) in loops)
            {
                // Most holes on perforated sheets cannot contain this point.
                if (other == path || p.X < left || p.X > right || p.Y < bottom || p.Y > top) continue;
                var ring = other.Points;
                bool inside = false;
                for (int k=1; k<ring.Count; k++)
                {
                    var a = ring[k-1]; var b = ring[k];
                    if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (p.Y-a.Y)*(b.X-a.X)/(b.Y-a.Y)+a.X) inside = !inside;
                }
                // Two ray crossings of the same hole leave the point outside.
                if (!inside) continue;
                depth++;
                if (otherArea>area && otherArea<parentArea)
                {
                    path.Parent=other;
                    parentArea=otherArea;
                }
            }
            path.Depth=depth;
            path.Hole=(depth & 1)!=0;
            sum += area * (path.Hole ? -1 : 1);
            // Count the outer envelope once, including material inside holes.
            // Any island inside a hole is already covered by that envelope.
            if (depth == 0) outside += area;
        }
        if (!(sum>0) || !(outside>0)) return null;
        flat.RecordContours(loops.Select(l=>l.Path).ToArray());
        outsideArea=outside / 2e6;
        return sum / 2e6;
    }

    internal static bool MarkIntersects(CuttingDxf dxf)
    {
        // Test the text box in the same coordinate frame used to place it.
        // Its axis-aligned envelope on the part may include a neighbouring hole.
        IEnumerable<(double X, double Y)> InFrame(CuttingDxf.Curve curve) =>
            SheetLayout.Sample(dxf.DiagonalMark ? curve.Transform(-45) : curve);
        var mark = dxf.Geometry.Where(c => c.Marking).SelectMany(InFrame).ToList();
        double left = mark.Min(p => p.X), right = mark.Max(p => p.X);
        double low = mark.Min(p => p.Y), high = mark.Max(p => p.Y);
        foreach (var curve in dxf.Geometry.Where(c => c.Style != CuttingDxf.Thin))
        {
            (double X,double Y)? last = null;
            foreach (var p in InFrame(curve))
            {
                if (last is { } a)
                {
                    double t0 = 0, t1 = 1;
                    bool Clip(double origin, double delta, double min, double max)
                    {
                        if (Math.Abs(delta) < 1e-10) return origin >= min && origin <= max;
                        double u = (min - origin) / delta, v = (max - origin) / delta;
                        t0 = Math.Max(t0, Math.Min(u,v)); t1 = Math.Min(t1, Math.Max(u,v));
                        return t0 <= t1;
                    }
                    if (Clip(a.X,p.X-a.X,left,right) && Clip(a.Y,p.Y-a.Y,low,high)) return true;
                }
                last = p;
            }
        }
        return false;
    }
}
