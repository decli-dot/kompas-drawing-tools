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
            byte[] block = Encoding.Unicode.GetBytes(layout + "\0" + layout + "\0")
                .Concat(new byte[] { 0x7f }).Concat(Encoding.Unicode.GetBytes(image + "\0")).ToArray();
            byte[] content = new byte[] { 75, 70 }.Concat(block).ToArray();
            byte[] info = new byte[38];
            info[0] = 75; info[1] = 70; info[5] = 23; info[6] = 1; info[15] = 16;
            BitConverter.GetBytes(block.Length).CopyTo(info, 24);
            BitConverter.GetBytes((ushort)block.Length).CopyTo(info, 36);
            void Write(string target, byte[] index, string xml)
            {
                using var stream = File.Create(target);
                using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
                void Entry(string name, byte[] bytes)
                {
                    using var item = zip.CreateEntry(name).Open();
                    item.Write(bytes, 0, bytes.Length);
                }
                Entry("Contents", content);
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
                report.Rows.Count == 5 && report.Rows.Any(x => x.Type == NetworkLinks.Kind.Layout && x.Target == layout) &&
                report.Rows.Any(x => x.Type == NetworkLinks.Kind.Image && x.Target == image) &&
                report.Rows.Any(x => x.Type == NetworkLinks.Kind.FormerLocation && x.Target == model) &&
                original.SequenceEqual(File.ReadAllBytes(path)), "Read-only KF scan, both UTF-16 alignments, invalid offset and prohibited XML");
            Check(NetworkLinks.Scan(new[] { model, path, path }, false, default) is { Checked: 1, Skipped: 1 },
                "No network lookup and no duplicate documents");
            using var stop = new CancellationTokenSource();
            bool stopped = false;
            try { NetworkLinks.Scan(new[] { path }, false, stop.Token, (_, _) => stop.Cancel()); }
            catch (OperationCanceledException) { stopped = true; }
            Check(stopped, "Cancel before opening first file");
            using var window = new NetworkLinksDialog(null) { Opacity = 0 };
            window.Show();
            Application.DoEvents();
            var grid = Descendants(window).OfType<WorkshopGrid>().Single();
            var query = Descendants(window).OfType<TextBox>().Single();
            Check(grid.RowCount == 0 && !query.Enabled, "Empty network results");
            var task = window.CheckAsync(new[] { path }, false);
            var timer = Stopwatch.StartNew();
            while (!task.IsCompleted && timer.Elapsed.TotalSeconds < 10) { Application.DoEvents(); Thread.Sleep(2); }
            Check(task.IsCompleted && !task.IsFaulted && grid.RowCount == 3 && query.Enabled, "Local results in a standalone dialog");
            query.Text = ".png";
            Check(grid.RowCount == 1 && (string)grid[2,0].Value == image, "Filter network paths");
            query.Text = "не найдено";
            Check(grid.RowCount == 0, "Empty filter result");
            query.Clear();
            window.Size = window.MinimumSize;
            Application.DoEvents();
            Check(grid.RowCount == 3 && grid.Height > 68 && grid.Width > 390, "Result after clearing a filter");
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
