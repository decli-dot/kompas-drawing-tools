using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasDrawingTools;

// Seed definitions use the same fields, conditions and substitutions as the
// administrator's editor. No product-specific formatting in the generator.
internal static class DimensionRules
{
    private const string Section = "Допуски";
    private const string EdgeLabel = "Заусенцы и притупление кромок";
    private const string EdgeText = "Заусенцы не допускаются, острые кромки притупить скруглением с радиусом 0,5 – 1,0 мм.";
    private static readonly (string Class, string Name, string Fits)[] Classes =
    {
        ("f", "точный", "H12, h12, ±t₁/2"),
        ("m", "средний", "H14, h14, ±t₂/2"),
        ("c", "грубый", "H16, h16, ±t₃/2"),
        ("v", "очень грубый", "H17, h17, ±t₄/2")
    };

    private static Condition Is(string field, string value = "yes") => new Condition { Field = field, Value = value };
    private static FilterValue Value(string id, string name, string? output = null) =>
        new FilterValue { Id = id, Name = name, Output = output };

    private static string ClassCaption(string designation, string precision) => $"{designation} ({precision})";

    // Update only the original captions and outputs from 0.3.1 and 0.3.2.
    // Keys stay unchanged so conditions and saved selections still match.
    internal static void LabelClasses(RuleBook book)
    {
        foreach (var field in book.Filters)
        {
            string codes = field.Id switch
            {
                "class" or "bch-class" or "fits" or "bch-fits" => "fmcv",
                "geometry" or "fit-form" or "bch-geometry" or "bch-fit-form" => "HKL",
                "weld-size" => "ABCD",
                "weld-form" => "EFGH",
                _ => ""
            };
            if (codes.Length == 0) continue;
            foreach (var value in field.Values)
            {
                if (value.Id.Length != 1) continue;
                int index = codes.IndexOf(value.Id[0]);
                if (index < 0) continue;
                var precision = Classes[index];
                string designation = field.Id is "fits" or "bch-fits" ? precision.Fits : value.Id;
                if (codes == "fmcv")
                {
                    if (value.Name != designation + " · " + precision.Name || value.Output != designation) continue;
                }
                else if (value.Name != value.Id || value.Output != null) continue;
                string caption = ClassCaption(designation, precision.Name);
                if (field.Values.Any(v => v.Name.Trim().Equals(caption, StringComparison.CurrentCultureIgnoreCase))) continue;
                value.Name = caption;
                value.Output = designation;
            }
        }
    }

    private static IEnumerable<DemandFilter> Filters()
    {
        DemandFilter List(string id, string name, Condition? when, params FilterValue[] items) =>
            new DemandFilter { Id = id, Name = name, Section = Section, When = when, Required = true, Values = items.ToList() };
        DemandFilter Toggle(string id, string name, Condition? when) =>
            new DemandFilter { Id = id, Name = name, Section = Section, Toggle = true, When = when, Values = DemandFilter.BooleanValues() };
        DemandFilter Number(string id, string name, Condition when) =>
            new DemandFilter { Id = id, Name = name, Section = Section, Numeric = true, When = when, Required = true };

        var reference = List("ref", "Размеры для справок", null,
            Value("some", "Несколько справочных размеров"), Value("one", "Один справочный размер"),
            Value("all", "Все размеры – справочные"));
        reference.Section = "Изделие";
        reference.Required = false;
        yield return reference;
        var cut = Toggle("bch-cut", "Шероховатость реза БЧ Ra 12,5", Is("bch"));
        cut.Section = "Изделие";
        yield return cut;
        var master = Toggle("tols", "Указать допуски", null);
        master.Required = true;
        yield return master;
        foreach (bool bch in new[] { false, true })
        {
            string key = bch ? "bch-" : "";
            string suffix = bch ? " БЧ" : "";
            var mode = List(key + "mode", bch ? "Допуски деталей БЧ" : "Допуски изделия", Is("tols"),
                Value("gost", "По ГОСТ 30893"), Value("fits", "ГОСТ 30893 · вал/отверстие"),
                Value("manual", "Задать числовые значения"));
            mode.Required = false;
            if (bch) mode.Also = Is("bch");
            yield return mode;
            yield return List(key + "class", "Линейные и угловые размеры" + suffix, Is(mode.Id, "gost"),
                Classes.Select(c => Value(c.Class, ClassCaption(c.Class, c.Name), c.Class)).ToArray());
            yield return List(key + "geometry", "Форма и расположение" + suffix, Is(mode.Id, "gost"),
                new[] { "H", "K", "L" }.Select(c => Value(c, c)).ToArray());
            yield return List(key + "fits", "Вал и отверстие" + suffix, Is(mode.Id, "fits"),
                Classes.Select(c => Value(c.Class, ClassCaption(c.Fits, c.Name), c.Fits)).ToArray());
            yield return List(key + "fit-form", "Форма и расположение" + suffix + " · вал/отв.", Is(mode.Id, "fits"),
                new[] { "H", "K", "L" }.Select(c => Value(c, c)).ToArray());
            yield return Number(key + "mm", "Линейный допуск" + suffix + ", ± мм", Is(mode.Id, "manual"));
            yield return Number(key + "minutes", "Угловой допуск" + suffix + ", ± мин (′)", Is(mode.Id, "manual"));
        }
        yield return Toggle("weld-tol", "Допуски сварных конструкций", Is("tols"));
        yield return List("weld-size", "Размеры · ГОСТ Р ИСО 13920", Is("weld-tol"),
            new[] { "A", "B", "C", "D" }.Select(c => Value(c, c)).ToArray());
        yield return List("weld-form", "Форма и положение · ИСО 13920", Is("weld-tol"),
            Value("E", "E"), Value("F", "F"), Value("G", "G"), Value("H", "H"), Value("none", "Только размеры"));
    }

