using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;

namespace KompasDrawingTools;

// Keep one choice per lost path and owning document. A single file can supply
// several different embodiments, each inserted more than once.
internal sealed class LostModel
{
    internal readonly string Owner, Source;
    internal readonly List<string> Markings = new();
    internal readonly List<ModelCandidate> Matches = new();
    internal LostModel(string owner, string source) => (Owner, Source) = (owner, source);
    internal bool HasAllMarkings(IEnumerable<string> available)
    {
        var numbers = new HashSet<string>(available, StringComparer.OrdinalIgnoreCase);
        return Markings.All(m => m.Length == 0 || numbers.Contains(m));
    }
}

internal sealed class ModelCandidate
{
    internal readonly string Path, Relative;
    private readonly long size;
    private readonly DateTime modified;
    internal ModelCandidate(FileInfo file, string root)
    {
        Path = file.FullName;
        Relative = Path.Substring(root.Length);
        size = file.Length;
        modified = file.LastWriteTimeUtc;
    }

    internal bool Current(string root)
    {
        if (!Path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
        var file = new FileInfo(Path);
        if (!file.Exists || file.Length != size || file.LastWriteTimeUtc != modified ||
            (file.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        for (var dir = file.Directory; dir != null && dir.FullName.Length >= root.Length; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }
}

internal sealed class ModelLinkSearch
{
    internal readonly string Root;
    internal readonly List<LostModel> Links = new();
    internal int Skipped { get; private set; }
    internal bool Found => Links.Any(l => l.Matches.Count > 0);
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    private ModelLinkSearch(string folder) => Root = folder.TrimEnd('\\','/') + Path.DirectorySeparatorChar;

    internal static ModelLinkSearch Find(AssemblyComposition data, CancellationToken token, string? folder = null)
    {
        token.ThrowIfCancellationRequested();
        var product = data.Complete.Product.FileName;
        if (!data.Complete.Rows.Any(r => r.MissingLink) || !File.Exists(product))
            return new ModelLinkSearch("");
        var result = new ModelLinkSearch(folder ?? Path.GetDirectoryName(product)!);
        if (!Directory.Exists(result.Root)) return result;
        void Visit(ComponentNode parent)
        {
            foreach (var node in parent.Children)
            {
                var item = node.Item;
                if (!item.MissingLink) { Visit(node); continue; }
                string owner = parent.Item.FileName;
                string source = item.FileName;
                if (owner.Contains("|") || source.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
                    !source.EndsWith(item.Kind == ComponentKind.Part ? ".m3d" : ".a3d", StringComparison.OrdinalIgnoreCase))
                    continue;
                var link = result.Links.FirstOrDefault(l => Paths.Equals(l.Source, source) && Paths.Equals(l.Owner, owner));
                if (link == null) result.Links.Add(link = new LostModel(owner, source));
                link.Markings.AddRange(Enumerable.Repeat(item.ExportMarking, node.InParent));
            }
        }
        Visit(data.Complete.Root);
        if (result.Links.Count == 0) return result;

        var names = result.Links.ToLookup(l => Path.GetFileName(l.Source), Paths);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(result.Root));
        bool Inaccessible(Exception ex) => ex is IOException or UnauthorizedAccessException or SecurityException;
        while (pending.Count != 0)
        {
            token.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            try
            {
                foreach (var entry in dir.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (entry is DirectoryInfo child) pending.Push(child);
                        else if (entry is FileInfo file && names.Contains(file.Name) && !Paths.Equals(product, file.FullName))
                        {
                            var match = new ModelCandidate(file, result.Root);
                            foreach (var link in names[file.Name])
                                if (!Paths.Equals(link.Source, file.FullName) && !Paths.Equals(link.Owner, file.FullName))
                                    link.Matches.Add(match);
                        }
                    }
                    catch (Exception ex) when (Inaccessible(ex)) { result.Skipped++; }
                }
            }
            catch (Exception ex) when (Inaccessible(ex)) { result.Skipped++; }
        }
        foreach (var link in result.Links)
            link.Matches.Sort((a,b) => Paths.Compare(a.Path,b.Path));
        return result;
    }
}
