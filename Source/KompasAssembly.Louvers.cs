using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    private bool ActiveLouvers(ComDispatch sheet)
    {
        using var operations=sheet.RequireObject("SheetMetalJalousies");
        int count=operations.GetInt("Count");
        for (int i=0;i<count;i++)
        {
            using var op=operations.RequireObject("Item",i);
            using var feature=As(op,"IFeature7","Excluded","IsRollBacked");
            if (!feature.GetBool("Excluded") && !feature.GetBool("IsRollBacked")) return true;
        }
        return false;
    }

    // Only called inside BuildUnfold on a private, single-solid M3D. Do not
    // trim an open projection or infer a vent from nearby holes. Each straight
    // segment of a louver sketch must account for one opening in the solid.
    private CuttingDxf BeforeLouvers(ComDispatch doc,ComDispatch part,ComDispatch sheet,ComponentRow row,
        ExportResult result,CancellationToken token)
    {
        const string problem="Не удалось подтвердить заготовку до формовки жалюзи. Проверьте эскизы и зависимые операции.";
        int? openings=(result.Solid ?? SolidMesh(part,row,token)).ThroughOpenings();
        if (openings==null) throw new UserInputException(problem);
        int slots=0;
        using (var operations=sheet.RequireObject("SheetMetalJalousies"))
        {
            for (int i=operations.GetInt("Count")-1;i>=0;i--)
            {
                token.ThrowIfCancellationRequested();
                using var op=operations.RequireObject("Item",i);
                using var feature=As(op,"IFeature7");
                if (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked")) continue;
                if (!feature.GetBool("Valid") || feature.GetInt("ObjectError")!=0)
                    throw new UserInputException(problem);
                using var raw=op.RequireObject("Sketch");
                using var sketch=As(raw,"ISketch");
                int before=slots;
                foreach (var item in Objects(sketch.GetOptional("Edges",1))) // ksSketchEdgesFromCurves2D
                {
                    using var edge=As(item,"IEdge");
                    if (!edge.GetBool("IsStraight")) throw new UserInputException(problem);
                    slots++;
                }
                if (before==slots || slots>openings) throw new UserInputException(problem);
                feature.Set("Excluded",true);
            }
        }
        token.ThrowIfCancellationRequested();
        using var model=As(doc,"IKompasDocument3D");
        if (slots==0 || !Convert.ToBoolean(model.Call("RebuildDocument"))) throw new UserInputException(problem);
        using var fresh=model.RequireObject("TopPart");
        using var root=As(fresh,"IFeature7");
        using var rebuilt=As(fresh,"ISheetMetalContainer","SheetMetalJalousies");
        if (!root.GetBool("Valid") || root.GetInt("ObjectError")!=0 || ActiveLouvers(rebuilt))
            throw new UserInputException(problem);
        CuttingDxf? flat=null;
        foreach (var obj in Objects(root.GetById(2010,"ResultBodies")))
        {
            token.ThrowIfCancellationRequested();
            using var solid=As(obj,"IBody7");
            if (flat!=null || !solid.GetBool("IsSolid")) throw new UserInputException(problem);
            var check=new ComponentRow { Kind=ComponentKind.Part, Material=row.Material };
            flat=InspectFlatBody(fresh,solid,check,ReadAmount(solid).M3);
            if (flat==null || check.ProfileKey==null || check.ProfileKey.StartsWith("Chamfer/",StringComparison.Ordinal) ||
                check.ModelThickness is not double t || row.Spec.Thickness is not double stock || Math.Abs(t-stock)>.0001)
                throw new UserInputException(problem+" "+check.FlatIssue);
        }
        if (flat==null || !ConfirmedPreform(flat,openings,slots)) throw new UserInputException(problem);
        result.Notes.Add($"До формовки жалюзи · исключено просечек {slots} · сохранено отверстий {openings-slots}.");
        return flat;
    }

    internal static bool ConfirmedPreform(CuttingDxf flat,int? openings,int slots)
    {
        var rings=new List<FlatArea.Loop>();
        return openings>=slots && slots>0 && flat.Closed && FlatArea.Measure(flat,rings)!=null &&
            rings.Count==openings-slots+1 && rings.Count(r=>r.Depth==0)==1 && rings.All(r=>r.Depth<=1);
    }
}
