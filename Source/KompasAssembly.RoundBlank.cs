using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    // KOMPAS returns trimmed cylinders and cones with two complete circular
    // boundary edges. Reject partial arcs, seams and oblique axes.
    private RoundBlank? ReadRoundBlank(ComDispatch solid, PlateBlank.Plane main,
        List<PlateBlank.Plane> planes, double? m3)
    {
        if (planes.Any(p=>main.Alignment(p)<1-1e-8)) return null;
        var walls=new List<RoundBlank.Wall>();
        foreach (var item in Objects(solid.Get<object>("ModelObjects",6)))
        {
            using var face=As(item,"IFace");
            if (face.GetBool("IsPlanar")) continue;
            bool cone=face.GetBool("IsCone");
            if (!cone && !face.GetBool("IsCylinder")) return null;
            var ends=new List<(double X,double Y,double Z,double R)>();
            foreach (var value in Objects(face.Get<object>("LimitingEdges")))
            {
                using var edge=As(value,"IEdge");
                if (!edge.GetBool("IsCircle")) return null;
                using var curve=edge.RequireObject("MathCurve");
                var c=ProjectPoint(curve,main,"GetCentre");
                double lo=curve.Get<double>("ParamMin"), hi=curve.Get<double>("ParamMax");
                var p=ProjectPoint(curve,main,"GetPoint",lo);
                var q=ProjectPoint(curve,main,"GetPoint",lo+(hi-lo)*.25);
                double radius=curve.Get<double>("Radius");
                if (Math.Abs(p.Z-c.Z)>.00001 || Math.Abs(q.Z-c.Z)>.00001 ||
                    Math.Abs(Convert.ToDouble(edge.Call("GetLength",1))-2*Math.PI*radius)>.00001) return null;
                ends.Add((c.X,c.Y,Math.Round(c.Z,6),radius));
            }
            if (ends.Count!=2) return null;
            var a=ends[0]; var b=ends[1];
            var wall=new RoundBlank.Wall(a.X,a.Y,a.Z,a.R,b.Z,b.R);
            if (Math.Abs(a.X-b.X)>.00001 || Math.Abs(a.Y-b.Y)>.00001 || wall.Cone!=cone ||
                Math.Abs(Convert.ToDouble(face.Call("GetArea",1))-wall.Area)>Math.Max(.00001,wall.Area*1e-7))
                return null;
            walls.Add(wall);
        }
        return RoundBlank.Analyze(walls,planes.Select(p=>Math.Round(main.Offset(p),6)).ToArray(),m3);
    }
}
