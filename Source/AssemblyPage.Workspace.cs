using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPage
{
    internal enum ParameterView { Off, Sheets, Tubes, All }
    private ParameterView parameterView;
    private bool EditingParameters => parameterView != ParameterView.Off;
    private bool SpecificGroup => parameterView is ParameterView.Sheets or ParameterView.Tubes;
    private bool? preferredPreview;
    private bool viewOptions, editFolder;
    private ComponentNode? returnPosition;
    private readonly CommandButton parameters = new("Параметры деталей", "\uE9E9");
    private readonly CommandButton exportSettings = new("Настройки выгрузки…", style: CommandStyle.Quiet);
    private readonly LinkLabel destinationLink = new()
    {
        Font = Small, AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft,
        LinkColor = Blue, ActiveLinkColor = Blue, VisitedLinkColor = Blue, LinkBehavior = LinkBehavior.HoverUnderline
    };
    private readonly CommandButton openFolder = new("Открыть") { Icon=Symbol.OpenFolder, AccessibleName="Открыть папку выгрузки в Проводнике" };
    private readonly Label sourceState = Caption("", Small);
    private readonly CommandButton sourceAction = new("", style: CommandStyle.Quiet);
    private readonly CommandButton markMenu = new("Отметить ▾", style: CommandStyle.Quiet)
        { AccessibleName = "Действия с деревом" };
    private readonly CommandButton viewMenu = new("Вид ▾", style: CommandStyle.Quiet);
    private readonly CommandButton exportMenu = new("▾", style:CommandStyle.Accent)
        { AccessibleName = "Варианты выгрузки и папки" };
    private readonly CommandButton openModel = new("Открыть в КОМПАСе", "\uE8A7");
    private readonly CommandButton sheets = new(AssemblyGrid.SheetTitle);
    private readonly CommandButton tubes = new(AssemblyGrid.TubeTitle);
    private readonly CommandButton both = new("Вместе");
    private readonly Label positionTitle = Caption("", Strong);
    private readonly CommandButton positionInfo = new("Сведения…", style: CommandStyle.Quiet);
    private readonly ToolTip hints = new();

    // The flexible cell absorbs width changes. All commands size to their
    // actual WinForms font and use the same scale as the rest of the form.
    private static TableLayoutPanel Bar(Control flexible, params Control[] controls)
    {
        var panel = Grid(controls.Length, 1);
        Rows(panel, 0);
        for (int i = 0; i < controls.Length; i++)
        {
            var c = controls[i];
            panel.ColumnStyles.Add(c == flexible ? new ColumnStyle(SizeType.Percent, 100)
                : new ColumnStyle(SizeType.AutoSize));
            if (c is ButtonBase) c.Anchor = AnchorStyles.Left;
            panel.Controls.Add(c, i, 0);
        }
        return panel;
    }

    private static void CaptionButton(CommandButton button, string text)
    {
        if (button.Text != text) button.Text = text;
        var size = button.GetPreferredSize(Size.Empty);
        if (button.Size != size) button.Size = size;
    }

    internal void SaveView(Preferences target)
    {
        target.AssemblySummary = Summary;
        target.AssemblyVolume = Volume;
        target.AssemblyDetails = detailed.Checked;
        target.AssemblyPreview = preferredPreview;
        target.HideExportColumns = !EditingParameters;
        target.AssemblyParameters = EditingParameters ? parameterView.ToString() : null;
    }

    private void BuildWorkspace(int savedWidth, Preferences? preferences)
    {
        view.Items.AddRange(new object[] { "Конструкторская спецификация", "Сводный состав изделия" });
        view.SelectedIndex = preferences?.AssemblySummary == true ? 1 : 0;
        units.Items.AddRange(new object[] { "кг", "м³" });
        units.SelectedIndex = preferences?.AssemblyVolume == true ? 1 : 0;
        detailed.Checked = preferences?.AssemblyDetails == true;
        preferredPreview = preferences?.AssemblyPreview;
        if (preferences?.HideExportColumns == false &&
            Enum.TryParse(preferences.AssemblyParameters, out ParameterView saved) && Enum.IsDefined(typeof(ParameterView), saved))
            parameterView = saved;

        title.Font=Strong;
        title.ForeColor=Muted;
        open.IconColor=Blue;
        inspect.IconColor=Positive;
        reportsMenu.IconColor=Violet;
        productionMenu.IconColor=Blue;
        var layout = Grid(1, 9);
        Rows(layout, 46, 40, 45, 1, 1, 0, 1, 1, 46);
        Controls.Add(layout);
        var project = Bar(title, open, title, refresh, inspect, productionMenu, reportsMenu);
        project.BackColor=Surface;
        layout.Controls.Add(project, 0, 0);
        var tabs = ReportTabs();
        layout.Controls.Add(tabs,0,1);
        refresh.Text = "";
        refresh.Style = CommandStyle.Quiet;
        refresh.AccessibleName = "Обновить состав";
        hints.SetToolTip(refresh, "Обновить состав. Удерживайте Shift для полного пересчёта без чтения кеша.");
        title.Cursor = Cursors.Hand;
        title.Click += (_,_) => { if (open.Enabled) ShowCommands(open); };
        open.Click += (_,_) => ShowCommands(open);
        refresh.Click += (_, _) => RefreshComposition();
        foreach (var button in new[] { inspect, productionMenu, reportsMenu, markMenu, exportMenu })
            button.Click += (_,_) => ShowCommands(button);

        var query = new InputField(search, "Поиск по дереву", "Найти деталь") { Dock = DockStyle.None };
        var searchLabel = Caption("Поиск", Small, Muted);
        searchLabel.Dock = onlyIssues.Dock = DockStyle.None;
        var tools = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Surface };
        tools.Controls.AddRange(new Control[] { searchLabel, query, resetSearch, onlyIssues, viewMenu, parameters });
        layout.Controls.Add(tools, 0, 2);
        onlyIssues.CheckedChanged += (_,_) =>
        {
            if (filling) return;
            issueFilter = null;
            UpdateTree();
        };
        onlyIssues.Font = Small;
        int ArrangeSearch(int width)
        {
            int d(int n) => this.Dp(n);
            int right = width - d(8);
            int viewLeft = right - parameters.Width - d(8) - viewMenu.Width;
            int filterLeft = viewLeft - d(8) - onlyIssues.Width;
            // Keep the clear button's slot even for an empty query. The editor has 18 dp of inner padding.
            int fieldLeft = d(56), clearWidth = Math.Max(d(34), resetSearch.GetPreferredSize(Size.Empty).Width);
            bool split = filterLeft - d(12) - clearWidth - fieldLeft < d(160);
            int clearLeft = (split ? right : filterLeft - d(8)) - clearWidth;
            int controlsTop = d(split ? 45 : 5);
            searchLabel.SetBounds(d(8), d(5), d(48), d(34));
            query.SetBounds(fieldLeft, d(5), Math.Max(1, clearLeft - d(4) - fieldLeft), d(34));
            resetSearch.SetBounds(clearLeft, d(5), clearWidth, d(34));
            onlyIssues.Location = new Point(split ? d(8) : filterLeft, controlsTop + d(1));
            viewMenu.Location = new Point(viewLeft, controlsTop);
            parameters.Location = new Point(right - parameters.Width, controlsTop);
            return split ? 85 : 45;
        }
        parameters.Click += (_,_) => ChangeParameters(EditingParameters ? ParameterView.Off : InitialGroup());
        hints.SetToolTip(parameters, "Параметры DXF и IGES для отдельных деталей сохраняются при возврате к составу");
        exportSettings.Click += (_, _) => ConfigureProduction();
        hints.SetToolTip(exportSettings, "Папки, имена файлов, отчёты и раскрой для всей выгрузки");
        var chooser = new InputField(view, "Вид таблицы") { Margin = new Padding(8,4,8,5) };
        var measure = new InputField(units, "Единицы раздела Материалы") { Margin = new Padding(4,4,8,5) };
        const string unitsHint="Для рукавов и шлангов всегда используются метры, для утеплителя — м³. Здесь выбираются единицы остальных материалов.";
        hints.SetToolTip(measure,unitsHint);
        hints.SetToolTip(units,unitsHint);
        hints.SetToolTip(showPreview,"Предпросмотр выбранной позиции");
        var options = Grid(4,1);
        Rows(options, 0);
        options.BackColor = Surface;
        options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        foreach (int w in new[]{80,155,205}) options.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,w));
        options.Controls.Add(chooser,0,0);
        options.Controls.Add(measure,1,0);
        options.Controls.Add(showPreview,2,0);
        options.Controls.Add(detailed,3,0);
        showPreview.Dock = detailed.Dock = DockStyle.Fill;
        hints.SetToolTip(detailed, "Отдельные обозначение, наименование и БЧ. Полные материалы и замечания.");
        layout.Controls.Add(options,0,3);
        viewMenu.Click += (_,_) => { viewOptions = !viewOptions; resizeTools(); };
        var groupBar = Bar(totals, sheets, tubes, both, totals);
        groupBar.BackColor = Surface;
        groupBar.Padding = new Padding(8,0,8,0);
        foreach (var b in new[] { sheets, tubes, both }) b.Margin = new Padding(0,0,5,0);
        totals.TextAlign = ContentAlignment.MiddleRight;
        sheets.Click += (_,_) => ChangeParameters(ParameterView.Sheets);
        tubes.Click += (_,_) => ChangeParameters(ParameterView.Tubes);
        both.Click += (_,_) => ChangeParameters(ParameterView.All);
        layout.Controls.Add(groupBar,0,4);

        BuildTable();
        var center = Grid(3,1);
        Rows(center,0);
        center.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,240));
        center.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,10));
        center.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        var grip = new Panel { Cursor = Cursors.VSplit, Dock = DockStyle.Fill, Margin = Padding.Empty,
            AccessibleName = "Ширина предпросмотра" };
        grip.Paint += (_, e) =>
        {
            using var pen = new Pen(grip.Capture ? Accent : InputBorder, this.Dp(2));
            int mid = grip.Height / 2;
            e.Graphics.DrawLine(pen, grip.Width / 2, mid - this.Dp(19), grip.Width / 2, mid + this.Dp(19));
        };
        var side = Grid(1,2);
        Rows(side,0,145);
        side.Controls.Add(preview,0,0);
        var reading = Grid(1,3);
        reading.Padding = new Padding(10,4,10,8);
        reading.BackColor = Surface;
        Rows(reading,27,0,36);
        positionInfo.Font = Small;
        positionInfo.AccessibleName = "Сведения о позиции";
        openModel.Click += (_,_) =>
        {
            if (table.CurrentRow?.Tag is not ComponentNode node) return;
            if (node.ModelOwner.Item.MissingLink) FindLinks();
            else OpenInKompas(node);
        };
        positionInfo.Click += (_,_) => ShowDetail();
        detail.Cursor = Cursors.Hand;
        detail.Click += (_,_) => ShowDetail();
        positionTitle.Cursor = Cursors.Hand;
        positionTitle.Click += (_,_) => ShowDetail();
        reading.Controls.Add(positionTitle,0,0);
        reading.Controls.Add(detail,0,1);
        reading.Controls.Add(Bar(openModel,openModel,positionInfo),0,2);
        openModel.Dock=DockStyle.Fill;
        side.Controls.Add(reading,0,1);
        center.Controls.Add(side,0,0);
        preview.SheetClosed += AfterDocumentsClosed;
        preview.SheetStatus += (item, message) =>
        {
            if (item.PreviewProblem == message) return;
            item.PreviewProblem = message;
            RefreshPartCheck(item);
            if (FilteringIssues) UpdateTree(keepMessage:true);
            else UpdateIssueCount();
            if (sortBy == "result") SortTree();
        };
        center.Controls.Add(grip, 1, 0);
        center.Controls.Add(table, 2, 0);
        var workspace = new Panel { Dock=DockStyle.Fill, Margin=Padding.Empty };
        workspace.Controls.Add(center);
        workspace.Controls.Add(reportHost);
        workspace.Controls.Add(sourcePicker);
        sourcePicker.Active.Click += (_, _) => RefreshComposition();
        sourcePicker.Browse.Click += (_, _) => ChooseDocument();
        layout.Controls.Add(workspace,0,5);

        var closePath = new CommandButton("Готово",style:CommandStyle.Quiet);
        var destination = new InputField(folder, "Папка выгрузки");
        var path = Bar(destination, Caption("Папка",Small),destination,browse,openFolder,closePath);
        path.ColumnStyles[0].SizeType=SizeType.Absolute;
        path.ColumnStyles[0].Width=60;
        hints.SetToolTip(browse, "Выбрать папку выгрузки");
        browse.Click += (_,_) => ChooseFolder();
        openFolder.Click += (_,_) => OpenOutputFolder();
        destinationLink.LinkClicked += (_, _) => EditDestination();
        void UpdatePathLabel()
        {
            string pathText = folder.TextLength == 0 ? "Выбрать папку…" : folder.Text;
            int width = destinationLink.ClientSize.Width;
            bool Fits(string text) => TextRenderer.MeasureText(text, destinationLink.Font).Width <= width;
            if (!Fits(pathText))
            {
                // Retain the destination folder even when its parent directories do not fit.
                var name = pathText.TrimEnd('\\', '/');
                int slash = Math.Max(name.LastIndexOf('\\'), name.LastIndexOf('/'));
                if (slash > 0) pathText = "…" + name.Substring(slash);
                if (!Fits(pathText) && pathText.Length > 4)
                {
                    int lo = 0, hi = pathText.Length;
                    while (lo + 1 < hi)
                    {
                        int mid = lo + (hi-lo)/2;
                        if (Fits(pathText.Substring(0,mid) + "…")) lo = mid;
                        else hi = mid;
                    }
                    pathText = pathText.Substring(0,lo) + "…";
                }
            }
            if (destinationLink.Text != pathText) destinationLink.Text = pathText;
        }
        destinationLink.SizeChanged += (_, _) => UpdatePathLabel();
        folder.TextChanged += (_,_) =>
        {
            UpdateOpenFolder();
            UpdatePathLabel();
            destinationLink.AccessibleName = "Изменить папку выгрузки · " + folder.Text;
            hints.SetToolTip(destinationLink, destinationLink.AccessibleName);
        };
        hints.SetToolTip(openFolder,"Открыть существующую папку выгрузки в Проводнике");
        closePath.Click += (_,_) => { editFolder=false; resizeTools(); };
        layout.Controls.Add(path,0,6);
        var sourceBar = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Margin = Padding.Empty };
        sourceState.Dock = DockStyle.None;
        sourceBar.Controls.AddRange(new Control[] { sourceState, sourceAction, destinationLink, exportSettings });
        bool SplitDestination(int width) => sourceAction.Text.Length > 0 && width < this.Dp(720);
        sourceBar.Layout += (_, _) =>
        {
            int d(int n) => this.Dp(n);
            int width = sourceBar.ClientSize.Width;
            bool split = SplitDestination(width);
            int line = d(36);
            int action = sourceAction.Text.Length == 0 ? 0 : sourceAction.GetPreferredSize(Size.Empty).Width;
            int state = TextRenderer.MeasureText(sourceState.Text, sourceState.Font).Width + d(8);
            sourceState.SetBounds(d(8), 0, state, line);
            sourceAction.SetBounds(split ? width - action : sourceState.Right, d(1), action, d(34));
            int right = width - d(8), top = split ? line : 0;
            if (exportSettings.Visible)
            {
                right = width - exportSettings.GetPreferredSize(Size.Empty).Width;
                exportSettings.SetBounds(right, top + d(1), width - right, d(34));
            }
            int left = split ? d(8) : sourceState.Right + action + d(6);
            destinationLink.SetBounds(left, top, Math.Max(1, right - left - d(4)), line);
        };
        sourceAction.Click += (_, _) =>
        {
            if (composition?.Complete is not { } source || Busy) return;
            if (source.CanIgnoreAssemblyChanges) ChooseAssemblySource(source);
            else ContentDialog.Inform(this, "Почему остановлена выгрузка", source.SourceDetails);
        };
        layout.Controls.Add(sourceBar, 0, 7);
        var messages=BuildFeedback();
        var feedback = new Panel { Margin = Padding.Empty };
        feedback.Controls.Add(activity);
        feedback.Controls.Add(messages);
        var footer = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        footer.Controls.AddRange(new Control[] { markMenu, feedback, report, export, exportAll, exportMenu });
        layout.Controls.Add(footer, 0, 8);
        bool wrap = false;
        footer.Layout += (_, _) =>
        {
            // Size the split action as one group from the right edge. The message never spans button columns.
            int top = wrap ? this.Dp(splitCounts ? 52 : 28) : 0;
            int y = top + (footer.Height - top - this.Dp(34)) / 2;
            int right = footer.ClientSize.Width;
            void PlaceRight(CommandButton button)
            {
                if (!button.Visible) return;
                right -= button.Width;
                button.Location = new Point(right, y);
                right -= this.Dp(1);
            }
            PlaceRight(exportMenu);
            PlaceRight(exportAll);
            PlaceRight(export);
            PlaceRight(report);
            markMenu.Location = new Point(0, y);
            int left = markMenu.Visible ? markMenu.Right : 0;
            feedback.SetBounds(wrap ? 0 : left, 0, wrap ? footer.Width : Math.Max(0, right - left),
                wrap ? top : footer.Height);
        };
        export.Click += (_,_) => Export(false);
        exportAll.Click += (_,_) => { if (Busy) StopOperation(); else Export(true); };
        report.Click += (_,_) => ShowExportReport();
        status.Cursor = Cursors.Hand;
        hints.SetToolTip(status, "Нажмите, чтобы прочитать сообщение полностью.");
        status.Click += (_,_) =>
        {
            if (status.Text.Length == 0) return;
            var source = composition?.Complete;
            if (source is { CanIgnoreAssemblyChanges: true, IgnoringAssemblyChanges: false } &&
                (status.Text == source.SourceNotice || status.Text == SourceChoiceReminder))
                ChooseAssemblySource(source);
            else if (source != null && status.Text == source.SourceNotice)
                ContentDialog.Inform(this, "Почему остановлена выгрузка", source.SourceDetails);
            else ContentDialog.Inform(this, Text, status.Text);
        };
        int? previewWidth = savedWidth is >= 148 and <= 10000 ? savedWidth : null;
        void ResizeReading()
        {
            bool room = !expandedPreview && center.Height >= this.Dp(330);
            bool compact = preview.ShowsBendNotice || center.Height < this.Dp(405);
            // The flat view already displays the selected bend, with arrows
            // for the other issues. Leave that space for the drawing.
            side.RowStyles[1].Height = room ? this.Dp(compact ? 72 : 132) : 0;
            reading.RowStyles[0].Height = this.Dp(26);
            reading.RowStyles[2].Height = this.Dp(34);
            reading.Padding = new Padding(this.Dp(8),this.Dp(4),this.Dp(8),this.Dp(6));
            reading.Visible = room;
            detail.Visible = !compact;
            CaptionButton(positionInfo,side.Width < this.Dp(285) ? "⋯" : "Сведения…");
            openModel.Font = this.UiFont(side.Width < this.Dp(237) ? Small : Body);
            preview.CaptionBelow = room;
        }
        // WinForms can raise this during the side panel's own layout. Apply
        // the new reading height once that pass has released the row sizes.
        preview.BendNoticeChanged += () => Post(() => { if (!IsDisposed) ResizeReading(); });
        side.SizeChanged += (_,_) => ResizeReading();
        bool resizing = false;
        void ResizeContents()
        {
            if (resizing || IsDisposed) return;
            resizing=true;
            layout.SuspendLayout();
            try
            {
                int width=layout.Width;
                bool small=width<this.Dp(760), tiny=width<this.Dp(555);
                void Strip(Control control,int row,int height)
                {
                    bool display = !expandedPreview && height > 0;
                    layout.RowStyles[row].Height = display ? this.Dp(height) : 0;
                    control.Visible=display;
                }
                open.Icon=small?Symbol.None:Symbol.Assembly;
                inspect.Icon=small?Symbol.None:Symbol.Search;
                productionMenu.Icon=small?Symbol.None:Symbol.Cut;
                reportsMenu.Icon=small?Symbol.None:Symbol.Report;
                viewMenu.Icon=small?Symbol.None:Symbol.Details;
                sheets.Icon=small?Symbol.None:Symbol.Sheets;
                tubes.Icon=small?Symbol.None:Symbol.Pipe;
                title.Margin=new Padding(this.Dp(10),0,0,0);
                bool loaded = composition != null;
                bool details = loaded && !InReports;
                Strip(project,0,46);
                Strip(tabs,1,loaded ? 40 : 0);
                Strip(options,3,details && viewOptions ? 44 : 0);
                Strip(groupBar,4,details && EditingParameters ? 44 : 0);
                Strip(path,6,loaded && editFolder ? 44 : 0);
                center.Visible=details;
                reportHost.Visible=loaded && InReports;
                sourcePicker.Visible=!loaded;
                inspect.Visible=productionMenu.Visible=reportsMenu.Visible=loaded;
                footer.BackColor=loaded ? Color.Transparent : Surface;
                UpdateReportTabs(width);
                messages.Visible=!Busy;
                wrap = loaded && !Busy && (width < this.Dp(940) || showCounts || inspectingModel);
                splitCounts = wrap && showCounts && small;
                exportSettings.Visible = details && !ReviewOnly;
                destinationLink.Visible = !editFolder;
                exportSettings.Enabled = destinationLink.Enabled = !Busy;
                Strip(sourceBar, 7, loaded ? (SplitDestination(width) ? 72 : 36) : 0);
                sourceBar.PerformLayout();
                Strip(footer,8,Busy ? 54 : splitCounts ? 97 : wrap ? 73 : 46);
                CaptionButton(open,FromDisk ? "С диска ▾" : composition==null ? "Модель ▾" :
                    composition.StandalonePart ? "Деталь ▾" : "Сборка ▾");
                CaptionButton(refresh,"");
                foreach (var button in new[] {inspect,productionMenu,reportsMenu,markMenu,exportMenu,report,both,browse,openFolder,closePath})
                    CaptionButton(button,button.Text);
                chooser.Margin = new Padding(this.Dp(8),this.Dp(4),this.Dp(8),this.Dp(5));
                measure.Margin = new Padding(this.Dp(4),this.Dp(4),this.Dp(8),this.Dp(5));
                options.ColumnStyles[1].Width=this.Dp(80);
                path.ColumnStyles[0].Width=tiny ? 0 : this.Dp(60);
                browse.Icon = tiny ? Symbol.Folder : Symbol.None;
                browse.AccessibleName = "Выбрать папку выгрузки";
                CaptionButton(browse, tiny ? "" : "Выбрать…");
                CaptionButton(openFolder, tiny ? "" : "Открыть");
                destination.Margin = new Padding(0,this.Dp(4),this.Dp(6),this.Dp(5));
                parameters.AccessibleName = EditingParameters ? "К составу" : "Параметры деталей";
                CaptionButton(parameters, EditingParameters ? "К составу" : tiny ? "Для деталей" : "Параметры деталей");
                CaptionButton(sheets,small?"Листовые":AssemblyGrid.SheetTitle);
                CaptionButton(tubes,small?"Трубные":AssemblyGrid.TubeTitle);
                title.Visible=loaded && !tiny;
                refresh.Visible=loaded && !tiny;
                options.ColumnStyles[2].Width=this.Dp(small ? 70 : 155);
                options.ColumnStyles[3].Width=this.Dp(small ? 78 : 205);
                showPreview.Text=small?"3D":"Предпросмотр";
                detailed.Text=small?"Все":"Отдельные столбцы";
                viewMenu.Style=viewOptions?CommandStyle.Standard:CommandStyle.Quiet;
                viewMenu.Size=viewMenu.GetPreferredSize(Size.Empty);
                sheets.CurrentTab = parameterView==ParameterView.Sheets;
                tubes.CurrentTab = parameterView==ParameterView.Tubes;
                both.CurrentTab = parameterView==ParameterView.All;
                bool wideEnough=width>=this.Dp(830);
                showPreview.Checked=wideEnough && !EditingParameters && (preferredPreview ?? true);
                bool show=expandedPreview || !EditingParameters && showPreview.Checked && wideEnough;
                int pane=previewWidth is int stored ? this.Dp(stored) : Math.Min(this.Dp(460), Math.Max(this.Dp(244),(int)(width*.30)));
                pane=Math.Max(this.Dp(170),Math.Min(pane,width-this.Dp(410)));
                center.ColumnStyles[0].Width=show ? expandedPreview ? width : pane : 0;
                center.ColumnStyles[1].Width=show && !expandedPreview ? this.Dp(10) : 0;
                side.Visible=show;
                grip.Visible=show && !expandedPreview;
                table.Visible=!expandedPreview;
                ResizeReading();
                UpdateActions();
                Strip(tools, 2, details ? ArrangeSearch(width) : 0);
            }
            finally { layout.ResumeLayout(); resizing=false; }
        }
        resizeTools=ResizeContents;
        // Background checks can change the count without a resize or a new search.
        onlyIssues.SizeChanged += (_, _) => { if (tools.Visible) ResizeContents(); };
        int? gripOffset = null;
        grip.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || e.Clicks != 1) return;
            gripOffset = e.X;
            grip.Capture = true;
            grip.Invalidate();
        };
        grip.MouseCaptureChanged += (_, _) =>
        {
            if (!grip.Capture && gripOffset.HasValue)
            {
                gripOffset = null;
                if (previewWidth.HasValue) PreviewWidthChanged?.Invoke((int)Math.Round(grip.Left * 96d / this.Dp(96)));
            }
            grip.Invalidate();
        };
        grip.MouseMove += (_, e) =>
        {
            if (!gripOffset.HasValue || !grip.Capture) return;
            previewWidth = (int)Math.Round((grip.Left + e.X - gripOffset.Value) * 96d / this.Dp(96));
            ResizeContents();
        };
        grip.DoubleClick += (_, _) => { previewWidth = null; ResizeContents(); PreviewWidthChanged?.Invoke(0); };
        layout.SizeChanged += (_, _) => ResizeContents();
        showPreview.Click += (_,_) =>
        {
            bool requested=showPreview.Checked;
            if (EditingParameters) ChangeParameters(ParameterView.Off);
            if (center.Width<this.Dp(830))
            {
                preview.ToggleExpand();
                return;
            }
            preferredPreview=requested;
            ResizeContents();
            ViewChanged?.Invoke();
        };
        view.SelectedIndexChanged += (_,_) => { SwitchView(); ViewChanged?.Invoke(); };
        units.SelectedIndexChanged += (_,_) => { InvalidateReports(); RefreshAmounts(); ViewChanged?.Invoke(); };
        detailed.CheckedChanged += (_,_) =>
        {
            ShowApplicableColumns();
            FitColumns();
            table.Invalidate();
            ViewChanged?.Invoke();
        };
        search.TextChanged += (_, _) => { if (!filling) UpdateTree(); };
        resetSearch.Click += (_, _) => { search.Clear(); search.Focus(); };
        search.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (matches.Count == 0) return;
            int next = matches.IndexOf(table.CurrentRow) + (e.Shift ? -1 : 1);
            table.CurrentCell = matches[(next + matches.Count) % matches.Count].Cells["name"];
        };
        preview.ExpandRequested += (_,_) =>
        {
            expandedPreview=!expandedPreview;
            preview.Expanded=expandedPreview;
            ResizeContents();
            if (expandedPreview) preview.Focus(); else table.Focus();
        };
        ResizeContents();
    }
}
