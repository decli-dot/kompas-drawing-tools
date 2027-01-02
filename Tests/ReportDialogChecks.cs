using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Windows.Forms;
using System.Xml.Linq;
using KompasDrawingTools;

internal static partial class Program
{
    private static void WaitForReport(Func<bool> ready,string message,int seconds=10)
    {
        var watch=Stopwatch.StartNew();
        while(!ready() && watch.Elapsed.TotalSeconds<seconds) { Application.DoEvents();Thread.Sleep(8); }
        Check(ready(),message);
    }

    private static void RunSingleReport(AssemblyPage page,ReportKind kind)
    {
        InspectModal<ReportsDialog>(PageField<CommandButton>(page,"reportsMenu").PerformClick,dialog=>
        {
            Check(dialog.Scope.Count==2 && (kind!=ReportKind.Pdo || dialog.LocationPanel.Linked) &&
                dialog.Destination!=page.ExportFolder,"Only completed parts jobs can change the automatic destination");
            InspectModal<ExportFolderDialog>(dialog.LocationPanel.Choose,folder=>
            {
                Descendants(folder).OfType<TextBox>().Single(t=>t.AccessibleName=="Родительская папка").Text=page.ExportFolder;
                ((Button)folder.AcceptButton!).PerformClick();
            });
            foreach(var box in Descendants(dialog).OfType<OptionCheck>()) box.Checked=box.Text==ReportFile.Caption(kind);
            Check(dialog.Destination==page.ExportFolder && dialog.SelectedFiles.Single().Kind==kind,"Separate report destination");
            ((Button)dialog.AcceptButton!).PerformClick();
            Check(page.Busy && dialog.Progress.Running,"Report did not start");
            WaitForReport(()=>!page.Busy,"Report did not finish",300);
            Check(!dialog.Progress.Running && ((Button)dialog.CancelButton!).Text=="Готово" &&
                Descendants(dialog).OfType<ReportFileList>().Single().Targets.Length==1,"Saved report missing");
        });
        Application.DoEvents();
    }

    private static void CheckReportWarnings()
    {
        var paths=new ProductionBatch(new ComponentRow {Kind=ComponentKind.Product,Name="Стенд"});
        paths.Items.Add(new ProductionItem(new ComponentRow {Kind=ComponentKind.Part,Marking="ТСТ.А/Б/03-01"}));
        const string marking="ТСТ.А/Б/03-01 · 16/13/10 · М12×1,5";
        paths.Output.Warnings.Add(@"Сверка CDW неполная · C:\Пример папки\Данные.cdw · Нет доступа");
        paths.Items[0].Issues.Add(@"Нет связи · \\SAMPLE-SERVER\Папка\Модель.m3d",IssueLevel.Error);
        paths.Items[0].Issues.Add(@"Папка «C:\Раздел · Пример\Внутри» недоступна");
        paths.Items[0].Issues.Add(@"Файл 'D:\Чертежи\План.cdw' не найден");
        paths.Items[0].Issues.Add(@"Не найден C:\Раздел · Группа\Данные.cdw · Повторите проверку");
        paths.Items[0].Issues.Add(marking+" · https://example.invalid/user/test-only?id=42",IssueLevel.Recommendation);
        var printed=ShopPdf.InspectionRows(paths);
        Check(printed[0].Issue.Text=="Сверка CDW неполная · [путь скрыт] · Нет доступа" &&
            printed.Any(p=>p.Row==paths.Items[0].Row && p.Issue.Level==IssueLevel.Error &&
                p.Issue.Text=="Нет связи · [путь скрыт]") &&
            printed.Any(p=>p.Issue.Text=="Папка «[путь скрыт]» недоступна") &&
            printed.Any(p=>p.Issue.Text=="Файл '[путь скрыт]' не найден") &&
            printed.Any(p=>p.Issue.Text=="Не найден [путь скрыт] · Повторите проверку") &&
            printed.Any(p=>p.Issue.Level==IssueLevel.Recommendation && p.Issue.Text==marking+" · [ссылка скрыта]") &&
            paths.Output.Warnings.Single().Contains("Пример папки"),"Printed messages leaked links or changed engineering labels");

        var lost=new ComponentRow {Kind=ComponentKind.Body,Name="Рукав 24х30",Material="Резина",
            SectionName="Материалы",Quantity=3,MissingLink=true};
        var washer=new ComponentRow {Kind=ComponentKind.Part,Name="Шайба 6",Standard=true,Quantity=2,MissingLink=true};
        var unknown=new ComponentRow {Kind=ComponentKind.Part,Name="Втулка",Problem="Неизвестная заготовка"};
        var batch=new ProductionBatch(paths.Product);
        foreach (var row in new[]{lost,washer,unknown}) batch.Items.Add(new ProductionItem(row));
        batch.PlanStock(new ProductionOptions(),default);
        var book=StockWorkbook.Detailed(batch,default);
        string Page(string name)=>string.Join("\n",book.Pages.Single(p=>p.Name==name).PreviewRows().SelectMany(r=>r));
        string overview=Page("Потребность"), supplies=Page("Комплектация"), blanks=Page("Заготовки");
        Check(overview.Contains("Рукав 24х30 · Резина · 3 шт.") && overview.Contains("Шайба 6 · 2 шт.") &&
            overview.Contains("Потеряна связь") && supplies.Contains("Резина") &&
            supplies.Contains("Проверить 3 шт. · потеряна связь") && supplies.Contains("Проверить 2 шт. · потеряна связь"),
            "Lost supplies must be identifiable in the overview and purchase list");
        Check(overview.Contains(unknown.Problem) && blanks.Contains(unknown.Problem) &&
            !blanks.Contains(lost.Name) && !blanks.Contains(washer.Name) &&
            !Page("Трубы").Contains("Вне раскроя") && !Page("Листы").Contains("Вне раскроя"),
            "Do not assign unknown stock or missing supplies to the wrong cutting process");
    }

