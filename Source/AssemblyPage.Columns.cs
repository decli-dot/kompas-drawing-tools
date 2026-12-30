using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using System.Windows.Forms.VisualStyles;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPage
{
    private static readonly Dictionary<string, ExportOptions> OptionFlags = new()
    {
        ["angles"] = ExportOptions.BendAngles, ["rightAngles"] = ExportOptions.RightAngles,
        ["chamferLines"] = ExportOptions.HideChamferLines,
        ["marking"] = ExportOptions.Mark, ["frw"] = ExportOptions.DebugFragment,
        ["allowance"] = ExportOptions.Allowance,
        ["sheetChamfers"] = ExportOptions.RemoveChamfers,
        ["maximum"] = ExportOptions.MaxThickness,
        ["chamfers"] = ExportOptions.RemoveChamfers, ["threads"] = ExportOptions.RemoveThreads
    };
    private readonly Dictionary<ComponentRow, ExportOptions> optionsByItem = new();
    private readonly Dictionary<ComponentRow, List<DataGridViewRow>> rowsByItem = new();

    private IEnumerable<DataGridViewRow> Occurrences(ComponentRow item) =>
        rowsByItem.TryGetValue(item, out var rows) ? rows : Array.Empty<DataGridViewRow>();
    private readonly Dictionary<string, CheckBoxState> checkHeaders = new();
    private string? sortBy;
    private SortOrder direction;

    private ExportOptions OptionsFor(ComponentRow item) =>
        optionsByItem.TryGetValue(item, out var options) ? options :
        item.Flange!=null ? ExportOptions.Allowance : ExportOptions.None;

    private int CheckColumnWidth(string name, string title)
    {
        int label = TextRenderer.MeasureText(title + " ▾", this.UiFont(Small), Size.Empty,
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
        int width = Math.Max(table.HeaderPixels(44), label + table.HeaderPixels(11));
        if (!HasModes(name)) return width;
        int caption = TextRenderer.MeasureText(ModeCaption(name,ExportOptions.BendAngles) + "  ▾", this.UiFont(Small),
            Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
        return Math.Max(width,Math.Max(table.HeaderPixels(112),caption+table.HeaderPixels(20)));
    }

    private void AddCheckColumn(string name, string title, string explanation, string? group = null)
    {
        int width = CheckColumnWidth(name, title);
        var column = new DataGridViewCheckBoxColumn
        {
            Name = name, HeaderText = title, Tag = explanation, Frozen = name == "select",
            MinimumWidth = width, Width = width,
            Resizable = DataGridViewTriState.False, SortMode = DataGridViewColumnSortMode.NotSortable
        };
        column.HeaderCell.Tag = group;
        column.CellTemplate=new ParameterCell();
        table.Columns.Add(column);
        checkHeaders[name] = CheckBoxState.UncheckedDisabled;
    }

    private void ConfigureColumnActions()
    {
        foreach (DataGridViewColumn col in table.Columns)
        {
            if (col.SortMode == DataGridViewColumnSortMode.Programmatic)
                col.HeaderCell.ToolTipText = (col.ToolTipText.Length == 0 ? "" : col.ToolTipText + "\n") +
                    "Сортировка внутри разделов. Третий щелчок вернёт исходный порядок.";
            if (col is DataGridViewCheckBoxColumn)
            {
                var menu = new ContextMenuStrip { Renderer = new ChoiceMenuRenderer() };
                menu.Items.Add((string)col.Tag).Enabled = false;
                if (HasModes(col.Name))
                {
                    void Scope(string title, ModeScope scope)
                    {
                        var entry = new ToolStripMenuItem(title);
                        menu.Items.Add(entry);
                        AddModeChoices(entry.DropDownItems, col.Name, null, mode => ApplyMode(col.Name, mode, scope));
                    }
                    Scope("Для всех", ModeScope.All);
                    Scope("Для найденных", ModeScope.Found);
                    Scope("Для отмеченных", ModeScope.Marked);
                }
                else
                {
                    menu.Items.Add("Выбрать все", null, (_, _) => SetColumn(col.Name, true));
                    menu.Items.Add("Снять все", null, (_, _) => SetColumn(col.Name, false));
                    menu.Items.Add(new ToolStripSeparator());
                    menu.Items.Add("Выбрать найденные", null, (_, _) => SetColumn(col.Name, true, true));
                    menu.Items.Add("Снять у найденных", null, (_, _) => SetColumn(col.Name, false, true));
                    if (col.Name != "select")
                    {
                        menu.Items.Add(new ToolStripSeparator());
                        menu.Items.Add("Включить у отмеченных", null, (_, _) => SetColumn(col.Name, true, marked:true));
                        menu.Items.Add("Снять у отмеченных", null, (_, _) => SetColumn(col.Name, false, marked:true));
                    }
                }
                menu.Opening += (_, e) => e.Cancel = Busy || checkHeaders[col.Name] == CheckBoxState.UncheckedDisabled;
                col.HeaderCell.ContextMenuStrip = menu;
                table.Disposed += (_, _) => menu.Dispose();
            }
        }
        table.CellPainting += PaintChecks;
        table.CellMouseClick += (_,e) =>
        {
            if (e.Button==MouseButtons.Left && e.RowIndex>=0 && e.ColumnIndex>=0)
                EditParameter(table.Rows[e.RowIndex].Cells[e.ColumnIndex]);
        };
        table.CellValueChanged += (_, e) =>
        {
            if (filling || e.RowIndex < 0 || e.ColumnIndex < 0 ||
                table.Columns[e.ColumnIndex] is not DataGridViewCheckBoxColumn column) return;
            var row = table.Rows[e.RowIndex];
            var cell = row.Cells[e.ColumnIndex];
            if (cell.ReadOnly || row.Tag is not ComponentNode node) return;
            SetCheck(node.Item, column.Name, cell.Value is true);
            SyncChecks(column.Name, node.Item);
        };
        table.ColumnHeaderMouseClick += (_, e) =>
        {
            if (Busy || composition == null || e.ColumnIndex < 0 || e.Button != MouseButtons.Left) return;
            var col = table.Columns[e.ColumnIndex];
            if (col is DataGridViewCheckBoxColumn)
            {
                var state = checkHeaders[col.Name];
                if (state == CheckBoxState.UncheckedDisabled || e.Y < table.LabelOffset(col)) return;
                if (table.GroupHeaderHeight == 0 || e.Y >= table.ColumnHeadersHeight - table.CheckHeight)
                    SetColumn(col.Name, state != CheckBoxState.CheckedNormal, onlyFound:SpecificGroup && col.Name=="select");
                else ShowColumnMenu(col);
            }
            else if (col.SortMode == DataGridViewColumnSortMode.Programmatic)
            {
                var next = sortBy != col.Name ? SortOrder.Ascending :
                    direction == SortOrder.Ascending ? SortOrder.Descending : SortOrder.None;
                ResetSort();
                if (next != SortOrder.None)
                {
                    sortBy = col.Name;
                    col.HeaderCell.SortGlyphDirection = direction = next;
                }
                SortTree();
            }
        };
        table.KeyDown += (_, e) =>
        {
            if (table.CurrentCell is ParameterCell cell && (e.KeyData==Keys.Space ||
                e.KeyData==Keys.Enter || e.KeyData==(Keys.Alt|Keys.Down)))
            {
                e.SuppressKeyPress=true;
                EditParameter(cell);
                return;
            }
            if (e.KeyData != (Keys.Shift | Keys.F10) ||
                table.CurrentCell?.OwningColumn is not DataGridViewCheckBoxColumn column) return;
            ShowColumnMenu(column);
            e.SuppressKeyPress = true;
        };
    }

    private void PaintChecks(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.ColumnIndex < 0 || table.Columns[e.ColumnIndex] is not DataGridViewCheckBoxColumn col) return;
        bool editable = e.RowIndex >= 0 && !table.Rows[e.RowIndex].Cells[e.ColumnIndex].ReadOnly;
        e.Paint(e.ClipBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.SelectionBackground |
            DataGridViewPaintParts.Border);
        e.Handled = true;
        if (e.RowIndex >= 0)
        {
            if (editable) PaintParameter(e,col.Name,Node(table.Rows[e.RowIndex]).Item);
            return;
        }
        var r = e.CellBounds;
        var state = checkHeaders[col.Name];
        bool enabled = table.Enabled && state != CheckBoxState.UncheckedDisabled;
        if (!enabled) state = CheckBoxState.UncheckedDisabled;
        int top = table.LabelOffset(col);
        int zone = table.GroupHeaderHeight > 0 ? table.CheckHeight : r.Height;
        if (table.GroupHeaderHeight > 0)
        {
            var label = new Rectangle(r.X, r.Y + top, r.Width, r.Height - top - zone);
            TextRenderer.DrawText(e.Graphics, col.HeaderText + " ▾", this.UiFont(Small), label, enabled ? Ink : Disabled,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
        if (col.Name!="select")
        {
            var control=new Rectangle(r.Left,r.Bottom-zone,r.Width,zone);
            PaintSwitch(e.Graphics,control,state==CheckBoxState.CheckedNormal,state==CheckBoxState.MixedNormal,enabled);
            return;
        }
        ChoiceMarks.Square(e.Graphics, new Rectangle(r.Left, r.Bottom-zone, r.Width, zone), table.HeaderPixels(16),
            state == CheckBoxState.CheckedNormal, state == CheckBoxState.MixedNormal, enabled);
    }

    private void ShowColumnMenu(DataGridViewColumn column)
    {
        if (checkHeaders[column.Name] == CheckBoxState.UncheckedDisabled) return;
        var rect = table.OptionHeaderBounds(column);
        column.HeaderCell.ContextMenuStrip.Show(table, new Point(rect.Left, rect.Bottom));
    }

    private static bool Eligible(ComponentRow item, string column)
    {
        if (column == "select") return item.CanDxf || item.CanIges;
        return Supports(item,column,OptionFlags[column],item.AvailableOptions);
    }

    // The same export flag has independent bulk controls for sheet DXF and tube IGES.
    private static bool Supports(ComponentRow item,string column,ExportOptions flag,ExportOptions allowed) =>
        (allowed&flag)!=0 && (flag!=ExportOptions.RemoveChamfers ||
            (column=="sheetChamfers" ? item.Blank!=null : item.TubePart));

    // The table and preview indicate visibility. Older projects have no hide flag.
    internal static bool EnabledFor(ExportOptions options, ExportOptions flag) =>
        flag == ExportOptions.HideChamferLines ? (options & flag) == 0 : (options & flag) != 0;

    private bool Checked(ComponentRow item, string column) =>
        column == "select" ? selected.Contains(item) : EnabledFor(OptionsFor(item), OptionFlags[column]);

    internal static ExportOptions SetAnnotation(ExportOptions current,ExportOptions flag,bool value)
    {
        if (flag==ExportOptions.HideChamferLines) value=!value;
        var next=value ? current|flag : current&~flag;
        if (flag==ExportOptions.RightAngles && value) next|=ExportOptions.BendAngles;
        if (flag==ExportOptions.BendAngles && !value) next&=~ExportOptions.RightAngles;
        return next;
    }

    private void SetCheck(ComponentRow item, string column, bool value)
    {
        if (column == "select")
        {
            if (value) selected.Add(item);
            else selected.Remove(item);
            return;
        }
        SetOption(item,OptionFlags[column],value);
    }

    private void SetOption(ComponentRow item, ExportOptions flag, bool value)
    {
        var current = OptionsFor(item);
        optionsByItem[item] = SetAnnotation(current,flag,value);
        if (optionsByItem[item]==current || flag==ExportOptions.DebugFragment) return;
        InvalidateReports();
        if (item.Blank?.Flag==flag || item.Preform && flag==item.PreformFlag)
        {
            lastLayout=null;
            if (item.Preform)
            {
                composition?.Flats.Forget(item);
                corrections.RemoveAll(e=>e.Includes(item));
                item.CutChoice=null;
                item.SheetIssues=Array.Empty<ReviewIssue>();
            }
            sizeErrors.Remove(item);
            item.PrepareBlank=value;
            UpdatePositionKind(item,BlankTypes.For(item));
            item.Dimensions=value && item.Blank is RoundBlank blank ? new SheetLayout(blank.Profile.Flat).Dimensions : "";
            if (!value) selected.Remove(item);
            foreach (var row in Occurrences(item))
            {
                row.Cells[0].ReadOnly=!item.CanDxf;
                row.Cells["size"].Value=item.Dimensions;
                row.Cells["size"].ToolTipText="";
            }
        }
        if (flag==ExportOptions.Allowance && item.Flange is FlangeBlank flange)
        {
            lastLayout=null;
            sizeErrors.Remove(item);
            item.Dimensions=flange.Dimensions(value);
            foreach (var row in Occurrences(item)) row.Cells["size"].Value=item.Dimensions;
        }
        coverage="Параметры изменены. Для обновления всех результатов повторите проверку изделия.";
        results.Remove(item);
        review.Remove(item);
        verified.Remove(item);
        operationIssues.Remove(item);
        notices.RemoveAll(issue => issue.Item == item);
        errors.RemoveAll(issue => issue.Item == item);
        item.PreviewProblem = "";
        RefreshPartCheck(item);
    }

    private IEnumerable<ComponentRow> FoundItems() => matches.Select(r => Node(r).Item).Distinct();

    private void SetColumn(string column, bool value, bool onlyFound = false, bool marked = false)
    {
        if (Busy || composition == null) return;
        table.EndEdit();
        IEnumerable<ComponentRow> targets = marked ? selected.ToArray() : onlyFound ? FoundItems() : composition.Rows;
        foreach (var row in targets)
            if (Eligible(row, column)) SetCheck(row, column, value);
        SyncChecks(column);
    }

    private void SelectParts(bool sheets)
    {
        if (composition == null) return;
        selected.UnionWith(composition.Rows.Where(item => sheets ? item.CanDxf : item.CanIges));
        SyncChecks("select");
    }

    // Multiple occurrences of a component all produce the same export file.
    // Keep the flags on the component and reflect them at each occurrence.
    private void SyncChecks(string column, ComponentRow? changed = null, bool refresh = true)
    {
        var sizing = table.AutoSizeRowsMode;
        filling = true;
        try
        {
            // Updating the same column for every row must not trigger one resize per checkbox.
            if (changed == null && sizing == DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders)
                table.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
            foreach (var row in changed == null ? RowsInTable : Occurrences(changed))
            {
                var item = Node(row).Item;
                if (column=="angles" || column=="rightAngles")
                {
                    string other=column=="angles" ? "rightAngles" : "angles";
                    if (!row.Cells[other].ReadOnly) row.Cells[other].Value=Checked(item,other);
                    table.InvalidateCell(row.Cells["angles"]);
                }
                if (item.NeedsPreparation && (column=="sheetChamfers" || column=="maximum"))
                    row.Cells[0].Value=selected.Contains(item);
                if (row.Cells[column].ReadOnly) continue;
                bool value = Checked(item, column);
                if (!Equals(row.Cells[column].Value, value)) row.Cells[column].Value = value;
            }
        }
        finally
        {
            table.AutoSizeRowsMode = sizing;
            filling = false;
        }
        if (!refresh) return;
        UpdateCheckHeaders();
        ShowSelection();
        if (column != "select") ShowDetail(false);
        if (column=="sheetChamfers" || column=="maximum")
        {
            if (!filtering && composition!=null)
                totals.Text=$"Позиций {composition.PositionCount}  ·  DXF {composition.Rows.Count(r=>r.CanDxf)}  ·  IGES {composition.Rows.Count(r=>r.CanIges)}";
            export.Enabled=!Busy && selected.Count>0;
            exportAll.Enabled=Busy || composition?.Rows.Any(r=>r.CanDxf || r.CanIges)==true;
        }
        if (column != "select" && FilteringIssues)
            Post(() => { if (!IsDisposed && FilteringIssues && !Busy) UpdateTree(); });
    }

    private void UpdateCheckHeaders()
    {
        // An occurrence can appear under several assemblies. Count each
        // position once and resolve its available operations only once.
        var columns=table.Columns.OfType<DataGridViewCheckBoxColumn>().ToArray();
        var flags=columns.Select(c=>c.Name=="select" ? ExportOptions.None : OptionFlags[c.Name]).ToArray();
        var totalsByColumn=new int[columns.Length];
        var checkedByColumn=new int[columns.Length];
        var foundByColumn=new int[columns.Length];
        var markedByColumn=new int[columns.Length];
        var found=filtering ? new HashSet<ComponentRow>(matches.Select(r=>Node(r).Item)) : null;
        bool forGroup=SpecificGroup;
        if (composition!=null)
            foreach (var item in composition.Rows)
            {
                bool visible=found?.Contains(item)==true;
                bool marked=selected.Contains(item);
                var available=item.AvailableOptions;
                var options=OptionsFor(item);
                for (int i=0;i<columns.Length;i++)
                {
                    var flag=flags[i];
                    if (flag==ExportOptions.None)
                    {
                        if (forGroup && !visible || !item.CanDxf && !item.CanIges) continue;
                        if (marked) checkedByColumn[i]++;
                    }
                    else
                    {
                        if (!Supports(item,columns[i].Name,flag,available)) continue;
                        if (EnabledFor(options,flag)) checkedByColumn[i]++;
                    }
                    totalsByColumn[i]++;
                    if (visible) foundByColumn[i]++;
                    if (marked) markedByColumn[i]++;
                }
            }
        for (int i=0;i<columns.Length;i++)
        {
            var col=columns[i];
            bool scoped=forGroup && col.Name=="select";
            int total=totalsByColumn[i], count=checkedByColumn[i], visible=foundByColumn[i], marked=markedByColumn[i];
            checkHeaders[col.Name] = total == 0 ? CheckBoxState.UncheckedDisabled :
                count == 0 ? CheckBoxState.UncheckedNormal :
                count == total ? CheckBoxState.CheckedNormal : CheckBoxState.MixedNormal;
            var menu = col.HeaderCell.ContextMenuStrip.Items;
            if (HasModes(col.Name))
            {
                menu[2].Available = filtering;
                menu[2].Enabled = visible != 0;
                menu[2].Text = $"Для найденных ({visible})";
                menu[3].Enabled = marked != 0;
                menu[3].Text = $"Для отмеченных ({marked})";
            }
            else
            {
                menu[3].Available = menu[4].Available = menu[5].Available = filtering;
                menu[4].Text = $"Выбрать найденные ({visible})";
                menu[5].Text = $"Снять у найденных ({visible})";
                menu[4].Enabled = menu[5].Enabled = visible != 0;
                if (col.Name != "select")
                {
                    menu[7].Enabled = menu[8].Enabled = marked != 0;
                    menu[7].Text = $"Включить у отмеченных ({marked})";
                    menu[8].Text = $"Снять у отмеченных ({marked})";
                }
            }
            col.HeaderCell.ToolTipText = (col.HeaderCell.Tag is string group ? group + " · " : "") +
                $"{col.Tag} · {count} из {total}\n" +
                (scoped ? "Только найденные в этой группе." : "Для всей модели. Другие варианты — в меню.");
            table.InvalidateCell(col.HeaderCell);
        }
    }

    private void ResetSort()
    {
        if (sortBy != null) table.Columns[sortBy].HeaderCell.SortGlyphDirection = SortOrder.None;
        sortBy = null;
        direction = SortOrder.None;
    }

    private static IEnumerable<IGrouping<SpecificationSection, ComponentNode>> Sections(ComponentNode node) =>
        node.Children.GroupBy(c => c.Item.Section).OrderBy(g => g.Key);

    private static IEnumerable<ComponentNode> DefaultOrder(IEnumerable<ComponentNode> group) =>
        group.OrderBy(c => c.Item.Purchased ? c.Item.Name : c.Item.Marking).ThenBy(c => c.Item.Name);

    private static IEnumerable<ComponentNode> FlatOrder(IEnumerable<ComponentNode> nodes) =>
        nodes.OrderBy(n => n.Item.Marking.Length == 0).ThenBy(n => n.Item.Marking).ThenBy(n => n.Item.Name);

    private void RebuildRows(AssemblyComposition? data, ComponentRow? restore = null)
    {
        // SuspendLayout alone does not stop DataGridView from measuring all
        // existing rows on each insertion. Measure once, with the final data.
        filling = true;
        table.SuspendLayout();
        try
        {
            table.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
            headings.Clear();
            matches.Clear();
            rowsByItem.Clear();
            searchFields.Clear();
            partIssues.Clear();
            table.Rows.Clear();
            if (data != null) Populate(data);
            beforeSearch = restore == null ? null : Occurrences(restore).FirstOrDefault();
            UpdateTree();
            FitColumns();
        }
        finally
        {
            filling = false;
            table.SizeContent();
            table.ResumeLayout();
        }
    }

    private void Populate(AssemblyComposition data)
    {
        if (table.Columns["material"].DisplayIndex > table.Columns["size"].DisplayIndex)
            table.Columns["material"].DisplayIndex = table.Columns["size"].DisplayIndex;
        // Insert once, then apply styles and tooltips that require an attached cell.
        var rows=new List<DataGridViewRow>();
        if (!Summary) AddBranch(data.Root,rows);
        else foreach (var node in FlatOrder(data.UniqueComponents)) rows.Add(CreateRow(node));
        if (rows.Count!=0) table.Rows.AddRange(rows.ToArray());
        foreach (var row in rows)
            if (row.Tag is ComponentNode) FormatNode(row);
        CheckSummaryRoot();
    }

    private void ShowField(string key, bool visible)
    {
        var col = table.Columns[key];
        if (col.Visible == visible) return;
        if (!visible && table.CurrentCell is { } current && current.OwningColumn == col)
            table.CurrentCell = current.OwningRow.Cells["name"];
        col.Visible = visible;
    }

    private void ShowApplicableColumns()
    {
        var items = filtering && (Summary || SpecificGroup) ? FoundItems() : composition?.Rows;
        bool separate = detailed.Checked;
        ShowField("mark", separate);
        ShowField("drawing", separate);
        ShowField("local", separate && !Summary);
        table.Columns["name"].HeaderText = separate ? "Наименование" : "Деталь";
        foreach (string key in OptionFlags.Keys)
            ShowField(key, key!="rightAngles" && EditingParameters && items?.Any(item => Eligible(item, key)) == true);
        table.UpdateHeaderHeight();
        var select=table.Columns["select"];
        select.MinimumWidth = table.HeaderPixels(39);
        select.Width=table.GroupHeaderHeight==0 ? select.MinimumWidth :
            TextRenderer.MeasureText(select.HeaderText + " ▾",this.UiFont(Small)).Width + table.HeaderPixels(10);
        AdjustWrappedColumns();
    }

    private void SwitchView()
    {
        if (composition == null || Busy) return;
        table.EndEdit();
        var keep = table.CurrentRow?.Tag as ComponentNode;
        var restore = beforeSearch?.Tag as ComponentNode;
        RebuildRows(composition, restore?.Item);
        if (sortBy != null) SortTree();
        var target = RowsInTable.FirstOrDefault(r => Node(r).Item == keep?.Item && r.Visible);
        if (target != null) table.GoToPosition(target);
        table.HorizontalScrollingOffset = 0;
    }

    private sealed class TreeOrder : IComparer
    {
        private readonly Dictionary<DataGridViewRow, int> rank = new();
        internal void Add(DataGridViewRow row) => rank.Add(row, rank.Count);
        public int Compare(object x, object y) =>
            rank[(DataGridViewRow)x].CompareTo(rank[(DataGridViewRow)y]);
    }

    // Rank intact subtrees, including section headers and hidden rows. Reorder
    // the existing rows to preserve export results, checkboxes and search state.
    private void SortTree()
    {
        if (composition == null) return;
        var rows = RowsInTable.ToDictionary(Node);
        var order = new TreeOrder();
        var comparer = StringComparer.Create(CultureInfo.GetCultureInfo("ru-RU"), true);
        string Key(ComponentNode node) => sortBy == "name" ? node.Item.Name :
            rows[node].Cells[sortBy!].Value as string ?? "";
        void Visit(ComponentNode node)
        {
            order.Add(rows[node]);
            foreach (var group in Sections(node))
            {
                order.Add(headings[group.First()]);
                var children = DefaultOrder(group);
                if (direction == SortOrder.Ascending) children = children.OrderBy(Key, comparer);
                if (direction == SortOrder.Descending) children = children.OrderByDescending(Key, comparer);
                foreach (var child in children) Visit(child);
            }
        }
        if (Summary)
        {
            var flat = FlatOrder(rows.Keys);
            if (direction == SortOrder.Ascending) flat = flat.OrderBy(Key, comparer);
            if (direction == SortOrder.Descending) flat = flat.OrderByDescending(Key, comparer);
            foreach (var node in flat) order.Add(rows[node]);
        }
        else Visit(composition.Root);
        var cell = table.CurrentCell;
        int scroll = table.HorizontalScrollingOffset;
        int first = table.FirstDisplayedScrollingRowIndex;
        int offset = cell?.OwningRow.Displayed == true && first >= 0 ? cell.RowIndex - first : -1;
        filling = true;
        try
        {
            table.EndEdit();
            table.Sort(order);
            if (sortBy != null) table.Columns[sortBy].HeaderCell.SortGlyphDirection = direction;
            if (cell?.Visible == true) table.CurrentCell = cell;
            if (offset >= 0 && cell != null && !cell.OwningRow.Displayed)
            {
                int start = Math.Max(0, cell.RowIndex - offset);
                while (start < cell.RowIndex && !table.Rows[start].Visible) start++;
                table.FirstDisplayedScrollingRowIndex = start;
                if (!cell.OwningRow.Displayed) table.FirstDisplayedScrollingRowIndex = cell.RowIndex;
            }
            table.HorizontalScrollingOffset = scroll;
            matches.Sort((a, b) => a.Index.CompareTo(b.Index));
        }
        finally { filling = false; }
        ShowDetail(false);
    }
}
