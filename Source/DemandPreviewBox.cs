using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace KompasDrawingTools;

// Keep native selection, scrolling and word wrap. Reserve the four markup
// characters for the rising stroke so indices still refer to the same text.
internal sealed class DemandPreviewBox : TextBox
{
    private const string PaddingForSign = "\u00a0\u00a0\u00a0\u00a0";
    private readonly List<(int Start, int End)> signs = new List<(int, int)>();

    internal void ShowRequirements(string markedText)
    {
        signs.Clear();
        Text = Regex.Replace(markedText, KompasTextRuns.RoughnessPattern, m =>
        {
            signs.Add((m.Index, m.Index + m.Length));
            return PaddingForSign + m.Groups[1].Value.Replace(' ', '\u00a0');
        });
        Invalidate();
    }

    protected override void WndProc(ref Message m)
    {
        const int WmPaint = 0x000F, WmPrintClient = 0x0318;
        base.WndProc(ref m);
        if (m.Msg != WmPaint && m.Msg != WmPrintClient || signs.Count == 0 || !IsHandleCreated) return;
        using var g = m.Msg == WmPaint ? CreateGraphics() : Graphics.FromHdc(m.WParam);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float h = Font.Height;
        using var pen = new Pen(ForeColor, h / 16f);
        foreach (var (start, end) in signs)
        {
            if (end > TextLength) continue;
            var left = GetPositionFromCharIndex(start);
            var label = GetPositionFromCharIndex(start + PaddingForSign.Length);
            var right = GetPositionFromCharIndex(end);
            if (left.Y + h <= 0 || left.Y >= ClientSize.Height || left.Y != label.Y || label.X <= left.X) continue;
            int last = right.X;
            if (right.Y != label.Y || last <= label.X)
                last = label.X + TextRenderer.MeasureText(g, Text.Substring(start + PaddingForSign.Length,
                    end - start - PaddingForSign.Length), Font, Size.Empty, TextFormatFlags.NoPadding).Width;
            float top = left.Y + h * 0.07f;
            g.DrawLines(pen, new[] {
                new PointF(left.X + 1, left.Y + h * 0.42f),
                new PointF(left.X + (label.X - left.X) * 0.35f, left.Y + h * 0.88f),
                new PointF(label.X, top), new PointF(last, top)
            });
        }
    }
}
