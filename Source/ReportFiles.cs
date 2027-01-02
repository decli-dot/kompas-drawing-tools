using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace KompasDrawingTools;

internal enum ReportKind { Pdo, Blanks, Detailed, Inspection, Selected, Material, Cards }

internal interface IReportDocument
{
    void Save(string path,CancellationToken token);
}

// One entry per physical file. Two different positions can share a designation.
internal sealed class ReportFile
{
    internal readonly ReportKind Kind;
    internal readonly ComponentRow? Part;
    internal bool Excel => Kind is not (ReportKind.Cards or ReportKind.Inspection);
    internal string Extension => Excel ? ".xlsx" : ".pdf";
    internal string Title => Caption(Kind);
    internal static Symbol Icon(ReportKind kind) => kind switch
    {
        ReportKind.Pdo=>Symbol.ReportChart,
        ReportKind.Blanks=>Symbol.ReportTable,
        ReportKind.Detailed=>Symbol.ReportLayout,
        ReportKind.Inspection=>Symbol.InspectionFile,
        ReportKind.Cards=>Symbol.BendCard,
        _=>Symbol.ReportLines
    };
    internal static string Designation(ComponentRow row) => string.IsNullOrWhiteSpace(row.ExportMarking) ? "—" : row.ExportMarking;
    internal static string ProductTitle(ComponentRow row) => !string.IsNullOrWhiteSpace(row.DisplayName) ? row.DisplayName.Trim() :
        row.FileName.Length>0 ? Path.GetFileNameWithoutExtension(row.FileName) : "—";
    internal static string Caption(ReportKind kind) => kind switch
    {
        ReportKind.Pdo=>"Отчёт ПДО",
        ReportKind.Blanks=>"Отчёт по заготовкам",
        ReportKind.Detailed=>"Подробная ведомость с раскроем",
        ReportKind.Inspection=>"Отчёт о проверке",
        ReportKind.Selected=>"Ведомость выбранных заготовок",
        ReportKind.Material=>"Ведомость материала",
        ReportKind.Cards=>"Карты гибов",
        _=>throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal ReportFile(ReportKind kind,ComponentRow? part=null)
    {
        Kind=kind;
        Part=part;
        if ((kind==ReportKind.Cards)!=(part!=null)) throw new ArgumentException("Для карты гибов нужна одна деталь.");
    }

    // Prefer a shorter report label to dropping the product name in a deep directory.
    private string ShortTitle => Kind switch
    {
        ReportKind.Pdo=>"ПДО",
        ReportKind.Blanks=>"Заготовки",
        ReportKind.Detailed=>"Раскрой",
        ReportKind.Selected=>"Выбор",
        ReportKind.Material=>"Материал",
        _=>Title
    };

    private static string Fit(string value,int available)
    {
        if (available<1) throw new UserInputException("Слишком длинный путь. Выберите папку ближе к корню диска.");
        if (value.Length<=available) return value;
        int length=available-1;
        if (length>0 && char.IsHighSurrogate(value[length-1])) length--;
        return value.Substring(0,length).TrimEnd() + "…";
    }

    // The list must be safe to open even on a new network destination. No
    // directories are created until an actual write. Publication never replaces a file.
    internal string PathFor(string root,ComponentRow product,ISet<string>? reserved=null,bool checkDisk=true,
        CancellationToken token=default)
    {
        string directory=Part==null ? root : Path.Combine(root,Caption(ReportKind.Cards));
        string stem=Part!=null ? ExportFiles.ProductName(Part) : Excel ? ExportFiles.ProductName(product) : Title;
        string title=Excel ? " — "+Title : "";
        int available=Math.Min(255,259-Path.Combine(directory,"x").Length+1);
        if(available<32+Extension.Length)
            throw new UserInputException("Слишком длинный путь. Выберите папку ближе к корню диска.");
        for(int n=1;;n++)
        {
            token.ThrowIfCancellationRequested();
            string suffix=n==1 ? "" : $" ({n})";
            int limit=available-suffix.Length-Extension.Length;
            string tail=Excel && stem.Length+title.Length>limit ? " — "+ShortTitle : title;
            string path=Path.Combine(directory,Fit(stem,limit-tail.Length)+tail+suffix+Extension);
            if (reserved?.Contains(path)==true || checkDisk && (File.Exists(path) || Directory.Exists(path))) continue;
            reserved?.Add(path);
            return path;
        }
    }

    internal string Next(string root,ComponentRow product)
    {
        string path=PathFor(root,product);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }
}
