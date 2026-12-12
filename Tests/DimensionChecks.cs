using System;
using System.Linq;
using KompasDrawingTools;

internal static partial class Program
{
    private const string EdgeSentence = "Заусенцы не допускаются, острые кромки притупить скруглением с радиусом 0,5 – 1,0 мм.";

    private static void CheckEdgesAndIndices(RuleBook source)
    {
        foreach (string sample in new[] { "H14, h14, ±t₂/2.", "±t₁/2 и ±t₃/2", "СО₂", "₀₁₂₃₄₅₆₇₈₉", "* Ø12 ±0,1." })
        {
            var runs = KompasTextRuns.Encode(sample).ToArray();
            Check(string.Concat(runs.Select(r => KompasTextRuns.Decode(r.Type, r.Text))) == sample &&
                runs.All(r => !r.Text.Any(c => c >= '₀' && c <= '₉')), "Text run round trip: " + sample);
        }
        Check(KompasTextRuns.Encode("±t₂/2").SequenceEqual(new[] { (0, "±t"), (4, ""), (5, "2"), (6, ""), (0, "/2") }) &&
            KompasTextRuns.Decode(6, "/2.") == "/2.", "Unintended change in the denominator");
        Check(KompasTextRuns.Encode("0,5 – 1,0 мм.").Select(r => r.Text).SequenceEqual(new[] { "0,5 ", "–", " 1,0 мм." }) &&
            KompasTextRuns.SymbolFont("GOST type A", "–") == "GOST Type AU" &&
            KompasTextRuns.SymbolFont("GOST type B", "–") == "GOST Type BU" &&
            KompasTextRuns.SymbolFont("GOST type A", "′") == "Arial" &&
            KompasTextRuns.SymbolFont("Custom", "–") == null, "Font substitution changed other text");
        var parts = LegacyExamples().Where(t => t.Scope?.Product == ProductFilter.Part);
        Check(parts.All(t => t.Contents[2].Text == EdgeSentence), "Built-in edge text differs");
        var book = source.Copy();
        var part = new BuilderPreset();
        part.Set("product", "part");
        part.Set("part", "turn");
        part.Set("tols", "yes");
        part.Set("mode", "fits");
        part.Set("fits", "m");
        part.Set("fit-form", "H");
        var edge = book.Rules.Single(r => r.Id == "part-text");
        book.Rules.Remove(edge);
        book.Rules.Insert(0, edge);
        foreach (var reference in new[] { "", "one", "all", "some" })
        foreach (var flag in new[] { "yes", "no" })
        {
            part.Set("ref", reference);
            part.Set("edges", flag);
            var result = DemandGenerator.Generate(book, part);
            int pos = reference.Length > 0 ? 1 : 0;
            var rows = result.Template!.GetParagraphs().ToArray();
            Check(result.Ready && rows[pos].Number == (pos + 1).ToString() &&
                rows[pos].Text == "Общие допуски по ГОСТ 30893.1-2002: H14, h14, ±t₂/2. Общие допуски формы и расположения по ГОСТ 30893.2-2002-H." &&
                result.Origins[pos].Contains("Общие допуски изделия") && rows.Last().Text == "Маркировать Ч." &&
                rows.Length == pos + (flag == "yes" ? 3 : 2) && (flag == "no" || rows[pos+1].Text == EdgeSentence),
                "Wrong order of part requirements or edge filter");
            Check(result.Active.ForCatalog(book).Get("edges") == flag, "Saved edge selection");
        }

        // Simulate a 0.3.4 catalog and an existing saved part. The checkbox must
        // preserve the previous paragraph, including when upgrading a second time.
        var old = source.Copy();
        old.Filters.RemoveAll(f => f.Id == "edges");
        var rule = old.Rules.Single(r => r.Id == "part-text");
        rule.Text = "Заусенцы не допускаются, острые кромки притупить R0,5..1.";
        rule.Name = "Общие требования к деталям";
        rule.Conditions.Single().Field = "product";
        rule.Conditions.Single().Value = "part";
        old.Rules.Remove(rule);
        old.Rules.Insert(old.Rules.FindIndex(r => r.Id == "general"), rule);
        old.Validate();
        var custom = old.Copy();
        custom.Rules.Single(r => r.Id == "part-text").Text = "Требование предприятия.";
        DimensionRules.InstallEdgeFilter(custom);
        Check(custom.Rules.Single(r => r.Id == "part-text").Text == "Требование предприятия." &&
            !custom.Filters.Any(f => f.Id == "edges"), "Administrator rule replaced");
        DimensionRules.InstallEdgeFilter(old);
        DimensionRules.InstallEdgeFilter(old);
        old.Validate();
        part.Schema = 1;
        part.Set("edges", "");
        var restored = part.ForCatalog(old);
        var text = DemandGenerator.Generate(old, restored).Template!.Preview;
        Check(restored.Get("edges") == "yes" && part.Get("edges") == "" && text.Contains("2 Общие допуски") &&
            text.Contains("3 " + EdgeSentence), "Old part lost its edge requirement");
        Console.WriteLine("PASS: reference/tolerance order, edge filter, saved parts, native digit runs and ordinary denominator.");
    }

