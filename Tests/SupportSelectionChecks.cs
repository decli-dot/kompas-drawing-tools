using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Xml.Linq;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckSupportSelection(string directory)
    {
        string dir = Directory.CreateDirectory(Path.Combine(directory, "selection")).FullName;
        string Seed(string name)
        {
            string file = Path.Combine(dir, name);
            File.WriteAllText(file, "source " + name);
            return file;
        }
        var data = new AssemblyComposition();
        ComponentNode Add(ComponentNode? parent, ComponentKind kind, string file, string number, int index)
        {
            return data.Add(new ComponentRow { Kind = kind, FileName = file, Marking = number, Name = "Узел-" + number,
                BodyName = kind == ComponentKind.Body ? "Пластина" : "", NoDrawing = kind == ComponentKind.Body,
                BodyId = index, PartPath = new[] {index}, FileTime = File.GetLastWriteTimeUtc(file) }, parent);
        }
        var root = Add(null, ComponentKind.Product, Seed("Бак.a3d"), "ТТ.001", 0);
        var first = Add(root, ComponentKind.Assembly, Seed("Стенка.a3d"), "ТТ.002", 0);
        var second = Add(root, ComponentKind.Assembly, Seed("Каркас.a3d"), "ТТ.003", 1);
        var file = Seed("Крышка.m3d");
        var selected = Add(first, ComponentKind.Part, file, "ТТ.004", 0);
        Add(first, ComponentKind.Part, file, "ТТ.004", 4);
        var other = Add(second, ComponentKind.Part, file, "ТТ.004", 1);
        var body = Add(first, ComponentKind.Body, first.Item.FileName, "ТТ.005", 15);
        Add(first, ComponentKind.Body, first.Item.FileName, "ТТ.005", 17);
        var healthy = Add(first, ComponentKind.Body, first.Item.FileName, "ТТ.006", 16);
        var missing = Add(root, ComponentKind.Part, Path.Combine(dir,"нет.m3d"), "ТТ.007", 2);
        missing.Item.MissingLink = true;
        first.Item.Problem = healthy.Item.Problem = "Ошибка родительской сборки";
        body.Item.Problem = "Неверная развёртка";
        var report = new AssemblyAnalysis(data);
        report.Issues[selected.Item] = "Только предупреждение";
        var choice = new SupportSelection(report);
        Check(choice.Positions.Count == 5 && selected.PartIndices!.SetEquals(new[] {0, 4}) &&
            other.PartIndices!.SetEquals(new[] {1}) && body.BodyIds!.SetEquals(new[] {15, 17}),
            "Occurrence indexes and BCh identities are scoped to their branch");
        Check(choice.Automatic(body, false) && !choice.Automatic(healthy, true) &&
            !choice.Automatic(selected, false) && choice.Automatic(selected, true), "Warnings and inherited body errors");
        Reject(() => choice.Select(new[] {first}));
        Reject(() => choice.Select(new[] {missing}));
        Reject(() => choice.Select(Array.Empty<ComponentNode>()));
        first.Item.SourceChanged = true;
        Reject(() => choice.Select(new[] {body}));
        first.Item.SourceChanged = false;
        choice.Select(new[] {selected, body});
        Check(choice.Included.SetEquals(new[] {root, first, selected, body}), "Exclude other branches and healthy BCh");
        string scratch;
        using (var subset = new SupportSubset(choice))
        {
            scratch = subset.DirectoryPath;
            Reject(() => subset.CopyPart(first));
            subset.CopyPart(selected);
            File.WriteAllText(subset.Target(first), "only body 15,17 and slots 0,4");
            File.WriteAllText(subset.Target(root), "only first");
            File.WriteAllText(Path.Combine(scratch,"unrelated.a3d"),"never included");
            subset.Finish(default);
            Check(subset.Models.Files.Count == 3 && subset.Models.Root == subset.Target(root) &&
                subset.Models.Files.All(f => !f.Entry.Contains("unrelated")), "Explicit model allowlist with regenerated parents");
        }
        Check(!Directory.Exists(scratch) && File.ReadAllText(first.Item.FileName).StartsWith("source"), "Input untouched and temporary files removed");
        using (var form = new SupportSelectionDialog(report) {Opacity = 0, ShowInTaskbar = false})
        {
            form.Show();
            Application.DoEvents();
            var list = Descendants(form).OfType<ListView>().Single();
            Check(!list.CheckBoxes && list.Items.Count == 1, "Automatic mode selects failures only");
            Descendants(form).OfType<Button>().Single(b => b.Name == "manualSelection").PerformClick();
            Check(list.CheckBoxes && list.CheckedItems.Count == 0, "Manual mode starts empty");
            list.Items.Cast<ListViewItem>().Single(i => i.Tag == selected).Checked = true;
            var search = Descendants(form).OfType<TextBox>().Single(b => b.Name == "componentSearch");
            search.Text = "ТТ.003";
            Check(list.CheckedItems.Count == 0 && list.Items.Count == 1, "Search in a different subassembly");
            search.Text = "";
            Check(list.CheckedItems.Count == 1 && list.CheckedItems[0].Tag == selected, "Selection survives filtering");
            form.Close();
        }
        var names = new SupportText();
        names.Include(report);
        string text = names.Clean("ТТ.004 Крышка.m3d ТТ.005 Пластина");
        Check(!text.Contains("ТТ.") && !text.Contains("Крышка") && text.Contains("Пластина"), "No numbers in report, keep BCh name");
        var plain = Encoding.UTF8.GetBytes("ТТ.004 Крышка.m3d");
        var a = SupportOwner.Encrypt(plain);
        var b = SupportOwner.Encrypt(plain);
        Check(!a.SequenceEqual(b) && !Encoding.UTF8.GetString(a).Contains("Крышка"), "Distinct public-key envelopes");
        var auditModel = new SupportPrivacy.Model(new SupportModels.Model(new FileInfo(file),"X",false),"","safe");
        auditModel.Identities.Add(new SupportPrivacy.Identity { Code="ТТ.004", Title="Заводская крышка" });
        var audit = new SupportAudit(new[]{auditModel});
        Reject(() => audit.Check("formatSourceDocument=\"ТТ.004.cdw\"", "test"));
        Reject(() => audit.Check("Заводская крышка", "test"));
        audit.Check("D-AABBCCDDEE-0001", "test");
        CheckNativeModelNames(dir, auditModel);
        CheckSupportMarking();
        CheckSupportVersions(auditModel.Input);
        CheckSupportLabels(dir, auditModel.Input);
        foreach (string path in Directory.GetFiles(dir)) File.Delete(path);
        Directory.Delete(dir);
        Console.WriteLine("PASS: support selection, hierarchy, BCh, private report, envelope, title and reference guards.");
    }

    private static void CheckSupportLabels(string directory, SupportModels.Model input)
    {
        string path = Path.Combine(directory, "D-0123456789-0042.m3d");
        var model = new SupportPrivacy.Model(input, path, path);
        model.Identities.Add(new SupportPrivacy.Identity { Code = "АБ.777.010.100", Title = "Модель-заглушка" });
        model.Overrides.Add(new SupportPrivacy.Identity { Title = "Имя другого исполнения" });
        var audit = new SupportAudit(new[] { model });
        const string cached = "<document><infObject type='component' source='ext_model' id='inactive'>" +
            "<property id='name' value='Имя другого исполнения' fromSource='false'/></infObject></document>";
        var text = Encoding.Unicode.GetBytes("АБ.777.010.100$|-$|01$|$|$| $|ЭСБ");
        byte[] record = BitConverter.GetBytes(text.Length / 2).Concat(text).Concat(new byte[30]).ToArray();
        using var output = new MemoryStream();
        using (var data = new ICSharpCode.SharpZipLib.Zip.Compression.Streams.DeflaterOutputStream(output))
            data.Write(record, 0, record.Length);
        var block = output.ToArray();
        var header = new byte[46];
        header[0] = 75;
        header[1] = 70;
        header[2] = 4;
        header[5] = 23;
        header[6] = 1;
        header[15] = 16;
        BitConverter.GetBytes(block.Length).CopyTo(header, 24);
        BitConverter.GetBytes((ushort)block.Length).CopyTo(header, 36);
        using (var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create))
        {
            void Add(string name, byte[] bytes)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(bytes, 0, bytes.Length);
            }
            Add("MetaProductInfo", Encoding.UTF8.GetBytes(cached));
            Add("Contents", new byte[] { 75, 70 }.Concat(block).ToArray());
            Add("SysInfo", header);
        }
        Reject(() => audit.Verify(path, default));
        SupportLabels.Transform(model, audit, default);
        audit.Verify(path, default);
        var label = model.Labels.Single(e => (int)e.Attribute("page")! == 0);
        Check((int)label.Attribute("width")! == text.Length / 2, "Keep the width of all marking fields");
        var occurrence = model.Labels.Single(e => (int)e.Attribute("page")! == -1);
        Check((string?)occurrence.Attribute("owner") == "inactive" &&
            (string?)occurrence.Attribute("original") == "Имя другого исполнения",
            "Mask an external occurrence cached for another embodiment");
        var offset = (int)label.Attribute("offset")!;
        label.SetAttributeValue("offset", 17);
        Reject(() => SupportLabels.Transform(model, null, default));
        label.SetAttributeValue("offset", offset);
        SupportLabels.Transform(model, null, default);
        using (var zip = new ZipArchive(File.OpenRead(path), ZipArchiveMode.Read))
        using (var stream = zip.GetEntry("MetaProductInfo")!.Open())
            Check(XNode.DeepEquals(XElement.Load(stream), XElement.Parse(cached)), "Restore the cached occurrence by ID");
        using var original = ZipFileForLabelTest(path);
        Check(original.ToArray().SequenceEqual(record), "Restored native record must be byte-identical");

        static MemoryStream ZipFileForLabelTest(string name)
        {
            using var zip = new ZipArchive(File.OpenRead(name), ZipArchiveMode.Read);
            using var data = zip.GetEntry("Contents")!.Open();
            Check(data.ReadByte() == 75 && data.ReadByte() == 70, "Native record header");
            using var decoded = new ICSharpCode.SharpZipLib.Zip.Compression.Streams.InflaterInputStream(data);
            var result = new MemoryStream();
            decoded.CopyTo(result);
            return result;
        }
    }

    private static void CheckSupportVersions(SupportModels.Model input)
    {
        const string stem = "D-0123456789-0001";
        string root = @"C:\" + new string('x', 73);
        Check(SupportPrivacy.RecoveryFolder(root, 161).Length + 162 < 260,
            "Compact the restoration folder before the native SaveAs limit");
        Reject(() => SupportPrivacy.RecoveryFolder(root, 201));
        XElement Field(string id, string text) => new("property", new XAttribute("id", id), new XAttribute("value", text));
        XElement Item(string key, string suffix, bool body = false)
        {
            var marking = new XElement("property", new XAttribute("id", "marking"),
                Field("base", body ? "АБ.123" : "АБ.456"), Field("embodimentDelimiter", "-"),
                Field("embodimentNumber", suffix), Field("documentDelimiter", ""), Field("documentNumber", "МД"));
            return new XElement("infObject", new XAttribute("id", key), new XAttribute("type", body ? "body" : "embodiment"),
                Field("name", body ? "Пластина" : "Деталь " + key), Field("format", body ? "БЧ" : ""), marking);
        }
        var file = new SupportPrivacy.Model(input, "", stem + ".m3d");
        var doc = new XDocument(new XElement("product", Item("mirror", "01"), Item("root", ""), Item("stock", "", true)));
        SupportPrivacy.TransformVersions(doc, file, 2, false, false);
        var map = file.Identities.Select(i => SupportPrivacy.Identity.Load(i.Save())).ToArray();
        Check(map.Length == 3 && map[0].Alias == stem + "-01МД" && map[1].Alias == stem + "МД" &&
            map[2].KeepTitle && map[2].Label == "Пластина" && !doc.ToString().Contains("АБ."),
            "Mask both executions without losing the suffix, BCh or drawing code");
        var reversed = new XDocument(new XElement("product", doc.Root!.Elements().Reverse()));
        var copy = new SupportPrivacy.Model(input, "", "АБ.456.m3d");
        copy.Identities.AddRange(map);
        SupportPrivacy.TransformVersions(reversed, copy, 2, false, true);
        Reject(() => SupportPrivacy.TransformVersions(reversed, copy, 1, false, true));
        var damaged = new XDocument(reversed);
        damaged.Root!.Elements().First().SetAttributeValue("id", "unknown");
        Reject(() => SupportPrivacy.TransformVersions(damaged, copy, 2, true, false));
        SupportPrivacy.TransformVersions(reversed, copy, 2, true, false);
        SupportPrivacy.TransformVersions(reversed, copy, 2, true, true);
        Check(XNode.DeepEquals(new XElement("product", Item("stock", "", true), Item("root", ""), Item("mirror", "01")),
            reversed.Root), "Restore by persistent identity after KOMPAS reordered the XML");
        copy.Locals.Add(new SupportPrivacy.Identity { Code = "ТЕСТ.17", Title = "Исходный вал", Body = 2 });
        var audit = new SupportAudit(new[] { copy });
        Reject(() => audit.Check("Исходный вал", "Встроенная деталь"));
        Reject(() => audit.Check(new string(' ', 32766) + "ТЕСТ.17", "Поле"));
        Reject(() => audit.Check("Файл АБ.456-01МД", "Поле"));
        Console.WriteLine("PASS: native multi-embodiment mapping, reversed records, BCh and local model audit.");
    }

    private static void CheckSupportMarking()
    {
        const string basis = "ТСТ.00.01.000";
        const string clean = basis + "$|-$|$|$|$| $|СБ";
        Check(SupportPrivacy.SameMarking(basis + "$|-$|$|.$|$| $|СБ", clean) &&
            !SupportPrivacy.SameMarking(basis + "$|-$|$|.$|$|$|СБ", clean) &&
            !SupportPrivacy.SameMarking(basis + "$|-$|01$|.$|$| $|СБ", clean),
            "Accept only KOMPAS default separators of unpopulated marking fields");
        foreach (string separator in new[] { "", " " })
        {
            XElement Field(string name, string value) => new("property", new XAttribute("id", name), new XAttribute("value", value));
            var meta = new XDocument(new XElement("infObject", new XAttribute("type", "embodiment"),
                new XElement("property", new XAttribute("id", "marking"),
                    Field("base", "АБ.001"), Field("embodimentDelimiter", "-"), Field("embodimentNumber", ""),
                    Field("additionalDelimiter", "."), Field("additionalNumber", ""),
                    Field("documentDelimiter", separator), Field("documentNumber", "ЭСБ"))));
            var item = new SupportPrivacy.Identity { Code = "АБ.001" + separator + "ЭСБ" };
            item.StructuredCode = SupportPrivacy.StructuredMarking(meta, item.Code);
            var saved = XElement.Parse(item.Save().ToString());
            var restored = SupportPrivacy.Identity.Load(saved);
            Check(restored.Code == item.Code && restored.RestoreValue == "АБ.001$|-$|$|.$|$|" + separator + "$|ЭСБ",
                "Preserve document code separately with or without a space");
            saved.Attribute("parts")!.Remove();
            Check(SupportPrivacy.Identity.Load(saved).RestoreValue == item.Code, "Read older maps without guessing a document code");
            Reject(() => SupportPrivacy.StructuredMarking(meta, "АБ.002"));
            var active = new XElement(meta.Root!);
            active.SetAttributeValue("id", "active");
            var product = new XElement("product", new XAttribute("thisDocument", "root"),
                new XElement("document", new XAttribute("id", "drawing"), new XAttribute("curEmbKey", "other")),
                new XElement("document", new XAttribute("id", "root"), new XAttribute("curEmbKey", "active")),
                new XElement("infObject", new XAttribute("type", "embodiment"), new XAttribute("id", "other")), active);
            var parent = new XDocument(new XElement("document", product));
            Check(SupportPrivacy.StructuredMarking(parent, item.Code) == item.StructuredCode,
                "Select the current parent embodiment by document identity");
            active.Remove();
            product.Add(new XElement("infObject", new XAttribute("type", "embodiment"), new XAttribute("id", "another")));
            Reject(() => SupportPrivacy.StructuredMarking(parent, item.Code));
        }
    }

    private static void CheckNativeModelNames(string dir, SupportPrivacy.Model model)
    {
        model.Identities.Add(new SupportPrivacy.Identity { Title = "Каркас", Code = "ТСТ.900.00.00.000 ЭСБ" });
        model.Identities.Add(new SupportPrivacy.Identity { Title = "Труба", Code = "ТСТ.900.00.00.007" });
        var audit = new SupportAudit(new[] {model});
        const string features = "Wireframe3D\\Wireframe3D.rtw\tКаркас 3D\0Трехмерный каркас:2\0";
        const string stock = "Труба\u000140х40х2 ГОСТ 8639-82\u000108Х18Н10";
        int sample = 0;
        void Verify(string content)
        {
            // A Windows reader may still have the previous sample open.
            string path = Path.Combine(dir, $"alias-{++sample}.a3d");
            using (var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create))
            {
                zip.CreateEntry("MetaProductInfo");
                using var output = zip.CreateEntry("Contents").Open();
                output.WriteByte(0x4b);
                output.WriteByte(0x46);
                using var data = new ICSharpCode.SharpZipLib.Zip.Compression.Streams.DeflaterOutputStream(output);
                var bytes = Encoding.Unicode.GetBytes(content);
                data.Write(bytes, 0, bytes.Length);
            }
            audit.Verify(path, CancellationToken.None);
        }
        Verify(features + stock);
        Reject(() => Verify(features + stock + "\0ТСТ.00.20.00.002"));
        Reject(() => Verify(features + stock + "\0ТСТ.900.00.00.007"));
        Reject(() => Verify(features + "\0Каркас\0"));
        Reject(() => Verify(stock + "\0Труба\0"));
        Reject(() => Verify("Каркас 3D"));
        Reject(() => Verify("Труба\u000140х40х2"));
        Reject(() => audit.Check(features, "MetaProductInfo"));
        Reject(() => audit.Check(stock, "Preview"));
        Console.WriteLine("PASS: compressed specification cache, historical drawing numbers, native stock and Wireframe3D labels.");
    }
}