    private static IEnumerable<DemandRule> Replacements(string key)
    {
        DemandRule Point(string id, string name, string text, params Condition[] conditions) =>
            new DemandRule { Id = id, Name = name, Text = text, Conditions = conditions.ToList() };
        DemandRule Append(string id, string name, string text, params Condition[] conditions)
        {
            var rule = Point(id, name, text, conditions);
            rule.Action = RuleAction.Append;
            rule.Parent = key;
            return rule;
        }
        if (key == "reference")
        {
            yield return Point("reference", "Справочные размеры", "* Размеры для справок.", Is("ref", "some"));
            yield return Point("ref-one", "Один справочный размер", "* Размер для справок.", Is("ref", "one"));
            yield return Point("ref-all", "Все размеры справочные", "Размеры для справок.", Is("ref", "all"));
        }
        if (key == "part-text")
            yield return Point(key, "Общие требования к деталям", "Заусенцы не допускаются, острые кромки притупить R0,5..1.", Is("product", "part"));
        if (key == "general")
        {
            var root = Point(key, "Общие допуски изделия", "", Is("mode", "gost"), Is("mode", "fits"), Is("mode", "manual"), Is("weld-tol"));
            root.Any = true;
            yield return root;
            yield return Append("tol-gost", "ГОСТ 30893 · изделие",
                "Общие допуски по ГОСТ 30893.2-2002-{{class}}{{geometry}}.", Is("mode", "gost"));
            yield return Append("tol-fits", "Вал/отверстие · изделие",
                "Общие допуски по ГОСТ 30893.1-2002: {{fits}}. Общие допуски формы и расположения по ГОСТ 30893.2-2002-{{fit-form}}.",
                Is("mode", "fits"));
            yield return Append("tol-manual", "Числовые допуски · изделие",
                "Общие допуски линейных размеров - ±{{mm}} мм, угловых размеров - ±{{minutes}}′.", Is("mode", "manual"));
            var combined = Append("bf", "Допуски сварных конструкций",
                "Общие допуски сварных конструкций – {{weld-size}}{{weld-form}} по ГОСТ Р ИСО 13920-2026.",
                Is("weld-tol"), new Condition { Field = "weld-form", Value = "none", Exclude = true });
            yield return combined;
            yield return Append("weld-only", "Сварные конструкции · только размеры",
                "Общие допуски сварных конструкций – {{weld-size}} по ГОСТ Р ИСО 13920-2026.", Is("weld-form", "none"));
        }
        if (key == "bch")
        {
            var root = Point(key, "Детали БЧ", "", Is("bch-mode", "gost"), Is("bch-mode", "fits"), Is("bch-mode", "manual"), Is("bch-cut"));
            root.Any = true;
            yield return root;
            yield return Append("bch-gost", "ГОСТ 30893 · детали БЧ",
                "Общие допуски деталей БЧ по ГОСТ 30893.2-2002-{{bch-class}}{{bch-geometry}}.", Is("bch-mode", "gost"));
            yield return Append("bch-shaft", "Вал/отверстие · детали БЧ",
                "Общие допуски деталей БЧ по ГОСТ 30893.1-2002: {{bch-fits}}. Общие допуски формы и расположения деталей БЧ по ГОСТ 30893.2-2002-{{bch-fit-form}}.",
                Is("bch-mode", "fits"));
            yield return Append("bch-manual", "Числовые допуски · детали БЧ",
                "Общие допуски линейных размеров деталей БЧ - ±{{bch-mm}} мм, угловых размеров деталей БЧ - ±{{bch-minutes}}′.",
                Is("bch-mode", "manual"));
            yield return Append("bch-edge", "Шероховатость реза БЧ", "Шероховатость поверхности по контуру реза деталей БЧ – Ra 12,5.", Is("bch-cut"));
        }
    }

