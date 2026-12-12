using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace KompasDrawingTools;

// Persist keys only. Captions, order and the wording of requirements are editable.
[DataContract]
internal sealed class FilterValue
{
    [DataMember] public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [DataMember] public string Name { get; set; } = "";
    [DataMember(EmitDefaultValue = false)] public string? Output { get; set; }
    [DataMember(EmitDefaultValue = false)] public Condition? When { get; set; }
    [DataMember(EmitDefaultValue = false)] public Condition? OrWhen { get; set; }
    public override string ToString() => Name;
}

[DataContract]
internal sealed class Condition
{
    [DataMember] public string Field { get; set; } = "";
    [DataMember] public string Value { get; set; } = "";
    [DataMember] public bool Exclude { get; set; }
}

[DataContract]
internal sealed class DemandFilter
{
    [DataMember] public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [DataMember] public string Name { get; set; } = "";
    [DataMember] public string Section { get; set; } = "";
    [DataMember] public bool Toggle { get; set; }
    [DataMember(EmitDefaultValue = false)] public bool Numeric { get; set; }
    [DataMember(EmitDefaultValue = false)] public bool Multiple { get; set; }
    [DataMember] public bool Required { get; set; }
    [DataMember] public bool Repeat { get; set; }
    [DataMember] public List<FilterValue> Values { get; set; } = new List<FilterValue>();
    [DataMember(EmitDefaultValue = false)] public Condition? When { get; set; }
    [DataMember(EmitDefaultValue = false)] public Condition? Also { get; set; }

    internal static List<FilterValue> BooleanValues() => new List<FilterValue>
    {
        new FilterValue { Id = "yes", Name = "Да" }, new FilterValue { Id = "no", Name = "Нет" }
    };
    // A repeated group already owns the pick index. Keep a single pick per
    // field and instance, containing only stable IDs in catalog order.
    internal bool Includes(string answer, string id) => Multiple ? answer.Split(',').Contains(id) : answer == id;
    internal IEnumerable<FilterValue> Selected(string answer)
    {
        var ids = new HashSet<string>(answer.Split(','));
        return Values.Where(v => ids.Contains(v.Id));
    }
    public override string ToString() => Name;
}

internal enum RuleAction { Point, Append, Child, Heading, Require, ListItem, FollowingPoint }

[DataContract]
internal sealed class DemandRule
{
    [DataMember] public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [DataMember] public string Name { get; set; } = "";
    [DataMember] public RuleAction Action { get; set; }
    [DataMember] public string Parent { get; set; } = "";
    [DataMember] public string Slot { get; set; } = "";
    [DataMember] public string Text { get; set; } = "";
    [DataMember] public bool Any { get; set; }
    [DataMember] public List<Condition> Conditions { get; set; } = new List<Condition>();

    internal bool NeedsParent => Action is RuleAction.Append or RuleAction.Child or RuleAction.ListItem or RuleAction.FollowingPoint;
    internal bool SameDefinition(DemandRule other) =>
        Id == other.Id && Name == other.Name && Text == other.Text && Action == other.Action &&
        Parent == other.Parent && Any == other.Any && Slot == other.Slot &&
        Conditions.Select(c => (c.Field, c.Value, c.Exclude)).SequenceEqual(
            other.Conditions.Select(c => (c.Field, c.Value, c.Exclude)));
    internal string[] Lines => Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(t => t.Trim()).Where(t => t.Length > 0).ToArray();
    public override string ToString() => Name;
}

[DataContract]
internal sealed class BuilderPick
{
    [DataMember] public string Field { get; set; } = "";
    [DataMember] public string Value { get; set; } = "";
    [DataMember] public int Index { get; set; }
}

[DataContract]
internal sealed class BuilderPreset
{
    // DataContract leaves this at zero for sets saved before selectable dimensions.
    internal const int CurrentSchema = 3;
    [DataMember] public int Schema { get; set; } = CurrentSchema;
    [DataMember] public string Name { get; set; } = "";
    [DataMember] public List<BuilderPick> Picks { get; set; } = new List<BuilderPick>();

    internal string Get(string id, int index = 0) => Picks.Find(p => p.Field == id && p.Index == index)?.Value ?? "";
    internal void Set(string id, string value, int index = 0)
    {
        Picks.RemoveAll(p => p.Field == id && p.Index == index);
        if (value.Length > 0) Picks.Add(new BuilderPick { Field = id, Value = value, Index = index });
    }

    internal bool Valid => Name != null && Picks != null && Picks.All(p => p != null && !string.IsNullOrWhiteSpace(p.Field)
        && !string.IsNullOrEmpty(p.Value) && p.Index >= 0) && !Picks.GroupBy(p => (p.Field, p.Index)).Any(g => g.Count() > 1);
    internal BuilderPreset Copy() => new BuilderPreset { Name = Name, Schema = Schema, Picks = Picks.Select(p => new BuilderPick
        { Field = p.Field, Value = p.Value, Index = p.Index }).ToList() };

