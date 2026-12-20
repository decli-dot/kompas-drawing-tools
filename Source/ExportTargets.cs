using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace KompasDrawingTools;

// Reserve one stem per component before starting COM. Two occurrences with
// different source IDs may legitimately request the same output name.
internal sealed class ExportTargets
{
    internal readonly List<string> Existing=new();
    private readonly Dictionary<ExportChoice,Target> destinations=new();
    internal Target this[ExportChoice choice] => destinations[choice];

    internal ExportTargets(IEnumerable<ExportChoice> choices,string root,ProductionOptions? settings,bool keepBoth)
    {
        var reserved=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var choice in choices.Where(c=>c.Selected))
        {
            var folder=settings?.Folder(root,choice.Row) ?? root;
            var naming=settings?.Naming ?? ExportNaming.Default;
            var exts=new List<string>();
            if (choice.Iges) exts.Add(".igs");
            if (choice.Dxf) exts.Add(".dxf");
            if (choice.Dxf && choice.Options.HasFlag(ExportOptions.DebugFragment)) exts.Add(".frw");
            var path=naming.PathStem(folder,choice.Row,"");
            for (int i=1;reserved.Contains(path) || keepBoth &&
                (File.Exists(path+".dxf") || File.Exists(path+".frw") || File.Exists(path+".igs"));i++)
                path=naming.PathStem(folder,choice.Row," ("+i+")");
            reserved.Add(path);
            var dest=new Target(path,exts,!keepBoth);
            destinations.Add(choice,dest);
            Existing.AddRange(dest.Previous.Keys);
        }
    }

    internal sealed class Target
    {
        internal readonly string Stem;
        private readonly List<string> extensions;
        internal readonly Dictionary<string,(long Length,DateTime Time)> Previous=new(StringComparer.OrdinalIgnoreCase);
        internal Target(string stem,List<string> types,bool checkExisting)
        {
            Stem=stem;
            extensions=types;
            if (!checkExisting) return;
            foreach (string type in types)
            {
                var file=new FileInfo(stem+type);
                if (file.Exists) Previous.Add(file.FullName,(file.Length,file.LastWriteTimeUtc));
            }
        }

        // Converters write to fresh temporary paths. A failed conversion, a
        // cancellation or a failed second file leaves the original pair intact.
        internal void Publish(ExportResult result, CancellationToken token,Action<string> convert,
            Action? beforePublish = null)
        {
            string dir=Path.GetDirectoryName(Stem)!;
            Directory.CreateDirectory(dir);
            string stage=Path.Combine(dir,Guid.NewGuid().ToString("N"));
            var done=new List<(string Path,string? Backup)>();
            bool committed=false;
            try
            {
                convert(stage);
                token.ThrowIfCancellationRequested();
                if (result.Errors.Count>0) return;
                if (extensions.Any(ext=>!result.Files.Contains(stage+ext)))
                    throw new IOException("Не получен полный комплект файлов детали.");
                // The user can edit KOMPAS while a native converter is running.
                // Revalidate before replacing even the first file of a pair.
                beforePublish?.Invoke();
                foreach (var ext in extensions)
                {
                    token.ThrowIfCancellationRequested();
                    string path=Stem+ext;
                    string? backup=null;
                    if (Previous.TryGetValue(path,out var old))
                    {
                        var file=new FileInfo(path);
                        if (!file.Exists || (file.Length,file.LastWriteTimeUtc)!=old)
                            throw new IOException("После подтверждения файл изменился. Повторите выгрузку. "+path);
                        backup=stage+ext+".bak";
                        File.Replace(stage+ext,path,backup);
                    }
                    else File.Move(stage+ext,path);
                    done.Add((path,backup));
                }
                committed=true;
            }
            finally
            {
                result.Files.Clear();
                foreach (var item in done.AsEnumerable().Reverse())
                {
                    try
                    {
                        if (committed)
                        {
                            if (item.Backup!=null) File.Delete(item.Backup);
                        }
                        else if (item.Backup!=null) File.Replace(item.Backup,item.Path,null);
                        else File.Delete(item.Path);
                    }
                    catch (Exception ex)
                    {
                        result.Errors.Add("Проверьте файлы после выгрузки. "+item.Path+" "+item.Backup+" "+ex.Message);
                    }
                }
                if (committed) result.Files.AddRange(done.Select(d=>d.Path));
                foreach (var ext in extensions)
                {
                    try { File.Delete(stage+ext); }
                    catch (Exception ex) { result.Errors.Add("Временный файл — "+ex.Message); }
                }
            }
        }
    }
}
