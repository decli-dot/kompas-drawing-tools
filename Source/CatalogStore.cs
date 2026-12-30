using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;

namespace KompasDrawingTools;

[DataContract]
internal sealed class CatalogData
{
    internal const int CurrentVersion = 8;
    [DataMember] public int Version { get; set; } = 1;
    [DataMember] public string Revision { get; set; } = "";
    [DataMember] public List<DemandTemplate> Templates { get; set; } = new List<DemandTemplate>();
    [DataMember] public List<string> Developers { get; set; } = new List<string>();
    [DataMember(EmitDefaultValue = false)] public RuleBook? Builder { get; set; }
    internal IReadOnlyList<string> Migration { get; set; } = Array.Empty<string>();
    private RuleBook? initial;
    internal RuleBook Rules => Builder ?? (initial ??= InitialRules.Create());
    [DataMember(EmitDefaultValue = false)] public string? UpdateFolder { get; set; }
    [DataMember] public byte[] Salt { get; set; } = Array.Empty<byte>();
    [DataMember] public byte[] Verifier { get; set; } = Array.Empty<byte>();
    // Absent in legacy catalogs. Never accept a caller-supplied work factor.
    [DataMember(EmitDefaultValue = false)] public int PasswordIterations { get; set; }

    internal static CatalogData FromLegacy(Preferences preferences) => new CatalogData
    {
        Version = preferences.LocalRules == null ? 1 : CurrentVersion,
        Templates = new List<DemandTemplate>(preferences.Templates),
        Developers = new List<string>(preferences.Developers),
        Builder = preferences.LocalRules
    };

    internal void Validate()
    {
        if ((Version < 1 || Version > CurrentVersion) || (Version >= 2 && Builder == null) ||
            string.IsNullOrEmpty(Revision) || Salt?.Length != 24 || Verifier?.Length != 32 ||
            (PasswordIterations != 0 && PasswordIterations != CatalogStore.CurrentIterations) ||
            Developers == null || Developers.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("Неподдерживаемый или повреждённый каталог ТТ.");
        Builder?.Validate();
        ValidateTemplates(Templates);
    }

    internal static void ValidateTemplates(List<DemandTemplate> templates)
    {
        if (templates == null || templates.Any(t => t == null || string.IsNullOrWhiteSpace(t.Name) ||
                t.Scope?.Valid == false || t.Contents.Length == 0) ||
            templates.GroupBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).Any(g => g.Count() > 1))
            throw new InvalidDataException("Проверьте названия и содержимое шаблонов ТТ.");
        foreach (var t in templates)
        {
            _ = t.GetParagraphs().ToArray();
            foreach (var e in t.Contents)
                if ((e.Steel != null && !ProductFilter.SelectableSteels.Contains(e.Steel)) ||
                    (e.Category != null && !(ProductFilter.Categories.Contains(e.Category) || e.Category == ProductFilter.OtherCategories)))
                    throw new InvalidDataException("Неизвестное условие пункта в шаблоне «" + t.Name + "».");
        }
    }

    internal CatalogData Copy() => (CatalogData)MemberwiseClone();
}

