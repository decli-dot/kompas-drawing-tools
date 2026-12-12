using System;
using System.IO;
using System.Linq;
using KompasDrawingTools;

internal static partial class Program
{
    private const string FastenerLock = "Для предотвращения саморазвинчивания следует применять анаэробный фиксатор резьбы LOCTITE 243 или аналог. Подготовка поверхности согласно инструкции.";
    private const string MetricIntro = "Затяжку крепежных соединений производить динамометрическим ключом с моментами затяжки:";
    private const string Alignment = "После затяжки соединений проверить отсутствие перекосов сопрягаемых деталей.";
    private static readonly string[] MetricKeys = { "m6", "m8", "m10", "m12", "m16", "m20", "m24" };
    private static readonly string[] MetricRows = { "- М6 - (9±1) Н*м", "- М8 - (14±1) Н*м", "- М10 - (19±1) Н*м",
        "- М12 - (38±2) Н*м", "- М16 - (66±5) Н*м", "- М20 - (370±10) Н*м", "- М24 - (603±20) Н*м" };

    private static BuilderPreset Fasteners(bool stainless, bool strong, string sizes)
    {
        var set = new BuilderPreset { Name = "Крепежные соединения" };
        set.Set("product", "assembly");
        set.Set("fasteners", "yes");
        set.Set("fastener-stainless", stainless ? "yes" : "no");
        set.Set("fastener-strong", strong ? "yes" : "no");
        set.Set("fastener-clean", "yes");
        set.Set("fastener-lock", "yes");
        set.Set("metric-torque", "yes");
        set.Set("metric-sizes", sizes);
        return set;
    }

