using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    // Reflect the finished 1:1 projection before adding any labels. X is
    // reversed, so the lower end of each bend stays the lower end.
    internal static CuttingDxf PreferInward(CuttingDxf flat, ExportResult result)
    {
        var bends=result.Bends;
        int total=flat.Geometry.Count(c=>c.Style==CuttingDxf.Fold);
        if (total==0) return flat;
        if (total!=bends.Count)
        {
            result.Warnings.Add("Направление определено не для всех гибов. Сохранена исходная сторона.");
            return flat;
        }
        int inward=bends.Count(b=>b.Inward);
        bool turn=inward<total-inward;
        result.Notes.Add((turn ? "Развёртка перевёрнута" : "Исходная сторона развёртки") +
            $" · вовнутрь {Math.Max(inward,total-inward)} · наружу {Math.Min(inward,total-inward)}");
        if (!turn) return flat;
        var reverse=new CuttingDxf();
        int index=0;
        foreach (var c in flat.Geometry)
        {
            var p=c.Points;
            if (c.Style==CuttingDxf.Fold)
            {
                reverse.Bend(-p[0],p[1],-p[2],p[3]);
                bends[index]=bends[index].OtherSide(reverse.Geometry.Last().Points);
                index++;
            }
            else if (c.Style!=CuttingDxf.Cut && !c.Chamfer)
                throw new UserInputException("Сторону развёртки нужно выбрать до нанесения надписей.");
            else switch (c.Kind)
            {
                case "LINE": reverse.Line(-p[0],p[1],-p[2],p[3],c.Chamfer); break;
                case "CIRCLE": reverse.Circle(-p[0],p[1],p[2],c.Chamfer); break;
                case "ARC":
                    // Reflection reverses traversal, including arcs crossing 0°.
                    double Angle(double a) => ((180-a)%360+360)%360;
                    reverse.Arc(-p[0],p[1],p[2],Angle(p[4]),Angle(p[3]),false,c.Chamfer);
                    break;
                case "SPLINE":
                    var xy=(double[])p.Clone();
                    for (int i=0;i<xy.Length;i+=2) xy[i]=-xy[i];
                    reverse.Spline(xy,c.Weights,c.Knots,ellipseArea:-c.EllipseArea);
                    break;
                default: throw new UserInputException("Неизвестная кривая при выборе стороны развёртки.");
            }
        }
        if (!reverse.Closed) throw new UserInputException("Контур обратной стороны развёртки не замкнут.");
        return reverse;
    }

    // In label coordinates X crosses the fold and Y follows it. Clip each
    // edge to the width of the glyphs. Its Y interval, expanded by the label
    // height, gives the range of origins that would collide with that edge.
    internal static (double X,double Y,double Scale)? BendOrigin(CuttingDxf flat,double[] axis,
        IReadOnlyList<CuttingDxf.Curve> symbol)
    {
        double dx=axis[2]-axis[0],dy=axis[3]-axis[1];
        var (cos,sin)=BendBaseline(dx,dy);
        double length=Math.Sqrt(dx*dx+dy*dy);
        int k=(Math.Abs(dy)<1e-8 ? dx<0 : dy<0) ? 2 : 0;
        double x0=axis[k],y0=axis[k+1];
        double ux=(axis[2-k]-x0)/length,uy=(axis[3-k]-y0)/length;
        double sign=cos*uy-sin*ux;
        var px=new List<double>();
        var py=new List<double>();
        foreach (var c in symbol)
            for (int i=0;i<c.Points.Length;i+=2)
            {
                px.Add(c.Points[i]);
                py.Add(c.Points[i+1]*sign);
            }
        var obstacles=new List<(double X,double Y,double U,double V,bool Cut)>();
        foreach (var curve in flat.Geometry)
        {
            if (ReferenceEquals(curve.Points,axis)) continue;
            (double X,double Y)? last=null;
            foreach (var point in SheetLayout.Sample(curve))
            {
                double x=point.X-x0, y=point.Y-y0;
                double a=x*cos+y*sin, b=x*ux+y*uy;
                if (last is { } prev) obstacles.Add((prev.X,prev.Y,a,b,curve.Style==CuttingDxf.Cut));
                last=(a,b);
            }
        }
        const double margin=1;
        foreach (double scale in new[]{1d,.85,.72})
        {
            double left=px.Min()*scale-margin,right=px.Max()*scale+margin;
            double bottom=py.Min()*scale-margin, top=py.Max()*scale+margin;
            double low=Math.Max(-bottom,0), high=length-Math.Max(top,0);
            if (low>high) continue;
            var blocked=new List<(double From,double To)>();
            var crossing=new List<double>();
            foreach (var (x,y,u,v,cut) in obstacles)
            {
                if (Math.Min(x,u)>right || Math.Max(x,u)<left) continue;
                if (cut && (x>0)!=(u>0)) crossing.Add(y-x*(v-y)/(u-x));
                double At(double a) => y+(v-y)*Math.Min(1,Math.Max(0,(a-x)/(u-x)));
                double a=Math.Abs(x-u)<1e-10 ? y : At(left);
                double b=Math.Abs(x-u)<1e-10 ? v : At(right);
                blocked.Add((Math.Min(a,b)-top,Math.Max(a,b)-bottom));
            }
            // Prefer a 10 mm inset on long bends. A free spot near the
            // other end is preferable to the middle when the first is busy.
            double inset=Math.Min(10,length*.18);
            var choices=new List<double>{inset,length-inset,low,high};
            foreach (var block in blocked)
            {
                choices.Add(block.From-.001);
                choices.Add(block.To+.001);
            }
            foreach (double t in choices.Where(t=>t>=low && t<=high).Distinct()
                .OrderBy(t=>Math.Min(Math.Abs(t-inset),Math.Abs(t-length+inset)+Math.Min(5,length*.12)))
                .ThenBy(t=>t))
            {
                if (blocked.Any(p=>t>=p.From && t<=p.To) || crossing.Count(a=>a<t)%2==0) continue;
                return (x0+t*ux,y0+t*uy,scale);
            }
        }
        return null;
    }
}
