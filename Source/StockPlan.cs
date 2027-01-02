using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace KompasDrawingTools;

// One group corresponds to a purchasable material, including both standards.
// Lengths and coordinates are in mm. A repeated component contributes its
// quantity in the complete product, not just in the immediate parent.
internal sealed class StockGroup
{
    internal readonly List<ProductionItem> Items = new();
    internal readonly string Material;
    internal string Name => Sheet ? Material+" · "+Format+" мм" : Material;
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
    internal string Format => SheetFormat.Dimensions(Width,Length);
    internal string Usable => SheetFormat.Dimensions(Width-2*StockPlan.Edge,Length-2*StockPlan.Edge);
    internal string BarSizes => string.Join(" + ",Bars.GroupBy(b=>b.Length).OrderBy(b=>b.Key)
        .Select(g=>$"{g.Count()} × {g.Key} мм"));
    internal StockGroup(string material, double width, double length) => (Material,Width,Length)=(material,width,length);
}

internal readonly struct StockNote
{
    internal readonly ProductionItem Item;
    internal readonly string Note;
    internal readonly bool Omitted, FormatWarning, MissingSheetFormat;
    internal ReviewIssue Finding => new(Note, Omitted ? IssueLevel.Warning : IssueLevel.Recommendation);
    internal StockNote(ProductionItem item,string note,bool omitted,bool formatWarning=false,bool missingSheetFormat=false) =>
        (Item,Note,Omitted,FormatWarning,MissingSheetFormat)=(item,note,omitted,formatWarning,missingSheetFormat);
}

internal sealed class StockPlan
{
    internal SheetEdits? Edits;
    internal const double Edge = 5;
    internal readonly List<StockGroup> Groups = new();
    internal readonly List<StockNote> Notes = new();
    internal IEnumerable<StockNote> FormatWarnings => Notes.Where(n=>n.FormatWarning);
    private static readonly SheetFormat SmallerSheet=new("",1250,2500);
    internal static string FormatNotice=>"Подходит "+SmallerSheet.Size;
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
    internal IEnumerable<(int Number,StockGroup Group,SheetNester.Board Board)> SheetLayouts(int? sheetNumber = null)
    {
        if (sheetNumber.HasValue && (sheetNumber < 1 || sheetNumber > Sheets))
            throw new UserInputException("Выбранный лист отсутствует в текущем раскрое.");
        int number=0;
        foreach (var group in Groups)
        foreach (var board in group.Boards)
        {
            number++;
            if (!sheetNumber.HasValue || number==sheetNumber) yield return (number,group,board);
        }
    }
    internal int Nested => Groups.Sum(g=>g.Boards.Sum(b=>b.Parts.Count(p=>p.Host!=null)));
    internal bool HasCutouts => UseCutouts || Nested>0;
    internal int Bars => Groups.Sum(g=>g.Bars.Count);
    internal bool HasBeams => input.Any(i=>i.CuttingRow.Spec.Structural);
    internal string BarsTitle => HasBeams ? "Хлысты" : "Трубы";
    internal int SkippedSheets => Notes.Where(n=>n.Omitted && n.Item.Row.Spec.Sheet && !n.Item.Row.MissingLink)
        .Sum(n=>n.Item.Row.Quantity);
    internal string SheetSummary
    {
        get
        {
            int placed=SheetLayouts().Sum(s=>s.Board.Parts.Count);
            int skipped=SkippedSheets;
            return $"Раскрой · листов {Sheets} · размещено {placed} из {placed+skipped} шт."+
                (skipped==0 ? "" : $" · не размещено {skipped} шт.")+
                (MissingModels==0 ? "" : " · "+Incomplete(MissingModels));
        }
    }
    internal int Missed => Notes.Where(n=>n.Omitted && !n.Item.Row.MissingLink).Sum(n=>n.Item.Row.Quantity);
    internal readonly int MissingModels;
    internal static int CountMissingModels(IEnumerable<ProductionItem> items,IEnumerable<ComponentRow>? source=null)
    {
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int unnamed=0;
        // A report may select only leaf parts. Keep missing assemblies in the
        // product warning, without assigning them a made-up quantity of blanks.
        var rows=items.Select(i=>i.Row);
        if (source!=null) rows=rows.Concat(source);
        foreach (var row in rows.Where(r=>r.MissingLink).Distinct())
        {
            string path=row.FileName.Split('|')[0];
            if (path.Length==0) unnamed++;
            else paths.Add(path);
        }
        return paths.Count+unnamed;
    }
    internal static string Incomplete(int count) => count==0 ? "" : $"Состав неполный · не найдено моделей {count}";
    internal int Unclassified => Additional.Where(i=>i.StockKind==BlankKind.Unknown && !i.InPurchase).Sum(i=>i.Row.Quantity);
    internal int InPurchasedAssembly => Additional.Where(i=>i.InPurchase).Sum(i=>i.Row.Quantity);
    internal int WithoutKind => Unclassified+InPurchasedAssembly;
    internal int PendingSeals => Additional.Where(i=>i.StockKind==BlankKind.SealProfile && i.Choice==null).Sum(i=>i.Row.Quantity);
    internal IReadOnlyList<StockNote> ExportNotes(ProductionOptions order,bool standalonePart)
    {
        // A part DXF needs no stock size. Keep the full calculation in the reports and layout log.
        if (!standalonePart || order.SheetDxf || (order.Workbook && !order.Pdo)) return Notes;
        return Notes.Where(n=>!n.MissingSheetFormat).ToArray();
    }

