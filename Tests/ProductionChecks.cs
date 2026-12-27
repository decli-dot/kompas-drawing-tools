using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckExportSettings()
    {
        using var owner=TestWindow(700,650);
        owner.Show();
        using var timer=new System.Windows.Forms.Timer { Interval=20 };
        bool accessible=false;
        timer.Tick+=(_,_)=>
        {
            var dialog=Application.OpenForms.OfType<Form>().FirstOrDefault(f=>f.Text=="Настройки выгрузки");
            if (dialog==null) return;
            timer.Stop();
            var button=dialog.Controls.OfType<CommandButton>().FirstOrDefault(b=>b.Text=="Имена файлов…");
            accessible=dialog.AcceptButton is Button apply && dialog.CancelButton is Button cancel &&
                apply.Right<=cancel.Left && button!=null && button.Visible && button.Enabled && dialog.ClientRectangle.Contains(button.Bounds) &&
                !dialog.Controls.Cast<Control>().Any(c=>c!=button && c.Visible && c.Bounds.IntersectsWith(button.Bounds));
            dialog.DialogResult=DialogResult.Cancel;
        };
        timer.Start();
        ProductionDialog.Settings(owner,new ProductionOptions());
        Check(accessible,"The file naming button must be fully visible and clear of the folder captions");
        CheckNamingDialog(owner);
        Console.WriteLine("PASS: file naming button, DXF aliases, preview, validation, reset and cancel.");
    }

    private static void CheckNamingDialog(Form owner)
    {
        ExportNaming Edit(ExportNaming current,bool cancel)
        {
            using var timer=new System.Windows.Forms.Timer { Interval=30 };
            Exception? problem=null;
            timer.Tick+=(_,_)=>
            {
                var dialog=Application.OpenForms.OfType<Form>().FirstOrDefault(f=>f.Text=="Имена файлов DXF, FRW и IGES");
                if (dialog==null) return;
                timer.Stop();
                try
                {
                    var toggle=dialog.Controls.OfType<OptionCheck>().Single();
                    var fields=Descendants(dialog).OfType<TextBox>().Where(t=>t.AccessibleName?.StartsWith("Сокращение для ")==true).ToArray();
                    var sample=dialog.Controls.OfType<TextBox>().Single(t=>t.AccessibleName=="Примеры имён файлов");
                    var apply=(Button)dialog.AcceptButton!;
                    var back=(Button)dialog.CancelButton!;
                    var reset=dialog.Controls.OfType<CommandButton>().Single(b=>b.Text=="По умолчанию");
                    Check(fields.Length==3 && fields.All(f=>f.Enabled==current.ShortDxf) &&
                        toggle.Checked==current.ShortDxf && apply.Right<=back.Left && reset.Right<=apply.Left &&
                        sample.Bottom<apply.Top && dialog.Controls.Cast<Control>().Where(c=>c.Visible).All(c=>
                            dialog.ClientRectangle.Contains(c.Bounds) && !dialog.Controls.Cast<Control>().Any(b=>
                                b!=c && b.Visible && b.Bounds.IntersectsWith(c.Bounds))),
                        "Naming dialog bounds, controls and enabled state");
                    var stainless=fields.Single(t=>t.AccessibleName!.Contains("08Х18Н10"));
                    if (cancel)
                    {
                        Check(stainless.Text=="inox" && sample.Text.Contains("inox"),"Saved alias on reopen");
                        reset.PerformClick();
                        Check(!toggle.Checked && !stainless.Enabled && stainless.Text=="нерж" &&
                            sample.Text.Contains("08Х18Н10") && apply.Enabled,"Reset naming settings");
                        back.PerformClick();
                        return;
                    }
                    typeof(CheckBox).GetMethod("OnClick",BindingFlags.Instance|BindingFlags.NonPublic)!
                        .Invoke(toggle,new object[]{EventArgs.Empty});
                    Check(fields.All(f=>f.Enabled) && sample.Text.Contains("нерж") && sample.Text.Contains("черняга") &&
                        sample.Text.Contains("чечевица") && sample.Lines.Last().Contains("Ст3") &&
                        sample.Lines.Last().EndsWith(".igs"),"Live preview for three DXF classes and original IGES");
                    stainless.Text=new string('А',500);
                    Check(sample.ScrollBars==ScrollBars.Vertical,"Allow long previews to scroll");
                    stainless.Text="каталог/имя";
                    Check(!apply.Enabled && sample.TextLength==0,"Invalid alias may not introduce a path");
                    stainless.Text="inox";
                    Check(apply.Enabled && sample.Text.Contains("inox") && sample.ScrollBars==ScrollBars.None,
                        "Recover valid preview without an idle scrollbar");
                    apply.PerformClick();
                }
                catch (Exception ex) { problem=ex;dialog.DialogResult=DialogResult.Cancel; }
            };
            timer.Start();
            var result=ProductionDialog.EditNaming(owner,current,new ProductionOptions());
            if (problem!=null) throw problem;
            return result;
        }
        var first=Edit(ExportNaming.Default,false);
        Check(first.ShortDxf && first.Aliases.Stainless=="inox" && Edit(first,true)==first,
            "Cancel discards draft aliases");
    }

    private static void CheckMirrorReview(ComponentRow product, ComponentRow part)
    {
        var flat = new CuttingDxf();
        flat.Line(0,0,100,0);
        flat.Line(100,0,100,50);
        flat.Line(100,50,0,50);
        flat.Line(0,50,0,0);
        ProductionItem Sheet(bool left)
        {
            var row = part.ForBranch(2);
            if (left) row.Marking += "-01";
            row.Amount = new MaterialAmount(1,null);
            row.Occurrence = new PartOccurrence(row.ExportMarking,left,!left);
            // The A3D has index zero on both sides. Only the M3D confirms the selected child.
            var actual = new ExportResult { Preview=flat, VerifiedEmbodiment=(left ? 1 : 0,left) };
            return new ProductionItem(row) { Geometry="shared", Layout=SheetGeometryCache.CopyFlat(actual) };
        }
        ProductionBatch Review(params ProductionItem[] items)
        {
            var batch = new ProductionBatch(product);
            batch.Items.AddRange(items);
            batch.CheckDuplicates();
            return batch;
        }
        foreach (bool sameMesh in new[]{true,false})
        {
            var basis = Sheet(false);
            var child = Sheet(true);
            if (!sameMesh) child.Geometry = "other";
            child.Issues.Add("Формат листа",IssueLevel.Recommendation);
            var batch = Review(basis,child);
            var counts = new ReviewCounts(batch.Review().SelectMany(i=>i.Issues));
            Check(counts.Errors==0 && counts.Warnings==0 && counts.Recommendations==1,
                "A verified pair must not generate mirror, contour or generic duplicate warnings");
            var extra = Sheet(true);
            extra.Row.Marking = "ДРУГАЯ.999";
            extra.Row.FileName = "another.m3d";
            Review(basis,child,extra);
            Check(basis.Issues.Single().Contains(extra.Row.Marking) && !basis.Issues.Single().Contains(child.Row.Marking),
                "The mirror exception must not hide a duplicate in another file");
        }
        foreach (Action<ExportResult> weaken in new Action<ExportResult>[] {
            r=>r.VerifiedEmbodiment=null, r=>r.VerifiedEmbodiment=(0,true), r=>r.FromPreviewStore=true,
            r=>r.Preview=new CuttingDxf(), r=>{ r.Preview=new CuttingDxf(); r.Preview.Line(0,0,5,0); },
            r=>r.Errors.Add("Ошибка выгрузки") })
        {
            var child = Sheet(true);
            child.Layout!.Notes.Add("Зеркальное исполнение подтверждено.");
            weaken(child.Layout);
            var batch = Review(Sheet(false),child);
            Check(batch.Items.All(i=>i.Issues.Count==1 && i.Issues.Ordered()[0] is { Level: IssueLevel.Warning } warning &&
                    warning.Text.Contains("Зеркальное размещение")),
                "An unverified mirror must still require review, even with a text note");
        }
        foreach (var failure in new UserInputException[] { new UnresolvedMirrorException("Исполнение не определено"),
            new UserInputException("Не удалось подтвердить геометрию") })
        {
            var child = Sheet(true);
            child.Layout = null;
            child.RecordInspectionFailure(failure);
            var issue = Review(Sheet(false),child).Review().SelectMany(i=>i.Issues).Single();
            Check(issue.Text==failure.Message &&
                issue.Level==(failure is UnresolvedMirrorException ? IssueLevel.Warning : IssueLevel.Error),
                "Report an unresolved mirror or a geometry failure once, on the affected position");
        }
        Console.WriteLine("PASS: confirmed mirror embodiments, uncertain selection and geometry failures.");
    }

    private static void CheckProductionModel(string folder)
    {
        CheckExportSettings();
        CheckStockPlan(folder);
        CheckFabrication(folder);
        CheckBlankReport(folder);
        CheckReportView(folder);
        CheckManufacturing(folder);
        CheckOrderOptions(folder);
        var flat = new CuttingDxf();
        void Rect(double x,double y,double w,double h)
        {
            flat.Line(x,y,x+w,y);
            flat.Line(x+w,y+h,x+w,y);
            flat.Line(x,y+h,x+w,y+h);
            flat.Line(x,y,x,y+h);
        }
        Rect(0,0,100,50);
        Rect(10,10,20,10);
        flat.Spline(new[]{45d,5,55,7},new[]{1d,1},new[]{0d,0,1,1},marking:true);
        Check(!FlatArea.MarkIntersects(flat),"Clear mark");
        flat.Bend(50,0,50,50);
        Check(FlatArea.MarkIntersects(flat) && Math.Abs((FlatArea.Measure(flat)??0)-.0048)<1e-10,
            "Net area, reversed segments, marking on bend");
        flat.Line(30,8,38,8);
        Check(!FlatArea.Measure(flat).HasValue,"Open contour reported an area");
        // Aligned holes straddling y=0 must all subtract from the area.
        flat = new CuttingDxf();
        Rect(-590,-25,1180,50);
        for (int k=-3;k<=3;k++) flat.Circle(180*k,k*1e-16,2.5);
        Check(Math.Abs((FlatArea.Measure(flat)??0)*1e6-(59000-7*Math.PI*6.25))<1e-6,"Aligned holes");
        flat = new CuttingDxf();
        flat.Arc(2,3,10,270,90,false);
        flat.Line(2,-7,2,13);
        Check(Math.Abs((FlatArea.Measure(flat)??0)*1e6-50*Math.PI)<1e-6,"Reversed arc crossing zero");

        var mesh = new PreviewMesh();
        mesh.Points.AddRange(new[]{Vector3.Zero,Vector3.UnitX,Vector3.UnitY});
        mesh.Indices.AddRange(new[]{0,1,2});
        var copy = new PreviewMesh();
        copy.Points.AddRange(mesh.Points.Select(p=>p+Vector3.One));
        copy.Indices.AddRange(new[]{2,1,0});
        Check(mesh.Signature()==copy.Signature(),"Face ordering or translation changed geometry");
        copy.Points[0]+=Vector3.UnitZ;
        mesh.HighlightDifference(copy);
        Check(mesh.Signature()!=copy.Signature() && mesh.ChangedTriangles!.Contains(0),"Missed changed triangle");

        var tree = new AssemblyComposition();
        var top = tree.Add(new ComponentRow {Kind=ComponentKind.Product, Marking="ТСТ.100", Name="Узел"});
        var local = tree.Add(new ComponentRow {Kind=ComponentKind.Part, Name="Гайка", Standard=true,
            FileName=@"локальный\<Гайка>|1",Problem="Локальный компонент"},top).Item;
        Check(!new ProductionItem(local).Issues.Any(),"Library item requires a drawing");
        ComponentRow Part(string code) => tree.Add(new ComponentRow {Kind=ComponentKind.Part, Name="Лист",
            Marking=code, Sheet=true, Unfold=true, FileName=code+".m3d", Material="Лист 3 ГОСТ 19903-2015;Ст3 ГОСТ 380-2005"},top).Item;
        var one = Part("ТСТ.101");
        var two = Part("ТСТ.102");
        var three = Part("ТСТ.103");
        var batch = new ProductionBatch(tree.Product);
        batch.Items.Add(new ProductionItem(one){Geometry="a"});
        batch.Items.Add(new ProductionItem(two){Geometry="a"});
        batch.Items.Add(new ProductionItem(new ComponentRow { Kind=ComponentKind.Part, Marking=one.Marking }){Geometry="b"});
        batch.CheckDuplicates();
        Check(batch.Items[0].Issues.Any(s=>s.Contains("разная геометрия")) &&
            batch.Items[0].Issues.Any(s=>s.Contains("Совпадает геометрия")) &&
            batch.Items[0].Issues.Ordered().First().Level==IssueLevel.Error &&
            batch.Items[0].Issues.Ordered().Single(i=>i.Text.Contains("Совпадает геометрия")).Level==IssueLevel.Warning,
            "Conflicting codes are errors, a shared shape needs review");
        CheckMirrorReview(tree.Product,one);
        var mirrors = new ProductionBatch(tree.Product);
        foreach (bool left in new[] { false, true })
        {
            var r = one.ForBranch(1);
            if (left) r.Marking += "-01";
            r.Occurrence = new PartOccurrence(r.ExportMarking, left);
            mirrors.Items.Add(new ProductionItem(r) { Geometry = "identical local mesh" });
        }
        mirrors.CheckDuplicates();
        Check(mirrors.Items.All(i => i.Issues.Any(s => s.Contains("Зеркальное размещение")) &&
            !i.Issues.Any(s => s.Contains("Совпадает геометрия")) &&
            i.Issues.Ordered().Single(x=>x.Text.Contains("Зеркальное размещение")).Level==IssueLevel.Warning),
            "Mirror without a readable flat contour");
        var placements = new ProductionBatch(tree.Product);
        foreach (bool left in new[]{false,true})
        {
            var r = one.ForBranch(1);
            r.Occurrence = new PartOccurrence(r.ExportMarking,left,true);
            placements.Items.Add(new ProductionItem(r) { Geometry="identical local mesh" });
        }
        placements.CheckDuplicates();
        Check(placements.Items.All(item=>!item.Issues.Any(text=>text.Contains("Зеркаль") || text.Contains("Совпадает"))),
            "Unchanged uncoded placements must not generate a duplicate or mirror warning");
        foreach (bool reflectedFirst in new[]{false,true})
        {
            var mixed = new ProductionBatch(tree.Product);
            var original = one.ForBranch(4);
            original.Occurrence = new PartOccurrence(original.ExportMarking,reflectedFirst,true);
            var distinct = original.ForBranch(2);
            distinct.Marking += "-01";
            distinct.Occurrence = new PartOccurrence(distinct.ExportMarking,true);
            foreach (var row in new[]{original,distinct})
                mixed.Items.Add(new ProductionItem(row) { Geometry="identical local mesh" });
            mixed.CheckDuplicates();
            Check(mixed.Items.All(i=>i.Issues.Any(s=>s.Contains("Зеркальное размещение"))),
                "The first placement must not mask a separate mirrored designation");
        }
        var nested = new ProductionOptions {Levels=new[]{1,3,1}};
        Check(one.CanDxf && nested.Folder(folder,one)==Path.Combine(folder,"DXF",one.Spec.Stock),"Repeated folder level");
        var flags = new Dictionary<ComponentRow,ExportOptions> { [one]=ExportOptions.Mark };
        var version = AssemblyVersion.Capture(tree,r=>r.ExportMarking,flags);
        var output = new ExportResult();
        AssemblyVersion previous;
        try
        {
            version.Save(folder,output);
            previous = AssemblyVersion.Open(AssemblyVersion.Latest(folder)!);
        }
        finally
        {
            foreach (string file in output.Files) File.Delete(file);
            string dir = AssemblyVersion.DirectoryName(folder);
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
        Check(!version.Compare(previous).Any() && !output.Errors.Any(),"Version round trip");
        previous.Items.Single(i=>i.Code==one.Marking).Quantity++;
        previous.Items.Single(i=>i.Code==two.Marking).Geometry = "old";
        previous.Items.RemoveAll(i=>i.Code==three.Marking);
        previous.Items.Add(new AssemblyVersion.Entry{Id="old",Code="ТСТ.099",Quantity=1});
        var changes = version.Compare(previous);
        Check(changes.Count==4 && changes.Any(c=>c.Type==AssemblyVersion.Kind.Added && c.Entry.Current==three) &&
            changes.Any(c=>c.Type==AssemblyVersion.Kind.Removed && c.Entry.Current==null) &&
            changes.Any(c=>c.Type==AssemblyVersion.Kind.Quantity && c.Entry.Current==one) &&
            changes.Any(c=>c.Type==AssemblyVersion.Kind.Geometry && c.Entry.Current==two),"Comparing revisions");
        previous.Items.Single(i=>i.Code==two.Marking).Geometry="";
        Check(version.Compare(previous).Any(c=>c.Type==AssemblyVersion.Kind.Unknown),"Unavailable geometry");
        previous.Product="Другое изделие";
        Reject(()=>version.Compare(previous));
        CheckVersionMatches();
        CheckComparisonWindow();
    }

    private static void CheckVersionMatches()
    {
        AssemblyVersion.Entry Part(string code, int quantity = 1, string id = "example.m3d") =>
            new() { Id = id, Code = code, Name = "Образец", Quantity = quantity, Geometry = "shape", Cutting = true };

        var previous = new AssemblyVersion { Items = { Part("A") } };
        var added = Part("B");
        var current = new AssemblyVersion { Items = { added, Part("A") } };
        var changes = current.Compare(previous);
        Check(changes.Count == 1 && changes[0].Entry == added && changes[0].Type == AssemblyVersion.Kind.Added,
            "A new part stole the unchanged match from a file of the same name");
        current.Items[1].Quantity = 3;
        changes = current.Compare(previous);
        Check(changes.Count == 2 && changes[0].Type == AssemblyVersion.Kind.Added &&
            changes[1].Type == AssemblyVersion.Kind.Quantity && changes[1].Entry == current.Items[1],
            "Reserve matching designations before matching by name");

        previous.Items.Add(Part("A", 3));
        current.Items = new() { Part("A", 3), Part("A") };
        Check(current.Compare(previous).Count == 0, "Reordering like-named files changed their quantities");
        current.Items[1].Quantity = 2;
        changes = current.Compare(previous);
        Check(changes.Count == 1 && changes[0].Entry == current.Items[1] && changes[0].Type == AssemblyVersion.Kind.Quantity,
            "A single change among like-named files");
        current.Items = new() { Part("A", id: "copy.m3d") };
        changes = current.Compare(previous);
        Check(changes.Count == 3 && changes[0].Type == AssemblyVersion.Kind.Added &&
            changes.Skip(1).Select(c => c.Entry).SequenceEqual(previous.Items),
            "An ambiguous file rename must not suppress changes or reorder removals");
        previous.Items.RemoveAt(0);
        changes = current.Compare(previous);
        Check(changes.Count == 1 && changes[0].Type == AssemblyVersion.Kind.Quantity,
            "Unique designation follows a renamed file");
        previous.Items[0].Code = current.Items[0].Code = "";
        Check(current.Compare(previous).Count == 2, "An empty designation cannot match unrelated files");
        current.Items[0].Id = previous.Items[0].Id;
        current.Items[0].Code = "B";
        changes = current.Compare(previous);
        Check(changes.Count == 1 && changes[0].Details.Contains("Обозначение"), "Revised designation of a known part");
        try
        {
            current.Compare(previous, new CancellationToken(true));
            throw new Exception("Cancelled comparison produced changes");
        }
        catch (OperationCanceledException) { }
        Console.WriteLine("PASS: Version matches, duplicate names, file renames and cancellation");
    }

    private static void CheckComparisonWindow()
    {
        var version = new AssemblyVersion { Product = "Образец & стенд", Created = "01.01.2026" };
        var changes = Enumerable.Range(1, 160).Select(i => new AssemblyVersion.Change(
            (AssemblyVersion.Kind)(i % 6), new AssemblyVersion.Entry { Code = "УЧ." + i, Name = "Образец" },
            i == 117 ? string.Join(" · ", Enumerable.Repeat("Изменены параметры выгрузки", 6)) : "Проверить позицию")).ToList();
        using var dialog = ProductionDialog.Comparison(version, changes, 1);
        dialog.Opacity = 0;
        dialog.Show();
        var grid = dialog.Controls.OfType<WorkshopGrid>().Single();
        var buttons = dialog.Controls.OfType<CommandButton>().OrderBy(button => button.Left).ToArray();
        Check(grid.ReadOnly && !grid.EnableHeadersVisualStyles && grid.Rows.Count == changes.Count &&
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor == InterfaceStyle.Subtle &&
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor == InterfaceStyle.Ink &&
            grid.DefaultCellStyle.SelectionForeColor == InterfaceStyle.SelectedInk &&
            grid.Rows.Cast<DataGridViewRow>().All(row => row.Cells["type"].Value.Equals(changes[row.Index].Label)) &&
            buttons.Length == 3 && buttons[0].Enabled && buttons[0].DialogResult == DialogResult.Yes &&
            dialog.CancelButton == buttons[2] && dialog.AcceptButton == null &&
            buttons.All(button => dialog.ClientRectangle.Contains(button.Bounds)),
            "Comparison grid, change types, buttons and safe default");
        grid.FirstDisplayedScrollingRowIndex = 116;
        Application.DoEvents();
        var row = grid.Rows[116];
        Check(row.Displayed && row.Height >= row.GetPreferredHeight(116, DataGridViewAutoSizeRowMode.AllCellsExceptHeader, true),
            "Long comparison details were clipped after scrolling");
        buttons[2].PerformClick();
        Check(dialog.DialogResult == DialogResult.Cancel, "Closing the comparison must not export");
        using var empty = ProductionDialog.Comparison(version, new List<AssemblyVersion.Change>(), 0);
        Check(!empty.Controls.OfType<CommandButton>().Single(b => b.DialogResult == DialogResult.Yes).Enabled,
            "Empty comparison offered to export changes");
        Console.WriteLine("PASS: Comparison layout, wrapped rows, readable labels and safe default");
    }

    // An optional in-memory test format for materials with no unambiguous size.
    // Keep model dimensions and the normal single-format inference under test.
    private static SheetFormat[] CadSheetFormats(AssemblyComposition data)
    {
        var input = Environment.GetEnvironmentVariable("KDT_TEST_SHEET");
        if (string.IsNullOrWhiteSpace(input)) return Array.Empty<SheetFormat>();
        var size = input!.Split('x');
        if (size.Length != 2 || !int.TryParse(size[0], out int w) || !int.TryParse(size[1], out int h) ||
            !SheetFormat.Valid(new[] { new SheetFormat("", w, h) }))
            throw new ArgumentException("Expected KDT_TEST_SHEET in millimetres, e.g. 1500x3000");
        var formats = data.Rows.Where(r => r.IsItem && r.Spec.Sheet)
            .GroupBy(r => r.Spec.StockKey)
            .Where(g => g.Any(r => r.CanDxf && !r.Spec.SheetSize.HasValue) &&
                g.Where(r => r.Spec.SheetSize.HasValue).Select(r => r.Spec.SheetSize).Distinct().Count() != 1)
            .Select(g => new SheetFormat(g.Key, w, h)).ToArray();
        Console.WriteLine($"Test sheet {w} x {h} mm for {formats.Length} material groups without a unique format.");
        return formats;
    }

    private static void CheckProductionCad(string dir, KompasAssembly engine, AssemblyComposition data)
    {
        var choices = data.Rows.Skip(1).ToDictionary(i=>i, i=>i.AvailableOptions);
        var all = engine.InspectProduct(data,choices,true,true,default,Console.WriteLine);
        foreach (var i in all.Items)
        {
            Console.WriteLine($"Check {i.Row.Description} · {i.Size} · kg={i.Row.Amount.Kg} area={i.Area} {string.Join(", ",i.Issues)}");
        }
        var options = new ProductionOptions { Workbook=true, Cards=true,Report=true, Formats=CadSheetFormats(data) };
        all.WriteDocuments(dir,options,default);
        Check(!all.Output.Errors.Any(),string.Join("\n",all.Output.Errors));
        var plan = all.Plan!;
        Check(plan.Sheets>0 && plan.Bars>0 && plan.Missed==0 &&
            plan.Groups.Sum(g=>g.Pieces)==data.Rows.Where(r=>r.CanDxf || r.CanIges).Sum(r=>r.Quantity),
            "Stock plan did not cover the product");
        Console.WriteLine(plan.Details);
        var withCutouts=StockPlan.Make(all.Items,data.Rows,new ProductionOptions { UseCutouts=true, Formats=options.Formats },default);
        Check(plan.Nested==0 && withCutouts.Nested>0 && withCutouts.Missed==0 &&
            withCutouts.Sheets<=plan.Sheets && withCutouts.Bars==plan.Bars &&
            withCutouts.Groups.Sum(g=>g.Pieces)==plan.Groups.Sum(g=>g.Pieces),"Cutout nesting changed product coverage");
        Console.WriteLine("PASS: "+withCutouts.Summary);
        int axes = all.Items.Sum(i => i.Layout?.Bends.Count ?? 0);
        int bent = all.Items.Count(i => i.Layout?.Bends.Count > 0);
        Check(bent > 0 && all.Output.Files.Count == bent+2, "Not all output files exist");
        // The issue filter below needs a clean sheet as a negative control.
        var sample = all.Items.Where(i => i.Layout?.Bends.Count > 0 && i.Row.CanDxf &&
                i.Issues.Count == 0 && i.Row.Warning.Length == 0 && i.Row.PreviewProblem.Length == 0)
            .OrderBy(i => i.Row.Quantity).ThenBy(i => i.Area ?? double.MaxValue).First();
        ShopPdf.Card(Path.Combine(dir,"A3.pdf"),sample,data.Product,true);
        var a = AssemblyVersion.Capture(data,row => all.Items.First(i=>i.Row==row).Geometry,choices);
        a.Save(dir,all.Output);
        var prior = AssemblyVersion.Open(AssemblyVersion.Latest(dir)!);
        var b = engine.Snapshot(data,choices,default,_=>{});
        var different = b.Compare(prior);
        foreach(var c in different) Console.WriteLine("Diff " + c.Label+" "+c.Entry.Code);
        Check(different.Count == 0,"Identical assembly changed");
        // Simulate an earlier order, never edit the source CAD files.
        var plate = b.Items.Single(e => e.Current == sample.Row);
        var round = b.Items.First(e=>e.Current!.CanIges && e.Current.RoundPart);
        prior.Items.Single(e=>e.Id==plate.Id && e.Code==plate.Code).Quantity++;
        prior.Items.Single(e=>e.Id==round.Id && e.Code==round.Code).Geometry = "previous";
        prior.Items.Add(new AssemblyVersion.Entry { Id="deleted", Code="removed", Quantity=1, Cutting=true });
        var changed = b.Compare(prior);
        var subset = changed.Where(c=>c.Entry.Cutting && c.Entry.Current!=null).Select(c=>c.Entry.Current!).Distinct().ToArray();
        Check(changed.Count == 3 && subset.Length == 2 && subset.Contains(plate.Current!) && subset.Contains(round.Current!), "Incorrect delta");
        options.Levels = new[]{1,2,3};
        void ExportSet(string root, ComponentRow[] rows)
        {
            var selection = rows.Select(row=>new ExportChoice(row,row.CanIges,row.CanDxf,choices[row])).ToArray();
            var files = new List<string>();
            engine.Export(data,selection,root,default,(choice,result)=>
            {
                Check(!result.Errors.Any() && result.Files.Count>0,choice.Row.Description+" "+string.Join(", ",result.Errors));
                Check(result.Files.All(f=>File.Exists(f) && Path.GetDirectoryName(f)==options.Folder(root,choice.Row)), "Output directory");
                files.AddRange(result.Files);
            },options);
            Check(files.Count == rows.Sum(r=>r.CanDxf?2:1),"Incorrect output count");
            Console.WriteLine($"PASS: {files.Count} files for {rows.Length} rows in {root}");
        }
        ExportSet(Path.Combine(dir,"delta"),subset);
        var pipe = data.Rows.FirstOrDefault(i=>i.AvailableOptions == ExportOptions.Tube);
        if(pipe != null)
        {
            foreach(var option in new[]{ExportOptions.None,ExportOptions.RemoveChamfers,ExportOptions.RemoveThreads,ExportOptions.Tube})
            {
                var tube = engine.PreviewTube(data,pipe,option);
                Check(tube.Solid!=null && (option==0 || tube.Changes?.ChangedTriangles?.Count>0),"Missing tube geometry or differences");
                foreach(var mesh in new[]{tube.Solid,tube.Changes}.Where(m=>m!=null))
                {
                    var view = MeshRenderer.InitialView(mesh!);
                    var (pivot,span) = MeshRenderer.Fit(mesh!,view);
                    using var image = MeshRenderer.Draw(mesh!,new Size(300,300),view,pivot,span,default,1,Color.White,false);
                    image.Save(Path.Combine(dir,"pipe-"+(int)option+"-"+(mesh==tube.Solid?"after":"diff")+".png"));
                }
            }
        }
        ExportSet(dir,choices.Keys.Where(r=>r.CanDxf||r.CanIges).ToArray());
        CheckProductionForm(Path.Combine(dir,"ui"),data,plate.Current!,round.Current!);
        Console.WriteLine($"PASS: {bent} bend maps, {axes} bends, workbook, PDF, snapshot and IGES preview.");
    }

    private static void CheckProductionForm(string folder,AssemblyComposition data,ComponentRow sheet,ComponentRow tube,
        bool stockOnly=false,bool fullOnly=false)
    {
        using var form = TestWindow(1500,755);
        var tabs = new TabControl { Dock=DockStyle.Fill };
        var page = new AssemblyPage();
        form.Controls.Add(tabs);
        tabs.TabPages.Add(page);
        form.Show();
        page.Display(data);
        var controls = Descendants(page).ToArray();
        var grid = controls.OfType<AssemblyGrid>().Single();
        var path = controls.OfType<TextBox>().Single(t=>t.AccessibleName=="Папка выгрузки");
        path.Text = folder;
        controls.OfType<ComboBox>().Single(c=>c.AccessibleName=="Вид таблицы").SelectedIndex=1;
        var preview = controls.OfType<AssemblyPreview>().Single();
        DataGridViewRow Find(ComponentRow item) => grid.Rows.Cast<DataGridViewRow>().Single(r=>((ComponentNode)r.Tag).Item==item);
        void RunCommand(string caption, bool inMenu=false)
        {
            if (caption == "Проверить изделие") ClickAssemblyCommand(page,"inspect",caption);
            else if (caption.StartsWith("Выгрузить всё",StringComparison.Ordinal))
                ClickAssemblyCommand(page,"exportMenu",caption);
            else if (inMenu) ClickAssemblyCommand(page,
                caption.StartsWith("Отчёт",StringComparison.Ordinal) ? "reportsMenu" : "productionMenu",caption);
            else controls.OfType<CommandButton>().Single(c=>c.Text==caption).PerformClick();
            Check(page.Busy,"Did not start "+caption);
            var watch = Stopwatch.StartNew();
            while ((page.Busy || page.Measuring) && watch.Elapsed.TotalSeconds < 240)
            {
                Application.DoEvents();
                Thread.Sleep(15);
            }
            Check(!page.Busy && !page.Measuring,"Timed out "+caption);
            Application.DoEvents();
            var status=(Label)typeof(AssemblyPage).GetField("status",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(page)!;
            Console.WriteLine(caption+" · "+status.Text);
        }
        var timer = Stopwatch.StartNew();
        if (!stockOnly)
        {
            Find(tube).Cells["threads"].Value=true;
            RunCommand("Проверить изделие");
            var only = PageField<OptionCheck>(page,"onlyIssues");
            only.Checked=true;
            Application.DoEvents();
            var issues = grid.Rows.Cast<DataGridViewRow>().Where(r=>r.Visible).ToArray();
            Check(issues.Contains(Find(tube)) && !issues.Contains(Find(sheet)) &&
                ((string)Find(tube).Cells["result"].Value).Contains("Габариты изменились"),"Check and issue filter");
            timer.Restart();
            while (!preview.Ready && timer.Elapsed.TotalSeconds < 15) { Application.DoEvents(); Thread.Sleep(15); }
            using (var screenshot = new Bitmap(page.Width,page.Height))
            {
                page.DrawToBitmap(screenshot,page.ClientRectangle);
                screenshot.Save(Path.Combine(Path.GetDirectoryName(folder)!,"review.png"));
            }
            only.Checked=false;
            Find(tube).Cells["threads"].Value=false;
            Console.WriteLine($"PASS: {issues.Length} rows in the issue filter.");
        }
        Find(sheet).Cells[0].Value=true;
        Find(tube).Cells[0].Value=true;
        var settings = PageField<ProductionOptions>(page, "production");
        settings.Formats = CadSheetFormats(data);
        Check(!settings.SheetDxf,"Combined layout DXF must be opt-in");
        if (!fullOnly)
        {
            Find(sheet).Cells["angles"].Value=true;
            Find(sheet).Cells["marking"].Value=true;
            path.Text=Path.Combine(folder,"layout-only");
            RunCommand("Раскрой листов · DXF · выбрано 2",true);
            Check(Directory.GetFiles(path.Text,"*",SearchOption.AllDirectories).Length==1 &&
                Directory.GetFiles(Path.Combine(path.Text,"Раскрой DXF (выбор)"),"*.dxf").Length==1,
                "Separate layout command must include only selected sheets");
            path.Text=Path.Combine(folder,"selected");
            settings.SheetDxf=true;
            settings.Levels = new[]{2,1,3};
            settings.Workbook=settings.Report=settings.Cards=true;
            RunCommand("Выгрузить выбранное (2)");
            Check(Directory.GetFiles(path.Text,"*.xlsx").Length==1 && Directory.GetFiles(path.Text,"*.pdf",SearchOption.AllDirectories).Length==2 &&
                Directory.GetFiles(settings.Folder(path.Text,sheet),"*.dxf").Length==1 &&
                Directory.GetFiles(Path.Combine(path.Text,"Раскрой DXF (выбор)"),"*.dxf").Length==1 &&
                Directory.GetFiles(settings.Folder(path.Text,tube),"*.igs").Length==1 &&
                AssemblyVersion.Latest(path.Text)==null,"Selected export and production documents");
            Console.WriteLine("PASS: selected output, automatic documents, no partial snapshot.");
            Find(sheet).Cells["angles"].Value=false;
            Find(sheet).Cells["marking"].Value=false;
            path.Text = Path.Combine(folder,"standalone");
            settings.UseCutouts=true;
            RunCommand("Отчёт ПДО · Excel · всё изделие",true);
            Check(File.Exists(Path.Combine(path.Text,"Отчёт ПДО.xlsx")) &&
                Directory.GetFiles(path.Text,"*",SearchOption.AllDirectories).Length==1 &&
                controls.Any(c=>c.Text.StartsWith("На изделие · листов",StringComparison.Ordinal) && c.Text.Contains("в вырезах")),
                "Full standalone report with a partial selection");
            path.Text = Path.Combine(folder,"blank-report");
            RunCommand("Отчёт по заготовкам · Excel · всё изделие",true);
            Check(File.Exists(Path.Combine(path.Text,"Отчёт по заготовкам.xlsx")) &&
                Directory.GetFiles(path.Text,"*",SearchOption.AllDirectories).Length==1 &&
                controls.Any(c=>c.Text.Contains("штук "+data.Rows.Where(r=>r.IsItem).Sum(r=>r.Quantity)+" · без расчёта массы")),
                "The blank report must cover the product even with two rows selected");
        }
        settings.SheetDxf=settings.UseCutouts=true;
        path.Text = Path.Combine(folder,"full");
        settings.Workbook=settings.Report=settings.Cards=settings.Versions=false;
        settings.Levels = new[]{0,0,0};
        controls.OfType<ComboBox>().Single(c=>c.AccessibleName=="Единицы раздела Материалы").SelectedIndex=1;
        RunCommand($"Выгрузить всё ({data.Rows.Count(r=>r.CanDxf || r.CanIges)})");
        timer.Restart();
        while (!preview.Ready && timer.Elapsed.TotalSeconds < 12) { Application.DoEvents(); Thread.Sleep(15); }
        using (var screenshot = new Bitmap(page.Width,page.Height))
        {
            page.DrawToBitmap(screenshot,page.ClientRectangle);
            screenshot.Save(Path.Combine(Path.GetDirectoryName(folder)!,"pdo.png"));
        }
        int sheetCount=Directory.GetFiles(Path.Combine(path.Text,"Раскрой DXF"),"*.dxf").Length;
        Check(File.Exists(Path.Combine(path.Text,"Отчёт ПДО.xlsx")) &&
            Directory.GetFiles(path.Text,"*.dxf").Length==data.Rows.Count(r=>r.CanDxf) &&
            sheetCount>0 &&
            controls.Any(c=>c.Text.StartsWith($"На изделие · листов {sheetCount} ·",StringComparison.Ordinal) &&
                c.Text.Contains("в вырезах") && c.Text.Contains("DXF раскроя "+sheetCount)),
            "Missing default stock workbook or full export summary");
        Console.WriteLine("PASS: automatic product report, volume units and summary after full export.");
    }
}
