using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace KompasDrawingTools;

// Keep the bytes the user selected. A file changed or replaced later must never
// be picked up on send or retry. No directory names are passed to the transport.
internal sealed class ReportAttachment
{
    internal const int Limit = 10_000_000;
    internal const string BundleName = "KOMPAS-Report.zip";
    internal const string ModelCopy = "Копия с заменой имён";
    internal const string RecoveryMap = "Таблица восстановления";
    internal const string Reversible = "Автор с ключом может вернуть имена по таблице. Названия БЧ сохраняются. Геометрия и авторство могут раскрыть проект.";
    internal string Name { get; }
    internal byte[] Bytes { get; }
    internal string? ModelGroup { get; private set; }
    private bool cleanedText;
    // A user-selected file can have the same name as a generated report.
    // Only a prepared snapshot can carry a processing label.
    internal string Handling => ModelGroup!=null ? PreparedLabel(Name) :
        cleanedText ? "Текст после очистки" : "Исходник";
    internal static string PreparedLabel(string path) =>
        path.EndsWith(".kdtmap",StringComparison.OrdinalIgnoreCase) ? RecoveryMap : ModelCopy;
    internal string Description => Name+" · "+Handling;

    private ReportAttachment(string name, byte[] bytes)
    {
        Name = name;
        Bytes = bytes;
    }

    internal static ReportAttachment[] WithAnalysis(ReportAttachment[] current,string report)
    {
        const string name="KOMPAS-Analysis.txt";
        if (current.Any(f=>string.Equals(f.Name,name,StringComparison.OrdinalIgnoreCase)))
            throw new UserInputException("Уберите предыдущий файл анализа из вложений и повторите добавление.");
        if (string.IsNullOrWhiteSpace(report) || Encoding.UTF8.GetByteCount(report)+3L+
            current.Sum(f=>(long)f.Bytes.Length)>Limit)
            throw new UserInputException("Проверьте текст анализа и общий размер вложений до 10 МБ.");
        var file=new ReportAttachment(name,Encoding.UTF8.GetBytes("\uFEFF"+report)) {cleanedText=true};
        return current.Concat(new[]{file}).ToArray();
    }

    // The relay strips non-ASCII characters from MIME attachment names.
    internal static bool NeedsZip(ReportAttachment[] files) =>
        files.Any(file => file.ModelGroup != null || file.Name.Any(c => c > 127));

    internal static ReportAttachment[] AddPrivate(ReportAttachment[] current, SupportPrivacy job)
    {
        foreach (var item in job.Files) item.Verify();
        var files = Add(current, job.Files.Select(m => m.Source).ToArray());
        string group = job.Files.Last().Entry;
        foreach (var file in files.Skip(current.Length)) file.ModelGroup = group;
        foreach (var item in job.Files) item.Verify();
        return files;
    }

    internal static void CheckModels(ReportAttachment[] files)
    {
        if (files.Any(f => f.ModelGroup == null && (SupportModels.IsModel(f.Name) ||
            f.Name.EndsWith(".kdtmap", StringComparison.OrdinalIgnoreCase))) ||
            files.Where(f => f.ModelGroup != null).GroupBy(f => f.ModelGroup).Any(g =>
                !g.Any(f => SupportModels.IsModel(f.Name)) || !g.Any(f => f.Name == Path.GetFileName(g.Key))))
            throw new UserInputException("Передача исходных моделей запрещена. Добавьте комплект заново.");
    }

    internal static ReportAttachment Bundle(ReportAttachment[] files, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true, Encoding.UTF8))
        {
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                using var target = zip.CreateEntry(file.Name, CompressionLevel.Fastest).Open();
                target.Write(file.Bytes, 0, file.Bytes.Length);
            }
        }
        return new ReportAttachment(BundleName, buffer.ToArray());
    }

    internal static void SaveBundle(string path,ReportAttachment[] files)
    {
        CheckModels(files);
        if (files.Length==0 || !path.EndsWith(".zip",StringComparison.OrdinalIgnoreCase))
            throw new UserInputException("Выберите файлы и укажите новое имя ZIP.");
        var result=new ExportResult();
        ExportFiles.Write(result,path,temp=>File.WriteAllBytes(temp,Bundle(files,CancellationToken.None).Bytes));
        if (result.Errors.Count>0) throw new UserInputException("Не удалось сохранить ZIP. Выберите другое имя и проверьте доступ к папке.");
    }

    internal static ReportAttachment[] Add(IReadOnlyList<ReportAttachment> existing, string[] paths)
    {
        var items = existing.ToList();
        var names = new HashSet<string>(items.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
        int remaining = Limit - items.Sum(f => f.Bytes.Length);
        // Apply one selection as a whole. Never silently omit a file in a batch.
        foreach (string path in paths)
        {
            string name = Path.GetFileName(path);
            // Win32 can resolve "part.m3d." or "part.m3d " to the original
            // model even though the apparent extension is different.
            if (string.IsNullOrWhiteSpace(name) || name!=name.TrimEnd(' ','.') ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new UserInputException("Выберите обычный файл.");
            if (!names.Add(name))
                throw new UserInputException($"Файл «{name}» уже есть в списке. Выберите другое имя или уберите прежнее вложение.");
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long length = input.Length;
            if (length == 0) throw new UserInputException($"Файл «{name}» пуст.");
            if (length > remaining)
                throw new UserInputException("Общий размер вложений превышает 10 МБ. Выберите меньше файлов.");
            var bytes = new byte[(int)length];
            int offset = 0;
            while (offset < bytes.Length)
            {
                int read = input.Read(bytes, offset, bytes.Length - offset);
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
            items.Add(new ReportAttachment(name, bytes));
            remaining -= bytes.Length;
        }
        return items.ToArray();
    }
}
