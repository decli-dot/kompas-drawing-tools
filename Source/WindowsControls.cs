using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace KompasDrawingTools;

internal class WorkshopGrid : DataGridView
{
    internal WorkshopGrid()
    {
        DoubleBuffered = true;
        InterfaceStyle.ThemeScrollBar(VerticalScrollBar);
        InterfaceStyle.ThemeScrollBar(HorizontalScrollBar);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        // WinForms fills the intersection with SystemColors.Control even
        // when the two scroll bars are already using the dark theme.
        if (!VerticalScrollBar.Visible || !HorizontalScrollBar.Visible || SystemInformation.HighContrast) return;
        using var corner=new SolidBrush(InterfaceStyle.Canvas);
        e.Graphics.FillRectangle(corner,VerticalScrollBar.Left,HorizontalScrollBar.Top,
            VerticalScrollBar.Width,HorizontalScrollBar.Height);
    }
}

// Use the Windows tab control for keyboard navigation, accessibility and page
// lifetime. Only the strip is painted to match the application's theme.
internal sealed class WorkspaceTabs : TabControl
{
    internal WorkspaceTabs()
    {
        Dock = DockStyle.Fill;
        AccessibleName = "Инструменты";
        Font = InterfaceStyle.Section;
        SizeMode = TabSizeMode.Fixed;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        FitTabs();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (IsHandleCreated) FitTabs();
    }

    private void FitTabs()
    {
        Font target = this.UiFont(Width < this.Dp(490) ? InterfaceStyle.Strong : InterfaceStyle.Section);
        if (!Font.Equals(target)) Font = target;
        int width = 0;
        foreach (TabPage page in TabPages)
            width = Math.Max(width, TextRenderer.MeasureText(page.Text, Font).Width);
        int iconSpace=Width>=2*(width+Font.Height+this.Dp(28))+this.Dp(90) ? Font.Height+this.Dp(8) : 0;
        var size = new Size(width + this.Dp(20)+iconSpace, Math.Max(this.Dp(42),Font.Height+this.Dp(12)));
        if (ItemSize != size) ItemSize = size;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(InterfaceStyle.Canvas);
        int y = DisplayRectangle.Top - 1;
        using var divider = new Pen(InterfaceStyle.Border);
        g.DrawLine(divider, 0, y, Width, y);
        using var marker = new SolidBrush(InterfaceStyle.Blue);
        for (int i = 0; i < TabCount; i++)
        {
            var tab = GetTabRect(i);
            bool selected = SelectedIndex == i;
            var ink = selected ? InterfaceStyle.Blue : InterfaceStyle.Muted;
            var caption=tab;
            int size=Math.Min(tab.Height-this.Dp(6),Font.Height);
            int needed=TextRenderer.MeasureText(TabPages[i].Text,Font).Width+size+this.Dp(7);
            if (size>0 && tab.Width>=needed)
            {
                int x=tab.Left+(tab.Width-needed)/2;
                WorkshopIcons.Draw(g,TabPages[i] is AssemblyPage?Symbol.Assembly:Symbol.Drawing,
                    new Rectangle(x,tab.Top+(tab.Height-size)/2,size,size),ink);
                caption.X+=size+this.Dp(7);
                caption.Width-=size+this.Dp(7);
            }
            TextRenderer.DrawText(g, TabPages[i].Text, Font, caption, ink, TextFormatFlags.HorizontalCenter |
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            if (!selected) continue;
            int h = this.Dp(3);
            g.FillRectangle(marker, tab.Left + this.Dp(4), y - h + 1, tab.Width - this.Dp(8), h);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(tab, -2, -2), ink, InterfaceStyle.Canvas);
        }
        base.OnPaint(e);
    }
}

internal sealed class SurfacePanel : Panel
{
    private readonly int radius;

    internal SurfacePanel(Color color, int radius = 8)
    {
        this.radius = radius;
        BackColor = color;
        Margin = Padding.Empty;
        DoubleBuffered = true;
        ResizeRedraw = true;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(InterfaceStyle.Behind(this));
        if (Width < 2 || Height < 2) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = InterfaceStyle.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), this.Dp(radius));
        using var fill = new SolidBrush(BackColor);
        using var border = new Pen(InterfaceStyle.Border);
        g.FillPath(fill, path);
        g.DrawPath(border, path);
    }
}

internal enum CommandStyle { Standard, Accent, Quiet }

