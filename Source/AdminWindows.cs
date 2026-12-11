using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal static class AdminWindows
{
    internal static Control Actions(out CommandButton accept, out CommandButton cancel, string caption)
    {
        var row = Grid(3, 1);
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        accept = new CommandButton(caption, style: CommandStyle.Accent) { Anchor = AnchorStyles.Right };
        cancel = new CommandButton("Отмена") { DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Right, Margin = new Padding(8, 0, 0, 0) };
        row.Controls.Add(accept, 1, 0); row.Controls.Add(cancel, 2, 0);
        return row;
    }

    internal static void Open(IWin32Window? owner, CatalogStore store, Func<CatalogData> seed, bool allowSetup)
    {
        try
        {
            bool setup = store.Read() == null;
            if (setup && !allowSetup) return;
            using var prompt = new PasswordDialog(setup);
            if (prompt.ShowDialog(owner) != DialogResult.OK) return;
            using var session = setup ? CatalogStore.Session.Create(store, seed(), prompt.Password) :
                CatalogStore.Session.Open(store, prompt.Password);
            prompt.Clear();
            using var editor = new CatalogEditor(session);
            editor.ShowDialog(owner);
        }
        catch (Exception ex) { ContentDialog.Inform(owner, "Каталог администратора", ex.Message); }
    }
}

internal sealed class PasswordDialog : Form
{
    private readonly TextBox password = new TextBox { UseSystemPasswordChar = true };
    private readonly TextBox confirm = new TextBox { UseSystemPasswordChar = true };
    internal string Password => password.Text;
    internal void Clear() { password.Clear(); confirm.Clear(); }

    internal PasswordDialog(bool setup)
    {
        string title = setup ? "Задать пароль администратора" : "Вход администратора";
        Configure(this, title, new Size(465, setup ? 252 : 186), new Size(390, 190));
        StartPosition = FormStartPosition.CenterScreen;
        MinimizeBox = MaximizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        var root = Grid(1, setup ? 6 : 4);
        root.Padding = new Padding(20, 6, 20, 6);
        MainForm.Rows(root, setup ? new[] { 43, 23, 33, 27, 33, 0 } : new[] { 43, 23, 33, 0 });
        Controls.Add(root);
        root.Controls.Add(Caption(title, Section), 0, 0);
        root.Controls.Add(Caption("Пароль", Body), 0, 1);
        root.Controls.Add(new InputField(password, "Пароль"), 0, 2);
        if (setup)
        {
            root.Controls.Add(Caption("Повторите пароль", Body), 0, 3);
            root.Controls.Add(new InputField(confirm, "Повторите пароль"), 0, 4);
        }
        root.Controls.Add(AdminWindows.Actions(out var ok, out var cancel, setup ? "Создать каталог" : "Войти"), 0, root.RowCount - 1);
        AcceptButton = ok; CancelButton = cancel; ActiveControl = password;
        ok.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(password.Text) || setup && password.Text != confirm.Text)
            { ContentDialog.Inform(this, title, setup ? "Введите одинаковый непустой пароль в обоих полях." : "Введите пароль."); return; }
            DialogResult = DialogResult.OK;
        };
    }
}

