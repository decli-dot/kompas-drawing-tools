using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace KompasDrawingTools;

// Local snapshot. Collect the evidence for each stage separately. Do not read
// a single model file until the user explicitly chooses that attachment.
internal sealed class AssemblyAnalysis
{
    internal sealed class Model
    {
        internal readonly string Path, Label;
        internal readonly DateTime Time;
        internal Model(string path, string label, DateTime time) => (Path,Label,Time)=(path,label,time);
    }
    internal readonly List<Model> Models=new();
    internal readonly string Text;
    internal readonly int Affected;
    internal readonly AssemblyComposition? Assembly;
    internal readonly AssemblyComposition? Scope;
    // Text from a failed read needs the previous snapshot's names, without
    // granting access to its CAD models, worker or selectable positions.
    internal readonly SupportText? PreviousNames;
    internal readonly Dictionary<ComponentRow, string> Issues = new();
    internal readonly HashSet<ComponentRow> Failures = new();
    internal readonly AssemblyWorker? Worker;
    internal bool CanSelectComponents => Worker != null && Scope is { Rows.Count: > 0 };

    internal AssemblyAnalysis(AssemblyComposition? assembly = null, AssemblyWorker? worker = null)
    {
        Assembly = assembly?.Complete;
        Scope = assembly;
        if (assembly != null)
            foreach (var row in assembly.Rows)
            {
                if (row.ReportProblem) Failures.Add(row);
                if (row.Problem.Length > 0) Issues[row] = Clean(row.Problem);
            }
        Worker = worker;
        Text = SessionDiagnostics.Snapshot();
    }

    internal static string HidePaths(string s)
    {
        // COM, converters and IO exceptions often put the document path in
        // free text. Omit the rest of that line instead of guessing its end.
        return Regex.Replace(s,@"(?i)(?:[a-z]:[\\/]|\\\\|//|file:|/users/|/home/|(?<!\d)[\\/][^\s\\/]+[\\/]).*",
            "[путь скрыт]");
    }

    internal static string Clean(string s) => Regex.Replace(HidePaths(s),@"\s+"," ").Trim();

