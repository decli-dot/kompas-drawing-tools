using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Curve = KompasDrawingTools.CuttingDxf.Curve;

namespace KompasDrawingTools;

internal sealed partial class UnfoldBoundary
{
    // When an edge is split at the bend, neither spline by itself spans the
    // gap. Require two complete, coincident skins before restoring any chain.
    internal static void RestoreChains(CuttingDxf view, UnfoldBoundary first, UnfoldBoundary second,
        double thickness, IReadOnlyList<Curve> projected, bool mirrored, CancellationToken token)
    {
        if (!(thickness > 0) || !(Math.Abs(Math.Abs(first.offset-second.offset)-thickness) < 1e-5) ||
            view.HasBranches || view.HasFreeformSplines || view.HasChamferLines || view.GapCount == 0)
            throw Invalid();

        var a=first.CompleteSkin();
        var b=second.CompleteSkin();
        var splines=a.Where(c=>c.Kind=="SPLINE").ToArray();
        if (splines.Length==0 || !Matches(a,b,token)) throw Invalid();

        var cuts=view.Geometry.Where(c=>c.Style==CuttingDxf.Cut).ToArray();
        var analytic=a.Where(c=>c.Kind!="SPLINE").ToArray();
        Curve[]? chosen=null;
        foreach (var map in Placements())
        {
            token.ThrowIfCancellationRequested();
            var moved=splines.Select(map).ToArray();
            if (!Matches(cuts,analytic.Select(map).ToArray(),token) ||
                !Matches(projected,moved,token,subset:true)) continue;
            if (chosen!=null) throw Invalid();
            chosen=moved;
        }
        if (chosen==null) throw Invalid();

        // Retain every projected cut and bend. Only native NURBS are added.
        foreach (var curve in chosen) view.Spline(curve.Points,curve.Weights,curve.Knots);
        first.Verify(view);
        second.Verify(view);

        IEnumerable<Func<Curve,Curve>> Placements()
        {
            yield return c=>c;
            if (!mirrored) yield break;
            if (projected.Count==0)
            {
                // A generated mirrored view can already include the Y reversal.
                yield return FlipY;
                yield break;
            }
            // A saved mirrored view may also reverse both axes. A projected
            // spline fixes the translation. Never infer placement from a box.
            var anchor=projected[0].Points;
            foreach (var spline in splines)
            {
                var p=spline.Points;
                if (p.Length!=anchor.Length) continue;
                double x=anchor[0]+p[0], y=anchor[1]+p[1];
                if (Enumerable.Range(0,p.Length).All(i=>
                    Math.Abs(anchor[i]+p[i]-(i%2==0 ? x : y))<1e-5))
                    yield return c=>c.Transform(180,x,y);
            }
        }
    }

    private IReadOnlyList<Curve> CompleteSkin()
    {
        AddBoundaryLines();
        var flat=Profile.Flat;
        var rings=new List<FlatArea.Loop>();
        Verify(flat,rings);
        // This recovery is for outer reliefs only. In particular it must not
        // silently add an independent slot or an unprojected internal loop.
        if (rings.Any(r=>r.Hole && r.Curves.Any(c=>c.Kind=="SPLINE"))) throw Invalid();
        return flat.Geometry;
    }

    private static Curve FlipY(Curve c)
    {
        var p=(double[])c.Points.Clone();
        if (c.Kind is "CIRCLE" or "ARC")
        {
            p[1]=-p[1];
            if (c.Kind=="ARC") (p[3],p[4])=(-p[4],-p[3]);
        }
        else for (int i=1;i<p.Length;i+=2) p[i]=-p[i];
        return new Curve(c.Kind,c.Style,p,c.Weights,c.Knots);
    }

    private static bool Matches(IReadOnlyList<Curve> expected, IReadOnlyList<Curve> available,
        CancellationToken token, bool subset=false)
    {
        if (!subset && expected.Count!=available.Count) return false;
        var used=new bool[available.Count];
        foreach (var curve in expected)
        {
            token.ThrowIfCancellationRequested();
            int match=-1;
            for (int i=0;i<available.Count;i++)
            {
                var other=available[i];
                if (curve.Kind!=other.Kind) continue;
                bool equal=curve.Kind=="SPLINE" ? SameSpline(curve,other) :
                    SameEdge(curve.Kind,curve.Points,other.Points);
                if (!equal) continue;
                if (match>=0 || used[i]) return false;
                match=i;
            }
            if (match<0) return false;
            used[match]=true;
        }
        return true;
    }

    // The two skins can use different knot vectors for the same physical
    // edge. Compare both sampled curves by arc length, including every vertex.
    private static bool SameSpline(Curve a,Curve b)
    {
        var p=a.Points;
        var q=b.Points;
        bool Near(int i,int j) => Math.Abs(p[i]-q[j])<1e-5 && Math.Abs(p[i+1]-q[j+1])<1e-5;
        bool reverse=Near(0,q.Length-2) && Near(p.Length-2,0);
        if (!reverse && !(Near(0,0) && Near(p.Length-2,q.Length-2))) return false;
        var left=SheetLayout.Sample(a).ToArray();
        var right=SheetLayout.Sample(b).ToArray();
        if (reverse) Array.Reverse(right);
        var u=Lengths(left);
        var v=Lengths(right);
        if (!(Math.Abs(u.Last()-v.Last())<.0001) || !(u.Last()>0 && v.Last()>0)) return false;
        return Close(left,u,right,v) && Close(right,v,left,u);

        static double[] Lengths((double X,double Y)[] path)
        {
            var dist=new double[path.Length];
            for (int i=1;i<path.Length;i++)
            {
                double x=path[i].X-path[i-1].X, y=path[i].Y-path[i-1].Y;
                dist[i]=dist[i-1]+Math.Sqrt(x*x+y*y);
            }
            return dist;
        }

        static bool Close((double X,double Y)[] path,double[] source,
            (double X,double Y)[] other,double[] target)
        {
            int j=1;
            double ratio=target.Last()/source.Last();
            for (int i=1;i<path.Length-1;i++)
            {
                double t=source[i]*ratio;
                while (j<target.Length-1 && target[j]<t) j++;
                double f=target[j]==target[j-1] ? 0 : (t-target[j-1])/(target[j]-target[j-1]);
                double x=other[j-1].X+f*(other[j].X-other[j-1].X)-path[i].X;
                double y=other[j-1].Y+f*(other[j].Y-other[j-1].Y)-path[i].Y;
                if (!(x*x+y*y<1e-8)) return false;
            }
            return true;
        }
    }
}
