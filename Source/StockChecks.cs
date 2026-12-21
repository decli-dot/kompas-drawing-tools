using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

internal static class StockChecks
{
    internal const string SourceNotice = "Сборочная обработка · заготовка по исходной M3D";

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
        if (row.ObliqueTubeCut) yield return new(ObliqueCut);
        if (row.CuttingTube is { } tube)
            yield return new($"Материал тела «{row.Material}» унаследован от сборки. В раскрое использована марка «{tube.Spec.Grade}» из свойств металлопроката. Проверьте марку и плотность");
        if (row.MissingTubeStock.Length!=0) yield return new(row.MissingTubeStock);
        if (row.CaptionIssue.Length!=0) yield return new(row.CaptionIssue);
        var roll=RollingIssue(row);
        if (roll.Length!=0) yield return new(roll,RollingLevel(row.ModelThickness ?? row.Spec.Thickness,row.RollDiameter));
    }

    internal static IEnumerable<string> Issues(ComponentRow row)
    {
        foreach (var issue in Findings(row)) yield return issue.Text;
    }
}
