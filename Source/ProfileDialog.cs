using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// Keep the unsaved text independent of either file. It may not pass validation yet.
internal sealed class ProfileImportDraft
{
    internal string Company = "", Names = "";
    internal TransferSettings? Settings { get; private set; }
    internal string ProfileSource { get; private set; } = "";
    internal string SettingsSource { get; private set; } = "";
    private bool invalidProfile;
    internal bool InvalidSettings { get; private set; }
    internal bool Blocked => invalidProfile || InvalidSettings;
    internal bool HasImport => Blocked || ProfileSource != "" || Settings != null;

    internal OrganizationProfile? Load(bool profile, string path)
    {
        if (profile)
        {
            invalidProfile = true;
            var loaded = PortableFiles.ReadProfile(path);
            ProfileSource = Path.GetFileName(path);
            invalidProfile = false;
            return loaded;
        }
        InvalidSettings = true;
        Settings = null;
        Settings = PortableFiles.ReadSettings(path);
        SettingsSource = Path.GetFileName(path);
        InvalidSettings = false;
        return null;
    }

    internal void Cancel()
    {
        invalidProfile = InvalidSettings = false;
        ProfileSource = SettingsSource = "";
        Settings = null;
    }
}

internal sealed class ProfileDialog : Form
{
    internal static bool ConfirmRecovery(PreferencesStore.ImportConflict conflict)
    {
        using var dialog = new ContentDialog("Импорт прерван",
            "Каталог или личные настройки изменились. Оставить текущие файлы и сохранить обе версии настроек " +
            "в отдельной папке Backups?\r\n\r\nОбщий каталог останется без изменений. При отмене журнал останется " +
            "на месте, а сохранение настроек будет недоступно до следующего запуска.",
            "Оставить текущие", details: "Ревизия импорта · " + conflict.Expected +
                "\r\nТекущая ревизия · " + conflict.Revision + "\r\nПапка копий · " + conflict.Backup +
                "\r\ncurrent.json — текущие настройки, если файл существует.\r\nimported.json — версия из журнала.");
        return dialog.ShowDialog() == DialogResult.OK;
    }

    private readonly TextBox company = new TextBox { MaxLength = 256 };
    private readonly TextBox names = new TextBox
    {
        Multiline = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle,
        BackColor = Input, ForeColor = Ink, Dock = DockStyle.Fill, Margin = Padding.Empty,
        AccessibleName = "Фамилии для основной надписи"
    };
    private readonly Label summary = Caption("", Body);
    private readonly Label status = Caption("", Small, Muted);
    private readonly string[] reservedFiles;
    private readonly TransferSettings original;
    private readonly ProfileImportDraft draft = new();
    private readonly OptionCheck production = new("Переносить параметры производства") { Checked = true };
    private readonly CommandButton cancelImport = new("Отменить импорт", style: CommandStyle.Quiet)
        { Anchor = AnchorStyles.Left, Visible = false };
    private readonly Label source = Caption("Настройки текущего окна", Small, Muted);
    private readonly CommandButton saveButton, exportSettings, exportProfile;
    private bool displaying, edited, includeProduction = true;

