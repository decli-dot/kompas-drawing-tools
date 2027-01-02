using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace KompasDrawingTools;

internal enum PackageMode { Copy, Replace, Previous, Pdf }
internal enum PdfMode { Separate, Album, Both }

internal sealed class PackageDocument
{
    internal readonly string Path;
    internal DesignationItem? Owner;
    internal readonly string ReviewReason;
    internal bool Pending => Owner==null && ReviewReason.Length!=0;
    internal PackageDocument(string path, DesignationItem? owner,string reviewReason="") =>
        (Path,Owner,ReviewReason)=(path,owner,reviewReason);
    internal PackageDocument Draft(DesignationPlan? plan=null) =>
        new(Path,Owner!=null && plan!=null ? plan[Owner.Owner] : Owner,ReviewReason);
    internal bool Model => IsModel(Path);
    internal static bool IsModel(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() is ".a3d" or ".m3d";
    internal static bool IsDrawing(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() is ".cdw" or ".spw";

    internal static bool Included(PackageMode mode,string path) =>
        IsDrawing(path) || mode==PackageMode.Previous && IsModel(path);

    internal static bool HasInput(PackageMode mode,DesignationPlan? plan,IEnumerable<PackageDocument> documents) =>
        mode==PackageMode.Previous && plan?.Items.Any(i=>!i.Library && !i.Local)==true ||
        documents.Any(d=>Included(mode,d.Path));

    // A hyphen followed by an execution number belongs to the designation.
    // Search exact designations and file stems before any descriptive suffix.
    private static string Key(string text) => Regex.Replace(ExportFiles.CleanMarking(text),
        @"(?<=\S)\s*[-‐‑–—]\s*(?=\d{2}(?:\.\d+)?(?:$|[ _-]))","-");

    internal static List<PackageDocument> Find(string folder, DesignationPlan? plan, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var codes=new Dictionary<string,List<DesignationItem>>(AssemblyPackage.Paths);
        var names=new Dictionary<string,List<DesignationItem>>(AssemblyPackage.Paths);
        var order=new Dictionary<DesignationItem,int>();
        void Index(Dictionary<string,List<DesignationItem>> table,string text,DesignationItem item)
        {
            var key=Key(text);
            if (key.Length==0) return;
            if (!table.TryGetValue(key,out var values)) table.Add(key,values=new List<DesignationItem>());
            values.Add(item);
        }
        if (plan!=null)
            foreach (var item in plan.Items.Where(i=>!i.Local && !i.Library))
            {
                token.ThrowIfCancellationRequested();
                order.Add(item,order.Count);
                Index(codes,item.Original,item);
                Index(names,System.IO.Path.GetFileNameWithoutExtension(item.Source.FileName),item);
            }
        var linked=new List<(PackageDocument Doc,bool Exact)>();
        var result = new List<PackageDocument>();
        void MatchDrawing(string file,bool archive)
        {
            string stem=Key(System.IO.Path.GetFileNameWithoutExtension(file));
            string code=ExportFiles.WithoutCode(stem);
            var matches=new HashSet<DesignationItem>();
            if (names.TryGetValue(stem,out var named)) matches.UnionWith(named);
            if (codes.TryGetValue(code,out var exact)) matches.UnionWith(exact);
            bool direct=matches.Count!=0;
            if (!direct)
            {
                // Prefer the longest complete code, e.g. the execution before
                // its base when both are followed by a description.
                for (int i=stem.Length-1;i>0;i--)
                {
                    if (stem[i] is not (' ' or '_' or '-' or '‐' or '‑' or '–' or '—') &&
                        !(stem[i]=='.' && i+1<stem.Length && char.IsDigit(stem[i+1]) && i>=3 && stem[i-3]=='-')) continue;
                    if (!codes.TryGetValue(ExportFiles.WithoutCode(stem.Substring(0,i)),out var prefix)) continue;
                    matches.UnionWith(prefix);
                    break;
                }
            }
            if (matches.Count==0) return;
            var owner=matches.First();
            string number=Key(owner.Original);
            bool execution=number.Length!=0 && stem.StartsWith(number,StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch(stem.Substring(number.Length),@"^\s*[-‐‑–—.]\s*\d");
            string reason=archive ? "Архив" : matches.Count>1 ? "Несколько моделей" : execution ? "Другое исполнение" : "";
            var doc=new PackageDocument(file,reason.Length==0 ? owner : null,reason);
            if (doc.Pending) result.Add(doc);
            else linked.Add((doc,direct));
        }
        var pending = new Stack<(string Folder,bool Archive)>();
        pending.Push((folder,SpecificationDrawings.ArchiveFolder(new DirectoryInfo(folder).Name)));
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var (dir,archive)=pending.Pop();
            foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (entry.Name.StartsWith("~") || (entry.Attributes & FileAttributes.ReparsePoint)!=0) continue;
                if ((entry.Attributes & FileAttributes.Directory)!=0)
                    pending.Push((entry.FullName,archive || SpecificationDrawings.ArchiveFolder(entry.Name)));
                else if (plan==null)
                {
                    if (IsModel(entry.Name) || IsDrawing(entry.Name))
                        result.Add(new PackageDocument(entry.FullName,null,archive ? "Архив" : ""));
                }
                else if (IsDrawing(entry.Name)) MatchDrawing(entry.FullName,archive);
            }
        }
        foreach (var group in linked.GroupBy(i=>(i.Doc.Owner,System.IO.Path.GetExtension(i.Doc.Path).ToUpperInvariant())))
        {
            token.ThrowIfCancellationRequested();
            bool unique=group.Count()==1,oneExact=group.Count(i=>i.Exact)==1;
            foreach (var item in group)
                result.Add(unique || oneExact && item.Exact ? item.Doc : new PackageDocument(item.Doc.Path,null,"Несколько документов"));
        }
        token.ThrowIfCancellationRequested();
        return result.OrderBy(d=>d.Pending ? -1 : d.Owner==null ? 0 : order[d.Owner])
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

    internal void PublishPdf(string prepared,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Check();
        File.Move(prepared,Target);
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
    internal readonly List<DesignationItem> Parents = new();
    internal int UpdatedParents { get; private set; }
    internal DesignationItem? Updating { get; private set; }
    internal readonly string DirectoryName;
    internal readonly int Version;
    internal readonly PdfMode Pdf;
    internal string Album => Path.Combine(DirectoryName, "Комплект КД.pdf");

    // Background preparation owns the draft and references to its items.
    // Calculating the job must not mutate rows that WinForms is painting.
    internal static AssemblyPackage Prepare(PackageMode mode,DesignationPlan? plan,IEnumerable<PackageDocument> documents,
        string directory,int version,PdfMode pdf,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var draft=plan?.Preview();
        var job=new AssemblyPackage(mode,draft,documents.Select(d=>d.Draft(draft)),directory,version,pdf,token);
        job.Check(token);
        return job;
    }

    internal AssemblyPackage(PackageMode mode, DesignationPlan? plan, IEnumerable<PackageDocument> documents,
        string directory, int version, PdfMode pdf,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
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
            token.ThrowIfCancellationRequested();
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
                token.ThrowIfCancellationRequested();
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
                        token.ThrowIfCancellationRequested();
                        var parent = plan[n.Parent!.ModelOwner];
                        if (!Replacements.TryGetValue(parent, out var children))
                            Replacements.Add(parent, children = new List<DesignationItem>());
                        if (!children.Contains(item)) children.Add(item);
                    }
            }
            if (Allowed.Overlaps(Map.Keys))
                throw new UserInputException("Один файл одновременно заимствован и выбран для изменения. Проверьте исполнения.");
            if (replace) Parents.AddRange(Replacements.Keys.Where(i=>!Map.ContainsKey(i.Source.FileName))
                .OrderByDescending(i=>i.Owner.Depth).ThenBy(i=>i.Source.FileName,Paths));
        }
        if (!replace)
        {
            var unresolved=new List<string>();
            foreach (var doc in documents)
            {
                token.ThrowIfCancellationRequested();
                if (!PackageDocument.Included(mode,doc.Path)) continue;
                if (doc.Pending)
                {
                    unresolved.Add(doc.ReviewReason+" · "+doc.Path);
                    continue;
                }
                if (mode == PackageMode.Pdf)
                {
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
            if (unresolved.Count!=0)
                throw new UserInputException($"Проверьте документы в «Связи с КД» · {unresolved.Count}. Выберите модель или исключите документ.\n"+
                    string.Join("\n",unresolved));
        }
        token.ThrowIfCancellationRequested();
        if (ExcludedFiles.Overlaps(Map.Keys) || ExcludedFiles.Overlaps(Allowed) || ExcludedFiles.Overlaps(targets))
            throw new UserInputException("Один и тот же файл одновременно исключён и нужен в копии. Проверьте исполнения и связи с КД.");
        if (Files.Count == 0 && Replacements.Count == 0)
            throw new UserInputException(mode == PackageMode.Pdf ? "Нет чертежей и спецификаций. Добавьте документы через «Связи с КД»." :
                "Нет файлов для обработки.");
    }

    internal void Check(CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if (Mode != PackageMode.Replace)
        {
            if (!Directory.Exists(Path.GetDirectoryName(DirectoryName)))
                throw new UserInputException("Укажите существующую родительскую папку.");
            if (File.Exists(DirectoryName) || Directory.Exists(DirectoryName))
                throw new UserInputException("Такая папка уже существует. Выберите другое расположение.\n" + DirectoryName);
        }
        foreach (var file in Files)
        {
            token.ThrowIfCancellationRequested();
            file.Check();
        }
        token.ThrowIfCancellationRequested();
    }

    // Changes to one open parent, its rebuild and verification share an
    // undo container. A stop request is honored before starting the next one.
    internal void ReplaceParents(CancellationToken token,Action<DesignationItem,Action> change)
    {
        foreach (var parent in Parents)
        {
            token.ThrowIfCancellationRequested();
            change(parent,()=>
            {
                token.ThrowIfCancellationRequested();
                Updating=parent;
            });
            Updating=null;
            UpdatedParents++;
        }
    }

    internal string ReplacementResult(int created)
    {
        int pending=Parents.Count-UpdatedParents-(Updating==null ? 0 : 1);
        string summary=$"Обновлено сборок · {UpdatedParents} из {Parents.Count}. Не начато · {pending}. "+
            (Updating==null ? "" : "Одну сборку нужно проверить. ")+
            "Родительские сборки не сохранены. Проверьте их в КОМПАСе перед сохранением.";
        var lines=new List<string>{summary};
        for (int i=0;i<Parents.Count;i++)
        {
            var parent=Parents[i];
            string state=i<UpdatedParents ? "Обновлено" : parent==Updating ? "Возможны частичные изменения" : "Не начато";
            lines.Add(state+" · "+parent.Source.FileName);
        }
        lines.Add("Новых файлов · "+created);
        lines.AddRange(Files.Take(created).Select(f=>f.Target));
        return string.Join(Environment.NewLine,lines);
    }

    internal string PositionWarning => Mode == PackageMode.Copy && Plan!.Exclusions.Any() &&
        Files.Any(f => Path.GetExtension(f.Source).Equals(".cdw", StringComparison.OrdinalIgnoreCase))
        ? "После исключения компонентов сверьте выноски и номера позиций в технических требованиях " +
          "с новой спецификацией. Номера, введённые вручную, могут остаться прежними."
        : "";

    internal string Review(CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        var lines = new List<string>();
        if (Mode == PackageMode.Replace)
        {
            lines.Add("Новые файлы появятся рядом с исходными. Вхождения заменятся во всех указанных родительских узлах. " +
                "Изменённые исходные сборки останутся открытыми без сохранения. Проверьте их в КОМПАСе.");
            int affected = Plan!.Items.Where(i => i.Changed && !i.Root).Sum(i => i.Occurrences.Sum(n => n.Instances));
            lines.Add("Вхождений к замене во всей сборке · " + affected);
            lines.Add($"Родительских сборок без сохранения · {Parents.Count}. Остановка действует между сборками, после перестроения и проверки текущей.");
            foreach (var parent in Parents)
            {
                token.ThrowIfCancellationRequested();
                lines.Add(parent.Source.FileName + " ← " + string.Join(", ",Replacements[parent].Select(i=>i.Name)));
            }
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
        foreach (var file in Files)
        {
            token.ThrowIfCancellationRequested();
            lines.Add(Path.GetFileName(file.Source) +
                (Mode == PackageMode.Pdf && Pdf == PdfMode.Album ? "" : " → " + Path.GetFileName(file.Target)));
        }
        return string.Join(Environment.NewLine, lines);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateDirectory(string path, IntPtr security);

    internal void BeginOutput(CancellationToken token=default)
    {
        Check(token);
        if (Mode != PackageMode.Replace && !CreateDirectory(DirectoryName, IntPtr.Zero))
            throw new UserInputException("Не удалось создать новую папку.\n" + DirectoryName);
    }
}
