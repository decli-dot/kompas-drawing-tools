using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace KompasDrawingTools;

// X runs along the stock length. Placement coordinates start at the lower
// left of the usable rectangle. The physical origin is 5 mm farther out.
internal static partial class SheetNester
{
    private const double Eps = 1e-7;
    internal readonly struct Band
    {
        internal readonly double Left,Right,Low,High;
        internal Band(double left,double right,double low,double high) =>
            (Left,Right,Low,High)=(left,right,low,high);
    }

    internal sealed partial class Shape
    {
        internal readonly ProductionItem Item;
        internal readonly double Angle,W,H,OriginX,OriginY;
        internal readonly Band[] Bands;

        internal Shape(ProductionItem item,double angle)
        {
            Item=item;
            Angle=angle;
            var geometry=item.Layout!.Preview!.Geometry.Where(x=>x.Style==CuttingDxf.Cut);
            // Rotate before sampling, so the extrema of circular arcs are
            // included in every orientation. Do not rotate the DXF itself.
            var lines=geometry.Select(curve=>SheetLayout.Sample(curve.Transform(angle)).ToArray()).ToArray();
            var points=lines.SelectMany(line=>line).ToList();
            double x=points.Min(p=>p.X),y=points.Min(p=>p.Y);
            (OriginX,OriginY)=(x,y);
            W=points.Max(p=>p.X)-x;
            H=points.Max(p=>p.Y)-y;
            foreach (var line in lines)
            for (int j=0;j<line.Length;j++)
                line[j]=(line[j].X-x,line[j].Y-y);
            Bands=Cover(lines,geometry.Any(t=>t.Kind!="LINE") ? .0031 : 0);
        }

        // Enclose the outer profile in vertical strips. Within each strip take
        // both extrema over every clipped segment, not just the centre line.
        // This permits interlocking concave profiles. Closed internal cutouts
        // have a separate placement and validation pass.
        private Band[] Cover((double X,double Y)[][] lines,double pad)
        {
            var xs=new SortedSet<double>{0,W};
            foreach (var line in lines.Where(l=>l.Length==2))
                foreach (var p in line) xs.Add(p.X);
            if (xs.Count>90) xs=new SortedSet<double>{0,W};
            for (int j=1;j<56;j++) xs.Add(W*j/56);
            var edges=xs.ToArray();
            var result=new List<Band>();
            for (int j=1;j<edges.Length;j++)
            {
                double left=edges[j-1],right=edges[j];
                if (right-left<Eps) continue;
                double bottom=H,top=0;
                foreach (var line in lines)
                for (int k=1;k<line.Length;k++)
                {
                    var a=line[k-1]; var b=line[k];
                    if (a.X>b.X) (a,b)=(b,a);
                    if (a.X>=right || b.X<=left || b.X-a.X<Eps) continue;
                    double dy=(b.Y-a.Y)/(b.X-a.X);
                    double y1=a.Y+(Math.Max(left,a.X)-a.X)*dy;
                    double y2=a.Y+(Math.Min(right,b.X)-a.X)*dy;
                    bottom=Math.Min(bottom,Math.Min(y1,y2));
                    top=Math.Max(top,Math.Max(y1,y2));
                }
                if (top<bottom) continue;
                if (result.Count>0)
                {
                    var prev=result[result.Count-1];
                    if (prev.Right>=left-Eps && Math.Abs(bottom-prev.Low)<Eps && Math.Abs(top-prev.High)<Eps)
                    {
                        result[result.Count-1]=new Band(prev.Left,right,Math.Min(bottom,prev.Low),Math.Max(top,prev.High));
                        continue;
                    }
                }
                result.Add(new Band(left,right,bottom,top));
            }
            if (result.Count==0) return new[]{new Band(0,W,0,H)};
            return result.Select(b=>new Band(Math.Max(0,b.Left-pad),Math.Min(W,b.Right+pad),
                Math.Max(0,b.Low-pad),Math.Min(H,b.High+pad))).ToArray();
        }
    }

