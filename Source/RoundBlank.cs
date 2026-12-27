using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasDrawingTools;

// Closed circular walls of a turned part in the coordinate frame of its end face.
// Every conical wall must join a cylinder at one end and a flat face at the other.
internal sealed class RoundBlank
{
    internal readonly struct Wall
    {
        internal readonly double X, Y, A, B, R, S;
        internal Wall(double x, double y, double z1, double r1, double z2, double r2)
        {
            X=x; Y=y;
            (A,R,B,S)=z1<z2 ? (z1,r1,z2,r2) : (z2,r2,z1,r1);
        }
        internal bool Cone => Math.Abs(R-S)>Eps;
        internal double Radius(double z) => R + (S-R)*(z-A)/(B-A);
        internal double Area => Math.PI*(R+S)*Math.Sqrt((B-A)*(B-A)+(S-R)*(S-R));
        internal double Volume(double a, double b)
        {
            double r=Radius(a), s=Radius(b);
            return Math.PI*(b-a)*(r*r+r*s+s*s)/3;
        }
        internal double Distance(Wall w) => Math.Sqrt((X-w.X)*(X-w.X)+(Y-w.Y)*(Y-w.Y));
    }

    private const double Eps=.00001;
    internal readonly double Depth, Diameter, Bore;
    internal readonly int Chamfers, Openings;
    internal readonly bool Stepped;
    internal readonly SolidProfile Profile;
    internal string Key => FormattableString.Invariant($"{Depth:F5}/{Stepped}/{Chamfers}/{Profile.Key}");
    internal ExportOptions Flag => Stepped ? ExportOptions.MaxThickness : ExportOptions.RemoveChamfers;
    internal string Option => Stepped ? "Макс. толщина" : "Убрать фаски";
    internal string Description => (Stepped ? "По максимальной толщине" : "По цилиндрическим стенкам") +
        " · " + SizeAndCuts;
    internal string SizeAndCuts => $"Ø{ProductMaterial.Mm(Diameter)} × {ProductMaterial.Mm(Depth)} мм · отверстий {Openings}" +
        (Chamfers!=0 ? $" · без фасок ({Chamfers})" : "");

    private RoundBlank(double depth, double diameter, double bore, int chamfers, int holes, bool stepped, SolidProfile profile) =>
        (Depth,Diameter,Bore,Chamfers,Openings,Stepped,Profile)=(depth,diameter,bore,chamfers,holes,stepped,profile);

    // Geometric limits for a stock choice, without an assumed allowance.
    internal string Limits => "По модели Ø"+ProductMaterial.Mm(Diameter)+" × "+ProductMaterial.Mm(Depth)+" мм"+
        (Bore>0 ? " · отверстие Ø"+ProductMaterial.Mm(Bore)+" мм" : " · без сквозного отверстия");

