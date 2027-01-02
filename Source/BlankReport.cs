using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace KompasDrawingTools;

internal enum BlankKind
{
    Unknown, PlainPlate, Plate, BentSheet, ProfileTube, RoundTube, RoundBar, Shell, Billet,
    Part, Hose, Insulation, Bolt, Washer, Nut, Elbow, Tee, Coupling,
    Motor, Engine, Pump, Camlock, Rivet, Beam, SealProfile, Print3D, ReadyPart, Angle, Channel
}

// Both the assembly tree and the cutting report use the same stock rules.
// The measured flat takes precedence over the initial model feature list.
internal static class BlankTypes
{
    internal static readonly Regex DrawingSuffix = new(@"(?:^|\s)БЧ$", RegexOptions.IgnoreCase);
    private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Hose = new("рукав|шланг",IgnoreCase);
    private static readonly Regex Insulation = new(
        @"утеплител|[ВB][МM][\s\-‐‑‒–—−]*50(?!\d)|EURO[\s\-‐‑‒–—−]*лайт|изобокс[\s\-‐‑‒–—−]*инсайд",IgnoreCase);
    private static readonly Regex Hardware = new(
        @"(?<!\p{L})(болт|винт|закл[её]пк[аи]|rivets?|шайба|гайка|отвод|тройник|(?:полу)?муфта)(?!\p{L})",IgnoreCase);
    private static readonly Regex Equipment = new("мотор|двигатель|насос|камлок",IgnoreCase);

    internal static BlankKind MaterialKind(string name,string material,string body)
    {
        // Insulation for a hose is still insulation.
        bool Matches(Regex pattern) => pattern.IsMatch(name) || pattern.IsMatch(material) ||
            body.Length!=0 && body!=name && pattern.IsMatch(body);
        return Matches(Insulation) ? BlankKind.Insulation : Matches(Hose) ? BlankKind.Hose : BlankKind.Unknown;
    }

    private static BlankKind Fitting(string name) => Hardware.Match(name).Value.ToLowerInvariant().Replace('ё','е') switch
    {
        "болт" or "винт" => BlankKind.Bolt,
        "заклепка" or "заклепки" or "rivet" or "rivets" => BlankKind.Rivet,
        "шайба" => BlankKind.Washer,
        "гайка" => BlankKind.Nut,
        "отвод" => BlankKind.Elbow,
        "тройник" => BlankKind.Tee,
        "муфта" or "полумуфта" => BlankKind.Coupling,
        _ => BlankKind.Unknown
    };

    // The component tree shows export eligibility. The blanks report still
    // identifies the actual stock (including round bars and purchased billets).
    internal static BlankKind Position(ComponentRow row, BlankKind? measured = null)
    {
        if (row.Kind == ComponentKind.Product) return BlankKind.Unknown;
        if (row.Section==SpecificationSection.Materials) return row.SupplyKind;
        if (row.Purchased)
        {
            // Match compound names such as «электродвигатель» and prefer
            // the specific symbol for «Муфта Камлок» over a generic fitting.
            if (row.Section==SpecificationSection.Other)
            {
                switch (Equipment.Match(row.Name).Value.ToLowerInvariant())
                {
                    case "мотор": return BlankKind.Motor;
                    case "двигатель": return BlankKind.Engine;
                    case "насос": return BlankKind.Pump;
                    case "камлок": return BlankKind.Camlock;
                }
            }
            var fitting=Fitting(row.Name);
            return fitting!=BlankKind.Unknown ? fitting : Fitting(row.Material);
        }
        if (row.IsItem && row.Manual!=null) return row.Manual.Kind;
        if (row.IsItem && (row.Spec.Structural || row.Seal!=null || row.CuttingTube!=null || measured==BlankKind.Print3D))
            return measured ?? For(row);
        if (row.Section==SpecificationSection.Parts && row.Kind is ComponentKind.Part or ComponentKind.Body &&
            !row.CanIges && !row.CanDxf) return BlankKind.Part;
        return measured ?? For(row);
    }

