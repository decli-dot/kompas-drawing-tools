using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    internal static byte[] Pack(IReadOnlyList<Entry> items, CancellationToken token, bool preserveNames = false)
    {
        using var output = new MemoryStream();
        using var zip = new ICSharpCode.SharpZipLib.Zip.ZipOutputStream(output)
            { IsStreamOwner = false, UseZip64 = ICSharpCode.SharpZipLib.Zip.UseZip64.Off };
        // Internal keys are never extracted. Keep the exact original separator
        // and spelling when a temporary model must compare byte for byte.
        if (preserveNames) zip.NameTransform = null;
        zip.SetLevel(6);
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            var entry = new ICSharpCode.SharpZipLib.Zip.ZipEntry(item.FullName) { Size = item.Data.Length };
            if (item.Stored || item.FullName is "SysInfo" or "Contents")
                entry.CompressionMethod = ICSharpCode.SharpZipLib.Zip.CompressionMethod.Stored;
            zip.PutNextEntry(entry);
            zip.Write(item.Data, 0, item.Data.Length);
            zip.CloseEntry();
        }
        zip.Finish();
        return output.ToArray();
    }

    private static UserInputException Invalid() => new("Не удалось подтвердить формат истории модели. Передача остановлена.");

    // Only replace complete KF records. The page range and all untouched records
    // stay unchanged. Read each compressed replacement back before accepting it.
    internal static bool RewriteRecords(byte[] info, ref byte[] data, Func<int, bool> inspect,
        Func<int, byte[], byte[]?> transform, CancellationToken token, bool strict = false)
    {
        if (info.Length < 38 || data.Length < 2 || info[0] != 'K' || info[1] != 'F' ||
            data[0] != 'K' || data[1] != 'F' || BitConverter.ToUInt32(info, 2) != 0x17000004 ||
            BitConverter.ToUInt16(info, 14) != 4096 || BitConverter.ToInt32(info, 24) != data.Length - 2)
            throw Invalid();
        long pages = BitConverter.ToInt64(info, 6);
        if (pages < 1 || pages > (info.Length - 28) / 10) throw Invalid();
        int pos = 2, limit = strict ? 48 * 1024 * 1024 : 256_000_000;
        bool changed = false;
        using var target = new MemoryStream();
        target.Write(data, 0, 2);
        for (int page = 0; page < pages;)
        {
            token.ThrowIfCancellationRequested();
            int start = page, length = 0;
            do
            {
                int row = 28 + 10 * page;
                int size = BitConverter.ToUInt16(info, row + 8);
                if (BitConverter.ToInt64(info, row) != pos + length - 2 || size > 4096 ||
                    size > data.Length - pos - length) throw Invalid();
                length += size;
                page++;
                if (size != 4096) break;
            } while (page < pages);
            byte[]? replacement = null;
            if (inspect(start) && length > 6 && data[pos] == 0x78 &&
                (0x7800 + data[pos + 1]) % 31 == 0)
            {
                var plain = Inflate(data, pos, length, ref limit, token, strict ? 16 * 1024 * 1024 : int.MaxValue);
                if (plain == null && strict) throw Invalid();
                if (plain != null && transform(start, plain) is { } edited)
                {
                    changed = true;
                    replacement = Compress(edited, page - start, token, strict);
                    int check = edited.Length;
                    var back = Inflate(replacement, 0, replacement.Length, ref check, token);
                    if (back == null || !back.SequenceEqual(edited)) throw Invalid();
                }
            }
            int total = replacement?.Length ?? length;
            if (total > (page - start) * 4096 || total <= (page - start - 1) * 4096 && replacement != null)
                throw Invalid();
            for (int j = start; j < page; j++)
            {
                int row = 28 + j * 10, offset = (j - start) * 4096;
                BitConverter.GetBytes(target.Length + offset - 2).CopyTo(info, row);
                BitConverter.GetBytes((ushort)Math.Min(4096, total - offset)).CopyTo(info, row + 8);
            }
            target.Write(replacement ?? data, replacement == null ? pos : 0, total);
            pos += length;
        }
        if (pos != data.Length) throw Invalid();
        if (!changed) return false;
        data = target.ToArray();
        BitConverter.GetBytes(data.Length - 2).CopyTo(info, 24);
        return true;
    }

    private static byte[] Compress(byte[] value, int pages, CancellationToken token, bool strict)
    {
        // Each original record has its own page range. Do not renumber pages.
        int minimum = (pages - 1) * 4096 + 1;
        int maximum = pages * 4096 - (strict ? 1 : 0);
        foreach (int level in strict ? new[] { 6, 9, 5, 4, 3, 2, 1 } : new[] { 9, 6, 5, 4, 3, 2, 1 })
        {
            token.ThrowIfCancellationRequested();
            var candidate = Deflate(value, level);
            if (candidate.Length >= minimum && candidate.Length <= maximum) return candidate;
            if (!strict || candidate.Length >= minimum || level != 6) continue;
            // With shorter paths a highly compressible record can lose its last
            // page. Keep a small prefix in a standard stored block if needed.
            int prefix = 0;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                prefix += minimum + 2047 - candidate.Length;
                if (prefix <= 0 || prefix > 32768 || prefix >= value.Length) break;
                token.ThrowIfCancellationRequested();
                candidate = Deflate(value, level, prefix);
                if (candidate.Length >= minimum && candidate.Length <= maximum) return candidate;
            }
        }
        throw new UserInputException("Не удалось сохранить страницы истории модели (" + pages + ").");
    }

    private static byte[] Deflate(byte[] value, int level, int prefix = 0)
    {
        using var output = new MemoryStream();
        var encoder = new Deflater(prefix == 0 ? level : 0);
        byte[] buffer = new byte[8192];
        if (prefix != 0)
        {
            encoder.SetInput(value, 0, prefix);
            while (!encoder.IsNeedingInput)
            {
                int n = encoder.Deflate(buffer);
                if (n == 0 && !encoder.IsNeedingInput) throw Invalid();
                output.Write(buffer, 0, n);
            }
            encoder.SetLevel(level);
        }
        encoder.SetInput(value, prefix, value.Length - prefix);
        encoder.Finish();
        while (!encoder.IsFinished)
        {
            int n = encoder.Deflate(buffer);
            if (n == 0) throw Invalid();
            output.Write(buffer, 0, n);
        }
        return output.ToArray();
    }
}