internal sealed class CatalogStore
{
    internal static string DefaultPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "KompasDrawingTools.catalog.json");
    private readonly string path;
    internal CatalogStore(string path) { this.path = path; }
    internal string FilePath => path;

    internal CatalogData? Read()
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var data = (CatalogData?)new DataContractJsonSerializer(typeof(CatalogData)).ReadObject(file)
                ?? throw new InvalidDataException("Файл каталога пуст.");
            data.Validate();
            data.Migration = CatalogMigration.Upgrade(data);
            return data;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException ex)
        {
            // An unavailable folder is different from a first run without a catalog.
            throw new DirectoryNotFoundException(
                "Папка каталога ТТ недоступна. Проверьте доступ к папке программы и нажмите «Обновить».", ex);
        }
    }

    internal const int CurrentIterations = 600_000;
    private const int LegacyIterations = 310_000;

    private static byte[] Derive(string password, CatalogData data)
    {
        int iterations = data.PasswordIterations == 0 ? LegacyIterations : CurrentIterations;
        using var key = new Rfc2898DeriveBytes(password, data.Salt, iterations, HashAlgorithmName.SHA256);
        return key.GetBytes(32);
    }

    private static bool Equal(byte[] left, byte[] right)
    {
        if (left.Length != right.Length) return false;
        int diff = 0;
        for (int i = 0; i < left.Length; i++) diff |= left[i] ^ right[i];
        return diff == 0;
    }

    internal sealed class Session : IDisposable
    {
        private readonly CatalogStore store;
        private readonly byte[] proof;
        internal CatalogData Data { get; private set; }

        private Session(CatalogStore store, CatalogData data, byte[] proof)
        { this.store = store; Data = data; this.proof = proof; }

        internal static Session Open(CatalogStore store, string password)
        {
            var data = store.Read() ?? throw new UserInputException("Каталог администратора ещё не подготовлен.");
            var key = Derive(password, data);
            if (!Equal(key, data.Verifier))
            {
                Array.Clear(key, 0, key.Length);
                throw new UserInputException("Неверный пароль администратора.");
            }
            return new Session(store, data, key);
        }

        internal static Session Create(CatalogStore store, CatalogData seed, string password)
        {
            ValidateNewPassword(password);
            var data = seed.Copy();
            SetPassword(data, password);
            store.Write(data, null, null);
            return new Session(store, data, (byte[])data.Verifier.Clone());
        }

        internal static void ValidateNewPassword(string password)
        {
            if (string.IsNullOrWhiteSpace(password) || password.Length < 12)
                throw new UserInputException("Пароль должен содержать не менее 12 символов и не может состоять только из пробелов.");
        }

        private static void SetPassword(CatalogData data, string password)
        {
            data.Salt = new byte[24];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(data.Salt);
            data.PasswordIterations = CurrentIterations;
            data.Verifier = Derive(password, data);
            data.Revision = Guid.NewGuid().ToString("N");
        }

        // Unlocking a draft works even when the shared directory is unavailable.
        // The current revision and verifier are still checked under the write lock.
        internal void VerifyPassword(string password)
        {
            var key = Derive(password, Data);
            try
            {
                if (!Equal(key, proof)) throw new UserInputException("Неверный пароль администратора.");
            }
            finally { Array.Clear(key, 0, key.Length); }
        }

        internal void ChangePassword(string currentPassword, string newPassword)
        {
            ValidateNewPassword(newPassword);
            VerifyPassword(currentPassword);
            if (newPassword == currentPassword)
                throw new UserInputException("Новый пароль должен отличаться от текущего.");
            var next = Data.Copy();
            SetPassword(next, newPassword);
            store.Write(next, Data.Revision, proof);
            Array.Copy(next.Verifier, proof, proof.Length);
            Data = next;
        }

        internal void Reload()
        {
            var current = store.Read();
            if (current == null || !Equal(current.Verifier, proof) ||
                current.PasswordIterations != Data.PasswordIterations || !Equal(current.Salt, Data.Salt))
                throw new UserInputException("Каталог недоступен или пароль изменён. Войдите в редактор заново.");
            Data = current;
        }

        internal void Save(List<DemandTemplate> templates, List<string> people)
        {
            var next = Data.Copy();
            next.Templates = templates;
            next.Developers = people;
            next.Revision = Guid.NewGuid().ToString("N");
            store.Write(next, Data.Revision, proof);
            Data = next;
        }

        internal void SaveBuilder(RuleBook rules)
        {
            rules.Validate();
            var next = Data.Copy();
            // Older versions must refuse to overwrite a catalog containing administrator rules.
            next.Version = CatalogData.CurrentVersion;
            next.Builder = rules.Copy();
            next.Revision = Guid.NewGuid().ToString("N");
            store.Write(next, Data.Revision, proof);
            Data = next;
        }

        internal void Import(string revision, List<string> people, TransferSettings? settings, string? nextRevision = null)
        {
            if (Data.Revision != revision)
                throw new UserInputException("Каталог изменился. Загрузите его заново перед импортом.");
            var next = Data.Copy();
            next.Developers = new List<string>(people);
            if (settings != null)
            {
                next.Version = CatalogData.CurrentVersion;
                next.Templates = settings.Templates;
                next.Builder = settings.Rules;
            }
            next.Revision = nextRevision ?? Guid.NewGuid().ToString("N");
            store.Write(next, revision, proof);
            Data = next;
        }

        internal void SetUpdateFolder(string? folder)
        {
            var next = Data.Copy();
            string path = (folder ?? "").Trim();
            if (path.Length > 0 && !(path.StartsWith(@"\\", StringComparison.Ordinal) ||
                path.Length > 2 && char.IsLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/')))
                throw new UserInputException("Укажите полный путь к папке обновлений.");
            next.UpdateFolder = path.Length == 0 ? null : Path.GetFullPath(path);
            next.Revision = Guid.NewGuid().ToString("N");
            store.Write(next, Data.Revision, proof);
            Data = next;
        }

        public void Dispose() => Array.Clear(proof, 0, proof.Length);
    }

    private void Write(CatalogData next, string? expectedRevision, byte[]? proof)
    {
        next.Validate();
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using var writerLock = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
            1, FileOptions.DeleteOnClose);
        void CheckCurrent()
        {
            var current = Read();
            if (expectedRevision == null ? current != null :
                current == null || current.Revision != expectedRevision || proof == null || !Equal(proof, current.Verifier))
                throw new UserInputException("Каталог изменён. Откройте редактор заново, чтобы загрузить актуальную версию.");
        }

        CheckCurrent();
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                new DataContractJsonSerializer(typeof(CatalogData)).WriteObject(file, next);
                file.Flush(true);
            }
            if (expectedRevision == null) File.Move(temp, path);
            else PreferencesStore.RetryReplacement(attempt =>
            {
                if (attempt > 0) CheckCurrent();
                File.Replace(temp, path, null);
            }, "Файл каталога занят. Повторите сохранение позже.");
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
