using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;

namespace KompasDrawingTools;

internal sealed partial class PreviewMesh
{
    internal readonly List<Vector3> Points = new();
    internal readonly List<int> Indices = new();
    internal readonly List<Vector3> Normals = new();
    internal PreviewMesh? Moving { get; private set; }

    // Collapse small features only while dragging very large assemblies.
    // Restore the unmodified KOMPAS triangles as soon as motion stops.
    internal void PrepareMotion(CancellationToken token)
    {
        if (Indices.Count < 300_000) return;
        var lo = Points[0];
        var hi = lo;
        foreach (var p in Points) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
        float cell = (hi - lo).Length() / 2000;
        if (cell <= 0) return;
        var index = new Dictionary<(int, int, int), int>();
        var map = new int[Points.Count];
        var reduced = new PreviewMesh();
        for (int i = 0; i < Points.Count; i++)
        {
            if (i % 4096 == 0) token.ThrowIfCancellationRequested();
            var v = (Points[i] - lo) / cell;
            var key = ((int)v.X, (int)v.Y, (int)v.Z);
            if (!index.TryGetValue(key, out int id))
            {
                index[key] = id = reduced.Points.Count;
                reduced.Points.Add(Points[i]);
            }
            map[i] = id;
        }
        for (int i = 0; i < Indices.Count; i += 3)
        {
            if ((i&4095)==0) token.ThrowIfCancellationRequested();
            int a = map[Indices[i]], b = map[Indices[i + 1]], c = map[Indices[i + 2]];
            if (a == b || b == c || a == c) continue;
            reduced.Indices.Add(a); reduced.Indices.Add(b); reduced.Indices.Add(c);
        }
        if (reduced.Indices.Count > 0) Moving = reduced;
    }

    internal void Append(double[] xyz, int[] indices, double[]? normals, Matrix4x4 placement)
    {
        int offset = Points.Count;
        if (xyz.Length % 3 != 0 || indices.Length % 3 != 0 ||
            Indices.Count + indices.Length > 7_500_000 || Points.Count + xyz.Length / 3 > 5_000_000)
            throw new UserInputException("Сетка модели слишком велика для предпросмотра.");
        bool smooth = normals?.Length == xyz.Length && Normals.Count == offset && offset + xyz.Length / 3 <= 250_000;
        for (int i = 0; i < xyz.Length; i += 3)
        {
            Points.Add(Vector3.Transform(new Vector3((float)xyz[i], (float)xyz[i + 1], (float)xyz[i + 2]), placement));
            if (smooth)
                Normals.Add(Vector3.TransformNormal(new Vector3((float)normals![i], (float)normals[i + 1], (float)normals[i + 2]), placement));
        }
        foreach (int index in indices)
        {
            if (index < 0 || index >= xyz.Length / 3)
                throw new UserInputException("Некорректная сетка модели.");
            Indices.Add(offset + index);
        }
    }
}

internal sealed partial class KompasAssembly
{
    private sealed class MissingMeshException : UserInputException
    {
        internal MissingMeshException() : base("Нет сетки для предпросмотра.") { }
    }

    // Follow the original occurrence in the open assembly. File names alone
    // cannot distinguish local parts, alternate embodiments or separate bodies.
    internal PreviewMesh ReadPreview(AssemblyComposition tree, ComponentRow item, CancellationToken token)
    {
        using var doc = ActiveAssembly(token, tree);
        var data = new PreviewMesh();
        try
        {
            WithCurrentPart(doc, tree, item, token, part =>
                ReadGeometry(part, item.Kind == ComponentKind.Body ? item : null, Matrix4x4.Identity, 0, data, token));
        }
        catch (MissingMeshException) when (item.Kind==ComponentKind.Part && item.Occurrence.HasValue &&
            !item.SourceChanged && !item.HasBodies && item.Problem.Length==0)
        {
            // Some lightweight occurrences expose no faces or only partial
            // tessellation. Never combine them with the saved embodiment.
            token.ThrowIfCancellationRequested();
            WithStockPart(tree,item,token,(part,_)=>data=SolidMesh(part,item,token));
            WithCurrentPart(doc,tree,item,token,null);
        }
        if (data.Indices.Count == 0) throw new UserInputException("Нет геометрии для предпросмотра.");
        data.PrepareMotion(token);
        return data;
    }