    internal string Summary => (Subset ? "По выбору" : "На изделие") + $" · листов {Sheets} · хлыстов {Bars}" +
        (HasCutouts && Sheets>0 ? $" · в вырезах {Nested} шт." : "") +
        (Missed==0 ? "" : $" · не размещено {Missed} шт.")+
        (WithoutKind==0 ? "" : $" · вид не определён {WithoutKind} шт.")+
        (InPurchasedAssembly==0 ? "" : $" (в стандартных и прочих узлах {InPurchasedAssembly}, вне них {Unclassified})")+
        (PendingSeals==0 ? "" : $" · уточнить поставку уплотнений {PendingSeals} шт.")+
        (MissingModels==0 ? "" : " · "+Incomplete(MissingModels))+
        (Edits?.Changed==true ? " · ручная правка" : "");
    internal string Parameters => $"Край листа {Edge} мм · зазор {ProductMaterial.Mm(Gap)} мм · пропил между отрезками {ProductMaterial.Mm(Kerf)} мм";
    internal string Details => string.Join(Environment.NewLine,new[]{Summary,Parameters,Variant}.Where(s=>s.Length!=0)
        .Concat(Groups.Select(g=>g.Name+"   —   "+(g.Sheet ? $"{g.Count} лист. · рабочий формат {g.Usable} мм" : g.BarSizes)))
        .Concat(Notes.Select(n=>n.Item.Row.Description+"   ·   "+n.Note)));

