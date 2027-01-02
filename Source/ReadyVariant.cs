using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace KompasDrawingTools;

internal sealed class ReadyVariant
{
    public string Name { get; }
    internal DemandTemplate? Template { get; }
    internal BuilderPreset? Preset { get; }
    internal ReadyVariant(string name, DemandTemplate? template, BuilderPreset? preset)
    { Name = name; Template = template; Preset = preset; }
    public override string ToString() => Name;

    // The rendered text includes levels, numbering and KOMPAS formatting, after filtering.
    internal static string Fingerprint(DemandTemplate template)
    {
        using var hash = SHA256.Create();
        return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(template.MarkedPreview)));
    }

    internal static (List<ReadyVariant> Items, ReadyVariant? Current) Combine(
        IEnumerable<BuilderPreset> presets, BuilderPreset? builderSelection,
        IEnumerable<DemandTemplate> templates, DemandTemplate? selected)
    {
        var items = new List<ReadyVariant>();
        ReadyVariant? current = null;
        void AddSet(BuilderPreset p, bool chosen)
        {
            var row = new ReadyVariant(p.Name.Length == 0 ? "Текущий набор" : p.Name, chosen ? selected : null, p);
            items.Add(row);
            if (chosen) current = row;
        }
        foreach (var p in presets.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            bool chosen = builderSelection != null && string.Equals(builderSelection.Name, p.Name, StringComparison.CurrentCultureIgnoreCase);
            AddSet(chosen ? builderSelection! : p, chosen);
        }
        if (builderSelection != null && current == null) AddSet(builderSelection, true);
        var names = new HashSet<string>(items.Select(i => i.Name), StringComparer.CurrentCultureIgnoreCase);
        foreach (var t in templates)
        {
            string label = !names.Add(t.Name) ? t.Name + " · шаблон" : t.Name;
            var row = new ReadyVariant(label, t, null);
            items.Add(row);
            if (builderSelection == null && t == selected) current = row;
        }
        return (items, current);
    }

    internal static (List<DemandTemplate> Templates, DemandTemplate? Selected) Select(
        CatalogData catalog, FilterPreset preset)
    {
        var filter = preset.Filter;
        var list = catalog.Templates.Where(t => filter.Product == null || t.Scope?.Includes(filter) == true)
            .Select(t => DemandSelection.Build(t, filter)).OfType<DemandTemplate>()
            .OrderByDescending(t => t.Scope?.Type != null)
            .ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var composite = CompositeSelection.Build(preset, catalog.Templates);
        if (composite != null) list.Insert(0, composite);
        var exact = list.Where(t => t.Scope?.Type == filter.Type).ToArray();
        DemandTemplate? defaultVariant = null;
        if (filter.Product != null && exact.Length > 0 && exact.All(t => t.Preview == exact[0].Preview))
        {
            defaultVariant = exact[0];
            if (filter.Product == ProductFilter.Part && exact.Length > 1)
            {
                defaultVariant = new DemandTemplate { Name = filter.Type + " деталь", Scope = filter, Entries = exact[0].Contents };
                list.Insert(0, defaultVariant);
            }
        }
        if (string.IsNullOrEmpty(preset.Variant)) return (list, composite ?? defaultVariant);
        var saved = list.Find(t => t.Name == preset.Variant);
        if (saved != null && preset.VariantFingerprint != null && preset.VariantFingerprint != Fingerprint(saved))
            saved = null;
        return (list, saved);
    }
}
