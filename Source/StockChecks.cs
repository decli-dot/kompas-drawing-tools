using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

internal static class StockChecks
{
    internal static string SourceDifference(ComponentRow row,double? volume,double? installedLength)
    {
        const string source="Сборочная обработка · заготовка по исходной M3D";
        if ((row.BarLengthMm ?? row.TubeLengthMm) is double original && installedLength is double assembly &&
            Math.Abs(assembly-original)>.001)
            return source+" "+ProductMaterial.Mm(original)+" мм, в сборке "+ProductMaterial.Mm(assembly)+" мм";
        if (row.Amount.M3 is double before && volume is double after &&
            Math.Abs(before-after)>Math.Max(before*1e-6,1e-12))
            return source+". Объём в сборке отличается";
        return source;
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

    internal static string LengthIssue(ComponentRow row, double? geometry)
    {
        if (!row.NoDrawing || !row.Spec.Pipe ||
            (CaptionLength(row.BodyName) ?? CaptionLength(row.Name)) is not double given) return "";
        if (geometry is not double actual)
            return $"Труба БЧ · в названии L = {ProductMaterial.Mm(given)} мм. Не удалось проверить длину по геометрии";
        if (ProductMaterial.RoundDimension(given)==ProductMaterial.RoundDimension(actual)) return "";
        return $"Труба БЧ · размеры в сборке расходятся. В названии L = {ProductMaterial.Mm(given)} мм, по модели {ProductMaterial.Mm(actual)} мм";
    }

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
        if ((row.ModelThickness ?? row.Spec.Thickness) is not double t || t<=0)
            return "Обечайка · не определена толщина листа";
        if (t<1-1e-6) return "";
        double minimum=t>1+1e-6 ? 330 : 95;
        if (row.RollDiameter is not double d || !(d>0))
            return $"Обечайка · не определён внутренний диаметр вальцовки, минимум Ø{minimum} мм";
        // This is the machine's minimum diameter. Tenth-mm rounding applies to bend spacing.
        return d >= minimum - 1e-6 ? "" :
            $"Обечайка · внутренний диаметр вальцовки Ø{d.ToString("0.######", CultureInfo.GetCultureInfo("ru-RU"))} мм, минимум Ø{minimum} мм для листа {ProductMaterial.Mm(t)} мм";
    }

    internal static IEnumerable<string> Issues(ComponentRow row)
    {
        if (row.ProfileIssue.Length!=0) yield return row.ProfileIssue;
        if (row.CaptionIssue.Length!=0) yield return row.CaptionIssue;
        var roll=RollingIssue(row);
        if (roll.Length!=0) yield return roll;
    }
}
