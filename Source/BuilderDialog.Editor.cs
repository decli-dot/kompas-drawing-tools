using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class BuilderDialog
{
    private int outputStart;

    private void BeginEdit(string key, int group, bool adding, string origin)
    {
        returnTo = origin;
        returnScroll = page.ScrollOffset;
        draft = new BuilderDraft(book, catalog, input, key, group, adding, screen == Page.Filters);
        EditView();
    }

    private void EditView(string focus = "", bool preserve = false) =>
        Render(focus, preserve ? page.ScrollOffset : 0);

    private void Editor(BuilderDraft d)
    {
        if (d.Count > 1)
        {
            var groups = new List<Control>();
            for (int i = 0; i < d.Count; i++)
            {
                int index = i;
                string key = d.Area == "weld" ? "object" : d.Area == "thread" ? "system" : d.Root;
                string label = catalog.ShortLabel(key, d.Result.Active.Get(key, i));
                string title = Join("Группа " + (i + 1), label.Length == 0 ? "Новая" : label);
                if (i != d.Group && d.Result.Issues.Any(t => t.Index == i && d.Local(t.Field)))
                    title = "Завершить группу " + (i + 1);
                var button = Tile("group:" + i, title, Symbol.None, () =>
                {
                    d.SelectGroup(index);
                    EditView("group:" + index);
                }, quiet:true, current:i == d.Group);
                button.AccessibleRole = AccessibleRole.RadioButton;
                groups.Add(button);
            }
            page.GridRow(groups, Math.Min(d.Count, 3), 200);
        }
        if (d.Notice != "") page.Add(Caption(d.Notice, Small, Muted));
        switch (d.Area)
        {
            case "product":
                Choices(d, "product", "Вид изделия");
                Choices(d, "part", "Тип детали");
                break;
            case "ref": Choices(d, "ref"); break;
            case "edges": break;
            case "bch":
            case "tols": Dimensions(d); break;
            case "weld": Welding(d); break;
            case "thread": Thread(d); break;
            case "fasteners": Fasteners(d); break;
            default: CustomFields(d); break;
        }
        outputStart = page.RowCount;
        EditorOutput(d);
    }

    private string Pending(BuilderDraft d)
    {
        var issue = d.Result.Issues.FirstOrDefault(x => d.Local(x.Field));
        if (issue.Field != null && issue.Index != d.Group) return "Завершите группу " + (issue.Index + 1) + ".";
        if (d.Area == "fasteners" && d.Value("fastener-clean") == "yes" && NoKind(d)) return "Выберите вид крепежа.";
        if (d.Open is "mode" or "bch-mode" && d.Value(d.Open) == "") return "Выберите способ задания допусков.";
        if (d.Open is "quality" or "inspection" && d.Value(d.Open) == "") return "Выберите вариант.";
        if (d.Area == "tols" && (issue.Field == "tols" || issue.Field == null)) return "Выберите, для чего задать допуски.";
        if (issue.Field != null) return issue.Message;
        return "Выберите условие для добавления.";
    }

    private void EditorOutput(BuilderDraft d)
    {
        if (!d.Ready)
        {
            if (compact && more.Visible && d.Result.Issues.All(i => i.Missing || !d.Local(i.Field)))
                page.Add(Caption(Pending(d), Small, Muted), gap:12);
            foreach (var issue in d.Result.Issues.Where(t => d.Local(t.Field) && t.Index == d.Group && !t.Missing))
            {
                if (d.Area == "fasteners" && issue.Field == "fastener-clean" && NoKind(d)) continue;
                page.Add(Caption(issue.Message, Body, Error), gap:12);
            }
            if (d.Area == "bch" && !string.IsNullOrWhiteSpace(d.RoughInput) &&
                d.Value("bch-ra") == "" && d.Value("bch-rz") == "")
                page.Add(Caption("Выберите значение из ряда ГОСТ 2789-73.", Body, Error));
            return;
        }
        if (d.Result.Template == null) return;
        var relevant = d.Result.Blocks.Where(b => b.Sources.Any(s => d.Related(s.Field, s.Index))).ToList();
        if (relevant.Count == 0) return;
        var lines = d.Result.Template.GetParagraphs().ToArray();
        var indexes = relevant.SelectMany(b => Enumerable.Range(b.Start, b.Count)).ToArray();
        bool longText = indexes.Length > 3 || indexes.Sum(i => lines[i].Text.Length) > 380;
        page.Divider(16);
        int n = indexes.Count(i => lines[i].Number != null);
        if (longText && !d.Expanded && !d.Whole)
        {
            page.Add(Button("peek", "Показать текст · " + n, Symbol.Preview, () =>
            {
                d.Expanded = true;
                EditView("whole", true);
            }), gap:6);
            return;
        }
        string headingText = d.Whole ? "Технические требования · " + lines.Count(x => x.Number != null) : "Предпросмотр · " + n;
        var whole = Button("whole", d.Whole ? "К разделу" : "Весь текст", d.Whole ? Symbol.Back : Symbol.Requirements,
            () => { d.Whole = !d.Whole; EditView("whole", true); });
        page.Line(Caption(headingText, Strong), 6, whole);
        if (d.Whole) page.Add(PreviewText(lines, d.Result, 0, lines.Length, false));
        else foreach (var block in relevant) page.Add(PreviewText(lines, d.Result, block.Start, block.Count, false));
        if (longText && !d.Whole) page.Add(Button("peek", "Свернуть текст", Symbol.Preview, () =>
        {
            d.Expanded = false;
            EditView("peek", true);
        }));
    }

    private void RefreshOutput(BuilderDraft d)
    {
        int scroll = page.ScrollOffset;
        page.Begin(outputStart);
        try { EditorOutput(d); UpdateState(); }
        finally { page.End(scroll, compact ? 10 : 15); }
    }

    private void Choices(BuilderDraft d, string key, string title = "", int columns = 0)
    {
        if (!d.IsVisible(key)) return;
        var values = d.Options(key);
        if (title != "")
        {
            bool first = page.RowCount == 0 && d.Area != "" && key is "object" or "system";
            var label = Caption(title, first ? Section : Strong);
            if (first) { label.TextAlign = ContentAlignment.MiddleCenter; page.CenterPrompt = true; }
            page.Add(label, gap:14);
        }
        if (values.Count == 0)
        {
            page.Add(Caption("Сначала выберите связанные условия в списке фильтров.", Body, Muted));
            return;
        }
        if (columns == 0) columns = values.Count > 5 ? 3 : values.Count;
        int minimum = key is "object" or "steel" or "system" ? 178 :
            key is "class" or "bch-class" or "weld-size" or "weld-form" or "category" or "quality" ? 92 : 135;
        page.GridRow(values.Select(v => ChoiceButton(d, key, v)), columns, minimum, gap:page.CenterPrompt ? 18 : 6);
    }

    private CommandButton ChoiceButton(BuilderDraft d, string key, FilterValue option)
    {
        var (text, note, icon) = OptionCaption(key, option);
        if (d.Area == "") { text = option.Name; note = ""; icon = Symbol.None; }
        string id = "put:" + key + ":" + option.Id;
        var button = Tile(id, text, icon, () =>
        {
            d.Choose(key, option.Id);
            string focus = d.Area == "" ? id : key switch
            {
                "bch-parameter" => option.Id == "Ra" ? "bch-ra" : "bch-rz",
                "object" when d.Value("method") == "" => "put:method:" + d.Options("method").FirstOrDefault()?.Id,
                "method" when d.Value("steel") == "" => "put:steel:" + d.Options("steel").FirstOrDefault()?.Id,
                "inspection" when option.Id == "by-category" && d.Value("category") == "" => "put:category:I",
                "category" => "open:inspection",
                "object" or "method" or "steel" or "quality" or "inspection" or "system" => "open:" + key,
                "class" or "fits" or "bch-class" or "bch-fits" or "weld-size" or "geometry" or "fit-form"
                    or "bch-geometry" or "bch-fit-form" or "weld-form" when d.Open == "" =>
                    "open:" + BuilderDraft.DimensionKey(key),
                "mode" or "bch-mode" when option.Id == "manual" => key == "mode" ? "mm" : "bch-mm",
                _ => id
            };
            EditView(focus, true);
        }, note, center:true, current:d.Value(key) == option.Id, accessible:Join(catalog[key].Name, option.Name,
            d.Count > 1 ? "Группа " + (d.Group + 1) : ""));
        button.AccessibleRole = AccessibleRole.RadioButton;
        button.Tag = key;
        button.PreviewKeyDown += (_, e) =>
        {
            if (e.KeyCode is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End) e.IsInputKey = true;
        };
        button.KeyDown += (_, e) =>
        {
            if (e.KeyCode is not (Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End)) return;
            var siblings = button.Parent!.Controls.OfType<CommandButton>().Where(b => Equals(b.Tag,key)).ToList();
            int next = e.KeyCode switch
            {
                Keys.Home => 0, Keys.End => siblings.Count - 1,
                _ => (siblings.IndexOf(button) + (e.KeyCode is Keys.Left or Keys.Up ? -1 : 1) + siblings.Count) % siblings.Count
            };
            siblings[next].Focus();
            e.Handled = true;
        };
        return button;
    }

    private (string Title, string Note, Symbol Icon) OptionCaption(string key, FilterValue option)
    {
        string id = option.Id, name = option.Name;
        if (!catalog.OriginalLabel(key, option)) return (name, "", Symbol.None);
        switch (key)
        {
            case "object":
                return (catalog.ShortLabel(key, id), option.Output ?? "", SectionIcon(id));
            case "product": return (name, "", id == "assembly" ? Symbol.Assembly : Symbol.Details);
            case "part": return (name, "", id == "tube" ? Symbol.Pipe : id == "sheet" ? Symbol.Sheets : Symbol.Round);
            case "ref": return id switch
            {
                "one" => ("Один размер", "* Размер для справок.", Symbol.None),
                "some" => ("Несколько", "* Размеры для справок.", Symbol.None),
                _ => ("Все размеры", "Размеры для справок.", Symbol.None)
            };
            case "mode":
            case "bch-mode":
                return (id == "manual" ? "Числовые" : id == "fits" ? "Вал и отверстие" : "По ГОСТ 30893", "", Symbol.None);
        }
        if (option.Output != null && name.StartsWith(option.Output + " (", StringComparison.Ordinal))
            return (option.Output, name.Substring(option.Output.Length).Trim(' ', '(', ')'), Symbol.None);
        return (name, "", Symbol.None);
    }

    private CommandButton Remove(BuilderDraft d, string key, string title)
    {
        var remove = Button("drop:" + key, "", Symbol.Exclude, () =>
        {
            d.Drop(key);
            EditView("start:" + key, true);
        }, accessible:"Исключить · " + title);
        hints.SetToolTip(remove, remove.AccessibleName);
        return remove;
    }

    private void SummaryRow(BuilderDraft d, string key, string name, string value, bool removable = true, bool edit = true)
    {
        if (page.RowCount != 0) page.Divider(2);
        if (!edit)
        {
            var label = Caption(Join(name, value), Body);
            label.Padding = new Padding(this.Dp(11), 0, 0, 0);
            page.Line(label, 2, Remove(d, key, name));
            return;
        }
        var row = Tile("open:" + key, name, Symbol.Pen, () =>
        {
            d.Focus(key);
            EditView("put:" + key + ":" + (key == "kinds" ? "" : d.Value(key)), true);
        }, value, quiet:true);
        row.PropertyRow = true;
        if (removable) page.Line(row, 2, Remove(d, key, name));
        else page.Add(row, gap:2);
    }

    private void SectionHeading(BuilderDraft d, string key, string title)
    {
        page.Line(Caption(title, Strong), 10, Remove(d, key, title));
    }

    private void Extras(BuilderDraft d, params (string Key, string Title, string Note)[] items)
    {
        if (items.Length == 0) return;
        bool targets = items.Any(p => p.Note != "");
        if (targets && page.RowCount == 1) page.CenterPrompt = true;
        var buttons = items.Select(p => Tile("start:" + p.Key, p.Title,
            targets ? SectionIcon(p.Key) : Symbol.Add, () =>
            {
                d.Start(p.Key);
                string next = p.Key switch
                {
                    "fastener-clean" => "mark:fastener-stainless:yes",
                    "metric-torque" => "mark:metric-sizes:m6",
                    "torque" => "mark:thread-sizes:g1-8",
                    "bch-cut" => "put:bch-parameter:Ra",
                    "fastener-lock" or "other-standards" => "drop:" + p.Key,
                    _ => ""
                };
                EditView(next, true);
            }, p.Note));
        page.GridRow(buttons, targets ? 1 : items.Length, 155, gap:12);
    }

    private InputField Numeric(BuilderDraft d, string key, string text)
    {
        var box = new TextBox { Name = key, Text = text, MaxLength = 90 };
        box.TextChanged += (_, _) =>
        {
            if (rendering || draft != d) return;
            d.Type(key, box.Text);
            if (d.Area == "bch" && key is "bch-ra" or "bch-rz")
                foreach (var candidate in page.Controls.OfType<CommandButton>().Where(c => Equals(c.Tag, key)))
                    candidate.CurrentTab = candidate.Name == "put:" + key + ":" + d.Value(key);
            RefreshOutput(d);
        };
        return new InputField(box, catalog[key].Name);
    }

    private OptionCheck Mark(BuilderDraft d, string key, string option, string caption)
    {
        var f = catalog[key];
        var check = new OptionCheck(caption, rowChoice:true)
        {
            Name = "mark:" + key + ":" + option,
            AccessibleName = Join(f.Toggle ? f.Name : caption, d.Count > 1 ? "Группа " + (d.Group + 1) : ""),
            Checked = f.Includes(d.Value(key), option)
        };
        check.CheckedChanged += (_, _) =>
        {
            if (rendering || draft != d) return;
            d.Mark(key, option, check.Checked);
            if (d.Area == "") EditView(check.Name, true);
            else RefreshOutput(d);
        };
        return check;
    }

    private void Multi(BuilderDraft d, string key)
    {
        var choices = d.Options(key);
        page.Add(Caption(catalog[key].Name, Small, Muted));
        int minimum = Math.Max(90, choices.Select(v => (int)Math.Ceiling(
            TextRenderer.MeasureText(v.Name, this.UiFont(Body)).Width * 96d / this.Dp(96)) + 38).DefaultIfEmpty(0).Max());
        page.GridRow(choices.Select(v => Mark(d, key, v.Id, v.Name)), choices.Count == 9 ? 3 : 4, minimum, gap:2);
    }

    private void CustomFields(BuilderDraft d)
    {
        var fields = d.Repeated
            ? d.Result.Fields.Where(p => p.Index == d.Group && book.GroupOf(p.Field.Id) == d.Root && p.Field.Id != d.Root)
                .Select(p => p.Field)
            : new[] { catalog[d.Target] }.AsEnumerable();
        if (d.Repeated && !fields.Any()) page.Add(Caption(catalog[d.Root].Name, Strong));
        foreach (var field in fields)
        {
            if (!d.IsVisible(field.Id)) continue;
            if (field.Numeric)
            {
                page.Add(Caption(field.Name, Small, Muted));
                page.Add(Numeric(d, field.Id, d.Raw(field.Id)), 34);
            }
            else if (field.Multiple) Multi(d, field.Id);
            else
            {
                Choices(d, field.Id, field.Name);
                if (!field.Required && !field.Toggle && d.Value(field.Id) != "")
                    page.Add(Button("unset:" + field.Id, "Не задавать", Symbol.Exclude, () =>
                    {
                        d.Choose(field.Id, "");
                        EditView();
                    }));
            }
        }
    }
}
