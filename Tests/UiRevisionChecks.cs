using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckUiRevision(string dir)
    {
        CheckUiFour(dir);
        const BindingFlags instance = BindingFlags.NonPublic | BindingFlags.Instance;
        static ComboBox Choice(Control host, string name) =>
            Descendants(host).OfType<ComboBox>().Single(c => c.AccessibleName == name);

        // Exercise actual HWND creation, paint and selection on .NET Framework.
        for (int i = 0; i < 4; i++)
        {
            using var window = TestWindow(405, 250);
            var list = new SquareListView { View = View.Details, CheckBoxes = true, Dock = DockStyle.Fill };
            list.Columns.Add("Модель", 220);
            list.Items.Add("Позиция").Checked = true;
            window.Controls.Add(list);
            window.Show();
            list.Refresh();
            Check(list.IsHandleCreated && list.CheckedItems.Count == 1, "Checked list failed on window creation");
            list.Items[0].Checked = false;
            Check(list.CheckedItems.Count == 0, "List selection must remain reversible");
        }

        for (int count = 1; count <= 3; count++)
        {
            using var dialog = new ContentDialog("Проверка", "Текст", count > 1 ? "Применить" : null,
                count == 3 ? "Пропустить" : null) { Opacity = 0 };
            dialog.Show();
            var actions = Descendants(dialog).OfType<CommandButton>().ToArray();
            Check(actions.Length == count && actions.All(b => b.Visible && b.Parent!.ClientRectangle.Contains(b.Bounds)) &&
                dialog.CancelButton == dialog.AcceptButton && dialog.ActiveControl == dialog.CancelButton,
                "Message actions must fit with safe default focus");
        }

        var preset = new FilterPreset { Filter = new ProductFilter { Product = ProductFilter.Assembly,
            Type = ProductFilter.Permanent, Weld = ProductFilter.Pipe, Steel = ProductFilter.Steels[0], Category = "I" } };
        FilterPreset? savedFilter = null;
        using (var filter = new FilterDialog(preset, false, null, (_, _) => { }, Array.Empty<DemandTemplate>()) { Opacity = 0 })
        {
            filter.Show();
            filter.Size = filter.MinimumSize;
            var category = Choice(filter, "Категория");
            var field = Descendants(filter).OfType<InputField>().Single(c => c.Contains(category));
            Check(field.Visible && field.Parent!.ClientRectangle.Contains(field.Bounds), "Clipped category in minimum dialog");
        }

        using (var filter = new FilterDialog(preset, false, new[] { preset }, (value,add) => savedFilter = add ? value : null,
            Array.Empty<DemandTemplate>()) { Opacity = 0 })
        {
            filter.Show();
            filter.Size = filter.MinimumSize;
            var buttons = Descendants(filter).OfType<CommandButton>().ToArray();
            var save = buttons.Single(b => b.Text == "Запомнить и выбрать");
            var forget = buttons.Single(b => b.Text == "Удалить набор");
            Check(save.Parent!.ClientRectangle.Contains(forget.Bounds) && save.Right <= forget.Left &&
                save.Icon == Symbol.Bookmark, "Preset commands at minimum width");
            save.PerformClick();
            Check(filter.DialogResult == DialogResult.OK && savedFilter != null && savedFilter == filter.Result, "Save and apply preset");
        }

        foreach (var (page, title) in new[] { (SupportPage.Drawing, "Заполнение чертежа"),
            (SupportPage.Technology, AssemblyPage.PageTitle), (SupportPage.Package, "Сборка и КД") })
        {
            using var issue = new IssueDialog(page);
            var area = Choice(issue, "Раздел программы");
            Check(area.Text == title && area.Enabled, "Issue area must match the active page");
        }
        var parent = SupportTicket.Create("Прежний раздел", "Дополнение", "Описание");
        using (var followup = new IssueDialog(SupportPage.Drawing, parentTicket: parent))
        {
            var area = Choice(followup, "Раздел программы");
            Check(area.Text == parent.Area && !area.Enabled, "Supplement changed the original section");
        }

        using var frame = TestWindow(415, 550);
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var package = new AssemblyPackagePage(null, _ => { });
        tabs.TabPages.Add(package);
        frame.Controls.Add(tabs);
        frame.Show();
        package.SetAssembly(PackageExample(dir), dir);
        T Field<T>(string name) => (T)typeof(AssemblyPackagePage).GetField(name, instance)!.GetValue(package)!;
        var edit = Field<CommandButton>("settings");
        Check(edit.Visible && edit.Icon == Symbol.Pen && edit.AccessibleName.Contains("шаблон"), "Template action must read as edit");
        Choice(package, "Операция").SelectedIndex = 3;
        var empty = Field<Label>("emptyDocuments");
        var run = Field<CommandButton>("run");
        var docs = Field<List<PackageDocument>>("documents");
        var plan = Field<DesignationPlan>("copy");
        void RefreshMode() => typeof(AssemblyPackagePage).GetMethod("ShowMode", instance)!.Invoke(package, null);
        Check(!run.Enabled && empty.Visible && empty.Text.Contains("Связи с КД"), "PDF must explain the empty set");
        docs.Add(new PackageDocument("Деталь.cdw", plan.Root));
        RefreshMode();
        Check(run.Enabled && !empty.Visible, "First drawing must enable PDF");
        using (var dialog = new PackageDocumentsDialog(plan, docs) { Opacity = 0 })
        {
            dialog.Show();
            var remove = Descendants(dialog).OfType<CommandButton>().Single(b => b.Text == "Исключить");
            var grid = Descendants(dialog).OfType<DataGridView>().Single();
            Check(remove.Icon == Symbol.Exclude && !grid.EnableHeadersVisualStyles &&
                grid.ColumnHeadersDefaultCellStyle.BackColor == InterfaceStyle.Subtle, "Links exclusion and column theme");
            remove.PerformClick();
            Check(dialog.Documents.Count == 0 && dialog.AcceptButton is Button accept &&
                dialog.CancelButton is Button cancel && accept.Right <= cancel.Left, "Link editor actions");
            typeof(Form).GetMethod("ProcessDialogKey", instance)!.Invoke(dialog, new object[] { Keys.Escape });
            Check(dialog.DialogResult == DialogResult.Cancel && docs.Count == 1, "Escape modified original links");
        }
        docs.Clear();
        RefreshMode();
        Check(!run.Enabled && empty.Visible, "Removing the last drawing must disable PDF");
        Console.WriteLine("PASS: native list handles, dialog bounds, issue context, template command, PDF and cancellation.");
    }
}