    private StockPlan(ProductionOptions options, IReadOnlyList<ProductionItem> items, IEnumerable<ComponentRow> source)
    {
        input=items.ToArray();
        sourceRows=source.ToArray();
        MissingModels=CountMissingModels(input,sourceRows);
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
        var formats = SheetFormat.ModelFormats(plan.sourceRows);
        var groups = new Dictionary<(string Stock,double? Thickness,double Width,double Length),StockGroup>();
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            var row=item.CuttingRow;
            // All workbooks need the original occurrences, including those
            // whose links must be restored before placing the order.
            bool supply=item.Row.Purchased || item.Row.Section==SpecificationSection.Materials;
            if (supply) plan.Supplies.Add(item.Row);
            if (row.MissingLink)
            {
                Skip("Потеряна связь. Выполните «Восстановить связи…» и проверьте исполнение");
                continue;
            }
            if (supply || !row.IsItem) continue;
            if (item.Row.GeometryConflict.Length!=0)
            {
                Skip(item.Row.GeometryConflict);
                continue;
            }
            if (row.Problem.Length>0)
            {
                Skip(row.Problem);
                continue;
            }
            if (row.SheetIssue.Length>0 && !row.CanDxf)
            {
                Skip(row.SheetIssue);
                continue;
            }
            if (row.MissingTubeStock.Length!=0)
            {
                Skip(row.MissingTubeStock);
                continue;
            }
            var spec=row.Spec;
            if (row.LengthIssue.Length!=0) plan.Notes.Add(new(item,row.LengthIssue,false));
            if (row.DensityIssue.Length>0) plan.Notes.Add(new(item,row.DensityIssue,false));
            if (row.BeamIssue.Length>0)
            {
                Skip(row.BeamIssue);
                continue;
            }
            if (!spec.Sheet && !spec.BarStock)
            {
                plan.Additional.Add(item);
                continue;
            }
            void Skip(string message) => plan.Notes.Add(new(item,message,true));
            double width=0, length=0;
            string name=spec.SheetMaterial ?? Material(row);
            if (row.SourceChanged && !row.ChangeApproved)
            {
                Skip(row.Warning);
                continue;
            }
            if (spec.Sheet)
            {
                if (item.Layout?.Preview is { } projection && projection.Selection!=row.CutChoice)
                {
                    Skip(CutSelection.Stale);
                    continue;
                }
                if (item.Layout?.Preview?.CutIssue is { Length: >0 } cutIssue)
                {
                    Skip(cutIssue);
                    continue;
                }
                if (!row.CanDxf || item.Layout?.Preview == null || !item.Area.HasValue)
                {
                    Skip(item.SheetFailure);
                    continue;
                }
                var size=spec.SheetSize;
                if (!(spec.Thickness is >0 and <double.PositiveInfinity) || !size.HasValue && spec.Grade.Length==0)
                {
                    Skip("Укажите толщину и марку листа в материале модели");
                    continue;
                }
                if (!size.HasValue &&
                    SheetFormat.Find(options.Formats,spec.StockKey) is SheetFormat chosen)
                {
                    size=(chosen.Width,chosen.Length);
                }
                if (!size.HasValue)
                {
                    if (!formats.TryGetValue((spec.StockKey,spec.Thickness),out var known) || known.Length!=1)
                    {
                        plan.Notes.Add(new(item,"Не задан однозначный формат листа · "+spec.ShortName+". Откройте «Раскрой → Габариты листа».",
                            true,missingSheetFormat:true));
                        continue;
                    }
                    size=known[0].Spec.SheetSize;
                    plan.Notes.Add(new(item,"Подставлен единственный формат "+SheetFormat.Dimensions(size!.Value.Width,
                        size.Value.Length)+" мм по материалу "+known[0].ExportMarking,false));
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
                if ((!row.CanIges && row.Beam==null) || !(item.Millimeters is double mm) || !(mm>0) || spec.Stock=="Труба")
                {
                    Skip(spec.Structural ? "Не определены сечение или длина профиля" : "Не определены сечение или длина трубы");
                    continue;
                }
                if (mm>12000)
                {
                    Skip("Деталь длиннее 12 000 мм. Требуется специальный хлыст");
                    continue;
                }
            }
            var key=(spec.StockKey,spec.Thickness,width,length);
            if (!groups.TryGetValue(key,out var group)) groups.Add(key,group=new StockGroup(name,width,length));
            group.Items.Add(item);
        }
        // Geometry is fully managed here. Each worker owns a disjoint group.
        // Merge only after all workers finish, in the same order as the serial plan.
        var ordered = groups.Values.OrderByDescending(g=>g.Sheet)
            .ThenBy(g=>g.Items[0].CuttingRow.Spec.Grade).ThenBy(g=>g.Items[0].Row.Spec.Thickness).ThenBy(g=>g.Name).ToArray();
        var notes = ordered.Select(_ => new List<StockNote>()).ToArray();
        // A missing flat or a partial selection cannot establish a fit for
        // the complete order. Use the same stock key as the main calculation.
        var ready=new HashSet<ComponentRow>(ordered.SelectMany(g=>g.Items).Select(i=>i.Row));
        var incomplete=new HashSet<string>(plan.sourceRows.Concat(items.Select(i=>i.Row))
            .Where(r=>r.IsItem && r.Spec.Sheet && !ready.Contains(r) &&
                (r.Spec.SheetSize==null || r.Spec.SheetSize==(1500,3000)))
            .Select(r=>r.Spec.StockKey));
        void Arrange(int index)
        {
            token.ThrowIfCancellationRequested();
            var group = ordered[index];
            group.Items.Sort((a,b)=>string.CompareOrdinal(a.Row.ExportMarking,b.Row.ExportMarking));
            if (!group.Sheet) { PipeNester.Arrange(group,plan.Kerf,token); return; }
            var first=group.Items[0];
            var spec=first.Row.Spec;
            SheetNester.Arrange(group,plan,notes[index],token);
            if (group.Width==1500 && group.Length==3000 && notes[index].Count==0 && !spec.MeasuredSheet &&
                spec.Thickness is 1 or 1.5 && !incomplete.Contains(spec.StockKey) &&
                SheetNester.FitsOneSheet(group,SmallerSheet,plan,token))
            {
                notes[index].Add(new(first,$"{FormatNotice} мм. Все детали ({group.Pieces} шт.) помещаются на один лист "+
                    $"вместо 1500 × 3000 мм. Материал — {group.Name}",false,formatWarning:true));
            }
        }
        if (ordered.Length < 2 || Workload.Workers == 1)
        {
            for (int i = 0; i < ordered.Length; i++) Arrange(i);
        }
        else
        {
            var workers = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Workload.Workers };
            try { Parallel.For(0, ordered.Length, workers, Arrange); }
            catch (AggregateException ex)
            {
                token.ThrowIfCancellationRequested();
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.Flatten().InnerExceptions[0]).Throw();
                throw;
            }
        }
        for (int i = 0; i < ordered.Length; i++)
        {
            plan.Notes.AddRange(notes[i]);
            if (ordered[i].Count > 0) plan.Groups.Add(ordered[i]);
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
        internal void Add(ProductionItem cut, decimal cost)
        {
            Used += cost;
            Cuts.Add(cut);
        }
    }

    // Each cut over 6 m requires its own 12 m bar. Pack the other cuts into
    // those tails first, minimizing the number of additional 6 m bars.
    internal static void Arrange(StockGroup group, double gap, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        decimal kerf = (decimal)gap;
        // Sort positions before expanding quantities, keeping the source order for equal lengths.
        var parts = group.Items.OrderByDescending(item => item.Millimeters).ToArray();
        var small = parts.Where(i => i.Millimeters <= 6000)
            .SelectMany(i => Enumerable.Repeat((Item: i, Length: (decimal)i.Millimeters!.Value), i.Row.Quantity)).ToArray();
        List<Bar> LongBars()
        {
            var bars = new List<Bar>();
            foreach (var part in parts.TakeWhile(i => i.Millimeters > 6000))
            for (int i = 0; i < part.Row.Quantity; i++)
            {
                token.ThrowIfCancellationRequested();
                var bar = new Bar(12000);
                bar.Add(part, (decimal)part.Millimeters!.Value);
                bars.Add(bar);
            }
            return bars;
        }
        var best = LongBars();
        int required = best.Count;
        decimal total = small.Sum(i => i.Length + kerf) - best.Sum(b => b.Remaining);
        int lower = required + Math.Max(0, (int)Math.Ceiling(total / (6000 + kerf)));

        // All open bars already contain a cut. The smallest sufficient tail is the same
        // best fit as a full scan. Break ties by original bar number to keep layouts stable.
        var tails = new SortedSet<(decimal Space, int Index)>();
        decimal minimum = small.Length == 0 ? decimal.MaxValue : small[small.Length - 1].Length + kerf;
        void IndexTail(int i)
        {
            if (best[i].Remaining >= minimum) tails.Add((best[i].Remaining, i));
        }
        for (int i = 0; i < best.Count; i++) IndexTail(i);
        foreach (var cut in small)
        {
            token.ThrowIfCancellationRequested();
            int index = best.Count;
            decimal cost = cut.Length + kerf;
            if (tails.Count > 0 && tails.Max.Space >= cost)
            {
                var match = tails.GetViewBetween((cost, 0), tails.Max).Min;
                tails.Remove(match);
                index = match.Index;
            }
            else
            {
                best.Add(new Bar(6000));
                cost = cut.Length;
            }
            best[index].Add(cut.Item, cost);
            IndexTail(index);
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
                    decimal cost = cut.Length + (bar.Cuts.Count == 0 ? 0 : kerf);
                    if (bar.Remaining<cost || !tried.Add(bar.Remaining-cost)) continue;
                    bar.Add(cut.Item, cost);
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
