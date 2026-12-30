using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace KompasDrawingTools;

// One immutable view of a completed whole-product job. Assign placements by
// production item, never by marking: a marking may be absent or duplicated.
internal sealed class ProductionReports
{
    internal readonly StockPlan Plan;
    internal readonly List<BlankReportRow> Blanks;
    internal readonly Dictionary<ProductionItem, BlankReportRow> Lines;
    internal readonly List<ReportLayout> Sheets = new(), Tubes = new();
    internal readonly Dictionary<BlankReportRow,List<ReportLayout>> Locations = new();
    internal readonly List<RequirementGroup> Groups = new();
    internal readonly ComponentRow Product;
    internal readonly double? KnownMass;
    internal readonly int Unknown;
    internal double? Mass => Unknown==0 ? KnownMass : null;

    internal void WriteExcel(string folder,bool pdo,ExportResult result,CancellationToken token,Action? beforePublish = null,
        BlankSections? sections = null)
    {
        token.ThrowIfCancellationRequested();
        sections??=BlankSections.Metal;
        var rows=pdo ? Blanks : Blanks.Where(sections.Includes).ToList();
        var components=pdo ? null : sections.Components(Plan.Supplies,Plan.Volume);
        if (!pdo && rows.Count==0 && components!.Count==0)
            throw new UserInputException("Нет позиций для выбранных разделов. Откройте «Заготовки → Ведомость → Разделы…».");
        string name=pdo ? "Отчёт ПДО" : "Отчёт по заготовкам";
        ExportFiles.Write(result,ProductionOptions.Next(folder,name,".xlsx"),file=>
        {
            if (pdo) StockWorkbook.WritePdo(file,this,token);
            else StockWorkbook.WriteBlankReport(file,Product,rows,token,Plan,components);
        }, beforePublish);
    }

    internal static (double? Kg,int Unknown) Total(IEnumerable<BlankReportRow> rows)
    {
        double? known=null;
        int unknown=0;
        foreach (var row in rows)
        {
            if (row.MassKg is double mass) known=(known??0)+row.Quantity*mass;
            else unknown+=row.Quantity;
        }
        return (known,unknown);
    }

    internal ProductionReports(ProductionBatch batch, CancellationToken token)
        : this(batch.Product,BlankReportRow.Build(batch.Items,token),
            batch.Plan ?? throw new InvalidOperationException("Сначала выполните расчёт раскроя."),token) { }

    // The editor can renumber boards or move copies to a different format.
    // Reindex the edited placements without reading the product or rebuilding geometry.
    internal ProductionReports WithLayout(StockPlan updated) => new(Product,Blanks,updated,default);

