using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class ProfileDialog : Form
{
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
    private TransferSettings? pending;
    private readonly Label source = Caption("Настройки текущего окна", Small, Muted);
    private readonly CommandButton saveButton, exportSettings, exportProfile;
    private bool invalidProfile, invalidSettings, draftProfile;
    private string profileSource = "";

    internal ProfileDialog(OrganizationProfile profile, TransferSettings settings, bool managed,
        Func<IWin32Window, OrganizationProfile, TransferSettings?, bool> save, params string[] reservedFiles)
    {
        this.reservedFiles = reservedFiles;
        Configure(this, "Профиль организации", new Size(690, 655), new Size(580, 605));
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        var root = Grid(1, 5);
        root.Padding = new Padding(20, 6, 20, 6);
        InterfaceStyle.Rows(root, 50, 0, 174, 46, 48);
        Controls.Add(root);
        root.Controls.Add(Caption("Профиль организации", Title), 0, 0);

        var fields = Grid(1, 5);
        InterfaceStyle.Rows(fields, 27, 34, 34, 0, 50);
        fields.Controls.Add(Caption("Название организации", Strong), 0, 0);
        fields.Controls.Add(new InputField(company, "Название организации"), 0, 1);
        fields.Controls.Add(Caption("Фамилии для основной надписи · по одной в строке", Strong), 0, 2);
        fields.Controls.Add(names, 0, 3);
        fields.Controls.Add(Commands("профиля", () => Import(true), () => Export(true, settings), out exportProfile), 0, 4);
        root.Controls.Add(Card(fields), 0, 1);
        Display(profile);

        var options = Grid(1, 5);
        InterfaceStyle.Rows(options, 30, 25, 24, 24, 0);
        options.Controls.Add(Caption("Настройки программы", Section), 0, 0);
        options.Controls.Add(summary, 0, 1);
        summary.Text = settings.Summary;
        options.Controls.Add(Caption("Включают параметры заполнения. Профиль и пароль в файл не входят.", Small, Muted), 0, 2);
        options.Controls.Add(source, 0, 3);
        options.Controls.Add(Commands("настроек", () => Import(false), () => Export(false, settings), out exportSettings), 0, 4);
        var card = Card(options);
        card.Margin = new Padding(0, 10, 0, 0);
        root.Controls.Add(card, 0, 2);
        status.Text = managed ? "Для изменения общего справочника и правил нужен пароль администратора." :
            "Файлы профиля и настроек можно перенести на другой компьютер.";
        root.Controls.Add(status, 0, 3);
        root.Controls.Add(AdminWindows.Actions(out var ok, out var cancel, "Сохранить"), 0, 4);
        saveButton = ok;
        company.TextChanged += (_, _) => Edited();
        names.TextChanged += (_, _) => Edited();
        CancelButton = cancel;
        ok.Click += (_, _) => TryAction(() =>
        {
            if (save(this, ReadProfile(), pending)) DialogResult = DialogResult.OK;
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
        company.Text = profile.Company;
        names.Lines = profile.Developers.ToArray();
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
        // A failed second read must not let the first file be applied by mistake.
        if (profile) invalidProfile = true;
        else { invalidSettings = true; pending = null; }
        try
        {
            if (profile)
            {
                var loaded = PortableFiles.ReadProfile(path);
                Display(loaded);
                profileSource = Path.GetFileName(path);
                draftProfile = true;
                invalidProfile = false;
            }
            else
            {
                pending = PortableFiles.ReadSettings(path);
                summary.Text = pending.Summary;
                summary.ForeColor = Accent;
                SetLiveText(source, "К импорту — " + Path.GetFileName(path));
                invalidSettings = false;
            }
        }
        finally { RefreshDraft(); }
    }

    private void Edited()
    {
        draftProfile = true;
        profileSource = "";
        RefreshDraft();
    }

    private void RefreshDraft()
    {
        bool blocked = invalidProfile || invalidSettings;
        saveButton.Enabled = !blocked;
        exportSettings.Enabled = pending == null && !blocked;
        exportProfile.Enabled = !draftProfile && !blocked;
        if (invalidSettings)
        {
            summary.Text = "Импорт настроек приостановлен";
            SetLiveText(source, "Выберите исправленный файл или отмените изменения.", true);
        }
        string hint = blocked ? "Файл не прочитан. Выберите его заново или нажмите «Отмена»." :
            (profileSource.Length == 0 ? "" : "Профиль — " + profileSource + ". ") +
            "Изменения ещё не применены. Сохраните их перед экспортом.";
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
        else PortableFiles.Write(dialog.FileName, settings);
        SetLiveText(status, "Файл сохранён — " + Path.GetFileName(dialog.FileName));
    });

    private void TryAction(Action action)
    {
        try { action(); }
        catch (Exception ex) { ContentDialog.Inform(this, "Профиль организации", ex.Message); }
    }
}
