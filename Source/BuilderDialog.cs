using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class BuilderDialog : Form
{
    private readonly RuleBook book;
    private readonly List<BuilderPreset> saved;
    private readonly Action<BuilderPreset, bool>? persist;
    private readonly ComboBox sets = Choice();
    private readonly CommandButton forget = CommandButton.DeletePreset();
    private readonly CommandButton remember = CommandButton.Remember("Запомнить как…");
    private readonly Panel filters = new Panel { AutoScroll = true, Margin = Padding.Empty, Dock = DockStyle.Fill };
    private readonly Label count = Caption("", Strong);
    private readonly OptionCheck explain = new OptionCheck("Показать условия");
    private readonly DemandPreviewBox preview = ReadOnlyBox("Сформированные требования");
    private readonly TextBox warnings = ReadOnlyBox("Замечания к набору");
    private readonly TableLayoutPanel right = Grid(1, 3);
    private readonly Dictionary<(string Field, int Group, string Option), Control> editors =
        new Dictionary<(string, int, string), Control>();
    private readonly Label saveStatus = Caption("Запись в КОМПАС — из главного окна.", Small, Muted);
    private readonly CommandButton accept;
    private BuilderPreset input = new BuilderPreset();
    private string savedName = "";
    private BuilderResult current = new BuilderResult();
    private bool review;
    private bool arranging;
    internal BuilderPreset Result => current.Active.Copy();

    private static DemandPreviewBox ReadOnlyBox(string label) => new DemandPreviewBox
    {
        Multiline = true, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Surface, ForeColor = Ink,
        ScrollBars = ScrollBars.Vertical, ReadOnly = true, AccessibleName = label, Margin = Padding.Empty
    };

    internal BuilderDialog(RuleBook book, BuilderPreset? initial = null, IEnumerable<BuilderPreset>? presets = null,
        Action<BuilderPreset, bool>? persist = null, bool testing = false)
    {
        this.book = book;
        this.persist = persist;
        saved = presets?.ToList() ?? new List<BuilderPreset>();
        string title = testing ? "Проверка правил" : "Конструктор ТТ";
        Configure(this, title, new Size(1140, 765), new Size(720, 470));
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        var root = Grid(1, 4);
        root.Padding = new Padding(18, 6, 18, 4);
        Rows(root, 46, 50, 0, 54);
        Controls.Add(root);
        root.Controls.Add(Caption(title, Title), 0, 0);
        var toolbar = Grid(4, 1);
        Rows(toolbar, 0);
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 115));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.Controls.Add(Caption("Набор условий", Body), 0, 0);
        toolbar.Controls.Add(new InputField(sets, "Набор условий", "Свой набор") { Margin = new Padding(0, 8, 10, 8) }, 1, 0);
        forget.Anchor = remember.Anchor = AnchorStyles.Left;
        forget.Visible = remember.Visible = persist != null;
        toolbar.Controls.Add(remember, 2, 0);
        toolbar.Controls.Add(forget, 3, 0);
        root.Controls.Add(toolbar, 0, 1);
        var area = Grid(2, 1);
        area.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 416));
        area.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(area, 0, 2);
        filters.SizeChanged += (_, _) => FitCards();
        area.Controls.Add(filters, 0, 0);
        var card = new SurfacePanel(Surface) { Dock = DockStyle.Fill, Padding = new Padding(16, 8, 6, 12),
            Margin = new Padding(10, 0, 0, 0) };
        Rows(right, 43, 1, 0);
        card.Controls.Add(right);
        area.Controls.Add(card, 1, 0);
        var header = Grid(2, 1);
        Rows(header, 0);
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        FixedLastColumn(header, 172);
        header.Controls.Add(count, 0, 0);
        ClientSizeChanged += (_, _) => UpdateCount();
        header.Controls.Add(explain, 1, 0);
        right.Controls.Add(header, 0, 0);
        warnings.ForeColor = Error;
        right.Controls.Add(warnings, 0, 1);
        right.Controls.Add(preview, 0, 2);
        var actions = AdminWindows.Actions(out accept, out var cancel, testing ? "Закрыть" : "Выбрать ТТ");
        root.Controls.Add(actions, 0, 3);
        if (testing) cancel.Visible = false;
        else
        {
            cancel.Text = "Закрыть";
            cancel.Size = cancel.GetPreferredSize(Size.Empty);
            ((TableLayoutPanel)actions).Controls.Add(saveStatus, 0, 0);
        }
        AcceptButton = accept;
        CancelButton = cancel;
        accept.Click += (_, _) =>
        {
            if (!testing && review && !ContentDialog.Ask(this, "Условия изменились",
                "Часть сохранённых условий больше недоступна. Использовать показанный набор?", "Использовать")) return;
            DialogResult = DialogResult.OK;
        };
        explain.CheckedChanged += (_, _) => preview.ShowRequirements(current.MarkedPreview(explain.Checked));
        sets.SelectionChangeCommitted += (_, _) =>
        {
            if (sets.SelectedItem is BuilderPreset preset) LoadSet(preset);
        };
        remember.Click += (_, _) => SaveSet();
        forget.Click += (_, _) => ForgetSet();
        Testing = testing;
        ReloadSets();
        // Generated cards already use device pixels. Build them after the fixed
        // part of the dialog has completed its initial scale pass.
        Load += (_, _) => LoadSet(initial ?? (BuilderPreset)sets.Items[0]);
        Shown += (_, _) => FitCards();
    }

    private bool Testing { get; }

    private void ReloadSets()
    {
        sets.Items.Clear();
        sets.Items.Add(new BuilderPreset { Name = "Новый набор" });
        sets.Items.AddRange(saved.ToArray());
    }

    private void LoadSet(BuilderPreset preset)
    {
        input = preset.ForCatalog(book).Copy();
        sets.SelectedItem = sets.Items.Cast<BuilderPreset>().FirstOrDefault(p => p.Name == preset.Name);
        savedName = sets.SelectedItem is BuilderPreset item && saved.Contains(item) ? item.Name : "";
        if (sets.SelectedIndex == 0) input.Name = "";
        review = DemandGenerator.HasMissingValues(input, DemandGenerator.Generate(book, input));
        RefreshResult(true);
        filters.AutoScrollPosition = Point.Empty;
    }

    private void Changed()
    {
        input.Name = "";
        sets.SelectedIndex = -1;
        RefreshResult(false);
    }

    private void RefreshResult(bool rebuild)
    {
        var previous = current;
        current = DemandGenerator.Generate(book, input);
        if (rebuild || !current.Fields.SequenceEqual(previous.Fields) ||
            !current.HiddenChoices.SetEquals(previous.HiddenChoices)) BuildCards();
        UpdateCount();
        preview.ShowRequirements(current.MarkedPreview(explain.Checked));
        var messages = current.Errors.ToList();
        if (review) messages.Insert(0, "Каталог изменён. Проверьте оставшиеся условия.");
        warnings.Visible = messages.Count != 0;
        string nextWarning = string.Join(Environment.NewLine, messages);
        if (warnings.Text != nextWarning)
        {
            warnings.Text = nextWarning;
            SetLiveText(saveStatus, messages.Count > 0 ? "Проверьте условия. " + messages[0] :
                "Замечания устранены. Запись в КОМПАС — из главного окна.", urgent: messages.Count > 0);
        }
        right.RowStyles[1].Height = messages.Count == 0 ? 0 : this.Dp(Math.Min(100, 26 + 24 * messages.Count));
        accept.Enabled = Testing || current.Ready;
        remember.Enabled = current.Ready;
        forget.Enabled = sets.SelectedItem is BuilderPreset p && saved.Contains(p);
    }

    private void UpdateCount()
    {
        int n = current.Template?.Contents.Count(e => e.Numbered) ?? 0;
        count.Text = (ClientSize.Width < this.Dp(800) ? "ТТ · " : "Предпросмотр · ") + n;
    }

    private void FitCards()
    {
        if (arranging) return;
        arranging = true;
        try
        {
            int height = filters.Controls.Cast<Control>().Sum(c => c.Height + this.Dp(9));
            int width = Math.Max(1, filters.Width - (height > filters.Height ? SystemInformation.VerticalScrollBarWidth : 0) - this.Dp(3));
            int top = filters.AutoScrollPosition.Y;
            foreach (Control card in filters.Controls)
            {
                card.SetBounds(0, top, width, card.Height);
                top += card.Height + this.Dp(9);
            }
        }
        finally { arranging = false; }
    }

    private void BuildCards()
    {
        var previous = editors.FirstOrDefault(item => item.Value.ContainsFocus);
        editors.Clear();
        int offset = -filters.AutoScrollPosition.Y;
        filters.SuspendLayout();
        filters.AutoScrollPosition = Point.Empty;
        foreach (Control c in filters.Controls.Cast<Control>().ToArray()) c.Dispose();
        var groups = current.Fields.GroupBy(x => (x.Field.Section, Root: book.GroupOf(x.Field.Id), x.Index))
            .OrderBy(g => book.Filters.FindIndex(f => f.Id == (g.Key.Root ?? g.First().Field.Id)));
        foreach (var group in groups)
        {
            var (section, root, index) = group.Key;
            var rows = new List<(Control View, int Height)>();
            string label = section.Length == 0 ? "Условия" : section;
            var repeated = root == null ? null : book.Filters.First(f => f.Id == root);
            int instances = root == null ? 1 : current.Active.Picks.Count(p => p.Field == root);
            if (instances > 1) label += " · " + (index + 1);
            void Track(Control editor, string id, string option = "")
            {
                if (instances > 1) editor.AccessibleName += " · " + label;
                editors.Add((id, index, option), editor);
            }
            var head = Grid(2, 1);
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var first = group.First().Field;
            bool titleToggle = first.Toggle && !first.Repeat && first.Name == label;
            if (!titleToggle) head.Controls.Add(Caption(label, Strong), 0, 0);
            if (index > 0 && group.Any(item => item.Field == repeated))
            {
                var remove = new CommandButton("Убрать", Glyph.Delete, CommandStyle.Quiet)
                    { Anchor = AnchorStyles.Right, AccessibleName = "Убрать · " + label };
                remove.Click += (_, _) =>
                {
                    bool Belongs(BuilderPick p) => book.Filters.Any(f => f.Id == p.Field) && book.GroupOf(p.Field) == root;
                    input.Picks.RemoveAll(p => Belongs(p) && p.Index == index);
                    foreach (var p in input.Picks.Where(p => Belongs(p) && p.Index > index)) p.Index--;
                    Changed();
                    FocusGroup(root!, Math.Min(index, instances - 2));
                };
                head.Controls.Add(remove, 1, 0);
            }
            rows.Add((head, index == 0 ? 29 : 36));

            InputField SingleChoice(DemandFilter field, bool compact = false)
            {
                var combo = Choice();
                string prompt = compact && field.Id == "bch-parameter" ? "Выберите" : "Выберите значение";
                combo.Items.Add(new FilterValue { Id = "", Name = field.Required ? prompt : "Не задано" });
                combo.Items.AddRange(field.Values.Where(v => !current.HiddenChoices.Contains((v, index))).ToArray());
                combo.Enabled = combo.Items.Count > 1;
                string selectedId = current.Active.Get(field.Id, index);
                combo.SelectedItem = combo.Items.Cast<FilterValue>().First(v => v.Id == selectedId);
                if (!compact)
                    combo.DropDownWidth = Math.Max(this.Dp(280), field.Values.Max(v => TextRenderer.MeasureText(v.Name, Body).Width) + this.Dp(42));
                combo.SelectionChangeCommitted += (_, _) =>
                {
                    if (combo.SelectedItem is FilterValue selected)
                    {
                        input.Set(field.Id, selected.Id, index);
                        Changed();
                    }
                };
                var editor = new InputField(combo, field.Name);
                Track(combo, field.Id);
                return editor;
            }

            DemandFilter? pairedValue = null;
            foreach (var pair in group)
            {
                var field = pair.Field;
                if (field == pairedValue) continue;
                string value = current.Active.Get(field.Id, index);
                if (field.Toggle)
                {
                    if (index > 0 && field.Repeat) continue;
                    // A section qualifier disambiguates names in the rule editor.
                    // The card heading already identifies the section for the user.
                    string suffix = " · " + section;
                    string title = field.Name.EndsWith(suffix, StringComparison.Ordinal)
                        ? field.Name.Substring(0, field.Name.Length - suffix.Length) : field.Name;
                    var check = new OptionCheck(title) { Checked = value == "yes", AccessibleName = field.Name };
                    Track(check, field.Id);
                    check.CheckedChanged += (_, _) => { input.Set(field.Id, check.Checked ? "yes" : "no", index); Changed(); };
                    if (titleToggle && field == first)
                    {
                        check.Font = Strong;
                        head.Controls.Add(check, 0, 0);
                    }
                    else rows.Add((check, 29));
                }
                else if (field.Multiple)
                {
                    rows.Add((Caption(field.Name, Small, Muted), 24));
                    var choices = field.Values.Where(v => !current.HiddenChoices.Contains((v, index))).ToList();
                    if (choices.Count == 0) continue;
                    int width = choices.Max(v => TextRenderer.MeasureText(v.Name, Body).Width) + this.Dp(36);
                    int columns = Math.Max(1, Math.Min(3, this.Dp(360) / width));
                    int lines = (choices.Count + columns - 1) / columns;
                    var checks = Grid(columns, lines);
                    checks.AccessibleName = field.Name;
                    for (int i = checks.ColumnStyles.Count; i < columns; i++) checks.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
                    for (int i = checks.RowStyles.Count; i < lines; i++) checks.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / lines));
                    var selected = new HashSet<string>(field.Selected(value).Select(v => v.Id));
                    for (int i = 0; i < choices.Count; i++)
                    {
                        var choice = choices[i];
                        var check = new OptionCheck(choice.Name, rowChoice:true) { Checked = selected.Contains(choice.Id) };
                        Track(check, field.Id, choice.Id);
                        check.CheckedChanged += (_, _) =>
                        {
                            if (check.Checked) selected.Add(choice.Id);
                            else selected.Remove(choice.Id);
                            input.Set(field.Id, string.Join(",", choices.Where(v => selected.Contains(v.Id)).Select(v => v.Id)), index);
                            Changed();
                        };
                        checks.Controls.Add(check, i % columns, i / columns);
                    }
                    rows.Add((checks, lines * 30));
                }
                else if (field.Numeric)
                {
                    rows.Add((Caption(field.Name, Small, Muted), 24));
                    var number = new TextBox { Text = input.Get(field.Id, index) };
                    number.TextChanged += (_, _) =>
                    {
                        input.Set(field.Id, number.Text, index);
                        Changed();
                    };
                    rows.Add((new InputField(number, field.Name) { Margin = new Padding(0, 0, 0, this.Dp(4)) }, 37));
                    Track(number, field.Id);
                }
                else if (field.Id == "bch-parameter" && field.When?.Field == "bch-cut")
                {
                    // Only the active series belongs in this row. Keep the value slot stable before selection.
                    pairedValue = group.Select(p => p.Field).FirstOrDefault(f =>
                        f.Id is "bch-ra" or "bch-rz" && f.When?.Field == field.Id && !f.Toggle && !f.Multiple && !f.Numeric);
                    var parameter = SingleChoice(field, compact: true);
                    InputField amount;
                    if (pairedValue != null) amount = SingleChoice(pairedValue, compact: true);
                    else
                    {
                        var pending = Choice();
                        pending.Enabled = false;
                        amount = new InputField(pending, "Значение шероховатости БЧ в микрометрах", "Выберите значение");
                    }
                    var fields = RoughnessFields(parameter, amount, this.Dp(96));
                    fields.Margin = new Padding(0, 0, 0, this.Dp(4));
                    rows.Add((fields, 60));
                }
                else
                {
                    rows.Add((Caption(field.Name, Small, Muted), 24));
                    var editor = SingleChoice(field);
                    editor.Margin = new Padding(0, 0, 0, this.Dp(4));
                    rows.Add((editor, 37));
                }
            }
            if (root != null && index == instances - 1 && group.Any(x => x.Field == repeated) && current.Active.Get(root) == "yes")
            {
                var add = new CommandButton("Добавить группу", Glyph.Add, CommandStyle.Quiet)
                    { Anchor = AnchorStyles.Left, AccessibleName = "Добавить группу · " + section };
                add.Click += (_, _) =>
                {
                    input.Set(root, "yes", index + 1);
                    Changed();
                    FocusGroup(root, index + 1);
                };
                rows.Add((add, 36));
            }
            var area = new SurfacePanel(Surface) { AccessibleName = label, AccessibleRole = AccessibleRole.Grouping,
                Padding = new Padding(this.Dp(13), this.Dp(7), this.Dp(13), this.Dp(9)),
                Height = rows.Sum(r => this.Dp(r.Height)) + this.Dp(18), Tag = (root, index) };
            var grid = Grid(1, rows.Count);
            Rows(grid, rows.Select(r => this.Dp(r.Height)).ToArray());
            for (int i = 0; i < rows.Count; i++)
            {
                if (titleToggle && i > 0) rows[i].View.Margin = new Padding(this.Dp(14), 0, 0, 0);
                grid.Controls.Add(rows[i].View, 0, i);
            }
            area.Controls.Add(grid);
            filters.Controls.Add(area);
        }
        FitFonts(filters, initial: true);
        FitCards();
        filters.ResumeLayout(true);
        filters.AutoScrollPosition = new Point(0, offset);
        if (previous.Value != null && editors.TryGetValue(previous.Key, out var replacement))
            FocusField(replacement);
    }

    private void FocusGroup(string root, int index)
    {
        var editor = editors.FirstOrDefault(item => item.Key.Group == index &&
            book.GroupOf(item.Key.Field) == root && item.Value.CanSelect).Value;
        if (editor != null) FocusField(editor);
    }

    private void FocusField(Control editor)
    {
        if (!editor.CanSelect) return;
        filters.ScrollControlIntoView(editor);
        editor.Focus();
    }

    private void SaveSet()
    {
        if (persist == null || !current.Ready) return;
        using var prompt = new PresetNameDialog(savedName);
        if (prompt.ShowDialog(this) != DialogResult.OK) return;
        string name = prompt.PresetName;
        if (name.Equals("Новый набор", StringComparison.CurrentCultureIgnoreCase))
        { ContentDialog.Inform(this, "Набор условий", "Выберите другое название. Это название используется программой."); return; }
        var old = saved.Find(p => p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
        if (old != null && !ContentDialog.Ask(this, "Заменить набор?", old.Name, "Заменить")) return;
        var next = Result;
        next.Name = name;
        try
        {
            persist(next, true);
            if (old != null) saved.Remove(old);
            saved.Add(next);
            ReloadSets();
            LoadSet(next);
            SetLiveText(saveStatus, "Набор сохранён и выбран в главном окне.");
        }
        catch (Exception ex) { ContentDialog.Inform(this, "Сохранение набора", ex.Message); }
    }

    private void ForgetSet()
    {
        if (persist == null || !(sets.SelectedItem is BuilderPreset p) || !saved.Contains(p) ||
            !ContentDialog.Ask(this, "Удалить набор?", p.Name, "Удалить набор")) return;
        try
        {
            persist(p, false);
            saved.Remove(p);
            savedName = "";
            ReloadSets();
            Changed();
            SetLiveText(saveStatus, "Набор удалён. Чтобы вернуть его, нажмите «Запомнить как…».");
        }
        catch (Exception ex) { ContentDialog.Inform(this, "Удаление набора", ex.Message); }
    }
}

internal sealed class PresetNameDialog : Form
{
    private readonly TextBox name = new TextBox { MaxLength = 100 };
    internal string PresetName => name.Text.Trim();

    internal PresetNameDialog(string initial)
    {
        Configure(this, "Запомнить как…", new Size(450, 152), new Size(360, 180));
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = MaximizeBox = MinimizeBox = false;
        var grid = Grid(1, 3);
        grid.Padding = new Padding(16, 6, 16, 6);
        Rows(grid, 40, 34, 0);
        Controls.Add(grid);
        grid.Controls.Add(Caption("Название набора", Strong), 0, 0);
        name.Text = initial;
        grid.Controls.Add(new InputField(name, "Название набора"), 0, 1);
        grid.Controls.Add(AdminWindows.Actions(out var ok, out var cancel, "Сохранить"), 0, 2);
        AcceptButton = ok;
        CancelButton = cancel;
        ActiveControl = name;
        ok.Enabled = PresetName.Length > 0;
        name.TextChanged += (_, _) => ok.Enabled = PresetName.Length > 0;
        ok.Click += (_, _) => DialogResult = DialogResult.OK;
    }
}
