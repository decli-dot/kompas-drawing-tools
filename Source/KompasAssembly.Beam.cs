using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace KompasDrawingTools;

// A straight I-section has four symmetric sets of longitudinal edges (three
// for a sharp web). A name, a bounding box or the longest edge alone cannot
// establish the section or the allowance needed for a compound mitre.
internal sealed class BeamStock
{
    internal readonly double Length, Width, Height, Web, Flange, Radius, Area;
    internal readonly bool Oblique;
    internal string Section => $"{ProductMaterial.Mm(Height)} × {ProductMaterial.Mm(Width)} × " +
        $"{ProductMaterial.Mm(Web)} × {ProductMaterial.Mm(Flange)} мм";
    internal string Key => FormattableString.Invariant($"{Height:F4}/{Width:F4}/{Web:F4}/{Flange:F4}/{Radius:F4}");

    private BeamStock(double length,double width,double height,double web,double flange,double radius,double area,bool oblique)
    {
        Length=Math.Round(length,6);
        Width=width;
        Height=height;
        Web=web;
        Flange=flange;
        Radius=radius;
        Area=Math.Round(area,6);
        Oblique=oblique;
    }

    internal readonly struct Vector
    {
        internal readonly double X,Y,Z;
        internal Vector(double x,double y,double z) => (X,Y,Z)=(x,y,z);
        internal Vector Minus(Vector b) => new(X-b.X,Y-b.Y,Z-b.Z);
        internal double Dot(Vector b) => X*b.X+Y*b.Y+Z*b.Z;
        internal Vector Cross(Vector b) => new(Y*b.Z-Z*b.Y,Z*b.X-X*b.Z,X*b.Y-Y*b.X);
        internal double Size => Math.Sqrt(Dot(this));
        internal Vector Unit()
        {
            double length=Size;
            return new Vector(X/length,Y/length,Z/length);
        }
    }

    internal sealed class Face
    {
        internal readonly Vector Normal;
        internal readonly double Area;
        internal readonly List<(Vector A,Vector B)> Edges=new();
        internal Face(Vector normal,double area) => (Normal,Area)=(normal,area);
    }

    private const double Epsilon=.001;
    private static bool Same(double a,double b) => Math.Abs(a-b)<Epsilon;

    internal static BeamStock? Measure(IReadOnlyList<Face> faces,double? m3)
    {
        var edges=faces.SelectMany(f=>f.Edges).Select(e=>(e.A,e.B,D:e.B.Minus(e.A)))
            .Where(e=>e.D.Size>Epsilon).OrderByDescending(e=>e.D.Size).ToArray();
        if (edges.Length<12 || m3 is not (>0 and <double.PositiveInfinity)) return null;
        var axis=edges[0].D.Unit();
        var lines=edges.Where(e=>e.D.Size>edges[0].D.Size*.65).ToArray();
        if (lines.Length<12 || lines.Any(e=>Math.Abs(e.D.Unit().Dot(axis))<1-1e-9)) return null;

        var points=edges.SelectMany(e=>new[]{e.A,e.B}).ToArray();
        double low=points.Min(axis.Dot), high=points.Max(axis.Dot), length=high-low;
        if (!(length>0 && length<double.PositiveInfinity)) return null;
        // Orthogonal projections of all cut planes at each end must equal
        // the full I-section, including the root radii. Reject intermediate
        // shoulders and partial end faces.
        double left=0, right=0;
        bool oblique=false;
        foreach (var face in faces)
        {
            double cos=Math.Abs(face.Normal.Dot(axis));
            if (cos<1e-8) continue;
            if (face.Edges.Count==0 || !(face.Area>0) || !(cos<=1+1e-8)) return null;
            var ends=face.Edges.SelectMany(e=>new[]{axis.Dot(e.A),axis.Dot(e.B)}).ToArray();
            double start=ends.Min(),stop=ends.Max();
            if (stop<(high+low)/2) left+=face.Area*cos;
            else if (start>(high+low)/2) right+=face.Area*cos;
            else return null;
            oblique|=stop-start>Epsilon;
        }
        if (!(left>0) || !Same(left,right) || m3.Value*1e9>length*left*(1+1e-6)) return null;

        // A flange or web normal supplies the transverse axis even for a
        // rotated occurrence. Check both orientations, including wide beams.
        var normal=faces.FirstOrDefault(f=>Math.Abs(f.Normal.Dot(axis))<1e-8);
        if (normal==null) return null;
        var x=normal.Normal;
        var y=axis.Cross(x).Unit();
        return Check(x,y) ?? Check(y,x);

        BeamStock? Check(Vector u,Vector v)
        {
            double x0=points.Min(u.Dot), x1=points.Max(u.Dot), y0=points.Min(v.Dot), y1=points.Max(v.Dot);
            double w=x1-x0,h=y1-y0;
            if (!(w>Epsilon && h>Epsilon && length>Math.Max(w,h))) return null;
            var section=lines.Select(e=>(X:u.Dot(e.A)-(x0+x1)/2,Y:v.Dot(e.A)-(y0+y1)/2)).ToArray();
            bool Has(double x,double y) => section.Any(p=>Same(p.X,x) && Same(p.Y,y));
            double web=2*section.Min(p=>Math.Abs(p.X));
            double inner=section.Where(p=>Same(Math.Abs(p.X),w/2)).Select(p=>Math.Abs(p.Y)).DefaultIfEmpty(0).Min();
            double flange=h/2-inner;
            double radius=inner-section.Min(p=>Math.Abs(p.Y));
            if (!(web>Epsilon && web+2*radius<w-Epsilon && flange>Epsilon && inner>radius+Epsilon)) return null;
            var required=new[]{(w/2,h/2),(w/2,inner),(web/2+radius,inner),(web/2,inner-radius)};
            foreach (var (a,b) in required)
                if (!Has(a,b) || !Has(a,-b) || !Has(-a,b) || !Has(-a,-b)) return null;
            if (section.Any(p=>!required.Any(t=>Same(Math.Abs(p.X),t.Item1) && Same(Math.Abs(p.Y),t.Item2)))) return null;
            double area=2*w*flange+2*inner*web+(4-Math.PI)*radius*radius;
            if (Math.Abs(area-left)>Math.Max(Epsilon,area*1e-6)) return null;
            return new BeamStock(length,w,h,web,flange,radius,area,oblique);
        }
    }
}

