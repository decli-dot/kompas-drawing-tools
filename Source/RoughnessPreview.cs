using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace KompasDrawingTools;

internal sealed class RoughnessPreview : Control
{
    private const string MissingValue = "Для этого типа изделия автоматическое Ra не задано.";
    private string value = "";
    private RoughnessSign sign;
    private bool brackets;

    internal RoughnessPreview()
    {
        BackColor = InterfaceStyle.Preview;
        AccessibleName = "Предпросмотр обозначения шероховатости";
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
    }

    internal void SetSymbol(string value, RoughnessSign sign, bool brackets)
    {
        bool changed = this.value != value || this.sign != sign || this.brackets != brackets;
        this.value = value;
        this.sign = sign;
        this.brackets = brackets;
        string method = sign == RoughnessSign.WithRemoval ? "со снятием материала" :
            sign == RoughnessSign.WithoutRemoval ? "без снятия материала" : "способ обработки не задан";
        AccessibleDescription = value.Length == 0 ? MissingValue :
            value + " мкм, " + method + (brackets ? ", знак в скобках" : "");
        if (changed && IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.DescriptionChange, -1);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (ClientSize.Height < 26 || ClientSize.Width < 40)
            return;

        if (value.Length == 0)
        {
            TextRenderer.DrawText(e.Graphics, MissingValue, InterfaceStyle.Small,
                ClientRectangle, InterfaceStyle.Muted, TextFormatFlags.WordBreak | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var gost = new Font("GOST type A", 23, FontStyle.Italic, GraphicsUnit.Pixel);
        using var fallback = new Font("Segoe UI", 21, FontStyle.Italic, GraphicsUnit.Pixel);
        Font lettering = gost.Name.Equals("GOST type A", System.StringComparison.OrdinalIgnoreCase) ? gost : fallback;
        using var bracketFont = new Font(lettering.FontFamily, 26, FontStyle.Italic, GraphicsUnit.Pixel);
        using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
        using var pen = new Pen(InterfaceStyle.Ink, 1.4f);
        using var brush = new SolidBrush(InterfaceStyle.Ink);
        float labelWidth = g.MeasureString(value, lettering, PointF.Empty, format).Width;
        const float labelStart = 30;
        float markStart = labelStart + labelWidth + 8;
        float symbolWidth = markStart + (brackets ? 43 : 0);
        float scale = System.Math.Min(1.55f * this.Dp(96) / 96,
            System.Math.Min((Width - this.Dp(28)) / symbolWidth, (Height - this.Dp(14)) / 38f));
        if (scale <= 0) return;
        g.TranslateTransform((Width - symbolWidth * scale) / 2f, (Height - 32 * scale) / 2f);
        g.ScaleTransform(scale, scale);

        DrawSign(g, pen, new PointF(0, 0), 1f, sign);
        g.DrawString(value, lettering, brush, new PointF(labelStart, 4), format);
        g.DrawLine(pen, 28, 0, symbolWidth, 0);
        if (brackets)
        {
            g.DrawString("(", bracketFont, brush, new PointF(markStart - 2, 2), format);
            DrawSign(g, pen, new PointF(markStart + 9, 7), .72f, RoughnessSign.AnyMethod);
            g.DrawString(")", bracketFont, brush, new PointF(markStart + 30, 2), format);
        }
    }

    private static void DrawSign(Graphics g, Pen pen, PointF location, float scale, RoughnessSign form)
    {
        PointF At(float x, float y) => new PointF(location.X + scale * x, location.Y + scale * y);
        PointF shortArm = At(0, 11);
        PointF tip = At(11, 30);
        PointF longArm = At(28, 0);
        g.DrawLines(pen, new[] { shortArm, tip, longArm });
        if (form == RoughnessSign.WithRemoval)
            g.DrawLine(pen, shortArm, At(21.8f, 11));
        if (form == RoughnessSign.WithoutRemoval)
        {
            PointF circle = At(5f, 12f);
            g.DrawEllipse(pen, circle.X, circle.Y, 12 * scale, 12 * scale);
        }
    }
}
