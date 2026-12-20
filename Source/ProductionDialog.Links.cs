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
        var form = Window("Восстановить связи с моделями", 862, 487);
        var owners = search.Links.Select(l => l.Owner).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(f => string.Equals(f, product, StringComparison.OrdinalIgnoreCase)).ToList();
        Caption(form, "Потерянные связи", 10, Section, 35);
        var info = Caption(form, "", 48, Small);
        var scope = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Сборка со связями" };
        foreach (var path in owners)
            scope.Items.Add(string.Equals(path, product, StringComparison.OrdinalIgnoreCase) ?
                "Текущая сборка · " + Path.GetFileName(path) : "Подсборка · " + path);
        FieldAt(form,scope,22,81,818);
        var grid = new DataGridView
        {
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            BackgroundColor = Surface, GridColor = Border, RowHeadersVisible = false, MultiSelect = false,
            EditMode = DataGridViewEditMode.EditOnEnter, EnableHeadersVisualStyles = false,
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Subtle, ForeColor = Ink, SelectionBackColor = Subtle, SelectionForeColor = Ink, Font = Strong },
            DefaultCellStyle = new DataGridViewCellStyle { BackColor = Surface, ForeColor = Ink, Font = Body,
                SelectionBackColor = Selection, SelectionForeColor = SelectionInk, WrapMode = DataGridViewTriState.True,
                Padding = new Padding(4, 6, 4, 6) }
        };
        grid.SetBounds(22, 124, 818, 155);
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Компонент и вхождения", Width = 302,
            ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns.Add(new DataGridViewComboBoxColumn { HeaderText = "Найденный файл",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FlatStyle = FlatStyle.Flat,
            SortMode = DataGridViewColumnSortMode.NotSortable });
        form.Controls.Add(grid);
        var paths = new TextBox { Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None,
            Font = Small, BackColor = Surface, ForeColor = Muted, ScrollBars = ScrollBars.Vertical,
            AccessibleName = "Исходный и новый пути" };
        paths.SetBounds(22, 288, 818, 85);
        form.Controls.Add(paths);
        var hint = Caption(form, "", 378, Small, 48);
        // Enter in the file selector should not start replacing assembly links.
        var apply = Actions(form, "Восстановить", 218, result: DialogResult.None, acceptOnEnter: false);
        var choices = new Dictionary<LostModel, ModelCandidate>();
        bool loading = false;
        bool Nested() => !string.Equals(owners[scope.SelectedIndex], product, StringComparison.OrdinalIgnoreCase);
        void RefreshDetails()
        {
            if (loading || scope.SelectedIndex < 0) return;
            if (grid.CurrentRow?.Tag is LostModel link)
            {
                paths.Text = "Было   " + link.Source + "\r\n" + (choices.TryGetValue(link, out var match)
                    ? "Новый путь   " + match.Path : "Папка поиска   " + search.Root);
            }
            apply.Enabled = Nested() || choices.Count != 0;
            apply.Text = Nested() ? "Открыть подсборку" : "Восстановить (" + choices.Count + ")";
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
            hint.Text = nested ? "Связь хранится в подсборке. Откройте её для отдельного подтверждения замены." :
                "Проверьте путь. При нескольких совпадениях выберите файл или пропустите строку.\r\n" +
                "После замены откроется полный состав. Сохранить сборку можно в КОМПАСе.";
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
        return ScaleWindow(form);
    }
}
