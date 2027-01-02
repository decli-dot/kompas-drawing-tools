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

    internal readonly List<string> Preserved=new();
    internal readonly List<string> Replacements=new();

    internal ExportTargets(IEnumerable<ExportChoice> choices,string root,ProductionOptions? settings,bool keepBoth,
        bool deferRead=false,CancellationToken token=default,ExportHistory? history=null)
    {
        history ??= settings?.History ?? new ExportHistory();
        bool trusted=!keepBoth && history.Current(token);
        var reserved=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var next=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        var occupied=new Dictionary<string,HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var naming=settings?.Naming ?? ExportNaming.Default;
        HashSet<string> Contents(string folder)
        {
            if (occupied.TryGetValue(folder,out var result)) return result;
            result=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(folder))
                foreach (var file in Directory.EnumerateFileSystemEntries(folder))
                {
                    token.ThrowIfCancellationRequested();
                    string ext=Path.GetExtension(file).ToLowerInvariant();
                    if (ext is ".dxf" or ".frw" or ".igs") result.Add(Path.GetFileName(file));
                }
            occupied.Add(folder,result);
            return result;
        }
        foreach (var choice in choices.Where(c=>c.Selected))
        {
            token.ThrowIfCancellationRequested();
            var row=choice.Row;
            var folder=settings?.Folder(root,row) ?? root;
            var exts=new List<string>();
            if (choice.Iges) exts.Add(".igs");
            if (choice.Dxf) exts.Add(".dxf");
            if (choice.Dxf && choice.Options.HasFlag(ExportOptions.DebugFragment)) exts.Add(".frw");
            string basis=naming.PathStem(folder,row,"");
            string Stem(int i) => i==0 ? basis : naming.PathStem(folder,row," ("+i+")");
            string id=ExportHistory.Identity(row,basis,exts);
            int number=keepBoth ? 0 : history.Number(id);
            string path=Stem(number);
            string[]? expected=trusted ? history.Expected(id,path,exts.Count) : null;
            var disk=Contents(folder);
            bool Has(string p,string ext) => disk.Contains(Path.GetFileName(p)+ext);
            bool Taken(string p) => Has(p,".dxf") || Has(p,".frw") || Has(p,".igs");
            // Never replace an orphaned half, or leave an older FRW next to a new DXF.
            if (expected!=null && (exts.Any(ext=>!Has(path,ext)) ||
                choice.Dxf && Has(path,".frw") && !exts.Contains(".frw"))) expected=null;
            if (reserved.Contains(path) || expected==null)
            {
                expected=null;
                string? old=!keepBoth && Taken(path) ? path : null;
                if (!next.TryGetValue(basis,out number)) number=0;
                path=Stem(number);
                while (reserved.Contains(path) || Taken(path))
                {
                    token.ThrowIfCancellationRequested();
                    path=Stem(++number);
                }
                next[basis]=number+1;
                if (old!=null) Preserved.Add(row.Description+"\r\n"+old+"  →  "+Path.GetFileName(path));
            }
            reserved.Add(path);
            var dest=new Target(path,exts,expected!=null,deferRead,expected,
                hashes=>history.Remember(id,path,number,hashes),expected!=null ? history.HoldCurrent : null);
            destinations.Add(choice,dest);
            Existing.AddRange(dest.Previous);
            if (dest.Previous.Count!=0)
                Replacements.Add(row.Description+"\r\n"+string.Join("\r\n",dest.Previous));
        }
    }

    // The overwrite button is enabled only after the background reader has finished.
    internal void ReadExisting(CancellationToken token)
    {
        foreach (var target in destinations.Values) target.ReadExisting(token);
    }

    internal sealed class Target
    {
        internal readonly string Stem;
        private readonly List<string> extensions;
        private readonly Dictionary<string,(long Length,DateTime Time,byte[]? Digest)> previous=new(StringComparer.OrdinalIgnoreCase);
        internal IReadOnlyCollection<string> Previous => previous.Keys;

        private readonly string[]? expected;
        private readonly Action<byte[][]>? remember;
        private readonly Func<CancellationToken,IDisposable?>? holdOwner;

        internal Target(string stem,List<string> types,bool checkExisting,bool deferRead=false,
            string[]? expected=null,Action<byte[][]>? remember=null,Func<CancellationToken,IDisposable?>? holdOwner=null)
        {
            this.holdOwner=holdOwner;
            this.expected=expected;
            this.remember=remember;
            Stem=stem;
            extensions=types;
            if (!checkExisting) return;
            foreach (string type in types)
            {
                var file=new FileInfo(stem+type);
                if (file.Exists) previous.Add(file.FullName,(file.Length,file.LastWriteTimeUtc,null));
            }
            if (expected!=null && previous.Count!=extensions.Count)
                throw new IOException("Комплект изменился во время проверки. Повторите выгрузку.");
            if (!deferRead) ReadExisting(default);
        }

        internal void ReadExisting(CancellationToken token)
        {
            foreach (string path in previous.Keys.ToArray())
            {
                var old=previous[path];
                if (old.Digest!=null) continue;
                var digest=ExportFiles.Digest(path,token);
                var file=new FileInfo(path);
                if (!file.Exists || file.Length!=old.Length || file.LastWriteTimeUtc!=old.Time)
                    throw new IOException("Файл изменился во время проверки. Повторите выгрузку. "+path);
                if (expected!=null && expected[extensions.IndexOf(Path.GetExtension(path))]!=ExportHistory.Hex(digest))
                    throw new IOException("Содержимое отличается от предыдущей выгрузки. Сохраните обе версии. "+path);
                previous[path]=(old.Length,old.Time,digest);
            }
        }

        // An unrequested companion can appear after the plan was confirmed.
        // Never publish a DXF beside a fragment from another job. Batch plans
        // also reserve the stem across sheet and tube formats.
        private void CheckCompanions()
        {
            void RequireAbsent(string extension)
            {
                if (extensions.Contains(extension)) return;
                string name=Stem+extension;
                if (File.Exists(name) || Directory.Exists(name))
                    throw new IOException("Имя уже занято другим комплектом. Выберите новое имя или папку. "+name);
            }
            if (extensions.Contains(".dxf")) RequireAbsent(".frw");
            if (remember==null) return;
            RequireAbsent(".igs");
            RequireAbsent(".dxf");
            if (!extensions.Contains(".dxf")) RequireAbsent(".frw");
        }

        private bool CheckDestination(string path,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var file=new FileInfo(path);
            if (previous.TryGetValue(path,out var old))
            {
                if (old.Digest!=null && file.Exists && file.Length==old.Length && file.LastWriteTimeUtc==old.Time &&
                    ExportFiles.Digest(path,token).SequenceEqual(old.Digest)) return true;
            }
            else if (!file.Exists && !Directory.Exists(path)) return false;
            throw new IOException("После подтверждения файл изменился. Повторите выгрузку. "+path);
        }

        // Never let cancellation or a transient sharing violation abandon a partially
        // published pair. A reader may also be editing the DXF between attempts.
        private void Restore(string path,string? backup,byte[] written)
        {
            PreferencesStore.RetryReplacement(_=>
            {
                if (backup!=null) CheckBackup(path,backup);
                if (!ExportFiles.Digest(path).SequenceEqual(written))
                    throw new UserInputException("Файл изменён во время выгрузки. Правки сохранены.");
                if (backup==null) File.Delete(path);
                else File.Replace(backup,path,null);
            },"Файл занят. Закройте его и проверьте обе версии.");
        }

        private void CheckBackup(string path,string backup)
        {
            if (!ExportFiles.Digest(backup).SequenceEqual(previous[path].Digest!))
                throw new UserInputException("Резервная копия изменилась. Сверьте обе версии.");
        }

        internal void Publish(ExportResult result, CancellationToken token,Action<string> convert,
            Action? beforePublish = null)
        {
            string dir=Path.GetDirectoryName(Stem)!;
            Directory.CreateDirectory(dir);
            string stage=Path.Combine(dir,Guid.NewGuid().ToString("N"));
            var done=new List<(string Path,string? Backup,byte[] Written)>(extensions.Count);
            bool committed=false;
            var staged=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
            System.Runtime.ExceptionServices.ExceptionDispatchInfo? interrupted=null;
            result.Staged=staged;
            try
            {
                convert(stage);
                token.ThrowIfCancellationRequested();
                if (result.Errors.Count>0) return;
                if (extensions.Any(ext=>!result.Files.Contains(stage+ext)))
                    throw new IOException("Не получен полный комплект файлов детали.");
                // Retain the exact bytes for rollback, including a single DXF if
                // a fragment appears while the output name is being committed.
                var written=new byte[extensions.Count][];
                for (int i=0;i<extensions.Count;i++)
                {
                    string temporary=stage+extensions[i];
                    if (!staged.TryGetValue(temporary,out var bytes))
                        staged[temporary]=bytes=ExportFiles.Digest(temporary,token);
                    written[i]=bytes;
                }

                // Validate the whole set before touching the first file. File 0
                // is checked below. Recheck the others immediately before each write.
                beforePublish?.Invoke();
                // CAD conversion can take minutes between two approved replacements.
                // Keep this receipt stable until the entire pair has been verified.
                using var owner=holdOwner?.Invoke(token);
                CheckCompanions();
                for (int i=1;i<extensions.Count;i++)
                {
                    CheckDestination(Stem+extensions[i],token);
                    ExportFiles.RequireContent(stage+extensions[i],written[i],token);
                }
                for (int i=0;i<extensions.Count;i++)
                {
                    string ext=extensions[i],path=Stem+ext;
                    bool replace=CheckDestination(path,token);
                    ExportFiles.RequireContent(stage+ext,written[i],token);
                    token.ThrowIfCancellationRequested();
                    string? backup=null;
                    if (replace)
                    {
                        backup=stage+ext+".bak";
                        try { File.Replace(stage+ext,path,backup); }
                        catch (IOException ex) when (File.Exists(backup))
                        {
                            result.RequireRecovery(path,backup,ex);
                            throw;
                        }
                    }
                    else File.Move(stage+ext,path);
                    staged.Remove(stage+ext);
                    done.Add((path,backup,written[i]));
                }
                CheckCompanions();
                foreach (var item in done) ExportFiles.RequireContent(item.Path,item.Written,token);
                committed=true;
                remember?.Invoke(written);
            }
            catch (OperationCanceledException ex)
            {
                // Recovery information must be visible to the caller's exception
                // filters, which otherwise run before finally blocks unwind.
                interrupted=System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                result.Staged=null;
                result.Files.Clear();
                foreach (var item in done.AsEnumerable().Reverse())
                {
                    try
                    {
                        if (!committed) Restore(item.Path,item.Backup,item.Written);
                        else if (item.Backup!=null)
                        {
                            // A change between the destination check and Replace
                            // must never be silently discarded with the backup.
                            PreferencesStore.RetryReplacement(_=>
                            {
                                CheckBackup(item.Path,item.Backup);
                                File.Delete(item.Backup);
                            },"Резервная копия занята. Не удалось удалить её после выгрузки.");
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!committed) result.RequireRecovery(item.Path,item.Backup,ex);
                        else result.Errors.Add("Проверьте резервную копию файла "+item.Path+
                            "\r\n"+item.Backup+"\r\n"+ex.Message);
                    }
                }
                if (committed) result.Files.AddRange(done.Select(d=>d.Path));
                foreach (var ext in extensions)
                    if (staged.TryGetValue(stage+ext,out var expected))
                        ExportFiles.Discard(result,stage+ext,expected);
            }
            interrupted?.Throw();
        }
    }
}
