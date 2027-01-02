using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    private const string PlaneIssue =
        "Не подтверждена плоскость развёртки. Проверьте неподвижную грань и оси гибов в КОМПАСе.";

    // The largest face of a narrow frame may be its wall. Find the two
    // parallel skins at sheet gauge. An internal slot of that width is not
    // a pair of skins if there are further planes outside the interval.
    internal static int SheetSkin(IReadOnlyList<PlateBlank.Plane> planes,double thickness,bool unique=false)
    {
        if (!(thickness>0 && thickness<double.PositiveInfinity)) return -1;
        int found=-1;
        foreach (int i in Enumerable.Range(0,planes.Count).OrderByDescending(k=>planes[k].Area))
        {
            var side=planes[i];
            if (found>=0 && side.Alignment(planes[found])>1-1e-9) continue;
            double lo=0,hi=0;
            foreach (var plane in planes)
            {
                if (!(side.Alignment(plane)>1-1e-9)) continue;
                double d=side.Offset(plane);
                lo=Math.Min(lo,d);
                hi=Math.Max(hi,d);
                if (hi-lo>thickness+.0001) break;
            }
            if (!(Math.Abs(hi-lo-thickness)<.0001 && (hi<.0001 || lo>-.0001))) continue;
            if (!unique) return i;
            if (found>=0) return -1;
            found=i;
        }
        return found;
    }

    private double[] CreateUnfold(ComDispatch doc,ComDispatch feature,ComDispatch parameters,int? bodyId,
        ComponentRow row,CancellationToken token,double[]? previous=null,bool requireSkin=false)
    {
        // All edits are made on the private M3D only. Do not keep any face
        // pointers across rebuilds. Preserve the user's flat orientation
        // unless the two skins prove the stored view is off-plane.
        var candidates=new List<(ComDispatch Face,double Area)>();
        bool flat=!row.HasBends && row.ModelThickness is >0;
        double[] matrix;
        try
        {
            foreach (var item in Objects(feature.Get<object>("ModelObjects",6)))
            {
                token.ThrowIfCancellationRequested();
                using var face=As(item,"IFace");
                if (!face.GetBool("IsPlanar") || !MatchesBody(face,bodyId)) continue;
                double area=Convert.ToDouble(face.Call("GetArea",1));
                if (area>0) candidates.Add((face.Retain(),area));
            }
            var ranked=candidates.OrderByDescending(p=>p.Area).ToArray();
            if (ranked.Length==0) throw new UserInputException("Не найдена плоская грань для развёртки.");
            int index=0;
            if (flat)
            {
                var planes=ranked.Select(p=>new PlateBlank.Plane(p.Area,FacePlacement(p.Face))).ToArray();
                int skin=SheetSkin(planes,row.ModelThickness!.Value,unique:requireSkin);
                if (requireSkin && skin<0) throw new UserInputException(PlaneIssue);
                if (previous!=null && (skin<0 || planes[skin].Alignment(new PlateBlank.Plane(0,previous))>1-1e-9))
                    return previous;
                if (skin>=0) index=skin;
            }
            else if (previous!=null)
            {
                var side=new PlateBlank.Plane(0,previous);
                index=Array.FindIndex(ranked,p=>side.Alignment(new PlateBlank.Plane(p.Area,FacePlacement(p.Face)))<1-1e-8);
                if (index<0) throw new UserInputException(PlaneIssue);
            }
            var fixedFace=ranked[index].Face;
            matrix=FacePlacement(fixedFace);
            parameters.Set("FixedFaces",fixedFace);
        }
        finally { foreach (var candidate in candidates) candidate.Face.Dispose(); }
        using var model=As(doc,"IKompasDocument3D");
        if (!Convert.ToBoolean(parameters.Call("UpdateParam")) || !Convert.ToBoolean(model.Call("RebuildDocument")) ||
            !parameters.GetBool("IsCreated"))
            throw new UserInputException("Задайте параметры развёртки в модели и обновите состав.");
        return matrix;
    }

    // On profiles without a wide flat flange KOMPAS can use a narrow end
    // as a fixed face. Its normal is not the final projection direction.
    // Inspect the actual unfolded solid and restore folded state for the
    // associative view, which supplies native curves and bend locations.
    private (double[] Matrix,double Area) RebuiltSheetPlane(ComDispatch doc,ComDispatch parameters,
        double thickness,CancellationToken token)
    {
        using var model=As(doc,"IKompasDocument3D");
        parameters.Set("Unfold",true);
        return WithCleanup(() =>
        {
            if (!Convert.ToBoolean(model.Call("RebuildDocument")) || !parameters.GetBool("Unfold"))
                throw new UserInputException(PlaneIssue);
            using var rebuilt=model.RequireObject("TopPart");
            using var feature=As(rebuilt,"IFeature7");
            if (!feature.GetBool("Valid") || feature.GetInt("ObjectError")!=0 ||
                Objects(feature.GetById(2010,"ResultBodies")).Count()!=1 ||
                ReadAmount(rebuilt).M3 is not double m3) throw new UserInputException(PlaneIssue);
            var matrices=new List<double[]>();
            var planes=new List<PlateBlank.Plane>();
            foreach (var item in Objects(feature.Get<object>("ModelObjects",6)))
            {
                token.ThrowIfCancellationRequested();
                using var face=As(item,"IFace");
                if (!face.GetBool("IsPlanar")) continue;
                var frame=FacePlacement(face);
                matrices.Add(frame);
                planes.Add(new PlateBlank.Plane(Convert.ToDouble(face.Call("GetArea",1)),frame));
            }
            int skin=SheetSkin(planes,thickness);
            if (skin<0) throw new UserInputException(PlaneIssue);
            double area=m3*1e9/thickness;
            var side=planes[skin];
            var parallel=planes.Where(p=>side.Alignment(p)>1-1e-9).ToArray();
            if (!SameSheetArea(parallel.Where(p=>side.Distance(p)<.0001).Sum(p=>p.Area),area) ||
                !SameSheetArea(parallel.Where(p=>Math.Abs(side.Distance(p)-thickness)<.0001).Sum(p=>p.Area),area))
                throw new UserInputException(PlaneIssue);
            return (matrices[skin],area);
        }, () =>
        {
            parameters.Set("Unfold",false);
            if (!Convert.ToBoolean(model.Call("RebuildDocument")) || parameters.GetBool("Unfold"))
                throw new UserInputException(PlaneIssue);
        });
    }

    internal static bool SameSheetArea(double actual,double expected) =>
        expected>0 && actual>0 && Math.Abs(actual-expected)<=expected*1e-7;

    private int FoldCount(ComDispatch feature,int? bodyId)
    {
        foreach (var entity in Objects(feature.GetById(2010,"ResultBodies")))
        {
            using var body=As(entity,"IBody7");
            if (bodyId!=null && body.GetInt("BodyId")!=bodyId) continue;
            using var solid=As(body,"IFeature7");
            return solid.GetOptionalObjects("ModelObjects",540).Count();
        }
        throw new UserInputException(PlaneIssue);
    }
}