    internal ProfileDialog(OrganizationProfile profile, TransferSettings settings, bool managed,
        Func<IWin32Window, OrganizationProfile, TransferSettings?, bool> save, params string[] reservedFiles)
    {
        this.reservedFiles = reservedFiles;
        original = settings;
        ThemeScrollBar(names);
        Configure(this, "Профиль организации", new Size(690, 690), new Size(580, 620));
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        var root = Grid(1, 5);
        root.Padding = new Padding(20, 6, 20, 6);
        InterfaceStyle.Rows(root, 50, 0, 206, 46, 48);
        Controls.Add(root);
        root.Controls.Add(Caption("Профиль организации", Title), 0, 0);

        var fields = Grid(1, 5);
        InterfaceStyle.Rows(fields, 27, 34, 34, 0, 50);
        fields.Controls.Add(Caption("Название организации", Strong), 0, 0);
        fields.Controls.Add(new InputField(company, "Название организации"), 0, 1);
        var directory=Grid(2,1);
        directory.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        FixedLastColumn(directory,190);
        var count=Caption("",Small,Muted);
        count.TextAlign=ContentAlignment.MiddleRight;
        void CountNames()
        {
            var rows=names.Lines.Select(s=>s.Trim()).Where(s=>s.Length!=0).ToArray();
            int unique=rows.Distinct(StringComparer.CurrentCultureIgnoreCase).Count();
            count.Text=unique==0 ? "По одной в строке" : "Фамилий "+unique+
                (unique<rows.Length ? " · повторов "+(rows.Length-unique) : "");
        }
        names.TextChanged+=(_,_)=>CountNames();
        CountNames();
        directory.Controls.Add(Caption("Фамилии для основной надписи",Strong),0,0);
        directory.Controls.Add(count,1,0);
        fields.Controls.Add(directory,0,2);
        fields.Controls.Add(names, 0, 3);
        fields.Controls.Add(Commands("профиля", () => Import(true), () => Export(true, settings), out exportProfile), 0, 4);
        root.Controls.Add(Card(fields), 0, 1);
        Display(profile);
        draft.Company = company.Text;
        draft.Names = names.Text;

        var options = Grid(1, 6);
        InterfaceStyle.Rows(options, 30, 25, 24, 32, 24, 0);
        options.Controls.Add(Caption("Настройки программы", Section), 0, 0);
        options.Controls.Add(summary, 0, 1);
        summary.Text = settings.Summary;
        options.Controls.Add(Caption("Включены параметры заполнения. Профиль, пароли и пути исключены.", Small, Muted), 0, 2);
        options.Controls.Add(production, 0, 3);
        options.Controls.Add(source, 0, 4);
        options.Controls.Add(Commands("настроек", () => Import(false), () => Export(false, settings), out exportSettings), 0, 5);
        var card = Card(options);
        card.Margin = new Padding(0, 10, 0, 0);
        root.Controls.Add(card, 0, 2);
        status.Text = managed ? "Для изменения общего справочника и правил нужен пароль администратора." :
            "Файлы профиля и настроек можно перенести на другой компьютер.";
        root.Controls.Add(status, 0, 3);
        var actions = AdminWindows.Actions(out var ok, out var cancel, "Сохранить");
        actions.Controls.Add(cancelImport, 0, 0);
        root.Controls.Add(actions, 0, 4);
        saveButton = ok;
        company.TextChanged += (_, _) => Edited(company);
        names.TextChanged += (_, _) => Edited(names);
        cancelImport.Click += (_, _) => CancelImport();
        production.CheckedChanged += (_, _) =>
        {
            if (production.Enabled) includeProduction = production.Checked;
            ShowGroups();
        };
        ShowGroups();
        CancelButton = cancel;
        ok.Click += (_, _) => TryAction(() =>
        {
            if (!draft.Blocked && save(this, ReadProfile(), Selection(draft.Settings))) DialogResult = DialogResult.OK;
        });
    }

    private static SurfacePanel Card(Control content)
    {
        var panel = new SurfacePanel(Surface) { Dock = DockStyle.Fill, Padding = new Padding(16, 8, 16, 8) };
        panel.Controls.Add(content);
        return panel;
    }

    private static Control Commands(string section, Action import, Action export, out CommandButton write)
    {
        var row = new FlowLayoutPanel { WrapContents = false, Dock = DockStyle.Fill, Margin = Padding.Empty,
            Padding = new Padding(0, 6, 0, 0) };
        var read = new CommandButton("Импорт " + section + "…") { Margin = new Padding(0, 0, 10, 0) };
        write = new CommandButton("Экспорт " + section + "…");
        read.Click += (_, _) => import();
        write.Click += (_, _) => export();
        row.Controls.Add(read);
        row.Controls.Add(write);
        return row;
    }

    private void Display(OrganizationProfile profile)
    {
        displaying = true;
        try
        {
            company.Text = profile.Company;
            names.Lines = profile.Developers.ToArray();
        }
        finally { displaying = false; }
    }

    private OrganizationProfile ReadProfile()
    {
        var p = new OrganizationProfile { Company = company.Text,
            Developers = names.Lines.Select(s => s.Trim()).Where(s => s.Length > 0).ToList() };
        p.Validate();
        return p;
    }

