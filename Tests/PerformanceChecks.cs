using System;
using System.IO;
using System.Linq;
using System.Numerics;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckAssemblyReuse(string dir,ComponentRow original)
    {
        var row=original.ForBranch(1);
        var other=row.ForBranch(1);
        other.PartPath=row.PartPath.ToArray();
        var data=new AssemblyComposition { Reference=10 };
        var live=new AssemblyComposition { Reference=10 };
        data.Add(row);
        live.Add(other);
        data.Inspections.Clean=live.Inspections.Clean=true;
        bool Valid() => data.VerifiedSource(row,live);
        Check(Valid(),"Clean identical occurrence");
        live.Reference++; Check(!Valid(),"Different assembly"); live.Reference--;
        other.PartPath[1]++; Check(!Valid(),"Changed occurrence"); other.PartPath[1]--;
        other.PartReference++; Check(!Valid(),"New reference"); other.PartReference--;
        other.BodyId++; Check(!Valid(),"Different body"); other.BodyId--;
        other.FileTime=other.FileTime.AddSeconds(1); Check(!Valid(),"Changed source"); other.FileTime=row.FileTime;
        other.SourceDigest=null; Check(!Valid(),"Unverifiable source");
        other.SourceDigest="different"; Check(!Valid(),"Changed contents"); other.SourceDigest=row.SourceDigest;
        other.SourceChanged=true; Check(!Valid(),"Unsaved part"); other.SourceChanged=false;
        other.Stamp++; Check(!Valid(),"Feature change"); other.Stamp--;
        live.Inspections.Clean=false; Check(!Valid(),"Dirty assembly"); live.Inspections.Clean=true;
        Check(Valid(),"Unchanged inputs still usable");
        data.Geometry.Remember(row,"signature");
        Check(data.Geometry.Signature(row)=="signature" && live.Geometry.Signature(row)==null,"Session scope");
        row.Embodiment++; Check(data.Geometry.Signature(row)==null,"Signature for different embodiment"); row.Embodiment--;
        row.PartPath[0]++; Check(data.Geometry.Signature(row)==null,"Signature for different occurrence"); row.PartPath[0]--;
        Check(SheetGeometryCache.Flags(ExportOptions.MaxThickness)!=SheetGeometryCache.Flags(ExportOptions.None) &&
            SheetGeometryCache.Flags(ExportOptions.RemoveChamfers)!=SheetGeometryCache.Flags(ExportOptions.None),
            "Blank preparation must not reuse the original contour");

        var pipe=row.ForBranch(1);
        pipe.Sheet=false;
        pipe.Material="Труба 42х7;08Х18Н10";
        pipe.TubeFeatures=(1,1);
        bool Plain(ExportOptions opts=0) => AssemblyGeometryCache.PlainTube(new ExportChoice(pipe,true,false,opts));
        Check(Plain() && !Plain(ExportOptions.Tube) && !Plain(ExportOptions.RemoveChamfers) &&
            !Plain(ExportOptions.RemoveThreads),"Only unmodified tubes can reuse IGES");
        pipe.Kind=ComponentKind.Body; Check(!Plain(),"Assembly bodies need fresh verification"); pipe.Kind=ComponentKind.Part;
        string staged=Path.Combine(dir,"stage.igs"), output=Path.Combine(dir,"copy");
        string[] lines="SGDPT".Select(c=>new string(' ',72)+c+"      1").ToArray();
        File.WriteAllLines(staged,lines,System.Text.Encoding.ASCII);
        var result=new ExportResult { TubeComparison="section" };
        result.Files.Add(staged);
        result.Warnings.Add("stock");
        result.Notes.Add("dimensions");
        result.Errors.Add("failed");
        Check(data.Geometry.Capture(pipe,result,staged)==null,"Failed converter");
        result.Errors.Clear();
        var tubeChoice=new ExportChoice(pipe,true,false,ExportOptions.RemoveChamfers);
        data.Geometry.RememberSection(tubeChoice,result);
        Check(data.Geometry.Section(pipe,ExportOptions.None)==null &&
            data.Geometry.Section(pipe,ExportOptions.Tube)==null,"Different simplification needs another check");
        var file=data.Geometry.Capture(pipe,result,staged)!;
        data.Geometry.Remember(pipe,file);
        result.Warnings.Clear();
        Check(data.Geometry.Section(pipe,ExportOptions.RemoveChamfers)!.Single()=="stock","Keep the original tube warnings");
        File.WriteAllText(staged,"external edit");
        pipe.Stamp++; Check(data.Geometry.Tube(pipe)==null,"Stale IGES"); pipe.Stamp--;
        var copy=new ExportResult();
        data.Geometry.Tube(pipe)!.Write(output,copy);
        Check(copy.Errors.Count==0 && copy.Files.Single()==output+".igs" &&
            File.ReadAllLines(copy.Files.Single()).SequenceEqual(lines) && copy.Warnings.Single()=="stock" &&
            copy.Notes.Single()=="dimensions" && copy.TubeComparison=="section","Validated independent IGES copy");
        live.Inspections.Clean=false;
        data.CheckCurrent(live);
        Check(data.Geometry.Tube(pipe)==null && data.Geometry.Signature(row)==null &&
            data.Geometry.Section(pipe,ExportOptions.RemoveChamfers)==null,"Invalidate dirty results");
    }

    private static void CheckPerformanceCaches(string folder)
    {
        string dir = Directory.CreateDirectory(Path.Combine(folder, "cache-test")).FullName;
        try
        {
            var file = Path.Combine(dir, "Тест.m3d");
            File.WriteAllText(file, "first");
            var row = new ComponentRow { Kind = ComponentKind.Part, Sheet = true, PartReference = 107,
                FileName = file, Marking = "А.100", FileTime = File.GetLastWriteTimeUtc(file), Material = "Лист 2;Ст3",
                ModelThickness = 2, Stamp = 3, PartPath = new[] { 1, 4 } };
            var prior = new ComponentInspections { Clean = true };
            row.SourceDigest = prior.Digest(row.FileName, row.FileTime);
            CheckAssemblyReuse(dir,row);
            var identity = ComponentInspections.Identity(row);
            prior.Remember(identity, row);
            row.Quantity = 20;
            row.Dimensions = "changed in UI";
            var current = new ComponentInspections { Clean = true };
            var restored = current.Reuse(prior, identity);
            Check(restored != null && restored.Quantity == 1 && restored.Dimensions == "" && restored != row,
                "Inspection cache isolates state and per-occurrence quantity");
            void Miss() => Check(current.Reuse(prior, ComponentInspections.Identity(row)) == null, "Invalid reuse");
            row.Embodiment++; Miss(); row.Embodiment--;
            row.Stamp++; Miss(); row.Stamp--;
            row.PartPath = new[] { 4, 1 }; Miss(); row.PartPath = new[] { 1, 4 };
            row.PartReference++; Miss(); row.PartReference--;
            row.NoDrawing = true; Miss(); row.NoDrawing = false;
            row.SourceChanged = true; Miss(); row.SourceChanged = false;
            prior.Clean = false; Miss(); prior.Clean = true;
            current.Clean = false; Miss(); current.Clean = true;

            var flat = new CuttingDxf();
            flat.Line(0,0,200,0);
            flat.Arc(200,50,50,-90,90,false);
            flat.Line(200,100,0,100);
            flat.Line(0,100,0,0);
            flat.Circle(30,40,5);
            flat.Ellipse(150,60,10,0,0,7);
            flat.Line(0,2,200,2,chamfer:true);
            flat.Arc(200,50,48,270,90,false,chamfer:true);
            flat.Bend(100,0,100,100);
            var result = new ExportResult { Preview = flat, Dimensions = new SheetLayout(flat).Dimensions };
            result.Bends.Add(new KompasAssembly.BendLocation(flat.Geometry.Last().Points,true,30,2.5,
                Vector3.UnitX, Vector3.UnitY));
            var storage = new SheetPreviewStore(dir);
            storage.Save(row, result);
            var entry = Directory.GetFiles(dir, "*.kdtflat").Single();
            var fresh = new SheetPreviewStore(dir).Find(row);
            Check(fresh != null && fresh.FromPreviewStore && fresh.Dimensions == result.Dimensions &&
                fresh.Bends.Single().Angle=="150" && fresh.Bends[0].To==Vector3.UnitY &&
                fresh.Bends[0].InnerRadius==2.5 && fresh.Bends[0].Inward &&
                fresh.CheckSheet(row).SequenceEqual(result.CheckSheet(row)), "Persistent geometry and bend checks");
            var snapshot = new AssemblyComposition();
            var choice = new ExportChoice(row, false, true, ExportOptions.None);
            snapshot.Flats.Put(row, choice.Options, false, fresh!);
            snapshot.Flats.Put(row, choice.Options, true, SheetGeometryCache.CopyFlat(fresh!));
            Check(KompasAssembly.ReusableProjection(snapshot, choice) == null, "Disk previews cannot drive export");
            snapshot.Flats.Put(row, choice.Options, false, result);
            Check(KompasAssembly.ReusableProjection(snapshot, choice) == result &&
                KompasAssembly.ReusableProjection(snapshot, new ExportChoice(row, false, true, ExportOptions.Mark)) == null,
                "Production reuse requires a live result with matching options");
            row.SourceChanged = true;
            Check(KompasAssembly.ReusableProjection(snapshot, choice) == null, "Do not export stale geometry");
            row.SourceChanged = false;
            string before = Path.Combine(dir,"before.dxf"), after = Path.Combine(dir,"after.dxf");
            flat.Save(before);
            var records=File.ReadAllLines(before);
            Check(records.Count(s=>s=="CHAMFER")==3 && !records.Contains("BEND_ANGLES") &&
                fresh!.Preview!.Geometry.Count(c=>c.Chamfer && c.Style==CuttingDxf.Thin)==2,
                "Cached thin lines and arcs must not turn into bend angle annotations");
            fresh!.Preview!.Save(after);
            Check(File.ReadAllBytes(before).SequenceEqual(File.ReadAllBytes(after)), "Exact native contour after reload");
            flat.HideChamferLines();
            flat.Save(after);
            Check(flat.Closed && flat.HasChamferLines && !flat.Geometry.Any(c=>c.Chamfer) &&
                !File.ReadAllLines(after).Contains("CHAMFER") && flat.Geometry.Count(c=>c.Style==CuttingDxf.Fold)==1 &&
                Math.Abs(FlatArea.Measure(flat)!.Value-FlatArea.Measure(fresh!.Preview!)!.Value)<1e-10,
                "Hiding strokes must leave no layer and retain the cut, openings, bends and area");
            result.FlatOptions=ExportOptions.HideChamferLines;
            storage.Save(row,result);
            Check(storage.Find(row)!.Preview!.Geometry.Count(c=>c.Chamfer)==2,
                "A hidden export cannot replace the full preview on disk");
            result.FlatOptions=ExportOptions.None;
            row.Stamp++;
            Check(storage.Find(row)==null,"Changed stamp");
            row.Stamp--;
            File.WriteAllText(file, "other");
            File.SetLastWriteTimeUtc(file, row.FileTime);
            Check(storage.Find(row)==null, "Same timestamp and length, new file bytes");
            string? changed = current.Digest(file,row.FileTime);
            Check(changed!=row.SourceDigest,"Hash refresh across passes");
            File.WriteAllText(file,"first");
            File.SetLastWriteTimeUtc(file,row.FileTime);
            var bytes = File.ReadAllBytes(entry);
            bytes[bytes.Length/2] ^= 1;
            File.WriteAllBytes(entry,bytes);
            Check(storage.Find(row)==null, "Corrupt disk cache falls back to CAD");
            storage.Save(row, result);
            Check(storage.Find(row)!=null, "Cache repaired on next valid measurement");
            result.Warnings.Add("no");
            row.Stamp++;
            storage.Save(row,result);
            Check(storage.Find(row)==null, "Incomplete projections not saved");
        }
        finally
        {
            foreach (var path in Directory.GetFiles(dir)) File.Delete(path);
            Directory.Delete(dir);
        }
        Console.WriteLine("PASS: independent occurrence checks, RAM budget and protected preview cache invalidation.");
    }
}
