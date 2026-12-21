using System;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

// The steel specification belongs to the current body. Neither BodyId nor
// the material of a similar profile in a different embodiment is evidence.
internal sealed class TubeStock
{
    internal readonly string Material;
    internal readonly ProductMaterial Spec;
    private readonly double? statedLength;

    private TubeStock(string material,double? length)
    {
        Material=material;
        Spec=new ProductMaterial(material);
        statedLength=length;
    }

    internal static TubeStock? FromProfile(bool inherited,string profile,string section,string steel,string length)
    {
        if (!inherited) return null;
        var prefix=Regex.Match(profile.Trim(),@"^Труба\b",RegexOptions.IgnoreCase);
        if (!prefix.Success) return null;
        // @130 is the diameter glyph in the section text returned by KOMPAS.
        var size=Regex.Match(section.Trim(),
            @"^(?<round>@130|[Ø⌀Ф])?\s*(?<size>\d+(?:[.,]\d+)?(?:\s*[xх×*]\s*\d+(?:[.,]\d+)?){1,2})$",
            RegexOptions.IgnoreCase);
        if (!size.Success) return null;
        string grade=Regex.Replace(steel.Trim(),@"^Сталь\s+","",RegexOptions.IgnoreCase);
        if (grade.Length==0 || grade.Contains(";") || grade.Contains("$") || profile.Contains(";")) return null;
        string suffix=profile.Trim().Substring(prefix.Length).Trim();
        string material="Труба "+size.Groups["size"].Value+(suffix.Length==0 ? "" : " "+suffix)+";"+grade;
        double? mm=KompasAssembly.ProfileMillimetres(length);
        if (length.Trim().Length!=0 && mm==null) return null;
        var stock=new TubeStock(material,mm);
        var spec=stock.Spec;
        if (!spec.Pipe || spec.Grade.Length==0 || spec.SectionAreaMm2 is not (>0 and <double.PositiveInfinity) ||
            size.Groups["round"].Success && !spec.RoundPipe) return null;
        return stock;
    }

    internal bool Matches(double diameter,double wall) =>
        Spec.OuterDiameter is double d && Spec.WallThickness is double t &&
        Math.Abs(diameter-d)<.001 && Math.Abs(wall-t)<.001;

    // Use independently measured length for the saw, retaining model material
    // and IGES eligibility on the original row.
    internal void Confirm(ComponentRow row,double length)
    {
        if (!row.CreatedByEasySteel || row.Kind!=ComponentKind.Body || !row.IsItem ||
            !(length>0 && length<double.PositiveInfinity) ||
            statedLength is double mm && ProductMaterial.RoundDimension(mm)!=ProductMaterial.RoundDimension(length)) return;
        row.CuttingTube=this;
        row.MissingTubeStock="";
        row.TubeLengthMm=Math.Round(length,6);
        row.Dimensions=ProductMaterial.Dimension(row.TubeLengthMm.Value);
    }
}

internal sealed partial class KompasAssembly
{
    private sealed class StockFields : IDisposable
    {
        internal ComDispatch? Length, Billet, Section, Profile, Steel, Grade;

        internal void Add(ComDispatch property)
        {
            string name=property.Get<string>("Name").Trim();
            switch (name.ToLowerInvariant())
            {
                case "длина профиля": Length??=property.Retain(); break;
                case "сечение": Section??=property.Retain(); break;
                case "наименование профиля гост, ту": Profile??=property.Retain(); break;
                case "наименование или марка металла гост, ту": Steel??=property.Retain(); break;
                case "наименование материала": Grade??=property.Retain(); break;
                default: if (ProductMaterial.BilletField(name)) Billet??=property.Retain(); break;
            }
        }

        public void Dispose()
        {
            Length?.Dispose();
            Billet?.Dispose();
            Section?.Dispose();
            Profile?.Dispose();
            Steel?.Dispose();
            Grade?.Dispose();
        }
    }

    private TubeStock? InheritedTube(ComDispatch body,StockFields fields)
    {
        if (fields.Section==null || fields.Profile==null || fields.Steel==null && fields.Grade==null) return null;
        try
        {
            using var mass=As(body,"IMassInertiaParam7");
            bool inherited=mass.GetBool("SourceData");
            if (!inherited) return null;
            using var keeper=As(body,"IPropertyKeeper");
            string Read(ComDispatch? field) => field==null ? "" : ReadProperty(keeper,field);
            string steel=Read(fields.Steel);
            return TubeStock.FromProfile(inherited,Read(fields.Profile),Read(fields.Section),
                steel.Length!=0 ? steel : Read(fields.Grade),Read(fields.Length));
        }
        catch (COMException ex) when (!AssemblyUnavailableException.Shared(ex)) { return null; }
        catch (InvalidCastException) { return null; }
    }
}
