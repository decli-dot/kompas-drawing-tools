using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Xml.Linq;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckChamferProjection()
    {
        var d = new CuttingDxf();
        d.Line(0,0,10,0);
        d.Line(10,0,10,10);
        d.Line(10,10,5,10);
        d.Line(5,10,0,10);
        d.Line(0,10,0,0);
        // Projected crease across a corner, with a T junction on the right.
        d.Line(5,10,10,5);
        d.Line(1,1,2,1);
        d.Line(2,1,2,2);
        d.Line(2,2,1,2);
        d.Line(1,2,1,1);
        d.Bend(0,6,10,6);
        Check(d.HasBranches && !d.Closed && d.GapCount==0, "Projection with a chamfer branch");
        Check(d.FilterChamfers((a,b,c,e)=>false)==d,"Unconfirmed edges must remain");
        bool Inside(double x,double y) => x>0 && x<10 && y>0 && y<10;
        var clean = d.FilterChamfers((x,y,u,v)=>Inside(x,y) && Inside(u,v));
        Check(clean.Closed && !d.Closed && clean.Geometry.Count(c=>c.Style==CuttingDxf.Fold)==1 &&
            Math.Abs((FlatArea.Measure(clean)??0)*1e6-99)<1e-8, "Keep the outside, slot and bend axis");
        var crease=clean.Geometry.Single(c=>c.Chamfer);
        Check(crease.Style==CuttingDxf.Thin && crease.Layer=="CHAMFER" &&
            crease.Points.SequenceEqual(new[]{5d,10,10,5}) && crease.Transform(45,2,3).Chamfer,
            "Keep the full crease on the thin chamfer layer after rotation");

        // Only the bottom 2 mm of the vertical segment lie inside the material.
        var stepped=new CuttingDxf();
        stepped.Line(0,0,10,0);
        stepped.Line(10,0,10,3);
        stepped.Line(10,3,10,5);
        stepped.Line(10,5,5,5);
        stepped.Line(5,3,5,10);
        stepped.Line(5,10,0,10);
        stepped.Line(0,10,0,0);
        stepped.Line(5,3,10,3);
        bool InStep(double x,double y) => Inside(x,y) && (x<5 || y<5);
        var split=stepped.FilterChamfers((x,y,u,v)=>InStep(x,y) && InStep(u,v));
        Check(split.Closed && split.Geometry.Count(c=>c.Chamfer)==2 &&
            split.Geometry.Any(c=>c.Chamfer && c.Points.SequenceEqual(new[]{5d,3,5,5})) &&
            split.Geometry.Any(c=>c.Style==CuttingDxf.Cut && c.Points.SequenceEqual(new[]{5d,5,5,10})) &&
            Math.Abs((FlatArea.Measure(split)??0)*1e6-75)<1e-8,
            "Split at the T junction without changing the cut or losing the inner segment");
        var gap = new CuttingDxf();
        gap.Line(0,0,20,0);
        gap.Line(20,0,20,10);
        gap.Line(20,10,0,10);
        Check(gap.GapCount==1 && !gap.FilterChamfers((a,b,c,e)=>true).Closed,"Never bridge a gap");
        gap.Line(3,2,5,6);
        Check(gap.GapCount==2 && !gap.Closed, "Do not recover multiple unmatched pairs");

        // Two branches joined by an internal circular arc crossing zero.
        // Preserve the separate round cutout even if the probe reports metal.
        var arc = new CuttingDxf();
        arc.Line(0,0,10,0);
        arc.Line(10,0,10,10);
        arc.Line(10,10,0,10);
        arc.Line(0,10,0,0);
        arc.Arc(0,5,5,270,90,false);
        arc.Arc(8,5,1,0,180,false);
        arc.Arc(8,5,1,180,0,false);
        Check(arc.FilterChamfers((x,y,u,v)=>Inside(x,y) && Inside(u,v) && y>=5)==arc,
            "One-sided or partial evidence must keep the arc");
        var kept = arc.FilterChamfers((x,y,u,v)=>Inside(x,y) && Inside(u,v));
        Check(kept.Closed && kept.Geometry.Count(c=>c.Kind=="ARC" && c.Points[2]==1)==2 &&
            Math.Abs((FlatArea.Measure(kept)??0)*1e6-(100-Math.PI))<1e-8, "Keep the circular cutout");
        var inner=kept.Geometry.Single(c=>c.Chamfer);
        Check(inner.Kind=="ARC" && inner.Style==CuttingDxf.Thin && inner.Points.SequenceEqual(new[]{0d,5,5,270,90}),
            "Retain the exact circular arc on the chamfer layer");
    }

    private static void CheckSheetProjectionEvidence()
    {
        // The same two circles describe either a real annulus or the rim
        // of a double bevel. Never decide which from the radii alone.
        var disk=new CuttingDxf();
        disk.Circle(0,0,44);
        disk.Circle(0,0,43);
        bool Rim(double x,double y,double u,double v) =>
            Math.Abs(Math.Sqrt(x*x+y*y)-43)<.01 && Math.Abs(Math.Sqrt(u*u+v*v)-43)<.01;
        Check(KompasAssembly.CheckClosedChamfers(disk,Rim,()=>1)==disk &&
            KompasAssembly.CheckClosedChamfers(disk,(x,y,u,v)=>false,()=>1)==disk,
            "Preserve a real through opening and the circular cut");
        var bevel=KompasAssembly.CheckClosedChamfers(disk,Rim,()=>0);
        Check(bevel.HasChamferLines && bevel.Geometry.Count(c=>c.Style==CuttingDxf.Cut)==1 &&
            bevel.Geometry.Single(c=>c.Chamfer).Kind=="CIRCLE" &&
            Math.Abs(FlatArea.Measure(bevel)!.Value*1e6-Math.PI*44*44)<1e-6 &&
            !disk.HasChamferLines,"A confirmed rim is a thin circle, not a second cut");
        disk.Circle(0,0,11);
        var ring=KompasAssembly.CheckClosedChamfers(disk,Rim,()=>1);
        Check(ring.CutIssue=="" && ring.Geometry.Where(c=>c.Style==CuttingDxf.Cut)
            .Select(c=>c.Points[2]).SequenceEqual(new[]{44d,11d}),"Keep the true central opening");
        ring.HideChamferLines();
        Check(ring.HasChamferLines && ring.Geometry.Count==2 && ring.Closed && ring.CutIssue=="",
            "Hiding the rim changes only the annotation");
        bool Stopped(int? count)
        {
            try { KompasAssembly.CheckClosedChamfers(disk,Rim,()=>count); return false; }
            catch (UserInputException e) { return e.Message.Contains("фаску"); }
        }
        Check(Stopped(null) && Stopped(0),"An unverifiable opening count must block the blank");
        bool Blocked(CuttingDxf stock,Func<double,double,double,double,bool> probe,int holes)
        {
            try { KompasAssembly.CheckClosedChamfers(stock,probe,()=>holes); return false; }
            catch (UserInputException e) { return e.Message.Contains("фаску"); }
        }
        foreach (int side in new[]{1,-1})
            Check(Blocked(disk,(x,y,u,v)=>side*x>0 && Rim(x,y,u,v),1),
                "A partial rim on either side of a circle must not become a through cut");
        Check(Blocked(disk,(x,y,u,v)=>false,1),
            "Missing every rim probe cannot turn an extra ring into a through opening");
        Check(KompasAssembly.CheckClosedChamfers(disk,(x,y,u,v)=>throw new Exception("Unexpected probing"),
            ()=>2)==disk,"Verified through holes do not require face picking");

        var oval=new CuttingDxf();
        foreach (var r in new[]{18d,17d})
        {
            oval.Line(0,-r,50,-r);
            oval.Arc(50,0,r,270,90,false);
            oval.Line(50,r,0,r);
            oval.Arc(0,0,r,90,270,false);
        }
        bool Inside(double x,double y)
        {
            double dx=x<0 ? -x : x>50 ? x-50 : 0;
            return dx*dx+y*y<18*18;
        }
        foreach (int side in new[]{1,-1})
            Check(Blocked(oval,(x,y,u,v)=>side*y>16.9 && x>1 && x<49,0),
                "An incomplete rim cannot depend on the first edge of the oval");
        Check(Blocked(oval,(x,y,u,v)=>false,0),"An extra oval must be explained by material, not its outline");
        var pending=KompasAssembly.CheckClosedChamfers(oval,(x,y,u,v)=>false,()=>0,checkFormingsNext:true);
        Check(pending==oval && KompasAssembly.CheckFormingContours(pending,0,(x,y,u,v)=>Inside(x,y)&&Inside(u,v))
            .Geometry.Count==4,"A confirmed closed forming uses its own contour test");
        var outline=KompasAssembly.CheckClosedChamfers(oval,(x,y,u,v)=>Inside(x,y)&&Inside(u,v),()=>0);
        Check(outline.Geometry.Count(c=>c.Chamfer)==4 && outline.Geometry.Count(c=>c.Style==CuttingDxf.Cut)==4 &&
            outline.Geometry.Count(c=>c.Chamfer && c.Kind=="ARC")==2 &&
            Math.Abs(FlatArea.Measure(outline)!.Value*1e6-(50*36+Math.PI*18*18))<1e-6,
            "Joined straight and circular rims form one complete thin path");

        PlateBlank.Plane Side(double area,double x)=>new(area,
            new[]{0d,1,0,0, 0,0,1,0, 1,0,0,0, x,0,0,1});
        PlateBlank.Plane Skin(double area,double z)=>new(area,
            new[]{1d,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,z,1});
        var planes=new[]{Side(150,-15),Side(150,-12),Side(150,12),Side(150,15),Skin(91,6),Skin(91,9)};
        Check(KompasAssembly.SheetSkin(planes,3)==4 && KompasAssembly.SheetSkin(planes,2)==-1 &&
            KompasAssembly.SheetSkin(planes,double.NaN)==-1,"A parallel internal slot is not the stock gauge");
        var square=new[]{Side(100,0),Side(100,3),Skin(100,0),Skin(100,3)};
        Check(KompasAssembly.SheetSkin(planes,3,unique:true)==4 &&
            KompasAssembly.SheetSkin(square,3,unique:true)==-1,
            "A missing saved view requires exactly one possible sheet normal");
        Check(KompasAssembly.SameSheetArea(9200,9200.00002) &&
            !KompasAssembly.SameSheetArea(105,9200) && !KompasAssembly.SameSheetArea(0,0),
            "The cut must match the unfolded solid");
        var inputs=new FlatParameters { Faces=new[]{(false,44d),(true,54d)} };
        Check(inputs.MatchesFaces(new[]{(false,44d),(true,54.000001)}) &&
            !inputs.MatchesFaces(new[]{(false,44d)}) && !inputs.MatchesFaces(new[]{(true,44d),(true,54d)}) &&
            !inputs.MatchesFaces(new[]{(false,45d),(true,53d)}),"Same total area is insufficient");

        var sheet=new ComponentRow { Kind=ComponentKind.Part,Sheet=true,Occurrence=new PartOccurrence("",false),
            Material="Лист 3;Ст3",Amount=new MaterialAmount(null,.000003),ModelThickness=3 };
        Check(sheet.HasSheetVolume,"Check volume for inserted sheet");
        foreach (var change in new Action<ComponentRow>[] { r=>r.Occurrence=null,r=>r.Sheet=false,r=>r.HasBodies=true,
            r=>r.Kind=ComponentKind.Body,r=>r.RolledShell=true,r=>r.Amount=default,r=>r.HasLouvers=true })
        {
            var alternate=sheet.ForBranch(1);
            change(alternate);
            Check(!alternate.HasSheetVolume,"Unrelated model in sheet comparison");
        }
        var group=new AssemblyComposition();
        var entry=group.Add(sheet.ForBranch(1)).Item;
        group.Add(sheet.ForBranch(1));
        Check(entry.Quantity==2 && entry.Problem.Length==0 && entry.CanDxf,"Identical sheet occurrences share the blank");
        var different=sheet.ForBranch(1);
        different.Amount=new MaterialAmount(null,.000002);
        var updated=new AssemblyComposition();
        updated.Add(different.ForBranch(2));
        bool changed=false;
        try { group.CheckCurrent(updated); } catch (UserInputException) { changed=true; }
        Check(changed,"A changed occurrence must invalidate the previous cut");
        group.Add(different);
        Check(entry.Quantity==3 && entry.Problem.Contains("объём") && !entry.CanDxf,
            "Do not multiply one DXF across two different insertion volumes");
        Console.WriteLine("PASS: projection orientation, insertion, closed chamfer rims and genuine through cuts.");
    }

    private static void CheckBendEdges()
    {
        // The local X axis of this view points against model X. Its origin
        // is shifted 15 mm along model X and depth must not change XY.
        var plane = new PlateBlank.Plane(0,new double[]{-1,0,0,0, 0,0,1,0, 0,1,0,0, 15,0,0,1});
        var point = plane.Project(-15,4,242);
        Check(point.X==30 && point.Y==242 && point.Z==4, "Project into the translated unfold frame");

        var d = new CuttingDxf();
        d.Line(0,0,10,0);
        d.Line(10,0,10,10);
        d.Line(8,8,2,8);
        d.Line(0,10,0,0);
        d.Bend(1,0,1,8.5);
        d.Bend(9,0,9,8.5);
        CuttingDxf.Curve Edge(double a,double b) => new("SPLINE",CuttingDxf.Cut,
            new[]{a,10,(a+b)/2,8,b,8},new[]{1d,1,1},new[]{0d,0,0,1,1,1});
        var left = (Edge(0,2),(1d,8.5));
        var right = (Edge(10,8),(9d,8.5));
        Reject(()=>d.RestoreBendEdges(new[]{left}));
        Reject(()=>d.RestoreBendEdges(new[]{left,right,left}));
        Reject(()=>d.RestoreBendEdges(new[]{left,(Edge(0,8),right.Item2)}));
        Reject(()=>d.RestoreBendEdges(new[]{left,(right.Item1,left.Item2)}));
        Check(d.GapCount==2 && !d.HasFreeformSplines, "Reject incomplete or ambiguous matches together");
        d.RestoreBendEdges(new[]{right,left});
        Check(d.Closed && d.Geometry.Count(c=>c.Kind=="SPLINE")==2 &&
            d.Geometry.Count(c=>c.Style==CuttingDxf.Fold)==2,"Two verified bend edges close the same outline");
    }

    private static void CheckEllipseArcs()
    {
        const double rad = Math.PI / 180;
        // Independent v23 points on a projected bend relief and its mirror.
        foreach (int side in new[] { -1, 1 })
        {
            var d = new CuttingDxf();
            d.EllipseArc(791.728673055543, side*28.846522227504, 5.023125473256, 5, side*5.5,
                side < 0 ? Math.PI/2 : 3*Math.PI/2, side < 0 ? 0 : 2*Math.PI, side > 0);
            var curve = d.Geometry.Single();
            var p = SheetLayout.Sample(curve).ToArray();
            bool On((double X, double Y) point, double x, double y) =>
                Math.Abs(point.X-x) < 1e-8 && Math.Abs(point.Y-side*y) < 1e-8;
            Check(curve.Kind == "SPLINE" && curve.Weights.Length == 3 &&
                Math.Abs(curve.Weights[1]-Math.Sqrt(.5)) < 1e-12 &&
                On(p[0],792.207901818144,23.869541235668) &&
                On(p[p.Length/2],795.603072869250,25.667698413012) &&
                On(p.Last(),796.728673055543,29.327967468491) && !d.Closed,
                "Rotated ellipse arc must pass through the native endpoints and midpoint");
        }

        foreach (var (start, end, sweep) in new[] { (330d,40d,70d), (330,40,-290), (30,280,250),
                     (30,-80,-110), (0,180,180), (355,355.2,-359.8), (355,355.2,.2), (270,360,90) })
        {
            var flat = new CuttingDxf();
            flat.EllipseArc(51.2,-28.5,24,7,23,start*rad,end*rad,sweep>0);
            var curve = flat.Geometry.Single();
            double c=Math.Cos(23*rad), s=Math.Sin(23*rad), previous=start*rad, travel=0;
            foreach (var (x,y) in SheetLayout.Sample(curve))
            {
                double u=((x-51.2)*c+(y+28.5)*s)/24, v=(-(x-51.2)*s+(y+28.5)*c)/7;
                double t=Math.Atan2(v,u);
                travel+=Math.Atan2(Math.Sin(t-previous),Math.Cos(t-previous));
                previous=t;
                Check(Math.Abs(u*u+v*v-1)<1e-10,"Off-ellipse sample");
            }
            Check(Math.Abs(travel-sweep*rad)<1e-10 && curve.Weights.All(w=>w>=.707 && w<=1),
                "Wrong direction, major arc or wrap at zero");
            var points=curve.Points;
            flat.Line(points[points.Length-2],points.Last(),points[0],points[1]);
            double area=24*7*.5*Math.Abs(sweep*rad-Math.Sin(sweep*rad));
            bool Correct(CuttingDxf f) => f.Closed && FlatArea.Measure(f) is double net && Math.Abs(net*1e6-area)<1e-8;
            Check(Correct(flat),"Area of a translated elliptical segment");
            flat.Bend(40,-31,42,-31);
            var result=new ExportResult();
            result.Bends.Add(new KompasAssembly.BendLocation(flat.Geometry.Last().Points,false,90,2,Vector3.Zero,Vector3.UnitX));
            var reflected=KompasAssembly.PreferInward(flat,result);
            Check(reflected!=flat && Correct(reflected),"Area after reflection of an elliptic arc");
        }
        Reject(()=>new CuttingDxf().EllipseArc(0,0,0,1,0,0,1,true));
        Reject(()=>new CuttingDxf().EllipseArc(0,0,2,1,0,0,0,false));
        Reject(()=>new CuttingDxf().EllipseArc(0,0,2,1,0,0,2*Math.PI,true));
        Reject(()=>new CuttingDxf().EllipseArc(0,0,2,1,0,0,double.NaN,true));
    }

    private static void CheckSymmetricBlank()
    {
        var row=new ComponentRow {
            Kind=ComponentKind.Part, Marking="ОБР.203 МД", ModelNumber="ОБР.203",
            Occurrence=new PartOccurrence("ОБР.203",true), Sheet=true, HasBends=true,
            Material="Лист 3", ModelThickness=3, Embodiment=0
        };
        bool Eligible() => KompasAssembly.CanCheckReflectedBlank(new ExportChoice(row,false,true));
        Check(Eligible(),"Only an exact coded sheet insertion can request a symmetry proof");
        row.Embodiment=1;
        Check(!Eligible(),"Never bypass an alternate embodiment");
        row.Embodiment=0;
        row.ModelNumber=null;
        Check(!Eligible(),"A local number cannot stand in for a coded source");
        row.ModelNumber="ОБР.203";
        row.AssemblyMachining=true;
        Check(!Eligible(),"Assembly processing excludes the symmetry exception");
        row.AssemblyMachining=false;
        row.ProfileKey="Flat";
        Check(row.CanDxf && !Eligible(),"A fitted solid contour skips the unfold and cannot prove symmetry");
        row.ProfileKey=null;
        row.HasSheetChamfers=true;
        Check(!Eligible(),"A chamfer can distinguish the two sides");

        var flat=new CuttingDxf();
        flat.Line(0,0,30,0);
        flat.Line(30,0,30,20);
        flat.Line(30,20,0,20);
        flat.Line(0,20,0,0);
        flat.Circle(7,10,1.5); // Symmetric only across the horizontal midline.
        flat.Bend(0,5,30,5);
        flat.Bend(30,15,0,15);
        var axes=flat.Geometry.Where(c=>c.Style==CuttingDxf.Fold).ToArray();
        KompasAssembly.BendLocation Bend(int index,bool inward=true,double sweep=60,double? radius=3) =>
            new(axes[index].Points,inward,sweep,radius,default,default);
        bool Same(KompasAssembly.BendLocation other) => FlatComparison.SymmetricBlank(flat,new[] {Bend(0),other});
        Check(Same(Bend(1)) && !Same(Bend(1,false)) && !Same(Bend(1,sweep:61)) &&
            !Same(Bend(1,radius:4)) && !Same(Bend(1,radius:null)) && !Same(Bend(0)) &&
            !FlatComparison.SymmetricBlank(flat,new[] {Bend(0)}),
            "Match every bend with direction, angle, radius and axis");
        flat.Circle(11,9.9,1);
        Check(!Same(Bend(1)),"A shifted hole must prevent a symmetric sheet export");
    }

    private static void CheckSplitSheetEdges()
    {
        var w=new[] {1d,1d,1d};
        var u=new[] {0d,0d,0d,1d,1d,1d};
        var longEdge=new[] {0d,8d,3d,10d,6d,8d};
        var shortEdge=new[] {6d,8d,9d,10d,12d,8d};
        UnfoldBoundary Skin(double z,double shift=0,double area=104,bool reverse=false)
        {
            var skin=new UnfoldBoundary();
            skin.BeginFace(area,z);
            skin.Line((0,0),(12,0));
            skin.Line((12,0),(12,8));
            skin.Line((0,8),(0,0));
            void Curve(double[] edge,double by)
            {
                var p=(double[])edge.Clone();
                p[3]+=by;
                if (reverse) (p[0],p[1],p[4],p[5])=(p[4],p[5],p[0],p[1]);
                skin.Profile.Flat.Spline(p,w,u);
            }
            Curve(longEdge,shift);
            Curve(shortEdge,-shift);
            return skin;
        }
        CuttingDxf View(bool rotate=false)
        {
            var d=new CuttingDxf();
            void Line(double x,double y,double a,double b)
            {
                if (rotate) d.Line(27-x,35-y,27-a,35-b);
                else d.Line(x,y,a,b);
            }
            Line(0,0,12,0);
            Line(12,0,12,8);
            Line(0,8,0,0);
            if (rotate) d.Bend(27,31,15,31);
            else d.Bend(0,4,12,4);
            return d;
        }
        var hint=new CuttingDxf.Curve("SPLINE",CuttingDxf.Cut,longEdge,w,u);
        foreach (bool rotate in new[] {false,true})
        {
            var view=View(rotate);
            var pending=rotate ? new[] {hint.Transform(180,27,35)} : Array.Empty<CuttingDxf.Curve>();
            UnfoldBoundary.RestoreChains(view,Skin(0),Skin(-2,reverse:true),2,pending,rotate,default);
            Check(view.Closed && view.Geometry.Count(c=>c.Kind=="SPLINE")==2 &&
                view.Geometry.Count(c=>c.Style==CuttingDxf.Fold)==1 &&
                FlatArea.Measure(view) is double area && Math.Abs(area*1e6-104)<.001,
                "Restore two connected native splines, including a saved rotated view");
        }
        void Fails(UnfoldBoundary other,CuttingDxf view,params CuttingDxf.Curve[] pending) =>
            Reject(()=>UnfoldBoundary.RestoreChains(view,Skin(0),other,2,pending,false,default));
        Fails(Skin(2.01),View());
        Fails(Skin(2,area:105),View());
        Fails(Skin(2,shift:.25),View()); // Same area and endpoints, different path.
        Fails(Skin(2),View(),hint.Transform(0,.01,0));
        var extra=View();
        extra.Circle(6,3,.5);
        Fails(Skin(2),extra);
    }

    private static void CheckUnfoldBoundary()
    {
        CheckSplitSheetEdges();
        CheckSymmetricBlank();
        var skin=new UnfoldBoundary();
        skin.BeginFace(100,2);
        skin.Line((0,0),(10,0));
        skin.Line((10,0),(10,10));
        skin.Line((10,10),(0,10));
        skin.Line((0,10),(0,0));
        skin.BeginFace(100,2);
        skin.Line((10,10),(10,0));
        skin.Line((10,0),(20,0));
        skin.Line((20,0),(20,10));
        skin.Line((20,10),(10,10));
        var view=new CuttingDxf();
        view.Line(0,0,10,0);
        view.Line(20,0,10,0);
        view.Line(20,0,20,10);
        view.Line(20,10,10,10);
        view.Line(10,10,0,10);
        view.Line(0,10,0,0);
        view.Line(3,1,14,1);
        skin.RearLine((14,1),(3,1));
        view.Bend(10,0,10,10);
        var flat=skin.Outline(view);
        skin.Verify(flat);
        Check(flat.Closed && flat.Geometry.Count(c=>c.Style==CuttingDxf.Cut)==6 &&
            flat.Geometry.Count(c=>c.Style==CuttingDxf.Fold)==1,"Retain the axis, discard only the shared seam");
        Reject(()=>skin.Line((10,0),(10,10)));
        Reject(()=>skin.BeginFace(1,2.01));
        flat.Circle(15,5,1);
        Reject(()=>skin.Verify(flat));
        var cap=new CuttingDxf();
        cap.Line(0,0,40,0);
        cap.Line(40,0,40,10);
        cap.Line(40,10,0,10);
        cap.Line(0,10,0,0);
        var points=new[]{(0d,0d),(40d,0d),(40d,10d),(0d,10d),(2d,1d)};
        Check(KompasAssembly.CoversChamferedBody(cap,400,points) &&
            !KompasAssembly.CoversChamferedBody(cap,398,points) &&
            !KompasAssembly.CoversChamferedBody(cap,400,points.Append((40.5,1d)).ToArray()),
            "Only a cap containing all the vertices can define one-sided chamfer stock");
        cap.Circle(12,5,2);
        Check(!KompasAssembly.CoversChamferedBody(cap,400-4*Math.PI,points),"Reject nested cuts in chamfer stock");
    }

    private static void CheckFlatParameters()
    {
        var template=new FlatParameters();
        Check(!template.Matches(new FlatParameters()) && !template.Add(" ",3,10) &&
            !template.Add("width",3,double.NaN) && !template.Add("width",3,double.NegativeInfinity),
            "Incomplete input sets cannot confirm an insertion");
        Check(template.Add("width",3,22.75) && template.Add("count",2,3) &&
            !template.Add("width",3,42) && template.Count==2,"Duplicate input names");
        Check(template.TryValue("width",3,12,out var change) && change==22.75 &&
            template.TryValue("width",3,22.75,out var same) && same==null &&
            template.TryValue("count",2,3,out same) && same==null,
            "Only direct numeric changes are needed");
        Check(!template.TryValue("length",3,22.75,out _) && !template.TryValue("width",4,22.75,out _) &&
            !template.TryValue("width",3,double.NaN,out _) && !template.TryValue("count",2,2,out _),
            "Unexpected variable, type, value or discrete change");
        var observed=new FlatParameters();
        observed.Add("count",2,3);
        Check(!template.Matches(observed),"Missing parameter");
        observed.Add("width",3,22.75);
        Check(template.Matches(observed),"Order-independent comparison after a rebuild");
        observed.Add("extra",3,17);
        Check(!template.Matches(observed),"Unrelated template parameters");
        var changed=new FlatParameters();
        changed.Add("count",2,3);
        changed.Add("width",3,22.76);
        Check(!template.Matches(changed),"Rebuild did not apply the requested value");
        Check(FlatParameters.Literal("2,45") && FlatParameters.Literal("9.1E-3") &&
            !FlatParameters.Literal(null) && !FlatParameters.Literal("12 + 6") &&
            !FlatParameters.Literal("d1") && !FlatParameters.Literal("NaN"),"Leave formulas and links intact");
        Check(FlatParameters.SameVolume(3.7e-6,3.70000001e-6) &&
            !FlatParameters.SameVolume(3.7e-6,3.8e-6) && !FlatParameters.SameVolume(null,null) &&
            !FlatParameters.SameVolume(0,0),"Both volumes must be available and agree");

        var plate=new ComponentRow { Kind=ComponentKind.Part, Material="Сталь 10", ProfileKey="verified",
            Amount=new MaterialAmount(0.03,3.7e-6), PartPath=new[] { 2, 0 }, Occurrence=new PartOccurrence("",false) };
        plate.ConfirmFlatMaterial(2.5);
        Check(KompasAssembly.CanFitFlat(plate),"Measured flat insertion");
        foreach (var changeRow in new Action<ComponentRow>[] { r=>r.Occurrence=null, r=>r.Embodiment=1,
            r=>r.AssemblyMachining=true, r=>r.HasBodies=true, r=>r.SourceChanged=true, r=>r.Sheet=true,
            r=>r.PartiallyLoaded=true, r=>r.MissingLink=true, r=>r.Amount=default,
            r=>r.PartPath=Array.Empty<int>(), r=>r.ProfileKey="Chamfer/test", r=>r.ProfileKey=null })
        {
            var alternate=plate.ForBranch(1);
            changeRow(alternate);
            Check(!KompasAssembly.CanFitFlat(alternate),"No fitting for an unverified or modified model");
        }
    }

    private static void CheckSolidProfiles()
    {
        CheckEllipseArcs();
        CheckChamferProjection();
        CheckSheetProjectionEvidence();
        CheckBendEdges();
        CheckUnfoldBoundary();
        CheckFlatParameters();
        // The back face traverses the same lines and semicircle backwards.
        SolidProfile Make(bool reverse, double holeX = 15)
        {
            var p = new SolidProfile();
            if (reverse)
            {
                p.Circle((holeX, 10), 3);
                p.Arc((40, 10), 10, (40, 20), (50, 10), (40, 0));
                p.Line((40, 0), (0, 0));
                p.Line((0, 0), (0, 20));
                p.Line((0, 20), (40, 20));
            }
            else
            {
                p.Line((0, 0), (40, 0));
                p.Line((40, 20), (0, 20));
                p.Line((0, 20), (0, 0));
                p.Arc((40, 10), 10, (40, 0), (50, 10), (40, 20));
                p.Circle((holeX, 10), 3);
            }
            return p;
        }
        var front = Make(false);
        var back = Make(true);
        double area = 800 + 41 * Math.PI;
        Check(front.Check(back, area, area, 3, area * 3e-9) == "", "Reversed through cut");
        Check(front.Check(Make(true, 16), area, area, 3, area * 3e-9) != "", "Shifted hole");
        Check(front.Check(back, area, area, 3, area * 2e-9) != "" &&
            front.Check(back, area, area, 3, null) != "", "Missing or inconsistent volume");
        Check(front.Check(back, area, area + 1, 3, area * 3e-9) != "", "Blind pocket");
        var floor = new SolidProfile();
        floor.Line((0,0),(1240,0));
        floor.Line((1240,0),(1240,2474));
        floor.Line((1240,2474),(0,2474));
        floor.Line((0,2474),(0,0));
        const double floorArea = 1240 * 2474, floorM3 = floorArea * 4e-9, otherM3 = 12128360e-9;
        Check(floor.Check(floor, floorArea, floorArea, 4, otherM3, floorM3) == "" &&
            floor.Check(floor, floorArea, floorArea, 4, otherM3) != "" &&
            floor.Check(floor, floorArea, floorArea, 4, otherM3, otherM3) != "" &&
            floor.Check(floor, floorArea, floorArea, 4, null, floorM3) != "" &&
            floor.Check(floor, floorArea, floorArea, 3, otherM3, floorM3) != "" &&
            floor.Check(floor, floorArea, floorArea - 1, 4, otherM3, floorM3) != "" &&
            front.Check(Make(true, 16), area, area, 3, area * 2e-9, area * 3e-9) != "",
            "Single-part volume only corroborates two matching faces and the measured depth");
        back.Line((100,100), (130,100));
        Check(front.Check(back, area, area, 3, area * 3e-9) != "", "Unclosed reverse face");

        var a = Make(false);
        var b = Make(true);
        a.Ellipse((30, 10), (35, 10), (30, 13), 3, 5);
        b.Ellipse((30, 10), (30, 7), (25, 10), 5, 3);
        double net = area - 15 * Math.PI;
        Check(a.Check(b, net, net, 2, net * 2e-9) == "", "Reversed elliptical hole");
        var ellipse = a.Flat.Geometry.Single(c => c.Kind == "SPLINE");
        Check(ellipse.Weights.Length == 9 && SheetLayout.Sample(ellipse).All(p =>
            Math.Abs(Math.Pow((p.X-30)/5,2) + Math.Pow((p.Y-10)/3,2) - 1) < 1e-10),
            "Ellipse must be an exact rational spline");
        var data = new AssemblyComposition();
        var root = data.Add(new ComponentRow { Kind=ComponentKind.Product });
        var row = data.Add(new ComponentRow { Kind=ComponentKind.Part, Material="Лист 2", ProfileKey=a.Key }, root).Item;
        Check(row.CanDxf && !row.Sheet && row.AvailableOptions == (ExportOptions.Mark | ExportOptions.DebugFragment),
            "Solid profile should allow marking and FRW without bending options");
        var changed = row.ForBranch(1);
        changed.ProfileKey = front.Key;
        data.Add(changed, root);
        Check(!row.CanDxf && row.FlatIssue != "", "Conflicting cuts on repeated bodies");
    }

    private static void CheckSpecificationReview(string folder)
    {
        var model = new SpecificationRows();
        var drawing = new SpecificationRows();
        model.Add(35, "50", "", "ВМ-50", "", "22,4 кг");
        drawing.Add(35, "50", "", "ВМ-50", "22.4", "кг");
        Check(!model.Differences(drawing).Any(), "Material amount in the note was missed");
        drawing.Add(35, "51", "", "ВМ-50", "", "1 кг");
        Check(model.Differences(drawing).Single().Contains("23,4 кг"), "Note quantity was not accumulated");

        model = new SpecificationRows();
        drawing = new SpecificationRows();
        model.Add(30, "3", "T.003$|$|", "Труба", "6", "");
        drawing.Add(20, "4", "T.003", "Труба", "6", "");
        string moved = model.Differences(drawing).Single();
        Check(moved.Contains("30 → CDW 20") && moved.Contains("A3D 6 · CDW 6") && !moved.Contains("нет строки"),
            "Section mismatch presented as missing parts");
        model.Add(25,"8","", @"Шайба C 12..\..\Users\Private\part.m3d", "1", "");
        Check(!string.Join("",model.Differences(drawing)).Contains("Private"), "A path leaked into the report");
        model.Add(35,"6","","Материал","","лист 20х25");
        Check(model.Differences(drawing).Any(d => d.Contains("количество не указано") && d.Contains("лист 20х25")),
            "Free-form note mistaken for a material amount");

        string root = Directory.CreateDirectory(Path.Combine(folder, "spec-fixture")).FullName;
        void Add(string path)
        {
            string file = Path.Combine(root,path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "");
        }
        try
        {
            Add(@"КД\Бак\Т.001 СБ _ Бак.cdw");
            Add(@"КД\100.20.300.400.000СБ - Трубопровод.cdw");
            Add(@"КД\100.20.300.400.000-01ЭСБ - Другое исполнение.cdw");
            Add(@"КД\Т.001-01 _ Исполнение.cdw");
            Add(@"КД\Т.0010 - Другое.cdw");
            Add(@"архив\Т.001 - Старая копия.cdw");
            Add(@"КД\Т.002 _ Крышка.cdw");
            Add(@"Т.002 - Другая копия.cdw");
            var index = new SpecificationDrawings();
            index.Scan(root,default);
            Check(index.Find("Т.001").Single().EndsWith("СБ _ Бак.cdw") &&
                index.Find("100.20.300.400.000").Single().EndsWith("СБ - Трубопровод.cdw") &&
                index.Find("100.20.300.400.000-01").Length==1 &&
                index.Find("Т.002").Length == 2 && index.Find("Т.003").Length == 0, "Unsafe CDW search");
        }
        finally { Directory.Delete(root, true); }
    }

    private static void CheckTubePassage()
    {
        // With 4k+2 segments the polygon reaches the extrema of only one
        // diameter. Model a complete tube and a solid cylinder after rebuild.
        PreviewMesh Mesh(int segments,int axis,float length,float bore)
        {
            var mesh=new PreviewMesh();
            foreach (float radius in bore>0 ? new[]{44.5f,bore} : new[]{44.5f})
            foreach (float z in new[]{0f,length})
            for (int i=0;i<segments;i++)
            {
                double a=2*Math.PI*i/segments;
                float x=(float)(radius*Math.Cos(a)), y=(float)(radius*Math.Sin(a));
                mesh.Points.Add(axis==0 ? new Vector3(z,x,y) : axis==1 ? new Vector3(y,z,x) : new Vector3(x,y,z));
            }
            for (int i=0;i<segments;i++)
            {
                int j=(i+1)%segments;
                void Strip(int a,int b) => mesh.Indices.AddRange(new[]{a+i,a+j,b+j,a+i,b+j,b+i});
                Strip(0,segments);
                if (bore>0)
                {
                    Strip(3*segments,2*segments);
                    Strip(2*segments,0);
                    Strip(segments,3*segments);
                }
                else if (i>0 && j>0)
                    mesh.Indices.AddRange(new[]{0,j,i,segments,segments+i,segments+j});
            }
            return mesh;
        }
        foreach (int segments in new[]{48,50,64,82,90,96})
        for (int axis=0;axis<3;axis++)
        foreach (int length in new[]{20,200})
        {
            var source=Mesh(segments,axis,length,41);
            source.CheckPassage(Mesh(segments+2,axis,length,40),ExportOptions.RemoveChamfers);
            try { source.CheckPassage(Mesh(segments,axis,length,0),ExportOptions.RemoveThreads); }
            catch (BlockedPassageException) { continue; }
            throw new InvalidOperationException($"Capped tube accepted: segments={segments}, axis={axis}, length={length}");
        }
        Console.WriteLine("PASS: open and capped tube meshes across six tessellations, three axes and two lengths.");
    }

    private static void CheckFabrication(string folder)
    {
        CheckTubePassage();
        CheckSolidProfiles();
        CheckBendSide();
        CheckFlanges(folder);
        CheckSpecificationReview(folder);
        CheckBlankAndAnalysis(folder);
        foreach (string sign in new[] { "x", "Х", "×", "х", "X" })
        {
            var plate = PlateBlank.Parse($"Пластина@/Лист$d2,5х1500х3000$@/ 40,5{sign}120.5 S = 2,5 мм");
            Check(plate != null && plate.Length == 40.5 && plate.Width == 120.5 &&
                plate.Thickness == 2.5 && plate.Outline().Closed, "Stock format confused with plate, or swapped axes");
        }
        foreach (string invalid in new[] { "Лист 2х1500х3000", "X@/L = 34 мм", "X@/0x10 S=1",
            "X@/10x10 S=0", "X@/10x10 S=1@/other", "X@/10x10 S=1.2.3", "X@/10x10" })
            Check(PlateBlank.Parse(invalid) == null, "Unsafe plate name " + invalid);

        var blank = PlateBlank.Parse("Пластина@/Лист@/120 x 80 S=2")!;
        Check(blank.Fits(80,120,2) && blank.Fits(120,80,2) && !blank.Fits(80,120,3) &&
            !blank.Fits(80,119.99,2), "Profile dimensions must match the structural plate data");
        int frameReads=0;
        var side=new PlateBlank.Plane(20, (0,1,0), () =>
        {
            frameReads++;
            return new double[]{1,0,0,0, 0,0,-1,0, 0,1,0,0, 2,3,1,1};
        });
        var cap=new PlateBlank.Plane(100, new double[]{1,0,0,0, 0,1,0,0, 0,0,1,0, 1,5,0,1});
        Check(side.Alignment(cap)==0 && frameReads==0,"Comparing face normals must not load extra placements");
        var sameFace=side;
        Check(side.Distance(cap)==2 && sameFace.Project(2,4,1).Z==1 && frameReads==1,
            "An offset and a projection on the same face use the exact frame once");
        var planes = new List<PlateBlank.Plane>();
        void Pair(int axis, double distance, double area)
        {
            foreach (double offset in new[] { 0, distance })
            {
                var m = new double[16];
                m[8+axis] = offset == 0 ? -1 : 1;
                m[12+axis] = 123 + offset;
                planes.Add(new PlateBlank.Plane(area, m));
            }
        }
        Pair(0,80,240);
        Pair(1,2,9600);
        Pair(2,120,160);
        Check(blank.Matches(planes, 6, .0000192) && !blank.Matches(planes, 7, .0000192) &&
            !blank.Matches(planes, 6, .0000191) && !blank.Matches(planes, 6, null) &&
            !PlateBlank.Parse("X@/60х160 S=2")!.Matches(planes, 6, .0000192),
            "A caption or a bounding box cannot certify a plate");
        var tree = new AssemblyComposition();
        var root = tree.Add(new ComponentRow { Kind = ComponentKind.Product });
        var first = new ComponentRow { Kind = ComponentKind.Body, BodyName = "P", Plate = blank,
            Material = "Лист 2", NoDrawing = true, Rectangle = true };
        tree.Add(first, root);
        Check(first.CanDxf && !first.AvailableOptions.HasFlag(ExportOptions.BendAngles), "Straight plate options");
        var cut = first.ForBranch(1);
        cut.Rectangle = false;
        tree.Add(cut, root);
        Check(!first.CanDxf && first.Warning.Length > 0, "Ignored a conflicting occurrence");

        // Model an annular end in the XY plane. The same diagonal in a solid
        // cap hits the centre even when it is exactly on a triangle edge.
        PreviewMesh Ring(float inner)
        {
            var mesh = new PreviewMesh();
            foreach (float r in new[] { 10f, inner })
                mesh.Points.AddRange(new[] { new Vector3(-r,-r,0), new Vector3(r,-r,0),
                    new Vector3(r,r,0), new Vector3(-r,r,0) });
            for (int i=0; i<4; i++)
            {
                int j=(i+1)%4;
                mesh.Indices.AddRange(new[] {i,j,j+4,i,j+4,i+4});
            }
            return mesh;
        }
        var open = Ring(6);
        var rebuilt = Ring(7);
        open.CheckPassage(rebuilt, ExportOptions.Tube);
        rebuilt.Indices.AddRange(new[] {4,5,6,4,6,7});
        bool blocked = false;
        try { open.CheckPassage(rebuilt, ExportOptions.RemoveThreads); }
        catch (UserInputException ex) { blocked = ex.Message.Contains("Убрать резьбу"); }
        Check(blocked, "Suppression capped a through bore");

        CuttingDxf Folded(int sign)
        {
            var f = blank.Outline();
            f.Circle(23,40+sign*12,5);
            f.Bend(0,40+sign*20,120,40+sign*20);
            return f;
        }
        var left=Folded(1);
        var right=Folded(-1);
        Check(FlatComparison.Mirrored(left,right) && !FlatComparison.Mirrored(left,left), "Handed versions");
        right.Circle(15,10,4);
        Check(!FlatComparison.Mirrored(left,right), "Additional hole ignored");

        var duplicateBatch = new ProductionBatch(new ComponentRow());
        ProductionItem Laser(string code, string geometry, CuttingDxf profile, string material = "Лист 3 ГОСТ 19903-2015;08Х18Н10 ГОСТ 7350-77")
        {
            var item = new ProductionItem(new ComponentRow { Kind = ComponentKind.Part, Marking = code, Material = material })
                { Geometry = geometry, Layout = new ExportResult { Preview = profile } };
            duplicateBatch.Items.Add(item);
            return item;
        }
        var firstCut = Laser("Т.01", "first", left);
        var sameCut = Laser("Т.02", "second", Folded(1));
        var otherCut = Laser("Т.03", "third", right);
        var thicker = Laser("Т.04", "fourth", Folded(1), "Лист 4 ГОСТ 19903-2015;08Х18Н10 ГОСТ 7350-77");
        duplicateBatch.CheckDuplicates();
        bool Matched(ProductionItem i) => i.Issues.Any(x => x.StartsWith("Совпадает контур реза"));
        Check(Matched(firstCut) && Matched(sameCut) && !Matched(otherCut) && !Matched(thicker),
            "Cut comparison must respect holes and material even when 3D signatures differ");

        var a = new SpecificationRows();
        var b = new SpecificationRows();
        a.Add(15,"6","ТСТ.10-01ЭСБ","Подсборка","1","");
        b.Add(15,"6","ТСТ.10-01 СБ","Подсборка","1","");
        a.Add(35,"1","","Кабель","12,5","мм");
        a.Add(35,"1","","Кабель","7.5","мм");
        b.Add(35,"8","","Кабель","20","мм");
        Check(!a.Differences(b).Any(), "Quantity of collapsed members or renamed position");
        a.Add(25,"2","","","4","");
        b.Add(25,"2","","","4","");
        b.Add(25,"3","","Шайба","4","");
        Check(a.MissingNames(b).Count()==1 && a.Differences(b).Single().Contains("Шайба") &&
            SpecificationRows.MatchesCode("ТСТ.01 СБ","ТСТ.01") &&
            SpecificationRows.MatchesCode("ТСТ.01СБ","ТСТ.01") &&
            SpecificationRows.MatchesCode("ТСТ.01$|$|ЭСБ","ТСТ.01") &&
            !SpecificationRows.MatchesCode("ТСТ.01МД","ТСТ.01") &&
            !SpecificationRows.MatchesCode("ТСТ.01-01СБ","ТСТ.01") &&
            !SpecificationRows.MatchesCode("ТСТ.01-01 СБ","ТСТ.01"), "Ambiguous specification match");
        a.Add(20,"4","ТСТ.02","Профиль Труба 20х2","2","");
        b.Add(20,"4","ТСТ.02","Профиль","2","");
        Check(b.UniqueName("ТСТ.02")=="Профиль" && b.UniqueName("")==null, "Unsafe documentation name");
        b.Add(35,"1","","Кабель","1","м");
        Check(a.Differences(b).Count()==2, "Mixed material units");
        Check(new ProductionItem(new ComponentRow {Kind=ComponentKind.Part, Standard=true, Name="PLib_0",
            NameFromFile=true}).Issues.Any(), "Silent file-name fallback");

        foreach (bool reverse in new[] { false, true })
        {
            var data = new AssemblyComposition();
            var product = data.Add(new ComponentRow {Kind=ComponentKind.Product, Name="Изделие"});
            foreach (int n in reverse ? new[]{3,2,1} : new[]{1,2,3})
            {
                data.Add(new ComponentRow {Kind=ComponentKind.Body, BodyName="Шланг", SectionName="Материалы",
                    BodyId=n, Name="Шланг", Material="Шланг", Quantity=n==2 ? 2 : 1,
                    Amount=new MaterialAmount(n*.1,n*.0001,metres:n*.25)},product);
            }
            var rows=data.Rows.Skip(1).ToArray();
            var total=data.MaterialTotal(rows[0]);
            Check(rows.Length == 3 && Math.Abs(total.Kg!.Value-.8)<1e-12 &&
                Math.Abs(total.M3!.Value-.0008)<1e-12 && total.Metres==2, "Occurrence amount lost or counted twice");
            var batch=new ProductionBatch(data.Product);
            foreach (var row in rows) batch.Items.Add(new ProductionItem(row));
            foreach (bool volume in new[] { true, false })
            {
                batch.PlanStock(new ProductionOptions { Subset=reverse, Volume=volume },default);
                string path=Path.Combine(folder,$"stock-{reverse}-{volume}.xlsx");
                StockWorkbook.Write(path,batch,default);
                using var file=new ZipArchive(File.OpenRead(path),ZipArchiveMode.Read);
                using var page=file.GetEntry(reverse ? "xl/worksheets/sheet1.xml" : "xl/worksheets/sheet3.xml")!.Open();
                XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                var sheet=XDocument.Load(page);
                Check(!sheet.Root!.Value.Contains("нет позиций") && !sheet.Root.Value.Contains("Стандартные изделия") &&
                    !sheet.Root.Value.Contains("Прочие изделия") && (!reverse || file.GetEntry("xl/worksheets/sheet2.xml")==null &&
                    sheet.Root.Value.Contains(ReportFile.Caption(ReportKind.Material))),
                    "The material bill needs only the populated material sheet");
                var cells=sheet.Descendants(ns+"row").Single(r=>r.Value.Contains("Шланг"))
                    .Elements(ns+"c").ToDictionary(c=>((string)c.Attribute("r")!)[0]);
                Check(cells['C'].Value=="м" && double.Parse(cells['D'].Value,CultureInfo.InvariantCulture)==2,
                    "Hose length must be numeric, aggregated and independent of the default material unit");
            }
        }
    }
}
