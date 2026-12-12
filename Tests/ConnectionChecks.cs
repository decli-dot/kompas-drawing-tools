using System;
using System.IO;
using System.Linq;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckConnections(RuleBook book, string settings)
    {
        var sample = PipeExample();
        DemandTemplate OldPipe()
        {
            var pipe = LegacyExamples().Single(t => t.Scope?.IsPipe == true);
            pipe.Entries = pipe.Contents.Select(e => e.Text != InspectionText ? e :
                e.WithText(e.Level == 1 ? "100% - ВИК." : "Контроль 100% ВИК.")).ToArray();
            return pipe;
        }
        var standard = OldPipe();
        var edited = OldPipe();
        edited.Contents[0] = edited.Contents[0].WithText("Текст предприятия.");
        ConnectionRules.RefreshStock(new[] { standard, edited });
        Check(standard.Contents.Count(e => e.Text == InspectionText) == 2 &&
            edited.Contents.All(e => e.Text != InspectionText), "Built-in template upgrade changed administrator data");
        foreach (string level in new[] { "B", "C", "D", "" })
        {
            sample.Set("quality", level);
            var choice = DemandGenerator.Generate(book, sample);
            var points = choice.Template!.Contents.Where(r => r.Text.Contains("5817")).ToArray();
            Check(choice.Ready && (level == "" ? points.Length == 0 :
                points.Single().Text == "Уровень качества сварных соединений – " + level + " по ГОСТ ISO 5817-2025."),
                "Quality " + level);
        }

        const string seal = "Герметизацию трубных резьбовых соединений выполнять ";
        const string end = " Намотку уплотнительного материала выполнять равномерно по ходу резьбы, не менее чем на 3 витка от конца резьбы.";
        const string water = seal + "льном с уплотнительной пастой УН-25, ФУМ-лентой или анаэробным герметиком LOCTITE 577 или аналогом." + end;
        const string oil = seal + "фторопластовой лентой ФУМ-2 или аналогом." + end;
        const string intro = "Резьбовые соединения затягивать равномерно, без перекосов с моментами затяжки (при применении смазки - масло индустриальное И-20А):";
        var rows = new[] { "- G 1/8 - (8±1) Н*м", "- G 1/4 - (20±1) Н*м", "- G 3/8 - (30±1) Н*м",
            "- G 1/2 - (45±5) Н*м", "- G 3/4 - (90±10) Н*м", "- G 1 - (130±15) Н*м",
            "- G 1 1/4 - (200±20) Н*м", "- G 1 1/2 - (270±25) Н*м", "- G 2 - (450±40) Н*м" };
        var options = book.Filters.Single(f => f.Id == "thread-sizes");
        Check(options.Multiple && options.Required && options.Values.Count == rows.Length &&
            options.Values.Select(v => v.Name).SequenceEqual(rows.Select(r => r.Substring(2, r.IndexOf(" - ", StringComparison.Ordinal) - 2))), "Thread labels");
        var p = new BuilderPreset { Name = "Контроль затяжки G" };
        p.Set("product", "assembly");
        p.Set("thread", "yes");
        p.Set("system", "water");
        p.Set("torque", "yes");
        for (int mask = 0; mask < 512; mask++)
        {
            bool Selected(int index) => (mask & (1 << index)) != 0;
            var ids = options.Values.Where((_, i) => Selected(i)).Select(v => v.Id);
            p.Set("thread-sizes", string.Join(",", ids.Reverse()));
            p.Set("system", (mask & 1) == 1 ? "water" : "oil");
            var result = DemandGenerator.Generate(book, p);
            var items = result.Template!.Contents;
            Check(items[1].Text == ((mask & 1) == 1 ? water : oil), "Wrong sealing");
            if (mask == 0)
            {
                Check(!result.Ready && items.Length == 3 && result.Errors.Any(s => s.Contains(options.Name)), "Empty torque selection");
                continue;
            }
            Check(result.Ready && items[2].Numbered && items[2].Text == intro && result.Template.Preview.EndsWith("4 Маркировать Ч.") &&
                items.Skip(3).Take(items.Length - 4).All(r => !r.Numbered && r.Level == 1) &&
                items.Where(r => !r.Numbered).Select(r => r.Text).SequenceEqual(rows.Where((_, i) => Selected(i))) &&
                result.Active.Get("thread-sizes") == string.Join(",", ids), "Torque subset " + mask);
        }
        p.Set("thread-sizes", "g2,g1-8,g2,retired");
        var trimmed = DemandGenerator.Generate(book, p);
        Check(trimmed.Active.Get("thread-sizes") == "g1-8,g2" && DemandGenerator.HasMissingValues(p, trimmed), "Missing thread size");
        p.Set("torque", "no");
        var off = DemandGenerator.Generate(book, p);
        Check(off.Ready && off.Active.Get("thread-sizes") == "" && off.Template!.Contents.Length == 3, "Torque disabled");
        p.Set("torque", "yes");
        p.Set("thread-sizes", "g1-8,g2");
        p.Set("thread", "yes", 1);
        p.Set("system", "oil", 1);
        p.Set("torque", "yes", 1);
        p.Set("thread-sizes", "g1-2", 1);
        var two = DemandGenerator.Generate(book, p);
        Check(two.Ready && two.Template!.Contents.Count(e => e.Text.StartsWith("Резьбы перед")) == 1 &&
            two.Template.Contents.Count(e => e.Text == intro) == 2 &&
            two.Template.Contents.Any(r => r.Text == water) && two.Template.Contents.Any(r => r.Text == oil) &&
            two.Template.Contents.Where(r => !r.Numbered).Select(r => r.Text).SequenceEqual(new[] { rows[0], rows[8], rows[3] }),
            "Independent torque groups");
        var storage = new PreferencesStore(Path.Combine(Path.GetDirectoryName(settings)!, "thread-presets.json"));
        storage.Save(new Preferences { BuilderPresets = { two.Active } });
        var restored = storage.Load().BuilderPresets.Single().ForCatalog(book);
        Check(DemandGenerator.Generate(book, restored).Template!.Preview == two.Template!.Preview, "Lost thread preset");
        var old = InitialRules.Version5();
        var legacy = PipeExample(old);
        legacy.Set("quality", "no", 1);
        var updated = ConnectionRules.Upgrade(old);
        var normalized = legacy.ForCatalog(updated);
        Check(normalized.Get("quality") == "B" && normalized.Get("quality", 1) == "" && legacy.Get("quality") == "yes" &&
            DemandGenerator.Generate(updated, normalized).Template!.Preview == DemandGenerator.Generate(book, PipeExample()).Template!.Preview &&
            DemandGenerator.Generate(updated, restored).Template!.Preview == two.Template.Preview, "v5 catalog or preset upgrade");
        old.Rules.Single(r => r.Id == "quality").Text = "Мой уровень.";
        old.Rules.Single(r => r.Id == "thread-water").Text = "Моя система.";
        old.Rules.Single(r => r.Id == "vik").Text = "Мой контроль.";
        var custom = ConnectionRules.Upgrade(old);
        var preview = DemandGenerator.Generate(custom, legacy.ForCatalog(custom)).Template!.Preview;
        Check(preview.Contains("Мой уровень.") && preview.Contains("Моя система.") && preview.Contains("Мой контроль.") &&
            custom.Filters.Any(f => f.Id == "thread-sizes"), "Administrator text overwritten");
        Console.WriteLine("PASS: B/C/D, both sealing rules, 511 torque subsets, empty selection, repeats, presets and v5 migration.");
    }
}
