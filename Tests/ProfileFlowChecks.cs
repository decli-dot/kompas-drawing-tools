using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckProfileFlow(bool realDelay = false)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "KdtProfile-" + Guid.NewGuid().ToString("N")));
        try
        {
            CheckProductionTransfer(folder.FullName);
            CheckImportConflict(folder.FullName);
            CheckUpdateSource(folder.FullName);
            CheckFirstStartup(folder.FullName,realDelay);
            Console.WriteLine("PASS: production settings, import cancellation, recovery conflicts, update sources and delayed startup.");
        }
        finally { folder.Delete(true); }
    }

    private static void CheckProductionTransfer(string dir)
    {
        var row = new ComponentRow { Kind = ComponentKind.Part, Name = "Пластина", Marking = "ПР.011",
            FileName = "Пластина.m3d", Sheet = true, Unfold = true, ModelThickness = 2, Material = "Лист 2;09Г2С" };
        var source = new Preferences
        {
            Company = "HiddenOrganization", Author = "HiddenDeveloper", AssemblyParameters = "HiddenParameters",
            ReportFolders = new[] { new ReportDestination { Product = "HiddenItem", Manual = @"C:\HiddenFolder" } },
            ExportSheetGap = 7.5, ExportKerf = 1.3, ExportNamePattern = "{марка}_{обозначение}_{толщина}",
            ExportFolderLevels = new[] { 4, 1, 2 }, ExportNameLimit = 77, ExportUseCutouts = true, ExportSheetDxf = true,
            LayoutAutosave = false, ShortDxf = true, ShortIges = true, DxfStainless = "НСТ",
            ExportMaterialNames = new Dictionary<string, string> { ["09Г2С"] = "Пример", ["СТ3"] = "", ["A/B"] = "Пара" }
        };
        var expected = ProductionOptions.FromPreferences(source, true);
        var settings = new TransferSettings { Rules = InitialRules.Create() }.WithProduction(TransferProduction.From(expected));
        string path = Path.Combine(dir, "production.json");
        PortableFiles.Write(path, settings);
        string raw = File.ReadAllText(path);
        Check(!raw.Contains("Hidden") && !raw.Contains("UpdateFolder") && !raw.Contains("Verifier") &&
            !raw.Contains("ReportFolders") && raw.Contains("SheetGapMm"), "Paths or identity in production transfer");
        var store = new PreferencesStore(Path.Combine(dir, "recipient.json"));
        var imported = PortableFiles.ReadSettings(path);
        var recipient = store.Load();
        imported.Apply(recipient, false);
        store.Save(recipient);
        var actual = ProductionOptions.FromPreferences(store.Load(), true);
        var differences = imported.Production!.ChangesFrom(TransferProduction.From(new ProductionOptions()));
        Check(actual.SheetGap == 7.5 && actual.Kerf == 1.3 && actual.Naming.SameAs(expected.Naming) &&
            actual.Naming.Stem(row) == expected.Naming.Stem(row) && actual.Naming.Stem(row).Contains("Пример") &&
            actual.Levels.SequenceEqual(expected.Levels) && actual.UseCutouts && actual.SheetDxf && !actual.LayoutAutosave &&
            differences.Contains("7,5 мм") && differences.Contains("1,3 мм") && differences.Contains(source.ExportNamePattern),
            "Applied production options differ from the source or are missing from the preview");
        var backup = ProfileBackups.Create(store, null, new OrganizationProfile(), true, true)!;
        var saved = PortableFiles.ReadSettings(Path.Combine(backup, PortableFiles.SettingsName));
        Check(PortableFiles.Equal(saved.Production, imported.Production), "Production transfer backup");
        var legacy = settings.WithProduction(null);
        PortableFiles.Write(Path.Combine(dir, "legacy.json"), legacy);
        var local = new Preferences { ExportSheetGap = 9.3, Company = "Local", ReportFolders = source.ReportFolders };
        PortableFiles.ReadSettings(Path.Combine(dir, "legacy.json")).Apply(local, true);
        Check(local.ExportSheetGap == 9.3 && legacy.Version == 1 && !File.ReadAllText(Path.Combine(dir, "legacy.json")).Contains("Production"),
            "An absent production group must leave personal preferences unchanged");
        imported.Apply(local, true);
        Check(local.Company == "Local" && local.ExportSheetGap == 7.5 && local.LocalRules == null && local.ReportFolders == source.ReportFolders,
            "Managed transfer replaced the identity, report paths or local rules");
        foreach (double invalid in new[] { -1, 1001, double.NaN, double.PositiveInfinity })
        {
            imported.Production.KerfMm = invalid;
            try { imported.Apply(local, false); throw new InvalidOperationException("Invalid kerf accepted"); }
            catch (InvalidDataException) { }
        }
        Check(local.LocalRules == null && local.ExportKerf == 1.3, "A rejected transfer must be atomic");
        imported.Production.KerfMm = 1.3;
        imported.Production.Materials[@"C:\Private\Item"] = "Неверно";
        try { imported.Apply(local, false); throw new InvalidOperationException("Path in material key accepted"); }
        catch (InvalidDataException) { }

        string profile = Path.Combine(dir, "people.json");
        PortableFiles.Write(profile, new OrganizationProfile { Company = "Из файла", Developers = { "Пробный" } });
        var draft = new ProfileImportDraft { Company = "Ручное название", Names = "Ручная строка\r\n" };
        foreach (bool badProfile in new[] { false, true })
        {
            Check(draft.Load(true, profile)!.Company == "Из файла", "Import profile preview");
            draft.Load(false, path);
            try { draft.Load(badProfile, badProfile ? path : profile); }
            catch (InvalidDataException) { }
            Check(draft.Blocked && draft.HasImport, "A second invalid import did not suspend the earlier draft");
            draft.Cancel();
            Check(!draft.HasImport && !draft.Blocked && draft.Settings == null && draft.ProfileSource == "" &&
                draft.Company == "Ручное название" && draft.Names == "Ручная строка\r\n",
                "Discard both pending imports and restore the original manual edits");
        }
    }

    private static void CheckImportConflict(string dir)
    {
        var store = new PreferencesStore(Path.Combine(dir, "recover.json"));
        var catalog = new CatalogStore(Path.Combine(dir, "shared.json"));
        using var admin = CatalogStore.Session.Create(catalog, new CatalogData(), Guid.NewGuid().ToString("N"));
        var prefs = new Preferences { Company = "Первая" };
        store.Save(prefs);
        var before = File.ReadAllBytes(store.FilePath);
        string journal = store.FilePath + ".pending";
        byte[] intent = Array.Empty<byte>();
        prefs.Company = "Вторая";
        store.SaveWithCatalog(prefs, catalog, admin.Data.Revision, revision =>
        {
            intent = File.ReadAllBytes(journal);
            admin.Import(admin.Data.Revision, new List<string> { "Группа" }, null, revision);
        });
        byte[] target = File.ReadAllBytes(store.FilePath);
        admin.Save(admin.Data.Templates, new List<string> { "Последующая" });
        byte[] latest = File.ReadAllBytes(catalog.FilePath);
        File.WriteAllBytes(journal, intent);
        Check(store.Load(catalog).Company == "Вторая" && !File.Exists(journal) &&
            File.ReadAllBytes(catalog.FilePath).SequenceEqual(latest), "Already committed import blocked by a later revision");

        File.WriteAllBytes(store.FilePath, before);
        File.WriteAllBytes(journal, intent);
        try { store.Load(catalog, _ => false); throw new InvalidOperationException("Conflict lost"); }
        catch (PreferencesStore.ImportConflict) { }
        Check(File.ReadAllBytes(journal).SequenceEqual(intent) && File.ReadAllBytes(store.FilePath).SequenceEqual(before),
            "Declining recovery must not throw away the journal");
        try
        {
            store.Load(catalog, _ => { admin.Save(admin.Data.Templates, new List<string> { "Ещё одна" }); return true; });
            throw new InvalidOperationException("A stale recovery decision was applied");
        }
        catch (IOException ex) when (ex.Message.Contains("согласования")) { }
        latest = File.ReadAllBytes(catalog.FilePath);
        string copies = "";
        Check(store.Load(catalog, c => { copies = c.Backup; return true; }).Company == "Первая" &&
            !File.Exists(journal) && File.ReadAllBytes(catalog.FilePath).SequenceEqual(latest) &&
            File.ReadAllBytes(Path.Combine(copies, "current.json")).SequenceEqual(before) &&
            File.ReadAllBytes(Path.Combine(copies, "imported.json")).SequenceEqual(target) &&
            File.ReadAllBytes(Path.Combine(copies, "import.pending")).SequenceEqual(intent), "Conflict copies or catalog lost");
        store.Save(store.Load(catalog));
    }

    private static string ProfileDigest(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }

    // Synthetic assemblies only. The normal suite advances a simulated clock.
    // A separate endurance run can wait through both 61 s scenarios in parallel.
    private static void CheckFirstStartup(string dir, bool realDelay = false)
    {
        var previous = ReleaseUpdates.Installed;
        var next = new Version(previous.Major + 1, 4, 5, 0);
        var original = TestReleaseFile(dir, previous, "first-old.exe");
        var candidate = TestReleaseFile(dir, next, "first-new.exe");
        string digest = ProfileDigest(candidate);
        void Delayed(bool show)
        {
            string target = Path.Combine(dir, show ? "first-success.exe" : "first-failure.exe");
            File.WriteAllBytes(target, original);
            int elapsed = 0;
            bool lateExit = false;
            using (var staged = UpdateInstaller.Stage(target, next, digest, candidate))
            {
                try
                {
                    staged.Replace(() =>
                    {
                        bool Wait(int ms)
                        {
                            if (realDelay && ms > 0) Thread.Sleep(ms);
                            elapsed += ms;
                            if (elapsed == 60250)
                            {
                                var before = UpdateInstaller.FirstStart.Read(target);
                                Check(before != null && !before.Confirmed && !before.Restored &&
                                    File.ReadAllBytes(before.Backup).SequenceEqual(original), "Lost rollback image after one minute");
                            }
                            if (!show || elapsed < 61000) return false;
                            UpdateInstaller.FirstStart.Read(target)!.Confirm();
                            return true;
                        }
                        return UpdateInstaller.WaitForWindow(Wait, () => elapsed >= 61000);
                    });
                }
                catch (IOException) when (!show && elapsed >= 61000) { lateExit = true; }
            }
            Check(elapsed == 61000 && lateExit != show && UpdateInstaller.FirstStart.Read(target) == null &&
                File.ReadAllBytes(target).SequenceEqual(show ? candidate : original), "Delayed startup selected the wrong version");
        }
        Task.WaitAll(Task.Run(() => Delayed(true)), Task.Run(() => Delayed(false)));
        Check(UpdateInstaller.WaitForWindow(ms => ms == 0, () => true), "Shown signal lost on quick close");
        Check(!Directory.EnumerateDirectories(dir, ".kdt-update-*").Any(), "Finished update left a staging directory");

        string exe = Path.Combine(dir, "first-interrupted.exe");
        File.WriteAllBytes(exe, original);
        using (var staged = UpdateInstaller.Stage(exe, next, digest, candidate))
        {
            string stage = Directory.GetDirectories(dir, ".kdt-update-*").Single();
            File.Copy(exe, Path.Combine(stage, Path.GetFileName(exe)));
            staged.Replace(() => null);
        }
        var pending = UpdateInstaller.FirstStart.Read(exe)!;
        Check(pending != null && pending.Previous == previous && pending.Current == next && !pending.Confirmed &&
            !pending.Restored, "The next start did not find the interrupted launch");
        string copy = Path.Combine(dir, "previous-copy.exe");
        pending!.SavePrevious(copy);
        Check(File.ReadAllBytes(copy).SequenceEqual(original), "Recovery copied the wrong file");
        try { pending.SavePrevious(exe); throw new InvalidOperationException("Overwrote the installed version"); }
        catch (IOException) { }
        Check(File.ReadAllBytes(exe).SequenceEqual(candidate), "A recovery copy replaced the installed executable");
        File.WriteAllBytes(pending.Backup, candidate);
        string untrusted = Path.Combine(dir, "unverified.exe");
        try { pending.SavePrevious(untrusted); throw new InvalidOperationException("Saved an unverified backup"); }
        catch (InvalidDataException) { }
        Check(!File.Exists(untrusted), "A changed backup escaped verification");
        File.WriteAllBytes(pending.Backup, original);
        string marker = exe + ".kdt-startup";
        byte[] receipt = File.ReadAllBytes(marker);
        File.WriteAllText(marker, "foreign-state");
        pending.Confirm();
        pending.Forget();
        Check(!pending.Confirmed && File.ReadAllText(marker) == "foreign-state" &&
            File.ReadAllBytes(pending.Backup).SequenceEqual(original), "A changed marker was overwritten or deleted");
        File.WriteAllBytes(marker, receipt);
        string helper = Path.Combine(Path.GetDirectoryName(pending.Backup)!, Path.GetFileName(exe));
        File.WriteAllBytes(helper, candidate);
        try { UpdateInstaller.FirstStart.Read(exe); throw new InvalidOperationException("Unexpected helper accepted"); }
        catch (InvalidDataException) { }
        File.WriteAllBytes(helper, original);
        pending.Confirm();
        var shown = UpdateInstaller.FirstStart.Read(exe)!;
        Check(shown.Confirmed && shown.Ticket == pending.Ticket, "A shown window was not recorded durably");
        shown.CleanupAsync().GetAwaiter().GetResult();
        Check(UpdateInstaller.FirstStart.Read(exe) == null && !Directory.EnumerateDirectories(dir, ".kdt-update-*").Any() &&
            File.ReadAllBytes(copy).SequenceEqual(original) && File.ReadAllBytes(exe).SequenceEqual(candidate),
            "A successful retry must remove only the staging files");
    }

    private static void CheckUpdateSource(string dir)
    {
        var prefs = new PreferencesStore(Path.Combine(dir, "update.json"));
        var catalog = new CatalogStore(Path.Combine(dir, "update-catalog.json"));
        using var admin = CatalogStore.Session.Create(catalog, new CatalogData(), Guid.NewGuid().ToString("N"));
        admin.SetUpdateFolder(dir);
        var next = new Version(ReleaseUpdates.Installed.Major + 1, 3, 4, 0);
        string tag = "v" + next.ToString(3);
        string target = Path.Combine(dir, "source-test.exe");
        var old = TestReleaseFile(dir, ReleaseUpdates.Installed, Path.GetFileName(target));
        var file = TestReleaseFile(dir, next, "mock-release.exe");
        string url = ReleaseUpdates.ReleasesUrl + "/download/" + tag + "/" + ReleaseUpdates.FileName;
        var server = new ReleaseServer
        {
            File = file, Json = "{\"draft\":false,\"prerelease\":false,\"tag_name\":\"" + tag +
                "\",\"assets\":[{\"name\":\"" + ReleaseUpdates.FileName + "\",\"state\":\"uploaded\",\"size\":" +
                file.Length + ",\"digest\":\"sha256:" + ProfileDigest(file) + "\",\"browser_download_url\":\"" + url + "\"}]}"
        };
        using var client = new HttpClient(server);
        using var updates = new UpdateSession(client, target, () => prefs.ReadCatalog(catalog));
        void Poll() => Task.Run(() => updates.CheckAsync()).GetAwaiter().GetResult();
        updates.SetCatalog(prefs.ReadCatalog(catalog));
        Check(updates.SourceDescription.Contains(dir), "Missing active corporate source");
        File.Move(catalog.FilePath, catalog.FilePath + ".offline");
        Poll();
        Check(!updates.RefreshSource() && !updates.SourceAvailable && updates.Error && server.Calls == 0 &&
            !updates.SourceDescription.Contains("GitHub"), "No network fallback when the shared catalog cannot be read");
        File.Move(catalog.FilePath + ".offline", catalog.FilePath);
        admin.SetUpdateFolder(null);
        Poll();
        Check(updates.SourceAvailable && !updates.Local && updates.Error && server.Calls == 0,
            "Recovering the source requires a fresh check");
        Poll();
        Check(updates.Ready && server.Calls == 2, "Prepare a package through the isolated HTTP handler");
        admin.SetUpdateFolder(dir);
        Reject(updates.Install);
        Check(!updates.Ready && updates.Local && updates.Error && updates.Available == null &&
            !Directory.EnumerateDirectories(dir, ".kdt-update-*").Any() && File.ReadAllBytes(target).SequenceEqual(old),
            "An external catalog edit must invalidate the staged package before installation");
        admin.SetUpdateFolder(null);
        updates.SetCatalog(prefs.ReadCatalog(catalog));
        Poll();
        Check(updates.Ready, "Stage after explicit source refresh");
        admin.Save(admin.Data.Templates, new List<string> { "Проверка" });
        Check(!updates.RefreshSource() && !updates.Ready && server.Calls == 4,
            "The staged package may not outlive its catalog revision");
        Poll();
        Check(updates.Ready, "Refresh the staged package after revision change");
        using (File.Open(catalog.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            Reject(updates.Install);
        Check(!updates.SourceAvailable && !updates.Ready && server.Calls == 6 &&
            File.ReadAllBytes(target).SequenceEqual(old), "An unreadable catalog must also prevent installation");
    }
}
