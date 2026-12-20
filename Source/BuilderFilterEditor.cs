using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class BuilderFilterEditor : Form
{
    internal BuilderFilterEditor(RuleBook book, DemandFilter field)
    {
        Configure(this, "Фильтр конструктора ТТ", new Size(1080, 680), new Size(700, 500));
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        var grid = Grid(1, 9);
        grid.Padding = new Padding(18, 8, 18, 4);
        Rows(grid, 62, 60, 28, 33, 32, 40, 0, 32, 50);
        Controls.Add(grid);
        var names = Grid(2, 2);
        names.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 53));
        names.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 47));
        Rows(names, 27, 34);
        var name = new TextBox { Text = field.Name, MaxLength = 120 };
        var section = Choice(editable: true);
        section.Items.AddRange(book.Filters.Select(f => f.Section).Where(s => s.Length > 0).Distinct().ToArray());
        section.Text = field.Section;
        names.Controls.Add(Caption("Название фильтра", Strong), 0, 0);
        names.Controls.Add(new InputField(name, "Название фильтра") { Margin = new Padding(0, 0, 10, 0) }, 0, 1);
        names.Controls.Add(Caption("Раздел · можно ввести свой", Strong), 1, 0);
        names.Controls.Add(new InputField(section, "Раздел"), 1, 1);
        grid.Controls.Add(names, 0, 0);

        var kind = Choice();
        kind.Items.AddRange(new[] { "Список", "Переключатель «Да / Нет»", "Положительное число", "Список с множественным выбором" });
        kind.SelectedIndex = field.Toggle ? 1 : field.Numeric ? 2 : field.Multiple ? 3 : 0;
        var required = new OptionCheck("Обязательный выбор") { Checked = field.Required };
        var repeat = new OptionCheck("Разрешить несколько групп") { Checked = field.Repeat };
        var types = Grid(2, 2);
        types.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 47));
        types.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 53));
        Rows(types, 26, 33);
        types.Controls.Add(Caption("Тип поля", Small, Muted), 0, 0);
        types.Controls.Add(new InputField(kind, "Тип поля") { Margin = new Padding(0, 0, 10, 0) }, 0, 1);
        var flags = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        flags.Controls.AddRange(new Control[] { required, repeat });
        types.Controls.Add(flags, 1, 1);
        grid.Controls.Add(types, 0, 1);

        var when = Choice();
        when.Items.Add("Всегда");
        ConditionItem.Fill(when, book, book.Filters.TakeWhile(f => f != field), true);
        when.SelectedIndex = 0;
        if (field.When != null)
            when.SelectedItem = when.Items.OfType<ConditionItem>().First(c => c.Term.Field == field.When.Field && c.Term.Value == field.When.Value);
        var also = Choice();
        also.Items.Add("Без дополнительного условия");
        ConditionItem.Fill(also, book, book.Filters.TakeWhile(f => f != field).Where(f => book.GroupOf(f.Id) == null), true);
        also.SelectedIndex = 0;
        if (field.Also != null)
            also.SelectedItem = also.Items.OfType<ConditionItem>().First(c => c.Term.Field == field.Also.Field && c.Term.Value == field.Also.Value);
        also.Enabled = when.SelectedIndex > 0;
        when.SelectedIndexChanged += (_, _) => also.Enabled = when.SelectedIndex > 0;
        var conditions = Grid(2, 1);
        Rows(conditions, 0);
        conditions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        conditions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        conditions.Controls.Add(new InputField(when, "Когда показывать фильтр") { Margin = new Padding(0, 0, 10, 0) }, 0, 0);
        conditions.Controls.Add(new InputField(also, "Дополнительное условие"), 1, 0);
        grid.Controls.Add(Caption("Показывать при выполнении обоих условий · фильтры из строк выше", Small, Muted), 0, 2);
        grid.Controls.Add(conditions, 0, 3);
        var groupHint = Caption("Для повторяемой группы подчинённые фильтры задаются отдельно для каждого соединения.", Small, Muted);
        var groupRequired = new OptionCheck("При включении нужен хотя бы один выбор внутри группы") { Checked = field.Toggle && field.Required };
        var behavior = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        behavior.Controls.AddRange(new Control[] { groupHint, groupRequired });
        grid.Controls.Add(behavior, 0, 4);

        var toolbar = Grid(2, 1);
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var valueLabel = Caption("Варианты выбора", Strong);
        toolbar.Controls.Add(valueLabel, 0, 0);
        var remove = new CommandButton("Удалить строку", Glyph.Delete, CommandStyle.Quiet) { Anchor = AnchorStyles.Right };
        toolbar.Controls.Add(remove, 1, 0);
        grid.Controls.Add(toolbar, 0, 5);
        var values = new DataGridView
        {
            AccessibleName = "Значения фильтра", Dock = DockStyle.Fill, Margin = Padding.Empty, BackgroundColor = Surface,
            BorderStyle = BorderStyle.FixedSingle, GridColor = Border, RowHeadersWidth = 30, AllowUserToResizeRows = false,
            EditMode = DataGridViewEditMode.EditOnEnter, ColumnHeadersVisible = true, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            ColumnHeadersHeight = 28, EnableHeadersVisualStyles = false,
            ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Subtle, ForeColor = Ink, Font = Strong },
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            DefaultCellStyle = new DataGridViewCellStyle { BackColor = Input, ForeColor = Ink, SelectionBackColor = Selection,
                SelectionForeColor = SelectionInk, Padding = new Padding(5, 0, 5, 0) }
        };
        values.RowTemplate.Height = 60;
        values.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Вариант в списке", SortMode = DataGridViewColumnSortMode.NotSortable });
        values.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Текст для подстановки", SortMode = DataGridViewColumnSortMode.NotSortable });
        // Bind a scalar key. A DataGridView combo otherwise returns its formatted
        // string on edit, losing the condition object even though it looks selected.
        var choices = when.Items.Cast<object>().Select((item, index) => new
            { Index = index, Label = item.ToString(), Term = (item as ConditionItem)?.Term }).ToList();
        void AddConditionColumn(string title, string empty)
        {
            values.Columns.Add(new DataGridViewComboBoxColumn
            {
                HeaderText = title, SortMode = DataGridViewColumnSortMode.NotSortable,
                DropDownWidth = when.DropDownWidth, FlatStyle = FlatStyle.Flat, FillWeight = 120,
                DisplayStyleForCurrentCellOnly = true,
                DataSource = choices.Select(c => new { c.Index, Label = c.Index == 0 ? empty : c.Label }).ToList(),
                DisplayMember = "Label", ValueMember = "Index", ValueType = typeof(int),
                DefaultCellStyle = new DataGridViewCellStyle { NullValue = empty }
            });
        }
        values.Columns[0].FillWeight = 150;
        values.Columns[1].FillWeight = 87;
        AddConditionColumn("Показывать вариант", "Всегда");
        AddConditionColumn("Или при условии", "Без второго условия");
        foreach (DataGridViewColumn column in values.Columns)
            column.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        int Option(Condition? term) => term == null ? 0 :
            choices.FindIndex(c => c.Term?.Field == term.Field && c.Term.Value == term.Value);
        if (!field.Toggle)
            foreach (var v in field.Values)
                values.Rows[values.Rows.Add(v.Name, v.Output, Option(v.When), Option(v.OrWhen))].Tag = v.Id;
        remove.Click += (_, _) =>
        {
            values.EndEdit();
            var row = values.CurrentRow;
            if (row != null && !row.IsNewRow) values.Rows.Remove(row);
        };
        grid.Controls.Add(values, 0, 6);
        var hint = Caption("", Small, Muted);
        grid.Controls.Add(hint, 0, 7);
        void UpdateType()
        {
            bool list = kind.SelectedIndex == 0 || kind.SelectedIndex == 3;
            bool number = kind.SelectedIndex == 2;
            required.Visible = list || number;
            repeat.Visible = !list && !number;
            groupRequired.Visible = !list && !number;
            groupHint.Visible = list || number;
            values.Visible = remove.Visible = list;
            valueLabel.Text = list ? "Варианты выбора" : number ? "Ввод положительного числа" : "Значения переключателя · Да и Нет";
            hint.Text = kind.SelectedIndex == 3 ? "Для отдельной строки на каждый выбор вставьте этот фильтр в правило «Строка перечисления»." :
                list ? "При пустом втором столбце в ТТ попадёт текст из первого." :
                number ? "Знак ± и единицы измерения укажите в тексте правила." :
                "При создании правила доступны оба состояния переключателя.";
        }
        kind.SelectedIndexChanged += (_, _) => UpdateType();
        UpdateType();
        grid.Controls.Add(AdminWindows.Actions(out var ok, out var cancel, "Готово"), 0, 8);
        CancelButton = cancel;
        ok.Click += (_, _) =>
        {
            values.EndEdit();
            field.Name = name.Text.Trim();
            field.Section = section.Text.Trim();
            field.Toggle = kind.SelectedIndex == 1;
            field.Numeric = kind.SelectedIndex == 2;
            field.Multiple = kind.SelectedIndex == 3;
            field.Required = field.Toggle ? groupRequired.Checked : required.Checked;
            field.Repeat = field.Toggle && repeat.Checked;
            field.When = (when.SelectedItem as ConditionItem)?.Term;
            field.Also = also.Enabled ? (also.SelectedItem as ConditionItem)?.Term : null;
            field.Values = field.Toggle ? DemandFilter.BooleanValues() : new List<FilterValue>();
            if (!field.Toggle && !field.Numeric)
            {
                foreach (DataGridViewRow row in values.Rows)
                {
                    if (row.IsNewRow) continue;
                    var value = new FilterValue { Name = (row.Cells[0].Value?.ToString() ?? "").Trim() };
                    string? output = row.Cells[1].Value?.ToString()?.Trim();
                    if (!string.IsNullOrEmpty(output)) value.Output = output;
                    if (row.Cells[2].Value is int index) value.When = choices[index].Term;
                    if (row.Cells[3].Value is int alternative) value.OrWhen = choices[alternative].Term;
                    if (row.Tag is string id) value.Id = id;
                    field.Values.Add(value);
                }
            }
            try { book.Validate(); DialogResult = DialogResult.OK; }
            catch (UserInputException ex) { ContentDialog.Inform(this, "Проверьте фильтр", ex.Message); }
        };
    }
}
