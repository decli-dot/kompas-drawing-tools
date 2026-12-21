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
        CheckNativeSheetStock();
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
        blank.Line(0,2,100,2,chamfer:true);
        blank.Arc(100,35,33,270,90,false,chamfer:true);
        Fold(85,false,89.9);
        var turned=KompasAssembly.PreferInward(blank,result);
        var bends=result.Bends;
        Check(turned!=blank && turned.Closed && bends[0].Inward && !bends[1].Inward && bends[2].Inward &&
            bends[0].Axis[0]==-40 && bends[0].Axis==turned.Geometry[6].Points && bends[0].From==Vector3.UnitX &&
            bends[0].To==Vector3.UnitY && bends[0].InnerRadius==3,"Reverse sides and preserve model correspondence");
        Check(bends[0].Label(false)=="" && bends[0].Label(true)=="90" &&
            bends[1].Label(false)=="135" && bends[2].Label(false)=="90,1","Included angles survive mirroring. Filter only displayed 90 degrees");
        var seams=turned.Geometry.Where(c=>c.Chamfer).ToArray();
        Check(seams.Length==2 && seams.All(c=>c.Style==CuttingDxf.Thin) &&
            seams[0].Points.SequenceEqual(new[]{0d,2,-100,2}) &&
            seams[1].Points.SequenceEqual(new[]{-100d,35,33,90,270}), "Reflect thin chamfers with the blank");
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

    private static void CheckNativeSheetStock()
    {
        ComponentRow Bent(string text,double? t,bool folded=true)
        {
            var r=new ComponentRow { Kind=ComponentKind.Part,Sheet=true,Name="Опора",Material=text,
                ModelThickness=t,HasBends=folded };
            r.ConfirmBentSheet();
            return r;
        }
        const string grade="Сталь 10 ГОСТ 1050-2013";
        var plate=Bent(grade,3);
        Check(plate.CanDxf && !plate.FromSolid && plate.Spec.MeasuredSheet && plate.Spec.Grade=="Сталь 10" &&
            plate.Spec.Thickness==3 && plate.Spec.SheetSize==null && BendRules.MetalSheet(plate) &&
            ExportFiles.Stem(plate).StartsWith("Лист 3 _ Сталь 10 _") &&
            plate.Spec.StockKey!=Bent(grade,4).Spec.StockKey && plate.Material==grade &&
            !Bent(grade,3,false).CanDxf && !Bent(grade,null).CanDxf && !Bent(grade,double.NaN).CanDxf &&
            !Bent("Двутавр 10Б1",3).CanDxf && !BendRules.MetalSheet(Bent("ПВХ",3)),
            "Require a native bent sheet with a real gauge, preserve grade and unknown stock format");
        double[] m={1,0,0,0, 0,0,-1,0, 0,1,0,0, -64,3,-1056,1};
        var original=(double[])m.Clone();
        KompasAssembly.MirrorViewY(m);
        var q=new PlateBlank.Plane(0,m).Project(64,3,0);
        Check(q.X==128 && q.Y==-1056 && q.Z==0,"Mirror the view origin as well as the axis");
        KompasAssembly.MirrorViewY(m);
        Check(original.SequenceEqual(m),"Mirroring twice restores a translated frame");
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
            Check(!Blank(edge-.25,radius).CheckBends(row).Any() &&
                !Blank(180-edge+.25,radius).CheckBends(row).Any() &&
                !Blank(edge-.249999,radius).CheckBends(row).Any(),
                "Allow a 0.25 mm shortfall on either edge "+gauge);
            Check(Blank(edge-.250001,radius).CheckBends(row).Single().Contains("до кромки") &&
                Blank(180-edge+.26,radius).CheckBends(row).Single().Contains("до кромки") &&
                Blank(edge-.25,radius+.01).CheckBends(row).Single().Contains("внутренний радиус"),
                "Reject larger shortfalls and keep the radius check independent "+gauge);
            var bad=Blank(edge-.26,radius+.1);
            var item=new ProductionItem(row);
            item.SetLayout(bad);
            Check(bad.CheckBends(row).Length==2 && item.Issues.Any(s=>s.Contains("минимум "+edge+" мм")) &&
                item.Issues.Any(s=>s.Contains("требуется R"+ProductMaterial.Mm(radius)+" мм")) &&
                Blank(edge+1,radius-.1).CheckBends(row).Length==1,"Bend rule for "+gauge);
        }
        row.Material="Лист 4;Ст3";
        var blade=Blank(24.75,6);
        var bladeItem=new ProductionItem(row);
        var modelIssues=bladeItem.Issues.ToArray();
        bladeItem.SetLayout(blade);
        Check(ProductMaterial.Dimension(24.989675)=="25,0" && ProductMaterial.Dimension(24.95)=="25,0" &&
            ProductMaterial.Dimension(24.949)=="24,9" && !blade.CheckBends(row).Any() &&
            bladeItem.Issues.SequenceEqual(modelIssues) && new AssemblyPreview.SheetPicture(blade,row).CurrentIssue==null &&
            !Blank(24.949,6).CheckBends(row).Any() &&
            Blank(24.749999,6).CheckBends(row).Single().Contains("24,749999 мм, минимум 25 мм"),
            "Edge allowance must agree in the preview, part check and production report");
        row.Material="Лист 1,5;Ст3";
        var shortEdge=Blank(11.74,2.5);
        var shortItem=new ProductionItem(row);
        shortItem.SetLayout(shortEdge);
        string warning=shortEdge.CheckBends(row).Single();
        Check(!Blank(11.75,2.5).CheckBends(row).Any() &&
            warning.Contains("до кромки 11,74 мм, минимум 12 мм") && shortItem.Issues.Contains(warning) &&
            shortItem.Issues.Ordered().Single(i=>i.Text==warning).Level==IssueLevel.Error &&
            new AssemblyPreview.SheetPicture(shortEdge,row).CurrentIssue?.Message==warning,
            "At a 12 mm minimum accept 11.75 and flag 11.74 everywhere");
        row.ModelThickness=3;
        Check(Blank(13,2.5).CheckBends(row).Length==2,"Use actual model thickness before material text");
        row.ModelThickness=null;
        // The rolling threshold is independent of the machine's minimum diameter.
        row.Material="Лист 2;Ст3";
        Check(Blank(30,29.999999).CheckBends(row).Single().Contains("требуется R2,5") &&
            Blank(3,30).CheckBends(row).Single().Contains("диаметр вальцовки Ø60 мм, минимум Ø330 мм") &&
            Blank(3,30-1e-9).CheckBends(row).Single().Contains("Ø60 мм"),
            "R30 is inclusive, even at the edge, with only CAD noise at the boundary");
        foreach (var (gauge,minRadius) in new[]{ (1d,47.5),(1.5,165d),(2d,165d),(7d,165d),(10d,165d) })
        {
            row.ModelThickness=gauge;
            Check(!Blank(3,minRadius).CheckBends(row).Any() &&
                Blank(3,minRadius-.005).CheckBends(row).Single().Contains("минимум Ø"+ProductMaterial.Mm(2*minRadius)+" мм"),
                "Rolling uses the shell diameter limit without a bend allowance "+gauge);
        }
        row.ModelThickness=.8;
        Check(!Blank(3,30).CheckBends(row).Any(),"No minimum rolling diameter below 1 mm");
        row.ModelThickness=null;
        row.Material="Лист 2;МБС-1";
        Check(!Blank(3,30).CheckBends(row).Any(),"Non-metal sheet does not use the rolling machine");
        row.Material="Лист 1,5;Ст3";
        var missing=Blank(12,null);
        Check(missing.CheckBends(row).Single().Contains("не определён внутренний радиус") &&
            missing.CheckSheet(row).Single().Level==IssueLevel.Warning,"Missing radius is not a measured violation");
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
            Check(!Pair(limit-.25,radius).CheckBends(row).Any() &&
                !Pair(limit-.249999,radius).CheckBends(row).Any() &&
                Pair(limit-.250001,radius).CheckBends(row).Single().Contains("между осями") &&
                Pair(limit-.26,radius).CheckBends(row).Single().Contains("между осями"),
                "Same inclusive 0.25 mm allowance for channel pitch and edge distance "+gauge);
            var bad=Pair(limit-.26,radius,angle:90.00000001);
            var item=new ProductionItem(row);
            item.SetLayout(bad);
            string warning=bad.CheckBends(row).Single();
            Check(warning.StartsWith("Гибы 1 и 2 · П-профиль") && item.Issues.Contains(warning) &&
                warning.Contains("между осями "+ProductMaterial.Mm(limit-.26)+" мм, минимум "+limit+" мм"),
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
        var boundary=Panel();
        Fold(boundary,80,40,200,130);
        Fold(boundary,191.15,141.8,71.15,51.8);
        Check(!boundary.CheckBends(row).Any(),"Rotated channel at 14.75 mm for a 15 mm minimum");
        var split=Panel();
        Fold(split,100,0,100,70); Fold(split,100,120,100,200);
        Fold(split,110,70,110,120); Fold(split,100,0,101,200);
        Check(!split.CheckBends(row).Any(),"Disjoint segments, touching endpoints and non-parallel folds");
        var rolled=Pair(10,165,angle:120);
        var fullRoll=new ProductionItem(row);
        fullRoll.SetLayout(rolled);
        Check(!rolled.CheckBends(row).Any() && new BlankReportRow(fullRoll).Operation=="Вальцовочный станок",
            "Rolled axes skip the acute angle and channel checks");
        var separated=Pair(10);
        Fold(separated,105,0,105,200,radius:165);
        Check(!separated.CheckBends(row).Any(),"Rolling interrupts a channel without becoming a flange");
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
        // The support frame strap combines R103 rolling with a regular R2.5 bend.
        row.Material="Лист 2;Ст3";
        result=new ExportResult { Preview=flat=new CuttingDxf() };
        flat.Line(0,0,160,0); flat.Line(160,0,160,100);
        flat.Line(160,100,0,100); flat.Line(0,100,0,0);
        Fold(10,true,103);
        flat.Bend(20,0,20,100);
        result.Bends.Add(new KompasAssembly.BendLocation(flat.Geometry.Last().Points,true,48,2.5,default,default));
        var strap=new ProductionItem(row);
        strap.SetLayout(result);
        view=new AssemblyPreview.SheetPicture(result,row);
        Draw();
        var message=result.CheckBends(row).Single();
        Check(message.StartsWith("Гиб 1 ·") && message.Contains("диаметр вальцовки Ø206 мм, минимум Ø330 мм") &&
            strap.Issues.Contains(message) && view.CurrentIssue?.Message==message && Red(54) && !Red(92) &&
            AssemblyPage.SummaryOf(row,message)=="Гиб 1 · вальцовка" && !row.RolledShell &&
            new BlankReportRow(strap).Operation=="Гибка и вальцовка","Only the first axis of the mixed strap is undersize");
        view.Hover(new Point(54,200),area,AssemblyPreview.Instrument.None);
        Check(view.ToolCaption(AssemblyPreview.Instrument.None)!.Contains("Ø206"),"Hover includes the rolling diameter");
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
