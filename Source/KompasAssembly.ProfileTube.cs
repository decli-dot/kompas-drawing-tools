using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace KompasDrawingTools;

// A complete tube end has two loops. Its adjacent planes are the four
// outer walls and the four inner walls, irrespective of assembly placement.
internal sealed class ProfileTubeEnd
{
    private readonly double[] plane;
    private readonly double area;
    internal readonly List<double[]> Walls = new();
    internal readonly List<double> Corners = new();
    internal ProfileTubeEnd(double[] plane,double area) => (this.plane,this.area)=(plane,area);

    private const double Mm = .001;
    private static double Dot(double[] a,double[] b,int offset=8) =>
        a[8]*b[offset]+a[9]*b[offset+1]+a[10]*b[offset+2];

    // The two sets of four parallel faces must have the nominal wall
    // thickness on BOTH sides. A hole or local bevel is not an end cut.
    private double[]? Offsets(double[] direction,double wall)
    {
        var d=Walls.Where(p=>Math.Abs(Dot(direction,p))>1-1e-10)
            .Select(p=>Dot(direction,p,12)).OrderBy(v=>v).ToArray();
        return d.Length==4 && Math.Abs(d[1]-d[0]-wall)<Mm && Math.Abs(d[3]-d[2]-wall)<Mm ? d : null;
    }

    private (double Outer,double Inner)? Radii()
    {
        if (Corners.Count==0) return (0,0);
        if (Corners.Count!=4 && Corners.Count!=8) return null;
        var r=Corners.OrderBy(x=>x).ToArray();
        if (r[0]<=0 || r[3]-r[0]>=Mm || r.Last()-r[r.Length-4]>=Mm) return null;
        return (r.Last(),r.Length==8 ? r[0] : 0);
    }

    internal static (double? Length,bool Oblique) Measure(ProductMaterial spec,IReadOnlyList<ProfileTubeEnd> ends)
    {
        // A mitred end warrants a warning on its own. An oblique length
        // requires two complete sections on the same walls.
        bool oblique=false;
        for (int i=0;i<ends.Count;i++)
        {
            var result=ends[i].MeasureTo(spec,ends.Count==2 ? ends[1-i] : null);
            if (result.Length.HasValue) return result;
            oblique |= result.Oblique;
        }
        return (null,oblique);
    }

    // Use this key only when there is no extra machined surface. The two
    // ends have to bound the same straight extrusion and account for all
    // eight flat strips, every quarter cylinder and the complete body volume.
    internal static string? StraightKey(ProductMaterial spec,IReadOnlyList<ProfileTubeEnd> ends,
        List<double> walls,List<(double Radius,double Area)> corners,double? m3)
    {
        if (spec.ProfileSection is not { } size || spec.WallThickness is not double t ||
            ends.Count!=2 || walls.Count!=8 || m3 is not (>0 and <double.PositiveInfinity) ||
            Measure(spec,ends) is not { Length:double length, Oblique:false } ||
            ends[0].Radii() is not { } r || ends.Any(e=>e.Corners.Count!=corners.Count ||
                e.Walls.Any(w=>Math.Abs(Dot(w,e.plane))>1e-9))) return null;
        static bool Near(double x,double y) => x>0 && y>0 && Math.Abs(x-y)<=Math.Max(1e-6,y*1e-8);
        double w=Math.Max(size.Width,size.Height),h=Math.Min(size.Width,size.Height);
        double section=2*t*(w+h-2*t)-(4-Math.PI)*(r.Outer*r.Outer-r.Inner*r.Inner);
        if (ends.Any(e=>!Near(e.area,section)) || !Near(m3.Value*1e9,section*length)) return null;
        var strips=new[]{w-2*r.Outer,h-2*r.Outer,w-2*(r.Inner+t),h-2*(r.Inner+t)};
        var expected=strips.Concat(strips).OrderBy(a=>a).Select(a=>a*length);
        if (!walls.OrderBy(a=>a).Zip(expected,Near).All(ok=>ok)) return null;
        var radii=ends[0].Corners.OrderBy(s=>s).ToArray();
        int i=0;
        foreach (var (radius,area) in corners.OrderBy(c=>c.Radius))
            if (!Near(radius,radii[i++]) || !Near(area,Math.PI*radius*length/2)) return null;
        return FormattableString.Invariant($"profile/{w:F5}/{h:F5}/{t:F5}/{r.Outer:F5}/{r.Inner:F5}/{length:F5}");
    }

