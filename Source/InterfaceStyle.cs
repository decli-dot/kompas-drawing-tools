using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace KompasDrawingTools;

internal static class InterfaceStyle
{
    internal static readonly Color Canvas = Color.FromArgb(244, 247, 252);
    internal static readonly Color Surface = Color.White;
    internal static readonly Color Ink = Color.FromArgb(19, 32, 52);
    internal static readonly Color Muted = Color.FromArgb(73, 93, 120);
    internal static readonly Color Accent = Color.FromArgb(30, 88, 194);
    internal static readonly Color Border = Color.FromArgb(214, 224, 240);
    internal static readonly Color Preview = Color.FromArgb(237, 243, 253);

    internal static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        float d = radius * 2;
        path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal sealed class DrawingCard : TableLayoutPanel
{
    internal DrawingCard()
    {
        BackColor = InterfaceStyle.Surface;
        DoubleBuffered = true;
        ResizeRedraw = true;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? InterfaceStyle.Canvas);
        if (Width < 25 || Height < 25)
            return;

        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = InterfaceStyle.RoundedRectangle(new RectangleF(.5f, .5f, Width - 1, Height - 1), 12);
        using var fill = new SolidBrush(InterfaceStyle.Surface);
        using var border = new Pen(InterfaceStyle.Border);
        e.Graphics.FillPath(fill, shape);
        e.Graphics.DrawPath(border, shape);
    }
}

internal sealed class DrawingButton : Button
{
    private readonly bool primary;
    private bool hovered;
    private bool pressed;

    internal DrawingButton(string label, bool primary, int width)
    {
        this.primary = primary;
        Text = label;
        Size = new Size(width, 34);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        Cursor = Cursors.Hand;
        Margin = new Padding(0, 0, 8, 0);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width < 15 || Height < 15)
            return;
        e.Graphics.Clear(Parent?.BackColor ?? InterfaceStyle.Surface);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Color fill = !Enabled ? InterfaceStyle.Canvas :
            primary ? pressed ? Color.FromArgb(22, 60, 135) : hovered ? Color.FromArgb(34, 101, 218) : InterfaceStyle.Accent :
            hovered ? InterfaceStyle.Preview : InterfaceStyle.Surface;
        Color ink = !Enabled ? InterfaceStyle.Muted : primary ? Color.White : InterfaceStyle.Ink;
        using var shape = InterfaceStyle.RoundedRectangle(new RectangleF(.5f, .5f, Width - 1, Height - 1), 8);
        using var brush = new SolidBrush(fill);
        using var pen = new Pen(primary && Enabled ? fill : InterfaceStyle.Border);
        e.Graphics.FillPath(brush, shape);
        e.Graphics.DrawPath(pen, shape);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ink,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        if (Focused && ShowFocusCues)
        {
            var focus = Rectangle.Inflate(ClientRectangle, -4, -4);
            ControlPaint.DrawFocusRectangle(e.Graphics, focus, ink, fill);
        }
    }

    protected override void OnMouseEnter(System.EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(System.EventArgs e) { base.OnMouseLeave(e); hovered = false; pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = true; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
}
