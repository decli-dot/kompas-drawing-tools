using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using static KompasDrawingTools.AssemblyPackage;

namespace KompasDrawingTools;

// A private saved-version reader can use a relocated set. UI, export history,
// source checks and report destinations must always retain the original names.
internal sealed class SavedAssemblyCopy : IDisposable
{
    private sealed class Item
    {
        internal readonly string Source, Digest;
        internal readonly DateTime Stamp;
        internal readonly long Length;
        internal string Temp = "";
        internal byte[]? Corrected;
        internal FileStream? Lock;

        internal Item(string file, FileInfo info)
        {
            Source = file;
            Stamp = info.LastWriteTimeUtc;
            Length = info.Length;
            Digest = ComponentInspections.HashFile(file, Stamp) ?? throw new InvalidDataException();
        }

        internal void Protect(string path)
        {
            // Keep a read-only handle from the verification through the end of
            // the hidden CAD session. Reject a changed copy before opening it.
            Lock = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
            using var hash = System.Security.Cryptography.SHA256.Create();
            string expected = Corrected == null ? Digest : Convert.ToBase64String(hash.ComputeHash(Corrected));
            if (Convert.ToBase64String(hash.ComputeHash(Lock)) != expected)
                throw new AssemblySourceException("Комплект изменился при копировании. Повторите чтение с диска.");
            Corrected = null;
        }

        internal void Check(bool contents)
        {
            var info = new FileInfo(Source);
            if (!info.Exists || info.Length != Length || info.LastWriteTimeUtc != Stamp ||
                contents && (!Paths.Equals(Source, NetworkLinks.LocalPath(Source)) ||
                    ComponentInspections.HashFile(Source, Stamp) != Digest))
                throw new AssemblySourceException("Файлы сборки изменились. Заново прочитайте её с диска.");
        }
    }

    private readonly KompasAssembly.AssemblyScratch scratch = new();
    private readonly Dictionary<string, Item> sources = new(Paths), copies = new(Paths);
    private readonly HashSet<string> relative = new(Paths), former = new(Paths);
    private readonly string root;
    private string oldRoot = "";
    private long remaining = 256 * Workload.MiB;
    internal int Count => relative.Count;
    internal string Document { get; private set; } = "";

    private SavedAssemblyCopy(string file) =>
        root = Path.GetDirectoryName(file)!.TrimEnd('\\') + "\\";

