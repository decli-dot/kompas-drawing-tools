using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace KompasDrawingTools;

// Optional, per-user receipts. A missing, unreadable or stale receipt never
// grants permission to overwrite. No document paths or names are stored.
internal sealed class ExportHistory : IDisposable
{
    private const int Limit = 4096;
    private readonly string? file;
    private readonly Dictionary<string,string[]> original = new(StringComparer.Ordinal);
    private readonly Dictionary<string,string[]> entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string,string> owners = new(StringComparer.Ordinal);
    private readonly HashSet<string> changed = new(StringComparer.Ordinal);
    private readonly HashSet<string> written = new(StringComparer.Ordinal);
    private readonly byte[]? snapshot;

    internal ExportHistory(string? folder=null)
    {
        if (folder==null) return;
        file=Path.Combine(folder,"Cache","export-receipts-v1.txt");
        try
        {
            original=Read(file,out snapshot);
            foreach (var pair in original)
            {
                entries.Add(pair.Key,pair.Value);
                owners.Add(pair.Value[2],pair.Key);
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { /* No permission to replace. */ }
    }

    // Version 1 could retain two sources for one path after both sets had
    // been moved away. A matching DXF hash cannot distinguish their owners.
    private static Dictionary<string,string[]> Read(string path,out byte[]? digest)
    {
        digest=null;
        if (!File.Exists(path)) return new(StringComparer.Ordinal);
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if (stream.Length>Limit*320) return new(StringComparer.Ordinal);
        using (var sha=SHA256.Create()) digest=sha.ComputeHash(stream);
        stream.Position=0;
        using var reader=new StreamReader(stream,Encoding.ASCII);
        var records=new List<string[]>();
        var ids=new HashSet<string>(StringComparer.Ordinal);
        var paths=new HashSet<string>(StringComparer.Ordinal);
        var duplicateIds=new HashSet<string>(StringComparer.Ordinal);
        var duplicatePaths=new HashSet<string>(StringComparer.Ordinal);
        while (reader.ReadLine() is string line)
        {
            string[] fields=line.ToUpperInvariant().Split(' ');
            if (records.Count>=Limit || fields.Length is not (4 or 5) ||
                !int.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out int n) || n>1000000 ||
                fields.Where((_,i)=>i!=1).Any(v=>v.Length!=64 || !v.All(Uri.IsHexDigit)))
                return new(StringComparer.Ordinal);
            if (!ids.Add(fields[0])) duplicateIds.Add(fields[0]);
            if (!paths.Add(fields[2])) duplicatePaths.Add(fields[2]);
            records.Add(fields);
        }
        return records.Where(r=>!duplicateIds.Contains(r[0]) && !duplicatePaths.Contains(r[2]))
            .ToDictionary(r=>r[0],StringComparer.Ordinal);
    }

    private static bool Unavailable(Exception ex) => ex is IOException or UnauthorizedAccessException
        or System.Security.SecurityException or NotSupportedException or ArgumentException;

    private static string Key(string value)
    {
        using var hash=SHA256.Create();
        return Hex(hash.ComputeHash(Encoding.UTF8.GetBytes(value.ToUpperInvariant())));
    }

    internal static string Hex(byte[] hash) => BitConverter.ToString(hash).Replace("-","");

    internal static string Identity(ComponentRow row,string stem,List<string> extensions) =>
        Key(string.Join("\0",Path.GetFullPath(stem),row.SourceKey,row.BodyId,row.NoDrawing,string.Join("",extensions)));

    internal int Number(string id) => entries.TryGetValue(id,out var data) &&
        int.TryParse(data[1],NumberStyles.None,CultureInfo.InvariantCulture,out int n) && n<=1000000 ? n : 0;

    internal bool Current(CancellationToken token)
    {
        bool current=TryHold(token,out var receipt);
        receipt?.Dispose();
        return current;
    }

    // Equal bytes and timestamps do not imply the same owner. Do not hold a
    // read handle during the dialog or CAD work, only at each replacement.
    internal IDisposable? HoldCurrent(CancellationToken token)
    {
        if (TryHold(token,out var receipt)) return receipt;
        throw new IOException("Список предыдущих выгрузок изменился. Повторите проверку имён или сохраните обе версии.");
    }

    private bool TryHold(CancellationToken token,out FileStream? receipt)
    {
        receipt=null;
        token.ThrowIfCancellationRequested();
        if (file==null) return true;
        if (snapshot==null) return !File.Exists(file);
        FileStream? reader=null;
        try
        {
            reader=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
            if (reader.Length>Limit*320 || !ExportFiles.Digest(reader,token).SequenceEqual(snapshot)) return false;
            receipt=reader;
            reader=null;
            return true;
        }
        catch (Exception ex) when (Unavailable(ex)) { return false; }
        finally { reader?.Dispose(); }
    }

    internal string[]? Expected(string id,string path,int count) =>
        entries.TryGetValue(id,out var data) && data.Length==3+count && data[2]==Key(Path.GetFullPath(path))
            ? data.Skip(3).ToArray() : null;

    internal void Remember(string id,string path,int number,byte[][] hashes)
    {
        string name=Key(Path.GetFullPath(path));
        if (entries.TryGetValue(id,out var old)) owners.Remove(old[2]);
        if (owners.TryGetValue(name,out var previous)) entries.Remove(previous);
        if (entries.Count>=Limit && !entries.ContainsKey(id))
        {
            var evicted=entries.First();
            owners.Remove(evicted.Value[2]);
            entries.Remove(evicted.Key);
        }
        owners[name]=id;
        entries[id]=new[]{id,number.ToString(CultureInfo.InvariantCulture),name}
            .Concat(hashes.Select(Hex)).ToArray();
        changed.Add(id);
        written.Add(name);
    }

    // Merge only the assignments made in this window. A second window may
    // have saved unrelated receipts, or claimed the same name in the meantime.
    private IEnumerable<string> Merge(Dictionary<string,string[]> latest)
    {
        var contestedIds=new HashSet<string>(StringComparer.Ordinal);
        var contestedPaths=new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in original.Keys.Union(latest.Keys))
        {
            original.TryGetValue(id,out var before);
            latest.TryGetValue(id,out var now);
            if (before!=null && now!=null && before.SequenceEqual(now)) continue;
            contestedIds.Add(id);
            if (before!=null) contestedPaths.Add(before[2]);
            if (now!=null) contestedPaths.Add(now[2]);
        }
        var fresh=entries.Values.Where(r=>changed.Contains(r[0]) &&
            !contestedIds.Contains(r[0]) && !contestedPaths.Contains(r[2]));
        var kept=latest.Values.Where(r=>!changed.Contains(r[0]) && !written.Contains(r[2]));
        return fresh.Concat(kept).Take(Limit).Select(r=>string.Join(" ",r));
    }

    public void Dispose()
    {
        if (changed.Count==0 || file==null) return;
        string temp=file+"."+Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            PreferencesStore.RetryReplacement(attempt=>
            {
                using var writer=File.Open(file+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
                var latest=Read(file,out _);
                File.WriteAllLines(temp,Merge(latest),Encoding.ASCII);
                if (File.Exists(file)) File.Replace(temp,file,null);
                else File.Move(temp,file);
            });
            changed.Clear();
            written.Clear();
        }
        catch (Exception ex) when (Unavailable(ex)) { /* Future exports will keep both versions. */ }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) when (Unavailable(ex)) { }
        }
    }
}
