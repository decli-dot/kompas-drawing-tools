using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class PackageDocumentsDialog : Form
{
    internal readonly List<PackageDocument> Documents;
    internal PackageDocumentsDialog(DesignationPlan plan, IEnumerable<PackageDocument> source)
    {
        Configure(this, "Связи с КД", new Size(820, 480), new Size(565, 340));
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        Documents = source.Select(d => new PackageDocument(d.Path, d.Owner)).ToList();
        var models = plan.Items.Where(i => !i.Library && !i.Local).ToArray();
        var names = models.Select(i => i.Original + "  " + i.Source.DisplayName).ToArray();
        var layout = Grid(1, 4);
        layout.Padding = new Padding(14);
        Rows(layout, 50, 0, 42, 44);
        Controls.Add(layout);
        layout.Controls.Add(Caption("Начальные соответствия подобраны по именам файлов. Проверьте их и добавьте недостающие документы.\n" +
            "При копировании программа проверит файловые ссылки в КОМПАСе.", Small, Muted));
        var list = new WorkshopGrid { Dock = DockStyle.Fill, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            BackgroundColor = Surface, GridColor = Border, BorderStyle = BorderStyle.None, RowHeadersVisible = false,
            ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect };
        list.EnableHeadersVisualStyles = false;
        list.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Subtle, ForeColor = Ink, SelectionBackColor = Subtle, SelectionForeColor = Ink, Font = Strong
        };
        list.DefaultCellStyle = new DataGridViewCellStyle { BackColor = Surface, ForeColor = Ink,
            SelectionBackColor = SelectedRow, SelectionForeColor = SelectedInk };
        list.RowTemplate.Height = 32;
        Shown += (_, _) =>
        {
            list.ColumnHeadersHeight = list.Dp(34);
            foreach (DataGridViewRow row in list.Rows) row.Height = list.Dp(32);
            list.RowTemplate.Height = list.Dp(32);
        };
        list.Columns.Add("document", "Документ");
        list.Columns.Add("model", "Исходная модель");
        foreach (DataGridViewColumn col in list.Columns) col.SortMode = DataGridViewColumnSortMode.NotSortable;
        layout.Controls.Add(list);
        var model = Choice();
        model.Items.AddRange(names);
        var bar = Grid(3, 1);
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,145));
        FixedLastColumn(bar,125);
        bar.Controls.Add(new InputField(model, "Модель для документа") { Margin = new Padding(0,6,8,0) });
        var add = new CommandButton("Добавить…", Glyph.Add);
        var remove = new CommandButton("Исключить") { Icon = Symbol.Exclude };
        bar.Controls.Add(add);
        bar.Controls.Add(remove);
        layout.Controls.Add(bar);
        layout.Controls.Add(AdminWindows.Actions(out var done, out var cancel, "Применить"));
        done.DialogResult = DialogResult.OK;
        AcceptButton = done;
        CancelButton = cancel;
        void SelectModel()
        {
            int n = list.CurrentRow?.Index ?? -1;
            remove.Enabled = n >= 0;
            model.SelectedIndex = n < 0 ? 0 : Array.IndexOf(models, Documents[n].Owner);
        }
        void Fill()
        {
            list.Rows.Clear();
            foreach (var doc in Documents)
            {
                var r = list.Rows[list.Rows.Add(Path.GetFileName(doc.Path), names[Array.IndexOf(models, doc.Owner)])];
                r.Cells[0].ToolTipText = doc.Path;
            }
            SelectModel();
        }
        list.SelectionChanged += (_, _) => SelectModel();
        model.SelectionChangeCommitted += (_, _) =>
        {
            if (list.CurrentRow == null) return;
            Documents[list.CurrentRow.Index].Owner = models[model.SelectedIndex];
            list.CurrentRow.Cells[1].Value = model.Text;
        };
        add.Click += (_, _) =>
        {
            using var picker = new OpenFileDialog { Multiselect = true, Filter = "Чертежи и спецификации|*.cdw;*.spw" };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            foreach (string file in picker.FileNames)
                if (!Documents.Any(d => AssemblyPackage.Paths.Equals(d.Path, file)))
                    Documents.Add(new PackageDocument(file, models[model.SelectedIndex]));
            Fill();
            if (list.Rows.Count > 0) list.CurrentCell = list.Rows[list.Rows.Count-1].Cells[0];
        };
        remove.Click += (_, _) =>
        {
            int n = list.CurrentRow?.Index ?? -1;
            if (n < 0) return;
            list.Rows.Clear();
            Documents.RemoveAt(n);
            Fill();
        };
        Fill();
    }
}
