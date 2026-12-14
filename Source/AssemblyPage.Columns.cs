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
        ["marking"] = ExportOptions.Mark, ["frw"] = ExportOptions.DebugFragment,
        ["allowance"] = ExportOptions.Allowance,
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

    private void AddCheckColumn(string name, string title, string explanation)
    {
        int label = TextRenderer.MeasureText(title, Small, Size.Empty,
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
        table.Columns.Add(new DataGridViewCheckBoxColumn
        {
            Name = name, HeaderText = title, Tag = explanation, Frozen = name == "select",
            Width = Math.Max(this.Dp(44), label + this.Dp(17)),
            Resizable = DataGridViewTriState.False, SortMode = DataGridViewColumnSortMode.NotSortable
        });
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
                var menu = new ContextMenuStrip();
                menu.Items.Add((string)col.Tag).Enabled = false;
                menu.Items.Add("Выбрать все", null, (_, _) => SetColumn(col.Name, true));
                menu.Items.Add("Снять все", null, (_, _) => SetColumn(col.Name, false));
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("Выбрать найденные", null, (_, _) => SetColumn(col.Name, true, true));
                menu.Items.Add("Снять у найденных", null, (_, _) => SetColumn(col.Name, false, true));
                menu.Opening += (_, e) => e.Cancel = Busy || checkHeaders[col.Name] == CheckBoxState.UncheckedDisabled;
                col.HeaderCell.ContextMenuStrip = menu;
                table.Disposed += (_, _) => menu.Dispose();
            }
        }
        table.CellPainting += PaintChecks;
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
                if (state == CheckBoxState.UncheckedDisabled) return;
                if (e.Y >= this.Dp(23))
                    SetColumn(col.Name, state != CheckBoxState.CheckedNormal);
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
            if (e.KeyData != (Keys.Shift | Keys.F10) ||
                table.CurrentCell?.OwningColumn is not DataGridViewCheckBoxColumn column) return;
            ShowColumnMenu(column);
            e.SuppressKeyPress = true;
        };
    }

    private void PaintChecks(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.ColumnIndex < 0 || table.Columns[e.ColumnIndex] is not DataGridViewCheckBoxColumn col) return;
        if (e.RowIndex >= 0 && !table.Rows[e.RowIndex].Cells[e.ColumnIndex].ReadOnly) return;
        e.Paint(e.ClipBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.SelectionBackground |
            DataGridViewPaintParts.Border);
        e.Handled = true;
        if (e.RowIndex >= 0) return;
        var r = e.CellBounds;
        var state = checkHeaders[col.Name];
        bool enabled = table.Enabled && state != CheckBoxState.UncheckedDisabled;
        if (!enabled) state = CheckBoxState.UncheckedDisabled;
        var label = new Rectangle(r.X, r.Y + this.Dp(2), r.Width, this.Dp(22));
        TextRenderer.DrawText(e.Graphics, col.HeaderText + " ▾", Small, label, enabled ? Ink : Disabled,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
            TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        Size size = CheckBoxRenderer.GetGlyphSize(e.Graphics, state);
        CheckBoxRenderer.DrawCheckBox(e.Graphics, new Point(r.X + (r.Width - size.Width) / 2,
            r.Bottom - (this.Dp(27) + size.Height) / 2), state);
    }

    private void ShowColumnMenu(DataGridViewColumn column)
    {
        if (checkHeaders[column.Name] == CheckBoxState.UncheckedDisabled) return;
        var rect = table.GetCellDisplayRectangle(column.Index, -1, true);
        column.HeaderCell.ContextMenuStrip.Show(table, new Point(rect.Left, rect.Bottom));
    }

    private static bool Eligible(ComponentRow item, string column) =>
        column == "select" ? item.CanDxf || item.CanIges : (item.AvailableOptions & OptionFlags[column]) != 0;

    private bool Checked(ComponentRow item, string column) =>
        column == "select" ? selected.Contains(item) : (OptionsFor(item) & OptionFlags[column]) != 0;

    internal static ExportOptions SetAnnotation(ExportOptions current,ExportOptions flag,bool value)
    {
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
        var flag = OptionFlags[column];
        var current = OptionsFor(item);
        optionsByItem[item] = SetAnnotation(current,flag,value);
        if (optionsByItem[item]==current || flag==ExportOptions.DebugFragment) return;
        if (item.Blank is RoundBlank blank && flag==blank.Flag)
        {
            item.PrepareBlank=value;
            item.Dimensions=value ? new SheetLayout(blank.Profile.Flat).Dimensions : "";
            if (!value) selected.Remove(item);
            foreach (var row in Occurrences(item))
            {
                row.Cells[0].ReadOnly=!item.CanDxf;
                row.Cells[0].ToolTipText=item.CanDxf ? ExportFiles.Stem(item)+".dxf" : item.BlankHint;
                row.Cells["size"].Value=item.Dimensions;
                row.Cells["size"].ToolTipText=item.CanDxf ? blank.Description : "";
            }
        }
        if (flag==ExportOptions.Allowance && item.Flange is FlangeBlank flange)
        {
            lastLayout=null;
            item.Dimensions=flange.Dimensions(value);
            foreach (var row in Occurrences(item))
            {
                row.Cells["size"].Value=item.Dimensions;
                row.Cells["size"].ToolTipText=flange.Sizes(value);
            }
        }
        if (item.Blank?.Flag==flag) lastLayout=null;
        coverage="Параметры изменены. Для обновления всех результатов повторите проверку изделия.";
        results.Remove(item);
        review.Remove(item);
        warnings.RemoveAll(issue => issue.Item == item);
        errors.RemoveAll(issue => issue.Item == item);
        ShowIssues();
        item.PreviewProblem = "";
        RefreshPreviewStatus(item);
    }

    private IEnumerable<ComponentRow> FoundItems() => matches.Select(r => Node(r).Item).Distinct();

    private void SetColumn(string column, bool value, bool onlyFound = false)
    {
        if (Busy || composition == null) return;
        table.EndEdit();
        foreach (var row in onlyFound ? FoundItems() : composition.Rows)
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
    private void SyncChecks(string column, ComponentRow? changed = null)
    {
        filling = true;
        try
        {
            foreach (var row in changed == null ? RowsInTable : Occurrences(changed))
            {
                var item = Node(row).Item;
                if (column=="angles" || column=="rightAngles")
                {
                    string other=column=="angles" ? "rightAngles" : "angles";
                    if (!row.Cells[other].ReadOnly) row.Cells[other].Value=Checked(item,other);
                }
                if (item.Blank!=null && (column=="chamfers" || column=="maximum"))
                    row.Cells[0].Value=selected.Contains(item);
                if (row.Cells[column].ReadOnly) continue;
                bool value = Checked(item, column);
                if (!Equals(row.Cells[column].Value, value)) row.Cells[column].Value = value;
            }
        }
        finally { filling = false; }
        UpdateCheckHeaders();
        ShowSelection();
        if (column != "select") ShowDetail(false);
        if (column=="chamfers" || column=="maximum")
        {
            if (!filtering && composition!=null)
                totals.Text=$"Позиций {composition.Rows.Count-1}  ·  DXF {composition.Rows.Count(r=>r.CanDxf)}  ·  IGES {composition.Rows.Count(r=>r.CanIges)}";
            showLayout.Enabled=!Busy && composition?.Rows.Any(r=>r.CanDxf)==true;
            export.Enabled=!Busy && selected.Count>0;
            exportAll.Enabled=Busy || composition?.Rows.Any(r=>r.CanDxf || r.CanIges)==true;
        }
        if (column != "select" && onlyIssues.Checked)
            Post(() => { if (!IsDisposed && onlyIssues.Checked && !Busy) UpdateTree(); });
    }

    private void UpdateCheckHeaders()
    {
        foreach (DataGridViewCheckBoxColumn col in table.Columns.OfType<DataGridViewCheckBoxColumn>())
        {
            var rows = composition?.Rows.Where(r => Eligible(r, col.Name)).ToList();
            int total = rows?.Count ?? 0, count = rows?.Count(r => Checked(r, col.Name)) ?? 0;
            checkHeaders[col.Name] = total == 0 ? CheckBoxState.UncheckedDisabled :
                count == 0 ? CheckBoxState.UncheckedNormal :
                count == total ? CheckBoxState.CheckedNormal : CheckBoxState.MixedNormal;
            int visible = FoundItems().Count(row => Eligible(row, col.Name));
            var menu = col.HeaderCell.ContextMenuStrip.Items;
            menu[3].Available = menu[4].Available = menu[5].Available = filtering;
            menu[4].Text = $"Выбрать найденные ({visible})";
            menu[5].Text = $"Снять у найденных ({visible})";
            menu[4].Enabled = menu[5].Enabled = visible != 0;
            if (col.Name == "select")
            {
                found.Text = menu[4].Text;
                found.Size = found.GetPreferredSize(Size.Empty);
                found.Enabled = !Busy && visible != 0;
            }
            col.HeaderCell.ToolTipText = $"{col.Tag} · {count} из {total}\n" +
                "Галочка действует на всю сборку. Нажмите название для команд «Выбрать все» и «Снять все».";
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
        var sizing = table.AutoSizeRowsMode;
        filling = true;
        table.SuspendLayout();
        try
        {
            table.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
            headings.Clear();
            matches.Clear();
            rowsByItem.Clear();
            table.Rows.Clear();
            if (data != null) Populate(data);
            beforeSearch = restore == null ? null : Occurrences(restore).FirstOrDefault();
            UpdateTree();
            if (filtering) FitColumns();
        }
        finally
        {
            filling = false;
            table.AutoSizeRowsMode = sizing;
            table.ResumeLayout();
        }
    }

    private void Populate(AssemblyComposition data)
    {
        table.Columns["local"].Visible = !Summary;
        // With tube options the long material column would push the export
        // status off screen. Keep it beside the sizes for the whole session.
        bool tubeOptions = data.Rows.Any(r => (r.AvailableOptions & ExportOptions.Tube) != 0);
        table.Columns["result"].DisplayIndex = Summary ? table.Columns["qty"].DisplayIndex + 1 :
            table.Columns.Count - (tubeOptions ? 2 : 1);
        if (!Summary) AddNode(data.Root);
        else foreach (var node in FlatOrder(data.UniqueComponents)) AddNode(node);
    }

    private void ShowApplicableColumns()
    {
        if (composition == null) return;
        var items = filtering && Summary && matches.Count > 0 ? FoundItems() : composition.Rows;
        if (!showColumns.Checked && table.CurrentCell is { } current && OptionFlags.ContainsKey(current.OwningColumn.Name))
            table.CurrentCell = current.OwningRow.Cells["name"];
        foreach (string key in OptionFlags.Keys)
            table.Columns[key].Visible = showColumns.Checked && items.Any(item => Eligible(item, key));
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
        if (target != null) table.CurrentCell = target.Cells["name"];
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
