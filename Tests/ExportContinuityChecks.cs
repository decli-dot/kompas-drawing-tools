using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckExportContinuity(string root)
    {
        var folder=Path.Combine(root,Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        ComponentRow Sheet(string key) => new()
        {
            Kind=ComponentKind.Part,Name="Пластина",Marking="ТЕСТ.42",Sheet=true,Unfold=true,
            Material="Лист 2;Ст3",FileName=Path.Combine(folder,key+".m3d")
        };
        var a=new ExportChoice(Sheet("a"),false,true,ExportOptions.DebugFragment);
        var b=new ExportChoice(Sheet("b"),false,true,ExportOptions.DebugFragment);
        var config=new ProductionOptions { Naming=new ExportNaming("{наименование}",16) };
        var pair=new[]{a,b};
        static void Put(ExportTargets.Target dest,string value)
        {
            var result=new ExportResult();
            dest.Publish(result,default,stage=>
            {
                foreach (string type in new[]{".dxf",".frw"})
                    ExportFiles.Write(result,stage+type,p=>File.WriteAllText(p,value));
            });
            Check(result.Errors.Count==0 && result.Files.Count==2,"Expected an intact DXF and FRW");
        }
        try
        {
            string first,second;
            using (var initial=new ExportHistory(folder))
            {
                var names=new ExportTargets(pair,folder,config,false,history:initial);
                first=names[a].Stem;
                second=names[b].Stem;
                Put(names[a],"A"); Put(names[b],"B");
            }
            using (var reopened=new ExportHistory(folder))
            {
                var one=new ExportTargets(new[]{b},folder,config,false,history:reopened);
                Check(one[b].Stem==second && one.Existing.Count==2,"Single re-export changed identity");
                Put(one[b],"B2");
                var reverse=new ExportTargets(pair.Reverse(),folder,config,false,history:reopened);
                Check(reverse[b].Stem==second && reverse[a].Stem==first &&
                    File.ReadAllText(first+".dxf")=="A" && File.ReadAllText(first+".frw")=="A" &&
                    File.ReadAllText(second+".dxf")=="B2","Order must not change the owner");
                var foreign=new ExportTargets(new[]{b},folder,config,false,history:new ExportHistory());
                Check(foreign[b].Stem!=first && foreign[b].Stem!=second && foreign.Preserved.Count==1 &&
                    foreign.Existing.Count==0,"No receipt permits no replacement");
                var orphan=new ExportChoice(b.Row,false,true);
                var solo=new ExportTargets(new[]{orphan},folder,config,false,history:reopened);
                Check(solo[orphan].Stem!=second,"Do not leave a stale FRW next to an updated DXF");
                var late=new ExportResult();
                string foreignFragment=solo[orphan].Stem+".frw";
                try
                {
                    solo[orphan].Publish(late,default,stage=>
                        ExportFiles.Write(late,stage+".dxf",p=>File.WriteAllText(p,"solo")),
                        ()=>File.WriteAllText(foreignFragment,"external"));
                    throw new Exception("Late companion silently paired with an unrelated DXF");
                }
                catch(IOException) { }
                Check(!File.Exists(solo[orphan].Stem+".dxf") && late.Files.Count==0 &&
                    File.ReadAllText(foreignFragment)=="external","A late fragment must survive alone");
                var edited=second+".dxf";
                File.WriteAllText(edited,"XX");
                var changed=new ExportTargets(new[]{b},folder,config,false,true,history:reopened);
                try { changed.ReadExisting(default); throw new Exception("Existing content was not verified"); }
                catch (IOException) { }
                Check(File.ReadAllText(edited)=="XX","Manual change was overwritten");
                var racing=new ExportTargets(new[]{a},folder,config,true,history:reopened);
                File.WriteAllText(racing[a].Stem+".frw","other");
                try { Put(racing[a],"new"); throw new Exception("Missed concurrent destination"); }
                catch(IOException) { }
                Check(!File.Exists(racing[a].Stem+".dxf"),"Partial pair after a concurrent write");
                try { _=new ExportTargets(pair,folder,config,true,token:new CancellationToken(true));
                      throw new Exception("Cancelled planning continued"); }
                catch(OperationCanceledException) { }
            }

            foreach(bool replace in new[]{false,true})
            foreach(bool cancel in new[]{false,true})
            {
                string attempt=Path.Combine(folder,"temp-"+replace+"-"+cancel);
                var target=new ExportTargets.Target(attempt,new List<string>{".dxf",".frw"},false);
                if (replace)
                {
                    Put(target,"OLD");
                    target=new ExportTargets.Target(attempt,new List<string>{".dxf",".frw"},true);
                }
                var staged=new ExportResult();
                string scratch="";
                try
                {
                    target.Publish(staged,default,path=>
                    {
                        scratch=path+".dxf";
                        foreach(string ext in new[]{".dxf",".frw"})
                            ExportFiles.Write(staged,path+ext,temp=>File.WriteAllText(temp,"NEW"));
                    },()=>
                    {
                        var time=File.GetLastWriteTimeUtc(scratch);
                        File.WriteAllText(scratch,"QEW");
                        File.SetLastWriteTimeUtc(scratch,time);
                        if (cancel) throw new OperationCanceledException();
                    });
                    throw new Exception("Changed temporary DXF was committed");
                }
                catch (IOException) when (!cancel) { }
                catch (OperationCanceledException) when (cancel && staged.Recovery.Count==1) { }
                Check(staged.Files.Count==0 && staged.Recovery.Single().FileName==scratch &&
                    File.ReadAllText(scratch)=="QEW" &&
                    new[]{".dxf",".frw"}.All(ext=>replace ? File.ReadAllText(attempt+ext)=="OLD" : !File.Exists(attempt+ext)),
                    "A changed temporary file must survive without replacing either destination");
            }

            var sheet=Sheet("sheet");
            var unavailable=Sheet("unavailable");
            sheet.Quantity=3;
            unavailable.Quantity=2;
            unavailable.GaugeIssue="Разная толщина листа и модели";
            var requested=new[]{sheet,unavailable}.Where(AssemblyPage.LayoutPosition).ToArray();
            Check(requested.Length==2 && !unavailable.CanDxf,"Unavailable sheet removed before nesting");
            var flat=new CuttingDxf();
            flat.Line(0,0,185,0); flat.Line(185,0,185,140); flat.Line(185,140,0,140); flat.Line(0,140,0,0);
            var layout=new ProductionItem(sheet);
            layout.SetLayout(new ExportResult{Preview=flat});
            var batch=new ProductionBatch(new ComponentRow{Kind=ComponentKind.Product},requested);
            batch.Items.Add(layout);
            batch.Items.Add(new ProductionItem(unavailable));
            batch.PlanStock(new ProductionOptions{SheetDxf=true,Formats=new[]{new SheetFormat(sheet.Spec.StockKey,230,245)}},default);
            var plan=batch.Plan!;
            Check(plan.Sheets==3 && plan.Missed==2 && plan.SheetSummary.Contains("3 из 5"),"Sheet scope accounting");
            batch.WritePreview(folder,plan,default);
            Check(batch.Output.Files.Count==3 && batch.Output.Files.All(f=>f.Contains("неполный") && File.Exists(f)),
                "An incomplete requested scope must be labelled");
            // A full GUID for both the holding folder and the intermediate
            // DXF would exceed the Win32 limit even though the final files fit.
            var deep = Path.Combine(root, Guid.NewGuid().ToString("N").PadRight(Math.Max(0, 184 - root.Length), 'x'));
            var longer = new ProductionBatch(batch.Product);
            try
            {
                longer.WritePreview(deep,plan,default);
                Check(longer.Output.Errors.Count == 0 && longer.Output.Files.Count == 3 &&
                    longer.Output.Files.All(f => f.Length < 260 && f.Contains("неполный") && File.Exists(f)) &&
                    !Directory.EnumerateDirectories(deep, "Не завершено *").Any(), "Deep temporary layout path");
            }
            finally
            {
                foreach (var f in longer.Output.Files) File.Delete(f);
                if (Directory.Exists(deep))
                {
                    foreach (var d in Directory.GetDirectories(deep)) Directory.Delete(d);
                    Directory.Delete(deep);
                }
            }
            var files=batch.Output.Files.ToArray();
            var before=Directory.GetDirectories(folder).OrderBy(d=>d).ToArray();
            foreach(int stop in new[]{1,2,3,4})
            {
                int n=0;
                var replay=new ProductionBatch(batch.Product);
                try
                {
                    replay.WritePreview(folder,plan,default,beforePublish:()=>
                    {
                        if (++n==stop) throw new OperationCanceledException();
                    });
                    throw new Exception("Missing cancellation before layout publication");
                }
                catch(OperationCanceledException) { }
                Check(replay.Output.Files.Count==0 && files.All(File.Exists) &&
                    Directory.GetDirectories(folder).OrderBy(d=>d).SequenceEqual(before),
                    "Cancelled layout must not expose a partial job or affect earlier results");
            }
            foreach(int boundary in new[]{1,2,4})
            foreach(bool cancel in new[]{false,true})
            {
                int n=0;
                byte[]? modified=null;
                string? changedPath=null;
                var concurrent=new ProductionBatch(batch.Product);
                try
                {
                    concurrent.WritePreview(folder,plan,default,beforePublish:()=>
                    {
                        if (++n!=boundary) return;
                        string stage=Directory.GetDirectories(folder,"Не завершено *").Single();
                        changedPath=Directory.GetFiles(stage,"*.dxf").First();
                        DateTime time=File.GetLastWriteTimeUtc(changedPath);
                        modified=File.ReadAllBytes(changedPath);
                        modified[0]^=1;
                        File.WriteAllBytes(changedPath,modified);
                        File.SetLastWriteTimeUtc(changedPath,time);
                        if (cancel) throw new OperationCanceledException();
                    });
                    throw new Exception("Unconfirmed DXF content reported as published");
                }
                catch (UserInputException ex) when (changedPath!=null &&
                    ex.Message.Contains(Path.GetDirectoryName(changedPath)!)) { }
                Check(changedPath!=null && modified!=null && File.ReadAllBytes(changedPath).SequenceEqual(modified) &&
                    concurrent.Output.Files.Count==0 && concurrent.Output.Errors.Count>0 &&
                    files.All(File.Exists),"An altered DXF must be retained and identified on cancellation and publication");
                File.Delete(changedPath!);
                Directory.Delete(Path.GetDirectoryName(changedPath!)!);
            }
            var retry=new ProductionBatch(batch.Product);
            retry.WritePreview(folder,plan,default);
            Check(retry.Output.Files.Count==3 && !retry.Output.Files.Intersect(files).Any() &&
                files.All(File.Exists),"A retry must not mix jobs");
        }
        finally
        {
            foreach (string f in Directory.GetFiles(folder,"*",SearchOption.AllDirectories)) File.Delete(f);
            foreach (string d in Directory.GetDirectories(folder)) Directory.Delete(d);
            Directory.Delete(folder);
        }
        Console.WriteLine("PASS: export provenance across sessions, deferred verification, sheet scope and atomic layout publication.");
    }
}
