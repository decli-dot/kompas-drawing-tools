using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace KompasDrawingTools;

// A blank key is the fallback for sheets without a model format. The other
// keys include the thickness, grade, finish and standards used for nesting.
[DataContract]
internal sealed class SheetFormat
{
    [DataMember] internal readonly string Key;
    [DataMember] internal readonly double Width, Length;
    internal SheetFormat(string key, double width, double length)
    {
        Key = key;
        Width = Math.Min(width,length);
        Length = Math.Max(width,length);
    }
    internal string Size => ProductMaterial.Mm(Width)+" × "+ProductMaterial.Mm(Length);
    internal static bool Valid(SheetFormat[] entries) =>
        entries.All(e => e != null && e.Key != null && e.Width > StockPlan.Edge*2 &&
            e.Length >= e.Width && e.Length <= 100000) &&
        entries.Select(e => e.Key).Distinct().Count() == entries.Length;
    internal static bool Same(SheetFormat[] a, SheetFormat[] b) =>
        ReferenceEquals(a,b) || a.Length==b.Length && a.All(i =>
            b.Any(j => j.Key==i.Key && j.Width==i.Width && j.Length==i.Length));
    internal static SheetFormat? Find(SheetFormat[] entries,string key) =>
        entries.FirstOrDefault(e=>e.Key==key) ?? entries.FirstOrDefault(e=>e.Key=="");

    // Preserve the source row for the explanation in the cutting report.
    internal static Dictionary<string,ComponentRow[]> ModelFormats(IEnumerable<ComponentRow> rows) =>
        rows.Where(r=>r.IsItem && r.Spec.SheetSize.HasValue).GroupBy(r=>r.Spec.StockKey)
            .ToDictionary(g=>g.Key,g=>g.GroupBy(r=>r.Spec.SheetSize!.Value).Select(f=>f.First()).ToArray());

    internal static ComponentRow[] Missing(IReadOnlyList<ComponentRow> rows,SheetFormat[] entries)
    {
        if (entries.Any(f=>f.Key=="")) return Array.Empty<ComponentRow>();
        var known=ModelFormats(rows);
        return rows.Where(r=>r.BaseDxf && !r.Spec.SheetSize.HasValue && r.Spec.Thickness.HasValue && r.Spec.Grade.Length!=0)
            .GroupBy(r=>r.Spec.StockKey)
            .Where(g=>Find(entries,g.Key)==null && (!known.TryGetValue(g.Key,out var sizes) || sizes.Length!=1))
            .Select(g=>g.First()).OrderBy(r=>r.Spec.Thickness).ToArray();
    }
}
