using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    // An explicit report request, on the assembly STA. The visible BOM omits
    // suppressed/purchased components. Query the CAD resolver as well.
    internal string[] SupportLinks(AssemblyComposition data, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var docs = application.RequireObject("Documents");
        using var doc = LoadedProduct(docs, data);
        using var api = As(doc, "IKompasDocument1");
        using var files = new ComDispatch.OutValue();
        using var kinds = new ComDispatch.OutValue();
        object? links = Convert.ToBoolean(api.Call("GetExternalFilesNamesEx", false, files, kinds))
            ? files.Variant : api.GetOptional("ExternalFilesNames", false);
        token.ThrowIfCancellationRequested();
        if (links == null) return Array.Empty<string>();
        if (links is not Array names) throw new UserInputException("КОМПАС не вернул список моделей.");
        return names.OfType<string>().Where(SupportModels.IsModel).ToArray();
    }
}

// A transfer uses saved CAD files only. No folder enumeration, drawings,
// specifications, backups, preferences or logs are added implicitly.
internal sealed class SupportModels
{
    internal const long Limit = 100_000_000;
    internal readonly List<Model> Files = new();
    internal readonly List<(string Name,string Reason)> Missing = new();
    internal string? Root { get; private set; }
    internal string Warning = "";
    private readonly HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> external = new(StringComparer.OrdinalIgnoreCase);
    private string? folder;

    internal sealed class Model
    {
        internal readonly string Source, Entry;
        internal readonly long Size;
        internal readonly DateTime Time;
        internal readonly bool Outside;

        internal Model(FileInfo file, string name, bool outside) =>
            (Source, Entry, Size, Time, Outside) = (file.FullName, name, file.Length, file.LastWriteTimeUtc, outside);

        internal void Verify()
        {
            var file = new FileInfo(Source);
            if (!Regular(file) || file.Length != Size || file.LastWriteTimeUtc != Time)
                throw new UserInputException("Файл изменился или недоступен. Заново выберите сборку. " + file.Name);
        }
    }

    internal static bool IsModel(string path) => path.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".m3d", StringComparison.OrdinalIgnoreCase);

    private static bool Regular(FileInfo file)
    {
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        for (var dir = file.Directory; dir != null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }

    internal static async Task<SupportModels> CollectAsync(AssemblyAnalysis report, CancellationToken token)
    {
        var plan = new SupportModels();
        var data = report.Assembly;
        if (data == null || data.Rows.Count == 0)
        {
            plan.Warning = "Ручной выбор. Убедитесь, что добавили все связанные модели.";
            return plan;
        }
        string[] linked = Array.Empty<string>();
        if (report.Worker != null)
        {
            try
            {
                linked = await report.Worker.InvokeAsync(() =>
                    report.Worker.Connect().SupportLinks(data, token)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                SessionDiagnostics.Note($"Ссылки для анализа · {ex.GetType().Name} 0x{ex.HResult:X8}");
                plan.Warning = "Ссылки КОМПАСа недоступны. Проверьте список по дереву.";
            }
        }
        await Task.Run(() =>
        {
            foreach (var row in data.Rows)
            {
                token.ThrowIfCancellationRequested();
                if (row.Kind is ComponentKind.Body || row.FileName.Contains("|")) continue;
                if (row == data.Product || IsModel(row.FileName)) plan.Add(row.FileName, row == data.Product, row.FileTime);
                else if (row.MissingLink) plan.Missing.Add(("Модель","Путь не указан"));
            }
            foreach (string path in linked)
            {
                token.ThrowIfCancellationRequested();
                plan.Add(path);
            }
            if (data.SourceNotice != "") plan.Warning += " В КОМПАСе отмечены изменения. Доступны только версии с диска.";
        }, token).ConfigureAwait(false);
        return plan;
    }

    internal void Add(string path, bool root = false, DateTime stamp = default)
    {
        if (!IsModel(path) || path.Contains("|"))
        {
            if (root) Missing.Add(("Главная сборка","Не сохранена в A3D"));
            return;
        }
        try
        {
            if (folder != null && !Path.IsPathRooted(path)) path = Path.Combine(folder, path);
            if (path.Length < 4 || !char.IsLetter(path[0]) || path[1] != ':' ||
                (path[2] != '\\' && path[2] != '/') || path.IndexOf(':', 2) >= 0)
                throw new IOException();
            var file = new FileInfo(path);
            if (!seen.Add(file.FullName)) return;
            if (!Regular(file)) { Missing.Add((file.Name,file.Exists ? "Ссылка на файл" : "Нет доступа к файлу")); return; }
            if (root && file.Extension.Equals(".a3d", StringComparison.OrdinalIgnoreCase))
            {
                Root = file.FullName;
                folder = file.DirectoryName!.TrimEnd('\\') + "\\";
            }
            bool outside = folder == null || !file.FullName.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
            string entry;
            if (outside)
            {
                if (!external.TryGetValue(file.DirectoryName!, out int number))
                    external.Add(file.DirectoryName!, number = external.Count + 1);
                entry = $"External/{number}/{file.Name}";
            }
            else entry = "Assembly/" + file.FullName.Substring(folder!.Length).Replace('\\', '/');
            if (stamp != default && stamp != file.LastWriteTimeUtc)
                Warning = "Файлы менялись после чтения состава. Проверьте версии на диске.";
            Files.Add(new Model(file, entry, outside));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException
            or System.Security.SecurityException or NotSupportedException)
        {
            Missing.Add(("Ссылка на модель","Нет локального пути"));
        }
    }

    internal static long Validate(Model[] files)
    {
        if (!files.Any(f => f.Entry.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase)))
            throw new UserInputException("Нужен файл сборки A3D.");
        long size = files.Sum(f => f.Size);
        if (size > Limit) throw new UserInputException("Выбрано больше 100 МБ. Уменьшите комплект.");
        if (files.Select(f => f.Entry).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Length)
            throw new UserInputException("В архиве совпадают имена моделей.");
        return size;
    }
}
