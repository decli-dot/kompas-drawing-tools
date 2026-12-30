using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using KompasDrawingTools;

internal static partial class Program
{
    // Optional live check. Only the installed sample is copied. Both CAD
    // sessions must be new and empty and must leave the input files unchanged.
    private static void CheckManufacturingCad(string output)
    {
        var dir=Directory.CreateDirectory(Path.Combine(output,Guid.NewGuid().ToString("N"))).FullName;
        CheckPrivateCad((legacy,app)=>CheckManufacturingModels(legacy,app,dir), testDirectory:dir);
    }

    private static void CheckManufacturingModels(ComDispatch legacy,ComDispatch app,string dir)
    {
        using var docs=app.RequireObject("Documents");
        using var cad=new KompasAssembly(legacy);
        var lib=app.GetTypeLibrary();
        Guid modelId,partId,keeperId,managerId,sheetId;
        try
        {
            modelId=ComDispatch.FindInterface(lib,"IKompasDocument3D");
            sheetId=ComDispatch.FindInterface(lib,"ISheetMetalContainer");
            partId=ComDispatch.FindInterface(lib,"IPart7");
            managerId=ComDispatch.FindInterface(lib,"IPropertyMng");
            keeperId=ComDispatch.FindInterface(lib,"IPropertyKeeper");
        }
        finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(lib); }
        using var manager=app.QueryInterface(managerId);
        string path=Path.Combine(dir,"bracket.m3d");
        File.Copy(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            @"ASCON\KOMPAS-3D v23\Samples\Sheet metal\bracket.m3d"),path);
        File.SetAttributes(path,FileAttributes.Normal);
        double gauge;
        using (var model=(ComDispatch)docs.Call("Open",path,true,false)!)
        {
            if (!model.GetBool("Active")) model.Set("Active",true);
            using var typed=model.QueryInterface(modelId);
            using var raw=typed.RequireObject("TopPart");
            using var top=raw.QueryInterface(partId);
            using var keeper=top.QueryInterface(keeperId);
            using var field=(ComDispatch)manager.Call("GetProperty",model,9d)!;
            // Installed v23 examples can differ in gauge. Read the source
            // operation directly before exercising both rejection and success.
            using var container=top.QueryInterface(sheetId);
            using var bodies=container.RequireObject("SheetMetalBodies");
            using var body=bodies.RequireObject("Item",0);
            gauge=body.Get<double>("Thickness");
            Check(gauge>0 && gauge<double.PositiveInfinity,"Invalid sample gauge");
            void SetGauge(double mm)
            {
                Check(Convert.ToBoolean(keeper.Call("SetPropertyValue",field,
                    "Лист "+ProductMaterial.Mm(mm)+";Ст3",false)),"Set sample material");
                model.Call("Save");
            }
            SetGauge(gauge+1);
            var rejected=cad.Read(default,refresh:true).Product;
            Check(!rejected.CanDxf && rejected.ThicknessIssue.Length!=0 &&
                rejected.ModelThickness is double actual && Math.Abs(actual-gauge)<.0001,
                "Inconsistent stock thickness must prevent a sheet DXF");
            SetGauge(gauge);
            Console.WriteLine("PASS: the installed sheet example rejects an inconsistent stock gauge.");
            model.Call("Close",0);
        }
        var before=File.ReadAllBytes(path);
        using (var doc=(ComDispatch)docs.Call("Open",path,true,false)!)
        {
            if (!doc.GetBool("Active")) doc.Set("Active",true);
            var part=cad.Read(default,refresh:true);
            var reopened=cad.OpenDocument(path,default);
            part.CheckCurrent(reopened);
            Check(part.StandalonePart && part.UniqueComponents.Single()==part.Root && part.Product.Quantity==1,
                "The standalone M3D must be one component, including its root");
            var sheet=part.Product;
            Check(sheet.CanDxf && !sheet.CanIges,
                $"Sheet sample should be available for DXF. Sheet={sheet.Sheet}, stock={sheet.Spec.Sheet}, " +
                $"gauge={sheet.ModelThickness}/{sheet.Spec.Thickness}, problem={sheet.Problem}, thickness={sheet.ThicknessIssue}");
            Check(cad.ReadPreview(part,sheet,default).Indices.Count>0,"Empty standalone M3D preview");
            try { cad.ReadPackage(default); throw new Exception("M3D accepted instead of A3D for a package"); }
            catch (AssemblyUnavailableException) { }
            var folder=Directory.CreateDirectory(Path.Combine(dir,"standalone")).FullName;
            var generated=new List<string>();
            cad.Export(part,new[]{new ExportChoice(part.Product,true,true)},folder,default,
                (_,result)=>generated.AddRange(result.Files));
            Check(generated.Count==1 && generated.Single().EndsWith(".dxf") &&
                new FileInfo(generated.Single()).Length>0,"Standalone DXF from the normal workspace");
            Console.WriteLine("PASS: active and picked M3D, preview, DXF on demand, package guard.");
            string stem=Path.Combine(dir,"single");
            Check(cad.ExportActivePart(default,_=>null)==null,"Dismiss single DXF");
            var result=cad.ExportActivePart(default,row=>
            {
                Check(row.Quantity==1 && row.CanDxf,"Active single sheet");
                return (new ExportTargets.Target(stem,new List<string>{".dxf"},false),ExportOptions.None);
            });
            Check(result!=null && !result.Errors.Any() && result.Files.Single()==stem+".dxf" &&
                new FileInfo(stem+".dxf").Length>0 && before.SequenceEqual(File.ReadAllBytes(path)) &&
                !doc.GetBool("Changed") && doc.GetBool("Active"),"Single DXF changed the source");
            doc.Call("Close",0);
        }
        using var original=(ComDispatch)docs.Call("Add",5,true)!;
        using var assembly=original.QueryInterface(modelId);
        using var prod=assembly.RequireObject("TopPart");
        using var main=prod.QueryInterface(partId);
        string root=Path.Combine(dir,"sample.a3d");
        original.Call("SaveAs",root);
        using var parts=main.RequireObject("Parts");
        using var first=(ComDispatch)parts.Call("AddFromFile",path,true,true)!;
        assembly.Call("RebuildDocument");
        original.Call("Save");
        var diskImage=File.ReadAllBytes(root);
        var selected=cad.Read(default);
        var confirmed=cad.Read(default,selected);
        selected.CheckCurrent(confirmed);
        var savedItem=selected.Rows.Single(r=>r.CanDxf);
        if (selected.Inspections.Clean && confirmed.Inspections.Clean && savedItem.SourceDigest!=null)
            Check(confirmed.Inspections.Hits==1,"Recheck should reuse the unchanged saved bracket");
        using (var other=(ComDispatch)docs.Call("Add",5,true)!)
        {
            string otherPath=Path.Combine(dir,"other.a3d");
            other.Call("SaveAs",otherPath);
            if (!other.GetBool("Active")) other.Set("Active",true);
            var oldChoice=new ExportChoice(selected.Rows.Single(r=>r.CanDxf),iges:false,dxf:true);
            try
            {
                cad.Export(selected,new[]{oldChoice},dir,default,(_,_)=>throw new Exception("Wrong model exported"));
                throw new Exception("Another assembly accepted for export");
            }
            catch (AssemblyUnavailableException) { }
            var refreshed=cad.Read(default,selected,refresh:true);
            Check(refreshed.Reference!=selected.Reference && refreshed.MatchesDocument(other) &&
                refreshed.Inspections.Hits==0,"Refresh must follow the other document without reusing the selection");
            other.Call("Close",0);
        }
        if (!original.GetBool("Active")) original.Set("Active",true);
        Check(cad.Read(default,selected).MatchesDocument(original),"Return to the selected assembly");
        Console.WriteLine("PASS: changing the active A3D blocks export, explicit refresh follows the new tab.");
        using var another=(ComDispatch)parts.Call("AddFromFile",path,true,true)!;
        assembly.Call("RebuildDocument");
        var edited=cad.Read(default,confirmed);
        Check(!edited.Inspections.Clean && edited.Inspections.Hits==0 &&
            edited.SourceNotice!="" && edited.Rows[1].Quantity==2,"Expected unsaved second occurrence");
        try { confirmed.CheckCurrent(edited); throw new Exception("Old quantity accepted after inserting another bracket"); }
        catch (UserInputException) { }
        edited.CheckCurrent(cad.Read(default));
        Console.WriteLine("PASS: clean recheck, invalidation after insertion and agreement with a fresh read.");
        try { cad.CheckOutputSources(edited,default); throw new Exception("Dirty export allowed"); }
        catch (AssemblySourceException) { }
        edited.SetIgnoreAssemblyChanges(true);
        cad.CheckOutputSources(edited,default);
        string live=Directory.CreateDirectory(Path.Combine(dir,"live")).FullName;
        var liveItem=edited.Rows.Single(r=>r.CanDxf);
        var choiceLive=new ExportChoice(liveItem,false,true);
        var filesLive=new List<string>();
        cad.Export(edited,new[]{choiceLive},live,default,(_,result)=>filesLive.AddRange(result.Files));
        Check(File.Exists(filesLive.Single()),"No DXF from explicitly approved live assembly");
        var options=edited.Rows.Skip(1).ToDictionary(r=>r,_=>ExportOptions.None);
        var batch=cad.InspectProduct(edited,options,true,true,default,_=>{},blankReport:true);
        batch.WriteDocuments(live,new ProductionOptions { BlankReport=true, Report=true },default,
            beforePublish:()=>cad.CheckOutputSources(edited,default));
        Check(batch.Output.Errors.Count==0 &&
            batch.Output.Files.Any(f=>f.EndsWith(".pdf") && new FileInfo(f).Length>0),
            "Expected a PDF from the current assembly: "+batch.Output.Details);
        using (var book=new ZipArchive(File.OpenRead(batch.Output.Files.Single(f=>f.EndsWith(".xlsx"))),ZipArchiveMode.Read))
        using (var sheet=book.GetEntry("xl/worksheets/sheet1.xml")!.Open())
        {
            var xml=XDocument.Load(sheet).Root!;
            var ns=xml.Name.Namespace;
            var quantity=xml.Descendants(ns+"c").Single(c=>(string?)c.Attribute("r")=="C4");
            Check(quantity.Element(ns+"v")?.Value=="2","Excel must count both live occurrences");
        }
        var newRead=cad.Read(default,edited,refresh:true);
        Check(!newRead.IgnoringAssemblyChanges && newRead.Product.SourceChanged,"A refresh must require fresh consent");
        try { cad.CheckOutputSources(newRead,default); throw new Exception("Refresh kept the override"); }
        catch (AssemblySourceException) { }
        Console.WriteLine("PASS: explicit live DXF, Excel (two instances), PDF and reset on refresh.");
        var (helper,tree)=KompasAssembly.OpenSaved(root,default);
        using (helper)
        {
            var item=tree.Rows.Single(r=>r.CanDxf);
            Check(tree.FromDisk && tree.ReadOnlyAtInspection && item.Quantity==1 && tree.SourceNotice=="",
                "Expected saved assembly with one occurrence");
            var choice=new ExportChoice(item,false,true);
            var files=new List<string>();
            helper.Export(tree,new[]{choice},dir,default,(_,result)=>files.AddRange(result.Files));
            Check(File.Exists(files.Single()),"No DXF from saved assembly");
            helper.CheckOutputSources(tree,default);
            var time=File.GetLastWriteTimeUtc(path);
            File.SetLastWriteTimeUtc(path,time.AddSeconds(3));
            try { helper.CheckOutputSources(tree,default); throw new Exception("Changed dependency allowed"); }
            catch (AssemblySourceException) { }
            finally { File.SetLastWriteTimeUtc(path,time); }
        }
        Check(original.GetBool("Changed") && original.GetBool("Active") && diskImage.SequenceEqual(File.ReadAllBytes(root))
            && parts.GetInt("Count")==2 && before.SequenceEqual(File.ReadAllBytes(path)),"Original assembly lost changes");
        original.Call("Close",0);
        Check(helper.PrivateProcessExited, "Private saved assembly process remained after closing the copy");
        Console.WriteLine("PASS: closing saved A3D stopped its hidden process and preserved the active editor.");
        Console.WriteLine("PASS: active M3D DXF, saved A3D, unsaved occurrence and changed dependency.");

        using var parent=(ComDispatch)docs.Call("Add",5,true)!;
        string parentPath=Path.Combine(dir,"parent.a3d");
        parent.Call("SaveAs",parentPath);
        using var parentModel=parent.QueryInterface(modelId);
        using var parentRaw=parentModel.RequireObject("TopPart");
        using var parentPart=parentRaw.QueryInterface(partId);
        using var links=parentPart.RequireObject("Parts");
        using var occurrence=(ComDispatch)links.Call("AddFromFile",root,true,true)!;
        parentModel.Call("RebuildDocument");
        parent.Call("Save");
        var parentImage=File.ReadAllBytes(parentPath);
        using var child=(ComDispatch)docs.Call("Open",root,true,false)!;
        using var childModel=child.QueryInterface(modelId);
        using var childRaw=childModel.RequireObject("TopPart");
        using var childPart=childRaw.QueryInterface(partId);
        using var childLinks=childPart.RequireObject("Parts");
        using var extra=(ComDispatch)childLinks.Call("AddFromFile",path,true,true)!;
        childModel.Call("RebuildDocument");
        parent.Set("Active",true);
        var subRead=cad.Read(default);
        Check(subRead.Rows.Any(r=>r.Kind==ComponentKind.Assembly && r.SourceChanged),"Changed subassembly missing");
        try { cad.CheckOutputSources(subRead,default); throw new Exception("Unapproved subassembly allowed"); }
        catch (AssemblySourceException) { }
        subRead.SetIgnoreAssemblyChanges(true);
        cad.CheckOutputSources(subRead,default);
        using var detail=(ComDispatch)docs.Call("Open",path,true,false)!;
        using var detailModel=detail.QueryInterface(modelId);
        using var detailRaw=detailModel.RequireObject("TopPart");
        using var sheetPart=detailRaw.QueryInterface(partId);
        using var detailKeeper=sheetPart.QueryInterface(keeperId);
        using var material=(ComDispatch)manager.Call("GetProperty",detail,9d)!;
        Check(Convert.ToBoolean(detailKeeper.Call("SetPropertyValue",material,"Лист "+ProductMaterial.Mm(gauge)+";Ст3сп",false)) &&
            detail.GetBool("Changed"),"Edit open part without saving");
        parent.Set("Active",true);
        try { cad.CheckOutputSources(subRead,default); throw new Exception("A new dirty detail was silently approved"); }
        catch (AssemblySourceException) { }
        var combined=cad.Read(default,subRead,refresh:true);
        var sheetRow=combined.Rows.Single(r=>r.CanDxf);
        Check(combined.SourceChoiceText().Contains("sample.a3d") && sheetRow.SourceChanged &&
            !combined.IgnoringAssemblyChanges,"Refresh requires a decision for both files");
        combined.SetIgnoreAssemblyChanges(true);
        var exports=Directory.CreateDirectory(Path.Combine(dir,"components")).FullName;
        var paths=new List<string>();
        cad.Export(combined,new[]{new ExportChoice(sheetRow,false,true)},exports,default,
            (_,result)=>paths.AddRange(result.Files));
        Check(paths.Count==1 && new FileInfo(paths[0]).Length>0,"No DXF from approved detail");
        var nestedOptions=combined.Rows.Skip(1).ToDictionary(r=>r,_=>ExportOptions.None);
        var resultBatch=cad.InspectProduct(combined,nestedOptions,true,true,default,_=>{},blankReport:true);
        resultBatch.WriteDocuments(exports,new ProductionOptions { BlankReport=true, Report=true },default,
            beforePublish:()=>cad.CheckOutputSources(combined,default));
        Check(!resultBatch.Output.Errors.Any() && resultBatch.Output.Files.Any(f=>f.EndsWith(".pdf") &&
            new FileInfo(f).Length>0),"Nested component reports failed: "+resultBatch.Output.Details);
        using (var book=new ZipArchive(File.OpenRead(resultBatch.Output.Files.Single(f=>f.EndsWith(".xlsx"))),ZipArchiveMode.Read))
        using (var sheet=book.GetEntry("xl/worksheets/sheet1.xml")!.Open())
        {
            var xml=XDocument.Load(sheet).Root!;
            var ns=xml.Name.Namespace;
            string? Cell(string id)=>xml.Descendants(ns+"c").Single(c=>(string?)c.Attribute("r")==id).Element(ns+"v")?.Value;
            Check(Cell("C4")==sheetRow.Quantity.ToString() && double.TryParse(Cell("E4"),
                System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double mass) &&
                mass>0,"Expected quantity and positive stock mass from approved detail");
        }
        combined.SetIgnoreAssemblyChanges(false);
        try { cad.CheckOutputSources(combined,default); throw new Exception("Revoked consent accepted"); }
        catch (AssemblySourceException) { }
        Check(detail.GetBool("Changed") && child.GetBool("Changed") && parent.GetBool("Active") &&
            before.SequenceEqual(File.ReadAllBytes(path)) && diskImage.SequenceEqual(File.ReadAllBytes(root)) &&
            parentImage.SequenceEqual(File.ReadAllBytes(parentPath)),"The editor or input files changed");
        detail.Call("Close",0);
        child.Call("Close",0);
        parent.Call("Close",0);
        Console.WriteLine("PASS: unsaved subassembly and detail, additional edit, consent, DXF, Excel mass, PDF and revocation.");
    }
}
