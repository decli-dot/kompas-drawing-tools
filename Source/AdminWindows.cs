using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal static class AdminWindows
{
    internal static TableLayoutPanel Actions(out CommandButton accept, out CommandButton cancel, string caption)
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
            using var idle = new AdminIdleLock(editor, session);
            editor.ShowDialog(owner);
        }
        catch (Exception ex) { ContentDialog.Fail(owner, "Каталог администратора", ex); }
    }
}

internal sealed class PasswordDialog : Form
{
    private readonly TextBox current = new TextBox { UseSystemPasswordChar = true };
    private readonly TextBox password = new TextBox { UseSystemPasswordChar = true };
    private readonly TextBox confirm = new TextBox { UseSystemPasswordChar = true };
    internal string Password => password.Text;
    internal void Clear() { current.Clear(); password.Clear(); confirm.Clear(); }

    internal PasswordDialog(bool setup, CatalogStore.Session? change = null, CatalogStore.Session? unlock = null)
    {
        bool newPassword = setup || change != null;
        string title = change != null ? "Смена пароля администратора" : setup ? "Задать пароль администратора" :
            unlock != null ? "Редактор заблокирован" : "Вход администратора";
        Configure(this, title, new Size(480, change != null ? 345 : setup ? 285 : 186), new Size(390, 190));
        StartPosition = FormStartPosition.CenterScreen;
        MinimizeBox = MaximizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        var heights = new List<int> { 43 };
        if (change != null) heights.AddRange(new[] { 23, 33 });
        heights.AddRange(new[] { 23, 33 });
        if (newPassword) heights.AddRange(new[] { 27, 33, 30 });
        heights.Add(0);
        var root = Grid(1, heights.Count);
        root.Padding = new Padding(20, 6, 20, 6);
        Rows(root, heights.ToArray());
        Controls.Add(root);
        root.Controls.Add(Caption(title, Section), 0, 0);
        int row = 1;
        void Field(TextBox box, string label)
        {
            root.Controls.Add(Caption(label, Body), 0, row++);
            root.Controls.Add(new InputField(box, label), 0, row++);
        }
        if (change != null) Field(current, "Текущий пароль");
        Field(password, newPassword ? "Новый пароль" : "Пароль");
        if (newPassword)
        {
            Field(confirm, "Повторите пароль");
            root.Controls.Add(Caption("Не менее 12 символов. Можно использовать пробелы.", Small, Muted), 0, row++);
        }
        string action = change != null ? "Сменить пароль" : setup ? "Создать каталог" : unlock != null ? "Разблокировать" : "Войти";
        root.Controls.Add(AdminWindows.Actions(out var ok, out var cancel, action), 0, row);
        if (unlock != null)
        {
            cancel.Text = "Завершить сеанс";
            cancel.Size = cancel.GetPreferredSize(Size.Empty);
            FormClosing += (_, e) =>
            {
                if (DialogResult != DialogResult.OK && e.CloseReason == CloseReason.UserClosing &&
                    !ContentDialog.Ask(this, "Завершить сеанс?", "Несохранённые изменения будут потеряны.", "Завершить"))
                    e.Cancel = true;
            };
        }
        AcceptButton = ok; CancelButton = cancel; ActiveControl = change == null ? password : current;
        ok.Click += (_, _) =>
        {
            try
            {
                if (newPassword)
                {
                    CatalogStore.Session.ValidateNewPassword(password.Text);
                    if (password.Text != confirm.Text) throw new UserInputException("Введённые пароли не совпадают.");
                    change?.ChangePassword(current.Text, password.Text);
                }
                else if (password.Text.Length == 0) throw new UserInputException("Введите пароль.");
                unlock?.VerifyPassword(password.Text);
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex)
            {
                ContentDialog.Fail(this, title, ex);
                Clear();
                (change == null ? password : current).Focus();
            }
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            Clear();
            current.Dispose();
            confirm.Dispose();
        }
        base.Dispose(disposing);
    }
}

// Only messages on the editor's UI thread reset its timer. No global input hooks.
internal sealed class AdminIdleLock : IMessageFilter, IDisposable
{
    private readonly Form editor;
    private readonly CatalogStore.Session session;
    private readonly Stopwatch idle = Stopwatch.StartNew();
    private readonly Timer timer = new Timer { Interval = 1000 };
    private bool locked;

