using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace KompasDrawingTools;

// Each transfer has a fresh namespace. Never derive an alias from a drawing
// number. Only basenames and the original CAD identity go in the sealed map.
internal sealed class SupportPrivacy : IDisposable
{
    internal sealed class Identity
    {
        internal string Code = "", Title = "", Alias = "", Label = "";
        internal string? StructuredCode;
        internal string? Key;
        internal string RestoreValue => StructuredCode ?? Code;
        internal bool KeepTitle;
        internal int Body;
        internal XElement Save() => new("item", new XAttribute("code", Code), new XAttribute("title", Title),
            new XAttribute("alias", Alias), new XAttribute("label", Label), new XAttribute("body", Body),
            new XAttribute("keep", KeepTitle), StructuredCode == null ? null : new XAttribute("parts", StructuredCode),
            Key == null ? null : new XAttribute("key", Key));
        internal static Identity Load(XElement x) => new()
        {
            Code = (string)x.Attribute("code")!, Title = (string)x.Attribute("title")!,
            StructuredCode = (string?)x.Attribute("parts"),
            Key = (string?)x.Attribute("key"),
            Alias = (string)x.Attribute("alias")!, Label = (string)x.Attribute("label")!,
            Body = (int)x.Attribute("body")!, KeepTitle = (bool)x.Attribute("keep")!
        };
    }

    // IPart7.Marking returns the display string. Setting that string as
    // property 4 merges the document code into the base number. KOMPAS
    // accepts seven delimited fields, even when the visible separator is empty.
    internal static string? StructuredMarking(XDocument meta, string display)
    {
        var versions = meta.Descendants("infObject").Where(e => (string?)e.Attribute("type") == "embodiment").ToArray();
        if (versions.Length > 1)
        {
            // A selective copy contains only the active embodiment of a parent.
            // An attached drawing can have its own curEmbKey in the same XML.
            string? document = (string?)meta.Root?.Element("product")?.Attribute("thisDocument");
            string? active = (string?)meta.Descendants("document").FirstOrDefault(e =>
                document != null && (string?)e.Attribute("id") == document)?.Attribute("curEmbKey");
            versions = versions.Where(e => active != null && (string?)e.Attribute("id") == active).ToArray();
            if (versions.Length != 1)
                throw new UserInputException("Не удалось определить обозначение активного исполнения модели.");
        }
        if (versions.Length == 0) return null;
        var marking = versions[0].Elements("property").FirstOrDefault(e => (string?)e.Attribute("id") == "marking");
        if (marking == null) return null;
        string Field(string id) => (string?)marking.Elements("property").FirstOrDefault(e =>
            (string?)e.Attribute("id") == id)?.Attribute("value") ?? "";
        var fields = new[] { Field("base"), Field("embodimentDelimiter"), Field("embodimentNumber"),
            Field("additionalDelimiter"), Field("additionalNumber"), Field("documentDelimiter"), Field("documentNumber") };
        if (fields[2] == "" && fields[4] == "" && fields[6] == "") return null;
        string text = fields[0];
        for (int i = 1; i < fields.Length; i += 2)
        {
            if (fields[i].Length > 3 || fields[i].Contains("\\"))
                fields[i] = "";
            if (fields[i + 1].Length != 0) text += fields[i] + fields[i + 1];
        }
        if (text.Trim() != display.Trim() || fields.Any(f => f.Contains("$|")))
            throw new UserInputException("Не удалось подтвердить состав обозначения модели.");
        return string.Join("$|", fields);
    }

    // v23 supplies a default delimiter when an unused field was empty
    // (notably after removing a corrupt path from additionalDelimiter).
    // Always compare the values and the separator of every populated field.
    internal static bool SameMarking(string? actual, string expected)
    {
        if (actual == expected) return true;
        if (actual == null) return false;
        var delimiter = new[] { "$|" };
        var a = actual.Split(delimiter, StringSplitOptions.None);
        var b = expected.Split(delimiter, StringSplitOptions.None);
        if (a.Length != 7 || b.Length != 7 || a[0] != b[0]) return false;
        for (int i = 2; i < a.Length; i += 2)
            if (a[i] != b[i] || a[i].Length != 0 && a[i-1] != b[i-1]) return false;
        return true;
    }

