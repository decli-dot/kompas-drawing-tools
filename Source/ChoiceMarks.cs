using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// Use the same marks in the grid, native lists, drop-downs and menus.
// Keep their original selection models, focus, keyboard and accessibility behavior.
internal static class ChoiceMarks
{
    internal static void Square(Graphics g, Rectangle area, int size, bool selected,
        bool mixed = false, bool enabled = true, Color? ink = null)
    {
        size = Math.Min(size, Math.Min(area.Width, area.Height) - 2);
        if (size < 5) return;
        var state = g.Save();
        try
        {
            var box = new RectangleF(area.X + (area.Width-size)/2f, area.Y + (area.Height-size)/2f, size, size);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color color = !enabled ? Disabled : ink ?? (selected || mixed ? Blue : Muted);
            using var outline = new Pen(color, Math.Max(1, size/13f));
            using var border = Rounded(box, size/5f);
            g.DrawPath(outline, border);
            if (!selected && !mixed) return;
            using var fill = new SolidBrush(color);
            float inset = size * .16f;
            box.Inflate(-inset, mixed ? -size*.41f : -inset);
            using var center = Rounded(box, size*.08f);
            g.FillPath(fill, center);
        }
        finally { g.Restore(state); }
    }

    internal static void Switch(Graphics g, Rectangle area, int height, bool on, bool mixed, bool enabled, bool hot = false)
    {
        int h = Math.Min(height, Math.Min(area.Height - 2, (area.Width - 2)/2));
        if (h < 5) return;
        int w = 2*h, pad = Math.Max(1, (int)Math.Round(h*(hot ? .13 : .17)));
        var box = new Rectangle(area.Left+(area.Width-w)/2, area.Top+(area.Height-h)/2, w, h);
        var saved = g.Save();
        try
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color line = enabled ? (on || mixed ? Primary : Muted) : Disabled;
            using var path = Rounded(box, h/2f);
            using var fill = new SolidBrush(on && !mixed ? line : Blend(Surface, line, hot ? .17f : .08f));
            using var outline = new Pen(line, Math.Max(1,h/16f));
            using var knob = new SolidBrush(on && !mixed ? enabled ? OnPrimary : Surface : line);
            g.FillPath(fill,path);
            g.DrawPath(outline,path);
            int d = h-2*pad;
            if (mixed) g.FillRectangle(knob,box.Left+w/4,box.Top+(h-pad)/2,w/2,pad);
            else g.FillEllipse(knob,on ? box.Right-pad-d : box.Left+pad,box.Top+pad,d,d);
        }
        finally { g.Restore(saved); }
    }
}

internal sealed class ChoiceMenuRenderer : ToolStripProfessionalRenderer
{
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        if (e.Item.Tag is Symbol icon && icon != Symbol.None && e.Item is ToolStripMenuItem { Checked: false })
        {
            int size = Math.Min(e.TextRectangle.Left - 4, e.Item.Height - 4);
            var bounds = new Rectangle((e.TextRectangle.Left-size)/2, (e.Item.Height-size)/2, size, size);
            WorkshopIcons.Draw(e.Graphics,icon,bounds,e.TextColor);
        }
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        Color ink = e.Item.Selected && SystemInformation.HighContrast ? SystemColors.HighlightText : e.Item.ForeColor;
        ChoiceMarks.Square(e.Graphics,e.ImageRectangle,e.ImageRectangle.Height,true,
            e.Item is ToolStripMenuItem { CheckState: CheckState.Indeterminate }, e.Item.Enabled, ink);
    }
}

internal sealed class SquareCheckedList : CheckedListBox
{
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        e.DrawBackground();
        if (e.Index < 0 || e.Index >= Items.Count) return;
        var bounds = e.Bounds;
        int width = this.Dp(24);
        var color = (e.State & DrawItemState.Selected) != 0 ? SystemColors.HighlightText : ForeColor;
        ChoiceMarks.Square(e.Graphics, new Rectangle(bounds.X,bounds.Y,width,bounds.Height),
            this.Dp(15), GetItemChecked(e.Index), enabled:Enabled, ink:color);
        bounds.X += width;
        bounds.Width -= width;
        TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, bounds, color,
            TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        e.DrawFocusRectangle();
    }
}

// Keep the native state images and hit testing intact. Replacing StateImageList
// during handle creation can trigger a second CreateHandle on .NET Framework.
internal sealed class SquareListView : ListView
{
    internal SquareListView()
    {
        OwnerDraw = true;
        DoubleBuffered = true;
    }

    protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
    {
        if (HeaderStyle != ColumnHeaderStyle.Nonclickable) { e.DrawDefault = true; return; }
        using var fill = new SolidBrush(Subtle);
        using var border = new Pen(Border);
        var cell = e.Bounds;
        e.Graphics.FillRectangle(fill, cell);
        e.Graphics.DrawLine(border, cell.Right - 1, cell.Top, cell.Right - 1, cell.Bottom - 1);
        e.Graphics.DrawLine(border, cell.Left, cell.Bottom - 1, cell.Right, cell.Bottom - 1);
        cell.Inflate(-this.Dp(6), 0);
        if (cell.Width > 0) TextRenderer.DrawText(e.Graphics, e.Header.Text, Font, cell, Ink,
            TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }

    protected override void OnDrawItem(DrawListViewItemEventArgs e) => e.DrawDefault = !CheckBoxes;

    protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
    {
        if (!CheckBoxes) { e.DrawDefault = true; return; }
        var cell = e.Bounds;
        cell.Width = Math.Min(cell.Width, Columns[e.ColumnIndex].Width);
        bool selected = e.Item.Selected && (Focused || !HideSelection);
        Color bg = selected ? SelectedRow : e.Item.BackColor;
        Color ink = selected ? SelectedInk : e.Item.ForeColor;
        using var fill = new SolidBrush(bg);
        e.Graphics.FillRectangle(fill, cell);
        int gutter = this.Dp(e.ColumnIndex == 0 ? 20 : 6);
        if (e.ColumnIndex == 0) ChoiceMarks.Square(e.Graphics, new Rectangle(cell.Left,cell.Top,gutter,cell.Height),
            this.Dp(15),e.Item.Checked,enabled:Enabled, ink:selected ? SelectedInk : (Color?)null);
        cell.X += gutter;
        cell.Width = Math.Max(1,cell.Width - gutter);
        TextRenderer.DrawText(e.Graphics,e.SubItem.Text,e.Item.Font,cell,ink,TextFormatFlags.EndEllipsis |
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        if (e.ColumnIndex == 0 && Focused && e.Item.Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics,cell,ink,bg);
    }
}
