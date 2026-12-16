using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

// Draw the drafting symbols in logical units so the same artwork stays crisp
// on both the laptop display and an external monitor.
internal static class AboutArtwork
{
    internal static Control Header()
    {
        var header = Grid(3, 1);
        header.BackColor = SystemInformation.HighContrast ? Surface : Blend(Surface, Blue, .045f);
        header.Padding = new Padding(24, 0, 0, 0);
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 316));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var logo = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        logo.Paint += (_, e) => DrawLogo(e.Graphics, logo);
        header.Controls.Add(logo, 0, 0);

        var title = Grid(1, 2);
        Rows(title, 58, 0);
        var name = Caption("Инструменты для КОМПАС-3D v23", Section);
        name.TextAlign = ContentAlignment.BottomLeft;
        title.Controls.Add(name, 0, 0);
        var meta = Grid(3, 1);
        meta.Margin = new Padding(0, 4, 0, 24);
        meta.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        meta.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48));
        meta.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var version = Caption("Версия " + SupportMail.Version, Strong, Blue);
        version.AutoSize = true;
        meta.Controls.Add(version, 0, 0);
        var platform = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        platform.Paint += (_, e) =>
        {
            int size = platform.Dp(16), x = platform.Dp(13), y = (platform.Height - size) / 2;
            using var line = new Pen(InputBorder, platform.Dp(1));
            e.Graphics.DrawLine(line, x, y, x, y + size);
            WorkshopIcons.Draw(e.Graphics, Symbol.Windows, new Rectangle(platform.Width - size - platform.Dp(3), y, size, size), Muted);
        };
        meta.Controls.Add(platform, 1, 0);
        meta.Controls.Add(Caption("Windows x64", Body, Muted), 2, 0);
        title.Controls.Add(meta, 0, 1);
        header.Controls.Add(title, 1, 0);

        var drawing = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        drawing.Paint += (_, e) => DrawFlange(e.Graphics, drawing);
        header.Controls.Add(drawing, 2, 0);
        return header;
    }

    internal static void Badge(Graphics g, Control host, Symbol symbol)
    {
        int size = Math.Min(host.Width, host.Height), icon = host.Dp(23);
        if (size < 4) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (!SystemInformation.HighContrast)
        {
            using var brush = new SolidBrush(Blend(Surface, host.ForeColor, .11f));
            g.FillEllipse(brush, (host.Width - size) / 2, (host.Height - size) / 2, size - 1, size - 1);
        }
        WorkshopIcons.Draw(g, symbol, new Rectangle((host.Width - icon) / 2, (host.Height - icon) / 2, icon, icon), host.ForeColor);
    }

    private static void DrawLogo(Graphics g, Control host)
    {
        int size = host.Dp(56);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(0, (host.Height - size) / 2f);
        g.ScaleTransform(size / 56f, size / 56f);
        var box = new RectangleF(.5f, .5f, 55, 55);
        using var tile = Rounded(box, 12);
        using var fill = new LinearGradientBrush(box, Color.FromArgb(34, 155, 235), Color.FromArgb(4, 84, 178), 65);
        g.FillPath(fill, tile);
        using var marks = new Pen(Color.FromArgb(135, Color.White), 1);
        g.DrawLine(marks, 11, 12, 25, 12);
        g.DrawLine(marks, 11, 16, 20, 16);
        using var ruler = new GraphicsPath(FillMode.Alternate);
        ruler.AddPolygon(new Point[] { new(9,43), new(43,9), new(43,43) });
        ruler.AddPolygon(new Point[] { new(24,37), new(37,24), new(37,37) });
        g.FillPath(Brushes.White, ruler);
        using var ticks = new Pen(Color.FromArgb(32, 122, 202), 1.2f);
        for (int x = 18; x <= 38; x += 4) g.DrawLine(ticks, x, 43, x, x % 8 == 2 ? 39 : 40.5f);
    }

    private static void DrawFlange(Graphics g, Control host)
    {
        if (SystemInformation.HighContrast || host.Width < host.Dp(130)) return;
        float scale = Math.Min(host.Width / 180f, host.Height / 112f);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(host.Width / 2f, host.Height / 2f);
        g.ScaleTransform(scale, scale);
        Color Tint(float amount) => Blend(host.BackColor, Blue, amount);
        using var fade = new LinearGradientBrush(new Point(-101, 0), new Point(101, 0), host.BackColor, Tint(.1f));
        fade.Blend = new Blend { Positions = new[] { 0f, .32f, 1f }, Factors = new[] { 0f, .8f, 1f } };
        using var grid = new Pen(fade, .65f);
        for (int i = -96; i <= 96; i += 12)
        {
            g.DrawLine(grid, i, -56, i, 56);
            g.DrawLine(grid, -100, i, 100, i);
        }

        using var outline = new Pen(Tint(.74f), 1.15f) { LineJoin = LineJoin.Round };
        using var thin = new Pen(Tint(.44f), .8f);
        using var face = new SolidBrush(Tint(.065f));
        using var edge = new SolidBrush(Tint(.18f));
        using var bore = new SolidBrush(Tint(.28f));
        void Cylinder(float radius, float y, float height)
        {
            using var rim = new GraphicsPath();
            rim.AddArc(-radius, y - radius / 2, 2 * radius, radius, 180, -180);
            rim.AddArc(-radius, y + height - radius / 2, 2 * radius, radius, 0, 180);
            rim.CloseFigure();
            g.FillPath(edge, rim);
            g.DrawPath(outline, rim);
            g.FillEllipse(face, -radius, y - radius / 2, 2 * radius, radius);
            g.DrawEllipse(outline, -radius, y - radius / 2, 2 * radius, radius);
        }
        Cylinder(60, 1, 12);
        for (int i = 0; i < 8; i++)
        {
            double angle = (i + .5) * Math.PI / 4;
            float x = 46 * (float)Math.Cos(angle), y = 1 + 23 * (float)Math.Sin(angle);
            g.FillEllipse(bore, x - 5.5f, y - 2.75f, 11, 5.5f);
            g.DrawEllipse(outline, x - 5.5f, y - 2.75f, 11, 5.5f);
        }
        Cylinder(29, -12, 13);
        g.FillEllipse(bore, -17, -20.5f, 34, 17);
        g.DrawEllipse(outline, -17, -20.5f, 34, 17);
        thin.DashStyle = DashStyle.DashDot;
        g.DrawLine(thin, 0, -47, 0, 51);
        g.DrawLine(thin, -80, 1, 80, 1);
        thin.DashStyle = DashStyle.Solid;
        g.DrawLines(thin, new Point[] { new(21,-22), new(43,-41), new(75,-41) });
        g.DrawLines(thin, new Point[] { new(-42,10), new(-71,36), new(-91,36) });
        using var dot = new SolidBrush(Tint(.82f));
        g.FillEllipse(dot, 19, -24, 4, 4);
        g.FillEllipse(dot, -44, 8, 4, 4);
    }
}
