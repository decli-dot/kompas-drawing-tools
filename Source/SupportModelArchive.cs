using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using ICSharpCode.SharpZipLib.Checksum;
using ICSharpCode.SharpZipLib.Zip;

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
    internal static List<Entry> Read(Stream input, ref long remaining, CancellationToken token)
    {
        var items = new List<Entry>();
        using var zip = new ZipFile(input) { IsStreamOwner = false };
        if (zip.Count > 512) throw new UserInputException("Слишком много внутренних разделов модели.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ZipEntry item in zip)
        {
            token.ThrowIfCancellationRequested();
            if (item.Size < 0 || (remaining -= item.Size) < 0 || !names.Add(item.Name) || item.IsCrypted)
                throw new UserInputException("Не удалось проверить внутренние разделы модели.");
            var bytes = new byte[checked((int)item.Size)];
            using var source = zip.GetInputStream(item);
            int total = 0;
            while (total < bytes.Length)
            {
                int read = source.Read(bytes, total, bytes.Length - total);
                if (read <= 0) throw new InvalidDataException();
                total += read;
            }
            var crc = new Crc32();
            crc.Update(bytes);
            if (source.ReadByte() >= 0 || crc.Value != item.Crc) throw new InvalidDataException();
            items.Add(new Entry(item.Name, bytes, item.CompressionMethod == CompressionMethod.Stored));
        }
        if (!names.Contains("Contents") || !names.Contains("MetaProductInfo"))
            throw new UserInputException("Не удалось проверить внутренний формат модели.");
        return items;
    }
}
