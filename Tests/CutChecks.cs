using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static BuilderPreset CutPreset(string parameter, string value)
    {
        var p = new BuilderPreset { Name = "Контур БЧ" };
        p.Set("product", "assembly");
        p.Set("ref", "some");
        p.Set("tols", "yes");
        p.Set("mode", "gost");
        p.Set("class", "m");
        p.Set("geometry", "K");
        p.Set("bch", "yes");
        p.Set("bch-cut", "yes");
        p.Set("bch-parameter", parameter);
        p.Set("bch-" + parameter.ToLowerInvariant(), value);
        return p;
    }

    private static void CheckCut(RuleBook book, string settings)
    {
        BuilderResult Make(BuilderPreset p) => DemandGenerator.Generate(book, p);
        Check(KompasTextRuns.Encode("Ra 12,5 и Rz 40.").Single() == (0, "Ra 12,5 и Rz 40."), "Plain text converted");
        Check(KompasTextRuns.Decode(17, "", 171) + KompasTextRuns.Decode(0, "Ra 12,5") +
            KompasTextRuns.Decode(18, ".") == "[[Ra 12,5]].", "Punctuation moved into roughness sign");
        Reject(() => KompasTextRuns.Decode(17, "", 172));
        var edited = book.Copy();
        var output = edited.Filters.Single(f => f.Id == "bch-ra").Values.Single(v => v.Id == "12,5");
        foreach (string invalid in new[] { "1600", "мкм" })
        {
            output.Output = invalid;
            var bad = DemandGenerator.Generate(edited, CutPreset("Ra", "12,5"));
            Check(!bad.Ready && !bad.Preview(false).Contains("[["), "Invalid symbol from edited catalog");
        }
        foreach (var (parameter, length, first, last) in new[] { ("Ra", 42, "0,008", "100"), ("Rz", 49, "0,025", "1600") })
        {
            string id = "bch-" + parameter.ToLowerInvariant();
            var options = book.Filters.Single(f => f.Id == id).Values;
            Check(options.Count == length && options.First().Name == first && options.Last().Name == last &&
                options.Select(v => v.Name).SequenceEqual(Roughness.Values(parameter)), "Wrong range for " + parameter);
            using (var dialog = new BuilderDialog(book, CutPreset(parameter, first)) { Opacity = 0, ShowInTaskbar = false })
            {
                dialog.Show();
                PressBuilder(dialog, "edit:bch:0", "open:bch-cut");
                var left = Descendants(dialog).OfType<TableLayoutPanel>().Single(f =>
                    f.AccessibleName == "Параметр шероховатости БЧ");
                var choices = left.Controls.OfType<CommandButton>().ToArray();
                var right = Descendants(dialog).OfType<InputField>().Single(f =>
                    Descendants(f).Any(c => c.AccessibleName == "Значение " + parameter + ", мкм · ГОСТ 2789-73"));
                Check(choices.Length == 2 && choices.All(b => b.AccessibleRole == AccessibleRole.RadioButton) &&
                    choices.Single(b => b.CurrentTab).Text == parameter && left.Parent is TableLayoutPanel row && right.Parent == row &&
                    row.GetControlFromPosition(0, 0)?.Text == "Параметр" &&
                    row.GetControlFromPosition(1, 0)?.Text == "Значение, мкм" &&
                    left.Top == right.Top && right.Left - left.Right == dialog.Dp(10) &&
                    left.Width < right.Width && left.Height == right.Height && Math.Abs(left.Height - dialog.Dp(32)) <= 1,
                    "Cut roughness must use the drawing form's two-column layout for " + parameter);
            }
            foreach (var option in options)
            {
                var result = Make(CutPreset(parameter, option.Id));
                string label = parameter + " " + option.Name;
                Check(result.Ready && result.Template!.GetParagraphs().ElementAt(2).DisplayText ==
                    "3 Шероховатость поверхности по контуру реза деталей БЧ – " + label + "." &&
                    !result.Preview(true).Contains("[[") && result.Template.Preview.EndsWith("4 Маркировать Ч."),
                    "Incorrect preview for " + label);
                var items = KompasTextRuns.Encode(result.Template!.Contents[2].Text).ToArray();
                Check(items.Skip(items.Length - 4).SequenceEqual(new[] { (17, ""), (0, label), (18, ""), (0, ".") }),
                    "Expected an editable symbol with an external full stop for " + label);
            }
            Check(!Make(CutPreset(parameter, "")).Ready && !Make(CutPreset(parameter, "11,7")).Ready, "Invalid value accepted");
        }
        var change = CutPreset("Ra", "12,5");
        change.Set("bch-parameter", "Rz");
        var missing = Make(change);
        Check(!missing.Ready && missing.Active.Get("bch-ra") == "" && !missing.Preview(false).Contains("12,5"), "Stale Ra");
        change.Set("bch-rz", "1600");
        var active = Make(change).Active;
        var store = new PreferencesStore(Path.Combine(Path.GetDirectoryName(settings)!, "cut-presets.json"));
        store.Save(new Preferences { BuilderPresets = { active } });
        var saved = store.Load().BuilderPresets.Single().ForCatalog(book);
        Check(Make(saved).Template!.MarkedPreview.Contains("[[Rz 1600]].") && saved.Get("bch-ra") == "", "Lost Rz");
        change.Set("bch-cut", "no");
        Check(Make(change).Ready && !Make(change).Template!.Preview.Contains("реза"), "Unchecked cut option");
        change.Set("bch-cut", "yes");
        change.Set("bch", "no");
        Check(Make(change).Active.Get("bch-parameter") == "" && !Make(change).Template!.Preview.Contains("БЧ"), "Disabled BCH");

        var old = InitialRules.Version7();
        var legacy = DemandGenerator.Generate(old, PipeExample(old)).Active;
        legacy.Schema = 2;
        old.Rules.Single(r => r.Id == "mark").Text = "Своя маркировка.";
        var updated = CutRoughnessRules.Upgrade(old);
        var migrated = legacy.ForCatalog(updated);
        var preview = DemandGenerator.Generate(updated, migrated).Template!.MarkedPreview;
        Check(preview.Contains("[[Ra 12,5]].") && preview.EndsWith("Своя маркировка.") &&
            legacy.Get("bch-parameter") == "" && migrated.Schema == BuilderPreset.CurrentSchema, "Old cut preset");
        old.Rules.Single(r => r.Id == "bch-edge").Text = "Мой контур.";
        Check(ReferenceEquals(old, CutRoughnessRules.Upgrade(old)), "Modified administrator rule replaced");
        Console.WriteLine("PASS: Ra and Rz, all 91 sizes, native sign, preset restore and v7 migration.");
    }
}
