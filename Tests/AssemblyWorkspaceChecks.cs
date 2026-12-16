using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void ClickAssemblyCommand(AssemblyPage page, string button, string prefix)
    {
        var menu = PageField<ContextMenuStrip>(page,"commandMenu");
        menu.Opacity = 0;
        var command = PageField<CommandButton>(page,button);
        command.PerformClick();
        Check(menu.Visible && menu.SourceControl == command, "Menu not available: " + button);
        menu.Items.OfType<ToolStripMenuItem>().Single(entry =>
            entry.Text.StartsWith(prefix,StringComparison.Ordinal)).PerformClick();
    }

    private static void CheckAssemblyWorkspace()
    {
        const string issue = "Гиб 1 · до кромки 10 мм, минимум 12 мм";
        var data = new AssemblyComposition();
        var root = data.Add(new ComponentRow { Kind=ComponentKind.Product, Name="Бак", Marking="Т.01" });
        var plate = data.Add(new ComponentRow { Kind=ComponentKind.Part, Name="Уголок", Marking="Т.01.01",
            Sheet=true, HasBends=true, Unfold=true, NoDrawing=true, Dimensions="125,0 × 245,0",
            Material="Лист 2 ГОСТ 19903-2015;08Х18Н10 (AISI 304)", SheetIssues=new[]{issue} },root);
        var flat = data.Add(new ComponentRow { Kind=ComponentKind.Part, Name="Пластина", Marking="Т.01.02",
            Sheet=true, HasBends=false, Unfold=true, Dimensions="60,0 × 40,0", Material="Лист 3;Ст3" },root);
        var tube = data.Add(new ComponentRow { Kind=ComponentKind.Part, Name="Стойка", Marking="Т.01.03",
            Material="Труба 60х3 08Х18Н10", Dimensions="500,0", TubeFeatures=(1,1) },root);
        using var form = new Form { Opacity=0, ShowInTaskbar=false };
        using var tabs = new TabControl { Dock=DockStyle.Fill };
        var page = new AssemblyPage(autosave:false);
        var grid = PageField<AssemblyGrid>(page,"table");
        var pane = PageField<AssemblyPreview>(page,"preview");
        var filter = PageField<OptionCheck>(page,"onlyIssues");
        var search = PageField<TextBox>(page,"search");
        var export = PageField<CommandButton>(page,"export");
        var all = PageField<CommandButton>(page,"exportAll");
        DataGridViewRow Row(ComponentNode node) => grid.Rows.Cast<DataGridViewRow>().Single(r => r.Tag == node);
        void Resize(int w)
        {
            form.ClientSize = new Size(grid.HeaderPixels(w),grid.HeaderPixels(660));
            Application.DoEvents();
        }
        tabs.TabPages.Add(page);
        form.Controls.Add(tabs);
        form.Show();
        Resize(1070);
        page.Display(data,false);
        pane.Paused = true;
        grid.CurrentCell = Row(plate).Cells["name"];
        Check(Row(plate).Cells["name"].ToolTipText.StartsWith(BlankIcons.Caption(BlankKind.BentSheet)) &&
            Row(flat).Cells["name"].ToolTipText.StartsWith(BlankIcons.Caption(BlankKind.Plate)) &&
            Row(tube).Cells["name"].ToolTipText.StartsWith(BlankIcons.Caption(BlankKind.RoundTube)) &&
            Row(plate).Cells["name"].Style.Padding.Left>=grid.HeaderPixels(29) &&
            grid.CopyValue(false)==plate.Item.DisplayName,"Details and blanks use the same symbols without editing names");
        Check(pane.Visible && !grid.Columns["angles"].Visible && !grid.Columns["mark"].Visible &&
            grid.Columns["result"].Displayed && Row(plate).Cells["name"].FormattedValue.ToString()!.Contains("Т.01.01 БЧ") &&
            Row(plate).Cells["result"].Value.Equals(issue) && PageField<Label>(page,"detail").Text.Contains(issue) &&
            !Row(plate).Cells["material"].FormattedValue.ToString()!.Contains("19903") &&
            grid.CopyValue(true).Contains("19903") && grid.CopyValue(true).Contains("Т.01.01 БЧ"),
            "Compact view must keep the original data and render the selected issue");
        Check(all.Visible && !export.Visible,"One primary export action at startup");
        Row(plate).Cells[0].Value=true;
        Row(tube).Cells[0].Value=true;
        Check(!all.Visible && export.Visible && export.Text.Contains("(2)"),"Selected export scope");
        PageField<CommandButton>(page,"parameters").PerformClick();
        Check(!pane.Visible && grid.Columns["name"].Frozen && grid.Columns["angles"].Visible && !grid.Columns["threads"].Visible &&
            !Row(tube).Visible && Row(plate).Visible && Row(flat).Visible,"Sheet parameters only");
        Check(!grid.Columns["rightAngles"].Visible && grid.Columns["angles"].HeaderText=="Углы гиба" &&
            grid.Columns["select"].HeaderText=="Выгрузить","Single bend-annotation selector");
        void ClickOption(string key)
        {
            var cell=Row(plate).Cells[key];
            grid.CurrentCell=cell;
            var args=new DataGridViewCellMouseEventArgs(cell.ColumnIndex,cell.RowIndex,4,4,
                new MouseEventArgs(MouseButtons.Left,1,4,4,0));
            typeof(DataGridView).GetMethod("OnCellMouseClick",System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!.Invoke(grid,new object[]{args});
        }
        var choices=PageField<ContextMenuStrip>(page,"commandMenu");
        choices.Opacity=0;
        foreach (int option in new[]{2,1,0})
        {
            ClickOption("angles");
            Check(choices.Visible && choices.Items.Count==3,"Bend mode popup");
            choices.Items[option].PerformClick();
            choices.Close();
            Check((Row(plate).Cells["angles"].Value is true)==(option!=0) &&
                (Row(plate).Cells["rightAngles"].Value is true)==(option==2),"Set bend mode "+option);
        }
        ClickOption("frw");
        Check(Row(plate).Cells["frw"].Value is true,"Fragment switch");
        ClickOption("frw");
        var menu=grid.Columns["marking"].HeaderCell.ContextMenuStrip;
        menu.Items[7].PerformClick();
        Check(Row(plate).Cells["marking"].Value is true && Row(flat).Cells["marking"].Value is false,
            "Bulk setting for marked sheets changed another row");
        PageField<CommandButton>(page,"tubes").PerformClick();
        Check(!grid.Columns["angles"].Visible && grid.Columns["threads"].Visible && Row(tube).Visible &&
            !Row(plate).Visible,"Tube parameters only");
        Row(tube).Cells["threads"].Value=true;
        ClickHeader(grid,"select");
        Check(Row(plate).Cells[0].Value is true && Row(tube).Cells[0].Value is false,"Group select changed a hidden sheet");
        PageField<CommandButton>(page,"parameters").PerformClick();
        Check(pane.Visible && grid.CurrentRow == Row(plate) && Row(plate).Cells["marking"].Value is true &&
            Row(tube).Cells["threads"].Value is true,"Return to component lost export settings");
        search.Text="19903";
        filter.Checked=true;
        Check(Row(plate).Visible && !Row(flat).Visible && !Row(tube).Visible, "Search must use the complete material");
        page.ChangeParameters(AssemblyPage.ParameterView.Sheets);
        page.ChangeParameters(AssemblyPage.ParameterView.Off);
        Check(filter.Checked && search.Text=="19903" && grid.CurrentRow==Row(plate),"Lost search on return");
        filter.Checked=false;
        search.Clear();
        foreach (int width in new[]{690,465,940,1100})
        {
            Resize(width);
            Check(grid.Columns["result"].Displayed && grid.GetCellDisplayRectangle(grid.Columns["result"].Index,-1,true).Width
                >=grid.Columns["result"].Width-2 && export.Height>=export.Font.Height,
                "Narrow layout clipped diagnostics or export at "+width);
        }
        ClickAssemblyCommand(page,"exportMenu","Папка выгрузки");
        Check(PageField<TextBox>(page,"folder").Visible,"Folder editor must remain available");
        var output=PageField<TextBox>(page,"folder");
        var openDir=PageField<CommandButton>(page,"openFolder");
        var path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        output.Text=path;
        Check(openDir.Visible && !openDir.Enabled && !System.IO.Directory.Exists(path),"Missing folder must not be created");
        var created=System.IO.Directory.CreateDirectory(ExportFiles.ProductFolder(path,data.Product));
        try
        {
            output.Text=created.FullName;
            Check(openDir.Enabled,"Open an existing product folder");
        }
        finally { created.Delete();System.IO.Directory.Delete(path); }
        PageField<CommandButton>(page,"viewMenu").PerformClick();
        PageField<OptionCheck>(page,"detailed").Checked=true;
        PageField<ComboBox>(page,"view").SelectedIndex=1;
        Check(grid.Columns["mark"].Visible && grid.Columns["drawing"].Visible && !grid.Columns["local"].Visible,
            "Detailed summary columns");
        var prefs=new Preferences();
        page.SaveView(prefs);
        using var restored = new AssemblyPage(autosave:false,preferences:prefs);
        Check(PageField<OptionCheck>(restored,"detailed").Checked &&
            PageField<ComboBox>(restored,"view").SelectedIndex==1, "Saved layout did not restore");
        form.Close();
        Console.WriteLine("PASS: compact workspace, split export, sheet/tube groups, marked-only settings, search, DPI and view preferences.");
    }
}