internal sealed class CatalogEditor : Form
{
    private readonly ListBox templates = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false,
        BorderStyle = BorderStyle.FixedSingle, BackColor = Surface, ForeColor = Ink, AccessibleName = "Шаблоны каталога" };
    private readonly TextBox people = new TextBox { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical,
        BackColor = Input, ForeColor = Ink, AccessibleName = "Справочник фамилий", BorderStyle = BorderStyle.FixedSingle };
    private readonly CatalogStore.Session session;

    internal CatalogEditor(CatalogStore.Session session)
    {
        this.session = session;
        Configure(this, "Администратор · каталог ТТ", new Size(910, 575), new Size(620, 460));
        StartPosition = FormStartPosition.CenterScreen;
        var grid = Grid(2, 6); grid.Padding = new Padding(20, 8, 20, 10);
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65)); grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        MainForm.Rows(grid, 52, 30, 0, 51, 26, 42); Controls.Add(grid);
        var title = Caption("Каталог технических требований", Title);
        grid.Controls.Add(title, 0, 0); grid.SetColumnSpan(title, 2);
        grid.Controls.Add(Caption("Шаблоны ТТ", Strong), 0, 1);
        grid.Controls.Add(Caption("Фамилии · по одной в строке", Strong), 1, 1);
        templates.Margin = new Padding(0, 0, 14, 0); templates.DisplayMember = nameof(DemandTemplate.Name);
        templates.HorizontalScrollbar = true;
        grid.Controls.Add(templates, 0, 2); grid.Controls.Add(people, 1, 2);
        people.Lines = session.Data.Developers.ToArray();
        Reload(null);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty, Padding = new Padding(0, 10, 0, 0) };
        var add = new CommandButton("Создать", Glyph.Add, CommandStyle.Quiet);
        var edit = new CommandButton("Изменить", Glyph.Edit, CommandStyle.Quiet);
        var remove = new CommandButton("Удалить", Glyph.Delete, CommandStyle.Quiet);
        bar.Controls.AddRange(new Control[] { add, edit, remove }); grid.Controls.Add(bar, 0, 3);
        var save = new CommandButton("Сохранить фамилии", style: CommandStyle.Accent) { Anchor = AnchorStyles.Right };
        grid.Controls.Add(save, 1, 3);
        add.Click += (_, _) => Edit(null);
        edit.Click += (_, _) => { if (templates.SelectedItem is DemandTemplate t) Edit(t); };
        templates.DoubleClick += (_, _) => edit.PerformClick();
        remove.Click += (_, _) =>
        {
            if (templates.SelectedItem is DemandTemplate t && ContentDialog.Ask(this, "Удалить шаблон?", t.Name, "Удалить"))
                Commit(session.Data.Templates.Where(i => i != t).ToList(), null, false);
        };
        save.Click += (_, _) =>
        {
            Commit(session.Data.Templates, templates.SelectedItem as DemandTemplate, true);
            save.Enabled = !people.Lines.SequenceEqual(session.Data.Developers);
        };
        var pathLabel = Caption("Папка обновлений · оставьте пустой для загрузки через интернет", Small, Muted);
        grid.Controls.Add(pathLabel, 0, 4); grid.SetColumnSpan(pathLabel, 2);
        var folder = new TextBox { Text = session.Data.UpdateFolder ?? "" };
        var pathField = new InputField(folder, "Папка обновлений") { Margin = new Padding(0, 2, 12, 5) };
        grid.Controls.Add(pathField, 0, 5);
        var saveFolder = new CommandButton("Сохранить источник") { Anchor = AnchorStyles.Right };
        grid.Controls.Add(saveFolder, 1, 5);
        saveFolder.Enabled = false;
        folder.TextChanged += (_, _) => saveFolder.Enabled = folder.Text.Trim() != (session.Data.UpdateFolder ?? "");
        saveFolder.Click += (_, _) =>
        {
            try { session.SetUpdateFolder(folder.Text); folder.Text = session.Data.UpdateFolder ?? ""; saveFolder.Enabled = false; }
            catch (Exception ex) { ContentDialog.Inform(this, "Источник обновлений", ex.Message); }
        };
        people.TextChanged += (_, _) => save.Enabled = !people.Lines.SequenceEqual(session.Data.Developers);
        save.Enabled = false;
        FormClosing += (_, args) =>
        {
            if ((save.Enabled || saveFolder.Enabled) && !ContentDialog.Ask(this, "Закрыть каталог?", "В редакторе есть несохранённые изменения.", "Закрыть"))
                args.Cancel = true;
        };
    }

    private void Edit(DemandTemplate? source)
    {
        using var editor = new TemplateDialog(source, session.Data.Templates);
        if (editor.ShowDialog(this) != DialogResult.OK) return;
        var next = session.Data.Templates.Where(t => t != source).ToList();
        next.Add(editor.Result!);
        Commit(next, editor.Result, false);
    }

    private void Commit(List<DemandTemplate> next, DemandTemplate? selection, bool savePeople)
    {
        try
        {
            var names = savePeople ? people.Lines.Select(s => s.Trim()).Where(s => s.Length > 0)
                .Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase).ToList()
                : session.Data.Developers;
            session.Save(next, names);
            if (savePeople) people.Lines = names.ToArray();
            Reload(selection);
        }
        catch (Exception ex) { ContentDialog.Inform(this, "Сохранение каталога", ex.Message); }
    }

    private void Reload(DemandTemplate? selection)
    {
        templates.Items.Clear();
        templates.Items.AddRange(session.Data.Templates.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToArray());
        templates.SelectedItem = selection;
    }
}
