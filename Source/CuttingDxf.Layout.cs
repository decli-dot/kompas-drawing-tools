using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasDrawingTools;

// Auxiliary geometry only. The DXF and FRW keep the original analytic curves.
internal sealed class SheetLayout
{
    private const double Clearance = 1.5;
    private readonly List<(double X, double Y, double U, double V, bool Cut)> edges = new();
    private double left = double.MaxValue, bottom = double.MaxValue, right = double.MinValue, top = double.MinValue;
    internal double Width => right - left;
    internal double Height => top - bottom;
    internal string Dimensions => ProductMaterial.Dimension(Width) + " × " + ProductMaterial.Dimension(Height);

    internal SheetLayout(CuttingDxf flat) : this(flat, 0) { }

    private SheetLayout(CuttingDxf flat, double rotation)
    {
        if (!flat.Closed) throw new UserInputException("Контур развёртки не замкнут.");
        foreach (var source in flat.Geometry)
        {
            if (source.Marking) continue;
            var curve = rotation == 0 ? source : source.Transform(rotation);
            bool cut = curve.Style == CuttingDxf.Cut;
            (double X, double Y)? previous = null;
            foreach (var p in Sample(curve))
            {
                if (cut)
                {
                    left = Math.Min(left, p.X);
                    right = Math.Max(right, p.X);
                    bottom = Math.Min(bottom, p.Y);
                    top = Math.Max(top, p.Y);
                }
                if (previous is { } a) edges.Add((a.X, a.Y, p.X, p.Y, cut));
                previous = p;
            }
        }
        if (!(right > left && top > bottom)) throw new UserInputException("Нет контура развёртки.");
    }

    internal static IEnumerable<(double X, double Y)> Sample(CuttingDxf.Curve curve)
    {
        var p = curve.Points;
        if (curve.Kind == "LINE")
        {
            yield return (p[0], p[1]);
            yield return (p[2], p[3]);
        }
        else if (curve.Kind == "ARC" || curve.Kind == "CIRCLE")
        {
            double start = curve.Kind == "ARC" ? (p[3] % 360 + 360) % 360 : 0;
            double end = curve.Kind == "ARC" ? (p[4] % 360 + 360) % 360 : 360;
            if (end <= start) end += 360;
            double step = Math.Max(.01, Math.Min(15, 2 * Math.Acos(Math.Max(0, 1 - .003 / p[2])) * 180 / Math.PI));
            // Include true quadrant extrema, even for arcs crossing zero.
            for (double a = start; a < end;)
            {
                double b = Math.Min(end, 90 * (Math.Floor(a / 90) + 1));
                if (b <= a) b = end;
                int steps = Math.Max(1, (int)Math.Ceiling((b - a) / step));
                for (int i = a == start ? 0 : 1; i <= steps; i++)
                {
                    double radians = (a + (b - a) * i / steps) * Math.PI / 180;
                    yield return (p[0] + p[2] * Math.Cos(radians), p[1] + p[2] * Math.Sin(radians));
                }
                a = b;
            }
        }
        else
        {
            // Evaluate the rational B-spline per nonempty knot span (de Boor).
            var w = curve.Weights;
            var u = curve.Knots;
            int degree = u.Length - w.Length - 1;
            var q = new (double X, double Y, double W)[degree + 1];
            for (int span = degree; span < w.Length; span++)
            {
                if (u[span] == u[span + 1]) continue;
                int steps = curve.Style == CuttingDxf.Cut ? 256 : 12;
                for (int j = 0; j <= steps; j++)
                {
                    double t = u[span] + (u[span + 1] - u[span]) * j / steps;
                    for (int k = 0; k <= degree; k++)
                    {
                        int i = span - degree + k;
                        q[k] = (p[2 * i] * w[i], p[2 * i + 1] * w[i], w[i]);
                    }
                    for (int r = 1; r <= degree; r++)
                    for (int k = degree; k >= r; k--)
                    {
                        int i = span - degree + k;
                        double f = (t - u[i]) / (u[i + degree + 1 - r] - u[i]);
                        var a = q[k - 1];
                        var b = q[k];
                        q[k] = (a.X + f * (b.X - a.X), a.Y + f * (b.Y - a.Y), a.W + f * (b.W - a.W));
                    }
                    var v = q[degree];
                    yield return (v.X / v.W, v.Y / v.W);
                }
            }
        }
    }