    internal sealed class Placed
    {
        internal readonly Shape Shape;
        internal readonly Placed? Host;
        internal readonly Boundary? Opening;
        // Preserve the initial centre through manual rotations. The centre
        // of a rotated bounding box can drift for asymmetric blanks.
        internal readonly (double X,double Y) Pivot;
        internal readonly double X,Y;
        internal double Right => X+Shape.W;
        internal double Top => Y+Shape.H;
        internal Placed(Shape shape,double x,double y,Placed? host=null,Boundary? opening=null,
            (double X,double Y)? pivot=null)
        {
            (Shape,X,Y,Host,Opening)=(shape,x,y,host,opening);
            Pivot=pivot ?? (x+shape.W/2,y+shape.H/2);
        }
    }
    internal sealed class Board
    {
        internal readonly List<Placed> Parts = new();
        internal double Top,Right;
        // Area reached by the top-right corners, measured from the origin.
        // Two layouts with the same bounding box can leave very different
        // reusable corners. Moving a part into a gap adds no area here.
        internal double Envelope()
        {
            double total=0,high=0;
            foreach (var p in Parts.OrderByDescending(p=>p.Right))
                if (p.Top>high) { total+=(p.Top-high)*p.Right;high=p.Top; }
            return total;
        }
        internal int Hit(double x,double y)
        {
            for (int i=Parts.Count-1;i>=0;i--)
            {
                var part=Parts[i];
                if (part.Shape.Contains(x-part.X,y-part.Y)) return i;
            }
            return -1;
        }

        internal void Add(Placed p)
        {
            Parts.Add(p);
            Top=Math.Max(Top,p.Top);
            Right=Math.Max(Right,p.Right);
        }
    }

    private sealed class Part
    {
        internal readonly List<Shape> Views = new();
        internal readonly ProductionItem Item;
        private readonly HashSet<double> angles = new();
        private readonly double length,width;
        internal Part(ProductionItem item,double length,double width,CancellationToken token)
        {
            Item=item;
            this.length=length;
            this.width=width;
            foreach (int angle in new[]{0,90,180,270}) Try(angle);
            if (Views.Count==0)
            {
                // A long narrow part may only fit diagonally. Locate the best
                // orientation, including cases very close to the stock limit.
                var points=item.Layout!.Preview!.Geometry.Where(c=>c.Style==CuttingDxf.Cut)
                    .SelectMany(SheetLayout.Sample).ToArray();
                double Cost(double angle)
                {
                    double co=Math.Cos(angle*Math.PI/180),si=Math.Sin(angle*Math.PI/180);
                    double l=double.PositiveInfinity, r=double.NegativeInfinity,b=l,t=r;
                    foreach (var p in points)
                    {
                        double x=co*p.X-si*p.Y,y=si*p.X+co*p.Y;
                        l=Math.Min(l,x);r=Math.Max(r,x);b=Math.Min(b,y);t=Math.Max(t,y);
                    }
                    return Math.Max((r-l)/length,(t-b)/width);
                }
                double best=0,score=double.PositiveInfinity;
                for (int a=0;a<180;a++)
                {
                    token.ThrowIfCancellationRequested();
                    double cost=Cost(a);
                    if (cost<score) { best=a;score=cost; }
                }
                Try(best);
                for (double step=.5;step>1e-7;step/=2)
                {
                    double a=best-step,b=best+step;
                    double ca=Cost(a),cb=Cost(b);
                    if (Math.Min(ca,cb)<score) { best=ca<cb?a:b; score=Math.Min(ca,cb); }
                }
                Try(best);Try(best+180);
                if (Views.Count==0) AddSlopes();
            }
        }
        private void Try(double degrees)
        {
            double angle=(degrees%360+360)%360;
            if (!angles.Add(Math.Round(angle,8))) return;
            var shape=new Shape(Item,angle);
            if (shape.W>0 && shape.H>0 && shape.W<=length+Eps && shape.H<=width+Eps) Views.Add(shape);
        }
        internal void AddSlopes()
        {
            var lines=Item.Layout!.Preview!.Geometry.Where(c=>c.Style==CuttingDxf.Cut && c.Kind=="LINE")
                .Select(c=>(X:c.Points[2]-c.Points[0],Y:c.Points[3]-c.Points[1]))
                .Where(p=>Math.Abs(p.X)>Eps && Math.Abs(p.Y)>Eps)
                .OrderByDescending(p=>p.X*p.X+p.Y*p.Y).Take(3);
            foreach (var line in lines)
                for (int i=0;i<4;i++) Try(90*i-Math.Atan2(line.Y,line.X)*180/Math.PI);
        }
        internal void AddDiagonals()
        {
            for (int a=15;a<360;a+=15) Try(a);
        }
        private readonly Dictionary<int,Shape> angled=new();
        internal IEnumerable<Shape> AngledViews()
        {
            for (int a=15;a<360;a+=15)
            {
                if (angles.Contains(a)) continue;
                if (!angled.TryGetValue(a,out var view)) angled[a]=view=new Shape(Item,a);
                yield return view;
            }
        }
    }

