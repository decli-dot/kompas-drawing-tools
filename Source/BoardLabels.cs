using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;

namespace KompasDrawingTools;

// Number visible material in screen coordinates. A narrow part or an empty
// centre needs a leader. These annotations never become cutting entities.
internal sealed class BoardLabels : IDisposable
{
    internal readonly struct Tag
    {
        internal readonly int Index;
        internal readonly PointF Anchor,Center;
        internal Tag(int index,PointF anchor,PointF center) => (Index,Anchor,Center)=(index,anchor,center);
    }

    private readonly List<(int Index,PointF Point,bool Fits)> anchors=new();
    private readonly List<(RectangleF Box,GraphicsPath Path)> shapes=new();
    public void Dispose()
    {
        foreach (var shape in shapes) shape.Path.Dispose();
    }

    private bool Occupied(PointF q)
    {
        foreach (var (box,path) in shapes)
            if (box.Contains(q) && path.IsVisible(q)) return true;
        return false;
    }

    private readonly RectangleF clip;
    private readonly float r;
    internal BoardLabels(RectangleF clip,float radius) => (this.clip,r)=(clip,radius);
    private static float Dist(PointF a,PointF b) => (a.X-b.X)*(a.X-b.X)+(a.Y-b.Y)*(a.Y-b.Y);

    internal void Add(int index,GraphicsPath outline)
    {
        var box=RectangleF.Intersect(outline.GetBounds(),clip);
        if (box.Width<=0 || box.Height<=0) return;
        shapes.Add((box,(GraphicsPath)outline.Clone()));
        var center=new PointF(box.Left+box.Width/2,box.Top+box.Height/2);
        bool Fits(PointF p)
        {
            if (!outline.IsVisible(p)) return false;
            for (int i=0;i<8;i++)
            {
                double a=i*Math.PI/4;
                if (!outline.IsVisible(p.X+(float)Math.Cos(a)*r,p.Y+(float)Math.Sin(a)*r)) return false;
            }
            return true;
        }
        if (Fits(center)) { anchors.Add((index,center,true));return; }

        // Use even-odd scan lines across every ring, including the openings.
        // Even a sub-pixel rib has a midpoint in a non-empty interval.
        var points=outline.PathPoints;
        var types=outline.PathTypes;
        var crossings=new List<float>();
        float best=float.MaxValue;
        PointF anchor=center;
        bool fits=false;
        for (int n=0;n<=24;n++)
        {
            float y=center.Y+(n%2==0 ? n/2 : -(n+1)/2)*box.Height/25;
            crossings.Clear();
            int first=0;
            void Cross(PointF a,PointF b)
            {
                if ((a.Y>y)!=(b.Y>y)) crossings.Add(a.X+(b.X-a.X)*(y-a.Y)/(b.Y-a.Y));
            }
            for (int j=0;j<points.Length;j++)
            {
                if ((types[j]&7)==0) first=j;
                else Cross(points[j-1],points[j]);
                if ((types[j]&128)!=0) Cross(points[j],points[first]);
            }
            crossings.Sort();
            for (int j=1;j<crossings.Count;j+=2)
            {
                float lo=Math.Max(clip.Left,crossings[j-1]),hi=Math.Min(clip.Right,crossings[j]);
                if (hi<=lo) continue;
                var mid=new PointF((lo+hi)/2,y);
                bool inside=hi-lo>=2*r && Fits(mid);
                float score=Dist(mid,center);
                if (fits && !inside || fits==inside && score>=best) continue;
                best=score;
                anchor=mid;
                fits=inside;
            }
        }
        if (best<float.MaxValue) anchors.Add((index,anchor,fits));
    }

    private static bool NearSegment(PointF p,PointF a,PointF b,float r)
    {
        float x=b.X-a.X,y=b.Y-a.Y;
        float t=((p.X-a.X)*x+(p.Y-a.Y)*y)/(x*x+y*y);
        return t>0 && t<1 && Dist(p,new PointF(a.X+x*t,a.Y+y*t))<r*r;
    }

    private static bool Crosses(PointF p,PointF q,PointF a,PointF b)
    {
        float Side(PointF u,PointF v,PointF w) => (v.X-u.X)*(w.Y-u.Y)-(v.Y-u.Y)*(w.X-u.X);
        return Side(p,q,a)*Side(p,q,b)<0 && Side(a,b,p)*Side(a,b,q)<0;
    }