    private static void CheckDimensionRules(RuleBook book)
    {
        BuilderResult Make(BuilderPreset preset) => DemandGenerator.Generate(book, preset);
        var deviations = new[] { "H12, h12, ±t₁/2", "H14, h14, ±t₂/2", "H16, h16, ±t₃/2", "H17, h17, ±t₄/2" };
        void CheckLabels(string field, string codes, bool fits = false)
        {
            var choices = book.Filters.Single(f => f.Id == field).Values.Where(v => v.Id != "none").ToArray();
            string[] names = { "точный", "средний", "грубый", "очень грубый" };
            Check(choices.Length == codes.Length, "Unexpected classes in " + field);
            for (int i = 0; i < codes.Length; i++)
            {
                string output = fits ? deviations[i] : codes[i].ToString();
                Check(choices[i].Name == $"{output} ({names[i]})" && choices[i].Id == codes[i].ToString() &&
                    choices[i].Output == output, "Class label/output mismatch in " + field);
            }
        }
        foreach (string prefix in new[] { "", "bch-" })
        {
            CheckLabels(prefix + "class", "fmcv");
            CheckLabels(prefix + "fits", "fmcv", true);
        }
        foreach (string id in new[] { "geometry", "fit-form", "bch-geometry", "bch-fit-form" }) CheckLabels(id, "HKL");
        CheckLabels("weld-size", "ABCD");
        CheckLabels("weld-form", "EFGH");
        var earlier = book.Copy();
        var sizes = earlier.Filters.Single(f => f.Id == "class").Values;
        sizes[0].Name = "f · точный";
        sizes[1].Name = "Для своего производства";
        var fitsOptions = earlier.Filters.Single(f => f.Id == "bch-fits").Values;
        fitsOptions[1].Name = "H14, h14, ±t₂/2 · средний";
        var formOptions = earlier.Filters.Single(f => f.Id == "weld-form").Values;
        foreach (var v in formOptions.Take(4)) { v.Name = v.Id; v.Output = null; }
        formOptions[0].Name = "Обозначение администратора";
        formOptions[1].Output = "Своя запись";
        DimensionRules.LabelClasses(earlier);
        Check(sizes[0].Name == "f (точный)" && sizes[0].Output == "f" && sizes[1].Name == "Для своего производства" &&
            fitsOptions[1].Name == "H14, h14, ±t₂/2 (средний)" && fitsOptions[1].Output == deviations[1], "Old class labels");
        Check(formOptions[0].Name == "Обозначение администратора" && formOptions[1].Output == "Своя запись" &&
            formOptions[2].Name == "G (грубый)" && formOptions[3].Name == "H (очень грубый)" &&
            formOptions[4].Name == "Только размеры", "Class migration damaged custom captions or output");
        string Render(BuilderPreset preset)
        {
            var result = Make(preset);
            Check(result.Ready, string.Join(" ", result.Errors));
            return result.Template!.Preview;
        }
        var p = new BuilderPreset();
        p.Set("product", "assembly");
        Check(Render(p) == "1 Маркировать Ч.", "Unrequested reference or tolerance");
        foreach (var pair in new[] { ("some", "* Размеры для справок."), ("one", "* Размер для справок."), ("all", "Размеры для справок.") })
        {
            p.Set("ref", pair.Item1);
            Check(Render(p) == "1 " + pair.Item2 + Environment.NewLine + "2 Маркировать Ч.", "Reference option " + pair.Item1);
        }
        p.Set("ref", "");
        p.Set("tols", "yes");
        Check(!Make(p).Ready, "Empty tolerance group accepted");
        foreach (bool bch in new[] { false, true })
        {
            string prefix = bch ? "bch-" : "", extra = bch ? " деталей БЧ" : "";
            if (bch) p.Set("bch", "yes");
            foreach (bool shaft in new[] { false, true })
            {
                p.Set(prefix + "mode", shaft ? "fits" : "gost");
                string size = prefix + (shaft ? "fits" : "class");
                string form = prefix + (shaft ? "fit-form" : "geometry");
                Check(!Make(p).Ready, "Missing classes accepted");
                for (int i = 0; i < 4; i++)
                foreach (char geometry in "HKL")
                {
                    string code = "fmcv"[i].ToString();
                    p.Set(size, code);
                    p.Set(form, geometry.ToString());
                    var actual = Make(p);
                    string expected = shaft ?
                        $"Общие допуски{extra} по ГОСТ 30893.1-2002: {deviations[i]}. Общие допуски формы и расположения{extra} по ГОСТ 30893.2-2002-{geometry}." :
                        $"Общие допуски{extra} по ГОСТ 30893.2-2002-{code}{geometry}.";
                    Check(actual.Ready && actual.Template!.Contents.Length == 2 && actual.Template.Contents[0].Text == expected,
                        "Unexpected text for " + expected + " / " + actual.Template?.Preview);
                }
            }
            p.Set(prefix + "mode", "");
        }
        p.Set("mode", "gost");
        p.Set("class", "m");
        p.Set("geometry", "K");
        p.Set("bch-mode", "fits");
        p.Set("bch-fits", "f");
        p.Set("bch-fit-form", "L");
        Check(Render(p).Contains("-mK.") && Render(p).Contains("H12, h12, ±t₁/2.") && Render(p).Contains("-2002-L."), "Independent classes");
        p.Set("bch", "no");
        Check(!Render(p).Contains("БЧ") && Make(p).Active.Get("bch-fits") == "", "Hidden BCH values");
        p.Set("mode", "manual");
        p.Set("mm", "0.25");
        p.Set("minutes", "12,5");
        Check(Render(p).Contains("- ±0,25 мм, угловых размеров - ±12,5′.") && !Render(p).Contains("30893"), "Decimal formatting");
        foreach (var invalid in new[] { "0", "-2", "±5", "1,2.3", "1 мм", "1e5", "", "NaN", "30′" })
        {
            p.Set("minutes", invalid);
            Check(!Make(p).Ready && !Make(p).Preview(false).Contains("{{"), "Invalid numeric input: " + invalid);
        }
        p.Set("mode", "");
        p.Set("weld-tol", "yes");
        Check(!Make(p).Ready, "Missing weld class");
        foreach (var size in new[] { "A", "B", "C", "D" })
        foreach (var form in new[] { "E", "F", "G", "H", "none" })
        {
            p.Set("weld-size", size);
            p.Set("weld-form", form);
            string code = size + (form == "none" ? "" : form);
            Check(Render(p).StartsWith("1 Общие допуски сварных конструкций – " + code + " по ГОСТ Р ИСО 13920-2026."), "Welding " + code);
        }
        p.Set("tols", "no");
        Check(Render(p) == "1 Маркировать Ч." && Make(p).Active.Get("weld-size") == "", "Tolerance master switch");
        var old = InitialRules.Legacy();
        var upgraded = ConnectionRules.Upgrade(WeldingStandards.Upgrade(WeldingRules.Upgrade(DimensionRules.Upgrade(old))));
        upgraded = CutRoughnessRules.Upgrade(FastenerRules.Upgrade(upgraded));
        var previous = PipeExample(old);
        previous.Schema = 0;
        previous.Picks.RemoveAll(item => !old.Filters.Any(f => f.Id == item.Field));
        var adapted = previous.ForCatalog(upgraded);
        Check(adapted.Get("bch-ra") == "12,5" && DemandGenerator.Generate(upgraded, adapted).Template!.Preview == Render(PipeExample()),
            "Legacy preset migration");
        old.Rules.First(r => r.Id == "general").Text = "Мои допуски.";
        Check(ReferenceEquals(DimensionRules.Upgrade(old), old), "Custom text overwritten");
        var changed = book.Copy();
        var numeric = changed.Filters.Single(f => f.Id == "mm");
        string saved = TemplateFields.FromEditor(changed, "Размер {{"+numeric.Name+"}}");
        numeric.Name = "Новое название";
        Check(TemplateFields.ForEditor(changed, saved) == "Размер {{Новое название}}", "Substitution rename");
        changed.Filters.Remove(numeric);
        Reject(changed.Validate);
        Reject(() => TemplateFields.FromEditor(book, "{{Неизвестно}}"));
        Console.WriteLine("PASS: reference forms, 48 GOST 30893 variants, 20 weld classes, decimal input, dependencies, migration and editor references.");
    }
}
