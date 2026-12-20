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
        var arrow = PageField<CommandButton>(page, "exportMenu");
        var mark = PageField<CommandButton>(page, "markMenu");
        var sourceState = PageField<Label>(page, "sourceState");
        var sourceAction = PageField<CommandButton>(page, "sourceAction");
        void CheckAction(CommandButton action)
        {
            var bar = action.Parent!;
            Check(action.Visible && action.Enabled && mark.Visible && arrow.Visible &&
                bar.ClientRectangle.Contains(action.Bounds) && bar.ClientRectangle.Contains(arrow.Bounds) &&
                action.Width >= action.GetPreferredSize(Size.Empty).Width && mark.Right < action.Left &&
                arrow.Left - action.Right == grid.HeaderPixels(1) &&
                bar.GetChildAtPoint(new Point(action.Left + 4, action.Top + action.Height/2), GetChildAtPointSkip.Invisible) == action,
                "Split export clipped or intercepted at width " + bar.Width);
        }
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
        page.ShowComposition();
        var picker = PageField<AssemblySourcePicker>(page, "sourcePicker");
        Check(PageField<CommandButton>(page, "openFolder").Icon == Symbol.OpenFolder &&
            picker.Browse.Icon == Symbol.Folder, "Choose file and open existing folder need distinct actions");
        var package = new AssemblyPackagePage(null, _=>{});
        tabs.TabPages.Add(package);
        var other = Descendants(package).OfType<AssemblySourcePicker>().Single();
        foreach (int width in new[]{1070, 480})
        {
            Resize(width);
            Check(!page.Busy && !page.Measuring && !grid.Visible && !pane.Visible &&
                !search.Visible && !all.Visible && picker.Visible && picker.Enabled,
                "The initial tab must wait for a source before connecting to KOMPAS");
            var active = picker.Active;
            var browse = picker.Browse;
            Check(picker.Controls.OfType<Label>().Single().Text=="Выберите исходный документ" &&
                picker.Controls.OfType<CommandButton>().Count()==2 &&
                active.Text=="Из открытого документа" && browse.Text=="Открыть документ…" &&
                active.Visible && browse.Visible && (active.Top==browse.Top && active.Right<browse.Left ||
                    active.Left==browse.Left && active.Bottom<browse.Top) &&
                active.Width==browse.Width && active.Width>=active.GetPreferredSize(Size.Empty).Width &&
                browse.Width>=browse.GetPreferredSize(Size.Empty).Width &&
                Math.Abs(active.Left-(picker.Width-browse.Right))<=1,
                "The initial buttons must be centered, legible, and equally wide");
            tabs.SelectedTab = package;
            Application.DoEvents();
            Check(other.Visible && other.Active.Height==active.Height && other.Browse.Height==browse.Height &&
                other.Browse.Text=="Открыть сборку…" && other.Active.Text=="Из активной сборки",
                "Package commands must stay assembly-only");
            tabs.SelectedTab = page;
            page.ShowComposition();
            Application.DoEvents();
        }
        Resize(1070);
        page.Display(data);
        tabs.SelectedTab = package;
        tabs.SelectedTab = page;
        page.ShowComposition();
        Check(!page.Busy && !picker.Visible && grid.Visible && grid.Rows.Count>0 &&
            PageField<AssemblyComposition>(page, "composition")==data, "Keep current assembly when returning to tab");
        page.Display(null);
        Check(picker.Visible && picker.Enabled && !grid.Visible && !pane.Visible,
            "Closing a saved version must restore the initial choices");
        Console.WriteLine("PASS: document picker, assembly-only package, explicit first read, tab return and reset.");
        var modelMenu=PageField<ContextMenuStrip>(page,"commandMenu");
        var open=PageField<CommandButton>(page,"open");
        bool Offers(string text)
        {
            open.PerformClick();
            bool found=modelMenu.Items.OfType<ToolStripMenuItem>().Any(x=>x.Enabled && x.Text==text);
            modelMenu.Close();
            return found;
        }
        Check(Offers("DXF из открытой детали…"),"Single-part command must work before any A3D is loaded");
        Check(Offers("Открыть документ…") && Offers("Из открытого документа"),"Model menu and startup choices");
        foreach (var sample in new[] { (plate.Item,true,false), (tube.Item,false,true),
            (new ComponentRow {Kind=ComponentKind.Part,Name="Вал",Material="Сталь 45"},false,false) })
        {
            var (item, dxf, iges) = sample;
            var single = new AssemblyComposition();
            var rootPart = single.Add(item);
            single.ExplainMissingLinks();
            page.Display(single);
            Check(single.StandalonePart && single.PositionCount==1 && single.UniqueComponents.Single()==rootPart &&
                single.Positions.Single()==item && item.Quantity==1 && item.CanDxf==dxf && item.CanIges==iges &&
                all.Enabled==(dxf || iges) && all.Visible==(dxf || iges) &&
                (!dxf || all.Text=="Выгрузить DXF") && (!iges || all.Text=="Выгрузить IGES") &&
                Offers("DXF из открытой детали…")==dxf && grid.Visible && grid.Rows.Count==1 && grid.Rows[0].Tag==rootPart &&
                open.Text=="Деталь ▾" && !Offers("Восстановить связи…") && !Offers("Сверить спецификации A3D и CDW…"),
                "Standalone M3D must have one row, native capabilities and only applicable actions");
            if (dxf || iges)
            {
                Resize(415);
                CheckAction(all);
                grid.Rows[0].Cells["select"].Value = true;
                CheckAction(export);
                grid.Rows[0].Cells["select"].Value = false;
                Resize(1070);
            }
            else
            {
                arrow.PerformClick();
                Check(arrow.Visible && arrow.Text=="Папка и настройки ▾" && !mark.Visible && !export.Visible &&
                    modelMenu.Visible && !modelMenu.Items.OfType<ToolStripMenuItem>().Any(m=>m.Text.StartsWith("Выгрузить")) &&
                    PageField<Label>(page,"status").Text.Contains("нет DXF или IGES"),
                    "A part without export formats must offer folder and settings only");
                modelMenu.Close();
            }
            var viewMode=PageField<ComboBox>(page,"view");
            viewMode.SelectedIndex=1;
            Check(grid.Rows.Cast<DataGridViewRow>().Count(r=>r.Tag==rootPart)==1,"Standalone part lost in summary");
            viewMode.SelectedIndex=0;
            Check(AssemblyVersion.Capture(single,_=>"model",new System.Collections.Generic.Dictionary<ComponentRow,ExportOptions>())
                .Items.Count==1,"Missing standalone part in a version");
        }
        page.Display(null);
        Console.WriteLine("PASS: standalone sheet DXF, tube IGES, review-only part, summary and versions.");
        const string why="Почему остановлена выгрузка…";
        AssemblyComposition Recalculated()
        {
            var result=new AssemblyComposition();
            result.Add(new ComponentRow { Kind=ComponentKind.Product, Name="Узел", FileName=@"C:\test\root.a3d" });
            result.RecordSources(new(),true,true,true,true);
            return result;
        }
        const string ignore="Игнорировать изменения";
        // A null decision means that even a single source prompt is unexpected.
        void CheckSourcePrompt(Action trigger, bool? allow, params string[] expected)
        {
            bool valid = true;
            int prompts = 0;
            using var timer = new Timer { Interval=25 };
            timer.Tick += (_,_) =>
            {
                var dialog=Application.OpenForms.OfType<ContentDialog>().FirstOrDefault();
                if (dialog==null) return;
                dialog.Opacity=0;
                prompts++;
                var buttons=Descendants(dialog).OfType<CommandButton>().ToArray();
                var button=buttons.FirstOrDefault(b=>b.Text==ignore);
                var message=string.Join(" ",Descendants(dialog).OfType<TextBox>().Select(b=>b.Text));
                valid &= expected.All(message.Contains);
                valid &= !page.Busy && dialog.AcceptButton==dialog.CancelButton && button!=null &&
                    buttons.Any(b=>b.Text=="Прочитать с диска") && button.Width>=button.GetPreferredSize(Size.Empty).Width;
                if (allow==true && button!=null) button.PerformClick();
                else dialog.Close();
            };
            timer.Start();
            trigger();
            var watch=System.Diagnostics.Stopwatch.StartNew();
            while (page.Busy && watch.Elapsed.TotalSeconds<10) { Application.DoEvents(); System.Threading.Thread.Sleep(5); }
            Application.DoEvents();
            Check(!page.Busy && valid && prompts==(allow.HasValue?1:0),
                "Offer the source once at read time, never when exporting or redisplaying the same tree");
        }
        var recalculated=Recalculated();
        var sourceStatus=PageField<Label>(page,"status");
        CheckSourcePrompt(()=>page.ReadComposition("Тест","Чтение…",_=>recalculated),false);
        Check(!recalculated.IgnoringAssemblyChanges && sourceStatus.Text==recalculated.SourceNotice && Offers(why),
            "Cancel must keep the warning and guidance for the current assembly");
        CheckSourcePrompt(()=>page.Display(recalculated,true),null);
        CheckSourcePrompt(()=>ClickAssemblyCommand(page,"reportsMenu","Отчёт ПДО"),null);
        Check(!recalculated.IgnoringAssemblyChanges && sourceStatus.Text.Contains("Нажмите здесь"),
            "Blocked export must point back to the source choice without a dialog");
        CheckSourcePrompt(()=>typeof(Control).GetMethod("OnClick",System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.Invoke(sourceStatus,new object[]{EventArgs.Empty}),true);
        Check(recalculated.IgnoringAssemblyChanges && !Offers(why) &&
            PageField<Label>(page,"title").Text.Contains("игнорируются"),"Visible override for the loaded assembly");
        ClickAssemblyCommand(page,"open",ignore);
        Check(!recalculated.IgnoringAssemblyChanges && Offers(why),"The model menu must restore the default guard");
        CheckSourcePrompt(()=>ClickAssemblyCommand(page,"open",ignore),true);
        var nextRead=Recalculated();
        CheckSourcePrompt(()=>page.ReadComposition("Тест","Обновление…",_=>nextRead),true);
        Check(nextRead.IgnoringAssemblyChanges,"The user can approve the new reading immediately");
        Console.WriteLine("PASS: source prompt on read and refresh, defer, no export prompt, status and menu retry.");
        var components=new AssemblyComposition();
        var parent=components.Add(new ComponentRow { Kind=ComponentKind.Product, Name="Изделие", FileName=@"C:\test\main.a3d" });
        var nested=components.Add(new ComponentRow { Kind=ComponentKind.Assembly, Name="Узел", FileName=@"C:\test\sub.a3d" },parent);
        var detail=components.Add(new ComponentRow { Kind=ComponentKind.Part, Name="Вал", FileName=@"C:\test\shaft.m3d" },nested);
        components.RecordSources(new(){nested.Item.FileName,detail.Item.FileName},false,false,false,false);
        CheckSourcePrompt(()=>page.ReadComposition("Тест","Чтение…",_=>components),false,
            "Подсборка · sub.a3d","Деталь · shaft.m3d","геометрия с диска","Проверьте результат");
        Check(!detail.Item.ChangeApproved && Offers(why),"Cancel must block exports for changed children");
        Resize(415);
        void CheckSourceState(string expected)
        {
            Check(sourceAction.Width >= sourceAction.GetPreferredSize(Size.Empty).Width,
                "Truncated source action before search or resize");
            search.Text = "Вал";
            search.Clear();
            filter.Checked = true;
            filter.Checked = false;
            tabs.SelectedTab = package;
            tabs.SelectedTab = page;
            page.ShowComposition();
            Application.DoEvents();
            Check(sourceState.Visible && sourceState.Text == expected && sourceAction.Visible && sourceAction.Enabled &&
                sourceState.Width >= TextRenderer.MeasureText(sourceState.Text, sourceState.Font).Width &&
                sourceAction.Parent!.ClientRectangle.Contains(sourceAction.Bounds),
                "Source choice lost after search, filter and tab switch: " + expected);
        }
        CheckSourceState("Выгрузка заблокирована");
        CheckSourcePrompt(sourceAction.PerformClick,true,"sub.a3d","shaft.m3d");
        CheckSourceState("Изменения игнорируются");
        Check(nested.Item.ChangeApproved && detail.Item.ChangeApproved && !parent.Item.ChangeApproved,
            "A clean head assembly with modified children must also trigger the source choice");
        sourceAction.PerformClick();
        CheckSourceState("Выгрузка заблокирована");
        Resize(1070);
        Check(!detail.Item.ChangeApproved && !nested.Item.ChangeApproved,"Revoke approval for all affected models");
        page.Display(data,false);
        Check(Offers("Прочитать сохранённую версию…") && !Offers(why) && !Offers(ignore+"…"),"Only show current source issues");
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
        Resize(415);
        CheckAction(all);
        Row(plate).Cells[0].Value=true;
        CheckAction(export);
        Row(tube).Cells[0].Value=true;
        CheckAction(export);
        Check(sourceState.Text == "Открытая модель" && !sourceAction.Visible, "Stale source warning");
        Resize(1070);
        Check(!all.Visible && export.Visible && export.Text.Contains("(2)"),"Selected export scope");
        PageField<CommandButton>(page,"parameters").PerformClick();
        Check(PageField<CommandButton>(page, "sheets").CurrentTab && !PageField<CommandButton>(page, "tubes").CurrentTab &&
            PageField<CommandButton>(page, "sheets").Style != CommandStyle.Accent, "Sheet mode is a tab, not an action");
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
            CheckAction(export);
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
        Resize(415);
        var searchData = new AssemblyComposition();
        var parentRow = searchData.Add(new ComponentRow { Kind=ComponentKind.Product, Name="Сборка" });
        for (int i=0; i<100; i++)
            searchData.Add(new ComponentRow { Kind=ComponentKind.Part, Marking="К." + i, Name="Кронштейн " + i }, parentRow);
        page.Display(searchData);
        var toggle = PageField<CommandButton>(page,"viewMenu");
        var reset = PageField<CommandButton>(page,"resetSearch");
        var rows = grid.Rows.Cast<DataGridViewRow>().Where(r => r.Tag is ComponentNode).ToList();
        foreach (int count in new[] { 0, 10, 100 })
        {
            for (int i=0; i<rows.Count; i++) rows[i].Cells["result"].Value = i<count ? issue : "";
            search.Text = "Кронштейн";
            Check(count == 0 ? !filter.Text.Contains("(") : filter.Text.EndsWith("(" + count + ")"), "Issue count fixture");
            int width = search.Width;
            for (int step=0; step<2; step++)
            {
                Check(reset.Visible && search.Width == width && width >= grid.HeaderPixels(140) &&
                    !filter.Bounds.IntersectsWith(toggle.Bounds) && !reset.Bounds.IntersectsWith(filter.Bounds),
                    "Query squeezed by clear, filter or view controls at count " + count);
                toggle.PerformClick();
            }
            reset.PerformClick();
            Check(search.TextLength == 0 && search.Width == width && !reset.Visible, "Reserve clear button space");
        }
        form.Close();
        Console.WriteLine("PASS: split action, 0/10/100 issues, source state after filter, tab changes and revoke.");
        Console.WriteLine("PASS: compact workspace, split export, sheet/tube groups, marked-only settings, search, DPI and view preferences.");
    }
}
