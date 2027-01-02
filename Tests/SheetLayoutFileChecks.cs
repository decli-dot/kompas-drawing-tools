using System;
using System.IO;
using System.Linq;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckLayoutFiles(string folder)
    {
        const string stock="Лист 3х300х400;Ст3";
        var options=new ProductionOptions { SheetGap=3.2,Subset=true };
        (AssemblyComposition Tree,ProductionItem Frame,ProductionItem Pair,StockPlan Plan) Fixture(double hole=20)
        {
            var tree=new AssemblyComposition();
            tree.Add(new ComponentRow { Kind=ComponentKind.Product,FileName="Короб.a3d",Marking="ТСТ.000",Name="Короб" });
            ProductionItem Part(string id,string material,int count,double w,bool frame)
            {
                var row=new ComponentRow { Kind=ComponentKind.Part,Marking=id,Name=id,FileName=id+".m3d",
                    Sheet=true,HasSheetChamfers=true,Unfold=true,Material=material,ModelThickness=3,Quantity=count };
                tree.Add(row,tree.Root);
                var item=new ProductionItem(row);
                var d=new CuttingDxf();
                void Rect(double x,double y,double size)
                {
                    d.Line(x,y,x+size,y);
                    d.Line(x+size,y,x+size,y+size);
                    d.Line(x+size,y+size,x,y+size);
                    d.Line(x,y+size,x,y);
                }
                Rect(0,0,w);
                if (frame) Rect(hole,20,130);
                d.Bend(10,0,10,w);
                item.SetLayout(new ExportResult { Preview=d });
                return item;
            }
            var frame=Part("ТСТ.001",stock,1,180,true);
            frame.LayoutOptions=ExportOptions.BendAngles|ExportOptions.RightAngles|ExportOptions.Mark|
                ExportOptions.DebugFragment|ExportOptions.HideChamferLines;
            var pair=Part("ТСТ.002","Лист 3х110х110;Ст3",2,30,false);
            Part("ТСТ.003",stock,1,28,false); // outside selection
            return (tree,frame,pair,StockPlan.Make(new[]{frame,pair},tree.Rows,options,default));
        }

        void Reject(Action action,string message)
        {
            try { action(); }
            catch (UserInputException) { return; }
            throw new InvalidOperationException(message);
        }

        var path=Path.Combine(folder,"Тест.kdtcut");
        try
        {
            var a=Fixture();
            var edits=a.Plan.Edits=new SheetEdits(a.Plan) { AllowCutouts=true,Manual=true,AngleStep=12.5m };
            int from=edits.Current(0).Parts.Count==2 ? 0 : 1;
            Check(edits.Move(from,1-from,new[]{0,1},40,40,0,out _) && a.Plan.Sheets==1 && a.Plan.Nested==2,
                "Prepare file with an empty sheet removed and manual nesting");
            edits.ActiveParts=new[]{1,2};
            edits.Reset(0);
            edits.Step(false);
            edits.AllowCutouts=false;
            edits.Save(path,a.Tree.Product);
            Check(edits.IsSaved && File.Exists(path),"Save layout");
            var file=SheetLayoutFile.Read(path);
            string recovery=Path.Combine(folder,"Recovery");
            var autosaved=Fixture();
            SheetEdits.Open(autosaved.Plan,file,path,default);
            var editing=autosaved.Plan.Edits!;
            byte[] original=File.ReadAllBytes(path);
            Check(editing.Move(0,0,8,10,0,out _),"First move since manual save");
            editing.Autosave(null,autosaved.Tree.Product);
            Check(!Directory.Exists(recovery) && editing.RecoveryPath==null,"Opt-out creates no draft");
            editing.Autosave(recovery,autosaved.Tree.Product);
            string draft=Directory.GetFiles(recovery,"*.kdtcut").Single();
            Check(editing.Unsaved && editing.FileName==path && editing.RecoveryPath==draft &&
                File.ReadAllBytes(path).SequenceEqual(original),"Auto checkpoint kept the project intact");
            editing.Step(false);
            editing.Autosave(recovery,autosaved.Tree.Product);
            Check(editing.IsSaved && !File.Exists(draft),"Undo to saved state retires obsolete draft");
            editing.Step(true);
            editing.Autosave(recovery,autosaved.Tree.Product);
            draft=editing.RecoveryPath!;
            var copy=File.ReadAllBytes(draft);
            Check(editing.Move(0,0,1,0,0,out _),"Second move");
            // A brief lock should clear within the automatic retry window.
            using (var fileLock=File.Open(draft,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                var release=new System.Threading.Thread(()=>{ System.Threading.Thread.Sleep(35); fileLock.Dispose(); });
                release.Start();
                try { editing.Autosave(recovery,autosaved.Tree.Product); }
                finally { release.Join(); }
            }
            Check(editing.RecoveryPath==draft && editing.HasVerifiedRecovery && !editing.SavedSeparately &&
                !File.ReadAllBytes(draft).SequenceEqual(copy),"Transient lock retries the original path");
            editing.Step(false);
            editing.Autosave(recovery,autosaved.Tree.Product);
            copy=File.ReadAllBytes(draft);
            editing.Step(true);
            string previous=draft;
            using (File.Open(previous,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                editing.Autosave(recovery,autosaved.Tree.Product);
                draft=editing.RecoveryPath!;
                Check(draft!=previous && editing.SavedSeparately && editing.HasVerifiedRecovery &&
                    Guid.TryParseExact(Path.GetFileNameWithoutExtension(draft),"N",out _) &&
                    File.ReadAllBytes(previous).SequenceEqual(copy),"A locked draft forks to a discoverable verified copy");
            }
            var log=SessionDiagnostics.Snapshot();
            Check(log.Contains("отдельная автокопия проверена") && log.Contains("Windows 32") &&
                !log.Contains(recovery) && !log.Contains(Path.GetFileName(previous)) &&
                !log.Contains(autosaved.Tree.Product.Description),"Diagnostic codes only, no recovery path or product");
            editing.Autosave(recovery,autosaved.Tree.Product);
            Check(Directory.GetFiles(recovery).Single()==draft && !File.ReadAllBytes(draft).SequenceEqual(copy),
                "Keep the new name and retire only the original draft");
            var second=Fixture();
            SheetEdits.Open(second.Plan,SheetLayoutFile.Read(draft),draft,default,recovery:true);
            var concurrent=second.Plan.Edits!;
            Check(editing.Move(0,0,1,0,0,out _),"First editor changed the draft");
            editing.Autosave(recovery,autosaved.Tree.Product);
            Check(!concurrent.HasVerifiedRecovery,"Existing path alone cannot prove recovery");
            concurrent.Autosave(recovery,second.Tree.Product);
            Check(concurrent.SavedSeparately && concurrent.HasVerifiedRecovery && concurrent.RecoveryPath!=draft &&
                editing.HasVerifiedRecovery,"Two editors cannot overwrite one another");
            var alternate=Path.Combine(folder,"Вариант.kdtcut");
            Check(concurrent.Save(alternate,second.Tree.Product)==null && editing.HasVerifiedRecovery &&
                Directory.GetFiles(recovery).Single()==draft,"Save As cannot delete another editor's draft");
            File.Delete(alternate);
            editing.Step(false);
            editing.Autosave(recovery,autosaved.Tree.Product);
            File.SetAttributes(draft,File.GetAttributes(draft)|FileAttributes.ReadOnly);
            try
            {
                editing.Autosave(recovery,autosaved.Tree.Product);
                Check(editing.RecoveryPath!=draft && editing.SavedSeparately && editing.HasVerifiedRecovery &&
                    File.Exists(draft),"Read-only draft falls back to another name");
            }
            finally { File.SetAttributes(draft,File.GetAttributes(draft)&~FileAttributes.ReadOnly); }
            draft=editing.RecoveryPath!;
            editing.Autosave(recovery,autosaved.Tree.Product);
            Check(Directory.GetFiles(recovery).Single()==draft,"Clean up only a matching obsolete copy");
            var restored=Fixture();
            SheetEdits.Open(restored.Plan,SheetLayoutFile.Read(draft),draft,default,recovery:true);
            var recovered=restored.Plan.Edits!;
            Check(recovered.FileName==null && recovered.Unsaved && recovered.Current(0).Parts[0].X==9,
                "Recover last edit without binding Ctrl+S to the draft");
            var recalculated=StockPlan.Make(new[]{restored.Frame,restored.Pair},restored.Tree.Rows,options,default);
            recovered.ApplyTo(recalculated,default);
            Check(recalculated.Edits!.RecoveryPath==draft && recalculated.Edits.Unsaved,"Retain draft on recalculation");
            Reject(()=>recovered.Save(Path.Combine(folder,"wrong.txt"),restored.Tree.Product),"Rejected manual save");
            Check(File.Exists(draft) && recovered.Unsaved,"Failed manual save kept recovery");
            var final=Path.Combine(folder,"Восстановлен.kdtcut");
            using (File.Open(draft,FileMode.Open,FileAccess.Read,FileShare.Read))
                Check(recovered.Save(final,restored.Tree.Product)!=null && recovered.IsSaved && File.Exists(final),
                    "Locked recovery cleanup is separate from successful project save");
            Check(recovered.Save(final,restored.Tree.Product)==null,"Retry draft cleanup");
            Check(!File.Exists(draft) && recovered.IsSaved && File.ReadAllBytes(path).SequenceEqual(original),
                "Manual save after recovery must leave the older project intact");
            Check(recovered.Move(0,0,1,0,0,out _),"Undo cleanup fixture");
            recovered.Autosave(recovery,restored.Tree.Product);
            string obsolete=recovered.RecoveryPath!;
            using (File.Open(obsolete,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                recovered.Step(false);
                try { recovered.Autosave(recovery,restored.Tree.Product);throw new InvalidOperationException("Locked cleanup"); }
                catch (IOException) { }
                Check(recovered.IsSaved && !recovered.HasVerifiedRecovery,"Undo kept manual state");
            }
            File.WriteAllBytes(obsolete,original);
            Check(recovered.RetryCleanup() && File.ReadAllBytes(obsolete).SequenceEqual(original),
                "A delayed cleanup must check the version again");
            File.Delete(obsolete);
            Directory.Delete(recovery);

            var storage=new PreferencesStore(Path.Combine(folder,"autosave-settings.json"));
            var prefs=storage.Load();
            Check(prefs.LayoutAutosave??true,"Autosave on by default");
            prefs.LayoutAutosave=false;
            prefs.HideExportColumns=true;
            prefs.AssemblyPreview=false;
            prefs.AssemblySummary=prefs.AssemblyVolume=prefs.AssemblyDetails=true;
            storage.Save(prefs);
            var view=storage.Load();
            Check(view.LayoutAutosave==false && view.HideExportColumns && view.AssemblyPreview==false &&
                view.AssemblySummary && view.AssemblyVolume && view.AssemblyDetails,"Persist assembly preferences");
            var b=Fixture();
            var choices=file.Resolve(b.Tree);
            Check(file.Subset && file.Gap==3.2 && !file.AutomaticCutouts && choices.Count==2 &&
                choices[b.Pair.Row]==ExportOptions.None && choices[b.Frame.Row]==(ExportOptions.BendAngles|
                    ExportOptions.RightAngles|ExportOptions.Mark|ExportOptions.HideChamferLines),
                "Keep independent chamfer modes after restoring the original selection");
            SheetEdits.Open(b.Plan,file,path,default);
            var resumed=b.Plan.Edits!;
            Check(resumed.CheckSavedFile() && edits.CheckSavedFile(),"Verify saved and reopened file revisions");
            Check(resumed.IsSaved && resumed.CanUndo && resumed.CanRedo && resumed.Manual && !resumed.AllowCutouts &&
                resumed.ActiveParts.SequenceEqual(new[]{1,2}) && resumed.AngleStep==12.5m && b.Plan.Nested==2 &&
                b.Plan.Sheets==1 && resumed.Current(0).Parts[1].Shape.Item==b.Pair,"Restore with fresh model instances");
            resumed.Step(true);
            Check(!resumed.IsSaved && b.Plan.Sheets==2,"Redo reset after load");
            resumed.Step(false);
            Check(resumed.IsSaved && resumed.Move(0,0,8,10,0,out _) && !resumed.IsSaved && !resumed.CanRedo,
                "Edit and branch after load");
            resumed.Save(path,b.Tree.Product);
            var committed=File.ReadAllBytes(path);
            try { edits.Save(path,a.Tree.Product);throw new InvalidOperationException("Overwrote a changed manual file"); }
            catch (IOException) { }
            Check(committed.SequenceEqual(File.ReadAllBytes(path)),"Manual save must respect the last known revision");
            Check(!edits.CheckSavedFile() && edits.FileName==null && edits.Unsaved && edits.CanUndo &&
                resumed.CheckSavedFile(),"External replacement must not be overwritten by quick save");
            CheckRefreshSafety(a.Tree,a.Plan);
            var c=Fixture();
            SheetEdits.Open(c.Plan,SheetLayoutFile.Read(path),path,default);
            Check(c.Plan.Edits!.Current(0).Parts[0].X==8 && c.Plan.Edits.Current(0).Parts[0].Y==10,
                "Overwrite and resume new edits");
            var changed=Fixture(22);
            Reject(()=>SheetEdits.Open(changed.Plan,file,path,default),"A moved hole with unchanged outer bounds must invalidate the file");
            c.Tree.Product.Embodiment++;
            Reject(()=>file.Resolve(c.Tree),"Wrong product embodiment");
            c.Tree.Product.Embodiment--;
            c.Frame.Row.Material="Лист 3х300х400;Ст5";
            Reject(()=>file.Resolve(c.Tree),"Changed material");
            c.Frame.Row.Material=stock;
            c.Frame.Row.Quantity++;
            Reject(()=>file.Resolve(c.Tree),"Changed quantity");
            file.Subset=false;
            Reject(()=>file.Resolve(a.Tree),"New sheet in full scope");
            var bytes=File.ReadAllBytes(path);
            File.WriteAllBytes(path,bytes.Take(bytes.Length/2).ToArray());
            Check(!resumed.CheckSavedFile() && resumed.Unsaved && resumed.FileName==null,
                "Do not overwrite an unreadable project by quick save");
            Reject(()=>SheetLayoutFile.Read(path),"Truncated layout");
            var text=System.Text.Encoding.UTF8.GetString(bytes);
            File.WriteAllText(path,text.Replace("\"Gap\":3.2","\"Gap\":3.1"));
            Reject(()=>SheetLayoutFile.Read(path),"Corrupted settings");
        }
        finally { if (File.Exists(path)) File.Delete(path); }
        Console.WriteLine("PASS: layout file, fresh CAD rows, removed sheet, undo and redo, model mismatch, damaged files.");
        Console.WriteLine("PASS: autosave, write failure, retry, recovery, cleanup, manual file isolation and preferences.");
    }
}