    internal sealed class Model
    {
        internal readonly SupportModels.Model Input;
        internal readonly string Seed, Output;
        internal readonly List<Identity> Identities = new();
        internal readonly List<Identity> Locals = new();
        internal readonly List<Identity> Overrides = new();
        internal readonly Dictionary<int,(Model Target, string Code, string Title)> OriginalInstances = new();
        internal readonly List<XElement> Labels = new();
        internal IEnumerable<Identity> AllIdentities => Identities.Concat(Locals).Concat(Overrides);
        internal readonly List<Identity> Versions = new();
        internal readonly HashSet<Model> Contexts = new();
        internal readonly List<(Model Target, int Index, Identity Expected)> Occurrences = new();
        internal int Current;
        internal readonly HashSet<Model> Dependencies = new();
        internal Model(SupportModels.Model input, string seed, string output) =>
            (Input, Seed, Output) = (input, seed, output);
        internal string Alias => Path.GetFileNameWithoutExtension(Output);
        internal string Hash()
        {
            using var stream = File.OpenRead(Output);
            using var sha = SHA256.Create();
            return Convert.ToBase64String(sha.ComputeHash(stream));
        }
        internal XElement Save() => new("model", new XAttribute("file", Path.GetFileName(Input.Source)),
            new XAttribute("safe", Path.GetFileName(Output)), new XAttribute("hash", Hash()), Identities.Select(i => i.Save()),
            Overrides.Count == 0 ? null : new XElement("instances", Overrides.Select(i => i.Save())),
            Locals.Count == 0 ? null : new XElement("locals", Locals.Select(i => i.Save())), Labels);
    }

    // Change the product data of the existing embodiments in place on the
    // isolated copy. Their GUIDs, parent links, handedness and geometry stay
    // with the native document. XML order is not the COM embodiment index.
    internal static void TransformVersions(XDocument xml, Model file, int count, bool restore, bool verify)
    {
        var records = xml.Descendants("infObject").Where(e => (string?)e.Attribute("type") == "embodiment").ToList();
        if (records.Count != count || count < 1)
            throw new UserInputException("Не подтверждено число исполнений " + file.Alias + ".");
        records.AddRange(xml.Descendants("infObject").Where(e => (string?)e.Attribute("type") == "body"));
        var keys = new HashSet<string>();
        foreach (var record in records)
        {
            bool body = (string?)record.Attribute("type") == "body";
            string key = (string?)record.Attribute("id") ?? "";
            XElement? Field(XElement? e, string id) => e?.Elements("property").FirstOrDefault(p => (string?)p.Attribute("id") == id);
            var marking = Field(record,"marking");
            string Read(string id) => (string?)Field(marking,id)?.Attribute("value") ?? "";
            var title = Field(record,"name");
            string name = (string?)title?.Attribute("value") ?? "";
            string number = Read("base");
            bool keep = (string?)Field(record,"format")?.Attribute("value") == "БЧ";
            if (body && number.Length == 0 && !keep) continue;
            if (key.Length == 0 || !keys.Add(key) || Field(marking,"base") == null || title == null)
                throw new UserInputException("Не подтверждены свойства исполнения " + file.Alias + ".");
            string Suffix(string kind) => Read(kind+"Number").Length == 0 ? "" : Read(kind+"Delimiter")+Read(kind+"Number");
            string suffix = Suffix("embodiment") + Suffix("additional") + Suffix("document");
            string display = (number + suffix).Trim();
            Identity entry;
            if (!restore && !verify)
            {
                string alias = file.Alias + (body ? "-B" + keys.Count.ToString("0000") : "");
                entry = new Identity { Key = key, Body = body ? keys.Count : 0, Code = display, Title = name,
                    Alias = (alias + suffix).Trim(), KeepTitle = keep, StructuredCode = number,
                    Label = keep ? name : (body ? "Элемент " : "Модель ") + alias };
                file.Identities.Add(entry);
            }
            else
            {
                entry = file.Identities.SingleOrDefault(i => i.Key == key) ??
                    throw new UserInputException("Изменился состав исполнений " + file.Alias + ".");
                bool original = restore && verify;
                if (display != (original ? entry.Code : entry.Alias) || name != (original ? entry.Title : entry.Label) ||
                    keep != entry.KeepTitle || body != (entry.Body != 0))
                    throw new UserInputException("Не подтверждены данные исполнения " + file.Alias + ".");
            }
            if (verify) continue;
            string masked = file.Alias + (body ? "-B" + entry.Body.ToString("0000") : "");
            Field(marking,"base")!.SetAttributeValue("value", restore ? entry.StructuredCode : masked);
            if (!keep) title.SetAttributeValue("value",restore ? entry.Title : entry.Label);
        }
        if (file.Identities.Count != keys.Count)
            throw new UserInputException("В копии изменилось число свойств исполнений " + file.Alias + ".");
    }

