using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace KompasDrawingTools;

internal sealed class SpecificationRows
{
    private sealed class Entry
    {
        internal string Title = "", Units = "", Id = "";
        internal int Section;
        internal decimal Quantity;
        internal bool Unknown;
    }
    private readonly Dictionary<string,Entry> entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> blanks = new();
    private readonly Dictionary<string,HashSet<string>> names = new(StringComparer.OrdinalIgnoreCase);
    internal string? UniqueName(string code)
    {
        return names.TryGetValue(Key(code), out var found) && found.Count == 1 ? found.First() : null;
    }
    internal bool Stale;
    internal int Count => entries.Count;
    private static string Key(string s) => Regex.Replace(s.Trim(), @"\s+", " ");

    // Draw=false also occurs on members folded into one displayed position.
    // Read the quantity column of each member, never its group total.
    internal void Add(int section, string position, string code, string name, string quantity, string note)
    {
        if (!int.TryParse(position, out int number) || number <= 0) return;
        code = AssemblyNumber(code);
        string units = section == 35 ? Key(note) : "";
        // The materials section can carry the complete amount in the note.
        // Never treat part dimensions or an arbitrary comment as a quantity.
        if (section == 35 && string.IsNullOrWhiteSpace(quantity))
        {
            var amount = Regex.Match(units, @"^(\d+(?:[.,]\d+)?)\s*(кг|г|т|м|мм|м[²³23]|л|шт\.?)$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (amount.Success)
            {
                quantity = amount.Groups[1].Value;
                units = amount.Groups[2].Value;
            }
        }
        units = units.Replace('²','2').Replace('³','3').TrimEnd('.');
        string title = Key(code + " " + name);
        string id = code.Length > 0 ? "code/" + Key(code) : "name/" + Key(name);
        if (code.Length > 0 && name.Length > 0)
        {
            if (!names.TryGetValue(Key(code), out var found))
                names.Add(Key(code), found = new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            found.Add(Key(name));
        }
        if (name.Length == 0)
        {
            if (code.Length == 0) id = "position/" + number;
            blanks.Add("Поз. " + number + " · нет наименования" + (code.Length == 0 ? "" : " · " + code));
        }
        string key = section + "\0" + id + "\0" + units;
        if (!entries.TryGetValue(key, out var entry))
            entries.Add(key, entry = new Entry { Title = title == "" ? "Поз. " + number : title, Units = units, Id = id, Section = section });
        if (decimal.TryParse(quantity.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out decimal value)) entry.Quantity += value;
        else entry.Unknown = true;
    }

    internal IEnumerable<string> Differences(SpecificationRows drawing)
    {
        string Value(Entry? row) => row == null ? "нет строки" : row.Unknown ?
            "количество не указано" + (row.Units == "" ? "" : " (примечание «" + row.Units + "»)") :
            (row.Quantity.ToString("0.#########", CultureInfo.GetCultureInfo("ru-RU")) + " " + row.Units).Trim();

        // Match exact rows first. Only a unique unmatched pair may move
        // between sections. Different material units must stay separate.
        var left = entries.Where(p => !drawing.entries.ContainsKey(p.Key)).Select(p => p.Value);
        var right = drawing.entries.Where(p => !entries.ContainsKey(p.Key)).Select(p => p.Value);
        var consumed = new HashSet<Entry>();
        var moves = new Dictionary<Entry,Entry>();
        string Identity(Entry e) => e.Id + "\0" + e.Units;
        var candidates = right.ToLookup(Identity, StringComparer.OrdinalIgnoreCase);
        foreach (var group in left.GroupBy(Identity, StringComparer.OrdinalIgnoreCase))
        {
            if (!group.Key.StartsWith("code/", StringComparison.Ordinal) || group.Count() != 1) continue;
            var others = candidates[group.Key];
            if (others.Count() != 1) continue;
            moves.Add(group.First(), others.First());
            consumed.Add(others.First());
        }
        foreach (string key in entries.Keys.Union(drawing.entries.Keys, StringComparer.OrdinalIgnoreCase))
        {
            entries.TryGetValue(key, out var a);
            drawing.entries.TryGetValue(key, out var b);
            if (b != null && consumed.Contains(b)) continue;
            if (a != null && b == null) moves.TryGetValue(a, out b);
            bool moved = a != null && b != null && a.Section != b.Section;
            if (!moved && a != null && b != null && !a.Unknown && !b.Unknown && a.Quantity == b.Quantity) continue;
            string title = a?.Title ?? b!.Title;
            if (a != null && b != null && !a.Title.Equals(b.Title, StringComparison.OrdinalIgnoreCase))
                title += " / " + b.Title;
            if (moved) title += $" · разные разделы (A3D {a!.Section} → CDW {b!.Section})";
            yield return $"{AssemblyAnalysis.Clean(title)} · A3D {AssemblyAnalysis.Clean(Value(a))} · CDW {AssemblyAnalysis.Clean(Value(b))}";
        }
    }

    internal IEnumerable<string> MissingNames(SpecificationRows drawing) => blanks.Union(drawing.blanks)
        .Select(s => s + (blanks.Contains(s) && drawing.blanks.Contains(s) ? " в обоих документах" :
            blanks.Contains(s) ? " в A3D" : " в CDW"));

    // Model numbers come from IEmbodimentsManager without the document code.
    // Filenames, stamp text and specification columns can be flattened strings.
    internal static string AssemblyNumber(string text) =>
        Regex.Replace(Key(ExportFiles.CleanMarking(text)), @"(?:\s+|(?<=\d))Э?СБ$", "",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool MatchesCode(string text, string code) =>
        code.Length > 0 && AssemblyNumber(text).Equals(Key(code), StringComparison.OrdinalIgnoreCase);
}

// Build the drawing index once per comparison. Keep archive copies out of
// automatic selection, even if their designation happens to match.
internal sealed class SpecificationDrawings
{
    private readonly Dictionary<string,List<string>> byCode = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
    internal int Inaccessible { get; private set; }
    internal void Scan(string root, CancellationToken token, bool recursive = true)
    {
        var folders = new Stack<string>();
        folders.Push(root);
        while (folders.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var path = folders.Pop();
            if (!seen.Add(path)) continue;
            try
            {
                foreach (var folder in new DirectoryInfo(path).EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if ((folder.Attributes & FileAttributes.ReparsePoint) != 0 || folder.Name.StartsWith("~")) continue;
                    if ((folder.Attributes & FileAttributes.Directory) != 0)
                    {
                        if (recursive && !Regex.IsMatch(folder.Name, @"^(?:архив|archive|backup|backups|old|старые)(?:$|[\s_.-])", RegexOptions.IgnoreCase))
                            folders.Push(folder.FullName);
                        continue;
                    }
                    if (!folder.Extension.Equals(".cdw", StringComparison.OrdinalIgnoreCase)) continue;
                    var stem = Path.GetFileNameWithoutExtension(folder.Name);
                    string code = Regex.Split(stem, @"\s+[-_–—]\s*|\s*_\s+")[0];
                    code = SpecificationRows.AssemblyNumber(code);
                    if (!byCode.TryGetValue(code, out var files)) byCode.Add(code, files = new List<string>());
                    files.Add(folder.FullName);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Inaccessible++; }
        }
    }

    internal string[] Find(string code) => byCode.TryGetValue(code, out var files)
        ? files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray() : Array.Empty<string>();
}

internal sealed partial class KompasAssembly
{
    internal string CompareSpecifications(AssemblyComposition data, CancellationToken token, Action<string> status,
        Func<string,string[],string?>? choose = null)
    {
        using var original = ActiveAssembly();
        data.Complete.CheckCurrent(Read(token));
        if (original.GetBool("Changed"))
            throw new UserInputException("Сверка читает сохранённые файлы. Проверьте изменения, сохраните сборку и обновите состав.");
        token.ThrowIfCancellationRequested();
        status("Открытие отдельного сеанса для сверки…");
        // Opening even a read-only associated CDW can dirty the active A3D.
        // Keep all reads in a new empty KOMPAS instance. Never clear Changed.
        var type = Type.GetTypeFromProgID("KOMPAS.Application.5") ??
            throw new UserInputException("Недоступен отдельный сеанс КОМПАСа.");
        var raw = Activator.CreateInstance(type)!;
        try
        {
            using var api = ComDispatch.FromRuntimeObject(raw);
            using var session = new KompasAssembly(api);
            using var docs = session.application.RequireObject("Documents");
            if (session.application.IsSameObject(application) || session.application.GetBool("Visible") || docs.GetInt("Count") != 0)
                throw new UserInputException("Не удалось запустить отдельный сеанс КОМПАСа для чтения спецификаций.");
            try
            {
                using var activeDocs = application.RequireObject("Documents");
                var report = session.CompareSaved(data.Complete, original, activeDocs, token, status, choose);
                if (!original.GetBool("Active") || original.GetBool("Changed"))
                    throw new UserInputException("За время сверки активная сборка изменилась. Обновите состав.");
                return report;
            }
            finally
            {
                if (!session.application.GetBool("Visible")) session.application.Call("Quit");
            }
        }
        finally { Marshal.ReleaseComObject(raw); }
    }

    private string CompareSaved(AssemblyComposition data, ComDispatch original, ComDispatch activeDocs,
        CancellationToken token, Action<string> status, Func<string,string[],string?>? choose)
    {
        using var docs = application.RequireObject("Documents");
        var index = new SpecificationDrawings();
        string root = Path.GetDirectoryName(data.Product.FileName)!;
        index.Scan(root, token);
        var assemblies = data.Complete.Rows.Where(r => r.Kind is ComponentKind.Product or ComponentKind.Assembly &&
            !r.Purchased && r.ExportMarking != "" && r.FileName.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase));
        var findings = new List<string>();
        var skipped = new List<string>();
        int pairs = 0, changed = 0, stale = 0;
        int messages = application.GetInt("HideMessage");
        try
        {
            application.Set("HideMessage", 2);
            foreach (var row in assemblies)
            {
                token.ThrowIfCancellationRequested();
                if (!original.GetBool("Active")) throw new UserInputException("Активная сборка сменилась. Сверка остановлена.");
                string code = row.ExportMarking;
                status("Сверка спецификаций · " + code);
                try
                {
                    string folder = Path.GetDirectoryName(row.FileName)!;
                    if (!folder.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                        !folder.Equals(root, StringComparison.OrdinalIgnoreCase))
                    {
                        index.Scan(folder, token, false);
                        string external = Path.Combine(folder, "КД");
                        if (Directory.Exists(external)) index.Scan(external, token);
                    }
                    var files = index.Find(code);
                    if (files.Length == 0) throw new UserInputException("чертёж не найден");
                    string? candidate = files.Length == 1 ? files[0] : choose?.Invoke(code, files);
                    if (candidate == null || !files.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                        throw new UserInputException("несколько подходящих чертежей, выбор пропущен");
                    token.ThrowIfCancellationRequested();
                    var model = ReadFile(row.FileName, false);
                    var drawing = ReadFile(candidate, true);
                    var differences = model.Differences(drawing).ToArray();
                    var notes = differences.Concat(model.MissingNames(drawing)).ToList();
                    foreach (var child in data.Complete.UniqueComponents.Where(n => n.Parent?.Item == row &&
                        n.Item.NameFromFile && n.Item.ExportMarking.Length > 0))
                    {
                        var item = child.Item;
                        if (drawing.UniqueName(item.ExportMarking) is string name)
                            notes.Add($"{item.Description} · по обозначению в CDW «{name}»");
                    }
                    if (model.Stale || drawing.Stale) stale++;
                    if (differences.Length > 0) changed++;
                    if (notes.Count > 0) findings.Add(row.Description + "\r\n" + string.Join("\r\n", notes));
                    pairs++;
                }
                catch (Exception ex) when (ex is COMException or UserInputException or IOException or UnauthorizedAccessException)
                {
                    skipped.Add(code + " · " + ex.Message);
                }

                SpecificationRows ReadFile(string path, bool drawing)
                {
                    using var live = activeDocs.GetObject("Item", path);
                    if (live != null && live.GetBool("Changed"))
                        throw new UserInputException("есть несохранённые изменения в " + Path.GetFileName(path));
                    using var open = docs.GetObject("Item", path);
                    using var doc = open?.Retain() ?? docs.Call("Open", path, false, true) as ComDispatch ??
                        throw new UserInputException("Не удалось открыть " + Path.GetFileName(path));
                    if (!path.Equals(doc.Get<string>("PathName"), StringComparison.OrdinalIgnoreCase) ||
                        open == null && doc.GetBool("Visible"))
                        throw new UserInputException("КОМПАС вернул другой документ");
                    try
                    {
                        using var spec = As(doc, drawing ? "IKompasDocument2D" : "IKompasDocument3D");
                        if (drawing)
                        {
                            using var sheets = doc.RequireObject("LayoutSheets");
                            using var first = sheets.RequireObject("Item", 0);
                            using var stamp = first.RequireObject("Stamp");
                            using var cell = stamp.RequireObject("Text", 2);
                            if (!SpecificationRows.MatchesCode(cell.Get<string>("Str"), code))
                                throw new UserInputException("Проверьте обозначение в штампе чертежа");
                        }
                        else
                        {
                            using var top = spec.RequireObject("TopPart");
                            using var versions = As(top, "IEmbodimentsManager");
                            if (versions.GetInt("CurrentEmbodimentIndex") != row.Embodiment)
                                throw new UserInputException("В файле выбрано другое исполнение");
                        }
                        using var descriptions = spec.RequireObject("SpecificationDescriptions");
                        if (descriptions.GetInt("Count") != 1)
                            throw new UserInputException("Нет однозначной спецификации в " + Path.GetFileName(path));
                        using var description = descriptions.RequireObject("Item", 0);
                        using var objects = description.RequireObject("BaseObjects");
                        var result = new SpecificationRows { Stale = description.GetBool("NeedRebuild") || doc.GetBool("Changed") };
                        int count = objects.GetInt("Count");
                        for (int i = 0; i < count; i++)
                        {
                            token.ThrowIfCancellationRequested();
                            using var obj = objects.RequireObject("Item", i);
                            var fields = SpecificationColumns(obj);
                            result.Add(obj.GetInt("Section"), fields[3], fields[4], fields[5], fields[6], fields[7]);
                        }
                        if (result.Count == 0) throw new UserInputException("Нет позиций в " + Path.GetFileName(path));
                        return result;
                    }
                    finally { if (open == null) doc.Call("Close", 0); }
                }
            }
        }
        finally { application.Set("HideMessage", messages); }
        if (index.Inaccessible > 0) findings.Add($"Недоступно папок при поиске чертежей · {index.Inaccessible}");
        if (skipped.Count > 0) findings.Add("Пропущены\r\n" + string.Join("\r\n", skipped));
        string summary = $"Сверено пар {pairs} · с расхождениями {changed} · пропущено {skipped.Count}";
        if (stale > 0) summary += $"\r\nВ {stale} парах есть изменения или требуется перестроение. Уточните актуальность КД.";
        return summary + "\r\nСравнение встроенных спецификаций полного изделия. Файлы не изменялись.\r\n\r\n" +
            string.Join("\r\n\r\n", findings.Select(f => string.Join("\r\n", f.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).Select(AssemblyAnalysis.Clean))));
    }

    private static string[] SpecificationColumns(ComDispatch obj)
    {
        using var columns = obj.RequireObject("Columns");
        var values = Enumerable.Repeat("", 8).ToArray();
        int count = columns.GetInt("Count");
        for (int i = 0; i < count; i++)
        {
            using var col = columns.RequireObject("Item", i);
            int type = col.GetInt("ColumnType");
            if (type < 3 || type > 7) continue;
            using var text = col.GetObject("Text");
            values[type] = text?.Get<string>("Str").Trim() ?? "";
        }
        return values;
    }
}
