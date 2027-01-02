using System;
using System.Collections.Generic;
using System.Linq;
using Vector = KompasDrawingTools.BeamStock.Vector;
using Edge = KompasDrawingTools.BodyFacets.Edge;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckBodyIdentity()
    {
        // A blind pocket offset along both axes makes a handed solid. Neither
        // moving nor reflecting the pocket changes total area or volume.
        static string Pocket(double position,bool rotate=false,bool mirror=false)
        {
            var shape=new BodyFacets();
            double[] Point(double x,double y,double z)
            {
                if (mirror) x=92-x;
                if (!rotate) return new[]{x,y,z};
                double a=.37;
                return new[]{1000+y*Math.Cos(a)-z*Math.Sin(a),-250+y*Math.Sin(a)+z*Math.Cos(a),100+x};
            }
            double[][] Rim(double x,double y,double z,double w,double h) => new[]
                { Point(x,y,z),Point(x+w,y,z),Point(x+w,y+h,z),Point(x,y+h,z) };
            void Face(double area,params double[][] points) =>
                shape.Append("plane",area,points.SelectMany(p=>p).ToArray(),
                    rotate ? new[]{3,2,1,3,1,0} : new[]{0,1,2,2,3,0},true);
            void Walls(double[][] low,double[][] high,double w,double h,double depth)
            {
                for (int n=0;n<4;n++)
                {
                    int i=rotate ? 3-n : n, j=(i+1)%4;
                    Face((i%2==0 ? w : h)*depth,low[i],low[j],high[j],high[i]);
                }
            }
            var bottom=Rim(0,0,0,92,47);
            var top=Rim(0,0,9,92,47);
            var inner=Rim(position,8,9,13,7);
            var floor=Rim(position,8,4,13,7);
            Face(92*47,bottom);
            Walls(bottom,top,92,47,9);
            Face(13*7,floor);
            Walls(floor,inner,13,7,5);
            shape.Append("plane",92*47-13*7,top.Concat(inner).SelectMany(p=>p).ToArray(),
                new[]{0,1,5,5,4,0,1,2,6,6,5,1,2,3,7,7,6,2,3,0,4,4,7,3},true);
            return shape.Key(default) ?? throw new InvalidOperationException("Empty test mesh");
        }
        var first=Pocket(11);
        var next=Pocket(27);
        var reversed=Pocket(11,mirror:true);
        Check(first==Pocket(11,rotate:true) && first==Pocket(11.000006) && first!=next && first!=reversed,
            "Rigid rotations, translations and face diagonals preserve identity, handedness and pocket location do not");
        // The same drilled plate may be tessellated from a different seam
        // after rotating it. Use a blind, off-centre hole so that the mirror
        // cannot be obtained by simply turning the plate over.
        static string Drilled(double angle=0,double seam=0,double x=23,double thickness=7,
            double radius=4,double depth=3,bool reflected=false)
        {
            var body=new BodyFacets();
            const double width=78,height=32;
            Vector Point(double u,double v,double z)
            {
                if (reflected) u=width-u;
                double along=u*Math.Cos(angle)-v*Math.Sin(angle);
                return new(2000+along*.8+z*.6,-350+u*Math.Sin(angle)+v*Math.Cos(angle),140-along*.6+z*.8);
            }
            var n=Point(0,0,1).Minus(Point(0,0,0)).Unit();
            Vector[] Rim(double z) => new[]{Point(0,0,z),Point(width,0,z),Point(width,height,z),Point(0,height,z)};
            List<Edge> Outline(params Vector[] points) =>
                points.Select((a,i)=>new Edge(a,points[(i+1)%points.Length])).ToList();
            void Face(double area,List<Edge> edges,double? cylinder=null) =>
                Check(body.AppendBoundary(area,edges,n,cylinder),"Complete native boundary expected");
            var bottom=Rim(0);
            var top=Rim(thickness);
            for (int i=0;i<4;i++)
            {
                int j=(i+1)%4;
                Face((i%2==0 ? width : height)*thickness,Outline(bottom[i],bottom[j],top[j],top[i]));
            }
            double area=Math.PI*radius*radius;
            var lower=Edge.Circle(Point(x,9,thickness-depth),radius);
            var upper=Edge.Circle(Point(x,9,thickness),radius);
            var front=Outline(top);
            front.Add(upper);
            Face(width*height-area,front);
            var rear=Outline(bottom);
            if (depth==thickness) rear.Add(lower);
            else Face(area,new List<Edge>{lower});
            Face(width*height-(depth==thickness ? area : 0),rear);
            Vector Side(double z) => Point(x+radius*Math.Cos(seam),9+radius*Math.Sin(seam),z);
            var cylinder=new List<Edge>{upper,lower};
            if (seam!=0) cylinder.Add(new Edge(Side(thickness),Side(thickness-depth)));
            Face(2*Math.PI*radius*depth,cylinder,radius);
            return body.Key(default) ?? throw new InvalidOperationException("Empty plate");
        }
        var drilled=Drilled();
        Check(drilled==Drilled(.37,.03) && Drilled(depth:7)==Drilled(1.13,.51,depth:7) &&
            drilled!=Drilled(x:24) && drilled!=Drilled(thickness:8) && drilled!=Drilled(depth:4) &&
            drilled!=Drilled(radius:4.1) && drilled!=Drilled(reflected:true),
            "A cylinder seam is arbitrary, its radius, depth, location and handedness are not");
        var walls=new List<Edge>{Edge.Circle(new Vector(0,0,0),4),Edge.Circle(new Vector(0,0,3),4)};
        Check(!new BodyFacets().AppendBoundary(24*Math.PI-1,walls,null,4),
            "A trimmed cylinder cannot be reduced to two circles");
        var incomplete=new BodyFacets();
        Check(incomplete.AppendBoundary(24*Math.PI,walls,null,4) && incomplete.Key(default)==null,
            "Two unmatched rims cannot certify an incomplete shell");
        walls.Add(new Edge(new Vector(4,0,0),new Vector(0,4,3)));
        Check(!new BodyFacets().AppendBoundary(24*Math.PI,walls,null,4),
            "An arbitrary edge cannot be discarded as a generator");

        var upperArc=new Edge(new Vector(0,0,0),new Vector(6,0,0),new Vector(3,3,0),3);
        var lowerArc=new Edge(upperArc.B,upperArc.A,new Vector(3,-3,0),3);
        static string PointKey(Vector p) => FormattableString.Invariant($"{p.X},{p.Y},{p.Z}");
        Check(upperArc.Key(PointKey)!=lowerArc.Key(PointKey) &&
            upperArc.Key(PointKey)==new Edge(upperArc.B,upperArc.A,upperArc.Middle,3).Key(PointKey),
            "Reversing arc endpoints preserves a semicircle, reversing the midpoint changes it");
        var empty=new BodyFacets();
        Check(empty.Key(default)==null,"An empty mesh cannot establish equivalence");
        Reject(()=>empty.Append("plane",4,new[]{0d,0,0},new[]{0,1,2},true));

        static ComponentRow Body(int id,double length=436) => new()
        {
            Kind=ComponentKind.Body,BodyId=id,FileName="profile-source.m3d",Name="Опора",BodyName="Опора",
            Material="Труба 42х24х2;Ст3",Marking="ПРБ.057",TubeLengthMm=length,Amount=new MaterialAmount(.74,.000094)
        };
        static AssemblyComposition Add(params ComponentRow[] rows)
        {
            var tree=new AssemblyComposition();
            var root=tree.Add(new ComponentRow { Kind=ComponentKind.Product, FileName="fixture.a3d" });
            foreach (var row in rows) tree.Add(row,root);
            return tree;
        }
        static StockPlan Plan(AssemblyComposition tree) => StockPlan.Make(
            tree.Positions.Select(r=>new ProductionItem(r)).ToArray(),tree.Rows,new ProductionOptions(),default);
        static AssemblyComposition Pair(string a,string b)
        {
            var solids=new[]{Body(21),Body(29)};
            BodyIdentity.Resolve(solids,match=>{ match[21].BodyShape=a; match[29].BodyShape=b; });
            return Add(solids);
        }
        foreach (bool reverse in new[]{false,true})
        {
            var sizes=Add(Body(21,reverse ? 671 : 436),Body(29,reverse ? 436 : 671));
            Check(Plan(sizes).Groups.Single().Positions.Sum(p=>p.Item.Millimeters*p.Quantity)==1107,
                "Body order cannot change the combined cutting length");
            var distinct=reverse ? Pair(next,first) : Pair(first,next);
            var plan=Plan(distinct);
            var report=BlankReportRow.Build(distinct.Positions.Select(r=>new ProductionItem(r)),default);
            Check(report.Count==2 && report.All(r=>r.Quantity==1 && r.Information().Contains("разная геометрия")),
                "The standalone blank list must preserve equal-weight conflicts and the reason for exclusion");
            Check(distinct.PositionCount==2 && plan.Missed==2 && plan.Bars==0 &&
                distinct.Positions.All(r=>r.Quantity==1 && r.GeometryConflict.Contains("разная геометрия")) &&
                plan.Notes.All(n=>n.Omitted && n.Note==n.Item.Row.GeometryConflict),
                "Verified different bodies stay addressable and cannot reach cutting under a shared designation");
            foreach (var body in distinct.Positions) Reject(body.RequireExportableGeometry);
            distinct.CheckCurrent(reverse ? Pair(next,first) : Pair(first,next));
            Reject(()=>distinct.CheckCurrent(Pair(first,reversed)));
        }
        var equal=Pair(first,Pocket(11,rotate:true));
        Check(equal.PositionCount==1 && equal.Root.Children.Single().BodyIds!.SetEquals(new[]{21,29}) &&
            equal.Positions.Single().Quantity==2 && Plan(equal).Groups.Single().Pieces==2,
            "Equal transformed solids share one row while retaining both native identities");
        Check(Pair(first,"").PositionCount==2 && Pair("","").PositionCount==2 &&
            Pair(first,reversed).PositionCount==2,"Unverified faces and a chiral mirror cannot silently merge");
        var separate=new[]{Body(21),Body(29)};
        separate[1].Marking="ПРБ.063";
        BodyIdentity.Resolve(separate,_=>throw new InvalidOperationException("Unnecessary collision read"));
        Check(Plan(Add(separate)).Groups.Single().Pieces==2,"Individual designations stay available without tessellation");
        Check(Add(Body(21),Body(21)).Positions.Single().Quantity==2,"Repeated occurrences of a shared body stay grouped");

        static ComponentRow Sheet(string file,string marking) => new()
        {
            Kind=ComponentKind.Part,FileName=file,Name="Проставка",Material="Лист 2х1250х2500;Ст3",
            Marking=marking,Sheet=true,Unfold=true,ModelThickness=2
        };
        var a=Sheet("shell-a.m3d","ФР.081");
        var b=Sheet("shell-b.m3d","ФР.081");
        var free=Sheet("shell-c.m3d","ФР.082");
        var source=new[]{a,b,free};
        Check(ProductionBatch.DuplicateCandidates(source,new[]{b}).SequenceEqual(new[]{a,b}) &&
            !ProductionBatch.DuplicateCandidates(source,new[]{free}).Any() &&
            !ProductionBatch.DuplicateCandidates(source,Array.Empty<ComponentRow>()).Any(),
            "A first export of one part must check all matching positions and leave other numbers alone");
        var full=new ProductionBatch(new ComponentRow{Kind=ComponentKind.Product},new[]{a,b,free});
        full.Items.Add(new ProductionItem(a){Geometry=first});
        full.Items.Add(new ProductionItem(b){Geometry=next});
        full.Items.Add(new ProductionItem(free){Geometry=reversed});
        full.CheckDuplicates();
        Check(!ProductionBatch.DuplicateCandidates(source,new[]{a}).Any(),
            "A confirmed conflict is not lost or remeasured on every attempt to write a file");
        var partial=new ProductionBatch(full.Product,new[]{a,b,free});
        partial.Items.Add(new ProductionItem(a));
        var conflict=partial.Review().Single().Issues.Where(i=>i.Level==IssueLevel.Error).ToArray();
        Check(conflict.Length==1 && conflict[0].Text==a.GeometryConflict && b.GeometryConflict.Length>0 &&
            free.GeometryConflict.Length==0 && ProductionBatch.CardIssue(partial.Items[0])==a.GeometryConflict,
            "A partial calculation must retain cross-file conflicts on both positions only");
        Reject(a.RequireExportableGeometry);
        Reject(b.RequireExportableGeometry);
        free.RequireExportableGeometry();
        var fresh=a.ForBranch(1);
        Check(fresh.GeometryConflict.Length==0,"A different composition must not inherit another selection's conflicts");
        var same=new ProductionBatch(full.Product);
        same.Items.Add(new ProductionItem(fresh){Geometry=first});
        same.Items.Add(new ProductionItem(b.ForBranch(1)){Geometry=first});
        same.CheckDuplicates();
        Check(same.Items.All(i=>i.Row.GeometryConflict.Length==0),"Equal verified solids under one code can be exported");
        Console.WriteLine("PASS: body shape, transformed duplicates, changed cut length, handedness and retained geometry conflicts.");
    }
}
