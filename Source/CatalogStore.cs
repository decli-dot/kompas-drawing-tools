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
    [DataMember] public int Version { get; set; } = 1;
    [DataMember] public string Revision { get; set; } = "";
    [DataMember] public List<DemandTemplate> Templates { get; set; } = new List<DemandTemplate>();
    [DataMember] public List<string> Developers { get; set; } = new List<string>();
    [DataMember(EmitDefaultValue = false)] public string? UpdateFolder { get; set; }
    [DataMember] public byte[] Salt { get; set; } = Array.Empty<byte>();
    [DataMember] public byte[] Verifier { get; set; } = Array.Empty<byte>();

    internal static CatalogData FromLegacy(Preferences preferences)
    {
        var packaged = PreferencesStore.ReadBuiltInTemplates();
        var catalog = new CatalogData { Templates = new List<DemandTemplate>(preferences.Templates) };
        if (!string.IsNullOrWhiteSpace(preferences.Author)) catalog.Developers.Add(preferences.Author.Trim());
        foreach (var template in catalog.Templates.Where(t => t.Scope == null))
        {
            var known = packaged.Find(t => string.Equals(t.Name, template.Name, StringComparison.OrdinalIgnoreCase));
            if (known == null)
            {
                if (string.Equals(template.Name, "Для листового металла", StringComparison.OrdinalIgnoreCase))
                    template.Scope = new ProductFilter { Product = ProductFilter.Part, Type = ProductFilter.Sheet };
                continue;
            }
            // An edited welding instruction can change its applicability. Keep ambiguous legacy templates
            // available in the full catalog until the administrator assigns their conditions.
            if (known.Scope?.IsWeld == true && template.Contents.Any(row =>
                !known.Contents.Any(e => e.Text == row.Text && e.Level == row.Level && e.Numbered == row.Numbered))) continue;
            template.Scope = known.Scope;
            foreach (var entry in template.Contents)
            {
                var original = known.Contents.FirstOrDefault(e => e.Text == entry.Text && e.Level == entry.Level && e.Numbered == entry.Numbered);
                if (original != null) { entry.Steel = original.Steel; entry.Category = original.Category; }
            }
            if (known.Scope?.IsPipe == true && template.Contents.Any(e => e.Category == ProductFilter.OtherCategories) &&
                !template.Contents.Any(e => e.Category == "I"))
                template.Entries = template.Contents.Concat(known.Contents.Where(e => e.Category == "I")).ToArray();
        }
        var tube = packaged.Single(t => t.Scope?.Type == ProductFilter.Tube);
        if (!catalog.Templates.Any(t => t.Name.Equals(tube.Name, StringComparison.OrdinalIgnoreCase))) catalog.Templates.Add(tube);
        return catalog;
    }

    internal void Validate()
    {
        if (Version != 1 || string.IsNullOrEmpty(Revision) || Salt?.Length != 24 || Verifier?.Length != 32 ||
            Templates == null || Developers == null || Developers.Any(string.IsNullOrWhiteSpace) ||
            Templates.Any(t => t == null || string.IsNullOrWhiteSpace(t.Name) || t.Scope?.Valid == false || t.Contents.Length == 0) ||
            Templates.GroupBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).Any(g => g.Count() > 1))
            throw new InvalidDataException("Неподдерживаемый или повреждённый каталог ТТ.");
        foreach (var t in Templates)
        {
            _ = t.GetParagraphs().ToArray();
            foreach (var e in t.Contents)
                if ((e.Steel != null && !(ProductFilter.Steels.Contains(e.Steel) || e.Steel == ProductFilter.Mixed)) ||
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

    internal CatalogData? Read()
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var data = (CatalogData?)new DataContractJsonSerializer(typeof(CatalogData)).ReadObject(file)
                ?? throw new InvalidDataException("Файл каталога пуст.");
            data.Validate();
            return data;
        }
        catch (FileNotFoundException) { return null; }
    }

    private static byte[] Derive(string password, byte[] salt)
    {
        using var key = new Rfc2898DeriveBytes(password, salt, 310000, HashAlgorithmName.SHA256);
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
            var key = Derive(password, data.Salt);
            if (!Equal(key, data.Verifier))
            {
                Array.Clear(key, 0, key.Length);
                throw new UserInputException("Неверный пароль администратора.");
            }
            return new Session(store, data, key);
        }

        internal static Session Create(CatalogStore store, CatalogData seed, string password)
        {
            if (string.IsNullOrWhiteSpace(password)) throw new UserInputException("Введите пароль.");
            var data = seed.Copy();
            data.Salt = new byte[24];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(data.Salt);
            data.Verifier = Derive(password, data.Salt);
            data.Revision = Guid.NewGuid().ToString("N");
            store.Write(data, null, null);
            return new Session(store, data, (byte[])data.Verifier.Clone());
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
        var current = Read();
        if (expectedRevision == null ? current != null :
            current == null || current.Revision != expectedRevision || proof == null || !Equal(proof, current.Verifier))
            throw new UserInputException("Каталог изменён. Откройте редактор заново, чтобы загрузить актуальную версию.");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                new DataContractJsonSerializer(typeof(CatalogData)).WriteObject(file, next);
                file.Flush(true);
            }
            if (current == null) File.Move(temp, path);
            else File.Replace(temp, path, null);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
