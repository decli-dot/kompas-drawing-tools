using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Point = (double X, double Y);

namespace KompasDrawingTools;

internal static partial class SheetNester
{
    internal sealed partial class Shape
    {
        private Boundary[]? boundaries;
        internal Boundary[] Boundaries => boundaries ??= Item.Contours.Select(loop=>new Boundary(loop,this)).ToArray();

        // Test material, including islands in holes. Coordinates are in the
        // rotated part's local frame, independent of zoom and screen DPI.
        internal bool Contains(double x,double y)
        {
            if (x<0 || y<0 || x>W || y>H) return false;
            bool filled=false;
            foreach (var ring in Boundaries)
                if (x>=ring.Left && x<=ring.Right && y>=ring.Bottom && y<=ring.Top && ring.Inside((x,y)))
                    filled=!filled;
            return filled;
        }
    }

    // A boundary uses the same local origin and orientation as the strips
    // used by the outer nesting pass. Circles retain their exact radius.
    internal sealed class Boundary
    {
        private readonly Point[] points;
        private readonly FlatArea.Loop loop;
        internal readonly double Left,Bottom,Right,Top;
        internal bool Hole => loop.Hole;
        private readonly Point center;
        private readonly double radius;
        internal string Size => radius>0 ? "Ø"+ProductMaterial.Mm(2*radius) :
            ProductMaterial.Mm(Right-Left)+" × "+ProductMaterial.Mm(Top-Bottom);
        internal Boundary(FlatArea.Loop loop,Shape shape)
        {
            this.loop=loop;
            double angle=shape.Angle*Math.PI/180, c=Math.Cos(angle),s=Math.Sin(angle);
            Point Map(Point p) => (c*p.X-s*p.Y-shape.OriginX,s*p.X+c*p.Y-shape.OriginY);
            if (loop.Circle is { } circle)
            {
                center=Map((circle.X,circle.Y));
                radius=circle.Radius;
                (Left,Right,Bottom,Top)=(center.X-radius,center.X+radius,center.Y-radius,center.Y+radius);
                points=Array.Empty<Point>();
            }
            else
            {
                points=loop.Points.Select(Map).ToArray();
                Left=points.Min(p=>p.X);Right=points.Max(p=>p.X);
                Bottom=points.Min(p=>p.Y);Top=points.Max(p=>p.Y);
            }
        }

        private static double Square(double x) => x*x;
        private static double Distance2(Point p,Point q) => Square(p.X-q.X)+Square(p.Y-q.Y);
        private static double Distance2(Point p,Point a,Point b)
        {
            double dx=b.X-a.X,dy=b.Y-a.Y,d=dx*dx+dy*dy;
            if (d<Eps*Eps) return Distance2(p,a);
            double t=Math.Max(0,Math.Min(1,((p.X-a.X)*dx+(p.Y-a.Y)*dy)/d));
            return Distance2(p,(a.X+t*dx,a.Y+t*dy));
        }

        private static double Side(Point a,Point b,Point p) => (b.X-a.X)*(p.Y-a.Y)-(b.Y-a.Y)*(p.X-a.X);

        internal bool Inside(Point p)
        {
            if (radius>0) return Distance2(p,center)<=Square(radius+Eps);
            bool inside=false;
            for (int j=1;j<points.Length;j++)
            {
                Point a=points[j-1],b=points[j];
                if (Distance2(p,a,b)<=Eps*Eps) return true;
                if ((a.Y>p.Y)!=(b.Y>p.Y) && p.X<(p.Y-a.Y)*(b.X-a.X)/(b.Y-a.Y)+a.X) inside=!inside;
            }
            return inside;
        }

        // The chord deviation used by SheetLayout.Sample for arcs is 0.003 mm.
        // Preserve exact straight edges even on a part with rounded corners.
        private double Pad(int j) => loop.Curved[j-1] ? .0031 : 0;

        // At zero clearance, an edge may pass exactly through two vertices
        // without a proper crossing. Check each interval between contacts.
        private bool FollowsInterior(Point a,Point b)
        {
            if (!Inside(b)) return false;
            double d=Distance2(a,b);
            if (d<=Eps*Eps) return true;
            double x=b.X-a.X,y=b.Y-a.Y;
            var contacts=new List<double>{0,1};
            foreach (var p in points)
            {
                if (Distance2(p,a,b)>Eps*Eps) continue;
                double t=((p.X-a.X)*x+(p.Y-a.Y)*y)/d;
                if (t>0 && t<1) contacts.Add(t);
            }
            contacts.Sort();
            for (int i=1;i<contacts.Count;i++)
            {
                double t=(contacts[i-1]+contacts[i])/2;
                if (!Inside((a.X+t*x,a.Y+t*y))) return false;
            }
            return true;
        }

