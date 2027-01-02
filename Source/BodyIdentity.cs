using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Vector = KompasDrawingTools.BeamStock.Vector;

namespace KompasDrawingTools;

// Several result bodies in one embodiment may have the very same BOM fields.
// Never use the first solid's geometry for the rest without comparing them.
internal static class BodyIdentity
{
    internal static void Resolve(IReadOnlyList<ComponentRow> bodies,Action<Dictionary<int,ComponentRow>> measure)
    {
        var groups=bodies.Where(b=>b.IsItem && !StockChecks.Placeholder(b))
            .GroupBy(b=>b.SourceKey,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1).ToArray();
        if (groups.Length==0) return;
        var pending=new Dictionary<int,ComponentRow>();
        foreach (var group in groups)
        {
            foreach (var row in group)
            {
                if (row.BodyId<=0 || pending.ContainsKey(row.BodyId))
                    throw new UserInputException("Не удалось различить номера тел. Проверьте модель и обновите состав.");
                pending.Add(row.BodyId,row);
            }
        }
        measure(pending);
        foreach (var group in groups)
        {
            // Failure to read a face is neither proof of equality nor proof
            // of a conflict. Preserve the independently addressable solids.
            bool conflict=group.First().ExportMarking.Length!=0 &&
                group.Where(b=>b.BodyShape.Length!=0).Select(b=>b.BodyShape).Distinct().Skip(1).Any();
            foreach (var row in group)
            {
                if (row.BodyShape.Length==0) row.BodyShape="body/"+row.BodyId;
                else if (conflict) row.BodyConflict=ComponentRow.DifferentGeometry+" · тело "+row.BodyId;
            }
        }
    }
}

// KOMPAS can return float-precision coordinates inside a double array. As
// in PreviewMesh.Signature, compare in micrometres after removing placement.
// Retain the complete boundary of each plane, including inner loops.
// A different triangulation diagonal on the same flat face is irrelevant.
internal sealed class BodyFacets
{
    private readonly List<(string Type,Edge[] Edges)> faces=new();
    private readonly Dictionary<string,int> adjacent=new(StringComparer.Ordinal);
    private int count;

    // A circle has no preferred starting point. Its centre, radius and
    // unoriented normal determine it. An arc also needs a point between its
    // two ends to distinguish, for example, the two possible semicircles.
    internal readonly struct Edge
    {
        internal readonly Vector A,B;
        internal readonly Vector? Middle;
        internal readonly double Radius;
        internal Edge(Vector a,Vector b,Vector? middle=null,double radius=0) =>
            (A,B,Middle,Radius)=(a,b,middle,radius);
        internal static Edge Circle(Vector center,double radius) => new(center,center,null,radius);
        internal bool Full => Radius>0 && !Middle.HasValue;
        internal string Key(Func<Vector,string> point)
        {
            string a=point(A),b=point(B);
            string ends=string.CompareOrdinal(a,b)<0 ? a+";"+b : b+";"+a;
            if (Radius==0) return ends;
            string label=Middle is Vector m ? "arc/"+point(m) : "circle";
            return FormattableString.Invariant($"{label}/{Radius:F5}/{ends}");
        }
    }

    // A complete solid has two different incident faces per trimming curve.
    // An incomplete boundary must fall back to the full tessellation.
    private bool Join(IEnumerable<Edge> edges)
    {
        static string Point(Vector p) => FormattableString.Invariant($"{p.X:F5},{p.Y:F5},{p.Z:F5}");
        foreach (var edge in edges)
        {
            string key=edge.Key(Point);
            if (!adjacent.TryGetValue(key,out int face)) adjacent.Add(key,faces.Count);
            else if (face<0 || face==faces.Count) return false;
            else adjacent[key]=-1;
        }
        return true;
    }

