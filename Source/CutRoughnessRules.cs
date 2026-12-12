using System.Linq;

namespace KompasDrawingTools;

internal static class CutRoughnessRules
{
    internal static void SetDefault(BuilderPreset preset)
    {
        preset.Set("bch-parameter", "Ra");
        preset.Set("bch-ra", "12,5");
    }

    internal static void Install(RuleBook book)
    {
        int index = book.Filters.FindIndex(f => f.Id == "bch-cut");
        var toggle = book.Filters[index];
        toggle.Name = "Шероховатость реза БЧ";
        book.Filters.Insert(++index, new DemandFilter
        {
            Id = "bch-parameter", Name = "Параметр шероховатости БЧ", Section = toggle.Section, Required = true,
            When = new Condition { Field = toggle.Id, Value = "yes" },
            Values = Roughness.Parameters.Select(p => new FilterValue { Id = p, Name = p }).ToList()
        });

        // Distinct fields keep both series independent, even where the numbers coincide.
        int rule = book.Rules.FindIndex(r => r.Id == "bch-edge");
        book.Rules.RemoveAt(rule);
        foreach (string parameter in Roughness.Parameters)
        {
            string field = "bch-" + parameter.ToLowerInvariant();
            Condition Selected() => new Condition { Field = "bch-parameter", Value = parameter };
            book.Filters.Insert(++index, new DemandFilter
            {
                Id = field, Name = "Значение " + parameter + ", мкм · ГОСТ 2789-73", Section = toggle.Section,
                Required = true, When = Selected(),
                Values = Roughness.Values(parameter).Select(v => new FilterValue { Id = v, Name = v, Output = v }).ToList()
            });
            book.Rules.Insert(rule++, new DemandRule
            {
                Id = parameter == "Ra" ? "bch-edge" : "bch-edge-rz", Name = toggle.Name + " · " + parameter,
                Parent = "bch", Action = RuleAction.Append, Conditions = { Selected() },
                Text = "Шероховатость поверхности по контуру реза деталей БЧ – [[" + parameter + " {{" + field + "}}]]."
            });
        }
        book.Validate();
    }

    internal static RuleBook Upgrade(RuleBook previous)
    {
        // Leave a replaced, removed or renamed administrator definition alone.
        var stock = InitialRules.Version7();
        var toggle = previous.Filters.Find(f => f.Id == "bch-cut");
        var edge = previous.Rules.Find(r => r.Id == "bch-edge");
        if (toggle == null || !toggle.Toggle || toggle.Name != stock.Filters.First(f => f.Id == toggle.Id).Name ||
            toggle.When?.Field != "bch" || toggle.When.Value != "yes" || toggle.Also != null || toggle.Repeat ||
            edge == null || !edge.SameDefinition(stock.Rules.First(r => r.Id == edge.Id))) return previous;
        var next = previous.Copy();
        try { Install(next); return next; }
        catch (UserInputException) { return previous; }
    }
}
