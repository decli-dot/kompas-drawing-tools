using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KompasDrawingTools;

internal sealed class AssemblyGrid : DataGridView
{
    private readonly ContextMenuStrip copy = new();
    internal event Action<string>? CopyFailed;

    internal AssemblyGrid()
    {
        copy.Items.Add(new ToolStripMenuItem("Копировать ячейку", null, (_, _) => CopyText(false))
            { ShortcutKeyDisplayString = "Ctrl+C" });
        copy.Items.Add(new ToolStripMenuItem("Копировать строку", null, (_, _) => CopyText(true))
            { ShortcutKeyDisplayString = "Ctrl+Shift+C" });
        RowTemplate.ContextMenuStrip = copy;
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
                return cell.ReadOnly ? "" : cell.Value is true ? "Да" : "Нет";
            return Convert.ToString(cell.Value) ?? "";
        }
        return wholeRow ? string.Join("\t", Columns.Cast<DataGridViewColumn>().Where(c => c.Visible)
            .OrderBy(c => c.DisplayIndex).Select(c => Value(CurrentRow.Cells[c.Index])
                .Replace("\r", "").Replace("\n", " / ").Replace('\t', ' '))) :
            Value(CurrentCell).Replace("\r\n", "\n").Replace("\n", "\r\n");
    }

    public override DataObject GetClipboardContent() => new(DataFormats.UnicodeText, CopyValue(false));

    private void CopyText(bool row)
    {
        string text = CopyValue(row);
        if (text.Length == 0) return;
        try { Clipboard.SetText(text); }
        catch (ExternalException) { CopyFailed?.Invoke("Буфер обмена занят. Повторите копирование."); }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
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
        if (disposing) copy.Dispose();
        base.Dispose(disposing);
    }
}