    // Retain all trimming curves, including the inner loops of planar
    // faces. Never infer a round hole from points on an approximate polygon.
    internal bool AppendBoundary(double area,List<Edge> edges,Vector? normal,double? cylinder)
    {
        if (!(area>0 && area<double.PositiveInfinity) || edges.Count==0 || count+edges.Count>750_000 ||
            edges.Any(e=>!(e.Radius>=0 && e.Radius<double.PositiveInfinity) ||
                e.Middle.HasValue && e.Radius==0)) return false;
        count+=edges.Count;
        var circles=edges.Where(e=>e.Full).ToArray();
        string type="plane";
        if (cylinder is double r)
        {
            if (!(r>0 && r<double.PositiveInfinity)) return false;
            type=FormattableString.Invariant($"cylinder/{r:F5}");
            if (circles.Length!=0)
            {
                // A full cylindrical wall can have one or two topological
                // copies of a seam. Every such edge must be a generator.
                if (circles.Length!=2 || edges.Count>4 ||
                    circles.Any(c=>Math.Abs(c.Radius-r)>1e-6)) return false;
                var a=circles[0].A;
                var b=circles[1].A;
                var direction=b.Minus(a);
                double length=direction.Size;
                if (!(length>1e-6 && Math.Abs(area-2*Math.PI*r*length)<area*1e-8)) return false;
                var axis=direction.Unit();
                bool Seam(Vector p,Vector q) => Math.Abs(p.Minus(a).Size-r)<1e-6 &&
                    Math.Abs(p.Minus(a).Dot(axis))<1e-6 && q.Minus(p).Minus(direction).Size<1e-6;
                var seams=edges.Where(e=>!e.Full).ToArray();
                if (seams.Any(e=>e.Middle.HasValue || !Seam(e.A,e.B) && !Seam(e.B,e.A))) return false;
                if (seams.Length==2 && seams[0].A.Minus(seams[1].A).Size>1e-6 &&
                    seams[0].A.Minus(seams[1].B).Size>1e-6) return false;
                if (!Join(circles)) return false;
                faces.Add((FormattableString.Invariant($"{type}/{area:F5}"),new[]{new Edge(a,b,null,r)}));
                return true;
            }
            if (edges.Count!=4 || edges.Count(e=>e.Middle.HasValue)!=2 ||
                edges.Any(e=>e.Middle.HasValue && Math.Abs(e.Radius-r)>1e-6)) return false;
        }
        if (!Join(edges)) return false;
        var boundary=edges.ToArray();
        if (circles.Length!=0)
        {
            if (normal is not Vector n || !(Math.Abs(n.Size-1)<1e-8)) return false;
            for (int i=0;i<edges.Count;i++)
            {
                var e=edges[i];
                if (!e.Full) continue;
                Vector Pole(double k) => new(e.A.X+k*n.X,e.A.Y+k*n.Y,e.A.Z+k*n.Z);
                boundary[i]=new Edge(Pole(-e.Radius),Pole(e.Radius),null,e.Radius);
            }
        }
        faces.Add((FormattableString.Invariant($"{type}/{area:F5}"),boundary));
        return true;
    }

    internal void Append(string type,double area,double[] xyz,int[] indices,bool planar)
    {
        if (xyz.Length%3!=0 || indices.Length==0 || indices.Length%3!=0 ||
            !(area>0 && area<double.PositiveInfinity) || indices.Any(i=>i<0 || i>=xyz.Length/3) ||
            count+indices.Length>750_000)
            throw new UserInputException("Не удалось сопоставить грани тел.");
        count+=indices.Length;
        var edges=new HashSet<(int,int)>();
        void Edge(int a,int b)
        {
            var edge=a<b ? (a,b) : (b,a);
            if (!edges.Add(edge) && planar) edges.Remove(edge);
        }
        for (int i=0;i<indices.Length;i+=3)
        {
            int a=indices[i], b=indices[i+1], c=indices[i+2];
            Edge(a,b);
            Edge(b,c);
            Edge(c,a);
        }
        if (edges.Count<3) throw new UserInputException("Не удалось определить границу грани.");
        Vector Point(int index) => new(xyz[3*index],xyz[3*index+1],xyz[3*index+2]);
        faces.Add((FormattableString.Invariant($"{type}/{area:F5}"),edges.Select(e=>new Edge(Point(e.Item1),Point(e.Item2))).ToArray()));
    }

    internal string? Key(CancellationToken token)
    {
        if (faces.Count==0 || adjacent.Values.Any(value=>value>=0)) return null;
        var points=faces.SelectMany(f=>f.Edges).SelectMany(e=>e.Middle is Vector m ? new[]{e.A,m,e.B} : new[]{e.A,e.B}).ToArray();
        var center=new Vector(points.Average(p=>p.X),points.Average(p=>p.Y),points.Average(p=>p.Z));
        // Two extreme vectors determine a frame. Try all ties, since face and
        // vertex order can change. The cross product admits rotations only.
        var offsets=points.Select(p=>p.Minus(center)).Distinct().ToArray();
        double reach=offsets.Max(p=>p.Size);
        if (!(reach>.00001 && reach<1e10)) return null;
        string? best=null;
        int frames=0;
        foreach (var first in offsets.Where(p=>reach-p.Size<1e-7))
        {
            token.ThrowIfCancellationRequested();
            var x=first.Unit();
            double span=offsets.Max(p=>x.Cross(p).Size);
            if (!(span>.00001))
            {
                if (span>1e-7 || !faces.All(f=>f.Edges.All(e=>e.Full))) return null;
                string axial=Project(x,default,default);
                if (best==null || string.CompareOrdinal(axial,best)<0) best=axial;
                continue;
            }
            foreach (var second in offsets.Where(p=>span-x.Cross(p).Size<1e-7))
            {
                token.ThrowIfCancellationRequested();
                // On highly symmetric, densely tessellated surfaces retain a
                // translation-only check rather than searching unboundedly.
                if (++frames>64 || (long)frames*points.Length>1_500_000)
                    return Project(new Vector(1,0,0),new Vector(0,1,0),new Vector(0,0,1));
                var z=x.Cross(second).Unit();
                string key=Project(x,z.Cross(x),z);
                if (best==null || string.CompareOrdinal(key,best)<0) best=key;
            }
        }
        return best;

        string Project(Vector x,Vector y,Vector z)
        {
            string Point(Vector value)
            {
                var p=value.Minus(center);
                long Coordinate(Vector axis) => checked((long)Math.Round(axis.Dot(p)*1000));
                return FormattableString.Invariant($"{Coordinate(x)},{Coordinate(y)},{Coordinate(z)}");
            }
            var parts=faces.Select(f=>f.Type+"/"+string.Join("|",f.Edges.Select(e=>e.Key(Point))
                .OrderBy(s=>s,StringComparer.Ordinal))).OrderBy(s=>s,StringComparer.Ordinal);
            using var hash=SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n",parts))));
        }
    }
}

