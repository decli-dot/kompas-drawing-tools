using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckModelLinks(string folder)
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetFullPath(folder), "links-" + Guid.NewGuid().ToString("N")));
        try { TestLinkSearch(dir.FullName); }
        finally { dir.Delete(true); }
    }

    private static void TestLinkSearch(string folder)
    {
        var home = Directory.CreateDirectory(Path.Combine(folder, "Ёмкость")).FullName;
        string FileIn(string relative)
        {
            var path = Path.Combine(home, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "fixture");
            return path;
        }
        var tree = new AssemblyComposition();
        string product = FileIn("Бак.a3d");
        var root = tree.Add(new ComponentRow { Kind = ComponentKind.Product, FileName = product });
        ComponentRow Lost(string code) => new() { Kind = ComponentKind.Part, MissingLink = true,
            Marking = code, FileName = @"Z:\Старый путь\Муфта.m3d" };
        tree.Add(Lost("Т.001"), root);
        tree.Add(Lost("Т.001"), root);
        tree.Add(Lost("Т.001-01"), root);
        tree.Add(new ComponentRow { Kind = ComponentKind.Part, FileName = @"Z:\Кольцо.m3d",
            Marking = "Т.002", MissingLink = true }, root);
        tree.Add(new ComponentRow { Kind = ComponentKind.Part, FileName = @"Z:\Профиль.m3d" }, root);
        FileIn("Профиль.m3d");
        FileIn("Муфта.a3d");
        FileIn("Муфта-01.m3d");
        FileIn(@"3D\Боковой\Муфта.m3d.bak");
        File.WriteAllText(Path.Combine(folder,"Муфта.m3d"),"outside");
        var empty = ModelLinkSearch.Find(tree, default);
        Check(!empty.Found && empty.Links.Count == 2, "Found an unrelated file");
        string unique = FileIn(@"3D\Модели\МУФТА.M3D");
        var search = ModelLinkSearch.Find(tree, default);
        var link = search.Links.Single(l => l.Matches.Any());
        var candidate = link.Matches.Single();
        Check(candidate.Path == unique && candidate.Current(search.Root) && link.Markings.Count == 3 &&
            !link.HasAllMarkings(new[] { "Т.001" }) && link.HasAllMarkings(new[] { "Т.001", "Т.001-01" }),
            "Nested file, spelling or embodiment mismatch");
        CommandButton Apply(Form form) => Descendants(form).OfType<CommandButton>().Single(b => b.Text != "Отмена");
        using (var dialog = ProductionDialog.Links(product, search))
        {
            dialog.Opacity = 0;
            dialog.Show();
            Check(Apply(dialog).Enabled, "Single match should be proposed");
            dialog.CancelButton!.PerformClick();
            Check(dialog.Tag == null && tree.Rows.Count(r => r.MissingLink) == 3, "Cancel changed the composition");
        }
        string duplicate = FileIn("Муфта.m3d");
        var many = ModelLinkSearch.Find(tree, default);
        var ambiguous = many.Links.Single(l => l.Matches.Count == 2);
        using (var dialog = ProductionDialog.Links(product, many))
        {
            dialog.Opacity = 0;
            dialog.Show();
            var grid = Descendants(dialog).OfType<DataGridView>().Single();
            Check(!Apply(dialog).Enabled && dialog.AcceptButton==null, "Ambiguous paths must not be preselected");
            dialog.Size=dialog.MinimumSize;
            var row = grid.Rows.Cast<DataGridViewRow>().Single(r => r.Tag == ambiguous);
            row.Cells[1].Value = ambiguous.Matches.Single(f => f.Path == duplicate).Relative;
            grid.CurrentCell=row.Cells[0];
            var target=Descendants(dialog).OfType<TextBox>().Single(t=>t.AccessibleName=="Новый путь");
            target.Focus();
            Check(Apply(dialog).Enabled && target.Text==duplicate && target.SelectedText==duplicate,
                "Full replacement path must be available for copying before confirmation");
            Apply(dialog).PerformClick();
            Check(dialog.Tag is Dictionary<LostModel, ModelCandidate> selected && selected.Count == 1 &&
                selected[ambiguous].Path == duplicate, "Did not keep explicit choice");
        }
        // Exercise the actual refresh and manual search paths without a COM
        // server. Both dialogs are dismissed before any write is requested.
        using (var host = new Form { Width = 720, Height = 620, Opacity = 0, ShowInTaskbar = false })
        using (var timer = new System.Windows.Forms.Timer { Interval = 25 })
        {
            var page = new AssemblyPage(autosave: false);
            var tabs = new TabControl { Dock = DockStyle.Fill };
            tabs.TabPages.Add(page);
            host.Controls.Add(tabs);
            host.Show();
            int prompts = 0;
            timer.Tick += (_, _) =>
            {
                var popup = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Text == "Восстановить связи с моделями");
                if (popup == null) return;
                popup.Opacity = 0;
                prompts++;
                popup.CancelButton!.PerformClick();
            };
            timer.Start();
            void WaitForSearch()
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (page.Busy && watch.Elapsed.TotalSeconds < 10) { Application.DoEvents(); Thread.Sleep(5); }
                Check(!page.Busy, "Link search timed out");
            }
            page.ReadComposition("Тест", "Чтение", _ => tree);
            WaitForSearch();
            Check(prompts == 1, "No automatic link prompt on read");
            typeof(AssemblyPage).GetMethod("FindLinks", System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Instance)!.Invoke(page, null);
            WaitForSearch();
            Check(prompts == 2, "Manual link search after dismissal");
            host.Close();
        }
        File.AppendAllText(unique, "changed");
        Check(!candidate.Current(search.Root), "Changed file still eligible");
        string sub = FileIn(@"Подсборки\Узел.a3d");
        var nested = tree.Add(new ComponentRow { Kind = ComponentKind.Assembly, FileName = sub }, root);
        tree.Add(Lost("Т.001"), nested);
        var owners = ModelLinkSearch.Find(tree, default);
        Check(owners.Links.Single(l => l.Owner == sub).Markings.Count == 1 &&
            owners.Links.Single(l => l.Owner == product && l.Matches.Any()).Markings.Count == 3,
            "Mixed parent and subassembly links");
        try { ModelLinkSearch.Find(tree, new CancellationToken(true)); throw new Exception("Search ignored cancellation"); }
        catch (OperationCanceledException) { }
        Console.WriteLine("PASS: model link search, exact paths, grouped occurrences, ambiguous choices, stale files and cancellation.");
    }
}
