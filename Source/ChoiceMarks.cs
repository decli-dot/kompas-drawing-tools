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

// Keep native menu navigation, shortcuts and accessibility. All lists of
// commands, including generated submenus, share the same colours and spacing.
internal sealed class WorkshopMenu : ContextMenuStrip
{
    // WinForms reserves only the fixed system icon width when a menu has no images.
    // A transparent pixel lets it measure the column with our DPI-scaled ImageScalingSize.
    private readonly Bitmap column=new(1,1);

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) column.Dispose();
    }

    internal WorkshopMenu()
    {
        Renderer=new ChoiceMenuRenderer(column);
        BackColor=Surface;
        ForeColor=Ink;
        Font=Body;
    }

    protected override void OnOpening(System.ComponentModel.CancelEventArgs e)
    {
        base.OnOpening(e);
        if (e.Cancel) return;
        Control source=SourceControl ?? this;
        void Style(ToolStripDropDown menu)
        {
            menu.SuspendLayout();
            try
            {
                menu.Renderer=Renderer;
                menu.BackColor=Surface;
                menu.ForeColor=Ink;
                menu.Font=source.UiFont(Body);
                menu.ImageScalingSize=new Size(source.Dp(32),source.Dp(18));
                foreach (ToolStripItem item in menu.Items)
                {
                    if (item is not ToolStripMenuItem command) continue;
                    command.Image??=column;
                    command.Padding=new Padding(0,source.Dp(6),0,source.Dp(6));
                    if (command.HasDropDownItems) Style(command.DropDown);
                }
            }
            finally { menu.ResumeLayout(true); }
        }
        Style(this);
    }
}

internal sealed class ChoiceMenuRenderer : ToolStripProfessionalRenderer
{
    private readonly Image column;

    internal ChoiceMenuRenderer(Image column) { this.column=column; RoundedEdges=false; }

    protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e)
    {
        if (e.Item.Image!=column) base.OnRenderItemImage(e);
    }

    private static Color TextInk(ToolStripItem item) =>
        !item.Enabled ? Disabled : item.Selected ? SelectedInk : Ink;

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var fill=new SolidBrush(Surface);
        e.Graphics.FillRectangle(fill,e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen=new Pen(InputBorder);
        e.Graphics.DrawRectangle(pen,0,0,e.ToolStrip.Width-1,e.ToolStrip.Height-1);
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        int pad=e.ToolStrip.Dp(10);
        using var pen=new Pen(Border);
        e.Graphics.DrawLine(pen,pad,e.Item.Height/2,e.Item.Width-pad,e.Item.Height/2);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Enabled || !e.Item.Selected) return;
        int x=e.ToolStrip.Dp(4),y=e.ToolStrip.Dp(1);
        using var shape=Rounded(new Rectangle(x,y,e.Item.Width-2*x,e.Item.Height-2*y),e.ToolStrip.Dp(5));
        using var fill=new SolidBrush(SelectedRow);
        e.Graphics.FillPath(fill,shape);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        if (e.Item!=null) e.ArrowColor=TextInk(e.Item);
        base.OnRenderArrow(e);
    }

    // Draw every indicator in the same leading column as the vector icons.
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        var owner=e.ToolStrip;
        var ink=TextInk(e.Item);
        bool shortcut=e.Item is ToolStripMenuItem item && item.Text!=e.Text;
        if (!shortcut && e.Item is ToolStripMenuItem command)
        {
            var area=new Rectangle(owner.Dp(3),0,e.TextRectangle.Left-owner.Dp(6),command.Height);
            Color accent=!command.Enabled || SystemInformation.HighContrast ? ink : Blue;
            if (command.Checked || command.CheckState==CheckState.Indeterminate)
                ChoiceMarks.Square(e.Graphics,area,owner.Dp(15),true,command.CheckState==CheckState.Indeterminate,command.Enabled,accent);
            else if (command.Tag is Symbol icon && icon!=Symbol.None)
            {
                int size=Math.Min(area.Width,owner.Dp(18));
                WorkshopIcons.Draw(e.Graphics,icon,new Rectangle(area.X+(area.Width-size)/2,(area.Height-size)/2,size,size),accent);
            }
        }
        if (shortcut && e.Item.Enabled && !e.Item.Selected) ink=Muted;
        var label=e.TextRectangle;
        label.Y=0;
        label.Height=e.Item.Height;
        TextRenderer.DrawText(e.Graphics,e.Text,e.TextFont,label,ink,
            (e.TextFormat & ~TextFormatFlags.Bottom)|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter);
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
    internal Func<ListViewItem,bool>? CanCheck { get; set; }

    internal SquareListView()
    {
        OwnerDraw = true;
        DoubleBuffered = true;
        ThemeScrollBar(this);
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

    protected override void OnItemCheck(ItemCheckEventArgs e)
    {
        if (CanCheck!=null && e.Index>=0 && e.Index<Items.Count && !CanCheck(Items[e.Index]))
        {
            e.NewValue=CheckState.Unchecked;
            return;
        }
        base.OnItemCheck(e);
    }

    protected override void OnDrawItem(DrawListViewItemEventArgs e) => e.DrawDefault = View!=View.Details;

    protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
    {
        var cell = e.Bounds;
        cell.Width = Math.Min(cell.Width, Columns[e.ColumnIndex].Width);
        bool selected = e.Item.Selected && (Focused || !HideSelection);
        Color bg = selected ? SelectedRow : e.Item.BackColor;
        Color ink = selected ? SelectedInk : e.Item.ForeColor;
        using var fill = new SolidBrush(bg);
        e.Graphics.FillRectangle(fill, cell);
        bool mark = CheckBoxes && e.ColumnIndex == 0;
        int gutter = this.Dp(mark ? 20 : 6);
        if (mark && CanCheck?.Invoke(e.Item)!=false) ChoiceMarks.Square(e.Graphics, new Rectangle(cell.Left,cell.Top,gutter,cell.Height),
            this.Dp(15),e.Item.Checked,enabled:Enabled, ink:selected ? SelectedInk : (Color?)null);
        cell.X += gutter;
        cell.Width = Math.Max(1,cell.Width - gutter);
        TextRenderer.DrawText(e.Graphics,e.SubItem.Text,e.Item.Font,cell,ink,TextFormatFlags.EndEllipsis |
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        if (e.ColumnIndex == 0 && Focused && e.Item.Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics,cell,ink,bg);
    }
}
