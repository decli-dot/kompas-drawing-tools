using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.Serialization;
using System.Windows.Forms;
using static KompasDrawingTools.InterfaceStyle;

namespace KompasDrawingTools;

[DataContract]
internal sealed class CatalogComponent
{
    [DataMember] public string Source { get; set; } = "";
    [DataMember] public ProductFilter Filter { get; set; } = new ProductFilter();
    internal string Key => Filter.Title + " / " + Source;
    public override string ToString() => Filter.Weld == null ? Source :
        Filter.Weld + " · " + Filter.Steel + (Filter.Category == null ? "" : " · кат. " + Filter.Category) + " — " + Source;
}

internal static class CompositeSelection
{
    internal static IEnumerable<CatalogComponent> Available(IReadOnlyList<DemandTemplate> catalog)
    {
        var filters = new List<ProductFilter> { new ProductFilter { Product = ProductFilter.Assembly, Type = ProductFilter.Detachable } };
        foreach (string weld in ProductFilter.Welds)
        foreach (string steel in ProductFilter.SelectableSteels)
        foreach (string? category in weld == ProductFilter.Pipe ? ProductFilter.Categories : new string?[] { null })
            filters.Add(new ProductFilter { Product = ProductFilter.Assembly, Type = ProductFilter.Permanent,
                Weld = weld, Steel = steel, Category = category });
        foreach (var filter in filters)
        foreach (var t in catalog.Where(t => t.Scope != null && t.Scope.Type == filter.Type && t.Scope.Includes(filter)))
            if (DemandSelection.Build(t, filter) != null) yield return new CatalogComponent { Source = t.Name, Filter = filter };
    }

    internal static DemandTemplate? Build(FilterPreset preset, IReadOnlyList<DemandTemplate> catalog)
    {
        if (preset.Filter.Type != ProductFilter.Combined || preset.Components == null || preset.Components.Count == 0) return null;
        var entries = new List<DemandEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in preset.Components)
        {
            if (item?.Filter?.Valid != true || !item.Filter.Complete) return null;
            var source = catalog.FirstOrDefault(t => t.Name == item.Source);
            var component = DemandSelection.Build(source, item.Filter);
            if (component == null) return null;
            // Reuse only identical complete sections, including their levels and numbering.
            var rows = component.Contents;
            for (int i = 0; i < rows.Length;)
            {
                int start = i++;
                while (i < rows.Length && rows[i].Level > rows[start].Level) i++;
                var section = rows.Skip(start).Take(i - start).ToArray();
                string key = string.Concat(section.Select(r => r.Level + "/" + (r.Numbered ? "1" : "0") + "/" + r.Text.Length + "/" + r.Text));
                if (seen.Add(key)) entries.AddRange(section);
            }
        }
        var result = new DemandTemplate { Name = "Составной шаблон сборки", Scope = preset.Filter, Entries = entries.ToArray() };
        _ = result.GetParagraphs().ToArray();
        return result;
    }
}

internal sealed class ComponentDialog : Form
{
    internal List<CatalogComponent> Result { get; private set; } = new List<CatalogComponent>();
    internal ComponentDialog(IReadOnlyList<DemandTemplate> catalog, List<CatalogComponent>? selected)
    {
        Configure(this, "Состав комбинированной сборки", new Size(840, 455), new Size(530, 340));
        StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
        var grid = Grid(1, 3); grid.Padding = new Padding(16, 8, 16, 4);
        InterfaceStyle.Rows(grid, 44, 0, 54); Controls.Add(grid);
        grid.Controls.Add(Caption("Выберите сварные и разъёмные соединения сборки", Strong), 0, 0);
        var rows = new SquareCheckedList { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false,
            HorizontalScrollbar = true, BackColor = Surface, ForeColor = Ink, AccessibleName = "Соединения сборки" };
        foreach (var component in CompositeSelection.Available(catalog))
            rows.Items.Add(component, selected?.Any(c => c.Key == component.Key) == true);
        grid.Controls.Add(rows, 0, 1);
        grid.Controls.Add(AdminWindows.Actions(out var ok, out var cancel, "Готово"), 0, 2);
        AcceptButton = ok; CancelButton = cancel;
        ok.Click += (_, _) =>
        {
            var chosen = rows.CheckedItems.Cast<CatalogComponent>().ToList();
            if (!chosen.Any(c => c.Filter.Type == ProductFilter.Permanent) || !chosen.Any(c => c.Filter.Type == ProductFilter.Detachable))
            { ContentDialog.Inform(this, "Состав сборки", "Отметьте хотя бы одно сварное и одно разъёмное соединение."); return; }
            Result = chosen; DialogResult = DialogResult.OK;
        };
    }
}
