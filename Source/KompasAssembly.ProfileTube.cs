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
        // One complete mitred end warrants a warning. Length requires two
        // verified ends on the same walls, even if the caption looks plausible.
        bool oblique=false;
        for (int i=0;i<ends.Count;i++)
        {
            var result=ends[i].MeasureTo(spec,ends.Count==2 ? ends[1-i] : null);
            if (result.Length.HasValue) return result;
            oblique |= result.Oblique;
        }
        return (null,oblique);
    }

    private (double? Length,bool Oblique) MeasureTo(ProductMaterial spec,ProfileTubeEnd? other)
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
        // Coordinates along the cross product of the two wall normals.
        double Axis(double[] m,int i) => (u[9]*v[10]-u[10]*v[9])*m[i] +
            (u[10]*v[8]-u[8]*v[10])*m[i+1] + (u[8]*v[9]-u[9]*v[8])*m[i+2];
        double section=2*wall*(width+height-2*wall)-(4-Math.PI)*(r.Outer*r.Outer-r.Inner*r.Inner);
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
    private (double? Length,bool Oblique) MeasureProfileTube(ComDispatch solid,ProductMaterial spec,
        CancellationToken token)
    {
        try
        {
            using var feature=As(solid,"IFeature7");
            var ends=new List<ProfileTubeEnd>();
            foreach (var item in Objects(feature.Get<object>("ModelObjects",6)))
            {
                token.ThrowIfCancellationRequested();
                using var face=As(item,"IFace");
                if (!face.GetBool("IsPlanar") || Objects(face.Get<object>("Loops")).Count()!=2) continue;
                using var surface=face.RequireObject("MathSurface");
                var end=new ProfileTubeEnd(Matrix(surface),Convert.ToDouble(face.Call("GetArea",1)));
                foreach (var obj in Objects(face.Get<object>("ConnectedFaces")))
                {
                    using var side=As(obj,"IFace");
                    if (side.GetBool("IsPlanar"))
                    {
                        using var wall=side.RequireObject("MathSurface");
                        end.Walls.Add(Matrix(wall));
                    }
                    else if (side.GetBool("IsCylinder")) end.Corners.Add(side.Get<double>("Radius"));
                    else { end.Walls.Clear(); break; }
                }
                if (end.Walls.Count==8) ends.Add(end);
            }
            return ProfileTubeEnd.Measure(spec,ends);
        }
        catch (COMException ex) when (!AssemblyUnavailableException.Shared(ex)) { return default; }
        catch (Exception ex) when (ex is InvalidCastException or UserInputException) { return default; }
    }
}