    // Slice at every change of radius. The sum of signed frusta must match
    // the original B-rep volume BEFORE any machining allowance is restored.
    internal static RoundBlank? Analyze(IReadOnlyList<Wall> walls, double[] planes, double? m3,
        bool allowPlain=false, double[]? planeAreas=null)
    {
        if (m3 is not > 0 || planes.Length < 2 || walls.Count == 0 || walls.Count > 512 ||
            planes.Any(z => !Finite(z)) || walls.Any(w => !Finite(w.X) || !Finite(w.Y) ||
                !Finite(w.A) || !Finite(w.B) || !Finite(w.R) || !Finite(w.S) ||
                w.B-w.A<=Eps || Math.Min(w.R,w.S)<=Eps)) return null;
        var levels=planes.Distinct().OrderBy(z=>z).ToArray();
        double depth=levels.Last()-levels.First();
        int cones=walls.Count(w=>w.Cone);
        if (depth<=Eps || (!allowPlain && cones==0 && levels.Length==2)) return null;
        var cuts=walls.SelectMany(w=>new[]{w.A,w.B}).Concat(levels).Distinct().OrderBy(z=>z).ToArray();
        if (cuts.First()!=levels.First() || cuts.Last()!=levels.Last()) return null;
        var axis=walls.OrderByDescending(w=>Math.Max(w.R,w.S)).First();
        double outer=0, bore=double.PositiveInfinity, volume=0;
        var holes=new List<Wall>();
        var layers=new List<(double A,double B,Wall Outside,Wall? Inside)>();
        for (int i=1;i<cuts.Length;i++)
        {
            double a=cuts[i-1], b=cuts[i];
            var active=walls.Where(w=>w.A<=a && w.B>=b).OrderByDescending(w=>w.Radius((a+b)/2)).ToList();
            if (active.Count==0 || b-a<=Eps) return null;
            var outside=active[0];
            if (outside.Distance(axis)>Eps || !ValidEnd(outside,true)) return null;
            volume+=outside.Volume(a,b);
            outer=Math.Max(outer,Math.Max(outside.Radius(a),outside.Radius(b)));
            if (allowPlain && planeAreas!=null && !AccountForGrooves(active,a,b)) return null;
            Wall? inside=null;
            for (int j=1;j<active.Count;j++)
            {
                var h=active[j];
                if (!ValidEnd(h,false) || h.Distance(axis)+h.Radius(a)>=outside.Radius(a)-Eps ||
                    h.Distance(axis)+h.Radius(b)>=outside.Radius(b)-Eps) return null;
                for (int k=1;k<j;k++)
                    if (active[k].Distance(h)<=Math.Max(active[k].Radius(a)+h.Radius(a),
                        active[k].Radius(b)+h.Radius(b))+Eps) return null;
                volume-=h.Volume(a,b);
                if (h.Distance(axis)<=Eps) inside=h;
                else if (!holes.Any(x=>x.Distance(h)<Eps)) holes.Add(h);
            }
            bore=Math.Min(bore,inside.HasValue ? Math.Min(inside.Value.Radius(a),inside.Value.Radius(b)) : 0);
            layers.Add((a,b,outside,inside));
        }
        if (!(volume>0 && Math.Abs(m3.Value*1e9-volume)<Math.Max(.0001,volume*1e-7))) return null;
        if (layers.Any(l=>l.Inside.HasValue)!=(bore>0)) return null; // blind centre pocket
        var profile=new SolidProfile();
        profile.Circle((axis.X,axis.Y),outer);
        if (bore>0) profile.Circle((axis.X,axis.Y),bore);
        var openings=new List<Wall>();
        foreach (var hole in holes)
        {
            var chain=walls.Where(w=>w.Distance(hole)<Eps && !w.Cone).ToArray();
            if (chain.Length==0) return null;
            double r=chain.Min(w=>w.R);
            double d=hole.Distance(axis);
            if (d-r<=bore+Eps || d+r>=outer-Eps || openings.Any(w=>w.Distance(hole)<=w.R+r+Eps)) return null;
            // A bolt hole through the thin rim is through only where that
            // rim exists. Do not turn a blind drilling into a piercing.
            foreach (var l in layers)
            {
                double mid=(l.A+l.B)/2;
                bool material=d<l.Outside.Radius(mid) && d>(l.Inside?.Radius(mid) ?? 0);
                if (material!=walls.Any(w=>w.Distance(hole)<Eps && w.A<=l.A && w.B>=l.B)) return null;
            }
            openings.Add(chain.OrderBy(w=>w.R).First());
            profile.Circle((hole.X,hole.Y),r);
        }
        if (!profile.Flat.Closed) return null;
        return new RoundBlank(depth,outer*2,bore*2,cones,openings.Count+(bore>0 ? 1 : 0),levels.Length>2,profile);

        // In a radial section each concentric pair after the outside bounds
        // an annular void. An unpaired innermost wall is the central bore.
        // Remove only confirmed blind grooves from the list of through cuts.
        bool AccountForGrooves(List<Wall> active, double a, double b)
        {
            var rings=active.Skip(1).Where(w=>w.Distance(axis)<=Eps).ToArray();
            for (int i=0;i+1<rings.Length;i+=2)
            {
                var high=rings[i];
                var low=rings[i+1];
                if (high.Cone || low.Cone || high.A!=low.A || high.B!=low.B ||
                    high.R<=low.R+Eps || (high.A==levels.First())==(high.B==levels.Last())) return false;
                double floor=high.A==levels.First() ? high.B : high.A;
                double area=Math.PI*(high.R*high.R-low.R*low.R);
                if (planeAreas==null || planeAreas.Length!=planes.Length ||
                    !Enumerable.Range(0,planes.Length).Any(k=>planes[k]==floor &&
                        Math.Abs(planeAreas[k]-area)<=Math.Max(.00001,area*1e-7))) return false;
                active.Remove(high);
                active.Remove(low);
                // Keep the entire groove clear of the bore, rim and bolt holes,
                // including the ends of any chamfer in this slice.
                foreach (var w in active)
                {
                    double d=w.Distance(axis);
                    double min=Math.Min(w.Radius(a),w.Radius(b)), max=Math.Max(w.Radius(a),w.Radius(b));
                    if (d<=Eps ? min<=high.R+Eps && max>=low.R-Eps :
                        d-max<=high.R+Eps && d+max>=low.R-Eps) return false;
                }
                volume-=high.Volume(a,b)-low.Volume(a,b);
            }
            return true;
        }

        bool ValidEnd(Wall w, bool external)
        {
            if (!w.Cone) return true;
            // Limit the automatic interpretation to 45° edge breaks. The
            // smaller external or larger internal end must open on a plane.
            if (Math.Abs(Math.Abs(w.S-w.R)-(w.B-w.A))>Eps) return false;
            bool low=(w.R<w.S)==external;
            return levels.Contains(low ? w.A : w.B) && walls.Any(c=>!c.Cone && c.Distance(w)<Eps &&
                (low ? c.A==w.B && Math.Abs(c.R-w.S)<Eps : c.B==w.A && Math.Abs(c.S-w.R)<Eps));
        }
        static bool Finite(double x) => Math.Abs(x)<double.PositiveInfinity;
    }
}
