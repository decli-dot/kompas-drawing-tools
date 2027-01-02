using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Threading;

namespace KompasDrawingTools;

internal sealed class PreferencesStore
{
    private static readonly DataContractJsonSerializer Serializer =
        new DataContractJsonSerializer(typeof(Preferences));
    private readonly string path;

    internal PreferencesStore(string path) => this.path = path;
    internal string Folder => Path.GetDirectoryName(path)!;
    internal string FilePath => path;

    internal static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KompasDrawingTools", "settings.json");

    internal Preferences Load(CatalogStore? catalog = null, Func<ImportConflict, bool>? resolve = null)
    {
        if (File.Exists(Journal))
        {
            var source = catalog ?? new CatalogStore(CatalogStore.DefaultPath);
            try
            {
                using var writer = WriterLock();
                Recover(source);
            }
            catch (ImportConflict conflict)
            {
                // Never hold the personal writer lock while waiting for the user's choice.
                if (resolve == null || !resolve(conflict)) throw;
                KeepCurrent(source, conflict);
            }
        }
        var bytes = ReadCurrent();
        if (bytes == null) return new Preferences();
        using var input = new MemoryStream(bytes, false);
        var value = (Preferences?)Serializer.ReadObject(input) ??
            throw new IOException("Файл настроек не содержит данных.");
        value.Snapshot = Digest(bytes);
        return Upgrade(value);
    }

    private static Preferences Upgrade(Preferences value)
    {
        if (value.Version < 1 || value.Version > Preferences.CurrentVersion || value.Templates == null ||
            value.Templates.Any(template => template == null || string.IsNullOrWhiteSpace(template.Name)))
            throw new IOException("Файл настроек содержит неподдерживаемые данные.");

        foreach (DemandTemplate template in value.Templates)
        {
            template.Migrate(allNumbered: value.Version == 1);
            if (template.Contents.Length == 0)
                throw new IOException("В шаблоне отсутствуют пункты.");
            if (value.Version < 4)
                template.AddSentenceEndings();
            _ = template.GetParagraphs().ToArray();
        }

        if (value.Version < 5)
        {
            value.RememberAuthor = !string.IsNullOrWhiteSpace(value.Author);
            value.RememberedDeveloper = value.RememberAuthor ? value.Author : null;
        }
        if (value.Version < 8)
        {
            value.Developers = new[] { value.Author, value.RememberedDeveloper }.OfType<string>()
                .Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
            ConnectionRules.RefreshStock(value.Templates);
            value.Templates.RemoveAll(LegacyTemplates.IsStock);
        }
        value.Developers ??= new List<string>();
        if (value.Designations != null)
        {
            foreach (var template in value.Designations)
            {
                if (template == null) throw new IOException("В настройках отсутствует шаблон обозначений.");
                template.Validate();
            }
        }
        value.LocalRules?.Validate();
        value.Drawing?.Validate();
        value.Presets ??= new List<FilterPreset>();
        value.Presets.RemoveAll(p => p?.Valid != true);
        if (value.LastPreset?.Valid != true) value.LastPreset = null;
        value.BuilderPresets ??= new List<BuilderPreset>();
        value.BuilderPresets.RemoveAll(p => p?.Valid != true || string.IsNullOrWhiteSpace(p.Name));
        if (value.LastBuilder?.Valid != true) value.LastBuilder = null;
        value.Version = Preferences.CurrentVersion;

        return value;
    }

    // The marker contains no credentials. Losing the file next to the EXE must
    // never silently switch a managed installation to personal rules.
    private string Managed => path + ".managed";
    private string Journal => path + ".pending";

    internal CatalogData? ReadCatalog(CatalogStore source)
    {
        var data = source.Read();
        if (data != null) MarkManaged();
        else if (File.Exists(Managed))
            throw new UserInputException("Общий каталог недоступен. Верните KompasDrawingTools.catalog.json в папку программы и нажмите «Обновить».");
        return data;
    }

