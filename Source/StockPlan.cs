using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace KompasDrawingTools;

// One group corresponds to a purchasable material, including both standards.
// Lengths and coordinates are in mm. A repeated component contributes its
// quantity in the complete product, not just in the immediate parent.
internal sealed class StockGroup
{
    internal readonly List<ProductionItem> Items = new();
    internal readonly string Name;
    internal readonly double Width, Length;
    internal bool Sheet => Width > 0;
    internal readonly List<SheetNester.Board> Boards = new();
    internal readonly List<PipeNester.Bar> Bars = new();
    internal int Count => Sheet ? Boards.Count : Bars.Count;
    internal bool Minimum;
    // A manual transfer can split one item across different stock formats.
    // Count its occurrences on the actual boards, keeping the BOM intact.
    internal int Pieces => Sheet ? Boards.Sum(b=>b.Parts.Count) : Items.Sum(i=>i.Row.Quantity);
    internal IEnumerable<(ProductionItem Item,int Quantity)> Positions => Sheet ?
        Boards.SelectMany(b=>b.Parts).GroupBy(p=>p.Shape.Item).OrderBy(g=>g.Key.Row.ExportMarking,StringComparer.Ordinal)
            .Select(g=>(g.Key,g.Count())) :
        Items.Select(i=>(i,i.Row.Quantity));
    internal string Format => ProductMaterial.Mm(Width)+" × "+ProductMaterial.Mm(Length);
    internal string Usable => ProductMaterial.Mm(Width-2*StockPlan.Edge)+" × "+ProductMaterial.Mm(Length-2*StockPlan.Edge);
    internal string BarSizes => string.Join(" + ",Bars.GroupBy(b=>b.Length).OrderBy(b=>b.Key)
        .Select(g=>$"{g.Count()} × {g.Key} мм"));
    internal StockGroup(string name, double width, double length) => (Name,Width,Length)=(name,width,length);
}

internal sealed class StockPlan
{
    internal SheetEdits? Edits;
    internal const double Edge = 5;
    internal readonly List<StockGroup> Groups = new();
    internal readonly List<(ProductionItem Item,string Note,bool Omitted)> Notes = new();
    internal readonly List<ProductionItem> Additional = new();
    internal readonly List<ComponentRow> Supplies = new();
    internal readonly bool Subset, Volume, UseCutouts;
    internal readonly SheetFormat[] Formats;
    internal readonly string Variant;
    internal readonly double Gap, Kerf;
    // Keep the full source for format inference, even for a subset or a sheet
    // emptied by a manual transfer. Replanning always starts from the order.
    private readonly ProductionItem[] input;
    private readonly ComponentRow[] sourceRows;
    internal int Sheets => Groups.Sum(g=>g.Boards.Count);
    internal IEnumerable<(int Number,StockGroup Group,SheetNester.Board Board)> SheetLayouts()
    {
        int number=0;
        foreach (var group in Groups)
        foreach (var board in group.Boards)
            yield return (++number,group,board);
    }
    internal int Nested => Groups.Sum(g=>g.Boards.Sum(b=>b.Parts.Count(p=>p.Host!=null)));
    internal bool HasCutouts => UseCutouts || Nested>0;
    internal int Bars => Groups.Sum(g=>g.Bars.Count);
    internal int Missed => Notes.Where(n=>n.Omitted).Sum(n=>n.Item.Row.Quantity);
    internal string Summary => (Subset ? "По выбору" : "На изделие") + $" · листов {Sheets} · хлыстов {Bars}" +
        (HasCutouts && Sheets>0 ? $" · в вырезах {Nested} шт." : "") +
        (Missed==0 ? "" : $" · не размещено {Missed} шт.")+
        (Edits?.Changed==true ? " · ручная правка" : "");
    internal string Parameters => $"Край листа {Edge} мм · зазор {ProductMaterial.Mm(Gap)} мм · пропил между отрезками {ProductMaterial.Mm(Kerf)} мм";
    internal string Details => string.Join(Environment.NewLine,new[]{Summary,Parameters,Variant}.Where(s=>s.Length!=0)
        .Concat(Groups.Select(g=>g.Name+"   —   "+(g.Sheet ? $"{g.Count} лист. · рабочий формат {g.Usable} мм" : g.BarSizes)))
        .Concat(Notes.Select(n=>n.Item.Row.Description+"   ·   "+n.Note)));

