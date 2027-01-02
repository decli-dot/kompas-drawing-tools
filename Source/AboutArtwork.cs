using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal static class AboutArtwork
{
    internal static Control Header()
    {
        var header = Grid(2, 1);
        header.BackColor = SystemInformation.HighContrast ? Surface : Blend(Surface, Blue, .045f);
        header.Padding = new Padding(24, 0, 0, 0);
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var logo = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        logo.Paint += (_, e) =>
        {
            int size = logo.Dp(56);
            using var icon = new Icon(AppIcon, size, size);
            e.Graphics.DrawIcon(icon, new Rectangle(0, (logo.Height - size) / 2, size, size));
        };
        header.Controls.Add(logo, 0, 0);

        var title = Grid(1, 2);
        Rows(title, 53, 0);
        var name = Caption(Program.ProductName, Section);
        name.TextAlign = ContentAlignment.BottomLeft;
        title.Controls.Add(name, 0, 0);
        var meta = Grid(4, 1);
        meta.Margin = new Padding(0, 4, 0, 16);
        meta.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        meta.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48));
        meta.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        meta.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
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
        var components = new CommandButton("Компоненты…", style: CommandStyle.Quiet)
        {
            Name = "components", AccessibleName = "Проверить компоненты", Icon = Symbol.Layers,
            IconColor = Blue, Anchor = AnchorStyles.Right, Margin = new Padding(0, 0, 20, 0)
        };
        components.Click += (_, _) => PrerequisiteDialog.ShowReport(components);
        meta.Controls.Add(components, 3, 0);
        title.Controls.Add(meta, 0, 1);
        header.Controls.Add(title, 1, 0);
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
}
