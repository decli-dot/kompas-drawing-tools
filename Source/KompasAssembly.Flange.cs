using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    private FlangeBlank ReadFlange(ComDispatch part,ComDispatch solid,PlateBlank.Plane main,
        List<PlateBlank.Plane> planes,List<ComDispatch> caps,double? volume)
    {
        FlangeRim? rim=null;
        var ends=Enumerable.Range(0,planes.Count).Where(i=>main.Alignment(planes[i])>1-1e-8)
            .OrderBy(i=>main.Offset(planes[i])).ToArray();
        if (ends.Length!=planes.Count)
        {
            if (planes.Count-ends.Length is not (2 or 4) || planes.Any(p=>main.Alignment(p) is >1e-8 and <.99999999))
                throw new UserInputException("Проверьте боковые плоскости фланца.");
            rim=FlangeRim.Fit(ReadProfile(caps[ends.First()],main,true),ReadProfile(caps[ends.Last()],main,true));
            if (planes.Count-ends.Length!=(rim.Rectangular ? 4 : 2))
                throw new UserInputException("Боковые плоскости не совпадают с контуром фланца.");
        }
        var round=ReadRoundBlank(solid,main,ends.Select(i=>planes[i]).ToList(),volume,true,rim)
            ?? throw new UserInputException("Не подтверждены уступы, сквозные отверстия или объём фланца.");
        return new FlangeBlank(round,rim,FlangeThreads(part,solid,main));
    }

    // Resolve the actual base face of every active thread. An ordinary
    // drilled hole of the same diameter must never inherit a neighbour's tap.
    private List<MetricHole> FlangeThreads(ComDispatch part,ComDispatch solid,PlateBlank.Plane main)
    {
        var holes=new List<MetricHole>();
        // A standalone thread annotation belongs to the part and can be
        // absent from the result body's list, unlike a hole feature.
        using var symbols=As(part,"ISymbols3DContainer");
        using var threads=symbols.RequireObject("Threads");
        using var body=As(solid,"IBody7");
        int count=threads.GetInt("Count");
        for (int i=0;i<count;i++)
        {
            using var item=threads.RequireObject("Item",i);
            using var feature=As(item,"IFeature7");
            if (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked")) continue;
            if (!feature.GetBool("Valid") || feature.GetInt("ObjectError")!=0)
                throw new UserInputException("Проверьте состояние резьбы фланца.");
            using var thread=As(item,"IThread");
            using var source=thread.RequireObject("BaseObject");
            using var face=As(source,"IFace");
            using var owner=face.RequireObject("Body");
            if (owner.GetInt("BodyId")!=body.GetInt("BodyId")) continue;
            using var spec=As(item,"IThreadsParameters");
            string standard=spec.Get<string>("ThreadStandardFileName");
            if (!spec.GetBool("Internal") || !Regex.IsMatch(standard,@"(?i)(?:24705|9150|metric|метрич)"))
                throw new UserInputException("Не подтверждена внутренняя метрическая резьба · "+standard);
            double d=spec.Get<double>("Diameter"), pitch=spec.Get<double>("Pitch");
            if (!face.GetBool("IsCylinder")) throw new UserInputException("Не найдена цилиндрическая грань резьбы.");
            bool found=false;
            foreach (var value in Objects(face.Get<object>("LimitingEdges")))
            {
                using var edge=As(value,"IEdge");
                if (!edge.GetBool("IsCircle")) continue;
                using var curve=edge.RequireObject("MathCurve");
                var c=ProjectPoint(curve,main,"GetCentre");
                holes.Add(new MetricHole(c.X,c.Y,d,pitch));
                found=true;
                break;
            }
            if (!found) throw new UserInputException("Не удалось определить центр резьбового отверстия.");
        }
        return holes;
    }
}
