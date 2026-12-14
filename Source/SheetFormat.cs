using System;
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
}