    // Given an X coordinate, move the piece up just enough to clear each
    // interfering profile. No grid rounding is used to decide if a cut fits.
    private static double Raise(Shape a,double x,double y,Placed p,double gap,bool detailed)
    {
        if (x>=p.Right+gap-Eps || x+a.W+gap<=p.X+Eps || y>=p.Top+gap-Eps || y+a.H+gap<=p.Y+Eps)
            return y;
        if (!detailed) return p.Top+gap;
        double raised=y;
        int start=0;
        foreach (var band in a.Bands)
        {
            if (y+band.Low>=p.Top+gap-Eps || y+band.High+gap<=p.Y+Eps) continue;
            var other=p.Shape.Bands;
            while (start<other.Length && p.X+other[start].Right+gap<=x+band.Left+Eps) start++;
            for (int j=start;j<other.Length;j++)
            {
                var b=other[j];
                if (p.X+b.Left>=x+band.Right+gap-Eps) break;
                if (y+band.Low>=p.Y+b.High+gap-Eps || y+band.High+gap<=p.Y+b.Low+Eps) continue;
                double dx=Math.Max(0,Math.Max(x+band.Left-p.X-b.Right,p.X+b.Left-x-band.Right));
                double dy=Math.Sqrt(Math.Max(0,gap*gap-dx*dx));
                double top=p.Y+b.High+dy-band.Low;
                if (top>y+Eps && y+band.High+dy>p.Y+b.Low+Eps) raised=Math.Max(raised,top);
            }
        }
        return raised;
    }

    private static Placed? Find(Board stock,Part part,double length,double width,double gap,
        bool detailed,bool vertical,CancellationToken token,bool compact=false)
    {
        Placed? best=null;
        (double Box,int Exposed,double Main,double Other) bestScore=default;
        foreach (var shape in part.Views)
        {
            token.ThrowIfCancellationRequested();
            double limit=Math.Max(0,length-shape.W);
            var sites=new SortedSet<double>{0,limit};
            void Add(double x) { if (x>0 && x<limit) sites.Add(x); }
            foreach (var p in stock.Parts)
            {
                Add(p.X);Add(p.Right+gap);Add(p.X-shape.W-gap);Add(p.Right-shape.W);
                if (!detailed || p.Shape.Bands.Length+shape.Bands.Length<=2) continue;
                // Try the centre of a pocket under a pair of slopes, then the
                // contacts along each sloping edge, not just the four corners.
                Add(p.X+(p.Shape.W-shape.W)*.5);
                Add(p.Right+(gap-shape.W)*.5);
                Add(p.X-(gap+shape.W)*.5);
                if (p.Shape.Bands.Length<=12 || compact && stock.Parts.Count<30)
                    foreach (var b in p.Shape.Bands) { Add(p.X+b.Right+gap); Add(p.X+b.Left-shape.W-gap); }
                if (shape.Bands.Length<=12)
                    foreach (var b in shape.Bands) { Add(p.Right+gap-b.Left); Add(p.X-b.Right-gap); }
            }
            if (detailed && stock.Parts.Count>0)
                for (int k=1;k<16;k++) Add(k*limit/16);
            foreach (double x in sites)
            {
                double y=0;
                while (y+shape.H<=width+Eps)
                {
                    // Each component of the score is nondecreasing as the
                    // candidate rises. Prefer an existing pocket over extending
                    // the skyline, even if the pocket is higher on the sheet.
                    double right=x+shape.W,top=y+shape.H;
                    double box=0;
                    int exposed=0;
                    if (compact)
                    {
                        box=Math.Round(Math.Max(stock.Right,right)*Math.Max(stock.Top,top),4);
                        exposed=1;
                        foreach (var placed in stock.Parts)
                            if (right<=placed.Right+Eps && top<=placed.Top+Eps) { exposed=0;break; }
                    }
                    var score=(box,exposed,Math.Round(vertical ? right : top,6),Math.Round(vertical ? top : right,6));
                    if (best!=null && score.CompareTo(bestScore)>=0) break;
                    double before=y;
                    foreach (var p in stock.Parts) y=Raise(shape,x,y,p,gap,detailed);
                    if (y<=before+Eps)
                    {
                        best=new Placed(shape,x,before);
                        bestScore=score;
                        break;
                    }
                }
            }
        }
        return best;
    }