    internal double? NormalArea(ProductMaterial spec) => Section(spec)?.Area;

    private (double[] U,double[] V,double[] X,double[] Y,(double Outer,double Inner) Radii,double Area)? Section(ProductMaterial spec)
    {
        if (spec.ProfileSection is not { } size || spec.WallThickness is not double wall || Walls.Count!=8)
            return default;
        var u=Walls[0];
        var v=Walls.FirstOrDefault(p=>Math.Abs(Dot(u,p))<1e-8);
        if (v==null || Offsets(u,wall) is not { } x || Offsets(v,wall) is not { } y ||
            Radii() is not { } r) return default;
        double width=x[3]-x[0], height=y[3]-y[0];
        bool Fits(double w,double h)=>Math.Abs(width-w)<Mm && Math.Abs(height-h)<Mm;
        if ((!Fits(size.Width,size.Height) && !Fits(size.Height,size.Width)) ||
            2*r.Outer>Math.Min(width,height) || 2*r.Inner>Math.Min(width,height)-2*wall) return default;
        return (u,v,x,y,r,2*wall*(width+height-2*wall)-(4-Math.PI)*(r.Outer*r.Outer-r.Inner*r.Inner));
    }

    internal double[]? SquareCenter(ProductMaterial spec)
    {
        if (Section(spec) is not { } s || Math.Abs(area-s.Area)>Math.Max(Mm,s.Area*1e-5) ||
            Math.Abs(Dot(s.U,plane))>1e-8 || Math.Abs(Dot(s.V,plane))>1e-8) return null;
        double x=(s.X[0]+s.X[3])/2,y=(s.Y[0]+s.Y[3])/2,z=Dot(plane,plane,12);
        return Enumerable.Range(8,3).Select(i=>x*s.U[i]+y*s.V[i]+z*plane[i]).ToArray();
    }

    // A fork leaves two or more separate lands at the very end. Require
    // a complete square section at the other end and an independent full
    // stock envelope. Do not infer length from one plane or the caption.
    internal double? SplitLength(ProductMaterial spec,(double X,double Y,double Z) bounds,
        IReadOnlyList<ProfileTubeEnd> lands)
    {
        if (SquareCenter(spec)==null || spec.AxialMillimeters(bounds.X,bounds.Y,bounds.Z) is not double length)
            return null;
        var extents=new[]{bounds.X,bounds.Y,bounds.Z};
        if (!Enumerable.Range(0,3).Any(i=>Math.Abs(plane[8+i])>1-1e-10 && Math.Abs(extents[i]-length)<Mm))
            return null;
        double origin=Dot(plane,plane,12);
        var opposite=lands.Where(e=>Math.Abs(Dot(plane,e.plane))>1-1e-10 &&
            Math.Abs(Math.Abs(Dot(plane,e.plane,12)-origin)-length)<Mm).ToArray();
        double rest=opposite.Sum(e=>e.area);
        return opposite.Length>=2 && rest>Mm && rest<area-Mm ? length : null;
    }

