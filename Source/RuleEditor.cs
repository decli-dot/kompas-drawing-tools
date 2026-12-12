using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class RuleEditor : Form
{
    internal static readonly string[] Actions =
        { "Отдельный пункт", "Дополнить пункт", "Подпункт", "Без номера", "Требовать вариант", "Строка перечисления", "Следующий пункт" };

    internal RuleEditor(RuleBook book, DemandRule rule)
    {
        Configure(this, "Правило технических требований", new Size(835, 705), new Size(700, 605));
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        var root = Grid(1, 11);
        root.Padding = new Padding(18, 5, 18, 5);
        Rows(root, 39, 34, 56, 58, 43, 41, 0, 44, 0, 26, 50);
        root.RowStyles[6].Height = 40;
        root.RowStyles[8].Height = 60;
        Controls.Add(root);
        var name = new TextBox { Text = rule.Name, MaxLength = 160 };
        root.Controls.Add(Caption("Название правила", Strong), 0, 0);
        root.Controls.Add(new InputField(name, "Название правила"), 0, 1);

        var destination = Grid(2, 2);
        destination.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 41));
        destination.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 59));
        Rows(destination, 24, 32);
        root.Controls.Add(destination, 0, 2);
        var action = Choice();
        action.Items.AddRange(Actions);
        action.SelectedIndex = (int)rule.Action;
        var parent = Choice();
        foreach (var p in book.Rules.Where(p => p != rule && (p.Action == RuleAction.Point || p.Action == RuleAction.Child) && p.Lines.Length <= 1))
        {
            parent.Items.Add(p);
            if (p.Id == rule.Parent) parent.SelectedItem = p;
        }
        destination.Controls.Add(Caption("Действие", Small, Muted), 0, 0);
        destination.Controls.Add(new InputField(action, "Действие") { Margin = new Padding(0, 0, 10, 0) }, 0, 1);
        destination.Controls.Add(Caption("Родительский пункт", Small, Muted), 1, 0);
        destination.Controls.Add(new InputField(parent, "Родительский пункт", "Выберите пункт"), 1, 1);
        var slot = Choice(editable: true);
        slot.Items.AddRange(book.Rules.Select(r => r.Slot).Where(s => s.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).ToArray());
        slot.Text = rule.Slot;
        var slots = Grid(1, 2);
        Rows(slots, 25, 33);
        slots.Controls.Add(Caption("Группа взаимоисключающих вариантов · выберите или введите название, если требуется", Small, Muted), 0, 0);
        slots.Controls.Add(new InputField(slot, "Группа вариантов"), 0, 1);
        root.Controls.Add(slots, 0, 3);

        var logic = Grid(2, 1);
        Rows(logic, 0);
        logic.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        logic.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 245));
        logic.Controls.Add(Caption("Условия · исключения действуют всегда", Strong), 0, 0);
        var mode = Choice();
        mode.Items.AddRange(new[] { "Все условия (И)", "Любое условие (ИЛИ)" });
        mode.SelectedIndex = rule.Any ? 1 : 0;
        logic.Controls.Add(new InputField(mode, "Логика условий") { Margin = new Padding(0, 6, 0, 4) }, 1, 0);
        root.Controls.Add(logic, 0, 4);

        var terms = new ListBox { Dock = DockStyle.Fill, BackColor = Surface, ForeColor = Ink,
            IntegralHeight = false, HorizontalScrollbar = true, BorderStyle = BorderStyle.FixedSingle,
            AccessibleName = "Условия правила", Margin = Padding.Empty };
        foreach (var c in rule.Conditions) terms.Items.Add(new ConditionItem(book, c));
        var addRow = Grid(4, 1);
        Rows(addRow, 0);
        addRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 1; i < 4; i++) addRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var select = Choice();
        ConditionItem.Fill(select, book, book.Filters, false);
        addRow.Controls.Add(new InputField(select, "Фильтр и значение", "Выберите фильтр и значение")
            { Margin = new Padding(0, 3, 8, 5) }, 0, 0);
        void Insert(bool exclude)
        {
            if (!(select.SelectedItem is ConditionItem choice)) { select.Focus(); select.DroppedDown = true; return; }
            var c = choice.Term;
            foreach (var item in terms.Items.Cast<ConditionItem>().ToList())
                if (item.Term.Field == c.Field && item.Term.Value == c.Value) terms.Items.Remove(item);
            var next = new ConditionItem(book, new Condition { Field = c.Field, Value = c.Value, Exclude = exclude });
            terms.Items.Add(next);
            terms.SelectedItem = next;
            select.SelectedIndex = -1;
        }
        var include = new CommandButton("Добавить") { Anchor = AnchorStyles.Left };
        var exclude = new CommandButton("Исключить", style: CommandStyle.Quiet) { Anchor = AnchorStyles.Left };
        var remove = new CommandButton("Убрать", Glyph.Delete, CommandStyle.Quiet) { Anchor = AnchorStyles.Left };
        include.Click += (_, _) => Insert(false);
        exclude.Click += (_, _) => Insert(true);
        remove.Click += (_, _) => { if (terms.SelectedIndex >= 0) terms.Items.RemoveAt(terms.SelectedIndex); };
        remove.Enabled = false;
        terms.SelectedIndexChanged += (_, _) => remove.Enabled = terms.SelectedIndex >= 0;
        addRow.Controls.Add(include, 1, 0);
        addRow.Controls.Add(exclude, 2, 0);
        addRow.Controls.Add(remove, 3, 0);
        root.Controls.Add(addRow, 0, 5);
        root.Controls.Add(terms, 0, 6);
        var textTitle = Caption("", Strong);
        var text = new TextBox { Text = TemplateFields.ForEditor(book, rule.Text), Multiline = true, AcceptsReturn = true, Dock = DockStyle.Fill, Margin = Padding.Empty,
            ScrollBars = ScrollBars.Vertical, ForeColor = Ink, BackColor = Input, BorderStyle = BorderStyle.FixedSingle,
            AccessibleName = "Содержание правила" };
        var textTools = Grid(2, 1);
        Rows(textTools, 0);
        textTools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        textTools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 255));
        var insert = Choice();
        insert.Items.AddRange(book.Filters.ToArray());
        insert.DropDownWidth = 410;
        insert.SelectionChangeCommitted += (_, _) =>
        {
            if (!(insert.SelectedItem is DemandFilter f)) return;
            text.SelectedText = "{{" + f.Name + "}}";
            insert.SelectedIndex = -1;
            text.Focus();
        };
        textTools.Controls.Add(textTitle, 0, 0);
        textTools.Controls.Add(new InputField(insert, "Вставить значение фильтра", "Вставить значение фильтра…")
            { Margin = new Padding(0, 5, 0, 5) }, 1, 0);
        root.Controls.Add(textTools, 0, 7);
        root.Controls.Add(text, 0, 8);
        var hint = Caption("", Small, Muted);
        void UpdateHint() => hint.Text = text.Text.Contains("[[R")
            ? "Внутри [[ ]] укажите Ra или Rz и значение. Точку поставьте после ]]."
            : "Пустой список условий означает «всегда». Номера пунктов проставит КОМПАС.";
        text.TextChanged += (_, _) => UpdateHint();
        UpdateHint();
        root.Controls.Add(hint, 0, 9);
        root.Controls.Add(AdminWindows.Actions(out var ok, out var cancel, "Готово"), 0, 10);
        CancelButton = cancel;
        void UpdateAction()
        {
            var kind = (RuleAction)action.SelectedIndex;
            insert.Enabled = kind != RuleAction.Require;
            parent.Enabled = kind is RuleAction.Child or RuleAction.Append or RuleAction.ListItem or RuleAction.FollowingPoint;
            textTitle.Text = kind == RuleAction.Require ? "Сообщение, если в указанной группе нет подходящего варианта" :
                kind == RuleAction.Append ? "Дополнение · предложения объединяются в один абзац" :
                kind == RuleAction.ListItem ? "Строка без номера · по одной на каждый выбор" :
                kind == RuleAction.FollowingPoint ? "Пункт после родительского и всех его строк" :
                "Текст · каждый пункт с новой строки";
        }
        action.SelectedIndexChanged += (_, _) => UpdateAction();
        UpdateAction();
        ok.Click += (_, _) =>
        {
            if (select.SelectedItem != null)
            {
                ContentDialog.Inform(this, "Условие ещё не добавлено", "Нажмите «Добавить» или «Исключить» для выбранного значения.");
                return;
            }
            rule.Name = name.Text.Trim();
            rule.Action = (RuleAction)action.SelectedIndex;
            rule.Parent = rule.NeedsParent ? (parent.SelectedItem as DemandRule)?.Id ?? "" : "";
            rule.Slot = slot.Text.Trim();
            rule.Any = mode.SelectedIndex == 1;
            rule.Conditions = terms.Items.Cast<ConditionItem>().Select(t => t.Term).ToList();
            try
            {
                rule.Text = TemplateFields.FromEditor(book, text.Text.Trim());
                book.Validate();
                DialogResult = DialogResult.OK;
            }
            catch (UserInputException ex) { ContentDialog.Inform(this, "Проверьте правило", ex.Message); }
        };
    }
}
