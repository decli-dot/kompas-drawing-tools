using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace KompasDrawingTools;

[DataContract]
internal sealed class ProductFilter
{
    internal const string Part = "Деталь", Assembly = "Сборочная единица";
    internal const string Sheet = "Листовая", Turning = "Токарная", Tube = "Труборезная";
    internal const string Permanent = "Неразъёмная", Detachable = "Разъёмная", Combined = "Комбинированная";
    internal const string Pipe = "Сварка трубопроводов", Vessel = "Сварка ёмкостей", Structure = "Сварка металлоконструкций";
    internal const string Stainless = "Нерж. сталь", Carbon = "Углеродистая или низколегированная сталь";
    internal const string Mixed = "Сочетание сталей", OtherCategories = "II–IV";

    internal static readonly string[] Products = { Part, Assembly };
    internal static readonly string[] Parts = { Sheet, Turning, Tube };
    internal static readonly string[] Assemblies = { Permanent, Detachable, Combined };
    internal static readonly string[] Welds = { Pipe, Vessel, Structure };
    internal static readonly string[] Steels = { Stainless, Carbon };
    internal static readonly string[] SelectableSteels = { Stainless, Carbon, Mixed };
    internal static readonly string[] Categories = { "I", "II", "III", "IV" };

    [DataMember(EmitDefaultValue = false)] public string? Product { get; set; }
    [DataMember(EmitDefaultValue = false)] public string? Type { get; set; }
    [DataMember(EmitDefaultValue = false)] public string? Weld { get; set; }
    [DataMember(EmitDefaultValue = false)] public string? Steel { get; set; }
    [DataMember(EmitDefaultValue = false)] public string? Category { get; set; }

    internal bool IsWeld => Product == Assembly && Type == Permanent;
    internal bool IsPipe => IsWeld && Weld == Pipe;
    internal string[] Types => Product == Part ? Parts : Product == Assembly ? Assemblies : Array.Empty<string>();
    internal string? AutoRa => Product != Part ? null : Type == Turning ? "6,3" : Type == Sheet || Type == Tube ? "12,5" : null;
    internal string Title => string.Join(" · ", new[] { Product, Type, Weld, Steel, Category == null ? null : "кат. " + Category }
        .Where(s => s != null));
    internal bool Complete => Product != null && Type != null && (!IsWeld || Weld != null && Steel != null && (!IsPipe || Category != null));

    internal bool Valid => (Product == null || Products.Contains(Product)) &&
        (Type == null || Types.Contains(Type)) && (Weld == null || IsWeld && Welds.Contains(Weld)) &&
        (Steel == null || IsWeld && Weld != null && SelectableSteels.Contains(Steel)) &&
        (Category == null || IsPipe && Categories.Contains(Category));

    internal bool Includes(ProductFilter choice) => Product != null && Product == choice.Product &&
        (Type == null || Type == choice.Type) && (Weld == null || Weld == choice.Weld) &&
        (Steel == null || Steel == choice.Steel) && (Category == null || Category == choice.Category);
}

[DataContract]
internal sealed class FilterPreset
{
    [DataMember] public ProductFilter Filter { get; set; } = new ProductFilter();
    [DataMember(EmitDefaultValue = false)] public string? Variant { get; set; }
    [DataMember(EmitDefaultValue = false)] public string? VariantFingerprint { get; set; }
    [DataMember(EmitDefaultValue = false)] public bool? InsertDemand { get; set; }
    [DataMember(EmitDefaultValue = false)] public List<CatalogComponent>? Components { get; set; }
    internal bool Valid => Filter?.Valid == true && Filter.Complete && (Components == null ||
        Filter.Type == ProductFilter.Combined && Components.All(c => c?.Filter?.Valid == true && c.Filter.Complete &&
            c.Filter.Product == ProductFilter.Assembly && (c.Filter.Type == ProductFilter.Permanent || c.Filter.Type == ProductFilter.Detachable) &&
            !string.IsNullOrWhiteSpace(c.Source)));
    internal string Label => Filter.Title + (Components?.Count > 0 ? " / " + string.Join(" + ", Components) : "") +
        (Variant == null ? "" : " — " + Variant);
    public override string ToString() => Label;
}

internal static class DemandSelection
{
    // Hide a whole subtree with its parent and omit headings whose eligible children are all filtered out.
    internal static DemandTemplate? Build(DemandTemplate? source, ProductFilter? choice)
    {
        if (source == null || choice == null || choice.Product == null) return source;
        if (source.Scope?.Includes(choice) != true) return null;
        var rows = source.Contents;
        int index = 0;
        List<DemandEntry> Read(int level)
        {
            var result = new List<DemandEntry>();
            while (index < rows.Length && rows[index].Level >= level)
            {
                var row = rows[index++];
                bool hasChildren = index < rows.Length && rows[index].Level > row.Level;
                var children = hasChildren ? Read(row.Level + 1) : null;
                bool steel = row.Steel == null || row.Steel == choice.Steel;
                bool category = row.Category == null || row.Category == choice.Category ||
                    row.Category == ProductFilter.OtherCategories && choice.Category != null && choice.Category != "I";
                if (!steel || !category || children?.Count == 0) continue;
                result.Add(row);
                if (children != null) result.AddRange(children);
            }
            return result;
        }
        var selected = Read(0);
        return selected.Count == 0 ? null : new DemandTemplate { Name = source.Name, Scope = source.Scope, Entries = selected.ToArray() };
    }
}
