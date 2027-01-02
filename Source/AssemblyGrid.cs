using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed class AssemblyGrid : WorkshopGrid
{
    internal const string SheetTitle = "Листовые заготовки";
    internal const string TubeTitle = "Трубные заготовки";
    private readonly Dictionary<string, DataGridViewColumn[]> groups = new();
    internal int GroupHeaderHeight { get; private set; }
    internal int LabelOffset(DataGridViewColumn column) => column.HeaderCell.Tag is string ? GroupHeaderHeight : 0;
    internal int HeaderPixels(int value) => this.Dp(value);
    internal int CheckHeight => HeaderPixels(27);
    internal readonly ContextMenuStrip RowMenu = new WorkshopMenu();
    private DataGridViewRow? menuRow;
    internal event Action<string>? CopyFailed;
    internal event Action<ComponentNode>? OpenModelRequested;
    internal event Action? DetailsRequested;

    internal AssemblyGrid()
    {
        var open = new ToolStripMenuItem("Открыть в КОМПАСе", null, (_, _) => OpenCurrentModel())
            { ShortcutKeyDisplayString = "Ctrl+Enter" };
        RowMenu.Items.Add(open);
        RowMenu.Items.Add(new ToolStripMenuItem("Сведения…",null,(_,_)=>ShowCurrentDetails())
            { ShortcutKeyDisplayString="Ctrl+I" });
        RowMenu.Items.Add(new ToolStripSeparator());
        var copyMark = new ToolStripMenuItem("Копировать обозначение", null, (_, _) =>
        {
            if (CurrentRow?.Tag is ComponentNode node) CopyText(node.Item.Marking);
        });
        RowMenu.Opening += (_, e) =>
        {
            if (CurrentRow?.Tag is not ComponentNode node) { e.Cancel = true; return; }
            open.Text = node.OpenModelCaption;
            copyMark.Visible = !Columns["mark"].Visible && node.Item.Marking.Length != 0;
        };
        RowMenu.Items.Add(new ToolStripMenuItem("Копировать ячейку", null, (_, _) => CopyText(false))
            { ShortcutKeyDisplayString = "Ctrl+C" });
        RowMenu.Items.Add(new ToolStripMenuItem("Копировать строку", null, (_, _) => CopyText(true))
            { ShortcutKeyDisplayString = "Ctrl+Shift+C" });
        RowMenu.Items.Add(copyMark);
    }

    // Each attached Visible change forces WinForms to recompute the scrolling range.
    // For large changes update the same unbound rows off the grid, in their sorted order.
    internal void SetVisibility(List<(DataGridViewRow Row, bool Visible)> changed)
    {
        if (changed.Count < 64)
        {
            foreach (var change in changed) change.Row.Visible = change.Visible;
            return;
        }
        var sizing = AutoSizeRowsMode;
        var rows = Rows.Cast<DataGridViewRow>().ToArray();
        var current = CurrentCell;
        int left = HorizontalScrollingOffset;
        try
        {
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
            Rows.Clear();
            foreach (var change in changed) change.Row.Visible = change.Visible;
            Rows.AddRange(rows);
            if (current?.Visible == true) CurrentCell = current;
            HorizontalScrollingOffset = left;
        }
        finally { AutoSizeRowsMode = sizing; }
    }

    internal void GoToPosition(DataGridViewRow row)
    {
        CurrentCell = row.Cells["name"];
        RevealPosition();
    }

    // WinForms scrolls to the cell before wrapping the newly displayed rows.
    // When they grow, the destination can end up below the viewport again.
    internal void RevealPosition()
    {
        if (AutoSizeRowsMode != DataGridViewAutoSizeRowsMode.DisplayedCellsExceptHeaders ||
            !Visible || CurrentRow is not { Visible: true, Frozen: false } row ||
            Height <= ColumnHeadersHeight) return;
        int first;
        do
        {
            first = FirstDisplayedScrollingRowIndex;
            if (first == row.Index) return;
            // DisplayedCells calculates heights on WM_PAINT. Flush just this grid,
            // then advance only if the selected position still lies below the edge.
            Update();
            int bottom = ClientSize.Height - (HorizontalScrollBar.Visible ? HorizontalScrollBar.Height : 0);
            if (row.Displayed && GetRowDisplayRectangle(row.Index, false).Bottom <= bottom) return;
            FirstDisplayedScrollingRowIndex = row.Index;
        } while (FirstDisplayedScrollingRowIndex > first);
    }

    private void OpenCurrentModel()
    {
        if (Enabled && CurrentRow?.Tag is ComponentNode node) OpenModelRequested?.Invoke(node);
    }

    private void ShowCurrentDetails()
    {
        if (!Enabled || CurrentRow?.Tag is not ComponentNode) return;
        DetailsRequested?.Invoke();
        if (CanFocus) Focus();
    }

    internal void UpdateHeaderHeight()
    {
        groups.Clear();
        var grouped = Columns.Cast<DataGridViewColumn>().Where(c => c.Visible && c.HeaderCell.Tag is string);
        foreach (var group in grouped.GroupBy(c => (string)c.HeaderCell.Tag))
        {
            var columns = groups[group.Key] = group.ToArray();
            // A tube may have only threads or only chamfers. Keep the full caption
            // readable, then restore normal widths when both options return.
            int titleWidth = TextRenderer.MeasureText(group.Key, this.UiFont(Strong), Size.Empty,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + HeaderPixels(8);
            int extra = Math.Max(0, titleWidth - columns.Sum(c => c.MinimumWidth));
            foreach (var column in columns)
                column.Width = column.MinimumWidth + (extra + columns.Length - 1) / columns.Length;
        }
        GroupHeaderHeight = groups.Count > 0 ? HeaderPixels(26) : 0;
        ColumnHeadersHeight = GroupHeaderHeight == 0 ? HeaderPixels(37) : HeaderPixels(51) + GroupHeaderHeight;
        Invalidate(new Rectangle(0, 0, Width, ColumnHeadersHeight));
    }

    // WinForms can still report Displayed=false for the last partly visible
    // column after a search. Clip the contiguous header span to the viewport.
    private Rectangle HeaderSpan(DataGridViewColumn first, int width, int height)
    {
        int frozen = GetCellDisplayRectangle(0, -1, true).Left;
        int left = frozen - HorizontalScrollingOffset;
        foreach (DataGridViewColumn column in Columns)
        {
            if (!column.Visible || column.DisplayIndex >= first.DisplayIndex) continue;
            left += column.Width;
            if (column.Frozen) frozen += column.Width;
        }
        int right = Math.Min(left + width, ClientSize.Width - (VerticalScrollBar.Visible ? VerticalScrollBar.Width : 0));
        left = Math.Max(left, frozen);
        return right > left ? Rectangle.FromLTRB(left, 0, right, height) : Rectangle.Empty;
    }

    // Resizing does not reselect the current cell, so WinForms can leave
    // part of a selected mode beyond the right edge of the viewport.
    internal void RevealOption(DataGridViewColumn column)
    {
        int start = 0;
        int space = ClientSize.Width - (VerticalScrollBar.Visible ? VerticalScrollBar.Width : 0);
        foreach (DataGridViewColumn other in Columns)
        {
            if (!other.Visible) continue;
            if (other.Frozen) space -= other.Width;
            else if (other.DisplayIndex < column.DisplayIndex) start += other.Width;
        }
        if (!column.Frozen && space >= column.Width)
            HorizontalScrollingOffset = Math.Min(start, Math.Max(HorizontalScrollingOffset, start + column.Width - space));
    }

    internal Rectangle GroupHeaderBounds(string title) => groups.TryGetValue(title, out var columns)
        ? HeaderSpan(columns[0], columns.Sum(c => c.Width), GroupHeaderHeight) : Rectangle.Empty;

    internal Rectangle OptionHeaderBounds(DataGridViewColumn column) => column.Frozen
        ? GetCellDisplayRectangle(column.Index, -1, true) : HeaderSpan(column, column.Width, ColumnHeadersHeight);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (GroupHeaderHeight == 0 || e.ClipRectangle.Top >= ColumnHeadersHeight) return;
        using var fill = new SolidBrush(Blend(Subtle, Accent, .09f));
        using var edge = new Pen(Border);
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        foreach (string title in groups.Keys)
        {
            var band = GroupHeaderBounds(title);
            if (band.IsEmpty) continue;
            e.Graphics.FillRectangle(fill, band);
            e.Graphics.DrawLine(edge, band.Left, band.Bottom-1, band.Right-1, band.Bottom-1);
            foreach (int x in new[] { band.Left, band.Right - 1 })
                e.Graphics.DrawLine(edge, x, band.Top, x, ColumnHeadersHeight-1);
            if (band.Width < HeaderPixels(30)) continue;
            var font = TextRenderer.MeasureText(title, this.UiFont(Strong), Size.Empty,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + HeaderPixels(8) <= band.Width
                ? this.UiFont(Strong) : this.UiFont(Small);
            TextRenderer.DrawText(e.Graphics, title, font, Rectangle.Inflate(band,-HeaderPixels(3),0), Ink, flags);
        }
    }

    protected override void OnScroll(ScrollEventArgs e)
    {
        base.OnScroll(e);
        if (GroupHeaderHeight != 0 && e.ScrollOrientation == ScrollOrientation.HorizontalScroll)
            Invalidate(new Rectangle(0, 0, Width, ColumnHeadersHeight));
    }

    // Each row with a ContextMenuStrip subscribes to its Disposed event. Rows.Clear()
    // alone would keep every former composition alive for the lifetime of the grid.
    // Right-click selects its row before WinForms looks up the context menu.
    protected override void OnCurrentCellChanged(EventArgs e)
    {
        var current = CurrentRow;
        if (menuRow != current)
        {
            if (menuRow != null) menuRow.ContextMenuStrip = null;
            menuRow = current;
            if (current != null) current.ContextMenuStrip = RowMenu;
        }
        base.OnCurrentCellChanged(e);
    }

    protected override void OnCellMouseDown(DataGridViewCellMouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right && e.RowIndex >= 0 && e.ColumnIndex >= 0)
            CurrentCell = Rows[e.RowIndex].Cells[e.ColumnIndex];
        base.OnCellMouseDown(e);
    }

    protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
    {
        base.OnCellPainting(e);
        if (e.Handled || e.ColumnIndex < 0 || e.RowIndex < 0 || !Focused ||
            e.ColumnIndex != CurrentCellAddress.X || e.RowIndex != CurrentCellAddress.Y) return;
        e.Paint(e.ClipBounds, e.PaintParts);
        using var pen = new Pen(InterfaceStyle.Accent);
        e.Graphics.DrawRectangle(pen, Rectangle.Inflate(e.CellBounds, -1, -1));
        e.Handled = true;
    }

    // Keep the row highlight for navigation, but copy the data of the focused
    // cell. Decorative branch arrows and the clipping ellipsis are not data.
    internal string CopyValue(bool wholeRow)
    {
        if (CurrentCell == null) return "";
        string Value(DataGridViewCell cell)
        {
            if (cell.OwningColumn.Name == "name" && cell.OwningRow.Tag is ComponentNode node)
                return node.Item.DisplayName;
            if (cell is DataGridViewCheckBoxCell)
                return AssemblyPage.ParameterMode(cell) ?? (cell.ReadOnly ? "" : cell.Value is true ? "Да" : "Нет");
            return Convert.ToString(cell.Value) ?? "";
        }
        string RowValue(DataGridViewColumn column)
        {
            string value = Value(CurrentRow.Cells[column.Index]);
            if (column.Name == "name" && !Columns["mark"].Visible && CurrentRow.Tag is ComponentNode node)
                return (node.Item.Marking + (node.Item.NoDrawing ? " БЧ" : "") + " - " + value).TrimStart(' ', '-');
            return value;
        }
        return wholeRow ? string.Join("\t", Columns.Cast<DataGridViewColumn>().Where(c => c.Visible)
            .OrderBy(c => c.DisplayIndex).Select(c => RowValue(c)
                .Replace("\r", "").Replace("\n", " / ").Replace('\t', ' '))) :
            Value(CurrentCell).Replace("\r\n", "\n").Replace("\n", "\r\n");
    }

    public override DataObject GetClipboardContent() => new(DataFormats.UnicodeText, CopyValue(false));

    private void CopyText(bool row) => CopyText(CopyValue(row));

    private void CopyText(string text)
    {
        if (text.Length == 0) return;
        try { Clipboard.SetText(text); }
        catch (ExternalException) { CopyFailed?.Invoke("Буфер обмена занят. Повторите копирование."); }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData==(Keys.Control|Keys.I))
        {
            ShowCurrentDetails();
            return true;
        }
        if (keyData == (Keys.Control | Keys.Enter))
        {
            OpenCurrentModel();
            return true;
        }
        if (keyData == (Keys.Control | Keys.C) || keyData == (Keys.Control | Keys.Insert) ||
            keyData == (Keys.Control | Keys.Shift | Keys.C))
        {
            CopyText((keyData & Keys.Shift) != 0);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) RowMenu.Dispose();
        base.Dispose(disposing);
    }
}
