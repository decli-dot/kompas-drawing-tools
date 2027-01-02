using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace KompasDrawingTools;

internal static class ProfileBackups
{
    internal const int Retain = 10;
    private const string Pattern = "yyyyMMdd-HHmmss-fffffff";
    private const string Marker = ".kdt-backup";

    // Back up disk state. Unsaved controls may have changed since the form opened.
    internal static string? Create(PreferencesStore store, CatalogData? shared, OrganizationProfile incoming,
        bool replaceSettings, bool replaceProduction = false)
    {
        var saved = store.Load();
        var catalog = shared ?? CatalogData.FromLegacy(saved);
        var profile = new OrganizationProfile { Company = saved.Company ?? "", Developers = catalog.Developers.ToList() };
        bool replaceProfile = !PortableFiles.Equal(profile, incoming);
        if (!replaceProfile && !replaceSettings) return null;
        // The Windows clock may return the same timestamp for consecutive saves.
        string folder = Path.Combine(store.Folder, "Backups", DateTime.UtcNow.ToString(Pattern, CultureInfo.InvariantCulture)
            + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        if (replaceProfile) PortableFiles.Write(Path.Combine(folder, PortableFiles.ProfileName), profile);
        if (replaceSettings)
        {
            var settings = new TransferSettings
            {
                Templates = catalog.Templates, Rules = catalog.Rules,
                BuilderPresets = saved.BuilderPresets, Presets = saved.Presets, LastBuilder = saved.LastBuilder,
                LastPreset = saved.LastBuilder == null ? saved.LastPreset : null, Drawing = saved.Drawing ?? new DrawingPreferences()
            };
            if (replaceProduction)
                settings = settings.WithProduction(TransferProduction.From(ProductionOptions.FromPreferences(saved, true)));
            PortableFiles.Write(Path.Combine(folder, PortableFiles.SettingsName), settings);
        }
        File.WriteAllText(Path.Combine(folder, Marker), "KompasDrawingTools");
        return folder;
    }

    internal static bool Prune(PreferencesStore store, string? newest = null)
    {
        try
        {
            var root = new DirectoryInfo(Path.Combine(store.Folder, "Backups"));
            if (!root.Exists) return true;
            if ((root.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            var names = new[] { Marker, PortableFiles.ProfileName, PortableFiles.SettingsName };
            var owned = root.EnumerateDirectories()
                .Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0 &&
                    d.Name.Length == Pattern.Length + 33 && d.Name[Pattern.Length] == '-' &&
                    Guid.TryParseExact(d.Name.Substring(Pattern.Length + 1), "N", out _) &&
                    DateTime.TryParseExact(d.Name.Substring(0, Pattern.Length), Pattern, CultureInfo.InvariantCulture, DateTimeStyles.None, out _) &&
                    File.Exists(Path.Combine(d.FullName, Marker)) &&
                    File.ReadAllText(Path.Combine(d.FullName, Marker)) == "KompasDrawingTools")
                .OrderByDescending(d => d.FullName.Equals(newest, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(d => d.Name, StringComparer.Ordinal).Skip(Retain).ToList();
            foreach (var folder in owned)
            {
                var files = folder.GetFileSystemInfos();
                if (files.Any(f => !(f is FileInfo) || !names.Contains(f.Name) ||
                    (f.Attributes & FileAttributes.ReparsePoint) != 0)) continue;
                foreach (var f in files) f.Delete();
                folder.Delete(false);
            }
            return true;
        }
        catch (UnauthorizedAccessException) { return false; }
        catch (IOException) { return false; }
    }
}
