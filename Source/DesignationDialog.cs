using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class DesignationDialog : Form
{
    private readonly TextBox prefix = new() { MaxLength = 80 }, mask = new() { MaxLength = 120 };
    private readonly ComboBox order = Choice(), zeros = Choice(), bodies = Choice();
    private readonly NumericUpDown first = new() { Minimum = 1, Maximum = 999, BorderStyle = BorderStyle.None };
    private readonly Label issue = Caption("", Small, Error);
    private readonly WorkshopGrid grid = new();
    private readonly CommandButton[] variants = new CommandButton[3];
    private readonly List<DesignationTemplate> templates;
    private readonly DesignationTemplate current;
    private readonly Action<List<DesignationTemplate>> save;
    internal readonly DesignationPlan? Preview;
    internal readonly DesignationTemplate Draft;
    internal string Prefix => prefix.Text.Trim();
    internal List<DesignationTemplate> Result { get; private set; }
    internal int Index { get; private set; }
    internal bool Deleted { get; private set; }

    internal DesignationDialog(List<DesignationTemplate> saved, int index, string basis, DesignationPlan? plan,
        Action<List<DesignationTemplate>> save)
    {
        Configure(this, "Шаблон обозначений", new Size(980, 650), new Size(740, 530));
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        templates = Result = saved;
        Index = index;
        this.save = save;
        current = saved[index];
        Draft = current.Copy();
        Preview = plan?.Preview();
        var root = Grid(1, 3);
        root.Padding = new Padding(16, 6, 16, 12);
        Rows(root, 48, 0, 48);
        Controls.Add(root);
        var bar = Grid(4, 1);
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var title = Caption("Шаблон «" + Draft.Name + "»", Section);
        bar.Controls.Add(title);
        var rename = new CommandButton("Переименовать", Glyph.Edit, CommandStyle.Quiet);
        var remove = new CommandButton("Удалить", Glyph.Delete, CommandStyle.Quiet) { Enabled = saved.Count > 1 };
        var create = new CommandButton("Сохранить как…", Glyph.Add);
        foreach (var button in new[] { rename, remove, create })
        {
            button.Anchor = AnchorStyles.Right;
            bar.Controls.Add(button);
        }
        root.Controls.Add(bar, 0, 0);
        var main = Grid(2, 1);
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 302));
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(main, 0, 1);
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Surface, Margin = Padding.Empty };
        main.Controls.Add(scroll);
        var settings = Grid(1, 16);
        settings.Dock = DockStyle.Top;
        settings.Height = 523;
        settings.Padding = new Padding(12, 6, 12, 10);
        Rows(settings, 34, 23, 33, 26, 33, 34, 41, 38, 24, 34, 27, 34, 27, 34, 32, 34);
        scroll.Controls.Add(settings);
        settings.Controls.Add(Caption("Формат обозначения", Strong));
        prefix.Text = basis;
        mask.Text = Draft.Mask;
        void AddField(string titleText, Control control)
        {
            settings.Controls.Add(Caption(titleText, Small, Muted));
            settings.Controls.Add(new InputField(control, titleText));
        }
        AddField("Основа", prefix);
        AddField("Шаблон", mask);
        var tokens = Grid(6, 1);
        foreach (var token in DesignationTemplate.Tokens)
        {
            tokens.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, token == "{Основа}" ? 32 : 13.6f));
            var insert = new CommandButton(token) { Dock = DockStyle.Fill, Font = Small, Margin = new Padding(1, 4, 1, 0) };
            insert.Click += (_, _) => { mask.SelectedText = token; mask.Focus(); };
            tokens.Controls.Add(insert);
        }
        settings.Controls.Add(tokens);
        settings.Controls.Add(Caption("{1} … {4}   Номера узлов по уровням\n{№}   000 для сборки, 001–999 для детали", Small, Muted));
        settings.Controls.Add(Caption("Нумерация деталей", Strong));
        settings.Controls.Add(Caption("Способ                                           Начать с", Small, Muted));
        var counter = Grid(2, 1);
        counter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        FixedLastColumn(counter, 78);
        order.Items.AddRange(new[] { "Сквозная", "По сборкам" });
        order.SelectedIndex = Draft.ByAssembly ? 1 : 0;
        first.Value = Draft.Start;
        counter.Controls.Add(new InputField(order, "Нумерация"));
        counter.Controls.Add(new InputField(first, "Начальный номер") { Margin = new Padding(7,0,0,0) });
        settings.Controls.Add(counter);
        zeros.Items.AddRange(new[] { "Подряд   009 → 010", "Без 0 в конце   009 → 011" });
        zeros.SelectedIndex = Draft.SkipZero ? 1 : 0;
        bodies.Items.AddRange(new[] { "По дереву", "В конце" });
        bodies.SelectedIndex = Draft.BodiesLast ? 1 : 0;
        AddField("Последовательность", zeros);
        AddField("Детали БЧ", bodies);
        var owner = Choice();
        var owners = Caption("Общая деталь", Small, Muted);
        settings.Controls.Add(owners);
        settings.Controls.Add(new InputField(owner, "Нумеровать от узла"));
        var right = Grid(1, 4);
        right.Margin = new Padding(14, 0, 0, 0);
        Rows(right, 30, 35, 44, 0);
        main.Controls.Add(right);
        right.Controls.Add(Caption("Варианты формата", Strong));
        var formats = Grid(3,1);
        for (int n = 0; n < 3; n++)
        {
            formats.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333f));
            string format = DesignationTemplate.Formats[n];
            var b = variants[n] = new CommandButton("") { Font = Small, Dock = DockStyle.Fill, Margin = new Padding(0,0,5,0) };
            b.Click += (_, _) => mask.Text = format;
            formats.Controls.Add(b);
        }
        right.Controls.Add(formats);
        right.Controls.Add(Caption("Предпросмотр", Strong));
        right.Controls.Add(grid);
        grid.Dock = DockStyle.Fill;
        grid.Margin = Padding.Empty;
        grid.BackgroundColor = Surface;
        grid.GridColor = Border;
        grid.BorderStyle = BorderStyle.None;
        grid.RowHeadersVisible = grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows =
            grid.MultiSelect = grid.EnableHeadersVisualStyles = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Subtle, ForeColor = Muted };
        grid.DefaultCellStyle = new DataGridViewCellStyle { BackColor = Surface, ForeColor = Ink,
            SelectionBackColor = SelectedRow, SelectionForeColor = SelectedInk };
        grid.Columns.Add("node", "№ узла");
        grid.Columns.Add("name", "Компонент");
        grid.Columns.Add("code", "Обозначение");
        grid.Columns[0].Width = 78;
        foreach (DataGridViewColumn c in grid.Columns)
        {
            c.ReadOnly = true;
            c.SortMode = DataGridViewColumnSortMode.NotSortable;
            if (c.Index != 0) c.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        }
        grid.RowTemplate.Height = 34;
        grid.ColumnHeadersHeight = 34;
        void FitGrid()
        {
            grid.ColumnHeadersHeight = grid.Dp(35);
            grid.Columns[0].Width = grid.Dp(78);
            foreach (DataGridViewRow row in grid.Rows) row.Height = grid.Dp(34);
            grid.PerformLayout();
        }
        Shown += (_, _) => FitGrid();
        grid.DpiChangedAfterParent += (_, _) => FitGrid();
        if (Preview == null)
            foreach (string label in new[] { "Главная сборка", "   Подсборка", "      Деталь", "      Деталь БЧ" })
                grid.Rows.Add("", label, "");
        else
            foreach (var item in Preview.Items.Where(i => !i.Library && !i.Excluded))
            {
                var r = grid.Rows[grid.Rows.Add("", new string(' ', Preview.NumberingOwner(item).Depth * 3) + item.Name, "")];
                r.Tag = item;
                if (item.Assembly && !item.Root)
                {
                    r.Cells[0] = new DataGridViewComboBoxCell { DataSource = Enumerable.Range(1, 9).ToArray(),
                        Value = item.Digit > 9 ? null : (object)item.Digit, FlatStyle = FlatStyle.Flat,
                        DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton };
                    r.Cells[0].ReadOnly = false;
                }
            }
        grid.EditMode = DataGridViewEditMode.EditOnEnter;
        grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        grid.CellValueChanged += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex == 0 && grid.Rows[e.RowIndex].Cells[0].Value is int digit)
            {
                ((DesignationItem)grid.Rows[e.RowIndex].Tag).Digit = digit;
                UpdatePreview();
            }
        };
        bool filling = false;
        var availableOwners = new List<ComponentNode>();
        void ShowOwners()
        {
            filling = true;
            owner.Items.Clear();
            var item = grid.CurrentRow?.Tag as DesignationItem;
            availableOwners.Clear();
            if (item != null) availableOwners.AddRange(item.Occurrences.Where(n => !Preview!.UnderExclusion(n)));
            owners.Visible = owner.Parent!.Parent!.Visible = availableOwners.Count > 1;
            if (item != null && availableOwners.Count > 1)
            {
                owners.Text = "Общая деталь «" + item.Name + "»";
                foreach (var node in availableOwners) owner.Items.Add("От узла «" + node.Parent!.Item.DisplayName + "»");
                owner.SelectedIndex = availableOwners.IndexOf(Preview!.NumberingOwner(item));
            }
            filling = false;
        }
        grid.SelectionChanged += (_, _) => ShowOwners();
        owner.SelectedIndexChanged += (_, _) =>
        {
            if (filling || owner.SelectedIndex < 0 || grid.CurrentRow?.Tag is not DesignationItem item) return;
            item.Owner = availableOwners[owner.SelectedIndex];
            UpdatePreview();
        };
        ShowOwners();
        var footer = Grid(3, 1);
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108));
        FixedLastColumn(footer, 176);
        footer.Controls.Add(issue);
        var cancel = new CommandButton("Отмена") { DialogResult = DialogResult.Cancel };
        var apply = new CommandButton("Применить шаблон", style: CommandStyle.Accent);
        foreach (var b in new[] { cancel, apply })
        {
            b.Dock = DockStyle.Fill;
            b.Margin = new Padding(6, 12, 0, 0);
            footer.Controls.Add(b);
        }
        root.Controls.Add(footer, 0, 2);
        CancelButton = cancel;
        apply.Click += (_, _) => Commit(false, false);
        remove.Click += (_, _) =>
        {
            if (ContentDialog.Ask(this, "Удалить шаблон", "Удалить «" + current.Name + "» из личных настроек?", "Удалить"))
                Commit(false, true);
        };
        rename.Click += (_, _) =>
        {
            if (AskName("Переименовать шаблон", Draft.Name) is string name)
            {
                Draft.Name = name;
                title.Text = "Шаблон «" + name + "»";
            }
        };
        create.Click += (_, _) =>
        {
            if (AskName("Сохранить как", Draft.Name + " (копия)") is string name)
            {
                Draft.Name = name;
                title.Text = "Шаблон «" + name + "»";
                Commit(true, false);
            }
        };
        foreach (var c in new[] { order, zeros, bodies }) c.SelectedIndexChanged += (_, _) => UpdatePreview();
        first.ValueChanged += (_, _) => UpdatePreview();
        prefix.TextChanged += (_, _) => UpdatePreview();
        mask.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        Draft.Mask = mask.Text.Trim();
        Draft.ByAssembly = order.SelectedIndex == 1;
        Draft.Start = (int)first.Value;
        Draft.SkipZero = zeros.SelectedIndex == 1;
        Draft.BodiesLast = bodies.SelectedIndex == 1;
        for (int n = 0; n < variants.Length; n++)
        {
            string form = DesignationTemplate.Formats[n];
            variants[n].Text = new DesignationTemplate { Mask = form }.Format(Prefix, "1111", 3);
            variants[n].Highlight = form == Draft.Mask;
            variants[n].Invalidate();
        }
        try { Draft.Validate(); }
        catch (UserInputException ex) { issue.Text = ex.Message; return; }
        issue.Text = "";
        if (Preview != null)
        {
            Preview.Template = Draft;
            Preview.Prefix = Prefix;
            Preview.Calculate();
            issue.Text = Preview.Error;
            foreach (DataGridViewRow r in grid.Rows) r.Cells[2].Value = ((DesignationItem)r.Tag).Code;
        }
        else
        {
            int number = Draft.Start;
            for (int n = 0; n < 4; n++)
            {
                if (Draft.SkipZero && number % 10 == 0) number++;
                grid.Rows[n].Cells[2].Value = Draft.Format(Prefix, n == 0 ? "" : "1", n < 2 ? 0 : number++);
            }
        }
    }

    private string? AskName(string caption, string value)
    {
        using var dialog = new Form { StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false,
            MaximizeBox = false, MinimizeBox = false, FormBorderStyle = FormBorderStyle.FixedDialog };
        Configure(dialog, caption, new Size(398, 110), new Size(340, 140));
        var text = new TextBox { Text = value, MaxLength = 80 };
        var layout = Grid(1, 2);
        layout.Padding = new Padding(17);
        Rows(layout, 34, 0);
        dialog.Controls.Add(layout);
        layout.Controls.Add(new InputField(text, "Название шаблона"));
        var ok = new CommandButton("Готово", style: CommandStyle.Accent)
            { Anchor = AnchorStyles.Bottom | AnchorStyles.Right, DialogResult = DialogResult.OK };
        layout.Controls.Add(ok);
        dialog.AcceptButton = ok;
        dialog.Shown += (_, _) => { text.Focus(); text.SelectAll(); };
        return dialog.ShowDialog(this) == DialogResult.OK ? text.Text.Trim() : null;
    }

    private void Commit(bool create, bool delete)
    {
        try
        {
            var next = templates.ToList();
            if (delete) next.RemoveAt(Index);
            else
            {
                Draft.Validate();
                if (next.Any(t => (create || t != current) && t.Name.Equals(Draft.Name, StringComparison.OrdinalIgnoreCase)))
                    throw new UserInputException("Такой шаблон уже есть. Укажите другое название.");
                if (create) next.Add(Draft.Copy());
                else next[Index] = Draft.Copy();
            }
            save(next);
            Deleted = delete;
            Result = next;
            Index = create ? next.Count - 1 : Math.Min(Index, next.Count - 1);
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) { issue.Text = ex.Message; }
    }
}
