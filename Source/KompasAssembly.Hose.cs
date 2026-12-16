using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    // The profile property is normally in mm. Custom properties can also
    // contain the unit. A hose designation such as 12x18 is not a length.
    internal static double? ProfileMillimetres(string raw)
    {
        string text=raw.Trim().ToLowerInvariant().Replace('m','м');
        bool mm=text.EndsWith("мм",StringComparison.Ordinal);
        bool metres=!mm && text.EndsWith("м",StringComparison.Ordinal);
        if (mm || metres) text=text.Substring(0,text.Length-(mm ? 2 : 1)).TrimEnd();
        if (!double.TryParse(text.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out var value))
            return null;
        double length=metres ? value*1000 : value;
        return length is >0 and <double.PositiveInfinity ? length : null;
    }

    internal static double? HoseCaption(string text)
    {
        var match=Regex.Match(text,@"(?<![\p{L}\d])(?:L|длина)\s*[:=]?\s*(\d+(?:[.,]\d+)?\s*(?:мм|mm|м|m)?)(?=$|@/|[\s;,)])",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        return match.Success ? ProfileMillimetres(match.Groups[1].Value) : null;
    }

    private void ReadHoseLength(ComDispatch source,ComponentRow row,ComDispatch? length)
    {
        double? mm=ProfileLength(source,length,row) ?? HoseCaption(row.BodyName) ??
            HoseCaption(row.Name) ?? HoseCaption(row.Material);
        if (!mm.HasValue)
        {
            try
            {
                if (row.Kind==ComponentKind.Body) mm=HoseGeometry(source,row.Amount.M3);
                else if (row.Kind==ComponentKind.Part)
                {
                    using var feature=As(source,"IFeature7");
                    var solids=feature.GetById(2010,"ResultBodies");
                    foreach (var value in Objects(solids))
                    {
                        if (solids is Array { Length: > 1 }) break;
                        using var body=As(value,"IBody7");
                        if (body.GetBool("IsSolid"))
                            mm=ProfileLength(body,length,row) ?? HoseGeometry(body,ReadAmount(body).M3);
                    }
                }
            }
            catch (Exception e) when (e is COMException or UserInputException) { }
        }
        var amount=row.Amount;
        row.Amount=new MaterialAmount(amount.Kg,amount.M3,amount.DensityKgM3,mm/1000);
    }

    // For a swept annulus V = cross-section * centreline length. Require
    // two matching end rings and check both wall areas, including bends.
    // A bounding box, an assigned mass or a nominal bore cannot establish L.
    private double? HoseGeometry(ComDispatch body,double? m3)
    {
        if (m3==null) return null;
        using var feature=As(body,"IFeature7");
        var ends=new List<(double Inner,double Outer,double Area)>();
        var walls=new Dictionary<double,double>();
        foreach (var item in Objects(feature.Get<object>("ModelObjects",6)))
        {
            using var face=As(item,"IFace");
            var radii=new List<double>();
            foreach (var value in Objects(face.Get<object>("LimitingEdges")))
            {
                using var edge=As(value,"IEdge");
                if (!edge.GetBool("IsCircle")) return null;
                using var curve=edge.RequireObject("MathCurve");
                double r=curve.Get<double>("Radius");
                if (r<=0 || Math.Abs(Convert.ToDouble(edge.Call("GetLength",1))-2*Math.PI*r)>.001) return null;
                radii.Add(Math.Round(r,6));
            }
            if (radii.Count!=2) return null;
            double area=Convert.ToDouble(face.Call("GetArea",1));
            if (face.GetBool("IsPlanar")) ends.Add((radii.Min(),radii.Max(),area));
            else
            {
                if (radii[0]!=radii[1]) return null;
                walls.TryGetValue(radii[0],out var previous);
                walls[radii[0]]=previous+area;
            }
        }
        if (ends.Count!=2 || walls.Count!=2) return null;
        var (inner,outer,_)=ends[0];
        if (inner!=ends[1].Inner || outer!=ends[1].Outer || !walls.TryGetValue(inner,out var a) ||
            !walls.TryGetValue(outer,out var b)) return null;
        return HoseMillimetres(m3.Value,inner,outer,ends[0].Area,ends[1].Area,a,b);
    }

    internal static double? HoseMillimetres(double m3,double inner,double outer,double first,double last,
        double inside,double outside)
    {
        if (!(m3>0 && outer>inner && inner>0)) return null;
        double section=Math.PI*(outer*outer-inner*inner);
        double mm=m3*1e9/section;
        bool Near(double actual,double expected) => Math.Abs(actual-expected)<=Math.Max(.001,expected*1e-5);
        return Near(first,section) && Near(last,section) && Near(inside,2*Math.PI*inner*mm) &&
            Near(outside,2*Math.PI*outer*mm) ? Math.Round(mm,6) : null;
    }
}
