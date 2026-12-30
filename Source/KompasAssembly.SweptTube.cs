using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    private static double[] EdgePoint(ComDispatch edge,bool start)
    {
        using var x=new ComDispatch.OutDouble();
        using var y=new ComDispatch.OutDouble();
        using var z=new ComDispatch.OutDouble();
        if (!Convert.ToBoolean(edge.Call("GetPoint",start,x,y,z)))
            throw new UserInputException("Не определена точка ребра профиля.");
        return new[]{x.Value,y.Value,z.Value};
    }

    private static bool SameTubePoint(double[] a,double[] b) =>
        Math.Abs(a[0]-b[0])<.001 && Math.Abs(a[1]-b[1])<.001 && Math.Abs(a[2]-b[2])<.001;

    private double[]? RingCenter(ComDispatch face,ProductMaterial spec,double area)
    {
        if (spec.OuterDiameter is not double d || spec.WallThickness is not double t ||
            spec.SectionAreaMm2 is not double nominal || Math.Abs(area-nominal)>.001) return null;
        double[]? center=null;
        var radii=new List<double>();
        foreach (var item in face.GetObjects("LimitingEdges"))
        {
            using var edge=As(item,"IEdge");
            if (!edge.GetBool("IsCircle")) return null;
            using var curve=edge.RequireObject("MathCurve");
            using var x=new ComDispatch.OutDouble();
            using var y=new ComDispatch.OutDouble();
            using var z=new ComDispatch.OutDouble();
            if (!Convert.ToBoolean(curve.Call("GetCentre",x,y,z))) return null;
            var point=new[]{x.Value,y.Value,z.Value};
            if (center!=null && !SameTubePoint(point,center)) return null;
            center=point;
            radii.Add(curve.Get<double>("Radius"));
        }
        return radii.Count==2 && Math.Abs(radii.Max()-d/2)<.001 && Math.Abs(radii.Min()-d/2+t)<.001 ? center : null;
    }

    // Do not infer a bore merely from a small discrepancy in the inertia
    // properties. Require two complete concentric annuli, two full coaxial
    // skins and the same measured span on the faces and along the cylinders.
    internal static bool StraightTubeFaces(List<CylinderSkin> skins, double[][] centers, double[] skinAreas,
        double diameter, double wall, double length)
    {
        if (centers.Length != 2 || skins.Count != 2 || skinAreas.Length != 2 ||
            !(diameter > wall * 2 && wall > 0 && length > 0 && length < double.PositiveInfinity) ||
            AxialTubeLength(skins, diameter, wall, fullWalls:true) is not double span ||
            !(Math.Abs(span - length) < .001)) return false;
        double distance2 = 0;
        for (int i = 0; i < 3; i++)
        {
            double delta = centers[1][i] - centers[0][i];
            distance2 += delta * delta;
        }
        bool Area(double area, double d) => Math.Abs(area - Math.PI * d * length) < .001;
        return Math.Abs(Math.Sqrt(distance2) - length) < .001 &&
            Area(skinAreas.Max(), diameter) && Area(skinAreas.Min(), diameter - 2 * wall);
    }

    private bool ConfirmStraightTube(ComDispatch body, ComponentRow row, CancellationToken token)
    {
        if (row.Spec.OuterDiameter is not double d || row.Spec.WallThickness is not double t ||
            row.MeasuredLengthMm is not double length) return false;
        try
        {
            var centers = new List<double[]>();
            var areas = new List<double>();
            using var solid = As(body, "IFeature7");
            foreach (var item in solid.GetObjects("ModelObjects", 6))
            {
                token.ThrowIfCancellationRequested();
                using var face = As(item, "IFace");
                double area = Convert.ToDouble(face.Call("GetArea", 1));
                if (face.GetBool("IsCylinder")) areas.Add(area);
                else if (face.GetBool("IsPlanar") && RingCenter(face, row.Spec, area) is { } center) centers.Add(center);
                else return false;
                if (areas.Count > 2 || centers.Count > 2) return false;
            }
            return centers.Count == 2 && areas.Count == 2 &&
                StraightTubeFaces(CylinderSkins(body), centers.ToArray(), areas.ToArray(), d, t, length);
        }
        catch (Exception ex) when (ex is InvalidCastException or UserInputException ||
            ex is COMException && !AssemblyUnavailableException.Shared(ex)) { return false; }
    }

    // A sweep may use an offset guide. Only an open, continuous path that
    // connects both section centres is a stock centreline. Drilled holes
    // reduce the final volume, so volume / area is not a path measurement.
    internal static bool Centerline(IReadOnlyList<(double[] A,double[] B,double Length)> path,
        double[] first,double[] second,double length)
    {
        if (path.Count==0 || !(length>0 && length<double.PositiveInfinity) ||
            SameTubePoint(first,second) || path.Any(e=>!(e.Length>0 && e.Length<double.PositiveInfinity)) ||
            Math.Abs(path.Sum(e=>e.Length)-length)>.001) return false;
        bool Connects(double[] start,double[] stop)
        {
            var point=start;
            foreach (var edge in path)
            {
                if (SameTubePoint(point,edge.A)) point=edge.B;
                else if (SameTubePoint(point,edge.B)) point=edge.A;
                else return false;
            }
            return SameTubePoint(point,stop);
        }
        return Connects(first,second) || Connects(second,first);
    }

    private double? SweptTubeLength(ComDispatch part,ComDispatch body,ProductMaterial spec,
        ComponentRow row,CancellationToken token)
    {
        try
        {
            using var container=As(part,"IModelContainer");
            using var sweeps=container.RequireObject("Evolutions");
            int count=sweeps.GetInt("Count");
            if (count==0) return null;
            double? length=null;
            var path=new List<(double[],double[],double)>();
            for (int i=0;i<count;i++)
            {
                token.ThrowIfCancellationRequested();
                using var operation=sweeps.RequireObject("Item",i);
                using var feature=As(operation,"IFeature7");
                using var obj=As(operation,"IModelObject");
                if (feature.GetBool("Excluded") || feature.GetBool("IsRollBacked") ||
                    obj.GetInt("ModelObjectType") is not (45 or 46)) continue;
                using var sweep=As(operation,"IEvolution");
                if (length.HasValue || !feature.GetBool("Valid") || sweep.GetInt("SketchShiftType")!=2)
                    return null;
                length=Convert.ToDouble(sweep.Call("GetPathLength",1)); // ksLUnMM
                foreach (var item in Objects(sweep.Get<object>("Edges")))
                {
                    using var edge=As(item,"IEdge");
                    path.Add((EdgePoint(edge,true),EdgePoint(edge,false),Convert.ToDouble(edge.Call("GetLength",1))));
                }
            }
            if (!length.HasValue || path.Count==0) return null;

            var centers=new List<double[]>();
            double? area=null;
            using var solid=As(body,"IFeature7");
            foreach (var item in solid.GetObjects("ModelObjects",6))
            {
                token.ThrowIfCancellationRequested();
                using var face=As(item,"IFace");
                if (!face.GetBool("IsPlanar") || face.GetObjects("Loops").Count()!=2) continue;
                double section=Convert.ToDouble(face.Call("GetArea",1));
                var center=spec.RoundPipe ? RingCenter(face,spec,section) : ReadProfileEnd(face).SquareCenter(spec);
                if (center==null) continue;
                if (area.HasValue && Math.Abs(area.Value-section)>.001) return null;
                area=section;
                centers.Add(center);
            }
            if (centers.Count!=2 || !Centerline(path,centers[0],centers[1],length.Value)) return null;
            row.SweptTube=true;
            row.TubeAreaMm2=area;
            return length;
        }
        catch (Exception ex) when (ex is InvalidCastException or UserInputException ||
            ex is COMException && !AssemblyUnavailableException.Shared(ex)) { return null; }
    }
}
