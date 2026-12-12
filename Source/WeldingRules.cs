using System;
using System.Linq;

namespace KompasDrawingTools;

internal static class WeldingRules
{
    // Catalogs before v4 stored an independent VIK checkbox and an optional category.
    // An explicit category always took precedence, including when VIK was checked.
    internal static BuilderPreset UpgradeSet(BuilderPreset saved, RuleBook book)
    {
        if (book.Filters.Any(f => f.Id == "quality" && !f.Toggle && f.Values.Any(v => v.Id == "B")) &&
            saved.Picks.Any(p => p.Field == "quality" && (p.Value == "yes" || p.Value == "no")))
        {
            saved = saved.Copy();
            saved.Picks.RemoveAll(p => p.Field == "quality" && p.Value == "no");
            foreach (var p in saved.Picks.Where(p => p.Field == "quality" && p.Value == "yes")) p.Value = "B";
        }
        var steel = book.Filters.Find(f => f.Id == "steel");
        if (steel != null && steel.Values.Any(v => v.Id == "carbon") && !steel.Values.Any(v => v.Id == "low") &&
            book.Filters.Any(f => f.Id == "other-standards") && saved.Picks.Any(p => p.Field == "steel" && p.Value == "low"))
        {
            saved = saved.Copy();
            foreach (var pick in saved.Picks.Where(p => p.Field == "steel" && p.Value == "low")) pick.Value = "carbon";
        }
        // Old sets stored the checkbox even when unchecked. A category alone can
        // be a deliberate choice in a newer, administrator-defined rule book.
        if (!saved.Picks.Any(p => p.Field == "vik") || !book.Filters.Any(f => f.Id == "inspection") ||
            book.Filters.Any(f => f.Id == "vik"))
            return saved;
        var next = saved.Copy();
        foreach (var pick in saved.Picks.Where(p => p.Field == "vik"))
        {
            int i = pick.Index;
            if (saved.Get("inspection", i) == "")
            {
                if (saved.Get("category", i) != "") next.Set("inspection", "by-category", i);
                else if (pick.Value == "yes") next.Set("inspection", "vik", i);
            }
            next.Set("vik", "", i);
        }
        return next;
    }

    internal static RuleBook Upgrade(RuleBook previous)
    {
        var old = InitialRules.Legacy();
        var defaults = InitialRules.Version4();
        var next = previous.Copy();
        bool Original(string id) => previous.Rules.Find(r => r.Id == id)?.SameDefinition(old.Rules.Single(r => r.Id == id)) == true;
        bool OriginalField(string id)
        {
            var field = previous.Filters.Find(f => f.Id == id);
            var seed = old.Filters.Single(f => f.Id == id);
            return field != null && field.Name == seed.Name && field.Section == seed.Section &&
                field.Required == seed.Required && field.Toggle == seed.Toggle && !field.Numeric && !field.Repeat &&
                field.When?.Field == seed.When!.Field && field.When?.Value == seed.When.Value && field.Also == null &&
                field.Values.All(v => v.When == null && v.Output == null) &&
                field.Values.Select(v => (v.Id, v.Name)).SequenceEqual(seed.Values.Select(v => (v.Id, v.Name)));
        }
        void Update(string id)
        {
            if (Original(id)) next.Rules[next.Rules.FindIndex(r => r.Id == id)] = defaults.Rules.Single(r => r.Id == id);
        }

        Update("stainless-zn");
        if (previous.Filters.Any(f => f.Id == "steel" && f.Values.Any(v => v.Id == "stainless")) &&
            previous.Filters.Any(f => f.Id == "method" && f.Values.Any(v => v.Id == "zn")))
            Update("need-gas");
        var vessel = defaults.Rules.Single(r => r.Id == "vessel");
        if (Original("structure") && next.Filters.Any(f => f.Id == "object" && f.Values.Any(v => v.Id == "vessel")) &&
            !next.Rules.Any(r => r.Id == vessel.Id || r.Name.Equals(vessel.Name, StringComparison.CurrentCultureIgnoreCase) ||
                (r.Parent == vessel.Parent || r.Slot == vessel.Slot) && r.Conditions.Any(c => c.Field == "object" && c.Value == "vessel")))
            next.Rules.Insert(next.Rules.FindIndex(r => r.Id == "structure") + 1, vessel);
        try { next.Validate(); }
        catch (UserInputException) { return previous; }

        // The new selector replaces two linked fields. Keep both originals when
        // an administrator changed either field or another rule still needs them.
        if (!OriginalField("vik") || !OriginalField("category") || !Original("vik")) return next;
        var candidate = next.Copy();
        candidate.Filters.RemoveAll(f => f.Id == "category");
        int position = candidate.Filters.FindIndex(f => f.Id == "vik");
        candidate.Filters.RemoveAt(position);
        candidate.Filters.InsertRange(position, defaults.Filters.Where(f => f.Id == "inspection" || f.Id == "category"));
        candidate.Rules[candidate.Rules.FindIndex(r => r.Id == "vik")] = defaults.Rules.Single(r => r.Id == "vik");
        try { candidate.Validate(); return candidate; }
        catch (UserInputException) { return next; }
    }
}
