using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using static KompasDrawingTools.ProductMaterial;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    private static string BoundsText((double X,double Y,double Z)? bounds) => bounds is { } b
        ? $"{Dimension(b.X)} × {Dimension(b.Y)} × {Dimension(b.Z)}" : "н/д";

    private void CheckTubeSize(ComDispatch part,ComponentRow row,(double,double,double)? before,
        (double,double,double)? after,ExportResult result)
    {
        if (row.Spec.ProfileSection.HasValue)
        {
            string initial=BoundsText(before),final=BoundsText(after);
            if (initial!=final && before.HasValue && after.HasValue)
                result.Warnings.Add($"Габариты изменились · {initial} → {final} мм");
            result.TubeComparison=$"До · {initial} мм\nПосле · {final} мм\nПрокат · {row.Spec.Stock}";
            result.Notes.Add(result.TubeComparison);
            return;
        }
        (double Diameter,double Wall,double Length)? section=null;
        if (after is { } b)
        {
            try { section=RoundSection(part,new[]{b.Item1,b.Item2,b.Item3}); }
            catch (Exception ex) when (ex is COMException or UserInputException or InvalidCastException)
            {
                // An incomplete surface description is not a match.
            }
        }
        DescribeTube(row,BoundsText(before),BoundsText(after),section,result);
    }

    internal static void DescribeTube(ComponentRow row,string before,string after,
        (double Diameter,double Wall,double Length)? size,ExportResult result)
    {
        string check;
        if (before!=after && before!="н/д" && after!="н/д")
            result.Warnings.Add($"Габариты изменились · {before} → {after} мм");
        if (size is not { } s || row.Spec.OuterDiameter is not double diameter ||
            row.Spec.WallThickness is not double wall)
        {
            check="Сечение не подтверждено для готовой детали · прокат "+row.Spec.Stock;
            result.Warnings.Add(check);
        }
        else
        {
            string actual=$"Ø{Dimension(s.Diameter)} × {Dimension(s.Wall)}";
            bool fits=Math.Abs(s.Diameter-diameter)<.05 && Math.Abs(s.Wall-wall)<.05;
            check=fits ? actual+" · по материалу" : actual+" · задано "+row.Spec.Stock;
            if (!fits) result.Warnings.Add("Сечение отличается от материала · "+check+". Проверьте припуск и обработку.");
            if (row.TubeLengthMm is double length && Math.Abs(length-s.Length)>=.05)
            {
                string message=$"Длина {Dimension(s.Length)} вместо {Dimension(length)} мм";
                result.Warnings.Add(message);
                check+="\n"+message;
            }
        }
        if (!row.TubeLengthMm.HasValue && row.Dimensions == "")
            result.Warnings.Add("Не задана длина отреза. Габарит готовой детали не подтверждает длину заготовки.");
        result.TubeComparison=$"До · {before} мм\nПосле · {after} мм\n{check}";
        result.Notes.Add(result.TubeComparison);
    }

    // Require the complete surfaces of a round or rectangular tube.
    // Drilled, bevelled and mitred tubes still use the full mesh comparison.
    private string? SimpleTube(AssemblyComposition data, ComponentRow row, System.Threading.CancellationToken token)
    {
        if (row.Kind!=ComponentKind.Body || !row.Spec.RoundPipe &&
            (row.Spec.ProfileSection==null || row.ObliqueTubeCut || row.AssemblyMachining)) return null;
        string? key = null;
        try
        {
            using var doc = ActiveAssembly(token, data);
            WithCurrentPart(doc, data, row, token, part =>
            {
                using var feature = As(part, "IFeature7");
                using var body = FindBody(doc, feature, row);
                key=StraightTubeKey(body,row,token);
            });
        }
        catch (Exception ex) when (ex is COMException or UserInputException or InvalidCastException) { }
        return key;
    }

    // Analytic geometry distinguishes a plain extrusion from a machined tube.
    // A tessellated cylinder may have an arbitrary seam and starting angle.
    private string? StraightTubeKey(ComDispatch body,ComponentRow row,System.Threading.CancellationToken token)
    {
        if (!row.Spec.RoundPipe)
            return row.Spec.ProfileSection!=null && !row.ObliqueTubeCut && !row.AssemblyMachining
                ? StraightProfileKey(body,row.Spec,token) : null;
        if (BodyBounds(body) is not { } b ||
            RoundSection(body, new[] { b.X, b.Y, b.Z }) is not { } size) return null;
        using var solid = As(body, "IFeature7");
        var planes = new List<double>();
        var sides = new List<double>();
        foreach (var item in solid.GetObjects("ModelObjects", 6))
        {
            token.ThrowIfCancellationRequested();
            using var face = As(item, "IFace");
            if (face.GetBool("IsPlanar")) planes.Add(Convert.ToDouble(face.Call("GetArea", 1)));
            else if (face.GetBool("IsCylinder")) sides.Add(Convert.ToDouble(face.Call("GetArea", 1)));
            else return null;
        }
        double outer = size.Diameter, inner = outer - 2 * size.Wall;
        double end = Math.PI * (outer * outer - inner * inner) / 4;
        bool Near(double x, double y) => Math.Abs(x-y) < y * 1e-8;
        if (planes.Count == 2 && sides.Count == 2 && planes.All(a => Near(a, end)) &&
            Near(sides.Max(), Math.PI * outer * size.Length) &&
            Near(sides.Min(), Math.PI * inner * size.Length) &&
            ReadAmount(body).M3 is double m3 && Near(m3 * 1e9, end * size.Length))
            return FormattableString.Invariant($"tube/{outer:F5}/{inner:F5}/{size.Length:F5}");
        return null;
    }

    // A box alone cannot establish the wall thickness. Measure long, coaxial
    // cylindrical faces independently of the nominal stock. Ambiguous sections,
    // short holes, oblique axes and stepped bores must not certify a match.
    private (double Diameter,double Wall,double Length)? RoundSection(ComDispatch part,double[] bounds)
    {
        using var feature=As(part,"IFeature7");
        var cylinders=new List<(int Axis,double X,double Y,double Radius)>();
        foreach (var obj in feature.GetObjects("ModelObjects",6))
        {
            using var face=As(obj,"IFace");
            if (!face.GetBool("IsCylinder")) continue;
            using var surface=face.RequireObject("MathSurface");
            double a=surface.Get<double>("ParamUMin"), b=surface.Get<double>("ParamUMax");
            double v=surface.Get<double>("ParamVMin"),w=surface.Get<double>("ParamVMax");
            double cos=Math.Cos((b-a)/2);
            if (Math.Abs(b-a)<Math.PI/2-.0001 || 1-cos<1e-6) continue;
            double[] Point(double u,double t)
            {
                using var x=new ComDispatch.OutDouble();
                using var y=new ComDispatch.OutDouble();
                using var z=new ComDispatch.OutDouble();
                if (!Convert.ToBoolean(surface.Call("GetPoint",u,t,x,y,z)))
                    throw new UserInputException("Нет координат поверхности трубы.");
                return new[]{x.Value,y.Value,z.Value};
            }
            var start=Point(a,v);
            var end=Point(b,v);
            var mid=Point((a+b)/2,v);
            var other=Point((a+b)/2,w);
            int axis=-1;
            for (int i=0;i<3;i++)
                if (Math.Abs(mid[i]-other[i])>.5*bounds[i]) axis=i;
            if (axis<0) continue;
            int j=(axis+1)%3,k=(axis+2)%3;
            if (Math.Abs(mid[j]-other[j])>.001 || Math.Abs(mid[k]-other[k])>.001) continue;
            // The midpoint of the chord lies at r*cos(half sweep) on the
            // middle radial line. This works for a full circle as well.
            double Center(int i)=>((start[i]+end[i])/2-cos*mid[i])/(1-cos);
            double x0=Center(j),y0=Center(k);
            double radius=Math.Sqrt(Math.Pow(mid[j]-x0,2)+Math.Pow(mid[k]-y0,2));
            if (radius>0) cylinders.Add((axis,x0,y0,radius));
        }
        if (cylinders.Count<2) return null;
        var outer=cylinders.OrderByDescending(c=>c.Radius).First();
        double d=2*outer.Radius;
        if (Math.Abs(bounds[(outer.Axis+1)%3]-d)>.01 || Math.Abs(bounds[(outer.Axis+2)%3]-d)>.01)
            return null;
        var bore=cylinders.Where(c=>c.Axis==outer.Axis && Math.Abs(c.X-outer.X)<.001 &&
            Math.Abs(c.Y-outer.Y)<.001 && c.Radius<outer.Radius-.001).Select(c=>c.Radius).ToArray();
        if (bore.Length==0 || bore.Max()-bore.Min()>.001) return null;
        return (d,outer.Radius-bore[0],bounds[outer.Axis]);
    }
}