    // Scan horizontal strips from the bottom. Even/odd intersections with
    // cutting edges delimit actual metal. Block the full height of the text
    // for holes, reliefs, bends and their angle symbols, including islands.
    private (double X, double Y)? Find(double width, double height, bool avoidBends)
    {
        var crossings = new List<double>();
        var blocks = new List<(double A, double B)>();
        double best = double.MaxValue;
        (double, double)? point = null;
        if (right - left < width + 2 * Clearance) return null;
        double limit = top - height - Clearance;
        double step = Math.Max(.5, (top - bottom) / 6000);
        for (double y = bottom + Clearance; y <= limit + 1e-8 && y - bottom < best; y += step)
        {
            crossings.Clear();
            blocks.Clear();
            double mid = y + height / 2;
            foreach (var (x1, y1, x2, y2, cut) in edges)
            {
                if (!cut && !avoidBends) continue;
                double low = Math.Max(y - Clearance, Math.Min(y1, y2));
                double high = Math.Min(y + height + Clearance, Math.Max(y1, y2));
                if (high < low) continue;
                double At(double v) => x1 + (v - y1) / (y2 - y1) * (x2 - x1);
                if (cut && (y1 > mid) != (y2 > mid)) crossings.Add(At(mid));
                double a = y1 == y2 ? x1 : At(low);
                double b = y1 == y2 ? x2 : At(high);
                if (cut && y1 == y2 && (y1 <= y - Clearance || y1 >= y + height + Clearance)) continue;
                blocks.Add((Math.Min(a, b) - Clearance, Math.Max(a, b) + Clearance));
            }
            if (crossings.Count % 2 != 0) continue;
            crossings.Sort();
            blocks.Sort((a, b) => b.B.CompareTo(a.B));
            for (int i = crossings.Count - 1; i > 0; i -= 2)
            {
                double x = crossings[i] - Clearance - width;
                foreach (var block in blocks)
                {
                    if (block.B <= x) break;
                    if (block.A < x + width) x = block.A - width;
                }
                if (x < crossings[i - 1] + Clearance - 1e-8) continue;
                double cost = right - x - width + y - bottom;
                if (cost < best) { best = cost; point = (x, y); }
                break;
            }
        }
        return point;
    }

    internal string? Place(CuttingDxf flat, IReadOnlyList<CuttingDxf.Curve> letters)
    {
        string? regular = TryPlace(flat, letters, false);
        if (regular != null || !flat.Geometry.Any(c => c.Kind == "CIRCLE")) return regular;
        // A ring with four axial holes can have room only between holes.
        // Rotate the search frame, never the cut geometry or the bend lines.
        return new SheetLayout(flat, -45).TryPlace(flat, letters, true);
    }

    private string? TryPlace(CuttingDxf flat, IReadOnlyList<CuttingDxf.Curve> letters, bool diagonal)
    {
        var coords = letters.SelectMany(c => c.Points).ToArray();
        var xs = coords.Where((_, i) => i % 2 == 0).ToArray();
        var ys = coords.Where((_, i) => i % 2 == 1).ToArray();
        double x0 = xs.Min(), y0 = ys.Min(), x1 = xs.Max(), y1 = ys.Max();
        foreach (double height in new[] { 3.5, 3, 2.5 })
        {
            double scale = height / 3.5;
            double w = (x1 - x0) * scale, h = (y1 - y0) * scale;
            var horizontal = Find(w, h, true);
            bool turn = horizontal == null || horizontal != Find(w, h, false);
            var location = turn ? Find(h, w, true) : horizontal;
            if (location == null) { turn = false; location = horizontal; }
            if (location == null) continue;
            var (x, y) = location.Value;
            (double X, double Y) ToPart(double u, double v) => diagonal
                ? ((u - v) / Math.Sqrt(2), (u + v) / Math.Sqrt(2)) : (u, v);
            foreach (var curve in letters)
            {
                var xy = new double[curve.Points.Length];
                for (int i = 0; i < xy.Length; i += 2)
                {
                    double a = curve.Points[i], b = curve.Points[i + 1];
                    (xy[i], xy[i + 1]) = ToPart(x + scale * (turn ? y1 - b : a - x0),
                        y + scale * (turn ? a - x0 : b - y0));
                }
                flat.Spline(xy, curve.Weights, curve.Knots, marking: true);
            }
            flat.DiagonalMark = diagonal;
            (x, y) = ToPart(x, y);
            return $"Маркировка · {ProductMaterial.Mm(height)} мм · {(turn ? 90 : 0) + (diagonal ? 45 : 0)}° · X {x:0.##} · Y {y:0.##} мм";
        }
        return null;
    }
}
