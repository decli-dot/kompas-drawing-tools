using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace KompasDrawingTools;

// Only the presentation of known fields is specialized. The catalog still controls
// all values, dependencies and rules, including fields added by an administrator.
internal sealed class BuilderCatalog
{
    private readonly RuleBook book;
    private readonly Dictionary<string, DemandFilter> fields;
    private readonly Dictionary<string, string> sections = new();
    private readonly Dictionary<string, DemandFilter> defaults;

    internal BuilderCatalog(RuleBook book)
    {
        this.book = book;
        fields = book.Filters.ToDictionary(f => f.Id);
        defaults = InitialRules.Create().Filters.ToDictionary(f => f.Id);
        foreach (var area in defaults.Values.GroupBy(f => KnownSection(f.Id)))
        {
            if (!area.All(Compatible)) continue;
            foreach (var field in area) sections.Add(field.Id, area.Key);
        }
        if (!sections.ContainsKey("tols") || !sections.ContainsKey("bch"))
            foreach (var key in sections.Where(p => p.Value is "tols" or "bch").Select(p => p.Key).ToList())
                sections.Remove(key);
    }

    private static string KnownSection(string id) => id switch
    {
        "product" or "part" => "product",
        "ref" or "edges" => id,
        "bch" or "bch-cut" or "bch-parameter" or "bch-ra" or "bch-rz" => "bch",
        "weld" or "object" or "method" or "steel" or "quality" or "inspection" or "category" or "other-standards" => "weld",
        "thread" or "system" or "torque" or "thread-sizes" => "thread",
        "fasteners" or "fastener-stainless" or "fastener-strong" or "fastener-clean" or "fastener-lock"
            or "metric-torque" or "metric-sizes" => "fasteners",
        _ => "tols"
    };

    private bool Compatible(DemandFilter original)
    {
        static bool Same(Condition? a, Condition? b) => a?.Field == b?.Field && a?.Value == b?.Value;
        return fields.TryGetValue(original.Id, out var f) && f.Toggle == original.Toggle &&
            f.Repeat == original.Repeat && f.Multiple == original.Multiple && f.Numeric == original.Numeric &&
            f.Required == original.Required && Same(f.When, original.When) && Same(f.Also, original.Also) &&
            f.Values.Count == original.Values.Count && f.Values.All(v => original.Values.Any(x => x.Id == v.Id &&
                Same(x.When,v.When) && Same(x.OrWhen,v.OrWhen)));
    }

    internal DemandFilter this[string id] => fields[id];
    internal string Section(string id) => sections.TryGetValue(id, out var area) ? area : "";
    internal string Owner(string id) => Section(id) switch
    {
        "tols" when id == "bch-mode" => "bch",
        "" => id,
        var area => area
    };
    internal bool OriginalLabel(string id, FilterValue value) => defaults.TryGetValue(id, out var f) &&
        f.Values.Any(v => v.Id == value.Id && v.Name == value.Name && v.Output == value.Output);

    internal string ShortLabel(string key, string value)
    {
        if (!fields.TryGetValue(key, out var f)) return "";
        var option = f.Values.Find(v => v.Id == value);
        if (option == null) return "";
        if (!OriginalLabel(key, option)) return option.Name;
        if (key == "object") return value switch
        {
            "pipe" => "Трубопровод", "structure" => "Металлоконструкция", _ => "Ёмкость"
        };
        return option.Output ?? option.Name;
    }

    internal string Label(string key, string value)
    {
        if (!fields.TryGetValue(key, out var f) || value.Length == 0) return "";
        if (f.Numeric) return value;
        if (f.Multiple) return string.Join(", ", f.Selected(value).Select(v => v.Name));
        var option = f.Values.Find(v => v.Id == value);
        if (option == null) return "";
        if (key == "object" && OriginalLabel(key, option)) return ShortLabel(key, value) + " · " + option.Output;
        return option.Name;
    }

    internal string Title(string key) => Section(key) == "" ? fields.TryGetValue(key, out var f) ? f.Name : "Требование" :
        key switch
        {
            "ref" => "Размеры для справок", "edges" => "Обработка кромок", "bch" => "Детали БЧ",
            "product" => "Изделие", "tols" => "Допуски", "weld" => "Сварные соединения",
            "thread" => "Резьба G", "fasteners" => "Крепёжные соединения", _ => fields[key].Name
        };

    internal int Index(string key, int group) => book.GroupOf(key) == null ? 0 : group;

