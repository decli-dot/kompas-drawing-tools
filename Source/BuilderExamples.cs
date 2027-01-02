using System.Collections.Generic;
using System.Linq;

namespace KompasDrawingTools;

// Examples only hold answers. The active catalog supplies all wording, numbering and validation.
internal static class BuilderExamples
{
    internal static IEnumerable<BuilderPreset> Available(RuleBook book)
    {
        foreach (var example in Choices())
        {
            var result = DemandGenerator.Generate(book, example);
            if (result.Ready && !DemandGenerator.HasMissingValues(example, result)) yield return example;
        }
    }

    private static IEnumerable<BuilderPreset> Choices()
    {
        BuilderPreset Assembly(string name, params (string Key, string Value)[] picks)
        {
            var set = new BuilderPreset { Name = name };
            set.Set("product", "assembly");
            set.Set("ref", "some");
            foreach (var (key, value) in picks) set.Set(key, value);
            return set;
        }

        yield return Assembly("Базовый");
        var frame = Assembly("Сварная сборка", ("weld", "yes"), ("object", "structure"),
            ("method", "ip"), ("steel", "carbon"));
        yield return frame;
        var pipe = Assembly("Трубопровод II", ("weld", "yes"), ("object", "pipe"), ("method", "zn"),
            ("steel", "stainless"), ("quality", "B"), ("inspection", "by-category"), ("category", "II"),
            ("other-standards", "yes"));
        yield return pipe;
        var parts = Assembly("БЧ и допуски", ("bch", "yes"), ("bch-cut", "yes"), ("bch-parameter", "Ra"),
            ("bch-ra", "12,5"), ("edges", "yes"), ("tols", "yes"), ("mode", "gost"), ("class", "m"),
            ("geometry", "K"), ("bch-mode", "manual"), ("bch-mm", "1"), ("bch-minutes", "30"));
        yield return parts;
        var bolts = Assembly("Резьба и крепёж", ("thread", "yes"), ("system", "water"), ("torque", "yes"),
            ("thread-sizes", "g1-4,g1-2,g1"), ("fasteners", "yes"), ("fastener-stainless", "yes"),
            ("fastener-strong", "yes"), ("fastener-clean", "yes"), ("fastener-lock", "yes"),
            ("metric-torque", "yes"), ("metric-sizes", "m6,m10,m16"));
        yield return bolts;

        var complete = Assembly("Все разделы", ("weld-tol", "yes"), ("weld-size", "B"), ("weld-form", "F"),
            ("bch-mode", "fits"), ("bch-fits", "m"), ("bch-fit-form", "K"));
        foreach (var pick in parts.Picks.Concat(pipe.Picks).Concat(bolts.Picks))
            if (pick.Field is not ("bch-mode" or "bch-mm" or "bch-minutes" or "other-standards"))
                complete.Set(pick.Field, pick.Value);
        foreach (var pick in frame.Picks.Where(p => p.Field is not ("product" or "ref")))
            complete.Set(pick.Field, pick.Value, 1);
        complete.Set("quality", "C", 1);
        complete.Set("inspection", "vik", 1);
        complete.Set("thread", "yes", 1);
        complete.Set("system", "oil", 1);
        complete.Set("torque", "yes", 1);
        complete.Set("thread-sizes", "g1-8,g1-1-2", 1);
        yield return complete;

        BuilderPreset Part(string name, string kind, string reference, string mode, string key, string value,
            string secondKey, string secondValue)
        {
            var set = Assembly(name, ("part", kind), ("ref", reference), ("edges", "yes"), ("tols", "yes"),
                ("mode", mode), (key, value), (secondKey, secondValue));
            set.Set("product", "part");
            return set;
        }
        yield return Part("Листовая деталь", "sheet", "some", "gost", "class", "m", "geometry", "K");
        yield return Part("Вал и отверстие", "turn", "one", "fits", "fits", "f", "fit-form", "H");
        yield return Part("Труборезная деталь", "tube", "all", "manual", "mm", "0,5", "minutes", "30");
    }
}