    internal BuilderPreset ForCatalog(RuleBook book)
    {
        var preset = DimensionRules.UpgradeSet(this, book);
        preset = WeldingRules.UpgradeSet(preset, book);
        if (Schema < 3 && preset.Get("bch-cut") == "yes" && preset.Get("bch-parameter") == "" &&
            book.Filters.Any(f => f.Id == "bch-parameter"))
        {
            preset = preset.Copy();
            CutRoughnessRules.SetDefault(preset);
            preset.Schema = CurrentSchema;
        }
        return preset;
    }

    internal ProductFilter Product()
    {
        if (Get("product") == "part")
            return new ProductFilter { Product = ProductFilter.Part, Type = Get("part") switch
                { "turn" => ProductFilter.Turning, "sheet" => ProductFilter.Sheet, "tube" => ProductFilter.Tube, _ => null } };
        if (Get("product") != "assembly") return new ProductFilter();
        bool welded = Get("weld") == "yes", detachable = Get("thread") == "yes" || Get("fasteners") == "yes";
        return new ProductFilter { Product = ProductFilter.Assembly, Type = welded && detachable ? ProductFilter.Combined :
            welded ? ProductFilter.Permanent : detachable ? ProductFilter.Detachable : null };
    }

    public override string ToString() => Name;
}

[DataContract]
internal sealed class RuleBook
{
    [DataMember] public List<DemandFilter> Filters { get; set; } = new List<DemandFilter>();
    [DataMember] public List<DemandRule> Rules { get; set; } = new List<DemandRule>();

    internal RuleBook Copy()
    {
        var serializer = new DataContractJsonSerializer(typeof(RuleBook));
        using var stream = new MemoryStream();
        serializer.WriteObject(stream, this);
        stream.Position = 0;
        return (RuleBook)serializer.ReadObject(stream)!;
    }

    internal string Explain(Condition c)
    {
        var f = Filters.First(x => x.Id == c.Field);
        return (c.Exclude ? "кроме " : "") + f.Name + " = " + f.Values.First(x => x.Id == c.Value).Name;
    }

    internal string Explain(DemandRule rule)
    {
        var positive = rule.Conditions.Where(c => !c.Exclude).Select(Explain);
        var except = rule.Conditions.Where(c => c.Exclude).Select(Explain);
        string main = positive.Any() ? string.Join(rule.Any ? " ИЛИ " : " И ", positive) : "Всегда";
        return string.Join(", ", new[] { main }.Concat(except));
    }

    internal string? GroupOf(string id)
    {
        var f = Filters.First(x => x.Id == id);
        while (!f.Repeat && f.When != null) f = Filters.First(x => x.Id == f.When.Field);
        return f.Repeat ? f.Id : null;
    }

    internal IEnumerable<DemandRule> Children(DemandRule r) => Rules.Where(child => child.Parent == r.Id);

    // A whole paragraph and its children run in the same instance. A condition on
    // the common switch by itself can be used with other groups' global switches.
    internal string? Scope(DemandRule rule)
    {
        IEnumerable<string> Inputs(DemandRule r) => r.Conditions.Select(c => c.Field)
            .Concat(TemplateFields.Keys(r.Text)).Concat(Children(r).SelectMany(Inputs));
        var fields = Inputs(rule).Distinct().ToList();
        var groups = fields.Select(GroupOf).OfType<string>().Distinct().ToList();
        if (groups.Count <= 1) return groups.FirstOrDefault();
        var specific = fields.Where(id => GroupOf(id) != id).Select(GroupOf).OfType<string>().Distinct().ToList();
        if (specific.Count > 1) throw new UserInputException("В пункте «" + rule.Name + "» смешаны разные повторяемые группы.");
        return specific.FirstOrDefault();
    }

