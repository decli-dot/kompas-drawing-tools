using System;
using System.IO;
using System.Linq;
using System.Threading;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckUnspecifiedTube()
    {
        SolidProfile End(double x)
        {
            var face=new SolidProfile();
            face.Circle((0,0),13.45);
            face.Circle((x,0),10.45);
            return face;
        }
        double ring=Math.PI*(13.45*13.45-10.45*10.45);
        var tube=StockChecks.MeasureTube(End(0),End(0),ring,ring,5860);
        string issue=StockChecks.MissingTubeStock(tube!.Value,5860);
        Check(issue.Contains("26,9 × 3") && issue.Contains("5860") &&
            StockChecks.MeasureTube(End(0),End(1),ring,ring,5860)==null &&
            StockChecks.MeasureTube(End(1),End(1),ring,ring,5860)==null &&
            StockChecks.MeasureTube(End(0),End(0),ring,ring+2,5860)==null &&
            StockChecks.MeasureTube(End(0),End(0),ring,ring,4)==null,
            "Only two matching annular ends can identify possible tube stock");
        var row=new ComponentRow { Kind=ComponentKind.Body,Name="Тело 91", Material="Сталь 10",
            CreatedByEasySteel=true,Quantity=4,MissingTubeStock=issue };
        var item=new ProductionItem(row);
        var plan=StockPlan.Make(new[]{item},new[]{row},new ProductionOptions(),default);
        Check(!row.CanIges && row.Material=="Сталь 10" && row.Marking=="" && item.Issues.Contains(issue) &&
            plan.Missed==4 && plan.Bars==0,"Do not silently omit tubes or borrow another embodiment's stock");
    }

    private static void CheckInheritedTubes()
    {
        const string pipe=" Труба (бесшовная горячедеформированная) ГОСТ 8732-78";
        const string grade="Сталь 08Х18Н10 ГОСТ 5632-2014";
        const string inherited="Сталь 10 ГОСТ 1050-2013";
        const string section="@13026,9x3";
        TubeStock? Read(string size=section,string steel=grade,string length="5860",bool source=true) =>
            TubeStock.FromProfile(source,pipe,size,steel,length);
        var stock=Read()!;
        Check(stock.Matches(26.9,3) && !stock.Matches(26,3) && !stock.Matches(26.9,2) &&
            stock.Spec.Grade=="08Х18Н10" && stock.Spec.Stock=="Труба 26,9х3" &&
            stock.Material.Contains("ГОСТ 8732-78") && stock.Material.Contains("ГОСТ 5632-2014"),
            "Inherited tube stock must preserve both standards and decode the diameter glyph");
        Check(Read(source:false)==null && Read(steel:"")==null && Read(steel:"ГОСТ 5632-2014")==null &&
            Read("26,9x30")==null && Read("жесть")==null && Read(length:"не задано")==null &&
            TubeStock.FromProfile(true,"Швеллер",section,grade,"5860")==null &&
            Read("Ø26.9×3",length:"5,86 м")!.Matches(26.9,3) &&
            Read("50х50х3")!.Spec.ProfileSection==(50,50),
            "Require inherited material, a tube profile, plausible section and actual grade");

        ComponentRow Body(int index) => new() { Kind=ComponentKind.Body,Name="Тело "+index,
            BodyId=index-1,CreatedByEasySteel=true,Material=inherited,Embodiment=1,MissingTubeStock="Нет проката",
            Amount=new MaterialAmount(17.5,.0022,7856) };
        var other=Body(91);
        stock.Confirm(other,5859);
        Check(other.CuttingTube==null && other.MissingTubeStock!="","Different measured length must prevent substitution");
        other.CreatedByEasySteel=false;
        stock.Confirm(other,5860);
        Check(other.CuttingTube==null,"Generic solids must never acquire steel library stock");
        var batch=new ProductionBatch(new ComponentRow { Kind=ComponentKind.Product });
        int index=91;
        foreach(int mm in new[]{5860,5860,5860,5860,5123,4821,4821,4821})
        {
            var r=Body(index++);
            string sourceKey=r.SourceKey;
            Read(length:mm.ToString())!.Confirm(r,mm);
            var item=new ProductionItem(r);
            batch.Items.Add(item);
            Check(r.Material==inherited && r.SourceKey==sourceKey && !r.CanIges && r.Marking=="" &&
                !r.NoDrawing && r.Amount.DensityKgM3==7856 && r.MissingTubeStock=="" && item.Millimeters==mm &&
                item.Issues.Ordered().Count(i=>i.Level==IssueLevel.Warning && i.Text.Contains(inherited) &&
                    i.Text.Contains("08Х18Н10"))==1 && item.Issues.Contains("Нет обозначения"),
                "The original model, marking, format and IGES eligibility must not change");
        }
        batch.PlanStock(new ProductionOptions(),default);
        var group=batch.Plan!.Groups.Single();
        var reports=new ProductionReports(batch,default);
        Check(batch.Plan.Missed==0 && group.Bars.Count==8 && group.Pieces==8 &&
            group.Bars.SelectMany(b=>b.Cuts).Sum(i=>i.Millimeters)==43026 &&
            reports.Blanks.All(l=>l.Material.Contains("08Х18Н10") && l.MassKg==null &&
                l.Kind==BlankKind.RoundTube && reports.Locations[l].Count==1),
            "Place all eight cuts and never assign the assembly density to stainless stock");
        var duplicate=Body(91);
        Read(steel:"Сталь 12Х18Н10Т")!.Confirm(duplicate,5860);
        Check(duplicate.Key!=batch.Items[0].Row.Key,"Keep body rows separate when profile grade differs");
        var direct=new ComponentRow {Kind=ComponentKind.Body,CreatedByEasySteel=true,TubeLengthMm=94,
            Material="Труба$d26,9x3 ГОСТ 8732-78;08Х18Н10(AISI 304) ГОСТ 8731-74$"};
        batch.Items.Add(new ProductionItem(direct));
        batch.PlanStock(new ProductionOptions(),default);
        Check(batch.Plan.Groups.Count==2 && batch.Plan.Groups.Single(g=>g.Name.Contains("8731-74")).Pieces==1 &&
            direct.CanIges && direct.CuttingTube==null,"Keep the directly assigned tube and its standard separate");
    }

    private static void CheckPipeTails()
    {
        // More than 256 short cuts exercise best fit without the small-order search.
        // An independent scan also checks identity and order when tails are equal.
        foreach (decimal kerf in new[] { 0m, 2.1m })
        {
            var group = new StockGroup("Пробный раскрой", 0, 0);
            var lengths = new[] { 7400, 6000, 3010, 2990, 2500, 2400, 1700, 850, 720, 400, 125, 60 };
            for (int i = 0; i < 96; i++)
                group.Items.Add(new ProductionItem(new ComponentRow
                {
                    Kind = ComponentKind.Part, Marking = "УЧ." + i, Quantity = 3 + i % 4,
                    TubeLengthMm = lengths[i % lengths.Length] + (i % 3 == 2 ? 0.1 : 0)
                }));
            var order = group.Items.SelectMany(item => Enumerable.Repeat(item, item.Row.Quantity))
                .OrderByDescending(item => item.Millimeters).ToArray();
            var free = new decimal[order.Length];
            var index = new int[order.Length];
            int bars = 0;
            for (int i = 0; i < order.Length; i++)
            {
                decimal length = (decimal)order[i].Millimeters!.Value;
                int best = -1;
                for (int j = 0; j < bars; j++)
                    if (free[j] >= length + kerf && (best < 0 || free[j] < free[best])) best = j;
                if (best < 0)
                {
                    best = bars++;
                    free[best] = (length > 6000 ? 12000 : 6000) - length;
                }
                else free[best] -= length + kerf;
                index[i] = best;
            }
            PipeNester.Arrange(group, (double)kerf, default);
            Check(group.Bars.Count == bars && group.Pieces == order.Length &&
                group.Bars.Select((bar, n) => bar.Remaining == free[n] && bar.Remaining >= 0 &&
                    bar.Cuts.SequenceEqual(order.Where((_, i) => index[i] == n))).All(ok => ok),
                "Indexed pipe tails changed a bar, kerf, repeated quantity or tie order");
        }
        var longOnly = new StockGroup("Хлысты", 0, 0);
        longOnly.Items.Add(new ProductionItem(new ComponentRow { Kind = ComponentKind.Part, TubeLengthMm = 7100, Quantity = 2 }));
        try
        {
            PipeNester.Arrange(longOnly, 2, new CancellationToken(true));
            throw new Exception("Long-only pipe plan ignored cancellation");
        }
        catch (OperationCanceledException) { }
        Check(longOnly.Bars.Count == 0, "Cancelled pipe plan published a partial result");
        Console.WriteLine("PASS: pipe tails, equal candidates, long stock, repeat quantities, decimal kerf and cancellation");
    }

    private static void CheckStockPlan(string folder)
    {
        CheckManufacturingSafety(folder);
        CheckPipeTails();
        CheckUnspecifiedTube();
        CheckInheritedTubes();
        CheckLayoutFiles(folder);
        const string standard=" ГОСТ 19903-2015 08Х18Н10(AISI 304) ГОСТ 5582-75";
        const string known="Лист 1,5х1500х3000"+standard;
        const string missing="Лист 1,50"+standard;
        const string tube="Труба 89x3,5 ГОСТ 9941-81;08Х18Н10 ГОСТ 5632-72";
        var options = new ProductionOptions();
        StockPlan Plan(params ProductionItem[] parts) =>
            StockPlan.Make(parts,parts.Select(i=>i.Row),options,default);

        ProductionItem Sheet(string material,double w,double h,int count=1, bool angle=false)
        {
            var item = new ProductionItem(new ComponentRow { Kind=ComponentKind.Part, Marking="ТСТ.001",
                Sheet=true,Unfold=true,Material=material,Quantity=count });
            var flat = new CuttingDxf();
            flat.Line(0,0,w,0);
            if (angle)
            {
                flat.Line(w,0,w,30);
                flat.Line(w,30,30,30);
                flat.Line(30,30,30,h);
                flat.Line(30,h,0,h);
            }
            else
            {
                flat.Line(w,0,w,h);
                flat.Line(w,h,0,h);
            }
            flat.Line(0,h,0,0);
            flat.Bend(10,0,10,h);
            item.SetLayout(new ExportResult { Preview=flat });
            return item;
        }
        ProductionItem Pipe(double mm, string material=tube) => new(new ComponentRow
        {
            Kind=ComponentKind.Part, Marking="ТСТ.002", Material=material, TubeLengthMm=mm,
            Dimensions=ProductMaterial.Dimension(mm)
        });

        var exact=Sheet(known,1490,2990);
        var fullWidthPair=Sheet(known,1243.5,1240,2);
        var alternative=Plan(fullWidthPair);
        Check(alternative.FormatWarnings.Single().Finding.Level==IssueLevel.Recommendation &&
            alternative.FormatWarnings.Single().Note.Contains("1250 × 2500") &&
            alternative.FormatWarnings.Single().Note.Contains("2 шт.") && alternative.Missed==0 &&
            alternative.Sheets==1 && alternative.Groups.Single().Format=="1500 × 3000" &&
            alternative.Groups.Single().Pieces==2 && fullWidthPair.Row.Material==known,
            "A format warning must leave the production order and original board intact");
        Check(!alternative.WithGap(3.1,Array.Empty<SheetEdits>(),default).FormatWarnings.Any() &&
            alternative.FormatWarnings.Any(),"Two parts fit exactly at 3 mm but not at 3.1 mm");
        Check(!Plan(Sheet(known,1300,700,2)).FormatWarnings.Any() &&
            !Plan(Sheet(known,1100,900,2),Sheet(known,1100,900)).FormatWarnings.Any() &&
            !Plan(Sheet(known,100,100),exact).FormatWarnings.Any() &&
            !Plan(Sheet(known,100,100),new ProductionItem(exact.Row)).FormatWarnings.Any(),
            "A partial group, single part, or sufficient area alone is not proof of a fit");
        var thin=Sheet("Лист$d1.0x3000x1500;Ст3$",1240,2490);
        Check(Plan(thin).FormatWarnings.Single().Item==thin && !Plan(Sheet(known,1240,2490.1)).FormatWarnings.Any() &&
            !Plan(Sheet(known,200,2700)).FormatWarnings.Any() && !Plan(Sheet(known,900,4000)).FormatWarnings.Any(),
            "Use the rotated usable rectangle of 1240 × 2490, rejecting overlong or omitted blanks");
        Check(Plan(Sheet(known,300,300),Sheet(known,100,100),
            Sheet(known.Replace("1,5","1"),300,300),Sheet(known.Replace("08Х18Н10","12Х18Н10"),300,300),
            Sheet(known.Replace("1,5","2"),300,300),Sheet(known.Replace("3000","3100"),300,300),Pipe(400))
            .FormatWarnings.Count()==3,"One warning per eligible sheet material and gauge, even on a one-board order");
        Check(!StockPlan.Make(new[]{fullWidthPair},new[]{fullWidthPair.Row,exact.Row},
            new ProductionOptions { Subset=true },default).FormatWarnings.Any(),
            "A partial selection must not certify the entire material");
        var border=Sheet(known,2490,1240);
        Window(border.Layout!.Preview!,100,100,106,106);
        border.SetLayout(border.Layout);
        var offcut=Sheet(known,100,100);
        Check(!Plan(border,offcut).FormatWarnings.Any() &&
            StockPlan.Make(new[]{border,offcut},new[]{border.Row,offcut.Row},
                new ProductionOptions { UseCutouts=true },default).FormatWarnings.Count()==1,
            "Only allow nesting the insert in the opening when cutouts are enabled");
        CheckFormatWarningView(alternative,folder);
        CheckFlatReuse(exact);
        CheckPerformanceCaches(folder);
        var groups = new[] { 4, 1, 3, 2 }.SelectMany(t => new[] {
            Sheet("Лист " + t + "х1500х3000" + standard, 320, 560, 2),
            Sheet("Лист " + t + "х1500х3000" + standard, 3010, 1610)
        }).ToArray();
        var concurrent = Plan(groups);
        Check(concurrent.Groups.Count == 4 && concurrent.Missed == 4 && concurrent.Sheets == 4 &&
            concurrent.Groups.All(g => g.Pieces == 2) &&
            concurrent.Notes.Where(n=>n.Omitted).Select(n=>n.Item.Row.Spec.Thickness)
                .SequenceEqual(new double?[] { 1, 2, 3, 4 }), "Parallel nesting and ordered omitted items");
        for (int iteration = 0; iteration < 3; iteration++)
        {
            var repeated = Plan(groups);
            Check(concurrent.Notes.SequenceEqual(repeated.Notes) &&
                concurrent.Groups.Select(g=>g.Name).SequenceEqual(repeated.Groups.Select(g=>g.Name)) &&
                concurrent.SheetLayouts().SelectMany(s=>s.Board.Parts.Select(p=>(s.Number,p.X,p.Y,p.Shape.Item)))
                    .SequenceEqual(repeated.SheetLayouts().SelectMany(s=>s.Board.Parts.Select(p=>(s.Number,p.X,p.Y,p.Shape.Item)))),
                "Independent groups retain deterministic boards and positions");
        }
        CheckTubeSizes();
        var size=exact.Row.Spec;
        Check(size.SheetSize==(1500,3000) && size.Thickness==1.5 && size.Grade=="08Х18Н10 (AISI 304)" &&
            size.StockKey==new ProductMaterial("Лист$d1.5 x 3000 × 1500 ГОСТ 19903-2015;08Х18Н10 (AISI 304) ГОСТ 5582-75$").StockKey,
            "Sheet dimensions, grade or material normalization");
        // A locally overridden occurrence can expose the same fraction as plain text.
        const string native="Лист$d8 ГОСТ 19903-2015;09Г2С ГОСТ 6713-2021$";
        const string local="Лист 8 ГОСТ 19903-2015/09Г2С ГОСТ 6713-2021";
        var basic=Sheet(native,120,80);
        var variant=Sheet(local,120,80);
        basic.Row.FileName=variant.Row.FileName="panel.m3d";
        variant.Row.Marking="ТСТ.001-01";
        Check(variant.Row.Material==local && variant.Row.Spec.Grade=="09Г2С" && variant.Row.Spec.Thickness==8 &&
            variant.Row.Warning=="" && variant.Row.FullMaterial==basic.Row.FullMaterial &&
            variant.Row.Spec.StockKey==basic.Row.Spec.StockKey && variant.Row.Key!=basic.Row.Key &&
            ExportFiles.Stem(variant.Row).StartsWith("Лист 8 _ 09Г2С _ ТСТ.001-01"),
            "An override uses its own grade while retaining the raw source and occurrence identity");
        var formatted=Sheet("Лист$d8х1000х2000 ГОСТ 19903-2015;09Г2С ГОСТ 6713-2021$",80,60);
        var grouped=Plan(basic,variant,formatted);
        Check(grouped.Missed==0 && grouped.Groups.Single().Pieces==3 && grouped.Sheets==1 &&
            grouped.Notes.Count==2 && grouped.Notes.All(n=>n.Finding.Level==IssueLevel.Recommendation) &&
            Plan(variant).Notes.Single(n=>n.MissingSheetFormat).Finding.Level==IssueLevel.Warning &&
            SheetFormat.Missing(new[]{basic.Row,variant.Row},Array.Empty<SheetFormat>()).Length==1,
            "Both material spellings share a sheet format and stock group");
        var alternateGrade=Sheet(local.Replace("09Г2С","Ст3"),120,80);
        alternateGrade.Row.Embodiment=1;
        alternateGrade.Row.FileName=basic.Row.FileName;
        Check(alternateGrade.Row.Spec.Grade=="Ст3" && Plan(alternateGrade,formatted).Missed==1 &&
            Plan(Sheet(local.Replace("6713","19281"),120,80),formatted).Missed==1 &&
            Plan(Sheet(local.Replace("19903","19904"),120,80),formatted).Missed==1,
            "A different grade or either standard cannot inherit the base stock format");
        var slashTube=new ProductMaterial("Труба 89х3,5 ГОСТ 9941-81 / 08Х18Н10 (AISI 304/304L) ГОСТ 5632-72");
        Check(slashTube.Grade=="08Х18Н10 (AISI 304/304L)" && slashTube.RoundPipe &&
            new ProductMaterial("Круг 20 ГОСТ 2590-2006/45 ГОСТ 1050-2013").Grade=="45" &&
            new ProductMaterial("Лист 6 ГОСТ 19903-2015/").Grade=="" &&
            new ProductMaterial("Лист 6;08Х18Н10 (AISI 304/304L)").Grade=="08Х18Н10 (AISI 304/304L)",
            "Only the stock/grade separator changes, not slashes inside a grade or a missing grade");
        var plan=Plan(exact,Sheet(known,2990,1490.04));
        Check(plan.Sheets==1 && plan.Missed==1 && plan.Groups.Single().Usable=="1490 × 2990",
            "Sheet edge allowance and exact, unrounded dimensions");
        var infer=Sheet(missing,10,10);
        var noFormat=Plan(infer);
        var full=new ProductionOptions { FullWorkbook=true }.ForOrder(false,false);
        Check(full.Pdo && noFormat.ExportNotes(full,true).Count==0 &&
            noFormat.ExportNotes(options.ForOrder(true,false),true).Count==0 && noFormat.Missed==1 &&
            noFormat.ExportNotes(full,false).Single().Omitted,
            "A standalone DXF needs no sheet size. Keep the omission in the stock report and assembly export");
        Check(noFormat.ExportNotes(new ProductionOptions { SheetDxf=true },true).Single().Omitted &&
            noFormat.ExportNotes(new ProductionOptions { Workbook=true, Subset=true },true).Single().Omitted &&
            plan.ExportNotes(full,true).Single(n=>n.Omitted).Item!=infer &&
            Plan(new ProductionItem(infer.Row)).ExportNotes(full,true).Single().Omitted,
            "Keep explicit layout, detailed workbook, oversize and missing geometry warnings");
        Console.WriteLine("PASS: standalone DXF without stock size and required layout warnings.");
        plan=StockPlan.Make(new[]{infer},new[]{infer.Row,exact.Row},options,default);
        var gapPlan=plan.WithGap(4.5,Array.Empty<SheetEdits>(),default);
        Check(gapPlan.Gap==4.5 && gapPlan.Sheets==1 && gapPlan.Missed==0 &&
            gapPlan.Notes.Single().Note.Contains("1500 × 3000") && plan.Gap==3,
            "Recalculate a subset preserving out-of-selection sheet formats");
        Check(plan.Sheets==1 && plan.Missed==0 && plan.Notes.Single().Note.Contains("1500 × 3000"),
            "Unique format from a position outside the selection");
        Check(Plan(infer,exact,Sheet(known.Replace("1500","1250"),20,20)).Missed==1 &&
            Plan(infer,Sheet(known.Replace("19903","19904"),50,50)).Missed==1 &&
            Plan(infer,Sheet(known.Replace("08Х18Н10","12Х18Н10"),50,50)).Missed==1 &&
            Plan(infer,Sheet(known.Replace("1,5","2"),50,50)).Missed==1,
            "Ambiguous or incompatible stock selected");
        var pair=Sheet("Лист 3х60х113;Ст3",50,50,2);
        Check(Plan(pair).Sheets==1,"3 mm between sheets");
        CheckGapPreview(Plan(pair),folder);
        options.SheetGap=3.1;
        Check(Plan(pair).Sheets==2,"Sheet gap setting");
        options.SheetGap=3;
        var diagonal=Plan(Sheet("Лист 3х110х110;Ст3",120,10));
        Check(diagonal.Sheets==1 && diagonal.Groups.Single().Boards.Single().Parts.Single().Shape.Angle%90>1,
            "Diagonal fit");
        var elbows=Plan(Sheet("Лист 3х100х133;Ст3",90,90,2,true));
        Check(elbows.Sheets==1 && SheetNester.Valid(elbows.Groups.Single().Boards.Single(),123,90,3),
            "Interlocking L profiles must fit even when their bounding boxes overlap");

        // The rectangular first pass can already finish on one sheet. The
        // unused triangle is an external gap, even when cutouts are disabled.
        const string openStock="Лист 3х310х510;Ст3";
        ProductionItem Polygon(params (double X,double Y)[] points)
        {
            var flat=new CuttingDxf();
            for (int i=0;i<points.Length;i++)
            {
                var a=points[i]; var b=points[(i+1)%points.Length];
                flat.Line(a.X,a.Y,b.X,b.Y);
            }
            var part=Sheet(openStock,10,10);
            part.SetLayout(new ExportResult { Preview=flat });
            return part;
        }
        var left=Polygon((0,0),(140,80),(140,110),(0,110));
        var right=Polygon((140,0),(0,80),(0,110),(140,110));
        var small=Sheet(openStock,90,22,2);
        var pocket=Plan(Sheet(openStock,300,40),left,right,small);
        var compact=pocket.SheetLayouts().Single().Board;
        Check(compact.Parts.Count==5 && pocket.Nested==0 && compact.Top*compact.Right<=300*153+.001 &&
            SheetNester.Valid(compact,500,300,3),"Compact a one-sheet job under sloped edges without using holes");
        // Both orientations fit. Align the long edge to preserve a wider offcut.
        var sloped=Plan(Polygon((0,0),(80,60),(68,76),(-12,16)));
        var aligned=sloped.SheetLayouts().Single().Board;
        Check(Math.Abs(aligned.Top*aligned.Right-2000)<.001 && aligned.Parts[0].Shape.Angle%90>1,
            "Try edge-aligned rotations even after reaching the sheet-count lower bound");

        const string stock="Лист 3х110х110;Ст3";
        ProductionItem Frame(Action<CuttingDxf> opening)
        {
            var frame=Sheet(stock,100,100);
            var result=frame.Layout!;
            opening(result.Preview!);
            frame.SetLayout(result);
            return frame;
        }
        void Window(CuttingDxf d,double x,double y,double w,double h)
        {
            d.Line(x,y,x+w,y); d.Line(x+w,y+h,x+w,y);
            d.Line(x+w,y+h,x,y+h); d.Line(x,y,x,y+h);
        }
        var parent=Frame(d=>Window(d,10,10,66,36));
        var insert=Sheet(stock,30,60);
        Check(!options.UseCutouts && Plan(parent,insert).Sheets==2,"Nesting must be opt-in");
        options.UseCutouts=true;
        var exactNest=Plan(insert,parent);
        var board=exactNest.SheetLayouts().Single().Board;
        var nested=board.Parts.Single(p=>p.Host!=null);
        Check(board.Hit(nested.X+nested.Shape.W/2,nested.Y+nested.Shape.H/2)==board.Parts.IndexOf(nested) &&
            board.Hit(nested.X-1,nested.Y+5)==-1 && board.Hit(-.1,0)==-1 && board.Hit(5,5)==0,
            "Pick rotated nested part, skip the gap and select the surrounding frame");
        using (var canvas=new SheetCanvas { Width=810,Height=540 })
        {
            canvas.SetBoard(exactNest.Groups.Single(),board);
            var point=System.Drawing.Point.Round(canvas.Project(nested.X+4,nested.Y+6));
            canvas.ZoomBy(2,point);
            Check(canvas.Hit(point)==board.Parts.IndexOf(nested),"Zoom must retain the part under the cursor");
            canvas.SetBoard(diagonal.Groups.Single(),diagonal.SheetLayouts().Single().Board);
            var placed=diagonal.SheetLayouts().Single().Board.Parts.Single();
            Check(canvas.Hit(System.Drawing.Point.Round(canvas.Project(placed.X+placed.Shape.W/2,
                placed.Y+placed.Shape.H/2)))==0,"Pick a diagonally rotated part on the next board");
        }
        Check(exactNest.Sheets==1 && exactNest.Nested==1 &&
            !SheetNester.Valid(exactNest.Groups.Single().Boards.Single(),100,100,3) &&
            SheetNester.Valid(exactNest.Groups.Single().Boards.Single(),100,100,3,true) &&
            !SheetNester.Valid(exactNest.Groups.Single().Boards.Single(),100,100,3.1,true),
            "Rotated exact fit, gap and final validation");
        options.SheetGap=3.1;
        Check(Plan(parent,insert).Sheets==2,"Excessive gap must not fit");
        options.SheetGap=3;
        Check(Plan(parent,Sheet(stock,30,57,2)).Nested==1,"Overlapping children");
        Check(Plan(parent,Sheet(stock,30,28.5,2)).Nested==2,"Share one opening with the exact gap");
        var twoWindows=Frame(d=>{Window(d,10,10,36,36); Window(d,50,50,36,36);});
        Check(Plan(twoWindows,Sheet(stock,30,30,3)).Nested==2,"Two openings and an extra blank");
        var round=Frame(d=>d.Circle(50,50,30));
        var disk=Sheet(stock,54,54);
        var circle=new CuttingDxf();
        circle.Circle(10,-20,27);
        disk.SetLayout(new ExportResult { Preview=circle });
        Check(Plan(round,disk).Nested==1 && Plan(round,Sheet(stock,45,45)).Nested==0,
            "Circular opening must use the true radius rather than its bounding box");
        var notched=Frame(d=>{
            d.Line(10,10,90,10); d.Line(90,10,90,90); d.Line(90,90,55,90); d.Line(55,90,55,45);
            d.Line(55,45,45,45); d.Line(45,45,45,90); d.Line(45,90,10,90); d.Line(10,90,10,10);
        });
        Check(Plan(notched,Sheet(stock,70,70)).Nested==0,"A concave obstruction crosses the blank");
        options.SheetGap=0;
        Check(Plan(notched,Sheet(stock,80,80)).Nested==0 && Plan(parent,Sheet(stock,66,36)).Nested==1,
            "Zero gap permits contact without crossing a cutout vertex");
        options.SheetGap=3;
        var island=Frame(d=>{Window(d,10,10,80,80);d.Circle(50,50,10);});
        Check(Plan(island).Missed==1,"Unverified island must not enter the cutting plan");
        var islandReview=new CutReview(island.Layout!.Preview!);
        islandReview.Mark(islandReview.Rings,false);
        island.Row.CutChoice=islandReview.Confirm();
        island.SetLayout(new ExportResult {Preview=island.Row.CutChoice.Apply(island.Layout.Preview!)});
        var islandBoard=Plan(island).SheetLayouts().Single().Board;
        Check(islandBoard.Hit(50,50)==0 && islandBoard.Hit(58,58)==-1 && islandBoard.Hit(8,58)==0,
            "Hit test must respect circular material islands, cutouts and outer material");
        Check(Plan(island,Sheet(stock,70,70)).Nested==0,"Material island inside an opening");
        Check(Plan(Frame(d=>Window(d,5,5,90,90)),Sheet(stock,99,10)).Nested==1,
            "Diagonal placement inside a cutout");
        Check(Plan(parent,Sheet(stock.Replace("Ст3","Ст5"),20,20)).Nested==0,
            "An opening cannot mix grades");
        var bevelled=Sheet(stock,30,60);
        bevelled.Layout!.Preview!.Line(0,2,30,2,chamfer:true);
        CheckSheetDxf(folder,parent,bevelled,options);

        var tight=new SheetEdits(exactNest);
        Check(!tight.Move(0,1,.1,0,0,out _) && !tight.Move(0,0,0,0,30,out string margin) &&
            margin.Contains("края") && !tight.CanUndo && tight.Current(0)==board,
            "Reject moves across a cutout gap and rotation into the sheet margin without recording them");
        var roomy=Sheet("Лист 3х300х400;Ст3",100,100);
        var drawing=roomy.Layout!;
        Window(drawing.Preview!,10,10,80,80);
        roomy.SetLayout(drawing);
        var tiles=Sheet(roomy.Row.Material,30,30,2);
        var work=Plan(roomy,tiles);
        var edits=work.Edits=new SheetEdits(work);
        var original=edits.Current(0);
        Check(work.Nested==2 && edits.Matches(new[]{tiles,roomy},options) &&
            !edits.Matches(new[]{roomy},options) &&
            !edits.Matches(new[]{tiles,roomy},new ProductionOptions { UseCutouts=true,SheetGap=4 }),
            "Edits belong only to the same selection and clearance");
        Check(edits.Move(0,0,120,95,0,out _) && edits.Move(0,0,0,0,37.5,out _),"Rotate a frame and its contents");
        var rotated=edits.Current(0);
        Check(rotated.Parts.Skip(1).All(p=>p.Host==rotated.Parts[0]) &&
            SheetNester.Valid(rotated,390,290,3,true) && !SheetNester.Valid(rotated,390,290,3.1,true),
            "Rotated parallel edges keep exactly the configured gap");
        var child=rotated.Parts[1];
        Check(!edits.Move(0,1,rotated.Parts[2].X-child.X,rotated.Parts[2].Y-child.Y,0,out _) &&
            edits.Move(0,1,10-child.X,10-child.Y,0,out _) && work.Nested==1,"Move a single insert out of a frame");
        edits.Step(false);
        Check(edits.Current(0)==rotated && edits.CanRedo && work.Nested==2,"Undo detachment");
        edits.Step(true);
        Check(work.Nested==1 && !edits.CanRedo,"Redo detachment");
        var replay=Plan(roomy,tiles);
        edits.ApplyTo(replay,default);
        Check(replay.Edits?.Changed==true && replay.Nested==1 &&
            replay.SheetLayouts().Single().Board.Parts.Select(p=>(p.X,p.Y,p.Shape.Angle)).SequenceEqual(
                edits.Current(0).Parts.Select(p=>(p.X,p.Y,p.Shape.Angle))),"Replay the corrected layout on export");
        bool stale=false;
        try { edits.ApplyTo(Plan(roomy),default); }
        catch (UserInputException) { stale=true; }
        Check(stale,"Do not transfer edits to a different automatic layout");
        edits.Reset(0);
        Check(!edits.Changed && work.Nested==2 && edits.Current(0)==original,"Restore automatic nesting");
        edits.Step(false);
        Check(edits.Changed && work.Nested==1 && edits.Move(0,1,1,0,0,out _) && !edits.CanRedo,
            "Undo reset and branch history");
        options.UseCutouts=false;
        var outside=new SheetEdits(Plan(roomy,tiles));
        var other=outside.Current(0).Parts[1];
        var host=outside.Current(0).Parts[0];
        Check(!outside.Move(0,1,host.X+25-other.X,host.Y+25-other.Y,0,out _),
            "Manual placement in openings respects the nesting setting");
        outside.AllowCutouts=true;
        Check(outside.Move(0,1,host.X+25-other.X,host.Y+25-other.Y,0,out _) &&
            outside.Current(0).Parts[1].Host==outside.Current(0).Parts[0],"Independent manual nesting");
        outside.AllowCutouts=false;
        Check(outside.Move(0,1,1,0,0,out _),"Switching off new inserts retains existing nesting");
        var manualReplay=Plan(roomy,tiles);
        outside.ApplyTo(manualReplay,default);
        Check(!manualReplay.UseCutouts && manualReplay.HasCutouts && manualReplay.Nested==1 &&
            manualReplay.Edits?.AllowCutouts==false,"Replay manual nesting when automatic nesting is disabled");

        // Two formats of the same stock, plus incompatible grade and thickness.
        var bundle=Sheet(stock,30,30,2);
        var differentGrade=Sheet(stock.Replace("Ст3","Ст5"),15,15);
        var differentThickness=Sheet(stock.Replace("3х","4х"),15,15);
        StockPlan Several()=>Plan(bundle,roomy,differentGrade,differentThickness);
        var several=Several();
        var shift=several.Edits=new SheetEdits(several);
        int Page(ProductionItem item)=>Enumerable.Range(0,shift.Count).Single(i=>shift.Group(i).Items.Contains(item));
        int from=Page(bundle),to=Page(roomy);
        var two=new[]{0,1};
        Check(shift.Count==4 && shift.Compatible(from,to) && !shift.Compatible(from,Page(differentGrade)) &&
            !shift.Move(from,Page(differentThickness),two,130,130,0,out _) &&
            !shift.Move(from,to,two,130,130,45,out _) && !shift.Move(from,to,two,0,0,0,out _) &&
            !shift.Move(from,to,two,380,90,0,out _) && !shift.CanUndo,"Reject invalid transfers atomically");
        Check(shift.Move(from,to,new[]{1},130,90,0,out _) && shift.Group(to).Pieces==2 &&
            shift.Group(from).Pieces==1 && shift.Group(to).Positions.Single(v=>v.Item==bundle).Quantity==1,
            "Count split quantities by the actual stock format");
        shift.Step(false);
        Check(shift.Move(from,to,two,130,90,0,out _) && several.Sheets==3 && several.Groups.Count==3 &&
            shift.Current(shift.Selection.Sheet).Parts.Count==3 && shift.Selection.Parts.SequenceEqual(new[]{1,2}) &&
            several.SheetLayouts().Select(l=>l.Number).SequenceEqual(new[]{1,2,3}) && !shift.CanRedo,
            "Drop empty sheet, renumber and select the moved blanks");
        var reapplied=Several();
        shift.ApplyTo(reapplied,default);
        Check(reapplied.Sheets==3 && reapplied.Groups.Sum(g=>g.Pieces)==5 &&
            reapplied.SheetLayouts().Sum(l=>l.Board.Parts.Count)==5,"Export after removal preserves quantity");
        Check(shift.Step(false).Sheet==from && several.Sheets==4 && shift.Current(from).Parts.Count==2,
            "Undo reinstates source sheet and selection");
        shift.Step(true);
        shift.Reset(shift.Selection.Sheet);
        Check(several.Sheets==4 && !shift.Changed && shift.Current(to).Parts.Count==1,
            "Restore automatic layout after sheet removal");
        shift.Step(false);
        Check(several.Sheets==3 && shift.Changed,"Undo reset with fewer sheets");
        var asymmetric=new SheetEdits(Plan(left,Sheet(stock,30,30)));
        int first=asymmetric.Current(0).Parts[0].Shape.Item==left ? 0 : 1;
        var start=asymmetric.Current(first);
        var second=asymmetric.Current(1-first);
        Check(asymmetric.Move(first,0,120,90,0,out _),"Make room to rotate an asymmetric blank");
        var center=asymmetric.Current(first).Parts[0];
        Check(asymmetric.Move(first,0,0,0,22.5,out _) && asymmetric.Move(first,0,0,0,-22.5,out _) &&
            Math.Abs(asymmetric.Current(first).Parts[0].X-center.X)<1e-7 &&
            Math.Abs(asymmetric.Current(first).Parts[0].Y-center.Y)<1e-7,"Inverse rotations must not drift");
        Check(asymmetric.Move(1-first,0,20,20,0,out _),"Edit second sheet");
        asymmetric.Reset(first);
        Check(asymmetric.Current(first)==start && asymmetric.Current(1-first)==second,"Reset all sheets");
        asymmetric.Step(false);
        Check(asymmetric.Current(first)!=start && asymmetric.Current(1-first)!=second &&
            asymmetric.Step(false).Sheet==1-first && asymmetric.Current(1-first)==second,"Undo across sheets");

        Check(Plan(Pipe(3000),Pipe(2998)).Bars==1 && Plan(Pipe(3000),Pipe(2999)).Bars==2,
            "Kerf is charged between cuts only");
        plan=Plan(Pipe(6001),Pipe(5997),Pipe(6000),Pipe(12000.01));
        var bars=plan.Groups.Single().Bars;
        Check(plan.Missed==1 && bars.Count==2 && bars.First().Length==12000 && bars.Last().Length==6000 &&
            bars.All(b=>b.Remaining==0) && Plan(Pipe(6000.04)).Groups.Single().Bars.Single().Length==12000,
            "Long bar tail, nominal stock boundaries, oversize cut");
        Check(Plan(Pipe(100),Pipe(100,"Труба 50х50х3 ГОСТ 8639-82;Ст3"),
            Pipe(100,tube.Replace("9941","9940"))).Bars==3,"Distinct profiles/standards");
        options.Kerf=0;
        var hard=Plan(Pipe(3600),Pipe(3000),Pipe(1800),Pipe(1200),Pipe(1200),Pipe(1200));
        Check(hard.Bars==2 && hard.Groups.Single().Minimum,"Improve on greedy pipe cutting");
        var supplies=new[]{"Стандартные изделия","Прочие изделия","Материалы"}
            .Select(section=>new ProductionItem(new ComponentRow { Kind=ComponentKind.Part, SectionName=section,
                Material=known,Quantity=3 })).ToArray();
        Check(Plan(supplies).Supplies.Count==3 && Plan(supplies).Missed==0,"Purchased components counted as blanks");
        bool stopped=false;
        try { StockPlan.Make(new[]{exact},new[]{exact.Row},options,new CancellationToken(true)); }
        catch(OperationCanceledException) { stopped=true; }
        Check(stopped,"Stock calculation must respect cancellation");
    }

    private static void CheckSheetDxf(string folder,ProductionItem frame,ProductionItem insert,ProductionOptions options)
    {
        var arc=new CuttingDxf.Curve("ARC",CuttingDxf.Cut,new[]{12d,-9,5,320,15});
        var moved=arc.Transform(90,5,4);
        Check(Math.Abs(moved.Points[0]-14)<1e-9 && Math.Abs(moved.Points[1]-16)<1e-9 &&
            moved.Points.Skip(2).SequenceEqual(new[]{5d,50,105}) && arc.Points[3]==320,
            "Rotation must move centres and angles without scaling or editing the input");
        var spline=new CuttingDxf.Curve("SPLINE",CuttingDxf.Thin,new[]{2d,3,4,5,6,7},
            new[]{1d,.8,1},new[]{0d,0,0,1,1,1},CuttingDxf.Detail.Marking);
        var text=spline.Transform(45,3,10);
        Check(text.Marking && text.Weights.SequenceEqual(spline.Weights) && text.Knots.SequenceEqual(spline.Knots) &&
            Math.Abs(text.Points[4]-(3-Math.Sqrt(.5)))<1e-9 && Math.Abs(text.Points[5]-(10+13*Math.Sqrt(.5)))<1e-9,
            "Spline control points, weights, knots and marking layer");

        var run=options.ForOrder(false,false);
        var batch=new ProductionBatch(frame.Row);
        batch.Items.AddRange(new[]{frame,insert});
        // The parent is already unique and can itself be a long sandbox path.
        var outDir=Path.Combine(folder,"dx");
        try
        {
            batch.WriteDocuments(outDir,run,default,summary:true);
            Check(!Directory.Exists(outDir) && !run.SheetDxf,"Layout files must be optional");
            run.SheetDxf=true;
            batch.WriteDocuments(outDir,run,default);
            Check(batch.Plan!.Nested==1 && batch.Output.Files.Count==1 && !batch.Output.Errors.Any(),
                "Export a single sheet without an Excel workbook. "+string.Join(", ",batch.Output.Errors));
            var path=batch.Output.Files.Single();
            var lines=File.ReadAllLines(path);
            Check(lines.Count(l=>l=="LINE")==15 && lines.Count(l=>l=="BEND")==3 &&
                lines.Count(l=>l=="CHAMFER")==2 && !lines.Contains("BEND_ANGLES") &&
                lines[Array.IndexOf(lines,"$INSUNITS")+2]=="4" &&
                lines[Array.IndexOf(lines,"$LIMMAX")+2]=="110" && lines.Last()=="EOF",
                "DXF sheet scale, folded axes and no extra stock outline");
            batch.WriteDocuments(outDir,run,default);
            Check(batch.Output.Files.Count==2 && Path.GetDirectoryName(batch.Output.Files.Last())!=Path.GetDirectoryName(path) &&
                lines.SequenceEqual(File.ReadAllLines(batch.Output.Files.Last())), "Repeat export changed the layout");
        }
        finally
        {
            foreach (string file in batch.Output.Files) File.Delete(file);
            if (Directory.Exists(outDir))
            {
                foreach (string dir in Directory.GetDirectories(outDir)) Directory.Delete(dir);
                Directory.Delete(outDir);
            }
        }
    }
}
