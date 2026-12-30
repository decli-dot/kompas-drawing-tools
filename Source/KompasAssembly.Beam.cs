using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace KompasDrawingTools;

// Verify rolled I, L and U sections against the longitudinal edges, both
// end faces and the solid volume. A stock name or bounding box is not enough.
internal sealed class BeamStock
{
    internal readonly BlankKind Kind;
    internal readonly double Length, Width, Height, Web, Flange, Radius, Toe, Area;
    internal readonly bool Oblique;
    internal string Section => $"{ProductMaterial.Mm(Height)} × {ProductMaterial.Mm(Width)} × " +
        ProductMaterial.Mm(Web)+(Kind==BlankKind.Angle ? "" : " × "+ProductMaterial.Mm(Flange))+" мм";
    internal string Key => FormattableString.Invariant($"{Kind}/{Height:F4}/{Width:F4}/{Web:F4}/{Flange:F4}/{Radius:F4}/{Toe:F4}");

    private BeamStock(double length,double width,double height,double web,double flange,double radius,double area,
        bool oblique,BlankKind kind=BlankKind.Beam,double toe=0)
    {
        Kind=kind;
        Toe=toe;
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

    internal static BeamStock? Measure(IReadOnlyList<Face> faces,double? m3,BlankKind kind=BlankKind.Beam)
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
        // An internal window has its own transverse planes. Separate them
        // from both (possibly oblique) end cuts using the common interval of
        // longitudinal edges. Both end sections must still be complete.
        double commonStart=lines.Max(e=>Math.Min(axis.Dot(e.A),axis.Dot(e.B)));
        double commonEnd=lines.Min(e=>Math.Max(axis.Dot(e.A),axis.Dot(e.B)));
        double left=0, right=0;
        bool oblique=false;
        foreach (var face in faces)
        {
            double cos=Math.Abs(face.Normal.Dot(axis));
            if (cos<1e-8) continue;
            if (face.Edges.Count==0 || !(face.Area>0) || !(cos<=1+1e-8)) return null;
            var ends=face.Edges.SelectMany(e=>new[]{axis.Dot(e.A),axis.Dot(e.B)}).ToArray();
            double start=ends.Min(),stop=ends.Max();
            if (start>commonStart+Epsilon && stop<commonEnd-Epsilon && stop-start<Epsilon) continue;
            if (stop<(high+low)/2) left+=face.Area*cos;
            else if (start>(high+low)/2) right+=face.Area*cos;
            else return null;
            oblique|=stop-start>Epsilon;
        }
        if (!(left>0) || !Same(left,right) || m3.Value*1e9>length*left*(1+1e-6)) return null;

        // A flange or web normal supplies the transverse axis even for a
        // rotated occurrence. Check both orientations, including wide beams.
        var normal=faces.FirstOrDefault(f=>Math.Abs(f.Normal.Dot(axis))<1e-8 &&
            f.Edges.Any(e=>e.B.Minus(e.A).Size>length*.65));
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
            if (kind!=BlankKind.Beam) return OpenSection(kind,section,w,h,length,left,oblique);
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

    // Verify all corners of an L or U section. The inside root adds
    // material and the two rounded toes remove it. The independent area
    // of each end must account for both, even after drilling the web.
    private static BeamStock? OpenSection(BlankKind kind,(double X,double Y)[] points,
        double w,double h,double length,double endArea,bool oblique)
    {
        bool channel=kind==BlankKind.Channel;
        if (!channel && kind!=BlankKind.Angle || !channel && w>h+Epsilon) return null;
        foreach (int sx in new[]{-1,1})
        foreach (int sy in new[]{-1,1})
        {
            var p=points.Select(t=>(X:w/2+sx*t.X,Y:h/2+sy*t.Y)).ToArray();
            bool Has(double x,double y) => p.Any(t=>Same(t.X,x) && Same(t.Y,y));
            if (!Has(0,0) || !Has(w,0) || !Has(0,h) || Has(w,h)!=channel) continue;
            var inside=p.Where(t=>t.X>Epsilon && t.X<w-Epsilon && t.Y>Epsilon && t.Y<h-Epsilon).ToArray();
            if (inside.Length==0) continue;
            double web=inside.Min(t=>t.X),flange=inside.Min(t=>t.Y);
            if (!channel && !Same(web,flange)) continue;
            double root=inside.Where(t=>Same(t.X,web)).Min(t=>t.Y)-flange;
            double lip=p.Where(t=>Same(t.X,w) && t.Y>Epsilon).Select(t=>t.Y).DefaultIfEmpty(0).Min();
            double toe=flange-lip;
            if (lip<=Epsilon || toe < -Epsilon || web+root>=w-toe-Epsilon ||
                (channel ? 2*(flange+root)>=h-Epsilon : flange+root>=h-toe-Epsilon)) continue;
            toe=Math.Max(0,toe);
            var required=new List<(double X,double Y)>
            {
                (0,0),(w,0),(w,lip),(w-toe,flange),(web+root,flange),(web,flange+root),(0,h)
            };
            if (channel)
                required.AddRange(new[]{(w,h),(w,h-lip),(w-toe,h-flange),(web+root,h-flange),(web,h-flange-root)});
            else required.AddRange(new[]{(web,h-toe),(web-toe,h)});
            if (required.Any(t=>!Has(t.X,t.Y)) ||
                p.Any(a=>!required.Any(b=>Same(a.X,b.X) && Same(a.Y,b.Y)))) continue;
            int count=channel ? 2 : 1;
            double area=h*web+count*(w-web)*flange+(1-Math.PI/4)*(count*root*root-2*toe*toe);
            if (Math.Abs(area-endArea)>Math.Max(Epsilon,area*1e-6)) continue;
            return new BeamStock(length,w,h,web,flange,root,area,oblique,kind,toe);
        }
        return null;
    }
}

internal sealed partial class KompasAssembly
{
    // An inserted profile may expose inertia but no usable B-rep. Match the
    // saved solid to this occurrence before accepting its section and length.
    private BeamStock? ConfirmBeam(AssemblyComposition data, ComponentRow row, ComDispatch material,
        double installed, CancellationToken token)
    {
        using var original = ActiveAssembly(token, data);
        using var docs = application.RequireObject("Documents");
        BeamStock? confirmed = null;
        bool SameVolume(double? volume) => volume is double value && installed > 0 &&
            Math.Abs(value - installed) <= installed * 1e-7;

        BeamStock? Measure(ComDispatch part, ComDispatch feature)
        {
            token.ThrowIfCancellationRequested();
            var solids = feature.GetById(2010, "ResultBodies");
            if (solids is Array { Length: not 1 }) return null;
            foreach (var entry in Objects(solids))
            {
                using var body = As(entry, "IBody7");
                if (!body.GetBool("IsSolid")) return null;
                var volume = ReadAmount(body).M3;
                using var keeper = As(part, "IPropertyKeeper");
                if (!SameVolume(volume) || ProductMaterial.UnpackFraction(ReadProperty(keeper, material)) !=
                    ProductMaterial.UnpackFraction(row.Material)) return null;
                return ReadBeam(body, volume, row.Spec.SectionKind, token);
            }
            return null;
        }

        // IEmbodiment.Part exposes even an inactive saved execution. Its manager
        // reports the document's active index, so verify the indexed execution
        // itself, its side, inertia and solid. Never switch the source editor.
        bool TryMeasure(ComDispatch versions)
        {
            try
            {
                using var execution = versions.RequireObject("Embodiment", row.Embodiment);
                if (row.Occurrence is not PartOccurrence occurrence ||
                    execution.GetBool("LeftHandedCS") != occurrence.LeftHanded ||
                    !SameVolume(ReadAmount(execution).M3)) return false;
                using var part = execution.RequireObject("Part");
                using var feature = As(part, "IFeature7");
                if (part.GetBool("LeftHandedCS") != occurrence.LeftHanded || !feature.GetBool("Valid") ||
                    feature.GetInt("ObjectError") != 0) return false;
                confirmed = Measure(part, feature);
                return confirmed != null;
            }
            catch (Exception ex) when (ex is InvalidCastException ||
                ex is COMException && !AssemblyUnavailableException.Shared(ex)) { return false; }
        }

        WithComponentModel(docs, original, row,
            (_, _, part, feature, _, _) => confirmed = Measure(part, feature),
            readingStock: true, tryReadBeam: TryMeasure, token: token);
        return confirmed;
    }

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
        var beam=ReadBeam(body,solid.Amount.M3,(single ? part : solid).Spec.SectionKind,token);
        if (key!=null && beam!=null) owner.Beams.Add(key,beam);
        return beam;
    }