    private ProductionReports(ComponentRow product,List<BlankReportRow> blanks,StockPlan plan,CancellationToken token)
    {
        Plan=plan;
        Product=product;
        Blanks=blanks;
        Lines = Blanks.SelectMany(r=>r.Sources.Select(i=>(Item:i,Line:r))).ToDictionary(p=>p.Item,p=>p.Line);
        foreach (var line in Blanks) Locations.Add(line,new List<ReportLayout>());
        (KnownMass,Unknown)=Total(Blanks);
        var sheets = new RequirementGroup("Листовой прокат","лист");
        var tubes = new RequirementGroup("Трубы","хлыст");
        var beams = new RequirementGroup("Фасонный прокат","хлыст");
        var round = new RequirementGroup("Круг","шт.");
        var other = new RequirementGroup("Другие заготовки","шт.");
        var seals=new RequirementGroup("Уплотнения · уточнить поставку","шт.",shortTitle:"Уплотнения");
        var cutSeals=new RequirementGroup("Уплотнительные профили","м",shortTitle:"Профиль, м");
        var printed=new RequirementGroup("3D-печать","шт.",shortTitle:"3D-печать");
        var ready=new RequirementGroup("Готовые детали","шт.",shortTitle:"Готовые детали");
        var purchased=new RequirementGroup("Стандартные и прочие узлы · уточнить поставку","шт.",shortTitle:"Внутри узлов");
        var unknown=new RequirementGroup("Уточнить вид заготовки","шт.",shortTitle:"Без вида");
        var blocked=new RequirementGroup("Изготовление остановлено","шт.",shortTitle:"Остановлено");
        Groups.AddRange(new[]{sheets,tubes,round});
        var placed = new Dictionary<ProductionItem,int>();
        void Include(ReportLayout layout,Requirement row)
        {
            token.ThrowIfCancellationRequested();
            foreach (var item in layout.Items)
            {
                var line=Lines[item];
                var locations=Locations[line];
                if (locations.Count==0 || locations[locations.Count-1]!=layout) locations.Add(layout);
                placed.TryGetValue(item,out int count);
                placed[item]=count+1;
                row.Mass+=line.MassKg;
                if (item.Row.DensityIssue!="") row.AddNotice(item.Row.DensityIssue);
                if (item.Row.LengthIssue!="") row.AddNotice(item.Row.LengthIssue);
                if (item.Choice!=null) row.AddNotice(item.Choice.Description);
                if (item.Row.Beam?.Oblique==true) row.AddNotice("Есть косые торцы. Сверьте припуск по КД");
                if (item.Row.CuttingTube is { LocalProfile:false }) row.AddNotice("Уточните плотность материала унаследованного профиля");
            }
        }
        foreach (var group in Plan.Groups)
        {
            if (group.Sheet)
            {
                string suffix=" · "+group.Format+" мм";
                string name=group.Name.EndsWith(suffix,StringComparison.Ordinal)
                    ? group.Name.Substring(0,group.Name.Length-suffix.Length) : group.Name;
                var need=new Requirement(name,group.Format,group.Boards.Count);
                sheets.Rows.Add(need);
                foreach (var board in group.Boards)
                {
                    var layout=new ReportLayout(Sheets.Count+1,group,board,null);
                    Sheets.Add(layout);
                    Include(layout,need);
                }
            }
            else
            {
                // Separate 6 m and 12 m stock, preserving the order of the cutting book.
                var lengths=new Dictionary<int,Requirement>();
                foreach (var bar in group.Bars)
                {
                    if (!lengths.TryGetValue(bar.Length,out var need))
                    {
                        lengths[bar.Length]=need=new Requirement(group.Name,bar.Length.ToString(),0);
                        (group.Items[0].CuttingRow.Spec.Structural ? beams : tubes).Rows.Add(need);
                    }
                    need.Quantity++;
                    var layout=new ReportLayout(Tubes.Count+1,group,null,bar);
                    Tubes.Add(layout);
                    Include(layout,need);
                }
            }
        }

        // A missing format must not drop the material from procurement, or
        // turn the number of unplaced parts into a count of purchased sheets.
        var unplaced=new Dictionary<(RequirementGroup,string),Requirement>();
        foreach (var pair in Lines)
        {
            token.ThrowIfCancellationRequested();
            var item=pair.Key;
            var stock=item.VerifiedStock ?? item.Row;
            placed.TryGetValue(item,out int n);
            int rest=item.Row.Quantity-n;
            if (rest<=0) continue;
            var omitted=plan.Notes.FirstOrDefault(n=>n.Item==item && n.Omitted).Note;
            var section=item.Row.MissingTubeStock!="" ? blocked : stock.Spec.Sheet ? sheets : stock.Spec.Pipe ? tubes :
                stock.Spec.Structural ? beams : stock.Spec.RoundBar ? round : pair.Value.Kind switch
                {
                    BlankKind.Print3D=>printed,
                    BlankKind.SealProfile=>pair.Value.LengthMm.HasValue ? cutSeals : seals,
                    BlankKind.ReadyPart=>ready,
                    BlankKind.Unknown when !string.IsNullOrEmpty(omitted)=>blocked,
                    BlankKind.Unknown=>item.InPurchase ? purchased : unknown,
                    _=>other
                };
            string material=StockPlan.Material(stock);
            if (section==printed || section==ready || section==purchased || section==blocked || section==unknown)
                material=pair.Value.Detail+(material=="" ? "" : " · "+material);
            if (material.Length==0) material="н/д · "+pair.Value.Detail;
            var key=(section,material);
            if (!unplaced.TryGetValue(key,out var need))
            {
                unplaced[key]=need=new Requirement(material,"",section==sheets || section==tubes || section==beams ? null : (double?)0);
                section.Rows.Add(need);
            }
            if (section==cutSeals) need.Quantity+=rest*pair.Value.LengthMm/1000;
            else if (need.Quantity.HasValue) need.Quantity+=rest;
            else need.Unplaced+=rest;
            need.Mass+=rest*pair.Value.MassKg;
            if (!string.IsNullOrEmpty(omitted)) need.AddNotice(omitted);
            else if (item.StockReason!="") need.AddNotice(item.StockReason);
            if (item.Row.DensityIssue!="") need.AddNotice(item.Row.DensityIssue);
        }
        foreach (var group in new[]{beams,other,printed,cutSeals,seals,ready,purchased,unknown,blocked})
            if (group.Rows.Count>0) Groups.Add(group);
        Groups.AddRange(Supplies(Plan));
    }

    internal static IEnumerable<RequirementGroup> Supplies(StockPlan plan) =>
        Supplies(plan.Supplies,plan.Volume,null);