    internal static BlankKind For(ComponentRow row, bool? folds = null)
    {
        if (!row.IsItem || row.MissingTubeStock!="") return BlankKind.Unknown;
        if (row.Seal!=null) return BlankKind.SealProfile;
        var spec = row.CuttingTube?.Spec ?? row.Spec;
        if (spec.Billet) return BlankKind.Billet;
        if (spec.Sheet)
        {
            if (row.RolledShell) return BlankKind.Shell;
            if (folds ?? (row.Sheet && row.HasBends && !row.FromSolid)) return BlankKind.BentSheet;
            return row.NoDrawing || DrawingSuffix.IsMatch(row.ExportMarking) ? BlankKind.PlainPlate : BlankKind.Plate;
        }
        if (spec.Structural) return spec.SectionKind;
        if (spec.RoundBar) return BlankKind.RoundBar;
        if (spec.RoundPipe) return BlankKind.RoundTube;
        return spec.Pipe && spec.WallThickness.HasValue ? BlankKind.ProfileTube : BlankKind.Unknown;
    }
}

// One row per manufacturing position. Mass and length are for ONE blank.
internal sealed class BlankReportRow
{
    // The same line can cover several bodies, even in different subassemblies.
    internal readonly List<ProductionItem> Sources = new();
    internal readonly string Detail, Material, Operation;
    internal int Quantity { get; private set; }
    internal readonly bool Linear, Metal;
    internal readonly BlankKind Kind;
    internal readonly double? LengthMm, MassKg;

    // Keep the reason beside the quantity in both the standalone workbook
    // and the view of a finished plan. A blank list can be built without a plan.
    internal string Information(StockPlan? plan=null)
    {
        IEnumerable<string> Lines(ProductionItem item)
        {
            var row=item.Row;
            string? omitted=plan?.Notes.FirstOrDefault(n=>n.Item==item && n.Omitted).Note;
            if (string.IsNullOrEmpty(omitted))
            {
                if (row.GeometryConflict!="") omitted=row.GeometryConflict;
                else if (row.Problem!="") omitted=row.Problem;
                else if (row.SheetIssue!="") omitted=row.SheetIssue;
                else if (row.BeamIssue!="") omitted=row.BeamIssue;
                else if (row.MissingTubeStock!="") omitted=row.MissingTubeStock;
                else if (row.SourceChanged && !row.ChangeApproved) omitted=row.Warning;
                else if (item.Layout?.Preview?.CutIssue is { Length:>0 } cut) omitted=cut;
                else if (row.Spec.Sheet && (!row.CanDxf || !item.Area.HasValue)) omitted=item.SheetFailure;
                else if (Kind==BlankKind.Unknown) omitted=item.StockReason;
            }
            if (!string.IsNullOrEmpty(omitted)) yield return "Вне раскроя · "+omitted;
            if (row.DensityIssue!="") yield return row.DensityIssue;
            if (row.LengthIssue!="") yield return row.LengthIssue;
            else if (Linear && row.MissingTubeStock=="" && row.LengthSource!="") yield return "Длина "+row.LengthSource;
            if (row.Beam?.Oblique==true) yield return "Косой рез. Сверьте торцы и припуск по КД";
            if (row.CutChoice!=null) yield return row.CutChoice.Description;
            if (row.CuttingTube is { LocalProfile:true }) yield return "Сечение и длина профиля проверены по телу";
            if (row.CuttingTube is { LocalProfile:false }) yield return "Марка по свойствам проката. Уточните плотность материала";
            if (row.ChangeApproved) yield return row.Warning;
            if (item.Choice!=null || item.PrintDrawing!=null || row.Seal!=null)
            {
                yield return item.StockReason;
                if (item.Choice!=null && row.Seal is { Measurements.Length:>0 } seal) yield return seal.Measurements;
                if (Kind is BlankKind.ReadyPart or BlankKind.Print3D or BlankKind.SealProfile) yield break;
            }
            if (!MassKg.HasValue && row.DensityIssue=="" && string.IsNullOrEmpty(omitted) && row.CuttingTube is not { LocalProfile:false })
                yield return item.InspectionError.Length!=0 ? item.InspectionError :
                    row.Amount.DensityKgM3==null ? "Нет плотности для расчёта массы" : "Масса заготовки не определена";
        }
        return string.Join("\n",Sources.SelectMany(Lines).Distinct());
    }