internal sealed partial class KompasAssembly
{
    // Tessellation has float precision even when returned as doubles.
    // Prefer the actual trimmed boundaries of drilled plates and profiles.
    // Unsupported surfaces fall back to the original complete mesh.
    private string? BodyBoundaryKey(ComDispatch body,CancellationToken token)
    {
        var shape=new BodyFacets();
        using var solid=As(body,"IFeature7");
        var world=new PlateBlank.Plane(0,new double[]{1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1});
        foreach (var item in solid.GetObjects("ModelObjects",6))
        {
            token.ThrowIfCancellationRequested();
            using var face=As(item,"IFace");
            bool plane=face.GetBool("IsPlanar");
            if (!plane && !face.GetBool("IsCylinder")) return null;
            var edges=new List<BodyFacets.Edge>();
            Vector? normal=null;
            foreach (var segment in face.GetObjects("LimitingEdges"))
            {
                token.ThrowIfCancellationRequested();
                using var edge=As(segment,"IEdge");
                Vector End(bool start)
                {
                    var p=EdgePoint(edge,start);
                    return new(p[0],p[1],p[2]);
                }
                if (edge.GetBool("IsStraight"))
                {
                    edges.Add(new BodyFacets.Edge(End(true),End(false)));
                    continue;
                }
                using var curve=edge.RequireObject("MathCurve");
                if (edge.GetBool("IsCircle"))
                {
                    if (plane && normal==null)
                    {
                        if (PlaneNormal(face) is not { } n) return null;
                        normal=new Vector(n.X,n.Y,n.Z);
                    }
                    var c=ProjectPoint(curve,world,"GetCentre");
                    double r=curve.Get<double>("Radius");
                    if (!(r>0 && r<double.PositiveInfinity)) return null;
                    edges.Add(BodyFacets.Edge.Circle(new Vector(c.X,c.Y,c.Z),r));
                    continue;
                }
                if (!edge.GetBool("IsArc")) return null;
                double lo=curve.Get<double>("ParamMin"),hi=curve.Get<double>("ParamMax");
                Vector Point(double parameter)
                {
                    var p=ProjectPoint(curve,world,"GetPoint",parameter);
                    return new(p.X,p.Y,p.Z);
                }
                var a=End(true);
                var b=End(false);
                var first=Point(lo);
                var last=Point(hi);
                if (!(first.Minus(a).Size<1e-6 && last.Minus(b).Size<1e-6 ||
                    first.Minus(b).Size<1e-6 && last.Minus(a).Size<1e-6)) return null;
                edges.Add(new BodyFacets.Edge(a,b,Point((lo+hi)/2),curve.Get<double>("Radius")));
            }
            if (!shape.AppendBoundary(Convert.ToDouble(face.Call("GetArea",1)),edges,normal,
                plane ? null : face.Get<double>("Radius"))) return null;
        }
        return shape.Key(token);
    }

    private void DistinguishBodies(ComDispatch feature,List<ComponentRow> bodies,CancellationToken token)
    {
        static string? TryRead(Func<string?> read)
        {
            try { return read(); }
            catch (Exception ex) when (ex is UserInputException or InvalidCastException or OverflowException ||
                ex is COMException && !AssemblyUnavailableException.Shared(ex)) { return null; }
        }
        BodyIdentity.Resolve(bodies,pending=>
        {
            // One additional pass only for colliding solids. Avoid enumerating
            // the whole ResultBodies collection once for every selected body.
            foreach (var obj in Objects(feature.GetObjectsById(2010,"ResultBodies")))
            {
                token.ThrowIfCancellationRequested();
                using var body=As(obj,"IBody7","BodyId");
                if (!pending.TryGetValue(body.GetInt("BodyId"),out var row) || !body.GetBool("IsSolid")) continue;
                row.BodyShape=(row.Spec.Pipe ? TryRead(()=>StraightTubeKey(body,row,token)) : null) ??
                    TryRead(()=>BodyBoundaryKey(body,token)) ?? TryRead(()=>
                    {
                        var shape=new BodyFacets();
                        ReadBodyFacets(body,token,(face,xyz,indices,_)=>
                        {
                            bool planar=face.GetBool("IsPlanar");
                            string type=planar ? "plane" : face.GetBool("IsCylinder")
                                ? FormattableString.Invariant($"cylinder/{face.Get<double>("Radius"):F5}")
                                : "surface/"+face.GetInt("BaseSurface3DType");
                            shape.Append(type,Convert.ToDouble(face.Call("GetArea",1)),xyz,indices,planar);
                        });
                        return shape.Key(token);
                    }) ?? "";
            }
        });
    }
}
