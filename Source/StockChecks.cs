using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

internal static class StockChecks
{
    internal const string SourceNotice = "Сборочная обработка · заготовка по исходной M3D";

    internal static void SheetGauges(ComponentRow row,IEnumerable<double> gauges)
    {
        var sizes=gauges.Where(d=>d>0 && d<double.PositiveInfinity).Select(d=>Math.Round(d,6))
            .Distinct().OrderBy(d=>d).ToArray();
        if (sizes.Length==0) return;
        bool mixed=sizes.Last()-sizes.First()>.0001;
        row.ModelThickness=mixed ? null : sizes[0];
        row.GaugeIssue=mixed ? "В листовых операциях разные толщины · "+
            string.Join(sizes.Length==2 ? " и " : ", ",sizes.Select(ProductMaterial.Mm))+" мм. Проверьте активные операции и отдельные тела. Единая развёртка недоступна" : "";
    }

    internal static void CompareDensities(IEnumerable<ComponentRow> rows)
    {
        // StockKey retains material, grade, thickness, finish and standard.
        // A different sheet format alone does not change the density.
        var sheets=new List<ComponentRow>();
        foreach (var row in rows)
        {
            row.DensityIssue="";
            if (row.IsItem && row.Spec.Sheet && row.Spec.Grade.Length>0 && row.Spec.Thickness.HasValue &&
                row.Spec.StockKey.Length>0 && row.Amount.DensityKgM3 is >0 and <double.PositiveInfinity)
                sheets.Add(row);
        }
        foreach (var group in sheets.GroupBy(r=>r.Spec.StockKey))
        {
            double min=group.Min(r=>r.Amount.DensityKgM3!.Value),max=group.Max(r=>r.Amount.DensityKgM3!.Value);
            if (max-min<=Math.Max(.01,max*1e-6)) continue;
            string range=ProductMaterial.Mm(min)+"–"+ProductMaterial.Mm(max)+" кг/м³";
            foreach (var row in group)
                row.DensityIssue="Плотность одного материала различается · "+range+". В модели "+
                    ProductMaterial.Mm(row.Amount.DensityKgM3!.Value)+" кг/м³. Уточните плотность для расчёта массы заготовки";
        }
    }

    internal static string SourceDifference(ComponentRow row,double? volume,double? installedLength)
    {
        if ((row.BarLengthMm ?? row.TubeLengthMm) is double original && installedLength is double assembly &&
            Math.Abs(assembly-original)>.001)
            return SourceNotice+" "+ProductMaterial.Mm(original)+" мм, в сборке "+ProductMaterial.Mm(assembly)+" мм";
        if (row.Amount.M3 is double before && volume is double after &&
            Math.Abs(before-after)>Math.Max(before*1e-6,1e-12))
            return SourceNotice+". Объём в сборке отличается";
        return SourceNotice;
    }

    // An unset section must be checked before the default "Детали" fallback.
    internal static bool Placeholder(ComponentRow row) =>
        row.Kind == ComponentKind.Body &&
        Regex.IsMatch(row.Name.Trim(), @"^Тел[оа](?:\s*[:№]?\s*\d+)?$", RegexOptions.IgnoreCase) &&
        (string.IsNullOrWhiteSpace(row.Material) || string.IsNullOrWhiteSpace(row.SectionName));