    internal static List<BlankReportRow> Build(IEnumerable<ProductionItem> items,CancellationToken token)
    {
        var rows=new List<BlankReportRow>();
        foreach (var group in items.Where(i=>i.Row.IsItem).GroupBy(i=>i.Row.ExportMarking,StringComparer.OrdinalIgnoreCase)
            .OrderBy(g=>g.Key,StringComparer.OrdinalIgnoreCase))
        {
            // The assembly groups by source. Identical stock can still occur
            // in two different bodies, e.g. with and without an @/L caption.
            var same=new Dictionary<(string,string,string,string,double?,double,string),BlankReportRow>();
            foreach (var item in group.OrderBy(i=>i.Row.DisplayName,StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                var line=new BlankReportRow(item);
                if (item.Row.GeometryConflict=="" && group.Key!="" && group.Count()>1 && line.MassKg is double mass &&
                    (line.Linear || item.Layout?.Preview!=null))
                {
                    string cut=line.Linear ? "" : item.Row.CutChoice?.Key ?? FlatComparison.CutKey(item.Layout!.Preview!);
                    var key=(line.Detail,line.Material,line.Operation,item.Row.EmbodimentKey,line.LengthMm,Math.Round(mass,9),cut);
                    if (same.TryGetValue(key,out var previous))
                    {
                        previous.Quantity=checked(previous.Quantity+line.Quantity);
                        previous.Sources.Add(item);
                        continue;
                    }
                    same.Add(key,line);
                }
                rows.Add(line);
            }
        }
        return rows;
    }

    private static string SheetOperation(ProductionItem item)
    {
        var diameters=item.Layout?.BendReport(item.Row).RollDiameters;
        if (diameters==null || !diameters.Any(d=>d.HasValue)) return "Гибочный станок";
        return diameters.All(d=>d.HasValue) ? "Вальцовочный станок" : "Гибка и вальцовка";
    }

    internal BlankReportRow(ProductionItem item)
    {
        Sources.Add(item);
        var row=item.Row.Spec.Sheet ? item.Row : item.VerifiedStock ?? item.Row;
        var spec=row.Spec;
        string marking=BlankTypes.DrawingSuffix.Replace(row.ExportMarking,"");
        bool noDrawing=row.NoDrawing || marking!=row.ExportMarking;
        if (marking=="") marking="н/д";
        if (noDrawing) marking+=" БЧ";
        Detail=string.Join(" - ",new[]{marking,row.DisplayName}.Where(s=>!string.IsNullOrWhiteSpace(s)));
        Quantity=row.Quantity;
        Material=Regex.Replace(row.FullMaterial,@"\s+"," ").Trim();
        Linear=spec.BarStock || spec.RoundBar;
        Metal=BendRules.MetalStock(row);
        Kind=item.StockKind;
        if (Kind is BlankKind.Print3D or BlankKind.SealProfile or BlankKind.ReadyPart)
        {
            Operation=Kind switch
            {
                BlankKind.Print3D=>"3D-печать",
                BlankKind.ReadyPart=>"Готовая деталь",
                _=>item.Choice==null ? "Уплотнительный профиль" : "Резка профиля"
            };
            if (Kind==BlankKind.SealProfile && item.Choice!=null)
            {
                Linear=true;
                LengthMm=item.Choice.Length;
            }
            Metal=false;
            return;
        }
        if (spec.Billet)
        {
            Operation="-";
            if (row.Problem=="" && (!row.SourceChanged || row.ChangeApproved)) MassKg=row.Amount.Kg;
            return;
        }
        Operation=Kind==BlankKind.Unknown && (row.Problem!="" || row.SheetIssue!="" || row.MissingTubeStock!="") ? "Проверить модель" :
            item.InPurchase ? "Уточнить поставку" :
            Kind==BlankKind.Unknown && ManualStock.Available(row) ? "Выбрать заготовку" :
            row.Preform && row.PrepareBlank ? (row.HasLouvers ? "Формовка жалюзи после резки" : "Вальцовка и сверление") :
            item.Choice!=null ? "Токарный станок" : row.RolledShell ? "Вальцовочный станок" : spec.RoundBar ? "Токарный станок" :
            spec.Structural ? "Лентопильный станок" :
            spec.Pipe ? (noDrawing ? "Лентопильный станок" : "Лазерный труборез") :
            spec.Sheet ? (!noDrawing && Kind==BlankKind.BentSheet ? SheetOperation(item) : "-") : "н/д";

        if (row.Spec.Sheet && item.VerifiedStock is { } other && other.Spec.Thickness!=spec.Thickness)
        {
            item.Issues.Add("Конфликт толщины детали и тела. Сверьте материал по КД",IssueLevel.Error);
            return;
        }
        if (row.Problem!="" || row.SourceChanged && !row.ChangeApproved || row.SheetIssue.Length!=0 ||
            row.BeamIssue.Length!=0 || row.MissingTubeStock.Length!=0 || row.DensityIssue.Length!=0) return;
        double? volume;
        if (Linear)
        {
            LengthMm=spec.RoundBar ? row.BarLengthMm : row.TubeLengthMm ?? item.Millimeters;
            if (LengthMm is not (>0 and <double.PositiveInfinity))
            {
                LengthMm=null;
                item.Issues.Add("Не определена длина заготовки");
                return;
            }
            if (spec.SectionAreaMm2 is not (>0 and <double.PositiveInfinity))
            {
                item.Issues.Add("Не определено сечение проката");
                return;
            }
            if (spec.Pipe && !spec.RoundPipe && item.ProfileSectionMm2==null)
                item.Issues.Add("Расчёт по номинальному сечению профильной трубы без радиусов углов",IssueLevel.Recommendation);
            volume=(item.ProfileSectionMm2 ?? spec.SectionAreaMm2)*LengthMm*1e-9;
        }
        else if (spec.Sheet)
        {
            // A verified turned disc has a known outside even when the
            // optional machining simplification is disabled for DXF.
            double? outside=item.OutsideArea;
            if (!row.CanDxf && row.Blank is { } disc)
                outside=Math.PI*disc.Diameter*disc.Diameter/4e6;
            double? thickness=row.ModelThickness ?? spec.Thickness;
            if (outside==null || thickness is not >0)
            {
                item.Issues.Add(outside==null ? "Не определён наружный контур заготовки" : "Не определена толщина заготовки");
                return;
            }
            volume=outside*thickness/1000;
        }
        else
        {
            if (item.TechnologyIssue=="" && !item.Issues.Contains(item.StockReason))
                item.Issues.Add(item.StockReason,item.InPurchase ? IssueLevel.Recommendation : IssueLevel.Warning);
            return;
        }
        if (volume*row.Amount.DensityKgM3 is double kg && kg>0 && kg<double.PositiveInfinity)
            MassKg=kg;
        else if (item.Row.CuttingTube is not { LocalProfile:false }) item.Issues.Add("Для расчёта массы заготовки нужна плотность материала модели");
    }
}

internal sealed partial class KompasAssembly
{
    // A part and its resulting solid may have different materials in KOMPAS.
    // Use the body's stock only if the actual geometry confirms it. Do not
    // change the assembly snapshot, the user's DXF choices or the PDO report.
    private void InspectBlankStock(AssemblyComposition data,ProductionItem item,CancellationToken token)
    {
        var row=item.Row;
        using var doc=ActiveAssembly(token,data);
        WithCurrentPart(doc,data,row,token,row.AssemblyMachining ? null : Measure);
        if (row.AssemblyMachining) WithStockPart(data,row,token,(part,_)=>Measure(part));
        void Measure(ComDispatch part)
        {
            using var feature=As(part,"IFeature7");
            foreach (var obj in Objects(feature.GetById(2010,"ResultBodies")))
            {
                using var body=As(obj,"IBody7");
                if (!body.GetBool("IsSolid") || row.Kind==ComponentKind.Body && body.GetInt("BodyId")!=row.BodyId) continue;
                using var mass=As(body,"IMassInertiaParam7");
                string material=mass.Get<string>("Material").Trim();
                var bounds=BodyBounds(body);
                if (material!="" && material!=row.Material)
                {
                    var stock=row.ForBranch(row.Quantity);
                    stock.Material=material;
                    stock.Amount=ReadAmount(body);
                    if (row.Spec.Pipe && stock.Spec.Pipe && !stock.Spec.RoundPipe && bounds is { } b &&
                        row.Spec.AxialMillimeters(b.X,b.Y,b.Z)==null &&
                        stock.Spec.AxialMillimeters(b.X,b.Y,b.Z) is double size)
                    {
                        stock.TubeLengthMm=Math.Round(size,6);
                        item.VerifiedStock=stock;
                    }
                    if (item.VerifiedStock!=null)
                        item.Issues.Add($"В отчёте использован материал тела {stock.Spec.Stock}. В детали указан {row.Spec.Stock}");
                }
                var source=item.VerifiedStock ?? row;
                if (source.Spec.Pipe && source.Spec.SectionAreaMm2 is double area &&
                    (source.TubeLengthMm ?? item.Millimeters) is double length)
                    item.ProfileSectionMm2=ProfileSection(body,bounds,length,area,token);
                return;
            }
        }
    }