    // Opening a dependent filter from the index prepares its parents in a private draft.
    // Never overwrite a compatible alternative or unrelated multi-select choices.
    internal void Prepare(BuilderPreset draft, string key, int group, List<string> changes)
    {
        void Require(Condition? c)
        {
            if (c == null) return;
            var parent = fields[c.Field];
            int index = Index(parent.Id, group);
            Prepare(draft, parent.Id, index, changes);
            var option = parent.Values.First(v => v.Id == c.Value);
            bool Matches(Condition? dep) => dep != null &&
                fields[dep.Field].Includes(draft.Get(dep.Field, Index(dep.Field, index)), dep.Value);
            if (option.When != null && !Matches(option.When) && !Matches(option.OrWhen)) Require(option.When);
            var before = draft.Get(parent.Id, index);
            if (parent.Includes(before, c.Value)) return;
            var next = parent.Multiple
                ? string.Join(",", parent.Values.Where(v => v.Id == c.Value || parent.Includes(before, v.Id)).Select(v => v.Id))
                : c.Value;
            draft.Set(parent.Id, next, index);
            changes.Add(parent.Name + " — " + option.Name);
        }
        Require(fields[key].When);
        Require(fields[key].Also);
    }

    internal void Exclude(BuilderPreset set, string id, int group)
    {
        // Deleting a connection reindexes its children and nothing in another connection type.
        if (fields[id].Repeat)
        {
            var members = new HashSet<string>(book.Filters.Where(f => book.GroupOf(f.Id) == id).Select(f => f.Id));
            set.Picks.RemoveAll(p => p.Index == group && members.Contains(p.Field));
            foreach (var p in set.Picks.Where(p => p.Index > group && members.Contains(p.Field))) p.Index--;
            if (set.Get(id) == "") set.Set(id, "no");
            return;
        }
        // Only an explicit removal clears dependent choices. Merely switching
        // between alternatives keeps the user's other values in the draft.
        var removed = new HashSet<string> { id };
        foreach (var child in book.Filters)
            if (child.When != null && removed.Contains(child.When.Field) ||
                child.Also != null && removed.Contains(child.Also.Field))
                removed.Add(child.Id);
        bool local = book.GroupOf(id) != null;
        set.Picks.RemoveAll(p => removed.Contains(p.Field) && (!local || p.Index == group));
        if (fields[id].Toggle) set.Set(id, "no", Index(id, group));
        if (id is "bch" or "mode" or "bch-mode" or "weld-tol" && Section(id) != "" &&
            set.Get("mode") == "" && set.Get("weld-tol") != "yes" &&
            !(set.Get("bch") == "yes" && set.Get("bch-mode") != ""))
            set.Set("tols", "no");
    }
}

// An editor owns a copy through the entire operation, including added groups.
// Only the normalized active answers leave the dialog for the drawing or a saved set.
internal sealed class BuilderDraft
{
    private readonly BuilderCatalog catalog;
    private readonly RuleBook book;
    internal readonly BuilderPreset Values;
    internal readonly string Area, Target, Root;
    internal int Group { get; private set; }
    internal string Open = "";
    internal string Notice = "";
    internal bool Adding { get; private set; }
    internal bool Whole, Expanded;
    internal int Band = -1;
    internal string? RoughInput;
    internal BuilderResult Result { get; private set; }
    internal bool Repeated => Root.Length != 0 && catalog[Root].Repeat;
    internal int Count => Repeated ? Values.Picks.Count(p => p.Field == Root && p.Value == "yes") : 0;
    internal string Value(string key) => Result.Active.Get(key, catalog.Index(key, Group));
    internal string Raw(string key) => Values.Get(key, catalog.Index(key, Group));
    internal string Label(string key) => catalog.Label(key, Value(key));
    internal bool IsVisible(string key) => Result.Fields.Contains((catalog[key], catalog.Index(key, Group)));
    internal List<FilterValue> Options(string key) => catalog[key].Values
        .Where(v => !Result.HiddenChoices.Contains((v, catalog.Index(key, Group)))).ToList();

    internal BuilderDraft(RuleBook book, BuilderCatalog catalog, BuilderPreset source, string target,
        int group, bool adding, bool fromIndex)
    {
        this.book = book;
        this.catalog = catalog;
        Values = source.Copy();
        Target = target;
        Group = group;
        Adding = adding;
        Area = catalog.Section(target);
        Root = Area == "" ? book.GroupOf(target) ?? target : Area;
        var changes = new List<string>();
        catalog.Prepare(Values, target, group, changes);
        if (Repeated || Area != "" && catalog[Area].Toggle) Set(Root, "yes");
        if (fromIndex && changes.Count != 0)
            Notice = "В черновике выбрано для этого фильтра" + Environment.NewLine + string.Join(" · ", changes.Distinct());
        if (Area != "" && target != Area)
        {
            Open = Area switch
            {
                "bch" => "bch-cut",
                "tols" => DimensionKey(target),
                "weld" when target == "category" => "inspection",
                "thread" when target == "thread-sizes" => "torque",
                "fasteners" when target is "fastener-stainless" or "fastener-strong" => "kinds",
                "fasteners" when target == "metric-sizes" => "metric-torque",
                _ => target
            };
            if (catalog[target].Toggle) Set(target, "yes");
            if (target is "other-standards" or "fastener-lock") Open = "";
        }
        Result = DemandGenerator.Generate(book, Values);
    }

