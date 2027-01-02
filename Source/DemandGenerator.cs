using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasDrawingTools;

// UI links refer to the generated paragraph ranges, never to their editable text.
// Identical subtrees can originate from more than one connection.
internal sealed class BuilderBlock
{
    internal int Start { get; }
    internal int Count { get; }
    internal List<(string Field, int Index)> Sources { get; } = new();
    internal BuilderBlock(int start, int count) { Start = start; Count = count; }
}

internal sealed class BuilderResult
{
    internal BuilderPreset Active { get; } = new BuilderPreset();
    internal List<(DemandFilter Field, int Index)> Fields { get; } = new List<(DemandFilter, int)>();
    internal HashSet<(FilterValue Choice, int Index)> HiddenChoices { get; } = new HashSet<(FilterValue, int)>();
    internal List<string> Errors { get; } = new List<string>();
    internal List<BuilderBlock> Blocks { get; } = new();
    internal List<(string Message, string Field, int Index, bool Missing)> Issues { get; } = new();

    internal void Report(string message, string field, int index, bool missing = false)
    {
        Errors.Add(message);
        Issues.Add((message, field, index, missing));
    }

    internal DemandTemplate? Template { get; set; }
    internal List<string> Origins { get; } = new List<string>();
    internal bool Ready => Errors.Count == 0 && Template != null;
    internal string Preview(bool explain) => KompasTextRuns.PlainText(MarkedPreview(explain));
    internal string MarkedPreview(bool explain)
    {
        if (Template == null) return "";
        var lines = Template.GetParagraphs().ToArray();
        return MarkedRange(lines, 0, lines.Length, explain);
    }

    internal string MarkedRange(DemandParagraph[] lines, int start, int count, bool explain)
    {
        return string.Concat(Enumerable.Range(start, count).Select(i =>
        {
            var line = lines[i];
            var gap = i == start ? "" : line.Number == null && line.Level > 0 ? Environment.NewLine :
                Environment.NewLine + Environment.NewLine;
            return gap + new string(' ', line.Level * 3) + line.MarkedText +
                (explain ? Environment.NewLine + "    → " + Origins[i] : "");
        }));
    }
}

internal static class DemandGenerator
{
    // Only visible answers contribute to generation or to saved presets.
    private static void Resolve(RuleBook book, BuilderPreset input, BuilderResult result,
        IReadOnlyDictionary<string, DemandFilter> fields)
    {
        var active = result.Active;
        active.Name = input.Name;
        bool Matches(Condition c, int index) => fields[c.Field].Includes(active.Get(c.Field, index), c.Value);
        // Filter parents precede their children in a validated catalog. Process
        // both visibility conditions before accepting any stored answers.
        foreach (var f in book.Filters)
        {
            if (f.Also != null && !Matches(f.Also, 0)) continue;
            string? root = book.GroupOf(f.Id);
            int instances = root == null || f.Repeat ? 1 : active.Picks.Count(p => p.Field == root);
            for (int index = 0; index < instances; index++)
            {
                if (f.When != null && !Matches(f.When, f.Repeat ? 0 : index)) continue;
                string value = input.Get(f.Id, index);
                string suffix = index > 0 ? " в группе " + (index + 1) : "";
                if (f.Numeric)
                {
                    if (!TemplateFields.Number(value, out string number))
                    {
                        if (f.Required || value.Length > 0) result.Report("Введите положительное число в поле «" + f.Name + "»" + suffix + ".", f.Id, index, value.Length == 0);
                        value = "";
                    }
                    else value = number;
                }
                else
                {
                    bool Visible(Condition c) => Matches(c, book.GroupOf(c.Field) == null ? 0 : index);
                    foreach (var choice in f.Values)
                    {
                        if (choice.When != null && !Visible(choice.When) && (choice.OrWhen == null || !Visible(choice.OrWhen)))
                            result.HiddenChoices.Add((choice, index));
                    }
                    if (f.Multiple)
                        value = string.Join(",", f.Selected(value).Where(v => !result.HiddenChoices.Contains((v, index))).Select(v => v.Id));
                    else if (!f.Values.Any(v => v.Id == value && !result.HiddenChoices.Contains((v, index))))
                        value = f.Toggle ? "no" : "";
                    if (value.Length == 0 && f.Required)
                        result.Report((f.Multiple ? "Выберите хотя бы один вариант в поле «" : "Выберите «") + f.Name + "»" + suffix + ".", f.Id, index, true);
                }
                active.Set(f.Id, value, index);
                result.Fields.Add((f, index));
                if (f.Repeat && value == "yes" && input.Get(f.Id, index + 1) == "yes") instances++;
            }
        }
        foreach (var (parent, index) in result.Fields.Where(x => x.Field.Toggle && x.Field.Required))
        {
            if (active.Get(parent.Id, index) != "yes") continue;
            bool chosen = result.Fields.Any(x => x.Index == index && x.Field.When?.Field == parent.Id &&
                (x.Field.Toggle ? active.Get(x.Field.Id, index) == "yes" : active.Get(x.Field.Id, index).Length != 0));
            if (!chosen && result.Errors.Count == 0)
                result.Report("«" + parent.Name + "» — выберите хотя бы один вариант или отключите этот параметр.", parent.Id, index, true);
        }
    }

