using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using static KompasDrawingTools.AssemblyPackage;

namespace KompasDrawingTools;

internal sealed partial class KompasAssembly
{
    // A standalone copy of the A3D breaks relative insertions. Collect model
    // paths from the verified source editor before closing it. Only mirror
    // references in the project folder. System libraries remain in place.
    private string[] AssemblyReferences(ComDispatch doc, ComDispatch part, string file)
    {
        using var api=As(doc,"IKompasDocument1");
        var models=new HashSet<string>(Paths);
        void Include(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !SupportModels.IsModel(path)) return;
            string full=FullLink(file,path);
            if (!Paths.Equals(full,file) && File.Exists(full)) models.Add(full);
        }
        foreach (var link in ExternalPaths(api,true)) Include(link.Path);
        using var parts=part.RequireObject("Parts");
        int count=parts.GetInt("Count");
        for (int i=0;i<count;i++)
        {
            using var child=parts.RequireObject("Part",i);
            if (!child.GetBool("IsLocal")) Include(child.Get<string>("FileName"));
        }
        return models.ToArray();
    }

    // A lone M3D in TEMP can send KOMPAS back to an old network location
    // for an image or a layout. Match the stored relationship and the editor's
    // resolved local file. Never open a path read from the archive.
    private string[] DetailResources(ComDispatch original, string file, CancellationToken token,
        bool useLayout, out (byte[] Data, string Library)? localized)
    {
        localized = null;
        if (!ComponentInspections.OnFixedDrive(file)) return Array.Empty<string>();
        try
        {
            // Optional fast path. Avoid expanding large archives for small attachments.
            if (new FileInfo(NetworkLinks.LocalPath(file)).Length > 8 * Workload.MiB) return Array.Empty<string>();
            var links = NetworkLinks.Scan(new[] { file }, false, token);
            if (links.Limited || links.Skipped != 0 || !links.Rows.Any(r => r.Type == NetworkLinks.Kind.Image ||
                useLayout && Temporary && r.Type == NetworkLinks.Kind.Layout)) return Array.Empty<string>();
            using var api = As(original, "IKompasDocument1");
            var files = TypedExternalFiles(api);
            if (files == null) return Array.Empty<string>();
            if (useLayout && savedCopy!=null) localized=savedCopy.PartLayout(file,links,files,token);
            else if (useLayout && Temporary && original.GetBool("ReadOnly") && !original.GetBool("Changed"))
                localized=SavedAssemblyCopy.SiblingLayout(file,links,files,token);
            const int raster = 12; // ksEFTRasterFile
            return AssemblyScratch.ImageFiles(file, links.Rows, files.Where(f => f.kind == raster).Select(f => f.name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Security.SecurityException or UserInputException or InvalidCastException or
            FormatException or OverflowException ||
            ex is COMException && !AssemblyUnavailableException.Shared(ex))
        {
            return Array.Empty<string>();
        }
    }

    private bool UsesLayout(ComDispatch doc, string path)
    {
        try
        {
            using var api = As(doc, "IKompasDocument1");
            var files = TypedExternalFiles(api);
            return files != null && !doc.GetBool("Changed") &&
                files.Any(f => f.kind == SavedAssemblyCopy.LayoutFile && Paths.Equals(f.name, path)) &&
                !files.Any(f => f.kind == SavedAssemblyCopy.LayoutFile &&
                    (string.IsNullOrWhiteSpace(f.name) || f.name.StartsWith(@"\\", StringComparison.Ordinal)));
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException or UserInputException ||
            ex is COMException && !AssemblyUnavailableException.Shared(ex)) { return false; }
    }

    internal sealed class AssemblyScratch : IDisposable
    {
        private readonly string folder=Path.Combine(Path.GetTempPath(),"KDT-"+Guid.NewGuid().ToString("N"));
        private readonly List<string> files=new();
        private bool disposed;
        private readonly HashSet<string> folders=new(Paths);
        // KOMPAS can retain its last working directory until another model
        // opens. Retry empty directories only after leaving that editor.
        private static readonly HashSet<string> pending=new(Paths);
        private static readonly Dictionary<string,(long Length,DateTime Stamp)> locked=new(Paths);

        internal static void RetryCleanup()
        {
            lock (pending)
            {
                foreach (var file in locked.ToArray())
                {
                    try
                    {
                        var info=new FileInfo(file.Key);
                        if (info.Exists && info.Length==file.Value.Length && info.LastWriteTimeUtc==file.Value.Stamp)
                            info.Delete();
                        locked.Remove(file.Key);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                foreach (var path in pending.OrderByDescending(p=>p.Length).ToArray())
                {
                    try
                    {
                        if (Directory.Exists(path)) Directory.Delete(path,false);
                        pending.Remove(path);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        private void Prepare()
        {
            if (disposed) throw new ObjectDisposedException(nameof(AssemblyScratch));
            if (Directory.Exists(folder)) throw new IOException("Временная папка уже занята.");
            Directory.CreateDirectory(folder);
            folders.Add(folder);
        }

        internal void BeginMirror()
        {
            if (!ComponentInspections.OnFixedDrive(folder)) throw new InvalidDataException();
            NetworkLinks.LocalPath(Path.GetDirectoryName(folder)!);
            Prepare();
        }

        internal string Mirror(string root, string source, byte[]? prepared)
        {
            if (disposed || !folders.Contains(folder) || !root.EndsWith("\\", StringComparison.Ordinal) ||
                !source.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
                !Paths.Equals(source, NetworkLinks.LocalPath(source)) ||
                folder.Length + source.Length - root.Length + 6 >= 260) throw new InvalidDataException();
            return Duplicate(root, source, prepared, guarded: true);
        }

        private string Duplicate(string root,string source, byte[]? prepared = null, bool guarded = false)
        {
            string target=Path.GetFullPath(Path.Combine(folder,source.Substring(root.Length)));
            if (!target.StartsWith(folder+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Проверьте путь в составе подсборки.");
            string parent=Path.GetDirectoryName(target)!;
            while (folders.Add(parent)) parent=Path.GetDirectoryName(parent)!;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (guarded) NetworkLinks.LocalPath(Path.GetDirectoryName(target)!);
            if (prepared == null)
            {
                File.Copy(source,target);
                files.Add(target);
            }
            else
            {
                using var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                files.Add(target);
                stream.Write(prepared, 0, prepared.Length);
            }
            File.SetAttributes(target,FileAttributes.Normal);
            return target;
        }

        internal static string[] ImageFiles(string file, IEnumerable<NetworkLinks.Finding> links, IEnumerable<string> resolved)
        {
            var local = new HashSet<string>(resolved, Paths);
            var targets = new HashSet<string>(Paths);
            string? old = links.FirstOrDefault(r => r.Type == NetworkLinks.Kind.FormerLocation && Paths.Equals(r.Document, file))?.Target;
            if (old == null) return Array.Empty<string>();
            string prefix = old.Substring(0, old.LastIndexOf('\\') + 1);
            if (prefix.Length == 0 || !Paths.Equals(prefix + Path.GetFileName(file), old)) return Array.Empty<string>();
            string root = Path.GetDirectoryName(file)! + Path.DirectorySeparatorChar;
            foreach (var row in links)
            {
                if (row.Type != NetworkLinks.Kind.Image || !Paths.Equals(row.Document, file) ||
                    !row.Target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                string relative = row.Target.Substring(prefix.Length);
                if (relative.Length == 0 || relative.IndexOfAny(new[] { ':', '/' }) >= 0 ||
                    relative.Split('\\').Any(s => s.Length == 0 || s.EndsWith(".") || s.EndsWith(" "))) continue;
                string candidate = root + relative;
                if (local.Contains(candidate) && Paths.Equals(candidate, NetworkLinks.LocalPath(candidate)))
                    targets.Add(candidate);
            }
            return targets.ToArray();
        }

        internal static bool CanSavePart(string path, HashSet<string> owned)
        {
            if (!owned.Contains(path)) return false;
            static bool Generated(string name) => name.StartsWith("KDT-", StringComparison.Ordinal) &&
                Guid.TryParseExact(name.Substring(4), "N", out _);
            string name = Path.GetFileNameWithoutExtension(path);
            if (!Generated(name)) return false;
            string temp = Path.GetTempPath();
            if (Paths.Equals(path, Path.Combine(temp, name + ".m3d"))) return true;
            string directory = Path.GetFileName(Path.GetDirectoryName(path)!);
            return Generated(directory) && Paths.Equals(path, Path.Combine(temp, directory, name + ".m3d"));
        }

        internal string PartFolder(string file, string[] images, CancellationToken token)
        {
            string root = Path.GetDirectoryName(file)! + Path.DirectorySeparatorChar;
            long remaining = 16 * Workload.MiB;
            try
            {
                token.ThrowIfCancellationRequested();
                Prepare();
                // Leave room for the M3D name and its backup on legacy file APIs.
                if (folder.Length + 45 >= 260) return Path.GetTempPath();
                foreach (string image in images)
                {
                    token.ThrowIfCancellationRequested();
                    if (!image.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
                        Path.GetExtension(image).ToLowerInvariant() is not (".png" or ".bmp" or ".jpg" or ".jpeg") ||
                        !Paths.Equals(image, NetworkLinks.LocalPath(image)) ||
                        (remaining -= new FileInfo(image).Length) < 0) return Path.GetTempPath();
                    Duplicate(root, image);
                }
                SessionDiagnostics.Note($"Временная деталь · связанных изображений {images.Length}");
                return folder;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                NotSupportedException or System.Security.SecurityException or UserInputException)
            {
                // A missing image must not prevent an otherwise usable export.
                return Path.GetTempPath();
            }
        }

        internal string Copy(string file, IEnumerable<string> references)
        {
            file=Path.GetFullPath(file);
            string root=Path.GetDirectoryName(file)!.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
            Prepare();
            foreach (string source in references.Select(Path.GetFullPath).Distinct(Paths))
                if (source.StartsWith(root,StringComparison.OrdinalIgnoreCase) && SupportModels.IsModel(source) && !Paths.Equals(source,file))
                    Duplicate(root,source);
            return Duplicate(root,file);
        }

        public void Dispose()
        {
            // Delete only our own copies. Never walk or delete an unknown tree.
            if (disposed) return;
            disposed=true;
            foreach (var path in files)
            {
                try { File.Delete(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A single reference can stay locked until KOMPAS exits.
                    // Finish the other files and preserve the primary CAD error.
                    try
                    {
                        var info=new FileInfo(path);
                        if (info.Exists) lock (pending) locked[path]=(info.Length,info.LastWriteTimeUtc);
                    }
                    catch (Exception io) when (io is IOException or UnauthorizedAccessException)
                    {
                        SessionDiagnostics.Note($"Не удалось удалить временную модель · {io.GetType().Name}");
                    }
                }
            }
            lock (pending) pending.UnionWith(folders);
            RetryCleanup();
        }
    }
}
