using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasDrawingTools;

// Measurements and preview annotations. Work in double precision in a local frame for each
// family of parallel bends. U is perpendicular to the bend, V runs along it.
internal sealed class SheetDimensions
{
    private const double Epsilon = 1e-6;
    internal readonly struct Datum
    {
        internal readonly double U, Low, High;
        internal Datum(double u, double low, double high) => (U, Low, High) = (u, low, high);
    }

    internal sealed class Span
    {
        internal readonly Datum A, B;
        internal readonly string Text;
        internal Span(Datum a, Datum b)
        {
            A = a;
            B = b;
            Text = ProductMaterial.Dimension(b.U - a.U);
        }
    }

    internal sealed class Track
    {
        internal readonly double Cos, Sin, Edge;
        internal readonly int Level;
        internal readonly bool Overall;
        internal readonly Span[] Spans;
        internal Track(double cos, double sin, double edge, int level, bool overall, Span[] spans) =>
            (Cos, Sin, Edge, Level, Overall, Spans) = (cos, sin, edge, level, overall, spans);
    }

    internal readonly List<Track> Tracks = new();

    internal static (double Cos, double Sin) BendFamily(double[] axis)
    {
        var (c, s) = KompasAssembly.BendBaseline(axis[2] - axis[0], axis[3] - axis[1]);
        return (Math.Round(c, 8), Math.Round(s, 8));
    }

    internal static Datum ProjectBend(double[] p, double c, double s)
    {
        double u = (c * (p[0] + p[2]) + s * (p[1] + p[3])) / 2;
        double a = s * p[0] - c * p[1], b = s * p[2] - c * p[3];
        return new Datum(u, Math.Min(a, b), Math.Max(a, b));
    }

    internal SheetDimensions(CuttingDxf flat) : this(flat.Geometry, null) { }
    internal SheetDimensions(IEnumerable<CuttingDxf.Curve> geometry, double[]? datum)
    {
        var cuts = new List<(double X, double Y)[]>();
        var families = new Dictionary<(double, double), List<double[]>>
        {
            [(1, 0)] = new(), [(0, 1)] = new()
        };
        foreach (var curve in geometry)
        {
            if (curve.Style == CuttingDxf.Cut) cuts.Add(SheetLayout.Sample(curve).ToArray());
            if (curve.Style != CuttingDxf.Fold || curve.Kind != "LINE") continue;
            var p = curve.Points;
            var key = BendFamily(p);
            if (!families.TryGetValue(key, out var family)) families.Add(key, family = new());
            family.Add(p);
        }

        foreach (var family in families)
        {
            var (c, s) = family.Key;
            double length = Math.Sqrt(c * c + s * s);
            c /= length;
            s /= length;
            // Project Y-up model points onto the screen axes before scaling.
            (double U, double V) Project(double x, double y) => (c * x + s * y, s * x - c * y);
            var edges = cuts.Select(points => points.Select(p => Project(p.X, p.Y)).ToArray()).ToArray();
            var outline = edges.SelectMany(e => e).ToArray();
            if (outline.Length == 0) continue;
            double low = outline.Min(p => p.V), high = outline.Max(p => p.V);
            var bends = new List<Datum>();
            foreach (var line in family.Value)
            {
                var d = ProjectBend(line, c, s);
                int index = bends.FindIndex(other => Math.Abs(other.U - d.U) < Epsilon);
                // Holes and relief cuts can split one axis into several segments.
                if (index < 0) bends.Add(d);
                else bends[index] = new Datum(d.U, Math.Min(d.Low, bends[index].Low), Math.Max(d.High, bends[index].High));
            }
            bends.Sort((a, b) => a.U.CompareTo(b.U));
            var spans = new List<Span>();
            var offsets = new List<Span>();
            for (int i = 0; i < bends.Count; i++)
            {
                var axis = bends[i];
                // Only consecutive parallel bends on the same strip share a pitch.
                for (int j = i + 1; j < bends.Count; j++)
                {
                    var next = bends[j];
                    if (Math.Min(axis.High, next.High) <= Math.Max(axis.Low, next.Low) + Epsilon) continue;
                    spans.Add(new Span(axis, next));
                    break;
                }
                var (left, right) = Limits(edges, axis.Low, axis.High);
                if (datum != null)
                {
                    var start = Project(datum[0], datum[1]);
                    var end = Project(datum[2], datum[3]);
                    if (Math.Abs(start.U - end.U) < Epsilon)
                    {
                        var edge = new Datum(start.U, Math.Min(start.V, end.V), Math.Max(start.V, end.V));
                        if (Math.Abs(axis.U - edge.U) > Epsilon)
                            offsets.Add(axis.U < edge.U ? new Span(axis, edge) : new Span(edge, axis));
                        continue;
                    }
                }
                if (axis.U <= left.U + Epsilon || axis.U >= right.U - Epsilon) continue;
                offsets.Add(axis.U - left.U <= right.U - axis.U ?
                    new Span(left, axis) : new Span(axis, right));
            }

            // Chain and end allowances share a row. Longer direct dimensions to
            // the same edge move outwards, so no interval is drawn over another.
            var rows = new List<List<Span>>();
            foreach (var span in spans.Concat(offsets.OrderBy(d => d.B.U - d.A.U)))
            {
                var row = rows.Find(r => r.All(d => d.B.U <= span.A.U + Epsilon || span.B.U <= d.A.U + Epsilon));
                if (row == null) rows.Add(row = new());
                row.Add(span);
            }
            bool overall = c == 0 || s == 0;
            if (overall)
            {
                var (a, b) = Limits(edges, low, high);
                if (b.U > a.U + Epsilon) rows.Add(new List<Span> { new(a, b) });
            }
            for (int i = 0; i < rows.Count; i++)
            {
                bool size = overall && i == rows.Count - 1;
                int level = size ? i / 2 + 1 : i % 2 == 0 ? -1 - i / 2 : (i + 1) / 2;
                Tracks.Add(new Track(c, s, level < 0 ? low : high, level, size,
                    rows[i].OrderBy(d => d.A.U).ToArray()));
            }
        }
    }