    private static string Filter(bool profile) => (profile
        ? "Профиль организации (*.profile.json)|*.profile.json"
        : "Настройки программы (*.settings.json)|*.settings.json") + "|Файлы JSON (*.json)|*.json";

    private void Import(bool profile) => TryAction(() =>
    {
        using var dialog = new OpenFileDialog { Title = profile ? "Импорт профиля" : "Импорт настроек",
            Filter = Filter(profile), CheckFileExists = true, RestoreDirectory = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        LoadFile(profile, dialog.FileName);
    });

    internal void LoadFile(bool profile, string path)
    {
        try
        {
            if (draft.Load(profile, path) is { } loaded) Display(loaded);
        }
        finally { RefreshDraft(); }
    }

    private void CancelImport()
    {
        draft.Cancel();
        displaying = true;
        try
        {
            company.Text = draft.Company;
            names.Text = draft.Names;
        }
        finally { displaying = false; }
        RefreshDraft();
        SetLiveText(status, edited ? "Импорт отменён. Ручные изменения сохранены в окне." : "Импорт отменён.");
    }

    private void Edited(TextBox field)
    {
        if (displaying) return;
        if (field == company) draft.Company = field.Text;
        else draft.Names = field.Text;
        edited = true;
        RefreshDraft();
    }

    private TransferSettings? Selection(TransferSettings? settings) =>
        production.Checked ? settings : settings?.WithProduction(null);

    private void ShowGroups()
    {
        var settings = draft.Settings ?? original;
        var group = settings.Production;
        summary.ForeColor = draft.Settings == null ? Ink : Accent;
        summary.Text = draft.InvalidSettings ? "Импорт настроек приостановлен" : settings.Summary;
        production.Enabled = group != null && !draft.InvalidSettings;
        production.Checked = production.Enabled && includeProduction;
        production.Text = group == null ? "В файле нет параметров производства" :
            "Производство · имена, папки, сокращения и раскрой";
        production.AccessibleName = production.Text;
        if (draft.InvalidSettings)
            SetLiveText(source, "Выберите исправленный файл или нажмите «Отменить импорт».", true);
        else
        {
            string label = draft.Settings == null ? "Экспорт" : "Импорт";
            string value = group != null && production.Checked ? group.Sizes : "без параметров производства";
            SetLiveText(source, $"{label} · {value}");
        }
    }

    private void RefreshDraft()
    {
        bool blocked = draft.Blocked;
        saveButton.Enabled = !blocked;
        cancelImport.Visible = draft.HasImport;
        exportSettings.Enabled = draft.Settings == null && !blocked;
        exportProfile.Enabled = !edited && draft.ProfileSource == "" && !blocked;
        ShowGroups();
        string hint = blocked ? "Файл не прочитан. Выберите его заново или нажмите «Отменить импорт»." :
            "Изменения ещё не применены." +
            (draft.ProfileSource == "" ? "" : " Профиль — " + draft.ProfileSource + ".") +
            (draft.Settings == null ? "" : " Настройки — " + draft.SettingsSource + ".");
        SetLiveText(status, hint, blocked);
    }

    private void Export(bool profile, TransferSettings settings) => TryAction(() =>
    {
        using var dialog = new SaveFileDialog { Title = profile ? "Экспорт профиля" : "Экспорт настроек",
            Filter = Filter(profile), FileName = profile ? PortableFiles.ProfileName : PortableFiles.SettingsName,
            DefaultExt = profile ? "profile.json" : "settings.json", SupportMultiDottedExtensions = true,
            AddExtension = true, OverwritePrompt = true, RestoreDirectory = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (reservedFiles.Any(f => Path.GetFullPath(f).Equals(dialog.FileName, StringComparison.OrdinalIgnoreCase)))
            throw new UserInputException("Выберите отдельный файл для обмена. Рабочие настройки и каталог защищены от перезаписи.");
        if (profile) PortableFiles.Write(dialog.FileName, ReadProfile());
        else PortableFiles.Write(dialog.FileName, Selection(settings)!);
        SetLiveText(status, "Файл сохранён — " + Path.GetFileName(dialog.FileName));
    });

    private void TryAction(Action action)
    {
        try { action(); }
        catch (Exception ex) { ContentDialog.Fail(this, "Профиль организации", ex); }
    }
}