internal sealed class CommandButton : Button
{
    internal bool CurrentTab { get; set; }
    internal bool Highlight { get; set; }
    internal Symbol Icon { get; set; }
    internal Color? IconColor { get; set; }
    internal bool HasSymbol => Icon!=Symbol.None || !string.IsNullOrEmpty(glyph);
    internal string? CompactGlyph { get; set; }
    private CommandStyle style;
    internal CommandStyle Style
    {
        get => style;
        set { if (style != value) { style = value; Invalidate(); } }
    }
    private readonly string glyph;
    private bool hovered, pressed;

    internal CommandButton(string text, string glyph = "", CommandStyle style = CommandStyle.Standard)
    {
        this.style = style;
        this.glyph = glyph;
        Text = text;
        Font = InterfaceStyle.Body;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        Margin = Padding.Empty;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.ResizeRedraw, true);
        Size = GetPreferredSize(Size.Empty);
    }

    protected override void OnParentChanged(EventArgs e)
    {
        base.OnParentChanged(e);
        // Layout panels should measure the label at its current DPI, even if a
        // smaller cell clipped the button before the form's first scale pass.
        if (Dock == DockStyle.None && Parent is TableLayoutPanel or FlowLayoutPanel)
        {
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            AutoSize = true;
        }
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        int text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
        return new Size(text + this.Dp((style == CommandStyle.Quiet ? 18 : 28) + (Icon==Symbol.Down ? 14 : HasSymbol ? 24 : 0)), this.Dp(34));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Color bg = InterfaceStyle.Behind(this);
        g.Clear(bg);
        if (Width < 4 || Height < 4) return;
        Color fill = style == CommandStyle.Accent ? InterfaceStyle.Accent : style == CommandStyle.Quiet ? bg : InterfaceStyle.Input;
        Color ink = style == CommandStyle.Accent ? InterfaceStyle.OnAccent : InterfaceStyle.Ink;
        bool primary=style==CommandStyle.Accent && Icon!=Symbol.None;
        if (primary)
        {
            fill=InterfaceStyle.Primary;
            ink=InterfaceStyle.OnPrimary;
        }
        if (CurrentTab || Highlight)
        {
            ink=InterfaceStyle.Blue;
            fill=InterfaceStyle.Blend(InterfaceStyle.Surface,ink,CurrentTab ? .09f : .12f);
            if (SystemInformation.HighContrast) { fill=InterfaceStyle.SelectedRow; ink=InterfaceStyle.SelectedInk; }
        }
        if (!Enabled)
        {
            ink = InterfaceStyle.Disabled;
            fill = style == CommandStyle.Quiet ? bg : InterfaceStyle.Subtle;
        }
        else if ((hovered || pressed) && !SystemInformation.HighContrast)
            fill = style == CommandStyle.Accent
                ? InterfaceStyle.ActiveAccent(fill, ink == Color.Black, pressed)
                : InterfaceStyle.Blend(fill, ink, pressed ? .12f : .06f);

        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = InterfaceStyle.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), this.Dp(6));
        using var brush = new SolidBrush(fill);
        g.FillPath(brush, path);
        if (style != CommandStyle.Quiet || SystemInformation.HighContrast)
        {
            using var pen = new Pen(style == CommandStyle.Accent && Enabled ? fill :
                Highlight && Enabled ? InterfaceStyle.Blend(bg,ink,.5f) : InterfaceStyle.InputBorder);
            g.DrawPath(pen, path);
        }

        var flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        bool compact = CompactGlyph != null && Width < GetPreferredSize(Size.Empty).Width;
        string label = compact ? CompactGlyph! : Text;
        Font font = compact ? this.UiFont(InterfaceStyle.Icons) : Font;
        int text = TextRenderer.MeasureText(label, font, Size.Empty, TextFormatFlags.NoPadding).Width;
        int glyphSpan = HasSymbol ? this.Dp(24) : 0;
        int x = Math.Max(this.Dp(5), (Width - glyphSpan - text) / 2);
        if (Icon!=Symbol.None)
        {
            int size=Math.Min(this.Dp(18),Height-this.Dp(2));
            WorkshopIcons.Draw(g,Icon,new Rectangle(text==0?(Width-size)/2:x,(Height-size)/2,size,size),
                !Enabled || primary || SystemInformation.HighContrast ? ink : IconColor??ink);
        }
        else if (glyph.Length != 0)
            TextRenderer.DrawText(g, glyph, this.UiFont(InterfaceStyle.Icons), new Rectangle(x, 0, this.Dp(18), Height), ink, flags | TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(g, label, font, new Rectangle(x + glyphSpan, 0, Math.Max(0, Width - x - glyphSpan - this.Dp(4)), Height),
            ink, flags | TextFormatFlags.EndEllipsis);
        if (CurrentTab)
        {
            using var marker=new SolidBrush(InterfaceStyle.Blue);
            g.FillRectangle(marker,this.Dp(6),Height-this.Dp(3),Width-this.Dp(12),this.Dp(3));
        }
        if (Focused && ShowFocusCues)
        {
            using var ring = InterfaceStyle.Rounded(new RectangleF(3, 3, Width - 6, Height - 6), this.Dp(2));
            using var pen = new Pen(ink, this.Dp(2));
            g.DrawPath(pen, ring);
        }
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space) { pressed = true; Invalidate(); } }
    protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); pressed = false; Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); pressed = false; Invalidate(); }
}