    internal static bool Valid(Board board,double length,double width,double gap,bool useCutouts=false)
    {
        if (useCutouts && board.Parts.Any(p=>p.Host!=null))
        {
            // Manual moves preserve instance numbers even when an earlier
            // piece is moved into the cutout of a later piece.
            var ordered=new Board();
            foreach (var piece in board.Parts.OrderByDescending(p=>p.Shape.W*p.Shape.H)) ordered.Add(piece);
            board=ordered;
        }
        for (int i=0;i<board.Parts.Count;i++)
        {
            var p=board.Parts[i];
            if (!(p.X>=0 && p.Y>=0 && p.Right<=length+Eps && p.Top<=width+Eps)) return false;
            if (p.Host!=null && !useCutouts) return false;
            if (!Clear(board,p,i,gap,out _,precise:true)) return false;
        }
        return true;
    }

    internal static bool FitsOneSheet(StockGroup source,SheetFormat format,StockPlan plan,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        double width=format.Width-2*StockPlan.Edge,length=format.Length-2*StockPlan.Edge;
        // The original placement has already passed clearance and cutout
        // validation. Reuse it if its envelope fits, including a quarter turn.
        if (source.Boards.Count==1)
        {
            var board=source.Boards[0];
            if (Math.Min(board.Top,board.Right)<=width+Eps && Math.Max(board.Top,board.Right)<=length+Eps)
                return true;
        }
        if (source.Items.Sum(i=>i.Area!.Value*i.Row.Quantity)*1e6>width*length+Eps) return false;
        var trial=new StockGroup(source.Material,format.Width,format.Length);
        trial.Items.AddRange(source.Items);
        Arrange(trial,plan,new List<StockNote>(),token,singleSheet:true);
        return trial.Boards.Count==1;
    }

