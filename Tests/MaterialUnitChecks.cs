using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckMaterialUnits()
    {
        ComponentRow Material(string name,string stock,double? metres=null) => new()
        {
            Kind=ComponentKind.Body,SectionName="Материалы",Name=name,Material=stock,
            Amount=new MaterialAmount(.8,.000214,metres:metres),Quantity=2
        };
        foreach (string title in new[]{"Утеплитель 50","ВМ-50 ГОСТ 4640-2011","вм‑50","EURO-лайт","Изобокс  Инсайд"})
        foreach (var row in new[]{Material("Плита "+title,"Наполнитель"),Material("Вставка","Плита "+title)})
            Check(row.CountText(2,false)=="0,000428 м³" && row.CountText(2,true)=="0,000428 м³" &&
                BlankTypes.Position(row)==BlankKind.Insulation,"Insulation name and material · "+title);
        var a=Material("Гибкий РУКАВ","Резина",1.5);
        var b=Material("Вставка","Шланг 12х18",.28863);
        var missing=Material("Шланг 12х18","Резина");
        Check(a.CountText(2,false)=="3 м" && b.CountText(2,true)=="0,57726 м" &&
            BlankTypes.Position(b)==BlankKind.Hose && missing.CountText(1,false)=="н/д" &&
            missing.Warning.Contains("Длина профиля"),"A diameter or mass cannot become a hose length");
        Check(KompasAssembly.ProfileMillimetres("1,5 м")==1500 &&
            KompasAssembly.ProfileMillimetres("288.63 мм")==288.63 &&
            KompasAssembly.HoseCaption("Рукав 50х8 L=1,5 м")==1500 &&
            KompasAssembly.HoseCaption("Шланг 12,0х18,0 мм")==null,"Hose dimensions and explicit length");
        double area=45*Math.PI, length=814.56, m3=area*length*1e-9;
        double? Geometry(double end,double wall)=>KompasAssembly.HoseMillimetres(m3,6,9,area,end,12*Math.PI*length,wall);
        Check(Geometry(area,18*Math.PI*length)==length && Geometry(area*.9,18*Math.PI*length)==null &&
            Geometry(area,18*Math.PI*(length+1))==null,"Only a constant annular section supports volume / area");

        var normal=Material("Вкладыш","Резина");
        var insulation=Material("Теплозащита","ВМ-50");
        Check(!normal.SameSupply(a) && a.SameSupply(missing),"Grouping must include the measurement rule");
        var batch=new ProductionBatch(new ComponentRow {Kind=ComponentKind.Product});
        foreach(var item in new[]{a,insulation,normal}) batch.Items.Add(new ProductionItem(item));
        RequirementGroup Supplies(bool volume)
        {
            batch.PlanStock(new ProductionOptions {Volume=volume},default);
            return ProductionReports.Supplies(batch.Plan!).Single(g=>g.Title=="Материалы");
        }
        var mixed=Supplies(false);
        Check(mixed.Rows.Count==3 && mixed.Unit=="" && mixed.Quantity==null &&
            mixed.SupplySummary.Contains("3 м") && mixed.SupplySummary.Contains("1,6 кг") &&
            mixed.SupplySummary.Contains("0,000428 м³"),"Mixed material units must have independent totals");
        Check(Supplies(true).SupplySummary.Contains("0,000856 м³"),"Volume total keeps its precision");
        batch.Items.Add(new ProductionItem(missing));
        Check(Supplies(false).Rows.Single(r=>r.Unit=="м").Quantity==null,
            "An unknown segment must not be silently omitted from the order");

        foreach (var (name,kind) in new[]{("Болт М16",BlankKind.Bolt),("Винт М6",BlankKind.Bolt),
            ("Шайба 16",BlankKind.Washer),("Гайка M8",BlankKind.Nut),("Отвод 90",BlankKind.Elbow),
            ("Тройник 1-76",BlankKind.Tee),("МУФТА 15",BlankKind.Coupling),("Хомут четырехболтовый",BlankKind.Unknown)})
        {
            var item=new ComponentRow {Kind=ComponentKind.Part,Name=name,SectionName="Стандартные изделия"};
            Check(BlankTypes.Position(item)==kind && item.CountText(2,false)=="2","Standard hardware · "+name);
            item.SectionName="Прочие изделия";
            Check(BlankTypes.Position(item)==kind,"Other hardware · "+name);
            item.SectionName="Детали";
            Check(BlankTypes.Position(item)==BlankKind.Part,"No DXF or IGES must use the common symbol");
        }
        foreach(var (name,kind) in new[]{("Мотор-редуктор KF 37",BlankKind.Motor),("Гидромотор MR160",BlankKind.Motor),
            ("ЭЛЕКТРОДВИГАТЕЛЬ АИР",BlankKind.Engine),("Двигатель Д-245",BlankKind.Engine),
            ("Насос шестеренный Bowie 2400",BlankKind.Pump),("Электронасос",BlankKind.Pump),
            ("БРС Камлок SS тип DC-200",BlankKind.Camlock),("Муфта КАМЛОК",BlankKind.Camlock)})
        {
            var item=new ComponentRow {Kind=ComponentKind.Assembly,Name=name,SectionName="Прочие изделия"};
            Check(BlankTypes.Position(item)==kind && BlankTypes.Position(item,BlankKind.RoundTube)==kind &&
                item.CountText(2,false)=="2","Other product symbol · "+name);
            item.SectionName="Сборочные единицы";
            Check(BlankTypes.Position(item)==BlankKind.Unknown,"Assembly names must not trigger purchasing icons");
            item.SectionName="Стандартные изделия";
            Check(BlankTypes.Position(item)!=kind,"Equipment rules apply only to other products");
        }
        Check(BlankTypes.Position(new ComponentRow {Kind=ComponentKind.Part,SectionName="Прочие изделия",
            Name="Уплотнение",Material="Камлок"})==BlankKind.Unknown,"Use the product name only");
        var bar=new ComponentRow {Kind=ComponentKind.Part,Name="Вал",Material="Круг 35;Ст3"};
        Check(BlankTypes.For(bar)==BlankKind.RoundBar && BlankTypes.Position(bar,BlankKind.RoundBar)==BlankKind.Part,
            "Recomputing a blank cannot overwrite the common part symbol");
        foreach(int side in new[]{24,48})
        {
            var symbols=new HashSet<int>();
            foreach(BlankKind kind in Enum.GetValues(typeof(BlankKind)))
            {
                if (kind==BlankKind.Unknown) continue;
                using var bitmap=new Bitmap(side,side);
                using var canvas=Graphics.FromImage(bitmap);
                canvas.Clear(InterfaceStyle.Surface);
                BlankIcons.Draw(canvas,kind,new Rectangle(0,0,side,side),InterfaceStyle.Surface,false);
                int pixels=0,hash=17;
                for (int y=0;y<side;y++)
                for (int x=0;x<side;x++)
                {
                    int argb=bitmap.GetPixel(x,y).ToArgb();
                    if(argb!=InterfaceStyle.Surface.ToArgb()) pixels++;
                    hash=unchecked(31*hash+argb);
                }
                Check(pixels>side && symbols.Add(hash),"Missing or duplicate component icon "+kind);
            }
        }
        Console.WriteLine("PASS: hose lengths, insulation volume, mixed supply units and shared component icons.");
    }
}
