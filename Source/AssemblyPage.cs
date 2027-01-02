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
    private readonly Label title = Caption("", Body);
    private readonly AssemblySourcePicker sourcePicker;
    private readonly CommandButton otherActions = new("Другие действия ▾", style: CommandStyle.Quiet)
        { AccessibleName = "Другие действия", AccessibleRole = AccessibleRole.ButtonMenu };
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
    private readonly OptionCheck detailed = new("Отдельные столбцы");
    private readonly AssemblyPreview preview = new AssemblyPreview();
    private readonly CommandButton refresh = new CommandButton("Обновить состав", Glyph.Refresh);
    private readonly CommandButton open = new("");
    private readonly CommandButton export = new("Экспорт",style:CommandStyle.Accent) { Icon=Symbol.Download };
    private readonly HashSet<ComponentRow> selected = new();
    private readonly HashSet<ComponentNode> collapsed = new();
    private readonly Dictionary<ComponentNode, DataGridViewRow> headings = new();
    private readonly List<DataGridViewRow> matches = new();
    private DataGridViewRow? beforeSearch;
    private bool filtering;
    private bool Volume => units.SelectedIndex == 1;
    private string productKey = "";
    private readonly AssemblyGrid table = new();
    private readonly ContextMenuStrip commandMenu = new WorkshopMenu();
    private readonly List<string> log = new();
    private AssemblyComposition? composition;
    private bool showModelOrigin;
    private readonly OperationMeter activity=new();
    private readonly OperationMeter dimensionsProgress=new(compact:true);
    private CancellationTokenSource? operation;
    private CancellationTokenSource? measuring;
    private Action? afterMeasurement;
    private bool expandedPreview;
    private bool filling, closeAfter;

    internal bool Busy => operation != null;
    internal bool Measuring => measuring != null || preview.BuildingSheet;
    internal void CancelAndClose()
    {
        closeAfter = true;
        preview.Paused = true;
        StopOperation();
        measuring?.Cancel();
    }

    private void StopOperation()
    {
        if (operation==null || operation.IsCancellationRequested) return;
        ActiveMeter.CancelPending();
        if (InReports && reportView==null)
        {
            reportHint.SetStep(-1);
            reportHint.Text="Останавливаем расчёт…";
        }
        operation.Cancel();
        export.Enabled=false;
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

    internal const string PageTitle = "Технологическая проработка";

    internal AssemblyPage(int savedWidth = 0, string? settingsFolder = null, bool autosave = true,
        Preferences? preferences = null) : base(PageTitle)
    {
        recoveryRoot = settingsFolder;
        production=ProductionOptions.FromPreferences(preferences,autosave);
        reportDestinations=new ReportDestinations(preferences);
        Name = "assembly";
        BackColor = Canvas;
        Font = Body;
        sourcePicker = new AssemblySourcePicker(allowPart: true, more: otherActions) { Dock = DockStyle.Fill };
        BuildWorkspace(savedWidth, preferences);
        DpiChangedAfterParent += (_, _) =>
        {
            resizeTools();
            SizeTable();
            foreach (DataGridViewRow row in table.Rows)
            {
                row.MinimumHeight = table.RowTemplate.MinimumHeight;
                if (row.Tag is ComponentNode node && positionKinds.TryGetValue(node.Item, out var kind))
                {
                    FormatName(row, kind);
                    if (node.Children.Count > 0 && !Summary)
                        row.Cells["name"].Style.Font = row.Cells["mark"].Style.Font = this.UiFont(Strong);
                }
                else if (row.Tag is int depth)
                {
                    row.Cells["name"].Style.Padding = HeadingPadding(depth);
                    row.Cells["name"].Style.Font = this.UiFont(Strong);
                }
            }
            ShowApplicableColumns();
            FitColumns();
        };
        SetBusyState();
    }

    internal event Action<int>? PreviewWidthChanged;
    internal event Action? ViewChanged;
    private Action resizeTools = () => { };
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            measuring?.Cancel();
            actions?.Dispose();
            commandMenu.Dispose();
            hints.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && Busy)
        {
            StopOperation();
            return true;
        }
        if (keyData == Keys.Escape && preview.CancelSheetTool()) return true;
        if (!Busy && composition!=null && (keyData==Keys.F8 || keyData==(Keys.Shift | Keys.F8)))
        {
            MoveToIssue(keyData.HasFlag(Keys.Shift));
            return true;
        }
        if (InReports && !Busy && (keyData==Keys.Escape || keyData==(Keys.Control | Keys.F)))
        {
            if (keyData==Keys.Escape && reportView?.ActiveControl is ComboBox { DroppedDown:true })
                return base.ProcessCmdKey(ref msg,keyData);
            SwitchReport(ReportTab.Details);
            if (keyData==Keys.Escape) return true;
        }
        if (expandedPreview && (keyData == (Keys.Control | Keys.F) || keyData == (Keys.Control | Keys.O)))
            preview.ToggleExpand();
        if (keyData == (Keys.Control | Keys.F) && search.Enabled)
        {
            search.Focus();
            search.SelectAll();
            return true;
        }
        if (keyData == Keys.Escape && expandedPreview) { preview.ToggleExpand(); return true; }
        if (keyData == Keys.Escape && viewOptions) { viewOptions=false; resizeTools(); table.Focus(); return true; }
        if (keyData == Keys.Escape && EditingParameters) { ChangeParameters(ParameterView.Off); return true; }
        if (keyData == Keys.Escape && search.TextLength > 0 && search.Enabled)
        {
            search.Clear();
            return true;
        }
        if (keyData == Keys.Escape && issueFilter is IssueLevel level && !Busy)
        {
            ToggleIssueFilter(level);
            return true;
        }
        if (keyData == Keys.Escape && onlyIssues.Checked && onlyIssues.Enabled)
        {
            onlyIssues.Checked = false;
            return true;
        }
        if (keyData == (Keys.Control | Keys.O) && !Busy) { ChooseDocument(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void BuildTable()
    {
        table.Dock = DockStyle.Fill;
        table.Margin = Padding.Empty;
        table.AccessibleName = "Технологическая проработка, параметры выгрузки и проверка деталей";
        table.BackgroundColor = Surface;
        table.BorderStyle = BorderStyle.None;
        table.GridColor = Border;
        table.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        table.AllowUserToAddRows = table.AllowUserToDeleteRows = table.AllowUserToResizeRows = false;
        table.EnableHeadersVisualStyles = table.RowHeadersVisible = table.MultiSelect = false;
        table.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        table.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        table.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        table.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        table.DefaultCellStyle = new DataGridViewCellStyle { BackColor = Surface, ForeColor = Ink, Font = Body,
            SelectionBackColor = SelectedRow, SelectionForeColor = SelectedInk };
        table.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders;
        AddCheckColumn("select", "Выгрузить", "Отметить детали для выгрузки");

        void Column(string name, string label)
        {
            var column = new DataGridViewTextBoxColumn { Name = name, HeaderText = label,
                ReadOnly = true, SortMode = name is "mark" or "name" or "drawing" or "material" or "result"
                    ? DataGridViewColumnSortMode.Programmatic : DataGridViewColumnSortMode.NotSortable };
            table.Columns.Add(column);
        }
        Column("mark", "Обозначение");
        Column("name", "Наименование");
        void Sheet(string name, string label, string hint) => AddCheckColumn(name, label, hint, AssemblyGrid.SheetTitle);
        Sheet("angles", "Углы гиба", "Внутренний угол между полками. «Кроме 90°» оставляет стрелки на прямых гибах");
        Sheet("rightAngles", "Подписать 90°", "Показывать все углы гиба, включая 90°");
        Sheet("chamferLines", "Линии фасок", "Скрыть внутренние линии фасок или показать их тонкими на слое CHAMFER. Контур реза сохраняется");
        Sheet("marking", "Маркировка", "Нанести обозначение детали на развёртку");
        Sheet("frw", "Фрагмент FRW", "Сохранить фрагмент КОМПАСа рядом с DXF");
        Sheet("allowance", "Припуск на Ø", "Фланцы. По диаметру снаружи +2 мм, в центре −2 мм. При отверстии меньше 40 мм снаружи без припуска. До М10 включительно только оси");
        Sheet("sheetChamfers", "Убрать фаски", "Взять контур круглой листовой детали без фасок для DXF");
        Sheet("maximum", "Макс. толщина", "DXF по максимальной толщине без ступеней и фасок. Сохраняются сквозные отверстия");
        AddCheckColumn("chamfers", "Убрать фаски", "Исключить фаски труб при экспорте IGES", AssemblyGrid.TubeTitle);
        AddCheckColumn("threads", "Убрать резьбу", "Удалять резьбы при экспорте IGES. Диаметр может измениться.", AssemblyGrid.TubeTitle);
        foreach (string option in OptionFlags.Keys) table.Columns[option].Visible = false;
        table.UpdateHeaderHeight();
        Column("drawing", "БЧ");
        Column("local", "Кол.");
        Column("qty", "Всего");
        Column("size", "Габариты, мм");
        Column("material", "Материал");
        Column("result", "Проверка детали");
        table.SizeChanged += (_, _) =>
        {
            AdjustWrappedColumns();
            if (table.CurrentCell is ParameterCell cell && cell.Visible && HasModes(cell.OwningColumn.Name))
                table.RevealOption(cell.OwningColumn);
        };
        table.CellFormatting += FormatPosition;
        table.CellPainting += PaintPosition;
        table.RowPostPaint+=(_,e)=>
        {
            if ((e.State & DataGridViewElementStates.Selected)==0) return;
            using var edge=new SolidBrush(Blue);
            e.Graphics.FillRectangle(edge,0,e.RowBounds.Top,this.Dp(3),e.RowBounds.Height);
        };
        foreach (string name in new[] { "name", "material", "result" })
            table.Columns[name].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        table.Columns["size"].ToolTipText = "Развёртка по осям X × Y или длина профиля, мм";
        var check = table.Columns["result"];
        check.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
        SizeTable();
        check.ToolTipText = "Ошибки, предупреждения и рекомендации. Для полной проверки выберите «Проверить → Проверить изделие».";
        table.Columns["mark"].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        table.Columns["drawing"].ToolTipText = "Без чертежа · тела металлоконструкций в сборке";
        table.Columns["local"].ToolTipText = "Количество в одном экземпляре родительской сборки";
        table.Columns["qty"].ToolTipText = "Количество во всей сборке, включая повторные вхождения";
        foreach (string name in new[] { "local", "qty", "drawing", "size" })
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
        table.OpenModelRequested += node => OpenInKompas(node);
        table.DetailsRequested += () => ShowDetail();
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

    private Padding HeadingPadding(int depth) => new(this.Dp(13 * depth + 4), this.Dp(3), 0, this.Dp(3));

    private void SizeTable()
    {
        var cells = table.DefaultCellStyle;
        cells.Font = this.UiFont(Body);
        table.DefaultCellStyle = cells;
        table.ColumnHeadersDefaultCellStyle.Font = this.UiFont(Strong);
        foreach (var name in new[] { "material", "size", "result" })
            table.Columns[name].DefaultCellStyle.Font = this.UiFont(Small);
        table.RowTemplate.MinimumHeight = this.Dp(31);
        // The compact view normally shows the name and marking on separate lines.
        // Start at that height to avoid a second repaint on the first scroll.
        table.RowTemplate.Height = Math.Max(this.Dp(32), 2 * cells.Font.Height + 2 * this.Dp(3) + 1);
        foreach (var name in new[] { "name", "material", "result" })
            table.Columns[name].DefaultCellStyle.Padding = new Padding(this.Dp(4), this.Dp(3), this.Dp(4), this.Dp(3));
        foreach (var column in new[] { table.Columns["result"], table.Columns["name"] })
            column.MinimumWidth = TextRenderer.MeasureText(column.HeaderText, this.UiFont(Strong), Size.Empty,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + table.HeaderPixels(30);
        foreach (var column in table.Columns.OfType<DataGridViewCheckBoxColumn>())
            column.MinimumWidth = CheckColumnWidth(column.Name, column.HeaderText);
    }

    private void AdjustWrappedColumns()
    {
        if (!table.Columns.Contains("result")) return;
        bool compact = !detailed.Checked;
        int available = table.Width - SystemInformation.VerticalScrollBarWidth - 3;
        int statusWidth = table.Columns["result"].MinimumWidth;
        if (compact && showModelOrigin) statusWidth = Math.Max(statusWidth, table.HeaderPixels(168));
        int left = available - table.Columns["select"].Width - table.Columns["qty"].Width -
            statusWidth - table.HeaderPixels(158);
        ShowField("material", !compact || !EditingParameters && left >= table.HeaderPixels(135));
        ShowField("size", !compact || !EditingParameters && left >= table.HeaderPixels(135) + table.Columns["size"].Width);
        int fixedWidth = table.Columns.Cast<DataGridViewColumn>()
            .Where(c => c.Visible && c.Name is not ("name" or "material" or "result")).Sum(c => c.Width);
        int space = Math.Max(0, table.Width - SystemInformation.VerticalScrollBarWidth - 3 - fixedWidth);
        int result = Math.Max(statusWidth,
            Math.Min(table.HeaderPixels(detailed.Checked ? 320 : 220), space * 28 / 100));
        int material = !table.Columns["material"].Visible ? 0 :
            Math.Max(table.HeaderPixels(135), Math.Min(table.HeaderPixels(390), space * 31 / 100));
        table.Columns["name"].Width = Math.Max(table.HeaderPixels(compact ? 142 : 175), space - result - material);
        if (material != 0) table.Columns["material"].Width = material;
        table.Columns["result"].Width = result;
        // Keep the part identifiable while scrolling across the export options.
        bool pinPart = compact && EditingParameters && table.Width >= table.HeaderPixels(550);
        table.Columns["name"].Frozen = pinPart;
        table.Columns["mark"].Frozen = pinPart || !compact && table.Width >= table.HeaderPixels(760);
    }
    // The remaining space goes to the part, material and diagnostic columns.
    private void FitColumns(params string[] names)
    {
        table.SuspendLayout();
        try
        {
            foreach (DataGridViewColumn col in table.Columns)
            {
                if (col is DataGridViewCheckBoxColumn || col.Name is "name" or "result" or "material" ||
                    names.Length > 0 && !names.Contains(col.Name)) continue;
                var widths=new Dictionary<(string,Font),int>();
                int Measure(string s, Font f)
                {
                    if (widths.TryGetValue((s,f),out int pixels)) return pixels;
                    pixels=TextRenderer.MeasureText(s,f,Size.Empty,
                        TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
                    widths.Add((s,f),pixels);
                    return pixels;
                }
                int margin=this.Dp(11);
                bool sortable = col.SortMode == DataGridViewColumnSortMode.Programmatic;
                int width = Measure(col.HeaderText, this.UiFont(Strong)) + this.Dp(sortable ? 30 : 14);
                foreach (DataGridViewRow row in table.Rows)
                {
                    var cell = row.Cells[col.Index];
                    if (cell.Value is not string value || value.Length == 0) continue;
                    var style = cell.InheritedStyle;
                    int measured=value.IndexOf('\n')<0 ? Measure(value,style.Font ?? Body) :
                        value.Split('\n').Max(line=>Measure(line,style.Font ?? Body));
                    width=Math.Max(width,measured+style.Padding.Horizontal+margin);
                }
                col.Width = Math.Min(width, this.Dp(430));
            }
            AdjustWrappedColumns();
        }
        finally { table.ResumeLayout(); }
    }

    internal void ShowComposition()
    {
        preview.Paused = Busy || closeAfter || inspectingModel || InReports;
        // Switching tabs only resumes an existing selection. Reading a new
        // source requires the user's explicit choice, even with an active A3D.
        if (composition != null) MeasureMissingSheets();
    }

    private bool FromDisk => composition?.Complete.FromDisk==true;

    private void ReadSavedVersion()
    {
        var tree=composition?.Complete;
        if (Busy || closeAfter || tree==null) return;
        if (!FromDisk && !ContentDialog.Ask(this,"Прочитать сохранённую версию?",
            "Модель откроется отдельно в КОМПАСе. Несохранённые правки останутся в исходном окне."+
            (tree.StandalonePart ? " Проверьте исполнение перед выгрузкой." :
                " Выбор позиций и замен потребуется повторить. Проверьте исполнение, состав и количество до выгрузки."),
            "Прочитать с диска",SourceSubject(tree,"Сохранённая версия"),tree.SavedVersionNotice())) return;
        LoadSavedVersion(tree);
    }

    private void LoadSavedVersion(AssemblyComposition tree) => ReadFileFromDisk(tree.Product.FileName);

    private void ReadFileFromDisk(string path)
    {
        if (!ConfirmLayoutChanges("Чтение сохранённой версии")) return;
        Run("Чтение сохранённой модели в отдельном КОМПАСе…",
            token=>preview.Worker.ReadSaved(path,token),data=>
            {
                searchFolder=null;
                Display(data);
                Message(data.LocalizedReferences > 0
                    ? "Исходные файлы не изменены. Проверьте состав перед выгрузкой."
                    : "Сохранённая версия · проверьте состав перед выгрузкой. Для возврата откройте меню «С диска».");
            },"Чтение сохранённой версии отменено.");
    }

    private bool LeaveSavedVersion()
    {
        if (!FromDisk) return true;
        if (Busy || !ConfirmLayoutChanges("Возврат к открытому документу")) return false;
        // The STA closes its own copy before the next live read. The UI must
        // never keep a disk snapshot attached to the interactive editor.
        var worker = preview.Worker;
        Display(null);
        string stage = AssemblyWorker.QueuedCloseStage + "…";
        Message(stage);
        var pulse = new System.Windows.Forms.Timer { Interval = 250 };
        pulse.Tick += (_, _) =>
        {
            if (IsDisposed || Disposing || Busy || !worker.Closing || status.Text != stage)
            {
                pulse.Dispose();
                return;
            }
            if (worker.ClosingText(System.Diagnostics.Stopwatch.GetTimestamp()) is string text && stage != text)
                Message(stage = text);
        };
        pulse.Start();
        worker.QueueClose(worker.LeaveSaved, () => Post(() =>
        {
            pulse.Dispose();
            // A read posted immediately after LeaveSaved owns the progress meter
            // and will consume any warning after it has installed its new table.
            if (!IsDisposed && !Busy && !ReportShutdownWarning(includeStatus: false) &&
                composition == null && status.Text == stage)
            {
                Message("Сохранённая версия закрыта.");
            }
        }));
        return true;
    }

    private bool ReportShutdownWarning(bool includeStatus)
    {
        if (preview.Worker.TakeShutdownWarning() is not string warning) return false;
        log.Add(warning);
        string prior = includeStatus ? status.Text : "";
        status.ForeColor = Warning;
        SetLiveText(status, prior.Length == 0 ? warning : warning + " " + prior, true);
        return true;
    }

    private void ChooseDocument() => ChooseModelFile(false);
    private void ChooseSavedDocument() => ChooseModelFile(true);

    private void ChooseModelFile(bool fromDisk)
    {
        if (Busy || closeAfter) return;
        using var picker = new OpenFileDialog
        {
            Title = fromDisk ? "Прочитать с диска в отдельном КОМПАСе" : "Открыть документ в КОМПАС-3D",
            Filter = "Сборки и детали КОМПАС-3D (*.a3d, *.m3d)|*.a3d;*.m3d|Сборки (*.a3d)|*.a3d|Детали (*.m3d)|*.m3d",
            CheckFileExists = true, Multiselect = false, RestoreDirectory = true,
            AutoUpgradeEnabled = true
        };
        if (composition != null && File.Exists(composition.Product.FileName))
            picker.InitialDirectory = Path.GetDirectoryName(composition.Product.FileName);
        if (picker.ShowDialog(this) != DialogResult.OK || Busy || closeAfter) return;
        if (fromDisk) ReadFileFromDisk(picker.FileName);
        else OpenDocument(picker.FileName);
    }

    internal void OpenDocument(string file)
    {
        if (!LeaveSavedVersion()) return;
        ReadComposition("Открытие документа", "Открытие документа в КОМПАСе…",
            token => preview.Worker.WithEditor(cad=>cad.OpenDocument(file, token)));
    }

    private void RefreshComposition()
    {
        if (FromDisk) { ReadSavedVersion(); return; }
        bool full = (ModifierKeys & Keys.Shift) != 0;
        var prior = full ? null : composition?.Complete;
        ReadComposition("Обновление состава", "Чтение открытого документа…", token =>
        {
            var session = preview.Worker.Connect(refresh: true);
            var current = session.Read(token, prior, refresh: true);
            current.Flats.ReadStoredPreviews = !full;
            return current;
        });
    }

    internal void ReadComposition(string action, string message, Func<CancellationToken, AssemblyComposition> read,
        string? folderToSearch = null)
    {
        if (Busy || !ConfirmLayoutChanges(action)) return;
        // Keep the current tree, selections and all layouts until the read succeeds.
        // Do not preselect the previous product for a report about a failed open.
        awaitingComposition = true;
        Run(message, token =>
        {
            var data = read(token);
            token.ThrowIfCancellationRequested();
            return (data, search: ModelLinkSearch.Find(data, token, folderToSearch));
        }, result =>
        {
            if (closeAfter || operation!.IsCancellationRequested) { Message("Чтение отменено."); return; }
            searchFolder = folderToSearch;
            Display(result.data);
            OfferLinks(result.data, result.search, true);
        }, "Чтение отменено.");
    }

    private readonly AssemblySupplies assemblySupplies=new();

    internal void Display(AssemblyComposition? data, bool offerSetup = false)
    {
        awaitingComposition = false;
        filling = true;
        bool newSource = data?.Complete != composition?.Complete;
        if (newSource && data!=null) assemblySupplies.Observe(data.Complete);
        if (data?.Product.Key!=productKey) production.Formats=Array.Empty<SheetFormat>();
        composition = data;
        showModelOrigin = data?.Rows.Any(row => row.ReportProblem && row.ModelHint?.Source.Length > 0) == true;
        reportTab=ReportTab.Details;
        InvalidateReports();
        if (data != null && data.Complete.Inspections.Clean)
            data.Flats.Storage ??= new SheetPreviewStore(Path.Combine(
                recoveryRoot ?? Path.GetDirectoryName(PreferencesStore.DefaultPath)!, "Cache", "Sheets"));
        returnPosition = null;
        if (data != null && SpecificGroup && !data.Rows.Any(InGroup)) parameterView = InitialGroupFor(data);
        inspectingModel = false;
        history.Clear();
        coverage="Текущий состав и доступные результаты. Для новой проверки выберите «Проверить → Проверить и сообщить об ошибке…».";
        lastLayout = null;
        corrections.Clear();
        selected.Clear();
        optionsByItem.Clear();
        positionKinds.Clear();
        if (data!=null) foreach (var row in data.Rows)
            if (row.Flange!=null) row.Dimensions=row.Flange.Dimensions(true);
        if (data!=null) foreach (var row in data.Rows.Where(r=>r.NeedsPreparation))
        {
            row.PrepareBlank=false;
            row.Dimensions="";
        }
        ResetSort();
        collapsed.Clear();
        beforeSearch = null;
        filtering = false;
        issueFilter = null;
        review.Clear();
        verified.Clear();
        onlyIssues.Checked = false;
        search.Clear();
        preview.SetItem(null, null);
        log.Clear();
        results.Clear();
        sizeErrors.Clear();
        measurementPaused = false;
        ClearIssues();
        UpdateSourceTitle();
        if (data != null)
        {
            if (productKey != data.Product.Key || string.IsNullOrWhiteSpace(ExportFolder))
            {
                productKey = data.Product.Key;
                string parent = File.Exists(data.Product.FileName) ? Path.GetDirectoryName(data.Product.FileName)! :
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                SetDestination(ExportFiles.ProductFolder(parent,data.Product));
            }
        }
        RebuildRows(data);
        if (data == null) Message("");
        if (data?.Complete.IgnoringAssemblyChanges == true) Message(IgnoredChangesNotice);
        else if (data?.Complete.SourceNotice.Length > 0) Message(data.Complete.SourceNotice,true);
        if (data != null && offerSetup) OfferSetup(data, offerSource: newSource);
        SetBusyState();
    }

    private DataGridViewRow CreateRow(ComponentNode node)
    {
        var item = node.Item;
        string size = item.CanDxf && item.Dimensions.Length == 0 ? (measurementPaused ? "—" : "…") :
            item.CanIges && item.Dimensions.Length == 0 ? "н/д" : item.Dimensions;
        var values = new object[table.ColumnCount];
        void Set(string column, object value) => values[table.Columns[column].Index] = value;
        Set("select", selected.Contains(item));
        Set("mark", item.Marking);
        Set("name", item.DisplayName);
        var allowed=item.AvailableOptions;
        var options=OptionsFor(item);
        foreach (var pair in OptionFlags)
            Set(pair.Key,Supports(item,pair.Key,pair.Value,allowed) && EnabledFor(options,pair.Value));
        Set("drawing", item.NoDrawing ? "БЧ" : "");
        Set("local", item.CountText(node.InParent, Volume));
        Set("qty", item.CountText(item.Quantity, Volume));
        Set("size", size);
        Set("material", item.FullMaterial);
        var row = (DataGridViewRow)table.RowTemplate.Clone();
        row.CreateCells(table,values);
        row.Tag=node;
        return row;
    }

    private void AddBranch(ComponentNode node,List<DataGridViewRow> batch)
    {
        batch.Add(CreateRow(node));
        foreach (var group in Sections(node))
        {
            var header=(DataGridViewRow)table.RowTemplate.Clone();
            header.CreateCells(table,false,"",group.First().Item.SectionTitle);
            header.Tag=node.Depth+1;
            header.ReadOnly=true;
            header.DefaultCellStyle.BackColor=Blend(Surface,Blue,.075f);
            header.DefaultCellStyle.ForeColor=Blue;
            var heading=header.Cells[table.Columns["name"].Index];
            heading.Style.Font=this.UiFont(Strong);
            heading.Style.Padding=HeadingPadding(node.Depth+1);
            batch.Add(header);
            foreach (var child in DefaultOrder(group))
            {
                headings.Add(child, header);
                AddBranch(child,batch);
            }
        }
    }

    private void FormatNode(DataGridViewRow row)
    {
        var node=Node(row);
        var item=node.Item;
        if (!rowsByItem.TryGetValue(item, out var occurrences))
            rowsByItem.Add(item, occurrences = new List<DataGridViewRow>());
        occurrences.Add(row);
        var allowed=item.AvailableOptions;
        foreach (var pair in OptionFlags)
        {
            string column=pair.Key;
            bool available=Supports(item,column,pair.Value,allowed);
            row.Cells[column].ReadOnly = !available;
            row.Cells[column].ToolTipText = available ? (string)table.Columns[column].Tag : "";
            if (column=="allowance" && item.Flange!=null)
                row.Cells[column].ToolTipText=item.Flange.Summary(true)+"\n"+item.Flange.Summary(false);
        }
        if (!item.CanIges && !item.CanDxf) row.Cells[0].ReadOnly = true;
        if (!Summary && node.Children.Count > 0)
        {
            row.DefaultCellStyle.BackColor = Subtle;
            row.Cells["name"].Style.Font = this.UiFont(Strong);
            row.Cells["mark"].Style.Font = this.UiFont(Strong);
        }
        if (!positionKinds.TryGetValue(item,out var kind)) positionKinds[item]=kind=BlankTypes.Position(item);
        FormatName(row,kind);
        row.Cells["mark"].ToolTipText = node.ModelOwner.Item.FileName + "\n" + node.OpenModelCaption + " · Ctrl+Enter";
        row.Cells["material"].ToolTipText = MaterialText(item);
        if (item.Section == SpecificationSection.Materials)
        {
            foreach (string column in new[] { "local", "qty" })
            {
                row.Cells[column].Style.WrapMode = DataGridViewTriState.True;
                row.Cells[column].Style.ForeColor = Positive;
            }
        }
        ShowPartCheck(row);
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

    private void UpdateTree(bool keepMessage = false,bool typing=false)
    {
        bool restore = filtering;
        string[] words = search.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        filtering = words.Length > 0 || FilteringIssues || SpecificGroup;
        if (!restore && filtering) beforeSearch = table.CurrentRow;
        filling = true;
        table.SuspendLayout();
        try
        {
            UpdateFilteredRoot();
            if (!ApplyVisibility(words,typing && restore && words.Length!=0 && resetSearch.Visible)) return;
            if (filtering)
                table.CurrentCell = matches.FirstOrDefault()?.Cells["name"];
            else if (restore && beforeSearch?.Visible == true)
                table.CurrentCell = beforeSearch.Cells["name"];
            else if (table.CurrentCell == null && table.Rows.Count > 0)
                table.CurrentCell = table.Rows[0].Cells["name"];
        }
        finally
        {
            table.ResumeLayout();
            filling = false;
        }
        resetSearch.Visible = search.TextLength > 0;
        resizeTools();
        int unique = filtering ? FoundItems().Count() : 0;
        totals.Text = filtering ? matches.Count==unique ? $"Найдено {unique}" : $"Строк {matches.Count} · позиций {unique}" : composition == null ? "" :
            $"Позиций {composition.PositionCount}  ·  DXF {composition.Rows.Count(r => r.CanDxf)}  ·  IGES {composition.Rows.Count(r => r.CanIges)}";
        ShowApplicableColumns();
        // Filtering and collapsing change visibility only. The column
        // widths already include hidden rows, measured when data changed.
        if (restore || filtering) table.RevealPosition();
        UpdateCheckHeaders();
        if (!keepMessage) ShowSelection();
        else UpdateActions();
        ShowDetail(false);
    }

    private bool ApplyVisibility(string[] words,bool skipSame)
    {
        var targets=skipSame ? new List<DataGridViewRow>() : matches;
        targets.Clear();
        var visible = new HashSet<ComponentNode>();
        var sections = new HashSet<DataGridViewRow>();
        if (filtering)
        {
            foreach (var row in RowsInTable)
            {
                var node = Node(row);
                var item = node.Item;
                if (!InGroup(item) || !MatchesIssues(item)) continue;
                if (words.Length != 0)
                {
                    if (!MatchText(item,words)) continue;
                }
                targets.Add(row);
            }
            if (skipSame)
            {
                if (matches.SequenceEqual(targets)) return false;
                matches.Clear();
                matches.AddRange(targets);
            }
            foreach (var row in matches)
            {
                var node=Node(row);
                if (Summary || SpecificGroup || issueFilter.HasValue) visible.Add(node);
                else
                    for (ComponentNode? n = node; n != null && visible.Add(n); n = n.Parent)
                        if (headings.TryGetValue(n, out var heading)) sections.Add(heading);
            }
        }
        // Searching opens only the paths to matches, without changing collapsed branches.
        hasBranches=false;
        int hiddenBelow = int.MaxValue;
        var changed = new List<(DataGridViewRow Row, bool Visible)>();
        foreach (DataGridViewRow row in table.Rows)
        {
            if (row.Tag is int depth)
            {
                bool headingVisible = filtering ? sections.Contains(row) : depth <= hiddenBelow;
                if (row.Visible != headingVisible) changed.Add((row, headingVisible));
                continue;
            }
            var node = Node(row);
            bool show = filtering ? visible.Contains(node) : Summary || node.Depth <= hiddenBelow;
            if (row.Visible != show) changed.Add((row, show));
            if (Summary) continue;
            if (show) hiddenBelow = collapsed.Contains(node) ? node.Depth : int.MaxValue;
            if (node.Children.Count == 0) continue;
            if (node.Depth>0) hasBranches=true;
            var cell = row.Cells["name"];
            string text = (filtering ? "" : collapsed.Contains(node) ? "▶  " : "▼  ") + node.Item.DisplayName;
            if (!Equals(cell.Value, text)) cell.Value = text;
        }
        table.SetVisibility(changed);
        return true;
    }

    // Identity and material belong to the current snapshot. Dimensions and
    // export availability can change while measuring or preparing a blank.
    private readonly Dictionary<ComponentRow,string> searchFields=new();
    private bool MatchText(ComponentRow item,string[] words)
    {
        const StringComparison compare=StringComparison.OrdinalIgnoreCase;
        if (!searchFields.TryGetValue(item,out var fields))
            searchFields.Add(item,fields=string.Join(" ",item.DisplayName,item.Marking,item.FullMaterial,
                item.SectionTitle,item.NoDrawing ? "БЧ" : ""));
        foreach (string word in words)
            if (fields.IndexOf(word,compare)<0 && item.Dimensions.IndexOf(word,compare)<0 &&
                (item.CanIges ? "IGES" : item.CanDxf ? "DXF" : "").IndexOf(word,compare)<0) return false;
        return true;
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
            string empty = filtering && matches.Count == 0
                ? issueFilter.HasValue && search.TextLength == 0
                    ? "Нет позиций этой категории. Нажмите на счётчик ещё раз, чтобы снять фильтр."
                    : onlyIssues.Checked && search.TextLength == 0
                    ? "Нет строк с замечаниями. Esc возвращает весь состав."
                    : SpecificGroup ? "В этой группе нет подходящих позиций." : "Совпадений нет. Нажмите Esc, чтобы очистить поиск."
                : "";
            ShowPosition(null, empty, "");
            if (!Busy && empty.Length != 0) Message(empty);
            return;
        }
        var item = node.Item;
        preview.SetItem(composition, item, OptionsFor(item));
        var text = new List<string>();
        if (Checked(item,"angles")) text.Add(Checked(item,"rightAngles") ?
            "Стрелки и все внутренние углы" : "У прямых гибов только стрелки. Для числа 90 выберите «Все» в столбце «Углы гиба».");
        if (Checked(item, "threads")) text.Add("Без резьбы может измениться диаметр трубы. Проверьте габариты в отчёте.");
        if (item.Flange is FlangeBlank flange) text.Add(flange.Summary(Checked(item,"allowance")));
        if (item.NeedsPreparation && item.PrepareBlank) text.Add(item.PreparationNote);
        if (item.TubePart && item.TubeFeatures.Chamfers>0)
            text.Add(Checked(item,"chamfers") ? "IGES без фасок · оригинал сохранит фаски" :
                "IGES с фасками. Для исключения откройте «Раскрой → Подготовка заготовок…».");
        if (item.RolledShell) text.Add(item.RollDiameter is double d ?
            "Обечайка · внутренний диаметр вальцовки Ø" + ProductMaterial.Mm(d) + " мм" : "Обечайка");
        text.AddRange(StockChecks.Issues(item));
        if (item.CutChoice!=null) text.Add(item.CutChoice.Description);
        if (item.Manual!=null) text.Add(item.Manual.Description);
        else if (item.Seal!=null) text.Add(item.Seal.Description);
        else if (item.Turned!=null && ManualStock.Available(item))
            text.Add(item.Turned.Limits+". Раскрой → Выбрать заготовку…");
        else if (ManualStock.Available(item) && ManualStock.ReadyOnly(item))
            text.Add(item.StockReason+". Для поставки целиком откройте «Раскрой → Выбрать заготовку…».");
        if (item.Beam!=null)
            text.Add(item.Spec.SectionName+" · "+item.Beam.Section+" · длина "+ProductMaterial.Mm(item.Beam.Length)+" мм "+item.LengthSource);
        else if (item.Plate != null) text.Add("Пластина БЧ · в названии " + item.Plate.Description);
        else if (item.Dimensions.Length > 0 && item.Dimensions != "н/д")
            text.Add((item.FromSolid ? "Контур реза " : item.CanDxf ? "Развёртка " :
                item.CaptionIssue.Contains(StockChecks.UnverifiedLength) ? "Длина для расчёта без проверки " :
                item.ObliqueTubeCut ? "Габаритная длина трубы " : "Длина трубы ") + item.Dimensions + " мм" +
                (item.LengthSource.Length>0 ? " · "+item.LengthSource : ""));
        if (item.Warning.Length > 0) text.Add(item.Warning);
        if (item.CanIges || item.CanDxf)
            text.Add(production.Naming.Stem(item) + (item.CanDxf ? ".dxf" : ".igs"));
        if (item.Section == SpecificationSection.Materials)
        {
            var measure=item.Measure(Volume);
            text.Add("По материалу на изделие " + composition!.MaterialTotal(item).Format(1, measure));
            text.Add("На экземпляр " + item.CountText(1, false) +
                (item.SupplyKind==BlankKind.Unknown ? "  ·  " + item.CountText(1, true) : ""));
            if (item.SupplyKind==BlankKind.Unknown && item.Amount.Kg is double kg && item.Amount.M3 is double m3)
                text.Add($"Плотность по модели {kg / m3:0.###} кг/м³");
            if (item.SupplyKind==BlankKind.Unknown && item.Amount.Value(measure) == null)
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
        if (item.MissingLink) text.Add("Выберите «Сборка → Восстановить связи…».");
        if (item.Variant.Length>0) text.Add(item.Variant);
        if (partIssues.TryGetValue(item,out var issues))
        {
            text.RemoveAll(line=>issues.Any(i=>i.Text==line));
            text.InsertRange(0,issues.Select(i=>i.Description));
        }
        string information = string.Join("   ·   ", text.Distinct());
        ShowPosition(node, PositionSummary(item), issues == null ? "" : table.CurrentRow.Cells["result"].ToolTipText);
        hints.SetToolTip(positionInfo, information);
        if (!dialog) return;
        string message = item.Description + "\r\n\r\n" + string.Join("\r\n", text.Distinct());
        bool canOpen=!Busy && !node.ModelOwner.Item.MissingLink;
        string? action=canOpen ? "Открыть в КОМПАСе" : null;
        using var info=issues is { Length: >0 }
            ? new ContentDialog("Проверка позиции",DialogProblem.Brief(issues[0].Description)+
                (item.MissingLink ? "\r\nВыберите «Сборка → Восстановить связи…»." : ""),
                action,closeText:"Закрыть",kind:issues[0].Level switch
                {
                    IssueLevel.Error=>NoticeKind.Error,
                    IssueLevel.Warning=>NoticeKind.Warning,
                    _=>NoticeKind.Information
                },details:message,subject:new DialogSubject(item.Description,
                    item.TypeName+" · Замечаний "+issues.Length,
                    item.Kind is ComponentKind.Assembly or ComponentKind.Product ? Symbol.Assembly : Symbol.Drawing))
            : new ContentDialog("Сведения о позиции",message,action,closeText:"Закрыть",kind:NoticeKind.Information);
        if (info.ShowDialog(this)==DialogResult.OK && canOpen) OpenInKompas(node);
    }

    internal void ShowViewSaveError(string reason) =>
        Message("Настройки вида не сохранены. " + reason, true);

    private void Message(string text, bool error = false)
    {
        status.ForeColor = error ? Error : Muted;
        SetLiveText(status, text, error);
        ActiveMeter.Report(text);
    }

    // Counts come from the worker, not from parsing localized status messages.
    private void InspectProgress(string stage,string part,int completed,int total) =>
        Post(() =>
        {
            if (!Busy || ActiveMeter.Cancelling) return;
            if (InReports && reportView==null) reportHint.SetStep(1);
            string description=stage+" · "+part;
            SetLiveText(status,$"{stage} · {completed+1} из {total} · {part}");
            ActiveMeter.Report(description,completed,total,stage);
        });

    internal static (string Title, ExportOptions Options)[] PartDxfModes(ComponentRow part)
    {
        if (!part.AvailableOptions.HasFlag(ExportOptions.HideChamferLines))
            return new[]{ ("DXF без маркировки",ExportOptions.None), ("DXF с маркировкой",ExportOptions.Mark) };
        return new[]{
            ("DXF без маркировки · тонкие линии фасок",ExportOptions.None),
            ("DXF с маркировкой · тонкие линии фасок",ExportOptions.Mark),
            ("DXF без маркировки · скрыть линии фасок",ExportOptions.HideChamferLines),
            ("DXF с маркировкой · скрыть линии фасок",ExportOptions.Mark | ExportOptions.HideChamferLines)
        };
    }

    private void ExportPart()
    {
        (string Path,ExportOptions Options)? Pick(ComponentRow part)
        {
            if (closeAfter || operation!.IsCancellationRequested) return null;
            var modes = PartDxfModes(part);
            using var picker = new SaveFileDialog
            {
                Title = "DXF из открытой детали · 1 шт.", DefaultExt = "dxf", OverwritePrompt = false,
                InitialDirectory = Path.GetDirectoryName(part.FileName), FileName = production.Naming.Stem(part) + ".dxf",
                Filter = string.Join("|",modes.Select(m => m.Title+"|*.dxf")), RestoreDirectory = true
            };
            if (picker.ShowDialog(this) != DialogResult.OK) return null;
            if (!picker.FileName.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase))
                throw new UserInputException("Укажите имя с расширением .dxf.");
            return (picker.FileName,modes[picker.FilterIndex-1].Options);
        }
        Run("Выгрузка открытой детали…", token => preview.Worker.Connect(refresh:true).ExportActivePart(token,part =>
        {
            var picked=((string Path,ExportOptions Options)?)Invoke(new Func<ComponentRow,(string,ExportOptions)?>(Pick),part);
            if (picked is not { } file) return null;
            var target=new ExportTargets.Target(Path.ChangeExtension(file.Path,null),new List<string>{".dxf"},
                checkExisting:true,deferRead:true);
            target.ReadExisting(token);
            if (target.Previous.Count!=0 && !(bool)Invoke(new Func<bool>(()=>
                !closeAfter && !token.IsCancellationRequested && ContentDialog.Ask(this,"Заменить DXF?",
                    "Существующий файл будет заменён новой выгрузкой.","Заменить",DialogSubject.File(file.Path),file.Path))))
                return null;
            return (target,file.Options);
        }),
            result =>
            {
                if (result == null) { Message("Выгрузка отменена."); return; }
                bool failed = result.Errors.Count != 0;
                Message(failed ? "Ошибка выгрузки DXF" : "DXF сохранён · "+result.Files.Single(),failed);
                if (closeAfter) return;
                if (failed) ContentDialog.Fail(this,"Не удалось выгрузить DXF",DialogProblem.Brief(result.Errors[0]),result.Details);
                else ContentDialog.Inform(this,"DXF из детали",result.Details);
            },keepTable:true);
    }

    private void Export(bool all, HashSet<ComponentRow>? changed = null, bool compared = false,ExportDialog? dialog=null)
    {
        var data = composition;
        if (data == null || Busy) return;
        table.EndEdit();
        var choices = dialog?.Scope.Choices ?? data.Rows.Where(row => (changed?.Contains(row) ?? (all || selected.Contains(row))) && (row.CanDxf || row.CanIges))
            .Select(row => new ExportChoice(row, true, true, OptionsFor(row))).ToArray();
        if (choices.Length==0) return;
        Control owner=dialog ?? (Control)this;
        if (Target(data) is not string target)
        {
            if(dialog!=null) ContentDialog.Fail(owner,"Не удалось начать выгрузку",status.Text);
            return;
        }
        bool started=false;
        void StartResults()
        {
            started=true;
            log.Clear();
            review.Clear();
            verified.Clear();
            if (onlyIssues.Checked) onlyIssues.Checked = false;
            else if (issueFilter is IssueLevel level) ToggleIssueFilter(level);
            ClearIssues();
            results.Clear();
            foreach (var choice in choices)
                if (choice.Row.Warning.Length > 0) notices.Add((choice.Row, ProductionItem.ModelNotice(choice.Row,choice.Row.Warning)));
            if (all)
            {
                foreach (var skipped in data.Rows.Where(r => r.IsItem && (r.Spec.Sheet || r.Spec.Pipe) &&
                             !r.CanDxf && !r.CanIges))
                {
                    notices.Add((skipped, new ReviewIssue(skipped.Status)));
                    log.Add("Пропущено · " + skipped.Description + " · " + skipped.Status);
                }
            }
            RefreshChecks();
        }
        int missed=0;
        void Progress(int index, ExportResult result)
        {
            var component = choices[index].Row;
            if (result.Dimensions.Length != 0)
                SetLayoutDimensions(component, result.Dimensions, result);
            results[component] = result;
            foreach (var row in Occurrences(component)) ShowPartCheck(row);
            foreach (var note in result.Warnings) notices.Add((component, new ReviewIssue(note)));
            foreach (var error in result.Errors) errors.Add((component, error));
            string auto = choices[index].Dxf && !component.FromSolid && !component.Unfold ? " · Авторазвёртка, проверьте сторону" : "";
            string warning = component.Warning.Length > 0 ? "\r\nВнимание! " + component.Warning : "";
            log.Add(component.Description + " · " + component.Quantity + " шт." + auto + warning + "\r\n" + result.Details);
            SetLiveText(status, $"Выгрузка файлов · {index + 1} из {choices.Length} · {component.Description}");
            ActiveMeter.Report("Выгрузка файлов · "+component.Description,index+1,choices.Length);
        }
        var settings = CurrentOptions(data);
        var order = production.ForOrder(!all, Volume);
        order.Corrections=corrections.ToArray();
        dialog?.BeginExport();
        Run("Проверяем имена файлов…", token =>
        {
            using var history=new ExportHistory(recoveryRoot);
            var targets=new ExportTargets(choices,target,order,false,true,token,history);
            token.ThrowIfCancellationRequested();
            if (targets.Existing.Count!=0 || targets.Preserved.Count!=0)
            {
                var answer=(DialogResult)Invoke(new Func<DialogResult>(()=>
                {
                    if(closeAfter || token.IsCancellationRequested) return DialogResult.Cancel;
                    using var ask=ProductionDialog.ConfirmExport(target,targets);
                    return ask.ShowDialog(owner);
                }));
                token.ThrowIfCancellationRequested();
                if(answer==DialogResult.OK && targets.Existing.Count!=0)
                    targets=new ExportTargets(choices,target,order,true,false,token,history);
                else if(answer!=DialogResult.Yes && answer!=DialogResult.OK) throw new OperationCanceledException();
            }
            token.ThrowIfCancellationRequested();
            Invoke(new Action(StartResults));
            Post(()=>Message("Проверка состава перед выгрузкой…"));
            var session = preview.Worker.Connect();
            int index = 0, files = 0;
            bool ok = true;
            void Status(string value) => Post(() => Message(value));
            bool KeepThreads(ExportChoice choice,string reason) => (bool)Invoke(new Func<bool>(() =>
                !closeAfter && !token.IsCancellationRequested && ContentDialog.Ask(owner,
                    "Сохранить резьбу в IGES?",reason+" Файл не создан. " +
                    "Повторить выгрузку этой детали с сохранением резьбы? " +
                    (choice.Options.HasFlag(ExportOptions.RemoveChamfers) ? "Удаление фасок останется включённым. " : "") +
                    "При отмене деталь будет пропущена.", "Повторить с резьбой",
                    new DialogSubject(choice.Row.Description,"Деталь · IGES",Symbol.Pipe))));
            var flats = new Dictionary<ComponentRow,ExportResult>();
            session.Export(data, choices, target, token, (choice, result) =>
            {
                if (result.Preview!=null)
                {
                    if (result.Errors.Count == 0)
                    {
                        var flat = SheetGeometryCache.CopyFlat(result);
                        flat.Warnings.AddRange(result.Warnings);
                        flats[choice.Row] = flat;
                    }
                    result.Preview=null;
                }
                files += result.Files.Count;
                ok &= result.Errors.Count == 0;
                int current = index++;
                SessionDiagnostics.Note($"Выгрузка {current+1}/{choices.Length} · {(choice.Dxf ? "DXF" : "IGES")} · файлов {result.Files.Count} · ошибок {result.Errors.Count} · предупреждений {result.Warnings.Count}");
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
            }, order, KeepThreads, targets);
            var requested = all ? settings : choices.ToDictionary(c => c.Row, c => settings[c.Row]);
            var docs = session.InspectProduct(data, requested, order.Report, true, token, Status, flats, order.Cards,
                blankReport: order.Pdo || order.BlankReport, prepareVersion: all && compared && ok, progress:InspectProgress);
            Status("Расчёт раскроя листов и труб…");
            session.CheckOutputSources(data,token,docs.Items);
            docs.WriteDocuments(target, order, token, true, ()=>session.CheckOutputSources(data,token,docs.Items));
            var extra = docs.Output;
            if (compared && ok && extra.Errors.Count == 0)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var version = session.Snapshot(data, settings, token, Status);
                    token.ThrowIfCancellationRequested();
                    session.CheckOutputSources(data,token);
                    version.Save(target, extra, ()=>session.CheckOutputSources(data,token));
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { extra.Errors.Add("Версия не сохранена · " + ex.Message); }
            }
            return (files, extra, docs.Plan, docs.Reports);
        }, result =>
        {
            if (result.Plan is { Sheets: >0 }) Remember(result.Plan);
            if (result.Reports!=null) AcceptReports(result.Reports);
            var notes = result.Plan?.ExportNotes(order, data.StandalonePart) ?? Array.Empty<StockNote>();
            foreach (var note in notes) notices.Add((note.Item.Row,note.Finding));
            var omitted = notes.Where(n => n.Omitted).ToArray();
            missed = omitted.Sum(n => n.Item.Row.Quantity);
            if (missed == 0 && result.Plan?.Missed > 0) result.extra.StockSummary = "";
            CompleteFiles(result.extra, result.files);
            if (missed > 0 || errors.Count > 0)
            {
                var summary = $"Создано файлов деталей {result.files} · ошибок {errors.Count} · вне раскроя {missed} шт.";
                var details = errors.Select(e => e.Item.Description + " · " + e.Text)
                    .Concat(omitted.Select(n =>
                        n.Item.Row.Description + " · " + n.Item.Row.Quantity + " шт. · " + n.Note));
                string notice = summary + "\r\n\r\n" + string.Join("\r\n", details.Distinct());
                log.Insert(0, notice);
                if (dialog==null && !closeAfter && Visible && !results.Values.Any(r=>r.Recovery.Count!=0))
                    ContentDialog.Warn(owner,"Комплект неполный",summary+"\r\nСверьте пропущенные позиции перед изготовлением.",notice);
            }
        },finished:failure=>
        {
            if (!started)
            {
                if (failure is OperationCanceledException) Message("Выгрузка отменена. Файлы не менялись.");
                if (dialog!=null && !dialog.IsDisposed)
                {
                    dialog.ResumeSetup();
                    if (failure!=null && failure is not OperationCanceledException && !closeAfter)
                        ContentDialog.Fail(dialog,"Не удалось подготовить выгрузку",failure);
                }
                return;
            }
            // Missing stock affects the cutting plan, not the location of the files already written.
            if(failure==null && errors.Count==0 && ExportScope.AllWritten(choices,results))
                RememberReportFolder(data.Product,target,true);
            var recovery=results.SelectMany(r=>r.Value.Recovery.Select(file=>(r.Key,file))).ToArray();
            if (failure!=null) log.Insert(0,status.Text);
            void ShowRecovery()
            {
                if (closeAfter || owner.IsDisposed || !owner.Visible) return;
                using var notice=new ExportRecoveryDialog(recovery);
                notice.ShowDialog(owner);
            }
            if (recovery.Length!=0)
            {
                const string warning="Версии файлов могут различаться. Повторите выгрузку в пустую папку.";
                log.Insert(0,warning);
                Message(warning,true);
            }
            // A sheet layout may create additional DXFs. Only part files belong to the two counters.
            if (dialog!=null && !dialog.IsDisposed)
                dialog.FinishExport(results.Values.SelectMany(r=>r.Files),results.Count,errors.Count,failure,status.Text,missed,
                    recovery.Length==0 ? null : ShowRecovery);
            if (recovery.Length!=0) ShowRecovery();
        });
    }

    private void SetBusyState()
    {
        bool ready = !Busy && composition != null;
        sourcePicker.Enabled = sourceAction.Enabled = !Busy;
        open.Enabled = inspect.Enabled = productionMenu.Enabled = reportsMenu.Enabled = onlyIssues.Enabled = ready;
        view.Enabled = refresh.Enabled = !Busy;
        units.Enabled = ready && composition!.Rows.Any(r => r.Section == SpecificationSection.Materials);
        parameters.Enabled = markMenu.Enabled = search.Enabled = resetSearch.Enabled = ready;
        viewMenu.Enabled = showPreview.Enabled = detailed.Enabled = !Busy;
        openModel.Enabled = ready && !FromDisk && table.CurrentRow?.Tag is ComponentNode;
        backToProduct.Visible = inspectingModel;
        backToProduct.Enabled = !Busy;
        preview.WaitingForAssembly = inspectingModel;
        preview.Paused = Busy || closeAfter || afterMeasurement != null || inspectingModel || InReports;
        table.Enabled = ready;
        resizeTools();
        if (actions != null && (Busy || !actions.AnchorButton.Visible)) actions.Close();
        if (CanAnalyze) CompositionAvailable?.Invoke();
    }

    private void Post(Action action)
    {
        try { BeginInvoke(action); }
        catch (InvalidOperationException) when (IsDisposed || Disposing) { }
    }

    private void SetLayoutDimensions(ComponentRow component, string dimensions, ExportResult result)
    {
        if (result.Preview!=null) UpdateChamferLines(component,result.Preview.HasChamferLines);
        SetDimensions(component,dimensions,"",result.CheckSheet(component));
    }

    private void SetDimensions(ComponentRow component, string dimensions, string problem, ReviewIssue[] sheetIssues)
    {
        component.Dimensions = dimensions;
        bool changed = sizeErrors.Remove(component) || !component.SheetIssues.SequenceEqual(sheetIssues);
        component.SheetIssues = sheetIssues;
        if (problem.Length != 0) sizeErrors[component] = problem;
        foreach (var row in Occurrences(component))
        {
            row.Cells["size"].Value = dimensions;
            row.Cells["size"].ToolTipText = problem.Length > 0 ? problem : "Габариты развёртки в мм · X × Y";
            if (changed || problem.Length != 0 || component.Flange != null) ShowPartCheck(row);
        }
        // Run.Finish and the last measurement fit the whole column once.
        // While results are streaming in only grow for a new wider value.
        var size = table.Columns["size"];
        int needed = TextRenderer.MeasureText(dimensions, this.UiFont(Small), Size.Empty,
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width + this.Dp(11);
        if (size.Width < needed) size.Width = Math.Min(needed, this.Dp(430));
        if (changed || problem.Length > 0) UpdateIssueCount();
        if (table.CurrentRow?.Tag is ComponentNode node && node.Item == component) ShowDetail(false);
    }

    private bool measurementPaused;

    // A lost session says nothing about the parts. Leave completed rows
    // untouched and wait for a successful refresh instead of retrying in a loop.
    internal void PauseMeasurements(Exception error)
    {
        measurementPaused = true;
        foreach (var row in RowsInTable)
            if (row.Tag is ComponentNode node && node.Item.CanDxf && node.Item.Dimensions.Length == 0)
                row.Cells["size"].Value = "—";
        Message("Замер приостановлен. " + (AssemblyUnavailableException.Shared(error)
            ? AssemblyUnavailableException.Explain(error) : error.Message), true);
    }

    private async void MeasureMissingSheets()
    {
        var snapshot = composition;
        if (Busy || snapshot == null || snapshot.Reference == 0 || closeAfter || measuring != null ||
            IsDisposed || inspectingModel || measurementPaused || InReports) return;
        var pending = snapshot.Rows.Where(row => row.CanDxf && row.Dimensions.Length == 0 &&
            (!row.SourceChanged || row.ChangeApproved)).ToArray();
        if (pending.Length == 0) return;
        var job = measuring = new CancellationTokenSource();
        var token = job.Token;
        bool Current() => !token.IsCancellationRequested && composition == snapshot && !IsDisposed;
        int completed=0;
        var measurementTime = System.Diagnostics.Stopwatch.StartNew();
        int failed = 0;
        var observer = new CadActivity { Worker=preview.Worker };
        dimensionsProgress.Start("Габариты",pending.Length,observer);
        try
        {
            foreach (var row in pending)
            {
                // Queue one part at a time. Never block the CAD thread waiting
                // for a higher-priority preview that needs the same thread.
                while (Current() && preview.PendingPreview is { } wait) await wait;
                if (!Current()) break;
                var (size, problem, issues, kind, chamferLines) = await preview.Worker.InvokeAsync(() =>
                {
                    using var observation = observer.Observe();
                    token.ThrowIfCancellationRequested();
                    var session = preview.Worker.Connect();
                    try
                    {
                        var m = session.MeasureSheet(snapshot, row, token);
                        return (m.Size, "", m.SheetIssues, (BlankKind?)m.Kind, m.ChamferLines);
                    }
                    catch (UnresolvedMirrorException ex)
                    {
                        return ("н/д", "", new[]{ReviewIssue.InspectionFailure(ex.Message,ex)}, (BlankKind?)null, false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException && !AssemblyUnavailableException.Shared(ex))
                    {
                        failed++;
                        if (failed <= 3) SessionDiagnostics.Finish("Габариты · позиция " + (completed + 1), measurementTime.Elapsed, ex);
                        return ("н/д", ex.Message, Array.Empty<ReviewIssue>(), (BlankKind?)null, false);
                    }
                });
                if (Current())
                {
                    if (kind is BlankKind measured)
                    {
                        UpdatePositionKind(row,measured);
                        UpdateChamferLines(row,chamferLines);
                    }
                    SetDimensions(row, size, problem, issues);
                    dimensionsProgress.Report("Габариты",++completed,pending.Length);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            SessionDiagnostics.Finish("Габариты", measurementTime.Elapsed, ex);
            if (Current()) PauseMeasurements(ex);
        }
        finally
        {
            SessionDiagnostics.Note($"Габариты · {completed} из {pending.Length} · ошибок {failed} · отмена {token.IsCancellationRequested} · {measurementTime.ElapsedMilliseconds} мс");
            if (measuring == job)
            {
                measuring = null;
                if (!IsDisposed) dimensionsProgress.Stop();
            }
            if (Current())
            {
                FitColumns("size", "result");
                if (FilteringIssues) UpdateTree(keepMessage:true);
                if (sortBy == "result") SortTree();
            }
            job.Dispose();
            if (!IsDisposed) AfterDocumentsClosed();
        }
    }

    private void Run<T>(string message, Func<CancellationToken, T> work, Action<T> show,
        string cancelled = "Остановлено. Готовые файлы оставлены в папке.", Action? after=null, bool keepTable=false,Action<Exception?>? finished=null)
    {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        SessionDiagnostics.Note("Начало · " + message.TrimEnd('…'));
        measuring?.Cancel();
        dimensionsProgress.Stop();
        var request = operation = new CancellationTokenSource();
        var observer = new CadActivity { Worker=preview.Worker };
        ActiveMeter.Start(message, observer: observer);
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
                SessionDiagnostics.Finish(message,watch.Elapsed,failure);
                ActiveMeter.Stop();
                operation = null;
                request.Dispose();
                SetBusyState();
                if (!keepTable)
                {
                    RefreshChecks();
                    if (!FilteringIssues) ShowDetail(false);
                    if (log.Count == 0 && composition != null && status.Text == message) ShowSelection();
                    FitColumns("size", "result");
                    if (sortBy == "result") SortTree();
                }
                ReportShutdownWarning(includeStatus: true);
                finished?.Invoke(failure);
                if (closeAfter && !Measuring) FindForm()?.Close();
                else MeasureMissingSheets();
                if (after!=null && !closeAfter && failure is not OperationCanceledException)
                    Post(()=>{ if(!IsDisposed && !Busy && !closeAfter) after(); });
            }
        }
        preview.Worker.Post(() =>
        {
            using var observation = observer.Observe();
            using var trace = SessionDiagnostics.Begin(message);
            try
            {
                request.Token.ThrowIfCancellationRequested();
                T result = work(request.Token);
                Post(() => Finish(() => show(result)));
            }
            catch (OperationCanceledException ex)
            {
                Post(() => Finish(() => Message(cancelled),ex));
            }
            catch (Exception ex)
            {
                var text = AssemblyUnavailableException.Shared(ex) ? AssemblyUnavailableException.Explain(ex) : ex.Message;
                Post(() => Finish(() => Message(text, true), ex));
            }
        });
    }
}
