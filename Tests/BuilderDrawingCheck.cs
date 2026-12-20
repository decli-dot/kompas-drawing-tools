using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using KompasDrawingTools;

internal static partial class Program
{
    // Produce clean examples when the geometry of an existing drawing would
    // overlap the test paragraphs. The ordinary copy/reopen checks run below.
    private static void CheckBlankDrawing(string scenario, ComDispatch? owner = null)
    {
        Check(scenario is "threads" or "inspection" or "fasteners" or "fasteners-g" or "cut-ra" or "cut-rz", "Unknown blank drawing check");
        int format = scenario is "threads" or "fasteners" or "cut-ra" ? 4 : 3;
        CheckBuilderDrawing(CreateSheetCopy(format, format == 4, owner), scenario, owner);
    }

    private static string CreateSheetCopy(int format, bool portrait, ComDispatch? owner = null)
    {
        var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "Kdt-" + Guid.NewGuid().ToString("N")));
        string file = Path.Combine(directory.FullName, "A" + format + ".cdw");
        using var app = owner?.Retain() ?? KompasDrawing.ConnectApplication();
        using var docs = app.RequireObject("Documents");
        using var previous = app.GetObject("ActiveDocument");
        using var doc = (ComDispatch?)docs.Call("Add", 1, false) ?? throw new InvalidOperationException("Cannot create a drawing.");
        try
        {
            using var sheets = doc.RequireObject("LayoutSheets");
            using var sheet = sheets.RequireObject("Item", 0);
            using var paper = sheet.RequireObject("Format");
            paper.Set("Format", format);
            paper.Set("FormatMultiplicity", 1);
            paper.Set("VerticalOrientation", portrait);
            Check((bool)sheet.Call("Update")!, "Format not applied");
            doc.Call("SaveAs", file);
        }
        finally
        {
            doc.Call("Close", 0);
            previous?.Set("Active", true);
        }
        return file;
    }

    private static void CheckSheetMatrix(ComDispatch? owner = null)
    {
        int[] shortSide = { 841, 594, 420, 297, 210 };
        int[] longSide = { 1189, 841, 594, 420, 297 };
        var shortText = DemandTemplate.FromEditor("Short", new[] { new DemandEntry("QA one.", 0, true) });
        var longText = DemandTemplate.FromEditor("Long", new[]
        {
            new DemandEntry("QA header", 0, false),
            new DemandEntry(string.Concat(Enumerable.Repeat("QA wrapped text for testing. ", 6)), 0, true),
            new DemandEntry("QA items:", 0, true), new DemandEntry("QA subitem.", 1, true)
        });
        for (int format = 4; format >= 0; format--)
        foreach (bool portrait in new[] { true, false })
        {
            var file = CreateSheetCopy(format, portrait, owner);
            int width = (portrait ? shortSide : longSide)[format];
            double lastTop = 70;
            foreach (var template in new[] { shortText, longText })
            {
                Console.WriteLine($"A{format}-{(portrait ? "P" : "L")} {template.Name}");
                VerifyDrawingCopy(file, template, false, false, (bounds, rows) =>
                {
                    Check(SheetRectangle.Close(bounds[0], width - 185) && SheetRectangle.Close(bounds[2], width - 10)
                        && bounds[3] > lastTop, "Unexpected horizontal placement or height");
                    if (template == longText)
                        Check(rows > template.Contents.Length, "Expected a multiline paragraph on this sheet");
                    lastTop = bounds[3];
                }, owner);
            }
        }
        Console.WriteLine("PASS: 20 saved and reopened drawings, A4 to A0, both orientations, short and wrapped text.");
    }

    // Optional integration check. Never open the supplied original for writing.
    private static void CheckBuilderDrawing(string source, string? scenario = null, ComDispatch? owner = null)
    {
        if (!File.Exists(source) || !Path.GetExtension(source).Equals(".cdw", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Pass a saved CDW to copy.");
        if (scenario != null && scenario.EndsWith(".settings.json", StringComparison.OrdinalIgnoreCase))
        {
            var settings = PortableFiles.ReadSettings(scenario);
            var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "KdtImport-" + Guid.NewGuid().ToString("N")));
            var storage = new PreferencesStore(Path.Combine(dir.FullName, "settings.json"));
            var local = new CatalogStore(Path.Combine(dir.FullName, "catalog.json"));
            try
            {
                using (var receiver = new MainForm(storage, local))
                    receiver.CommitProfile(new OrganizationProfile(), settings, null);
                using var reopened = new MainForm(storage, local);
                var selected = ReadDrawingOptions(reopened).Template ??
                    throw new InvalidOperationException("Select a ready variant before exporting settings.");
                Console.WriteLine("Imported variant: " + ReadyList(reopened).Text);
                VerifyDrawingCopy(source, selected, true, true, owner: owner);
            }
            finally { File.Delete(storage.FilePath); dir.Delete(); }
            return;
        }
        var book = InitialRules.Create();
        if (scenario is "cut-ra" or "cut-rz")
        {
            string parameter = scenario == "cut-ra" ? "Ra" : "Rz";
            string key = parameter.ToLowerInvariant();
            var series = Roughness.Values(parameter);
            foreach (var (suffix, value) in new[] { ("", key == "ra" ? "12,5" : "40"), ("-min", series.First()),
                ("-max", series.Last()), ("-fits", key == "ra" ? "6,3" : "80") })
            {
                var set = CutPreset(parameter, value);
                if (suffix == "-fits")
                {
                    set.Set("bch-mode", "fits");
                    set.Set("bch-fits", "m");
                    set.Set("bch-fit-form", "K");
                }
                var result = DemandGenerator.Generate(book, set);
                Check(result.Ready && result.Template!.Contents[2].Text.EndsWith("[[" + parameter + " " + value + "]]."),
                    "Wrong cut roughness in point 3");
                Console.WriteLine("Case: " + key + suffix);
                VerifyDrawingCopy(source, result.Template!, true, true, owner: owner);
            }
            return;
        }
        if (scenario is "fasteners" or "fasteners-g")
        {
            void VerifyFasteners(string name, BuilderPreset set, int number)
            {
                var result = DemandGenerator.Generate(book, set);
                var paragraphs = result.Template!.GetParagraphs().ToArray();
                Check(result.Ready && paragraphs.Count(r => r.Text == FastenerLock) == 1 &&
                    paragraphs.Count(r => r.Text == MetricIntro) == 1 &&
                    paragraphs[paragraphs.Length - 2].DisplayText == number + " " + Alignment &&
                    paragraphs.Last().DisplayText == (number + 1) + " Маркировать Ч.", "Wrong fastener list " + name);
                Console.WriteLine("Case: " + name);
                VerifyDrawingCopy(source, result.Template!, false, true, owner: owner);
            }
            if (scenario == "fasteners")
            {
                VerifyFasteners("stainless", Fasteners(true, false, "m24,m12,m6"), 4);
                VerifyFasteners("strong", Fasteners(false, true, "m16"), 4);
                VerifyFasteners("both", Fasteners(true, true, string.Join(",", MetricKeys)), 5);
            }
            else
            {
                var combined = Fasteners(true, true, "m8,m10,m20");
                combined.Set("thread", "yes");
                combined.Set("system", "water");
                combined.Set("torque", "yes");
                combined.Set("thread-sizes", "g1-4,g1-2");
                VerifyFasteners("combined", combined, 8);
            }
            return;
        }
        if (scenario == "threads" || scenario == "inspection")
        {
            if (scenario == "threads")
            {
                foreach (var (system, sizes) in new[] { ("water", "g2,g1-2,g1-8"), ("oil", "g1-1-2"),
                    ("water", string.Join(",", book.Filters.Single(f => f.Id == "thread-sizes").Values.Select(v => v.Id))) })
                {
                    var thread = new BuilderPreset();
                    thread.Set("product", "assembly");
                    thread.Set("thread", "yes");
                    thread.Set("system", system);
                    thread.Set("torque", "yes");
                    thread.Set("thread-sizes", sizes);
                    var result = DemandGenerator.Generate(book, thread);
                    int count = sizes.Split(',').Length;
                    Check(result.Ready && result.Template!.Contents.Count(e => !e.Numbered) == count &&
                        result.Template.Contents[1].Text.Contains(system == "water" ? "LOCTITE 577" : "ФУМ-2") &&
                        result.Template.Preview.EndsWith("4 Маркировать Ч."), "Unexpected torque rows");
                    Console.WriteLine("Case: " + system + "-" + count);
                    VerifyDrawingCopy(source, result.Template!, false, true, owner: owner);
                }
            }
            else
            {
                foreach (var (category, level) in new[] { ("", "B"), ("I", "C"), ("II", "D"), ("III", "B"), ("IV", "") })
                {
                    var weld = new BuilderPreset();
                    weld.Set("product", "assembly");
                    weld.Set("weld", "yes");
                    weld.Set("object", "pipe");
                    weld.Set("method", "zp");
                    weld.Set("steel", "carbon");
                    weld.Set("quality", level);
                    weld.Set("inspection", category == "" ? "vik" : "by-category");
                    weld.Set("category", category);
                    var result = DemandGenerator.Generate(book, weld);
                    Check(result.Ready && result.Template!.Contents.Count(e => e.Text == InspectionText) == 1 &&
                        result.Template.Contents.Count(e => e.Text.Contains("УЗК")) == (category.Length > 1 ? 1 : 0) &&
                        (level == "" ? !result.Template.Preview.Contains("5817") : result.Template.Preview.Contains("– " + level + " по ГОСТ ISO 5817-2025.")),
                        "Unexpected quality or inspection");
                    Console.WriteLine("Case: " + (category == "" ? "vik" : "cat-" + category));
                    VerifyDrawingCopy(source, result.Template!, false, true, owner: owner);
                }
            }
            return;
        }
        if (scenario is "weld-pipe" or "weld-structure" or "weld-vessel")
        {
            string obj = scenario.Substring(5);
            foreach (var method in obj == "pipe" ? new[] { "zn", "zp" } : new[] { "inp", "ip" })
            foreach (var steel in new[] { "stainless", "carbon", "mixed" })
            {
                var welding = new BuilderPreset { Name = obj + "-" + method + "-" + steel };
                welding.Set("product", "assembly");
                welding.Set("ref", "some");
                welding.Set("weld", "yes");
                welding.Set("object", obj);
                welding.Set("method", method);
                welding.Set("steel", steel);
                welding.Set("quality", "B");
                welding.Set("inspection", "vik");
                bool exceptions = (steel == "carbon") == (obj == "structure");
                welding.Set("other-standards", exceptions ? "yes" : "no");
                var result = DemandGenerator.Generate(book, welding);
                Check(result.Ready && result.Template!.Contents.Count(e => e.Text.Contains("кроме указанных особо")) ==
                    (exceptions ? 1 : 0), "Unexpected welding rule in " + welding.Name);
                Console.WriteLine("Case: " + welding.Name);
                VerifyDrawingCopy(source, result.Template!, false, true, owner: owner);
            }
            return;
        }
        var preset = PipeExample();
        bool part = scenario is "part-f" or "part-m" or "part-c" or "part-v";
        if (part)
        {
            string code = scenario!.Substring(5);
            preset = new BuilderPreset();
            preset.Set("product", "part");
            preset.Set("part", "turn");
            preset.Set("ref", code switch { "f" => "", "m" => "all", "c" => "one", _ => "some" });
            preset.Set("edges", "yes");
            preset.Set("tols", "yes");
            preset.Set("mode", "fits");
            preset.Set("fits", code);
            preset.Set("fit-form", "H");
        }
        else if (scenario == "weld-zp-II")
        {
            preset.Set("method", "zp");
            preset.Set("steel", "carbon");
            preset.Set("inspection", "by-category");
            preset.Set("category", "II");
        }
        else if (scenario != null)
        {
            bool fits = scenario == "fits";
            Check(fits || scenario == "classes", "Unknown check");
            preset.Set("ref", fits ? "one" : "all");
            preset.Set("mode", fits ? "fits" : "gost");
            preset.Set(fits ? "fits" : "class", fits ? "m" : "v");
            preset.Set(fits ? "fit-form" : "geometry", fits ? "K" : "L");
            preset.Set("bch-mode", fits ? "gost" : "fits");
            preset.Set(fits ? "bch-class" : "bch-fits", fits ? "f" : "c");
            preset.Set(fits ? "bch-geometry" : "bch-fit-form", fits ? "H" : "K");
            preset.Set("bch-cut", "no");
        }
        var expected = DemandGenerator.Generate(book, preset);
        Check(expected.Ready, string.Join(" ", expected.Errors));
        var rowsToCheck = expected.Template!.Contents;
        if (part)
        {
            int first = scenario == "part-f" ? 0 : 1;
            Check(rowsToCheck.Length == first + 3 && rowsToCheck[first].Text.StartsWith("Общие допуски по ГОСТ 30893.1-2002:") &&
                rowsToCheck[first+1].Text == EdgeSentence && rowsToCheck.Last().Text == "Маркировать Ч.", "Part order");
        }
        else if (scenario == "weld-zp-II")
            Check(rowsToCheck[4].Text.StartsWith("Сварные соединения по ГОСТ 16037-80. Способ сварки – ЗП.") &&
                rowsToCheck[4].Text.Contains("ER 70S-6") && rowsToCheck[4].Text.Contains("К18 (82 % Ar + 18 % CO₂)") &&
                rowsToCheck[7].Text == InspectionText && rowsToCheck[7].Level == 1 && rowsToCheck[8].Level == 1 && rowsToCheck[8].Text.StartsWith("10% - УЗК") &&
                rowsToCheck.Count(e => e.Text.Contains("ВИК")) == 1, "Expected category II, wire and K18");
        else
            Check(rowsToCheck[4].Text.Contains("Способ сварки – ЗН.") && rowsToCheck[4].Text.EndsWith("100 % Ar.") &&
                rowsToCheck[6].Text == InspectionText, "Expected argon and VIK");

        VerifyDrawingCopy(source, expected.Template!, part || scenario == "fits" || scenario == "classes", false, owner: owner);
    }

    private static void WithTestDrawing(ComDispatch docs, string file, Action<ComDispatch> inspect)
    {
        using var doc = (ComDispatch?)docs.Call("Open", file, true, false) ??
            throw new InvalidOperationException("Could not open the test CDW.");
        try
        {
            Check(doc.Get<string>("PathName") == file && doc.GetBool("Active"), "Refusing to touch a different file");
            inspect(doc);
        }
        finally { if (doc.Get<string>("PathName") == file) doc.Call("Close", 0); }
    }

    private static KompasDrawing FromTestCopy(ComDispatch doc)
    {
        object source = doc.RuntimeObject;
        try { return KompasDrawing.FromEventSource(source); }
        finally { Marshal.ReleaseComObject(source); }
    }

    private static void VerifyDrawingCopy(string source, DemandTemplate expected, bool showDimensions, bool export,
        Action<double[], int>? verifyFrame = null, ComDispatch? owner = null)
    {
        using var app = owner?.Retain() ?? KompasDrawing.ConnectApplication();
        using var docs = app.RequireObject("Documents");
        using var before = app.GetObject("ActiveDocument");
        string directory = Path.Combine(Path.GetTempPath(), "Kdt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, Path.GetFileName(source));
        File.Copy(source, file);
        File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
        Console.WriteLine("Test copy: " + file);

        double[]? beforeSave = null;
        try
        {
            WithTestDrawing(docs, file, doc =>
            {
                using var drawing = owner == null ? KompasDrawing.Connect(app) : FromTestCopy(doc);
                Check(drawing.PathName == file, "A different drawing is active");
                var report = drawing.Apply(new DrawingOptions { Template = expected });
                Check(report.Errors.Count == 0 && report.DemandFrame != null, string.Join(" ", report.Errors));
                beforeSave = report.DemandFrame!.Rectangle.Coordinates;
                Console.WriteLine("Verified before save L/B/R/T: " + string.Join(" / ", beforeSave));
                Check(doc.Get<string>("PathName") == file && doc.GetBool("Active"), "Save target changed");
                doc.Call("Save");
            });
            WithTestDrawing(docs, file, doc =>
            {
                var library = app.GetTypeLibrary();
                Guid drawingId, fontId;
                try
                {
                    drawingId = ComDispatch.FindInterface(library, "IDrawingDocument");
                    fontId = ComDispatch.FindInterface(library, "ITextFont");
                }
                finally { Marshal.ReleaseComObject(library); }
                using var drawing = doc.QueryInterface(drawingId);
                using var tt = drawing.RequireObject("TechnicalDemand");
                using var text = tt.RequireObject("Text");
                var paragraphs = expected.GetParagraphs().ToArray();
                var body = new StringBuilder();
                var indices = new StringBuilder();
                int symbols = 0;
                int paragraph = -1;
                int rows = text.GetInt("Count");
                for (int i = 0; i < rows; i++)
                {
                    using var line = text.RequireObject("TextLine", i);
                    for (int j = 0; j < line.GetInt("Count"); j++)
                    {
                        using var item = line.RequireObject("TextItem", j);
                        if (j == 0 && item.GetBool("NewLine"))
                        {
                            if (paragraph >= 0) Check(body.ToString() == paragraphs[paragraph].Text, "Text changed on reopen");
                            body.Clear();
                            paragraph++;
                            int numbering = line.GetInt("Numbering");
                            bool format = paragraphs[paragraph].Number == null ? numbering is 0 or 3 :
                                numbering == 1 && line.GetInt("Level") == paragraphs[paragraph].Level;
                            Check(format &&
                                SheetRectangle.Close(line.Get<double>("IndentedLine"), 12.5), "Native paragraph format changed");
                        }
                        int kind = item.GetInt("ItemType");
                        string value = item.Get<string>("Str");
                        Check(!value.Any(c => c >= '₀' && c <= '₉'), "An unsupported subscript glyph reached the drawing font");
                        foreach (char sign in value.Where(c => c is '–' or '—' or '′'))
                        {
                            using var font = item.QueryInterface(fontId);
                            Check(KompasTextRuns.SymbolFont(font.Get<string>("FontName"), sign.ToString()) == null,
                                "Drawing font lacks " + sign);
                        }
                        if (kind == 5)
                        {
                            Check(value.Length > 0 && value.All(c => c >= '0' && c <= '9') && !item.GetBool("NewLine"),
                                "Malformed lower component");
                            indices.Append(value);
                        }
                        int symbol = kind == 17 ? item.GetInt("Number") : 0;
                        if (kind == 17)
                        {
                            Check(symbol == 171 && !item.GetBool("NewLine"), "Wrong inline roughness sign");
                            symbols++;
                        }
                        Check(!value.Contains("[[") && !value.Contains("]]"), "Markup leaked to drawing");
                        body.Append(KompasTextRuns.Decode(kind, value, symbol));
                    }
                }
                Check(paragraph + 1 == paragraphs.Length && body.ToString() == paragraphs[paragraph].Text, "Paragraph count/text");
                var bounds = TechnicalDemandLayout.ReadBounds(tt);
                Check(TechnicalDemandLayout.SameBounds(beforeSave!, bounds), "Frame changed on reopen");
                Check(bounds.Length == 4 && SheetRectangle.Close(bounds[1], 70) && SheetRectangle.Close(bounds[2] - bounds[0], 175), "Frame");
                verifyFrame?.Invoke(bounds, rows);
                string digits = new string(paragraphs.SelectMany(p => p.Text).Where(c => c >= '₀' && c <= '₉')
                    .Select(c => (char)('0' + c - '₀')).ToArray());
                Check(indices.ToString() == digits, "Native subscript missing or different");
                Check(symbols == paragraphs.Count(p => p.Text.Contains("[[")), "Native roughness sign count");
                if (symbols > 0) Console.WriteLine("Native inline roughness sign 171: " + symbols);
                if (digits.Length > 0) Console.WriteLine("Native subscript digits: " + digits);
                if (export || digits.Length > 0)
                    doc.Call("SaveAs", Path.ChangeExtension(file, ".pdf"));
                var sample = showDimensions ? paragraphs.Take(4) :
                    paragraphs.Where(p => p.Text.Contains("Способ сварки") || p.Text.Contains("ВИК") || p.Text.Contains("УЗК") ||
                        p.Text.Contains("5817") || p.Text.StartsWith("- G ") || p.Text.StartsWith("Герметизацию") || p.Text.StartsWith("Маркировать") ||
                        p.Text.StartsWith("- М") || p.Text.Contains("крепежных") || p.Text == FastenerLock || p.Text == Alignment);
                Console.WriteLine(string.Join(Environment.NewLine, sample.Select(p => p.DisplayText)));
                Console.WriteLine($"PASS after reopening: {paragraph + 1} exact paragraphs, {rows} wrapped rows, native numbering, 12.5 mm indent. L/B/R/T: " +
                    string.Join(" / ", bounds));
            });
        }
        finally { before?.Set("Active", true); }
    }
}