    private static void CheckReportPackage(string folder)
    {
        CheckReportWarnings();
        var tree=new AssemblyComposition();
        var root=tree.Add(new ComponentRow {Kind=ComponentKind.Product,Name="Стенд",Marking="ТСТ.321",
            FileName=Path.Combine(folder,"Проверка.a3d")});
        var product=tree.Product;
        ComponentRow Part(int n,bool bent) => tree.Add(new ComponentRow
        {
            Kind=ComponentKind.Part,Name="Опора",Marking="ТСТ.321.0"+n,FileName=n+".m3d",Quantity=2,
            Sheet=true,HasBends=bent,Unfold=bent,Material="Лист 2;Ст3сп",Amount=new MaterialAmount(.018,.0001,7850)
        },root).Item;
        var a=Part(1,true);
        var b=Part(2,true);
        var c=Part(3,false);
        var extra=Part(4,true);
        var supply=tree.Add(new ComponentRow {Kind=ComponentKind.Part,SectionName="Материалы",
            Name="Изоляция",Material="Изоляция",Amount=new MaterialAmount(.1,.002,50)},root).Item;
        var rows=new[]{a,b,c,extra,supply}.ToDictionary(r=>r,r=>ExportOptions.None);
        var selected=new HashSet<ComponentRow>{a,b,c};
        var scope=new ReportScope(tree,selected,supply,rows,false);
        var options=ProductionOptions.FromPreferences(null,false);
        var all=new ReportScope(tree,new HashSet<ComponentRow>(),null,rows,false);
        Check(!all.HasSelection && all.Cards.Length==3 && all.Files.Length==7 &&
            scope.Selected.Length==3 && scope.Cards.SequenceEqual(new[]{a,b}) && scope.Material.Single()==supply &&
            scope.Files.Count(f=>f.Excel)==5 && scope.Files.Length==8,"Whole, selected, material and per-position scope");
        var supplies=new ReportScope(tree,new HashSet<ComponentRow>{supply},null,rows,true);
        Check(supplies.Cards.Length==0 && supplies.Selected.Length==0 && supplies.Files.Length==4,
            "Ineligible selection must never export every card");
        Check(ReportScope.FileCount(11)=="11 файлов" && ReportScope.FileCount(22)=="22 файла" &&
            ReportScope.FileCount(101)=="101 файл","File count");
        var dir=ExportFiles.ProductFolder(Path.Combine(folder,"r"),product);
        var manual=ExportFiles.ProductFolder(Path.Combine(folder,"m"),product);
        using var cleanup=new ReportTestFolders(dir,manual);
        var history=new ReportDestinations(null);
        Check(history.Set(product,dir,true) && history.Set(product,manual,false) &&
            !history.Set(product,manual,false),"Remember a separate folder");
        var store=new PreferencesStore(Path.Combine(folder,"reports.json"));
        var prefs=store.Load();
        history.Save(prefs);
        store.Save(prefs);
        history=new ReportDestinations(store.Load());
        Check(history.For(product).Export==dir && history.For(product).Current("")==manual &&
            !File.ReadAllText(Path.Combine(folder,"reports.json")).Contains("Проверка.a3d"),"Personal report settings round trip");
        product.Embodiment++;
        Check(history.For(product).Export==null,"History leaked across embodiments");
        product.Embodiment--;
        bool failed=false;
        try
        {
            history.Set(product,dir,true,change=>
            {
                change(prefs.Copy());
                throw new IOException("Settings unavailable");
            });
        }
        catch(IOException) { failed=true; }
        Check(failed && history.For(product).Export==dir && history.For(product).Manual==manual,
            "Settings failure must keep the prior destination");
        Check(history.Set(product,dir,true,change=>change(prefs)) && history.For(product).Manual==null &&
            new ReportDestinations(prefs).For(product).Current("")==dir,"Retry the same export after a settings failure");
        Check(!history.Set(product,dir,true,_=>throw new Exception("Redundant write")),
            "A saved destination does not require a second write");
        CheckReportSelection(scope,options,dir,manual);
        var targets=ReportTarget.Plan(dir,product,scope.Files,default);
        var pair=ReportTarget.Plan(dir,product,new[]{scope.Files.Last(),scope.Files.Last()},default);
        Check(!Directory.Exists(dir) && pair.Last().Path.EndsWith(" (2).pdf",StringComparison.Ordinal) &&
            targets.All(t=>!t.File.Excel || Path.GetFileName(t.Path)=="ТСТ.321 Стенд — "+t.File.Title+".xlsx"),
            "Planning must be collision-safe, descriptive and side-effect free");

        var deep=ReportTarget.Plan(@"C:\"+new string('x',210),product,scope.Files.Where(f=>f.Excel),default,false);
        Check(deep.All(t=>t.Path.Length<=259 && Path.GetFileName(t.Path).StartsWith("ТСТ.321 Стенд — ",StringComparison.Ordinal)) &&
            deep.Select(t=>t.Path).Distinct().Count()==5,"A deep folder must preserve the product name and designation");

        ProductionBatch Inspect(ReportPackage job)
        {
            var batch=new ProductionBatch(product,tree.Rows);
            foreach(var row in job.Choices.Keys)
            {
                var item=new ProductionItem(row);
                batch.Items.Add(item);
                if(!row.CanDxf) continue;
                var flat=new CuttingDxf();
                flat.Line(0,0,100,0);flat.Line(100,0,100,60);flat.Line(100,60,0,60);flat.Line(0,60,0,0);
                var result=new ExportResult {Preview=flat};
                if(row.HasBends)
                {
                    flat.Bend(50,0,50,60);
                    result.Bends.Add(new KompasAssembly.BendLocation(flat.Geometry.Last().Points,true,90,2,default,default));
                    result.Solid=new PreviewMesh();
                    result.Solid.Points.AddRange(new[]{Vector3.Zero,Vector3.UnitX,Vector3.UnitY});
                    result.Solid.Indices.AddRange(new[]{0,1,2});
                }
                item.SetLayout(result);
            }
            return batch;
        }
        var package=new ReportPackage(scope,scope.Files,options);
        Check(package.Check && package.MeasureStock && package.WithCards && package.Choices.Count==rows.Count,"Combined inspection");
        package.Prepare(Inspect(package),default);
        var interrupted=new ReportPackage(scope,scope.Files.Where(f=>f.Part==null).Take(3).ToArray(),options);
        var incompleteCheck=Inspect(interrupted);
        incompleteCheck.Output.Warnings.Add("Сверка штампов CDW неполная · папка недоступна");
        interrupted.Prepare(incompleteCheck,default);
        var firstIssue=ShopPdf.InspectionRows(incompleteCheck).First();
        Check(firstIssue.Row==null && firstIssue.Issue.Level==IssueLevel.Warning &&
            firstIssue.Issue.Text==interrupted.Output.Warnings.Single(),"Lost general inspection warning");
        string trial=Path.Combine(manual,"session");
        int calls=0;
        try
        {
            interrupted.Write(trial,default,()=>
            {
                if(++calls==2) throw new System.Runtime.InteropServices.COMException("Разрыв сеанса",unchecked((int)0x80010108));
            },(_,_,_)=>{});
            throw new Exception("A lost shared source must stop the remaining reports");
        }
        catch (AssemblySourceException)
        {
            Check(interrupted.Saved.Count==1 && calls==2 &&
                Directory.GetFiles(trial,"*",SearchOption.AllDirectories).Single()==interrupted.Saved[0].Path,
                "Only the first fully checked document may remain");
        }
        finally
        {
            if(Directory.Exists(trial))
            {
                foreach(var savedFile in Directory.GetFiles(trial)) File.Delete(savedFile);
                Directory.Delete(trial);
            }
        }
        var selection=scope.Files.Single(f=>f.Kind==ReportKind.Selected);
        var subset=new ReportPackage(scope,new[]{selection},options);
        Check(subset.Choices.Count==3 && !subset.Choices.ContainsKey(extra),"Selected-only inspection");
        var book=(StockWorkbook.Book)package.Document(selection,default);
        string Body(StockWorkbook.Book x)=>string.Join(" ",x.Pages.SelectMany(p=>p.PreviewRows()).SelectMany(r=>r));
        Check(Body(book).Contains(a.Marking) && !Body(book).Contains(extra.Marking) &&
            Body((StockWorkbook.Book)package.Document(scope.Files.Single(f=>f.Kind==ReportKind.Detailed),default))
                .Contains(extra.Marking),"Independent full and partial bills");
        CheckReportPreviews(package,targets);
        Check(!Directory.Exists(dir),"A preview wrote to disk");
        int verified=0;
        package.Write(dir,default,()=>verified++,(_,_,_)=>{});
        Check(package.Output.Errors.Count==0 && package.Saved.Count==8 && verified==8 &&
            package.Saved.Select(t=>t.Path).SequenceEqual(targets.Select(t=>t.Path)),
            "Incorrect report package · "+string.Join(", ",package.Output.Errors));
        foreach(var target in package.Saved)
        {
            Check(File.Exists(target.Path),"Missing report");
            if(!target.File.Excel)
            {
                using var pdf=File.OpenRead(target.Path);
                Check(pdf.ReadByte()=='%' && pdf.Length>1024,"Empty PDF");
                continue;
            }
            using var archive=ZipFile.OpenRead(target.Path);
            var sheets=archive.Entries.Where(e=>e.FullName.StartsWith("xl/worksheets/sheet",StringComparison.Ordinal)
                && e.FullName.EndsWith(".xml",StringComparison.Ordinal)).ToArray();
            Check(sheets.Length>0,"Missing workbook sheets");
            if(target.File.Kind==ReportKind.Material) Check(sheets.Length==1,"Unexpected tabs in material bill");
            foreach(var worksheet in sheets)
            {
                using var stream=worksheet.Open();
                var xml=XDocument.Load(stream);
                string info=xml.Descendants().Single(n=>n.Name.LocalName=="row" && (string?)n.Attribute("r")=="2").Value;
                Check(info.Contains("Обозначение изделия\n"+product.ExportMarking) &&
                    info.Contains("Наименование изделия\n"+product.DisplayName),"Missing product fields on "+worksheet.FullName);
            }
        }
        Check(ReportTarget.Plan(dir,product,scope.Files,default).All(t=>Path.GetFileNameWithoutExtension(t.Path)
            .EndsWith(" (2)",StringComparison.Ordinal)),"Re-running must not overwrite existing reports");
        var partial=new ReportPackage(scope,new[]{selection,scope.Files.Last()},options);
        partial.Prepare(Inspect(partial),default);
        using var stop=new CancellationTokenSource();
        bool cancelled=false;
        try { partial.Write(manual,stop.Token,()=>{if(partial.Saved.Count==1) stop.Cancel();},(_,_,_)=>{}); }
        catch(OperationCanceledException) { cancelled=true; }
        Check(cancelled && partial.Saved.Count==1 && Directory.GetFiles(manual,"*",SearchOption.AllDirectories).Single()
            ==partial.Saved[0].Path,"Cancel must keep completed files and remove staging files");
        // An incomplete card must be reported without hiding the remaining documents.
        var mixed=new ReportPackage(scope,new[]{scope.Files.Last(),selection},options);
        var incomplete=Inspect(mixed);
        incomplete.Items.Single(i=>i.Row==b).Layout!.Solid=null;
        mixed.Prepare(incomplete,default);
        mixed.Write(manual,default,()=>{},(_,_,_)=>{});
        Check(mixed.Output.Errors.Count==0 && mixed.Output.SkippedCards.Single().Contains(b.Marking) &&
            mixed.Output.Details.Contains("изометрию") && mixed.Saved.Single().File==selection &&
            Directory.GetFiles(manual,"*",SearchOption.AllDirectories).Length==2,"Missing isometry corrupted the rest of the package");
        var blocked=new ReportPackage(scope,new[]{selection},options);
        blocked.Prepare(Inspect(blocked),default);
        string existing=partial.Saved[0].Path;
        long originalLength=new FileInfo(existing).Length;
        blocked.Write(existing,default,()=>{},(_,_,_)=>{});
        Check(blocked.Output.Errors.Count==1 && blocked.Saved.Count==0 && new FileInfo(existing).Length==originalLength,
            "A file in place of a directory must not be overwritten");
        bool changed=false;
        try { blocked.Write(manual,default,()=>throw new AssemblySourceException("Источник изменён"),(_,_,_)=>{}); }
        catch(AssemblySourceException) { changed=true; }
        Check(changed && !blocked.Saved.Any() && Directory.GetFiles(manual,"*",SearchOption.AllDirectories).Length==2,
            "Source change must abort publication and remove temporary files");
        var maps=scope.Files.Where(f=>f.Kind==ReportKind.Cards).ToArray();
        var cards=new ReportPackage(scope,maps,options);
        var inspected=Inspect(cards);
        var sheet=inspected.Items.Single(i=>i.Row==b).Layout!;
        sheet.Bends[0]=new KompasAssembly.BendLocation(sheet.Bends[0].Axis,true,90,null,default,default);
        tree.Flats.Put(b,ExportOptions.None,false,SheetGeometryCache.CopyFlat(sheet));
        var warned=new ReportScope(tree,selected,supply,rows,false);
        Check(warned.MissingRadii.SetEquals(new[]{b}) && warned.Cards.Length==2,
            "A cached issue must warn before generation without excluding a possibly corrected card");
        cards.Prepare(inspected,default);
        bool explained=false;
        try { cards.Document(maps[1],default); }
        catch(UserInputException ex) { explained=ex.Message==ProductionBatch.MissingRadius; }
        Check(explained,"Preview must explain the unavailable bend radius");
        var planned=ReportTarget.Plan(manual,product,maps,default);
        cards.Write(manual,default,()=>{},(_,_,_)=>{});
        Check(cards.Output.Errors.Count==0 && cards.Output.SkippedCards.Single().Contains(b.Marking) &&
            cards.Output.Details.Contains(ProductionBatch.MissingRadius) && cards.Saved.Single().File==maps[0] &&
            File.Exists(planned[0].Path) && !File.Exists(planned[1].Path),"An unknown radius must only skip its own card");
        using(var view=new ReportsDialog(warned,options,manual,Array.Empty<string>(),null){Opacity=0})
        {
            view.Show();
            Application.DoEvents();
            Check(Descendants(view).OfType<Label>().Any(l=>l.Visible && l.Text.Contains(ProductionBatch.MissingRadius)),
                "Missing warning before producing the cards");
            view.Size=view.MinimumSize;
            Application.DoEvents();
            var alert=Descendants(view).OfType<CommandButton>().Single(c=>c.Visible &&
                c.AccessibleName?.StartsWith("Перейти к картам без радиуса") == true);
            Check(view.ClientRectangle.Contains(view.RectangleToClient(alert.RectangleToScreen(alert.ClientRectangle))) &&
                alert.Parent.Parent is TableLayoutPanel { AutoScroll:false } && ((Button)view.AcceptButton!).Text=="Сформировать",
                "The missing-radius alert must stay visible above the report action");
            alert.PerformClick();
            var filesView=Descendants(view).OfType<ReportFileList>().Single();
            WaitForReport(()=>filesView.Targets.Length>0,"Card warning did not open the planned files");
            Check(Descendants(filesView).OfType<DataGridView>().Single().CurrentRow?.Tag is ReportTarget attention &&
                attention.File.Part==b,"Warning must select the affected card");
            ((Button)view.CancelButton!).PerformClick();
            view.BeginJob(false);
            view.Finished(cards,null,null,"");
            Application.DoEvents();
            var list=Descendants(view).OfType<ReportFileList>().Single();
            Check(list.Targets.Length==1 && Descendants(list).OfType<Label>().Any(l=>l.Visible &&
                l.Text.Contains("Готово 1 из 2") && l.Text.Contains(ProductionBatch.MissingRadius)),
                "The result must show saved files only and explain the skipped card");
            view.Close();
        }
        Console.WriteLine("PASS: reports dialog, folder history, preview, five XLSX kinds, PDFs, failures and cancellation.");
    }

    // These two product folders are private children of the current test run.
    private sealed class ReportTestFolders : IDisposable
    {
        private readonly string[] paths;
        internal ReportTestFolders(params string[] paths)
        {
            this.paths=paths;
            Check(!paths.Any(Directory.Exists),"Test folders already exist");
        }

        public void Dispose()
        {
            foreach(var path in paths)
            {
                if(Directory.Exists(path)) Directory.Delete(path,true);
                string parent=Path.GetDirectoryName(path)!;
                if(Directory.Exists(parent)) Directory.Delete(parent);
            }
        }
    }

    private static void CheckReportSelection(ReportScope scope,ProductionOptions options,string dir,string manual)
    {
        using var dialog=new ReportsDialog(scope,options,manual,Array.Empty<string>(),dir) { Opacity=0 };
        dialog.Show();
        Application.DoEvents();
        CommandButton Command(string name)=>Descendants(dialog).OfType<CommandButton>().Single(b=>b.AccessibleName==name);
        Check(dialog.SelectedFiles.Length==5 && !dialog.LocationPanel.Linked &&
            ((Button)dialog.AcceptButton!).Text=="Сформировать 5 файлов","Initial report selection");
        Command("Как у заготовок").PerformClick();
        Check(dialog.LocationPanel.Linked && dialog.Destination==dir,"Return to export folder");
        var large=Command("Формат карт гибов · A3");
        var small=Command("Формат карт гибов · A4");
        bool Chosen(Control b)=>b.AccessibilityObject.Role==AccessibleRole.RadioButton &&
            b.AccessibilityObject.State.HasFlag(AccessibleStates.Checked);
        Check(Chosen(small) && !Chosen(large),"Report format must expose its initial accessible state");
        large.PerformClick();
        Check(Chosen(large) && !Chosen(small),"Changing focus must not be the only indication of format");
        Check(dialog.Draft.A3 && !options.A3,"Changing format must not modify saved settings before confirmation");
        InspectModal<Form>(Command("Разделы отчёта по заготовкам").PerformClick,window=>
        {
            var submit=(Button)window.AcceptButton!;
            Check(submit.Text=="Добавить в комплект","Explain how sections affect document selection");
            Descendants(window).OfType<OptionCheck>().Single(b=>b.Text=="Материалы").Checked=true;
            submit.PerformClick();
        });
        Check(dialog.Draft.Sections.Materials && !options.Sections.Materials && dialog.SelectedFiles.Length==6,
            "Sections and selection must be changed together");
        dialog.Size=dialog.MinimumSize;
        var list=Descendants(dialog).OfType<ReportFileList>().Single();
        var grid=Descendants(list).OfType<ReportGrid>().Single();
        var ui=Thread.CurrentThread;
        bool correctThread=true,folderReady=false;
        grid.RowsAdded+=(_,_)=>correctThread&=Thread.CurrentThread==ui;
        dialog.LocationPanel.AvailabilityChanged+=_=>
        {
            correctThread&=Thread.CurrentThread==ui;
            folderReady=true;
        };
        // Simulate an external host that does not install a WinForms context.
        var context=SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
            dialog.LocationPanel.CheckDestination();
            Command("Список файлов").PerformClick();
        }
        finally { SynchronizationContext.SetSynchronizationContext(context); }
        WaitForReport(()=>folderReady && list.Visible && list.Targets.Length==6 && grid.RowCount>=6,"File list missing");
        Check(correctThread,"Worker tried to update the report window from the wrong thread");
        Check(!Directory.Exists(dir),"File list wrote to disk");
        var many=Enumerable.Range(1,160).Select(i=>new ReportFile(ReportKind.Cards,new ComponentRow
        {
            Kind=ComponentKind.Part,Marking="ТСТ."+i+"-01",
            Name="Кронштейн опорный для крепления направляющей сборочной единицы"
        }));
        var longList=ReportTarget.Plan(dir,scope.Data.Product,many,default,false);
        list.ShowFiles("Список файлов",dir,longList);
        int last=grid.Rows.Count-1;
        grid.CurrentCell=grid.Rows[last].Cells[1];
        grid.FirstDisplayedScrollingRowIndex=last;
        Application.DoEvents();
        var end=grid.Rows[last];
        Check(end.Tag==longList.Last() && end.Displayed && end.Height>grid.Dp(40),"Last wrapped filename is not visible");
        dialog.Width+=dialog.Dp(360);
        Application.DoEvents();
        dialog.Size=dialog.MinimumSize;
        Application.DoEvents();
        Check(grid.CurrentRow==end && end.Displayed,"Resizing hid the selected file");
        ((Button)dialog.CancelButton!).PerformClick();
        Application.DoEvents();
        Check(dialog.Visible && !list.Visible && dialog.SelectedFiles.Length==6 && dialog.Draft.A3,"Back reset report options");
        foreach(var box in Descendants(dialog).OfType<OptionCheck>()) box.Checked=false;
        Check(!((Button)dialog.AcceptButton!).Enabled && !Command("Список файлов").Enabled,"Empty report selection");
        dialog.Close();
    }

