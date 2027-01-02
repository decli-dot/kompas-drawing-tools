using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void PressBuilder(BuilderDialog window, params string[] commands)
    {
        foreach (string name in commands)
        {
            var button = window.Controls.Find(name, true).OfType<Button>().FirstOrDefault(c => c.Visible);
            if (button == null || !button.Enabled)
                throw new Exception("Builder command unavailable: " + name + ". Visible: " + string.Join(" ",
                    Descendants(window).Where(c => c.Visible && c.Name != "").Select(c => c.Name)));
            button.Focus();
            button.PerformClick();
            Application.DoEvents();
        }
    }

    private static void CheckBuilderDraft()
    {
        var book = InitialRules.Create();
        var catalog = new BuilderCatalog(book);
        var examples = BuilderExamples.Available(book).ToArray();
        Check(examples.Length == 9 && examples.Select(x => x.Name).Distinct().Count() == 9 &&
            examples.All(p => DemandGenerator.Generate(book, p).Ready), "Examples must use current rules");
        foreach (var choice in examples)
        {
            var result = DemandGenerator.Generate(book, choice);
            Check(result.Blocks.SelectMany(b => Enumerable.Range(b.Start, b.Count))
                .SequenceEqual(Enumerable.Range(0, result.Origins.Count)) &&
                result.Blocks.All(b => b.Sources.Count > 0), "Unreachable preview paragraph");
        }
        foreach (var field in book.Filters)
        {
            var draft = new BuilderDraft(book, catalog, new BuilderPreset(), field.Id, 0, false, true);
            Check(draft.IsVisible(field.Id), "Filter prerequisites missing: " + field.Id);
        }
        var both = examples.Single(x => x.Name == "Все разделы");
        var grouped = new BuilderDraft(book, catalog, both, "weld", 0, false, false);
        Check(grouped.Count == 2 && grouped.Result.Blocks.Any(b =>
            b.Sources.Contains(("weld", 0)) && b.Sources.Contains(("weld", 1))), "Lost origin of shared clause");
        grouped.RemoveGroup();
        Check(grouped.Value("object") == "structure" && grouped.Value("method") == "ip" &&
            grouped.Values.Get("object", 1) == "" && grouped.Values.Get("system", 1) == "oil" &&
            both.Get("object") == "pipe", "Delete must reindex one family in the draft only");
        var plain = both.Copy();
        catalog.Exclude(plain, "bch", 0);
        Check(plain.Get("bch-mode") == "" && plain.Get("bch-ra") == "" && plain.Get("mode") == "gost",
            "Excluded options reappeared or removed another tolerance");
        var thread = new BuilderDraft(book, catalog, both, "thread", 1, false, false);
        thread.Drop("torque");
        thread.Start("torque");
        Check(thread.Value("thread-sizes") == "" && thread.Values.Get("thread-sizes") == both.Get("thread-sizes") &&
            !thread.Ready, "Excluded sizes reappeared or leaked into another group");
        var changed = book.Copy();
        changed.Filters.Single(f => f.Id == "object").Values.Single(v => v.Id == "pipe").Name = "Другое название";
        changed.Filters.Single(f => f.Id == "quality").Values.Add(new FilterValue { Name = "Дополнительно" });
        changed.Validate();
        var custom = new BuilderCatalog(changed);
        var other = new BuilderDraft(changed, custom, new BuilderPreset(), "weld", 0, true, true);
        Check(other.Area == "" && other.Repeated && !other.Ready && other.Options("quality").Count == 4,
            "Catalog extension must retain all choices and mandatory fields");
        var removed = book.Copy();
        removed.Filters.Single(f => f.Id == "bch-ra").Values.RemoveAll(v => v.Id == "12,5");
        Check(BuilderExamples.Available(removed).All(p => p.Get("bch-ra") != "12,5"),
            "Incompatible example available after editing the catalog");
    }

    private static void CheckBuilderDialog(Action<Form> show, Action<Form, string> capture)
    {
        var book = InitialRules.Create();
        var saved = PipeExample();
        // A personal set and a read-only example can have the same name.
        saved.Name = "Сварная сборка";
        int writes = 0;
        using var window = new BuilderDialog(book, presets:new[] { saved }, persist:(_, _) => writes++);
        show(window);
        Button Apply() => (Button)window.AcceptButton!;
        IEnumerable<Control> Visible() => Descendants(window).Where(c => c.Visible);
        Control Field(string key) => window.Controls.Find(key, true).First(c => c.Visible);
        bool Has(string key) => window.Controls.Find(key, true).Any(c => c.Visible);
        void Click(params string[] ids) => PressBuilder(window, ids);
        void Mark(string key, string value, bool selected = true)
        {
            var option = (OptionCheck)Field("mark:" + key + ":" + value);
            option.Focus();
            option.Checked = selected;
            Application.DoEvents();
        }
        void Type(string key, string text)
        {
            var field = (TextBox)Field(key);
            field.Focus();
            field.Text = text;
            Application.DoEvents();
            Check(field.Focused && !field.IsDisposed && field.Text == text, "Text entry lost focus: " + key);
        }
        string Preview()
        {
            if (Has("peek") && !Has("whole")) Click("peek");
            if (Has("full") && Field("full").Text == "Весь текст") Click("full");
            return string.Join("\n", Visible().OfType<DemandPreviewBox>().OrderBy(b => b.TabIndex).Select(b => b.Text))
                .Replace('\u00a0', ' ');
        }
        string[] Options(string key) => Visible().OfType<CommandButton>().Where(c => Equals(c.Tag, key))
            .Select(c => c.Name.Substring(("put:" + key + ":").Length)).ToArray();
        void Layout(string name)
        {
            foreach (var column in Visible().OfType<BuilderStack>())
            {
                Check(!column.HorizontalScroll.Visible, "Horizontal scrolling: " + name);
                var cells = column.Controls.Cast<Control>().Where(c => c.Visible).ToArray();
                foreach (var cell in cells)
                {
                    Check(cell.Left >= 0 && cell.Right <= column.ClientSize.Width + 1 &&
                        cell.Width > 0 && cell.Height > 0, "Clipped " + name + " / " + cell.Name + " " +
                        cell.Bounds + " inside " + column.ClientSize);
                    Check(!cells.Any(c => c != cell && c.Bounds.IntersectsWith(cell.Bounds)),
                        "Overlapping " + name + " / " + cell.Name);
                    if (cell is DemandPreviewBox box && box.TextLength > 0)
                        Check(box.GetPositionFromCharIndex(box.TextLength - 1).Y + box.Font.Height <= box.Height + 1,
                            "Clipped text: " + name + " " + cell.Name);
                }
            }
        }
        void Snapshot(string name)
        {
            Layout(name);
            capture(window, name);
        }
        void Key(Keys key)
        {
            var pressed = typeof(Form).GetMethod("ProcessDialogKey", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Check((bool)pressed.Invoke(window, new object[] { key })!, "Key was ignored: " + key);
            Application.DoEvents();
        }
        var size = window.ClientSize;
        Check(window.Result.Get("product") == "" && !Apply().Enabled && !Has("railDelete") &&
            Visible().Count(c => c.Name.StartsWith("sample:")) == 9 && Has("saved:0"), "Example auto-selected");
        Snapshot("builder-empty");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        Field("new:product:assembly").Focus();
        Key(Keys.Tab);
        var part = Field("new:product:part");
        Check(part.Focused, "Tab skipped a product");
        foreach (var eventName in new[] { "OnKeyDown", "OnKeyUp" })
            typeof(Control).GetMethod(eventName, hidden)!.Invoke(part, new object[] { new KeyEventArgs(Keys.Space) });
        Application.DoEvents();
        Check(Has("new:part:sheet") && window.Result.Get("product") == "part", "Space did not select a product");
        window.ClientSize = new Size(window.Dp(560), window.Dp(550));
        Application.DoEvents();
        Click("examples");
        Check(Field("sample:6").Focused && !Has("sample:0") && window.Result.Get("part") == "",
            "The first visible part example should have keyboard focus without being selected");
        Click("sample:7", "examples");
        Check(Field("sample:7").Focused, "Lost part selection on reopening the examples");
        Key(Keys.Escape);
        Check(Field("examples").Focused && window.Result.Get("part") == "turn", "Escape lost the current part");
        window.ClientSize = size;
        Application.DoEvents();
        Click("new", "sample:1");
        Check(window.Result.Name == "" && !Has("railDelete") && Preview().Contains("14771-76"),
            "Example mistaken for a personal preset");
        Snapshot("user");
        var arrow = Field("edit:weld:0");
        var text = (DemandPreviewBox)Field("text:1");
        void ClickOnText() => typeof(Control).GetMethod("OnMouseUp", hidden)!.Invoke(text,
            new object[] { new MouseEventArgs(MouseButtons.Left, 1, 12, 9, 0) });
        text.Select(0, 6);
        ClickOnText();
        Check(!text.IsDisposed && text.SelectionLength == 6, "Text selection opened the editor");
        text.Select(0, 0);
        ClickOnText();
        var help = (ToolTip)typeof(BuilderDialog).GetField("hints", hidden)!.GetValue(window)!;
        Check(arrow.IsDisposed && string.IsNullOrEmpty(help.GetToolTip(arrow)) && Has("open:object"),
            "Click did not edit welding or discarded button retained by tooltip");
        Click("open:object", "put:object:pipe");
        Check(!Apply().Enabled && window.Result.Get("object") == "structure", "Draft leaked before confirmation");
        Key(Keys.Escape);
        Check(window.Result.Get("object") == "structure" && Field("edit:weld:0").Focused, "Cancel lost edit origin");
        Click("saved:0");
        Check(window.Result.Name == saved.Name && Field("railDelete").Enabled && Preview().Contains("100 % Ar."),
            "Personal preset shadowed by an example");
        Click("edit:weld:0");
        Snapshot("weld-zn");
        Click("open:object");
        Check(Options("object").SequenceEqual(new[] { "pipe", "structure", "vessel" }), "Welding choices");
        Click("put:object:pipe", "start:other-standards", "open:method");
        Check(Options("method").SequenceEqual(new[] { "zp", "zn" }), "Unexpected pipe methods");
        Click("put:method:zp");
        Check(Preview().Contains("16037-80, кроме указанных особо.") && Preview().Contains("К2 (98 % Ar + 2 % CO₂)") &&
            Preview().Contains("Способ сварки – ЗП.") && Apply().Enabled, "Switch to ЗП");
        Snapshot("pipe-k2");
        Click("open:steel", "put:steel:carbon", "open:inspection", "put:inspection:by-category");
        Check(!Apply().Enabled && !Preview().Contains("ВИК"), "Missing category");
        Click("put:category:II", "open:quality");
        Check(Options("quality").SequenceEqual(new[] { "B", "C", "D" }) && Preview().Contains("10% - УЗК"), "Pipe II");
        Click("put:quality:C");
        Check(Preview().Contains("– C по ГОСТ ISO 5817-2025."), "Quality C");
        Click("drop:quality");
        Check(!Preview().Contains("5817"), "Clear quality");
        Click("start:quality", "put:quality:D");
        Check(Preview().Contains("– D по ГОСТ ISO 5817-2025."), "Quality D");
        Snapshot("weld-zp-II");
        Click("open:object", "put:object:vessel");
        Check(!Apply().Enabled && Options("method").SequenceEqual(new[] { "inp", "ip" }) &&
            Field("put:method:inp").Focused, "Change to vessel must discard the pipe method");
        Click("put:method:inp", "open:steel", "put:steel:mixed");
        Check(Preview().Contains("Способ сварки – ИНп.") && Preview().Contains("ER 309LSi или аналог.") &&
            !Preview().Contains("УЗК") && !Preview().Contains("ВИК"), "Invalid inspection carried to vessel");
        Click("start:inspection");
        Check(Preview().Contains(InspectionText) && Preview().Contains("14771-76, кроме указанных особо."), "Vessel inspection");
        Snapshot("vessel-inp");
        Click("open:object", "put:object:structure");
        Check(Apply().Enabled && Preview().Contains("ИНп"), "Compatible method must survive");
        Click("open:method", "put:method:ip", "drop:other-standards");
        Check(Preview().Contains("14771-76. Способ сварки – ИП.") && !Preview().Contains("кроме указанных особо"), "Structure");
        Snapshot("structure-ip");
        Click("drop:inspection");
        Check(!Preview().Contains("ВИК"), "VIK not cleared");
        Click("apply");
        Check(window.Result.Get("object") == "structure" && window.Result.Get("category") == "" && saved.Get("object") == "pipe",
            "Changes mutated a personal preset");
        Click("undo", "edit:weld:0", "exclude");
        Check(!Preview().Contains("100 % Ar") && Preview().Contains("LOCTITE 577"), "Removed another section");
        Click("undo", "edit:weld:0", "more");
        Check(!Apply().Enabled && !Has("more") && Options("object").Length == 3, "Incomplete group accepted");
        Click("put:object:vessel");
        Check(Field("put:method:ip").AccessibleName!.Contains("Группа 2"), "Screen reader cannot identify a group");
        Click("put:method:ip", "put:steel:carbon");
        Snapshot("second");
        Click("group:0", "exclude", "apply");
        Check(window.Result.Get("object") == "vessel" && window.Result.Get("weld", 1) == "" &&
            window.Result.Get("system") == "water", "Removing group zero changed other selections");
        Click("undo");
        Check(Preview().Contains("10 Маркировать Ч."), "Undo group edit");

        Click("new", "new:product:assembly", "palette", "add:weld");
        Snapshot("weld-start");
        Check(!Has("put:method:zp") && !Has("start:quality") && !Has("open:steel") &&
            !Visible().Any(c => c is ComboBox or CheckBox || c.ForeColor == InterfaceStyle.Error), "Premature fields or errors");
        Click("cancel", "add:bch", "start:bch-cut");
        Check(!Apply().Enabled && !Has("values"), "Missing roughness parameter accepted");
        Click("put:bch-parameter:Ra");
        Type("bch-ra", "11,7");
        Check(!Apply().Enabled && !Preview().Contains("11,7"), "Non-standard Ra value accepted");
        Type("bch-ra", "12.5");
        Check(Apply().Enabled && Preview().Contains("Ra 12,5.") && !Preview().Contains("[["), "Ra not in preview");
        Snapshot("cut-ra");
        Click("put:bch-parameter:Rz");
        Check(!Apply().Enabled && !Preview().Contains("12,5"), "Ra persisted as Rz");
        foreach (var parameter in new[] { "Ra", "Rz" })
        {
            string id = "bch-" + parameter.ToLowerInvariant();
            Click("put:bch-parameter:" + parameter, "values");
            var values = new HashSet<string>();
            for (int i = 0; i < 5; i++)
            {
                Click("band:" + i);
                values.UnionWith(Options(id));
            }
            Check(values.SetEquals(book.Filters.Single(f => f.Id == id).Values.Select(v => v.Id)),
                "Unreachable roughness values: " + parameter);
            Click("values");
        }
        Click("put:bch-rz:40");
        Check(Preview().Contains("Rz 40."), "Rz not in preview");
        Snapshot("cut-rz");
        window.Size = window.MinimumSize;
        Snapshot("cut-compact");
        window.ClientSize = size;
        Click("apply");
        Check(window.Result.Get("bch-rz") == "40" && window.Result.Get("bch-ra") == "", "Hidden Ra sent to drawing");
        Click("sample:2", "draft");
        Check(window.Result.Get("bch-rz") == "40" && !Visible().Any(c => c.Text.Contains("Каталог изменён")),
            "Temporary Ra value was mistaken for a removed catalog choice");

        Click("new", "new:product:assembly", "palette", "add:thread", "put:system:water", "start:torque");
        Check(!Apply().Enabled && !Preview().Contains("моментами затяжки"), "Missing G size");
        foreach (string value in new[] { "g2", "g1-2", "g1-8" }) Mark("thread-sizes", value);
        Click("apply");
        Check(Apply().Enabled && window.Result.Get("thread-sizes") == "g1-8,g1-2,g2" &&
            Preview().Contains("LOCTITE 577") && Preview().Contains("- G 1/2 - (45±5) Н*м") &&
            !Preview().Contains("G 1/4") && Preview().Contains("4 Маркировать Ч."), "Multi-select G sizes");
        Snapshot("threads-water");
        Click("edit:thread:0", "open:system", "put:system:oil", "open:torque");
        Mark("thread-sizes", "g1-2", false);
        Check(!Preview().Contains("LOCTITE") && Preview().Contains("ФУМ-2") &&
            !Preview().Contains("45±5") && Preview().Contains("450±40"), "Change thread system");
        foreach (var v in book.Filters.Single(f => f.Id == "thread-sizes").Values) Mark("thread-sizes", v.Id);
        Snapshot("threads-oil");
        Click("apply", "palette", "add:fasteners", "start:metric-torque");
        Mark("metric-sizes", "m6");
        Click("apply");
        Check(Preview().Contains(MetricRows[0]) && Preview().Contains("- G 1/4 - (20±1) Н*м"), "G and M controls");
        Click("edit:fasteners:0", "exclude");
        Check(!Preview().Contains(Alignment) && Preview().Contains("И-20А"), "Clear metric torque only");
        Click("edit:thread:0", "drop:torque", "apply");
        Check(!Preview().Contains("И-20А") && window.Result.Get("thread-sizes") == "", "Disable torque");

        Click("new", "new:product:assembly", "palette", "add:fasteners", "start:fastener-clean");
        Check(!Apply().Enabled && !Preview().Contains("ЛИТОЛ"), "Missing fastener type");
        Mark("fastener-stainless", "yes");
        Check(Preview().Contains("ПГС-2") && !Preview().Contains("ЛИТОЛ"), "Stainless grease");
        Mark("fastener-strong", "yes");
        Click("start:fastener-lock", "start:metric-torque");
        Check(!Apply().Enabled && !Preview().Contains(Alignment), "Missing M sizes");
        foreach (var key in new[] { "m24", "m6", "m12" }) Mark("metric-sizes", key);
        Click("apply");
        Check(Apply().Enabled && window.Result.Get("metric-sizes") == "m6,m12,m24" &&
            Preview().Contains("нержавеющих крепежных") && Preview().Contains("высокопрочных крепежных") &&
            Preview().Contains(FastenerLock) && Preview().Contains("5 " + Alignment), "Both fastener types");
        Snapshot("fasteners");
        Click("edit:fasteners:0", "open:metric-torque");
        foreach (var key in MetricKeys) Mark("metric-sizes", key);
        Snapshot("fasteners-all");
        Mark("metric-sizes", "m24", false);
        Click("open:fastener-clean");
        Mark("fastener-stainless", "yes", false);
        Check(!Preview().Contains("ПГС-2") && Preview().Contains("ЛИТОЛ-24") &&
            !Preview().Contains("высокопрочных") && !Preview().Contains("603±20"), "Switch fastener kind");
        Click("drop:fastener-lock");
        Check(!Preview().Contains("243") && Preview().Contains(Alignment), "Locker off");
        Click("apply", "edit:fasteners:0", "exclude");
        Check(!Preview().Contains("ЛИТОЛ") && !Has("edit:fasteners:0"), "Clear fastening");

        Click("palette", "add:ref", "put:ref:one", "apply", "palette", "add:tols");
        Check(!Apply().Enabled && !Visible().Any(c => c.ForeColor == InterfaceStyle.Error), "Tolerance prompt");
        Click("start:mode", "put:mode:fits", "put:fits:m", "put:fit-form:K",
            "start:bch-mode", "put:bch-mode:gost", "put:bch-class:f", "put:bch-geometry:H",
            "start:weld-tol", "put:weld-size:B", "put:weld-form:F");
        Check(Preview().Contains("H14, h14, ±t₂/2.") && Preview().Contains("-2002-fH.") &&
            Preview().Contains("BF по") && Apply().Enabled, "Dimension controls");
        Snapshot("tolerances");
        Click("open:weld-tol", "put:weld-size:C", "put:weld-form:H");
        Check(Preview().Contains("CH по ГОСТ Р ИСО") && !Preview().Contains("грубый"), "Weld class label in drawing");
        Snapshot("weld-classes");
        Click("open:mode", "put:mode:gost", "put:class:f", "put:geometry:H", "drop:bch-mode",
            "open:weld-tol", "put:weld-size:A", "put:weld-form:E");
        Check(Preview().Contains("-2002-fH.") && Preview().Contains("AE по") && !Preview().Contains("(точный)"),
            "Class captions in drawing");
        Snapshot("class-labels");
        Click("open:weld-tol", "put:weld-size:B", "put:weld-form:F", "open:mode", "put:mode:manual");
        Type("mm", "0.35");
        Type("minutes", "-4");
        Check(!Apply().Enabled, "Invalid manual input");
        Type("minutes", "30");
        Check(Preview().Contains("±0,35 мм, угловых размеров - ±30′.") && !Preview().Contains("H14"), "Manual tolerances");
        Snapshot("numbers");
        Click("apply");
        Check(window.Result.Get("mm") == "0,35" && window.Result.Get("class") == "", "Manual tolerance normalization");

        Click("new", "new:product:part", "new:part:sheet");
        Check(window.Result.Product().AutoRa == "12,5" && !Preview().Contains("Заусенцы"), "Part selection");
        Click("palette");
        Check(!Has("add:weld") && !Has("add:bch") && !Has("add:thread"), "Assembly options offered for part");
        Click("add:edges", "palette", "add:ref", "put:ref:all", "apply", "palette", "add:tols", "start:mode",
            "put:mode:fits", "put:fits:m", "put:fit-form:H", "apply");
        Check(Preview().Contains("2 Общие допуски по ГОСТ 30893.1-2002: H14, h14, ±t₂/2.") &&
            Preview().Contains("3 " + EdgeSentence) && Apply().Enabled, "Part order");
        Snapshot("part-edges");
        Click("edit:ref:0", "exclude");
        Check(Preview().StartsWith("1 Общие допуски") && Preview().Contains("2 " + EdgeSentence), "Remove reference");
        Click("edit:edges:0");
        Check(!Preview().Contains("Заусенцы") && Preview().Contains("2 Маркировать Ч."), "Clear edge option");

        Click("new", "catalog");
        var sections = book.Filters.GroupBy(f => f.Section).ToList();
        int count = 0;
        for (int i = 0; i < sections.Count; i++)
        {
            Click("section:" + i);
            foreach (var filter in sections[i])
            {
                var id = "filter:" + filter.Id;
                Click(id);
                Check(!Visible().Any(c => c is ComboBox), "Nested drop-down: " + filter.Id);
                Layout("filter:" + filter.Id);
                Key(Keys.Escape);
                Check(Field(id).Focused && window.Result.Get("product") == "", "Escape changed a draft: " + id);
                count++;
            }
        }
        Check(count == 46, "Filter index incomplete");
        Click("back", "sample:5");
        Check(Has("full") && !Has("text:1") && Has("edit:weld:1"), "Long preview lost a group");
        Snapshot("builder-brief");
        Click("edit:weld:1", "exclude", "exclude");
        Check(window.Result.Get("weld") == "no" && window.Result.Get("system", 1) == "oil",
            "Clearing the final group resurrected an earlier removal");
        Click("undo");
        Check(window.Result.Get("object", 1) == "structure" && window.Result.Get("object") == "pipe",
            "Undo should restore both original groups");
        Click("full");
        var before = Field("text:1");
        Click("explain");
        Check(before == Field("text:1") && Preview().Contains("→") && Preview().Contains("Маркировка"),
            "Missing rule explanation or unnecessarily rebuilt paragraphs");
        Snapshot("builder-explained");
        Click("explain");
        Check(before == Field("text:1") && !Preview().Contains("→"), "Explanations stayed on screen");
        Click("full");
        foreach (int width in new[] { 710, 709, 480, 720, 950, 560 })
        {
            window.ClientSize = new Size(window.Dp(width), window.Dp(550));
            Application.DoEvents();
            Layout("width " + width);
        }
        Snapshot("compact");
        Click("examples");
        Check(Field("sample:5").Focused, "Reopening the examples should focus the current assembly");
        Click("sample:0");
        var personal = (ComboBox)Field("presets");
        Check(window.Result.Get("weld") == "no" && !Has("delete") && personal.SelectedIndex < 0 &&
            personal.Items.Cast<BuilderPreset>().All(p => p.Name != "Базовый") &&
            Field("examples").Text.Contains("Базовый"), "Example leaked into personal list");
        Snapshot("builder-compact-example");
        Click("palette", "add:weld", "put:object:structure", "put:method:ip", "put:steel:carbon");
        Snapshot("builder-compact-editor");
        Click("apply");
        Check(writes == 0 && window.Result.Name == "" && window.Result.Get("method") == "ip",
            "Editing an example must not write settings");
        Apply().Focus();
        Key(Keys.Enter);
        Check(window.DialogResult == DialogResult.OK && writes == 0, "Select must not save a set");
        using var again = new BuilderDialog(book, window.Result, new[] { saved });
        show(again);
        Check(again.Result.Get("method") == "ip" && again.Result.Name == "", "Reopening reverted draft");
        CheckCustomBuilder(book, show);
        CheckBuilderPresets(book, show, capture);
        Console.WriteLine($"PASS: builder examples, 46 filter editors, selections, groups, undo, layout, mouse, keyboard and catalog at {window.Dp(96)} DPI.");
    }

    private static void CheckBuilderPresets(RuleBook book, Action<Form> show, Action<Form, string> capture)
    {
        var changes = new List<(BuilderPreset Item, bool Save)>();
        using var form = new BuilderDialog(book, persist:(p, save) => changes.Add((p, save)));
        show(form);
        void Respond(string command, string? name, DialogResult decision)
        {
            bool named = false, confirmed = false;
            using var timer = new System.Windows.Forms.Timer { Interval = 20 };
            timer.Tick += (_, _) =>
            {
                var top = Application.OpenForms.Cast<Form>().LastOrDefault();
                if (top is PresetNameDialog prompt && !named)
                {
                    prompt.Opacity = 0;
                    named = true;
                    Descendants(prompt).OfType<TextBox>().Single().Text = name!;
                    prompt.AcceptButton!.PerformClick();
                }
                else if (top is ContentDialog dialog && !confirmed)
                {
                    timer.Stop();
                    dialog.Opacity = 0;
                    confirmed = true;
                    var button = Descendants(dialog).OfType<Button>().FirstOrDefault(b => b.DialogResult == decision);
                    if (button != null) button.PerformClick();
                    else dialog.Close();
                }
            };
            timer.Start();
            PressBuilder(form, command);
            Check(named == (name != null) && confirmed == (decision != DialogResult.None), "Preset confirmation");
        }
        PressBuilder(form, "sample:1");
        Respond("railSave", "Сварная сборка", DialogResult.None);
        Check(changes.Count == 1 && changes[0].Save && changes[0].Item.Name == "Сварная сборка" &&
            form.Result.Name == "Сварная сборка" && form.Controls.Find("sample:1", true).Length == 1,
            "Saving an example must create a separate entry");
        PressBuilder(form, "edit:weld:0", "open:steel", "put:steel:mixed", "apply");
        Respond("railSave", "Сварная сборка", DialogResult.Cancel);
        Check(changes.Count == 1 && changes[0].Item.Get("steel") == "carbon", "Cancelled replacement changed set");
        Respond("railSave", "Сварная сборка", DialogResult.OK);
        Check(changes.Count == 2 && changes[1].Save && form.Result.Get("steel") == "mixed", "Overwrite");
        Respond("railDelete", null, DialogResult.Cancel);
        Check(changes.Count == 2 && form.Result.Name.Length > 0, "Cancelled deletion");
        Respond("railDelete", null, DialogResult.OK);
        Check(changes.Count == 3 && !changes[2].Save && form.Result.Name == "" && form.Result.Get("steel") == "mixed",
            "Deleted preset should remain editable");
        PressBuilder(form, "sample:1");
        Check(form.Result.Get("steel") == "carbon", "Saving or removing a preset changed the original example");
        PressBuilder(form, "draft");
        Check(form.Result.Get("steel") == "mixed", "Switching to an example discarded the draft");
        var many = Enumerable.Range(0, 120).Select(i =>
        {
            var set = form.Result;
            set.Name = "Длинное название личного набора для проверки компоновки " + i;
            return set;
        }).ToList();
        using var other = new BuilderDialog(book, many.Last(), many, (_, _) => { });
        show(other);
        var combo = other.Controls.Find("presets", true).OfType<ComboBox>().Single();
        Check(combo.Visible && combo.Items.Count == many.Count + 1 && combo.SelectedItem == many.Last() &&
            Descendants(other).Count(c => c is CommandButton && c.Visible) < 40, "Large preset collection");
        capture(other, "builder-personal");
        other.Size = other.MinimumSize;
        Application.DoEvents();
        Check(combo.Visible && combo.SelectedItem == many.Last() && combo.DropDownWidth > combo.Width,
            "Narrow personal picker lost selection");
        capture(other, "builder-personal-compact");
    }

    private static void CheckCustomBuilder(RuleBook stock, Action<Form> show)
    {
        var custom = stock.Copy();
        var filter = new DemandFilter { Id = "paint", Name = "Покрытие", Section = "Дополнительно",
            When = new Condition { Field = "product", Value = "assembly" } };
        filter.Values.Add(new FilterValue { Id = "enamel", Name = "Эмаль" });
        custom.Filters.Add(filter);
        custom.Rules.Add(new DemandRule { Name = "Грунтовка", Text = "Грунтовать",
            Conditions = { new Condition { Field = filter.Id, Value = "enamel" } } });
        custom.Validate();
        using var builder = new BuilderDialog(custom);
        show(builder);
        int index = custom.Filters.Select(f => f.Section).Distinct().ToList().IndexOf(filter.Section);
        PressBuilder(builder, "catalog", "section:" + index, "filter:paint", "put:paint:enamel", "apply", "back");
        Check(builder.Result.Get("paint") == "enamel" && builder.Result.Get("product") == "assembly" &&
            Descendants(builder).OfType<DemandPreviewBox>().Any(v => v.Text.Contains("Грунтовать.")),
            "Administrator's filter and rules lost");
        PressBuilder(builder, "edit:paint:0", "unset:paint", "apply");
        Check(builder.Result.Get("paint") == "", "Cannot unset administrator's optional filter");
    }
}