    // Matching end faces include the real corner radii. For a mitre cut,
    // project each end onto the plane normal to the verified profile axis.
    private double? ProfileSection(ComDispatch body,(double X,double Y,double Z)? bounds,double length,
        double nominal,CancellationToken token)
    {
        using var solid=As(body,"IFeature7");
        var planes=new List<PlateBlank.Plane>();
        var projected=new List<double>();
        var axes=bounds is { } size ? new[]{size.X,size.Y,size.Z} : Array.Empty<double>();
        int axis=Array.FindIndex(axes,d=>Math.Abs(d-length)<.001);
        if (axes.Count(d=>Math.Abs(d-length)<.001)!=1) axis=-1;
        bool Plausible(double a) => a>=nominal*Math.PI/4 && a<=nominal+.0001;
        foreach (var entity in Objects(solid.Get<object>("ModelObjects",6)))
        {
            token.ThrowIfCancellationRequested();
            using var face=As(entity,"IFace");
            if (!face.GetBool("IsPlanar")) continue;
            double area=Convert.ToDouble(face.Call("GetArea",1));
            if (area<nominal*Math.PI/4) continue;
            using var surface=face.RequireObject("MathSurface");
            var matrix=Matrix(surface);
            if (Plausible(area)) planes.Add(new PlateBlank.Plane(area,matrix));
            if (axis>=0 && Math.Abs(matrix[8+axis])>1e-8)
                projected.Add(area*Math.Abs(matrix[8+axis]));
        }
        foreach (var a in planes)
        foreach (var b in planes)
            if (Math.Abs(a.Area-b.Area)<.0001 && a.Alignment(b)>1-1e-8 && Math.Abs(a.Distance(b)-length)<.001)
                return a.Area;
        if (projected.Count==2 && projected.All(Plausible) && Math.Abs(projected[0]-projected[1])<.0001)
            return projected[0];
        return null;
    }
}
