using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// One native vertical scroll area per column. Measure after DPI scaling, including
// line breaks and translated catalog captions. Changes to the preview can replace
// the tail only, so typing never replaces the TextBox or resets its selection.
internal sealed class BuilderStack : Panel
{
    private readonly List<(Control[] Cells, int Columns, int Minimum, int Height, int Gap)> rows = new();
    private bool arranging;
    private int pad;

    internal BuilderStack()
    {
        AutoScroll = true;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        DoubleBuffered = true;
        ThemeScrollBar(this);
        ClientSizeChanged += (_, _) => MeasureRows();
    }

    internal bool CenterPrompt { get; set; }
    internal int RowCount => rows.Count;
    internal int ScrollOffset => -AutoScrollPosition.Y;

    internal void Begin(int keep = 0)
    {
        arranging = true;
        SuspendLayout();
        if (keep == 0)
        {
            // Build controls at their final size before WinForms creates their handles.
            CenterPrompt = false;
            Visible = false;
        }
        for (int i = rows.Count - 1; i >= keep; i--)
        {
            foreach (var child in rows[i].Cells) child.Dispose();
            rows.RemoveAt(i);
        }
    }

    internal void End(int offset = 0, int padding = 12)
    {
        pad = padding;
        FitFonts(this, initial:true);
        arranging = false;
        MeasureRows();
        Visible = true;
        ResumeLayout(true);
        AutoScrollPosition = new Point(0, offset);
    }

    internal void Divider(int gap = 4) =>
        Add(new Panel { BackColor = Border, TabStop = false, Enabled = false }, 1, gap);

    internal void Add(Control item, int height = 0, int gap = 8) =>
        Append(new[] { item }, 1, 0, height, gap);

    internal void GridRow(IEnumerable<Control> items, int columns, int minimum = 100, int gap = 8, int height = 0) =>
        Append(items.ToArray(), columns, minimum, height, gap);

    // The first cell takes the remaining space. Icons and commands stay aligned
    // with it even for a wrapped caption or a multi-line preview.
    internal void Line(Control first, int gap, params Control[] actions) =>
        Append(new[] { first }.Concat(actions).ToArray(), 0, 0, 0, gap);

    private void Append(Control[] cells, int columns, int min, int height, int gap)
    {
        if (cells.Length == 0) return;
        rows.Add((cells, columns, min, height, gap));
        foreach (var cell in cells)
        {
            cell.Dock = DockStyle.None;
            cell.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            cell.TabIndex = Controls.Count;
            if (cell is Label or DemandPreviewBox or OptionCheck) cell.BackColor = BackColor;
            Controls.Add(cell);
        }
    }

    private int Measure(Control c, int width)
    {
        if (c is CommandButton button) return button.WrappedHeight(width);
        if (c is Label || c is DemandPreviewBox)
        {
            var limit = new Size(Math.Max(1, width - c.Padding.Horizontal - this.Dp(c is Label ? 1 : 6)), int.MaxValue);
            const TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix |
                TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl;
            int h = TextRenderer.MeasureText(c.Text, c.Font, limit, flags).Height;
            return Math.Max(c.Font.Height, h) + c.Padding.Vertical + this.Dp(c is Label ? 3 : 5);
        }
        return this.Dp(34);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        // WinForms can retain the old display width after the vertical bar
        // appears during a parent resize. Reconcile it with the measured cells.
        if (HorizontalScroll.Visible && ClientSize.Width > 0) base.OnLayout(e);
    }

    internal void MeasureRows()
    {
        if (arranging || IsDisposed || Disposing || ClientSize.Width < 1) return;
        arranging = true;
        try
        {
            SuspendLayout();
            int x = this.Dp(pad), y = x, gap = this.Dp(7);
            int available = Math.Max(1, Width - 2 * x), top = x;
            // Keep a short first question in the upper third of the free area.
            int wanted = Place(available, false);
            if (wanted > Height) available = Math.Max(1, available - SystemInformation.VerticalScrollBarWidth);
            else if (CenterPrompt) top += (Height - wanted) / 3;
            int extent = Place(available, true);
            AutoScrollMinSize = new Size(0, extent);
            int Place(int width, bool apply)
            {
                y = top;
                foreach (var row in rows)
                {
                    if (y > top) y += this.Dp(row.Gap);
                    var items = row.Cells;
                    if (row.Columns == 0)
                    {
                        int right = x + width;
                        for (int i = items.Length - 1; i > 0; i--)
                        {
                            Control item = items[i];
                            int actionWidth = item.Text.Length == 0 ? this.Dp(34) :
                                Math.Max(this.Dp(34), item.GetPreferredSize(Size.Empty).Width);
                            right -= actionWidth;
                            if (apply) item.SetBounds(right, y + AutoScrollPosition.Y, actionWidth, this.Dp(34));
                            right -= gap;
                        }
                        int w = Math.Max(1, right - x);
                        int h = Math.Max(Measure(items[0], w), this.Dp(34));
                        if (apply)
                        {
                            int align = items[0] is DemandPreviewBox ? Math.Max(0, (h - Measure(items[0], w)) / 2) : 0;
                            items[0].SetBounds(x, y + AutoScrollPosition.Y + align, w, h - align);
                            if (items[0] is not DemandPreviewBox)
                                for (int i = 1; i < items.Length; i++)
                                    items[i].Top = y + AutoScrollPosition.Y + (h - items[i].Height) / 2;
                        }
                        y += h;
                        continue;
                    }
                    int columns = Math.Max(1, Math.Min(row.Columns, (width + gap) / Math.Max(1, this.Dp(row.Minimum) + gap)));
                    int cellWidth = Math.Max(1, (width + gap) / columns - gap);
                    for (int start = 0; start < items.Length; start += columns)
                    {
                        if (start != 0) y += gap;
                        int h = this.Dp(row.Height);
                        int end = Math.Min(start + columns, items.Length);
                        if (h == 0) for (int j = start; j < end; j++) h = Math.Max(h, Measure(items[j], cellWidth));
                        if (apply) for (int j = start; j < end; j++)
                        {
                            int col = j - start;
                            int left = col * (width + gap) / columns;
                            int right = (col + 1) * (width + gap) / columns - gap;
                            items[j].SetBounds(x + left, y + AutoScrollPosition.Y, Math.Max(1, right - left), h);
                        }
                        y += h;
                    }
                }
                return y + x;
            }
        }
        finally
        {
            ResumeLayout(true);
            arranging = false;
        }
    }
}
