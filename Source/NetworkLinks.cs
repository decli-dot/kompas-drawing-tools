using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace KompasDrawingTools;

// Offline hints only. A stored UNC string may be historical. Never resolve it,
// pass it to the shell or COM, or include it in the diagnostic log.
internal sealed class NetworkLinks
{
    internal enum Kind { Layout, Image, External, FormerLocation, Skipped }
    internal sealed class Finding
    {
        internal readonly string Document, Target;
        internal readonly Kind Type;
        internal bool ToAssembly => Type == Kind.External &&
            Document.EndsWith(".m3d", StringComparison.OrdinalIgnoreCase) &&
            Target.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase);
        // The old path can also be an external reference context. An
        // offline string match is only a hint, never proof of an active link.
        internal bool PossibleAssemblyContext => (Type is Kind.External or Kind.FormerLocation) &&
            Document.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase) &&
            Target.EndsWith("\\" + Path.GetFileName(Document), StringComparison.OrdinalIgnoreCase);
        internal string Category => Type switch
        {
            Kind.Layout => "Оформление",
            Kind.Image => "Изображение",
            Kind.External => ToAssembly ? "К сборке" : "Ссылка",
            Kind.FormerLocation => "Прежний путь",
            _ => "Пропущено"
        };

        internal Finding(string document, Kind type, string target) =>
            (Document, Type, Target) = (document, type, target);
    }

    internal readonly List<Finding> Rows = new();
    internal int Checked { get; private set; }
    internal int WithLinks { get; private set; }
    internal int OnlyHistory { get; private set; }
    internal int Skipped { get; private set; }
    internal bool Limited { get; private set; }

    private const int MaxFiles = 5000, MaxRows = 10000;
    private static readonly Regex Share = new(
        @"^\\\\[a-zA-Z0-9._\-\u0400-\u04ff]{1,128}\\[^\\/\x00-\x1f<>:""|?*]+\\",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private const string FileType = @"\.(lyt|m3d|a3d|cdw|spw|frw|lat|bmp|jpg|png|jpeg|tbl|xlsx?|csv)";
    private static readonly Regex FieldExtension = new(FileType + @"\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Extension = new(FileType + @"(?![a-z0-9._\\/\-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static bool Supported(string name) =>
        Path.GetExtension(name).ToLowerInvariant() is ".a3d" or ".m3d" or ".cdw" or ".spw";

    // Check every ancestor from the drive root before enumerating children.
    internal static string LocalPath(string input)
    {
        if (!ComponentInspections.OnFixedDrive(input) || input.IndexOf(':', 2) >= 0)
            throw new UserInputException("Выберите локальную папку или файл на диске компьютера.");
        string path = Path.GetFullPath(input);
        string root = Path.GetPathRoot(path);
        if (path.Length <= root.Length)
            throw new UserInputException("Выберите папку проекта внутри диска.");
        string current = root;
        foreach (string part in path.Substring(root.Length).Split('\\'))
        {
            if (part.Length == 0) continue;
            current = Path.Combine(current, part);
            if ((File.GetAttributes(current) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                throw new UserInputException("Выберите папку или файл без перенаправления.");
        }
        return current;
    }

    internal static NetworkLinks Scan(string[] paths, bool folder, CancellationToken token, Action<int,int>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        var result = new NetworkLinks();
        var files = new List<string>();
        if (folder)
        {
            var pending = new Stack<string>();
            pending.Push(LocalPath(paths.Single()));
            int visited = 0;
            while (pending.Count > 0 && !result.Limited)
            {
                string dir = pending.Pop();
                token.ThrowIfCancellationRequested();
                try
                {
                    foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        if (++visited > 100000) { result.Limited = true; break; }
                        if (entry.Name.StartsWith("~") || (entry.Attributes &
                            (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.System | FileAttributes.Hidden)) != 0) continue;
                        if (entry is DirectoryInfo) pending.Push(entry.FullName);
                        else if (Supported(entry.Name))
                        {
                            if (files.Count >= MaxFiles) { result.Limited = true; break; }
                            files.Add(entry.FullName);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    result.Skip(dir, "Нет доступа к папке");
                }
            }
            files.Sort(StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            files.AddRange(paths.Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxFiles));
            result.Limited = paths.Length > MaxFiles;
        }

        AppDomain.CurrentDomain.AssemblyResolve += SupportArchive.Resolve;
        try
        {
            progress?.Invoke(0, files.Count);
            for (int i = 0; i < files.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (result.Rows.Count >= MaxRows) { result.Limited = true; break; }
                string file = files[i];
                try
                {
                    if (!Supported(file)) throw new InvalidDataException();
                    var rows = Inspect(LocalPath(file), token);
                    result.Checked++;
                    if (rows.Any(x => x.Type != Kind.FormerLocation)) result.WithLinks++;
                    else if (rows.Count != 0) result.OnlyHistory++;
                    int free = MaxRows - result.Rows.Count;
                    if (rows.Count > free) result.Limited = true;
                    result.Rows.AddRange(rows.Take(free));
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                {
                    result.Skip(file, ex is UserInputException ? ex.Message :
                        ex is UnauthorizedAccessException ? "Нет доступа к документу" : "Не удалось прочитать формат или файл занят");
                }
                progress?.Invoke(i + 1, files.Count);
            }
        }
        finally { AppDomain.CurrentDomain.AssemblyResolve -= SupportArchive.Resolve; }
        token.ThrowIfCancellationRequested();
        return result;
    }

    private void Skip(string document, string reason)
    {
        Skipped++;
        if (Rows.Count < MaxRows) Rows.Add(new Finding(document, Kind.Skipped, reason));
        else Limited = true;
    }

    private static List<Finding> Inspect(string file, CancellationToken token)
    {
        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > 256 * Workload.MiB) throw new UserInputException("Файл больше 256 МБ");
        long budget = 124 * Workload.MiB;
        var sections = SupportModelArchive.Read(input, ref budget, token, referencesOnly: true);
        byte[] data = sections.Single(s => s.FullName == "Contents").Data;
        byte[] info = sections.Single(s => s.FullName == "SysInfo").Data;
        if (info.Length < 38 || data.Length < 2 || info[0] != 'K' || info[1] != 'F' ||
            data[0] != 'K' || data[1] != 'F' || info[5] is < 21 or > 23 ||
            BitConverter.ToUInt16(info, 14) != 4096 || BitConverter.ToInt32(info, 24) != data.Length - 2)
            throw new UserInputException("Формат вне проверки");
        long pages = BitConverter.ToInt64(info, 6);
        if (pages is < 1 or > 100000 || pages > (info.Length - 28) / 10) throw new InvalidDataException();

        var rows = new List<Finding>();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int pos = 2, start = pos, remaining = 256 * 1024 * 1024;
        for (int page = 0; page < pages; page++)
        {
            token.ThrowIfCancellationRequested();
            int index = 28 + 10 * page;
            int count = BitConverter.ToUInt16(info, index + 8);
            if (BitConverter.ToInt64(info, index) != pos - 2 || count > 4096 || count > data.Length - pos)
                throw new InvalidDataException();
            pos += count;
            if (count == 4096 && page + 1 < pages) continue;
            int length = pos - start;
            bool Compressed(int at) => pos - at > 6 && data[at] == 0x78 && (0x7800 + data[at + 1]) % 31 == 0;
            if (Compressed(start))
            {
                // A full KF page can end a record as well as continue it. Only
                // accept another complete zlib stream at the next page boundary.
                while (start < pos)
                {
                    var bytes = SupportModelArchive.InflateFirst(data, start, pos - start, ref remaining,
                        token, 32 * 1024 * 1024, out int consumed) ?? throw new InvalidDataException();
                    start += consumed;
                    if (start < pos && (consumed % 4096 != 0 || !Compressed(start)))
                        throw new InvalidDataException();
                    Find(bytes, 0, bytes.Length, targets, token);
                }
            }
            else
            {
                if ((remaining -= length) < 0) throw new InvalidDataException();
                Find(data, start, pos, targets, token);
            }
            start = pos;
        }
        if (pos != data.Length) throw new InvalidDataException();
        foreach (string target in targets.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var type = target.Substring(target.LastIndexOf('.') + 1).ToLowerInvariant() switch
            {
                "lyt" => Kind.Layout,
                "bmp" or "jpg" or "jpeg" or "png" => Kind.Image,
                _ => Kind.External
            };
            rows.Add(new Finding(file, type, target));
        }

        var meta = sections.FirstOrDefault(e => e.FullName == "MetaProductInfo");
        if (meta != null)
        {
            // A previous location is not necessarily an active external reference.
            using var reader = XmlReader.Create(new MemoryStream(meta.Data, writable: false),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if (reader.NodeType != XmlNodeType.Element || reader.GetAttribute("id") != "fullFileName") continue;
                var value = reader.GetAttribute("value");
                if (value != null && value.Length <= 4096 && Share.IsMatch(value) &&
                    value.EndsWith("\\" + Path.GetFileName(file), StringComparison.OrdinalIgnoreCase))
                {
                    rows.Add(new Finding(file, Kind.FormerLocation, value));
                    break;
                }
            }
        }
        return rows;
    }

    // A UTF-16LE field may start on either byte alignment in a KF record.
    internal static void Find(byte[] data, int start, int end, HashSet<string> targets, CancellationToken token)
    {
        for (int i = start; i + 9 < end; i++)
        {
            if ((i & 0xffff) == 0) token.ThrowIfCancellationRequested();
            if (data[i] != '\\' || data[i + 1] != 0 || data[i + 2] != '\\' || data[i + 3] != 0 ||
                data[i + 4] == '\\' && data[i + 5] == 0) continue;
            int right = i + 4, stop = Math.Min(end, i + 4096);
            while (right + 1 < stop)
            {
                if (data[right + 1] == 0 && (data[right] < 32 || "<>:\"|?*".IndexOf((char)data[right]) >= 0)) break;
                right += 2;
            }
            string text = Encoding.Unicode.GetString(data, i, right - i);
            var share = Share.Match(text);
            if (!share.Success) continue;
            // A KF string can be immediately followed by the next string's length.
            // Its low byte may look like a letter after the extension. Respect a
            // valid UTF-16 character count, retaining the scan for unframed text.
            int count = i - start >= sizeof(int) ? BitConverter.ToInt32(data, i - sizeof(int)) : 0;
            var match = count > share.Length && count <= text.Length
                ? FieldExtension.Match(text, share.Length, count - share.Length)
                : Match.Empty;
            if (!match.Success) match = Extension.Match(text, share.Length);
            if (!match.Success) continue;
            targets.Add(text.Substring(0, match.Index + match.Length));
            if (targets.Count > 1024) throw new UserInputException("Слишком много ссылок в документе");
            i += 2 * (match.Index + match.Length) - 1;
        }
    }
}