    internal AdminIdleLock(Form editor, CatalogStore.Session session)
    {
        this.editor = editor;
        this.session = session;
        timer.Tick += (_, _) => CheckTimeout();
        Application.AddMessageFilter(this);
        timer.Start();
    }

    public bool PreFilterMessage(ref Message m)
    {
        if (locked) return false;
        switch (m.Msg)
        {
            case 0x0100: case 0x0104: // WM_KEYDOWN, WM_SYSKEYDOWN
            case 0x0201: case 0x0204: case 0x0207: case 0x020A: case 0x020E: // mouse clicks and wheels
                if (CheckTimeout()) return true; // Discard the event that woke the expired session.
                idle.Restart();
                break;
        }
        return false;
    }

    private bool CheckTimeout()
    {
        if (locked || !editor.Visible || idle.Elapsed < TimeSpan.FromMinutes(15)) return false;
        RequirePassword();
        return true;
    }

    private static IEnumerable<Form> Windows(Form root)
    {
        yield return root;
        foreach (var child in root.OwnedForms.Where(f => f.Visible))
            foreach (var window in Windows(child)) yield return window;
    }

    internal void RequirePassword()
    {
        locked = true;
        timer.Stop();
        var windows = Windows(editor).Select(f => new { Form = f, f.Opacity }).ToArray();
        foreach (var window in windows) window.Form.Opacity = 0;
        using var dialog = new PasswordDialog(false, unlock: session);
        if (dialog.ShowDialog(windows.Last().Form) != DialogResult.OK)
        {
            // The user explicitly confirmed discarding drafts in the lock dialog.
            foreach (var window in windows.Reverse()) window.Form.Dispose();
            return;
        }
        foreach (var window in windows) window.Form.Opacity = window.Opacity;
        idle.Restart();
        locked = false;
        timer.Start();
    }

    public void Dispose()
    {
        Application.RemoveMessageFilter(this);
        timer.Dispose();
    }
}