    internal static void Arrange(StockGroup group, StockPlan plan,
        List<StockNote> notes, CancellationToken token,bool singleSheet=false)
    {
        double length=group.Length-2*StockPlan.Edge,width=group.Width-2*StockPlan.Edge;
        var types=new List<Part>();
        foreach (var item in group.Items.ToArray())
        {
            token.ThrowIfCancellationRequested();
            var part=new Part(item,length,width,token);
            if (part.Views.Count>0) types.Add(part);
            else
            {
                if (singleSheet) return;
                group.Items.Remove(item);
                notes.Add(new(item,"Развёртка не помещается в рабочую зону "+group.Usable+" мм",true));
            }
        }
        if (types.Count==0) return;
        int minimum=Math.Max(1,(int)Math.Ceiling(types.Sum(p=>p.Item.Area!.Value*p.Item.Row.Quantity)*1e6/(length*width)-1e-7));
        List<Board>? best=null;
        (int Sheets,double Box,int NegativeNested,double Envelope,double Moment) bestScore=default;
        var tried=new List<(Part[] Parts,bool Vertical,bool Nest,bool Compact)>();
        bool Trial(int order,bool vertical,bool detailed,bool nest,bool compact=false)
        {
            if (singleSheet && best!=null) return true;
            double Rank(Part p)
            {
                var a=p.Views[0];
                return order switch
                {
                    0=>Math.Max(a.W,a.H),1=>a.W*a.H,2=>p.Item.Area!.Value*1e6,
                    3=>Math.Min(a.W,a.H),4=>a.W,5=>a.H,
                    6=>Math.Max(a.W,a.H)>width ? length*width+a.W*a.H : a.W*a.H,
                    _=>a.W*a.H*Math.Sqrt(Math.Max(a.W,a.H))
                };
            }
            // Suppress numerical noise between mirrored and repeated profiles.
            var sorted=types.OrderByDescending(p=>Math.Round(Rank(p),5)).ToArray();
            if (tried.Any(t=>t.Vertical==vertical && t.Nest==nest && t.Compact==compact && t.Parts.SequenceEqual(sorted))) return false;
            tried.Add((sorted,vertical,nest,compact));
            var boards=new List<Board>();
            foreach (var p in sorted)
            {
                // Once the next copy cannot fit on a board, later identical
                // copies need not search that unchanged board again.
                int start=0;
                for (int i=0;i<p.Item.Row.Quantity;i++)
                {
                    token.ThrowIfCancellationRequested();
                    for (;start<boards.Count;start++)
                    {
                        var placed=nest ? FindInCutout(boards[start],p,plan.Gap,token) : null;
                        placed??=Find(boards[start],p,length,width,plan.Gap,detailed,vertical,token,compact);
                        if (placed!=null) { boards[start].Add(placed);break; }
                    }
                    if (start<boards.Count) continue;
                    if ((singleSheet && boards.Count!=0) || (best!=null && boards.Count>=best.Count)) return false;
                    var fresh=new Board();
                    fresh.Add(Find(fresh,p,length,width,plan.Gap,detailed,vertical,token)!);
                    boards.Add(fresh);
                }
            }
            // Count first. At equal count, preserve the most stock outside
            // the occupied rectangles. For ties favour cutouts, then a tighter
            // stepped envelope and parts close to the lower left corner.
            var score=(boards.Count,Math.Round(boards.Sum(b=>b.Top*b.Right),4),
                -boards.Sum(b=>b.Parts.Count(p=>p.Host!=null)),
                Math.Round(boards.Sum(b=>b.Envelope()),4),
                boards.Sum(b=>b.Parts.Sum(p=>(p.Right+p.Top)*p.Shape.W*p.Shape.H)));
            if (best==null || score.CompareTo(bestScore)<0)
            {
                best=boards;
                bestScore=score;
            }
            return best.Count<=minimum;
        }

        // The area lower bound proves the sheet count only. Continue with
        // profiles and edge-aligned views to compact even a single-sheet job.
        int quantity=types.Sum(p=>p.Item.Row.Quantity);
        for (int stage=0;stage<4;stage++)
        {
            if (singleSheet && best!=null) break;
            bool atMinimum=best!=null && best.Count<=minimum;
            if (stage==2 && (quantity>150 || atMinimum && quantity>48)) break;
            if (stage==3 && atMinimum) break;
            tried.Clear();
            int views=types.Sum(p=>p.Views.Count);
            if (stage==2) foreach (var p in types) p.AddSlopes();
            if (stage==3) foreach (var p in types) p.AddDiagonals();
            if (stage>=2 && views==types.Sum(p=>p.Views.Count)) continue;
            // Keep the fast rectangular solution and all subsequent
            // improvements. A bad choice of a pocket must never add a sheet.
            for (int i=0;i<(stage==3 ? 2 : 6);i++)
            {
                if (plan.UseCutouts && (Trial(i,false,stage>0,true) || Trial(i,true,stage>0,true))) break;
                if (Trial(i,false,stage>0,false) || Trial(i,true,stage>0,false)) break;
            }
            if (stage!=1 && stage!=2) continue;
            // Bound the extra passes on long production runs. Try orders
            // with full-width strips first as well as the usual area sorts.
            int attempts=quantity<=48 ? 8 : quantity<=100 ? 3 : 1;
            for (int k=0;k<attempts;k++)
            {
                int order=k==0 ? 6 : k<=6 ? k-1 : 7;
                Trial(order,false,true,plan.UseCutouts,true);
                if (quantity>100) continue;
                Trial(order,true,true,plan.UseCutouts,true);
                Trial(order,false,true,plan.UseCutouts);
                Trial(order,true,true,plan.UseCutouts);
            }
        }
        if (best==null || best.Sum(b=>b.Parts.Count)!=quantity || best.Any(b=>!Valid(b,length,width,plan.Gap,plan.UseCutouts)))
        {
            if (singleSheet) return;
            throw new UserInputException("Раскладка не прошла контроль границ и зазоров. "+group.Name);
        }
        group.Minimum=best.Count==minimum;
        group.Boards.AddRange(best);
    }
}
