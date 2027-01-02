using System;
using System.Drawing;
using System.Windows.Forms;

namespace KompasDrawingTools;

// A multi-line command keeps the normal keyboard, focus and accessibility behaviour.
// Its parent can measure the actual width before distributing choices across columns.
internal sealed partial class CommandButton
{
    internal string? Detail { get; set; }
    internal bool IconAbove { get; set; }
    internal bool PropertyRow { get; set; }

    private const TextFormatFlags Paragraph = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding |
        TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

    private int PropertyHeight(int width, Graphics? graphics = null, Color ink = default)
    {
        int pad = this.Dp(11), space = this.Dp(12);
        int label = Math.Max(1, Math.Min(this.Dp(188), width * 30 / 100));
        int value = Math.Max(1, width - label - 2 * pad - 2 * space - this.Dp(18));
        var small = this.UiFont(InterfaceStyle.Body);
        int labelHeight = TextRenderer.MeasureText(Text, small, new Size(label, int.MaxValue), Paragraph).Height;
        int valueHeight = TextRenderer.MeasureText(Detail, Font, new Size(value, int.MaxValue), Paragraph).Height;
        if (graphics != null)
        {
            Color soft = SystemInformation.HighContrast ? ink : InterfaceStyle.Muted;
            TextRenderer.DrawText(graphics, Text, small, new Rectangle(pad, (Height - labelHeight) / 2,
                label, labelHeight), soft, Paragraph);
            TextRenderer.DrawText(graphics, Detail, Font, new Rectangle(pad + label + space,
                (Height - valueHeight) / 2, value, valueHeight), ink, Paragraph);
            int size = this.Dp(17);
            WorkshopIcons.Draw(graphics, Icon, new Rectangle(Width - pad - size,
                (Height - size) / 2, size, size), soft);
        }
        return Math.Max(this.Dp(40), Math.Max(labelHeight, valueHeight) + this.Dp(14));
    }

    internal int WrappedHeight(int width)
    {
        if (Detail == null) return this.Dp(34);
        if (PropertyRow) return PropertyHeight(width);
        int usable = Math.Max(1, width - this.Dp(22 + (Icon != Symbol.None && !IconAbove ? 28 : 0)));
        var limit = new Size(usable, int.MaxValue);
        var noteFont = this.UiFont(InterfaceStyle.Small);
        int h = TextRenderer.MeasureText(Text, Font, limit, Paragraph).Height;
        if (Detail.Length > 0) h += this.Dp(3) + TextRenderer.MeasureText(Detail, noteFont, limit, Paragraph).Height;
        if (IconAbove && Icon != Symbol.None) h += this.Dp(46);
        return Math.Max(this.Dp(IconAbove ? 108 : 36), h + this.Dp(IconAbove ? 32 : Detail.Length > 0 ? 20 : 14));
    }

    private void DrawWrapped(Graphics g, Color ink)
    {
        if (PropertyRow) { PropertyHeight(Width, g, ink); return; }
        int x = this.Dp(11);
        int y = Math.Max(this.Dp(4), (Height - WrappedHeight(Width)) / 2 +
            this.Dp(IconAbove ? Detail!.Length == 0 ? 21 : 16 : Detail!.Length > 0 ? 10 : 7));
        if (Icon != Symbol.None)
        {
            int size = this.Dp(IconAbove ? 34 : 19);
            var box = new Rectangle(IconAbove ? (Width - size) / 2 : x, IconAbove ? y : (Height - size) / 2, size, size);
            WorkshopIcons.Draw(g, Icon, box, Enabled && !SystemInformation.HighContrast ? IconColor ?? ink : ink);
            if (IconAbove) y += this.Dp(46);
            else x += this.Dp(28);
        }
        var flags = Paragraph | (TextAlign == ContentAlignment.MiddleLeft ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter);
        int width = Math.Max(1, Width - x - this.Dp(11));
        int titleHeight = TextRenderer.MeasureText(Text, Font, new Size(width, int.MaxValue), Paragraph).Height;
        TextRenderer.DrawText(g, Text, Font, new Rectangle(x, y, width, titleHeight), ink, flags);
        if (Detail.Length == 0) return;
        y += titleHeight + this.Dp(3);
        var note = Enabled && !SystemInformation.HighContrast ? InterfaceStyle.Muted : ink;
        TextRenderer.DrawText(g, Detail, this.UiFont(InterfaceStyle.Small),
            new Rectangle(x, y, width, Math.Max(1, Height - y)), note, flags);
    }
}