    private StockPlan(ProductionOptions options, IReadOnlyList<ProductionItem> items, IEnumerable<ComponentRow> source)
    {
        input=items.ToArray();
        sourceRows=source.ToArray();
        Variant=sourceRows.FirstOrDefault(r=>r.Kind==ComponentKind.Product)?.Variant ?? "";
        (Subset, Volume, Gap, Kerf) = (options.Subset,options.Volume,options.SheetGap,options.Kerf);
        UseCutouts=options.UseCutouts;
        if (!SheetFormat.Valid(options.Formats))
            throw new UserInputException("Проверьте габариты листа. Обе стороны должны быть больше 10 мм.");
        Formats=options.Formats;
        if (!(Gap >= 0 && Kerf >= 0 && Gap < double.PositiveInfinity && Kerf < double.PositiveInfinity))
            throw new UserInputException("Проверьте зазор листов и ширину пропила.");
    }

    internal StockPlan WithGap(double gap, IEnumerable<SheetEdits> corrections, CancellationToken token)
    {
        var options=new ProductionOptions
        {
            SheetGap=gap, Kerf=Kerf, Formats=Formats, UseCutouts=UseCutouts, Subset=Subset, Volume=Volume,
            Corrections=corrections.ToArray()
        };
        var plan=Make(input,sourceRows,options,token);
        if (plan.Sheets==0 || plan.Missed>Missed)
            throw new UserInputException("При этом зазоре не все заготовки помещаются на листы. Прежний раскрой сохранён.");
        return plan;
    }

    internal static string Material(ComponentRow row)
    {
        string material=Regex.Replace(row.FullMaterial,@"\s+"," ").Trim();
        return row.Spec.MeasuredSheet ? material+" · S "+ProductMaterial.Mm(row.Spec.Thickness!.Value)+" мм" : material;
    }

    internal static StockPlan Make(IReadOnlyList<ProductionItem> items, IEnumerable<ComponentRow> source,
        ProductionOptions options, CancellationToken token)
    {
        var plan = new StockPlan(options,items,source);
        var formats = plan.sourceRows.Where(r=>r.IsItem && r.Spec.SheetSize.HasValue)
            .GroupBy(r=>r.Spec.StockKey).ToDictionary(g=>g.Key,
                g=>g.GroupBy(r=>r.Spec.SheetSize!.Value).Select(f=>f.First()).ToArray());
        var groups = new Dictionary<(string,double,double),StockGroup>();
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            var row=item.Row;
            if (row.Purchased || row.Section==SpecificationSection.Materials)
            {
                plan.Supplies.Add(row);
                continue;
            }
            if (!row.IsItem) continue;
            var spec=row.Spec;
            if (!spec.Sheet && !spec.Pipe)
            {
                plan.Additional.Add(item);
                continue;
            }
            void Skip(string message) => plan.Notes.Add((item,message,true));
            double width=0, length=0;
            string name=Material(row);
            if (row.Problem.Length!=0)
            {
                Skip(row.Problem);
                continue;
            }
            if (spec.Sheet)
            {
                if (!row.CanDxf || item.Layout?.Preview == null || !item.Area.HasValue)
                {
                    Skip(row.FlatIssue != "" ? row.FlatIssue : "Нет замкнутой развёртки для раскроя");
                    continue;
                }
                var size=spec.SheetSize;
                if (!size.HasValue && (spec.Thickness==null || spec.Grade.Length==0))
                {
                    Skip("Укажите толщину и марку листа в материале модели");
                    continue;
                }
                if (!size.HasValue &&
                    SheetFormat.Find(options.Formats,spec.StockKey) is SheetFormat chosen)
                {
                    size=(chosen.Width,chosen.Length);
                    name+=" · "+chosen.Size+" мм";
                }
                if (!size.HasValue)
                {
                    if (!formats.TryGetValue(spec.StockKey,out var known) || known.Length!=1)
                    {
                        Skip("Не задан однозначный формат листа. Откройте «Производство → Габариты листа».");
                        continue;
                    }
                    size=known[0].Spec.SheetSize;
                    name=Material(known[0]);
                    plan.Notes.Add((item,"Подставлен единственный формат "+ProductMaterial.Mm(size!.Value.Width)+
                        " × "+ProductMaterial.Mm(size.Value.Length)+" мм по материалу "+known[0].ExportMarking,false));
                }
                (width,length)=size.Value;
                if (width<=Edge*2 || length<=Edge*2)
                {
                    Skip("После отступов не осталось рабочей зоны");
                    continue;
                }
            }
            else
            {
                if (!row.CanIges || !(item.Millimeters is double mm) || !(mm>0) || spec.Stock=="Труба")
                {
                    Skip("Не определены сечение или длина трубы");
                    continue;
                }
                if (mm>12000)
                {
                    Skip("Деталь длиннее 12 000 мм. Требуется специальный хлыст");
                    continue;
                }
            }
            var key=(spec.StockKey,width,length);
            if (!groups.TryGetValue(key,out var group)) groups.Add(key,group=new StockGroup(name,width,length));
            group.Items.Add(item);
        }
        foreach (var group in groups.Values.OrderByDescending(g=>g.Sheet)
            .ThenBy(g=>g.Items[0].Row.Spec.Grade).ThenBy(g=>g.Items[0].Row.Spec.Thickness).ThenBy(g=>g.Name))
        {
            token.ThrowIfCancellationRequested();
            group.Items.Sort((a,b)=>string.CompareOrdinal(a.Row.ExportMarking,b.Row.ExportMarking));
            if (group.Sheet) SheetNester.Arrange(group,plan,token);
            else PipeNester.Arrange(group,plan.Kerf,token);
            if (group.Count>0) plan.Groups.Add(group);
        }
        // Match the actual blank options supplied to nesting for every path
        // (preview, gap change, report and export).
        options.Corrections.FirstOrDefault(e=>e.Matches(plan.input,options))?.ApplyTo(plan,token);
        return plan;
    }
}

