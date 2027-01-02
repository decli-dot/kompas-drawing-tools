using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal static partial class ProductionDialog
{
    internal static Form Links(string product, ModelLinkSearch search)
    {
        var form=new Form { StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,ShowInTaskbar=false };
        Configure(form,"Восстановить связи с моделями",new Size(862,558),new Size(623,535));
        var body=DialogLayout.Body(40,32,46,0,88,56);
        body.Padding=new Padding(20,10,20,6);
        var owners = search.Links.Select(l => l.Owner).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(f => string.Equals(f, product, StringComparison.OrdinalIgnoreCase)).ToList();
        body.Controls.Add(DialogLayout.Heading("Потерянные связи",Symbol.Link,Blue),0,0);
        var info=Caption("",Small,Muted);
        body.Controls.Add(info,0,1);
        var scope=Choice();
        foreach (var path in owners)
            scope.Items.Add(string.Equals(path, product, StringComparison.OrdinalIgnoreCase) ?
                "Текущая сборка · " + Path.GetFileName(path) : "Подсборка · " + path);
        body.Controls.Add(new InputField(scope,"Сборка со связями") { Margin=new Padding(0,0,0,12) },0,2);
        var grid=DialogLayout.Table(form,"Потерянные связи и найденные модели",wrap:true);
        grid.ReadOnly=false;
        grid.SelectionMode=DataGridViewSelectionMode.CellSelect;
        grid.EditMode=DataGridViewEditMode.EditOnEnter;
        DialogLayout.Column(grid,"component","Компонент и вхождения",39);
        grid.Columns[0].ReadOnly=true;
        grid.Columns.Add(new WorkshopChoiceColumn { HeaderText="Найденный файл",FillWeight=61,
            FlatStyle=FlatStyle.Flat,SortMode=DataGridViewColumnSortMode.NotSortable });
        body.Controls.Add(grid,0,3);

        var paths=Grid(2,2);
        paths.BackColor=Subtle;
        paths.Margin=new Padding(0,10,0,4);
        paths.Padding=new Padding(10,3,10,3);
        paths.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,114));
        paths.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        paths.RowStyles.Add(new RowStyle(SizeType.Percent,50));
        paths.RowStyles.Add(new RowStyle(SizeType.Percent,50));
        body.Controls.Add(paths,0,4);
        var tips=new ToolTip { ShowAlways=true,AutoPopDelay=12000 };
        form.Disposed+=(_,_)=>tips.Dispose();
        Action<string,string> PathRow(int index)
        {
            var title=Caption("",Small,Muted);
            paths.Controls.Add(title,0,index);
            var box=new TextBox { BorderStyle=BorderStyle.None,ReadOnly=true,BackColor=Subtle,
                ForeColor=Ink,Font=Small,Anchor=AnchorStyles.Left|AnchorStyles.Right };
            paths.Controls.Add(box,1,index);
            string full="";
            void Fit()
            {
                box.Text=box.Focused ? full : ExportDestination.Compact(full,
                    value=>TextRenderer.MeasureText(value,box.Font).Width<=box.ClientSize.Width);
                if (box.Focused) box.SelectAll();
            }
            box.SizeChanged+=(_,_)=>Fit();
            box.GotFocus+=(_,_)=>Fit();
            box.LostFocus+=(_,_)=>Fit();
            return (caption,value)=>{
                title.Text=box.AccessibleName=caption;
                full=value;
                box.AccessibleDescription=full;
                tips.SetToolTip(box,full);
                Fit();
            };
        }
        var original=PathRow(0);
        var target=PathRow(1);
        var hint=Caption("",Small,Muted);
        body.Controls.Add(hint,0,5);
        var apply=new CommandButton("Восстановить",style:CommandStyle.Accent) { Enabled=false };
        DialogLayout.Editor(form,body,apply);
        // Enter in the file selector should not start replacing assembly links.
        form.AcceptButton=null;
        var choices = new Dictionary<LostModel, ModelCandidate>();
        bool loading = false;
        bool Nested() => !string.Equals(owners[scope.SelectedIndex], product, StringComparison.OrdinalIgnoreCase);
        void RefreshDetails()
        {
            if (loading || scope.SelectedIndex < 0) return;
            if (grid.CurrentRow?.Tag is LostModel link)
            {
                original("Исходный путь",link.Source);
                if (choices.TryGetValue(link,out var match)) target("Новый путь",match.Path);
                else target("Папка поиска",search.Root);
            }
            apply.Enabled = Nested() || choices.Count != 0;
            apply.Text = Nested() ? "Открыть подсборку" : "Восстановить (" + choices.Count + ")";
            apply.Parent?.PerformLayout();
        }
        grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        grid.CellValueChanged += (_, e) =>
        {
            if (loading || e.ColumnIndex != 1 || e.RowIndex < 0) return;
            var row = grid.Rows[e.RowIndex];
            if (row.Tag is not LostModel link) return;
            var selected = link.Matches.FirstOrDefault(f => f.Relative == row.Cells[1].Value as string);
            if (selected == null) choices.Remove(link);
            else choices[link] = selected;
            RefreshDetails();
        };
        grid.CurrentCellChanged += (_, _) => RefreshDetails();
        scope.SelectedIndexChanged += (_, _) =>
        {
            loading = true;
            choices.Clear();
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
            grid.Rows.Clear();
            bool nested = Nested();
            info.Text = "Поиск по имени в папке сборки и подпапках." +
                (search.Skipped == 0 ? "" : $" Недоступно при поиске · {search.Skipped}.");
            foreach (var link in search.Links.Where(l => string.Equals(l.Owner, owners[scope.SelectedIndex],
                         StringComparison.OrdinalIgnoreCase)))
            {
                var row = grid.Rows[grid.Rows.Add()];
                row.Tag = link;
                string marks = string.Join(", ", link.Markings.Where(m => m != "").Distinct());
                row.Cells[0].Value = Path.GetFileName(link.Source) + "  × " + link.Markings.Count + "\n" +
                    (marks.Length == 0 ? "Нет обозначения" : marks);
                row.Cells[0].ToolTipText = link.Source;
                var cell = (DataGridViewComboBoxCell)row.Cells[1];
                cell.Items.Add(link.Matches.Count switch { 0 => "Не найден", 1 => "Пропустить",
                    _ => $"Выберите файл · совпадений {link.Matches.Count}" });
                foreach (var file in link.Matches) cell.Items.Add(file.Relative);
                cell.ReadOnly = nested || link.Matches.Count == 0;
                bool single = link.Matches.Count == 1 && search.Skipped == 0;
                cell.Value = cell.Items[single ? 1 : 0];
                if (single && !nested) choices[link] = link.Matches[0];
            }
            grid.SizeContent();
            hint.Text = nested ? "Связь хранится в подсборке. Откройте её для отдельного подтверждения замены." :
                "Проверьте путь на копии комплекта. Программа сверит обозначения и исполнения.\r\n" +
                "Если файл не найден, добавьте исходную модель в комплект и повторите поиск.";
            loading = false;
            RefreshDetails();
        };
        scope.SelectedIndex = Math.Max(0, owners.FindIndex(owner => search.Links.Any(link =>
            string.Equals(owner, link.Owner, StringComparison.OrdinalIgnoreCase) && link.Matches.Count > 0)));
        apply.Click += (_, _) =>
        {
            if (!grid.EndEdit() || !apply.Enabled) return;
            form.Tag = Nested() ? owners[scope.SelectedIndex] : choices;
            form.DialogResult = DialogResult.OK;
        };
        return form;
    }
}
