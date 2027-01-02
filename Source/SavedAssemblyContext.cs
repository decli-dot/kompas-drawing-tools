using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using static KompasDrawingTools.SupportModelArchive;

namespace KompasDrawingTools;

// Two strictly identified v23 records in private buffers only. Never rename a
// component, edit a library, or write to a path supplied by the model.
internal static class SavedAssemblyContext
{
    private static void Require(bool ok)
    {
        if (!ok) throw new InvalidDataException("Не удалось сверить контекст сборки.");
    }

    // Model data is untrusted. Resolve SharpZipLib only while reading the
    // private buffer, just as for NetworkLinks and the support archive.
    internal static byte[]? Localize(Stream source, string former, CancellationToken token)
    {
        AppDomain.CurrentDomain.AssemblyResolve += SupportArchive.Resolve;
        try { return LocalizeArchive(source, former, token); }
        finally { AppDomain.CurrentDomain.AssemblyResolve -= SupportArchive.Resolve; }
    }

    private static byte[] Section(List<Entry> entries, string name) =>
        entries.Single(e => e.FullName == name).Data;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static byte[]? LocalizeArchive(Stream source, string former, CancellationToken token)
    {
        long budget = 96 * Workload.MiB;
        var assembly = Read(source, ref budget, token);
        var parts = assembly.Where(e => (e.FullName.StartsWith(@"details\", StringComparison.Ordinal) ||
            e.FullName.StartsWith("details/", StringComparison.Ordinal)) &&
            e.FullName.EndsWith(".m3d", StringComparison.OrdinalIgnoreCase)).Take(33).ToArray();
        if (parts.Length == 0) return null;
        Require(former.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase) && parts.Length <= 32 &&
            BitConverter.ToUInt32(Section(assembly, "SysInfo"), 2) == 0x17000004);
        var keys = OwnerKeys(Section(assembly, "MetaProductInfo"), former);
        string relative = @".\" + Path.GetFileName(former);
        var old = Encoding.Unicode.GetBytes(former);
        var target = Encoding.Unicode.GetBytes(relative);
        bool changed = false;
        foreach (var part in parts)
        {
            token.ThrowIfCancellationRequested();
            using var data = new MemoryStream(part.Data, false);
            var nested = Read(data, ref budget, token);
            var records = nested.Single(e => e.FullName == "Contents");
            if (!RewriteRecords(Section(nested, "SysInfo"), ref records.Data, _ => true,
                (_, plain) => ChangeRecord(plain, old, target, keys, token), token, strict: true)) continue;
            part.Data = CheckedPack(nested, token);
            changed = true;
        }
        return changed ? CheckedPack(assembly, token) : null;
    }

    // A standalone temporary M3D loses its sibling layout folder. Only use the
    // layout already resolved in this session, never an installed namesake.
    internal static byte[]? LocalizeLayout(Stream input, string former, string oldLayout, string localLayout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        long budget = 32 * Workload.MiB;
        var model = Read(input, ref budget, token);
        Require(former.EndsWith(".m3d", StringComparison.OrdinalIgnoreCase) &&
            oldLayout.EndsWith(".lyt", StringComparison.OrdinalIgnoreCase));
        CheckOwner(Section(model, "MetaProductInfo"), former, layout: true);
        var prefix = former.Substring(0, former.LastIndexOf('\\') + 1);
        Require(oldLayout.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        var relative = oldLayout.Substring(prefix.Length);
        Require(relative.Length > 0 && localLayout.EndsWith("\\" + relative, StringComparison.OrdinalIgnoreCase));
        var contents = model.Single(s => s.FullName == "Contents");
        var old = Encoding.Unicode.GetBytes(oldLayout);
        var target = Encoding.Unicode.GetBytes(localLayout);
        var shortName = Encoding.Unicode.GetBytes(relative);
        bool changed = false;
        byte[]? Edit(int _, byte[] plain)
        {
            var offsets = FieldOffsets(plain, old, token);
            if (offsets.Count == 0) return null;
            // v23 specification descriptor: relative/absolute pair, then
            // two duplicate pairs. The same layout identifier follows all three.
            Require(!changed && offsets.Count == 5);
            int start = offsets[0] - shortName.Length - 4;
            int step = old.Length + 4;
            Require(start >= 0 && BitConverter.ToInt32(plain, start) == relative.Length &&
                offsets[0] + step + 4 <= offsets[1] && offsets[2] == offsets[1] + step &&
                offsets[3] == offsets[2] + step + 4 && offsets[4] == offsets[3] + step &&
                offsets[4] + step + 4 <= plain.Length);
            for (int n = 0; n < shortName.Length; n++)
                Require(plain[start + n + 4] == shortName[n]);
            int code = BitConverter.ToInt32(plain, offsets[0] + step);
            Require(code != 0 && code == BitConverter.ToInt32(plain, offsets[2] + step) &&
                code == BitConverter.ToInt32(plain, offsets[4] + step));
            changed = true;
            return ReplaceFields(plain, old, target, offsets);
        }
        return RewriteRecords(Section(model, "SysInfo"), ref contents.Data, _ => true, Edit, token, strict: true)
            ? CheckedPack(model, token) : null;
    }

    // An active embodiment can refer to the base embodiment. Both must
    // belong to this product, not to a child document with a similar name.
    internal static HashSet<Guid> OwnerKeys(byte[] metadata, string former) =>
        CheckOwner(metadata, former, layout: false);

    // Some v23 files with one embodiment retain a numeric base key. It
    // can confirm the owner of a layout but never a GUID-based self-link.
    private static bool NumericBaseKey(string? value)
    {
        if (value == null || value.Length > 23) return false;
        var terms = value.Split('-');
        static bool Number(string text) =>
            text.Length is > 0 and <= 10 && text[0] != '0' && text.All(c => c >= '0' && c <= '9') &&
            uint.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _);
        return terms.Length == 3 && terms[2] == "0" && Number(terms[0]) && Number(terms[1]);
    }

