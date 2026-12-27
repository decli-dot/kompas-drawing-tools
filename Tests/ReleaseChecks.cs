using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckReleaseRegressions()
    {
        // A redirected Windows TEMP can already exceed 120 characters. Do not
        // nest backup folders below the main suite's long per-run directory.
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));
        try
        {
            CheckRuleOutput();
            CheckCatalogUpgrades();
            CheckCatalogAvailability(dir.FullName);
            CheckPreferenceRecovery(dir.FullName);
            CheckProfileState(dir.FullName);
            CheckLargeCatalog(dir.FullName);
            Check(!DrawingDiagnostics.Failure("COM", new IOException("Private path")).Contains("Private"),
                "Sensitive exception text reached diagnostics");
            Console.WriteLine("PASS: required output, mixed steel, symbols, recovery, profile snapshots, selection and stale forms.");
        }
        finally { dir.Delete(true); }
    }

    private static void CheckCatalogAvailability(string folder)
    {
        var profile = Path.Combine(folder, "fresh");
        var settings = new PreferencesStore(Path.Combine(profile, "settings.json"));
        var optional = new CatalogStore(Path.Combine(folder, "absent-catalog.json"));
        Check(settings.Load(optional).Templates.Count == 0 && settings.ReadCatalog(optional) == null &&
            !Directory.Exists(profile), "A first launch must not require a personal folder or a shared catalog");
        var unavailable = new CatalogStore(Path.Combine(folder, "offline", "catalog.json"));
        try
        {
            settings.ReadCatalog(unavailable);
            throw new InvalidOperationException("An unavailable folder silently enabled personal rules");
        }
        catch (DirectoryNotFoundException ex)
        {
            Check(ex.Message.Contains("Обновить") && !ex.Message.Contains(folder),
                "Give recovery guidance without exposing a local path");
        }
        Directory.CreateDirectory(profile);
        settings.MarkManaged();
        Reject(() => settings.ReadCatalog(optional));
        Console.WriteLine("PASS: first launch, absent optional catalog and unavailable managed catalog");
    }

    private static void CheckCatalogUpgrades()
    {
        for (int version = 1; version <= CatalogData.CurrentVersion; version++)
        foreach (var mode in new[] { "stock", "custom", "deleted", "extra" })
        {
            RuleBook? book = version switch
            {
                1 => null, 2 or 3 => InitialRules.Legacy(), 4 => InitialRules.Version4(),
                5 => InitialRules.Version5(), 6 => InitialRules.Version6(), 7 => InitialRules.Version7(),
                _ => InitialRules.Create()
            };
            if (version == 3) DimensionRules.Install(book!);
            var entry = new DemandEntry("Сохранённый текст.", 0, true);
            var data = new CatalogData { Version = version, Builder = book,
                Templates = { DemandTemplate.FromEditor("Свой", new[] { entry }) } };
            if (book != null)
            {
                var mark = book.Rules.Single(r => r.Id == "mark");
                if (mode == "custom") mark.Text = "Свой текст.";
                if (mode == "deleted") book.Rules.Remove(mark);
                if (mode == "extra") book.Rules.Add(new DemandRule { Id = "local", Name = "Локальное", Text = "Свой текст." });
                book.Validate();
            }
            var report = CatalogMigration.Upgrade(data);
            Check(data.Templates.Single().Contents[0].Text == entry.Text && (version == 8 || report.Count > 0),
                "Migration report or local template missing");
            if (book == null) continue;
            var rules = data.Rules.Rules;
            if (mode == "custom") Check(rules.Single(r => r.Id == "mark").Text == "Свой текст.", "Edited rule lost");
            if (mode == "deleted") Check(rules.All(r => r.Id != "mark"), "Deleted rule returned");
            if (mode == "extra") Check(rules.Any(r => r.Id == "local"), "Personal rule lost");
            var upgraded = data.Rules.Copy();
            Check(CatalogMigration.Upgrade(data).Count == 0 && PortableFiles.Equal(upgraded, data.Rules),
                "Repeated catalog migration changed the result");
        }
    }

    private static void CheckRuleOutput()
    {
        var template = DemandTemplate.FromEditor("Mixed", new[] { new DemandEntry("Общее.", 0, true),
            new DemandEntry("Особое.", 0, true) { Steel = ProductFilter.Mixed } });
        template.Scope = new ProductFilter { Product = ProductFilter.Assembly,
            Type = ProductFilter.Permanent, Weld = ProductFilter.Vessel };
        var catalog = new List<DemandTemplate> { template };
        CatalogData.ValidateTemplates(catalog);
        var mixed = CompositeSelection.Available(catalog).Single(c => c.Filter.Steel == ProductFilter.Mixed);
        Check(mixed.Filter.Valid && DemandSelection.Build(template, mixed.Filter)!.Contents.Length == 2, "Mixed selection inaccessible");
        foreach (var bad in new[] { "[[Ra 9999]]", "[[Rz 0,001]]", "[[Ra 1.25]]" })
            Reject(() => DemandTemplate.FromEditor("invalid", new[] { new DemandEntry(bad, 0, true) }));
        Check(DemandTemplate.FromEditor("ok", new[] { new DemandEntry("[[Ra 12,5]]", 0, true) })
            .Preview.Contains("Ra 12,5"), "Valid symbol rejected");

        var book = new RuleBook
        {
            Filters = { new DemandFilter { Id = "size", Name = "Размер", Multiple = true,
                Values = { new FilterValue { Id = "m", Name = "М" } } } },
            Rules = {
                new DemandRule { Id = "intro", Name = "Группа", Text = "Проверить:", Slot = "Контроль" },
                new DemandRule { Id = "row", Name = "Строка", Action = RuleAction.ListItem, Text = "- {{size}}", Parent = "intro" },
                new DemandRule { Id = "check", Name = "Проверка", Action = RuleAction.Require, Text = "Пропущен контроль", Slot = "Контроль" },
                new DemandRule { Id = "base", Name = "Общее", Text = "Оставить." }
            }
        };
        book.Validate();
        var selection = new BuilderPreset();
        var empty = DemandGenerator.Generate(book, selection);
        Check(!empty.Ready && empty.Errors.Contains("Пропущен контроль"), "Suppressed rule fulfilled a required variant");
        selection.Set("size", "m");
        var ready = DemandGenerator.Generate(book, selection);
        Check(ready.Ready && ready.Template!.Contents.Length == 3, "Valid required variant");
    }

    private static void CheckPreferenceRecovery(string dir)
    {
        int calls = 0;
        PreferencesStore.RetryReplacement(attempt =>
        {
            calls++;
            if (attempt == 0) throw new IOException("ERROR_UNABLE_TO_REMOVE_REPLACED", unchecked((int)0x80070497));
        });
        Check(calls == 2, "Windows error 1175 must retry a settings replacement");
        calls = 0;
        try
        {
            PreferencesStore.RetryReplacement(_ =>
            {
                calls++;
                throw new IOException("Disk full", unchecked((int)0x80070070));
            });
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) == 112) { }
        Check(calls == 1, "A permanent error must not be retried");

        var store = new PreferencesStore(Path.Combine(dir, "sync.json"));
        var first = store.Load();
        var stale = store.Load();
        first.Company = "Saved";
        store.Save(first);
        Reject(() => store.Save(stale));
        var edit = store.Load();
        edit.Company = "After lock";
        using (File.OpenRead(store.FilePath))
        {
            bool failed = false;
            try { store.Save(edit); }
            catch (IOException ex) when (ex.InnerException is IOException) { failed = true; }
            Check(failed && store.Load().Company == "Saved" && !File.Exists(store.FilePath + ".tmp"),
                "Persistent lock must preserve the last complete preferences and remove only the temporary file");
        }
        using (var reader = File.OpenRead(store.FilePath))
        {
            var unlock = new System.Threading.Thread(() => { System.Threading.Thread.Sleep(60); reader.Dispose(); });
            unlock.Start();
            try { store.Save(edit); }
            finally { unlock.Join(); }
        }
        Check(store.Load().Company == "After lock", "Temporary reader should not prevent saving preferences");
        var a = store.Load();
        var b = store.Load();
        a.Company = "New";
        store.Save(a);
        Reject(() => store.Save(b));
        var backup = ProfileBackups.Create(store, null, new OrganizationProfile { Company = "Incoming" }, false)!;
        Check(PortableFiles.ReadProfile(Path.Combine(backup, PortableFiles.ProfileName)).Company == "New", "Backup used unsaved controls");
        for (int n = 0; n < ProfileBackups.Retain; n++)
            ProfileBackups.Create(store, null, new OrganizationProfile(), false);
        Check(ProfileBackups.Prune(store) && Directory.GetDirectories(Path.Combine(dir, "Backups")).Length == ProfileBackups.Retain,
            "Backup retention");
        string settingsOnly = ProfileBackups.Create(store, null, new OrganizationProfile { Company = "New" }, true)!;
        Check(!File.Exists(Path.Combine(settingsOnly, PortableFiles.ProfileName)), "Unnecessary personal data in settings backup");
        var source = new CatalogStore(Path.Combine(dir, "shared.json"));
        using var admin = CatalogStore.Session.Create(source, new CatalogData(), Guid.NewGuid().ToString("N"));
        string journal = store.FilePath + ".pending";
        // Capture actual bytes on each side of the shared commit and replay a lost process.
        byte[] intent = Array.Empty<byte>();
        var next = store.Load();
        next.Company = "Prepared";
        Reject(() => store.SaveWithCatalog(next, source, admin.Data.Revision, _ =>
        {
            intent = File.ReadAllBytes(journal);
            throw new UserInputException("Interrupted before shared commit");
        }));
        File.WriteAllBytes(journal, intent);
        Check(store.Load(source).Company == "New" && !File.Exists(journal), "Uncommitted intent applied");
        byte[] previous = File.ReadAllBytes(store.FilePath);
        store.SaveWithCatalog(next, source, admin.Data.Revision, revision =>
        {
            intent = File.ReadAllBytes(journal);
            admin.Import(admin.Data.Revision, new List<string> { "Test" }, null, revision);
        });
        File.WriteAllBytes(store.FilePath, previous);
        File.WriteAllBytes(journal, intent);
        Check(store.Load(source).Company == "Prepared" && !File.Exists(journal), "Committed intent lost");
        File.WriteAllBytes(journal, intent);
        Check(store.Load(source).Company == "Prepared" && !File.Exists(journal), "Recovery not idempotent");
        using (var form = new MainForm(store, source))
        {
            admin.Save(admin.Data.Templates, new List<string> { "Changed" });
            RejectOptions(form, "Каталог изменён");
        }
        File.Move(source.FilePath, source.FilePath + ".offline");
        Reject(() => store.ReadCatalog(source));
    }

    private static void RejectOptions(MainForm form, string reason)
    {
        try { ReadDrawingOptions(form); }
        catch (TargetInvocationException ex) when (ex.InnerException is UserInputException u && u.Message.Contains(reason)) { return; }
        throw new InvalidOperationException("Expected form validation — " + reason);
    }

    private static void CheckProfileState(string dir)
    {
        var store = new PreferencesStore(Path.Combine(dir, "form.json"));
        var catalog = new CatalogStore(Path.Combine(dir, "absent.json"));
        var settings = new TransferSettings { Drawing = new DrawingPreferences { InsertDemand = false, Value = "" },
            Rules = InitialRules.Create(), LastBuilder = SheetSet(), BuilderPresets = { SheetSet() } };
        var path = Path.Combine(dir, "transfer.json");
        PortableFiles.Write(path, settings);
        var restored = PortableFiles.ReadSettings(path);
        Check(restored.Drawing.Value == "6,3" && restored.Drawing.InsertDemand == false, "Disabled fields did not survive export");
        Reject(() => new DrawingPreferences { RoughnessEnabled = true, Value = "9999" }.Validate());
        var profile = new OrganizationProfile { Company = "Saved" };
        using (var form = new MainForm(store, catalog))
            form.CommitProfile(profile, restored, null);
        using (var form = new MainForm(store, catalog))
        {
            Check(ReadyList(form).Text == SheetSet().Name && ReadDrawingOptions(form).Template == null,
                "Restoring the selection re-enabled demands");
            using var dialog = new ProfileDialog(profile, settings, false, (_, _, _) => false);
            dialog.LoadFile(false, path);
            var controls = Descendants(dialog).OfType<Button>().ToList();
            Check(!controls.Single(c => c.Text == "Экспорт настроек…").Enabled, "Uncommitted export");
            try { dialog.LoadFile(false, path + ".missing"); } catch (FileNotFoundException) { }
            Check(!controls.Single(c => c.Text == "Сохранить").Enabled, "Stale file pending after failed import");
            form.PersistBuilder(SheetSet(), true);
            Check(ReadDrawingOptions(form).Template != null, "Explicit selection must enable demands");
            settings.LastBuilder = null;
            settings.Drawing.RoughnessEnabled = settings.Drawing.Automatic = true;
            form.CommitProfile(profile, settings, null);
            RejectOptions(form, "тип детали");
        }
    }

    private static void CheckLargeCatalog(string dir)
    {
        var store = new PreferencesStore(Path.Combine(dir, "large.json"));
        var prefs = new Preferences();
        for (int i = 0; i < 1000; i++)
            prefs.Templates.Add(DemandTemplate.FromEditor("Item " + i, new[] { new DemandEntry("OK.", 0, true) }));
        store.Save(prefs);
        var sw = Stopwatch.StartNew();
        using var form = new MainForm(store, new CatalogStore(Path.Combine(dir, "none.json")));
        Check(ReadyList(form).Items.Count == 1000, "Large catalog truncated");
        Console.WriteLine("Ready list 1000 items, including form load: " + sw.ElapsedMilliseconds + " ms.");
    }
}
