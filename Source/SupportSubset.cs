using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace KompasDrawingTools;

// Work with occurrences, never just a designation or a file name. A part shared
// between branches may be selected under one parent only.
internal sealed class SupportSelection
{
    internal readonly AssemblyComposition Tree;
    internal readonly AssemblyAnalysis Report;
    internal readonly List<ComponentNode> Positions = new();
    internal readonly HashSet<ComponentNode> Selected = new();
    internal readonly HashSet<ComponentNode> Included = new();

    internal SupportSelection(AssemblyAnalysis report)
    {
        Report = report;
        Tree = report.Scope is { Rows.Count: > 0 } tree ? tree :
            throw new UserInputException("Откройте вкладку «"+AssemblyPage.PageTitle+"», обновите состав и повторите отправку.");
        void Visit(ComponentNode node)
        {
            if (node.Item.Kind == ComponentKind.Body ||
                node.Item.Kind == ComponentKind.Part && node.Children.Count == 0)
                Positions.Add(node);
            foreach (var child in node.Children) Visit(child);
        }
        Visit(Tree.Root);
    }

    internal string Problem(ComponentNode node) =>
        Report.Issues.TryGetValue(node.Item, out var reason) ? reason : "";

    internal bool Outside(ComponentNode node)
    {
        string root = Path.GetDirectoryName(Tree.Product.FileName) + Path.DirectorySeparatorChar;
        for (var n = node; n.Parent != null; n = n.Parent)
            if (!n.Item.FileName.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    internal string Unavailable(ComponentNode node)
    {
        for (var n = node; n != null; n = n.Parent)
        {
            if (n.Item.MissingLink) return "Восстановите связь с моделью";
            if (n.Item.FileName.Contains("|")) return "Локальный компонент без отдельной модели";
            if (n.Item.SourceChanged && !(Tree.Complete.ReadOnlyAtInspection &&
                StringComparer.OrdinalIgnoreCase.Equals(n.Item.FileName, Tree.Product.FileName)))
                return "Есть несохранённые изменения";
            if (n.Item.Kind != ComponentKind.Body &&
                !n.Item.FileName.EndsWith(n.Item.Kind == ComponentKind.Part ? ".m3d" : ".a3d", StringComparison.OrdinalIgnoreCase))
                return "Нет сохранённой модели КОМПАСа";
        }
        return "";
    }

    internal bool Automatic(ComponentNode node, bool warnings)
    {
        var row = node.Item;
        if (!Report.Failures.Contains(row) && !(warnings && Problem(node).Length > 0)) return false;
        // A parent error is inherited by all its result bodies. Do not silently
        // include every healthy body because a sibling has a broken link.
        if (row.Kind == ComponentKind.Body && row.Problem.Length > 0 &&
            (row.Problem == node.Parent!.Item.Problem || row.Problem.StartsWith("Ошибка родительской", StringComparison.Ordinal)) &&
            Problem(node).Split('\n').All(s => s.EndsWith(AssemblyAnalysis.Clean(row.Problem), StringComparison.Ordinal)))
            return false;
        return true;
    }

    internal void Select(IEnumerable<ComponentNode> positions)
    {
        var wanted = new HashSet<ComponentNode>(positions);
        if (wanted.Count == 0) throw new UserInputException("Выберите хотя бы одну деталь или тело.");
        if (!wanted.IsSubsetOf(Positions)) throw new UserInputException("Состав изменился. Обновите список.");
        var included = new HashSet<ComponentNode>();
        foreach (var position in wanted)
        {
            string problem = Unavailable(position);
            if (problem.Length != 0) throw new UserInputException(position.Item.Description + ". " + problem);
            for (var n = position; n != null && included.Add(n); n = n.Parent) { }
        }
        Selected.Clear();
        Selected.UnionWith(wanted);
        Included.Clear();
        Included.UnionWith(included);
    }
}

// This directory is created for one review only. Neither the working folder
// nor the product folder is ever enumerated to decide what goes in the ZIP.
internal sealed class SupportSubset : IDisposable
{
    internal readonly string DirectoryPath = Path.Combine(Path.GetTempPath(), "KDT-Report-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<ComponentNode, string> paths = new();
    private readonly Dictionary<string, SupportModels.Model> inputs = new(StringComparer.OrdinalIgnoreCase);
    internal readonly SupportSelection Selection;
    internal SupportModels Models { get; private set; } = new();
    internal string Target(ComponentNode node) => paths[node];
    internal IEnumerable<ComponentNode> Documents => paths.Keys.OrderByDescending(n => n.Depth);

    internal SupportSubset(SupportSelection selection)
    {
        Selection = selection;
        if (!selection.Included.Contains(selection.Tree.Root)) throw new UserInputException("Не выбраны детали.");
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var whole = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sources = new SupportModels();
        long bytes = 0;
        foreach (var node in selection.Included.OrderBy(n => n.Depth).ThenBy(n => n.Path, StringComparer.Ordinal))
        {
            if (node.Item.Kind == ComponentKind.Body) continue;
            var row = node.Item;
            string source = KompasAssembly.ComponentFile(node);
            if (!inputs.TryGetValue(source, out var input))
            {
                int count = sources.Files.Count;
                sources.Add(source, node == selection.Tree.Root);
                if (sources.Files.Count == count)
                    throw new UserInputException("Модель недоступна или расположена по небезопасному пути. " + row.Description);
                inputs.Add(source, input = sources.Files[count]);
            }
            if (row.FileTime == default || input.Time != row.FileTime)
                throw new UserInputException("Модель изменилась. Обновите состав. " + row.Description);
            bool original = selection.Selected.Contains(node);
            if (original && whole.TryGetValue(source, out string existing))
            {
                paths.Add(node, existing);
                continue;
            }
            string name = Path.GetFileName(source);
            for (int suffix = 2; !used.Add(name); suffix++)
                name = Path.GetFileNameWithoutExtension(source) + " (" + suffix + ")" + Path.GetExtension(source);
            string target = Path.Combine(DirectoryPath, name);
            paths.Add(node, target);
            if (original)
            {
                if (row.Kind != ComponentKind.Part || node.Children.Count != 0)
                    throw new UserInputException("Нельзя включить исходную сборку в выборочный комплект.");
                whole.Add(source, target);
                bytes += input.Size;
                if (bytes > SupportModels.Limit) throw new UserInputException("Выбранные детали превышают 100 МБ.");
            }
        }
        if (used.Count > 5000) throw new UserInputException("В комплекте больше 5000 файлов. Сократите выбор.");
        if (Directory.Exists(DirectoryPath)) throw new IOException("Папка уже существует.");
        Directory.CreateDirectory(DirectoryPath);
    }

    internal void CopyPart(ComponentNode node)
    {
        if (!Selection.Selected.Contains(node) || node.Item.Kind != ComponentKind.Part)
            throw new UserInputException("Копировать целиком можно только выбранную деталь.");
        var source = inputs[KompasAssembly.ComponentFile(node)];
        source.Verify();
        File.Copy(source.Source, Target(node), false);
    }

    internal void Finish(CancellationToken token)
    {
        var result = new SupportModels();
        foreach (var source in inputs.Values) source.Verify();
        foreach (var file in Documents.Reverse().Select(Target).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            result.Add(file, file == Target(Selection.Tree.Root));
        }
        if (result.Root == null || result.Missing.Count != 0 || result.Files.Any(f => f.Outside || f.Size == 0))
            throw new UserInputException("Не все модели сохранены. Отправка остановлена.");
        SupportModels.Validate(result.Files.ToArray());
        Models = result;
    }

    internal void CheckInputs()
    {
        foreach (var source in inputs.Values) source.Verify();
        foreach (var file in Models.Files) file.Verify();
    }

    public void Dispose()
    {
        try
        {
            if (!Directory.Exists(DirectoryPath) || (File.GetAttributes(DirectoryPath) & FileAttributes.ReparsePoint) != 0) return;
            foreach (string file in Directory.GetFiles(DirectoryPath)) File.Delete(file);
            Directory.Delete(DirectoryPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SessionDiagnostics.Note("Временная папка комплекта · " + ex.GetType().Name);
        }
    }
}