    private static HashSet<Guid> CheckOwner(byte[] metadata, string former, bool layout)
    {
        using var input = new MemoryStream(metadata, false);
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 8 * Workload.MiB
        });
        var product = XDocument.Load(reader).Root!.Elements("product").Single();
        var doc = product.Elements("document").Single();
        var path = doc.Elements("property").Single(p => (string?)p.Attribute("id") == "fullFileName");
        Require(former.StartsWith(@"\\", StringComparison.Ordinal) &&
            (former.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase) || former.EndsWith(".m3d", StringComparison.OrdinalIgnoreCase)) &&
            string.Equals(former, (string?)path.Attribute("value"), StringComparison.Ordinal));
        var keys = new HashSet<Guid>();
        var current = (string?)doc.Attribute("curEmbKey");
        var entries = product.Elements("infObject").Where(e => (string?)e.Attribute("type") == "embodiment");
        if (layout && NumericBaseKey(current))
        {
            Require(entries.Count() == 1 && (string?)entries.Single().Attribute("id") == current);
            return keys;
        }
        foreach (var entry in entries)
            Require(Guid.TryParseExact((string?)entry.Attribute("id"), "D", out var id) && id != Guid.Empty && keys.Add(id));
        Require(Guid.TryParseExact(current, "D", out var active) && keys.Contains(active));
        return keys;
    }

    // Length-prefixed UTF-16 path followed by the owning embodiment GUID.
    // A simple text match or a history entry is never sufficient.
    internal static byte[]? ChangeRecord(byte[] plain, byte[] old, byte[] target, HashSet<Guid> keys, CancellationToken token)
    {
        Require(target.Length >= 6 && old.Length > target.Length && old.Length <= 8192 &&
            target.Length % 2 == 0 && old.Length % 2 == 0);
        var matches = FieldOffsets(plain, old, token);
        if (matches.Count == 0) return null;
        foreach (int at in matches)
        {
            int tail = at + 4 + old.Length;
            Require(at >= 4 && tail + 76 <= plain.Length && BitConverter.ToInt32(plain, at - 4) == 1 &&
                BitConverter.ToInt32(plain, tail) == 36 &&
                Guid.TryParseExact(Encoding.Unicode.GetString(plain, tail + 4, 72), "D", out var id) && keys.Contains(id));
        }
        return ReplaceFields(plain, old, target, matches);
    }

    private static List<int> FieldOffsets(byte[] plain, byte[] old, CancellationToken token)
    {
        Require(old.Length >= 6 && old.Length <= 8192);
        var matches = new List<int>();
        for (int i = 0; i <= plain.Length - old.Length; i++)
        {
            if ((i & 65535) == 0) token.ThrowIfCancellationRequested();
            if (plain[i] != old[0] || plain[i + 1] != old[1] || plain[i + 2] != old[2]) continue;
            int n = 3;
            while (n < old.Length && plain[i + n] == old[n]) n++;
            if (n != old.Length) continue;
            int tail = i + n;
            Require(i >= 4 && BitConverter.ToInt32(plain, i - 4) == n / 2);
            Require(matches.Count < 4096);
            matches.Add(i - 4);
            i = tail - 1;
        }
        return matches;
    }

    private static byte[] ReplaceFields(byte[] plain, byte[] old, byte[] target, List<int> matches)
    {
        byte[] Replace(byte[] input, byte[] from, byte[] to)
        {
            int pos = 0, offset = 0;
            using var output = new MemoryStream(input.Length + Math.Max(0, to.Length - from.Length) * matches.Count);
            foreach (var index in matches)
            {
                int at = index + offset;
                Require(at >= pos && BitConverter.ToInt32(input, at) == from.Length / 2);
                for (int k = 0; k < from.Length; k++) Require(input[at + 4 + k] == from[k]);
                output.Write(input, pos, at - pos);
                output.Write(BitConverter.GetBytes(to.Length / 2), 0, 4);
                output.Write(to, 0, to.Length);
                pos = at + 4 + from.Length;
                offset += from.Length - old.Length;
            }
            output.Write(input, pos, input.Length - pos);
            return output.ToArray();
        }
        var result = Replace(plain, old, target);
        Require(Replace(result, target, old).SequenceEqual(plain));
        return result;
    }

    private static byte[] CheckedPack(List<Entry> entries, CancellationToken token)
    {
        byte[] bytes = Pack(entries, token, preserveNames: true);
        using var input = new MemoryStream(bytes, false);
        long budget = 96 * Workload.MiB;
        var check = Read(input, ref budget, token);
        Require(entries.Count == check.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            Require(entries[i].FullName == check[i].FullName && entries[i].Data.SequenceEqual(check[i].Data));
        }
        return bytes;
    }
}
