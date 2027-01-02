using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Security.Cryptography;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private const string ExpectedProduct = "KOMPAS Engineering Tools";

    private static List<DemandTemplate> LegacyExamples()
    {
        using var stream = typeof(Program).Assembly.GetManifestResourceStream("LegacyTemplates.json")!;
        return (List<DemandTemplate>)new DataContractJsonSerializer(typeof(List<DemandTemplate>)).ReadObject(stream)!;
    }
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

    // UI fixtures use the same logical client sizes on a laptop and a HiDPI desktop.
    private static Form TestWindow(int width, int height)
    {
        var form = new Form { Opacity = 0, ShowInTaskbar = false };
        form.ClientSize = new Size(form.Dp(width), form.Dp(height));
        return form;
    }

    private static void CheckWorkspace(MainForm form)
    {
        form.Opacity = 0;
        form.ShowInTaskbar = false;
        form.Show();
        var file = System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(MainForm).Assembly.Location);
        Check(form.Text == ExpectedProduct + " · КОМПАС-3D v23" &&
            file.ProductName == ExpectedProduct && file.FileDescription == ExpectedProduct,
            "Product name in the window and Windows file properties");
        // Caption and About at 100% and 200%. Explorer picks its 256px frame from the native EXE resource.
        foreach (int side in new[] { 16, 32, 56, 112 })
        {
            using var frame = new Icon(form.Icon, side, side);
            Check(frame.Width == side && frame.Height == side, "Missing application icon size " + side);
        }
        Check(typeof(MainForm).Assembly.GetName().Name == "KompasDrawingTools" &&
            ReleaseUpdates.FileName == "KompasDrawingTools.exe" && ReleaseUpdates.Repository == "decli-dot/kompas-drawing-tools",
            "The 0.11.5 updater requires the original assembly, asset name and repository");
        var tabs = Descendants(form).OfType<TabControl>().Single();
        var drawing = tabs.TabPages[0];
        Check(tabs.SelectedTab == drawing && drawing.Text == "Заполнение чертежа", "Default drawing tab");
        var buttons = Descendants(drawing).OfType<CommandButton>().ToArray();
        foreach (string caption in new[] { "Обновить", "Профиль…", "Конструктор ТТ", "Шаблоны…", "Применить к чертежу" })
            Check(buttons.Any(b => b.Text == caption && b.Icon != Symbol.None), "Missing drawing command or icon " + caption);
        Check(!Descendants(form).OfType<Button>().Any(b => b.Name == "updates" || b.Text == "Проверить обновления"),
            "Update controls belong in About only");
        var workspace = Descendants(drawing).OfType<DrawingWorkspace>().Single();
        var content = workspace.Controls[0];
        var cards = content.Controls.Cast<Control>().ToArray();
        Check(cards.Length == 3, "Missing drawing sections");
        var stamp = cards[0];
        var roughness = cards[1];
        var demands = cards[2];

        using (var graphics = form.CreateGraphics())
            Check(Math.Abs(form.Dp(96) - graphics.DpiY) < 1, "Window and WinForms disagree about DPI");
        var area = Screen.FromControl(form).WorkingArea;
        Check(form.Width >= Math.Min(area.Width, form.Dp(1050)) && form.Width <= area.Width &&
              form.Height >= Math.Min(area.Height, form.Dp(780)) && form.Height <= area.Height,
            "Initial window must scale once and fit the working area");
        var stampRows = ((TableLayoutPanel)stamp.Controls[0]).GetRowHeights();
        Check(Math.Abs(stampRows[1] - form.Dp(26)) <= 1 && stampRows[1] >= form.Font.Height &&
              Math.Abs(stampRows[2] - form.Dp(32)) <= 1, "Clipped stamp label or input at current DPI");
        foreach (var toggle in Descendants(drawing).OfType<OptionCheck>().Where(c => c.Text.Length == 0))
            Check(toggle.Width >= form.Dp(42), "Cropped switch at current DPI");
        foreach (var button in Descendants(drawing).OfType<CommandButton>().Where(b => b.Visible))
            Check(Math.Abs(button.Height - form.Dp(34)) <= 1 && button.Parent!.ClientRectangle.Contains(button.Bounds),
                "Drawing action clipped or scaled twice: " + button.Text);
        foreach (int dpi in new[] { 96, 120, 144, 168, 192, 240 })
            Check(DisplayScale.Pixels(32,dpi) == dpi / 3 && DisplayScale.Pixels(48,dpi) == dpi / 2,
                "Incorrect logical layout units at " + dpi + " DPI");
        Console.WriteLine($"PASS: startup size, stamp, inputs, toggles and command bounds at {form.Dp(96)} DPI.");

        form.ClientSize = new Size(form.Dp(1050), form.Dp(780));
        workspace.PerformLayout();
        Check(content.Width == workspace.ClientSize.Width && stamp.Bottom < roughness.Top &&
            stamp.Right < demands.Left && demands.Right == content.Width &&
            roughness.Bottom <= demands.Bottom && roughness.Height <= form.Dp(268) && demands.Bottom == content.Height,
            "The stamp, roughness and demands must fill two columns in the wide window");

        var signatures = Descendants(stamp).OfType<SignatureFields>().Single();
        void CheckSignatures()
        {
            var fields = signatures.Controls.OfType<InputField>().ToArray();
            Check(fields.Length == 4 && fields.All(field => field.Visible &&
                signatures.ClientRectangle.Contains(field.Bounds) && field.Height == form.Dp(32) &&
                !fields.Any(other => other != field && other.Bounds.IntersectsWith(field.Bounds))),
                "All four signatures must be accessible in the stamp without opening another window");
        }
        CheckSignatures();
        form.ClientSize = new Size(form.Dp(885), form.Dp(580));
        workspace.PerformLayout();
        CheckSignatures();
        Check(Descendants(stamp).OfType<CommandButton>().All(b => b.Width >= b.GetPreferredSize(Size.Empty).Width &&
            b.Parent!.ClientRectangle.Contains(b.Bounds)), "Stamp commands clipped with four signatures");

        form.ClientSize = new Size(form.Dp(550), form.Dp(600));
        workspace.PerformLayout();
        CheckSignatures();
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
        using var dpiConfig = DisplayScale.ConfigureWinForms();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length == 1 && args[0] == "--builder-dialog")
        {
            try
            {
                CheckBuilderDraft();
                CheckBuilderDialog(f =>
                {
                    f.Opacity = 0;
                    f.ShowInTaskbar = false;
                    f.Show();
                    Application.DoEvents();
                }, (_, _) => { });
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
            return;
        }
        if (args.Length == 1 && args[0] is "--reports" or "--ticket-sync" or "--reports-ui" or "--startup-checks")
        {
            string prefix = args[0] == "--reports-ui" ? "KdtReportsUI-" : "KdtReports-";
            string temp = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            TicketStore.Current = new TicketStore(temp);
            try
            {
                if (args[0] == "--startup-checks")
                {
                    try { CheckGitHubUpdates(temp); }
                    catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode=1; }
                    return;
                }
                if (args[0] == "--reports-ui")
                {
                    // Real transport, explicit user click only. Keep test tickets out of the user's history.
                    Console.WriteLine("Isolated history: " + temp);
                    using (var issue = new IssueDialog(SupportPage.Drawing) { ShowInTaskbar = true })
                        issue.ShowDialog();
                    using var updates = new UpdateSession();
                    using var dialog = new TicketDialog(SupportPage.Drawing, null, updates) { ShowInTaskbar = true };
                    dialog.ShowDialog();
                    return;
                }
                if (args[0] == "--ticket-sync")
                {
                    try { CheckLiveTicket(); }
                    catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
                    return;
                }
                CheckTicketHistory(temp);
                CheckSupportFlow();
                CheckPreviousAnalysis();
                CheckSupportAndTemplates();
                CheckReportAttachments(temp);
                CheckSupportTransfer(temp);
            }
            finally
            {
                foreach (string file in Directory.GetFiles(temp)) File.Delete(file);
                Directory.Delete(temp);
            }
            return;
        }
        if (args.Length == 1 && args[0]=="--startup-endurance")
        {
            // Local temporary fixtures only. Never start or replace the installed program.
            try { CheckProfileFlow(realDelay:true); }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode=1; }
            return;
        }
        if (args.Length == 2 && args[0]=="--manufacturing-cad")
        {
            try { CheckManufacturingCad(Path.GetFullPath(args[1])); }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode=1; }
            return;
        }
        if (args.Length == 2 && args[0] is "--package-cad" or "--package-exclusions")
        {
            try { CheckPackageCad(Path.GetFullPath(args[1]), args[0] == "--package-exclusions"); }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
            return;
        }
        if (args.Length == 1 && args[0] == "--package-preview")
        {
            CheckPackageWindow(null);
            return;
        }
        if (args.Length == 2 && args[0] == "--package-ui")
        {
            CheckPackageWindow(Path.GetFullPath(args[1]));
            return;
        }
        if (args.Length == 3 && args[0] == "--assembly-cad")
        {
            CheckAssemblyCad(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
            return;
        }
        if (args.Length == 4 && args[0] == "--assembly-cad" && args[3] is "--round-pipe" or "--dimensions" or "--production" or "--cutouts" or "--sheet-dxf" or "--layout-preview" or "--layout-edit" or "--layout-reopen" or "--layout-autosave" or "--layout-recover")
        {
            CheckAssemblyPreviewCad(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]), args[3]);
            return;
        }
        if (args.Length == 1 && args[0] is "--release-cad" or "--release-cad-private")
        {
            static void CheckReleaseDrawings(ComDispatch? owner = null)
            {
                string a4 = CreateSheetCopy(4, true, owner);
                string a3 = CreateSheetCopy(3, false, owner);
                CheckDrawingConsistencyCopy(a4, owner);
                CheckSheetMatrix(owner);
                CheckEditedDemand(owner);
                foreach (string scenario in new[] { "cut-ra", "cut-rz", "fasteners", "fasteners-g", "threads", "inspection" })
                    CheckBlankDrawing(scenario, owner);
                CheckBuilderDrawing(a4, "part-m", owner);
                CheckBuilderDrawing(a3, "weld-zp-II", owner);
                Console.WriteLine("PASS: release drawing checks.");
            }
            if (args[0] == "--release-cad-private")
            {
                try { CheckPrivateCad((_, app) => CheckReleaseDrawings(app)); }
                catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
            }
            else CheckReleaseDrawings();
            return;
        }
        if (args.Length == 1 && args[0] is "--edited-demand" or "--edited-demand-private" or "--sheet-matrix-private")
        {
            try
            {
                if (args[0] == "--sheet-matrix-private") CheckPrivateCad((_, app) => CheckSheetMatrix(app));
                else if (args[0] == "--edited-demand-private") CheckPrivateCad((_, app) => CheckEditedDemand(app));
                else CheckEditedDemand();
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
            return;
        }
        if (args.Length == 1 && args[0] == "--sheet-matrix")
        {
            CheckSheetMatrix();
            return;
        }
        if (args.Length == 2 && args[0] == "--consistency-cdw")
        {
            CheckDrawingConsistencyCopy(args[1]);
            return;
        }
        if ((args.Length == 2 || args.Length == 3) && args[0] == "--check-profile")
        {
            CheckProfileCopy(args[1], args.Length == 3 ? args[2] : null);
            return;
        }
        if (args.Length == 2 && args[0] == "--builder-blank")
        {
            CheckBlankDrawing(args[1]);
            return;
        }
        if ((args.Length == 2 || args.Length == 3) && args[0] == "--builder-cdw")
        {
            CheckBuilderDrawing(args[1], args.Length == 3 ? args[2] : null);
            return;
        }
        if (args.Length != 0 && !(args.Length == 2 && args[0] == "--builder-ui"))
            throw new ArgumentException("Unknown checks command or missing argument.");
        var catalog = LegacyExamples();
        Check(catalog.All(LegacyTemplates.IsStock), "Unrecognized stock template");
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
            Check(lines.Any(e => e.Text == InspectionText), "Wrong VIK standard in built-in template");
            Check(category == "I" ? ultrasound.Length == 0 :
                ultrasound.Length == 1 && ultrasound[0].Category == category, "Wrong inspection category");
            Check(lines.Any(e => e.Level == 3) && lines.Any(e => e.Text.StartsWith("**")), "Lost depth or content");
        }
        var allParts = CompositeSelection.Available(catalog).ToList();
        Check(allParts.Count(c => c.Filter.Type == ProductFilter.Permanent) == 18, "Welding matrix including mixed steel");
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
        TicketStore.Current = new TicketStore(dir);
        try
        {
            CheckPackageSafety();
            CheckDrawingFlow();
            CheckProfileFlow();
            CheckLayoutFlow();
            CheckVisualFlow();
            CheckCadQueues();
            CheckSessionShutdown();
            CheckBodyIdentity();
            CheckSheetKeys();
            CheckExportContinuity(dir);
            CheckExportOwnership(dir);
            CheckMaterialAccounting();
            CheckUiRevision(dir);
            CheckAssemblyModel(dir);
            CheckDesignations(dir);
            CheckSupportAndTemplates();
            CheckTicketHistory(dir);
            CheckSupportFlow();
            CheckPreviousAnalysis();
            CheckReportAttachments(dir);
            CheckSupportTransfer(dir);
            CheckDrawingConsistency();
            CheckInteractions(dir);
            CheckReleaseRegressions();
            string legacy = Path.Combine(dir, "settings.json");
            using (var form = new MainForm(new PreferencesStore(legacy), new CatalogStore(Path.Combine(dir, "catalog.json"))))
            {
                Check(form.Handle != IntPtr.Zero, "Main window handle");
                CheckWorkspace(form);
                var templates = Descendants(form).OfType<ComboBox>().Single(c => c.DisplayMember == "Name");
                var names = templates.Items.Cast<object>().Select(item => templates.GetItemText(item));
                Check(!names.Any() && !templates.Enabled, "New installation must have no ready variants");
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
            Reject(() => CatalogStore.Session.Create(store, seed, Guid.NewGuid().ToString("N")));
            Reject(() => CatalogStore.Session.Open(store, "incorrect"));
            using var second = CatalogStore.Session.Open(store, password);
            second.Save(seed.Templates, new List<string> { "Второй" });
            Reject(() => first.Save(seed.Templates, new List<string>()));
            Check(store.Read()!.Developers.Single() == "Второй" && !File.ReadAllText(path).Contains(password), "Admin data or credentials");
            second.SetUpdateFolder(dir);
            CheckTransfer(dir);
            CheckBuilder(second, store, prefs, legacy, first, args);
            CheckLocalUpdates(store.Read()!.UpdateFolder!);
            CheckGitHubUpdates(dir);
            CheckPasswordChange(dir);
        }
        finally
        {
            foreach (string file in Directory.GetFiles(dir)) File.Delete(file);
            // Windows can propagate the read-only flag from a redirected TEMP.
            // Only clear it on this run's private, empty test directory.
            var scratch = new DirectoryInfo(dir);
            if ((scratch.Attributes & FileAttributes.ReadOnly) != 0)
                scratch.Attributes &= ~FileAttributes.ReadOnly;
            scratch.Delete();
        }
        Console.WriteLine("PASS: empty installation, drawing tab, wide and narrow layouts, WinForms overrides, legacy templates, filters, paragraphs, pipeline categories and materials, compound assemblies, Ra, stamp roles, migration, access, concurrent edits, presets and update sources.");
    }
}
