using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KompasDrawingTools;
using Face = KompasDrawingTools.BeamStock.Face;
using Vector = KompasDrawingTools.BeamStock.Vector;

internal static partial class Program
{
    private static void CheckManufacturingSafety(string folder)
    {
        CheckScratchModels(folder);
        CheckCutReview(folder);
        CheckMeasuredBeam();
        CheckBlankConsistency();
        CheckStockResolution(folder);
        CheckPrismComparison();
        Console.WriteLine("PASS: cut layers, bore decisions, beam stock, source conflicts and comparison of flat bodies.");
    }

    private static void CheckScratchModels(string folder)
    {
        var project=Directory.CreateDirectory(Path.Combine(folder,"scratch")).FullName;
        var models=Directory.CreateDirectory(Path.Combine(project,"models")).FullName;
        string source=Path.Combine(project,"source.a3d"),child=Path.Combine(models,"child.m3d");
        string external=Path.Combine(folder,"outside.m3d"),other=Path.Combine(project,"note.txt");
        foreach (var path in new[]{source,child,external,other}) File.WriteAllText(path,"test");
        using var copy=new KompasAssembly.AssemblyScratch();
        string root=copy.Copy(source,new[]{child,other,external,source,child});
        string dir=Path.GetDirectoryName(root)!;
        string nested=Path.Combine(dir,"models","child.m3d");
        Check(File.Exists(root) && File.Exists(nested) && root!=source &&
            Directory.GetFiles(dir,"*",SearchOption.AllDirectories).Length==2,
            "Preserve relative insertions in a temporary assembly, never unrelated files");
        using (var handle=File.Open(nested,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            copy.Dispose();
            Check(!File.Exists(root) && File.Exists(nested),"A locked insertion must not strand the other copies");
        }
        KompasAssembly.AssemblyScratch.RetryCleanup();
        Check(!Directory.Exists(dir) && new[]{source,child,external,other}.All(p=>File.ReadAllText(p)=="test"),
            "Remove our own copies after the last handle closes and preserve all input");
        File.Delete(child);
        File.Delete(source);
        File.Delete(other);
        File.Delete(external);
        Directory.Delete(models);
        Directory.Delete(project);
    }

    private const string SamplePlate="Лист$d4 ГОСТ 19903-2015;Ст3$";

    private static void TestOutline(CuttingDxf flat,double x,double y,double w,double h)
    {
        flat.Line(x,y,x+w,y);
        flat.Line(x+w,y,x+w,y+h);
        flat.Line(x+w,y+h,x,y+h);
        flat.Line(x,y+h,x,y);
    }

    private static StockPlan TestPlacement(params ProductionItem[] items) =>
        StockPlan.Make(items,items.Select(i=>i.Row),new ProductionOptions
            { Formats=new[]{new SheetFormat("",700,1200)} },default);

    private static void CheckCutReview(string folder)
    {
        CuttingDxf Raw(double diameter=20)
        {
            var flat=new CuttingDxf();
            TestOutline(flat,0,0,160,80);
            flat.Circle(25,30,diameter/2);
            flat.Circle(25,30,7);
            flat.Circle(50,30,4);
            TestOutline(flat,90,20,34,43);
            TestOutline(flat,95,25,24,33);
            return flat;
        }
        var row=new ComponentRow { Kind=ComponentKind.Part,Marking="ТСТ.901",Sheet=true,
            ModelThickness=4,Material=SamplePlate,Quantity=2 };
        var raw=Raw();
        var native=new ExportResult { Preview=raw };
        var item=new ProductionItem(row);
        item.SetLayout(native);
        string path=Path.Combine(folder,"cut-decision.dxf");
        Reject(()=>raw.Save(path));
        Check(!File.Exists(path) && TestPlacement(item).Missed==2 && raw.CutIssue.Contains("Контуры реза"),
            "Neither file nor nesting may silently cut nested projections");
        var review=new CutReview(raw);
        Reject(()=>review.Confirm());
        Check(review.Bores.Length==1 && !review.Resolved,"Only an unambiguous pair can offer two diameters");
        review.Diameter(true);
        Reject(()=>review.Confirm());
        var inner=review.Rings.Single(r=>r.Depth==2 && r.Circle==null);
        review.Mark(new[]{inner},true);
        var choice=review.Confirm();
        var result=choice.Apply(Raw());
        bool Circle(CuttingDxf flat,double radius) =>
            flat.Geometry.Any(c=>c.Kind=="CIRCLE" && c.Points[2]==radius && c.Layer=="0");
        Check(review.Resolved && review.Engraved==2 && review.Excluded==1 && result.CutIssue=="" &&
            result.Geometry.Count(c=>c.Layer==CuttingDxf.EngravingLayer)==8 &&
            Circle(result,4) && Circle(result,7) && !Circle(result,10) && Circle(raw,10),
            "Transfer both boundaries of the glyph, keeping mounting holes and the unmodified source");
        Reject(()=>choice.Apply(Raw(20.2)));
        var cache=new SheetGeometryCache();
        cache.Put(row,ExportOptions.None,false,native);
        Check(cache.Find(row,ExportOptions.None,false)!=null,"Source is cached before review");
        row.CutChoice=choice;
        Check(cache.Find(row,ExportOptions.None,false)==null,"Raw projection must expire after review");
        var applied=new ExportResult { Preview=result };
        cache.Put(row,ExportOptions.None,false,applied);
        Check(cache.Find(row,ExportOptions.None,false)==applied,"Reuse choices on their own projection");
        item.SetLayout(applied);
        var plan=TestPlacement(item);
        Check(plan.Missed==0 && plan.Sheets==1,"Confirmed projection must be placeable");
        result.Save(path);
        var sheet=plan.Groups.Single();
        string sheetFile=Path.Combine(folder,"cut-decision-sheet.dxf");
        CuttingDxf.SaveSheet(sheetFile,sheet,sheet.Boards.Single(),default);
        Check(new[]{path,sheetFile}.All(p=>File.ReadAllText(p).Contains(CuttingDxf.EngravingLayer)),
            "Part and board must retain dedicated engraving");
        var tree=new AssemblyComposition();
        var root=tree.Add(new ComponentRow { Kind=ComponentKind.Product,Name="Пробная сборка" });
        tree.Add(row,root);
        AssemblyVersion Capture() => AssemblyVersion.Capture(tree,_=>"unchanged",new Dictionary<ComponentRow,ExportOptions>());
        var before=Capture();
        var history=new SheetEdits(plan);
        Check(history.Includes(row) && !history.Includes(row.ForBranch(2)),
            "Only histories containing the reviewed position are affected");
        var settings=new ProductionOptions { Formats=plan.Formats };
        Check(history.Matches(new[]{item},settings) && choice.Description.Contains("Ø14") &&
            new BlankReportRow(item).Information().Contains("Ø14"),"Retain the approved cutting diameter in the report");
        var save=new ExportResult();
        string historyFolder=Path.Combine(folder,"cut-history");
        before.Save(historyFolder,save);
        var previous=AssemblyVersion.Open(save.Files.Single());
        File.Delete(save.Files.Single());
        Directory.Delete(AssemblyVersion.DirectoryName(historyFolder));
        Directory.Delete(historyFolder);
        Check(Capture().Compare(previous).Count==0,"Preserve the decision fingerprint after saving a version");
        row.CutChoice=null;
        Reject(()=>CuttingDxf.SaveSheet(Path.Combine(folder,"old-sheet.dxf"),sheet,sheet.Boards.Single(),default));
        Check(TestPlacement(item).Missed==2 && !history.Matches(new[]{item},settings) &&
            Capture().Compare(previous).Single().Details.Contains("контуров реза"),
            "Never reuse an old layout, version or sheet DXF after a change of processing");
        Check(cache.Find(row,ExportOptions.None,false)==null,"Reset must expire the processed flat");
        review.Diameter(false);
        row.CutChoice=review.Confirm();
        Check(row.CutChoice.Key!=choice.Key && row.CutChoice.Description.Contains("Ø20") &&
            Capture().Compare(previous).Single().Type==AssemblyVersion.Kind.Properties,
            "Switching rims is a manufacturing change even when the model stays identical");
        row.CutChoice=null;
        Check(Circle(review.Process(),10) && !Circle(review.Process(),7),"The larger rim is an independent choice");
        review.Mark(new[]{inner},false);
        var keep=review.Confirm().Apply(raw);
        Check(keep.CutIssue=="" && review.Confirmed==1 && keep.Geometry.All(c=>c.Layer=="0"),
            "Explicit confirmation of internal cut must survive another projection");
        review.Clear();
        Reject(()=>review.Process());
        var ordinary=new CuttingDxf();
        ordinary.Circle(0,0,15);
        ordinary.Circle(0,0,6);
        Check(ordinary.CutIssue=="" && new CutReview(ordinary).Bores.Length==0,
            "A ring with one bore has no islands");
    }

    private static void CheckMeasuredBeam()
    {
        // Synthetic I-section with two parallel mitres. Every longitudinal
        // edge is shorter than the required axial span of the blank.
        const double length=937,area=2*80*8+2*52*6;
        List<Face> Faces(double slope,double endArea=area)
        {
            var normal=new Vector(-slope,0,1);
            var start=new Face(normal.Unit(),endArea*normal.Size);
            var end=new Face(normal.Unit(),area*normal.Size);
            var sides=new Face(new Vector(1,0,0),0);
            Vector Point(double x,double y,double z)=>new(x,y,z+slope*x);
            foreach (var (x,y) in new[]{(40,60),(40,52),(3,52)})
            foreach (int sx in new[]{1,-1})
            foreach (int sy in new[]{1,-1})
                sides.Edges.Add((Point(x*sx,y*sy,0),Point(x*sx,y*sy,length)));
            start.Edges.Add((Point(-40,60,0),Point(40,60,0)));
            end.Edges.Add((Point(-40,60,length),Point(40,60,length)));
            return new List<Face>{sides,start,end};
        }
        double volume=length*area*1e-9;
        var straight=BeamStock.Measure(Faces(0),volume)!;
        var angled=BeamStock.Measure(Faces(.25),volume)!;
        Check(straight.Length==length && !straight.Oblique && angled.Oblique && angled.Length==length+20 &&
            angled.Key==straight.Key && angled.Area==area && angled.Height==120 && angled.Web==6 &&
            angled.Width==80 && angled.Flange==8,"Use the axial projection, retaining the actual section");
        var broken=Faces(0);
        broken[0].Edges.RemoveAt(0);
        Check(BeamStock.Measure(broken,volume)==null && BeamStock.Measure(Faces(0,area-5),volume)==null &&
            BeamStock.Measure(Faces(0),volume*1.1)==null && BeamStock.Measure(Faces(0),null)==null,
            "Neither incomplete edges, asymmetric ends nor a bad model volume justify a beam");
        var row=new ComponentRow { Kind=ComponentKind.Body,Name="Двутавр пробный",Quantity=3,
            Material="Сталь 20",Amount=new MaterialAmount(volume*7800,volume,7800) };
        Check(row.BeamCandidate,"An explicit stock name and steel can request a measurement");
        row.SetBeam(null);
        Check(TestPlacement(new ProductionItem(row)).Missed==3,"An unverified beam cannot drop out of the count");
        row.SetBeam(angled);
        var part=new ProductionItem(row);
        var plan=TestPlacement(part);
        var line=new BlankReportRow(part);
        Check(row.BeamIssue=="" && !row.CanIges && !row.CanDxf && plan.Missed==0 && plan.Bars==1 &&
            plan.HasBeams && plan.Groups.Single().Bars.Single().Cuts.Count==3 && line.Kind==BlankKind.Beam &&
            line.Linear && line.Metal && line.LengthMm==angled.Length && line.MassKg is double kg &&
            Math.Abs(kg-area*angled.Length*7800e-9)<1e-7 && line.Information(plan).Contains("Косой"),
            "Measure each beam once, report gross mass and place all occurrences on bars");
        var second=new ComponentRow { Kind=ComponentKind.Body,Material="Двутавр$dТСТ;Ст45$",Quantity=1 };
        second.SetBeam(straight);
        Check(second.Spec.Grade=="Ст45" && TestPlacement(part,new ProductionItem(second)).Groups.Count==2,
            "The same dimensions cannot merge grades");
    }

    private static void CheckBlankConsistency()
    {
        ComponentRow Sheet(double density=7820) => new() { Kind=ComponentKind.Part, Marking="ТСТ.911",
            Material=SamplePlate, Name="Пластина пробная", Sheet=true, ModelThickness=4, Quantity=2,
            Amount=new MaterialAmount(.4,.4/density,density) };
        var sheet=Sheet();
        StockChecks.SheetGauges(sheet,new[]{4,4.00000001,0,double.NaN});
        Check(sheet.ModelThickness==4 && sheet.CanDxf,"Multiple operations at the same gauge");
        StockChecks.SheetGauges(sheet,new[]{6.0,4,6,9});
        var mixed=new ProductionItem(sheet);
        Check(!sheet.CanDxf && sheet.ModelThickness==null && sheet.GaugeIssue.Contains("4, 6, 9") &&
            TestPlacement(mixed).Missed==2,"Never silently pick the first gauge");
        StockChecks.SheetGauges(sheet,new[]{6.0});
        Check(sheet.GaugeIssue=="" && sheet.ThicknessIssue.Contains("Материал") && !sheet.BaseDxf &&
            TestPlacement(new ProductionItem(sheet)).Missed==2,"A single active thickness must also match the stock");
        StockChecks.SheetGauges(sheet,new[]{4.0});
        var flat=new CuttingDxf();
        TestOutline(flat,0,0,68,53);
        var noise=Sheet(7820.000001);
        StockChecks.CompareDensities(new[]{sheet,noise});
        Check(sheet.DensityIssue=="","Density comparison must allow COM round-off");
        var other=Sheet(2760);
        StockChecks.CompareDensities(new[]{sheet,noise,other});
        var positioned=new ProductionItem(sheet);
        positioned.SetLayout(new ExportResult { Preview=flat });
        var row=new BlankReportRow(positioned);
        Check(sheet.DensityIssue!="" && other.DensityIssue!="" && row.MassKg==null &&
            row.Information().Contains("Плотность") && TestPlacement(positioned).Missed==0,
            "Distinguish unreliable mass from usable geometry");
        other.Amount=default;
        StockChecks.CompareDensities(new[]{sheet,noise,other});
        Check(sheet.DensityIssue=="" && other.DensityIssue=="","Clear old density conflicts after a source change");
        var current=new BlankDrawing("active.cdw",false,sheet.Marking,sheet.Name,SamplePlate,"400 г",true);
        var archive=new BlankDrawing("past.cdw",true,sheet.Marking,sheet.Name,"Лист 6;Ст3","0,8 кг",true);
        var sibling=new BlankDrawing("sibling.cdw",false,sheet.Marking+"-02",sheet.Name,"Лист 6;Ст3","2",false);
        Check(!sibling.Matches(sheet) && current.Kg==.4 && BlankDrawing.Compare(sheet,new[]{current,sibling}).Count()==1,
            "The wrong execution cannot vote on thickness, grams must compare to kilograms");
        var warnings=BlankDrawing.Compare(sheet,new[]{current,archive}).ToArray();
        Check(warnings.Length==3 && warnings.Count(w=>w.Text.Contains("Архив"))==2 &&
            warnings.Single(w=>w.Text.Contains("гравировка")).Text.Contains("active.cdw"),
            "Compare all exact stamps, label archives and never approve processing");
        var failure=new ProductionItem(Sheet());
        failure.RecordInspectionFailure(new UserInputException("Ошибка пробной проекции"));
        Check(TestPlacement(failure).Notes.Single(n=>n.Omitted).Note==failure.InspectionError,
            "Show the projection failure before claiming an open profile");
        var unavailable=Sheet();
        unavailable.SourceChanged=true;
        Check(TestPlacement(new ProductionItem(unavailable)).Notes.Single(n=>n.Omitted).Note==unavailable.Warning,
            "Do not nest an unapproved unsaved document");
        var lost=new ComponentRow { Kind=ComponentKind.Assembly,MissingLink=true,FileName="lost.a3d",Quantity=3 };
        var unknown=new ComponentRow { Kind=ComponentKind.Part,Quantity=6 };
        var incomplete=TestPlacement(new ProductionItem(lost),new ProductionItem(lost.ForBranch(2)),new ProductionItem(unknown));
        Check(incomplete.MissingModels==1 && incomplete.Missed==0 && incomplete.Unclassified==6 &&
            incomplete.Summary.Contains("неполный"),"A missing assembly is not a known number of blanks");
        var subset=StockPlan.Make(new[]{new ProductionItem(unknown)},new[]{unknown,lost},
            new ProductionOptions { Subset=true },default);
        Check(subset.MissingModels==1 && subset.Missed==0 && subset.Unclassified==6,
            "Filtering stock cannot hide missing models from the source tree");
        var tube=new ComponentRow { Kind=ComponentKind.Body,Material="Труба 47х4;Ст20" };
        StockChecks.TubeLength(tube,900,832);
        Check(tube.TubeLengthMm==900 && tube.LengthIssue!="" && tube.LengthSource.Contains("свойству"),
            "Keep a declared allowance visible");
        StockChecks.TubeLength(tube,830,832);
        Check(tube.TubeLengthMm==832 && tube.LengthIssue!="" && tube.LengthSource.Contains("геометрии"),
            "Do not reduce the blank to a short property");
        StockChecks.TubeLength(tube,double.NaN,832);
        Check(tube.DeclaredLengthMm==null && tube.TubeLengthMm==832 && tube.LengthIssue=="",
            "Ignore non-finite properties and expire old warnings");
        Check(new BlockedPassageException(ExportOptions.RemoveThreads).Message.Contains("резьбу") &&
            new TubePreparationException("Зависимая операция",ExportOptions.RemoveChamfers).Message.Contains("фаски"),
            "The remediation must correspond to the requested operation");
    }

    private static void CheckPrismComparison()
    {
        ProductionItem Sample(double w,double h,string signature)
        {
            double v=w*h*4e-9;
            var sheet=new ComponentRow { Kind=ComponentKind.Body,Marking="ТСТ.902",Material=SamplePlate,
                Name="Полоса пробная",ModelThickness=4,Rectangle=true,NoDrawing=true,
                Amount=new MaterialAmount(v*7800,v,7800) };
            var item=new ProductionItem(sheet) { Geometry=signature };
            var flat=new CuttingDxf();
            TestOutline(flat,0,0,w,h);
            item.SetLayout(new ExportResult { Preview=flat });
            return item;
        }
        bool Conflict(ProductionItem other)
        {
            var batch=new ProductionBatch(new ComponentRow {Kind=ComponentKind.Product});
            var a=Sample(200,75,"mesh-one");
            batch.Items.Add(a);
            batch.Items.Add(other);
            batch.CheckDuplicates();
            return a.Issues.Ordered().Any(x=>x.Text.StartsWith("Одинаковое обозначение"));
        }
        var blind=Sample(75,200,"mesh-two");
        blind.Row.AssemblyMachining=true;
        Check(!Conflict(Sample(75,200,"mesh-two")) && Conflict(blind) && Conflict(Sample(150,100,"mesh-three")),
            "Allow rotated identical prismatic bodies, not an intervening operation or a same-area different part");
    }
}