    private static void CheckReportPreviews(ReportPackage job,ReportTarget[] targets)
    {
        foreach(var kind in new[]{ReportKind.Pdo,ReportKind.Material,ReportKind.Inspection,ReportKind.Cards})
        {
            var target=targets.First(t=>t.File.Kind==kind);
            using var viewer=new ReportPreviewDialog(job,target,targets,true) { Opacity=0 };
            viewer.Show();
            var controls=Descendants(viewer).ToArray();
            var table=controls.OfType<ReportGrid>().Single();
            var page=controls.OfType<PictureBox>().Single();
            WaitForReport(()=>target.File.Excel ? table.Visible && table.RowCount>0 : page.Visible && page.Image!=null,
                "Empty document preview · "+kind);
            if(kind==ReportKind.Material)
            {
                var sheets=controls.OfType<ComboBox>().Single();
                Check(!sheets.Enabled && sheets.Items.Count==1 && sheets.SelectedIndex==0 &&
                    table.Rows.Cast<DataGridViewRow>().Any(r=>r.Cells[1].Value?.ToString()=="Изоляция"),
                    "Show the chosen material immediately in the single-sheet preview");
            }
            if(kind==ReportKind.Cards)
            {
                var next=controls.OfType<CommandButton>().Single(c=>c.AccessibleName=="Следующий лист");
                Check(next.Enabled,"Missing next bend card");
                var image=page.Image;
                next.PerformClick();
                WaitForReport(()=>page.Visible && page.Image!=null && page.Image!=image,"Next bend card missing");
            }
            viewer.Close();
        }
    }
}
