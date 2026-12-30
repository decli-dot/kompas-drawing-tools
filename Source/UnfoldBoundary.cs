using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasDrawingTools;

// A projection can include a rear edge as well as the front one, or round
// a trimmed arc to a semicircle. Use the analytic edges of ONE planar skin.
// A shared straight edge separates two coplanar faces and is not a cut.
internal sealed partial class UnfoldBoundary
{
    internal readonly SolidProfile Profile=new();
    private readonly Dictionary<((long,long),(long,long)),(int Face,(double,double) A,(double,double) B)> lines=new();
    private readonly List<double[]> rear=new();
    private int face;
    private double area, offset;
    private static UserInputException Invalid() =>
        new("Не удалось подтвердить единый контур по лицевой стороне развёрнутого тела.");

    internal void BeginFace(double size,double z)
    {
        if (!(size>0) || face!=0 && Math.Abs(offset-z)>1e-5) throw Invalid();
        if (face==0) offset=z;
        face++;
        area+=size;
    }

    internal void Line((double X,double Y) a,(double X,double Y) b)
    {
        static (long,long) Key((double X,double Y) p) =>
            (checked((long)Math.Round(p.X*1e5)),checked((long)Math.Round(p.Y*1e5)));
        var start=Key(a);
        var end=Key(b);
        if (start==end) throw Invalid();
        var key=start.CompareTo(end)<0 ? (start,end) : (end,start);
        if (!lines.TryGetValue(key,out var previous)) lines.Add(key,(face,a,b));
        else if (previous.Face==0 || previous.Face==face) throw Invalid();
        else lines[key]=default;
    }

    internal void RearLine((double X,double Y) a,(double X,double Y) b) =>
        rear.Add(new[]{a.X,a.Y,b.X,b.Y});

    private void AddBoundaryLines()
    {
        foreach (var line in lines.Values)
            if (line.Face!=0) Profile.Line(line.A,line.B);
    }

    internal CuttingDxf Outline(CuttingDxf view)
    {
        if (view.HasChamferLines || view.HasBranches || view.HasFreeformSplines) throw Invalid();
        AddBoundaryLines();
        var result=Profile.Flat;
        // Never discard a projected hole or slot. The only extra stroke we
        // accept is an isolated straight edge proven to be on the other skin.
        var edges=result.Geometry.ToList();
        foreach (var cut in view.Geometry.Where(c=>c.Style==CuttingDxf.Cut))
        {
            var p=cut.Points;
            int match=edges.FindIndex(e=>e.Kind==cut.Kind && SameEdge(cut.Kind,p,e.Points));
            if (match>=0) edges.RemoveAt(match);
            else if (cut.Kind!="LINE" || !view.OpenEnd(p[0],p[1]) || !view.OpenEnd(p[2],p[3]) ||
                !rear.Any(q=>SameEdge("LINE",p,q))) throw Invalid();
        }
        if (edges.Count!=0) throw Invalid();
        foreach (var axis in view.Geometry.Where(c=>c.Style==CuttingDxf.Fold))
        {
            var p=axis.Points;
            result.Bend(p[0],p[1],p[2],p[3]);
        }
        return result;
    }

    private static bool SameEdge(string kind,double[] p,double[] q)
    {
        // Only compare a projected edge to its analytic counterpart. This
        // tolerance never joins endpoints in the output contour.
        bool Pair(int i,int j) => Math.Abs(p[i]-q[j])<.0001 && Math.Abs(p[i+1]-q[j+1])<.0001;
        if (kind=="LINE") return Pair(0,0) && Pair(2,2) || Pair(0,2) && Pair(2,0);
        if (!Pair(0,0) || Math.Abs(p[2]-q[2])>=.0001) return false;
        bool Angle(int k) => Math.Abs(Math.IEEERemainder(p[k]-q[k],360))*Math.PI/180*p[2]<.0001;
        return kind=="CIRCLE" || kind=="ARC" && Angle(3) && Angle(4);
    }

    internal void Verify(CuttingDxf flat, List<FlatArea.Loop>? loops=null)
    {
        loops ??= new List<FlatArea.Loop>();
        if (face==0 || FlatArea.Measure(flat,loops) is not double measured ||
            loops.Count(r=>!r.Hole)!=1 || !(Math.Abs(measured*1e6-area)<=Math.Max(.01,area*1e-6)))
            throw Invalid();
    }
}
