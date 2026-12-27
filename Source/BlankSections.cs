using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

// These choices only affect the blanks list and its optional supplies page.
// The full product, cutting layouts and PDO retain their original quantities.
internal sealed class BlankSections
{
    internal static readonly BlankSections Metal = new();
    internal readonly bool AllStock, Standard, Other, Materials, Plates;
    internal readonly decimal PlateVolume;
    internal bool HasSupplies => Standard || Other || Materials;

    internal BlankSections(bool allStock=false,bool standard=false,bool other=false,bool materials=false,
        bool plates=true,decimal plateVolume=.036m)
    {
        if (plateVolume<=0) throw new UserInputException("Объём пластины должен быть больше нуля.");
        (AllStock,Standard,Other,Materials,Plates,PlateVolume)=(allStock,standard,other,materials,plates,plateVolume);
    }

    internal static string EmptyHint(bool hasItems) => hasItems
        ? "В ведомости нет металла. В «Разделах» включите «Добавить изделия-заготовки и остальные детали»."
        : "В составе нет изготавливаемых деталей. Выберите разделы комплектующих.";

    internal bool Includes(BlankReportRow row) => AllStock || row.Metal;
    internal bool Includes(SpecificationSection section) => section switch
    {
        SpecificationSection.Standard=>Standard, SpecificationSection.Other=>Other,
        SpecificationSection.Materials=>Materials, _=>false
    };

    internal List<RequirementGroup> Components(IEnumerable<ComponentRow> rows,bool volume) => HasSupplies ?
        ProductionReports.Supplies(rows,volume,this).Where(g=>g.Rows.Count!=0).ToList() : new();

    private static readonly Regex Euro = new(@"(?<!\p{L})EURO[\s\-‐‑‒–—−]*лайт(?!\p{L})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Prefer the stock designation. If EURO-лайт appears only on the component,
    // keep that size as well, even when different boards share a generic material.
    internal string PlateType(ComponentRow row)
    {
        if (!Plates || row.SupplyKind!=BlankKind.Insulation) return "";
        if (Euro.IsMatch(row.Material))
        {
            string stock=StockPlan.Material(row);
            if (Regex.IsMatch(stock,@"\d")) return stock;
            foreach (var label in new[]{row.DisplayName,row.BodyName})
                if (Euro.IsMatch(label) && Regex.IsMatch(label,@"\d")) return label;
            return stock;
        }
        if (Euro.IsMatch(row.DisplayName)) return row.DisplayName;
        return Euro.IsMatch(row.BodyName) ? row.BodyName : "";
    }

    internal double? PlateCount(IEnumerable<ComponentRow> rows)
    {
        decimal total=0;
        foreach (var item in rows)
        {
            if (item.Amount.M3 is not double volume) return null;
            total+=(decimal)volume*item.Quantity;
        }
        return (double)decimal.Ceiling(total/PlateVolume);
    }
}