internal sealed class OptionCheck : CheckBox
{
    private readonly bool toggle;
    private bool hovered;

    internal OptionCheck(string label, bool toggle = false)
    {
        this.toggle = toggle;
        Text = toggle ? "" : label;
        AccessibleName = label;
        Font = InterfaceStyle.Body;
        Margin = Padding.Empty;
        Dock = DockStyle.Fill;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var bg = InterfaceStyle.Behind(this);
        g.Clear(bg);
        var state = g.Save();
        float scale = this.Dp(96) / 96f;
        g.TranslateTransform(toggle ? Math.Max(0, Width - 44 * scale) / 2 : 0, Height / 2f);
        g.ScaleTransform(scale, scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var ink = Enabled ? InterfaceStyle.Ink : InterfaceStyle.Disabled;
        var accent = Enabled ? InterfaceStyle.Accent : InterfaceStyle.Disabled;
        var edge = Checked ? accent : Enabled ? InterfaceStyle.Muted : InterfaceStyle.Disabled;
        var fillColor = Checked ? accent : hovered && Enabled ? InterfaceStyle.Blend(bg, ink, .08f) : InterfaceStyle.Subtle;
        using var fill = new SolidBrush(fillColor);
        using var pen = new Pen(edge, 1.2f);
        if (toggle)
        {
            using var track = InterfaceStyle.Rounded(new RectangleF(2, -9, 39, 18), 9);
            g.FillPath(fill, track); g.DrawPath(pen, track);
            using var thumb = new SolidBrush(Checked ? InterfaceStyle.OnAccent : edge);
            float radius = hovered && Enabled ? 6.5f : 6f;
            g.FillEllipse(thumb, (Checked ? 31.5f : 11.5f) - radius, -radius, radius * 2, radius * 2);
        }
        else
        {
            using var box = InterfaceStyle.Rounded(new RectangleF(1, -9, 18, 18), 3.5f);
            g.FillPath(fill, box); g.DrawPath(pen, box);
            if (Checked)
            {
                using var mark = new Pen(InterfaceStyle.OnAccent, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLines(mark, new[] { new PointF(4.8f, 0), new PointF(8.5f, 3.6f), new PointF(15.4f, -3.8f)});
            }
        }
        g.Restore(state);
        if (!toggle)
            TextRenderer.DrawText(g, Text, Font, new Rectangle(this.Dp(28), 0, Math.Max(1, Width - this.Dp(28)), Height), ink,
                TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -1, -1), ink, bg);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
}

// The inner controls retain the native Windows editor, IME, drop-down and UI Automation roles.
internal sealed class InputField : Panel
{
    private readonly Control input;
    private readonly ComboBox? combo;
    private readonly Panel viewport;
    private readonly string placeholder;
    private readonly Label? displayValue;

    internal InputField(Control input, string name, string placeholder = "")
    {
        this.input = input;
        this.placeholder = placeholder;
        combo = input as ComboBox;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        DoubleBuffered = true;
        ResizeRedraw = true;
        input.AccessibleName = name;
        input.Font = InterfaceStyle.Body;
        input.ForeColor = InterfaceStyle.Ink;
        viewport = new Panel { Margin = Padding.Empty, TabStop = false };
        Controls.Add(viewport);
        viewport.Controls.Add(input);
        if (combo != null)
        {
            combo.FlatStyle = FlatStyle.Flat;
            combo.DrawMode = DrawMode.OwnerDrawFixed;
            combo.DrawItem += DrawItem;
            if (combo.DropDownStyle == ComboBoxStyle.DropDown)
            {
                // Paint the resting value in the field palette. Windows owns the editor whenever it has focus.
                displayValue = new Label { Dock = DockStyle.Fill, Margin = Padding.Empty, UseMnemonic = false,
                    TextAlign = ContentAlignment.MiddleLeft, Font = input.Font,
                    AutoEllipsis = true, AccessibleRole = AccessibleRole.None };
                viewport.Controls.Add(displayValue);
                displayValue.BringToFront();
                displayValue.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left && input.Enabled) input.Focus(); };
                combo.TextChanged += (_, _) => displayValue.Text = combo.Text;
            }
            combo.DropDown += (_, _) => SetColors();
            combo.DropDownClosed += (_, _) => SetColors();
        }
        else if (input is TextBox box) box.BorderStyle = BorderStyle.None;
        input.GotFocus += (_, _) => SetColors();
        input.LostFocus += (_, _) => SetColors();
        input.EnabledChanged += (_, _) => SetColors();
        viewport.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) Open(); };
        SetColors();
    }

    private void SetColors()
    {
        BackColor = viewport.BackColor = input.BackColor = input.Enabled ? InterfaceStyle.Input : InterfaceStyle.Subtle;
        if (displayValue != null)
        {
            displayValue.BackColor = viewport.BackColor;
            displayValue.Text = input.Text;
            displayValue.ForeColor = input.Enabled ? InterfaceStyle.Ink : InterfaceStyle.Disabled;
            displayValue.Visible = !input.Enabled || !input.ContainsFocus && combo?.DroppedDown != true;
        }
        Invalidate(true);
    }

    private void Open()
    {
        if (!input.Enabled) return;
        input.Focus();
        if (combo != null) combo.DroppedDown = !combo.DroppedDown;
    }

    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) Open(); }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (viewport == null) return;
        int h = Math.Min(Math.Max(1, Height - this.Dp(5)), input.Font.Height + this.Dp(4));
        int left = this.Dp(10);
        viewport.SetBounds(left, (Height - h) / 2, Math.Max(1, Width - left - this.Dp(combo == null ? 8 : 30)), h);
        if (combo == null) input.SetBounds(0, (h - input.PreferredSize.Height) / 2, viewport.Width, input.PreferredSize.Height);
        else
        {
            combo.ItemHeight = this.Dp(27);
            // Owner-drawn native combos can be taller than PreferredHeight.
            int arrow = Math.Max(this.Dp(34), SystemInformation.VerticalScrollBarWidth + this.Dp(10));
            combo.SetBounds(-this.Dp(3), (h - combo.Height) / 2, viewport.Width + arrow, combo.Height);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(InterfaceStyle.Behind(this));
        if (Width < 4 || Height < 4) return;
        bool active = input.ContainsFocus || combo?.DroppedDown == true;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = InterfaceStyle.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), this.Dp(4));
        using var fill = new SolidBrush(BackColor);
        using var edge = new Pen(input.Enabled ? InterfaceStyle.InputBorder : InterfaceStyle.Border);
        g.FillPath(fill, shape); g.DrawPath(edge, shape);
        if (active || combo == null && input.Enabled)
        {
            using var bar = new Pen(active ? InterfaceStyle.Accent : InterfaceStyle.Muted, this.Dp(active ? 2 : 1));
            g.DrawLine(bar, this.Dp(3), Height - bar.Width / 2, Width - this.Dp(3), Height - bar.Width / 2);
        }
        if (combo != null)
            TextRenderer.DrawText(g, Glyph.Down, this.UiFont(InterfaceStyle.Icons), new Rectangle(Width - this.Dp(28), 0, this.Dp(24), Height),
                input.Enabled ? InterfaceStyle.Muted : InterfaceStyle.Disabled,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    private void DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (combo == null || e.Bounds.Width <= 0) return;
        bool face = (e.State & DrawItemState.ComboBoxEdit) != 0;
        bool selected = (e.State & DrawItemState.Selected) != 0 && !face;
        var bg = face ? BackColor : selected ? InterfaceStyle.Selection : InterfaceStyle.Surface;
        var fg = selected ? InterfaceStyle.SelectionInk : !combo.Enabled || e.Index < 0 ? InterfaceStyle.Disabled : InterfaceStyle.Ink;
        using var fill = new SolidBrush(bg);
        e.Graphics.FillRectangle(fill, e.Bounds);
        var rect = e.Bounds;
        if (face) rect.Width = Math.Max(1, Math.Min(rect.Width, viewport.Width - combo.Left - rect.X - this.Dp(2)));
        else
        {
            if (selected)
            {
                using var marker = new SolidBrush(fg);
                e.Graphics.FillRectangle(marker, rect.Left + this.Dp(2), rect.Top + this.Dp(4),
                    this.Dp(3), Math.Max(1, rect.Height - this.Dp(8)));
            }
            rect.X += this.Dp(10);
            rect.Width = Math.Max(1, rect.Width - this.Dp(14));
        }
        string value = e.Index < 0 ? placeholder : combo.GetItemText(combo.Items[e.Index]);
        TextRenderer.DrawText(e.Graphics, value, combo.Font, rect, fg, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}
