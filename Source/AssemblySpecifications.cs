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
        internal string Title = "", Units = "";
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
        string units = section == 35 ? Key(note) : "";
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
            entries.Add(key, entry = new Entry { Title = title == "" ? "Поз. " + number : title, Units = units });
        if (decimal.TryParse(quantity.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out decimal value)) entry.Quantity += value;
        else entry.Unknown = true;
    }

    internal IEnumerable<string> Differences(SpecificationRows drawing)
    {
        string Value(Entry? row) => row == null ? "нет строки" : row.Unknown ? "количество не указано" :
            (row.Quantity.ToString("0.#########", CultureInfo.GetCultureInfo("ru-RU")) + " " + row.Units).Trim();
        foreach (string key in entries.Keys.Union(drawing.entries.Keys, StringComparer.OrdinalIgnoreCase))
        {
            entries.TryGetValue(key, out var a);
            drawing.entries.TryGetValue(key, out var b);
            // When a designation is present the drawing may abbreviate a
            // compound profile caption. Compare the position by code and unit.
            if (a != null && b != null && !a.Unknown && !b.Unknown && a.Quantity == b.Quantity) continue;
            string title = a?.Title ?? b!.Title;
            if (a != null && b != null && !a.Title.Equals(b.Title, StringComparison.OrdinalIgnoreCase))
                title += " / " + b.Title;
            yield return $"{title} · A3D {Value(a)} · CDW {Value(b)}";
        }
    }

    internal IEnumerable<string> MissingNames(SpecificationRows drawing) => blanks.Union(drawing.blanks)
        .Select(s => s + (blanks.Contains(s) && drawing.blanks.Contains(s) ? " в обоих документах" :
            blanks.Contains(s) ? " в A3D" : " в CDW"));

    internal static bool MatchesCode(string text, string code)
    {
        string value = Regex.Replace(Key(text), @"\s+СБ$", "", RegexOptions.IgnoreCase);
        return code.Length > 0 && value.Equals(Key(code), StringComparison.OrdinalIgnoreCase);
    }
}

internal sealed partial class KompasAssembly
{
    internal string CompareSpecifications(AssemblyComposition data, CancellationToken token, Action<string> status)
    {
        using var original = ActiveAssembly();
        data.Complete.CheckCurrent(Read(token));
        using var docs = application.RequireObject("Documents");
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
                    var files = new[] { folder, Path.Combine(folder, "КД") }.Where(Directory.Exists)
                        .SelectMany(d => Directory.EnumerateFiles(d, "*.cdw"))
                        .Where(f => SpecificationRows.MatchesCode(Path.GetFileNameWithoutExtension(f)
                            .Split(new[] { " - " }, StringSplitOptions.None)[0], code)).ToArray();
                    if (files.Length != 1)
                        throw new UserInputException(files.Length == 0 ? "чертёж не найден" : "несколько подходящих чертежей");
                    var model = ReadFile(row.FileName, false);
                    var drawing = ReadFile(files[0], true);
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
                    finally { if (open == null) CloseHidden(doc, original); }
                }
            }
        }
        finally { application.Set("HideMessage", messages); }
        if (skipped.Count > 0) findings.Add("Пропущены\r\n" + string.Join("\r\n", skipped));
        string summary = $"Сверено пар {pairs} · с расхождениями {changed} · пропущено {skipped.Count}";
        if (stale > 0) summary += $"\r\nВ {stale} парах есть изменения или требуется перестроение. Уточните актуальность КД.";
        return summary + "\r\nСравнение встроенных спецификаций полного изделия. Файлы не изменялись.\r\n\r\n" +
            string.Join("\r\n\r\n", findings);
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
