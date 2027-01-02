using System;
using System.IO;
using System.Linq;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckSheetKeys()
    {
        var product=new ComponentRow { Kind=ComponentKind.Product,Name="Стойка для проб",Marking="ПР.000",FileName="Стойка.a3d" };
        ProductionItem Plate(int mm,string grade,string format="х430х920",double density=7850)
        {
            var row=new ComponentRow { Kind=ComponentKind.Part,Name="Перо",Marking="ПР."+mm,
                FileName="Перо"+mm+".m3d",Sheet=true,Unfold=true,ModelThickness=mm,
                Material="Лист "+mm+format+";"+grade,Amount=new MaterialAmount(.1,.1/density,density) };
            var item=new ProductionItem(row);
            var flat=new CuttingDxf();
            TestOutline(flat,0,0,84,53);
            item.SetLayout(new ExportResult { Preview=flat });
            return item;
        }
        var folder=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"SheetKeys-"+Guid.NewGuid().ToString("N")));
        try
        {
            foreach (bool reverse in new[]{false,true})
            foreach (string grade in new[]{"09Г2С","9Г2С"})
            {
                var pair=new[]{Plate(1,"09Г2С"),Plate(10,grade,"x920×430",7700)};
                if (reverse) Array.Reverse(pair);
                var batch=new ProductionBatch(product);
                batch.Items.AddRange(pair);
                StockChecks.CompareDensities(pair.Select(i=>i.Row));
                batch.CheckDuplicates();
                batch.PlanStock(new ProductionOptions(),default);
                var plan=batch.Plan!;
                Check(pair.All(i=>i.Row.DensityIssue=="" && !i.Issues.Any(s=>s.StartsWith("Совпадает контур реза"))) &&
                    plan.Missed==0 && plan.Sheets==2 && plan.Groups.Count==2 &&
                    plan.Groups.All(g=>g.Pieces==1 && g.Format=="430 × 920" && !g.Material.Contains("920") &&
                        SheetLayoutPreview.FormatText(g,3,true)=="430 × 920 мм   ·   Зазор 3 мм" &&
                        SheetLayoutPreview.FormatText(g,3,false)=="430 × 920 мм   ·   Зазор 3 мм   ·   Отступ 5 мм" &&
                        g.Name==g.Material+" · 430 × 920 мм") && !new SheetEdits(plan).Compatible(0,1),
                    "Gauge and grade must remain distinct for nesting, transfer, duplicates and density");
                var report=new ProductionReports(batch,default);
                var lines=StockWorkbook.Pdo(report,default).Pages.Single().PreviewRows().Where(r=>r[1]=="430 × 920").ToArray();
                Check(lines.Length==2 && lines.All(r=>r[2]=="1") && lines.Any(r=>r[0]=="Лист 1 09Г2С") &&
                    lines.Any(r=>r[0]=="Лист 10 "+grade) && report.Blanks.Count==2,"PDO lost one gauge or repeated the format");
                batch.WritePreview(folder.FullName,plan,default);
                Check(batch.Output.Errors.Count==0 && batch.Output.Files.Count==2 &&
                    batch.Output.Files.All(p=>File.Exists(p) && Path.GetExtension(p)==".dxf"),"Two independent sheet DXFs");
            }
            var thin=Plate(1,"09Г2С","");
            var thick=Plate(10,"9Г2С","");
            var rows=new[]{thin.Row,thick.Row};
            var a=thin.Row.Spec;
            var b=thick.Row.Spec;
            var old=new SheetFormat(a.LegacySheetKey!,430,920);
            var thinOnly=new[]{new SheetFormat(a.StockKey,920,430)};
            var known=Plate(1,"09Г2С");
            Check(a.StockKey!=b.StockKey && old.Key==b.LegacySheetKey &&
                SheetFormat.Missing(rows,thinOnly).Single()==thick.Row &&
                SheetFormat.Missing(rows.Append(known.Row).ToArray(),Array.Empty<SheetFormat>()).Single()==thick.Row &&
                SheetFormat.Missing(rows,new[]{old}).Length==2,"A missing format must not cross a gauge or accept a raw legacy key");
            var missing=StockPlan.Make(new[]{thick},rows.Append(known.Row),new ProductionOptions { Formats=thinOnly },default);
            Check(missing.Missed==1 && missing.Sheets==0 && missing.Notes.Single().MissingSheetFormat,
                "Neither a chosen size nor a model size may be inferred from a different gauge");
            var square=StockPlan.Make(new[]{thick},rows,new ProductionOptions { Formats=new[]{new SheetFormat(b.StockKey,550,550)} },default);
            Check(square.Groups.Single().Name=="Лист 10 9Г2С · 550 × 550 мм" &&
                SheetLayoutPreview.FormatText(square.Groups.Single(),4,true).StartsWith("550 × 550 мм"),"One canonical square format");
            var inferred=SheetFormat.Upgrade(Array.Empty<SheetFormat>(),new[]{known.Row,thick.Row},new[]{thick.Row},
                ask=>new[]{new SheetFormat(ask.Single().Spec.StockKey,620,970)});
            Check(inferred.Single().Key==b.StockKey && inferred.Single().Width==620,"Reconfirm a formerly inferred size");
            var only=new[]{thin.Row};
            Check(SheetFormat.Same(SheetFormat.Upgrade(new[]{old},only,only,null),thinOnly),
                "Preserve an unambiguous verified format");
            Reject(()=>SheetFormat.Upgrade(new[]{old},rows,only,null));
            var alternate=Plate(1,"09Г2С","");
            alternate.Row.Material="Лист 09Г2С 1";
            var aliases=new[]{thin.Row,alternate.Row};
            var conflict=new SheetFormat(alternate.Row.Spec.LegacySheetKey!,780,880);
            Check(alternate.Row.Spec.StockKey==a.StockKey && conflict.Key!=old.Key,"Alternate order of profile and grade");
            Reject(()=>SheetFormat.Upgrade(new[]{old,conflict},aliases,aliases,null));
            Reject(()=>SheetFormat.Upgrade(new[]{conflict,old},aliases,aliases,null));
            var invalid=Plate(1,"09Г2С");
            invalid.Row.ModelThickness=10;
            Check(SheetFormat.Missing(new[]{thin.Row,invalid.Row},Array.Empty<SheetFormat>()).Single()==thin.Row,
                "A model with a gauge mismatch must not supply a format");

            var tree=new AssemblyComposition();
            var root=tree.Add(product);
            foreach (var row in rows) tree.Add(row,root);
            var settings=new ProductionOptions { Formats=new[]{thinOnly[0],new SheetFormat(b.StockKey,610,870)} };
            StockPlan Plan(SheetFormat[] formats) => StockPlan.Make(new[]{thin,thick},tree.Rows,new ProductionOptions { Formats=formats },default);
            string file=Path.Combine(folder.FullName,"Выбор.kdtcut");
            new SheetEdits(Plan(settings.Formats)).Save(file,product);
            var prior=SheetLayoutFile.Read(file);
            prior.Formats=new[]{old,new SheetFormat("",800,995)};
            prior.Write(file);
            var project=SheetLayoutFile.Read(file);
            try
            {
                project.Resolve(tree,_=>null);
                throw new InvalidOperationException("Legacy format cancellation was ignored");
            }
            catch (OperationCanceledException) { }
            Check(!project.FormatsChanged && project.Formats!.Any(f=>f.Key==old.Key),"Cancellation changed the layout");
            project.Resolve(tree,ask=>
            {
                Check(ask.Length==2 && rows.All(ask.Contains),"Reconfirm each conflicting gauge despite a common fallback");
                return settings.Formats;
            });
            var fresh=Plan(project.Formats!);
            SheetEdits.Open(fresh,project,file,default);
            Check(fresh.Edits!.Unsaved && fresh.Sheets==2 && fresh.Groups.All(g=>g.Width==(g.Items.Single()==thin ? 430 : 610)),
                "Reconfirmed formats must remain separate and unsaved until explicit save");
            fresh.Edits.Save(file,product);
            var saved=SheetLayoutFile.Read(file);
            saved.Resolve(tree);
            Check(!saved.FormatsChanged && fresh.Edits.IsSaved && saved.Formats!.Length==3 &&
                SheetFormat.Find(saved.Formats!,a.StockKey)?.Length==920 && SheetFormat.Find(saved.Formats!,b.StockKey)?.Length==870 &&
                SheetFormat.Find(saved.Formats!,"unlisted")?.Length==995,"New keys and common fallback survive reopening");
            var shared=new[]{new SheetFormat("",430,920)};
            saved.Formats=shared;
            saved.Original=new[]{new SheetLayoutFile.Sheet { Width=430,Length=920,
                Blanks=saved.Original.SelectMany(s=>s.Blanks).ToArray() }};
            var safe=Plan(shared);
            Reject(()=>saved.Resolve(tree,_=>throw new InvalidOperationException("A mixed board cannot be repaired with a format")));
            Reject(()=>saved.BindBase(safe,default));
            Check(safe.Sheets==2,"A mixed sheet from an old project cannot replace the current boards");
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
        static string Key(string material)=>new ProductMaterial(material).StockKey;
        const string first="Лист 2,50 ГОСТ 19903-2015 08Х18Н10(AISI 304) ГОСТ 5582-75";
        Check(Key(first)==Key("Лист$d2.5x920x430 ГОСТ 19903-2015;08Х18Н10 (AISI 304) ГОСТ 5582-75$") &&
            Key(first)!=Key(first.Replace("19903","19904")) && Key(first)!=Key(first.Replace("5582","5583")) &&
            Key("Лист 3 А;Б|В")!=Key("Лист 3 А|Б;В") && Key("Лист 3;А Б")!=Key("Лист 3;АБ") &&
            Key("Труба 80х3;15")!=Key("Труба 80х31;5"),"Keep section, finish, standards and material fields distinct");
        Console.WriteLine("PASS: sheet gauges, format inference, legacy layouts, PDO and separate DXF files.");
    }
}