        private bool Fits(Boundary part,double dx,double dy,double gap)
        {
            if (part.Left+dx<Left+gap-Eps || part.Right+dx>Right-gap+Eps ||
                part.Bottom+dy<Bottom+gap-Eps || part.Top+dy>Top-gap+Eps) return false;
            Point At(Point p) => (p.X+dx,p.Y+dy);
            if (radius>0)
            {
                if (part.radius>0) return Math.Sqrt(Distance2(center,At(part.center)))+part.radius+gap<=radius+Eps;
                for (int j=1;j<part.points.Length;j++)
                {
                    double r=radius-gap-part.Pad(j)+Eps;
                    if (r<0 || Distance2(center,At(part.points[j-1]))>r*r || Distance2(center,At(part.points[j]))>r*r) return false;
                }
                return true;
            }
            if (part.radius>0)
            {
                Point p=At(part.center);
                if (!Inside(p)) return false;
                for (int i=1;i<points.Length;i++)
                    if (Distance2(p,points[i-1],points[i])<Square(part.radius+gap+Pad(i)-Eps)) return false;
                return true;
            }

            // A point inside plus disjoint edges proves containment for a
            // closed path. Test every segment, including across concave slots.
            if (!Inside(At(part.points[0]))) return false;
            return EdgesClear(part,dx,dy,gap);
        }

        // The vertical strips conservatively overestimate diagonal edges.
        // A rigid rotation of two parallel blanks must retain their gap.
        internal bool Separate(Boundary part,double dx,double dy,double gap)
        {
            if (radius>0 && part.radius==0) return part.Separate(this,-dx,-dy,gap);
            if (part.radius>0)
            {
                Point p=(part.center.X+dx,part.center.Y+dy);
                if (radius>0) return Distance2(center,p)>=Square(radius+part.radius+gap-Eps);
                if (Inside(p)) return false;
                for (int i=1;i<points.Length;i++)
                    if (Distance2(p,points[i-1],points[i])<Square(part.radius+gap+Pad(i)-Eps)) return false;
                return true;
            }
            if (Inside((part.points[0].X+dx,part.points[0].Y+dy)) ||
                part.Inside((points[0].X-dx,points[0].Y-dy))) return false;
            return EdgesClear(part,dx,dy,Math.Max(gap,2*Eps));
        }

        private bool EdgesClear(Boundary part,double dx,double dy,double gap)
        {
            Point At(Point p) => (p.X+dx,p.Y+dy);
            for (int j=1;j<part.points.Length;j++)
            {
                Point a=At(part.points[j-1]),b=At(part.points[j]);
                if (gap<=Eps && !FollowsInterior(a,b)) return false;
                for (int i=1;i<points.Length;i++)
                {
                    Point c=points[i-1],d=points[i];
                    double min=gap+part.Pad(j)+Pad(i);
                    if (Math.Min(a.X,b.X)>Math.Max(c.X,d.X)+min || Math.Min(c.X,d.X)>Math.Max(a.X,b.X)+min ||
                        Math.Min(a.Y,b.Y)>Math.Max(c.Y,d.Y)+min || Math.Min(c.Y,d.Y)>Math.Max(a.Y,b.Y)+min) continue;
                    if (Side(a,b,c)*Side(a,b,d)<0 && Side(c,d,a)*Side(c,d,b)<0) return false;
                    if (min<=Eps) continue;
                    double limit=Square(min-Eps);
                    if (Distance2(a,c,d)<limit || Distance2(b,c,d)<limit ||
                        Distance2(c,a,b)<limit || Distance2(d,a,b)<limit) return false;
                }
            }
            return true;
        }

        internal bool Encloses(Placed host,Placed placed,double gap)
        {
            double x=placed.X-host.X,y=placed.Y-host.Y;
            if (x<Left+gap-Eps || y<Bottom+gap-Eps ||
                x+placed.Shape.W>Right-gap+Eps || y+placed.Shape.H>Top-gap+Eps) return false;
            foreach (var outer in placed.Shape.Boundaries)
                if (!outer.Hole && !Fits(outer,x,y,gap)) return false;
            // An island of solid material inside the opening stays reserved.
            foreach (var island in host.Shape.Boundaries)
                if (!island.Hole && island.Left>=Left && island.Bottom>=Bottom && island.Right<=Right && island.Top<=Top &&
                    island.Left<x+placed.Shape.W+gap-Eps && island.Right>x-gap+Eps &&
                    island.Bottom<y+placed.Shape.H+gap-Eps && island.Top>y-gap+Eps) return false;
            return true;
        }
    }

