using System;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckVisualFlow()
    {
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        static ComponentRow Part() => new()
        {
            Kind=ComponentKind.Part,Marking="ОБР.11",Name="Накладка",FileName=@"C:\Example\Sample.m3d",
            Sheet=true,Unfold=true,ModelThickness=4,Material=SamplePlate,HasSheetChamfers=true
        };
        var model=new AssemblyComposition();
        var product=model.Add(new ComponentRow { Kind=ComponentKind.Product,Name="Образец" });
        var branch=model.Add(new ComponentRow { Kind=ComponentKind.Assembly,Name="Узел" },product);
        var part=model.Add(Part(),branch);
        model.Add(Part(),product);
        using (var form=TestWindow(1080,640))
        {
            using var page=new AssemblyPage(settingsFolder:System.IO.Path.GetTempPath(),autosave:false);
            var tabs=new TabControl { Dock=DockStyle.Fill };
            tabs.TabPages.Add(page);
            form.Controls.Add(tabs);
            PageField<AssemblyPreview>(page,"preview").Paused=true;
            page.Display(model);
            form.Show();
            var grid=PageField<AssemblyGrid>(page,"table");
            var rows=grid.Rows.Cast<DataGridViewRow>().Where(r=>r.Tag is ComponentNode n && n.Item==part.Item).ToArray();
            Check(rows.Length==2,"Expected a repeated sheet position");
            var cell=rows.Last().Cells["select"];
            grid.CurrentCell=cell;
            cell.Style.SelectionBackColor=SystemColors.Highlight;
            cell.Style.SelectionForeColor=SystemColors.HighlightText;
            grid.Focus();
            int MarkPixels()
            {
                grid.Refresh();
                using var bitmap=new Bitmap(grid.Width,grid.Height);
                grid.DrawToBitmap(bitmap,grid.ClientRectangle);
                var area=grid.GetCellDisplayRectangle(cell.ColumnIndex,cell.RowIndex,true);
                int radius=grid.Dp(4),x=area.X+area.Width/2,y=area.Y+area.Height/2;
                int count=0;
                for (int u=x-radius;u<x+radius;u++)
                for (int v=y-radius;v<y+radius;v++)
                    if (bitmap.GetPixel(u,v).ToArgb()==SystemColors.HighlightText.ToArgb()) count++;
                return count;
            }
            int empty=MarkPixels();
            Check((cell.AccessibilityObject.State&AccessibleStates.Checked)==0,
                "Focusing an unchecked row announced it as selected for export");
            typeof(DataGridView).GetMethod("OnKeyDown",hidden)!.Invoke(grid,new object[]{new KeyEventArgs(Keys.Space)});
            int marked=MarkPixels();
            Check(cell.Value is true && marked>empty+grid.Dp(12) &&
                (cell.AccessibilityObject.State&AccessibleStates.Checked)!=0,
                "The selected square disappeared into the system highlight or lost its accessible state");
            grid.CurrentCell=rows.First().Cells["name"];
            Check((cell.AccessibilityObject.State&AccessibleStates.Checked)!=0 && !cell.Selected,
                "Moving focus removed the export selection");
            grid.CurrentCell=cell;

            PageField<CommandButton>(page,"parameters").PerformClick();
            Check(grid.Columns["angles"].Visible,"Bend selector missing");
            void Mode(string expected)
            {
                foreach (var row in rows)
                {
                    grid.CurrentCell=row.Cells["angles"];
                    Check(grid.CopyValue(false)==expected && grid.GetClipboardContent().GetText()==expected &&
                        grid.CopyValue(true).Split('\t').Contains(expected) &&
                        grid.CurrentCell.AccessibilityObject.Value==expected,
                        "Copy, accessible value or repeated occurrence omitted mode "+expected);
                }
            }
            Mode("Выключено");
            rows[0].Cells["angles"].Value=true;
            Mode("Кроме 90°");
            rows[1].Cells["rightAngles"].Value=true;
            Mode("Все");
            rows[0].Cells["angles"].Value=false;
            Mode("Выключено");
            Check(AssemblyPage.ParameterMode(rows[0].Cells["chamferLines"])=="Тонкие линии",
                "The visibility selector was copied as an inverted boolean");
        }

        using (var grid=new AssemblyGrid { AllowUserToAddRows=false })
        {
            grid.Columns.Add("mark","Обозначение");
            grid.Rows.Add("Образец");
            grid.Rows[0].Tag=part;
            grid.CurrentCell=grid.Rows[0].Cells[0];
            int calls=0;
            grid.DetailsRequested+=()=>calls++;
            var command=grid.RowMenu.Items.OfType<ToolStripMenuItem>().Single(e=>e.Text=="Сведения…");
            command.PerformClick();
            typeof(AssemblyGrid).GetMethod("ProcessCmdKey",hidden)!.Invoke(grid,
                new object[]{new Message(),Keys.Control|Keys.I});
            Check(calls==2 && grid.CurrentRow.Tag==part && command.ShortcutKeyDisplayString=="Ctrl+I",
                "The row menu and keyboard did not preserve the current position");
        }

        var sample=DemandTemplate.FromEditor("Пример",Enumerable.Range(1,40)
            .Select(i=>new DemandEntry("Пункт "+i+".",0,true)));
        using (var dialog=new TemplateDialog(sample,new[]{sample}) { Opacity=0,ShowInTaskbar=false })
        {
            dialog.Show();
            var grid=Descendants(dialog).OfType<WorkshopGrid>().Single();
            foreach (int width in new[]{980,650,1080})
            {
                dialog.ClientSize=new Size(dialog.Dp(width),dialog.Dp(540));
                dialog.PerformLayout();
                var columns=grid.Columns.Cast<DataGridViewColumn>().ToArray();
                int remaining=grid.ClientSize.Width-grid.RowHeadersWidth-
                    grid.Controls.OfType<VScrollBar>().Where(s=>s.Visible).Sum(s=>s.Width);
                Check(columns[0].Width>=grid.Dp(180) && Math.Abs(columns.Sum(c=>c.Width)-remaining)<=2 &&
                    columns.All(c=>c.Width>=TextRenderer.MeasureText(c.HeaderText,grid.ColumnHeadersDefaultCellStyle.Font).Width) &&
                    columns.OfType<DataGridViewComboBoxColumn>().All(c=>c.DropDownWidth>=c.Width),
                    "Template headers clipped or free space unused at "+width);
            }
            grid.CurrentCell=grid.Rows[0].Cells[1];
            if (!grid.IsCurrentCellInEditMode) grid.BeginEdit(true);
            var editor=(ComboBox)grid.EditingControl;
            Check(editor.DropDownStyle==ComboBoxStyle.DropDownList && editor.Items.Count>1,
                "Themed choices lost native keyboard selection");
            Check(editor.Height>=editor.Font.Height,"Choice editor clips the current text at this DPI");
            editor.SelectedIndex=0;
            Check(grid.EndEdit() && (string)grid.Rows[0].Cells[1].Value=="Без номера",
                "Committing a choice no longer updates its cell");
        }
        Console.WriteLine("PASS: system highlight, accessible and copied bend modes, row shortcut, template widths.");
    }
}
