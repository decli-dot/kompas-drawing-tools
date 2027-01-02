using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;
using KompasDrawingTools;
using ICSharpCode.SharpZipLib.Zip.Compression;
using static KompasDrawingTools.SupportModelArchive;

internal static partial class Program
{
    private static void CheckSavedAssemblyContext(string folder)
    {
        string root = Directory.CreateDirectory(Path.Combine(folder, "isolated-model")).FullName + "\\";
        const string share = @"\\demo.invalid\Проект\", top = "Изделие.a3d", node = @"parts\Узел.a3d";
        const string part = @"parts\Деталь.m3d", local = @".\Узел.a3d", entry = @"details\>Вставка.m3d";
        var owner = Guid.NewGuid();
        var active = Guid.NewGuid();
        byte[] Name(string name) => Encoding.Unicode.GetBytes(name);
        byte[] Field(string value) => BitConverter.GetBytes(value.Length).Concat(Name(value)).ToArray();
        byte[] Link(string name, Guid id, int marker = 1) => BitConverter.GetBytes(marker)
            .Concat(Field(name)).Concat(Field(id.ToString("D"))).ToArray();
        byte[] Pair(string name) => new byte[] { 0x7f }.Concat(Link(name, owner))
            .Concat(Link(name, active)).Concat(new byte[] { 7, 8, 9 }).ToArray();
        byte[] Metadata(string path, Guid current) => Encoding.UTF8.GetBytes(
            $"<doc><product><infObject type=\"embodiment\" id=\"{owner}\"/>" +
            $"<infObject type=\"embodiment\" id=\"{active}\"/><document curEmbKey=\"{current}\">" +
            $"<property id=\"fullFileName\" value=\"{path}\"/></document></product></doc>");
        void Reject<T>(Action test) where T : Exception
        {
            try { test(); }
            catch (T) { return; }
            throw new InvalidOperationException("Expected " + typeof(T).Name + " in saved model checks.");
        }
        var old = share + node;
        var keys = SavedAssemblyContext.OwnerKeys(Metadata(old, active), old);
        Check(keys.SetEquals(new[] { owner, active }), "Only the owner's base and active embodiments");
        Reject<InvalidDataException>(() => SavedAssemblyContext.OwnerKeys(Metadata(old, Guid.NewGuid()), old));
        Reject<InvalidDataException>(() => SavedAssemblyContext.OwnerKeys(Metadata(share + top, active), old));
        Reject<XmlException>(() => SavedAssemblyContext.OwnerKeys(Encoding.UTF8.GetBytes("<!DOCTYPE a><a/>"), old));
        byte[]? ConvertRecord(byte[] data) => SavedAssemblyContext.ChangeRecord(data, Name(old), Name(local), keys, default);
        var plain = Pair(old);
        Check(ConvertRecord(plain)!.SequenceEqual(Pair(local)) && plain.SequenceEqual(Pair(old)),
            "Relocate only self-contexts on either byte alignment without changing the source or nearby fields");
        Check(ConvertRecord(Link(share + top, owner)) == null, "A link to another assembly is not a self-context");
        Reject<InvalidDataException>(() => ConvertRecord(Link(old, Guid.NewGuid())));
        Reject<InvalidDataException>(() => ConvertRecord(Link(old, owner, 2)));
        Reject<InvalidDataException>(() => ConvertRecord(Field(old)));
        Reject<InvalidDataException>(() => ConvertRecord(plain.Take(plain.Length - 4).ToArray()));
        Reject<InvalidDataException>(() => ConvertRecord(plain.Concat(Name(old)).ToArray()));

        var plate = new ComponentRow { Kind = ComponentKind.Body, FileName = node,
            SectionName = "Детали", Material = "Лист 2;Ст3", ModelThickness = 2, NoDrawing = true,
            Rectangle = true, Plate = PlateBlank.Parse("100 x 60 S=2"), PartPath = new[] { 1 } };
        bool Direct(ExportOptions options = ExportOptions.None) =>
            KompasAssembly.CanReadCopiedPlate(new ExportChoice(plate, false, true, options));
        Check(Direct() && !Direct(ExportOptions.Mark) && !Direct(ExportOptions.DebugFragment) &&
            !KompasAssembly.CanReadCopiedPlate(new ExportChoice(plate, true, false)),
            "Only plain DXF of a nested rectangular body may skip reopening the assembly");
        plate.AssemblyMachining = true;
        Check(!Direct(), "An assembly operation requires its own model check");
        plate.AssemblyMachining = false;
        plate.Rectangle = false;
        plate.ProfileKey = "outline";
        Check(plate.CanDxf && !Direct(), "A plate with holes must go through the regular export");
        plate.Rectangle = true;
        plate.ProfileKey = null;
        plate.PartPath = Array.Empty<int>();
        Check(!Direct(), "Do not substitute a subassembly for the root");

        // Minimal synthetic v23 containers. Names inside the archive are not filesystem paths.
        byte[] CompressRecord(byte[] bytes)
        {
            var encoder = new Deflater(6);
            encoder.SetInput(bytes);
            encoder.Finish();
            byte[] data = new byte[4095];
            int n = encoder.Deflate(data);
            Check(encoder.IsFinished, "One page fixture");
            return data.Take(n).ToArray();
        }
        byte[] Model(string path, byte[] block, byte[]? embedded = null, int version = 23)
        {
            byte[] info = new byte[38];
            info[0] = 75; info[1] = 70; info[2] = 4; info[5] = (byte)version; info[6] = 1; info[15] = 16;
            BitConverter.GetBytes(block.Length).CopyTo(info, 24);
            BitConverter.GetBytes((ushort)block.Length).CopyTo(info, 36);
            var items = new List<Entry>
            {
                new("SysInfo", info, true),
                new("Contents", new byte[] { 75, 70 }.Concat(block).ToArray(), true),
                new("MetaProductInfo", Metadata(path, active), false),
                new("Preview", new byte[] { 9, 8, 7 }, false)
            };
            if (embedded != null) items.Add(new Entry(entry, embedded, true));
            return Pack(items, default, preserveNames: true);
        }
        List<Entry> Unpack(byte[] bytes)
        {
            using var input = new MemoryStream(bytes);
            long limit = 65536;
            return SupportModelArchive.Read(input, ref limit, default);
        }
        var nested = Model("internal", CompressRecord(plain));
        var links = Field(share + part);
        var child = Model(old, links, nested);
        var assembly = Model(share + top, Field(old));
        var component = Model(share + part, new byte[2]);
        Directory.CreateDirectory(Path.GetDirectoryName(root + node)!);
        File.WriteAllBytes(root + top, assembly);
        File.WriteAllBytes(root + node, child);
        File.WriteAllText(root + "Деталь.m3d", "wrong");
        SavedAssemblyCopy? Prepare() => SavedAssemblyCopy.Prepare(root + top, default);
        foreach (string tail in new[] { @"..\a.m3d", @".\a.m3d", "bad.m3d:stream.m3d", @"\a.m3d",
            @"C:\a.m3d", @"x. \a.m3d", "a.cdw", "aux.m3d", @"com1\a.m3d", new string('A', 240) + ".m3d" })
            Check(SavedAssemblyCopy.LocalFile(root, share, share + tail) == null, "Reject non-project paths and devices");
        Check(SavedAssemblyCopy.LocalFile(root, share, @"\\demo.invalid\Проект2\a.m3d") == null &&
            Prepare() == null, "No search by basename, by prefix or on the former network share");
        File.WriteAllBytes(root + part, Model(share + "Деталь.m3d", new byte[2]));
        Check(Prepare() == null, "A matching name with the wrong former folder is ambiguous");
        File.WriteAllBytes(root + part, component);
        File.WriteAllBytes(root + node, Model(old, links, nested, 22));
        Check(Prepare() == null, "Never modify unknown storage versions");
        File.WriteAllBytes(root + node, Model(old, links, new byte[] { 1, 2, 3 }));
        Check(Prepare() == null, "Reject malformed embedded parts");
        File.WriteAllBytes(root + node, Model(old, links));
        Check(Prepare() == null, "History alone never calls for correction");
        File.WriteAllBytes(root + node, child);
        Reject<OperationCanceledException>(() => SavedAssemblyCopy.Prepare(root + top, new CancellationToken(true)));
        string shadow, sentinel;
        using (var copy = Prepare() ?? throw new Exception("Expected a localized model"))
        {
            string working = copy.Working(root + node);
            shadow = Path.GetDirectoryName(copy.Document)!;
            sentinel = Path.Combine(shadow, "other.txt");
            File.WriteAllText(sentinel, "other");
            Check(copy.Count == 1 && copy.Original(copy.Document) == root + top &&
                copy.Original(working) == root + node && !File.Exists(Path.Combine(shadow, "Деталь.m3d")) &&
                File.ReadAllBytes(copy.Document).SequenceEqual(assembly) &&
                File.ReadAllBytes(copy.Working(root + part)).SequenceEqual(component),
                "Mirror only the exact local tree and keep original model identities");
            Reject<InvalidDataException>(() => copy.Original(root + node));
            Reject<AssemblySourceException>(() => copy.Working(root + "Деталь.m3d"));
            Check(copy.HasStamp(root + node, File.GetLastWriteTimeUtc(root + node)) &&
                !copy.HasStamp(root + node, default) && !copy.HasStamp(working, File.GetLastWriteTimeUtc(working)),
                "Only reuse the check for an exact source and timestamp");
            Reject<IOException>(() => { using var f = File.OpenWrite(working); });
            var typed = new[] { (local, 32), (working, 16), (copy.Working(root + part), 11) };
            Check(copy.Confirmed(typed) && !copy.Confirmed(null) && !copy.Confirmed(typed.Skip(1).ToArray()) &&
                !copy.Confirmed(typed.Concat(new[] { (old, 32) }).ToArray()) &&
                !copy.Confirmed(typed.Concat(new[] { (share + part, 11) }).ToArray()) &&
                !copy.Confirmed(typed.Concat(new[] { (root + part, 11) }).ToArray()) &&
                !copy.Confirmed(typed.Concat(new[] { (local, 32) }).ToArray()) &&
                !copy.Confirmed(typed.Concat(new[] { ("other.a3d", 32) }).ToArray()) &&
                !copy.Confirmed(typed.Concat(new[] { ("unknown", 16) }).ToArray()),
                "Require typed self-contexts and a complete, isolated CAD model set");
            var updated = Unpack(File.ReadAllBytes(working));
            var before = Unpack(child);
            Check(updated.Select(e => e.FullName).SequenceEqual(before.Select(e => e.FullName)) &&
                updated.Where(e => e.FullName != entry).All(e => e.Data.SequenceEqual(before.Single(b => b.FullName == e.FullName).Data)),
                "Parent geometry, preview, metadata and entry names are untouched");
            byte[] contents = Unpack(updated.Single(e => e.FullName == entry).Data).Single(e => e.FullName == "Contents").Data;
            int budget = 65536;
            Check(Inflate(contents, 2, contents.Length - 2, ref budget, default)!.SequenceEqual(Pair(local)),
                "Read back the exact embedded records after repacking");
            copy.CheckSources(default, true);
            Reject<OperationCanceledException>(() => copy.CheckSources(new CancellationToken(true), false));
            var stamp = File.GetLastWriteTimeUtc(root + part);
            File.WriteAllBytes(root + part, new byte[component.Length]);
            File.SetLastWriteTimeUtc(root + part, stamp);
            Reject<AssemblySourceException>(() => copy.CheckSources(default, true));
            File.WriteAllBytes(root + part, component);
            File.SetLastWriteTimeUtc(root + part, stamp.AddSeconds(10));
            Reject<AssemblySourceException>(() => copy.CheckSources(default, false));
        }
        Check(File.ReadAllText(sentinel) == "other" && Directory.GetFiles(shadow, "*", SearchOption.AllDirectories).Length == 1 &&
            File.ReadAllBytes(root + top).SequenceEqual(assembly) && File.ReadAllBytes(root + node).SequenceEqual(child),
            "Delete only the private files, never original or unrelated documents");
        File.Delete(sentinel);
        KompasAssembly.AssemblyScratch.RetryCleanup();
        Check(!Directory.Exists(shadow), "Retire the temporary directory when it becomes empty");
        const string style = @"styles\local.lyt";
        var oldLayout = share + @"parts\" + style;
        var localLayout = Path.Combine(root, "parts", style);
        Directory.CreateDirectory(Path.GetDirectoryName(localLayout)!);
        File.WriteAllText(localLayout, "test style");
        byte[] StyleRecord(string path, int last = 73) => Field(style).Concat(Field(path))
            .Concat(BitConverter.GetBytes(73)).Concat(new byte[] { 8, 6, 2 })
            .Concat(Field(path)).Concat(Field(path)).Concat(BitConverter.GetBytes(73))
            .Concat(Field(path)).Concat(Field(path)).Concat(BitConverter.GetBytes(last)).ToArray();
        byte[] Part(byte[] body) => Model(share + part, CompressRecord(body));
        var initial = Part(StyleRecord(oldLayout));
        File.WriteAllBytes(root + part, initial);
        var standalone=NetworkLinks.Scan(new[]{root+part},false,default);
        var directLayout=SavedAssemblyCopy.SiblingLayout(root+part,standalone,new[]{(localLayout,5)},default);
        Check(directLayout?.Library==localLayout && File.ReadAllBytes(root+part).SequenceEqual(initial) &&
            !directLayout.Value.Data.SequenceEqual(initial),"Resolve the exact library beside an isolated part");
        Check(SavedAssemblyCopy.SiblingLayout(root+part,standalone,new[]{(oldLayout,5),(localLayout,5)},default)==null &&
            SavedAssemblyCopy.SiblingLayout(root+part,standalone,new[]{(localLayout,12)},default)==null &&
            SavedAssemblyCopy.SiblingLayout(root+part,standalone,new[]{(root+style,5)},default)==null &&
            SavedAssemblyCopy.SiblingLayout(root+node,standalone,new[]{(localLayout,5)},default)==null,
            "Do not redirect an unresolved, unrelated or same-name layout");
        Reject<OperationCanceledException>(()=>SavedAssemblyCopy.SiblingLayout(root+part,standalone,
            new[]{(localLayout,5)},new CancellationToken(true)));
        using (var nestedCopy = Prepare() ?? throw new Exception("Expected a model set with a layout"))
        {
            string work = nestedCopy.Working(root + part);
            string library = nestedCopy.Working(localLayout);
            var refs = NetworkLinks.Scan(new[] { work }, false, default);
            Check(nestedCopy.PartLayout(work, refs, new[] { (library, 12) }, default) == null &&
                nestedCopy.PartLayout(work, refs, new[] { (localLayout, 5) }, default) == null &&
                nestedCopy.PartLayout(work, refs, new[] { (oldLayout, 5) }, default) == null &&
                nestedCopy.PartLayout(work, refs, new[] { (library, 5), (oldLayout, 5) }, default) == null,
                "Reject the wrong provider, an outside library and a network address");
            var updated = nestedCopy.PartLayout(work, refs, new[] { (library, 5) }, default);
            Check(updated?.Library == library && File.ReadAllBytes(work).SequenceEqual(initial),
                "Only the secondary part buffer can use the verified local layout");
            var packed = Unpack(updated!.Value.Data).Single(e => e.FullName == "Contents").Data;
            int budget = 65536;
            Check(Inflate(packed, 2, packed.Length - 2, ref budget, default)!.SequenceEqual(StyleRecord(library)),
                "Keep the relative layout name, keys and all other records");
            // A numeric base ID can vouch for a layout on a single part,
            // but it can never authorize editing an assembly self-link.
            const string baseId = "1000000001-2200000002-0";
            byte[] BaseMetadata(string id, string current, string extra = "") => Encoding.UTF8.GetBytes(
                $"<doc><product><infObject type=\"embodiment\" id=\"{id}\"/>{extra}" +
                $"<document curEmbKey=\"{current}\"><property id=\"fullFileName\" value=\"{share + part}\"/>" +
                "</document></product></doc>");
            byte[] BaseLayout(byte[] metadata)
            {
                var source = Unpack(initial);
                source.Single(e => e.FullName == "MetaProductInfo").Data = metadata;
                using var stream = new MemoryStream(Pack(source, default, preserveNames: true), false);
                return SavedAssemblyContext.LocalizeLayout(stream, share + part, oldLayout, library, default)!;
            }
            var legacy = BaseMetadata(baseId, baseId);
            var edited = Unpack(BaseLayout(legacy));
            var body = edited.Single(e => e.FullName == "Contents").Data;
            budget = 65536;
            Check(edited.Single(e => e.FullName == "MetaProductInfo").Data.SequenceEqual(legacy) &&
                Inflate(body, 2, body.Length - 2, ref budget, default)!.SequenceEqual(StyleRecord(library)),
                "Confirm a unique numeric base key without changing the embodiment");
            Reject<InvalidDataException>(() => SavedAssemblyContext.OwnerKeys(legacy, share + part));
            Reject<InvalidDataException>(() => BaseLayout(BaseMetadata(baseId, "1-2-0")));
            Reject<InvalidDataException>(() => BaseLayout(BaseMetadata(baseId, baseId,
                $"<infObject type=\"embodiment\" id=\"{owner}\"/>")));
            foreach (string bad in new[] { "0-1-0", "10-0-0", "01-10-0", "10-10-1", "1-1-0-0",
                "1-4294967296-0", "1--0", "+1-1-0", "1-1-0 ", "1-x-0" })
                Reject<InvalidDataException>(() => BaseLayout(BaseMetadata(bad, bad)));
            void Rewrite(byte[] record)
            {
                using var stream = new MemoryStream(Part(record));
                SavedAssemblyContext.LocalizeLayout(stream, share + part, oldLayout, library, default);
            }
            Reject<InvalidDataException>(() => Rewrite(StyleRecord(oldLayout, last: 74)));
            Reject<InvalidDataException>(() => Rewrite(Field(oldLayout)));
            Reject<OperationCanceledException>(() => nestedCopy.PartLayout(work, refs,
                new[] { (library, 5) }, new CancellationToken(true)));
        }
        Check(File.ReadAllBytes(root + part).SequenceEqual(initial) && File.ReadAllText(localLayout) == "test style",
            "Source and original layout unchanged after closing the isolated model");
        File.Delete(localLayout);
        Directory.Delete(Path.GetDirectoryName(localLayout)!);
        foreach (var file in new[] { top, node, part, "Деталь.m3d" }) File.Delete(root + file);
        Directory.Delete(Path.GetDirectoryName(root + node)!);
        Directory.Delete(root);
        Console.WriteLine("PASS: offline assembly context, verified private copy, changed sources, cancellation and safe cleanup.");
    }
}
