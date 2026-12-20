using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace KompasDrawingTools;

internal enum PackageMode { Copy, Replace, Previous, Pdf }
internal enum PdfMode { Separate, Album, Both }

internal sealed class PackageDocument
{
    internal readonly string Path;
    internal DesignationItem? Owner;
    internal PackageDocument(string path, DesignationItem? owner) { Path = path; Owner = owner; }
    internal bool Model => IsModel(Path);
    internal static bool IsModel(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() is ".a3d" or ".m3d";
    internal static bool IsDrawing(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() is ".cdw" or ".spw";

    internal static List<PackageDocument> Find(string folder, DesignationPlan? plan, CancellationToken token)
    {
        var result = new List<PackageDocument>();
        var pending = new Stack<string>();
        pending.Push(folder);
        var items = plan?.Items.Where(i => !i.Local && !i.Library).ToArray();
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            string dir = pending.Pop();
            foreach (string file in Directory.EnumerateFiles(dir))
            {
                token.ThrowIfCancellationRequested();
                if (items == null && IsModel(file)) result.Add(new PackageDocument(file, null));
                if (!IsDrawing(file) || System.IO.Path.GetFileName(file).StartsWith("~")) continue;
                if (items == null) { result.Add(new PackageDocument(file, null)); continue; }
                string stem = System.IO.Path.GetFileNameWithoutExtension(file);
                var match = items.Where(i => string.Equals(stem, System.IO.Path.GetFileNameWithoutExtension(i.Source.FileName),
                    StringComparison.OrdinalIgnoreCase) || i.Original.Length > 0 &&
                    (stem.Equals(i.Original, StringComparison.OrdinalIgnoreCase) ||
                     stem.StartsWith(i.Original + " ", StringComparison.OrdinalIgnoreCase) ||
                     stem.StartsWith(i.Original + "-", StringComparison.OrdinalIgnoreCase) ||
                     stem.StartsWith(i.Original + "_", StringComparison.OrdinalIgnoreCase))).ToArray();
                if (match.Length == 1) result.Add(new PackageDocument(file, match[0]));
            }
            foreach (string path in Directory.EnumerateDirectories(dir))
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0) pending.Push(path);
        }
        return result.OrderBy(d => d.Owner == null ? 0 : plan!.Items.IndexOf(d.Owner))
            .ThenBy(d => d.Path, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

internal sealed class PackageFile
{
    internal readonly string Source, Target;
    internal readonly DesignationItem? Owner;
    internal DesignationItem? Item => PackageDocument.IsModel(Target) ? Owner : null;
    internal readonly HashSet<string> ExpectedLinks = new(AssemblyPackage.Paths);
    internal readonly HashSet<string> ExpectedContexts = new(AssemblyPackage.Paths);
    internal readonly List<ComponentNode> Removals = new();
    internal int? RemainingParts;
    internal readonly List<(string Path, int Version, double[] Placement)> ExpectedPositions = new();
    internal readonly List<string> DetachedPatterns = new();
    internal string? ExpectedMarking;
    internal readonly DateTime Time;
    internal PackageFile(string source, string target, DesignationItem? item)
    {
        Source = source;
        Target = target;
        Owner = item;
        Time = File.GetLastWriteTimeUtc(source);
    }
    internal void Check()
    {
        CheckSource();
        if (File.Exists(Target) || Directory.Exists(Target))
            throw new UserInputException("Файл уже существует.\n" + Target);
    }
    internal void CheckSource()
    {
        if (!File.Exists(Source) || File.GetLastWriteTimeUtc(Source) != Time)
            throw new UserInputException("Исходный файл изменился или недоступен. Обновите список.\n" + Source);
    }
}

// Freeze the file decisions before the confirmation dialog. Only a brand new
// destination may be used, including when two instances start simultaneously.
internal sealed class AssemblyPackage
{
    internal static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    internal readonly PackageMode Mode;
    internal readonly DesignationPlan? Plan;
    internal readonly List<PackageFile> Files = new();
    internal readonly Dictionary<string, string> Map = new(Paths);
    internal readonly HashSet<string> Allowed = new(Paths);
    internal readonly HashSet<string> ExcludedFiles = new(Paths);
    internal readonly Dictionary<DesignationItem, List<DesignationItem>> Replacements = new();
    internal readonly string DirectoryName;
    internal readonly int Version;
    internal readonly PdfMode Pdf;
    internal string Album => Path.Combine(DirectoryName, "Комплект КД.pdf");

    internal AssemblyPackage(PackageMode mode, DesignationPlan? plan, IEnumerable<PackageDocument> documents,
        string directory, int version, PdfMode pdf)
    {
        Mode = mode;
        Plan = plan;
        Version = version;
        Pdf = pdf;
        DirectoryName = directory;
        bool replace = mode == PackageMode.Replace, copy = mode == PackageMode.Copy;
        if ((copy || replace) && plan == null) throw new UserInputException("Сначала прочитайте сборку.");
        if (copy || replace)
        {
            if (replace != plan!.Replace) throw new UserInputException("Обновите план операции.");
            plan.Calculate();
            if (plan.Error.Length > 0) throw new UserInputException(plan.Error);
        }
        if (mode == PackageMode.Previous && (version < 19 || version > 22))
            throw new UserInputException("Выберите версию КОМПАСа от 19 до 22.");
        if (!replace && (string.IsNullOrWhiteSpace(directory) || !Path.IsPathRooted(directory)))
            throw new UserInputException("Укажите папку для результата.");
        var targets = new HashSet<string>(Paths);
        void Add(string source, string name, DesignationItem? item = null)
        {
            string dest = Path.Combine(replace ? Path.GetDirectoryName(source)! : directory, name);
            if (Map.ContainsKey(source))
                throw new UserInputException("В плане несколько исполнений одного файла. Разделите их перед копированием.\n" + source);
            if (!targets.Add(dest) || !replace && mode == PackageMode.Pdf && pdf != PdfMode.Separate && Paths.Equals(dest, Album))
                throw new UserInputException("Повторяется имя итогового файла.\n" + dest);
            if (dest.Length >= 260 || Path.GetFileName(name) != name || ExportFiles.SafeName(name) != name)
                throw new UserInputException("Проверьте имя и длину пути.\n" + dest);
            var file = new PackageFile(source, dest, item);
            if (copy && file.Item is { Assembly: true } assembly)
                file.Removals.AddRange(plan!.NumberingOwner(assembly).Children.Where(n => plan[n].Omit));
            Files.Add(file);
            Map.Add(source, dest);
        }

        if (plan != null && mode != PackageMode.Pdf)
        {
            if (plan.Data.SourceNotice.Length > 0) throw new UserInputException(plan.Data.SourceNotice);
            foreach (var item in plan.Items.OrderByDescending(i => i.Owner.Depth))
            {
                if (copy && item.Excluded)
                {
                    if (!item.Local) ExcludedFiles.Add(item.Source.FileName);
                    continue;
                }
                if (item.Library || copy && (item.Borrowed || item.Inherited) || replace && !item.Changed)
                {
                    if (!item.Local) Allowed.Add(item.Source.FileName);
                    continue;
                }
                if (item.Source.MissingLink || !item.Local && item.Source.FileTime == default)
                    throw new UserInputException("Проверьте исходный файл «" + item.Name + "».");
                if (!item.Local)
                    Add(item.Source.FileName, copy || replace ? item.FileName : Path.GetFileName(item.Source.FileName), item);
                if (!item.Root && (replace || copy && item.Changed))
                    foreach (var n in item.Occurrences.Where(o => !plan.UnderLoan(o) && !plan.UnderExclusion(o)))
                    {
                        var parent = plan[n.Parent!.ModelOwner];
                        if (!Replacements.TryGetValue(parent, out var children))
                            Replacements.Add(parent, children = new List<DesignationItem>());
                        if (!children.Contains(item)) children.Add(item);
                    }
            }
            if (Allowed.Overlaps(Map.Keys))
                throw new UserInputException("Один файл одновременно заимствован и выбран для изменения. Проверьте исполнения.");
        }
        if (!replace)
            foreach (var doc in documents)
            {
                if (mode == PackageMode.Pdf)
                {
                    if (PackageDocument.IsDrawing(doc.Path))
                        Add(doc.Path, Path.GetFileNameWithoutExtension(doc.Path) +
                            (Path.GetExtension(doc.Path).Equals(".spw", StringComparison.OrdinalIgnoreCase) ? " СП" : "") + ".pdf");
                }
                else if (!copy) Add(doc.Path, Path.GetFileName(doc.Path));
                else if (doc.Owner is { } owner)
                {
                    if (owner.Excluded) { ExcludedFiles.Add(doc.Path); continue; }
                    if (owner.Library || owner.Borrowed || owner.Inherited) continue;
                    string ext = Path.GetExtension(doc.Path);
                    string suffix = owner.Assembly && ext.Equals(".cdw", StringComparison.OrdinalIgnoreCase) ? " СБ" : "";
                    Add(doc.Path, owner.Code + suffix + " - " + owner.Name + ext, owner);
                }
            }
        if (ExcludedFiles.Overlaps(Map.Keys) || ExcludedFiles.Overlaps(Allowed) || ExcludedFiles.Overlaps(targets))
            throw new UserInputException("Один и тот же файл одновременно исключён и нужен в копии. Проверьте исполнения и связи с КД.");
        if (Files.Count == 0 && Replacements.Count == 0)
            throw new UserInputException(mode == PackageMode.Pdf ? "Нет чертежей и спецификаций. Добавьте документы через «Связи с КД»." :
                "Нет файлов для обработки.");
    }

    internal void Check()
    {
        if (Mode != PackageMode.Replace)
        {
            if (!Directory.Exists(Path.GetDirectoryName(DirectoryName)))
                throw new UserInputException("Укажите существующую родительскую папку.");
            if (File.Exists(DirectoryName) || Directory.Exists(DirectoryName))
                throw new UserInputException("Такая папка уже существует. Выберите другое расположение.\n" + DirectoryName);
        }
        foreach (var file in Files) file.Check();
    }

    internal string PositionWarning => Mode == PackageMode.Copy && Plan!.Exclusions.Any() &&
        Files.Any(f => Path.GetExtension(f.Source).Equals(".cdw", StringComparison.OrdinalIgnoreCase))
        ? "После исключения компонентов сверьте выноски и номера позиций в технических требованиях " +
          "с новой спецификацией. Номера, введённые вручную, могут остаться прежними."
        : "";

    internal string Review()
    {
        var lines = new List<string>();
        if (Mode == PackageMode.Replace)
        {
            lines.Add("Новые файлы появятся рядом с исходными. Вхождения заменятся во всех указанных родительских узлах. " +
                "Изменённые исходные сборки останутся открытыми без сохранения. Проверьте их в КОМПАСе.");
            int affected = Plan!.Items.Where(i => i.Changed && !i.Root).Sum(i => i.Occurrences.Sum(n => n.Instances));
            lines.Add("Вхождений к замене во всей сборке · " + affected);
            foreach (var pair in Replacements)
                lines.Add(pair.Key.Name + " ← " + string.Join(", ", pair.Value.Select(i => i.Name)));
        }
        else lines.Add(DirectoryName);
        if (Mode == PackageMode.Copy)
        {
            if (Plan!.Exclusions.Any())
            {
                if (PositionWarning.Length != 0) lines.Add(PositionWarning);
                lines.Add("Исключено из копии · " + Plan.Exclusions.Count() +
                    "   Связанных документов пропущено · " + ExcludedFiles.Count(PackageDocument.IsDrawing));
                foreach (var item in Plan.Exclusions)
                    lines.Add("− " + item.Source.Description + (item.Assembly ? "  ·  со всем составом" : "") +
                        "  × " + item.Occurrences.Sum(n => n.Instances));
                lines.Add("Если исключаемая позиция задаёт геометрию массива, его оставшиеся компоненты " +
                    "в копии станут отдельными вхождениями. Их положение будет проверено после сохранения.");
            }
            int automatic = Plan.Items.Count(i => i.Body && i.Occurrences.Any(Plan.CopiedWithAssembly));
            if (automatic != 0) lines.Add("БЧ переносятся автоматически со сборкой · " + automatic);
            lines.Add("Заимствовано из оригинала · " + Plan.Loans.Count());
            lines.AddRange(Plan.Loans.Select(i => "↗ " + i.Source.FileName));
            lines.AddRange(Plan.Items.Where(i => i.Local && i.Changed)
                .Select(i => (i.Body ? "БЧ   " : "") + i.Original + " → " + i.Stem));
        }
        if (Mode == PackageMode.Pdf && Pdf != PdfMode.Separate) lines.Add("Альбом   " + Path.GetFileName(Album));
        lines.Add("");
        lines.AddRange(Files.Select(f => Path.GetFileName(f.Source) +
            (Mode == PackageMode.Pdf && Pdf == PdfMode.Album ? "" : " → " + Path.GetFileName(f.Target))));
        return string.Join(Environment.NewLine, lines);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateDirectory(string path, IntPtr security);

    internal void BeginOutput()
    {
        Check();
        if (Mode != PackageMode.Replace && !CreateDirectory(DirectoryName, IntPtr.Zero))
            throw new UserInputException("Не удалось создать новую папку.\n" + DirectoryName);
    }
}