    internal static IEnumerable<RequirementGroup> Supplies(IEnumerable<ComponentRow> supplies,bool volume,BlankSections? sections)
    {
        string Key(string s)=>Regex.Replace(s.Trim(),@"\s+"," ").ToUpperInvariant();
        foreach (var section in new[]{SpecificationSection.Standard,SpecificationSection.Other,SpecificationSection.Materials})
        {
            if (sections!=null && !sections.Includes(section)) continue;
            bool material=section==SpecificationSection.Materials;
            string title=material ? "Материалы" : section==SpecificationSection.Standard ? "Стандартные изделия" : "Прочие изделия";
            var group=new RequirementGroup(title,material ? volume ? "м³" : "кг" : "шт.",true);
            var rows=supplies.Where(r=>r.Section==section).OrderBy(r=>r.DisplayName);
            foreach (var set in rows.GroupBy(r=>material ? r.SupplyKey+"\0"+Key(sections?.PlateType(r) ?? "") :
                Key(r.ExportMarking+"|"+r.Name) + (r.Kind==ComponentKind.Body ? "|"+r.MaterialKey+"|"+r.Dimensions : "")))
            {
                var row=set.First();
                string name=material && row.Material!="" ? StockPlan.Material(row) : row.DisplayName;
                string code=material && set.Select(r=>r.ExportMarking).Distinct().Count()>1 ? "" : row.ExportMarking;
                double? amount=0;
                var measure=row.Measure(volume);
                foreach (var item in set) amount+=material ? item.Amount.Value(measure)*item.Quantity : item.Quantity;
                var info=material ? amount.HasValue ? "По свойствам модели" :
                    measure==MaterialUnit.Metres ? "Не определена длина. Проверьте «Длину профиля»." : "Отсутствуют данные МЦХ" :
                    string.Join("\n",set.Select(r=>r.PurchaseIssue+
                        (r.Kind==ComponentKind.Body && r.Spec.Pipe ? "\n"+r.Spec.ShortName+
                        (r.Dimensions=="" ? "" : " · L = "+r.Dimensions+" мм") : "")).Where(s=>s!="").Distinct());
                string unit=material ? MaterialAmount.Label(measure) : "шт.";
                if (material && sections?.PlateType(row) is { Length: >0 } plate)
                {
                    name=plate;
                    unit="пласт.";
                    if (amount.HasValue) info=MaterialAmount.Number(amount,"м³")+" м³ · по "+
                        sections.PlateVolume.ToString("0.######",System.Globalization.CultureInfo.GetCultureInfo("ru-RU"))+" м³/пласт.";
                    amount=sections.PlateCount(set);
                }
                group.Rows.Add(new Requirement(name,"",amount){Code=code,Note=info,Kind=BlankTypes.Position(row),Unit=unit});
            }
            yield return group;
        }
    }
}

internal sealed class RequirementGroup
{
    internal readonly string Title;
    internal readonly string? ShortTitle;
    private readonly string defaultUnit;
    internal readonly bool Supply;
    internal readonly List<Requirement> Rows=new();
    internal RequirementGroup(string title,string unit,bool supply=false,string? shortTitle=null) =>
        (Title,defaultUnit,Supply,ShortTitle)=(title,unit,supply,shortTitle);
    internal string Unit => !Supply || Rows.Count==0 ? defaultUnit :
        Rows.All(r=>r.Unit==Rows[0].Unit) ? Rows[0].Unit : "";
    internal int Missed => Rows.Sum(r=>r.Unplaced);
    internal double? Mass => Rows.Any(r=>!r.Mass.HasValue) ? null : Rows.Sum(r=>r.Mass);
    internal double? Quantity => Supply && (Unit=="" || Rows.Any(r=>!r.Quantity.HasValue)) ? null : Rows.Sum(r=>r.Quantity);
    internal string SupplySummary => string.Join(" · ",Rows.GroupBy(r=>r.Unit).Select(set =>
        MaterialAmount.Number(set.Any(r=>r.Quantity==null) ? null : set.Sum(r=>r.Quantity),set.Key)+" "+set.Key));
}

internal sealed class Requirement
{
    internal readonly string Name,Format;
    internal string Unit="";
    internal BlankKind Kind;
    internal string Code="",Note="";
    internal int Unplaced;
    private readonly List<string> notices=new();
    internal void AddNotice(string message)
    {
        if (!notices.Contains(message)) notices.Add(message);
    }
    internal string Information => string.Join("\n",new[]{Unplaced>0 ? $"Вне раскроя {Unplaced} шт." : ""}
        .Concat(notices.Take(3)).Concat(new[]{notices.Count>3 ? "Остальные причины см. в ведомости заготовок" : ""})
        .Where(s=>s.Length!=0));
    internal double? Quantity,Mass=0;
    internal Requirement(string name,string format,double? quantity) => (Name,Format,Quantity)=(name,format,quantity);
}

internal sealed class ReportLayout
{
    internal readonly int Number;
    internal readonly StockGroup Group;
    internal readonly SheetNester.Board? Board;
    internal readonly PipeNester.Bar? Bar;
    internal readonly ProductionItem[] Items;
    internal string Label => (Board!=null ? "Лист " : "Хлыст ")+Number;
    internal ReportLayout(int number,StockGroup group,SheetNester.Board? board,PipeNester.Bar? bar)
    {
        (Number,Group,Board,Bar)=(number,group,board,bar);
        Items=board!=null ? board.Parts.Select(p=>p.Shape.Item).ToArray() : bar!.Cuts.ToArray();
    }
    public override string ToString()=>Label;
}
