using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using ICSharpCode.SharpZipLib.Zip.Compression;
using Model = KompasDrawingTools.SupportPrivacy.Model;

namespace KompasDrawingTools;

// KOMPAS v23 keeps old labels of projected edges, specification rows and
// copy operations even after their owning object is renamed. Only handle
// length-prefixed strings in verified KF records on the private copy.
// Keep the record numbers, object IDs and uncompressed offsets unchanged.
internal static class SupportLabels
{
    internal static void Transform(Model model, SupportAudit? audit, CancellationToken token)
    {
        if (audit == null && model.Labels.Count == 0) return;
        AppDomain.CurrentDomain.AssemblyResolve += SupportArchive.Resolve;
        try { Rewrite(model, audit, token); }
        finally { AppDomain.CurrentDomain.AssemblyResolve -= SupportArchive.Resolve; }
    }

    private static UserInputException Invalid() => new("Не удалось подтвердить формат истории модели. Передача остановлена.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Rewrite(Model file, SupportAudit? audit, CancellationToken token)
    {
        string path = audit == null ? file.Seed : file.Output;
        byte[] output;
        using (var input = File.OpenRead(path))
        {
            long limit = 256_000_000;
            var archive = SupportModelArchive.Read(input, ref limit, token);
            var info = archive.Single(e => e.FullName == "SysInfo").Data;
            var data = archive.Single(e => e.FullName == "Contents").Data;
            var metadata = Metadata(archive.Single(e => e.FullName == "MetaProductInfo").Data, file, audit);
            byte[]? preview = archive.FirstOrDefault(e => e.FullName == "Preview")?.Data;
            int captions = preview == null ? 0 : audit == null
                ? Restore(preview, file.Labels.Where(e => (int)e.Attribute("page")! == -2))
                : Mask(preview, -2, file, audit, new Dictionary<string,string>(StringComparer.Ordinal));
            bool embedded = Embedded(archive, file, audit == null, ref limit, token);
            if (!RewriteRecords(info, ref data, file, audit, token) && metadata == null && captions == 0 && !embedded) return;
            archive.Single(e => e.FullName == "Contents").Data = data;
            if (metadata != null) archive.Single(e => e.FullName == "MetaProductInfo").Data = metadata;
            output = Pack(archive, token);
        }
        File.WriteAllBytes(path, output);
    }

    private static bool Embedded(IReadOnlyList<SupportModelArchive.Entry> archive, Model file, bool restore,
        ref long limit, CancellationToken token)
    {
        bool changed = false;
        int count = 0;
        foreach (var entry in archive.Where(e => SupportModels.IsModel(e.FullName)))
        {
            using var stream = new MemoryStream(entry.Data, false);
            var contents = SupportModelArchive.Read(stream, ref limit, token);
            var meta = contents.Single(e => e.FullName == "MetaProductInfo");
            using var input = new MemoryStream(meta.Data, false);
            var xml = XDocument.Load(input, LoadOptions.PreserveWhitespace);
            bool edit = false;
            foreach (var version in xml.Descendants("infObject").Where(e => (string?)e.Attribute("type") == "embodiment"))
            {
                var title = version.Elements("property").SingleOrDefault(p => (string?)p.Attribute("id") == "name")?.Attribute("value");
                var number = version.Elements("property").SingleOrDefault(p => (string?)p.Attribute("id") == "marking")?
                    .Elements("property").SingleOrDefault(p => (string?)p.Attribute("id") == "base")?.Attribute("value");
                if (title == null || number == null) continue;
                var matches = file.Locals.Where(m => restore ? m.Label == title.Value && m.Alias == number.Value :
                    m.Title == title.Value && m.Code == number.Value).ToArray();
                if (matches.Length != 1) continue;
                var local = matches[0];
                if (restore && !file.Labels.Any(e => (int)e.Attribute("page")! == -3 &&
                    (string?)e.Attribute("safe") == local.Alias)) continue;
                if (!restore)
                    file.Labels.Add(new XElement("label", new XAttribute("page", -3), new XAttribute("safe", local.Alias)));
                title.Value = restore ? local.Title : local.Label;
                number.Value = restore ? local.Code : local.Alias;
                edit = true;
                count++;
            }
            if (!edit) continue;
            meta.Data = Encode(xml);
            entry.Data = Pack(contents, token);
            changed = true;
        }
        if (restore && count != file.Labels.Count(e => (int)e.Attribute("page")! == -3)) throw Invalid();
        return changed;
    }

    private static byte[] Encode(XDocument xml) =>
        Encoding.BigEndianUnicode.GetBytes("\uFEFF" + xml.Declaration + xml.ToString(SaveOptions.DisableFormatting));

    private static byte[] Pack(IReadOnlyList<SupportModelArchive.Entry> items, CancellationToken token)
    {
        using var output = new MemoryStream();
        using var zip = new ICSharpCode.SharpZipLib.Zip.ZipOutputStream(output)
            { IsStreamOwner = false, UseZip64 = ICSharpCode.SharpZipLib.Zip.UseZip64.Off };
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

    private static byte[]? Metadata(byte[] data, Model file, SupportAudit? audit)
    {
        using var stream = new MemoryStream(data, false);
        var xml = XDocument.Load(stream, LoadOptions.PreserveWhitespace);
        int changed = 0;
        var saved = file.Labels.Where(x => (int)x.Attribute("page")! == -1).ToArray();
        foreach (var node in xml.Descendants().Where(e => e.Name == "infObject" || e.Name == "groupInfObject"))
        {
            string kind = (string?)node.Attribute("type") ?? "";
            string key = (string?)node.Attribute("id") ?? "";
            if (key.Length == 0) continue;
            foreach (var property in node.Elements("property"))
            {
                string id = (string?)property.Attribute("id") ?? "";
                // A suppressed occurrence of another execution has no live
                // IPart7 in the active tree. Its cached title can still be
                // the original assembly override.
                bool cache = node.Name == "groupInfObject" || kind == "component";
                if (id == "name" && node.Elements("property").Any(p =>
                    (string?)p.Attribute("id") == "format" && (string?)p.Attribute("value") == "БЧ")) continue;
                bool unmarked = kind == "body" && !node.Elements("property").Any(p =>
                    (string?)p.Attribute("id") == "format" && (string?)p.Attribute("value") == "БЧ");
                if (id != "comment" && !(id == "name" && (cache || unmarked)) && !(id == "marking" && cache)) continue;
                var field = id == "marking" ? property.Elements("property").FirstOrDefault(p =>
                    (string?)p.Attribute("id") == "base") : property;
                var attr = field?.Attribute("value");
                if (attr == null || attr.Value.Length == 0) continue;
                if (audit == null)
                {
                    var entry = saved.SingleOrDefault(e => (string?)e.Attribute("owner") == key && (string?)e.Attribute("id") == id);
                    if (entry == null) continue;
                    if (attr.Value != (string?)entry.Attribute("safe")) throw Invalid();
                    attr.Value = (string)entry.Attribute("original")!;
                }
                else
                {
                    if (!audit.Sensitive(attr.Value, false)) continue;
                    string safe = file.Alias + "-S" + changed.ToString("0000");
                    file.Labels.Add(new XElement("label", new XAttribute("page", -1), new XAttribute("owner", key),
                        new XAttribute("id", id), new XAttribute("original", attr.Value), new XAttribute("safe", safe)));
                    attr.Value = safe;
                }
                changed++;
            }
        }
        if (audit == null && changed != saved.Length) throw Invalid();
        if (changed == 0) return null;
        return Encode(xml);
    }

    private static bool RewriteRecords(byte[] info, ref byte[] data, Model file, SupportAudit? audit, CancellationToken token)
    {
        if (info.Length < 38 || data.Length < 2 || info[0] != 'K' || info[1] != 'F' ||
            data[0] != 'K' || data[1] != 'F' || BitConverter.ToUInt32(info, 2) != 0x17000004 ||
            BitConverter.ToUInt16(info, 14) != 4096 || BitConverter.ToInt32(info, 24) != data.Length - 2)
            throw Invalid();
        long pages = BitConverter.ToInt64(info, 6);
        if (pages < 1 || pages > (info.Length - 28) / 10) throw Invalid();
        int pos = 2, limit = 256_000_000, changed = 0;
        var labels = file.Labels.Where(e => (int)e.Attribute("page")! >= 0).ToLookup(e => (int)e.Attribute("page")!);
        var aliases = new Dictionary<string,string>(StringComparer.Ordinal);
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
            if ((audit != null || labels.Contains(start)) && length > 6 && data[pos] == 0x78 &&
                (0x7800 + data[pos + 1]) % 31 == 0)
            {
                var plain = Inflate(data, pos, length, ref limit);
                if (plain != null)
                {
                    int count = audit == null ? Restore(plain, labels[start]) : Mask(plain, start, file, audit, aliases);
                    if (count > 0)
                    {
                        changed += count;
                        replacement = Compress(plain, page - start);
                        int check = plain.Length;
                        var back = Inflate(replacement, 0, replacement.Length, ref check);
                        if (back == null || !back.SequenceEqual(plain)) throw Invalid();
                    }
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
        if (pos != data.Length || audit == null && changed != labels.Sum(g => g.Count())) throw Invalid();
        if (changed == 0) return false;
        data = target.ToArray();
        BitConverter.GetBytes(data.Length - 2).CopyTo(info, 24);
        return true;
    }

    private static byte[]? Inflate(byte[] data, int offset, int length, ref int limit)
    {
        var decoder = new Inflater();
        decoder.SetInput(data, offset, length);
        using var result = new MemoryStream();
        byte[] buffer = new byte[8192];
        try
        {
            while (!decoder.IsFinished)
            {
                int n = decoder.Inflate(buffer);
                if (n == 0) break;
                if ((limit -= n) < 0) throw Invalid();
                result.Write(buffer, 0, n);
            }
        }
        catch (ICSharpCode.SharpZipLib.SharpZipBaseException) { return null; }
        return decoder.IsFinished && decoder.TotalIn == length ? result.ToArray() : null;
    }

    private static byte[] Compress(byte[] value, int pages)
    {
        // Each original record has its own page range. Do not renumber pages.
        foreach (int level in new[] { 9, 6, 5, 4, 3, 2, 1 })
        {
            var candidate = Deflate(value, level);
            if (candidate.Length > (pages - 1) * 4096 && candidate.Length <= pages * 4096) return candidate;
        }
        throw new UserInputException("Не удалось сохранить страницы истории модели (" + pages + ").");
    }

    private static byte[] Deflate(byte[] value, int level)
    {
        using var output = new MemoryStream();
        var encoder = new Deflater(level);
        encoder.SetInput(value);
        encoder.Finish();
        byte[] buffer = new byte[8192];
        while (!encoder.IsFinished)
        {
            int n = encoder.Deflate(buffer);
            if (n == 0) throw Invalid();
            output.Write(buffer, 0, n);
        }
        return output.ToArray();
    }

    private static int Mask(byte[] block, int page, Model model, SupportAudit audit, Dictionary<string,string> aliases)
    {
        int before = model.Labels.Count;
        for (int i = 4; i + 5 < block.Length; i++)
        {
            if (block[i-1] != 0 || block[i-2] != 0 || block[i+1] is not (0 or 4) || block[i+1] == 0 && block[i] < 32) continue;
            int length = BitConverter.ToUInt16(block, i - 4);
            bool padded = length == 0 && i >= 12 && BitConverter.ToInt64(block, i - 12) == 0;
            if (padded)
            {
                while (length < 300 && i + length * 2 + 1 < block.Length && BitConverter.ToUInt16(block, i + length * 2) != 0) length++;
                if (length < 5 || i + length * 2 > block.Length - 8 || BitConverter.ToInt64(block, i + length * 2) != 0) continue;
            }
            if (length < 3 || length > 1024 || length * 2 > block.Length - i) continue;
            int end = i + length * 2;
            bool text = true;
            for (int j = i; j < end; j += 2)
                if ((block[j+1] != 0 && block[j+1] != 4 && block[j+1] != 0x20) ||
                    block[j+1] == 0 && block[j] < 32 && block[j] != 1) { text = false; break; }
            if (!text) continue;
            string value = Encoding.Unicode.GetString(block, i, length * 2);
            int left = Math.Max(i % 2, i - 96);
            string context = Encoding.Unicode.GetString(block, left, Math.Min(block.Length, end + 96) - left);
            if (value.Contains("\u0001")) value = value.Split('\u0001')[0];
            if (value.Contains("$|")) value = value.Substring(0, value.IndexOf("$|", StringComparison.Ordinal));
            if (value.Length < 3 || !audit.Sensitive(value, true) || !audit.Sensitive(context, true)) continue;
            // No formulas, parameter bindings, live file names or library commands.
            if (value.Contains("<") || value.Contains(">") || value.Contains("|SM_") ||
                value.Contains("KOMPAS-3D") || value.StartsWith("ATTR_", StringComparison.Ordinal)) continue;
            if (!aliases.TryGetValue(value, out var alias))
            {
                alias = "K" + (aliases.Count + 1).ToString("X");
                if (alias.Length > value.Length) throw Invalid();
                aliases.Add(value, alias = alias.PadRight(value.Length, '_'));
            }
            model.Labels.Add(new XElement("label", new XAttribute("page", page), new XAttribute("offset", i), new XAttribute("width", padded ? 0 : length),
                new XAttribute("safe", alias), new XAttribute("original", value)));
            Encoding.Unicode.GetBytes(alias).CopyTo(block, i);
            i = end - 1;
        }
        if (page >= 0) MaskCaptions(block, page, model, audit, aliases);
        return model.Labels.Count - before;
    }

    private static readonly Encoding Legacy = Encoding.GetEncoding(1251);
    private static readonly byte[] Designation = Encoding.Unicode.GetBytes(" designation=\"");

    // Fixed-width fields in cached PLib component records exist in both
    // Windows-1251 and UTF-16. Require zero padding on both sides.
    private static void MaskCaptions(byte[] block, int page, Model file, SupportAudit audit, Dictionary<string,string> aliases)
    {
        for (int i = 12; i + 9 < block.Length; i++)
        {
            bool xml = block[i] == ' ' && i + Designation.Length < block.Length && block[i + 1] == 0 &&
                !Designation.Where((b, j) => block[i + j] != b).Any();
            if (xml) i += Designation.Length;
            if (i + 8 >= block.Length || !xml && block[i] < 32) continue;
            if (!xml && (block[i - 1] != 0 || block[i + 1] < 32 ||
                BitConverter.ToInt64(block, i - 8) != 0)) continue;
            int end = i;
            int step = xml ? 2 : 1;
            while (end < block.Length - 1 && end - i < 600 && (xml ? block[end] != '"' || block[end + 1] != 0 :
                block[end] >= 32 && block[end] != 127)) end += step;
            if (end - i < 4 || end > block.Length - 8 || (xml ?
                block[end] != '"' || block[end + 1] != 0 : BitConverter.ToInt64(block, end) != 0)) continue;
            var encoding = xml ? Encoding.Unicode : Legacy;
            string value = encoding.GetString(block, i, end - i);
            if (!audit.Sensitive(value, true) || value.Any(c => char.IsControl(c) || c == '<' || c == '>')) continue;
            if (!aliases.TryGetValue(value, out var alias))
            {
                alias = "K" + (aliases.Count + 1).ToString("X");
                if (alias.Length > value.Length) throw Invalid();
                aliases.Add(value, alias = alias.PadRight(value.Length, '_'));
            }
            file.Labels.Add(new XElement("label", new XAttribute("page", page), new XAttribute("offset", i),
                new XAttribute("width", xml ? -2 : -1), new XAttribute("safe", alias), new XAttribute("original", value)));
            encoding.GetBytes(alias).CopyTo(block, i);
            i = end - 1;
        }
    }

    private static int Restore(byte[] block, IEnumerable<XElement> entries)
    {
        int count = 0;
        foreach (var e in entries)
        {
            int at = (int)e.Attribute("offset")!;
            string old = (string)e.Attribute("original")!, safe = (string)e.Attribute("safe")!;
            int width = (int)e.Attribute("width")!;
            var encoding = width == -1 ? Legacy : Encoding.Unicode;
            int bytes = encoding.GetByteCount(safe);
            if (old.Length != safe.Length || old.Length < 3 || old.Length > 1024 ||
                at < 4 || at > block.Length - bytes || width >= 0 && BitConverter.ToInt32(block, at - 4) != width ||
                !safe.StartsWith("K", StringComparison.Ordinal) || encoding.GetString(block, at, bytes) != safe)
                throw Invalid();
            encoding.GetBytes(old).CopyTo(block, at);
            count++;
        }
        return count;
    }
}
