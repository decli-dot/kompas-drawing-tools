using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static BuilderPreset PipeExample(RuleBook? book = null)
    {
        var p = new BuilderPreset { Name = "Водяной трубопровод · ЗН, G" };
        p.Set("product", "assembly");
        p.Set("bch", "yes");
        p.Set("weld", "yes");
        p.Set("object", "pipe");
        p.Set("method", "zn");
        p.Set("steel", "stainless");
        p.Set("quality", book?.Filters.Any(f => f.Id == "quality" && f.Toggle) == true ? "yes" : "B");
        if (book?.Filters.Any(f => f.Id == "vik") == true) p.Set("vik", "yes");
        else p.Set("inspection", "vik");
        p.Set("thread", "yes");
        p.Set("system", "water");
        DimensionRules.Example(p);
        if (book == null || book.Filters.Any(f => f.Id == "bch-parameter")) CutRoughnessRules.SetDefault(p);
        return p;
    }

    private static void CheckBuilder(CatalogStore.Session session, CatalogStore store, Preferences prefs, string settings,
        CatalogStore.Session stale, string[] args)
    {
        var book = session.Data.Rules.Copy();
        CheckDimensionRules(book);
        CheckEdgesAndIndices(book);
        CheckWeldingRules(book, session.Data, settings);
        CheckConnections(book, settings);
        CheckFasteners(book, settings);
        CheckCut(book, settings);
        var example = PipeExample();
        BuilderResult Make(BuilderPreset p) => DemandGenerator.Generate(book, p);
        var full = Make(example);
        Check(full.Ready && full.Template!.Contents.Length == 10, "Expected ten complete requirements. " + string.Join(" ", full.Errors));
        var entries = full.Template!.Contents;
        Check(entries[0].Text == "* Размеры для справок." && entries[1].Text.Contains("±30′. Общие") &&
            entries[4].Text.Contains("16037-80. Способ сварки – ЗН. Сварочная") && entries[4].Text.EndsWith("100 % Ar.") &&
            entries[7].Text.StartsWith("Резьбы") && entries[8].Text.Contains("LOCTITE 577") &&
            full.Template.Preview.EndsWith("10 Маркировать Ч.") && full.Preview(true).Contains("Материал = Нержавеющая сталь"),
            "Lost symbols, wrong order, fragments, provenance or numbering");
        var selection = example.Copy();
        selection.Set("method", "zp");
        var partial = Make(selection);
        Check(partial.Ready && partial.Template!.Preview.Contains("Смесь газов К2 (98 % Ar + 2 % CO₂)") &&
            partial.Template.Preview.Contains("ЗП.") && !partial.Template.Preview.Contains("100 % Ar"), "Stale gas on ЗП");
        selection.Set("weld", "no");
        selection.Set("weld-tol", "no");
        var plain = Make(selection);
        Check(plain.Ready && plain.Template!.Contents.Length == 6 && !plain.Template.Preview.Contains("BF") &&
            plain.Template.Preview.Contains("±30′") && plain.Active.Get("steel") == "", "Hidden selection leaked");
        selection.Set("thread", "no");
        Check(Make(selection).Template!.Contents.Length == 4, "Cleaning and seal must disappear together");
        selection.Set("product", "part");
        Check(!Make(selection).Ready, "Required field was ignored");
        selection.Set("part", "turn");
        selection.Set("edges", "yes");
        Check(Make(selection).Ready && Make(selection).Active.Product().AutoRa == "6,3" &&
            Make(selection).Template!.Contents.Length == 4, "Turning part and sign");
        selection = example.Copy();
        selection.Set("inspection", "by-category");
        foreach (string c in ProductFilter.Categories)
        {
            selection.Set("category", c);
            var selected = Make(selection);
            Check(selected.Ready && selected.Template!.Contents.Count(e => e.Text.Contains("ВИК")) == 1 &&
                selected.Template.Contents.Count(e => e.Level == 1) == (c == "I" ? 0 : 2), "Incorrect category " + c);
        }
        selection = example.Copy();
        selection.Set("weld", "yes", 1);
        selection.Set("object", "structure", 1);
        selection.Set("method", "ip", 1);
        selection.Set("steel", "carbon", 1);
        var mixed = Make(selection);
        Check(mixed.Ready && mixed.Template!.Contents.Count(e => e.Text.Contains("100 % Ar")) == 1 &&
            mixed.Template.Contents.Single(e => e.Text.Contains("14771-76")).Text.EndsWith("18 % CO₂)."), "Cross-group leak");
        selection.Set("steel", "stainless", 1);
        var two = Make(selection);
        Check(two.Ready && two.Template!.Contents.Length == 11 && two.Template.Preview.Contains("14771-76") &&
            two.Template.Contents.Count(e => e.Text.Contains("BF")) == 1, "Repeated welds");
        selection.Set("object", "pipe", 1);
        selection.Set("method", "zn", 1);
        Check(Make(selection).Template!.Contents.Length == 10, "Identical welds duplicated");

        var conflict = new DemandRule { Action = RuleAction.Append, Parent = "welding", Name = "Конфликт", Slot = "Материалы и газ", Text = "Второй вариант" };
        book.Rules.Add(conflict);
        book.Validate();
        Check(!Make(example).Ready && Make(example).Errors.Any(s => s.Contains("Конфликт")), "Contradictory variants accepted");
        conflict.Parent = "";
        conflict.Action = RuleAction.Point;
        Check(!Make(example).Ready && Make(example).Errors.Any(s => s.Contains("Конфликт")), "Global conflicting variant");
        book.Rules.Remove(conflict);
        var repeated = new DemandRule { Name = "Общее", Text = entries[7].Text };
        book.Rules.Add(repeated);
        Check(Make(example).Template!.Contents.Length == 10, "Standalone point duplicated a multiline rule");
        book.Rules.Remove(repeated);
        var custom = new DemandFilter { Name = "Покрытие", Section = "Дополнительно", When = new Condition { Field = "product", Value = "assembly" } };
        var paint = new FilterValue { Name = "Эмаль" };
        custom.Values.Add(paint);
        book.Filters.Add(custom);
        var term = new Condition { Field = custom.Id, Value = paint.Id };
        var header = new DemandRule { Action = RuleAction.Heading, Name = "Заголовок", Text = "Покрытие", Conditions = { term } };
        var point = new DemandRule { Name = "Подготовка", Text = "Подготовка:", Conditions = { term } };
        var child = new DemandRule { Action = RuleAction.Child, Parent = point.Id, Name = "Подпункт", Text = "Контроль Ø12 ±0,1" };
        book.Rules.InsertRange(book.Rules.Count - 1, new[] { header, point, child });
        book.Validate();
        selection = example.Copy();
        selection.Name = "Особый набор";
        selection.Set(custom.Id, paint.Id);
        Check(Make(selection).Template!.Preview.Contains("Покрытие" + Environment.NewLine + "10 Подготовка:" +
            Environment.NewLine + "   10.1 Контроль Ø12 ±0,1."), "Custom rules or levels");
        var cycle = book.Copy();
        var cyclic = cycle.Rules.Single(r => r.Id == child.Id);
        cyclic.Parent = cyclic.Id;
        Reject(cycle.Validate);
        var broken = book.Copy();
        broken.Filters.RemoveAll(f => f.Id == custom.Id);
        Reject(broken.Validate);
        Check(DemandGenerator.HasMissingValues(selection, DemandGenerator.Generate(InitialRules.Create(), selection)), "Removed option unnoticed");
        Reject(() => stale.SaveBuilder(book));
        session.SaveBuilder(book);
        custom.Name = "Защитное покрытие";
        paint.Name = "ЛКП";
        child.Text = "Новая редакция";
        Check(session.Data.Rules.Filters.Last().Name == "Покрытие", "Editing mutated committed data");
        session.SaveBuilder(book);
        var read = store.Read()!;
        Check(read.Version == CatalogData.CurrentVersion && read.Templates.Any(t => t.Name == "Свой") && read.Developers.Single() == "Второй" &&
            read.UpdateFolder == session.Data.UpdateFolder, "Catalog data lost during upgrade");
        var storage = new PreferencesStore(settings);
        prefs.BuilderPresets.Add(selection);
        prefs.LastBuilder = selection;
        prefs.LastPreset = null;
        storage.Save(prefs);
        var reloaded = storage.Load();
        Check(reloaded.Presets.Count == 1 && reloaded.BuilderPresets.Single().Name == selection.Name &&
            DemandGenerator.Generate(read.Rules, reloaded.LastBuilder!).Template!.Preview.Contains("10.1 Новая редакция."),
            "Renaming broke a preset or cached a stale paragraph");
        using (var main = new MainForm(storage, store))
        {
            var options = (DrawingOptions)typeof(MainForm).GetMethod("ReadOptions", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, null)!;
            Check(options.Template!.Preview == DemandGenerator.Generate(read.Rules, selection).Template!.Preview, "Drawing differs from preview");
        }
        CheckBuilderDraft();
        if (args.Length == 2 && args[0] == "--builder-ui") CheckBuilderUi(session, storage, store, args[1]);
        Console.WriteLine("PASS: editable filters, rules, repeat groups, warnings, stale data, protected catalog and live presets.");
    }

    private static void CheckBuilderUi(CatalogStore.Session session, PreferencesStore storage, CatalogStore store, string output)
    {
        Directory.CreateDirectory(output);
        void Show(Form form)
        {
            foreach (var grid in Descendants(form).OfType<DataGridView>())
                grid.DataError += (_, e) => e.ThrowException = true;
            form.Opacity = 0;
            form.ShowInTaskbar = false;
            form.Show();
            Application.DoEvents();
        }
        void Capture(Form form, string name)
        {
            Application.DoEvents();
            foreach (var field in Descendants(form).OfType<InputField>().Where(f => f.Visible))
                Check(field.Height <= form.Dp(44) && field.Height >= form.Dp(27) && field.Bottom <= field.Parent!.ClientSize.Height,
                    "Clipped input field: " + name + " " + field.Bounds);
            var area = form.Controls[0];
            using var image = new Bitmap(area.Width, area.Height);
            if (form is MainForm)
            {
                // DrawToBitmap reverses overlapping siblings. Paint the real controls
                // in their on-screen z-order, including the application command.
                using (var g = Graphics.FromImage(image)) g.Clear(area.BackColor);
                foreach (Control child in area.Controls.Cast<Control>().Reverse().Where(c => c.Visible))
                    child.DrawToBitmap(image, child.Bounds);
            }
            else area.DrawToBitmap(image, new Rectangle(Point.Empty, area.Size));
            image.Save(Path.Combine(output, name + ".png"));
        }
        var book = session.Data.Rules.Copy();
        using (var form = new MainForm(storage, store))
        {
            Show(form);
            using (var about = new AboutDialog(SupportPage.Drawing))
            {
                Show(about);
                Capture(about, "about");
            }
            using (var report = new IssueDialog(SupportPage.Technology, _ => throw new InvalidOperationException("No mail client"),
                (_, _, _, _) => System.Threading.Tasks.Task.FromResult(ReportStatus.Unconfirmed)))
            {
                Show(report);
                Descendants(report).OfType<TextBox>().Single(t => t.Multiline).Text =
                    "Открыл раскрой, выбрал второй лист и нажал «Весь лист».";
                Capture(report, "report");
                Descendants(report).OfType<Button>().Single(b => b.Text == "Отправить").PerformClick();
                Check(Descendants(report).Any(c => c.Text.Contains(SupportTicket.Waiting)), "Missing report status");
                report.Size = report.MinimumSize;
                Capture(report, "report-small");
                var buttons = Descendants(report).OfType<Button>().Where(b => b.Parent is FlowLayoutPanel).ToArray();
                Check(buttons.Length == 4 && buttons.All(b => b.Parent!.ClientRectangle.Contains(b.Bounds)), "Report actions clipped");
                Descendants(report).OfType<TextBox>().Single(t => t.Multiline).AppendText(" Новое описание.");
                buttons.Single(b => b.Text == "Через почту…").PerformClick();
                Check(Descendants(report).Any(c => c.Text.Contains("Не удалось открыть почту")), "Missing mail fallback");
            }
            var tabs = Descendants(form).OfType<TabControl>().Single();
            void CheckStrip()
            {
                var about = Descendants(form).OfType<CommandButton>().Single(b => b.Name == "about");
                var root = tabs.Parent!;
                var rect = tabs.GetTabRect(0);
                Check(about.HasSymbol && tabs.TabPages.Cast<TabPage>().All(page =>
                    rect.Width >= TextRenderer.MeasureText(page.Text, tabs.Font).Width) &&
                    tabs.GetTabRect(tabs.TabCount - 1).Right + tabs.Left < about.Left && root.ClientRectangle.Contains(about.Bounds) &&
                    root.GetChildAtPoint(about.Location) == about &&
                    about.Bottom <= tabs.Top + tabs.DisplayRectangle.Top,
                    "Tab or About command clipped: " + rect + " / " + about.Bounds + " / " + root.ClientRectangle);
            }
            CheckStrip();
            Capture(form, "main");
            var mainPreview = Descendants(form).OfType<TextBox>().Single(t => t.AccessibleName == "Предпросмотр технических требований");
            Check(mainPreview.ScrollBars == ScrollBars.Vertical ||
                mainPreview.GetPositionFromCharIndex(mainPreview.TextLength - 1).Y + mainPreview.Font.Height <= mainPreview.Height,
                "Restored constructor preview is truncated without a scroll bar");
            Check(Descendants(form).OfType<Button>().Any(b => b.Text == "Конструктор ТТ" && b.Visible) &&
                !Descendants(form).OfType<Button>().Any(b => b.Text == "Фильтры и правила…"), "User commands");
            var drawing = tabs.SelectedTab!;
            var apply = Descendants(drawing).OfType<Button>().Single(b => b.Text == "Применить к чертежу");
            var organization = Descendants(drawing).OfType<TextBox>().Single(t => t.AccessibleName == "Организация-разработчик");
            organization.Text = "Временное значение";
            string originalText = mainPreview.Text;
            // A test-only second page exercises navigation without shipping a placeholder.
            using (var other = new TabPage("Тест"))
            {
                tabs.TabPages.Add(other);
                tabs.SelectedTab = other;
                Application.DoEvents();
                Check(!mainPreview.Visible && !apply.Visible, "Drawing actions visible on another tab");
                tabs.SelectedTab = drawing;
                Application.DoEvents();
                Check(mainPreview.Visible && apply.Visible && mainPreview.Text == originalText &&
                    organization.Text == "Временное значение", "Lost input on tab change");
                tabs.TabPages.Remove(other);
            }
            organization.Text = storage.Load().Company;
            var wideSize = form.ClientSize;
            Rectangle? at650 = null;
            foreach (int width in new[] { 457, 600, 650, 651, 770, 1050, 770, 651, 650, 600, 457 })
            {
                form.ClientSize = new Size(form.Dp(width), form.Dp(650));
                Application.DoEvents();
                CheckStrip();
                var last = tabs.GetTabRect(tabs.TabCount - 1);
                var point = new Point(tabs.Left + last.Right - 3, tabs.Top + last.Top + last.Height / 2);
                Check(tabs.Parent!.GetChildAtPoint(point) == tabs, "Right edge of the final tab intercepted at " + width);
                if (width != 650) continue;
                var bounds = Descendants(form).OfType<CommandButton>().Single(b => b.Name == "about").Bounds;
                Check(at650 == null || at650 == bounds, "About position depends on resize direction");
                at650 = bounds;
            }
            form.ClientSize = new Size(form.Dp(460), form.Dp(575));
            Capture(form, "main-narrow");
            CheckStrip();
            Check(tabs.TabPages[0].AccessibleName == "Заполнение чертежа" && tabs.TabPages[1].AccessibleName == "Технологическая проработка",
                "Keep accessible names at minimum width");
            var workspace = Descendants(drawing).OfType<DrawingWorkspace>().Single();
            var before = apply.PointToScreen(Point.Empty);
            workspace.AutoScrollPosition = new Point(0, workspace.DisplayRectangle.Height);
            Capture(form, "main-scrolled");
            Check(workspace.AutoScrollPosition.Y < 0 && apply.PointToScreen(Point.Empty) == before &&
                apply.Bottom <= apply.Parent!.ClientSize.Height, "Apply must remain in view while scrolling");
            form.ClientSize = wideSize;
            Application.DoEvents();
            CheckStrip();
            Check(tabs.TabPages[0].Text == "Заполнение чертежа" && tabs.TabPages[1].Text == "Технологическая проработка",
                "Restore full titles after resizing");
            form.Close();
        }
        CheckProfileUi(Path.GetDirectoryName(storage.FilePath)!, Show, Capture);
        using (var admin = new CatalogEditor(session))
        {
            Show(admin);
            Capture(admin, "admin");
            Check(Descendants(admin).OfType<Button>().Any(b => b.Text == "Фильтры и правила…" && b.Visible), "Admin commands");
        }
        CheckBuilderDialog(Show, Capture);
        using (var editor = new BuilderEditor(session))
        {
            Show(editor);
            Capture(editor, "filters");
            Descendants(editor).OfType<TabControl>().Single().SelectedIndex = 1;
            Capture(editor, "rules");
            Descendants(editor).OfType<Button>().Single(b => b.Text == "Вниз").PerformClick();
            Descendants(editor).OfType<Button>().Single(b => b.Text == "Сохранить каталог").PerformClick();
            Check(store.Read()!.Rules.Rules[1].Id == "reference", "Saving rule order from editor");
        }
        using (var edit = new BuilderFilterEditor(book, book.Filters.Single(f => f.Id == "inspection")))
        {
            Show(edit);
            Capture(edit, "edit-inspection");
            Descendants(edit).OfType<Button>().Single(b => b.Text == "Готово").PerformClick();
            var condition = book.Filters.Single(f => f.Id == "inspection").Values.Last().When;
            Check(condition?.Field == "object" && condition.Value == "pipe", "Editor lost conditional choice");
        }
        var draft = book.Copy();
        using (var edit = new RuleEditor(draft, draft.Rules.Single(r => r.Id == "metric-alignment")))
        {
            Show(edit);
            var action = Descendants(edit).OfType<ComboBox>().Single(c => c.AccessibleName == "Действие");
            Check(action.Text == "Следующий пункт", "Follow-up action in editor");
            Descendants(edit).OfType<TextBox>().Single(t => t.AccessibleName == "Содержание правила").Text = "Проверить сборку.";
            Descendants(edit).OfType<Button>().Single(b => b.Text == "Готово").PerformClick();
            var preset = Fasteners(false, true, "m10");
            Check(DemandGenerator.Generate(draft, preset).Template!.Preview.Contains("4 Проверить сборку."), "Follow-up rule edit");
        }
        using (var edit = new BuilderFilterEditor(draft, draft.Filters.Single(f => f.Id == "thread-sizes")))
        {
            Show(edit);
            Capture(edit, "edit-sizes");
            var grid = Descendants(edit).OfType<DataGridView>().Single();
            grid.Rows[0].Cells[1].Value = "Текст администратора";
            Descendants(edit).OfType<Button>().Single(b => b.Text == "Готово").PerformClick();
            var selected = PipeExample();
            selected.Set("torque", "yes");
            selected.Set("thread-sizes", "g1-8");
            Check(draft.Filters.Single(f => f.Id == "thread-sizes").Multiple &&
                DemandGenerator.Generate(draft, selected).Template!.Preview.Contains("- Текст администратора"),
                "Editing torque output");
        }
        using (var edit = new RuleEditor(draft, draft.Rules.Single(r => r.Id == "torque-item")))
        {
            Show(edit);
            var text = Descendants(edit).OfType<TextBox>().Single(t => t.AccessibleName == "Содержание правила");
            Check(text.Text == "- {{Трубная цилиндрическая резьба}}", "List rule substitution");
            Descendants(edit).OfType<Button>().Single(b => b.Text == "Готово").PerformClick();
            Check(draft.Rules.Single(r => r.Id == "torque-item").Action == RuleAction.ListItem, "Lost list rule");
        }
        using (var edit = new BuilderFilterEditor(draft, draft.Filters.Single(f => f.Id == "inspection")))
        {
            Show(edit);
            var grid = Descendants(edit).OfType<DataGridView>().Single();
            grid.CurrentCell = grid.Rows[1].Cells[2];
            grid.BeginEdit(true);
            var dropdown = (ComboBox)grid.EditingControl;
            dropdown.SelectedIndex = dropdown.FindStringExact("Что свариваем = Емкость (по ГОСТ 14771-76)");
            Check(dropdown.SelectedIndex > 0 && grid.EndEdit(), "Option picker lost selection");
            Check(grid.CurrentCell.FormattedValue?.ToString() == "Что свариваем = Емкость (по ГОСТ 14771-76)", "Cell lost conditional choice");
            Descendants(edit).OfType<Button>().Single(b => b.Text == "Готово").PerformClick();
            var condition = draft.Filters.Single(f => f.Id == "inspection").Values.Last().When;
            Check(condition?.Value == "vessel", "Admin could not change an option condition");
        }
        using (var edit = new BuilderFilterEditor(book, book.Filters.Single(f => f.Id == "method")))
        {
            Show(edit);
            Capture(edit, "edit-method");
            Descendants(edit).OfType<Button>().Single(b => b.Text == "Готово").PerformClick();
            var option = book.Filters.Single(f => f.Id == "method").Values.Single(v => v.Id == "inp");
            Check(option.When?.Value == "structure" && option.OrWhen?.Value == "vessel" && option.Output == "ИНп",
                "Method lost one of its conditions");
        }
        using (var edit = new BuilderFilterEditor(book, book.Filters.Single(f => f.Id == "steel")))
        {
            Show(edit);
            Capture(edit, "edit-filter");
            var values = Descendants(edit).OfType<DataGridView>().Single();
            values.Rows[1].Cells[0].Value = "Новая сталь";
            Descendants(edit).OfType<Button>().Single(b => b.Text == "Готово").PerformClick();
            Check(book.Filters.Single(f => f.Id == "steel").Values[1].Name == "Новая сталь", "Option editor");
        }
        using (var edit = new RuleEditor(book, book.Rules.Single(r => r.Id == "stainless-zn")))
        {
            Show(edit);
            Capture(edit, "edit-rule");
            Descendants(edit).OfType<TextBox>().Single(b => b.AccessibleName == "Содержание правила").Text = "Новый текст";
            Descendants(edit).OfType<Button>().Single(b => b.Text == "Готово").PerformClick();
            Check(DemandGenerator.Generate(book, PipeExample()).Template!.Preview.Contains("Новый текст."), "Rule editor");
        }
        using (var edit = new RuleEditor(book, book.Rules.Single(r => r.Id == "tol-fits")))
        {
            Show(edit);
            Capture(edit, "edit-substitutions");
            var text = Descendants(edit).OfType<TextBox>().Single(b => b.AccessibleName == "Содержание правила");
            Check(text.Text.Contains("{{Вал и отверстие}}"), "Missing field caption");
            Descendants(edit).OfType<Button>().Single(b => b.Text == "Готово").PerformClick();
            Check(book.Rules.Single(r => r.Id == "tol-fits").Text.Contains("{{fits}}"), "Editor changed stable keys");
        }
        using (var edit = new RuleEditor(book, book.Rules.Single(r => r.Id == "bch-edge-rz")))
        {
            Show(edit);
            Capture(edit, "edit-cut");
            var content = Descendants(edit).OfType<TextBox>().Single(b => b.AccessibleName == "Содержание правила");
            Check(content.Text.Contains("[[Rz {{Значение Rz, мкм · ГОСТ 2789-73}}]]."), "Rz rule placeholder");
            Descendants(edit).OfType<Button>().Single(b => b.Text == "Готово").PerformClick();
            Check(DemandGenerator.Generate(book, CutPreset("Rz", "40")).Template!.MarkedPreview.Contains("[[Rz 40]]."),
                "Rz sign lost in editor");
        }
        var newField = new DemandFilter();
        book.Filters.Add(newField);
        using (var edit = new BuilderFilterEditor(book, newField))
        {
            Show(edit);
            Descendants(edit).OfType<TextBox>().Single(t => t.AccessibleName == "Название фильтра").Text = "Обработка";
            var choices = Descendants(edit).OfType<DataGridView>().Single();
            choices.Rows.Add("Вариант А");
            choices.Rows.Add("Вариант Б");
            Descendants(edit).OfType<Button>().Single(b => b.Text == "Готово").PerformClick();
            Check(newField.Values.Count == 2 && newField.Name == "Обработка", "Create filter");
        }
        var newRule = new DemandRule();
        book.Rules.Add(newRule);
        using (var edit = new RuleEditor(book, newRule))
        {
            Show(edit);
            Descendants(edit).OfType<TextBox>().Single(t => t.AccessibleName == "Название правила").Text = "Тест";
            var picker = Descendants(edit).OfType<ComboBox>().Single(c => c.AccessibleName == "Фильтр и значение");
            picker.SelectedItem = picker.Items.Cast<object>().Single(x => x.ToString() == "Обработка = Вариант Б");
            Descendants(edit).OfType<Button>().Single(b => b.Text == "Добавить").PerformClick();
            Descendants(edit).OfType<TextBox>().Single(b => b.AccessibleName == "Содержание правила").Text = "Тестовый пункт";
            Descendants(edit).OfType<Button>().Single(b => b.Text == "Готово").PerformClick();
            var p = PipeExample();
            Check(!DemandGenerator.Generate(book, p).Template!.Preview.Contains("Тестовый пункт"), "Rule was unconditional");
            p.Set(newField.Id, newField.Values[1].Id);
            Check(DemandGenerator.Generate(book, p).Template!.Preview.EndsWith("11 Тестовый пункт."), "Create rule");
        }
    }
}
