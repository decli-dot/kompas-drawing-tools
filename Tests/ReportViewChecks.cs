using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using System.Xml.Linq;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckSectionColors(Form owner)
    {
        var parts = Enumerable.Range(1,4).Select(i => new ComponentRow
            { Kind=ComponentKind.Part, Standard=true, Name="Болт М" + i, Quantity=i });
        bool populated = false, empty = false;
        using var timer = new Timer { Interval = 25 };
        timer.Tick += (_, _) =>
        {
            var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Modal && f.Text == "Разделы отчёта по заготовкам");
            if (dialog == null) return;
            timer.Stop();
            try
            {
                var grid = Descendants(dialog).OfType<DataGridView>().Single();
                var volume=Descendants(dialog).OfType<NumericUpDown>().Single();
                Check(volume.Parent!.Parent!.Width>=dialog.Dp(135),"Plate volume must show six decimal places");
                bool Readable(DataGridViewRow row) => row.Cells.Cast<DataGridViewCell>().All(c =>
                {
                    var style = c.InheritedStyle;
                    return style.ForeColor == InterfaceStyle.Ink && style.SelectionForeColor == InterfaceStyle.SelectedInk &&
                        style.SelectionBackColor == InterfaceStyle.SelectedRow &&
                        style.BackColor == (row.Index % 2 == 0 ? InterfaceStyle.Surface : InterfaceStyle.Subtle);
                });
                grid.ClearSelection();
                populated = grid.RowCount == 4 && grid.Rows.Cast<DataGridViewRow>().All(Readable) &&
                    !grid.EnableHeadersVisualStyles && grid.ColumnHeadersDefaultCellStyle.ForeColor == InterfaceStyle.Ink;
                grid.Rows[1].Selected = true;
                populated &= grid.Rows.Cast<DataGridViewRow>().All(Readable);
                Descendants(dialog).OfType<OptionCheck>().Single(c => c.Text == "Стандартные изделия").Checked = false;
                empty = grid.RowCount == 1 && Readable(grid.Rows[0]) && grid[0,0].Value.ToString()!.Contains("Выберите");
            }
            finally { dialog.Close(); }
        };
        timer.Start();
        ProductionDialog.ChooseSections(owner, new BlankSections(standard:true), parts, false);
        Check(populated && empty, "Sections must use theme colors for all rows, selection and empty hint");
    }

    private static void CheckReportView(string folder)
    {
        CheckMaterialUnits();
        var product=new ComponentRow {Kind=ComponentKind.Product,Marking="Т.01",Name="Изделие"};
        var batch=new ProductionBatch(product);
        var amount=new MaterialAmount(.002,.0002,7850);
        var plate=new ComponentRow { Kind=ComponentKind.Part,Marking="Т.01.01",Name="Пластина",
            Sheet=true,Unfold=true,Material="Лист 2;Ст3",Quantity=2,Amount=amount };
        var flat=new CuttingDxf();
        flat.Line(0,0,100,0);flat.Line(100,0,100,60);flat.Line(100,60,0,60);flat.Line(0,60,0,0);
        flat.Circle(10,10,4);
        var first=new ProductionItem(plate);
        first.SetLayout(new ExportResult { Preview=flat });
        batch.Items.Add(first);
        var pipe=new ComponentRow {Kind=ComponentKind.Body,Marking="Т.01.02",Name="Труба",NoDrawing=true,
            Material="Труба 40х3",TubeLengthMm=4100,Quantity=1,Amount=amount};
        batch.Items.Add(new ProductionItem(pipe));
        batch.Items.Add(new ProductionItem(pipe.ForBranch(1)));
        foreach (int n in new[]{1,3})
        {
            batch.Items.Add(new ProductionItem(new ComponentRow { Kind=ComponentKind.Part,Standard=true,Name="Болт М8",Quantity=n }));
            batch.Items.Add(new ProductionItem(new ComponentRow { Kind=ComponentKind.Body,Name="Краска",SectionName="Материалы",
                Material="Краска",Amount=amount,Quantity=n }));
        }
        batch.Items.Add(new ProductionItem(new ComponentRow { Kind=ComponentKind.Part,Name="Люк",SectionName="Прочие изделия",Quantity=2 }));
        batch.Items.Add(new ProductionItem(new ComponentRow { Kind=ComponentKind.Part,Name="БРС Камлок A-200",SectionName="Прочие изделия",Quantity=3 }));
        batch.PlanStock(new ProductionOptions { Formats=new[]{new SheetFormat("",110,115)} },default);
        var reports=new ProductionReports(batch,default);
        var bent=reports.Lines[first];
        var tube=reports.Lines[batch.Items[1]];
        Check(reports.Sheets.Count==2 && reports.Locations[bent].Count==2 && reports.Blanks.Count==2 &&
            reports.Lines[batch.Items[2]]==tube && tube.Quantity==2 && tube.Sources.Count==2 &&
            reports.Tubes.Count>0 && reports.Tubes.Sum(t=>t.Items.Length)==2,"One detail can belong to multiple sheets or bodies");
        Check(Math.Abs(reports.Groups[0].Mass!.Value-2*.006*.002*7850)<1e-10 &&
            Math.Abs(reports.Mass!.Value-2*(tube.MassKg!.Value+bent.MassKg!.Value))<1e-10 &&
            reports.Groups[3].Rows.Single().Quantity==4 && reports.Groups[4].Quantity==5 &&
            reports.Groups[5].Rows.Single().Quantity==.008,"Full quantity, blank mass and supply units");
        var files=new ExportResult();
        reports.WriteExcel(folder,false,files,default);
        reports.WriteExcel(folder,true,files,default);
        Check(files.Files.Count==2 && files.Errors.Count==0,"Unable to write both workbooks");
        XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XDocument Doc(ZipArchive book,string path)
        {
            using var stream=book.GetEntry("xl/"+path+".xml")!.Open();
            return XDocument.Load(stream);
        }
        string Names(ZipArchive book)=>string.Join(",",Doc(book,"workbook").Descendants(ns+"sheet").Select(e=>(string)e.Attribute("name")!));
        using (var book=new ZipArchive(File.OpenRead(files.Files[0]),ZipArchiveMode.Read))
        {
            Check(Names(book)=="Заготовки,Листы,Трубы" && book.Entries.Count(e=>e.FullName.StartsWith("xl/media/"))==
                reports.Sheets.Count+reports.Tubes.Count && Doc(book,"worksheets/sheet1").Descendants(ns+"filterColumn").Count()==6,
                "Blank book must contain both layouts and keep D/G filters");
        }
        using (var book=new ZipArchive(File.OpenRead(files.Files[1]),ZipArchiveMode.Read))
        {
            var sheet=Doc(book,"worksheets/sheet1");
            Check(Names(book)=="Потребность,Комплектация" && !book.Entries.Any(e=>e.FullName.StartsWith("xl/media/")) &&
                Math.Abs(double.Parse(sheet.Descendants(ns+"v").Last().Value,CultureInfo.InvariantCulture)-reports.Mass!.Value)<1e-9 &&
                Doc(book,"worksheets/sheet2").Root!.Value.Contains("Краска"),"PDO contains totals and supplies only");
        }
        var stockOnly=new ProductionBatch(product);
        stockOnly.Items.Add(new ProductionItem(pipe));
        stockOnly.PlanStock(new ProductionOptions(),default);
        var stockBook=StockWorkbook.Detailed(stockOnly,default);
        Check(StockWorkbook.Pdo(new ProductionReports(stockOnly,default),default).Pages.Single().Name=="Потребность" &&
            stockBook.Pages.All(p=>p.Name!="Комплектация") &&
            !stockBook.Pages[0].PreviewRows().Any(row=>row[0]=="Листовой прокат"),
            "Do not add empty supplies sheets or absent sheet stock groups");
        var supplies=new ProductionBatch(product);
        supplies.Items.Add(new ProductionItem(new ComponentRow { Kind=ComponentKind.Part,SectionName="Материалы",
            Material="EURO-лайт",Amount=new MaterialAmount(null,.02),Quantity=2 }));
        supplies.Items.Add(new ProductionItem(new ComponentRow { Kind=ComponentKind.Part,Standard=true,Name="Болт М8",Quantity=3 }));
        supplies.PlanStock(new ProductionOptions(),default);
        var onlyMaterials=new BlankSections(materials:true);
        var extraBooks=new ExportResult();
        var purchase=new ProductionReports(supplies,default);
        purchase.WriteExcel(folder,false,extraBooks,default,sections:onlyMaterials);
        purchase.WriteExcel(folder,true,extraBooks,default,sections:onlyMaterials);
        supplies.WriteDocuments(folder,new ProductionOptions {BlankReport=true,Sections=onlyMaterials},default);
        Check(extraBooks.Files.Count==2 && supplies.Output.Files.Count==1,"Supplies-only reports");
        foreach (string file in extraBooks.Files.Append(supplies.Output.Files.Single()))
        {
            using var book=new ZipArchive(File.OpenRead(file),ZipArchiveMode.Read);
            bool pdo=file==extraBooks.Files[1];
            int index=file==extraBooks.Files[0]?4:2;
            var sheet=Doc(book,"worksheets/sheet"+index);
            var cells=sheet.Descendants(ns+"row").Single(r=>r.Elements(ns+"c").Any(c=>c.Value=="EURO-лайт"))
                .Elements(ns+"c").ToArray();
            Check((int?)Doc(book,"workbook").Descendants(ns+"workbookView").Single().Attribute("activeTab")==index-1 &&
                Names(book).EndsWith(pdo?"Комплектация":"Комплектующие") &&
                !sheet.Root!.Value.Contains("Прочие изделия") && !sheet.Root.Value.Contains("нет позиций") &&
                cells.Single(c=>((string)c.Attribute("r")!).StartsWith("C")).Value==(pdo?"м³":"пласт.") &&
                cells.Single(c=>((string)c.Attribute("r")!).StartsWith("D")).Value==(pdo?"0.04":"2") &&
                sheet.Root!.Value.Contains("Болт М8")==pdo,"EURO-лайт must only convert in the blanks workbook");
        }
        using var window=TestWindow(1050,560);
        var panel=new ReportView(reports);
        T Field<T>(string name)=>(T)typeof(ReportView).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(panel)!;
        window.Controls.Add(panel);
        window.Show();
        CheckSectionColors(window);
        panel.SwitchTo(ReportTab.Blanks);
        var initialSize=window.ClientSize;
        window.ClientSize=new Size(window.Dp(415),initialSize.Height);
        var summary=Field<Label>("sectionSummary");
        Check(summary.Visible && summary.Text=="Только металл","Missing compact section summary");
        Check(Field<ComboBox>("picker").Parent!.Width >= panel.Dp(44) &&
            Field<CommandButton>("before").Width == panel.Dp(34), "Clipped compact sheet selector");
        panel.ApplySections(new BlankSections(standard:true));
        Check(summary.Visible && summary.Text.Contains("стандартные") && summary.Parent!.ClientRectangle.Contains(summary.Bounds),
            "Compact summary must show selected components even when the metal rows stay unchanged");
        panel.ApplySections(BlankSections.Metal);
        window.ClientSize=initialSize;
        var table=Field<DataGridView>("grid");
        Check(table.ColumnCount==7 && table.Rows.Count==2 && Field<ComboBox>("picker").Items.Count==2 &&
            Field<ReportDiagram>("drawing").Visible && Field<Label>("type").Text==BlankIcons.Caption(BlankKind.Plate) &&
            Field<BlankKind>("selectedKind")==BlankKind.Plate && Field<CommandButton>("sheets").Icon==Symbol.Sheets,
            "The BOM must open with a live left-hand preview and the standard plate symbol");
        var back=Field<CommandButton>("before");
        var next=Field<CommandButton>("after");
        Check(!back.Enabled && next.Enabled && back.Icon==Symbol.Back && next.Icon==Symbol.Arrow &&
            Field<CommandButton>("list").CurrentTab,"BOM first sheet and mode");
        back.PerformClick();
        next.PerformClick();
        next.PerformClick();
        Check(back.Enabled && !next.Enabled && Field<ComboBox>("picker").SelectedIndex==1,"BOM last sheet");
        Field<CommandButton>("locate").PerformClick();
        Check(Field<CommandButton>("sheets").CurrentTab && !Field<CommandButton>("list").CurrentTab,"BOM sheet mode");
        Check(Field<ComboBox>("picker").SelectedIndex==1 && table.Rows.Count==1,"Jump to a non-first sheet");
        int sheetIndex=-1,partIndex=-1;
        panel.EditLayout+=(plan,index,cut)=>{sheetIndex=index;partIndex=cut;};
        Field<CommandButton>("edit").PerformClick();
        Check(sheetIndex==1 && partIndex==0,"Editor must open on selected sheet and part");
        var edits=reports.Plan.Edits=new SheetEdits(reports.Plan) {ActiveSheet=sheetIndex,ActiveParts=new[]{partIndex}};
        var original=edits.Current(1).Parts[0];
        double offset=original.Shape.W<90?10:0;
        Check(edits.Move(1,0,offset,10-offset,0,out _),"Expected room to move the selected blank");
        var moved=reports.WithLayout(reports.Plan);
        panel.RefreshLayout(moved);
        var cut=edits.Current(1).Parts[0];
        Check(table.CurrentRow.Cells["coords"].Value.Equals(ProductMaterial.Mm(cut.X+5)+" / "+ProductMaterial.Mm(cut.Y+5))
            && moved.Locations[bent].Count==2 && moved.Mass==reports.Mass,"Refresh placement and retain BOM after manual edit");
        var afterEdit=new ExportResult();
        moved.WriteExcel(folder,false,afterEdit,default);
        using (var book=new ZipArchive(File.OpenRead(afterEdit.Files.Single()),ZipArchiveMode.Read))
        {
            var coordinates=Doc(book,"worksheets/sheet2").Descendants(ns+"c")
                .Where(c=>c.Element(ns+"v")!=null).GroupBy(c=>((string)c.Attribute("r")!)[0])
                .ToDictionary(g=>g.Key,g=>double.Parse(g.Last().Element(ns+"v")!.Value,CultureInfo.InvariantCulture));
            Check(Math.Abs(coordinates['D']-cut.X-5)<1e-8 && Math.Abs(coordinates['E']-cut.Y-5)<1e-8,
                "The workbook must use the same updated position as the preview");
        }
        Field<CommandButton>("locate").PerformClick();
        Check(table.CurrentRow.Tag==bent,"Return to selected blank");
        table.CurrentCell=table[1,1];
        Check(Field<Label>("position").Text==tube.Detail && Field<BlankKind>("selectedKind")==BlankKind.RoundTube &&
            Field<Label>("type").Text=="Круглая труба" && table.CurrentRow.Cells["detail"].ToolTipText.Contains("Круглая труба"),
            "Preview and type symbol must follow the new row");
        Field<CommandButton>("locate").PerformClick();
        Field<CommandButton>("locate").PerformClick();
        Check(table.CurrentRow.Tag==tube,"A non-first row must survive a round trip through its layout");
        Field<CommandButton>("tubes").PerformClick();
        Check(table.RowCount>0 && table.Columns.Contains("coords"),"Tube detail list");
        panel.SwitchTo(ReportTab.Pdo);
        var sectionsPdo=Field<ListBox>("groups");
        Check(sectionsPdo.Items.Cast<string>().SequenceEqual(reports.Groups.Where(g=>g.Rows.Count>0).Select(g=>g.Title)),
            "PDO lists only sections with rows in the original order");
        var compact=Field<ComboBox>("groupPicker");
        Check(sectionsPdo.Visible && !compact.Visible,"Wide PDO uses the sidebar");
        sectionsPdo.SelectedItem="Стандартные изделия";
        window.ClientSize=new Size(window.Dp(435),initialSize.Height);
        Check(!sectionsPdo.Visible && compact.Visible && compact.SelectedIndex==sectionsPdo.SelectedIndex &&
            compact.Items.Count==sectionsPdo.Items.Count && compact.Text.Contains("Стандартные изделия") &&
            compact.Text.Contains("4 шт.") && table.Width>=panel.Width-panel.Dp(12),
            "Compact PDO shows the same section and totals above the full-width table");
        Check(!Field<ReportDiagram>("drawing").Visible && table.RowCount==1 && table.Rows[0].Cells[0].Value.Equals("Болт М8"),
            "The purchasing screen must not show cutting diagrams");
        Check(table.Rows[0].Cells[0].ToolTipText.StartsWith(BlankIcons.Caption(BlankKind.Bolt)) &&
            table.Rows[0].Cells[0].Style.Padding.Left>0 && table.Rows[0].Cells["unit"].Value.Equals("шт."),
            "Standard product symbol and unit in PDO");
        void CheckCompactTable()
        {
            Check(!table.Controls.OfType<HScrollBar>().Any(b=>b.Visible) &&
                table.Columns.Cast<DataGridViewColumn>().Sum(c=>c.Width)<=table.ClientSize.Width,
                "PDO must fit without horizontal scrolling after switching sections");
        }
        void Press(Keys key)
        {
            PreviewInput(compact.Handle,0x100,(IntPtr)key,(IntPtr)1);
            PreviewInput(compact.Handle,0x101,(IntPtr)key,(IntPtr)1);
            Application.DoEvents();
        }
        compact.Focus();
        var originalCell=table.CurrentCell;
        compact.DroppedDown=true;
        Press(Keys.Down);
        Press(Keys.Escape);
        Check(!compact.DroppedDown && compact.Text.Contains("Стандартные изделия") && table.CurrentCell==originalCell,
            "Cancelling a previewed section must preserve the table and current cell");
        compact.DroppedDown=true;
        Press(Keys.Home);
        Press(Keys.Down);
        Press(Keys.Enter);
        CheckCompactTable();
        Check(table.Columns.Contains("mass") && table.Rows.Count>0 && (string)sectionsPdo.SelectedItem=="Трубы",
            "Compact picker must update the table and the sidebar together");
        compact.SelectedIndex=sectionsPdo.Items.IndexOf("Прочие изделия");
        CheckCompactTable();
        var camlock=table.Rows.Cast<DataGridViewRow>().Single(r=>r.Tag is Requirement {Kind:BlankKind.Camlock});
        Check(camlock.Cells[0].ToolTipText.StartsWith("Камлок") && camlock.Cells[0].Style.Padding.Left>0 &&
            camlock.Cells["unit"].Value.Equals("шт."),"Other products keep their shared symbol and unit in PDO");
        panel.RefreshLayout(reports);
        Check((string?)sectionsPdo.SelectedItem=="Прочие изделия" && compact.SelectedIndex==sectionsPdo.SelectedIndex,
            "Retain selected PDO category");
        window.ClientSize=initialSize;
        Check(sectionsPdo.Visible && !compact.Visible && (string)sectionsPdo.SelectedItem=="Прочие изделия",
            "Retain the compact selection in the wide sidebar");
        window.ClientSize=new Size(window.Dp(415),initialSize.Height);
        var emptyPdo=new ProductionReports(batch,default);
        emptyPdo.Groups.RemoveAll(g=>g.Title!="Листовой прокат");
        panel.RefreshLayout(emptyPdo);
        Check(!compact.Visible && !sectionsPdo.Visible && table.Visible && Field<Label>("heading").Text.Contains("2 листа"),
            "One compact section needs just the name and totals");
        CheckCompactTable();
        var singleGroup=emptyPdo.Groups.Single();
        for (int i=0;i<25;i++) singleGroup.Rows.Add(new Requirement("Лист "+i,"1250 × 2500",1));
        window.ClientSize=new Size(window.Dp(406),window.Dp(320));
        panel.RefreshLayout(emptyPdo);
        Check(table.Controls.OfType<VScrollBar>().Any(b=>b.Visible),"Expected vertical scrolling with many rows");
        CheckCompactTable();
        emptyPdo.Groups.Clear();
        panel.RefreshLayout(emptyPdo);
        Check(sectionsPdo.Items.Count==0 && compact.Items.Count==0 && !compact.Visible && !table.Visible &&
            Descendants(panel).OfType<Label>().Any(l=>l.Visible && l.Text.Contains("нет данных ПДО")),"Empty PDO state");
        panel.RefreshLayout(reports);
        Check(table.Visible && compact.Visible && compact.SelectedIndex==0 && sectionsPdo.SelectedIndex==0 &&
            table.Rows.Count!=0,"Repopulate PDO from empty");
        panel.SwitchTo(ReportTab.Blanks);
        Check(!compact.Visible && !sectionsPdo.Visible,"Hide both PDO controls on other report pages");
        window.ClientSize=initialSize;
        Check(table.Columns.Contains("coords"),"Switching reports should preserve the layout page");
        batch.PlanStock(new ProductionOptions(),default);
        var missed=new ProductionReports(batch,default);
        Check(missed.Plan.Missed==2 && missed.Groups[0].Missed==2 && missed.Groups[0].Rows.Single().Quantity==null &&
            missed.Mass==reports.Mass,"Do not turn unplaced parts into purchased sheets");
        using var noFormat=new ReportView(missed);
        window.Controls.Add(noFormat);
        noFormat.BringToFront();
        noFormat.SwitchTo(ReportTab.Blanks);
        var control=typeof(ReportView).GetField("sheets",BindingFlags.Instance|BindingFlags.NonPublic)!;
        ((CommandButton)control.GetValue(noFormat)!).PerformClick();
        bool configure=false;
        noFormat.SetFormats+=()=>configure=true;
        ((CommandButton)typeof(ReportView).GetField("edit",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(noFormat)!).PerformClick();
        Check(configure,"An empty sheet layout should offer a direct shortcut to configure sheet sizes");
        batch.Items.Add(new ProductionItem(new ComponentRow {Kind=ComponentKind.Part,Name="Без материала",Quantity=3}));
        batch.PlanStock(new ProductionOptions(),default);
        var partial=new ProductionReports(batch,default);
        Check(partial.Mass==null && partial.Unknown==3 && partial.KnownMass==reports.Mass,
            "A partial sum must never be reported as the full mass");
        var mixed=new ProductionBatch(product);
        var gauge=plate.ForBranch(2);
        gauge.Material="Лист 1,5×1500×3000;Ст3";
        var smallPlate=new ProductionItem(gauge);
        smallPlate.SetLayout(new ExportResult { Preview=flat });
        mixed.Items.Add(smallPlate);
        var billet=new ComponentRow { Kind=ComponentKind.Part,Marking="Т.01.03",Name="Ушко",
            Material=ProductMaterial.BilletMaterial("ТСТ.210 Пластина"),Quantity=3,Amount=amount };
        mixed.Items.Add(new ProductionItem(billet));
        mixed.PlanStock(new ProductionOptions(),default);
        var wide=new ProductionReports(mixed,default);
        Check(wide.Blanks.Count(BlankSections.Metal.Includes)==1 &&
            !new BlankReportRow(new ProductionItem(new ComponentRow {Kind=ComponentKind.Part,Material="Лист 3;Резина"})).Metal,
            "Default metal selection excludes nonmetal sheets and billets");
        using (var view=new ReportView(wide))
        {
            window.Controls.Add(view);
            view.BringToFront();
            view.SwitchTo(ReportTab.Blanks);
            var list=Descendants(view).OfType<DataGridView>().Single();
            Check(list.Rows.Count==1,"Only metal by default");
            view.ApplySections(new BlankSections(allStock:true));
            Check(list.Rows.Count==2,"Restore purchased billet in blank list");
            var warning=Descendants(view).OfType<Button>().Single(b=>b.Text==StockPlan.FormatNotice);
            Check(warning.Visible && wide.Sheets.Single().Group.Format=="1500 × 3000","Missing alternate sheet notice");
            view.SwitchTo(ReportTab.Pdo);
            Check(warning.Visible && wide.Groups[0].Quantity==1,"PDO should still order the specified sheet");
        }
        var books=new ExportResult();
        wide.WriteExcel(folder,false,books,default,sections:new BlankSections(allStock:true));
        wide.WriteExcel(folder,true,books,default);
        Check(books.Files.Count==2 && books.Errors.Count==0,"Mixed-stock workbooks");
        for (int i=0;i<2;i++)
        {
            using var book=new ZipArchive(File.OpenRead(books.Files[i]),ZipArchiveMode.Read);
            var firstPage=Doc(book,"worksheets/sheet1").Root!.Value;
            var notice=i==0 ? Doc(book,"worksheets/sheet2").Root!.Value : firstPage;
            Check(firstPage.Contains(billet.Material) && notice.Contains(StockPlan.FormatNotice) &&
                notice.Contains("1500 × 3000"),"Both Excel reports must include billet material and the format warning");
        }
        var longList=new ProductionBatch(product);
        for (int i=0;i<45;i++)
            longList.Items.Add(new ProductionItem(new ComponentRow
            {
                Kind=ComponentKind.Part,Name="Профиль для стенда "+i,Marking=$"ТСТ.{i:000}",
                Material="Труба 45х3 ГОСТ 9941-81;08Х18Н10(AISI 304) ГОСТ 5582-75",TubeLengthMm=1200,Amount=amount
            }));
        longList.PlanStock(new ProductionOptions(),default);
        using var many=new ReportView(new ProductionReports(longList,default));
        window.Controls.Add(many);
        many.BringToFront();
        many.SwitchTo(ReportTab.Blanks);
        var manyRows=(DataGridView)typeof(ReportView).GetField("grid",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(many)!;
        foreach(int width in new[]{1140,810})
        {
            window.ClientSize=new Size(window.Dp(width),window.Dp(580));
            Application.DoEvents();
            foreach (int index in new[]{12,21,1,34,0})
            {
                manyRows.CurrentCell=manyRows[1,index];
                Application.DoEvents();
                Check(manyRows.CurrentRow.Displayed && manyRows.CurrentRow.Index==index,"Selection hidden by newly wrapped rows");
            }
        }
        Console.WriteLine("PASS: in-app report tabs, shared blank symbols, wrapped rows, placement navigation, procurement and Excel parity.");
    }
}