    internal static void Install(RuleBook book)
    {
        var insert = book.Filters.FindIndex(f => f.Id == "bch");
        book.Filters.InsertRange(insert + 1, Filters());
        LabelClasses(book);
        book.Rules = book.Rules.SelectMany(r => IsOriginal(r) ? Replacements(r.Id) : new[] { r }).ToList();
        InstallEdgeFilter(book);
        book.Validate();
    }

    // The old rule was unconditional for parts. Only replace its original definition.
    internal static void InstallEdgeFilter(RuleBook book)
    {
        var rule = book.Rules.Find(r => r.Id == "part-text");
        if (rule == null || !rule.SameDefinition(Replacements("part-text").Single()) ||
            book.Filters.Any(f => f.Id == "edges" || f.Name.Trim().Equals(EdgeLabel, StringComparison.CurrentCultureIgnoreCase)) ||
            book.Rules.Any(r => r.Name.Trim().Equals(EdgeLabel, StringComparison.CurrentCultureIgnoreCase))) return;
        int after = book.Filters.FindLastIndex(f => f.Id == "ref" || f.Id == "bch-cut");
        book.Filters.Insert(after + 1, new DemandFilter { Id = "edges", Name = EdgeLabel, Section = "Изделие",
            Toggle = true, Values = DemandFilter.BooleanValues() });
        rule.Name = EdgeLabel;
        rule.Text = EdgeText;
        rule.Conditions = new List<Condition> { Is("edges") };
        int last = book.Rules.FindLastIndex(r => r.Id is "general" or "bch" || r.Parent is "general" or "bch");
        if (last > book.Rules.IndexOf(rule))
        {
            book.Rules.Remove(rule);
            book.Rules.Insert(last, rule);
        }
    }

    internal static IEnumerable<DemandRule> OrderedPoints(RuleBook book, BuilderPreset active)
    {
        var points = book.Rules.Where(r => !r.NeedsParent);
        if (active.Get("tols") != "yes") return points;
        // Keep any leading headings and whole subtrees. Use stable keys, never the
        // word "допуски" in a user's paragraph. OrderBy preserves other rule order.
        int headers = points.TakeWhile(r => r.Action == RuleAction.Heading).Count();
        return points.Take(headers).Concat(points.Skip(headers).OrderBy(r => r.Id switch
        {
            "reference" or "ref-one" or "ref-all" => 0,
            "general" => 1,
            "bch" when active.Get("bch-mode") != "" => 2,
            _ => 3
        }));
    }

    private static bool IsOriginal(DemandRule r) => r.Id == "reference" || r.Id == "part-text" || r.Id == "general" ||
        r.Id == "bf" || r.Id == "bch";

    // Replace only untouched seed rules. A custom wording or condition must
    // never be overwritten as a side effect of loading an administrator catalog.
    internal static RuleBook Upgrade(RuleBook previous)
    {
        foreach (var original in InitialRules.Legacy().Rules.Where(IsOriginal))
        {
            var item = previous.Rules.FirstOrDefault(r => r.Id == original.Id);
            if (item == null || !item.SameDefinition(original)) return previous;
        }
        var next = previous.Copy();
        try { Install(next); return next; }
        catch (UserInputException) { return previous; }
    }

    internal static BuilderPreset UpgradeSet(BuilderPreset old, RuleBook book)
    {
        bool legacy = old.Schema == 0 && book.Filters.Any(f => f.Id == "tols");
        bool hadEdges = old.Schema < 2 && old.Get("product") == "part" && old.Get("edges") == "" &&
            book.Filters.Any(f => f.Id == "edges");
        if (!legacy && !hadEdges) return old;
        var p = old.Copy();
        p.Schema = BuilderPreset.CurrentSchema;
        if (hadEdges) p.Set("edges", "yes");
        if (!legacy) return p;
        p.Set("ref", "some");
        p.Set("tols", "yes");
        if (p.Get("product") == "part")
        {
            p.Set("mode", "gost");
            p.Set("class", "m");
            p.Set("geometry", "K");
        }
        else
        {
            Manual(p, "");
            if (p.Get("bch") == "yes") { Manual(p, "bch-"); p.Set("bch-cut", "yes"); }
            if (p.Get("weld") == "yes") Weld(p);
        }
        return p;
    }

    private static void Manual(BuilderPreset p, string prefix)
    {
        p.Set(prefix + "mode", "manual");
        p.Set(prefix + "mm", "1");
        p.Set(prefix + "minutes", "30");
    }

    private static void Weld(BuilderPreset p)
    {
        p.Set("weld-tol", "yes");
        p.Set("weld-size", "B");
        p.Set("weld-form", "F");
    }

    internal static void Example(BuilderPreset p)
    {
        p.Set("ref", "some");
        p.Set("tols", "yes");
        p.Set("bch-cut", "yes");
        Manual(p, "");
        Manual(p, "bch-");
        Weld(p);
    }
}
