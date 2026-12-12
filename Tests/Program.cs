using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Security.Cryptography;
using System.Windows.Forms;
using KompasDrawingTools;

internal static class Program
{
    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (UserInputException) { return; }
        throw new InvalidOperationException("Expected an access or revision error.");
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static void CheckWorkspace(MainForm form)
    {
        var workspace = Descendants(form).OfType<DrawingWorkspace>().Single();
        var content = workspace.Controls[0];
        var cards = content.Controls.Cast<Control>().ToArray();
        Check(cards.Length == 3, "Missing drawing sections");
        var stamp = cards[0];
        var roughness = cards[1];
        var demands = cards[2];

        form.ClientSize = new Size(form.Dp(1050), form.Dp(780));
        workspace.PerformLayout();
        Check(content.Width == workspace.ClientSize.Width && stamp.Bottom < roughness.Top &&
            stamp.Right < demands.Left && demands.Right == content.Width &&
            roughness.Bottom == demands.Bottom && demands.Bottom == content.Height,
            "The stamp, roughness and demands must fill two columns in the wide window");

        form.ClientSize = new Size(form.Dp(550), form.Dp(600));
        workspace.PerformLayout();
        Check(stamp.Bottom < roughness.Top && roughness.Bottom < demands.Top &&
            cards.All(card => card.Left == 0 && card.Width == content.Width && card.Height > 0) &&
            demands.Bottom == content.Height && workspace.DisplayRectangle.Height >= content.Height,
            "The narrow window must scroll through all three drawing sections");

        // A renamed WinForms override can still compile and create a handle but never receive a callback.
        const BindingFlags declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (var type in typeof(MainForm).Assembly.GetTypes().Where(t => typeof(Control).IsAssignableFrom(t)))
        foreach (var method in type.GetMethods(declared))
        {
            if (method.IsVirtual && (method.Attributes & MethodAttributes.NewSlot) == 0)
                Check(method.GetBaseDefinition().DeclaringType != type, "Lost WinForms override: " + type.Name + "." + method.Name);
        }
    }

    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var catalog = PreferencesStore.ReadBuiltInTemplates();
        Check(catalog.Count == 13 && catalog.All(t => t.Scope?.Valid == true), "Missing or unclassified built-in template");
        var pipe = catalog.Single(t => t.Scope?.IsPipe == true);
        foreach (string steel in ProductFilter.Steels)
        foreach (string category in ProductFilter.Categories)
        {
            var filter = new ProductFilter { Product = ProductFilter.Assembly, Type = ProductFilter.Permanent,
                Weld = ProductFilter.Pipe, Steel = steel, Category = category };
            var actual = DemandSelection.Build(pipe, filter)!;
            var lines = actual.Contents;
            Check(actual.GetParagraphs().Count() == lines.Length, "Broken paragraph hierarchy");
            Check(lines.All(e => e.Steel == null || e.Steel == steel), "Wrong steel");
            Check(lines.Count(e => e.Text.Contains("ВИК")) == 1, "Duplicate or missing visual inspection");
            var ultrasound = lines.Where(e => e.Text.Contains("УЗК")).ToArray();
            Check(category == "I" ? ultrasound.Length == 0 && lines.Any(e => e.Text == "Контроль 100% ВИК.") :
                ultrasound.Length == 1 && ultrasound[0].Category == category, "Wrong inspection category");
            Check(lines.Any(e => e.Level == 3) && lines.Any(e => e.Text.StartsWith("**")), "Lost depth or content");
        }
        var allParts = CompositeSelection.Available(catalog).ToList();
        Check(allParts.Count(c => c.Filter.Type == ProductFilter.Permanent) == 12, "Welding matrix");
        var combined = new FilterPreset { Filter = new ProductFilter { Product = ProductFilter.Assembly, Type = ProductFilter.Combined },
            Components = new List<CatalogComponent> { allParts.First(c => c.Filter.IsPipe), allParts.First(c => c.Filter.Type == ProductFilter.Detachable) } };
        var composite = CompositeSelection.Build(combined, catalog)!;
        Check(composite.Preview.Contains("Трубные резьбы") && composite.Preview.Contains("ВИК") &&
            composite.Contents.Count(e => e.Text == "*Размер для справок.") == 1, "Combined assembly");
        foreach (var type in ProductFilter.Parts)
        {
            var filter = new ProductFilter { Product = ProductFilter.Part, Type = type };
            Check(filter.AutoRa == (type == ProductFilter.Turning ? "6,3" : "12,5") &&
                catalog.Any(t => t.Scope!.Includes(filter)), "Part coverage: " + type);
        }
        Check(combined.Filter.AutoRa == null, "Assembly received an automatic Ra");
        var options = new DrawingOptions { Author = "А", CheckedBy = "Б", TechnicalControl = "", NormControl = "В", ApprovedBy = null };
        Check(options.StampFields().Select(f => f.Id).SequenceEqual(new[]{110,111,114}), "Optional stamp cells");
        string dir = Path.Combine(Path.GetTempPath(), "KompasDrawingTools-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string legacy = Path.Combine(dir, "settings.json");
            using (var form = new MainForm(new PreferencesStore(legacy), new CatalogStore(Path.Combine(dir, "catalog.json"))))
            {
                Check(form.Handle != IntPtr.Zero, "Main window handle");
                CheckWorkspace(form);
                var templates = Descendants(form).OfType<ComboBox>().Single(c => c.DisplayMember == "Name");
                var names = templates.Items.Cast<object>().Select(item => templates.GetItemText(item));
                Check(names.OrderBy(n => n).SequenceEqual(catalog.Select(t => t.Name).OrderBy(n => n)), "Template display names");
            }
            File.WriteAllText(legacy, "{\"Version\":4,\"Author\":\"Первый\",\"Company\":\"КБ\",\"Templates\":[{\"Name\":\"Свой\",\"Entries\":[{\"Text\":\"* Ø12 ±0,1\",\"Level\":0,\"Numbered\":true}]}]}");
            var prefs = new PreferencesStore(legacy).Load();
            var seed = CatalogData.FromLegacy(prefs);
            Check(prefs.RememberAuthor && prefs.RememberedDeveloper == "Первый" && seed.Templates[0].Contents[0].Text == "* Ø12 ±0,1", "Legacy migration");
            prefs.Presets.Add(combined); prefs.LastPreset = combined;
            new PreferencesStore(legacy).Save(prefs);
            Check(new PreferencesStore(legacy).Load().LastPreset?.Components?.Count == 2, "Remembered composite");
            string path = Path.Combine(dir, "catalog.json");
            var store = new CatalogStore(path);
            string password = Guid.NewGuid().ToString("N");
            using var first = CatalogStore.Session.Create(store, seed, password);
            Reject(() => CatalogStore.Session.Create(store, seed, "second"));
            Reject(() => CatalogStore.Session.Open(store, "incorrect"));
            using var second = CatalogStore.Session.Open(store, password);
            second.Save(seed.Templates, new List<string> { "Второй" });
            Reject(() => first.Save(seed.Templates, new List<string>()));
            Check(store.Read()!.Developers.Single() == "Второй" && !File.ReadAllText(path).Contains(password), "Admin data or credentials");
            second.SetUpdateFolder(dir);
            File.Copy(typeof(ReleaseUpdates).Assembly.Location, Path.Combine(dir, "KompasDrawingTools.exe"));
            var local = ReleaseUpdates.CheckAsync(store.Read()!.UpdateFolder, CancellationToken.None).GetAwaiter().GetResult();
            Check(!local.NewerThan(ReleaseUpdates.Installed) && local.NewerThan(new Version(0,1,5)), "Folder update source");
            byte[] exe = File.ReadAllBytes(typeof(ReleaseUpdates).Assembly.Location);
            using var sha = SHA256.Create();
            string digest = BitConverter.ToString(sha.ComputeHash(exe)).Replace("-", "").ToLowerInvariant();
            string fields = ",\"size\":" + exe.Length + ",\"sha256\":\"" + digest + "\"";
            foreach (var metadata in new[] { "{\"tag_name\":\"v1.0\",\"draft\":true" + fields + "}", "{\"tag_name\":\"v1.0\",\"prerelease\":true" + fields + "}", "{\"tag_name\":\"latest\"" + fields + "}", "{\"tag_name\":\"v1.0\"}", "{\"tag_name\":\"v1.0\",\"size\":8,\"sha256\":\"invalid\"}" })
            {
                try { using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(metadata)); ReleaseUpdates.Parse(bytes); }
                catch (InvalidDataException) { continue; }
                throw new InvalidOperationException("Invalid release was accepted.");
            }
            foreach (var tag in new[]{"v0.1.19","v0.2.0","v1.10.0"})
            {
                using var bytes = new MemoryStream(Encoding.UTF8.GetBytes("{\"tag_name\":\"" + tag + "\"" + fields + "}"));
                Check(ReleaseUpdates.Parse(bytes).NewerThan(new Version(0,2,0,0)) == (tag == "v1.10.0"), "Release comparison " + tag);
            }
            var published = new ReleaseUpdates.Release("v" + ReleaseUpdates.Installed.ToString(3), ReleaseUpdates.Installed, sha256: digest, size: exe.Length);
            string update = Path.Combine(dir, "download.exe");
            File.WriteAllText(update, "previous");
            byte[] corrupt = (byte[])exe.Clone();
            corrupt[0] ^= 1;
            try { ReleaseUpdates.SaveVerified(published, corrupt, update); throw new InvalidOperationException("Corrupt download accepted"); }
            catch (InvalidDataException) { Check(File.ReadAllText(update) == "previous", "Broken update replaced the existing file"); }
            var wrongVersion = new ReleaseUpdates.Release("v99.0.0", new Version(99,0,0,0), sha256: digest, size: exe.Length);
            try { ReleaseUpdates.SaveVerified(wrongVersion, exe, update); throw new InvalidOperationException("Wrong EXE version accepted"); }
            catch (InvalidDataException) { Check(File.ReadAllText(update) == "previous", "Version mismatch replaced the existing file"); }
            ReleaseUpdates.SaveVerified(published, exe, update);
            Check(File.ReadAllBytes(update).SequenceEqual(exe), "Single-EXE update differs from the published file");
            if (args.Contains("--published"))
            {
                var online = ReleaseUpdates.CheckAsync(null, CancellationToken.None).GetAwaiter().GetResult();
                Check(online.Version == ReleaseUpdates.Installed, "Channel version differs from the tested release");
                File.Delete(update);
                ReleaseUpdates.DownloadAsync(online, update, CancellationToken.None).GetAwaiter().GetResult();
                Check(File.ReadAllBytes(update).SequenceEqual(exe), "Published EXE differs from the tested release");
                Console.WriteLine("PASS: anonymous update check and download match the installed release.");
            }
        }
        finally { foreach (string file in Directory.GetFiles(dir)) File.Delete(file); Directory.Delete(dir); }
        Console.WriteLine("PASS: wide and narrow layouts, WinForms overrides, 13 template names, filters, paragraphs, pipeline categories and materials, compound assemblies, Ra, stamp roles, migration, access, concurrent edits, presets and update sources.");
    }
}
