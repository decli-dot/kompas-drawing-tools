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
        CheckSavedAssemblyContext(folder);
        CheckScratchImages(folder);
        CheckCutReview(folder);
        CheckClosedForming();
        CheckMeasuredBeam();
        CheckOpenSections();
        CheckBlankConsistency();
        CheckStockResolution(folder);
        CheckPrismComparison();
        Console.WriteLine("PASS: cut layers, bore decisions, beam stock, source conflicts and comparison of flat bodies.");
    }

    private static void CheckScratchImages(string folder)
    {
        var root = Directory.CreateDirectory(Path.Combine(folder,"image-input")).FullName;
        string part = Path.Combine(root,"part.m3d");
        string picture = Path.Combine(Directory.CreateDirectory(Path.Combine(root,"images")).FullName,"stamp.png");
        string other = Path.Combine(root,"stamp.png");
        File.WriteAllText(part,"model");
        File.WriteAllText(picture,"linked");
        File.WriteAllText(other,"unrelated");
        const string prefix = @"\\server\project\";
        var history = new NetworkLinks.Finding(part,NetworkLinks.Kind.FormerLocation,prefix+"part.m3d");
        NetworkLinks.Finding Image(string path) => new(part,NetworkLinks.Kind.Image,prefix+path);
        var image = Image(@"images\stamp.png");
        var links = new[] { history, image, image, Image(@"..\stamp.png"), Image(@".\stamp.png"),
            Image(@"extra\..\stamp.png"), Image(@"\stamp.png"), Image("stamp.png:stream"),
            new NetworkLinks.Finding(part,NetworkLinks.Kind.Image,@"\\other\share\stamp.png"),
            new NetworkLinks.Finding("other.m3d",NetworkLinks.Kind.Image,prefix+"stamp.png") };
        var confirmed = new[] { other,picture };
        var images = KompasAssembly.AssemblyScratch.ImageFiles(part,links,confirmed);
        Check(images.SequenceEqual(new[] { picture }) &&
            KompasAssembly.AssemblyScratch.ImageFiles(part,links,new[] { other }).Length == 0 &&
            KompasAssembly.AssemblyScratch.ImageFiles(part,new[] { image },confirmed).Length == 0,
            "Resolve only the original relative image confirmed by the local CAD reference");
        string area;
        using (var mirror = new KompasAssembly.AssemblyScratch())
        {
            area = mirror.PartFolder(part,images,default);
            string name = "KDT-" + Guid.NewGuid().ToString("N") + ".m3d";
            string nested = Path.Combine(area,name), flat = Path.Combine(Path.GetTempPath(),name);
            var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { flat,part,Path.Combine(root,name) };
            Check(KompasAssembly.AssemblyScratch.CanSavePart(flat,owned) &&
                !KompasAssembly.AssemblyScratch.CanSavePart(nested,owned) &&
                !KompasAssembly.AssemblyScratch.CanSavePart(Path.Combine(root,name),owned) &&
                !KompasAssembly.AssemblyScratch.CanSavePart(part,owned),"Guard the exact temporary copy");
            owned.Add(nested);
            Check(KompasAssembly.AssemblyScratch.CanSavePart(nested,owned) && owned.Remove(nested) &&
                !KompasAssembly.AssemblyScratch.CanSavePart(nested,owned),"Only save a nested part while owned");
            Check(area != Path.GetTempPath() && File.ReadAllText(Path.Combine(area,"images","stamp.png")) == "linked" &&
                Directory.GetFiles(area,"*",SearchOption.AllDirectories).Length == 1, "Preserve the relative raster only");
        }
        Check(!Directory.Exists(area) && File.ReadAllText(picture) == "linked" &&
            File.ReadAllText(other) == "unrelated" && File.ReadAllText(part) == "model", "Clean only our scratch images");
        using (var mirror = new KompasAssembly.AssemblyScratch())
        {
            bool cancelled = false;
            try { mirror.PartFolder(part,images,new System.Threading.CancellationToken(true)); }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled,"Cancellation must not fall through to the original export");
        }
        using (var mirror = new KompasAssembly.AssemblyScratch())
            Check(mirror.PartFolder(part,new[] { part },default) == Path.GetTempPath(),"Do not mirror non-image files");
        using (var large = new FileStream(picture, FileMode.Open, FileAccess.Write))
            large.SetLength(16 * Workload.MiB + 1);
        using (var mirror = new KompasAssembly.AssemblyScratch())
            Check(mirror.PartFolder(part,images,default) == Path.GetTempPath(),"Bound the optional scratch image size");
        File.Delete(picture);
        using (var mirror = new KompasAssembly.AssemblyScratch())
            Check(mirror.PartFolder(part,images,default) == Path.GetTempPath(),"Missing optional raster cannot block export");
        File.Delete(other);
        File.Delete(part);
        Directory.Delete(Path.GetDirectoryName(picture)!);
        Directory.Delete(root);
        Console.WriteLine("PASS: local raster matching, traversal, duplicate names, cancellation, fallback and cleanup.");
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

    private static void CheckClosedForming()
    {
        var mesh=new PreviewMesh();
        mesh.Points.AddRange(new[]{System.Numerics.Vector3.Zero,System.Numerics.Vector3.UnitX,
            System.Numerics.Vector3.UnitY,System.Numerics.Vector3.UnitZ});
        mesh.Indices.AddRange(new[]{0,1,2, 0,2,3, 0,3,1});
        Check(mesh.ThroughOpenings()==null,"An open mesh is not evidence about through cuts");
        mesh.Indices.AddRange(new[]{1,3,2});
        Check(mesh.ThroughOpenings()==0,"A closed solid without handles");
        mesh.Indices.AddRange(new[]{1,3,2});
        Check(mesh.ThroughOpenings()==null,"A duplicate face invalidates the topology");

        var flat=new CuttingDxf();
        TestOutline(flat,0,0,100,70);
        flat.Circle(20,20,6);
        TestOutline(flat,40,30,30,10);
        flat.Bend(0,60,100,60);
        bool Bead(double x,double y,double u,double v) => x>35 && u>35;
        var clean=KompasAssembly.CheckFormingContours(flat,1,Bead);
        Check(clean.Closed && clean.Geometry.Any(c=>c.Style==CuttingDxf.Fold) &&
            Math.Abs(FlatArea.Measure(clean)!.Value*1e6-(7000-36*Math.PI))<1e-6 &&
            KompasAssembly.CheckFormingContours(flat,2,Bead)==flat,
            "Remove only a proven closed forming, retaining real cutouts and bend axes");
        Check(KompasAssembly.ConfirmedPreform(clean,6,5) && !KompasAssembly.ConfirmedPreform(clean,5,5) &&
            !KompasAssembly.ConfirmedPreform(clean,null,5) && !KompasAssembly.ConfirmedPreform(clean,6,4) &&
            !KompasAssembly.ConfirmedPreform(clean,1,0),"Match omitted vents to the actual number of openings");
        var vent=new ComponentRow { Kind=ComponentKind.Part, Material="Лист 2;Ст3", Sheet=true, HasBends=false, HasLouvers=true };
        Check(vent.BaseDxf && !vent.CanDxf && !new ExportChoice(vent,false,true,ExportOptions.BeforeLouvers).Selected &&
            vent.Warning==vent.BlankHint && vent.Warning.Length>0,"A saved export option cannot authorize louver removal");
        vent.PrepareBlank=true;
        Check(vent.CanDxf && !vent.FromSolid &&
            new ExportChoice(vent,false,true,ExportOptions.None).Options==ExportOptions.BeforeLouvers &&
            SheetGeometryCache.Flags(vent.Preparation)!=ExportOptions.None,"Separate explicitly approved preform geometry");
        var shell=vent.ForBranch(1);
        shell.HasLouvers=false;
        shell.RolledShell=true;
        shell.RollHoles=2;
        Check(shell.Preparation==ExportOptions.BeforeDrilling &&
            new ExportChoice(shell,false,true,ExportOptions.BeforeLouvers).Options==ExportOptions.BeforeDrilling &&
            SheetGeometryCache.Flags(shell.Preparation)!=SheetGeometryCache.Flags(vent.Preparation),
            "Do not transfer panel approval to another preparation type");
        shell.PrepareBlank=false;
        Check(!shell.CanDxf && shell.Warning.Contains("сверления") &&
            !new ExportChoice(shell,false,true,ExportOptions.BeforeDrilling).Selected,
            "Do not skip holes from a layout without explicit approval");
        var front=new SolidProfile();
        var back=new SolidProfile();
        var wrong=new SolidProfile();
        front.Seam(new[]{1d,8,2,6,5,4,6,2},new[]{1d,2,1,1},new[]{0d,0,0,.2,1,1,1});
        back.Seam(new[]{6d,2,5,4,2,6,1,8},new[]{1d,1,2,1},new[]{0d,0,0,4,5,5,5});
        wrong.Seam(new[]{6d,2,5,4,2,6,1,8},new[]{1d,1,2,1},new[]{0d,0,0,3,5,5,5});
        Check(front.Key==back.Key && front.Key!=wrong.Key,
            "Opposite conical seams must match the control polygon, weights and knot spacing");
        bool Blocked(int? holes,Func<double,double,double,double,bool> inside)
        {
            try { KompasAssembly.CheckFormingContours(flat,holes,inside); return false; }
            catch (UserInputException) { return true; }
        }
        Check(Blocked(null,Bead) && Blocked(1,(_,_,_,_)=>true) &&
            Blocked(1,(x,y,u,v)=>Bead(x,y,u,v) && y<39),
            "Uncertain topology, extra candidates or a partly exposed slot stop the cut");
        Check(Blocked(1,(_,_,_,_)=>false),"Missing forming faces cannot authorize removal of a cut");
        flat.Circle(20,20,2);
        Check(Blocked(3,Bead),"A nested island does not count as another through opening");
    }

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
        var window=Faces(0);
        foreach (double z in new[]{300,400})
        {
            var wall=new Face(new Vector(0,0,1),180);
            wall.Edges.Add((new Vector(-3,15,z),new Vector(3,15,z)));
            window.Add(wall);
        }
        Check(BeamStock.Measure(window,volume-180*100e-9) is { Length:length,Area:area,Oblique:false },
            "A through window in the web does not create a shorter blank");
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

    private static void CheckOpenSections()
    {
        const double length=700;
        List<Face> Section(bool channel,out double area)
        {
            double h=channel ? 100 : 60, w=45, web=4, t=channel ? 6 : web, toe=2, radius=5;
            int count=channel ? 2 : 1;
            area=h*web+count*(w-web)*t+(1-Math.PI/4)*(count*radius*radius-2*toe*toe);
            var xy=new List<(double,double)>
            {
                (0,0),(0,h),(w,0),(w,t-toe),(w-toe,t),(web+radius,t),(web,t+radius)
            };
            if (channel) xy.AddRange(new[]{(w,h),(w,h-t+toe),(w-toe,h-t),(web+radius,h-t),(web,h-t-radius)});
            else xy.AddRange(new[]{(web,h-toe),(web-toe,h)});
            var sides=new Face(new Vector(.6,.8,0),0);
            Vector At(double x,double y,double z)=>new(150+.6*x+.8*y,-72+.8*x-.6*y,z);
            foreach (var (x,y) in xy) sides.Edges.Add((At(x,y,0),At(x,y,length)));
            var first=new Face(new Vector(0,0,-1),area);
            var last=new Face(new Vector(0,0,1),area);
            first.Edges.Add((At(0,h,0),At(0,0,0)));
            last.Edges.Add((At(0,h,length),At(0,0,length)));
            // Two straight edges can be shared with a second planar face.
            sides.Edges.AddRange(sides.Edges.Take(3).ToList());
            return new List<Face>{sides,first,last};
        }
        foreach (bool channel in new[]{false,true})
        {
            var kind=channel ? BlankKind.Channel : BlankKind.Angle;
            var faces=Section(channel,out double area);
            double volume=length*area*1e-9;
            var section=BeamStock.Measure(faces,volume*.9,kind);
            var row=new ComponentRow { Kind=ComponentKind.Body,Quantity=2,
                Material=(channel ? "Швеллер $b 10П ГОСТ 8240-97" : "Уголок $b 60x45x4 ГОСТ 8510-86")+";С245 ГОСТ 27772-2015$",
                Amount=new MaterialAmount(volume*.9*7850,volume*.9,7850) };
            Check(row.BeamCandidate && !row.Spec.Pipe && !row.Spec.RoundBar &&
                row.Spec.SectionKind==kind && row.Spec.Grade=="С245" && !row.Spec.Stock.Contains(" b "),
                "Read the material fraction as an open structural section");
            row.SetBeam(section);
            var item=new ProductionItem(row);
            var line=new BlankReportRow(item);
            var plan=TestPlacement(item);
            Check(row.BeamIssue=="" && line.Kind==kind && line.Linear && line.Metal &&
                line.LengthMm==length && line.MassKg is double mass && Math.Abs(mass-volume*7850)<1e-7 &&
                plan.HasBeams && plan.Bars==1 && plan.Missed==0 && plan.Groups.Single().Pieces==2,
                "Use full end section including fillets and both toes for stock and mass");
            Check(BeamStock.Measure(faces,volume,channel ? BlankKind.Angle : BlankKind.Channel)==null &&
                BeamStock.Measure(faces,volume)==null,"Different rolled sections must not be interchanged");
            var mismatch=new ComponentRow { Kind=ComponentKind.Body,Quantity=1,
                Material=channel ? "Швеллер 14П;С245" : "Уголок 60x45x5;С245" };
            mismatch.SetBeam(section);
            Check(mismatch.Beam==null && mismatch.BeamIssue!="" && TestPlacement(new ProductionItem(mismatch)).Missed==1,
                "A different nominal section cannot enter the saw plan");
            if (channel)
            {
                foreach (var text in new[]{"Швеллер 10У;С245","Швеллер 10Пх;С245","Швеллер;С245"})
                {
                    var unknown=new ComponentRow { Kind=ComponentKind.Body,Quantity=1,Material=text };
                    unknown.SetBeam(section);
                    Check(unknown.Beam==null && unknown.BeamIssue!="" && TestPlacement(new ProductionItem(unknown)).Missed==1,
                        "Do not infer a parallel-flange channel from an unknown or missing designation");
                }
            }
            faces[0].Edges.RemoveAt(5);
            Check(BeamStock.Measure(faces,volume,kind)==null,"A missing root edge cannot confirm the profile");
        }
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
        Check(tube.DeclaredLengthMm==900 && tube.MeasuredLengthMm==832 && tube.TubeLengthMm==832 &&
            tube.LengthIssue.Contains("900") && tube.LengthIssue.Contains("832") && tube.LengthSource.Contains("геометрии"),
            "A stale longer property cannot lengthen the measured tube");
        StockChecks.TubeLength(tube,830,832);
        Check(tube.TubeLengthMm==832 && tube.LengthIssue!="" && tube.LengthSource.Contains("геометрии"),
            "Do not reduce the blank to a short property");
        StockChecks.TubeLength(tube,double.NaN,832);
        Check(tube.DeclaredLengthMm==null && tube.TubeLengthMm==832 && tube.LengthIssue=="",
            "Ignore non-finite properties and expire old warnings");
        StockChecks.TubeLength(tube,900,double.PositiveInfinity,800);
        Check(tube.MeasuredLengthMm==null && tube.TubeLengthMm==900 && tube.LengthSource.Contains("свойству") &&
            tube.LengthIssue=="","A missing measurement still permits a finite property");
        StockChecks.TubeLength(tube,0,1e-12,800);
        Check(tube.TubeLengthMm==800 && tube.LengthSource.Contains("названию"),"A rounded zero is not a measurement");
        StockChecks.TubeLength(tube,-1,null,double.NaN);
        Check(tube.TubeLengthMm==null && tube.Dimensions=="" && tube.LengthSource=="","No usable tube length");
        StockChecks.TubeLength(tube,800.05,800);
        Check(tube.LengthIssue!="","Warn at the exact length tolerance");
        StockChecks.TubeLength(tube,800.049,800);
        Check(tube.TubeLengthMm==800 && tube.LengthIssue=="","Sub-tolerance differences keep the geometry");
        var profile=new ComponentRow { Kind=ComponentKind.Part, Material="Труба 60х40х3;Ст20", Quantity=2 };
        StockChecks.TubeLength(profile,836.5,831.5);
        var piece=new ProductionItem(profile);
        var stock=TestPlacement(piece);
        var cuts=stock.Groups.Single().Bars.Single().Cuts;
        Check(profile.CanIges && profile.Spec.ProfileSection.HasValue && profile.DeclaredLengthMm==836.5 &&
            profile.MeasuredLengthMm==831.5 && profile.Dimensions==ProductMaterial.Dimension(831.5) &&
            piece.Millimeters==831.5 && new BlankReportRow(piece).LengthMm==831.5 &&
            stock.Missed==0 && cuts.Count==2 && cuts.All(x=>x.Millimeters==831.5) &&
            stock.Notes.Any(x=>!x.Omitted && x.Note==profile.LengthIssue),
            "Order, report and both bar cuts use the edited length while keeping the mismatch visible");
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
