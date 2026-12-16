using System;
using System.Linq;

namespace KompasDrawingTools;

// For rectangular stock the circumscribed circle is only used for the
// volume check in ReadRoundBlank. Its diameter is never sent to the laser.
internal sealed class FlangeRim
{
    internal readonly double X,Y,Radius,HalfWidth,Fillet,HalfLength;
    internal bool Rectangular => HalfLength>0;
    private readonly double u,v;

    private FlangeRim(double x,double y,double r,double h,double f,double ux,double uy,double halfLength=0) =>
        (X,Y,Radius,HalfWidth,Fillet,u,v,HalfLength)=(x,y,r,h,f,ux,uy,halfLength);

    internal static FlangeRim Fit(SolidProfile end,SolidProfile opposite)
    {
        var curves=end.Flat.Geometry;
        var lines=curves.Where(c=>c.Kind=="LINE").ToArray();
        var arcs=curves.Where(c=>c.Kind=="ARC").OrderByDescending(c=>c.Points[2]).ToArray();
        if (lines.Length==4)
        {
            const string invalid="Не подтверждён прямоугольный контур фланца и его скругления.";
            if (end.Key!=opposite.Key || arcs.Length is not (0 or 4) || curves.Count!=4+arcs.Length)
                throw new UserInputException(invalid);
            var sides=lines.Select(c=>c.Points).ToArray();
            double cx=sides.Average(p=>(p[0]+p[2])/2),cy=sides.Average(p=>(p[1]+p[3])/2);
            var edge=sides[0];
            double ex=edge[2]-edge[0],ey=edge[3]-edge[1],length=Math.Sqrt(ex*ex+ey*ey);
            if (length<.0001) throw new UserInputException(invalid);
            ex/=length; ey/=length;
            double width=sides.Max(p=>Math.Abs((p[0]-cx)*ex+(p[1]-cy)*ey));
            double height=sides.Max(p=>Math.Abs((p[1]-cy)*ex-(p[0]-cx)*ey));
            double blend=arcs.Length==0 ? 0 : arcs[0].Points[2];
            if (Math.Min(width,height)<=blend) throw new UserInputException(invalid);
            var box=new FlangeRim(cx,cy,Math.Sqrt(width*width+height*height),height,blend,ex,ey,width);
            if (box.Draw(0).Key!=end.Key) throw new UserInputException(invalid);
            return box;
        }
        const string error="Не подтверждены две параллельные лыски и сопряжения фланца.";
        if (end.Key!=opposite.Key || lines.Length!=2 || arcs.Length is not (2 or 6) ||
            curves.Count!=lines.Length+arcs.Length) throw new UserInputException(error);
        var a=arcs[0].Points;
        var l=lines[0].Points;
        double dx=l[2]-l[0],dy=l[3]-l[1],len=Math.Sqrt(dx*dx+dy*dy);
        if (len<.0001) throw new UserInputException(error);
        double h=Math.Abs((l[0]-a[0])*dy-(l[1]-a[1])*dx)/len;
        double f=arcs.Length==2 ? 0 : arcs[2].Points[2];
        if (!(h>f && h<a[2])) throw new UserInputException(error);
        var rim=new FlangeRim(a[0],a[1],a[2],h,f,dx/len,dy/len);
        // Reconstruct the original at zero stock first. This verifies arc
        // centres, radii and endpoints as well as the two flat lengths.
        if (rim.Draw(0).Key!=end.Key) throw new UserInputException(error);
        return rim;
    }

    internal bool Contains(double px,double py,double radius,double extra)
    {
        double a=Math.Abs((px-X)*u+(py-Y)*v), b=Math.Abs((py-Y)*u-(px-X)*v);
        if (b+radius>=HalfWidth-.00001) return false;
        if (Rectangular)
        {
            if (a+radius>=HalfLength-.00001) return false;
            double dx=a-HalfLength+Fillet,dy=b-HalfWidth+Fillet;
            return dx<=0 || dy<=0 || Math.Sqrt(dx*dx+dy*dy)+radius<Fillet-.00001;
        }
        double r=Radius+extra, f=Fillet, y=HalfWidth-f;
        double x=Math.Sqrt((r-f)*(r-f)-y*y);
        if (f==0 || a<=x || b*x<=a*y) return true;
        return Math.Sqrt((a-x)*(a-x)+(b-y)*(b-y))+radius<f-.00001;
    }

    internal SolidProfile Draw(double extra)
    {
        var profile=new SolidProfile();
        double r=Radius+extra, f=Fillet, h=HalfWidth;
        double y=h-f, x=Rectangular ? HalfLength-f : Math.Sqrt((r-f)*(r-f)-y*y);
        double c=x/(r-f), s=y/(r-f);
        (double X,double Y) Point(double a,double b) => (X+u*a-v*b,Y+v*a+u*b);
        foreach (int sign in new[]{-1,1})
        {
            profile.Line(Point(-x,sign*h),Point(x,sign*h));
            if (Rectangular)
            {
                profile.Line(Point(sign*HalfLength,-y),Point(sign*HalfLength,y));
                if (f>0)
                    foreach (int side in new[]{-1,1})
                        profile.Arc(Point(sign*x,side*y),f,Point(sign*HalfLength,side*y),
                            Point(sign*(x+f/Math.Sqrt(2)),side*(y+f/Math.Sqrt(2))),Point(sign*x,side*h));
                continue;
            }
            profile.Arc((X,Y),r,Point(sign*r*c,-r*s),Point(sign*r,0),Point(sign*r*c,r*s));
            if (f==0) continue;
            // The centre of each fillet is at the intersection of the
            // inset flat and the concentric circle of radius r-f.
            double norm=Math.Sqrt(2+2*s);
            foreach (int side in new[]{-1,1})
                profile.Arc(Point(sign*x,side*y),f,Point(sign*x,side*h),
                    Point(sign*(x+f*c/norm),side*(y+f*(1+s)/norm)),Point(sign*r*c,side*r*s));
        }
        return profile;
    }
}
