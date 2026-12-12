using System;
using System.IO;
using System.Linq;
using KompasDrawingTools;

internal static partial class Program
{
    private const string InspectionText = "Контроль 100% сварных соединений ВИК по ГОСТ Р ИСО 17637-2024.";
    private static void CheckWeldingRules(RuleBook book, CatalogData seed, string settings)
    {
        var set = new BuilderPreset();
        set.Set("product", "assembly");
        set.Set("weld", "yes");
        const string stainless = "ER 308LSi, ER 347Si, ER 309LSi, Weld T 308LSi, Weld T 347, Св-06Х19Н9Т, Св-04Х19Н19";
        const string carbon = "ER 70S-6, Св-08Г2С, SG2, Weld T W4Si1";
        const string mixed = "ER 309LSi";
        const string ar = "Защитный газ – 100 % Ar.";
        const string k2 = "Защитный газ: Смесь газов К2 (98 % Ar + 2 % CO₂).";
        const string k18 = "Защитный газ: Смесь газов К18 (82 % Ar + 18 % CO₂).";
        var cases = new[]
        {
            ("zn", "ЗН", "stainless", stainless, ar), ("zn", "ЗН", "carbon", stainless, ar), ("zn", "ЗН", "mixed", mixed, ar),
            ("zp", "ЗП", "stainless", stainless, k2), ("zp", "ЗП", "carbon", carbon, k18), ("zp", "ЗП", "mixed", mixed, k18),
            ("inp", "ИНп", "stainless", stainless, ar), ("inp", "ИНп", "carbon", stainless, ar), ("inp", "ИНп", "mixed", mixed, ar),
            ("ip", "ИП", "stainless", stainless, k2), ("ip", "ИП", "carbon", carbon, k18), ("ip", "ИП", "mixed", mixed, k18)
        };
        int valid = 0, blocked = 0;
        foreach (string obj in new[] { "pipe", "structure", "vessel" })
        foreach (var (method, code, steel, wire, gas) in cases)
        foreach (bool exceptions in new[] { true, false })
        {
            set.Set("object", obj);
            set.Set("method", method);
            set.Set("steel", steel);
            set.Set("other-standards", exceptions ? "yes" : "no");
            var result = DemandGenerator.Generate(book, set);
            if ((obj == "pipe") != (method == "zn" || method == "zp"))
            {
                Check(!result.Ready && result.Active.Get("method") == "" && !result.Preview(false).Contains("Способ сварки") &&
                    !result.Preview(false).Contains("проволока"), "Wrong process for " + obj + " / " + code);
                blocked++;
                continue;
            }
            Check(result.Ready, string.Join(" ", result.Errors));
            var rows = result.Template!.Contents;
            string expected = "Сварные соединения по ГОСТ " + (obj == "pipe" ? "16037-80" : "14771-76") +
                (exceptions ? ", кроме указанных особо" : "") + ". Способ сварки – " + code + ". Сварочная проволока (пруток): " +
                wire + " или аналог. " + gas;
            Check(rows.Length == 3 && rows[0].Text == expected &&
                rows[1].Text == "Неуказанные сварные соединения выполнить аналогично указанным." &&
                rows[2].Text == "Маркировать Ч.", $"Wrong welding text: {obj} / {method} / {steel}");
            valid++;
        }
        Check(valid == 36 && blocked == 36, "Weld coverage");
        set.Set("inspection", "vik");
        Check(DemandGenerator.Generate(book, set).Template!.Contents[2].Text ==
            InspectionText, "Visual inspection");
        set.Set("object", "pipe");
        set.Set("method", "zp");
        set.Set("inspection", "by-category");
        Check(!DemandGenerator.Generate(book, set).Ready, "Accepted inspection with no category");
        foreach (var (category, percent) in new[] { ("I", ""), ("II", "10"), ("III", "2"), ("IV", "1") })
        {
            set.Set("category", category);
            var result = DemandGenerator.Generate(book, set);
            var rows = result.Template!.Contents;
            Check(result.Ready && (category == "I" ? rows.Length == 4 && rows[2].Text == InspectionText :
                rows.Length == 6 && rows[2].Text == "Контроль сварных соединений:" &&
                rows[3].Level == 1 && rows[3].Text == InspectionText &&
                rows[4].Level == 1 && rows[4].Text.StartsWith(percent + "% - УЗК")), "Wrong inspection " + category);
        }
        set.Set("object", "structure");
        set.Set("method", "ip");
        var hidden = DemandGenerator.Generate(book, set);
        Check(hidden.Ready && hidden.Active.Get("inspection") == "" && hidden.Active.Get("category") == "" &&
            !hidden.Template!.Preview.Contains("Контроль") && DemandGenerator.HasMissingValues(set, hidden), "Stale pipe values");
        set.Set("object", "pipe");
        set.Set("method", "zp");
        set.Set("weld", "yes", 1);
        set.Set("object", "vessel", 1);
        set.Set("method", "inp", 1);
        set.Set("other-standards", "yes", 1);
        set.Set("steel", "stainless", 1);
        set.Set("inspection", "by-category", 1);
        set.Set("category", "II", 1);
        var two = DemandGenerator.Generate(book, set);
        Check(two.Ready && two.Active.Get("category") == "IV" && two.Active.Get("category", 1) == "" &&
            two.Template!.Contents.Count(r => r.Text.Contains("УЗК")) == 1 &&
            two.Template.Preview.Contains("14771-76, кроме указанных особо. Способ сварки – ИНп.") &&
            two.Template.Preview.Contains("16037-80. Способ сварки – ЗП."), "Cross-group option leaked");
        var missing = book.Copy();
        missing.Rules.RemoveAll(r => r.Id == "stainless-inp");
        var error = DemandGenerator.Generate(missing, set);
        Check(!error.Ready && error.Errors.Single().StartsWith("Сварка 2"), "Missing wire not identified by group");

        var legacy = InitialRules.Legacy();
        DimensionRules.Install(legacy);
        var original = PipeExample(legacy);
        original.Schema = 1; // The v3 catalog had a fixed Ra 12,5, with no parameter or value picks.
        var oldCatalog = seed.Copy();
        oldCatalog.Builder = legacy;
        oldCatalog.Version = 3;
        var store = new CatalogStore(Path.Combine(Path.GetDirectoryName(settings)!, "v3.json"));
        using var session = CatalogStore.Session.Create(store, oldCatalog, Guid.NewGuid().ToString("N"));
        var migrated = store.Read()!;
        var restored = original.ForCatalog(migrated.Rules);
        Check(migrated.Version == CatalogData.CurrentVersion && original.Get("vik") == "yes" && restored.Get("inspection") == "vik" &&
            migrated.Rules.Filters.Any(f => f.Id == "other-standards") &&
            DemandGenerator.Generate(migrated.Rules, restored).Template!.Preview ==
            DemandGenerator.Generate(book, PipeExample()).Template!.Preview, "v3 catalog / VIK migration");
        original.Set("category", "III");
        original.Set("vik", "no", 1);
        original.Set("category", "IV", 2);
        original.Set("vik", "no", 2);
        var converted = original.ForCatalog(migrated.Rules);
        Check(converted.Get("inspection") == "by-category" && converted.Get("category") == "III" &&
            converted.Get("inspection", 1) == "" && converted.Get("inspection", 2) == "by-category" &&
            converted.Get("category", 2) == "IV" && converted.Picks.All(p => p.Field != "vik"), "Category precedence");
        legacy.Rules.Single(r => r.Id == "stainless-zn").Text = "Своя смесь CO₂.";
        legacy.Rules.Single(r => r.Id == "vik").Text = "Контроль по проекту.";
        var custom = WeldingStandards.Upgrade(WeldingRules.Upgrade(legacy));
        var text = DemandGenerator.Generate(custom, PipeExample(custom)).Template!.Preview;
        Check(text.Contains("Своя смесь CO₂.") && text.Contains("Контроль по проекту."), "Overwritten administrator rules");
        var previous = InitialRules.Version4();
        var upgraded = WeldingStandards.Upgrade(previous);
        var oldSet = PipeExample(previous);
        oldSet.Set("steel", "low");
        var normalized = oldSet.ForCatalog(upgraded);
        Check(oldSet.Get("steel") == "low" && normalized.Get("steel") == "carbon" &&
            DemandGenerator.Generate(upgraded, normalized).Ready, "Old low-alloy steel selection");
        oldSet.Set("object", "structure");
        var incompatible = DemandGenerator.Generate(upgraded, oldSet.ForCatalog(upgraded));
        Check(!incompatible.Ready && incompatible.Active.Get("method") == "", "Old method silently reused for 14771");
        previous.Rules.Single(r => r.Id == "pipe").Text = "Условия предприятия.";
        Check(ReferenceEquals(WeldingStandards.Upgrade(previous), previous), "Replaced a custom standard");
        var invalid = book.Copy();
        var option = invalid.Filters.Single(f => f.Id == "inspection").Values.Last();
        option.When = new Condition { Field = "category", Value = "II" };
        Reject(invalid.Validate);
        invalid = book.Copy();
        var process = invalid.Filters.Single(f => f.Id == "method").Values.Single(v => v.Id == "inp");
        process.OrWhen = process.When;
        Reject(invalid.Validate);
        Console.WriteLine("PASS: 36 welding variants, 36 incompatible selections rejected, controls, repeat groups and v3/v4 migration.");
    }
}
