using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class MainForm : Form
{
    private readonly PreferencesStore store;
    private readonly CatalogStore catalogStore;
    private readonly DemandFrameMonitor frameMonitor;
    private Preferences preferences = new Preferences();
    private bool preferencesAvailable = true;
    private string? preferencesError;

    private readonly ComboBox author = Choice();
    private readonly OptionCheck rememberAuthor = new OptionCheck("Запомнить выбор");
    private readonly TextBox company = new TextBox { MaxLength = 256 };
    private readonly OptionCheck fillAuthor = new OptionCheck("Фамилия разработчика");
    private readonly OptionCheck fillCompany = new OptionCheck("Организация-разработчик");
    private readonly OptionCheck fillRoughness = new OptionCheck("Нанести обозначение шероховатости", toggle: true);
    private readonly ComboBox parameter = Choice();
    private readonly ComboBox value = Choice(editable: true);
    private readonly ComboBox sign = Choice();
    private readonly OptionCheck brackets = new OptionCheck("Знак в скобках");
    private readonly OptionCheck fillDemand = new OptionCheck("Вставить технические требования", toggle: true);
    private readonly ComboBox template = Choice();
    private readonly OptionCheck technicalCharacteristic = new OptionCheck("На чертеже есть техническая характеристика");
    private readonly TextBox demandPreview = new TextBox
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.None,
        BackColor = Surface, ForeColor = Ink, BorderStyle = BorderStyle.None, Font = Body,
        AccessibleName = "Предпросмотр технических требований"
    };
    private readonly Label drawingName = Caption("Подключение к КОМПАСу…", Body);
    private string? drawingPath;
    private string? connectionError;
    private readonly Label status = Caption("", Small, Muted);
    private readonly Label emptyPreview = Caption("", Body, Muted);
    private readonly RoughnessPreview symbolPreview = new RoughnessPreview { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private DemandTemplate? SelectedTemplate => template.SelectedItem as DemandTemplate;

    internal MainForm() : this(new PreferencesStore(PreferencesStore.DefaultPath), new CatalogStore(CatalogStore.DefaultPath)) { }

    internal MainForm(PreferencesStore store, CatalogStore catalogStore)
    {
        this.store = store; this.catalogStore = catalogStore;
        Configure(this, "Инструменты для КОМПАС-3D v23", new Size(1050, 780), new Size(470, 460));
        StartPosition = FormStartPosition.CenterScreen;
        frameMonitor = new DemandFrameMonitor(message => SetStatus(message, isError: true));
        FormClosed += (_, _) => { frameMonitor.Dispose(); updateLifetime.Cancel(); updateLifetime.Dispose(); };
        LoadPreferences();

        var root = Grid(1, 3);
        root.Padding = new Padding(24, 8, 24, 0);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 101));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        Controls.Add(root);
        root.Controls.Add(BuildHeader(), 0, 0);
        root.Controls.Add(new DrawingWorkspace(BuildStamp(), BuildRoughness(), BuildDemands()), 0, 1);
        root.Controls.Add(BuildFooter(), 0, 2);

        active = preferences.LastPreset ?? new FilterPreset();
        LoadCatalog();
        company.Text = preferences.Company ?? "";
        fillAuthor.Checked = author.SelectedIndex >= 0;
        fillCompany.Checked = company.TextLength > 0;
        BindToggle(fillCompany, company);
        rememberAuthor.Checked = preferences.RememberAuthor && author.SelectedIndex >= 0;
        rememberAuthor.CheckedChanged += (_, _) => SaveIdentity();
        author.SelectionChangeCommitted += (_, _) =>
        {
            fillAuthor.Checked = author.SelectedIndex >= 0;
            if (rememberAuthor.Checked) SaveIdentity();
        };
        WireRoughnessPreview();
        SetFilter(active);
        Shown += (_, _) =>
        {
            RefreshDrawing();
            Activated += RefreshAfterActivation;
            _ = CheckUpdates(false);
            if (preferencesError != null) ShowError(preferencesError);
        };
    }

    private Control BuildHeader()
    {
        var layout = Grid(3, 2);
        layout.Padding = new Padding(0, 0, 0, 14);
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 26));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        var title = Caption("Оформление чертежа", Title);
        layout.Controls.Add(title, 0, 0);
        layout.SetColumnSpan(title, 2);
        updates.Anchor = AnchorStyles.Right;
        updates.Click += async (_, _) => await CheckUpdates(true);
        layout.Controls.Add(updates, 2, 0);
        layout.Controls.Add(Caption(Glyph.Document, Icons, Muted), 0, 1);
        layout.Controls.Add(drawingName, 1, 1);
        var refresh = new CommandButton("Обновить", Glyph.Refresh) { Anchor = AnchorStyles.Right };
        refresh.Click += (_, _) => { RefreshCatalog(); RefreshDrawing(); };
        layout.Controls.Add(refresh, 2, 1);
        return layout;
    }

    private static Control Card(TableLayoutPanel content)
    {
        var surface = new SurfacePanel(Surface) { Padding = new Padding(16, 12, 16, 16) };
        surface.Controls.Add(content);
        return surface;
    }

    private static Control SectionHeader(string title, OptionCheck toggle, Font? font = null)
    {
        var row = Grid(2, 1);
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 44));
        row.Controls.Add(Caption(title, font ?? Section), 0, 0);
        row.Controls.Add(toggle, 1, 0);
        return row;
    }

    internal static void Rows(TableLayoutPanel layout, params int[] heights)
    {
        foreach (int height in heights)
            layout.RowStyles.Add(height == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
    }

    private Control BuildStamp()
    {
        var layout = Grid(1, 7);
        Rows(layout, 34, 24, 32, 28, 25, 32, 40);
        layout.Controls.Add(Caption("Основная надпись", Section), 0, 0);
        layout.Controls.Add(fillAuthor, 0, 1);
        layout.Controls.Add(new InputField(author, "Фамилия разработчика", "Выберите фамилию"), 0, 2);
        layout.Controls.Add(rememberAuthor, 0, 3);
        layout.Controls.Add(fillCompany, 0, 4);
        layout.Controls.Add(new InputField(company, "Организация-разработчик"), 0, 5);
        signatures.Anchor = AnchorStyles.Left;
        signatures.Click += (_, _) =>
        {
            using var dialog = new SignatureDialog(catalog.Developers, signers);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            signers = dialog.Values;
            ShowSignerCount();
        };
        layout.Controls.Add(signatures, 0, 6);
        return Card(layout);
    }

    private Control BuildRoughness()
    {
        var layout = Grid(1, 8);
        Rows(layout, 38, 32, 24, 32, 30, 32, 34, 0);
        layout.Controls.Add(SectionHeader("Общая шероховатость", fillRoughness), 0, 0);
        layout.Controls.Add(SectionHeader("На основе типа изделия", autoRough, Body), 0, 1);
        var fields = Grid(2, 2);
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        Rows(fields, 24, 32);
        fields.Controls.Add(Caption("Параметр", Small, Muted), 0, 0);
        fields.Controls.Add(Caption("Значение, мкм", Small, Muted), 1, 0);
        var paramField = new InputField(parameter, "Параметр шероховатости") { Margin = new Padding(0, 0, 10, 0) };
        fields.Controls.Add(paramField, 0, 1);
        fields.Controls.Add(new InputField(value, "Значение шероховатости в микрометрах"), 1, 1);
        layout.Controls.Add(fields, 0, 2);
        layout.SetRowSpan(fields, 2);
        layout.Controls.Add(Caption("Способ получения поверхности", Small, Muted), 0, 4);
        layout.Controls.Add(new InputField(sign, "Способ получения поверхности"), 0, 5);
        layout.Controls.Add(brackets, 0, 6);
        var preview = new SurfacePanel(Preview, 4) { Dock = DockStyle.Fill, Padding = new Padding(3) };
        preview.Controls.Add(symbolPreview);
        layout.Controls.Add(preview, 0, 7);
        return Card(layout);
    }

    private Control BuildDemands()
    {
        var layout = Grid(1, 8);
        Rows(layout, 38, 40, 28, 23, 34, 39, 30, 0);
        layout.Controls.Add(SectionHeader("Технические требования", fillDemand), 0, 0);
        var filter = new CommandButton("Подобрать по фильтрам") { Anchor = AnchorStyles.Left };
        filter.Click += (_, _) => ChooseFilter();
        var filterCommands = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false,
            Padding = new Padding(0, 3, 0, 0) };
        filterCommands.Controls.Add(filter); filterCommands.Controls.Add(rememberFilters);
        rememberFilters.Click += (_, _) => RememberFilters();
        layout.Controls.Add(filterCommands, 0, 1);
        layout.Controls.Add(filterSummary, 0, 2);
        layout.Controls.Add(Caption("Вариант шаблона", Small, Muted), 0, 3);
        template.DisplayMember = nameof(DemandTemplate.Name);
        layout.Controls.Add(new InputField(template, "Шаблон технических требований", "Выберите вариант"), 0, 4);
        layout.Controls.Add(technicalCharacteristic, 0, 5);
        layout.Controls.Add(Caption("Предпросмотр", Strong), 0, 6);
        var preview = new SurfacePanel(Surface, 4) { Dock = DockStyle.Fill, Padding = new Padding(14, 12, 8, 10) };
        preview.Controls.Add(demandPreview);
        demandPreview.SizeChanged += (_, _) => FitPreviewScrollbar();
        demandPreview.TextChanged += (_, _) => FitPreviewScrollbar();
        emptyPreview.TextAlign = ContentAlignment.MiddleCenter;
        preview.Controls.Add(emptyPreview);
        layout.Controls.Add(preview, 0, 7);

        template.SelectedIndexChanged += (_, _) => UpdateDemandPreview();
        template.SelectionChangeCommitted += (_, _) => CommitTemplateChoice();
        fillDemand.CheckedChanged += (_, _) => UpdateDemandPreview();
        technicalCharacteristic.CheckedChanged += (_, _) => UpdateDemandPreview();
        return Card(layout);
    }

    private Control BuildFooter()
    {
        var row = Grid(2, 1);
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        status.Margin = new Padding(0, 0, 12, 0);
        row.Controls.Add(status, 0, 0);
        var apply = new CommandButton("Применить к чертежу", Glyph.Apply, CommandStyle.Accent) { Anchor = AnchorStyles.Right };
        apply.Click += (_, _) => Apply();
        row.Controls.Add(apply, 1, 0);
        return row;
    }

    internal static ComboBox Choice(bool editable = false) => new ComboBox
    {
        DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList,
        IntegralHeight = false, MaxDropDownItems = 12, DropDownHeight = 324
    };

    private void WireRoughnessPreview()
    {
        parameter.Items.AddRange(Roughness.Parameters);
        sign.Items.AddRange(new object[]
        {
            "Способ обработки не задан", "Со снятием материала", "Без снятия материала"
        });
        parameter.SelectedIndexChanged += (_, _) =>
        {
            string input = value.Text;
            value.BeginUpdate();
            value.Items.Clear();
            value.Items.AddRange(Roughness.Values(parameter.Text));
            value.EndUpdate();
            value.Text = input;
            UpdateRoughnessPreview();
        };

        parameter.SelectedIndex = 0;
        sign.SelectedIndex = 0;
        value.Text = "6,3";
        autoRough.CheckedChanged += (_, _) => ToggleAutomaticRoughness();
        fillRoughness.CheckedChanged += (_, _) => ConfigureRoughness();
        ConfigureRoughness();
        sign.SelectedIndexChanged += (_, _) => UpdateRoughnessPreview();
        value.SelectedIndexChanged += (_, _) => UpdateRoughnessPreview();
        value.TextChanged += (_, _) => UpdateRoughnessPreview();
        brackets.CheckedChanged += (_, _) => UpdateRoughnessPreview();
        UpdateRoughnessPreview();
    }

    private void UpdateRoughnessPreview() =>
        symbolPreview.SetSymbol(autoRough.Checked && active.Filter.AutoRa == null ? "" : Roughness.PreviewText(parameter.Text, value.Text),
            (RoughnessSign)sign.SelectedIndex, brackets.Checked);

    private void LoadPreferences()
    {
        try { preferences = store.Load(); }
        catch (Exception ex)
        {
            preferencesAvailable = false;
            preferences.Templates = PreferencesStore.ReadBuiltInTemplates();
            preferencesError = "Не удалось прочитать настройки. Файл оставлен для восстановления." +
                Environment.NewLine + PreferencesStore.DefaultPath + Environment.NewLine + ex.Message;
        }
    }

    private void UpdateDemandPreview()
    {
        DemandTemplate? selected = SelectedTemplate;
        rememberFilters.Enabled = preferencesAvailable && active.Filter.Complete && selected != null;
        bool requiresFilters = selected != null && NeedsConditions(selected);
        fillDemand.Enabled = selected != null && !requiresFilters;
        if (!fillDemand.Enabled && fillDemand.Checked) fillDemand.Checked = false;
        technicalCharacteristic.Enabled = selected != null && fillDemand.Checked;
        emptyPreview.Visible = selected == null || requiresFilters;
        emptyPreview.Text = template.Items.Count == 0 ? "В каталоге нет требований для выбранных фильтров." : "Выберите вариант шаблона.";
        if (requiresFilters) emptyPreview.Text = "Выберите материал и применимые фильтры изделия.";
        demandPreview.Visible = selected != null && !requiresFilters;
        demandPreview.Text = selected == null ? "" : (technicalCharacteristic.Checked && fillDemand.Checked
            ? "Технические требования" + Environment.NewLine + Environment.NewLine : "") + selected.Preview;
    }

    private void FitPreviewScrollbar()
    {
        if (!demandPreview.IsHandleCreated || demandPreview.ClientSize.Height == 0) return;
        int lastLine = demandPreview.GetLineFromCharIndex(demandPreview.TextLength);
        bool overflow = (lastLine + 1) * demandPreview.Font.Height > demandPreview.ClientSize.Height;
        var bars = overflow ? ScrollBars.Vertical : ScrollBars.None;
        if (demandPreview.ScrollBars != bars) demandPreview.ScrollBars = bars;
    }

    private void RefreshAfterActivation(object? sender, EventArgs e)
    {
        // Windows can activate us through a synchronous cross-process message.
        // COM rejects outgoing calls until that message has returned.
        BeginInvoke(new Action(() =>
        {
            if (!Disposing && !IsDisposed) RefreshDrawing(resetStatus: false);
        }));
    }

    private void RefreshDrawing(bool resetStatus = true)
    {
        try
        {
            using var doc = KompasDrawing.Connect();
            DisplayDrawing(doc, resetStatus);
        }
        catch (Exception ex)
        {
            drawingName.Text = "Активный чертёж · нет подключения";
            drawingPath = null;
            if (resetStatus || connectionError != ex.Message)
                SetStatus(ex.Message, isError: true);
            connectionError = ex.Message;
        }
    }

    private string DisplayDrawing(KompasDrawing doc, bool resetStatus = false)
    {
        string path = doc.PathName;
        string name = doc.Name;
        if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileName(path);
        if (string.IsNullOrWhiteSpace(name)) name = "Чертёж без имени";
        string caption = "Активный чертёж · " + name;
        // Keep the last operation's result when returning to the same drawing.
        if (resetStatus || drawingPath != path || drawingName.Text != caption)
            SetStatus("Выберите данные для первого листа.");
        drawingPath = path;
        drawingName.Text = caption;
        connectionError = null;
        return name;
    }

    private void Apply()
    {
        try
        {
            var options = ReadOptions();
            using var doc = KompasDrawing.Connect();
            string name = DisplayDrawing(doc);
            if (!Confirm(name, options))
                return;

            DrawingResult result = doc.Apply(options);
            if (result.DemandFrame != null)
                frameMonitor.Watch(doc, result.DemandFrame);
            if (result.Errors.Count > 0)
                ShowResult(result);

            if (result.Completed.Count == 0)
                return;

            try
            {
                string organization = company.Text.Trim();
                if (preferencesAvailable && organization != preferences.Company)
                    SavePreferences(p => p.Company = organization);
                if (result.Errors.Count == 0)
                    SetStatus(result.Notes.Count > 0 ? string.Join(" ", result.Notes) : options.Template == null
                        ? "Изменения внесены. Сохраните чертёж в КОМПАСе."
                        : "Проверьте размещение требований на первом листе и сохраните чертёж.");
            }
            catch (Exception ex)
            {
                SetStatus("Чертёж обновлён. Не удалось запомнить поля основной надписи.", isError: true);
                ContentDialog.Inform(this, "Сохранение настроек", ex.Message);
            }
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private DrawingOptions ReadOptions()
    {
        var options = new DrawingOptions
        {
            Author = fillAuthor.Checked ? author.SelectedItem as string ?? throw new UserInputException("Выберите фамилию разработчика из справочника.") : null,
            CheckedBy = signers[0], TechnicalControl = signers[1], NormControl = signers[2], ApprovedBy = signers[3],
            Company = fillCompany.Checked ? RequiredText(company, "Укажите организацию-разработчика.") : null,
            Roughness = ReadRoughness(),
            Template = fillDemand.Checked ? SelectedTemplate : null,
            HasTechnicalCharacteristic = technicalCharacteristic.Checked
        };

        if (options.IsEmpty)
            throw new UserInputException("Выберите хотя бы один блок для заполнения.");
        return options;
    }

    private bool Confirm(string name, DrawingOptions options)
    {
        var lines = new List<string> { $"Первый лист чертежа «{name}»", "" };
        foreach (var field in options.StampFields()) lines.Add(field.Label + " · " + field.Value);
        if (options.Roughness != null)
            lines.Add("Общая шероховатость · " + options.Roughness.Text + ", " +
                sign.Text.ToLowerInvariant() + (options.Roughness.Brackets ? ", со знаком в скобках" : ""));
        if (options.Template != null)
        {
            lines.Add($"Технические требования · {options.Template.Name}");
            lines.Add("Шаблон заменит текущие технические требования, если они есть.");
        }
        return ContentDialog.Ask(this, "Применить изменения?", string.Join(Environment.NewLine, lines), "Применить");
    }

    private void ShowResult(DrawingResult result)
    {
        var lines = new List<string>();
        if (result.Completed.Count > 0)
            lines.Add("Записано: " + string.Join(", ", result.Completed) + ".");
        if (result.Errors.Count > 0)
        {
            lines.AddRange(result.Errors);
            if (result.UndoGrouped)
                lines.Add("Проверьте чертёж. Внесённые правки можно отменить в КОМПАСе командой Ctrl+Z.");
        }
        bool hasErrors = result.Errors.Count > 0;
        SetStatus(hasErrors ? "Проверьте результат применения к чертежу." : "Изменения внесены.", hasErrors);
        ContentDialog.Inform(this, "Результат заполнения чертежа", string.Join(Environment.NewLine + Environment.NewLine, lines));
    }

    private static string RequiredText(TextBox field, string message)
    {
        string text = field.Text.Trim();
        if (text.Length == 0)
        {
            field.Focus();
            throw new UserInputException(message);
        }
        return text;
    }

    private void ShowError(string message)
    {
        SetStatus(message.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? message, isError: true);
        ContentDialog.Inform(this, "Не удалось выполнить операцию", message);
    }

    private void SetStatus(string message, bool isError = false)
    {
        status.ForeColor = isError ? Error : Muted;
        status.Text = message;
    }

    private static void BindToggle(CheckBox toggle, params Control[] controls)
    {
        void Update()
        {
            foreach (Control control in controls)
                control.Enabled = toggle.Checked;
        }

        toggle.CheckedChanged += (_, _) => Update();
        Update();
    }
}
