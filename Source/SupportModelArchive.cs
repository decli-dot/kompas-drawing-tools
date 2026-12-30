using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using ICSharpCode.SharpZipLib.Checksum;
using ICSharpCode.SharpZipLib.Zip;
using ICSharpCode.SharpZipLib.Zip.Compression;

namespace KompasDrawingTools;

// Native local components can have names such as "details/>Деталь ...m3d".
// They are internal ZIP keys, never Windows paths. Do not extract them.
internal static class SupportModelArchive
{
    internal sealed class Entry
    {
        internal readonly string FullName;
        internal byte[] Data;
        internal readonly bool Stored;
        internal Entry(string name, byte[] data, bool stored) =>
            (FullName, Data, Stored) = (name, data, stored);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static byte[]? Inflate(byte[] data, int offset, int length, ref int limit,
        CancellationToken token, int maxRecord = int.MaxValue)
    {
        var bytes = InflateFirst(data, offset, length, ref limit, token, maxRecord, out int consumed);
        return consumed == length ? bytes : null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static byte[]? InflateFirst(byte[] data, int offset, int length, ref int limit,
        CancellationToken token, int maxRecord, out int consumed)
    {
        consumed = 0;
        var decoder = new Inflater();
        decoder.SetInput(data, offset, length);
        using var result = new MemoryStream();
        byte[] buffer = new byte[8192];
        try
        {
            while (!decoder.IsFinished)
            {
                token.ThrowIfCancellationRequested();
                int n = decoder.Inflate(buffer);
                if (n == 0) break;
                if ((limit -= n) < 0 || result.Length + n > maxRecord)
                    throw new UserInputException("Слишком большой раздел модели.");
                result.Write(buffer, 0, n);
            }
        }
        catch (ICSharpCode.SharpZipLib.SharpZipBaseException) { return null; }
        if (!decoder.IsFinished || decoder.TotalIn <= 0 || decoder.TotalIn > length) return null;
        consumed = (int)decoder.TotalIn;
        return result.ToArray();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static List<Entry> Read(Stream input, ref long remaining, CancellationToken token,
        bool referencesOnly = false)
    {
        var items = new List<Entry>();
        using var zip = new ZipFile(input) { IsStreamOwner = false };
        if (zip.Count > (referencesOnly ? 2048 : 512)) throw new UserInputException("Слишком много внутренних разделов модели.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ZipEntry item in zip)
        {
            token.ThrowIfCancellationRequested();
            if (referencesOnly)
            {
                int max = item.Name switch { "Contents" => 96, "SysInfo" => 4, "MetaProductInfo" => 24, _ => 0 };
                if (max == 0) continue;
                if (item.Size > max * Workload.MiB || item.CompressedSize > max * Workload.MiB)
                    throw new InvalidDataException();
            }
            if (item.Size < 0 || (remaining -= item.Size) < 0 || !names.Add(item.Name) || item.IsCrypted)
                throw new UserInputException("Не удалось проверить внутренние разделы модели.");
            var bytes = new byte[checked((int)item.Size)];
            using var source = zip.GetInputStream(item);
            int total = 0;
            while (total < bytes.Length)
            {
                token.ThrowIfCancellationRequested();
                int read = source.Read(bytes, total, Math.Min(65536, bytes.Length - total));
                if (read <= 0) throw new InvalidDataException();
                total += read;
            }
            var crc = new Crc32();
            crc.Update(bytes);
            if (source.ReadByte() >= 0 || crc.Value != item.Crc) throw new InvalidDataException();
            items.Add(new Entry(item.Name, bytes, item.CompressionMethod == CompressionMethod.Stored));
        }
        if (!names.Contains("Contents") || !names.Contains(referencesOnly ? "SysInfo" : "MetaProductInfo"))
            throw new UserInputException("Не удалось проверить внутренний формат модели.");
        return items;
    }
}
