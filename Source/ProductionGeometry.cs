using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;

namespace KompasDrawingTools;

internal class TubePreparationException : UserInputException
{
    internal readonly string Reason;
    internal TubePreparationException(string reason,ExportOptions options) : base("IGES заблокирован. "+reason+
        " Отключите «"+(options.HasFlag(ExportOptions.RemoveThreads) ? "Убрать резьбу" : "Убрать фаски")+
        "» или выгрузите исходную деталь.") => Reason=reason;
}

internal sealed class BlockedPassageException : TubePreparationException
{
    internal BlockedPassageException(ExportOptions options) : base(
        "После упрощения перекрыт сквозной проход.",options) { }
}

internal sealed partial class PreviewMesh
{
    internal HashSet<int>? ChangedTriangles;

    // Rebuild can cap a bore without changing either the bounding box or the
    // number of solids. An STL polygon need not have vertices at the extrema
    // of both diameters. Test every principal line through the original centre
    // and require each open line to stay open, even on a short sleeve.
    internal void CheckPassage(PreviewMesh rebuilt, ExportOptions options)
    {
        var min = Points.Aggregate(Vector3.Min);
        var max = Points.Aggregate(Vector3.Max);
        var center = (min + max) / 2;
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
        {
            if (Blocked(this) || !Blocked(rebuilt)) continue;
            throw new BlockedPassageException(options);

            bool Blocked(PreviewMesh mesh)
            {
                double Side(Vector3 a, Vector3 b) => Vector3.Dot(Vector3.Cross(a, b), axis);
                for (int i = 0; i < mesh.Indices.Count; i += 3)
                {
                    var a = mesh.Points[mesh.Indices[i]] - center;
                    var b = mesh.Points[mesh.Indices[i + 1]] - center;
                    var c = mesh.Points[mesh.Indices[i + 2]] - center;
                    double ab = Side(a,b), bc = Side(b,c), ca = Side(c,a);
                    const double eps = 1e-6;
                    if (Math.Abs(ab + bc + ca) <= eps) continue;
                    if (Math.Min(ab, Math.Min(bc, ca)) >= -eps ||
                        Math.Max(ab, Math.Max(bc, ca)) <= eps) return true;
                }
                return false;
            }
        }
    }

    // Compare only in local component coordinates, independent of the order in
    // which KOMPAS enumerates faces and vertices. Units are micrometres.
    private (long, long, long)[] Triangle(int i, Vector3 origin)
    {
        var points = new (long, long, long)[3];
        for (int j = 0; j < 3; j++)
        {
            var p = Points[Indices[i + j]] - origin;
            points[j] = ((long)Math.Round(p.X * 1000d), (long)Math.Round(p.Y * 1000d), (long)Math.Round(p.Z * 1000d));
        }
        Array.Sort(points);
        return points;
    }

    private byte[] TriangleKey(int i, Vector3 origin)
    {
        var key = new byte[72];
        int offset = 0;
        void Append(long v)
        {
            for (int k = 0; k < 8; k++, v >>= 8) key[offset++] = (byte)v;
        }
        foreach (var (x, y, z) in Triangle(i, origin)) { Append(x); Append(y); Append(z); }
        return key;
    }

    internal string Signature()
    {
        if (Indices.Count == 0) throw new UserInputException("Пустая геометрия.");
        Vector3 origin = Points.Aggregate(Vector3.Min);
        using var hash = SHA256.Create();
        var keys = new List<string>(Indices.Count / 3);
        for (int i = 0; i < Indices.Count; i += 3)
            keys.Add(Convert.ToBase64String(TriangleKey(i, origin)));
        keys.Sort(StringComparer.Ordinal);
        foreach (string key in keys)
        {
            byte[] bytes = Convert.FromBase64String(key);
            hash.TransformBlock(bytes, 0, bytes.Length, bytes, 0);
        }
        hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToBase64String(hash.Hash!);
    }

    internal void HighlightDifference(PreviewMesh result)
    {
        var final = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < result.Indices.Count; i += 3)
            final.Add(Convert.ToBase64String(result.TriangleKey(i, Vector3.Zero)));
        ChangedTriangles = new HashSet<int>();
        for (int i = 0; i < Indices.Count; i += 3)
            if (!final.Contains(Convert.ToBase64String(TriangleKey(i, Vector3.Zero)))) ChangedTriangles.Add(i);
    }
}

// A reflected flat pattern is significant even when both source meshes are
// identical. Compare cuts and fold axes only. Do not infer handedness from
// labels, unsupported splines or an already symmetric outline.
internal static class FlatComparison
{
    // Manufacturing duplicates concern only the laser cut. Bends, text and
    // centrelines can differ. Never merge parts or identify a mirror as a rotation.
    internal static string CutKey(CuttingDxf flat,bool precise=false)
    {
        var cut = flat.Geometry.Where(c => c.Style == CuttingDxf.Cut).ToArray();
        if (cut.Length == 0) return "";
        string? best = null;
        for (int angle = 0; angle < 360; angle += 90)
        {
            var rotated = angle == 0 ? cut : cut.Select(c => c.Transform(angle)).ToArray();
            string key = string.Join("|", Signature(rotated, 1, 1,precise));
            if (best == null || string.CompareOrdinal(key, best) < 0) best = key;
        }
        return best!;
    }

