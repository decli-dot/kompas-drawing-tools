using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class BuilderDialog
{
    private static CommandButton Button(string name, string title, Symbol icon, Action run, bool quiet = true,
        string? accessible = null)
    {
        var button = new CommandButton(title, style: quiet ? CommandStyle.Quiet : CommandStyle.Standard)
        {
            Name = name, AccessibleName = accessible ?? title, Icon = icon, IconColor = Blue,
            UseMnemonic = false
        };
        button.Click += (_, _) => run();
        return button;
    }

    private static CommandButton Tile(string name, string title, Symbol icon, Action run, string note = "",
        bool center = false, bool quiet = false, bool current = false, string? accessible = null)
    {
        var button = Button(name, title, icon, run, quiet, accessible ?? Join(title, note));
        button.Font = Strong;
        button.Detail = note;
        button.CurrentTab = current;
        button.TextAlign = center ? ContentAlignment.MiddleCenter : ContentAlignment.MiddleLeft;
        button.IconAbove = center && icon != Symbol.None;
        return button;
    }

    private static string Join(params string[] parts) => string.Join(" · ", parts.Where(s => !string.IsNullOrWhiteSpace(s)));
    private static Symbol SectionIcon(string id) => id switch
    {
        "ref" or "mode" or "tols" or "bch-mode" => Symbol.Ruler,
        "bch" or "edges" => Symbol.Details, "bch-cut" => Symbol.Roughness,
        "thread" or "pipe" => Symbol.Pipe, "product" => Symbol.Assembly, "structure" => Symbol.Structure,
        "weld" or "weld-tol" => Symbol.Weld, "vessel" => Symbol.Vessel,
        "fasteners" or "fastener-clean" or "fastener-lock" or "metric-torque" or "torque" => Symbol.Bolt,
        _ => Symbol.Requirements
    };

    private void Render(string focus = "", int scroll = 0)
    {
        if (!initialized || rendering || IsDisposed) return;
        rendering = true;
        body.SuspendLayout();
        bool shelfChanged = IsMain && !compact && (shelfResult != current || shelfDpi != this.Dp(96));
        int offset = rail.ScrollOffset;
        if (shelfChanged) rail.Begin();
        page.Begin();
        try
        {
            RefreshBars();
            if (draft != null) Editor(draft);
            else if (screen == Page.Filters) FilterIndex();
            else if (screen == Page.Examples) Examples(page);
            else
            {
                if (shelfChanged)
                {
                    Shelf();
                    shelfResult = current;
                    shelfDpi = this.Dp(96);
                }
                MainPage();
            }
            UpdateState();
        }
        finally
        {
            if (shelfChanged) rail.End(offset, 10);
            page.End(scroll, compact ? 10 : 15);
            body.ResumeLayout(true);
            rendering = false;
        }
        FocusCommand(focus);
    }

    private void FocusCommand(string name)
    {
        var target = string.IsNullOrEmpty(name) ? null : Controls.Find(name, true).FirstOrDefault(c => c.CanSelect);
        if (target == null && screen == Page.Examples)
        {
            var choices = page.Controls.OfType<CommandButton>().Where(c => c.CanSelect);
            target = choices.FirstOrDefault(c => c.CurrentTab) ?? choices.FirstOrDefault();
        }
        if (draft != null && target == null)
        {
            var controls = page.Controls.Cast<Control>().Where(c => c.CanSelect).ToArray();
            target = controls.FirstOrDefault(c => c.Name.StartsWith("put:") || c is OptionCheck)
                ?? controls.FirstOrDefault(c => c.Name.StartsWith("start:") || c.Name.StartsWith("open:"));
        }
        if (IsMain && target == null)
        {
            target = page.Controls.OfType<Button>().FirstOrDefault(b => b.CanSelect && b.Name.StartsWith("new:"));
            target ??= compact && Example ? samples : compact || ManySets && !Example ? sets :
                rail.Controls.OfType<Button>().FirstOrDefault(b => b.Name == SelectedName());
        }
        if (target == null || !target.CanSelect) return;
        target.Focus();
        if (target.Parent is BuilderStack stack) stack.ScrollControlIntoView(target);
    }

    private void UpdateState()
    {
        bool ready = draft?.Ready ?? (IsMain && (testing || current.Ready));
        accept.Enabled = ready;
        string text;
        if (draft != null)
        {
            text = ready ? "" : Pending(draft);
            tools.Visible = draft.Repeated && ready;
        }
        else if (screen == Page.Filters) text = "Правил в каталоге · " + book.Rules.Count;
        else if (screen == Page.Examples) text = persist == null ? "Выберите пример для редактирования." :
            "Пример можно изменить и сохранить под своим именем.";
        else if (!current.Ready && current.Issues.FirstOrDefault().Field == "product" && catalog.Section("product") != "")
            text = examples.Count == 0 ? "Выберите вид изделия." : "Выберите вид изделия или откройте пример.";
        else if (!current.Ready) text = current.Errors.FirstOrDefault() ?? "Проверьте условия.";
        else if (Example && persist != null)
            text = "Пример можно изменить и сохранить под своим именем.";
        else text = message.Length > 0 ? message : testing ? "Проверка без записи в чертёж." : "Запись в КОМПАС — из главного окна.";
        status.Visible = text != "" && (!compact || !more.Visible);
        SetLiveText(status, text);
        hints.SetToolTip(status, text);
        hints.SetToolTip(accept, ready ? "" : text);
    }

    private string SelectedName() => Example ? compact ? "examples" : "sample:" + examples.IndexOf(selected!) :
        compact || ManySets ? "presets" : selected == fresh ? "new" : selected == local ? "draft" :
        "saved:" + saved.IndexOf(selected!);

    private void Shelf()
    {
        if (ManySets) { Examples(rail); return; }
        rail.Add(Caption("Мои наборы", Strong));
        void SetRow(BuilderPreset item, string name, Symbol icon)
        {
            var row = Tile(name, item.Name, icon, () => { if (selected != item) LoadSet(item); },
                quiet:true, current:selected == item);
            row.Font = Body;
            row.AccessibleRole = AccessibleRole.RadioButton;
            if (ChoicePopup.TextWidth(item.Name, this.UiFont(Body)) > this.Dp(146))
                hints.SetToolTip(row, item.Name);
            rail.Add(row, gap:3);
        }
        SetRow(fresh, "new", Symbol.Requirements);
        if (selected == local || scratch != null) SetRow(local, "draft", Symbol.Pen);
        for (int i = 0; i < saved.Count; i++) SetRow(saved[i], "saved:" + i, Symbol.Bookmark);
        if (persist != null)
        {
            var save = CommandButton.Remember("Запомнить как…");
            save.Name = "railSave"; save.Enabled = current.Ready;
            save.TextAlign = ContentAlignment.MiddleLeft;
            save.Click += (_, _) => SaveSet();
            if (Personal)
            {
                var delete = CommandButton.DeletePreset();
                delete.Text = ""; delete.Name = "railDelete"; delete.AccessibleName = "Удалить набор";
                hints.SetToolTip(delete, "Удалить набор");
                delete.Click += (_, _) => ForgetSet();
                rail.Line(save, 10, delete);
            }
            else rail.Add(save, gap:10);
        }
        Examples(rail);
    }

    private void Examples(BuilderStack panel)
    {
        if (examples.Count == 0) return;
        if (panel == rail)
        {
            if (!ManySets) panel.Divider(12);
            panel.Add(Caption("Примеры", Strong), gap:10);
        }
        var items = examples.Select((example, i) => (example, i));
        string productKey = current.Active.Get("product");
        if (productKey != "" && examples.Any(p => p.Get("product") == productKey))
            items = items.Where(p => p.example.Get("product") == productKey);
        foreach (var (example, i) in items)
        {
            var icon = example.Get("part") switch
            {
                "tube" => Symbol.Pipe, "turn" => Symbol.Round, "sheet" => Symbol.Sheets,
                _ when example.Get("weld", 1) == "yes" => Symbol.List,
                _ when example.Get("object") == "pipe" => Symbol.Pipe,
                _ when example.Get("weld") == "yes" => Symbol.Weld,
                _ when example.Get("bch") == "yes" => Symbol.Ruler,
                _ when example.Get("fasteners") == "yes" => Symbol.Bolt,
                _ => Symbol.Requirements
            };
            var row = Tile("sample:" + i, example.Name, icon, () => LoadSet(example), quiet:panel == rail,
                current:example == selected, accessible:"Пример · " + example.Name);
            row.Font = Body;
            row.AccessibleRole = AccessibleRole.RadioButton;
            panel.Add(row, gap:3);
        }
    }

    private void FilterIndex()
    {
        int n = 0;
        foreach (var section in book.Filters.GroupBy(f => f.Section))
        {
            string id = "section:" + n++;
            bool open = expandedSection == id;
            var first = section.First();
            string title = section.Key.Length == 0 ? "Другие условия" : section.Key;
            var toggle = Tile(id, title + " · " + section.Count(), SectionIcon(catalog.Section(first.Id)), () =>
            {
                expandedSection = open ? "" : id;
                Render(id, page.ScrollOffset);
            }, current:open);
            toggle.AccessibleDescription = open ? "Свернуть раздел" : "Развернуть раздел";
            page.Add(toggle);
            if (!open) continue;
            foreach (var f in section)
            {
                string key = f.Id;
                var matches = current.Fields.Where(p => p.Field == f).ToList();
                string LabelFor(int i) => Join(matches.Count > 1 ? "Группа " + (i + 1) : "",
                    catalog.Label(key, current.Active.Get(key, i)));
                string value = matches.Count > 0 ? string.Join(" / ", matches.Select(m => LabelFor(m.Index))) :
                    "При условии " + string.Join(" и ", new[] { f.When, f.Also }.OfType<Condition>().Select(book.Explain));
                var row = Tile("filter:" + key, f.Name, Symbol.Pen,
                    () => BeginEdit(key, matches.FirstOrDefault().Index, false, "filter:" + key),
                    value.Length == 0 ? "Не задано" : value, quiet:true);
                page.Add(row, gap:1);
            }
        }
        if (n == 0) page.Add(Caption("В каталоге пока нет фильтров.", Body, Muted));
    }

    private void StartPage(string key)
    {
        page.CenterPrompt = true;
        var title = Caption(key == "product" ? "Для чего составить требования?" : "Выберите тип детали", Section);
        title.TextAlign = ContentAlignment.MiddleCenter;
        page.Add(title);
        var options = catalog[key].Values.Where(v => !current.HiddenChoices.Contains((v, 0))).ToArray();
        page.GridRow(options.Select(v =>
        {
            var (text, note, icon) = OptionCaption(key, v);
            return Tile("new:" + key + ":" + v.Id, text, icon, () => SetType(key, v.Id), note, center:true);
        }), options.Length, 165, gap:20);
    }

    private void MainPage()
    {
        if (review) page.Add(Caption("Каталог изменён. Проверьте оставшиеся условия.", Body, Warning));
        bool start = catalog.Section("product") != "" && current.Active.Get("product") == "";
        foreach (var issue in current.Issues)
        {
            if (start || issue.Missing && issue.Field == "part" && catalog.Section("part") != "") continue;
            if (issue.Field.Length == 0) page.Add(Caption(issue.Message, Body, Error));
            else
            {
                string origin = "fix:" + issue.Field + ":" + issue.Index;
                var entry = Tile(origin, issue.Message, Symbol.Warning,
                    () => BeginEdit(issue.Field, issue.Index, false, origin), quiet:true);
                entry.IconColor = Warning;
                page.Add(entry);
            }
        }
        if (start) { StartPage("product"); return; }
        if (catalog.Section("product") != "" && current.Active.Get("product") == "part" && current.Active.Get("part") == "")
        { StartPage("part"); return; }
        MainPreview();
        var additions = new List<(string Name, string Title, string Key, Action Start)>();
        void Offer(string field, string text)
        {
            if (catalog.Section(field) == "" || !current.Fields.Any(x => x.Field.Id == field)) return;
            string name = "add:" + field;
            var f = catalog[field];
            additions.Add((name, text, field, () =>
            {
                if (field == "edges") { ChangeEdge(true); return; }
                int index = f.Repeat ? current.Active.Picks.Count(p => p.Field == field && p.Value == "yes") : 0;
                BeginEdit(field, index, true, name);
            }));
        }
        var a = current.Active;
        if (a.Get("ref") == "") Offer("ref", "Справочные размеры");
        if (a.Get("mode") == "" && a.Get("weld-tol") != "yes") Offer("tols", "Допуски");
        Offer("weld", a.Get("weld") == "yes" ? "Группа сварки" : "Сварка");
        if (a.Get("edges") != "yes") Offer("edges", "Кромки");
        Offer("thread", a.Get("thread") == "yes" ? "Группа резьбы G" : "Резьба G");
        if (!HasPoint("fasteners")) Offer("fasteners", "Крепёж");
        if (!HasPoint("bch")) Offer("bch", "Детали БЧ");
        if (additions.Count == 0) return;
        page.Divider(9);
        var add = new CommandButton(palette ? "Скрыть варианты" : "Добавить пункт", style:CommandStyle.Quiet)
            { Name = "palette", TextAlign = ContentAlignment.MiddleLeft, Icon = palette ? Symbol.Down : Symbol.Add, IconColor = Blue };
        add.Click += (_, _) =>
        {
            palette = !palette;
            Render(palette ? additions[0].Name : "palette", page.ScrollOffset);
        };
        page.Add(add);
        if (palette) page.GridRow(additions.Select(o => Tile(o.Name, o.Title, SectionIcon(o.Key), o.Start)), 3, 178);
    }

    private bool HasPoint(string section) => current.Blocks.Any(b => b.Sources.Any(x => catalog.Owner(x.Field) == section));

    private void ChangeEdge(bool include)
    {
        var copy = input.Copy();
        copy.Set("edges", include ? "yes" : "no");
        Changed(copy, include ? "Пункт о кромках добавлен." : "Пункт о кромках исключён.", include ? "edit:edges:0" : "palette");
    }

    private void MainPreview()
    {
        var lines = current.Template?.GetParagraphs().ToArray() ?? Array.Empty<DemandParagraph>();
        int n = lines.Count(l => l.Number != null);
        bool longText = n > 8 || lines.Sum(p => p.Text.Length) > 895;
        bool brief = longText && !explain && !full;
        var actions = new List<Control>();
        if (longText)
            actions.Add(Button("full", brief ? "Весь текст" : "Кратко", brief ? Symbol.Requirements : Symbol.List,
                () => { full = brief; explain = false; Render("full"); }));
        var why = new CommandButton("", style:CommandStyle.Quiet)
            { Name = "explain", Icon = Symbol.Preview, IconColor = Blue };
        void Describe()
        {
            string caption = explain ? "Скрыть условия" : "Показать условия";
            why.Text = compact ? "" : caption;
            why.AccessibleName = caption;
            why.CurrentTab = explain;
            hints.SetToolTip(why, caption);
        }
        Describe();
        why.Click += (_, _) =>
        {
            explain = !explain;
            if (longText && !full) { Render("explain"); return; }
            // Only a change between full text and section summaries needs new controls.
            Describe();
            foreach (var paragraph in page.Controls.OfType<DemandPreviewBox>())
            {
                var range = ((int Start, int Count))paragraph.Tag!;
                paragraph.ShowRequirements(current.MarkedRange(lines, range.Start, range.Count, explain));
            }
            page.MeasureRows();
        };
        actions.Add(why);
        page.Line(Caption((brief ? "Состав ТТ" : compact ? "Требования" : "Технические требования") + " · " + n,
            Strong), 6, actions.ToArray());
        if (lines.Length == 0) return;
        page.Divider();
        if (brief)
        {
            var seen = new HashSet<(string, int)>();
            foreach (var block in current.Blocks)
            foreach (var source in block.Sources)
            {
                var owner = catalog.Owner(source.Field);
                if (owner == "" || owner == "ref") { AddText(block, owner, source.Index); continue; }
                if (!seen.Add((owner, source.Index))) continue;
                int index = source.Index;
                string id = "edit:" + owner + ":" + index;
                string title = catalog.Title(owner);
                if (current.Active.Picks.Count(p => p.Field == owner) > 1) title += " · " + (index + 1);
                if (owner == "edges" && catalog.Section(owner) != "")
                {
                    page.Line(Caption(title, Body), 4, EditButton(owner, index, id));
                    continue;
                }
                var button = Tile(id, title, Symbol.Pen, () => EditPoint(owner, index, id),
                    Summary(owner, index), quiet:true);
                button.PropertyRow = true;
                page.Add(button, gap:4);
            }
        }
        else
        {
            // Consecutive clauses with the same editor need only one edit command.
            for (int i = 0; i < current.Blocks.Count; i++)
            {
                var block = current.Blocks[i];
                var source = block.Sources.First();
                var owner = catalog.Owner(source.Field);
                int count = block.Count;
                while (i + 1 < current.Blocks.Count)
                {
                    var next = current.Blocks[i + 1].Sources.First();
                    if (next.Index != source.Index || catalog.Owner(next.Field) != owner) break;
                    count += current.Blocks[++i].Count;
                }
                if (block.Start != 0) page.Divider(6);
                AddText(block, owner, source.Index, count);
            }
        }

        void AddText(BuilderBlock block, string owner, int index, int? count = null)
        {
            var box = PreviewText(lines, current, block.Start, count ?? block.Count, explain);
            if (owner.Length == 0) { page.Add(box, gap:12); return; }
            string id = "edit:" + owner + ":" + index;
            var edit = EditButton(owner, index, id);
            // Preserve drag selection and Ctrl+C for generated paragraphs.
            if (owner != "edges")
            {
                box.Cursor = Cursors.Hand;
                box.MouseUp += (_, e) =>
                {
                    if (e.Button == MouseButtons.Left && box.SelectionLength == 0 && box.ClientRectangle.Contains(e.Location))
                        EditPoint(owner, index, id);
                };
            }
            page.Line(box, 6, edit);
        }
    }

    private CommandButton EditButton(string owner, int index, string id)
    {
        bool remove = owner == "edges" && catalog.Section(owner) == "edges";
        string tip = (remove ? "Исключить" : "Изменить") + " · " + catalog.Title(owner);
        if (current.Active.Picks.Count(p => p.Field == owner) > 1) tip += " · Группа " + (index + 1);
        var action = Button(id, "", remove ? Symbol.Exclude : Symbol.Pen,
            () => EditPoint(owner, index, id), accessible:tip);
        hints.SetToolTip(action, tip);
        return action;
    }

    private void EditPoint(string owner, int index, string id)
    {
        if (owner == "edges" && catalog.Section(owner) == "edges") ChangeEdge(false);
        else BeginEdit(owner, index, false, id);
    }

    private string Summary(string owner, int index)
    {
        string Value(string key) => current.Active.Get(key, index);
        string Label(string key) => catalog.Label(key, Value(key));
        string Short(string key) => catalog.ShortLabel(key, Value(key));
        string Dimensions(string prefix) => Value(prefix + "mode") switch
        {
            "gost" => Join(Label(prefix + "mode"), Short(prefix + "class") + Short(prefix + "geometry")),
            "fits" => Join(Short(prefix + "fits"), Short(prefix + "fit-form")),
            "manual" when Value(prefix + "mm") != "" && Value(prefix + "minutes") != "" =>
                "±" + Value(prefix + "mm") + " мм · ±" + Value(prefix + "minutes") + "′",
            _ => Label(prefix + "mode")
        };
        if (catalog.Section(owner) == "") return Label(owner);
        return owner switch
        {
            "weld" => Join(Short("object"), Short("method"), Value("quality") == "" ? "" : "Качество " + Label("quality"),
                Value("category") == "" ? Label("inspection") : "Категория " + Label("category")),
            "thread" => Join(Label("system"), Label("thread-sizes")),
            "tols" => Join(Dimensions(""), Value("weld-size") == "" ? "" : "ИСО 13920 · " +
                Short("weld-size") + (Value("weld-form") == "none" ? "" : Short("weld-form"))),
            "bch" => Join(Dimensions("bch-"), (Label("bch-parameter") + " " + Label("bch-ra") + Label("bch-rz")).Trim()),
            "fasteners" => Join(Value("fastener-clean") == "yes" ? "Очистка и смазка" : "",
                Value("fastener-lock") == "yes" ? "Фиксатор резьбы" : "", Label("metric-sizes")),
            _ => Label(owner)
        };
    }

    private static DemandPreviewBox PreviewText(DemandParagraph[] paragraphs, BuilderResult result, int start, int count, bool why)
    {
        var preview = new DemandPreviewBox
        {
            Multiline = true, WordWrap = true, ReadOnly = true, BorderStyle = BorderStyle.None,
            BackColor = Surface, ForeColor = Ink, Font = Body, Margin = Padding.Empty,
            AccessibleName = "Сформированные требования", Name = "text:" + start
        };
        preview.Tag = (start, count);
        preview.ShowRequirements(result.MarkedRange(paragraphs, start, count, why));
        return preview;
    }
}