    internal readonly List<Model> Models = new();
    internal readonly bool Restore;
    private readonly string temporary = Path.Combine(Path.GetTempPath(), "KDT-Private-" + Guid.NewGuid().ToString("N"));
    private readonly string code = Guid.NewGuid().ToString("N").Substring(0, 10).ToUpperInvariant();
    private readonly Dictionary<string, Model> paths = new(StringComparer.OrdinalIgnoreCase);
    internal readonly string Folder;
    internal SupportModels.Model[] Files { get; private set; } = Array.Empty<SupportModels.Model>();

    private SupportPrivacy(string? destination)
    {
        Restore = destination != null;
        Folder = destination ?? temporary;
        if (Directory.Exists(temporary) || Directory.Exists(destination))
            throw new UserInputException("Для комплекта нужна новая папка.");
        Directory.CreateDirectory(temporary);
    }

    private void Add(SupportModels.Model input, string name, IEnumerable<Identity>? identities = null)
    {
        input.Verify();
        var output = Path.Combine(Folder, name);
        var seed = Path.Combine(temporary, "seed-" + Models.Count + Path.GetExtension(name));
        var model = new Model(input, seed, output);
        if (identities != null) model.Identities.AddRange(identities);
        paths.Add(input.Source, model);
        paths.Add(seed, model);
        paths.Add(output, model);
        Models.Add(model);
        File.Copy(input.Source, seed, false);
        File.SetAttributes(seed, FileAttributes.Normal);
        input.Verify();
    }

