using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    private const string DrillingIssue = "Не подтверждена заготовка под сверление после вальцовки. Проверьте вырезы и зависимые операции обечайки.";

    // Match the cut features to actual cylindrical walls on the finished solid.
    // One through extrusion can produce bores on both sides of the shell.
    private int ShellBores(ComDispatch part,ComDispatch solid,bool excludeOnCopy=false)
    {
        var bores=new HashSet<int>();
        using var owner=As(part,"IModelContainer","Extrusions");
        using var cuts=owner.RequireObject("Extrusions");
        for (int i=cuts.GetInt("Count")-1;i>=0;i--)
        {
            using var op=cuts.RequireObject("Item",i);
            using var feature=As(op,"IFeature7");
            if (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked")) continue;
            using var modelObject=As(op,"IModelObject");
            if (modelObject.GetInt("ModelObjectType")!=26 || !feature.GetBool("Valid") ||
                feature.GetInt("ObjectError")!=0) return 0; // o3d_cutExtrusion only
            using var cut=As(op,"IExtrusion");
            using var raw=cut.RequireObject("Sketch");
            using var sketch=As(raw,"ISketch");
            int circles=0;
            foreach (var obj in Objects(sketch.GetOptional("Edges",1)))
            {
                using var edge=As(obj,"IEdge");
                if (!edge.GetBool("IsCircle")) return 0;
                circles++;
            }
            if (circles!=1) return 0;
            int previous=bores.Count;
            foreach (var obj in Objects(feature.GetOptional("ModelObjects",6)))
            {
                using var wall=As(obj,"IFace");
                if (!wall.GetBool("IsCylinder") || !bores.Add(wall.GetInt("Reference"))) return 0;
            }
            if (bores.Count-previous is <1 or >2) return 0;
            if (excludeOnCopy) feature.Set("Excluded",true);
        }
        if (bores.Count==0 || bores.Contains(0)) return 0;
        if (excludeOnCopy) return bores.Count;
        using var body=As(solid,"IFeature7");
        int count=bores.Count,cylinders=0;
        foreach (var obj in body.GetObjects("ModelObjects",6))
        {
            using var face=As(obj,"IFace");
            if (face.GetBool("IsCylinder") && !bores.Remove(face.GetInt("Reference"))) cylinders++;
        }
        return bores.Count==0 && cylinders==2 ? count : 0;
    }

    // A plain open shell has two end faces and two sides of the seam.
    // No pocket, tab, chamfer or cut through a boundary may disappear.
    private double[] ShellEnds(ComDispatch solid)
    {
        var areas=new List<double>();
        using var body=As(solid,"IFeature7");
        int ends=0;
        foreach (var obj in body.GetObjects("ModelObjects",6))
        {
            using var face=As(obj,"IFace");
            if (face.GetBool("IsCylinder")) continue;
            if (!face.GetBool("IsPlanar")) throw new UserInputException(DrillingIssue);
            int lines=0,arcs=0;
            foreach (var item in face.GetObjects("LimitingEdges"))
            {
                using var edge=As(item,"IEdge");
                if (edge.GetBool("IsStraight")) lines++;
                else if (edge.GetBool("IsArc")) arcs++;
                else throw new UserInputException(DrillingIssue);
            }
            if (lines==2 && arcs==2) ends++;
            else if (lines!=4 || arcs!=0) throw new UserInputException(DrillingIssue);
            areas.Add(Convert.ToDouble(face.Call("GetArea",1)));
        }
        if (ends!=2 || areas.Count!=4) throw new UserInputException(DrillingIssue);
        areas.Sort();
        return areas.ToArray();
    }

    private ComDispatch SingleShell(ComDispatch top)
    {
        using var feature=As(top,"IFeature7");
        if (!feature.GetBool("Valid") || feature.GetInt("ObjectError")!=0 ||
            Objects(feature.GetById(2010,"ResultBodies")).Count()!=1) throw new UserInputException(DrillingIssue);
        foreach (var obj in Objects(feature.GetById(2010,"ResultBodies")))
        {
            using var body=As(obj,"IBody7");
            if (body.GetBool("IsSolid")) return body.Retain();
        }
        throw new UserInputException(DrillingIssue);
    }

    // BuildUnfold calls this only on a private, hidden M3D after confirmation.
    private CuttingDxf BeforeDrilling(ComDispatch doc,ComDispatch part,ComponentRow row,ExportResult result,
        CancellationToken token)
    {
        if (doc.GetInt("DocumentType")!=PartType || doc.GetBool("Visible") || doc.GetBool("ReadOnly") ||
            row.RollDiameter is not double diameter || (row.ModelThickness ?? row.Spec.Thickness) is not double gauge ||
            row.RollHoles<=0 || (result.Solid ?? SolidMesh(part,row,token)).ThroughOpenings()!=row.RollHoles)
            throw new UserInputException(DrillingIssue);
        double[] ends;
        CylinderSkin[] before;
        using (var solid=SingleShell(part))
        {
            ends=ShellEnds(solid);
            before=CylinderSkins(solid).OrderByDescending(c=>c.Radius).ToArray();
            if (before.Length!=row.RollHoles+2 || !PlainShell(before,diameter,gauge) ||
                before.Skip(2).Any(h=>!before[1].CrossDrilled(h)) || ShellBores(part,solid)!=row.RollHoles)
                throw new UserInputException(DrillingIssue);
            token.ThrowIfCancellationRequested();
            if (ShellBores(part,solid,true)!=row.RollHoles) throw new UserInputException(DrillingIssue);
        }
        using var model=As(doc,"IKompasDocument3D");
        if (!Convert.ToBoolean(model.Call("RebuildDocument"))) throw new UserInputException(DrillingIssue);
        token.ThrowIfCancellationRequested();
        using var top=model.RequireObject("TopPart");
        using (var rebuilt=SingleShell(top))
        {
            var after=CylinderSkins(rebuilt).OrderByDescending(c=>c.Radius).ToArray();
            if (after.Length!=2 || !PlainShell(after,diameter,gauge) ||
                !after[1].Coaxial(before[1]) || Math.Abs(after[1].Span-before[1].Span)>.001 ||
                !ShellEnds(rebuilt).Zip(ends,(a,b)=>Math.Abs(a-b)<.001).All(v=>v))
                throw new UserInputException(DrillingIssue);
        }
        using var sheet=As(top,"ISheetMetalContainer");
        using var parameters=sheet.RequireObject("SheetMetalBendUnfoldParameters");
        var flat=UnrollShell(doc,parameters,null,row);
        if (!flat.Closed || flat.Geometry.Count!=4 || flat.Geometry.Any(c=>c.Kind!="LINE") ||
            FlatArea.Measure(flat)==null) throw new UserInputException(DrillingIssue);
        result.Notes.Add($"Без отверстий · выполнить после вальцовки · отверстий {row.RollHoles}.");
        return flat;
    }

    internal static bool PlainShell(CylinderSkin[] skins,double d,double t) => skins.Length>=2 &&
        Math.Abs(2*skins[1].Radius-d)<.001 && Math.Abs(skins[0].Radius-skins[1].Radius-t)<.001 &&
        skins[1].Coaxial(skins[0]) && skins[1].Span>0 && Math.Abs(skins[1].Span-skins[0].Span)<.001;
}
