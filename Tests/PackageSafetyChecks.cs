using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckPackageSafety()
    {
        var folder=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"Package-"+Guid.NewGuid().ToString("N")));
        string FileAt(string leaf)
        {
            string file=Path.Combine(folder.FullName,leaf);
            File.WriteAllText(file,"Проба");
            return file;
        }
        const string basis="ПР.619",variant="ПР.619-03";
        var template=new DesignationTemplate();
        ComponentRow Model(string code,string name,ComponentKind kind=ComponentKind.Part)
        {
            string path=FileAt(name+(kind==ComponentKind.Part ? ".m3d" : ".a3d"));
            return new ComponentRow { Kind=kind,FileName=path,FileTime=File.GetLastWriteTimeUtc(path),Name=name,Marking=code };
        }
        static void Cancelled(Action action)
        {
            try { action(); }
            catch (OperationCanceledException) { return; }
            throw new InvalidOperationException("Package cancellation was ignored.");
        }
        try
        {
            var empty=PackageDocument.Find(folder.FullName,null,default);
            Check(!PackageDocument.HasInput(PackageMode.Previous,null,empty) &&
                !PackageDocument.HasInput(PackageMode.Pdf,null,empty),"No action in an empty folder");
            var data=new AssemblyComposition();
            var root=data.Add(Model("ПР.600","Штатив",ComponentKind.Product));
            data.Add(Model(basis,"Язычок"),root);
            var models=PackageDocument.Find(folder.FullName,null,default);
            Check(PackageDocument.HasInput(PackageMode.Previous,null,models) && !PackageDocument.HasInput(PackageMode.Pdf,null,models),
                "Models are eligible only for earlier versions");
            var source=new DesignationPlan(data,template) { Prefix="ПР.700" };
            string path=FileAt(variant+".cdw");
            string dest=Path.Combine(folder.FullName,"Выдача");
            List<PackageDocument> Find(DesignationPlan from)=>PackageDocument.Find(folder.FullName,from,default);
            var review=Find(source);
            Check(review.Single().Pending && review[0].Owner==null && review[0].ReviewReason.Contains("исполнение"),
                "An execution must not silently bind to the base");
            foreach (var mode in new[]{PackageMode.Copy,PackageMode.Pdf,PackageMode.Previous})
                Reject(()=>new AssemblyPackage(mode,source,review,dest,22,PdfMode.Separate));
            var confirmed=review[0].Draft();
            confirmed.Owner=source.Items.Single(i=>i.Original==basis);
            Check(!confirmed.Pending && review[0].Pending && new AssemblyPackage(PackageMode.Pdf,source,new[]{confirmed},
                dest,22,PdfMode.Separate).Files.Single().Source==path,"A manual link must affect only the draft");
            var archive=folder.CreateSubdirectory("Архив 7");
            string copy=Path.Combine(archive.FullName,basis+".cdw");
            File.WriteAllText(copy,"Копия");
            Check(Find(source).Single(d=>d.Path==copy) is { Pending:true,Owner:null,ReviewReason:"Архив" } &&
                PackageDocument.Find(folder.FullName,null,default).Single(d=>d.Path==copy).Pending,
                "An archive match needs a separate decision");
            File.Delete(copy);
            string main=FileAt(basis+".cdw");
            data.Add(Model(variant,"Второй язычок"),root);
            var loaded=AssemblyPackagePage.ReadAssembly(data,folder.FullName,template,default);
            var docs=loaded.Documents;
            Check(docs.Count==2 && docs.Single(d=>d.Path==main).Owner?.Original==basis &&
                docs.Single(d=>d.Path==path).Owner?.Original==variant && PackageDocument.HasInput(PackageMode.Pdf,loaded.Copy,docs),
                "Exact names outrank a shared prefix");
            loaded.Copy.Prefix="ПР.700";
            var planned=AssemblyPackage.Prepare(PackageMode.Copy,loaded.Copy,docs,dest,22,PdfMode.Separate,default);
            Check(!Directory.Exists(dest) && planned.Plan!=loaded.Copy && planned.Files.Count==5 &&
                planned.Files.Single(f=>f.Source==path).Owner==planned.Plan!.Items.Single(i=>i.Original==variant),
                "The independent copy draft must rebind each document without writing");
            var pdf=AssemblyPackage.Prepare(PackageMode.Pdf,loaded.Copy,docs,dest,22,PdfMode.Separate,default);
            Check(pdf.Files.Count==2 && !Directory.Exists(dest),"Both executions reach a read-only PDF plan");
            using var cancelled=new CancellationTokenSource();
            IEnumerable<PackageDocument> StopAfterFirst()
            {
                yield return docs[0];
                cancelled.Cancel();
                yield return docs[1];
            }
            Cancelled(()=>AssemblyPackage.Prepare(PackageMode.Pdf,loaded.Copy,StopAfterFirst(),dest,22,PdfMode.Separate,cancelled.Token));
            Cancelled(()=>AssemblyPackagePage.ReadAssembly(data,folder.FullName,template,cancelled.Token));
            try
            {
                AssemblyPackagePage.ReadAssembly(data,Path.Combine(folder.FullName,"Нет папки"),template,default);
                throw new InvalidOperationException("A failed scan was accepted");
            }
            catch (DirectoryNotFoundException) { }
            Check(loaded.Copy.Prefix=="ПР.700" && docs.Count==2 && docs.All(d=>!d.Pending) && !Directory.Exists(dest),
                "Cancelled planning or failed scan must keep the previous links and draft");
            Directory.CreateDirectory(dest);
            string race=pdf.Files[0].Target;
            File.WriteAllText(race,"Чужой файл");
            Reject(()=>pdf.BeginOutput());
            string prepared=FileAt("Подготовленный.pdf");
            Reject(()=>pdf.Files[0].PublishPdf(prepared,default));
            Check(File.ReadAllText(race)=="Чужой файл" && File.Exists(prepared),"Do not overwrite a late competing output");
            Cancelled(()=>pdf.Files[1].PublishPdf(prepared,cancelled.Token));
            pdf.Files[1].PublishPdf(prepared,default);
            Check(!File.Exists(prepared) && File.ReadAllText(pdf.Files[1].Target)=="Проба","Publish only a completed, uncancelled result");
            File.Delete(main);
            File.Delete(path);
            FileAt(basis+"-Язычок.cdw");
            FileAt(basis+" - 03 - Язычок.cdw");
            var named=Find(loaded.Copy);
            Check(named.Count==2 && named.All(d=>!d.Pending) &&
                named.Single(d=>d.Path.Contains(" - 03")).Owner?.Original==variant,
                "A hyphen before a name differs from a spaced execution suffix");
            var other=folder.CreateSubdirectory("Текущие");
            File.WriteAllText(Path.Combine(other.FullName,basis+"-Язычок.cdw"),"Дубликат");
            Check(Find(loaded.Copy).Count(d=>d.Pending)==2,"Two equal names in different directories require review");

            var tree=new AssemblyComposition();
            var top=tree.Add(Model("СН.100","Кассета",ComponentKind.Product));
            var child=Model("СН.166","Упор");
            for (int i=1;i<=3;i++)
                tree.Add(child.ForBranch(1),tree.Add(Model("СН.10"+i,"Панель "+i,ComponentKind.Assembly),top));
            var changes=new DesignationPlan(tree,template,true);
            changes.Items.Single(i=>i.Original=="СН.166").Manual="СН.177";
            AssemblyPackage Replace()=>new(PackageMode.Replace,changes,Array.Empty<PackageDocument>(),"",0,PdfMode.Separate);
            var replace=Replace();
            string notice=replace.Review();
            Check(replace.Parents.Count==3 && replace.Parents.All(p=>notice.Contains(p.Source.FileName)) &&
                notice.Contains("между сборками"),"Review every open parent and cancellation boundary");
            using var stop=new CancellationTokenSource();
            var touched=new List<DesignationItem>();
            Cancelled(()=>replace.ReplaceParents(stop.Token,(parent,begin)=>
            {
                begin();
                touched.Add(parent);
                stop.Cancel();
            }));
            string summary=replace.ReplacementResult(1);
            Check(touched.SequenceEqual(replace.Parents.Take(1)) && replace.UpdatedParents==1 && replace.Updating==null &&
                summary.Contains("Обновлено · "+touched.Single().Source.FileName) &&
                replace.Parents.Skip(1).All(p=>summary.Contains("Не начато · "+p.Source.FileName)),
                "A stop inside parent one must not touch parents two and three");
            var failed=Replace();
            Reject(()=>failed.ReplaceParents(default,(_,begin)=>{begin();throw new UserInputException("Сбой перестроения");}));
            Check(failed.Updating==failed.Parents[0] && failed.UpdatedParents==0 &&
                failed.ReplacementResult(1).Contains("Возможны частичные изменения · "+failed.Parents[0].Source.FileName),
                "A failed rebuild cannot be counted as verified or untouched");
            CheckPackagePlanCancellation(folder.FullName,data);
        }
        finally
        {
            foreach (var dir in folder.GetDirectories())
            {
                foreach (var file in dir.GetFiles()) file.Delete();
                dir.Delete();
            }
            foreach (var file in folder.GetFiles()) file.Delete();
            folder.Delete();
        }
        Console.WriteLine("PASS: package executions, archive review, atomic search, cancellation, competing output and parent boundaries.");
    }

    private static void CheckPackagePlanCancellation(string dir,AssemblyComposition next)
    {
        var data=new AssemblyComposition { Reference=1 };
        var root=data.Add(new ComponentRow { Kind=ComponentKind.Product,Name="Стенд",Marking="ТС.500" });
        for (int i=0;i<40;i++)
            data.Add(new ComponentRow { Kind=ComponentKind.Part,Name="Упор "+i,Marking="ТС.501."+i },root);
        using var form=TestWindow(840,450);
        using var tabs=new TabControl { Dock=DockStyle.Fill };
        var page=new AssemblyPackagePage(null,_=>{});
        tabs.TabPages.Add(page);
        form.Controls.Add(tabs);
        form.Show();
        page.SetAssembly(data,dir);
        var grid=Descendants(page).OfType<DesignationTree>().Single();
        var button=Descendants(page).OfType<CommandButton>().Single(b=>b.Text=="Создать копию…");
        var modes=Descendants(page).OfType<ComboBox>().Single(c=>c.AccessibleName=="Операция");
        bool install=false;
        int stops=0;
        // The stop command is available before the first background read.
        // Cancelling synchronously here keeps the check independent of disk speed.
        button.TextChanged+=(_,_)=>{
            if (!page.Busy || button.Text!="Остановить") return;
            stops++;
            page.Cancel();
            if (install) page.SetAssembly(next,dir);
        };
        void Stop()
        {
            var prior=SynchronizationContext.Current;
            using var ui=prior is WindowsFormsSynchronizationContext ? null : new WindowsFormsSynchronizationContext();
            try
            {
                if (ui!=null) SynchronizationContext.SetSynchronizationContext(ui);
                button.PerformClick();
                var timer=System.Diagnostics.Stopwatch.StartNew();
                while (page.Busy && timer.ElapsedMilliseconds<3000) { Application.DoEvents(); Thread.Sleep(2); }
                Application.DoEvents();
            }
            finally { SynchronizationContext.SetSynchronizationContext(prior); }
        }
        for (int mode=0;mode<2;mode++)
        {
            modes.SelectedIndex=mode;
            grid.CurrentCell=grid.Rows[20].Cells[2];
            grid.FirstDisplayedScrollingRowIndex=17;
            grid.Focus();
            var current=grid.CurrentCell;
            int scroll=grid.FirstDisplayedScrollingRowIndex;
            bool focused=grid.Focused;
            string title=button.Text;
            Stop();
            Check(stops==mode+1 && !page.Busy && button.Enabled && button.Text==title &&
                grid.CurrentCell==current && grid.FirstDisplayedScrollingRowIndex==scroll &&
                (!focused || !form.ContainsFocus || form.ActiveControl==grid),
                "Stopping a draft must keep the selected cell, focus and scroll position");
        }
        install=true;
        Stop();
        Check(stops==3 && !page.Busy && ReferenceEquals(grid.Rows[0].Tag,next.Root),
            "A new assembly installed during cancellation must replace the previous rows");
    }
}