    private (double? Length,bool Oblique) MeasureTo(ProductMaterial spec,ProfileTubeEnd? other)
    {
        if (Section(spec) is not { } s || spec.WallThickness is not double wall) return default;
        var (u,v,x,y,r,section)=s;
        double width=x[3]-x[0],height=y[3]-y[0];
        // Coordinates along the cross product of the two wall normals.
        double Axis(double[] m,int i) => (u[9]*v[10]-u[10]*v[9])*m[i] +
            (u[10]*v[8]-u[8]*v[10])*m[i+1] + (u[8]*v[9]-u[9]*v[8])*m[i+2];
        // Extremum of a tilted plane over the rounded outer rectangle.
        // Using its sharp bounding corners would overstate a compound cut.
        double Reach(double a,double b) => Math.Abs(a)*(width/2-r.Outer) +
            Math.Abs(b)*(height/2-r.Outer)+r.Outer*Math.Sqrt(a*a+b*b);
        (double Z,double A,double B)? Cut(ProfileTubeEnd e)
        {
            var p=e.plane;
            double n=Axis(p,8);
            if (Math.Abs(n)<1e-8 || Math.Abs(Math.Abs(n)*e.area-section)>Math.Max(Mm,section*1e-5)) return null;
            double a=Dot(u,p)/n, b=Dot(v,p)/n;
            double z=Axis(p,12)+a*(Dot(u,p,12)-(x[0]+x[3])/2)+b*(Dot(v,p,12)-(y[0]+y[3])/2);
            return (z,a,b);
        }
        if (Cut(this) is not { } left) return default;
        double low=Reach(left.A,left.B);
        bool slant=2*low>Mm;
        if (other==null || other.Walls.Count!=8 || other.Radii() is not { } radii ||
            Math.Abs(r.Outer-radii.Outer)>=Mm || Math.Abs(r.Inner-radii.Inner)>=Mm) return (null,slant);

        bool SameWalls(double[] direction,double[] d) => other.Offsets(direction,wall) is { } b &&
            d.Zip(b,(s,t)=>Math.Abs(s-t)<Mm).All(ok=>ok);
        if (!SameWalls(u,x) || !SameWalls(v,y) || Cut(other) is not { } right) return (null,slant);
        double span=Math.Abs(right.Z-left.Z);
        if (!(span>Reach(left.A-right.A,left.B-right.B))) return (null,slant);
        double high=Reach(right.A,right.B);
        return (span+low+high,slant || 2*high>Mm);
    }
}

internal sealed partial class KompasAssembly
{
    // Offsets only use the normal and one point on each of the
    // eight adjacent planes. No in-plane projection is performed here.
    private static double[] WallPlane(ComDispatch face)
    {
        if (PlaneNormal(face) is { } n)
        {
            try
            {
                using var x=new ComDispatch.OutDouble();
                using var y=new ComDispatch.OutDouble();
                using var z=new ComDispatch.OutDouble();
                if (Convert.ToBoolean(face.Call("GetPoint", .5, .5, x, y, z)) &&
                    Math.Abs(x.Value)+Math.Abs(y.Value)+Math.Abs(z.Value)<double.PositiveInfinity)
                    return new double[] {0,0,0,0, 0,0,0,0, n.X,n.Y,n.Z,0, x.Value,y.Value,z.Value,1};
            }
            catch (COMException ex) when (!AssemblyUnavailableException.Shared(ex)) { }
            catch (InvalidCastException) { }
        }
        return FacePlacement(face);
    }

    private ProfileTubeEnd ReadProfileEnd(ComDispatch face)
    {
        using var surface=face.RequireObject("MathSurface");
        var end=new ProfileTubeEnd(Matrix(surface),Convert.ToDouble(face.Call("GetArea",1)));
        foreach (var obj in face.GetObjects("ConnectedFaces"))
        {
            using var side=As(obj,"IFace");
            if (side.GetBool("IsPlanar"))
            {
                end.Walls.Add(WallPlane(side));
            }
            else if (side.GetBool("IsCylinder")) end.Corners.Add(side.Get<double>("Radius"));
            else { end.Walls.Clear(); break; }
        }
        return end;
    }

