using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    // Reuse an open assembly without saving or closing it. A closed fixture
    // is opened read-only and must be closed by this test.
    private static void CheckAssemblyPreviewCad(string output, string fixture, string operation)
    {
        using var app = KompasDrawing.ConnectApplication();
        using var prior = app.GetObject("ActiveDocument");
        using var docs = app.RequireObject("Documents");
        using var existing = docs.GetObject("Item", fixture);
        // KOMPAS v23 can retain empty Item slots in Documents.Count after
        // closing an assembly. Compare the real document identities instead.
        int[] OpenDocuments()
        {
            var references = new System.Collections.Generic.List<int>();
            int slots=docs.GetInt("Count");
            for (int j=0;j<slots;j++)
            {
                using var doc=docs.GetObject("Item",j);
                if (doc!=null) references.Add(doc.GetInt("Reference"));
            }
            references.Sort();
            return references.ToArray();
        }
        int[] before=OpenDocuments();
        int messages = app.GetInt("HideMessage");
        bool changed = prior?.GetBool("Changed") ?? false;
        Directory.CreateDirectory(output);
        // Exercise recovery with the assembly open in a document window,
        // just as it is when the user refreshes the composition.
        bool interactive=operation is "--cutouts" or "--production" or "--layout-autosave" or "--layout-recover";
        using var assembly = existing?.Retain() ?? (ComDispatch)docs.Call("Open", fixture, interactive, true)!;
        Check((existing != null || assembly.GetBool("Visible")==interactive && assembly.GetBool("ReadOnly")) &&
            assembly.Get<string>("PathName").Equals(fixture, StringComparison.OrdinalIgnoreCase), "Unexpected document");
        bool modified = assembly.GetBool("Changed");
        try
        {
            assembly.Set("Active", true);
            using var engine = new KompasAssembly();
            var snapshot = engine.Read(default);
            int[] open = OpenDocuments();
            if (operation == "--production") CheckProductionCad(output, engine, snapshot);
            else if (operation is "--layout-preview" or "--layout-edit" or "--layout-reopen" or "--layout-autosave" or "--layout-recover")
            {
                CheckLayoutPreviewCad(output,snapshot,operation);
                if (operation is "--layout-edit" or "--layout-autosave")
                {
                    var root=ExportFiles.ProductFolder(Path.Combine(output,"direct"),snapshot.Product);
                    CheckImportedDxf(app,docs,assembly,new DirectoryInfo(Path.Combine(root,"Раскрой DXF")),
                        Directory.CreateDirectory(Path.Combine(output,"import")),requireBendLabels:false);
                    Console.WriteLine("PASS: edited DXFs imported at 1:1 in KOMPAS.");
                }
            }
            else if (operation is "--cutouts" or "--sheet-dxf")
            {
                var ui=Path.Combine(output,"ui");
                CheckProductionForm(ui,snapshot,
                    SampleSheet(snapshot, requireBends: operation=="--cutouts"),
                    snapshot.Rows.First(r=>r.RoundPart),true,operation=="--sheet-dxf");
                var sheets=new DirectoryInfo(ExportFiles.ProductFolder(Path.Combine(ui,"full"),snapshot.Product));
                var scratch=Directory.CreateDirectory(Path.Combine(output,"import"));
                CheckImportedDxf(app,docs,assembly,new DirectoryInfo(Path.Combine(sheets.FullName,"Раскрой DXF")),
                    scratch,requireBendLabels:false);
                Console.WriteLine("PASS: combined sheet DXFs imported in KOMPAS at 1:1.");
            }
            else if (operation == "--dimensions") CheckSheetViews(output, snapshot);
            else CheckPipeCad(output, snapshot, () => assembly.GetBool("Active") &&
                assembly.GetBool("Changed") == modified && open.SequenceEqual(OpenDocuments()));
            Check(assembly.GetBool("Active") && assembly.GetBool("Changed") == modified &&
                open.SequenceEqual(OpenDocuments()), "Assembly changed or a document leaked");
        }
        finally
        {
            if (prior!=null && assembly.GetBool("Active") && !prior.IsSameObject(assembly)) prior.Set("Active", true);
            if (existing == null) assembly.Call("Close", 0);
        }
        using var remaining=docs.GetObject("Item",fixture);
        Check((prior==null || prior.GetBool("Active") && prior.GetBool("Changed")==changed) &&
            before.SequenceEqual(OpenDocuments()) && app.GetInt("HideMessage")==messages &&
            (existing==null ? remaining==null : remaining!=null && existing.IsSameObject(remaining)), "Session not restored");
        Console.WriteLine($"PASS: restored {before.Length} documents and application settings.");
    }

    private static void CheckSheetViews(string output, AssemblyComposition snapshot)
    {
        using var form = new Form { Opacity = 0, ShowInTaskbar = false, ClientSize = new Size(1260, 680) };
        var preview = new AssemblyPreview();
        form.Controls.Add(preview);
        form.Show();
        var flat = preview.Controls.OfType<CommandButton>().Single(b => b.Text == "Развёртка");
        var dimensions = preview.Controls.OfType<CheckBox>().Single(c => c.Text == "Показывать размеры");
        bool finished = false;
        string status = "";
        preview.SheetStatus += (_, issue) => { finished = true; status = issue.Text; };
        int total = 0;
        foreach (var part in snapshot.Rows.Where(r => r.CanDxf).OrderBy(r => r.ExportMarking))
        {
            finished = false;
            preview.SetItem(snapshot, part, ExportOptions.Mark | ExportOptions.BendAngles);
            if (!preview.Flat) flat.PerformClick();
            var watch = Stopwatch.StartNew();
            while (!finished && watch.Elapsed.TotalSeconds < 90) { Application.DoEvents(); Thread.Sleep(15); }
            Check(finished && preview.Flat && preview.Ready && !preview.BuildingSheet, part.Description + " " + status);
            void Capture(int width, int height, string suffix)
            {
                form.ClientSize = new Size(width, height);
                preview.Expanded = width > 800;
                Application.DoEvents();
                using var image = new Bitmap(preview.Width, preview.Height);
                preview.DrawToBitmap(image, preview.ClientRectangle);
                image.Save(Path.Combine(output, "sheet-" + part.ExportMarking + suffix + ".png"));
            }
            Capture(1260, 680, "");
            Check(dimensions.Visible && dimensions.Checked, "Missing dimensions toggle");
            dimensions.Checked = false;
            Capture(1260, 680, "-plain");
            dimensions.Checked = true;
            Check(preview.Ready && !preview.BuildingSheet, "Changing dimensions rebuilt the sheet");
            Capture(148, 540, "-narrow");
            Capture(320, 606, "-small");
            if (preview.Controls.OfType<CommandButton>().Single(b => b.Text == "К надписи") is { Visible: true } locate)
            {
                locate.PerformClick();
                using var zoom = new Bitmap(preview.Width, preview.Height);
                preview.DrawToBitmap(zoom, preview.ClientRectangle);
                zoom.Save(Path.Combine(output, "sheet-" + part.ExportMarking + "-zoom.png"));
            }
            Console.WriteLine(part.Description + " " + status);
            total++;
        }
        Check(total > 0, "No sheets");
        Console.WriteLine($"PASS: {total} sheet previews at three sizes.");
    }

    private static void CheckPipeCad(string output, AssemblyComposition snapshot, Func<bool> intact)
    {
        var dir = Directory.CreateDirectory(Path.Combine(output, "tube-" + Guid.NewGuid().ToString("N")));
        var row = snapshot.Rows.Single(r => r.AvailableOptions == ExportOptions.Tube);
        Console.WriteLine($"{row.Description} · {row.Material} · {row.Dimensions} мм · {row.TubeFeatures} · {row.FileName}");
        string Hash()
        {
            using var sha = SHA256.Create();
            using var source = File.OpenRead(row.FileName);
            return Convert.ToBase64String(sha.ComputeHash(source));
        }
        string hash = Hash();
        using var form = new Form { Opacity = 0, ShowInTaskbar = false, ClientSize = new Size(1540, 738) };
        using var tabs = new TabControl { Dock = DockStyle.Fill };
        var page = new AssemblyPage();
        form.Controls.Add(tabs);
        tabs.TabPages.Add(page);
        form.Show();
        page.Display(snapshot);
        var controls = Descendants(page).ToList();
        var grid = controls.OfType<AssemblyGrid>().Single();
        var preview = controls.OfType<AssemblyPreview>().Single();
        var path = controls.OfType<TextBox>().Single(t => t.AccessibleName == "Папка выгрузки");
        var modes = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Вид таблицы");
        modes.SelectedIndex = 1;
        if (snapshot.Rows.Count > 2)
            controls.OfType<TextBox>().Single(t => t.AccessibleName == "Поиск по дереву").Text = row.Marking;
        var tube = grid.Rows.Cast<DataGridViewRow>().Single(r => ((ComponentNode)r.Tag).Item == row);
        grid.CurrentCell = tube.Cells["name"];
        page.ChangeParameters(AssemblyPage.ParameterView.Tubes);
        tube.Cells[0].Value = true;
        Check(grid.Columns["chamfers"].Visible && grid.Columns["threads"].Visible &&
            !tube.Cells["threads"].ReadOnly && !tube.Cells["chamfers"].ReadOnly &&
            tube.Cells["threads"].Value is false && tube.Cells["chamfers"].Value is false,
            "Tube controls unavailable or selected by default");
        page.ChangeParameters(AssemblyPage.ParameterView.Off);
        var export = controls.OfType<CommandButton>().Single(b => b.Text == "Выгрузить выбранное (1)");
        void WaitUntil(Func<bool> ready)
        {
            var watch = Stopwatch.StartNew();
            while (!ready() && watch.Elapsed.TotalSeconds < 120) { Application.DoEvents(); Thread.Sleep(15); }
            Check(ready(), "Timed out");
            Application.DoEvents();
        }
        WaitUntil(() => preview.Ready);
        string[] labels = { "Исходная", "Без фасок", "Без резьб", "Без фасок и резьб" };
        for (int mask = 0; mask < 4; mask++)
        {
            bool chamfer = (mask & 1) != 0, thread = (mask & 2) != 0;
            tube.Cells["chamfers"].Value = chamfer;
            tube.Cells["threads"].Value = thread;
            controls.OfType<CommandButton>().Single(c=>c.Text=="IGES").PerformClick();
            WaitUntil(()=>preview.Ready && !preview.BuildingSheet);
            if (mask is 0 or 3)
            {
                using var picture=new Bitmap(preview.Width,preview.Height);
                preview.DrawToBitmap(picture,preview.ClientRectangle);
                picture.Save(Path.Combine(output,$"sizes-{mask}.png"));
            }
            path.Text = Path.Combine(dir.FullName, labels[mask]);
            export.PerformClick();
            WaitUntil(() => !page.Busy);
            // Stay on the assembly tab. Pausing for a tab switch here would also
            // suspend the next IGES preview while the test waits for it.
            WaitUntil(() => !page.Measuring);
            string info = tube.Cells["select"].ToolTipText;
            Console.WriteLine(info);
            Check(info.Contains("До ·") && info.Contains("После ·"),"Missing IGES size comparison");
            Check(info.Contains("по материалу") || info.Contains("Сечение отличается") ||
                info.Contains("Сечение не подтверждено"),"Missing material check for a round pipe");
            Check(info.Contains("Исключено операций фаски") == chamfer && info.Contains("Исключено резьб") == thread &&
                File.Exists(Directory.GetFiles(path.Text, "*.igs").Single()), "Unexpected tube export");
            Check(hash == Hash() && intact(), "Modified inputs or leaked model");
            if (mask == 3)
            {
                using var image = new Bitmap(page.Width, page.Height);
                page.DrawToBitmap(image, page.ClientRectangle);
                image.Save(Path.Combine(output, "tube.png"));
            }
        }
        Console.WriteLine("PASS: 4 pipe variants, source hash unchanged. " + dir.FullName);
    }
}
