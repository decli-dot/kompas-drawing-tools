using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPage : TabPage
{
    private readonly Label title = Caption("Откройте сборку в КОМПАСе", Body);
    private readonly Label totals = Caption("", Small, Muted);
    private readonly Label status = Caption("", Small, Muted);
    private readonly Label detail = Caption("", Small, Muted);
    private readonly ComboBox units = Choice();
    private readonly ComboBox view = Choice();
    private bool Summary => view.SelectedIndex == 1;
    private readonly TextBox search = new TextBox();
    private readonly CommandButton resetSearch = new CommandButton("×", style: CommandStyle.Quiet)
        { AccessibleName = "Очистить поиск", Visible = false };
    private readonly OptionCheck showPreview = new OptionCheck("Предпросмотр") { Checked = true };
    private readonly OptionCheck showColumns = new("Параметры выгрузки")
    {
        AccessibleDescription = "Показать или скрыть столбцы параметров. Установленные флажки сохраняют действие."
    };
    private readonly AssemblyPreview preview = new AssemblyPreview();
    private readonly Font sectionFont = new Font(Strong, FontStyle.Underline);
    private readonly TextBox folder = new TextBox();
    private readonly CommandButton browse = new CommandButton("Выбрать…");
    private readonly CommandButton refresh = new CommandButton("Обновить состав", Glyph.Refresh);
    private readonly CommandButton open = new CommandButton("Открыть сборку…");
    private readonly CommandButton export = new CommandButton("Выгрузить выбранное");
    private readonly CommandButton exportAll = new CommandButton("Выгрузить всё", style: CommandStyle.Accent);
    private readonly CommandButton report = new CommandButton("Отчёт", style: CommandStyle.Quiet) { Enabled = false };
    private readonly CommandButton selectIges = new CommandButton("Все трубы", style: CommandStyle.Quiet);
    private readonly CommandButton selectDxf = new CommandButton("Все листы", style: CommandStyle.Quiet);
    private readonly CommandButton selectAll = new CommandButton("Выбрать все", style: CommandStyle.Quiet);
    private readonly CommandButton found = new CommandButton("Выбрать найденные", style: CommandStyle.Quiet) { Visible = false };
    private readonly CommandButton clear = new CommandButton("Снять все", style: CommandStyle.Quiet);
    private readonly CommandButton expand = new CommandButton("Свернуть", style: CommandStyle.Quiet);
    private readonly HashSet<ComponentRow> selected = new();
    private readonly HashSet<ComponentNode> collapsed = new();
    private readonly Dictionary<ComponentNode, DataGridViewRow> headings = new();
    private readonly List<DataGridViewRow> matches = new();
    private DataGridViewRow? beforeSearch;
    private bool filtering;
    private bool Volume => units.SelectedIndex == 1;
    private string productKey = "";
    private readonly AssemblyGrid table = new();
    private readonly ContextMenuStrip commandMenu = new() { Font = Body };
    private readonly List<string> log = new();
    private AssemblyComposition? composition;
    private CancellationTokenSource? operation;
    private CancellationTokenSource? measuring;
    private Action? afterMeasurement;
    private bool expandedPreview;
    private bool filling, started, closeAfter;

    internal bool Busy => operation != null;
    internal bool Measuring => measuring != null || preview.BuildingSheet;
    internal void CancelAndClose()
    {
        closeAfter = true;
        preview.Paused = true;
        operation?.Cancel();
        measuring?.Cancel();
    }

    internal bool CanClose()
    {
        if (ConfirmLayoutChanges("Выход из программы")) return true;
        closeAfter = false;
        SetBusyState();
        return false;
    }
    internal void PauseMeasurement(Action onPaused)
    {
        afterMeasurement = onPaused;
        preview.Paused = true;
        measuring?.Cancel();
    }

    private void AfterDocumentsClosed()
    {
        if (Measuring || Busy) return;
        var paused = afterMeasurement;
        afterMeasurement = null;
        if (closeAfter) FindForm()?.Close();
        else if (paused != null) paused();
        else MeasureMissingSheets();
    }

    // WinForms still needs the popup handle after Closed returns. Keep the
    // menu alive with this page and replace only its commands between uses.
    private ContextMenuStrip PrepareMenu()
    {
        if (commandMenu.Visible) commandMenu.Close();
        for (int i = commandMenu.Items.Count - 1; i >= 0; i--)
            commandMenu.Items[i].Dispose();
        return commandMenu;
    }

    internal AssemblyPage(int savedWidth = 0, string? settingsFolder = null, bool autosave = true,
        bool hideExportColumns = false) : base("Состав изделия")
    {
        recoveryRoot = settingsFolder;
        production.LayoutAutosave = autosave;
        Name = "assembly";
        BackColor = Canvas;
        Font = Body;
        var layout = Grid(1, 4);
        Rows(layout, 56, 0, 46, 48);
        Controls.Add(layout);

        var header = Grid(6, 1);
        Rows(header, 0);
        open.Anchor = refresh.Anchor = AnchorStyles.Right;
        open.Margin = new Padding(0, 0, 8, 0);
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 26));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 83));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 91));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(Caption(Glyph.Document, Icons, Muted), 0, 0);
        header.Controls.Add(title, 1, 0);
        var unitLabel = Caption("Материалы", Body);
        header.Controls.Add(unitLabel, 2, 0);
        units.Items.AddRange(new object[] { "кг", "м³" });
        units.SelectedIndex = 0;
        units.SelectedIndexChanged += (_, _) => RefreshAmounts();
        header.Controls.Add(new InputField(units, "Единицы раздела Материалы") { Margin = new Padding(0, 11, 18, 11) }, 3, 0);
        header.Controls.Add(open, 4, 0);
        header.Controls.Add(refresh, 5, 0);
        header.SizeChanged += (_, _) =>
        {
            bool small = header.Width < this.Dp(695);
            unitLabel.Visible = !small;
            header.ColumnStyles[2].Width = small ? 0 : this.Dp(83);
            refresh.Text = small ? "" : "Обновить состав";
            refresh.AccessibleName = "Обновить состав";
            refresh.Size = refresh.GetPreferredSize(Size.Empty);
            open.Text = header.Width < this.Dp(540) ? "Открыть…" : "Открыть сборку…";
            open.Size = open.GetPreferredSize(Size.Empty);
        };
        var top = Grid(2, 2);
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 282));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        top.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        view.Items.AddRange(new object[] { "Конструкторская спецификация", "Сводный состав изделия" });
        view.SelectedIndex = 0;
        var chooser = new InputField(view, "Вид таблицы") { Margin = new Padding(0, 11, 16, 11) };
        top.Controls.Add(chooser, 0, 1);
        top.Controls.Add(header, 1, 1);
        void SizeHeader()
        {
            bool wrap = layout.Width < this.Dp(940);
            top.SuspendLayout();
            top.SetColumnSpan(chooser, 1);
            top.SetColumnSpan(header, 1);
            top.SetRow(chooser, wrap ? 0 : 1);
            top.SetColumn(header, wrap ? 0 : 1);
            top.SetColumnSpan(chooser, wrap ? 2 : 1);
            top.SetColumnSpan(header, wrap ? 2 : 1);
            chooser.Margin = wrap ? new Padding(0, this.Dp(5), 0, this.Dp(1)) :
                new Padding(0, this.Dp(11), this.Dp(16), this.Dp(11));
            top.RowStyles[0].Height = wrap ? this.Dp(40) : 0;
            layout.RowStyles[0].Height = expandedPreview ? 0 : this.Dp(wrap ? 96 : 56);
            top.ResumeLayout();
        }
        layout.SizeChanged += (_, _) => SizeHeader();
        layout.Controls.Add(top, 0, 0);

        var panel = new SurfacePanel(Surface) { Dock = DockStyle.Fill, Padding = new Padding(12, 4, 12, 4) };
        var contents = Grid(1, 3);
        Rows(contents, 44, 0, 44);
        var tools = Grid(12, 1);
        Rows(tools, 0);
        selectAll.Anchor = selectIges.Anchor = selectDxf.Anchor = clear.Anchor = expand.Anchor = AnchorStyles.Right;
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 53));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 7; i++) tools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var visibility = Grid(2, 1);
        Rows(visibility, 0);
        visibility.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 155));
        visibility.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        visibility.Controls.Add(showPreview, 0, 0);
        visibility.Controls.Add(showColumns, 1, 0);
        tools.Controls.Add(visibility, 0, 0);
        var optionsTip = new ToolTip();
        optionsTip.SetToolTip(showColumns, showColumns.AccessibleDescription);
        Disposed += (_, _) => optionsTip.Dispose();
        showColumns.Checked = !hideExportColumns;
        showColumns.CheckedChanged += (_, _) =>
        {
            table.EndEdit();
            ShowApplicableColumns();
            table.HorizontalScrollingOffset = 0;
            ExportColumnsChanged?.Invoke(showColumns.Checked);
        };
        tools.Controls.Add(Caption("Поиск", Body), 1, 0);
        tools.Controls.Add(new InputField(search, "Поиск по дереву") { Margin = new Padding(0, 4, 0, 7) }, 2, 0);
        tools.Controls.Add(resetSearch, 3, 0);
        totals.Padding = new Padding(12, 0, 0, 0);
        tools.Controls.Add(totals, 4, 0);
        tools.Controls.Add(found, 5, 0);
        found.Anchor = AnchorStyles.Right;
        found.Click += (_, _) => SetColumn("select", true, true);
        tools.Controls.Add(selectAll, 6, 0);
        tools.Controls.Add(selectDxf, 7, 0);
        tools.Controls.Add(selectIges, 8, 0);
        tools.Controls.Add(clear, 9, 0);
        tools.Controls.Add(expand, 10, 0);
        var more = new CommandButton("⋯", style: CommandStyle.Quiet) { AccessibleName = "Действия с деревом" };
        more.Click += (_, _) =>
        {
            var menu = PrepareMenu();
            if (!showColumns.Visible)
            {
                var toggle = new ToolStripMenuItem(showColumns.Text) { Checked = showColumns.Checked,
                    ToolTipText = showColumns.AccessibleDescription, Enabled = showColumns.Enabled };
                toggle.Click += (_, _) => showColumns.Checked = !showColumns.Checked;
                menu.Items.Add(toggle);
                menu.Items.Add(new ToolStripSeparator());
            }
            foreach (var action in new[] { found, selectAll, selectDxf, selectIges, clear, expand })
            {
                if (action == expand && (expand.Visible || Summary || filtering) ||
                    action == found && (!filtering || found.Visible)) continue;
                var entry = menu.Items.Add(action.Text);
                entry.Enabled = action.Enabled;
                entry.Click += (_, _) =>
                {
                    if (action == expand) ToggleAll();
                    else if (action == found) SetColumn("select", true, true);
                    else if (action == clear || action == selectAll) SetColumn("select", action == selectAll);
                    else SelectParts(action == selectDxf);
                };
            }
            menu.Show(more, 0, more.Height);
        };
        tools.Controls.Add(more, 11, 0);
        contents.Controls.Add(tools, 0, 0);
        BuildTable();
        var center = Grid(3, 1);
        Rows(center, 0);
        center.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        center.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 10));
        center.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var grip = new Panel { Cursor = Cursors.VSplit, Dock = DockStyle.Fill, Margin = Padding.Empty,
            AccessibleName = "Ширина предпросмотра" };
        grip.Paint += (_, e) =>
        {
            using var pen = new Pen(grip.Capture ? Accent : InputBorder, this.Dp(2));
            int mid = grip.Height / 2;
            e.Graphics.DrawLine(pen, grip.Width / 2, mid - this.Dp(19), grip.Width / 2, mid + this.Dp(19));
        };
        center.Controls.Add(preview, 0, 0);
        preview.SheetClosed += AfterDocumentsClosed;
        preview.SheetStatus += (item, message) =>
        {
            item.PreviewProblem = message;
            RefreshPreviewStatus(item);
        };
        center.Controls.Add(grip, 1, 0);
        center.Controls.Add(table, 2, 0);
        contents.Controls.Add(center, 0, 1);
        bool? userPreview = null;
        int? previewWidth = savedWidth is >= 148 and <= 10000 ? this.Dp(savedWidth) : null;
        bool overlay = false;
        void ResizeContents()
        {
            int width = center.Width;
            bool full = width >= this.Dp(filtering ? 1350 : 1220);
            bool compact = width < this.Dp(filtering ? 1150 : 950);
            bool inline = width >= this.Dp(640);
            showColumns.Visible = inline;
            totals.Visible = full;
            tools.ColumnStyles[4].Width = full ? 48 : 0;
            selectAll.Visible = selectIges.Visible = selectDxf.Visible = clear.Visible = !compact;
            more.Visible = compact;
            expand.Visible = !Summary && !filtering && width >= this.Dp(495);
            found.Visible = filtering && width >= this.Dp(825);
            if (userPreview == null) showPreview.Checked = width >= this.Dp(850);
            int pane = previewWidth ?? Math.Min(this.Dp(415), Math.Max(this.Dp(200), (int)(width * .235)));
            pane = Math.Max(this.Dp(148), Math.Min(pane, width - this.Dp(200)));
            tools.ColumnStyles[0].Width = this.Dp(inline ? 340 : 155);
            center.ColumnStyles[0].Width = showPreview.Checked ? expandedPreview ? width : pane : 0;
            center.ColumnStyles[1].Width = showPreview.Checked && !expandedPreview ? this.Dp(11) : 0;
            table.Visible = !expandedPreview;
            preview.Visible = showPreview.Checked;
        }
        view.SelectedIndexChanged += (_, _) => { SwitchView(); ResizeContents(); };
        resizeTools = ResizeContents;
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
                if (previewWidth.HasValue) PreviewWidthChanged?.Invoke((int)Math.Round(grip.Left * 96d / DeviceDpi));
            }
            grip.Invalidate();
        };
        grip.MouseMove += (_, e) =>
        {
            if (!gripOffset.HasValue || !grip.Capture) return;
            previewWidth = grip.Left + e.X - gripOffset.Value;
            ResizeContents();
        };
        grip.DoubleClick += (_, _) => { previewWidth = null; ResizeContents(); PreviewWidthChanged?.Invoke(0); };
        center.SizeChanged += (_, _) => ResizeContents();
        showPreview.Click += (_, _) =>
        {
            userPreview = showPreview.Checked;
            if (showPreview.Checked && center.Width < this.Dp(975))
            {
                overlay = true;
                preview.ToggleExpand();
            }
            ResizeContents();
            ShowDetail(false);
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
        detail.Cursor = Cursors.Hand;
        detail.Click += (_, _) => ShowDetail();
        contents.Controls.Add(detail, 0, 2);
        void SizeDetails()
        {
            bool visible = !expandedPreview && contents.Height >= this.Dp(240);
            detail.Visible = visible;
            contents.RowStyles[2].Height = visible ? this.Dp(44) : 0;
        }
        contents.SizeChanged += (_, _) => SizeDetails();
        panel.Controls.Add(contents);
        layout.Controls.Add(panel, 0, 1);

        var path = Grid(7, 1);
        Rows(path, 0);
        browse.Anchor = AnchorStyles.Right;
        path.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 68));
        path.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        path.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        path.Controls.Add(Caption("Папка", Body), 0, 0);
        path.Controls.Add(new InputField(folder, "Папка выгрузки") { Margin = new Padding(0, 12, 8, 8) }, 1, 0);
        path.Controls.Add(browse, 2, 0);
        AddProductionCommands(path);
        layout.Controls.Add(path, 0, 2);
        var footer = Grid(4, 2);
        footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        report.Anchor = export.Anchor = exportAll.Anchor = AnchorStyles.Right;
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        export.Margin = new Padding(0, 0, 8, 0);
        var feedback = BuildFeedback();
        footer.Controls.Add(feedback, 0, 1);
        footer.Controls.Add(report, 1, 1);
        footer.Controls.Add(export, 2, 1);
        footer.Controls.Add(exportAll, 3, 1);
        footer.SizeChanged += (_, _) =>
        {
            UpdateActions();
            bool narrow = footer.Width < this.Dp(905);
            if ((footer.GetRow(feedback) == 0) == narrow) return;
            footer.SuspendLayout();
            footer.SetColumnSpan(feedback, 1);
            footer.SetRow(feedback, narrow ? 0 : 1);
            footer.SetColumnSpan(feedback, narrow ? 4 : 1);
            footer.RowStyles[0].Height = narrow ? this.Dp(22) : 0;
            if (!expandedPreview) layout.RowStyles[3].Height = this.Dp(narrow ? 70 : 48);
            footer.ResumeLayout();
        };
        layout.Controls.Add(footer, 0, 3);

        preview.ExpandRequested += (_, _) =>
        {
            expandedPreview = !expandedPreview;
            if (!expandedPreview && overlay)
            {
                overlay = false;
                showPreview.Checked = false;
            }
            userPreview = showPreview.Checked;
            layout.SuspendLayout();
            contents.SuspendLayout();
            top.Visible = tools.Visible = detail.Visible = path.Visible = footer.Visible = !expandedPreview;
            int RowHeight(int pixels) => expandedPreview ? 0 : this.Dp(pixels);
            SizeHeader();
            layout.RowStyles[2].Height = RowHeight(46);
            layout.RowStyles[3].Height = RowHeight(layout.Width < this.Dp(905) ? 70 : 48);
            contents.RowStyles[0].Height = RowHeight(44);
            SizeDetails();
            contents.ResumeLayout();
            layout.ResumeLayout();
            preview.Expanded = expandedPreview;
            ResizeContents();
            if (expandedPreview) preview.Focus();
            else table.Focus();
        };
        refresh.Click += (_, _) => RefreshComposition();
        open.Click += (_, _) => ChooseAssembly();
        browse.Click += (_, _) => ChooseFolder();
        selectIges.Click += (_, _) => SelectParts(false);
        selectDxf.Click += (_, _) => SelectParts(true);
        selectAll.Click += (_, _) => SetColumn("select", true);
        clear.Click += (_, _) => SetColumn("select", false);
        expand.Click += (_, _) => ToggleAll();
        export.Click += (_, _) => Export(false);
        exportAll.Click += (_, _) => { if (Busy) operation!.Cancel(); else Export(true); };
        report.Click += (_, _) => ContentDialog.Inform(this, "Отчёт о выгрузке", string.Join("\r\n\r\n", log));
        status.Click += (_, _) => { if (status.Text.Length > 0) ContentDialog.Inform(this, Text, status.Text); };
        SetBusyState();
    }

    internal event Action<int>? PreviewWidthChanged;
    internal event Action<bool>? ExportColumnsChanged;
    private readonly Action resizeTools;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            measuring?.Cancel();
            commandMenu.Dispose();
            sectionFont.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (expandedPreview && (keyData == (Keys.Control | Keys.F) || keyData == (Keys.Control | Keys.O)))
            preview.ToggleExpand();
        if (keyData == (Keys.Control | Keys.F) && search.Enabled)
        {
            search.Focus();
            search.SelectAll();
            return true;
        }
        if (keyData == Keys.Escape && expandedPreview) { preview.ToggleExpand(); return true; }
        if (keyData == Keys.Escape && search.TextLength > 0 && search.Enabled)
        {
            search.Clear();
            return true;
        }
        if (keyData == Keys.Escape && onlyIssues.Checked && onlyIssues.Enabled)
        {
            onlyIssues.Checked = false;
            return true;
        }
        if (keyData == (Keys.Control | Keys.O) && open.Enabled) { ChooseAssembly(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void BuildTable()
    {
        table.Dock = DockStyle.Fill;
        table.Margin = Padding.Empty;
        table.AccessibleName = "Состав изделия и форматы выгрузки";
        table.BackgroundColor = Surface;
        table.BorderStyle = BorderStyle.None;
        table.GridColor = Border;
        table.CellBorderStyle = DataGridViewCellBorderStyle.Single;
        table.AllowUserToAddRows = table.AllowUserToDeleteRows = table.AllowUserToResizeRows = false;
        table.EnableHeadersVisualStyles = table.RowHeadersVisible = table.MultiSelect = false;
        table.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        table.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        table.ColumnHeadersHeight = this.Dp(51);
        table.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        table.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Subtle, ForeColor = Ink,
            Font = Strong, WrapMode = DataGridViewTriState.False };
        table.DefaultCellStyle = new DataGridViewCellStyle { BackColor = Surface, ForeColor = Ink, Font = Body,
            SelectionBackColor = Blend(Surface, Accent, .16f), SelectionForeColor = Ink };
        table.RowTemplate.MinimumHeight = this.Dp(31);
        table.RowTemplate.Height = this.Dp(32);
        table.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders;
        AddCheckColumn("select", "Выбор", "Выбрать позиции для выгрузки");

        void Column(string name, string label)
        {
            var column = new DataGridViewTextBoxColumn { Name = name, HeaderText = label,
                ReadOnly = true, SortMode = name is "mark" or "name" or "drawing" or "material" or "result"
                    ? DataGridViewColumnSortMode.Programmatic : DataGridViewColumnSortMode.NotSortable };
            table.Columns.Add(column);
        }
        Column("mark", "Обозначение");
        Column("name", "Наименование");
        AddCheckColumn("angles", "Углы", "Стрелки направления и углы гиба, отличные от 90°. Для прямых углов остаются стрелки");
        AddCheckColumn("rightAngles", "+90°", "Показывать также число 90 на прямых гибах. Включает столбец «Углы»");
        AddCheckColumn("marking", "Маркировка", "Маркировать обозначение");
        AddCheckColumn("frw", "FRW", "Сервисный режим · DXF + FRW");
        AddCheckColumn("chamfers", "Без фасок", "Исключить фаски для IGES или взять контур круглой детали без фасок для DXF");
        AddCheckColumn("allowance", "Припуски", "Фланцы. По диаметру снаружи +2 мм, в центре −2 мм. При отверстии меньше 40 мм снаружи без припуска. До М10 включительно только оси");
        AddCheckColumn("maximum", "Макс. S", "DXF по максимальной толщине без ступеней и фасок. Сохраняются сквозные отверстия");
        AddCheckColumn("threads", "Без резьб", "Удалять резьбы при экспорте IGES. Диаметр может измениться.");
        table.Columns["allowance"].Visible = table.Columns["maximum"].Visible = table.Columns["threads"].Visible = table.Columns["chamfers"].Visible = false;
        Column("drawing", "БЧ");
        Column("local", "Кол.");
        Column("qty", "Всего");
        Column("size", "Габариты, мм");
        Column("material", "Материал");
        Column("result", "Выгрузка");
        table.SizeChanged += (_, _) =>
        {
            // Keep the branch controls on screen when the grid must scroll.
            int index = table.Width < this.Dp(680) ? 1 : 2;
            if (index == 1) table.Columns["mark"].Frozen = false;
            if (table.Columns["name"].DisplayIndex != index) table.Columns["name"].DisplayIndex = index;
            if (index == 2) table.Columns["mark"].Frozen = table.Width >= this.Dp(760);
            AdjustWrappedColumns();
        };
        foreach (string name in new[] { "name", "material", "result" })
        {
            table.Columns[name].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            table.Columns[name].DefaultCellStyle.Padding = new Padding(this.Dp(4), this.Dp(3), this.Dp(4), this.Dp(3));
        }
        table.Columns["material"].DefaultCellStyle.Font = Small;
        table.Columns["size"].DefaultCellStyle.Font = Small;
        table.Columns["size"].ToolTipText = "Развёртка по осям X × Y или длина профиля, мм";
        table.Columns["result"].DefaultCellStyle.Font = Small;
        table.Columns["mark"].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        table.Columns["drawing"].ToolTipText = "Без чертежа · тела металлоконструкций в сборке";
        table.Columns["local"].ToolTipText = "Количество в одном экземпляре родительской сборки";
        table.Columns["qty"].ToolTipText = "Количество во всей сборке, включая повторные вхождения";
        foreach (string name in new[] { "local", "qty", "drawing", "size", "result" })
        {
            table.Columns[name].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            table.Columns[name].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
        }
        table.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (table.IsCurrentCellDirty) table.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        ConfigureColumnActions();
        table.CopyFailed += problem => Message(problem, true);
        // SelectionChanged can still expose the previous CurrentRow.
        table.CurrentCellChanged += (_, _) => { if (!filling) ShowDetail(false); };
        table.CellClick += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex != table.Columns["name"].Index ||
                table.Rows[e.RowIndex].Tag is not ComponentNode node) return;
            if (node.Children.Count == 0 || filtering || Summary) return;
            if (!collapsed.Add(node)) collapsed.Remove(node);
            UpdateTree();
        };
        table.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && table.Columns[e.ColumnIndex] is not DataGridViewCheckBoxColumn &&
                table.Rows[e.RowIndex].Tag is ComponentNode node &&
                (Summary || e.ColumnIndex != table.Columns["name"].Index || node.Children.Count == 0)) ShowDetail();
        };
        table.KeyDown += (_, e) =>
        {
            if (table.CurrentRow?.Tag is not ComponentNode node ||
                (e.KeyCode != Keys.Left && e.KeyCode != Keys.Right)) return;
            if (node.Children.Count == 0 || filtering || Summary || table.CurrentCell.OwningColumn.Name != "name") return;
            if (e.KeyCode == Keys.Left) collapsed.Add(node);
            else collapsed.Remove(node);
            UpdateTree();
            e.Handled = true;
        };
    }

    private readonly Dictionary<string, int> preferredWidths = new();
    private void AdjustWrappedColumns()
    {
        // Wrap exceptionally long names and status messages before forcing
        // the quantities and dimensions outside the viewport.
        int Budget(int min, int max, double fraction) =>
            Math.Min(this.Dp(max), Math.Max(this.Dp(min), (int)(table.Width * fraction)));
        int Preferred(string column, int limit) =>
            preferredWidths.TryGetValue(column, out int desired) ? Math.Min(limit, desired) : table.Columns[column].Width;
        int name = Preferred("name", Budget(190, 420, .18));
        int result = Preferred("result", onlyIssues.Checked ? Budget(210, 340, .22) : Budget(116, 210, .1));
        int material = Preferred("material", Budget(212, 440, .185));
        int fixedWidth = table.Columns.Cast<DataGridViewColumn>()
            .Where(c => c.Visible && c.Name != "name" && c.Name != "material" && c.Name != "result").Sum(c => c.Width);
        int overflow = fixedWidth + name + material + result + SystemInformation.VerticalScrollBarWidth + 2 - table.Width;
        int Fit(int width, int minimum)
        {
            int trim = Math.Max(0, Math.Min(overflow, width - this.Dp(minimum)));
            overflow -= trim;
            return width - trim;
        }
        table.Columns["name"].Width = Fit(name, 184);
        table.Columns["material"].Width = Fit(material, 212);
        table.Columns["result"].Width = Fit(result, onlyIssues.Checked ? 210 : 108);
    }

    // Measure the rendered lines, including tree indentation and bold section
    // headings. Do not stretch short values to percentages of the window.
    private void FitColumns(params string[] names)
    {
        table.SuspendLayout();
        try
        {
            foreach (DataGridViewColumn col in table.Columns)
            {
                if (col is DataGridViewCheckBoxColumn || names.Length > 0 && !names.Contains(col.Name)) continue;
                int Measure(string s, Font f) => TextRenderer.MeasureText(s, f, Size.Empty,
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
                bool sortable = col.SortMode == DataGridViewColumnSortMode.Programmatic;
                int width = Measure(col.HeaderText, Strong) + this.Dp(sortable ? 30 : 14);
                foreach (DataGridViewRow row in table.Rows)
                {
                    var cell = row.Cells[col.Index];
                    if (cell.Value is not string value || value.Length == 0) continue;
                    var style = cell.InheritedStyle;
                    foreach (string line in value.Split('\n'))
                        width = Math.Max(width, Measure(line, style.Font ?? Body) + style.Padding.Horizontal + this.Dp(11));
                }
                if (col.Name is "name" or "result" or "material") preferredWidths[col.Name] = width;
                else col.Width = Math.Min(width, this.Dp(430));
            }
            AdjustWrappedColumns();
        }
        finally { table.ResumeLayout(); }
    }

    internal void ShowComposition()
    {
        preview.Paused = Busy || closeAfter;
        if (started) { MeasureMissingSheets(); return; }
        started = true;
        RefreshComposition();
    }

    private void ChooseAssembly()
    {
        if (Busy) return;
        using var picker = new OpenFileDialog
        {
            Title = "Открыть сборку в КОМПАС-3D",
            Filter = "Сборки КОМПАС-3D (*.a3d)|*.a3d",
            CheckFileExists = true, Multiselect = false, RestoreDirectory = true,
            AutoUpgradeEnabled = true, DefaultExt = "a3d"
        };
        if (composition != null && File.Exists(composition.Product.FileName))
            picker.InitialDirectory = Path.GetDirectoryName(composition.Product.FileName);
        if (picker.ShowDialog(this) == DialogResult.OK) OpenAssembly(picker.FileName);
    }

    internal void OpenAssembly(string file)
    {
        ReadComposition("Открытие сборки", "Открытие сборки в КОМПАСе…", token =>
        {
            using var session = new KompasAssembly(launch: true);
            return session.OpenAssembly(file, token);
        });
    }

    private void RefreshComposition()
    {
        ReadComposition("Обновление состава", "Чтение активной сборки…", token =>
        {
            using var session = new KompasAssembly();
            return session.Read(token);
        });
    }

    internal void ReadComposition(string action, string message, Func<CancellationToken, AssemblyComposition> read,
        string? folderToSearch = null)
    {
        if (Busy || !ConfirmLayoutChanges(action)) return;
        // Keep the current tree, selections and all layouts until the read succeeds.
        Run(message, token =>
        {
            var data = read(token);
            return (data, search: ModelLinkSearch.Find(data, token, folderToSearch));
        }, result =>
        {
            if (closeAfter || operation!.IsCancellationRequested) { Message("Чтение отменено."); return; }
            searchFolder = folderToSearch;
            Display(result.data, offerRecovery: false);
            OfferLinks(result.data, result.search, true);
        }, "Чтение отменено.");
    }

    internal void Display(AssemblyComposition? data, bool offerRecovery = true)
    {
        filling = true;
        if (data?.Product.Key!=productKey) production.Formats=Array.Empty<SheetFormat>();
        composition = data;
        history.Clear();
        coverage="Текущий состав и доступные результаты. Для новой проверки выберите «Производство → Проверить и сообщить об ошибке…».";
        lastLayout = null;
        corrections.Clear();
        selected.Clear();
        optionsByItem.Clear();
        if (data!=null) foreach (var row in data.Rows)
            if (row.Flange!=null) row.Dimensions=row.Flange.Dimensions(true);
        if (data!=null) foreach (var row in data.Rows.Where(r=>r.Blank!=null))
        {
            row.PrepareBlank=false;
            row.Dimensions="";
        }
        ResetSort();
        collapsed.Clear();
        beforeSearch = null;
        filtering = false;
        review.Clear();
        onlyIssues.Checked = false;
        search.Clear();
        preview.SetItem(null, null);
        log.Clear();
        results.Clear();
        ClearIssues();
        title.Text = data?.Product.Description ?? "Активная сборка";
        if (data?.Omitted.Length>0) title.Text+=" · Замены · исключено позиций "+data.Omitted.Length;
        if (data != null)
        {
            if (productKey != data.Product.Key || string.IsNullOrWhiteSpace(folder.Text))
            {
                productKey = data.Product.Key;
                string parent = File.Exists(data.Product.FileName) ? Path.GetDirectoryName(data.Product.FileName)! :
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                folder.Text = ExportFiles.ProductFolder(parent, data.Product);
                folder.Select(folder.TextLength, 0);
                folder.ScrollToCaret();
            }
        }
        RebuildRows(data);
        if (data != null && offerRecovery) OfferRecovery(data);
        SetBusyState();
    }

    private void AddNode(ComponentNode node)
    {
        var item = node.Item;
        string size = item.CanDxf && item.Dimensions.Length == 0 ? "…" :
            item.CanIges && item.Dimensions.Length == 0 ? "н/д" : item.Dimensions;
        int index = table.Rows.Add(selected.Contains(item), item.Marking, item.DisplayName,
            Checked(item, "angles"), Checked(item, "rightAngles"), Checked(item, "marking"), Checked(item, "frw"),
            Checked(item, "chamfers"), Checked(item, "allowance"), Checked(item, "maximum"), Checked(item, "threads"), item.NoDrawing ? "БЧ" : "",
            item.CountText(node.InParent, Volume), item.CountText(item.Quantity, Volume), size, item.FullMaterial, InitialStatus(item));
        var row = table.Rows[index];
        row.Tag = node;
        if (!rowsByItem.TryGetValue(item, out var occurrences))
            rowsByItem.Add(item, occurrences = new List<DataGridViewRow>());
        occurrences.Add(row);
        foreach (var column in OptionFlags.Keys)
        {
            bool available = Eligible(item, column);
            row.Cells[column].ReadOnly = !available;
            row.Cells[column].ToolTipText = available ? (string)table.Columns[column].Tag : "";
            if (column=="allowance" && item.Flange!=null)
                row.Cells[column].ToolTipText=item.Flange.Summary(true)+"\n"+item.Flange.Summary(false);
        }
        if (!item.CanIges && !item.CanDxf) row.Cells[0].ReadOnly = true;
        else
        {
            row.Cells[0].ToolTipText = ExportFiles.Stem(item) + (item.CanDxf ? ".dxf" : ".igs");
            row.Cells["result"].Style.ForeColor = Accent;
        }
        if (!Summary && node.Children.Count > 0)
        {
            row.DefaultCellStyle.BackColor = Subtle;
            row.Cells["name"].Style.Font = Strong;
            row.Cells["mark"].Style.Font = Strong;
        }
        row.Cells["name"].Style.Padding = new Padding(
            this.Dp(Summary ? 5 : 13 * node.Depth + (node.Children.Count > 0 ? 4 : 20)), this.Dp(3), this.Dp(3), this.Dp(3));
        row.Cells["name"].ToolTipText = Summary ? item.TypeName : node.Path;
        row.Cells["mark"].ToolTipText = item.FileName;
        row.Cells["material"].ToolTipText = MaterialText(item);
        if (item.Section == SpecificationSection.Materials)
        {
            foreach (string column in new[] { "local", "qty" })
            {
                row.Cells[column].Style.Font = Small;
                row.Cells[column].Style.WrapMode = DataGridViewTriState.True;
                row.Cells[column].Style.ForeColor = Accent;
            }
        }
        row.Cells["result"].ToolTipText = item.Status;
        if (HasIssue(item)) row.Cells["result"].Style.ForeColor = Warning;
        if (results.TryGetValue(item, out var result)) ShowResult(row, result);
        if (Summary) return;
        foreach (var group in Sections(node))
        {
            var header = table.Rows[table.Rows.Add(false, "", group.First().Item.SectionTitle)];
            header.Tag = node.Depth + 1;
            header.ReadOnly = true;
            header.DefaultCellStyle.BackColor = Blend(Surface, Accent, .055f);
            var heading = header.Cells["name"];
            heading.Style.Font = sectionFont;
            heading.Style.Padding = new Padding(this.Dp(13 * (node.Depth + 1) + 4), this.Dp(3), 0, this.Dp(3));
            foreach (var child in DefaultOrder(group))
            {
                headings.Add(child, header);
                AddNode(child);
            }
        }
    }

    private string InitialStatus(ComponentRow item)
    {
        string format = item.CanDxf ? "DXF" : item.CanIges ? "IGES" : "";
        if (review.TryGetValue(item, out var problems) && problems.Count > 0)
            return string.Join("\n", new[] { format, problems[0] }.Where(s => s != ""));
        string status=item.Status;
        if (item.Flange is FlangeBlank flange && item.CanDxf && item.Warning.Length==0)
            status=flange.Summary(Checked(item,"allowance"));
        return string.Join("\n", new[] { format, status, item.PreviewProblem }.Where(s => s.Length > 0));
    }

    private void RefreshPreviewStatus(ComponentRow item)
    {
        foreach (var row in Occurrences(item))
        {
            var cell = row.Cells["result"];
            if (results.TryGetValue(item, out var result) && item.PreviewProblem.Length == 0) ShowResult(row, result);
            else
            {
                cell.Value = cell.ToolTipText = InitialStatus(item);
                cell.Style.ForeColor = HasIssue(item) ? Warning : Accent;
            }
        }
        if (table.CurrentRow?.Tag is ComponentNode current && current.Item == item) ShowDetail(false);
    }

    private static ComponentNode Node(DataGridViewRow row) => (ComponentNode)row.Tag;
    private IEnumerable<DataGridViewRow> RowsInTable => table.Rows.Cast<DataGridViewRow>().Where(r => r.Tag is ComponentNode);

    private void RefreshAmounts()
    {
        if (composition == null) return;
        foreach (var row in RowsInTable)
        {
            var node = Node(row);
            if (node.Item.Section != SpecificationSection.Materials) continue;
            row.Cells["local"].Value = node.Item.CountText(node.InParent, Volume);
            row.Cells["qty"].Value = node.Item.CountText(node.Item.Quantity, Volume);
        }
        FitColumns("local", "qty");
        ShowDetail(false);
    }

    private void UpdateTree()
    {
        bool restore = filtering;
        string[] words = search.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        filtering = words.Length > 0 || onlyIssues.Checked;
        if (!restore && filtering) beforeSearch = table.CurrentRow;
        matches.Clear();
        var visible = new HashSet<ComponentNode>();
        var sections = new HashSet<DataGridViewRow>();
        if (filtering)
        {
            foreach (var row in RowsInTable)
            {
                var node = Node(row);
                var item = node.Item;
                if (onlyIssues.Checked && !HasIssue(item)) continue;
                string fields = string.Join(" ", item.DisplayName, item.Marking, item.FullMaterial, item.SectionTitle, item.Dimensions,
                    item.NoDrawing ? "БЧ" : "", item.CanIges ? "IGES" : item.CanDxf ? "DXF" : "");
                if (!words.All(word => fields.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                matches.Add(row);
                for (ComponentNode? n = node; n != null && visible.Add(n); n = Summary ? null : n.Parent)
                    if (headings.TryGetValue(n, out var heading)) sections.Add(heading);
            }
        }
        // Searching opens only the paths to matches. It never alters which
        // branches were collapsed, or the independent export selection.
        filling = true;
        table.SuspendLayout();
        int hiddenBelow = int.MaxValue;
        foreach (DataGridViewRow row in table.Rows)
        {
            if (row.Tag is int sectionDepth)
            {
                row.Visible = filtering ? sections.Contains(row) : sectionDepth <= hiddenBelow;
                continue;
            }
            var node = Node(row);
            row.Visible = filtering ? visible.Contains(node) : Summary || node.Depth <= hiddenBelow;
            if (Summary) continue;
            if (row.Visible) hiddenBelow = collapsed.Contains(node) ? node.Depth : int.MaxValue;
            if (node.Children.Count != 0)
                row.Cells["name"].Value = (filtering ? "" : collapsed.Contains(node) ? "▶  " : "▼  ") + node.Item.DisplayName;
        }
        table.ResumeLayout();
        if (filtering)
            table.CurrentCell = matches.FirstOrDefault()?.Cells["name"];
        else if (restore && beforeSearch?.Visible == true)
            table.CurrentCell = beforeSearch.Cells["name"];
        else if (table.CurrentCell == null && table.Rows.Count > 0)
            table.CurrentCell = table.Rows[0].Cells["name"];
        filling = false;
        resetSearch.Visible = search.TextLength > 0;
        resizeTools();
        totals.Text = filtering ? $"Найдено {matches.Count}" : composition == null ? "" :
            $"Позиций {composition.Rows.Count - 1}  ·  DXF {composition.Rows.Count(r => r.CanDxf)}  ·  IGES {composition.Rows.Count(r => r.CanIges)}";
        expand.Enabled = !Busy && !Summary && !filtering && composition != null;
        expand.Text = collapsed.Count == 0 ? "Свернуть" : "Развернуть";
        expand.Size = expand.GetPreferredSize(Size.Empty);
        ShowApplicableColumns();
        if (!filtering) FitColumns();
        else AdjustWrappedColumns();
        UpdateCheckHeaders();
        ShowSelection();
        ShowDetail(false);
    }

    private void ToggleAll()
    {
        if (Summary || filtering || composition == null) return;
        if (collapsed.Count == 0)
        {
            table.CurrentCell = table.Rows[0].Cells["name"];
            foreach (var node in RowsInTable.Select(Node).Where(n => n.Depth > 0 && n.Children.Count > 0))
                collapsed.Add(node);
        }
        else collapsed.Clear();
        UpdateTree();
    }

    private static string MaterialText(ComponentRow item) =>
        item.FullMaterial.Replace("\n", " / ");

    private void ShowDetail(bool dialog = true)
    {
        if (table.CurrentRow?.Tag is not ComponentNode node)
        {
            preview.SetItem(composition, null);
            detail.Text = filtering && matches.Count == 0
                ? onlyIssues.Checked && search.TextLength == 0
                    ? "Нет строк с замечаниями. Esc возвращает весь состав."
                    : "Совпадений нет. Нажмите Esc, чтобы очистить поиск."
                : "";
            return;
        }
        var item = node.Item;
        preview.SetItem(composition, item, OptionsFor(item));
        var text = new List<string>();
        if (item.PreviewProblem.Length > 0) text.Add(item.PreviewProblem);
        if (review.TryGetValue(item, out var issues)) text.AddRange(issues);
        if (Checked(item,"angles")) text.Add(Checked(item,"rightAngles") ?
            "Стрелки и значения всех углов" : "У прямых гибов только стрелки. Для числа 90 включите «+90°».");
        if (Checked(item, "threads")) text.Add("Без резьбы может измениться диаметр трубы. Проверьте габариты в отчёте.");
        if (item.Flange is FlangeBlank flange) text.Add(flange.Summary(Checked(item,"allowance")));
        if (item.Blank!=null && item.PrepareBlank) text.Add(item.Blank.Description);
        if (item.RoundPart && item.TubeFeatures.Chamfers>0)
            text.Add(Checked(item,"chamfers") ? "IGES без фасок · оригинал сохранит фаски" :
                "IGES с фасками. Для исключения откройте «Производство → Подготовка заготовок…».");
        if (item.Plate != null) text.Add("Пластина БЧ · " + item.Plate.Description);
        else if (item.Dimensions.Length > 0 && item.Dimensions != "н/д")
            text.Add((item.FromSolid ? "Контур реза " : item.CanDxf ? "Развёртка " : "Длина трубы ") + item.Dimensions + " мм");
        if (item.Warning.Length > 0) text.Add(item.Warning);
        if (item.CanIges || item.CanDxf)
            text.Add(ExportFiles.Stem(item) + (item.CanDxf ? ".dxf" : ".igs"));
        if (item.Section == SpecificationSection.Materials)
        {
            text.Add("По материалу на изделие " + composition!.MaterialTotal(item).Format(1, Volume));
            text.Add("На экземпляр " + item.CountText(1, false) + "  ·  " + item.CountText(1, true));
            if (item.Amount.Kg is double kg && item.Amount.M3 is double m3)
                text.Add($"Плотность по модели {kg / m3:0.###} кг/м³");
            if ((Volume ? item.Amount.M3 : item.Amount.Kg) == null)
                text.Add("Нет данных в модели. Проверьте массо-центровочные характеристики.");
        }
        text.Add(item.TypeName + "  ·  " + (Summary ? item.Description : node.Path));
        if (item.TubeFeatures.Threads > 0 || item.TubeFeatures.Chamfers > 0)
            text.Add($"Операций фаски {item.TubeFeatures.Chamfers} · Резьб {item.TubeFeatures.Threads}");
        if (item.FullMaterial.Length != 0 && item.FullMaterial != item.Name) text.Add(MaterialText(item));
        if (item.CanDxf) text.Add(item.FromSolid ? "DXF 1:1 по проверенному контуру тела. Проверьте сторону маркировки." :
            item.Unfold ? "DXF 1:1 по развёртке модели" :
            "DXF 1:1 по наибольшей плоской грани. Проверьте сторону детали.");
        if (!item.FileName.Contains("|")) text.Add(item.FileName);
        if (item.ReportProblem) text.Add(item.Problem);
        if (item.MissingLink) text.Add("Выберите «Производство → Восстановить связи…».");
        if (item.Variant.Length>0) text.Add(item.Variant);
        detail.Text = string.Join("   ·   ", text.Distinct());
        if (dialog) ContentDialog.Inform(this, "Сведения о позиции", item.Description + "\r\n\r\n" + string.Join("\r\n", text.Distinct()));
    }

    private void Message(string text, bool error = false)
    {
        status.ForeColor = error ? Error : Muted;
        SetLiveText(status, text, error);
    }

    private void ChooseFolder()
    {
        var product = composition?.Product;
        if (product == null) return;
        try
        {
            string current = folder.Text.Trim();
            string initial = Directory.Exists(current) ? current : Path.GetDirectoryName(current) ?? "";
            var parent = FolderPicker.Show(this, initial, ExportFiles.Stem(product));
            if (parent == null) return;
            folder.Text = ExportFiles.ProductFolder(parent, product);
            folder.Select(folder.TextLength, 0);
            folder.ScrollToCaret();
        }
        catch (Exception ex) { Message("Не удалось выбрать папку. " + ex.Message, true); }
    }

    private void Export(bool all, HashSet<ComponentRow>? changed = null, bool compared = false)
    {
        var data = composition;
        if (data == null || Busy) return;
        table.EndEdit();
        var choices = data.Rows.Where(row => (changed?.Contains(row) ?? (all || selected.Contains(row))) && (row.CanDxf || row.CanIges))
            .Select(row => new ExportChoice(row, true, true, OptionsFor(row))).ToArray();
        if (choices.Length == 0) return;
        if (string.IsNullOrWhiteSpace(folder.Text)) ChooseFolder();
        if (string.IsNullOrWhiteSpace(folder.Text)) return;
        string target;
        try
        {
            target = ExportFiles.ProductFolder(Path.GetFullPath(folder.Text.Trim()), data.Product);
            folder.Text = target;
            if (all && !compared && production.Versions && AssemblyVersion.Latest(target) is string prior)
            {
                VersionAction(false, prior);
                return;
            }
        }
        catch (Exception ex) { Message(ex.Message, true); return; }
        log.Clear();
        review.Clear();
        onlyIssues.Checked = false;
        ClearIssues();
        results.Clear();
        foreach (var choice in choices)
            if (choice.Row.Warning.Length > 0) warnings.Add((choice.Row, choice.Row.Warning));
        if (all)
        {
            foreach (var skipped in data.Rows.Where(r => r.IsItem && (r.Spec.Sheet || r.Spec.Pipe) &&
                         !r.CanDxf && !r.CanIges))
            {
                warnings.Add((skipped, skipped.Status));
                log.Add("Пропущено · " + skipped.Description + " · " + skipped.Status);
            }
        }
        foreach (var row in RowsInTable)
        {
            var cell = row.Cells["result"];
            cell.Value = cell.ToolTipText = InitialStatus(Node(row).Item);
            var item = Node(row).Item;
            cell.Style.ForeColor = item.Warning.Length > 0 ? Warning : item.CanDxf || item.CanIges ? Accent : Ink;
        }
        void Progress(int index, ExportResult result)
        {
            var component = choices[index].Row;
            if (result.Dimensions.Length != 0) SetDimensions(component, result.Dimensions, "");
            results[component] = result;
            foreach (var row in Occurrences(component)) ShowResult(row, result);
            foreach (var note in result.Warnings) warnings.Add((component, note));
            foreach (var error in result.Errors) errors.Add((component, error));
            string auto = choices[index].Dxf && !component.FromSolid && !component.Unfold ? " · Авторазвёртка, проверьте сторону" : "";
            string warning = component.Warning.Length > 0 ? "\r\nВнимание! " + component.Warning : "";
            log.Add(component.Description + " · " + component.Quantity + " шт." + auto + warning + "\r\n" + result.Details);
            Message($"Выгрузка файлов · {index + 1} из {choices.Length} · {component.Description}");
        }
        var settings = CurrentOptions(data);
        var order = production.ForOrder(!all, Volume);
        order.Edits=corrections.FirstOrDefault(e=>e.Matches(choices.Select(c=>c.Row),order));
        bool track = production.Versions && (all || changed != null);
        Run("Проверка состава перед выгрузкой…", token =>
        {
            using var session = new KompasAssembly();
            int index = 0, files = 0;
            bool ok = true;
            void Status(string value) => Post(() => Message(value));
            bool KeepThreads(ExportChoice choice) => (bool)Invoke(new Func<bool>(() =>
                !closeAfter && !token.IsCancellationRequested && ContentDialog.Ask(this,
                    "Сохранить резьбу в IGES?", choice.Row.Description +
                    "\r\n\r\nПосле упрощения перекрыт сквозной проход. Файл не создан. " +
                    "Повторить выгрузку этой детали с сохранением резьбы? " +
                    (choice.Options.HasFlag(ExportOptions.RemoveChamfers) ? "Удаление фасок останется включённым. " : "") +
                    "При отмене деталь будет пропущена.", "Повторить с резьбой")));
            var flats = new Dictionary<ComponentRow,ExportResult>();
            session.Export(data, choices, target, token, (choice, result) =>
            {
                if (result.Preview!=null)
                {
                    flats[choice.Row]=new ExportResult { Preview=result.Preview, Dimensions=result.Dimensions };
                    flats[choice.Row].Warnings.AddRange(result.Warnings);
                    result.Preview=null;
                }
                files += result.Files.Count;
                ok &= result.Errors.Count == 0;
                int current = index++;
                bool retried = choices[current].Options != choice.Options;
                if (retried) settings[choice.Row] = choice.Options;
                Post(() =>
                {
                    if (retried)
                    {
                        optionsByItem[choice.Row] = choice.Options;
                        SyncChecks("threads", choice.Row);
                    }
                    Progress(current, result);
                });
            }, order, KeepThreads);
            var requested = all ? settings : choices.ToDictionary(c => c.Row, c => settings[c.Row]);
            var docs = session.InspectProduct(data, requested, order.Report, true, token, Status, flats, order.Cards);
            Status("Расчёт раскроя листов и труб…");
            docs.WriteDocuments(target, order, token, true);
            var extra = docs.Output;
            if (track && ok && extra.Errors.Count == 0)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var version = session.Snapshot(data, settings, token, Status);
                    token.ThrowIfCancellationRequested();
                    version.Save(target, extra);
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { extra.Errors.Add("Версия не сохранена · " + ex.Message); }
            }
            return (files, extra, docs.Plan);
        }, result =>
        {
            if (result.Plan is { Sheets: >0 }) Remember(result.Plan);
            if (result.Plan!=null)
                foreach (var note in result.Plan.Notes) warnings.Add((note.Item.Row,note.Note));
            CompleteFiles(result.extra, result.files);
            int missed = result.Plan?.Missed ?? 0;
            if (missed > 0 || errors.Count > 0)
            {
                var summary = $"Создано файлов деталей {result.files} · ошибок {errors.Count} · вне раскроя {missed} шт.";
                var details = errors.Select(e => e.Item.Description + " · " + e.Text)
                    .Concat(result.Plan?.Notes.Where(n => n.Omitted).Select(n =>
                        n.Item.Row.Description + " · " + n.Item.Row.Quantity + " шт. · " + n.Note) ?? Array.Empty<string>());
                string notice = summary + "\r\n\r\n" + string.Join("\r\n", details.Distinct());
                log.Insert(0, notice);
                if (!closeAfter && Visible) ContentDialog.Inform(this, "Комплект неполный", notice);
            }
        });
    }

    private void SetBusyState()
    {
        inspect.Enabled = productionMenu.Enabled = onlyIssues.Enabled = !Busy && composition != null;
        showLayout.Enabled = !Busy && composition?.Rows.Any(r=>r.CanDxf)==true;
        view.Enabled = open.Enabled = refresh.Enabled = !Busy;
        units.Enabled = !Busy && composition?.Rows.Any(r => r.Section == SpecificationSection.Materials) == true;
        showColumns.Enabled = showPreview.Enabled = search.Enabled = resetSearch.Enabled = !Busy && composition != null;
        preview.Paused = Busy || closeAfter || afterMeasurement != null;
        folder.Enabled = browse.Enabled = !Busy && composition != null;
        expand.Enabled = !Busy && !Summary && !filtering && composition != null;
        table.Enabled = selectAll.Enabled = selectIges.Enabled = selectDxf.Enabled = clear.Enabled = !Busy && composition != null;
        report.Enabled = !Busy && log.Count > 0;
        UpdateActions();
        exportAll.Enabled = Busy || composition?.Rows.Any(r => r.CanDxf || r.CanIges) == true;
        export.Enabled = !Busy && selected.Count > 0;
    }

    private void Post(Action action)
    {
        try { BeginInvoke(action); }
        catch (InvalidOperationException) when (IsDisposed || Disposing) { }
    }

    private void SetDimensions(ComponentRow component, string dimensions, string problem)
    {
        component.Dimensions = dimensions;
        foreach (var row in Occurrences(component))
        {
            row.Cells["size"].Value = dimensions;
            row.Cells["size"].ToolTipText = problem.Length > 0 ? problem : "Габариты развёртки в мм · X × Y";
        }
        // Run.Finish and the last measurement fit the whole column once.
        // While results are streaming in only grow for a new wider value.
        var size = table.Columns["size"];
        int needed = TextRenderer.MeasureText(dimensions, Small, Size.Empty,
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width + this.Dp(11);
        if (size.Width < needed) size.Width = Math.Min(needed, this.Dp(430));
        if (table.CurrentRow?.Tag is ComponentNode node && node.Item == component) ShowDetail(false);
    }

    private void MeasureMissingSheets()
    {
        var snapshot = composition;
        if (Busy || snapshot == null || closeAfter || measuring != null || IsDisposed) return;
        var pending = snapshot.Rows.Where(row => row.CanDxf && row.Dimensions.Length == 0).ToArray();
        if (pending.Length == 0) return;
        var job = measuring = new CancellationTokenSource();
        var token = job.Token;
        void Report(ComponentRow row, string value, string problem) => Post(() =>
        {
            if (!token.IsCancellationRequested && composition == snapshot && !IsDisposed)
                SetDimensions(row, value, problem);
        });
        var worker = new Thread(() =>
        {
            try
            {
                using var session = new KompasAssembly();
                foreach (var row in pending)
                {
                    preview.WaitForPreview(token);
                    lock (preview.DocumentGate)
                    {
                        if (token.IsCancellationRequested) break;
                        try { Report(row, session.MeasureSheet(snapshot, row), ""); }
                        catch (Exception ex) { Report(row, "н/д", ex.Message); }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { foreach (var row in pending) Report(row, "н/д", ex.Message); }
            finally
            {
                Post(() =>
                {
                    if (measuring == job) measuring = null;
                    if (composition == snapshot && !token.IsCancellationRequested) FitColumns("size");
                    job.Dispose();
                    AfterDocumentsClosed();
                });
            }
        }) { Name = "КОМПАС — габариты развёрток", IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    private void Run<T>(string message, Func<CancellationToken, T> work, Action<T> show,
        string cancelled = "Остановлено. Готовые файлы оставлены в папке.", Action? after=null)
    {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        measuring?.Cancel();
        var request = operation = new CancellationTokenSource();
        SetBusyState();
        Message(message);
        void Finish(Action display,Exception? failure=null)
        {
            watch.Stop();
            try { display(); }
            catch (Exception ex) { failure=ex; Message(ex.Message, true); }
            finally
            {
                RecordOperation(message,watch.Elapsed,failure);
                operation = null;
                request.Dispose();
                SetBusyState();
                ShowIssues();
                if (log.Count == 0 && composition != null && status.Text == message) ShowSelection();
                FitColumns("size", "result");
                if (sortBy == "result") SortTree();
                if (closeAfter && !Measuring) FindForm()?.Close();
                else MeasureMissingSheets();
                if (after!=null && !closeAfter && failure is not OperationCanceledException)
                    Post(()=>{ if(!IsDisposed && !Busy && !closeAfter) after(); });
            }
        }
        var worker = new Thread(() =>
        {
            try
            {
                T result;
                lock (preview.DocumentGate) result = work(request.Token);
                Post(() => Finish(() => show(result)));
            }
            catch (OperationCanceledException ex)
            {
                Post(() => Finish(() => Message(cancelled),ex));
            }
            catch (Exception ex) { Post(() => Finish(() => Message(ex.Message, true),ex)); }
        }) { IsBackground = true, Name = "КОМПАС — состав изделия" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }
}
