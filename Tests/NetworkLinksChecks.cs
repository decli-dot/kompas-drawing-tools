using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckNetworkLinks()
    {
        string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "KET-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            const string layout = @"\\demo.invalid\Оформление\Пример.lyt";
            const string image = @"\\demo.invalid\Эскизы\Вид.png";
            const string model = @"\\demo.invalid\Архив\Пример.m3d";
            byte[] Field(string value) => BitConverter.GetBytes(value.Length).Concat(Encoding.Unicode.GetBytes(value)).ToArray();
            string following = new string('x', 76);
            var packed = new byte[] { 0x7f }.Concat(Field(model)).Concat(Field(following))
                .Concat(Field(layout)).Concat(Field(following)).Concat(Field(image)).ToArray();
            var found = new HashSet<string>();
            NetworkLinks.Find(packed, 1, packed.Length, found, default);
            Check(found.SetEquals(new[] { model, layout, image }), "A following length that reads as a letter must not hide a KF path");
            found.Clear();
            string longer = layout.Insert(layout.LastIndexOf('.'), new string('x', 44));
            byte[] adjacent = Field(model).Concat(Field(longer)).ToArray();
            NetworkLinks.Find(adjacent, 0, adjacent.Length, found, default);
            Check(found.SetEquals(new[] { model, longer }), "Read both consecutive UNC fields");
            found.Clear();
            byte[] malformed = BitConverter.GetBytes(int.MaxValue).Concat(Encoding.Unicode.GetBytes(layout + "\0"))
                .Concat(Field(model + ".bak")).Concat(Field(image + "1")).ToArray();
            NetworkLinks.Find(malformed, 0, malformed.Length, found, default);
            Check(found.SetEquals(new[] { layout }), "Ignore invalid lengths without matching backup files or partial extensions");
            found.Clear();
            NetworkLinks.Find(packed, 5, 5 + 2 * model.Length + 4, found, default);
            Check(found.Count == 0, "Never use a length before the start of a KF section");

            string path = Path.Combine(folder, "Пример.m3d");
            var missing = new HashSet<string>(StringComparer.Ordinal);
            Check(KompasAssembly.SourceStamp(path, missing) == null && missing.Contains(path), "Remember a failed lookup during one walk");
            string parent = @"\\demo.invalid\ТолькоДляПоиска\" + new string('Я', 96) + @"\Узел.A3D";
            Check(new NetworkLinks.Finding("Деталь.M3D", NetworkLinks.Kind.External, parent).ToAssembly &&
                !new NetworkLinks.Finding("Узел.a3d", NetworkLinks.Kind.External, parent).ToAssembly &&
                !new NetworkLinks.Finding("Лист.m3d", NetworkLinks.Kind.External, model).ToAssembly &&
                !new NetworkLinks.Finding("Лист.m3d", NetworkLinks.Kind.FormerLocation, parent).ToAssembly,
                "Only a link from a part to an assembly has the dedicated category");
            byte[] block = Encoding.Unicode.GetBytes(layout + "\0" + layout + "\0" + parent + "\0")
                .Concat(new byte[] { 0x7f }).Concat(Encoding.Unicode.GetBytes(image + "\0")).ToArray();
            byte[] content = new byte[] { 75, 70 }.Concat(block).ToArray();
            byte[] info = new byte[38];
            info[0] = 75; info[1] = 70; info[5] = 23; info[6] = 1; info[15] = 16;
            BitConverter.GetBytes(block.Length).CopyTo(info, 24);
            BitConverter.GetBytes((ushort)block.Length).CopyTo(info, 36);
            void Write(string target, byte[] index, string xml, byte[]? body = null)
            {
                using var stream = File.Create(target);
                using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
                void Entry(string name, byte[] bytes)
                {
                    using var item = zip.CreateEntry(name).Open();
                    item.Write(bytes, 0, bytes.Length);
                }
                Entry("Contents", body ?? content);
                Entry("SysInfo", index);
                Entry("MetaProductInfo", Encoding.UTF8.GetBytes(xml));
            }
            Write(path, info, "<doc><v id=\"fullFileName\" value=\"" + model + "\"/></doc>");
            Check(KompasAssembly.SourceStamp(path, missing) == null &&
                KompasAssembly.SourceStamp(path, new HashSet<string>()) == File.GetLastWriteTimeUtc(path),
                "A new walk must detect restored files");
            string bad = Path.Combine(folder, "Повреждённый.cdw");
            Write(bad, info, "<!DOCTYPE doc [<!ENTITY a SYSTEM 'file://demo.invalid/never'>]><doc>&a;</doc>");
            info[28] = 1;
            Write(Path.Combine(folder, "Смещение.a3d"), info, "<doc/>");
            File.WriteAllText(Path.Combine(folder, "Чужой.bak"), "x");
            var original = File.ReadAllBytes(path);
            var report = NetworkLinks.Scan(new[] { folder }, true, default);
            Check(report.Checked == 1 && report.WithLinks == 1 && report.Skipped == 2 && !report.Limited &&
                report.Rows.Count == 6 && report.Rows.Any(x => x.Type == NetworkLinks.Kind.Layout && x.Target == layout) &&
                report.Rows.Any(x => x.Type == NetworkLinks.Kind.Image && x.Target == image) &&
                report.Rows.Any(x => x.Type == NetworkLinks.Kind.FormerLocation && x.Target == model) &&
                original.SequenceEqual(File.ReadAllBytes(path)), "Read-only KF scan, both UTF-16 alignments, invalid offset and prohibited XML");
            Check(NetworkLinks.Scan(new[] { model, path, path }, false, default) is { Checked: 1, Skipped: 1 },
                "No network lookup and no duplicate documents");
            // A KF record can finish on a full page. The next page then starts
            // a separate zlib stream, even if the first page has no short tail.
            byte[] Record(string target, int bytes)
            {
                using var output = new MemoryStream();
                var payload = new byte[bytes];
                Field(target).CopyTo(payload, 0);
                var encoder = new ICSharpCode.SharpZipLib.Zip.Compression.Deflater(0);
                using (var compressed = new ICSharpCode.SharpZipLib.Zip.Compression.Streams.DeflaterOutputStream(output, encoder))
                    compressed.Write(payload, 0, payload.Length);
                return output.ToArray();
            }
            var full = Record(layout, 4085);
            var next = Record(image, 160);
            Check(full.Length == 4096, "Full compressed KF page fixture");
            var both = full.Concat(next).ToArray();
            var pageInfo = new byte[48];
            Array.Copy(info, pageInfo, 28);
            pageInfo[6] = 2;
            BitConverter.GetBytes(both.Length).CopyTo(pageInfo, 24);
            BitConverter.GetBytes((ushort)full.Length).CopyTo(pageInfo, 36);
            BitConverter.GetBytes((long)full.Length).CopyTo(pageInfo, 38);
            BitConverter.GetBytes((ushort)next.Length).CopyTo(pageInfo, 46);
            NetworkLinks ScanPages(byte[] records)
            {
                string pages = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".m3d");
                Write(pages, pageInfo, "<doc/>", new byte[] { 75, 70 }.Concat(records).ToArray());
                return NetworkLinks.Scan(new[] { pages }, false, default);
            }
            var two = ScanPages(both);
            Check(two.Checked == 1 && two.Skipped == 0 && two.Rows.Count == 2 &&
                new HashSet<string>(two.Rows.Select(x => x.Target)).SetEquals(new[] { layout, image }),
                "Read both KF records when the first ends at a full page boundary");
            int budget = 1 << 20;
            Check(SupportModelArchive.Inflate(both, 0, both.Length, ref budget, default) == null,
                "Whole-record decoding must reject unconsumed data");
            var misaligned = Record(layout, 4084).Concat(Record(image, 161)).ToArray();
            Check(misaligned.Length == both.Length && ScanPages(misaligned) is { Checked: 0, Skipped: 1 },
                "Refuse a stream boundary in the middle of a KF page");
            both[both.Length - 1] ^= 1;
            Check(ScanPages(both) is { Checked: 0, Skipped: 1 },
                "A corrupt second record must not publish partial findings");

            using var stop = new CancellationTokenSource();
            bool stopped = false;
            try { NetworkLinks.Scan(new[] { path }, false, stop.Token, (_, _) => stop.Cancel()); }
            catch (OperationCanceledException) { stopped = true; }
            Check(stopped, "Cancel before opening first file");
            const string oldAssembly = @"\\server\project\unit.A3D";
            Check(new NetworkLinks.Finding("unit.a3d", NetworkLinks.Kind.FormerLocation, oldAssembly).PossibleAssemblyContext &&
                new NetworkLinks.Finding("unit.a3d", NetworkLinks.Kind.External, oldAssembly).PossibleAssemblyContext &&
                !new NetworkLinks.Finding("nested-unit.a3d", NetworkLinks.Kind.External, oldAssembly).PossibleAssemblyContext &&
                !new NetworkLinks.Finding("unit.m3d", NetworkLinks.Kind.FormerLocation, oldAssembly).PossibleAssemblyContext &&
                !new NetworkLinks.Finding("unit.a3d", NetworkLinks.Kind.Skipped, oldAssembly).PossibleAssemblyContext,
                "The assembly context hint requires a matching A3D filename, including the extension");
            using var window = new NetworkLinksDialog(null) { Opacity = 0 };
            window.Show();
            Application.DoEvents();
            var grid = Descendants(window).OfType<WorkshopGrid>().Single();
            var query = Descendants(window).OfType<TextBox>().Single();
            Check(grid.RowCount == 0 && !query.Enabled, "Empty network results");
            var task = window.CheckAsync(new[] { path }, false);
            var timer = Stopwatch.StartNew();
            while (!task.IsCompleted && timer.Elapsed.TotalSeconds < 10) { Application.DoEvents(); Thread.Sleep(2); }
            Check(task.IsCompleted && !task.IsFaulted && grid.RowCount == 4 && query.Enabled, "Local results in a standalone dialog");
            Check((string)grid[1,0].Value == "К сборке" && (string)grid[2,0].Value == parent &&
                Descendants(window).OfType<Label>().Any(x => x.Text.StartsWith("Деталь ссылается на сборку.")),
                "Part references first, with full target value and specific help");
            query.Text = "к сборке";
            Check(grid.RowCount == 1 && (string)grid[2,0].Value == parent, "Find reverse links by category");
            query.Text = "ТолькоДляПоиска";
            Check(grid.RowCount == 1 && (string)grid[2,0].FormattedValue == @"…\Узел.A3D",
                "Search the hidden part of a long path");
            string tail = NetworkLinksDialog.FitPath(new string('Щ', 100) + ".m3d", grid.Font, grid.Dp(105));
            Check(tail.StartsWith("Щ") && tail.Contains("…") && tail.EndsWith(".m3d") &&
                NetworkLinksDialog.FitPath("A.m3d", grid.Font, grid.Dp(105)) == "A.m3d",
                "Keep file extension without shortening compact names");
            query.Text = ".png";
            Check(grid.RowCount == 1 && (string)grid[2,0].Value == image, "Filter network paths");
            query.Text = "не найдено";
            Check(grid.RowCount == 0, "Empty filter result");
            query.Clear();
            window.Size = window.MinimumSize;
            Application.DoEvents();
            Check(grid.RowCount == 4 && grid.Height > 68 && grid.Width > 390, "Result after clearing a filter");
            Check((string)grid[2,0].Value == parent && (string)grid[2,0].FormattedValue == @"…\Узел.A3D",
                "Narrow view preserves the target file name and original value");
            var read = Descendants(window).OfType<CommandButton>().Single(b => b.Text == "Прочитать с диска");
            Check(!read.Visible, "An external part link must never launch a network document");
            var local = Path.Combine(folder, "Узел.a3d");
            info[28] = 0;
            Write(local, info, "<doc><v id='fullFileName' value='" + parent + "'/></doc>");
            task = window.CheckAsync(new[] { local }, false);
            timer.Restart();
            while (!task.IsCompleted && timer.Elapsed.TotalSeconds < 10) { Application.DoEvents(); Thread.Sleep(2); }
            query.Text = "Прежний путь";
            Application.DoEvents();
            Check(task.IsCompleted && !task.IsFaulted && read.Visible && read.Parent!.ClientRectangle.Contains(read.Bounds),
                "A possible self-link offers the disk reader on narrow screens");
            read.PerformClick();
            Check(window.RequestedModel == local, "Pass the local file, never the recorded share, to the saved reader");
            window.Close();
        }
        finally { Directory.Delete(folder, true); }
    }

    private static void CheckCadActivity()
    {
        var activity = new CadActivity();
        long now = Stopwatch.GetTimestamp();
        long later = now + 11 * Stopwatch.Frequency;
        using (activity.Observe())
        {
            using (CadActivity.Begin("Open", now, new object?[] { "private.a3d", true, true }))
            {
                Check(activity.Describe(false, now) == null, "Do not flicker between fast calls");
                Check(activity.Describe(false, now + 2 * Stopwatch.Frequency) is { Detail: null },
                    "Do not suggest checking links before a sustained wait");
                Check(activity.Describe(false, later) is { } message &&
                    message.Title == "Открытие сборки · 11 с" && message.Detail == "Проверьте сетевые ссылки" &&
                    message.Text == message.Title + " · " + message.Detail && !message.Text.Contains("private"),
                    "The narrow hint and the full accessible message must not contain a path");
                using (CadActivity.Begin("Open", now, new object?[] { "private.m3d", false, false }))
                    Check(activity.Describe(true, later) is { Title: "Остановка", Detail: "Открытие копии детали · 11 с" },
                        "Closing a scratch model must not hide the pending cancellation");
                Check(activity.Describe(false, later)?.Text.Contains("сборки") == true, "Nested calls restore the previous stage");
            }
            Check(activity.Describe(false, later) == null, "Finished COM call left a stale warning");
        }
        using (CadActivity.Begin("Open", now, Array.Empty<object?>()))
            Check(activity.Describe(false, later) == null, "Detached COM activity");
        foreach (int scale in new[] { 1, 2 })
        {
            int Split(int width, int height) => OperationMeter.DetailTop(new Size(width*scale,height*scale),
                350*scale,19*scale,15*scale);
            Check(Split(200,40)==22*scale && Split(349,34)==19*scale &&
                Split(350,40)==0 && Split(500,40)==0 && Split(200,33)==0,
                "Move the detail below the title only if both lines fit above the progress bar");
        }
        Check(OperationMeter.Estimate(1,10,2000,0) == "" && OperationMeter.Estimate(3,9,750,0) == "" &&
            OperationMeter.Estimate(2,10,4000,0) == "≈ 16 с" && OperationMeter.Estimate(4,4,6000,0) == "" &&
            OperationMeter.Estimate(3,9,3000,4000) == "", "Estimate only measurable work, hide after stalls");
    }
}