    // Use the same outside datums as the preview, before display rounding or a
    // manual change of datum. Each segment has its own strip on a stepped part.
    internal static double? EdgeDistance(double[] axis, (double X, double Y)[][] cuts)
    {
        var (c, s) = KompasAssembly.BendBaseline(axis[2] - axis[0], axis[3] - axis[1]);
        (double U, double V) Project(double x, double y) => (c * x + s * y, s * x - c * y);
        var bend = ProjectBend(axis, c, s);
        var edges = cuts.Select(edge => edge.Select(p => Project(p.X, p.Y)).ToArray()).ToArray();
        var (left, right) = Limits(edges, bend.Low, bend.High);
        double distance = Math.Min(bend.U - left.U, right.U - bend.U);
        return distance >= -Epsilon ? Math.Max(0, distance) : null;
    }

    // Restrict the outer limits to the strip crossed by this bend. A flange
    // elsewhere on a stepped part must not shift the datum. Ignore inner holes.
    private static (Datum Left, Datum Right) Limits((double U, double V)[][] edges, double low, double high)
    {
        Datum left = new(double.PositiveInfinity, 0, 0), right = new(double.NegativeInfinity, 0, 0);
        void Include(double u, double v)
        {
            if (u < left.U - Epsilon) left = new Datum(u, v, v);
            else if (Math.Abs(u - left.U) <= Epsilon)
                left = new Datum(Math.Min(left.U, u), Math.Min(left.Low, v), Math.Max(left.High, v));
            if (u > right.U + Epsilon) right = new Datum(u, v, v);
            else if (Math.Abs(u - right.U) <= Epsilon)
                right = new Datum(Math.Max(right.U, u), Math.Min(right.Low, v), Math.Max(right.High, v));
        }
        foreach (var edge in edges)
        for (int i = 1; i < edge.Length; i++)
        {
            var a = edge[i - 1];
            var b = edge[i];
            if (a.V > b.V) (a, b) = (b, a);
            if (b.V <= low || a.V >= high) continue;
            double At(double v) => a.U + (b.U - a.U) * (v - a.V) / (b.V - a.V);
            if (a.V < low) Include(At(low), low); else Include(a.U, a.V);
            if (b.V > high) Include(At(high), high); else Include(b.U, b.V);
        }
        return (left, right);
    }
}