    // This proves equality of the cut and the bend instructions only. It
    // cannot select another embodiment or establish the handedness of a solid.
    internal static bool SymmetricBlank(CuttingDxf flat, IReadOnlyList<KompasAssembly.BendLocation> bends)
    {
        if (!flat.Closed || flat.HasChamferLines || bends.Count==0 ||
            flat.Geometry.Any(c=>c.Style is not (CuttingDxf.Cut or CuttingDxf.Fold) ||
                c.Kind is not ("LINE" or "CIRCLE" or "ARC") || c.Role!=CuttingDxf.Detail.None)) return false;
        var edges=Edges(flat);
        var axes=edges.Where(c=>c.Style==CuttingDxf.Fold).ToArray();
        if (axes.Length!=bends.Count || axes.Length==edges.Length) return false;
        var instructions=new Dictionary<CuttingDxf.Curve,string>();
        for (int i=0; i<axes.Length; i++)
        {
            var b=bends[i];
            if (!b.Axis.SequenceEqual(axes[i].Points) || !(b.Sweep>0 && b.Sweep<360) ||
                b.InnerRadius is not double r || !(r>0 && r<double.PositiveInfinity)) return false;
            instructions.Add(axes[i],FormattableString.Invariant(
                $"/{b.Inward}/{Math.Round(b.Sweep,6)}/{Math.Round(r,6)}"));
        }
        var original=Signature(edges,1,1,true,instructions);
        return original.SequenceEqual(Signature(edges,1,-1,true,instructions)) ||
            original.SequenceEqual(Signature(edges,-1,1,true,instructions));
    }

    internal static bool Mirrored(CuttingDxf? a, CuttingDxf? b)
    {
        if (a == null || b == null) return false;
        var left = Edges(a);
        var right = Edges(b);
        if (left.Length == 0 || left.Length != right.Length ||
            left.Concat(right).Any(e => e.Kind is not ("LINE" or "CIRCLE" or "ARC"))) return false;
        var original = Signature(left, 1, 1);
        bool Same(int x, int y) => original.SequenceEqual(Signature(right, x, y));
        return !Same(1, 1) && !Same(-1, -1) && (Same(-1, 1) || Same(1, -1));
    }

    private static CuttingDxf.Curve[] Edges(CuttingDxf flat) => flat.Geometry
        .Where(c => !c.Marking && c.Style is CuttingDxf.Cut or CuttingDxf.Fold).ToArray();

    private static string[] Signature(CuttingDxf.Curve[] edges, int sx, int sy,bool precise=false,
        Dictionary<CuttingDxf.Curve,string>? instructions=null)
    {
        double Min(int i, int sign) => edges.Min(c => sign * (c.Kind != "LINE" ? c.Points[i] :
            sign > 0 ? Math.Min(c.Points[i], c.Points[i+2]) : Math.Max(c.Points[i], c.Points[i+2])));
        double x0 = Min(0, sx), y0 = Min(1, sy);
        long scale=precise ? 100000 : 1000;
        long turn=360*scale;
        long Q(double x) => (long)Math.Round(x * scale);
        (long,long) Point(double x, double y) => (Q(sx*x-x0), Q(sy*y-y0));
        long Angle(double degrees) => (Q((sx < 0 ? 180 : 0) + sx * sy * degrees) % turn + turn) % turn;
        string Key(CuttingDxf.Curve curve)
        {
            var p = curve.Points;
            var a = Point(p[0], p[1]);
            if (curve.Kind == "LINE")
            {
                var b = Point(p[2], p[3]);
                if (a.CompareTo(b) > 0) (a,b) = (b,a);
                string extra=instructions!=null && instructions.TryGetValue(curve,out var value) ? value : "";
                return $"{curve.Style}/{a}/{b}"+extra;
            }
            if (curve.Kind == "SPLINE")
            {
                string Values(double[] values) => string.Join(",", values.Select(v =>
                    v.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
                var control = Enumerable.Range(0, p.Length / 2).Select(i => Point(p[2*i], p[2*i+1]));
                return $"S/{string.Join(";", control)}/{Values(curve.Weights)}/{Values(curve.Knots)}";
            }
            string circle = $"{a}/{Q(p[2])}";
            if (curve.Kind == "CIRCLE") return circle;
            var start = Angle(p[3]);
            var end = Angle(p[4]);
            return sx * sy > 0 ? $"{circle}/{start}/{end}" : $"{circle}/{end}/{start}";
        }
        return edges.Select(Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
    }
}