    internal static string DimensionKey(string id) => id switch
    {
        "bch-cut" or "bch-parameter" or "bch-ra" or "bch-rz" => "bch-cut",
        "weld-tol" or "weld-size" or "weld-form" => "weld-tol",
        _ => id.StartsWith("bch-", StringComparison.Ordinal) ? "bch-mode" : "mode"
    };

    private void Set(string key, string value) => Values.Set(key, value, catalog.Index(key, Group));
    private void Update() => Result = DemandGenerator.Generate(book, Values);
    internal void Focus(string section)
    {
        Open = section;
        Expanded = Whole = false;
        Band = -1;
        Notice = "";
    }

    internal void SelectGroup(int index)
    {
        Group = index;
        Focus("");
    }

    internal void AddGroup()
    {
        SelectGroup(Count);
        Set(Root, "yes");
        Update();
    }

    internal void RemoveGroup()
    {
        catalog.Exclude(Values, Root, Group);
        if (Count == 1) Adding = false;
        SelectGroup(Math.Max(0, Math.Min(Group, Count - 1)));
        Update();
    }

    internal void Start(string key)
    {
        Focus(key);
        if (key is "mode" or "bch-mode" or "weld-tol") Set("tols", "yes");
        if (key == "bch-mode") Set("bch", "yes");
        if (catalog[key].Toggle) Set(key, "yes");
        if (key is "other-standards" or "fastener-lock") Open = "";
        if (key == "inspection" && Value("object") != "pipe") { Set(key, "vik"); Open = ""; }
        Update();
    }

    internal void Drop(string key)
    {
        if (key == "kinds") { Set("fastener-stainless", "no"); Set("fastener-strong", "no"); }
        else catalog.Exclude(Values, key, Group);
        if (key == "bch-cut") RoughInput = null;
        Focus("");
        Update();
    }

    internal void Choose(string key, string answer)
    {
        Set(key, answer);
        if (key is "bch-parameter" or "bch-ra" or "bch-rz") RoughInput = null;
        Update();
        if (Area == "weld" && key == "object")
        {
            foreach (var dependent in new[] { "method", "inspection" })
                if (Value(dependent) == "") Set(dependent, "");
            if (Value("inspection") != "by-category") Set("category", "");
        }
        if (Area is "bch" or "tols")
        {
            var section = DimensionKey(key);
            bool last = key is "geometry" or "fit-form" or "bch-geometry" or "bch-fit-form" or "weld-form";
            Focus(last && !Result.Issues.Any(x => DimensionKey(x.Field) == section) ? "" : section);
        }
        else Focus(key == "inspection" && answer == "by-category" && Value("category") == "" ? "inspection" : "");
    }

    internal void Type(string key, string text)
    {
        if (Area == "bch" && key is "bch-ra" or "bch-rz")
        {
            RoughInput = text;
            text = TemplateFields.Number(text, out string number) ?
                Options(key).FirstOrDefault(o => DecimalValue(o.Id) == DecimalValue(number))?.Id ?? "" : "";
        }
        Set(key, text);
        Update();
    }

    internal static decimal DecimalValue(string value) => decimal.TryParse(value.Replace(',', '.'),
        NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal n) ? n : -1m;

    internal void Mark(string key, string option, bool selected)
    {
        if (catalog[key].Toggle) Set(key, selected ? "yes" : "no");
        else
        {
            var field = catalog[key];
            string before = Value(key);
            Set(key, string.Join(",", Options(key).Where(v => v.Id == option ? selected : field.Includes(before, v.Id))
                .Select(v => v.Id)));
        }
        Update();
    }

    internal bool Related(string key, int index)
    {
        if (Group != index) return false;
        if (Area == "product") return true;
        if (Area == "tols" && key == "bch-mode" && Value("bch-mode") != "") return true;
        if (Area == "") return Local(key);
        return catalog.Owner(key) == Area;
    }

    internal bool Local(string key) => Area switch
    {
        "bch" => key == "bch" || key.StartsWith("bch-", StringComparison.Ordinal),
        "" => key == Target || key == Root || Repeated && key.Length != 0 && book.GroupOf(key) == Root,
        _ => catalog.Section(key) == Area
    };

    internal bool Ready
    {
        get
        {
            if (Result.Issues.Any(x => Local(x.Field))) return false;
            if (Open is "bch-mode" or "mode" or "quality" or "inspection" && Value(Open) == "") return false;
            if (Area == "ref") return Value("ref") != "";
            if (Area == "tols" && (Adding || Value("tols") == "yes"))
                return Value("mode") != "" || Value("bch-mode") != "" || Value("weld-tol") == "yes";
            if (Area == "bch" && Adding) return Value("bch-cut") == "yes" || Value("bch-mode") != "";
            if (Area == "fasteners" && Value("fastener-clean") == "yes" &&
                Value("fastener-stainless") != "yes" && Value("fastener-strong") != "yes") return false;
            if (Area == "fasteners" && Adding) return Value("fastener-clean") == "yes" ||
                Value("fastener-lock") == "yes" || Value("metric-torque") == "yes";
            return true;
        }
    }
}
