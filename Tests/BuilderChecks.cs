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
        using (var metrics = new BuilderDialog(InitialRules.Create(), Fasteners(false, false, ""), persist: (_, _) => { }))
        {
            Show(metrics);
            var preview = Descendants(metrics).OfType<TextBox>().Single(b => b.AccessibleName == "Сформированные требования");
            var filters = Descendants(metrics).OfType<Panel>().Single(p => p.AutoScroll);
            void Set(string name, bool value = true) =>
                Descendants(metrics).OfType<CheckBox>().Single(b => b.AccessibleName == name).Checked = value;
            void Snapshot(string name)
            {
                var card = filters.Controls.Cast<Control>().Single(c => Descendants(c).Any(b => b.AccessibleName == "Крепежные соединения"));
                filters.AutoScrollPosition = new Point(0, card.Top - filters.AutoScrollPosition.Y);
                Capture(metrics, name);
            }
            const string torque = "Контроль затяжки · Крепежные соединения";
            Set(torque, false);
            Check(!((Button)metrics.AcceptButton!).Enabled && !preview.Text.Contains("ЛИТОЛ"), "Missing fastener type");
            Set("Нержавеющие крепежные изделия");
            Check(preview.Text.Contains("ПГС-2") && !preview.Text.Contains("ЛИТОЛ"), "Stainless grease");
            Set("Высокопрочные крепежные изделия");
            Set(torque);
            Check(!((Button)metrics.AcceptButton!).Enabled && !preview.Text.Contains(Alignment), "Missing sizes");
            Set("M24");
            Set("M6");
            Set("M12");
            Check(((Button)metrics.AcceptButton!).Enabled && metrics.Result.Get("metric-sizes") == "m6,m12,m24" &&
                preview.Text.Contains("нержавеющих крепежных") && preview.Text.Contains("высокопрочных крепежных") &&
                preview.Text.Contains(FastenerLock) && preview.Text.Contains("5 " + Alignment), "Both fastener types");
            Snapshot("fasteners");
            foreach (var key in MetricKeys) Set(key.ToUpperInvariant());
            Snapshot("fasteners-all");
            Set("Нержавеющие крепежные изделия", false);
            Set("M24", false);
            Check(!preview.Text.Contains("ПГС-2") && preview.Text.Contains("ЛИТОЛ-24") &&
                !preview.Text.Contains("высокопрочных") && !preview.Text.Contains("603±20"), "Switch to high strength");
            Set("Применение фиксатора резьбы", false);
            Check(!preview.Text.Contains("243") && preview.Text.Contains(Alignment), "Locker off");
            Set("Крепежные соединения", false);
            Check(!preview.Text.Contains("ЛИТОЛ") && !Descendants(metrics).Any(c => c.AccessibleName == torque), "Master switch");
        }
        using (var builder = new BuilderDialog(book, PipeExample(), new[] { PipeExample() }, persist: (_, _) => { }))
        {
            Show(builder);
            Capture(builder, "user");
            var preview = Descendants(builder).OfType<TextBox>().Single(b => b.AccessibleName == "Сформированные требования");
            Check(preview.Text.Contains("100 % Ar."), "Preview missing");
            void Select(string caption, string value)
            {
                var combo = Descendants(builder).OfType<ComboBox>().First(b => b.AccessibleName == caption);
                combo.SelectedItem = combo.Items.Cast<object>().Single(i => i.ToString() == value);
                typeof(ComboBox).GetMethod("OnSelectionChangeCommitted", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(combo, new object[] { EventArgs.Empty });
                Application.DoEvents();
            }
            var filters = Descendants(builder).OfType<Panel>().Single(p => p.AutoScroll);
            void ShowGroup(string group)
            {
                var card = filters.Controls.Cast<Control>().Single(c => c.Tag is ValueTuple<string, int> t && t == (group, 0));
                filters.AutoScrollPosition = new Point(0, card.Top - filters.AutoScrollPosition.Y);
            }
            void ShowWelds() => ShowGroup("weld");
            ShowWelds();
            Capture(builder, "weld-zn");
            const string pipe = "Трубопровод (по ГОСТ 16037-80)";
            const string structure = "Металлоконструкцию (по ГОСТ 14771-76)";
            const string vessel = "Емкость (по ГОСТ 14771-76)";
            const string zn = "ЗН (неплавящимся электродом)";
            const string zp = "ЗП (плавящимся электродом)";
            const string inp = "ИНп (неплавящимся электродом с присадкой)";
            const string ip = "ИП (плавящимся электродом)";
            string[] Options(string label) => Descendants(builder).OfType<ComboBox>().Single(c => c.AccessibleName == label)
                .Items.Cast<FilterValue>().Skip(1).Select(v => v.Name).ToArray();
            Check(Options("Что свариваем").SequenceEqual(new[] { pipe, structure, vessel }) &&
                Options("Способ сварки").SequenceEqual(new[] { zp, zn }), "Pipe dropdown");
            Toggle("Есть соединения по другим стандартам");
            Select("Способ сварки", zp);
            Check(preview.Text.Contains("16037-80, кроме указанных особо.") && preview.Text.Contains("К2 (98 % Ar + 2 % CO₂)") &&
                preview.Text.Contains("Способ сварки – ЗП.") && ((Button)builder.AcceptButton!).Enabled, "Switch to ЗП");
            ShowWelds();
            Capture(builder, "pipe-k2");
            Select("Материал", "Углеродистая и низколегированная сталь");
            Select("Контроль сварных соединений", "По категории трубопровода");
            Check(!((Button)builder.AcceptButton!).Enabled && !preview.Text.Contains("ВИК"), "Missing category");
            Select("Категория трубопровода", "II");
            Check(((Button)builder.AcceptButton!).Enabled && preview.Text.Contains("10% - УЗК") &&
                preview.Text.Contains("7.1 " + InspectionText), "Category II");
            Check(Options("Уровень качества").SequenceEqual(new[] { "B", "C", "D" }), "Grade selector");
            Select("Уровень качества", "C");
            Check(preview.Text.Contains("– C по ГОСТ ISO 5817-2025."), "Quality C");
            Select("Уровень качества", "Не задано");
            Check(!preview.Text.Contains("5817"), "Clear quality");
            Select("Уровень качества", "D");
            Check(preview.Text.Contains("– D по ГОСТ ISO 5817-2025."), "Quality D");
            ShowWelds();
            Capture(builder, "weld-zp-II");
            Select("Что свариваем", vessel);
            Check(Options("Способ сварки").SequenceEqual(new[] { inp, ip }) && !((Button)builder.AcceptButton!).Enabled &&
                !preview.Text.Contains("ЗП.") && !preview.Text.Contains("К18"), "Incompatible process remained");
            Select("Способ сварки", inp);
            Select("Материал", "Сочетание нержавеющей и углеродистой сталей");
            Check(preview.Text.Contains("Способ сварки – ИНп.") && preview.Text.Contains("ER 309LSi или аналог.") &&
                preview.Text.Contains("100 % Ar."), "Mixed metal selection");
            var inspection = Descendants(builder).OfType<ComboBox>().Single(b => b.AccessibleName == "Контроль сварных соединений");
            Check(inspection.Items.Count == 2 && !preview.Text.Contains("УЗК") && !preview.Text.Contains("ВИК") &&
                !Descendants(builder).Any(c => c.AccessibleName == "Категория трубопровода"), "Pipe controls on vessel");
            Select("Контроль сварных соединений", "ВИК 100 %");
            Check(preview.Text.Contains(InspectionText) && preview.Text.Contains("14771-76, кроме указанных особо."), "Vessel inspection");
            ShowWelds();
            Capture(builder, "vessel-inp");
            Select("Что свариваем", structure);
            Check(Options("Способ сварки").SequenceEqual(new[] { inp, ip }) &&
                builder.Result.Get("method") == "inp", "Compatible process was lost");
            Select("Способ сварки", ip);
            Descendants(builder).OfType<CheckBox>().Single(b => b.AccessibleName == "Есть соединения по другим стандартам").Checked = false;
            Check(preview.Text.Contains("14771-76. Способ сварки – ИП.") && !preview.Text.Contains("кроме указанных особо") &&
                preview.Text.Contains("К18 (82 % Ar + 18 % CO₂)"), "Structure standard and gas");
            ShowWelds();
            Capture(builder, "structure-ip");
            Select("Контроль сварных соединений", "Не задано");
            Check(!preview.Text.Contains("ВИК"), "VIK not cleared");
            Select("Что свариваем", pipe);
            Check(Descendants(builder).OfType<ComboBox>().Single(b => b.AccessibleName == "Контроль сварных соединений").Items.Count == 3,
                "List options did not refresh on object change");
            Select("Набор условий", "Новый набор");
            Select("Вид изделия", "Сборочная единица");
            Toggle("Есть детали БЧ");
            Select("Размеры для справок", "Несколько справочных размеров");
            Toggle("Указать допуски");
            Select("Допуски изделия", "По ГОСТ 30893");
            Select("Линейные и угловые размеры", "m (средний)");
            Select("Форма и расположение", "K (средний)");
            Toggle("Шероховатость реза БЧ");
            Check(!((Button)builder.AcceptButton!).Enabled, "Missing roughness parameter accepted");
            Select("Параметр шероховатости БЧ", "Ra");
            Select("Значение Ra, мкм · ГОСТ 2789-73", "12,5");
            Check(preview.Text.Replace('\u00a0', ' ').Contains("Ra 12,5.") && !preview.Text.Contains("[[") &&
                ((Button)builder.AcceptButton!).Enabled, "Ra sign preview");
            Capture(builder, "cut-ra");
            Select("Параметр шероховатости БЧ", "Rz");
            Check(!((Button)builder.AcceptButton!).Enabled && !preview.Text.Contains("12,5"), "Ra persisted as Rz");
            Select("Значение Rz, мкм · ГОСТ 2789-73", "40");
            Check(preview.Text.Replace('\u00a0', ' ').Contains("Rz 40.") && builder.Result.Get("bch-ra") == "" &&
                ((Button)builder.AcceptButton!).Enabled, "Rz sign preview");
            Capture(builder, "cut-rz");
            var normalSize = builder.ClientSize;
            builder.ClientSize = new Size(720, 520);
            Capture(builder, "cut-compact");
            builder.ClientSize = normalSize;
            Select("Набор условий", "Новый набор");
            Select("Вид изделия", "Сборочная единица");
            Toggle("Соединения с резьбой G");
            Select("Система", "Водяная");
            Toggle("Контроль затяжки");
            Check(!((Button)builder.AcceptButton!).Enabled && !preview.Text.Contains("моментами затяжки"), "Missing size");
            Toggle("G 2");
            Toggle("G 1/2");
            Toggle("G 1/8");
            Check(((Button)builder.AcceptButton!).Enabled && builder.Result.Get("thread-sizes") == "g1-8,g1-2,g2" &&
                preview.Text.Contains("LOCTITE 577") && preview.Text.Contains("- G 1/2 - (45±5) Н*м") &&
                !preview.Text.Contains("G 1/4") && preview.Text.Contains("4 Маркировать Ч."), "Multi-select sizes");
            ShowGroup("thread");
            Capture(builder, "threads-water");
            Select("Система", "Нефтепродукты и агрессивные среды");
            Descendants(builder).OfType<CheckBox>().Single(b => b.AccessibleName == "G 1/2").Checked = false;
            Check(!preview.Text.Contains("LOCTITE") && preview.Text.Contains("ФУМ-2") && !preview.Text.Contains("45±5") &&
                preview.Text.Contains("450±40"), "Switch system and deselect one thread");
            foreach (var size in book.Filters.Single(f => f.Id == "thread-sizes").Values) Toggle(size.Name);
            ShowGroup("thread");
            Capture(builder, "threads-oil");
            Toggle("Крепежные соединения");
            Toggle("Контроль затяжки · Крепежные соединения");
            Toggle("M6");
            Check(preview.Text.Contains(MetricRows[0]) && preview.Text.Contains("- G 1/4 - (20±1) Н*м"), "G and M controls");
            Descendants(builder).OfType<CheckBox>().Single(b => b.AccessibleName == "Крепежные соединения").Checked = false;
            Check(!preview.Text.Contains(Alignment) && preview.Text.Contains("И-20А"), "Clear metric torque only");
            Descendants(builder).OfType<CheckBox>().Single(b => b.AccessibleName == "Контроль затяжки").Checked = false;
            Check(!preview.Text.Contains("И-20А") && !Descendants(builder).Any(b => b.AccessibleName == "G 2"), "Disable torque");
            Select("Набор условий", "Новый набор");
            Select("Вид изделия", "Сборочная единица");
            Select("Размеры для справок", "Один справочный размер");
            void Toggle(string name) => Descendants(builder).OfType<CheckBox>().Single(b => b.AccessibleName == name).Checked = true;
            Toggle("Есть детали БЧ");
            Toggle("Указать допуски");
            Select("Допуски изделия", "ГОСТ 30893 · вал/отверстие");
            Select("Вал и отверстие", "H14, h14, ±t₂/2 (средний)");
            Select("Форма и расположение · вал/отв.", "K (средний)");
            Select("Допуски деталей БЧ", "По ГОСТ 30893");
            Select("Линейные и угловые размеры БЧ", "f (точный)");
            Select("Форма и расположение БЧ", "H (точный)");
            Toggle("Допуски сварных конструкций");
            Select("Размеры · ГОСТ Р ИСО 13920", "B (средний)");
            Select("Форма и положение · ИСО 13920", "F (средний)");
            Check(preview.Text.Contains("H14, h14, ±t₂/2.") && preview.Text.Contains("-2002-fH.") &&
                preview.Text.Contains("BF по") && ((Button)builder.AcceptButton!).Enabled, "Dimension controls");
            Capture(builder, "tolerances");
            Select("Размеры · ГОСТ Р ИСО 13920", "C (грубый)");
            Select("Форма и положение · ИСО 13920", "H (очень грубый)");
            Check(preview.Text.Contains("CH по ГОСТ Р ИСО") && !preview.Text.Contains("грубый"), "Weld class label in drawing");
            var weldField = Descendants(builder).OfType<ComboBox>().Single(b => b.AccessibleName == "Форма и положение · ИСО 13920");
            filters.ScrollControlIntoView(weldField);
            Capture(builder, "weld-classes");
            filters.AutoScrollPosition = Point.Empty;
            Select("Допуски изделия", "По ГОСТ 30893");
            Select("Линейные и угловые размеры", "f (точный)");
            Select("Форма и расположение", "H (точный)");
            Select("Допуски деталей БЧ", "Не задано");
            Select("Размеры · ГОСТ Р ИСО 13920", "A (точный)");
            Select("Форма и положение · ИСО 13920", "E (точный)");
            filters.ScrollControlIntoView(Descendants(builder).OfType<ComboBox>().Single(b => b.AccessibleName == "Форма и положение · ИСО 13920"));
            Check(preview.Text.Contains("-2002-fH.") && preview.Text.Contains("AE по") && !preview.Text.Contains("(точный)"),
                "Class captions must stay out of the drawing");
            Capture(builder, "class-labels");
            filters.AutoScrollPosition = Point.Empty;
            Select("Размеры · ГОСТ Р ИСО 13920", "B (средний)");
            Select("Форма и положение · ИСО 13920", "F (средний)");
            Select("Допуски изделия", "Задать числовые значения");
            void Type(string name, string value) => Descendants(builder).OfType<TextBox>().Single(t => t.AccessibleName == name).Text = value;
            Type("Линейный допуск, ± мм", "0.35");
            Type("Угловой допуск, ± мин (′)", "-4");
            Check(!((Button)builder.AcceptButton!).Enabled, "Invalid manual UI input");
            Type("Угловой допуск, ± мин (′)", "30");
            Check(preview.Text.Contains("±0,35 мм, угловых размеров - ±30′.") &&
                !preview.Text.Contains("H14") && builder.Result.Get("mm") == "0,35", "Manual UI input");
            Capture(builder, "numbers");
            Select("Набор условий", "Новый набор");
            Select("Вид изделия", "Деталь");
            Select("Тип детали", "Листовая");
            Check(builder.Result.Product().AutoRa == "12,5" && !preview.Text.Contains("Заусенцы"), "Part selection");
            Toggle("Заусенцы и притупление кромок");
            Select("Размеры для справок", "Все размеры – справочные");
            Toggle("Указать допуски");
            Select("Допуски изделия", "ГОСТ 30893 · вал/отверстие");
            Select("Вал и отверстие", "H14, h14, ±t₂/2 (средний)");
            Select("Форма и расположение · вал/отв.", "H (точный)");
            Check(preview.Text.Contains("2 Общие допуски по ГОСТ 30893.1-2002: H14, h14, ±t₂/2.") &&
                preview.Text.Contains("3 " + EdgeSentence) && ((Button)builder.AcceptButton!).Enabled, "Part UI order");
            Capture(builder, "part-edges");
            Select("Размеры для справок", "Не задано");
            Check(preview.Text.StartsWith("1 Общие допуски") && preview.Text.Contains("2 " + EdgeSentence), "No reference UI");
            Descendants(builder).OfType<CheckBox>().Single(b => b.AccessibleName == "Заусенцы и притупление кромок").Checked = false;
            Check(!preview.Text.Contains("Заусенцы") && preview.Text.Contains("2 Маркировать Ч."), "Clear edge option");
            Select("Набор условий", PipeExample().Name);
            var c = Descendants(builder).OfType<CheckBox>().First(b => b.AccessibleName == "Сварка");
            c.Checked = false;
            Check(!preview.Text.Contains("100 % Ar") && preview.Text.Contains("LOCTITE 577"), "Dynamic fields");
            c = Descendants(builder).OfType<CheckBox>().First(b => b.AccessibleName == "Сварка");
            c.Checked = true;
            Descendants(builder).OfType<Button>().First(b => b.Text == "Добавить группу").PerformClick();
            var methods = Descendants(builder).OfType<ComboBox>().Where(b =>
                b.AccessibleName?.StartsWith("Способ сварки", StringComparison.Ordinal) == true).ToArray();
            Check(methods.Length == 2 && methods[0].AccessibleName != methods[1].AccessibleName,
                "The two welding groups must be distinguishable by a screen reader");
            Capture(builder, "second");
            Descendants(builder).OfType<Button>().First(b => b.Text == "Убрать").PerformClick();
            Check(preview.Text.Contains("10 Маркировать Ч."), "Remove group");
            builder.ClientSize = new Size(720, 470);
            Capture(builder, "compact");
        }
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
