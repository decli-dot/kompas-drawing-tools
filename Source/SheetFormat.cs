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
    internal string Size => Dimensions(Width,Length);
    internal static string Dimensions(double width,double length) =>
        ProductMaterial.Mm(width)+" × "+ProductMaterial.Mm(length);
    internal static bool Valid(SheetFormat[] entries) =>
        entries.All(e => e != null && e.Key != null && e.Width > StockPlan.Edge*2 &&
            e.Length >= e.Width && e.Length <= 100000) &&
        entries.Select(e => e.Key).Distinct().Count() == entries.Length;
    internal static bool Same(SheetFormat[] a, SheetFormat[] b) =>
        ReferenceEquals(a,b) || a.Length==b.Length && a.All(i =>
            b.Any(j => j.Key==i.Key && j.Width==i.Width && j.Length==i.Length));
    internal static SheetFormat? Find(SheetFormat[] entries,string key) =>
        entries.FirstOrDefault(e=>e.Key==key) ?? entries.FirstOrDefault(e=>e.Key=="");

    // Old projects concatenated thickness and grade. Only a unique material
    // verified against the saved selection can inherit an individual size.
    // Never let a common fallback silently replace an ambiguous override.
    internal static SheetFormat[] Upgrade(SheetFormat[] entries,IReadOnlyList<ComponentRow> rows,
        IEnumerable<ComponentRow> placed,Func<ComponentRow[],SheetFormat[]?>? ask)
    {
        static bool Legacy(SheetFormat f) => f.Key.StartsWith("ЛИСТ|",StringComparison.Ordinal);
        var verified=new HashSet<string>(placed.Where(r=>!r.Spec.SheetSize.HasValue).Select(r=>r.Spec.StockKey));
        if (!entries.Any(Legacy) && verified.Count==0) return entries;
        var current=entries.Where(f=>!Legacy(f)).ToDictionary(f=>f.Key);
        var legacy=entries.Where(Legacy).ToDictionary(f=>f.Key);
        var candidates=rows.Where(r=>r.IsItem && r.Spec.LegacySheetKey is string key && legacy.ContainsKey(key)).ToArray();
        var shared=new HashSet<string>(candidates.GroupBy(r=>r.Spec.LegacySheetKey!)
            .Where(g=>g.Select(r=>r.Spec.StockKey).Distinct().Skip(1).Any()).Select(g=>g.Key));
        var pending=new Dictionary<string,ComponentRow>();
        foreach (var material in candidates.GroupBy(r=>r.Spec.StockKey))
        {
            if (current.ContainsKey(material.Key)) continue;
            var row=material.FirstOrDefault(r=>r.BaseDxf && !r.Spec.SheetSize.HasValue &&
                r.Spec.Thickness>0 && r.Spec.Grade.Length>0);
            if (row==null) continue;
            // The converse also occurs. A grade before the thickness and a
            // grade after it used to be two keys for the same material.
            var sizes=material.Select(r=>legacy[r.Spec.LegacySheetKey!]).Distinct().ToArray();
            var first=sizes[0];
            if (verified.Contains(material.Key) && sizes.All(f=>!shared.Contains(f.Key) &&
                f.Width==first.Width && f.Length==first.Length))
                current.Add(material.Key,new SheetFormat(material.Key,first.Width,first.Length));
            else pending.Add(material.Key,row);
        }
        // A saved board may previously have borrowed its size from a model
        // of another gauge, without an individual setting in the project.
        if (verified.Count>0)
            foreach (var row in Missing(rows,current.Values.ToArray()))
                if (verified.Contains(row.Spec.StockKey)) pending[row.Spec.StockKey]=row;
        if (pending.Count>0)
        {
            if (ask==null) throw new UserInputException("Уточните габариты листов. Прежний формат нельзя однозначно связать с материалом.");
            var picked=ask(pending.Values.ToArray()) ?? throw new OperationCanceledException();
            if (!Valid(picked) || picked.Length!=pending.Count || picked.Any(f=>!pending.ContainsKey(f.Key)))
                throw new UserInputException("Укажите габариты для каждого материала.");
            foreach (var entry in picked) current.Add(entry.Key,entry);
        }
        return legacy.Count==0 && pending.Count==0 ? entries : current.Values.ToArray();
    }

    // Preserve the source row for the explanation in the cutting report.
    internal static Dictionary<(string StockKey,double? Thickness),ComponentRow[]> ModelFormats(IEnumerable<ComponentRow> rows) =>
        rows.Where(r=>r.IsItem && r.Spec.SheetSize.HasValue && r.Spec.Thickness>0 && r.ThicknessIssue.Length==0)
            .GroupBy(r=>(r.Spec.StockKey,r.Spec.Thickness))
            .ToDictionary(g=>g.Key,g=>g.GroupBy(r=>r.Spec.SheetSize!.Value).Select(f=>f.First()).ToArray());

    internal static ComponentRow[] Missing(IReadOnlyList<ComponentRow> rows,SheetFormat[] entries)
    {
        if (entries.Any(f=>f.Key=="")) return Array.Empty<ComponentRow>();
        var known=ModelFormats(rows);
        return rows.Where(r=>r.BaseDxf && !r.Spec.SheetSize.HasValue && r.Spec.Thickness.HasValue && r.Spec.Grade.Length!=0)
            .GroupBy(r=>(r.Spec.StockKey,r.Spec.Thickness))
            .Where(g=>Find(entries,g.Key.StockKey)==null && (!known.TryGetValue(g.Key,out var sizes) || sizes.Length!=1))
            .Select(g=>g.First()).OrderBy(r=>r.Spec.Thickness).ToArray();
    }
}
