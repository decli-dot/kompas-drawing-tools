using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;

namespace KompasDrawingTools;

internal sealed partial class PreviewMesh
{
    internal HashSet<int>? ChangedTriangles;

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
