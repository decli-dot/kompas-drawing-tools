using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckComponentOpening(string folder)
    {
        var data = new AssemblyComposition();
        var root = data.Add(new ComponentRow { Kind = ComponentKind.Product, Name = "Бак",
            FileName = Path.Combine(folder, "Бак.a3d") });
        var branch = data.Add(new ComponentRow { Kind = ComponentKind.Assembly, Name = "Узел",
            FileName = Path.Combine(folder, "узел.A3D") }, root);
        var part = data.Add(new ComponentRow { Kind = ComponentKind.Part, Name = "Планка", Marking = "А.01-01",
            Sheet = true, Dimensions = "100 × 30", Material = "Лист 3;Ст3", Embodiment = 1,
            FileName = Path.Combine(folder, "планка.m3d"), SheetIssues = new[] { new ReviewIssue("Гиб 1 · до кромки 10 мм",IssueLevel.Error) } }, branch);
        var body = data.Add(new ComponentRow { Kind = ComponentKind.Body, Name = "Тело", BodyId = 3,
            FileName = part.Item.FileName }, part);
        var local = data.Add(new ComponentRow { Kind = ComponentKind.Part, Name = "Местная",
            FileName = branch.Item.FileName + "|Местная" }, branch);
        var lost = data.Add(new ComponentRow { Kind = ComponentKind.Part, Name = "Стойка",
            FileName = Path.Combine(folder, "нет.m3d"), MissingLink = true, Problem = "Нет файла модели" }, root);
        Check(KompasAssembly.ComponentFile(body) == part.Item.FileName && body.ModelOwner.Item.Embodiment == 1 &&
              KompasAssembly.ComponentFile(local) == branch.Item.FileName, "Route body and local component to their owners");
        var wrong = new ComponentNode(new ComponentRow { Kind = ComponentKind.Part,
            FileName = Path.Combine(folder, "деталь.m3d.exe") }, root);
        foreach (var invalid in new[] { lost, wrong })
        {
            try { KompasAssembly.ComponentFile(invalid); throw new InvalidOperationException("Invalid model was accepted"); }
            catch (UserInputException) { }
        }

        using var host = new Form { Opacity = 0, ShowInTaskbar = false, ClientSize = new Size(710, 585) };
        using var tabs = new TabControl { Dock = DockStyle.Fill };
        var page = new AssemblyPage(autosave: false);
        tabs.TabPages.Add(page);
        host.Controls.Add(tabs);
        host.Show();
        page.Display(data, false);
        var grid = PageField<AssemblyGrid>(page, "table");
        var back = PageField<LinkLabel>(page, "backToProduct");
        var preview = PageField<AssemblyPreview>(page, "preview");
        var status = PageField<Label>(page, "status");
        var filter = PageField<OptionCheck>(page, "onlyIssues");
        DataGridViewRow Row(ComponentNode node) => grid.Rows.Cast<DataGridViewRow>().Single(r => r.Tag == node);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var target = Row(part);
        grid.CurrentCell = target.Cells["name"];
        target.Cells["select"].Value = true;
        typeof(AssemblyGrid).GetMethod("OnCellMouseDown", flags)!.Invoke(grid, new object[] {
            new DataGridViewCellMouseEventArgs(grid.Columns["result"].Index, Row(lost).Index, 3, 3,
                new MouseEventArgs(MouseButtons.Right, 1, 3, 3, 0)) });
        Check(grid.CurrentRow == Row(lost) && grid.CurrentRow.ContextMenuStrip == grid.RowMenu,
            "Right click must use the clicked row, not the checked part");
        grid.RowMenu.Items[0].PerformClick();
        Check(!page.Busy && status.Text.Contains("Восстановить связи"), "Missing model must not launch CAD");
        status.Text = "";
        typeof(AssemblyGrid).GetMethod("ProcessCmdKey", flags)!.Invoke(grid,
            new object[] { new Message(), Keys.Control | Keys.Enter });
        Check(!page.Busy && status.Text.Contains("Восстановить связи"), "Open component shortcut");
        filter.Checked = true;
        grid.CurrentCell = target.Cells["result"];
        foreach (bool away in new[] { true, false })
        {
            page.NavigateModel(part.Item.Description, !away, _ => (away, "Модель", "", 0));
            var timer = Stopwatch.StartNew();
            while (page.Busy && timer.Elapsed.TotalSeconds < 8) { Application.DoEvents(); Thread.Sleep(5); }
            Check(!page.Busy && back.Visible == away && preview.WaitingForAssembly == away &&
                  grid.CurrentRow == target && filter.Checked && target.Cells["select"].Value is true &&
                  target.Cells["result"].Value.ToString()!.Contains("Гиб 1"),
                "Opening the component or resuming the assembly lost context");
        }
        Console.WriteLine("PASS: component open menu, shortcut, owners, missing models, return and selection.");
    }
}