    internal void MarkManaged()
    {
        if (File.Exists(Managed)) return;
        Directory.CreateDirectory(Folder);
        using var marker = new FileStream(Managed, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
    }

    private byte[]? ReadCurrent()
    {
        try
        {
            // An open reader keeps its own snapshot even when a writer replaces the file.
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var data = new MemoryStream();
            input.CopyTo(data);
            return data.ToArray();
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static string Digest(byte[]? data)
    {
        if (data == null) return "";
        using var sha = SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(data));
    }

    private FileStream WriterLock()
    {
        Directory.CreateDirectory(Folder);
        return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
            1, FileOptions.DeleteOnClose);
    }

    internal void EnsureCurrent(Preferences value)
    {
        if (File.Exists(Journal) || value.Snapshot != Digest(ReadCurrent()))
            throw new UserInputException("Личные настройки изменены или импорт прерван. Перезапустите программу, чтобы загрузить сохранённые данные.");
    }

    private static byte[] Encode<T>(T value)
    {
        using var data = new MemoryStream();
        new DataContractJsonSerializer(typeof(T)).WriteObject(data, value);
        return data.ToArray();
    }

    // A reader without delete sharing can temporarily block ReplaceFile on Windows.
    // Retry only sharing/lock violations and ERROR_UNABLE_TO_REMOVE_REPLACED.
    internal static void RetryReplacement(Action<int> replace,
        string busyMessage="Файл личных настроек занят. Повторите сохранение позже.")
    {
        for (int attempt = 0; ; attempt++)
        {
            try { replace(attempt); return; }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33 or 1175)
            {
                if (attempt == 4)
                    throw new IOException(busyMessage, ex);
                Thread.Sleep(20 << attempt);
            }
        }
    }

    private void WriteAtomic(string file, byte[] data, string snapshot = "")
    {
        string temporary = file + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(data, 0, data.Length);
                stream.Flush(true);
            }
            if (snapshot.Length == 0) File.Move(temporary, file);
            else RetryReplacement(attempt =>
            {
                // Never overwrite an intervening change or remove the original as a fallback.
                if (attempt > 0 && Digest(ReadCurrent()) != snapshot)
                    throw new UserInputException("Личные настройки изменились во время сохранения. Перезапустите программу.");
                File.Replace(temporary, file, null);
            });
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal void Save(Preferences value)
    {
        using var writer = WriterLock();
        EnsureCurrent(value);
        var data = Encode(value);
        WriteAtomic(path, data, value.Snapshot);
        value.Snapshot = Digest(data);
    }

    // A single durable intent precedes the two replacements. The catalog's
    // revision is the commit decision. The journal contains no filesystem paths.
    [DataContract]
    private sealed class Intent
    {
        [DataMember] public string Before { get; set; } = "";
        [DataMember] public string After { get; set; } = "";
        [DataMember] public string Snapshot { get; set; } = "";
        [DataMember] public string Payload { get; set; } = "";
        [DataMember] public string Digest { get; set; } = "";
    }

    internal void SaveWithCatalog(Preferences value, CatalogStore source, string revision, Action<string> commit)
    {
        using var writer = WriterLock();
        EnsureCurrent(value);
        if (ReadCatalog(source)?.Revision != revision)
            throw new UserInputException("Каталог изменён. Сначала обновите данные.");
        var data = Encode(value);
        var intent = new Intent { Before = revision, After = Guid.NewGuid().ToString("N"),
            Snapshot = value.Snapshot, Payload = Convert.ToBase64String(data), Digest = Digest(data) };
        WriteAtomic(Journal, Encode(intent));
        try { commit(intent.After); }
        catch (UserInputException)
        {
            // Session rejects revisions, credentials and validation before replacement.
            File.Delete(Journal);
            throw;
        }
        catch
        {
            // An I/O failure may have happened after the shared file was replaced.
            // Keep the intent for startup if the decision can't be established.
            Recover(source);
            throw;
        }
        Finish(intent, data);
        value.Snapshot = intent.Digest;
    }