    internal List<Tag> Place()
    {
        var tags=new List<Tag>();
        var limits=RectangleF.Inflate(clip,-r-2,-r-2);
        float spacing=r*2+3;
        foreach (var (index,p,fits) in anchors.OrderByDescending(t=>t.Fits))
        {
            bool Free(PointF q) => limits.Contains(q) && tags.All(t=>Dist(t.Center,q)>=spacing*spacing);
            var target=p;
            bool found=fits && Free(p);
            // Prefer short leaders that leave all neighbouring pick points free.
            double cost=double.MaxValue;
            for (float d=spacing;!found && d<9*r && d/r<cost;d+=1.25f*r)
            {
                for (int i=0;i<16;i++)
                {
                    double a=i*Math.PI/8;
                    var q=new PointF(p.X+(float)Math.Sin(a)*d,p.Y-(float)Math.Cos(a)*d);
                    if (!Free(q) || anchors.Any(t=>Dist(t.Point,q)<2*r*r)) continue;
                    double score=d/r+i*.001;
                    if (Occupied(q)) score+=4;
                    for (int k=0;k<12;k++)
                    {
                        double b=k*Math.PI/6;
                        float reach=(k%3==0 ? .55f : .95f)*r;
                        if (Occupied(new PointF(q.X+(float)Math.Cos(b)*reach,q.Y+(float)Math.Sin(b)*reach)))
                            score+=.48;
                    }
                    foreach (var t in tags)
                    {
                        if (t.Anchor!=t.Center && Crosses(p,q,t.Anchor,t.Center)) score+=6;
                        if (NearSegment(t.Center,p,q,r) || NearSegment(q,t.Anchor,t.Center,r)) score+=6;
                    }
                    foreach (var other in anchors)
                    {
                        if (other.Index==index) continue;
                        if (NearSegment(other.Point,p,q,r*.5f)) score+=4;
                        double near=Dist(q,other.Point);
                        if (near<16*r*r) score+=r*r/near;
                    }
                    if (score>=cost) continue;
                    cost=score;
                    target=q;
                }
            }
            // A dense nest may need a callout beyond the nearest rings.
            if (!found && cost==double.MaxValue)
            {
                float best=float.MaxValue;
                for (float y=limits.Top;y<limits.Bottom;y+=spacing)
                for (float x=limits.Left;x<limits.Right;x+=spacing)
                {
                    var q=new PointF(x,y);
                    float d=Dist(p,q);
                    if (d>=best || !Free(q)) continue;
                    target=q;
                    best=d;
                }
            }
            tags.Add(new Tag(index,p,target));
        }
        return tags;
    }

    internal static void Draw(Graphics g,List<Tag> tags,float r,Func<int,bool>? selected=null)
    {
        var navy=Color.FromArgb(21,54,75);
        using var line=new Pen(navy,Math.Max(1,r*.105f));
        using var halo=new Pen(Color.White,Math.Max(1,r*.13f));
        using var bubble=new SolidBrush(navy);
        using var font=new Font("Segoe UI",r*1.05f,FontStyle.Bold,GraphicsUnit.Pixel);
        using var small=new Font("Segoe UI",r*.80f,FontStyle.Bold,GraphicsUnit.Pixel);
        using var format=new StringFormat { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center };
        foreach (var t in tags)
        {
            if (t.Center==t.Anchor) continue;
            var a=t.Anchor;
            line.Color=bubble.Color=selected?.Invoke(t.Index)==true ? InterfaceStyle.Accent : navy;
            g.DrawLine(line,a,t.Center);
            g.FillEllipse(bubble,a.X-r*.17f,a.Y-r*.17f,r*.34f,r*.34f);
        }
        foreach (var t in tags)
        {
            var p=t.Center;
            bubble.Color=selected?.Invoke(t.Index)==true ? InterfaceStyle.Accent : navy;
            g.FillEllipse(bubble,p.X-r,p.Y-r,r*2,r*2);
            g.DrawEllipse(halo,p.X-r,p.Y-r,r*2,r*2);
            g.DrawString((t.Index+1).ToString(),t.Index<99 ? font : small,Brushes.White,p.X,p.Y-r*.045f,format);
        }
    }
}
