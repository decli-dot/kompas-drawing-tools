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
    internal ProductionOptions ForOrder(bool subset, bool volume)
    {
        var result=(ProductionOptions)MemberwiseClone();
        result.Subset=subset;
        result.Volume=volume;
        result.Workbook=subset ? Workbook : FullWorkbook;
        return result;
    }
    internal bool Versions = true;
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
    internal string? VerifiedTube;
    internal ExportOptions LayoutOptions;
    internal readonly ReviewIssues Issues = new();
    internal ExportResult? Layout;
    internal bool ProjectionFailed { get; private set; }
    internal double? Area, OutsideArea, ProfileSectionMm2;
    internal ComponentRow? VerifiedStock;
    internal readonly ComponentRow CuttingRow;
    internal readonly List<FlatArea.Loop> Contours = new();
    internal string Size => Layout?.Dimensions ?? Row.Dimensions;
    internal double? Millimeters => Row.TubeLengthMm ?? (Row.CanIges && double.TryParse(Row.Dimensions.Replace(',', '.'),
        NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var mm) ? mm : (double?)null);
    internal double? Length => Millimeters / 1000;
    internal ProductionItem(ComponentRow row)
    {
        CuttingRow = Row = row;
        if (row.CuttingTube is { } tube)
        {
            // A stock override must not change the source snapshot or enable IGES.
            CuttingRow=row.ForBranch(row.Quantity);
            CuttingRow.Material=tube.Material;
            CuttingRow.Amount=default; // The model density belongs to the assembly.
            VerifiedStock=CuttingRow;
        }
        Issues.AddRange(ModelIssues(row));
        if (!row.IsItem || row.Problem.Length > 0) return;
        if (row.CanIges && !Length.HasValue) Issues.Add("Не определена длина трубы");
        if ((row.CanIges || row.CanDxf) && !row.Amount.Kg.HasValue) Issues.Add("Нет массы в модели");
    }

    // Available immediately after reading the composition, before inspecting geometry.
    internal static IEnumerable<ReviewIssue> ModelIssues(ComponentRow row)
    {
        if (row.ReportProblem) yield return new(row.Problem,IssueLevel.Error);
        var purchase = row.PurchaseIssue;
        if (purchase.Length != 0) yield return new(purchase);
        if (row.Purchased || row.Section == SpecificationSection.Materials || row.Problem.Length != 0) yield break;
        var warning = row.Warning;
        if (warning.Length != 0 && purchase.Length == 0) yield return ModelNotice(row,warning);
        if (!row.IsItem) yield break;
        foreach (var issue in StockChecks.Findings(row)) yield return issue;
        if (row.Material.Length == 0) yield return new("Не задан материал");
        if (row.ExportMarking.Length == 0) yield return new("Нет обозначения");
        if (row.Spec.Sheet && !row.BaseDxf && row.FlatIssue == "") yield return new("Нет листовой геометрии для развёртки",IssueLevel.Error);
    }

    internal static ReviewIssue ModelNotice(ComponentRow row,string text) => new(text,
        text == StockChecks.SourceNotice ? IssueLevel.Recommendation :
        row.FlatIssue.Length != 0 && text == row.FlatIssue ? IssueLevel.Error : IssueLevel.Warning);

    internal void RecordInspectionFailure(Exception ex)
    {
        ProjectionFailed = Row.CanDxf && Layout == null;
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

    internal void CheckDuplicates()
    {
        var known = Items.Where(i => i.Row.IsItem && i.Geometry.Length > 0 && i.Row.ExportMarking.Length > 0).ToArray();
        foreach (var group in known.GroupBy(i => i.Row.ExportMarking, StringComparer.OrdinalIgnoreCase))
        {
            bool measured = group.All(i => i.VerifiedTube != null);
            string Shape(ProductionItem i) => measured ? i.VerifiedTube! : i.Geometry;
            if (group.Select(Shape).Distinct().Count() <= 1) continue;
            foreach (var item in group)
                item.Issues.Add("Одинаковое обозначение, разная геометрия · " +
                    string.Join(", ", group.Where(i => Shape(i) != Shape(item))
                        .Select(i => i.Row.Description).Distinct().Take(5)),IssueLevel.Error);
        }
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

    internal void WriteDocuments(string target, ProductionOptions options, CancellationToken token, bool summary = false,
        Action? beforePublish = null)
    {
        if (options.BlankReport)
        {
            var report = BlankReportRow.Build(Items,token).Where(options.Sections.Includes).ToList();
            var components=options.Sections.Components(Items.Select(i=>i.Row),options.Volume);
            if (report.Count == 0 && components.Count == 0) Output.Errors.Add("В выбранных разделах нет позиций для отчёта.");
            else
            {
                int missing = report.Count(r=>!r.MassKg.HasValue);
                Output.StockSummary = $"Заготовки · позиций {report.Count} · штук {report.Sum(r=>r.Quantity)} · без расчёта массы {missing}";
                ExportFiles.Write(Output,ProductionOptions.Next(target,"Отчёт по заготовкам",".xlsx"),
                    file=>StockWorkbook.WriteBlankReport(file,Product,report,token,components:components),beforePublish);
            }
        }
        if (options.Workbook || options.SheetDxf || options.Report || summary) PlanStock(options,token);
        if (options.Workbook)
        {
            if (Items.Count == 0) Output.Errors.Add("Нет позиций для ведомости");
            else if (options.Pdo)
            {
                Reports=new ProductionReports(this,token);
                Reports.WriteExcel(target,true,Output,token,beforePublish);
            }
            else ExportFiles.Write(Output, ProductionOptions.Next(target,
                !options.Subset ? "Подробная ведомость с раскроем" : Items.All(i => i.Row.Section == SpecificationSection.Materials)
                    ? "Ведомость материала" : "Ведомость выбранных заготовок", ".xlsx"),
                file => StockWorkbook.Write(file, this, token),beforePublish);
        }
        if (options.SheetDxf && Plan!.Sheets>0) WriteSheetFiles(target,Plan,token,options.Naming,beforePublish:beforePublish);
        if (options.Cards)
        {
            var dir = Path.Combine(target, "Карты гибов");
            foreach (var item in Items.Where(i => i.Row.CanDxf))
            {
                token.ThrowIfCancellationRequested();
                var result = item.Layout;
                if (result == null) { Output.Errors.Add(item.Row.Description + " · нет развёртки для карты"); continue; }
                int axes = result.Preview!.Geometry.Count(c => c.Style == CuttingDxf.Fold);
                if (axes == 0) continue;
                if (result.Solid == null || result.Bends.Count != axes || result.Bends.Any(b => b.InnerRadius == null))
                {
                    Output.Errors.Add(item.Row.Description + " · неполные данные гибов, карта не создана");
                    continue;
                }
                string name = item.Row.ExportMarking + " " + item.Row.DisplayName;
                ExportFiles.Write(Output, ProductionOptions.Next(dir, name, ".pdf"),
                    file => ShopPdf.Card(file, item, Product, options.A3),beforePublish);
            }
        }
        if (options.Report)
            ExportFiles.Write(Output, ProductionOptions.Next(target, "Отчёт о проверке", ".pdf"),
                file => ShopPdf.Report(file, this),beforePublish);
    }

    internal void WritePreview(string target,StockPlan plan,CancellationToken token,int? sheetNumber=null,
        Action? beforePublish = null,ExportNaming? naming=null)
    {
        if (sheetNumber is int n)
        {
            var sheet=plan.SheetLayouts(n).Single();
            Output.StockSummary=$"Лист № {n} из {plan.Sheets} · заготовок {sheet.Board.Parts.Count}";
            Output.StockDetails=Output.StockSummary+" · "+sheet.Group.Name+" · "+sheet.Group.Format+" мм"+Environment.NewLine+plan.Parameters;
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
            if (!SheetNester.Valid(board,group.Length-2*StockPlan.Edge,group.Width-2*StockPlan.Edge,plan.Gap,plan.HasCutouts))
                throw new UserInputException($"Лист {number} не прошёл проверку границ и зазоров.");
        }
        string name=plan.Subset ? "Раскрой DXF (выбор)" : "Раскрой DXF";
        if (sheetNumber.HasValue) name+=$" (лист {sheetNumber:D2})";
        if (plan.Notes.Any(n=>n.Omitted && n.Item.Row.Spec.Sheet)) name+=" (неполный)";
        string folder=Path.Combine(target,name);
        // Keep each run together. A shorter rerun must not leave previous
        // sheets mixed in with the files of the new job.
        for (int n=2;Directory.Exists(folder) || File.Exists(folder);n++)
            folder=Path.Combine(target,name+" ("+n+")");
        int before=Output.Files.Count;
        foreach (var (number,group,board) in layouts)
        {
            token.ThrowIfCancellationRequested();
            string title=$"{number:D2} _ {naming.SheetMaterial(group)}";
            try
            {
                string file=ProductionOptions.Next(folder,title,".dxf");
                ExportFiles.Write(Output,file,temp=>CuttingDxf.SaveSheet(temp,group,board,token),beforePublish);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Output.Errors.Add(title+" — "+ex.Message);
                break;
            }
        }
        Output.StockSummary+=" · DXF раскроя "+(Output.Files.Count-before);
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
                    i.SetLayout(PreviewSheet(data,row,i.LayoutOptions,solid,useCache:verified,
                        currentModel:model,exported:saved,token:token));
                }
                if (check && row.RoundPart)
                {
                    var section = verified ? data.Geometry.Section(row,pair.Value) : null;
                    i.Issues.AddRange(section ?? PreviewTube(data, row, pair.Value, token).Warnings);
                }
                if (blankReport && (row.Spec.Pipe && !row.Spec.RoundPipe ||
                    row.Spec.Sheet && !row.Sheet && !row.BaseDxf && row.ModelThickness!=null))
                    InspectBlankStock(data,i,token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                i.RecordInspectionFailure(ex);
            }
        }
        if (check)
        {
            foreach (var group in batch.Items.Where(i => i.Row.ExportMarking.Length > 0 && i.Geometry != "")
                .GroupBy(i => i.Row.ExportMarking, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Select(i => i.Geometry).Distinct().Count() > 1))
            {
                foreach (var item in group) item.VerifiedTube = SimpleTube(data, item.Row, token);
            }
            batch.CheckDuplicates();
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
        internal bool Hole;
        internal void Add((double X,double Y)[] points,CuttingDxf.Curve curve)
        {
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

    internal static double? Measure(CuttingDxf flat, List<Loop>? rings, out double? outsideArea)
    {
        outsideArea=null;
        if (!flat.Closed) return null;
        var edges = flat.Geometry.Where(c => c.Style == CuttingDxf.Cut).Select(c =>
        {
            var points = SheetLayout.Sample(c).ToArray();
            return (Points:points, Area:TwiceArea(c,points), Curve:c);
        }).ToList();
        var loops = new List<(Loop Path, double Area, double Left, double Bottom, double Right, double Top)>();
        while (edges.Count > 0)
        {
            var first = edges[edges.Count-1];
            var path = new Loop();
            path.Add(first.Points,first.Curve);
            var ring = path.Points;
            double area = first.Area;
            edges.RemoveAt(edges.Count-1);
            var origin = flat.Connection(ring[0]);
            while (origin != flat.Connection(ring[ring.Count-1]))
            {
                var end = flat.Connection(ring[ring.Count-1]);
                int next = edges.FindIndex(e => flat.Connection(e.Points[0]) == end ||
                    flat.Connection(e.Points[e.Points.Length-1]) == end);
                if (next < 0) return null;
                var segment = edges[next].Points;
                bool reverse = flat.Connection(segment[0]) != end;
                area += reverse ? -edges[next].Area : edges[next].Area;
                if (reverse) Array.Reverse(segment);
                path.Add(segment,edges[next].Curve);
                edges.RemoveAt(next);
            }
            // sin(2π) is slightly negative. A tiny gap at the seam of a
            // circle changes the crossing parity for other holes in its row.
            ring[ring.Count-1] = ring[0];
            loops.Add((path,Math.Abs(area),ring.Min(p=>p.X),ring.Min(p=>p.Y),ring.Max(p=>p.X),ring.Max(p=>p.Y)));
            rings?.Add(path);
        }
        double sum = 0, outside = 0;
        foreach (var (path,area,_,_,_,_) in loops)
        {
            var p = path.Points[0];
            int depth = 0;
            foreach (var (other,_,left,bottom,right,top) in loops)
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
                if (inside) depth++;
            }
            path.Hole=(depth & 1)!=0;
            sum += area * (path.Hole ? -1 : 1);
            // Count the outer envelope once, including material inside holes.
            // Any island inside a hole is already covered by that envelope.
            if (depth == 0) outside += area;
        }
        if (sum > 0 && outside > 0) outsideArea=outside / 2e6;
        return sum > 0 ? sum / 2e6 : null;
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
