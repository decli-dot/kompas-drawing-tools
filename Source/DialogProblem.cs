using System;
using System.IO;
using System.Linq;

namespace KompasDrawingTools;

internal sealed class DialogSubject
{
    internal readonly string Name,Note;
    internal readonly Symbol Icon;
    internal readonly string? Path;

    internal DialogSubject(string name,string note,Symbol icon,string? path=null) =>
        (Name,Note,Icon,Path)=(name,note,icon,path);

    internal static DialogSubject File(string path)
    {
        int slash=path.LastIndexOfAny(new[]{'\\','/'});
        return slash<0 || slash==path.Length-1
            ? new DialogSubject(path,"Путь",Symbol.Folder,path)
            : new DialogSubject(path.Substring(slash+1),path.Substring(0,slash+1),Symbol.Drawing,path);
    }
}

// Exceptions may include a system message, paths and diagnostics. Preserve all
// of it on the second page. Never use text extracted from an exception for I/O.
internal static class DialogProblem
{
    internal static ContentDialog Create(string title,string message,Exception? error=null)
    {
        var lines=message.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
        var cause=error?.GetBaseException();
        string? path=(cause as FileNotFoundException)?.FileName ?? FindPath(lines);
        string? advice=cause switch
        {
            FileNotFoundException=>"Файл не найден. Проверьте имя и расположение файла.",
            DirectoryNotFoundException=>"Папка не найдена. Проверьте путь и доступ к папке.",
            PathTooLongException=>"Слишком длинный путь. Сократите имя или выберите другую папку.",
            UnauthorizedAccessException=>"Нет доступа. Проверьте права на файл или папку.",
            IOException io when (io.HResult & 65535) is 32 or 33 or 1175=>
                "Файл занят. Закройте его в другой программе и повторите попытку.",
            IOException io when (io.HResult & 65535)==112=>
                "На диске нет места. Освободите место и повторите попытку.",
            _=>null
        };
        string summary=advice ?? Brief(message);
        return new ContentDialog(title,summary,null,kind:error is UserInputException ? NoticeKind.Warning : NoticeKind.Error,
            details:summary==message ? null : message,subject:string.IsNullOrEmpty(path) ? null : DialogSubject.File(path!));
    }

    // Use only when a full, selectable report is available under Details.
    internal static string Brief(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "Повторите попытку.";
        var lines=message.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
        string summary=lines.First().Trim();
        bool technical=summary.Contains(@":\") || summary.Contains(@"\\") || summary.Contains("HRESULT");
        if (technical)
        {
            int pos=summary.IndexOfAny(new[]{'\\',':','"','«','\''});
            string prefix=pos>0 ? summary.Substring(0,pos).Trim() : "";
            summary=prefix.EndsWith(".") && prefix.Length<=180 ? prefix :
                summary.Contains(@"\") ? "Проверьте расположение файла и права доступа." :
                "Откройте подробности, чтобы проверить причину сбоя.";
        }
        // Keep a short instruction or a recovery warning in full on the first page.
        if (!technical && !message.Contains(@"\") && !message.Contains("HRESULT") && message.Length<=300 && lines.Length<=4)
            summary=message;
        if (summary.Length>300)
        {
            int end=summary.LastIndexOf(". ",240,StringComparison.Ordinal);
            summary=end<1 ? "Откройте подробности, чтобы проверить причину сбоя." : summary.Substring(0,end+1);
        }
        return summary;
    }

    private static string? FindPath(string[] lines)
    {
        foreach (var line in lines)
        {
            // Only an entire line or a quoted absolute Windows path is unambiguous.
            foreach (var part in line.Split('"','«','»','\''))
            {
                var value=part.Trim();
                if (value.StartsWith(@"\\",StringComparison.Ordinal) ||
                    value.Length>3 && char.IsLetter(value[0]) && value[1]==':' && value[2]=='\\')
                    return value;
            }
        }
        return null;
    }
}
