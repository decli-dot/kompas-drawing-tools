using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasDrawingTools;

internal sealed partial class PreviewMesh
{
    // A single closed sheet has one handle per through opening. Weld the
    // tessellations along face seams. An open, disconnected or non-manifold
    // mesh cannot confirm a cut, even if its vertex count looks plausible.
    internal int? ThroughOpenings()
    {
        var vertices=new Dictionary<(double,double,double),int>();
        var parent=new List<int>();
        var edges=new Dictionary<(int,int),int>();
        int Id(int i)
        {
            var p=Points[Indices[i]];
            var key=(Math.Round(p.X,4),Math.Round(p.Y,4),Math.Round(p.Z,4));
            if (!vertices.TryGetValue(key,out int id))
            {
                vertices.Add(key,id=parent.Count);
                parent.Add(id);
            }
            return id;
        }
        int Root(int i)
        {
            while (parent[i]!=i) i=parent[i]=parent[parent[i]];
            return i;
        }
        bool Edge(int a,int b)
        {
            var key=a<b ? (a,b) : (b,a);
            if (edges.TryGetValue(key,out int direction))
            {
                if (direction==0 || direction==(a<b ? 1 : -1)) return false;
                edges[key]=0;
            }
            else
            {
                edges.Add(key,a<b ? 1 : -1);
                parent[Root(a)]=Root(b);
            }
            return true;
        }
        int triangles=0;
        for (int i=0;i<Indices.Count;i+=3)
        {
            int a=Id(i),b=Id(i+1),c=Id(i+2);
            if (a==b || a==c || b==c) continue;
            if (!Edge(a,b) || !Edge(b,c) || !Edge(c,a)) return null;
            triangles++;
        }
        if (triangles==0 || edges.Values.Any(v=>v!=0)) return null;
        int root=Root(0);
        for (int i=1;i<parent.Count;i++) if (Root(i)!=root) return null;
        int chi=vertices.Count-edges.Count+triangles;
        return chi<=2 && chi%2==0 ? 1-chi/2 : null;
    }
}

