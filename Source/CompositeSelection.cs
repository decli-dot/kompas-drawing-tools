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

internal sealed class ComponentDialog : ListDialog
{
    internal List<CatalogComponent> Result { get; private set; }=new();

    internal ComponentDialog(IReadOnlyList<DemandTemplate> catalog,List<CatalogComponent>? selected)
        : base("Состав комбинированной сборки",new Size(840,490),new Size(540,390),
            "Соединения сборки",Symbol.Assembly,"Тип соединения, материал или шаблон",60)
    {
        var all=CompositeSelection.Available(catalog).ToList();
        var chosen=new HashSet<string>(all.Where(c=>selected?.Any(s=>s.Key==c.Key)==true).Select(c=>c.Key));
        var rows=new SquareCheckedList { Dock=DockStyle.Fill,Margin=Padding.Empty,CheckOnClick=true,
            IntegralHeight=false,HorizontalScrollbar=true,BackColor=Surface,ForeColor=Ink,
            BorderStyle=BorderStyle.None,AccessibleName="Соединения сборки" };
        ThemeScrollBar(rows);
        var ok=new CommandButton("Готово",style:CommandStyle.Accent);
        Attach(rows,ok);
        bool filling=false;
        void UpdateSelection()
        {
            int welded=all.Count(c=>c.Filter.Type==ProductFilter.Permanent && chosen.Contains(c.Key));
            int detachable=all.Count(c=>c.Filter.Type==ProductFilter.Detachable && chosen.Contains(c.Key));
            int hidden=chosen.Count-rows.Items.Cast<CatalogComponent>().Count(c=>chosen.Contains(c.Key));
            ok.Enabled=welded>0 && detachable>0;
            string counts=$"Сварных · {welded}     Разъёмных · {detachable}"+(hidden>0 ? $"     Скрыто выбранных · {hidden}" : "");
            SetLiveText(Note,counts+(ok.Enabled ? "" : "\r\nВыберите хотя бы одно сварное и одно разъёмное соединение."));
        }
        void Fill()
        {
            filling=true;
            rows.BeginUpdate();
            rows.Items.Clear();
            foreach (var component in all)
                if (Matches(component.Key,component.ToString())) rows.Items.Add(component,chosen.Contains(component.Key));
            rows.EndUpdate();
            filling=false;
            Results(rows.Items.Count,all.Count,"Вариантов","Добавьте в каталог шаблоны для сварных и разъёмных соединений.");
            UpdateSelection();
        }
        rows.ItemCheck+=(_,e)=>{
            if (filling) return;
            string key=((CatalogComponent)rows.Items[e.Index]).Key;
            if (e.NewValue==CheckState.Checked) chosen.Add(key); else chosen.Remove(key);
            UpdateSelection();
        };
        ok.Click+=(_,_)=>{
            Result=all.Where(c=>chosen.Contains(c.Key)).ToList();
            DialogResult=DialogResult.OK;
        };
        QueryChanged+=Fill;
        Fill();
    }
}
