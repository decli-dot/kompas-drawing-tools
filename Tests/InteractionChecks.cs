using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using System.Windows.Forms.Automation;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckComboTextBounds()
    {
        using var host = TestWindow(380, 150);
        var list = InterfaceStyle.Choice();
        var edit = InterfaceStyle.Choice(editable: true);
        Rectangle face = Rectangle.Empty;
        foreach (var combo in new[] { list, edit })
        {
            var field = new InputField(combo, "Выбор", "Выберите значение")
                { Dock = DockStyle.Top, Height = host.Dp(34) };
            host.Controls.Add(field);
            combo.Items.Add("Способ обработки");
            combo.SelectedIndex = 0;
        }
        list.DrawItem += (_, e) =>
        {
            if ((e.State & DrawItemState.ComboBoxEdit) != 0) face = e.Bounds;
        };
        host.Show();
        foreach (int width in new[] { 380, 120, 380 })
        {
            host.ClientSize = new Size(host.Dp(width), host.ClientSize.Height);
            list.Enabled = width != 120;
            list.SelectedIndex = list.Enabled ? 0 : -1;
            list.Refresh();
            Check(face.Width > 0 && list.Left + face.Left == 0 && list.Left + face.Right == list.Parent!.ClientSize.Width,
                "The first glyph and the end of the selected value must fit the viewport");
            edit.Focus();
            var (left, right) = ChoicePopup.TextInsets(edit);
            Check(left > 0 && edit.Left + left == 0 && edit.Right - right == edit.Parent!.ClientSize.Width,
                "The native editor must not scroll the caret behind either edge");
        }
        Console.WriteLine($"PASS: combobox label, hint and native edit bounds at {host.Dp(96)} DPI.");
    }

    private static void CheckInteractions(string dir)
    {
        CheckComboTextBounds();
        foreach (int dpi in new[] { 96, 120, 144, 192, 240 })
        {
            int D(int pixels) => DisplayScale.Pixels(pixels, dpi);
            var screen = new Rectangle(-D(900), D(20), D(900), D(580));
            var anchor = new Rectangle(-D(880), D(30), D(185), D(34));
            Rectangle Menu(int width, int count) => ChoicePopup.Fit(anchor, screen, D(width), D(39),
                count, 12, D(4), D(5), D(17));
            var list = Menu(292, 4);
            Check(list.Left == anchor.Left && list.Top == anchor.Bottom + D(5) && list.Width == D(292) &&
                list.Height == 4 * D(39) + 2 * D(4), "Full operation names and integral menu rows");
            anchor.Location = new Point(screen.Right - anchor.Width, screen.Bottom - anchor.Height);
            list = Menu(320, 25);
            Check(screen.Contains(list) && list.Right == screen.Right && list.Bottom == anchor.Top - D(5) &&
                list.Width == D(320) + D(17), "Menu above field with room for its scrollbar");
            anchor.Y = D(300);
            list = Menu(1200, 25);
            Check(screen.Contains(list) && !anchor.IntersectsWith(list) && (list.Height - 2 * D(4)) % D(39) == 0,
                "Menu fits the working area of a small secondary monitor");
        }
        double Linear(byte c) => c <= 10 ? c / 3294.6 : Math.Pow((c / 255d + .055) / 1.055, 2.4);
        double Luminance(Color c) => .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B);
        foreach (bool dark in new[] { false, true })
        foreach (Color accent in new[] { Color.Black, Color.White, Color.Gold, Color.FromArgb(0, 120, 215) })
        {
            var normal = InterfaceStyle.AdjustAccent(accent, dark);
            foreach (var fill in new[] { normal, InterfaceStyle.ActiveAccent(normal, dark, false),
                InterfaceStyle.ActiveAccent(normal, dark, true) })
            {
                var l = Luminance(fill) + .05;
                Check((dark ? l / .05 : 1.05 / l) >= 4.5, "Button state lost text contrast");
            }
        }
        CheckContentNotices();
        CheckDialogUsability(dir);
        using (var popup = new ContentDialog("Подготовка", "Первая\nВторая\r\nТретья\rЧетвёртая", "Подготовить"))
            Check(Descendants(popup).OfType<TextBox>().Single().Text == "Первая\r\nВторая\r\nТретья\r\nЧетвёртая",
                "Confirmation must display each operation on its own line");
        using (var popup = new ContentDialog("Проверка", string.Join("\r\n", Enumerable.Repeat("Строка", 50)), "Заменить"))
        {
            var message = Descendants(popup).OfType<TextBox>().Single();
            Check(message.ReadOnly && message.TabStop && message.ScrollBars == ScrollBars.Vertical &&
                popup.AcceptButton == popup.CancelButton, "Long confirmation must be readable with safe default");
        }
        using (var symbol = new RoughnessPreview())
        {
            symbol.SetSymbol("Ra 6,3", RoughnessSign.WithRemoval, true);
            Check(symbol.AccessibleDescription.Contains("6,3") && symbol.AccessibleDescription.Contains("скобках"),
                "Roughness sign needs a text alternative");
        }
        void ShowHidden(Form window)
        {
            window.Opacity = 0;
            window.ShowInTaskbar = false;
            window.Show();
            Application.DoEvents();
        }
        using (var builder = new BuilderDialog(InitialRules.Create(), persist: (_, _) => { }))
        {
            ShowHidden(builder);
            T Find<T>(string title) where T : Control =>
                Descendants(builder).OfType<T>().Single(c => c.AccessibleName == title);
            PressBuilder(builder, "new:product:assembly");
            var combo = Find<ComboBox>("Вид изделия");
            var input = combo.Parent!.Parent!;
            Check(input is InputField && input.Height >= builder.Dp(27) && input.Height <= builder.Dp(40),
                "Generated builder cards must scale only once");
            combo.Focus();
            combo.SelectedItem = combo.Items.Cast<FilterValue>().Single(i => i.Name == "Деталь");
            typeof(ComboBox).GetMethod("OnSelectionChangeCommitted", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(combo, new object[] { EventArgs.Empty });
            Application.DoEvents();
            Check(Find<ComboBox>("Вид изделия").Focused, "Builder combo lost keyboard focus");
            PressBuilder(builder, "new:part:sheet", "palette", "add:tols", "start:mode", "put:mode:gost");
            Check(!Descendants(builder).Any(c => c.Visible && c is ComboBox or CheckBox) &&
                Descendants(builder).Any(c => c.Focused && c.Name.StartsWith("put:")),
                "Tolerance choices need keyboard focus without hidden switches");
            PressBuilder(builder, "cancel");
            Check(builder.Result.Get("tols") == "no" && builder.Controls.Find("add:tols", true).Single().Focused,
                "Cancel lost the insertion point or changed the draft");
            Check(((Button)builder.CancelButton!).Text == "Закрыть" &&
                !Descendants(builder).OfType<Button>().Single(b => b.Text == "Удалить набор").Enabled,
                "Unsaved preset must not offer deletion");
        }

        string password = Guid.NewGuid().ToString("N");
        var store = new CatalogStore(Path.Combine(dir, "interaction-catalog.json"));
        var original = new DemandTemplate
        {
            Name = "Проверка",
            Scope = new ProductFilter { Product = ProductFilter.Assembly, Type = ProductFilter.Permanent, Weld = ProductFilter.Pipe },
            Entries = new[] { new DemandEntry("Начало:", 0, true),
                new DemandEntry("Пункт.", 1, true) { Steel = ProductFilter.Mixed, Category = "II" } }
        };
        var data = new CatalogData();
        data.Templates.Add(original);
        using var session = CatalogStore.Session.Create(store, data, password);
        using var admin = new CatalogEditor(session);
        using (var edit = new TemplateDialog(original, data.Templates, result => admin.SaveTemplate(original, result)))
        {
            ShowHidden(edit);
            var grid = Descendants(edit).OfType<DataGridView>().Single();
            grid.Rows[1].Cells[0].Value = "Правка черновика.";
            using (new FileStream(store.FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                1, FileOptions.DeleteOnClose))
                edit.AcceptButton!.PerformClick();
            Check(edit.Visible && edit.Result == null && grid.Rows[1].Cells[0].Value.Equals("Правка черновика.") &&
                Descendants(edit).OfType<Label>().Any(l => l.LiveSetting == AutomationLiveSetting.Assertive &&
                    l.Text.StartsWith("Не сохранено.")), "Failed write discarded the draft or hid the error");
            edit.AcceptButton!.PerformClick();
            var saved = store.Read()!.Templates.Single().Contents.Last();
            Check(edit.Result != null && saved.Text == "Правка черновика." && saved.Level == 1 &&
                saved.Steel == ProductFilter.Mixed && saved.Category == "II", "Retry lost draft formatting or scope");
        }
        using (var peer = CatalogStore.Session.Open(store, password))
        {
            var prior = session.Data.Templates.Single();
            var other = DemandTemplate.FromEditor(prior.Name, new[] { new DemandEntry("Чужой текст.", 0, true) });
            peer.Save(new System.Collections.Generic.List<DemandTemplate> { other },
                new System.Collections.Generic.List<string> { "Тест" });
            var mine = DemandTemplate.FromEditor(prior.Name, new[] { new DemandEntry("Мой текст.", 0, true) });
            Reject(() => admin.SaveTemplate(prior, mine)); // Reload, but do not overwrite.
            Reject(() => admin.SaveTemplate(prior, mine)); // Same-name conflict.
            mine.Name = "Отдельная копия";
            admin.SaveTemplate(prior, mine);
            var final = store.Read()!;
            Check(final.Developers.Single() == "Тест" && final.Templates.Count == 2 &&
                final.Templates.Single(t => t.Name == prior.Name).Contents[0].Text == "Чужой текст.",
                "Saving a draft as a copy overwrote another session");
        }
        using (var editor = new BuilderEditor(session))
        {
            ShowHidden(editor);
            Descendants(editor).OfType<TabControl>().Single().SelectedIndex = 1;
            var rules = Descendants(editor).OfType<ListView>().Single(l => l.AccessibleName == "Правила");
            var query = Descendants(editor).OfType<TextBox>().Single(t => t.AccessibleName == "Поиск по текущей вкладке");
            var order = rules.Items.Cast<ListViewItem>().Select(i => i.Text).ToArray();
            query.Text = "Маркировать Ч.";
            Check(rules.SelectedItems.Count == 1 && rules.SelectedItems[0].ToolTipText.Contains("Маркировать Ч."),
                "Search missed rule body");
            query.Text = "ГОСТ";
            int first = rules.SelectedIndices[0];
            Descendants(editor).OfType<Button>().Single(b => b.Text == "Найти далее").PerformClick();
            Check(rules.SelectedIndices[0] != first, "Find next did not move");
            query.Clear();
            Check(order.SequenceEqual(rules.Items.Cast<ListViewItem>().Select(i => i.Text)), "Search reordered rules");
        }
        using (var change = new PasswordDialog(false, change: session))
        {
            var fields = Descendants(change).OfType<TextBox>().ToArray();
            Check(fields.Length == 3 && fields.All(f => f.UseSystemPasswordChar), "Password rotation must mask all fields");
        }
    }
}