    internal AssemblyAnalysis(AssemblyComposition? data, IEnumerable<string> operations,
        IEnumerable<(ComponentRow Item,string Text)> errors, IEnumerable<(ComponentRow Item,ReviewIssue Issue)> messages,
        IReadOnlyDictionary<ComponentRow,ReviewIssue[]> review, IReadOnlyDictionary<ComponentRow,ExportResult> results,
        Func<ComponentRow,ExportOptions> options, string coverage, AssemblyWorker? worker = null,
        IReadOnlyDictionary<ComponentRow,string>? measurements = null, bool previousOnly = false)
    {
        Assembly = previousOnly ? null : data?.Complete;
        Scope = previousOnly ? null : data;
        Worker = previousOnly ? null : worker;
        const string unavailable="Последнее чтение не завершено. Сведения о предыдущем составе скрыты.";
        if (previousOnly)
        {
            PreviousNames=new SupportText();
            if (data is { Rows.Count: >0 }) PreviousNames.IncludeRows(data.Complete.Rows,previous:true);
            if (!PreviousNames.HasNames) { Text=unavailable; return; }
        }
        var report=new StringBuilder();
        report.AppendLine($"Анализ сборки · {DateTime.Now:dd.MM.yyyy HH:mm} · приложение {SupportMail.Version}");
        report.AppendLine($"Windows {Environment.OSVersion.Version} · CLR {Environment.Version} · процесс {IntPtr.Size*8} бит");
        report.AppendLine("Охват · "+Clean(coverage));
        foreach (string stage in operations) report.AppendLine("  "+Clean(stage));
        if (data==null || data.Rows.Count==0)
        {
            report.AppendLine("Состав не прочитан. Проверьте подключение к КОМПАСу и активный документ.");
            Text=report.AppendLine().Append(SessionDiagnostics.Snapshot()).ToString();
            return;
        }
        if (previousOnly) report.AppendLine("Последнее чтение не завершено. Ниже приведён предыдущий состав. Модели из него не предлагаются для отправки.");
        var tree = data.Complete;
        report.AppendLine("Изделие · "+Clean(data.Product.Description));
        if (tree.SourceState.Length > 0) report.AppendLine(tree.SourceState);
        if (tree.IgnoringAssemblyChanges) report.AppendLine("Выгрузка по открытому составу · пользователь разрешил игнорировать изменения в указанных моделях.");
        else if (tree.SourceNotice.Length > 0) report.AppendLine("Блокировка выгрузки · "+Clean(tree.SourceNotice));
        report.AppendLine($"Всего с учётом скрытых ветвей {tree.PositionCount} · потеряно связей {tree.Rows.Count(r=>r.MissingLink)} · из кэша {tree.Inspections.Hits} · результатов выгрузки {results.Count}");
        report.AppendLine($"Позиций {data.PositionCount} · исключено {data.Excluded} · DXF {data.Rows.Count(r=>r.CanDxf)} · IGES {data.Rows.Count(r=>r.CanIges)}");
        var failures=errors.ToLookup(e=>e.Item,e=>e.Text);
        var notices=messages.ToLookup(e=>e.Item,e=>e.Issue);
        var details=new StringBuilder();
        var counts=new Dictionary<string,int>();
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in data.Rows)
        {
            var issues=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            void Add(string stage,string text)
            {
                string note=Clean(text);
                if (note.Length!=0 && !issues.ContainsKey(note)) issues[note]=stage;
            }
            if (row.MissingLink) Add("Связи",row.Problem.Length==0 ? "Не найден связанный файл" : row.Problem);
            if (row.ReportProblem) Add("Модель",row.Problem);
            if (row.SourceChanged) Add("Актуальность","КОМПАС вернул Changed. Состояние на диске может отличаться от открытой модели.");
            if (row.SheetIssue!="") Add("Контур",row.SheetIssue);
            if (row.DensityIssue!="") Add("Масса",row.DensityIssue);
            if (measurements != null && measurements.TryGetValue(row,out var measure)) Add("Габариты",measure);
            if (row.FeatureProblem!="") Add("IGES",row.FeatureProblem);
            if (row.NeedsPreparation && !row.PrepareBlank) Add("Настройки",row.BlankHint);
            var item=new ProductionItem(row);
            foreach (string issue in item.Issues) Add("Состав",issue);
            foreach (var issue in row.SheetIssues) Add("Развёртка · "+issue.Caption,issue.Text);
            Add("Предпросмотр",row.PreviewProblem);
            if (results.TryGetValue(row,out var saved))
            {
                foreach (var reason in saved.Errors) Add("Ошибка выгрузки",reason);
                foreach (var reason in saved.Warnings) Add("Выгрузка",reason);
            }
            foreach (var reason in failures[row]) Add("Ошибка",reason);
            if (review.TryGetValue(row,out var found))
                foreach (var reason in found) Add("Проверка изделия · "+reason.Caption,reason.Text);
            foreach (var reason in notices[row]) Add(reason.Caption,reason.Text);
            if (issues.Count==0) continue;

            if (!previousOnly)
            {
                Issues[row] = string.Join("\n", issues.Select(i => i.Value + " · " + i.Key));
                if (row.ReportProblem || row.PreviewProblem.Length != 0 || row.SheetIssues.Length > 0 ||
                    row.SheetIssue.Length > 0 || row.FeatureProblem.Length > 0 || failures[row].Any() ||
                    row.DensityIssue.Length>0 || row.BeamIssue.Length>0 ||
                    saved?.Errors.Count > 0 || measurements?.ContainsKey(row) == true ||
                    found?.Any(note => note.Level!=IssueLevel.Recommendation) == true ||
                    row.CaptionIssue.Length > 0 || row.LengthIssue.Length>0)
                    Failures.Add(row);
            }
            Affected++;
            foreach (string stage in issues.Values.Distinct())
                counts[stage]=counts.TryGetValue(stage,out int n) ? n+1 : 1;
            details.AppendLine().AppendLine($"[{Affected}] {Clean(row.Description)} · {row.Quantity} шт. · {row.TypeName}");
            var flags=options(row);
            var modes=new List<string>();
            if (flags.HasFlag(ExportOptions.RemoveChamfers)) modes.Add("без фасок");
            if (row.Flange!=null) modes.Add(flags.HasFlag(ExportOptions.Allowance) ? "с припусками" : "без припусков");
            if (flags.HasFlag(ExportOptions.MaxThickness)) modes.Add("макс. S");
            if ((flags&ExportOptions.Preform)!=0) modes.Add(row.PreformMode);
            if (flags.HasFlag(ExportOptions.RemoveThreads)) modes.Add("без резьб");
            if (flags.HasFlag(ExportOptions.Mark)) modes.Add("маркировка");
            if (flags.HasFlag(ExportOptions.BendAngles))
                modes.Add(flags.HasFlag(ExportOptions.RightAngles) ? "все углы гиба" : "углы гиба без 90°");
            if (row.AvailableOptions.HasFlag(ExportOptions.HideChamferLines))
                modes.Add(flags.HasFlag(ExportOptions.HideChamferLines) ? "линии фасок скрыты" : "тонкие линии фасок");
            if (flags.HasFlag(ExportOptions.DebugFragment)) modes.Add("FRW");
            if (row.IsItem)
            {
                string mm=row.ModelThickness is double depth ? " · S тела "+ProductMaterial.Mm(depth)+" мм" : "";
                string embodiment = row.Occurrence is PartOccurrence occurrence
                    ? $"в сборке исполнение {row.Embodiment}" + (occurrence.LeftHanded ? " · левая система координат" : "")
                    : $"исполнение {row.Embodiment}";
                details.AppendLine($"  {Clean(row.Spec.Stock)}{mm} · {embodiment} · " +
                    (row.CanDxf ? "DXF" : row.CanIges ? "IGES" : "без выгрузки") +
                    (modes.Count>0 ? " · "+string.Join(", ",modes) : ""));
                if (row.NeedsPreparation && row.PrepareBlank) details.AppendLine("  "+row.PreparationNote);
                if (row.TubePart) details.AppendLine($"  Операций фаски {row.TubeFeatures.Chamfers} · резьб {row.TubeFeatures.Threads}");
            }
            foreach (var issue in issues) details.AppendLine($"  {issue.Value} · {issue.Key}");
            if (row.MissingLink) details.AppendLine("  Проверьте «Восстановить связи…» и перечитайте состав.");
            else if (row.SourceChanged) details.AppendLine("  Сверьте сохранённую версию перед повторной проверкой.");
            else if (row.CanIges && !item.Length.HasValue)
                details.AppendLine("  Сверьте размеры проката и длину отреза с геометрией. Выгрузка IGES не подтверждает длину.");
            else if (row.ModelThickness is double t && row.Spec.Thickness is double s && Math.Abs(t-s)>.0001)
                details.AppendLine("  Сверьте проектную толщину с материалом и телом.");
            // A body from an A3D is not a standalone part. Never suggest its
            // parent assembly, a transitive dependency or a guessed file.
            if (!previousOnly && row.Kind is (ComponentKind.Part or ComponentKind.Body) && !row.MissingLink &&
                !row.SourceChanged && row.FileTime!=default && IsPartPath(row.FileName) && paths.Add(row.FileName))
                Models.Add(new Model(row.FileName,$"[{Affected}] {Clean(row.Description)}",row.FileTime));
        }
        report.AppendLine($"Позиций с замечаниями {Affected} · по этапам (позиция может повторяться)");
        foreach (var pair in counts.OrderByDescending(p=>p.Value)) report.AppendLine($"  {pair.Key} · {pair.Value}");
        if (Affected==0) report.AppendLine("Для перечисленных этапов замечания по позициям не зарегистрированы.");
        if (Affected > 0) report.AppendLine("Замечания по позициям").Append(details);
        var text=report.AppendLine().Append(SessionDiagnostics.Snapshot()).ToString();
        try { Text=PreviousNames?.Clean(text) ?? text; }
        catch (RegexMatchTimeoutException) { Text=unavailable; }
    }

    private static bool IsPartPath(string path) => Regex.IsMatch(path,@"^[A-Za-z]:[\\/][^:|*?""<>]+\.m3d$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) && !path.Contains(@"\..\");

    internal static void VerifyModels(Model[] selected)
    {
        foreach (var file in selected)
        {
            if (!IsPartPath(file.Path) || !File.Exists(file.Path) ||
                (File.GetAttributes(file.Path)&FileAttributes.ReparsePoint)!=0 ||
                File.GetLastWriteTimeUtc(file.Path)!=file.Time)
                throw new UserInputException("Файл детали изменён или недоступен. Обновите состав и повторите анализ.");
        }
    }
}
