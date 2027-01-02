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
    private (string Title,string Reason,string File,string Details)? preferencesError;

    private readonly ComboBox author = Choice();
    private readonly Label authorHint = Caption("Откройте «Профиль…» и добавьте фамилии", Small, Muted);
    private readonly InputField authorField;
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
    private readonly LinkLabel drawingName = new()
    {
        Text="Подключение к КОМПАСу…", Font=Body, ForeColor=Ink, Dock=DockStyle.Fill, Margin=Padding.Empty,
        TextAlign=ContentAlignment.MiddleLeft, AutoEllipsis=true, UseMnemonic=false, TabStop=false, LinkArea=default,
        LinkBehavior=LinkBehavior.HoverUnderline, LinkColor=Blue, ActiveLinkColor=Blue, VisitedLinkColor=Blue
    };
    private DrawingTarget? preparedDrawing, shownDrawing;
    private string? connectionError;
    private readonly Label status = Caption("", Small, Muted);
    private readonly CommandButton applyDrawing = new("Применить к чертежу", style: CommandStyle.Accent)
        { Anchor = AnchorStyles.Right, Icon = Symbol.Drawing };
    private const string SaveDrawingReminder = "Изменения внесены · сохраните чертёж в КОМПАСе.";
    private string drawingNotes = "";
    private readonly Label emptyPreview = Caption("", Body, Muted);
    private const string AutomaticHint = "Выберите тип детали в ТТ или задайте значение вручную.";
    private readonly Label roughnessHint = Caption(AutomaticHint, Small, Error);
    private readonly RoughnessPreview symbolPreview = new RoughnessPreview { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private DemandTemplate? SelectedTemplate => (template.SelectedItem as ReadyVariant)?.Template;

    internal MainForm() : this(new PreferencesStore(PreferencesStore.DefaultPath), new CatalogStore(CatalogStore.DefaultPath))
    {
        Shown += (_, _) => BeginInvoke(new Action(async () => await StartChecksAsync()));
    }

    internal MainForm(PreferencesStore store, CatalogStore catalogStore)
        : this(store, catalogStore, null) { }

    internal MainForm(PreferencesStore store, CatalogStore catalogStore, UpdateSession? updates)
    {
        this.store = store; this.catalogStore = catalogStore;
        updateSession = updates ?? new UpdateSession(readCatalog: () => store.ReadCatalog(catalogStore));
        Configure(this, Program.ProductName + " · КОМПАС-3D v23", new Size(1050, 780), new Size(470, 590));
        StartPosition = FormStartPosition.CenterScreen;
        frameMonitor = new DemandFrameMonitor(message => SetStatus(message, isError: true), message =>
        {
            if (IsHandleCreated && !Disposing && !IsDisposed)
                ContentDialog.Warn(this, "Сохранение чертежа отложено", message);
        });
        FormClosed += (_, _) => frameMonitor.Dispose();
        LoadPreferences();

        authorField=new InputField(author,"Фамилия разработчика","Выберите фамилию");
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
            catch (Exception ex) { ShowError(ex); }
        }
        assemblyPage.ViewChanged += () => SaveView(assemblyPage.SaveView);
        assemblyPage.ProductionPreferencesChanged += SavePreferences;
        assemblyPage.PreviewWidthChanged += width =>
        {
            if (preferences.PreviewWidth != width) SaveView(p => p.PreviewWidth = width);
        };
        tabs.TabPages.Add(assemblyPage);
        assemblyPage.CompositionAvailable += () => ResumeIssue(assemblyPage);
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
            if (!e.Cancel) frameMonitor.ReportDeferred();
        };
        var root = new Panel { Dock = DockStyle.Fill, Padding = new Padding(20, 6, 20, 0) };
        BindUpdates();
        about.Click += (_, _) => ShowAbout();
        root.Controls.Add(notice.View);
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
            notice.Place(about);
        }
        // The parent may lay out before the native tab control has fitted its new captions.
        root.Layout += (_, _) => PlaceAbout();
        tabs.TabsFitted += PlaceAbout;
        Controls.Add(root);

        active = preferences.LastPreset ?? new FilterPreset();
        LoadCatalog();
        company.Text = preferences.Company ?? "";
        fillAuthor.Checked = author.SelectedIndex >= 0;
        fillCompany.Checked = preferences.FillCompany ?? company.TextLength > 0;
        BindToggle(fillCompany, company);
        fillCompany.CheckedChanged += (_, _) =>
        {
            if (!preferencesAvailable || preferences.FillCompany == fillCompany.Checked) return;
            try { RememberCompany(); }
            catch (Exception ex) { ShowError(ex); }
        };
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
            if (preferencesError is { } error)
            {
                SetStatus(error.Title,true);
                ContentDialog.Fail(this,error.Title,error.Reason,error.Details,DialogSubject.File(error.File));
            }
        };
    }

    private IssueDialog.Draft? pendingIssue;

    private void ResumeIssue(AssemblyPage page)
    {
        if (pendingIssue == null || !IsHandleCreated || !page.CanAnalyze) return;
        // Wait for the read command and any source-selection dialogs to unwind.
        BeginInvoke(new Action(() =>
        {
            if (pendingIssue == null || !Enabled || IsDisposed || Disposing || !page.CanAnalyze ||
                tabs.SelectedTab != page) return;
            using var issue = new IssueDialog(SupportPage.Technology, analysis: page.Analyze, draft: pendingIssue);
            pendingIssue = null;
            issue.ShowDialog(this);
        }));
    }

    private void ShowAbout()
    {
        if (!Enabled || IsDisposed || Disposing) return;
        if (pendingComponents == null) DismissNotice();
        var page=tabs.SelectedTab as AssemblyPage;
        var package = tabs.SelectedTab as AssemblyPackagePage;
        Func<AssemblyAnalysis>? analysis = page is { Busy:false } ? page.Analyze :
            package is { Busy:false } ? package.Analyze : null;
        var context = package != null ? SupportPage.Package : page != null ? SupportPage.Technology : SupportPage.Drawing;
        var assembly = (AssemblyPage)tabs.TabPages[1];
        updateSession.RefreshSource();
        using var dialog = new AboutDialog(context, analysis, updateSession,
            canNavigate: !assembly.Busy && package?.Busy != true, draft: pendingIssue);
        var result = dialog.ShowDialog(this);
        pendingIssue = dialog.PendingDraft;
        if (result == DialogResult.Retry && pendingIssue != null)
        {
            tabs.SelectedTab = assembly;
            ResumeIssue(assembly);
            return;
        }
        if (result == DialogResult.OK) InstallUpdate();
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
        // Measure the allocated column, independent of the link's previous text.
        var title = new Panel { Dock=DockStyle.Fill, Margin=Padding.Empty };
        title.Controls.Add(drawingName);
        layout.Controls.Add(title, 1, 0);
        drawingName.LinkClicked += (_, _) => ShowDrawingInfo();
        title.SizeChanged += (_, _) => FitDrawingCaption();
        drawingName.DpiChangedAfterParent += (_, _) => FitDrawingCaption();
        drawingName.FontChanged += (_, _) => FitDrawingCaption();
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
        var layout=Grid(1,6);
        Rows(layout,36,26,32,28,32,0);
        var title=Grid(2,1);
        title.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        title.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var profile=new CommandButton("Профиль…",style:CommandStyle.Quiet)
            { Anchor=AnchorStyles.Right,Icon=Symbol.Company,IconColor=Blue,AccessibleName="Профиль организации…" };
        profile.Click+=(_,_)=>ShowProfile();
        title.Controls.Add(DrawingCaption("Основная надпись",Section,Symbol.Stamp),0,0);
        title.Controls.Add(profile,1,0);
        layout.Controls.Add(title,0,0);
        var authorRow=Grid(2,1);
        authorRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        FixedLastColumn(authorRow,162);
        authorRow.Controls.Add(fillAuthor,0,0);
        authorRow.Controls.Add(rememberAuthor,1,0);
        layout.Controls.Add(authorRow,0,1);
        var identity=new Panel { Dock=DockStyle.Fill,Margin=Padding.Empty };
        identity.Controls.Add(authorField);
        identity.Controls.Add(authorHint);
        layout.Controls.Add(identity,0,2);
        layout.Controls.Add(fillCompany,0,3);
        layout.Controls.Add(new InputField(company,"Организация-разработчик"),0,4);
        layout.Controls.Add(signatures,0,5);
        return Card(layout);
    }

    private Control BuildRoughness()
    {
        var layout=Grid(2,6);
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,68));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,32));
        Rows(layout,34,30,56,26,32,32);
        var title=SectionHeader("Общая шероховатость",fillRoughness,icon:Symbol.Roughness);
        var automatic=SectionHeader("На основе типа изделия",autoRough,Body);
        layout.Controls.Add(title,0,0);
        layout.SetColumnSpan(title,2);
        layout.Controls.Add(automatic,0,1);
        layout.SetColumnSpan(automatic,2);
        var fields=RoughnessFields(
            new InputField(parameter,"Параметр шероховатости"),
            new InputField(value,"Значение шероховатости в микрометрах"));
        layout.Controls.Add(fields,0,2);
        layout.Controls.Add(Caption("Способ получения поверхности",Small,Muted),0,3);
        layout.Controls.Add(new InputField(sign,"Способ получения поверхности"),0,4);
        layout.Controls.Add(brackets,0,5);
        var preview=new SurfacePanel(Preview,4)
            { Dock=DockStyle.Fill,Padding=new Padding(4),Margin=new Padding(10,7,0,2) };
        roughnessHint.TextAlign=ContentAlignment.MiddleCenter;
        preview.Controls.Add(roughnessHint);
        preview.Controls.Add(symbolPreview);
        layout.Controls.Add(preview,1,2);
        layout.SetRowSpan(preview,4);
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
        applyDrawing.Click += (_, _) => Apply();
        row.Controls.Add(applyDrawing, 1, 0);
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

    private void UpdateRoughnessPreview()
    {
        bool valid = Roughness.TryText(parameter.Text, value.Text, out string text, out string error);
        bool missing = autoRough.Checked && active.Filter.AutoRa == null;
        bool blocked = fillRoughness.Checked && (!valid || missing);
        roughnessHint.Text = missing ? AutomaticHint : error;
        roughnessHint.Visible = blocked;
        symbolPreview.Visible = !blocked;
        symbolPreview.SetSymbol(missing ? "" : text, (RoughnessSign)sign.SelectedIndex, brackets.Checked);
        applyDrawing.Enabled = !blocked;
    }

    private void LoadPreferences()
    {
        try { preferences = store.Load(catalogStore, ProfileDialog.ConfirmRecovery); }
        catch (Exception ex)
        {
            preferencesAvailable = false;
            preferencesError=("Не удалось прочитать настройки",
                "Файл оставлен для восстановления. Проверьте его содержимое и права доступа.",
                store.FilePath,ex.Message);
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
            ? "Создайте набор для чертежа в «Конструкторе ТТ» и нажмите «Выбрать ТТ»." +
                Environment.NewLine + "Для повторного применения нажмите «Запомнить как…»."
            : "Выберите готовый вариант технических требований.";
        if (selected == null && !string.IsNullOrEmpty(active.Variant))
            emptyPreview.Text = "Сохранённый вариант «" + active.Variant +
                "» изменён или недоступен. Выберите вариант заново.";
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
            DisplayDrawing(doc.Target(), resetStatus);
            SessionDiagnostics.Finish("Чтение чертежа", timer.Elapsed);
        }
        catch (Exception ex)
        {
            DisplayConnectionError(ex, resetStatus);
            diagnostics = DrawingDiagnostics.Failure("Подключение", ex);
            SessionDiagnostics.Finish("Чтение чертежа", timer.Elapsed, ex);
        }
    }

    private void DisplayConnectionError(Exception error, bool resetStatus)
    {
        shownDrawing = null;
        drawingName.LinkArea = default;
        drawingName.TabStop = false;
        drawingName.Text = (error as DrawingConnectionException)?.Caption ?? "КОМПАС · ошибка чтения документа";
        drawingName.AccessibleName = drawingName.Text;
        drawingName.AccessibleDescription = error.Message;
        if (resetStatus || connectionError != error.Message)
            SetStatus(error.Message, isError: true);
        connectionError = error.Message;
    }

    private void DisplayDrawing(DrawingTarget target, bool resetStatus = false)
    {
        // Refreshes on activation must not silently transfer the prepared data to a new drawing.
        preparedDrawing ??= target;
        if (resetStatus || shownDrawing?.Caption != target.Caption || connectionError != null)
            SetStatus(preparedDrawing.SameDrawing(target) ? "Выберите данные для первого листа." :
                "Активный чертёж изменился. Перед заполнением проверьте путь и обозначение.");
        shownDrawing = target;
        FitDrawingCaption();
        drawingName.LinkArea = new LinkArea(0,-1);
        drawingName.TabStop = true;
        drawingName.AccessibleName = target.Caption;
        drawingName.AccessibleDescription = "Полный путь и обозначение чертежа. Enter или Ctrl+I";
        connectionError = null;
    }

    private void ShowDrawingInfo()
    {
        if (shownDrawing is { } target)
            ContentDialog.Inform(this,"Активный чертёж",target.Description);
    }

    private void FitDrawingCaption()
    {
        if (shownDrawing is not { } target) return;
        int room=drawingName.Parent?.ClientSize.Width ?? drawingName.ClientSize.Width;
        bool Fits(string text) => TextRenderer.MeasureText(text,drawingName.Font,Size.Empty,
            TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine).Width+drawingName.Dp(4)<=room;
        drawingName.Text = drawingName.IsHandleCreated ? DrawingHeaderText(target,Fits) : target.Caption;
    }

    internal static string DrawingHeaderText(DrawingTarget target,Func<string,bool> fits)
    {
        if (fits(target.Caption)) return target.Caption;
        string Field(string label,string value) => label+(fits(label+value) ? value :
            WorkshopGrid.ShortenCell(value,part=>fits(label+part)));
        var folders=target.PathName.Split(new[]{'\\','/'},StringSplitOptions.RemoveEmptyEntries);
        string title="Активный чертёж"+(target.Marking=="" ? "" : " · "+target.Marking);
        if (folders.Length>1 && fits(title) && fits(target.PathName)) return title+"\n"+target.PathName;
        string file=Field("Чертёж · ",folders.Length==0 ? target.Name : folders[folders.Length-1]);
        string note=folders.Length>1 ? Field("Папка · ",folders[folders.Length-2]) :
            target.PathName=="" ? "Без сохранения · № "+target.Reference : "";
        if (target.Marking!="" && fits(note+" · "+target.Marking))
            note=note=="" ? target.Marking : note+" · "+target.Marking;
        return note=="" ? file : file+"\n"+note;
    }

    private void Apply()
    {
        using var trace = SessionDiagnostics.Begin("Оформление чертежа");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var options = ReadOptions();
            using var doc = KompasDrawing.Connect();
            var target = doc.Target();
            DisplayDrawing(target);
            if (preparedDrawing != null && !preparedDrawing.SameDrawing(target) &&
                !ContentDialog.Ask(this, "Активный чертёж изменился",
                    "Ранее выбран" + Environment.NewLine + preparedDrawing.Description +
                    Environment.NewLine + Environment.NewLine + "Сейчас активен" + Environment.NewLine +
                    target.Description + Environment.NewLine + Environment.NewLine +
                    "Перенести выбранные параметры на активный чертёж?", "Продолжить")) return;
            if (!Confirm(target, options)) return;

            EnsureCurrentCatalog();
            DrawingResult result = doc.Apply(options, target: target);
            preparedDrawing = target;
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
                if (result.Errors.Count == 0) ShowDrawingSuccess(result);
                RememberCompany();
            }
            catch (Exception ex)
            {
                ContentDialog.Fail(this, "Сохранение настроек", ex);
            }
        }
        catch (Exception ex)
        {
            diagnostics = DrawingDiagnostics.Failure("Применение", ex);
            SessionDiagnostics.Finish("Оформление чертежа", timer.Elapsed, ex);
            if (ex is DrawingConnectionException) DisplayConnectionError(ex, true);
            ShowError(ex);
        }
    }

    private void RememberCompany()
    {
        string organization = company.Text.Trim();
        if (preferencesAvailable && (organization != preferences.Company || preferences.FillCompany != fillCompany.Checked))
            SavePreferences(p => { p.Company = organization; p.FillCompany = fillCompany.Checked; });
    }

    private void ShowDrawingSuccess(DrawingResult result)
    {
        SetStatus(SaveDrawingReminder);
        drawingNotes = string.Join(Environment.NewLine, result.Notes);
    }

    private string diagnostics = "Операций ещё не было.";
    private void ShowDiagnostics()
    {
        string summary = DrawingDiagnostics.Report(diagnostics);
        if (catalog.Migration.Count > 0)
            summary += Environment.NewLine + string.Join(Environment.NewLine, catalog.Migration);
        if (!ContentDialog.Ask(this, "Состояние и диагностика",
            status.Text + (drawingNotes.Length == 0 ? "" : Environment.NewLine + drawingNotes) +
            Environment.NewLine + Environment.NewLine +
            "Для копирования без имён, путей и текста чертежа" + Environment.NewLine + summary,
            "Копировать сводку",kind:NoticeKind.Information)) return;
        try { Clipboard.SetText(summary); }
        catch (Exception ex) { ContentDialog.Fail(this, "Буфер обмена", ex); }
    }

    private DrawingOptions ReadOptions()
    {
        EnsureCurrentCatalog();
        var signers=signatures.Values;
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

    private bool Confirm(DrawingTarget target, DrawingOptions options)
    {
        var lines = new List<string> { "Первый лист чертежа", target.Description, "" };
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
        bool hasErrors = result.Errors.Count>0 || result.RecoveryUncertain;
        SetStatus(hasErrors ? "Проверьте результат применения к чертежу." : "Изменения внесены.", hasErrors);
        var report=string.Join(Environment.NewLine+Environment.NewLine,lines);
        if (result.RecoveryUncertain)
            ContentDialog.Warn(this,"Проверьте чертёж","Восстановление не подтверждено. Не сохраняйте поверх исходного файла, пока не сверите чертёж."+
                (result.UndoGrouped ? " Изменения можно отменить в КОМПАСе командой Ctrl+Z." : ""),report);
        else if (hasErrors)
            ContentDialog.Fail(this,"Ошибка заполнения чертежа",DialogProblem.Brief(result.Errors[0])+
                (result.UndoGrouped && result.Completed.Count>0 ? "\r\nВ КОМПАСе можно отменить правки командой Ctrl+Z." : ""),report);
        else ContentDialog.Inform(this,"Результат заполнения чертежа",report);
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

    private void ShowError(Exception error)
    {
        SetStatus(error.Message.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? error.Message,true);
        ContentDialog.Fail(this,error is UserInputException ? "Проверьте данные" : "Не удалось выполнить операцию",error);
    }

    private void SetStatus(string message, bool isError = false)
    {
        drawingNotes = "";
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