    internal static double? CaptionLength(string title)
    {
        var match = Regex.Match(title, @"(?<![\p{L}\d])(?:L|Длина)\s*[:=]?\s*(\d+(?:[.,]\d+)?)\s*(?:мм|mm)?\s*(?:$|@/|[;,)])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success && double.TryParse(match.Groups[1].Value.Replace(',','.'),NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,out double value) && value>0 && value<1e8 ? value : null;
    }

    internal const string ObliqueCut = "Труба БЧ · косой рез. Требуется чертёж. Снимите признак БЧ";
    internal const string UnverifiedLength = "Не удалось проверить длину по геометрии";

    // The finished part can be shorter than its blank. Keep the measured
    // length separate and show any allowance instead of losing it in a parent.
    internal static void TubeLength(ComponentRow row,double? declared,double? measured,double? caption=null)
    {
        static double? Valid(double? value) => value is >0 and <double.PositiveInfinity ? Math.Round(value.Value,6) : null;
        row.DeclaredLengthMm=declared=Valid(declared);
        row.MeasuredLengthMm=measured=Valid(measured);
        bool useField=declared.HasValue && (!measured.HasValue || declared.Value>=measured.Value);
        row.TubeLengthMm=useField ? declared : measured ?? Valid(caption);
        row.LengthIssue="";
        row.LengthSource=useField ? "по свойству «Длина профиля»" :
            measured.HasValue && row.SweptTube ? "по оси кинематической операции" : measured.HasValue ? "по геометрии" :
            row.TubeLengthMm.HasValue ? "по названию" : "";
        row.Dimensions=row.TubeLengthMm is double length ? ProductMaterial.Dimension(length) : "";
        if (declared is double d && measured is double m && Math.Abs(d-m)>=.05)
            row.LengthIssue=$"Длина профиля {ProductMaterial.Mm(d)} мм, по геометрии {ProductMaterial.Mm(m)} мм. "+
                $"В раскрое {ProductMaterial.Mm(row.TubeLengthMm!.Value)} мм. Проверьте длину и припуск по КД";
    }

    // Cutting and drilling only remove material. Use the actual span of
    // the model here, even when a longer blank is specified for the saw.
    internal static void CheckTubeVolume(ComponentRow row, Func<bool>? confirmStraight = null)
    {
        if (!row.Spec.Pipe || row.MissingTubeStock!="" ||
            (row.TubeAreaMm2 ?? row.Spec.SectionAreaMm2) is not double area || !(area>0) ||
            row.MeasuredLengthMm is not double length || !(length>0) ||
            row.Amount.M3 is not double volume || !(volume>0 && volume<double.PositiveInfinity)) return;
        double section=volume*1e9/length;
        // Allow for integration and rounding in the mass properties.
        if (section<=area*1.001) return;
        // The reported volume of a long, plain structural tube can differ
        // from both analytic end faces. Never relax the general volume guard.
        if (row.Kind == ComponentKind.Body && row.CreatedByEasySteel && row.Spec.RoundPipe && section <= area * 1.01 &&
            row.TubeAreaMm2 == null && row.LengthIssue == "" && !row.ObliqueTubeCut && confirmStraight?.Invoke() == true)
        {
            row.TubeVolumeIssue = "Оба торца и стенки подтверждают сечение трубы. Объём в свойствах модели выше расчётного. Проверьте массу";
            return;
        }
        string reason=row.Spec.RoundPipe && row.Spec.OuterDiameter is double d &&
            Math.Abs(section-Math.PI*d*d/4)<=section*.001
            ? "Объём соответствует сплошному цилиндру"
            : "Объём тела больше объёма трубной заготовки";
        row.MissingTubeStock=$"{reason}. Проверьте сечение «{row.Spec.Stock}» и полость модели. В раскрой труб не включена";
    }

    internal static string LengthIssue(ComponentRow row, double? geometry)
    {
        if (!row.NoDrawing || !row.Spec.Pipe) return "";
        if ((CaptionLength(row.BodyName) ?? CaptionLength(row.Name)) is not double given)
            return geometry==null && row.Spec.ProfileSection!=null ? "Труба БЧ · "+UnverifiedLength : "";
        if (geometry is not double actual)
            return $"Труба БЧ · в названии L = {ProductMaterial.Mm(given)} мм. {UnverifiedLength}";
        if (ProductMaterial.RoundDimension(given)==ProductMaterial.RoundDimension(actual)) return "";
        return $"Труба БЧ · размеры в сборке расходятся. В названии L = {ProductMaterial.Mm(given)} мм, по модели {ProductMaterial.Mm(actual)} мм";
    }

    internal static (double Diameter,double Wall)? MeasureTube(SolidProfile front,SolidProfile back,
        double area,double opposite,double length)
    {
        var edges=front.Flat.Geometry;
        if (edges.Count!=2 || edges[0].Kind!="CIRCLE" || edges[1].Kind!="CIRCLE" || front.Key!=back.Key) return null;
        var a=edges[0].Points;
        var b=edges[1].Points;
        double outer=Math.Max(a[2],b[2]), inner=Math.Min(a[2],b[2]);
        double ring=Math.PI*(outer*outer-inner*inner);
        if (!(length>2*outer && length<double.PositiveInfinity && inner>0 && ring>0 &&
            Math.Abs(a[0]-b[0])<.00001 && Math.Abs(a[1]-b[1])<.00001 &&
            Math.Abs(area-ring)<ring*1e-7 && Math.Abs(opposite-ring)<ring*1e-7)) return null;
        return (outer*2,outer-inner);
    }

    internal static string MissingTubeStock((double Diameter,double Wall) tube,double length) =>
        $"По геометрии труба Ø{ProductMaterial.Mm(tube.Diameter)} × {ProductMaterial.Mm(tube.Wall)} мм, " +
        $"L = {ProductMaterial.Mm(length)} мм. Проверьте сортамент и марку материала. В раскрой труб не включена";

    internal static string PlateIssue(ComponentRow row, SheetLayout layout)
    {
        if (!row.NoDrawing || row.Plate is not { } plate) return "";
        double thickness=row.ModelThickness ?? plate.Thickness;
        if (plate.Fits(layout.Width,layout.Height,thickness)) return "";
        return $"Пластина БЧ · размеры в сборке расходятся. В названии {plate.Description}, контур DXF {layout.Dimensions} мм, S = {ProductMaterial.Mm(thickness)} мм";
    }

    // Only a single solid with an independently matching transverse section can
    // disambiguate a conflicting rectangular profile. Keep original CAD data intact.
    internal static double? ConfirmProfile(ComponentRow row, ComponentRow body, (double X,double Y,double Z)? size)
    {
        if (!row.Spec.Pipe || row.Spec.RoundPipe || !body.Spec.Pipe || body.Spec.RoundPipe ||
            size is not { } b || row.Spec.AxialMillimeters(b.X,b.Y,b.Z)!=null ||
            body.Spec.AxialMillimeters(b.X,b.Y,b.Z) is not double length) return null;
        row.UseConfirmedProfile(body);
        return length;
    }

    internal static string RollingIssue(ComponentRow row)
    {
        if (!row.RolledShell || !BendRules.MetalSheet(row)) return "";
        string issue=RollingDiameterIssue(row.ModelThickness ?? row.Spec.Thickness,row.RollDiameter);
        return issue.Length==0 ? "" : "Обечайка · "+issue;
    }

    // Both native shells and rolled portions of a bent sheet use the same machine.
    internal static string RollingDiameterIssue(double? thickness,double? diameter)
    {
        if (thickness is not double t || t<=0)
            return "не определена толщина листа";
        if (t<1-1e-6) return "";
        double minimum=t>1+1e-6 ? 330 : 95;
        if (diameter is not double d || !(d>0))
            return $"не определён внутренний диаметр вальцовки, минимум Ø{minimum} мм";
        // The machine's minimum diameter has no bend distance allowance.
        return d >= minimum - 1e-6 ? "" :
            $"внутренний диаметр вальцовки Ø{d.ToString("0.######", CultureInfo.GetCultureInfo("ru-RU"))} мм, минимум Ø{minimum} мм для листа {ProductMaterial.Mm(t)} мм";
    }

    internal static IssueLevel RollingLevel(double? thickness, double? diameter) =>
        thickness > 0 && diameter > 0 ? IssueLevel.Error : IssueLevel.Warning;

    internal static IEnumerable<ReviewIssue> Findings(ComponentRow row)
    {
        if (row.ProfileIssue.Length!=0) yield return new(row.ProfileIssue);
        if (row.LengthIssue.Length!=0) yield return new(row.LengthIssue);
        if (row.ObliqueTubeCut) yield return new(ObliqueCut);
        if (row.BeamIssue.Length!=0) yield return new(row.BeamIssue,IssueLevel.Error);
        if (row.Beam?.Oblique==true)
            yield return new(row.Spec.SectionName+" · косой рез. В раскрое полный габарит вдоль оси. Проверьте углы и припуски по чертежу");
        if (row.CuttingTube is { LocalProfile:true })
            yield return new("Профильная труба · сечение, длина и марка подтверждены по телу и свойствам профиля",IssueLevel.Recommendation);
        else if (row.CuttingTube is { } tube)
            yield return new($"Материал тела «{row.Material}» унаследован от сборки. В раскрое использована марка «{tube.Spec.Grade}» из свойств металлопроката. Проверьте марку и плотность");
        if (row.TubeVolumeIssue.Length!=0) yield return new(row.TubeVolumeIssue);
        if (row.MissingTubeStock.Length!=0)
            yield return new(row.MissingTubeStock,row.Spec.Pipe ? IssueLevel.Error : IssueLevel.Warning);
        if (row.CaptionIssue.Length!=0) yield return new(row.CaptionIssue);
        var roll=RollingIssue(row);
        if (roll.Length!=0) yield return new(roll,RollingLevel(row.ModelThickness ?? row.Spec.Thickness,row.RollDiameter));
    }

    internal static IEnumerable<string> Issues(ComponentRow row)
    {
        foreach (var issue in Findings(row)) yield return issue.Text;
    }
}
