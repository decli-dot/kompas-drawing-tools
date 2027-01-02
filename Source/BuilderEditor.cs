using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class BuilderEditor : Form
{
    private readonly CatalogStore.Session session;
    private RuleBook draft;
    private readonly WorkspaceTabs tabs = new() { Margin = Padding.Empty, AccessibleName = "Фильтры и правила" };
    private readonly ListView fields = List("Фильтры", "Раздел", "Фильтр", "Значения", "Когда показывать");
    private readonly ListView rules = List("Правила", "Правило", "Действие", "Условия", "Вариант");
    private readonly TextBox query = new TextBox();
    private readonly Label found = Caption("", Small, Muted);
    private readonly CommandButton nextMatch = new CommandButton("Найти далее") { Anchor = AnchorStyles.Right };
    private readonly TextBox details = new TextBox { BackColor = Surface, ForeColor = Ink, Dock = DockStyle.Fill,
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, AccessibleName = "Описание" };
    private readonly CommandButton save;
    private bool dirty;
    private bool OnRules => tabs.SelectedIndex == 1;
    private ListView Current => OnRules ? rules : fields;
    private int Selected => Current.SelectedIndices.Count == 0 ? -1 : Current.SelectedIndices[0];

    private static ListView List(string title, params string[] headers)
    {
        var list = new SquareListView
        {
            AccessibleName = title, Dock = DockStyle.Fill, BackColor = Surface, ForeColor = Ink, BorderStyle = BorderStyle.None,
            FullRowSelect = true, MultiSelect = false, HideSelection = false, View = View.Details, ShowItemToolTips = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable
        };
        ThemeScrollBar(list);
        foreach (string header in headers) list.Columns.Add(header);
        void Fit()
        {
            int w = Math.Max(1, Math.Min(list.ClientSize.Width, list.Width - SystemInformation.VerticalScrollBarWidth) - list.Dp(2));
            int[] sizes = { 24, 23, 32, 21 };
            int left = w;
            for (int i = 0; i < sizes.Length; i++)
            {
                int width = i == sizes.Length - 1 ? left : w * sizes[i] / 100;
                if (list.Columns[i].Width != width) list.Columns[i].Width = width;
                left -= width;
            }
        }
        list.SizeChanged += (_, _) => Fit();
        list.VisibleChanged += (_, _) => { if (list.Visible) Fit(); };
        return list;
    }

    internal BuilderEditor(CatalogStore.Session session)
    {
        this.session = session;
        draft = session.Data.Rules.Copy();
        Configure(this, "Администратор · конструктор ТТ", new Size(1050, 680), new Size(760, 553));
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        ThemeScrollBar(details);
        var root = Grid(1, 6);
        root.Padding = new Padding(18, 6, 18, 5);
        Rows(root, 52, 43, 0, 53, 106, 55);
        Controls.Add(root);
        var heading = Grid(2, 1);
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.Controls.Add(Caption("Фильтры и правила", Title), 0, 0);
        var test = new CommandButton("Проверить набор…") { Anchor = AnchorStyles.Right };
        test.Click += (_, _) =>
        {
            using var dialog = new BuilderDialog(draft, testing: true);
            dialog.ShowDialog(this);
        };
        heading.Controls.Add(test, 1, 0);
        root.Controls.Add(heading, 0, 0);
        var search = Grid(4, 1);
        Rows(search, 0);
        search.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        search.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        search.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126));
        search.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        search.Controls.Add(Caption("Поиск · Ctrl+F", Body), 0, 0);
        search.Controls.Add(new InputField(query, "Поиск по текущей вкладке", "Название или текст")
            { Margin = new Padding(0, 5, 10, 5) }, 1, 0);
        search.Controls.Add(found, 2, 0);
        search.Controls.Add(nextMatch, 3, 0);
        query.TextChanged += (_, _) => FindMatch(0);
        nextMatch.Click += (_, _) => FindMatch(1);
        root.Controls.Add(search, 0, 1);
        foreach (var view in new[] { fields, rules })
        {
            var page = new TabPage(view.AccessibleName) { BackColor = Surface, Padding = new Padding(5),
                UseVisualStyleBackColor = false, Font = Body, Tag = view == fields ? Symbol.Filter : Symbol.Requirements };
            page.Controls.Add(view);
            tabs.TabPages.Add(page);
            view.DoubleClick += (_, _) => Edit(false, false);
            view.SelectedIndexChanged += (_, _) => Describe();
            view.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Edit(false, false); }
                else if (e.KeyCode == Keys.Delete) { e.SuppressKeyPress = true; Remove(); }
            };
        }
        tabs.SelectedIndexChanged += (_, _) => { Reload(0); FindMatch(0); };
        root.Controls.Add(tabs, 0, 2);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty, Padding = new Padding(0, 9, 0, 0) };
        void Button(string text, string glyph, Action click)
        {
            var b = new CommandButton(text, glyph, CommandStyle.Quiet);
            b.Click += (_, _) => click();
            bar.Controls.Add(b);
        }
        Button("Создать", Glyph.Add, () => Edit(true, false));
        Button("Изменить", Glyph.Edit, () => Edit(false, false));
        Button("Копировать", "", () => Edit(true, true));
        Button("Удалить", Glyph.Delete, Remove);
        Button("Вверх", "", () => MoveItem(-1));
        Button("Вниз", "", () => MoveItem(1));
        root.Controls.Add(bar, 0, 3);
        var panel = new SurfacePanel(Surface) { Dock = DockStyle.Fill, Padding = new Padding(12, 10, 8, 8) };
        panel.Controls.Add(details);
        root.Controls.Add(panel, 0, 4);
        var footer = (TableLayoutPanel)AdminWindows.Actions(out save, out var cancel, "Сохранить каталог");
        footer.Controls.Add(Caption("Порядок строк задаёт порядок вывода.", Small, Muted), 0, 0);
        root.Controls.Add(footer, 0, 5);
        CancelButton = cancel;
        save.Enabled = false;
        save.Click += (_, _) =>
        {
            try
            {
                session.SaveBuilder(draft);
                dirty = false;
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex) { ContentDialog.Fail(this, "Сохранение каталога", ex); }
        };
        FormClosing += (_, e) =>
        {
            if (dirty && !ContentDialog.Ask(this, "Закрыть без сохранения?", "Изменения фильтров и правил будут потеряны.", "Закрыть"))
                e.Cancel = true;
        };
        Load += (_, _) => { Reload(0); FindMatch(0); };
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F))
        {
            query.Focus();
            query.SelectAll();
            return true;
        }
        if (keyData == Keys.Escape && query.TextLength != 0)
        {
            query.Clear();
            Current.Focus();
            return true;
        }
        if (keyData == Keys.F3 || keyData == (Keys.Shift | Keys.F3) || query.Focused && keyData == Keys.Enter)
        {
            FindMatch(keyData == Keys.F3 || keyData == Keys.Enter ? 1 : -1);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // Search without filtering or reordering. Rows stay aligned with the draft.
    private void FindMatch(int direction)
    {
        string term = query.Text.Trim();
        nextMatch.Enabled = false;
        if (term.Length == 0) { found.Text = ""; return; }
        bool Contains(string value) => value.IndexOf(term, StringComparison.CurrentCultureIgnoreCase) >= 0;
        var matches = Current.Items.Cast<ListViewItem>().Where(item =>
            Contains(item.ToolTipText) || item.SubItems.Cast<ListViewItem.ListViewSubItem>().Any(s => Contains(s.Text))).ToArray();
        SetLiveText(found, matches.Length == 0 ? "Нет совпадений" : "Найдено · " + matches.Length);
        nextMatch.Enabled = matches.Length > 1;
        if (matches.Length == 0) return;
        var match = direction < 0 ? matches.LastOrDefault(m => m.Index < Selected) ?? matches.Last() :
            matches.FirstOrDefault(m => m.Index >= Selected + direction) ?? matches.First();
        match.Selected = match.Focused = true;
        match.EnsureVisible();
    }

    private void Describe()
    {
        int i = Selected;
        details.Clear();
        if (i < 0) return;
        if (OnRules && i < draft.Rules.Count)
        {
            var r = draft.Rules[i];
            string target = r.NeedsParent ? " → " + draft.Rules.First(t => t.Id == r.Parent).Name : "";
            details.Text = r.Name + target + Environment.NewLine + draft.Explain(r) + Environment.NewLine +
                (r.Text.Length == 0 ? "Текст собирается из дополнений." : TemplateFields.ForEditor(draft, r.Text));
        }
        else if (!OnRules && i < draft.Filters.Count)
        {
            var f = draft.Filters[i];
            var used = draft.Rules.Where(r => r.Conditions.Any(c => c.Field == f.Id) || TemplateFields.Keys(r.Text).Contains(f.Id)).Select(r => r.Name);
            details.Text = f.Name + (f.Required ? " · обязательный" : "") + (f.Repeat ? " · повторяемая группа" : "") +
                (f.Multiple ? " · множественный выбор" : "") +
                (f.When == null ? "" : " · показывать, если " + draft.Explain(f.When)) +
                (f.Also == null ? "" : " и " + draft.Explain(f.Also)) +
                Environment.NewLine + (f.Numeric ? "Положительное число" : string.Join(" / ",
                    f.Values.Select(v => v.When == null ? v.Name : v.Name + " (" + draft.Explain(v.When) +
                        (v.OrWhen == null ? "" : " ИЛИ " + draft.Explain(v.OrWhen)) + ")"))) +
                Environment.NewLine + "Правила · " + string.Join(", ", used);
        }
    }

    private void Reload(int select)
    {
        var list = Current;
        list.BeginUpdate();
        list.Items.Clear();
        if (OnRules)
        {
            foreach (var r in draft.Rules)
            {
                string action = RuleEditor.Actions[(int)r.Action] + (r.NeedsParent ? " → " + draft.Rules.First(t => t.Id == r.Parent).Name : "");
                list.Items.Add(new ListViewItem(new[] { r.Name, action, draft.Explain(r), r.Slot }) { ToolTipText = TemplateFields.ForEditor(draft, r.Text) });
            }
        }
        else foreach (var f in draft.Filters)
        {
            string values = f.Repeat ? "Повторяемая группа" : f.Toggle ? "Переключатель" : f.Numeric ? "Число" : string.Join(", ", f.Values);
            string when = f.When == null ? "Всегда" : draft.Explain(f.When) + (f.Also == null ? "" : " и " + draft.Explain(f.Also));
            list.Items.Add(new ListViewItem(new[] { f.Section, f.Name, values, when }));
        }
        list.EndUpdate();
        if (list.Items.Count > 0)
        {
            var item = list.Items[Math.Max(0, Math.Min(select, list.Items.Count - 1))];
            item.Selected = item.Focused = true;
            item.EnsureVisible();
        }
        Describe();
    }

    private void ApplyDraft(RuleBook next, int select)
    {
        try { next.Validate(); }
        catch (UserInputException ex) { ContentDialog.Fail(this, "Проверьте связи", ex); return; }
        draft = next;
        save.Enabled = dirty = true;
        query.Clear();
        Reload(select);
        Current.Focus();
    }

    private void Edit(bool create, bool duplicate)
    {
        int i = Selected;
        if ((!create || duplicate) && i < 0) return;
        var next = draft.Copy();
        if (OnRules)
        {
            var rule = create && !duplicate ? new DemandRule() : next.Rules[i];
            if (duplicate)
            {
                rule = draft.Copy().Rules[i];
                rule.Id = Guid.NewGuid().ToString("N");
                rule.Name += " · копия";
            }
            if (create)
            {
                i = i < 0 ? next.Rules.Count : i + 1;
                next.Rules.Insert(i, rule);
            }
            using var dialog = new RuleEditor(next, rule);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
        }
        else
        {
            var field = create && !duplicate ? new DemandFilter() : next.Filters[i];
            if (duplicate)
            {
                field = draft.Copy().Filters[i];
                field.Id = Guid.NewGuid().ToString("N");
                field.Name += " · копия";
            }
            if (create)
            {
                i = next.Filters.Count;
                next.Filters.Add(field);
            }
            using var dialog = new BuilderFilterEditor(next, field);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
        }
        ApplyDraft(next, i);
    }

    private void Remove()
    {
        int i = Selected;
        if (i < 0) return;
        var next = draft.Copy();
        string name = OnRules ? next.Rules[i].Name : next.Filters[i].Name;
        if (!ContentDialog.Ask(this,OnRules ? "Удалить правило?" : "Удалить фильтр?",
            "Изменение вступит в силу после сохранения каталога.","Удалить",
            new DialogSubject(name,OnRules ? "Правило" : "Фильтр",Symbol.Filter))) return;
        if (OnRules) next.Rules.RemoveAt(i);
        else next.Filters.RemoveAt(i);
        ApplyDraft(next, i);
    }

    private void MoveItem(int offset)
    {
        int i = Selected, j = i + offset;
        if (i < 0 || j < 0 || j >= Current.Items.Count) return;
        var next = draft.Copy();
        if (OnRules) (next.Rules[i], next.Rules[j]) = (next.Rules[j], next.Rules[i]);
        else (next.Filters[i], next.Filters[j]) = (next.Filters[j], next.Filters[i]);
        ApplyDraft(next, j);
    }
}

internal sealed class ConditionItem
{
    internal Condition Term { get; }
    private readonly string label;
    internal ConditionItem(RuleBook book, Condition condition) { Term = condition; label = book.Explain(condition); }
    public override string ToString() => label;

    internal static void Fill(ComboBox combo, RuleBook book, IEnumerable<DemandFilter> fields, bool parent)
    {
        foreach (var f in fields)
        foreach (var v in f.Values)
        {
            if (parent && f.Repeat && v.Id != "yes") continue;
            combo.Items.Add(new ConditionItem(book, new Condition { Field = f.Id, Value = v.Id }));
        }
        combo.DropDownWidth = Math.Max(combo.Dp(320), combo.Items.Cast<object>()
            .Select(item => TextRenderer.MeasureText(item.ToString(), Body).Width + combo.Dp(44)).DefaultIfEmpty().Max());
    }
}