    internal static SavedAssemblyCopy? Prepare(string file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!file.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase) ||
            !ComponentInspections.OnFixedDrive(file)) return null;
        var plan = new SavedAssemblyCopy(file);
        bool ready = false;
        try
        {
            var watch = Stopwatch.StartNew();
            if (!plan.Build(file, token)) return null;
            plan.CheckSources(token, true);
            SessionDiagnostics.Note($"Временная сборка · файлов {plan.copies.Count} · локальных ссылок {plan.Count} · {watch.ElapsedMilliseconds} мс");
            ready = true;
            return plan;
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException or
            AssemblySourceException or AccessViolationException))
        {
            // An unsupported storage variant or an incomplete set is not a
            // missing component. Leave it to the normal read-only CAD resolver.
            token.ThrowIfCancellationRequested();
            SessionDiagnostics.Note($"Временная сборка · обычное чтение · 0x{ex.HResult:X8}");
            return null;
        }
        finally { if (!ready) plan.Dispose(); }
    }

    internal static string? LocalFile(string root, string oldRoot, string target)
    {
        if (!root.EndsWith("\\", StringComparison.Ordinal) || !oldRoot.EndsWith("\\", StringComparison.Ordinal) ||
            !oldRoot.StartsWith(@"\\", StringComparison.Ordinal) || !target.StartsWith(oldRoot, StringComparison.OrdinalIgnoreCase))
            return null;
        string tail = target.Substring(oldRoot.Length);
        if (tail.Length == 0 || tail.Length > 240 || tail.Split('\\').Any(p => p.Length == 0 ||
            p.EndsWith(".", StringComparison.Ordinal) || p.EndsWith(" ", StringComparison.Ordinal) ||
            p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || ExportFiles.IsDeviceName(p))) return null;
        string path = root + tail;
        if (Path.GetExtension(path).ToLowerInvariant() is not (".a3d" or ".m3d" or ".lyt" or ".png" or ".bmp" or ".jpg" or ".jpeg"))
            return null;
        return Paths.Equals(NetworkLinks.LocalPath(path), path) ? path : null;
    }

    private bool Build(string file, CancellationToken token)
    {
        // Discover the transferred file tree by exact relative paths, not
        // directory enumeration or basename search. Never probe an old share.
        var assemblies = new Stack<string>();
        var pending = new Queue<string>();
        var planned = new Dictionary<string, string>(Paths) { [file] = "" };
        var names = new HashSet<string>(Paths);
        assemblies.Push(file);
        while (assemblies.Count != 0 || pending.Count != 0)
        {
            token.ThrowIfCancellationRequested();
            if (assemblies.Count == 0 && Count == 0) return false;
            var source = assemblies.Count != 0 ? assemblies.Pop() : pending.Dequeue();
            var old = planned[source];
            if (!Paths.Equals(source, NetworkLinks.LocalPath(source))) return false;
            var info = new FileInfo(source);
            if (info.Length <= 0 || info.Length > 32 * Workload.MiB || (remaining -= info.Length) < 0) return false;
            var item = new Item(source, info);
            sources.Add(source, item);
            if (!PackageDocument.IsModel(source)) continue;
            var links = NetworkLinks.Scan(new[] { source }, false, token);
            if (links.Limited || links.Skipped != 0) return false;
            string? saved = links.Rows.SingleOrDefault(r => r.Type == NetworkLinks.Kind.FormerLocation)?.Target;
            if (saved == null) return false;
            if (Paths.Equals(file, source)) oldRoot = saved.Substring(0, saved.LastIndexOf('\\') + 1);
            else if (!Paths.Equals(old, saved)) return false;
            if (!Paths.Equals(LocalFile(root, oldRoot, saved), source)) return false;
            if (source.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase))
            {
                if (!names.Add(Path.GetFileName(source))) return false;
                using var input = File.OpenRead(source);
                item.Corrected = SavedAssemblyContext.Localize(input, saved, token);
                if (item.Corrected != null)
                {
                    relative.Add(@".\" + Path.GetFileName(source));
                    former.Add(saved);
                }
            }
            foreach (var link in links.Rows)
            {
                if (link.Type == NetworkLinks.Kind.FormerLocation) continue;
                string? path = LocalFile(root, oldRoot, link.Target);
                if (path == null) return false;
                if (planned.TryGetValue(path, out var previous))
                {
                    if (previous.Length != 0 && !Paths.Equals(previous, link.Target)) return false;
                    continue;
                }
                if (planned.Count >= 512) return false;
                planned.Add(path, link.Target);
                if (path.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase)) assemblies.Push(path);
                else pending.Enqueue(path);
            }
        }
        if (Count == 0) return false;
        scratch.BeginMirror();
        foreach (var item in sources.Values)
        {
            token.ThrowIfCancellationRequested();
            string path = scratch.Mirror(root, item.Source, item.Corrected);
            item.Temp = path;
            copies.Add(path, item);
            item.Protect(path);
        }
        Document = sources[file].Temp;
        return true;
    }

    // Resolve only files created by this session. Refuse a redirect to an
    // installed or network model even when it happens to have the same name.
    internal string Original(string path) => copies.TryGetValue(path, out var item)
        ? item.Source : throw new InvalidDataException("Компонент открыт вне временной папки.");

    internal string OriginalIfCopied(string path) => copies.TryGetValue(path, out var item) ? item.Source : path;

    internal string Working(string source) => sources.TryGetValue(source, out var item) ? item.Temp :
        throw new AssemblySourceException("Модели нет во временной копии. Заново прочитайте сборку с диска.");

    internal bool HasStamp(string source, DateTime stamp) =>
        sources.TryGetValue(source, out var item) && item.Stamp == stamp;

    internal bool Confirmed((string name, int kind)[]? links)
    {
        if (links == null || links.Length == 0) return false;
        var contexts = new HashSet<string>(Paths);
        var found = new HashSet<string>(Paths);
        foreach (var (name, kind) in links)
        {
            if (string.IsNullOrWhiteSpace(name) || former.Contains(name)) return false;
            if (kind == KompasAssembly.ExternalRefContextFile)
            {
                if (name.StartsWith(@"\\", StringComparison.Ordinal)) return false;
                if (relative.Contains(name))
                {
                    if (!contexts.Add(name)) return false;
                }
                else if (!Path.IsPathRooted(name)) return false;
            }
            else if (relative.Contains(name)) return false;
            if (kind is 11 or 16 or 36)
            {
                if (!PackageDocument.IsModel(name) || !copies.ContainsKey(name)) return false;
                found.Add(name);
            }
            if (kind == 12 && !copies.ContainsKey(name)) return false;
        }
        return contexts.SetEquals(relative) && found.SetEquals(copies.Keys.Where(k =>
            !Paths.Equals(k, Document) && PackageDocument.IsModel(k)));
    }

    internal const int LayoutFile = 5; // KOMPAS external file type

    internal (byte[] Data, string Library)? PartLayout(string file, NetworkLinks links,
        (string name, int kind)[] resolved, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!copies.TryGetValue(file, out var source) || links.Limited || links.Skipped != 0) return null;
        var styles = links.Rows.Where(r => r.Type == NetworkLinks.Kind.Layout).ToArray();
        if (styles.Length != 1 || !Paths.Equals(styles[0].Document, file)) return null;
        string old = styles[0].Target;
        if (!old.StartsWith(oldRoot, StringComparison.OrdinalIgnoreCase) ||
            !sources.TryGetValue(root + old.Substring(oldRoot.Length), out var layout)) return null;
        string former = oldRoot + source.Source.Substring(root.Length);
        return LayoutBuffer(file,former,old,layout.Temp,resolved,token);
    }

    // A copied M3D can lose a sibling layout even when the entire A3D
    // hierarchy cannot be mirrored. Require its stored relative path AND the
    // exact local library reported by this read-only KOMPAS session.
    internal static (byte[] Data, string Library)? SiblingLayout(string file,NetworkLinks links,
        (string name,int kind)[] resolved,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (links.Limited || links.Skipped!=0 || !ComponentInspections.OnFixedDrive(file)) return null;
        var former=links.Rows.Where(r=>r.Type==NetworkLinks.Kind.FormerLocation).ToArray();
        var styles=links.Rows.Where(r=>r.Type==NetworkLinks.Kind.Layout).ToArray();
        if (former.Length!=1 || styles.Length!=1 || !Paths.Equals(former[0].Document,file) ||
            !Paths.Equals(styles[0].Document,file)) return null;
        var saved=former[0].Target;
        string before=saved.Substring(0,saved.LastIndexOf('\\')+1);
        string folder=file.Substring(0,file.LastIndexOf('\\')+1);
        if (!Paths.Equals(LocalFile(folder,before,saved),file) ||
            LocalFile(folder,before,styles[0].Target) is not string library) return null;
        return LayoutBuffer(file,saved,styles[0].Target,library,resolved,token);
    }

    private static (byte[] Data,string Library)? LayoutBuffer(string file,string former,string old,string library,
        (string name,int kind)[] resolved,CancellationToken token)
    {
        if (resolved.Any(f=>f.kind==LayoutFile && Paths.Equals(f.name,old)) ||
            !resolved.Any(f=>f.kind==LayoutFile && Paths.Equals(f.name,library))) return null;
        try
        {
            using var input = File.OpenRead(file);
            var data = SavedAssemblyContext.LocalizeLayout(input, former, old, library, token);
            return data == null ? null : (data, library);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException or AccessViolationException))
        {
            token.ThrowIfCancellationRequested();
            SessionDiagnostics.Note($"Оформление временной детали · без замены · 0x{ex.HResult:X8}");
            return null;
        }
    }

    internal void CheckSources(CancellationToken token, bool contents)
    {
        foreach (var item in sources.Values)
        {
            token.ThrowIfCancellationRequested();
            item.Check(contents);
        }
    }

    public void Dispose() => Release(remove: true);

    internal void Release(bool remove)
    {
        foreach (var item in copies.Values) item.Lock?.Dispose();
        if (remove) scratch.Dispose();
        else SessionDiagnostics.Note("Временная сборка сохранена · выход отдельного КОМПАСа не подтверждён");
    }
}