    private string? StraightProfileKey(ComDispatch body,ProductMaterial spec,CancellationToken token)
    {
        using var feature=As(body,"IFeature7","ModelObjects");
        var ends=new List<ProfileTubeEnd>();
        var walls=new List<double>();
        var corners=new List<(double,double)>();
        foreach (var item in feature.GetObjects("ModelObjects",6))
        {
            token.ThrowIfCancellationRequested();
            using var face=As(item,"IFace");
            int loops=face.GetObjects("Loops").Count();
            bool planar=face.GetBool("IsPlanar");
            if (loops==2 && planar) ends.Add(ReadProfileEnd(face));
            else if (loops!=1) return null;
            else if (planar) walls.Add(Convert.ToDouble(face.Call("GetArea",1)));
            else if (face.GetBool("IsCylinder"))
                corners.Add((face.Get<double>("Radius"),Convert.ToDouble(face.Call("GetArea",1))));
            else return null;
        }
        return ProfileTubeEnd.StraightKey(spec,ends,walls,corners,ReadAmount(body).M3);
    }

    private (double? Length,bool Oblique) StockProfileCut(ComDispatch part,ComDispatch body,
        ComponentRow owner,ComponentRow solid,ComponentRow target,ProductMaterial spec,
        (double X,double Y,double Z)? bounds,StockFields fields,CancellationToken token)
    {
        var pass=fields.Current;
        bool detail=owner.Kind==ComponentKind.Part;
        if (pass?.Clean!=true || bounds is not { } box || target.Spec!=spec ||
            (detail ? target!=owner : !solid.CreatedByEasySteel))
            return MeasureProfileTube(body,spec,token,bounds,target);

        var identity=detail ? default : SteelBodyIdentity(part,body,solid,fields,box);
        string? key=identity.Key;
        string? profile=detail || key!=null
            ? pass.ProfileIdentity(owner,solid,owner.Occurrence?.LeftHanded ?? identity.Left,box) : null;
        var saved=pass.ReuseBody(fields.Previous,key,profile);
        if (saved is { Beam:null })
        {
            target.TubeAreaMm2=saved.Area;
            return (saved.Length,saved.Oblique);
        }

        var cut=MeasureProfileTube(body,spec,token,box,target);
        if ((key!=null || profile!=null) && cut.Length is double span && target.TubeAreaMm2 is double area)
            pass.RememberBody(key,new ComponentInspections.BodyMeasure(span,cut.Oblique,area),profile);
        return cut;
    }

    private (double? Length,bool Oblique) MeasureProfileTube(ComDispatch solid,ProductMaterial spec,
        CancellationToken token,(double X,double Y,double Z)? bounds=null,ComponentRow? row=null)
    {
        try
        {
            using var feature=As(solid,"IFeature7","ModelObjects");
            var ends=new List<ProfileTubeEnd>();
            foreach (var item in feature.GetObjects("ModelObjects",6))
            {
                token.ThrowIfCancellationRequested();
                using var face=As(item,"IFace");
                if (!face.GetBool("IsPlanar") || face.GetObjects("Loops").Count()!=2) continue;
                var end=ReadProfileEnd(face);
                if (end.Walls.Count==8) ends.Add(end);
            }
            var cut=ProfileTubeEnd.Measure(spec,ends);
            if (cut.Length.HasValue)
            {
                if (row!=null) row.TubeAreaMm2=ends[0].NormalArea(spec);
                return cut;
            }
            if (cut.Oblique || bounds is not { } box || ends.Count!=1 ||
                spec.AxialMillimeters(box.X,box.Y,box.Z)==null) return cut;

            // Do not query every wall's placement and area for ordinary cuts.
            var lands=new List<ProfileTubeEnd>();
            foreach (var item in feature.GetObjects("ModelObjects",6))
            {
                token.ThrowIfCancellationRequested();
                using var face=As(item,"IFace");
                if (!face.GetBool("IsPlanar") || face.GetObjects("Loops").Count()!=1) continue;
                using var surface=face.RequireObject("MathSurface");
                lands.Add(new ProfileTubeEnd(Matrix(surface),Convert.ToDouble(face.Call("GetArea",1))));
            }
            if (ends[0].SplitLength(spec,box,lands) is not double span) return cut;
            if (row!=null) row.TubeAreaMm2=ends[0].NormalArea(spec);
            return (span,false);
        }
        catch (COMException ex) when (!AssemblyUnavailableException.Shared(ex)) { return default; }
        catch (Exception ex) when (ex is InvalidCastException or UserInputException) { return default; }
    }
}
