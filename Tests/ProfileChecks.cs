using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static ComboBox ReadyList(MainForm form) => Descendants(form).OfType<ComboBox>()
        .Single(c => c.AccessibleName == "Готовые варианты технических требований");

    private static DrawingOptions ReadDrawingOptions(MainForm form) =>
        (DrawingOptions)typeof(MainForm).GetMethod("ReadOptions", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(form, null)!;

    private static BuilderPreset SheetSet()
    {
        var p = new BuilderPreset { Name = "Листовая деталь" };
        p.Set("product", "part");
        p.Set("part", "sheet");
        p.Set("ref", "one");
        p.Set("tols", "yes");
        p.Set("mode", "fits");
        p.Set("fits", "m");
        p.Set("fit-form", "K");
        p.Set("edges", "yes");
        return p;
    }

    private static void CheckProfileCopy(string path, string? output)
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "KdtCopy-" + Guid.NewGuid().ToString("N")));
        var copy = Path.Combine(dir.FullName, "settings.json");
        try
        {
            File.Copy(path, copy);
            var storage = new PreferencesStore(copy);
            var p = storage.Load();
            var catalog = new CatalogStore(Path.Combine(dir.FullName, "catalog.json"));
            using var form = new MainForm(storage, catalog);
            var profile = form.CurrentProfile();
            var variants = ReadyList(form).Items.Cast<object>().Select(o => o.ToString()).ToArray();
            Check(profile.Company == p.Company && profile.Developers.SequenceEqual(p.Developers) &&
                p.BuilderPresets.All(b => variants.Contains(b.Name)), "Migration lost a preset or identity");
            if (p.RememberAuthor)
                Check(Descendants(form).OfType<ComboBox>().Single(b => b.AccessibleName == "Фамилия разработчика").Text ==
                    p.RememberedDeveloper, "Remembered developer was not restored");
            storage.Save(p);
            var restored = storage.Load();
            Check(PortableFiles.Equal(p, restored), "Migration not stable");
            if (output != null)
            {
                if (Directory.Exists(output)) throw new IOException("Для экспорта укажите новую папку.");
                var folder = Directory.CreateDirectory(output);
                var names = Path.Combine(folder.FullName, PortableFiles.ProfileName);
                var options = Path.Combine(folder.FullName, PortableFiles.SettingsName);
                var settings = form.CurrentSettings();
                PortableFiles.Write(names, profile);
                PortableFiles.Write(options, settings);
                File.Delete(copy);
                using (var target = new MainForm(storage, catalog))
                    target.CommitProfile(PortableFiles.ReadProfile(names), PortableFiles.ReadSettings(options), null);
                using var reopened = new MainForm(storage, catalog);
                Check(PortableFiles.Equal(profile, reopened.CurrentProfile()) &&
                    PortableFiles.Equal(settings, reopened.CurrentSettings()) &&
                    ReadyList(reopened).Items.Cast<object>().Select(v => v.ToString()).SequenceEqual(variants),
                    "The exported files did not restore the same profile and settings");
                Console.WriteLine("PASS: both files transferred to an empty profile and reopened.");
            }
            Console.WriteLine($"PASS: copy migrated twice, company={profile.Company.Length > 0}, people={profile.Developers.Count}, " +
                $"remembered={p.RememberAuthor}, remaining templates={p.Templates.Count}, saved sets={p.BuilderPresets.Count}, ready={variants.Length}.");
        }
        finally { File.Delete(copy); dir.Delete(); }
    }

    private static void CheckTransfer(string dir)
    {
        var storage = new PreferencesStore(Path.Combine(dir, "personal.json"));
        var local = new CatalogStore(Path.Combine(dir, "local.json"));
        var profilePath = Path.Combine(dir, "test.profile.json");
        var optionsPath = Path.Combine(dir, "test.settings.json");
        var people = new OrganizationProfile { Company = "КБ «Пример»", Developers = { " Иванов ", "Петров", "иванов" } };
        PortableFiles.Write(profilePath, people);
        var info = PortableFiles.ReadProfile(profilePath);
        Check(info.Developers.SequenceEqual(new[] { "Иванов", "Петров" }), "Profile trim / duplicates");
        void Bad(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Invalid import accepted");
        }
        Bad(() => PortableFiles.ReadSettings(profilePath));
        var stock = LegacyExamples();
        var custom = stock[0];
        custom.Contents[0] = custom.Contents[0].WithText("Текст предприятия.");
        var old = new Preferences { Version = 7, Templates = stock, Author = "Иванов", Company = info.Company,
            RememberAuthor = true, RememberedDeveloper = "Иванов", BuilderPresets = { SheetSet() } };
        storage.Save(old);
        var migrated = storage.Load();
        Check(migrated.Templates.Single().Preview.Contains("Текст предприятия.") && migrated.Developers.Single() == "Иванов" &&
            migrated.Company == info.Company && migrated.BuilderPresets.Single().Name == SheetSet().Name, "Changed legacy data");
        using (var form = new MainForm(storage, local))
        {
            form.CommitProfile(info, null, null);
            form.PersistBuilder(SheetSet(), true);
            var settings = form.CurrentSettings();
            settings.Rules.Rules.Single(r => r.Id == "mark").Text = "Обозначить по проекту.";
            settings.Rules.Filters.Single(f => f.Id == "ref").Name = "Справочные размеры проекта";
            settings.Drawing.Automatic = settings.Drawing.RoughnessEnabled = true;
            settings.Drawing.TechnicalCharacteristic = true;
            settings.Presets.Add(new FilterPreset { Filter = SheetSet().Product(), Variant = custom.Name });
            PortableFiles.Write(optionsPath, settings);
        }
        Bad(() => PortableFiles.ReadProfile(optionsPath));
        var raw = File.ReadAllText(optionsPath);
        Check(new[] { "Verifier", "Salt", "UpdateFolder", "RememberedDeveloper", "Иванов", info.Company }
            .All(secret => !raw.Contains(secret)), "Identity or credentials in settings");
        var imported = PortableFiles.ReadSettings(optionsPath);
        var recipient = new PreferencesStore(Path.Combine(dir, "recipient.json"));
        using (var target = new MainForm(recipient, local))
        {
            Check(target.CurrentProfile().Developers.Count == 0 && target.CurrentProfile().Company == "" &&
                ReadyList(target).Items.Count == 0, "Dirty installation");
            target.CommitProfile(info, imported, null);
        }
        using (var target = new MainForm(recipient, local))
        {
            var result = target.CurrentSettings();
            Check(PortableFiles.Equal(result, imported) && PortableFiles.Equal(target.CurrentProfile(), info),
                "Profile or settings changed after restart");
            Check(ReadyList(target).Items.Count == 2 && ReadyList(target).Text == SheetSet().Name, "Saved and admin variants");
            var options = ReadDrawingOptions(target);
            Check(options.Template!.Preview.EndsWith("4 Обозначить по проекту.") &&
                options.Roughness?.Text == "Ra 12,5" && options.HasTechnicalCharacteristic, "Imported options / generation");
        }
        var invalid = PortableFiles.ReadSettings(optionsPath);
        invalid.Version = 88;
        Bad(invalid.Validate);
        invalid.Version = 1;
        invalid.Rules.Filters[0].Name = invalid.Rules.Filters[1].Name;
        Reject(invalid.Validate);

        var protectedStore = new CatalogStore(Path.Combine(dir, "protected.json"));
        var password = Guid.NewGuid().ToString("N");
        using var admin = CatalogStore.Session.Create(protectedStore, new CatalogData(), password);
        admin.SetUpdateFolder(dir);
        using var managed = new MainForm(storage, protectedStore);
        var original = File.ReadAllBytes(storage.FilePath);
        Reject(() => managed.CommitProfile(info, imported, null));
        Check(original.SequenceEqual(File.ReadAllBytes(storage.FilePath)), "Unauthorized update");
        managed.CommitProfile(info, imported, admin);
        using var reopened = CatalogStore.Session.Open(protectedStore, password);
        Check(reopened.Data.UpdateFolder == dir && !imported.ChangesCatalog(reopened.Data) &&
            reopened.Data.Developers.SequenceEqual(info.Developers), "Administrative transfer");
        reopened.SetUpdateFolder(null);
        var previous = File.ReadAllBytes(storage.FilePath);
        Reject(() => managed.CommitProfile(new OrganizationProfile { Company = "Проверка отката" }, imported, admin));
        Check(previous.SequenceEqual(File.ReadAllBytes(storage.FilePath)), "Failed catalog commit changed local settings");
        Console.WriteLine("PASS: profile, settings, legacy migration, admin transfer, malformed files, rollback, restart and ready variants.");
    }

    private static void CheckProfileUi(string dir, Action<Form> show, Action<Form, string> capture)
    {
        var storage = new PreferencesStore(Path.Combine(dir, "ui-settings.json"));
        var catalog = new CatalogStore(Path.Combine(dir, "ui-catalog.json"));
        using var form = new MainForm(storage, catalog);
        show(form);
        capture(form, "clean");
        using (var preview = new ProfileDialog(form.CurrentProfile(), form.CurrentSettings(), false,
            (_, _, _) => throw new InvalidOperationException("Unexpected commit")))
        {
            show(preview);
            preview.LoadFile(true, Path.Combine(dir, "test.profile.json"));
            preview.LoadFile(false, Path.Combine(dir, "test.settings.json"));
            capture(preview, "import");
            preview.Close();
            Check(form.CurrentProfile().Developers.Count == 0 && ReadyList(form).Items.Count == 0 &&
                !File.Exists(storage.FilePath), "Cancelled import changed the profile");
        }
        using (var dialog = new ProfileDialog(form.CurrentProfile(), form.CurrentSettings(), false,
            (_, profile, settings) => { form.CommitProfile(profile, settings, null); return true; }))
        {
            show(dialog);
            dialog.LoadFile(true, Path.Combine(dir, "test.profile.json"));
            capture(dialog, "profile");
            Descendants(dialog).OfType<Button>().Single(b => b.Text == "Сохранить").PerformClick();
            Check(form.CurrentProfile().Developers.Count == 2 && ReadyList(form).Items.Count == 0, "Profile UI");
        }
        using (var builder = new BuilderDialog(InitialRules.Create(), persist: form.PersistBuilder))
        {
            show(builder);
            Check(Descendants(builder).OfType<ComboBox>().Single(b => b.AccessibleName == "Набор условий").Items.Count == 1,
                "No sample must be loaded");
        }
        var sheet = SheetSet();
        var lathe = SheetSet();
        lathe.Name = "Токарная деталь";
        lathe.Set("part", "turn");
        form.PersistBuilder(sheet, true);
        form.PersistBuilder(lathe, true);
        var list = ReadyList(form);
        void SelectSheet()
        {
            list.SelectedItem = list.Items.Cast<object>().Single(i => i.ToString() == sheet.Name);
            typeof(ComboBox).GetMethod("OnSelectionChangeCommitted", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(list, new object[] { EventArgs.Empty });
            Application.DoEvents();
        }
        SelectSheet();
        Check(list.Enabled && list.Items.Count == 2 && form.CurrentSettings().LastBuilder!.Product().AutoRa == "12,5",
            "Selecting a saved item on the drawing tab");
        capture(form, "ready");
        sheet.Set("ref", "all");
        form.PersistBuilder(sheet, true);
        Check(list.Items.Count == 2 && Descendants(form).OfType<TextBox>().Single(b =>
            b.AccessibleName == "Предпросмотр технических требований").Text.StartsWith("1 Размеры для справок."), "Replacement");
        form.PersistBuilder(lathe, false);
        Check(list.Items.Count == 1 && list.Text == sheet.Name, "Forget inactive preset");
        form.ClientSize = new Size(form.Dp(880), form.Dp(630));
        capture(form, "ready-small");
        form.PersistBuilder(sheet, false);
        Check(list.Items.Count == 0 && !list.Enabled, "Forgotten preset still in the list");
    }
}
