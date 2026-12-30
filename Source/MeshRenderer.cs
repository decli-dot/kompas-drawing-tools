using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;

namespace KompasDrawingTools;

// Orthographic view of the triangles supplied by KOMPAS. Resolve visibility
// per pixel so the openings in tubes, cutouts and overlapping parts stay open.
internal static class MeshRenderer
{
    internal static Matrix4x4 InitialView(PreviewMesh mesh)
    {
        var lo = mesh.Points[0];
        var hi = lo;
        foreach (var v in mesh.Points) { lo = Vector3.Min(lo, v); hi = Vector3.Max(hi, v); }
        var d = hi - lo;
        // Face the broad side of a panel while keeping its flanges visible.
        float azimuth = -.56f, tilt = -1.12f;
        if (d.X < .4f * Math.Min(d.Y, d.Z)) { azimuth = 1.12f; tilt = -1.2f; }
        else if (d.Y < .4f * Math.Min(d.X, d.Z)) { azimuth = -.42f; tilt = -1.2f; }
        else if (d.Z < .4f * Math.Min(d.X, d.Y)) { azimuth = -.32f; tilt = -.62f; }
        return Matrix4x4.CreateRotationZ(azimuth) * Matrix4x4.CreateRotationX(tilt);
    }

    internal static (Vector3 Pivot, Vector2 Span) Fit(PreviewMesh mesh, Matrix4x4 rotation)
    {
        var low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);
        foreach (var position in mesh.Points)
        {
            var point = Vector3.Transform(position, rotation);
            low = Vector3.Min(low, point);
            high = Vector3.Max(high, point);
        }
        var span = Vector3.Max(high - low, new Vector3(.0001f));
        return (Vector3.Transform((low + high) / 2, Matrix4x4.Transpose(rotation)), new Vector2(span.X, span.Y));
    }

    // Scale supersampled pixels on the same background thread as shading.
    internal static Bitmap ScreenFrame(PreviewMesh mesh,Size size,Matrix4x4 rotation,Vector3 pivot,
        Vector2 span, Vector2 pan,float zoom,Color paper,bool moving,CancellationToken token)
    {
        var picture=Draw(mesh,size,rotation,pivot,span,pan,zoom,paper,moving,token);
        if (picture.Size==size || size.Width>4000 || size.Height>4000) return picture;
        using (picture)
        {
            token.ThrowIfCancellationRequested();
            var screen=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppRgb);
            try
            {
                using var g=Graphics.FromImage(screen);
                g.Clear(paper);
                g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                g.DrawImage(picture,new Rectangle(Point.Empty,size));
                return screen;
            }
            catch { screen.Dispose(); throw; }
        }
    }

    internal static Bitmap Draw(PreviewMesh mesh, Size size, Matrix4x4 rotation, Vector3 pivot, Vector2 span,
        Vector2 pan, float zoom, Color background, bool moving, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        float sampling = Math.Min(moving ? 1 : 2, (moving ? 950f : 3000f) / Math.Max(size.Width, size.Height));
        int width = Math.Max(1, (int)(size.Width * sampling)), height = Math.Max(1, (int)(size.Height * sampling));
        float scale = .91f * zoom * Math.Min(width / span.X, height / span.Y);
        var offset = new Vector3(width / 2f + pan.X * sampling, height / 2f + pan.Y * sampling, 0);
        var transform = Matrix4x4.CreateTranslation(-pivot) * rotation *
            Matrix4x4.CreateScale(scale, -scale, scale) * Matrix4x4.CreateTranslation(offset);
        if (moving && mesh.Moving != null) mesh = mesh.Moving;
        var p = new Vector3[mesh.Points.Count];
        for (int i = 0; i < p.Length; i++)
        {
            if ((i&8191)==0) token.ThrowIfCancellationRequested();
            p[i] = Vector3.Transform(mesh.Points[i], transform);
        }
        var depth = new float[width * height];
        var colors = new int[depth.Length];
        for (int i = 0; i < depth.Length; i++)
        {
            if ((i&65535)==0) token.ThrowIfCancellationRequested();
            depth[i] = float.NegativeInfinity;
        }
        var light = Vector3.Normalize(new Vector3(-.4f, -.75f, .72f));
        float Shade(Vector3 normal)
        {
            if (normal.Z < 0) normal = -normal;
            return .22f + .21f * normal.Z + .57f * Math.Max(0, Vector3.Dot(light, normal));
        }
        // Smooth cylinders using the native vertex normals. For large
        // assemblies shade each triangle once to keep rotation responsive.
        float[]? shades = null;
        if (mesh.Normals.Count == p.Length)
        {
            shades = new float[p.Length];
            for (int i = 0; i < p.Length; i++) shades[i] = Shade(Vector3.TransformNormal(mesh.Normals[i], rotation));
        }
        var triangles = mesh.Indices;
        static float AtY(Vector3 from, Vector3 to, int y) =>
            from.X + (y - from.Y) / (to.Y - from.Y) * (to.X - from.X);
        for (int i = 0; i < triangles.Count; i += 3)
        {
            if ((i&1023)==0) token.ThrowIfCancellationRequested();
            Vector3 a = p[triangles[i]], b = p[triangles[i + 1]], c = p[triangles[i + 2]];
            var min = Vector3.Min(a, Vector3.Min(b, c));
            var max = Vector3.Max(a, Vector3.Max(b, c));
            int x0 = Math.Max(0, (int)Math.Ceiling(min.X)), x1 = Math.Min(width - 1, (int)max.X);
            int y0 = Math.Max(0, (int)Math.Ceiling(min.Y)), y1 = Math.Min(height - 1, (int)max.Y);
            if (x0 > x1 || y0 > y1) continue;
            Vector3 u = b - a, v = c - a, n = Vector3.Cross(u, v);
            if (Math.Abs(n.Z) < 1e-9f) continue;
            float inv = 1 / n.Z;
            float start = shades == null ? Shade(Vector3.Normalize(n)) : shades[triangles[i]];
            float ds = shades == null ? 0 : shades[triangles[i + 1]] - start;
            float dt = shades == null ? 0 : shades[triangles[i + 2]] - start;
            bool changed = mesh.ChangedTriangles?.Contains(i) == true;
            for (int y = y0; y <= y1; y++)
            {
                int row = y * width;
                int left = x0, right = x1;
                // Long diagonal sheet edges can cover only a few pixels in a
                // very wide bounding box. Clip the scanline to the two edges
                // it crosses, retaining the exact barycentric coverage test.
                if (x1 - x0 > 16 && y > min.Y && y < max.Y)
                {
                    bool ab = (a.Y > y) != (b.Y > y);
                    bool bc = (b.Y > y) != (c.Y > y);
                    float xA = ab ? AtY(a, b, y) : AtY(a, c, y);
                    float xB = bc ? AtY(b, c, y) : AtY(a, c, y);
                    left = Math.Max(left, (int)Math.Min(xA, xB) - 1);
                    right = Math.Min(right, (int)Math.Max(xA, xB) + 1);
                }
                for (int x = left; x <= right; x++)
                {
                    float s = ((x - a.X) * v.Y - (y - a.Y) * v.X) * inv;
                    float t = ((y - a.Y) * u.X - (x - a.X) * u.Y) * inv;
                    if (s < -1e-5f || t < -1e-5f || s + t > 1.00001f) continue;
                    float z = a.Z + u.Z * s + v.Z * t;
                    if (z <= depth[row + x]) continue;
                    depth[row + x] = z;
                    float shade = start + s * ds + t * dt;
                    colors[row + x] = changed
                        ? (int)(155 + shade * 100) << 16 | (int)(35 + shade * 51) << 8 | (int)(25 + shade * 39)
                        : (int)(43 + shade * 155) << 16 | (int)(66 + shade * 154) << 8 | (int)(87 + shade * 150);
                }
            }
        }
        int paper = background.ToArgb();
        for (int i = 0; i < depth.Length; i++)
        {
            if ((i&65535)==0) token.ThrowIfCancellationRequested();
            if (colors[i] == 0) colors[i] = paper;
            else if (i >= width && i + width < depth.Length &&
                (depth[i] - depth[i - width] > 4 || depth[i] - depth[i + width] > 4 ||
                 depth[i] - depth[i - 1] > 4 || depth[i] - depth[i + 1] > 4))
                colors[i] = 0x243F56;
        }
        token.ThrowIfCancellationRequested();
        var result = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        try
        {
            var bits = result.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, result.PixelFormat);
            try { Marshal.Copy(colors, 0, bits.Scan0, colors.Length); }
            finally { result.UnlockBits(bits); }
            return result;
        }
        catch { result.Dispose(); throw; }
    }
}
