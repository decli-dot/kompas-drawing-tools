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
    private readonly WorkspaceTabs tabs = new WorkspaceTabs();
    private readonly TabPage drawingPage;
    private Preferences preferences = new Preferences();
    private bool preferencesAvailable = true;
    private string? preferencesError;

    private readonly ComboBox author = Choice();
    private readonly Label authorHint = Caption("Добавьте фамилии в «Профиле организации»", Small, Muted);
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
    private const string ReadyTitle = "Готовые варианты технических требований";
    private readonly OptionCheck technicalCharacteristic = new OptionCheck("На чертеже есть техническая характеристика");
    private readonly DemandPreviewBox demandPreview = new DemandPreviewBox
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
    private const string AutomaticHint = "Выберите тип детали в конструкторе ТТ или отключите автоматический выбор и задайте шероховатость вручную.";
    private readonly Label roughnessHint = Caption(AutomaticHint, Small, Error);
    private readonly RoughnessPreview symbolPreview = new RoughnessPreview { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private DemandTemplate? SelectedTemplate => (template.SelectedItem as ReadyVariant)?.Template;

    internal MainForm() : this(new PreferencesStore(PreferencesStore.DefaultPath), new CatalogStore(CatalogStore.DefaultPath))
    {
        Shown += (_, _) => ScheduleUpdates();
    }

    internal MainForm(PreferencesStore store, CatalogStore catalogStore)
    {
        this.store = store; this.catalogStore = catalogStore;
        Configure(this, Program.ProductName + " · КОМПАС-3D v23", new Size(1050, 780), new Size(470, 590));
        StartPosition = FormStartPosition.CenterScreen;
        frameMonitor = new DemandFrameMonitor(message => SetStatus(message, isError: true));
        FormClosed += (_, _) => frameMonitor.Dispose();
        LoadPreferences();

        drawingPage = BuildDrawingPage();
        tabs.TabPages.Add(drawingPage);
        var assemblyPage = new AssemblyPage(preferences.PreviewWidth, store.Folder, preferences.LayoutAutosave ?? true,
            preferences);
        void SaveView(Action<Preferences> change)
        {
            if (!preferencesAvailable) return;
            try { SavePreferences(change); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                assemblyPage.ShowViewSaveError(ex.Message);
            }
            catch (Exception ex) { ShowError(ex.Message); }
        }
        assemblyPage.ViewChanged += () => SaveView(assemblyPage.SaveView);
        assemblyPage.ProductionPreferencesChanged += SavePreferences;
        assemblyPage.PreviewWidthChanged += width =>
        {
            if (preferences.PreviewWidth != width) SaveView(p => p.PreviewWidth = width);
        };
        tabs.TabPages.Add(assemblyPage);
        var package = new AssemblyPackagePage(preferences.Designations,
            list => SavePreferences(p => p.Designations = list));
        tabs.TabPages.Add(package);
        tabs.Deselecting += (_, e) =>
        {
            if (assemblyPage.Busy || package.Busy) e.Cancel = true;
        };
        tabs.Selecting += (_, e) =>
        {
            if (e.TabPage != assemblyPage && assemblyPage.Measuring)
            {
                e.Cancel = true;
                var target = e.TabPage;
                assemblyPage.PauseMeasurement(() => tabs.SelectedTab = target);
            }
        };
        FormClosing += (_, e) =>
        {
            if (package.Busy && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                if (!installOnClose) package.Cancel();
            }
            else if ((assemblyPage.Busy || assemblyPage.Measuring) && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                if (!installOnClose) assemblyPage.CancelAndClose();
            }
            else if (!e.Cancel && e.CloseReason == CloseReason.UserClosing && !assemblyPage.CanClose())
                e.Cancel = true;
        };
        var root = new Panel { Dock = DockStyle.Fill, Padding = new Padding(20, 6, 20, 0) };
        var about = new CommandButton("О программе", style: CommandStyle.Quiet)
            { Name = "about", CompactGlyph = "", IconColor = Blue, AccessibleName = "О программе и связь с автором" };
        var hints = new ToolTip();
        BindUpdates(about, hints);
        Disposed += (_, _) => hints.Dispose();
        about.Click += (_, _) => ShowAbout();
        root.Controls.Add(about);
        root.Controls.Add(tabs);
        void PlaceAbout()
        {
            if (!tabs.IsHandleCreated || tabs.TabCount == 0) return;
            int header = tabs.DisplayRectangle.Top;
            int lastTab = tabs.Left + tabs.GetTabRect(tabs.TabCount - 1).Right;
            int available = root.DisplayRectangle.Right - lastTab - this.Dp(6);
            int aboutWidth = about.GetPreferredSize(Size.Empty).Width;
            if (aboutWidth > available) aboutWidth = this.Dp(36);
            int height = this.Dp(34);
            int top = root.Padding.Top + (header - height) / 2;
            about.SetBounds(root.DisplayRectangle.Right - aboutWidth, top, aboutWidth, height);
        }
        // The parent may lay out before the native tab control has fitted its new captions.
        root.Layout += (_, _) => PlaceAbout();
        tabs.TabsFitted += PlaceAbout;
        Controls.Add(root);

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
        RestoreVariant();
        Shown += (_, _) =>
        {
            FitPreviewScrollbar();
            if (tabs.SelectedTab == drawingPage) RefreshDrawing();
            tabs.SelectedIndexChanged += (_, _) =>
            {
                if (tabs.SelectedTab == drawingPage) RefreshDrawing(resetStatus: false);
                if (tabs.SelectedTab == assemblyPage) assemblyPage.ShowComposition();
            };
            Activated += RefreshAfterActivation;
            if (preferencesError != null) ShowError(preferencesError);
        };
    }

    private void ShowAbout()
    {
        if (!Enabled || IsDisposed || Disposing) return;
        var page=tabs.SelectedTab as AssemblyPage;
        var package = tabs.SelectedTab as AssemblyPackagePage;
        Func<AssemblyAnalysis>? analysis = page is { Busy:false } ? page.Analyze :
            package is { Busy:false } ? package.Analyze : null;
        var context = package != null ? SupportPage.Package : page != null ? SupportPage.Technology : SupportPage.Drawing;
        using var dialog = new AboutDialog(context, analysis, updateSession);
        if (dialog.ShowDialog(this) != DialogResult.OK || !updateSession.Ready) return;
        var assembly = (AssemblyPage)tabs.TabPages[1];
        if (assembly.Busy || assembly.Measuring || ((AssemblyPackagePage)tabs.TabPages[2]).Busy)
        {
            ContentDialog.Inform(this, "Обновление готово",
                "Дождитесь завершения операции со сборкой. После этого выберите установку в окне «О программе».");
            return;
        }
        installOnClose = true;
        try { Close(); }
        finally { installOnClose = false; }
    }

    private TabPage BuildDrawingPage()
    {
        var page = new TabPage("Заполнение чертежа")
        {
            Name = "drawing", BackColor = Canvas, Font = Body, Padding = Padding.Empty
        };
        var layout = Grid(1, 3);
        Rows(layout, 56, 0, 60);
        layout.SizeChanged += (_, _) =>
        {
            int height = this.Dp(layout.ClientSize.Width < this.Dp(660) ? 94 : 60);
            if (layout.RowStyles[2].Height != height) layout.RowStyles[2].Height = height;
        };
        layout.Controls.Add(BuildDrawingHeader(), 0, 0);
        layout.Controls.Add(new DrawingWorkspace(BuildStamp(), BuildRoughness(), BuildDemands()), 0, 1);
        layout.Controls.Add(BuildFooter(), 0, 2);
        page.Controls.Add(layout);
        return page;
    }

    private Control BuildDrawingHeader()
    {
        var layout = Grid(3, 1);
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 26));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.Controls.Add(DrawingCaption("", Body, Symbol.Drawing), 0, 0);
        layout.Controls.Add(drawingName, 1, 0);
        var refresh = new CommandButton("Обновить") { Anchor = AnchorStyles.Right, Icon = Symbol.Refresh, IconColor = Blue };
        refresh.Click += (_, _) => { if (RefreshCatalog()) RefreshDrawing(); };
        layout.Controls.Add(refresh, 2, 0);
        return layout;
    }

    private static Control Card(TableLayoutPanel content)
    {
        var surface = new SurfacePanel(Surface) { Padding = new Padding(16, 12, 16, 16) };
        surface.Controls.Add(content);
        return surface;
    }

    private static Label DrawingCaption(string text, Font font, Symbol icon)
    {
        var label = Caption(text, font);
        if (icon == Symbol.None) return label;
        label.Padding = new Padding(28, 0, 0, 0);
        label.Paint += (_, e) =>
        {
            int side = label.Dp(font == Section ? 21 : 18);
            WorkshopIcons.Draw(e.Graphics, icon, new Rectangle(0, (label.Height - side)/2, side, side), Blue);
        };
        return label;
    }

    private static Control SectionHeader(string title, OptionCheck toggle, Font? font = null, Symbol icon = Symbol.None)
    {
        var row = Grid(2, 1);
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toggle.Width = 44;
        row.Controls.Add(DrawingCaption(title, font ?? Section, icon), 0, 0);
        row.Controls.Add(toggle, 1, 0);
        return row;
    }

    private Control BuildStamp()
    {
        var layout = Grid(1, 7);
        Rows(layout, 34, 24, 32, 28, 25, 32, 40);
        layout.Controls.Add(DrawingCaption("Основная надпись", Section, Symbol.Stamp), 0, 0);
        layout.Controls.Add(fillAuthor, 0, 1);
        layout.Controls.Add(new InputField(author, "Фамилия разработчика", "Выберите фамилию"), 0, 2);
        var identity = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        identity.Controls.Add(rememberAuthor);
        identity.Controls.Add(authorHint);
        layout.Controls.Add(identity, 0, 3);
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
        var actions = Grid(2, 1);
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var profile = new CommandButton("Профиль организации…", style: CommandStyle.Quiet)
            { Anchor = AnchorStyles.Right, Icon = Symbol.Company, IconColor = Blue };
        profile.Click += (_, _) => ShowProfile();
        actions.Controls.Add(signatures, 0, 0);
        actions.Controls.Add(profile, 1, 0);
        layout.Controls.Add(actions, 0, 6);
        return Card(layout);
    }

    private Control BuildRoughness()
    {
        var layout = Grid(1, 8);
        Rows(layout, 38, 32, 24, 32, 30, 32, 34, 0);
        layout.Controls.Add(SectionHeader("Общая шероховатость", fillRoughness, icon: Symbol.Roughness), 0, 0);
        layout.Controls.Add(SectionHeader("На основе типа изделия", autoRough, Body), 0, 1);
        var fields = RoughnessFields(
            new InputField(parameter, "Параметр шероховатости"),
            new InputField(value, "Значение шероховатости в микрометрах"));
        layout.Controls.Add(fields, 0, 2);
        layout.SetRowSpan(fields, 2);
        layout.Controls.Add(Caption("Способ получения поверхности", Small, Muted), 0, 4);
        layout.Controls.Add(new InputField(sign, "Способ получения поверхности"), 0, 5);
        layout.Controls.Add(brackets, 0, 6);
        var preview = new SurfacePanel(Preview, 4) { Dock = DockStyle.Fill, Padding = new Padding(3) };
        preview.Controls.Add(roughnessHint);
        preview.Controls.Add(symbolPreview);
        layout.Controls.Add(preview, 0, 7);
        return Card(layout);
    }

    private Control BuildDemands()
    {
        var layout = Grid(1, 8);
        Rows(layout, 38, 40, 28, 23, 34, 39, 30, 0);
        layout.Controls.Add(SectionHeader("Технические требования", fillDemand, icon: Symbol.Requirements), 0, 0);
        var builder = new CommandButton("Конструктор ТТ", style: CommandStyle.Accent) { Icon = Symbol.Sliders };
        builder.Click += (_, _) => ChooseBuilder();
        var filter = templateFilters;
        filter.Click += (_, _) => ChooseFilter();
        var filterCommands = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        filterCommands.Controls.AddRange(new Control[] { builder, filter, rememberFilters });
        var tips = new ToolTip();
        filterCommands.Disposed += (_, _) => tips.Dispose();
        tips.SetToolTip(rememberFilters, "Запомнить выбранные фильтры");
        tips.SetToolTip(filter, "Выбрать шаблоны технических требований");
        filterCommands.Layout += (_, _) =>
        {
            int left = 0, gap = filterCommands.Dp(4), compact = filterCommands.Dp(38);
            foreach (var button in new[] { builder, filter, rememberFilters })
            {
                var size = button.GetPreferredSize(Size.Empty);
                int reserve = button == filter && rememberFilters.Visible ? compact + gap : 0;
                int width = left + size.Width + reserve > filterCommands.Width && button != builder ? compact : size.Width;
                button.SetBounds(left, (filterCommands.Height - size.Height)/2, width, size.Height);
                left += width + gap;
            }
        };
        rememberFilters.Click += (_, _) => RememberFilters();
        layout.Controls.Add(filterCommands, 0, 1);
        layout.Controls.Add(filterSummary, 0, 2);
        layout.Controls.Add(Caption(ReadyTitle, Small, Muted), 0, 3);
        template.DisplayMember = nameof(DemandTemplate.Name);
        layout.Controls.Add(new InputField(template, ReadyTitle, "Выберите вариант"), 0, 4);
        layout.Controls.Add(technicalCharacteristic, 0, 5);
        layout.Controls.Add(DrawingCaption("Предпросмотр", Strong, Symbol.Preview), 0, 6);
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
        status.Cursor = Cursors.Hand;
        status.AccessibleDescription = "Открыть полный текст и сводку. Ctrl+Shift+D";
        status.Click += (_, _) => ShowDiagnostics();
        row.Controls.Add(status, 0, 0);
        var apply = new CommandButton("Применить к чертежу", style: CommandStyle.Accent) { Anchor = AnchorStyles.Right, Icon = Symbol.Drawing };
        apply.Click += (_, _) => Apply();
        row.Controls.Add(apply, 1, 0);
        return row;
    }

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
        try { preferences = store.Load(catalogStore); }
        catch (Exception ex)
        {
            preferencesAvailable = false;
            preferencesError = "Не удалось прочитать настройки. Файл оставлен для восстановления." +
                Environment.NewLine + PreferencesStore.DefaultPath + Environment.NewLine + ex.Message;
        }
    }

    private void UpdateDemandPreview()
    {
        DemandTemplate? selected = SelectedTemplate;
        templateFilters.Visible = catalog.Templates.Count != 0;
        rememberFilters.Visible = builderSelection == null && catalog.Templates.Count != 0;
        rememberFilters.Enabled = preferencesAvailable && active.Filter.Complete && selected != null;
        bool requiresFilters = selected != null && NeedsConditions(selected);
        fillDemand.Enabled = selected != null && !requiresFilters;
        if (!fillDemand.Enabled && fillDemand.Checked) fillDemand.Checked = false;
        technicalCharacteristic.Enabled = selected != null && fillDemand.Checked;
        emptyPreview.Visible = selected == null || requiresFilters;
        emptyPreview.Text = template.Items.Count == 0
            ? "Создайте набор в «Конструкторе ТТ» и нажмите «Запомнить как…»."
            : "Выберите готовый вариант технических требований.";
        if (requiresFilters) emptyPreview.Text = "Выберите материал и применимые фильтры изделия.";
        if (builderSelection != null && selected == null) emptyPreview.Text = "Набор требует проверки. Откройте конструктор ТТ.";
        demandPreview.Visible = selected != null && !requiresFilters;
        demandPreview.ShowRequirements(selected == null ? "" : (technicalCharacteristic.Checked && fillDemand.Checked
            ? "Технические требования" + Environment.NewLine + Environment.NewLine : "") + selected.MarkedPreview);
    }

    private void FitPreviewScrollbar()
    {
        if (!demandPreview.IsHandleCreated || demandPreview.ClientSize.Height == 0) return;
        int lastLine = demandPreview.GetLineFromCharIndex(Math.Max(0, demandPreview.TextLength - 1));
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
            if (!Disposing && !IsDisposed && tabs.SelectedTab == drawingPage) RefreshDrawing(resetStatus: false);
        }));
    }

    private void RefreshDrawing(bool resetStatus = true)
    {
        using var trace = SessionDiagnostics.Begin("Чтение чертежа");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var doc = KompasDrawing.Connect();
            DisplayDrawing(doc, resetStatus);
            SessionDiagnostics.Finish("Чтение чертежа", timer.Elapsed);
        }
        catch (Exception ex)
        {
            drawingName.Text = "Активный чертёж · нет подключения";
            drawingPath = null;
            if (resetStatus || connectionError != ex.Message)
                SetStatus(ex.Message, isError: true);
            diagnostics = DrawingDiagnostics.Failure("Подключение", ex);
            SessionDiagnostics.Finish("Чтение чертежа", timer.Elapsed, ex);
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
        using var trace = SessionDiagnostics.Begin("Оформление чертежа");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var options = ReadOptions();
            using var doc = KompasDrawing.Connect();
            string name = DisplayDrawing(doc);
            if (!Confirm(name, options))
                return;

            EnsureCurrentCatalog();
            DrawingResult result = doc.Apply(options);
            if (result.DemandFrame != null)
            {
                try { frameMonitor.Watch(doc, result.DemandFrame); }
                catch (Exception ex)
                {
                    result.Record("ТТ записаны, но автоматическая подстройка рамки не подключена", ex);
                }
            }
            diagnostics = DrawingDiagnostics.Summary(result);
            SessionDiagnostics.Finish("Оформление чертежа", timer.Elapsed);
            SessionDiagnostics.Note(diagnostics);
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
        catch (Exception ex)
        {
            diagnostics = DrawingDiagnostics.Failure("Применение", ex);
            SessionDiagnostics.Finish("Оформление чертежа", timer.Elapsed, ex);
            ShowError(ex.Message);
        }
    }

    private string diagnostics = "Операций ещё не было.";
    private void ShowDiagnostics()
    {
        string summary = DrawingDiagnostics.Report(diagnostics);
        if (catalog.Migration.Count > 0)
            summary += Environment.NewLine + string.Join(Environment.NewLine, catalog.Migration);
        if (!ContentDialog.Ask(this, "Состояние и диагностика",
            status.Text + Environment.NewLine + Environment.NewLine +
            "Для копирования без имён, путей и текста чертежа" + Environment.NewLine + summary,
            "Копировать сводку")) return;
        try { Clipboard.SetText(summary); }
        catch (Exception ex) { ContentDialog.Inform(this, "Буфер обмена", ex.Message); }
    }

    private DrawingOptions ReadOptions()
    {
        EnsureCurrentCatalog();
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
            lines.Add("Записано — " + string.Join(", ", result.Completed) + ".");
        if (result.Restored.Count > 0)
            lines.Add("Восстановлено и проверено — " + string.Join(", ", result.Restored) + ".");
        if (result.RecoveryUncertain)
            lines.Add("Не удалось подтвердить восстановление. Не сохраняйте поверх исходного файла, пока не сверите чертёж.");
        if (result.Errors.Count > 0)
        {
            lines.AddRange(result.Notes);
            lines.AddRange(result.Errors);
            if (result.UndoGrouped && (result.Completed.Count > 0 || result.RecoveryUncertain))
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
        SetLiveText(status, message, isError);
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