    // Parents precede their children on the sheet. Only a verified enclosing
    // cutout can replace the usual external clearance test for a pair.
    private static bool Clear(Board board,Placed p,int count,double gap,out Placed? conflict,bool precise=false)
    {
        var parent=p.Host;
        var opening=p.Opening;
        for (int j=count-1;j>=0;j--)
        {
            var other=board.Parts[j];
            conflict=other;
            if (other==parent)
            {
                if (opening==null || !opening.Hole || !other.Shape.Boundaries.Contains(opening) ||
                    !opening.Encloses(other,p,gap)) return false;
                parent=other.Host;
                opening=other.Opening;
            }
            else if (Raise(p.Shape,p.X,p.Y,other,gap,true)>p.Y+Eps)
            {
                if (!precise) return false;
                foreach (var a in other.Shape.Boundaries)
                foreach (var b in p.Shape.Boundaries)
                    if (!a.Hole && !b.Hole && !a.Separate(b,p.X-other.X,p.Y-other.Y,gap)) return false;
            }
        }
        conflict=parent;
        return parent==null;
    }

    // Try the corners, the centre and contacts with earlier children first.
    // Extra positions cover rounded and non-rectangular openings.
    private static IEnumerable<double> Sites(double low,double high,IEnumerable<double> contacts,bool dense)
    {
        if (dense)
        {
            for (int j=1;j<8;j++) yield return low+(high-low)*j/8;
            yield break;
        }
        yield return low;
        if (high-low<=Eps) yield break;
        foreach (double x in contacts.Where(t=>t>low && t<high).Distinct().OrderBy(t=>t)) yield return x;
        yield return (low+high)/2;
        yield return high;
    }

    private static Placed? FindInCutout(Board board,Part part,double gap,CancellationToken token)
    {
        var holes=from host in board.Parts
                  from hole in host.Shape.Boundaries
                  where hole.Hole
                  let w=hole.Right-hole.Left-2*gap
                  let h=hole.Top-hole.Bottom-2*gap
                  where w>0 && h>0 && w*h+Eps>=part.Item.Area!.Value*1e6
                  orderby w*h
                  select (host,hole,w,h);
        foreach (var (host,hole,w,h) in holes)
        {
            token.ThrowIfCancellationRequested();
            var siblings=board.Parts.Where(p=>p.Host==host).ToArray();
            Placed? Try(Shape shape,bool dense)
            {
                if (shape.W>w+Eps || shape.H>h+Eps) return null;
                double left=host.X+hole.Left+gap,bottom=host.Y+hole.Bottom+gap;
                var xs=Sites(left,left+w-shape.W,siblings.SelectMany(p=>new[]{p.Right+gap,p.X-shape.W-gap,p.X}),dense);
                var ys=Sites(bottom,bottom+h-shape.H,siblings.SelectMany(p=>new[]{p.Top+gap,p.Y-shape.H-gap,p.Y}),dense).ToArray();
                foreach (double y in ys)
                foreach (double x in xs)
                {
                    var placed=new Placed(shape,x,y,host,hole);
                    if (Clear(board,placed,board.Parts.Count,gap,out _)) return placed;
                }
                return null;
            }
            double Capacity(Shape s) => Math.Floor((w+gap+Eps)/(s.W+gap))*Math.Floor((h+gap+Eps)/(s.H+gap));
            var views=part.Views.OrderByDescending(Capacity).ToArray();
            foreach (bool dense in new[]{false,true})
            foreach (var shape in views)
            {
                token.ThrowIfCancellationRequested();
                var placed=Try(shape,dense);
                if (placed!=null) return placed;
            }
            // A slim blank can fit only diagonally even if the whole stock
            // easily accepts it at 0°. Keep these views out of the normal pass.
            if (Math.Max(part.Views[0].W,part.Views[0].H)>Math.Sqrt(w*w+h*h)+Eps) continue;
            foreach (var shape in part.AngledViews())
            {
                token.ThrowIfCancellationRequested();
                var placed=Try(shape,false) ?? Try(shape,true);
                if (placed!=null) return placed;
            }
        }
        return null;
    }
}