    private void Finish(Intent intent, byte[] data)
    {
        if (Digest(ReadCurrent()) != intent.Snapshot)
            throw new IOException("Настройки изменены во время импорта. Проверьте резервную копию и перезапустите программу.");
        WriteAtomic(path, data, intent.Snapshot);
        File.Delete(Journal);
    }

    internal sealed class ImportConflict : IOException
    {
        internal readonly string JournalDigest, Current, Revision, Expected, Backup;

        internal ImportConflict(string journalDigest, string current, string revision, string expected, string backup)
            : base("После прерванного импорта данные изменились. Журнал сохранён до согласования версий.")
        {
            JournalDigest = journalDigest;
            Current = current;
            Revision = revision;
            Expected = expected;
            Backup = backup;
        }
    }

    private static (Intent Intent, byte[] Data) ReadIntent(byte[] bytes)
    {
        Intent intent;
        using (var input = new MemoryStream(bytes, false))
            intent = (Intent?)new DataContractJsonSerializer(typeof(Intent)).ReadObject(input) ??
                throw new InvalidDataException("Нет данных для завершения импорта.");
        var data = Convert.FromBase64String(intent.Payload);
        if (string.IsNullOrEmpty(intent.Before) || !Guid.TryParseExact(intent.After, "N", out _) ||
            intent.Before == intent.After || intent.Snapshot == null || data.Length == 0 || Digest(data) != intent.Digest)
            throw new InvalidDataException("Повреждён журнал импорта. Проверьте резервную копию.");
        return (intent, data);
    }

    private void Recover(CatalogStore source)
    {
        if (!File.Exists(Journal)) return;
        var bytes = File.ReadAllBytes(Journal);
        var (intent, data) = ReadIntent(bytes);
        string current = Digest(ReadCurrent());
        // The personal replacement is the last write. A subsequent catalog revision
        // cannot make that completed write pending again.
        if (current == intent.Digest)
        {
            File.Delete(Journal);
            return;
        }
        var revision = ReadCatalog(source)?.Revision;
        if (revision == intent.After && current == intent.Snapshot)
            Finish(intent, data);
        else if (revision == intent.Before && current == intent.Snapshot)
            File.Delete(Journal);
        else
            throw new ImportConflict(Digest(bytes), current, revision ?? "", intent.After,
                Path.Combine(Folder, "Backups", "Interrupted-" + Guid.NewGuid().ToString("N")));
    }

    private void KeepCurrent(CatalogStore source, ImportConflict conflict)
    {
        using var writer = WriterLock();
        (byte[] Journal, byte[]? Current) CheckedFiles()
        {
            var journal = File.ReadAllBytes(Journal);
            var current = ReadCurrent();
            if (Digest(journal) != conflict.JournalDigest || Digest(current) != conflict.Current ||
                (ReadCatalog(source)?.Revision ?? "") != conflict.Revision)
                throw new IOException("Во время согласования изменились файлы. Повторите запуск программы.");
            return (journal, current);
        }

        var (pending, existing) = CheckedFiles();
        var (_, imported) = ReadIntent(pending);
        // Conflict copies are not ordinary transfer backups and must not be pruned.
        var root = Directory.CreateDirectory(Path.GetDirectoryName(conflict.Backup)!);
        if ((root.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Для копий настроек нужна обычная папка Backups.");
        Directory.CreateDirectory(conflict.Backup);
        if (existing != null) WriteAtomic(Path.Combine(conflict.Backup, "current.json"), existing);
        WriteAtomic(Path.Combine(conflict.Backup, "imported.json"), imported);
        CheckedFiles();
        File.Move(Journal, Path.Combine(conflict.Backup, "import.pending"));
    }
}
