using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace KompasDrawingTools;

// The revision identifies the exact bytes that this editor read or committed.
// It is deliberately independent of the timestamp and of the JSON schema.
internal static class SheetLayoutStorage
{
    // On Windows a reader can briefly see a missing name during replacement
    // with a backup. Serialize only opening a handle and switching names.
    // Existing handles can read the original version through the rename.
    private static readonly object Names=new();

    internal static FileStream OpenRead(string path)
    {
        lock (Names) return File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
    }

    internal static string Digest(Stream stream)
    {
        using var sha=SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(stream));
    }

    internal static string? Revision(string path)
    {
        try
        {
            using var stream=OpenRead(path);
            return Digest(stream);
        }
        catch (FileNotFoundException) { return null; }
    }

    internal static string NewPath(string folder) =>
        Path.Combine(folder,Guid.NewGuid().ToString("N")+SheetLayoutFile.Extension);

    // Lock a stable name, not the file handle replaced by File.Replace.
    // DeleteOnClose also releases it after an abnormal exit.
    private static FileStream Lock(string path)
    {
        using var sha=SHA256.Create();
        byte[] key=sha.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFileName(path).ToUpperInvariant()));
        var name=BitConverter.ToString(key,0,12).Replace("-","")+".lck";
        return new FileStream(Path.Combine(Path.GetDirectoryName(path)!,name),
            FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);
    }

    private static void Failure(string stage,Exception error)
    {
        // Log only fixed stage names and numeric codes, never a path or a project label.
        int code=error.HResult;
        string win32=((uint)code>>16)==0x8007 ? $" · Windows {code & 0xffff}" : "";
        SessionDiagnostics.Note($"Раскрой · {stage} · 0x{code:X8}{win32}");
    }

    internal static void EnsureFolder(string folder)
    {
        try { Directory.CreateDirectory(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Failure("папка автокопий",ex);
            throw;
        }
    }

    internal static T Retry<T>(Func<T> action,string stage)
    {
        // Checkpoints are synchronous. Bound the total wait on the UI thread.
        for (int attempt=0;;attempt++)
        {
            try { return action(); }
            catch (IOException ex) when (attempt<3 && (ex.HResult & 0xffff) is 2 or 32 or 33 or 80 or 1175)
            {
                Failure(stage+" · повтор "+(attempt+1),ex);
                Thread.Sleep(16<<attempt);
            }
        }
    }

    internal static bool Delete(string path,string revision,bool retry=true)
    {
        bool Attempt()
        {
            using var guard=Lock(Path.GetFullPath(path));
            var current=Revision(path);
            if (current==null) return true;
            if (current!=revision)
            {
                SessionDiagnostics.Note("Раскрой · удаление пропущено · другая версия");
                return false;
            }
            File.Delete(path);
            return true;
        }
        const string stage="удаление автокопии";
        try { return retry ? Retry(Attempt,stage) : Attempt(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Failure(stage,ex);
            throw;
        }
    }

    private static void Discard(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Failure("очистка после записи",ex); }
    }

    internal static string Write(string path,byte[] bytes,string? expected)
    {
        string folder=Path.GetDirectoryName(path)!;
        string tmp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
        using var prepared=new MemoryStream(bytes,false);
        string revision=Digest(prepared);
        string stage="подготовка файла";
        bool staged=false;
        try
        {
            using (var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                staged=true;
                stream.Write(bytes,0,bytes.Length);
                stream.Flush(true);
            }
            stage="блокировка записи";
            using var guard=Retry(()=>Lock(path),stage);
            stage="проверка временного файла";
            if (Retry(()=>Revision(tmp),stage)!=revision)
                throw new IOException("Временный файл раскроя не прошёл проверку. Повторите сохранение.");
            // An interrupted replacement can move the original to the backup.
            // Use a recoverable name, including if the process stops here.
            string backup=NewPath(folder);
            try
            {
                stage=expected==null ? "создание файла" : "замена файла";
                Retry(()=>
                {
                    if (Revision(path)!=expected)
                    {
                        stage="конфликт версий";
                        throw new IOException("Файл раскроя изменился. Сохраните свой вариант под другим именем.");
                    }
                    if (expected==null) File.Move(tmp,path);
                    else lock (Names) File.Replace(tmp,path,backup);
                    staged=false;
                    return true;
                },stage);
                stage="проверка записи";
                if (Retry(()=>Revision(path),stage)!=revision)
                    throw new IOException("Не удалось подтвердить содержимое записанного раскроя.");
                stage="проверка предыдущей версии";
                if (expected!=null && Retry(()=>Revision(backup),stage)!=expected)
                    throw new IOException("Во время записи исходный файл раскроя изменился.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!File.Exists(backup)) throw;
                // Never put an older version over a file changed by another writer.
                if (!File.Exists(path))
                {
                    try { File.Move(backup,path); }
                    catch (Exception restore) when (restore is IOException or UnauthorizedAccessException)
                    { Failure("возврат предыдущей версии",restore); }
                }
                if (!File.Exists(backup)) throw;
                Failure(stage,ex);
                stage="резервная копия оставлена";
                throw new IOException(ex.Message+Environment.NewLine+"Предыдущая версия сохранена в "+backup,ex);
            }
            if (expected!=null) Discard(backup);
            SessionDiagnostics.Note("Раскрой · проверка записи пройдена");
            return revision;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Failure(stage,ex);
            throw;
        }
        finally { if (staged) Discard(tmp); }
    }
}
