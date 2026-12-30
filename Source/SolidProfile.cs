using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasDrawingTools;

// Analytic edges in a common local plane. Compare both faces in that same
// frame so that even a displaced hole with unchanged area fails validation.
internal sealed class SolidProfile
{
    internal readonly CuttingDxf Flat = new();
    private readonly List<string> edges = new();
    internal string Key => string.Join(";", edges.OrderBy(s => s, StringComparer.Ordinal));
    private static long Q(double d) => checked((long)Math.Round(d * 100000));
    private static (long,long) KeyOf((double X,double Y) p) => (Q(p.X),Q(p.Y));

    internal void Line((double X,double Y) a, (double X,double Y) b)
    {
        Flat.Line(a.X, a.Y, b.X, b.Y);
        var first = KeyOf(a);
        var last = KeyOf(b);
        if (first.CompareTo(last) > 0) (first,last) = (last,first);
        edges.Add($"L{first}/{last}");
    }

    internal void Circle((double X,double Y) center, double radius)
    {
        Flat.Circle(center.X, center.Y, radius);
        edges.Add($"C{KeyOf(center)}/{Q(radius)}");
    }

    internal void Arc((double X,double Y) center, double radius,
        (double X,double Y) a, (double X,double Y) mid, (double X,double Y) b)
    {
        double Angle((double X,double Y) p) => Math.Atan2(p.Y-center.Y, p.X-center.X) * 180 / Math.PI;
        // The middle point distinguishes complementary arcs, including two
        // semicircles. Face orientation may reverse the parameter interval.
        double turn = (mid.X-a.X)*(b.Y-a.Y) - (mid.Y-a.Y)*(b.X-a.X);
        if (Math.Abs(turn) < 1e-12) throw new UserInputException("Не определено направление дуги.");
        if (turn < 0) (a,b) = (b,a);
        Flat.Arc(center.X, center.Y, radius, Angle(a), Angle(b), false);
        edges.Add($"A{KeyOf(center)}/{Q(radius)}/{KeyOf(a)}/{KeyOf(b)}");
    }

    // Retain the actual NURBS of a developed conical seam. The two caps
    // can traverse the same curve in opposite directions.
    internal void Seam(double[] xy, double[] weights, double[] knots)
    {
        Flat.Spline(xy,weights,knots);
        string Fingerprint(bool reverse)
        {
            string Vertex(int i)
            {
                int j=reverse ? weights.Length-1-i : i;
                return KeyOf((xy[j*2],xy[j*2+1]))+"/"+Math.Round(weights[j],10);
            }
            var polygon=string.Join("/",Enumerable.Range(0,weights.Length).Select(Vertex));
            double lo=knots.First(),hi=knots.Last();
            var sequence=reverse ? knots.Reverse().Select(k=>hi-k) : knots.Select(k=>k-lo);
            return polygon+"|"+string.Join("/",sequence.Select(k=>Math.Round(k/(hi-lo),10)));
        }
        string forward=Fingerprint(false),back=Fingerprint(true);
        edges.Add("N"+(string.CompareOrdinal(forward,back)<=0 ? forward : back));
    }

    internal void Ellipse((double X,double Y) center, (double X,double Y) start,
        (double X,double Y) quarter, double first, double second)
    {
        double x = start.X-center.X, y = start.Y-center.Y;
        double u = quarter.X-center.X, v = quarter.Y-center.Y;
        // The two radius vectors can be conjugate rather than principal.
        // Their matrix must reproduce the radii reported by the CAD kernel.
        double xx = x*x+u*u, yy = y*y+v*v, xy = x*y+u*v;
        if (!(first > 0 && second > 0 && Near(xx+yy, first*first+second*second) &&
            Near(Math.Abs(x*v-y*u), first*second)))
            throw new UserInputException("Не подтверждены полуоси эллипса.");
        Flat.Ellipse(center.X, center.Y, x, y, u, v);
        edges.Add($"E{KeyOf(center)}/{Q(xx)}/{Q(yy)}/{Q(xy)}");
    }

    private static bool Near(double actual, double expected) =>
        Math.Abs(actual - expected) <= Math.Max(1e-6, Math.Abs(expected) * 1e-7);

    internal const string VolumeMismatch = "Объём тела не подтверждает постоянную толщину";

    internal string Check(SolidProfile back, double frontArea, double backArea, double depth, double? m3,
        double? singlePartM3 = null)
    {
        if (edges.Count == 0 || !Flat.Closed || !back.Flat.Closed) return "Разомкнут контур грани";
        if (Key != back.Key) return "Контуры противоположных граней различаются. Проверьте сквозные отверстия";
        var rings = new List<FlatArea.Loop>();
        if (FlatArea.Measure(Flat, rings) is not double area || rings.Count(r => !r.Hole) != 1 ||
            !Near(area * 1e6, frontArea) || !Near(area * 1e6, backArea))
            return "Площадь контура не совпадает с площадью граней";
        // Both caps and their contours must agree first. Preview and export
        // always recheck the selected M3D body without the occurrence fallback.
        double expected = frontArea * depth;
        if (m3 is not (> 0 and < double.PositiveInfinity) ||
            !Near(m3.Value * 1e9, expected) && !(singlePartM3 is double part && Near(part * 1e9, expected)))
            return VolumeMismatch;
        return "";
    }
}
