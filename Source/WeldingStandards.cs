using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasDrawingTools;

// Generate ordinary editable catalog entries. The selected object limits the
// process codes, so each process/material pair has just one consumables rule.
internal static class WeldingStandards
{
    private const string Stainless = "ER 308LSi, ER 347Si, ER 309LSi, Weld T 308LSi, Weld T 347, Св-06Х19Н9Т, Св-04Х19Н19";
    private const string Carbon = "ER 70S-6, Св-08Г2С, SG2, Weld T W4Si1";
    private const string Mixed = "ER 309LSi";
    private const string Argon = "Защитный газ – 100 % Ar.";
    private const string K2 = "Защитный газ: Смесь газов К2 (98 % Ar + 2 % CO₂).";
    private const string K18 = "Защитный газ: Смесь газов К18 (82 % Ar + 18 % CO₂).";

    private static Condition Is(string field, string value) => new Condition { Field = field, Value = value };
    private static FilterValue ObjectType(string id, string name, string standard) =>
        new FilterValue { Id = id, Name = name + " (по ГОСТ " + standard + ")", Output = "ГОСТ " + standard };
    private static FilterValue Method(string id, string code, string description, bool pipe) => new FilterValue
    {
        Id = id, Name = code + " (" + description + ")", Output = code,
        When = Is("object", pipe ? "pipe" : "structure"), OrWhen = pipe ? null : Is("object", "vessel")
    };

    private static DemandRule Append(string id, string name, string slot, string text, params Condition[] terms) =>
        new DemandRule { Id = id, Name = name, Parent = "welding", Action = RuleAction.Append,
            Slot = slot, Text = text, Conditions = terms.ToList() };

    private static IEnumerable<DemandRule> Sentences(DemandFilter methods, DemandFilter steels)
    {
        yield return Append("standard", "Стандарт соединений", "Стандарт сварки",
            "Сварные соединения по {{object}}.", Is("other-standards", "no"));
        yield return Append("standard-except", "Стандарт с исключениями", "Стандарт сварки",
            "Сварные соединения по {{object}}, кроме указанных особо.", Is("other-standards", "yes"));
        yield return Append("process", "Обозначение способа сварки", "Способ сварки", "Способ сварки – {{method}}.");

        foreach (var method in methods.Values)
        foreach (var steel in steels.Values)
        {
            bool consumable = method.Id is "zp" or "ip";
            string wire = steel.Id switch
            {
                "mixed" => Mixed,
                "carbon" when consumable => Carbon,
                _ => Stainless
            };
            string gas = !consumable ? Argon : steel.Id == "stainless" ? K2 : K18;
            yield return Append(steel.Id + "-" + method.Id, steel.Name + " · " + method.Output, "Материалы и газ",
                "Сварочная проволока (пруток): " + wire + " или аналог. " + gas,
                Is("steel", steel.Id), Is("method", method.Id));
        }
    }

    private static bool Replaced(DemandRule rule) => rule.Id is "pipe" or "structure" or "vessel" or "zn" or "zp" or "stainless-zn";

    internal static void Install(RuleBook book)
    {
        var target = book.Filters.Single(f => f.Id == "object");
        target.Values = new List<FilterValue>
        {
            ObjectType("pipe", "Трубопровод", "16037-80"),
            ObjectType("structure", "Металлоконструкцию", "14771-76"),
            ObjectType("vessel", "Емкость", "14771-76")
        };
        book.Filters.Insert(book.Filters.IndexOf(target) + 1, new DemandFilter
        {
            Id = "other-standards", Name = "Есть соединения по другим стандартам", Section = target.Section,
            When = Is("weld", "yes"), Toggle = true, Values = DemandFilter.BooleanValues()
        });
        var methods = book.Filters.Single(f => f.Id == "method");
        methods.Values = new List<FilterValue>
        {
            Method("zp", "ЗП", "плавящимся электродом", true),
            Method("zn", "ЗН", "неплавящимся электродом", true),
            Method("inp", "ИНп", "неплавящимся электродом с присадкой", false),
            Method("ip", "ИП", "плавящимся электродом", false)
        };
        var steels = book.Filters.Single(f => f.Id == "steel");
        steels.Values = new List<FilterValue>
        {
            new FilterValue { Id = "stainless", Name = "Нержавеющая сталь" },
            new FilterValue { Id = "carbon", Name = "Углеродистая и низколегированная сталь" },
            new FilterValue { Id = "mixed", Name = "Сочетание нержавеющей и углеродистой сталей" }
        };
        int start = book.Rules.FindIndex(Replaced);
        book.Rules.RemoveAll(Replaced);
        book.Rules.InsertRange(start, Sentences(methods, steels));
        book.Rules.Single(r => r.Id == "need-gas").Conditions = new List<Condition> { Is("weld", "yes") };
        book.Validate();
    }

    internal static RuleBook Upgrade(RuleBook previous)
    {
        var old = InitialRules.Version4();
        foreach (string id in new[] { "object", "method", "steel" })
        {
            var original = old.Filters.Single(f => f.Id == id);
            var field = previous.Filters.Find(f => f.Id == id);
            if (field == null || !field.Required || field.When?.Field != "weld" || field.When.Value != "yes" ||
                field.Also != null || field.Values.Any(v => v.When != null || v.OrWhen != null || v.Output != null) ||
                !field.Values.Select(v => (v.Id, v.Name)).SequenceEqual(original.Values.Select(v => (v.Id, v.Name))))
                return previous;
        }
        foreach (var rule in old.Rules.Where(r => Replaced(r) || r.Id == "need-gas"))
        {
            var existing = previous.Rules.Find(r => r.Id == rule.Id);
            if (existing == null) return previous;
            // Retain administrator wording for the original material/process pair.
            if (rule.Id == "stainless-zn") { rule.Text = existing.Text; rule.Name = existing.Name; }
            if (!existing.SameDefinition(rule)) return previous;
        }
        var next = previous.Copy();
        var stainless = next.Rules.Single(r => r.Id == "stainless-zn");
        try
        {
            Install(next);
            next.Rules[next.Rules.FindIndex(r => r.Id == stainless.Id)] = stainless;
            next.Validate();
            return next;
        }
        catch (UserInputException) { return previous; }
    }
}
