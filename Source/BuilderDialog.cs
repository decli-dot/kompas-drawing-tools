using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class BuilderDialog : Form
{
    private enum Page { Main, Filters, Examples }
    private readonly RuleBook book;
    private readonly BuilderCatalog catalog;
    private readonly List<BuilderPreset> saved, examples;
    private readonly Action<BuilderPreset, bool>? persist;
    private readonly bool testing;
    private readonly BuilderPreset fresh = new() { Name = "Новый набор" };
    private readonly BuilderPreset local = new() { Name = "Свой набор" };
    private readonly TableLayoutPanel body = DialogLayout.Body(52, 46, 0, 0);
    private readonly TableLayoutPanel panes = Grid(2, 1);
    private readonly Panel header = new(), types = new(), picker = new();
    private readonly BuilderStack rail = new() { Name = "sets", BackColor = Surface };
    private readonly BuilderStack page = new() { Name = "requirements", BackColor = Surface };
    private readonly Label heading = Caption("", Section), status = Caption("", Small, Muted);
    private readonly CommandButton accept = new("Выбрать ТТ", style: CommandStyle.Accent);
    private readonly CommandButton cancel = new("Закрыть");
    private readonly CommandButton more = new("", style: CommandStyle.Quiet);
    private readonly CommandButton back = new("", style: CommandStyle.Quiet)
        { Name = "back", Icon = Symbol.Back, AccessibleName = "Назад" };
    private readonly CommandButton tools = new("", style: CommandStyle.Quiet) { IconColor = Blue };
    private readonly CommandButton forget = CommandButton.DeletePreset();
    private readonly CommandButton remember = CommandButton.Remember("Запомнить как…");
    private readonly CommandButton samples = new("Примеры", style: CommandStyle.Quiet)
        { Icon = Symbol.List, IconColor = Blue, Name = "examples" };
    private readonly ComboBox sets = Choice(), product = Choice(), part = Choice();
    private readonly InputField setBox, productBox, partBox;
    private readonly Label productTitle = Caption("Вид изделия", Body), partTitle = Caption("Тип детали", Body);
    private readonly ToolTip hints = new();
    private BuilderPreset input = new();
    private BuilderPreset? selected, scratch;
    private (BuilderPreset Input, BuilderPreset? Selected, BuilderPreset? Scratch, string Name, bool Review)? undo;
    private BuilderResult current = new();
    private BuilderResult? shelfResult;
    private int shelfDpi, pickerDpi, presetWidth;
    private BuilderDraft? draft;
    private Page screen;
    private bool initialized, rendering, review, scratchReview, palette, explain, full, compact;
    private string savedName = "", expandedSection = "", returnTo = "", message = "";
    private int returnScroll;
    internal BuilderPreset Result => current.Active.Copy();

    internal BuilderDialog(RuleBook book, BuilderPreset? initial = null, IEnumerable<BuilderPreset>? presets = null,
        Action<BuilderPreset, bool>? persist = null, bool testing = false)
    {
        this.book = book;
        this.persist = persist;
        this.testing = testing;
        catalog = new BuilderCatalog(book);
        saved = presets?.ToList() ?? new List<BuilderPreset>();
        examples = BuilderExamples.Available(book).ToList();
        Configure(this, testing ? "Проверка правил" : "Конструктор ТТ", new Size(948, 682), new Size(480, 495));
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        body.BackColor = Canvas;
        body.Padding = new Padding(18, 5, 18, 12);
        for (int i = 0; i < 3; i++)
        {
            var panel = new[] { header, types, picker }[i];
            panel.Margin = Padding.Empty;
            panel.Dock = DockStyle.Fill;
            panel.TabIndex = i;
            body.Controls.Add(panel, 0, i);
            panel.Layout += (_, _) => LayoutBar(panel);
        }
        header.Controls.AddRange(new Control[] { back, heading, tools });
        hints.SetToolTip(back, "Назад");
        back.Click += (_, _) => GoBack();
        tools.Click += (_, _) =>
        {
            if (draft != null) { draft.AddGroup(); EditView(); }
            else { screen = Page.Filters; expandedSection = ""; Render("section:0"); }
        };

        setBox = new InputField(sets, "Набор условий", "Мои наборы") { KeepValueEnd = true };
        productBox = new InputField(product, "Вид изделия", "Выберите вид изделия");
        partBox = new InputField(part, "Тип детали", "Выберите тип детали");
        foreach (var field in new[] { setBox, productBox, partBox }) field.Dock = DockStyle.None;
        foreach (var label in new[] { heading, productTitle, partTitle }) label.Dock = DockStyle.None;
        product.Name = "product"; part.Name = "part"; sets.Name = "presets";
        types.Controls.AddRange(new Control[] { productTitle, productBox, partTitle, partBox });
        picker.Controls.AddRange(new Control[] { setBox, samples, remember, forget });
        remember.CompactGlyph = forget.CompactGlyph = samples.CompactGlyph = "";
        remember.AccessibleName = remember.Text; forget.AccessibleName = forget.Text;
        samples.AccessibleName = samples.Text;
        remember.Name = "save"; forget.Name = "delete";
        foreach (var command in new[] { remember, forget, samples }) hints.SetToolTip(command, command.Text);
        samples.Click += (_, _) => { screen = Page.Examples; Render(); };
        remember.Click += (_, _) => SaveSet();
        forget.Click += (_, _) => ForgetSet();
        sets.SelectionChangeCommitted += (_, _) =>
        {
            if (sets.SelectedItem is BuilderPreset preset && preset != selected &&
                (preset == fresh || preset == local || saved.Contains(preset))) LoadSet(preset);
        };
        product.SelectionChangeCommitted += (_, _) => TypeChanged(product);
        part.SelectionChangeCommitted += (_, _) => TypeChanged(part);

        panes.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 240));
        panes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panes.TabIndex = 3;
        body.Controls.Add(panes, 0, 3);
        foreach (var stack in new[] { rail, page })
        {
            // ToolTip retains disposed controls until their entries are removed.
            stack.ControlRemoved += (_, e) => hints.SetToolTip(e.Control, "");
            var card = new SurfacePanel(Surface) { Dock = DockStyle.Fill, Padding = new Padding(1) };
            card.Controls.Add(stack);
            panes.Controls.Add(card, stack == rail ? 0 : 1, 0);
        }
        DialogLayout.Mount(this, body, more, accept, cancel);
        AcceptButton = accept;
        CancelButton = cancel;
        cancel.DialogResult = DialogResult.None;
        accept.Name = "apply"; cancel.Name = "cancel";
        accept.Click += (_, _) => Apply();
        cancel.Click += (_, _) => { if (IsMain) DialogResult = DialogResult.Cancel; else GoBack(); };
        more.Click += (_, _) => { if (draft != null) Exclude(); else Undo(); };
        var footer = accept.Parent!;
        status.Dock = DockStyle.None;
        footer.Controls.Add(status);
        footer.Layout += (_, _) =>
        {
            int left = more.Visible ? more.Right + this.Dp(10) : this.Dp(22);
            int right = accept.Visible ? accept.Left : cancel.Left;
            status.SetBounds(left, this.Dp(4), Math.Max(0, right - left - this.Dp(10)),
                Math.Max(1, footer.Height - this.Dp(8)));
        };
        Disposed += (_, _) => hints.Dispose();
        FormClosing += (_, e) =>
        {
            if (e.CloseReason != CloseReason.UserClosing || draft == null && screen == Page.Main) return;
            e.Cancel = true;
            DialogResult = DialogResult.None;
            GoBack();
        };
        Load += (_, _) =>
        {
            initialized = true;
            compact = IsCompact;
            if (initial == null) LoadSet(fresh);
            else
            {
                selected = saved.Find(s => s.Name == initial.Name) ?? local;
                savedName = initial.Name;
                input = initial.ForCatalog(book).Copy();
                ReviewAndShow();
            }
        };
        ClientSizeChanged += (_, _) =>
        {
            if (!initialized || rendering || compact == IsCompact || WindowState == FormWindowState.Minimized) return;
            compact = IsCompact;
            string focus = FocusedName(this);
            if (IsMain && (focus == "presets" || focus.StartsWith("saved:") || focus.StartsWith("sample:"))) focus = SelectedName();
            Render(focus, page.ScrollOffset);
        };
        DpiChanged += (_, _) => BeginInvoke(new Action(() =>
        {
            if (IsDisposed || Disposing) return;
            compact = IsCompact;
            Render(FocusedName(this), page.ScrollOffset);
        }));
    }

    private bool IsCompact => ClientSize.Width < this.Dp(710);
    private bool IsMain => draft == null && screen == Page.Main;
    private bool Personal => selected != null && saved.Contains(selected);
    private bool Example => selected != null && examples.Contains(selected);
    private bool ManySets => saved.Count > 6;

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData == Keys.Escape && IsMain && (palette || testing) &&
            !sets.DroppedDown && !product.DroppedDown && !part.DroppedDown)
        {
            GoBack();
            return true;
        }
        return base.ProcessDialogKey(keyData);
    }
    private static string FocusedName(Control parent)
    {
        foreach (Control child in parent.Controls)
            if (child.ContainsFocus) return child.Focused ? child.Name : FocusedName(child);
        return "";
    }

    private void LayoutBar(Panel bar)
    {
        int D(int v) => this.Dp(v);
        int width = bar.ClientSize.Width, h = D(34), y = (bar.Height - h) / 2, gap = D(8);
        if (width <= 0) return;
        if (bar == header)
        {
            int x = back.Visible ? h + gap : 0;
            back.SetBounds(0, y, h, h);
            int available = Math.Max(0, width - x - D(185));
            int needed = tools.GetPreferredSize(Size.Empty).Width;
            tools.CompactGlyph = "";
            int right = tools.Visible ? (needed <= available ? needed : h) : 0;
            tools.SetBounds(width - right, y, right, h);
            heading.SetBounds(x, 0, Math.Max(1, width - x - right - gap), bar.Height);
        }
        else if (bar == types)
        {
            int label = compact ? 0 : D(112);
            int field = partBox.Visible ? Math.Max(1, (width - D(20)) / 2 - label) : width - label;
            field = Math.Min(field, D(320));
            productTitle.SetBounds(0, y, label, h);
            productBox.SetBounds(label, y, field, h);
            int start = label + field + D(20);
            partTitle.SetBounds(start, y, label, h);
            partBox.SetBounds(start + label, y, field, h);
        }
        else
        {
            int end = width;
            foreach (var item in new[] { forget, remember, samples })
            {
                if (!item.Visible) continue;
                int wanted = item == forget || item == remember && (width < D(535) || Example && compact)
                    ? h : item.GetPreferredSize(Size.Empty).Width;
                item.SetBounds(end - wanted, y, wanted, h);
                end -= wanted + gap;
            }
            setBox.SetBounds(0, y, Math.Max(1, end), h);
        }
    }

    private void RefreshBars()
    {
        bool main = IsMain;
        bool typed = main && catalog.Section("product") != "";
        bool top = typed && current.Active.Get("product") != "";
        bool showSets = main && (compact || ManySets);
        bool nested = draft != null;
        back.Visible = !main;
        heading.Text = nested ? catalog.Title(draft!.Area == "" ? draft.Target : draft.Area) :
            screen == Page.Filters ? "Все фильтры · " + book.Filters.Count :
            screen == Page.Examples ? "Примеры" : Text;
        tools.Visible = main || draft?.Repeated == true && draft.Ready;
        tools.Text = main ? "Все фильтры · " + book.Filters.Count : "Добавить группу";
        tools.AccessibleName = tools.Text;
        tools.Name = main ? "catalog" : "more";
        tools.Icon = main ? Symbol.Filter : Symbol.Add;
        hints.SetToolTip(tools, tools.Text);
        types.Visible = top;
        picker.Visible = showSets;
        if (typed)
        {
            productTitle.Visible = !compact;
            partBox.Visible = current.Active.Get("product") == "part" && current.Active.Get("part") != "";
            partTitle.Visible = !compact && partBox.Visible;
            SetOptions(product); SetOptions(part);
        }
        if (main)
        {
            bool updateItems = pickerDpi != this.Dp(96) || sets.Items.Count != saved.Count +
                (selected == local || scratch != null ? 2 : 1);
            sets.BeginUpdate();
            try
            {
                if (updateItems)
                {
                    sets.Items.Clear();
                    sets.Items.Add(fresh);
                    local.Name = saved.Any(p => p.Name.Equals("Свой набор", StringComparison.CurrentCultureIgnoreCase))
                        ? "Свой набор · черновик" : "Свой набор";
                    if (selected == local || scratch != null) sets.Items.Add(local);
                    sets.Items.AddRange(saved.ToArray());
                    pickerDpi = this.Dp(96);
                    presetWidth = sets.Items.Cast<BuilderPreset>().Max(p =>
                        TextRenderer.MeasureText(p.Name, sets.Font).Width) + this.Dp(48);
                }
                sets.SelectedItem = Example ? null : selected;
                sets.DropDownWidth = Math.Min(Screen.FromControl(this).WorkingArea.Width, Math.Max(sets.Width, presetWidth));
            }
            finally { sets.EndUpdate(); }
            remember.Visible = persist != null;
            forget.Visible = persist != null && Personal;
            samples.Visible = examples.Count != 0 && compact;
            samples.Text = Example ? "Пример · " + selected!.Name : "Примеры";
            samples.AccessibleName = Example ? samples.Text + ". Открыть примеры" : samples.Text;
            samples.CurrentTab = Example;
            hints.SetToolTip(samples, samples.AccessibleName);
            remember.Enabled = current.Ready;
            forget.Enabled = Personal;
        }
        body.RowStyles[0].Height = this.Dp(52);
        body.RowStyles[1].Height = top ? this.Dp(45) : 0;
        body.RowStyles[2].SizeType = SizeType.Absolute;
        body.RowStyles[2].Height = showSets ? this.Dp(46) : 0;
        bool side = main && !compact && (!ManySets || examples.Count > 0);
        panes.ColumnStyles[0].Width = side ? this.Dp(254) : 0;
        rail.Parent!.Visible = side;
        rail.Parent.Margin = new Padding(0, 0, this.Dp(14), 0);
        foreach (var bar in new[] { header, types, picker }) bar.PerformLayout();
        cancel.Visible = !(main && testing);
        cancel.Text = main ? "Закрыть" : nested ? "Отмена" : "Назад";
        accept.Visible = nested || main;
        accept.Text = nested ? draft!.Adding ? "Добавить" : "Готово" : testing ? "Закрыть" : "Выбрать ТТ";
        more.Visible = nested ? CanExclude(draft!) : main && undo.HasValue;
        more.Icon = nested ? Symbol.Exclude : Symbol.Back;
        more.Name = nested ? "exclude" : "undo";
        more.AccessibleName = !nested ? "Отменить" : draft!.Count > 1 ? "Исключить группу" :
            draft.Area == "tols" ? "Исключить все допуски" : "Исключить";
        hints.SetToolTip(more, more.AccessibleName);
        accept.Parent!.PerformLayout();
    }

    private void SetOptions(ComboBox box)
    {
        string key = box.Name;
        var f = catalog[key];
        box.BeginUpdate();
        try
        {
            box.Items.Clear();
            box.Items.Add(new FilterValue { Id = "", Name = key == "part" ? "Выберите тип детали" : "Выберите вид изделия" });
            box.Items.AddRange(f.Values.Where(v => !current.HiddenChoices.Contains((v, 0))).ToArray());
            box.SelectedItem = box.Items.Cast<FilterValue>().FirstOrDefault(v => v.Id == current.Active.Get(key)) ?? box.Items[0];
            box.DropDownWidth = Math.Min(Screen.FromControl(this).WorkingArea.Width,
                Math.Max(box.Width, f.Values.Max(v => TextRenderer.MeasureText(v.Name, box.Font).Width) + this.Dp(46)));
        }
        finally { box.EndUpdate(); }
    }

    private void TypeChanged(ComboBox box)
    {
        if (rendering || box.SelectedItem is not FilterValue v || current.Active.Get(box.Name) == v.Id) return;
        SetType(box.Name, v.Id);
    }

    private void SetType(string key, string value)
    {
        var copy = input.Copy();
        copy.Set(key, value);
        Changed(copy, "", value == "" ? "new:" + key + ":" + current.Active.Get(key) : key);
    }

    private void LoadSet(BuilderPreset preset)
    {
        if (selected == local)
        {
            scratch = input.Copy();
            scratch.Name = savedName;
            scratchReview = review;
        }
        selected = preset;
        savedName = Personal ? preset.Name : preset == local ? scratch?.Name ?? "" : "";
        input = preset == fresh ? new BuilderPreset() :
            preset == local ? scratch?.Copy() ?? new BuilderPreset() : preset.ForCatalog(book).Copy();
        if (!Personal) input.Name = "";
        screen = Page.Main;
        ReviewAndShow();
    }

    private void ReviewAndShow()
    {
        current = DemandGenerator.Generate(book, input);
        // A private draft may include temporarily hidden answers. A catalog
        // warning belongs to the source set, not to switching between examples.
        review = selected == local && scratch != null ? scratchReview : DemandGenerator.HasMissingValues(input, current);
        undo = null; message = ""; palette = full = false;
        Render(selected == fresh ? "new:product:assembly" : compact && Example ? "examples" : SelectedName());
    }

    private void Changed(BuilderPreset next, string note, string focus)
    {
        undo = (input, selected, scratch, savedName, review);
        input = next;
        input.Name = "";
        selected = local;
        current = DemandGenerator.Generate(book, input);
        palette = full = false;
        message = note;
        Render(focus);
    }

    private void Undo()
    {
        if (!undo.HasValue) return;
        (input, selected, scratch, savedName, review) = undo.Value;
        undo = null;
        current = DemandGenerator.Generate(book, input);
        message = "Изменение отменено.";
        palette = full = false;
        Render(SelectedName());
    }

    private void GoBack()
    {
        if (draft != null)
        {
            draft = null;
            Render(returnTo, returnScroll);
        }
        else if (!IsMain)
        {
            var target = screen == Page.Filters ? "catalog" : "examples";
            screen = Page.Main;
            Render(target);
        }
        else if (palette) { palette = false; Render("palette"); }
        else DialogResult = DialogResult.Cancel;
    }

    private void Apply()
    {
        if (draft != null)
        {
            if (!draft.Ready) return;
            var edit = draft;
            draft = null;
            if (input.Picks.Count == edit.Values.Picks.Count &&
                input.Picks.All(p => edit.Values.Get(p.Field, p.Index) == p.Value)) { Render(returnTo, returnScroll); return; }
            string name = edit.Area.Length > 0 ? edit.Area : edit.Target;
            Changed(edit.Values, "Условия обновлены.", screen == Page.Filters ? returnTo : "edit:" + name + ":" + edit.Group);
            return;
        }
        if (!IsMain || !testing && !current.Ready) return;
        if (!testing && review && !ContentDialog.Ask(this, "Условия изменились",
            "Часть сохранённых условий больше недоступна. Использовать показанный набор?", "Использовать")) return;
        DialogResult = DialogResult.OK;
    }

    private bool CanExclude(BuilderDraft d) => d.Count > 1 ||
        d.Area != "product" && (d.Area != "" || d.Repeated || !catalog[d.Root].Required) &&
        current.Active.Get(d.Root) is not ("" or "no");

    private void Exclude()
    {
        if (draft == null || !CanExclude(draft)) return;
        if (draft.Count > 1)
        {
            draft.RemoveGroup();
            EditView("group:" + draft.Group);
            return;
        }
        // Earlier removals in the same edit have already reindexed the groups.
        var removed = draft.Repeated ? draft.Values.Copy() : input.Copy();
        catalog.Exclude(removed, draft.Root, 0);
        draft = null;
        Changed(removed, "Пункт исключён.", screen == Page.Filters ? returnTo : "palette");
    }

    private void SaveSet()
    {
        if (persist == null || !current.Ready) return;
        using var prompt = new PresetNameDialog(savedName);
        if (prompt.ShowDialog(this) != DialogResult.OK) return;
        string name = prompt.PresetName;
        if (name.Equals(fresh.Name, StringComparison.CurrentCultureIgnoreCase))
        { ContentDialog.Warn(this, "Набор условий", "Выберите другое название. Это название используется программой."); return; }
        var old = saved.Find(p => p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
        if (old != null && !ContentDialog.Ask(this,"Заменить набор?",
            "Текущий выбор заменит сохранённые условия.","Заменить",
            new DialogSubject(old.Name,"Набор условий",Symbol.Bookmark))) return;
        var next = Result;
        next.Name = name;
        try
        {
            persist(next, true);
            if (old != null) saved.Remove(old);
            saved.Add(next);
            pickerDpi = 0;
            selected = next;
            scratch = null;
            LoadSet(next);
            SetLiveText(status, "Набор сохранён и выбран в главном окне.");
        }
        catch (Exception ex) { ContentDialog.Fail(this, "Сохранение набора", ex); }
    }

    private void ForgetSet()
    {
        if (persist == null || selected is not BuilderPreset p || !Personal ||
            !ContentDialog.Ask(this,"Удалить набор?",
                "Набор исчезнет из списка сохранённых условий.","Удалить набор",
                new DialogSubject(p.Name,"Набор условий",Symbol.Bookmark))) return;
        try
        {
            persist(p, false);
            saved.Remove(p);
            pickerDpi = 0;
            savedName = "";
            selected = local;
            input.Name = "";
            current = DemandGenerator.Generate(book, input);
            undo = null;
            message = "Набор удалён. Условия остались в черновике.";
            Render(compact || ManySets ? "save" : "railSave");
        }
        catch (Exception ex) { ContentDialog.Fail(this, "Удаление набора", ex); }
    }
}

internal sealed class PresetNameDialog : Form
{
    private readonly TextBox name=new();
    internal string PresetName => name.Text.Trim();

    internal PresetNameDialog(string initial,string title="Запомнить как…",string label="Название набора",
        string command="Сохранить",int limit=100)
    {
        Configure(this,title,new Size(460,185),new Size(380,224));
        StartPosition=FormStartPosition.CenterParent;
        ShowInTaskbar=MaximizeBox=MinimizeBox=false;
        var grid=DialogLayout.Body(48,34,0);
        grid.Controls.Add(DialogLayout.Heading(label,Symbol.Bookmark,Blue),0,0);
        name.MaxLength=limit;
        name.Text=initial;
        grid.Controls.Add(new InputField(name,label),0,1);
        var ok=new CommandButton(command,style:CommandStyle.Accent) { DialogResult=DialogResult.OK };
        DialogLayout.Editor(this,grid,ok);
        ok.Enabled=PresetName.Length>0;
        name.TextChanged+=(_,_)=>ok.Enabled=PresetName.Length>0;
        Shown+=(_,_)=>{ name.Focus();name.SelectAll(); };
    }
}