    private void WithCurrentPart(ComDispatch doc, AssemblyComposition tree, ComponentRow item,
        CancellationToken token, Action<ComDispatch>? read)
    {
        const string changed = "Обновите состав для просмотра этой модели.";
        if (!tree.MatchesDocument(doc)) throw new UserInputException(changed);
        using var main = ReadAssemblyRoot(doc, token);
        void Locate(ComDispatch part, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth < item.PartPath.Length)
            {
                using var parts = part.RequireObject("Parts");
                using var child = parts.RequireObject("Part", item.PartPath[depth]);
                Locate(child, depth + 1);
                return;
            }
            using var feature = As(part, "IFeature7");
            if (part.GetInt("Reference") != item.PartReference ||
                item.Occurrence is PartOccurrence occurrence && part.GetBool("LeftHandedCS") != occurrence.LeftHanded ||
                Convert.ToInt64(feature.Get<object>("UpdateStamp")) != item.Stamp ||
                item.HasSheetVolume && !item.AssemblyMachining &&
                    !FlatParameters.SameVolume(item.Amount.M3,ReadAmount(part).M3))
                throw new UserInputException(changed);
            read?.Invoke(part);
        }
        Locate(main, 0);
        if (!doc.GetBool("Active")) throw new UserInputException(changed);
    }

    private void ReadGeometry(ComDispatch part, ComponentRow? selected, Matrix4x4 position, int depth,
        PreviewMesh data, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var feature = As(part, "IFeature7");
        if (depth > 100) throw new UserInputException("Слишком много уровней сборки.");
        if (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked")) return;
        bool hasSolid=false;
        foreach (var obj in Objects(feature.GetById(2010, "ResultBodies")))
        {
            using var body = As(obj, "IBody7", "BodyId");
            if (!body.GetBool("IsSolid")) continue;
            hasSolid=true;
            if (selected != null && (body.GetInt("BodyId") != selected.BodyId ||
                body.Get<string>("Name").Trim() != selected.BodyName)) continue;
            if (selected == null && body.GetBool("Hidden")) continue;
            ReadBodyFacets(body,token,(_,xyz,indices,normals)=>data.Append(xyz,indices,normals,position));
        }
        if (selected != null) return;
        // Before the first machining operation a part can have no resulting
        // solid of its own. Once it does, never overlay the unmachined stock.
        bool detail=part.GetBool("Detail");
        if (detail && hasSolid) return;
        using var children = part.RequireObject("Parts");
        int count = children.GetInt("Count");
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            using var child = children.RequireObject("Part", i);
            if (child.GetBool("Hidden") || detail && !child.GetBool("IsBillet")) continue;
            var m = Array.ConvertAll(Matrix(child), v => (float)v);
            var local = new Matrix4x4(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7],
                m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
            ReadGeometry(child, null, local * position, depth + 1, data, token);
        }
    }

    private void ReadBodyFacets(ComDispatch body,CancellationToken token,
        Action<ComDispatch,double[],int[],double[]?> append)
    {
        using var solid = As(body, "IFeature7");
        var faces = solid.GetOptional("ModelObjects", 6) ?? throw new MissingMeshException();
        foreach (var entity in Objects(faces))
        {
            token.ThrowIfCancellationRequested();
            using var face = As(entity, "IFace");
            // In v23 the Automation spelling differs from IFace.Tessellation.
            using var facets = face.GetById(12, "Tessellation") as ComDispatch;
            using var points = new ComDispatch.OutValue();
            using var indexes = new ComDispatch.OutValue();
            using var normals = new ComDispatch.OutValue();
            // ITessellation7, v23 SDK. Avoid a second COM round trip per face.
            if (facets == null || !Convert.ToBoolean(facets.CallById(2006, "GetFacetPoints", points, indexes, normals)) ||
                points.Variant is not double[] xyz || indexes.Variant is not int[] indices)
                throw new MissingMeshException();
            append(face,xyz,indices,normals.Variant as double[]);
        }
    }
}
