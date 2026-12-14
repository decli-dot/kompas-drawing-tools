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
    internal bool Workbook, Cards, Report, A3;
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
    internal int[] Levels = { 0, 0, 0 };
    internal static readonly string[] Names = { "Нет", "Формат", "Марка материала", "Размер проката" };

    internal string Folder(string root, ComponentRow row)
    {
        foreach (var group in Levels.Distinct())
        {
            string value = group switch
            {
                1 => row.CanDxf ? "DXF" : "IGES",
                2 => row.Spec.Grade.Length == 0 ? "Без марки" : row.Spec.Grade,
                3 => row.Spec.Stock,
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
    internal readonly List<string> Issues = new();
    internal ExportResult? Layout;
    internal double? Area;
    internal readonly List<FlatArea.Loop> Contours = new();
    internal string Size => Layout?.Dimensions ?? Row.Dimensions;
    internal double? Millimeters => Row.TubeLengthMm ?? (Row.CanIges && double.TryParse(Row.Dimensions.Replace(',', '.'),
        NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var mm) ? mm : (double?)null);
    internal double? Length => Millimeters / 1000;
    internal ProductionItem(ComponentRow row)
    {
        Row = row;
        if (row.ReportProblem) Issues.Add(row.Problem);
        if (row.PurchaseIssue != "") Issues.Add(row.PurchaseIssue);
        if (row.Purchased || row.Section == SpecificationSection.Materials || row.Problem.Length>0) return;
        if (row.Warning.Length > 0 && row.PurchaseIssue == "") Issues.Add(row.Warning);
        if (!row.IsItem) return;
        if (row.Material.Length == 0) Issues.Add("Не задан материал");
        if (row.ExportMarking.Length == 0) Issues.Add("Нет обозначения");
        if (row.Spec.Sheet && !row.BaseDxf && row.FlatIssue == "") Issues.Add("Нет листовой геометрии для развёртки");
        if (row.CanIges && !Length.HasValue) Issues.Add("Не определена длина трубы");
        if ((row.CanIges || row.CanDxf) && !row.Amount.Kg.HasValue) Issues.Add("Нет массы в модели");
    }

    internal void SetLayout(ExportResult result)
    {
        Layout = result;
        var flat = result.Preview!;
        Contours.Clear();
        Area = FlatArea.Measure(flat,Contours);
        Issues.AddRange(result.Warnings);
        if (!Area.HasValue) Issues.Add("Не удалось определить площадь по замкнутым контурам");
        if (result.Bends.Any(b => b.InnerRadius == null)) Issues.Add("Не определён внутренний радиус гиба");
        if (flat.Geometry.Any(c => c.Marking) && FlatArea.MarkIntersects(flat))
            Issues.Add("Маркировка пересекает контур или гиб");
    }
}

internal sealed class ProductionBatch
{
    internal readonly List<ProductionItem> Items = new();
    internal readonly ExportResult Output = new();
    internal readonly ComponentRow Product;
    private readonly IEnumerable<ComponentRow>? source;
    internal StockPlan? Plan;
    internal ProductionBatch(ComponentRow product, IEnumerable<ComponentRow>? source = null) =>
        (Product,this.source)=(product,source);

    internal void PlanStock(ProductionOptions options,CancellationToken token)
    {
        Plan=StockPlan.Make(Items,source ?? Items.Select(i=>i.Row),options,token);
        Output.StockSummary=Plan.Summary;
        Output.StockDetails=Plan.Details;
        foreach (var note in Plan.Notes.Where(n=>n.Omitted && !n.Item.Issues.Contains(n.Note))) note.Item.Issues.Add(note.Note);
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
                        .Select(i => i.Row.Description).Distinct().Take(5)));
        }
        var sheets = Items.Where(i => i.Layout?.Preview != null && i.Row.ExportMarking.Length > 0 &&
            i.Row.Spec.StockKey.Length > 0 && i.Row.Spec.Thickness.HasValue && i.Row.Spec.Grade.Length > 0);
        foreach (var material in sheets.GroupBy(i => i.Row.Spec.StockKey).Where(g => g.Count() > 1))
        foreach (var group in material.GroupBy(i => FlatComparison.CutKey(i.Layout!.Preview!)).Where(g => g.Key.Length > 0))
        foreach (var item in group)
        {
            var alike = group.Where(i => (item.Geometry == "" || item.Geometry != i.Geometry) &&
                !i.Row.ExportMarking.Equals(item.Row.ExportMarking, StringComparison.OrdinalIgnoreCase))
                .Select(i => i.Row.Description).Distinct().Take(5).ToArray();
            if (alike.Length > 0) item.Issues.Add("Совпадает контур реза · проверьте гибы и обработку · " + string.Join(", ", alike));
        }
        foreach (var group in known.GroupBy(i => i.Geometry))
        foreach (var item in group)
        {
            var others = group.Where(i => !i.Row.ExportMarking.Equals(item.Row.ExportMarking, StringComparison.OrdinalIgnoreCase));
            foreach (var matches in others.GroupBy(i => i.Row.Embodiment != item.Row.Embodiment &&
                string.Equals(i.Row.FileName, item.Row.FileName, StringComparison.OrdinalIgnoreCase) &&
                FlatComparison.Mirrored(item.Layout?.Preview, i.Layout?.Preview)))
            {
                string reason = matches.Key ? "Зеркальные исполнения · сохраняйте раздельно" :
                    "Совпадает геометрия при разных обозначениях";
                item.Issues.Add(reason + " · " + string.Join(", ", matches.Select(i => i.Row.Description).Distinct().Take(5)));
            }
        }
    }

    internal void WriteDocuments(string target, ProductionOptions options, CancellationToken token, bool summary = false)
    {
        if (options.Workbook || options.SheetDxf || options.Report || summary) PlanStock(options,token);
        if (options.Workbook)
        {
            if (Items.Count == 0) Output.Errors.Add("Нет позиций для ведомости");
            else ExportFiles.Write(Output, ProductionOptions.Next(target,
                !options.Subset ? "Отчёт ПДО" : Items.All(i => i.Row.Section == SpecificationSection.Materials)
                    ? "Ведомость материала" : "Ведомость выбранных заготовок", ".xlsx"),
                file => StockWorkbook.Write(file, this, token));
        }
        if (options.SheetDxf && Plan!.Sheets>0) WriteSheetFiles(target,Plan,token);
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
                    file => ShopPdf.Card(file, item, Product, options.A3));
            }
        }
        if (options.Report)
            ExportFiles.Write(Output, ProductionOptions.Next(target, "Отчёт о проверке", ".pdf"),
                file => ShopPdf.Report(file, this));
    }

    internal void WritePreview(string target,StockPlan plan,CancellationToken token)
    {
        Output.StockSummary=plan.Summary;
        Output.StockDetails=plan.Details;
        WriteSheetFiles(target,plan,token);
    }

    private void WriteSheetFiles(string target,StockPlan plan,CancellationToken token)
    {
        foreach (var (number,group,board) in plan.SheetLayouts())
        {
            token.ThrowIfCancellationRequested();
            if (!SheetNester.Valid(board,group.Length-2*StockPlan.Edge,group.Width-2*StockPlan.Edge,plan.Gap,plan.HasCutouts))
                throw new UserInputException($"Лист {number} не прошёл проверку границ и зазоров.");
        }
        string name=plan.Subset ? "Раскрой DXF (выбор)" : "Раскрой DXF";
        if (plan.Notes.Any(n=>n.Omitted && n.Item.Row.Spec.Sheet)) name+=" (неполный)";
        string folder=Path.Combine(target,name);
        // Keep each run together. A shorter rerun must not leave previous
        // sheets mixed in with the files of the new job.
        for (int n=2;Directory.Exists(folder) || File.Exists(folder);n++)
            folder=Path.Combine(target,name+" ("+n+")");
        int before=Output.Files.Count;
        foreach (var (number,group,board) in plan.SheetLayouts())
        {
            token.ThrowIfCancellationRequested();
            string title=$"{number:D2} _ {group.Name}";
            try
            {
                string file=ProductionOptions.Next(folder,title,".dxf");
                ExportFiles.Write(Output,file,temp=>CuttingDxf.SaveSheet(temp,group,board,token));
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
        Dictionary<ComponentRow,ExportResult>? exported = null, bool cards = false)
    {
        status("Сверка состава перед подготовкой…");
        data.CheckCurrent(Read(token));
        var batch = new ProductionBatch(data.Product,data.Rows);
        int total=choices.Keys.Count(r=>r.CanDxf), number=0, initialHits=data.Flats.Hits;
        foreach (var pair in choices)
        {
            token.ThrowIfCancellationRequested();
            var row = pair.Key;
            var i = new ProductionItem(row) { LayoutOptions=pair.Value | row.Preparation };
            batch.Items.Add(i);
            if (check) status($"Проверка позиций · {batch.Items.Count} из {choices.Count} · {row.Description}");
            if (!row.IsItem || row.Problem.Length != 0) continue;
            try
            {
                if (check) i.Geometry = ReadPreview(data, row, token).Signature();
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { i.Issues.Add("Проверка геометрии · " + ex.Message); }
            try
            {
                if (row.CanDxf && (check || sheets))
                {
                    status($"Подготовка развёрток · {++number} из {total} · {row.Description}");
                    if (!cards && !check && exported!=null && exported.TryGetValue(row,out var saved) &&
                        saved.Preview!=null) i.SetLayout(saved);
                    else i.SetLayout(PreviewSheet(data, row, pair.Value, cards || check, useCache: !cards && !check));
                }
                if (check && row.RoundPart)
                    i.Issues.AddRange(PreviewTube(data, row, pair.Value).Warnings);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { i.Issues.Add(ex.Message); }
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
        data.CheckCurrent(Read(token));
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
        if (c.EllipseArea is double ellipse) return 2 * ellipse;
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

    internal static double? Measure(CuttingDxf flat, List<Loop>? rings = null)
    {
        if (!flat.Closed) return null;
        var edges = flat.Geometry.Where(c => c.Style == CuttingDxf.Cut).Select(c =>
        {
            var points = SheetLayout.Sample(c).ToArray();
            return (Points:points, Area:TwiceArea(c,points), Curve:c);
        }).ToList();
        var loops = new List<(Loop Path, double Area)>();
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
            loops.Add((path,Math.Abs(area)));
            rings?.Add(path);
        }
        double sum = 0;
        foreach (var (path,area) in loops)
        {
            var p = path.Points[0];
            bool hole = false;
            foreach (var (other,_) in loops)
            {
                if (other == path) continue;
                var ring = other.Points;
                for (int k=1; k<ring.Count; k++)
                {
                    var a = ring[k-1]; var b = ring[k];
                    if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (p.Y-a.Y)*(b.X-a.X)/(b.Y-a.Y)+a.X) hole = !hole;
                }
            }
            path.Hole=hole;
            sum += area * (hole ? -1 : 1);
        }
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
