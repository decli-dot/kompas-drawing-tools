using System;
using System.Drawing;
using System.Drawing.Text;
using System.Linq;
using System.Numerics;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPreview
{
    internal sealed partial class SheetPicture
    {
        // Leave room in screen pixels. Zoom changes the geometry and the
        // witness-line positions, never the font size or the measured values.
        private static (float First, float Step, float Offset, float Pad, Font Size, Font Bend) Metrics(Rectangle area, float dpi)
        {
            if (Math.Min(area.Width, area.Height) < 220 * dpi)
                return (9 * dpi, 24 * dpi, 11 * dpi, 29 * dpi, Small, Small);
            return (15 * dpi, 33 * dpi, 16 * dpi, 44 * dpi, Strong, Body);
        }

        internal float Scale(Rectangle area, float dpi, bool showDimensions)
        {
            float fit = .95f * Math.Min(area.Width / bounds.Width, area.Height / bounds.Height);
            if (!showDimensions) return fit;
            var center = Center(bounds);
            var style = Metrics(area, dpi);
            foreach (var t in dimensions.Tracks)
            {
                if (!(t.Overall ? Overall : Bends)) continue;
                double pad = style.Pad + style.Step * (Math.Abs(t.Level) - 1);
                void FitPoint(double u)
                {
                    double x = Math.Abs(u * t.Cos + t.Edge * t.Sin - center.X);
                    double y = Math.Abs(t.Edge * t.Cos - u * t.Sin - center.Y);
                    if (x > 0) fit = Math.Min(fit, (float)((area.Width / 2d - pad * Math.Abs(t.Sin)) / x));
                    if (y > 0) fit = Math.Min(fit, (float)((area.Height / 2d - pad * t.Cos) / y));
                }
                FitPoint(t.Spans[0].A.U);
                FitPoint(t.Spans[t.Spans.Length - 1].B.U);
            }
            return Math.Max(fit, .18f * Math.Min(area.Width / bounds.Width, area.Height / bounds.Height));
        }

        private void DrawDimensions(Graphics g, Rectangle area, float scale, Vector2 pan, float dpi, bool printing)
        {
            var center = Center(bounds);
            var offset = Center(area) + pan;
            var style = Metrics(area, dpi);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var witness = new Pen(printing ? Color.FromArgb(139,158,171) : Blend(Muted, Subtle, .42f), dpi);
            using var background = new SolidBrush(printing ? Color.White : Subtle);
            using var format = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center
            };
            // Draw the longest extensions first, behind the inner labels.
            foreach (var t in dimensions.Tracks.OrderByDescending(t => Math.Abs(t.Level)))
            {
                if (!(t.Overall ? Overall : Bends)) continue;
                var ink = printing ? t.Overall ? Color.Black : Color.FromArgb(0, 84, 134) :
                    t.Overall ? Ink : Blend(Accent, Ink, .38f);
                using var pen = new Pen(ink, dpi);
                using var brush = new SolidBrush(ink);
                var font = t.Overall ? style.Size : style.Bend;
                var state = g.Save();
                g.TranslateTransform(offset.X, offset.Y);
                g.RotateTransform((float)(-Math.Atan2(t.Sin, t.Cos) * 180 / Math.PI));
                int side = Math.Sign(t.Level);
                double u0 = center.X * t.Cos - center.Y * t.Sin;
                double v0 = center.X * t.Sin + center.Y * t.Cos;
                float U(double u) => (float)((u - u0) * scale);
                float V(double v) => (float)((v - v0) * scale);
                float line = V(t.Edge) + side * (style.First + (Math.Abs(t.Level) - 1) * style.Step);
                float label = line + side * style.Offset;
                void Extension(SheetDimensions.Datum d)
                {
                    float x = U(d.U), y = V(side < 0 ? d.Low : d.High);
                    g.DrawLine(witness, x, y + side * 3 * dpi, x, line + side * 4 * dpi);
                }
                void End(float x, float direction, float length)
                {
                    if (length < 17 * dpi)
                    {
                        g.DrawLine(pen, x - 2 * dpi, line + 3 * dpi, x + 2 * dpi, line - 3 * dpi);
                        return;
                    }
                    float back = x + direction * 7 * dpi;
                    g.FillPolygon(brush, new[] { new PointF(x, line), new PointF(back, line - 2 * dpi),
                        new PointF(back, line + 2 * dpi) });
                }
                var labels = t.Spans.Select(d => U((d.A.U + d.B.U) / 2)).ToArray();
                var widths = t.Spans.Select(d => g.MeasureString(d.Text, font, PointF.Empty, format).Width).ToArray();
                float half = (float)((area.Width * t.Cos + area.Height * Math.Abs(t.Sin)) / 2) - 3 * dpi;
                float gap = Math.Max(2 * dpi, Math.Min(8 * dpi, (2 * half - widths.Sum()) / widths.Length));
                for (int i = 0; i < widths.Length; i++) widths[i] += gap;
                // At high zoom let distant labels move off screen with their
                // datums instead of pulling them back over the visible ones.
                half = Math.Max(half, Math.Max(Math.Abs(U(t.Spans[0].A.U)), Math.Abs(U(t.Spans[t.Spans.Length - 1].B.U))));
                Spread(labels, widths, half);
                for (int i = 0; i < t.Spans.Length; i++)
                {
                    var d = t.Spans[i];
                    float x1 = U(d.A.U), x2 = U(d.B.U), mid = (x1 + x2) / 2;
                    if (i == 0 || Math.Abs(t.Spans[i - 1].B.U - d.A.U) > 1e-6) Extension(d.A);
                    Extension(d.B);
                    g.DrawLine(pen, x1, line, x2, line);
                    End(x1, 1, x2 - x1);
                    End(x2, -1, x2 - x1);
                    if (Math.Abs(labels[i] - mid) > 3 * dpi)
                        g.DrawLine(pen, mid, line, labels[i], label - side * 7 * dpi);
                    float h = font.GetHeight(g);
                    g.FillRectangle(background, labels[i] - widths[i] / 2, label - h / 2, widths[i], h);
                    g.DrawString(d.Text, font, brush, new PointF(labels[i], label), format);
                }
                g.Restore(state);
            }
        }

        // Centre a crowded cluster on its true midpoints, then keep the end
        // labels inside the pane. The leader points to the unshifted interval.
        private static void Spread(float[] positions, float[] widths, float half)
        {
            // Pack consecutive overlapping labels as one centred block. Clamp
            // each block to the viewport before testing its left neighbour.
            for (int first = 0; first < positions.Length;)
            {
                float available = first == 0 ? -half : positions[first - 1] + widths[first - 1] / 2;
                float left = positions[first] - widths[first] / 2;
                float length = widths[first];
                int end = first + 1;
                while (end < positions.Length && left + length > positions[end] - widths[end] / 2)
                {
                    left += (positions[end] - widths[end] / 2 - length - left) / (end - first + 1);
                    length += widths[end++];
                }
                left = Math.Max(available, left);
                for (; first < end; first++)
                {
                    positions[first] = left + widths[first] / 2;
                    left += widths[first];
                }
            }
            for (int i = positions.Length - 1; i >= 0; i--)
            {
                positions[i] = Math.Min(half - widths[i] / 2, positions[i]);
                half = positions[i] - widths[i] / 2;
            }
        }
    }
}
