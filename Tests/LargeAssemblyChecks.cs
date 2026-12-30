using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckLargeAssemblyGrid(string folder)
    {
        var data = new AssemblyComposition();
        var root = data.Add(new ComponentRow { Kind = ComponentKind.Product, Name = "Учебный стенд", Marking = "УЧ.00" });
        var branch = data.Add(new ComponentRow { Kind = ComponentKind.Assembly, Name = "Секция", Marking = "УЧ.01" }, root);
        ComponentRow Part(int i) => new()
        {
            Kind = ComponentKind.Part, Marking = "УЧ.01." + i.ToString("000"), FileName = "Пример" + i + ".m3d",
            Name = i == 120 ? "Опорная пластина с длинным наименованием для проверки переноса строк" :
                i % 2 == 0 ? "Пластина" : i > 130 ? "Уголок для проверки прокрутки после переноса длинной строки" : "Уголок",
            Material = "Лист 2;Ст3", Sheet = true, Unfold = true, Dimensions = "120 × 80",
            SheetIssues = i == 120 ? new[] { new ReviewIssue("Проверить зазор") } : Array.Empty<ReviewIssue>()
        };
        for (int i = 1; i <= 160; i++) data.Add(Part(i), branch);
        var repeated = data.Add(Part(1), root);
        using var form = TestWindow(1090, 720);
        using var tabs = new TabControl { Dock = DockStyle.Fill };
        var page = new AssemblyPage(settingsFolder: folder, autosave: false);
        tabs.TabPages.Add(page);
        form.Controls.Add(tabs);
        form.Show();
        PageField<AssemblyPreview>(page, "preview").Paused = true;
        page.Display(data);
        var table = PageField<AssemblyGrid>(page, "table");
        var search = PageField<TextBox>(page, "search");
        var filter = PageField<OptionCheck>(page, "onlyIssues");
        var rows = table.Rows.Cast<DataGridViewRow>().ToArray();
        var original = rows.Single(row => row.Tag == repeated);
        var longRow = rows.Single(row => row.Tag is ComponentNode n && n.Item.Marking == "УЧ.01.120");
        Check(rows.Count(row => row.Tag is ComponentNode n && n.Item == repeated.Item) == 2,
            "Expected two occurrences of a single item");
        table.CurrentCell = original.Cells["name"];
        var menu = table.Columns["select"].HeaderCell.ContextMenuStrip.Items;
        menu[1].PerformClick();
        search.Text = "пластина";
        Check(rows.Count(row => row.Visible && row.Tag is ComponentNode n && n.Item.CanDxf) == 80 &&
            !original.Visible && PageField<Label>(page, "status").Text.Contains("скрыто поиском 80"),
            "Filter counts hidden positions once across branches");
        menu[5].PerformClick();
        search.Text = "нет совпадений";
        Check(table.CurrentCell == null && rows.All(row => !row.Visible && row.ContextMenuStrip == null),
            "An empty search must release the current menu target");
        search.Clear();
        Check(table.CurrentRow == original && table.Rows.Cast<DataGridViewRow>().SequenceEqual(rows) &&
            rows.All(row => row.Visible) && rows.Where(row => row.Tag is ComponentNode n && n.Item.CanDxf)
                .All(row => (row.Cells["select"].Value is true) == ((ComponentNode)row.Tag).Item.Name.StartsWith("Уголок", StringComparison.Ordinal)) &&
            original.ContextMenuStrip == table.RowMenu && rows.Count(row => row.ContextMenuStrip != null) == 1,
            "Filter roundtrip must preserve rows, context menus, export selection and original occurrence");
        filter.Checked = true;
        Check(table.CurrentRow == longRow && longRow.Visible && !original.Visible &&
            longRow.ContextMenuStrip == table.RowMenu && original.ContextMenuStrip == null &&
            longRow.Cells["result"].ToolTipText.Contains("Проверить зазор"), "Issue details after mass filter");
        filter.Checked = false;
        Check(table.CurrentRow == original && original.Visible, "Restore the exact item after issue filter");
        foreach (int width in new[] { 480, 1090 })
        {
            form.ClientSize = new Size(form.Dp(width), form.Dp(650));
            table.FirstDisplayedScrollingRowIndex = longRow.Index;
            Application.DoEvents();
            Check(longRow.Displayed && longRow.Height >= longRow.GetPreferredHeight(longRow.Index,
                DataGridViewAutoSizeRowMode.AllCellsExceptHeader, true),
                "A newly visible name or warning was cropped at width " + width);
        }
        var parent = rows.Single(row => row.Tag == branch);
        void Fold(Keys key)
        {
            var press = new KeyEventArgs(key);
            typeof(DataGridView).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!.Invoke(table, new object[] { press });
            Check(press.Handled && table.CurrentRow == parent, "Folding moved the current row");
        }
        table.CurrentCell = parent.Cells["name"];
        Fold(Keys.Left);
        Check(!longRow.Visible && original.Visible, "Collapse a branch without hiding its sibling");
        search.Text = "пластина";
        Check(longRow.Visible && parent.Visible && !original.Visible, "Search inside a collapsed branch");
        search.Clear();
        Check(!longRow.Visible && table.CurrentRow == parent, "Clearing search lost the collapsed branch");
        void FindIssue(Keys keys)
        {
            var command=typeof(AssemblyPage).GetMethod("ProcessCmdKey",System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!;
            Check((bool)command.Invoke(page,new object[]{new Message(),keys}),"Issue shortcut handled");
            Application.DoEvents();
        }
        FindIssue(Keys.F8);
        Check(longRow.Visible && table.CurrentRow==longRow && longRow.Displayed &&
            !filter.Checked && search.TextLength==0,"Go to an issue inside a collapsed branch");
        table.CurrentCell=parent.Cells["name"];
        Fold(Keys.Left);
        Fold(Keys.Right);
        Check(rows.All(row => row.Visible), "Reopen a large branch");
        ClickHeader(table, "name");
        var sorted = table.Rows.Cast<DataGridViewRow>().ToArray();
        Check(!sorted.SequenceEqual(rows), "Fixture must change order when sorted");
        table.CurrentCell = original.Cells["name"];
        search.Text = "пластина";
        search.Clear();
        Application.DoEvents();
        Check(sorted.SequenceEqual(table.Rows.Cast<DataGridViewRow>()) && table.CurrentRow == original &&
            table.Columns["name"].HeaderCell.SortGlyphDirection == SortOrder.Ascending && original.Displayed,
            "Filtering must preserve the sorted rows, current occurrence and visibility after wrapping");
        ClickHeader(table, "name");
        ClickHeader(table, "name");
        Check(rows.SequenceEqual(table.Rows.Cast<DataGridViewRow>()), "Reset original order after filtering");
        search.Text = "уголок";
        var reverse = new KeyEventArgs(Keys.Shift | Keys.Enter);
        typeof(Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.Invoke(search, new object[] { reverse });
        Application.DoEvents();
        Check(reverse.SuppressKeyPress && table.CurrentRow == original && original.Displayed,
            "Backward search must show the last matching occurrence");
        search.Clear();
        menu[2].PerformClick();
        Check(!rows.Any(row => row.Cells["select"].Value is true), "Clear repeated selection");
        page.Display(null);
        Check(table.Rows.Count == 0 && search.TextLength == 0 && rows.All(row => row.ContextMenuStrip == null),
            "Cleared rows must not remain subscribed to the shared menu");
        repeated.Item.SheetIssues=new[]{new ReviewIssue("Проверить вырез",IssueLevel.Error)};
        page.Display(data);
        FindIssue(Keys.F8);
        var firstIssue=table.CurrentRow;
        FindIssue(Keys.F8);
        Check(firstIssue!=null && firstIssue!=table.CurrentRow && firstIssue.Tag is ComponentNode first &&
            table.CurrentRow?.Tag is ComponentNode second && first.Item!=second.Item,
            "Walk distinct issues without repeating a component in another branch");
        FindIssue(Keys.Shift|Keys.F8);
        Check(table.CurrentRow==firstIssue,"Navigate backwards in the visible order");
        search.Text="пласт";
        search.Text+="ина";
        FindIssue(Keys.Shift|Keys.F8);
        Check(table.CurrentRow?.Tag is ComponentNode found && found.Item.Marking=="УЧ.01.120" &&
            search.Text=="пластина","Issue navigation must stay inside current search results");
        search.Text="вне списка";
        FindIssue(Keys.F8);
        Check(table.CurrentRow==null && PageField<Label>(page,"status").Text.Contains("нет позиций"),
            "Empty filtered result does not select a hidden item");
        search.Clear();
        Check(table.CurrentRow?.ContextMenuStrip == table.RowMenu && rows.All(row => row.ContextMenuStrip == null),
            "Only the new composition may use the context menu");
        page.Display(null);
        Console.WriteLine("PASS: large grid, repeated positions, menu lifetime, empty search, bulk selection, issue filter and row wrapping.");
    }
}