    internal void Validate()
    {
        static bool Bad(string? s) => string.IsNullOrWhiteSpace(s);
        static void CheckNames(IEnumerable<string> names, string section)
        {
            var used = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            foreach (var name in names)
                if (Bad(name) || !used.Add(name.Trim()))
                    throw new UserInputException(section + " содержит пустое или повторяющееся название «" + name + "».");
        }
        if (Filters == null || Rules == null || Filters.Any(f => f == null) || Rules.Any(r => r == null))
            throw new UserInputException("Повреждён каталог конструктора.");
        CheckNames(Filters.Select(f => f.Name), "Список фильтров");
        CheckNames(Rules.Select(r => r.Name), "Список правил");
        var known = new Dictionary<string, DemandFilter>();
        void CheckTerm(Condition c, string owner)
        {
            if (c == null || Bad(c.Field) || !known.TryGetValue(c.Field, out var field) || !field.Values.Any(v => v.Id == c.Value))
                throw new UserInputException("«" + owner + "» ссылается на недоступный фильтр или значение. Проверьте условия и порядок фильтров.");
        }
        foreach (var f in Filters)
        {
            if (Bad(f.Id) || known.ContainsKey(f.Id) || f.Section == null || f.Values == null ||
                f.Name.Contains("{{") || f.Name.Contains("}}") ||
                (f.Numeric ? f.Toggle || f.Values.Count != 0 : f.Values.Count == 0) ||
                f.Values.Any(v => v?.Output != null && (v.Output.Contains("\n") || v.Output.Contains("\r"))) ||
                f.Values.Any(v => v == null || Bad(v.Id)) || f.Values.Select(v => v.Id).Distinct().Count() != f.Values.Count ||
                f.Multiple && (f.Toggle || f.Numeric || f.Values.Any(v => v.Id.Contains(","))) ||
                f.Toggle && !f.Values.Select(v => v.Id).SequenceEqual(new[] { "yes", "no" }) || f.Repeat && !f.Toggle)
                throw new UserInputException("Проверьте тип и значения фильтра «" + f.Name + "».");
            CheckNames(f.Values.Select(v => v.Name), "Фильтр «" + f.Name + "»");
            if (f.Also != null)
            {
                CheckTerm(f.Also, f.Name);
                if (f.When == null || f.Also.Exclude || f.Also.Field == f.When.Field || GroupOf(f.Also.Field) != null)
                    throw new UserInputException("Второе условие «" + f.Name + "» должно ссылаться на другой общий фильтр.");
            }
            if (f.When != null)
            {
                CheckTerm(f.When, f.Name);
                if (f.When.Exclude || f.Repeat && GroupOf(f.When.Field) != null ||
                    known[f.When.Field].Repeat && f.When.Value != "yes")
                    throw new UserInputException("Группа «" + f.Name + "» должна зависеть от включённой группы или обычного фильтра.");
            }
            foreach (var value in f.Values)
            {
                if (value.OrWhen != null && (value.When == null ||
                    value.OrWhen.Field == value.When.Field && value.OrWhen.Value == value.When.Value))
                    throw new UserInputException("Проверьте второе условие варианта «" + value.Name + "».");
                foreach (var term in new[] { value.When, value.OrWhen })
                {
                    if (term == null) continue;
                    CheckTerm(term, f.Name);
                    string? group = GroupOf(term.Field);
                    if (f.Toggle || term.Exclude || group != null && group != GroupOf(f.Id))
                        throw new UserInputException("Вариант «" + value.Name + "» может зависеть от общего фильтра или фильтра той же группы.");
                }
            }
            known.Add(f.Id, f);
        }

        var ids = new HashSet<string>();
        foreach (var rule in Rules)
        {
            if (Bad(rule.Id) || !ids.Add(rule.Id) || !Enum.IsDefined(typeof(RuleAction), rule.Action) ||
                rule.Conditions == null || rule.Parent == null || rule.Slot == null || rule.Text == null ||
                rule.NeedsParent != (rule.Parent.Length > 0) || rule.Action == RuleAction.Require && Bad(rule.Slot) ||
                rule.Lines.Length == 0 && !(rule.Action == RuleAction.Point && Children(rule).Any(c => c.Action == RuleAction.Append)))
                throw new UserInputException("Проверьте текст, действие и назначение правила «" + rule.Name + "».");
            foreach (var c in rule.Conditions) CheckTerm(c, rule.Name);
            foreach (string key in TemplateFields.Keys(rule.Text))
                if (!known.ContainsKey(key) || rule.Action == RuleAction.Require)
                    throw new UserInputException("Проверьте подстановку в правиле «" + rule.Name + "». Значение фильтра можно вставить только в текст пункта.");
            if (rule.Conditions.GroupBy(c => (c.Field, c.Value)).Any(g => g.Count() > 1) ||
                !rule.Any && rule.Conditions.Where(c => !c.Exclude && !known[c.Field].Multiple).GroupBy(c => c.Field).Any(g => g.Count() > 1))
                throw new UserInputException("В правиле «" + rule.Name + "» условия повторяются или несовместимы. Для разных значений одного фильтра выберите «Любое».");
            if (rule.Action == RuleAction.ListItem && rule.Lines.Any(line =>
                TemplateFields.Keys(line).Where(k => known[k].Multiple).Distinct().Count() > 1))
                throw new UserInputException("В одной строке перечисления можно использовать один список с множественным выбором.");
            var parent = rule;
            int level = 0;
            while (parent.NeedsParent)
            {
                parent = Rules.FirstOrDefault(p => p.Id == parent.Parent);
                if (parent == null || parent.Action != RuleAction.Point && parent.Action != RuleAction.Child ||
                    parent.Lines.Length > 1 || ++level > 9 + (rule.Action is RuleAction.Append or RuleAction.FollowingPoint ? 1 : 0))
                    throw new UserInputException("Проверьте родительский пункт правила «" + rule.Name + "». Нужен один пункт без циклических ссылок, глубиной до 10 уровней.");
            }
        }
        foreach (var root in Rules.Where(r => !r.NeedsParent)) _ = Scope(root);
    }
}
