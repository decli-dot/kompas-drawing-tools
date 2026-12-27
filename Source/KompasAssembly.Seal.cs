using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace KompasDrawingTools;

// A sealing profile is not sheet or tube stock. Retain three separate
// measurements. None of these is an instruction to cut a piece to length.
internal sealed class SealProfile
{
    internal readonly double? Stated, Centre, Outside;
    internal SealProfile(double? stated=null,double? centre=null,double? outside=null) =>
        (Stated,Centre,Outside)=(stated,centre,outside);
    internal string Key => FormattableString.Invariant($"{Stated:R}/{Centre:R}/{Outside:R}");

    internal static bool Matches(ComponentRow row) => row.IsItem && row.Material.Length!=0 && !row.Sheet && !row.Spec.Sheet &&
        !row.Spec.BarStock && !row.Spec.RoundBar && !row.Spec.Billet && !row.BeamCandidate &&
        (Regex.IsMatch(row.Material.Trim(),@"^(?:уплотнитель(?!\p{L})|уплотнительн\p{L}*\s+профил|профиль\s+уплотнительн)",
            RegexOptions.IgnoreCase) ||
         Regex.IsMatch(row.Name,@"\b(?:уплотнительн\p{L}*\s+профил|профиль\s+уплотнительн)",RegexOptions.IgnoreCase)
             && !BendRules.IdentifiedMetal(row.Material));

    internal string Measurements => string.Join(". ",new[]{
        Stated is double l ? $"Длина профиля в свойствах {ProductMaterial.Mm(l)} мм" : "",
        Centre is double c ? $"Оценка по объёму и сечению {ProductMaterial.Mm(c)} мм" : "",
        Outside is double edge ? $"Длина наружной кромки {ProductMaterial.Mm(edge)} мм" : ""
    }.Where(v=>v.Length!=0));

    internal string Description => "Уплотнительный профиль. "+(Measurements!="" ? Measurements+". " : "")+
        "Выберите поставку целиком или задайте длину отрезка с припуском. Раскрой → Выбрать заготовку…";

    // Matched polygonal sections and a swept body give a geometric estimate
    // V/A. It is not a neutral fibre, a stretch allowance or a cut length.
    internal sealed class Section
    {
        internal readonly double Area;
        internal readonly double[] Distances;
        internal readonly (double X,double Y,double Z) Centre;

        internal Section(double area,IReadOnlyList<(double X,double Y,double Z)> points)
        {
            Area=area;
            Centre=(points.Average(p=>p.X),points.Average(p=>p.Y),points.Average(p=>p.Z));
            var distances=new List<double>();
            for (int i=0;i<points.Count;i++)
            for (int j=0;j<i;j++) distances.Add(Distance(points[i],points[j]));
            Distances=distances.OrderBy(n=>n).ToArray();
        }

        private static double Distance((double X,double Y,double Z) a,(double X,double Y,double Z) b)
        {
            double x=a.X-b.X,y=a.Y-b.Y,z=a.Z-b.Z;
            return Math.Sqrt(x*x+y*y+z*z);
        }

        internal static double? Estimate(IReadOnlyList<Section> sections,double? volume)
        {
            if (volume is not (>0 and <double.PositiveInfinity)) return null;
            double? result=null;
            for (int i=0;i<sections.Count;i++)
            for (int j=0;j<i;j++)
            {
                var a=sections[i]; var b=sections[j];
                if (a.Area<=0 || Math.Abs(a.Area-b.Area)>a.Area*1e-7 || a.Distances.Length<3 ||
                    a.Distances.Length!=b.Distances.Length ||
                    a.Distances.Where((n,k)=>Math.Abs(n-b.Distances[k])>.001).Any()) continue;
                double chord=Distance(a.Centre,b.Centre),length=volume.Value*1e9/a.Area;
                // Exclude opposite strips and ambiguous pairs of matching faces.
                if (!(chord>a.Distances.Last() && length>=chord-.001 && length<double.PositiveInfinity)) continue;
                if (result.HasValue) return null;
                result=Math.Round(length,6);
            }
            return result;
        }
    }
}

internal sealed partial class KompasAssembly
{
    private SealProfile ReadSeal(ComDispatch part,ComDispatch body,ComponentRow row,
        StockFields fields,bool single,double? volume,CancellationToken token)
    {
        double? stated=null;
        try
        {
            var properties=fields.Resolve();
            if (single && properties.Length==null && row.FileName.EndsWith(".m3d",StringComparison.OrdinalIgnoreCase) &&
                System.IO.File.Exists(row.FileName))
                properties=fields.Branch(row.FileName,f=>ReadOwnerFields(row.FileName,f)).Resolve();
            if (properties.Length!=null)
            {
                if (single) stated=ProfileLength(part,properties.Length,row);
                stated??=ProfileLength(body,properties.Length,row);
            }
            using var solid=As(body,"IFeature7");
            var ends=new List<SealProfile.Section>();
            bool circular=true, swept=true;
            double largest=0;
            int faces=0;
            foreach (var obj in Objects(solid.Get<object>("ModelObjects",6)))
            {
                token.ThrowIfCancellationRequested();
                if (++faces>128) return new SealProfile(stated);
                using var face=As(obj,"IFace");
                bool plane=face.GetBool("IsPlanar");
                if (!plane && !face.GetBool("IsCylinder")) swept=false;
                if (!swept && !circular) break;
                if (!circular && !plane) continue;
                var points=new List<(double,double,double)>();
                bool polygon=plane && swept && Objects(face.Get<object>("Loops")).Count()==1;
                foreach (var edgeObject in Objects(face.Get<object>("LimitingEdges")))
                {
                    using var edge=As(edgeObject,"IEdge");
                    if (circular)
                    {
                        if (edge.GetBool("IsCircle"))
                        {
                            using var curve=edge.RequireObject("MathCurve");
                            double r=curve.Get<double>("Radius"),len=Convert.ToDouble(edge.Call("GetLength",1));
                            if (r>0 && Math.Abs(2*Math.PI*r-len)<.001) largest=Math.Max(largest,len);
                            else circular=false;
                        }
                        else circular=false;
                    }
                    if (polygon && edge.GetBool("IsStraight") && points.Count<48)
                    {
                        for (int n=0;n<2;n++)
                        {
                            using var x=new ComDispatch.OutDouble();
                            using var y=new ComDispatch.OutDouble();
                            using var z=new ComDispatch.OutDouble();
                            if (!Convert.ToBoolean(edge.Call("GetPoint",n==0,x,y,z))) { polygon=false; break; }
                            var p=(Math.Round(x.Value,6),Math.Round(y.Value,6),Math.Round(z.Value,6));
                            if (!points.Contains(p)) points.Add(p);
                        }
                    }
                    else polygon=false;
                    if (!polygon && !circular) break;
                }
                if (polygon && points.Count>=3)
                    ends.Add(new SealProfile.Section(Convert.ToDouble(face.Call("GetArea",1)),points));
            }
            return new SealProfile(stated,swept ? SealProfile.Section.Estimate(ends,volume) : null,
                circular && largest>0 ? Math.Round(largest,6) : null);
        }
        catch (Exception ex) when (ex is InvalidCastException or UserInputException or OverflowException ||
            ex is COMException && !AssemblyUnavailableException.Shared(ex))
        {
            return new SealProfile(stated);
        }
    }
}