    internal static bool HasMissingValues(BuilderPreset saved, BuilderResult result) =>
        saved.Picks.Any(p => result.Active.Get(p.Field, p.Index) != p.Value);

    internal static BuilderResult Generate(RuleBook book, BuilderPreset input)
    {
        var result = new BuilderResult();
        var fields = book.Filters.ToDictionary(f => f.Id);
        Resolve(book, input, result, fields);
        bool missingSelections = result.Errors.Count != 0;
        var active = result.Active;
        var entries = new List<DemandEntry>();
        var seen = new Dictionary<string, BuilderBlock>();
        var slots = new List<(string Slot, string Scope, int Index, DemandRule Rule)>();
        var required = new List<(string Slot, string Scope, int Index, DemandRule Rule)>();
        // Global variants also apply to a connection. Two separate instances
        // of a connection, however, may legitimately use different variants.
        bool Overlap((string Slot, string Scope, int Index, DemandRule Rule) a,
            (string Slot, string Scope, int Index, DemandRule Rule) b) =>
            string.Equals(a.Slot, b.Slot, StringComparison.CurrentCultureIgnoreCase) &&
            (a.Scope.Length == 0 || b.Scope.Length == 0 || a.Scope == b.Scope && a.Index == b.Index);
        var groupMap = book.Filters.ToDictionary(f => f.Id, f => book.GroupOf(f.Id));
        string Origin(DemandRule r) => r.Name + " · " + book.Explain(r);
        void Error(string message, string field = "", int index = 0)
        {
            if (!result.Errors.Contains(message)) result.Report(message, field, index);
        }

        foreach (var root in DimensionRules.OrderedPoints(book, active))
        {
            string scope = book.Scope(root) ?? "";
            string source = scope.Length != 0 ? scope : root.Conditions.FirstOrDefault()?.Field ??
                TemplateFields.Keys(root.Text).FirstOrDefault() ?? "";
            int count = scope == "" ? 1 : Math.Max(1, active.Picks.Count(p => p.Field == scope));
            for (int index = 0; index < count; index++)
            {
                string context = count == 1 ? "" : book.Filters.First(f => f.Id == scope).Name + " " + (index + 1) + " · ";
                string Answer(string id) => active.Get(id, groupMap[id] == scope ? index : 0);
                bool Match(DemandRule r)
                {
                    bool Test(Condition c) => fields[c.Field].Includes(Answer(c.Field), c.Value);
                    if (r.Conditions.Any(c => c.Exclude && Test(c))) return false;
                    var positive = r.Conditions.Where(c => !c.Exclude);
                    if (r.Any ? positive.Any() && !positive.Any(Test) : !positive.All(Test)) return false;
                    if (r.Action == RuleAction.Require) required.Add((r.Slot, scope, index, r));
                    return true;
                }

                // A matching rule can still produce no rows (e.g. an empty multi-select).
                // Register variants only once their paragraph survives expansion and pruning.
                void Emitted(DemandRule r)
                {
                    if (r.Slot.Length == 0) return;
                    var candidate = (r.Slot, scope, index, r);
                    var other = slots.FirstOrDefault(item => Overlap(item, candidate)).Rule;
                    if (other != null)
                        Error(context + "Конфликт «" + r.Slot + "». Подходят «" + other.Name + "» и «" + r.Name + "».", source, index);
                    slots.Add(candidate);
                }

                var section = new List<(DemandEntry Row, string Origin)>();
                IEnumerable<string> Expand(DemandRule rule)
                {
                    foreach (string line in rule.Lines)
                    {
                        void Missing(string field)
                        {
                            if (!missingSelections) Error(context + "Для «" + rule.Name + "» нужно значение фильтра «" + field + "».", source, index);
                        }
                        var key = rule.Action == RuleAction.ListItem ?
                            TemplateFields.Keys(line).FirstOrDefault(k => fields[k].Multiple) : null;
                        if (key != null)
                        {
                            foreach (var choice in fields[key].Selected(Answer(key)))
                            {
                                var row = TemplateFields.Expand(line, fields, id => id == key ? choice.Id : Answer(id), Missing);
                                if (row != null) yield return row;
                            }
                            continue;
                        }
                        var text = TemplateFields.Expand(line, fields, Answer, Missing);
                        if (text != null) yield return text;
                    }
                }
                void Build(DemandRule r, int level)
                {
                    if (!Match(r) || r.Action == RuleAction.Require) return;
                    bool numbered = r.Action != RuleAction.Heading && r.Action != RuleAction.ListItem;
                    var children = book.Children(r).ToList();
                    var additions = children.Where(c => c.Action == RuleAction.Append && Match(c)).ToList();
                    var expanded = additions.Select(a => (Rule: a, Parts: Expand(a).Where(t => t.Length > 0).ToList()))
                        .Where(pair => pair.Parts.Count > 0).ToList();
                    var pieces = expanded.SelectMany(pair => pair.Parts).ToList();
                    var lines = Expand(r);
                    if (r.Lines.Length == 0) lines = new[] { "" };
                    int start = section.Count;
                    foreach (var line in lines)
                    {
                        var sentences = new[] { line }.Concat(pieces).Where(s => s.Length > 0).Distinct()
                            .Select(s => new DemandEntry(s, level, numbered).WithSentenceEnding().Text);
                        var text = string.Join(" ", sentences);
                        try { KompasTextRuns.ValidateRoughness(text); }
                        catch (UserInputException ex) { Error(context + "«" + r.Name + "». " + ex.Message, source, index); return; }
                        if (text.Length == 0)
                        {
                            if (!missingSelections) Error(context + "Нет текста для пункта «" + r.Name + "».", source, index);
                            return;
                        }
                        string why = string.Join(Environment.NewLine + "    → ", new[] { r }.Concat(expanded.Select(pair => pair.Rule)).Select(Origin));
                        section.Add((new DemandEntry(text, level, numbered), context + why));
                    }
                    int afterPoint = section.Count;
                    if (afterPoint == start) return;
                    foreach (var child in children.Where(c => c.Action is RuleAction.Child or RuleAction.ListItem))
                        Build(child, level + 1);
                    // An empty checklist must not leave a dangling introductory line.
                    if (section.Count == afterPoint && children.Any(c => c.Action == RuleAction.ListItem))
                    {
                        section.RemoveRange(start, afterPoint - start);
                        return;
                    }
                    Emitted(r);
                    foreach (var addition in expanded) Emitted(addition.Rule);
                    foreach (var following in children.Where(c => c.Action == RuleAction.FollowingPoint))
                        Build(following, level);
                }
                Build(root, 0);
                // Deduplicate whole sections only. Different subtrees must keep their parents.
                for (int start = 0; start < section.Count;)
                {
                    int end = start + 1;
                    while (end < section.Count && section[end].Row.Level > 0) end++;
                    var subtree = section.GetRange(start, end - start);
                    string identity = string.Concat(subtree.Select(s => $"{s.Row.Level}/{s.Row.Numbered}/{s.Row.Text.Length}/{s.Row.Text}"));
                    if (!seen.TryGetValue(identity, out var block))
                    {
                        block = new BuilderBlock(entries.Count, subtree.Count);
                        seen.Add(identity, block);
                        result.Blocks.Add(block);
                        entries.AddRange(subtree.Select(s => s.Row));
                        result.Origins.AddRange(subtree.Select(s => s.Origin));
                    }
                    if (!block.Sources.Contains((source, index))) block.Sources.Add((source, index));
                    start = end;
                }
            }
        }
        foreach (var check in required.Where(c => !missingSelections && !slots.Any(item => Overlap(item, c))))
        {
            string prefix = check.Scope.Length == 0 ? "" :
                book.Filters.First(f => f.Id == check.Scope).Name + " " + (check.Index + 1) + " · ";
            Error(prefix + check.Rule.Text, check.Rule.Conditions.FirstOrDefault()?.Field ?? check.Scope, check.Index);
        }
        if (entries.Count == 0) Error("Для этих условий нет подходящих требований.");
        else result.Template = new DemandTemplate { Name = active.Name.Length == 0 ? "Конструктор ТТ" : active.Name,
            Scope = active.Product(), Entries = entries.ToArray() };
        return result;
    }
}