internal sealed partial class KompasAssembly
{
    // Null means there is no closed forming. A feature with no usable
    // face references still requires the independent count of openings.
    private HashSet<int>? ClosedFormingFaces(ComDispatch sheet)
    {
        HashSet<int>? faces=null;
        foreach (string name in new[]{"SheetMetalShoulders","SheetMetalPressFormings"})
        {
            using var operations=sheet.RequireObject(name);
            int count=operations.GetInt("Count");
            for (int i=0;i<count;i++)
            {
                using var op=operations.RequireObject("Item",i);
                using var feature=As(op,"IFeature7");
                if (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked") || !feature.GetBool("Valid")) continue;
                if (name=="SheetMetalShoulders")
                {
                    using var bead=As(op,"ISheetMetalShoulder");
                    if (bead.GetInt("ShoulderType")!=0) continue; // ksShoulderClosed
                }
                else
                {
                    using var obj=As(op,"IModelObject");
                    if (obj.GetInt("ModelObjectType")!=541) continue; // Closed dimple only, never a drawn cutout.
                }
                faces??=new HashSet<int>();
                foreach (var item in Objects(feature.GetOptional("ModelObjects",6)))
                {
                    using var face=As(item,"IFace");
                    int id=face.GetInt("Reference");
                    if (id!=0) faces.Add(id);
                }
            }
        }
        return faces;
    }

    private CuttingDxf CheckClosedFormings(HashSet<int> faces, ComDispatch part, ComDispatch projection,
        ComDispatch model, ComponentRow row, CuttingDxf flat, ExportResult result)
    {

        int? Face(double x,double y)
        {
            using var found=projection.Call("FindFace",x,y,model) as ComDispatch;
            if (found==null) return null;
            using var face=As(found,"IFace");
            int id=face.GetInt("Reference");
            return id!=0 ? id : null;
        }
        bool Formed(double x1,double y1,double x2,double y2) =>
            Face(x1,y1) is int a && Face(x2,y2) is int b && (faces.Contains(a) || faces.Contains(b));

        var openings=(result.Solid ?? SolidMesh(part,row)).ThroughOpenings();
        var clean=CheckFormingContours(flat,openings,Formed);
        if (clean!=flat) result.Notes.Add("Линии закрытой формовки исключены из реза. Сквозные отверстия сверены с телом.");
        return clean;
    }

    // Test both sides of each native edge. A narrow slot or an
    // unsupported curve must never be removed by its shape alone.
    private static bool InteriorEdge(CuttingDxf.Curve curve,Func<double,double,double,double,bool> inside,double offset)
    {
        var p=curve.Points;
        bool Probe(double t)
        {
            double x,y,nx,ny;
            if (curve.Kind=="LINE")
            {
                double dx=p[2]-p[0],dy=p[3]-p[1],length=Math.Sqrt(dx*dx+dy*dy);
                if (length<.001) return false;
                x=p[0]+t*dx; y=p[1]+t*dy;
                nx=-dy/length; ny=dx/length;
            }
            else if (curve.Kind is "ARC" or "CIRCLE")
            {
                double degrees=curve.Kind=="CIRCLE" ? 360*t : p[3]+((p[4]-p[3])%360+360)%360*t;
                nx=Math.Cos(degrees*Math.PI/180); ny=Math.Sin(degrees*Math.PI/180);
                x=p[0]+p[2]*nx; y=p[1]+p[2]*ny;
            }
            else return false;
            return inside(x-offset*nx,y-offset*ny,x+offset*nx,y+offset*ny);
        }
        if (curve.Kind=="CIRCLE") return Enumerable.Range(0,8).All(i=>Probe((i+.5)/8));
        return Probe(.5) && Probe(.25) && Probe(.75);
    }

    // A double bevel can project an entire second ring, with no junction
    // to the other edges. Preserve it as a thin curve only when the native
    // chamfer borders material on both sides AND the solid independently
    // confirms the number of remaining through openings.
    internal static CuttingDxf CheckClosedChamfers(CuttingDxf flat,
        Func<double,double,double,double,bool> inside,Func<int?> openings,bool checkFormingsNext=false)
    {
        const string error="Не удалось отделить замкнутую фаску от реза. Проверьте кромки и сквозные отверстия.";
        var rings=new List<FlatArea.Loop>();
        if (!flat.Closed || FlatArea.Measure(flat,rings)==null || rings.Count<2) return flat;
        // Face picking can miss the entire rim. Never accept a second cut
        // just because the first (or every) probe failed. An exact count
        // also avoids probing the edges of ordinary through holes.
        int? count=openings();
        if (count==rings.Count-1) return flat;
        if (count==null || count<0 || count>rings.Count-1 || rings.Count(r=>r.Depth==0)!=1)
            throw new UserInputException(error);
        var seams=rings.Where(r=>r.Depth>0 && r.Curves.All(c=>InteriorEdge(c,inside,.001))).ToArray();
        // A closed forming is verified independently in the very next pass.
        // Its visible rim is not evidence of a bevel or of a through cut.
        if (seams.Length==0 && checkFormingsNext) return flat;
        if (count!=rings.Count-1-seams.Length) throw new UserInputException(error);
        var clean=flat.Route(Array.Empty<CuttingDxf.Curve>(),Array.Empty<CuttingDxf.Curve>(),
            new HashSet<CuttingDxf.Curve>(seams.SelectMany(r=>r.Curves)));
        rings.Clear();
        if (FlatArea.Measure(clean,rings)==null || rings.Count!=count+1 || rings.Count(r=>r.Hole)!=count)
            throw new UserInputException(error);
        return clean;
    }

    internal static CuttingDxf CheckFormingContours(CuttingDxf flat,int? openings,
        Func<double,double,double,double,bool> formed)
    {
        const string error="Не удалось отделить закрытую формовку от сквозных вырезов. Проверьте развёртку и отверстия.";
        var rings=new List<FlatArea.Loop>();
        if (openings==null || FlatArea.Measure(flat,rings)==null || rings.Count(r=>r.Depth==0)!=1 ||
            openings>rings.Count-1) throw new UserInputException(error);
        if (openings==rings.Count-1)
        {
            if (rings.Count(r=>r.Hole)!=openings) throw new UserInputException(error);
            return flat;
        }

        var remove=rings.Where(r=>r.Depth>0 && r.Curves.All(c=>InteriorEdge(c,formed,.01))).ToArray();
        if (remove.Length!=rings.Count-1-openings) throw new UserInputException(error);
        var clean=flat.Route(Array.Empty<CuttingDxf.Curve>(),remove.SelectMany(r=>r.Curves));
        rings.Clear();
        if (FlatArea.Measure(clean,rings)==null || rings.Count!=openings+1 || rings.Count(r=>r.Hole)!=openings)
            throw new UserInputException(error);
        return clean;
    }
}