internal sealed class CatalogEditor : Form
{
    private readonly ListBox templates = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false,
        BorderStyle = BorderStyle.FixedSingle, BackColor = Surface, ForeColor = Ink, AccessibleName = "Шаблоны каталога" };
    private readonly TextBox people = new TextBox { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical,
        BackColor = Input, ForeColor = Ink, AccessibleName = "Справочник фамилий", BorderStyle = BorderStyle.FixedSingle };
    private readonly TextBox folder = new TextBox();
    private bool peopleConflict, folderConflict;
    private readonly CatalogStore.Session session;

    internal CatalogEditor(CatalogStore.Session session)
    {
        this.session = session;
        Configure(this, "Администратор · каталог ТТ", new Size(910, 620), new Size(680, 490));
        StartPosition = FormStartPosition.CenterScreen;
        var grid = Grid(2, 7); grid.Padding = new Padding(20, 8, 20, 10);
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65)); grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        Rows(grid, 52, 30, 0, 51, 26, 42, 46); Controls.Add(grid);
        ThemeScrollBar(templates);
        ThemeScrollBar(people);
        var title = DialogLayout.Heading("Каталог технических требований", Symbol.Requirements, Blue);
        grid.Controls.Add(title, 0, 0);
        var builder = new CommandButton("Фильтры и правила…", style: CommandStyle.Accent) { Anchor = AnchorStyles.Right };
        builder.Click += (_, _) =>
        {
            using var editor = new BuilderEditor(session);
            editor.ShowDialog(this);
        };
        grid.Controls.Add(builder, 1, 0);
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
            if (templates.SelectedItem is DemandTemplate t && ContentDialog.Ask(this,"Удалить шаблон?",
                "Шаблон будет удалён из каталога технических требований.","Удалить",
                new DialogSubject(t.Name,"Каталог ТТ",Symbol.Requirements)))
                Commit(session.Data.Templates.Where(i => i != t).ToList(), null, false);
        };
        save.Click += (_, _) =>
        {
            if (peopleConflict && !ContentDialog.Ask(this, "Заменить фамилии?",
                "Список фамилий изменён в другом сеансе. Заменить его вашим списком?", "Заменить")) return;
            Commit(session.Data.Templates, templates.SelectedItem as DemandTemplate, true);
            save.Enabled = !people.Lines.SequenceEqual(session.Data.Developers);
            if (!save.Enabled) peopleConflict = false;
        };
        var pathLabel = Caption("Папка обновлений с ручной проверкой SHA-256 · оставьте пустой для автообновлений с GitHub", Small, Muted);
        grid.Controls.Add(pathLabel, 0, 4); grid.SetColumnSpan(pathLabel, 2);
        folder.Text = session.Data.UpdateFolder ?? "";
        var pathField = new InputField(folder, "Папка обновлений") { Margin = new Padding(0, 2, 12, 5) };
        grid.Controls.Add(pathField, 0, 5);
        var saveFolder = new CommandButton("Сохранить источник") { Anchor = AnchorStyles.Right };
        grid.Controls.Add(saveFolder, 1, 5);
        saveFolder.Enabled = false;
        folder.TextChanged += (_, _) => saveFolder.Enabled = folder.Text.Trim() != (session.Data.UpdateFolder ?? "");
        saveFolder.Click += (_, _) =>
        {
            if (folderConflict && !ContentDialog.Ask(this, "Заменить источник?",
                "Источник обновлений изменён в другом сеансе. Заменить его вашим значением?", "Заменить")) return;
            try
            {
                session.SetUpdateFolder(folder.Text);
                folder.Text = session.Data.UpdateFolder ?? "";
                saveFolder.Enabled = folderConflict = false;
            }
            catch (Exception ex) { ContentDialog.Fail(this, "Источник обновлений", ex); }
        };
        people.TextChanged += (_, _) => save.Enabled = !people.Lines.SequenceEqual(session.Data.Developers);
        save.Enabled = false;
        var change = new CommandButton("Сменить пароль…") { Anchor = AnchorStyles.Right };
        grid.Controls.Add(Caption("Блокировка после 15 минут бездействия", Small, Muted), 0, 6);
        grid.Controls.Add(change, 1, 6);
        change.Click += (_, _) =>
        {
            using var dialog = new PasswordDialog(false, change: session);
            if (dialog.ShowDialog(this) == DialogResult.OK)
                ContentDialog.Inform(this, "Пароль изменён", "При следующем входе используйте новый пароль.");
        };
        FormClosing += (_, args) =>
        {
            if ((save.Enabled || saveFolder.Enabled) && !ContentDialog.Ask(this, "Закрыть каталог?", "В редакторе есть несохранённые изменения.", "Закрыть"))
                args.Cancel = true;
        };
    }

    private void Edit(DemandTemplate? source)
    {
        using var editor = new TemplateDialog(source, session.Data.Templates, result => SaveTemplate(source, result));
        editor.ShowDialog(this);
    }

    internal void SaveTemplate(DemandTemplate? source, DemandTemplate result)
    {
        var before = session.Data;
        bool SameName(string left, string right) => string.Equals(left, right, StringComparison.CurrentCultureIgnoreCase);
        var original = source == null ? null : before.Templates.FirstOrDefault(t => SameName(t.Name, source.Name));
        if (source != null && (original == null || !PortableFiles.Equal(original, source)))
        {
            if (SameName(result.Name, source.Name))
                throw new UserInputException("Шаблон изменён или удалён в другом сеансе. Дайте своей копии другое название.");
            original = null; // The other author's revision must survive Save As.
        }
        var next = before.Templates.Where(t => t != original).ToList();
        if (next.Any(t => SameName(t.Name, result.Name)))
            throw new UserInputException("Шаблон с таким названием уже есть.");
        next.Add(result);
        try { session.Save(next, before.Developers); }
        catch (UserInputException)
        {
            session.Reload();
            if (session.Data.Revision == before.Revision) throw;
            if (people.Lines.SequenceEqual(before.Developers)) people.Lines = session.Data.Developers.ToArray();
            else peopleConflict |= !before.Developers.SequenceEqual(session.Data.Developers);
            if (folder.Text.Trim() == (before.UpdateFolder ?? "")) folder.Text = session.Data.UpdateFolder ?? "";
            else folderConflict |= before.UpdateFolder != session.Data.UpdateFolder;
            Reload(null);
            throw new UserInputException("Каталог изменён в другом сеансе и перечитан. Повторите сохранение своего шаблона.");
        }
        Reload(result);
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
        catch (Exception ex) { ContentDialog.Fail(this, "Сохранение каталога", ex); }
    }

    private void Reload(DemandTemplate? selection)
    {
        templates.Items.Clear();
        templates.Items.AddRange(session.Data.Templates.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToArray());
        templates.SelectedItem = selection;
    }
}