    internal Model Resolve(Model owner, string raw, bool context = false)
    {
        foreach (string baseFile in new[] { owner.Input.Source, owner.Seed, owner.Output })
            if (paths.TryGetValue(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(baseFile)!, raw)), out var model))
                return model;
        // When opening a seed, KOMPAS expands relative paths against the
        // scratch directory. Resolve the entire suffix, including subfolders.
        var prefix = temporary + Path.DirectorySeparatorChar;
        if (raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            var local = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(owner.Input.Source)!, raw.Substring(prefix.Length)));
            if (paths.TryGetValue(local, out var model)) return model;
        }
        if (!Restore)
        {
            var name = Path.GetFileName(raw);
            var matches = Models.Where(m => StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(m.Input.Source), name)).ToArray();
            if (matches.Length == 1) return matches[0];
            if (context && matches.Length == 0 && Path.GetExtension(name).Equals(".a3d",StringComparison.OrdinalIgnoreCase))
            {
                string WithoutDocumentCode(string file) => Regex.Replace(Path.GetFileName(file),
                    @"(?<=\d)\s*Э?СБ(?=\s*[-–])", "", RegexOptions.IgnoreCase);
                matches = Models.Where(m=>StringComparer.OrdinalIgnoreCase.Equals(WithoutDocumentCode(m.Input.Source),
                    WithoutDocumentCode(name))).ToArray();
                if (matches.Length == 1) return matches[0];
                // A copied in-context feature can still name the assembly it
                // was authored in. Never use this fallback for a component.
                var parents = Models.Where(m => m.Dependencies.Contains(owner)).ToArray();
                var direct = parents.Where(m => !parents.Any(p => p != m && m.Dependencies.Contains(p))).ToArray();
                if (matches.Length == 0 && direct.Length == 1) return direct[0];
            }
        }
        throw new UserInputException("Не удалось однозначно сопоставить ссылку «" + Path.GetFileName(raw) +
            "» в модели «" + Path.GetFileName(owner.Input.Source) + "» с выбранным комплектом.");
    }

    internal static SupportPrivacy Prepare(SupportModels.Model[] files, IProgress<string>? progress, CancellationToken token)
    {
        if (files.Length == 0 || files.Length >= 5000 || files.Any(f => !SupportModels.IsModel(f.Source)) ||
            files.Sum(f => f.Size) > SupportModels.Limit)
            throw new UserInputException("Проверьте состав и размер моделей для передачи.");
        var job = new SupportPrivacy(null);
        try
        {
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                string ext = Path.GetExtension(file.Source).ToLowerInvariant();
                string prefix = ext == ".a3d" ? "A" : "D";
                job.Add(file, $"{prefix}-{job.code}-{job.Models.Count + 1:0000}{ext}");
            }
            progress?.Report("Проверка ссылок в копиях");
            KompasAssembly.WithSupportSession(cad => cad.TransformSupport(job, progress, token));
            progress?.Report("Проверка обозначений и метаданных");
            var audit = new SupportAudit(job.Models);
            var result = new List<SupportModels.Model>();
            foreach (var model in job.Models)
            {
                token.ThrowIfCancellationRequested();
                model.Input.Verify();
                try { audit.Verify(model.Output, token); }
                catch (UserInputException ex) { throw new UserInputException(model.Alias + " · " + ex.Message); }
                result.Add(Prepared(model.Output));
            }
            var map = new XElement("models", job.Models.Select(m => m.Save()));
            string path = Path.Combine(job.Folder, "KDT-" + job.code + ".kdtmap");
            var sealedMap = SupportOwner.Encrypt(Encoding.UTF8.GetBytes(map.ToString(SaveOptions.DisableFormatting)));
            if (sealedMap.Length > 16_000_000) throw new UserInputException("Слишком большая таблица имён. Сократите комплект.");
            using (var file = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(sealedMap, 0, sealedMap.Length);
            result.Add(Prepared(path));
            if (result.Sum(m => m.Size) > SupportModels.Limit)
                throw new UserInputException("После обезличивания комплект больше 100 МБ.");
            job.Files = result.ToArray();
            return job;
        }
        catch { job.Dispose(); throw; }
    }

    private static SupportModels.Model Prepared(string file) =>
        new(new FileInfo(file), "Assembly/" + Path.GetFileName(file), false);

    private static string Name(string file)
    {
        if (file.Length > 230 || file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !SupportModels.IsModel(file) || file != Path.GetFileName(file) ||
            Regex.IsMatch(file, @"^(?:con|prn|aux|nul|com[0-9]|lpt[0-9])\s*\.", RegexOptions.IgnoreCase))
            throw new UserInputException("Недопустимое имя модели в таблице восстановления.");
        return file;
    }

    internal static string RecoveryFolder(string root, int longest)
    {
        // KOMPAS v23 SaveAs can return without writing for a MAX_PATH name.
        // Preserve the component name and shorten only our new directory.
        string id = Guid.NewGuid().ToString("N").Substring(0, 8);
        string path = Path.Combine(root, "Восстановлено-" + id);
        if (path.Length + 1 + longest >= 250) path = Path.Combine(root, "R" + id);
        if (path.Length + 1 + longest >= 260)
            throw new UserInputException("Слишком длинный путь для КОМПАСа. Распакуйте комплект в короткую папку, например C:\\KDT, и повторите восстановление.");
        return path;
    }

    internal static string Recover(string mapFile, string keyFile, string password, IProgress<string>? progress, CancellationToken token)
    {
        if (new FileInfo(mapFile).Length > 16_000_000) throw new UserInputException("Слишком большая таблица восстановления.");
        byte[] plain = SupportOwner.Decrypt(File.ReadAllBytes(mapFile), keyFile, password);
        using var stream = new MemoryStream(plain, false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var map = XElement.Load(reader);
        string root = Path.GetDirectoryName(Path.GetFullPath(mapFile))!;
        string folder = RecoveryFolder(root, map.Elements("model")
            .Select(e => ((string?)e.Attribute("file") ?? "").Length).DefaultIfEmpty(0).Max());
        using var job = new SupportPrivacy(folder);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plan = new SupportModels();
        long total = 0;
        foreach (var entry in map.Elements("model"))
        {
            token.ThrowIfCancellationRequested();
            string safe = Name((string)entry.Attribute("safe")!);
            string original = Name((string)entry.Attribute("file")!);
            if (!Regex.IsMatch(safe, @"^[AD]-[0-9A-F]{10}-[0-9]{4}\.[am]3d$") ||
                !Path.GetExtension(original).Equals(Path.GetExtension(safe), StringComparison.OrdinalIgnoreCase))
                throw new UserInputException("Неверное имя копии.");
            string source = Path.Combine(root, safe);
            plan.Add(source);
            if (plan.Files.Count != job.Models.Count + 1 || plan.Files.Count >= 5000 ||
                (total += plan.Files.Last().Size) > SupportModels.Limit)
                throw new UserInputException("Не все модели комплекта доступны. Положите их рядом с таблицей.");
            string name = original;
            for (int i = 2; !used.Add(name); i++)
                name = Path.GetFileNameWithoutExtension(original) + $" ({i})" + Path.GetExtension(original);
            if (folder.Length + 1 + name.Length >= 260)
                throw new UserInputException("Слишком длинный путь. Распакуйте комплект в более короткую папку.");
            job.Add(plan.Files.Last(), name, entry.Elements("item").Select(Identity.Load));
            job.Models.Last().Overrides.AddRange(entry.Elements("instances").Elements("item").Select(Identity.Load));
            job.Models.Last().Locals.AddRange(entry.Elements("locals").Elements("item").Select(Identity.Load));
            job.Models.Last().Labels.AddRange(entry.Elements("label"));
            using var input = File.OpenRead(job.Models.Last().Seed);
            using var sha = SHA256.Create();
            if (Convert.ToBase64String(sha.ComputeHash(input)) != (string?)entry.Attribute("hash"))
                throw new UserInputException("Файл изменён или относится к другому комплекту. Возьмите исходную копию из обращения.");
        }
        if (job.Models.Count == 0) throw new UserInputException("Пустая таблица восстановления.");
        Directory.CreateDirectory(folder);
        try { KompasAssembly.WithSupportSession(cad => cad.TransformSupport(job, progress, token)); }
        catch (Exception ex) { throw new UserInputException("Восстановление не завершено. Проверьте папку " + folder + "\n" + ex.Message); }
        // A rebuild of the root can make v23 create backups of subordinate
        // copies. Move only the matching sidecars from this job's new folder
        // to its scratch directory. No source or pre-existing folder is used.
        foreach (var model in job.Models)
        {
            string backup = model.Output + ".bak";
            if (File.Exists(backup) && (File.GetAttributes(backup) & FileAttributes.ReparsePoint) == 0 &&
                (File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0)
                File.Move(backup, model.Seed + ".bak.generated");
        }
        return folder;
    }

    public void Dispose()
    {
        try
        {
            if (!Directory.Exists(temporary) || (File.GetAttributes(temporary) & FileAttributes.ReparsePoint) != 0) return;
            foreach (string file in Directory.GetFiles(temporary)) File.Delete(file);
            Directory.Delete(temporary);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SessionDiagnostics.Note("Очистка копий · " + ex.GetType().Name);
        }
    }
}
