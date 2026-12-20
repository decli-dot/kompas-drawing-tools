using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static AssemblyComposition PackageExample(string folder)
    {
        var data = new AssemblyComposition();
        ComponentNode Add(ComponentNode? parent, string number, string name, ComponentKind kind = ComponentKind.Part,
            int count = 1, string material = "", bool standard = false)
        {
            string code = standard ? "" : "УЧ.215." + number;
            string path = kind == ComponentKind.Body ? parent!.Item.FileName :
                Path.Combine(folder, code + " - " + name + (kind == ComponentKind.Part ? ".m3d" : ".a3d"));
            return data.Add(new ComponentRow { Kind = kind, Name = name, Marking = code, FileName = path,
                Standard = standard, Material = material, Quantity = count, FileTime = DateTime.UtcNow,
                CreatedByEasySteel = kind == ComponentKind.Body }, parent);
        }
        var root = Add(null,"00.00.000","Приводной модуль",ComponentKind.Product);
        var frame = Add(root,"10.00.000","Опорная рама",ComponentKind.Assembly);
        Add(frame,"10.00.002","Труба 60×40×3", ComponentKind.Body,2,"Труба 60х40х3 ГОСТ 8645-68");
        Add(frame,"10.00.003","Пластина 8 мм", ComponentKind.Body,4,"Лист 8 ГОСТ 19903-2015");
        Add(frame,"10.00.004","Уголок 50×50×5", ComponentKind.Body,2);
        Add(frame,"10.00.001","Кронштейн",count:2);
        var carriage = Add(frame,"11.00.000","Каретка",ComponentKind.Assembly);
        Add(carriage,"11.00.001","Плита");
        var roller = Add(carriage,"11.10.000","Роликовый блок",ComponentKind.Assembly);
        var bearing = Add(roller,"11.11.000","Опора ролика",ComponentKind.Assembly);
        Add(bearing,"11.11.001","Ось");
        var feed = Add(root,"20.00.000","Механизм подачи",ComponentKind.Assembly);
        Add(feed,"10.00.001","Кронштейн");
        Add(feed,"20.00.002","Вал");
        Add(feed,"20.00.003","Втулка");
        Add(feed,"20.00.004","Шкив");
        Add(feed,"20.00.005","Крышка");
        Add(root,"","Болт М8 × 20", count:8, standard:true);
        return data;
    }

    private static void CheckDesignations(string dir)
    {
        var data = PackageExample(dir);
        var template = new DesignationTemplate();
        var plan = new DesignationPlan(data, template) { Prefix = "УЧ.240" };
        plan.Calculate();
        DesignationItem Row(string name) => plan.Items.Single(i => i.Source.Name == name);
        Check(plan.Error == "" && plan.Root.Stem == "УЧ.240.00.00.000 - Приводной модуль", "Main assembly folder");
        Check(KompasAssembly.CopiedMarking(plan.Root, plan.Root.Original + " СБ") == plan.Root.Code + " СБ" &&
            KompasAssembly.CopiedMarking(plan.Root, plan.Root.Original) == plan.Root.Code &&
            KompasAssembly.CopiedMarking(plan.Root, plan.Root.Original + "-01") == null &&
            KompasAssembly.CopiedMarking(plan.Root, "Другой документ") == null, "Preserve independent drawing designations");
        Check(Row("Опорная рама").Code == "УЧ.240.10.00.000" && Row("Каретка").Code == "УЧ.240.11.00.000" &&
            Row("Роликовый блок").Code == "УЧ.240.11.10.000" && Row("Опора ролика").Code == "УЧ.240.11.11.000", "Branch digits");
        Check(Row("Кронштейн").Occurrences.Count == 2 && Row("Кронштейн").Code == "УЧ.240.10.00.001" &&
            Row("Труба 60×40×3").Code == "УЧ.240.10.00.008" && Row("Уголок 50×50×5").Code == "УЧ.240.10.00.011",
            "Shared files, embedded stock, skip trailing zeros");
        var tube = Row("Труба 60×40×3");
        plan.ToggleLoan(tube);
        Check(tube.Body && !tube.CanBorrow && !tube.Loan && !tube.Borrowed && plan.CopiedWithAssembly(tube.Owner),
            "Embedded steel is transferred with the assembly");
        CheckSteelOrigin(dir);
        CheckCopyExclusions(dir);
        plan.ToggleLoan(Row("Втулка"));
        plan.ToggleLoan(Row("Крышка"));
        var docs = new[] { new PackageDocument(Path.Combine(dir,"Привод.cdw"), plan.Root),
            new PackageDocument(Path.Combine(dir,"Крышка.cdw"), Row("Крышка")) };
        var job = new AssemblyPackage(PackageMode.Copy, plan, docs, Path.Combine(dir, plan.Root.Stem), 0, PdfMode.Separate);
        var feed = Row("Механизм подачи").Owner.Children;
        Check(feed.Count == 5 && feed.Count(n => job.Map.ContainsKey(n.Item.FileName)) == 3 &&
            feed.Count(n => job.Allowed.Contains(n.Item.FileName)) == 2 &&
            job.Map[docs[0].Path].EndsWith("УЧ.240.00.00.000 СБ - Приводной модуль.cdw") &&
            !job.Map.ContainsKey(docs[1].Path) && !job.Map.ContainsKey(Row("Болт М8 × 20").Source.FileName), "Loan routes");
        Check(KompasAssembly.ResolveTarget(job, job.Files[0], Row("Вал").Source.FileName) == job.Map[Row("Вал").Source.FileName],
            "Relink independent model");
        CheckContextLinks(job, plan.Root, Row("Опорная рама"), Row("Вал"), Row("Втулка"));
        Reject(() => KompasAssembly.ResolveTarget(job, job.Files[0], Path.Combine(dir, "unknown.m3d")));
        string prior = Directory.CreateDirectory(Path.Combine(dir, "prior")).FullName;
        string oldDrawing = Path.Combine(prior, Path.GetFileName(docs[0].Path));
        try
        {
            File.WriteAllText(docs[0].Path, "drawing A");
            File.WriteAllText(oldDrawing, "drawing A");
            Check(KompasAssembly.ResolveTarget(job, job.Files[0], oldDrawing) == job.Map[docs[0].Path],
                "Resolve a previous absolute path only to an identical drawing");
            File.WriteAllText(oldDrawing, "drawing B");
            Reject(() => KompasAssembly.ResolveTarget(job, job.Files[0], oldDrawing));
        }
        finally
        {
            File.Delete(oldDrawing);
            Directory.Delete(prior);
        }
        plan.ToggleLoan(Row("Опорная рама"));
        Check(Row("Каретка").Inherited && !Row("Кронштейн").Inherited && Row("Кронштейн").Changed, "Loan subtree and shared part");
        Check(!plan.CopiedWithAssembly(tube.Owner) && !tube.Borrowed && !plan.Loans.Contains(tube),
            "An original assembly owns its embedded profiles, with no separate loans");
        plan.ToggleLoan(Row("Опорная рама"));
        Row("Вал").Manual = "УЧ.555";
        Row("Вал").Renamed = "Ось ведущая";
        plan.Calculate();
        Check(Row("Вал").Custom && Row("Вал").Stem == "УЧ.555 - Ось ведущая" && data.Product.Name == "Приводной модуль",
            "Manual draft");
        plan.Scope = DesignationScope.Bodies;
        foreach (var i in plan.Items) i.RequiredParent = false;
        plan.Calculate();
        Check(plan.Items.Where(i => i.Changed).All(i => i.Body) && plan.Needed.Contains(Row("Опорная рама")), "BC scope");
        plan.IncludeParents();
        Check(plan.Error.Length == 0 && Row("Опорная рама").Changed, "Copy required ancestors");
        plan.Scope = DesignationScope.Selected;
        Row("Вал").Selected = true;
        plan.Calculate();
        Check(Row("Вал").Code == "УЧ.555" && !Row("Шкив").Changed, "Selected scope");
        var alternate = new DesignationTemplate { ByAssembly = true, Mask = DesignationTemplate.Formats[1], Name = "Тест" };
        var p = new DesignationPlan(data, alternate) { Prefix = "Т" };
        p.Calculate();
        Check(p.Items.Single(i => i.Name == "Вал").Code == "Т-2000-001", "Per assembly numbering");
        Reject(() => new DesignationTemplate { Mask = "{Основа}.{№}" }.Validate());
        var store = new PreferencesStore(Path.Combine(dir,"numbering.json"));
        store.Save(new Preferences { Designations = new List<DesignationTemplate> { alternate } });
        Check(store.Load().Designations?.Single().Mask == alternate.Mask, "Saved designation templates");
        var edit = new DesignationPlan(data, template, true);
        edit.Items.Single(i => i.Name == "Кронштейн").Manual = "К.25";
        var replacements = new AssemblyPackage(PackageMode.Replace, edit, docs, "", 0, PdfMode.Separate);
        Check(replacements.Replacements.Count == 2 && replacements.Files.Single().Target.EndsWith("К.25 - Кронштейн.m3d"),
            "All parents of replacement");
        Check(replacements.Review().Contains("Вхождений к замене во всей сборке · 3"),
            "Replacement must count both occurrences in the first branch and one in the second");
        var one = new DesignationPlan(data, template, true);
        one.Items.Single(i => i.Name == "Вал").Manual = "В.12";
        Check(new AssemblyPackage(PackageMode.Replace, one, docs, "", 0, PdfMode.Separate).Review()
            .Contains("Вхождений к замене во всей сборке · 1"), "Single occurrence in replacement preview");
        using (var window = TestWindow(409, 495))
        using (var tabs = new TabControl { Dock = DockStyle.Fill })
        {
            var page = new AssemblyPackagePage(null, _ => { });
            tabs.TabPages.Add(page);
            window.Controls.Add(tabs);
            window.Show();
            page.SetAssembly(data, dir);
            Descendants(page).OfType<ComboBox>().Single(c => c.AccessibleName == "Операция").SelectedIndex = 1;
            Application.DoEvents();
            var hint = page.Controls.OfType<Label>().Single(c => c.Text.StartsWith("Правки действуют на все вхождения"));
            var status = page.Controls.OfType<Label>().Single(c => c.Text.StartsWith("Измените"));
            var tree = Descendants(page).OfType<DesignationTree>().Single();
            bool Fits(Label label) => label.Visible && label.Height >= TextRenderer.MeasureText(label.Text,
                label.Font, new Size(label.Width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            Check(Fits(hint) && Fits(status) && hint.Bottom <= tree.Top && tree.Bottom <= status.Top,
                "Narrow replacement view must show the full scope and instruction before editing");
        }
        var input = Path.Combine(dir, "single-page.pdf");
        ShopPdf.Report(input, new ProductionBatch(data.Product));
        Check(DocumentAlbum.Write(new[] { input, input }, Path.Combine(dir, "album.pdf"), CancellationToken.None) == 2,
            "Portable PDF merger");
    }

    private static void CheckCopyExclusions(string dir)
    {
        var data = PackageExample(dir);
        var draft = new DesignationPlan(data, new DesignationTemplate()) { Prefix = "УЧ.333" };
        DesignationItem Find(string name) => draft.Items.Single(i => i.Source.Name == name);
        var frame = Find("Опорная рама");
        var feed = Find("Механизм подачи");
        var bracket = Find("Кронштейн");
        var shaft = Find("Вал");
        var tube = Find("Труба 60×40×3");
        var child = Find("Каретка");
        var docs = new[] { new PackageDocument(Path.Combine(dir,"frame.cdw"), frame),
            new PackageDocument(Path.Combine(dir,"carriage.spw"), child),
            new PackageDocument(Path.Combine(dir,"bracket.cdw"), bracket) };
        AssemblyPackage Copy() => new(PackageMode.Copy, draft, docs, Path.Combine(dir, "Copy"), 0, PdfMode.Separate);
        draft.ToggleExclusion(draft.Root);
        draft.ToggleExclusion(tube);
        Check(!draft.Exclusions.Any(), "The main assembly and embedded steel cannot be excluded separately");
        draft.ToggleExclusion(frame);
        var job = Copy();
        Check(frame.Excluded && child.Excluded && !draft.CopiedWithAssembly(tube.Owner) && !bracket.Excluded &&
            draft.NumberingOwner(bracket).Parent == feed.Owner && bracket.Code == "УЧ.333.20.00.001" &&
            job.Files.Single(f => f.Item == draft.Root).Removals.Single() == frame.Owner &&
            job.Replacements[feed].Contains(bracket) && !job.Replacements.ContainsKey(frame) &&
            job.Map.ContainsKey(docs[2].Path) && job.ExcludedFiles.Contains(docs[0].Path) &&
            job.ExcludedFiles.Contains(docs[1].Path) && !job.Allowed.Overlaps(job.ExcludedFiles) &&
            !job.ExcludedFiles.Overlaps(job.Map.Keys) && job.Review().Contains("Исключено из копии · 1"),
            "Excluded branch and KD, shared part kept in the other assembly");
        Check(job.PositionWarning.Contains("выноски") && job.Review().Contains(job.PositionWarning),
            "Warn about manual position text when copying drawings with exclusions");
        Reject(() => KompasAssembly.ResolveTarget(job, job.Files.First(), frame.Source.FileName));
        var parentFile = job.Files.Single(f => f.Item == draft.Root);
        string prior = Directory.CreateDirectory(Path.Combine(dir, "prior-excluded")).FullName;
        string former = Path.Combine(prior, Path.GetFileName(frame.Source.FileName));
        try
        {
            File.WriteAllText(frame.Source.FileName, "frame");
            File.Copy(frame.Source.FileName, former);
            Check(KompasAssembly.ExcludedSource(job, parentFile, former) == frame.Source.FileName,
                "Recognize the identical previous absolute path of an omitted assembly");
            Reject(() => KompasAssembly.ResolveTarget(job, parentFile, former));
            var other = Path.Combine(dir, "other", Path.GetFileName(former));
            job.Allowed.Add(other);
            Check(KompasAssembly.ExcludedSource(job, parentFile, former) == null,
                "Never omit an ambiguous basename shared with a retained component");
            job.Allowed.Remove(other);
            File.WriteAllText(former, "different frame");
            Check(KompasAssembly.ExcludedSource(job, parentFile, former) == null,
                "A different model with the same name cannot authorize exclusion");
        }
        finally
        {
            File.Delete(former);
            File.Delete(frame.Source.FileName);
            Directory.Delete(prior);
        }
        Check(draft.Preview()[child.Owner].Excluded, "Changing template preserves exclusions");
        var old = new AssemblyPackage(PackageMode.Previous, draft, docs, Path.Combine(dir, "old"), 22, PdfMode.Separate);
        Check(old.Map.ContainsKey(frame.Source.FileName) && old.Map.ContainsKey(docs[0].Path) &&
            !old.Files.Any(f => f.Removals.Any()), "Copy exclusions cannot affect previous versions");
        draft.ToggleExclusion(frame);
        Check(!child.Excluded && bracket.Code == "УЧ.333.10.00.001", "Restore the numbering owner");
        Check(Copy().PositionWarning == "", "No position warning without exclusions");
        draft.ToggleExclusion(bracket);
        job = Copy();
        Check(job.Files.Count(f => f.Removals.Any()) == 2 && !job.Map.ContainsKey(bracket.Source.FileName) &&
            !job.Allowed.Contains(bracket.Source.FileName), "All shared insertions removed, no loan");
        draft.ToggleExclusion(bracket);
        shaft.Manual = "УЧ.555";
        shaft.Renamed = "Ось привода";
        draft.ToggleLoan(shaft);
        draft.ToggleExclusion(shaft);
        Check(!draft.Loans.Any() && !shaft.Target && !shaft.Changed && !Copy().Allowed.Contains(shaft.Source.FileName),
            "An exclusion takes precedence over a loan");
        draft.ToggleExclusion(shaft);
        Check(draft.Loans.Single() == shaft, "Restoring an excluded loan keeps it borrowed");
        draft.ToggleLoan(shaft);
        Check(shaft.Stem == "УЧ.555 - Ось привода", "Restore manual changes");
        draft.Scope = DesignationScope.Selected;
        draft.Root.Selected = true;
        draft.ToggleExclusion(shaft);
        Check(draft.Needed.Contains(feed), "An excluded part requires a writable parent copy");
        Reject(() => Copy());
        draft.IncludeParents();
        Check(Copy().Files.Single(f => f.Item == feed).Removals.Single() == shaft.Owner,
            "Only a copied parent can drop an insertion");
        var edit = new DesignationPlan(data, draft.Template, true);
        edit.ToggleExclusion(edit[feed.Owner]);
        Check(!edit.Exclusions.Any(), "No exclusions in replace mode");
    }

    private static void CheckContextLinks(AssemblyPackage job, DesignationItem root,
        DesignationItem subassembly, DesignationItem part, DesignationItem loan)
    {
        string source = root.Source.FileName;
        string target = job.Map[source];
        string moved = Path.Combine(Path.GetDirectoryName(job.DirectoryName)!, "Архив", "Вторая копия");
        foreach (var item in new[] { root, subassembly, part })
        {
            var owner = job.Files.Single(f => f.Item == item);
            foreach (string raw in new[] { source, @".\" + Path.GetFileName(source), target })
            {
                string resolved = KompasAssembly.ResolveTarget(job, owner, raw);
                string written = KompasAssembly.PackageLinkName(job, resolved, true);
                Check(resolved == target && written == @".\" + Path.GetFileName(target) &&
                    Path.GetFullPath(Path.Combine(moved, written)) == Path.Combine(moved, Path.GetFileName(target)),
                    "A context follows the relocated main assembly, including a self-reference");
            }
        }
        Check(KompasAssembly.PackageLinkName(job, target, false) == target &&
            KompasAssembly.PackageLinkName(job, loan.Source.FileName, true) == loan.Source.FileName,
            "Regular links and intentional loans keep the full target sent to KOMPAS");
        var previous = new AssemblyPackage(PackageMode.Previous, null, new[] { new PackageDocument(source, null) },
            moved, 22, PdfMode.Separate);
        Check(KompasAssembly.PackageLinkName(previous, previous.Map[source], true) == @".\" + Path.GetFileName(source),
            "Saving a previous version with unchanged names keeps a local context");
    }

    private static void CheckSteelOrigin(string dir)
    {
        var data = new AssemblyComposition();
        string path = Path.Combine(dir, "structure.a3d");
        var root = data.Add(new ComponentRow { Kind = ComponentKind.Product, FileName = path,
            Marking = "УЧ.100.00.00.000", Name = "Рама", FileTime = DateTime.UtcNow });
        ComponentNode AddBody(ComponentNode parent, int id, bool steel) => data.Add(new ComponentRow {
            Kind = ComponentKind.Body, FileName = parent.Item.FileName, BodyId = id,
            Name = "Профиль", Material = "Труба 60х40х3", Marking = "001 БЧ",
            CreatedByEasySteel = steel, NoDrawing = !steel }, parent);
        var profile = AddBody(root, 1, true);
        var solid = AddBody(root, 2, false);
        var file = data.Add(new ComponentRow { Kind = ComponentKind.Part, Name = "Пластина",
            FileName = Path.Combine(dir, "Пластина.m3d"), FileTime = DateTime.UtcNow,
            Marking = "П.01 БЧ", NoDrawing = true }, root);
        var inPart = AddBody(file, 3, true);
        var local = data.Add(new ComponentRow { Kind = ComponentKind.Part, Name = "Труба", NoDrawing = true,
            FileName = path + "|Труба", Marking = "М.01" }, root);
        var plan = new DesignationPlan(data, new DesignationTemplate()) { Prefix = "УЧ.200", Scope = DesignationScope.Bodies };
        plan.Calculate();
        Check(plan[profile].Body && plan[profile].Target && !plan[solid].Body &&
            !plan[file].Body && plan[file].CanBorrow && !plan[local].Body && !plan[inPart].Body &&
            plan.Items.Count(i => i.Target) == 1, "Only an EasySteel body made inside an assembly qualifies");
        plan.Scope = DesignationScope.Selected;
        plan.Root.Selected = true;
        plan.Calculate();
        var job = new AssemblyPackage(PackageMode.Copy, plan, Array.Empty<PackageDocument>(),
            Path.Combine(dir, plan.Root.Stem), 0, PdfMode.Separate);
        Check(!plan[profile].Changed && plan.CopiedWithAssembly(profile) && job.Files.Count == 1 &&
            !job.Allowed.Contains(path) && job.Review().Contains("БЧ переносятся автоматически со сборкой · 1"),
            "A selection changes numbering only, never the transfer of embedded profiles");
    }

    private static void CheckPackageWindow(string? output)
    {
        if (output != null) Directory.CreateDirectory(output);
        string scratch = Path.Combine(Path.GetTempPath(), "Kdt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            if (output != null) CheckDesignations(scratch);
            using var form = new MainForm(new PreferencesStore(Path.Combine(scratch,"settings.json")),
                new CatalogStore(Path.Combine(scratch,"catalog.json"))) { Opacity = 0, ShowInTaskbar = false };
            var tabs = Descendants(form).OfType<WorkspaceTabs>().Single();
            var page = tabs.TabPages.OfType<AssemblyPackagePage>().Single();
            tabs.SelectedTab = page;
            form.Show();
            var data = PackageExample(@"D:\Проект");
            page.SetAssembly(data, @"D:\Выдача");
            var tree = Descendants(page).OfType<DesignationTree>().Single();
            var prefix = Descendants(page).OfType<TextBox>().Single(t => t.AccessibleName == "Основа обозначения");
            prefix.Text = "УЧ.240";
            void FocusRow(string name)
            {
                var row = tree.Rows.Cast<DataGridViewRow>().Single(r => (string)r.Cells[0].Value == name);
                tree.CurrentCell = row.Cells[2];
                Application.DoEvents();
            }
            void Capture(Form window, string name)
            {
                Application.DoEvents();
                var area = window.Controls[0];
                using var image = new Bitmap(area.Width, area.Height);
                using (var g = Graphics.FromImage(image)) g.Clear(area.BackColor);
                foreach (Control child in area.Controls.Cast<Control>().Reverse().Where(c => c.Visible))
                    child.DrawToBitmap(image, child.Bounds);
                image.Save(Path.Combine(output!,name+".png"));
                using var normal = new Bitmap(image, image.Width*96/window.Dp(96), image.Height*96/window.Dp(96));
                normal.Save(Path.Combine(output!,name+"-96.png"));
            }
            var click = typeof(DataGridView).GetMethod("OnCellMouseClick",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            foreach (var name in new[] { "Втулка", "Крышка" })
            {
                FocusRow(name);
                click.Invoke(tree, new object[] { new DataGridViewCellMouseEventArgs(2, tree.CurrentRow.Index, 20,
                    tree.CurrentRow.Height - 8, new MouseEventArgs(MouseButtons.Left,1,20,20,0)) });
            }
            Check(Descendants(page).OfType<Button>().Any(b => b.Text == "Заимствовано · 2"), "Tree action");
            FocusRow("Вал");
            if (output == null)
            {
                form.Text += "   ·   Пример сборки   ·   Временные настройки";
                var area = Screen.FromControl(form).WorkingArea;
                form.Size = new Size(Math.Min(form.Dp(1110), area.Width), Math.Min(form.Dp(968), area.Height));
                form.Location = new Point(area.Left + (area.Width - form.Width)/2, area.Top + (area.Height - form.Height)/2);
                tree.FirstDisplayedScrollingRowIndex = 0;
                form.ShowInTaskbar = true;
                form.Opacity = 1;
                tree.Focus();
                Application.Run(form);
                return;
            }
            Capture(form,"package-laptop");
            form.ClientSize = new Size(form.Dp(1100), form.Dp(954));
            tree.FirstDisplayedScrollingRowIndex = 0;
            Capture(form, "package");
            FocusRow("Труба 60×40×3");
            Check(tree.CurrentCell.ToolTipText.Contains("переносится автоматически"), "Automatic transfer hint");
            Capture(form, "package-steel");
            FocusRow("Вал");
            var key = typeof(DataGridView).GetMethod("OnKeyDown",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            FocusRow("Опорная рама");
            click.Invoke(tree, new object[] { new DataGridViewCellMouseEventArgs(0, tree.CurrentRow.Index, tree.Dp(90),
                tree.CurrentRow.Height - tree.Dp(14), new MouseEventArgs(MouseButtons.Left,1,0,0,0)) });
            Check((string)tree.CurrentRow.Cells[2].Value == "Исключено" &&
                Descendants(page).OfType<Button>().Any(b => b.Visible && b.Text == "Исключено · 1") &&
                (string)tree.Rows[tree.CurrentRow.Index+1].Cells[2].Value == "Вне копии", "Excluded branch indicator");
            Capture(form, "package-excluded");
            key.Invoke(tree, new object[] { new KeyEventArgs(Keys.F2) });
            Check(!tree.IsCurrentCellInEditMode, "An excluded item is not editable");
            key.Invoke(tree, new object[] { new KeyEventArgs(Keys.Delete) });
            Check((string)tree.CurrentRow.Cells[2].Value == "УЧ.240.10.00.000", "Delete restores a branch");
            FocusRow("Вал");
            key.Invoke(tree, new object[] { new KeyEventArgs(Keys.F2) });
            Check(tree.IsCurrentCellInEditMode, "F2 inline editor");
            tree.EditingControl.Text = "УЧ.240.20.00.042";
            Check(tree.EndEdit() && (string)tree.CurrentCell.Value == "УЧ.240.20.00.042", "Manual designation");
            Capture(form, "package-manual");
            form.ClientSize = new Size(form.Dp(470), form.Dp(590));
            Check(!tree.Columns[1].Visible && tree.Columns[2].Visible, "Compact tree shows target");
            Capture(form, "package-small");
            tree.FirstDisplayedScrollingRowIndex = Math.Max(0, tree.CurrentRow.Index - 2);
            key.Invoke(tree, new object[] { new KeyEventArgs(Keys.Delete) });
            Capture(form, "package-small-excluded");
            key.Invoke(tree, new object[] { new KeyEventArgs(Keys.Delete) });
            Check((string)tree.CurrentRow.Cells[2].Value == "УЧ.240.20.00.042", "Restore edited narrow row");
            var modes = Descendants(page).OfType<ComboBox>().Single(c => c.AccessibleName == "Операция");
            int textWidth = 0;
            modes.DrawItem += (_, e) =>
            {
                if (e.Index == 1 && !e.State.HasFlag(DrawItemState.ComboBoxEdit))
                    textWidth = e.Bounds.Width - modes.Dp(ChoicePopup.TextInset + ChoicePopup.MarkSpace + ChoicePopup.IconSpace);
            };
            void Press(Keys key)
            {
                PreviewInput(modes.Handle, 0x100, (IntPtr)key, (IntPtr)1);
                PreviewInput(modes.Handle, 0x101, (IntPtr)key, (IntPtr)1);
                Application.DoEvents();
            }
            modes.Focus();
            modes.DroppedDown = true;
            Application.DoEvents();
            Check(textWidth >= ChoicePopup.TextWidth("Обозначения и наименования", modes.Font),
                "Operation list cuts off the longest label in the narrow window");
            Press(Keys.Down);
            Check(prefix.Visible, "Previewing another operation must preserve the current workspace");
            Press(Keys.Escape);
            Check(!modes.DroppedDown && modes.SelectedIndex == 0 && prefix.Visible, "Escape cancels operation choice");
            modes.DroppedDown = true;
            Press(Keys.Down);
            Press(Keys.Enter);
            Check(!modes.DroppedDown && modes.SelectedIndex == 1 && !prefix.Visible, "Enter confirms operation choice");
            for (int i = 1; i <= 3; i++)
            {
                modes.SelectedIndex = i;
                Application.DoEvents();
                Check(tree.Visible == (i == 1), "Operation layout " + i);
            }
            modes.SelectedIndex = 0;
            FocusRow("Вал");
            Check((string)tree.CurrentCell.Value == "УЧ.240.20.00.042", "Keep drafts when switching operations");
            var plan = new DesignationPlan(data,new DesignationTemplate()) { Prefix = "УЧ.240" };
            plan.Calculate();
            using var editor = new DesignationDialog(new List<DesignationTemplate> { plan.Template },0,plan.Prefix,plan,_=>{ })
                { Opacity = 0, ShowInTaskbar = false };
            editor.Show();
            Capture(editor, "package-template");
            Console.WriteLine("PASS: assembly package, templates and PDF.");
        }
        finally { Directory.Delete(scratch,true); }
    }
}
