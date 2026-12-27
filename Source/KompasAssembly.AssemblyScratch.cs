using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

        internal string Copy(string file, IEnumerable<string> references)
        {
            if (disposed) throw new ObjectDisposedException(nameof(AssemblyScratch));
            file=Path.GetFullPath(file);
            string root=Path.GetDirectoryName(file)!.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
            if (Directory.Exists(folder)) throw new IOException("Временная папка уже занята.");
            Directory.CreateDirectory(folder);
            folders.Add(folder);
            string Duplicate(string source)
            {
                string target=Path.GetFullPath(Path.Combine(folder,source.Substring(root.Length)));
                if (!target.StartsWith(folder+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Проверьте путь в составе подсборки.");
                string parent=Path.GetDirectoryName(target)!;
                while (folders.Add(parent)) parent=Path.GetDirectoryName(parent)!;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(source,target);
                files.Add(target);
                File.SetAttributes(target,FileAttributes.Normal);
                return target;
            }
            foreach (string source in references.Select(Path.GetFullPath).Distinct(Paths))
                if (source.StartsWith(root,StringComparison.OrdinalIgnoreCase) && SupportModels.IsModel(source) && !Paths.Equals(source,file))
                    Duplicate(source);
            return Duplicate(file);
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