    private static void CheckFasteners(RuleBook book, string settings)
    {
        const string graphite = "Поверхность крепежных изделий перед сборкой очистить и смазать пастой графитной ПГС-2 или аналог.";
        const string litol = "Поверхность крепежных изделий перед сборкой очистить и смазать ЛИТОЛ-24 ГОСТ 21150-87 или аналог.";
        const string mark = "Маркировать Ч.";
        var both = new[] { graphite.Replace("Поверхность ", "Поверхность нержавеющих "),
            litol.Replace("Поверхность ", "Поверхность высокопрочных ") };
        BuilderResult Make(BuilderPreset selection) => DemandGenerator.Generate(book, selection);
        var set = Fasteners(false, false, "m10");
        Check(!Make(set).Ready && Make(set).Errors.Any(e => e.Contains("вид крепежных изделий")), "No lubricant without kind");
        set.Set("fastener-clean", "no");
        set.Set("metric-torque", "no");
        var onlyLock = Make(set);
        Check(onlyLock.Ready && onlyLock.Template!.Contents.Select(e => e.Text).SequenceEqual(new[] { FastenerLock, mark }) &&
            onlyLock.Active.Get("metric-sizes") == "", "Locker must be independent");
        set.Set("fastener-lock", "no");
        set.Set("metric-torque", "yes");
        set.Set("metric-sizes", "");
        var empty = Make(set);
        Check(!empty.Ready && empty.Template!.Contents.Single().Text == mark, "Orphan torque intro or alignment");
        Check(book.Filters.Single(f => f.Id == "metric-sizes").Values.Select(v => v.Name).SequenceEqual(
            MetricKeys.Select(k => k.ToUpperInvariant())), "Size labels");
        for (int mask = 1; mask < 128; mask++)
        {
            bool Include(int i) => (mask & (1 << i)) != 0;
            var keys = MetricKeys.Where((_, i) => Include(i));
            set.Set("metric-sizes", string.Join(",", keys.Reverse()));
            var result = Make(set);
            var lines = result.Template!.Contents;
            Check(result.Ready && result.Active.Get("metric-sizes") == string.Join(",", keys) &&
                result.Active.Product().Type == ProductFilter.Detachable &&
                lines.Select(e => e.Text).SequenceEqual(new[] { MetricIntro }.Concat(MetricRows.Where((_, i) => Include(i)))
                    .Concat(new[] { Alignment, mark })) &&
                lines.Skip(1).Take(lines.Length - 3).All(e => e.Level == 1 && !e.Numbered) &&
                result.Template.Preview.EndsWith("2 " + Alignment + Environment.NewLine + "3 " + mark), "Metric subset " + mask);
        }
        foreach (var (ss, hs, clean) in new[] { (true, false, new[] { graphite }), (false, true, new[] { litol }), (true, true, both) })
        {
            var selection = Fasteners(ss, hs, "m24,m6");
            var result = Make(selection);
            Check(result.Ready && result.Template!.Contents.Select(e => e.Text).SequenceEqual(clean.Concat(
                new[] { FastenerLock, MetricIntro, MetricRows[0], MetricRows[6], Alignment, mark })), "Preparation and order");
            selection.Set("fastener-lock", "no");
            selection.Set("metric-torque", "no");
            Check(Make(selection).Template!.Contents.Select(e => e.Text).SequenceEqual(clean.Concat(new[] { mark })), "Only clean");
        }

        var mixed = Fasteners(true, true, "m10,m20");
        mixed.Set("thread", "yes");
        mixed.Set("system", "water");
        mixed.Set("torque", "yes");
        mixed.Set("thread-sizes", "g1-4,g2");
        var combined = Make(mixed);
        Check(combined.Ready && combined.Template!.Contents.Where(e => !e.Numbered).Select(e => e.Text).SequenceEqual(
            new[] { "- G 1/4 - (20±1) Н*м", "- G 2 - (450±40) Н*м", MetricRows[2], MetricRows[5] }), "G and M sizes mixed");
        var storage = new PreferencesStore(Path.Combine(Path.GetDirectoryName(settings)!, "fastener-presets.json"));
        storage.Save(new Preferences { BuilderPresets = { combined.Active } });
        var saved = storage.Load().BuilderPresets.Single().ForCatalog(book);
        Check(Make(saved).Template!.Preview == combined.Template!.Preview && !DemandGenerator.HasMissingValues(saved, Make(saved)), "Metric preset restore");
        mixed.Set("fasteners", "no");
        var off = Make(mixed);
        Check(off.Ready && off.Active.Get("metric-sizes") == "" && off.Active.Get("fastener-clean") == "" &&
            off.Template!.Contents.Count(e => !e.Numbered) == 2 && !off.Template.Preview.Contains("243") &&
            !off.Template.Preview.Contains(Alignment), "Disabled fasteners");
        mixed.Set("fasteners", "yes");
        mixed.Set("product", "part");
        mixed.Set("part", "turn");
        Check(Make(mixed).Active.Get("fasteners") == "" && Make(mixed).Template!.Contents.Single().Text == mark, "Metric filter on detail");

        var previous = InitialRules.Version6();
        var stock = LegacyExamples();
        var bolts = stock.Single(t => t.Contents.Any(e => e.Text.Contains("LOCTITE 243")));
        var copy = new DemandTemplate { Name = bolts.Name, Scope = bolts.Scope, Entries = bolts.Contents.Select(e =>
            e.WithText(e.Text.Replace("LOCTITE 243", "Locktite 243"))).ToArray() };
        ConnectionRules.RefreshStock(new[] { copy });
        Check(copy.Preview == bolts.Preview, "Bolt template brand update");
        previous.Rules.Single(r => r.Id == "mark").Text = "Моя маркировка.";
        var upgraded = FastenerRules.Upgrade(previous);
        var upgradedText = DemandGenerator.Generate(upgraded, saved).Template!.Preview;
        Check(upgradedText.Contains(MetricRows[2]) && upgradedText.EndsWith("Моя маркировка.") &&
            previous.Filters.All(f => f.Id != "fasteners"), "Upgrade lost admin edits");
        previous.Filters.Add(new DemandFilter { Name = "Крепежные соединения", Toggle = true, Values = DemandFilter.BooleanValues() });
        Check(ReferenceEquals(FastenerRules.Upgrade(previous), previous), "Replaced existing custom filter");
        Console.WriteLine("PASS: 127 metric subsets, both fastener kinds, separate grease instructions, locker, G and M, presets and v6 migration.");
    }
}