internal static class PipeNester
{
    internal sealed class Bar
    {
        internal readonly int Length;
        internal readonly List<ProductionItem> Cuts = new();
        internal decimal Used;
        internal decimal Remaining => Length - Used;
        internal Bar(int length) => Length=length;
        internal decimal Cost(ProductionItem cut, decimal kerf) =>
            (decimal)cut.Millimeters!.Value + (Cuts.Count==0 ? 0 : kerf);
        internal void Add(ProductionItem cut, decimal kerf)
        {
            Used+=Cost(cut,kerf);
            Cuts.Add(cut);
        }
    }

    // Each cut over 6 m requires its own 12 m bar. Pack the other cuts into
    // those tails first, minimizing the number of additional 6 m bars.
    internal static void Arrange(StockGroup group, double gap, CancellationToken token)
    {
        decimal kerf=(decimal)gap;
        var cuts=group.Items.SelectMany(i=>Enumerable.Repeat(i,i.Row.Quantity))
            .OrderByDescending(i=>i.Millimeters).ToList();
        var small=cuts.Where(i=>i.Millimeters<=6000).ToArray();
        List<Bar> LongBars()
        {
            var bars=new List<Bar>();
            foreach (var cut in cuts.TakeWhile(i=>i.Millimeters>6000))
            {
                var bar=new Bar(12000);
                bar.Add(cut,kerf);
                bars.Add(bar);
            }
            return bars;
        }
        var best=LongBars();
        int required=best.Count;
        decimal total=small.Sum(i=>(decimal)i.Millimeters!.Value+kerf)-best.Sum(b=>b.Remaining);
        int lower=required+Math.Max(0,(int)Math.Ceiling(total/(6000+kerf)));
        foreach (var cut in small)
        {
            token.ThrowIfCancellationRequested();
            Bar? winner=null;
            decimal slack=decimal.MaxValue;
            foreach (var bar in best)
            {
                decimal space=bar.Remaining-bar.Cost(cut,kerf);
                if (space>=0 && space<slack) { winner=bar; slack=space; }
            }
            if (winner==null) best.Add(winner=new Bar(6000));
            winner.Add(cut,kerf);
        }
        // Branch and bound, skipping equivalent residual capacities. A bounded
        // search always keeps a complete feasible solution for large orders.
        int budget=200000;
        bool proven=best.Count==lower;
        if (small.Length<=256)
        for (int target=lower; target<best.Count; target++)
        {
            var bins=LongBars();
            while (bins.Count<target) bins.Add(new Bar(6000));
            bool Place(int index)
            {
                if (index==small.Length) return true;
                if (--budget<=0) return false;
                if (budget%256==0) token.ThrowIfCancellationRequested();
                var cut=small[index];
                var tried=new HashSet<decimal>();
                foreach (var bar in bins)
                {
                    decimal cost=bar.Cost(cut,kerf);
                    if (bar.Remaining<cost || !tried.Add(bar.Remaining-cost)) continue;
                    bar.Add(cut,kerf);
                    if (Place(index+1)) return true;
                    bar.Cuts.RemoveAt(bar.Cuts.Count-1);
                    bar.Used-=cost;
                    if (budget<=0 || bar.Cuts.Count==0) break;
                }
                return false;
            }
            if (Place(0)) { best=bins; proven=true; break; }
            if (budget<=0) break;
            if (target==best.Count-1) proven=true;
        }
        group.Minimum=proven;
        group.Bars.AddRange(best);
    }
}
