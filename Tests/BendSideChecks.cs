using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Numerics;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckBendSide()
    {
        CheckBendRules();
        CheckChannelRules();
        CheckBendPreview();
        CheckMeasuredStock();
        var blank=new CuttingDxf();
        blank.Line(0,0,100,0);
        blank.Arc(100,35,35,270,90,false);
        blank.Line(100,70,0,70);
        blank.Line(0,70,0,0);
        blank.Circle(20,10,4);
        blank.Ellipse(68,32,6,0,0,3);
        var result=new ExportResult();
        void Fold(double x,bool inside,double angle)
        {
            blank.Bend(x,70,x,0);
            result.Bends.Add(new KompasAssembly.BendLocation(blank.Geometry.Last().Points,inside,angle,
                3,Vector3.UnitX,Vector3.UnitY));
        }
        Fold(40,false,90.00000001);
        Fold(54,true,45);
        Check(KompasAssembly.PreferInward(blank,result)==blank && !result.Bends[0].Inward,
            "Equal counts keep the original side");
        Fold(85,false,89.9);
        var turned=KompasAssembly.PreferInward(blank,result);
        var bends=result.Bends;
        Check(turned!=blank && turned.Closed && bends[0].Inward && !bends[1].Inward && bends[2].Inward &&
            bends[0].Axis[0]==-40 && bends[0].Axis==turned.Geometry[6].Points && bends[0].From==Vector3.UnitX &&
            bends[0].To==Vector3.UnitY && bends[0].InnerRadius==3,"Reverse sides and preserve model correspondence");
        Check(bends[0].Label(false)=="" && bends[0].Label(true)=="90" &&
            bends[1].Label(false)=="135" && bends[2].Label(false)=="90,1","Included angles survive mirroring. Filter only displayed 90 degrees");
        var arc=turned.Geometry[1].Points;
        Check(arc.SequenceEqual(new[]{-100d,35,35,90,270}) && turned.Geometry[4].Points[0]==-20 &&
            turned.Geometry[5].Points[0]==-74 && turned.Geometry[5].Weights.SequenceEqual(blank.Geometry[5].Weights) &&
            blank.Geometry[5].Points[0]==74,"Mirror arcs, holes and rational control points exactly once");
        double Area(CuttingDxf d) => FlatArea.Measure(d,new List<FlatArea.Loop>())!.Value;
        Check(Math.Abs(Area(turned)-Area(blank))<1e-10 && KompasAssembly.PreferInward(turned,result)==turned,
            "Same area and stable orientation");
        var partial=new ExportResult();
        partial.Bends.Add(bends[1]);
        Check(KompasAssembly.PreferInward(blank,partial)==blank && partial.Warnings.Count>0,
            "Unclassified bends must not trigger a partial flip");

        var arrows=new[]{new CuttingDxf.Curve("LINE",CuttingDxf.Thin,new[]{-5d,-1,5,1})};
        var pos=KompasAssembly.BendOrigin(turned,bends[0].Axis,arrows);
        Check(pos is { Y:10, X:-40, Scale:1 },"Place at lower edge even if the axis starts at the top");
        var f=new CuttingDxf();
        f.Line(0,0,100,0);f.Line(100,0,100,100);f.Line(100,100,0,100);f.Line(0,100,0,0);
        f.Bend(100,50,0,50);
        var line=f.Geometry.Last().Points;
        Check(KompasAssembly.BendOrigin(f,line,arrows) is { X:10, Y:50 },"Horizontal fold from the left");
        f.Circle(10,54,3);
        var clear=KompasAssembly.BendOrigin(f,line,arrows);
        Check(clear.HasValue && Math.Abs(clear.Value.X-10)>4 && clear.Value.Y==50,"Avoid a nearby opening");
        Check(SheetGeometryCache.Flags(ExportOptions.BendAngles|ExportOptions.RightAngles)!=
            SheetGeometryCache.Flags(ExportOptions.BendAngles),"Angle setting affects cached outlines");

        ComponentRow Gasket(string material,double depth)
        {
            var row=new ComponentRow { Kind=ComponentKind.Part, Marking="ТСТ.001", Name="Пластина",
                Material=material, Quantity=2 };
            Check(row.Spec.FlatCandidate && !row.CanDxf,"A material name alone is not a contour");
            row.ConfirmFlatMaterial(depth);
            row.ProfileKey="verified";
            return row;
        }
        var rubber=Gasket("МБС-1",3);
        var paronite=Gasket("Паронит ПОН-Б ГОСТ 481-80",2);
        Check(rubber.CanDxf && !rubber.AvailableOptions.HasFlag(ExportOptions.BendAngles) &&
            ExportFiles.Stem(rubber)=="МБС-1 _ ТСТ.001 _ Пластина _ 2 шт" &&
            ExportFiles.Stem(paronite)=="Паронит ПОН-Б _ ТСТ.001 _ Пластина _ 2 шт",
            "Flat material file name without fabricated steel designation");
        Check(rubber.Spec.Thickness==3 && rubber.Spec.StockKey!=Gasket("МБС-1",5).Spec.StockKey &&
            !new ProductMaterial("Круг 60 ГОСТ 2590-2006").FlatCandidate &&
            !new ProductMaterial("Труба 40х3").FlatCandidate && !new ProductMaterial("").FlatCandidate,
            "Separate thickness groups and exclude other stock");
        Console.WriteLine("PASS: inward side, arc and spline reflection, edge labels, optional 90 degrees and flat materials.");
    }

    private static void CheckBendRules()
    {
        static ExportResult Blank(double x, double? radius)
        {
            var flat=new CuttingDxf();
            flat.Line(0,0,180,0);flat.Line(180,0,180,100);
            flat.Line(180,100,0,100);flat.Line(0,100,0,0);
            flat.Circle(x+4,45,2);
            flat.Bend(x+2,0,x+2,2,arrow:true);
            flat.Bend(x,100,x,0);
            var result=new ExportResult { Preview=flat };
            result.Bends.Add(new KompasAssembly.BendLocation(flat.Geometry.Last().Points,true,90,radius,default,default));
            return result;
        }
        var row=new ComponentRow { Kind=ComponentKind.Part, Sheet=true, Marking="ТСТ.001" };
        foreach (var (gauge,edge,radius) in new[]{ (1d,12,2.5),(1.5,12,2.5),(2,12,2.5),(3,15,3d),
                     (4,25,6d),(5,35,8d),(6,35,8d),(8,60,17d) })
        {
            row.Material="Лист "+ProductMaterial.Mm(gauge)+";Ст3";
            Check(!Blank(edge,radius).CheckBends(row).Any() && !Blank(180-edge,radius+1e-8).CheckBends(row).Any(),
                "Inclusive bend threshold or opposite datum "+gauge);
            Check(!Blank(edge-.05,radius).CheckBends(row).Any() &&
                !Blank(180-edge+.05,radius).CheckBends(row).Any() &&
                !Blank(edge-.01,radius).CheckBends(row).Any(),
                "Edge distances rounding to the required tenth must pass on both sides "+gauge);
            Check(Blank(edge-.050001,radius).CheckBends(row).Single().Contains("до кромки") &&
                Blank(edge-.1,radius).CheckBends(row).Single().Contains("до кромки") &&
                Blank(edge-.01,radius+.01).CheckBends(row).Single().Contains("внутренний радиус"),
                "Never round a deficient tenth up to a whole mm or apply the distance rule to radii "+gauge);
            var bad=Blank(edge-.051,radius+.1);
            var item=new ProductionItem(row);
            item.SetLayout(bad);
            Check(bad.CheckBends(row).Length==2 && item.Issues.Any(s=>s.Contains("минимум "+edge+" мм")) &&
                item.Issues.Any(s=>s.Contains("требуется R"+ProductMaterial.Mm(radius)+" мм")) &&
                Blank(edge+1,radius-.1).CheckBends(row).Length==1,"Bend rule for "+gauge);
        }
        row.Material="Лист 4;Ст3";
        var blade=Blank(24.989675,6);
        var bladeItem=new ProductionItem(row);
        var modelIssues=bladeItem.Issues.ToArray();
        bladeItem.SetLayout(blade);
        Check(ProductMaterial.Dimension(24.989675)=="25,0" && ProductMaterial.Dimension(24.95)=="25,0" &&
            ProductMaterial.Dimension(24.949)=="24,9" && !blade.CheckBends(row).Any() &&
            bladeItem.Issues.SequenceEqual(modelIssues) && new AssemblyPreview.SheetPicture(blade,row).CurrentIssue==null &&
            Blank(24.949,6).CheckBends(row).Single().Contains("24,949 мм, минимум 25 мм"),
            "Rounded bend distance must agree in the preview, part check and production report");
        row.Material="Лист 1,5;Ст3";
        row.ModelThickness=3;
        Check(Blank(13,2.5).CheckBends(row).Length==2,"Use actual model thickness before material text");
        row.ModelThickness=null;
        var missing=Blank(12,null);
        Check(missing.CheckBends(row).Single().Contains("не определён внутренний радиус"),"Missing radius");
        var partial=Blank(15,2.5);
        partial.Bends.Clear();
        partial.Preview!.Bend(0,10,180,10);
        partial.Bends.Add(new KompasAssembly.BendLocation(partial.Preview.Geometry.Last().Points,false,45,3,default,default));
        var issues=partial.CheckBends(row);
        Check(issues.Length==3 && issues[0].StartsWith("Гиб 1") && issues[0].Contains("не определён") &&
            issues[1].StartsWith("Гиб 2") && issues[1].Contains("10 мм") && issues[2].Contains("R3 мм"),
            "Missing face must not shift the radius of the next axis");
        var stepped=new CuttingDxf();
        stepped.Line(0,0,100,0);stepped.Line(100,0,100,20);stepped.Line(100,20,60,20);
        stepped.Line(60,20,60,80);stepped.Line(60,80,0,80);stepped.Line(0,80,0,0);
        stepped.Bend(52,20,52,80);
        var local=new ExportResult { Preview=stepped };
        local.Bends.Add(new KompasAssembly.BendLocation(stepped.Geometry.Last().Points,false,45,2.5,default,default));
        local.Preview=KompasAssembly.PreferInward(stepped,local);
        Check(local.CheckBends(row).Single().Contains("до кромки 8 мм"),"Mirrored local flange datum");
        var diagonal=new CuttingDxf();
        diagonal.Line(0,0,100,0);diagonal.Line(100,0,100,100);diagonal.Line(100,100,0,100);diagonal.Line(0,100,0,0);
        diagonal.Bend(0,85,15,100);
        Check(new ExportResult { Preview=diagonal }.CheckBends(row).First().Contains("10,606602"),
            "Diagonal bend must be measured perpendicularly");
        foreach (string material in new[]{"Лист 7;Ст3","Лист 2;Паронит ПОН-Б","Лист 2;МБС-1","Труба 60х2"})
        {
            row.Material=material;
            Check(Blank(3,1).CheckBends(row).Length==0,"Inapplicable bend rule "+material);
        }
        row.Material="Лист 3;Ст3";
        var plain=new CuttingDxf();
        plain.Circle(0,0,10);
        Check(!new ExportResult { Preview=plain }.CheckBends(row).Any(),"Flat blank must not require bend data");
        Console.WriteLine("PASS: eight bend gauges, edge limits, radii, partial, mirrored and non-metal parts.");
    }

    private static void CheckChannelRules()
    {
        static ExportResult Panel()
        {
            var flat=new CuttingDxf();
            flat.Line(0,0,300,0); flat.Line(300,0,300,200);
            flat.Line(300,200,0,200); flat.Line(0,200,0,0);
            return new ExportResult { Preview=flat };
        }
        static void Fold(ExportResult result,double x1,double y1,double x2,double y2,
            bool inside=true,double angle=90,double radius=3)
        {
            var flat=result.Preview!;
            flat.Bend(x1,y1,x2,y2);
            result.Bends.Add(new KompasAssembly.BendLocation(flat.Geometry.Last().Points,inside,angle,radius,default,default));
        }
        static ExportResult Pair(double pitch,double radius=3,bool first=true,bool second=true,double angle=90)
        {
            var result=Panel();
            Fold(result,100+pitch,0,100+pitch,200,first,angle,radius);
            Fold(result,100,200,100,0,second,90,radius);
            return result;
        }

        var row=new ComponentRow { Kind=ComponentKind.Part, Sheet=true, Marking="ТСТ.002" };
        foreach (var (gauge,limit,radius) in new[]{ (1d,12,2.5),(1.5,12,2.5),(2,12,2.5),(3,15,3d),
                     (4,25,6d),(5,35,8d),(6,35,8d),(8,60,17d) })
        {
            row.Material="Лист "+ProductMaterial.Mm(gauge)+";Ст3";
            Check(!Pair(limit,radius).CheckBends(row).Any() && !Pair(limit+.01,radius).CheckBends(row).Any(),
                "Channel minimum must be inclusive "+gauge);
            Check(!Pair(limit-.05,radius).CheckBends(row).Any() &&
                !Pair(limit-.01,radius).CheckBends(row).Any() &&
                Pair(limit-.050001,radius).CheckBends(row).Single().Contains("между осями") &&
                Pair(limit-.1,radius).CheckBends(row).Single().Contains("между осями"),
                "Same tenth-mm threshold for channel pitch and edge distance "+gauge);
            var bad=Pair(limit-.051,radius,angle:90.00000001);
            var item=new ProductionItem(row);
            item.SetLayout(bad);
            string warning=bad.CheckBends(row).Single();
            Check(warning.StartsWith("Гибы 1 и 2 · П-профиль") && item.Issues.Contains(warning) &&
                warning.Contains("между осями "+ProductMaterial.Mm(limit-.051)+" мм, минимум "+limit+" мм"),
                "Channel pitch in production check "+gauge);
        }
        row.Material="Лист 3;Ст3";
        Check(!Pair(10,second:false).CheckBends(row).Any() && !Pair(10,angle:89.9999).CheckBends(row).Any(),
            "Z profile and angles rounded to 90 for display are not channels");
        var mirrored=Pair(10,first:false,second:false);
        Check(new BendRules.Report(row,mirrored).Messages.Single().Contains("10 мм"),"Outward channel");
        mirrored.Preview=KompasAssembly.PreferInward(mirrored.Preview!,mirrored);
        Check(mirrored.CheckBends(row).Single().Contains("10 мм"),"Mirrored channel");
        var rotated=Panel();
        Fold(rotated,80,40,200,130);
        Fold(rotated,194,138,74,48);
        Check(rotated.CheckBends(row).Single().Contains("между осями 10 мм"),"Perpendicular channel pitch");
        var split=Panel();
        Fold(split,100,0,100,70); Fold(split,100,120,100,200);
        Fold(split,110,70,110,120); Fold(split,100,0,101,200);
        Check(!split.CheckBends(row).Any(),"Disjoint segments, touching endpoints and non-parallel folds");
        var interrupted=Pair(10);
        Fold(interrupted,105,0,105,200,angle:45);
        Check(!new BendRules.Report(row,interrupted).Messages.Any(),"Intervening 45 degree fold");
        interrupted.Bends.RemoveAt(2);
        Check(interrupted.CheckBends(row).Single().StartsWith("Гиб 3 ·"),"Unidentified fold breaks adjacency");
        var chain=Pair(10);
        Fold(chain,105,0,105,200);
        var warnings=chain.CheckBends(row);
        Check(warnings.Length==2 && warnings.All(w=>w.Contains("и 3 ·") && w.Contains("осями 5 мм")),
            "Only consecutive bends in an unordered chain");
        var slotted=Panel();
        Fold(slotted,100,20,100,180); Fold(slotted,110,20,110,180);
        slotted.Preview!.Line(105,10,105,100); slotted.Preview.Line(105,100,105,190);
        Check(!slotted.CheckBends(row).Any(),"No common material across slot");
        var holes=Panel();
        Fold(holes,100,0,100,80); Fold(holes,110,0,110,80);
        Fold(holes,100,120,100,200); Fold(holes,110,120,110,200);
        holes.Preview!.Circle(105,40,3);
        Check(holes.CheckBends(row).Single().Contains("осями 10 мм"),"Split channel with hole reported once");
        foreach (string material in new[]{"Лист 3;Паронит ПОН-Б","Лист 7;Ст3"})
        {
            row.Material=material;
            Check(!Pair(10).CheckBends(row).Any(),"Inapplicable channel rule "+material);
        }
        Console.WriteLine("PASS: U-channel pitches, eight gauges, adjacency, rotations, slots and split folds.");
    }

    private static void CheckBendPreview()
    {
        var row=new ComponentRow { Kind=ComponentKind.Part, Sheet=true, Material="Лист 3;Ст3" };
        var flat=new CuttingDxf();
        flat.Line(0,0,160,0); flat.Line(160,0,160,100);
        flat.Line(160,100,0,100); flat.Line(0,100,0,0);
        var result=new ExportResult { Preview=flat };
        void Fold(int x,bool inward,int radius)
        {
            flat.Bend(x,0,x,100);
            result.Bends.Add(new KompasAssembly.BendLocation(flat.Geometry.Last().Points,inward,90,radius,default,default));
        }
        Fold(10,false,2);
        flat.Bend(12,8,16,12,arrow:true);
        Fold(65,true,3); Fold(75,true,3); Fold(130,false,3);
        var view=new AssemblyPreview.SheetPicture(result,row);
        var area=new Rectangle(0,0,640,400);
        using var image=new Bitmap(area.Width,area.Height);
        using var g=Graphics.FromImage(image);
        void Draw(bool printing=false)
        {
            g.Clear(InterfaceStyle.Subtle);
            view.Draw(g,area,1,Vector2.Zero,1,false,printing);
        }
        bool Red(int x) => Enumerable.Range(100,100).Any(y=>image.GetPixel(x,y).ToArgb()==InterfaceStyle.BendError.ToArgb());
        // The four axes at 95% fit have X coordinates 54, 263, 301, 510.
        Draw();
        Check(Red(54) && Red(263) && Red(301) && !Red(510),"Only affected bends, including both channel axes, are red");
        Check(view.Issues.Select(i=>i.Message).SequenceEqual(result.CheckBends(row)) && view.Issues.Length==3 &&
            view.CurrentIssue!.First==1 && view.CurrentIssue.Description.Contains("10 мм"),"Preview and report agree");
        view.StepIssue(1);
        Check(view.CurrentIssue!.Description.Contains("R2") && view.CurrentIssue.Description.Contains("R3"),"Second issue on the same axis");
        view.Hover(new Point(301,200),area,AssemblyPreview.Instrument.None);
        Check(view.CurrentIssue!.First==2 && view.CurrentIssue.Second==3 &&
            view.CurrentIssue.Description.Contains("10 мм, минимум 15 мм"),"Hover on second channel axis");
        Draw();
        Check(Red(301),"Hover must keep the red stroke");
        view.Hover(new Point(54,200),area,AssemblyPreview.Instrument.Measure);
        Check(view.IssueIndex==2,"Measuring must not change issue selection");
        view=view.Rotate(1);
        Draw();
        Check(view.IssueIndex==2 && view.CurrentIssue!.Affects(3),"Rotated view retains the selected pair");
        view.Hover(new Point(320,34),area,AssemblyPreview.Instrument.None);
        Check(view.CurrentIssue!.First==1 && view.ToolCaption(AssemblyPreview.Instrument.None)!.StartsWith("Гиб 1"),
            "Fold identity after rotation");
        view.StepIssue(-1);
        Check(view.IssueIndex==2,"Issue navigation wraps");
        view=view.Rotate(0);
        Draw(printing:true);
        Check(!Red(54) && !Red(263) && !Red(301),"Keep screen diagnostics off production drawings");
        var partial=new ExportResult { Preview=flat };
        partial.Bends.AddRange(result.Bends.Skip(1));
        view=new AssemblyPreview.SheetPicture(partial,row);
        Draw();
        view.Hover(new Point(54,200),area,AssemblyPreview.Instrument.None);
        Check(view.ToolCaption(AssemblyPreview.Instrument.None)==null && view.Issues[1].Description.StartsWith("Не определён"),
            "Do not borrow a missing face from the next axis");
        view.Hover(new Point(510,200),area,AssemblyPreview.Instrument.None);
        Check(view.ToolCaption(AssemblyPreview.Instrument.None)!.StartsWith("Гиб 4"),"Keep later bend locations after a missing face");
        var excluded=new ComponentRow { Kind=ComponentKind.Part, Sheet=true, Material="Лист 3;МБС-1" };
        var clean=new ExportResult { Preview=flat };
        clean.Bends.AddRange(result.Bends);
        view=new AssemblyPreview.SheetPicture(clean,excluded);
        Draw();
        Check(view.CurrentIssue==null && !Red(54) && !Red(263) && !Red(301),"No stale warning on a different part");
        Console.WriteLine("PASS: red bend preview, hover, rotation, multiple issues, missing faces and print isolation.");
    }

    private static void CheckMeasuredStock()
    {
        var tree=new AssemblyComposition();
        var root=tree.Add(new ComponentRow { Kind=ComponentKind.Product, FileName="Test.a3d" });
        var profile=new SolidProfile();
        profile.Circle((0,0),75);
        profile.Circle((0,0),10);
        ComponentRow AddGasket(int id,double thickness)
        {
            var row=new ComponentRow { Kind=ComponentKind.Body, FileName=root.Item.FileName, BodyId=id,
                Name="Прокладка", BodyName="Прокладка", Material="МБС-1", ProfileKey=profile.Key };
            string source=row.SourceKey;
            row.ConfirmFlatMaterial(thickness);
            Check(source==row.SourceKey,"A measured body must still match its raw model properties");
            return tree.Add(row,root).Item;
        }
        var thin=AddGasket(1,3);
        var thick=AddGasket(2,5);
        Check(thin!=thick && thin.Quantity==1 && thick.Quantity==1,"Different thicknesses were merged");
        var repeated=AddGasket(3,3);
        Check(repeated==thin && thin.Quantity==2 && tree.Rows.Count==3,"Group occurrences within one thickness");
        var items=tree.Rows.Skip(1).Select(row=>{
            var item=new ProductionItem(row);
            item.SetLayout(new ExportResult { Preview=profile.Flat });
            return item;
        }).ToArray();
        var options=new ProductionOptions { Formats=new[]{new SheetFormat("",1000,2000)} };
        var plan=StockPlan.Make(items,tree.Rows,options,default);
        Check(plan.Missed==0 && plan.Groups.Count==2 && plan.Groups.Single(g=>g.Items.Single().Row==thin).Pieces==2 &&
            plan.Groups.Single(g=>g.Items.Single().Row==thick).Pieces==1 && !new SheetEdits(plan).Compatible(0,1),
            "Measured 3 and 5 mm stock must stay separate through nesting and manual transfers");
        Console.WriteLine("PASS: separate measured gauges in assembly quantities and sheet stock.");
    }
}
