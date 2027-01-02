using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckPreviousAnalysis()
    {
        const string term = "IOException, COMException, ошибка получения данных";
        string[] forbidden = { "ЧЕР.825", "ПроверкаА", "Привод991", "РамаПробаА", "Планка991", "верхняя971",
            "Вставка991", "Остаток971", "ХВ.731", "ТИ.775", "ЖТ.988L", "Архив971", "Лоток991", "Папка991" };
        void CheckText(string text)
        {
            Check(!forbidden.Any(s => text.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0),
                "Previous model identity leaked into a report");
            Check(text.Contains(term), "Short names must not damage words or exception types");
        }
        foreach (bool reverse in new[] { false, true })
        {
            var tree = new AssemblyComposition();
            var root = tree.Add(new ComponentRow { Kind = ComponentKind.Product, Name = "ПроверкаА",
                Marking = "ЧЕР.825", FileName = @"C:\Папка991\Привод991.a3d" });
            var part = new ComponentRow { Kind = ComponentKind.Part, Name = "Планка991", Marking = "ХВ.731",
                FileName = @"C:\Папка991\Вставка991.m3d", FileTime = DateTime.UtcNow, NoDrawing = true,
                BodyName = "Лоток991", Problem = "Сбой в ХВ.731Планка991.dxf" };
            var extended = new ComponentRow { Kind = ComponentKind.Part, Name = "Планка991 верхняя971",
                Marking = "ХВ.731-04", FileName = @"C:\Папка991\Архив971.m3d|Остаток971.m3d" };
            tree.Add(reverse ? extended : part, root);
            tree.Add(reverse ? part : extended, root);
            tree.Add(new ComponentRow { Kind = ComponentKind.Part, Name = "РамаПробаА/Крон/Опора",
                Marking = "ЖТ.988L/004/05" }, root);
            tree.Add(new ComponentRow { Kind = ComponentKind.Part, Name = "IO", Marking = "COM" }, root);
            tree.Add(new ComponentRow { Kind = ComponentKind.Part, Name = "дан", Marking = "ТИ.775 -01" }, root);

            string[] history = { term, "Планка991ХВ.731.frw", "ХВ.731-04Планка991 верхняя971.igs",
                "Планка991 верхняя971ХВ.731-04", "ХВ.731x2.dxf", "Вставка991-03.m3d",
                "ЖТ.988L/004/05", "РамаПробаА/Крон/Опора", "РамаПробаА_Крон_Опора.dxf",
                "Лоток991, Архив971, Остаток971, ТИ.775-01", @"C:\Папка991\Вставка991.m3d" };
            var previous = new AssemblyAnalysis(tree, history.Select(AssemblyAnalysis.Clean),
                new[] { (part, "Сбой в ЖТ.988L/004/05") }, Array.Empty<(ComponentRow, ReviewIssue)>(),
                new Dictionary<ComponentRow,ReviewIssue[]>(), new Dictionary<ComponentRow,ExportResult>(),
                _ => ExportOptions.None, "ЧЕР.825 ПроверкаА", previousOnly: true);
            CheckText(previous.Text);
            Check(previous.Text.Contains("предыдущий состав") && previous.Text.Contains("[поз.") &&
                previous.Assembly == null && previous.Scope == null && previous.Worker == null &&
                !previous.CanSelectComponents && previous.Models.Count == 0 &&
                previous.Issues.Count == 0 && previous.Failures.Count == 0, "No previous models or selection");

            var names = new SupportText();
            names.Include(previous);
            names.IncludeRows(new[] { new ComponentRow { Name = "поз", Marking = "1" } }, previous: true);
            const string labels = "[поз. 1] [скрыто] [путь скрыт]";
            string receipt = "https://filebin.net/" + new string('1', 32) + "\r\nПароль ZIP (AES-256)  " + new string('1', 32);
            Check(names.Clean(labels) == labels && names.Clean(receipt) == receipt, "Stable placeholders and transfer receipt");
            string title = names.Clean("ПроверкаА · ПЛАНКА991\r\nверхняя971");
            string report = names.Clean(previous.Text + "\r\n" + string.Join("\r\n", history));
            CheckText(report);
            Check(names.Clean(report) == report && names.Clean(title) == title, "Stable previous position labels");
            CheckText(SupportMail.BodyText("Тест", title + "\r\n" + report));
            var ticket = SupportTicket.Create("Тест", title, report);
            CheckText(ticket.Envelope(Guid.NewGuid().ToString("N"), report, false));
            var files = ReportAttachment.WithAnalysis(Array.Empty<ReportAttachment>(), report);
            CheckText(Encoding.UTF8.GetString(files.Single().Bytes));
            using var zip = new ZipArchive(new MemoryStream(ReportAttachment.Bundle(files, default).Bytes));
            using var reader = new StreamReader(zip.Entries.Single().Open());
            string saved = reader.ReadToEnd();
            CheckText(saved);
            Check(saved == report, "ZIP contains exactly the reviewed report");
        }
    }
}
