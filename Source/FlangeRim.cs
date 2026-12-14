using System;
using System.Linq;

namespace KompasDrawingTools;

// Circular rim with a symmetrical pair of parallel flats. The two large
// arcs locate the lathe axis. The flats and the blend radii stay fixed.
internal sealed class FlangeRim
{
    internal readonly double X,Y,Radius,HalfWidth,Fillet;
    private readonly double u,v;

    private FlangeRim(double x,double y,double r,double h,double f,double ux,double uy) =>
        (X,Y,Radius,HalfWidth,Fillet,u,v)=(x,y,r,h,f,ux,uy);

    internal static FlangeRim Fit(SolidProfile end,SolidProfile opposite)
    {
        var curves=end.Flat.Geometry;
        var lines=curves.Where(c=>c.Kind=="LINE").ToArray();
        var arcs=curves.Where(c=>c.Kind=="ARC").OrderByDescending(c=>c.Points[2]).ToArray();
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
        double r=Radius+extra, f=Fillet, y=HalfWidth-f;
        double x=Math.Sqrt((r-f)*(r-f)-y*y);
        if (f==0 || a<=x || b*x<=a*y) return true;
        return Math.Sqrt((a-x)*(a-x)+(b-y)*(b-y))+radius<f-.00001;
    }

    internal SolidProfile Draw(double extra)
    {
        var profile=new SolidProfile();
        double r=Radius+extra, f=Fillet, h=HalfWidth;
        double y=h-f, x=Math.Sqrt((r-f)*(r-f)-y*y);
        double c=x/(r-f), s=y/(r-f);
        (double X,double Y) Point(double a,double b) => (X+u*a-v*b,Y+v*a+u*b);
        foreach (int sign in new[]{-1,1})
        {
            profile.Line(Point(-x,sign*h),Point(x,sign*h));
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