    private BeamStock? ReadBeam(ComDispatch body,double? volume,BlankKind kind,CancellationToken token)
    {
        try
        {
            using var solid=As(body,"IFeature7","ModelObjects");
            var planes=new List<BeamStock.Face>();
            foreach (var item in solid.GetObjects("ModelObjects",6))
            {
                token.ThrowIfCancellationRequested();
                using var face=As(item,"IFace");
                if (!face.GetBool("IsPlanar")) continue;
                var normal=PlaneNormal(face);
                if (normal==null)
                {
                    var m=FacePlacement(face);
                    normal=(m[8],m[9],m[10]);
                }
                var (x,y,z)=normal.Value;
                var plane=new BeamStock.Face(new BeamStock.Vector(x,y,z),Convert.ToDouble(face.Call("GetArea",1)));
                foreach (var entity in face.GetObjects("LimitingEdges"))
                {
                    using var edge=As(entity,"IEdge");
                    if (!edge.GetBool("IsStraight")) continue;
                    // Use the trimmed topological vertices, not the limits of
                    // the underlying unbounded line of a mirrored insertion.
                    BeamStock.Vector Point(bool first)
                    {
                        var point=EdgePoint(edge,first);
                        return new BeamStock.Vector(point[0],point[1],point[2]);
                    }
                    plane.Edges.Add((Point(true),Point(false)));
                }
                planes.Add(plane);
            }
            return BeamStock.Measure(planes,volume,kind==BlankKind.Unknown ? BlankKind.Beam : kind);
        }
        catch (Exception ex) when (ex is UserInputException or InvalidCastException ||
            ex is COMException && !AssemblyUnavailableException.Shared(ex)) { return null; }
    }
}