internal sealed partial class KompasAssembly
{
    private BeamStock? MeasureBeam(ComDispatch body,ComponentRow solid,ComponentRow part,
        StockFields owner,bool single,CancellationToken token)
    {
        string? key=null;
        // Only identical, unmachined occurrences of the same saved component.
        // Recheck the live volume, mass, bounds and model update stamp even
        // within one traversal. Never cache a failed or inferred measurement.
        if (single && part.Occurrence.HasValue && !part.AssemblyMachining && part.FileTime!=default &&
            part.Stamp!=0 && solid.BodyId!=0 && solid.Amount.M3.HasValue && solid.Amount.Kg.HasValue &&
            BodyBounds(body) is { } bounds && bounds.X>0 && bounds.Y>0 && bounds.Z>0)
        {
            key=FormattableString.Invariant($"{part.Stamp}/{part.FileTime.Ticks}/{solid.BodyId}/{solid.Amount.M3:R}/{solid.Amount.Kg:R}/{bounds.X:R}/{bounds.Y:R}/{bounds.Z:R}/")+
                part.SourceKey+"\0"+part.Occurrence.Value.LeftHanded+"\0"+solid.Material;
            if (owner.Beams.TryGetValue(key,out var existing)) return existing;
        }
        var beam=ReadBeam(body,solid.Amount.M3,token);
        if (key!=null && beam!=null) owner.Beams.Add(key,beam);
        return beam;
    }

    private BeamStock? ReadBeam(ComDispatch body,double? volume,CancellationToken token)
    {
        try
        {
            using var solid=As(body,"IFeature7");
            var planes=new List<BeamStock.Face>();
            foreach (var item in Objects(solid.Get<object>("ModelObjects",6)))
            {
                token.ThrowIfCancellationRequested();
                using var face=As(item,"IFace");
                if (!face.GetBool("IsPlanar")) continue;
                using var surface=face.RequireObject("MathSurface");
                var m=Matrix(surface);
                var plane=new BeamStock.Face(new BeamStock.Vector(m[8],m[9],m[10]),Convert.ToDouble(face.Call("GetArea",1)));
                foreach (var entity in Objects(face.Get<object>("LimitingEdges")))
                {
                    using var edge=As(entity,"IEdge");
                    if (!edge.GetBool("IsStraight")) continue;
                    // Use the trimmed topological vertices, not the limits of
                    // the underlying unbounded line of a mirrored insertion.
                    BeamStock.Vector Point(bool first)
                    {
                        using var x=new ComDispatch.OutDouble();
                        using var y=new ComDispatch.OutDouble();
                        using var z=new ComDispatch.OutDouble();
                        if (!Convert.ToBoolean(edge.Call("GetPoint",first,x,y,z)))
                            throw new UserInputException("Не определена точка ребра двутавра.");
                        return new BeamStock.Vector(x.Value,y.Value,z.Value);
                    }
                    plane.Edges.Add((Point(true),Point(false)));
                }
                planes.Add(plane);
            }
            return BeamStock.Measure(planes,volume);
        }
        catch (Exception ex) when (ex is UserInputException or InvalidCastException ||
            ex is COMException && !AssemblyUnavailableException.Shared(ex)) { return null; }
    }
}
